# T180 — Ethereum kota sayacı, kota alarmı ve mutabakat sıklığı; günlük defter mutabakatı bütün adresleri okur (⚠ PARA)

**Faz:** F10 | **Durum:** ⏳ Devam ediyor (yapım bitti, bağımsız doğrulama bekliyor) | **Tarih:** 2026-12-28

---

## Sorun

1. Günlük defter mutabakatı ağ başına yalnız en eski 98 adrese bakıyordu. 99. ve sonraki adreslerdeki para farkı hiç görülmüyordu.
2. Ethereum sağlayıcısının aylık kotası (ücretsiz plan, 30 M CU) izlenmiyordu; bittiğini ancak ağ donunca öğrenirdik.
3. Saatlik bakiye mutabakatı bu kotayı pazar yeri açılınca doldururdu. Proje sahibi kararı (2026-12-27): ücretsiz planda kalınır, mutabakat 6 saatte bir.

## Yeniden üretim

Commit `38c23db1`: yalnız test, üretim kodu `origin/main` (`15a6946d`) ile aynı. 250 adres, sapma 99., 175. ve 250. sırada (Ethereum) ve 250. sırada (TRON): **4 / 4 kırmızı** (beklenen 1 uyuşmazlık, bulunan 0). Düzeltmeden sonra dördü de yeşil.

## Yapılanlar

**Defter mutabakatı (backend, `ReconciliationService`):**
- Adresler `Id` sırasıyla 98'lik sayfalarda sonuna kadar okunur. İmleç son okunan `Id`'dir (offset değil), bu yüzden tur sırasında eklenen ya da izlemesi biten adres başka bir adresi atlatmaz.
- Her parça, cevabı gelir gelmez defterle karşılaştırılır. Farklar bellekte bekler, bütün sayfalar ve cüzdanlar bitince yazılır.
- Düşen parça 30 saniye arayla en çok 2 kez yeniden okunur. Yine düşerse ya da tur yarıda kesilirse o ağ için hiçbir sonuç yazılmaz; öteki ağın turu sürer.
- Tur bir saati geçerse `reconciliation-run-too-long` (uyarı, para). Tur sürerken de çalar.
- Yalnız okur: ödeme yollarına bağlı hiçbir çağrı yok.

**Kota (Ethereum servisi):**
- `skinora_ethereum_rpc_compute_units_total{provider,method}` istek gönderilmeden hemen önce artar; başarısız ve yeniden denenen çağrı da sayılır.
- `skinora_ethereum_rpc_quota_rejections_total{provider}` (HTTP 429 ya da gövdedeki kota hatası) ve `skinora_ethereum_rpc_monthly_compute_unit_budget{provider}` (`ETHEREUM_RPC_MONTHLY_CU_BUDGET`, varsayılan 30.000.000).
- İki para alarmı: `ethereum-quota-projection` (son 24 saat × 30, bütçenin %80'ini 1 saat aşarsa, uyarı) ve `ethereum-quota-rejections` (birincilin ilk reddi, kritik).

**6 saatlik bakiye mutabakatı:**
- Varsayılan 21.600.000 servis ayarında, `docker-compose.yml`'de ve `.env.example`'da birlikte değişti; üçünü bağlayan test var.
- Atlanan ya da beklenmedik hatayla kopan tur 1 saat sonra yeniden denenir.
- Bakiye uyuşmazlığı ve yerel ETH alarmlarının penceresi 2 saatten 7 saate çıktı. Alarm, pano, ayar ve runbook metinleri 6 saate göre düzeltildi.

**Veritabanı geçişi yok.**

## Sabit yük sayımı (kriter 4)

**Taklitle yapıldı:** servis varsayılan ayarlarla, sahte RPC sağlayıcısı ve hızlandırılmış saatle çalıştırıldı, giden istekler yönteme göre sayıldı (`sidecar-ethereum/src/rpcFixedLoad.test.ts`). Gerçek sağlayıcıya bağlanılmadı, sır okunmadı. **Sağlayıcının gerçekte faturaladığı CU ölçülmedi** (08 §11.10, Ö5; yayından sonra 7 günlük karşılaştırma).

| Yöntem | 1 saatte istek | CU |
|---|---|---|
| `eth_getBlockByNumber` | 132 | 2.640 |
| `eth_getLogs` | 80 | 4.800 |
| `eth_getBalance` | 28 | 560 |
| `eth_call` | 32 | 832 |
| **Toplam** | 272 | **8.832** |

O saate 10 baş ilerlemesi düştü (ortalama 9,4), bu yüzden aylık sayı 24 saatlik koşudan alındı: 204.768 CU / gün = **6,14 M / ay**. Servisin kendi sayacı aynı sayıyı verdi.

| | 08'de yazan | Sayılan |
|---|---|---|
| Baş okuması | 1,73 M | 1,73 M |
| Ödeme taraması | 3,24 M | 3,24 M |
| Cüzdan bakiyesi + USDT anahtarları | 0,97 M | 0,97 M |
| Ağ ücreti okumaları | 0,43 M | 0 (kodda zamanlayıcısı yok) |
| Sıcak cüzdan izleyicisi (15 dk) | yazmıyordu | 0,21 M |
| **Toplam** | **~6,4 M** | **~6,1 M** |

08 §11.6 düzeltildi. Kapasite tablosu eski (yüksek) sayıyla hesaplı kaldı; en çok ~%5 ihtiyatlıdır, belgede yazılı. Adres başına 72 CU / tur da sayımla doğrulandı.

## Kabul kriterleri

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | CU sayacı; başarısız ve yinelenen çağrı da | ✓ | `RpcClient.quota.test.ts` (5 sayım testi) |
| 2 | Bütçe ayarı, iki para alarmı, eşiğin iki yanı | ✓ | `RpcClient.quota.test.ts`, `quotaSettings.test.ts`; ayrıca promtool ile gerçek ifadeler (aşağıda) |
| 3 | 6 saat üç dosyada birlikte; `.env` kurulum notu; 14 sa sessiz, 16 sa çalar; algılama aynı | ✓ | `quotaSettings.test.ts`, `Reconciler.schedule.test.ts`; DEPLOY_RUNBOOK §B, §K.10 |
| 4 | 1 saatlik ölçüm, 08 ile karşılaştırma | ✓ (taklitle) | Yukarıdaki bölüm; 08 §11.6 düzeltildi |
| 5 | 98 sınırı kalktı, `Id` sırası, sonuç en sonda | ✓ | `ReconciliationPagingTests`, `ReconciliationAllAddressesTests` (SQL Server) |
| 6 | 250 adres, 98'den sonraki sapma; bozma | ✓ | `A_Deviation_After_The_98th…` (4); bozma B1 |
| 7 | Düşen parça 2 kez, 30 sn arayla; uydurma yok | ✓ | `A_Failed_Chunk…`, `A_Chunk_That_Fails_Three_Times…`, `Host_Reads_A_Failed_Chunk_Again` |
| 8 | Bir saati geçen tura uyarı | ✓ | `ReconciliationRunDurationTests` (3.600 sessiz, 3.601 çalar) |
| 9 | Ödeme başlatmaz, durdurmaz | ✓ | `The_Round_Changes_No_Transaction_Deposit_Or_Transfer…` |
| 10 | Atlanan tur 1 saat sonra (öneri — ⚠) | ✓ | `Reconciler.schedule.test.ts` |
| 11 | 7 saatlik pencere (öneri — ⚠), metinler | ✓ | `Reconciler.schedule.test.ts`; promtool: 6,5 saatte açık, 7 sa 20 dk'da kapalı |
| 12 | O1, O3 | ✓ | Aşağıda; 02 v5.11, 05 v3.71, 08 v3.77, DEPLOY_RUNBOOK |

**İstenen özel hâller:** tur sırasında yeni adres (`A_Deposit_Created_During…`, SQL Server'da `Deposits_Created_During…`), izlemesi biten adres (`Deposits_Stopped_During…`), bir ağın düşmesi (`A_Network_That_Drops_Mid_Round…`), turun kesilmesi (`A_Round_Cancelled_Half_Way…`, `A_Round_That_Breaks_Half_Way…`). Hiçbirinde uyuşmazlık yazılmaz.

## Bozmalar

Her satırda tek denetim çıkarıldı, ilgili testler koşuldu, dosya geri alındı. **28 / 28 kırmızı.** B6 ilk koşuda yeşil kaldı (iptal, yeniden deneme beklemesinde zaten yakalanıyordu); son izinli okumadaki iptal için test eklendi ve kırmızıya döndü.

| # | Bozma | Kırmızı |
|---|---|---|
| B1 | Yalnız ilk sayfa okunur (eski sınır) | 17 / 79 |
| B2 | İmleç yerine offset | 3 / 79 |
| B3 | `Id` yerine oluşturma zamanı sırası | 14 / 79 |
| B4 | Sapma tur bitmeden yazılır | 6 / 79 |
| B5 | Düşen parça atlanır, tur sürer | 5 / 79 |
| B6 | İptal denetimi yok | 1 / 80 |
| B7 | Parça yeniden okunmaz | 2 / 79 |
| B8 | 30 sn yerine beklemeden | 2 / 79 |
| B9 | Uygulama yeniden okuma kuralını kaydetmez | 1 / 79 |
| B10 | Tur süresi ölçülmez | 4 / 80 |
| B11 | Tur bitişi yayımlanmaz | 1 / 80 |
| B12 | Cüzdanlar yalnız ilk istekte aranır | 1 / 80 |
| B13 | Süre eşiği 3.600 → 7.200 | 1 / 80 |
| S1 | Başarısız çağrı sayılmaz | kırmızı |
| S2, S3 | HTTP 429 / gövdedeki kota hatası sayılmaz | kırmızı |
| S4 | Aralık reddi kota sayılır | kırmızı |
| S5 | Red sayacı 0'dan başlamaz | kırmızı |
| S6, S7, S8 | Aralık servis / compose / `.env.example`'da 1 saatte kalır | kırmızı |
| S9 | Atlanan tur 6 saat bekler | 2 / 49 |
| S10 | Beklenmedik hatada tur yeniden kurulmaz | 1 / 49 |
| S11 | Bütçe serisi yayımlanmaz | 1 / 49 |
| S12 | Kota penceresi 24 sa → 1 sa | 1 / 49 |
| S13, S14 | Uyuşmazlık / yerel ETH penceresi yine 2 saat | 1 / 49'ar |
| S15 | Baş okuması 30 → 60 sn | kırmızı |

**Alarm ifadeleri gerçek Prometheus kural motoruyla da denendi** (promtool 2.53.3, repodaki ifadeler; betik repoda değil): 11 senaryo, eşiklerin iki yanı. Kota %79,2 sessiz / %80,8 çalar; ilk 429 çalar, yedeğinki çalmaz; tur 3.600 sessiz / 3.601 çalar; bayatlama 14 sa sessiz / 16 sa çalar.

## Test sonuçları

| Küme | Sonuç |
|---|---|
| Bütün birim testleri (CI süzgeci, Release) | 3.537 / 3.537 |
| Entegrasyon, API projesi (LocalDB) | 1.208 / 1.208 |
| Ethereum servisi: vitest | 997 / 997 |
| Ethereum servisi: eslint, prettier, `tsc --noEmit` | temiz |
| Pano–metrik denetimi (`scripts/grafana`) | 18 / 18 |

Transactions ve Shared modüllerinde yalnız yorum değişti; onların entegrasyon testleri koşulmadı, CI'a kaldı. Docker isteyen testler de CI'a kaldı.

## Değişen mevcut testler

| Dosya | Ne | Gerekçe |
|---|---|---|
| `NotificationAlertingProvisioningTests.cs` | Para kuralı 37 → 40, üç kural adı | 05 §12.2'nin izin verdiği dosya |
| `sidecar-ethereum/src/config/composeWiring.test.ts` | Yeni ayar için bir satır | Var olan koruma testi her yeni ayarı listede ister; eski satırlar aynı |

P2P'nin geri kalan testleri değiştirilmeden geçiyor (O1).

## Emin olmadıklarım ve bilinen sınırlar

1. **Kapsam dışı kusur, düzeltilmedi (backlog 🟡 `LabelledCounterMissesFirstEvent`, ⚠ PARA görünürlüğü):** Ethereum servisi yeniden başladıktan sonraki **ilk** bakiye uyuşmazlığı `ethereum-deposit-balance-mismatch` alarmını çaldırmaz; sayaç 0'dan başlatılmıyor. T151'den beri böyle; promtool ile gösterildi. Mutabakat seyrekleştiği için önemi arttı. Bu görevin kendi sayaçları 0'dan başlar.
2. **Süre iki ağın toplamıdır.** Kriter "tur bir saati geçerse" diyor; ağ başına değil bütün tur ölçüldü (daha erken uyarır).
3. **İmlecin gerisine düşen yeni adres** o tur okunmaz, ertesi gün okunur. Kimlikler rastgele olduğu için kaçınılmaz.
4. **İki tur üst üste binebilir** (backlog ⚪ `LedgerReconciliationRunsMayOverlap`): eşzamanlılık kilidi yok, eskiden de yoktu; tur uzadığı için olasılığı arttı. Para etkilenmez.
5. **Kota reddinin gövde metinleri belgelerden alındı**, gerçek redde görülmedi. HTTP 429 yolu kesindir.
6. **429 alan istek de CU sayılır.** Sağlayıcı büyük olasılıkla onu faturalamaz (tahmin); sayım bu yüzden biraz yüksek kalabilir, güvenli yön.
7. **Atlanan turdan sonra iki tur arası 7 saati aşabilir;** o durumda uyuşmazlık alarmı kısa süre kapanıp yeniden açılabilir.
8. **6 saat içinde izlemesi biten adres** son kez bakiye mutabakatına girmeyebilir (eskiden 1 saatlik pencereydi). Günlük defter mutabakatı yalnız izlenen adresleri okuduğu için onu da görmez. Sahibin 6 saat kararının sonucudur.
9. **Bakiye mutabakatı turunda beklenmedik hata** artık yakalanır, sayılır ve 1 saat sonra yeniden denenir; önceden yakalanmıyordu.

## Gerçek uç

Yok. Sağlayıcıya giden isteklerin içeriği, adresi ve başlıkları değişmedi; yalnız sayılıyor. Zincire, sağlayıcıya, sunucuya bağlanılmadı.

## Dış varsayımlar

- Yöntem başına CU değerleri sağlayıcının belgesindendir (T142; 08 §3.7.1). Gerçek fatura Ö5'te karşılaştırılır.
- Ücretsiz plan ayda 30 M CU ve saniyede 300 CU (aynı belge).

## Altyapı

- Migration: yok.
- Ayar: yeni `ETHEREUM_RPC_MONTHLY_CU_BUDGET`; `ETHEREUM_RECONCILIATION_INTERVAL_MS` varsayılanı değişti.
- **Kurulum notu (DEPLOY_RUNBOOK §K.10):** sunucunun `.env`'inde `ETHEREUM_RECONCILIATION_INTERVAL_MS=3600000` yazıyorsa değiştirilir ya da silinir, yoksa yeni varsayılanı sessizce ezer. Grafana yeniden başlatılır.

## Başlangıç durumu

Çalışma ağacı temizdi. Main'in son bitmiş üç CI koşusu yeşildi: 52374808016, 52362570953, 52362570693. Bağımlılık T172t ✓ (PR #429).

## Commit'ler ve PR

`38c23db1` yeniden üretim · `c7f8b874` kod ve testler · belgeler sonraki commit'te · PR #@@PR@@
