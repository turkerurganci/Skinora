# T176 — Kesinleşen her ödeme satırı kalıcı bir sonuç alır (⚠ PARA)

**Faz:** F10 | **Durum:** ✓ Tamamlandı (doğrulama tur 1 ve dar tur 2 PASS) | **Tarih:** 2026-12-29

---

## Sorun

Yönetici bir işlemi dondurmuşken kesinleşen ödeme hiç işlenmiyordu: satır `CONFIRMED` oluyor, karar reddediliyor ve bir daha kimse bakmıyordu. Dondurma kalksa da işlem ilerlemiyor, süre dolunca ya da yönetici iptal edince **iadesiz** kapanıyordu. "Görüldü" (`DETECTED`) satırı varken gelen geç ödeme bildirimi de boşa düşüyordu (backlog 🔴 `HeldPaymentNeverReprocessed`).

## Yeniden üretim

Commit `58171bdb`: yalnız test, üretim kodu `origin/main` `3c71cc79` ile aynı. Gerçek webhook, dondurma, iptal ve süre dolması servisleri; migration uygulanmış SQL Server (LocalDB). `HeldPaymentReprocessingTests` 4/4 **kırmızı**:

| Test | Değiştirilmemiş kodda görülen |
|---|---|
| Dondurma kalkınca işlem ilerler | `PAYMENT_RECEIVED` beklenirken `SELLER_CONFIRMED` |
| Süre dolunca iadesiz iptal olmaz | `CANCELLED_TIMEOUT` |
| Yönetici iptalinde iade edilir | İade satırı yok |
| `DETECTED` satır varken geç bildirim işlenir | Satır `DETECTED` kaldı |

Düzeltmeden sonra aynı testler değişmeden 4/4 yeşil.

## Yapılan İşler

- **Tek adım** (`PaymentOutcomeProcessor`): sonucu boş kesinleşmiş ödemelere eskiden yeniye, her biri kendi veritabanı işleminde ve işlem satırı kilitliyken karar verir. Altı çağıran: ödeme webhook'u, geç ödeme webhook'u, dondurmanın kalkması (devam ve iptal), yönetici iptali, ödeme süresinin dolması, `DeadlineScannerJob`'un her turu.
- **Kalıcı sonuç:** `PaymentOutcome` ve `RefundSourcePaymentId`; iki CHECK, `(RefundSourcePaymentId, Type)` tekilliği, sonuçsuz ödeme indeksi.
- **Ağ ücreti kilitten önce.** Kilit altında iade gerektiği anlaşılır ama tahmin yoksa satır bırakılır, tahmin alınır, adım yeniden çalışır.
- **Süre dolması** sonuçsuz ödeme varken işlemi "ödenmedi" diye iptal etmez.
- **Geç ödeme bildirimi** `DETECTED` satırı kesinleştirip işler.
- **Kabul edilmiş ödeme kaydı olmayan iade:** iade isteği olayının yeni, ikinci tüketicisi para alarmı verir; iadeyi isteyen bütün yolları kapsar. İade tüketicisinin kurucusu değişmedi.
- **Geçiş** (`20261228071024_T176_PaymentOutcome`): eski satırlara sonuç ve kaynak yazar; bilemediğini boş bırakır ve raporlar.

## Yapım sırasında bulunan iki risk

1. **Kilitlenme (SQL Server 1205).** Yarış testi arada bir düştü. Süre dolması ve iptal önce depozit adresini, sonra işlemi yazıyor; adım ise işlemi kilitleyip sonra adresi okuyordu. Para zararı yoktu (kurban yeniden denenir), ama yönetici iptali 500 alabilirdi. Adres artık kilitten önce okunuyor; başka bir kilitlenmede adım en çok 3 kez kendisi yeniden deniyor. İkisinin de belirli (rastlantısız) testi var.
2. **Geçişten sonra eski sürümün çalışması.** Eski sürüm bu arada bir ödeme kabul ederse sonucu boş kalır; yeni sürüm onu "ikinci ödeme" sanıp iade ederdi (işlem sürerken). Kod artık bunu tanır: işlem ödemesini almış ama kabul edilmiş satırı yoksa, o ana kadar kesinleşmiş son tam ödemeye `ACCEPTED` yazar, para hareket etmez. Ayrıca geçiş backend durdurulmuşken uygulanır (DEPLOY_RUNBOOK §K.10).

## Yarışlar (O2)

| Yarış | Koruma | Test |
|---|---|---|
| Adım iki kez aynı anda | İşlem satırı kilidi, sonra sonuç yeniden okunur | `Two_Steps_At_Once_Raise_One_Alarm`, `…_Open_One_Refund_Per_Payment` |
| Webhook ile dondurma / kaldırma | Dondurma kilit altında yeniden okunur; kaldıran `RowVersion` ile 409 alır | `A_Hold_Committed_Between_…`, `A_Webhook_And_A_Hold_Release_At_Once_…` |
| Webhook ile süre dolması | Aynı kilit ve `RowVersion`; önce karar, sonra iptal | `A_Timeout_Between_…`, `A_Payment_Accepted_While_The_Timeout_Is_Being_Written_Wins`, `A_Webhook_And_A_Timeout_At_Once_…` (20 tur) |
| Son dayanak | Veritabanı aynı ödemeye aynı türde ikinci iadeyi reddeder | `The_Database_Refuses_A_Second_Refund_…` |

Kilit sırası: `Transactions`, sonra `BlockchainTransactions`.

## Geçiş kuralları

| Eski satır | Yazılan |
|---|---|
| `PaymentReceivedAt`'e kadar kesinleşmiş son tam ödeme | `ACCEPTED` |
| Tamamı iade edilmiş ödeme | `REFUND_QUEUED`, iade ödemeye bağlanır |
| Eski kodun tartıp alarm verdiği ödeme | `REFUND_BLOCKED` |
| Dondurma yüzünden hiç işlenmemiş tam ödeme | **Boş**, raporlanır; açılıştan sonra adım işler |
| Tek ödemeye bağlanamayan iade | Kaynağı **boş**, raporlanır; o işlemde kendiliğinden iade açılmaz, istenirse yönetici uyarılır |

İade ödemeye yalnız tek seçenek kaldığında bağlanır (tür, tutar ve zaman uyar). Rapor: işlem başına bir denetim kaydı (`REFUND_BLOCKED`, `T176_MIGRATION_REVIEW`); sorgusu DEPLOY_RUNBOOK §K.10'da. Prova: `PaymentOutcomeMigrationRehearsalTests`, dolu veritabanında 12 farklı geçmiş, aşağı ve yukarı ikişer kez, ardından tarama, dondurma kaldırma ve yönetici iptalleri.

## Kabul Kriterleri Kontrolü (yapım)

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Kolonlar, CHECK'ler, tekillik | ✓ | `BlockchainTransactionConfiguration`, geçiş; `The_Database_Refuses_…` |
| 2 | Eski satırlara sonuç; belirsiz iade tahmin edilmez; ikinci iade yok, ödeme kaybolmaz | ✓ | `PaymentOutcomeMigrationRehearsalTests` (2) |
| 3 | Dondurmada kesinleşen ödeme, kaldırılınca işlenir | ✓ | `HeldPaymentReprocessingTests`, `During_A_Hold_…` |
| 4 | Süre dolması ve yönetici iptali aynı adımdan geçer | ✓ | `An_Undecided_Payment_Is_Decided_Before_…`, `An_Undecided_Payment_Is_Refunded_When_…`, `A_Transaction_Whose_Payment_Cannot_Be_Decided_…` |
| 5 | Hâl tablosu; eşik altında P2P davranışı sürer | ✓ | `The_Second_Of_Two_…`, `A_Partial_Payment_…`, `A_Payment_Below_…`, `A_Blocked_Payment_Is_Never_Weighed_Again_…`, `The_Excess_Of_One_Transfer_…` |
| 6 | `DETECTED` satır varken geç bildirim | ✓ | `HeldPaymentReprocessingTests`, `A_Late_Report_Is_Decided_Once_…` |
| 7 | İptalde satır satır iade; olağan P2P tutarı aynı | ✓ | `An_Ordinary_Cancel_…`, `A_Cancel_After_A_Hold_…`; eski iade testleri değişmeden geçer |
| 8 | Yarışlarda iki iade ya da iki alarm yok | ✓ | `PaymentOutcomeRaceTests` (13), M01–M03 |
| 9 | Ücret kilitten önce | ✓ | `The_Refund_Fee_Is_Asked_While_…`, `A_Refund_That_Turns_Out_Necessary_…`, M13 |
| 10 | Kabul edilmiş satır yoksa: P2P bugünkü hesap + alarm; pazar yeri iade yok + alarm | ✓ | `P2P_Refund_Without_…`, `Marketplace_Refund_Without_…`. Kanal T181'de geldiği için pazar yeri kuralı parametreyle sınandı |
| 11 | O1, O3, backlog | ✓ | Aşağıda; 03, 05, 06, 07, DEPLOY_RUNBOOK, `rules.yml`, backlog |

## Doğrulama tur 1 (PASS) ve kapanış

Tur 1 (2026-12-28, `f5136dc6`): **PASS**, 11/11 kriter; S1 × 1, S4 × 4. Çift iade, kaybolan ödeme ya da çift alarm bulunmadı. Beş bulgu da birleştirmeden önce kapatıldı; dar tur 2 hepsini kapalı buldu.

| Bulgu | Yapılan |
|---|---|
| 1 (S1) Tamamlanmış işleme gelen ödeme `EXCESS_REFUND` açıyordu | Koşul bitmiş işlem kümesinin tamamına bakar (`TransactionStatusSets.Terminal`): `LATE_PAYMENT_REFUND`. Tutar (50,5) ve hedef aynı. Altı bitmiş durum × iki ağ sınandı (`REFUNDED` dahil) |
| 2 (S4) Karar verilemeyen ödemeyi kimse görmüyordu, iptal "iade edildi" diyordu | Aşağıda "Alarm" ve "İptal cevabı" |
| 3 (S4) Geçiş büyük tabloda yavaştı | Tablo değişkenleri yerine indeksli geçici tablolar; ölçüm aşağıda |
| 4 (S4) Üç korumanın belirli testi yoktu | Yinelenen webhook (iki uç), yönetici iptalinin ve dondurma kaldırmanın (iki dal) 409'u için testler |
| 5 (S4) Belge eksikleri | 05 §12.2 test listesi; `RefundSourceUnknown` ve `REFUND_WITHOUT_ACCEPTED_PAYMENT` 05 §12.7/§12.12 ve DEPLOY_RUNBOOK §K.10'da |

**T172t dışlama kuralı.** Beklenen sonuç değişmedi: `PayoutRefundExclusivity` yalnız `SELLER_PAYOUT` ve `BUYER_REFUND`'a bakar, `EXCESS_REFUND` de `LATE_PAYMENT_REFUND` de kapsam dışıdır. Testte satıcı ödemesi onaylanmış tamamlanmış işlemde yalnız yeni gelen para gönderildi, satıcı ödemesi satırı değişmedi. T177 birleştirildikten sonra yaptırımlı hedef denetimi bütün iade türlerine, dolayısıyla iki türe de aynı uygulanır.

**Alarm.** Ölçüt: aynı satırda **10 başarısız tur** (30 sn'lik taramayla yaklaşık 5 dk). Tur, satır karar verilemeden bırakıldığında ya da adım hata verdiğinde sayılır; dondurma ve iptal edilen istek sayılmaz, adımın kendi içindeki kilitlenme denemeleri tek turdur. Sayaç satırın `RetryCount`'udur (gelen satırda kullanılmıyordu, yeni kolon yok). 10'a ulaşan tur alarmı aynı commit'te yazar ve sayaç orada durur: yeniden başlatma ya da aynı anda iki tur ikinci alarm üretmez. Yol: `IRefundBlockedAlertService`, neden `PaymentUndecided` → yönetici gelen kutusu ve para alarmı. Satır yine her turda denenir.

**İptal cevabı.** `paymentRefunded` (iptal ve dondurmadan iptal), adım çalıştıktan sonra okunur: kabul edilmiş ödemenin iadesi istendiyse ya da bu iptalle bir ödemenin iadesi açıldıysa `true`. Karar verilemeyen, sonuçsuzken eşik altı kalan ya da kaynağı bilinmeyen eski iade yüzünden durdurulan ödemede `false`. (Kabul edilmiş ödemenin iadesi eşik altında kalırsa cevap `true`'dur: aşağıda bulgu A.) Yeni alan yok; ön yüz bu alanı kullanmıyor (kodda arandı). İptalin denetim kaydı adımdan önce yazıldığı için orada `PaymentRefunded` yalnız kabul edilmiş ödemeyi anlatır, `HadUndecidedPayment` sonuçsuz ödeme olduğunu söyler.

**Geçiş: eski ve yeni ifade aynı veride.** Gerçek şemada (LocalDB) rastgele geçmiş üretildi: yeni geçiş uygulandı, sonuçlar okundu, silindi, eski ifade aynı satırlarda koşuldu, satırlar ve inceleme kayıtları karşılaştırıldı. Karşılaştırma testi geçiciydi, repoda değil.

| Veri | Satır | Geçişin tamamı (yeni) | Yalnız doldurma (eski) | Farklı satır | İnceleme kaydı |
|---|---|---|---|---|---|
| Rastgele, tohum 1 / 2 / 3 (1.500 işlem) | 5.996 / 6.048 / 5.881 | 2,7 / 0,9 / 0,6 sn | 4,5 / 4,6 / 5,0 sn | 0 / 0 / 0 | aynı |
| Rastgele, tohum 4 (20.000 işlem) | 79.829 | 5,2 sn | 39,7 sn | 0 | aynı (14.235) |
| Düzgün: iki tam ödeme + bir iade (20.000 işlem) | **60.008** | **2,7 sn** | 20,6 sn | 0 | aynı |

Doğrulayıcının 60.000 satırda ölçtüğü 547 sn burada yinelenmedi (eski ifade 20,6 sn); veri biçimi ve makinenin yükü farklı olabilir. Yeni ifade iki veri biçiminde de saniyeler sürüyor. Geçici tabloların metin kolonları `COLLATE DATABASE_DEFAULT` taşır: tempdb'nin harf kuralı veritabanınınkinden farklıysa sonuç değişmesin.

**Bozmalar (kapanış).** Her biri `PaymentOutcomeFinishedAndFailedTests` (33 test) ile koşuldu, sonra geri alındı.

| # | Bozma | Sonuç | Kırmızı olan test |
|---|---|---|---|
| 20a | yinelenen kesinleşme karar vermiyor | KIRMIZI (1) | `A_Replayed_Confirmation_Decides_A_Payment_Left_Without_A_Result` |
| 20b | yinelenen geç bildirim karar vermiyor | KIRMIZI (1) | `A_Replayed_Late_Report_Decides_A_Payment_Left_Without_A_Result` |
| 21 | yönetici iptalinde 409 yakalanmıyor | KIRMIZI (1) | `A_Cancel_That_Loses_To_A_Payment_Answers_Conflict_And_Writes_Nothing` |
| 22 | dondurma kaldırmada 409 yakalanmıyor | KIRMIZI (2) | `A_Release_That_Loses_To_Another_One_Answers_Conflict_And_Writes_Nothing` |
| K1 | tamamlanmış işlem geç ödeme sayılmıyor | KIRMIZI (2) | `A_Payment_For_A_Finished_Transaction_Goes_Back_As_A_Late_Payment` |
| K2 | karar verilemeyen satır sayılmıyor | KIRMIZI (2) | `A_Payment_That_Stays_Undecidable_Raises_One_Alarm_And_Is_Still_Tried`, `Two_Runs_At_Once_On_The_Last_Try_Raise_One_Alarm` |
| K3 | hata veren tur sayılmıyor | KIRMIZI (1) | `A_Payment_That_Stays_Undecidable_Raises_One_Alarm_And_Is_Still_Tried` |
| K4 | alarm her turda yineleniyor | KIRMIZI (3) | `A_Payment_That_Stays_Undecidable_Raises_One_Alarm_And_Is_Still_Tried`, `Two_Runs_At_Once_On_The_Last_Try_Raise_One_Alarm` |
| K5 | ilk hatada alarm | KIRMIZI (2) | `A_Passing_Failure_Raises_No_Alarm` |
| K6 | cevap açılmamış iadeyi söylüyor | KIRMIZI (8) | `A_Cancel_Does_Not_Report_A_Refund_Stopped_By_An_Older_One_Of_Unknown_Source`, `A_Cancel_Does_Not_Report_A_Refund_That_Was_Not_Opened`, `A_Cancel_Does_Not_Report_A_Refund_When_The_Payment_Is_Below_The_Minimum` |
| K7 | kaynağı bilinmeyen iade cevapta yok sayılıyor | KIRMIZI (2) | `A_Cancel_Does_Not_Report_A_Refund_Stopped_By_An_Older_One_Of_Unknown_Source` |
| K8 | önceki iade yeni sayılıyor | KIRMIZI (4) | `A_Cancel_Does_Not_Report_A_Refund_Stopped_By_An_Older_One_Of_Unknown_Source`, `A_Cancel_Does_Not_Report_The_Refund_Of_An_Earlier_Rejected_Payment` |

**Testler (kapanış, `origin/main` birleştirmesinden sonra):** `origin/main` `642f0dfc` (T177 dahil) üstünde. Bütün birim testleri 3.501/3.501. Entegrasyon ve sözleşme (LocalDB) 2.639/2.639: Transactions 951, API 1.318, Notifications 100, Fraud 82, Platform 77, Disputes 62, Admin 22, Shared 21, Payments 6. `dotnet format --verify-no-changes --severity error` temiz, derleme 0 hata. Ön yüz değişmedi. Bozmalar ve geçiş ölçümü birleştirmeden önce yapıldı, sonra yinelenmedi.

## Doğrulama tur 2 (dar, PASS) ve kapanış

Dar tur 2 (2026-12-28/29, `9cebdcb4`): **PASS**. Tur 1'in beş bulgusu kapalı; çift iade, kayıp ödeme ya da çift alarm üretilemedi. Beş yeni bulgu (S1 × 1 düşük etkili, S4 × 4) birleştirmeden önce ele alındı; para hareketi değişmedi.

| Bulgu | Yapılan |
|---|---|
| A (S1) Kabul edilmiş ödemenin iadesi eşik altında kalınca cevap ve denetim kaydı `true` diyor | Kod aynı, anlam netleşti: `true` iadenin **istendiğini** söyler; ağ ücreti düşünce eşik altında kalırsa iade açılmaz, yönetici alarm alır. 05 §12.7, 07 §9.20 ve §9.22, koddaki açıklama |
| B (S4) Hata veren ödeme aynı işlemin sonraki ödemelerini bekletiyor, alarm yalnız eskisini söylüyor | Davranış aynı; 05 §12.7 ve DEPLOY_RUNBOOK §M.5: yönetici işlemin bütün ödemelerine bakar |
| C (S4) Zaman aşımı (`TaskCanceledException`) başarısız tur sayılmıyordu | Yalnız çağıranın kendi iptali dışarıda kalır (`cancellationToken.IsCancellationRequested`). İki test |
| D (S4) Üç bozma yakalanmıyordu (m05, m14, m19) | İki yeni test ve genişletilen bir test; tablo aşağıda |
| E (S4) İnceleme listesi, panel kapalıyken yetersiz | DEPLOY_RUNBOOK §K.10: işlemin durumunu, ağını, depozit adresini, tutarı ve zincir işlem numarasını veren salt okur sorgu. Elle geri verilmiş ödeme için araç yok; backend açılmadan sahibe sorulur |

**Sorgunun denenmesi (E).** Runbook'taki metin dosyadan okunup, geçişi uygulanmış prova veritabanında (LocalDB, `PaymentOutcomeMigrationRehearsalTests` verisi) koşuldu: 5 satır döndü ve geçişin inceleme kaydına yazdığı satırlarla birebir aynıydı (üç işlenmemiş ödeme, kaynağı bilinmeyen iki iade). Tek uyarlama `Skinora.` veritabanı ön ekiydi. Deneme kodu geçiciydi, repoda değil.

**Bozmalar.** Kırmızıların hepsi beklenen karşılaştırmadan geldi, zaman aşımından değil; her biri geri alındı.

| # | Bozma | Sonuç | Kırmızı olan test |
|---|---|---|---|
| C1 | zaman aşımı sayılmıyor (eski süzgeç) | KIRMIZI (1) | `A_Fee_Estimate_That_Times_Out_Counts_As_A_Failed_Run` |
| C2 | çağıranın iptali de sayılıyor | KIRMIZI (1) | `A_Run_Cancelled_By_Its_Caller_Is_Not_Counted_As_Failed` |
| m05 | sayaç alarmdan ayrı commit ediliyor | KIRMIZI (1) | `An_Alarm_That_Cannot_Be_Written_Takes_Its_Count_Back` |
| m14 | hedef denetimi yok (alıcı ve adres) | KIRMIZI (4) | `A_Cancel_Does_Not_Report_A_Refund_Of_An_Accepted_Payment_Without_A_Target` |
| m14a / m14b | yalnız alıcı / yalnız adres denetimi yok | KIRMIZI (2 / 2) | aynı test |
| m19 | ücret gereği işaretlenmiyor | KIRMIZI (1) | `A_Refund_That_Turns_Out_Necessary_Under_The_Lock_Goes_Back_For_The_Fee` |

**Testler (`origin/main` `15a6946d`, T187 dahil, birleştirildikten sonra; LocalDB).** Birim (CI süzgeci, bütün çözüm) 3.501/3.501. T176, ödeme / iade dışlaması, yaptırım ve para alarmı sınıfları 269/269; `Skinora.Transactions.Tests` 2.265/2.265 (birim 1.314, entegrasyon 951; dondurma testleri içinde). `dotnet format --verify-no-changes --severity error` temiz, derleme 0 hata. İlk koşuda dört test düştü ve yeniden koşuda geçti: üç entegrasyon testi LocalDB bağlantı / komut zaman aşımıyla kurulumda (LocalDB'yi aynı anda başka koşular da kullanıyordu; sınıfları ayrıca koşuldu, 65/65 ve 72/72), biri yük altında 75 sn süren `T172t_An_Answer_Lost_After_The_Request_Arrived_Proves_Nothing(TimedOut)` birim testi (dosyası `origin/main` ile aynı; ilk koşudaki hata metni kaydedilmedi, birim takımı iki kez daha koşuldu, ikisi de 1.314/1.314). API entegrasyonunun tamamı yerelde koşulmadı, CI'dadır.

## Test Sonuçları (yapım, tur 1 öncesi)

| Tür | Sonuç |
|---|---|
| Birim (CI "3. Unit test" süzgeci + sözleşme testleri, bütün çözüm) | ✓ 3606/3606 |
| Entegrasyon, LocalDB: Transactions 869, Disputes 62, Fraud 82, Notifications 100, Admin 22, Payments 6, Shared 16, API 1182 | ✓ 2339/2339 |
| `dotnet format --verify-no-changes --severity error` | ✓ |
| Yeni testler (`HeldPaymentReprocessing`, `PaymentOutcome*`) | ✓ 56; yukarıdaki API sayısının içinde |

Koşulmayan: Auth, Platform, Steam, Realtime ve Users'ın entegrasyon testleri (dokunulmadı) ve Docker isteyenler; CI'da koşar. Ön yüz ve servisler değişmedi.

## Bozma tablosu

Her bozma tek tek uygulandı, ilgili testler LocalDB'de koşuldu, dosya geri alındı ve her seferinde `git status` ile ağacın temiz olduğu denetlendi.

| # | Bozma | Sonuç | Kırmızı olan test |
|---|---|---|---|
| M01 | Adımda işlem satırı kilidi yok | KIRMIZI (3) | `A_Webhook_And_A_Timeout_At_Once_Never_Lose_The_Payment`, `Two_Steps_At_Once_Open_One_Refund_Per_Payment`, `Two_Steps_At_Once_Raise_One_Alarm` |
| M02 | Kilit altında dondurma yeniden okunmuyor (iki denetim birden) | KIRMIZI (1) | `A_Hold_Committed_Between_The_Webhooks_Read_And_Its_Lock_Stop…` |
| M03 | Kilit altında sonucun boş olduğu yeniden okunmuyor | KIRMIZI (4) | `A_Timeout_Between_The_Webhooks_Read_And_Its_Lock_Leaves_One…`, `A_Webhook_And_A_Hold_Release_At_Once_Decide_The_Payment_Once`, `Two_Steps_At_Once_Open_One_Refund_Per_Payment`, `Two_Steps_At_Once_Raise_One_Alarm` |
| M04 | İade tekilliği indeksi tekil değil | KIRMIZI (1) | `The_Database_Refuses_A_Second_Refund_Of_The_Same_Payment` |
| M05 | Dondurma kalkınca adım çağrılmıyor | KIRMIZI (3) | `A_Second_Payment_During_A_Hold_Of_A_Paid_Transaction_Waits_F…`, `During_A_Hold_No_Payment_Is_Decided_And_The_Release_Decides…`, `Payment_Confirmed_During_A_Hold_Advances_The_Transaction_Whe…` |
| M06 | Dondurmadan iptalde adım çağrılmıyor | KIRMIZI (2) | `A_Cancel_After_A_Hold_Refunds_Accepted_And_Undecided_Payment…`, `Payment_Confirmed_During_A_Hold_Is_Refunded_When_The_Admin_C…` |
| M07 | Yönetici iptalinde adım çağrılmıyor | KIRMIZI (1) | `An_Undecided_Payment_Is_Refunded_When_A_Transaction_Waiting…` |
| M08 | Süre dolunca önce karar verilmiyor | KIRMIZI (1) | `An_Undecided_Payment_Is_Decided_Before_The_Payment_Window_Cl…` |
| M09 | Süre dolması sonuçsuz ödemeye rağmen iptal ediyor | KIRMIZI (1) | `A_Transaction_Whose_Payment_Cannot_Be_Decided_Is_Not_Cancell…` |
| M10 | Tarama sorgusu sonuçsuz ödemeli işlemi ayırmıyor | KIRMIZI (1) | `A_Transaction_Whose_Payment_Cannot_Be_Decided_Is_Not_Cancell…` |
| M11 | Periyodik taramada adım yok | KIRMIZI (2) | `An_Undecided_Payment_Is_Decided_Before_The_Payment_Window_Cl…`, `The_Scan_Finishes_What_A_Crash_After_The_Cancel_Left_Behind` |
| M12 | Geç bildirim `DETECTED` satırı kesinleştirmiyor | KIRMIZI (3) | `A_Late_Report_Is_Decided_Once_Whether_Or_Not_The_Row_Was_See…`, `Late_Payment_Report_For_A_Detected_Row_Confirms_And_Refunds…` |
| M13 | Ağ ücreti kilit altında soruluyor | KIRMIZI (2) | `A_Refund_That_Turns_Out_Necessary_Under_The_Lock_Goes_Back_F…`, `The_Refund_Fee_Is_Asked_While_The_Transaction_Row_Is_Not_Loc…` |
| M14 | Kaynağı bilinmeyen iade adımı durdurmuyor | KIRMIZI (1) | `A_Transaction_With_A_Refund_Of_Unknown_Source_Opens_No_Refun…` |
| M15 | Kaynağı bilinmeyen iade iptal iadesini durdurmuyor | KIRMIZI (1) | `A_Transaction_With_A_Refund_Of_Unknown_Source_Opens_No_Refun…` |
| M16 | Pazar yerinde kabul edilmiş satır olmadan iade açılıyor | KIRMIZI (1) | `Marketplace_Refund_Without_An_Accepted_Payment_Is_Not_Opened…` |
| M17 | Kabul edilmiş satırı olmayan iadede alarm yok | KIRMIZI (2) | `Marketplace_Refund_Without_An_Accepted_Payment_Is_Not_Opened…`, `P2P_Refund_Without_An_Accepted_Payment_Keeps_Todays_Amount_A…` |
| M18 | Alarm her iadede veriliyor | KIRMIZI (2) | `A_Refund_With_An_Accepted_Payment_Raises_No_Alarm_In_Either…` |
| M19 | Geçiş belirsiz iadeyi bir ödemeye bağlıyor | KIRMIZI (1) | `Up_Settles_Old_Payments_Reports_What_It_Cannot_Know_And_Noth…` |
| M20 | Geçiş hiç işlenmemiş ödemeyi kapatıyor | KIRMIZI (2) | `A_Payment_Lost_In_A_Hold_Is_Refunded_When_The_Transaction_Is…`, `Up_Settles_Old_Payments_Reports_What_It_Cannot_Know_And_Noth…` |
| M21 | Geçiş eski ödemelere sonuç yazmıyor | KIRMIZI (1) | `Up_Settles_Old_Payments_Reports_What_It_Cannot_Know_And_Noth…` |
| M22 | Önceden iade edilmiş fazlalık yeniden iade ediliyor | KIRMIZI (1) | `Up_Settles_Old_Payments_Reports_What_It_Cannot_Know_And_Noth…` |
| M23 | Eşik altı satıra sonuç yazılmıyor | KIRMIZI (1) | `A_Payment_Below_The_Refund_Minimum_Is_Blocked_Once_And_Does…` |
| M24 | Satırlar yeniden eskiye işleniyor | KIRMIZI (1) | `During_A_Hold_No_Payment_Is_Decided_And_The_Release_Decides…` |
| M25 | Adım konakta kayıtlı değil | KIRMIZI (3) | `Host_Gives_The_Payment_Step_To_Every_Caller` |
| M26 | Eski sürümün kabul ettiği ödeme tanınmıyor | KIRMIZI (2) | `A_Payment_The_Old_Version_Accepted_After_The_Migration_Is_No…` |
| M27 | Depozit adresi kilit altında okunuyor | KIRMIZI (2) | `The_Step_Reads_The_Deposit_Address_Only_Before_The_Lock` |
| M28 | Kilitlenmede yeniden denenmiyor | KIRMIZI (1) | `A_Step_That_Loses_A_Deadlock_Tries_Again_And_Raises_One_Alarm` |

M02 ilk koşuda beklenen testten kırmızı olmamıştı: durum makinesi tam ödemeyi dondurmada zaten reddediyor. Teste eksik ödeme hâli eklendi. Aynı koşu yukarıdaki kilitlenmeyi ortaya çıkardı.

## Değişen mevcut testler (O1)

P2P'nin mevcut davranış testlerinden hiçbiri değişmedi; 02 §24.1 istisnası kullanılmadı. Dokunulan iki dosya listedir:

| Dosya | Değişiklik | Neden |
|---|---|---|
| `Skinora.Shared.Tests/Unit/EnumTests.cs` | Enum sayısı 32 → 33, `PaymentOutcome` değerleri | Yeni enum; test her yeni enumda bunu ister (05 §12.2'nin izin verdiği liste) |
| `Skinora.Notifications.Tests/Unit/AdminAlertNotificationConsumerTests.cs` | "Para alarmı" listesine yeni tüketici (1 satır) | Test her yeni yönetici tüketicisinin sınıflandırılmasını ister |

## Etkilenen Modüller / Dosyalar

- **Transactions:** `Webhooks/PaymentOutcomeProcessor.cs` (yeni), `UndecidedPayments.cs` (yeni), `AmountValidationService.cs`, `BlockchainWebhookHandler.cs`; `Transfers/RefundSources.cs` (yeni), `PaymentRefundToBuyerConsumer.cs`; `Admin/AdminTransactionService.cs`; `Timeouts/TimeoutExecutor.cs`, `DeadlineScannerJob.cs`; varlık ve yapılandırma
- **Notifications:** `RefundWithoutAcceptedPaymentAdminNotificationConsumer.cs` (yeni)
- **Shared:** `PaymentOutcome` (yeni), `RefundBlockedReason.RefundSourceUnknown`, geçiş
- **API:** `TransactionsModule.cs` (kayıt)
- **Altyapı:** `rules.yml` (yalnız alarm açıklaması)

T177 ve T185'in dosyalarına dokunulmadı.

## Kararlar ve emin olunmayanlar (⚠ PARA, yönetici/sahip görmeli)

1. **Bitmiş işlemlerdeki işlenmemiş eski ödemeler açılıştan sonra kendiliğinden iade edilir** (kriter 4'ün doğal sonucu). Biri daha önce elle geri verildiyse sistem bunu bilmez; bu yüzden açılmadan önce inceleme listesine bakılır (§K.10).
2. **Kaynağı bilinmeyen eski iade, iptalin olağan iadesini de durdurur** (kriter 2'nin düz okunuşu). Bedeli: alıcı yöneticiyi bekler. Ters seçim iki kez iade riski taşır.
3. **Kesinleşme ve karar iki ayrı commit.** Ücret tahmini hiçbir kilit altında alınmasın diye. Arada süreç ölürse tarama (30 sn) tamamlar.
4. **Rapor için yeni denetim türü açılmadı;** `REFUND_BLOCKED` ve ayırt edici neden kullanıldı.
5. **`RefundSourcePaymentId` yanlış token iadesinde de yazılır** (gelen token satırına). Plan yalnız ödemeyi anıyordu; aynı tekillik orada da korur.
6. **Pazar yeri iade kuralı** `HandleAsync(…, requiresAcceptedPayment: true)` ile hazır ve sınanmış, ama kanalı T181 bağlar.
7. **Dondurma kaldırma yanıtındaki `status`** artık ödeme işlendikten sonraki durumdur (07 §9.22). Panel ekranı yanıttan sonra işlemi yeniden okur; ön yüz değişmedi.
8. **Eski `COMPLETED` işlemdeki `LATE_PAYMENT_REFUND` satırı geçişte ödemeye bağlanmaz**, inceleme listesine düşer: geçiş "geç"i `CancelledAt`'tan anlar, tamamlanmış işlemde o boştur. Güvenli yöndür (kendiliğinden iade açılmaz) ve kapanışta sonuçlar aynı kalsın diye değiştirilmedi. Böyle satır beklenmez: tamamlanan işlemin adresi izlenmiyor.
9. **`paymentRefunded: true`, kabul edilmiş ödemede iadenin istendiğini söyler;** iade satırını birkaç saniye sonra olay tüketicisi açar. Tüketici eşik altı bulursa (en küçük işlem tutarında beklenmez) iade açılmaz ve yönetici uyarılır.
10. **`Type` kolonu `nvarchar(40)` oldu** (yeni indeksin parçası). Onu okuyan 8 CHECK ve 4 indeks düşürülüp aynen geri konur; 60.008 satırda geçişin tamamı 2,7 sn (LocalDB).

## Gerçek Uç
- Gerçek uç: yok. Dış servise giden isteğin biçimi değişmedi; ücret tahmini aynı uçtan, yalnız daha erken sorulur.

## Altyapı Değişiklikleri
- Geçiş: var — `20261228071024_T176_PaymentOutcome`; grubun tek geçişi. `Down` ikisini de kaldırır, denetim kayıtları kalır.
- Kurulum: eski backend durdurulmuşken (DEPLOY_RUNBOOK §K.10).
- Ortam değişkeni, Docker, yeni bağımlılık: yok.

## Commit & PR
- Dal: `task/T176-odeme-satiri-sonucu`
- Commit: `58171bdb` (yeniden üretim) · `a6c6c6bc` (kod + testler) · `e9b97817` (geçiş provası) · `5d53c54c` (kilitlenme ve eski sürüm koruması) · `06c67c97` (belgeler ve rapor) · `origin/main` birleştirmesi (#431; yalnız belge çakışması)
- Dar tur 2 kapanışı: `d5496179` (`origin/main` birleştirmesi, #434) · `daa8e756` (bulgu C ve D) · belgeler ve bu rapor
- PR: #433
- CI: yönetici izler

## Known Limitations / Follow-up
1. Zamana bakan hâller (`BlockTime`, `AWAITING_DECISION`, günlük tartma) T181 ve T199'dadır.
2. Eşik altı ödeme P2P'de depozitte kalır, yeniden tartılmaz (05 §12.7).
3. Karar verilemeyen satır (ör. depozit adresi kaydı eksik) her turda yeniden denenir; 10 başarısız turda bir kez para alarmı verilir (kapanış).

## Notlar
- Working tree: temiz (`C:\projects\Escrow-T176`, `origin/main` `3c71cc79`'dan).
- Main CI (Adım 0): `52193015538` (#430 CI) success, `52193015584` (#430 Docker) success, `52189704447` (#429 Docker) success.
- Dış varsayım: yok (ücretli plan, kota ya da yeni uç gerekmiyor).
- Commit kancası bir yorum cümlesini 12 kelimelik cüzdan anahtarı sandı (yanlış alarm); kanca atlanmadı, yorum yeniden yazıldı.
- Bozma koşusu iki kez dışarıdan ya da elle durduruldu; yarım kalan bozma geri alındı ve tablo son kodla baştan koşuldu.
