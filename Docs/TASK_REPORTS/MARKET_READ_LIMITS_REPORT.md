# Satışa koymadan önceki iki düzeltme — Eksik gelen envanter ve fiyat okuma hızı

**Faz:** F10 sırasında, görev dışı düzeltme (T190'dan önce) | **Durum:** ⏳ Yapım bitti, doğrulama bekliyor | **Tarih:** 2026-12-31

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
- 429 alan ürün: istek o dakikanın sayımında kalır, 2 dakika sonra gecikmeli iş (`SteamPriceTurns.Return`) eski sırasını geri verir. Bakılan ürün engel bitince ilk sorulur. Aynı ürün üst üste iki kez 429 alırsa ötekiler öne geçer.
- Arada cevap gelmeden üç başarısız okumadan sonra bir dakika yalnız bakılan ürün sorulur (10 saniyelik tur, Steam kapalıyken sırayı eskisinden hızlı eritirdi).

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
| 7 | 60 saniyede 10 hiç aşılmaz (yeniden başlatma, iki örnek, çakışan turlar) | ✓ | `Two_Runs_At_Once_Stay_Within_…`, `Two_Instances_Together_…` |
| 8 | 429 alan ürün sıradan düşmez, gönderilen istek sayılı kalır | ✓ | `A_Blocked_Product_…`, `A_Blocked_Request_Stays_Counted_…` |
| 9 | Ortak pay ve P2P önceliği aynı; yeni sütun ve geçiş yok | ✓ | `P2P_Uses_The_Shared_Limit_First`, `A_Marketplace_Block_Does_Not_Hold_P2P` |

## Yeniden üretim (düzeltilmemiş kodda)

| Commit | Sonuç |
|---|---|
| `b389267c` | Steam servisi 10 kırmızı; backend 6 kırmızı (82 testte) |
| `6c0b4379` | 8 kırmızı (56 testte) |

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
| Birim (backend, CI "3. Unit test" süzgeci) | ✓ 4139/4139 |
| Entegrasyon (pazar yeri, gerçek SQL Server) | ✓ `MarketplacePriceCheckJobTests` 56/56, `MarketplaceSteamReadsTests` 82/82 |
| Entegrasyon (API, gerçek Hangfire) | ✓ 32/32 (fiyat işi, pazar yeri okuma uçları, bağlantı, iş zincirleri) |
| Sözleşme (`Skinora.Steam.Tests`) | ✓ `MarketReads` + `ReservedSteamReads` 96/96 |
| `sidecar-steam` | ✓ 681/681; tip, lint, biçim temiz |
| `sidecar-fake` | ✓ 215/215; tip temiz, lint 0 hata |
| `dotnet format` | ✓ `Skinora.sln --verify-no-changes --severity error` |

## Değişen var olan testler

| Test | Neden |
|---|---|
| `No_Minute_Has_More_Than_10_Requests_…` → `Without_Viewed_Products_…_7_…`; `Two_Instances_Together_Send_10_…` → `…_7_…_When_Nobody_Looks` | Bakan yokken sınır 7 oldu |
| `P2P_Uses_The_Shared_Limit_First`, `A_429_Stops_…`, `Two_Runs_At_Once_Never_…` | Beklenen istek sayıları 7'lik sınıra göre |
| `The_Job_Is_Registered_To_Run_Every_Minute` → `…_Every_Ten_Seconds` | Yeni sıklık |
| `RedisMarketplaceReadMemoryTests`, `MarketReadsContractTests`, `ReservedSteamReadsWiringTests`, `FakeSteamService` | Yeni alan ve `v2` anahtarı |
| `JobChainHost` | İsteğe bağlı kuyruk bekleme süresi parametresi |

P2P testi değişmedi. Kendi yeni testimde bir savı sonucu gördükten sonra düzelttim: `Under_A_Backlog_…` ilk hâlde yalnız birikmenin hızını (en az 5,5) sınıyordu, 5,4 çıktı. Kural toplam isteği sınırladığı için sav toplama çevrildi (en az 6,3; ölçülen 6,6); düşüş yukarıdaki tabloda yazılıdır.

## Altyapı Değişiklikleri

- Migration: yok. Ortam değişkeni: yok. Docker: yok.
- Redis: `seller-inventory` anahtarı `v2`; eski kayıtlar 5 dakikada düşer.
- Hangfire: `marketplace-price-check` 10 saniyede bir çalışır (geliştirme ve canlı ayarda zamanlayıcı aralığı buna yeter).

## Commit & PR

- Dal: `fix/market-read-limits` | Taban: `feature/pazar-yeri` | PR: @@PR@@
- CI: ⏳ yönetici izler

## Known Limitations / Emin olunmayanlar

- **Listesi hep eksik gelen satıcı:** artık elinde olmayan eşyasının ilanı okumayla kapanmaz; satın alınırsa satıcının onayında "okunamadı" görülür. İlan ömrü (30 gün) ya da satıcı kapatır.
- 10'dan az eşya bildirilen envanterde tek eksik bile %10'u aşar, "okunamadı" kalır.
- Eksik listenin gerçek sıklığı ölçülmedi (bu işte Steam'e bağlanmak yasaktı); canlıda `read_not_complete` sayacı gösterir.
- Böyle satıcı P2P'de hâlâ okunamaz; P2P teslim kuralına dokunmak ayrı karardır (⚠ PARA).
- Bir dakikada üçten çok fiyatsız ürüne bakılırsa sonrakiler bekler ve 15 saniyeyi aşabilir. Hangi ürünlerin bildirileceğini T190 seçer (plan notu).
- Bakılan ürün listesi sunucu örneğinin belleğindedir: başka örneğin turu onu görmez. Compose dosyaları tek örnek kurar.
- Uygulama yeniden başlarsa bakış ve engel unutulur; ürünün sırası kaybolmaz.
- 10.000 ürünün günlük yenilenmesi (7 / dk) bu hıza sığmaz.

## Notlar

- **Working tree:** temiz başladı. **Startup CI check:** main'in son üç koşusu yeşil (52738787601, 52738787678, 52735665917).
- **Dış varsayımlar:** yeni dış varsayım yok; 269 / 267 ölçümü T187'dendir.
- **Gerçek uç:** çağrılmadı, talimat Steam'e bağlanmayı yasakladı. Steam'e giden isteğin biçimi değişmedi.
- **Kapsam dışı bulgu:** `BlockchainServiceRegistryWiringTests.T158i_Ethereum_Balances_…` makine yük altındayken bir kez kırmızı verdi, tek başına koşunca geçti (süreye bakan test). Bu iş ona dokunmuyor.
- `JobChainCatalogTests` ilk hâlde kırmızı oldu: sırayı geri veren gecikmeli iş, kendini zamanlayan iş gibi görünüyordu. Test değiştirilmedi, iş ayrı sınıfa (`SteamPriceTurns`) alındı.
