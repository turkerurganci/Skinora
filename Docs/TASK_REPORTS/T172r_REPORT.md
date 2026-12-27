# T172r — Sık mutabakat okuması: takas koruması biterken 20 sn'de bir okuma, ikinci görüş 60 → 10 dk (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı (bağımsız doğrulama tur 1 PASS) | **Tarih:** 2026-12-27

---

## Sorun

Takas koruması bitince alıcı eşyayı başka hesaba gönderebilir. Platform eşyayı korumasız bağlamda iki kez görmeden bu olursa ayrılma geri almadan ayırt edilemez: işlem `SETTLEMENT_AMBIGUOUS_DEPARTURE` ile admin'e düşer, dürüst satıcının parası bekler. S19 ölçümünde ilk görüş 19:05:10Z'de, ikincisi 75 dk sonra geldi (iş 5 dk'da bir koştuğu için 15 dk'lık aralık fiilen ~20 dk oldu, üstüne 60 dk'lık ikinci görüş süresi).

## Yapılan İşler

- **Okuma zamanlaması** `SettlementReadSchedule` (saf aritmetik) + `SettlementVerificationJob`:
  - Sık okuma penceresi `[PayoutEligibleAt − 10 dk, + 2 sa)`; ilk bağlam-2 görüşü kaydedildiyse son, ikinci görüş süresi kadar uzar (sabit son).
  - Bütün işlemler için birlikte 20 sn'de **bir** sık okuma, en uzun bekleyen önce → 1/2/3 işlem 20/40/60 sn. Hız, veritabanındaki son `SettlementCheckedAt`'ten ölçülür (süreç belleğinden değil).
  - Olağan okumalar ayrı sırada: 30 sn'de bir, sık okuma sürerken 60 sn'de bir; satır başına 15 dk, eskale edilmişte 1 saat.
  - Okuma istemeyen satırlar (izsiz, tabansız, erken tamamlanmış çift) sıra beklemez, tur başına ≤ 10.
- **İş 10 sn'de bir** (`*/10 * * * * *`); Hangfire `SchedulePollingIntervalSeconds` = 5 (yeni ayar; kütüphane varsayılanı 15).
- **Tur çakışması:** `[SkipWhenRunning]` (yeni filtre) `[DisableConcurrentExecution(280)]`'in yerini aldı; yeniden deneme yok (sonraki tur 10 sn sonra).
- **Erken karar yok:** `SettlementTraceDecision.HoldUntilEligible` + aynı kuralın paranın hareket ettiği yerde (iş) ikinci denetimi. Erken tamamlanan çift yeni kolonda (`Transaction.SettlementSightingsCompletedAt`) saklanır, `PayoutEligibleAt` gelince yeniden okumadan ödeme açılır.
- **Anomali teyidi süreye bağlı:** ilk görülüşten ≥ ikinci görüş süresi (10 dk) sonra, arada temiz okuma olmadan.
- **İkinci görüş 60 → 10 dk:** kod varsayılanı, seed 84, migration (yalnız hâlâ 60 olan ve yapılandırılmış satır), 02 §4.5.1, Kullanıcı Sözleşmesi + SSS + satıcının bekleme metni (4 dil).
- **Eşzamanlı yazma** (`DbUpdateConcurrencyException`: okuma sürerken askı/itiraz/admin kararı yazılmışsa) o satırın turunu bırakır, öteki satırları düşürmez.
- **Log hacmi:** bekleyen turun satırı yalnız damga değişince `Information`, tekrarı `Debug`; anomali uyarısı dizi başına bir kez. Gözlem satırları (kanıt) her okumada yazılmaya devam eder.
- **Kapatma anahtarı:** `SettlementFastPoll:Enabled` (`.env` `SETTLEMENT_FAST_POLL_ENABLED`, varsayılan açık).

## Etkilenen Modüller / Dosyalar

- `backend/src/Modules/Skinora.Transactions/Application/Settlement/` — `SettlementReadSchedule.cs` (yeni), `SkipWhenRunningAttribute.cs` (yeni), `SettlementVerificationJob.cs`, `SettlementVerificationService.cs`, `SettlementTraceDecision.cs`, `SettlementSettingsProvider.cs`, `ISettlementSettingsProvider.cs`, `SettlementVerificationResult.cs`
- `backend/src/Modules/Skinora.Transactions/Domain/Entities/Transaction.cs`; `backend/src/Modules/Skinora.Platform/.../SystemSettingSeed.cs`
- `backend/src/Skinora.Shared/Persistence/Migrations/20261227075907_T172r_SettlementFastPoll.cs` (T172s'in `20261227002838_T172s_AdminMonitoring`'inin üstünde; repodaki 70. migration)
- `backend/src/Skinora.API/` — `BackgroundJobs/HangfireModule.cs`, `HangfireOptions.cs`, `Configuration/TransactionsModule.cs`, `appsettings.json`
- `docker-compose.yml`, `.env.example`
- `frontend/src/i18n/messages/{tr,en,es,zh}.json`, `legal.test.tsx` (`lib/legal/operator.ts` main birleştirmesinden sonra diff'te değil: tarih main'de zaten 2026-12-27), `SettlementNotice.tsx` (yorum)
- `e2e/` — yalnız yorumlar (davranış uyumlu; süre tavanları bırakıldı)
- Belgeler: 02 v4.25, 03 v3.17, 05 v3.53, 06 v6.48, 08 v3.59, 09 v1.8, 10 v2.3, `plan/11_F9.md` v1.47, DEPLOY_RUNBOOK, DEFERRED_BACKLOG, DOC_CHANGELOG, tracker

## Kabul Kriterleri Kontrolü

Sonuç sütunu bağımsız doğrulamanındır (tur 1, HEAD `890b9c83`).

| # | Kriter | Sonuç | Kanıt (yapım) | Kanıt (doğrulama) |
|---|---|---|---|---|
| 1 | Pencere −10 dk, 20 sn, iş 10 sn, Hangfire yoklaması uygun | ✓ | `SettlementVerificationJobTests.FastWindow_Edges` (−601 sn okunmaz, −600 okunur; sorgu ile `IsInFastWindow` her sınırda aynı); `ShortPeriodJobTests` (yoklama 5 sn, cron kabul edilir); LocalDB ölçümü aşağıda | Kendi ölçümü (gerçek SQL deposu, aynı Hangfire seçenekleri): 120 sn'de 12 tur, 10 sn aralıkla |
| 2 | İkinci görüş 60 → 10 (kod, seed, migration, 02, metinler) | ✓ | `SettlementSettingsProviderTests`, `SeedDataTests`, `SettlementFastPollMigrationRehearsalTests` (60 → 10; 1/30/120 ve yapılandırılmamış 60 korunur; Down 10 → 60), `legal.test.tsx` | Migration provası LocalDB'de yeşil; mesaj dosyalarında 60 dk kalmadı |
| 3 | Kuyruğun en çok yarısı; 20/40/60 sn | ~ (kabul edilebilir) | `FastLane_SharesHalfOfThePlatformQueue` (1/2/3/6 işlem → 20/40/60/120 sn, 10 dk'da 30 okuma, 6 ardışık turda ≤ 3); `BothLanesFull_StayWithinEightRequestsAMinute…` | Okuma = 2 istek varsayımıyla tam; çok sayfalı envanterde aşılır (S4-1) |
| 4 | +2 sa'te 15 dk'ya dönüş | ✓ | `StillProtected_TwoHoursAfterEligible_FallsBackToTheOrdinaryInterval` (390 sık okuma, sonra 15 dk'da bir) | İlk korumasız görüş kaydedildiyse son 10 dk uzar; kriterle uyumlu, belgeli |
| 5 | Erken ödeme / iade / eskalasyon yok; tamamlanan çift kaybolmaz | ✓ | `AVerdictBeforeEligible_IsNotActedOn` (6 hüküm, iade kapısı açık), `Hold_*`, `Exhaustive_*` (−75 dk'dan başlayan 78.125 dizi), `ThePairCompletedEarly_SurvivesTheBuyerMovingTheItem_PaidAtEligible`, `AnItemGoneBeforeEligible_ReachesTheAdmin_OnlyAtEligible` (gerçek iş + servis, SQL Server) | İki bağımsız katman (`HoldUntilEligible` + `DecideAsync` reddi); `SellerPayoutQueueJob` da ayrıca denetliyor |
| 6 | Anomali ≥ 10 dk sürmeli | ✓ | `AnomalyReadEvery20Seconds_IsConfirmedAtTenMinutes_NotAtTheSecondRead`, `FirstAnomalousRead_…StillThereTenMinutesLater_IsTheVerdict` | Temiz okuma damgayı siliyor, okunamayan tur dokunmuyor |
| 7 | Çakışan tur worker tutmaz; 429 davranışı ve istek biçimi değişmez | ✓ | `ShortPeriodJobTests.ATickThatFindsARunInProgress_EndsAtOnce…` (gerçek Hangfire sunucusu); `sidecar-steam/` ve istek atan C# istemcisi diff'te yok | Kendi ölçümü (gerçek SQL deposu): iş sürerken gelen 2 tur `Deleted`, kilit sonra bırakıldı, başarısız 0 (kalıcı testi yok, S4-4) |
| 8 | Testler + bozma tablosu | ✓ | Aşağıda | Koşulan testler aşağıda; bozma tablosu yeniden koşulmadı |
| 9 | Belgeler | ✓ | Yukarıdaki liste | Belgeler kodla karşılaştırıldı |

## Test Sonuçları

**İlk yapımda (T172s'ten önce) tek seferde tamamen yeşil bir yerel tam koşu yoktu.** LocalDB yük altında `SqlClient` zaman aşımı veriyor; düşen testler her koşuda farklı ve tek başına geçiyor. Kesin sonucu CI verir.

| Tür | Sonuç | Detay |
|---|---|---|
| Backend, ilk tam koşu | 17 test düştü | 15'i LocalDB bağlantı/komut zaman aşımı (Transactions 11, Notifications 4), 2'si yeni `ShortPeriodJobTests` (testin kendi hatası: süreç geneli `JobActivator`; düzeltildi) |
| Öteki modüller (aynı koşu) | ✓ | Payments 6, Steam 104, Users 61, Auth 137, Admin 22, Disputes 83, Fraud 101, Shared 735, Platform 239, Realtime 44 |
| API, yeniden | ✓ 1544/1544 | Sonradan eklenen kilit testi ayrıca: `ShortPeriodJobTests` 5/5 |
| Notifications, yeniden | ✓ 368/368 | |
| Transactions, yeniden | 2222/2230 | Düşen 8'in hepsi zaman aşımı, ilk koşudakilerden farklı; aynı 8 metot tek başına 20/20 |
| Mutabakat birim testleri | ✓ 135/135 | |
| Frontend | ✓ 253/253 | Yalnız ilgili dosyalar (legal, transactions, i18n); tsc, eslint, prettier, `i18n:check` temiz. Tam vitest koşulmadı |
| Betik testleri (compose, e2e-due) | ✓ 79/79 | |
| Derleme / biçim | ✓ | Release 0 hata; `dotnet format --severity error` temiz |
| E2E | Koşulmadı | `e2e/` değişikliği yalnız yorum; e2e lint/tsc de yerelde koşulmadı |

### T172s dala alındıktan sonra (main `8361b6bf`, 2026-12-27)

- Çakışma yalnız belgelerdeydi (8 dosya); iki tarafın kayıtları korundu. 05, 06 ve 09'da iki görev aynı sürüm numarasını almıştı; T172r'ninkiler bir artırıldı (v3.53, v6.48, v1.8).
- Eski `20261226224245` migration'ı kaldırıldı, main'in snapshot'ından `dotnet ef` ile yeniden üretildi. Üretilen işlemler eskisiyle aynı; koşullu ayar adımı (yalnız hâlâ 60 olan ve yapılandırılmış satır) aynen taşındı. `has-pending-model-changes`: değişiklik yok.
- T172s ile etkileşim: ayar satırları çakışmıyor (T172r 84–85'i günceller, T172s 87–88'i ekler; toplam 85). İzleme uçları mutabakatın sık yazılan damgalarını okumaz; "mutabakat kararı bekleyen" uyarısı yalnız `SettlementEscalatedAt`'e bakar. T172s'in yeni gece işi günde bir koşar; `SkipWhenRunning` yalnız mutabakat işindedir.

| Tür | Sonuç |
|---|---|
| Backend (Release, LocalDB) | ✓ API 1705/1705 · Transactions 2230/2230 · Platform 255/255 · Shared 736/736 · Auth 148/148 · Users 62/62 — hepsi ilk koşuda; öteki modüller yeniden koşulmadı |
| Frontend | ✓ 893/893 (tam vitest); tsc, prettier, `i18n:check` temiz |
| Betik testleri (compose, e2e-due, Grafana) | ✓ 97/97 |
| `dotnet format --severity error` | ✓ |

Bozma tablosu birleştirmeden sonra yeniden koşulmadı (mutabakat kodu değişmedi).

## Bozma tablosu

Her bozma tek dosyada yapıldı, ilgili testler koşuldu, dosya geri alındı.

M1–M15: mutabakat birim testleri (135). M16–M17: `SettlementVerificationServiceTests` (32, SQL Server). M18–M20: `ShortPeriodJobTests`.

| # | Bozma | Sonuç |
|---|---|---|
| M1 | Pencere 10 yerine 5 dk önce açılır | RED (3) |
| M2 | Pencere +3 sa'te kapanır | RED (3) |
| M3 | İlk görüşten sonra uzama yok | RED (2) |
| M4 | Sık okuma 10 sn'de bir | RED (7) |
| M5 | Hız 10 sn'lik ızgarasız karşılaştırılır | RED (7) |
| M6 | Olağan sıra sık okumanın yanında 30 sn'de kalır | RED (1) |
| M7 | Sık sıra hız sınırına bakmaz | RED (7) |
| M8 | Pencere sorgusunun sınırı `<=` yerine `<` | RED (2) |
| M9 | Satırlar sırayla okunmaz | RED (4) |
| M10 | İş erken hükmü uygular | RED (6) |
| M11 | Kural erken hükmü tutmaz | RED (5) |
| M12 | Anomali bir sonraki okumada teyit olur | RED (8) |
| M13 | Eşzamanlı yazma sonrası bayat damgalar kalır | RED (1) |
| M14 | İş yeniden kilitte bekler (`DisableConcurrentExecution(280)`) | RED (1) |
| M15 | Varsayılan ikinci görüş 60 dk | RED (1) |
| M16 | Erken tamamlanan çift saklanmaz | RED (1) |
| M17 | Saklanan çift `PayoutEligibleAt`'ten önce öder | RED (1) |
| M18 | Atlanan tur gövdeyi yine koşar | RED (1) |
| M19 | Kilit bırakılmaz | İlk koşuda **GREEN** → test eklendi → RED (1) |
| M20 | Hangfire yoklama ayarı uygulanmaz | RED (1) |

M19: bellek içi Hangfire deposu bağlantı kapanınca kilidi kendisi düşürdüğü için sunucu testleri boşluğu göremiyordu. `TheFilterReleasesTheLockItself_WhileItsConnectionIsStillOpen` bağlantı açıkken kilidin bırakıldığını ölçer.

## Ölçümler

**Hangfire zamanlaması** (LocalDB, Hangfire 1.8.18, `*/10` cron, `QueuePollInterval` 15 sn, 5 worker; atılan ölçüm projesi, repoda yok):

| Ayar | Sonuç |
|---|---|
| Yoklama 15 sn (varsayılan), 180 sn | 12 tur, aralık 15 sn — turlar atlanır |
| Yoklama 10 sn, 180 sn | 17 tur, gecikme 6,3 sn'ye kadar kayar |
| **Yoklama 5 sn**, 180 sn | 18 tur, gecikme 1,2–5,8 sn → seçilen |
| `DisableConcurrentExecution(280)`, 25 sn süren iş | 5 worker'ın 5'i dolu |
| `SkipWhenRunning`, 25 sn süren iş | en çok 2 worker (biri atlanan turun anlık işi), başarısız 0, zamanlanmış yeniden deneme 0; atlanan tur `Deleted` |

**Satıcının beklemesi** (`TradeProtectionWaitTimeTests`, SQL Server, sahte saat, gerçek işler; gün sınırı payı 0 varsayımıyla): teslim taraması takası 9 dk 30 sn sonra buldu; koruma `PayoutEligibleAt`'ten 9 dk 30 sn önce bitti; ilk görüş 10 sn sonra, ikinci görüş ilkinden 10 dk sonra, `PayoutEligibleAt`'ten 40 sn sonra; takastan ödeme satırına **7 gün 10 dk 30 sn**. İşlem başına 33 okuma.

## Kararlar (öneriyle kaydedildi — yönetici/sahip görmeli)

1. **Pencerenin sonu ilk görüşle 10 dk uzar** (+2 sa 10 dk). İki kaynak kuralı birleştirir ("+2 sa'te dur", "ikinci görüşün süresi dolana kadar"); son sabittir.
2. **Olağan okumalar da sınırlandı** (30 sn'de bir; sık okuma sürerken 60 sn'de bir). Eski işin 5 dk'da 10 satırlık tavanıyla aynı; sık okuma sürerken mutabakatın toplamı en çok 8/12 istek/dk.
3. **Eskale edilmiş satır sık okunmaz**, saatte bir kalır.
4. **Erken eskalasyon da yok** (yalnız ödeme ve iade değil): `PayoutEligibleAt`'ten önce hiçbir hüküm uygulanmaz.
5. **Tek ayar:** anomali teyidi ikinci görüş ayarını kullanır; ayrı ayar açılmadı.
6. **Kapatma anahtarı** eklendi (yalnız açık/kapalı; pencere, hız ve pay koddadır).
7. **Hukuk metni** 60 → 10 dk güncellendi, sayfa tarihi 2026-12-27; ToS sürümü artırılmadı (T168/T169a emsali).

## Doğrulama
| Alan | Sonuç |
|---|---|
| Doğrulama durumu | ✓ PASS — bağımsız doğrulama tur 1 (2026-12-27 12:42–12:54 yerel), HEAD `890b9c83`, taban `origin/main` `8361b6bf` |
| Bulgu sayısı | S1: 0 · S2: 0 · S3: 0 · S4: 5 |
| Düzeltme gerekli mi | Hayır. Yanlış ya da erken ödeme/iade yolu bulunmadı; S4'ler `DEFERRED_BACKLOG` §13'te |

**Yöntem sapması:** doğrulayıcı yapım raporunu kod, test, belge ve ölçüm incelemesi bittikten sonra, ama verdict dosyasını yazmadan önce açtı; talimat verdict yazılmadan okunmamasını istiyordu. Hüküm ile S4-1 ve S4-2 raporu okumadan önce oluşmuştu; yine de sıra harfiyen tutulmadı.

**Doğrulamada koşulanlar:** Transactions `Category=Unit` 518/518 · Transactions Settlement + TradeProtection + TransactionReadiness (LocalDB) 258/258 · API ShortPeriodJob + migration provaları + Hangfire + Settlement (LocalDB) 77/77. Tam paket, frontend ve sidecar yerelde koşulmadı (dayanak: dal CI `52080202498`, HEAD `890b9c83`, CI Gate success); E2E koşulmadı. Gerçek uç kapısı uygulanmaz (istek biçimi değişmedi). Ön kapılar (çalışma ağacı, main CI son 3 koşu, repo hafızası) geçti; mini güvenlik kontrolü temiz.

**Bulgular (S4):**
- S4-1 — bütçe okuma sayısıyla tutuluyor; çok sayfalı envanterde sık okuma kuyruğun yarısını aşar (2 sayfa 9, 3 sayfa 12 istek/dk). Yapım raporunun sınırlılıklarında yoktu.
- S4-2 — kaydı `DbUpdateConcurrencyException` dışında bir hatayla sürekli düşen satır sık okuma sırasını tıkar (koddan okundu, üretilmedi; ödeme açılmaz). Yapım raporunun sınırlılıklarında yoktu.
- S4-3 — eşzamanlı yazma logu, çakışma `ApplyReversalAsync`'in ikinci kaydında olursa yanıltıcı.
- S4-4 — kilit filtresinin gerçek SQL deposunda kalıcı testi yok.
- S4-5 — `StateActionPanel.test.tsx:400` yorumunda eski 60 dk.

**Ölçülmeyen (sahip bilmeli):** sunucu IP'sinden sürekli 6–8 istek/dk gerçek Steam'e karşı ölçülmedi (429 sürerse `SETTLEMENT_FAST_POLL_ENABLED=false`); geri almanın listeye yansıma süresi ölçülmedi, 10 dk'lık ikinci görüş 60 dk'dan zayıf bir paydır (sahip kararı).

**Yapım raporuyla fark:** yalnız kriter 3 (yapım ✓, doğrulama ~) ve raporda olmayan S4-1, S4-2.

## Gerçek Uç
- Gerçek uç: yok — dış istek atan kod (istek biçimi) değişmedi; değişen yalnız okumanın sıklığı ve zamanı. 20 sn'lik hız gerçek Steam'e karşı bu görevde ölçülmedi: dayanak 08 §2.6'daki 2026-12-08 ölçümü (20 istek/dk temiz; ev IP'si, tek gün). Sunucu IP'sinde sürekli 6–8 istek/dk ölçülmedi.

## Altyapı Değişiklikleri
- Migration: Var — `20261227075907_T172r_SettlementFastPoll` (T172s'inkinden sonra; nullable kolon + koşullu ayar güncellemesi). Down kolonu düşürür.
- Config/env değişikliği: Var — `Hangfire:SchedulePollingIntervalSeconds` (5), `SettlementFastPoll:Enabled` (`SETTLEMENT_FAST_POLL_ENABLED`, boş = açık)
- Docker değişikliği: Var — `docker-compose.yml` backend ortamına bir satır
- Yeni dış bağımlılık: Yok

## Commit & PR
- Branch: `task/T172r-settlement-fast-poll`
- Commit: `6bced489` (görev tanımı) · `09e4ddf6` (kod + testler) · `05ffb5d3` (belgeler, rapor) · PR numarası commit'i · main birleştirmesi (T172s, migration yeniden üretildi)
- PR: #420
- CI: dal CI `52080202498` (HEAD `890b9c83`) success; kapanış commit'inin CI'ı ve merge yöneticide

## Known Limitations / Follow-up
- **Pencere daralır, kapanmaz.** Alıcı korumadan çıkan eşyayı iki görüş tamamlanmadan (10 dk + bir okuma) taşırsa işlem yine admin'e düşer.
- **`SettlementSightingsCompletedAt` varsayılan ayarlarla fiilen dolmaz:** ilk okuma en erken 10 dk önce, ikinci görüş süresi 10 dk → çift en erken `PayoutEligibleAt`'te tamamlanır. Kolon ayar 10'un altına indirildiğinde devreye girer.
- **Teslim 10 dk'dan geç bulunursa** (alıcı geç onaylar, tarama bir süre okuyamaz) koruma pencere açılmadan biter; aradaki süre okunmaz.
- **10 dk'lık ikinci görüş 60 dk'dan zayıftır:** sınırdan hemen önce başlatılan bir geri alma alıcının listesine 10 dk'dan geç yansırsa ödeme açılmış olur. Yansıma süresi ölçülmedi.
- **İki görüşün arası okuma başlangıçları arasında ölçülür;** cevap gecikmesiyle gerçek aralık en çok ~30 sn kısa olabilir.
- **Uzayan okuma turu tutar:** 10 sn'yi aşan bir okuma sırasındaki turlar atlanır, hız düşer (güvenli yön).
- **Sık okuma geçici anomaliyi daha çok yakalar:** her biri iki görüş sayımını baştan başlatır; ödeme gecikebilir, erken açılmaz.
- **Kesinti ya da 429 sürerken** sık okuma 20 sn'de bir `UNREADABLE` gözlem satırı yazar (işlem başına en çok ~390).
- **Hangfire iş satırı** günde ~8.640 olur (bir gün sonra silinir).
- 15 dk'lık olağan aralıkta iki ardışık temiz okuma artık çifti tamamlar (10 dk < 15 dk); öncesinde beş okuma gerekiyordu.

## Notlar
- Working tree: temiz (yeni worktree `C:\projects\Escrow-T172r`, `origin/main` `7036dca6`'dan).
- Main CI (Adım 0): `52018724662` success, `50545487780` success, `50545487759` success; `52018724477` (#419) o an sürüyordu, sayılmadı.
- Bağımlılık: yok (T172g/T172q birleşik).
- Bilinçli değişen testler: `WindowNotYetOpen_IsNotRead` kaldırıldı (yerine `FastWindow_Edges`); anomali testleri "art arda iki okuma"dan "≥ süre"ye; `SettlementOverdueCeilingTests` dönüşümlü dizisi `2, 2, ikiz` → `2, ikiz` (10 dk'lık sürede iki ardışık temiz okuma artık geçerli çifttir).
