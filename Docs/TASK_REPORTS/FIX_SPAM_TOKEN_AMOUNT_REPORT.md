# Çöp token düzeltmesi — Deftere sığmayan gelen transfer ödemelerin okunmasını durdurmaz (⚠ PARA)

**Faz:** F10 sırasında, görev dışı düzeltme | **Durum:** ✓ Tamamlandı — doğrulama tur 1 PASS (2026-12-31) | **Tarih:** 2026-12-30

---

## Sorun

Backend, tutar sütununun (`decimal(18,6)`) alamadığı bir gelen transferi kaydederken hata veriyor ve 500 dönüyordu. Zincir servisleri 5xx'i "sonra yeniden dene" diye okur. Yineleme bu hatayı düzeltemediği için bildirim sonsuza dek yineleniyordu. Tutarı, sahte token'da token'ı yapan belirler. T198 doğrulaması (tur 1, B-1) buldu.

| Servis | Düzeltmeden önce ölçülen etki |
|---|---|
| Ethereum | Okuma sırası bütün adreslerde ortaktır: sıra yerinde kalır, **başka** adrese gelen ödeme de bildirilmez (30 turda 30 deneme, 0 bildirim) |
| TRON, aktif izleme (basamak sayısı 18'den büyük sahte token) | Yalnız o adres: ödeme görülür ama **kesinleşmesi hiç bildirilmez**, sonradan gelen yanlış token görülmez |
| TRON, iptal sonrası izleme | Geç ödeme bildirilir; sonradan gelen yanlış token görülmez, adres saatte bir yerine her turda okunur |

Para kaybolmaz; ödemeler geç görülür, süre dolarsa sipariş ya da işlem yanlışlıkla iptal olabilir.

## Yapılan İşler

- **Backend, tek kural (`IncomingTransferLimits`):** satırın alamayacağı bildirim hiçbir şey okunmadan ve yazılmadan geri çevrilir: 200 ve `Invalid`. Dört gelen yol (ödeme, yanlış token, sahte token, geç ödeme) aynı metottan geçer. Sınırlar EF modelinden okunur; sütun değişirse kural da değişir. Tutar kırpılmaz, yerine sayı yazılmaz.
- **Log:** satır yazılmadığı için tek iz log'dur. Uyarı satırı ham tutarı, token adresini, hash'i, olay sırasını, iki adresi ve nedeni taşır.
- **TRON servisi:** sahte token'ın tutarı ayrı bir işlevle yazılır (`formatSpamTokenAmount`). 0–255 basamak (kontratın döndürebileceği bütün değerler) aynen yazılır. Doğru tutar yazılamıyorsa transfer bildirilmez, bir uyarı yazılır, tarama sürer. Beklenen ve izin listesindeki token'ların yolu (`formatTokenAmount`) değişmedi.
- **Ethereum servisi:** okuma, bildirme ve kilitleme yolu değişmedi. Üretim kodunda tek değişiklik `PaymentScanner.ts`'te çöp token reddinin log satırıdır (kapanış: uyarı düzeyi, ayrı metin); `metrics.ts`'te yalnız sayacın yorumu değişti. `PaymentScanner.ts`'teki yorum da düzeltildi: "çöp token siparişi açık tutamaz" sözü reddedilen bildirim içindir, hep 5xx alan bildirim için değildir. İlerleme ucunun testleri eklendi.
- **Alarm (`rules.yml`):** `ethereum-monitor-refused-events` sorgusu `spam_token` sınıfını saymaz; `expected` ve `wrong_token` aynen çalar (⚠ öneri).
- **Belge:** 08 §3.4 (yeni bölüm) ve §11.4, 05 §12.12, DEPLOY_RUNBOOK §J.2, backlog.

## Beklenen token'ın sığmayan tutarı sessiz geçer mi (talimat madde 3)

Kural ödemede de aynıdır: `Invalid`, satır yok. Servisin yaptığı:

1. `payment-detected` → 200 `Invalid`. Servis bunu teslim edilmiş sayar, yinelemez.
2. Ardından `payment-confirmed` gider → satır olmadığı için 200 `Unknown` (HTTP üzerinden ölçüldü). Sipariş ödeme beklemeye devam eder, aynı adrese gelen gerçek ödeme işlenir.
3. **Ethereum:** adres `REFUSED_EVENT` olur, sipariş iptal edilmez, `ethereum-monitor-refused-events` para alarmı gelir (T198; testle ölçüldü).
4. **TRON:** servis cevabın gövdesini okumaz; o anki tek iz backend'in uyarı log'udur. TRON'un ilerleme ucu T221'dedir.
5. **İki ağda** günlük defter mutabakatı adresin zincirdeki bakiyesini defterle karşılaştırır ve fark için kayıt ile alarm üretir (koddan okundu, bu tutarla denenmedi).

Gerçek USDT'de 10¹² ve üstü bir transfer beklenmez (tahmin: dolaşımdaki toplam bunun altındadır).

## Kalıcı 5xx üretebilecek öteki alanlar (talimat madde 4)

| Alan | Önce | Şimdi |
|---|---|---|
| Tutar sütundan büyük | 500 | 200 `Invalid` |
| 999.999.999.999,9999995 gibi, yuvarlanınca sığmayan | 500 (koddan) | 200 `Invalid` |
| `decimal` türüne sığmayan sayı | 200 `Invalid` | aynı, log'a token ve hash eklendi |
| 6 basamaktan uzun kesir | 6 basamağa yuvarlanır | aynı |
| 0 tutar | kaydedilir; iade açılmaz | aynı (kesinleşme dahil 5xx yok) |
| Hash > 100, adresler ve yazılan token adresi > 50 | 500 (koddan) | 200 `Invalid` |
| Olay sırası eksi (CHECK) | 500 (koddan) | 200 `Invalid` |
| Olay sırası `int`'ten büyük, boş (`null`) metin | 400 | aynı; servis 4xx'i yinelemez |
| Aynı olay ikinci kez ya da başka yoldan (tekil dizin) | `Idempotent` | aynı |

"Koddan" yazan satırlar düzeltmeden önceki kodda ayrıca koşulmadı; kural kaldırılınca testin 500 gördüğü bozma tablosundadır.

## Etkilenen Modüller / Dosyalar

- `backend/src/Modules/Skinora.Transactions/Application/Webhooks/IncomingTransferLimits.cs` (yeni), `BlockchainWebhookHandler.cs`
- `backend/tests/Skinora.API.Tests/Integration/NetworkDimension/UnrecordableTransferTests.cs` (yeni)
- `backend/tests/Skinora.Transactions.Tests/Unit/Webhooks/IncomingTransferColumnsTests.cs` (yeni, kapanış)
- `sidecar-blockchain/src/monitor/`: `PaymentMonitorRules.ts`, `MonitorRegistry.ts`, `PostCancelMonitor.ts`, `SpamTokenDecimals.test.ts` (yeni), `PaymentMonitorRules.test.ts` (yalnız ekleme)
- `sidecar-ethereum/src/monitor/`: `PaymentScanner.unrecordable.test.ts` (yeni), `PaymentScanner.ts` (yorum ve çöp reddinin log satırı)
- `sidecar-ethereum/src/metrics.ts` (yalnız yorum), `sidecar-ethereum/src/alertRuleWiring.test.ts` (**değişen var olan test**)
- `infra/grafana/provisioning/alerting/rules.yml` (alarm sorgusu)
- `Docs/`: 05, 08, DEPLOY_RUNBOOK, DEFERRED_BACKLOG, DOC_CHANGELOG, IMPLEMENTATION_STATUS, STATUS_CHANGELOG

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Önce yeniden üretim, ayrı commit | ✓ | `a07e47e9`: gerçek SQL Server + gerçek HTTP ucu, iki ağda 500; Ethereum tarayıcısı ve TRON izleyicileri sahte zincirle |
| 2 | Sığmayan tutar kaydedilmez, 200 `Invalid`, log'da ham tutar + token + hash, dört yolda tek kural, sınır testleri | ✓ | `An_Amount_Above_The_Column…`, `The_Largest_Amount…` (999999999999.999999 aynen yazılır) |
| 3 | Beklenen token'da sessiz geçmediği | ~ | Yukarıdaki bölüm. Ethereum ✓ alarm; TRON'da T221'e kadar log ve günlük mutabakat |
| 4 | Öteki alanlar tarandı, aynı kuralla kapandı | ✓ | Yukarıdaki tablo ve testleri |
| 5 | TRON'da basamak sayısı taramayı durdurmaz; para token'larının yolu aynı | ✓ | `SpamTokenDecimals.test.ts` |
| 6 | Kalıcı çare kodlanmadı, backlog'a önerisiyle yazıldı | ✓ | `UndeliverableReportStopsScan` |
| 7 | 08 §3.4 ve §11.4, backlog'da kapalı satır | ✓ | v3.83; `UnrecordableJunkStopsPayments` |
| 8 | İlerleme ucunda sığmayan tutar: çöp → `OK` sürer, beklenen → `REFUSED_EVENT` (yönetici eki) | ✓ | `PaymentScanner.unrecordable.test.ts` |
| 9 | Var olan testler değişmedi, geçiş yok | ✓ (bir istisna) | Geçiş yok. Değişen tek sav `alertRuleWiring.test.ts`'tedir: alarm sorgusunun bilinçli değişikliğini yazar, yanına `spam_token` dışındaki sınıfların kapsamda kaldığını sınayan bir test eklendi |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Birim (backend, tümü) | ✓ 3981/3981 | CI "3. Unit test" süzgeci, Debug derleme |
| Entegrasyon (API) | ✓ 280/280 | Yeni sınıf (12) + var olan webhook, ödeme sonucu, blok zamanı, ağ şeması ve mutabakat testleri; gerçek SQL Server |
| Entegrasyon + sözleşme (Transactions) | ✓ 1143/1143 | `Skinora.Transactions.Tests` |
| TRON servisi | ✓ 971/971 | vitest, kapanıştaki kod; lint, biçim, tip denetimi temiz |
| Ethereum servisi | ✓ 1203/1203 | vitest, kapanıştaki kod; lint, biçim, tip denetimi temiz |
| Biçim (backend) | ✓ | `dotnet format Skinora.sln --verify-no-changes --severity error` |

Backend sayıları T198 birleştirildikten sonraki koddandır; kapanışta koşulanlar "Kapanış" bölümündedir. T208 (#459) alındıktan sonra yalnız API projesi derlendi ve birim testleri koşuldu (765/765); o birleştirme bu düzeltmenin koduna dokunmaz. Öteki modüllerin entegrasyon testleri ve Docker isteyen testler CI'a kaldı.

**Yeniden üretim (düzeltmeden önceki kod):** backend 2/2 kırmızı (`InternalServerError`, TRON ve Ethereum); TRON servisi 2/2 kırmızı; Ethereum tarayıcısının iki testi bugünkü davranışı yazar (500 → her şey bekler, 200 → geçer) ve yeşildir.

## Bozma (mutation)

Her satırda koruma tek tek kaldırıldı, ilgili test koşuldu, kaynak geri alındı.

| Bozulan | Sonuç | Testin gördüğü |
|---|---|---|
| Tutar sınırı yok | kırmızı | 500 |
| Yuvarlanmamış tutara bakılır | kırmızı | 500 |
| Sınır bir fazla (10¹² kabul) | kırmızı | 500 |
| Sınır bir eksik | kırmızı | En büyük geçerli tutar `Invalid` |
| Tutar kırpılıp yazılır | kırmızı | `Applied` |
| Eksi olay sırası denetimi yok | kırmızı | 500 |
| Hash / gönderen / alıcı / token adresi uzunluğu yok (4 ayrı) | kırmızı ×4 | 500 |
| Yazılmayan token adresi de engel sayılır | kırmızı | Ödeme `Invalid` |
| Ödeme / yanlış token / sahte token / geç ödeme yolunda kural yok (4 ayrı) | kırmızı ×4 | 500 |
| Log ham tutarı / token adresini taşımaz (2 ayrı) | kırmızı ×2 | Log satırı eksik |
| TRON aktif / iptal sonrası izleme para token'ının biçimleyicisini kullanır (2 ayrı) | kırmızı ×2 | Kesinleşme ve yanlış token eksik |
| TRON aktif / iptal sonrası izleme tutar uydurur (2 ayrı) | kırmızı ×2 | Okunamayan transfer bildirildi |
| TRON basamak üst sınırı yok / 18 / kesirli / eksi / sayı olmayan ham değer (5 ayrı) | kırmızı ×5 | Tutar yanlış ya da bildirim eksik |
| TRON para token'ının sınırı gevşer | kırmızı | 24 basamaklı USDT bildirildi |
| Ethereum: çöp token reddi de adresi kilitler | kırmızı | `OK` yerine `REFUSED_EVENT` |
| Ethereum: beklenen token reddi kilitlemez / ret sayılmaz (2 ayrı) | kırmızı ×2 | Yanlış `OK` |
| Ethereum: 5xx ret sayılır, okuma ilerler | kırmızı | Bildirilmemiş transferin ötesinde zaman |

31 bozma, 31 kırmızı; temiz kodda yeni sınıf 12/12 yeşil.

## Doğrulama

| Alan | Sonuç |
|---|---|
| Doğrulama durumu | ✓ PASS (tur 1, bağımsız; bakılan commit `6dae0af5`) |
| Bulgular | Engelleyen yok; 7 küçük not (S4) |
| Bozma | 35 denendi, 33 kırmızı; yeşil kalan ikisi (eksi tutar, çöp reddinin log satırı) kapanışta sınandı |
| Eski/yeni karşılaştırması | 50 tutar × 4 yol: kaydedilen değer aynı; yaklaşık 1.900 alan denemesinde 0 adet 5xx (eski kodda 152) |
| CI | Bakılan commit'te yeşil (52829941026) |

## Kapanış (2026-12-31)

| Not | Yapılan |
|---|---|
| N-1 ana dal | Ana dala alınması sahibin kararındadır |
| N-2 TRON'da metin olmayan ham değer | Düzeltildi: `formatSpamTokenAmount` metin olmayan değerde `null` döner, transfer bildirilmez, tarama sürer. `token_info: null` olan kayıt düzeltilmedi: token adresi olmadan kaydın çöp mü, izinli token mı olduğu bilinemez; atlamak gerçek bir yanlış token'ın iadesini sessizce düşürebilirdi. Backlog `MissingTokenInfoStopsDeposit` |
| N-3 çöp reddinin log satırı | Düzeltildi: uyarı düzeyi ve "giderilecek bir şey yok" metni. Beklenen ve yanlış token'ın hata satırı aynı. Kalıcı 4xx'in ayrı hata satırı her sınıfta duruyor |
| N-4 eksi tutar | Dört yol, iki ağda sınandı |
| N-5 modeldeki sınırlar | `IncomingTransferColumnsTests`: tutarın hassasiyeti ve dört metnin en büyük uzunluğu modelde tanımlı |
| N-6 olası kararsız test | `UnrecordableTransferTests`'in test sunucusu zamanlayıcıyı sahteler; sınıf üç kez üst üste koşuldu: 13/13, 13/13, 13/13 |
| N-7 bu rapor | Alarm değişikliğine göre güncellendi |

Backend üretim kodu değişmedi. Kapanışın bozmaları (10 bozma, 10 kırmızı): TRON'da metin denetimi yok; Ethereum'da çöp reddi hata düzeyinde, yanlış token çöp gibi, beklenen token çöp gibi loglanır; modelde tutarın hassasiyeti yok; hash, gönderen, alıcı, token adresinin uzunluğu yok (4 ayrı); eksi tutar kabul edilir.

## Gerçek Uç

- Gerçek uç: yok — dış istek atan kod değişmedi.
- Dış varsayım: ERC-20 ve TRC-20 `decimals()` 0–255 döner (`uint8`). TronGrid'in bu alanı başka biçimde verme ihtimaline güvenilmedi; okunamayan değer taramayı durdurmaz.

## Altyapı Değişiklikleri

- Migration: Yok
- Config/env değişikliği: Yok
- Docker değişikliği: Yok

## Commit & PR

- Branch: `fix/spam-token-amount` (taban `feature/pazar-yeri`)
- Commit: `a07e47e9` yeniden üretim, `0b006c15` düzeltme, `f5e90ac2` ilerleme ucu testleri, `6dae0af5` alarm kararı, sonrası kapanış
- PR: #460
- CI: yönetici izler

## Known Limitations / Follow-up

- **`RefusedJunkAlarmCannotBeCleared` ✅ (bu PR'da açıldı ve kapandı):** sığmayan çöp token Ethereum'da T198'in para alarmını açıyordu ve yeniden başlatınca alarm geri geliyordu. Yönetici kararı: `spam_token` alarm sorgusundan çıkarıldı; sayaç ve log duruyor, beklenen ve yanlış token'ın alarmı aynı (⚠ öneri; 08 §11.4, 05 §12.12, runbook §J.2).
- **`UndeliverableReportStopsScan` 🟡 (yeni):** bilinmeyen bir nedenle hep 5xx alan bildirim yine okumayı durdurur. T199'dan önce konuşulmalı.
- **`MissingTokenInfoStopsDeposit` ⚪ (kapanışta açıldı):** TRON'da `token_info`'su boş gelen kayıt o adresin taramasını durdurur.
- **Ana dal:** hata ana dalda da vardır; ana dala alınması sahibin kararındadır.

## Notlar

**Emin olmadıklarım**

- **Log düzeyi:** talimat uyarı dediği için beklenen token'da da uyarıdır. TRON'da T221'e kadar anlık tek iz bu olduğundan ödeme yollarında hata düzeyi düşünülebilir.
- **Basamak sayısı hiç gelmeyen sahte token** TRON'da eskisi gibi 6 basamak sayılır; yazılan tutar gerçek olmayabilir. İadesi yapılmayan, yalnız kayıt olan bir satırdır; davranış değiştirilmedi.
- **Çok küçük sahte token tutarı** 6 basamağa yuvarlanınca 0 yazılır (eski davranış).

**Başlangıç.** Çalışma ağacı temizdi (`959fc97f`). main'in son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`. T198 (#458) ve T208 (#459) iş sırasında kola birleşti; ikisi de alındı (`20c87b58`, `d99ecf42`).
