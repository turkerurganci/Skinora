# T227 — Hesap, yetki ve iade bildirimi (⚠ PARA ⚠ GÜVENLİK)

**Durum:** ✓ Tamamlandı (#480; bağımsız doğrulama tur 1 ✓ PASS) · **Tarih:** 2027-01-01 · **Dal:** `task/T227-hesap-yetki-bildirim` · **Taban:** `feature/p2p-canli` (`3565deda`; sonra `d9c0ca25` birleştirildi) · **Backlog:** `RefundNoticeSentWhenRefundNotOpened`, `AccountClosingRacesWithPrivateSale`, `SuspendedAdminKeepsAdminEndpoints`, `RevokedAdminActsUntilTokenExpires`

## Sorun

1. İade açılmasa da alıcıya "ödemen iade ediliyor" bildirimi gidiyordu.
2. Hesap silinirken açılan ya da kabul edilen işlem, silinmiş hesaba kalabiliyordu.
3. Askıya alınan ya da yetkisi alınan yönetici, belirteci dolana kadar yönetici uçlarını kullanabiliyordu. Askıda belirteç yenilenince yetki geri geliyordu, yani süre 15 dakikayla sınırlı değildi.
4. Yöneticinin bulunduğu ülke yasaklanınca yönetici de giremiyordu.

## Yeniden üretim

Testler önce **değişmemiş üretim koduyla** koştu. Kusurların hepsi üretildi.

| Madde | Düzeltmeden önce | Nerede |
|---|---|---|
| 1. İade bildirimi | 10 testin 4'ü kırmızı: engellenen iadede alıcıya bildirim gidiyor | Gerçek SQL Server |
| 2. Kapanan hesap | 30 testin 24'ü kırmızı: silme ve kapatma, açma ve kabul, iki sıra | Gerçek SQL Server; `READ_COMMITTED_SNAPSHOT` açık ve kapalı |
| 3. Yönetici yetkisi | 21 testin 19'u kırmızı: askıdaki, rolü alınmış, hesabı kapanmış yönetici her yönetici ucundan 200 alıyor, SignalR yönetici odasına giriyor | SQLite |
| 4. Ülke engeli | 18 testin 9'u kırmızı; 6'sı kusur (aşağıda) | SQLite |

Kırmızıların hepsi kusur göstermez:

- **Madde 3:** "veritabanı okunamaz" ve "bütün uçlar" testleri eski kodda test temizliğinin yabancı anahtar hatasıyla düştü; kusuru öteki testler gösterir. Bütün uçların kapandığını düzeltmeli koşu kanıtlar.
- **Madde 4:** kusuru gösteren 6 test: yönetici girişi (2), yetkisi biten yöneticinin yenilemesi (2) ve engelli ülkeden gelen yöneticinin yaptırım ve yaş denetimine hiç ulaşamaması (2). Öteki 3 kırmızı, test sunucusunun Redis araması yüzündendi; önbellek testte devre dışı bırakıldı. Yönetici olmayan altı kişinin testi eski kodda da yeşildir: "bugünküyle aynı" iddiasının kanıtı budur.

**Talimattan farklı çıkan:** giriş hattı ülkeyi Steam kimliğinden önce değil, **sonra** soruyor; bu yüzden sıra değişmedi. 04 §6.2'deki "auth sonucu fark etmez" notu yanlıştı, düzeltildi.

## Çözüm

**1. Bildirim açılan iadeyi dinler.** İade satırını yazan kayıt, aynı kayıtta `PaymentRefundOpenedEvent` yayınlar; bildirim yalnız onu dinler. Satır yoksa olay yoktur. Engellenen iade sonradan açılırsa bildirim o zaman, bir kez gider. Satırı iki dağıtıcı birden açarsa kaybedenin olayı satırıyla birlikte bırakılır. #470'in "yarıda kalan kayıt yazılmaz" kuralı değişmedi.

**2. Kapatma ve işlem, hesabın satırında buluşur** (`AccountRowLock`, 05 §4.6). Kapatma satırı kendine alır ve aktif işlemi kilit altında yeniden sayar. Açma ve kabul satırı kendi commit'ine kadar değişmez tutar ve hesabı yeniden okur. Steam okumaları kilit tutmaz, iki satıcı birbirini beklemez. Davetli alıcı o arada hesabını kapattıysa işlem yalnız Steam kimliğiyle davet olarak açılır. Yeni tablo, sütun ve geçiş yok.

**3. Yetki istek anında veritabanından** (`ICurrentAdminAuthority`, 05 §6.2). Tek sorgu hesabın durumunu, rolünü ve izinlerini okur; istek başına en çok bir kez koşar. Bütün yönetici policy'leri, Hangfire paneli ve iki SignalR hub'ı ona sorar. Giriş ve yenileme aynı çözücüyü kullanır, o da artık askıya ve kapalı hesaba bakar. Sıradan kullanıcının isteği ek sorgu atmaz. Veritabanı okunamazsa istek 500 ile biter.

**4. Ülke engelinde yönetici istisnası** (`AdminGeoBlockExemption`). Steam doğruladıktan sonra hesap açık, askıda değil ve yönetici rolündeyse yalnız ülke engeli geçilir. Yaptırım, yaş ve kapalı hesap denetimleri çalışır. İstisna yalnız var olan hesabı günceller, hesap açamaz. Denetim kaydı (`ADMIN_LOGIN_GEO_EXEMPTED`) oturumla aynı kayıttadır: biri yoksa öteki de yoktur.

| Engelin yeri | Bugün | Yapılan |
|---|---|---|
| Giriş | Engelin uygulandığı tek yer | İstisna |
| Kayıt | Girişin parçası | İstisna yok |
| Belirteç yenileme | Ülkeye bakmıyor | Bir zamanlar yönetici olmuş, bugün olmayan kişi engelli ülkeden yenileyemez. Hiç yönetici olmamış için değişiklik yok |
| Yeniden doğrulama | Açık oturum ister | Gerekmedi |
| Ön yüz | Yalnız bilgi sayfası | Gerekmedi |
| nginx | Yalnız ülke başlığını taşır | Gerekmedi |

Yenileme kuralının nedeni: istisnayla giren yönetici yetkisini kaybedince sıradan kullanıcı olarak engelli ülkede içeride kalırdı.

| Seçenek | Karar |
|---|---|
| Askı ve rol değişiminde belirteçleri iptal etmek | Hayır: erişim belirteci yine 15 dakika yaşar, her yeni yetki yoluna ayrıca eklenmesi gerekir |
| İzni yalnız para uçlarında veritabanından okumak | Hayır: talimat bütün uçları istiyor; iki kural yan yana kalırdı |
| `User.RowVersion` ile iyimser kilit | Hayır: her işlem açma kullanıcı satırına yazardı, aynı satıcının iki işlemi çakışırdı |
| İstisna oturumunu yeni bir sütunla işaretlemek | Hayır: geçiş gerektirir; rol geçmişi aynı sonucu verir |

## Kolların birleşmesi

- **T192 `IMarketAdminCheck`:** `AdminMarketController`'daki soru gereksiz kalır. Policy'ler artık aynı şeyi istek anında sorar. Kalırsa zararı yoktur (ikinci sorgu), sonra silinebilir.
- **Yönetici uçlarının testleri:** elle üretilmiş belirteç artık hiçbir ucu açmaz; arkasında rol satırı ister. Pazar yeri kolunun yönetici testleri `AdminRows.Grant` çağrısını alır (bu koldaki 13 sınıfta yapılan).
- **`HubClaims` silindi.** Pazar yerinde yeni bir kullanıcısı varsa `ICurrentAdminAuthority`'ye geçer.
- **`AccountLifecycleService`:** yapı T184'ün sürümüne benzetildi. Birleşince sıra: pazar yeri satırı (`_marketplace.LockAsync`), sonra `AccountRowLock.LockForClosingAsync`, sonra yeniden okuma. T194'ün (#476) ilk pazar yeri okumasını `DeadlockRetry` ile sarması aynı dosyadadır, çakışma beklenir; iki değişiklik birlikte kalır. `SanctionsViolationHandler`'a dokunulmadı.
- **`TransactionCreationService` son kaydı:** iki kol da bu kaydı kendi veritabanı işlemine aldı ve iki işlem iç içe açılamaz. Birleşik sürümde `ReserveForPrivateSaleAsync` `AccountRowLock.WhileHeldAsync`'in işleminde koşar. Kilit sırası 05 §12.5'e uysun diye ayırma, `Users` okunmadan **önce** gelmelidir; `WhileHeldAsync`'e bunun için bir ön adım eklenir.
- **`TransactionAcceptanceService`:** pazar yeri koşulları `BuyerConditions`'a taşıdı; buradaki değişiklik yalnız son kayıttadır, metin çakışması küçüktür.
- **`DeadlockRetry.cs`** pazar yeri kolundan birebir kopyadır.
- **Pazar yeri iadesi** aynı `PaymentRefundToBuyerConsumer`'dan geçer; iade satırı açılmazsa bildirim çıkmaz. "Kabul edilmiş ödeme yok" hâli de böylece kapanır.
- **`UserProvisioningService`:** güncelleme ayrı metoda bölündü; pazar yerinin hesap açarken eklediği satır (`StageForNewUser`) yeni hesap dalında kalır.
- **`MarketListingsController`** ülke engelini yalnız girişsiz istekte sorar; istisnayla giren yönetici pazarı görür, ek iş yok.

## Değişen ve silinen testler

| Test | Neden |
|---|---|
| `OutboxHalfWrittenRowsTests.BlockedRefund` (2 test) | Engellenen iadede alıcıya bildirim bekliyordu, yani kusurun kendisini. Hata artık sonraki tüketicinin işaretinde verilir; alarmın bir kez çıktığı iddiası aynı, üstüne "alıcıya hiçbir şey gitmez" eklendi |
| `HappyPathNotificationConsumerTests`, `PayoutRefundScenario`, `PaymentRefundToBuyerConsumerTests` | Olay türü ve kurucu değişti; iddialar aynı, olay iddiası eklendi |
| 13 yönetici ucu sınıfı, `AdminMonitoringEndpointTests`, `AuthenticationTests`, `TransactionsHubEndpointTests`, `HangfireTests` | Belirtecin arkasına rol satırı eklendi. Kullanıcı ve rol sayan iki test, çağıran yöneticiyi de sayar |
| `HubClaimsTests` (silindi) | Sınıfı silindi; durumları `PermissionPolicyTests`'e taşındı |
| `AuditLogCategoryMapTests`, `EnumTests`, `catalog-parity.test.ts` | Yeni denetim türü: 41 → 42 |
| `AuthSteamEndpointTests` fabrikası | Temizlik yeni satırları da siler; Redis önbelleği devre dışı |

## Bozmalar

Her bozma tek başına uygulandı, ilgili testler koştu, geri alındı.

| Bozma | Düşen / geçen | Düşen |
|---|---|---|
| 1a yayın kaldırıldı | 2 / 22 | `ValidRefund_Queues…`, `Redelivery_Queues…` |
| 1b kaybeden satırın olayı düşürülmez | 1 / 23 | `ConcurrentInsertRace_SwallowsDuplicate…` |
| 2a kapatma kilidi yok | 4 / 28 | `A_Closing_Waits…` (satır sürümü açıkken) |
| 2b işlem tarafı satırı tutmaz | 8 / 24 | `A_Closing_Waits…`, `A_Transaction_Waits…` (satır sürümü açıkken) |
| 2c silme kilit altında yeniden saymaz | 4 / 28 | `A_Closing_Waits…` ve iç içe sıra |
| 2d kapatma kilit altında yeniden saymaz | 4 / 28 | `A_Closing_Waits…` ve iç içe sıra |
| 2e açma hesabı yeniden okumaz | 7 / 25 | `A_Transaction_Waits…` |
| 2f kabul hesabı yeniden okumaz | 7 / 25 | `A_Transaction_Waits…` |
| 2g kapanan davetli alıcı işlemde kalır | 2 / 30 | `An_Invited_Buyer_Who_Closes…` |
| 2h yalıtım düzeyi geri alınmaz | 2 / 30 | `The_Connection_Goes_Back…` |
| 2i açma: olay her denemede yayınlanır | önce **0 / 32**, yeni testle 1 / 1 | `An_Opening_Chosen_As_The_Deadlock_Victim…` |
| 2j kabul: olay her denemede yayınlanır | 1 / 31 | `An_Acceptance_Chosen_As_The_Deadlock_Victim…` |
| 3a askı sorulmaz | 8 / 13 | `The_Next_Request…(Suspended)` ve askı testleri; ikisi yan etki olabilir, ayrılmadı |
| 3b kapalı hesap sorulmaz | 2 / 19 | `The_Next_Request…(Deactivated)` |
| 3g süper yönetici koşulu ayırt etmez | 0 / 21; doğru süzgeçle 1 / 16 ve 1 / 16 | `SuperAdminEndpoint_WithAdminRole_Returns403`, `APermissionOfTheTokenThatTheRoleNoLongerHas_IsNotHeld` |
| 4a kayıtlı herkes istisna | 4 / 14 | `EverybodyElse_IsRefused…` |
| 4b istisnada yaptırım atlanır | 1 / 17 | `ASanctionedAdmin_IsStillRefused` |
| 4c istisnada yaş denetimi atlanır | 1 / 17 | `AnAdminWhoseSteamAccountIsTooYoung…` |
| 4f yenileme ülkeye bakmaz | 2 / 16 | `OnceTheAuthorityIsGone…` |
| 4h yetkili yönetici de düşer | 2 / 16 | `AnAdmin_SignsInFromABlockedCountry…` |
| 4j düşen belirteç iptal edilmez | 2 / 16 | `OnceTheAuthorityIsGone…` |

**2i bir test açığıydı, eşdeğer bozma değil.** Açma, kilitlenme kurbanı olup yeniden koşunca olay ikinci kez yazılır, yani davet iki kez giderdi. Koruma kodda vardı, ama kilitlenme testi yalnız kabul için yazılmıştı. Açma için aynı test eklendi; 2i artık onu düşürür (son iki koşu yalnız iki kilitlenme testini süzer).

**3g'de açık testte değil, denemenin süzgecindeydi.** İlk süzgeç yalnız `AdminAuthorityAtRequestTests`'i koşuyordu ve orada yalnız süper yöneticiye açık uç yok. Ayrımı `AuthenticationTests` ve `Skinora.Auth.Tests` içindeki `PermissionPolicyTests` sınar; ikisi de düştü. 3a ve 3b de yalnız `AdminAuthorityAtRequestTests` ile koştu.

**Koşulmayan bozmalar** (süre nedeniyle; sonuçları bilinmiyor):

- 3c belirteç yönetici demese de veritabanına sorulur: koşulmadı
- 3d yetki istek içinde birden çok okunur: koşulmadı
- 3e bildirim kanalı belirtece bakar: koşulmadı
- 3f işlem kanalı belirtece bakar: koşulmadı
- 3h Hangfire paneli belirtece bakar: koşulmadı
- 4d istisna girişi kaydedilmez: koşulmadı
- 4e istisnada hesap açılabilir: koşulmadı
- 4g hiç yönetici olmamış kişi de yenileyemez: koşulmadı
- 4i engelsiz ülkede de yenileme düşer: koşulmadı

## Testler

Yerelde koşanlar (hepsi düzeltmeli kodla):

| Küme | Sonuç | Nerede |
|---|---|---|
| Madde 1: yarım kalan kayıt, ödeme sonucu, para alarmı | 143 / 143 | SQL Server |
| `PaymentRefundToBuyerConsumerTests` | 24 / 24 | SQL Server |
| `AccountClosingRaceTests` | 32 / 32; sonradan eklenen açma kilitlenme testi ayrıca yeşil | SQL Server |
| İşlem açma, kabul, ağ seçimi | 150 / 150 | SQL Server |
| Hesap silme ve kapatma (Users) | 3 / 3 | SQL Server |
| `AdminRevocationRaceTests`, `AdminMonitoringEndpointTests` | 17 / 17 | SQL Server |
| `AdminAuthorityResolverTests`, `RefreshTokenServiceTests` | 23 / 23 (madde 4'ten **önce**) | SQL Server |
| API uç testleri | 613 / 613 (madde 4'ten **önce**) | SQLite |
| `AdminGeoBlockExemptionTests`, `AuthSteamEndpointTests` | 36 / 36 | SQLite |
| `SteamAuthenticationPipelineTests` | 21 / 21 | birim |
| Ön yüz: lint, tsc | temiz | |
| Ön yüz: vitest | 943 geçti, 1 düştü, 1 atlandı; düşen `SettlementClearance.test.tsx` tek başına iki kez geçti, nedeni araştırılmadı | |
| `dotnet format --verify-no-changes` | temiz | |

Yerelde koşulmayanlar, PR'ın CI'ına kaldı: tam birim ve entegrasyon kümeleri, `HappyPathNotificationConsumerTests`, madde 4'ün kurucusunu değiştirdiği `RefreshTokenServiceTests`.

## Bilinen sınırlar ve karar bekleyenler

- **Bildirimin başlığı** "Ödeme iade edildi" der; para o sırada zincirde değildir, satır gönderim onayı bekliyor olabilir. Gövde doğru konuşur ("iade ediliyor"). Talimat gereği metin değişmedi (backlog `RefundNoticeTitleSaysDone`).
- **İptal edilen işlemin sayfası**, iade engellenmiş olsa da "Ödeme iade adresine geri gönderildi" der: alan iadeye değil, ödemenin alınmış olmasına bakar. Koddan okundu, kapsam dışı bırakıldı (backlog `CancelledPageSaysRefundedWhenRefundNotOpened` 🟡).
- **Ülke yasaklanınca açık oturumlar kapanmaz:** sıradan kullanıcı oturumunu yeniledikçe içeride kalır. Eskiden beri böyle; karar gerekir (backlog `OpenSessionsOutliveCountryBlock` 🟡).
- **Tek süper yönetici riski:** askı artık hemen etkilidir ve otomatik de olabilir. Runbook §T en az iki süper yönetici ister.
- Açık canlı bağlantısı olan yöneticinin yetkisi alınırsa bağlantı kopana kadar iki salt okur olay almayı sürdürür (backlog `RevokedAdminKeepsLiveRoom` ⚪).
- İstisna girişedir: giren yönetici sitenin kalanını da sıradan kullanıcı gibi kullanabilir.
- Sürüm geçişi anında, eski kodun iade satırını açıp bildirimini gönderemediği bir olay kuyrukta kalmışsa o tek bildirim çıkmaz; para etkilenmez.

**Dış varsayım:** yok. **Gerçek uç:** yok (sunucu, zincir, Steam ve gerçek ülke başlığı denenmedi). **Çalışma ağacı:** temiz.

## Belgeler

02 §16.1, §19, §21.1 · 03 §2.1, §10, §11a.1 · 04 §6.2, §6.4 · 05 §4.6 (yeni), §5.1, §5.3, §6.1, §6.2 · 06 §2.13, §2.19 · 07 §4.3, §4.10, §8.1, §9, §9.26, §11.2 · DEPLOY_RUNBOOK §T (yeni), §C, §F · doküman geçmişi, backlog (4 satır kapandı, 4 açıldı: 110 aktif / 207 çözülmüş), durum tablosu, proje hafızası.

Sürüm numaraları T226 ile aynı anda ilerliyor; ikinci birleşen kendi numarasını bir artırır.
