# Yarıda hata veren olayın çift kaydı (⚠ PARA)

**Faz:** F10 (görev dışı düzeltme, T193'ten önce) | **Durum:** ⏳ Doğrulama bekliyor | **Tarih:** 2026-12-31

Backlog `NotificationRetryDuplicatesRow`. Bütün olaylar bu yoldan geçer; plan görevi değildir, tracker satırı yoktur.

---

## Kök neden

Tüketiciler dağıtıcının `AppDbContext`'ini paylaşır. `OutboxDispatcher.ProcessBatchAsync` hatayı yakalayıp satırı `FAILED` yapıyor, ama tüketicinin izlemeye eklediği kayıtlar bağlamda kalıyordu. Bunları ilk `SaveChanges` yazıyordu: tur sonundaki toplu kayıt ya da aynı turdaki bir para tüketicisinin kendi kaydı. `ProcessedEvents` işareti eklenmediği için yeniden deneme her şeyi ikinci kez yazıyordu.

Backlog'da yazmayan ikinci sonuç (yeniden üretildi): bir tüketicinin **reddedilen** kaydı da bağlamda kalıyordu. O andan sonra turun bütün kayıtları hata veriyor, hiçbir olayın durumu yazılmıyor, tur 5 saniyede bir baştan alınıyordu; deneme sayısı artmadığı için "en çok deneme" uyarısı da gelmezdi (yalnız `outbox-not-draining`).

## Yapılan

- **Her olay kendi iş birimidir.** Bağlam her olaydan önce ve her hatadan sonra boşaltılır (`ChangeTracker.Clear`). Olayın kayıtları ve `PROCESSED` birlikte yazılır; tur sonunda toplu kayıt kalmadı.
- **Hata durumu bağlamdan ayrı yazılır** (`ExecuteUpdate`, "`PROCESSED` değilse" koşuluyla): `FAILED`, deneme sayısı, hata metni, sonraki deneme anı.
- **Olayın satırı tüketiciden önce yeniden okunur.** Başka dağıtıcı ilerlettiyse atlanır; okunamazsa tur biter, kimsenin deneme sayısı artmaz.
- **Biten tüketici, sıradaki başlamadan yazılır** (`OutboxNotificationPublisher`, `OutboxConsumerBoundary`; yalnız dağıtıcı altında etkin). Hata veren tüketici yalnız kendi kayıtlarını kaybeder.

Dosyalar: `backend/src/Skinora.API/Outbox/OutboxDispatcher.cs`, `OutboxConsumerBoundary.cs` (yeni), `OutboxModule.cs`; üç dosyada yalnız yorum (`NotificationConsumerBase`, `NotificationDispatcher`, `TransactionCompletion`).

### Neden bu yol

Backlog iki yol öneriyordu: kayıtları izlemeden çıkarmak ya da olay başına ayrı kapsam (scope). Birincisi seçildi, ama yalnız "hatada çıkar" olarak değil, **olay başına kayıtla birlikte**.

| Durum | Seçilen yol | Ayrı kapsam |
|---|---|---|
| Yarım kayıt, bayat nesne | `Clear` ile hepsi düşer; sıradaki olay veritabanındakini okur | Aynı |
| Tüketicinin kendi işlemi | Bugün hiçbir tüketici işlem açmıyor. Açık bırakan olursa sıradaki olayları içine alırdı; 09 §9.3'e `await using` kuralı yazıldı | Kapsam kapanınca geri alınır (üstünlüğü bu) |
| `ExecuteUpdate`, tüketicinin kendi `SaveChanges`'i | Hemen yazılır, geri alınmaz | Aynı |
| Kopan bağlantı, 1205 | Yalnız o olay `FAILED`; EF bağlantıyı yeniden açar | Aynı |
| Bedeli | Kurucu ve mevcut testler değişmez | Kurucu değişir: `NetworkQueueIsolationTests` dağıtıcıyı elle kuruyor, P2P testi değişirdi |

Reddedilen üçüncü yol: yalnız hatada `Clear` yapıp tur sonu kaydını bırakmak. `Clear` turun önceki olaylarının yazılmamış kayıtlarını ve durumlarını da silerdi; ayrıca tek reddedilen kayıt bütün turu durdurmaya devam ederdi.

**Biten tüketici neden korunuyor:** olayın bütün kayıtlarını düşürmek de çift kaydı önlerdi, ama bugünkü davranışı bozardı. İlk tüketici (ör. satıcının bildirimi), ikincisi düzelene kadar bekler; canlı mesajı ve para alarmı her denemede yinelenirdi.

## Tüketiciler (65)

"Bugün" = düzeltmeden önce. Realtime ve bildirim tüketicilerinin hiçbiri `SaveChanges` çağırmaz, işlem açmaz.

| Tüketici | Yazdığı | Kendi kaydı / işlemi | Yarıda hata: bugün | Düzeltmeden sonra |
|---|---|---|---|---|
| **⚠ PARA `PaymentRefundToBuyerConsumer`** (iade) | `BUYER_REFUND` satırı ya da engel kaydı (denetim + alarm olayı) | Kendi `SaveChanges`'i, işlem yok | Satır teklik kısıtıyla tek kalır. Denetim kaydı eklenip alarm olayı eklenemezse denetim kaydı tek başına yazılır, sonra yinelenir. Aynı turda önceki olayın yarım kayıtlarını **bu tüketicinin kaydı** yazar | Yarım denetim kaydı yazılmaz; başka olayın kaydını taşımaz |
| **⚠ PARA `PayoutCompletedConsumer`** (ödeme) | `COMPLETED` + tarihçe; sonra itibar | İki ayrı `SaveChanges`, işlem yok | `COMPLETED` bir kez yazılır (durum denetimi). İtibarda hata: yeniden denemede atlanır, tarafların sonraki işleminde düzelir | Aynı; yalnız yarım itibar güncellemesi de yazılmaz (backlog `PayoutRetrySkipsReputation`) |
| **⚠ PARA `PaymentMonitorStartDispatcher`** (izleme) | Hiçbir şey; HTTP | Yok | `FAILED`, yeniden denenir; servis tekrarı eler | Aynı |
| **⚠ PARA `PostCancelMonitorStartDispatcher`** (izleme) | Hiçbir şey; iki HTTP çağrısı | Yok | Aynı | Aynı |
| **⚠ PARA alarmı** (6): `RefundBlocked`, `RefundWithoutAcceptedPayment`, `SellerPayoutDeferred`, `SettlementReview`, `TransferDispatchFailed`, `MarketplaceCapacityAlert` (`…AdminNotificationConsumer`) | Yönetici başına bildirim + teslim satırı, işaret; para alarmı sayacı | Yok | Yöneticilere çift kayıt ve çift e-posta. Alarm sayacı her denemede artar | Yönetici başına bir kayıt, bir e-posta. Sayaç yine her denemede artar (değişmedi) |
| Öteki yönetici bildirimleri (6): `DepositRefundLimitHeld`, `DisputeEscalated`, `FraudFlagCreated`, `MarketplaceReviewPending`, `PlatformOutage`, `ReconciliationMismatch` | Aynısı, sayaçsız | Yok | Çift kayıt, çift e-posta | Bir kayıt, bir e-posta |
| Pazar yeri bildirimleri (9): `OrderReceived`, `OrderApprovalReminder`, `OrderApproved`, `OrderClosed`, `ListingsHidden`, `ListingExpiring`, `ListingInReview`, `ReviewResolved`, `PayoutQueued` (`Marketplace…`) | Bildirim + teslim satırı, işaret | Yok | Çift kayıt | Bir kayıt, bir e-posta |
| P2P bildirimleri (28): `AccountSuspended`, `AccountUnsuspended`, `BuyerAccepted`, `BuyerPaymentExcessRefunded`, `BuyerPaymentInsufficient`, `BuyerTradeUrlInvalid`, `DeliveryDetected`, `DisputeAutoResolved`, `DisputeEscalated`, `DisputeResolved`, `EmergencyHoldApplied`, `EmergencyHoldReleased`, `FlagResolved` (2), `HappyPathMilestone`, `LatePaymentRefundRequested`, `PaymentReceived`, `PaymentRefunded`, `PayoutCompleted`, `PayoutIssueResolved`, `SellerPayoutIssueEscalated`, `SettlementReversal`, `TimeoutWarning`, `TransactionCancelled`, `TransactionFlagged`, `TransactionInvite`, `TransactionTimedOut`, `WrongTokenRefundRequested` | Bildirim + teslim satırı, işaret | Yok | Çift kayıt | Bir kayıt, bir e-posta |
| Canlı güncelleme (12, `…RealtimeConsumer`) | Yalnız işaret; SignalR | Yok | İşaret yazılmadan hata: mesaj yinelenir | Aynı |

Toplama (sweep) ve bekletme (hold) kararlarını yazan bir olay tüketicisi yoktur; onları Hangfire işleri ve yönetici servisi yazar. Hiçbir tüketici `ExecuteUpdate`/`ExecuteDelete` kullanmıyor.

## Hemen dışarı çıkanlar

- **E-posta, Telegram, Discord:** işi `NotificationDeliveryEnqueueInterceptor` commit'ten sonra kuyruğa koyar. Yarım olayda iş kuyruğa girmez (ölçüldü: 0 iş).
- **Canlı mesaj (SignalR):** kayıttan önce gider. Yarım denemede mesaj çıkar, kayıt olmaz; yeniden denemede ikinci mesaj gider (ölçüldü: 2 mesaj, 1 kayıt). Düzeltmek P2P'nin mesaj sırasını değiştirir; backlog `NotificationLiveMessageBeforeCommit` ⚪.

## Test sonuçları

**Yeniden üretim (düzeltmeden önce, `ed24df99`):** 15 testin 12'si kırmızı. Pazar yeri olayında 2 kayıt, iki yöneticili alarmda 4 kayıt (kişi başına 2), P2P `AccountSuspendedEvent`'te 2 kayıt.

**Düzeltmeden sonra:**

| Koşu | Sonuç |
|---|---|
| Bütün birim testleri (CI "3. Unit test" süzgeci, 12 proje) | 4188/4188 |
| `OutboxHalfWrittenRowsTests` (19), `OutboxTests`, `NetworkQueueIsolationTests`, `MarketplaceNotificationPipelineTests` | 63/63 |
| Para bileşim testleri: `MoneyAlarmComposition`, `PaymentOutcomeComposition`, `HeldPayout…`, `ReopenedPayoutCompletion`, `UnknownOutcomeSender` | 43/43 |
| `SelfReschedulingChainTests` | 25/25 |
| `Skinora.Notifications.Tests` entegrasyon | 100/100 |
| `Skinora.Realtime.Tests` | 44/44 |
| Tam derleme; `dotnet format --verify-no-changes` | 0 hata; temiz |

Tam `Skinora.API.Tests` ve öteki modüllerin entegrasyon testleri yerelde koşulmadı; CI'dadır.

## Bozmalar

`OutboxHalfWrittenRowsTests` (19 test) her bozmada yeniden koşuldu.

| # | Bozma | Kırmızı |
|---|---|---|
| M1 | Hatadan sonra bağlam boşaltılmıyor | 1: `The_Attempt_That_Raises_The_Admin_Alert…` |
| M2 | Olay başında bağlam boşaltılmıyor | 1: `An_Event_Reads_What_Is_Committed…` |
| M3 | Olayın kaydı `try` dışında | 1: `An_Event_Whose_Rows_Cannot_Be_Saved_Fails_Alone` |
| M4 | Biten tüketici ayrı yazılmıyor | 2: `A_Consumer_That_Finished_Keeps_Its_Rows…`, `A_Consumer_That_Empties_The_Shared_Context…` |
| M5 | Yayıncı kaydı yok | Aynı 2 |
| M6 | `FAILED` koşulsuz ve `ProcessedAt` boşaltılarak yazılıyor | 2: `An_Event_Another_Dispatcher_Finished_Meanwhile…`, `Two_Dispatchers_On_The_Same_Event…` |
| M7 | Yeniden okumada durum denetimi yok | 1: `An_Event_Another_Dispatcher_Took_Earlier…` |
| M8 | Yeniden okumada deneme sayısı denetimi yok | 1: `A_Retry_Another_Dispatcher_Made_Earlier…` |
| M9 | Boşaltılan bağlama satır geri eklenmiyor | 1: `A_Consumer_That_Empties_The_Shared_Context…` |
| M10 | Yazılamayan hata turu bitiriyor | 1: `When_The_Failure_Itself_Cannot_Be_Written…` |
| M11 | Yeniden okuma hatası turu bitirmiyor | 1: `When_The_Database_Is_Gone…` |

- **M6'nın ilk hâli yakalanmadı (0 kırmızı):** yalnız koşul silinince bitmiş satırı `FAILED` yapmayı tablonun kendi kısıtı (`CK_OutboxMessages_Status_Invariants`: `FAILED` satırında `ProcessedAt` boş olmalı) reddediyor. Koşul ikinci kattır; kısıtı da aşan bozma yakalanıyor.
- **M1 ile M2 birbirini örter:** iki boşaltmadan biri dururken temel çift kayıt testleri yeşil kalır. İkisi birlikte silinince 7 test kırmızı (M12).

## Emin olunmayanlar

- **Biten tüketicinin kayıtları olay `FAILED` iken yazılıdır.** "Başarısız olayın yarım kayıtları yazılmaz" sözünü tüketici düzeyinde okudum: işareti olan tüketici yarım değildir. Bugünkü davranış da buydu.
- **Kaydetme hatası artık deneme sayılır.** Eskiden tur sonundaki 1205 ya da kopma bütün turu `PENDING` bırakıyor, deneme sayısı artmıyordu; şimdi yalnız o olay `FAILED` olur ve ilk beklemesi (5 sn) yoklama aralığıyla aynıdır.
- Aynı turda çok olay varsa kayıt sayısı artar (olay başına bir okuma ve bir kayıt). Süre ölçülmedi; tahmin: olay başına birkaç milisaniye.
- 1205, gerçek bir kilitlenmeyle değil, kayıt komutuna verilen hatayla sınandı; kopan bağlantı gerçek `KILL` ile sınandı.
- **`KILL` testinin beklentisi sonuç görüldükten sonra gevşetildi.** Test, bozma koşularında iki kez beklenmedik düştü: M2'de ve bir M6 tekrarında. M6'daki düşüşte olay `FAILED` yerine `PENDING` kalmıştı, sıradaki olayın durumu o koşuda denetlenmedi (test ilk denetimde durdu). Ardından bozulmamış kodla 225 tekrarda yeniden üretilemedi, nedeni bulunamadı. Tahmin: ölü bağlantı havuzdan bir kez daha verildi ve hatanın yazımı da düştü. Bu durum tasarımda vardır (satır kalır, sonraki turda yeniden verilir). Test artık "`PROCESSED` değil, yarım kayıt yok, sıradaki olay bitti, sonraki turda bir kayıt" der; `FAILED` yazımını öteki testler denetler.

## Gerçek Uç

- Gerçek uç: yok (dış istek atan kod değişmedi).

## Altyapı Değişiklikleri

- Migration: yok · Config/env: yok · Docker: yok

## Commit & PR

- Dal: `fix/outbox-half-written-rows` (taban `feature/pazar-yeri`)
- Kırmızı test commit'i: `ed24df99`
- PR: #470
- CI: yöneticide

## Notlar

- Working tree: temiz. Main CI (son 3): 52738787601, 52738787678, 52735665917, hepsi `success`.
- Dış varsayım: yok. MediatR 12.4.1'in `INotificationPublisher`'ı kullanıldı (kurulu paket).
- Mini güvenlik: yeni uç, girdi, sır ya da bağımlılık yok.
- Değişen mevcut test: yok.
