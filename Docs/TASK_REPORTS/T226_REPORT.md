# T226 — Sessiz duruşlar: durunca toparlansın ya da alarm çalsın (⚠ PARA)

**Faz:** F9 (P2P kolu) · **Durum:** doğrulama tur 1'in bulguları düzeltildi, yeniden doğrulama bekliyor · **Tarih:** 2027-01-01 · **Dal:** `task/T226-sessiz-duruslar` · **Taban:** `feature/p2p-canli` (`d9c0ca25`) · **Backlog:** `RecurringJobsHaveNoRescuer`, `PlatformLoginHasNoTimeout`, `TronWalletMismatchHasNoAlarm`, `LabelledCounterMissesFirstEvent`, `AlarmStateLostOnBackendRestart`, `FailedRecoveryPassIsForgotten`; T230 doğrulamasının S4-1…S4-6 notları

## Sorun

Sistemin birkaç parçası durduğunda ne kendiliğinden dönüyor ne de haber veriyordu: ödeme gönderimi gibi düzenli işler, platform Steam oturumu, TRON ödemeleri, yeniden başlatmada sönen alarmlar ve açılışta düşen süre telafisi.

## Yeniden üretim

Her kusur önce eski üretim koduyla üretildi; veritabanı gerektirenler gerçek SQL Server'da.

| # | Kusur | Eski kodda |
|---|---|---|
| 1 | Zamanlayıcının ya da işin kilidi ölü oturumda kalınca düzenli iş koşmuyor; Hangfire'ın hatadan sonra kapattığı iş dönmüyor | `AJobRuns_WhileADeadSessionHoldsTheSchedulersLock`, `AJobRuns_WhenItsOwnLockIsHeldToo`, `AJobHangfireSwitchedOff_RunsAgain_AndIsReported` ve iki test daha kırmızı |
| 2 | Steam girişe cevap vermezse yenileme bitmiyor, gösterge 1'de kalıyor, okuma dönmüyor | `sessionLoginTimeout.test.ts` kırmızı (sınır kaldırılınca da, bozma 2a) |
| 3 | TRON cüzdan uyuşmazlığı sessiz | `A_Service_With_Another_Hot_Wallet_Signs_Nothing(TRON)` kırmızı |
| 4 | Etiketli sayaç ilk olayda alarm çaldırmıyor | TRON servisinde bir sayaç, üç neden (`deposit_refund_limit_refusals_total`) açılışta yoktu: kırmızı. Backend'in tek sayacı zaten yazılıyordu; orada yalnız koruyucu test var |
| 5 | Yeniden başlatma mutabakat ve sıcak cüzdan alarmını söndürüyor | Gösterge yalnız bellekteydi; geri yükleme kapatılınca 3 test kırmızı (bozma 5a) |
| 6 | S4-1 tür değişimi beklenmiyor | `Maintenance_Type_Changed_During…` anlık görüntülü okuma açıkken kırmızı, kapalıyken yeşil |
| 6 | S4-2 başarısız yoklama yönetici yolunda "sağlam" sayılıyor | `Closing_Maintenance_After_A_Failed_Probe…` 4/4, `Hold_Released_After_A_Failed_Probe…` kırmızı |
| 6 | S4-4 `ITEM_DELIVERED` sayacında donma bilgisi | `Settlement_Countdown_*` 2/2 kırmızı |
| 6 | S4-5 çakışan kapatma hata veriyor | `Closing_Maintenance_That_Loses_A_Write_Race_Is_Repeated_Once` kırmızı |
| 7 | Açılışta düşen süre telafisi unutuluyor | 2/2 kırmızı: süresi kesintide dolan işlem `CANCELLED_TIMEOUT` oldu; yarıda kalan telafi süreyi yazmış, kesintiyi açık bırakmıştı (sonraki açılış ikinci kez eklerdi) |

S4-3 (09 §13.6 ve arayüz açıklaması) belge düzeltmesidir; S4-6 eksik testti (`A_Payment_Row_Without_A_Network_Counts_As_Tron`), davranış doğruydu.

## Yapılan işler

1. **Düzenli işlere bekçi (⚠ PARA, `RecurringJobRescuer`).** T223'ün bekçi döngüsü, vakti 30 sn geçmiş düzenli işi kuyruğa koyar ve Hangfire'ın hatayla kapattığını açar. İşin kendi kilidi içinde yeniden okur; sonraki zaman, kuyruğa konan işle aynı işlemde yazılır: bekçiler aynı turu iki kez koymaz. Son turu süren iş yinelenmez. Bekçi önce yalnız bekçilerin kullandığı kilidi alır; işin kilidi ölüyse 2 dakika sonra onsuz sürer (tur 1'de düzeltildi). Kilit kırılmaz, oturum kapatılmaz. Hatasız duran, kaydı silinen ve kodu kalmayan iş açılmaz. Yeni kritik para alarmı `recurring-job-closed`. Para gönderen işlerin kilitleri değişmedi; iki turun üst üste koşması her ödemeyi bir kez gönderir (`RescuedMoneyJobTests`).
2. **Platform girişine süre sınırı.** `PlatformSession.loginTimeoutMs` (pazar yeri kolundaki ad ve anlam), platform hesabında 30 sn. Aşılırsa yenileme başarısız sayılır, gösterge düşer, geç gelen çerez kullanılmaz. Envanter okuması yenilemeyi kendi 20 saniyesinden uzun beklemez ve "okunamadı" döner. Yeni alarm gerekmedi: `steam-platform-session-down` artık çalar.
3. **TRON cüzdan uyuşmazlığı.** İlk `HOT_WALLET_MISMATCH` reddinde `admin-money-alarm-raised`, `kind="tron-hot-wallet-mismatch"`. Ethereum aynı türü üretmez (kendi alarmı var). Adımlar DEPLOY_RUNBOOK §C.3.
4. **İlk olayda çalan alarm.** TRON servisi `publishAlarmCountersAtZero()` ile açılışta 0 yazar. İki tarafta da listede olmayan yeni bir `increase()` kuralı testi düşürür.
5. **Yeniden başlatmada silinmeyen alarm.** Mutabakatın ve sıcak cüzdan izleyicisinin son sonucu Hangfire'ın kendi deposunda saklanır (`skinora:last-result:*`), açılışta yeniden yayımlanır. Kayıt yoksa seri yayımlanmaz; artık izlenmeyen ağ ya da cüzdan geri yüklenmez; taze sonuç ezilmez. Dört kural değeri `last_over_time(…[10m])` ile okur.
6. **T230 notları (⚠ PARA).** Ayarın yeniden okunması tür satırını da bekler. Yönetici yolunda son yoklaması hatalı bileşen "sürüyor" sayılır. Çakışan kapatma, yalnız `Transaction` satırları çakıştıysa bir kez yinelenir. İlk yapımda yineleme, iki deneme arasında yazan başka yöneticiyi eziyordu; "ezilmez" cümlesi ancak tur 1 düzeltmesiyle doğru oldu. Teslimden sonraki sayaç donmayı yalnız acil bekletmede gösterir. 09 §13.6 bugünkü kurala çevrildi.
7. **Ek madde: açılıştaki süre telafisi (⚠ PARA).** Telafi başarana kadar 10 sn'de bir yinelenir; backend ve öteki işler çalışır. Yeni süreler, denetim kaydı ve heartbeat tek veritabanı işleminde yazılır. 5 dakika sürerse `restart-recovery-pending` çalar.

### Bekleyen işlem neden zaman aşımına uğramaz (ek madde)

En küçük değişiklik tek bir bayraktır: `RestartRecoveryGate.IsPending`. Bir süreye göre karar veren ya da heartbeat yazan dört yer ona bakar: `DeadlineScannerJob` (süre adımları), `TimeoutExecutor`, `HeartbeatJob`, `FrozenTimeoutReconciler` (yoklama). Süreler ve durumlar değişmez; iş yalnız o turu atlar. Ödeme, teslim ve iade işleri etkilenmez.

Telafi ya bütünüyle yazılır ya hiç, kendisi süreyi iki kez uzatmaz. İlk yapımda iki yol yine de fazla süre veriyordu: beklerken çözülen bekletme ya da bakım ve beklerken onaylanan işaretli ilan. İkisi tur 1'de kapandı. Denemeler arasında yeni aşamaya giren işlem kesintiyi değil, yalnız o aşamada geçen süreyi alır; arada dondurulan işlemin saklanan süresi düzeltilir.

### Açılışta gecikme üretimde olur mu (ana oturumun sorusu)

Koddan okundu, üretimde ölçülmedi. Hangfire 1.8.18'in işçileri ve yoklayıcıları **depo hatasından sonra** giderek uzayan aralıkla bekler (0, 1, 4, 9, 16… sn, en çok 5 dk).

- Temiz açılışta gecikme yok.
- Veritabanı açılışta ya da sonra erişilemezse, geri geldikten sonra iş ~1–5 dk boşta kalabilir (hesapla: ~140 sn kesintiden sonra ≈64 sn, 300 sn'den sonra ≈100 sn).
- Bu sürede bekçi fazladan zincir halkası kuyruğa koyar (zararsız); zincir alarmı 5. dakikada çalar.

Düşen testteki ~120 sn, testlerin paylaştığı `JobStorage.Current`, `GlobalJobFilters` ve log sağlayıcısından da gelebilir. O test burada iki koşuda geçti; altyapıya dokunulmadı. Yeni testler kendi depo nesnesini kullanır.

## Tur 1 düzeltmeleri (2027-01-01, ⚠ PARA)

Bağımsız doğrulamanın ilk turu beş bulgu çıkardı; bu rapordaki iki cümle de yanlıştı ("başka yöneticinin değişikliği ezilmez" ve "süre iki kez uzamaz"). Cümleler aşağıda düzeltildi. Her bulgu önce kırmızı testle üretildi (gerçek SQL Server), sonra düzeltildi; her biri ayrı commit.

| # | Bulgu | Düzeltilmemiş kodda | Düzeltme | Bozma (düzeltme geri alınınca) |
|---|---|---|---|---|
| 1 | Yinelenen bakım değişikliği, arada başka yöneticinin yazdığını eziyordu | `A_Repeated_Maintenance_Change_Does_Not_Override_The_Admin_In_Between` 4/4, `A_Maintenance_Saved_Beside_A_Repeated_Close_Is_Never_Lost` 1/2 (sırası sabitlenmemiş yarış: bozmada 2/2) | İlk deneme dört ayarın `RowVersion`'ını saklar. İkincisi farklı bulursa hiçbir şey yazmadan `DbUpdateConcurrencyException` atar; aynıysa bir kez yineler | Karşılaştırma kaldırıldı: 6 kırmızı |
| 2 | Telafi beklerken onaylanan işaretli ilan kesintinin tamamını alıyordu | `AListingApprovedBetweenTwoAttempts_…` 3/3 (60 dk yerine 181 dk) | Kabul süresinin başlangıcı, `TransactionHistory`'deki son `FLAGGED` → `CREATED` satırıdır | Onay anı yok sayıldı: 3 kırmızı |
| 3 | Telafi beklerken bekletme kaldırılınca ya da bakım kapatılınca kesinti fazladan ekleniyordu | `Hold_Is_Not_Released_…` 2/2, `Maintenance_Is_Not_Closed_…` 2/2, uç testi | İki uç 503 `RESTART_RECOVERY_PENDING` döner, hiçbir şey yazmaz. Yönetici ekranında dört dilde kendi mesajı | İki uçtaki kontrol kaldırıldı: 5 kırmızı |
| 4 | İşin kilidini tutan bekçi yavaşsa ikinci bekçi aynı turu bir daha koyuyordu | `ALateJob_IsQueuedOnce_WhenTheKeeperHoldingItsLockIsSlow` | Bekçi önce kendi kilidini, sonra işin kilidini alır | Bekçi kilidi alınmadan devam edildi: 1 kırmızı |
| 5 | İlk yoklamadan önce kapatılan bakım ya da kaldırılan bekletme, süren kesintide süreyi yürütüyordu | `Closing_Maintenance_Before_The_First_Probe_…` 4/4, `Hold_Released_Before_The_First_Probe_…` 2/2, `Host_WaitsForTheFirstProbe_…` 1/2 | Açılıştan beri yoklanmamış bileşen "sürüyor olabilir" sayılır, ilk yoklama karar verir. Adresi tanımsız ya da yoklaması kapalı bileşen beklenmez | Yoklanmamış bileşen sağlam sayıldı: 6 kırmızı |

Yeni testlerin 12'si düzeltmeden önce de yeşildi: doğru olan davranışı ve kalan sınırı ölçerler (aşağıda).

**Gerekçeler**

- **Süre başlatan başka geçiş var mı (2).** `AcceptDeadline` üç yerde yazılır: ilan oluşturma (başlangıcı `CreatedAt`), işaretli ilanın onayı ve donmuş sürenin çözülmesi. Üçüncüsü telafi beklerken reddedilir. Öteki aşamaların başlangıç anı zaten kendi alanındadır. Onay ile geçmiş satırı aynı işlemde yazılır, geçmiş işlem satırlarından sonra okunur; onaylanmış görünen ilanın kaydı bu yüzden hep bulunur.
- **Kontrol ile telafinin bitişi yarışır mı (3).** Hayır. Bayrak satır okunmadan önce sorulur ve bir kez indi mi o süreçte bir daha kalkmaz: indi görüldüyse sonra okunan satır düzeltilmiştir, hâlâ bekliyorsa istek reddedilir.
- **Donmayı bitiren öteki yollar (3).** Yoklama zaten telafiyi bekler. İptal, iade ve bekletmeden iptal işlemi sonlandırır, süre eklenmez (`A_Frozen_Row_That_Ends_…`, 3). Kesinleşen ödeme yalnız kendi teslim penceresini açar (`A_Payment_That_Ends_The_Freeze_…`). Bu yüzden bekletmeden iptal açık bırakıldı.
- **Yeni hata kodu (3).** 07'de "sunucu henüz hazır değil, az sonra dene" anlamında genel bir kod yoktu; var olan 503'ler Steam'e, ağa ya da pazar yerine aittir. Bakımın yönetici ekranı yoktur, mesaj yalnız bekletme ekranındadır.
- **Kilitlenme (4).** Sıra hep aynıdır ve Hangfire bekçi kilidini hiç almaz; iki kilit birbirini çember hâlinde bekleyemez.
- **Canlı zamanlayıcıyla yarış (4).** Ölçüldü (`ALateJob_BesideALiveScheduler_…`): kaydı okuduktan sonra takılan Hangfire zamanlayıcısı, iş 1 dakika gecikmişken bir, 5 dakika gecikmişken iki kopya bırakır. Hangfire'ın kodu değiştirilemediği için 2 dakikayı aşan takılmada sınır kalır; 09 §13.4 ve §13.5 anlatır. Para gönderen işler kendi kilidi ve satır damgasıyla korunur.

**Değişen eski testler.** `AdminMaintenanceEndpointTests`: kapatma testi önce sağlam yoklama kaydeder, çünkü yoklanmamış bileşen artık beklenir. Aynı sınıfın konağı açılıştaki telafi işini çalıştırmaz: o iş tablolar kurulmadan düşüyor ve uçları reddettiriyordu. Zayıflatılan ya da silinen test yok.

**Koşular**

| Koşu | Sonuç |
|---|---|
| Yeni testler, düzeltmesiz kod | 33 testin 21'i kırmızı, hepsi beklenen nedenle |
| Yeni ve ilgili API sınıfları, düzeltmeyle | 167/167 |
| Beş bozma tek derlemede, yeni testler | 33 testin 21'i kırmızı, her biri kendi bozmasından |
| Yönetici işlemleri ve işaret onayı (Transactions, Fraud) | 40/40 · 83/83 |
| Birim testlerin tamamı (CI süzgeci) | 3.651/3.651; T227 alındıktan sonra 3.656/3.656 |
| Ön yüz | 946/946 (1 atlanan, eskiden beri); lint, tip, biçim ve dört dil anahtarı temiz |
| `dotnet format` | temiz |

Beş bozma ayrı testleri kırdığı için birlikte derlendi; hangi testin hangi bozmaya ait olduğu adından okunur.

## Etkilenen modüller

- **Backend:** `BackgroundJobs/Chains` (bekçi), `BackgroundJobs/Timeouts` (telafi), `Monitoring` (son sonuçlar, donma kararı, yoklama), `AdminMaintenanceService`, `Skinora.Shared/BackgroundJobs/RestartRecoveryGate.cs`, Transactions (`DeadlineScannerJob`, `TimeoutExecutor`, `TimeoutFreezeService`, `OutgoingTransferDispatchJob`, `TransactionDetailService`), Platform (`HeartbeatJob`).
- **Steam servisi:** `PlatformSession.ts`, `PartnerInventoryFetcher.ts`, `index.ts`. **TRON servisi:** `metrics.ts`, `index.ts`.
- **Alarm:** `infra/grafana/provisioning/alerting/rules.yml` (iki yeni kritik para kuralı: 47; dört kural köprülendi).

## Kabul kriterleri

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Ölü kilit, kapatılmış iş, aynı anda iki bekçi, normal akışta hiç tetiklememe | ✓ | `RecurringJobRescueTests` (gerçek SQL Server) |
| 2 | Bilerek kapatılan iş açılmaz; para işleri iki koşuda zararsız | ✓ | `AJobClosedOnPurpose_StaysClosed` (3), `RescuedMoneyJobTests` (5) |
| 3 | Cevapsız girişte yenileme biter, gösterge düşer, okuma "okunamadı" | ✓ | `sessionLoginTimeout.test.ts`, `PlatformSession.test.ts` |
| 4 | TRON uyuşmazlığı ilk redde kritik; ağlar karışmaz | ✓ | `A_Service_With_Another_Hot_Wallet…` (iki ağ), `AdminMoneyAlarmRule_ExplainsTheTronWalletMismatchKind` |
| 5 | Sayaçlar açılışta 0; listede olmayan kural testi kırar | ✓ | `alertRuleWiring.test.ts`, `AlarmCounterPrimingTests` |
| 6 | Açık alarm yeniden başlatmada sönmez; kayıt yoksa bilinmeyen | ✓ | `LastResultTests`, `LastResultStoreTests`, `Host_KeepsTheLastResults…` |
| 7 | T230 notları S4-1…S4-6 | ✓ (tur 1 düzeltmesiyle) | `FrozenTimeoutReleaseTests.LiveSources`, `Settlement_Countdown_*`, 09 §13.6; başka yöneticinin değişikliği: bulgu 1 |
| 8 | Telafi başarana kadar yinelenir, iki kez uzatmaz, alarm verir, öteki işler durmaz | ✓ (tur 1 düzeltmesiyle) | `RestartRecoveryRetryTests` (12), bulgu 2 ve 3, `Release_Waits_For_A_Recovery…`, `Host_GivesTheRecoveryGate…` |
| 9 | `IsInOutage`, `LastProbeHealthy`, `ITimeoutFreezeService` imzaları ve anlamları aynı | ✓ | Arayüzde yalnız açıklama değişti |

## Bozmalar

Her bozma tek başına uygulandı, ilgili testler koştu, geri alındı.

| # | Bozma | Kırmızı |
|---|---|---|
| 1a | Kilit içinde yeniden okuma yok | 3 |
| 1b | Açılışta bekleme süresi yok | 1 |
| 1c | Son turun sürüp sürmediğine bakılmaz | 1 |
| 1d | İşin kilidi ölüyken devam edilmez | 1 |
| 1e | İşin kilidi için 2 dakika beklenmez | 1 |
| 1f | Hatasız kapalı iş de açılır | 2 |
| 1g | Bekçi kilidi alınmaz | 1 |
| 1h | "Zamanlayıcı durdu" göstergesi bekçi işi koyunca hemen düşer | 1 |
| 2a | Girişte sınır yok | 2 |
| 2b | Okuma yenilemeyi sınırsız bekler | 1 |
| 2c | Başarısız girişte eski çerezler kalır | 3 |
| 2d | Canlı oturum ilk cevapsız girişte "ayakta" kalır | 2 |
| 3a | Alarm çağrısı yok | 1 |
| 3b | Ağ ayrımı yok | 1 |
| 4a | Sayaç 0 yazılmaz | 1 |
| 4b | `index.ts` çağırmaz | 1 |
| 4c | Listede olmayan etiketli sayaç kurala bağlanır | 1 |
| 5a | Geri yükleme yok | 3 |
| 5b / 5c | Taze sonuç ezilir (sıcak cüzdan / mutabakat) | 1 / 1 |
| 5d / 5e | Artık izlenmeyen de yüklenir (mutabakat / sıcak cüzdan) | 1 / 1 |
| 5f | Depo hatası denetimi durdurur | 1 |
| 5g / 5h | Konağa kayıt yok (yükleyici / depo) | 1 / 1 |
| 5i | Kural anlık değeri okur | 1 |
| 6a | Tür satırı yeniden okunmaz | 1 |
| 6b / 6c | Yönetici yolunda yalnız algılanmış kesinti sayılır (bakım / bekletme) | 2 / 1 |
| 6d | Yineleme yok | 1 |
| 6e | Her çakışma yinelenir | 1 |
| 6f | Ağsız satır TRON sayılmaz | 1 |
| 6g / 6h | Teslimden sonra donma gösterilir / saklanan süre gösterilir | 1 / 1 |
| 7a / 7b | Tarayıcı / zaman aşımı işi bayrağa bakmaz | 1 / 1 |
| 7c | Heartbeat beklerken yazar | 1 |
| 7d / 7k | Yoklama bayrağa bakmaz / ona verilmez | 1 / 2 |
| 7e | Telafi tek işlemde yazılmaz | 1 |
| 7f | Yineleme yok | 1 |
| 7g | Aşamaya giriş anına bakılmaz | 4 |
| 7h | Arada donan satırın kalan süresi düzeltilmez | 2 |
| 7i / 7j | Bayrak kalkmaz / konağa kaydedilmez | 1 / 2 |

1f ve 6f ilk koşuda yeşil kaldı, ikisi de denemenin kendi hatasıydı: 1f yanlış test süzgeciyle koştu, 6f'de bozma işleç önceliği yüzünden davranışı değiştirmiyordu. Düzeltilip yinelendi, ikisi de kırmızı; test ya da üretim kodu değişmedi.

Bozmalar taban yenilenmeden önceki commit'lerde, ayrı çalışma ağaçlarında koştu; T224 backend koduna dokunmadı.

## Test sonuçları

| Koşu | Sonuç |
|---|---|
| Birim testlerin tamamı (CI süzgeci) | 3.651/3.651 |
| Düzenli iş bekçisi, zincirler, süre telafisi, donma, bakım, yoklama, sonucu belirsiz gönderim, son sonuç, konak bağlantısı (API) | 236/236 |
| Süre işleri ve işlem ayrıntısı (Transactions) | 149/149 |
| Heartbeat (Platform) | 7/7 |
| Steam servisi / TRON servisi (T224'ün paketleriyle) | 438/438 · 1001/1001; tip, lint, biçim temiz |
| `scripts/grafana` | 39/39 |
| `dotnet format` | temiz |

Değişen eski testler, hepsi yeni davranış için: `JobChainAlarmTests` ve `NotificationAlertingProvisioningTests` (yeni kurallar, köprülenen sorgular), `UnknownOutcomeSenderTests` (TRON alarmı beklenir), `FrozenTimeoutReleaseTests` (yalnız yardımcılar). Üç test sınıfı ortak göstergeler yüzünden aynı koleksiyona alındı. Silinen ya da zayıflatılan test yok. Öteki entegrasyon sınıfları CI'a kaldı.

## Kolların birleşmesi

**Süre telafisi ve pazar yerinin siparişleri (T194):**

- Yinelenen metot `IRestartRecoveryService.RunAsync`'tir; `TimeoutSchedulerStartupHook.TryRecoverAsync` açılışta bir kez, sonra başarana kadar 10 sn'de bir çağırır.
- Kesintinin kimliği `SystemHeartbeats.LastHeartbeat` değeridir: başarılı deneme yazana kadar hiç değişmez. `outage = now − LastHeartbeat` ise her denemede büyür, kimlik olarak kullanılmaz.
- **Kural:** aynı kesinti (aynı `LastHeartbeat`) için `_waitingOrders.ExtendAsync(outage)` en çok bir kez çalışır; P2P telafisinin yinelemesi siparişleri yeniden uzatmaz. T194'te bu adım P2P bölümü hata verse de bir kez koşar ve hata yine yukarı çıkar.
- Dokunulan yer: `RunAsync`'te uzatma döngüsü, denetim kaydı ve heartbeat artık `BeginTransactionAsync … CommitAsync` içindedir. T194'ün satırı bu işlemin **dışında** kalmalı; yoksa P2P hatası onu da geri alır ve sonraki deneme yeniden uzatır. Testini birleşmede pazar yeri oturumu koyar.
- Pazar yerinin süreye göre karar veren işleri de `RestartRecoveryGate.IsPending`'e bakmalı.

**Öteki noktalar:**

- Kurucuların sonuna isteğe bağlı parametre eklendi: `PlatformHealthProbeJob`, `FrozenTimeoutReconciler`, `DeadlineScannerJob`, `TimeoutExecutor`, `HeartbeatJob` ve iki gözlemci. `TimeoutFreezeService.GetActiveDeadline` ve `ComputeRemainingSeconds` `public` oldu.
- Pazar yerindeki "platform hesabında süre sınırı yok" testi artık yanlıştır. O koldaki `refreshing` özelliği alınmadı.
- Para kuralı sayısı burada 47; birleşmede iki kolun listesi toplanır.
- Pazar yerinin düzenli işleri bekçiye kendiliğinden girer; iki kez koşmaya dayanıklı olmalıdırlar.

## Gerçek uç

Yok: dış istek atan kodun isteği değişmedi. Madde 2 var olan girişin çevresine yalnız süre sınırı koyar. Steam, zincir ve sunucuya bağlanılmadı.

## Altyapı değişiklikleri

- Migration: yok. Saklanan sonuçlar Hangfire'ın var olan tablosundadır.
- Ayar: `appsettings.json`'da bekçi için düzenli işin bekleme süresi; telafi yineleme aralığı (`RecoveryRetrySeconds`, varsayılan 10). İkisi de varsayılanla çalışır.
- Docker: yok. Grafana kuralları kurulumda yenilenir.

## Bilinen sınırlar

- Telafi beklerken bekletme kaldırılamaz ve bakım kapatılamaz; yönetici birkaç saniye ile, hata sürüyorsa hata giderilene kadar bekler. Ödeme uyarısı işi bayrağa bakmaz: uyarı erken gidebilir.
- Başka yöneticinin araya girdiği bakım değişikliği API'de genel 500 hatası olarak döner (ayar çakışması önceden de böyleydi); hiçbir şey yazılmaz.
- TRON'da sıcak cüzdan adresi backend'de hiç tanımlı değilse bekleyiş hâlâ alarmsızdır (backlog `TronWalletNotConfiguredIsSilent`).
- Yeniden başlatmada `admin-money-alarm-raised` ve sağlık izleyicisinin durumu yine unutulur. İlk kurulumda saklı sonuç yoktur. Backend 2 saatten uzun kapalı kaldıysa `hot-wallet-monitor-stale` açılışta bir kez çalabilir.
- Düzenli işin kilidini tutan Hangfire zamanlayıcısı yaşıyor ama 2 dakikadan uzun takılmışsa o tur iki kez koşabilir; para işlerinin kendi kilidi ve satır damgası bunu zararsız kılar. İki bekçi arasında bu artık olmaz.

## Emin olunmayan

- **Saklama yeri.** Talimat "yeni tablo gerekirse dur" diyordu. Tablo eklenmedi, Hangfire'ın deposu kullanıldı; veritabanındadır ama alan tablosu değildir. Ayrı tablo istenirse değişecek tek yer `HangfireLastResultStore`'dur.
- Açılış gecikmesinin süreleri kaynak koddan hesaplandı, ölçülmedi.

## Belgeler

05 §4.4, §5.1, §9.2, §9.3 (v3.100) · 07 §7.5, §9.22, §9.31 (v4.68) · 08 §2.4.1, §2.7, §3.3b (v3.92) · 09 §13.4–§13.6 (v1.12) · DEPLOY_RUNBOOK §C.3, §J, §P.4, §Q.4, §R · doküman geçmişi, backlog (7 kapandı, 1 açık yeni satır: T227 ile birlikte 106 aktif / 214 çözülmüş), durum tablosu, proje hafızası.

## Commit ve PR

- Madde başına ayrı commit, ardından belgeler ve bu rapor. Tur 1 düzeltmeleri bulgu başına ayrı commit'tir; ardından T227 birleşmiş taban bu dala alındı (kod kendiliğinden birleşti, yalnız belgeler elle; birim testlerin tamamı ve ilgili sınıflar birleşmiş kodla yeniden koştu). Dal, T224 birleşince yeni tabana alındı; kod çakışmadı, yalnız belgeler elle birleşti.
- PR: #479 → `feature/p2p-canli`
- CI: yapım ajanı izlemez.

## Notlar

- Çalışma ağacı başlangıçta temizdi. Ana dal CI'ının son üç koşusu yeşil: 52738787601, 52738787678, 52735665917.
- Dış varsayım: Hangfire 1.8.18'in kilit adları, altı hatada kapatma ve bekleme davranışı. Paket sürümü değişirse `RecurringJobRescueTests` yeniden koşulmalı.
