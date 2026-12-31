# T190 — Satışa koyma ve yeniden açma

**Faz:** F10 (G6) | **Durum:** ⏳ Devam ediyor (yapım bitti, doğrulama bekliyor) | **Tarih:** 2026-12-31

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
| 1 | Geçişler tek sınıfta; her geçiş ve reddi testli | ✓ | `ListingTransitionsTests`; `No_Other_Class_Writes_The_Status` kaynak kodu tarar |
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
| MK6 | 5 dakikadan yeni kayıt varsa 0, yoksa 1; `refresh=true` 1 | 24 saatte bir kez, en çok 3 örnek |
| MK8 (100 eşyaya kadar) | 0 ya da 1 | Aynı kayıt; MK6'dan sonra 0 |
| MK12 (100 ilana kadar) | 0 ya da 1; bütün satırlar baştan reddedilirse 0 | Aynı |
| MK7 | 0 | 0 |

Olağan yol (sayfa → fiyatlar → yayın) toplam **1 envanter okuması**dır: `One_Read_Serves_The_Page_The_Prices_And_The_Publishing` (gerçek okuma katmanı ve gerçek Redis protokolü, yalnız Steam servisi sahte). Yer yoksa 503 `MARKET_BUSY`, kişisel sınır dolunca 429 `RATE_LIMIT_EXCEEDED`; ikisi de `Retry-After` taşır.

**Bakılan ürün listesi.** Liste 200'lük ve bütün satıcılar için ortaktır. Yalnız satılabilen ve fiyatı eksik ya da eski ürün, sorulduğu sırayla, satıcı başına 5 dakikada en çok **20** bildirilir. Gerekçe: on satıcı aynı anda sığar, iki büyük envanter listeyi dolduramaz; 20 ürün dakikada 10 istekle iki dakikada okunur. Test: `A_Big_Inventory_Takes_Its_Share…`, `Big_Inventories_Leave_Room_For_The_Other_Sellers`.

## Test Sonuçları

@@TESTS@@

## Bozma tablosu

Her satır tek başına bozuldu, ilgili testler koşuldu.

@@MUTS@@

## Değişen mevcut testler (O1)

**Mevcut hiçbir P2P testi değişmedi.** 02 §24.1'e yeni istisna gerekmedi. Değişenler pazar yerinin kendi testleridir:

| Dosya | Neden |
|---|---|
| `TwoChannelTestBase.cs` | Deneme yazıcısı `PublishAsync` silindi (plan notu T184) |
| `TwoChannelRaceTests.cs` | Gerçek yayın kodu; hesap kapatma ve kilitlenme testleri eklendi |
| `MarketReadTestBase.cs` | `POST` isteği yardımcısı |
| `MarketPrivacyContractTests.cs` | Dört yeni uç, log taraması |

## Kararlar ve emin olunmayanlar

⚠ işaretliler belgelere de "(öneriyle kaydedildi — ⚠)" diye yazıldı.

1. **⚠ Satıcının takas engeli P2P'nin denetimiyle, P2P kuyruğunun hakkından sorulur** (24 saatte en çok 3 örnek). 08 §11.2 yayını tek okuma sayar; ayrı yer ayrılsaydı okuma katmanı genişletilmeliydi. "Okunamadı" saklanmaz, dakikada 10 istek sınırı içinde yeniden sorulabilir.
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

- Steam fiyatının gecikmesi (`SteamPriceRateBelowLimit`) ve eksik envanter (`InventoryTotalAboveItems`) kapsam dışıydı; ikisi de backlog'da açık. MK7 bağlandığı için birincisi artık satıcının gördüğü bir gecikmedir.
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

- Dal: `task/T190-satisa-koyma`; taban `feature/pazar-yeri` `8e5de6d3`
- PR: @@PR@@
- CI: yönetici izler

## Notlar

- Çalışma ağacı başlangıçta temizdi. Ana dalın son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`.
- Dış varsayım: yeni yok.
