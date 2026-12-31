# T186 — Pazar yerinin Steam okuma katmanı (sunucu tarafı)

**Faz:** F10 (G4) | **Durum:** ✓ Tamamlandı — doğrulama tur 2 PASS (2026-12-31; tur 1 FAIL) | **Tarih:** 2026-12-31 | **PR:** #456 (taban `feature/pazar-yeri`)

---

## Yapılan

Veritabanı geçişi yok. Uç eklenmedi; katmanı T190, T191, T193, T195 ve T197 çağıracak.

| Dosya | Ne |
|---|---|
| `Skinora.Marketplace/Application/SteamReads/IMarketplaceSteamReads.cs`, `MarketplaceSteamReads.cs` | Dört kullanım: satışa koyma, satın alma, onay, arka plan. Sıra: açık mı → kişisel sınır → yer ayırma → okuma → kayıt |
| `…/SteamReads/SellerInventoryRefresh.cs`, `Listings/ListingTransitions.cs` | Tek okumayla satıcının bütün ilanları: olmayan eşyanın ilanı kapanır, gizli envanter damgalanır |
| `…/IMarketplaceReadMemory.cs`, `Infrastructure/SteamReads/RedisMarketplaceReadMemory.cs` | Redis: kişisel sınır, takas örnekleri ve sonucu, satıcının son okuması |
| `Skinora.Transactions/Application/Steam/IReservedSteamReads.cs`, `Skinora.Steam/…/HttpReservedSteamReads.cs` | Steam servisine ayırmalı çağrılar; tam tanınmayan her cevap "okunamadı" |
| `Skinora.API` (`SteamModule`, `Program`, `PrometheusMarketplaceSteamReadObserver`) | Kayıtlar; `skinora_backend_market_steam_read_results_total{operation,result}` |
| `sidecar-steam/contracts/market-reads/answers.json`, `marketReads.test.ts` | 24 örnek cevap; servisin gerçek uçları üretir, backend okur |
| `sidecar-steam/contracts/market-reads/requests.json` | Backend'in gönderdiği ayırma gövdeleri; servis testi bunları gerçek kuyruğa verir |
| `sidecar-steam` (`api/routes.ts`, `trade/LimitedAccountService.ts`, `cache/LimitedAccountCache.ts`, `trade/MarketInventoryService.ts`) | Düzeltme turunda: `acceptKnownClean`, `maxReads`, `tradeCheckCleanForSeconds`; toplamsız 200 pazar yerinde okunamadı |
| `sidecar-fake` (`reservations.ts`, `routes/steam.ts`, `trial/steamApp.ts`) | Yer ayırma ucu (backlog `SteamFakeHasNoReservations` kapandı) |
| `.github/workflows/ci.yml` | Sözleşme klasörü değişince backend ve sahte servis testleri de koşar |

## Sonraki görevler nasıl kullanır

Üçünde de çağrı veritabanı işleminden **önce** yapılır; içeride çağrılırsa hata verir. Önce `Refusal`'a bakılır: `Closed` → 503 `MARKETPLACE_CLOSED`, `Busy` → 503 `MARKET_BUSY` + `retryAfterSeconds`, `LimitReached` → 429 + `Retry-After`.

**Satışa koyma (T190; MK6, MK8, MK12, MK18):**

```csharp
var read = await steamReads.ReadForSellingAsync(sellerId, fresh: false, ct); // MK6 refresh=true ve MK18: true
if (read.Refusal is { } refusal) return Refuse(refusal);
if (read.Value.Status != SellerInventoryStatus.Read) return InventoryError(read.Value.Status);
foreach (var item in read.Value.Items) { … }   // veritabanı işlemi bundan sonra açılır
```

**Satın alma (T193; MK19):**

```csharp
var read = await steamReads.ReadForPurchaseAsync(buyerId, sellerId, ct);
if (read.Refusal is { } refusal) return Refuse(refusal);
// read.Value.BuyerTrade temiz değilse sipariş açılmaz.
// read.Value.Inventory okunamadıysa sipariş AÇILIR (02 §24.7).
// İlan şimdi yeniden okunur: okuma onu kapatmış olabilir.
```

**Onay (T195; MK22):**

```csharp
var read = await steamReads.ReadForApprovalAsync(sellerId, buyerId, ct);
if (read.Refusal is { } refusal) return Refuse(refusal);       // Busy: 60 saniyelik ara başlamaz
var item = read.Value.Inventory.Find(order.ItemAssetId);        // HandoverConditions'ın aldığı biçim
```

## Kabul kriterleri

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Yer yoksa "yoğun", Steam'e istek yok, işlem türüne göre sayılır | ✓ (katman; 503 kodunu uçlar verir) | `Without_A_Place_The_Answer_Is_Busy…` (dört kullanım), `MarketSteamReadsHostTests` |
| 2 | Kişi başına 6 / 3; satıcı onayı sayılmaz | ✓ (tur 1'de ✗ idi: 6 okuma pratikte kullanılamıyordu) | `A_Buyer_The_Steam_Service_Knows_Makes_Six_Purchase_Reads` (6'ncı geçer, 7'nci 429), `After_Three_Refreshes_A_New_Buyer_Still_Has_Three_Reads`, `A_Seller_Starts_Three_Reads…`, `Purchases_At_The_Same_Moment…` (12 eşzamanlı, 6 okuma), `Requests_At_The_Same_Moment…` |
| 3 | Örnekler 10 dk; yalnız eksik istenir; `joined` örnek katmaz; P2P okumaz | ✓ | `A_Half_Finished_Check…`, `Two_Checks_Of_One_Buyer_At_The_Same_Moment…`, `P2P_Reads_Steam_Itself…`, `SteamReadBoundaryTests` |
| 4 | Son okuma yayında 5 dk; satın alma ve onay taze | ✓ | `Publishing_Uses_The_Last_Read…` |
| 5 | Bir okuma bütün ilanları yeniler | ✓ | `A_Missing_Item_Closes_Its_Listing_Whoever_Reads`, `A_Private_Inventory_Hides…` |
| 6 | Redis yokken çalışır | ✓ | `Without_Redis_Every_Use_Works_Live…`; kapalı, yavaş ve bozuk ayrı ayrı `RedisMarketplaceReadMemoryTests` |
| 7 | O1, O3, O5, O7 | ✓ | O1: ilk turda ✓ yazmıştım, yanlıştı: `RateLimitTests`'in 11 testi Redis kaydı yüzünden düşüyordu (API entegrasyonu yerelde koşulmamıştı). Düzeltildi; P2P okuma yolu ve mevcut P2P testleri değişmedi. O3: 05, 06, 08, plan. O5: `A_Closed_Marketplace_Reads_Nothing`. O7: `ReservedSteamReadsWiringTests` |

**Geçici hata eşya hakkında hiçbir şey söylemez:** `A_Passing_Fault_Changes_Nothing` dokuz hatayı (429, 500, HTML 502, boş 200, yarım 200, eksik liste, gövdesiz 404, zaman aşımı, bağlantı yok) dört kullanımda dener; ilan açık kalır, damga yazılmaz, sonuç saklanmaz.

"Engelli hesap" = takas edemeyen (limited) hesap: `tradeRestricted` örneği ve `A_Restricted_Buyer…`.

## Düzeltme turu (doğrulama tur 1 FAIL sonrası)

| Bulgu | Ne yapıldı | Kanıt |
|---|---|---|
| 1. Redis kaydı yokken sunucu açılmıyor | Bağlantı ilk kullanımda çözülür (T189 kalıbı) | `RateLimitTests` değiştirilmeden 11 / 11; `HostWithoutRedisTests` (Redis kaydı olmayan sunucu açılır) |
| 2. Temiz alıcıya da üç örnek yeri ayrılıyor (⚠) | Servis yer ayırırken kendi kaydına bakar, temizse örneğe yer ayırmaz ve kalan süreyi bildirir. Backend yalnız o süre içinde temiz sayar; dolduysa "yoğun" (5 sn). 24 saat uzamaz | Dört ölçüm adımı gerçek kuyrukla (`marketReads.test.ts`), `A_Record_That_Ends_Before_It_Is_Used…`, `What_The_Steam_Service_Learns_Meanwhile…` |
| 3. Altı okuma kullanılamıyor | Temiz alıcı 1 okuma harcar; yeni alıcı için kalan hak kadar örnek istenir (`maxReads`) | Kriter 2 satırı |
| 4. Kararsız test | Aşağıda | 12 temiz derlemenin 12'si yeşil (yük 9–36) |
| 5. Toplamsız 200 | Pazar yerinde "okunamadı"; P2P'de önceki gibi boş liste | `200 without a total…`, P2P karşıtı aynı dosyada |
| 6. Eski okuma yenisini eziyor | Kayıt okuma zamanıyla yazılır, eskisi reddedilir | `An_Older_Read_Stored_Later…`, `A_Read_From_Before_The_Forgetting…` |
| 7. Dört testsiz koruma | Üç Redis koruması ve ilan kapatılırken durumun yeniden sorulması | `A_Sample_That_Ages…`, `Counted_Reads_And_Samples_Leave_Redis…`, `A_Listing_That_Expires_During_The_Refresh…` |
| 8. İptal | Okuma servise gönderilmeden önceyse hak geri verilir; gönderildiyse sayılı kalır | `Cancelled_Before…`, `Cancelled_After…` |
| 9. Küçükler | Sınıf adı, 05 §12.9 satırları (⚠), bekleme süresi (kullanılmayan yer 20 sn) | `Places_Held_For_Samples_Nobody_Reads…` |

**Kendi bulduğum:** eski kod, örneksiz ve kayıtsız bir yeri "alıcı temiz" sayıyordu (güvensiz yön). Artık bilinmiyor sayılır (`An_Inventory_Place_Alone…`).

**Kararsız testin nedeni (ölçüldü):** test içi Redis (Garnet) ilk Lua betiğinde betik motorunu başlatır: 223–598 ms, ikinci betik 16–51 ms. Üretimdeki 250 ms sınırı bunu "Redis yok" sayıyordu. Gerçek Redis 7.0.15'te ilk betik 13–30 ms; üretimde ısıtma gerekmez, 250 ms aynı kaldı. Testler 30 saniyelik sabırla koşar; takılan Redis'i sınayan test üretimdeki sınırla koşar.

**Önce kırmızı (eski kodla):** `RateLimitTests` 11 / 11 + `HostWithoutRedisTests` 1; `RedisMarketplaceReadMemoryTests` 2; `marketReads.test.ts` 17; `MarketplaceSteamReadsTests` 16.

**Bozma:** 35 bozmanın 35'i kırmızı (servis 11, birim 12, veritabanı 12).

| Grup | Bozmalar |
|---|---|
| Steam servisi | temiz alıcıya örnek yeri ayrılır; istemeyen çağrıya da uygulanır; `maxReads` yok sayılır; envanter `maxReads` dışında; 503'te kayıt bildirilmez; süresi bilinmeyen kayıt sayılır; süre yukarı yuvarlanır; cevap vermeyen Redis beklenir; toplamsız 200 kabul; toplamsız 200 P2P'de de reddedilir; toplamsız cevap hesabı suçlar |
| Birim | kayıt kurucudan; eskiyen örnek silinmez (7); sayaç süresiz (7); örnek anahtarı süresiz (7); eski okuma ezer; "gizli" sonucu iz bırakmaz; ya hep ya hiç sayım; satış payı kısmi sayımda yok; `maxReads` aşımı kabul; örnek verilmişken kayda güvenir; `acceptKnownClean` gönderilmez; `maxReads` gönderilmez |
| Veritabanı | durum yeniden sorulmaz (7); süresi dolan kayıt temiz (⚠); örneksiz yer temiz (⚠); yer yokken tanınan alıcı reddedilir; onay envantersiz geçer; kalan hak bildirilmez; yarım denetim "yoğun" der; iptalde geri verme yok; başlamış okuma geri verilir; bekleme 60 sn sanılır; kayıt yeniden saklanır; servise kayıt sorulmaz |

## Kapanış (doğrulama tur 2 PASS sonrası)

Tur 2: engel yok, 36 bozmanın 36'sı kırmızı, tur 1'in dokuz bulgusu kapalı. Altı düşük bulgu:

| Bulgu | Ne yapıldı |
|---|---|
| 1. Takas denetimi hata verince başlamayan örnekler geri verilmiyordu | Düzeltildi. Servis örnekleri sırayla okur ve ilk hatada durur; cevabındaki `samples` hatadan önce okunanlardır. Geri verilen = verilen yer − okunan − 1 (hata veren okuma Steam'e gitmiş olabilir). Cevap sayı vermiyorsa, tanınmıyorsa ya da gelmediyse geri verilmez. Servis sözleşmesine alan eklenmedi. `joined`, kısıtlı alıcı ve üç örnek kuralı aynı |
| 2. Elle silme backend'in temiz kaydını silmiyor | 08 §2.2a'ya iki Redis anahtarı yazıldı; runbook'ta bu adım yok |
| 3 ve 5. Sayaç kısa süre fazla gösterebilir | 05 §12.9 (⚠) ve planda T193 notu |
| 4. İkinci sayfanın "toplam 0" cevabı | Ortak P2P kodu, değişmedi: backlog `LaterPageZeroTotalEmptiesInventory` 🟡 |
| 6. Küçükler | Yer ayırma ucu hatada 500 döner; belge başlıkları tek cümle; bu rapordaki T183 satırı düzeltildi |

**Önce kırmızı:** `A_Check_That_Stops_At_Its_First_Sample…` 2 / 2, `After_A_Failed_Check…` 3 / 5 (geri verme beklemeyen iki hâl eski kodda da doğruydu), servis testi 1 / 1 (istek cevapsız kalıyordu).

**Bozma:** geri verme kaldırılınca 5 test, bir fazla geri verilince 9 test (6 veritabanı, 3 sözleşme) kırmızı.

**Testler (kol #460 ile birleştirildikten sonra):** çözüm derlemesi 0 hata; `dotnet format` temiz; `sidecar-steam` 665 / 665, tip ve lint temiz; `Skinora.Steam.Tests` 188 / 188 (sözleşme dahil); `Skinora.Marketplace.Tests` Steam okuma sınıfları 108 / 108 (gerçek SQL Server). Öteki testler yerelde koşulmadı, CI'dadır.

Değişen mevcut test: yalnız bu görevin kendi `MarketReadsContractTests.Trade_Check` testi; yeni alan için bir sütun eklendi.

## Bozma (ilk tur)

Her satır tek başına bozuldu, ilgili testler koşuldu, geri alındı.

| Bozma | Sonuç (düşen test) |
|---|---|
| birleşen (`joined`) denetimin örneği sayılır | kırmızı (1) |
| iki örnek "temiz" sayılır (⚠) | kırmızı (3) |
| kişisel toplam sınır yok | kırmızı (3) |
| satış payı sınırı yok | kırmızı (2) |
| yer verilmeyen okuma geri verilmez | kırmızı (2) |
| hiç okunmayan örnek geri verilmez | kırmızı (1) |
| satıcı onayı sınıra sayılır | kırmızı (1) |
| onay envantersiz geçer | kırmızı (1) |
| okunamayan envanter boş liste sayılır | kırmızı (8) |
| eksik liste kabul edilir | kırmızı (1) |
| eski okuma sonradan uygulanır | kırmızı (1) |
| gizlilik dönemi her okumada yeniden başlar | kırmızı (1) |
| kapanan ilanın incelemesi açık kalır | kırmızı (4) |
| pazar yeri kapalıyken okur | kırmızı (4) |
| veritabanı işlemi içinde okumaya izin | kırmızı (1) |
| saklanan okumanın yaşı denetlenmez | kırmızı (2) |
| yavaş Redis beklenir | kırmızı (1) |
| servisin temiz kaydı 24 saat yeniden saklanır | kırmızı (1) |
| "temiz" sonucu "takas edemez"i ezer | kırmızı (1) |
| `HttpClient` kendi logunu yazar (SteamID sızar) | kırmızı (1) |
| takas cevabında HTTP durumu yok sayılır | kırmızı (2) |
| yenileme hiç kilit almaz | kırmızı (1) |
| yalnız `LockAsync` satırı yok | **yeşil** — aşağıda |

23 bozmanın 22'si kırmızı. Yeşil kalan: `LockAsync` silinince hemen ardından gelen `InventoryReadAt` güncellemesi aynı satırı kilitler, yani davranış değişmez. Satır, 05 §12.5'teki ortak kilit sırası açıkça görünsün diye duruyor. İlk kilit testim (satın alma sürerken gelen yenileme) iki kilit de silinince yeşil kaldı, kilidi kanıtlamıyordu; ters yönü sınayan `A_Purchase_Waits_For_A_Running_Refresh` eklendi ve o kırmızı oldu.

## Testler

Düzeltme turunun sonunda, kol (T188, T198, T208 dahil) birleştirildikten sonra koşuldu; ayrı yazılan satır hariç.

| Koşu | Sonuç |
|---|---|
| Backend birim, CI süzgeciyle, Release (12 proje) | 4.119 / 4.119 |
| `Skinora.Marketplace.Tests` entegrasyon (gerçek SQL Server) | 298 / 298 |
| `Skinora.API.Tests` `Integration` sınıflarının tamamı, parçalı (son birleştirmeden **önceki** kodla) | 1.650 / 1.650 |
| `Skinora.API.Tests` `RateLimit`, `HostWithoutRedis`, pazar yeri (birleştirmeden sonra) | 46 / 46 |
| `Skinora.Steam.Tests` sözleşme | 32 / 32 |
| `sidecar-steam` bütün testler | 664 / 664; lint ve tip denetimi temiz |
| `sidecar-fake` bütün testler | 214 / 214; tip denetimi temiz |
| `dotnet format --severity error` | temiz |

Öteki modüllerin entegrasyon testleri yerelde koşulmadı (CI'da).

Değişen mevcut test: `sidecar-steam/src/api/marketReads.test.ts` ve `sidecar-fake/src/contracts.test.ts`'e yeni bölüm eklendi; var olan beklentiler aynı.

## Dış varsayımlar

- Steam servisinin cevap biçimi: gerçek uçlardan üretildi (varsayım değil).
- Garnet 1.0.91 (MIT, test paketi, yalnız test projesinde): Redis komutları ve Lua betikleri burada gerçekten koştu. Gerçek Redis 7.0.15'te yalnız ilk betiğin süresi ölçüldü; kullanılan komutlar temel (`ZADD`, `ZRANGE`, `ZREMRANGEBYSCORE`, `PEXPIRE`, `SET PX`, `TYPE`).
- **Gerçek uç:** yok / yöneticide. Bu görevde Steam'e bağlanılmadı; kod yalnız kendi Steam servisimizi çağırır.

## Emin olmadıklarım

1. **"Envanteri yok" cevabı (Steam 401) ilan kapatmıyor.** Belgede ayrı kural yok; P2P bunu eşya hakkında kanıt saymıyor, aynısı yapıldı (05 §12.9, ⚠).
2. **Gönderilmiş takas denetimi yarıda kesilirse** servis kaç örneğin başlamadığını bildiremez; hepsi sayılı kalır (Steam'i koruyan yön, kişi en çok 10 dakika bekler). Temiz kayıt ayırma ile kullanım arasında elle silinirse o tek istek kaydı geçerli sayar.
3. **Gizli envanter bildirimi** (`MarketplaceListingsHiddenEvent`) yayınlanmıyor: olay T183 ile geldi, yayını T191 (7)'dedir.
4. Backlog `InventoryTotalAboveItems` açık kalıyor: gerçek Steam ölçümü gerekir. Böyle bir satıcı "okunamadı" görünür (güvenli yön).

## Kapsam dışı bulunan

`LaterPageZeroTotalEmptiesInventory` 🟡 (doğrulama tur 2, Bulgu 4).

## Başlangıç denetimi

Çalışma ağacı temizdi (`ef681378`). Ana dalın son üç koşusu yeşildi: CI 52738787601, Docker Publish 52738787678, Docker Publish 52735665917.
