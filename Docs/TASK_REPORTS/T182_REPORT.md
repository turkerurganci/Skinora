# T182 — Pazar yeri modülü, tabloları, ayarları ve yetkileri (geçiş 3)

**Faz:** F10 | **Durum:** ✓ Tamamlandı (doğrulama tur 1 PASS) | **Tarih:** 2026-12-29

---

## Doğrulama — tur 1: ✓ PASS (2026-12-29)

Bağımsız doğrulama `eabcb079` üstünde yapıldı. 10 kriterin dokuzu ✓, biri (belge kısmı) kabul edilebilir ~; S2 ve S3 yok, bir düşük S1; 31 bozmanın 28'i kırmızı, 2'si yakalanmadı, 1'i eşdeğer; CI `52432179208` yeşil. 200.001 kullanıcıda geçiş 1,7 saniye.

| # | Bulgu | Yapılan |
|---|---|---|
| B1 (S1) | "Aynı denetim açılışta da çalışır" cümlesi koddan fazlasını söylüyordu | 06 §9.7, DEPLOY_RUNBOOK §K.10 ve aşağıdaki Karar 5 düzeltildi; plan T201 ve T207'ye not |
| B2 | Ayar toplamları bayat | 06 §3.17: 129 (veritabanından sayıldı); 07 §9.8: 133 giriş (129 + 4 ortam değişkeni) |
| B3 | Geçiş dosyasının CHECK ve indeksleri sınanmıyordu | `The_Migration_Builds_The_Same_Checks_And_Indexes_As_The_Model`; iki bozma da kırmızı (K1, K2) |
| B4 (⚠ PARA) | Siparişte eksi fiyat kabul ediliyordu; tutulmayan kuralların listesi eksikti | Aynı geçişe `Price > 0` ve `CommissionAmount >= 0` eklendi (ilanda `Price > 0` zaten vardı). Tam liste Karar 2'de ve 06 §9.6'da; plan T190, T192, T193, T194, T201'e işaret |
| B5 | E2E ve tur hazırlığı kullanıcı silerken takılabilirdi | `e2e/src/db.ts` ve `e2e/tour/setup.tour.ts` önce `MarketplaceAccounts` satırını siler. Tür denetimi ve lint yeşil; E2E koşulmadı |
| B6 | Küçük notlar | Planda "beş dosya" → sekiz; bağlı iki ayarın aynı anda değişmesi backlog `LinkedSettingsSavedAtOnce` ⚪. Ayar etiketleri T214'te |
| — | T172t zaman aşımı testinin nedeni | Test düzeltildi, backlog `LostAnswerTestTimingUnderLoad` kapandı |

**Main ile birleştirme.** `origin/main` `7019a4aa` (T178) dala birleştirildi. Çakışma yalnız sekiz belge ve hafıza dosyasındaydı; 05 v3.77, 07 v4.54 oldu. `has-pending-model-changes` birleşmeden ve yeni CHECK'lerden sonra temiz.

**Kapanış bozmaları:**

| # | Bozma | Sonuç |
|---|---|---|
| K1 | Geçişte toplam CHECK'i yok | kırmızı |
| K2 | Geçişte onay bekleyen sipariş indeksi tekil değil | kırmızı |
| K3 | Geçişte sipariş fiyatı CHECK'i yok | kırmızı |
| K4 | Modelde sipariş fiyatı CHECK'i yok | 2 / 44 kırmızı |
| K5 | Modelde komisyon CHECK'i yok | 1 / 44 kırmızı |
| K6 | Bağlantıya 1,5 saniye gecikme: eski T172t testi / yeni test | kırmızı / yeşil |

**Kapanış testleri:**

| Koşu (LocalDB, main birleştikten sonra) | Sonuç |
|---|---|
| Birim, bütün çözüm (CI süzgeci) | 3633/3633 |
| `Skinora.Marketplace.Tests` | 101/101 |
| `Skinora.Platform.Tests` (ayarlar) | 322/322 |
| `Skinora.API.Tests`: geçiş, ayar ve Steam girişi testleri | 121/121 |
| E2E klasörü: `tsc`, `prettier`, `eslint` | temiz |

## Yapılan İşler

- **Modül.** `Skinora.Marketplace` kuruldu; hiçbir modül ona başvurmaz, yalnız birleştirici `Skinora.API` görür. Servis kaydı beş dosyada (hesap, ilan, sipariş, ödeme, yönetim), uçlar beş boş sınıftadır.
- **Tablolar.** 06 §9.3'ün sekiz tablosu, §9.6'nın kısıt ve indeksleri, `Notification.MarketplaceOrderId`.
- **Kullanıcı satırı.** Yeni kullanıcıda `MarketplaceAccount`, kullanıcıyla aynı `SaveChanges`'te açılır (port: `IMarketplaceAccountProvisioner`). Satır eksikse `IMarketplaceAccounts.EnsureAsync` açar; iki eşzamanlı istek hata vermez.
- **Ayarlar.** 44 ayar tek tabloda (`MarketplaceSettings`): seed, S17 kataloğu ve sınırlar oradan okunur. `marketplace.enabled` T207'ye kadar açılamaz.
- **Yetkiler ve denetim.** `VIEW_MARKET`, `MANAGE_MARKET`; yedi `AuditAction`; ön yüz listeleri ve dört dilde etiketleri.
- İlan, sipariş ve ödeme akışı yazılmadı.

## Geçiş

`20261229003338_T182_MarketplaceCore`: sekiz tablo, bildirimde bir kolon, 44 ayar, iki ağ satırı. Var olan her kullanıcıya (silinmiş ve SYSTEM dahil) bir satır yazar; `PublicId` `NEWID()`, `CompletedSaleCount` satıcı olduğu `COMPLETED` işlemlerin sayısı (soft delete edilmiş işlem hariç).

`Down`: ilan, sipariş, inceleme, satıcı olayı ya da `MarketplaceOrderId`'si dolu bildirim varsa hiçbir şey silmeden durur (`THROW 50182`).

**Prova.** Dolu veritabanında Up, Down, Up: `MarketplaceCoreMigrationRehearsalTests`. Yinelenebilir betik `sqlcmd` ile boş veritabanında yukarı 2, aşağı 2, yeniden yukarı: hatasız. `has-pending-model-changes` temiz. Büyük tabloda süre doğrulamada ölçüldü: 200.001 kullanıcıda 1,7 saniye.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Modül ve bağımlılık yönü | ✓ | `ModuleBoundaryTests` (2) |
| 2 | Tablolar, kısıtlar, `MarketplaceOrderId`; her CHECK ve tekillik için reddeden test | ✓ | `MarketplaceSchemaTests` (87; NULL'lu hâller dahil). `Every_Check_Is_Tested` ve `Every_Unique_Index_Is_Tested` testi olmayan kısıtta kırmızı olur |
| 3 | Var olan kullanıcılara satır; rastgele `PublicId`; satış sayısı | ✓ | `Up_Down_Up_Keeps_Every_Row_And_Opens_A_Row_For_Every_User` |
| 4 | Yeni kullanıcıyla aynı işlemde; eksikse oluşturma; O2 | ✓ | `A_New_User_And_The_Marketplace_Row_Are_One_Save`, `Two_First_Requests_At_Once_Open_One_Row`, `Losing_The_Race_Is_Not_An_Error`, `The_Real_Container_Wires_The_Marketplace_Into_Sign_Up` |
| 5 | 44 ayar, varsayılan ve sınırlar | ✓ | `MarketplaceSettingsTests` (58), `SeedDataTests` |
| 6 | Yetkiler, denetim eylemleri, belgeler, ön yüz | ✓ | 04 §8.8, 07 §9 ve §9.11; eşlik testleri 50/50 |
| 7 | Port varsayılanı ve isteğe bağlı parametre | ✓ | `NoMarketplaceAccountProvisioner`; `Without_The_Port_Only_The_User_Is_Written`. Yalnız bu görevin satırının (05 §12.2 satır 28) portu açıldı |
| 8 | Kayıt ve uçlar alan başına ayrı dosyada | ✓ | Beş `*Registration.cs`, beş `*Market*Controller.cs` |
| 9 | `marketplace.enabled` kilidi | ✓ | `UpdateSetting_MarketplaceEnabled_CannotBeTurnedOn_YetIsListed`, `The_Marketplace_Cannot_Be_Opened_Before_T207` |
| 10 | O1, O3, O4, O7 | ✓ | "Değişen mevcut testler"; 04, 05, 06, 07, 09, runbook güncellendi; yeni kod log yazmaz |

## Test Sonuçları

| Tür | Sonuç |
|---|---|
| Birim (CI "3. Unit test" süzgeci, bütün çözüm) | 3630/3631; düşen bir test tek başına ve kendi projesinde yeşil, aşağıda |
| `Skinora.API.Tests` tamamı, LocalDB | ✓ 2081/2081 |
| `Skinora.Marketplace.Tests` tamamı | ✓ 96/96 |
| Öteki entegrasyon (Notifications 100, Fraud 82, Platform 77, Disputes 62, Auth 41, Admin 22, Shared 21, Payments 6) | ✓ 411/411 |
| Ön yüz | `tsc`, `eslint` temiz; vitest 943/944, düşen bir test tek başına yeşil |

**İlk koşuda düşenler:**

- `AuthSteamEndpointTests` (17): **gerçek etki.** Testin temizliği kullanıcıları siliyor, yeni satır kullanıcıyı tutuyordu. Temizliğe bir satır eklendi.
- API'de altı test (`AdminDisputeServiceTests`, `OrphanNotificationRetentionCleanupJobTests`, `ProcessedNonceCleanupJobTests`, `MultiAccountRetroScanJobTests`, `NetworkQueueIsolationTests`, `OutboundApprovalTests`): LocalDB zaman aşımı ("Execution Timeout Expired" / "Connection Timeout Expired ... post-login phase"). O koşu bitmeden kapatıldı; tam yeniden koşuda yeşil.
- `T172t_An_Answer_Lost_After_The_Request_Arrived_Proves_Nothing(TimedOut)`: bütün çözüm birlikte koşunca iki kez düştü, tek başına 4/4 ve kendi projesinde 1314/1314. 1 saniyelik istemci süresine bağlı; hata metni alınamadı. Bu görev o koda dokunmadı. Nedeni doğrulamada ölçüldü, kapanışta düzeltildi (backlog `LostAnswerTestTimingUnderLoad`).
- Ön yüzde `SettlementClearance.test.tsx`'in bir testi: tek başına 57/57.

Yerelde koşulmayan: `Skinora.Transactions.Tests` entegrasyonu (kodunda yalnız bir yardımcının görünürlüğü değişti) ve Docker isteyenler; CI'da koşar.

## Bozma tablosu

Her bozma tek tek uygulandı, ilgili test koşuldu, dosya geri alındı. 35 bozmanın 35'i kırmızı.

| # | Bozma | Kırmızı / koşulan |
|---|---|---|
| M1 | Eşzamanlı ilk istek yakalanmıyor | 2 / 7 |
| M2 | Başka bir tekillik ihlali yutuluyor | 1 / 7 |
| M3, M4 | Eksik satırda: bütün durumlar / alımlar sayılıyor | 1 / 7, 1 / 7 |
| M5 | Çağıranın bağlamı kullanılıyor | 1 / 7 |
| M6 | Satır çağıranın bağlamına eklenmiyor | 1 / 7 |
| M7 | Kapanmamış ilanda kapanış nedeni olabiliyor | 3 / 87 |
| M8 | `RESERVED` ilanın bitişi boş olabiliyor | 1 / 25 |
| M9 | Yönetici kapanışında yönetici boş olabiliyor | 2 / 25 |
| M10, M11, M12 | CHECK'te `CloseReason IS NOT NULL` yok (kısıtlı taraf, engel ayrıntısı, gerekçe) | 1 / 39 (üçü de) |
| M13 | Onay bekleyen siparişte takas bağlantısı boş | 1 / 39 |
| M14 | Toplamda ağ ücreti yok | 39 / 39 |
| M15 | Dondurma alanları yarım | 1 / 39 |
| M16 | Kararın yöneticisi boş | 2 / 11 |
| M17, M18 | Tekillik süzgeci yanlış (açık ilan, satıcı incelemesi) | 1 / 1, 1 / 1 |
| M19 | Başka bir modül pazar yerine başvuruyor | 1 / 2 |
| M20 | Açma kilidi yok | 4 / 58 |
| M21, M22 | Bağlı ayar sınırı: eşitlik kabul / hiç bakılmıyor | 1 / 58, 8 / 58 |
| M23 | TRON tavansız açılıyor | 1 / 58 |
| M24 | Pazar yeri açıkken fiyat kaynağı kapanıyor | 1 / 58 |
| M25 | Ondalık sınırın ucu kabul | 4 / 58 |
| M26 | Yeni kullanıcıda satır açılmıyor | 1 / 8 |
| M27, M28, M29 | Geçiş: bütün durumlar / alımlar / silinmiş işlemler sayılıyor | 1 / 8 (üçü de) |
| M30 | Geçiş silinmiş kullanıcıya satır açmıyor | 1 / 8 |
| M31–M35 | `Down` ilanı / siparişi / incelemeyi / olayı / bildirimi görmüyor | 1 / 8 (beşi de) |

## Değişen mevcut testler (O1)

P2P davranışının beklentisi değişmedi, 02 §24.1 istisnası kullanılmadı.

- **Sayı sabitleyenler:** `EnumTests` (denetim eylemi 43, enum 46), `SeedDataTests` (129), `AuditLogCategoryMapTests`, `AdminRolesEndpointTests` (15 yetki), `NetworkFeePolicyMigrationRehearsalTests` (129 ayar), `catalog-parity.test.ts` (43). Dördüncü ve beşinci 05 §12.2'nin izin listesinde yoktu; listeye eklendi.
- **Yalnız hazırlık:** `AuthSteamEndpointTests.ResetFakes` (yeni satırı da siler); modül kaydı için `TestAssemblyModuleInitializer`, `InitialMigrationTests`, `NetworkDimensionTestSupport`.
- **Yeni test eklenen:** `AdminSettingsEndpointTests` (2).
- **Yalnız zamanlama (kapanış):** `HttpBlockchainTransferClientTests`'in soket yardımcısı; istek ulaşmadan biten denemeyi yineler, beklentiler aynı.

## Kararlar ve emin olunmayanlar

1. **`Down` kuralı.** 06 §9.12 3. adım için kural yazmıyordu; durmak seçildi ve belgeye yazıldı.
2. **CHECK'ler §9.6'daki kadardır.** Veritabanının tutmadığı kurallar (tam liste; 06 §9.6'da görevleriyle):
   - Her tabloda: durum, neden, ağ ve tür metninin listeden olması; zorunlu metnin boş olmaması.
   - İlan: incelemedeyken bitişin boş olması (T190); `PendingCloseReason`'ın yalnız `RESERVED`'da ve iki değerden biri olması (T192).
   - İnceleme: `HIGH_VOLUME`'un yalnız satıcı incelemesinde olması, tanımsız bayrak olmaması (T192).
   - Sipariş: komisyon oranı ve ağ ücretinin eksi olmaması, komisyonun orandan hesaplanması, satıcı ve eşyanın ilanınkiyle aynı olması (⚠ PARA, T193); dondurma nedeninin iki değerden biri olması (T194); `PayoutQueuedAt`'in yalnız dönüşmüş siparişte dolması (⚠ PARA, T201).
   - Satıcı olayı: dönem kimliğinin yalnız iki dönemli türde ve orada mutlaka dolu olması (T194).
3. **"Dolu" = NOT NULL.** Boş metin kabul edilir (ör. boş gerekçe).
4. **Eksik satır ayrı bağlantıda açılır.** Çağıran `Users`'a yazmadan önce çağırmalı, yoksa iki bağlantı birbirini bekler. T184 bunu kilitten önce çağırmalı.
5. **Açılış yalnız çelişkili ayarı yakalar.** Biri veritabanında elle `marketplace.enabled = true` yaparsa backend, fiyat kaynağı kapalıysa başlamaz, açıksa **başlar**. Tek ayarın sınırına ve kilide yalnız yönetici ucunda bakılır. Runbook §K.10 ve 06 §9.7'de yazılı; değeri okuyan görevler sınırı kendisi uygular.
6. **Ödeme yönetimi uçları** (`AdminMarketPaymentsController`) sınıf düzeyinde yalnız yönetici ister; her uç kendi yetkisini ayrıca yazmalı (07 §13.8). T201 ve T204'te bakılmalı.
7. **Satış sayısı** silinmiş (soft delete) işlemi saymaz; belge bunu söylemiyor.

## Gerçek Uç
- Gerçek uç: yok.

## Altyapı Değişiklikleri
- Geçiş: bir. `Dockerfile`'a yeni proje eklendi. Ortam değişkeni ve yeni paket: yok. Kurulum notu: DEPLOY_RUNBOOK §K.10.

## Commit & PR
- Dal: `task/T182-pazar-yeri-modulu`; taban `origin/main` `7da8ae1b` (T181 birleştikten sonra `de775768`'den taşındı, çakışma yok)
- PR: #438
- CI: yönetici izler

## Known Limitations / Follow-up
1. T179 da geçiş ekler: ikinci birleşenin model görüntüsü yeniden üretilir.
2. Hesap silmede `MarketplaceAccount`'un anonimleşmesi T184'te, saklama süresi işi sonraki görevlerdedir. Bugün satırda kişisel veri yok.

## Notlar
- Working tree: başlangıçta temiz (`C:\projects\Escrow-T182`, `de775768`); sonda temiz.
- Main CI (Adım 0): `52407827439` (CI, `6280bdda`) success, `52407827450` (Docker) success, `52402233944` (E2E, `bdeba19c`) success. Taşımadan sonra: `52420293777` (CI, `7da8ae1b`) success, `52420293739` (Docker) success.
- Dış varsayım: yok.
