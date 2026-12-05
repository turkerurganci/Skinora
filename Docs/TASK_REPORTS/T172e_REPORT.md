# T172e — Bildirim teslim satırları kaybolmaz

**Faz:** F9 | **Durum:** ✓ Tamamlandı — doğrulama tur 1 ✗ FAIL → düzeltildi, tur 2 ✓ PASS (HEAD `1946c073`), S4 notları kapanışta işlendi | **Tarih:** 2026-12-05

**Kaynak:** T172 prova sonucu doğrulama raporu tur 1, ürün bulgusu 1 (2026-12-05). Sıra: S18 (gerçek Steam teslimatı) ve T173'ten önce (proje sahibi kararı 2026-12-05, modal).

> **Devir notu:** İlk yapımcı ajan işin ortasında API kimlik hatasıyla öldü; commit, rapor ve doküman yazamadı. İkinci yapımcı worktree'deki commit edilmemiş kısmi işi devraldı, kabul kriterlerine karşı okudu, derleyip testleri kendisi koştu; düzeltip tamamladı (aşağıda "Devralınan işte değişenler").

---

## Hata (olgu)

`NotificationDispatcher` teslim satırını DbContext'e ekleyip **kaydetmeden** `NotificationDeliveryJob`'u kuyruğa koyuyordu. Outbox dispatcher'ın tek `SaveChanges`'ından önce çalışan bir Hangfire işçisi satırı bulamıyor, "not found — job skipped" deyip çıkıyordu; `PENDING` satırı yeniden deneyen bir şey yoktu. T172 provasında kullanıcı bildirimlerinin ve admin e-postalarının (`ADMIN_PAYMENT_FAILURE`, `ADMIN_PLATFORM_OUTAGE`) bir kısmı `PENDING`, `AttemptCount = 0` kaldı (S5.2, S5.3, S5.4, S5.11, S6.5, S7.4, S15.3).

## Yapılan İşler

- **Commit'ten sonra kuyruk — `NotificationDeliveryEnqueueInterceptor`** (EF `SaveChangesInterceptor` + `IDbTransactionInterceptor`, singleton, bağlam başına durum `ConditionalWeakTable`'da): `SavingChanges`'ta eklenen `PENDING` teslim satırlarının kimliklerini yakalar; `SavedChanges`'ta açık işlem yoksa (kaydın kendi işlemi commit olmuştur) kuyruğa koyar, açık işlem varsa `TransactionCommitted`'a kadar bekletir. Başarısız/iptal kayıt, geri alınan işlem, ve Commit/Rollback olmadan dispose edilip yeni işlem başlatılan bağlam → hiçbir şey kuyruğa girmez. Zamanlayıcı hatası kaydı bozmaz (satır commit olmuştur; süpürücü yakalar).
- **Dağıtıcı:** kuyruğa koyma kaldırıldı; `IBackgroundJobScheduler` bağımlılığı düştü. Satırı yine ekler, kaydetmez (outbox iş birimi atomikliği korunur).
- **İş (`NotificationDeliveryJob`):**
  - Satır yoksa uyarı logu + `row_missing` metriği (sessiz değil).
  - Süpürücünün göndermeden kapattığı satır (`FAILED` + `AttemptCount = 0`) hiçbir koşuda gönderilmez.
  - İlk deneme tek işe aittir: `attemptNumber == 1` iken satır `PENDING`/`AttemptCount = 0` değilse çıkar; göndermeden önce `AttemptCount`'u artırıp kaydeder — kayıt satırın `RowVersion`'ıyla korunur, eşzamanlılık hatasında göndermeden çıkar. Hangfire yeniden denemeleri (`attemptNumber > 1`) işi alanın devamıdır.
- **Süpürücü (`NotificationDeliverySweepJob`, `notification-delivery-sweep`, `*/2 * * * *`, `[AutomaticRetry(Attempts = 0)]`):** yalnız `PENDING AND AttemptCount = 0` satırlar. `UpdatedAt` ≥ `MinAge` (2 dk) önce → koşullu tek `UPDATE` ile `UpdatedAt` damgalanır, yeni iş kuyruğa girer (satır `MinAge` başına en çok bir kez). `CreatedAt` > `MaxAge` (12 sa) → koşullu tek `UPDATE` ile `FAILED` + `LastError = EXPIRED_NOT_SENT: ...`, `AttemptCount = 0` kalır. Uyarı logu (satır kimlikleriyle) + metrik. Ayarlar `NotificationDeliverySweep:MinAgeSeconds|MaxAgeHours|BatchSize`.
- **Kayıt:** `NotificationsModule` kesiciyi `ConfigureDbContext<AppDbContext>` ile ekler, süpürücü + seçenekler + varsayılan (Null) gözlemciyi kaydeder; API host'u `PrometheusNotificationDeliveryObserver`'ı modülden önce kaydeder ve `NotificationDeliverySweepJobRegistrar` (hosted service, `RefreshTokenCleanupJobRegistrar` düzeni) ile tekrarlayan işi kurar.
- **Metrikler:** `skinora_backend_notification_delivery_requeued_total`, `..._expired_total`, `..._row_missing_total` (etiketsiz, ilk kazımada 0).
- **Belgeler:** 05 v3.44 yeni §7.6; 09 v1.6 §13.5 iki kural satırı; DEPLOY_RUNBOOK yeni §P.8; DOC_CHANGELOG (üç bölüm); IMPLEMENTATION_STATUS ⏳ + STATUS_CHANGELOG; repo memory.

## Eski `PENDING` satırlar için davranış — gerekçe

**Seçim: 12 saatten eski, hiç denenmemiş satırlar göndermeden kapatılır** (`FAILED`, `LastError` `EXPIRED_NOT_SENT:` ile başlar, `AttemptCount = 0`); daha yeniler gönderilir.

- 12 saat işlemin en uzun adım penceresidir (teslim; sahip kararı 2026-10-04). Daha eski bir bildirim zamanında bir eylem başlatamaz; göndermek yanıltır (deneme DB'sinde çoktan iptal/tamamlanmış işlemler için "ödeme penceresi açıldı", "alıcı kabul etti" gibi satırlar günlerdir bekliyor).
- Platform içi kopya (`Notifications` satırı) gelen kutusunda kalır; kullanıcı bilgiyi kaybetmez.
- Satır başına admin uyarısı yok: birikmiş satırlar ortak günlük e-posta kotasını tüketirdi. Görünürlük uyarı logu (kimliklerle) + `expired_total`.
- `FAILED` seçildi (yeni durum değeri değil): şema/CHECK değişikliği gerekmiyor (`FAILED` → `LastError NOT NULL` zaten sağlanıyor), migration yok; `AttemptCount = 0` + `EXPIRED_NOT_SENT` öneki onu gerçek gönderim hatasından ayırır.
- Deneme yayınında ilk açılışta tek seferlik `closed … unsent` uyarısı beklenir (runbook §P.8).

## Etkilenen Modüller / Dosyalar

- **Notifications:** `Application/Notifications/NotificationDispatcher.cs`, `Application/Channels/INotificationDeliveryObserver.cs` (yeni), `Infrastructure/DeliveryJobs/{NotificationDeliveryJob,NotificationDeliveryEnqueueInterceptor (yeni),NotificationDeliverySweepJob (yeni)}.cs`, `NotificationsModule.cs`.
- **API:** `Program.cs`, `BackgroundJobs/NotificationDeliverySweepJobRegistrar.cs` (yeni), `Monitoring/PrometheusNotificationDeliveryObserver.cs` (yeni).
- **Testler (Notifications.Tests):** `Integration/NotificationDeliveryLifecycleTests.cs` (yeni, 13 test), `Integration/NotificationDeliveryJobTests.cs` (+4), `Integration/NotificationDispatcherTests.cs` (commit sonrası kuyruk), `TestSupport/DeliveryEnqueueTestSupport.cs` (yeni), `TestSupport/SpyNotificationChannelHandler.cs` (eşzamanlı ekleme kilidi), csproj (`Microsoft.Extensions.TimeProvider.Testing` 9.0.0 — diğer test projelerindeki sürüm).
- **Belgeler:** `Docs/05_TECHNICAL_ARCHITECTURE.md`, `Docs/09_CODING_GUIDELINES.md`, `Docs/DEPLOY_RUNBOOK.md`, `Docs/DOC_CHANGELOG.md`, `Docs/IMPLEMENTATION_STATUS.md`, `Docs/STATUS_CHANGELOG.md`, `.claude/memory/MEMORY.md`.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | İş teslim satırı kalıcı olduktan (üretici commit'ten) sonra kuyruğa girer | ✓ | Kesici; `ExplicitTransaction_EnqueuesOnlyAtCommit`, `DispatchAsync_EnqueuesOneJob_PerDeliveryRow_AfterCommit`; bozma B1 |
| 2 | Üretici işlem geri alınırsa hiçbir şey gönderilmez | ✓ | `RolledBackTransaction_EnqueuesNothing_SendsNothing_LeavesNothingToSweep`, `FailedSave_EnqueuesNothing`, `FailedSave_ThenALaterSuccessfulSave…`, `TransactionDisposedWithoutCommit…`; bozma B2, B3b, B4 |
| 3 | Satırı (henüz) bulamayan iş sessizce kaybolmaz | ✓ | `JobRunningBeforeCommit_FindsNoRow_ThenThePostCommitJobSendsOnce` (önce çalışan iş: uyarı + metrik; commit sonrası iş gönderir); commit'i EF'in görmediği bir satırı süpürücü yakalar; bozma B6 |
| 4 | `PENDING` + `AttemptCount = 0` satırları belirli yaştan sonra yeniden kuyruğa koyan periyodik süpürücü | ✓ | `NotificationDeliverySweepJob` + registrar (2 dk); `Sweeper_RequeuesANeverAttemptedRow_AfterMinAge_OncePerMinAge`, `Sweeper_IgnoresRowsThatWereAttemptedOrFinished`; bozma B10, B11, B13 |
| 5 | Aynı satır iki kez gönderilmez (eşzamanlı iş + süpürücü dahil) | ✓ | `CommitTimeJob_AndSweeperJob_ForTheSameRow_SendOnce`, `RunAsync_ManyConcurrentFirstAttemptJobs_SendExactlyOnce`, `RunAsync_RowChangedBetweenReadAndClaim_ClaimFailsAndNothingIsSent`, `RunAsync_FirstAttempt_RowAlreadyAttempted_SkipsWithoutSending`, `UpdatingAnExistingPendingRow_DoesNotEnqueueAnotherJob`; bozma B5, B7, B8 |
| 6 | Çok eski satırlar için davranış gerekçelendirilir | ✓ | Yukarıda "Eski `PENDING` satırlar"; `Sweeper_ClosesNeverAttemptedRowsOlderThanMaxAge_Unsent`, `RunAsync_RowClosedUnsentBySweeper_IsNeverSent_EvenOnARetryRun`; bozma B9, B12 |
| 7 | Süpürücü log + metrik | ✓ | Uyarı logları (kimliklerle) + üç sayaç; testler `SpyNotificationDeliveryObserver` sayılarını doğrular |
| 8 | Kullanıcı bildirimleri ve admin e-postaları aynı yoldan | ✓ | Tek dağıtıcı + tek kesici; `AdminPlatformOutageEmail_IsEnqueuedAfterCommit_AndSent` (gerçek `PlatformOutageAdminNotificationConsumer`); `ADMIN_PAYMENT_FAILURE` aynı `AdminBroadcastNotificationConsumerBase` yolundan |
| 9 | Testler (commit'ten önce iş, geri alınan işlem, süpürücü, çift gönderim yok; kritik satırlar bozulup yakalanır) | ✓ | Aşağıda; bozma 15/16 (tek kaçan senkron eşdeğeri) |
| 10 | 05/09 ve DEPLOY_RUNBOOK'ta teslim anlatımı | ✓ | 05 §7.6, 09 §13.5, runbook §P.8 |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Build | ✓ | `dotnet build Skinora.sln` — 0 hata (6 uyarı, hepsi önceden var) |
| Notifications (unit + integration) | ✓ 236/236 | `INTEGRATION_TEST_SQL_SERVER='Server=(localdb)\MSSQLLocalDB;…' dotnet test tests/Skinora.Notifications.Tests` (son koşu bu rapordan hemen önce; ilk tam koşuda tek kırmızı LocalDB bağlantı zaman aşımıydı — `HappyPath…PayoutCompleted…`, tek başına ✓) |
| Notifications — tur 2 kapanışı (main birleştirildikten sonra) | ✓ 255/255 | aynı komut; 12 yeni test (2 `Execute`, 3 uçuştaki satır yarışı, 7 ayar okuma) |
| API — `PrometheusNotificationDeliveryObserverTests` | ✓ 2/2 | tur 2 kapanışı |
| API (Testcontainers'a bağlı olmayanlar) | ✓ 982/982 | `dotnet test tests/Skinora.API.Tests`; 262 kırmızının hepsi "Failed to connect to Docker endpoint" (Docker motoru bu sırada çalışmıyordu, aşağıda) — CI'da koşar |

### Bozma (kritik satırlar bilerek bozuldu)

Her bozma tek dosyada `perl` ile yapıldı, `Skinora.Notifications.Tests` yeniden derlendi, T172e testleri (`NotificationDeliveryLifecycleTests|NotificationDeliveryJobTests|NotificationDispatcherTests`, LocalDB) koşuldu, dosya geri konuldu. İlk turda B4 ve B5 yakalanmadı → iki test eklendi, yeniden denendi.

| # | Bozma | Sonuç | Yakalayan |
|---|---|---|---|
| B1 | Kesici: açık işlemde commit beklenmez (`SavedChanges`'ta hemen kuyruk) | ✓ kırmızı (3) | `ExplicitTransaction_EnqueuesOnlyAtCommit`, `RolledBackTransaction…`, `TransactionDisposedWithoutCommit…` |
| B2 | Kesici: geri alınan işlemin kimlikleri yine kuyruğa girer | ✓ kırmızı (2) | `RolledBackTransaction…` vd. |
| B3 | Kesici: yeni işlem başlarken eski bekleyenler atılmaz (**senkron** `TransactionStarted`) | ✗ yeşil | — üretim yolu ve testler async; senkron eşdeğeri, B3b ile aynı satır |
| B3b | Aynı, **async** `TransactionStartedAsync` | ✓ kırmızı (1) | `TransactionDisposedWithoutCommit_ItsRowsAreNotEnqueuedByALaterCommit` |
| B4 | Kesici: başarısız kayıtta yakalanan kimlikler atılmaz | ✓ kırmızı (1) — ilk turda yeşildi, test eklendi | `FailedSave_ThenALaterSuccessfulSaveOnTheSameContext_DoesNotEnqueueTheFailedRows` |
| B5 | Kesici: yalnız eklenen değil, izlenen her `PENDING` satır yakalanır | ✓ kırmızı (5) — ilk turda yeşildi, test eklendi | `UpdatingAnExistingPendingRow_DoesNotEnqueueAnotherJob`, `CommitTimeJob_AndSweeperJob…` vd. |
| B6 | İş: satır yoksa metrik yok | ✓ kırmızı (2) | `JobRunningBeforeCommit…` vd. |
| B7 | İş: ilk-deneme tekilliği kaldırıldı | ✓ kırmızı (2) | `RunAsync_FirstAttempt_RowAlreadyAttempted…`, `CommitTimeJob_AndSweeperJob…` |
| B8 | İş: göndermeden önce `RowVersion` korumalı alma kaydı yok | ✓ kırmızı (2) | `RunAsync_ManyConcurrentFirstAttemptJobs_SendExactlyOnce`, `RunAsync_RowChangedBetweenReadAndClaim…` |
| B9 | İş: süpürücünün kapattığı satır yeniden deneme koşusunda gönderilir | ✓ kırmızı (1) | `RunAsync_RowClosedUnsentBySweeper_IsNeverSent_EvenOnARetryRun` |
| B10 | Süpürücü: denenmiş/`FAILED` satırlar da yeniden kuyruğa | ✓ kırmızı (1) | `Sweeper_IgnoresRowsThatWereAttemptedOrFinished` |
| B11 | Süpürücü: `UpdatedAt` damgalanmaz | ✓ kırmızı (1) | `Sweeper_RequeuesANeverAttemptedRow_AfterMinAge_OncePerMinAge` |
| B12 | Süpürücü: yaş sınırı olmadan her satırı kapatır | ✓ kırmızı (2) | `Sweeper_Requeues…`, `CommitTimeJob_AndSweeperJob…` |
| B13 | Süpürücü: `MinAge` beklenmez | ✓ kırmızı (1) | `Sweeper_Requeues…OncePerMinAge` |
| B14 | Modül: kesici `AppDbContext`'e eklenmez | ✓ kırmızı (1) | `NotificationsModule_PutsTheEnqueueInterceptorOnAppDbContext` |

Sonuç: 16 bozmanın 15'i yakalandı; kaçan B3 senkron eşdeğeridir (üretimde EF async yolu kullanılır; aynı mantık B3b ile yakalandı).

## Tur 1 düzeltmeleri (doğrulama ✗ FAIL, HEAD `17d53e9d`)

Bulgular `T172e_VALIDATION.md`; hepsi aynı dalda (PR #390).

**S1 — yarıda kalan gönderim görünmez ve kalıcı `PENDING` kalıyordu → kapatıldı (raporun (b) seçeneği).**
- Süpürücüye yeni ilk adım: `PENDING` + `AttemptCount ≥ 1` + `UpdatedAt` (alma kaydı anı) `InterruptedAge`'den eski → **göndermeden** `FAILED` + `LastError = INTERRUPTED_UNKNOWN: ...`; `AttemptCount` olduğu gibi kalır; `skinora_backend_notification_delivery_interrupted_total` + uyarı logu (satır kimlikleriyle).
- **Eşik varsayılanı 30 dk** (`NotificationDeliverySweep:InterruptedAgeMinutes`). Gerekçe: canlı bir ilk deneme bu durumda yalnız tek bir gönderim süresince kalır (kanal HTTP zaman aşımı ≤ 100 sn); yeniden başlatma/çöküş sonrası Hangfire'ın yeniden çalıştırması (SQL storage öksüz işi ~5 dk içinde yeniden alır) zaten göndermez. 30 dk ikisinin de çok üstünde → kapatılan satır hâlâ gönderen bir işin satırı olmaz; satır da aynı gün `PENDING`'den çıkar.
- **Koşullu ve atomik:** her satır için ayrı `UPDATE ... WHERE Id AND Status = PENDING AND AttemptCount >= 1 AND UpdatedAt < eşik`; seçimle güncelleme arasında satır ilerlediyse (sonuç yazıldıysa) 0 satır, dokunulmaz. Log ve metrik yalnız gerçekten kapatılan satırları sayar.
- **Çift gönderim yasağı korunur:** iş artık süpürücünün kapattığı her satırı (`IsClosedBySweeper`: `FAILED` + (`AttemptCount = 0` ya da `LastError` `INTERRUPTED_UNKNOWN` ile başlar)) hiçbir denemede göndermez. Kapatma satırın `rowversion`'ını değiştirdiğinden asılı kalmış bir işin sonuç kaydı eşzamanlılık hatası alır, Hangfire yeniden dener, yeniden deneme kapatılmış satırı görüp çıkar.
- Belgeler: 05 §7.6 madde 4 (at-most-once, yarıda kalan deneme yeniden gönderilmez, Hangfire yeniden denemeleri yalnız satırı almış işte) + madde 5 (yeni adım) + madde 6; 09 §13.5 yeni satır "Dış yan etkili işte en çok bir kez"; runbook §P.8 (kontrol sorgusu artık `PENDING`'deki her satırı — hiç denenmemiş + yarıda kalmış, en eski dokunuşla — ve kapatılanları kodlarıyla gösteriyor; doğrulama tablosuna madde 5).

**S4-1 — kapatma/damga koşulları test edilmiyordu → deterministik yarış testleri.** `BeforeDeliveryUpdateInterceptor` (EF `DbCommandInterceptor`) süpürücünün `NotificationDeliveries` üzerindeki ilk `UPDATE`'inden hemen önce, yani seçimden sonra, bir kez yarışı çalıştırır:
- `Sweeper_ExpiredClose_DoesNotOverwriteARowAJobClaimedAfterTheSelect` — gerçek iş satırı alıp gönderir; kapatma satırı ezmez (`SENT` kalır, `expired` 0).
- `Sweeper_InterruptedClose_DoesNotOverwriteARowWhoseSendFinishedAfterTheSelect` — uçuştaki iş sonucunu yazar; yarıda kalma kapatması ezmez.
- `Sweeper_RequeueStamp_SkipsARowAJobClaimedAfterTheSelect_AndEnqueuesNothing` — damga 0 satır; iş kuyruğa **girmez** (eskiden seçilen her kimlik damgadan bağımsız kuyruğa giriyordu; artık yalnız damgalanan satır kuyruğa girer ve damga koşulunda `UpdatedAt <= eşik` de var — üst üste binen iki süpürme aynı satırı iki kez kuyruğa koyamaz).
- Uçtan uca: `InterruptedFirstAttempt_IsNotResent_AndTheSweeperClosesItAfterInterruptedAge` — gönderim sırasında iptal (sonuç kaydı da iptal) → `PENDING`/`1`; yeniden çalıştırma (alma kaydı hatırlanmış da, hatırlanmamış da) göndermez; +20 dk dokunulmaz; +31 dk kapatılır, metrik 1, kuyruk boş; sahibin yeniden denemesi göndermez; toplam tek gönderim.
- `Sweeper_IgnoresRowsThatWereAttemptedOrFinished` → `Sweeper_IgnoresRowsThatLeftPending` (artık `PENDING`/`1` satırı içermiyor; o yol yukarıdaki testlerde).

**S4-2 — 06 §2.23 + atıf.** 06 v6.42 §2.23: `PENDING` + `AttemptCount ≥ 1` = uçuşta; `FAILED`'in üç anlamı (kanal hatası — yeniden denemeler sürerken de; `EXPIRED_NOT_SENT`; `INTERRUPTED_UNKNOWN`). Kesici XML yorumu "09 §13.3" → "§13.5". (`INotificationDispatcher.cs`'teki eski "09 §13.3" atfı bu görevden önce vardı, dokunulmadı.)

**S4-3 — alarm.** Kural eklenmedi (alarm gürültüsü ayrı konu, deploy anında beklenen tek seferlik artışlar yalancı alarm üretir). Backlog §14'e ⚪ `NotificationDeliverySafetyNetAlerts` satırı (dört sayaç, önerilen kural biçimi).

**S4-4 — retry koşusu ilk deneme kuralından geçmiyordu → uygulandı (ucuz, şema değişmiyor).** Alma kaydı Hangfire işinin kendisine de yazılır: alma kaydı kaydedildikten sonra, göndermeden önce `PerformContext.SetJobParameter("DeliveryClaimedAttempt", attemptNumber)`. Kurallar (`RunAsync(id, attemptNumber, claimedAttempt, onClaimed, ct)`):
- `claimedAttempt == 0` (bu iş satırı hiç almadı) → hangi deneme olursa olsun yalnız `PENDING` + `AttemptCount = 0` satırı gönderebilir. Satırın sahibi başka işse yeniden denemesi de gönderemez.
- `claimedAttempt >= attemptNumber` (bu deneme satırı zaten aldı, yarıda kaldı ve yeniden çalıştırılıyor) → göndermez (uyarı logu). 1. denemede eskiden de böyleydi (`AttemptCount ≠ 0`); artık 2.+ denemede de aynı.
- Parametre yazılamazsa gönderim olmaz (çağrı göndermenin dışında); yeniden deneme satırın sahibi sayılmaz, çıkar; satır yarıda kalma kapatmasına düşer — güvenli yön.
- Hangfire bağlamı olmayan eski imza (`RunAsync(id, attemptNumber, ct)`, testler) önceki anlamı korur (`attemptNumber > 1` → önceki deneme almış sayılır).
- Testler: `RunAsync_RetryOfAJobThatNeverClaimedTheRow_DoesNotSend_TheOwnersRetryDoes`, `RunAsync_ReRunOfAnAttemptThatAlreadyClaimed_DoesNotResend`, `RunAsync_RowClosedAsInterruptedBySweeper_IsNeverResent_EvenByTheOwnersRetry`. `Execute`'un `PerformContext` yolu birim testle koşulmadı (Hangfire `PerformContext` kurmak gerekir); mantık `RunAsync` üzerinden test edildi, `Execute` yalnız parametreyi okuyup yazıyor.

**Testler:** Notifications 243/243 (LocalDB; 236 + 7 yeni), çözüm derlemesi 0 hata.

### Bozma — tur 1 düzeltmeleri

Betik (`mutate.py`, geçici, commit edilmedi) her bozmayı tek dosyada metin değiştirerek yaptı, `Skinora.Notifications.Tests` derlendi, T172e test sınıfları (`NotificationDeliveryLifecycleTests|NotificationDeliveryJobTests|NotificationDispatcherTests`, 46 test, LocalDB) koşuldu, dosya `git checkout` ile geri alındı; sonda backend temiz.

| # | Bozma | Sonuç | Yakalayan |
|---|---|---|---|
| B01 | Süresi geçmiş kapatma `UPDATE`'i koşulsuz (`PENDING`/`AttemptCount = 0` yok) — doğrulamanın M18'i | ✓ kırmızı (1) | `Sweeper_ExpiredClose_DoesNotOverwrite…` |
| B02 | Yarıda kalma kapatması `UPDATE`'inde `Status = PENDING` yok | ✓ kırmızı (1) | `Sweeper_InterruptedClose_DoesNotOverwrite…` |
| B03 | Yeniden kuyruk damgasında `PENDING`/`AttemptCount = 0` yok | ✓ kırmızı (1) | `Sweeper_RequeueStamp_Skips…` |
| B04 | Damga 0 satır olsa da kuyruğa koy | ✓ kırmızı (1) | `Sweeper_RequeueStamp_Skips…` |
| B05 | Yarıda kalma adımı hiç seçmez | ✓ kırmızı (2) | `InterruptedFirstAttempt_…`, `Sweeper_InterruptedClose_…` |
| B06 | `InterruptedAge` 30 → 10 dk | ✓ kırmızı (1) | `InterruptedFirstAttempt_…` (+20 dk'da dokunulmamalı) |
| B07 | `interrupted` metriği bildirilmez | ✓ kırmızı (1) | `InterruptedFirstAttempt_…` |
| B08 | Kapatma `INTERRUPTED_UNKNOWN` yazmaz | ✓ kırmızı (1) | `InterruptedFirstAttempt_…` |
| B09 | İş `INTERRUPTED_UNKNOWN` kapatmasını tanımaz | ✓ kırmızı (2) | `RunAsync_RowClosedAsInterruptedBySweeper_…`, `InterruptedFirstAttempt_…` |
| B10 | İş: zaten alınmış denemenin yeniden çalıştırılmasını durdurmaz | ✓ kırmızı (2) | `RunAsync_ReRunOfAnAttemptThatAlreadyClaimed_…`, `InterruptedFirstAttempt_…` |
| B11 | İş: ilk deneme kuralı yine `attemptNumber == 1`'e bağlı (S4-4 öncesi) | ✓ kırmızı (1) | `RunAsync_RetryOfAJobThatNeverClaimedTheRow_…` |
| B12 | İş: alma kaydından sonra `onClaimed` çağrılmaz | ✓ kırmızı (1) | `RunAsync_RetryOfAJobThatNeverClaimedTheRow_…` |

Sonuç: 12/12 yakalandı.

## Tur 2 kapanışı (doğrulama ✓ PASS, HEAD `1946c073`)

Bağımsız yeniden doğrulama (görevin tamamı, Opus high) PASS verdi; S1–S3 yok, 4 × S4. Kapanışta üretim mantığı **değişmedi** — yalnız test, yorum ve belge. Önce `origin/main` (T172f, #391, `768bf1df`) birleştirildi (merge commit `f55cb2ad`; belge çakışmaları iki taraf korunarak çözüldü: 05 v3.45 ve 06 v6.43 — T172f v3.44/v6.42 main'de önce birleştiği için T172e bir üst sürüm; DOC_CHANGELOG'da T172e girdileri T172f'nin üstünde).

| Bulgu | Kapanış |
|---|---|
| S4-3 — `Execute`'un iş parametresi kablolaması suite'te yoktu (J4/J5 yalnız prob testinde yakalandı); ayar okuma ve sayaç adları testsiz | Test projesinde Hangfire.InMemory yok → `TestSupport/FakeHangfireJob` (`PerformContext` + Moq `IStorageConnection`, iş parametreleri yeniden denemeler boyunca kalan bir depoda; `RetryCount`'u test Hangfire'ın yeniden deneme süzgeci gibi ilerletir). İki test: `Execute_TransientFailure_ThenHangfireRetryOfTheSameJob_SendsAgain_AndRemembersEachClaim` (doğrulayıcının probu: geçici hata → aynı işin yeniden denemesi gönderir, `SENT`/2, parametre 1 → 2), `Execute_ReRunOfTheSameAttemptAfterARestart_DoesNotResend_ButAnotherJobsRetryDoesNotSendEither`. `NotificationDeliverySweepOptionsTests` (varsayılanlar, dört anahtar birimleriyle, geçersiz değerde varsayılan) ve API'de `PrometheusNotificationDeliveryObserverTests` (dört sayaç adı = runbook'un sorguladığı ad, her çağrı yalnız kendi sayacını artırır) |
| S4-2 — uçuştaki satırla süpürücü yarışı testsizdi (S4, S6, S12 kaçıyordu) | Spy kanala `InFlight` kapısı: iş satırı alır, gönderimin içinde bekler. Üç test: `Sweeper_ExpiredClose_LeavesARowThatAJobClaimedAfterTheSelectAndIsStillSending` (S6 — çift gönderime karşı yük taşıyan koşul), `Sweeper_InterruptedClose_LeavesARowThatTheOwnersRetryReclaimedAfterTheSelect` (S4), `Sweeper_InterruptedAge_IsMeasuredFromTheClaim_NotFromTheRowsCreation` (S12). Hepsi sonunda satırın `SENT` olduğunu ve tek gönderimi doğrular |
| S4-1 — 2.+ denemede ve deploy anında yarıda kalan satır `FAILED`'de sessiz kalıyor | Kod değişmedi (bilinçli). 05 §7.6 madde 4, 09 §13.5, 06 §2.23 (a) ve runbook §P.8'e bir-iki cümle; backlog `NotificationDeliveryRetryInterruptedStamp` (⚪; yapılacak: iş göndermeden çıktığı bu iki yolda satırı koşullu `INTERRUPTED_UNKNOWN` ile kapatsın + `interrupted_total`) |
| S4-4 — yorum/belge sapmaları | `INotificationDispatcher.cs` XML yorumu (dağıtıcı kuyruğa koymaz; kesici + süpürücü); "en çok bir kez" 05 §7.6 ve runbook §P.8'de "çöküş ve kesintide" diye daraltıldı, sınır yazıldı (sonuç kaydı geçici DB hatasıyla yazılamazsa Hangfire yeniden denemesi ikinci kez gönderir — T78'den kalma); runbook §P.8 doğrulama tablosu sırası 1–5 |

**T172f doğrulama notları (düşük, yalnız belge/yorum):** D1 — 05 §3.3 ve `ReconciliationService.ReconcileDepositAddressAsync` yorumu: TRON adresi olduğu gibi geçer, karşılaştırma SQL'de kolon harmanlamasıyla harf duyarsızdır (zararsız: `UQ (Network, Address)` + base58check). D2 — runbook §P.4 önizleme sorgusunun migration `SelectionSql`'in elle kopyası olduğu, birlikte değişmesi gerektiği (runbook + migration yorumu). D4 — 06 (onay sayısı notu) ve 08 §3.4 (v3.54): geç ödeme / yanlış token Ethereum satırına onay sayısı 0. D3 (birim testin kurduğu sıcak cüzdan `WRONG_TOKEN_REFUND`) kapsam dışı bırakıldı.

### Bozma — tur 2 kapanışı

Her bozma tek dosyada `sed` ile yapıldı, test projesi derlendi, T172e test sınıfları (`NotificationDeliveryLifecycleTests|NotificationDeliveryJobTests|NotificationDispatcherTests|NotificationDeliverySweepOptionsTests`, 58 test, LocalDB) ya da API'de `PrometheusNotificationDeliveryObserverTests` koşuldu, dosya `git checkout` ile geri alındı.

| # | Bozma | Sonuç | Yakalayan |
|---|---|---|---|
| J4 | `Execute`: alma kaydı iş parametresine yazılmasın (`onClaimed` = `null`) | ✓ kırmızı (2) | `Execute_TransientFailure_ThenHangfireRetry…`, `Execute_ReRunOfTheSameAttemptAfterARestart…` |
| J5 | `Execute`: iş parametresi okunmasın (`claimedAttempt = 0`) | ✓ kırmızı (1) | `Execute_TransientFailure_ThenHangfireRetry…` |
| S4 | Yarıda kalma `UPDATE`'inde `UpdatedAt < eşik` yok | ✓ kırmızı (1) | `Sweeper_InterruptedClose_LeavesARowThatTheOwnersRetryReclaimed…` |
| S6 | Süresi geçmiş kapatma `UPDATE`'inde `AttemptCount = 0` yok | ✓ kırmızı (1) | `Sweeper_ExpiredClose_LeavesARowThatAJobClaimedAfterTheSelect…` |
| S12 | Yarıda kalma eşiği `UpdatedAt` yerine `CreatedAt` (seçim + güncelleme) | ✓ kırmızı (2) | `Sweeper_InterruptedAge_IsMeasuredFromTheClaim…`, `Sweeper_InterruptedClose_LeavesARowThatTheOwnersRetryReclaimed…` |
| O1 | Ayar anahtarı `InterruptedAgeMinutes` → `InterruptedAge` | ✓ kırmızı (1) | `Each_Key_Is_Read_With_Its_Unit` |
| O2 | `MaxAgeHours` dakika olarak okunsun | ✓ kırmızı (1) | `Each_Key_Is_Read_With_Its_Unit` |
| M1 | Sayaç adı `…_interrupted_total` → `…_interrupt_total` | ✓ kırmızı (1) | `Counter_Names_Are_The_Ones_The_Runbook_Queries` |
| M2 | `Expired` çağrısı `RequeuedTotal`'ı artırsın | ✓ kırmızı (1) | `Each_Call_Moves_Only_Its_Own_Counter` |

Sonuç: 9/9 yakalandı (doğrulayıcının kaçırdığı J4, J5, S4, S6, S12 dahil). Geri alındıktan sonra tam Notifications suite'i 255/255.

## Devralınan işte değişenler

- **Korunan:** kesici, süpürücü, registrar, gözlemci + Prometheus sayaçları, dağıtıcı ve iş değişiklikleri, testler — kriterlere karşı okundu, derlendi, testler koşuldu; tasarım doğru bulundu.
- **Eklenen:** kesicide `TransactionStarted`/`TransactionStartedAsync` — Commit/Rollback olmadan dispose edilen işlemde EF "rolled back" olayı vermez; bekleyen kimlikler bağlamda kalıp aynı bağlamın sonraki commit'inde kuyruğa girebilirdi (zararsız ama `row_missing` gürültüsü). Yeni işlem başlarken atılır.
- **Eklenen testler (3):** `TransactionDisposedWithoutCommit…`, `FailedSave_ThenALaterSuccessfulSave…` (B4 için), `UpdatingAnExistingPendingRow…` (B5 için).
- **Yazılan:** bütün belgeler (05 §7.6, 09 §13.5, runbook §P.8, DOC_CHANGELOG), bu rapor, status, memory; bozma turu.
- **Atılan:** yok.

## Altyapı Değişiklikleri

- Migration: Yok (şema değişmedi; `FAILED` + `LastError` mevcut CHECK'e uyar).
- Config/env: isteğe bağlı `NotificationDeliverySweep:MinAgeSeconds` (120), `:MaxAgeHours` (12), `:InterruptedAgeMinutes` (30), `:BatchSize` (200); verilmezse varsayılan. Hangfire iş parametresi `DeliveryClaimedAttempt` (yalnız Hangfire storage, şema değil).
- Yeni Hangfire tekrarlayan işi: `notification-delivery-sweep` (her 2 dk).
- Docker değişikliği: Yok.

## Commit & PR

- Branch: `task/T172e-bildirim-teslimi`
- Commit: `c080b49f` — T172e: Bildirim teslim satırları kaybolmaz; `17d53e9d` PR no; tur 1 düzeltmesi: `d84f6bc9` (kod + test) + `1946c073` (belge/rapor); tur 2 kapanışı: merge `f55cb2ad` (origin/main T172f) + kapanış commit'i (test, yorum, belge)
- PR: #390
- CI: dal CI'ı yönetici tarafından izleniyor

## Known Limitations / Follow-up

- ~~Alma kaydı ile gönderim arasında süreç çökerse satır `PENDING`/`AttemptCount ≥ 1` kalır, kimse görmez~~ → tur 1 düzeltmesinde kapandı (aşağıda "Tur 1 düzeltmeleri", S1). Kalan, bilinçli: yarıda kalan bildirim **yeniden gönderilmez** (at-most-once); mesaj gitmemiş olabilir — görünürlük `interrupted_total` + kimlikli uyarı logu + runbook sorgusu.
- Alma kaydından sonraki **2.+ denemede** yarıda kalan satır (önceki denemenin geçici hatasıyla zaten `FAILED`) yeniden çalıştırmada gönderilmez ve `FAILED` + o hata mesajıyla kalır; `PENDING`'de takılmaz, ama `INTERRUPTED_UNKNOWN` damgası da almaz (kapatma yalnız `PENDING` satırlara). Aynı görünüm deploy anında eski kodla yeniden deneme bekleyen (iş parametresi olmayan) işte de oluşur (tur 2 S4-1) — belgede yazılı, backlog `NotificationDeliveryRetryInterruptedStamp`.
- "En çok bir kez" çöküş ve kesinti içindir: gönderim başarılı olup `SENT` kaydı geçici DB hatasıyla yazılamazsa Hangfire yeniden denemesi ikinci kez gönderir (T78'den kalma, T172e değiştirmedi).
- Gönderim 30 dk'dan uzun asılı kalıp sonra başarılı olursa satır `FAILED` + `INTERRUPTED_UNKNOWN` kalır (gönderim gitmiştir; "UNKNOWN" bu yüzden). Kanal HTTP zaman aşımı ≤ 100 sn olduğundan pratikte olmaz.
- Yeni sayaçlar için alarm kuralı yok — backlog `NotificationDeliverySafetyNetAlerts` (S4-3).
- Süpürücü yalnız `CreatedAt`'e göre kapatır; dış kanal kotası/kanal kapalılığı nedeniyle uzun bekleyen satırlar da 12 sa sonra kapanır (amaçlanan).
- API integration testleri yerelde koşulmadı (Docker motoru çalışmıyordu; LocalDB ile tam API koşusu 20+ dk'da asılı kaldı, durduruldu). API tarafındaki değişiklik yalnız DI kaydı + registrar; CI gösterecek.
- Deneme yayınında uçtan uca doğrulama runbook §P.8 tablosuyla bir sonraki prova turunda.

## Notlar

- **Working tree (başlangıç):** önceki ajanın commit edilmemiş kısmi işi (8 değişen + 7 yeni dosya) — yönetici talimatıyla devralındı. Ana klasördeki `sh.exe.stackdump` bu worktree'de değil.
- **Main CI (başlangıç):** `47508715299` success, `47508715313` success, `46761885961` success.
- **Dış varsayımlar:** `ConfigureDbContext<TContext>` EF Core 9'da mevcut (proje EF 9.0.3; derleme + `NotificationsModule_PutsTheEnqueueInterceptorOnAppDbContext` testi kesicinin bağlama girdiğini ölçtü). `IDbTransactionInterceptor` üyelerinin varsayılan arayüz uygulaması var (yalnız kullanılanlar yazıldı; derleme ✓). `Microsoft.Extensions.TimeProvider.Testing` 9.0.0 diğer test projelerinde zaten kullanılıyor. Outbox dispatcher tek `SaveChanges` ile commit eder (`OutboxDispatcher.cs`); kodda `TransactionScope` yok (grep) — kesicinin görmediği bir commit yolu yok.
- **Ortam:** Docker Desktop motoru yapım sırasında 500 / zaman aşımı vermeye başladı (deneme yığınına dokunmamak için yeniden başlatılmadı). Önceki ajanın `t172e-mssql` konteyneri kaldırılıp yenisi açıldı; motor asılı kaldığı için integration testleri Windows LocalDB (`(localdb)\MSSQLLocalDB`) ile koşuldu. Motor sonradan döndü; `t172e-mssql` `docker rm -f -v` ile kaldırıldı.
- Bozma betiği notu: dosyayı yedekten `mv` ile geri koymak eski zaman damgası bırakır; MSBuild artımlı derleme son durumu yeniden derlemeyebilir — geri koyduktan sonra `touch` + yeniden derleme yapıldı, temiz koşu yeşil.
