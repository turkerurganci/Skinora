# T185 — Steam envanter kuyruğunun sınıfları ve engelin ayırt edilmesi

**Faz:** F10 (G1) | **Durum:** ✓ Tamamlandı — doğrulama tur 2 PASS | **Tarih:** 2026-12-28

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
| `tools/measureInventoryRate.ts` (yeni, tur 1 düzeltmesi) | Ö1 ölçüm aracı; Steam'e karşı **çalıştırılmadı** (T217) |

## Kabul kriterleri

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Altı sınıf, ayırma ucu, kısmi ayırma | ✓ | `CommunityReadQueue.test.ts` "reservations", `marketReads.test.ts` |
| 2 | Sınıfsız istek değişmez | ✓ | Aynı senaryo eski `RateLimitedQueue` ve yeni kuyrukla sahte saatte oynatıldı: o senaryoda istekler, anları, cevaplar ve önbellek aynı. Genelde P2P isteği en çok ~10 ms erken başlayabilir (yeni kuyruk zamanlayıcı payını beklemez; doğrulamanın 60 rastgele senaryosunda en çok 9 ms); 60 saniyede 10 sınırı aşılmaz. Mevcut 427 test değiştirilmeden yeşil |
| 3 | Üç koşul, onaya ayrılan yer, ortak yer | ✓ | "when a marketplace read starts", "one place is kept for approval", "takes the one shared place" |
| 4 | Sürekli P2P yükünde gecikme en çok bir istek | ✓ (istek başına; çok istekli işlemde birikir) | Pazar yeri isteği asılı kalırken 20 P2P okuması, pazar yersiz koşuyla karşılaştırıldı: en çok 10 sn (+10 ms zamanlayıcı payı) |
| 5 | Çok sayfa, tek okuma, 20 / 10 sn | ✓ | 10 sayfa okunur, 11 sayfa okunamadı; iki okuma tek istek; süre testleri. Birleşen takas denetiminde örnek bir kez sayılır (tur 1, S1-1) |
| 6 | 429 iki uçta ayrı kod, pencere büyür ve sıfırlanır | ✓ | 240 → 480 → 960 → 1.800 → 1.800; başarı sıfırlar; P2P uçlarında da kod + `retryAfterSeconds` |
| 7 | Platform kuyruğu `queueClass` alır | ✓ | `PlatformAccountQueueClasses.test.ts`, `marketReads.test.ts` |
| 8 | Ölçümler sınıf ve sonuca göre; Ö1'in ölçüm betiği | ✓ | Anonim kuyruk: `CommunityReadQueue.test.ts`. Platform okuma sayacı: `platformMetrics.test.ts`, `marketReads.test.ts`. Betik: `measureInventoryRate.ts` + 25 test (tur 1'de yoktu, S3-1) |
| 9 | O1 (istisna 12), O3, O7 | ✓ | Aşağıdaki iki bölüm |

O kuralları (O3 belge, O7 log): 05 v3.67, 08 v3.72, DEPLOY_RUNBOOK §Q.7 ve plan F10 v1.8 güncellendi. Log testi: ayırma kimliği hiçbir satırda yok; pazar yeri okumasının kendi satırlarında SteamID yok, yalnız gelen isteğin adres satırında var (bugünkü davranış).

## P2P'de değişen (02 §24.1)

Yalnız istisna 12: Steam 429 verdiğinde envanter ve takas kısıtı uçlarının 503 cevabında `code` artık `STEAM_RATE_LIMITED` ve `retryAfterSeconds` var. HTTP durumu, `visibility`, hata metni ve üç deneme aynı. Backend bu iki uçta yalnız HTTP durumuna bakıyor (`HttpSteamSidecarInventoryClient`, `HttpSteamAccountLimitedClient` okundu), yani sonuç yine "okunamadı". **Değişen mevcut test: yok.**

Ölçümde `skinora_steam_queue_depth` serilerine `class` etiketi eklendi; adı aynı, `{queue="platform"}` sorgusu çalışır. `skinora_steam_partner_inventory_reads_total` da `class` aldı; etiketsiz sorgu iki sınıfı ayrı seri olarak verir. Bu sayacı kullanan pano ya da alarm yok (arandı).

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

26 bozmanın 26'sı kırmızı. Doğrulama tur 1, bu listede olmayan üç korumanın testsiz olduğunu buldu; aşağıda.

## Doğrulama tur 1 (FAIL) ve düzeltmeler

Bakılan commit `d73894c9`. Düzeltme `18627ced`.

| Bulgu | Ne yapıldı |
|---|---|
| S3-1 Ö1'in ölçüm betiği yok, rapor da söylemiyor | `tools/measureInventoryRate.ts`: 4, 6, 10, 14 istek/dk; ilk 429'da durur, 2 dakikada bir yoklayarak kalkma süresini ölçer; JSONL + özet. `--confirm-live` olmadan istek atmaz; en çok 4.200 istek ve 540 dakika. Kullanım DEPLOY_RUNBOOK §Q.7. Kriter tablosuna 8 ve 9 eklendi |
| S1-1 Birleşen takas denetimi aynı örneği iki kez bildiriyor (⚠ PARA) | Katılan çağrı `samples: 0` + `joined: true` alır, `limited` ve hata kodu aynen gelir; örneği yalnız okumayı başlatan bildirir. 08 §11.2, 05 §12.9 ve T186 (3) aynı kurala bağlandı. Test: 1+1 ve 2+1 ayırmada bildirilen örneklerin toplamı = Steam'e giden istek |
| S4-1 10 sn bekleme istek başına | 08 §11.2 düzeltildi; T205 (3)'e birikme notu |
| S4-2 Üç koruma testsiz | Üçüne de test (`marketReads.test.ts`): eksik liste, ilk çağıranın ayrılması, anahtarsız ayırma |
| S4-3 Katılan okuma ilk ayırmanın süresine bağlı | 08 §11.2'ye yazıldı |
| S4-4 Platform okuma sayacı sınıfsız | `skinora_steam_partner_inventory_reads_total{class,result}`; sınıf yalnız `P2P` ya da `MARKET_VERIFY` |
| S4-5 Gerçek uç kanıtı dar | Kapandı (yönetici denemesi 2, "Gerçek uç"); dolu envanterle deneme yapılmadı |
| S4-6 "Birebir aynı" genel olarak doğru değil | Kriter 2'nin kanıtı ölçülen farkla yazıldı |

**Sınıfsız (P2P) cevap değişmedi:** `joined` yalnız `reservationId`'li takas denetiminde ve yalnız katılan çağrıda bulunur.

Bozmalar (her biri tek başına, sonra geri alındı):

| Bozma | Sonuç (düşen test) |
|---|---|
| katılan çağrı okumadığı örneği bildirir (⚠) | kırmızı (4) |
| katılan çağrı işaretlenmez | kırmızı (4) |
| başlatan çağrı katılan sayılır | kırmızı (7) |
| pazar yerinde eksik liste kabul edilir (S4-2a) | kırmızı (1) |
| ilk ayrılan, ortak okumayı durdurur (S4-2b) | kırmızı (1) |
| ayırma ucu kimlik doğrulamasının dışında (S4-2c) | kırmızı (1) |
| platform sonucu sınıfsız bildirilir | kırmızı (1) |
| sayaçta `class` etiketi yok | kırmızı (1) |
| araç: onaysız istek atar | kırmızı (1) |
| araç: 429'dan sonra hızlar sürer | kırmızı (4) |
| araç: istek sınırı yok | kırmızı (2) |
| araç: süre sınırı yok | kırmızı (1) |
| araç: üst sınırlar yükseltilebilir | kırmızı (2) |
| araç: hata "engel kalktı" sayılır | kırmızı (1) |
| araç: yavaş cevaptan sonra istekler yığılır | kırmızı (1) |
| araç: asılı istek kesilmez | kırmızı (1) |
| araç: sürekli hata durdurmaz | kırmızı (1) |
| araç: hata metni SteamID taşır | kırmızı (1) |
| araç: var olan dosyaya yazar | kırmızı (1) |

19 bozmanın 19'u kırmızı.

## Doğrulama

| Tur | Commit | Sonuç | Neden |
|---|---|---|---|
| 1 (2026-12-28) | `d73894c9` | ✗ FAIL | Ö1'in ölçüm betiği yoktu; birleşen takas denetimi aynı örneği iki kez bildiriyordu (⚠ PARA) |
| 2 (2026-12-28) | `5fdcbb5c` | ✓ PASS | S1–S3 yok, 8 × S4; dokuz kriter karşılanıyor |

**Tur 2 notlarının kapanışı** (aynı dalda; bu kapanış commit'i ayrıca doğrulanmadı; servis davranışı değişmedi, yalnız ölçüm aracı, testler ve belgeler):

| Not | Ne | Yapılan |
|---|---|---|
| 1 (S4) | Ctrl+C konteynerde aracı durdurmayabilirdi (PID 1) | Araç `SIGINT` ve `SIGTERM`'i yakalar: yeni istek atmaz, süren isteği keser, özeti (`stopped`) yazıp çıkar. §Q.7'ye `docker stop` / `docker kill` yolları |
| 2 (S4) | Runbook komutu rootless sunucuda `/root`'a bağlanırdı | §Q.7: `/home/skinora/measurements`, §K.10 kullanıcı düzeni. Sunucuda denenmedi |
| 3 (S4) | "Okuma başına tek istek" testi istek sayısına bakmıyordu | Sunucuya giden istek sayısı da denetleniyor |
| 4 (S4) | `index.ts` sınıf bağlantısı testsiz; eski test adı yanlış | Test adı düzeltildi; bağlantının sınanması plan T205 (3)'e yazıldı (burada test eklenmedi) |
| 5 (S4) | Yönlendirmeler sayılmıyordu | Araç yönlendirme izlemez; 3xx başarısız okumadır (`redirect`) |
| 6 (S4) | 240 sn yalnız kabaca ölçülür; 10 hata ölçümü bitirir | Plan T217 (1) |
| 7 (S4) | Servisin kendi okumaları ölçüme karışır | §Q.7: ölçüm boyunca `skinora_steam_queue_requests_total` kaydı |
| 8 (S4) | Gerçek uç kanıtı dar | Yönetici merge öncesi yeniler |

Kapanış bozmaları (her biri tek başına, sonra geri alındı):

| Bozma | Sonuç (düşen test) |
|---|---|
| araç: ikinci sayfa da okunur | kırmızı (1) |
| araç: yönlendirme izlenir | kırmızı (1) |
| araç: sinyaller yakalanmaz | kırmızı (2) |

## Testler

| Ne | Sonuç |
|---|---|
| `sidecar-steam` vitest | 515/515 (88 yeni; 28'i tur 1 düzeltmesinde, 5'i kapanışta) |
| Tip denetimi, eslint, prettier | temiz |
| Backend, CI birim süzgeci | 3.491/3.491 (`Skinora.Notifications.Tests` içindeki 16 test SQL Server istiyor; LocalDB ile koşuldu). Backend kodu değişmedi |
| `scripts/grafana/*.test.mjs` | 18/18 ve 21/21 |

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
- Pazar yeri isteğinin P2P'yi bekletmesi istek başına en çok 10 sn'dir ve çok istekli P2P işleminde birikir (08 §11.2; T205 hesaba katar).
- Katılan okuma ilk ayırmanın süresine bağlıdır (08 §11.2).
- Takas denetimini başlatan çağıran cevap gelmeden koparsa okuduğu örnek kimseye bildirilmez; yeniden okunur.

## Güvenlik

Yeni uç `X-Internal-Key` arkasında. Girdi doğrulanıyor (SteamID, sınıf, sayı aralıkları, UUID). Yeni bağımlılık ve sır yok.

## Gerçek uç

**Yöneticide.** Dış isteği atan kod değişti; talimat gereği Steam'e istek atılmadı. P2P isteğinin adresi ve başlıkları aynı; pazar yeri isteği aynı adres ve başlıkları kullanır, ek olarak yalnız istek iptal sinyali taşır. Doğrulamadan önce bir P2P okuması ve bir ayırmalı okuma gerçek uca gitmeli. Ö1 ölçümü T217'dedir.

Tur 1 bu kanıtı dar buldu (S4-5): denemenin çıktı dosyası yok, kuyruk ve ayırma yolundan geçmiyor, takas kısıtı okuması denenmemiş. Bu turda da Steam'e istek atılmadı; madde yönetici denemesi 2 ile kapandı (aşağıda).

**Yönetici denemesi 2 (2026-12-28 12:56, `5fdcbb5c`; tur 2 not 8):** dalın kuyruğu, yer ayırması ve takas denetimi gerçek Steam'e karşı iki hesapla, hesap başına 3 salt okur istekle çalıştırıldı. Altı profil isteğinin altısı HTTP 200; istekler 3 saniye arayla gitti. İki hesapta da denetimi başlatan çağrı `limited: false, samples: 3`, ona katılan çağrı `samples: 0, joined: true` aldı. Ayırma üç örneği verdi, envanter yerini vermedi (`MARKET_BUY` onaya ayrılan yeri kullanamaz: beklenen kısmi ayırma). Çıktı yöneticinin devir klasöründe (`T185-live-read-2.out.txt`). Kapanış commit'i bu yolu değiştirmez. **Bakılmadı:** dolu envanter, Steam'in gerçek 429 cevabı.

## Notlar

- Working tree: temiz (ayrı çalışma ağacı).
- Main CI: 52193015584, 52193015538, 52189704447 — üçü de success.
- Dış varsayım: Node 20'de `AbortSignal.any` (20.3+) — Dockerfile `node:20-alpine`. Yerel testler ve CI Node 24 kullanıyor. Doğrulama tur 1 kuyruk, okuma ve uç testlerini Node 20.20.2'de koştu (157/157); doğrulama tur 2 ölçüm aracını da Node 20.20.2'de koştu. Kapanışta eklenen durdurma ve yönlendirme testleri yalnız Node 24'te koştu.
- Yapım iki kez kesildi. İkinci kesintide `PlatformAccountQueue.ts`'te yarım kalmış bir bozma vardı; geri alındı ve bozmalar baştan koşuldu.

## Commit & PR

- Dal: `task/T185-steam-kuyruk-siniflari` · kod `db386354`, tur 1 düzeltmesi `18627ced` · kapanış: tur 2 notları ve belgeler (sonraki commit)
- PR: #431
