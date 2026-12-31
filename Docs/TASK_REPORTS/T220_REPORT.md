# T220 — TRON'da toplama sonrası alıcı iadesi sıcak cüzdandan gider; olay sırası tahmini kalıcı olur (⚠ PARA)

**Faz:** F10 | **Durum:** ✓ Tamamlandı — doğrulama tur 1 PASS | **Tarih:** 2026-12-31

İki ayrı iş, ayrı commit'lerde: **A** iade, **B** olay sırası (index) tahmini.

---

## Yapılan İşler

- **A. İade.** TRON işleminde toplama (`SWEEP`) kesinleştiyse alıcı iadesi (`BUYER_REFUND`) boş depozitten değil sıcak cüzdandan gider. Toplama yoldaysa bekler. Tutar ve kesinti değişmedi.
- **B. Index tahmini.** TRON servisi belleğini kaybetse de bir gelen transfer tek satır kalır; aynı işlemdeki iki gerçek transfer iki satır kalır. Ayırt edilemeyen bildirim düşürülmez, bekletilir ve alarm verir.
- Geçiş, ayar, ortam değişkeni ve paket değişikliği yok.

## A. İade: sorulan noktalar

**Kaynağın seçildiği yer (önce).** `OutgoingTransferDispatchJob` kaynağı `RefundSourceResolver`'a soruyordu; `BlockchainNetworkPolicy.Tron.RefundsAfterSweepFromHotWallet` kapalı olduğu için cevap hep "depozit"ti. İstek depozit indeksiyle `POST /api/transfer/refund`'a gidiyor, boş depozitte `DEPOSIT_TRANSFER_WOULD_REVERT` alıyordu. Şimdi bayrak açık, kural Ethereum'la aynı metottur.

**İmza ucu.** `POST /api/transfer/payout`. Servis bu yolda zaten sıcak cüzdanla imzalar. Yeni uç açılmadı: böylece eski servis de iadeyi doğru gönderir. Servise eklenen tek şey, log etiketi için isteğe bağlı `transferType`.

| Sınır | Hangi kaynağa uygulanır | Bu iadede |
|---|---|---|
| Tek gönderim tavanı | payout ve refund uçları | uygulanır |
| Sıcak cüzdanın 24 saatlik çıkış tavanı | sıcak cüzdandan çıkan her şey | **uygulanır**; ödeme ile iade aynı toplamda. Aşımda bugün ödemede olduğu gibi `FAILED` + alarm, damga silinir (bekletme: T203) |
| Depozit iade tavanı (backend 08 §3.3c ve servis T172b) | yalnız depozitten çıkan iade | uygulanmaz, sayılmaz |

**Sonucu bilinmeyen gönderim.** Satıcı ödemesiyle aynı yol: damga (`DispatchStartedAt`) ve gönderen, istekten önce commit edilir; cevap belirsizse satır `FAILED` + "sonuç belirsiz" alarmı olur ve kendiliğinden yeniden gönderilmez (T172t; T222'ye kadar).

**Toplamanın durumuna göre davranış** (her satır gerçek SQL Server'da, `TronHotWalletRefundTests`):

| Toplama satırı | İade | Test |
|---|---|---|
| `CONFIRMED` | sıcak cüzdandan | `A_Buyer_Ruling_After_The_Sweep…` |
| `PENDING` ya da `DETECTED` (gönderilmemiş, yolda, kesin değil) | bekler (`SWEEP_IN_FLIGHT`), deneme hakkı harcanmaz; bir saatte para alarmı `refund-waits-for-sweep` | `A_Ruling_While_The_Sweep_Is_In_Flight…` (4 hâl), `A_Refund_That_Waits_An_Hour…` |
| `FAILED`, zincirde geri döndü | depozitten; para oradadır | aynı theory |
| `FAILED` ama gitmiş olabilir | depozitten denenir. Para oradaysa gider. Depozit boşsa servis imzalamadan reddeder, satır `FAILED` + alarm. **Sıcak cüzdan tahminle ödemez.** Toplama satırı §S.5 ile çözülünce iade araçla (S.6) sıcak cüzdandan gider | `A_Failed_Sweep_That_Did_Leave…`, `Sent_A_Tron_Sweep_Gets_Its_Hash…` |
| yok | depozitten | mevcut testler |
| iade gönderilirken kesinleşiyor (yarış, 15 tur) | ya bekler ya sıcak cüzdandan; depozitten asla | `The_Sweep_Settling_While…` |

**Öteki kurallar.** Onay kapısı, `outbound.dispatch_paused`, yaptırım, dondurma: uygulanır (testli). Öteki dört iade türü depozitten çıkmayı sürdürür. T179 aracı alıcı iadesini hem depozitte hem bilinen bütün sıcak cüzdanlarda arar; `settle-outbound-row.sql` göndereni iki ağda aynı kuralla bulur. Mutabakat satırı `FromAddress` ile sıcak cüzdan çıkışı sayar (kod değişmedi, test eklendi).

**Kesinti.** Değişmedi: TRON'da depozitten iadenin fiyatı kesilir (`PricesSweptRefundFromHotWallet` = `false`). Sıcak cüzdandan gönderim genellikle daha ucuzdur; fark platformda kalır. Ethereum gibi olup olmayacağı proje sahibinin kararıdır: backlog `TronSweptRefundPricedFromDeposit` 🟡.

## B. Olay sırası tahmini

**Bildirim.** Dört gelen bildirim iki yeni alandan birini taşır: `eventIndexGuessed: true` ya da `transactionTransfers` (işlemde bu adrese gelen aynı token ve tutardaki bütün transferler, gerçek yerleriyle).

**Kayıt.** `IncomingTransferRecorder` kararı depozit satırının kilidi altında verir ve aynı veritabanı işleminde yazar:

| Bildirim | Sonuç |
|---|---|
| Tahmin; eş satır yok, `0` boş | yeni satır |
| Tahmin; `0`'da aynı transfer | var olan satır |
| Tahmin; eş bir satır gerçek yerinde, ya da `0` başka transferin | **425**, yazılmaz, log + alarm; servis bekletir ve gerçek index'iyle yeniden bildirir |
| Gerçek index; eş satırın yeri zincirin listesinde yok ve o satır bu transfer | satır gerçek yerine taşınır |
| Gerçek index; başka eş transfer | yeni satır |
| Gerçek `0`; orada başka transferin tahmini var | tahmin kenara çekilir (`1.000.000.000`+), yenisi `0`'a yazılır |

**Kriter 8 (eski satırlar).** Satırda tahmin işareti yoktur ve eklenmedi. Eski satır listeden tanınır: yeri zincirde o transfere ait değilse tahmindir ve taşınır; ikinci satır, dolayısıyla ikinci iade doğmaz (`An_Accepted_Guess_Is_Corrected…(guessWasMarked: False)`, `A_Guess_Before_The_Cancellation…(False)`). T220'den önce **zaten iki kez** yazılmış transferde hangi satırın fazla olduğu geriye dönük düzeltilmez: ikisi kalır, alarm çalar, fazla satırın iadesi onaylanmaz (DEPLOY_RUNBOOK §M.5; `A_Transfer_Already_Written_Twice…`).

**Sürüm farkı.** Eski servis + yeni backend: bugünkü davranış, artı eş satır varsa alarm (`An_Older_Service…`). Yeni servis + eski backend: bilinmeyen JSON alanları yok sayılır (koddan okundu; eski backend'le koşulmadı). Kurulumda **önce backend** (§K.10): ters sırada servis açılışta geçmişi yeniden okur ve eski backend tahminli transferi ikinci kez yazar.

**Servis.** Eskiden tahminin kapattığı ikinci transfer atlanıyordu ve kaybolabiliyordu; artık bekletilir (`TransferHeldError`), arkadaki transferler beklemez. Yeni alarm `tron-incoming-transfer-held`.

## Yeniden üretim (değiştirilmemiş kod, commit `3c7c90e2`)

| Yer | Sonuç |
|---|---|
| Backend, gerçek SQL Server (6 test) | 5 kırmızı: servis yeniden başlaması, iptal devri, kaybolan cevap (beklenen 1 satır, bulunan 2); iki eş transferden biri tahminli (2 yerine 3); iade boş depozitten gitti. İki eş transfer (tahminsiz) yeşil |
| TRON servisi (6 test) | 5 kırmızı: bildirimlerde iki yeni alan yok |

Üç yolun bildirimleri `sidecar-blockchain/contracts/webhook-sequences/` altındadır: servis testi onları gerçek izleyiciyle üretir, backend testi aynı dosyaları oynatır.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Toplama bitince iade sıcak cüzdandan | ✓ | `A_Buyer_Ruling_After_The_Sweep…`; A1 |
| 2 | TRON imza servisinin günlük çıkış tavanı | ✓ | `ATronRefundFromTheHotWallet_GoesThroughTheCappedPath`; `TransferService.test.ts` (ödeme + iade ortak 24 saat); `A_Refund_Above_The_Signers_Limit…`; A5 |
| 3 | Toplama yoldayken bekler | ✓ | yukarıdaki tablo; A2 |
| 4 | Ödeme ile iade birlikte gitmez | ✓ | `Payout_And_Hot_Wallet_Refund_At_The_Same_Moment…` (25 tur), `After_A_Payout…`; A8, A8b |
| 5 | Ethereum değişmez | ✓ | mevcut Ethereum testleri değişmeden geçer; `Ethereum_Is_Recorded_By_Index_Alone`; B13 |
| 6 | Üç yolda tek satır | ✓ | önce kırmızı, şimdi yeşil: `The_Services_Reports_Leave_One_Row_Per_Transfer`; B2 |
| 7 | İki gerçek transfer iki satır | ✓ | `Two_Equal_Transfers_Stay_Two_Rows_In_Any_Order` (7 sıra), `The_Second_Equal_Transfer…`, eşzamanlı 25 tur; B3, B4, B5 |
| 8 | Eski tahmin satırı ikinci iade doğurmaz | ✓ | yukarıda; tek açık hâl "Known Limitations" 1 |
| 9 | O1, O2, O3; iki backlog satırı | ✓ | aşağıda; O3 doğrulamada kısmen eksik bulundu (eski cümleler), kapanışta tamamlandı |

**O1.** P2P'nin görünen davranışı iki kusur dışında aynı. İkisi de P2P hatasıdır, bu yüzden "istisna sayılmayan ayrı iş"tir (02 §24.1). Değişen mevcut testler "Test Sonuçları"ndadır.
**O2.** İade: 25 tur ödeme–iade, 15 tur iki karar + üç gönderici, 15 tur toplama–iade. Index: tahmin ile gerçek bildirim aynı anda 2 × 40 tur, iki eş transfer 25 tur. Hepsi gerçek SQL Server'da ayrı bağlantılarla; koruma kaldırılınca kırmızı (A2, A8, B1).
**O3.** 02, 05, 06, 07, 08, DEPLOY_RUNBOOK, DOC_CHANGELOG, tracker, backlog bu PR'da.

## Bozma denemeleri

Her bozma ayrı uygulandı, ilgili testler koşuldu, geri alındı. Sayı düşen testtir.

| # | Bozma | Kırmızı |
|---|---|---|
| A1 | TRON'da sıcak cüzdan kaynağı kapalı | 5 |
| A2 | Yoldaki toplama beklenmez | 4 |
| A3 | `FAILED` toplamada sıcak cüzdan | 3 |
| A4 | Kesinti sıcak cüzdan fiyatıyla | 2 |
| A5 | İade `refund` ucuna gider | 1 |
| A6 | Araç öteki gönderenlere bakmaz | 3 |
| A7 | Bekleyen iade alarmı yok | 1 |
| A8 | Ödeme gitmiş olabilirken iade engellenmez | 2 |
| A8b | Yalnız son denetim (gönderimden hemen önce) iadede atlanır | 2 |
| A9 | Betikte gönderen kuralı yalnız Ethereum | 1 |
| B1 | Depozit kilidi yok | 2 |
| B2 | Tahmin satırı taşınmaz | 9 |
| B3 | Her eş bildirim aynı transfer sayılır | 2 |
| B4 | "Satırı olmayan ilk eş transfer" kuralı yok | 1 |
| B5 | Gönderen karşılaştırılmaz | 1 |
| B6 | Şüpheli tahmin sessizce düşer | 6 |
| B7 | `0`'daki yabancı tahmin kenara çekilmez | 2 |
| B8 | Kenara çekilen satır kesinleşmez | 1 |
| B9 | Tutar karşılaştırılmaz | 1 |
| B10 | İki kez yazılmış transferde alarm yok | 1 |
| B11 | Eski serviste alarm yok | 1 |
| B12 | 425 yerine 200 | 1 |
| B13 | Ethereum da listeye bakar | 1 |
| C1 | Servis: `0` dolu diye transfer atlanır | 2 |
| C2 | Servis: gerçek `0`, yabancı tahmine takılınca bildirilmez | 1 |
| C3 | Servis: 425 bekletme sayılmaz | 1 |
| C4 | Servis: tahmin, tahmin diye bildirilmez | 8 |
| C5 | Servis: listeye başka tutarlar da girer | 1 |
| C6 | Servis: bekletilen transfer her tikte okunur | 1 |
| C7 | Servis: 100 transfer sınırı yok | 1 |
| C8 | Servis: yeni bekleyen kayıt bekletilenin sıklığına düşer | 1 |

İlk koşuda A8, B4 ve C8 yeşil kaldı. A8'de aynı kural iki yerde soruluyordu; kuralın kendisi bozulunca kırmızı. B4 ve C8 için test eklendi. B1'i yakalamayan bir "bekler" testi silindi: ayar satırı okunurken zaten bekliyordu, kilidi sınamıyordu.

## Test Sonuçları

| Koşu | Sonuç |
|---|---|
| Backend birim testleri, bütün çözüm (CI süzgeci) | 4045/4045 |
| `Skinora.Transactions.Tests`: sözleşme testleri, gönderim işi, iade tüketicisi, webhook, tutar, geç ödeme, iptal sonrası | 475/475 |
| API: olay sırası, webhook ucu, kaydedilemeyen transfer | 92/92 |
| API: sıcak cüzdandan iade, cüzdan mutabakatı, sonucu belirsiz gönderim | 112/112 |
| API: ödeme sonucu, geç ödeme, para alarmları | 224/224 |
| API: yeniden gönderme aracı, mutabakat, iade, şema, yaptırım, onay ucu | 325/327; iki kırmızı aşağıda, düzeltildi |
| API: düzeltilen iki test, ödeme–iade dışlaması, onay kapısı, depozit iade tavanı, satır kapatma, ağ yalıtımı, cüzdan ekranı, izleme, sözleşme | 289/289 |
| TRON servisi (vitest) | 994/994; tsc, eslint, prettier temiz |
| `dotnet format --verify-no-changes` | temiz |
| Kol alındıktan sonra (T186, T209; yalnız belge çakıştı): bütün çözüm derlemesi ve birim testleri | 4132/4132; veritabanı testleri bu hâlde yeniden koşulmadı |

**Değişen mevcut testler.** Hepsi TRON'un eski kusurunu ("toplamadan sonra iade boş depozitten") sabitliyordu:

- `OutgoingTransferDispatchJobTests`: `T158f_Tron_BuyerRefund_After_A_Confirmed_Sweep_Is_Unchanged_Deposit_Sourced` → `T220_Tron_BuyerRefund_After_A_Confirmed_Sweep_Leaves_The_Hot_Wallet`.
- `UnknownOutcomeProcedureTests.Every_Result_Names_The_Rows_Own_Sender`: TRON `BUYER_REFUND`'un göndereni sıcak cüzdan; depozitten çıkan örnek olarak `EXCESS_REFUND` eklendi. `An_Ethereum_Refund_Whose_Sweep_Is_On_Its_Way…` iki ağ için theory oldu.
- `UnknownOutcomeSenderTests.A_Refund_Cut_Off_Names_Its_Deposit` → `…Names_Its_Sender`.
- `OutboundRowRetryTests.A_Reopened_Deposit_Refund_…` (iki test): son koşuda kırmızı çıktı. Depozit iade tavanını sınıyorlar, ama örnek işlemin toplaması bitmişti; o iade artık sıcak cüzdandan çıktığı için bu tavana girmiyor. Beklentiler aynı kaldı, örnek işlem "toplanmamış" yapıldı (`PayoutRefundScenario.SeedDeliveredAsync(swept: false)`).
- `NotificationAlertingProvisioningTests`: para kuralı listesine `tron-incoming-transfer-held`, sayı 44 → 45.

Olay sırası işinde hiçbir mevcut testin beklentisi değişmedi.

## Doğrulama tur 1 (PASS) ve kapanış

Bağımsız doğrulama `94eb1ef7` üzerinde: **PASS**, engelleyen bulgu yok, altı küçük not (S4). Doğrulayıcının 63 bozmasından 50'si kırmızı; 40.000 yeni ve 8.000 eski satırlı rastgele geçmişte çift satır ve kaçan transfer 0. Kapanışta **ürün davranışı değişmedi**: yalnız kod yorumu, belge ve test. Kapanış değişiklikleri bağımsız doğrulamadan geçmedi.

| Not | Kapanışta yapılan |
|---|---|
| 1 Eski cümleler | Beş yer düzeltildi. Aynı arama `Docs/`, `backend/src` ve `sidecar-blockchain/src`'te sürdürüldü; ek olarak düzelenler: 06 §3.8 `PlatformNetworkCost`, 08 §3.1a "İade — sweep'ten sonra" (boş depozitten düşer diyordu), DEPLOY_RUNBOOK §M.4 "Sayılan" ve altı kod yorumu (`IBlockchainTransferClient`, `RefundFeeLedger`, `PayoutRefundExclusivity`, `MeasuredGasFeeCache`, `BlockchainTransaction`, `OutboundRowClosureService`). Seed değeri ve açıklama metni değişmedi, geçiş yok. Geçmişi anlatan plan ve rapor satırlarına dokunulmadı |
| 2 Yanlış ve çöp token kanıt alanları | İki izleyicide ikişer servis testi (tahmin işareti ve eş transfer listesi) |
| 3 İade gider defteri | Backlog `TronHotWalletRefundCostUnmeasured` 🟡 |
| 4 Düşen toplama | Backlog `DroppedSweepStaysDetected` ⚪ → 🟡 |
| 5 Otomatik gönderimden önceki denetim | Salt okur sorgu DEPLOY_RUNBOOK §M.5'te, §M.3'ten atıfla. Yerel SQL Server'da, testlerin doldurduğu veritabanlarında denendi: eş satırları buldu, eş satır yokken boş döndü |
| 6 Kayıt sınıfının testsiz korumaları | `mayInsert` (B21), satır sayısı kuralı (B8) ve gönderen önceliği (B7) için birer test |

| Kapanış bozması | Sonuç |
|---|---|
| Yanlış token bildiriminden kanıt alanları kalkar: aktif izleme / iptal sonrası | kırmızı / kırmızı |
| Çöp token bildiriminden kanıt alanları kalkar: aktif izleme / iptal sonrası | kırmızı / kırmızı |
| B21 `mayInsert` yok sayılır | kırmızı |
| B7 iki tahminden göndereni uyan seçilmez | kırmızı |
| B8 satır sayısı zincirdekiyle karşılaştırılmaz | kırmızı |

B7'nin sınadığı hâl (bir işlemde iki eş tahmin satırı) bildirimlerle kendiliğinden oluşmuyor; test o iki satırı işaretsiz bildirimle elle kurar. B7 ve B8 doğrulama raporunda yalnız adıyla yazılıydı; bozmaların tam metni kapanışta koddan çıkarıldı.

| Kapanış koşusu | Sonuç |
|---|---|
| Çözüm derlemesi (`-m:2`), kol alındıktan sonra (#463, #465, #466) | 0 hata |
| Backend birim testleri, bütün çözüm (CI süzgeci), kol alındıktan sonra | 4188/4188 |
| Veritabanı, kol alındıktan sonra: olay sırası | 38/38 |
| Veritabanı, kol alındıktan sonra: kaydedilemeyen transfer, webhook ucu, sıcak cüzdandan iade | 72/72 |
| TRON servisi (vitest), kol alındıktan sonra | 998/998; tsc, eslint, prettier temiz |
| `dotnet format --verify-no-changes --severity error` | temiz |

## Gerçek Uç

- Gerçek uç: denenmedi. TronGrid'e giden istekler değişmedi (aynı `gettransactioninfobyid` ve liste sorguları). Değişen istekler backend ile TRON servisi arasındadır ve sözleşme dosyalarıyla iki tarafta sınandı. Zincire hiçbir şey gönderilmedi.
- **Dış varsayım:** düğümün tanıdığı işlemi bütün log'larıyla birlikte döndürmesi (08 §3.4, Nile ölçümü 2026-10-03). Liste artık yalnız sıra için değil "bu işlemde kaç eş transfer var" sorusu için de kullanılıyor; aynı ölçüme dayanır, yeniden ölçülmedi.

## Altyapı Değişiklikleri

- Migration: Yok. Config/env: Yok. Docker: Yok.
- Grafana: yeni kural `tron-incoming-transfer-held`; `admin-money-alarm-raised` açıklamasına iki tür.
- Kurulum sırası: önce backend, sonra TRON servisi (DEPLOY_RUNBOOK §K.10).

## Commit & PR

- Branch: `task/T220-tron-iade` (taban `feature/pazar-yeri`, `9335a28c`)
- Commit: `3c7c90e2` yeniden üretim testleri · `6752b03e` iade · `6503a381` index tahmini · `f80af100` bozma denemelerinin gösterdiği ek testler · `dc3cdca1` tavan testlerinin örnek işlemi · `3fc7ee5c` belgeler · `85bcb940` kolun alınması · kapanış: ek testler ve yorumlar, belgeler, kayıtlar, kolun yeniden alınması (#463, #465, #466)
- PR: #464

## Known Limitations / Follow-up

1. **T220'den önce iki kez yazılmış ve ikinci satırı kurulum anında hâlâ `DETECTED` olan transfer:** kesinleşince ikinci ödeme gibi iade ister. İade yönetici onayı bekler; alarm ve yordam "onaylama" der. Otomatik gönderim (`outbound.auto_send_enabled`) açıksa bu durdurma yoktur; açmadan önce DEPLOY_RUNBOOK §M.5'teki sorgu koşulur. Kayıtlı örneği yok.
2. **Zincirin hiç almadığı toplama** `DETECTED` kalır (eski davranış); iadesi de bekler, alarm çalar. Backlog `DroppedSweepStaysDetected` 🟡.
3. **Kesinti fiyatı:** backlog `TronSweptRefundPricedFromDeposit` 🟡, sahip kararı.
4. **Toplama sonrası TRON iadesi 100 USDT'lik günlük depozit iade tavanından çıktı.** Tavan yalnız depozitten çıkan iadeyi ölçer (Ethereum'da T158'den beri böyle). Yerine sıcak cüzdanın tek gönderim ve 24 saatlik çıkış tavanı geçer; yönetici onayı kapısı aynıdır.
5. **Günlük çıkış tavanını aşan iade** ödeme gibi `FAILED` olur; bekletme T203'te. T203 yapılırken TRON'un sıcak cüzdan iadesi de kapsanmalı.
6. **Bekletilen transfer** aynı adreste 20'den çok yeni transfer birikirse onların arkasını da bekletir.
7. **Sıcak cüzdandan giden TRON iadesinin ağ gideri** yönetici cüzdan ekranında "ölçülmemiş" sayılır, defterin neti olduğundan yüksek görünür: backlog `TronHotWalletRefundCostUnmeasured` 🟡.

## Notlar

**Emin olmadıklarım**

- **Aynı işlemde eş iki transfer ve göndereni farklı tahmin:** tahmin satırı, göndereni uyan bildirim gelene kadar `0`'da bekler. Servis yalnız ikinci transferi bildirirse (ilki belleğinde tahmin) satır sayısı doğrudur, ilk satırın index'i servis yeniden başlayana kadar `0` kalır. Para kararına etkisi yok.
- **`transactionTransfers` 100 eş transferi aşınca gönderilmez;** o işlem eski kuralla kaydedilir. Yalnız çöp token'da beklenir.

**Başlangıç.** Çalışma ağacı temizdi (`9335a28c`). Bağımlılıklar T172t (#429) ve T176 (#433) birleşmişti. main'in son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`. `feature/pazar-yeri` bu arada bir commit ilerledi (#462, bağımlılık yükseltmesi; ortak dosya yok).
