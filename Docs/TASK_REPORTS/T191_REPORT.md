# T191 — İlanları yönetme, "Satıştayım" ve ilan ömrü

**Faz:** F10 (G7) | **Durum:** ✓ Tamamlandı (doğrulama tur 1 PASS) | **Tarih:** 2026-12-31

---

## Yapılan İşler

- **Yedi uç.** MK9 fiyat (tek, toplu, önizleme), MK10 uzatma, MK11 kaldırma, MK13 satıcı paneli, MK14 ilanlarım, MK17 "satıştayım", MK18 gizlenen ilanları yeniden açma. Hepsi `Cache-Control: no-store`.
- **Yazmalar kilit altında.** Her değişiklik satıcının hesap kilidiyle başlar; pazar yerinin açık olması, askı ve ilanın hâli kilit altında yeniden sorulur. MK18'in Steam okuması kilitten ve veritabanı işleminden öncedir.
- **Neden listesi tek kuraldan.** Bir ilanın görünüp görünmediğine listeyi süzen kural (`IListingPublication`) karar verir; `HiddenReasons` onu açıklar. Panel ile yayın ayrı düşemez: bütün nedenleri dolaşan test ikisini her nedende karşılaştırır.
- **İlan ömrü işi** (`MarketplaceListingLifetimeJob`, saat başı): süresi dolanı kapatır, 3 gün kalanları satıcı başına tek olayda bildirir.
- **Gizlenme olayı:** gizli envanter, takas uygunluğunun düşmesi, askı ve ilk hesap işareti. Tek kapısı `ListingsHiddenNotices`; hesap koşulunun üç kaynağı `AccountConditionNotices`'ten geçer.
- **U3:** satıcı adresi değişince `marketListingsAffected`.

## Etkilenen Modüller / Dosyalar

| Dosya | Ne |
|---|---|
| `Skinora.Marketplace/Application/Selling/` `ListingPriceChanger`, `ListingKeeper`, `SellerAvailability`, `SellerPanelService`, `SellerVisibility`, `SellerPanelDtos` (yeni) | Yedi uç ve U3 sayısı |
| `…/Selling/SellerLock`, `SellerRowWriter`, `ListingReviewCheck` (yeni) | Kilit ve yeniden sorma; satır satır yazma; fiyat denetimi. Son ikisi `ListingPublisher`'dan çıkarıldı, davranış aynı |
| `…/Listings/MarketplaceListingLifetimeJob`, `ListingsHiddenNotices` (yeni) | Ömür işi; gizlenme olayı ve askı / işaret olaylarının tüketicisi |
| `…/Selling/SellerNetworks`, `SellerConditions`, `SellerEntry`; `…/SteamReads/SellerInventoryRefresh`; `…/Listings/ListingPublication` | Neden ayrıntıları, olay yayını, kapalı / askıda girilebilen uçlar, "başkasının en ucuzu" sorgusu |
| `Skinora.API` `MarketListingsController`, `UsersController`, `OutboxModule` | Uçlar, U3 alanı, `Skinora.Marketplace`'in MediatR taramasına girmesi |
| `Skinora.Shared` `IExternalNotificationReach`, `Skinora.Notifications` `ExternalNotificationReach`, `Skinora.Users` `IPayoutAddressListingImpact`, `WalletAddressDtos` | Modüller arası iki küçük soru; U3 alanı |

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Siparişi süren ilanda fiyat, uzatma, kaldırma ret; fiyat bitişi değiştirmez | ✓ | `Each_Row_Answers_For_Itself`, `Chosen_Listings_Say_Why_They_Were_Skipped`, `A_Listing_With_An_Order_Stays_And_Names_The_Order`, `A_New_Price_Is_On_Sale_At_Once_And_The_End_Does_Not_Move` |
| 2 | MK13 ve MK14 her nedeni ve rozeti taşır; nedenler birlikte döner | ✓ | `Every_Reason_Shows_Alone_And_Ends_By_Itself`, `Several_Reasons_Come_Together`, `Congestion_Is_The_Sellers_Only_When_It_Hides_Everything`, `Each_Listing_Is_In_One_List_With_Its_Own_Story` |
| 3 | "Satıştayım" kapalıyken görünmez, açılınca döner | ✓ | `The_Switch_Hides_Everything_And_Brings_It_Back` |
| 4 | MK18 yeniden okur, hâlâ gizliyse açmaz; cevapsızlık dönemi biter | ✓ | `An_Inventory_That_Can_Be_Read_Again_Opens`, `Anything_Else_Lifts_Nothing` (hâlâ gizli, okunamadı, envanter yok, sınır, yoğun), `Not_Answering_Is_Lifted_Without_Asking_Steam`, `A_Later_Private_Read_Is_Not_Overruled` |
| 5 | Kendiliğinden biten gizlenme iş çalışmadan kalkar | ✓ | `Every_Reason_Shows_Alone_And_Ends_By_Itself` (hiçbir iş koşmaz) |
| 6 | Ömür işi: satıcı başına tek bildirim, `EXPIRED`, iki kez zararsız | ✓ | `Each_Seller_Gets_One_Message`, `What_Has_Run_Out_Closes_And_Nothing_Else_Does`, `Two_Runs_At_Once_Send_One_Message`, `A_Run_That_Dies_Sends_The_Message_Neither_Never_Nor_Twice` |
| 7 | `MarketplaceListingsHiddenEvent` 05 §12.12 nedenlerinde | ✓ yazarı bugün var olan nedenlerde; **doğrulamada iki kenar hâl yanlış çıktı, kapanışta düzeltildi** (B2: dağıtılmadan konan ikinci işarette hiç bildirim yoktu, işaretliyken askı ya da takas kaybında iki bildirim vardı) | `Each_Reason_Is_Told_Once_In_Every_Order`, `The_First_Private_Read_Tells_The_Seller`, `Losing_The_Right_To_Trade_Is_Told_Once`, `A_Suspension_Tells_The_Seller_Once`, `Only_The_Flag_That_Hides_The_Listings_Tells_The_Seller`, `A_Suspension_Becomes_The_Sellers_Message`. Satıcı incelemesinin olayı T192'nin kodundan aynı kapıya bağlandı (B11). Cevapsızlık ve satış yasağı T194'te yazılır; damgayı yazan kod henüz yok, plana not düşüldü |
| 8 | U3 `marketListingsAffected`; ilanı olmayanda P2P cevabı aynı | ✓ | `A_New_Payout_Address_Names_The_Listings_It_Holds_Back`, `Without_Listings_The_Answer_Is_What_It_Was` (gövde bayt bayt; ilansız ve kapalı), `A_Fault_While_Counting_Is_Not_The_Address_Pages` |
| 9 | O2: fiyat değişikliği ile satın alma | ✓ | `A_Price_Change_And_A_Purchase_Never_Both_Succeed` (iki sıra), `Many_Price_Changes_And_Purchases_Leave_One_Winner`. Satın alma bugün `ListingTransitions.ReserveAsync`'tir; T193 gerçek "Satın al"a bağlar (plan notu) |
| 10 | Askıda MK9, MK10, MK11, MK17, MK18 403; MK13, MK14 çalışır | ✓ | `Each_Endpoint_Is_Served_To_Whom_It_Should_Be` (yedi uç; kapalı ve askıda, 0 yazma, 0 Steam isteği) |
| 11 | O1 (istisna 10), O3, O5, O7 | ✓ | Aşağıda |

- **O1:** değişen P2P testi yok. P2P'ye dokunan iki yer: U3 alanı (02 §24.1 istisna 10; yoksa yazılmaz) ve askı / işaret olaylarının ikinci tüketicisi (yalnız okur ve olay ekler, hatası içeride kalır: `A_Fault_Stays_Inside`).
- **O3:** 03, 05, 07, plan. **O5:** kapalıyken yalnız MK11, MK13, MK14; Steam'e gidilmez. **O7:** `MarketPrivacyContractTests` yedi uçla genişledi; SteamID ve takas adresi yok, `assetId` yalnız MK14'te.

**Yarışlar** (gerçek SQL Server; ikinci taraf ilk bakışını geçtikten sonra durdurulur):

| Yarış | Test | Sonuç |
|---|---|---|
| Fiyat – satın alma, iki sıra ve çok kopya | `A_Price_Change_And_A_Purchase_Never_Both_Succeed`, `Many_Price_Changes…` | Tek kazanan; alıcı görmediği fiyattan almaz |
| İki fiyat değişikliği | `The_Second_Price_Change_Does_Not_Overwrite_The_First` | İkincisi `PRICE_CHANGED` |
| Ömür işi – uzatma, ömür işi – fiyat | `The_Job_Closes_By_The_End_It_Finds_After_Waiting`, `A_Listing_The_Job_Has_Just_Closed_Stays_Closed`, `What_Was_Extended_In_Time_Is_Not_Announced` | Uzatılan kapanmaz, kapanan değişmez |
| Ömür işinin iki kopyası | `Two_Runs_At_Once_Send_One_Message` | Tek olay |
| "Satıştayım" aç / kapa | `The_Last_Turn_Of_The_Switch_Counts` | Son yazan geçerli, cevabı doğru |
| Kaldırma – yeniden açma | `Taking_Down_And_Opening_Again_Follow_Each_Other` | Sırayla, tek geçerli durum |
| Kilitten hemen önce kapanma / askı | `What_Changed_Before_The_Lock_Counts` | Hiçbir şey yazılmaz |

## Test Sonuçları

| Tür | Sonuç |
|---|---|
| Birim testleri (CI süzgeci, Release, bütün projeler; T220 alındıktan sonra) | ✓ 4190/4190 |
| `Skinora.Marketplace.Tests` entegrasyon, üç parça (gerçek SQL Server) | ✓ 632/632 (yeni sınıflar 106, Steam okuma / sayfa / yayın yarışı 112, kalanı 414) |
| Yeni sınıflar, yayın ve iki kanal yarışı; T220 alındıktan sonra | ✓ 219/219 |
| API: pazar yeri, askıya alma, cüzdan adresi sınıfları; T220 alındıktan sonra | ✓ 124/124 |
| API: outbox, iki kanal, hesap yaşam döngüsü, Redis'siz sunucu, istek sınırı, sözleşme (T220 alınmadan önce) | ✓ 163/163 |
| API: hesap işareti, çoklu hesap taraması, profil (T220 alınmadan önce) | 59 testin 58'i yeşil; düşen `SuspendUser_UnknownUser_Returns404` sunucuyu açarken eski bir test yarışına takıldı (backlog `ParallelTestHostsShareHangfireFilters` ⚪), son koşuda geçti |
| `dotnet format --verify-no-changes --severity error` | ✓ temiz |

Öteki entegrasyon testleri yerelde koşulmadı; CI koşar.

**Yolda düzeltilen test:** `Logs_Hold_Neither_The_Search_Text_Nor_A_SteamID` son koşuların birinde kırmızı oldu: aranan son "sınır aşıldı" satırı logda yoktu. Sızıntı değildi. Nedeni ölçülmedi, tahmin: süreçteki bütün test sunucuları tek kaydediciyi paylaşır ve kapanan bir sunucu onu susturur (testin eski notu da bunu yazıyordu); yeni uçlar testi uzatıp ihtimali artırdı. Test artık her koşunun logunda sızıntı arar, log yarıda kesildiyse en çok üç kez yeniden koşar. Kapanışta sınıf öteki test sunucularından ayrıldı (B5).

## Bozma tablosu

Bozmalar ayrı bir kopyada, birer birer açılarak koşuldu; çalışma ağacına dokunulmadı. 80 bozma, 80 kırmızı. Bozma kapalıyken aynı kopya yeşil. Yolda bulunan iki test açığı kapatıldı: `h08` (olay ulaşmadan kaldırılmış işaret) ilk koşuda yeşildi, `h13` (askıdaki hesaba konan işaret) hiç sınanmıyordu; ikisi de `Only_The_Flag_That_Hides_The_Listings_Tells_The_Seller`'a eklendi.

| # | Bozma | Kırmızı test |
|---|---|---|
| a01 | görülen fiyat sorulmaz (⚠) | `Each_Row_Answers_For_Itself` (+1) |
| a02 | hesaplanan fiyat önizlemesiz yazılır (⚠) | `Match_The_Cheapest_Shows_The_Price_Of_Somebody_Elses_Offer_That_Can_Be_Bought` |
| a03 | inceleme isteyen fiyat sorulmadan gider | `An_Approved_Price_Is_Not_Asked_Again_Below_It` (+3) |
| a04 | başkasının ilanına cevap verilir (GÜVENLİK) | `Each_Row_Answers_For_Itself` |
| a05 | önizleme yazar (⚠) | `A_Preview_Tells_What_Would_Happen` (+2) |
| a06 | zaten en ucuz olan da değişir | `Match_The_Cheapest_Shows_The_Price_Of_Somebody_Elses_Offer_That_Can_Be_Bought` |
| a07 | yüzde aşağı yuvarlanır | `By_Percent_Rounds_To_Two_Digits` |
| a08 | fiyat sınırları sorulmaz (⚠) | `Each_Row_Answers_For_Itself` |
| a09 | aynı ilan iki kez kabul edilir | `A_Broken_Request_Is_Refused_As_A_Whole` |
| a10 | fiyat düşerken uyuyan hesap kuralı işler | `The_Dormant_Account_Rule_Is_Asked_Only_When_The_Price_Rises` |
| a11 | fiyat artarken uyuyan hesap kuralı işlemez (⚠) | `The_Dormant_Account_Rule_Is_Asked_Only_When_The_Price_Rises` |
| a12 | yöneticinin onayı unutulur | `An_Approved_Price_Is_Not_Asked_Again_Below_It` |
| a13 | aynı fiyat değişmiş sayılır | `Each_Row_Answers_For_Itself` (+1) |
| a14 | satıcının kendi ilanı "başkasının en ucuzu" olur | `Each_Listing_Is_In_One_List_With_Its_Own_Story` (+1) |
| a15 | yazılamayan satır değişmiş görünür (⚠) | `A_Listing_The_Job_Has_Just_Closed_Stays_Closed` |
| b01 | hesap kilidi alınmaz (⚠) | `A_Price_Change_And_A_Purchase_Never_Both_Succeed` (+3) |
| b02 | kapanma kilit altında sorulmaz | `What_Changed_Before_The_Lock_Counts` |
| b03 | askı kilit altında sorulmaz (GÜVENLİK) | `What_Changed_Before_The_Lock_Counts` |
| c01 | bitiş 30 gün değil | `All_Listings_Get_Thirty_Days_From_Now_And_The_Notice_Starts_Over` (+1) |
| c02 | hiçbiri uzamadığı hâlde bitiş döner | `Chosen_Listings_Say_Why_They_Were_Skipped` |
| c03 | başkasının ilanı ele verilir (GÜVENLİK) | `Chosen_Listings_Say_Why_They_Were_Skipped` |
| c04 | kapalıyken kaldırılamaz | `A_Listing_Is_Taken_Down_Once_And_The_Second_Request_Hears_The_First_Reason` |
| c05 | siparişli ilanda sipariş söylenmez | `A_Listing_With_An_Order_Stays_And_Names_The_Order` |
| c06 | süresi dolan ilan satışta sayılır | `Chosen_Listings_Say_Why_They_Were_Skipped` |
| d01 | okumadan açılır (⚠) | `A_Later_Private_Read_Is_Not_Overruled` |
| d02 | daha yeni gizli okuma ezilir | `A_Later_Private_Read_Is_Not_Overruled` |
| d03 | hâlâ gizliyken açılır | `Anything_Else_Lifts_Nothing` |
| d04 | eski kayıtla yetinilir | `An_Inventory_That_Can_Be_Read_Again_Opens` |
| d05 | cevapsızlık kalkmaz | `Not_Answering_Is_Lifted_Without_Asking_Steam` |
| d06 | cevapsızlık dönemi bitmez | `Not_Answering_Is_Lifted_Without_Asking_Steam` |
| d07 | "satıştayım" kapanmaz | `The_Switch_Hides_Everything_And_Brings_It_Back` |
| d08 | gerekmezken Steam'e gidilir | `Not_Answering_Is_Lifted_Without_Asking_Steam` |
| e01 | cevapsızlık nedeni söylenmez | `Every_Reason_Shows_Alone_And_Ends_By_Itself` |
| e02 | biten satış yasağı sürer | `Every_Reason_Shows_Alone_And_Ends_By_Itself` |
| e03 | hesap işareti söylenmez | `Every_Reason_Shows_Alone_And_Ends_By_Itself` |
| e04 | Mobile Authenticator söylenmez | `Every_Reason_Shows_Alone_And_Ends_By_Itself` |
| e05 | tek ilanın yoğunluğu hepsinin sayılır | `Congestion_Is_The_Sellers_Only_When_It_Hides_Everything` |
| e06 | sipariş sayısı boş | `Every_Reason_Shows_Alone_And_Ends_By_Itself` |
| e07 | yasağın sonu boş | `Every_Reason_Shows_Alone_And_Ends_By_Itself` |
| e08 | adres bekleme nedeni yanlış | `Every_Reason_Shows_Alone_And_Ends_By_Itself` |
| f01 | başkasının ilanları listelenir (GÜVENLİK) | `Each_Listing_Is_In_One_List_With_Its_Own_Story` (+1) |
| f02 | gizli ilan değere girer | `The_Overview_Counts_What_The_Seller_Has` |
| f03 | süresi dolan hiçbir listede yok | `Each_Listing_Is_In_One_List_With_Its_Own_Story` |
| f04 | açık ikizi varken yeniden açılabilir | `Each_Listing_Is_In_One_List_With_Its_Own_Story` |
| f05 | kalıcı kapanan yeniden açılabilir görünür | `Each_Listing_Is_In_One_List_With_Its_Own_Story` |
| f06 | her işlem mutabakat bekler | `The_Overview_Counts_What_The_Seller_Has` |
| f07 | siparişli ilan listede yok | `Each_Listing_Is_In_One_List_With_Its_Own_Story` |
| f08 | pahalı ilan en ucuz görünür | `A_Dearer_Offer_Is_Not_The_Cheapest` |
| f09 | P2P satışı pazar yeri tutarına girer | `The_Overview_Counts_What_The_Seller_Has` |
| g01 | kapalıyken sayı döner (O1) | `A_New_Payout_Address_Counts_The_Listings_It_Holds_Back` |
| g02 | ilanı olmayana 0 döner (O1) | `A_New_Payout_Address_Counts_The_Listings_It_Holds_Back` |
| g03 | öteki ağın ilanı sayılır | `A_New_Payout_Address_Counts_The_Listings_It_Holds_Back` |
| g04 | beklemesi biten adres sayılır | `A_New_Payout_Address_Counts_The_Listings_It_Holds_Back` |
| h01 | her gizli okuma bildirir | `The_First_Private_Read_Tells_The_Seller` |
| h02 | gizli envanter bildirilmez | `The_First_Private_Read_Tells_The_Seller` |
| h03 | takas hakkı kaybı bildirilmez | `Losing_The_Right_To_Trade_Is_Told_Once` |
| h04 | zaten uygun olmayana yeniden bildirilir | `Losing_The_Right_To_Trade_Is_Told_Once` |
| h05 | kapalıyken bildirilir | `Nothing_Hidden_Nothing_Said` |
| h06 | satışta ilanı olmayana bildirilir | `Nothing_Hidden_Nothing_Said` |
| h07 | kalkmış askı bildirilir | `A_Suspension_Tells_The_Seller_Once` |
| h08 | kaldırılmış işaret bildirilir | `Only_The_Flag_That_Hides_The_Listings_Tells_The_Seller` (+1) |
| h09 | işlem işareti hesap işareti sayılır | `Only_The_Flag_That_Hides_The_Listings_Tells_The_Seller` (+1) |
| h10 | aynı olay iki kez işlenir | `A_Suspension_Tells_The_Seller_Once` |
| h11 | hata P2P'nin bildirimini durdurur (O1) | `A_Fault_Stays_Inside` |
| h12 | ikinci işaret yeniden bildirilir | `Only_The_Flag_That_Hides_The_Listings_Tells_The_Seller` (+1) |
| h13 | askıdaki hesaba işaret bildirilir | `Only_The_Flag_That_Hides_The_Listings_Tells_The_Seller` (+1) |
| j01 | damgalı ilan yeniden bildirilir | `Two_Runs_At_Once_Send_One_Message` |
| j02 | kapalıyken bildirilir | `Nobody_Is_Told_To_Extend_What_Cannot_Be_Extended` |
| j03 | askıdaki satıcıya bildirilir | `Nobody_Is_Told_To_Extend_What_Cannot_Be_Extended` |
| j04 | ilk hatada tur biter | `A_Fault_Of_One_Does_Not_Stop_The_Others` |
| j05 | yalnız ilk parça işlenir | `More_Than_One_Batch_Is_Closed_In_One_Run` |
| j06 | bildirim kilitsiz yazılır | `What_Was_Extended_In_Time_Is_Not_Announced` |
| j07 | uzatılan ilan kapanır | `The_Job_Closes_By_The_End_It_Finds_After_Waiting` |
| j08 | süresi dolan kapanmaz | `What_Has_Run_Out_Closes_And_Nothing_Else_Does` |
| j09 | uzatmada damga silinmez | `An_Extended_Listing_Is_Announced_Again_At_Its_New_End` |
| j10 | damga ile olay ayrı işlemde | `A_Run_That_Dies_Sends_The_Message_Neither_Never_Nor_Twice` |
| k01 | askıdaki satıcı yazar (GÜVENLİK) | `Each_Endpoint_Is_Served_To_Whom_It_Should_Be` |
| k02 | kapalıyken yazılır (O5) | `Each_Endpoint_Is_Served_To_Whom_It_Should_Be` |
| k03 | askıda panel açılmaz | `Each_Endpoint_Is_Served_To_Whom_It_Should_Be` |
| k04 | U3 alanı hep yazılır (O1) | `Without_Listings_The_Answer_Is_What_It_Was` |

## Değişen mevcut testler (O1)

**Mevcut hiçbir P2P testi değişmedi.** Değişenler pazar yerinin kendi testleridir:

| Dosya | Neden |
|---|---|
| `SellingTestBase.cs`, `PublishRaceTests.cs` | `BeforeCommit` yardımcısı ortak tabana taşındı |
| `MarketReadTestBase.cs` | Her yöntemle istek ve yeniden giriş belirteci gönderen yardımcı; sunucuyu yeniden başlatma |
| `MarketPrivacyContractTests.cs` | Yedi yeni uç; başkasının paneli testi; log testi yarıda kesilen logu yeniden dener |
| `SellerVolumeRuleTests.cs` (T192) | İki teste satışta bir ilan eklendi: gizlenme olayı ilanı olmayana gitmez (B11) |
| `MarketSellingAnswerTests.cs` | `LISTING_NOT_FOUND` 404, `LISTING_HAS_ORDER` 409 |

## Kararlar ve emin olunmayanlar

⚠ işaretliler belgelere de "(öneriyle kaydedildi — ⚠)" diye yazıldı.

1. **⚠ Mobile Authenticator kapanınca bildirim gitmez.** Bilgi yalnız kullanıcının kendi isteğinde yenilenir; neden panelde görünür.
2. **⚠ "Satıcı başına tek bildirim" bir tur içindir.** Farklı saatlerde 3 gün penceresine giren ilanlar ayrı bildirimle söylenir; ilan başına yine tek bildirimdir. Günde bir toplamak istenirse ayrı karar gerekir.
3. **⚠ Kapalıyken ve askıdayken ömür bildirimi gitmez**, damga da yazılmaz; süre dolmadan engel kalkarsa gider. Süresi dolan ilan kapalıyken de kapanır.
4. **⚠ MK9:** önizlemesiz istek yalnız `SET` alır; nedenlerin sırası 07'de.
5. **⚠ MK13 `listedValue`** yalnız görünen ilanları toplar; `awaitingSettlementTotal` brüttür ve yalnız mutabakatı **bitmemiş** satışları toplar. İlk hâli mutabakatı bitmiş, ödeme sırasındaki satışları da topluyordu (doğrulama B1); kapanışta düzeltildi.
6. **⚠ `ITEM_IN_SALE`** yedek nedendir; bugün hiçbir akış ilanı bu hâlde bırakmaz.
7. **⚠ U3:** ilanı olmayanda, kapalıyken, sayı okunamazsa ya da 2 saniyede gelmezse alan hiç yazılmaz. İlk kez adres giren kullanıcıda bekleme süresi olmadığı için sayı 0'dır (P2P'nin bugünkü kuralı).
8. **⚠ MK18 eksik olabilen listeyle de açar:** soru "envanter gizli mi"dir ve cevabı alınmıştır.
9. **⚠ Ayrı nedenler ayrı bildirilir.** "Bir kez" kuralı neden başınadır: işaret, askı ve takas kaybı tek nedendir; gizli envanter ayrı nedendir ve askı sırasında da bildirilir. Susturulsaydı askı kalkınca ilanlar gizli kalır, satıcı envanterini açması gerektiğini hiç duymazdı.
10. **⚠ Siparişi süren ilanda yönetici notu** görünür, `closeReason` boştur (07 §13.6; T212'ye not).
11. **Belge düzeltmesi:** 07 §13.3, MK14'ün Steam fiyatı taşıdığını yazıyordu; MK14'ün kendi örneğinde böyle bir alan yok. Alan eklenmedi, cümle düzeltildi.

## Bilinen sınırlar

- "Takas edemez" kaydını yalnız satıcının kendi isteği tazeler (backlog `StaleTradeEligibilityHidesListings` 🟡).
- Bildirim tüketimi yarıda hata verirse aynı bildirim ikinci kez yazılabilir; bilinen satır `NotificationRetryDuplicatesRow` 🟡, P2P'de de var.

## Doğrulama

| Alan | Sonuç |
|---|---|
| Doğrulama durumu | ✓ PASS, tur 1 (2026-12-31, `41cf3742`) |
| Bulgular | S1 × 2, S4 × 10; para ya da güvenlik kaybı yok |

| Bulgu | Ne yapıldı | Kanıt |
|---|---|---|
| B1. Kesinleşmeyi bekleyen tutar, kesinleşmiş satışları da topluyordu | `SettlementVerifiedAt` boş olan satışlar toplanır | `Only_A_Sale_Not_Settled_Yet_Is_Waiting_For_It` (önce kırmızı: 430.00 / 310.00) |
| B2. Hesap koşulu bildirimi iki hâlde "bir kez" değildi | Bildirimi yalnız o an sürenlerin en erken başlayanı çıkarır; geç dağıtım sonucu değiştirmez | `Each_Reason_Is_Told_Once_In_Every_Order`: 21 ikili sıra × hemen / geç dağıtım, her birinde üç adım (önce kırmızı) |
| B3, B8, B9 | 07 §13.6, 05 §12.9, plan T212 | Belge |
| B4 | Backlog `LifetimeJobStartsOverAfterErrors` ⚪; 05 §12.8'in "sonraki tur sürdürür" cümlesi düzeltildi | §16 |
| B5. Log testi ortadan susan logu bütün sayıyordu | Yedi panel isteğinin üç turdaki bütün satırları aranır. Bu tek başına yetmedi (bozma 70 altı koşunun ikisinde yeşil kaldı), çünkü kaydedici süreçteki bütün test sunucularının ortağıdır; sınıf artık öteki test sunucuları yokken koşar, log eksikse en çok üç kez dener | Bozma 70, üç sınıfla birlikte altı koşu: altısı da gerçek sızıntıyla kırmızı |
| B6. Yakalanmayan bozmalar | a, b, d, e, f, g için test; c (35, hata sayacının sıfırlanması) atlandı: beş hata ile araya giren başarıyı kurmak ayrı bir düzenek ister, davranış yalnız turun erken bitmesidir | `Opening_Again_Leaves_The_Switch_Off`, `A_Later_Message_Counts_The_Listings_Of_The_Earlier_One`, `Open_Orders_Are_Those_Bought_Too`, `The_Host_Runs_The_Job_And_Listens`, `The_Sellers_Panel_Uses_These_Groups` |
| B7. `canReopen` fazla iyimserdi | Eşyanın süren işlemi ya da bekleyen siparişi varken `false` | `What_Is_Being_Sold_Privately_Cannot_Be_Opened_Again` (önce kırmızı; MK12 ile karşılaştırır) |
| B10. U3 kilit bekleyebiliyordu | Sayı en çok 2 saniye beklenir (⚠) | `A_Count_That_Takes_Too_Long_Is_Left_Out` (önce kırmızı: 31 s) |
| B11. T192 ile kesişme | Satıcı incelemesinin olayı `ListingsHiddenNotices.AnnounceAsync`'ten, incelemeyi yazan işlemde çıkar; satışta ilanı olmayana ve pazar yeri kapalıyken çıkmaz, inceleme yine açılır. İnceleme ayrı nedendir | `Each_Reason_Is_Told_Once_In_Every_Order` (inceleme eklendi), `Without_Anything_On_Sale_Only_The_Review_Is_Written` |
| B12 | Backlog `StaleTradeEligibilityHidesListings` 🟡 (yapımda açılmıştı) | — |

**Kapanış bozmaları:** 21 bozma, hepsi kırmızı: B1, B2 (6), B7, B10 (2), B11 (4) ve doğrulamada yeşil kalanlardan 29, 32, 59, 70, 75, 77, 78. Bozma 70 altı kez koşuldu. Betik her bozmayı çalışma ağacında tek tek açıp geri aldı.

**Kapanış testleri** (T192 alındıktan sonra): birim 4197/4197 (CI süzgeci, Release); `Skinora.Marketplace.Tests` entegrasyon 590/590 (panel, anahtar, fiyat, uzatma, ömür işi, yarış, yayın, inceleme ve karar sınıfları); `Skinora.API.Tests` pazar yeri 106/106 (gizlilik dahil), adı `Wallet` geçen sınıflar 136/136; `dotnet format` temiz. Kalan entegrasyon testleri yerelde koşulmadı, CI koşar.

## Gerçek Uç

- Gerçek uç: yok — dış istek atan kod değişmedi (MK18, T186'nın okumasını çağırır).

## Altyapı Değişiklikleri

- Migration: yok. Config/env: yok. Docker: yok. Yeni paket: yok. Yeni yinelenen iş: `marketplace-listing-lifetime` (saatlik).

## Mini güvenlik kontrolü

- Sır yok; ham SQL yok; girdi: istek başına en çok 100 kayıt, numara ve fiyat biçimi denetlenir.
- Yetki: yedi uç da girişli ve yalnız çağıranın kendi kaydı; başkasının ilanı ile olmayan ilan aynı cevabı alır.
- Log: beklenmeyen hatanın yalnız türü yazılır.

## Commit & PR

- Dal: `task/T191-ilan-yonetimi`; taban `feature/pazar-yeri` `eb6f5f3f`, sonra `fd711872` (T220), `1051819f` (#468: belge ve fiyat testi) ve `653c6327` (T192) dala alındı
- PR: #469 (`--base feature/pazar-yeri`)
- CI: yönetici izler

## Notlar

- Çalışma ağacı başlangıçta temizdi. Ana dalın son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`.
- Dış varsayım: yeni yok.
- T192 önce birleşti. Onun kodunda değişen tek yer `SellerVolumeRule`'un gizlenme olayıdır (B11); iki testine satışta bir ilan eklendi, çünkü olay artık ilanı olmayana gitmez.
