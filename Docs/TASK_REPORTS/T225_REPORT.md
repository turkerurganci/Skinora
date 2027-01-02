# T225 — Kesinti bitince durmuş süreler her durumda yeniden yürür (⚠ PARA)

**Durum:** ✓ Tamamlandı (#474; bağımsız doğrulama tur 1 ✓ PASS) · **Tarih:** 2027-01-01 · **Dal:** `task/T225-donuk-sureler` · **Taban:** `feature/p2p-canli` (`cc51cde9`) · **Backlog:** `RestartDuringSteamOutageLeavesClocksStopped`

## Sorun

Süreler yalnız durum geçişinde çözülüyordu ve geçiş bellekteydi. Geçiş kaybolur ya da tüketilirse işlem donmuş kalır: zaman aşımına uğramaz, para içeride bekler.

## Yeniden üretim

Değişmemiş üretim kodu, gerçek SQL Server, gerçek dondurma ve bakım servisleri (`FrozenTimeoutReleaseTests`). Üç yolun üçü de üretildi.

| Yol | Sonuç (düzeltmeden önce) |
|---|---|
| 1. Kesinti sürerken yeniden başlatma | Steam, TRON ve Ethereum'da satır donmuş kaldı (3/3 kırmızı) |
| 2a. Çözme sorgusu bir kez hata verir | Donmuş kaldı; "düzeldi" uyarısı yine gitti |
| 2b. Çözmede Hangfire'a iş yazılamaz | **Yarım** kayıt: donmuş kalan satıra yeni işin kimliği yazıldı; geçiş tüketildiği için parti bir daha denenmez |
| 2c. Dondurma bir kez hata verir | Kesinti boyunca hiç donmadı, süre işledi |
| 3. Bakım türü doğrudan değişir | `PLATFORM_MAINTENANCE` → `PLANNED_MAINTENANCE` / `BLOCKCHAIN_DEGRADATION` ve `STEAM_OUTAGE` → `BLOCKCHAIN_DEGRADATION`: eski nedenle donan satır kaldı |

**Talimatta olmayan iki kusur da görüldü:**
- **Ters yön:** yönetici Steam ya da zincir bakımı açıkken gerçek bir kesinti gelip geçerse, "düzeldi" geçişi yöneticinin dondurduğu satırları da çözüyordu. "Bozulmaması gerekenler"in ilk maddesi bugünkü kodda zaten bozuktu.
- **Uyarısı yazılamayan kesinti:** dondurma yazılır, uyarı yazılamazsa geçiş geri alınır; sonraki yoklama sağlamsa "düzeldi" hiç oluşmaz, satır donmuş kalır.

**İlk koşu:** 26 kırmızı, 4 yeşil. Kırmızıların biri aşağıdaki "yeni giren işlem" ölçümüdür (kalıcı değil). Birkaçı yeni davranışı beklediği için kırmızıdır (ör. tek sorgu ölçümü, yarış testleri), kusur göstermez.

## Çözüm

**Karar geçişten satırlara taşındı** (`FrozenTimeoutReconciler`; `PlatformHealthProbeJob` her turda çağırır).

1. Donmuş satırların neden ve ağları tek sorguyla okunur (`EMERGENCY_HOLD` hariç). Satır yoksa biter.
2. Nedeni süren kaynak aranır: yoklamanın gördüğü kesinti ve yöneticinin açık bakımı. Ayar 30 saniyelik önbellekten değil tablodan okunur.
3. Bileşen **bu turda** sağlam cevap verdiyse ve bakım o nedeni sürmüyorsa satırlar çözülür. `MAINTENANCE`'ın bileşeni yoktur, tek kaynağı ayardır.
4. Satırın aşamasını başka bir kaynak kapsıyorsa satır o nedene **devredilir**; donma anı ve kalan süre değişmez.
5. Çözme, devir ve denetim kaydı tek veritabanı işlemidir. Hata olursa hepsi geri alınır, sonraki tur yeniden dener.

Başarısız dondurma ayrıca bellekte işaretlenir ve kesinti sürdükçe yinelenir. Yeniden başlatma işareti siler, ama eşik yeniden aşılınca dondurma zaten baştan koşar.

**Neden burada?**

| Seçenek | Karar |
|---|---|
| Her yoklamada uzlaştırma | **Seçildi.** Sağlığı bilen tek yer; üç yolu ve ayar ekranından yapılan değişikliği tek kuralla kapatır, hatada kendiliğinden yinelenir |
| Açılış kurtarması (`RestartRecoveryService`) | Hayır: açılışta sağlık henüz bilinmez, yalnız 1. yolu kapatırdı. T194 ile çakışırdı |
| `AdminMaintenanceService`'te eski nedeni çözmek | Hayır: yalnız 3. yolu kapatır ve servis süren kesintiyi bilmez. Bedeli: tür değişince çözme en çok bir yoklama (bir dakika) gecikir |
| Geçiş bilgisini veritabanında tutmak | Hayır: ikinci bir gerçek kaynağı ve geçiş gerekirdi; satırlar nedeni zaten taşıyor |

**Devir neden gerekli?** Yönetici `PLATFORM_MAINTENANCE`'tan `STEAM_OUTAGE`'a geçince toplu dondurma zaten donmuş satırları atlar. Devir olmasaydı düzeltme, Steam aşamasındaki satırları açık Steam bakımında çözerdi: bu işin getireceği yeni bir hata olurdu.

**Yarış:** yönetici bakımı, ayar okunduktan sonra ve çözme yazılmadan önce açarsa dondurması satırları atlar. Çözmeden sonra ayar yeniden okunur; yeni bakım varsa toplu dondurma bir kez daha koşar. Bundan sonra açılan bakım, çözülmüş satırları kendisi görür.

**İki yoklama aynı anda:** `RowVersion` yüzünden biri kazanır, öteki geri alınır ve hata günlüğü yazar. Geri alınan turun Hangfire işi ortada kalabilir; iş çalışınca durumu, donmayı ve süreyi yeniden denetlediği için etkisizdir (koddan okundu).

`TimeoutFreezeService`, `RestartRecoveryService` ve geçişler değişmedi. Yeni ayar, migration, paket ve denetim türü yok.

## Davranış değişiklikleri

- Steam ya da ağ düzelirken o nedenin yönetici bakımı açıksa satırlar artık çözülmez; `timeoutsAffected` 0 yazılır.
- Kesinti platform bakımı içinde biterse satır yürümez, `MAINTENANCE` nedenine geçer ve bakımla birlikte çözülür.
- Geçiş dışı çözme, neden başına bir `TIMEOUT_AUTO_EXTENDED` satırı yazar (EntityType `TimeoutFreeze`). Geçişte çözme eskisi gibi yalnız `PLATFORM_OUTAGE_DETECTED` satırında sayılır.
- Dondurma ve çözme, ilk uyarı satırı hazırlanmadan önce bütün bileşenler için biter. Başarısız dondurmanın yarım kayıtları uyarıyla birlikte yazılamaz.
- Yinelenen dondurma denetim satırı yazmaz (talimat: yalnız çözmede); donma anı ve nedeni satırın kendisindedir.

## Bozulmaması gerekenler

| Kural | Test |
|---|---|
| Açık bakım tutar | `Open_Maintenance_Holds_Its_Rows_While_The_Component_Is_Healthy` (4), `Maintenance_Opened_During_The_Release_Still_Freezes_The_Row` (2) |
| Acil bekletme | `Emergency_Hold_Is_Never_Touched` (`RowVersion` aynı) |
| Yapılandırılmamış, yoklanmamış ya da eşik altı bileşen | `Unconfigured_Component_Does_Not_Count_As_Healthy`, `A_Failed_Probe_Below_The_Threshold_Neither_Ends_Nor_Starts_An_Outage` |
| Ağ ayrımı | `One_Network_Recovering_Does_Not_Release_The_Other` (2) |
| Kalan süre bir kez | `Release_After_A_Long_Restart_Gives_The_Frozen_Remainder_Once`: 20 dk kapalı, gerçek açılış kurtarması, sonra yoklamalar ve ikinci açılış |
| Yineleme ve yarış | `Two_Probes_At_Once_Release_Once`: ikisi de donmuş satırı okuduktan sonra yazar |
| Alarm yok, denetim yalnız çözmede | `Release_Writes_One_Audit_Row_And_No_Admin_Alert`, `Recovery_Edge_Is_Recorded_Once_In_The_Outage_Audit`, `Release_That_Cannot_Be_Audited_Is_Rolled_Back_And_Retried` |
| Maliyet | `Probe_Without_Frozen_Rows_Costs_One_Query`: bütün yoklama tam bir komut |

Açılış kurtarmasının Hangfire işlemcisinden, yani yoklamadan önce bittiği sıra `JobChainCompositionTests`'te zaten sınanıyor.

## Bozmalar

Düzeltmenin tamamı yokken kalıcı testlerin 25'i kırmızı (yukarıda). Tek tek, hepsi kırmızı, geri alındı:

| # | Bozma | Kırmızı |
|---|---|---|
| M1 | Satırlara bakılmaz, yalnız geçiş | 19 |
| M2 | Açık bakım ayarı yok sayılır | 4 |
| M3 | Devir yok | 3 |
| M4 | Çözmeden sonra ayar yeniden okunmaz | 2 |
| M5 | Sağlam cevap aranmaz | 4 |
| M6 | Ağ ayrımı yok | 2 |
| M7 | Başarısız dondurma yinelenmez | 1 |
| M8 | Hatada izleyici temizlenmez | 1 |
| M9 | Geçişte ikinci denetim kaydı | 1 |
| M10 | `MAINTENANCE` kaynak listesinde yok | 4 |
| M11 | Çözme ve denetim tek işlem değil | 1 |

Sınanmayan koruma: çözmeden hemen önceki "bileşen kesintide mi" denetimi. Aynı turda sağlam cevapla birlikte hep doğrudur, yalnız üst üste binen iki yoklamaya karşı durur.

## Testler

| Koşu | Sonuç |
|---|---|
| Yeni: `FrozenTimeoutReleaseTests` | 30/30 |
| `PlatformHealth*`, `AdminMaintenance*`, `RestartRecovery*`, `JobChainComposition*` ile birlikte (API) | 68/68 |
| `TimeoutFreeze*`, `DeadlineScanner*` (Transactions) | 57/57 |
| Birim testlerin tamamı | 3.618/3.618 |
| `dotnet format` | temiz |

Değişen ya da silinen mevcut test yok. Öteki entegrasyon sınıfları yerelde koşulmadı, CI'a kaldı.

## Kesinti sırasında yeni giren işlem

**Donmuyor** (geçici testle ölçüldü, test bırakılmadı). Toplu dondurma bir kez koşar; kesinti sürerken o aşamaya giren işlemin süresi işler. Talimat gereği düzeltilmedi: `TransactionEnteringFrozenPhaseKeepsRunning` 🟡.

Aynı okumadan iki satır daha açıldı:
- `AdminResumeReleasesDuringOutage` 🟡: yönetici bakımı kapatınca, aynı nedenin kesintisi sürse de satırlar çözülüyor (geçici testle ölçüldü).
- `FrozenRemainderFollowsNextPhase` 🟡: donmuşken aşama değiştiren işlem eski aşamanın kalan süresini alıyor (yalnız koddan okundu).

## Belgeler

- 02 §3.3, 05 §4.4, 06 §2.19, doküman geçmişi, backlog, durum tablosu.
- Runbook'ta donmuş süreyi elle çözme adımı yoktu, eklenmesi de gerekmedi.
- Ayrı commit (`05af6bc7`): ikinci kopyanın doğrulama notları S4-1 (runbook §K.4, `--idempotent`) ve S4-2 (05 listesinde T220).

## Bilinen sınırlar

- `HealthProbe:Enabled=false` ise uzlaştırma da koşmaz (varsayılan açık).
- Yapılandırılmamış ağın donmuş satırları, kural gereği kendiliğinden çözülmez. Yönetici aynı türde bakımı açıp kapatarak çözebilir.
- Gerçek Steam, zincir ya da sunucuyla denenmedi.
