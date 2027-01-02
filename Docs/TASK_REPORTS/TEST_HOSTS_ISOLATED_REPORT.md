# Aynı anda açılan test sunucuları birbirini etkilemesin — rapor

Dal `fix/test-hosts-isolated`, taban `feature/pazar-yeri`. Plan görevi değildir. Durum: ortak kısım PR #485'te doğrulandı (fcfbe8c8); fiyat testi düzeltmesi yönetici incelemesinde.

## Kök nedenler

| CI'da düşen | Kök neden | Kanıt |
|---|---|---|
| `HangfireTests`, altı test (koşu 53137372601) | `AddHangfire` depoyu `JobStorage.Current`'tan verir; o sırada başka sunucu kendi deposunu oraya yazdıysa, iki sunucu tek depoyu kullanır. Biri kapanınca öteki kapalı depoda kalır. Ayrıca statik `RecurringJob`, süreçteki **ilk** sunucunun deposunu sonsuza dek tutar. | Eski kodla birlikte açılan dört sunucunun dördü aynı depoyu aldı; ikinci sunucunun yinelenen işi `ObjectDisposedException` verdi. |
| `HealthyChains_AreNeitherRescuedNorRevived` (koşu 53132307666) | Hangfire işi kuyrukta "alındı" diye işaretler, **sonra** statik günlük sağlayıcısından kaydedici ister (`SqlServerTimeoutJob`). Sağlayıcı kapanmış bir sunucununsa hata çıkar; iş "alındı" kalır ve 5 dakika kimse almaz. | Günlükte zincir testi başlarken (11.54.18–19) `SharedSecretFilesHostTests` kendi kaydedicisiyle açılıp kapandı. Yerelde üretildi: kuyruk satırları `FetchedAt` dolu, iş `Enqueued`, 50 saniye boyunca değişmedi. |
| `AHost_Starts_AfterAnotherHostLeftItsDisposedLoggers` (koşu 53170347581, PR #479) | Aynı neden, başka an: `JobChainHost` kurucusu sağlayıcıyı sıfırladıktan sonra, `new BackgroundJobClient` satırına gelmeden başka sunucu kendi sağlayıcısını yazıp kapandı. | Yığın `CoreBackgroundJobFactory..ctor` → `LoggerFactory.CreateLogger`; aynı anda `SharedSecretFilesHostTests` koşuyordu. |
| `HealthyChains…`, ikinci kez (koşu 53189176481, P2P kolu) | Aynı neden. İşçiler durmadı: aldıkları her işi kaybettiler. `SharedSecretFilesHostTests` 19.59.41'de koştu; 24. halka 19.59.42'de kayboldu. Sonra açılan sunucular (20.00.18–35) Hangfire'ı hiç kurmadığı için (günlükte "No service for type 'Hangfire.JobStorage'") kapalı sağlayıcı yerinde kaldı ve bekçinin 2 dakika sonra koyduğu 25. halka da aynı yere düştü. | Aynı sıra yerelde eski kodla üretildi: 24. halka ve 120 sn sonraki halka `Enqueued`, ikisinin de `FetchedAt`'i dolu, altı hata da `SqlServerTimeoutJob..ctor`, beş işçi iş parçacığı da ayakta. `6a53ad47` ile aynı sıra kesintisiz geçti. |
| `ALinkWhoseClaimFailedOnce…` (koşu 53200630229, P2P kolu) | Aynı neden: alınıp kaybolan halka 5 dakika "canlı" sayılır, testin 120 saniyesi yetmez. `SharedSecretFilesHostTests` testin içinde, 21.43.00'da koştu. | Eski kodla üretildi: "did not settle on one chain within 120 s", canlı halka 2, birinin `FetchedAt`'i 2,5 dakika önceden dolu. `6a53ad47` ile tek zincire indi. CI'daki ikinci halkanın kendisi dökümde yok; onun da böyle kaybolduğu çıkarımdır. |
| `ALinkWhoseClaimFailedOnce…`, ikinci kez (koşu 53210104310, P2P kolu) | Aynı neden. `SharedSecretFilesHostTests` 22.59.36–38'de koştu; 22.59.38'den sonraki 14 halkanın hepsi yalnız `Enqueued`. | Günlükten doğrulandı; belirti yukarıdaki üretimlerle aynı. |
| `AJobHangfireSwitchedOff…` (koşu 53206132666, P2P kolu) | Belirti ve zaman uyuyor, neden kanıtlanmadı. Test 22.29.23–22.30.58; `SharedSecretFilesHostTests` 22.29.28–29'da, son bekleme başlarken koştu. | Yalnız zaman çakışması; döküm işin durumunu yazmıyor, bu test ayrıca üretilmedi. |
| `HealthyChains…` (koşu 52821106509, 30 Aralık) | Büyük olasılıkla aynı neden (kanıtlanmadı). `SharedSecretFilesHostTests` 19.43.13'te bitti, test o sırada bekliyordu. | Yalnız zaman çakışması. |
| "Collection was modified" (backlog `ParallelTestHostsShareHangfireFilters`) | Bir sunucu genel süzgeç listesini dolaşırken öteki kilitsiz ekleme yapıyor. | Eski kodla 20.000 turda 21 hata. |

## Başka nedenle düşen test: bakılan fiyat (sunucu düzeltmesi bunu kapsamaz)

`MarketplacePriceJobInstancesTests.A_Looked_At_Price_Comes_Within_Seconds_Although_The_Backlog_Is_Full` (koşu 53179512370): "nobody asked within 50 s".

**Kendi sunucusu o 50 saniyede:** ilk tur çalıştı, yedi istek de soruldu; düşen, ondan sonraki "bakılan ürün soruldu mu" beklemesi. O aralıkta (18.57.04–57.56) başka sunucu açılmadı; kendi kaydedicisini koyan sınıflar 9 dakika önce bitmişti. Yani günlük sağlayıcısı nedeni değil.

**Bulunan neden:** test, yedinci isteği görünce ürüne bakar; ilk tur o anda daha bitmemiştir ve kilidi elindedir. Bakışın kuyruğa koyduğu tur kilidi alamayınca iptal edilir (`Deleted — Canceled by filter 'SkipWhenRunningAttribute'`). Testte 10 saniyelik yinelenen tur kurulu olmadığından kimse bir daha sormaz.

| Ölçüm (geçici test, depoda yok) | Düzeltmeden önce (`281a16f8`) | Düzeltmeyle (`6a53ad47`) |
|---|---|---|
| İlk turun sonu 3 sn uzatıldı, yinelenen tur yok | düştü, iş iptal | düştü, iş iptal |
| Aynısı, 10 saniyede bir tur taklit edildi | geçti | geçti |
| Hiç dokunmadan 60 tur | 1 kayıp, iş iptal | 1 kayıp, iş iptal |

CI'daki düşüşün tam olarak bu olduğu **kanıtlanmadı**: o sunucunun günlüğü işin durumunu yazmıyor. Mekanizma dokunmadan üretildi, belirti aynı.

**Üretimde:** olabilir, para işi değildir. Bakış kaybolmaz, sonraki 10 saniyelik tur sorar; fiyat bir tur geç gelir. Ürün değiştirilmedi, backlog `LookedAtPriceSkippedWhileRunEnds` açık.

**Test düzeltildi (ayrı commit):** ürüne bakmadan önce ilk turun gerçekten bitmesini (iş `Succeeded`) bekler. Süre sınırları ve iddialar aynı. Test artık "tur biterken bakma" anını ölçmez.

## ⚠ PARA — Üretimde olabilir mi

**Testlerdeki neden: hayır.** Çalışan sunucunun günlük sağlayıcısının kapanmış olması gerekir; üretimde tek sunucu vardır ve sağlayıcı onunla yaşar. `Program.cs`'in kaydedicisi (Serilog) kapandıktan sonra da, yazarken hata alınca da işi düşürmez (aşağıda ölçüldü). Dördüncü zincir (PR #476) gerekmez: üç zincirle üretildi.

**Aynı sonuç, başka nedenle: evet.** Veritabanı bağlantısı bir iş kuyruktan alınırken koparsa o tek iş **5 dakika** kimseye görünmez. Kaybolmaz, bir kez çalışır. İşçiler durmaz, öteki işler sürer. Bu dalda ürün koduna dokunulmadı; düzeltmesi P2P kolunda yapılacak (backlog `FetchedJobInvisibleForFiveMinutes`).

Ölçüm: gerçek SQL Server deposu, üretimin süreleri (görünmezlik 5 dk, kuyruk yoklaması 15 sn — `appsettings.json` `Hangfire:PollingIntervalSeconds` = 15, `HangfireModule`'da `QueuePollInterval`; compose dosyalarında değiştiren yok —, bekçi 10 sn / 2 dk), 5 işçi, araya konan TCP aktarıcısı; ortak sunucuya dokunulmadı. Her satır **bir** koşudur.

| Hâl | İşçiler | Ne kadar sürdü |
|---|---|---|
| Alma yanıtı yolda kayboldu (tek iş) | ayakta | `FetchedAt` dolu, iş `Enqueued`; **300,8 sn** sonra bir kez çalıştı |
| İş alındı, `Processing` olmadan bağlantı 90 sn koptu (geri bırakma da düştü) | ayakta | **300,2 sn** sonra bir kez çalıştı; bağlantı geldikten sonra 3,5 dk daha bekledi |
| Alma yanıtı kayboldu (zincir halkası) | ayakta | O zincir 122 sn durdu, bekçi diriltti; öteki ikisi sürdü |
| Bağlantı 60 sn reddedildi | ayakta | Döndükten 28–29 sn sonra |
| Bağlantı 300 sn reddedildi | ayakta | Döndükten 76 sn sonra. Hangfire her hatada daha uzun bekler (n² sn, koddan: en çok 5 dk); uzun kesintide dönüş 5 dakikayı bulabilir |
| 60 sn yanıtsız bağlantı (paketler kayboldu) | ayakta | 4, 29 ve 64 sn; üçüncüsünün halkası kuyrukta takılı kaldı, zinciri bekçi diriltti |
| Kaydedici **istenince** hata (20 sn) | ayakta | O sırada alınan üç iş takıldı; zincirler 104–106 sn sonra, bekçiyle |
| Kaydediciye **yazınca** hata (Serilog değil, çıplak sağlayıcı) | ayakta | Hangfire'ın zamanlayıcısı **kalıcı öldü**: 5,5 dakikada 11 tur (bekçi 30 saniyede bir koydu); düzelince de dönmedi |
| Aynısı üretimin Serilog'uyla (çıkışı ve zenginleştiricisi hata veriyor, bağlantı da kopuyor) | ayakta | 1 sn; Serilog hatayı yutar |

**Para işlerine etkisi (süreler ölçüm, eşleme koddan):**

- **Olay kuyruğu** (ödeme kesinleşti, satıcı ödemesi/iade gitti): zinciri bekçi diriltir, yaklaşık 2 dakika gecikir.
- **Ödeme süresi dolması:** işi 5 dakika bekler ama süre tarayıcısı 30 saniyede bir aynı satırlara da bakar. Tarayıcının halkası takılırsa 2 dakika.
- **Ödeme süresi uyarısı:** yedeği yoktur, 5 dakika geç gider.
- **Düzenli para işleri** (ödeme gönderimi, onay, teslim doğrulaması): takılan o turdur; zamanlayıcı sonraki turu ayrı iş olarak koyar, gecikme bir tur (10 sn – 1 dk; mutabakat ve günlük işler 5 dk).
- **Hata alıp yeniden denenecek işler** de aynı 5 dakikaya düşebilir.

**Bugün fark eden alarm yok.** `job-chain-stopped` 5 dakika sessizlik + 1 dakika ister, bekçi 2. dakikada dirilttiği için çalmaz; tek seferlik iş için hiçbir ölçüm yok. Kalan tek iz, zincirlerde backend günlüğündeki `had not run since … a new link was queued` satırı ve `…job_chain_revived_total` sayacı (sayaca bağlı alarm yok). `job-scheduler-stalled` kuyruğa konmamış işe bakar, alınıp kaybolana değil. Bütün işçiler gerçekten dursaydı `job-chain-stopped` 6–7. dakikada çalardı (kuraldan okundu, denenmedi).

**Kanıtlanmadı:** gerçek bir ağ kopmasının bu ana denk gelme sıklığı; 5 dakikadan uzun kesintide dönüş süresi; Loki ya da konsol çıkışının kendisi yerine yapay hatalı çıkış denendi.

## Envanter: süreç genelinde paylaşılan durum

| Ne | Yazan | Okuyan | Çakışınca | Sonuç |
|---|---|---|---|---|
| `JobStorage.Current` | her `HangfireBypassFactory` sunucusu | DI'daki `JobStorage`, statik `RecurringJob` | başka sunucunun (kapalı) deposu | **Düzeltildi:** depo sunucunun kendi kaydı |
| Statik `RecurringJob` | ilk kullanan | bütün `AddOrUpdateRecurring` çağrıları | işler ilk sunucunun deposuna gider | **Düzeltildi:** DI'daki `IRecurringJobManager` |
| Statik `BackgroundJob` | — | kullanan yok | — | — |
| Hangfire `LogProvider` | her sunucu, `JobChainHost`, bir test | Hangfire'ın bütün iç nesneleri, iş ortasında | alınan iş 5 dk kaybolur, kurucu hata verir | **Düzeltildi:** test sürecinde bir kez, hiç kapanmayan sağlayıcı |
| `JobActivator.Current` | her sunucu | DI'daki `JobActivator` | işler başka sunucunun servisleriyle çözülür | **Düzeltildi:** sunucunun kendi kaydı |
| `GlobalJobFilters` / `JobFilterProviders` | `AddHangfireModule`, `HangfireBypassFactory` | bütün istemci ve sunucular | "Collection was modified" | **Düzeltildi:** tek kilit (aşağıda) |
| Hangfire serileştirme ayarları | her sunucu | bütün serileştirme | koşu ortasında biçim değişir (hata görülmedi) | **Düzeltildi:** bir kez, derleme yüklenirken |
| `DashboardRoutes.Routes` | Hangfire, yalnız ilk yüklemede | panel | — | Dokunulmadı |
| Serilog `Log.Logger` | her sunucunun `UseSerilog`'u | bütün sunucuların günlüğü, istek satırları | satırlar kaybolur ya da başkasına gider | Okuyan iki test PR #475'te düzeltiliyor; burada dokunulmadı |
| `Console.SetOut` | aynı iki günlük testi | konsola yazan herkes | başka sunucunun satırları karışır | PR #475 kaldırıyor |
| Ortam değişkenleri | `SharedSecretFilesTests`, `ThirdPartyCredentialFilesTests`; derleme yüklenirken `JobChainKeeper__IntervalSeconds` | yapılandırma | — | Adlar teste özgü rastgele önekli; öteki sabit. Sorun yok |
| EF model kaydı (`AppDbContext._moduleAssemblies`) | modül kayıtları, kilitli | ilk model kurulumu | eksik model önbelleğe girer | Önceden çözülmüş: hepsi derleme yüklenirken |
| Prometheus serileri | gözlemciler | birkaç gözlemci testi | başka testin artışı sayılır | Kesin sayı bekleyenlerin serilerini aynı anda yazan başka entegrasyon testi bulunmadı. Sorun yok |
| `SqlConnection.ClearAllPools()` | her veritabanı testi kapanırken | bütün bağlantı havuzları | boştaki bağlantılar yeniden açılır | Yalnız yavaşlatır |
| Testlerdeki statik listeler ve sayaçlar | tek sınıf (sınıf içi sıralı) | aynı sınıf | — | Sorun yok |

**Süzgeçler neden sunucu başına değil:** Hangfire'ın kendi kodu (`ContinuationsSupportAttribute`) genel listeyi doğrudan okur; sunucu başına liste üretimde bir yolu süzgeçsiz bırakabilirdi. İçerik her sunucuda aynı olduğundan tek kurulum ve kilit yeter: her sunucu listeyi okumadan önce kilitten geçer, yalnız ilki ekler.

## Üretim kodundaki değişiklik

- `HangfireBackgroundJobScheduler.AddOrUpdateRecurring` statik `RecurringJob` yerine DI'daki `IRecurringJobManager`'ı kullanır. Üretimde aynı depo, aynı süzgeçler, aynı saat dilimi (UTC) ve aynı kuyruktur; tek sunucuda fark yoktur.
- Süzgeç kurulumu `HangfireModule.InstallJobFilters`'ta toplandı (`JobChainFilter.Register` kalktı). Aynı iki iş aynı sırayla, tek kilit altında.

## Testler

Yeni: `ParallelHostsTests` (6) ve `RunningJobsBesideOtherHostsTests` (1). Değişen mevcut testler (hiçbiri gevşemedi, silinen yok):

- `AHost_Starts_AfterAnotherHostLeftItsDisposedLoggers`: statik sağlayıcıyı elle bozmak yerine gerçek bir sunucuyu kendi kaydedicisiyle açıp kapatır. Eski hâli, yanında koşan testleri kendisi bozuyordu.
- `A_Looked_At_Price_Comes_Within_Seconds…` (ayrı commit, pazar yerine özgü): yukarıdaki bekleme.
- `JobChainHost.HistoryAsync` (ayrı commit): hata dökümü canlı halkaları 30 sınırından bağımsız, kuyruktan alındıkları saatle yazar; kendi testi `JobChainHistoryTests`.
- `JobChainHost`, `JobChainKeeperTests`, `JobChainAlarmTests`: yalnız yeni bağımlılığın kaydı; iddialar aynı.

Bilinen küçük kayıp: test sunucularında Hangfire'ın kendi iç satırları artık hiçbir günlüğe yazılmaz. Önceden hangi sunucunun günlüğüne düşeceği rastlantıydı.

| Bozma (tek başına geri alınan) | Kırmızıya dönen |
|---|---|
| Sunucunun kendi deposu | `HostsOpenedTogether…`, `AHost_LeavesHangfiresStaticsAlone` |
| Günlük sağlayıcısına dokunmama | `JobsKeepRunning…`, `AHost_Starts…`, `HangfiresObjects_CanBeCreated…` |
| Sunucunun kendi etkinleştiricisi | `AHost_LeavesHangfiresStaticsAlone` |
| DI'daki yinelenen iş yöneticisi | `RecurringJobs_GoToTheirOwnHost…` |
| Süzgeç kilidi | `HostsConfiguredTogether…` |

**Yerel koşular** (kol alındıktan sonra, `f34d0e73`, Release, gerçek SQL Server):

| Bölüm | Sonuç |
|---|---|
| Bakılan fiyat testi, dokunmadan 60 tur | 60/60 |
| T194'ün sunucu açan testleri | 91/91 |
| Zincir, kurtarma ve alarm testleri | 31/31 |
| Giden satır testleri, iki dilim | 890 saniyelik sınıra takıldı; o ana kadar 67 ve 72 test geçti, kırmızı yok. Takılma değil, yavaşlık |
| Kalan API testleri | Yerelde yarıda bırakıldı (test sırası P2P koluna verildi); PR'ın CI'ı koşar |

Ortak üç commit ayrıca PR #485'te bağımsız doğrulandı ve o PR'ın CI'ı yeşildi (API entegrasyon 1886/1886). O koşu P2P kolundadır, bu dalın yerine geçmez.

## Emin olmadıklarım

- İlk zincir düşüşünün (53132307666) günlüğünde Hangfire'ın hata satırı yok (o sunucunun günlüğü kapalıydı). Bağ, zaman çakışması ve yereldeki birebir üretimle kuruldu.
- Yalnız birim testlerini ve entegrasyon testlerini **birlikte** koşan biri, sunucu açmadan genel süzgeç listesini okuyan birim testlerinde (`DelayedJobRescuerTests`) çok küçük bir yarışı hâlâ görebilir; CI ikisini ayrı adımda koşar.
