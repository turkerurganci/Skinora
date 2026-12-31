# Satışa koymadan önceki iki düzeltme — Eksik gelen envanter ve fiyat okuma hızı

**Faz:** F10 sırasında, görev dışı düzeltme (T190'dan önce) | **Durum:** ⏳ Doğrulama tur 1 FAIL, düzeltme 1 bitti, yeniden doğrulama bekliyor | **Tarih:** 2026-12-31

---

## Sorun

1. **`InventoryTotalAboveItems`:** Steam bazı envanterlerde gönderdiğinden çok eşya bildiriyor (ölçüm: 269 bildirip 267 gönderdi, iki yolda aynı). Pazar yeri böyle listeyi "okunamadı" sayıyordu; o satıcı hiç ilan veremezdi.
2. **`SteamPriceRateBelowLimit`:** birikme varken satıcının baktığı ürünün fiyatı 80 saniyeye kadar gecikiyordu (ekran 15 saniye bekler), turların bir kısmı boş geçiyordu, 429 alan ürün 1 saat sonra yeniden soruluyordu.

## Yapılan İşler

**1. Eksik olabilen liste (⚠ PARA, ⚠ öneri; 05 §12.9, 08 §11.2)**

- Yalnız pazar yeri okumasında: bütün sayfalar okunduysa, Steam başka sayfa olmadığını söylediyse ve eksik kalan, bildirilen toplamın onda birini aşmıyorsa liste "okundu, ama eksik olabilir" sayılır (`complete: false`).
- Görülen eşya vardır (satışa konabilir, satın alma ve onayda yerindedir). Görülmeyen eşya "okunamadı"dır: ilanı kapanmaz, incelemesi geri çekilmez.
- **Eşik %10:** ölçülen fark %0,7'dir. Büyük fark yarım kalmış cevaba benzer. Tek ölçüme dayanan bir tahmindir; içeride kalan fark yalnız "bilinmiyor" ürettiği için para kararı ona dayanmaz.
- Aynı ayrım ikinci okuma hesabında, sahte serviste (`NOT_COMPLETE`), sözleşme örneklerinde (24 → 25) ve 5 dakikalık kayıtta (`v2`) vardır.
- **Eski sürümle uyum:** alanı göndermeyen servisin listesi tam sayılmaz, hiçbir ilanı kapatmaz. Eski backend yeni cevabı sayılar tutmadığı için "okunamadı" sayar.

**2. Fiyat okuma hızı (⚠ öneri; 08 §11.9)**

- Son 60 saniyedeki 10 hakkın 3'ü yalnız satıcının baktığı ürünlerindir; ötekiler toplam 7'ye ulaşınca durur.
- İş dakikada bir yerine 10 saniyede bir uyanır.
- Damga yazıldıktan sonra yeniden sayılır; sınır aşıldıysa damga geri alınır, istek gitmez.
- 429 alan ürün: istek o dakikanın sayımında kalır, 2 dakika sonra gecikmeli iş (`SteamPriceTurns.Return`) eski sırasını geri verir. Bakılan ürün engel bitince ilk sorulur. Aynı ürün ikinci kez 429 alırsa sırası geri verilmez (Düzeltme 1).
- Arada cevap gelmeden üç başarısız okumadan sonra bir dakika yalnız bakılan ürün sorulur (10 saniyelik tur, Steam kapalıyken sırayı eskisinden hızlı eritirdi).

## Düzeltme 1 (2026-12-31, doğrulama tur 1 sonrası)

**Fiyat okuması (B1).** Hep 429 alan tek bir ürün bütün fiyatları durdurabiliyordu: ikinci 429'da ürün yalnız kendi sınıfının içinde arkaya gidiyordu, üst sınıfta tek kalınca yine ilk seçiliyordu.

- **Ürünün ikinci 429'unda damga kalır:** 6 saat, satıcı bakıyorsa 1 saat kenarda bekler. Bu sayımı yalnız ürünün kendi cevabı siler. "Arada hiç cevap yoksa" kuralı tek başına yetmez: satıcı sayfada gezerken başka ürünler cevap alır, her 429 "ilk" sayılır (tablonun son satırı).
- **Her ikinci engelden sonra bir istek en uzun süredir denenmemiş ürüne gider**, sınıfına bakılmadan. Talimattan daha sağlam yol olarak seçildi (⚠ öneri): yalnız ilk kuralla, çok sayıda ad 429 alırsa engel 60 dakikada kaldığı için ilk adın kenarda bekleme süresi ötekilere sıra gelmeden dolar ve durma geri gelir.

| Hep 429 alan ad | Düzeltilmemiş kod, 24 saatte okunan öteki ürün | Yalnız talimattaki "üst üste" kuralı (bozma koşusunda ölçüldü) | Düzeltilmiş kod, 20 / 20 okunana kadar |
|---|---|---|---|
| Denetim bekleyen ilanlı 1 | 0 / 20 | 18 dk | 18 dk |
| Satıcının 4 dakikada bir baktığı 1 | 0 / 20 | 18 dk | 18 dk |
| Denetim bekleyen ilanlı 2 | 0 / 20 | 78 dk | 43 dk |
| Denetim bekleyen ilanlı 3 | 0 / 20 | 198 dk | 93 dk |
| Denetim bekleyen ilanlı 6 | 0 / 20 | **0 / 20** | 293 dk |
| Denetim bekleyen ilanlı 12 | 0 / 20 | **0 / 20** | 712 dk |
| Satıcının 4 dakikada bir baktığı 6 | 0 / 20 | **0 / 20** | 308 dk |
| İlanlı 1, satıcı 4 dakikada bir başka bir ürüne bakıyor | 0 / 20 (4 sa 40 dk) | **0 / 20** (4 sa 40 dk) | 14 dk |

Steam bir gün boyunca her şeye 429 verirse istek sayısı aynıdır (27; engel 5 → 60 dk). Steam düzelince 30 ürünün 30'u 20 dakikada okundu (iki kodda da).

**Envanter (N1).** "Tam liste" kararı farklı `assetId` sayısına bakar. Eşya iki kez gelirse her eşya bir kez verilir ve `complete: true` denmez; farklı eşya sayısı yine de toplama ulaşıyorsa cevap "okunamadı"dır. İkinci okuma hesabında da aynıdır: yineleyen liste "eksik" sayılır, girişsiz okunur. P2P, kolun başındaki kodla 3.000 rastgele cevap dizisinde karşılaştırıldı (1.228'inde eşya yineleniyor): cevap ve önbellek kaydı **3.000 / 3.000 aynı**.

**Belgeler (N2–N6).** Backlog'daki "toplam 0" satırı genişledi, `UnseenItemListingLoops` satırı açıldı; 02 §24.4 / §24.7 ve 05 §12.9'a öneri (⚠, kodda yok); 08 §11.2 ve §11.9 cümleleri; kodda "minute run".

**Bozma denemeleri (düzeltme 1):**

| Bozma | Kırmızı |
|---|---|
| İkinci 429'da da sıra geri verildi | 3 |
| "En uzun bekleyen" kuralı kaldırıldı | 5 |
| İkisi birden kaldırıldı | 13 (sekiz açlık denemesinin hepsi) |
| Başka ürünün cevabı sayımı sildi | 2; "en uzun bekleyen" kuralı da yokken 7 |
| Sırası yeni geri verilmiş ürün sona kalmadı | 1 |
| "En uzun bekleyen" hakkını sıradan bir cevap sildi / hiç bitmedi | 1 / 2 |
| İlk 429'da da damga kaldı | 6 |
| Steam servisi: satır sayıldı / yinelenen "tam" sayıldı / eşik satırla hesaplandı | 3 / 2 / 1 |
| Steam servisi: yinelenen eşya listede kaldı / iki yol da yinelerken hesap suçlandı / hesapta yineleme görülmedi | 2 / 1 / 2 |

## Ölçüm (sahte saat, 30 dakika, 330 fiyatsız ürün, 30–60 saniyede bir yeni ürüne bakan satıcı)

| | Eski kod | Yeni kod |
|---|---|---|
| Bakılan ürünün en uzun beklemesi | 80,5 sn | **9,0 sn** |
| Birikmenin isteksiz geçtiği en uzun süre | 91 sn | 69 sn |
| 60 saniyede en çok istek | 10 | 8 |
| Birikmenin hızı (dakikada ürün) | 6,6 | **5,4** (bakılanlarla birlikte 6,6) |

**Bedeli:** bakılan ürünün isteği de aynı 7'den düştüğü için, ürünlere bakılırken birikme eskisinden yavaş erir.

## Etkilenen Modüller / Dosyalar

- `sidecar-steam/src/trade/`: `MarketInventoryService.ts`, `HttpInventoryFetcher.ts`, `InventoryService.ts` (yalnız yeni alan); `src/platform/MarketReadAccount.ts`; `src/api/routes.ts` (tip); `contracts/market-reads/answers.json`
- `sidecar-fake/src/`: `inventoryStore.ts`, `routes/steam.ts`, `steamFakeCli.ts`, `trial/commands.ts`, `trial/steamApp.ts`; README
- `backend/src/Modules/Skinora.Steam/Application/Inventory/HttpReservedSteamReads.cs`, `Skinora.Transactions/Application/Steam/IReservedSteamReads.cs`
- `backend/src/Modules/Skinora.Marketplace/`: `Application/SteamReads/` (dört dosya), `Infrastructure/SteamReads/RedisMarketplaceReadMemory.cs`, `Application/Pricing/` (`MarketplacePriceCheckJob`, `SteamPriceGate`, `SteamPriceRequests`, `SteamPriceRules`, yeni `SteamPriceTurns`), `PricingRegistration.cs`
- `Docs/`: 05, 06, 08, plan/11_F10, DEPLOY_RUNBOOK, DEFERRED_BACKLOG, DOC_CHANGELOG, IMPLEMENTATION_STATUS, STATUS_CHANGELOG; repo `MEMORY.md`

`ListingTransitions`'a dokunulmadı. `IMarketplaceSteamReads`'in metotları değişmedi; yalnız `SellerInventory`'ye alan ve aşırı yükleme eklendi.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Görülen eşya var, görülmeyen için sonuç yok, ilan kapanmaz | ✓ | `A_List_That_Is_Not_Complete_…` (dört kullanım) |
| 2 | Yarım sayfa, toplamsız 200, toplamı olup 0 eşya, sayfa sınırı, büyük fark "okunamadı" | ✓ | `marketReads.test.ts` |
| 3 | P2P okuması ve teslim kuralı aynı | ✓ | `P2P: the same answer stays unreadable…`; `InventoryService.test.ts` değişmeden geçti |
| 4 | İkinci hesap, sahte servis, sözleşme, 5 dakikalık kayıt; eski servisle güvenli | ✓ | `MarketReadAccount.test.ts`, `contracts.test.ts`, `MarketReadsContractTests`, `A_Service_Without_The_Field_…` |
| 5 | 3 hak bakılan ürüne, ötekiler en çok 7 | ✓ | `Three_Of_The_Ten_…`, `Without_Viewed_Products_…` |
| 6 | Bakılan ürün birikme varken 15 saniyeye sığar; boş geçen dakika yok | ✓ | `Under_A_Backlog_…`; gerçek Hangfire ile `A_Looked_At_Price_Comes_Within_Seconds_…` |
| 7 | 60 saniyede 10 aşılmaz (yeniden başlatma, **saatleri eşit** iki örnek, çakışan turlar) | ✓ | `Two_Runs_At_Once_Stay_Within_…`, `Two_Instances_Together_…` |
| 8 | 429 alan ürün ilk seferinde sıradan düşmez, gönderilen istek sayılı kalır; hep 429 alan adlar ötekileri durdurmaz | ✓ (düzeltme 1) | `A_Blocked_Product_…`, `A_Blocked_Request_Stays_Counted_…`, `Names_Steam_Always_Refuses_…` |
| 9 | Ortak pay ve P2P önceliği aynı; yeni sütun ve geçiş yok | ✓ | `P2P_Uses_The_Shared_Limit_First`, `A_Marketplace_Block_Does_Not_Hold_P2P` |

## Yeniden üretim (düzeltilmemiş kodda)

| Commit | Sonuç |
|---|---|
| `b389267c` | Steam servisi 10 kırmızı; backend 6 kırmızı (82 testte) |
| `6c0b4379` | 8 kırmızı (56 testte) |
| `be596ae5` (düzeltme 1) | backend: yeni 9 testin 8'i kırmızı (9.'su, Steam'in bir gün hep 429 vermesi, eski davranışı sabitler); Steam servisi: 7 kırmızı |

## Bozma denemeleri

Her satırda kural koddan çıkarıldı, ilgili testler koşuldu.

| Bozma | Kırmızı test |
|---|---|
| Eşik kaldırıldı / %9 yapıldı | 5 / 2 |
| "Steam bitti dedi" şartı kaldırıldı / 10. sayfada hep doğru | 2 / 1 |
| Eksik liste "tam" bildirildi / Steam'in toplamı gizlendi | 6 / 6 |
| Toplamsız 200 kabul edildi | 5 |
| Hesabın eksik listesi hiç kullanılmadı / hemen kullanıldı | 3 / 3 |
| P2P eksik listeyi kabul etti | 3 |
| Sahte servis: hep tam / P2P'ye de verdi / 0 eşyayı verdi | 1 / 1 / 1 |
| Backend: alan okunmadı / sayılar karşılaştırılmadı / boş eksik liste kabul edildi | 4 / 4 / 2 |
| `Find` "yok" dedi / ilanlar kapandı / kayıt alanı unuttu | 6 / 5 / 1 |
| Kayıt sürümü eski bırakıldı / ölçüm sözcüğü ayrılmadı | 3 / 1 |
| Bakılmayan ürünlere 10 hak / bakılana da 7 | 2 / 2 |
| Damgadan sonraki sayım kaldırıldı / damga geri alınmadı | 1 / 1 |
| İş yine dakikada bir | 2 (kayıt testi; sahte saat denemesi: en uzun boşluk 97 sn, toplam 5,4 / dk) |
| 429'da sıra geri verilmedi / hemen geri verildi | 3 / 1 |
| Bakış engel sonuna taşınmadı / üst üste 429'da öne geçiş kaldırıldı | 2 / 1 |
| Dinlenme kaldırıldı / dinlenirken ötekiler de soruldu | 1 / 1 |
| Cevap, başarısızlık sayacını / son engelli ürünü sıfırlamadı | 1 / 1 |
| Damga koşulsuz yazıldı | 3 |

İlk turda üç bozma yakalanmadı (damganın geri alınması, cevabın iki sıfırlaması); testleri eklendi, sonra kırmızı oldular. Entegrasyon bozmaları kuralın ilgili testleriyle koşuldu, bütün sınıfla değil.

## Test Sonuçları

| Tür | Sonuç |
|---|---|
| Birim (backend, CI "3. Unit test" süzgeci) | ✓ 4140/4140 |
| Entegrasyon (pazar yeri, gerçek SQL Server) | ✓ `MarketplacePriceCheckJobTests` 67/67 (düzeltme 1), `MarketplaceSteamReadsTests` 82/82 |
| Entegrasyon (API, gerçek Hangfire) | ✓ 32/32 (fiyat işi, pazar yeri okuma uçları, bağlantı, iş zincirleri); düzeltme 1 sonrası fiyat işi 8/8, zincir kataloğu 8/8 |
| Sözleşme (`Skinora.Steam.Tests`) | ✓ `MarketReads` + `ReservedSteamReads` 96/96 |
| `sidecar-steam` | ✓ 691/691; tip, lint, biçim temiz |
| `sidecar-fake` | ✓ 215/215; tip temiz, lint 0 hata |
| `dotnet format` | ✓ `Skinora.sln --verify-no-changes --severity error` |

## Değişen var olan testler

| Test | Neden |
|---|---|
| `No_Minute_Has_More_Than_10_Requests_…` → `Without_Viewed_Products_…_7_…`; `Two_Instances_Together_Send_10_…` → `…_7_…_When_Nobody_Looks` | Bakan yokken sınır 7 oldu |
| `P2P_Uses_The_Shared_Limit_First`, `A_429_Stops_…`, `Two_Runs_At_Once_Never_…` | Beklenen istek sayıları 7'lik sınıra göre |
| `The_Job_Is_Registered_To_Run_Every_Minute` → `…_Every_Ten_Seconds` | Yeni sıklık |
| `RedisMarketplaceReadMemoryTests`, `MarketReadsContractTests`, `ReservedSteamReadsWiringTests`, `FakeSteamService` | Yeni alan ve `v2` anahtarı |
| `A_Product_Blocked_Twice_…`, `A_Product_Is_Blocked_Again_…` → `A_Product_Gets_Its_Turn_Back_Once_…` (düzeltme 1; bu PR'ın kendi testleri) | İkinci 429'da ürün "hemen ardından" değil 6 ya da 1 saat sonra sorulur |
| `JobChainHost` | İsteğe bağlı kuyruk bekleme süresi parametresi |

P2P testi değişmedi. Kendi yeni testimde bir savı sonucu gördükten sonra düzelttim: `Under_A_Backlog_…` ilk hâlde yalnız birikmenin hızını (en az 5,5) sınıyordu, 5,4 çıktı. Kural toplam isteği sınırladığı için sav toplama çevrildi (en az 6,3; ölçülen 6,6); düşüş yukarıdaki tabloda yazılıdır.

## Altyapı Değişiklikleri

- Migration: yok. Ortam değişkeni: yok. Docker: yok.
- Redis: `seller-inventory` anahtarı `v2`; eski kayıtlar 5 dakikada düşer.
- Hangfire: `marketplace-price-check` 10 saniyede bir çalışır (geliştirme ve canlı ayarda zamanlayıcı aralığı buna yeter).

## Commit & PR

- Dal: `fix/market-read-limits` | Taban: `feature/pazar-yeri` | PR #463
- CI: ⏳ yönetici izler

## Known Limitations / Emin olunmayanlar

- **Listesi hep eksik gelen satıcı:** artık elinde olmayan eşyasının ilanı okumayla kapanmaz; satın alınırsa satıcının onayında "okunamadı" görülür, süre dolunca ilan **listeye döner ve sıradaki alıcı aynı sonucu alır**. İlan ömrü (30 gün) ya da satıcı kapatır. Öneri ve iş: backlog `UnseenItemListingLoops` (T195'ten önce).
- 10'dan az eşya bildirilen envanterde tek eksik bile %10'u aşar, "okunamadı" kalır.
- Eksik listenin gerçek sıklığı ölçülmedi (bu işte Steam'e bağlanmak yasaktı); canlıda `read_not_complete` sayacı gösterir.
- Böyle satıcı P2P'de hâlâ okunamaz; P2P teslim kuralına dokunmak ayrı karardır (⚠ PARA).
- Bir dakikada üçten çok fiyatsız ürüne bakılırsa sonrakiler bekler ve 15 saniyeyi aşabilir. Hangi ürünlerin bildirileceğini T190 seçer (plan notu).
- Bakılan ürün listesi sunucu örneğinin belleğindedir: başka örneğin turu onu görmez. Compose dosyaları tek örnek kurar.
- Uygulama yeniden başlarsa bakış, engel ve hangi ürünün 429 aldığı unutulur; ürünün sırası kaybolmaz.
- Hız sınırı uygulama saatine dayanır: saatleri farklı iki örnek 60 saniyede 10'u aşabilir (doğrulamada 40 sn farkla 14 ölçüldü). Bugün tek örnek kuruludur.
- Gerçek bir IP engeli iki deneme sürerse satıcının baktığı ürün 1 saat (bakan yoksa 6 saat) kenarda bekler; Steam engeli ada mı IP'ye mi koyduğunu söylemez.
- Çok sayıda ad hep 429 alırsa ötekiler okunur ama yavaş: 12 adda 20 ürün 712 dakika sürdü.
- 10.000 ürünün günlük yenilenmesi (7 / dk) bu hıza sığmaz.

## Notlar

- **Working tree:** temiz başladı. **Startup CI check:** main'in son üç koşusu yeşil (52738787601, 52738787678, 52735665917).
- **Dış varsayımlar:** yeni dış varsayım yok; 269 / 267 ölçümü T187'dendir.
- **Gerçek uç:** çağrılmadı, talimat Steam'e bağlanmayı yasakladı. Steam'e giden isteğin biçimi değişmedi.
- **Kapsam dışı bulgu:** `BlockchainServiceRegistryWiringTests.T158i_Ethereum_Balances_…` makine yük altındayken bir kez kırmızı verdi, tek başına koşunca geçti (süreye bakan test). Bu iş ona dokunmuyor.
- `JobChainCatalogTests` ilk hâlde kırmızı oldu: sırayı geri veren gecikmeli iş, kendini zamanlayan iş gibi görünüyordu. Test değiştirilmedi, iş ayrı sınıfa (`SteamPriceTurns`) alındı.
