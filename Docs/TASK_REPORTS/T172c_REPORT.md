# T172c — Satıcı ödemesi sıcak cüzdan mutabakatına girer (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı — doğrulama PASS (HEAD `d4414e04`), 2 × S4 kapanışta kapandı | **Tarih:** 2026-11-29

**Kaynak:** T172 prova planı tur 10 doğrulaması (2026-11-29). Sıra: T172 provasından ve gerçek para pilotundan (T173) önce — proje sahibi kararı 2026-11-29 (modal).

## Hata

`SellerPayoutQueueJob` satıcı ödemesi satırını `FromAddress = ""` ile yaratıyordu ve hiçbir yer geri yazmıyordu: gönderim işi (`OutgoingTransferDispatchJob`) depozitten çıkan satırlara depoziti, sweep sonrası iadeye sıcak cüzdanı yazıyor, `SELLER_PAYOUT` dalını atlıyordu. `ReconciliationService.ReconcileHotWalletAsync` sıcak cüzdan çıkışını yalnız `FromAddress == sıcak cüzdan` satırlardan sayıyor. Sonuç: her `CONFIRMED` satıcı ödemesi sıcak cüzdanın beklenen bakiyesinden düşülmüyordu → ilk ödemeden sonraki turda iki ağda (TRON + Ethereum) yanlış uyuşmazlık (gerçek bakiye beklenenden ödeme toplamı kadar az). Para kaybı yok. Hatanın testlerde görünmemesinin sebebi: mutabakatın mevcut testi ödeme satırını `FromAddress = sıcak cüzdan` ile tohumluyordu — üretimin hiç yazmadığı bir değer.

## Yapılan İşler

- **Gönderen gönderimde yazılır** (`OutgoingTransferDispatchJob`): `SELLER_PAYOUT` satırına her denemede, onay kapısı / durdurma anahtarı / ağ kontrollerinden sonra ve imzadan önce `BlockchainAddress.Canonicalize(ağın sıcak cüzdanı)` yazılır. Ağın sıcak cüzdan adresi tanımsızsa ödeme **eskisi gibi** gönderilir (adres hiçbir zaman ödemeye kapı değildi — imza servisi kendi anahtarıyla imzalar), satır boş gönderenle kalır, uyarı log'u yazılır. İstek gövdesi değişmedi (`FromHotWallet` ödemede `false` kalır; servis ödemeyi zaten sıcak cüzdandan imzalar).
- **Mutabakat göndereni boş eski ödemeyi sayar** (`ReconciliationService`): sıcak cüzdan sorgusuna tek koşul eklendi — `Type = SELLER_PAYOUT AND Network = <turun ağı> AND FromAddress = ''` olan `CONFIRMED` satır da sıcak cüzdan çıkışıdır. Diğer türler adresle eşleşmeye devam eder; göndereni boş iade sıcak cüzdana yazılmaz (iade her zaman göndereni imzadan önce yazar, tahmin edilmez).
- Bayat yorumlar düzeltildi: `SellerPayoutQueueJob` ("nothing writes it back"), `OutboundTransferExpectation` ve `OutgoingTransferConfirmationJob` ("a payout never records one").

### Tasarım kararları ve gerekçe

| # | Karar | Gerekçe |
|---|---|---|
| 1 | Gönderen **gönderimde** yazılır, yaratılırken değil (öneriyle kaydedildi — ⚠) | (a) Satırın imzalandığı andaki sıcak cüzdanı kaydeder — yaratma ile gönderim arasında adres değişirse doğru olan imzadaki adres; (b) T172c'den önce kuyruğa girmiş ama henüz gönderilmemiş (`PENDING`, onay kapısında bekleyen) ödemeleri de düzeltir; (c) sweep sonrası iadenin (T158 (f)) mevcut kuralıyla aynı yer ve biçim; (d) `SellerPayoutQueueJob`'a yeni bağımlılık gerekmez. |
| 2 | Eski satırlar için **veri düzeltmesi yok; mutabakat kendi ağında sayar** (öneriyle kaydedildi — ⚠) | Sıcak cüzdan adresi veritabanında değil ortam yapılandırmasında (`HOT_WALLET_ADDRESS` / `ETHEREUM_HOT_WALLET_ADDRESS`, 05 §3.3) — bir EF migration'ı adresi bilemez; bir araç ise canlı para tablosuna toplu yazma (canlı ön kontrol kuralı) demektir. Kural kalıcı ve dar: ödeme sıcak cüzdandan başka yerden çıkamaz, ağ `Network` kolonundan okunur (boş adres ağ söylemez). Aynı kural "adres tanımsızken gönderilmiş ödeme" kenar durumunu da kapatır. Deneme yayını DB'sindeki eski satırlar sürüm açılınca ilk turda kendiliğinden doğru sayılır. |
| 3 | Kanonik biçim açıkça çağrılır | Kolon dönüştürücüsü (`CanonicalChainIdentifierConverter`) zaten kanonik yazar; açık çağrı sweep sonrası iade yolundaki satırla aynı ve belleğe yüklü satırı da kanonik tutar (bozma M5 bu yüzden eşdeğer — aşağıda). |

## Etkilenen Modüller / Dosyalar

- `backend/src/Modules/Skinora.Transactions/Application/Transfers/OutgoingTransferDispatchJob.cs` — ödeme dalı
- `backend/src/Skinora.API/Services/Reconciliation/ReconciliationService.cs` — sıcak cüzdan sorgusu + `network` parametresi
- `backend/src/Modules/Skinora.Transactions/Application/Transfers/SellerPayoutQueueJob.cs`, `OutboundTransferExpectation.cs`, `OutgoingTransferConfirmationJob.cs` — yorum
- Testler: `backend/tests/Skinora.Transactions.Tests/Unit/Transfers/OutgoingTransferDispatchJobTests.cs` (+5), `backend/tests/Skinora.API.Tests/Unit/Reconciliation/ReconciliationServiceTests.cs` (+3; tohum yardımcısına `network` ve ödeme başına ayrı üst işlem), yeni `backend/tests/Skinora.API.Tests/Integration/NetworkDimension/PayoutHotWalletReconciliationTests.cs` (2, migration'lı SQL Server)
- Belgeler: `Docs/05_TECHNICAL_ARCHITECTURE.md` (v3.42, §3.3 "Reconciliation kapsamı"), `Docs/06_DATA_MODEL.md` (v6.41, §3.8 `FromAddress`), `Docs/07_API_DESIGN.md` (v4.29, §9.32), `Docs/08_INTEGRATION_SPEC.md` (v3.51, §3.7.6), `Docs/DEPLOY_RUNBOOK.md` (§P.4 `reconciliation-mismatch`), `Docs/DOC_CHANGELOG.md`, `Docs/plan/11_F9.md` (v1.33, görev tanımı), `Docs/IMPLEMENTATION_STATUS.md`, `Docs/STATUS_CHANGELOG.md`, `.claude/memory/MEMORY.md`

## `FromAddress` okuyucuları taraması (kabul 4)

| Okuyucu | Etki |
|---|---|
| `ReconciliationService` sıcak cüzdan kapsamı | Düzeltildi (bu görev). Depozit kapsamı `PaymentAddressId` ile okur; ödemenin `PaymentAddressId`'si `NULL` — etkisiz. Soğuk kapsam `ColdWalletTransfer.FromAddress` — ayrı tablo, etkisiz. |
| `OutboundTransferExpectation.Sender` (onay işinin Ethereum durum okuması T158 (g), kapatma aracı T157/T172a) | Ödemede boşsa ağın sıcak cüzdanını kullanıyordu; artık satırdaki aynı kanonik değer gelir — beklenti değişmez. |
| `OutboundRowClosureService` | Boş gönderenli satırı kapatırken doğrulanan göndereni zaten yazıyordu (T172a); dolu satırda satırınkini korur — değişmez. |
| `AdminWalletOverviewService` iade ücreti defteri, `RefundFeeLedger`, `RefundFeeSweepQueueJob` | Yalnız iade türlerini (`RefundTypes`) okur; ödeme kapsam dışı. |
| `MultiAccountDetector` | Yalnız `BUYER_PAYMENT.FromAddress`. |
| `AmountValidationService`, webhook işleyici | Gelen satırlar. |
| Frontend (`OutboundClosurePanel` adaylar, `NetworkWalletsCard` soğuk aktarımlar) | Aday listesinde `fromAddress` taşınır ama gösterilmez; soğuk aktarım ayrı tablo. Gönderilmemiş eski ödemede boş, gönderilmişte sıcak cüzdan görünür — davranış etkisi yok. |
| SQL betikleri / raporlar (`scripts/`, `tools/`) | `FromAddress` okuyan yok. DEPLOY_RUNBOOK §D'deki `TRANSFER_UNVERIFIED` sorgusu kolonu yalnız listeler; "satırın `FromAddress`'i boş bir payout" notu eski satırlar ve adres tanımsız durumu için hâlâ geçerli. |

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Görev tanımı `11_F9.md` (T172b'den sonra) + status tablosu | ✓ | `Docs/plan/11_F9.md` "Task T172c"; `IMPLEMENTATION_STATUS.md` T172c satırı |
| 2 | Yeni ödemelerde `FromAddress` = ağın sıcak cüzdanı (kanonik); diğer türler değişmez | ✓ | `T172c_Tron_Payout_Records_The_Hot_Wallet_As_Its_Sender_And_Is_Sent_As_Before`, `T172c_Ethereum_Payout_Records_The_Canonical_Hot_Wallet`, `T172c_A_Payout_Waiting_On_A_Deferral_Still_Records_Its_Sender_Before_It_Is_Sent`, `T172c_A_Payout_Without_A_Configured_Hot_Wallet_Is_Still_Sent_With_An_Empty_Sender`, `T172c_A_Configured_Hot_Wallet_Does_Not_Change_A_Deposit_Refunds_Or_A_Sweeps_Sender`; mevcut T158f / sweep / iade testleri yeşil |
| 3 | Göndereni boş eski `CONFIRMED` ödeme doğru ağda sayılır, ağ karışmaz | ✓ | `T172c_A_Payout_Without_A_Sender_Is_Still_Hot_Wallet_Outflow`, `T172c_Each_Network_Counts_Only_Its_Own_Payouts_Without_A_Sender`, `T172c_Only_A_Confirmed_Payout_Falls_Back_…`; SQL Server: `PayoutHotWalletReconciliationTests` (2) |
| 4 | `FromAddress` okuyucuları tarandı | ✓ | Yukarıdaki tablo |
| 5 | Testler + bozma + tüm Unit + ilgili entegrasyon | ✓ | Aşağıda |
| 6 | Belgeler + rapor | ✓ | 05/06/07/08/DEPLOY_RUNBOOK + DOC_CHANGELOG; bu rapor |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Hedefli birim | ✓ 26/26 + 85/85 | `ReconciliationServiceTests` (3 yeni), `OutgoingTransferDispatchJobTests` (5 yeni) |
| SQL Server (LocalDB, migration'lı) | ✓ 2/2 | `PayoutHotWalletReconciliationTests`: gerçek gönderim işi iki ağda ödemeyi gönderir, gönderen yazılır (Ethereum'da sağlama harfli yapılandırma → küçük harf), onaylanır; eski boş gönderenli ödemelerle birlikte gerçek mutabakat iki ağda 0 uyuşmazlık, `RECONCILIATION_MISMATCH` denetim kaydı yok; eski TRON ödemesi Ethereum hesabına girmez |
| Unit (tüm çözüm, CI filtresi) | ✓ 2626/2626 | Transactions 1121 · Shared 602 · API 292 · Platform 161 · Notifications 158 · Auth 96 · Steam 59 · Users 49 · Realtime 44 · Disputes 25 · Fraud 19; `dotnet test Skinora.sln --filter "FullyQualifiedName!~.Integration&FullyQualifiedName!~.Contract"` |
| Kapanış (S4-2 sonrası) | ✓ Unit 2628/2628 · Integration 45/45 · format rc=0 | `OutgoingTransferDispatchJobTests` T172c 7/7 (2 yeni); Unit aynı CI filtresi (Transactions 1123); Transactions Integration `~Transfer|~Reconciliation|~Payout` LocalDB 45/45; `dotnet format --verify-no-changes --severity error` değişen test dosyası rc=0 |
| Integration — API | ✓ 905/905 (8 dk) | `INTEGRATION_TEST_SQL_SERVER=(localdb)\MSSQLLocalDB`, `--filter FullyQualifiedName~.Integration` |
| Integration + Contract — Transactions | ✓ 832/832 (4 dk 47 sn) | aynı bağlantı, `--filter "FullyQualifiedName~.Integration|FullyQualifiedName~.Contract"` · `dotnet format --verify-no-changes --severity error` (değişen .cs dosyaları) rc=0 |

### Bozma (kritik satırlar bilerek bozuldu)

| # | Bozma | Yakalayan |
|---|---|---|
| M1 | Mutabakatın boş gönderen kuralı kapalı | birim 2 + SQL Server 2 ✓ |
| M2 | Kuralda ağ süzgeci yok (`Network == network` → `true`) | birim 1 (iki ağ testi) + SQL Server 2 ✓ |
| M3 | Kural bütün sıcak cüzdan çıkış türlerine (boş gönderenli iade de sayılır) | birim 1 ✓ |
| M4 | Gönderim işi ödemeye gönderen yazmıyor | gönderim birim 3 + SQL Server 1 ✓ |
| M5 | `Canonicalize` kaldırıldı | **eşdeğer bozma** — kolon dönüştürücüsü (`CanonicalChainIdentifierConverter`, `FromAddress`'e bağlı) zaten küçük harfe çevirir; davranış değişmiyor |
| M6 | Sıcak cüzdan göndereni sweep'e de yazılıyor | gönderim birim 2 ✓ |

Sonuç: 5/5 davranış değiştiren bozma yakalandı; 1 eşdeğer.

## Doğrulama

| Alan | Sonuç |
|---|---|
| Doğrulama durumu | ✓ PASS — bağımsız doğrulama alt ajanı (Opus, high), HEAD `d4414e04`, dal CI `46250776081` success; doğrulayıcının bozma tablosu 7/7 davranış değiştiren bozma yakalandı, 1 eşdeğer |
| Bulgu sayısı | 2 × S4 (S1–S3 yok) |
| Düzeltme gerekli mi | Hayır (merge'i engellemiyor); ikisi de kapanışta kapandı |

### Kapanışta kapanan bulgular

| # | Bulgu | Kapanış |
|---|---|---|
| S4-1 | Belge: sıcak cüzdan adresi değişirse göndereni boş eski `CONFIRMED` ödemeler yeni adresin hesabına yazılır (kalıcı yanlış uyuşmazlık); rapor "rotasyon prosedürü yok" diyordu, oysa DEPLOY_RUNBOOK §C'de adres değiştirme yordamı var | DEPLOY_RUNBOOK §C yordamına adım 5: adım 1'den önce o ağın göndereni boş `CONFIRMED` `SELLER_PAYOUT` satırlarını say, sonra eski (kanonik) adresle tek işlemde, `@@ROWCOUNT` beklenen sayıyla tutmazsa `ROLLBACK`; sayım 0 ise atlanır. "Known Limitations" düzeltildi |
| S4-2 | Test: gönderenin imzadan önce yazılması yalnız Success ve Deferred yollarında sınanıyordu | 2 yeni birim testi: `T172c_A_Payout_Retried_After_A_Transient_Failure_Keeps_Its_Sender` (PENDING, `RetryCount` 1, gönderen yazılı), `T172c_A_Payout_Rejected_At_Signing_Keeps_Its_Sender_On_The_Failed_Row` (InvalidRequest → FAILED, gönderen yazılı). Bozma: gönderen yazımı imzadan sonraya, yalnız Success/Deferred'a taşındı → eski 5 T172c testi yeşil, yeni 2 test kırmızı; geri alındı |

## Altyapı Değişiklikleri

- Migration: Yok (şema değişmedi, veri düzeltmesi yok — karar 2)
- Config/env değişikliği: Yok
- Docker değişikliği: Yok

## Commit & PR

- Branch: `task/T172c-mutabakat-payout`
- Commit: `8b22afbf` — kod + testler; belge/rapor commit'i ardından
- PR: #386
- CI: yönetici izler (yönetici düzeni istisnası)

## Known Limitations / Follow-up

- Sıcak cüzdan adresi değiştirilirse, göndereni boş eski ödemeler **yeni** sıcak cüzdanın hesabına yazılır. Adres değiştirme yordamı DEPLOY_RUNBOOK §C'de var; kapanışta adım 5 eklendi: değişiklikten önce bu satırlar eski adresle, beklenen satır sayısı kontrollü tek işlemde doldurulur (öneriyle kaydedildi — ⚠). Gerçek ağ DB'si temiz başlarsa yalnız adres tanımsızken gönderilmiş ödeme boş kalabilir. Gönderimde yazılan ödemeler etkilenmez (adres satırda).
- Gönderilmemiş eski ödeme satırları ilk gönderim denemesinde gönderen alır; gönderilmiş ama `DETECTED`/`CONFIRMED` eski satırlar boş kalır ve mutabakat kuralıyla sayılır.

## Notlar

- Working tree: temiz (dal `origin/main` `f444ea38`'den, yönetici açtı).
- Main CI startup (son 3 run): `40123187918` success, `40123187746` success, `40117126878` success.
- Dış varsayım: yok (dış servis, paket, plan katmanı yok). İç varsayım ölçüldü: `FromAddress` kolonunda kanonik dönüştürücü var (bozma M5), boş dize karşılaştırması SQL Server'da çalışıyor (SQL Server testi).
- Deneme yayını (`skinora-trial`) ve volume'lerine dokunulmadı; Docker kullanılmadı (LocalDB).
