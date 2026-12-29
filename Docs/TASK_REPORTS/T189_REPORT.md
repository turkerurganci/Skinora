# T189 — Yayın koşulu, liste, ürün ve satıcı uçları; istek sınırı grupları ve adres/`Referer` logunun temizliği (⚠ GÜVENLİK)

**Faz:** F10 | **Durum:** ⏳ Devam ediyor (doğrulama bekliyor) | **Tarih:** 2026-12-29

---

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
| 10 | nginx logları | ~ | `scripts/nginx/edge-log.test.mjs`. **Yerelde yalnız ayar dosyasını okuyan 2 testi koştu.** Gerçek nginx bölümü Docker ister, yerelde koşmadı; CI'da "scripts-test" işinde koşar, Docker yoksa kırmızı olur. Uygulama logu: `Logs_Hold_Neither_The_Search_Text_Nor_A_SteamID` |
| 11 | 429 ve `Retry-After` | ✓ | `Visitors_Get_60_Reads_A_Minute_Per_Address_Whatever_They_Send` |
| 12 | Yasaklı ülke | ✓ ⚠ | `A_Visitor_From_A_Banned_Country_Gets_Nothing_Stored_Or_Fresh`; cevap `403 GEO_BLOCKED` (öneri) |
| 13 | Askıdaki oturum | ✓ | `A_Suspended_Or_Not_Yet_Accepted_Account_Can_Browse` |
| 14 | O1, O3, O5, O7 | ✓ | Aşağıda; 02, 05, 07, plan ve runbook güncellendi; kapalıyken `Closed_Marketplace_Only_Says_That_It_Is_Closed` |

**İstemcinin IP'si.** nginx `CF-Connecting-IP`'yi yalnız güvenilen vekilden okur, backend tek vekil adımına güvenir. İstemcinin yazdığı başlık sayacı değiştirmez (`Visitors_Get_60_...`, `Without_The_Proxy_The_Address_Header_Is_Ignored`); ülke başlığı da aynı (`Only_The_Proxy_Can_Name_The_Country`).

**Satıcı yok / kısıtlı.** Silinmiş, kapalı, bilinmeyen ve hiç ilan açmamış satıcı: aynı `404`. Askıda, yasaklı, incelemede, işaretli ya da satışı kapalı satıcı: hepsi `200` ve boş ilan listesi, aralarında ayrım yok (07 §13.4).

## Test Sonuçları

@@TESTS@@

## Bozma tablosu

Her bozma tek tek uygulandı, ilgili test koşuldu, dosya geri alındı. İlk koşuda dört bozma yakalanmadı (P23, S3, S4, N2): testlerde boşluk vardı, kod doğruydu. Testlere örnek eklendi, dördü yeniden koşuldu; aşağıda son sonuç var.

@@MUT@@

## Değişen mevcut testler (O1)

- **Mevcut hiçbir P2P testi değişmedi.** 02 §24.1 istisna 11 kullanıldı: yalnız U5'in sınırı (60/dk/IP yerine 10/dk/IP, girişlide 30/dk/kişi).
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
9. **İlan fiyatı ikiden fazla ondalık taşırsa** toplam hesabı hata verir. Tablo buna izin verir; T190 ilan açarken reddetmeli.
10. **`completedSaleCount`** `MarketplaceAccount` kolonundan okunur; kolonu güncellemek T197'nindir, o zamana kadar geçişteki değerde kalır.

## Gerçek Uç
- Gerçek uç: yok.

## Altyapı Değişiklikleri
- Geçiş, ortam değişkeni, yeni paket: yok. `nginx.conf` değişti: kurulumda nginx kabı yeniden başlatılmalı (DEPLOY_RUNBOOK §K.10); bağlantı hatası teşhisi artık erişim logundan (§G.5).

## Commit & PR
- Dal: `task/T189-liste-uclari`; taban `origin/main` `a100ad10`
- PR: @@PR@@
- CI: yönetici izler

## Notlar
- Working tree: başlangıçta temiz (`C:\projects\Escrow-T189`, `a100ad10`).
- Main CI (Adım 0, `a100ad10`): `52446246988` (CI) success, `52446246932` (Docker) success, `52446445384` (E2E) success.
- Dış varsayım: yok.
