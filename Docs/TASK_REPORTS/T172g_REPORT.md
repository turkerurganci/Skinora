# T172g — Teslim doğrulaması takas korumasına uyar (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı — (1)–(10) tamam; (10) 2026-12-12 ölçümüyle kapandı | **Tarih:** 2026-12-12

## Satıcının ödeme bekleme süresi (kabul kriteri 6) — ölçüldü

Ölçüm: `TradeProtectionWaitTimeTests.Seller_Wait_From_Trade_To_Payout` (SQL Server LocalDB, gerçek işler, sahte saat; her iş üretim sıklığında: teslim taraması ve aktarım işleri dakikada bir, mutabakat 5 dakikada bir; Steam dünyası dakika dakika: takasta eşya satıcıdan çıkar, alıcının bağlam 16'sında 7 gün durur, sonra bağlam 2'ye geçer).

| Bileşen | `auto_send_enabled = true` | `auto_send_enabled = false` |
|---|---|---|
| 1 Takas → `DeliveryVerifiedAt` (tarama izi bağlam 16'da görür) | 9 dk 30 sn | 9 dk 30 sn |
| 2 Teslim → `PayoutEligibleAt` (`payout_settlement_days` = 7) | 7 gün | 7 gün |
| 3 Pencere → bağlam 2'de ilk görüş | 0 (koruma pencereden 9,5 dk önce kalktı) | 0 |
| 4 İlk → ikinci görüş = `SettlementVerifiedAt` | 1 sa 00 dk | 1 sa 00 dk |
| 5 Doğrulandı → SWEEP satırı | 0 | 0 |
| 6 SWEEP onayı | **ölçülmedi** (testte aynı dakikada onaylandı; gerçekte TRON dakikalar, Ethereum ~15 dk — tahmin) | aynı |
| 7 SWEEP onayı → `SELLER_PAYOUT` satırı | 0 | 0 |
| **Takas → `SELLER_PAYOUT` satırı** | **7 gün 1 sa 9 dk 30 sn** | **7 gün 1 sa 9 dk 30 sn** |
| 8 Satır → yayın | 0 | admin onayı bekler (AD41; insan süresi, ölçülmedi) |

**Doğrulama tur 1 düzeltmelerinden sonra (2026-12-09):** temiz yolda süre **değişmedi** (aynı test yeniden koşuldu, 7 gün 1 sa 9 dk 30 sn). Yalnız anormal okuma görülen işlemde eskalasyon bir okuma (~15 dk) gecikir; araya anormal okuma giren işlemde ödeme, anomaliden sonraki iki temiz bağlam-2 görüşünü (≥ 60 dk) bekler (aşağıda "Doğrulama tur 1 düzeltmeleri").

**Ölçülmeyenler:** Steam'in 7 gün sonrasındaki gün sınırı payı **r** gerçek Steam'de ölçüldü (2026-12-12, S18: koruma takas + 7 gün + 40–55 dk'da kalktı, gün sınırına yuvarlama yok; r ≈ 0, testteki varsayımla uyumlu), gerçek sweep süresi, admin onay süresi. Tahmini gerçek toplam: **7 gün + r + ~1 sa 10 dk + sweep** (+ kapı kapalıyken admin onayı). Bugünkü (T172g öncesi) yol: 8 gün + koruma yüzünden pratikte admin'e düşüyordu (S18 `SETTLEMENT_AMBIGUOUS_DEPARTURE`).

> **Devralındı (2026-12-09):** Önceki yapımcı oturumu yeniden başlayınca durdu (5 commit, son 3'ü push edilmemiş; 38 değişmiş + 9 yeni dosya commit edilmemiş). Bu ajan alt iş talimatlarını (A–F) diff'le karşılaştırdı, eksikleri tamamladı, bütün testleri ve bozmaları kendisi koştu. Ayrıntı "Devralınan işten değişenler".

**Kaynak:** teslim doğrulama tasarımı ve 2026-12-08 ölçümleri (takasla ilgisiz hesabın teklif listesi korumadaki eşyanın izini veriyor; okuma sınırı); proje sahibi kararları 2026-12-08/09 (modal): sade akış, iz yolu açılış kapısını beklemez, `payout_settlement_days` 7, izsiz eşya ilana kapalı, hukuk maddesi. Sıra: gerçek para pilotundan (T173) önce.

## Hata

Steam Takas Koruması (Temmuz 2025) alıcıya gelen eşyayı 7 gün herkese açık envanterde göstermiyor; teslim kanıtı ("alıcının açık envanterinde sınıf sayımı arttı") bu sürede oluşmuyordu → süre sonunda yanlış teslim imzası, itiraz, iade; mutabakat da yalnız açık envantere bakıyordu (S18: `SETTLEMENT_AMBIGUOUS_DEPARTURE`, 2026-12-05).

## Yapılan İşler

- **Platform oturumu (sidecar-steam):** `steam-session` açık bağımlılık; WebBrowser refresh token Docker secret'tan (`steam_platform_refresh_token`; env yalnız development/test; dosya+env `CREDENTIAL_AMBIGUOUS`, bozuk/süresi geçmiş `CREDENTIAL_INVALID`); `getWebCookies()` ile çerez, yarı ömürde ve oturumsuz cevapta bir kez yenileme + bir kez tekrar; geri çekilme 1-2-4…30 dk, üst üste 3 hata → `down`; dosya yoksa servis açılır, uç 503 `PLATFORM_SESSION_NOT_CONFIGURED`. `/health` `steam-platform-session` yalnız healthy|degraded (asla 503). İlk giriş aracı `src/tools/platformLogin.ts` (QR ya da etkileşimli; parola yazılmaz) — yazıldı, **çalıştırılmadı**. Grafana: `steam-platform-session-down`, `steam-platform-token-expiring`.
- **Teklif listesi okuması:** `GET /api/partner-inventory/:steamId?token=` (iç anahtar); Steam'e yalnız `GET /tradeoffer/new/partnerinventory/` (izin listesi; başka yöntem/yol programlama hatası); bağlam 16 ve 2; sonuç `READ` / `INVALID_LINK` (yalnız ölçülmüş "Trade Offers can only be sent to friends" biçimi) / `UNREADABLE` (`STEAM_UNAVAILABLE`, `RATE_LIMITED`, `PLATFORM_SESSION_DOWN`). Ayrı `PlatformAccountQueue`: 12/dk, 429'da tekrar yok, soğuma 60→120→240→600 sn, 20 sn'den uzun bekleyecek istek hemen `RATE_LIMITED`. Metrikler + log (belirteç/çerez loglanmaz, istek logunda `token` maskelenir).
- **Eşya izi (backend `Skinora.Shared/Steam`):** `ItemCertificateDecoder` (XOR + `CEconItemPreviewDataBlock`), `ItemTrace` = `v1:d…:p…:w<float32 bitleri>:s…` + çıkartma/anahtarlık; itemid/killeater/inventory/customname hariç; çözülen itemid = assetid şartı; sağlama baytları **denetlenmiyor** (formül bulunamadı — plan §3 izin veriyor; güvenlik tam ayrışma + zorunlu alanlar + itemid=assetid).
- **İlan / hazır-onay:** izsiz eşya ilan edilemez ve hazır-onayı alamaz (`ITEM_NOT_TRACEABLE`, 422); hazır-onayında taze satıcı okumasında iz ilanla aynı olmalı (değilse `ItemNoLongerAvailable`); alıcının teklif listesi okunur = taban (`BuyerTraceBaselineAt`); aynı iz zaten alıcıdaysa `BuyerTraceAlreadyHeldAt` (otomatik teslim/mutabakat kapalı → admin); okunamazsa ret `SteamUnavailable` (503); geçersiz bağlantı → `BUYER_TRADE_URL_INVALID` (422) + alıcıya bildirim (24 sa'te en çok bir).
- **Teslim:** `DeliveryEvidence.BUYER_TRACE_SEEN = 8`; yeterlilik `BUYER_CONFIRMED ∨ (SELLER_ASSET_GONE ∧ (INVENTORY_DELTA ∨ BUYER_TRACE_SEEN))`; yanlış teslim imzası `¬BUYER_TRACE_SEEN` ister; iz yolu (gitti + tek eşleşme) açılış kapısını beklemez, sınıf sayımı yolu kapının arkasında; ikiz iz / okunamaz → Inconclusive; tabanda vardı → asla Delivered. Süre sonu: satıcıda → iptal + iade; gitti + alıcıda yok (iki taraf okundu) → yanlış teslim yolu; alıcı 48 sa okunamazsa `DELIVERY_BUYER_UNREADABLE` admin uyarısı (para park).
- **Mutabakat (`SettlementTraceDecision`, saf fonksiyon):** `payout_settlement_days` 7 (yalnız seed değerindeyse 8→7); bağlam 16 → bekle (`PayoutEligibleAt + 48 sa` sonra `SETTLEMENT_PROTECTION_OVERDUE`); bağlam 2 ilk görüş damgalanır, ≥ 60 dk sonraki ayrı okumada → `SettlementVerifiedAt`; 2→16 damgayı sıfırlar; ikiz → `SETTLEMENT_TRACE_AMBIGUOUS`; 2'den sonra kayıp → `SETTLEMENT_AMBIGUOUS_DEPARTURE`; alıcıda yok → satıcı tarafı (açık envanter ya da satıcının teklif listesi bağlam 16'da iz) → geri alma imzası (kapı kapalı → admin), yoksa Ambiguous; okunamaz → bugünkü 48 sa eşiği; izsiz → `SETTLEMENT_UNTRACEABLE_ITEM`, tabanda vardı → `SETTLEMENT_TRACE_ALREADY_HELD`. Okuma aralığı 15 dk. Alıcı onayı yolu da aynı mutabakattan geçer. Her okuma `PartnerInventoryObservations` (yalnız ekleme). Ödeme yine `outbound.auto_send_enabled` kapısından.
- **Geçersiz bağlantı (kriter 7):** `PUT /api/v1/transactions/{id}/buyer-trade-url` (yalnız alıcı; ACCEPTED…ITEM_DELIVERED; kabuldeki doğrulamanın aynısı); `BuyerTradeUrlInvalidNotificationConsumer` (4 dil); frontend `BuyerTradeUrlNotice` (uyarı + form), iki hata kodunun 4 dil metni.
- **Taklit (T172d, kriter 8):** gerçek biçimli sertifika kodlayıcısı; takasta assetid değişir ve sertifika yeniden kodlanır; alıcıya varan eşya `protectedUntil` (varsayılan 7 gün) → `/api/inventory`'de görünmez, partner-inventory'de bağlam 16; `/api/partner-inventory`; kollar `expire-protection`, `link-invalid/valid`, `partner-unavailable`, `rate-limit`, `session-down`, `reverse --seller-context`; izsiz ve ikiz eşya tohumlama; refresh token sırrı taklide verilmez.
- **Veri:** migration `20261208224523_T172g_TradeProtectionTrace` (Transaction iz kolonları + kısıtlar, `PartnerInventoryObservations`, ayarlar 84–86, `payout_settlement_days` 8→7 yalnız seed değerindeyse).
- **Belgeler:** 02 (v4.23), 03 (v3.14), 04 (v4.17), 05 (v3.46), 06 (v6.44), 07 (v4.30), 08 (v3.55), DEPLOY_RUNBOOK (§C, §H.5, §I.6, yeni §Q Platform Steam hesabı, §K.9, §L.9), `INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md` §9, `DOC_CHANGELOG.md`, `secrets/README.md`. Hukuk: gizlilik metninde (4 dil) teklif listesi okuması maddesi, `LEGAL_TEXT_DATE` 2026-12-09 (ToS sürümü değişmedi).
- **e2e:** happy-path (smoke/ui), multi-network, emergency-hold yeni akışa uyarlandı (koruma kaldırılır, ikinci görüş ve okuma aralığı 1 dk); yeni `settlement-trace.spec.ts` (korumada teslim → bağlam 16'da bekler → iki görüş → ödeme; izsiz ilan `ITEM_NOT_TRACEABLE`; korumada geri alma → admin, ödeme yok). Playwright zaman aşımı 20 → 30 dk.

### Tasarım kararları (sahip kararları + plan §9 önerilenleri)

| # | Karar | Gerekçe |
|---|---|---|
| K1 | WebBrowser refresh token, elle yenileme (~yılda 2) | Parola/2FA sırrı yok; yazılabilir sır deposu yok; bedeli alarmlı elle yenileme |
| K2 | Sertifika çözümü backend'de | Para kararının girdisi; saf fonksiyon, bozma testleri backend'de |
| K3 | `payout_settlement_days` 7 (sahip) | Güvenlik artık bağlam 2 kuralında; 8 bir gün boşa bekletir |
| K4 | Hazır-onayında alıcı okunamazsa ret | Ödeme öncesi; kimsenin parası bağlı değil |
| K5 | Teslimde okunamama 48 sa sonra admin uyarısı | Para park kalır; yalnız görünürlük |
| K6 | Token dosyası yoksa `degraded` | Okunamayan alıcı tarafı her yerde bekletir; satıcı okumaları sürer |
| K7 | Hazır-onayında iz değişmişse ret | Alıcı ilandaki eşyayı kabul etti |
| K8 | customname izde değil | Koruma içinde değiştirilemez; ham sertifika denetim için saklanır |
| K9 | İkinci görüş ≥ 60 dk (ayar) | Tek bayat okumaya ve gecikmeli geri alma yansımasına karşı |
| K10 | Teslimde 16 + 2 okunur | Steam davranışı değişirse de görür |
| K11 | Ayrı açılış anahtarı yok; iz yolu kapı dışı (sahip) | İki para kapısı (ödeme onayı) zaten var |
| S2 | İzsiz eşya ilana kapalı (sahip) | Admin'in de ek kanıtı yok |

## Devralınan işten değişenler

- **Düzeltildi — bırakılmış bozma (⚠ PARA):** `SettlementVerificationService.cs`'te `if (transaction.BuyerTraceAlreadyHeldAt is not null)` satırı `if (false)` olarak bırakılmıştı (önceki alt ajanın bozma denemesi geri alınmamıştı; tabanda olan eşya mutabakattan geçebilirdi). Geri alındı; aynı bozma bu turda yeniden koşuldu ve yakalandı (B5c).
- **Düzeltildi:** `TransactionLifecycleEndpointTests.Factory.Reset()` yeni `PartnerInventoryObservations` satırlarını silmiyordu → hazır-onay testinden sonra sınıfın 58 testi `FOREIGN KEY constraint failed` ile kırılıyordu. Reset'e `ExecuteDelete` eklendi.
- **Düzeltildi:** `DOC_CHANGELOG.md` girdileri dosyanın 2. satırına tek satır olarak yazılmıştı → her belgenin bölümünün en üstüne taşındı (giriş kuralı). 07 başlığında sürüm artmış ama tarih/cümle T172c'de kalmıştı → güncellendi.
- **Doğrulandı ve korundu:** alt iş A (sidecar-steam), B (taklit), C (bağlantı yenileme) commit'leri; D (backend testleri, bekleme ölçümü), E (belgeler, hukuk), F (e2e) commit edilmemiş işi — talimatlarındaki maddeler diff'te var; eksik bulunmadı.
- **Eklendi:** bütün bozmaların (backend + sidecar + taklit) bu turda yeniden koşulması, bu rapor, status, memory.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Platform hesabı oturumu, secret, kendiliğinden yenileme, sağlık + alarm, runbook | ✓ | `PlatformSession.test.ts`, `platformCredentials.test.ts`, `HealthController.test.ts`, `compose-secrets.test.mjs`; Grafana kuralları; DEPLOY_RUNBOOK §Q (gereksinim: 2026-12-08 ölçümünde ücretsiz, Steam Guard'sız hesap yetti) |
| 2 | Bağlam 2/16 okuması, teklif asla gönderilmez, üç sonuç, hız sınırlı kuyruk + 429 geri çekilme, metrik + log; takas bağlantısı kabulde zorunlu | ✓ | `PartnerInventoryFetcher.test.ts`, `PlatformAccountQueue.test.ts`, `PlatformHttpClient.test.ts` (POST send / cancel reddi), `noOfferSending.test.ts` (statik), `partnerInventoryRoute.test.ts`; bozma S1–S3, S5–S6; kabulde zorunluluk T172g öncesinden (`TransactionAcceptanceService`) |
| 3 | Sertifika çözümü, iz, ilan ve hazır-onayında işleme yazılır, izsiz eşya otomatik yola girmez | ✓ | `ItemCertificateDecoderTests` (üç gerçek sertifika), `ItemTraceTests`, `TransactionReadinessServiceTests.T172g_*`, `Create_Untraceable_Item_Returns_422_ItemNotTraceable`; izsiz eşya ilana kapalı (sahip S2); bozma B9, B13, B14 |
| 4 | Taban: aynı iz alıcıda varsa otomatik teslim/mutabakat kapalı | ✓ | `T172g_Trace_Already_With_The_Buyer_…`, `Trace_Already_Held_At_Baseline_Is_Never_Delivered_…`, `TraceAlreadyHeldAtBaseline_IsTraceAlreadyHeld_…`; bozma B5a–c |
| 5 | Teslim: iz 16/2 + satıcıdan gitti → kanıt; süre sonu iptal/yanlış teslim yolları korunur | ✓ | `DeliveryVerificationServiceTests.Trace_*`, `DeliveryTimeoutRoundTests.Trace_*` (S18 senaryosu imza değil, teslim), `DeliveryPollingJobTests.Trace_*`; bozma B4b, B6b, B7, B8, B10, B11 |
| 6 | Mutabakat iki görüş ≥ 1 sa, 16'da bekle, geri alma/admin, 48 sa; alıcı onayı da mutabakattan; ödeme admin kapısından; bekleme süresi raporun başında | ✓ | `SettlementTraceDecisionTests`, `SettlementVerificationServiceTests` (iz yolu), `SettlementVerificationJobTests`, `TradeProtectionWaitTimeTests` (iki koşu); bozma B1–B4a, B5c, B6, B12 |
| 7 | Geçersiz bağlantı → alıcıdan yenisi; okunamayan süre admin'e | ✓ | `T172g_Buyer_Trade_Link_Invalid_…_Once_Per_24h`, `BuyerTradeLinkInvalid_IsInconclusive_AndAsksTheBuyer…`, yenileme ucu testleri (C), `Trace_Buyer_Unreadable_Past_The_Threshold_Alerts_Admins_Once…` |
| 8 | Taklit yeni okumayı taklit eder | ✓ | `sidecar-fake` `partnerInventory.test.ts`, `trialSteam.test.ts`, `itemCertificate` testleri; bozma F1–F2 |
| 9 | Testler (üç sertifika, taban, teslim, geri alma, 16→2, iki görüş, ikiz, okunamama, 429, oturum düşmesi), bozma, 05/06/08/runbook | ✓ | Yukarıdakiler + bozma tablosu (aşağıda) + belgeler |
| 10 | 12 Ara S18 Tec-9 ölçümü (16 → 2, sertifika alanları aynı) kanıt dosyasında | ✓ | Geçiş 2026-12-12 17:52:01Z – 18:07:05Z (takas + 7 gün + 40–55 dk; gün sınırına yuvarlama yok); sertifika alanları birebir aynı, assetid aynı; hiçbir varsayım çürümedi — `evidence/T172g_b32_s18_protection_end_2026-12-12.md` |

## Test Sonuçları

- `dotnet build backend/Skinora.sln`: 0 hata.
- **Birim** (`FullyQualifiedName!~.Integration&FullyQualifiedName!~.Contract`, enum değişti → tümü): Transactions 1183, Shared 714, API 338, Notifications 172, Platform 161, Steam 103, Auth 96, Users 49, Realtime 44, Disputes 25, Fraud 19 — hepsi geçti. (Notifications'ın 16 Telegram/Discord testi Docker kapalıyken Testcontainers'a düşüyor; `INTEGRATION_TEST_SQL_SERVER` LocalDB ile 172/172.)
- **Entegrasyon** (LocalDB, `INTEGRATION_TEST_SQL_SERVER`): Transactions 831/831, API 930 (ilk koşuda 62 kırık: 58'i yukarıdaki Reset hatası, 4'ü LocalDB bağlantı zaman aşımı — düzeltmeden sonra o beş sınıf 99/99), Platform 75, Notifications 90, Fraud 82, Disputes 58, Auth 41, Admin 22, Shared 16, Payments 6 — hepsi geçti.
- **sidecar-steam:** vitest 357/357, lint, format (LF), `tsc`, build. **sidecar-fake:** vitest 208/208, lint (0 hata; 33 `no-explicit-any` uyarısı test dosyalarında), format (LF), `tsc`, build. **compose-secrets:** 26/26.
- **frontend:** lint, `tsc --noEmit`, vitest 488/488.
- **e2e:** `tsc --noEmit`, lint, prettier (LF), `playwright test --list` 43 test / 12 dosya. Yığın yerelde koşulmadı (Docker RAM). **Düzeltme (doğrulama tur 2, S2):** `settlement-trace.spec.ts` o zaman hiçbir CI işinde koşmuyordu (matriste `test:trace` yoktu); "CI koşar" yalnız diğer 11 dosya için doğruydu. Tur 2'de kendi advisory işi eklendi — sonucu aşağıda.

### Bozma (kritik satırlar bilerek bozuldu, test koşuldu, geri alındı)

Betik: her bozma tek dosyada tam metin değişikliği (eşleşme tam bir kez), ilgili test projesi/filtresi koşuldu, dosya bayt bayt geri yazıldı (her satırda geri yükleme doğrulandı; sonunda `git status backend/src sidecar-*` temiz). **27/27 bozma yakalandı.**

| # | Bozma | Kırılan test | Örnek |
|---|---|---|---|
| B1 | Bağlam 2'de ilk görüş hemen `Verified` (ikinci görüş koşulu yok) | 8 | `Context2_FirstSighting_IsNeverVerified_EvenLongAfterTheWindow`, `TradeProtectionWaitTimeTests` |
| B2 | İki görüş arası 60 dk → 0 | 11 | `Context2_SecondSighting_TooSoon_Waits`, `Context2_TheGapIsTheConfiguredOne` |
| B2b | Ayar varsayılanı 60 → 1 | 2 | `SettlementSettingsProviderTests.Zero_Negative_Garbage…`, `SecondContext2Sighting_LessThanAnHourLater_IsPending` |
| B3 | Bağlam 16 korumasız sayılır | 10 | `Context16_AtTheWindowStart_DoesNotPay`, `Sequence_16_16_2_2_…` |
| B4a | Mutabakat: çoklu eşleşme tek sayılır | 6 | `MoreThanOneMatch_IsTwinTrace_NeverVerified`, `TwinTraceAtTheBuyer_IsTraceAmbiguous` |
| B4b | Teslim: çoklu eşleşme tek sayılır | 3 | `Trace_Twin_At_The_Buyer_Is_Inconclusive` |
| B5a | Hazır-onay: taban (alıcıda zaten var) denetimi atlanır | 3 | `T172g_Trace_Already_With_The_Buyer_Confirms_But_Closes_The_Automatic_Route` |
| B5b | Teslim: `BuyerTraceAlreadyHeldAt` denetimi atlanır | 3 | `Trace_Already_Held_At_Baseline_Is_Never_Delivered_Nor_A_Signature` |
| B5c | Mutabakat: `BuyerTraceAlreadyHeldAt` denetimi atlanır (devralmada kodda bırakılmış olan bozma) | 1 | `TraceAlreadyHeldAtBaseline_IsTraceAlreadyHeld_WithoutAnyRead` |
| B6 | Mutabakat: okunamaz → "yok" sayılır | 5 | `NoInformation_IsUnreadable_NeverAbsence`, `BuyerUnreadable_IsInconclusive_NotADeparture` |
| B6b | Teslim: okunamaz alıcı tarafı "bilinen" sayılır | 6 | `Trace_Buyer_Side_Unreadable_…_Never_A_Signature`, `Trace_Buyer_Unreadable_Past_The_Threshold_…` |
| B7 | Yeterlilik `DELTA ∨ İZ` → `DELTA ∧ İZ` | 4 | `IsSufficientForDelivery_FullMatrix_WithTrace` |
| B8 | İz yolu açılış kapısını aşmaz (PendingReview) | 4 | `Trace_S18_TradeProtected_…_Delivered_With_The_Gate_Closed` |
| B9 | Sertifikada itemid = assetid denetimi kaldırılır | 5 | `ItemIdNotEqualToAssetId_IsInvalid`, `A_Certificate_Naming_Another_Asset_Is_Never_A_Match` |
| B10 | Yanlış teslim imzasında `¬BUYER_TRACE_SEEN` kaldırılır | 3 | `IsMisdeliverySignature_FullMatrix_WithTrace` |
| B11 | Açılış kapısı okuması atlanır (hep açık) | 10 | `Gate_Closed_Holds_Inventory_Evidence_For_Review`, `DeliveryConfirmationServiceTests.Gated_*` |
| B12 | Mutabakat okuma aralığı (15 dk) yok sayılır | 4 | `TraceReadInterval_ARowCheckedRecentlyIsNotReadAgain`, `TradeProtectionWaitTimeTests` |
| B13 | Hazır-onayında "iz ilandan farklı" reddi kaldırılır | 1 | `T172g_Item_Trace_Changed_Since_Listing_Is_Refused_ItemNoLongerAvailable` |
| B14 | İlanda izsiz eşya reddi kaldırılır | 1 | `Create_Untraceable_Item_Returns_422_ItemNotTraceable` |
| S1 | Sidecar izin listesine `POST /tradeoffer/new/send` | 3 | `refuses POST …/tradeoffer/new/send before anything is sent`, statik `noOfferSending` |
| S2 | 429'da istek hemen tekrarlanır | 1 | `429 → RATE_LIMITED, the account cools down, the request is NOT repeated` |
| S3 | Ağ hatası (UNREADABLE) → `INVALID_LINK` | 1 | `a network error → UNREADABLE STEAM_UNAVAILABLE` |
| S4 | Platform oturumu sağlıkta `unhealthy` (503) | 3 | `session down → 200 + degraded (never 503)` |
| S5 | Okuma logu belirteci yazar | 2 | `logs partner, contexts, result and duration — never the token or a cookie` |
| S6 | İstek logunda `token` maskelenmez | 2 | `the trade token reaches no log line and no error body` |
| F1 | Taklit: korumalı eşya `/api/inventory`'de görünür | 6 | `hides a protected item from /api/inventory (not listed, not counted)…` |
| F2 | Taklit: bağlam 16 ↔ 2 ters | 15 | `moves to context 2 by itself when the 7 days pass` |

Not: B9 ve B10'un ilk koşusu betiğin Windows kabuğunda `;` ayırıcısı yüzünden test komutunu çalıştıramadı (sonuç okunamadı, "kırılmadı" değil); `&` ile yeniden koşuldu ve yakalandı. B14 ilk koşuda yanlış test projesine (Transactions; ilan reddi orada test edilmiyor) yöneltilmişti — 0 kırık; API testleriyle yeniden koşuldu, 1 kırık. Bu bozma yalnız uç testiyle yakalanıyor.

## Altyapı Değişiklikleri

- Yeni Docker secret `steam_platform_refresh_token` (yalnız `skinora-steam-sidecar`); env `STEAM_PLATFORM_REQUESTS_PER_MINUTE` (12), `STEAM_PLATFORM_COOLDOWN_SECONDS` (60).
- Migration `20261208224523_T172g_TradeProtectionTrace`; ayarlar 84–86 (`settlement.unprotected_second_sighting_minutes` 60, `settlement.trace_read_interval_minutes` 15, `settlement.protection_overdue_hours` 48), 61 `payout_settlement_days` 8→7.
- Grafana alarmları `steam-platform-session-down`, `steam-platform-token-expiring`.

## Doğrulama tur 1 düzeltmeleri (2026-12-09)

Doğrulama tur 1: ✗ FAIL (HEAD `15f46787`; tek sebep S3-1, Orta). Düzeltilenler:

| # | Bulgu | Ne yapıldı |
|---|---|---|
| S3-1 (Orta) | Steam taze çerezleri sürekli reddederse oturum hiç `down` olmuyordu (`getWebCookies` başarısı sayacı sıfırlıyordu) | `PlatformSession`: reddedilen çerez takımları **ayrı** sayılır (her takım bir kez), sayaç yalnız Steam bir sayfayı kabul edince sıfırlanır (`recordPageAccepted`, fetcher çağırır). Reddedilmeden sonraki yenileme 1 → 2 → 4 … 30 dk geri çekilir; bu sürede oturumsuz cevap yenilemesiz `PLATFORM_SESSION_DOWN` (okuma başına `getWebCookies` yok). Üst üste 3 takım → `down`, sağlık `degraded`, `skinora_steam_platform_session_up` 0. `down`'da yeni çerez almak oturumu açmaz; bekleme dolunca tek okuma deneme olarak gider, sayfa kabul edilirse `up`. Gerçek `PartnerInventoryFetcher` + gerçek `PlatformSession` akış testi (`sessionRejectionFlow.test.ts`: her istek giriş yönlendirmesi; 6 okumada 4 `getWebCookies`, 7 istek, `down`, gauge 0; deneme okuması; Steam kabul edince `up`). Yapay sıralı eski test gerçek sırayla yeniden yazıldı. Kod yorumu, DEPLOY_RUNBOOK §Q.4 (+ alarm satırı), 05, 08 §2.4 hata tablosu davranışla aynı |
| e2e (yönetici) | Seed temizliği `PartnerInventoryObservations`'ı silmiyordu → `Transactions` silinemiyor, sonraki testler `PK_Users` | `e2e/src/db.ts` temizliğine eklendi (Transactions'tan önce). Migration'da Transactions'a FK veren başka yeni tablo yok (tek `CreateTable`; snapshot'ta Transactions'a FK veren 10 tablo, diğerleri zaten listede ya da kullanıcıya göre siliniyor) |
| B-1 | 16 → 2 geçişi okumanın iki isteği arasına düşerse aynı eşya iki sayılıyordu (ikiz, yapışkan) | `PartnerTraceReadResult.Read`: aynı assetid iki bağlamda → tek eşleşme, bağlam 2. Bütün okuyucular sonucu buradan kurduğu için teslim, mutabakat ve hazır-onay tabanında aynı |
| B-4 (+B-1 yapışkanlığı) | Tek okuma yapışkan eskalasyon üretebiliyordu | `SettlementTraceDecision.ConfirmAnomaly`: `TwinTrace`, `LeftAfterUnprotected`, `NotWithBuyer` (→ `TRACE_AMBIGUOUS`, `AMBIGUOUS_DEPARTURE`, `REVERSAL_GATED`/geri alma) ancak **art arda iki okumada** eskale olur. İlk anormal okuma `AnomalyUnconfirmed` → `Pending`, `Transactions.SettlementAnomalySeenAt` damgalanır, satıcı tarafı okunmaz. Temiz okuma damgayı siler; okunamayan tur dokunmaz. **Ödeme öne çekilmez:** `Verified` yalnız `Decide`'dan gelir ve anomaliden sonraki ilk temiz bağlam-2 görüşü yeni ilk görüş olur. Sütun T172g migration'ına eklendi (main'de değil; Designer + snapshot elle, `dotnet ef migrations has-pending-model-changes` → değişiklik yok; migration provası geçti). e2e geri alma senaryosunun bekleme bütçesi iki tura çıkarıldı |
| B-6 | `ItemCertificateDecoder` yorumu "dört iz alanı zorunlu" diyordu | Yorum ve 08 §2.3 kodla aynı: decoder `itemid` ister, iz `paintwear` + `paintseed` ister, `defindex`/`paintindex` yoksa anahtarda `-` |
| B-5 | Kullanıcı Sözleşmesi mutabakat maddesi "8 gün" diyordu | 4 dilde 7 güne ve takas korumasına uyarlandı (iz, teklif listesi, ≥ 60 dk iki okuma). Gizlilik metni değişmedi. **Sapma:** destek SSS'sindeki "8 gün" cevabı da aynı şekilde düzeltildi (sözleşmeyle çelişmesin diye). `NEXT_PUBLIC_TOS_VERSION` artırılmadı — T173 kriterine bağlı (T168 kararı); `LEGAL_TEXT_DATE` zaten 2026-12-09 |
| B-2, B-3 | Bilgi | Ölçüldü (2026-12-12, kriter 10): B-2 bağlam 2 cevabı desen, aşınma ve sertifikayı taşıyor (mutabakat bağlam 2'de çalışır); B-3 Steam belirteçsiz okumaya da 200 dönüyor, servis belirteçsiz isteği 400 ile reddediyor, belirteç okuma kapısı değil (ürün yolu her zaman gönderir). Kod değişmedi |

**Testler (düzeltmelerden sonra, kendi koşumum):** sidecar-steam vitest 360/360, tsc + eslint temiz · backend tüm Unit-filter (enum değişti) — Transactions 1194, Shared 714, API 338, Notifications 172, Platform 161, Steam 104, Auth 96, Users 49, Realtime 44, Disputes 25, Fraud 19, hepsi geçti · Transactions Integration (LocalDB) 837/837 · API Integration (Migration/Settlement süzgeci, LocalDB) 47/47 · `dotnet format --verify-no-changes`: CRLF dışında bulgu yok (yerel autocrlf) · frontend vitest 488/488, tsc temiz · e2e tsc temiz (koşulmadı — Docker/deneme yığını kuralı).

**Bozma (her biri uygulandı, test koşuldu, geri alındı):**

| # | Bozma | Sonuç |
|---|---|---|
| S9 | `getWebCookies` başarısı reddedilme serisini sıfırlar (eski hata) | ✓ 4 kırık (akış testi dahil) |
| S10 | Reddedilmeden sonra geri çekilme yok (okuma başına yenileme) | ✓ 2 kırık |
| S11 | `down`'dayken yenileme oturumu `up` yapar | ✓ 1 kırık |
| S12 | Kabul edilen sayfa seriyi sıfırlamaz | ✓ 2 kırık |
| S13 | Fetcher `recordPageAccepted` çağırmaz | ✓ 5 kırık |
| M23 | Aynı assetid iki bağlamda iki eşleşme sayılır | ✓ Transactions 3 + Steam 1 kırık |
| M24 | İlk anormal okuma beklemeden eskale olur | ✓ 12 kırık |
| M25 | Temiz okuma anomali sayacını sıfırlamaz | ✓ 5 kırık |
| M26 | Anomaliden sonra iki görüş sayımı yeniden başlamaz (ödeme öne çekilir) | ✓ 3 kırık |
| M27 | Okunamayan tur anomali sayacını sıfırlar | ✓ 2 kırık |
| M28 | Servis `SettlementAnomalySeenAt`'i yazmaz | ✓ 4 kırık |

Sonda `git status` temiz: izlenen dosyalarda bozma kalmadı.

## Doğrulama tur 2 düzeltmeleri (2026-12-09)

Doğrulama tur 2 (HEAD `a825f46a`): yeni bulgular yalnız Düşük/Bilgi (S1–S4). Düzeltilenler:

| # | Bulgu | Ne yapıldı |
|---|---|---|
| S1 | Anormal ve temiz okumalar dönüşümlü gelirse (ör. 2, 2, ikiz …) işlem ne doğrulanıyor ne eskale oluyordu — süresiz, sessiz bekleme | **Genel bekleme tavanı:** `SettlementTraceDecision.CapOverdue` (`Decide` → `ConfirmAnomaly` → `CapOverdue`). Bekleyen her adım (`WaitProtected`, `WaitProtectedAgain`, `WaitFirstUnprotected`, `WaitSecondSighting`, `AnomalyUnconfirmed`) `now > PayoutEligibleAt + settlement.protection_overdue_hours` (48 sa) olunca `ProtectionOverdue` → admin `SETTLEMENT_PROTECTION_OVERDUE`. Yeni gerekçe eklenmedi, mevcut kod genelleştirildi (daha sade; admin ekranı ayrıntıda nedeni adıyla yazar: "korumalı bağlamında (16)", "son okuma anormal (teyitsiz)", "iki temiz görüş tamamlanamadı"). Ödeme açmaz; `Verified`, eskale eden adımlar ve okunamayan tur değişmez (okunamama eşiği aynı). Tek seferlik: `EscalateAsync`'in `SettlementEscalatedAt` idempotency'si. Gerekçe 0 sınıfında kaldı (yapışkan değil): sonra iki temiz bağlam-2 görüşü gelirse tur yine doğrulanır, ödeme yine onay kapısından. Ayar açıklaması (seed 86, katalog etiketi "Mutabakat süre aşımı eskalasyon eşiği") T172g migration'ında güncellendi (main'de değil). Belgeler: 02, 03, 05 §4.4a "Bekleme tavanı", 06, 08 §2.3.1, DEPLOY_RUNBOOK §I.6 (+ admin adımı nedenlere ayrıldı). **Grafana:** yeni kural gerekmedi — eskalasyon `SettlementReviewRequiredEvent` yayımlar, `admin-money-alarm-raised` (`kind = notifications.settlement-review-admin`) her gerekçede zaten ateşler |
| S2 | `settlement-trace.spec.ts` hiçbir CI işinde koşmuyordu | `ci.yml` e2e matrisine advisory `T172g settlement-trace` işi (`script: test:trace`, 50 dk: iki test mutabakat cron'unu bekler — ~15 + ~13 dk — artı imaj/yığın). YAML `js-yaml` ile ayrıştırıldı (12 bacak); e2e `tsc` temiz. Spec yerelde koşulmadı. Rapordaki "CI koşar" iddiası düzeltildi (Test Sonuçları). **Sonuç:** PR CI'ındaki bu işin sonucu ilk koşudan sonra okunmalı — bu rapor yazılırken henüz koşmamıştı |
| S3 | Eski 8 gün / "kesin tarih" kalıntıları | Satıcı başlığı 4 dilde "en erken": TR "Ödemeniz en erken {date} tarihinde yapılacak", EN "… on {date} at the earliest", ES "… como pronto el {date}", ZH "最早将于 {date}"; 04 §7.3 tablosu aynı ifadeye çekildi; `StateActionPanel.test.tsx` "at the earliest"ı denetliyor. 8 gün → 7 gün + iki görüş: DEPLOY_RUNBOOK §I (geri alma/devir paragrafı), 08 §3.7 (Ethereum sweep), `SettlementNotice.tsx` yorumu, 10 §MVP (kapsam + risk satırı), DEFERRED_BACKLOG `P2P-SettlementTiering` (iki açık satır), `.env.example`, `SettlementVerificationJob` yorumu, `DeliveryConfirmationServiceTests` yorumu, `emergency-hold.spec.ts` yorumu. 02 satır 711 (T168 notu) tarihçe: olduğu gibi bırakıldı, yalnız "T172g ile 7 gün" eki. **Bilerek dokunulmayanlar:** tarihçe/changelog/arşiv satırları; seed 76 ve migration'lardaki ücret tamponu açıklaması, `FinancialCalculator`, 05 §3, 06 Id 76, 10 kapasite satırı, 08 §3.4 ve sidecar/Grafana yorumlarındaki "~8 gün" — bunlar depozit adresinin açık kalma süresinin yaklaşık değeri (7 gün + Steam gün sınırı payı ≤ 1 gün + ≥ 1 sa ≈ 7–8 gün), hâlâ doğru; seed açıklamasını değiştirmek yeni veri migration'ı isterdi |

**Testler (kendi koşumum, düzeltmelerden sonra):** backend tüm Unit-filter (`FullyQualifiedName!~.Integration&FullyQualifiedName!~.Contract`) — Transactions 1209, Shared 714, API 338, Notifications 172 (LocalDB ortam değişkeniyle), Platform 161, Steam 104, Auth 96, Users 49, Realtime 44, Disputes 25, Fraud 19, hepsi geçti · Transactions Integration (LocalDB) 842/842 · frontend vitest 488/488, `tsc` temiz, eslint + prettier (değişen dosyalar) temiz · e2e `tsc --noEmit` temiz, prettier temiz.

**Yeni testler (S1):** `SettlementTraceDecisionTests` — `Cap_AnyWait_PastTheThreshold_…` (5 bekleme türü, eşikte bekler, eşikten 1 sn sonra eskale), `Cap_NeverTouchesAStepThatDoesNotWait` (6 tür), `Cap_TheThresholdIsTheConfiguredOne`, `AlternatingAnomalyAndCleanReads_AreCappedAfter48Hours_NeverPaid`, `NormalPath_ProtectionEnds_TwoSightings_IsVerifiedBeforeTheCeiling` (r = 0 ve 24 sa). `SettlementOverdueCeilingTests` (gerçek iş + servis, SQL Server, 5 dk'lık tik): dönüşümlü dizi 48 sa sonraki ilk okumada tek eskalasyon, ödeme yok · eskalasyon tek seferlik (26 sa daha okunur, 1 olay) · eskalasyondan sonra iki temiz görüş yine doğrular · normal yol (r = 0 / 24 sa) eşiğe takılmaz.

**Bozma (her biri uygulandı, Transactions `~Settlement` 147 test koşuldu, geri alındı; zaman aşımı 0):**

| # | Bozma | Sonuç |
|---|---|---|
| P1 | Tavan kaldırılır (`CapOverdue` adımı aynen döndürür) | ✓ 12 kırık |
| P2 | `AnomalyUnconfirmed` bekleyen sayılmaz | ✓ 4 kırık |
| P3 | Eşik `<=` → `<` (tam eşikte eskale) | ✓ 11 kırık |
| P4 | Tavan `Verified`'e de uygulanır | ✓ 2 kırık |
| P5 | Eskalasyon tek seferlik değil (idempotency kaldırılır) | ✓ 7 kırık |
| P6 | Servis tavanı ham adıma uygular (`ConfirmAnomaly` atlanır) | ✓ 7 kırık |

Sonda `git diff a825f46a -- backend/src` yalnız amaçlanan değişiklikleri içeriyor; izlenen dosyalarda bozma kalmadı.

## Commit & PR

- Dal: `task/T172g-takas-korumasi-izi` (origin/main `9d078b74` üstüne)
- PR: #393 (https://github.com/turkerurganci/Skinora/pull/393)

## Known Limitations / Follow-up

- **(10)** kapandı: S18 Tec-9 bağlam 16 → 2 ölçümü 2026-12-12'de yapıldı; r (gün sınırı payı) 0, koruma takas + 7 gün + < 1 sa'te kalktı (`evidence/T172g_b32_s18_protection_end_2026-12-12.md`).
- Gerçek Steam'le doğrulanmamış biçimler (plan §10): geçersiz belirtecin partnerinventory cevabı (yalnız ölçülmüş metin `INVALID_LINK`, gerisi `UNREADABLE` — güvenli yön), gizli envanter cevabı, oturumsuz cevap biçimi, belirteç/çerez ömrü, geri alınan eşyanın satıcıdaki bağlamı ve assetid'i, sağlama formülü.
- Platform hesabının refresh token'ı yok: ilk giriş (`platformLogin`) sahibin elle adımı (DEPLOY_RUNBOOK §Q); yapılana dek uç 503 `PLATFORM_SESSION_NOT_CONFIGURED`, alıcı tarafı okunamaz → para park/admin.
- `WrongItemDisputeAutoChecker` hâlâ açık envanter sınıf tabanına bakıyor (plan §10 madde 12; bu görevde değişmedi).
- Hız bütçesi tek hesapla ~4–6 okuma/dk (tahmin) — ölçekte çok hesap gerekir.
- e2e'de 429 fırtınası ve oturum düşmesi senaryoları yok (sidecar ve backend birim testleri kapsıyor).

## Notlar

- Working tree: devralmada 38 değişmiş + 9 izlenmeyen dosya (önceki yapımcının commit edilmemiş işi) → incelendi, bu PR'a commit'lendi. Ana worktree'deki `sh.exe.stackdump` bu dalın dışında.
- Main CI startup: `48152285050` CI success (`9d078b74`), `48152284773` Docker Publish success (`9d078b74`), `47533206781` Docker Publish success (`4abf692b`).
- Dış varsayımlar: plan §10 (yukarıda); 2026-12-08 ölçümleri `delivery-verification-design/evidence/b32_*.md` — ilgisiz hesap okuması olumlu, Steam Guard'sız ücretsiz hesap yetti, hız 20/dk temiz.
- Gerçek Steam'e istek atılmadı; sır dosyaları okunmadı; deneme yayınına ve başka yığınlara dokunulmadı.
