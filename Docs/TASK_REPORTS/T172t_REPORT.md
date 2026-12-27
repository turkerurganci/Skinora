# T172t — Satıcı ödemesi gönderilmeden önce son denetim: aynı işlem için hem ödeme hem iade gidemez (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı (doğrulama tur 1 FAIL, tur 2 FAIL, tur 3 PASS) | **Tarih:** 2026-12-28

---

## Sorun

`SellerPayoutQueueJob` dondurmaya ve itiraza yalnız ödeme satırını **yazarken** bakıyordu; `OutgoingTransferDispatchJob` satırı gönderirken bakmıyordu. Yönetici onayı kapısı açıkken (T169) satır günlerce bekleyebilir. Bu sırada açılan itiraz ödemeyi durdurmuyor, alıcı lehine karardan sonra aynı işlem için hem ödeme hem iade gidebiliyordu (backlog 🔴 `QueuedPayoutSkipsHoldCheck`).

## Yeniden üretim (kriter 1)

Commit `524b2c08`: yalnız test, üretim kodu `origin/main` ile aynı. Gerçek itiraz, karar, iade, onay ve gönderim servisleri; migration uygulanmış SQL Server; zincir yerine kayıt tutan istemci. İkisi de değiştirilmemiş kodda geçti, yani hata var:

1. **Ethereum:** onay bekleyen ödeme varken itiraz açılır, yönetici onaylar → ödeme **itiraz açıkken gönderilir**. Ardından alıcı lehine karar → iade de gönderilir. Aynı işlem için **iki transfer**.
2. Karar önce verilirse gönderilmemiş ödeme satırı `PENDING` kalır ve sonradan onaylanıp gönderilebilir.

Düzeltmeden sonra aynı testler kırmızıya döndü; beklentileri ters çevrilip `PayoutRefundExclusivityTests`'in ilk iki testi oldu.

## Doğrulama tur 1 ve düzeltme 1

**Sonuç: FAIL, tek engel Bulgu 1.** İlk yapımın son denetimi `HasActiveDispute` bayrağını okuyordu; bayrak iki eşzamanlı itiraz yazımında kalıcı olarak yanlış kalabiliyordu.

| Bulgu | Ne | Yapılan |
|---|---|---|
| 1 (S1) | Bayrak zaten açıkken açılan ikinci itiraz işlem satırını yazmıyordu. Aynı anda verilen karar bayrağı kapatıyor, ödeme **açık itiraz varken** gidiyordu. Tersi: aynı anda iki karar bayrağı kalıcı açık bırakıyor, ödeme takılıyordu | İki katman (aşağıda) |
| 2 (S4) | "Kapatma aracıyla bağlayın" yönergesi `FAILED` satırda işlemiyor | Aracın davranışı değişmedi. İki log metni, §M.5, 05, 07 ve backlog satırı düzeltildi |
| 3 (S4) | "Ödeme gitmiş olabilir" diye bekletilen, onaysız iade alarmsız kalabiliyordu | Böyle iade onaylı olsun olmasın, otomatik gönderim açık olsun olmasın `outbound-awaiting-approval` alarmına girer. Kuyruk yaşı sayısından çıkarıldı (aynı satır iki alarm çalmasın) |
| 4, 5 (S4) | İlk denemede kısa servis kesintisi; migration'da dar boşluk | Kod değişmedi; backlog `PayoutNotSentAttestationTool` satırına not |

**Yeniden üretim:** commit `8fa6ee51`, yalnız test. İki sıra, iki ağ: değiştirilmemiş kodda 4/4 geçti, yani hata var. Düzeltmeden sonra beklentileri ters çevrildi.

**Birinci katman — bayrak doğru kalır.** Bayrağı yalnız `ActiveDisputeFlag.RecomputeAsync` yazar: değeri itiraz satırlarından hesaplar ve **değer değişmese de** işlem satırını yazar. `RowVersion` ilerlediği için aynı işlemi okumuş iki yazandan yalnız ilki kaydeder; ikincisi var olan 409 `TRANSACTION_CHANGED_CONCURRENTLY` yanıtını alır. Hash gönderme ve yükseltme uçları da bu yanıtı artık verir (önceden 500 olurdu). Steam okuması kilit altında değildir.

**İkinci katman — bayrağa güvenilmez.** Gönderim öncesi son denetim, onay, onay listesi ve izleme açık itiraz satırına da bakar (`IActiveDisputeReader` portu Transactions'ta, uyarlaması Disputes'ta). Kilit sırası değişmedi.

**İtiraz satırı neden kilit beklemeden okunur (`READ UNCOMMITTED`; yöntem: düzeltme 2):** itiraz yazan yol önce itiraz satırını, sonra işlem satırını yazar; gönderim ise işlem satırını kilitlemiş hâlde itiraz satırını okur. Kilitli okuma ikisini birbirine kilitlerdi. Commit edilmemiş bir itiraz görülürse ödeme yalnız bir tur bekler; yön güvenlidir. Commit edilmemiş bir kapanış okunursa bayrak hâlâ açıktır ve ödeme yine bekler.

**`HasActiveDispute` yazan yollar (tarama):**

| Yol | Durum |
|---|---|
| `DisputeService.OpenAsync`: alıcı itirazı, açılırken otomatik kapanma dahil | ✓ `RecomputeAsync` |
| `DisputeService.SubmitTxHashAsync`: hash'le otomatik kapanma | ✓ `RecomputeAsync` |
| `DisputeService.EscalateAsync` | ✓ `RecomputeAsync` |
| `MisdeliveryDisputeEscalator`: sistem itirazı açma, yükseltme, zaten yükseltilmiş, karardan sonra yeniden yükseltme | ✓ dört kol da `RecomputeAsync` |
| `AdminDisputeService.ResolveAsync`: iki karar yönü | ✓ `RecomputeAsync` |
| İptal, zaman aşımı, mutabakat, yönetici dondurması | Bayrağı yazmaz, yalnız okur |

## Düzeltme 2 (CI)

**Sorun:** CI "3. Unit test" kırmızıydı (`NoRawSqlConventionTests.ProductionSource_DoesNotUseRawSql`). `ActiveDisputeReader` itiraz satırlarını ham SQL ipucuyla (`NOLOCK`) okuyordu; üretim kodunda ham SQL yasak. Düzeltme 1'de birim testlerinin tamamı koşulmadığı için yerelde görülmedi.

**Yapılan:** olağan LINQ sorgusu, ikinci bir bağlantıda `READ UNCOMMITTED` veritabanı işlemiyle. Davranış aynı; konvansiyon testi değişmedi.

**Neden ayrı bağlantı havuzu:** SQL Server yalıtım düzeyini havuza dönen bağlantıda bırakıyor. Ölçüldü (LocalDB, SQL Server 2019 15.0.4382, tek bağlantılı havuz): okuma ortak havuzdan yapılınca çağıranın sonraki sorgusu `READ UNCOMMITTED` (1) ile çalıştı; ayrı havuzla `READ COMMITTED` (2). Okuyucunun bağlantı dizesi yalnız uygulama adıyla ayrılır (`Skinora.ActiveDisputeReader`), bu yüzden o havuzu başka kimse kullanmaz. Aynı kapsamdan ikinci `AppDbContext` almak (`IServiceScopeFactory`) ortak havuzu kullanırdı ve düzeyi her yolda geri almayı gerektirirdi. İşlem satırını kilitli tutan çağıran da kendi havuzundan ikinci bağlantı beklemez.

**Çağıranlar tarandı:** gönderim işi, onay ve onay listesi, izleme. Hiçbiri kendi veritabanı işleminde itiraz yazmıyor; yazsaydı da satırı commit'ten önce görürdü (testte ölçüldü).

**Bilinen fark:** itiraz okuması artık ayrı oturumda olduğu için yalıtım düzeyi yanlışlıkla yükseltilirse SQL Server bunu kilitlenme olarak göremez, okuma zaman aşımına kadar bekler. E1 bozması bunu yakalar.

**Eklenen testler** (`ActiveDisputeFlagTests`): `An_Uncommitted_New_Dispute_Holds_The_Payout_Until_It_Is_Rolled_Back` (2 ağ), `A_Dispute_Writer_Waiting_For_The_Claim_Does_Not_Lock_It_Up` (gerçek itiraz servisi), `Reading_Disputes_Leaves_The_Callers_Connections_Read_Committed`.

## Düzeltme 3: sonucu belirsiz TRON gönderimi yeniden denenmez

**Sorun (yeniden üretim: commit `539e461d`, yalnız test):** TRON servisi satır kimliğini hatırlamaz, her deneme yeni bir işlem imzalar. İlk deneme cevapsız kalıp ikincisi zincirde geri dönünce satır "kesin gitmedi" (`FAILED` + hash) görünüyor ve iade açılıyordu; ilk deneme zincirdeyse **hem ödeme hem iade** gider. Yalın hâliyle ikinci deneme zaten ikinci ödeme olabilir.

**Proje sahibi kararı (2026-12-27):** cevapsız kalan TRON gönderimi kendiliğinden yeniden gönderilmez; durur, alarm verir, elle bakılır.

**Kural (`SingleAttemptSends`; ağ `OutboundSendsAreIdempotent = false`):**
- **Kapsam:** `SELLER_PAYOUT` ve bütün `*_REFUND` türleri. Damga artık TRON'da öteki iade türlerine de yazılır; ödeme / iade dışlaması onlara **uygulanmaz**. Sweep ve iade ücreti toplaması eskisi gibi yeniden denenir.
- **Kesin imzalanmadı** → bugünkü gibi yeniden denenir (400 ise kapanır), damga silinir: servise bağlantı hiç kurulamadı; `deferred`; izin listesindeki kod.
- **Öteki her sonuç** → satır hemen `FAILED`, hash boş, damga dolu, `RetryCount` artmaz, var olan başarısız gönderim uyarısı bir kez.
- **Çökme:** damgalı, hash'siz `PENDING` satır sonraki turda servise sorulmadan aynı hâle gelir (`DISPATCH_INTERRUPTED`). Onay kapısı, engel ya da ağ kesintisi bunu geciktirmez; gönderim durdurulmuşken dokunulmaz.
- Yeni kolon yok; yarım kalan `EarlierAttemptUnresolvedAt` denemesi geri alındı.

**"Bağlantı hiç kurulamadı" kanıtı:** yalnız .NET'in `HttpRequestError.ConnectionError` ve `NameResolutionError` hataları. Gerçek soketle ölçüldü: kapalı port → sayılır; istek ulaştıktan sonra kapanan, sıfırlanan, yarım cevap veren ve zaman aşımına uğrayan bağlantı → sayılmaz.

**İzin listesi (34 kod):** her kod TRON servisinin kodunda (`sidecar-blockchain/src`) tek tek arandı; fırlatıldığı her yer token transferinin imzasından öncedir. Tam liste 08 §3.3b'de ve `SingleAttemptSends.NotSignedCodes`'ta. `TRANSFER_BROADCAST_REJECTED`, `TRANSFER_BROADCAST_FAILED`, `INTERNAL_ERROR`, bilinmeyen kod, boş gövde ve zaman aşımı belirsizdir.

**Damgayı okuyan yerler (tarama):**

| Yer | Sonuç |
|---|---|
| Depozit iade günlük tavanı (`DepositRefundDailyLimit.UsedAsync`) | **Değişti:** belirsiz `FAILED` TRON iadesi sayılmaya devam eder (parası gitmiş olabilir) |
| `PayoutRefundExclusivity` (karar, onay, iade kuyruğu, izleme engeli) | Yalnız `SELLER_PAYOUT` / `BUYER_REFUND` okur; değişmedi |
| İzleme sayıları ve işlem listesi, S22 onay listesi | `Status` okur, damgayı okumaz: belirsiz satır "başarısız gönderim" sayılır; değişmedi |
| Mutabakat, iade ücreti defteri, onay işi, kapatma aracı | Damgayı okumaz; değişmedi |

**Migration (yeni kolon yok, aynı migration):** geriye dönük damga TRON'da bütün iade türlerini kapsar. Denenmiş sayılanlar: `RetryCount > 0`; ayrıca `DepositRefundCountedAt` dolu `PENDING` iade (o alan yayından hemen önce commit edilir, çökmede kalan iz odur). Hiç denenmediği görülen, tavanda bekleyen ve zincirdeki satır ile toplama damgalanmaz. Prova testi 45 satırla SQL Server'da ileri-geri-ileri koşar ve kurulumdan sonraki ilk turda damgalı TRON satırlarının gönderilmediğini de doğrular. **Kalan boşluk:** ilk gönderimi çökmeyle kesilmiş **satıcı ödemesi** iz bırakmaz; DEPLOY_RUNBOOK §K.10'a kurulumdan önce bakılacak iki salt okur sorgu eklendi.

**Beklentisi sahip kararıyla değişen testler:**

| Test | Eski beklenti | Yeni beklenti |
|---|---|---|
| `A_Reverted_Tron_Payout_With_An_Earlier_…` → `A_Tron_Payout_With_An_Unknown_Attempt_Is_Not_Sent_Again_…` (2) | İkinci deneme gider, geri döner | İkinci deneme yok; belirsiz satır, uyarı bir kez; iade yine kapalı |
| `A_Reverted_Tron_Refund_With_An_Earlier_…` → `A_Tron_Refund_With_An_Unknown_Attempt_Is_Not_Sent_Again_…` (2) | Aynı | Aynı |
| `An_Unknown_Answer_Keeps_The_Stamp_…` (TRON) | `PENDING` | `FAILED` (damga yine dolu) |
| `Only_A_Definite_Not_Signed_Answer_…` (TRON, önceki belirsiz deneme; 2 satır) | Bir kez daha sorulur | Hiç sorulmaz |

**Beklentisi aynı kalan, girdisi değişen testler** (geçici hatada yeniden denemeyi ölçüyorlardı; TRON'da artık imzadan önceki bir kod gerekir): `T172c_A_Payout_Retried_After_A_Transient_Failure_Keeps_Its_Sender`, `TransientFailure_IncrementsRetryAndSchedulesNextAttempt`, `TransientFailure_AfterExhaustedRetries_FlipsToFailedAndPublishesEvent`, `Tron_Still_Fails_After_The_Retry_Budget`, `T169a_A_Retry_Of_An_Admitted_Refund_Does_Not_Count_Itself_Twice`, `T169a_A_Failed_Refund_Frees_Its_Room`. `OutboundDispatchStartedAtMigrationRehearsalTests` yeni satırlarla genişledi.

## Doğrulama tur 2'den iki ek

- **Bulgu 2 (S4):** alıcı, karara bağlanmış itirazı API'den yeniden yükseltip satıcı ödemesini bekletebiliyordu. `DisputeService.EscalateAsync` artık `RESOLVED_FOR_SELLER` / `RESOLVED_FOR_BUYER` için de 409 `DISPUTE_CLOSED` döner. Test: `ActiveDisputeFlagTests.A_Ruled_Dispute_Cannot_Be_Escalated_Again` (iki karar; itiraz ve bayrak değişmez, satıcı lehine kararda ödeme sonraki turda gider). Koruma yokken 2/2 kırmızı. 07 §7.10 güncellendi.
- **Bulgu 3 (S4):** `ActiveDisputeReader` yorumundaki "satır kaçıramaz" iddiası yumuşatıldı: planı SQL Server seçer; asıl engel bayraktır, bu okuma ikinci katmandır.

## Doğrulama

| Tur | Commit | Sonuç | Neden |
|---|---|---|---|
| 1 (2026-12-27) | `1151181e` | ✗ FAIL | İtiraz bayrağı iki eşzamanlı yazımda yanlış kalabiliyordu; açık itiraz varken ödeme gidiyordu |
| 2 (2026-12-27) | `7d573898` | ✗ FAIL | Yalnız kırık test: `ActiveDisputeReader` üretim kodunda ham SQL kullanıyordu. Para davranışında engel yok |
| 3 (2026-12-28) | `170412f8` | ✓ PASS | 1 × S3, 3 × S4; kriter 10 kısmi (~) |

**Tur 3 bulgularının kapanışı** (aynı dalda; bu kapanış commit'i ayrıca doğrulanmadı):

| Bulgu | Ne | Yapılan |
|---|---|---|
| 1 (S3) | Üst üste binen iki turu durduran denetimin testi yoktu | Test `A_Row_Another_Run_Has_Just_Taken_Is_Not_Sent_Again` (`SELLER_PAYOUT`, `LATE_PAYMENT_REFUND`). İki koşul ayrı ayrı bozulunca kırmızı (K1, K2); kriter 10 tamam. Üretim davranışı değişmedi |
| 2 (S4) | Yönetici bildirimi "başarısız" diyordu, "gitmiş olabilir" demiyordu | Olayda açık alan `TransferDispatchFailedEvent.OutcomeUnknown` ve ayrı bildirim türü `ADMIN_PAYMENT_OUTCOME_UNKNOWN` (4 dil). Alansız eski olay okunur, olağan başarısızlık sayılır. Satıcının ödeme sorunu cevabı da bu hâlde "inceleniyor" der, satıcının dilinde (4 dil). Kesin başarısızlığın metinleri aynı |
| 3 (S4) | İmzadan önceki iki TRON hatası belirsiz sayılıyor | Servis değişmedi; backlog 🟡 `TronPreSignErrorsLookUnknown` |
| 4 (S4) | Yorum "aynı anda tek tur çalışır" diyordu | Yorum kilidin düşmesi hâlini, sonucunu ve son denetimin neden gerektiğini anlatıyor |

**`OutcomeUnknown` nereden gelir:** satır `FAILED` olurken damganın (`DispatchStartedAt`) durup durmadığından; hata kodu listesi yok, `MayHaveLeft` ile aynı kural. Bu yüzden Ethereum'da servis "bu kimlikle zaten imzalandı" diye reddettiğinde ya da ret önceki belirsiz bir denemeden sonra geldiğinde de yönetici yeni metni görür.

**Bildirim sayısı testi:** `EnumTests` 30 → 31 (yeni tür); başka beklenti değişmedi.

## Yapılan İşler

- **Tek kural, tek yer:** `PayoutRefundExclusivity`. Gönderim işi, onay (AD40/AD41), alıcı lehine karar (AD29), iade kuyruğu ve izleme ekranı aynı tanımı okur.

| Satır | Durum | Sonuç |
|---|---|---|
| Satıcı ödemesi | Dondurulmuş ya da açık/eskale itiraz (bayrak **ya da** itiraz satırı) | Gitmez, `PENDING` bekler, deneme hakkı harcanmaz; engel kalkınca kendiliğinden gider |
| Satıcı ödemesi | İade yolunda (iptal/iade durumu, geri alınmış teslimat ya da iade satırı var) | Kalıcı kapanır: `FAILED` + `REFUND_SUPERSEDED_PAYOUT`, denetim kaydı `SELLER_PAYOUT_CLOSED_FOR_REFUND` |
| Alıcı iadesi | Ödeme gitmiş ya da gitmiş olabilir | Kuyruğa yazılmaz, yazılmışsa gitmez; alarm / hata logu |
| Alıcı iadesi | Dondurulmuş | Bekler |

- **"Gitmiş olabilir" damgası:** yeni kolon `BlockchainTransaction.DispatchStartedAt`. İmza servisine istek gitmeden **önce** commit edilir. Servis kesin "imzalanmadı" derse silinir; zaman aşımı, 5xx ya da çökmede kalır.
- **Alıcı lehine karar (AD29):** ödemeyi aynı veritabanı işleminde kapatır; gitmiş olabilecek ödemede 409 `PAYOUT_MAY_HAVE_LEFT`. Gönderim durdurulmuşken (`outbound.dispatch_paused`) ve gönderilmemiş ödeme varken 409 `OUTBOUND_DISPATCH_PAUSED`: geri yüklemeden sonra satır, ödemenin gittiğini bilmeyebilir.
- **Onay:** engelli satırda 409, kod engelin adıdır (`TRANSACTION_ON_HOLD`, `ACTIVE_DISPUTE`, `REFUND_STARTED`, `PAYOUT_MAY_HAVE_LEFT`). Listede `blockReason`; ekranda Onayla kapalı, altında nedeni (4 dil). İtiraz çözme penceresi ret nedenini gösterir (4 dil).
- **İtiraz açma, dondurma (tekli ve toplu):** eşzamanlı değişiklikte 500 yerine 409 `TRANSACTION_CHANGED_CONCURRENTLY`.
- **İzleme (T172s):** kapatılan ödeme "başarısız gönderim", engelli satır "onay bekliyor" sayılmaz.

## Yarış: yöntem ve gerekçe (kriter 6)

**Seçilen:** işlemin satır kilidi + `RowVersion`. İkisi de kodda var olan desenler: kilit `DepositRefundDailyLimit.LockAsync` gibi `UPDATE` ile alınır ve yayından önce commit edilir; sürüm denetimi AD32'deki 409 `TRANSACTION_CHANGED_CONCURRENTLY` gibi çalışır.

Gönderim işi kilidi alır, durumu kilit altında yeniden okur, damgayı yazar, commit eder, sonra gönderir.

- Rakip (itiraz, dondurma, karar) **önce** commit ettiyse görülür, gönderilmez.
- Rakip işlemi **önce okuyup sonra** yazıyorsa kaydı düşer: kilit satırı yazdığı için `RowVersion` ilerlemiştir.
- Rakip **sonra** başlarsa damgayı görür; alıcı lehine karar reddedilir.

**Neden yalnız biri yetmez:** yalnız kilit, işlemi önceden okumuş rakibi yakalamaz. Yalnız sürüm denetimi, "ödeme başladı" bilgisini sonraki okuyucuya bırakmaz. Kilit zincir çağrısı boyunca **tutulmaz** (çağrı dakikalar sürebilir); bu yüzden damga gerekir.

**Eşzamanlı test:** `Send_And_Rival_At_The_Same_Moment_Only_One_Happens`: 3 rakip × 2 ağ × 25 tur, aynı anda başlatılır. İki sıra da gerçekten oluştu (25 turda gönderim önce 9–21, rakip önce 4–16; üç koşu). Gönderimin kazandığı her turda alıcı lehine karar reddedildi; hiçbir turda iki transfer olmadı.

**Testin bulduğu hata:** ilk yazımda aday sorgusu iki tabloyu birleştiriyordu ve eşzamanlı kararla kilitlendi (deadlock; çift gönderim olmadı, tur düştü). Engelli satırlar artık tablo tablo okunuyor; kilit sırası her yerde önce `Transactions`, sonra `BlockchainTransactions`.

**İtiraz yazanların kendi yarışı (düzeltme 1):** `Two_Dispute_Writers_At_The_Same_Moment_Leave_The_Flag_Right`: karar ↔ yeni itiraz ve karar ↔ karar, 2 ağ, 15'er tur. Her turda bayrak itiraz satırlarıyla aynı kaldı.

## Başlatma yollarının taraması (kriter 8)

| Yol | Kapsam |
|---|---|
| Yönetici dondurması (AD19b), kullanıcı bazlı toplu dondurma (AD19d) | ✓ kapsanıyor |
| Hesap işareti ve yaptırım eşleşmesinin otomatik dondurması | ✓ aynı `IsOnHold`; bkz. sınırlılık 3 |
| Dondurmanın kaldırılması (AD19c), dondurmadan iptal | ✓ kalkınca gider; iptalde ödeme kapanır |
| Alıcının açtığı ve sistemin açtığı itiraz | ✓ bayrak ve itiraz satırı. İlk yapımda yalnız bayrağa bakılıyordu ve bayrak yarışta yanlış kalabiliyordu (tur 1, Bulgu 1) |
| Alıcı lehine karar (AD29) | ✓ ödeme aynı işlemde kapanır ya da karar reddedilir |
| Satıcı lehine karar | ✓ engel kalkar, ödeme kendiliğinden gider |
| Mutabakatta geri alınmış teslimat (otomatik iade) | ✓ iade yolu |
| Zaman aşımı, satıcı/alıcı iptali, yönetici iptali (AD19) | ✓ iptal durumu; iade kuyruğunda ve gönderimde denetim |
| Platform genelinde süre dondurma (bakım, Steam ya da ağ kesintisi) | Kapsam dışı: süreleri durdurur, işlemi şüpheli saymaz |
| Kullanıcı askıya alma (AD20) | Kapsam dışı: tek başına işlemi dondurmaz (bugünkü kural) |
| Fazla / eksik / yanlış token / geç ödeme iadeleri | Kapsam dışı: emanet tutarı değildir, satıcı ödemesiyle çakışmaz |
| Depozit → sıcak cüzdan toplaması, sıcak → soğuk aktarım (AD39) | Kapsam dışı: para platformda kalır |

## Etkilenen Modüller / Dosyalar

- `backend/src/Modules/Skinora.Transactions/Application/Transfers/`: `PayoutRefundExclusivity.cs` (yeni), `OutgoingTransferDispatchJob.cs`, `PaymentRefundToBuyerConsumer.cs`
- `backend/src/Modules/Skinora.Transactions/Application/Admin/`, `.../Domain/Entities/BlockchainTransaction.cs`, `BlockchainTransactionConfiguration.cs`
- `backend/src/Modules/Skinora.Disputes/Application/`: `DisputeService.cs`, hata kodları ve sonuç türleri; düzeltme 1: `ActiveDisputeFlag.cs`, `ActiveDisputeReader.cs` (yeni), `MisdeliveryDisputeEscalator.cs`, `DisputesModule.cs`; port `Skinora.Transactions/Application/Transfers/IActiveDisputeReader.cs` (yeni)
- `infra/grafana/provisioning/alerting/rules.yml`: alarm açıklaması (düzeltme 1)
- `backend/src/Skinora.API/`: `Services/AdminDisputeService.cs`, `Services/OutboundApprovals/`, `Services/AdminMonitoring/`, dört denetleyici
- `backend/src/Skinora.Shared/`: `AuditAction`, `RefundBlockedReason`, migration `20261227161046_T172t_OutboundDispatchStartedAt`; `Skinora.Platform` `AuditLogCategoryMap`
- `frontend/src/`: `OutboundApprovalPanel.tsx`, `DisputeResolveModal.tsx`, `lib/api/admin.ts`, `types/enums.ts`, `i18n/messages/{tr,en,es,zh}.json`
- düzeltme 3: `SingleAttemptSends.cs` (yeni), `OutgoingTransferDispatchJob.cs`, `HttpBlockchainTransferClient.cs`, `IBlockchainTransferClient.cs`, `UnconfiguredBlockchainService.cs`, `DepositRefundDailyLimit.cs`, migration
- kapanış: `TransferDispatchFailedEvent.cs`, `NotificationType.cs`, `TransferDispatchFailedAdminNotificationConsumer.cs`, `EmailCategoryMap.cs`, `NotificationTemplates*.resx`, `BlockchainPayoutVerifier.cs`, `PayoutUnderReviewMessage.cs` (yeni), `rules.yml`, ön yüzde `enums.ts` ve `notification-icons.ts`
- Belgeler: 03 v3.21, 04 v4.27, 05 v3.58, 06 v6.53, 07 v4.41, 08 v3.61, `plan/11_F9.md` v1.48, DEPLOY_RUNBOOK (§K.10, §M.5), DEFERRED_BACKLOG, DOC_CHANGELOG, tracker

## Kabul Kriterleri Kontrolü (yapım)

Test adları `PayoutRefundExclusivityTests` içindedir.

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Önce yeniden üretim | ✓ | Commit `524b2c08`, 2/2; yukarıda |
| 2 | Dondurma / itirazda gitmez, `PENDING`, hak harcanmaz, sonra kendiliğinden gider | ✓ | `An_Approved_Payout_Waits_For_The_Dispute_…`, `…_For_The_Hold_…`, `A_Hold_Or_Dispute_Landing_Mid_Run_…`, `Blocked_Payouts_Do_Not_Starve_The_Batch`. Tur 1'de kısmi ✗ (Bulgu 1); düzeltme 1: `ActiveDisputeFlagTests` (14), `An_Unresolved_Dispute_Always_Writes_The_Flag` |
| 3 | İade yolunda ödeme kalıcı kapanır + denetim kaydı | ✓ | `An_Already_Approved_Payout_Is_Closed_By_The_Buyer_Ruling_And_Audited`, `The_Dispatcher_Closes_…`, `The_Payout_Claim_Refuses_And_Closes_…` |
| 4 | Onay geçersiz kılmaz, anlaşılır hata, listede engel (4 dil) | ✓ | `The_Approval_List_And_The_Approval_Name_The_Same_Reason`, `AdminOutboundApprovalsEndpointTests`, `OutboundApprovalPanel.test.tsx` |
| 5 | Ters yön: ödeme gitmiş/belirsizse karar ve iade yok | ✓ | `A_Buyer_Ruling_Is_Refused_…` (6 hâl × 2 ağ), `A_Refund_Is_Neither_Queued_Nor_Sent_…`, `DisputeResolveModal.test.tsx` |
| 6 | Yarışta yalnız biri | ✓ | Yukarıda; ayrıca `A_Send_Waits_For_An_Uncommitted_Dispute_…`, `A_Dispute_That_Read_…`, `A_Hold_That_Read_…` |
| 7 | İki ağ; olağan yol değişmez; var olan testler değişmeden geçer | ✓ | Testler iki ağda; değişen test dosyaları aşağıda. Düzeltme 3'e kadar davranış beklentisi değişmedi; düzeltme 3'te TRON'da belirsiz cevap sonrası beklentiler sahip kararıyla değişti ("Düzeltme 3" bölümündeki tablo) |
| 8 | Başlatma yolları taraması | ✓ | Yukarıdaki tablo |
| 9 | Belgeler | ✓ | Yukarıdaki liste |
| 10 | Bozma tablosu | ✓ | Aşağıda; tur 3'te kısmi (~) idi, kapanıştaki K1 ve K2 ile tamam |

**Değişen var olan testler:**
- `EnumTests` (35 → 36 değer) ve `AuditLogCategoryMapTests` (11 → 12): yeni denetim kaydı türü.
- `AdminOutboundApprovalsEndpointTests.EveryRefusal_…`: yeni ret nedeni için dört satır. Dosyadaki `EveryApprovalError_HasARowInTheMappingTable` her yeni ret için satır istiyor.
- `catalog-parity.test.ts` (35 → 36): aynı denetim kaydı türü.
- `FinalInboundConfirmedMigrationRehearsalTests` (yardımcı metot): satırı eski şema düzeyinde bütün kolonlarıyla okuyordu, yeni kolon orada yok. Artık yalnız karşılaştırdığı üç kolonu okur; beklentiler aynı.

İlk yapımda davranış beklentisi değişen test yok (düzeltme 3'ünkiler kendi bölümünde).

**Düzeltme 1'de değişen var olan testler** (beklentiler aynı, yalnız kurulum):
- `DepositRefundDailyLimitTests`, `NetworkQueueIsolationTests`, `OutboundApprovalTests`, `OutboundRowClosureTests`, `PayoutHotWalletReconciliationTests`, `TradeProtectionWaitTimeTests`: yeni kurucu parametresi.
- `PayoutRefundExclusivityTests`: `The_Stamp_Is_Committed_Before_The_Request_Leaves` ve eşzamanlı testin alıcı kararı kolu, bayrağı kapalı ama itirazı açık bir işlemle başlıyordu. Açık itiraz satırı artık tek başına gönderimi durdurduğu için itiraz gönderim sırasında açılıp karara bağlanıyor.
- `MonitoringStatusAndExportServiceTests.Attention_ListsEveryKindOfProblem`: aynı neden; eskale itiraz, onay bekleyen ödemesi olmayan işleme taşındı.

## Test Sonuçları

Yerel, LocalDB, 2026-12-27. Docker isteyen Notifications testleri koşulmadı, CI'a kaldı.

| Tür | Sonuç | Detay |
|---|---|---|
| Shared · Platform · Transactions | ✓ 737/737 · 257/257 · 2230/2230 | İlk koşuda |
| Disputes · Fraud | ✓ 83/83 · 101/101 | |
| Payments · Steam · Users · Auth · Admin · Realtime | ✓ 6 · 104 · 62 · 148 · 22 · 44 | |
| API, tam | 1762/1763 | Düşen: `FinalInboundConfirmedMigrationRehearsalTests.RunningTheCorrectionAgain_…` (aşağıda). Tam paket bu düzeltmeden sonra yeniden koşulmadı |
| API, düzeltmeden sonra | ✓ 47/47 | Bütün migration provaları |
| `PayoutRefundExclusivityTests`, son hâl | ✓ 54/54 | Yarış testleri dahil; sonradan eklenen iki testle |
| Frontend | ✓ 941 geçti, 1 atlandı | Tam vitest; tsc, eslint (değişen klasörler), prettier (değişen dosyalar), `i18n:check` temiz |
| Derleme / biçim | ✓ | Release 0 hata; `dotnet format --severity error` temiz |
| E2E | Koşulmadı | |

Birim ve Transactions testleri main birleştirmesinden önceki kod hâlinde koşuldu; #427 yalnız belge değiştirdi. Sonrasında üretim kodunda yalnız iki log metni değişti.

### Düzeltme 1'den sonra

| Tür | Sonuç | Detay |
|---|---|---|
| Disputes, tam | ✓ 88/88 | |
| Transactions, tam | ✓ 2235/2235 | |
| API, tam | ✓ 1779/1779 | |
| Derleme / biçim | ✓ | Release 0 hata; `dotnet format --severity error` temiz |
| Öteki backend projeleri, frontend, E2E | Koşulmadı | Ön yüz değişmedi; öteki projeler CI'a kaldı |

### Düzeltme 2'den sonra

| Tür | Sonuç | Detay |
|---|---|---|
| Birim, bütün çözüm | ✓ 3457/3457 | CI "3. Unit test" adımının süzgeci; `NoRawSqlConventionTests` dahil |
| Disputes, tam | ✓ 88/88 | |
| Transactions, tam | ✓ 2235/2235 | |
| API: NetworkDimension, itiraz, izleme, onay | ✓ 840/840 | Tam API paketi yeniden koşulmadı, CI'a kaldı |
| Derleme / biçim | ✓ | Release 0 hata; `dotnet format --severity error` temiz |

### Düzeltme 3 ve tur 2 eklerinden sonra (2026-12-28)

| Tür | Sonuç | Detay |
|---|---|---|
| Birim, bütün çözüm | ✓ 3481/3481 | CI "3. Unit test" adımının süzgeci |
| Disputes, tam | ✓ 88/88 | |
| Transactions, tam | ✓ 2259/2259 | |
| API, tam | ✓ 1794/1794 | |
| Derleme / biçim | ✓ | Release 0 hata; `dotnet format --severity error` temiz |
| Ön yüz, E2E, gerçek TRON servisi | Koşulmadı | Ön yüz ve servis kodu değişmedi |

### Kapanıştan sonra (2026-12-28)

| Tür | Sonuç | Detay |
|---|---|---|
| Birim, bütün çözüm | ✓ 3491/3491 | CI "3. Unit test" adımının süzgeci |
| Notifications, tam | ✓ 371/371 | |
| Transactions, tam | ✓ 2265/2265 | |
| API: `NetworkDimension` ve ödeme sorunu | ✓ 300/300 | Tam API paketi koşulmadı, CI'a kaldı |
| Frontend | ✓ 941 geçti, 1 atlandı | Tam vitest; tsc ve değişen dosyalarda eslint, prettier temiz |
| Derleme / biçim | ✓ | Release 0 hata; `dotnet format --severity error` temiz |
| E2E | Koşulmadı | |

## Bozma tablosu

Her bozma tek tek uygulandı, ilgili testler LocalDB'de koşuldu, dosya geri alındı.

| # | Bozma | Sonuç |
|---|---|---|
| M1 | Ödemede dondurma denetimi kalkar | RED (2) |
| M2 | Ödemede itiraz denetimi kalkar | RED (2) |
| M3 | Ödemede iade yolu denetimi kalkar | RED (1) |
| M4 | İadede "ödeme gitmiş olabilir" denetimi kalkar | RED (2) |
| M5 | İadede dondurma denetimi kalkar | RED (1) |
| M6 | İade yolu: iptal/iade durumları sayılmaz | RED (3) |
| M7 | İade yolu: geri alınmış teslimat sayılmaz | İlk koşuda **GREEN** → test eklendi → RED (1) |
| M8 | İade yolu: iade satırının varlığı sayılmaz | İlk koşuda **GREEN** → test eklendi → RED (1) |
| M9 | Damgalı PENDING ödeme "gitmiş olabilir" sayılmaz | RED (2) |
| M10 | Damgalı FAILED ödeme "gitmiş olabilir" sayılmaz | RED (2) |
| M11 | Geri yükleme notu sayılmaz | RED (2) |
| M12 | Zincirde geri dönmüş ödeme de "gitmiş" sayılır | RED (2) |
| M13 | Damga yazılmaz | RED (1) |
| M14 | Satır kilidi alınmaz | RED (2) |
| M15 | Gönderimden önceki denetim hiç çağrılmaz | RED (2) |
| M16 | Belirsiz cevapta da damga silinir | RED (2) |
| M17 | Damga hiç silinmez | RED (5) |
| M18 | Sonraki denemenin "ertelendi" cevabı TRON'da da damgayı siler | RED (1) |
| M19 | Sonraki denemenin reddi damgayı siler | RED (2) |
| M20 | "Bu kimlikle imzalandı" retleri damgayı siler | RED (2) |
| M21 | Engelli satır parti yerini alır | RED (1) |
| M22 | Gönderim işi iade yolundaki ödemeyi kapatmaz | RED (1) |
| M23 | İade gönderilirken bekleyen ödeme kapatılmaz | RED (1) |
| M24 | Kapatma denetim kaydına yazılmaz | RED (2) |
| M25 | Karar bekleyen ödemeyi kapatmaz | RED (2) |
| M26a | Kararın ilk denetimi kalkar (ikinci katman durur) | **GREEN** — bilinçli çift katman (M26c) |
| M26b | Kararın kilit altındaki ikinci denetimi kalkar (ilki durur) | İlk koşuda **GREEN** → test eklendi → RED (1) |
| M26c | Kararın iki denetimi birden kalkar | RED (2) |
| M27 | Gönderim durdurulmuşken karar engellenmez | RED (1) |
| M28 | İade kuyruğa alınırken denetim yapılmaz | RED (2) |
| M29 | Onay denetlemez | RED (1) |
| M30 | Onay listesi engeli göstermez | RED (1) |
| M31 | İtiraz açmada çakışma yakalanmaz | RED (1) |
| M32 | Dondurmada çakışma yakalanmaz (tekli ve toplu) | RED (1) |
| M33 | İzleme kapatılan ödemeyi başarısız sayar | RED (1) |
| M34 | Migration eski denenmiş satırları damgalamaz | RED (1) |
| F1 | Engelli satırda Onayla açık kalır (ön yüz) | RED (4) |
| F2 | İtiraz penceresi ret nedenini göstermez (ön yüz) | RED (3) |

M7, M8 ve M26b'nin gösterdiği üç boşluk için iki test eklendi (`The_Dispatcher_Closes_The_Payout_Of_A_Reversed_Or_Already_Refunded_Delivery`, `A_Payout_Found_On_Chain_While_The_Buyer_Ruling_Is_Written_Undoes_The_Ruling`).

**M26a yeşil kalır, beklenen:** kararın ilk denetimi yalnız erken cevap içindir; aynı kuralı kilit altındaki ikinci denetim de uygular ve aynı kodu döner. İkisi birden kalkınca kırmızıdır (M26c).

### Düzeltme 1

M1–M34 yeniden koşulmadı.

| # | Bozma | Sonuç |
|---|---|---|
| D1 | Bayrak değeri değişmeyince işlem satırı yazılmaz | RED (11) |
| D2 | Bayrak hesabı öteki itiraz satırlarına bakmaz | RED (7) |
| D3 | Açmada bayrak yalnız kapalıysa yazılır (eski kod) | RED (5) |
| D4 | Otomatik kapanmada bayrak hesaplanmaz | RED (1) |
| D5 | Yükseltmede bayrak yazılmaz | RED (1) |
| D6 | Kararda bayrak hesaplanmaz | RED (9) |
| D7 | Hash göndermede çakışma yakalanmaz | RED (1) |
| D8 | Yükseltmede çakışma yakalanmaz | RED (1) |
| D9 | Kararda çakışma yakalanmaz | RED (7) |
| D10 | Açık itiraz satırına bakılmaz (ikinci katman) | RED (3) |
| D11 | İtiraz satırı kilit bekleyerek okunur | RED (1) |
| D12 | İtiraz okuyucusunun kaydı kalkar | RED (1) |
| D13 | Sistem itiraz açarken bayrak yazılmaz | RED (1) |
| D14 | Sistem yükseltirken bayrak yazılmaz | İlk koşuda **GREEN** → test eklendi → RED (2) |
| D15 | Zaten yükseltilmiş itirazda bayrak yazılmaz | İlk koşuda **GREEN** → test eklendi → RED (2) |
| D16 | Karardan sonra yeniden yükseltmede bayrak yazılmaz | RED (2) |
| D17 | Bekletilen iade alarma girmez | RED (4) |
| D18 | Bekletilen iade kuyruk yaşı sayısında da kalır | RED (2) |

D14 ve D15 için eklenen test: `MisdeliveryDisputeEscalatorTests.An_Unresolved_Dispute_Always_Writes_The_Flag`.

### Düzeltme 2

| # | Bozma | Sonuç |
|---|---|---|
| E1 | İtiraz okuması `READ COMMITTED` olur | RED (4) |
| E2 | Okuyucu çağıranın bağlantı havuzunu kullanır | RED (1): sonraki sorgu `READ UNCOMMITTED` |

### Düzeltme 3

| # | Bozma | Sonuç |
|---|---|---|
| G1 | Kural ve çökme adımı birlikte kalkar (eski davranış) | RED (14 birim + 7 API; yeniden üretim testleri dahil) |
| G2 | Yalnız kural kalkar (çökme adımı durur) | RED (12 + 1). Yeniden üretim testleri yeşil kalır: çökme adımı ikinci denemeyi yine engeller |
| G3 | Çökmede kalan satır kapatılmaz | RED (6) |
| G4 | `TRANSFER_BROADCAST_FAILED` izin listesine girer | RED (6) |
| G5 | Her bağlantı hatası "servise ulaşılmadı" sayılır | RED (4) |
| G6 | "Servise ulaşılmadı" bilgisi yok sayılır | RED (3) |
| G7 | Öteki iade türleri damgalanmaz | RED (9) |
| G8 | Tavan belirsiz iadeyi saymaz | RED (1) |
| G9 | Sweep'ler kurala girer | RED (2) |
| G10 | Ethereum kurala girer | RED (5) |
| G11 | Uyarı yayınlanmaz | RED (12) |
| G12 | Bu sırada bağlanmış hash'in üzerine yazılır | RED (1) |
| G13 | Migration TRON iade türlerini damgalamaz | RED (1) |
| G14 | Migration çökme izini (`DepositRefundCountedAt`) saymaz | RED (1) |
| G15 | Karara bağlanmış itiraz yükseltilebilir | RED (2) |

M, D ve E bozmaları yeniden koşulmadı.

### Kapanış

| # | Bozma | Sonuç |
|---|---|---|
| K1 | Gönderim işindeki `singleAttempt && !firstAttempt` denetimi etkisiz | RED (2: iki tür) |
| K2 | `TryStampAsync`'te `DispatchStartedAt == null` koşulu yok | RED (1: `LATE_PAYMENT_REFUND`; ödeme bu yolu kullanmaz) |
| K3 | `OutcomeUnknown` hiç dolmaz | RED (12 birim + 1 API) |
| K4 | Bildirim alana bakmaz | RED (1) |
| K5 | Satıcı metni belirsiz hâli ayırmaz | RED (4: dört dil) |
| K6 | Satıcı metni zincirde geri dönmüş satırda da "inceleniyor" der | RED (1) |

Önceki bozmalar kapanışta yeniden koşulmadı.

## Kararlar (öneriyle kaydedildi — ⚠ PARA, yönetici/sahip görmeli)

1. **Belirsizlik iadeyi durdurur.** Ödemenin cevabı alınamadıysa alıcı lehine karar verilemez. Ters seçim çift ödeme riski taşır. Bedeli: operatör ödemeyi zincirde bulana kadar alıcı bekler. Kapatma aracı (AD33–AD37) hash'i yalnız `PENDING` satıra bağlar; deneme hakkı bitmiş `FAILED` satır bağlanamaz (DEPLOY_RUNBOOK §M.5).
2. **İtiraz, alıcı iadesini durdurmaz;** dondurma durdurur. İade satırı varken işlem zaten kapanmıştır ve iade alıcının istediği şeydir.
3. **Kapatılan ödeme için yeni durum değeri açılmadı** (`FAILED` + kod). Yeni durum, veritabanı kısıtlarını ve bütün raporları etkilerdi.
4. **Gönderim durdurulmuşken karar engeli** yalnız gönderilmemiş ödemesi olan işlemde geçerlidir.
5. **Bekletilen iade için yeni alarm açılmadı** (düzeltme 1); var olan `outbound-awaiting-approval` kullanıldı, çünkü TRON'da kuyruk yaşı alarmı yok.
6. **`deferred` cevabı kesin "imzalanmadı" sayılır** (düzeltme 3): talimattaki iki maddede adı geçmiyor; servis bu işareti yalnız imzadan önce attığı hatada koyuyor (koddan okundu).
7. **Dört yakıt hazırlığı kodu listede** (`FEE_ESTIMATE_HTTP_ERROR`, `FALLBACK_TRX_BUILD_FAILED`, `FALLBACK_TRX_BROADCAST_REJECTED`, `FALLBACK_TRX_BROADCAST_FAILED`): aday raporu bunları temkinen belirsiz saymıştı. Kodda yalnız depozite gönderilen TRX'e aittir, token transferinden önce fırlatılır. Yeniden deneme en çok yeniden TRX gönderir, alıcıya ikinci ödeme çıkmaz.
8. **Belirsiz iade tavana sayılır** (düzeltme 3): saymamak, gitmiş olabilecek paranın üstüne yeni iade açardı.

## Gerçek Uç
- Gerçek uç: yok. İmza servislerine giden isteğin biçimi değişmedi; yalnız isteğin gönderilip gönderilmeyeceği değişti. Servis cevaplarının anlamı (`deferred`, 400 kodları) `sidecar-*` kodundan okundu, gerçek ağda denenmedi.

## Altyapı Değişiklikleri
- Migration: Var — `20261227161046_T172t_OutboundDispatchStartedAt` (nullable kolon + denenmiş, hash'siz ödeme/iade satırlarının doldurulması). Down kolonu düşürür.
- **Kurulum:** gönderim durdurulmuşken uygulanır (DEPLOY_RUNBOOK §K.10).
- Config/env, Docker, yeni bağımlılık: Yok

## Commit & PR
- Branch: `task/T172t-odeme-son-denetim`
- Commit: `8ab8ff45` (görev tanımı) · `524b2c08` (yeniden üretim) · `720c1bca` (kod + testler) · `e06f09b1` (ön yüz) · main birleştirmesi (#427, yalnız belge) · belgeler, ek testler ve rapor · `8fa6ee51` (düzeltme 1: Bulgu 1 yeniden üretimi) · düzeltme 1: kod, testler, belgeler, rapor (sonraki commit) · düzeltme 2 (ham SQL yerine `READ UNCOMMITTED` + ayrı bağlantı havuzu) · `539e461d` (düzeltme 3 yeniden üretimi) · `77030d14` (düzeltme 3: kod, testler, belgeler) · `4710c116` (tur 2 ekleri) · `170412f8` (rapor) · kapanış: tur 3 bulguları ve belgeler (sonraki commit)
- PR: #429
- CI: yönetici izler

## Known Limitations / Follow-up
1. **"Gönderilmedi" diyebilen araç yok.** Cevabı belirsiz kalan ödeme zincirde bulunamazsa alıcı lehine karar yolu kapalı kalır. `FAILED` olmuş belirsiz ödeme zincirde bulunsa bile bağlanamaz, işlem kendiliğinden tamamlanmaz (sahip kararı 2026-12-27: araç yapılmaz, elle çözülür; DEPLOY_RUNBOOK §M.5).
2. **Dondurulmuşken zincirde onaylanan ödeme işlemi tamamlamıyor;** T172t'den önce de böyleydi (backlog `HeldPayoutConfirmationNeverCompletes`, koddan okundu).
3. **Otomatik toplu dondurma eşzamanlı değişiklikte bütünüyle düşer;** önceden de böyleydi (backlog `CascadeHoldLosesRowVersionRace`, koddan okundu).
4. **Geri yüklemeden sonra hiç bulunmayan ödeme satırı** (yedekten eski) görülemez; §N.8 mutabakatı geçerlidir.
5. **Kurulum anında yarıda kesilmiş satıcı ödemesi** (ve Ethereum iadesi) migration'da ayırt edilemez; gönderim önce durdurulur ve DEPLOY_RUNBOOK §K.10'daki sorguyla bakılır.
6. **Onayın itiraz denetimi kilit altında değildir;** kesin denetim gönderimden hemen önce kilit altında yapılır. Onaydan hemen sonra açılan itiraz ödemeyi yine durdurur.
7. **Belirsiz TRON satırını sistemden çözen araç yok** (düzeltme 3): gitmediği görülse de yeniden gönderilemez, gittiği görülse de hash bağlanamaz (sahip kararı 2026-12-27: elle çözülür). Kısa bir cevap kaybı bile elle inceleme ister; otomatik denemenin dönmesi servise gönderim günlüğü eklenmesine bağlı (backlog `TronTransientExhaustionMayDoublePay`).
8. **Satıcının ödeme sorunu metni kapandı** (kapanış). Bu uç yalnız `COMPLETED` işlemde çalışır; belirsiz ödemeli işlem olağan yolda tamamlanmadığı için metnin görülmesi seyrektir. Aynı uçtaki öteki metinler yalnız Türkçedir.
9. **T172t'den önce birden çok denenmiş TRON satırı:** hash'li `FAILED` olsa da önceki denemesi gitmiş olabilir; sistem iadeyi durdurmaz, önce zincire bakılır (DEPLOY_RUNBOOK §M.5).

## Notlar
- Working tree: temiz (yeni worktree `C:\projects\Escrow-T172t`, `origin/main` `ba7517f1`'den).
- Main CI (Adım 0): `52133678615` (#426 CI) success, `52133678630` (#426 Docker) success, `52109477492` (#425 CI) success.
- Bağımlılık: yok (T169, T172a birleşik).
