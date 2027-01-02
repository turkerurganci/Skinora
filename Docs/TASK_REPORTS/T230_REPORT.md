# T230 — Kesinti ve bakım sırasında süreler adil işler (⚠ PARA)

**Durum:** ✓ Tamamlandı (#477; bağımsız doğrulama tur 1 ✓ PASS) · **Tarih:** 2027-01-01 · **Dal:** `task/T230-kesintide-sureler` · **Taban:** `feature/p2p-canli` (`0120bbe7`) · **Backlog:** `TransactionEnteringFrozenPhaseKeepsRunning`, `AdminResumeReleasesDuringOutage`, `FrozenRemainderFollowsNextPhase`

## Sorun

Kesinti ya da bakım sürerken bir tarafın süresi haksız yere işleyebiliyor ya da kısalabiliyordu. Süresi dolan taraf suçlu sayılır ve para iade edilir.

## Yeniden üretim

Yeni testler önce **değişmemiş üretim koduyla**, gerçek SQL Server'da koştu. Kusurların hepsi üretildi.

| Kusur | Düzeltmeden önce |
|---|---|
| Kesinti ya da bakım sürerken donan aşamaya giren işlem donmuyor | Steam, TRON, Ethereum (3/3) ve dört bakım durumu (4/4) kırmızı |
| Yönetici bakımı kapatınca süren kesintinin süreleri çözülüyor | Aynı nedende 3/3, platform bakımında 2/2 kırmızı (T225 doğrulaması S4-3) |
| Donmuşken aşama değişince eski aşamanın kalan süresi geçiyor | Kabul (2/2), satıcı onayı (2/2) ve bakımda onaylanan işaretli ilan kırmızı. Sonuncusu 0 saniyeyle kalıyor, bakım biter bitmez düşüyordu |
| Kesintide donmuş işleme konan acil bekletme kalan süreyi kısaltıyor (S4-4) | Durum makinesinde 2/2, uçtan uca 3/3 kırmızı |
| Ayarın yeniden okunması veritabanı ayarına bağlı (S4-1) | `READ_COMMITTED_SNAPSHOT` açıkken kırmızı, kapalıyken yeşil |
| Hata veren yeniden dondurma unutuluyor (S4-2) | Kırmızı |

**İlk koşu:** yeni 44 testin 36'sı kırmızı (API 25/30, Transactions 10/13, Fraud 1/1). Kırmızıların birkaçı yeni davranışı beklediği için kırmızıdır (yarış ve sorgu sayısı testleri), ayrı bir kusur göstermez. Yeşil 8 test korunması gereken davranışı sabitler.

## Çözüm

Karar yeri tektir: `FrozenTimeoutReconciler`.

1. **Yoklama iki yönlü karşılaştırır.** Kaynağı kalmayanı çözer (T225) ve süren kaynağın kapsadığı donmamış satırı dondurur. Donma yoklama anından başlar; kayıp en çok bir yoklama aralığıdır (bir dakika). Bu kural, hata vermiş dondurmayı da yineler: T225'in bellekteki "dondurma bekliyor" işareti gereksiz kaldı ve silindi.
2. **Yönetici bakımı kapatınca** karar aynı sınıftan alınır. Algılanmış kesintinin kapsadığı satır donuk kalır (gerekirse o nedene devredilir), gerisi çözülür. "Yine de çöz" yoktur.
3. **Donmuşken aşama değişince** neden yeni aşamayı kapsıyorsa kalan süre yeni aşamanın tam süresi olur (`FrozenPhaseWindow`). Kapsamıyorsa donma geçişle birlikte biter, yeni süre hemen işler.
4. **Acil bekletme** saklanmış donma anını ve kalan süreyi korur. Kalkarken aşamayı kapsayan kaynak sürüyorsa işlem aynı kalan süreyle o nedene döner.
5. **Ayarın yeniden okunması** önce yöneticinin commit edilmemiş yazmasını bekler. Hiçbir satırı değiştirmeyen koşullu bir güncelleme (EF `ExecuteUpdate`) kullanılır: anlık görüntülü okuma açıkken de kilitte bekler, `RowVersion` ilerlemez.

02 ve 03'le çelişen kural çıkmadı. Yeni ayar, geçiş, paket, denetim türü ve satış kanalı alanı yok.

| Seçenek | Karar |
|---|---|
| Geçiş yapan servisler sağlığı kendileri sorsun | Hayır: her geçiş noktasında ikinci bir karar yeri olurdu |
| Giriş anından donmuş saymak | Hayır: talimat kuralı; giriş anı aşamaya göre başka alandadır |
| Süre yenilemeyi durum makinesine koymak | Hayır: yeni aşamanın bitişi geçişten **sonra** yazılıyor; makine yalnız donmanın bitip bitmediğini bilir |

## Aşama geçişleri

Koddan çıkarılan tam liste. "Bakım" = platform bakımı, bütün aktif aşamaları kapsar.

| Geçiş | Yer | Donmuşken ne olur |
|---|---|---|
| `FLAGGED` → `CREATED` | `FraudFlagService` (onay) | Bakım: donuk, kabul süresi tam |
| `CREATED` → `ACCEPTED` | `TransactionAcceptanceService` | Bakım ve Steam: donuk, satıcı onay süresi tam |
| `ACCEPTED` → `SELLER_CONFIRMED` | `TransactionReadinessService` | Bakım: donuk, ödeme süresi tam, Hangfire işi kurulmaz. Steam: donma biter, ödeme süresi işler. Ağ kesintisi sürüyorsa sonraki yoklama dondurur |
| `SELLER_CONFIRMED` → `PAYMENT_RECEIVED` | `AmountValidationService` → `ArmDeliveryDeadlineAsync` | Bakım: donuk, teslim süresi tam. Ağ kesintisi: donma biter, teslim süresi işler. Steam kesintisi sürüyorsa sonraki yoklama dondurur |
| `PAYMENT_RECEIVED` → `ITEM_DELIVERED` | `InventoryDeliveryTransition`, `DeliveryDisputeRound`, `DeliveryConfirmationService` | Bakım: donuk, kalan süre 0 (bu aşamada süre yok). Steam: donma biter |
| `ITEM_DELIVERED` → `COMPLETED` / `REFUNDED` | `TransactionCompletion`, `SettlementVerificationJob`, `AdminDisputeService` | Donma biter; kapanmış işlem bir daha dondurulmaz |
| İptal ve zaman aşımı | `TransactionCancellationService`, `AdminTransactionService`, `TimeoutExecutor`, `DeadlineScannerJob` | Donma biter; kapanmış işlem bir daha dondurulmaz. Zaman aşımı donmuş satırda zaten koşmaz |
| Acil bekletme konması / kalkması | `AdminTransactionService` | Aşama değişmez. Saklanan süre korunur; kalkınca süren nedene döner ya da yürür |

Bekletilen işlemde hiçbir geçiş çalışmaz.

## Kolların birleşmesi

`PlatformHealthMonitorState.IsInOutage`, `LastProbeHealthy` ve `ITimeoutFreezeService`'in bütün imzaları **değişmedi**; bu arayüze yeni toplu metot eklenmedi. Çağrıldıkları yerler değişti:

| Metot | Nereden | Açık veritabanı işleminde mi | Hiç çağrılmadığı durum |
|---|---|---|---|
| `FreezeManyAsync` (iki imza) | Yoklama, her turda (`FreezeRunningAsync`) | Hayır | Kapsamda donmamış `Transactions` satırı yoksa. **Yalnız onay bekleyen pazar yeri siparişi varsa da çağrılmaz**: aday sorgusu sipariş tablosunu görmez |
| `ResumeManyAsync` (iki imza) | Yönetici bakımı kapatınca (`ReleaseClosedMaintenanceAsync`) | **Evet**, yöneticinin işleminde | `STEAM_OUTAGE` bakımı kapanırken Steam kesintideyse; ağ bakımı kapanırken kesintideki ağ için |
| `ResumeManyAsync(BLOCKCHAIN_DEGRADATION, ağ)` | Aynı yer | Evet | Ağsız imza ağ bakımı kapanırken artık kullanılmaz, her ağ için ayrı çağrılır |
| `ResumeManyAsync` (iki imza) | Yoklama (T225'teki gibi) | Evet, yoklamanın kendi işleminde | Donmuş `Transactions` satırı yoksa (düzelme anı hariç) |

Pazar yeri kolu siparişleri bu servise bağlarken iki aday sorgusuna (`ReadMaintenanceAndFrozenAsync`, `FreezeRunningAsync`) ve devre (`HandOverAsync`) sipariş satırlarını da katmalıdır. Öteki değişen noktalar: `AdminMaintenanceService` kurucusu `FrozenTimeoutReconciler` ister; `AdminTransactionService` kurucusunun sonunda isteğe bağlı `ITimeoutFreezeSourceReader` var; `FrozenTimeoutReconciler` `public`; `SetFreezePending` ve `IsFreezePending` silindi.

## Bozulmaması gerekenler

| Kural | Test |
|---|---|
| Acil bekletme, kapanmış ve ödenmiş işlemler | `Emergency_Hold_And_Finished…`, T225'in `Emergency_Hold_Is_Never_Touched` testi |
| Ağ ayrımı ve kapsam dışı aşama | `A_Source_Never_Freezes_A_Phase_Or_A_Network_Outside_Its_Scope`, `Hold_Released_During_The_Other_Networks_Outage_Runs_At_Once`, `Frozen_Row_Without_A_Network…`, `Closing_Maintenance_Releases_What_The_Running_Outage_Does_Not_Cover` (2) |
| Ödeme işi durur, çözülünce bir kez kurulur | `Payment_Job_Stops_With_The_Late_Freeze_And_Is_Scheduled_Once_On_Release`, `Confirm_While_Frozen_By_Maintenance…` |
| Yoklama ile zaman aşımı yarışı | `Timeout_That_Wins_Against_The_Freeze_Is_Not_Undone`, `Freeze_That_Wins_Against_The_Timeout_Refunds_Nothing_Until_The_Outage_Ends` |
| Yinelenen yoklama | `Repeated_Probes_Freeze_Once_Without_Alerts_Audits_Or_Writes` |
| Kesinti yokken maliyet | T225'in `Probe_Without_Frozen_Rows_Costs_One_Query` testi değişmeden yeşil: bakım ayarı ve donmuş satırlar tek komutta okunur |
| Dondurmanın yazma çakışması (S4-5) | `A_Freeze_That_Loses_The_Write_Race_Still_Alerts_Once_And_Is_Retried` |
| Konakta bağlantı unutulmasın | `Host_Gives_The_Live_Freeze_Sources_To_The_Hold_Release` |
| T225 kuralları | `FrozenTimeoutReleaseTests`'in 30 eski testi değişmeden yeşil |

## Bozmalar

Her bozma tek başına uygulandı, ilgili testler gerçek SQL Server'da koştu, geri alındı.

| # | Bozma | Kırmızı |
|---|---|---|
| N1 | Yoklama donmamış satırı dondurmaz | 19 |
| N2 | Açık bakım donmamış satırı dondurmaz | 9 |
| N3 | Bakım kapanınca kesintiye bakılmaz | 7 |
| N4 | Aynı nedenin kesintisi atlanmaz | 4 |
| N5 | Ayar düz okumayla yeniden okunur | 1 (anlık görüntülü okuma açıkken) |
| N6 | Ayar yeniden okunmaz | 5 |
| N7 | Kesinti anındaki dondurma hatasında izleyici temizlenmez (S4-5) | 1 |
| N8 | Sonradan dondurma hatasında izleyici temizlenmez | 0 → test eklendi → 1 |
| N9 | Kaynakta ağ ayrımı yok | 0 → test eklendi → 1 |
| N10 | Kabulde süre yenilenmez | 2 |
| N11 | Satıcı onayında süre yenilenmez | 1 |
| N12 | Ödeme onayında süre yenilenmez | 2 |
| N13 | İşaretli ilan onayında süre yenilenmez | 1 |
| N14 | Donma geçişle bitmez | 7 |
| N15 | Mutabakatta eski saniye kalır | 1 |
| N16 | Bekletme kalan süreyi yeniden hesaplar | 6 |
| N17 | Bekletme kalkınca süren kaynağa bakılmaz | 2 |
| N18 | Donmuşken ödeme işi kurulur | 1 |
| N19 | Aynı turda ikinci dondurma denenir | 2 |
| N20 | Bekletilen ve donmuş satır da aday sayılır | 2 |
| N21 | Kaynak okuyucu konağa kaydedilmez | 1 |

N8 ve N9 ilk turda yakalanmadı; iki test bu yüzden eklendi: `One_Failed_Late_Freeze_Does_Not_Stop_The_Next_Source`, `Hold_Released_During_The_Other_Networks_Outage_Runs_At_Once`.

## Testler

| Koşu | Sonuç |
|---|---|
| `FrozenTimeoutRelease`, `PlatformHealth*`, `AdminMaintenance*`, `RestartRecovery*`, `*Composition*` (API) | 113/113 |
| Süre, tarayıcı, kabul, satıcı onayı, yönetici işlemleri ve durum makinesi sınıfları (Transactions) | 605/605 |
| `FraudFlagService*` (Fraud) | 18/18 |
| Birim testlerin tamamı | 3.627/3.627 |
| `dotnet format` | temiz |

Yeni test 47: API 33, Transactions 13, Fraud 1. İlk koşudaki 44'e sonradan üç test eklendi (ikisi bozmalardan, biri konak bağlantısı).

Silinen ya da zayıflatılan test yok. T225 test sınıfında yalnız yardımcılar genişledi (bakım servisi artık karar sınıfıyla kuruluyor). Öteki entegrasyon sınıfları CI'a kaldı.

## Bilinen sınırlar

- Kesinti, eşik kadar başarısız yoklamadan sonra algılanır. O ana kadar süre işler. Backend yeniden başlayınca sayaç sıfırlanır: o aralıkta yönetici bakımı kapatır ya da bekletmeyi kaldırırsa süre, kesinti yeniden algılanana kadar işler.
- `HealthProbe:Enabled=false` ise yoklama koşmaz; sonradan giren işlem donmaz (varsayılan açık).
- Yoklamadan önce süresi dolup iptal edilen işlem geri açılmaz (talimat kuralı).
- Kullanıcı işlemi ile dondurma aynı anda aynı satıra yazarsa kullanıcı eşzamanlılık hatası alabilir (koddan okundu); bu, toplu dondurmada önceden de vardı.
- Gerçek Steam, zincir ya da sunucuyla denenmedi.

## Belgeler

02 §3.3 · 05 §4.4, §4.5 · 06 §3.5, §8.1 · 07 §9.31 (S4-6) · `Program.cs` yorumu (S4-6) · doküman geçmişi, backlog (3 satır kapandı: 107 aktif / 202 çözülmüş), durum tablosu, proje hafızası.
