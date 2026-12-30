# T186 — Pazar yerinin Steam okuma katmanı (sunucu tarafı)

**Faz:** F10 (G4) | **Durum:** ⏳ Devam ediyor — doğrulama bekliyor | **Tarih:** 2026-12-30 | **PR:** #PRNO (taban `feature/pazar-yeri`)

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
| `sidecar-steam/contracts/market-reads/answers.json`, `marketReads.test.ts` | 20 örnek cevap; servisin gerçek uçları üretir, backend okur. Servisin kodu değişmedi |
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
| 2 | Kişi başına 6 / 3; satıcı onayı sayılmaz | ✓ | `A_Seller_Starts_Three_Reads…`, `Purchases_At_The_Same_Moment…` (12 eşzamanlı, 6 okuma), `Requests_At_The_Same_Moment…` |
| 3 | Örnekler 10 dk; yalnız eksik istenir; `joined` örnek katmaz; P2P okumaz | ✓ | `A_Half_Finished_Check…`, `Two_Checks_Of_One_Buyer_At_The_Same_Moment…`, `P2P_Reads_Steam_Itself…`, `SteamReadBoundaryTests` |
| 4 | Son okuma yayında 5 dk; satın alma ve onay taze | ✓ | `Publishing_Uses_The_Last_Read…` |
| 5 | Bir okuma bütün ilanları yeniler | ✓ | `A_Missing_Item_Closes_Its_Listing_Whoever_Reads`, `A_Private_Inventory_Hides…` |
| 6 | Redis yokken çalışır | ✓ | `Without_Redis_Every_Use_Works_Live…`; kapalı, yavaş ve bozuk ayrı ayrı `RedisMarketplaceReadMemoryTests` |
| 7 | O1, O3, O5, O7 | ✓ | O1: P2P kodu değişmedi, değiştirilen mevcut backend testi yok. O3: 05, 06, 08, plan. O5: `A_Closed_Marketplace_Reads_Nothing`. O7: `ReservedSteamReadsWiringTests` |

**Geçici hata eşya hakkında hiçbir şey söylemez:** `A_Passing_Fault_Changes_Nothing` dokuz hatayı (429, 500, HTML 502, boş 200, yarım 200, eksik liste, gövdesiz 404, zaman aşımı, bağlantı yok) dört kullanımda dener; ilan açık kalır, damga yazılmaz, sonuç saklanmaz.

"Engelli hesap" = takas edemeyen (limited) hesap: `tradeRestricted` örneği ve `A_Restricted_Buyer…`.

## Bozma

Her satır tek başına bozuldu, ilgili testler koşuldu, geri alındı.

SABOTAGE

## Testler

TESTS

Değişen mevcut test: `sidecar-steam/src/api/marketReads.test.ts` ve `sidecar-fake/src/contracts.test.ts`'e yeni bölüm eklendi; var olan beklentiler aynı.

## Dış varsayımlar

- Steam servisinin cevap biçimi: gerçek uçlardan üretildi (varsayım değil).
- Garnet 1.0.91 (MIT, test paketi, yalnız test projesinde): Redis komutları ve Lua betikleri burada gerçekten koştu. Üretimdeki Redis'e karşı koşulmadı; kullanılan komutlar temel (`ZADD`, `ZRANGE`, `ZREMRANGEBYSCORE`, `PEXPIRE`, `SET PX`, `TYPE`).
- **Gerçek uç:** yok / yöneticide. Bu görevde Steam'e bağlanılmadı; kod yalnız kendi Steam servisimizi çağırır.

## Emin olmadıklarım

1. **"Envanteri yok" cevabı (Steam 401) ilan kapatmıyor.** Belgede ayrı kural yok; P2P bunu eşya hakkında kanıt saymıyor, aynısı yapıldı (05 §12.9, ⚠).
2. **Alıcı Steam servisinde zaten temiz biliniyorsa** 10 dakikada 6 yerine 3 satın alma okuması başlatabilir: sınır üç örneğe de yer ister, sonra geri verir. Kısa süre saklamak bunu açardı ama 24 saatlik temiz süreyi uzatırdı; saklanmadı.
3. **Gizli envanter bildirimi** (`MarketplaceListingsHiddenEvent`) yayınlanmıyor: olay henüz yok (T183), yayını T191 (7)'de.
4. Backlog `InventoryTotalAboveItems` açık kalıyor: gerçek Steam ölçümü gerekir. Böyle bir satıcı "okunamadı" görünür (güvenli yön).

## Kapsam dışı bulunan

Yok.

## Başlangıç denetimi

Çalışma ağacı temizdi (`ef681378`). Ana dalın son üç koşusu yeşildi: CI 52738787601, Docker Publish 52738787678, Docker Publish 52735665917.
