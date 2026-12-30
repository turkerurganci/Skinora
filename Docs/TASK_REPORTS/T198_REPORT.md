# T198 — Ethereum servisi okunup kabul edilen son blok zamanını ve imza tavanının kalanını bildirir (⚠ PARA)

**Faz:** F10 | **Durum:** ⏳ Devam ediyor — doğrulama bekliyor | **Tarih:** 2026-12-30

---

## Yapılan İşler

- **İlerleme ucu** (`POST /api/monitor/progress`, 08 §11.4). Adres başına durum ve "T anına kadar gelen her ödeme backend'e kabul ettirildi" sözü. Bellekten cevap verir, sağlayıcıya istek atmaz (`monitor/MonitorProgress.ts`, `api/progressHandler.ts`).
- **Tavan ucu** (`GET /api/transfer/outflow-capacity`, 08 §11.5). Hesap `TransferGuard.hotWalletOutflow`'dadır; imza anındaki denetim de aynı metodu çağırır.
- **Bildirimin sonucu okunur.** `WebhookClient` 200 cevabının `data.result` alanını çağırana verir. Teslim ve yeniden deneme yolu aynıdır; sonuç yalnız ilerleme değerinde ve ölçümde kullanılır.
- **Ölçüm ve alarm.** `skinora_ethereum_monitor_refused_events{token_class}` ve `ethereum-monitor-refused-events` (kritik, para).
- **Backend istemcisi.** `IBlockchainSidecarClient.ReadMonitorProgressAsync` ve `ReadOutflowCapacityAsync`. Okunamayan her cevap "bekle" / "yer yok"tur; başka ağın cevabı ayrıca para alarmı verir (`blockchain.service-wrong-network`).
- **Sahte servis ve sözleşme.** `sidecar-fake` iki ucu da Ethereum için sunar; örnekler `sidecar-ethereum/contracts/` altında ve üç taraf da aynı dosyaları okur.
- Geçiş, ayar, ortam değişkeni ve paket değişikliği yok. Bu iki değeri kullanan karar henüz yok (T199, T201).

## Zaman hangi bloktan gelir

Zaman, taramanın **bitirdiği** son `finalized` başın kendi zamanıdır; son blokun ya da servisin saatinin zamanı değildir. Baş, o bloğa kadarki bütün bildirimler sonuçlandıktan sonra yazılır. Adresin kesintisiz okunduğu blok bu başın gerisindeyse cevap `OK` olmaz.

| Olay | Ne olur |
|---|---|
| Bildirim teslim edilemedi (bağlantı yok, 5xx, 401, 408, 429) | İmleç ilerlemez, zaman eskisinde kalır |
| Bildirimin yarısı kabul edildi (`PaymentDetected` evet, `PaymentConfirmed` hayır) | Zaman ilerlemez |
| Beklenen token'ın bildirimi reddedildi | `REFUSED_EVENT`; ancak servis yeniden başlayınca kalkar |
| Kesinleşmemiş blokta reorg | Etkisi yok, o bloklar hiç okunmaz |
| Kesinleşmiş blokta çelişki | Bütün adresler yeniden başlatılana kadar `CATCHING_UP` |
| Servis yeniden başladı | `NOT_WATCHED` → `CATCHING_UP` → geçmiş baştan okununca `OK` |

## Kararlar

Hepsi öneriyle kaydedildi (⚠), 08 §11.4 ve §11.5'e yazıldı.

1. **Başlangıç bloğu kayıtsız adres hiç `OK` olmaz.** Geçmişinin okunduğu bilinemez. Sipariş bekler; T199'un 60 dakikalık alarmı gösterir.
2. **Bakiye açığı `OK`'i geri alır.** 6 saatlik mutabakat açıklanamayan fark bulduysa bir ödeme kaçmıştır.
3. **Sağlayıcı kendisiyle çelişirse servis kendiliğinden düzelmez.** Hangi okumanın doğru olduğu bilinemez; yeniden başlatma baştan okur.
4. **Tavan ucu imzadan sıkı sayar.** 24 saatten önce imzalanıp bloğa girdiği bilinmeyen gönderim ve kesinleşmemiş geri dönüş `inFlight`'ta kalır. İmza anındaki denetim değişmedi.
5. **Günlüğe güvenilemiyorsa sayı verilmez.** Nonce kuralı, kesinleşmemiş onaylı nonce ve son 24 saatin nonce çakışması 503 `OUTFLOW_HISTORY_INCOMPLETE` döner. Bedeli soru başına iki okuma: sürekli aday varken ayda en çok ~1,7 M CU (hesap; 08 §11.5 ve §11.6 güncellendi).
6. **60 saniye ve saat farkı kuralı ilerleme ucunda da var.** 08 bunu yalnız tavan için istiyordu; eski cevap iptal kararında da kullanılmamalı.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | İlerleme ucu, dört durum, sağlayıcıya istek yok | ✓ | `answers the four states exactly as contracts/monitor-progress/response.json`; `asks the provider nothing, whatever the state` |
| 2 | Ö7 sahte zincir testi | ✓ | `MonitorProgress.test.ts` (54): geciken, bölünen, reddedilen bildirim; `holds over 60 stories…` her adımı, zinciri ve backend'in kabul ettiklerini bilen denetçiyle karşılaştırır |
| 3 | Yalnız beklenen token kilitler | ✓ | `%s on payment.detected` / `… confirmed only` (her ret biçimi); reddedilen çöp ve yanlış token'da değer ilerler; `a refused junk token beside a refused payment…`. P2P yolu: mevcut testler değişmeden geçer |
| 4 | Ölçüm, para alarmı, yeniden başlatınca baştan okuma | ✓ | `alertRuleWiring.test.ts` gerçek `rules.yml`'i okur; `NotificationAlertingProvisioningTests`; `clears a refusal: the deposit is read from its start again` |
| 5 | `NOT_WATCHED` → `CATCHING_UP`, yanlış `OK` yok | ✓ | `NOT_WATCHED → CATCHING_UP → OK; the old payment is delivered again before the first OK` |
| 6 | Backend istemcisi: ilerleme | ✓ | `MonitorProgressAndCapacityContractTests` |
| 7 | Tavan ucu, tek hesap | ✓ | `answers exactly as contracts/outflow-capacity/response.json…`; denetim ve uç `hotWalletOutflow`'u çağırır |
| 8 | Kesinleşmiş blok, `inFlight`, kalan büyük değil | ✓ | `a send mined above the finalized block is in flight…`; `asked with exactly the remainder the signer agrees, whatever the mix of sends` (rastgele karışım) |
| 9 | İmza denetimi değişmez | ✓ | Mevcut `TransferGuard` ve gönderim testleri değiştirilmeden geçer; `the capacity read does not change what the signer answers` |
| 10 | Üç 503 kodu | ✓ | `monitorProgressAndCapacity.test.ts` (her iç hata kodu), bayat ve okunmamış `finalized` |
| 11 | Backend istemcisi: tavan, yanlış ağ alarmı | ✓ | `MonitorProgressAndCapacityContractTests`; `BlockchainServiceRegistryWiringTests` alarmın üretim bağlantısını sınar |
| 12 | O1, O3, O7 | ✓ | P2P davranışı aynı; belgeler bu PR'da; loglarda yalnız zincir adresi ve işlem kimliği var |

**İstemcinin saydığı başarısız cevaplar:** cevap yok, zaman aşımı, 4xx, 5xx, bozuk ya da yarım gövdeli 200, ağ adı yok, yanlış ağ, eski cevap, ileri saat, eksik adres, iki kez geçen adres, tanınmayan durum, saat dilimsiz zaman, `readAt`'ten ileri zaman; tavanda ayrıca yanlış token, yanlış pencere, bozuk sayı ve kalanı tutmayan parçalar.

## Bozma denemeleri

Her bozma ayrı uygulandı, test koşuldu, geri alındı.

| # | Bozma | Kırmızı |
|---|---|---|
| S1 | Reddedilen bildirim kilitlemez | 21 |
| S2 | İmlecin gerisindeki adres `OK` sayılır | 2 |
| S4 | Bakiye açığına bakılmaz | 1 |
| S5 | Başlangıç bloğu bilinmeyen adres `OK` | 1 |
| S6 | Zaman taramadan önce ilerler | 1 |
| S7 | İleri zaman kabul edilir | 1 |
| S8 | Çelişen baş görülmez | 2 |
| S9 | `removed` kayıt kuşku doğurmaz | 1 |
| S10 | Aralık dışı kayıt kuşku doğurmaz | 1 |
| S11 | Okunamayan transfer kuşku doğurmaz | 1 |
| S12 | Her token kilitler | 2 |
| S13 | Yalnız teyit bildiriminin sonucu sayılır | 6 |
| S14 | Yalnız algılama bildiriminin sonucu sayılır | 5 |
| S15 | HTTP 200 kabul sayılır | 15 |
| S16 | Cevap gövdesinde süre sınırı yok | 1 |
| S17 | Mutabakat açığı adrese yazılmaz | 1 |
| S18 | Ölçüm artmaz | 1 |
| S19 | Ölçüm açılışta 0 yazılmaz | 1 |
| K1 | 24 saatten eski uçuştaki gönderim sayılmaz | 1 |
| K2 | Kesinleşmemiş geri dönüş düşülür | 1 |
| K3 | Günlük zincirden önce okunur | 1 |
| K4 | Tarama imleci geri gider | 1 |
| K5 | Nonce kuralı sorulmaz | 2 |
| K6 | Onaylı nonce'a bakılmaz | 1 |
| K7 | Yalnız ilk çakışmaya bakılır | 1 |
| K8 | `readAt` okumadan sonra alınır | 1 |
| K9 | Bayat `finalized` ile cevap verilir | 3 |
| K10 | Kalan eksiye iner | 1 |
| K11 | Günlük geride hatası `UNAVAILABLE` döner | 1 |
| B1 | Cevabın yaşına bakılmaz | 3 |
| B2 | Servisin ileri saati kabul edilir | 3 |
| B3 | `readAt`'ten ileri zaman kabul edilir | 1 |
| B4 | Backend saatinden ileri zaman kabul edilir | 1 |
| B5 | İki kez geçen adresin ilk cevabı kullanılır | 1 |
| B6 | `CATCHING_UP` `OK` sayılır | 2 |
| B7 | Tanınmayan durum `OK` sayılır | 3 |
| B8 | Saat dilimsiz zaman kabul edilir | 2 |
| B9 | Parçalar kalanı vermese de kabul edilir | 2 |
| B10 | Bayat tavan cevabı kullanılır | 2 |
| B11 | Token'a bakılmaz | 2 |
| B12 | Pencereye bakılmaz | 2 |
| B13 | İşaretli ya da binlik ayraçlı sayı kabul edilir | 2 |
| B14 | Başka ağın cevabı kullanılır | 4 |
| B15 | Yanlış ağ alarm vermez | 1 |
| B16 | 200 dışı kodun gövdesi okunur | 14 |
| B17 | 100 adres sınırı yok | 1 |
| B18 | Üretim kaydı alarm gözlemcisini bağlamaz | 1 |
| B19 | Alarm kuralı para etiketsiz | 3 |

İlk koşuda bir bozma yeşil kaldı: "geçmiş şeridi okunuyor" koşulu. Koşul fazlalıktı (imleç koşulu aynı hâli kapsıyor); o ve bir fazla koşul daha koddan çıkarıldı, S2 kalan koşulla yeniden denendi. B3 de ilk koşuda yeşildi: örneklerde okuma anı ile saat aynıydı, iki kural ayrışmıyordu; `Progress_ATimeAfterTheRead_IsWait_EvenIfOurClockHasPassedIt` eklendi ve bozma yeniden denendi.

## Test Sonuçları

| Koşu | Sonuç |
|---|---|
| `sidecar-ethereum`: vitest, tamamı | 1190/1190 (49 dosya; görevden önce 1073, 45 dosya) |
| `sidecar-ethereum`, `sidecar-fake`: tip denetimi / biçim / lint | temiz / temiz / hata yok |
| `sidecar-fake`: vitest | 211/211 |
| Backend birim, bütün çözüm (CI "3. Unit test" süzgeci) | 3980/3981; düşen tek test eski ve zamana bağlı (aşağıda). `Skinora.API.Tests` birimleri yeniden koşuldu: 765/765 |
| Backend sözleşme, `MonitorProgressAndCapacityContractTests` | 100/100 |
| Backend entegrasyon (gerçek SQL Server): `MoneyAlarmCompositionTests`, `NetworkQueueIsolationTests`, `ReconciliationAllAddressesTests` | 9/9 |
| Backend `Skinora.Transactions.Tests`: bütün sözleşme testleri ve `PostCancelRearmTests` (gerçek SQL Server) | 247/247 |
| `dotnet format Skinora.sln --verify-no-changes --severity error` | temiz |

`Skinora.API.Tests` ve `Skinora.Transactions.Tests` entegrasyonlarının tamamı koşulmadı; kesin sonuç CI'dadır.

**Düşen test:** `T158i_Ethereum_Balances_Run_Under_The_Chain_Read_Budget…`. Bütçe 3 saniye, sahte cevap 2 saniye; makine yük altındayken pay yetmedi (tahmin: süre iki zaman aşımına uyuyor). Sınıf ardından 8 kez geçti. Bu görevin değiştirdiği yoldan geçmiyor; test değiştirilmedi, backlog `BalanceBudgetTestUnderLoad` ⚪.

**Değişen mevcut testler:**

- `NotificationAlertingProvisioningTests.cs`: para kuralı listesine `ethereum-monitor-refused-events`, sayı 43 → 44. Değişen tek mevcut beklenti budur.
- Yalnız ekleme: `BlockchainServiceRegistryWiringTests.cs`, `alertRuleWiring.test.ts`, `contracts.test.ts` (yeni testler). `monitorHarness.ts`: sahte backend artık 200 cevabının `result`'ını döner (varsayılan `Applied`).

## Dış varsayım

Sağlayıcı ve `finalized` davranışı için yeni varsayım yok; 08 §3.7'deki ölçülmüş davranış kullanıldı. **Gerçek uç: yok** — uçlar iç uçlardır, zincir ve sağlayıcı testte taklittir.

## Commit & PR

- PR: #458 (taban `feature/pazar-yeri`)

## Notlar

**Emin olmadıklarım**

- **Sağlayıcı bir transferi hatasız ama eksik listede gizlerse** servis bunu o an anlayamaz; farkı yalnız 6 saatlik bakiye mutabakatı bulur. Backlog `ProviderOmittedLogsLookRead` 🟡; iptalden önce tek bakiye okuması T199'da karara bağlanmalı.
- **Servisin ve backend'in saati 60 saniyeden çok ayrışırsa** bütün siparişler ve ödemeler bekler. Yön güvenli, kendi alarmı yok; T199 ve T201'in bekleme alarmları gösterir.
- **Gövdesi okunamayan 200** gerçekte kabul edilmiş olabilir; adres yine `REFUSED_EVENT` olur ve servis yeniden başlatılana kadar bekler.
- **Yanlış ağ alarmı** yalnız başka ağ adı taşıyan 200 cevabında çalar. Ethereum adresinde TRON servisi varsa bugün 400 / 404 döner: cevap kullanılmaz ama bu alarm gelmez.
- **Kota:** tavan ucunun yükü belgedeki ~1,6 M'den ~3,4 M CU'ya çıktı (hesap, ölçülmedi).

**Başlangıç.** Çalışma ağacı temizdi (`2e3e8c72`). Bağımlılık T172t birleşmişti (#429). main'in son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`.
