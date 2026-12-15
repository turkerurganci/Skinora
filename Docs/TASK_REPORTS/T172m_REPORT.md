# T172m — Küçük işler paketi: Teslim Aldım metni, yönetici bağlantısı, uzun ayar, zaman damgası, alarm gürültüsü, runbook (⚠ PARA)

**Faz:** F9 | **Durum:** ⏳ Doğrulama tur 1 ✗ (S2-1) → düzeltildi, tur 2 bekliyor | **Tarih:** 2026-12-14 (tur 1 düzeltmeleri 2026-12-15)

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
  - Düğme zaten ikincildi (T172i). İpucu (`ctaHint`) yeniden yazıldı. Tur 1 (S4-1) sonrası "**Çoğu işlemde** teslimi Skinora kendisi doğrular" der: iz tabanı hazır-onayında zaten alıcıdaysa (`BuyerTraceAlreadyHeldAt`) ve T172g öncesi izsiz eski işlemlerde karar admin'dedir. Davranış değişmedi.
  - Kodda doğrulandı: `DeliveryConfirmationService` `BuyerConfirmedReceiptAt` + `SettlementWindowStamper` (`PayoutEligibleAt = now + SettlementDays`) yazar ve `ITEM_DELIVERED`'a geçirir. Satıcı ödemesi yalnız `SettlementVerificationService` (iz) geçince kuyruğa girer.
  - Yerelde de ölçüldü (aşağıda): onaydan 65 sn sonra `SELLER_PAYOUT` satırı yok; `PayoutEligibleAt` = onay + 7 gün.
  - Aynı yanlış iddia şu yerlerde düzeltildi:
    - SSS'deki "Eşyayı aldım" maddesi (4 dil);
    - kullanım koşulları teslim maddeleri 3–5 (4 dil); tur 1 (S4-3) sonrası sorumluluk maddesindeki "teslimat doğrulanınca satıcıya aktarılması" da: artık "doğrulandıktan sonra mutabakat süresi bitip süre sonundaki kontrol geçince" der ("Mutabakat süresi ve satıcıya ödeme" bölümüne atıfla; 4 dil). `LEGAL_TEXT_DATE` 2026-12-15 (metin değişince tarih ilerler — `operator.ts` kuralı); ToS sürümü artırılmadı;
    - 02 §9.2, 03 §3.5 ve §6.2 Sonuç D, 04 §7.3.
  - **Gizli envanter uyarısı** (`InventoryHiddenNotice`) kodla çelişiyordu: "teslimatı otomatik doğrulayamayız" diyordu. T172g'den beri iz yolu herkese açık envanteri değil, teklif listesini takas bağlantısıyla okur. Metin buna göre düzeltildi. Uyarının çıkma koşulu (`buyerInventoryVisible=false`) ve davranış değişmedi.
- **(2) Yönetici paneli bağlantısı:**
  - `Header` → `AuthedNav` (masaüstü) ve `UserMenu` (mobil) `isAdmin` iken `/{locale}/admin/dashboard` gösterir.
  - `isAdmin`, AuthInitializer'ın `isAdminRole(me.role)` ile doldurduğu store alanıdır (AdminGuard'la aynı kural).
  - Admin olmayan ve anonim kullanıcıda bağlantı DOM'da hiç yoktur.
- **(3) Uzun ayar:**
  - `AuditLogs.EntityId` 50 → 100. `AuditLogConfiguration.EntityIdMaxLength = SystemSettingConfiguration.KeyMaxLength`; iki sütun artık ayrışamaz.
  - Migration `20261214201608_T172m_AuditLogEntityIdLength` yalnız genişletir. EF betiği tek işlemde indeksi düşürür, sütunu genişletir ve indeksi yeniden kurar (betik okunarak görüldü).
  - Yan etki (tur 1 S4-2): `HotWalletService` Ethereum soğuk transfer audit satırına `EntityId = TxHash` yazar; Ethereum hash'i 66 karakter, eski 50 sınırını aşıyordu. Bu satır da artık sığar (tahmin, ölçülmedi).
- **(4) Zaman damgası:**
  - `AppDbContext.UpdateAuditFields` → yeni `StampNonAuditableTimestamps`. Yeni satırda `CreatedAt`/`UpdatedAt` boşsa (`default`) kaydetme anı yazılır; çağıranın değeri korunur. `BaseEntity` değişince `UpdatedAt` tazelenir.
  - Eski satırlara uydurma tarih yazılmaz.
  - `0001-01-01` yalnız yaptırım listesi ucunda görünüyordu (AD22/AD23, `SanctionedAddressDto`). Alanlar `DateTime?` oldu, bilinmeyen değer `null` döner. Ön yüzde bu alanları gösteren ekran yok. `PaymentAddress.CreatedAt` hiçbir uçta görünmüyor.
  - Servis artık ekleme ve devre dışı bırakmada tarihleri kendisi yazar.
- **(5) Alarm gürültüsü:**
  - `policies.yml` para rotası: `group_by: ['...']` (her alarm örneği ayrı grup). `group_interval` 5m'de kaldı: ilk yapımdaki 30m tur 1'de geri alındı (S2-1, aşağıda). `group_wait` 10s ve `repeat_interval` 4h aynı. Kuralların `for:` süreleri ve eşikleri değişmedi. Para dışı rotalar değişmedi.
  - Etkisi ve tahmini aşağıda. **Mesaj sayısı bu görevle azalmadı**; backlog `AlertNoiseTelegramVolume` açık kaldı.
- **(6) Runbook (prova satırlarından okunarak):**
  - §O #10: 2.60 → 2.80 (seed 50).
  - §L.9 adım 5: desen `redis-cli.* -a`; eski desen `cp -a` satırını yakalıyordu.
  - §P.6 #4: ≤ 3 dk (ölçülen 2 dk 28 sn); "ÇÖZÜLDÜ" onaydan ~6 dk içinde, gelmezse aynı ağda onay bekleyen başka satır var demektir (tur 1 sonrası).
  - §P.7 #1: olağan "No data" panelleri.
  - §P.7 #2: `.env.trial` satırı konteynere ulaşmıyor; override dosyası kullanılır; ölçülen süreler (3 dk 10 sn / 8 dk 10 sn).
  - §P.7 #3: yedek sağlayıcı yalnız birincil hata verince denenir; alarm için birincil bozulur.
  - §P.7 #4: okuma koşulu.
  - Ayrıca §P.4 (yeni gruplama + operatör kuralı) ve §K.10 (T172m kurulum notu) yazıldı.
- **Belgeler:**
  - 02 v4.24, 03 v3.15, 04 v4.23 (§4.2 bağlantı, S07 pencere/ipucu, gizli envanter uyarısı);
  - 06 v6.46 (§1.2 zaman damgası notu, §3.20 EntityId 100), 07 v4.35 (§9.23 nullable);
  - DEPLOY_RUNBOOK, DOC_CHANGELOG, DEFERRED_BACKLOG (4 satır ✅, `AlertNoiseTelegramVolume` açık ve T172m notlu, 1 yeni ⚪; 64 → 61), `plan/11_F9.md` v1.42 (görev tanımı).

## Kabul Kriterleri Kontrolü

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| 1 | Teslim Aldım metni ve yeri. Davranış (uç, yetki, `canConfirmReceipt`) değişmedi. Aynı yanlış başka yerlerde düzeltildi. `InventoryHiddenNotice` yalnız çelişen yerde düzeltildi. | ✓ | `StateActionPanel.test.tsx` (yeni metin, eski cümle yok, ikincil + ipucu, `canConfirmReceipt=false` → kapalı); `confirm-receipt-copy.test.ts` (4 dil × 3); görüntü 04, 05; onay sonrası DB ölçümü |
| 2 | Yönetici bağlantısı: AdminGuard kuralı, admin olmayana çizilmez, mobil menüde de var; Header testinde iki durum | ✓ | `Header.test.tsx` 3 test (admin masaüstü + mobil `href`, admin değil, anonim); görüntü 01–03 |
| 3 | Uzun ayar + migration; adlı ayar admin ayar servisinden değişiyor | ✓ | Servis düzeyinde SQL Server testi: `SystemSettingsServiceTests.UpdateAsync_Key_Longer_Than_50_Saves_And_Writes_Audit` (2 anahtar; `AdminController.UpdateSetting` anahtarı doğrudan bu servise geçirir; HTTP uç testleri SQLite'ta koştuğu için uzunluğu zorlamaz); `SystemSettingsCatalogTests.Every_Setting_Key_Fits_The_Audit_EntityId_Column`; `InitialMigrationTests.Schema_AuditLogsEntityId_IsWidenedTo100_ByMigrations`; e2e SQL Server'a `dotnet ef database update` → 68 migration, `max_length` 200 bayt |
| 4 | Yeni satırlar damgalı, eskilere uydurma tarih yok, `0001` yerine boş | ✓ | `EfCoreGlobalConfigTests` +4; `AdminSanctionsEndpointTests.ListAddresses_RowSavedBeforeT172m_AnswersNullDates_NotYearOne` + ekleme testi `createdAt = updatedAt = listedAt` |
| 5 | Hiçbir para alarmının ilk bildirimi susturulmaz/geciktirilmez; tahmin; Grafana yeniden başlatma notu | ~ Kısmi (tur 1'de ✗, düzeltildi; tur 2 S4-1): gecikme şartı sağlandı ve ikinci ağın ilk para bildirimi hızlandı, ama mesaj sayısı azalmadı (asıl kaynak `PlatformOutageAdminAlertDuplicatesGrafana`, sahip kararı bekliyor; `AlertNoiseTelegramVolume` açık) | `NotificationAlertingProvisioningTests.Policy_MoneyRoute_OneGroupPerInstance_NewEventNotHeldLongerThanFiveMinutes` (`group_by` `...`, `group_wait` 10s, `group_interval` ≤ 5m, repeat 4h, `continue` yok, mute/active zaman aralığı yok); Grafana 11.3.0 yerelde `group_by: ['...']`'i kabul etti (ilk yapımdaki 30m'li dosyayla ölçüldü; 5m ile yeniden ölçülmedi — eski, provada çalışan değer); runbook §P.4, §K.10. Gürültü azalmadı (aşağıda) |
| 6 | Runbook düzeltmeleri, satır kapanır | ✓ | DEPLOY_RUNBOOK §O, §L.9, §P.6, §P.7; backlog ✅ |
| 7 | 4 dil; açık/koyu görüntüler (yalnız yerel) | ✓ | i18n eşliği 2060 anahtar, yeni uyarı yok; görüntüler aşağıda |
| 8 | Testler + bozma tablosu; belgeler | ✓ | aşağıda |
| 9 | Kurulum yönetici işi | — | §K.10 T172m notu |

## Alarm gürültüsü — ne değişti, tahmin

Alertmanager kuralları:

- yeni grup `group_wait` sonra gönderilir;
- açık grup yalnız `group_interval` tikinde yeniden gönderilir, o da yalnız ateşteki küme değiştiyse ya da `repeat_interval` dolduysa;
- grup tamamen çözülüp "çözüldü" gönderilince silinir.

Bu kurallara göre (son hâl: `group_by: ['...']`, `group_wait` 10s, `group_interval` 5m, `repeat_interval` 4h):

- **İlk bildirim:** her yeni örnek yeni gruptur, 10 sn sonra gider. Eskiden aynı adlı açık bir grubu olan örnek o grubun 5 dk'lık tikini bekliyordu; artık beklemez.
- **"ÇÖZÜLDÜ"den önce yeniden açılma (T172m'den önce de böyleydi):** örnek grubun bir sonraki tikinden önce (kapandıktan en çok 5 dk sonra) yeniden açılırsa, tikte ateşteki küme gönderilenle aynıdır; ne "ÇÖZÜLDÜ" ne yeni "PARA ALARMI" gider, sonraki mesaj 4 saatlik hatırlatmadır. Para alarmlarının etiketleri olayı ayırt etmez (ör. `outbound-awaiting-approval` `max by (network)`), bu yeniden açılma **yeni bir olay** olabilir (ikinci onay bekleyen ödeme). Bu pencere 5 dk'dır ve T172m öncesiyle aynıdır. Runbook §P.4'e operatör kuralı yazıldı: alarm ancak "ÇÖZÜLDÜ" gelince bitmiştir; onaydan ~6 dk sonra gelmezse onay bekleyen başka satıra bakılır. Daha kısa bir `group_interval` pencereyi daraltır ama tik başına mesaj sayısını artırabilir (tahmin); bu sahip kararıdır, bu görevde 5 dk'da kaldı.
- **Geri alınan 30 dk (tur 1, S2-1):** ilk yapım `group_interval`'ı 30 dk yapmıştı. Bu pencereyi 30 dk'ya çıkarıyordu: ödeme #1 onaylanıp alarm kapandıktan sonra 30 dk içinde gelen ödeme #2 4 saate kadar duyurulmayabiliyordu. Bu sahip koşuluna aykırıydı; değer 5 dk'ya döndü ve test para rotasında `group_interval` ≤ 5 dk'yı bağlar. İlk yapımdaki "ilk bildirim hiçbir durumda gecikmez" ve "gizlenen bir şey yok" cümleleri yanlıştı; kaldırıldı.
- **"ÇÖZÜLDÜ"den sonra — `resolved_alert_retention` (tahmin, ölçülmedi):** Grafana 11.3.0'da varsayılan 15 dk (doğrulayıcı imajın `defaults.ini`'sinden ölçtü). Çözülen örnek bu süre boyunca Alertmanager'a yeniden gönderilir. Tahminim: her yeniden gönderim, silinmiş grubu yalnız çözülmüş örnekle kısa süre yeniden kurar; bu grup bildirim göndermez (son bildirimde ateşte örnek yok). Bu sırada alarm yeniden açılırsa ya yeni gruba düşer (10 sn) ya da o kısa ömürlü grubun bir sonraki tikini bekler: en çok 5 dk. Bir sonraki tikte ateşteki küme son bildirime göre yenidir, mesaj gider; yutulmaz. 30 dk'lık hâlde bu bekleme 30 dk olabilirdi; 5 dk'da T172m öncesiyle aynı.
- **Bedel:** aynı anda açılan iki örnek (ör. TRON + ETHEREUM) iki ayrı mesajdır.
- **Para dışı alarmlar:** T172m root, `DatasourceError` ve kritik/uyarı rotalarını değiştirmedi. Bu yüzden bu görevin para dışı bir gürültü azaltması yok; o rotalardaki "ÇÖZÜLDÜ"den önce yeniden açılma davranışı (kendi `group_interval`'ları kadar: 1 dk / 5 dk) T172m öncesiyle aynıdır.

**Önce/sonra mesaj sayısı (tahmin, ölçülmedi):**

- Provada günde 69 / 75 / 53 mesaj vardı. 12-04 16:41Z'den beri 7 kısa TRON kesintisi oldu, her biri 4 mesaj: backend DEGRADED, Grafana PARA ALARMI, backend RECOVERED, Grafana ÇÖZÜLDÜ (`T172_PROVA_SONUC.md` 670).
- Son hâlde Grafana'nın kesinti başına 2 mesajı aynen kalır (5 dk'lık tik T172m öncesiyle aynı). Değişen tek şey aynı anda açılan iki örneğin iki mesaj olması: sayı aynı kalır ya da biraz artar. Tahmin: günde 53–75 → 53–75 (+0…birkaç).
- Prova günlüğündeki onay bekleyen ödeme alarmı örneğinde (669: 18:45 / 18:55, 19:54 / 20:14, 20:33 / 01:57) mesaj sayısı da zamanlaması da değişmez.
- Asıl pay backend'in kendi DEGRADED / RECOVERED kopyası: kesinti başına 2 mesaj, 12-04'te ~14. Backlog `PlatformOutageAdminAlertDuplicatesGrafana` satırında sahip kararı bekliyor; bu görevde değişmedi. `AlertNoiseTelegramVolume` bu yüzden açık kaldı (T172m notu satırda).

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
- Dosya hatasız yüklendi. `/api/v1/provisioning/policies` para rotasını `"group_by":["..."]`, `"group_wait":"10s"`, `"group_interval":"30m"`, `"repeat_interval":"4h"` olarak döndü (ilk yapımın 30m hâli; son hâlde 5m — bu yeniden ölçülmedi, kurulumda §P.4 okuması bakar).
- Konteyner `docker rm -f -v` ile silindi.

Yığın sonunda `docker compose -f docker-compose.e2e.yml down -v` ile kapatıldı. Bu dalın imajları silindi. Shopfolio konteynerlerine dokunulmadı.

**Görüntüler:** `C:\Users\teknodeveloper\.claude\projects\c--projects-Escrow\f9-handoff\T172m_shots\` (repo dışında):

- 01 başlık + yönetici bağlantısı;
- 02 mobil menüde bağlantı;
- 03 admin olmayan, bağlantı yok;
- 04 Teslim Aldım düğmesi + ipucu (görüntü ipucunun ESKİ metnini gösterir; yeni metin yeniden çekilmedi, `ctaHint` testleriyle doğrulandı: dört dilde "Çoğu işlemde..." ile başlar);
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
| **Tur 1 düzeltmelerinden sonra (2026-12-15):** ön yüz `npx vitest run` | 63 dosya, **657/657** (+8: ipucu ve sorumluluk maddesi, 4 dil × 2) |
| … `npx tsc --noEmit`, `npm run lint`, `npm run format:check` (Prettier `--check`) | temiz |
| … `npm run i18n:check` | 4 dil, 2060 anahtar, eşlik OK; 18 tavsiye uyarısı aynı |
| … API `NotificationAlertingProvisioning` (LocalDB, `--no-build`) | **271/271** |
| … `dotnet format Skinora.sln --verify-no-changes --severity error` | temiz |
| … `node --test "scripts/**/*.test.mjs"` | **303/303** |

Her `dotnet test` komutu aynı komutta `INTEGRATION_TEST_SQL_SERVER` = LocalDB ile koşuldu.

### Bozma — backend (satırı boz → derle → ilgili testler → geri yaz)

| Bozma | Kırılan test |
|---|---|
| `AuditLogConfiguration.EntityIdMaxLength` = 50 | `Every_Setting_Key_Fits_The_Audit_EntityId_Column`; `UpdateAsync_Key_Longer_Than_50_…` × 2 (truncation) |
| `UpdateAuditFields` içinde `StampNonAuditableTimestamps` çağrısı kapalı | `NonAuditableBaseEntity_CreatedAtAndUpdatedAt_StampedOnAdd`, `…_UpdatedAt_StampedOnModify_CreatedAtKept`, `SelfStampedRow_ExplicitCreatedAt_IsKept_DefaultIsStamped` |
| `KnownOrNull` değeri olduğu gibi döner | `ListAddresses_RowSavedBeforeT172m_AnswersNullDates_NotYearOne` |
| Migration `Up` → nvarchar(60) | `Schema_AuditLogsEntityId_IsWidenedTo100_ByMigrations` |
| `policies.yml` para rotası `group_by: ['...']` silindi (ilk yapım, 30m hâli) | `Policy_MoneyRoute_OneGroupPerInstance_…` |
| para rotası `group_wait: 1m` (ilk bildirim gecikir; ilk yapım) | aynı test |
| **Tur 1 sonrası** para rotası `group_interval: 30m` | `Policy_MoneyRoute_OneGroupPerInstance_NewEventNotHeldLongerThanFiveMinutes` |
| **Tur 1 sonrası** `group_interval: 6m` | aynı test |
| **Tur 1 sonrası** para rotasına `mute_time_intervals: [night]` | aynı test |
| **Tur 1 sonrası** para rotasından `group_by: ['...']` silindi | aynı test |
| **Tur 1 sonrası** `group_interval: 3m` (izinli, ≤ 5m) | geçer (beklenen) |

### Bozma — ön yüz

| Bozma | Kırılan test |
|---|---|
| `Header` admin koşulu `if (true)` | "admin olmayan kullanıcıda bağlantı yok" |
| en pencere metni eski hâline ("payment is released to the seller") | `confirm-receipt-copy` en; `StateActionPanel` pencere testi |
| düğme `variant: "primary"` | `StateActionPanel` "ikincil düğme + ipucu" |
| **Tur 1 sonrası** tr ipucu eski hâline ("Skinora teslimi kendisi doğrular.") | `confirm-receipt-copy` tr "the hint does not claim every delivery…" |
| **Tur 1 sonrası** en ipucu eski hâline | `StateActionPanel` "ikincil düğme + ipucu" |
| **Tur 1 sonrası** en sorumluluk maddesi eski cümleye ("passed to the seller once it is") | `confirm-receipt-copy` en: eski cümle + "settlement period" testi (2 kırmızı) |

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
- **Alarm:** yeni para alarmı örneği 10 sn'de gider; kapanıp yeniden açılan örnek en çok 5 dk'lık tikte değerlendirilir (T172m öncesiyle aynı pencere; §P.4 operatör kuralı). Testle sabit: `group_by` `...`, `group_wait` 10s, `group_interval` ≤ 5m, mute/active zaman aralığı yok. Kurallar, eşikler ve `for:` süreleri aynı.
- Sır okunmadı ya da yazdırılmadı. Gerçek ağa, Steam'e, Telegram'a istek gitmedi. Sunucuya bağlanılmadı.

## Doğrulama tur 1 bulguları nasıl işlendi (2026-12-15, yönetici kararıyla)

Tur 1 (HEAD `f6cd4724`): ✗ FAIL — 1 × S2, 6 × S4.

| Bulgu | Karar | Yapılan |
|---|---|---|
| **S2-1** para alarmında 30 dk'lık aralık gerçek ikinci olayı 4 saate kadar duyurmuyor (⚠ PARA) | Düzeltildi | `policies.yml` para rotası `group_interval` 30m → 5m (T172m öncesi değer); `group_by: ['...']` kaldı. Başka para gecikmesi yok: rotada `continue` yok, `repeat_interval` 4h aynı, provisioning'de mute / active zaman aralığı ve inhibit yok, `rules.yml` değişmedi. Test yeniden adlandırıldı ve `group_interval` ≤ 5m + mute/active yok koruması eklendi (bozma tablosunda 30m / 6m / mute kırmızı, 3m yeşil). Yanlış cümleler düzeltildi: `policies.yml` yorumu, runbook §P.4 (operatör kuralı + `resolved_alert_retention` tahmini), §P.6 #4, §P.7 #2, §K.10, bu rapor (iş 5, kriter 5, alarm bölümü, güvenlik, açık kalanlar), backlog, DOC_CHANGELOG, MEMORY. Mesaj sayısı tahmini yeniden yazıldı: azalma yok. `AlertNoiseTelegramVolume` açık kaldı (✅ geri alındı; aktif 61). Para dışı rotalar T172m'de değişmedi. |
| **S4-1** "Skinora teslimi kendisi doğrular" her işlemde doğru değil | Düzeltildi | `ctaHint` dört dilde "Çoğu işlemde / In most transactions / En la mayoría de las transacciones / 大多数交易中" ile başlar; 04 §7.3 alıntısı aynı. Davranış değişmedi. Test: ipucu bu ifadeyle başlar (4 dil); `StateActionPanel` testi yeni metni bekler. SSS zaten "çoğu zaman" diyordu. |
| **S4-2** ETH soğuk transfer audit satırı da artık sığar | Not | Raporda iş (3) altında (tahmin, ölçülmedi). Backlog yok. |
| **S4-3** kullanım koşullarında "doğrulanınca satıcıya aktarılması" mutabakatı atlıyor | Düzeltildi | Sorumluluk maddesi dört dilde mutabakat süresi ve süre sonu kontrolünü söyler, "Mutabakat süresi ve satıcıya ödeme" bölümüne atıf yapar. `LEGAL_TEXT_DATE` 2026-12-15; ToS sürümü değişmedi. Test: eski cümle yok, madde "mutabakat süresi" der (4 dil). |
| **S4-4** kriter (3) testi HTTP ucundan değil | Düzeltildi (belge) | Kriter 3 satırı "servis düzeyinde SQL Server testi" diyor; HTTP uç testlerinin SQLite'ta koştuğu yazıldı. |
| S4-5 yerel Grafana kabulü yeniden ölçülmedi | Yönetici işi | Dokunulmadı. |
| S4-6 dal CI'ı yeşil değil | Yönetici işi | Dokunulmadı. |

Tur 2 (HEAD `c20b3d85`): ✓ PASS — 6 × S4 öneri.

| Öneri | Karar | Yapılan |
|---|---|---|
| **S4-1** alarm kriteri (5) "✓" ama gürültü azalmadı | Düzeltildi (belge) | Kriter 5 "kısmi": gecikme şartı sağlandı, ikinci ağın ilk para bildirimi hızlandı, mesaj sayısı azalmadı (`PlatformOutageAdminAlertDuplicatesGrafana` sahip kararı bekliyor; `AlertNoiseTelegramVolume` açık). Durum satırı da aynı. Plan kriter metni değişmedi. |
| **S4-2** görüntü 04 eski ipucu metnini gösteriyor | Not | Yeni görüntü alınmadı (yerel yığın gerekir); görüntü listesine eski metin notu yazıldı, yeni metin `ctaHint` testleriyle doğrulandı. |
| **S4-3** 03 §3.5 ipucu cümlesi | Düzeltildi | "çoğu işlemde Skinora teslimi kendisi doğrular" (04 §7.3 ve `ctaHint` ile aynı anlam). |
| **S4-4** `confirm-receipt-copy` zh koruması zayıf | Düzeltildi | zh anahtar ifadesi "结算期" yerine "待结算期" (ana cümlede geçer, bölüm atfında geçmez). Bozma F5 (zh ana cümleden mutabakat süresi çıkarıldı) yeniden yapıldı: test KIRMIZI (1 başarısız / 20), geri alındı, 20/20 yeşil. |
| **S4-5** runbook §P.4 "~6 dk" | Düzeltildi | "~7 dk (tahmin)"; aynı ifade §K.10 satırında da. |
| **S4-6** dal CI'ı | Yönetici işi | Dokunulmadı. |

## Commit & PR

- Dal: `task/T172m-kucuk-isler` (`origin/main` `a622700b`'den).
- Görev tanımı: `5e0ed792`.
- Yapım: `f1c58b25`. Rapor ve durum satırı `907157e5`; Prettier `f6cd4724`.
- Doğrulama tur 1 düzeltmeleri: bir sonraki commit (dalın son commit'i).
- PR: [#410](https://github.com/turkerurganci/Skinora/pull/410). CI'yi yönetici izler.

## Known Limitations / Follow-up

- **Backend sağlık bildirimi ile Grafana alarmının ikilenmesi** (`PlatformOutageAdminAlertDuplicatesGrafana`, yeni ⚪). Kesinti başına 2 mesaj sürüyor. Outbox olayı bandı ve audit'i de beslediği için dokunulmadı; hangi kopyanın kapanacağı sahip kararıdır.
- **Gizli envanterde `partnerinventory` cevabı ölçülmedi** (`PrivateInventoryForcesManualPayout` açık). İtiraz mesajındaki "herkese açık yapın" önerisi bu ölçüme kadar kaldı.
- **Alarm gürültüsü azalmadı** (`AlertNoiseTelegramVolume` açık). Para alarmında "ÇÖZÜLDÜ"den önce yeniden açılan örnek (yeni bir olay olabilir) 5 dk'lık pencerede yeni mesaj üretmez — T172m öncesiyle aynı; §P.4 operatör kuralıyla karşılandı. Pencereyi daraltmak sahip kararıdır.
- **Eski satırlar damgasız kaldı** (bilinçli). `PaymentAddress.CreatedAt` ile sıralayan mutabakat ve ödeme izleme işleri eski satırları yine en başta görür; davranış değişmedi.
- **Kullanım koşulları:** metin değişti (`LEGAL_TEXT_DATE` 2026-12-15), ToS sürümü artırılmadı. Kullanıcıdan yeniden onay istenmez (T168 kararı, T172g'deki gibi).

## Deneme yayınına kurulum (kriter 9, 2026-12-15)

Sahip onayıyla ("kur"), T172m ile T172n birlikte, `c3eff00b` (main).

- **E2E:** main `c3eff00b` run 49443588686 — 12 bacak, 43 passed, 0 failed (T172m'in kendi E2E'si `18cc510e` run 49434271967 de yeşil).
- **Yedek:** `Skinora_FULL_20261215T171817Z_predeploy-t172mn.bak` (verified).
- **Kod:** VPS'e git bundle ile `c3eff00b`; `$TRIAL build skinora-backend skinora-frontend` (17:20–17:27Z).
- **Migration:** backend durduruldu; `20261214201608_T172m_AuditLogEntityIdLength` aralık betiğiyle tek işlemde (`SET XACT_ABORT ON`, geçmiş sayısı kontrolü) uygulandı. Geçmiş 67 → 68, `AuditLogs.EntityId` 50 → 100, 1395 satır korundu, indeks yeniden kuruldu (17:30Z).
- **Yığın:** `up -d --wait --no-build`; `--force-recreate skinora-grafana-provisioning skinora-grafana`; `restart skinora-reverse-proxy` (17:33Z).
- **Kontroller (17:34Z):** 15 sürekli servis Up/healthy; dış adreste `/api/health` `{"status":"healthy"}` ve `/tr` 200; Grafana `/api/v1/provisioning/policies` para rotası `group_by ["..."]`, `group_wait 10s`, `group_interval 5m`, `repeat_interval 4h`; `up{job="skinora-grafana"}` = 1; `grafana_alerting_rule_evaluation_failures_total` = 0; backend günlüğünde ilk 10 dk hata satırı 0.
- **Ölçülen tuzak:** backend durunca `Skinora` veritabanı `is_auto_close_on = 1` olduğu için kapanıyor (DB günlüğü "Starting up database 'Skinora'"). Kurulumdan hemen sonraki yükte (load ~9) ilk `sqlcmd` varsayılan 8 sn giriş süresinde zaman aşımına düştü ("Login timeout expired"), hiçbir şey uygulanmadı; `-l 60` ile yeniden çalıştırıldı ve geçti. `DEPLOY_RUNBOOK` §K.4 komutuna `-l 60` eklendi.
- **Açık:** alarm gürültüsü azalmadı (kriter 5 kısmi, backlog `AlertNoiseTelegramVolume` açık).

## Notlar

- **Çalışma ağacı:** worktree `origin/main`'den temiz açıldı. Ana checkout'taki `sh.exe.stackdump`'a dokunulmadı.
- **Main CI (başlangıç):** son main koşuları yeşil — `49373013884`, `49373013987`, `49204353740`, `49204353668`.
- **Dış varsayımlar:**
  - Alertmanager gruplama kuralları (`'...'` = her etiketle grupla; tik ve tekrar davranışı) Grafana 11.3 belgesine dayanır.
  - `'...'`'nin kabul edildiği yerelde ölçüldü.
  - Aç-kapa / yeniden açılma davranışı ve `resolved_alert_retention` etkisi çalışan bir alarmla ölçülmedi (tahmin).
- **CRLF:** `Docs/plan/11_F9.md` index'te CRLF, korundu. Öteki belgeler çalışma kopyasında CRLF; Edit/Node betikleriyle satır sonu korunarak düzenlendi.
