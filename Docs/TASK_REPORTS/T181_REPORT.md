# T181 — Satış kanalı, P2P sayaçlarının ayrılması ve ödemenin blok zamanı (geçiş 1 ve 2) (⚠ PARA)

**Faz:** F10 | **Durum:** ✓ Tamamlandı (doğrulama tur 1 PASS) | **Tarih:** 2026-12-29

---

## Doğrulama — tur 1: ✓ PASS (2026-12-29)

Bağımsız doğrulama `640aa559` üstünde yapıldı. 11 kabul kriteri ✓; S1, S2, S3 bulgu yok; 32 bozmanın 32'si kırmızı; CI `52399307215` yeşil. Yedi küçük not (S4):

| # | Not | Yapılan |
|---|---|---|
| N1 | `PaymentTimingDecision`'ı yazan görev T199 diye geçiyordu; doğrusu T200 | 06'nın iki yeri ve bu raporun "Known Limitations" maddesi düzeltildi |
| N2 | S05 özeti yeni sayaçtan değil farktan hesaplanıyor; yarıda kesilen tamamlamada P2P sayısı sonraki hesaba kadar bir eksik görünebilir (yalnız gösterim) | Değişmedi, burada kayıtlı |
| N3 | İade açılmasa da alıcıya "iade edildi" bildirimi gider | Backlog `RefundNoticeSentWhenRefundNotOpened` 🟡 |
| N4 | Eski sürüm çalışırsa P2P sayacı geri kalır | DEPLOY_RUNBOOK §N.7 |
| N5 | Gelecekteki blok zamanı kabul ediliyor | Backlog `FutureBlockTimeAccepted` ⚪ |
| N6 | İtibar yenileyicisindeki "yalnız sorumlu tarafı damgalar" yorumu yanlış | `CounterpartyTimeoutExtendsCancelBan` satırına eklendi |
| N7 | Bütün geçmişi içeren düz betik dolu veritabanında 207 verir | Değişmedi: DEPLOY_RUNBOOK §K.4 "Güncelleme" zaten yalnız aralık betiğini istiyor |

**Taşıma.** `git rebase --onto origin/main 418c2040` (`origin/main` = `6280bdda`; T176 ve T180 birleşmiş). Çakışma yalnız belgelerdeydi; 05'in sürümü T180 ile çakıştığı için v3.75 oldu. Kod farkı taşımadan önceki T181 farkıyla aynı (33 dosya); derleme 0 hata, `has-pending-model-changes` temiz. Testler taşıma sonrası yerelde yeniden koşulmadı; CI'da koşar.

## Yapılan İşler

- **Kanal.** Her işlem `Channel` taşır (`P2P` / `MARKETPLACE`); var olan satırlar `P2P` oldu. Pazar yeri işlemi açan kod henüz yok; bugünkü davranış aynıdır.
- **P2P sayıları kanala ayrıldı** (05 §12.2 satır 4–8): eşzamanlı işlem, yeni hesap, iptal sayısı ve yasağı, yüksek hacim, uyuyan hesap, tamamlanan P2P sayısı, S05 listesi.
- **Yasak hesabı pazar yeri işleminde hiç çalışmaz.** Hesap, sınırı aşmış kişide her çağrıda yasağı "şimdi + süre" yapıyor; yalnız sayımı süzmek yetmezdi. Üç çağıran kanala bakar: kullanıcı iptali, süre dolması, süre taraması.
- **İki kanal birlikte sayılmaya devam eder:** puan, başarı oranı, teslim etmeme yaptırımı, aynı çift kuralı.
- **Blok zamanı.** İki ağın dört gelen satır türünde `blockTimestampMs`, `BlockTime`'a yazılır. Zaman olamayacak değer NULL kalır, ödeme yine kaydedilir.
- **İade kanalı.** `PaymentRefundToBuyerConsumer` kanalı artık işlemden okur: pazar yerinde kabul edilmiş ödeme satırı yoksa iade açılmaz (T176'nın parametresi bağlandı).
- **S05 özeti** (`GET /users/me/stats`): tamamlanan işlem sayısından pazar yeri payı düşülür.

## Geçişler

| Geçiş | Getirdiği |
|---|---|
| `20261228201227_T181_MarketplaceChannel` | `Transactions`'a kanal, `PaymentGraceEndsAt`, `DeliveryTimeoutMinutes`, `PayoutReleasedAt`; `Users.P2PCompletedTransactionCount` (eski sayaçla dolar); `CK_Transactions_Channel`; indeksler |
| `20261228201315_T181_PaymentBlockTime` | `BlockTime`, `PaymentTimingDecision`, `RefundEvaluatedAt`; iki CHECK; süzgeçli indeks. Eski satır NULL kalır |

`Down`, `P2P` dışı satır varsa durur ve hiçbir şey silmez. İkinci geçişte de aynı denetim var: yalnız o geri alınırsa birincinin denetimi hiç çalışmaz, pazar yeri ödemelerinin blok zamanı ve yönetici kararları silinirdi.

**Prova.** Dolu veritabanında Up, Down, Up: `MarketplaceChannelMigrationRehearsalTests`. Yinelenebilir SQL betiği `sqlcmd` ile iki kez yukarı, iki kez aşağı koşuldu, hatasız.

**Büyük tablo** (LocalDB; 200.004 kullanıcı, 500.001 işlem, 500.001 zincir satırı). Satır sayıları değişmedi, P2P sayacı yanlış kullanıcı 0. Ölçüm testi geçiciydi, repoda değil.

| Adım | 1. koşu | 2. koşu |
|---|---|---|
| Geçiş 1 Up | 4,31 sn | 4,62 sn |
| Geçiş 2 Up | 1,27 sn | 0,87 sn |
| Geçiş 2 Down | 0,98 sn | 0,51 sn |
| Geçiş 1 Down | 0,61 sn | 0,53 sn |

## Kabul Kriterleri Kontrolü

Testler, dosya adı yazılmadıysa `MarketplaceChannelIsolationTests`'tedir.

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Kanal geçişi; eski satırlar `P2P` | ✓ | `Up_Down_Up_Keeps_Every_Row_And_Fills_Only_The_P2P_Count`, `Channel_Check` (9) |
| 2 | P2P sayacı eski sayaçla dolar | ✓ | Aynı prova testi, B22 |
| 3 | Satır 4–8'in süzgeçleri, sınıf başına test | ✓ | `Row4_…` (2), `Row5_…` (4), `Row6_…` (2), `Row7_…`, `Row8_…`; S05 özeti `Own_Stats_…` |
| 4 | Sınırı aşmış kişinin pazar yeri iptali yasağı ilerletmez | ✓ | `Row5_User_Cancel_Moves_…`, `Row5_Payment_Timeout_…`, `Row5_Deadline_Scanner_…` |
| 5 | Puan, oran, yaptırım, aynı çift iki kanalı sayar | ✓ | `Both_Channels_…` (3 test) |
| 6 | `Down` durur | ✓ | `Down_Stops_And_Drops_Nothing_…`, `The_First_Migrations_Own_Down_Stops_Too` |
| 7 | Blok zamanı geçişi | ✓ | Prova testi, `Timing_Decision_Check` (4), `Refund_Evaluated_Check` (5) |
| 8 | `blockTimestampMs` yazılır; 1970 oluşmaz | ✓ | `PaymentBlockTimeTests`: `Every_Incoming_Row_…` (iki ağ), `A_Value_That_Cannot_Be_…` (7), `Wrong_Token_Spam_And_Late_…` |
| 9 | P2P kararı `BlockTime`'a bakmaz | ✓ | `P2P_Decision_Is_The_Same_Whatever_The_Block_Time`: 14 sahne; tam, fazla, eksik, eşik altı, iki ödeme, dondurma, geç, iptal |
| 10 | Eski satır NULL; P2P `REFUND_BLOCKED`'da `RefundEvaluatedAt` boş | ✓ | Prova testi; 9. satırın testi, B20 |
| 11 | O1, O3 | ✓ | "Değişen mevcut testler"; 05, 06, 07 güncellendi |

## Test Sonuçları

| Tür | Sonuç |
|---|---|
| Birim (CI "3. Unit test" süzgeci, bütün çözüm) | ✓ 3505/3505 |
| Entegrasyon ve sözleşme, LocalDB | ✓ 2712/2712: API 1368, Transactions 974, Notifications 100, Fraud 82, Platform 77, Disputes 62, Admin 22, Shared 21, Payments 6. İlk koşuda üç test düştü, aşağıda |
| `dotnet format --verify-no-changes` (değişen dosyalar), `has-pending-model-changes` | ✓ temiz |

**İlk koşuda düşen üç test:**

- `Both_Channels_Same_Pair_Rule` (2): **testin hatasıydı.** İki satırın bitiş zamanı eşitti, sıra satır kimliğine, yani rastlantıya kalıyordu. Bitiş zamanları ayrıldı; 8 yinelemede yeşil. Üretim kodu değişmedi. Transactions'ın tamamı düzeltmeden sonra yeniden koşuldu.
- `AdminRolePermission_Insert_And_Read_RoundTrips` (1): LocalDB'ye bağlanırken zaman aşımı. O sırada aynı LocalDB'de başka koşular vardı. Admin tek başına yeniden koşuldu, 22/22.

Yerelde koşulmayan: Auth, Steam ve Realtime'ın entegrasyon testleri (dokunulmadı) ve Docker isteyenler; CI'da koşar. Ön yüz ve servisler değişmedi.

## Bozma tablosu

Her bozma tek tek uygulandı, ilgili test LocalDB'de koşuldu, dosya geri alındı. Sayı: kırmızı / koşulan.

| # | Bozma | Kırmızı |
|---|---|---|
| B1 | Eşzamanlı işlem sayısı kanala bakmıyor | 1 / 2 |
| B2 | Yeni hesap sayısı kanala bakmıyor | 1 / 2 |
| B3 | İptal sayısı kanala bakmıyor | 1 / 2 |
| B4 | Kullanıcı iptalinde yasak hesabı atlanmıyor | 1 / 2 |
| B5 | Süre dolmasında atlanmıyor | 1 / 2 |
| B6 | Süre taramasında atlanmıyor | 1 / 2 |
| B7 | Yüksek hacim kanala bakmıyor | 1 / 2 |
| B8 | Uyuyan hesap toplam sayaca bakıyor | 1 / 2 |
| B9 | P2P sayacı iki kanalı sayıyor | 1 / 1 |
| B10 | S05 listesi süzülmüyor | 1 / 1 |
| B11 | S05 özetinden pazar yeri payı düşülmüyor | 1 / 1 |
| B12 | Oran ve aynı çift yalnız P2P'yi sayıyor | 2 / 3 |
| B13 | Teslim etmeme yaptırımı yalnız P2P'yi sayıyor | 1 / 1 |
| B14 | Blok zamanının alt sınırı yok | 3 / 7 |
| B15 | Üst sınırı yok | 1 / 7 |
| B16.1–4 | Dört yazma yerinden biri yazmıyor (ayrı ayrı) | 2 / 2 (her biri) |
| B17 | Geç bildirim bilinen zamanı eziyor | 1 / 1 |
| B18 | Ödeme kararı sırası `BlockTime`'a göre | 1 / 14 |
| B19 | Ödeme kararı gelecekteki `BlockTime`'a bakıyor | 14 / 14 |
| B20 | P2P'de `RefundEvaluatedAt` yazılıyor | 2 / 14 |
| B21 | İade tüketicisi kanala bakmıyor | 1 / 2 |
| B22 | Geçiş P2P sayacını doldurmuyor | 1 / 1 |
| B23 | Geçiş 1 `Down` denetimi yok | 1 / 1 |
| B24 | Geçiş 2 `Down` denetimi yok | 1 / 2 |
| B25 | CHECK'te `IS NOT NULL` yok | 1 / 5 |

- B12'de ilk koşuda yalnız oran testi kırmızı oldu: aynı çift testi "yalnız P2P say" bozmasını yakalamıyordu. Test iki kanal sırasıyla güçlendirildi. Yukarıdaki sıralama hatası da düzeldikten sonra bozma üç kez yeniden koşuldu, üçünde de 2 / 3.
- B24'te tek kırmızı, yalnız ikinci geçişin geri alındığı hâldir. İkisi birlikte geri alınınca tek veritabanı işlemindedirler; birincinin durması ikinciyi de geri alır.

## Değişen mevcut testler (O1)

Yalnız `Skinora.Shared.Tests/Unit/EnumTests.cs`: enum sayısı 33 → 35 ve iki yeni enum'un değerleri. Test her yeni enumda bunu ister (05 §12.2'nin izin verdiği liste). P2P davranış testleri değişmedi, 02 §24.1 istisnası kullanılmadı.

## 05 §12.2 tablosunda olmayan okuyucular

- `UserProfileService` (S05 özeti): kanala göre sayması gerekiyordu; tabloya satır 31 olarak yazıldı.
- `BlockchainPayoutVerifier`: ağa aittir, değişmesi gerekmiyor; "değişmeyenler" listesine yazıldı.

## Kararlar ve emin olunmayanlar (⚠ PARA, yönetici görmeli)

1. **S05 özeti** toplam sayaçtan pazar yeri payını düşerek hesaplanır, yeni sayaçtan okunmaz: var olan bir test yalnız eski sayacı dolduruyor ve değişmeden geçmesi gerekiyordu (O1).
2. **"Kabul edilmiş ödeme yoksa iade yok" kuralı** pazar yerinin bütün iptallerine uygulanır, yalnız yönetici iptaline değil. Para açısından güvenli yön: alıcı bekler, yönetici alarm alır. 05 §12.2 satır 29'un tutar kısmı sonraki görevlerdedir.
3. **2020-01-01'den eski zaman da NULL olur.** Kriter 0, negatif ve eksik değeri sayıyor; saniye cinsinden gelen değer de 1970 üretirdi. Alan boş (`null`) gelirse webhook artık reddedilmez.
4. **Geçişten sonra eski sürüm bir işlem tamamlarsa** P2P sayacı o kişinin sonraki işlemine kadar geri kalır; yalnız uyuyan hesap kuralını etkiler. Geçiş zaten backend durdurulmuşken uygulanır (DEPLOY_RUNBOOK §K.10).
5. **İlan sihirbazı** satıştaki eşyayı S05 listesinden okuyup soldurur. Pazar yerinde satıştaki eşya soldurulmaz, gönderimde `ITEM_ALREADY_LISTED` alır; T184 ve arayüz görevlerinde bakılmalı.
6. **`(SellerId, Status)` indeksi** geçiş 1'de, `(Network, Status, PayoutEligibleAt)` 06 §9.12'nin 4. adımında.

## Bulunan, düzeltilmeyen kusur (bugünkü P2P)

Alıcı ödemeyip süre dolduğunda, iptal sınırını daha önce aşmış **satıcının** yasağı da "şimdi + süre" ile yeniden başlar: süre dolmasında yasak hesabı iki taraf için de çalışır. Geçici testle ölçüldü (yasak ileri gitti). P2P davranışı değişmesin diye düzeltilmedi; backlog `CounterpartyTimeoutExtendsCancelBan`. T176'da kusur görülmedi.

## Etkilenen Modüller / Dosyalar

- **Transactions:** `Lifecycle/` (`FraudPreCheckService`, `TransactionCancellationService`, `TransactionEligibilityService`, `TransactionListService`), `Reputation/` (`CancelCooldownEvaluator`, `ITransactionReputationRefresher`, `ReputationAggregator`, yeni `MarketplaceCompletedTransactionCounter`), `Timeouts/` (`DeadlineScannerJob`, `TimeoutExecutor`), `Transfers/PaymentRefundToBuyerConsumer`, `Webhooks/` (`BlockchainWebhookHandler`, `BlockchainWebhookPayloads`), iki varlık ve yapılandırmaları
- **Users:** `User`, `UserConfiguration`, `UserProfileService`, yeni `IMarketplaceCompletedTransactionCounter`
- **Shared / API:** `TransactionChannel`, `PaymentTimingDecision`, iki geçiş; `UsersModule` (kayıt)
- **T176 ile ortak dosyalar:** `BlockchainWebhookHandler`, `PaymentRefundToBuyerConsumer`, `TimeoutExecutor`, `DeadlineScannerJob`, `BlockchainTransaction` ve yapılandırması. T180'in dosyalarına dokunulmadı.

## Gerçek Uç
- Gerçek uç: yok. Servisler `blockTimestampMs`'i zaten gönderiyor; istek biçimi değişmedi.

## Altyapı Değişiklikleri
- Geçiş: iki (yukarıda), T176'nınkinden sonra. Ortam değişkeni, Docker, yeni bağımlılık: yok.

## Commit & PR
- Dal: `task/T181-satis-kanali`; taban `origin/main` `6280bdda` (yapım sırasında `9cebdcb4`, doğrulamada `418c2040`)
- Commit (taşıma sonrası): `7b87cb9d` (kod ve geçişler) · `80abb60f` (testler) · `aa3bafb1` (test sırası düzeltmesi) · belgeler, rapor ve kapanış
- PR: #436
- CI: yönetici izler

## Known Limitations / Follow-up
1. `RefundEvaluatedAt`'i ve zaman kararlarını T200, `PayoutReleasedAt`'i T201 yazar.
2. Dal `git rebase --onto origin/main 418c2040` ile taşındı (yukarıda).

## Notlar
- Working tree: başlangıçta temiz (`C:\projects\Escrow-T181`, `9cebdcb4`'ten); sonda yalnız kancanın yazdığı `BYPASS_LOG` satırları.
- Main CI (Adım 0): `52374807962` (CI, `15a6946d`) success, `52374808016` (Docker) success, `52362570693` (CI, `642f0dfc`) success.
- Dış varsayım: yok.
- **Dal koruması istisnası.** Dal T176'nın commit'lerini de taşıdığı için kanca commit'leri durdurdu. Projenin belgeli ve kayıtlı istisnası (`SKINORA_ALLOW_BUNDLED` ve gerekçe) kullanıldı; satırları `Docs/BYPASS_LOG.md`'de (son commit ve push'un satırları kancaca sonradan eklendiği için commit'siz kalır). İstisnayı görev talimatı adıyla vermedi, tabanın talimatla böyle seçilmesinden çıkardım; yönetici görmeli.
