# T185 — Steam envanter kuyruğunun sınıfları ve engelin ayırt edilmesi

**Faz:** F10 (G1) | **Durum:** ⏳ Yapım bitti, doğrulama bekliyor | **Tarih:** 2026-12-28

---

## Yapılan

Yalnız Steam servisi (`sidecar-steam`) değişti; backend, veritabanı ve arayüz değişmedi.

| Dosya | Ne |
|---|---|
| `queue/PriorityRateLimitedQueue.ts` (yeni) | Tek sıralı kuyruk: P2P şeridi eskisi gibi; pazar yeri işi yalnız üç koşul birlikte sağlanınca başlar, 10 sn'de kesilir |
| `queue/CommunityReadQueue.ts` (yeni) | Anonim kuyruk: yer ayırma, sınıf sınırları, engel penceresi |
| `queue/SingleFlight.ts`, `queue/SteamQueueClass.ts` (yeni) | Tek okuma birleştirme; altı sınıf |
| `trade/MarketInventoryService.ts` (yeni) | Pazar yeri envanter okuması: sayfa başına bir istek, yeniden deneme yok, en çok 10 sayfa |
| `trade/LimitedAccountService.ts` | `readSamples`: ayrılan kadar örnek; 429 ayrı kod |
| `trade/HttpInventoryFetcher.ts`, `trade/InventoryService.ts` | Sayfalı okuma; 429 için `SteamRateLimitedError` |
| `platform/PlatformAccountQueue.ts`, `platform/PartnerInventoryFetcher.ts` | `queueClass` |
| `api/routes.ts`, `api/middleware.ts`, `metrics.ts`, `index.ts` | Ayırma ucu, `reservationId`, loglarda maskeleme, ölçümler |

## Kabul kriterleri

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Altı sınıf, ayırma ucu, kısmi ayırma | ✓ | `CommunityReadQueue.test.ts` "reservations", `marketReads.test.ts` |
| 2 | Sınıfsız istek değişmez | ✓ | Aynı senaryo eski `RateLimitedQueue` ve yeni kuyrukla sahte saatte oynatıldı: istekler, anları, cevaplar ve önbellek birebir aynı. Mevcut 427 test değiştirilmeden yeşil |
| 3 | Üç koşul, onaya ayrılan yer, ortak yer | ✓ | "when a marketplace read starts", "one place is kept for approval", "takes the one shared place" |
| 4 | Sürekli P2P yükünde gecikme en çok bir istek | ✓ | Pazar yeri isteği asılı kalırken 20 P2P okuması, pazar yersiz koşuyla karşılaştırıldı: en çok 10 sn (+10 ms zamanlayıcı payı) |
| 5 | Çok sayfa, tek okuma, 20 / 10 sn | ✓ | 10 sayfa okunur, 11 sayfa okunamadı; iki okuma tek istek; süre testleri |
| 6 | 429 iki uçta ayrı kod, pencere büyür ve sıfırlanır | ✓ | 240 → 480 → 960 → 1.800 → 1.800; başarı sıfırlar; P2P uçlarında da kod + `retryAfterSeconds` |
| 7 | Platform kuyruğu `queueClass` alır | ✓ | `PlatformAccountQueueClasses.test.ts`, `marketReads.test.ts` |

O kuralları (O3 belge, O7 log): 05 v3.66, 08 v3.71 güncellendi. Log testi: ayırma kimliği hiçbir satırda yok; pazar yeri okumasının kendi satırlarında SteamID yok, yalnız gelen isteğin adres satırında var (bugünkü davranış).

## P2P'de değişen (02 §24.1)

Yalnız istisna 12: Steam 429 verdiğinde envanter ve takas kısıtı uçlarının 503 cevabında `code` artık `STEAM_RATE_LIMITED` ve `retryAfterSeconds` var. HTTP durumu, `visibility`, hata metni ve üç deneme aynı. Backend bu iki uçta yalnız HTTP durumuna bakıyor (`HttpSteamSidecarInventoryClient`, `HttpSteamAccountLimitedClient` okundu), yani sonuç yine "okunamadı". **Değişen mevcut test: yok.**

Ölçümde `skinora_steam_queue_depth` serilerine `class` etiketi eklendi; adı aynı, `{queue="platform"}` sorgusu çalışır.

## Bozma

Her satır tek başına bozuldu, ilgili testler koşuldu, sonra geri alındı.

| Bozma | Sonuç (düşen test) |
|---|---|
| P2P önceliği yok | kırmızı (4) |
| toplam < 10 denetimi yok (başlangıç) | kırmızı (2) |
| pazar yeri sınırı yok (başlangıç) | kırmızı (2) |
| sınıf sırası yok | kırmızı (1) |
| 10 sn kesme yok | kırmızı (1) |
| P2P bütçesi pazar yerini de sayar | kırmızı (2) |
| onaya ayrılan yer yok | kırmızı (8) |
| ortak yer sınırı yok | kırmızı (4) |
| 10 dk / 1 saat sınırı yok | kırmızı (1) |
| ayrılan yer sayılmaz | kırmızı (4) |
| P2P beklerken ayırma verilir | kırmızı (1) |
| tek kullanım denetimi yok | kırmızı (2) |
| hesap eşleşme denetimi yok | kırmızı (2) |
| engel ayırmayı kapatmaz | kırmızı (2) |
| engel süresi büyümez | kırmızı (1) |
| başarı engeli sıfırlamaz | kırmızı (1) |
| bekleyen okuma engelde reddedilmez | kırmızı (1) |
| 429 ayırt edilmez (envanter) | kırmızı (2) |
| 429 ayırt edilmez (takas kısıtı) | kırmızı (2) |
| eksik örnek temiz sayılır (⚠) | kırmızı (1) |
| pazar yeri sayfası yeniden denenir | kırmızı (2) |
| tek okuma birleştirme yok | kırmızı (1) |
| ayırmasız sınıf P2P sayılır | kırmızı (1) |
| platform: sınıf yok sayılır | kırmızı (3) |
| platform: sınıf kuyruğa taşınmaz | kırmızı (1) |
| ayırma kimliği loglanır | kırmızı (1) |

26 bozmanın 26'sı kırmızı.

## Testler

| Ne | Sonuç |
|---|---|
| `sidecar-steam` vitest | 482/482 (55 yeni) |
| Tip denetimi, eslint, prettier | temiz |
| Backend, CI birim süzgeci | 3.491/3.491 (`Skinora.Notifications.Tests` içindeki 16 test SQL Server istiyor; LocalDB ile koşuldu). Backend kodu değişmedi |
| `scripts/grafana/dashboard-metrics.test.mjs` | 18/18 |

Yeniden üretim testi yok: görev hata düzeltmesi değil.

## Emin olmadıklarım

1. **P2P önbelleği (⚠).** 05 §12.9 "her sonuç önbelleğe yazılır" diyordu. Pazar yeri okumasını P2P'nin 2 dakikalık önbelleğine **yazmadım**: yazılsaydı aynı P2P okuması pazar yeri açıkken farklı cevap verebilirdi. 05 buna göre netleştirildi; sonucu backend saklar (T186).
2. **24 saatlik temiz kaydı (⚠ PARA).** P2P de bu kayda güveniyor. Backend'in "eksik örnek 1" beyanıyla yazılmasın diye, yalnız bütün örnekler tek çağrıda okunduysa yazılıyor. Parça parça tamamlanan denetimi T186 kendi kaydında tutmalı.
3. **Platform kuyruğunda pazar yerine 6 istek/dk sınırı (⚠ PARA) belgede yoktu, ben koydum.** Sınırsız olsaydı pazar yeri 12'lik hakkı doldurup P2P'nin teslim ve mutabakat okumasını reddettirebilirdi. P2P artık yalnız kendi isteklerini sayıyor; toplam en çok 18, ölçülmüş temiz hız 20.
4. **Pencere açıkken gelen P2P 429'u da süreyi katlıyor.** Belgedeki "üst üste engel" sözünün düz okunuşu; yoğun P2P'de pencere çabuk 30 dakikaya çıkabilir, ilk başarılı P2P okuması kapatır.
5. **Yeni 409 `RESERVATION_MISMATCH` ve 400 hâlleri** 08'de yoktu; eklendi.
6. **Saatte 12 arka plan sınırı serviste sabit**, ayar ise 120'ye kadar çıkabiliyor: backlog `BackgroundReadLimitNotInContract`.
7. Pazar yeri okumaları Community sağlık sayacına yazılmıyor: pazar yeri hatası P2P sürelerini donduran yoklamayı etkilemesin.

## Bilinen sınırlar

- Ayırmalar bellektedir; servis yeniden başlarsa kaybolur, okuma "okunamadı" olur.
- Sahte Steam servisinde ayırma ucu yok: backlog `SteamFakeHasNoReservations` (T186).
- İkinci okuma hesabı T187'dedir.

## Güvenlik

Yeni uç `X-Internal-Key` arkasında. Girdi doğrulanıyor (SteamID, sınıf, sayı aralıkları, UUID). Yeni bağımlılık ve sır yok.

## Gerçek uç

**Yöneticide.** Dış isteği atan kod değişti; talimat gereği Steam'e istek atılmadı. P2P isteğinin adresi ve başlıkları aynı; pazar yeri isteği aynı adres ve başlıkları kullanır, ek olarak yalnız istek iptal sinyali taşır. Doğrulamadan önce bir P2P okuması ve bir ayırmalı okuma gerçek uca gitmeli. Ö1 ölçümü T217'dedir.

## Notlar

- Working tree: temiz (ayrı çalışma ağacı).
- Main CI: 52193015584, 52193015538, 52189704447 — üçü de success.
- Dış varsayım: Node 20'de `AbortSignal.any` (20.3+) — Dockerfile `node:20-alpine`. Yerel testler ve CI Node 24 kullanıyor; imajın Node 20'si **testlerle sınanmadı**.
- Yapım iki kez kesildi. İkinci kesintide `PlatformAccountQueue.ts`'te yarım kalmış bir bozma vardı; geri alındı ve bozmalar baştan koşuldu.

## Commit & PR

- Dal: `task/T185-steam-kuyruk-siniflari` · kod `db386354`
- PR: #@@PR@@
