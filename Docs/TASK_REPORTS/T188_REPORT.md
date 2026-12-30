# T188 — Pazar yerinin Steam fiyat istemcisi ve fiyat yenileme işi

**Faz:** F10 | **Durum:** ✓ Tamamlandı — PR #453, doğrulama tur 2 PASS (2026-12-30) | **Tarih:** 2026-12-30

---

## Yapılan İşler

- **İstemci.** P2P'nin sınıfı `SteamMarketPriceClient`, `marketplace` adıyla ikinci kez kaydedildi (`PricingRegistration`). P2P'nin kaydı `STEAM_MARKET_PROVIDER` ile yönetilmeye devam eder.
- **Katı biçim.** Pazar yerinin istemcisi yalnız `success: true` ve `$1,234.56` biçiminde, 0'dan büyük fiyatı kabul eder. P2P'nin ayrıştırıcısı `12,50€` metnini 1250, `$0.00`'ı fiyat okur; o davranışa dokunulmadı, yalnız pazar yerine ayrı okuma eklendi.
- **İş.** `MarketplacePriceCheckJob` dakikada bir çalışan yinelenen Hangfire işidir. İki tur üst üste binmez (`SkipWhenRunning`). Yeni zincir yok: `JobChainKeeper` incelendi, `JobChain.All` değişmedi.
- **Hız ve sıra.** Ürün, istekten önce damgalanır; son bir dakikanın damgaları hızdır. Bu yüzden sınır yeniden başlatmada ve iki örnekte de tutar.
- **Satıcının baktığı ürün.** `ISteamPriceRequests.Request`: ürünü 5 dakika öne alır ve yeni üründe işi hemen başlatır (ekran 15 saniye sorar, 07 MK7). Çağıran uç T190'dadır.
- **Fiyatın yaşı.** Okuyan her kod `SteamPriceRules.UsablePrice`'ı kullanır (48 saat). İlan denetimi T192'dedir.
- **Ölçüm aracı.** `sidecar-steam/src/tools/measurePriceRate.ts` (Ö2 ve Ö3). `--confirm-live` olmadan istek göndermez. Gerçek Steam'e karşı çalıştırılmadı.

Veritabanı geçişi, yeni paket ve ortam değişkeni yok.

## Doğrulama tur 1 düzeltmeleri

Tur 1'in tek engeli: istemcinin isteği gerçek Steam'de 429 alıyordu, yani iş hiç fiyat okuyamazdı. Önce testler düzeltilmemiş kodla koşuldu ve kırmızı görüldü (ayrı commit `f527eee9`), sonra kod düzeltildi.

| Bulgu | Yapılan | Test |
|---|---|---|
| 1 (engel): başlıksız istek 429 alıyor | `Accept-Language: en-US`, yalnız `PricingRegistration` kaydında; tarayıcı adı yok. 08 §2.5a ve §11.9'a ölçüm, runbook §Q.9 | `On_The_Wire_Only_The_Marketplaces_Request_Names_A_Language`: gerçek konağın iki istemcisi yerel sunucuya istek atar, giden satırların **tamamı** karşılaştırılır. P2P'ninki yalnız istek satırı ve `Host`'tur, öncekiyle aynı |
| 1: ölçüm aracı ayrılmasın | Araç ve backend aynı değeri gönderir | `The_Measuring_Tool_Sends_The_Same_Language_Header` (backend'de: aracın kendi testleri yalnız backend değişen PR'da koşmaz) |
| 4: bakılan ürün listesi | 1.000 → 200. Doluyken yeni ürün olağan sırasını bekler, iş başlatmaz, kimseyi çıkarmaz; listedekine yeniden bakılabilir | `A_Full_List_Takes_No_New_Product_Until_A_Look_Ends` |
| 6: bozuk metin | Başarısız okuma sayılır, iş düşmez. Bozuk alan **adı** da aynı hatayı veriyordu, o da kapsandı | `Broken_Text_Is_A_Failure` (3 biçim), işin başarısız cevap testinde "half a character" |
| 7 | 08 §11.9'daki iki değişiklik ⚠ işaretlendi | — |
| 2, 3 (kod değişmedi) | Backlog `SteamPriceRateBelowLimit`, planda T190 notu; "üst sınır 10, ortalama ~6" ve "~165 dakika" düzeltildi | — |
| 5 (kod değişmedi) | Backlog `SteamPriceReadsNotMonitored`, planda T207 notu | — |
| P2P istemcisi de başlıksız (kod değişmedi) | Backlog `P2PPriceClientSendsNoLanguageHeader` | — |

## Doğrulama tur 2 (PASS) ve kapanış

Altı kriter karşılandı; dört yeni bulgu, hepsi S4. Üretim C# ve sidecar kodu kapanışta değişmedi.

| Bulgu | Yapılan |
|---|---|
| 1: "en uzun süredir denenmemiş ürün önce" kuralının testi yok | `The_Product_Not_Tried_For_Longest_Comes_First_Not_The_One_With_The_Oldest_Price`. Bozma: sıra `SteamPriceFetchedAt`'e çevrildi, test kırmızı (47 testte yalnız o); geri alındı. Sınıf bozmasız 47 / 47 ✓ |
| 2: ilk istekte 429, hız sınırı diye raporlanır | DEPLOY_RUNBOOK §Q.9'a not |
| 3: 200'lük liste ortak, T190'da yazmıyor | Planda T190 notu |
| 4: plan başlığı uzun | 150 karakter kuralına indirildi (05 ve 06 başlıkları da) |

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Adlı ikinci kayıt; ayar kapalıyken istek çıkmaz | ✓ | `MarketplacePriceClientCompositionTests` (gerçek konak); `While_A_Switch_Is_Off_Nothing_Is_Sent`, `Switching_Off_Stops_A_Run_In_Progress` |
| 2 | `ItemPriceCache`'e yazılmaz, ondan okunmaz; P2P denetimi kapalı kalır | ✓ | `P2P_Has_No_Price_Check_After_The_Marketplace_Prices_Arrive`, `A_Price_In_The_P2P_Cache_Is_Not_Used`. Pazar yeri modülü tablonun bulunduğu Fraud modülüne başvuramaz (`ModuleBoundaryTests`) |
| 3 | Tazelik, sıra, hız, 429 (sahte saat) | ✓ | `A_Price_Is_Read_Again_Only_After_24_Hours`, `Viewed_Products_Come_First_…`, `No_Minute_Has_More_Than_10_Requests_Even_After_A_Restart`, `P2P_Uses_The_Shared_Limit_First`, `A_429_Stops_The_Reads_For_5_Minutes_Doubling_To_60_…` |
| 4 | Fiyatsız ürün kullanılabilir; 48 saatten eski fiyat kullanılmaz | ✓ | `Without_A_Price_The_Product_Is_Still_On_Sale`, `A_Price_Is_Used_For_48_Hours`. Fiyatı denetimde kullanan kod henüz yok (T192); kural hazır |
| 5 | Ö2 ve Ö3 betikleri | ✓ | `measurePriceRate.ts`, 19 test; DEPLOY_RUNBOOK §Q.9 |
| 6 | O1, O3, O5, O7 | ✓ | O1: aşağıda. O3: 05, 06, 08, runbook. O5: 1. satır. O7: `The_Log_Names_No_Seller_And_No_Listing` |

## Başarısız cevaplar

Hepsi `An_Answer_That_Is_Not_A_Price_Changes_Neither_The_Price_Nor_Its_Date` testindedir: fiyatı olan üründe eski fiyat ve tarihi, olmayanda boşluk aynen kalır.

| Biçim | Sonuç |
|---|---|
| 429 | Okuma durur (5 → 60 dk) |
| 500; gövdesinde fiyat olan 500; 403; zaman aşımı; bağlantı yok | Başarısız okuma; turda üçüncüsü turu bitirir |
| `success:false` (fiyat olsa da); fiyat alanı yok ya da boş | "Fiyatı yok" cevabı; yazılmaz |
| `success` alanı yok; sıfır; euro, sterlin, lira; ondalık virgül; binlik nokta; metin yerine sayı; bozuk metin (yarım karakter) | Başarısız okuma |
| 200 ile HTML, yarım JSON, `null`, liste, boş gövde | Başarısız okuma |

## İki örnek, yarıda kesilme, 429'dan sonra devam

- **İki örnek:** `Two_Instances_Together_Send_10_Requests_A_Minute` (iki gerçek Hangfire sunucusu, tek veritabanı) ve Hangfire kilidi olmadan `Two_Runs_At_Once_Never_Ask_For_The_Same_Product`.
- **Yarıda kesilme:** `A_Run_Cut_Short_Leaves_The_Rest_For_The_Next_And_Loses_Nothing`. Kesilen ürünün eski fiyatı kalır, ürün 6 saat sonra yeniden denenir.
- **429'dan sonra:** engel bitince kalan ürünlerden sürer; başarılı cevap süreyi 5 dakikaya döndürür.

## Test Sonuçları

| Koşu | Sonuç |
|---|---|
| Bütün birim testleri (CI süzgeci, Release, 12 proje) | 4025 / 4025 ✓ (düzeltme ve T183 birleştirildikten sonra) |
| `Skinora.Marketplace.Tests` tamamı (SQL Server) | 402 / 402 ✓ (düzeltmeden sonra) |
| `Skinora.Fraud.Tests` tamamı (SQL Server) | 101 / 101 ✓ (düzeltmeden sonra) |
| `Skinora.API.Tests`: fiyat istemcisi, iki örnek | 5 / 5 ✓ (düzeltmeden sonra) |
| `Skinora.API.Tests`: pazar yeri, Hangfire, zincir bekçisi, ödeme ve iki kanal sınıfları | 98 / 98 ✓ (yapımda; düzeltmede yinelenmedi) |
| `sidecar-steam` vitest | 620 / 620 ✓ (düzeltmeden sonra) |
| Release derlemesi, `dotnet format`, `tsc`, lint | temiz |

Diğer modüllerin SQL Server testleri yerelde koşulmadı; onlar CI'dadır. Mevcut hiçbir test değişmedi.

## Bozma tablosu

Her bozma tek tek uygulandı, ilgili sınıf koşuldu, dosya geri alındı. **22 bozmanın 22'si kırmızı.**

| # | Bozma | Kırmızı / koşulan |
|---|---|---|
| B1 | İki ayara da bakılmıyor | 5 / 45 |
| B2 | `marketplace.enabled`'a bakılmıyor | 1 / 45 |
| B3 | Hız veritabanından sayılmıyor | 2 / 45 |
| B4 | Turlar üst üste binebiliyor | 1 / 1 |
| B5 | Damga koşulsuz | 1 / 45 |
| B6 | P2P'nin ayrıştırıcısı | 6 / 45 |
| B7 | Sıfır fiyat sayılıyor | 2 / 36 |
| B8 | Engele bakılmıyor | 1 / 45 |
| B9 | Engel ikiye katlanmıyor | 1 / 45 |
| B10 | Başarılı cevap engeli sıfırlamıyor | 1 / 45 |
| B11 | Bakılan ürün önce değil | 2 / 45 |
| B12 | Denetim bekleyen ilan önce değil | 1 / 45 |
| B13 | Kapalı ilan da sayılıyor | 1 / 45 |
| B14 | Bekleyen P2P isteğinin önüne geçiliyor | 1 / 36 |
| B15 | Tur başarısızlıkta durmuyor | 1 / 45 |
| B16 | "Fiyatı yok" cevabı fiyatı siliyor | 5 / 45 |
| B17 | 48 saatten eski fiyat kullanılıyor | 1 / 11 |
| B18 | 24 saat yerine 23 | 1 / 45 |
| B19 | Fiyatsız ürün beklemeden yeniden deneniyor | 1 / 45 |
| B20 | Pazar yerinin isteği ortak sınırda sayılmıyor | 1 / 45 |
| B21 | Ürün, istek çıkamazken de damgalanıyor | 2 / 45 |
| B22 | `success` şart değil | 2 / 36 |

B1 ve B3'te bir kırmızı, log testinin kendi kusuruydu (üç ürünün sırası rastgeleydi); test düzeltildi. İki bozma onsuz da kırmızıdır.

### Düzeltmenin bozmaları

Aynı yöntem: tek tek uygulandı, ilgili sınıf koşuldu, dosya geri alındı. **9 bozmanın 9'u kırmızı.**

| # | Bozma | Kırmızı / koşulan |
|---|---|---|
| D1 | Pazar yerinin isteği başlıksız | 1 / 4 (giden istek) |
| D2 | Başlık P2P istemcisine de ekleniyor | 1 / 4 (giden istek) |
| D3 | Pazar yerine tarayıcı adı ekleniyor | 1 / 4 (giden istek) |
| D4 | Backend başka dil gönderiyor | 1 / 4 (giden istek), 1 / 12 (araçla eşitlik) |
| D5 | Aracın dili değişti | 1 / 12 |
| D6 | Araç başlıksız soruyor | 1 / 12 |
| D7 | Liste yine 1.000 | 1 / 12 |
| D8 | Dolu liste, giremeyen ürün için iş başlatıyor | 1 / 12 |
| D9 | Bozuk metin yakalanmıyor | 3 / 81 (ayrıştırıcı), 1 / 24 (iş) |

## Değişen mevcut kod ve testler (O1)

- **Mevcut hiçbir test değişmedi.** `Skinora.API.Tests.csproj`'a ortak bir test dosyası eklendi.
- P2P'nin de kullandığı üç dosyaya **ekleme** yapıldı; 02 §24.1 istisnası kullanılmadı, P2P'nin davranışı aynıdır:
  - `SteamMarketRateLimiter`: bekleyen P2P isteği sayılır ve yeni `TryAcquireSpare`. Ortak sınırda "P2P önce gider" kuralı bunu gerektirir. P2P'nin `AcquireAsync` bekleme hesabı değişmedi.
  - `SteamMarketPriceClient`: varsayılanı kapalı `strictUsd` parametresi.
  - `SteamMarketPriceParser`: yeni `ParseUsdResponse`; eskisi aynı.
- `measureInventoryRate.ts` (T185): yardımcıları dışa açıldı, dosyaya yazma kısmı ortak işleve ayrıldı; davranışı ve 25 testi aynı.

## Kararlar ve emin olunmayanlar

1. **⚠ Fiyat gelmeyen ürün 6 saat, satıcı bakıyorsa 1 saat bekler; üç başarısız okuma turu bitirir.** Belgede sayı yoktu. Beklemezse fiyatı hiç olmayan eşyalar (1.800 $ üstü) bütün hızı tüketir.
2. **⚠ İş, pazar yeri kapalıyken de durur** (05 §12.13). 08 yalnız fiyat ayarını yazıyordu. Sonucu: açılışta fiyatlar boştur, 1.000 ürün yaklaşık 165 dakikada dolar (hesap; üst sınır dakikada 10, sahte saatle ölçülen ortalama yaklaşık 6); bu sürede ilanlar denetimsiz yayınlanır, fiyat gelince denetlenir.
3. **⚠ Pazar yerinin 429'u P2P'nin fiyat okumasını durdurmaz**, P2P'ninki ortak sınırı durdurduğu için pazar yerini de durdurur. P2P'nin istemcisi bugün kapalı.
4. **Engel süresi bellektedir.** Yeniden başlayan ya da ikinci örnek tek istekle yeniden öğrenir. Kalıcı olması geçiş isterdi.
5. **"En eski fiyat", en uzun süredir denenmemiş ürün demektir** (06 §3.31'in "başarısız ürün sıranın başını tutmasın" kuralı).
6. **10 istek art arda gider**, dakikaya yayılmaz. Steam'in ani isteklere davranışı ölçülmedi. Ö3 aracı istekleri eşit aralıkla gönderir, yani bu ani çıkışı sınamaz; T217 planında dikkate alınmalı.
7. **Ölçüm aracı ile backend aynı dil başlığını gönderir, isteğin geri kalanı aynı değildir.** Node kendi başlıklarını da ekler (yerel sunucuda ölçüldü: `Accept`, `Accept-Encoding`, `User-Agent: node`, `Sec-Fetch-Mode`). `Accept-Encoding` ölçümde tek başına da 200 getirdiği için aracın temiz sonucu backend'in okuyabildiğini kanıtlamaz; T217 backend'in kendi okumasına da bakmalı (runbook §Q.9).
8. **Başlık yalnız geliştirme sunucusunun IP'sinden ölçüldü**, deneme sunucusundan ölçülmedi. Steam'in neden 429 verdiği bilinmiyor; bilinen, hangi isteğin geçtiğidir.
9. **200 ürünlük liste bütün satıcılar için ortaktır.** İki büyük envanter listeyi 5 dakika doldurabilir; T190 hangi ürünleri bildireceğini seçerken dikkate almalı.

**Sonraki görevlere:** T190 `ISteamPriceRequests.Request`'i çağırır ve `steamPriceStatus`'u kurar; T192 ilan denetimini `MarketplacePriceCheckJob`'a ekler.

## Gerçek Uç

- **İlk ölçüm (yönetici, 2026-12-30, geliştirme sunucusu):** başlıksız istemci 429 aldı (tur 1 bulgu 1; tablo 08 §11.9'da).
- **Düzeltilen istemci (yönetici, `2efa9899`, 2026-12-30 20:10, geliştirme sunucusu): 8 istekte 8 cevap, 429 yok.** İstemci `AddMarketplacePricing` kaydından çözüldü, 4 saniye arayla. İstek: `GET https://steamcommunity.com/market/priceoverview/?appid=730&currency=1&market_hash_name=…`, `Accept-Language: en-US`. Okunan (medyan / en düşük, USD): AK-47 Redline FT 29,69 / 32,00; ★ Karambit Doppler FN 1.523,90 / 1.609,94; StatTrak™ M4A1-S Hyper Beast MW 194,40 / 191,59; Sticker Crown (Foil) — / 442,70; Fracture Case 0,50 / 0,50; MP9 Hot Rod FN — / 334,90. AWP Dragon Lore FN ve var olmayan bir ad: "fiyat yok" (hata değil). Dakikalık sınır ve ani 10 istek ölçülmedi (Ö2, Ö3; T217)

## Altyapı Değişiklikleri

- Geçiş, ortam değişkeni, yeni paket: yok. Yeni yinelenen iş: `marketplace-price-check` (dakikada bir; ayarlar kapalıyken yalnız ayarı okur).

## Mini güvenlik kontrolü

- Sır yok; uç ve yetki değişmedi. Steam'in cevabı güvenilmez girdi sayılır ve katı biçimle okunur. Yeni dış bağımlılık yok.

## Commit & PR

- Dal: `task/T188-steam-fiyat`; taban `feature/pazar-yeri` `ef681378`
- PR: #453 (`feature/pazar-yeri` tabanlı)
- CI: yönetici izler

## Notlar

- Working tree: temiz (`ef681378`).
- Main CI (Adım 0): `52738787601` (CI), `52738787678` (Docker Publish), `52735665917` (Docker Publish) — üçü success.
- Dış varsayım: fiyat ucunun cevap biçimi ve sınırı belgeden alındı (08 §7.2, §7.1), bu görevde ölçülmedi. Sınır "tahmin" etiketlidir; Ö2 ve Ö3 T217'de ölçer.
