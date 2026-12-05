# T172f — Mutabakat depozitten çıkan iadeleri sayar (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı — bağımsız doğrulama PASS (HEAD `436ef05c`, Opus high; bozma 13/13; PR #391 main `768bf1df`) | **Tarih:** 2026-12-05

> **Doğrulama sonrası (T172e kapanışı, PR #390):** dört düşük notun D1 (TRON adresi SQL'de harf duyarsız karşılaştırılır — 05 §3.3 + `ReconciliationService` yorumu), D2 (runbook §P.4 önizleme sorgusu migration `SelectionSql`'in elle kopyası — runbook + migration yorumu) ve D4 (geç ödeme / yanlış token Ethereum satırında onay sayısı 0 — 06, 08 §3.4) yalnız belge/yorumla işlendi; D3 (birim testin kurduğu sıcak cüzdan `WRONG_TOKEN_REFUND` durumu, genel kuralı sınıyor) bırakıldı.

**Kaynak:** T172 prova sonucu doğrulama raporu tur 1, ürün bulgusu 2; prova planı EK-6 (2026-12-04). Sıra: S18 ve gerçek para pilotundan (T173) önce — proje sahibi kararı 2026-12-05 (modal).

> **Devralındı:** Önceki yapımcı ajan işin ortasında API kimlik hatasıyla öldü; rapor ve commit yazamadı. Worktree'deki commit edilmemiş kısmi işi (webhook, mutabakat, migration, sidecar ve testler) bu ajan satır satır okuyup kabul kriterlerine karşı değerlendirdi, testleri kendisi koştu, eksikleri tamamladı. Devralınan işten neyin değiştiği aşağıda "Devralınan işten değişenler" başlığında.

## Hata

`ReconciliationService.ReconcileDepositAddressAsync` depozit defterini `PaymentAddressId` eşitliğiyle topluyordu; iade satırlarında `PaymentAddressId` NULL zorunlu (`CK_BlockchainTransactions_Type_Outbound`) — depozitten çıkan iadeler hiç sayılmıyordu. Geç ödemenin (`payment.late_detected`) ve yanlış tokenin (`payment.wrong_token`) satırı `DETECTED`'da kalıyordu (defter yalnız `CONFIRMED` topluyor). Spam satırları (`Token` = beklenen stablecoin) USDT beklentisine karışıyordu; Sepolia'da her yerel ETH transferi sistem adresi `0xff…fe`'den bir `Transfer` günlüğü ürettiği için yakıt gönderimleri spam satırı olarak yazılıyordu. Sonuç: iade görmüş her depozit her gece yanlış `reconciliation-mismatch` (T172 provası 12-04 ve 12-05 03:00Z; para kaybı yok).

## Yapılan İşler

- **Depozit defteri** (`ReconciliationService`): giriş `PaymentAddressId` ile (ödeme, yanlış token, spam); çıkış **zincirdeki göndereniyle** — depozitin ağında `FromAddress` = depozit olan yedi giden tür (`SWEEP`, `REFUND_FEE_SWEEP`, `BUYER_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `LATE_PAYMENT_REFUND`, `INCORRECT_AMOUNT_REFUND`); sweep ve iade ücreti toplama ayrıca `PaymentAddressId` ile (tek `WHERE`, her satır bir kez). Sorgu ağ süzgeçli (`Network == depozitin ağı`). Adres parametresi kolonun kanonik dönüştürücüsünden geçer (Ethereum küçük harf, TRON birebir).
- **Token zincirdeki token'dır** (`ToChainTokens`, depozit + sıcak cüzdan): `ActualTokenAddress` NULL satır `Token`'ına; kontratlı satır o ağın izin listesinde kontratın token'ına (yanlış token USDC → USDC); listede olmayan kontrat (spam, `0xff…fe`) hiçbir stablecoin beklentisine girmez. `IStablecoinContractRegistry` mutabakata enjekte edildi.
- **Webhook** (`BlockchainWebhookHandler`): geç ödeme ve yanlış token kayıt anında `CONFIRMED` (`MarkReportedFinal`: TRON 20 onay tabanı, Ethereum bildirilen sayı, `ConfirmedAt` = kayıt anı) — iki servis bunları yalnız kesinleşmiş transfer için bildirir (TRON `only_confirmed=true` + solidity düğümü, Ethereum yalnız `finalized`), ardından onay olayı gelmez.
- **Veri düzeltmesi** — migration `20261205103120_T172f_FinalInboundConfirmed` (yalnız veri, şema yok; snapshot değişmedi): `DETECTED` + `TxHash` dolu + `PaymentAddressId` dolu ve (`WRONG_TOKEN_INCOMING` ya da işlemin `CancelledAt`'inden sonra kaydedilmiş `BUYER_PAYMENT`) satırları `CONFIRMED` yapar; `ConfirmedAt = CreatedAt`, TRON'da `ConfirmationCount` 20. İdempotent; Down bilinçli boş.
- **Ethereum servisi** (`erc20.ts`): `decodeTransferLog` yayıcısı `0xff…fe` (EIP-7708 yerel ETH günlüğü) olan kaydı token transferi saymaz — artık spam olarak bildirilmez. Yerel ETH zaten saatlik yerel bakiye kontrolünün işi (FuelLedger).
- Bayat yorumlar: `IAmountValidationService` (iki parametre açıklaması), `WrongTokenRefundRequestedEvent`.

### Tasarım kararları ve gerekçe (öneriyle kaydedildi — ⚠)

| # | Karar | Gerekçe |
|---|---|---|
| 1 | İade depozite **`FromAddress`** ile bağlanır (yeni kolon/bağlantı yok) | Gönderim işi göndereni imzadan önce yazar (depozit; sweep sonrası iadede sıcak cüzdan — 06 §3.8); `RefundFeeSweepQueueJob` kesintiyi depozite zaten aynı yolla atfediyor; `UQ_PaymentAddresses_Network_Address` adres + ağ çiftini tekil kılıyor, yani `(Network, FromAddress)` tek bir depoziti gösterir. Yeni kolon şema + geri doldurma gerektirirdi; aynı bilgiyi taşırdı. Sweep sonrası iade sıcak cüzdandan çıktığı için depozite sayılmaması doğrudur (sıcak cüzdan kapsamında sayılır, T172c). |
| 2 | Geç ödeme ve yanlış token **kayıt anında `CONFIRMED`** | Servisler yalnız kesinleşmiş transferi bildirir; platform zaten iadeyi aynı birimde kuyruğa alarak onları kesin sayıyor; spam satırı aynı kuralla (T148) `CONFIRMED` yazılıyordu. Alternatif — mutabakatın `DETECTED` geç ödemeyi de sayması — gerçekten yolda olan (`DETECTED` normal ödeme) satırla karışırdı; alternatif — servisin geç ödemeye `payment.confirmed` göndermesi — `HandlePaymentConfirmedAsync` iptal edilmiş işlemde tutar doğrulamasını yeniden koşup ikinci iadeyi kuyruğa alırdı. |
| 3 | Yerel ETH günlüğü **iki katmanda** etkisiz: servis bildirmez + mutabakat izin listesi dışı kontratı saymaz | (a) ileriye dönük gürültüyü (spam satırı, admin panelinde sahte spam) keser; (b) var olan beş satırı ve gerçek spam token'ları da kapsar — veri düzeltmesi gerekmez. Yalnız (b) olsaydı her yakıt gönderimi spam satırı yazmaya devam ederdi; yalnız (a) olsaydı eski satırlar ve gerçek spam USDT beklentisine karışırdı. |
| 4 | Veri düzeltmesi **migration** (araç değil) ve dar seçim | Kural "elle DB yazma yok — migration ya da araç". Düzeltilecek olgu kodla belirlenebilir (geç ödeme = iptalden sonra kaydedilmiş `BUYER_PAYMENT`; yanlış token türü hiçbir zaman onaylanmıyordu), ortam bağımsız ve idempotent. İptalden **önce** kaydedilip onayı gelmemiş `DETECTED` ödeme zincirde mi bilinmez → dokunulmaz (mutabakat onu gösterirse doğru sinyal). Dokuz iade ve beş spam satırı için düzeltme gerekmez — yeni kod onları doğru okur. Önizleme sorgusu DEPLOY_RUNBOOK §P.4'te (deneme yayınında beklenen 2 satır). |
| 5 | Ağ süzgeci sorgunun tamamına | `PaymentAddressId` ile gelen satır zaten depozitin ağındadır (webhook `RejectOnNetworkAsync`); `FromAddress` dalında ise aynı dizinin başka ağda bulunması (teorik) karışmayı önler. |

## Devralınan işten değişenler

- **Korundu (satır satır kontrol edildi):** `ReconciliationService` sorgusu ve `ToChainTokens`, webhook `MarkReportedFinal`, migration (SQL + Designer; Designer'ın model gövdesi `AppDbContextModelSnapshot` ile birebir — şema değişmediği için snapshot güncel), `erc20.ts` filtresi, yeni birim testleri (12 metot), `NetworkContractTests` T172f testi, migration provası, sidecar testleri.
- **Düzeltildi:** devralınan iş tüm Unit suite'te 1 testi kırıyordu — `T165_EthereumMismatch_CarriesItsNetwork`: tohum yardımcısı `SeedConfirmedDepositInflowAsync` ETH depozitine TRON ağlı giriş satırı yazıyordu, yeni ağ süzgeci onu (doğru olarak) dışarıda bıraktı. Yardımcı artık satırı depozitin ağında yazar (webhook'un yaptığı gibi).
- **Düzeltildi:** `BlockchainWebhookEndpointTests.WrongTokenIncoming_PersistsRowWithActualTokenAddress` hâlâ `DETECTED` bekliyordu (entegrasyon) → `CONFIRMED` + 20 onay + `ConfirmedAt`.
- **Eklendi:** `DepositRefundReconciliationTests` (SQL Server, migration'lı, 2 test): deneme yayınının dört depozitini satır satır kurar (TRON `TJ5ca…`, `TASUAP…`; Ethereum `0x525b…`, `0x6621…` — iade göndereni karışık harfle yazılır, spam ve `0xff…fe` satırları dahil), zincir 0 → uyuşmazlık yok, `PENDING/DETECTED` boş; kontrol testi: aynı iadelerin göndereni sıcak cüzdan olursa dört depozit uyuşmazlık verir.
- **Eklendi:** bayat yorumlar (`IAmountValidationService`, `WrongTokenRefundRequestedEvent`), 05/06/08/DEPLOY_RUNBOOK + DOC_CHANGELOG, bu rapor, status, memory.
- **Atılan:** yok. Önceki ajanın açıp başlatamadığı `t172f-mssql` konteyneri (port 14372 `t172e-mssql` ile çakışıyordu, "Created" durumda) `docker rm -f -v` ile kaldırılıp 14373'te yeniden açıldı.

## Etkilenen Modüller / Dosyalar

- `backend/src/Skinora.API/Services/Reconciliation/ReconciliationService.cs`
- `backend/src/Modules/Skinora.Transactions/Application/Webhooks/BlockchainWebhookHandler.cs`, `IAmountValidationService.cs` (yorum)
- `backend/src/Skinora.Shared/Events/WrongTokenRefundRequestedEvent.cs` (yorum)
- `backend/src/Skinora.Shared/Persistence/Migrations/20261205103120_T172f_FinalInboundConfirmed.cs` (+ `.Designer.cs`)
- `sidecar-ethereum/src/monitor/erc20.ts`
- Testler: `backend/tests/Skinora.API.Tests/Unit/Reconciliation/ReconciliationServiceTests.cs` (+12, tohum yardımcısı), `Integration/NetworkDimension/NetworkContractTests.cs` (+1), yeni `Integration/NetworkDimension/FinalInboundConfirmedMigrationRehearsalTests.cs` (2), yeni `Integration/NetworkDimension/DepositRefundReconciliationTests.cs` (2), `Integration/NetworkDimension/PayoutHotWalletReconciliationTests.cs` (kurucu), `Integration/BlockchainWebhookEndpointTests.cs` (beklenti); `sidecar-ethereum/src/monitor/erc20.test.ts` (+1), `PaymentScanner.test.ts` (+1)
- Belgeler: `Docs/05_TECHNICAL_ARCHITECTURE.md` (v3.44, §3.3), `Docs/06_DATA_MODEL.md` (v6.42, §3.8), `Docs/08_INTEGRATION_SPEC.md` (v3.53, §3.4, §3.7.4), `Docs/DEPLOY_RUNBOOK.md` (§P.4), `Docs/DOC_CHANGELOG.md`, `Docs/IMPLEMENTATION_STATUS.md`, `Docs/STATUS_CHANGELOG.md`, `.claude/memory/MEMORY.md`

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Depozit mutabakatı o depozitten çıkan bütün giden türleri sayar; bağlama yolu gerekçeli | ✓ | Karar 1; `T172f_A_Refund_Sent_From_The_Deposit_Is_A_Deposit_Outflow` (5 tür × theory), `T172f_A_Deposit_To_Hot_Transfer_Counts_Once_With_Or_Without_Its_Sender` (SWEEP, REFUND_FEE_SWEEP), `T172f_A_Wrong_Token_And_Its_Refund_Count_Toward_The_Token_That_Moved`; SQL Server `DepositRefundReconciliationTests` |
| 2 | Ağ karışmaz | ✓ | `T172f_A_Row_Of_Another_Network_With_The_Same_Sender_Is_Not_This_Deposits`; bozma R2 |
| 3 | Adres karşılaştırması ağın biçimine uygun (Ethereum harf) | ✓ | `T172f_Trial_Ethereum_Deposits_Balance_With_Mixed_Case_Senders_And_Native_Eth_Log_Rows`; SQL Server testinde iade göndereni karışık harf |
| 4 | Geç ödeme kesinleşince `DETECTED`'da kalmaz; iade sonrası `PENDING/DETECTED` boş | ✓ | Karar 2; `NetworkContractTests.T172f_Late_Payment_And_Wrong_Token_Are_Recorded_Confirmed_…` (iki ağ, CHECK'ler SQL Server'da); `DepositRefundReconciliationTests` |
| 5 | Beklenti token'a göre ayrılır; spam ve kanonik dışı satırlar USDT/USDC'ye karışmaz | ✓ | `T172f_A_Spam_Token_Row_Is_Not_Part_Of_The_Stablecoin_Expectation`, `T172f_A_Wrong_Token_Refund_After_The_Sweep_Draws_The_Hot_Wallets_Usdc` |
| 6 | Ethereum yerel ETH günlüğü (`0xff…fe`) token girişi sayılmaz / mutabakatı etkilemez — seçim gerekçeli | ✓ | Karar 3; `erc20.test.ts`, `PaymentScanner.test.ts` T172f testleri; mutabakat testleri |
| 7 | Sıcak cüzdan mutabakatı (T172c) bozulmaz | ✓ | `PayoutHotWalletReconciliationTests` (SQL Server), T172c birim testleri |
| 8 | Deneme yayını DB'sindeki mevcut satırlarla bir sonraki turda uyuşmazlık çıkmaz; veri düzeltmesi migration ile, gerekçeli | ✓ (kodla) | Karar 4; dört depozitin satır satır provası (birim `T172f_Trial_*` + SQL Server); migration provası. Deneme yayını DB'sine dokunulmadı — sürümden sonraki ilk tur (03:00Z) gerçek kanıt olacak; önizleme sorgusu DEPLOY_RUNBOOK §P.4 |
| 9 | Testler (her iade türü, geç ödeme + iade, eksik ödeme + iade + ücret süpürmesi, spam, iki ağ, harf farkı; bozma) | ✓ | Aşağıda |
| 10 | 05/06/08 ve DEPLOY_RUNBOOK'ta mutabakat anlatımı | ✓ | 05 §3.3, 06 §3.8, 08 §3.4 + §3.7.4, DEPLOY_RUNBOOK §P.4 |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Unit — API (+ yeni SQL Server testleri) | ✓ 344/344 | `ReconciliationServiceTests` (12 yeni T172f metodu) + `DepositRefundReconciliationTests` 2 + `FinalInboundConfirmedMigrationRehearsalTests` 2 + `NetworkContractTests.T172f` 2 + `PayoutHotWalletReconciliationTests` 2 (LocalDB, migration'lı) |
| Unit — tüm çözüm (CI filtresi) | ✓ Notifications dışında hepsi | Transactions 1123 · Shared 602 · API 336 · Platform 161 · Auth 96 · Steam 71 · Users 49 · Realtime 44 · Disputes 25 · Fraud 19. Notifications'ın 16 kanal testi bu makinede Testcontainers'ın Docker uç noktasına (`npipe://./pipe/docker_engine`) bağlanamadığı için düştü — değişmeyen modül, ortam sorunu; CI'da Docker var |
| Integration — API `NetworkDimension` | ✓ 202/204 | LocalDB, 18 dk; düşen 2 (`OutboundRowClosureMigrationRehearsalTests.Down_WithAClosureRecord…`, `UserWalletAddressMigrationRehearsalTests.Down_WithTronRowsOnly…`) tek başına koşunca ✓ 2/2 — yük altında zaman aşımı (aynı anda başka ajanın test koşusu vardı) |
| Integration — API webhook / mutabakat / iade / ödeme | ✓ 73/73 | `(~.Integration. ∧ !~.NetworkDimension.) ∧ (~Webhook ∨ ~Reconciliation ∨ ~Refund ∨ ~Payment)` |
| Integration + Contract — Transactions | ✓ 832/832 | LocalDB, `xUnit.MaxParallelThreads=2`, 8 dk 48 sn (paralel koşuda yük kaynaklı `[1 ms]` başlatma zaman aşımları görüldü; düşük paralellikle temiz) |
| sidecar-ethereum | ✓ build + lint · vitest 962/963 | Düşen tek test `walletBackupScript.test.ts` SIGHUP (Windows'ta sinyal; değişmeyen dosya). Prettier yerelde CRLF uyarısı verir; LF kopyada temiz (core.autocrlf artifaktı) |
| `dotnet format --verify-no-changes --severity error` | ✓ | değişen .cs dosyaları |
| `dotnet build Skinora.sln` | ✓ 0 uyarı, 0 hata | |

### Bozma (kritik satırlar bilerek bozuldu)

Betik: her bozmada dosya yedeklenir, satır `sed` ile değiştirilir, ilgili test koşulur, dosya yedekten geri konur (SQL Server: LocalDB, migration'lı).

| # | Bozma | Yakalayan (kırmızı) |
|---|---|---|
| R1 | Depozit çıkışı göndereniyle eşleşmiyor (`FromAddress == address` → hiçbir şey) | birim 9 (beş iade türü, TJ5ca, TASUAP, Ethereum, eksik bakiye, yanlış token iadesi) + SQL Server 1 ✓ |
| R2 | Ağ süzgeci yok (`Network == network` → her zaman doğru) | birim 1 (başka ağda aynı gönderen) ✓ |
| R3 | Sweep / iade ücreti toplamanın `PaymentAddressId` bağı yok | birim 2 (göndereni yazılmamış SWEEP, REFUND_FEE_SWEEP) ✓ |
| R4 | Satır zincirdeki token yerine `Token` kolonuna sayılıyor (T172f öncesi davranış) | birim 4 (spam, yanlış token + iadesi, sweep sonrası USDC iadesi, Ethereum `0xff…fe`) + SQL Server 1 ✓ |
| R5 | İzin listesi dışı kontrat beklenen token'a sayılıyor | birim 2 + SQL Server 1 ✓ |
| R6 | `LATE_PAYMENT_REFUND` depozit çıkış türlerinden çıkarıldı | birim 3 + SQL Server 1 ✓ |
| W1 | Geç ödeme yine `DETECTED` yazılıyor | SQL Server 2 (iki ağ) ✓ |
| W2 | Yanlış token yine `DETECTED` yazılıyor | SQL Server 3 (iki ağ + uç nokta testi) ✓ |
| G1 | Migration iptal anını yok sayıyor (iptalden önce kaydedilmiş ödeme de düzelir) | migration provası 2 ✓ |
| G2 | Migration TRON'da 20 onay tabanını yazmıyor (CHECK ihlali) | migration provası 2 ✓ |
| G3 | Migration hash'siz satırı da düzeltiyor | migration provası 1 ✓ |
| S1 | `decodeTransferLog` `0xff…fe` günlüğünü yine çözüyor | vitest 2 (`erc20.test.ts`, `PaymentScanner.test.ts`) ✓ |

Sonuç: 12/12 bozma yakalandı; eşdeğer bozma yok.

## Altyapı Değişiklikleri

- Migration: `20261205103120_T172f_FinalInboundConfirmed` — yalnız veri (şema ve snapshot değişmedi); Down boş (kasıtlı)
- Config/env değişikliği: Yok
- Docker değişikliği: Yok

## Commit & PR

- Branch: `task/T172f-mutabakat-iadeler`
- Commit: `f5889aaa` — kod + testler; `990c0a18` — rapor, status, belgeler, memory
- PR: #391
- CI: yönetici izler (yönetici düzeni istisnası)

## Known Limitations / Follow-up

- Mutabakat anında yolda olan (yayınlanmış, henüz `CONFIRMED` değil) bir depozit çıkışı zincir bakiyesini düşürmüş ama defterde yokken o tur uyuşmazlık verir; bu T172f'den önce sweep için de böyleydi (davranış değişmedi), iade artık sayıldığı için iadeye de uygulanır. Bir sonraki tur kapatır.
- Migration seçimi `Transactions.CancelledAt`'e dayanır; iptal sonrası izleme yalnız iptal yollarında başlar ve hepsi `CancelledAt` yazar (durum makinesi `OnEntry`). İptalden önce kaydedilip onayı gelmemiş `DETECTED` ödeme bilerek dışarıda.
- Deneme yayını DB'sinde yanlış token satırı var mı bilinmiyor (DB'ye dokunulmadı); önizleme sorgusu gösterecek. Varsa o da `CONFIRMED` olur ve iadesiyle birlikte USDC'de dengelenir.
- `0xff…fe` filtresi EIP-7708'e dayanır (Sepolia'da gözlendi); ana ağda etkinleşmesi beklenir, filtre ana ağda da aynı biçimde çalışır (o adreste kontrat olamaz).

## Notlar

- Working tree: devralınan kısmi iş (8 değişik + 3 yeni dosya, önceki ajan) — görev kapsamında; başka değişiklik yoktu.
- Main CI startup (son 3 run): `47508715299` success, `47508715313` success, `46761885961` success.
- Dış varsayımlar: (1) TRON servisi geç ödeme / yanlış token'ı yalnız kesinleşmiş transfer için bildirir — `sidecar-blockchain/src/tron/TronGridClient.ts` `only_confirmed=true` + `PostCancelMonitor`/`MonitorRegistry` solidity düğümü bekleme; (2) Ethereum servisi yalnız `finalized` blok okur ve geç ödemeye `payment.confirmed` göndermez — `sidecar-ethereum/src/monitor/PaymentScanner.ts` (post_cancel dalı `return`); (3) Sepolia `0xff…fe` günlüğü — görev tanımındaki prova olgusu (5 satır); (4) `UQ_PaymentAddresses_Network_Address` — `PaymentAddressConfiguration.cs`. Paket / plan katmanı yok.
- Deneme yayını (`skinora-trial`) ve volume'lerine dokunulmadı. Önce `t172f-mssql` konteyneri (127.0.0.1:14373) açıldı; Docker Desktop motoru çalışma sırasında iki kez API'ye 500 döndü (konteynerler ayakta kaldı) ve o aralıklarda entegrasyon turları bağlantı zaman aşımıyla düştü. Bu yüzden entegrasyon testleri LocalDB'ye (`(localdb)\MSSQLLocalDB`, T172c'deki gibi) taşındı; konteyner `docker rm -f -v` ile kaldırıldı. `t172e-*` konteynerlerine ve süreçlerine dokunulmadı.
