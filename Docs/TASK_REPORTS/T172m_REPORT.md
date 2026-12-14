# T172m — Küçük işler paketi: Teslim Aldım metni, yönetici bağlantısı, uzun ayar, zaman damgası, alarm gürültüsü, runbook (⚠ PARA)

**Faz:** F9 | **Durum:** ⏳ Yapım bitti, doğrulama bekliyor | **Tarih:** 2026-12-14

## Sorun

Altı küçük iş tek görevde, tek kurulumda yapıldı (sahip kararı 2026-12-14, `plan/11_F9.md` Task T172m).

1. "Teslim Aldım" penceresi T172g sonrası davranışla çelişiyordu ("ödeme satıcıya aktarılacak").
2. Kullanıcı başlığında yönetici paneline bağlantı yoktu (`FE-AdminPanelLinkInMainHeader`).
3. 50 karakterden uzun iki ayar admin panelinden 500 ile kaydedilemiyordu (`SettingAuditEntityIdTooShort`).
4. `IAuditableEntity` olmayan satırlar `0001-01-01` tarihle yazılıyordu (`CreatedAtNotStampedOnNonAuditable`).
5. Telegram'da günde 53–75 bot mesajı vardı (`AlertNoiseTelegramVolume`).
6. Runbook'ta prova düzeltmeleri bekliyordu (`TrialRunbookCorrections`).

## Yapılan İşler

- **(1) Teslim Aldım:**
  - Pencere metni 4 dilde. Onay teslimi kaydeder; ödeme takas koruması bitip eşyanın alıcıda kaldığı doğrulanınca yapılır; onay geri alınamaz.
  - Düğme zaten ikincildi (T172i). İpucu (`ctaHint`) yeniden yazıldı.
  - Kodda doğrulandı: `DeliveryConfirmationService` `BuyerConfirmedReceiptAt` + `SettlementWindowStamper` (`PayoutEligibleAt = now + SettlementDays`) yazar ve `ITEM_DELIVERED`'a geçirir. Satıcı ödemesi yalnız `SettlementVerificationService` (iz) geçince kuyruğa girer.
  - Yerelde de ölçüldü (aşağıda): onaydan 65 sn sonra `SELLER_PAYOUT` satırı yok; `PayoutEligibleAt` = onay + 7 gün.
  - Aynı yanlış iddia şu yerlerde düzeltildi:
    - SSS'deki "Eşyayı aldım" maddesi (4 dil);
    - kullanım koşulları teslim maddeleri 3–5 (4 dil; `LEGAL_TEXT_DATE` 2026-12-14);
    - 02 §9.2, 03 §3.5 ve §6.2 Sonuç D, 04 §7.3.
  - **Gizli envanter uyarısı** (`InventoryHiddenNotice`) kodla çelişiyordu: "teslimatı otomatik doğrulayamayız" diyordu. T172g'den beri iz yolu herkese açık envanteri değil, teklif listesini takas bağlantısıyla okur. Metin buna göre düzeltildi. Uyarının çıkma koşulu (`buyerInventoryVisible=false`) ve davranış değişmedi.
- **(2) Yönetici paneli bağlantısı:**
  - `Header` → `AuthedNav` (masaüstü) ve `UserMenu` (mobil) `isAdmin` iken `/{locale}/admin/dashboard` gösterir.
  - `isAdmin`, AuthInitializer'ın `isAdminRole(me.role)` ile doldurduğu store alanıdır (AdminGuard'la aynı kural).
  - Admin olmayan ve anonim kullanıcıda bağlantı DOM'da hiç yoktur.
- **(3) Uzun ayar:**
  - `AuditLogs.EntityId` 50 → 100. `AuditLogConfiguration.EntityIdMaxLength = SystemSettingConfiguration.KeyMaxLength`; iki sütun artık ayrışamaz.
  - Migration `20261214201608_T172m_AuditLogEntityIdLength` yalnız genişletir. EF betiği tek işlemde indeksi düşürür, sütunu genişletir ve indeksi yeniden kurar (betik okunarak görüldü).
- **(4) Zaman damgası:**
  - `AppDbContext.UpdateAuditFields` → yeni `StampNonAuditableTimestamps`. Yeni satırda `CreatedAt`/`UpdatedAt` boşsa (`default`) kaydetme anı yazılır; çağıranın değeri korunur. `BaseEntity` değişince `UpdatedAt` tazelenir.
  - Eski satırlara uydurma tarih yazılmaz.
  - `0001-01-01` yalnız yaptırım listesi ucunda görünüyordu (AD22/AD23, `SanctionedAddressDto`). Alanlar `DateTime?` oldu, bilinmeyen değer `null` döner. Ön yüzde bu alanları gösteren ekran yok. `PaymentAddress.CreatedAt` hiçbir uçta görünmüyor.
  - Servis artık ekleme ve devre dışı bırakmada tarihleri kendisi yazar.
- **(5) Alarm gürültüsü:**
  - `policies.yml` para rotası: `group_by: ['...']` (her alarm örneği ayrı grup), `group_interval` 5m → 30m. `group_wait` 10s ve `repeat_interval` 4h aynı. Kuralların `for:` süreleri ve eşikleri değişmedi.
  - Etkisi ve tahmini aşağıda.
- **(6) Runbook (prova satırlarından okunarak):**
  - §O #10: 2.60 → 2.80 (seed 50).
  - §L.9 adım 5: desen `redis-cli.* -a`; eski desen `cp -a` satırını yakalıyordu.
  - §P.6 #4: ≤ 3 dk (ölçülen 2 dk 28 sn), "ÇÖZÜLDÜ" ≤ 30 dk.
  - §P.7 #1: olağan "No data" panelleri.
  - §P.7 #2: `.env.trial` satırı konteynere ulaşmıyor; override dosyası kullanılır; ölçülen süreler (3 dk 10 sn / 8 dk 10 sn).
  - §P.7 #3: yedek sağlayıcı yalnız birincil hata verince denenir; alarm için birincil bozulur.
  - §P.7 #4: okuma koşulu.
  - Ayrıca §P.4 (yeni gruplama) ve §K.10 (T172m kurulum notu) yazıldı.
- **Belgeler:**
  - 02 v4.24, 03 v3.15, 04 v4.23 (§4.2 bağlantı, S07 pencere/ipucu, gizli envanter uyarısı);
  - 06 v6.46 (§1.2 zaman damgası notu, §3.20 EntityId 100), 07 v4.35 (§9.23 nullable);
  - DEPLOY_RUNBOOK, DOC_CHANGELOG, DEFERRED_BACKLOG (5 satır ✅, 1 yeni ⚪), `plan/11_F9.md` v1.42 (görev tanımı).

## Kabul Kriterleri Kontrolü

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| 1 | Teslim Aldım metni ve yeri. Davranış (uç, yetki, `canConfirmReceipt`) değişmedi. Aynı yanlış başka yerlerde düzeltildi. `InventoryHiddenNotice` yalnız çelişen yerde düzeltildi. | ✓ | `StateActionPanel.test.tsx` (yeni metin, eski cümle yok, ikincil + ipucu, `canConfirmReceipt=false` → kapalı); `confirm-receipt-copy.test.ts` (4 dil × 3); görüntü 04, 05; onay sonrası DB ölçümü |
| 2 | Yönetici bağlantısı: AdminGuard kuralı, admin olmayana çizilmez, mobil menüde de var; Header testinde iki durum | ✓ | `Header.test.tsx` 3 test (admin masaüstü + mobil `href`, admin değil, anonim); görüntü 01–03 |
| 3 | Uzun ayar + migration; adlı ayar admin yolundan değişiyor | ✓ | `SystemSettingsServiceTests.UpdateAsync_Key_Longer_Than_50_Saves_And_Writes_Audit` (2 anahtar, SQL Server); `SystemSettingsCatalogTests.Every_Setting_Key_Fits_The_Audit_EntityId_Column`; `InitialMigrationTests.Schema_AuditLogsEntityId_IsWidenedTo100_ByMigrations`; e2e SQL Server'a `dotnet ef database update` → 68 migration, `max_length` 200 bayt |
| 4 | Yeni satırlar damgalı, eskilere uydurma tarih yok, `0001` yerine boş | ✓ | `EfCoreGlobalConfigTests` +4; `AdminSanctionsEndpointTests.ListAddresses_RowSavedBeforeT172m_AnswersNullDates_NotYearOne` + ekleme testi `createdAt = updatedAt = listedAt` |
| 5 | Hiçbir para alarmının ilk bildirimi susturulmaz/geciktirilmez; tahmin; Grafana yeniden başlatma notu | ✓ | `NotificationAlertingProvisioningTests.Policy_MoneyRoute_OneGroupPerInstance_FirstNotificationNotDelayed_FlapsAbsorbed`; Grafana 11.3.0 yerelde dosyayı kabul etti (`/api/v1/provisioning/policies` → `"group_by":["..."]`, `"group_interval":"30m"`); runbook §P.4, §K.10 |
| 6 | Runbook düzeltmeleri, satır kapanır | ✓ | DEPLOY_RUNBOOK §O, §L.9, §P.6, §P.7; backlog ✅ |
| 7 | 4 dil; açık/koyu görüntüler (yalnız yerel) | ✓ | i18n eşliği 2060 anahtar, yeni uyarı yok; görüntüler aşağıda |
| 8 | Testler + bozma tablosu; belgeler | ✓ | aşağıda |
| 9 | Kurulum yönetici işi | — | §K.10 T172m notu |

## Alarm gürültüsü — ne değişti, tahmin

Alertmanager kuralları:

- yeni grup `group_wait` sonra gönderilir;
- açık grup yalnız `group_interval` tikinde yeniden gönderilir, o da yalnız ateşteki küme değiştiyse ya da `repeat_interval` dolduysa;
- grup tamamen çözülüp "çözüldü" gönderilince silinir.

Bu kurallara göre:

- **İlk bildirim:** her yeni örnek yeni gruptur, 10 sn sonra gider. Eskiden aynı adlı açık bir grubu olan örnek o grubun 5 dk'lık tikini bekliyordu. Artık beklemez; ilk bildirim hiçbir durumda gecikmez.
- **Aç-kapa:** örnek grubun bir sonraki tikinden önce kapanıp yeniden açılırsa, tikte ateşteki küme gönderilenle aynıdır. Ne "ÇÖZÜLDÜ" ne yeni "PARA ALARMI" gider. Operatör "ÇÖZÜLDÜ" görmediği için alarm onun gözünde hiç kapanmamıştır; gizlenen bir şey yok.
- **Bedel:** "ÇÖZÜLDÜ" en çok 30 dk gecikir (eskiden 5 dk). Aynı anda açılan iki ağ (TRON + ETHEREUM) iki ayrı mesaj olur.

**Tahmin (ölçülmedi):**

- Provada günde 69 / 75 / 53 mesaj vardı. 12-04 16:41Z'den beri 7 kısa TRON kesintisi oldu, her biri 4 mesaj: backend DEGRADED, Grafana PARA ALARMI, backend RECOVERED, Grafana ÇÖZÜLDÜ (`T172_PROVA_SONUC.md` 670).
- Bu değişiklik yalnız Grafana'nın 2 mesajını etkiler, o da kesinti ilk bildirimden sonraki 30 dk içinde tekrarlarsa. Tekrar eden kesinti dizisinde N kesinti 4N yerine yaklaşık 2N + 2 mesaj olur.
- Prova günlüğünde kesintilerin saatleri olmadığı için ne kadar kümelendikleri bilinmiyor. Tahmini düşüş günde 0 ile ~12 mesaj arası (53–75 → ~41–75).
- Prova günlüğündeki onay bekleyen ödeme alarmı örneğinde (669: 18:45 / 18:55, 19:54 / 20:14, 20:33 / 01:57) mesaj sayısı değişmezdi; yalnız "ÇÖZÜLDÜ"ler geç gelirdi.
- Asıl büyük pay backend'in kendi DEGRADED / RECOVERED kopyası: kesinti başına 2 mesaj, 12-04'te ~14. O değiştirilmedi (açık kalan, aşağıda).

**Kurulumda:** `policies.yml` değişti. `skinora-grafana` yeniden oluşturulmadan yeni yönlendirme devreye girmez (`GrafanaProvisioningRestartCoupling`, §G.5; §K.10 adım 6 `--force-recreate skinora-grafana-provisioning skinora-grafana`).

## PrivateInventoryForcesManualPayout ile ilgisi

Bu satır çözülmedi.

- Satır, gizli envanterde herkese açık tabanın NULL kalıp mutabakatın `SETTLEMENT_NO_DELIVERY_REFERENCE` ile eskale ettiğini anlatıyor (2026-09-23 ölçümü, T172g öncesi).
- T172g'den beri mutabakat iz yoluyla teklif listesini okur. Hazır-onayında iz tabanı alınamazsa hazır-onayı reddedilir (`STEAM_UNAVAILABLE`); izsiz eşya ilan edilemez.
- `buyerInventoryVisible` yalnız herkese açık sınıf tabanını yansıtır.
- Gizli envanterde `partnerinventory` cevabı **ölçülmedi** (T172g raporu). Gizli envanterin bugün de elle ödemeye zorlayıp zorlamadığı bu ölçüme bağlı.
- Bu yüzden yeni uyarı metni "otomatik doğrulayamayız" demiyor: "teklif listesinden izliyoruz; okunamazsa Teslim Aldım ile kaydedilir" diyor.
- 03 §6.2 Sonuç D'deki itiraz mesajı ("envanterinizi herkese açık yapın…", `DisputeAutoCheckMessages.DeliveryInventoryUnreadable`) değişmedi. Belgeye "eski sayım yolu içindir" notu yazıldı. Mesaj metnini değiştirmek bu ölçümden sonra karar verilecek iştir.

## Yerel deneme ve görüntüler (kriter 7)

`docker-compose.e2e.yml` yığını (sahte sidecar; gerçek ağ, Steam ve Telegram yok), bu dalın imajları.

- Migration'lar `dotnet ef database update` ile SQL Server 2022 konteynerine uygulandı: `__EFMigrationsHistory` 68, son kayıt `20261214201608_T172m_AuditLogEntityIdLength`, `EntityId max_length` 200 bayt.
- Playwright betiği yalnız yereldir, commit edilmedi. Kopyası görüntü klasöründe: `zz-t172m-local.spec.ts`.
- Tarayıcı indirilmedi; makinede kurulu headless kabuk kullanıldı.
- Koşu: 2026-12-14 20:43–20:44Z, işlem `9c93f893…`, `1 passed`, tarayıcı konsolunda hata yok.

| Adım | Gözlem |
|---|---|
| super_admin, `/tr/dashboard`, 1440 | "Yönetici paneli" görünür, `href=/tr/admin/dashboard` (01, açık/koyu) |
| super_admin, 390, kullanıcı menüsü | `nav-admin-panel-mobile`, aynı `href` (02, açık/koyu) |
| alıcı (admin değil) | iki bağlantı da DOM'da 0 (03, açık/koyu) |
| alıcı, `PAYMENT_RECEIVED` | ikincil "Teslim Aldım" + ipucu (04); pencere metni yeni metin (05) — açık/koyu |
| Onay (açık tema) | POST 200 → `ITEM_DELIVERED`, `BuyerConfirmedReceiptAt` 20:43:28Z, `PayoutEligibleAt` 2026-12-21 20:43:28Z (+7 gün), `SettlementVerifiedAt` null; 65 sn sonra zincir satırı yalnız `BUYER_PAYMENT` — **satıcı ödemesi satırı yok** (06) |

Grafana: aynı makinede kurulu `grafana/grafana:11.3.0` imajı geçici bir konteynerde çalıştırıldı.

- Gerçek `policies.yml` ile, kapalı yerel porta giden yer tutucu alıcılar kullanıldı; kural yoktu.
- Dosya hatasız yüklendi. `/api/v1/provisioning/policies` para rotasını `"group_by":["..."]`, `"group_wait":"10s"`, `"group_interval":"30m"`, `"repeat_interval":"4h"` olarak döndü.
- Konteyner `docker rm -f -v` ile silindi.

Yığın sonunda `docker compose -f docker-compose.e2e.yml down -v` ile kapatıldı. Bu dalın imajları silindi. Shopfolio konteynerlerine dokunulmadı.

**Görüntüler:** `C:\Users\teknodeveloper\.claude\projects\c--projects-Escrow\f9-handoff\T172m_shots\` (repo dışında):

- 01 başlık + yönetici bağlantısı;
- 02 mobil menüde bağlantı;
- 03 admin olmayan, bağlantı yok;
- 04 Teslim Aldım düğmesi + ipucu;
- 05 onay penceresi;
- 06 onaydan sonra.

01–05 açık ve koyu temada, 06 yalnız açık temada. Gözlem günlüğü `observations.log`.

## Test Sonuçları

| Kapsam | Sonuç |
|---|---|
| Ön yüz `npm test` | 63 dosya, **649/649** |
| Ön yüz `npm run lint`, `npx tsc --noEmit` | temiz |
| `npm run i18n:check` | 4 dil, 2060 anahtar, eşlik OK; 18 tavsiye uyarısı eski, hiçbiri değişen anahtarlarda değil |
| Backend `Category=Unit` (çözüm) | **1268/1268** |
| Backend etkilenen sınıflar (LocalDB): API 441, Auth 3, Disputes 34, Fraud 29, Notifications 15, Transactions 640, Platform 123 | **1285/1285** (Grafana değişikliğinden önce) |
| Son hâlde yeniden: API (`EfCoreGlobalConfig`, `AdminSanctions`, `AdminSettings`, `InitialMigration`, `NotificationAlertingProvisioning`) 322, Platform `SystemSettings` 123 | **445/445** |
| Kalan projeler tam (LocalDB): Payments 6, Admin 22, Steam 104, Users 61, Shared 735, Realtime 44 | **972/972** |
| `dotnet format Skinora.sln --verify-no-changes --severity error` | temiz |
| `node --test "scripts/**/*.test.mjs"` | **303/303** |
| Yerel e2e (görüntü koşusu) | 1 passed |

Her `dotnet test` komutu aynı komutta `INTEGRATION_TEST_SQL_SERVER` = LocalDB ile koşuldu.

### Bozma — backend (satırı boz → derle → ilgili testler → geri yaz)

| Bozma | Kırılan test |
|---|---|
| `AuditLogConfiguration.EntityIdMaxLength` = 50 | `Every_Setting_Key_Fits_The_Audit_EntityId_Column`; `UpdateAsync_Key_Longer_Than_50_…` × 2 (truncation) |
| `UpdateAuditFields` içinde `StampNonAuditableTimestamps` çağrısı kapalı | `NonAuditableBaseEntity_CreatedAtAndUpdatedAt_StampedOnAdd`, `…_UpdatedAt_StampedOnModify_CreatedAtKept`, `SelfStampedRow_ExplicitCreatedAt_IsKept_DefaultIsStamped` |
| `KnownOrNull` değeri olduğu gibi döner | `ListAddresses_RowSavedBeforeT172m_AnswersNullDates_NotYearOne` |
| Migration `Up` → nvarchar(60) | `Schema_AuditLogsEntityId_IsWidenedTo100_ByMigrations` |
| `policies.yml` para rotası `group_interval: 5m` | `Policy_MoneyRoute_OneGroupPerInstance_…` |
| para rotasından `group_by: ['...']` silindi | aynı test |
| para rotası `group_wait: 1m` (ilk bildirim gecikir) | aynı test |

### Bozma — ön yüz

| Bozma | Kırılan test |
|---|---|
| `Header` admin koşulu `if (true)` | "admin olmayan kullanıcıda bağlantı yok" |
| en pencere metni eski hâline ("payment is released to the seller") | `confirm-receipt-copy` en; `StateActionPanel` pencere testi |
| düğme `variant: "primary"` | `StateActionPanel` "ikincil düğme + ipucu" |

Her bozmadan sonra dosya geri yazıldı, diff boş olarak doğrulandı.

## Gerçek Uç

Yok. Dış uca (Steam, TRON, Ethereum, Telegram, e-posta) istek atan kod değişmedi. Grafana alarm yönlendirmesi değişti ama Telegram'a giden istek biçimi aynı. Yerel Grafana denemesinde alıcılar kapalı yerel porttu.

## Altyapı Değişiklikleri

- Migration `20261214201608_T172m_AuditLogEntityIdLength` (AuditLogs.EntityId nvarchar(100); indeks düşürülüp yeniden kurulur).
- `infra/grafana/provisioning/alerting/policies.yml` (para rotası). Kurulumda Grafana yeniden oluşturulur.
- Yeni paket, yeni env yok.

## Mini güvenlik kontrolü

- **Yönetici bağlantısı erişim vermez.** Yalnız görünürlük. `/admin/*` sayfaları AdminGuard'da, uçlar yetki kontrolünde; ikisi de değişmedi. Admin olmayana bağlantı çizilmez; adres de sızmaz.
- **Teslim Aldım uç ve yetkisi değişmedi** (`canConfirmReceipt`, `POST …/confirm-receipt`). Yalnız metin değişti.
- **Audit:** uzun ayar artık audit kaydıyla kaydedilir. Provada G13 yakıt tabanı SQL ile, audit'siz değişmişti; bu yol artık gerekmez.
- **Zaman damgası** yalnız boş alanı doldurur. Çağıranın verdiği değer korunur (testli). Para alanına dokunulmaz.
- **Alarm:** hiçbir para alarmının ilk bildirimi gecikmez; testle sabit (`group_wait` 10s, `group_by` `...`). Kurallar, eşikler ve `for:` süreleri aynı.
- Sır okunmadı ya da yazdırılmadı. Gerçek ağa, Steam'e, Telegram'a istek gitmedi. Sunucuya bağlanılmadı.

## Commit & PR

- Dal: `task/T172m-kucuk-isler` (`origin/main` `a622700b`'den).
- Görev tanımı: `5e0ed792`.
- Yapım: `f1c58b25`. Rapor ve durum satırı bir sonraki commit'te.
- PR: [#410](https://github.com/turkerurganci/Skinora/pull/410). CI'yi yönetici izler.

## Known Limitations / Follow-up

- **Backend sağlık bildirimi ile Grafana alarmının ikilenmesi** (`PlatformOutageAdminAlertDuplicatesGrafana`, yeni ⚪). Kesinti başına 2 mesaj sürüyor. Outbox olayı bandı ve audit'i de beslediği için dokunulmadı; hangi kopyanın kapanacağı sahip kararıdır.
- **Gizli envanterde `partnerinventory` cevabı ölçülmedi** (`PrivateInventoryForcesManualPayout` açık). İtiraz mesajındaki "herkese açık yapın" önerisi bu ölçüme kadar kaldı.
- **"ÇÖZÜLDÜ" 30 dk'ya kadar gecikir.** Runbook §P.4, §P.6, §P.7 buna göre yazıldı; operatör beklentisi değişti.
- **Eski satırlar damgasız kaldı** (bilinçli). `PaymentAddress.CreatedAt` ile sıralayan mutabakat ve ödeme izleme işleri eski satırları yine en başta görür; davranış değişmedi.
- **Kullanım koşulları:** metin değişti (`LEGAL_TEXT_DATE` 2026-12-14), ToS sürümü artırılmadı. Kullanıcıdan yeniden onay istenmez (T168 kararı, T172g'deki gibi).

## Notlar

- **Çalışma ağacı:** worktree `origin/main`'den temiz açıldı. Ana checkout'taki `sh.exe.stackdump`'a dokunulmadı.
- **Main CI (başlangıç):** son main koşuları yeşil — `49373013884`, `49373013987`, `49204353740`, `49204353668`.
- **Dış varsayımlar:**
  - Alertmanager gruplama kuralları (`'...'` = her etiketle grupla; tik ve tekrar davranışı) Grafana 11.3 belgesine dayanır.
  - `'...'`'nin kabul edildiği yerelde ölçüldü.
  - Aç-kapa yutma davranışı çalışan bir alarmla ölçülmedi (tahmin).
- **CRLF:** `Docs/plan/11_F9.md` index'te CRLF, korundu. Öteki belgeler çalışma kopyasında CRLF; Edit/Node betikleriyle satır sonu korunarak düzenlendi.
