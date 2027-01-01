# T178 — Dondurulmuşken onaylanan ödeme işlemi tamamlar; iptal sonrası izleme kendiliğinden yeniden kurulur (⚠ PARA)

**Faz:** F10 | **Durum:** ✓ Tamamlandı (doğrulama tur 1 PASS) | **Tarih:** 2026-12-29

---

## Doğrulama — tur 1: ✓ PASS (2026-12-29)

Bağımsız doğrulama `21fe98f2` üstünde yapıldı. 10 kabul kriteri ✓; S1, S2, S3 bulgu yok; 32 bozmanın 22'si doğrudan, 2'si üçüncü koruma da kaldırılınca kırmızı, 8'i yeşil; CI `52414606913` yeşil. Dokuz küçük not (S4):

| # | Not | Yapılan |
|---|---|---|
| S4-1 | ⚠ PARA, test boşluğu: "ödeme bu işleme ait mi" koşulu silinince testler yeşil kalıyordu | İki işlemli iki test: `Lifting_The_Holds_Completes_Only_…`, `The_Scan_Completes_Only_…` (K1, K2) |
| S4-2 | Cevaptaki yeni durumu koruyan `completed \|\|` silinince testler yeşil kalıyordu | Sahnedeki ilk alıcı ödemesi artık karara bağlanmış (`ACCEPTED`); K3 kırmızı |
| S4-3 | 30 günün sonu kesintiye denk gelirse o arada gelen ödeme görülmez, satır mutabakattan da çıkar | Backlog `PostCancelWindowEndsDuringOutage` 🟡; aşağıdaki madde 5 düzeltildi |
| S4-4 | Gerçek tamamlanmada canlı mesaj gitmez | Backlog `HeldPayoutNoticeSaysCompleted` satırına eklendi |
| S4-5 | Tamamlanmadan hemen sonra süreç ölürse sayaçlar geri kalır | Bilinen sınır (Known Limitations) |
| S4-6 | 08 §11.6'da "ayda ~5 yeniden başlatmayı karşılar" cümlesi yeni maliyetle çelişiyordu | Düzeltildi; kaç yeniden başlatmanın sığdığı tablosu yazıldı (alarm sınırında ayda 2, kota doluyken 0; hesap) |
| S4-7 | Ethereum yeniden başlatmasında aktif adreslerin geçmişi de ~1,9 yerine ~7,2 saat sürer | Backlog `EthereumRestartRereadsHistory` satırına eklendi |
| S4-8 | `EventIndexGuessNotPersisted` artık iptal adreslerini de her TRON yeniden başlatmasında kapsar | Satıra yazıldı; öncelik yeniden bakıldı, 🟡 kaldı (gerekçe satırda) |
| S4-9 | Zararsız altı bozma yakalanmıyor (M06, M07, M27–M30) | Değişmedi: sonucu bozmuyorlar |

**Kapanış (üretim kodu değişmedi).** `origin/main` `7da8ae1b` (T181) birleştirildi; çakışma yalnız yedi belgede. 05 v3.76, 07 v4.53 oldu.

- **Satış kanalı:** 05 §12.2'ye göre ödemenin tamamlanması iki kanalda aynıdır, bu yüzden adım kanala bakmaz. `The_Release_Completes_Both_Channels_And_Counts_P2P_Only` ve `The_Scan_Completes_Both_Channels_And_Counts_P2P_Only`: `MARKETPLACE` işlem de tamamlanır, P2P sayacı artmaz.
- **İlgisiz test kusuru:** `ReconciliationServiceTests` adres numarasını saatten türetiyordu, iki satır aynı numarayı alabiliyordu (#436'nın CI'ı bir kez bu yüzden düştü). Sabit taban + sayaç oldu. Aynı kalıp öteki testlerde arandı: bir yer daha vardı (`PostCancelMonitorStarterTests`), o da sayaca döndü. Beklentiler değişmedi.

| # | Kapanış bozması | Sonuç |
|---|---|---|
| K1 | "Bu işleme ait" koşulu yok | KIRMIZI (1): `Lifting_The_Holds_Completes_Only_…`. Tarama testi yeşil: tarama adayını zaten kendi ödemesine göre seçiyor |
| K2 | K1 + tarama adayı ödemeye göre seçmiyor | KIRMIZI (1): `The_Scan_Completes_Only_…` |
| K3 | `completed \|\|` yok | KIRMIZI (2): `The_Release_Answers_…`, `Lifting_The_Holds_…` |
| K4 | Yalnız P2P işlem tamamlanıyor | KIRMIZI (2): iki kanal testinin `MARKETPLACE` satırları |

**Testler (birleştirme sonrası, yerel):** birim (CI süzgeci) 3.547/3.547; entegrasyon, LocalDB: API 62/62 (`HeldPayout*`, `PostCancel*`, kanal, mutabakat), Transactions 44/44 (`PostCancel*`, kanal). Derleme 0 hata, `dotnet format` temiz. Gerisi CI'da koşar.

## Sorun

1. **Dondurma** (backlog `HeldPayoutConfirmationNeverCompletes`). Satıcının ödemesi, işlem dondurulmuşken zincirde kesinleşirse olayı işleyen adım dondurmayı görüp geçiyordu. Olay bir daha gelmediği için dondurma kalksa da işlem `ITEM_DELIVERED`'da kalıyordu: para gitmiş, işlem bitmemiş.
2. **İzleme** (backlog `PostCancelRearmOnlyOnBackendStart`). Zincir servisleri izledikleri adresleri bellekte tutar. Aktif adresler dakikada bir yeniden kuruluyordu, iptal edilmiş işlemlerin adresleri yalnız backend açılırken. Servis tek başına yeniden başlarsa 30 günlük penceredeki geç ödemeler görülmüyordu.

## Yeniden üretim

Commit `a50feeec`: yalnız test, üretim kodu `origin/main` `bdeba19c` ile aynı. LocalDB.

| Test | Ağ | Değiştirilmemiş kodda |
|---|---|---|
| `Payout_Confirmed_During_A_Hold_Completes_The_Transaction_When_The_Hold_Is_Lifted` | TRON, Ethereum | KIRMIZI (2/2): `ITEM_DELIVERED`'da kaldı |
| `A_Service_That_Restarted_Alone_Watches_The_Cancelled_Deposit_Again_Within_A_Minute` | TRON, Ethereum | KIRMIZI (2/2): adres yeniden kaydedilmedi |

Düzeltmeden sonra ikisi de yeşil. Bu testlerin beklentileri değişmedi, yardımcıları değişti: dondurmayı kaldıran servise yeni adım kurucu parametresi olarak verildi, "bir dakika geçti" yardımcısı yeni işi de koşuyor, sahte izleme servisi çağrıları sayıyor.

## Yapılan İşler

- **Tamamlanma adımı** (`PaidTransactionCompleter`): satıcı ödemesi `CONFIRMED` olan, dondurulmamış, `ITEM_DELIVERED` işlemi tamamlar. İki çağıranı var: dondurmanın kalkması ve dakikalık tarama (`paid-transaction-completion`). Tarama, kurulum anında takılmış satırları ve yarıda kalan tamamlanmaları da alır.
- **Tek yazım yeri** (`TransactionCompletion`): `COMPLETED` geçişini ve geçmiş kaydını olay tüketicisi de yeni adım da buradan, tek commit ile yazar.
- **İptal sonrası yeniden kurma** (`EnsurePostCancelMonitorJob`, `ensure-post-cancel-monitor`): aktif adreslerle aynı sürede, dakikada bir, 30 günlük penceredeki her iptal adresini servise yeniden kaydeder. Penceresi biten adres yeniden kurulmaz; servis bitişi bildirmediyse 10 dakika sonra burada kapatılır. Cevap vermeyen ağ koşu başına bir kez denenir, öteki ağı bekletmez.
- **Açılış adımı** (`PostCancelMonitorRecoveryHook`) da penceresi bitmiş adresi artık atlar.
- **TRON servisi:** zaten izlenen adresin kaydı dakikada bir geleceği için o günlük satırı `debug` düzeyine indi. Servislerin davranışı değişmedi.

## Dondurma kaldırmada sıra, T176 ile birlikte

Sıra: (1) dondurmanın kalkması, (2) T176'nın ödeme adımı, (3) tamamlanma. **Üçü ayrı commit'tir, tek veritabanı işlemi değildir.**

- **Neden tek işlem değil:** birinin hatası ötekileri geri alırdı. Ayrıca T176 adımı ağ ücretini kilit dışında sormak zorundadır; ortak işlem bunu bozardı.
- **Neden önce ödeme:** T176 adımı kararını işlemin o anki durumuna göre verir; işlem henüz `ITEM_DELIVERED` iken bakması, dondurma olmasaydı vereceği karardır.
- **Biri düşerse:** iki adımın hatası da günlüğe yazılır, dışarı fırlatılmaz; ikisinin de kendi periyodik taraması vardır (`DeadlineScannerJob`, `paid-transaction-completion`). İki yön de sınandı: `A_Failing_Payment_Step_Does_Not_Lose_The_Completion`, `A_Failing_Completion_Loses_Neither_The_Release_Nor_The_Payment`.
- **Puan** ayrı commit'tir: satır kilitliyken tarafların öteki işlemlerini okumak kilitlenme doğururdu. Puan işlemlerden hesaplanır; düşerse taraflardan birinin sonraki hesabı kapatır.

**T172t dışlama kuralı gevşemedi.** Adım hiçbir gönderim satırı açmaz, hiçbir şey göndermez (`Completing_Queues_And_Sends_Nothing`). `COMPLETED` bitmiş durumdur, alıcı iadesi oradan açılamaz.

## Yarışlar (O2, gerçek SQL Server)

Kesinleşme, olayı oluşmadan önce commit edilir. Tüketici dondurmayı gördüyse kesinleşme, dondurma kalkmadan önce yazılmıştır; kaldıran, kendi commit'inden sonraki okumada onu görür. Kesinleşme daha sonraysa tüketici dondurulmamış işlem görür. İkisi birden yazarsa `RowVersion` ikinciyi durdurur; o da yeniden okuyup `COMPLETED` bulur.

| Yarış | Test |
|---|---|
| Tüketici dondurmayı gördü, dönmeden dondurma kalktı | `The_Consumer_Saw_The_Hold_And_The_Release_Ran_Before_It_Returned` |
| Tüketici yazmak üzereyken kaldıran tamamladı | `The_Release_Completes_While_The_Consumer_Is_About_To_Save` |
| Kaldıran yazmak üzereyken tüketici tamamladı | `The_Consumer_Completes_While_The_Release_Is_About_To_Save` |
| Araya yeni dondurma girdi | `A_New_Hold_That_Comes_First_Stops_The_Completion` |
| Gerçekten aynı anda, yinelenen turlar | `Confirmation_And_Release_At_The_Same_Time_Always_End_Completed_Once` |

## Sağlayıcı isteği (kriter 8)

| Durum | Ek istek | Nasıl bulundu |
|---|---|---|
| Adres zaten kayıtlı (olağan hâl) | Sağlayıcıya **0**; servise adres başına dakikada 2 yerel HTTP çağrısı | Ölçüldü, iki serviste test |
| Ethereum servisi yeniden başladı | En eski adresten bugüne her 10 blok için 2 `eth_getLogs`; adres sayısından bağımsız (1.000 adrese kadar) | Sahte zincirde sayıldı: 1 adres / 2.000 blok = 400, 200 adres / 2.000 blok = 400, 1 adres / 4.000 blok = 800 |
| TRON servisi yeniden başladı | Adres başına 2 liste isteği ve geçmiş transfer başına 1 olay sorgusu; sonra olağan sıklık | Sahte uçta sayıldı |

**Ethereum kotası (hesap, gerçek uçta ölçülmedi).** En eski iptal 30 günlükse bir yeniden başlatma yaklaşık 43.200 istek, `eth_getLogs` başına 60 birimle yaklaşık **2,6 M birim** eder: aylık 30 M'nin yaklaşık %9'u. Yalnız aktif adres varken (yaklaşık 8 gün) 0,7 M. T178'den önce iptal bölümü yalnız backend de yeniden başlatılınca okunuyordu; geçici yordam zaten bunu istiyordu. Bir yeniden başlatma T180'in kota tahmini alarmını (`ethereum-quota-projection`, son 24 saat × 30) bir güne kadar çaldırabilir. Yazıldığı yer: 08 §11.6, DEPLOY_RUNBOOK §J.3; açık satır `EthereumRestartRereadsHistory`.

## Kabul Kriterleri Kontrolü (yapım)

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Dondurmada onaylanan ödeme, kaldırılınca `COMPLETED` | ✓ | `Payout_Confirmed_During_A_Hold_…` (iki ağ), `The_Release_Answers_With_The_New_Status_…` |
| 2 | Tamamlanma bir kez | ✓ | `Lifting_Again_Redelivering_The_Event_And_Scanning_Repeat_Nothing`, `An_Event_Delivered_After_The_Release_…` |
| 3 | Takılmış satırlar elle SQL'siz tamamlanır | ✓ | `Transactions_Already_Stuck_At_Installation_Are_Completed_By_The_Scan` (iki ağ) |
| 4 | O2: onay ile kaldırma aynı anda | ✓ | Yukarıdaki yarış tablosu; B1, B3b, B4 |
| 5 | Servis tek başına yeniden başlayınca adresler aktiflerin süresinde geri gelir | ✓ | `A_Service_That_Restarted_Alone_…` (iki ağ), `Post_Cancel_Rearm_Runs_At_The_Period_Of_The_Active_Rearm`, iki servisin `PostCancelRearm.test.ts`'i |
| 6 | Yeniden kayıt zararsız | ✓ | İki serviste `registering a watched … again moves no cursor, reports nothing twice …`; B19, B20 |
| 7 | Süresi geçmiş adres kurulmaz | ✓ | `An_Address_Whose_Thirty_Days_Are_Over_…` (iki ağ), `The_Startup_Replay_Skips_A_Window_That_Is_Over` |
| 8 | Ek istek sayıyla | ✓ | Yukarıdaki tablo |
| 9 | §J.3 geçici yordamı kalktı | ✓ | DEPLOY_RUNBOOK §J.3 |
| 10 | O1, O3, backlog | ✓ | Değişen mevcut test yok; 05, 07, 08, DEPLOY_RUNBOOK; iki satır kapandı |

## Test Sonuçları

`origin/main` `6280bdda` (T180 dahil) birleştirildikten sonra.

| Tür | Sonuç |
|---|---|
| Birim (CI "3. Unit test" süzgeci, bütün çözüm) | ✓ 3.543/3.543 |
| Entegrasyon ve sözleşme, LocalDB | ✓ 2.604/2.604: API 1.353, Transactions 964, Notifications 100, Fraud 82, Disputes 62, Admin 22, Shared 21. Zaman aşımı yok |
| Ethereum servisi (vitest, `tsc`, lint) | ✓ 1.024/1.024 |
| TRON servisi (vitest) | ✓ 880/880 |
| Derleme; `dotnet format --verify-no-changes --severity error` | ✓ 0 hata; temiz |

Yeni testler: API 25, Transactions 15, servisler 9. Koşulmayan: Docker isteyen testler ile Auth, Platform, Steam, Users ve Payments'ın entegrasyon testleri (dokunulmadı); CI'da koşar. Ön yüz değişmedi.

## Bozma tablosu

Her bozma tek tek uygulandı, ilgili testler koşuldu, dosya geri alındı ve ağacın temiz olduğu denetlendi.

| # | Bozma | Sonuç | Kırmızı olan testlerden |
|---|---|---|---|
| B1 | Dondurma kalkınca adım çağrılmıyor | KIRMIZI (9) | `Payout_Confirmed_During_A_Hold_…`, `The_Consumer_Saw_The_Hold_…`, `Confirmation_And_Release_At_The_Same_Time_…` |
| B2 | Ödemenin `CONFIRMED` olması aranmıyor | KIRMIZI (4) | `A_Payout_That_Is_Not_Confirmed_Completes_Nothing` |
| B3b | `RowVersion` çakışmasını kaybeden yine de yazıyor | KIRMIZI (4) | `A_New_Hold_That_Comes_First_…`, `Confirmation_And_Release_At_The_Same_Time_…` |
| B4 | Kaybedenin kaydı ortak bağlamda kalıyor | KIRMIZI (1) | `The_Release_Completes_While_The_Consumer_Is_About_To_Save` |
| B5 | Tarama hiçbir şey yapmıyor | KIRMIZI (4) | `Transactions_Already_Stuck_…` |
| B6 | Tarama olaya süre tanımıyor | KIRMIZI (2) | `Transactions_Already_Stuck_…` |
| B7 | Tamamlanma hatası dışarı fırlatılıyor | KIRMIZI (2) | `A_Failing_Completion_…`, `One_Transaction_That_Fails_…` |
| B8 | Adımın kendi dondurma denetimi yok | **YEŞİL** | Aşağıya bakın |
| B9 | Konak adımı kaydetmiyor | KIRMIZI (1) | `Host_Gives_The_Completion_Step_To_The_Hold_Release` |
| B10 | Tarama zamanlanmıyor | KIRMIZI (1) | `Paid_Transaction_Completion_Runs_Every_Minute` |
| B11 | Yeniden kurma zamanlanmıyor | KIRMIZI (1) | `Post_Cancel_Rearm_Runs_At_The_Period_Of_The_Active_Rearm` |
| B12 | Yeniden kurma hiçbir şey yapmıyor | KIRMIZI (11) | `A_Service_That_Restarted_Alone_…` |
| B13 | 30 günün bittiğine bakılmıyor | KIRMIZI (3) | `An_Address_Whose_Thirty_Days_Are_Over_…` |
| B14 | Pencere sonu yerine evre sonu kullanılıyor | KIRMIZI (1) | `A_Service_Down_Past_The_End_Of_A_State_…` |
| B15 | Servis onaylamadan kapatılıyor | KIRMIZI (1) | `A_Close_The_Service_Did_Not_Acknowledge_…` |
| B16 | Cevap vermeyen ağ her adreste deneniyor | KIRMIZI (1) | `A_Network_That_Does_Not_Answer_…` |
| B17 | Aktif izleme durdurulmuyor | KIRMIZI (3) | `An_Address_Whose_Active_Monitor_Is_Still_Running_…` |
| B18 | Açılış adımı pencere sonuna bakmıyor | KIRMIZI (1) | `The_Startup_Replay_Skips_…` |
| B19 | TRON: yinelenen kayıt adresi sıfırlıyor | KIRMIZI (2) | `PostCancelRearm.test.ts` |
| B20 | Ethereum: yinelenen kayıt adresi sıfırlıyor | KIRMIZI (1) | `PostCancelRearm.test.ts` |

- **B8 yakalanmadı.** Denetim kaldırılınca dondurulmuş işlem yine tamamlanmıyor: durum makinesi ve veritabanı kısıtı da reddediyor. Denetim yalnız boşuna denemeyi ve hata kaydını önler; tek başına koruma değildir.
- **B3 geçersiz sayıldı.** `RowVersion`'ı modelden çıkarmak geçiş uyuşmazlığı yüzünden bütün testleri düşürdü, bu yarışı kanıtlamaz. Yerine B3b yazıldı.

## Değişen mevcut testler (O1)

Beklentisi değişen test yok; 02 §24.1 istisnası kullanılmadı. Kapanışta iki eski test dosyasının yalnız veri kurulumu değişti (adres numarası saatten değil sayaçtan): `ReconciliationServiceTests`, `PostCancelMonitorStarterTests`.

## Etkilenen Modüller / Dosyalar

- **Transactions, yeni:** `Transfers/PaidTransactionCompleter.cs`, `Transfers/TransactionCompletion.cs`, `PostCancel/EnsurePostCancelMonitorJob.cs`, `PostCancel/PostCancelWindow.cs`
- **Transactions, değişen:** `Admin/AdminTransactionService.cs` (yalnız `ResumeAsync` ve kurucu), `Transfers/PayoutCompletedConsumer.cs`, `Transfers/OutgoingTransferJobsRegistrar.cs`, `PostCancel/PostCancelMonitorRecoveryHook.cs`, `PostCancel/PostCancelMonitorStartDispatcher.cs` (açıklama ve günlük metni), `PaymentMonitoring/EnsurePaymentMonitorJob.cs` (açıklama), `EnsurePaymentMonitorJobRegistrar.cs`
- **API:** `TransactionsModule.cs` (kayıt)
- **TRON servisi:** `PostCancelMonitor.ts` (günlük düzeyi)

T181'in dosyalarına (`TransactionCancellationService`, `TimeoutExecutor`, `DeadlineScannerJob`, `BlockchainWebhookHandler`) dokunulmadı.

## Kararlar ve emin olunmayanlar (⚠ PARA, yönetici/sahip görmeli)

1. **Plandan sapma: olay yeniden yayınlanmaz.** Plan "yeniden yayınlanan olay" diyordu. Olayın bildirim ve canlı güncelleme tüketicileri dondurmaya bakmaz, tek olayı dondurma sırasında zaten işler. Yeniden yayın aynı bildirimleri ikinci kez gönderir ve kriter 2'yi bozardı. İşlem bu yüzden doğrudan tamamlanır.
2. **Kota:** Ethereum servisinin her yeniden başlatılması artık iptal geçmişini de okur (yukarıda). Kapasite tablosundaki pay yaklaşık 0,5 M birimdir; yeniden başlatma onun içinde değildir. İmleci kalıcı yapmak bunu düşürür; bu görevin dışında bırakıldı.
3. **Dondurma sürerken "tamamlandı" bildirimi gidiyor.** Önceden de öyleydi; değiştirilmedi (`HeldPayoutNoticeSaysCompleted`). Dondurma kalkınca ayrıca canlı güncelleme gönderilmez.
4. **Dondurma kaldırma cevabındaki `status`** artık `COMPLETED` olabilir (07 §9.22). Tamamlanma o an yazılamazsa cevap yine 200 ve `ITEM_DELIVERED`'dır; tarama en geç birkaç dakikada tamamlar.
5. **Servis tam pencere biterken kapalıysa** o kesintide gelen ödeme bildirilmez. Bu kısım önceden de öyleydi; yeni olan, satırın 10 dakika sonra `STOPPED` olup günlük mutabakattan da çıkmasıdır. Eskiden satır `POST_CANCEL_30D`'de kaldığı için mutabakat farkı gösterebiliyordu (`PostCancelWindowEndsDuringOutage`).
6. **TRON servisinin evre bildirimi** gönderilemezse yinelenmez (`TronMonitorStateReportNotResent`). TRON'da yeniden okuma, bilinen `EventIndexGuessNotPersisted` açığından iptal adreslerinde de geçer (08 §3.4).

## Gerçek Uç
- Gerçek uç: yok. Dış servise giden isteğin biçimi değişmedi.

## Altyapı Değişiklikleri
- Geçiş, ayar, ortam değişkeni, yeni bağımlılık: yok.
- Kurulumda yenilenecek imajlar: backend ve TRON servisi.
- Kurulumdan sonraki ilk dakikalarda takılmış işlem varsa kendiliğinden `COMPLETED` olur (DEPLOY_RUNBOOK §K.10).

## Commit & PR
- Dal: `task/T178-dondurma-tamamlama`
- Commit: `a50feeec` (yeniden üretim, kırmızı) · `f8639298` (kod ve testler) · `f145d5dd` (belgeler) · `c83f7e9e` (`origin/main` birleştirmesi, #435; yalnız belge çakışması) · `84f397ec` (`origin/main` birleştirmesi, #436; yalnız belge çakışması) · kapanış
- PR: #437
- CI: yönetici izler

## Known Limitations / Follow-up
- Backlog'a yazılan dört satır: `EthereumRestartRereadsHistory`, `PostCancelWindowEndsDuringOutage`, `HeldPayoutNoticeSaysCompleted`, `TronMonitorStateReportNotResent`.
- **Bilinen sınır (S4-5):** tamamlanma yazıldıktan hemen sonra süreç ölürse satıcı ve alıcının sayaçları ve puanı, o kişinin sonraki hesabına kadar eski kalır. Olay tüketicisinde de böyleydi; para ve işlem durumu etkilenmez.

## Notlar
- Working tree: temiz (`C:\projects\Escrow-T178`, `origin/main` `bdeba19c`'den).
- Main CI: `52407827439` (#435 CI) success, `52407827450` (#435 Docker) success, `52402164894` (#433 CI) success, `52402164980` (#433 Docker) success, `52402233944` (E2E) success.
- Dış varsayım: `eth_getLogs` = 60 birim ve aylık 30 M, 08 §11.6'daki değerlerdir; yeniden sorgulanmadı.
- Commit kancası iki yorum cümlesini 12 kelimelik cüzdan anahtarı sandı (yanlış alarm); kanca atlanmadı, yorumlar yeniden yazıldı.
- Durdurulan yarım bir koşu sırasında (02:39) LocalDB'de beş test veritabanı oluştu; sahibi kesin kanıtlanamadığı için silinmedi. Bozma koşusundan kalan 22 veritabanı silindi.
- `GATE_CHECK_F8` belgesindeki eski yordam atfı tarihçe olarak bırakıldı.
