# T190 — Satışa koyma ve yeniden açma

**Faz:** F10 (G6) | **Durum:** ✓ Tamamlandı — doğrulama tur 1 PASS (2026-12-31) | **Tarih:** 2026-12-31

---

## Yapılan İşler

- **Uçlar.** MK6 `GET /market/sell/inventory`, MK7 `POST /market/sell/price-hints`, MK8 `POST /market/listings`, MK12 `POST /market/listings/reopen`. Sıra: pazar yeri açık mı → hesap duruyor mu → askıda mı → istek. Hepsi `Cache-Control: no-store`.
- **İlan geçişleri tek sınıfta** (`ListingTransitions`): 05 §12.3.1 tablosunun tamamı. T191, T192, T193, T195, T197 buradaki metotları çağıracak.
- **Yayın.** Steam okuması ve ürün satırının açılması kilitten önce; sonra her eşya kendi veritabanı işleminde, satıcının hesap kilidi altında yazılır. Kilit altında yeniden sorulanlar: pazar yeri açık mı, hesap duruyor mu, askı / yasak / inceleme / işaret, açık ilan, açık işlem ve sipariş, ilan sınırı.
- **İnceleme nedenleri.** Fiyat üst ve alt eşiği, uyuyan hesap, daha önce kaldırılan eşya; hepsi birlikte kaydedilir, olay aynı işlemde yayınlanır.
- **Fiyat.** Metin olarak rakam ve en çok iki ondalık. P2P'nin ayrıştırıcısı bilerek kullanılmadı: `1,000`'i bin sayıyor.
- **Fiyat rehberi.** Sitedeki en ucuz teklif (kendi ilanı hariç) ve Steam fiyatı, yalnız satıcının kendi eşyası ve ilanı için.
- `TwoChannelTestBase.PublishAsync` deneme yazıcısı silindi; `TwoChannelRaceTests` gerçek yayın kodunu koşar.

## Etkilenen Modüller / Dosyalar

| Dosya | Ne |
|---|---|
| `Skinora.Marketplace/Application/Selling/*` (yeni, 14 dosya) | Yayın ve yeniden açma, sayfa, fiyat rehberi, satıcı koşulları, inceleme kuralları, fiyat yazımı, ürün satırı |
| `…/Application/Listings/ListingTransitions.cs` | Bütün ilan geçişleri |
| `…/Listings/MarketplaceTerms.cs`, `MarketplaceTermsProvider.cs` | Yeni ayarların okunması |
| `…/Listings/MarketplaceBrowseService.cs` | Ad ayırma ortak yere taşındı, davranış aynı |
| `…/SellingRegistration.cs`, `MarketplaceModule.cs` | Kayıtlar |
| `Skinora.API/Controllers/MarketListingsController.cs` | Dört uç ve hata kodlarının HTTP karşılığı |

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Geçişler tek sınıfta; her geçiş ve reddi testli | ✓ (doğrulama tur 1'de ~: yedi geçiş işlem açılmadan çalışıyordu, kaynak taraması iki yazma biçimini görmüyordu; kapanışta düzeltildi) | `ListingTransitionsTests`; `Without_The_Callers_Transaction_Nothing_Changes` bütün geçişleri dolaşır; `No_Other_Class_Writes_The_Status` kaynak kodu tarar |
| 2 | MK6 yalnız kendi envanteri; nedenler 04 §7.12'den | ✓ | `The_Inventory_Says_What_Can_Be_Sold_And_Why_Not`, `Another_Sellers_Items_And_Listings_Are_Not_Known` |
| 3 | Eşya eşya sonuç; ret ötekileri düşürmez | ✓ | `Every_Item_Gets_Its_Own_Answer`, `Every_Listing_To_Open_Again_Gets_Its_Own_Answer`, `One_Items_Unexpected_Error_Stays_Its_Own…` |
| 4 | Fiyat ve ilan sınırı, adres, hesap koşulları | ✓ | `The_Price_Limits_Themselves_Are_Allowed`, `The_Listing_Limit_Is_Exact_And_Smaller_For_A_New_Account`, `What_Is_Wrong_With_The_Seller_Stops_The_Request`, `One_Of_Two_Networks_In_Its_Waiting_Time…` |
| 4a | İkiden çok ondalık 400 | ✓ | `A_Price_That_Is_Not_Written_As_Documented_Is_400`, uçtan `A_Broken_Price_Is_400` |
| 5 | İnceleme nedeni varsa `IN_REVIEW`, `ExpiresAt` boş, bütün nedenler | ✓ | `What_An_Admin_Must_See_First_Waits_With_Every_Reason`, `A_New_Listing_Goes_On_Sale_Or_To_Review` |
| 6 | Steam okunamazsa yayın yok; fiyat gelmezse yayın var | ✓ (gelince denetim T192) | `An_Inventory_That_Was_Not_Read_Stops_Everything`, `Without_A_Usable_Steam_Price_It_Goes_On_Sale_Unchecked` (`PriceCheckedPrice` boş kalır) |
| 7 | Tekrar ikinci ilan açmaz | ✓ | `The_Same_Request_Again_Opens_Nothing_New_And_Changes_No_Price` (kayıp cevap, başka fiyat, dolu sınır), `Many_Copies_Of_One_Request…` |
| 8 | O2 yarışları (gerçek SQL Server) | ✓ | Aşağıdaki tablo |
| 9 | MK7 yalnız kendi eşyası | ✓ | `Hints_Are_For_The_Sellers_Own_Items_Only` |
| 10 | Askıda 403 `ACCOUNT_SUSPENDED`, dört uç | ✓ | `Only_A_Signed_In_Unsuspended_User_Of_An_Open_Marketplace_Is_Served` (4) |
| 11 | O1, O3, O5, O7; gizlilik testi | ✓ | O1: değişen P2P testi yok. O3: 03, 05, 06, 07, 08, plan. O5: `While_Closed_Nothing_Is_Asked_Or_Written` ve kriter 10'un testi (Steam'e 0 istek, 0 satır). O7: `MarketPrivacyContractTests`, `…Is_Logged_Without_The_Item` |

**Yarışlar** (ikinci istek ilk bakışını geçtikten sonra durdurulur, birincisi yazarken salınır):

| Yarış | Test | Sonuç |
|---|---|---|
| Aynı eşya iki istekte, farklı fiyatla | `One_Item_In_Two_Requests_Is_Listed_Once` | Tek ilan; ikincisi `ITEM_ALREADY_LISTED` |
| Yayın ile ilan sınırı | `Two_Requests_Do_Not_Pass_The_Listing_Limit_Together` | Sınır aşılmaz |
| İki satıcı, aynı ürünün ilk ilanı | `Two_Sellers_Open_One_Product_And_Both_Sell` | Tek ürün satırı, iki ilan |
| Yayın ile P2P işlemi, iki sıra | `Private_Sale_Against_Publish_*` | Eşya tek kanalda |
| Yayın ile hesap kapatma ve silme, iki sıra | `Closing_An_Account_Against_Publish_*` | Kapalı hesapta açık ilan kalmaz |
| Yayın ile pazar yerinin kapanması ve askıya alma | `What_Changes_Meanwhile…`, `What_Is_Published_While_The_Door_Closes_Is_Not_Visible` | Kilitten önceyse yazılmaz, sonraysa görünmez |
| Yeniden açma ile süre işi, iki sıra | `A_Reopened_Listing_Is_Not_Closed_By_The_Job_That_Was_Late` | Yeniden açılan ilan açık kalır |
| Kilitlenme (1205) | `A_Publish_That_Is_The_Victim_Is_Run_Again_And_Then_Says_Busy` | İki yeniden deneme, sonra 503 `MARKET_BUSY`; T184 ile aynı |

## Steam okuması

| Uç | Envanter okuması | Takas denetimi |
|---|---|---|
| MK6 | 5 dakikadan yeni kayıt varsa 0, yoksa 1; `refresh=true` 1 | En çok 3 örnek; temiz sonuç 24 saat, "takas edemez" 10 dakika saklanır, "okunamadı" her istekte yeniden sorulur |
| MK8 (100 eşyaya kadar) | 0 ya da 1 | Aynı kayıt; MK6'dan sonra 0 |
| MK12 (100 ilana kadar) | 0 ya da 1; bütün satırlar baştan reddedilirse 0 | Aynı |
| MK7 | 0 | 0 |

Olağan yol (sayfa → fiyatlar → yayın) toplam **1 envanter okuması**dır: `One_Read_Serves_The_Page_The_Prices_And_The_Publishing` (gerçek okuma katmanı ve gerçek Redis protokolü, yalnız Steam servisi sahte). Yer yoksa 503 `MARKET_BUSY`, kişisel sınır dolunca 429 `RATE_LIMIT_EXCEEDED`; ikisi de `Retry-After` taşır.

**Bakılan ürün listesi.** Liste 200'lük ve bütün satıcılar için ortaktır. Yalnız satılabilen ve fiyatı eksik ya da eski ürün, sorulduğu sırayla, satıcı başına 5 dakikada en çok **20** bildirilir. Gerekçe: on satıcı aynı anda sığar, iki büyük envanter listeyi dolduramaz; 20 ürün, dakikada 10 istekle yaklaşık iki dakikada okunur (PR #463'ten beri bu 10 hakkın yalnız 3'ü bakılan ürünlere ayrılmıştır; birikme varken süre uzar). Test: `A_Big_Inventory_Takes_Its_Share…`, `Big_Inventories_Leave_Room_For_The_Other_Sellers`.

## Kapanış (doğrulama tur 1 PASS sonrası)

Doğrulama `5ca44bec` üzerinde PASS verdi; eşyayı iki kez satışa çıkaran yol bulunamadı. On beş bulgu burada kapatıldı ya da sahibi yazıldı.

| Bulgu | Ne yapıldı | Kanıt |
|---|---|---|
| B1. Yedi geçiş işlem açılmadan çalışıyordu | Yedisi de `RequireTransaction` ister. Tek istisna süreden kapatma (05 §12.3.1). Bugünkü üç çağıran (P2P'ye geçiş, hesap silme, envanter yenileme) işlemi zaten açıyordu; koddan okundu, testleri yeşil | `Without_The_Callers_Transaction_Nothing_Changes` 17 geçişi sınıftan okuyup dolaşır; değiştirilmemiş kodda tam yedisi kırmızı |
| B2. Durum yazımı testi iki biçimi görmüyordu | Düz atama, nesne kurma ve `SetProperty` aranır; tablo adını yazan dosyalar da sayılır. İstisnalar adıyla: `MarketplaceListingConfiguration.cs` ve T182 geçişi (üretilen model dosyaları hariç) | `No_Other_Class_Writes_The_Status` |
| B3. Üç testsiz davranış | Üç test | `A_Sanctioned_Address_On_Another_Open_Network_Stops_The_Sale`, `Two_Product_Names_With_One_Slug_Are_Two_Products`, `An_Item_That_Goes_On_Sale_Ends_The_Row_Of_Errors` |
| B6. Hesap satırı uzun tutulunca 500 | Girişte zaman aşımı dört uçta 503 `MARKET_BUSY` + `Retry-After: 5`; başka veritabanı hatası aynı kalır | `An_Account_Row_Held_Too_Long_Is_Busy` (önce kırmızı), `Another_Database_Error_Is_Not_Called_Busy` |
| B4, B7, B8, B10, B11 | 05 §12.9 ve 07 §13.1, MK6, MK7, MK8, MK12 | Yeni davranış cümleleri ⚠ |
| B9 | 02 §24.2: "çok ucuz" onayı kalıcı değildir (⚠) | Kod ve 06 §3.32 böyleydi |
| B5, B12 | Plan notu: T193 (taze okuma şart), T197 (yöneticinin kaldırdığı ilan teslim geri alınsa da açılmaz; yönetici kararı ⚠) | `plan/11_F10.md` |
| B7'nin yükü, B13 | Backlog `TradeCheckRepeatsWhileSteamIsDown` 🟡, `TradeCheckClientLogsSteamId` ⚪ | §16 |
| B14. PR #463 ile birleşme | #463 kola girdi, burada yapıldı. `SellingTestBase.cs`, `SellingStandIns.cs` ve `SellingSteamCostTests.cs` yeni biçimde kurulur. Eksik gelen listede görülmeyen eşyaya MK8 ve MK12 `STEAM_UNAVAILABLE` der; eşya kendi açık ilanındaysa `ITEM_ALREADY_LISTED`. MK6'ya `inventoryComplete` eklendi (⚠): cevap yanlış bir şey söylemiyordu, ama ekran "satışa konabilecek eşya yok" derken listenin eksik olduğunu bilemezdi | `An_Item_Missing_From_A_List_Is_Gone_Only_When_The_List_Is_Complete`, `An_Unseen_Item_That_Is_On_Sale_Is_Named_As_Such` (ikisi önce kırmızı), `The_Page_Knows_Whether_The_List_Is_Complete` |
| B15 | Repo `MEMORY.md` satırı | — |

**Bozma:** doğrulamada yeşil kalan `m12` (yaptırım yalnız seçilen ağda), `m18` (hata sayacı sıfırlanmaz), `m38` (adres çakışmasında ek yok), `m48` (düz atama ve ham SQL, ayrı ayrı) artık kırmızı. Yeni: "her hata yoğun sayılır" kırmızı. İşlem koşulunun ve `MARKET_BUSY`'nin yokluğu, değiştirilmemiş kodda kırmızıydı. Eksik liste için: MK8 ve MK12'de "yok" denir, görülmeyen eşyanın açık ilanı sorulmaz, tam listede de "okunamadı" denir, MK6 listeyi hep tam sayar; hepsi kırmızı.

| Test | Sonuç |
|---|---|
| `Skinora.Marketplace.Tests`: yayın, geçiş, yarış, iki kanal, P2P ayırma, hesap kapatma, sayfa, Steam okuma ve yük sınıfları | ✓ 326/326 (#463 birleştikten sonra) |
| `Skinora.API.Tests`: pazar yeri, iki kanal ve hesap silme sınıfları | ✓ 96/96 (#463 birleştikten sonra) |
| Kol alındıktan sonra: çözüm derlemesi, birim testler, `dotnet format` | Derleme 0 hata, `dotnet format` temiz. Birim testler (CI süzgeci, Release): 4180 testin 4179'u ilk koşuda yeşil. Düşen test `BlockchainServiceRegistryWiringTests.T158i_…` bu görevin dokunmadığı kodu sınar ve gerçek saniyelere bağlıdır (2 sn'lik cevap, 1 sn'lik ayar); tekrarında `Skinora.API.Tests` birim testleri 789/789, sınıfı üç kez 5/5. Nedeni ölçülmedi, tahmin: bütün projeler birlikte koşarken makine yükü |

## Test Sonuçları (yapım)

| Tür | Sonuç |
|---|---|
| `Skinora.Marketplace.Tests` tamamı (gerçek SQL Server) | ✓ 698/698 (10 dk 57 sn) |
| API: pazar yeri sınıfları ve `MarketSellingAnswerTests` | ✓ 66/66 |
| API: `HostWithoutRedis`, `RateLimit`, `TwoChannelEndpoint`, `AccountLifecycleEndpoint`, `TransactionLifecycleEndpoint` | ✓ 117/117 |
| Birim testleri (CI süzgeci, Release, bütün projeler) | ✓ 4164/4164 |
| `dotnet format --verify-no-changes --severity error` | ✓ temiz |

Öteki entegrasyon ve sözleşme testleri yerelde koşulmadı; CI koşar.

**Yolda bulunan test açıkları.** Beş bozma ilk koşuda yeşil kaldı ve testler güçlendirildi; beşi de sonra kırmızı oldu:

- `i02`: satıcıyı bekleyen siparişin eşyası → `An_Item_In_A_Waiting_Order_Is_Taken` (yeni).
- `n03`: seçilen ağlardan birinde adres yok → `Every_Chosen_Network_Needs_An_Address` (yeni).
- `p15`: başkasının satılmış ilanı → `Every_Listing_To_Open_Again_Gets_Its_Own_Answer` satırı.
- `p33`: ilanı duran ama envanterden çıkmış eşya → `Every_Item_Gets_Its_Own_Answer` satırı.
- `t03`: geçişte satıcı denetimi → test yanlış eşyayla soruyordu, düzeltildi.

`MarketPrivacyContractTests`'in üç testi ilk tam koşuda kırmızıydı; üçü de test hatasıydı, sızıntı değildi: adres küçük harfle dönüyor, çağıranın kendi gönderdiği eşya numarası cevapta yer alıyor, istek logu süreç genelindeki kaydediciden geçtiği için paralel testte kaybolabiliyor (artık ilan ucunun sınır reddi aranıyor).

## Bozma tablosu

Her satır tek başına bozuldu, ilgili testler koşuldu: 115 bozma, 113 kırmızı, 2 eşdeğer (`m02`, `m03`: ikinci bir denetim aynı metni zaten reddeder).

| # | Bozma | Kırmızı test |
|---|---|---|
| t01 | incelemedeki yeni ilana bitiş yazılır | `A_New_Listing_Goes_On_Sale_Or_To_Review` |
| t02 | kalıcı kapanan ilan yeniden açılır | `A_Listing_Closed_For_Good_Stays_Closed` |
| t03 | yeniden açmada satıcı sorulmaz (geçiş) | `Only_The_Sellers_Own_Closed_Listing_Of_That_Item_Opens_Again` |
| t04 | yeniden açmada eşya sorulmaz | `Only_The_Sellers_Own_Closed_Listing_Of_That_Item_Opens_Again` |
| t05 | yeniden açılıp incelemeye düşen ilana bitiş yazılır | `A_Listing_Opened_Again_With_A_Review_Reason_Waits_Without_An_End` |
| t06 | fiyat değişikliğinde görülen fiyat sorulmaz | `A_Price_Nobody_Looked_At_Or_Another_Seller_Changes_Nothing` |
| t07 | süresi dolan ilan satışta sayılır | `Only_A_Listing_On_Sale_Changes_Price_Or_End_Or_Is_Reserved` |
| t08 | siparişli ilanda başka fiyat incelemeye gider | `A_Listing_With_An_Order_Only_Gets_The_Review` |
| t09 | eski düşük onay yeni fiyata da sayılır (⚠) | `An_Earlier_Approval_Counts_Only_Up_To_Its_Price` |
| t10 | fiyatla ilgisiz onay fiyat denetimini yapılmış sayar | `An_Approval_That_Was_Not_About_The_Price_Leaves_The_Price_Check_Open` |
| t11 | inceleme reddi yöneticinin kaldırmasını ezer | `An_Admins_Removal_Is_Not_Replaced_By_A_Rejected_Review` |
| t12 | ayırmada alıcının gördüğü fiyat sorulmaz (⚠) | `An_Order_Takes_It_Once_And_Only_At_The_Price_The_Buyer_Saw` |
| t13 | süren siparişin ilanı geri döner (⚠) | `Another_Order_Or_One_Still_Running_Returns_Nothing` |
| t14 | P2P'ye geçen eşyanın ilanı geri döner (⚠) | `After_The_Order_It_Returns_To_What_Is_True_Now` |
| t15 | siparişten dönen ilanın süresi sorulmaz | `After_The_Order_It_Returns_To_What_Is_True_Now` |
| t16 | saklanan kapanış nedeni yok sayılır | `A_Decision_During_An_Order_Waits_For_Its_End` (+1) |
| t17 | bekleyen inceleme yok sayılıp satışa döner | `After_The_Order_It_Returns_To_What_Is_True_Now` |
| t18 | teslim edilen ilana saklanan neden yazılır | `An_Order_That_Keeps_The_Item_Closes_It` |
| t19 | süresi dolmamış ilan süreden kapanır | `A_Listing_Ends_By_Time_Only_When_Its_Time_Has_Run_Out` |
| t20 | kapanan ilanın incelemesi açık kalır | `Everybody_Who_May_Close_An_Open_Listing_Does` |
| t21 | başka siparişin ilanı değişir (⚠) | `Another_Order_Or_One_Still_Running_Returns_Nothing` |
| t22 | başkasının ilanı kaldırılır | `Another_Seller_Removes_Nothing_And_A_Removal_Needs_A_Reason` |
| t23 | işlem açılmadan durum değişir (ilk hâli yalnız iki geçişi sınıyordu; kapanıştan beri süreden kapatma dışında hepsini) | `Without_The_Callers_Transaction_Nothing_Changes` |
| t24 | teslim geri alınınca yalnız SOLD sorulmaz | `An_Order_That_Keeps_The_Item_Closes_It` |
| p01 | hesap kilidi alınmaz (⚠) | `A_Reopened_Listing_Is_Not_Closed_By_The_Job_That_Was_Late` (+5) |
| p02 | açık ilan kilit altında sorulmaz | `Many_Copies_Of_One_Request_List_Each_Item_Once` (+1) |
| p03 | P2P işlemi kilit altında sorulmaz (⚠) | `Private_Sale_Against_Publish_The_Sale_First` |
| p04 | ilan sınırı kilit altında sorulmaz | `The_Listing_Limit_Is_Exact_And_Smaller_For_A_New_Account` (+1) |
| p05 | kapanış kilit altında sorulmaz | `What_Changes_Meanwhile_Is_Seen_Under_The_Lock` |
| p06 | satıcı koşulları kilit altında sorulmaz | `What_Changes_Meanwhile_Is_Seen_Under_The_Lock` |
| p07 | kapanan hesap satışa koyar | `An_Account_Closed_Meanwhile_Sells_Nothing` (+1) |
| p08 | süresi dolan satır eşyayı tutar | `One_Whose_Time_Has_Run_Out_Opens_Again_Before_The_Job_Closed_It` |
| p09 | hata veren satırın kaydı sonrakine kalır | `One_Items_Unexpected_Error_Stays_Its_Own_And_Is_Logged_Without_The_Item` |
| p10 | beklenmeyen hatanın metni loga yazılır (GÜVENLİK) | `One_Items_Unexpected_Error_Stays_Its_Own_And_Is_Logged_Without_The_Item` |
| p11 | kilitlenme beklenmeyen hata sayılır | `A_Publish_That_Is_The_Victim_Is_Run_Again_And_Then_Says_Busy` |
| p12 | veritabanı yokken yüz satır denenir | `With_The_Database_Gone_The_Rest_Is_Not_Tried` |
| p13 | aynı eşya iki kez kabul edilir | `Every_Item_Gets_Its_Own_Answer` |
| p14 | yeniden açmada aynı ilan iki kez kabul edilir | `Every_Listing_To_Open_Again_Gets_Its_Own_Answer` |
| p15 | başkasının ilanı aranır | `Every_Listing_To_Open_Again_Gets_Its_Own_Answer` |
| p16 | alt fiyat sınırı yok | `Every_Listing_To_Open_Again_Gets_Its_Own_Answer` |
| p17 | üst fiyat sınırı yok | `Every_Item_Gets_Its_Own_Answer` |
| p18 | ağın en az tutarı sorulmaz | `Every_Item_Gets_Its_Own_Answer` |
| p19 | iki ağdan biri yetmezse satır reddedilir | `Every_Item_Gets_Its_Own_Answer` |
| p20 | takas edilemeyen eşya satışa çıkar | `Every_Item_Gets_Its_Own_Answer` |
| p21 | pazar yerinde kapalı ağ kabul edilir | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| p22 | tekrar gelen istek sınıra takılır | `The_Same_Request_Again_Opens_Nothing_New_And_Changes_No_Price` |
| p23 | adres ve ağ koşulu sorulmaz (⚠) | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| p24 | yayında takas engeline bakılmaz | `The_Trade_Check_Is_Asked_Once_A_Day_And_Its_Answer_Decides_What_Is_Visible` |
| p25 | yeniden açmada takas engeline bakılmaz | `Every_Listing_To_Open_Again_Gets_Its_Own_Answer` |
| p26 | her kapanış 'daha önce kaldırıldı' sayılır | `Another_Sellers_Removal_Or_Another_Close_Reason_Is_No_Reason` |
| p27 | başka satıcının kaldırılan ilanı sayılır | `Another_Sellers_Removal_Or_Another_Close_Reason_Is_No_Reason` |
| p28 | kaldırılan başka eşya sayılır | `Another_Sellers_Removal_Or_Another_Close_Reason_Is_No_Reason` |
| p29 | onaydan sonraki kaldırma onaylı sayılır | `What_An_Admin_Approved_Is_Not_Asked_Again` |
| p30 | Steam fiyatı yokken fiyat denetlenmiş yazılır (⚠) | `Without_A_Usable_Steam_Price_It_Goes_On_Sale_Unchecked` |
| p31 | yüzden çok eşya kabul edilir | `A_Request_That_Makes_No_Sense_Is_400` |
| p32 | eşya numarası rakam olmayabilir | `A_Request_That_Makes_No_Sense_Is_400` |
| p33 | başkasının ya da olmayan eşya ayırt edilmez (var olan ilan önce sorulur) | `Every_Item_Gets_Its_Own_Answer` |
| p34 | ürün adresi/ürün yarışı yakalanmaz | `Two_Sellers_Open_One_Product_And_Both_Sell` |
| r01 | üst eşikte tam fiyat incelemeye düşer | `What_An_Admin_Must_See_First_Waits_With_Every_Reason` |
| r02 | alt eşikte tam fiyat incelemeye düşer | `What_An_Admin_Must_See_First_Waits_With_Every_Reason` |
| r03 | çok ucuz fiyat incelenmez (⚠) | `What_An_Admin_Must_See_First_Waits_With_Every_Reason` |
| r04 | çok pahalı fiyat incelenmez (⚠) | `What_An_Admin_Must_See_First_Waits_With_Every_Reason` |
| r05 | 'çok ucuz' onayı bir daha sorulmaz (⚠) | `What_An_Admin_Approved_Is_Not_Asked_Again` |
| r06 | onaylanan fiyatın üstü de onaylı sayılır (⚠) | `What_An_Admin_Approved_Is_Not_Asked_Again` |
| r07 | uyuyan hesap kuralı satıcıya adıyla söylenir | `What_An_Admin_Must_See_First_Waits_With_Every_Reason` |
| r08 | uyuyan hesap kuralı işlemez (⚠) | `What_An_Admin_Must_See_First_Waits_With_Every_Reason` |
| m01 | üç ve dört ondalık kabul edilir (⚠) | `A_Price_That_Is_Not_Written_As_Documented_Is_400` |
| m02 | satır sonu kabul edilir | yeşil: eşdeğer, `decimal.TryParse` da reddeder |
| m03 | başka alfabenin rakamı kabul edilir | yeşil: eşdeğer, `decimal.TryParse` da reddeder |
| m04 | çok uzun metin kabul edilir | `A_Price_That_Is_Not_Written_As_Documented_Is_400` |
| c01 | temiz takas sonucu hiç eskimez | `The_Trade_Check_Is_Asked_Once_A_Day_And_Its_Answer_Decides_What_Is_Visible` |
| c02 | takas edemeyen hesap her istekte sorulur | `The_Trade_Check_Is_Asked_Once_A_Day_And_Its_Answer_Decides_What_Is_Visible` |
| c03 | bilinmeyen takas sonucu temiz sayılır (⚠) | `The_Trade_Check_Is_Asked_Once_A_Day_And_Its_Answer_Decides_What_Is_Visible` |
| c04 | yaptırımlı adres sorulmaz (⚠) | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| c05 | kullanılamaz adres adres sayılır (⚠) | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| c06 | süresi dolan ilan sınırda sayılır | `The_Listing_Limit_Is_Exact_And_Smaller_For_A_New_Account` |
| c07 | satış yasağı sorulmaz | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| c08 | satıcı incelemesi sorulmaz | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| c09 | mobil doğrulayıcı sorulmaz | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| c10 | bayraklı hesap sorulmaz | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| c11 | yeni hesabın küçük sınırı yok | `The_Listing_Limit_Is_Exact_And_Smaller_For_A_New_Account` |
| c12 | ilan sınırı bir fazla | `The_Listing_Limit_Is_Exact_And_Smaller_For_A_New_Account` (+1) |
| e01 | kapalıyken istek sürer (O5) | `While_Closed_Nothing_Is_Asked_Or_Written` |
| e02 | askıdaki oturum içeri girer | `Closed_Suspended_Or_Gone_Nothing_Is_Shown_Or_Asked` |
| e03 | pazar yeri satırı olmayan satıcı 401 alır | `A_Seller_Without_A_Marketplace_Row_Gets_One` |
| n01 | bekleme süresindeki adres engellemez (⚠) | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| n02 | iki adresten biri beklerse satış durur | `One_Of_Two_Networks_In_Its_Waiting_Time_Does_Not_Stop_The_Sale` |
| n03 | seçilen ağda adres yokken yayınlanır (⚠) | `Every_Chosen_Network_Needs_An_Address` |
| n04 | kapasite doluyken satış sürer (⚠) | `What_Is_Wrong_With_The_Seller_Stops_The_Request` |
| h01 | gizlilik: ağ nedeni söylenmez | `A_Listing_Is_Hidden_Exactly_When_There_Is_A_Reason` |
| h02 | gizlilik: hesap koşulu söylenmez | `A_Listing_Is_Hidden_Exactly_When_There_Is_A_Reason` |
| h03 | gizlilik: 'satışta değilim' söylenmez | `A_Listing_Is_Hidden_Exactly_When_There_Is_A_Reason` |
| h04 | gizlilik: sipariş sınırı söylenmez | `A_Listing_Is_Hidden_Exactly_When_There_Is_A_Reason` |
| s01 | sayfa okumadan önceki ilanları gösterir | `The_Inventory_Says_What_Can_Be_Sold_And_Why_Not` |
| s02 | P2P'deki eşya seçilebilir | `The_Inventory_Says_What_Can_Be_Sold_And_Why_Not` |
| s03 | takas kilidi söylenmez | `The_Inventory_Says_What_Can_Be_Sold_And_Why_Not` |
| k01 | başkasının ilanına fiyat söylenir (GÜVENLİK) | `Hints_Are_For_The_Sellers_Own_Items_Only` |
| k02 | envanterde olmayan eşyaya cevap verilir (hata) | `Hints_Are_For_The_Sellers_Own_Items_Only` |
| k03 | satıcının kendi ilanı 'en ucuz' olur | `Hints_Are_For_The_Sellers_Own_Items_Only` |
| k04 | satıcının payı uygulanmaz | `A_Big_Inventory_Takes_Its_Share_Of_The_Price_Queue_And_No_More` |
| k05 | Steam'in az önce cevapsız bıraktığı ürün beklenir | `The_Steam_Price_Is_Ready_Pending_Or_Unavailable` |
| k06 | fiyat okuması kapalıyken istek yazılır | `While_Steam_Prices_Are_Off_None_Is_Awaited` |
| k07 | taze fiyat yeniden istenir | `The_Steam_Price_Is_Ready_Pending_Or_Unavailable` |
| q01 | satıcı payı bütün listeyi alır | `A_Place_Is_Kept_While_It_Is_Looked_At_And_Free_After_Five_Minutes` (+1) |
| q02 | beş dakika geçince yer boşalmaz | `A_Place_Is_Kept_While_It_Is_Looked_At_And_Free_After_Five_Minutes` |
| i01 | süresi dolan ilan eşyayı açık gösterir | `One_Whose_Time_Has_Run_Out_Opens_Again_Before_The_Job_Closed_It` |
| i02 | onay bekleyen siparişin eşyası boş görünür (⚠) | `An_Item_In_A_Waiting_Order_Is_Taken` |
| i03 | bitmiş işlemin eşyası dolu görünür | `Every_Item_Gets_Its_Own_Answer` |
| a01 | gizli envanter 'okunamadı' sayılır | `An_Inventory_That_Was_Not_Read_Stops_Everything` (+1) |
| a02 | sınır dolunca 'yoğun' denir | `An_Inventory_That_Was_Not_Read_Stops_Everything` |
| x01 | yayın ucunda Steam istek sınırı yok | `The_Eleventh_Steam_Request_Of_A_Minute_Is_Refused` |
| x02 | satıcının cevabı saklanabilir (GÜVENLİK) | `A_Seller_Looks_Publishes_And_Asks_Again` (+1) |
| x03 | `Retry-After` yazılmaz | `No_Place_For_The_Read_Says_When_To_Try_Again` |
| x04 | kapanan hesap 401 almaz | `Only_A_Signed_In_Unsuspended_User_Of_An_Open_Marketplace_Is_Served` |
| x05 | satış yasağı cevabı eksik | `A_Refusal_Has_Its_Documented_Status` |

## Değişen mevcut testler (O1)

**Mevcut hiçbir P2P testi değişmedi.** 02 §24.1'e yeni istisna gerekmedi. Değişenler pazar yerinin kendi testleridir:

| Dosya | Neden |
|---|---|
| `TwoChannelTestBase.cs` | Deneme yazıcısı `PublishAsync` silindi (plan notu T184) |
| `TwoChannelRaceTests.cs` | Gerçek yayın kodu; hesap kapatma ve kilitlenme testleri eklendi |
| `MarketReadTestBase.cs` | `POST` isteği yardımcısı |
| `MarketPrivacyContractTests.cs` | Dört yeni uç, log taraması |
| `MarketplaceSeed.cs` | Tohum satıcıya `SteamAccountCreatedAt` yazıldı; boşsa takas denetimi "bilinmiyor" der ve satış durur |

## Kararlar ve emin olunmayanlar

⚠ işaretliler belgelere de "(öneriyle kaydedildi — ⚠)" diye yazıldı.

1. **⚠ Satıcının takas engeli P2P'nin denetimiyle, P2P kuyruğunun hakkından sorulur** (sonuç temizse 24 saatte en çok 3 örnek). 08 §11.2 yayını tek okuma sayar; ayrı yer ayrılsaydı okuma katmanı genişletilmeliydi. "Okunamadı" saklanmaz, dakikada 10 istek sınırı içinde yeniden sorulabilir.
2. **⚠ MK7 ürün satırı açar.** 07 "veri değiştirmez" diyordu; satır olmadan fiyat sıraya alınamıyor. Belge netleştirildi, satıcının kaydı değişmez.
3. **⚠ Aynı eşya istekte iki kez varsa hiçbiri yayınlanmaz** (`DUPLICATE_ITEM`); hangi fiyatın istendiği tahmin edilmez.
4. **⚠ Yarıda duran istek:** hiçbir eşya yayınlanmadıysa bütün istek hata alır; en az biri yayınlandıysa cevap 200'dür ve kalan satırların nedeni o engelin kodudur. `UNEXPECTED_ERROR` satır nedeni yenidir.
5. **⚠ Yöneticinin onayı, sonradan yapılan kaldırmayı kapsamaz**; düşük fiyatın onayı yüksek fiyata taşınmaz.
6. **⚠ Kabul ettiği ağ kapanmış ilan yeniden açılınca gizli açılır**, reddedilmez.
7. **Bozuk JSON ve sayı olarak yazılmış fiyat** platformun ortak 400 cevabını (ProblemDetails) alır, 07'nin zarfını değil; bütün uçlarda böyledir.
8. **`phase` hep boş, `stickers` hep boş liste:** Steam servisi taşımıyor (plan notu T186).
9. **Ödeme adresi kilit altında yeniden okunmaz.** Arada silinen ya da değişen adreste ilan yazılır ama yayın koşulu onu göstermez.
10. **Fiyat payı bellektedir**, koruduğu liste gibi; birden çok backend çalışırsa pay da liste de süreç başınadır.

## Bilinen sınırlar

- Steam fiyatının gecikmesi (`SteamPriceRateBelowLimit`) ve eksik envanter (`InventoryTotalAboveItems`) PR #463 ile çözüldü; kapanışta dala alındı.
- Steam hesabının açılış tarihi kayıtta boş olan satıcı (`SteamAccountCreatedAt`; girişte Steam vermediyse) 503 `STEAM_UNAVAILABLE` alır; P2P denetimiyle aynıdır, tarih sonraki girişte dolabilir.
- Fiyatı sonradan gelen ilanı T192 denetler; o güne kadar `PriceCheckedPrice` boş kalır.

## Gerçek Uç

- Gerçek uç: yok — dış istek atan kod değişmedi (okumalar T185–T188'in kodudur).

## Altyapı Değişiklikleri

- Migration: yok. Config/env: yok. Docker: yok. Yeni paket: yok.

## Mini güvenlik kontrolü

- Sır yok; ham SQL yok; girdi: sayfa başına en çok 100 kayıt, eşya numarası yalnız rakam, fiyat sınırlı uzunlukta.
- Yetki: dört uç da girişli ve yalnız çağıranın kendi kaydı; başkasının ilanı ile olmayan ilan aynı cevabı alır.
- Log: yayında çıkan beklenmeyen hatanın yalnız türü yazılır. EF'nin kendi uyarı logu benzersizlik ihlalinde eşya numarası yazabilir; hesap kilidi bu ihlali yayın yolunda erişilmez kılar.

## Commit & PR

- Dal: `task/T190-satisa-koyma`; taban `feature/pazar-yeri` `8e5de6d3`, sonra `cfa0ba76` (T209) ve kapanışta `9ae4bf13` (#463) dala alındı
- PR: #466 (`--base feature/pazar-yeri`)
- CI: yönetici izler

## Notlar

- Çalışma ağacı başlangıçta temizdi. Ana dalın son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`.
- Dış varsayım: yeni yok.
