# T189 — Yayın koşulu, liste, ürün ve satıcı uçları; istek sınırı grupları ve adres/`Referer` logunun temizliği (⚠ GÜVENLİK)

**Faz:** F10 | **Durum:** ✓ Tamamlandı (doğrulama tur 1 PASS) | **Tarih:** 2026-12-29

---

## Doğrulama — tur 1: ✓ PASS (2026-12-29)

Bağımsız doğrulama `2b354aa9` üstünde yapıldı. 14 kriterin 14'ü ✓; S1–S3 yok, yedi S4. 43 bozmanın 42'si kırmızı, biri yeşil (B4). CI `52568033142` yeşil.

| # | Bulgu | Yapılan |
|---|---|---|
| B1 (⚠ GÜVENLİK) | Ad süzgeci başka işaretlerle atlatılıyordu | Arama, benzer karakterleri asıllarına çevrilmiş kopyada yapılır (`LookalikeText`); rakam arasındaki harf ve rakam olmayan her karakter yok sayılır; art arda nokta, nokta yerine geçen işaretler ve ` dot ` kapsandı. Rapordaki 13 örneğin hepsi testte. Kalıplar geri izlemeyen motorda koşar. Kural 07 §13.2'de |
| B2 | Aynı anda gelen aynı istek tek sorguya inmiyor | Backlog `MarketReadStampede` 🟡; plan T207 (1a) |
| B3 | Eksik alanlı önbellek değeri olduğu gibi dönüyordu | Anahtarda sürüm (`v1`); eksik ya da `null` alanlı değer kullanılmaz, veritabanından okunur |
| B4 | Önbelleğin 250 ms sınırı testsizdi | `A_Redis_That_Never_Answers_Does_Not_Hold_The_Request` |
| B5 | 07'de iki seçimin ⚠ işareti yoktu | Girişlide ülkeye yeniden bakılmaması (§13.1) ve IPv6 /64 (§2.9) işaretlendi |
| B6 | U5'in eski sınırı "60" yazılmıştı | 30 olarak düzeltildi |
| B7 | İkiden çok ondalıklı fiyat ürün sayfasını düşürür | Plan T190 (4a) |

**Kapanış bozmaları** (ad süzgeci 114, uçlar 16 test):

| # | Bozma | Kırmızı |
|---|---|---|
| K1 | Rakam arasında yalnız eski işaret listesi | 5 |
| K2 | Harf sayılan işaretler (`ʼ`) aramayı kesiyor | 1 |
| K3 | 0 ve 1 yerine yazılan harfler rakam sayılmıyor | 2 |
| K4 | Benzer karakterler hiç çevrilmiyor | 19 |
| K5 | Aksan kalıyor | 1 |
| K6 | İki nokta benzerleri | 1 |
| K7 | Eğik çizgi benzerleri | 2 |
| K8 | Art arda nokta | 4 |
| K9 | Virgül | 1 |
| K10 | `‧` | 1 |
| K11 | `dot` / `nokta` sözcüğü | 7 |
| K12 | Orta noktada boşluğa izin ("Ali • Veli" siliniyor) | 2 |
| K13 | `STEAM_` biçiminde ayraç aranmıyor ("Steam 2024" siliniyor) | 1 |
| K14 | Yinelenen iki nokta | 1 |
| K15 | Geri izleyen motor | 1 |
| K16 | Önbellek okumasında bekleme sınırı yok | 1 |
| K17 | Anahtarda sürüm yok | 1 |
| K18 | Eksik alan kabul ediliyor | 1 |
| K19 | `null` alan kabul ediliyor | 1 |

K15 ilk koşuda yeşildi; testte yavaşlatan ad yoktu. `1-dot-1-dot-…` eklendi, yeniden koşuldu.

**Süre.** Rastgele 60.000 ad (140 parçaya kadar) süzüldü: çağrı başına ortalama 0,1 ms, en uzun 24 ms; süzgeç kendi sonucunu hiç değiştirmedi. Geçici ölçüm testi silindi.

**Kapanış testleri:** birim (CI süzgeci, Release) 3809/3809; `Skinora.Marketplace.Tests` 295/295; API pazar yeri ve istek sınırı grupları 36/36; `dotnet format` temiz. API koşusunun ilkinde iki test (`No_Answer_May_Be_Kept_On_The_Way`, `No_Answer_Leads_To_The_Sellers_Steam_Account`) düştü; hata metni kaydedilmedi, nedeni kesin değil. Aynı anda başka görevlerin testleri ve biçim denetimi koşuyordu; sonraki iki koşu değişiklik olmadan yeşil.

**Bilinen sınırlar.** Araya boşluk konmadan yazılan virgül nokta sayıldığı için `Ali,Veli`; ayrıca `Ali... Veli` ve `Red Dot Sight` gibi adlar boşalır (07 §13.2'de yazılı ⚠). `skinsitedotcom`, sözcükle yazılmış rakam ve listede olmayan alfabelerin benzer harfleri yakalanmaz.

## Süre ve sorgu planı (kriter 7)

LocalDB, bu bilgisayar; 500 satıcı, 1.500 ürün, 10.000 ilan, 10.000 işlem. Süreler milisaniye, önbelleksiz.

| İstek | İlk | Ortanca | En uzun |
|---|---|---|---|
| Süzgeçsiz liste | 682 | 150 | 188 |
| En yeniler önce | 201 | 142 | 163 |
| 50. sayfa | 153 | 131 | 139 |
| Bütün süzgeçler | 281 | 131 | 226 |
| Arama: sonuç yok | 168 | 14 | 17 |
| Arama: tek eşya | 134 | 25 | 27 |
| Arama: bir silah (300 ürün) | 222 | 129 | 143 |
| Ürün sayfası | 329 | 10 | 14 |
| Satıcı sayfası | 160 | 9 | 12 |

**Ad aramasının planı.** Arama metni yalnız `MarketplaceProducts`'ta aranır (`UQ_MarketplaceProducts_MarketHashName`). İlan tablosuna `IX_MarketplaceListings_ProductId_Price_Active` ve birincil anahtarla seek yapılır, taranmaz. İşlem tablosu da seek. Taranan yalnız küçük tablolar: `Users` ve `UserWalletAddresses` (500'er satır), boş `MarketplaceOrders` ve `FraudFlags`. Gerçek veride son dördünün planı farklı olabilir; ölçülmedi.

- `LIKE '%metin%'` planda "seek" görünür ama ürün adı indeksinin tamamı okunur. Ürün sayısı ilan sayısından çok daha yavaş büyür.
- Süzgeçsiz listede yayındaki bütün ilanlar gruplanır; süre ilan sayısıyla artar. Girişsiz cevabın 15 saniyelik önbelleği ve kişi/IP başına 60/dk sınırı yükü tutar.
- İlk yazılan ifadede ortanca 260–285 ms'ydi; ağ koşulu tek alt sorguya indirilince 150 ms oldu.
- **Eksik indeks yok, veritabanı geçişi yok.**

`MarketplaceListPlanTests.Ten_Thousand_Listings` planı CI'da da denetler (ilan tablosunda tarama kırmızıdır; işlem sayısı CI süresi için 2.000).

## Yapılan İşler

- **Yayın koşulu.** Tek ifade: `ListingPublication.PublishedListings(...)`; liste, ürün ve satıcı uçları yalnız onu okur.
- **Uçlar.** MK1 durum, MK2 liste, MK3 ürün, MK4 satıcı (07 §13.4). Ayarlar okunurken sınıra çekilir; okunamayan anahtar "kapalı" sayılır (06 §9.7).
- **Gizlilik.** Satıcı adı sunucuda süzülür (`SellerDisplayName`). Dışarıya yalnız `PublicId` ve ilan kimliği gider; ikisi de rastgeledir.
- **Önbellek.** Yalnız girişsiz cevap, 15 saniye, Redis'te; anahtar uç ve çözümlenmiş sorgudan oluşur. Sıra: açık mı → ülke → önbellek.
- **İstek sınırı.** `market-read`, `market-steam`, `public-profile` grupları. Redis cevap vermezse yeni gruplar bellekte sayar. U5 `public-profile` grubunda.
- **nginx.** Bütün yollarda adres ve `Referer` ilk `?` ya da `#`'te kesilir. İstek hataları nginx'in hata loguna yazılmaz (o logun biçimi değiştirilemez, adresi tam yazar); aynı bilgi erişim logunda (durum kodu, arka sunucu, süre).

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Tek ifade; her koşul için gizleyen ve geri getiren test | ✓ | `ListingPublicationTests` (13) |
| 2 | Süzgeç, arama, sıralama, sayfalama, gruplama | ✓ | `MarketplaceBrowseServiceTests` (20), `ProductListQueryTests` |
| 3 | Gizlilik sözleşmesi | ✓ | `MarketPrivacyContractTests` (4): gövde, başlık ve hatalarda SteamID, `steamcommunity.com`, `assetId`, iç kullanıcı kimliği, avatar |
| 4 | Süzülmüş ad; iki kanalın satışı, alım yok | ✓ | `SellerDisplayNameTests`; `Completed_Sales_Of_Both_Channels_Are_Shown_And_Purchases_Are_Not` |
| 5 | Alıcıya Steam fiyatı yok | ✓ | `Answers_Have_Exactly_The_Documented_Fields` |
| 6 | 15 saniye önbellek; Redis'siz çalışır | ✓ | `An_Anonymous_Answer_Is_Kept_For_15_Seconds`, `Without_Redis_Every_Answer_Comes_From_The_Database` |
| 7 | Süre, plan, ölçüm | ✓ | Yukarıda; `The_Time_Of_Each_Query_Is_Published` |
| 8 | Üç sınır grubu | ✓ | `MarketRateLimitPolicyTests` (16). `market-steam`'i kullanan uç henüz yok |
| 9 | U5: 10/IP, 30/kişi; cevap aynı | ✓ | `Profile_Page_Allows_10_Reads_To_A_Visitor_And_30_To_A_Person`; mevcut U5 testleri değişmeden yeşil |
| 10 | nginx logları | ✓ | `scripts/nginx/edge-log.test.mjs`. Yerelde yalnız ayar dosyasını okuyan 2 testi koştu (Docker kapalı); gerçek nginx bölümü CI koşusu `52568033142`'de yeşil (9 test, atlanan yok). Uygulama logu: `Logs_Hold_Neither_The_Search_Text_Nor_A_SteamID` |
| 11 | 429 ve `Retry-After` | ✓ | `Visitors_Get_60_Reads_A_Minute_Per_Address_Whatever_They_Send` |
| 12 | Yasaklı ülke | ✓ ⚠ | `A_Visitor_From_A_Banned_Country_Gets_Nothing_Stored_Or_Fresh`; cevap `403 GEO_BLOCKED` (öneri) |
| 13 | Askıdaki oturum | ✓ | `A_Suspended_Or_Not_Yet_Accepted_Account_Can_Browse` |
| 14 | O1, O3, O5, O7 | ✓ | Aşağıda; 02, 05, 07, plan ve runbook güncellendi; kapalıyken `Closed_Marketplace_Only_Says_That_It_Is_Closed` |

**İstemcinin IP'si.** nginx `CF-Connecting-IP`'yi yalnız güvenilen vekilden okur, backend tek vekil adımına güvenir. İstemcinin yazdığı başlık sayacı değiştirmez (`Visitors_Get_60_...`, `Without_The_Proxy_The_Address_Header_Is_Ignored`); ülke başlığı da aynı (`Only_The_Proxy_Can_Name_The_Country`).

**Satıcı yok / kısıtlı.** Silinmiş, kapalı, bilinmeyen ve hiç ilan açmamış satıcı: aynı `404`. Askıda, yasaklı, incelemede, işaretli ya da satışı kapalı satıcı: hepsi `200` ve boş ilan listesi, aralarında ayrım yok (07 §13.4).

## Test Sonuçları

| Koşu | Sonuç |
|---|---|
| Birim, bütün çözüm (CI "3. Unit test" süzgeci, Release) | 3762/3764; düşen iki test Notifications'ta, aşağıda |
| `Skinora.Marketplace.Tests` tamamı (LocalDB) | ✓ 250/250 |
| `Skinora.API.Tests`: pazar yeri hariç tamamı (LocalDB) | ✓ 2129/2129 (son kod değişikliğinden sonra yalnız test ve satır sonu değişti) |
| `Skinora.API.Tests`: pazar yeri uçları ve istek sınırı testleri | ✓ 55/55 |
| Entegrasyon: Fraud 82, Platform 77, Auth 41 | ✓ 200/200 |
| `dotnet format --verify-no-changes --severity error` | temiz |
| `scripts/nginx/edge-log.test.mjs` | ✓ 2/2 ayar testi; **gerçek nginx bölümü yerelde koşmadı** (Docker kapalı), CI'da koşar |

**Bir kez düşenler, hepsi yük altındaki LocalDB zaman aşımı** (aynı anda başka görevlerin testleri de koşuyordu; hata "Execution Timeout Expired"):

- Notifications'ta iki birim testi (`SendAsync_Transient429_...`, `SendAsync_NoCacheEntry_...`): proje tek başına yeniden koşuldu, 271/271.
- Pazar yerinde dokuz test, veritabanı kurulurken: yeniden koşularda yeşil.

Yerelde koşulmayan: `Skinora.Transactions.Tests` entegrasyonu (orada yalnız yeni bir arayüz dosyası var) ve Docker isteyenler; CI'da koşar.

## Bozma tablosu

Her bozma tek tek uygulandı, ilgili test koşuldu, dosya geri alındı. **74 bozmanın 74'ü kırmızı.** İlk koşuda beşi yakalanmamıştı (P23, S3, S4, N2, R7): testlerde boşluk vardı, kod doğruydu. Testler tamamlandı, beşi yeniden koşuldu; tabloda son sonuç var. X1–X4 yalnız ayar dosyasını okuyan testle ölçüldü, gerçek nginx'le değil.

| # | Bozma | Kırmızı / koşulan |
|---|---|---|
| P1 | pazar yeri açık mı | 1 / 11 |
| P2 | durum ACTIVE | 1 / 11 |
| P3 | bitiş zamanı | 1 / 11 |
| P4 | satışta anahtarı | 1 / 11 |
| P5 | cevapsızlık | 1 / 11 |
| P6 | gizli envanter | 1 / 11 |
| P7 | satış yasağı | 1 / 11 |
| P8 | satıcı incelemesi | 1 / 11 |
| P9 | takas uygunluğu | 1 / 11 |
| P10 | mobil doğrulayıcı | 1 / 11 |
| P11 | askı | 1 / 11 |
| P12 | kapalı hesap | 1 / 11 |
| P13 | hesap işareti | 1 / 11 |
| P14 | sipariş sınırı bir fazla | 8 / 11 |
| P15 | sınır P2P işlemlerini de sayıyor | 1 / 11 |
| P16 | yeni hesap sınırı | 1 / 11 |
| P17 | eşya başka satışta | 1 / 11 |
| P18 | eşya onay bekleyen siparişte | 1 / 11 |
| P19 | satılabilir ağ | 2 / 11 |
| P20 | adresin bekleme süresi | 1 / 11 |
| P21 | adres türü | 1 / 11 |
| P22 | adresin ağı | 1 / 11 |
| P23 | Ethereum alt tutarı | 1 / 13 |
| P24 | TRON alt tutarı | 1 / 11 |
| P25 | ağ kapıları | 2 / 13 |
| P26 | işaret denetiminde reddedilmiş de sayılıyor | 2 / 13 |
| S1 | arama metninde joker kaçışı yok | 1 / 20 |
| S2 | aramada yalnız ilk sözcük | 1 / 20 |
| S3 | puan süzgecinde puansız da geliyor | 1 / 20 |
| S4 | onay süresinde örnek sayısı bakılmıyor | 1 / 20 |
| S5 | ağ süzgeci | 1 / 20 |
| S6 | puansızlar önde | 1 / 20 |
| S7 | puan sırası ters | 1 / 20 |
| S8 | eski ilan önce değil | 1 / 20 |
| S9 | kapalı hesap profil sayfasında | 1 / 20 |
| S10 | hiç ilan açmamış satıcı bulunuyor | 1 / 20 |
| S11 | aşınma sayıları süzgeci de uyguluyor | 1 / 20 |
| S12 | en pahalı ağ seçiliyor | 1 / 20 |
| S13 | üyelik günü de veriliyor | 1 / 20 |
| N1 | ad: Unicode düzeltmesi yok | 1 / 67 |
| N2 | ad: tek tur süzme | 2 / 69 |
| N3 | ad: görünmez karakter kalıyor | 3 / 67 |
| N4 | ad: SteamID kalıbı yok | 4 / 67 |
| N5 | ad: alan adı kalıbı yok | 16 / 67 |
| N6 | ad: arkadaş kodu yok | 3 / 67 |
| Q1 | sayfa üst sınırı yok | 2 / 46 |
| Q2 | arama uzunluğu sınırsız | 1 / 46 |
| Q3 | OTHER kabul ediliyor | 1 / 46 |
| A1 | açık mı denetimi yok | 1 / 14 |
| A2 | ülke denetimi yok | 1 / 14 |
| A3 | girişli istek de önbelleği kullanıyor | 1 / 14 |
| A4 | no-store yok | 1 / 14 |
| A5 | önbellek anahtarında sorgu yok | 1 / 14 |
| A6 | önbellek süresi 60 saniye | 1 / 14 |
| A7 | Redis okuma hatası yakalanmıyor | 1 / 14 |
| A8 | Redis yazma hatası yakalanmıyor | 1 / 14 |
| A9 | U5 eski grupta | 1 / 14 |
| A10 | yedek sayaç yok | 5 / 30 |
| G1 | ham ad dönüyor | 1 / 4 |
| G2 | satıcı kimliği UserId | 1 / 4 |
| G3 | hata parametrenin değerini yazıyor | 1 / 4 |
| G4 | sınır aşımı logu sorguyu da yazıyor | 1 / 4 |
| R1 | girişli sınırı yok | 2 / 16 |
| R2 | IPv6 tek adresle sayılıyor | 2 / 16 |
| R3 | IPv4 eşlemesi çözülmüyor | 1 / 16 |
| R4 | market-read IP ile sayılıyor | 1 / 16 |
| R5 | market-steam sınırı 100 | 2 / 16 |
| R6 | depo her istekte yeniden deneniyor | 2 / 16 |
| R7 | cevap vermeyen depo bekleniyor | 1 / 16 |
| R8 | biten sayaçlar atılmıyor | 1 / 16 |
| X1 | nginx: adres sorgusuyla yazılıyor | 1 / 2 |
| X2 | nginx: `Referer` sorgusuyla yazılıyor | 1 / 2 |
| X3 | nginx: istek hataları hata loguna yazılıyor | 1 / 2 |
| X4 | nginx: erişim logu yerleşik biçimle | 1 / 2 |

## Değişen mevcut testler (O1)

- **Mevcut hiçbir P2P testi değişmedi.** 02 §24.1 istisna 11 kullanıldı: yalnız U5'in sınırı (30/dk/IP yerine 10/dk/IP, girişlide 30/dk/kişi).
- Yalnız hazırlık: `Skinora.Marketplace.Tests`'in `TestAssemblyModuleInitializer`'ına ve proje dosyasına Fraud modülü, `Skinora.API.Tests.csproj`'a ortak veri hazırlama dosyası eklendi.

## Yapım sırasında bulunup düzeltilenler

1. Puan süzgeci sınırı kolonun sayı aralığından uzun bir değerle hata veriyordu; oran en yakın gösterilen puana yuvarlanır.
2. Önbellek servisi Redis bağlantısını doğrudan istiyordu; Redis'siz kurulan 11 mevcut `RateLimitTests` açılışta düştü. Kayıt projedeki kalıba (fabrika) çevrildi, testler değişmeden yeşil.

## Kararlar ve emin olunmayanlar

1. **⚠ Ülke engelinin cevabı `403 GEO_BLOCKED`** (kriter 12 önerisi, 07 §13.1). Ülkesi bilinmeyen istek geçer; Steam girişindeki davranış da böyle.
2. **⚠ Girişli kişiye ülke denetimi yapılmaz**; girişte yapılmıştı. Girişli istek önbelleği ne okur ne doldurur.
3. **⚠ Kapalı (devre dışı) hesabın satıcı sayfası `404`.** 07 yalnız silinmiş hesabı yazıyordu.
4. **⚠ Ön yüzün sunucusundan yapılan istekler ziyaretçinin IP'sini ve ülkesini taşımaz.** Bugün böyle bir istek yok; T208 yaparsa bütün ziyaretçiler tek IP sayılır ve ülke engeli işlemez. Plana T208 (2a) kriteri önerildi.
5. **`marketplace.enabled` kilidi okurken yeniden denetlenmez.** Biri veritabanında elle açarsa uçlar çalışır (T182 Karar 5 ile aynı).
6. **IPv6** yeni gruplarda /64 ağıyla sayılır. Eski gruplar tek adresle sayar, adres değiştiren ziyaretçi sınırı aşabilir: kapsam dışı, backlog `Ipv6VisitorsCountedByAddress` 🟡.
7. **Ad süzgeci bazı masum adları da siler** ("Mr.Bean" → adsız); 07 §13.2 tablosu böyle istiyor.
8. **Yorumla doldurulanlar:** ağ kesintisi yalnız MK1'in `acceptsNewOrders` alanını etkiler; bilinmeyen sıralama varsayılana döner; `category=OTHER` `400`; `statTrak=false` süzgeç uygulamaz; `new_account_period_days` boşsa kimse yeni hesap sayılmaz (P2P ile aynı).
9. **İlan fiyatı ikiden fazla ondalık taşırsa** toplam hesabı hata verir. Tablo buna izin verir; T190 ilan açarken reddetmeli (plan T190 kriter 4a).
10. **`completedSaleCount`** `MarketplaceAccount` kolonundan okunur; kolonu güncellemek T197'nindir, o zamana kadar geçişteki değerde kalır.

## Gerçek Uç
- Gerçek uç: yok.

## Altyapı Değişiklikleri
- Geçiş, ortam değişkeni, yeni paket: yok. `nginx.conf` değişti: kurulumda nginx kabı yeniden başlatılmalı (DEPLOY_RUNBOOK §K.10); bağlantı hatası teşhisi artık erişim logundan (§G.5).

## Commit & PR
- Dal: `task/T189-liste-uclari`; taban `origin/main` `a100ad10`
- PR: #440
- CI: `2b354aa9` için `52568033142` success; kapanış commit'ini yönetici izler

## Notlar
- Working tree: başlangıçta temiz (`C:\projects\Escrow-T189`, `a100ad10`).
- Main CI (Adım 0, `a100ad10`): `52446246988` (CI) success, `52446246932` (Docker) success, `52446445384` (E2E) success.
- Dış varsayım: yok.
