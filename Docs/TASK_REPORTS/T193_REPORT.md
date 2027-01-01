# T193 — Sipariş verme (⚠ PARA)

**Faz:** F10 (G8) | **Durum:** ✓ Tamamlandı — doğrulama tur 1 PASS | **Tarih:** 2027-01-01

---

## Yapılan İşler

- **Satın alma özeti (MK5)** ve **sipariş (MK19)**. İkisi de önce pazar yerinin açık olduğuna ve hesabın askıda olmadığına bakar; kapalıyken Steam'e gidilmez, satır yazılmaz.
- **Denetimler iki kez, aynı metotla** (`OrderPlacer.CheckAsync`): önce kilitsiz, en sonda Steam; sonra iki tarafın hesap kilidi altında, Steam'in ilk cevabıyla. Reddedilen istek ne kilit ne Steam okuması harcar.
- **Tutar tek yerde** (`OrderQuote`): sayfa, karşılaştırma, sipariş satırı ve sıradaki teklif aynı hesaptan çıkar; yuvarlama P2P'nin `FinancialCalculator`'ıdır.
- **Sipariş, satıcı olayı ve ilanın ayrılması tek veritabanı işlemindedir.** İlan son anda değiştiyse hiçbiri kalmaz.
- **Alıcının sınırları** (`BuyerStandingReader`): açık sipariş, satıcı başına bekleyen, 24 saatte kapanan ve ödenmeyen; olağan ve yeni hesap ayrı. Saatlik deneme sayacı Redis'te, veritabanı işleminin dışındadır: işlem geri alınsa da deneme sayılı kalır.
- **Tekrar gelen istek** var olan siparişi döner. Süren istek Redis işaretiyle, kesin güvence `(BuyerId, ClientRequestId)` indeksiyle.
- **Sıradaki teklif** (`NextOfferFinder`): MK5 ve MK19 aynı kodu kullanır.
- `TwoChannelTestBase.BuyAsync` deneme yazıcısı silindi; iki kanal yarışları gerçek "Satın al" kodunu koşar.

## Etkilenen Modüller / Dosyalar

| Dosya | Ne |
|---|---|
| `Skinora.Marketplace/Application/Orders/*` (yeni, 10 dosya) | Sipariş, özet, alıcının durumu ve sınırları, Steam denetiminin tek seferliği, sıradaki teklif, cevaplar |
| `…/Infrastructure/Orders/RedisBuyMemory.cs`, `…/Infrastructure/PatientRedis.cs` (yeni) | Deneme sayacı ve süren istek işareti; 250 ms sabırlı Redis çağrısı (okuma belleğiyle ortak) |
| `…/SteamReads/RedisMarketplaceReadMemory.cs` | Yalnız ortak çağrıya geçti; davranış aynı |
| `…/Listings/MarketplaceTerms.cs`, `MarketplaceTermsProvider.cs` | Alıcı sınırları, iade adresinin bekleme süresi, kesinleşme payı |
| `…/Listings/MarketplaceBrowseService.cs` | Yalnız erişim düzeyi: satır biçimleri sipariş koduna açıldı |
| `Skinora.API/Controllers/MarketOrdersController.cs` | İki uç ve kodların HTTP karşılığı |

P2P kodu değişmedi (`git diff` yalnız `Skinora.Marketplace` ve bu denetleyici).

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | 03 §13.5 adım 5'in her denetimi için geçen ve reddeden test | ✓ | `Each_Condition_Refuses_The_Order_And_Lets_It_Through_When_Mended` (her koşul bozulur, sonra izin verilen son değere getirilir), `Each_Condition_Is_Asked_Again_Under_The_Lock` |
| 2 | Alanlar sabitlenir, sonradan değişmez | ✓ | `Every_Field_Is_Fixed_And_Stays_When_Everything_Behind_It_Changes` (alan alan), `On_Tron_The_Fee_And_The_Tron_Addresses_Are_Fixed`, `On_Ethereum_The_Tron_Addresses_Are_Not_Used` |
| 3 | Farklı fiyat, komisyon ya da ağ ücretinde sipariş yok, yeni toplam döner | ✓ | `When_Something_Changed_The_New_Total_Comes_Back`, `What_The_Page_Shows_Is_What_Is_Compared_And_Written` |
| 4 | Satıcının envanteri okunamazsa açılır, alıcınınki okunamazsa açılmaz | ✓ | `An_Inventory_That_Was_Not_Read_Does_Not_Stop_The_Order`, `Steam_Failing_For_The_Seller_Only_Does_Not_Stop_The_Order`, `Steam_Failing_For_The_Buyer_Opens_No_Order` |
| 5 | Dört sınır ve saatlik deneme, olağan ve yeni hesap; `MARKET_BUSY` sayılmaz | ✓ | `BuyerLimitTests` (yedi test), `RedisBuyMemoryTests`, `Ten_Failed_Attempts_Close_The_Door_For_An_Hour_And_Busy_Ones_Do_Not_Count` |
| 6 | Yüksek hacim T192'nin incelemesini açar | ✓ | `Over_The_Volume_The_Seller_Goes_To_Review_And_The_Buyer_Only_Hears_It_Is_Gone`, `Two_Purchases_Over_The_Volume_Open_One_Review` |
| 7 | `QueueClosedAt` ve sipariş tavanı okunur | ✓ | `A_Network_That_Cannot_Be_Used_Is_Refused_And_The_Rest_Is_Named`; hesaplayan iş T204 |
| 8 | Aynı `clientRequestId` ikinci sipariş açmaz | ✓ | `OrderRepeatTests`, `Many_Copies_Of_One_Request_Place_One_Order_And_All_Get_It`, `Without_Redis_An_Order_Is_Placed_Once_All_The_Same` |
| 9 | O2 yarışları, tek sipariş | ✓ | Aşağıdaki tablo |
| 10 | Askıda MK5 ve MK19 403 | ✓ | `Only_A_Signed_In_Unsuspended_User_Of_An_Open_Marketplace_Is_Served`, `Behind_A_Closed_Door_Nothing_Happens` |
| 11 | Sıradaki teklifin kuralları | ✓ (tur 1'de "~": Steam hesabı çok yeni alıcıya da teklif dönüyordu; kapanışta düzeltildi) | `The_Next_Offer_Is_The_Cheapest_This_Buyer_Can_Really_Order`, `Whoever_Can_Order_Nothing_Is_Offered_Nothing`, `The_Offer_That_Was_Refused_Is_Not_The_Next_One_While_It_Is_Still_On_Sale`, `Without_A_Chosen_Network_The_Total_Is_On_The_Cheapest_One` |
| 12 | O1, O3, O5, O7; gizlilik testi | ✓ | O1: P2P testi ve kodu değişmedi. O3: 03, 05, 06, 07, plan. O5: kapalıyken Steam ve satır yok. O7: `Buying_Answers_Have_Exactly_The_Documented_Fields`; log ve cevapta alıcının verisi aranır, ölçüm etiketi eklenmedi |

**Yarışlar** (gerçek SQL Server, gerçek "Satın al" kodu):

| Yarış | Test | Sonuç |
|---|---|---|
| Beş alıcı aynı anda, aynı ilan | `Of_Many_Buyers_One_Gets_The_Item_And_The_Others_Get_The_Next_Offer` | Tek sipariş; ötekiler `LISTING_TAKEN` + sıradaki teklif |
| Yirmi alıcı aynı ilana; ilan, alıcının okuması ile kararı arasında ayrılır | `Of_Twenty_Buyers_Nineteen_Hear_That_It_Is_Taken`, `Whoever_Comes_A_Moment_Too_Late_Hears_Who_Took_It` | Herkes doğru nedeni duyar: başkası aldıysa `LISTING_TAKEN`, kendi siparişiyse `ORDER_PENDING_WITH_SELLER` |
| Çift tıklama (iki ayrı istek kimliği) | `A_Double_Click_Always_Hears_Of_Its_Own_Order` | Tek sipariş; ikincisi hep kendi siparişini duyar |
| Aynı istek birçok kez; aynı alıcı, iki ayrı istek | `Many_Copies_Of_One_Request_Place_One_Order_And_All_Get_It`, `Two_Requests_Of_One_Buyer_For_One_Listing_Place_One_Order` | Tek sipariş |
| Aynı alıcı, iki satın alma, sınırın son yeri | `Two_Purchases_Do_Not_Pass_A_Limit_Together` | Biri açılır, öteki sınırı görür |
| Satın alma ile P2P işlemi, iki sıra | `Private_Sale_Against_Buy_The_Order_First`, `…_The_Sale_First`, `Everyone_At_Once_The_Item_Ends_On_One_Channel` | Eşya tek kanalda |
| Satıcının fiyat değişikliği ile satın alma, iki sıra ve serbest (T191'in testi) | `A_Price_Change_And_A_Purchase_Never_Both_Succeed`, `Many_Price_Changes_And_Purchases_Leave_One_Winner` | Ya eski fiyattan sipariş ya yeni fiyat; ikisi birden ya da hiçbiri olmaz |
| Steam okunurken ya da sipariş yazılırken: fiyat değişikliği, satıcının ve yöneticinin kaldırması, geç gelen fiyatın denetimi | `What_Changed_While_Steam_Was_Read_Stops_The_Order`, `What_Comes_While_The_Order_Is_Written_Finds_The_Listing_Reserved` | Önce yazan geçerli |
| Süre işi ile satın alma (o iş hesap kilidi almaz) | `A_Listing_That_Ends_Between_The_Check_And_The_Reservation_Is_Not_Ordered` | Sipariş yok |
| Hesap silme ve kapatma ile satın alma, iki taraf | `Closing_An_Account_Against_Buy_The_Order_First`, `Deleting_An_Account_Against_Buy_The_Deletion_First` | Silinen hesapta sipariş kalmaz |
| Envanter yenileme ile satın alma | `A_Purchase_Waits_For_A_Running_Refresh`, `A_Refresh_That_Meets_A_Running_Purchase_Leaves_The_Listing_Reserved` | Tek sonuç |
| Kilitlenme (1205), kilit zaman aşımı | `A_Purchase_That_Is_The_Victim_Is_Run_Again_And_Then_Says_Busy`, `When_The_Lock_Does_Not_Come_The_Answer_Is_Busy` | Yeniden dener, sonra `MARKET_BUSY`; deneme sayılmaz |
| Kilitlenmenin kurbanı istekteki herhangi bir komut (tek tek hepsi, kilitten önce ve sonra) | `Whichever_Command_Is_The_Victim_The_Order_Is_Placed_And_Steam_Asked_Once`, `Whichever_Command_Is_The_Victim_The_Page_Is_Shown`, `A_Victim_Inside_The_Steam_Read_Is_Busy_And_Costs_No_Second_Read` | Sipariş açılır, sayfa gelir, Steam'e bir kez sorulur |
| Kilitlenmenin kurbanı satıcının isteğindeki herhangi bir komut (15 istek, tek tek) | `Whichever_Command_Is_The_Victim_The_Seller_Gets_The_Answer`, `When_No_Retry_Helps_The_Seller_Hears_Busy` | Cevap gelir ya da `MARKET_BUSY`; 500 yok, Steam'e bir kez sorulur, yarım yazma yok |

T191 (#469) kola girince iki fiyat yarışı `ListingManagementRaceTests`'ten `PurchaseRaceTests`'e taşındı. İki yanda da gerçek kod koşar.

**Bu yarışın bulduğu kusur (düzeltildi):** satıcı fiyatı yazarken gelen alıcı "toplam değişti" yerine "yoğun" cevabı alıyordu. Ölçüm: 40 olayın 40'ında kilitlenmenin kurbanı alıcının kilitten **önceki** düz okumasıydı; yeniden deneme yalnız yazma işlemini kapsıyordu. Artık MK5'in ve MK19'un bütün okumaları yeniden denenir.

## Doğrulama ve kapanış (2027-01-01)

**Tur 1: PASS.** Para tarafında hata yok. Birleşmeden önce kapatılması istenen bulgular ve küçük notlar burada kapatıldı:

| Bulgu | Ne yapıldı |
|---|---|
| B1: satıcının isteği kilitlenmede 500 alabiliyordu | Satıcının girişi ve kilitten önceki bütün düz okumaları `DeadlockRetry` ile yeniden denenir; tükenirse `MARKET_BUSY` (5 sn). Liste aşağıda |
| B2: iki yarış testi yük altında kararsızdı | Alıcının bitmesi beklenir (süre değil); kısa sınır yalnız kilidi bekleyen komuta uygulanır; "ikisi de Steam'de" buluşması da süreye dayanmaz. Kanıt: `PurchaseRaceTests` ve `TwoChannelRaceTests` (tek tek kurban denemeleri hariç 54 test) aynı anda bir derleme sürerken 22 kez koşuldu, hiç düşmedi; tur sonundaki 1 dakikalık yük 14–32 (6 çekirdek). Bir tur, koşu düzeni değişsin diye yarıda kesildi, sayıya girmez |
| B3: Steam hesabı çok yeni alıcıya sıradaki teklif dönüyordu | Engel listesi tek yerde: `BuyerStanding.Blockers`. MK5 ve sıradaki teklif ona bakar |
| B4: yarışı kaybeden yanlış neden duyabiliyordu | Ret kodu seçilirken ilanın durumu ve alıcının bekleyen siparişi yeniden okunur |
| B6: testi olmayan üç kural | En ucuz ağ için test yazıldı; dondurulmuş süre ve `AWAITING_FINALITY` T196'ya plan notu |
| B5, B8, B9, B10 | 07 §13.7, 05 §12.11 ve kod yorumu düzeltildi |
| B7: takaslanamaz görünen eşyaya sipariş açılır | Backlog `UntradableItemCanBeOrdered` ⚪; karar T195'te |
| B11: çift bildirim | #470 kola girdi. Sipariş olayı o testin ilk satırıdır (`Marketplace_Event_Failing_Halfway_Leaves_No_Row_And_One_After_The_Retry`): birleşmiş kodda tek kayıt |

**B1'de yeniden denenen okumalar** (`Application/Selling`; hepsi girişten sonra, kilitten önce; aynı açık hepsinde vardı):

| Uç | Okuma |
|---|---|
| Hepsi | Giriş: ayar, satıcının koşulu, hesap satırını açma (`SellerEntry.EnterAsync`) |
| Yayınlama (MK8) | Steam'den önce açık ilanlar ve adresler; Steam'den sonra ayarlar, açık ilanlar ve satıştaki eşyalar; ürün kataloğu |
| Yeniden açma (MK12) | Steam'den önce istenen ve açık ilanlar, adresler; Steam'den sonra ayarlar ve satıştaki eşyalar; ürün kataloğu |
| Fiyat değiştirme (MK9) | Önizlemenin tamamı (hesaplanan fiyatlar da oradan gelir) |
| Uzatma (MK10) | "Hepsini uzat"ın ilan listesi |
| Satışı yeniden açma (MK18) | Steam'den sonraki ayar okuması |
| Panel özeti ve ilan listesi (MK13, MK14) | Okumanın tamamı |
| Satılabilir envanter (MK6) | Steam'den sonraki bütün okumalar |
| Fiyat ipuçları (MK7) | Kendi ilanları, ürünler, başkalarının en ucuzu, katalog |
| P2P işlemi açma | Pazar yerinin T184'te eklediği ilk bakış: hesap satırı var mı (`ItemReservationGuard.PrepareAsync`) |

Kaldırma, fiyatı yazma ve "Satıştayım" anahtarında yalnız giriş açıktı; kilit altındaki yazmalar zaten yeniden deneniyordu. Yan etki: bu okumalarda kilit bekleme süresi dolarsa da cevap artık 500 değil `MARKET_BUSY`'dir.

**Talimatın dışında kalan tek değişiklik (P2P işlemi açma):** bu okuma satıcının uçlarından değildir, ama kapanış koşusunda `Everyone_At_Once_The_Item_Ends_On_One_Channel` bir kez bu yüzden düştü ve B2'nin "hiç düşmez" ölçütü onsuz tutmazdı. Değişen kod pazar yerinindir; P2P'nin kendi kodu ve testleri değişmedi, P2P'nin kendi ön okumaları kilitlenmede bugünkü hatayı verir.

**Yeniden gözden geçirilen öteki beklemeler:** `GiveWayToAsync` (1,5 sn) yalnız bozulmuş kodu yakalama şansını etkiler, doğru kodu kırmızı yapamaz; `TwoChannelRaceTests`'teki 300 ms'lik bekleme olmasa da kilitlenme oluşur. İkisine dokunulmadı.

**Kapanışın bozmaları:** 39 yer, 16 partide bozuldu; her parti kırmızı, eşdeğer yok.

| Bozma | Kırmızı test |
|---|---|
| Girişteki yeniden deneme kaldırılır | `Whichever_Command_Is_The_Victim_The_Seller_Gets_The_Answer`: 15 isteğin 15'i |
| Girişten sonraki 17 okumanın yeniden denemesi kaldırılır (dört parti) | Aynı test, tam o okumaları yapan istekler: 10, 4, 4 ve 3 istek |
| P2P açılışındaki ilk bakış yeniden denenmez | `A_Private_Sale_Whose_First_Look_At_The_Account_Is_The_Victim_Is_Opened` |
| Tükenince `MARKET_BUSY`'ye çevirme kaldırılır (11 metot) | `When_No_Retry_Helps_The_Seller_Hears_Busy`: 15 isteğin 15'i |
| Kilit bekleme süresinin dolması "yoğun" sayılmaz | `An_Account_Row_Held_Too_Long_Is_Busy` |
| Sıradaki teklif engel listesine bakmaz; yalnız eski üç koşula bakar; çok yeni hesap engel sayılmaz | `Whoever_Can_Order_Nothing_Is_Offered_Nothing`, `What_Stops_The_Buyer_Is_Told_With_The_Page` |
| İlanın durumu yeniden okunmaz; kendi siparişine bakılmaz; herhangi birinin siparişi kendininki sayılır | `Whoever_Comes_A_Moment_Too_Late_Hears_Who_Took_It`, `A_Double_Click_Always_Hears_Of_Its_Own_Order`, `Two_Requests_Of_One_Buyer_For_One_Listing_Place_One_Order`, `Of_Twenty_Buyers_Nineteen_Hear_That_It_Is_Taken` |
| En ucuz ağ yerine ilk ya da son ağ | `Without_A_Chosen_Network_The_Total_Is_On_The_Cheapest_One` (iki yönde birer durum) |

## Hangi sonuç deneme sayılır

| Sayılır (10'uncusu bir saat kapatır) | Sayılmaz |
|---|---|
| `BUYER_TRADE_URL_MISSING`, `BUYER_REFUND_ADDRESS_MISSING`, `MOBILE_AUTHENTICATOR_REQUIRED`, `ACCOUNT_FLAGGED`, `STEAM_ACCOUNT_LIMITED`, `STEAM_ACCOUNT_TOO_NEW`, `WALLET_CHANGE_COOLDOWN_ACTIVE`, `SANCTIONS_MATCH`, `INVALID_WALLET_ADDRESS`, `NETWORK_MIN_AMOUNT_NOT_MET` | İlan ve toplam (`ORDER_TOTAL_CHANGED`, `LISTING_TAKEN`, `LISTING_NOT_AVAILABLE`, `LISTING_NOT_FOUND`, `OWN_LISTING`, `NETWORK_NOT_SELLABLE`), sınırlar (`BUYER_MARKET_BANNED`, `OPEN_ORDER_LIMIT_REACHED`, `ORDER_PENDING_WITH_SELLER`, `BUY_ATTEMPT_LIMIT_REACHED`), `STEAM_UNAVAILABLE`, `MARKET_BUSY`, `RATE_LIMIT_EXCEEDED`, `MARKETPLACE_CLOSED`, `ACCOUNT_SUSPENDED`, `ORDER_REQUEST_IN_PROGRESS`, `REQUEST_ID_REUSED`, `VALIDATION_ERROR` |

Kanıt: `Only_The_Buyers_Own_Shortcomings_Count_As_Attempts` ve kriter 1'in testi (her koşulda sayıldı mı da ölçülür).

## Yük

Ölçüm: `BuyingCostTests` (gerçek okuma katmanı, gerçek SQL Server ve Redis protokolü; yalnız Steam servisi sahte).

| Uç | Steam okuması | Sorgu | Kilit |
|---|---|---|---|
| MK5 | 0 | 13 | Yok |
| MK19, yeni alıcı | 1 envanter + 3 takas örneği (tek yer ayırma) + 1 takas bekletme sorgusu | 61; 28'i kilit altında | Isınmış hâlde 127–178 ms (üç ölçüm); ilk istekte, sorgular derlenirken 391–682 ms |
| MK19, son 24 saatte denetlenmiş alıcı | 1 envanter + 1 takas bekletme sorgusu | Aynı | Aynı |
| MK19, Steam'den önce reddedilen | 0 | Daha az | Yok |

Kilit altında ağ çağrısı yoktur. Kilit yalnız o satıcıyı ve o alıcıyı bekletir. Süre bu geliştirme makinesindendir, canlı sunucuda ölçülmedi.

## Test Sonuçları

Gerçek SQL Server; her koşu 15 dakikanın altında. Sayılar taban #469'un üzerine taşındıktan sonraki koşulardandır.

| Tür | Sonuç |
|---|---|
| Sipariş, sabitleme, tekrar, özet; yarışlar, sınırlar, yük | ✓ 121/121 |
| İki kanal yarışları; T191'in yarışları, "Satıştayım" ve ilan yönetimi | ✓ 68/68 |
| T191'in fiyat değişikliği, gizlenen ilan, ilan ömrü, satışa kapanma testleri | ✓ 66/66 |
| Steam okuması, yayın yarışları, satış sayfası | ✓ 113/113 |
| Yayın, geçişler, yayın koşulu | ✓ 173/173 |
| Yönetici kararları, yarışları, yüksek hacim, yönetici listeleri | ✓ 118/118 |
| P2P ayırma, hesap kapatma, gezme, fiyat denetimi | ✓ 96/96 |
| Şema | ✓ 92/92 |
| API: MK5 ve MK19'un erişimi, gizlilik, satış, satıcı paneli ve gezme uçları | ✓ 64/64 |
| API: yönetici uçları, bildirim hattı, fiyat işi, iki kanal, hesap yaşam döngüsü, Redis'siz açılış | ✓ 55/55 |
| Birim testler (CI süzgeci, Debug, bütün projeler) | ✓ 4248/4248. Taban taşınmadan önceki koşuda `T158i_Ethereum_Balances_Run_Under_The_Chain_Read_Budget_And_Monitor_Calls_Keep_The_Short_One` bir kez düşmüştü: bu görevin dokunmadığı kod, gerçek saniyelere dayanır, yinelenince yeşil. Neden ölçülmedi (tahmin: makine yükü) |
| Çözüm derlemesi, `dotnet format --verify-no-changes --severity error` | ✓ 0 hata, temiz |

**Kapanışta, kol (#470) alındıktan sonra:**

| Tür | Sonuç |
|---|---|
| Sipariş, sabitleme, tekrar, özet, sınırlar, yük | ✓ 99/99 |
| Satın alma yarışları ve kilitlenme kurbanı denemeleri (alıcı ve satıcı) | ✓ 61/61 |
| İki kanal, yayın ve ilan yönetimi yarışları, "Satıştayım", satıcı paneli | ✓ 108/108 (ilk koşuda `Everyone_At_Once_The_Item_Ends_On_One_Channel` düştü, nedeni yukarıda, düzeltildi) |
| Fiyat değişikliği, uzatma, yayınlama, satış sayfası, gizlenen ilan, ilan ömrü, yüksek hacim | ✓ 192/192 |
| API: pazar yeri, gizlilik, bildirim hattı, `OutboxHalfWrittenRowsTests`, iki kanal, Redis'siz açılış | ✓ 142/142 |
| Birim testler (CI süzgeci, bütün projeler) | ✓ 4248/4248 |
| Çözüm derlemesi, `dotnet format --verify-no-changes --severity error` | ✓ 0 hata, temiz |

P2P açılışındaki son düzeltmeden sonra yeniden koşulanlar: çözüm derlemesi, biçim denetimi, iki kanal satırı (108), iki kanal API testleri ve 22 yineleme. Öteki satırlar ondan önceki koşulardandır.

Öteki entegrasyon ve sözleşme testleri yerelde koşulmadı; CI koşar. `MarketplacePriceCheckJobTests` koşulmadı: fiyat işinin kodu değişmedi.

**Düzeltilen beklenti (yeni testte):** `Without_Redis_An_Order_Is_Placed_Once_All_The_Same` geniş koşuda bir kez, ayrı ölçümde 12 koşunun 5'inde düştü. Test, Redis yokken aynı anda gelen dört kopyanın hepsinin siparişi görmesini bekliyordu. Oysa süren takas denetimine katılan istek kendi örneğini almaz ve 05 §12.9 gereği "yoğun, 5 saniye sonra dene" alır. Kod değişmedi; test artık "tek sipariş, ötekiler ya onu ya da yoğun cevabını görür, yinelenen istek siparişi bulur" der.

## Bozma tablosu

Her satır tek başına bozuldu, ilgili testler koşuldu: **90 bozma, 89 kırmızı, 1 eşdeğer.** İlk 84'ü taban taşınmadan önce koşuldu; sonradan üretim kodunda yalnız kilitlenmede yeniden deneme değişti ve son altı satır onu ölçer.

**Yolda bulunan test açıkları.** Beş bozma ilk koşuda yeşil kaldı, testler güçlendirildi, beşi de kırmızı oldu: iki ağda da adresi olan satıcıda hangi adresin yazıldığı; denetim sürerken değişen ödeme adresi; takas bağlantısı ve iade adresi birlikte eksikse sıra; kapanmış siparişin isteği yinelenince Steam'e gidilmediği; reddedilen ama satışta kalan ilanın yeniden önerilmediği.

| Bozma | Kırmızı test |
|---|---|
| fiyat karşılaştırılmaz (⚠) | `What_The_Page_Shows_Is_What_Is_Compared_And_Written` |
| toplam karşılaştırılmaz (⚠) | `What_The_Page_Shows_Is_What_Is_Compared_And_Written`, `When_Something_Changed_The_New_Total_Comes_Back` |
| ağ ücreti kilit altında yeniden sorulur | `On_Tron_The_Fee_And_The_Tron_Addresses_Are_Fixed` |
| siparişe sabit oran yazılır (⚠) | `Every_Field_Is_Fixed_And_Stays_When_Everything_Behind_It_Changes` |
| ödeme süresine onay süresi yazılır | `Every_Field_Is_Fixed_And_Stays_When_Everything_Behind_It_Changes` |
| kesinleşme payı hep Ethereum'unki | `On_Tron_The_Fee_And_The_Tron_Addresses_Are_Fixed` |
| gönderim süresine ödeme süresi yazılır | `Every_Field_Is_Fixed_And_Stays_When_Everything_Behind_It_Changes` |
| onay sonu yanlış süreyle | `An_Order_Reserves_The_Listing_And_Tells_The_Seller`, `Every_Field_Is_Fixed_And_Stays_When_Everything_Behind_It_Changes` |
| satıcının ilk ödeme adresi alınır, ağa bakılmaz (⚠) | `On_Ethereum_The_Tron_Addresses_Are_Not_Used` |
| hep Ethereum iade adresi (⚠) | `On_Tron_The_Fee_And_The_Tron_Addresses_Are_Fixed` |
| ödeme adresinin yaptırımı sorulmaz (⚠) | `Each_Condition_Refuses_The_Order_And_Lets_It_Through_When_Mended` |
| ödeme adresinin bekleme süresi sorulmaz (⚠) | `A_Payout_Address_Changed_During_The_Check_Is_Not_Used` |
| kendi ilanı alınabilir | `Own_And_Unknown_Listings_Cannot_Be_Bought` |
| yayın koşulu yerine yalnız `ACTIVE`'e bakılır | `Each_Condition_Refuses_The_Order_And_Lets_It_Through_When_Mended` |
| kendi bekleyen siparişi "başkası aldı" sayılır | `A_Listing_The_Buyer_Already_Ordered_Is_The_Buyers`, `Two_Requests_Of_One_Buyer_For_One_Listing_Place_One_Order` |
| istenen ağ satılabilir mi sorulmaz | `A_Network_That_Cannot_Be_Used_Is_Refused_And_The_Rest_Is_Named` |
| servisi kapalı ağ açık sayılır | `A_Network_That_Cannot_Be_Used_Is_Refused_And_The_Rest_Is_Named`, `Only_Networks_On_Which_An_Order_Can_Be_Placed_Are_Offered` |
| alıcının sınırları sorulmaz | `One_Order_Waits_For_One_Seller` |
| takas bağlantısının yokluğu sorulmaz | `A_Buyer_Without_Anything_Is_Asked_For_The_Trade_Link_First` |
| iade adresinin yokluğu sorulmaz | `Each_Condition_Refuses_The_Order_And_Lets_It_Through_When_Mended` |
| alıcının hesap koşulları yok sayılır | `Each_Condition_Refuses_The_Order_And_Lets_It_Through_When_Mended` |
| alıcının adres ve Steam koşulları yok sayılır (⚠) | `Each_Condition_Refuses_The_Order_And_Lets_It_Through_When_Mended` |
| yalnız satıcı kilitlenir (⚠) | `Two_Purchases_Do_Not_Pass_A_Limit_Together` |
| yalnız alıcı kilitlenir (⚠) | `Private_Sale_Against_Buy_The_Order_First` |
| kilit altında pazar yeri açık mı sorulmaz | `Each_Condition_Is_Asked_Again_Under_The_Lock` |
| kilit altında askı ayrıca sorulmaz | eşdeğer: aynı hâli kilit altındaki ortak alıcı koşulları da `ACCOUNT_SUSPENDED` ile keser (`Each_Condition_Is_Asked_Again_Under_The_Lock`) |
| kilit altındaki ikinci denetimin reddi yok sayılır (⚠) | `Each_Condition_Is_Asked_Again_Under_The_Lock`, `What_Changed_While_Steam_Was_Read_Stops_The_Order` |
| ilan ayrılamasa da sipariş yazılır (⚠) | `A_Listing_That_Ends_Between_The_Check_And_The_Reservation_Is_Not_Ordered` |
| dolu sipariş numarası yeniden denenmez | `A_Row_In_The_Way_Is_Looked_At_Again_And_Then_The_Answer_Is_Busy` |
| kilitlenmede yeniden denenmez | `A_Purchase_That_Is_The_Victim_Is_Run_Again_And_Then_Says_Busy` |
| kilit zaman aşımı tanınmaz | `When_The_Lock_Does_Not_Come_The_Answer_Is_Busy` |
| yüksek hacim sorulmaz | `Over_The_Volume_The_Seller_Goes_To_Review_And_The_Buyer_Only_Hears_It_Is_Gone` |
| inceleme kaydedilmez | `Over_The_Volume_The_Seller_Goes_To_Review_And_The_Buyer_Only_Hears_It_Is_Gone` |
| satıcı olayı yayınlanmaz | `An_Order_Reserves_The_Listing_And_Tells_The_Seller` |
| istek kimliği alıcıya bağlı değil (GÜVENLİK) | `Somebody_Elses_Request_Id_Shows_Nothing_And_Stops_Nothing` |
| tekrar gelen istek baştan işlenir | `A_Closed_Order_Comes_Back_With_The_Reason_A_Buyer_May_Know` |
| ret öncesi tekrar denetimi yok | `Many_Copies_Of_One_Request_Place_One_Order_And_All_Get_It`, `Without_Redis_An_Order_Is_Placed_Once_All_The_Same` |
| aynı kimlik, başka ilan: eski sipariş döner | `The_Same_Id_For_Something_Else_Is_Refused` |
| aynı kimlik, başka ağ: eski sipariş döner (⚠) | `The_Same_Id_For_Something_Else_Is_Refused` |
| aynı kimlik, başka fiyat: eski sipariş döner (⚠) | `The_Same_Id_For_Something_Else_Is_Refused` |
| aynı kimlik, başka toplam: eski sipariş döner (⚠) | `The_Same_Id_For_Something_Else_Is_Refused` |
| süren istek işareti sorulmaz | `While_The_First_Still_Runs_The_Second_Is_Told_To_Wait` |
| işaret kaldırılmaz | `After_A_Refusal_The_Same_Id_Can_Still_Place_The_Order`, `While_The_First_Still_Runs_The_Second_Is_Told_To_Wait` |
| başka isteğin işareti silinir | `One_Request_Runs_Once_At_A_Time` |
| Redis kapalıyken istek reddedilir | `With_A_Redis_That_Does_Not_Answer_No_Call_Waits_Long`, `With_Redis_Off_Nobody_Is_Blocked_And_Every_Request_Runs` (+1) |
| engel 61 dakika | `A_Key_Of_Another_Type_Means_Nothing_And_Is_Written_Over`, `After_The_Hour_The_Count_Starts_From_Nothing` (+6) |
| engel 11. denemede başlar | `A_Key_Of_Another_Type_Means_Nothing_And_Is_Written_Over`, `After_The_Hour_The_Count_Starts_From_Nothing` (+5) |
| deneme yazılmaz | `Ten_Failed_Attempts_Close_The_Door_For_An_Hour_And_Busy_Ones_Do_Not_Count` |
| her ret deneme sayılır | `Each_Condition_Refuses_The_Order_And_Lets_It_Through_When_Mended`, `Ten_Failed_Attempts_Close_The_Door_For_An_Hour_And_Busy_Ones_Do_Not_Count` |
| saatlik engel uygulanmaz | `After_Too_Many_Failed_Attempts_Nothing_Is_Asked_And_Nothing_More_Is_Counted`, `Ten_Failed_Attempts_Close_The_Door_For_An_Hour_And_Busy_Ones_Do_Not_Count` |
| arada değişen takas bağlantısı kabul edilir (⚠) | `A_Trade_Link_Changed_After_The_Check_Is_Not_Used` |
| Steam'e sorulmama nedeni söylenmez | `Ten_Failed_Attempts_Close_The_Door_For_An_Hour_And_Busy_Ones_Do_Not_Count`, `Too_Many_Reads_Are_Told_As_Such` |
| eşyası olmayan ilana sipariş açılır (⚠) | `Each_Condition_Refuses_The_Order_And_Lets_It_Through_When_Mended` |
| okunamayan envanter siparişi durdurur | `An_Inventory_That_Was_Not_Read_Does_Not_Stop_The_Order`, `Steam_Failing_For_The_Seller_Only_Does_Not_Stop_The_Order` |
| girişte kapalı mı sorulmaz | `Behind_A_Closed_Door_Nothing_Happens` |
| girişte askı sorulmaz | `Behind_A_Closed_Door_Nothing_Happens` |
| ödeme bekleyen sayılmaz | `Open_Orders_Are_Those_Waiting_For_The_Seller_And_For_The_Payment` |
| 4. açık sipariş açılır | `Open_Orders_Are_Those_Waiting_For_The_Seller_And_For_The_Payment` |
| aynı satıcıda ikinci sipariş | `One_Order_Waits_For_One_Seller` |
| yeni hesaba olağan sınır | `Orders_That_Were_Not_Paid_Stop_The_Next_For_24_Hours`, `Orders_The_Buyer_Gave_Up_Stop_The_Next_For_24_Hours` |
| kapanan sipariş sınırı bir fazla | `Orders_The_Buyer_Gave_Up_Stop_The_Next_For_24_Hours` |
| ödenmeyen sipariş sınırı bir fazla | `Orders_That_Were_Not_Paid_Stop_The_Next_For_24_Hours` |
| ödenmiş işlem ödenmedi sayılır | `Orders_That_Were_Not_Paid_Stop_The_Next_For_24_Hours` |
| her kapanış alıcıya yazılır | `Orders_The_Buyer_Gave_Up_Stop_The_Next_For_24_Hours` |
| yazılmış yasak okunmaz | `A_Ban_Ends_At_Its_Time` |
| yasağın bitişi yanlış kapanıştan | `Orders_That_Were_Not_Paid_Stop_The_Next_For_24_Hours`, `Orders_The_Buyer_Gave_Up_Stop_The_Next_For_24_Hours` |
| alıcıya kendi ilanı önerilir | `The_Next_Offer_Is_The_Cheapest_This_Buyer_Can_Really_Order` |
| beklediği satıcı önerilir | `The_Next_Offer_Is_The_Cheapest_This_Buyer_Can_Really_Order` |
| başka ürün önerilir | `The_Next_Offer_Is_The_Cheapest_This_Buyer_Can_Really_Order` |
| az önce kapanan ilan önerilir | `The_Offer_That_Was_Refused_Is_Not_The_Next_One_While_It_Is_Still_On_Sale` |
| alamayacak alıcıya öneri döner | `Whoever_Can_Order_Nothing_Is_Offered_Nothing` |
| işaretli alıcıya öneri döner | `Whoever_Can_Order_Nothing_Is_Offered_Nothing` |
| deneme engeli sürerken öneri döner | `Whoever_Can_Order_Nothing_Is_Offered_Nothing` |
| önerinin toplamı seçilen ağda değil | `The_Total_Of_The_Next_Offer_Is_On_The_Chosen_Network` |
| "artık satışta değil" cevabında öneri yok | `Over_The_Volume_The_Seller_Goes_To_Review_And_The_Buyer_Only_Hears_It_Is_Gone` |
| sayfadaki toplamda ağ ücreti yok (⚠) | `The_Page_Has_The_Total_Of_Each_Network_And_The_Times`, `What_The_Page_Shows_Is_What_Is_Compared_And_Written` |
| iade adresinin bekleme süresi söylenmez | `Missing_And_Waiting_Refund_Addresses_Are_Told` |
| ilk adrese de bekleme süresi yazılır | `Missing_And_Waiting_Refund_Addresses_Are_Told` |
| TRON'un payı Ethereum ayarından okunur | `On_Tron_The_Fee_And_The_Tron_Addresses_Are_Fixed` |
| satıcının engelinin ayrıntısı alıcıya gider (GÜVENLİK) | `A_Closed_Order_Comes_Back_With_The_Reason_A_Buyer_May_Know` |
| satıcının iç kimliği döner (GÜVENLİK) | `Buying_Answers_Have_Exactly_The_Documented_Fields`, `No_Answer_Leads_To_The_Sellers_Steam_Account` |
| satıcının adı süzülmeden döner (GÜVENLİK) | `No_Answer_Leads_To_The_Sellers_Steam_Account` |
| yeni sipariş 200, tekrar 201 | `A_Buyer_Looks_Orders_And_Asks_Again`, `Only_A_Signed_In_Unsuspended_User_Of_An_Open_Marketplace_Is_Served` |
| `no-store` yok | `A_Buyer_Looks_Orders_And_Asks_Again`, `Only_A_Signed_In_Unsuspended_User_Of_An_Open_Marketplace_Is_Served` |
| kilitten önceki okuma kilitlenmede yeniden denenmez | `Whichever_Command_Is_The_Victim_The_Order_Is_Placed_And_Steam_Asked_Once` |
| satıcının hesap satırına bakış yeniden denenmez | `Whichever_Command_Is_The_Victim_The_Order_Is_Placed_And_Steam_Asked_Once` |
| girişteki okuma yeniden denenmez | `Whichever_Command_Is_The_Victim_The_Order_Is_Placed_And_Steam_Asked_Once`, `Whichever_Command_Is_The_Victim_The_Page_Is_Shown` |
| özet sayfasının okuması yeniden denenmez | `Whichever_Command_Is_The_Victim_The_Page_Is_Shown` |
| yeniden deneme Steam'e yeniden sorar | `A_Victim_Inside_The_Steam_Read_Is_Busy_And_Costs_No_Second_Read` |
| hatayla biten Steam okuması unutulur, yeniden sorulur | `A_Victim_Inside_The_Steam_Read_Is_Busy_And_Costs_No_Second_Read` |

## Değişen mevcut testler (O1)

**Mevcut hiçbir P2P testi ve P2P kodu değişmedi.** Değişenler pazar yerinin kendi testleridir:

| Dosya | Neden |
|---|---|
| `TwoChannelTestBase.cs` | Deneme yazıcısı `BuyAsync` ve iki yardımcısı silindi (T184 plan notu) |
| `TwoChannelRaceTests.cs` | Satın alma yarışları gerçek koda bağlandı, beklentiler aynı. Yeni: `A_Purchase_That_Is_The_Victim_Is_Run_Again_And_Then_Says_Busy` |
| `MarketplaceSteamReadsTests.cs` | İki yenileme yarışı gerçek "Satın al" ile `BuyingCostTests`'e taşındı |
| `ListingManagementRaceTests.cs` (T191) | İki fiyat yarışı `PurchaseRaceTests`'e taşındı; `ReserveAsync` yerine gerçek "Satın al". Beklenti aynı |
| `SellingTestBase.cs`, `Common/MarketplaceSeed.cs` | Satın alma okumasının sahtesi, örnek alıcı |
| API: `SellingStandIns.cs`, `MarketPrivacyContractTests.cs` | Yeni bağımlılıkların sahtesi; gizlilik testine iki uç ve alıcının verisi eklendi |

## Kararlar ve emin olunmayanlar

⚠ işaretliler belgelere de "(öneriyle kaydedildi — ⚠)" diye yazıldı.

1. **⚠ Kapalıyken ve askıdayken tekrar gelen istek** var olan siparişi değil 503 / 403 alır. Belge iki kuralın sırasını söylemiyordu.
2. **⚠ Aynı istek kimliği farklı ağ, fiyat ya da toplamla** gelirse de `REQUEST_ID_REUSED`. Belge yalnız ilanı sayıyordu; eski siparişi göstermek alıcıyı yanıltırdı.
3. **⚠ Günlük sınırlar yasak yazılmadan da satın almayı durdurur.** Yasağı T194 yazar; sayım burada da sorulur ki arada sipariş açılmasın. Sonucu: yasak elle kaldırılsa bile sayım alıcıyı 24 saat dolana kadar durdurur. T194'e not yazıldı; istenen bu değilse orada karar gerekir.
4. **⚠ Arada değişen takas bağlantısı:** yenisi denetlenmemiştir, sipariş açılmaz (`STEAM_UNAVAILABLE`, deneme sayılmaz).
5. **⚠ Fiyat ağın alt tutarının altındaysa** `NETWORK_NOT_SELLABLE`; `NETWORK_MIN_AMOUNT_NOT_MET` pratikte görülmez, çünkü yayın koşulu o ağı baştan eler.
6. **⚠ Steam satıcı için "envanteri yok" derse** sipariş açılmaz ama ilan satışta kalır (T186'nın kuralı). Sıradaki alıcı da aynı cevabı alır.
7. **⚠ Sıradaki teklif** açık sipariş sınırı dolu, işaretli, Steam hesabı çok yeni ya da deneme engeli süren alıcıya da dönmez; alıcının onay beklediği satıcı atlanır.
8. **Satıcının Steam takas engeli satın almada yeniden okunmaz**; saklı sonuç kullanılır (yayın koşulu, en çok 48 saatlik). Onayda bakılması T195'tedir.
9. **Onay süresi ayrı alan değildir**, `ApprovalDeadline` − `CreatedAt`'ten bulunur; dondurmadan sonra yanlış görünür. Geçiş açılmadı, T194'e not yazıldı.
10. **`commission_rate` dörtten çok ondalıkla girilirse** sipariş satırında yuvarlanmış durur, tutar ham oranla hesaplanır. P2P'de de böyledir; tutarı etkilemez.
11. **`NotificationRetryDuplicatesRow`** #470 ile kapandı ve bu dala alındı; bu olayı yayınlayan ilk kod budur.
12. **07 §1.1'in uç sayıları** kolda zaten tutarsız (94 ve 93 birlikte yazılı); dokunulmadı.

## Bilinen sınırlar

- Onay bekleyen siparişi kapatan ya da onaylayan kod yoktur (T194, T195): açılan sipariş bugün `AWAITING_SELLER`'da kalır. Pazar yeri kapalı olduğu için canlı etkisi yok.
- Ekran T210, sipariş sayfasının uçları T196'dadır; `OrderViews` bugün yalnız alıcının görünümünü ve onay öncesini eksiksiz verir.
- Gövdesi çözülemeyen istek (sayı olarak yazılmış tutar gibi) öteki uçlardaki gibi çatının kendi 400'ünü alır, zarf taşımaz.

## Gerçek Uç

- Gerçek uç: yok — dış istek atan kod değişmedi (okumalar T185 ve T186'nın kodudur).

## Altyapı Değişiklikleri

- Migration: yok. Config/env: yok. Docker: yok. Yeni paket: yok. Yeni Redis anahtarı: iki (06 §9.7'de vardı).

## Mini güvenlik kontrolü

- Sır yok; üretim kodunda ham SQL yok; kimlik belirteçten okunur, istekten alınmaz.
- Cevapta Steam kimliği, takas bağlantısı, adres ve eşya numarası yok (alıcının kendisininki de); satıcının neden satamadığı alıcıya söylenmez.
- Loga kişi, adres, bağlantı ve tutar yazılmaz.

## Commit & PR

- Dal: `task/T193-siparis-verme`; T192'nin son commit'inden kesildi, #467 birleşince ilk commit'ten önce kolun ucuna (`653c6327`) alındı (iki taban içerik olarak aynı); push'tan önce #469'un üzerine (`21f8a002`) taşındı; kapanışta kol (`5f5ec352`, #470) birleştirildi
- PR: #472 (`--base feature/pazar-yeri`)
- CI: yönetici izler

## Notlar

- Çalışma ağacı başlangıçta temizdi. Ana dalın son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`.
- Dış varsayım: yeni yok.
- Commit'te gizli bilgi denetimi beş İngilizce yorum cümlesini cüzdan kelime dizisi sandı (12 küçük harfli kelime). Denetim atlatılmadı, yorumlar yeniden yazıldı.
