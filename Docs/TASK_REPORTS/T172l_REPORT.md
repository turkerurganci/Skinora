# T172l — Admin panelinde "mutabakatı satıcı lehine kapat" düğmesi (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı — (1)–(7) ✓; doğrulama tur 1 PASS (yalnız 7 S4, kapatıldı); deneme yayınına kuruldu, sahip S18'i düğmeyle kapattı, satıcı ödemesi zincirde | **Tarih:** 2026-12-13 (kapanış 2026-12-14)

## Sorun

AD32 `POST /admin/transactions/:id/clear-settlement` (T129) eskale mutabakatı satıcı lehine kapatan tek yol, ama ön yüzde çağrısı yoktu ve AD7 mutabakat kolonlarını taşımıyordu. Admin eskale işlemi yalnız SQL ile bulup (DEPLOY_RUNBOOK §I.3/§I.5) API ile kapatabiliyordu. Deneme yayınında S18 2026-12-05'ten beri `SETTLEMENT_AMBIGUOUS_DEPARTURE` ile eskale.

## Yapılan İşler

- **Kural tek yerde — `SettlementClearanceRule` (Transactions/Application/Admin):** `CanClear(tx)` AD32'nin ön koşullarının aynısı (ITEM_DELIVERED, bekletmede değil, açık dispute yok, doğrulanmamış, teslim geri alınmamış, eskale edilmiş). `AwaitsAdmin` (rozet ve filtre) bekletme ve dispute'tan bağımsız: "mutabakatı admin bekliyor" = ITEM_DELIVERED + eskale + doğrulanmamış + geri alınmamış. Liste filtresi için aynı kuralın SQL'e çevrilen ifadesi (`AwaitsAdminExpression`). Eşlik testi her görünürlük satırında `CanClear` ile gerçek `ClearSettlementAsync` sonucunu karşılaştırır.
- **AD7 (`GET /admin/transactions/:id`):**
  - Yeni `settlement` bölümü: `payoutEligibleAt`, `escalatedAt`, `escalationReason`, `escalationDetail`, `escalationDetailReason`, `verifiedAt`, `clearedByAdmin {id, displayName, steamId}`, `deliveryReversedAt`, `awaitingAdmin`. Hiçbir mutabakat alanı yoksa `null`.
  - `adminActions.canClearSettlement`.
  - Kayıtlı açıklama yalnız outbox'taki `SettlementReviewRequiredEvent` yükünde var (Transactions satırında yok). Okuma: aynı işleme ait son 10 olay, teslim aşaması uyarısı (`DELIVERY_BUYER_UNREADABLE`, mutabakat değil) atlanır, ilk dolu açıklama alınır. `escalationDetailReason` açıklamanın hangi kod için yazıldığını söyler: kod sonradan yükseltildiyse (yeni olay yayımlanmaz) ön yüz "bu açıklama önceki bulguya ait" notunu gösterir. Outbox 30 gün saklanır; sonra açıklama `null`, kod ve zamanlar kalır (ön yüz bunu yazar).
- **AD6 (`GET /admin/transactions`):** `statusGroup=SETTLEMENT_REVIEW` filtresi ve satırda `settlementAwaitingAdmin` rozeti (ikisi aynı kural; test rozet kümesi = filtre kümesi).
- **Ön yüz:**
  - `SettlementPanel` (detayın sağ sütunu, işlemler kartının üstünde): durum rozeti, gerekçe kodu (Türkçe etiket + kısa açıklama), kayıtlı açıklama, zamanlar, kapatan admin; düğme yoksa nedeni (bekletme, dispute, yetki).
  - "Satıcı lehine kapat" düğmesi yalnız `canClearSettlement` doğru ve kullanıcıda `MANAGE_DISPUTES` (super_admin her zaman) varsa görünür.
  - Onay penceresi: "Ne olur?" listesi (süpürme, sonra ödeme kuyruğa girer, işlem ödeme gönderilene kadar "Teslim edildi"; para ancak giden ödeme onayıyla çıkar — Cüzdanlar → Onay bekleyen ödemeler; alıcı lehine karar dispute yoludur; geri alan düğme yok); gerekçe zorunlu, ≥ 10 karakter (kırpılmış), gönderilen metin kırpılmış.
  - Hata eşlemesi: 404 → bulunamadı; 422 `SETTLEMENT_NOT_ESCALATED` / `SETTLEMENT_ALREADY_RESOLVED` ayrı metin; 409 → durum değişti; 400 → gerekçe; 403 → yetki; diğer → genel. Hata pencerede gösterilir, detay yeniden çekilir. Başarıda bildirim + detay ve liste sorguları yenilenir.
  - Liste: durum hücresinde "Karar bekliyor" rozeti; filtre seçeneği "Mutabakat kararı bekleyen".
  - Metinler tr, en, es, zh (`adminTransactions.settlement.*`, `statusGroup.SETTLEMENT_REVIEW`); i18n eşliği 2056 anahtar, yeni uyarı yok.
- **Belgeler:** 04 §8.4–§8.5 (v4.22), 07 §9.6, §9.7, §9.22b (v4.34), DEPLOY_RUNBOOK §I.3–§I.6 (SQL/API yerine ekran ve düğme; SQL yedek yol olarak kaldı), DOC_CHANGELOG, plan `11_F9.md` v1.41.

## Kabul Kriterleri Kontrolü

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| 1 | AD7 mutabakat durumu (eskale zamanı, gerekçe kodu Türkçe etiket + kayıtlı açıklama, ödeme uygun zamanı, doğrulanma, kapatan admin); 07 §9.7 | ✓ | `AdminTransactionSettlementTests` (9 test); 07 §9.7; görüntü 02, 06, 08 |
| 2 | Düğme yalnız AD32'nin kabul edeceği durumda ve `MANAGE_DISPUTES` ile; pencere; 404/422/409 Türkçe; başarıdan sonra yenileme | ✓ | Sunucu: `CanClear` = AD32 eşlik tablosu (9 satır). Ön yüz: `SettlementClearance.test.tsx` görünürlük/engel/pencere/hata tabloları. Yerelde: düğme var/yok, 200 sonrası düğme kayboldu, ikinci sekmede 422 metni (görüntü 07) |
| 3 | Listede mutabakatı admin bekleyenler bulunabilir | ✓ | `SETTLEMENT_REVIEW` filtresi + rozet; test filtre kümesi = rozet kümesi; görüntü 01 |
| 4 | Dört dil; T172i admin diliyle aynı; açık/koyu; her yeni hâlin görüntüsü | ✓ | i18n eşliği; görüntüler aşağıda |
| 5 | Testler + bozma tablosu + yerel uçtan uca deneme | ✓ | Aşağıda |
| 6 | Belgeler; T129 backlog önerisi bu görevle kapanır notu | ✓ | Aşağıda "Notlar" |
| 7 | Deneme yayınına kurulum (yönetici, sahip onayıyla); S18 sahip düğmeyle kapatır | ✓ | `9bc92454` 2026-12-14 15:14Z'de deneme yayınına kuruldu. Sahip S18'i (`56340d46-9ac9-437d-8c9a-8cdde4fef7e1`) admin panelinde "Satıcı lehine kapat" düğmesiyle kapattı, satıcı ödemesini Cüzdanlar → Onay bekleyen ödemeler'den onayladı. Zincir (TRON Nile, TronGrid salt okur): süpürme `1d17c9be…` 19:06:21Z, depozit `TKqTu5…RYKd` → sıcak cüzdan `TNNudX…JhS`, 51,77 USDT; satıcı ödemesi `3d7e6e41…` 19:15:15Z, sıcak cüzdan → satıcı B ödeme adresi `TKMDz7…yvzH`, 50,00 USDT (ilan fiyatı 50,00), receipt SUCCESS, blok 73575488. İşlem durumu sunucu DB'sinden okunmadı (sahip VPS bağlantısını yasakladı); kanıt zincirdir |

## Yerel uçtan uca deneme (kriter 5)

`docker-compose.e2e.yml` yığını (sahte sidecar; gerçek ağ ve Steam yok), bu dalın imajları; Playwright betiği yalnız yerel, commit edilmedi (kopyası görüntü klasöründe `zz-t172l-local.spec.ts`). Yol: `settlement-trace` senaryo 3 ile aynı — teslim, koruma sırasında satıcı geri alır, eskale.

**Koşu 4 (geçerli, 2026-12-13 20:33–20:45Z, işlem `ad498bcb…`, `1 passed`).** `seedHappyPath` e2e'de giden ödeme kapısını açar (süitler onay adımını ölçmez); bu koşuda kapı tohumdan sonra elle kapatıldı (`outbound.auto_send_enabled=false`, okunarak doğrulandı) — üretimdeki gibi.

| Adım | Gözlem |
|---|---|
| Eskale | 20:40:08Z `SETTLEMENT_AMBIGUOUS_DEPARTURE`; `Status=ITEM_DELIVERED`, doğrulanmamış |
| Liste | `?statusGroup=SETTLEMENT_REVIEW` işlemi gösteriyor, durum hücresinde "Karar bekliyor" rozeti (01) |
| Detay (super_admin) | Mutabakat paneli: ödeme uygun zamanı, eskale zamanı, gerekçe etiketi + açıklama, kontrolün kaydı (outbox'tan), "Henüz doğrulanmadı"; "Satıcı lehine kapat" düğmesi (02) |
| Pencere | "Ne olur?" listesi; 4 karakterlik gerekçede onay düğmesi kapalı, "en az 10 karakter" (03) |
| Yetkisiz admin (`VIEW_TRANSACTIONS` izni, `MANAGE_DISPUTES` yok) | Düğme yok, panelde "MANAGE_DISPUTES yetkisi gerekir" (04); aynı token'la doğrudan POST → **403** |
| Kapatma (sekme A) | POST → **200** `settlementVerifiedAt` dolu; düğme kayboldu, panelde doğrulanma zamanı ve "Kapatan: E2E Admin", başarı metni (05, 06, 08) |
| İkinci deneme (sekme B, eski sayfa) | POST → **422** `SETTLEMENT_ALREADY_RESOLVED`; pencerede "Mutabakat zaten sonuçlanmış. Detay yenilendi.", arkadaki detay yenilenmiş (düğme yok) (07) |
| DB (kapatmadan hemen sonra) | `SettlementVerifiedAt` dolu, `SettlementClearedByAdminId` = admin, audit `SETTLEMENT_CLEARED_ADMIN` |
| Para yolu (20:45Z) | `SWEEP` CONFIRMED 104,9; **`SELLER_PAYOUT` PENDING 98,2, `ApprovedAt` null, `TxHash` null**; 2 dk sonra hâlâ gönderilmemiş, işlem `ITEM_DELIVERED`. Cüzdanlar ekranında "Onay bekleyen ödemeler" satırı (09). **Onaylanmadı.** |

Tarayıcı konsolunda hata yok (sekme B'de yalnız beklenen 422 kaynak satırı).

**Önceki koşular (dürüstlük için):** koşu 1 tarayıcı sürümü yok (kurulu headless kabuk kullanıldı); koşu 2 yetkisiz admini veritabanı rolüyle denedi — izinler JWT'den okunduğu için sayfa açılmadı, betik düzeltildi; koşu 3 (işlem `de42250a…`) bütün ekran adımlarını geçti ama kapı `seedHappyPath`'in açtığı hâlde kaldığı için satıcı ödemesi sahte zincirde onaysız gönderildi (`SELLER_PAYOUT` CONFIRMED, sahte hash) — bu, e2e tohumunun ayarı, düğmenin davranışı değil; gerçek para yok. Koşu 4 kapı kapalıyla temiz yığında tekrarlandı. Koşu 3 görüntüleri `run-gate-open/` altında.

Yığın sonunda `docker compose -f docker-compose.e2e.yml down -v` ile kapatıldı (Shopfolio konteynerlerine dokunulmadı).

**Görüntüler:** `C:\Users\teknodeveloper\.claude\projects\c--projects-Escrow\f9-handoff\T172l_shots\` (repo dışında): 01 liste filtre+rozet (açık/koyu), 02 detay düğme var (açık/koyu), 03 pencere kısa gerekçe (açık/koyu), 04 detay düğme yok — yetki (açık/koyu), 05 pencere dolu (açık), 06/08 kapatıldıktan sonra (açık/koyu), 07 hata 422 (koyu), 09 onay bekleyen ödeme (açık); `run4.log` ve `observations.log` gözlemler.

## Test Sonuçları

- Backend (bir kez `dotnet build --no-incremental`; `INTEGRATION_TEST_SQL_SERVER` LocalDB ile aynı komutta, `--no-build`):
  - `Skinora.API.Tests` filtre `AdminTransactionSettlementTests|AdminTransaction|Network` → **282/282** ✓ (yeni `AdminTransactionSettlementTests` 9).
  - `Skinora.Transactions.Tests` filtre `AdminTransaction|ClearSettlement|Settlement` → **180/180** ✓ (yeni eşlik tablosu 9 satır).
- `dotnet format Skinora.sln --verify-no-changes` (`backend/`) → hata yok.
- Ön yüz: `npx vitest run` → **62 dosya, 619/619** ✓ (yeni `SettlementClearance.test.tsx` 44); `npm run lint` 0; `tsc --noEmit` 0; `prettier --check --end-of-line auto` temiz; `npm run i18n:check` eşlik tamam.
- `node --test "scripts/**/*.test.mjs"` → **303/303** ✓.
- **Tur 1 kapanışı (2026-12-14):** `Skinora.Transactions.Tests` filtre `AdminTransactionServiceTests|Settlement` → **181/181** ✓ (+1 eşzamanlılık testi); `Skinora.API.Tests` filtre `AdminTransaction|Settlement` → **22/22** ✓; `npx vitest run` → **62 dosya, 632/632** ✓ (`SettlementClearance.test.tsx` 57); lint 0, `tsc` 0, prettier (değişen dosyalar) temiz, `i18n:check` 2059 anahtar × 4 eşlik tamam; `dotnet format --verify-no-changes` değişen dosyalarda temiz (yalnız dokunulmamış `AdminTransactionSettlementTests.cs` yerel LF/CRLF uyarısı); `node --test` **303/303** ✓.

### Bozma — backend (satırı boz → derle → ilgili testler → geri yaz)

| # | Bozma | Sonuç |
|---|---|---|
| B1 | `CanClear`'dan `!IsOnHold` çıkar | yakalandı (1) |
| B2 | `AwaitsAdminExpression`'dan durum şartı çıkar | yakalandı (1) |
| B3 | Teslim aşaması uyarısı (`DELIVERY_BUYER_UNREADABLE`) atlanmaz | yakalandı (2) |
| B4 | `AwaitsAdmin`'den `verifiedAt is null` çıkar | yakalandı (4) |
| B5 | `CanClear`'dan eskale şartı çıkar | yakalandı (2) |
| B6 | `CanClear`'dan `!HasActiveDispute` çıkar (eşlik tablosu) | yakalandı ("dispute" satırı) |

### Bozma — ön yüz

| # | Bozma | Sonuç |
|---|---|---|
| F1 | Yetki kontrolü kalkar | yakalandı (5) |
| F2 | 409 → genel metin | yakalandı (2) |
| F3 | Gerekçe alt sınırı 1 | yakalandı (1) |
| F4 | Hatada detay yenilenmez | yakalandı (4) |
| F5 | Rozet her satırda | yakalandı (1) |
| F6 | "Önceki bulguya ait" notu kapanır | yakalandı (1) |
| F7 | Sunucu kuralı (`canClearSettlement`) yok sayılır | yakalandı (5) |

Bozmalardan sonra kaynaklar geri yazıldı; son test koşuları temiz yeniden derlemeden sonra yapıldı.

## Gerçek Uç

Yok. Dış uca istek atan kod değişmedi; yeni çağrı yalnız kendi backend'imizin AD32 ucu.

## Altyapı Değişiklikleri

Yok (paket, compose, secret, migration, alarm kuralı yok). Liste filtresi mevcut kolonlarla çalışır; outbox okuması `EventType` eşitliği + yükte işlem kimliği `LIKE` ile, en çok 10 satır, yalnız detay açılışında.

## Mini güvenlik kontrolü

- Yetki: düğme ön yüzde gizlense de karar sunucuda (`Permission:MANAGE_DISPUTES` politikası değişmedi); yerelde `MANAGE_DISPUTES`'suz admin doğrudan POST → 403.
- Para yolu değişmedi: AD32, süpürme, `SellerPayoutQueueJob` ve giden ödeme onay kapısı (`OutboundApprovalGate`, tohum `false`) dokunulmadı. Düğme yalnız var olan ucu çağırır.
- Girdi: gerekçe kırpılıp gönderilir; sunucu ≥ 10 kuralı değişmedi. Outbox yükü yalnız JSON olarak çözülür, ham gösterilmez (React metin olarak basar).
- Sır: yok. Deneme yayınına bağlanılmadı; `secrets/**`, `.env*` okunmadı; gerçek ağa ve Steam'e istek yok.

## Doğrulama turları

### Tur 1 — ✓ PASS (`d0dbca06`, yalnız 7 S4) → kapanış: bu turun tek kapanış commit'i ("T172l: doğrulama tur 1 S4 kapanışı")

Düğmenin görünürlük kuralı (`SettlementClearanceRule.CanClear`), AD32'nin kabul kuralları ve giden ödeme onay kapısı değişmedi.

| # | Seviye | Bulgu | Kapanış |
|---|---|---|---|
| S4-1 | S4 | Eşzamanlı iki AD32 ya da AD32 ile aynı anda açılan dispute → `DbUpdateConcurrencyException` → 500, ekranda yanıltıcı genel mesaj | AD32 commit'i `DbUpdateConcurrencyException`'ı yakalar: `ChangeTracker.Clear()` + 409 `TRANSACTION_CHANGED_CONCURRENTLY` (yeni `ClearSettlementStatus.ConcurrentModification`). Tek `SaveChanges` ve `RowVersion` aynı; damga, history, audit yazılmaz. Ön yüz kodu ayrı anahtara eşler (`CHANGED_MEANWHILE`, 4 dil: "işlem bu arada değişti, hiçbir şey kaydedilmedi; detay yenilendi"), detay yenilenir. Test: `ClearSettlementAsync_When_The_Row_Changes_Before_Commit_Returns_ConcurrentModification` (izlenen varlık eski, satır `ExecuteUpdate` ile dispute'lu → istisna; sonuç 409 kodu, hiçbir şey yazılmamış); ön yüz eşleme tablosu + pencere mesajı. Bozma: `catch` → `throw;` → test kırmızı (`DbUpdateConcurrencyException`), geri alındı; eşleme satırı silinince 2 ön yüz testi kırmızı. 07 §9.22b "Hatalar" |
| S4-2 | S4 | "Para ancak onayla çıkar" cümlesi koşulsuz; T175'te kapı açılınca yanlış olur | `plan/11_F9.md` T175 kabul kriterlerine "kapı açılırken `effectApproval` metni (4 dil, 04 §8.5) kapının durumuna göre güncellenir" maddesi; dosya CRLF kaldı (`git diff --stat` 6 ekleme, 1 silme). 04 §8.5'e aynı not |
| S4-3 | S4 | İşlemin tarafı olan admin kendi mutabakatını tek tıkla kapatabiliyor | Ara önlem: oturumdaki adminin Steam ID'si işlemin satıcısı ya da alıcısıyla aynıysa pencerenin başında kırmızı uyarı (`isOwnTransaction`, 4 dil); düğme yine çalışır. Backlog `AdminCanClearOwnSettlement` satırına ara önlem ve "görevler ayrılığı kararı T173'ten önce sahibe" notu. Test: satıcı/alıcı/ilgisiz/`me` yüklenmemiş tablosu + pencerede uyarı var (satıcı, alıcı; düğme çalışır) / yok. Bozma: uyarı hiç çizilmez → 2 kırmızı; alıcı karşılaştırması silinir → 2 kırmızı |
| S4-4 | S4 | Detayın outbox okumasında `EventType` indeksi yok | Kod değişmedi; backlog §13'e ⚪ `SettlementOutboxEventTypeUnindexed` (hacim izlenir, gerekirse `(EventType, CreatedAt)` indeksi) |
| S4-5 | S4 | 422/409 sonrası pencere açık, onay düğmesi etkin | `FlagActionModal`'a `confirmDisabled`; yenilenen detayda düğme artık gösterilemiyorsa (`canShowClearSettlement` yanlış) onay düğmesi kapanır, gönderim engellenir ve "artık bu düğmeyle kapatılamaz" yazılır. Test (yenilemeyi taklit eden düzenek): 422 `ALREADY_RESOLVED` ve 409 `TRANSACTION_CHANGED_CONCURRENTLY` sonrası uygun değil → kapalı, ikinci istek yok; hâlâ uygun → açık. Bozma: prop geçilmez → 2 kırmızı; modal prop'u yok sayar → 2 kırmızı |
| S4-6 | S4 | (a) rapordaki rozet adı ekrandakinden farklı; (b) 04 §8.4 ile RUNBOOK §I.3 SQL ifadesi uyumsuz; (c) `SETTLEMENT_PROTECTION_OVERDUE` açıklamasında sabit "48 saat"; (d) liste süzgecinde uzun seçenek kesiliyor | (a) rapor "Karar bekliyor"; (b) 04 §8.4: SQL açık vakalar için yerini bırakır, kapanmış vakaların sayımı için kalır (RUNBOOK §I.3 ile aynı); (c) açıklama ayara atıf yapar (`settlement.protection_overdue_hours`, varsayılan 48 saat; 4 dil); (d) `FilterField.wide` → Durum süzgeci en az 17rem. Görüntü `f9-handoff\T172l_shots\10-list-filter-wide-{tr,es}-{light,dark}.png` (yalnız `next dev` + sahte API cevapları; ölçüm: kutu 270 px, en uzun metin es 227 px + 16 px iç boşluk, kesilme yok — `10-list-filter-wide.log`) |
| S4-7 | S4 | main'in son 3 koşusundan biri iptal edilmiş E2E; validate.md harfiyen "dur" diyor | Yönetici kararı: kabul — iptal olan koşu elle başlatılmış isteğe bağlı E2E, push koşuları yeşil |

## Commit & PR

- Dal: `task/T172l-mutabakat-dugme` (origin/main `33b91f50` üzerinden)
- Commit'ler: `dcc66a46` (görev tanımı), `add4b629` (kod + testler + belgeler), rapor/status commit'i (son hash PR'da)
- PR: [#407](https://github.com/turkerurganci/Skinora/pull/407)

## Known Limitations / Follow-up

- ⚪ `AdminCanClearOwnSettlement` (backlog) bu görevle çözülmedi: işlemin tarafı olan admin kendi mutabakatını düğmeyle de kapatabilir (kural AD32'de; görev kapsamı dışında). Tur 1 S4-3 ara önlemi: onay penceresinde "kendi işleminiz" uyarısı. Görevler ayrılığı kararı T173'ten önce sahibe sorulacak; S18 sahibin kendi işlemiyse bu bilinçli yapılmalı.
- Outbox 30 gün saklanır; daha eski eskalasyonda kayıtlı açıklama görünmez (ekran bunu yazar, kod ve zamanlar kalır).
- (7) kapandı: kurulum 2026-12-14 15:14Z, S18 düğmeyle kapatıldı, satıcı ödemesi 19:15:15Z zincirde. ⚪ `AdminCanClearOwnSettlement` açık kalır (görevler ayrılığı kararı T173'ten önce sahibe sorulacak).

## Notlar

- **T129 backlog önerisi:** T129 raporu "ayrı ekran yok; AD7 settlement kolonlarını taşımıyor, backlog'a önerilir" diyordu; satır backlog'a hiç yazılmamıştı. Bu görevle karşılandı — ayrı backlog satırı açılmadı.
- **Working tree:** worktree `C:\projects\Escrow-T172l` origin/main `33b91f50`'den temiz açıldı. Ana checkout'ta önceden kalan izlenmeyen `sh.exe.stackdump` (dokunulmadı).
- **Main CI startup:** `49146679733` CI success, `49132736312` CI success. E2E `49143738143` iptal (istek üzerine elle tetiklenen koşu; E2E artık yalnız istek üzerine).
- **Dış varsayımlar:** yok.
- **Pre-commit sır tarayıcısı:** iki İngilizce yorum satırı 12 küçük harfli kelime dizisi olarak BIP-39 kalıbına takıldı; yorumlar kısaltıldı (bypass kullanılmadı).
