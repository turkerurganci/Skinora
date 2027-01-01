# Skinora — Data Model

**Versiyon: v6.77** | **Bağımlılıklar:** `02_PRODUCT_REQUIREMENTS.md`, `03_USER_FLOWS.md`, `05_TECHNICAL_ARCHITECTURE.md`, `09_CODING_GUIDELINES.md`, `10_MVP_SCOPE.md` | **Son güncelleme:** 2027-01-01 — T194: §9.6 iki kural kodda; §9.10 alıcı yasağından önceki kapanışlar sayılmaz. Şema değişmedi. · Değişiklik geçmişi: [DOC_CHANGELOG.md](DOC_CHANGELOG.md#06_data_modelmd)

> **v6.0 (T115, 2026-08-08):** P2P geçişi — item custody kaldırıldı, `TransactionStatus` yeniden tanımlandı, teslimat doğrulama alanları eklendi, `TradeOffer`/`PlatformSteamBot`/`BotRecoveryItem` entity'leri kaldırıldı.

---

## 1. Genel Bakış

Bu doküman, Skinora platformundaki tüm veri yapılarını tanımlar. Entity'ler, field'lar, ilişkiler, enum'lar ve indeks stratejisi dahildir. Tüm tanımlar ürün gereksinimlerinden (02), kullanıcı akışlarından (03) ve teknik mimariden (05) türetilmiştir.

### 1.1 Entity Envanteri

| # | Grup | Entity | Sorumluluk |
|---|------|--------|------------|
| 1 | Kullanıcı & Kimlik | **User** | Kullanıcı profili, Steam kimliği, cüzdan adresleri, itibar |
| 2 | | **UserLoginLog** | IP / cihaz parmak izi kaydı (çoklu hesap tespiti) |
| 3 | | **RefreshToken** | JWT refresh token, session yönetimi |
| 4 | | **UserNotificationPreference** | Bildirim kanalı tercihleri ve hesap bağlantıları |
| 5 | İşlem | **Transaction** | İşlem yaşam döngüsü — item, fiyat, durum, taraflar, timeout |
| 6 | | **TransactionHistory** | Her state geçişinin audit kaydı |
| 7 | Ödeme & Blockchain | **PaymentAddress** | İşlem başına üretilen benzersiz blockchain adresi |
| 8 | | **BlockchainTransaction** | Gelen/giden tüm blockchain transferleri |
| 9 | Steam Entegrasyonu | ~~TradeOffer~~ | v3.0'da kaldırıldı — platform trade offer göndermez (§3.9) |
| 10 | | ~~PlatformSteamBot~~ | v3.0'da kaldırıldı — platform Steam hesabı işletmez (§3.10) |
| 10a | | ~~BotRecoveryItem~~ | v3.0'da kaldırıldı — mahsur kalabilecek item yok (§3.10a) |
| 11 | Güven & Güvenlik | **Dispute** | İtiraz kaydı, otomatik çözüm, eskalasyon |
| 12 | | **FraudFlag** | Fraud tespiti, admin inceleme |
| 13 | Bildirim | **Notification** | Platform içi bildirimler |
| 14 | Admin & Ayarlar | **AdminRole** | Admin rol tanımları |
| 15 | | **AdminRolePermission** | Rol başına yetki atamaları |
| 16 | | **AdminUserRole** | Kullanıcı-rol eşlemesi |
| 17 | | **SystemSetting** | Admin tarafından yönetilen parametreler |
| 18 | Altyapı | **OutboxMessage** | Event outbox — kayıp garantisi |
| 19 | | **ProcessedEvent** | Consumer idempotency takibi |
| 20 | | **ExternalIdempotencyRecord** | Dış servis (sidecar/blockchain) receiver-side idempotency (05 §5.1) |
| 21 | | **SystemHeartbeat** | Platform uptime takibi — outage window hesaplaması (05 §4.4) |
| 22 | Finans | **ColdWalletTransfer** | Hot→cold wallet transfer ledger kaydı (05 §3.3) |
| 23 | Audit | **AuditLog** | Fon hareketleri, admin aksiyonları, güvenlik olayları — kalıcı audit trail |
| 24 | Ödeme & Blockchain | **SellerPayoutIssue** | Satıcı payout sorun bildirimi ve çözüm takibi (02 §10.3) |
| 25 | Bildirim | **NotificationDelivery** | Dış kanal bildirim teslimat kaydı (email, Telegram, Discord) |
| 26 | Fraud | **ItemPriceCache** | Steam Market `priceoverview` fiyat sonuçlarının on-demand cache'i — fraud fiyat sapma kontrolü için (08 §7.3) |
| 27 | Kullanıcı & Kimlik | **UserWalletAddress** *(T146 — §1.4, §3.1a)* | Kullanıcının ağ başına ödeme ve iade adresi |
| 28 | İşlem | **TransactionNetworkOption** *(T147 — §1.4, §3.5b)* | İlanın kabul ettiği ağlar ve her ağ için satıcı ödeme adresi snapshot'ı |
| 29 | Finans | **OutboundRowClosure** *(T157 — §3.8b; T172a TRON)* | Giden satırı zincirdeki hash'le kapatma önerisi ve iki aşamalı onayı (⚠ PARA — para göndermez, satırı bağlar) |
| 29a | Finans | **OutboundRowRetry** *(T179 — §3.8c)* | Başarısız giden satırı yeniden gönderime açma önerisi, kanıtı ve iki aşamalı onayı (⚠ PARA — satırı yeniden kuyruğa alır) |
| 30 | Kullanıcı & Kimlik | **LoginRejection** *(T172s — §3.27)* | Reddedilen giriş denemesi ve nedeni |
| 31 | İzleme | **Visit** *(T172s — §3.28)* | Bir tarayıcının siteye bir ziyareti: başı, sonu, süresi |
| 32 | İzleme | **VisitEvent** *(T172s — §3.29)* | Ziyaretin adımı: sayfa, kullanılan düğme, görülen hata |
| 33 | Pazar yeri | **MarketplaceAccount** *(T182 — §3.30)* | Kullanıcının pazar yeri durumu, herkese açık rastgele kimliği ve kilit satırı |
| 34 |  | **MarketplaceProduct** *(T182 — §3.31)* | Aynı Steam pazar adını taşıyan eşyaların ortak kaydı ve Steam fiyatı |
| 35 |  | **MarketplaceListing** *(T182 — §3.32)* | İlan |
| 36 |  | **MarketplaceListingNetwork** *(T182 — §3.32a)* | İlanın kabul ettiği ağlar |
| 37 |  | **MarketplaceOrder** *(T182 — §3.33)* | Sipariş: satıcı onayına kadar tek kayıt, sonrasında `Transaction`'ın pazar yeri eki |
| 38 |  | **MarketplaceNetworkState** *(T182 — §3.34)* | Ağ başına sipariş kapısı ve ödeme payının kilit satırı |
| 39 |  | **MarketplaceReview** *(T182 — §3.35)* | İlan ya da satıcı incelemesi |
| 40 |  | **MarketplaceSellerFault** *(T182 — §3.36)* | Satış yasağı sayacının olayları |

> **Pazar yeri (hedef):** tablolar T182 ile geldi (33–40), ilanı T190, siparişi T193 yazar, onaydan önce T194 kapatır; onay ve sonrası henüz yok. Bekleyen alanlar ve bildirim türleri §9'dadır.

### 1.2 İlişki Diyagramı

```
User ─┬── 1:N ──→ Transaction (as Seller)
      ├── 1:N ──→ Transaction (as Buyer)
      ├── 1:N ──→ UserLoginLog
      ├── 1:N ──→ RefreshToken
      ├── 1:N ──→ UserNotificationPreference
      ├── 1:N ──→ Notification
      ├── 1:1 ──→ MarketplaceAccount (T182)
      ├── 1:N ──→ MarketplaceListing, MarketplaceReview, MarketplaceSellerFault (as Seller; T182)
      ├── 1:N ──→ MarketplaceOrder (as Seller / as Buyer; T182)
      └── N:M ──→ AdminRole (via AdminUserRole)

Transaction ─┬── 1:1 ──→ PaymentAddress
             ├── 1:N ──→ BlockchainTransaction
             ├── 1:N ──→ TransactionHistory
             ├── 1:N ──→ Dispute
             ├── 1:N ──→ FraudFlag
             ├── 1:N ──→ Notification
             ├── 1:N ──→ SellerPayoutIssue

Notification ─── 1:N ──→ NotificationDelivery

AdminRole ─── 1:N ──→ AdminRolePermission

User ─── 1:N ──→ AuditLog (as Actor)
User ─── 1:N ──→ AuditLog (as Subject, opsiyonel)
```

> **Zaman damgaları (T172m, backlog `CreatedAtNotStampedOnNonAuditable`):** `AppDbContext.SaveChanges` `IAuditableEntity` varlıklarına ek olarak artık **her** varlığın `CreatedAt`/`UpdatedAt`'ini de damgalar: yeni satırda alan boşsa (`0001-01-01`) kaydetme anı yazılır, çağıranın verdiği değer korunur; `BaseEntity` değişince `UpdatedAt` tazelenir. Önceden `IAuditableEntity` olmayanlar (`PaymentAddress`, `SanctionedAddress`, `ItemPriceCache` …) `0001-01-01` ile kaydediliyordu. **Eski satırlar geriye doldurulmaz** (uydurma tarih yazılmaz); onları gösteren uç (yaptırım listesi, 07 §9.23) bilinmeyen tarihi `null` döndürür. `PaymentAddress.CreatedAt` ile sıralayan işler (mutabakat, ödeme izleme işi) eski satırları yine en başta görür — davranış değişmedi.

### 1.3 Silme Stratejisi

Tüm entity'ler silme davranışına göre üç kategoriye ayrılır:

| Kategori | Davranış | Entity'ler |
|----------|----------|-----------|
| **Soft Delete (Kalıcı)** | `IsDeleted` + `DeletedAt` field'ları. Kayıt silinmez, işaretlenir. Canlı tabloda kalıcı olarak kalır. | User, UserNotificationPreference, UserLoginLog, AdminRole, AdminRolePermission, AdminUserRole, RefreshToken, FraudFlag (ACCOUNT_LEVEL) |
| **Mutable Catalog (Delete Yasak)** | Seed ile oluşturulur, admin tarafından value güncellenebilir. Silme (soft veya hard) tanımlı değildir — seed contract ile startup fail-fast buna bağımlıdır. Key seti yalnızca migration ile değişir. | SystemSetting |
| **Soft Delete (Arşivlenebilir)** | Aynı mekanizma, ama transaction archive set ile birlikte archive tabloya taşınabilir (§8.8). Arşivleme öncesi ve sonrası soft delete semantiği geçerlidir. | Transaction, PaymentAddress, Dispute, FraudFlag (TRANSACTION_PRE_CREATE), Notification (TransactionId NOT NULL) |
| **Append-Only (Arşivlenebilir)** | INSERT sonrası güncellenmez. Gerçek immutable — her satır oluşturulduğu haliyle kalır. DELETE tanımlı değil. Transaction archive set ile birlikte archive tabloya taşınabilir (§8.8). | TransactionHistory |
| **Workflow Record (Arşivlenebilir)** | DELETE tanımlı değil, ama yaşam döngüsü boyunca state/status güncellemesi alır (ör: Status, RetryCount, ConfirmationCount). Terminal state'e ulaştıktan sonra fiilen frozen olur. Transaction archive set ile birlikte archive tabloya taşınabilir (§8.8). | BlockchainTransaction, SellerPayoutIssue, NotificationDelivery |
| **Append-Only (Kalıcı)** | INSERT sonrası güncellenmez. Gerçek immutable. DELETE tanımlı değil. Arşivleme kapsamı dışında — süresiz olarak canlı tabloda kalır. | AuditLog, ColdWalletTransfer |
| **Retention-Based** | İşlendikten sonra belirli süre saklanır, sonra toplu temizlenir. Infrastructure verileri. | OutboxMessage, ProcessedEvent, ExternalIdempotencyRecord |
| **Singleton** | Tek satır, güncellenir, silinmez. | SystemHeartbeat |
| **Kullanıcı verisi (değiştirilebilir, hesapla silinir)** *(T146)* | Satır yerinde güncellenir; soft delete yok. Hesap silindiğinde (§6.2) kişisel veri olarak **silinir** — işlem snapshot'ları ve append-only `WalletAddressHistory` audit izini taşır (öneriyle kaydedildi — ⚠) | UserWalletAddress |
| **Pazar yeri — kalıcı** *(T182)* | Güncellenir, soft delete yok, silinmez. Hesap silinince `MarketplaceAccount` anonimleşir (§9.11; T184) | MarketplaceAccount, MarketplaceProduct, MarketplaceReview, MarketplaceNetworkState (ağ başına tek satır, seed) |
| **Pazar yeri — saklama süreli** *(T182)* | Soft delete yok; süresi dolan satır toplu silinir (§9.11; silen iş henüz yok). `ADMIN_REMOVED` ilan ve dönüşen sipariş ile ilanı kalıcıdır | MarketplaceListing + MarketplaceListingNetwork, MarketplaceOrder, MarketplaceSellerFault |

> **EF Core Global Query Filter:** Soft delete entity'leri için `HasQueryFilter(e => !e.IsDeleted)` kullanılır. Tüm sorgulara otomatik uygulanır, gerektiğinde `IgnoreQueryFilters()` ile bypass edilir.
>
> **Operasyonel kullanıcı predicate'i:** User tablosunda gerçek son kullanıcılar dışında sentinel (SYSTEM) ve deaktif/silinen kayıtlar bulunur. Sorgu tiplerine göre standart predicate'ler:
>
> | Sorgu tipi | Predicate | Açıklama |
> |-----------|-----------|----------|
> | User-facing listeler, seçiciler, metrikler | `WHERE IsDeleted = 0 AND IsDeactivated = 0` | Gerçek, aktif kullanıcılar. SYSTEM sentinel ve deaktif hesaplar dışlanır |
> | Tarihsel/audit sorgular (transaction detay, audit trail, dispute) | `IgnoreQueryFilters()` + tüm User kayıtları dahil | FK referansları çözümlenir. Silinen kullanıcı `SteamDisplayName = "Deleted User"` olarak görünür |
> | Admin kullanıcı yönetimi | `WHERE IsDeleted = 0` (IsDeactivated dahil görünür) | Admin deaktif hesapları görebilir ve yönetebilir |
>
> **Not:** Global query filter yalnızca `IsDeleted` kontrol eder. `IsDeactivated` kontrolü operasyonel sorgularda ayrıca uygulanmalıdır — bu, repository/query standardı olarak tüm user-facing endpoint'lerde zorunludur.
>
> **Soft delete + retention lifecycle:** Soft delete entity'lerinden bazıları ek olarak retention-based hard purge'a tabidir. İki aşamalı yaşam döngüsü:
> 1. **Operasyonel silme:** `IsDeleted = true`, `DeletedAt = NOW` — kayıt sorgulardan gizlenir ama DB'de kalır.
> 2. **Hard purge:** Retention süresi dolduktan sonra toplu hard delete ile kalıcı olarak silinir.
>
> | Entity | Retention sonrası hard purge | Süre |
> |--------|----------------------------|------|
> | UserLoginLog | Evet | 1 yıl (§6.1) |
> | LoginRejection *(T172s; soft delete yok)* | Evet | UserLoginLog ile aynı ayar ve aynı iş (§6.1) |
> | Visit + VisitEvent *(T172s; soft delete yok)* | Evet | 180 gün (§6.1) — adımlar ziyaretle birlikte |
> | RefreshToken | Evet | Süresi dolan + revoke edilenler periyodik temizlenir |
> | Notification (TransactionId NOT NULL) | Arşivleme | Transaction arşivlendiğinde bağlı bildirimler de archive set ile taşınır (§8.4) |
> | Notification (TransactionId = NULL) | Evet | Bağımsız bildirimler için ayrı retention (ör: 1 yıl, §6.1) |
> | Soft Delete (Arşivlenebilir) entity'ler | Arşivleme | Transaction archive set ile birlikte archive tabloya taşınır (§8.8) |
> | Soft Delete (Kalıcı) entity'ler | Hayır — soft delete kalıcıdır (UserLoginLog ve RefreshToken hariç — yukarıda ayrıca tanımlı) | — |
> | Mutable Catalog entity'ler (SystemSetting) | Hayır — silme tanımlı değil, key seti migration ile yönetilir | — |

### 1.4 Ağ Boyutu — F8 Hedef Modeli (11 §F8; T141)

F8 Ethereum'u ekler (11 §F8 K1). Bu bölüm hedef modeli tanımlar; §3'teki entity tabloları **bugünkü** şemayı anlatır ve henüz uygulanmamış değişiklikleri "F8 hedefi" notlarıyla bu bölüme bağlar. **T145 uygulandı (2026-10-18):** ağ alanları, ağı içeren tekillik anahtarları, kanonik adres biçimi, ağ başına yaptırım listesi ve adres geçmişi, ağa duyarlı onay CHECK'leri — tek forward migration `T145_NetworkDimension`, mevcut satırlar `Network = TRON`. **T146 uygulandı (2026-10-18):** ağ başına kullanıcı adresleri (`UserWalletAddress`, §3.1a) — tek forward migration `T146_UserWalletAddresses`, mevcut profil adresleri `Network = TRON` satırı. **T147 uygulandı (2026-10-18):** ilanın kabul ettiği ağlar (`TransactionNetworkOption`, §3.5b), alıcının ağ seçimi, kabulde depozit adresinin seçilen ağda ayrılması, K9 iade yönlendirmesi ve `CK_Transactions_Network_Accepted` — tek forward migration `T147_TransactionNetworkOptions`, mevcut her işlem kendi ağında (TRON) bir seçenek satırı. Kalan: T149 (ağ ücreti).

| Konu | Hedef | Görev |
|---|---|---|
| **Enum** | `BlockchainNetwork` (§2.25): `TRON`, `ETHEREUM`. `TRON` ilk değerdir (CLR varsayılanı) — sıralama değiştirilmez | T145 ✓ |
| **`Network` alanı** (int, NOT NULL, enum) | `PaymentAddress`, `BlockchainTransaction`, `ColdWalletTransfer`, `SellerPayoutIssue`. `Transaction.Network` **NULL**'dır ve alıcı kabul ederken seçtiği ağla dolar; kabulden sonra değişmez. Bir işlemin `PaymentAddress`'i, bütün `BlockchainTransaction` satırları ve `SellerPayoutIssue`'su işlemin ağını taşır (aynı ağ kuralı, 11 §F8 K3). **Uygulandı (T145):** kolon bütün enum'lar gibi enum adını saklar (`nvarchar(20)`: `'TRON'` / `'ETHEREUM'`); NOT NULL kolonlarda veritabanı DEFAULT'u yoktur — ağsız satır yazılamaz. `WalletAddressHistory` de `Network` taşır. Mevcut satırlar `TRON`; `Transaction.Network` yalnız kabul edilmiş (`AcceptedAt` dolu) ya da depozit adresi ayrılmış işlemlerde `TRON`'a dolduruldu, kabul edilmemiş işlemde NULL kaldı (SteamID hedefli ilanda `BuyerId` oluşturulurken dolar, kabul anlamına gelmez). Webhook satırı ağını depozit adresinden (`PaymentAddress.Network`) alır. **Uygulandı (T147):** kabul alıcının seçtiği ağı yazar (07 §7.6 `network`; verilmezse `TRON` — öneriyle kaydedildi — ⚠); `CK_Transactions_Network_Accepted` = `AcceptedAt IS NULL OR (Network IS NOT NULL AND SellerPayoutAddress IS NOT NULL)` — kabul edilmiş (sonradan iptal edilmiş dahil) satır ağsız ve ödeme adressiz yazılamaz. Ölçüt `AcceptedAt`'tir, statü değil: kabulden sonra iptal edilen işlem gecikmeli ödeme iadesi için ağını korur | T145 ✓, T147 ✓ |
| **Tekillik** | `PaymentAddress`: `(Network, Address)` ve `(Network, HdWalletIndex)` — her ağın HD indeksi ayrı sayar. `BlockchainTransaction`: `(Network, TxHash, EventIndex) WHERE TxHash IS NOT NULL`. `ColdWalletTransfer`: `(Network, TxHash)`. `SanctionedAddress`: `(Network, Address) WHERE IsActive = 1`. **Uygulandı (T145);** HD indeksi ayıran kod (`PaymentAddressAllocator`) `MAX(HdWalletIndex)`'i ağ başına okur, webhook tekrar kontrolü ağı depozit adresinden alır | T145 ✓ |
| **Kanonik adres biçimi** (öneriyle kaydedildi — ⚠) | TRON adresi base58check biçiminde, büyük/küçük harfe duyarlı saklanır (bugünkü gibi). EVM adresi `0x` + 40 hex **küçük harfle** saklanır ve karşılaştırılır; kullanıcıya EIP-55 biçiminde gösterilir. Kural bütün adres kolonlarına uygulanır (kullanıcı adresleri, `PaymentAddress.Address`, `BlockchainTransaction.FromAddress`/`ToAddress`/`ActualTokenAddress`, `SanctionedAddress.Address`, `ColdWalletTransfer`, işlem snapshot'ları). Bugünkü büyük/küçük harf duyarlı karşılaştırmalar (ör. yaptırım eşleşmesi) EVM adreslerinde eşleşmeyi kaçırırdı; T145 bunları kanonik karşılaştırmaya çeker. Kolon uzunlukları yeterlidir: adres string(50) ≥ 42, hash string(100) ≥ 66. **Uygulandı (T145):** kural değerin biçiminden okunur — `0x` + hex → küçük harf; geri kalan her şey (TRON base58 adres, TRON işlem kimliği) **dokunulmadan** kalır (base58'de `0` rakamı yoktur, TRON adresi `0x` ile başlayamaz). Kolon dönüştürücüsü (`CanonicalChainIdentifierConverter`) yukarıdaki adres kolonlarına ve hash kolonlarına (`BlockchainTransaction.TxHash`, `ColdWalletTransfer.TxHash`, `SellerPayoutIssue.PayoutTxHash` — öneriyle kaydedildi — ⚠) yazarken uygulanır; o kolonla karşılaştırılan sorgu parametresi de aynı biçime çevrilir. Bellekte karşılaştırma backend'de `BlockchainAddress.AreEqual` / `Comparer`, sidecar'da `sameAddress` ile yapılır (kapatılan karşılaştırmalar: sözleşme izin listesi, sıcak cüzdan ve mutabakat bakiye eşleşmesi, borsa adresi listesi, cüzdan değişikliği, payout hash doğrulaması; sidecar izleyici/iptal sonrası izleyici anahtarları, transfer bekçisi, imzacı adres kontrolü, bakiye uç noktası). Yaptırım eşleşmesinin son kararı kanonik biçimin birebir karşılaştırmasıdır: veritabanı collation'ı büyük/küçük harfe duyarsız olsa da TRON base58 duyarlı kalır | T145 ✓ |
| **Kullanıcı adresleri ağ başına** (öneriyle kaydedildi — ⚠) | Yeni tablo `UserWalletAddress`: `Id`, `UserId` (FK → User), `Network`, `Type` (`PAYOUT` / `REFUND`), `Address`, `ChangedAt`, `CreatedAt`; UNIQUE `(UserId, Network, Type)`. `User.DefaultPayoutAddress` / `DefaultRefundAddress` / `PayoutAddressChangedAt` / `RefundAddressChangedAt` bu tabloya taşınır (mevcut değerler `Network = TRON` satırı olur) ve kolonlar düşer. Cooldown (`wallet.*_cooldown_hours`) ağ başına işler: bir ağın adresini değiştirmek yalnız o ağda fon akışını kilitler. `WalletAddressHistory` bir `Network` kolonu kazanır. **T145 kısmı (öneriyle kaydedildi — ⚠):** yalnız `WalletAddressHistory.Network` (adres geçmişi ağ başına; index `(UserId, Network, Type)`). `UserWalletAddress` tablosu ve `User` kolonlarının taşınması **T146'ya bırakıldı**: tablo, onu okuyup yazan servislerle (profil, cooldown, ilan, kabul, çoklu hesap, yaptırım) aynı görevde gelmezse kullanıcı adresinin iki kaynağı olur. T146'ya kadar profil adresleri TRON adresidir. **Uygulandı (T146):** tablo §3.1a'da; satır `BaseEntity` alanlarını da taşır (`UpdatedAt`, `RowVersion`) ve `ChangedAt` NULL olabilir — yalnız değişiklik takibinden (T34) önce kaydedilmiş, taşınan adreslerde; bu adresin cooldown'u yoktur, eski NULL kolon gibi (öneriyle kaydedildi — ⚠). Cooldown, yaptırım taraması, geçmiş satırı ve çoklu hesap eşleşmesi `(Network, Type)` başınadır. Yeniden onay (`X-ReAuth-Token`) o ağda adres varsa **ya da (T147) başka bir ağda aynı türde adres varsa** istenir — ele geçirilmiş oturum ikinci bir ödeme hedefi ekleyemesin (11 §F8 T146 kararı xv); o türde hiç adresi olmayan kullanıcının ilk kaydı onaysızdır. **T147:** işlem oluşturma kabul edilen her ağın `PAYOUT` satırını ve cooldown'unu, kabul seçilen ağın `REFUND` cooldown'unu okur; uygunluk (07 §7.3) "herhangi bir ağda listelenebilir mi" sorusunu cevaplar | T145 (geçmiş ✓), T146 ✓, T147 ✓ |
| **İlanın kabul ettiği ağlar** (öneriyle kaydedildi — ⚠) | Yeni tablo `TransactionNetworkOption`: `TransactionId` (FK), `Network`, `SellerPayoutAddress`; UNIQUE `(TransactionId, Network)`. İşlem oluşturulurken satıcının kabul ettiği **her** ağ için bir satır yazılır ve satıcının o ağdaki ödeme adresi sabitlenir (02 §12.3 snapshot prensibi — satıcının sonraki adres değişikliği açık ilanı etkilemez). Alıcı kabul edince `Transaction.Network` set edilir ve `Transaction.SellerPayoutAddress` seçilen ağın satırından kopyalanır; kolon oluşturma ile kabul arasında NULL'dır (NULL'a açılır). **Uygulandı (T147, §3.5b):** satır append-only; `Id`, `CreatedAt` kolonlarını da taşır. Migration her mevcut işleme kendi ağında (hepsi TRON) mevcut ödeme adresiyle bir satır yazar; T147 öncesi açık ilanların kolonu dolu kalır, kabul aynı değeri satırdan yeniden yazar | T147 ✓ |
| **Alıcının iade adresi** | `Transaction.BuyerRefundAddress` kabul anında **seçilen ağ için** sabitlenir ve reddedilenler dahil bütün iadelerin tek hedefidir (11 §F8 K9; §3.5, §3.8). **T146:** kabul, iade adresini işlemin ağının doğrulayıcısından geçirip kanonik biçimde `Transaction.Network` ile birlikte sabitler; iade cooldown'u alıcının **o ağdaki** `REFUND` satırından okunur. **T147:** ret iadeleri (eksik, fazla, çoklu, yanlış token, iptal sonrası geç ödeme) bu adrese gider (`AmountValidationService`); gönderen adres yalnız kanıttır. Adres yoksa iade gönderen adrese düşmez: iade satırı yazılmaz, `REFUND_BLOCKED` admin uyarısı (`RefundBlockedReason.RefundAddressMissing`) çıkar (öneriyle kaydedildi — ⚠) | T146 ✓, T147 ✓ |
| **TRON ağ ücreti** (öneriyle kaydedildi — ⚠) (alan biçimi) | `Transaction.NetworkFeeAmount` decimal(18,6) NULL: kabul anında TRON için sweep maliyeti tahmini (2 haneye yukarı yuvarlanmış), Ethereum için `0` (11 §F8 K8). `TotalAmount` kabul anında `Price + CommissionAmount + NetworkFeeAmount` olarak yeniden hesaplanır; `PaymentAddress.ExpectedAmount = TotalAmount` (§8.3). Sweep'ten önce yapılan iade bu tutarı tam iade eder. **Uygulandı (T149):** NULL = "henüz sabitlenmedi" (kabulden önce); migration T149 öncesi kabul edilmiş satırları `0`'a doldurdu (`TotalAmount`'a dokunmadan); CHECK `CK_Transactions_NetworkFeeAmount_NonNegative` (`NULL OR >= 0`). Satır bir kez yazılır, sonradan düzeltilmez (08 §3.1a). İade tabanı: sweep çalışmadıysa (SWEEP satırı yok, `PENDING` ve yayınlanmamış ya da `FAILED`) `TotalAmount`; sweep yayınlandıysa ya da `CONFIRMED` ise `TotalAmount − NetworkFeeAmount` — satır ödediği sweep'e harcandı (PARA — proje sahibi kararı (2026-10-18); 02 §4.6). Sweep satırının tutarı `TotalAmount`'tır (satır USDT olarak sıcak cüzdana geçer, sweep'in TRX'ini sıcak cüzdan öder) | T149 ✓ |
| **Token** | `StablecoinType` enum'u değişmez; yeni işlemler daima `USDT`'dir (11 §F8 K2, T166). `USDC` değeri eski satırlar ve yanlış token kayıtları için kalır | T166 |
| **Para kolonları** | 6 ondalık kalır — Ethereum USDT de 6 ondalıktır. Ethereum'un gerçekleşen ağ ücreti wei cinsinden, hassasiyet kaybı olmayan ayrı bir alanda tutulur — **Uygulandı (T154):** `BlockchainTransaction.RealizedFeeWei` `decimal(38,0)` NULL (§3.8; migration `T154_RealizedFeeWei`). T145 para kolonlarına dokunmadı (`decimal(18,6)`) | T145 ✓, T154 ✓ |
| **Onay alanları** | Koşul ağ politikasından gelir: TRON 20 blok, Ethereum `finalized` (08 §3.7.4). **Uygulandı (T145) (öneriyle kaydedildi — ⚠):** `CK_BlockchainTransactions_Status_Confirmed` = `ConfirmedAt NOT NULL AND (Network <> 'TRON' OR ConfirmationCount >= 20)`; `CK_BlockchainTransactions_Status_Pending` = `Network <> 'TRON' OR ConfirmationCount < 20`. `finalized` veritabanının göremeyeceği bir zincir gerçeğidir; Ethereum servisi uygular. **Uygulandı (T148):** TRON'a özgü `20` sabiti kodda `BlockchainNetworkPolicy`'ye taşındı (`Skinora.Shared.Blockchain`) — webhook, gönderim onay işi ve spam satırı onay sayısını satırın ağının politikasından yazar: TRON'da en az 20, Ethereum'da bildirilen sayı, bildirilmediyse 0 (`finalized` kararı servisindir; geç ödeme ve yanlış token yükünde onay sayısı alanı yoktur, bu Ethereum satırlarına her zaman 0 yazılır — T172f). SUN ve Energy makbuz alanları (`RealizedFeeSun`, `EnergyUsageTotal`, `OriginEnergyUsage`) yalnız TRON satırına yazılır | T145 ✓, T148 ✓ |
| **Ayarlar** | Ağ başına değişen parametreler (en düşük iade eşiği çarpanı, ücret yedekleri, TRON ağ ücreti tamponu, Ethereum ücret tavanı ve "bekle" eşiği) ağ başına ayrı `SystemSetting` anahtarıdır. **Uygulandı (T148):** TRON'un mevcut anahtarları adlarıyla kalır (öneriyle kaydedildi — ⚠ — admin'in ayarladığı değerler korunur); Ethereum'unkiler `blockchain.ethereum.*` (§3.17, seed 68–75): iade ve payout ücret yedeği, kesilebilir ücret üst sınırı, işlem başı ücret tavanı, "bekle" alarmı, `finalized` durma alarmı, sıcak ve yakıt cüzdanı ETH tabanı. Anahtar eşlemesi kodda tek yerde (`BlockchainNetworkSettingKeys`). Ağın sıcak/soğuk adresi ve gönderim tavanları ayar değil dağıtım yapılandırmasıdır (05 §3.3a). **Uygulandı (T149):** en düşük iade eşiği çarpanı ağ başına (TRON `min_refund_threshold_ratio` adıyla kaldı, Ethereum `blockchain.ethereum.min_refund_threshold_ratio`); TRON ağ ücreti satırının tamponu ve yedeği yeni `blockchain.tron.*` anahtarları (Ethereum'da satır yok, anahtar da yok) — §3.17 seed 76–78 | T148 ✓, T149 ✓ |
| **Yaptırım listesi** | `SanctionedAddress.Network` değerleri `TRON` / `ETHEREUM`; eşleşme `(Network, kanonik Address)` üzerinden. **Uygulandı (T145):** mevcut `'TRC-20'` satırları `TRON`'a çevrildi, CHECK `IN ('TRON', 'ETHEREUM')`. Admin API Ethereum adresini EIP-55 ile doğrular (07 §9.24). Profil adresleri T146'ya kadar TRON olduğu için cüzdan kaydı, giriş, ilan, kabul ve retroaktif tarama eşleşmeleri `TRON` ağında yapılır. **T146:** cüzdan kaydı adresin kendi ağında, giriş kontrolü kullanıcının her adresini kendi ağında tarar; retroaktif tarama listeye eklenen adresin ağındaki bütün `UserWalletAddress` satırlarına bakar (ETHEREUM listesi artık profil adresleriyle eşleşebilir). **T147:** ilan her kabul edilen ağın ödeme adresini, kabul iade adresini seçilen ağda tarar | T145 ✓, T146 ✓, T147 ✓ |

---

## 2. Enum Tanımları

### 2.1 TransactionStatus

| Değer | Açıklama |
|-------|----------|
| `CREATED` | İşlem oluşturuldu, alıcı bekleniyor |
| `ACCEPTED` | Alıcı kabul etti, satıcının hazırlık onayı bekleniyor |
| `SELLER_CONFIRMED` | Satıcı göndermeye hazır olduğunu onayladı, ödeme bekleniyor |
| `PAYMENT_RECEIVED` | Ödeme doğrulandı ve emanete alındı, satıcının item'ı alıcıya göndermesi bekleniyor |
| `ITEM_DELIVERED` | Teslimat doğrulandı. İşlem **mutabakat süresinde** — `PayoutEligibleAt` gelene kadar ödeme yapılmaz (02 §4.5.1). Süre sonunda item hâlâ alıcıdaysa COMPLETED, değilse REFUNDED |
| `COMPLETED` | İşlem tamamlandı |
| `CANCELLED_TIMEOUT` | Timeout nedeniyle iptal |
| `CANCELLED_SELLER` | Satıcı tarafından iptal |
| `CANCELLED_BUYER` | Alıcı tarafından iptal |
| `CANCELLED_ADMIN` | Admin tarafından iptal (flag reddi veya admin doğrudan iptali — 03 §8.7) |
| `FLAGGED` | Fraud tespiti nedeniyle durduruldu, admin onayı bekleniyor |
| `REFUNDED` | Alıcı-lehine admin dispute çözümü ile işlem geri alındı, alıcıya iade yapıldı (WP5 — 03 §6.4). Terminal. |

> **Kaynak:** 03 §1.2 — birebir aynı durum listesi.
>
> **v3.0 (P2P) değişikliği:** `TRADE_OFFER_SENT_TO_SELLER` → `SELLER_CONFIRMED` olarak yeniden adlandırıldı; `ITEM_ESCROWED` ve `TRADE_OFFER_SENT_TO_BUYER` kaldırıldı. Platform trade offer göndermediği ve item emanete almadığı için karşılıkları yoktur (02 §2.1, 05 §4.1).
>
> **Migration notu:** `TransactionStatus` veritabanında `EnumToStringConverter` ile string olarak saklanır ve hiçbir CHECK constraint durum değerlerini tek tek listelemez — bu nedenle enum değişikliğinin şema maliyeti yoktur. Değişiklik prod öncesi yapıldığı için taşınacak veri de bulunmamaktadır.

### 2.2 StablecoinType

| Değer | Açıklama |
|-------|----------|
| `USDT` | Tether — TRC-20 (TRON); F8 hedefinde ERC-20 (Ethereum) de. **Tek ödeme token'ı** (11 §F8 K2) |
| `USDC` | USD Coin (TRC-20; F8 hedefinde ERC-20 de). F8 hedefinde ödeme token'ı değildir — yalnız eski satırlar ve yanlış token izin listesi için kalır (seçeneği T166 kaldırır) |

### 2.3 BuyerIdentificationMethod

| Değer | Açıklama |
|-------|----------|
| `STEAM_ID` | Satıcı alıcının Steam ID'sini belirtir (MVP'de aktif) |
| `OPEN_LINK` | Açık link — ilk kabul eden alıcı olur (MVP'de pasif) |

### 2.4 CancelledByType

| Değer | Açıklama |
|-------|----------|
| `TIMEOUT` | Süre dolması |
| `SELLER` | Satıcı iptali |
| `BUYER` | Alıcı iptali |
| `ADMIN` | Admin tarafından iptal (flag reddi veya doğrudan iptal) |

### 2.5 BlockchainTransactionType

| Değer | Açıklama |
|-------|----------|
| `BUYER_PAYMENT` | Alıcının ödeme göndermesi |
| `SELLER_PAYOUT` | Satıcıya ödeme gönderimi |
| `BUYER_REFUND` | Alıcıya iade (iptal/timeout) |
| `EXCESS_REFUND` | Fazla tutar iadesi |
| `WRONG_TOKEN_INCOMING` | Yanlış token ile gelen transfer tespiti — desteklenen allowlist'teki token (USDT/USDC) ama beklenen tokenden farklı (audit kaydı) |
| `WRONG_TOKEN_REFUND` | Yanlış token iadesi |
| `SPAM_TOKEN_INCOMING` | Bilinmeyen/desteklenmeyen token transferi tespiti — allowlist dışı token. Otomatik iade yapılmaz, ignore + log (08 §3.4). Admin dashboard'da görünür. |
| `LATE_PAYMENT_REFUND` | Gecikmeli ödeme iadesi |
| `INCORRECT_AMOUNT_REFUND` | Eksik tutar iadesi |
| `SWEEP` | Depozit adresinden hot wallet'a fon sweep'i (deposit → hot wallet konsolidasyonu, 05 §3.3). Reconciliation'da hot wallet inflow'u olarak sayılır; `ITEM_DELIVERED` anında üretilir (iade penceresi sonrası — WP3). **T160c:** işlemin onaylanmış, depozitten çıkmış iadelerinde alıcıdan kesilen ağ ücretini (`GasFee`, işlemin token'ında) de taşır — o kısım `RefundFeeRecovered`'da (§3.8) |
| `REFUND_FEE_SWEEP` | **T160c** — iadelerde alıcıdan kesilip depozitte kalan ağ ücretinin depozit → hot wallet toplanması; işlemin `SWEEP`'inin taşıyamadığı kalıntı (sweep'e hiç ulaşmayan iptal/iade işlemleri, yanlış token iadesinin USDC kesintisi, sweep kuyruğa girdikten sonra kesinleşen iade). `RefundFeeSweepQueueJob` üretir, yalnız toplamanın canlı fiyatı tutardan küçükse (05 §3.3). Reconciliation'da depozit çıkışı + hot wallet girişi |

### 2.6 BlockchainTransactionStatus

| Değer | Açıklama |
|-------|----------|
| `DETECTED` | Blockchain üzerinde ilk tespit — henüz onay süreci başlamadı |
| `PENDING` | Onay bekleniyor (< 20 blok) |
| `CONFIRMED` | Onaylandı (≥ 20 blok) |
| `FAILED` | Başarısız |

> **Kaynak:** 05 §3.3 — `pending → confirmed` akışı. `DETECTED` durumu ilk tespit ile onay sürecinin başlaması arasındaki geçiş anını temsil eder (05'te implicit, burada explicit).

### 2.7 TradeOfferDirection

**Bu enum kaldırılmıştır (v3.0, P2P geçişi).** Platform trade offer oluşturmadığı için yön kavramı yoktur. Item tek trade ile satıcıdan alıcıya geçer; `RETURN_TO_SELLER` (item iadesi) senaryosu ise tamamen ortadan kalkmıştır — platformda iade edilecek item bulunmaz (§3.9).

### 2.8 TradeOfferStatus

**Bu enum kaldırılmıştır (v3.0, P2P geçişi).** Takip edilecek bir offer yaşam döngüsü yoktur (§3.9). Teslimatın durumu `DeliveryEvidence` (§2.24) ile temsil edilir.

### 2.9 DisputeType

| Değer | Açıklama |
|-------|----------|
| `PAYMENT` | "Ödedim ama sistem görmüyor" |
| `DELIVERY` | "Item teslim edilmedi" |
| `WRONG_ITEM` | "Yanlış item geldi" |

### 2.10 DisputeStatus

| Değer | Açıklama |
|-------|----------|
| `OPEN` | Açıldı, otomatik kontrol yapılıyor/yapıldı |
| `ESCALATED` | Kullanıcı admin'e iletti |
| `CLOSED` | Sistem tarafından otomatik çözüldü (auto-checker / submit-txhash) |
| `RESOLVED_FOR_SELLER` | Admin satıcı lehine çözdü (WP5 — işlem onaylanır, satıcı payout devam eder). Terminal — **tek istisnası** aşağıdaki T131 yeniden eskalasyon notudur. |
| `RESOLVED_FOR_BUYER` | Admin alıcı lehine çözdü (WP5 — işlem REFUNDED, alıcıya iade). Terminal — aynı istisnaya tabidir, ama pratikte erişilemez (aşağıdaki not). |

> **Not (WP5):** `RESOLVED_FOR_*` admin dispute çözümünün sonucudur (`AdminId`/`AdminNote`/`ResolvedAt` set). `CLOSED` yalnız sistem otomatik çözümü için ayrılmıştır. Çözüm kararı (satıcı/alıcı lehine) ayrı bir input enum'la (`DisputeResolutionOutcome { SELLER_FAVOR, BUYER_FAVOR }`, uygulama katmanı — kalıcı değil) alınır.

> **Not (T131 — yeniden eskalasyon, `RESOLVED_FOR_*`'ın terminalliğinin tek istisnası):** Karardan **sonra** platformun kendisi yeni bir olgu gözlemlerse — teslimat turu, kararın ardından item'ın satıcıdan ayrıldığını tespit ederse — **aynı satır** `ESCALATED`'a döner: `SystemCheckResult` yeni bulguyla yazılır, `ResolvedAt` **temizlenir** (`CK_Disputes_Resolved_ResolvedAt` ikisini eşler), `AdminNote` + `AdminId` **korunur** ve önceki karar değiştirilemez `DISPUTE_RESOLVED` audit kaydında kalır (§3.20). Kural 02 §10.2'de; kapıyı yalnız **platformun yeni gözlemi** açar, kullanıcı itirazı açmaz. İkinci bir dispute **satırı** hâlâ yasaktır (`UQ_Disputes_TransactionId_Type`) — bu, aynı satırın yeni bir olguyla yeniden ele alınmasıdır. Kod kolu `RESOLVED_FOR_*`'ın ikisini de kapsar, ama pratikte erişilebilir olan `RESOLVED_FOR_SELLER`'dır: alıcı lehine karar işlemi `REFUNDED`'a taşır ve teslimat tarayıcısı yalnız `PAYMENT_RECEIVED` sorgular. `CLOSED` bu istisnanın **dışındadır** — orada bir insan kararı yoktur, korunacak veya gözden geçirilecek bir hüküm de yoktur.

### 2.11 FraudFlagType

| Değer | Açıklama |
|-------|----------|
| `PRICE_DEVIATION` | Piyasa fiyatından sapma |
| `HIGH_VOLUME` | Kısa sürede yüksek işlem hacmi |
| `ABNORMAL_BEHAVIOR` | Anormal davranış örüntüsü |
| `MULTI_ACCOUNT` | Çoklu hesap tespiti (cüzdan/IP/cihaz) |
| `SANCTIONS_MATCH` | Yaptırımlı cüzdan adresi eşleşmesi (02 §21.1, 03 §11a.3) — `cascadeEmergencyHold = true` ile tetiklenen yüksek risk tipi |
| `DELIVERY_REVERSED` | Mutabakat sonu kontrolünde satıcının trade'i geri aldığının tespiti (02 §4.5.1, T129) — **hesap düzeyi** (`ACCOUNT_LEVEL`) işaret, çünkü bulgu işlemin değil kişinin hakkındadır ve 02 §14.2 yaptırımı tekrarı sayar. Ayrı tip olmasının sebebi bu sayımdır: `ABNORMAL_BEHAVIOR` torbasına atılsaydı "kaçıncı geri alma" sorusu admin kuyruğunda cevaplanamazdı |

### 2.12 ReviewStatus

| Değer | Açıklama |
|-------|----------|
| `PENDING` | Admin incelemesi bekleniyor |
| `APPROVED` | Admin onayladı (flag kaldırıldı, işlem devam) |
| `REJECTED` | Admin reddetti (işlem iptal) |

### 2.13 NotificationType

| Değer | Hedef | Açıklama |
|-------|-------|----------|
| `TRANSACTION_INVITE` | Alıcı | Yeni işlem daveti |
| `BUYER_ACCEPTED` | Satıcı | Alıcı işlemi kabul etti |
| `PAYMENT_WINDOW_OPEN` | Alıcı | Satıcı hazır, ödeme yapabilirsin (v3.0: eski `ITEM_ESCROWED`) |
| `PAYMENT_RECEIVED` | Satıcı | Ödeme doğrulandı |
| `DELIVERY_EXPECTED` | Satıcı | Ödeme alındı, item'ı alıcıya gönder (v3.0: eski `TRADE_OFFER_SENT_TO_BUYER`; hedef taraf alıcıdan satıcıya değişti) |
| `TRANSACTION_COMPLETED` | Her ikisi | İşlem tamamlandı |
| `SELLER_PAYMENT_SENT` | Satıcı | Ödeme cüzdana gönderildi |
| `TIMEOUT_WARNING` | İlgili taraf | Süre dolmak üzere |
| `TRANSACTION_CANCELLED` | Her ikisi | İşlem iptal oldu |
| `TRANSACTION_FLAGGED` | Satıcı | İşlem incelemeye alındı |
| `PAYMENT_INCORRECT` | Alıcı | Eksik/fazla/yanlış ödeme |
| `LATE_PAYMENT_REFUNDED` | Alıcı | Gecikmeli ödeme iade edildi |
| `PAYMENT_REFUNDED` | Alıcı | İptal/timeout sonrası ödeme iade edildi |
| `DISPUTE_RESULT` | Alıcı | Dispute sonucu |
| `FLAG_RESOLVED` | Satıcı | Flag sonuçlandı (onay veya red) |
| `ADMIN_FLAG_ALERT` | Admin | Flag'lenmiş işlem |
| `ADMIN_ESCALATION` | Admin | Yeni dispute eskalasyonu |
| `ADMIN_PAYMENT_FAILURE` | Admin | Satıcıya ödeme gönderim hatası (tekrarlayan) ya da hesaplanan ödeme sıfır/negatif çıktığı için üç kez ertelendi (hata kodu `SELLER_PAYOUT_DEFERRED`, 02 §4.7) |
| `ADMIN_PLATFORM_OUTAGE` | Admin | Platform kesintisi tespit edildi (T63a, 02 §3.3) |
| `EMERGENCY_HOLD_APPLIED` | Her ikisi | Admin işlemi acil dondurma uyguladı (T59, 07 §9.21) |
| `EMERGENCY_HOLD_RELEASED` | Her ikisi | Admin acil dondurmayı kaldırdı (T59, 07 §9.22) |
| `INSUFFICIENT_PAYMENT` | Alıcı | Eksik ödeme tespit edildi (T72, 02 §4.4) |
| `OVERPAYMENT_REFUNDED` | Alıcı | Fazla ödeme iade edildi (T72) |
| `WRONG_TOKEN_REFUND` | Alıcı | Yanlış token iade edildi (T72, 08 §3.4) |
| `ACCOUNT_SUSPENDED` | İlgili kullanıcı | Hesap askıya alındı (T105a, 02 §14.0) |
| `ACCOUNT_UNSUSPENDED` | İlgili kullanıcı | Hesap askısı kaldırıldı (T105a) |
| `PAYOUT_ISSUE_RESOLVED` | Satıcı | Bildirdiği ödeme sorunu çözüldü (backlog `F7Gate-EventsWithoutConsumer`, 07 §7.11, 02 §10.3) |
| `DELIVERY_DETECTED` | Alıcı | Teslimat taraması item'ın satıcıdan çıkıp alıcıya geldiğini aynı turda gördü, envanter kanıtı kapısı kapalı; alıcıdan kontrol edip onaylaması istenir (`P2P-DeliveryPollingJob`, 02 §9.2) |
| `ADMIN_RECONCILIATION_MISMATCH` | Admin | Günlük mutabakat bir ağda defter ile zincir arasında uyuşmazlık buldu (T165, 05 §3.3) |
| `BUYER_TRADE_URL_INVALID` | Alıcı | **(T172g)** Steam alıcının işleme kayıtlı takas bağlantısını reddetti (alıcı yeniden üretmiş); alıcı işlem sayfasından yenisini kaydetmeli (03 §3.5a, 07 §7.6c). İşlem başına en çok 24 saatte bir |
| `ADMIN_PAYMENT_OUTCOME_UNKNOWN` | Admin | **(T172t, ⚠ PARA)** Bir ödeme ya da iade gönderiminin sonucu belirsiz: para gitmiş olabilir, elle göndermeden önce zincire bakılır (05 §3.3, DEPLOY_RUNBOOK §M.5). Kesin başarısızlık `ADMIN_PAYMENT_FAILURE` olarak kalır |
| `MARKET_ORDER_RECEIVED` | Satıcı | **(T183)** Sipariş geldi, süresinde onayla |
| `MARKET_ORDER_APPROVAL_REMINDER` | Satıcı | **(T183)** Onay süresinin yarısı kaldı |
| `MARKET_LISTINGS_HIDDEN` | Satıcı | **(T183)** İlanların gizlendi + neden (ağ nedeninde gitmez) |
| `MARKET_LISTING_EXPIRING` | Satıcı | **(T183)** İlanlarının süresi doluyor |
| `MARKET_LISTING_IN_REVIEW` | Satıcı | **(T183)** İlanın incelemede |
| `MARKET_LISTING_APPROVED` | Satıcı | **(T183)** İlanın onaylandı |
| `MARKET_LISTING_REJECTED` | Satıcı | **(T183)** İlanın reddedildi + gerekçe |
| `MARKET_LISTING_REMOVED` | Satıcı | **(T183)** İlanın kaldırıldı + gerekçe |
| `MARKET_SELLER_REVIEW_APPROVED` | Satıcı | **(T183)** Satış incelemen tamamlandı, onaylandı |
| `MARKET_SELLER_REVIEW_REJECTED` | Satıcı | **(T183)** Satış incelemen tamamlandı, onaylanmadı |
| `MARKET_PAYOUT_QUEUED` | Satıcı | **(T183)** Ödemen sırada bekliyor |
| `MARKET_ORDER_APPROVED` | Alıcı | **(T183)** Satıcı onayladı, öde |
| `MARKET_ORDER_CLOSED` | Alıcı | **(T183)** Siparişin kapandı + neden + sıradaki teklifin fiyatı |
| `ADMIN_MARKET_REVIEW_PENDING` | Admin | **(T183)** İnceleme bekleyen ilan ya da satıcı |
| `ADMIN_MARKET_CAPACITY_ALERT` | Admin | **(T183)** Pazar yerinin kapasite ve kesinleşme alarmı (⚠ PARA, 05 §12.12) |

> **v3.0 (P2P) değişikliği:** `ITEM_ESCROWED` → `PAYMENT_WINDOW_OPEN`, `TRADE_OFFER_SENT_TO_BUYER` → `DELIVERY_EXPECTED` (hedef taraf alıcıdan **satıcıya** geçti). `ITEM_RETURNED` ve `ADMIN_STEAM_BOT_ISSUE` kaldırıldı — item hiçbir zaman platformda bulunmadığı için iade edilecek eşya yok, platform Steam botu işletmiyor (02 §2.1, §15). **Toplam 46 değer** (son on beşi pazar yerinindir, T183, §9.8; int olarak saklandığı için sıra sözleşmedir) — `DELIVERY_DETECTED` (2026-10-02, `P2P-DeliveryPollingJob`) ve ardından `ADMIN_RECONCILIATION_MISMATCH` (2026-10-23, T165: günlük mutabakatın defter ↔ zincir uyuşmazlığı adminlerin gelen kutusuna ve kanallarına; ağ başına olduğu için işleme bağlı `ADMIN_PAYMENT_FAILURE` kullanılamadı) en sona eklendi; `Notification.Type` int olarak saklandığı için mevcut değerlerin sırası değişmedi. `PAYOUT_ISSUE_RESOLVED` backlog `F7Gate-EventsWithoutConsumer` ile eklendi: `SellerPayoutIssueResolvedEvent` yayınlanıyor ama tüketicisi yoktu, dolayısıyla sorununu bildiren satıcı çözüldüğünde hiçbir şey duymuyordu. En yakın tip (`SELLER_PAYMENT_SENT`) yeniden kullanılamadı çünkü şablonu `{Amount}` istiyor ve bu olay tutar taşımıyor; admin yolunda ise gözlenmiş bir transfer değil bir karar vardır. `ADMIN_PLATFORM_OUTAGE` (T63a) bu tabloda eksikti, eklendi. Katalog ile `NotificationTemplates.*.resx` arasındaki eşleşme `NotificationTemplateParityTests` ile 4 dilde zorlanır (T118).

### 2.14 NotificationChannel

| Değer | Açıklama |
|-------|----------|
| `EMAIL` | Email bildirimi |
| `TELEGRAM` | Telegram bot |
| `DISCORD` | Discord bot |

> **Not:** Platform içi bildirim her zaman aktiftir ve kapatılamaz. Bu enum sadece opsiyonel dış kanalları tanımlar.

### 2.15 PlatformSteamBotStatus

**Bu enum kaldırılmıştır (v3.0, P2P geçişi).** Platform Steam hesabı işletmediği için durumu izlenecek bir bot yoktur (02 §15, 05 §3.2). `PlatformSteamBot` entity'si ile birlikte kaldırılmıştır (§3.10).

> Alt bölüm numarası bilinçli korundu — §2.16 ve sonrası referanslarının kayması engellendi.

### 2.16 MonitoringStatus

| Değer | Açıklama |
|-------|----------|
| `ACTIVE` | Adres platformun aktif izleme yaşam döngüsünde — tahsiste yazılır, ödeme penceresi açıldığında sidecar'a kurulur (ödeme beklenirken 3 sn, onaylandıktan sonra sweep'e kadar 15 dk polling — 05 §3.3) |
| `POST_CANCEL_24H` | İptal sonrası ilk 24 saat (30 sn polling) |
| `POST_CANCEL_7D` | 1-7 gün arası (5 dk polling) |
| `POST_CANCEL_30D` | 7-30 gün arası (1 saat polling) |
| `STOPPED` | İzleme sonlandı — ödeme penceresi kapandı (depozit sweep edildi veya işlem terminal, T139) ya da gecikmeli izleme 30 günü doldurdu |

> **Kaynak:** 05 §3.3 — gecikmeli ödeme izleme takvimi. Aktif izlemenin tetikleyicileri (kim kurar, kim durdurur) 08 §3.4'te tablolanmıştır.

> **`ACTIVE` iki durumu birden taşır (T139 kararı D4).** "Adres tahsis edildi ama pencere henüz açılmadı" (`CREATED`/`ACCEPTED`) ve "adres sidecar'da kurulu" (`SELLER_CONFIRMED` ve sonrası) aynı değerle temsil edilir; ayrım kolonda değil sidecar registry'sinde durur ve `EnsurePaymentMonitorJob` her dakika işlemin statüsünden yeniden türetir. Enum'a üçüncü bir değer **eklenmedi**: migration + kardeş projelerdeki enum parity testleri + `IX_PaymentAddresses_MonitoringStatus_Active` filtre listesi maliyetine karşılık hiçbir davranış kazanılmıyor, çünkü kolonun anlamı zaten "bu adres aktif izleme yaşam döngüsünde"dir ve `STOPPED` o döngünün bittiğini söyler.

### 2.17 OutboxMessageStatus

| Değer | Açıklama |
|-------|----------|
| `PENDING` | İşlenmemiş, dispatcher tarafından alınmayı bekliyor |
| `PROCESSED` | Başarıyla işlendi |
| `DEFERRED` | Geçici hata sonrası ertelendi — arka plan job'ı ile artan aralıklarla (30dk, 1sa, 4sa) yeniden denenecek. Email gönderim senaryosunda provider geçici olarak erişilemezse kullanılır (08 §4.3). |
| `FAILED` | Kalıcı hata — retry yapılmaz (422, email.failed, email.suppressed vb.) |

### 2.18 ActorType

| Değer | Açıklama |
|-------|----------|
| `USER` | Son kullanıcı (satıcı veya alıcı) |
| `SYSTEM` | Platform otomatik aksiyonu |
| `ADMIN` | Admin aksiyonu |

### 2.19 AuditAction

| Değer | Grup | Açıklama |
|-------|------|----------|
| `WALLET_DEPOSIT` | Fon | Platform adresine fon girişi (alıcı ödemesi) |
| `WALLET_WITHDRAW` | Fon | Platform adresinden fon çıkışı (satıcıya ödeme) |
| `WALLET_ESCROW_LOCK` | Fon | Escrow için fon kilitleme |
| `WALLET_ESCROW_RELEASE` | Fon | Satıcıya fon serbest bırakma |
| `WALLET_REFUND` | Fon | Alıcıya iade |
| `DISPUTE_RESOLVED` | Admin | Admin dispute çözümü |
| `MANUAL_REFUND` | Admin | Admin manual iade |
| `REFUND_BLOCKED` | Admin | Min iade eşiğinin altında kalan iade bloklandı — admin alert (09 §14.4, T53) |
| `USER_BANNED` | Admin | Kullanıcı engelleme (askıya alma). İki üreticisi var: admin (07 §9.26 AD20, aktör ADMIN) ve 02 §14.2 teslim etmeme yaptırımının otomatik askısı (aktör SYSTEM). İkisi aynı yazıcıdan geçer; askıyı kimin koyduğu `ActorType`'tan okunur |
| `USER_UNBANNED` | Admin | Kullanıcı engel kaldırma |
| `ROLE_CHANGED` | Admin | Kullanıcıya rol atama/kaldırma |
| `SYSTEM_SETTING_CHANGED` | Admin | Sistem parametresi değişikliği |
| `WALLET_ADDRESS_CHANGED` | Güvenlik | Kullanıcı cüzdan adresi değişikliği (payout veya refund) |
| `FRAUD_FLAG_CREATED` | Admin | Otomatik fraud tespiti flag açtı — hesap seviyesi (`ACCOUNT_LEVEL`) veya işlem seviyesi (`TRANSACTION_PRE_CREATE`) kapsamda; aktör SYSTEM, EntityType = `FraudFlag` (02 §14.0, 07 §9.2 AD2, T54) |
| `FRAUD_FLAG_APPROVED` | Admin | Admin flag'i inceleyip işleme devam kararı verdi (false positive) — `TRANSACTION_PRE_CREATE` kapsamında işlem `FLAGGED` → `CREATED` olur (07 §9.4 AD4, T54) |
| `FRAUD_FLAG_REJECTED` | Admin | Admin flag'i reddetti (fraud doğrulandı) — `TRANSACTION_PRE_CREATE` kapsamında işlem `FLAGGED` → `CANCELLED_ADMIN` olur (07 §9.5 AD5, T54) |
| `FRAUD_FLAG_AUTO_HOLD` | Admin | Hesap seviyesi flag kullanıcının aktif işlemlerine otomatik `EMERGENCY_HOLD` uyguladı — her işlem için ayrı satır, EntityType = `Transaction` (02 §14.0, 07 §9.21, T54) |
| `TRANSACTION_CANCELLED_ADMIN` | Admin | Admin doğrudan işlem iptali (07 §9.20 AD19, 02 §7) |
| `EMERGENCY_HOLD_APPLIED` | Admin | Admin acil durdurma uyguladı (07 §9.21 AD19b, 02 §7) |
| `EMERGENCY_HOLD_RELEASED` | Admin | Admin emergency hold kaldırdı (RESUME veya CANCEL — 07 §9.22 AD19c) |
| `SETTLEMENT_CLEARED_ADMIN` | Admin | Admin eskale edilmiş mutabakatı satıcı lehine kapattı (07 §9.22b AD32, 02 §4.5.1, T129) — `SettlementVerifiedAt` + `SettlementClearedByAdminId` damgalanır, statü değişmez |
| `RECONCILIATION_MISMATCH` | Güvenlik | Günlük mutabakat job'ı zincir ↔ defter farkı tespit etti — her (scope, token) uyuşmazlığı için bir satır (scope ∈ `DepositAddress` / `HotWallet` / `ColdWallet`), aktör SYSTEM; kalıcı kayıt admin'e giden realtime bildirimden bağımsızdır (05 §3.3, T76) |
| `COLD_WALLET_TRANSFER_INITIATED` | Fon | Admin hot → cold operasyonel transfer başlattı — `ColdWalletTransfer` defter satırıyla aynı `SaveChanges` içinde yazılır (06 §3.22, 05 §3.3, T77) |
| `HOT_WALLET_THRESHOLD_BREACHED` | Güvenlik | Periyodik hot wallet bakiye monitörü admin tanımlı eşiğin aşıldığını (`Upper`) veya altına düşüldüğünü (`Lower`) tespit etti — aktör SYSTEM, EntityType = `HotWallet` (05 §3.3, T77) |
| `SANCTIONS_LIST_ADDRESS_ADDED` | Güvenlik | Admin sanctions listesine yeni adres ekledi — EntityType = `SanctionedAddress`; eşleşen adresin kaynak ve gerekçe kaydı bu satırdadır (07 §9.24 AD23, 02 §21.1, T82) |
| `SANCTIONS_LIST_ADDRESS_REMOVED` | Güvenlik | Admin sanctions listesindeki adresi deaktive etti — satır silinmez, `IsActive = false` olur (07 §9.25 AD24, 02 §21.1, T82) |
| `MAINTENANCE_MODE_CHANGED` | Admin | Admin bakım/kesinti moduna girdi veya çıktı — EntityType = `Maintenance`, EntityId yeni bakım tipi; eski/yeni dört `platform.maintenance.*` ayarı ve dondurulan/serbest bırakılan işlem sayısı kaydedilir (07 §9.31 AD30/AD31, 05 §4.4, WP7) |
| `TIMEOUT_AUTO_EXTENDED` | Admin | Yeniden başlatma kurtarması kesinti eşiğini aştı ve aktif timeout'lar otomatik uzatıldı — kurtarma turu başına tek özet satır (kesinti süresi, uzatılan işlem sayısı, yeniden planlanan ödeme job'ları), aktör SYSTEM, EntityType = `SystemHeartbeat` (05 §4.4, WP16) |
| `PLATFORM_OUTAGE_DETECTED` | Güvenlik | Periyodik sağlık probu bir bileşenin (`STEAM` / `BLOCKCHAIN_TRON` / `BLOCKCHAIN_ETHEREUM` — T148'den önce tek `BLOCKCHAIN`) ardışık hata eşiğini aştığını (`DEGRADED`) veya toparlandığını (`RECOVERED`) tespit etti — durum geçişi başına tek satır, aktör SYSTEM, EntityType = `PlatformHealth`; `ADMIN_PLATFORM_OUTAGE` bildirimi üretir. Kaydın kendisi bir şey dondurmaz; aynı geçişte sağlık yoklaması timeout dondurmasını ayrıca uygular/çözer (Steam bileşeninde `STEAM_OUTAGE`, blockchain bileşeninde yalnız o ağın işlemleri için `BLOCKCHAIN_DEGRADATION` — §1.4, 08 §3.7.4) (05 §4.4, 02 §3.3, WP16, T148) |
| `OUTBOUND_ROW_CLOSURE_PROPOSED` | Fon | Admin bir Ethereum giden satırının zincirdeki hash'le kapatılmasını önerdi (07 §9.32 AD35, T157) — EntityType = `OutboundRowClosure`; NewValue satır, alıcı, tutar, hash ve gerekçeyi taşır. ⚠ PARA |
| `OUTBOUND_ROW_CLOSURE_APPROVED` | Fon | Farklı bir admin öneriyi onayladı ve satır hash'le `PENDING → DETECTED` oldu (07 §9.32 AD36, T157) — aktör onaylayan; NewValue öneren, zincirdeki sonuç ve blok dahil. Para gönderilmez |
| `OUTBOUND_ROW_CLOSURE_REJECTED` | Fon | Öneri reddedildi ya da geri çekildi (07 §9.32 AD37, T157); satıra dokunulmaz |
| `OUTBOUND_ROW_CLOSURE_REFUSED` | Güvenlik | Onay, gözden geçirenin görmesi gereken bir sebeple reddedildi: aynı admin, hash uyuşmazlığı, zincirde başarısız ya da bilinmeyen hash (07 §9.32, T157) |
| `OUTBOUND_ROW_RETRY_PROPOSED` | Fon | **T179 ⚠ PARA.** Admin, gitmediği kanıtlanan `FAILED` bir giden satırın yeniden gönderilmesini istedi (07 §9.37 AD68) — EntityType = `OutboundRowRetry`; `NewValue` satır, alıcı, tutar, eski hash, gerekçe ve okunan kanıt |
| `OUTBOUND_ROW_RETRY_APPROVED` | Fon | **T179 ⚠ PARA.** Farklı bir admin onayladı; satır `FAILED → PENDING` oldu, eski hash ve damgalar satırdan kalktı (07 §9.37 AD69). `NewValue` isteyen admin, satırın önceki hâli (hash, damgalar, deneme ve onay sayısı, ödeme onayı, ölçülmüş maliyet) ve onay anında okunan kanıt |
| `OUTBOUND_ROW_RETRY_REJECTED` | Fon | **T179.** İstek reddedildi ya da geri çekildi (07 §9.37 AD70); satıra dokunulmaz |
| `OUTBOUND_ROW_RETRY_REFUSED` | Güvenlik | **T179 ⚠ PARA.** Araç bir isteği ya da onayı reddetti: aynı admin, satır değişmiş, para gitmiş ya da gitmiş olabilir, sahipsiz gönderim bulundu, kanıt çelişkili (07 §9.37). `NewValue` ret kodu ve bulunan hash'ler |
| `OUTBOUND_ROW_SETTLED` | Fon | **T179 ⚠ PARA** (öneriyle kaydedildi — ⚠). Sonucu belirsiz bir giden satır, zincir kanıtına bakılarak iki kişiyle kesin sonuca bağlandı (DEPLOY_RUNBOOK §S; uygulama değil, yalnız `scripts/db/settle-outbound-row.sql` yazar) — EntityType = `BlockchainTransaction`; aktör onaylayan. `OldValue` satırın önceki hâli, `NewValue` sonuç (`SENT` / `REVERTED` / `NOT_SENT`), hash, iki kişi, kanıt metni ve okuma saatleri |
| `OUTBOUND_TRANSFER_APPROVED` | Fon | **T169 ⚠ PARA.** Admin, `outbound.auto_send_enabled` kapalıyken bir satıcı ödemesini ya da alıcı iadesini gönderime bıraktı (07 §9.35 AD41). `EntityType=BlockchainTransaction`, `NewValue` = satırın ağı, türü, token'ı, tutarı, ücreti, alıcı adresi; satırın tutarı ve alıcısı değişmez |
| `DEPOSIT_REFUND_LIMIT_RELEASED` | Fon | **T169a ⚠ PARA.** Admin, ağın depozit iade günlük tavanına takılan bir iadeyi tavanın üstünde gönderime bıraktı (07 §9.35 AD42, 08 §3.3c). `EntityType=BlockchainTransaction`, `NewValue` = satırın ağı, türü, token'ı, tutarı, alıcı adresi, tavan, son 24 saatin toplamı, ilk bekleme anı; tutar ve alıcı değişmez, satır toplama sayılır |
| `SELLER_PAYOUT_CLOSED_FOR_REFUND` | Fon | **T172t ⚠ PARA.** Gönderilmemiş satıcı ödemesi, işlem iade yoluna girdiği için kalıcı olarak kapatıldı (05 §3.3 "Ödeme / iade dışlaması"). `EntityType=BlockchainTransaction`; aktör kararı veren admin ya da `SYSTEM` (gönderim işi). `NewValue` = satırın ağı, türü, token'ı, tutarı, alıcı adresi, varsa onay anı |
| `MARKETPLACE_LISTING_APPROVED` | Admin | *(T182; yazan T192)* İlan incelemesi onaylandı |
| `MARKETPLACE_LISTING_REJECTED` | Admin | *(T182; yazan T192)* İlan incelemesi reddedildi |
| `MARKETPLACE_LISTING_REMOVED` | Admin | *(T182; yazan T192)* Yönetici ilanı kaldırdı |
| `MARKETPLACE_SELLER_REVIEW_DECIDED` | Admin | *(T182; yazan T192)* Satıcı incelemesi sonuçlandı ya da karar çevrildi |
| `MARKETPLACE_ORDER_CANCELLED_ADMIN` | Admin | *(T182; yazan kod henüz yok)* Onay bekleyen sipariş iptal edildi (onaydan sonrası bugünkü `TRANSACTION_CANCELLED_ADMIN`) |
| `MARKETPLACE_PAYMENT_TIMING_DECIDED` | Admin | *(T182; yazan kod henüz yok)* **⚠ PARA.** Blok zamanı bilinmeyen ödeme için "süresinde say" ya da "iade et" kararı; tutar, işlem hash'i ve gerekçeyle |
| `MARKETPLACE_NETWORK_GATE_CHANGED` | Güvenlik | *(T182; yazan kod henüz yok)* Kuyruk sınırı ya da sipariş tavanı bir ağı kapattı / açtı; aktör `SYSTEM` |

> **Kaynak:** Kod enum'u `AuditAction` (`backend/src/Skinora.Shared/Enums/AuditAction.cs`) — tablo **48 değerin tamamını** listeler, alt küme değildir; enum'a değer eklendiğinde bu tabloya da satır eklenir. `Grup` kolonu 07 §9.19 AD18 `category` filtresinin birebir karşılığıdır: Fon = `FUND_MOVEMENT`, Admin = `ADMIN_ACTION`, Güvenlik = `SECURITY_EVENT`; eşleme `AuditLogCategoryMap`'te tutulur ve haritalanmamış bir değer çalışma zamanında hata verir. Alanın entity tanımı için bkz. §3.20.

### 2.20 TimeoutFreezeReason

| Değer | Açıklama |
|-------|----------|
| `MAINTENANCE` | Planlı bakım penceresi |
| `STEAM_OUTAGE` | Steam API kesintisi |
| `BLOCKCHAIN_DEGRADATION` | Blockchain ağ performans düşüşü |
| `EMERGENCY_HOLD` | Admin tarafından acil durdurma |

> **Kaynak:** 02 §23, 05 §4.4 — downtime yönetimi. Transaction.TimeoutFreezeReason field'ında kullanılır.

### 2.21 FraudFlagScope

| Değer | Açıklama |
|-------|----------|
| `ACCOUNT_LEVEL` | Hesap seviyesi flag — mevcut işlemler etkilenmez, yeni işlem oluşturma engellenir |
| `TRANSACTION_PRE_CREATE` | İşlem seviyesi flag — Transaction kaydı FLAGGED state'inde oluşturulur, CREATED state'ine geçiş admin onayına bağlıdır (03 §7). "Pre-create" ifadesi CREATED state öncesini ifade eder, Transaction kaydının yokluğunu değil. TransactionId NOT NULL — flag'lenen işlem mevcuttur |

> **Kaynak:** 02 §14.0 — fraud detection kapsamı. FraudFlag.Scope field'ında kullanılır.

### 2.22 PayoutIssueStatus

| Değer | Açıklama |
|-------|----------|
| `REPORTED` | Satıcı sorunu bildirdi |
| `VERIFYING` | Sistem blockchain üzerinde doğrulama yapıyor |
| `RETRY_SCHEDULED` | Yeniden ödeme planlandı |
| `ESCALATED` | Admin'e eskale edildi |
| `RESOLVED` | Sorun çözüldü |

> **State geçişleri:** `REPORTED → VERIFYING → RETRY_SCHEDULED → RESOLVED` (başarılı retry) veya `REPORTED → VERIFYING → ESCALATED → RESOLVED` (admin müdahalesi). `RETRY_SCHEDULED` durumundan maksimum retry aşıldığında otomatik `ESCALATED`'a geçilir.
>
> **Kaynak:** 02 §10.3 — satıcı payout sorun bildirimi. SellerPayoutIssue.VerificationStatus field'ında kullanılır.

### 2.23 DeliveryStatus

| Değer | Açıklama |
|-------|----------|
| `PENDING` | `AttemptCount = 0`: gönderim kuyruğunda, henüz denenmedi. `AttemptCount ≥ 1`: ilk deneme satırı aldı, gönderim **uçuşta** (sonucu henüz yazılmadı); bu durumda `InterruptedAge`'den (varsayılan 30 dk) uzun kalan satır yarıda kalmış sayılır ve süpürücü kapatır (`FAILED` + `INTERRUPTED_UNKNOWN`) (05 §7.6, T172e) |
| `SENT` | Başarıyla gönderildi |
| `DEFERRED` | Sessiz saat ya da bakım penceresi nedeniyle **ertelendi** — `DeferredNotificationDeliveryJob` pencere kapanınca yeniden dener. Başarısızlık değildir (T134) |
| `FAILED` | Başarısız ya da gönderilmeden kapatıldı; ayrım `LastError` ve `AttemptCount` ile: (a) kanal hatası — `LastError` hata mesajı; Hangfire yeniden denemeleri sürerken de bu durumdadır, son denemeden / kalıcı hatadan sonra kesinleşir (istisna: 2.+ deneme yarıda kalırsa ya da deploy anında eski kodla bekleyen yeniden deneme göndermeden çıkarsa satır son denemeyi görmeden önceki hatayla burada kalır — 05 §7.6 madde 4, backlog `NotificationDeliveryRetryInterruptedStamp`); (b) `LastError` `EXPIRED_NOT_SENT:` ile başlar, `AttemptCount = 0` — hiç denenmeden `MaxAge` (12 sa) aşıldı, süpürücü göndermeden kapattı; (c) `LastError` `INTERRUPTED_UNKNOWN:` ile başlar, `AttemptCount ≥ 1` — ilk deneme yarıda kaldı (süreç durdu / gönderim iptal edildi), teslim edilip edilmediği bilinmiyor, süpürücü yeniden göndermeden kapattı (en çok bir kez teslim). (b) ve (c) hiçbir iş tarafından bir daha gönderilmez (05 §7.6, T172e) |

> **Kaynak:** 02 §18 — dış kanal bildirimleri. NotificationDelivery.Status field'ında kullanılır.

### 2.24 DeliveryEvidence

Bit-flag enum. Teslimatın hangi kanıt(lar)la doğrulandığını kaydeder. `Transaction.DeliveryEvidence` alanında kullanılır ve `ITEM_DELIVERED` geçişinin guard'ıdır.

| Değer | Bit | Açıklama |
|-------|-----|----------|
| `NONE` | 0 | Henüz kanıt yok — teslimat doğrulanmamış |
| `BUYER_CONFIRMED` | 1 | Alıcı "teslim aldım" onayını verdi |
| `INVENTORY_DELTA` | 2 | Alıcının envanterinde beklenen `(ClassId, InstanceId)` sayısı referans anlık görüntüye göre arttı |
| `SELLER_ASSET_GONE` | 4 | `ItemAssetId` satıcının envanterinden düştü |
| `BUYER_TRACE_SEEN` | 8 | **(T172g)** Eşyanın izi (`Transaction.ItemTraceKey`) alıcının teklif listesinde — bağlam 16 "Trade-protected Items" ya da bağlam 2 — **tek eşleşmeyle** görüldü ve hazır-onay tabanında alıcıda yoktu. Takas koruması (7 gün) sınıf sayımını (`INVENTORY_DELTA`) kör ettiği için korumalı dönemin karşılığıdır; tek başına yetmez (satıcı yarısı da gerekir) |

**Geçiş kuralı (02 §9.2):**

```
ITEM_DELIVERED  ⟸  BUYER_CONFIRMED
ITEM_DELIVERED  ⟸  SELLER_ASSET_GONE  AND  (INVENTORY_DELTA  OR  BUYER_TRACE_SEEN)   -- T172g
```

- `BUYER_CONFIRMED` tek başına yeterlidir: onay alıcının kendi aleyhinedir (onaylayınca parası satıcıya gider), dolayısıyla yanlış pozitif üretmez.
- Envanter yolunda **iki bitin birlikte** bulunması zorunludur. `INVENTORY_DELTA` tek başına yetmez (alıcı aynı item'ı başka yerden edinmiş olabilir → para yanlış satıcıya gider); `SELLER_ASSET_GONE` tek başına yetmez (satıcı üçüncü bir kişiye göndermiş olabilir).
- **`SELLER_ASSET_GONE` set ama alıcı yarısı (`INVENTORY_DELTA` ya da `BUYER_TRACE_SEEN`) değilse** teslimat sayılmaz; bu kombinasyon yanlış item veya üçüncü kişiye gönderim imzasıdır (`SELLER_ASSET_GONE ∧ ¬INVENTORY_DELTA ∧ ¬BUYER_TRACE_SEEN`; alıcı tarafı bilinen ve izin gelmediği hâlde) ve otomatik dispute yükseltmesi tetikler (02 §10.1).
- **İz yolu kapıyı beklemez (T172g, sahip kararı 2026-12-08):** `SELLER_ASSET_GONE ∧ BUYER_TRACE_SEEN` (`IsTraceProof`) `delivery.inventory_evidence_auto_release_enabled` kapalıyken de `ITEM_DELIVERED` yapar; `INVENTORY_DELTA` yolu kapının arkasında kalır (02 §9.2). `BUYER_TRACE_SEEN` mevcut int değerlerini değiştirmez (yeni bit).

### 2.25 BlockchainNetwork *(T145)*

| Değer | Açıklama |
|-------|----------|
| `TRON` | TRON — USDT TRC-20 (`TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t`). Bugünkü bütün satırların ağı |
| `ETHEREUM` | Ethereum — USDT ERC-20 (`0xdAC17F958D2ee523a2206206994597C13D831ec7`), `chainId` 1 (Sepolia 11155111) |

> **Kaynak:** 11 §F8 K1; kullanım §1.4. Arbitrum ve Avalanche açılıştan sonra ayrı kararla eklenir (yeni değer + migration). Değerler eklenecek sırayla sona yazılır: `TRON` ilk değer ve CLR varsayılanıdır — ağ seçmeyen kod TRON'a düşer (T145).

### 2.26 WalletAddressType *(T146)*

| Değer | Açıklama |
|-------|----------|
| `PAYOUT` | Satıcı ödeme adresi — satıcının parasının gönderildiği adres (02 §12.1) |
| `REFUND` | Alıcı iade adresi — reddedilenler dahil bütün iadelerin hedefi (02 §12.2, 11 §F8 K9) |

> **Kaynak:** §1.4, §3.1a. `UserWalletAddress.Type` kolonu bu adı saklar (`nvarchar(10)`). API'de (07 §5.1 `wallets[].type`) aynı adlar kullanılır. `WalletAddressHistory.Type` geriye uyum için `"seller"` / `"buyer"` olarak kalır (07 §9.16).

### 2.27 OutboundRowClosureStatus *(T157)*

| Değer | Açıklama |
|-------|----------|
| `PROPOSED` | Öneri ikinci bir admin'i bekliyor; satır değişmedi |
| `APPROVED` | Farklı bir admin onayladı; satır zincirdeki hash'i taşıyor (`DETECTED`) |
| `REJECTED` | Reddedildi ya da geri çekildi; satır değişmedi, hash yeniden önerilebilir |

> **Kaynak:** §3.8b. `OutboundRowClosure.Status` kolonu bu adı saklar (`nvarchar(20)`).

### 2.28 LoginRejectionReason *(T172s)*

Girişi reddeden kapı — giriş hattının (07 §4.3) her ret sonucu için bir değer. Kolon adı saklar.

| Değer | Açıklama |
|-------|----------|
| `AUTH_FAILED` | Steam kimliği doğrulamadı (OpenID onayı geçersiz) |
| `GEO_BLOCKED` | Ülke kısıtı |
| `SANCTIONS_MATCH` | Yaptırım listesi eşleşmesi |
| `AGE_BLOCKED` | Steam hesabı istenen yaştan küçük |
| `ACCOUNT_BANNED` | Yasaklı hesap |

### 2.29 VisitDeviceType *(T172s)*

`DESKTOP`, `MOBILE`, `TABLET` — tarayıcı metninden okunan kaba cihaz sınıfı. Metnin kendisi ziyarete yazılmaz.

### 2.30 VisitEventKind *(T172s)*

| Değer | Açıklama |
|-------|----------|
| `PAGE_VIEW` | Bir sayfa açıldı |
| `ACTION` | Katalogdaki bir düğme kullanıldı (`ActionKey`) |
| `ERROR` | Ziyaretçiye bir hata gösterildi (`Detail` = hata kodu) |
| `HIDDEN` | Site arka plana geçti |
| `VISIBLE` | Site öne geldi |
| `LEFT` | Tarayıcı ziyaretin bittiğini bildirdi (`Detail` = `CLOSED`, `STEAM`, `LOGGED_OUT`, `IDLE` ya da `ADMIN`) |
| `RETURNED` | Ziyaretçi geri döndü |

> Tarayıcı ayrıca `HEARTBEAT` gönderir (ön planda 30 sn'de bir). Satır yazılmaz; yalnız ziyaretin saatlerini ilerletir. Bu yüzden enum değeri değildir.

### 2.31 VisitEndReason *(T172s)*

| Değer | Ne zaman |
|-------|----------|
| `CLOSED` | Son sekme kapandı ya da başka siteye gidildi |
| `LOGGED_OUT` | Çıkış yapıldı |
| `IDLE` | Sekme açık bırakıldı: 30 dakikadan uzun arka planda kaldı ya da hiç dokunulmadı. Ön plandaki dokunulmama yalnız tarayıcıdan öğrenilir; sunucunun kendi kuralı arka plan içindir |
| `LOST` | Site ön plandayken yaşam işareti 2 dakikadan uzun kesildi (internet, pil, tarayıcının sekmeyi öldürmesi). Yalnız sunucu verir; tarayıcıdan gelirse `CLOSED` sayılır |
| `ADMIN` | Ziyaretçi ölçülen bir sayfadan yönetim paneline geçti ve ekranda başka Skinora sekmesi yok. Paneldeki gezinti kaydedilmez; siteye 30 dakika içinde dönerse ziyaret sürer. Panelin adresi elle yazılırsa tarayıcı nereye gidildiğini bilmez, neden `CLOSED` olur. Bitmiş ziyarete sonradan gelen `IDLE` nedeni ve saati değiştirmez |

### 2.32 PaymentOutcome *(T176)*

Kesinleşmiş bir alıcı ödemesinin (`BUYER_PAYMENT`) kalıcı sonucu (05 §12.7). Boş = henüz karar verilmedi.

| Değer | Açıklama |
|-------|----------|
| `ACCEPTED` | İşlemin ödemesi budur. Fazlası ayrıca iade edilir ya da eşik altındaysa alarm verilir |
| `REFUND_QUEUED` | Bu ödemenin tamamı için iade kaydı açıldı |
| `REFUND_BLOCKED` | İade açılamadı: net tutar eşiğin altında, iade adresi yok ya da işlemde kaynağı bilinmeyen eski bir iade var. Yöneticiye bir alarm verildi |
| `AWAITING_DECISION` | Zamanı bilinmeyen ödeme yönetici kararı bekliyor. Yalnız pazar yeri yazar; P2P'de kullanılmaz |

### 2.33 TransactionChannel *(T181)*

İşlemin satış kanalı (02 §24.1). Kanala göre ayrılan kod yalnız 05 §12.2'de sayılan yerlerdedir.

| Değer | Açıklama |
|-------|----------|
| `P2P` | Satıcının belirli bir alıcı için açtığı işlem. İlk değer ve kolonun varsayılanı: T181'den önceki bütün satırlar |
| `MARKETPLACE` | Pazar yeri siparişinden doğan işlem. Bugün hiçbir kod yazmaz (T195) |

### 2.34 PaymentTimingDecision *(T181)*

Blok zamanı bilinmeyen pazar yeri ödemesinde yöneticinin kararı (05 §12.7). P2P'de kullanılmaz; bugün hiçbir kod yazmaz (T200).

| Değer | Açıklama |
|-------|----------|
| `IN_TIME` | Ödeme süresinde yapılmış sayılır |
| `REFUND` | Ödeme geç sayılır ve iade edilir |

### 2.35 MarketplaceListingStatus *(T182)*

`IN_REVIEW` · `ACTIVE` · `RESERVED` · `CLOSED`

"Gizli" bir durum değildir (05 §12.3.1).

### 2.36 MarketplaceListingCloseReason *(T182)*

| Değer | 04 §7.15 rozeti | Satıcı yeniden açabilir mi |
|---|---|---|
| `SOLD` | Satıldı | Hayır (eşya gitti) |
| `EXPIRED` | Süresi doldu | Evet |
| `REVIEW_REJECTED` | Reddedildi + gerekçe | Hayır, yeni ilan açar |
| `ADMIN_REMOVED` | Ekibimiz kaldırdı + gerekçe | Hayır; aynı eşyanın yeni ilanı incelemeye düşer |
| `SELLER_REMOVED` | Sen kaldırdın | Evet |
| `ITEM_NOT_FOUND` | Eşya envanterinde yok | Evet (yeniden okunur) |
| `ITEM_NOT_ELIGIBLE` | Takas edilemiyor ya da doğrulanamıyor | Evet |
| `ACCOUNT_CONDITION` | Hesap koşulun sağlanmadı | Evet |
| `SELLER_REJECTED_ORDER` | Siparişi reddettin | Evet |
| `SELLER_CANCELLED_ORDER` | Onaydan sonra iptal ettin | Evet |
| `SELLER_DID_NOT_DELIVER` | Eşyayı göndermedin | Evet |
| `ORDER_CANCELLED_BY_ADMIN` | Ekibimiz siparişi iptal etti | Evet |
| `MOVED_TO_PRIVATE_SALE` | Özel satışa kondu | Evet (P2P işlemi bitince) |
| `ACCOUNT_DELETED` | — | Hayır |

### 2.37 MarketplaceOrderStatus *(T182)*

`AWAITING_SELLER` · `CONVERTED` · `CLOSED`

### 2.38 MarketplaceOrderCloseReason *(T182)*

`SELLER_NO_RESPONSE` · `SELLER_REJECTED` · `SELLER_SIDE_BLOCK` · `SELLER_INVENTORY_PRIVATE` · `BUYER_SIDE_BLOCK` · `BUYER_WITHDREW` · `ACCOUNT_RESTRICTED` · `STEAM_UNAVAILABLE` · `SELLER_LIMIT_REACHED` · `SELLER_SALES_BAN` · `SELLER_UNDER_REVIEW` · `MARKETPLACE_CLOSED` · `ADMIN_CANCELLED`. Sonuçları 05 §12.3.2.

### 2.39 MarketplaceReviewReason *(T182)*

Bit bayrağı, sayı saklanır; bir incelemenin birden çok nedeni olabilir. `PRICE_ABOVE = 1` · `PRICE_BELOW = 2` · `DORMANT_ACCOUNT = 4` · `PREVIOUSLY_REMOVED = 8` · `HIGH_VOLUME = 16`. Sonuncusu yalnız satıcı incelemesindedir.

### 2.40 MarketplaceReviewStatus *(T182)*

`PENDING` · `APPROVED` · `REJECTED` · `WITHDRAWN` (karar verilmeden ilan kapandı ya da satıcının hesabı silindi)

### 2.41 MarketplaceSellerFaultKind *(T182)*

`ORDER_REJECTED` · `SELLER_SIDE_BLOCK` · `INVENTORY_PRIVATE` · `CANCELLED_BEFORE_PAYMENT` · `NO_RESPONSE`

### 2.42 TradeEligibilitySnapshot *(T182)*

`UNKNOWN` · `ELIGIBLE` · `NOT_ELIGIBLE`

### 2.43 MarketplaceProductCategory *(T182)*

`MarketplaceProduct.Category` (04 §7.8 menüsü; 07 MK2 süzgeci ve ekran aynı sözcükleri kullanır).

| Değer | Menüdeki adı |
|---|---|
| `RIFLE` | Tüfek |
| `SNIPER_RIFLE` | Keskin nişancı |
| `PISTOL` | Tabanca |
| `SMG` | Hafif makineli |
| `HEAVY` | Ağır silah (pompalı ve makineli) |
| `KNIFE` | Bıçak |
| `GLOVES` | Eldiven |
| `OTHER` | Menüde yok; tanınmayan tür. Yalnız aramayla bulunur; hangi adın tanınmadığı loga yazılır |

### 2.44 MarketplaceItemExterior *(T182)*

`MarketplaceProduct.Exterior`.

| Değer | Steam adı |
|---|---|
| `FACTORY_NEW` | Factory New |
| `MINIMAL_WEAR` | Minimal Wear |
| `FIELD_TESTED` | Field-Tested |
| `WELL_WORN` | Well-Worn |
| `BATTLE_SCARRED` | Battle-Scarred |

### 2.45 MarketplaceRestrictedParty *(T182)*

`MarketplaceOrder.RestrictedParty`: `SELLER` · `BUYER` · `BOTH`. Yalnız yönetici görür.

### 2.46 OutboundRowRetryStatus *(T179)*

| Değer | Açıklama |
|-------|----------|
| `PROPOSED` | İstek ikinci bir admin'i bekliyor; satır değişmedi |
| `APPROVED` | Farklı bir admin onayladı; satır yeniden `PENDING` oldu |
| `REJECTED` | Reddedildi ya da geri çekildi; satır değişmedi |

> **Kaynak:** §3.8c. `OutboundRowRetry.Status` kolonu bu adı saklar (`nvarchar(20)`).

> §2.47–§2.50 hiçbir kolonda durmaz: pazar yeri olaylarının (05 §12.12) alanlarıdır. Outbox yükü enum'u tam sayı yazar, yeni değer yalnız **sona** eklenir.

### 2.47 MarketplaceListingsHiddenReason *(T183)*

`MarketplaceListingsHiddenEvent.Reason`. Ağ nedeni ve satıcının kendi yaptığı gizlenme bilerek yoktur (02 §24.7).

| Değer | Açıklama |
|-------|----------|
| `NO_RESPONSE` | Siparişe süresinde cevap verilmedi |
| `INVENTORY_PRIVATE` | Steam envanteri gizli |
| `SALES_BAN` | Satış yasağı; bitişi olayda (`HiddenUntil`) |
| `SELLER_REVIEW` | Satıcı incelemesi |
| `ACCOUNT_CONDITION` | Hesap koşulu düştü; işaret, askı ve yaptırım da bu değerdir, metin hangisi olduğunu söylemez |

### 2.48 MarketplaceReviewOutcome *(T183)*

`MarketplaceReviewResolvedEvent.Outcome`; her değer bir bildirim türü seçer: `LISTING_APPROVED` · `LISTING_REJECTED` · `LISTING_REMOVED` · `SELLER_APPROVED` · `SELLER_REJECTED`.

### 2.49 MarketplaceCapacityAlertReason *(T183)*

`MarketplaceCapacityAlertEvent.Reason` (05 §12.12 alarm tablosu).

| Değer | Alarm |
|-------|-------|
| `PAYOUT_WAITING_TOO_LONG` | Ödeme uzun bekledi |
| `REFUND_WAITING_TOO_LONG` | Aynı alarm, iade |
| `NETWORK_CLOSED_BY_QUEUE` | Ağ kuyrukla kapandı |
| `QUEUE_NOT_ADVANCING` | Sıra ilerlemiyor |
| `SALE_ABOVE_DAILY_LIMIT_POSSIBLE` | Paydan (ya da ortak tavandan) büyük satış mümkün |
| `APPROVAL_BACKLOG` | Onay bekleyen birikti |
| `FINALITY_WAIT_EXTENDED` | Kesinleşme beklemesi uzadı |
| `PAYMENT_TIME_UNKNOWN` | Ödeme zamanı bilinmiyor |
| `PAYMENT_NOT_CONFIRMED` | Ödeme kesinleşmedi |

### 2.50 MarketplacePayoutWaitReason *(T183)*

`MarketplaceCapacityAlertEvent.WaitReason`; 07 AD63 `waitReason` ile aynı değerler: `SHARE_FULL` · `SHARED_CAP_FULL` · `P2P_PENDING` · `P2P_AWAITING_APPROVAL` · `HELD_BY_STUCK_ROWS` · `SIGNER_UNAVAILABLE`.

---

## 3. Entity Tanımları

> **Tip kısaltmaları:** `guid` = uniqueidentifier, `string(N)` = nvarchar(N), `text` = nvarchar(max), `decimal(P,S)` = decimal(P,S), `int` = int, `long` = bigint, `bool` = bit, `datetime` = datetime2.

### 3.1 User

Kullanıcı profili, Steam kimliği, cüzdan adresleri ve itibar bilgileri.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `SteamId` | string(20) | UNIQUE, NOT NULL | Steam 64-bit ID |
| `SteamDisplayName` | string(100) | NOT NULL | Steam profil adı |
| `SteamAvatarUrl` | string(500) | NULL | Profil fotoğrafı URL |
| ~~`DefaultPayoutAddress`~~ / ~~`DefaultRefundAddress`~~ / ~~`PayoutAddressChangedAt`~~ / ~~`RefundAddressChangedAt`~~ | — | — | **T146'da kaldırıldı.** Ödeme ve iade adresleri ve son değişiklik zamanları ağ başına `UserWalletAddress` satırlarındadır (§3.1a); mevcut değerler `Network = TRON` satırlarına taşındı (migration `T146_UserWalletAddresses`) |
| `Email` | string(256) | NULL | Kullanıcının profil email adresi — iletişim ve hesap kurtarma amaçlı. **Email bildirim gönderimi için tek otorite `UserNotificationPreference` tablosudur** (EMAIL kanalı, ExternalId field'ı). Bu alan profil bilgisi olarak saklanır; gönderim kararı ve doğrulama durumu preference tablosundan okunur. Kullanıcı email adresini değiştirdiğinde her iki tablo da güncellenir — senkronizasyon uygulama katmanında sağlanır |
| `PreferredLanguage` | string(5) | NOT NULL, DEFAULT 'en' | UI dili (en, zh, es, tr) |
| `TosAcceptedVersion` | string(20) | NULL | Kabul edilen ToS versiyonu |
| `TosAcceptedAt` | datetime | NULL | ToS kabul tarihi |
| `MobileAuthenticatorVerified` | bool | NOT NULL, DEFAULT 0 | Steam Mobile Auth durumu |
| `SteamAccountCreatedAt` | datetime | NULL | Steam **hesabının** açılış anı (`GetPlayerSummaries.timecreated`). `CreatedAt` ile karıştırılmamalı: o platform kayıt tarihidir ve yeni-hesap işlem kotasını besler; bu ise Steam'in **15 günlük takas bekleme** kapısının verisidir (08 §2.2a). Her Steam girişinde tazelenir. NULL = **hiç yakalanmadı** (kolon bu hesaplardan sonra eklendi) ve işlem kapıları bunu "yeterince eski" DEĞİL, **bilinmiyor** olarak okur — fail-closed, çaresi bir kez yeniden giriştir |
| `CompletedTransactionCount` | int | NOT NULL, DEFAULT 0 | Tamamlanan işlem sayısı (denormalized). İki kanalı birlikte sayar; puanın girdisidir |
| `P2PCompletedTransactionCount` | int | NOT NULL, DEFAULT 0 | **T181.** Aynı sayının P2P payı (denormalized); P2P'nin uyuyan hesap kuralı buna bakar (05 §12.2 satır 6). `ReputationAggregator` ikisini birlikte yazar |
| `SuccessfulTransactionRate` | decimal(5,4) | NULL | Başarılı işlem oranı (denormalized, ör: 0.9500 = %95). Formül aşağıda |
| `CooldownExpiresAt` | datetime | NULL | İptal sonrası geçici yasak bitiş zamanı |
| `IsDeactivated` | bool | NOT NULL, DEFAULT 0 | Hesap deaktif mi (kullanıcı kaynaklı, login engellenir) |
| `DeactivatedAt` | datetime | NULL | Deaktif edilme zamanı |
| `IsSuspended` | bool | NOT NULL, DEFAULT 0 | Admin askıya alma (T105a, 02 §14.0). Deaktiften bağımsız — login serbest, fon-akışı mutation'ları reddedilir (kısıtlı oturum) |
| `SuspendedAt` | datetime | NULL | Askıya alınma zamanı |
| `SuspensionReason` | nvarchar(500) | NULL | Admin askı sebebi |
| `SuspensionExpiresAt` | datetime | NULL | Geçici blok bitişi (NULL = kalıcı; `AutoUnsuspendJob` süre dolunca kaldırır) |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CreatedAt` | datetime | NOT NULL | Hesap oluşturulma zamanı |
| `UpdatedAt` | datetime | NOT NULL | Son güncelleme zamanı |

> **Cüzdan adresi geçmişi (`WalletAddressHistory` — T105b):** `UserWalletAddress` (§3.1a, T146) yalnızca **mevcut** adresleri taşır. Bir adres değiştirildiğinde, değiştirilen (önceki) adres ayrı bir **append-only** `WalletAddressHistory` tablosuna yazılır: `Id` (bigint, IDENTITY PK), `UserId` (guid, FK → User), `Type` (string(10), `"seller"` = payout / `"buyer"` = refund), `Network` (string(20), NOT NULL — `BlockchainNetwork`; T145, adres geçmişi ağ başına; T146'dan beri değiştirilen adresin ağı), `Address` (string(50), kanonik biçim §1.4), `SetAt` (datetime, NULL — önceki adresin atanma zamanı), `CreatedAt` (datetime — değişim anı). Index: `(UserId)`, `(UserId, Network, Type)`. 06 §4.2 append-only — UPDATE/DELETE reddedilir. İlk adres tanımlaması (önceki yok) veya aynı adresin yeniden kaydı geçmiş satırı **üretmez**. Admin kullanıcı detayında (07 §9.16 `walletHistory[]`) mevcut adresler `UserWalletAddress` satırlarından (`current: true`), önceki adresler bu tablodan (`current: false`, en yeni önce) sunulur; her girişte `network` vardır (T146) — `current` saklanan bir bayrak değil, okuma anında türetilir.

> **İtibar skoru:** `CompletedTransactionCount`, `SuccessfulTransactionRate` ve `CreatedAt` (hesap yaşı) alanlarından oluşur. Denormalized field'lar işlem tamamlandığında, iptal olduğunda veya mutabakat sonu kontrolü geri alma tespit ettiğinde (REFUNDED, `DeliveryReversedAt NOT NULL` — T129) güncellenir.
>
> **SuccessfulTransactionRate formülü:**
> ```
> completed / (completed + CANCELLED_SELLER + CANCELLED_BUYER
>              + CANCELLED_TIMEOUT[TimeoutReleasedByAdminRulingAt IS NULL
>                                   AND TimeoutBlockedByCounterpartyAt IS NULL]
>              + REFUNDED[DeliveryReversedAt NOT NULL])
> ```
> - CANCELLED_ADMIN paydaya dahil **değildir** — tamamen platform kararı, kullanıcının kontrolünde değil.
> - `CANCELLED_TIMEOUT` da **bölünerek** dahil edilir (T131 doğrulaması bulgu B1, proje sahibi kararı D6, 2026-08-18). Yanlış-teslimat imzası nedeniyle bekletilen bir teslimat penceresi, admin dispute'u karara bağladığı için serbest bırakıldığında (03 §6.4, `TimeoutReleasedByAdminRulingAt NOT NULL`) ortaya `PAYMENT_RECEIVED → CANCELLED_TIMEOUT` satırı çıkar — yani aşağıdaki sorumluluk haritasının **satıcıya** yazdığı satır. Bu, admin'in `RESOLVED_FOR_SELLER` ile **açıkça akladığı** satıcıdır: satır sayılırsa 03 §6.4'ün "satıcının kaydına kusur yazılmaz" kuralı çiğnenir ve ceza **kalıcı** olur (itibarın admin düzeltme yüzeyi yoktur, skor satırlardan yeniden hesaplanır). Ayırt edici alan `TimeoutReleasedByAdminRulingAt`'tir; onu yalnız teslimat timeout turunun admin-serbest-bırakma kolu yazar. Sınıf gerekçesi CANCELLED_ADMIN ile aynıdır (02 §13): platform kararı, kullanıcı kusuru değil. Aynı dışlama **cancel cooldown** sayımında da geçerlidir (02 §14.2) — iki tüketici ayrışamaz, cooldown satıcıyı işlem açmaktan tamamen alıkoyar.
> - `REFUNDED` **bölünerek** dahil edilir (T129, proje sahibi kararı 2026-08-16). İki üreticisi kusur hakkında zıt şey söyler: admin dispute iadesi bir platform kararıdır ve CANCELLED_ADMIN ile aynı gerekçeyle dışarıda kalır; mutabakat sonu geri alması (`DeliveryReversedAt NOT NULL`) ise platformun satıcının item'ı ödeme sonrası geri aldığını **gözlemlemesidir**. Ayırt edici alan `DeliveryReversedAt`'tir; onu yalnız mutabakat yolu yazar. Formül bölünmeseydi modeldeki **en ağır dolandırıcılık** itibar skoruna hiç yansımaz, tek izi admin'in gidip okuması gereken bir fraud flag olurdu.
> - **Sorumluluk prensibi:** İptal sadece sorumlu tarafın skorunu etkiler:
>   - `CANCELLED_SELLER` → sadece satıcının paydasına eklenir
>   - `CANCELLED_BUYER` → sadece alıcının paydasına eklenir
>   - `REFUNDED` (geri alma) → sadece **satıcının** paydasına eklenir; alıcı bu senaryonun mağdurudur
>   - `CANCELLED_TIMEOUT` → timeout'un düştüğü adıma göre sorumlu taraf belirlenir. Sorumluyu belirleyen tek girdi `TransactionHistory.PreviousStatus`'tur (05 §4.4 — timeout satırını yazan yol bu alanı doldurmazsa iptal hiçbir tarafın paydasına yazılmaz):
>     - Alıcı kabul timeout'u (adım 2, `PreviousStatus = CREATED`) → alıcı
>     - Satıcı hazırlık onayı timeout'u (adım 3, `PreviousStatus = ACCEPTED`) → satıcı
>     - Ödeme timeout'u (adım 4, `PreviousStatus = SELLER_CONFIRMED`) → alıcı
>     - Teslimat timeout'u (adım 6–7, `PreviousStatus = PAYMENT_RECEIVED`) → **satıcı**, **ancak** `TimeoutReleasedByAdminRulingAt IS NULL` **ve** `TimeoutBlockedByCounterpartyAt IS NULL` ise. Biri doluysa satır **hiçbir tarafa** yazılmaz (T131 B1 · 08 §2.2a — yukarıdaki formül maddesi). Aynı ikinci koşul `ACCEPTED` çıkışlı timeout için de geçerlidir: alıcının hesabı takas edemiyorsa satıcının hazırlık onayı zaten reddedilirdi
>
>   > **v3.0 notu (T119):** Teslimat adımının sorumlusu custodial modelde **alıcıydı** — platformun gönderdiği teslim trade offer'ını kabul etmeyen taraf oydu. P2P'de trade'i satıcı gönderir, dolayısıyla gecikme de satıcıya yazılır (02 §3.1 tablosu, 02 §13 "Teslim etmeme etkisi"). Adım 3'ün adı da değişti: "satıcı trade offer'ı" değil, **hazırlık onayı** (03 §2.3). Sorumlu taraf adım 3'te değişmedi.
>
> **Composite reputationScore formülü (02 §13):**
> ```
> reputationScore =
>   IF (accountAgeDays < reputation.min_account_age_days)
>      OR (CompletedTransactionCount < reputation.min_completed_transactions)
>      OR (SuccessfulTransactionRate IS NULL)
>     → null
>   ELSE
>     → ROUND(SuccessfulTransactionRate × 5, 1)
> ```
> - **Tip:** `decimal(2,1)` aralık `[0.0, 5.0]`, 1 ondalık basamak. API kontratında nullable (`reputationScore: 4.8 | null`).
> - **Yuvarlama:** `MidpointRounding.ToZero` (8.3 §8.3 finansal hesaplama kuralıyla uyumlu — kesme/truncation, sıfıra doğru yuvarla). Örnek: `0.964 × 5 = 4.82 → 4.8`.
> - **Eşik kaynakları (SystemSetting):**
>   - `reputation.min_account_age_days` — int, default `30`, kategori `reputation`. Yeni hesap koruması: hesap yaşı eşiği.
>   - `reputation.min_completed_transactions` — int, default `3`, kategori `reputation`. İstatistiksel anlamlılık: minimum işlem sayısı.
> - **Hesaplama yeri:** Composite skor **denormalized değildir** — User entity'sinde alan olarak tutulmaz. Read path'te (`UserProfileService` ve diğer DTO mapper'lar) `CompletedTransactionCount`, `SuccessfulTransactionRate` ve `CreatedAt` üzerinden runtime hesaplanır. Sebep: eşikler değişebilir (admin SystemSetting), denormalized değer drift'e girer.
> - **Wash trading etkisi:** §3.1 wash trading penceresi `SuccessfulTransactionRate` paydasını etkiler — composite skor zincirleme bu filtreyi devralır (ek mantık gerekmez).

> **Örnek hesaplamalar:**
>
> | Senaryo | CompletedTx | rate | accountAge | reputationScore |
> |---|---|---|---|---|
> | Tipik aktif kullanıcı | 24 | 0.9600 | 6 ay | 4.8 |
> | Mükemmel kullanıcı | 50 | 1.0000 | 1 yıl | 5.0 |
> | Yeni başlayan | 5 | 0.8000 | 3 ay | 4.0 |
> | Az işlem | 2 | 1.0000 | 1 yıl | null (CompletedTx < 3) |
> | Yeni hesap | 5 | 1.0000 | 10 gün | null (accountAge < 30 gün) |
> | Hiç işlem yok | 0 | NULL | 6 ay | null (rate NULL) |
> | Düşük başarı | 10 | 0.5000 | 1 yıl | 2.5 |

### 3.1a UserWalletAddress *(T146)*

Kullanıcının ağ başına kayıtlı ödeme (`PAYOUT`) ve iade (`REFUND`) adresi (§1.4; 02 §12). Kullanıcı başına ağ başına her türden en çok bir satır. Adres değişince satır yerinde güncellenir, eski adres `WalletAddressHistory`'ye eklenir (§3.1 notu).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `UserId` | guid | FK → User, NOT NULL | |
| `Network` | string(20) | NOT NULL | `BlockchainNetwork` (§2.25). Veritabanı DEFAULT'u yok |
| `Type` | string(10) | NOT NULL | `WalletAddressType` (§2.26): `PAYOUT` / `REFUND`. Veritabanı DEFAULT'u yok |
| `Address` | string(50) | NOT NULL | Kanonik biçim (§1.4): EVM küçük harf, TRON base58 dokunulmadan. Kayıtta ağın doğrulayıcısından geçer (TRON base58check; Ethereum EIP-55 — 07 §1.3) |
| `ChangedAt` | datetime | NULL | Son kayıt zamanı — o ağ ve türün cooldown penceresinin başlangıcı (`wallet.payout_address_cooldown_hours` / `wallet.refund_address_cooldown_hours`, 02 §12.3). Her kayıtta (aynı adresin yeniden kaydı dahil) güncellenir — **T172i:** kullanıcının o türde hiçbir ağda adresi yokken yaptığı ilk kayıt hariç (02 §12.3 cooldown'u "değişiklik sonrası" kurar; ilk kayıt değişiklik değildir). NULL iki durumda: türünün ilk adresi (hiç değişmedi) ve değişiklik takibinden (T34) önce kaydedilmiş, T146 migration'ıyla taşınmış adres — ikisinin de cooldown'u yoktur (öneriyle kaydedildi — ⚠) |
| `CreatedAt` | datetime | NOT NULL | Taşınan satırda `COALESCE(eski *ChangedAt, User.CreatedAt)` |
| `UpdatedAt` | datetime | NOT NULL | |
| `RowVersion` | rowversion | NOT NULL | Eşzamanlı güncelleme koruması (`BaseEntity`) |

> **Anahtarlar:** UNIQUE `(UserId, Network, Type)`; index `(Network, Address)` (çoklu hesap eşleşmesi ve retroaktif yaptırım taraması). Silme: §1.3 "Kullanıcı verisi" — hesap silmede satırlar silinir (§6.2).
>
> **Okuyanlar (T146):** profil (07 §5.1 `wallets[]`; eski `sellerWalletAddress` / `refundWalletAddress` alanları TRON satırlarıdır), `GET /auth/me` `hasSellerWallet` / `hasRefundWallet` (herhangi bir ağda), işlem oluşturma (kabul edilen her ağın `PAYOUT` adresi ve cooldown'u — T147), uygunluk (herhangi bir ağda kullanılabilir `PAYOUT` adresi — T147), kabul (seçilen ağın `REFUND` cooldown'u — T147), giriş ve retroaktif yaptırım kontrolü (her satır kendi ağında), çoklu hesap tespiti (aynı ağ, aynı tür, aynı adres), admin kullanıcı detayı (07 §9.16).
>
> **Yeniden onay (T147):** bir satırı değiştirmek **ve** kullanıcının başka bir ağda aynı türde satırı varken yeni bir ağa ilk satırını eklemek `X-ReAuth-Token` ister (02 §12.3, 11 §F8 T146 kararı xv).
>
> **Migration (`T146_UserWalletAddresses`):** tablo oluşturulur → `Users`'taki boş olmayan her `DefaultPayoutAddress` / `DefaultRefundAddress` bir `TRON` satırı olur (`ChangedAt` = eski `*ChangedAt`) → dört kolon ve iki index düşer. **Down** TRON dışı satır varsa `THROW 50146` ile reddeder; yoksa TRON satırlarını kolonlara geri yazar.

### 3.2 UserLoginLog

IP ve cihaz parmak izi kaydı — çoklu hesap tespiti ve güvenlik audit'i için.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | long | PK, IDENTITY | |
| `UserId` | guid | FK → User, NOT NULL | |
| `IpAddress` | string(45) | NOT NULL | IPv4 veya IPv6 |
| `DeviceFingerprint` | string(256) | NULL | Cihaz parmak izi hash'i |
| `UserAgent` | string(500) | NULL | Browser user agent |
| `HasVpnSignal` | bool | NOT NULL, DEFAULT 0 | T83 destekleyici sinyal — login anında IP adresi Tor exit node listesindeyse `true`. Tek başına engelleme sebebi değildir; gelecekteki fraud kuralları bu alanı tüketir (02 §21.1) |
| `CountryCode` | char(2) | NULL | **T172s** — giriş anındaki ülke (ISO 3166-1 alfa-2; ülke kısıtıyla aynı çözücü, `ICountryResolver`). Bilinmiyorsa ve T172s'ten eski satırlarda NULL |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CreatedAt` | datetime | NOT NULL | Login zamanı |

### 3.3 RefreshToken

JWT refresh token — session yönetimi ve token rotation.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `UserId` | guid | FK → User, NOT NULL | |
| `Token` | string(256) | UNIQUE, NOT NULL | Refresh token'ın SHA-256 hash'i — plain text saklanmaz, DB breach'e karşı koruma |
| `ExpiresAt` | datetime | NOT NULL | Geçerlilik süresi |
| `IsRevoked` | bool | NOT NULL, DEFAULT 0 | İptal edildi mi |
| `RevokedAt` | datetime | NULL | İptal zamanı |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `ReplacedByTokenId` | guid | FK → RefreshToken (self), NULL | Token rotation — yeni token'ın ID'si |
| `DeviceInfo` | string(256) | NULL | Cihaz bilgisi |
| `IpAddress` | string(45) | NULL | Login IP adresi |
| `CreatedAt` | datetime | NOT NULL | Oluşturulma zamanı |

### 3.4 UserNotificationPreference

Kullanıcının bildirim kanalı tercihleri ve dış hesap bağlantıları.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `UserId` | guid | FK → User, NOT NULL | |
| `Channel` | int | NOT NULL | Enum: NotificationChannel |
| `IsEnabled` | bool | NOT NULL, DEFAULT 0 | Kanal aktif mi |
| `ExternalId` | string(256) | NULL | Email adresi, Telegram chat ID, Discord user ID |
| `VerifiedAt` | datetime | NULL | Bağlantı doğrulama zamanı |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CreatedAt` | datetime | NOT NULL | |
| `UpdatedAt` | datetime | NOT NULL | |

> **Kısıt:** UserId + Channel çifti unique olmalı (aktif kayıtlar arasında — `WHERE IsDeleted = 0`).
>
> **Hesaplar arası sahiplik invariantı:** Aynı dış kanal hedefi (Channel + ExternalId) aktif kayıtlar arasında yalnızca tek hesaba bağlı olabilir — `UNIQUE(Channel, ExternalId) WHERE IsDeleted = 0 AND ExternalId IS NOT NULL`. Bu kural: (1) aynı email/Telegram/Discord hedefinin birden fazla hesabın bildirimini almasını önler, (2) verification/unlink akışlarında "bu kanal kime ait?" sorusunu tek cevaba indirir, (3) multi-account abuse tespitinde güçlü bir sinyal sağlar. Kullanıcı dış kanalını başka hesaba bağlamak isterse önce mevcut hesaptaki bağlantıyı kaldırmalıdır.

---

### 3.5 Transaction

İşlem yaşam döngüsünün merkezi entity'si. Item snapshot, fiyat, durum, taraflar ve timeout bilgilerini içerir.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| **Kimlik** | | | |
| `Id` | guid | PK | |
| `Status` | int | NOT NULL | Enum: TransactionStatus |
| **Taraflar** | | | |
| `SellerId` | guid | FK → User, NOT NULL | Satıcı |
| `BuyerId` | guid | FK → User, NULL | Alıcı — kabul edilene kadar null |
| `Channel` | string(20) | NOT NULL, DEFAULT `P2P` | **T181.** Enum: `TransactionChannel` (§2.33) |
| `PaymentGraceEndsAt` | datetime | NULL | **T181.** Pazar yeri: kesinleşme payının sonu (05 §12.7). P2P'de NULL |
| `DeliveryTimeoutMinutes` | int | NULL | **T181.** Pazar yeri: siparişte sabitlenen gönderim süresi. P2P'de NULL = `delivery_timeout_minutes` ayarı |
| `PayoutReleasedAt` | datetime | NULL | **T181 ⚠ PARA.** Pazar yeri: ödeme payında yer açıldığı an (05 §12.10). P2P'de NULL. Bugün hiçbir kod okumaz ve yazmaz (T201) |
| `BuyerIdentificationMethod` | int | NOT NULL | Enum: BuyerIdentificationMethod |
| `TargetBuyerSteamId` | string(20) | NULL | Yöntem 1: Hedef alıcının Steam ID'si |
| `InviteToken` | string(64) | NULL, UNIQUE | Yöntem 2: Açık link token'ı |
| **Item Snapshot** | | | |
| `ItemAssetId` | string(20) | NOT NULL | Satıcının orijinal Steam asset ID'si — işlem oluşturma anında snapshot |
| `ItemClassId` | string(20) | NOT NULL | Steam class ID |
| `ItemInstanceId` | string(20) | NULL | Steam instance ID |
| `ItemName` | string(256) | NOT NULL | Item adı |
| `ItemIconUrl` | string(500) | NULL | Item görseli URL |
| `ItemExterior` | string(50) | NULL | Wear durumu (Factory New vb.) |
| `ItemType` | string(100) | NULL | Item türü (Rifle, Knife vb.) |
| `ItemInspectLink` | string(500) | NULL | CS2 inspect linki |
| **Item Asset Lineage** | | | |
| `DeliveredBuyerAssetId` | string(20) | NULL | Alıcıda tespit edilen asset ID — **best-effort audit alanı**. Yalnız envanter kanıtı üretilebildiğinde dolar; alıcı onayıyla kapanan işlemlerde NULL kalabilir (§8.4) |
| **Fiyat & Komisyon** | | | |
| `StablecoinType` | int | NOT NULL | Enum: StablecoinType (F8 hedefinde yeni işlemler daima `USDT` — §2.2) |
| `Network` | int | NULL | Enum: BlockchainNetwork (§2.25; T145). Alıcının ödediği ağ — kabul anında ilanın seçeneklerinden (§3.5b) biri olarak set edilir (T147), sonra değişmez; kabulden önce NULL, kabulden sonra NOT NULL (`CK_Transactions_Network_Accepted`). İşlemin `PaymentAddress`, `BlockchainTransaction` ve `SellerPayoutIssue` satırları aynı ağı taşır (11 §F8 K3, §1.4) |
| `Price` | decimal(18,6) | NOT NULL | Satıcının belirlediği fiyat |
| `CommissionRate` | decimal(5,4) | NOT NULL | Oluşturma anındaki komisyon oranı (snapshot) |
| `CommissionAmount` | decimal(18,6) | NOT NULL | ROUND(Price × CommissionRate, 2, ToZero) — kuruşa aşağı kesilir, değer her zaman 2 ondalıklı (T144, §8.3) |
| `NetworkFeeAmount` | decimal(18,6) | NULL | **T149 (11 §F8 K8, §1.4).** Alıcının ağ ücreti satırı — kabul anında bir kez sabitlenir, sonradan düzeltilmez. TRON: `YUKARI_2(sweep maliyeti SUN ÷ 10⁶ × TRX/USDT × (1 + blockchain.tron.network_fee_buffer_ratio))`, tahmin alınamazsa `blockchain.tron.network_fee_fallback_usdt`; Ethereum: `0`. Kabulden önce NULL; T149 öncesi kabul edilmiş satırlar `0`. CHECK `CK_Transactions_NetworkFeeAmount_NonNegative` |
| `TotalAmount` | decimal(18,6) | NOT NULL | Price + CommissionAmount (rounding sonrası toplam) — her zaman 2 ondalıklı (T144, §8.3). **T149:** kabul anında `Price + CommissionAmount + NetworkFeeAmount` olarak yeniden yazılır (TRON'da ağ ücreti satırı dahil, Ethereum'da değişmez); toplam yine 2 ondalıklıdır ve `PaymentAddress.ExpectedAmount`'a o hâliyle geçer |
| `MarketPriceAtCreation` | decimal(18,6) | NULL | Oluşturma anındaki piyasa fiyatı (fraud kontrolü için) |
| **Cüzdan Adresleri (Snapshot)** | | | |
| `SellerPayoutAddress` | string(50) | NULL | Satıcının seçilen ağdaki ödeme adresi. Satıcının kabul ettiği her ağın adresi oluşturma anında `TransactionNetworkOption`'da (§3.5b) sabitlenir; bu kolon kabul anında seçilen ağın satırından kopyalanır ve o zamana kadar NULL'dır (T147). Kabulden sonra NOT NULL (`CK_Transactions_Network_Accepted`). T147 öncesi oluşturulmuş açık ilanlarda dolu kalır (aynı değer) |
| `BuyerRefundAddress` | string(50) | NULL | Alıcının iade adresi — kabul anında, F8 hedefinde **seçilen ağ için**, sabitlenir. **Hedef kural (11 §F8 K9):** bütün iadelerin tek hedefidir — kabul edilmiş ödemenin iadesi (`BUYER_REFUND`) ve reddedilen ödeme iadeleri (eksik/fazla tutar, yanlış token, gecikmeli ödeme, fazladan transfer). Eski kural (T110-K1) reddedilen ödemeleri paranın geldiği adrese döndürüyordu; **T147'de uygulandı**: reddedilen ödeme iadeleri de bu adrese gider (02 §4.4 notu, normatif kaynak 08 §3.4 "Refund politikası") |
| **Timeout** | | | |
| `PaymentTimeoutMinutes` | int | NOT NULL | Satıcının seçtiği ödeme timeout süresi |
| `AcceptDeadline` | datetime | NULL | Alıcı kabul son tarihi |
| `SellerConfirmDeadline` | datetime | NULL | Satıcı hazırlık onayı son tarihi (v3.0: eski `TradeOfferToSellerDeadline`) |
| `PaymentDeadline` | datetime | NULL | Ödeme son tarihi |
| `DeliveryDeadline` | datetime | NULL | Satıcının item'ı teslim etmesi için son tarih (v3.0: eski `TradeOfferToBuyerDeadline`). Satıcı non-delivery riskine karşı tek zaman sınırı — dolduğunda iptal uygulanmadan önce bir teslimat doğrulama turu çalışır (05 §4.4) |
| `TimeoutFrozenAt` | datetime | NULL | Bakım/kesinti/blockchain degradasyonu — dondurma başlangıcı (null = aktif) |
| `TimeoutFreezeReason` | int | NULL | Enum: TimeoutFreezeReason (MAINTENANCE, STEAM_OUTAGE, BLOCKCHAIN_DEGRADATION, EMERGENCY_HOLD) |
| `TimeoutRemainingSeconds` | int | NULL | Freeze anında kalan süre (saniye). Resume'da bu süre ile yeni job schedule edilir (05 §4.4) |
| **Emergency Hold** | | | |
| `IsOnHold` | bit | NOT NULL, DEFAULT 0 | Emergency hold aktif mi — state değişmez, flag olarak çalışır (05 §4.5) |
| `EmergencyHoldAt` | datetime | NULL | Admin emergency hold başlangıcı (null = hold yok) |
| `EmergencyHoldReason` | string(500) | NULL | Hold sebebi (zorunlu) |
| `EmergencyHoldByAdminId` | guid | FK → User, NULL | Hold uygulayan admin |
| `PreviousStatusBeforeHold` | int | NULL | Hold uygulandığı andaki state (audit amaçlı). Flag-based modelde status değişmediği için operasyonel olarak kullanılmaz, ancak hold geçmişi için kayıt tutar (05 §4.5) |

> **Emergency hold ve timeout freeze ilişkisi (05 §4.5):** Emergency hold, timeout freeze mekanizmasının özel bir türüdür. Hold uygulandığında `TimeoutFreezeReason = EMERGENCY_HOLD` set edilir ve standart freeze akışı işler (timeout durur, `TimeoutRemainingSeconds` kaydedilir). Ek olarak `IsOnHold = true` flag'i state machine guard'ını ve kullanıcı aksiyonlarını engeller — bu, sıradan freeze'in yapmadığı ek katmandır. Hold kaldırıldığında `IsOnHold = false` yapılır ve standart freeze resume mekanizması devreye girer. Ayrı Emergency Hold field'ları (`EmergencyHoldAt`, `EmergencyHoldReason`, `EmergencyHoldByAdminId`, `PreviousStatusBeforeHold`) admin audit ve operasyonel ihtiyaçlar için tutulur.
| `PaymentTimeoutJobId` | string(50) | NULL | Hangfire ödeme timeout job ID'si — iptal/freeze'de silinir (09 §13.3) |
| `TimeoutWarningJobId` | string(50) | NULL | Hangfire timeout uyarı job ID'si — **yalnızca SELLER_CONFIRMED (ödeme aşaması)** için geçerlidir. Diğer aşamalar poller ile çalışır, ayrı warning job kullanmaz. İptal/freeze'de silinir (09 §13.3) |
| `TimeoutWarningSentAt` | datetime | NULL | Timeout uyarısı gönderildi mi — **yalnızca SELLER_CONFIRMED (ödeme aşaması)** için geçerlidir. Çift uyarı engeli (09 §13.3). **Reset kuralı:** SELLER_CONFIRMED'a her girişte (ilk giriş veya freeze resume sonrası) NULL'a resetlenir — önceki aşamadan kalma stale değer taşınmaz |
| **İptal** | | | |
| `CancelledBy` | int | NULL | Enum: CancelledByType |
| `CancelReason` | string(500) | NULL | İptal sebebi (zorunlu) |
| **Dispute** | | | |
| `HasActiveDispute` | bool | NOT NULL, DEFAULT 0 | Aktif dispute var mı |
| **Teslimat Doğrulama (v3.0)** | | | |
| `BuyerTradeUrl` | string(500) | NULL | Alıcının Steam trade URL'i — kabul anında sabitlenir, satıcıya hazır bağlantı olarak gösterilir (02 §2.2) |
| `SellerReadyConfirmedAt` | datetime | NULL | Satıcının hazırlık onayı verdiği an — SELLER_CONFIRMED ve sonrası NOT NULL |
| `BuyerBaselineClassCount` | int | NULL | Alıcının envanterinde bu `(ClassId, InstanceId)` çiftinden kaç adet bulunduğu — SELLER_CONFIRMED'a girerken alınan referans anlık görüntü |
| `BuyerBaselineAssetIds` | string(400) | NULL | Aynı anlık görüntüdeki **bu sınıfa ait** asset ID listesi (JSON dizi) — teslim edilen asset'i (`DeliveredBuyerAssetId`) adlandırmak için. Sığmazsa kırpılır; kırpılma teslimat kararını etkilemez, çünkü kararı `BuyerBaselineClassCount` verir |
| `BuyerBaselineClassIds` | string(max) | NULL | Aynı anlık görüntüdeki alıcı envanterinin **tüm** benzersiz `ClassId` kümesi (JSON dizi) — yanlış item tespitinin referans noktası (T130, 03 §6.3). Sınıf-kapsamlı olan yukarıdaki iki kolon farklı bir sınıfın gelişini göremez; yanlış item ise tanımı gereği farklı bir sınıftır. **Kırpılmaz:** düşen her sınıf sonradan "yeni geldi" diye okunur ve bu, satıcı hakkında uydurulmuş bir iddiadır |
| `BuyerBaselineCapturedAt` | datetime | NULL | Anlık görüntünün alındığı an. NULL ise alıcı envanteri okunamamıştır → envanter kanıtı yolu kapalıdır, yalnız alıcı onayı geçerlidir. Yukarıdaki dört baseline kolonu **birlikte yazılır**: bu kolon NULL iken diğerleri de anlamsızdır |
| **Eşya izi ve takas koruması (T172g, 02 §9.2, 05 §4.4a)** | | | |
| `ItemCertificate` | string(2048) | NULL | İlan okumasındaki ham "Item Certificate" hex'i (`asset_properties` `propertyid 6`) — yalnız denetim; karar `ItemTraceKey`'e bakar. Üst sınır `ItemCertificateDecoder.MaxHexLength` |
| `ItemTraceKey` | string(1024) | NULL | İlan izi (`ItemTrace`): `defindex` + `paintindex` + aşınma float32 **bitleri** + `paintseed` (+ varsa çıkartma ve anahtarlıklar). `itemid`, `inventory`, `killeater` ve isim etiketi izde yoktur. **NULL = izsiz**; yeni ilanda izsiz eşya reddedilir (`ITEM_NOT_TRACEABLE`), NULL yalnız T172g öncesi satırlarda kalır |
| `ItemTraceConfirmedAt` | datetime | NULL | Hazır-onayındaki taze satıcı okumasında iz ilan izine eşit çıktığı an. `ItemTraceKey` NULL iken NULL (CHECK) |
| `BuyerTraceBaselineAt` | datetime | NULL | Hazır-onayında alıcının teklif listesinin (bağlam 2 + 16) **okunabildiği** an — iz yolunun alıcı referansı. NULL ise iz yolu açılmaz (`NoDeliveryReference`) |
| `BuyerTraceAlreadyHeldAt` | datetime | NULL | Taban okumasında aynı iz alıcıda **zaten vardı** — otomatik teslim ve otomatik mutabakat bu işlemde kapalı, karar admin'de. Doluysa `BuyerTraceBaselineAt` dolu (CHECK) |
| `BuyerTraceFirstSeenAt` | datetime | NULL | Tabandan sonra iz alıcıda ilk kez (tek eşleşmeyle) görüldüğü teslim turu |
| `BuyerTraceFirstSeenContext` | int | NULL | O görüşün bağlamı: 16 (takas korumalı) ya da 2 (açık). `IN (2, 16)` (CHECK). "Satıcıdan gidiş görüldü" kanıtlarından biridir (geri alma imzası) |
| `SettlementUnprotectedFirstSeenAt` | datetime | NULL | Mutabakatta iz alıcının **korumasız** bağlamında (2) ilk görüldüğü okuma. İkinci görüş bundan en az `settlement.unprotected_second_sighting_minutes` sonra olmalı; iz 16'ya dönerse NULL'a sıfırlanır. Anomaliden (aşağıda) sonraki ilk temiz bağlam-2 görüşünde o okumaya yeniden yazılır |
| `SettlementSightingsCompletedAt` | datetime | NULL | (T172r, migration `T172r_SettlementFastPoll`) İki korumasız görüş `PayoutEligibleAt`'ten **önce** tamamlandıysa ikinci görüşün okuması. Dolu satır yeniden okunmaz; `PayoutEligibleAt` gelince `SettlementVerifiedAt` damgalanır (alıcı eşyayı arada taşımış olsa da). Çift süre bitiminde ya da sonra tamamlanırsa NULL kalır (05 §4.4a) |
| `SettlementAnomalySeenAt` | datetime | NULL | Mutabakatta süren anormal okuma dizisinin (ikiz iz, iz alıcıda yok) ilk okuması. Anomali yapışkan eskalasyona ancak bu damgadan en az `settlement.unprotected_second_sighting_minutes` sonra hâlâ sürüyorsa döner (T172r); temiz okuma NULL'lar, okunamayan tur dokunmaz (T172g doğrulama tur 1, B-1/B-4; 05 §4.4a) |
| `BuyerTradeUrlInvalidSince` | datetime | NULL | Steam alıcının takas bağlantısını ilk geçersiz saydığı an; alıcı `PUT /transactions/:id/buyer-trade-url` (07 §7.6c) ile yenisini kaydedince NULL'lanır. Alıcı arayüzünde `BuyerTradeUrlNotice`'i açar (04 §7.3) |
| `BuyerTradeUrlInvalidNotifiedAt` | datetime | NULL | Alıcıya son `BUYER_TRADE_URL_INVALID` bildiriminin gittiği an — en çok 24 saatte bir hatırlatma |
| `DeliveryUnreadableAlertedAt` | datetime | NULL | Teslim süresi dolmuş, eşya satıcıdan gitmiş ve alıcı tarafı `settlement.unreadable_escalation_hours` boyunca okunamamışken admin'e **bir kez** uyarı (`DELIVERY_BUYER_UNREADABLE`) gittiği an. Yalnız görünürlük: para parkta kalır, `SettlementEscalationReason`'a yazılmaz |
| `BuyerConfirmedReceiptAt` | datetime | NULL | Alıcının "teslim aldım" onayını verdiği an |
| `DeliveryVerifiedAt` | datetime | NULL | Teslimatın doğrulandığı an — ITEM_DELIVERED ve sonrası NOT NULL |
| `DeliveryEvidence` | int | NOT NULL, DEFAULT 0 | Enum (flags): `DeliveryEvidence`. Teslimatın hangi kanıtlarla doğrulandığı. Durum geçiş guard'ı bu alana bakar |
| `DeliveryPolledAt` | datetime | NULL | Teslimat süresi içindeki taramanın (`DeliveryPollingJob`, `P2P-DeliveryPollingJob`) bu satıra **en son ne zaman baktığı**. Her incelenen satıra okumadan önce yazılır. `DeliveryRoundAt`'tan bilinçli olarak ayrı: tarayıcı o kolonla yeniden incelemeyi kısıtlıyor ve süre bitmeden bir dakika önce yazılan bir tarama damgası, iptal edebilen süre sonu turunu bir tam bekleme aralığı geciktirirdi. Karar girdisi **değildir** |
| `DeliveryRoundAt` | datetime | NULL | Teslimat timeout doğrulama turunun bu satıra **en son ne zaman baktığı** (T127). Her turda yazılır — sonuca varmayan turlar dahil. `DeadlineScannerJob` teslimat penceresini bu kolona göre (NULL'lar önce) sıralar: beş verdict'ten üçü satırı `PAYMENT_RECEIVED` ve süresi kalıcı dolmuş bırakır, dolayısıyla deadline sırası bu satırların pencereyi kalıcı işgal etmesi demektir. Karar girdisi **değildir**, yalnız sıralama/aralık alanıdır |
| `TimeoutReleasedByAdminRulingAt` | datetime | NULL | Teslimat timeout'unun iptale gitmesine **admin dispute kararının** izin verdiği an (T131 doğrulaması bulgu B1). Yalnız yanlış-teslimat imzasıyla bekletilen satırın serbest bırakılma kolu yazar (03 §6.4); kanıtla ispatlanmış olağan teslimat timeout'unda ve diğer üç fazda **NULL** kalır. Tek işlevi `CANCELLED_TIMEOUT`'un iki üreticisini ayırmaktır: doluysa satır **ne itibar formülüne ne cooldown sayımına** girer (§3.1, 02 §14.2), çünkü kaydettiği şey admin'in satıcıyı **akladığı** karardır — CANCELLED_ADMIN ile aynı sınıf (02 §13). `DeliveryReversedAt`'in ikizi: orada da tek status'ün iki üreticisi kusur hakkında zıt şey söylüyor ve ayrım satırda taşınıyor. Karar girdisi **değildir** — hiçbir para kapısı okumaz |
| `TimeoutBlockedByCounterpartyAt` | datetime | NULL | Süresi dolan tarafın **karşı tarafın Steam hesabı** yüzünden hareket edemediği an (08 §2.2a). `TimeoutReleasedByAdminRulingAt` ve `DeliveryReversedAt`'in üçüncü kardeşi, aynı sebeple: `ACCEPTED`/`PAYMENT_RECEIVED` çıkışlı `CANCELLED_TIMEOUT` §3.1 uyarınca **satıcıya** yazılır ve bu kolon olmadan "satıcı göndermedi" ile "satıcı gönderEMEZDİ" ayırt edilemiyordu — 2026-09-02 provasında alıcının hesabı limited'dı, takas en baştan imkânsızdı. Yalnız **olumlu bulguda** yazılır (Steam soruldu ve karşı tarafın takas edemediğini söyledi); okunamayan cevap NULL bırakır, yoksa herhangi bir Steam kesintisi gerçek teslim etmemeyi de silerdi. Doluysa satır **ne itibara ne cooldown'a** girer |
| **Mutabakat (v3.0)** | | | |
| `PayoutEligibleAt` | datetime | NULL | Satıcı ödemesinin yapılabileceği en erken an = `ItemDeliveredAt` + mutabakat süresi (`payout_settlement_days`, varsayılan **7 gün**, T172g öncesi 8). ITEM_DELIVERED girişinde hesaplanır ve o geçişin **guard koşuludur** (T129): kolonu yazmayan bir çağıran teslimatı gerçekleştiremez, çünkü kapı yalnız kapattığı yolu değil koruduğu değerin yazarlarını da denetlemelidir. Steam'in 7 günlük takas korumasını kapsar (02 §4.5.1). **T172g:** artık "bekleme bitti" değil, **"teklif listesinin sık okunmaya başladığı an"** anlamındadır: ödeme için iz ayrıca korumasız bağlamda iki ayrı okumada görülmelidir (`SettlementUnprotectedFirstSeenAt`); `SETTLEMENT_PROTECTION_OVERDUE` bu anın üstüne 48 saat ekler (bu sürede doğrulanmayan her bekleme admin'e bir kez düşer) |
| `SettlementVerifiedAt` | datetime | NULL | Mutabakat sonu kontrolünün yapıldığı an — item'ın hâlâ alıcıda olduğu doğrulandığında damgalanır (T172g: izi alıcının korumasız bağlamında, en az 10 dk arayla iki ayrı okumada görüldüğünde — `SettlementTraceDecision` `Verified`; `PayoutEligibleAt`'ten önce asla, T172r). COMPLETED geçişinin ön koşulu; ayrıca satıcı payout'u ve depozit sweep'i bu damgayı bekler (T129) |
| `DeliveryReversedAt` | datetime | NULL | Trade geri alma tespit edildiği an. Doluysa satıcıya ödeme yapılmaz; işlem REFUNDED olur. Aynı zamanda REFUNDED'ın iki üreticisini ayıran alandır: doluysa kanıtlanmış satıcı kusuru (itibar formülüne girer, §3.1), boşsa admin dispute kararı (girmez) |
| `SettlementCheckedAt` | datetime | NULL | Mutabakat kontrolünün bu satıra **en son ne zaman baktığı** (T129). `DeliveryRoundAt`'ın ikizi ve aynı gerekçeyle var: envanteri okunamayan satır süresiz uygun kalır, dolayısıyla `PayoutEligibleAt` sırası en eski okunamayan satırların pencereyi kalıcı işgal etmesi demektir. Job bu kolona göre (NULL'lar önce) sıralar. Karar girdisi **değildir** |
| `SettlementEscalatedAt` | datetime | NULL | Mutabakat kontrolünün işlemi admin'e devrettiği an (T129). Sebepler (T172g ile genişledi — gerekçe kodları `SettlementEscalationReason`'da): envanter `settlement.unreadable_escalation_hours` boyunca okunamadı; teslimat ölçülebilir bir referans bırakmadı (ne `DeliveredBuyerAssetId` ne alıcı baseline'ı üretildi — bu sebep eşik **beklemeden ilk turda** eskale eder, çünkü karar girdisi sonradan da doğmaz, T129 düzeltme turu); item alıcıdan ayrıldı ama satıcıya döndüğü kanıtlanamadı; ya da geri alma imzası otomatik iade kapısı kapalıyken oluştu. T172g: eşya izsiz (`SETTLEMENT_UNTRACEABLE_ITEM`); iz hazır-onay tabanında alıcıda zaten vardı (`SETTLEMENT_TRACE_ALREADY_HELD`); alıcıda aynı izli birden çok eşya (`SETTLEMENT_TRACE_AMBIGUOUS`); mutabakat `PayoutEligibleAt` + `settlement.protection_overdue_hours` geçtiği hâlde hâlâ doğrulanmadı — nedeni ne olursa olsun: iz hâlâ korumalı bağlamda, ikinci görüş tamamlanmadı ya da anormal ve temiz okumalar dönüşümlü (`SETTLEMENT_PROTECTION_OVERDUE`; doğrulama tur 2, S1); iz korumasız bağlamda görüldükten sonra kayboldu (`SETTLEMENT_AMBIGUOUS_DEPARTURE`). Hangi sebeple devredildiği `SettlementEscalationReason`'da tutulur. Idempotency işareti — admin bir kez haberdar edilir, her turda değil |
| `SettlementEscalationReason` | string(64) | NULL | Eskalasyonun gerekçe kodu (T129): `SETTLEMENT_UNREADABLE`, `SETTLEMENT_NO_DELIVERY_REFERENCE`, `SETTLEMENT_AMBIGUOUS_DEPARTURE`, `SETTLEMENT_REVERSAL_GATED` ve T172g ile `SETTLEMENT_UNTRACEABLE_ITEM`, `SETTLEMENT_TRACE_ALREADY_HELD`, `SETTLEMENT_TRACE_AMBIGUOUS`, `SETTLEMENT_PROTECTION_OVERDUE` — `SettlementReviewReasons` sabitleri (string(64) hâlâ yeter). `DELIVERY_BUYER_UNREADABLE` aynı sınıftadır ama bu kolona **yazılmaz** (yalnız olayda taşınır; `DeliveryUnreadableAlertedAt`). Enum kolonu **değildir**: kodlar outbox event'inde zaten string olarak taşınır. İki işi vardır. (1) Triyaj: admin kuyruğu eskalasyon sınıflarını ayırt edebilir. (2) **Yapışkanlık:** ayrılmayı *gözlemlemiş* bir gerekçe yazılıysa (`SETTLEMENT_AMBIGUOUS_DEPARTURE`, `SETTLEMENT_REVERSAL_GATED` veya T172g ile `SETTLEMENT_TRACE_AMBIGUOUS`) sonraki tur "item alıcıda duruyor" dese bile `SettlementVerifiedAt` damgalanmaz — para insan kararına kadar parkta kalır. Aksi hâlde item'ın alıcıya geri dönmesi (ya da envanterin yeniden görünür olması) gözlemlenmiş ayrılmayı sessizce silerdi. Yapışkanlık kolonun **değerine** bağlı olduğu için değerin kendisi de korunur: kod **yalnız güçlendirilebilir**, düşürülemez. Güç sırası `SETTLEMENT_UNREADABLE` = `SETTLEMENT_NO_DELIVERY_REFERENCE` (0) < `SETTLEMENT_AMBIGUOUS_DEPARTURE` (1) = `SETTLEMENT_TRACE_AMBIGUOUS` (1) < `SETTLEMENT_REVERSAL_GATED` (2); T172g kodları `UNTRACEABLE_ITEM`, `TRACE_ALREADY_HELD`, `PROTECTION_OVERDUE` 0 sınıfındadır; yeni bir tur yalnız kendi kodu **kesin olarak daha güçlüyse** yazar, eşit veya daha zayıfsa kayıtlı gerekçe korunur (yalnız log). Eşit güçteki iki kod prosedürde ayrışır (DEPLOY_RUNBOOK §I.3 ↔ §I.5), gözlemde ayrışmaz — bu yüzden biri diğerinin üstüne de yazmaz. Sıra olmadan tek bir `Inconclusive` tur `SETTLEMENT_REVERSAL_GATED`'i `SETTLEMENT_UNREADABLE`'a çevirip yapışkanlığı kendi kendine iptal ediyordu (T129 ikinci düzeltme turu, bulgu B4) |
| `SettlementClearedByAdminId` | guid | NULL | Mutabakatı admin kapattıysa hangi admin (T129, AuditAction `SETTLEMENT_CLEARED_ADMIN`). **Hiçbir para kapısı bu kolonu okumaz** — kapılar `SettlementVerifiedAt`/`DeliveryReversedAt` çiftine bakar; bu alan yalnız kanıt ve triyaj içindir. FK tanımlı değildir |
| **Ödeme ertelemesi (02 §4.7)** | | | |
| `PayoutDeferredUntil` | datetime | NULL | Satıcıya kalan tutar sıfır ya da altında çıktığı için ertelenen ödemenin bir sonraki deneme anı. Ödeme kuyruğu bu andan önce satırı **aday saymaz** — eskiden aynı satırlar her dakika yeniden fiyatlanıyor ve 20'si birikince daha yeni ödemelerin hiçbiri kuyruğa giremiyordu (`PayoutStallsOnNonPositiveNet`). Bekleme ertelemenin sırasına göre 1 sa → 4 sa → 12 sa → her 24 sa. Ödeme satırı oluştuktan sonra tarihçedir; hiçbir kapı okumaz |
| `PayoutDeferralCount` | int | NOT NULL, DEFAULT 0 | Kaç turda tutarın sıfır ya da altında çıktığı. Ödeme kuyruğu adayları **önce bu sayıya** göre sıralar (hiç ertelenmemiş olan önce): ertelenmiş satır büyük olasılıkla yine ertelenir ve teslimat sırası tek başına pencereyi ona verirdi. Sayı 3'e ulaştığı turda admin'e bir kez alarm gider (`SellerPayoutDeferredEvent` → `ADMIN_PAYMENT_FAILURE`, hata kodu `SELLER_PAYOUT_DEFERRED`) |
| **Concurrency** | | | |
| `RowVersion` | byte[] | NOT NULL, ROWVERSION | Optimistic concurrency token — EF Core `IsRowVersion()` |
| **Zaman Damgaları** | | | |
| `CreatedAt` | datetime | NOT NULL | İşlem oluşturulma |
| `AcceptedAt` | datetime | NULL | Alıcı kabul zamanı |
| `PaymentReceivedAt` | datetime | NULL | Ödeme doğrulama zamanı |
| `ItemDeliveredAt` | datetime | NULL | Teslimatın doğrulandığı zaman. **Satıcıya ödeme bekleme penceresi bu alandan hesaplanır** (02 §4.5) |
| `CompletedAt` | datetime | NULL | İşlem tamamlanma zamanı |
| `UpdatedAt` | datetime | NOT NULL | Son güncelleme zamanı |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CancelledAt` | datetime | NULL | İptal zamanı |

> **State-dependent CHECK constraint'ler:**
> - **İptal/iade terminal state'lerinde** (`Status IN (CANCELLED_TIMEOUT, CANCELLED_SELLER, CANCELLED_BUYER, CANCELLED_ADMIN, REFUNDED)`): `CancelledBy NOT NULL`, `CancelReason NOT NULL`, `CancelledAt NOT NULL`. (WP5 — `REFUNDED` buyer-favor dispute çözümünde aynı alanları kullanır: `CancelledBy=ADMIN`.)
> - **Emergency hold aktifken** (`IsOnHold = 1`): `EmergencyHoldAt NOT NULL`, `EmergencyHoldReason NOT NULL`, `EmergencyHoldByAdminId NOT NULL`.
> - **Timeout freeze aktifken** (`TimeoutFrozenAt IS NOT NULL`): `TimeoutFreezeReason NOT NULL`, `TimeoutRemainingSeconds NOT NULL`.
> - **Timeout freeze pasifken** (`TimeoutFrozenAt IS NULL`): `TimeoutFreezeReason IS NULL`, `TimeoutRemainingSeconds IS NULL` — yarım freeze kaydı engellenr.
> - **Freeze-hold karşılıklı bağıntı:** `TimeoutFreezeReason = EMERGENCY_HOLD` ise `IsOnHold = 1` zorunlu. `IsOnHold = 1` ise `TimeoutFrozenAt NOT NULL` ve `TimeoutFreezeReason = EMERGENCY_HOLD` zorunlu — emergency hold her zaman freeze mekanizması üzerinden çalışır.
>
> - **Alıcı belirleme yöntemi** (`BuyerIdentificationMethod`): `STEAM_ID` ise `TargetBuyerSteamId NOT NULL` ve `InviteToken NULL`; `OPEN_LINK` ise `InviteToken NOT NULL` ve `TargetBuyerSteamId NULL`.
> - **Satış kanalı (T181):** `CK_Transactions_Channel` — `P2P` satırında `PaymentGraceEndsAt`, `DeliveryTimeoutMinutes` ve `PayoutReleasedAt` NULL; `MARKETPLACE` satırında ilk ikisi dolu. Başka değer reddedilir.
> - **Kabul edilmiş işlemin ağı (T147):** `AcceptedAt IS NOT NULL` ise `Network NOT NULL` ve `SellerPayoutAddress NOT NULL` (`CK_Transactions_Network_Accepted`). Ölçüt statü değil `AcceptedAt`'tir: kabulden sonra iptal edilen işlem ağını ve snapshot'ını korur.
> - **İz damgaları girdilerini izler (T172g):** `CK_Transactions_TraceAlreadyHeld_Baseline` — `BuyerTraceAlreadyHeldAt IS NULL OR BuyerTraceBaselineAt IS NOT NULL` ("tabanda zaten vardı" taban okumasına dair bir ifadedir); `CK_Transactions_TraceConfirmed_Key` — `ItemTraceConfirmedAt IS NULL OR ItemTraceKey IS NOT NULL`; `CK_Transactions_TraceFirstSeenContext` — `BuyerTraceFirstSeenContext IS NULL OR BuyerTraceFirstSeenContext IN (2, 16)`. Migration `20261208224523_T172g_TradeProtectionTrace`.
> - **Status → zorunlu field matrisi** (explicit status set'leri — ordinal karşılaştırma **yasaktır**):
>
>   CANCELLED_* state'leri farklı aşamalardan gelebilir; iptal öncesi hangi milestone'lara ulaşıldıysa o field'lar dolu kalır ama iptal sonrası milestone'lar NULL'dır. Bu matriste her status için gerçekten zorunlu olan field'lar listelenir:
>
>   | Field | Zorunlu olduğu status'ler |
>   |-------|--------------------------|
>   | `BuyerId` | ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED, COMPLETED |
>   | `BuyerRefundAddress` | ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED, COMPLETED |
>   | `BuyerTradeUrl` | ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED, COMPLETED |
>   | `AcceptedAt` | ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED, COMPLETED |
>   | `SellerReadyConfirmedAt` | SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED, COMPLETED |
>   | `PaymentReceivedAt` | PAYMENT_RECEIVED, ITEM_DELIVERED, COMPLETED |
>   | `ItemDeliveredAt` | ITEM_DELIVERED, COMPLETED |
>   | `DeliveryVerifiedAt` | ITEM_DELIVERED, COMPLETED |
>   | `DeliveryEvidence != NONE` | ITEM_DELIVERED, COMPLETED |
>   | `PayoutEligibleAt` | ITEM_DELIVERED, COMPLETED |
>   | `SettlementVerifiedAt` | COMPLETED |
>   | `CompletedAt` | COMPLETED |
>
>   **Mutabakat invariantı (v3.0):** `COMPLETED`'a geçiş için `SettlementVerifiedAt NOT NULL` **ve** `DeliveryReversedAt NULL` olmalıdır. Yani ödeme, yalnızca mutabakat süresi dolduktan **ve** item'ın hâlâ alıcıda olduğu doğrulandıktan sonra yapılabilir (02 §4.5.1). Süre dolmuş olması tek başına yeterli değildir.
>
>   **Kapının üç kez okunması (T129):** aynı çift — `SettlementVerifiedAt NOT NULL ∧ DeliveryReversedAt NULL` — state machine `Complete` guard'ının yanı sıra `SellerPayoutQueueJob` ve `SweepQueueJob` sorgularında da okunur. Guard tek başına yetmez çünkü ikisi de COMPLETED'dan **önce** çalışır: payout satırı zincire yayınlandıktan sonra guard'ın geçişi reddetmesi parayı geri getirmez, sweep depoziti boşalttıktan sonra iade edilecek kaynak kalmaz. Kapı, korduğu değerin bütün tüketicilerinde tekrarlanır.
>
>   **Giriş invariantı (T129):** `ITEM_DELIVERED`'a geçiş `PayoutEligibleAt NOT NULL` ister. Kolon bir kayıt alanı değil ödeme saatidir; duruma kolonsuz girilebilseydi payout kuyruğu fail-closed olduğu için işlem sessizce kilitlenir, ya da ileride başka bir yazar pencereyi `ItemDeliveredAt`'ten bağımsız doldurup kısaltırdı.
>
>   **`DeliveredBuyerAssetId` bu matriste yer almaz.** Best-effort audit alanıdır: teslimat alıcı onayıyla doğrulandığında envanter okunmamış olabilir ve alan NULL kalır. Guard bu alana değil `DeliveryEvidence`'a bakar (§8.4).
>
>   **`BuyerBaselineCapturedAt` de zorunlu değildir.** Alıcının envanteri gizliyse anlık görüntü alınamaz; bu, işlemi bloklamaz ancak envanter kanıtı yolunu kapatır (02 §9.2).
>
>   **`BuyerTradeUrl` DB CHECK ile enforce edilmez (T119a).** Kolon nullable kalır — `CREATED`'da alıcı henüz yoktur, dolayısıyla doldurulamaz — ve invariant `BuyerId`/`BuyerRefundAddress` ile aynı yerde, `BuyerAccept` geçişinin state machine guard'ında (`HasFieldsForAccepted`) korunur. Değer kabul ucunda normalize edilerek yazılır (07 §7.6); satıcıya gösterilen teslimat bağlantısı bu kolondan üretildiği için ham girdi değil kanonik biçim saklanır.
>
>   **CANCELLED_* kuralı:** İptal state'lerinde yukarıdaki field'lar iptalden önceki milestone'a göre kümülatif kalır. Örneğin SELLER_CONFIRMED'dan CANCELLED_SELLER'a geçişte AcceptedAt ve SellerReadyConfirmedAt dolu kalır; PaymentReceivedAt ve sonrası NULL'dır. Bu kural uygulama katmanında state machine guard'ı tarafından korunur — DB CHECK ile enforce edilmez (CANCELLED_* öncesi state bilgisi gerektirir).
>
>   **FLAGGED:** Tüm milestone field'ları NULL (BuyerId dahil — henüz alıcı kabul etmemiş olabilir).
> - **FLAGGED state kuralları (03 §7):** FLAGGED state'inde işlem admin onayı bekler, timeout motoru çalışmaz. Tüm deadline field'ları (`AcceptDeadline`, `SellerConfirmDeadline`, `PaymentDeadline`, `DeliveryDeadline`) NULL kalır. Hangfire job'ları oluşturulmaz (`PaymentTimeoutJobId = NULL`, `TimeoutWarningJobId = NULL`). `CreatedAt` kayıt oluşturma anını (FLAGGED'a giriş) temsil eder. Admin onayı geldiğinde CREATED state'ine geçilir ve deadline/job initialization o anda yapılır.
> - **State → aktif deadline/job matrisi** (normatif kural — freeze ve FLAGGED istisna):
>
>   | Status | Aktif Deadline | Hangfire Job |
>   |--------|---------------|-------------|
>   | FLAGGED | — (tümü NULL) | — (tümü NULL) |
>   | CREATED | `AcceptDeadline NOT NULL` | — (opsiyonel, alıcı kabul bekleniyor) |
>   | ACCEPTED | `SellerConfirmDeadline NOT NULL` | — |
>   | SELLER_CONFIRMED | `PaymentDeadline NOT NULL` | `PaymentTimeoutJobId NOT NULL` |
>   | PAYMENT_RECEIVED | `DeliveryDeadline NOT NULL` | — |
>   | Terminal state'ler (COMPLETED, CANCELLED_*, REFUNDED) | — (tümü consumed) | — (tümü NULL) |
>
>   Freeze aktifken deadline'lar son değerlerinde kalır, job'lar iptal edilir. Bu matris uygulama katmanında state machine guard'ı tarafından zorunlu kılınır; DB CHECK ile tam enforce edilmesi pratik değildir (state sayısı × deadline kombinasyonu) ancak normatif referans olarak geçerlidir.
>
>   **Timeout enforcement mekanizması:** Yalnızca **ödeme aşaması** (SELLER_CONFIRMED) per-transaction Hangfire delayed job ile yönetilir (`PaymentTimeoutJobId`, `TimeoutWarningJobId`). Diğer aşamaların deadline'ları (`AcceptDeadline`, `SellerConfirmDeadline`, `DeliveryDeadline`) **periyodik scanner/poller job** ile enforce edilir — deadline geçmiş ama state ilerlememiş transaction'lar tespit edilip timeout tetiklenir. Ödeme aşamasının ayrıcalıklı olmasının sebebi: kullanıcının ödeme yapma niyetini ve uyarı zamanlamasını hassas kontrol etme ihtiyacı (09 §13.3). Diğer aşamalarda dakika hassasiyetinde poller yeterlidir.
>
>   **Teslimat aşaması istisnası (v3.0):** `DeliveryDeadline` dolduğunda poller doğrudan timeout tetiklemez; önce bir teslimat doğrulama turu çalıştırır (02 §9.2). Kanıt bulunursa geçiş `deliver_item`'a döner ve iptal uygulanmaz. Bu, satıcı item'ı göndermiş olmasına rağmen alıcı onay vermediğinde haksız iadeyi önler (05 §4.4).
>
>   **Warning field reset kuralı:** `TimeoutWarningJobId` ve `TimeoutWarningSentAt` yalnızca SELLER_CONFIRMED aşamasında anlamlıdır. State geçişlerinde bu alanların davranışı: (1) SELLER_CONFIRMED'a girişte her ikisi de initialize edilir (job schedule, SentAt = NULL), (2) SELLER_CONFIRMED'dan çıkışta (PAYMENT_RECEIVED veya CANCELLED_*) job iptal edilir ve her iki alan NULL'a döner, (3) freeze resume sonrası yeni job schedule edilir ve SentAt NULL'a resetlenir. Diğer state'lerde bu alanlar NULL olmalıdır — state→deadline matrisindeki Hangfire Job sütunu bunu yansıtır.
>
> Bu constraint'ler veri bütünlüğünü DB seviyesinde garanti eder — uygulama katmanı kontrolüne ek güvence sağlar.

### 3.5a DeliveryEvidenceCapture

Bir teslimat doğrulama turunda platformun **ne gördüğünün** kaydı — T125 launch kapısının kanıt tabanı (02 §9.2, DEPLOY_RUNBOOK §H).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | long | PK, IDENTITY | |
| `TransactionId` | guid | FK → Transaction, NOT NULL | |
| `ObservedAt` | datetime | NOT NULL | Gözlemin yapıldığı an (satırın yazıldığı an değil) |
| `Verdict` | string(40) | NOT NULL | Turun sonucu, **ad olarak**: `Delivered` / `InventoryEvidencePendingReview` / `MisdeliverySignature` / `NoMovement` / `Inconclusive` |
| `Evidence` | int | NOT NULL | Tur sonundaki kümülatif `DeliveryEvidence` (§2.24) — flags enum olduğu için int saklanır |
| `AutoReleaseGated` | bool | NOT NULL | Gözlem anında launch kapısı kapalı mıydı — yani bu satır inceleme için mi toplandı |
| `Payload` | text | NOT NULL | Gözlemin tamamı (JSON): iki tarafın görünürlüğü, baseline ↔ gözlenen sayımlar, asset ID listeleri, asset başına property kayıtları, gecikme türetmek için zaman damgaları |
| `CreatedAt` | datetime | NOT NULL | Satırın yazılma anı |

> **Neden var:** T122 gerçek bir trade yapılamadığı için üç şeyi ölçemedi ([`INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md`](INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md) §7): teslimatın görünme gecikmesi, `assetid` rotasyonu, `Item Certificate`'in trade'i hayatta kalması. Proje sahibi kararı, ölçümün **üretimden** gelmesi yönünde oldu; bu tablo o ölçümün taşıyıcısıdır.
>
> **Kapsam:** yalnız işlemin **kendi item sınıfı**, iki tarafta. Envanter dökümü değildir — üçüncü şahıs envanter içeriği kişisel veridir (T122 runbook §8).
>
> **Silme politikası:** Append-Only (`IAppendOnly`, §4.2) — INSERT sonrası UPDATE/DELETE **uygulama katmanında reddedilir**. Satırlar birinin parası hakkındaki bir kararın gerekçesidir; sonradan düzenlenebilen bir kayıt, var olma sebebi olan inceleyici için değersizdir.
>
> **Yazan:** `DeliveryEvidenceCaptureRecorder` — çağıranın `SaveChanges`'ine katılır, yani kanıt ve onu gerekçelendiren karar birlikte commit olur. **Üreten:** `DeliveryVerificationService`, yalnız bir inceleyicinin okuyacağı turlar için (envanter kanıtıyla kapanan teslimat ve yanlış-teslimat imzası); hiçbir şey bulmayan bir yoklama kaydedilmez.

---

### 3.5b TransactionNetworkOption *(T147)*

İlanın kabul ettiği ağlar ve her ağ için satıcının ödeme adresi snapshot'ı (§1.4; 02 §4.2, §12.3; 11 §F8 K3). İşlem oluşturulurken satıcının kabul ettiği her ağ için bir satır yazılır; alıcı kabul edince `Transaction.Network` bu satırlardan birinin ağı olur ve `Transaction.SellerPayoutAddress` o satırdan kopyalanır.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `TransactionId` | guid | FK → Transaction, NOT NULL | |
| `Network` | string(20) | NOT NULL | `BlockchainNetwork` (§2.25). Veritabanı DEFAULT'u yok |
| `SellerPayoutAddress` | string(50) | NOT NULL | Satıcının o ağdaki ödeme adresi, oluşturma anında profilin o ağdaki `PAYOUT` satırından (§3.1a) — kanonik biçim (§1.4). Oluşturma o ağın doğrulayıcısından, yaptırım taramasından ve cooldown'undan geçirir |
| `CreatedAt` | datetime | NOT NULL | İlanın oluşturulma anı |

> **Anahtar:** UNIQUE `(TransactionId, Network)` — ilanda ağ başına tek satır.
>
> **Silme politikası:** Append-Only (`IAppendOnly`, §4.2) — snapshot oluşturulduktan sonra değişmez (02 §12.3: satıcının sonraki adres değişikliği açık ilanı etkilemez). İşlem soft-delete edilir, satırlar kalır.
>
> **Okuyanlar:** kabul (seçilen ağın satırı yoksa 422 `NETWORK_NOT_ACCEPTED`, 07 §7.6), işlem detayı (kabulden önce `acceptedNetworks` / `networkQuotes`, 07 §7.5), cüzdan değişikliği yanıtındaki `activeTransactionsUsingOldAddress` sayımı (kabul edilmemiş ilanların eski adresi bu satırlardadır).
>
> **Migration (`T147_TransactionNetworkOptions`):** tablo oluşturulur → her mevcut işlem (soft-delete dahil) kendi ağında (`COALESCE(Network, 'TRON')`) mevcut `SellerPayoutAddress` ile bir satır alır → `SellerPayoutAddress` NULL'a açılır → `CK_Transactions_Network_Accepted` eklenir. **Down** TRON dışı seçenek ya da işlem varsa `THROW 50147` ile reddeder; yoksa kabul edilmemiş ilanların NULL kolonunu TRON satırından geri doldurur.

---

### 3.5c PartnerInventoryObservation *(T172g)*

Platformun bir işlem için bir tarafın **teklif listesini** (`tradeoffer/new/partnerinventory`, bağlam 2 ve 16) her okuyuşunun kaydı (02 §9.2, 05 §4.4a, 08 §2.4.1). İz kuralları (taban, ilk görüş, korumasız ilk görüş) işlemdeki birkaç damgadan tur tur karar verir; bu tablo o damgaların arkasındaki **her okumayı** tutar ve üç soruyu sonradan yanıtlanabilir bırakır: eşya alıcının bağlam 16'sına ne zaman girdi, bağlam 2'ye ne zaman geçti (Steam'in gün sınırına yuvarlaması — 12 Aralık 2026 ölçümü, 11 §T172g kriter 10) ve satıcı ödemeyi ne kadar bekledi (takas anından `BlockchainTransaction` `SELLER_PAYOUT` satırının `CreatedAt`'ine; görev raporunun başına yazılır).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | long | PK, IDENTITY | |
| `TransactionId` | guid | FK → Transaction, NOT NULL | `ON DELETE NO ACTION` |
| `Phase` | string(20) | NOT NULL, CHECK | Okumanın beslediği karar: `BASELINE` (hazır-onayı tabanı), `DELIVERY` (teslim turları), `SETTLEMENT` (mutabakat, alıcı), `SETTLEMENT_SELLER` (mutabakat, alıcıda iz yokken satıcı tarafı) — `CK_PartnerInventoryObservations_Phase` |
| `ObservedAt` | datetime | NOT NULL | Okumanın yapıldığı an |
| `Outcome` | string(20) | NOT NULL, CHECK | `READ` / `INVALID_LINK` (Steam takas bağlantısını reddetti) / `UNREADABLE` (ağ, 5xx, 429, oturum yok, bozuk cevap) — `CK_PartnerInventoryObservations_Outcome` |
| `Context16MatchCount` | int | NULL | Bağlam 16'da (takas korumalı) izle eşleşen eşya sayısı; yalnız `READ`'de dolu |
| `Context2MatchCount` | int | NULL | Bağlam 2'de (açık) izle eşleşen eşya sayısı; yalnız `READ`'de dolu |
| `MatchedAssetId` | string(20) | NULL | Tek eşleşme varsa o anki asset id (takasta değişir; yalnız iz sürmek için) |
| `TraceKey` | string(1024) | NOT NULL | Aranan iz (`Transaction.ItemTraceKey`) |
| `Detail` | string(500) | NULL | Okunamama ya da geçersiz bağlantı nedeni (belirteç ve çerez asla yazılmaz) |
| `CreatedAt` | datetime | NOT NULL | Satırın yazılma anı |

> **Anahtar:** `IX_PartnerInventoryObservations_TransactionId_ObservedAt (TransactionId, ObservedAt)`.
>
> **Kapsam:** yalnız sayılar ve eşleşen asset id — alıcının ya da satıcının envanterinin geri kalanı **saklanmaz** (üçüncü şahıs envanter içeriği kişisel veridir; `DeliveryEvidenceCapture` ile aynı kural, §3.5a).
>
> **Silme politikası:** Append-Only (`IAppendOnly`, §4.2) — INSERT sonrası UPDATE/DELETE uygulama katmanında reddedilir. Satırlar bir paranın serbest bırakılmasının ya da bekletilmesinin gerekçesidir.
>
> **Yazan:** `PartnerTraceRecording.RecordObservation` — çağıranın `SaveChanges`'ine katılır (okuma ve onu izleyen damga/karar birlikte commit olur). **Üreten:** `TransactionReadinessService` (`BASELINE`), `DeliveryVerificationService` (`DELIVERY`), `SettlementVerificationService` (`SETTLEMENT`, `SETTLEMENT_SELLER`). Geçersiz bağlantı yanıtı hazır-onayı reddedilse bile yazılır (bildirim sınırlaması damgaya bağlı).

---

### 3.6 TransactionHistory

Her state geçişinin tam kaydı — audit trail.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | long | PK, IDENTITY | |
| `TransactionId` | guid | FK → Transaction, NOT NULL | |
| `PreviousStatus` | int | NULL | Önceki durum (ilk kayıtta null) |
| `NewStatus` | int | NOT NULL | Yeni durum |
| `Trigger` | string(100) | NOT NULL | Tetikleyici (ör: "BuyerAccepted", "TimeoutExpired") |
| `ActorType` | int | NOT NULL | Enum: ActorType |
| `ActorId` | guid | NOT NULL | Aksiyonu tetikleyen kullanıcı/admin/system ID — SYSTEM aksiyonlarında §8.9 sentinel GUID kullanılır |
| `AdditionalData` | text | NULL | JSON — ek bağlam bilgisi |
| `CreatedAt` | datetime | NOT NULL | Geçiş zamanı |

> **Kaynak:** 05 §5.4 — "Önceki durum, yeni durum, trigger, timestamp, tetikleyen aktör, ek veri."
>
> **Silme politikası:** Append-Only (Arşivlenebilir) — INSERT sonrası UPDATE/DELETE tanımlı değil. Transaction archive set ile birlikte archive tabloya taşınabilir (§8.8).

---

### 3.7 PaymentAddress

Her işlem için üretilen benzersiz blockchain ödeme adresi ve izleme durumu.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `TransactionId` | guid | FK → Transaction, UNIQUE, NOT NULL | 1:1 ilişki |
| `Network` | int | NOT NULL | Enum: BlockchainNetwork (§2.25; T145) — işlemin ağı; adres ve HD indeksi bu ağa aittir |
| `Address` | string(50) | UNIQUE (`Network`+`Address`), NOT NULL | İşlemin ağındaki depozit adresi (bugün TRC-20), kanonik biçimde (§1.4) |
| `HdWalletIndex` | int | UNIQUE (`Network`+`HdWalletIndex`), NOT NULL | BIP-44 derivation index — **ağ başına** monoton artan, asla reuse edilmez (her ağın tohumu ayrı, 11 §F8 K7; T145). **T172a:** sonraki indeks = `max(MAX + 1, taban)`; taban ağ başına dağıtım ayarıdır (`PaymentAddresses__MinimumNextIndex__<AĞ>`, veritabanı geri yüklemesinden sonra — DEPLOY_RUNBOOK §N.8 (b)) ve yalnız yükseltir. Değer yalnız ASCII rakamdır ve `int` aralığındadır (`1000`; `1.000`, `1e4`, işaretli ya da taşan değer backend'i açmaz — T172a doğrulama F1); `MAX = 2^31 − 1` olan ağda yeni indeks verilmez (sarmaz, S4-5) |
| `ExpectedAmount` | decimal(18,6) | NOT NULL | Beklenen toplam tutar (fiyat + komisyon) = `Transaction.TotalAmount`, 2 ondalıklı; alıcıya gösterilen tutar bunun kendisidir (T144, §8.3) |
| `ExpectedToken` | int | NOT NULL | Enum: StablecoinType |
| `MonitoringStatus` | int | NOT NULL | Enum: MonitoringStatus — yaşam döngüsü ve `ACTIVE`in iki anlamı için §2.16 notu, tetikleyiciler için 08 §3.4 |
| `MonitoringExpiresAt` | datetime | NULL | İzleme bitiş zamanı (ACTIVE durumda null) |
| `RefundFeeSweepNextCheckAt` | datetime | NULL | **T160c** — `RefundFeeSweepQueueJob`'un bu depozitin toplanmamış iade kesintisine yeniden bakacağı en erken an (UTC). NULL = bir sonraki turda. Toplamak getirdiğinden pahalıysa `şimdi + 24 sa`, maliyet okunamadıysa `şimdi + 30 dk` (05 §3.3 "Sweep mekanizması") |
| `MonitorFromBlock` | bigint | NULL, CHECK (`>= 0`) | **T158** — "şu bloktan itibaren izle": ağın servisinin adresi türettiği andaki son `finalized` bloğu (Ethereum; TRON servisi bildirmez → NULL). Yeni adrese bu bloktan önce para gelemez; her izleme başlatması bunu servise gönderir ve servis depoziti bu bloktan sonrasından sıfır bakiye tabanıyla okur — kesinti geri okuma süresini aşsa da (08 §3.7.4). T158 öncesi ayrılmış satırlarda NULL (servisin geri okuma kuralı geçerli) |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CreatedAt` | datetime | NOT NULL | |

### 3.8 BlockchainTransaction

Tüm blockchain transferlerinin kaydı — gelen ödemeler, iadeler ve satıcı payoutları.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `TransactionId` | guid | FK → Transaction, NOT NULL | |
| `PaymentAddressId` | guid | FK → PaymentAddress, NULL | Gelen ödemelerde, `SWEEP`'te ve `REFUND_FEE_SWEEP`'te (T160c) ilgili depozit adresi (giden payout/iade'de NULL) |
| `Network` | int | NOT NULL | Enum: BlockchainNetwork (§2.25; T145) — transferin ağı = işlemin ağı (11 §F8 K3). Webhook satırı ağını depozit adresinden alır |
| `Type` | int | NOT NULL | Enum: BlockchainTransactionType |
| `TxHash` | string(100) | NULL, UNIQUE (`Network`+`TxHash`+`EventIndex`) | Blockchain transaction hash (broadcast sonrası), kanonik biçimde (§1.4) |
| `EventIndex` | int | NULL, CHECK (`>= 0`) | Gelen TRC-20 Transfer event'inin tx içindeki **on-chain log index**'i (08 §3.4 — WP10). Gelen izlenen kayıtlarda (`BUYER_PAYMENT`/`WRONG_TOKEN_INCOMING`/`SPAM_TOKEN_INCOMING`) `TxHash` ile birlikte per-event tekilliği sağlar — tek bir tx'in depozit adresine birden fazla transfer'i her event için ayrı kredilenir. Tek-transfer'li yaygın ödeme `0`. **T220 (⚠ PARA):** TRON'da ilk yazılan değer tahmin (`0`) olabilir; gerçek index öğrenilince **aynı satırda** düzeltilir. `1.000.000.000` ve üstü = yeri gerçek sahibine verilmiş tahmin, gerçek indexini bekler (08 §3.4). Bu alan satırın kimliği gibi kullanılmaz, kimlik `Id`'dir. Giden kayıtlarda (iade/payout/sweep) NULL — gelen event'leri yoktur ve her biri ayrı broadcast `TxHash`'i taşır |
| `FromAddress` | string(50) | NOT NULL | Gönderen adres. Gelen satırlarda zincirdeki gönderen; giden satırlarda gönderim işi imzadan önce yazar: depozitten çıkanlarda depozit, sweep sonrası iadede sıcak cüzdan (T158 (f)), **satıcı ödemesinde (`SELLER_PAYOUT`) ağın sıcak cüzdanı — T172c, ⚠ PARA** (kuyruğa boş girer). **T179:** `DispatchStartedAt` alan türlerde ikisi aynı güncellemede commit edilir; damgalı satırda gönderen son denemenin gerçek hesabıdır, sonraki deneme ilk denemenin göndereni değiştirmez (05 §12.10). T172c'den önce kuyruğa girmiş ödemelerde boş kalır; mutabakat göndereni boş `CONFIRMED` ödemeyi kendi ağının sıcak cüzdan çıkışı sayar (05 §3.3) — veri düzeltmesi yok |
| `ToAddress` | string(50) | NOT NULL | Alıcı adres. **Hedef kural (11 §F8 K9):** bütün giden iadelerde (`BUYER_REFUND`, `INCORRECT_AMOUNT_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `LATE_PAYMENT_REFUND`) → `Transaction.BuyerRefundAddress`. **Uygulandı (T147)** — eski T110-K1 kuralı (kaynak transferin `FromAddress`'i) kalktı; adres yoksa iade satırı yazılmaz, admin uyarılır (02 §4.4 notu, 08 §3.4 "Refund politikası") |
| `Amount` | decimal(18,6) | NOT NULL | Transfer tutarı |
| `Token` | int | NOT NULL | Enum: StablecoinType |
| `ActualTokenAddress` | string(50) | NULL | Yanlış token senaryosunda gelen/refund edilen token'ın contract adresi. `WRONG_TOKEN_INCOMING` ve `WRONG_TOKEN_REFUND` türlerinde dolu |
| `GasFee` | decimal(18,6) | NULL | Ağ ücreti tahmininin USDT karşılığı (snapshot). `SELLER_PAYOUT`: split'e giren tahmin; `BUYER_REFUND` ve **T159a'dan itibaren** reddedilen ödeme iadeleri (`INCORRECT_AMOUNT_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `LATE_PAYMENT_REFUND`): iade tutarından düşülen tahmin — `Amount` net (alıcının aldığı), `Amount + GasFee` iade tabanı (07 §7.5 `originalAmount`). `SWEEP`'te NULL. T159a öncesi yazılmış reddedilen ödeme iadelerinde NULL (brüt gönderildi) |
| `RealizedFeeWei` | decimal(38,0) | NULL | **T154 — Ethereum:** transferin zincirde gerçekten ödediği ücret, wei (makbuz `gasUsed × effectiveGasPrice`), onay anında yazılır. Ölçüm içindir, tahsil edilmez (08 §3.1a "Gerçekleşen ücret kaydedilir"). Servisten ondalık **metin** gelir (`realizedFeeWei`), en çok 28 hane (C# `decimal`'a tam sığar), double'dan hiç geçmez; bozuk değer NULL kalır ve uyarı log'lanır, onayı engellemez. TRON satırında her zaman NULL (TRON'un karşılığı `RealizedFeeSun`) |
| `RefundFeeRecovered` | decimal(18,6) | NULL, CHECK | **T160c** — bu depozit → hot wallet transferinin taşıdığı, iadelerde alıcıdan kesilmiş ağ ücreti (`GasFee`) kısmı. `SWEEP`: `TotalAmount`'un üstündeki kısım (katlanan kesinti yoksa NULL); `REFUND_FEE_SWEEP`: daima `Amount`'a eşit; diğer türlerde NULL. Kesinti defteri: depozitte kalan = onaylanmış, depozitten çıkmış iadelerin `GasFee` toplamı − `FAILED` olmayan taşıyıcıların bu kolon toplamı (token başına) |
| `PlatformNetworkCost` | decimal(38,0) | NULL | **T160c düzeltme turu (⚠ PARA)** — bu transfer için platformun ağın yerel varlığında harcadığı tutar, en küçük birimde (SUN / wei), servisin ölçümüyle; `RealizedFeeSun` / `RealizedFeeWei` (transferin kendi makbuz ücreti) DEĞİL. Depozit gönderimi: TRON'da sıcak cüzdanın depozite gönderdiği TRX (hesap açma, yakma / Bandwidth takviyesi, sabit yedek) + bu gönderimlerin yaktığı ücret — gönderim cevabıyla (`platformSpendSun`) yazılır; Ethereum'da yakıtın değeri + yakıt işleminin ücreti (kendi yakıtı yoksa 0) — kesin durum cevabıyla (`platformSpendWei`). Ethereum'un sıcak cüzdan gönderimi (payout, sweep sonrası iade): makbuz ücreti. NULL = ölçülmedi (eski servis, kayıp günlük, TRON'un sıcak cüzdan gönderimleri: payout ve T220'den beri sweep sonrası iade); 0 gerçek bir cevaptır |
| `PlatformNetworkCostUsdt` | decimal(18,6) | NULL | **T160c düzeltme turu** — `PlatformNetworkCost`'un USDT karşılığı: satır `CONFIRMED` olurken servisin o kesin durum okumasıyla bildirdiği yerel varlık fiyatıyla (`nativePriceUsdt`) bir kez hesaplanır, 6 ondalığa yuvarlanır (sıfırdan uzağa); sonradan yeniden değerlenmez. Harcama ya da fiyat yoksa NULL. AD38 `refundFees` gider toplamları bunu toplar (07 §9.33) |
| `Status` | int | NOT NULL | Enum: BlockchainTransactionStatus |
| `BlockNumber` | long | NULL | Blockchain blok numarası |
| `ConfirmationCount` | int | NOT NULL, DEFAULT 0 | Onay sayısı |
| `RetryCount` | int | NOT NULL, DEFAULT 0 | Giden transfer yeniden deneme sayısı (SELLER_PAYOUT, BUYER_REFUND, SWEEP vb.) — 05 §3.3 retry stratejisi ile tutarlı. **T176:** sonucu boş `BUYER_PAYMENT` satırında karar adımının başarısız turu; 10'da para alarmı verilir ve artmaz (05 §12.7) |
| `NextAttemptAt` | datetime | NULL | Giden transferde zamanlama damgası (UTC). **PENDING:** en erken yeniden gönderim zamanı — geçici hatada retry aralığı (T73), servis "bekle" dediğinde (Ethereum ücret tavanı / ETH kuru yok / gas yok) `şimdi + 1 dk` ve `RetryCount` artmaz (T152). **DETECTED:** son durum sorgusunun zamanı — onay işi her ağın partisini en uzun süredir sorulmamış satırdan başlayarak alır (hiç sorulmamış, NULL, önce); kesinleşmeyi bekleyen satırlar sırayla döner (T152). Diğer statülerde anlamı yoktur |
| `ErrorMessage` | string(500) | NULL | Giden transfer hata durumunda mesaj (bekleyen gönderimde bekleme sebebi, ör. `FEE_ABOVE_CAP: …`) |
| `ApprovedAt` | datetime | NULL | **T169 ⚠ PARA.** Admin'in bu giden satırı gönderime bıraktığı an (07 §9.35 AD41). `outbound.auto_send_enabled` `false` iken gönderim işi `SELLER_PAYOUT` ve `*_REFUND` satırını yalnız bu doluysa gönderir; `SWEEP` ve `REFUND_FEE_SWEEP` (T160c) beklemez. Onaysız satır `PENDING` kalır, `RetryCount` artmaz, `FAILED` olmaz. Bir kez yazılır, silinmez |
| `ApprovedByAdminId` | Guid | NULL | **T169.** Onaylayan admin (`ApprovedAt` ile birlikte dolar). FK yok — onaylayan `OUTBOUND_TRANSFER_APPROVED` audit satırında da durur |
| `DispatchStartedAt` | datetime | NULL | **T172t ⚠ PARA.** Gönderim işinin satırı imza servisine verdiği an; **yayından önce** commit edilir (`SELLER_PAYOUT` / `BUYER_REFUND`'da işlemin satır kilidi altında). Türler: iki ağda `SELLER_PAYOUT` ve `BUYER_REFUND`; TRON'da ayrıca öteki `*_REFUND` türleri. Dolu ve hash'siz satır "gitmiş olabilir" sayılır: ödemede doluysa alıcı lehine karar ve iade engellenir. **TRON'da** damgalı, hash'siz satır bir daha gönderilmez: `FAILED` olur ve damgası kalır. Servis kesin "imzalanmadı" derse geri NULL olur. Sweep türlerinde hep NULL. Migration hash'siz `PENDING` / `FAILED` satırları `CreatedAt` ile doldurur: denenmiş (`RetryCount > 0`) ödeme ve alıcı iadesi, TRON'da denenmiş bütün iade türleri ve TRON'da `DepositRefundCountedAt` dolu `PENDING` iadeler (o alan yayından hemen önce yazılır; çökmede geriye kalan iz odur) |
| `DepositRefundCountedAt` | datetime | NULL | **T169a ⚠ PARA.** Gönderim işinin bu iadeyi ağın depozit iade günlük tavanına saydığı an (08 §3.3c): depozitten çıkan iade ailesi satırı tartıya girip geçince, **yayından önce**, ağın kilit satırı altında yazılır. Tavan = son 24 saatte bu alanı dolu, `FAILED` olmayan satırların `Amount` toplamı; TRON'da sonucu belirsiz `FAILED` satır da sayılır (hash boş, `DispatchStartedAt` dolu — T172t). NULL = sayılmadı (henüz gönderilmedi, tavanda bekliyor ya da depozit iadesi değil — sıcak cüzdan iadesi, payout, sweep) |
| `DepositRefundLimitHeldAt` | datetime | NULL | **T169a.** Tavanın bu satırı ilk beklettiği an (admin alarmı bu geçişte bir kez); satır gidince de tarihçe olarak kalır. Şu an bekliyor = `Status = PENDING`, bu alan dolu, `DepositRefundCountedAt` NULL |
| `DepositRefundLimitReleasedAt` | datetime | NULL | **T169a ⚠ PARA.** Admin'in bekleyen iadeyi tavanın üstünde gönderime bıraktığı an (AD42, `DEPOSIT_REFUND_LIMIT_RELEASED`). Dolu satır toplamdan bağımsız gider, toplama yine sayılır |
| `DepositRefundLimitReleasedByAdminId` | Guid | NULL | **T169a.** Serbest bırakan admin (`DepositRefundLimitReleasedAt` ile birlikte dolar). FK yok — audit satırında da durur |
| `PaymentOutcome` | string(20) | NULL, CHECK | **T176 ⚠ PARA.** `PaymentOutcome` (§2.32). Yalnız `BUYER_PAYMENT` ve `CONFIRMED` satırda dolu olabilir. Boş ve kesinleşmiş satır "işlenmedi" demektir: tutma kalkınca, süre dolunca, iptalde ve periyodik taramada işlenir (05 §12.7) |
| `RefundSourcePaymentId` | guid | NULL, FK → BlockchainTransaction, CHECK | **T176 ⚠ PARA.** İade satırının geri verdiği gelen satır; yalnız `*_REFUND` türlerinde. `WRONG_TOKEN_REFUND`'da `WRONG_TOKEN_INCOMING` satırı, ötekilerde `BUYER_PAYMENT`. Ödemenin henüz iade edilmemiş tutarı = `Amount` − (ona bağlı iadelerin `Amount` + `GasFee` toplamı). Boşsa iadenin hangi ödemeye ait olduğu bilinmiyordur ve `WRONG_TOKEN_REFUND` dışında o işlemde kendiliğinden yeni iade açılmaz |
| `BlockTime` | datetime | NULL | **T181 ⚠ PARA.** Gelen transferin girdiği bloğun zamanı (webhook `blockTimestampMs`, iki ağ; dört gelen tür). Zaman olamayacak değer (eksik, 0, negatif, 2020'den eski, taşan) NULL yazılır, ödeme yine kaydedilir. Geç bildirim boş alanı doldurur, dolu olanı değiştirmez. **P2P'nin hiçbir kararı okumaz.** T181'den önceki satırlarda NULL |
| `PaymentTimingDecision` | string(10) | NULL, CHECK | **T181 ⚠ PARA.** Enum: `PaymentTimingDecision` (§2.34). P2P'de her zaman NULL |
| `RefundEvaluatedAt` | datetime | NULL, CHECK | **T181 ⚠ PARA.** Eşik altı ödemenin son tartıldığı an (05 §12.7). Yalnız pazar yerinde yazılacak (T200); P2P'nin `REFUND_BLOCKED` satırında NULL kalır |
| `CreatedAt` | datetime | NOT NULL | Tespit/oluşturma zamanı |
| `ConfirmedAt` | datetime | NULL | Onaylanma zamanı (ağın kesinlik kuralına göre: TRON ≥ 20 blok, Ethereum `finalized`) |

> **Token semantiği:** Token field'ı normal işlemlerde gerçek stablecoin türünü temsil eder. `WRONG_TOKEN_INCOMING` ve `WRONG_TOKEN_REFUND` kayıtlarında ise işlemin **beklenen** token'ını (USDT veya USDC; F8 hedefinde yeni işlemlerde daima USDT) tutar; gerçekte gelen/refund edilen yanlış token'ın kimliği `ActualTokenAddress` field'ından takip edilir.
>
> **Gönderim kuralı (2026-09-06 ölçümü):** Bu ayrım yüzünden `WRONG_TOKEN_REFUND` satırı **olduğu gibi broadcast edilemez.** Sidecar kendisine gönderilen sembolü kontrata çevirir (`RefundService.resolveContract`), dolayısıyla `Token` alanı iletilirse depozit adresinden onda **bulunmayan** token istenmiş olur ve iade hiç yayınlanamaz. `OutgoingTransferDispatchJob` bu tek tipte `ActualTokenAddress`'i sembole geri çevirip onu gönderir (allowlist gereği daima USDT ya da USDC); kontrat çözülemezse satır `WRONG_TOKEN_CONTRACT_UNRESOLVED` ile terminal FAILED olur ve admin uyarısı düşer.
>
> **İade nedeniyle kapatılan ödeme (T172t, ⚠ PARA):** `SELLER_PAYOUT` satırı `FAILED` olur, `ErrorMessage` `REFUND_SUPERSEDED_PAYOUT` ile başlar ve `DispatchStartedAt` NULL kalır: para çıkmamıştır, yeniden denenmez. Yeni durum değeri eklenmedi; izleme ekranı bu satırı başarısız transfer saymaz (07 §9.36).
>
> **Silme politikası:** Workflow Record (Arşivlenebilir) — DELETE tanımlı değil; yaşam döngüsü boyunca Status, ConfirmationCount, RetryCount güncellenir. Terminal state sonrası frozen. Archive tabloya taşınabilir (§8.8).
>
> **Retry notu:** Giden transferlerde (SELLER_PAYOUT, BUYER_REFUND, EXCESS_REFUND, WRONG_TOKEN_REFUND, LATE_PAYMENT_REFUND, INCORRECT_AMOUNT_REFUND, SWEEP) başarısız olursa exponential backoff ile yeniden denenir (3 deneme: 1dk, 5dk, 15dk — 05 §3.3). RetryCount ve ErrorMessage bu süreci takip eder. **TRON'da SWEEP dışındaki türler yalnız imzalanmadığı kesinse yeniden denenir** (T172t, ⚠ PARA); sonuç belirsizse satır hemen `FAILED` olur (`TxHash` NULL, `DispatchStartedAt` dolu, `RetryCount` artmaz). `TxHash` dolu `FAILED` satır ise zincirde geri dönmüştür: para çıkmamıştır. **İstisna:** T172t'den önce birden çok denenmiş TRON satırı; hash yalnız son denemenindir, önceki bir deneme gitmiş olabilir. `RetryCount > 0` bunu gösterir, ama çökmeyle kesilen deneme sayaca yazılmaz; önce zincire bakılır (DEPLOY_RUNBOOK §M.5). TRON toplamasında (SWEEP) da hash'li `FAILED` tek başına kanıt değildir: toplama yeniden denendiği için önceki denemesi gitmiş olabilir (05 §12.10 "TRON'da belirsiz gönderim", istisnalar).
>
> **Ethereum gönderimi (T152, 08 §3.7.6–§3.7.7):** Ethereum servisi bir satırı (`Id`) imzaladığında imzalı baytları kendi günlüğüne yazar; aynı `Id` ile gelen her yeniden deneme **aynı** işlemi döndürür (yeni nonce yok). Ücret tavanının üstünde, ETH kuru yokken ya da göndericide gas yokken servis imzalamaz ve "bekle" der: satır PENDING kalır, `RetryCount` artmaz, `FAILED` olmaz (yukarıdaki `NextAttemptAt`). **Ethereum satırı geçici hatada (zaman aşımı, bağlantı kopması, 5xx) da hiç `FAILED` olmaz** (proje sahibi kararı 2026-10-18): 3 deneme bitince son aralıkla (15 dk) aynı `Id` ile denemeye devam eder, `RetryCount` artmaya devam eder; yalnız servisin kalıcı reddi (400) `FAILED` yapar. TRON'da yukarıdaki kural (kesin imzalanmadıysa 3 deneme, belirsizse hemen `FAILED`) geçerli. Aynı nonce ile ücret artırımı zincire giren işlemin hash'ini değiştirebilir; onay işi satırı `CONFIRMED`/`FAILED` yaparken `TxHash`'i servisin bildirdiği (zincirdeki) hash'le günceller (kanonik küçük harf).
>
> **Type-dependent CHECK constraint'ler:**
> - **Gelen ödeme** (`BUYER_PAYMENT`): `PaymentAddressId NOT NULL`, `ActualTokenAddress NULL`.
> - **Wrong-token incoming** (`WRONG_TOKEN_INCOMING`): `ActualTokenAddress NOT NULL`, `PaymentAddressId NOT NULL` — yanlış token belirli bir ödeme adresine gelmiştir, reconciliation ve refund takibi için bağ zorunludur. **T172f (⚠ PARA):** Status doğrudan `CONFIRMED` yazılır — servis yanlış tokeni yalnız kesinleşmiş transfer için bildirir (TRON solid, Ethereum `finalized`) ve sonrasında onay olayı gelmez; aynı kural iptal sonrası izlemenin geç ödemesi (`BUYER_PAYMENT`, `payment.late_detected`) için de geçerlidir. Önceden ikisi de `DETECTED`'da kalıyor, depozit mutabakatına (yalnız `CONFIRMED`) girmiyordu; eski satırları migration `T172f_FinalInboundConfirmed` düzeltir (yalnız iptalden sonra kaydedilmiş geç ödeme + yanlış token; iptalden önce kaydedilip onayı gelmemiş ödemeye dokunulmaz).
> - **Wrong-token refund** (`WRONG_TOKEN_REFUND`): `ActualTokenAddress NOT NULL`, `PaymentAddressId NULL` — giden refund transfer, ödeme adresine değil alıcının refund adresine gider.
> - **Spam-token incoming** (`SPAM_TOKEN_INCOMING`): `ActualTokenAddress NOT NULL`, `PaymentAddressId NOT NULL` — bilinmeyen token belirli bir ödeme adresine gelmiştir. Otomatik iade yapılmaz, yalnızca audit kaydı. Status doğrudan `CONFIRMED` olarak yazılır (terminal).
> - **Giden transfer** (`SELLER_PAYOUT`, `BUYER_REFUND`, `EXCESS_REFUND`, `LATE_PAYMENT_REFUND`, `INCORRECT_AMOUNT_REFUND`): `PaymentAddressId NULL`, `ActualTokenAddress NULL`.
> - **Sweep** (`SWEEP`): `PaymentAddressId NOT NULL`, `ActualTokenAddress NULL` — deposit → hot wallet transferi kaynak depozit adresine bağlıdır (reconciliation deposit-outflow attribution `PaymentAddressId` üzerinden yapılır; **T172f:** depozitten çıkan iadeler `PaymentAddressId` taşımadığı için depozite zincirdeki göndereniyle — aynı ağda `FromAddress` = depozit — bağlanır, sweep ve iade ücreti toplama iki yoldan da eşleşir ama bir kez sayılır, 05 §3.3), kanonik stablecoin transferidir. Giden transfer grubunun (`PaymentAddressId NULL`) **aksine** `PaymentAddressId` zorunludur; bu yüzden ayrı bir CHECK constraint'tir (`CK_BlockchainTransactions_Type_Sweep`), Outbound constraint'ine eklenmez (WP3).
> - **İade kesintisi toplama** (`REFUND_FEE_SWEEP`, T160c): `PaymentAddressId NOT NULL`, `ActualTokenAddress NULL`, `RefundFeeRecovered = Amount` (`CK_BlockchainTransactions_Type_RefundFeeSweep`) — sweep biçimi; `Token` taşınan token'dır (yanlış token iadesinin kesintisinde USDC). `CK_BlockchainTransactions_RefundFeeRecovered`: `RefundFeeRecovered` yalnız `SWEEP` / `REFUND_FEE_SWEEP`'te ve pozitif. Tekil filtreli indeks `UQ_BlockchainTransactions_RefundFeeSweep_InFlight` = `(TransactionId) WHERE Type = 'REFUND_FEE_SWEEP' AND Status IN ('PENDING','DETECTED')` — işlem başına yolda en çok bir toplama (çift toplamanın veritabanı düzeyi engeli); zaman içinde birden çok satır olabilir (toplamadan sonra gelen geç ödemenin iadesi yeni kesinti bırakır).
> - **CONFIRMED**: `ConfirmedAt NOT NULL`; TRON'da ayrıca `ConfirmationCount >= 20` (T145: `Network <> 'TRON' OR ConfirmationCount >= 20` — Ethereum `finalized` ile onaylanır, §1.4 "Onay alanları").
> - **PENDING**: TRON'da `ConfirmationCount < 20` (T145: `Network <> 'TRON' OR ConfirmationCount < 20` — Ethereum satırı `finalized`'ı beklerken 20 bloğu geçebilir).
> - **DETECTED**: `ConfirmationCount = 0`.
> - **FAILED**: `ConfirmedAt NULL` — başarısız transfer onaylanmış olamaz. `ConfirmationCount` son bilinen değerde kalabilir (kısmi ilerleme sonrası failure); sıfırlanmaz, audit amaçlı korunur.
> - **EventIndex** (`CK_BlockchainTransactions_EventIndex`, WP10): `EventIndex IS NULL OR EventIndex >= 0`.
> - **Ödeme sonucu** (`CK_BlockchainTransactions_PaymentOutcome`, T176): `PaymentOutcome` dolu → `BUYER_PAYMENT` ve `CONFIRMED`.
> - **İadenin kaynağı** (`CK_BlockchainTransactions_RefundSourcePaymentId`, T176): `RefundSourcePaymentId` dolu → satır bir `*_REFUND`.
> - **Zaman kararı** (`CK_BlockchainTransactions_PaymentTimingDecision`, T181): `PaymentTimingDecision` dolu → `BUYER_PAYMENT` ve `BlockTime` NULL.
> - **Eşik altı tartması** (`CK_BlockchainTransactions_RefundEvaluatedAt`, T181): `RefundEvaluatedAt` dolu → `PaymentOutcome` `REFUND_BLOCKED` ya da `REFUND_QUEUED` (NULL sonuç da reddedilir).
>
> **Tekillik (WP10 — 08 §3.4; T145):** Tekil indeks `UQ_BlockchainTransactions_Network_TxHash_EventIndex` = `(Network, TxHash, EventIndex) WHERE TxHash IS NOT NULL` (WP10'un `(TxHash, EventIndex)` indeksinin yerine; hash yalnız kendi zincirinde tekildir). Tek bir blockchain transaction'ı depozit adresine birden fazla TRC-20 Transfer event'i taşıdığında, kayıt tek satıra daraltılmak yerine **her event için ayrı** tutulur (idempotency `(TxHash, EventIndex)` üzerinden). Giden kayıtlar `EventIndex` NULL taşır ama her broadcast farklı bir `TxHash` ürettiği için `(TxHash, NULL)` çiftleri çakışmaz. On-chain event index, sidecar tarafında `gettransactioninfobyid` log dizisinden çözülür. Index `0` yalnız düğüm işlemi tanıyıp hiçbir log eşleşmediğinde alınır (ör. standart dışı token). Düğüm işlemi henüz tanımıyorsa sidecar bekler, süre dolarsa `0` tahmin eder ve bunu bildirimde söyler. **T220:** aynı transferin ikinci satırını bu indeks durduramaz (index farklıdır); onu `IncomingTransferRecorder` depozit satırının kilidi altında durdurur (08 §3.4).

---

### 3.8a SellerPayoutIssue

Satıcının payout sorununu bildirmesi ve çözüm takibi (02 §10.3).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `TransactionId` | guid | FK → Transaction, NOT NULL | İlgili işlem |
| `SellerId` | guid | FK → User, NOT NULL | Bildiren satıcı |
| `Network` | int | NOT NULL | Enum: BlockchainNetwork (§2.25; T145) — payout'un gönderildiği ağ = işlemin ağı |
| `Detail` | string(2000) | NOT NULL | Satıcının açıklaması |
| `PayoutTxHash` | string(100) | NULL | Doğrulanan blockchain tx hash (kanonik biçim, §1.4) |
| `VerificationStatus` | int | NOT NULL | Enum: PayoutIssueStatus — `REPORTED`, `VERIFYING`, `RETRY_SCHEDULED`, `ESCALATED`, `RESOLVED` |
| `RetryCount` | int | NOT NULL, DEFAULT 0 | Yeniden deneme sayısı |
| `EscalatedToAdminId` | guid | FK → User, NULL | Eskale edilen admin |
| `AdminNote` | string(2000) | NULL | Admin çözüm notu |
| `CreatedAt` | datetime | NOT NULL | Bildirim zamanı |
| `ResolvedAt` | datetime | NULL | Çözüm zamanı |

> **Silme politikası:** Workflow Record (Arşivlenebilir) — DELETE tanımlı değil; VerificationStatus, RetryCount, EscalatedToAdminId güncellenir. RESOLVED sonrası frozen. Archive tabloya taşınabilir (§8.8).
>
> **Tek aktif issue kuralı:** Bir transaction için aynı anda en fazla bir aktif (RESOLVED olmayan) SellerPayoutIssue olabilir. Filtered unique index: `UNIQUE(TransactionId) WHERE VerificationStatus != RESOLVED`. Yeni issue ancak önceki RESOLVED olduktan sonra açılabilir.
>
> **State-dependent CHECK constraint'ler:**
> - **ESCALATED**: `EscalatedToAdminId NOT NULL`.
> - **RESOLVED**: `ResolvedAt NOT NULL`.
> - **RETRY_SCHEDULED**: `RetryCount > 0`.

---

### 3.8b OutboundRowClosure *(T157)*

Zincirde olduğu hâlde backend'de `PENDING` kalan **giden satırı** zincirdeki hash'le kapatma kaydı (07 §9.32): Ethereum servisi işlem günlüğünü kaybedince (`JOURNAL_BEHIND_CHAIN`, DEPLOY_RUNBOOK §D adım 7) ve — **T172a** — veritabanı geri yüklendikten sonra iki ağda (DEPLOY_RUNBOOK §N.8). ⚠ PARA — **araç para göndermez**: onay yalnız `BlockchainTransaction.TxHash` (ve kaydedilmemişse doğrulanan göndereni, `FromAddress`) yazar ve durumu `PENDING → DETECTED` yapar; T172a'dan beri `ErrorMessage`'ı `POST_RESTORE_DUPLICATE` ile başlayan hash'siz `FAILED` satırı da aynı satır üzerinde `DETECTED`'e getirir. Onay işi sonrasını zincirden bitirir.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `BlockchainTransactionId` | guid | FK → BlockchainTransaction, NOT NULL | Kapatılacak giden satır |
| `Network` | int | NOT NULL, CHECK ∈ (`TRON`, `ETHEREUM`) | Satırın ağı (T157'de yalnız Ethereum; T172a'da TRON eklendi) |
| `TxHash` | string(100) | NOT NULL | Zincirdeki hash, küçük harf: Ethereum `0x` + 64 onaltılık hane; TRON 64 onaltılık hane, öneksiz |
| `Reason` | string(2000) | NOT NULL | Öneren admin'in gerekçesi (hangi hesap/nonce, neyle eşleşti) |
| `Status` | int | NOT NULL | Enum: OutboundRowClosureStatus (§2.27) |
| `ProposedByAdminId` | guid | FK → User, NOT NULL | Öneren admin |
| `DecidedByAdminId` | guid | FK → User, NULL | Onaylayan ya da reddeden/geri çeken admin; `PROPOSED`'da NULL |
| `DecidedAt` | datetime | NULL | Karar zamanı; `PROPOSED`'da NULL |
| `DecisionNote` | string(2000) | NULL | Ret/geri çekme notu |
| `CreatedAt`, `UpdatedAt`, `RowVersion` | | | `BaseEntity` |

> **Kurallar (veritabanında da tekrarlanır):** `APPROVED` ⇒ `DecidedByAdminId` dolu ve **≠ `ProposedByAdminId`** (`CK_OutboundRowClosures_Approved_DifferentAdmin`); `PROPOSED` ⇔ karar alanları NULL (`CK_OutboundRowClosures_Decision_Fields`); `Network IN ('TRON', 'ETHEREUM')` (`CK_OutboundRowClosures_Network_Known`; T172a — eskisi `CK_OutboundRowClosures_Network_Ethereum`). Tekillik: bir satırın tek canlı (`REJECTED` olmayan) kaydı (`UQ_OutboundRowClosures_Row_Live`) ve bir hash'in tek canlı kaydı (`UQ_OutboundRowClosures_Network_TxHash_Live`) — ayrıca `BlockchainTransaction (Network, TxHash, EventIndex)` tekilliği hash'in iki satıra bağlanmasını engeller.
>
> **Silme politikası:** Workflow Record — DELETE tanımlı değil; `Status` ve karar alanları güncellenir, karar sonrası frozen. Her adım `AuditLog`'a yazılır (§2.19 `OUTBOUND_ROW_CLOSURE_*`).

---

### 3.8c OutboundRowRetry *(T179)*

**Gitmediği kanıtlanan** `FAILED` giden satırı yeniden gönderime açma isteği (07 §9.37). ⚠ PARA — onay satırı `PENDING` yapar; bundan sonra gönderim işi satırı olağan denetimleriyle gönderir. Belirsiz satır için kullanılmaz: "gönderilmedi" beyanı yoktur (sahip kararı; 05 §12.10, DEPLOY_RUNBOOK §S). Tablo ve alan adları öneriyle kaydedildi — ⚠.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `BlockchainTransactionId` | guid | FK → BlockchainTransaction, NOT NULL | Yeniden gönderilecek satır |
| `Network` | int | NOT NULL, CHECK ∈ (`TRON`, `ETHEREUM`) | Satırın ağı |
| `PreviousTxHash` | string(100) | NULL | İstek anında satırdaki hash (zincirde geri dönmüş işlem). Onayda satırdan silinir, yalnız burada ve `AuditLog`'da kalır; Ethereum'da gönderim işi yeni imzayı bu hash'e dayandırır (08 §3.7.6). Satırda hash yoksa NULL |
| `RowFingerprint` | string(64) | NOT NULL | İstek anındaki satırın özeti (SHA-256). Onayda satırın özeti farklıysa onay reddedilir |
| `Reason` | string(2000) | NOT NULL | İsteyen admin'in gerekçesi |
| `ProposalEvidence` | string(4000) | NOT NULL | İstekte zincirden ve imza günlüğünden okunan kanıt (JSON) |
| `DecisionEvidence` | string(4000) | NULL | Onayda yeniden okunan kanıt (JSON); `APPROVED`'da dolu |
| `Status` | int | NOT NULL | Enum: OutboundRowRetryStatus (§2.46) |
| `ProposedByAdminId` | guid | FK → User, NOT NULL | İsteyen admin |
| `DecidedByAdminId` | guid | FK → User, NULL | Onaylayan ya da reddeden/geri çeken admin; `PROPOSED`'da NULL |
| `DecidedAt` | datetime | NULL | Karar zamanı; `PROPOSED`'da NULL |
| `DecisionNote` | string(2000) | NULL | Ret/geri çekme notu |
| `CreatedAt`, `UpdatedAt`, `RowVersion` | | | `BaseEntity` |

> **Onayın satırda yaptığı (tek güncelleme):** `Status = PENDING`; `TxHash`, `BlockNumber`, `ConfirmedAt`, `DispatchStartedAt`, `NextAttemptAt` boş; `RetryCount` ve `ConfirmationCount` 0; ödeme onayı (`ApprovedAt`, `ApprovedByAdminId`) boş, yani otomatik gönderim kapalıyken satır AD41'de yeniden onaylanır; depozit iade tavanı alanları (`DepositRefund*`) boş, yani iade tavanda yeniden tartılır. Ödeme ve iadede `FromAddress` de boşalır: yeni deneme çıktığı hesabı damgasıyla yazar (toplamada depozittir, kalır). Tutar, token ve alıcı değişmez.
>
> **Kurallar (veritabanında da tekrarlanır):** `APPROVED` ⇒ `DecidedByAdminId` dolu ve **≠ `ProposedByAdminId`** (`CK_OutboundRowRetries_Approved_DifferentAdmin`); `APPROVED` ⇒ `DecisionEvidence` dolu (`CK_OutboundRowRetries_Approved_Evidence`); `PROPOSED` ⇔ karar alanları NULL (`CK_OutboundRowRetries_Decision_Fields`); `Network IN ('TRON', 'ETHEREUM')` (`CK_OutboundRowRetries_Network_Known`). Tekillik: bir satırın tek açık (`PROPOSED`) isteği (`UQ_OutboundRowRetries_Row_Open`). Karar verilmiş kayıt birden çok olabilir: yeniden gönderilen satır yine geri dönebilir.
>
> **Silme politikası:** Workflow Record — DELETE tanımlı değil; karar sonrası frozen. Her adım `AuditLog`'a yazılır (§2.19 `OUTBOUND_ROW_RETRY_*`).

---

### 3.9 TradeOffer

**Bu entity kaldırılmıştır (v3.0, P2P geçişi).**

Platform trade offer oluşturmaz, göndermez ve takip etmez. Trade doğrudan satıcı ile alıcı arasında geçer ve platform trade'in tarafı olmadığı için Steam'den offer durumu alamaz (02 §2.1, 05 §3.2). Takip edilecek bir offer yaşam döngüsü olmadığından tablo, `TradeOfferDirection` ve `TradeOfferStatus` enum'ları ile birlikte kaldırılmıştır.

Teslimatın nasıl doğrulandığı için bkz. §2.24 `DeliveryEvidence` ve `Transaction`'ın teslimat doğrulama alanları (§3.5).

> Alt bölüm numarası bilinçli korundu — §3.11 ve sonrası referanslarının kayması engellendi.

---

### 3.10 PlatformSteamBot

**Bu entity kaldırılmıştır (v3.0, P2P geçişi).**

Platform Steam hesabı işletmez (02 §15, 05 §3.2). Bot havuzu, kapasite bazlı bot seçimi, sağlık kontrolü, günlük offer kotası ve `ActiveEscrowCount` denormalize sayacı — hepsi item custody'sine bağlıydı ve custody kalktığı için karşılıksız kalmıştır. `PlatformSteamBotStatus` enum'u (§2.15) ve `Transaction.EscrowBotId` FK'sı da bu entity ile birlikte kaldırılmıştır.

> Alt bölüm numarası bilinçli korundu.

---

### 3.10a BotRecoveryItem

**Bu entity kaldırılmıştır (v3.0, P2P geçişi).**

Recovery kuyruğunun varlık sebebi, kısıtlanan bir botun custody'sinde mahsur kalan item'lardı. Platform item tutmadığı için mahsur kalabilecek bir item yoktur — bu senaryo tamamen ortadan kalkmıştır (02 §15, 03 §11.2a). `BotRecoveryStatus` enum'u da kaldırılmıştır.

> Alt bölüm numarası bilinçli korundu.

---

### 3.11 Dispute

Alıcı tarafından açılan itiraz kaydı.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `TransactionId` | guid | FK → Transaction, NOT NULL | |
| `OpenedByUserId` | guid | FK → User, NOT NULL | Sadece alıcı açabilir |
| `Type` | int | NOT NULL | Enum: DisputeType |
| `Status` | int | NOT NULL | Enum: DisputeStatus |
| `SystemCheckResult` | text | NULL | Otomatik kontrol sonucu — alıcının diline **üretim anında** çevrilmiş metin (WP17) |
| `DeliveredItemName` | string(200) | NULL | Yanlış item vakasında gerçekten gelen item'ın Steam adı (T130 — 02 §10.1, 03 §6.3 Sonuç B). Yalnız WRONG_ITEM otomatik eskalasyonunda ve **tek** bir yeni sınıf geldiğinde dolar; diğer tüm dispute'larda NULL. `SystemCheckResult` içine gömülmez: o metin alıcının dilindedir, üzerinde işlem yapacak admin ise o dili okumayabilir — admin'in kanıtı bir çeviriye gömülemez |
| `UserDescription` | string(2000) | NULL | Kullanıcının eskalasyon açıklaması |
| `AdminId` | guid | FK → User, NULL | İnceleyen admin |
| `AdminNote` | string(2000) | NULL | Admin notu |
| `ResolutionOverrideReason` | string(2000) | NULL | Admin, teslimatı **kanıtlanmış** bir işlemde (`Transaction.Status = ITEM_DELIVERED`) alıcı lehine karar verdiyse bu kararın gerekçesi (T131 — 02 §10.4, 03 §6.4). Diğer tüm çözümlerde NULL; override'ı olmayan bir kararda alan gönderilse bile **saklanmaz**, böylece dolu kolon her zaman tek bir şey demektir — platformun kendi teslimat kanıtına rağmen verilmiş karar — ve istisna kaydı aranabilir kalır. `AdminNote` ile aynı genişlik: ikisi de admin metnidir ve yanındakinden dar bir gerekçe alanı, gerekçeyi nota iterdi (03 §6.4'ün "ayrıca kayda geçirilir" ifadesinin yasakladığı karışım) |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CreatedAt` | datetime | NOT NULL | |
| `ResolvedAt` | datetime | NULL | Çözüm zamanı |

> **Kural:** Bir işlem için aynı türde dispute tekrar açılamaz (02 §10.2). Kontrol: TransactionId + Type çifti unique — status'tan ve IsDeleted'dan bağımsız (unfiltered unique index). Bir dispute kapatıldıktan veya soft delete edildikten sonra da aynı türde yenisi açılamaz.
>
> **Çoklu aktif dispute:** 02 §10.2 yalnızca aynı türde tekrarı yasaklar; farklı türlerde eşzamanlı aktif dispute'lar (ör: PAYMENT + WRONG_ITEM) mümkündür. `Transaction.HasActiveDispute` boolean'ı en az bir dispute OPEN/ESCALATED olduğunda true, tümü çözüldüğünde (CLOSED / RESOLVED_FOR_*) false olur. Birden fazla aktif dispute'un admin kuyruğunda birlikte görünmesi beklenen davranıştır.
>
> **Admin çözümü (WP5 — 03 §6.4):** ESCALATED dispute'u admin `RESOLVED_FOR_SELLER` (işlem onaylanır → satıcı payout `ITEM_DELIVERED`'da devam eder) veya `RESOLVED_FOR_BUYER` (işlem `REFUNDED` → alıcıya **ödeme** iadesi) ile kapatır; `AdminId`/`AdminNote`/`ResolvedAt` set edilir. **Item iadesi bacağı yoktur** (T131 — v3.0'da platform item tutmaz, 02 §3.2); alıcı lehine karar yalnızca parayı hareket ettirir. Teslimatı kanıtlanmış bir işlemde alıcı lehine karar ayrıca `ResolutionOverrideReason` ister (02 §10.4). Emergency hold altındaki işlem önce AD19c ile release edilmelidir.
>
> **State-dependent CHECK constraint'ler:**
> - **CLOSED / RESOLVED_FOR_SELLER / RESOLVED_FOR_BUYER**: `ResolvedAt NOT NULL` (`CK_Disputes_Resolved_ResolvedAt`).

### 3.12 FraudFlag

Fraud tespiti sonucu oluşturulan flag kaydı.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `TransactionId` | guid | FK → Transaction, NULL | İşlem bazlı flag (pre-create: işlem CREATED öncesi durdurulur) |
| `UserId` | guid | FK → User, NULL | Kullanıcı bazlı flag (hesap flag'i: yeni işlem engeli) |
| `Scope` | int | NOT NULL | Enum: FraudFlagScope — `ACCOUNT_LEVEL` (hesap flag'i, mevcut işlemler etkilenmez), `TRANSACTION_PRE_CREATE` (işlem flag'i, CREATED öncesi durdurulur) (02 §14.0) |
| `Type` | int | NOT NULL | Enum: FraudFlagType |
| `Details` | text | NOT NULL | JSON — flag detayları (piyasa fiyatı, sapma oranı vb.) |
| `Status` | int | NOT NULL | Enum: ReviewStatus |
| `ReviewedByAdminId` | guid | FK → User, NULL | İnceleyen admin |
| `AdminNote` | string(2000) | NULL | Admin notu |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CreatedAt` | datetime | NOT NULL | |
| `ReviewedAt` | datetime | NULL | İnceleme zamanı |

> **Scope-based CHECK constraint:**
> - `ACCOUNT_LEVEL`: UserId NOT NULL, TransactionId NULL — hesap seviyesi flag, belirli bir işleme bağlı değil.
> - `TRANSACTION_PRE_CREATE`: UserId NOT NULL, TransactionId NOT NULL — flag'lenen işlem FLAGGED state'inde mevcut (03 §7). TransactionId flag'lenen Transaction kaydına referans verir.
>
> Her iki scope'ta da UserId zorunlu. TransactionId yalnızca TRANSACTION_PRE_CREATE'te dolu olmalı.
>
> **State-dependent CHECK constraint'ler:**
> - **APPROVED / REJECTED**: `ReviewedAt NOT NULL`, `ReviewedByAdminId NOT NULL`.

---

### 3.13 Notification

Platform içi bildirimler — kullanıcı dashboard'unda gösterilir.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `UserId` | guid | FK → User, NOT NULL | Bildirimi alan kullanıcı |
| `TransactionId` | guid | FK → Transaction, NULL | İlgili işlem (varsa) |
| `FlagId` | guid | NULL | İlgili fraud flag — yalnız `ADMIN_FLAG_ALERT` admin bildiriminde dolu (07 §8.1 `flag` hedefi). Filtreli index (`WHERE FlagId IS NOT NULL`); FK kısıtı **yok** — FraudFlag, Fraud modülünde ve soft-delete olduğundan mantıksal link (id ile). WP8. |
| `MarketplaceOrderId` | guid | NULL | *(T182)* Onay öncesi sipariş bildiriminin hedefi. FK değildir: `TransactionId` kullanılamaz (işlem henüz yok), `Skinora.Notifications` da pazar yeri modülüne başvurmaz. T183: sipariş türleri (§9.8 `market-order`) yazar, ötekilerde NULL. `TransactionId` bu satırlarda NULL kaldığı için saklama süresi bağımsız bildiriminkidir (`retention.orphan_notification_days`, §6.1) |
| `Type` | int | NOT NULL | Enum: NotificationType |
| `Title` | string(256) | NOT NULL | Lokalize edilmiş başlık |
| `Body` | string(2000) | NOT NULL | Lokalize edilmiş içerik |
| `IsRead` | bool | NOT NULL, DEFAULT 0 | Okundu mu |
| `ReadAt` | datetime | NULL | Okunma zamanı |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CreatedAt` | datetime | NOT NULL | |

> **Dış kanallar (email, Telegram, Discord):** Notification entity'si sadece platform içi bildirimleri saklar. Dış kanal teslimat durumu NotificationDelivery entity'sinde kalıcı olarak takip edilir (aşağıda).

### 3.13a NotificationDelivery

Dış kanal bildirim teslimat kaydı — her Notification için her dış kanala gönderim girişimini izler.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `NotificationId` | guid | FK → Notification, NOT NULL | İlgili platform içi bildirim |
| `Channel` | int | NOT NULL | Enum: NotificationChannel (EMAIL, TELEGRAM, DISCORD) |
| `TargetExternalId` | string(256) | NOT NULL | Gönderim anındaki hedef (email adresi, chat ID vb.) — snapshot |
| `Status` | int | NOT NULL | Enum: DeliveryStatus — PENDING, SENT, DEFERRED, FAILED (§2.23) |
| `AttemptCount` | int | NOT NULL, DEFAULT 0 | Deneme sayısı |
| `LastError` | string(2000) | NULL | Son hata mesajı |
| `CreatedAt` | datetime | NOT NULL | İlk gönderim girişimi |
| `SentAt` | datetime | NULL | Başarılı gönderim zamanı |

> **Silme politikası:** Workflow Record (Arşivlenebilir) — DELETE tanımlı değil; Status ve AttemptCount güncellenir. Terminal state (SENT/FAILED max retry sonrası) sonrası frozen. **Transaction-linked delivery:** Parent Notification transaction archive set ile arşivlendiğinde NotificationDelivery child'ları da birlikte taşınır (§8.8). **Bağımsız bildirim delivery:** Parent Notification'ın TransactionId = NULL ise, Notification retention-based hard purge edildiğinde bağlı NotificationDelivery kayıtları da aynı batch'te birlikte purge edilir — orphan row oluşmaz. Purge sırası: önce NotificationDelivery, sonra Notification (FK bağımlılık sırası).
>
> **Status-dependent CHECK constraint'ler:**
> - **SENT**: `SentAt NOT NULL`.
> - **FAILED**: `LastError NOT NULL`.
>
> **Retry:** Outbox event → Hangfire consumer → gönderim denemesi → NotificationDelivery güncelleme. Maksimum retry sonrası FAILED'da kalır, admin alert tetiklenir.

---

### 3.14 AdminRole

Admin rol tanımları.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `Name` | string(100) | UNIQUE, NOT NULL | Rol adı |
| `Description` | string(500) | NULL | Rol açıklaması |
| `IsSuperAdmin` | bool | NOT NULL, DEFAULT 0 | Süper admin rolü mü |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CreatedAt` | datetime | NOT NULL | |
| `UpdatedAt` | datetime | NOT NULL | |

### 3.15 AdminRolePermission

Rol başına yetki atamaları.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `AdminRoleId` | guid | FK → AdminRole, NOT NULL | |
| `Permission` | string(100) | NOT NULL | Yetki tanımlayıcı (ör: "transactions.view", "flags.review") |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |
| `CreatedAt` | datetime | NOT NULL | Oluşturulma zamanı |

> **Kısıt:** AdminRoleId + Permission çifti unique olmalı (aktif kayıtlar arasında — `WHERE IsDeleted = 0`).

### 3.16 AdminUserRole

Kullanıcı-rol eşlemesi (N:M).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `UserId` | guid | FK → User, NOT NULL | |
| `AdminRoleId` | guid | FK → AdminRole, NOT NULL | |
| `AssignedAt` | datetime | NOT NULL | Atama zamanı |
| `AssignedByAdminId` | guid | FK → User, NULL | Atamayı yapan admin |
| `IsDeleted` | bool | NOT NULL, DEFAULT 0 | Soft delete flag |
| `DeletedAt` | datetime | NULL | Silinme zamanı |

> **Kısıt:** UserId + AdminRoleId çifti unique olmalı (aktif kayıtlar arasında — `WHERE IsDeleted = 0`). Composite PK yerine surrogate PK kullanılır, böylece soft delete sonrası aynı rol tekrar atanabilir.

### 3.17 SystemSetting

Admin tarafından yönetilen platform parametreleri.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `Key` | string(100) | UNIQUE, NOT NULL | Parametre anahtarı |
| `Value` | string(500) | NULL | Parametre değeri (string olarak saklanır). NULL = henüz yapılandırılmamış |
| `IsConfigured` | bool | NOT NULL, DEFAULT 0 | Admin tarafından yapılandırıldı mı |
| `DataType` | string(20) | NOT NULL, CHECK IN ('int', 'decimal', 'bool', 'string') | Veri tipi — yalnızca bu dört değer geçerlidir |
| `Category` | string(50) | NOT NULL | Kategori (Timeout, Commission, Limit, Fraud vb.) |
| `Description` | string(500) | NULL | Açıklama |
| `UpdatedAt` | datetime | NOT NULL | Son güncelleme |
| `UpdatedByAdminId` | guid | FK → User, NULL | Son güncelleyen admin |

> **Silme politikası:** Mutable Catalog (Delete Yasak) — silme tanımlı değildir (§1.3). Key seti seed ile oluşturulur ve yalnızca migration ile değişir. Admin yalnızca Value güncelleyebilir. Bu kısıtlama, startup fail-fast (§8.9) ve seed contract'ın bütünlüğünü korur.

**İki katmanlı doğrulama (startup + update):**
1. **Tip doğrulaması:** Value, DataType'a göre parse edilebilir olmalıdır (int → int.TryParse, decimal → decimal.TryParse vb.). Parse başarısız → kayıt geçersiz.
2. **Alan aralığı ve çapraz doğrulama:** Key bazlı min/max/range kuralları uygulanır:
   - Timeout süreleri: `> 0`
   - `payment_timeout_min_minutes < payment_timeout_max_minutes`
   - `commission_rate`: `0 < x < 1`
   - `timeout_warning_ratio`: `0 < x < 1`
   - `price_deviation_threshold`: `> 0` (sapma oranı; `|girilen−piyasa|/piyasa` 1'i aşabilir — 08 §7.3 örneği %282 — bu nedenle açık-`(0,1)` ratio **değildir**, yalnız pozitif tabanı uygulanır)
   - `min_refund_threshold_ratio`, `blockchain.ethereum.min_refund_threshold_ratio` (T149): `> 0` (çarpan; 1'i aşar — varsayılan 2.0)
   - `blockchain.tron.network_fee_buffer_ratio` (T149): `0 ≤ x < 1` (0 = tampon yok; 1 ve üstü satırı en az ikiye katlardı)
   - Monitoring süreleri: `> 0`, mantıksal sıra (24h < 7d < 30d polling aralıkları)
3. **Uygulama noktaları:** Startup fail-fast (§8.9) hem `IsConfigured = false` hem doğrulama hatalarını yakalar. Admin güncelleme API'si de aynı doğrulamayı uygular — geçersiz değer kaydedilemez.

**Başlangıç parametreleri (02 §16.2):** Varsayılan sütununda "—" olan parametreler seed'de `Value = NULL, IsConfigured = false` olarak oluşturulur; lansman öncesi admin tarafından yapılandırılması zorunludur.

Tablo seed sırasıyla (`SystemSettingSeed`) listelenir; toplam **129 anahtar** (veritabanından sayıldı, 2026-12-29; 44'ü §9.7'nin pazar yeri ayarıdır, T182. T172g seed 84–86'yı ekledi — mutabakat iz ayarları; Id 83 `outbound.dispatch_paused` T172a'dır; T148 Ethereum'un sekiz satırını, T149 ağ ücreti politikasının üç satırını, T169 TRON'un en düşük satış tutarını ve ödeme açılış kapısını — seed 79–80, T169a ağ başına depozit iade günlük tavanını ekledi — seed 81–82). **T169 (2026-10-22):** env'den dolan `min_transaction_amount` / `max_transaction_amount` / `hot_wallet_limit` / `delivery_timeout_minutes` için kararlaştırılan değerler 10 / 2900 / 4000 / 720'dir (`.env.example`, DEPLOY_RUNBOOK §A); migration `T169_OwnerDecisions` bir satırı **yalnız hâlâ eski varsayılanı taşıyorsa** yeni değere çeker — admin'in değiştirdiği değer korunur. Platformun kendi cüzdan adresleri (`reconciliation.{hot,cold}_wallet_address`) 2026-09-16 custody turunda bu tablodan **çıkarıldı** (migration `RemovePlatformWalletAddressSettings`; seed index 55/56 boş, yeniden kullanılmamalı) — artık `HOT_WALLET_ADDRESS` / `COLD_WALLET_ADDRESS` ortam değişkenleridir (05 §3.3). Admin panelinde salt okunur görünürler ama `SystemSetting` satırları yoktur (07 §9.8 `isEditable: false`). Ethereum'un çifti de aynı biçimdedir (T148): `ETHEREUM_HOT_WALLET_ADDRESS` / `ETHEREUM_COLD_WALLET_ADDRESS`, panelde `blockchain.ethereum.{hot,cold}_wallet_address` olarak salt okunur. `Category`, DB kolonudur (07 §9.8'in API lehçesinden daha kaba — eşleme `SystemSettingsCatalog` kodundadır).

| Key | Category | DataType | Varsayılan | Açıklama |
|-----|----------|----------|------------|----------|
| `accept_timeout_minutes` | Timeout | int | — | Alıcı kabul timeout süresi |
| `seller_confirm_timeout_minutes` | Timeout | int | — | Satıcı hazırlık onayı penceresi — alıcı kabul ettikten sonra satıcının "göndermeye hazırım" demesi için tanınan süre (03 §2.3, §4.2). `SellerConfirmDeadline`'ı besler |
| `payment_timeout_min_minutes` | Timeout | int | — | Ödeme timeout minimum |
| `payment_timeout_max_minutes` | Timeout | int | — | Ödeme timeout maksimum |
| `payment_timeout_default_minutes` | Timeout | int | — | Ödeme timeout varsayılan |
| `delivery_timeout_minutes` | Timeout | int | — | Satıcı teslimat penceresi — ödeme emanete girdikten sonra satıcının item'ı doğrudan alıcıya göndermesi için tanınan süre (02 §2.2 adım 6). `DeliveryDeadline`'ı besler (T124) |
| `timeout_warning_ratio` | Timeout | decimal | 0.75 | Uyarı gönderim oranı (ör: 0.75) — WP12'de seeded default; admin-tunable (0<x<1). Read-path `warningThresholdPercent`=oran×100 (07 §7.1/§7.5) + uyarı bildirimi job zamanlaması bu oranı kullanır |
| `commission_rate` | Commission | decimal | 0.02 | Komisyon oranı (%2) |
| `min_transaction_amount` | Limit | decimal | — | Minimum işlem tutarı |
| `max_transaction_amount` | Limit | decimal | — | Maksimum işlem tutarı |
| `max_concurrent_transactions` | Limit | int | — | Eşzamanlı aktif işlem limiti |
| `new_account_transaction_limit` | Limit | int | — | Yeni hesap işlem limiti |
| `new_account_period_days` | Limit | int | — | Kaç gün "yeni hesap" sayılır |
| `cancel_limit_count` | Limit | int | — | Belirli sürede izin verilen iptal sayısı |
| `cancel_limit_period_hours` | Limit | int | — | İptal limit periyodu |
| `cancel_cooldown_hours` | Limit | int | — | İptal sonrası cooldown süresi |
| `gas_fee_protection_ratio` | Commission | decimal | 0.10 | Gas fee koruma eşiği (%10) |
| `price_deviation_threshold` | Fraud | decimal | 1.0 | Piyasa fiyat sapma eşiği (oran; 1.0 = %100, WP4a). 08 §7.3 tek-kaynak varyansı için geniş tutulmasını önerir; `> 0` (open-`(0,1)` ratio değil) |
| `high_volume_amount_threshold` | Fraud | decimal | — | Yüksek hacim tutar eşiği |
| `high_volume_count_threshold` | Fraud | int | — | Yüksek hacim işlem sayısı eşiği |
| `high_volume_period_hours` | Fraud | int | — | Yüksek hacim kontrol periyodu |
| `monitoring_post_cancel_24h_polling_seconds` | Monitoring | int | 30 | İptal sonrası ilk 24 saat polling aralığı (saniye) |
| `monitoring_post_cancel_7d_polling_seconds` | Monitoring | int | 300 | 1-7 gün arası polling aralığı (saniye) |
| `monitoring_post_cancel_30d_polling_seconds` | Monitoring | int | 3600 | 7-30 gün arası polling aralığı (saniye) |
| `monitoring_stop_after_days` | Monitoring | int | 30 | İzleme durdurma süresi (gün) |
| `min_refund_threshold_ratio` | Monitoring | decimal | 2.0 | Minimum iade eşiği — iade < gas fee × bu oran ise iade yapılmaz, admin alert. **T149:** bu anahtar **TRON**'undur; Ethereum'un ayrı anahtarı `blockchain.ethereum.min_refund_threshold_ratio` (öneriyle kaydedildi — ⚠) (§1.4) |
| `open_link_enabled` | Feature | bool | false | Açık link yöntemi aktif mi |
| `hot_wallet_limit` | Wallet | decimal | — | Hot wallet maksimum bakiye limiti — aşıldığında admin alert, cold wallet transfer gerekir (05 §3.3) |
| `auth.banned_countries` | AccessControl | string | IR,KP,CU,MM | Geo-block ülke kodları CSV (ISO-3166-1 alpha-2); 'NONE' = engelsiz (T30, 02 §21.1, 03 §11a.1). **T169:** varsayılan FATF eylem çağrısı listesi (İran, Kuzey Kore, Myanmar) + Küba — proje sahibi kararı 2026-10-21 |
| `auth.min_steam_account_age_days` | AccessControl | int | 30 | Steam hesap minimum yaş eşiği (gün) — altındaysa giriş engellenir (T30, 02 §21.1, 03 §11a.2). **`0` = kapı tamamen kapalı** (`SettingsBasedAgeGateCheck` eşiği okuduktan sonra `thresholdDays <= 0` için `Allowed()` döner) ve bu değer AD9 üzerinden yazılabilir — negatif değerler reddedilir (WP5) |
| `wallet.payout_address_cooldown_hours` | Wallet | int | 24 | Satıcı ödeme adresi değişikliği sonrası cooldown süresi (saat). Cooldown süresince yeni işlem başlatma engellenir; mevcut CREATED davetler eski snapshot adresle devam eder (02 §12.3) |
| `wallet.refund_address_cooldown_hours` | Wallet | int | 24 | Alıcı iade adresi değişikliği sonrası cooldown süresi (saat). Cooldown süresince yeni işlem başlatma ve işlem kabul etme engellenir (02 §12.3) |
| `reputation.min_account_age_days` | Reputation | int | 30 | Hesap yaşı bu eşiğin altındaysa composite reputationScore null döner (T43, 02 §13) |
| `reputation.min_completed_transactions` | Reputation | int | 3 | Tamamlanmış işlem sayısı bu eşiğin altındaysa reputationScore null döner (T43) |
| `dormant_account_min_age_days` | Fraud | int | 30 | Dormant anomali kontrolü için minimum hesap yaşı (gün); altı 'yeni hesap' sayılır (T55, 02 §14.3) |
| `dormant_account_value_threshold` | Fraud | decimal | — | Dormant hesap tek işlem tutar eşiği (USDT) — 0 işlemli hesabın üzerinde denemesi flag tetikler (T55) |
| `multi_account.exchange_addresses` | Fraud | string | NONE | Çoklu hesap kontrolünde hariç tutulan bilinen exchange/custodial adres listesi (CSV); 'NONE' = yok (T56, 02 §14.3) |
| `platform.maintenance.active` | Platform | bool | false | Platform/Steam/blockchain bakım veya kesinti aktif mi (T63a, 07 §10.2) |
| `platform.maintenance.type` | Platform | string | NONE | Bakım/kesinti tipi (PLANNED_MAINTENANCE \| PLATFORM_MAINTENANCE \| STEAM_OUTAGE \| BLOCKCHAIN_DEGRADATION \| NONE) (T63a, 07 §10.2) |
| `platform.maintenance.message` | Platform | string | NONE | Kullanıcıya gösterilecek bilgilendirme mesajı; 'NONE' = yok (T63a, 07 §10.2) |
| `platform.maintenance.planned_end` | Platform | string | NONE | Tahmini bitiş zamanı (ISO 8601 UTC); 'NONE' = bilinmiyor/aktif değil (T63a, 07 §10.2) |
| `retention.outbox_message_days` | Retention | int | 30 | Processed OutboxMessage retention süresi (gün) (T63b, 06 §3.18) |
| `retention.processed_event_days` | Retention | int | 30 | ProcessedEvent retention süresi (gün) (T63b, 06 §3.19) |
| `retention.external_idempotency_days` | Retention | int | 30 | ExternalIdempotencyRecord retention süresi (gün) (T63b, 06 §3.21) |
| `retention.orphan_notification_days` | Retention | int | 365 | Bağımsız bildirim (TransactionId IS NULL) retention süresi (gün) (T63b, 06 §6.1) |
| `retention.user_login_log_days` | Retention | int | 365 | UserLoginLog retention süresi (gün) (T63b, 06 §6.1) |
| `retention.visit_days` | Retention | int | 180 | **(T172s, seed 87)** Site ziyaretlerinin saklama süresi (gün). Başlangıcı bundan eski ziyaretler gece işiyle adımlarıyla birlikte kalıcı silinir (§3.28, §6.1) |
| `monitoring.visit_event_daily_cap` | Monitoring | int | 500000 | **(T172s, seed 88)** Bir UTC gününde kaydedilecek en çok ziyaret adımı. Aşılınca o gün yeni adım yazılmaz ve bir kez uyarı loglanır; site etkilenmez (§3.29). Geçersiz ya da 0 → varsayılan |
| `retention.batch_size_outbox` | Retention | int | 1000 | Outbox retention job batch boyutu (tek iterasyon max kayıt) (T63b) |
| `retention.batch_size_notification` | Retention | int | 500 | Bağımsız bildirim retention job batch boyutu (T63b) |
| `retention.batch_size_user_login_log` | Retention | int | 1000 | UserLoginLog retention job batch boyutu (T63b) |
| `blockchain.refund_gas_fee_estimate_usdt` | Monitoring | decimal | 2.80 | İade gas fee tahmini (USDT) — RefundDecisionService eşik kararı; T74 sonrası runtime (T72, 08 §3.4)  **T169:** 2.0 → 2.60 = TRON depozitten iadenin ölçülen alt kolu (2,62 $) (öneriyle kaydedildi — ⚠) |  **T169a:** 2.60 → 2.80 — iade ücreti artık platformun tam zincir harcaması (açılış + %10 paylı yakma takviyesi + takviyenin bandı; 08 §3.1a); 2,80 = yeni depozitten USDT tutan alıcıya iadenin ana ağ maliyeti (8,44 TRX × 0,3313) (öneriyle kaydedildi — ⚠ PARA). Migration `T169a_DepositRefundDailyLimit` yalnız hâlâ 2.60 olan satırı taşır
| `blockchain.transfer_retry_intervals_minutes` | Monitoring | string | `1,5,15` | Outbound transfer (payout/refund/sweep) retry aralıkları (dakika, CSV); biter → FAILED + alert (T73, 08 §3.3). Kesinti istisnası: sağlık probu ağı kesintide işaretlediyse o ağın satırları `PENDING` bekler, deneme hakkı harcanmaz, `FAILED` olmaz (05 §3.3a) |
| `blockchain.sweep_trx_fallback_sun` | Monitoring | string | 15000000 | Depozit kaynak planı hiç hesaplanamazsa (zincir probu arızası) depozite gönderilen sabit TRX tutarı (SUN). Kilidin yetmediği transfer bu ayarı kullanmaz, yakacağı TRX'i transfer başına hesaplar (T74, 08 §3.3) |
| `reconciliation.schedule_cron` | Monitoring | string | `0 3 * * *` | Reconciliation job cron ifadesi (03:00 UTC); değişince host restart (T76, 05 §3.3) |
| `hot_wallet.monitor_cron` | Monitoring | string | `*/15 * * * *` | Hot wallet bakiye monitor job cron ifadesi (15 dk); değişince host restart (T77, 05 §3.3) |
| `hot_wallet.trx_balance_minimum` | Wallet | decimal | 1500 | Hot wallet TRX bakiye alt eşiği (TRX, gas için); altına düşerse audit + admin alert (T77, 05 §3.3). **T169:** 100 → 1500 = günde 10 TRON satışında 7 günlük yakma payı (satış başı ~22 TRX) (öneriyle kaydedildi — ⚠) |
| `blockchain.payout_gas_fee_estimate_usdt` | Commission | decimal | 2.25 | Satıcı payout gas fee tahmini (USDT) — `SellerPayoutQueueJob` gas-fee koruma split'inde kullanır: gas fee komisyon×%10 eşiğini aşarsa aşan kısım satıcının alacağından düşülür (WP1, 02 §4.7, 04 §7.3); T74 energy delegation sonrası runtime değerle değiştirilir  **T169:** 0.50 → 2.25 = TRON payout'unun ölçülen alt kolu; 0.50 gerçek maliyetin 1/4–1/9'uydu (öneriyle kaydedildi — ⚠) |
| `delivery.inventory_evidence_auto_release_enabled` | Delivery | bool | false | Envanter kanıtına dayalı otomatik teslimat onayı açık mı (T125, 02 §9.2). false iken kanıt kaydedilir (§3.5a) ama parayı tek başına serbest bırakmaz; alıcı onayı etkilenmez. Env ile açılamaz — bkz. DEPLOY_RUNBOOK §H |
| `payout_settlement_days` | Settlement | int | **7** | Mutabakat penceresi (gün) — teslimat doğrulandıktan sonra eşyanın izinin alıcının teklif listesinden sık okunmaya başladığı an (T129, 02 §4.5.1/§16.2). `PayoutEligibleAt = ItemDeliveredAt + bu değer`. **T172g (sahip kararı S3/K3, 2026-12-08): seed 8 → 7**; migration `T172g_TradeProtectionTrace` değeri yalnız hâlâ eski varsayılan (8) ise çeker, admin'in değiştirdiği değer korunur. Steam'in 7 günlük takas korumasını kapsamak zorundadır: **7'nin altına ayarlanamaz** (validator; alt sınır aynen). 8'in "marj günü" artık bir şey korumaz — güvenlik bağlam 2'deki iki görüş kuralındadır |
| `settlement.unreadable_escalation_hours` | Settlement | int | 48 | Mutabakat kontrolü envanter okunamadığı için sonuca varamadığında kaç saat sonra admin'e eskale edileceği (T129, 03 §2.4 adım 2). Ödeme her hâlükârda parkta kalır — eşik yalnız "ne zaman insana sorulur"u belirler |
| `settlement.reversal_auto_refund_enabled` | Settlement | bool | false | Geri alma tespitinde otomatik iade açık mı (T129 launch kapısı, `delivery.inventory_evidence_auto_release_enabled`'ın ikizi). false iken imza admin'e eskale edilir, parayı kendiliğinden hareket ettirmez — bkz. DEPLOY_RUNBOOK §I |
| `settlement.unprotected_second_sighting_minutes` | Settlement | int | 10 | **(T172g, seed 84; T172r: 60 → 10, migration yalnız hâlâ 60 olan satırı taşır)** Mutabakatta eşyanın izi alıcının korumasız bağlamında (2) **iki ayrı okumada** görülmeli; iki görüş arasındaki en kısa süre (dakika). Tek bayat/aykırı okumaya ve sınırdan hemen önce başlatılmış geri almanın görünüme gecikmeli yansımasına karşı. Anormal bir okumanın admin'e gitmesi için de aynı süre geçmiş olmalı. 0 ya da geçersiz değer varsayılana (10) düşer — asla "tek görüş yeter"e değil |
| `settlement.trace_read_interval_minutes` | Settlement | int | 15 | **(T172g, seed 85)** Mutabakat penceresindeki bir işlemin alıcı teklif listesinin kaç dakikada bir yeniden okunacağı. Yalnız sık okuma penceresi (`PayoutEligibleAt` − 10 dk … + 2 sa, 20 sn'de bir; T172r) dışında geçerlidir. Her okuma platform hesabının hız sınırlı kuyruğundan iki istek harcar (08 §2.6) |
| `settlement.protection_overdue_hours` | Settlement | int | 48 | **(T172g, seed 86)** Mutabakat `PayoutEligibleAt`'ten bu kadar saat sonra hâlâ doğrulanmadıysa admin'e **bir kez** eskale edilir (`SETTLEMENT_PROTECTION_OVERDUE`) — nedeni ne olursa olsun: iz hâlâ alıcının korumalı bağlamında (16; koruma Steam'in 7 gününden uzun sürmüş), iki görüş tamamlanmadı ya da anormal ve temiz okumalar dönüşümlü (doğrulama tur 2, S1; 05 §4.4a "Bekleme tavanı"). Ödeme parkta kalır; okunamama eşiği (`settlement.unreadable_escalation_hours`) ayrıdır |
| `blockchain.max_charged_gas_fee_usdt` | Monitoring | decimal | 10.0 | Kullanıcıdan kesilebilecek gas fee üst sınırı (USDT). Runtime tahmin bu değeri aşarsa tahmin **reddedilir** (kırpılmaz) ve statik fallback kesilir. Sağlıklı bir tahmini değil bozuk bir tahmini yakalamak içindir; 0 = tavan kapalı (08 §3.1a) |
| `non_delivery_window_days` | Fraud | int | 30 | Teslim etmeme yaptırımının yuvarlanan penceresi (gün) — 02 §14.2. Sayılan olaylar ve istisnaları 02 §14.2'de. 0 ya da okunamaz değer kuralı **kapatır** (varsayılana düşmez) |
| `non_delivery_flag_count` | Fraud | int | 2 | Pencere içindeki kaçıncı teslim etmeme olayında satıcı hesabına `ABNORMAL_BEHAVIOR` flag'i (`flagDetail.pattern = NON_DELIVERY_REPEAT`, 07 §9.3) yazılacağı. 0 = kural kapalı |
| `non_delivery_suspend_count` | Fraud | int | 3 | Pencere içindeki kaçıncı teslim etmeme olayında satıcı hesabının **otomatik** askıya alınacağı — süresiz, admin kaldırır. 0 = kural kapalı |
| `blockchain.ethereum.refund_gas_fee_estimate_usdt` | Monitoring | decimal | 0.20 | **T148 — Ethereum.** İade gas fee yedeği (USDT): runtime tahmin alınamazsa kesilir; en düşük iade eşiğinin girdisi. TRON karşılığı `blockchain.refund_gas_fee_estimate_usdt` (öneriyle kaydedildi — ⚠). **T169:** 0.50 → 0.20 — en pahalı iadeyi (88.201 gas) 0,92 gwei'ye kadar karşılar; daha pahalı günde farkı platform öder (öneriyle kaydedildi — ⚠) |
| `blockchain.ethereum.payout_gas_fee_estimate_usdt` | Commission | decimal | 0.50 | **T148 — Ethereum.** Satıcı payout gas fee yedeği (USDT). Ethereum'da payout ücretini platform tavana kadar üstlenir (08 §3.7.7, T149) (öneriyle kaydedildi — ⚠) |
| `blockchain.ethereum.max_charged_gas_fee_usdt` | Monitoring | decimal | 10.0 | **T148 — Ethereum.** Kullanıcıdan kesilebilir gas fee üst sınırı; aşan tahmin reddedilir, yedek kesilir (öneriyle kaydedildi — ⚠, T149 gözden geçirir) |
| `blockchain.ethereum.fee_cap_usd_per_transfer` | Commission | decimal | 0.50 | **T148 — Ethereum.** Platformun üstlendiği ağ ücreti tavanı, gönderim başına (sweep işlemi ve payout ayrı; satış başı en çok 1 $). Tavanın üstünde sweep/payout bekler; iade ve soğuk aktarım da aynı tavana bağlıdır, tavan üstünde bekler (08 §3.7.7; T142 önerisi (öneriyle kaydedildi — ⚠); uygulayan T149; iade/soğuk aktarım T152 yönetici kararı 2026-10-18) |
| `blockchain.ethereum.fee_cap_wait_alarm_minutes` | Monitoring | int | 180 | **T148 — Ethereum.** Tavan yüzünden kesintisiz bekleyen sweep/payout bu süreyi aşarsa admin alarmı (3 saat; 08 §3.7.7; T142 (öneriyle kaydedildi — ⚠); uygulayan T149, T158) |
| `blockchain.ethereum.finality_stall_alarm_minutes` | Monitoring | int | 30 | **T148 — Ethereum.** Son `finalized` bloğun yaşı bu süreyi aşarsa alarm (08 §3.7.8; T142 (öneriyle kaydedildi — ⚠); uygulayan T158) |
| `blockchain.ethereum.hot_wallet_eth_balance_minimum` | Wallet | decimal | 0.06 | **T148 — Ethereum.** Sıcak cüzdan ETH tabanı (payout, sweep sonrası iade, soğuk aktarım gas'ı); altına inerse admin alarmı (08 §3.7.5; T142 (öneriyle kaydedildi — ⚠); uygulayan T153, T158). TRON karşılığı `hot_wallet.trx_balance_minimum` |
| `blockchain.ethereum.fuel_wallet_eth_balance_minimum` | Wallet | decimal | 0.06 | **T148 — Ethereum.** Yakıt cüzdanı ETH tabanı; altına inerse admin alarmı (08 §3.7.5; T142 (öneriyle kaydedildi — ⚠); uygulayan T153, T158) |
| `blockchain.tron.network_fee_buffer_ratio` | Commission | decimal | 0.007 | **T149 — TRON ağ ücreti satırı.** Sweep'e kadar (~8 gün) TRX fiyat oynamasına karşı tampon: satır = `YUKARI_2(sweep maliyeti TRX × canlı TRX/USDT × (1 + oran))`. 0,007 = 02 §5 örneği (8,44 TRX × 0,34 × 1,007 = 2,8901 → 2,90) (öneriyle kaydedildi — ⚠). `0 ≤ x < 1` |
| `blockchain.tron.network_fee_fallback_usdt` | Commission | decimal | 3.00 | **T149.** Kabul anında sweep tahmini alınamazsa (servis/zincir/kur erişilemez ya da tahmin `blockchain.max_charged_gas_fee_usdt`'yi aşar) satıra yazılan sabit değer, 2 haneye yukarı yuvarlanır; kabul tahmine bloke olmaz (öneriyle kaydedildi — ⚠) (08 §3.1a) |
| `blockchain.ethereum.min_refund_threshold_ratio` | Monitoring | decimal | 2.0 | **T149 — Ethereum.** En düşük iade eşiği çarpanı (net iade < gas × oran → iade yok, admin uyarısı); canlı tahmin kullandığı için Ethereum'da yalnız tozu engeller (02 §4.6). TRON karşılığı `min_refund_threshold_ratio` |
| `blockchain.tron.min_transaction_amount_usdt` | Limit | decimal | 50 | **T169 — TRON'un kendi en düşük satış tutarı.** Fiyatı bunun altındaki ilan TRON'u kabul edemez, alıcı TRON'da ödeyemez (422 `NETWORK_MIN_AMOUNT_NOT_MET`, 07 §7.2/§7.6); sihirbaz ve kabul formu TRON'u devre dışı gösterir (07 §7.4 `networkMinPrices`, §7.5 `networkQuotes[].unavailableReason`). Satır bozuk/eksikse kod tarafı varsayılan (50) geçerlidir — kural sessizce düşmez. Ethereum'un böyle bir satırı yok. Proje sahibi kararı 2026-10-21 |
| `outbound.auto_send_enabled` | Settlement | bool | false | **T169 ⚠ PARA — ödeme açılış kapısı (11 T175).** `false` iken her `SELLER_PAYOUT` ve `*_REFUND` satırı admin onayı bekler (07 §9.35 AD40/AD41, `BlockchainTransaction.ApprovedAt`); `SWEEP` ve `REFUND_FEE_SWEEP` beklemez. Env'den doldurulamaz (T125/T129 kapıları gibi `Default` seed, yalnız admin açar); satır okunamazsa kapı kapalı sayılır. Test boyunca kapalı (proje sahibi kararı 2026-10-21); ilk en az 5 gerçek teslimat elle incelendikten sonra açılır — DEPLOY_RUNBOOK §M |
| `blockchain.tron.deposit_refund_daily_limit_usdt` | Limit | decimal | 100 | **T169a ⚠ PARA — depozitten iade günlük tavanı (proje sahibi kararı 2026-10-21).** TRON'da depozit adreslerinden yapılan iadelerin herhangi bir 24 saatteki toplam üst sınırı (USDT). Aşacak iade `PENDING` bekler (deneme hakkı harcanmaz, `FAILED` olmaz), admin alarmı; pencere açılınca ya da AD42 ile gider (08 §3.3c). Seed yapılandırılmış (`Default`) — env'den doldurulmaz. Okunamaz / ≤ 0 → 100 |
| `blockchain.ethereum.deposit_refund_daily_limit_usdt` | Limit | decimal | 100 | **T169a ⚠ PARA.** Ethereum'un karşılığı; yalnız sweep'ten önce depozitten çıkan iadeler sayılır (sweep sonrası sıcak cüzdan iadesi sayılmaz) |
| `outbound.dispatch_paused` | Settlement | bool | false | **T172a ⚠ PARA — gönderim işinin durdurma anahtarı.** `false` dışında okunan her değer (true, boş, bozuk) gönderim işini durdurur: hiçbir giden satır (ödeme, iade, sweep; her ağ; onaylı ya da değil) gönderilmez, `RetryCount` artmaz, `FAILED` olmaz; anahtar her gönderimden önce yeniden okunur. **Satır yoksa da durur** (T172a doğrulama S4-2, öneriyle kaydedildi — ⚠ PARA: T172a migration'ından eski bir yedek geri yüklenince satır yoktur; "durmadı" saymak geri yüklenen `PENDING` satırları gönderirdi). Migration satırı `false` ile tohumladığı için olağan işletimde etkisizdir; satırsız veritabanı her tur uyarı yazar ve `outbound-dispatch-paused` alarmı (30 dk) çalar. Onay işi, izleme ve kuyruklama sürer. Veritabanı geri yüklemesinden sonra imza servisleri kapatma aracının (07 §9.32) zincir okuması için açıkken kullanılır — DEPLOY_RUNBOOK §N.8. Env'den doldurulamaz (`Default` seed) |
| `marketplace.*` (43) ve `retention.marketplace_days` | Marketplace | — | — | **T182 — pazar yerinin 44 ayarı, seed 89–132.** Anahtar, varsayılan ve sınırların tablosu §9.7'dedir. Env'den doldurulmaz. `marketplace.enabled` T207'ye kadar açılamaz |

> **Anahtar yeniden adlandırma (T123, 2026-08-13):** `trade_offer_seller_timeout_minutes` → **`seller_confirm_timeout_minutes`**, `trade_offer_buyer_timeout_minutes` → **`delivery_timeout_minutes`**. İki ad da custodial dönemden kalmıştı ve v3.0'da **ikisi de yanlıştı**: platform artık trade offer oluşturmuyor (03 §2.3 notu) ve — pahalı olan yarısı — "buyer" anahtarı **satıcının** teslimat penceresini besliyordu, yani admin satıcı teslimatsızlığını "Alıcı trade offer timeout süresi" etiketli bir kutudan yönetiyordu (T119 sorumluluk denetimi). Satır `Id`'leri değişmedi → migration bir `UpdateData`'dır; admin'in girdiği `Value` korunur. Env bootstrap adı anahtardan türetildiği için deploy adları da değişti: `SKINORA_SETTING_SELLER_CONFIRM_TIMEOUT_MINUTES` / `SKINORA_SETTING_DELIVERY_TIMEOUT_MINUTES` (DEPLOY_RUNBOOK §A #2/#6).

> **API lehçesi:** `GET /admin/settings` (07 §9.8) bu satırları daha ince bir **API kategori** kümesiyle döndürür (ör. `Limit` → `transaction_limits` / `cancel_rules` / `new_account`; `AccessControl` → `geo_blocking` / `age_verification`; `Wallet` → `wallet_security`; `Feature` → `buyer_identification`). DB `Category` kolonu index hedefidir (`IX_SystemSettings_Category`); sunum (label/unit/API kategori) eşlemesi `SystemSettingsCatalog` kodundadır. Sanctions taraması (yaptırımlı adres listesi) ayrı admin yüzeyinden yönetilir (T82) — SystemSetting değildir.

---

### 3.18 OutboxMessage

Event outbox — state geçişlerinde event kaybını önler.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | EventId olarak da kullanılır |
| `EventType` | string(200) | NOT NULL | Event adı (ör: "TransactionCreatedEvent") |
| `Payload` | text | NOT NULL | JSON — event verisi |
| `Status` | int | NOT NULL, DEFAULT 0 | Enum: OutboxMessageStatus |
| `RetryCount` | int | NOT NULL, DEFAULT 0 | Yeniden deneme sayısı |
| `ErrorMessage` | string(2000) | NULL | Son hata mesajı |
| `CreatedAt` | datetime | NOT NULL | |
| `ProcessedAt` | datetime | NULL | İşlenme zamanı |
| `NextAttemptAt` | datetime | NULL | **T150.** FAILED kaydın en erken yeniden deneme zamanı (UTC). Her başarısızlıkta `şimdi + 5 sn · 2^(RetryCount−1)`, en çok 15 dk (`Outbox:RetryBackoffBaseSeconds` / `RetryBackoffMaxSeconds`). PENDING kayıtta ve T150 öncesi yazılmış FAILED kayıtta NULL — o kayıt hemen denenir |

> **Kaynak:** 05 §5.1 — "State geçişi + OutboxMessages tablosuna event yazma → AYNI DB TRANSACTION."
>
> **Status-dependent CHECK constraint'ler:**
> - **PENDING**: `ProcessedAt NULL` — henüz işlenmemiş.
> - **PROCESSED**: `ProcessedAt NOT NULL` — başarıyla işlenmiş.
> - **FAILED**: `ProcessedAt NULL` — işleme başarısız, retry beklenir. `ErrorMessage` NOT NULL (hata sebebi zorunlu).
>
> **Retry semantiği (T150 ile güncellendi):** Dispatcher her turda önce en eski PENDING kayıtları, ardından **zamanı gelmiş** FAILED kayıtları (`NextAttemptAt IS NULL OR NextAttemptAt <= şimdi`, en uzun bekleyen önce) okur ve bu sırayla işler (performans indeksi: `WHERE Status IN (PENDING, FAILED)`). FAILED kayıtlar PENDING'e geri dönmez. RetryCount her denemede artırılır ve `NextAttemptAt` üstel geri çekilmeyle ileri alınır. `MaxRetryCount`'a (varsayılan 5) ulaşan denemede admin alert **bir kez** tetiklenir; kayıt FAILED kalır ve 15 dakikada bir denenmeye devam eder — bırakılmaz (ölü-mektup yok), çünkü böyle başarısız olan olaylar (servisi düşmüş bir ağın izleme başlatma olayı) servis dönünce yine teslim edilmelidir. Yeni olaylar her turda önce okunduğu için başarısız kayıtlar onları bekletmez; başarısız kayıtlara her turda en az `RetrySlotsPerBatch` (10) yer ayrılır. Gerekçe: T148 doğrulaması N1 — eskiden FAILED kayıtlar her yoklamada en eskiden, yeni kayıtlarla aynı partide yeniden okunuyordu; yapılandırılmış ama erişilemeyen bir ağın parti kadar başarısız olayı bütün kuyruğu durdurabiliyordu (backlog `OutboxNoBackoffOrDeadLetter`, T150'de kapandı).
>
> **Silme politikası:** Retention-based — işlenen kayıtlar 30 gün sonra toplu temizlenir (hard delete).

### 3.19 ProcessedEvent

Consumer idempotency — aynı event'in birden fazla işlenmesini önler.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `EventId` | guid | NOT NULL | OutboxMessage.Id mantıksal referansı (DB-level FK **değil** — aşağıdaki nota bkz.) |
| `ConsumerName` | string(200) | NOT NULL | Consumer adı (ör: "NotificationConsumer") |
| `ProcessedAt` | datetime | NOT NULL | İşlenme zamanı |

> **Kısıt:** EventId + ConsumerName çifti unique olmalı.
> **Kaynak:** 05 §5.1 — "Consumer event'i işledikten sonra EventId'yi kaydeder."
>
> **FK kararı:** ProcessedEvent.EventId → OutboxMessage.Id arasında DB-level FK tanımlanmaz. Sebep: her iki tablo da retention-based olup aynı batch cleanup job'ıyla birlikte temizlenir (30 gün). FK constraint cleanup sırasında silme sırası bağımlılığı yaratır ve batch işlemi zorlaştırır. İlişki uygulama seviyesinde korunur.
>
> **Silme politikası:** Retention-based — ilgili OutboxMessage temizlendiğinde birlikte temizlenir (hard delete). Cleanup job'ı önce ProcessedEvent, sonra OutboxMessage sırasıyla temizler.

### 3.20 AuditLog

Fon hareketleri, admin aksiyonları ve güvenlik olaylarının kalıcı, immutable audit kaydı. Loki log retention'ından bağımsız olarak DB'de süresiz saklanır.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | long | PK, IDENTITY | |
| `UserId` | guid | NULL | İlgili kullanıcı (system event ise null) |
| `ActorId` | guid | NOT NULL | Aksiyonu gerçekleştiren (user/admin/system service account) |
| `ActorType` | ActorType | NOT NULL | Enum: User, Admin, System |
| `Action` | AuditAction | NOT NULL | Enum: AuditAction (§2.19) |
| `EntityType` | string(100) | NOT NULL | Etkilenen entity tipi (ör: "Wallet", "Transaction", "User") |
| `EntityId` | string(100) | NOT NULL | Etkilenen entity ID. **T172m:** 50 → 100 (`SystemSetting.Key` uzunluğu; ayar değişikliğinde EntityId = ayar anahtarı, 51 karakterlik iki anahtar kaydedilemiyordu — migration `T172m_AuditLogEntityIdLength`) |
| `OldValue` | text | NULL | Önceki değer (JSON) |
| `NewValue` | text | NULL | Yeni değer (JSON) |
| `IpAddress` | string(45) | NULL | İşlemi yapanın IP adresi (IPv6 desteği) |
| `CreatedAt` | datetime | NOT NULL | Immutable timestamp |

> **İmmutable:** AuditLog kayıtları asla güncellenmez ve silinmez. UPDATE/DELETE operasyonu tanımlı değildir.
> **Kaynak:** Cüzdan bakiye değişiklikleri ve admin aksiyonları şu anda sadece Loki'de tutuluyor. Loki retention süresi sonrasında bu veriler kaybolur — finansal ve yasal uyumluluk için kalıcı DB kaydı gereklidir.
>
> **Silme politikası:** Append-Only (Kalıcı) — INSERT sonrası UPDATE/DELETE tanımlı değil. Arşivleme kapsamı dışında, süresiz canlı tabloda kalır.

### 3.21 ExternalIdempotencyRecord

Sidecar ve blockchain servislerinin receiver-side idempotency kaydı. Dış servislere gelen komutların tekrarlanmasını önler (05 §5.1).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | long | PK, IDENTITY | |
| `IdempotencyKey` | string(200) | NOT NULL | `X-Idempotency-Key` header değeri (EventId veya TransactionId + action) |
| `ServiceName` | string(100) | NOT NULL | Hangi servis (SteamSidecar, BlockchainService) |
| `Status` | string(20) | NOT NULL, CHECK IN ('in_progress', 'completed', 'failed') | İşlem durumu — yalnızca bu üç değer geçerlidir |
| `ResultPayload` | text | NULL | Side effect sonucu (JSON) — replay'de bu döndürülür |
| `LeaseExpiresAt` | datetime | NULL | in_progress lease süresi — bu zamandan sonra kayıt stale kabul edilir ve reclaim edilebilir |
| `CreatedAt` | datetime | NOT NULL | İlk istek zamanı |
| `CompletedAt` | datetime | NULL | Tamamlanma zamanı |

> **Kaynak:** 05 §5.1 — "Sidecar ve blockchain servisleri gelen key'i paylaşılan SQL Server'da kaydeder."
>
> **Benzersizlik:** `UNIQUE(ServiceName, IdempotencyKey)` — aynı key farklı servisler tarafından bağımsız kullanılabilir. Global `UNIQUE(IdempotencyKey)` kullanılmaz; servisler arası gereksiz çakışma ve coupling'i önlemek için scope servis bazlıdır.
>
> **Status-dependent CHECK constraint'ler:**
> - **in_progress**: `CompletedAt NULL`, `ResultPayload NULL`, `LeaseExpiresAt NOT NULL` — işlem devam ediyor, lease süresi set edilmiş.
> - **completed**: `CompletedAt NOT NULL`. `ResultPayload` NULL olabilir — side effect'siz komutlarda (ör: delete) sonuç payload'ı olmayabilir.
> - **failed**: `CompletedAt NULL` — başarısız istek tamamlanmamıştır, retry beklenir.
>
> **Retry semantiği:** Aynı idempotency key ile yeni istek geldiğinde mevcut kayıdın durumuna göre davranılır:
> - **in_progress**: İstek bloke edilir — önceki işlem devam ediyor, sonucu beklenir.
> - **completed**: Önceki `ResultPayload` döndürülür — side effect tekrarlanmaz (replay).
> - **failed**: Kayıt `failed → in_progress` olarak güncellenir ve işlem yeniden denenir. Başarılı olursa `completed`'a geçer.
>
> UNIQUE(ServiceName, IdempotencyKey) constraint bu akışı destekler — aynı key için yeni satır oluşturulamaz, mevcut satır güncellenir.
>
> **Concurrency acquisition kuralı:** Aynı key ile eşzamanlı isteklerde yarış koşulu oluşabilir. Atomik davranış:
> - **İlk kayıt oluşturma:** `INSERT ... IF NOT EXISTS` (veya INSERT + unique constraint catch). Kazanan istek `in_progress` kaydı oluşturur; kaybeden istek mevcut kaydı okur ve durumuna göre davranır (in_progress → bekle/block, completed → replay, failed → claim).
> - **Failed → in_progress claim:** Conditional update ile atomik: `UPDATE ... SET Status = 'in_progress' WHERE Status = 'failed'`. Etkilenen satır = 1 ise claim başarılı, 0 ise başka istek zaten claim etmiş — kaybeden mevcut sonucu bekler.
> - **Genel prensip:** Her state geçişi tek bir atomik SQL statement ile yapılır; application-level lock kullanılmaz. Bu, aynı anda iki worker'ın aynı komutu çalıştırma riskini ortadan kaldırır.
>
> **Exactly-once sınırı:** Bu tablo tek başına kesin exactly-once garantisi vermez. External side effect uygulandıktan sonra ama completed status yazılmadan servis çökerse, lease süresi sonunda kayıt stale → failed → reclaim akışına girer ve side effect tekrar tetiklenebilir. Bu nedenle **downstream provider'da da idempotent işlem zorunludur:**
> - Blockchain transferleri: aynı nonce veya operation key ile tekrar gönderim provider tarafında reddedilir.
> - Steam trade offer: aynı asset + alıcı kombinasyonu için duplicate offer Steam API tarafından engellenir.
> - Stale reclaim öncesi read-before-retry: servis mümkünse external state'i kontrol eder (ör: blockchain'de tx hash var mı?) ve zaten tamamlanmışsa kayıdı completed'a çeker.
>
> Bu çift katmanlı yaklaşım (receiver-side idempotency + provider-side idempotency) birlikte exactly-once semantiğini sağlar.
>
> **Stale in_progress recovery:** Servis çökmesi veya timeout nedeniyle in_progress'te kalan kayıtlar için lease mekanizması:
> - Kayıt in_progress'e geçerken `LeaseExpiresAt = NOW + lease_duration` set edilir (varsayılan: 5 dakika, servis tipine göre ayarlanabilir).
> - Yeni istek geldiğinde mevcut kayıt in_progress ise: `LeaseExpiresAt < NOW` kontrolü yapılır. Lease dolmuşsa kayıt **stale** kabul edilir ve `failed`'a düşürülüp normal retry akışına girer (conditional update: `WHERE Status = 'in_progress' AND LeaseExpiresAt < NOW`).
> - Lease dolmamışsa istek bloke edilir — önceki işlem hâlâ devam ediyor.
>
> **Silme politikası:** Retention-based — 30 gün sonra temizlenebilir.

### 3.22 ColdWalletTransfer

Hot wallet'tan cold wallet'a yapılan fon transferlerinin platform ledger kaydı. Reconciliation'da false mismatch önlemek için kullanılır (05 §3.3).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | long | PK, IDENTITY | |
| `Network` | int | NOT NULL | Enum: BlockchainNetwork (§2.25; T145) — sıcak/soğuk cüzdan çiftinin ağı (her ağın çifti ayrı, 08 §3.0) |
| `Amount` | decimal(18,6) | NOT NULL | Transfer edilen tutar |
| `Token` | int | NOT NULL | Enum: StablecoinType — USDT veya USDC (F8 hedefinde USDT) |
| `FromAddress` | string(50) | NOT NULL | Hot wallet adresi |
| `ToAddress` | string(50) | NOT NULL | Cold wallet adresi |
| `TxHash` | string(100) | NOT NULL, UNIQUE (`Network`+`TxHash`) | Blockchain transaction hash (kanonik biçim, §1.4) |
| `InitiatedByAdminId` | guid | FK → User, NOT NULL | Transferi başlatan admin |
| `CreatedAt` | datetime | NOT NULL | Transfer zamanı |

> **Kaynak:** 05 §3.3 — "Hot→cold transfer yapıldığında platform ledger'ında kayıt oluşturulur."
>
> **Silme politikası:** Append-Only (Kalıcı) — INSERT sonrası UPDATE/DELETE tanımlı değil. Arşivleme kapsamı dışında, süresiz canlı tabloda kalır.

### 3.23 SystemHeartbeat

Platform uptime takibi. Beklenmedik kesinti sonrası outage window hesaplaması için kullanılır (05 §4.4).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | int | PK, CHECK (Id = 1) | Tek satır (singleton) — Id sabit 1, ikinci satır DB seviyesinde engellenir |
| `LastHeartbeat` | datetime | NOT NULL | Son başarılı heartbeat zamanı |
| `UpdatedAt` | datetime | NOT NULL | Son güncelleme |

> **Kaynak:** 05 §4.4 — "Periyodik heartbeat job'ı LastHeartbeat timestamp'ını DB'ye yazar."
>
> **Silme politikası:** Güncellenir, silinmez — tek satırlık sistem tablosu.

### 3.24 ItemPriceCache

Steam Market `priceoverview` API çağrılarının on-demand cache'i (08 §7.3). Fraud modülünün fiyat sapma (`PRICE_DEVIATION`) kontrolü için kullanılır. Kullanıcıya fiyat **gösterilmez** — yalnızca arka uç fraud kontrolünde değerlendirilir (08 §7.1, 02 §14.1).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | uniqueidentifier | PK | Guid |
| `MarketHashName` | nvarchar(450) | NOT NULL, UQ | Steam Market kanonik item adı (URL-encoded olmadan ham hali — örn. `AK-47 \| Redline (Field-Tested)`) |
| `MedianPrice` | decimal(18,6) | NULL | `median_price` parse sonucu (08 §7.2 öncelik 1) — currency sembolü strip, binlik ayracı kaldır, nokta ondalık |
| `LowestPrice` | decimal(18,6) | NULL | `lowest_price` parse sonucu (08 §7.2 öncelik 2 — `median_price` yoksa fallback) |
| `FetchedAt` | datetime2 | NOT NULL | Son başarılı Steam Market API çağrısının zamanı — TTL hesabı bu alana göre yapılır |
| `Source` | nvarchar(20) | NOT NULL, CHECK | Veri kaynağı: `'STEAM_MARKET'` (MVP tek kaynak). Büyüme aşamasında alternatif agregator için (08 §7.5) |
| `CreatedAt` | datetime2 | NOT NULL | Audit |
| `UpdatedAt` | datetime2 | NOT NULL | Audit (upsert ile güncellenir) |

**Sabitler (kolon değil):**

| Konu | Değer | Gerekçe |
|------|-------|---------|
| App ID | `730` (CS2) | 08 §7.2 sabit endpoint parametresi — kolon olarak modellenmedi; MVP tek oyun |
| Currency | `USD` (`currency=1`) | 08 §7.2 sabit endpoint parametresi — kolon olarak modellenmedi; MVP tek para birimi |

**TTL semantiği (08 §7.3, §7.4):**

| Yaş | Durum | Aksiyon |
|-----|-------|---------|
| `≤ 24 saat` | Fresh | Cache değeri kullanılır |
| `24–48 saat` | Stale | Cache değeri kullanılır + arka planda yenileme tetiklenir |
| `> 48 saat` | Expired | Cache değeri kullanılmaz, API çağrısı zorunlu — başarısızsa fiyat kontrolü atlanır |

> **Negative caching:** API `success: true` ama `median_price`/`lowest_price` boş döndüğünde (no-price item) cache satırı **MedianPrice/LowestPrice = NULL** ile yazılır; `FetchedAt` yine güncellenir. Böylece $1800+ item'lar veya nadir item'lar için her sorguda Steam Market'a gidilmez (08 §7.1 bilinen kısıtlama — rate limit israfı önleme).
>
> **Silme politikası:** Update edilir (upsert), silinmez. Saklama politikası için bkz. §6.1.
>
> **Kaynak:** 08 §7.3 cache stratejisi (SQL Server, 24/48/48+ TTL) + 02 §14.1 fraud fiyat kontrolü.

### 3.25 SanctionedAddress

Yaptırımlı cüzdan adresi listesi (02 §21.1 sanctions screening, 03 §11a.3). MVP'de yalnız admin tarafından yönetilen manuel kayıt — OFAC SDN / EU / BM feed auto-sync entegrasyonu post-MVP (K-future). Hem cüzdan adresi pipeline'ında (02 §12.3 — `WalletAddressService`, `TransactionCreationService`, `TransactionAcceptanceService`) hem de Steam login pipeline'ında (07 §4.1 — `SteamAuthenticationPipeline`, mevcut wallet adresleri üzerinden) match kontrolü için kullanılır. Eşleşme tespit edildiğinde `FraudFlagType.SANCTIONS_MATCH` (`cascadeEmergencyHold = true`) tetiklenir.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | uniqueidentifier | PK | Guid |
| `Address` | nvarchar(64) | NOT NULL | Yaptırımlı cüzdan adresi, kanonik biçimde (§1.4; T145): TRON base58 büyük/küçük harfe duyarlı ve olduğu gibi, EVM adresi küçük harfle saklanır ve karşılaştırılır |
| `Network` | nvarchar(20) | NOT NULL, CHECK | Ağ: `'TRON'` / `'ETHEREUM'` (`BlockchainNetwork`, §2.25; T145 — önceki tek değer `'TRC-20'` migration'la `TRON`'a çevrildi). Eşleşme `(Network, kanonik Address)` üzerinden |
| `Source` | nvarchar(20) | NOT NULL, CHECK | Liste kaynağı: `'OFAC'`, `'EU'`, `'UN'`, `'MANUAL'`. MVP'de yalnız `'MANUAL'` admin entry; OFAC/EU/UN auto-sync K-future |
| `Reason` | nvarchar(500) | NULL | Admin tarafından girilen serbest metin sebep (ör. OFAC SDN list referansı, FBI bildirim no, vb.) |
| `ListedAt` | datetime2 | NOT NULL | Adresin listeye eklendiği orijinal tarih (admin entry için `CreatedAt` ile eşit; auto-sync için kaynak feed'in `listing_date`'i — T-future) |
| `AddedByAdminId` | uniqueidentifier | NULL, FK → User.Id | MANUAL kaynak için admin guid; auto-sync (OFAC/EU/UN) için NULL — SYSTEM aktör |
| `IsActive` | bit | NOT NULL, default 1 | Soft deactivation — `DELETE /admin/sanctions/addresses/:id` bu flag'i `false` yapar (audit izi korunur). Match sorguları yalnız `IsActive = true` satırları arar |
| `CreatedAt` | datetime2 | NOT NULL | Audit |
| `UpdatedAt` | datetime2 | NOT NULL | Audit (deactivate sırasında güncellenir) |

**İndeksler:**

| İndeks | Tip | Gerekçe |
|--------|-----|---------|
| `UQ_SanctionedAddresses_Network_Address_Active` | UNIQUE (`Network`, `Address`), filtered (`WHERE IsActive = 1`) | Aynı ağda aktif bir adres iki kez listede olamaz (T145: anahtar ağı içerir). Deactivate edilen adres yeniden eklenebilir (filtered UQ izin verir, audit izi olarak deaktif satır kalır). **Match lookup hot-path'ini de karşılar** — pipeline her cüzdan adresi girişinde yalnız aktif satırları (`IsActive = 1`) sorgular (07 §5.3, §5.4, §6.4, §6.6); filtered UQ tam bu predikatı kapsadığı için ayrı bir non-filtered lookup index'ine gerek yoktur |

**Soft deactivation semantiği:**

| Durum | Etki |
|-------|------|
| `IsActive = true` | Match sorguları satırı bulur. Yeni adres kaydı / login pipeline match → fraud flag + emergency hold cascade |
| `IsActive = false` | Match sorguları satırı görmez. Adres tekrar listeye eklenebilir (filtered UQ izin verir). Geçmiş deaktif satır audit kanıt amaçlı korunur |

> **MVP scope:** Yalnız admin-managed manuel liste. OFAC SDN / EU / BM feed JSON auto-sync (günlük Hangfire job) post-MVP — `Source = OFAC`/`EU`/`UN` değerleri reserved.
>
> **Silme politikası:** Hard delete tanımlı değil. Soft deactivation (`IsActive = false`) ile audit izi korunur (07 AD24 endpoint'i).
>
> **Append-only mu?** Hayır — `IsActive` flag'i ve `UpdatedAt` güncellenebilir. Ancak `Address` ve `ListedAt` immutable: bir kez yazıldıktan sonra UPDATE ile değiştirilmez (uygulama seviyesinde — `AdminSanctionsService` yalnız `IsActive`/`Reason`/`UpdatedAt` günceller).
>
> **Kaynak:** 02 §21.1 sanctions screening + 03 §11a.3 (eşleşme → flag + EMERGENCY_HOLD cascade) + 07 §9.23–§9.25 admin endpoint'leri.

### 3.26 DepositRefundLimitLock *(T169a)*

Depozitten iade günlük tavanının (08 §3.3c) **ağ başına kilit satırı**. Gönderim işi bir depozit iadesini tavana tartarken aynı veritabanı işleminde ağının satırını `UPDATE` eder (`LockedAt = şimdi`); güncellemenin özel satır kilidi işlem bitene kadar sürer, böylece aynı ağın ikinci bir dağıtıcısı (ikinci tur, ikinci makine) bekler ve iki iade aynı toplamı okuyup birlikte tavanı aşamaz. Öteki ağın satırı etkilenmez. Ayrı tablo bilerek: `RowVersion` / audit taşımaz, başkasının düzenlediği bir satıra (ör. `SystemSetting`) dokunmaz. Ham SQL yok (`NoRawSqlConventionTests`) — EF `ExecuteUpdate`.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Network` | nvarchar(20) | PK | `BlockchainNetwork` (§2.25). Her ağ için bir satır, migration `T169a_DepositRefundDailyLimit` ile seed (`TRON`, `ETHEREUM`) |
| `LockedAt` | datetime2 | NULL | Kilidin son alındığı an (yalnız teşhis) |

> **Satır yoksa** tartı yapılmaz ve iade gönderilmez (hata loglanır) — kilitsiz bir tartı iki iadenin aynı toplamı okumasına izin verirdi.

### 3.27 LoginRejection *(T172s)*

Reddedilen giriş denemesi. Append-only. Giriş hattı kararını verdikten **sonra**, kendi veritabanı bağlamında yazılır; yazılamazsa hata loglanır ve kullanıcıya dönen cevap değişmez.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | long | PK, IDENTITY | |
| `Reason` | string(30) | NOT NULL | `LoginRejectionReason` (§2.28) |
| `SteamId` | string(20) | NULL | Yalnız Steam'in doğruladığı kimlik; `AUTH_FAILED`'da NULL (iddia edilen kimlik yazılmaz) |
| `UserId` | guid | NULL | O kimliğe ait hesap varsa. FK yok: güvenlik kaydı hesabın ömrüne bağlı değildir |
| `Detail` | string(200) | NULL | Nedenin ayrıntısı: Steam'in ret nedeni, ülke kodu, eşleşen liste, `accountAgeDays=…;requiredDays=…` |
| `IpAddress` | string(45) | NOT NULL | Bilinmiyorsa `unknown` |
| `CountryCode` | char(2) | NULL | §3.2 ile aynı çözücü |
| `UserAgent` | string(256) | NULL | |
| `CreatedAt` | datetime | NOT NULL | |

> **Kapsam dışı:** yeniden doğrulama (07 §4.6–§4.7) retleri buraya yazılmaz; giriş değildir ve oturumu olan bir hesabın içinden gelir. İkisi de teknik logda kalır.

### 3.28 Visit *(T172s)*

Bir tarayıcının siteye bir ziyareti. Admin izleme ekranı (07 §9.36) içindir; işlem ve para mantığı okumaz. Kim ne yazabilir: 07 §10.4.

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | guid | PK | |
| `ClientVisitId` | guid | NOT NULL | Tarayıcının ziyaret kimliği. Ziyaret bitip aynı kimlikle yenisi açılırsa ya da hesap silinirse satırın kendi `Id`'sine çevrilir (tarayıcıyla bağı kopar) |
| `UserId` | guid | NULL | Yalnız doğrulanmış oturumdan; istek gövdesinden asla. Kimliksiz ziyaret ilk oturumlu işarette hesaba bağlanır. FK yok |
| `VisitorKey` | varchar(32) | NOT NULL | HMAC-SHA256(günün rastgele tuzu, IP + `\|` + tarayıcı metni), ilk 32 hex. Tuz her UTC gününde değişir (§8.11): tekil ziyaretçi yalnız gün içinde sayılabilir |
| `StartedAt` | datetime | NOT NULL | İlk işaret |
| `LastSeenAt` | datetime | NOT NULL | Son işaret |
| `ActiveSeconds` | int | NOT NULL | Sitenin ekranda olduğu süre: ön plandaki iki işaretin arası, en çok 45 sn sayılır |
| `IsForeground` | bool | NOT NULL | Son işarette site ön planda mıydı — bitiş kuralının girdisi |
| `EndedAt` | datetime | NULL | Bitiş; NULL = süren ya da henüz yazılmamış |
| `EndReason` | string(10) | NULL | `VisitEndReason` (§2.31) |
| `EntryRouteKey` | string(100) | NOT NULL | İlk sayfanın şablonu |
| `ReferrerHost` | string(100) | NULL | Geldiği sitenin alan adı; yol ve sorgu yok, kendi alan adımız yazılmaz |
| `DeviceType` | string(10) | NOT NULL | §2.29 |
| `Device` | string(60) | NULL | Kısa ad (`Chrome · Windows`) |
| `CountryCode` | char(2) | NULL | |
| `Locale` | string(5) | NOT NULL | Sitenin dili |
| `PageViewCount`, `ActionCount`, `ErrorCount` | int | NOT NULL | Yazılan adımların sayısı |

**Yaşam kuralı** (tek yer: `VisitLifecycle`): bitiş yazılmışsa ziyaret bitmiştir. Yazılmamışsa ön planda 2 dakikadan uzun sessizlik `LOST`, arka planda 30 dakikadan uzun sessizlik `IDLE` sayılır; bitiş anı son işarettir. Okuma bunu anında hesaplar, gece işi satıra yazar. `LEFT`'ten sonra hareket gelirse bitiş kaldırılır; çıkıştan ya da 30 dakikadan uzun sessizlikten sonra gelen hareket ise yeni ziyaret açar.

> **IP ve ham tarayıcı metni bu tablolarda hiçbir kolonda yoktur.** Yazılan metin, cüzdan adresi, takas bağlantısı, e-posta, davet kodu ve sorgu dizesi de yoktur: sunucu yalnız izin listesindeki sayfa ve düğme anahtarlarını ve kod biçimli (`^[A-Z0-9_]{1,100}$`) ayrıntıyı kabul eder.

### 3.29 VisitEvent *(T172s)*

Ziyaretin bir adımı. Append-only; ziyaret başına en çok 1000 satır (fazlası yazılmaz, ziyaretin saatleri işlemeye devam eder).

| Field | Tip | Kısıt | Açıklama |
|-------|-----|-------|----------|
| `Id` | long | PK, IDENTITY | |
| `VisitId` | guid | FK → Visit, NOT NULL | |
| `Kind` | string(10) | NOT NULL | §2.30 |
| `RouteKey` | string(100) | NOT NULL | Sayfa şablonu (`/transactions/[id]`); gerçek kimlik ya da davet kodu değil |
| `TransactionId` | guid | NULL | Sayfa bir işlemle ilgiliyse. FK yok ve varlığı denetlenmez; bulunamazsa ekran bağlantısız gösterir |
| `ActionKey` | string(60) | NULL | Yalnız `ACTION`'da; katalog 07 §10.4 |
| `Detail` | string(100) | NULL | Hata kodu, ağ adı gibi kod |
| `OccurredAt` | datetime | NOT NULL | Sunucu saati − tarayıcının bildirdiği yaş (en çok 60 sn) |

### 3.30 MarketplaceAccount *(T182)*

Kullanıcı başına tam bir satır; kullanıcı kaydıyla aynı veritabanı işleminde açılır, var olan kullanıcılara geçiş yazar (§9.12). Gerekçe: satır iki kanalın ortak kilididir; ilk ihtiyaçta oluşsaydı aynı kullanıcının iki eşzamanlı P2P isteğinden ikincisi birincil anahtar ihlali alırdı. Bu yüzden satırın varlığı "satıcı" demek değildir: hiç ilan açmamış kişinin `PublicId`'si dışarıda tanınmaz (07 MK4). `RowVersion` **taşımaz**: satır, iki kanalın ortak kilididir (05 §12.5); sürüm denetimi P2P isteğinde gereksiz çakışma hatası üretirdi.

| Field | Tip | Kısıt | Açıklama |
|---|---|---|---|
| `UserId` | guid | PK, FK → User | |
| `PublicId` | guid | NOT NULL, UNIQUE | Satıcının dışarıya görünen kimliği (`sellerId`). Rastgele üretilir (`Guid.NewGuid`); `UserId` ya da SteamID'den türetilmez, veritabanında sıralı üretilmez |
| `LockedAt` | datetime | NULL | Kilidin son alındığı an (yalnız teşhis) |
| `IsSelling` | bool | NOT NULL, DEFAULT 1 | "Satıştayım" anahtarı |
| `NoResponseSince` | datetime | NULL | Dolu = cevapsızlık yüzünden gizli; satıcı açınca boşalır |
| `NoResponsePeriodId` | guid | NULL | O cevapsızlık döneminin kimliği (§3.36) |
| `InventoryPrivateSince` | datetime | NULL | Dolu = gizli envanter yüzünden gizli; satıcı açınca envanter yeniden okunur |
| `InventoryPrivatePeriodId` | guid | NULL | Art arda kapanışların tek olay sayılması için |
| `SalesBannedUntil` | datetime | NULL | Satış yasağının sonu |
| `SalesFaultsCountedFrom` | datetime | NULL | Sayaç bu andan sonraki olayları sayar; yasağın bitiş anı yazılır |
| `BuyerBannedUntil` | datetime | NULL | Alıcı yasağının sonu; yalnız pazar yerini etkiler. Bu andan önceki kapanışlar bir daha sayılmaz; elle kaldırmak için boşaltılmaz, şimdiye çekilir (T194, ⚠) |
| `ActiveSellerReviewId` | guid | NULL, FK → MarketplaceReview | Dolu = satıcı incelemesi sürüyor ya da onaylanmadı; ilanlar gizli |
| `VolumeRuleExemptUntil` | datetime | NULL | Onaylanan incelemeden sonra yüksek hacim kuralının uygulanmadığı sürenin sonu |
| `TradeEligibility` | string(20) | NOT NULL, DEFAULT `UNKNOWN` | §2.42. Takas uygunluğunun **son bilinen** sonucu. Liste buna, sipariş taze kontrole bakar (02 §24.2). `UNKNOWN` ilanı gizler: ilk yayında zaten taze kontrol yapılır |
| `TradeEligibilityCheckedAt` | datetime | NULL | |
| `InventoryReadAt` | datetime | NULL | Arka plan taramasının sırası (en eski önce; NULL ilk) |
| `ApprovalSampleCount` | int | NOT NULL, DEFAULT 0 | Son 90 günde onaylanan sipariş (ölçünün paydası) |
| `AverageApprovalSeconds` | int | NULL | 3 örneğin altında NULL |
| `DeliverySampleCount` | int | NOT NULL, DEFAULT 0 | Son 90 günde ödenip sonuçlanan sipariş |
| `DeliveryRate` | decimal(5,4) | NULL | 3 örneğin altında NULL |
| `CompletedSaleCount` | int | NOT NULL, DEFAULT 0 | İki kanalda **satıcı olarak** tamamlanan işlem. `User.CompletedTransactionCount` kullanılamaz: o alımları da sayar. Kaynağı `Transaction`'dır (`SellerId`, `COMPLETED`): 3. geçiş geçmiş işlemlerden doldurur (§9.12), işlem tamamlanınca iki kanalda da bir kez artar, gece işi (`MarketplaceSellerMetricsJob`) baştan hesaplar |
| `CreatedAt`, `UpdatedAt` | datetime | NOT NULL | |

Mobile Authenticator, hesap işareti, askı ve kapalı hesap burada saklanmaz; `User` ve `FraudFlag`'ten o an okunur, ikinci kopya eskirdi.

### 3.31 MarketplaceProduct *(T182)*

| Field | Tip | Kısıt | Açıklama |
|---|---|---|---|
| `Id` | guid | PK | |
| `MarketHashName` | string(200) | NOT NULL, UNIQUE | Steam pazar adı |
| `Slug` | string(220) | NOT NULL, UNIQUE | `itemSlug`. Ad iki üründe aynı parçayı üretirse sonuna kısa ek gelir |
| `Category` | string(20) | NOT NULL | §2.43 |
| `Weapon` | string(60) | NULL | Steam'in İngilizce silah adı, olduğu gibi (`AK-47`, `M4A1-S`, `Karambit`). Kapalı liste değildir: yeni silah çıkınca katalog kendiliğinden genişler. Süzgeç değeri de bu metindir |
| `Exterior` | string(20) | NULL | §2.44; aşınması olmayan eşyada NULL |
| `IsStatTrak`, `IsSouvenir` | bool | NOT NULL | |
| `Rarity` | string(40) | NULL | |
| `IconUrl` | string(500) | NULL | Ürünün Steam görseli; kişiye bağlı değildir |
| `SteamPrice` | decimal(18,6) | NULL | Yalnız pazar yerinin fiyatı; 0 yazılmaz. `ItemPriceCache` kullanılmaz (05 §12.2). Okuyan kod yaşına bakan `SteamPriceRules.UsablePrice`'ı kullanır (48 saat; 08 §11.9) |
| `SteamPriceFetchedAt` | datetime | NULL | Son başarılı okuma. Başarısız okuma fiyatı ve bu tarihi değiştirmez |
| `SteamPriceAttemptedAt` | datetime | NULL | Son deneme; istekten **önce** yazılır. Başarısız ürün sıranın başını tutmasın; son bir dakikanın damgaları istek hızını da sayar (T188) |

### 3.32 MarketplaceListing *(T182)*

| Field | Tip | Kısıt | Açıklama |
|---|---|---|---|
| `Id` | guid | PK | `listingId`; rastgele |
| `SellerId` | guid | FK → User, NOT NULL | |
| `ProductId` | guid | FK → MarketplaceProduct, NOT NULL | |
| `Status` | string(20) | NOT NULL | §2.35 |
| `CloseReason` | string(40) | NULL | §2.36; yalnız `CLOSED`'da dolu |
| `PendingCloseReason` | string(40) | NULL | `RESERVED` iken yönetici ilanı kaldırdı (`ADMIN_REMOVED`) ya da bekleyen incelemeyi reddetti (`REVIEW_REJECTED`); sipariş bitince uygulanır. İkisi de olursa `ADMIN_REMOVED` kalır |
| `ClosedAt` | datetime | NULL | |
| `ClosedByAdminId` | guid | FK → User, NULL | |
| `CloseNote` | string(500) | NULL | Yöneticinin gerekçesi; satıcı görür |
| `Price` | decimal(18,6) | NOT NULL, > 0 | Satıcının fiyatı (USDT) |
| `PublishedAt` | datetime | NULL | Son yayın anı; eşit fiyatta "eski ilan önce" sırası |
| `ExpiresAt` | datetime | NULL | İncelemedeyken NULL |
| `ExpiryNoticeSentAt` | datetime | NULL | Uzatmada boşalır |
| `ActiveOrderId` | guid | NULL | `RESERVED` iken süren sipariş. FK değil: sipariş de ilanı gösterir, çift yönlü FK kayıt sırasını kilitlerdi |
| `ItemAssetId` | string(20) | NOT NULL | Dışarı verilmez |
| `ItemClassId` | string(20) | NOT NULL | |
| `ItemInstanceId` | string(20) | NULL | |
| `ItemCertificate` | string(2048) | NOT NULL | §3.5 `ItemCertificate` ile aynı biçim. Dışarı verilmez |
| `ItemTraceKey` | string(1024) | NOT NULL | §3.5 ile aynı. "Yönetici daha önce kaldırdı" bununla aranır: eşya takas görüp geri gelirse numarası değişir, izi değişmez |
| `WearValue` | decimal(10,9) | NOT NULL | Aşınma; süzgeç ve sıralama için |
| `PaintSeed` | int | NOT NULL | Desen numarası |
| `PhaseName` | string(30) | NULL | Desen fazı |
| `Stickers` | string(2000) | NULL | Ad ve aşınma listesi (JSON) |
| `PriceCheckedPrice` | decimal(18,6) | NULL | Sapma denetiminden geçmiş fiyat; `Price`'tan farklıysa denetim bekler |
| `ApprovedPriceCeiling` | decimal(18,6) | NULL | Yöneticinin onayladığı fiyat |
| `ApprovedReasons` | int | NOT NULL, DEFAULT 0 | Onaylanan inceleme nedenleri (§2.39); bu fiyat ve altında yeniden sorulmaz (`PRICE_BELOW` hariç) |

#### 3.32a MarketplaceListingNetwork

`MarketplaceListingNetwork`: `ListingId` (FK), `Network` string(20); PK ikisi birlikte. **Ödeme adresi burada tutulmaz** (02 §24.4 "ilanda hiçbir ödeme adresi saklanmaz").

### 3.33 MarketplaceOrder *(T182)*

| Field | Tip | Kısıt | Açıklama |
|---|---|---|---|
| `Id` | guid | PK | Rastgele. **Dönüşünce `Transaction.Id` aynı değeri alır** |
| `Number` | int | NOT NULL, UNIQUE | Kullanıcıya görünen kısa numara (`SK-…`). Rastgele seçilir, çakışırsa yeniden seçilir; sıralı olsaydı toplam sipariş sayısını gösterirdi |
| `ListingId` | guid | FK → MarketplaceListing, NOT NULL | |
| `SellerId`, `BuyerId` | guid | FK → User, NOT NULL | |
| `ItemAssetId` | string(20) | NOT NULL | İlandan kopya |
| `ClientRequestId` | guid | NOT NULL | Alıcının tarayıcısının ürettiği istek kimliği |
| `Status` | string(20) | NOT NULL | §2.37 |
| `CloseReason` | string(40) | NULL | §2.38 |
| `CloseDetail` | string(40) | NULL | Engelin ne olduğu; kapalı liste ve her değerin sahibi 07 §13.7'de. Yalnız `SELLER_SIDE_BLOCK`, `SELLER_INVENTORY_PRIVATE` ve `BUYER_SIDE_BLOCK`'ta dolu. Karşı tarafa verilmez |
| `CloseNote` | string(500) | NULL | Yöneticinin iptal gerekçesi (yalnız `ADMIN_CANCELLED`); iki taraf da görür |
| `RestrictedParty` | string(10) | NULL | §2.45; yalnız `ACCOUNT_RESTRICTED`'da. Yalnız yönetici görür |
| `Price`, `CommissionAmount`, `NetworkFeeAmount`, `TotalAmount` | decimal(18,6) | NOT NULL; `Price` > 0, `CommissionAmount` ≥ 0 | Sipariş anında sabit; hesap §8.3 |
| `CommissionRate` | decimal(5,4) | NOT NULL | |
| `Network` | string(20) | NOT NULL | |
| `SellerPayoutAddress`, `BuyerRefundAddress` | string(50) | NULL | Sipariş anında dolu; yalnız §9.11 temizliğinde boşalır |
| `BuyerTradeUrl` | string(500) | NULL | Aynı |
| `PaymentTimeoutMinutes`, `PaymentGraceMinutes`, `DeliveryTimeoutMinutes` | int | NOT NULL | Sipariş anında sabit; ayar değişikliği süren siparişi etkilemez |
| `ApprovalDeadline` | datetime | NOT NULL | |
| `ApprovalReminderSentAt` | datetime | NULL | |
| `ApprovalStartedAt` | datetime | NULL | Süren onay denemesinin başı |
| `ApprovalFirstAttemptedAt` | datetime | NULL | Boşsa satıcı hiç denemedi |
| `ApprovalAttempts` | string(2000) | NULL | Son 20 onay denemesinin anı ve sonucu (JSON); "yoğun" cevabı da denemedir (05 §12.3.2). Yalnız yönetici görür: S32 ayrıntı penceresi "onay denemeleri ve nedenleri"ni gösterir (04 §8.13; öneriyle kaydedildi — ⚠). Taraflara dönen ayrıntı buradan değil `CloseDetail`'den okunur |
| `TimeoutFrozenAt` | datetime | NULL | Bakım ya da Steam kesintisi (02 §3.3) |
| `TimeoutFreezeReason` | string(30) | NULL | Yalnız `MAINTENANCE` / `STEAM_OUTAGE` |
| `TimeoutRemainingSeconds` | int | NULL | |
| `ConvertedAt` | datetime | NULL | |
| `ClosedAt` | datetime | NULL | |
| `ClosedByAdminId` | guid | FK → User, NULL | |
| `PayoutQueuedAt` | datetime | NULL | Gönderilebilir (onayı gerekiyorsa onaylanmış) ödeme ilk kez yer bulamadı: sıra bildirimi, S30 "Sırada", 3 gün alarmı |

> **İşlem kaydı (S29):** ayrı bir olay tablosu açılmadı. Sipariş öncesi adımlar bu satırın damgalarından, sonrası `TransactionHistory` ve `BlockchainTransaction`'dan okunur.

### 3.34 MarketplaceNetworkState *(T182)*

| Field | Tip | Kısıt | Açıklama |
|---|---|---|---|
| `Network` | string(20) | PK | İki satır seed (`TRON`, `ETHEREUM`) |
| `LockedAt` | datetime | NULL | Ödeme payı kilidi (05 §12.10); `DepositRefundLimitLock` kalıbı. Satır yoksa yer açılmaz, ödeme gönderilmez |
| `QueueClosedAt` | datetime | NULL | Dolu = kuyruk sınırı yüzünden yeni siparişe kapalı |
| `OrderCapClosedAt` | datetime | NULL | Dolu = TRON sipariş tavanı dolu |
| `EvaluatedAt` | datetime | NULL | Kapının son hesaplandığı an |
| `PayoutWaitReason` | string(30) | NULL | Sıra bekliyorsa nedeni (05 §12.10; değerler 07 §13.8 AD63). Yer açma işi her turda yazar; bekleyen yoksa NULL |

`BaseEntity` değildir, `RowVersion` taşımaz (aynı gerekçe, §3.26).

### 3.35 MarketplaceReview *(T182)*

| Field | Tip | Kısıt | Açıklama |
|---|---|---|---|
| `Id` | guid | PK | |
| `SellerId` | guid | FK → User, NOT NULL | |
| `ListingId` | guid | FK → MarketplaceListing, NULL | NULL = satıcı incelemesi |
| `Reasons` | int | NOT NULL, > 0 | §2.39 bayrakları |
| `Status` | string(20) | NOT NULL | §2.40. Satıcı incelemesinde `REJECTED` sonradan `APPROVED` olabilir (03 §13.17) |
| `PriceAtOpen` | decimal(18,6) | NULL | İncelenen fiyat |
| `SteamPriceAtOpen` | decimal(18,6) | NULL | |
| `VolumeCountAtOpen` | int | NULL | Yüksek hacimde sayılan sipariş |
| `VolumeAmountAtOpen` | decimal(18,6) | NULL | Yüksek hacimde sayılan tutar |
| `DecidedAt` | datetime | NULL | |
| `DecidedByAdminId` | guid | FK → User, NULL | |
| `DecisionNote` | string(500) | NULL | Ret gerekçesi zorunludur |

### 3.36 MarketplaceSellerFault *(T182)*

Yalnız eklenir. Dönemli olaylar (`NO_RESPONSE`, `INVENTORY_PRIVATE`) dönem başına **bir** satır yazar: aynı `(SellerId, PeriodId)` ikinci kez yazılamaz. Böylece "aynı yokluktaki bütün siparişler tek olaydır" kuralı ve "dönem, süresi ilk dolan siparişin alıcısıyla sayılır" kuralı veritabanında tutulur.

| Field | Tip | Kısıt | Açıklama |
|---|---|---|---|
| `Id` | guid | PK | |
| `SellerId`, `BuyerId` | guid | FK → User, NOT NULL | |
| `OrderId` | guid | FK → MarketplaceOrder, NOT NULL, UNIQUE | Bir sipariş en çok bir olay üretir |
| `Kind` | string(30) | NOT NULL | §2.41 |
| `PeriodId` | guid | NULL | Dönemli iki türde dolu |
| `OccurredAt` | datetime | NOT NULL | |

Satış yasağı: `OccurredAt > max(şimdi − pencere, SalesFaultsCountedFrom)` satırlarında olay sayısı **ve** farklı `BuyerId` sayısı eşiğe ulaşınca.

---

## 4. İlişkiler

### 4.1 Foreign Key Referansları

| Kaynak Entity | Field | Hedef Entity | Kardinalite |
|---------------|-------|--------------|-------------|
| UserLoginLog | UserId | User | N:1 |
| RefreshToken | UserId | User | N:1 |
| RefreshToken | ReplacedByTokenId | RefreshToken (self) | N:1 (opsiyonel) |
| UserNotificationPreference | UserId | User | N:1 |
| Transaction | SellerId | User | N:1 |
| Transaction | BuyerId | User | N:1 |
| Transaction | EmergencyHoldByAdminId | User | N:1 (opsiyonel) |
| TransactionHistory | TransactionId | Transaction | N:1 |
| TransactionHistory | ActorId | User | N:1 |
| PaymentAddress | TransactionId | Transaction | 1:1 |
| TransactionNetworkOption | TransactionId | Transaction | N:1 (T147) |
| BlockchainTransaction | TransactionId | Transaction | N:1 |
| BlockchainTransaction | PaymentAddressId | PaymentAddress | N:1 (opsiyonel) |
| Dispute | TransactionId | Transaction | N:1 |
| Dispute | OpenedByUserId | User | N:1 |
| Dispute | AdminId | User | N:1 (opsiyonel) |
| FraudFlag | TransactionId | Transaction | N:1 (opsiyonel) |
| FraudFlag | UserId | User | N:1 (opsiyonel) |
| FraudFlag | ReviewedByAdminId | User | N:1 (opsiyonel) |
| Notification | UserId | User | N:1 |
| Notification | TransactionId | Transaction | N:1 (opsiyonel) |
| NotificationDelivery | NotificationId | Notification | N:1 |
| AdminRolePermission | AdminRoleId | AdminRole | N:1 |
| AdminUserRole | UserId | User | N:1 |
| AdminUserRole | AdminRoleId | AdminRole | N:1 |
| AdminUserRole | AssignedByAdminId | User | N:1 (opsiyonel) |
| SystemSetting | UpdatedByAdminId | User | N:1 (opsiyonel) |
| SellerPayoutIssue | TransactionId | Transaction | N:1 |
| SellerPayoutIssue | SellerId | User | N:1 |
| SellerPayoutIssue | EscalatedToAdminId | User | N:1 (opsiyonel) |
| ColdWalletTransfer | InitiatedByAdminId | User | N:1 |
| OutboundRowClosure | BlockchainTransactionId | BlockchainTransaction | N:1 |
| OutboundRowClosure | ProposedByAdminId | User | N:1 |
| OutboundRowClosure | DecidedByAdminId | User | N:1 (opsiyonel) |
| OutboundRowRetry | BlockchainTransactionId | BlockchainTransaction | N:1 |
| OutboundRowRetry | ProposedByAdminId | User | N:1 |
| OutboundRowRetry | DecidedByAdminId | User | N:1 (opsiyonel) |
| SanctionedAddress | AddedByAdminId | User | N:1 (opsiyonel — MANUAL kaynak için admin; auto-sync için NULL/SYSTEM) |
| AuditLog | ActorId | User | N:1 |
| AuditLog | UserId | User | N:1 (opsiyonel) |
| VisitEvent | VisitId | Visit | N:1 (T172s) |
| MarketplaceAccount | UserId | User | 1:1 (T182) |
| MarketplaceAccount | ActiveSellerReviewId | MarketplaceReview | N:1 (opsiyonel) (T182) |
| MarketplaceListing | SellerId, ClosedByAdminId | User | N:1 (T182) |
| MarketplaceListing | ProductId | MarketplaceProduct | N:1 (T182) |
| MarketplaceListingNetwork | ListingId | MarketplaceListing | N:1 (T182) |
| MarketplaceOrder | ListingId | MarketplaceListing | N:1 (T182) |
| MarketplaceOrder | SellerId, BuyerId, ClosedByAdminId | User | N:1 (T182) |
| MarketplaceReview | SellerId, DecidedByAdminId | User | N:1 (T182) |
| MarketplaceReview | ListingId | MarketplaceListing | N:1 (opsiyonel) (T182) |
| MarketplaceSellerFault | SellerId, BuyerId | User | N:1 (T182) |
| MarketplaceSellerFault | OrderId | MarketplaceOrder | 1:1 (T182) |

> **T172s:** `LoginRejection.UserId`, `Visit.UserId` ve `VisitEvent.TransactionId` bilerek FK değildir (§3.27–§3.29).

### 4.2 Cascade Kuralları

| İlişki | ON DELETE | Gerekçe |
|--------|-----------|---------|
| User → Transaction (Seller/Buyer) | NO ACTION | Soft delete — kullanıcı silinmez, deaktif olur |
| User → UserLoginLog | NO ACTION | Audit kaydı korunmalı |
| User → RefreshToken | NO ACTION | Soft delete — kullanıcı silindiğinde token'lar da soft delete edilir (uygulama seviyesinde) |
| User → Notification | NO ACTION | Bildirim geçmişi korunmalı |
| Transaction → TransactionHistory | NO ACTION | Audit kaydı asla silinmez |
| Transaction → PaymentAddress | NO ACTION | Ödeme adresi kaydı korunmalı |
| Transaction → TransactionNetworkOption | NO ACTION | İlan snapshot'ı korunmalı (append-only, T147) |
| Transaction → BlockchainTransaction | NO ACTION | Blockchain kaydı korunmalı |
| Transaction → Dispute | NO ACTION | Dispute kaydı korunmalı |
| AdminRole → AdminRolePermission | NO ACTION | Soft delete — rol silindiğinde yetkileri de soft delete edilir (uygulama seviyesinde) |
| AdminRole → AdminUserRole | NO ACTION | Soft delete — rol silindiğinde atamalar da soft delete edilir (uygulama seviyesinde) |
| Transaction → SellerPayoutIssue | NO ACTION | Payout issue kaydı asla silinmez |
| User → AuditLog | NO ACTION | Audit kaydı asla silinmez |
| Visit → VisitEvent | NO ACTION | Gece işi önce adımları, sonra ziyareti siler (T172s) |

> **Genel prensip:** Tüm entity'ler NO ACTION cascade kullanır. Silme işlemleri soft delete ile uygulama seviyesinde yönetilir. Append-only entity'lerde (TransactionHistory, AuditLog, ColdWalletTransfer) INSERT sonrası UPDATE/DELETE tanımlı değildir. Workflow record entity'lerde (BlockchainTransaction, SellerPayoutIssue) DELETE tanımlı değildir; state/status güncellemesi alırlar ama terminal state sonrası fiilen frozen olurlar. Arşivlenebilir entity'ler transaction archive set ile birlikte archive tabloya taşınabilir (§8.8); kalıcı entity'ler (AuditLog, ColdWalletTransfer) süresiz canlı tabloda kalır.

---

## 5. İndeks Stratejisi

### 5.1 Unique Indeksler

| Entity | Field(s) | Açıklama |
|--------|----------|----------|
| User | SteamId | Benzersiz Steam hesabı |
| RefreshToken | Token | Token lookup |
| PaymentAddress | TransactionId | 1:1 ilişki garantisi |
| PaymentAddress | Network + Address | Ağ içinde benzersiz blockchain adresi (§1.4, T145) |
| PaymentAddress | Network + HdWalletIndex | Derivation index reuse engeli — ağ başına monoton artan, arşivleme sonrası da tekillik korunur; her ağın tohumu ve indeksi ayrıdır (11 §F8 K7; T145) |
| BlockchainTransaction | Network + TxHash + EventIndex (WHERE TxHash NOT NULL) | Blockchain transaction tekrar kontrolü — per-event (WP10, 08 §3.4); tek tx'in birden fazla Transfer event'i her event için ayrı kredilenir. Ağ T145'te anahtara girdi (§1.4) |
| BlockchainTransaction | RefundSourcePaymentId + Type (WHERE RefundSourcePaymentId NOT NULL) | Aynı ödemeye aynı türde ikinci iade (T176, ⚠ PARA) |
| ColdWalletTransfer | Network + TxHash | Hot→cold ledger kaydı tekilliği (§3.22; T145) |
| OutboundRowClosure *(T157)* | BlockchainTransactionId (WHERE Status <> REJECTED) | Satır başına tek canlı kapatma kaydı (§3.8b) |
| OutboundRowClosure *(T157)* | Network + TxHash (WHERE Status <> REJECTED) | Bir hash tek canlı kayda bağlanır (§3.8b) |
| OutboundRowRetry *(T179)* | BlockchainTransactionId (WHERE Status = PROPOSED) | Satır başına tek açık yeniden gönderme isteği (§3.8c) |
| SanctionedAddress | Network + Address (WHERE IsActive = 1) | Ağ başına aktif yaptırım satırı tekilliği (§3.25; T145) |
| UserWalletAddress | UserId + Network + Type | Kullanıcı başına ağ başına tek ödeme ve tek iade adresi (§1.4, §3.1a; T146 — `UQ_UserWalletAddresses_UserId_Network_Type`) |
| TransactionNetworkOption *(T147)* | TransactionId + Network | İlanda ağ başına tek satır (§1.4, §3.5b) — `UQ_TransactionNetworkOptions_TransactionId_Network` |
| Transaction | (SellerId, ItemAssetId) WHERE Status NOT IN (terminal) | **v3.0:** Aynı item aynı anda yalnız bir açık işlemde kullanılabilir (02 §2.3). Teslimat doğrulaması item sınıfı üzerinden yapıldığı için, aynı item'ı hedefleyen iki açık işlem yanlış atıf üretir |
| Transaction | InviteToken (WHERE NOT NULL) | Açık link token benzersizliği |
| AdminRole | Name | Benzersiz rol adı |
| SystemSetting | Key | Benzersiz parametre anahtarı |
| UserNotificationPreference | UserId + Channel (WHERE IsDeleted = 0) | Kullanıcı başına kanal başına tek kayıt |
| UserNotificationPreference | Channel + ExternalId (WHERE IsDeleted = 0 AND ExternalId IS NOT NULL) | Aynı dış kanal hedefi (email, Telegram chat ID, Discord user ID) aynı anda yalnızca tek hesaba bağlı olabilir — multi-account fraud sinyali ve bildirim karışıklığını önler |
| AdminRolePermission | AdminRoleId + Permission (WHERE IsDeleted = 0) | Rol başına yetki tekrarı engelleme |
| AdminUserRole | UserId + AdminRoleId (WHERE IsDeleted = 0) | Kullanıcı başına rol tekrarı engelleme |
| Dispute | TransactionId + Type (unfiltered) | Aynı işlem için aynı türde dispute tekrar açılamaz — IsDeleted dahil tüm kayıtlara uygulanır (02 §10.2) |
| ProcessedEvent | EventId + ConsumerName | Idempotency garantisi |
| ExternalIdempotencyRecord | ServiceName + IdempotencyKey | Servis bazlı idempotency — aynı key farklı servisler için bağımsız |
| SellerPayoutIssue | TransactionId (WHERE VerificationStatus != RESOLVED) | Bir transaction için aynı anda en fazla bir aktif payout issue |
| NotificationDelivery | NotificationId + Channel | Bir bildirim için kanal başına tek delivery kaydı — tek satır workflow modeli (§3.13a) |
| ItemPriceCache | MarketHashName | Steam Market item başına tek cache satırı — upsert garantisi (§3.24, 08 §7.3) |
| Visit | ClientVisitId + UserId (**filtresiz**) | Tarayıcı kimliği ve hesap başına tek ziyaret; eşzamanlı ilk iki istek tek satır üretir (T172s). `UserId` NULL olabildiği için EF'in kendiliğinden eklediği `IS NOT NULL` filtresi bilerek kaldırıldı: filtreyle kimliksiz ziyaret iki kez açılabilirdi |
| MarketplaceListing | (SellerId, ItemAssetId) WHERE Status <> `CLOSED` | Aynı eşyanın iki açık ilanı (T182) |
| MarketplaceOrder | (ListingId) WHERE Status = `AWAITING_SELLER` | Aynı ilanın iki onay bekleyen siparişi (T182) |
| MarketplaceOrder | (SellerId, ItemAssetId) WHERE Status = `AWAITING_SELLER` | Aynı eşyanın iki onay bekleyen siparişi (T182) |
| MarketplaceOrder | (BuyerId, ClientRequestId) | Aynı isteğin iki sipariş açması (T182) |
| MarketplaceOrder | Number | (T182) |
| MarketplaceReview | (ListingId) WHERE Status = `PENDING` AND ListingId IS NOT NULL | İlanda iki bekleyen inceleme (T182) |
| MarketplaceReview | (SellerId) WHERE Status = `PENDING` AND ListingId IS NULL | Satıcıda iki bekleyen inceleme (T182) |
| MarketplaceSellerFault | OrderId | Bir siparişten iki olay (T182) |
| MarketplaceSellerFault | (SellerId, PeriodId) WHERE PeriodId IS NOT NULL | Dönemin iki kez sayılması (T182) |
| MarketplaceAccount | PublicId | (T182) |
| MarketplaceProduct | MarketHashName; Slug | (T182) |

### 5.2 Performans İndeksleri

| Entity | Field(s) | Tip | Açıklama |
|--------|----------|-----|----------|
| Transaction | Status | Filtered (aktif durumlar) | Aktif işlem sorguları — `WHERE Status NOT IN (COMPLETED, CANCELLED_TIMEOUT, CANCELLED_SELLER, CANCELLED_BUYER, CANCELLED_ADMIN)` |
| Transaction | SellerId | Standard | Satıcının işlemleri |
| Transaction | BuyerId | Standard | Alıcının işlemleri |
| Transaction | CreatedAt | Standard | Tarih bazlı sorgular, ileride partitioning |
| Transaction | (Status, DeliveryDeadline) WHERE Status = PAYMENT_RECEIVED | Filtered | **v3.0:** Teslimat doğrulama ve timeout taraması — satıcı non-delivery tespitinin sıcak yolu |
| Transaction | (Status, PayoutEligibleAt) WHERE Status = ITEM_DELIVERED | Filtered | **v3.0:** Mutabakat süresi dolan işlemlerin taranması — ödeme kuyruğunun giriş sorgusu |
| Transaction | (SellerId, Status) WHERE Channel = `MARKETPLACE` | Filtered | Satıcının açık pazar yeri siparişi sınırı (T181) |
| TransactionHistory | TransactionId | Standard | İşlem geçmişi sorguları |
| BlockchainTransaction | TransactionId | Standard | İşleme ait blockchain transferleri |
| BlockchainTransaction | Status | Filtered (Pending) | Onay bekleyen transferler |
| BlockchainTransaction | FromAddress | Standard | Çoklu hesap tespiti — gönderim adresi çapraz kontrol |
| BlockchainTransaction | CreatedAt (WHERE Type = `BUYER_PAYMENT` ve Status = `CONFIRMED` ve PaymentOutcome NULL) | Filtered | Sonucu yazılmamış ödemenin periyodik taraması (T176) |
| BlockchainTransaction | RefundEvaluatedAt (WHERE PaymentOutcome = `REFUND_BLOCKED`) | Filtered | Eşik altı ödemenin günlük tartması (T181; iş T200) |
| Notification | UserId + IsRead | Composite | Okunmamış bildirim sorguları |
| Notification | CreatedAt | Standard | Kronolojik listeleme |
| Notification | FlagId | Filtered (FlagId IS NOT NULL) | `ADMIN_FLAG_ALERT` flag-link sorguları (WP8) |
| FraudFlag | Status | Filtered (Pending) | Admin inceleme kuyruğu |
| FraudFlag | TransactionId | Standard | İşleme ait flag'ler |
| FraudFlag | UserId | Standard | Kullanıcıya ait flag'ler |
| Dispute | TransactionId | Standard | İşleme ait dispute'lar |
| Dispute | Status | Filtered (Open, Escalated) | Aktif dispute sorguları |
| UserLoginLog | UserId | Standard | Kullanıcı login geçmişi |
| UserLoginLog | IpAddress | Standard | Çoklu hesap tespiti — IP bazlı |
| UserLoginLog | DeviceFingerprint | Standard | Çoklu hesap tespiti — cihaz bazlı |
| UserWalletAddress | Network + Address | Standard | Çoklu hesap tespiti ve retroaktif yaptırım taraması — aynı ağda aynı adres (T146; `User.DefaultPayoutAddress` / `DefaultRefundAddress` index'lerinin yerine) |
| OutboxMessage | Status + CreatedAt | Filtered (Pending + Failed) | İşlenmemiş ve retry bekleyen event'leri sıralı çekme — `WHERE Status IN (PENDING, FAILED)` |
| PaymentAddress | MonitoringStatus | Filtered (aktif izleme) | İzlenen adresleri çekme — `WHERE MonitoringStatus IN (ACTIVE, POST_CANCEL_24H, POST_CANCEL_7D, POST_CANCEL_30D)` |
| RefreshToken | UserId | Standard | Kullanıcı session'ları |
| SystemSetting | Category | Standard | Kategori bazlı listeleme |
| AuditLog | ActorId | Standard | Aktörün tüm aksiyonları |
| AuditLog | UserId | Standard | Kullanıcıya ait tüm audit kayıtları |
| AuditLog | EntityType + EntityId | Composite | Belirli bir entity'nin audit geçmişi |
| AuditLog | Action | Standard | Aksiyon tipine göre filtreleme |
| SellerPayoutIssue | TransactionId | Standard | İşleme ait payout sorunları |
| SellerPayoutIssue | SellerId | Standard | Satıcının payout sorunları |
| SellerPayoutIssue | VerificationStatus | Filtered (aktif durumlar) | Çözülmemiş payout sorunları — `WHERE VerificationStatus NOT IN (RESOLVED)` |
| AuditLog | CreatedAt | Standard | Tarih bazlı sorgular, kronolojik listeleme |
| ItemPriceCache | FetchedAt | Standard | Stale cache satırlarını tarama — arka plan yenileme job'ı için (§3.24, 08 §7.3) |
| User, UserLoginLog, TransactionHistory, BlockchainTransaction, Dispute, FraudFlag | CreatedAt | Standard | İzleme ekranlarının zaman aralığı sorguları (T172s, 07 §9.36) |
| NotificationDelivery | UpdatedAt | Standard | Son 24 saatin başarısız bildirimleri (T172s) |
| LoginRejection | CreatedAt | Standard | Zaman aralığı ve saklama süresi (T172s) |
| LoginRejection | SteamId | Filtered (SteamId IS NOT NULL) | Bir kimliğin retleri; hesap silme (T172s) |
| Visit | StartedAt | Standard | Zaman aralığı ve saklama süresi (T172s) |
| Visit | UserId + StartedAt | Filtered (UserId IS NOT NULL) | Bir hesabın ziyaretleri ve kaçıncı ziyaret olduğu (T172s) |
| VisitEvent | VisitId + OccurredAt | Composite | Ziyaretin zaman çizgisi (T172s) |
| VisitEvent | OccurredAt | Standard | Sayfa ve düğme sayıları (T172s) |
| VisitEvent | TransactionId | Filtered (TransactionId IS NOT NULL) | Bir işlemi ilgilendiren ziyaretler (T172s) |
| MarketplaceListing | (ProductId, Price) WHERE Status = `ACTIVE` | Filtered | Ürün sayfası, en ucuz teklif (T182) |
| MarketplaceListing | (SellerId, Status) | Composite | S30, ilan sınırı, tek okumayla yenileme (T182) |
| MarketplaceListing | (ExpiresAt) WHERE Status = `ACTIVE` | Filtered | Ömür işi (T182) |
| MarketplaceListing | (SellerId, CloseReason) WHERE CloseReason = `ADMIN_REMOVED` | Filtered | "Daha önce kaldırıldı" (iz satırlarda karşılaştırılır; 1.024 karakterlik kolon indekslenmez) (T182) |
| MarketplaceProduct | (Category, Weapon) | Composite | Süzgeç (T182) |
| MarketplaceOrder | (ApprovalDeadline) WHERE Status = `AWAITING_SELLER` | Filtered | Süre işi (T182) |
| MarketplaceOrder | (BuyerId, ClosedAt), (SellerId, CreatedAt) | Composite | Günlük sınır, S30, S31 (T182) |
| MarketplaceOrder | (PayoutQueuedAt) WHERE PayoutQueuedAt IS NOT NULL | Filtered | Alarm, kapasite ekranı (T182) |
| MarketplaceSellerFault | (SellerId, OccurredAt) | Composite | Satış yasağı (T182) |
| MarketplaceAccount | InventoryReadAt | Standard | Arka plan sırası (T182) |

> **Not:** Filtered index'ler SQL Server'a özgüdür. EF Core migration'larında `HasFilter()` ile tanımlanır.
>
> **SQL Server filtered index predicate kısıtı:** Filtered index WHERE predicate'i `NOT IN`, `BETWEEN`, fonksiyon çağrısı ve CASE ifadesi desteklemez (Microsoft Docs — "Create Filtered Indexes"). Yukarıdaki tabloda semantic amaçla `NOT IN (...)` gösterilen filtreler (örn. Transaction.Status aktif durumlar filter'ı) `HasFilter()` içinde `[Col] <> 'A' AND [Col] <> 'B' AND ...` zinciri olarak yazılmalıdır. `IN (...)` ise desteklenir. Kaynak: T27 doğrulama sırasında tespit edildi (PR #41).

---

## 6. Veri Saklama ve Anonimleştirme

### 6.1 Saklama Politikası

| Veri Türü | Süre | Kaynak |
|-----------|------|--------|
| İşlem geçmişi (Transaction, TransactionHistory) | Süresiz | 02 §21 |
| Blockchain kayıtları (BlockchainTransaction) | Süresiz | Finansal audit |
| Bildirimler (Notification + NotificationDelivery) | Transaction arşivlemesi ile paralel — işlem arşivlendiğinde ilgili bildirimler ve delivery kayıtları birlikte arşivlenir. Bağımsız bildirimler (TransactionId = NULL) ve bağlı delivery kayıtları için ayrı retention belirlenir (ör: 1 yıl) — birlikte purge edilir (önce delivery, sonra notification). | — |
| Login logları (UserLoginLog) | 1 yıl (önerilen) | Fraud tespiti yeterli periyodu |
| Reddedilen girişler (LoginRejection) | 1 yıl — `retention.user_login_log_days` ile aynı ayar, aynı gece işi (T172s) | Aynı tür kayıt |
| Site ziyaretleri (Visit + VisitEvent) | 180 gün — `retention.visit_days`, her gece 05:00 UTC (T172s) | İzleme; adımlar ziyaretle birlikte silinir |
| Pazar yeri kayıtları (T182) | §9.11; silen iş henüz yok | 02 §24.8 |
| Refresh token'lar (RefreshToken) | Süresi dolan token'lar periyodik temizlenir | — |
| Outbox/ProcessedEvent/ExternalIdempotencyRecord | İşlenen kayıtlar 30 gün sonra temizlenebilir (retention-based, toplu hard delete) | — |
| Audit logları (AuditLog) | Süresiz | Finansal ve yasal uyumluluk |

### 6.2 Hesap Silme ve Anonimleştirme

Kullanıcı hesabını sildiğinde (02 §19, 05 §6.5):

| Field | İşlem |
|-------|-------|
| User.SteamId | `ANON_{kısa GUID}` formatında unique anonymized değerle değiştirilir (UNIQUE + NOT NULL constraint'leri korunur) |
| User.SteamDisplayName | "Deleted User" ile değiştirilir |
| User.SteamAvatarUrl | Temizlenir |
| UserWalletAddress (bütün ağlar) | Satırlar silinir (T146; eskiden `User.DefaultPayoutAddress` / `DefaultRefundAddress` temizlenirdi). `WalletAddressHistory` audit izi olarak korunur |
| User.Email | Temizlenir |
| User.IsDeleted | true |
| User.DeletedAt | Silme zamanı |
| Transaction kayıtları | Korunur (UserId referansı kalır ama kişisel veri anonimleştirilmiş) |
| TransactionHistory | Korunur (audit trail) |
| AuditLog | Korunur (immutable audit trail — cüzdan, admin, güvenlik kayıtları) |
| UserLoginLog | Korunur (fraud audit) — ancak KVKK talebiyle temizlenebilir |
| LoginRejection | Satır güvenlik kaydı olarak kalır; `SteamId` ve `UserId` temizlenir — hesap açılmadan önce aynı Steam kimliğiyle yazılmış satırlar dahil (T172s) |
| Visit | `UserId` temizlenir ve `ClientVisitId` satırın kendi kimliğine çevrilir: ziyaret kimliksiz kalır, aynı tarayıcının sonraki işaretleri ona eklenemez (T172s) |
| Pazar yeri kayıtları (`Marketplace*`) | §9.11'deki tablo, aynı veritabanı işleminde (T184) |
| **Bağlı Entity Cleanup** | |
| UserNotificationPreference | Tüm kayıtlar soft delete edilir + `ExternalId` temizlenir (email, Telegram chat ID, Discord user ID kişisel veridir) |
| RefreshToken | Tüm aktif token'lar revoke edilir (`IsRevoked = true`, `RevokedAt = NOW`) + soft delete. `DeviceInfo` ve `IpAddress` temizlenir |
| Notification | Korunur (TransactionId referanslı olanlar audit trail, bağımsız olanlar retention politikasına tabi) |
| NotificationDelivery | `TargetExternalId` masked formata dönüştürülür (`***@***.com`, `tg:***{son 4}` vb.) — gönderim anı snapshot'ı kişisel veri içerdiğinden anonimleştirme kapsamındadır. Delivery kaydının kendisi (Status, AttemptCount, SentAt) korunur — audit trail |

> **Prensip:** Hesap silme yalnızca User satırını değil, tüm bağlı kişisel veriyi kapsar. Kişisel veriler temizlenir, işlem geçmişi ve audit logları anonim olarak saklanır (audit trail).
>
> **Query davranışı:** Silinen kullanıcı `IsDeleted = true` olduğundan global query filter ile gizlenir. Tarihsel sorgularda (transaction detay, audit trail, admin inceleme) User navigation'ı `IgnoreQueryFilters()` ile çözümlenmelidir — aksi halde FK referansı mevcut ama navigation null döner. Anonimleştirilmiş kullanıcı `SteamDisplayName = "Deleted User"` olarak görüntülenir (§1.3).

---

## 7. Traceability Matrix

### 7.1 Gereksinim → Entity Eşlemesi

| Kaynak | Bölüm | Entity | Notlar |
|--------|-------|--------|--------|
| 02 §2 | İşlem akışı | Transaction, TransactionHistory | 8 adımlı akış, state machine |
| 02 §3 | Timeout | Transaction (deadline fields) | Ödeme: Hangfire delayed job; diğer aşamalar: scanner/poller |
| 02 §4.1-4.3 | Ödeme altyapısı | PaymentAddress | Her işlem için benzersiz adres |
| 02 §4.4-4.7 | Ödeme edge case / iade / gas fee | BlockchainTransaction | Tüm transfer türleri |
| 02 §5 | Komisyon | Transaction (CommissionRate, CommissionAmount) | Oluşturma anında snapshot |
| 02 §6 | Alıcı belirleme | Transaction (BuyerIdentificationMethod, InviteToken) | 2 yöntem |
| 02 §7 | İptal | Transaction (CancelledBy, CancelReason) | İptal sebebi zorunlu |
| 02 §8 | İşlem limitleri | SystemSetting | Admin tarafından dinamik |
| 02 §9 | Item yönetimi | Transaction (Item* fields) | Snapshot olarak saklanır |
| 02 §10 | Dispute | Dispute | 3 itiraz türü, otomatik + eskalasyon |
| 02 §10.3 | Payout sorun bildirimi | SellerPayoutIssue | Satıcı payout issue takibi |
| 02 §11 | Kullanıcı kimlik | User | Steam login, Mobile Auth |
| 02 §12 | Cüzdan adresi güvenliği | UserWalletAddress (ağ başına ödeme/iade adresi, T146), WalletAddressHistory, Transaction (snapshot) | Snapshot prensibi; cooldown ve yeniden onay ağ başına |
| 02 §13 | İtibar skoru | User (CompletedTransactionCount, SuccessfulTransactionRate, CreatedAt) | Denormalized |
| 02 §14.1 | Wash trading | Transaction (sorgu bazlı) | Aynı çift, 1 ay kuralı — entity gerekmez |
| 02 §14.2 | Sahte işlem | User (CooldownExpiresAt), SystemSetting | Cooldown tracking |
| 02 §14.3 | Hesap güvenliği | FraudFlag, UserLoginLog | IP/cihaz çapraz kontrol |
| 02 §14.4 | Kara para | FraudFlag, Transaction (MarketPriceAtCreation) | Piyasa fiyatı snapshot |
| 02 §9.2 | Teslimat doğrulama | Transaction (`DeliveryEvidence`, baseline alanları) · DeliveryEvidenceCapture (§3.5a) | Alıcı onayı + envanter kanıtı; sayım yolu launch kapısına bağlı (T125, DEPLOY_RUNBOOK §H); **T172g:** iz yolu (`BUYER_TRACE_SEEN`) kapıyı beklemez — Transaction iz kolonları (§3.5) · PartnerInventoryObservation (§3.5c) |
| 02 §16 | Admin paneli | AdminRole, AdminRolePermission, AdminUserRole, SystemSetting | Dinamik rol ve parametre |
| 02 §17 | Dashboard | — (sorgu bazlı) | Mevcut entity'lerden türetilir |
| 11 T172s (sahip isteği 2026-12-27) | Admin izleme sistemi | LoginRejection, Visit, VisitEvent, UserLoginLog (`CountryCode`) | 07 §9.36, §10.4 |
| 02 §18 | Bildirimler | Notification, UserNotificationPreference, NotificationDelivery | Platform içi + dış kanal teslimat takibi |
| 02 §19 | Hesap yönetimi | User (IsDeactivated, IsDeleted) | Soft delete, anonimleştirme |
| 02 §23 | Downtime | Transaction (TimeoutFrozenAt) | Timeout dondurma |
| 02 §24 | Pazar yeri *(hedef)* | §9.13 | Kodda henüz yok; satırlar uygulanınca buraya taşınır |
| 03 §1.2 | İşlem durumları | TransactionStatus enum | 13 durum |
| 03 §2.1 | Kayıt / ToS | User (TosAcceptedVersion, TosAcceptedAt) | Versiyon takibi |
| 03 §2.3 | Satıcı hazırlık onayı | Transaction (`SellerReadyConfirmedAt`, baseline) | Ödeme adresini açan kapı |
| 03 §6 | Dispute akışları | Dispute | Open → Escalated → Closed |
| 03 §7 | Fraud akışları | FraudFlag | 4 flag türü |
| 03 §8.6 | Rol/yetki yönetimi | AdminRole, AdminRolePermission, AdminUserRole | Süper admin + dinamik roller |
| 05 §5.1 | Outbox pattern | OutboxMessage, ProcessedEvent | Event garantisi + idempotency |
| 05 §5.1 | Receiver-side idempotency | ExternalIdempotencyRecord | Sidecar/blockchain servislerinde tekrar engeli |
| 05 §3.3 | Hot→cold wallet transfer | ColdWalletTransfer | Fon transfer ledger kaydı, reconciliation |
| 05 §4.4 | Platform uptime takibi | SystemHeartbeat | Outage window hesaplaması |
| 05 §5.4 | Audit trail | TransactionHistory, AuditLog | TransactionHistory: state geçişleri; AuditLog: cüzdan, admin, güvenlik olayları |
| 05 §6.1 | Authentication | RefreshToken | JWT refresh + rotation |
| 02 §19, 02 §21 | Hesap yönetimi, veri saklama | AuditLog | Audit logları süresiz saklanır, hesap silinse bile korunur |
| 05 §6.3 | Güvenlik katmanları — audit logging | AuditLog | Cüzdan, admin, güvenlik olayları DB'ye kalıcı yazılır |

### 7.2 Geri İzlenebilirlik

Tüm 25 entity'nin en az bir kaynak gereksinime (02/03/05) dayandığı §7.1 matrix'inde izlenebilir. Kaynağı olmayan entity yoktur.

---

## 8. Implementasyon Notları

### 8.1 Timeout Dondurma (Downtime)

Bakım veya Steam kesintisinde (02 §3.3, §23). Resume modeli: **TimeoutRemainingSeconds tabanlı reschedule** (05 §4.4 ile uyumlu).

**Freeze (dondurma):**
1. `TimeoutFrozenAt = NOW`, `TimeoutFreezeReason` set edilir
2. Aktif deadline'dan kalan süre hesaplanır ve `TimeoutRemainingSeconds` kaydedilir
3. **SELLER_CONFIRMED aşamasında** (per-transaction Hangfire job): `PaymentTimeoutJobId` ve `TimeoutWarningJobId` job'ları iptal edilir
4. **Diğer aşamalarda** (scanner/poller): ek aksiyon gerekmez — poller zaten `TimeoutFrozenAt IS NOT NULL` kayıtları atlar

**Resume (devam ettirme):**
1. Aktif deadline field'ları güncellenir: `yeni deadline = NOW + TimeoutRemainingSeconds`
2. **SELLER_CONFIRMED aşamasında**: yeni Hangfire timeout job schedule edilir (`PaymentTimeoutJobId` güncellenir)
3. **Diğer aşamalarda**: deadline güncellenir, poller yeni deadline'ı doğal olarak görür
4. `TimeoutFrozenAt = NULL`, `TimeoutFreezeReason = NULL`, `TimeoutRemainingSeconds = NULL`

> **Otorite:** Reschedule'ın kaynağı `TimeoutRemainingSeconds`'tır. Deadline field'ları bu değerden türetilir, tersi değil.
> **Enforcement modeli referansı:** Ödeme aşaması = per-transaction Hangfire delayed job; diğer aşamalar = periyodik scanner/poller (§3.5 state→deadline/job matrisi).

### 8.2 Denormalized Field'lar

| Entity | Field | Güncelleme Zamanı | Consistency |
|--------|-------|-------------------|-------------|
| User | CompletedTransactionCount, P2PCompletedTransactionCount (T181) | İşlem COMPLETED olduğunda | Eventual (cross-module) |
| User | SuccessfulTransactionRate | İşlem COMPLETED, CANCELLED veya mutabakat sonu geri almasıyla REFUNDED (`DeliveryReversedAt NOT NULL`, T129) olduğunda — sadece sorumlu tarafın skoru güncellenir (§3.1 formül detayı). Geri alma dalında refresh terminal statü flush edildikten **sonra** çağrılır, aksi hâlde payda geri alınan işlemi saymadan hesaplanır | Eventual (cross-module) |
| User | CooldownExpiresAt | İptal limiti aşıldığında | Eventual (cross-module) |
| Transaction | HasActiveDispute | Dispute açıldığında, yükseltildiğinde, kapandığında ya da karara bağlandığında dispute satırlarından yeniden hesaplanır; değer değişmese de satır yazılır (`RowVersion` ilerler — T172t, tek yazan `ActiveDisputeFlag`) | Atomic (same-module) |

> **Consistency modeli:** Same-module güncellemeler aynı DB transaction'da atomik yapılır. Cross-module güncellemeler Outbox dispatcher üzerinden eventual consistency ile gerçekleşir — idempotent event handler + reconciliation job gerektirir. Detay: 09 §9.6.

### 8.3 Finansal Hesaplama ve Rounding Kuralları

Tüm finansal hesaplamalar tek bir normatif kurala tabidir:

| Konu | Kural |
|------|-------|
| Scale | `decimal(18,6)` — 6 ondalık basamak, tüm finansal alanlarda aynı **depolama** ölçeği. Alıcının ödeyeceği tutarlar (`Price`, `CommissionAmount`, `NetworkFeeAmount`, `TotalAmount`, `PaymentAddress.ExpectedAmount`) bu kolonlarda **2 ondalıklı** değer taşır (T144); 6 hane zincirden ölçülen tutarlar (gas fee, gelen transfer, iade) içindir |
| Rounding modu | `MidpointRounding.ToZero` (truncation — kesme, sıfıra doğru yuvarla, 09 §14.3 ile uyumlu). Komisyonda ölçek **2**: kuruşa aşağı kesilir (T144). Yön (öneriyle kaydedildi — ⚠): alıcı hiçbir zaman `Price × CommissionRate`'ten fazla ödemez, platform işlem başına 1 sentten azını bırakır (02 §5). TRON ağ ücreti satırı ayrı kuraldır, 2 haneye **yukarı** yuvarlanır (11 §F8 K8) — **uygulandı (T149):** `FinancialCalculator.CalculateTronNetworkFeeLine` = `ROUND(sweepSun ÷ 10⁶ × TRX/USDT × (1 + tampon), 2, ToPositiveInfinity)`; yuvarlama yalnız **sonda**, bir kez (önce maliyeti sonra tamponu yuvarlamak 02 §5 örneğini bir sent yukarı iterdi) |
| Hesaplama sırası | 1. `CommissionAmount = ROUND(Price × CommissionRate, 2, ToZero)` → 2. `TotalAmount = Price + CommissionAmount` → 3. `PaymentAddress.ExpectedAmount = TotalAmount`. `Price` 2 ondalıklı girildiği için (07 §7.2) sonuç **her zaman 2 ondalıklıdır**; ekranda ve bildirimde gösterilen tutar `ExpectedAmount`'ın kendisidir (T144 — önceki kural komisyonu 6 haneyle tutuyordu: 10,55 fiyatta beklenen 10,761, ekrandaki 10,76). Kod: `FinancialCalculator.CalculateCommission/CalculateTotal`; kuruştan küçük hane taşıyan bir bileşeni (fiyat, komisyon, ağ ücreti) reddeder. **Uygulandı (T149):** kabul anında 4. `NetworkFeeAmount` sabitlenir (TRON'da ağ ücreti satırı, Ethereum'da 0) → 5. `TotalAmount = Price + CommissionAmount + NetworkFeeAmount` → 6. `ExpectedAmount = TotalAmount` (11 §F8 K8, §1.4). Örnek (komisyon %2): 20 $ TRON 20 + 0,40 + 2,90 = **23,30**, Ethereum **20,40**; 200 $ TRON **206,90**, Ethereum **204,00** (02 §5) |
| Payment validation tolerance | Yok — gelen tutar `ExpectedAmount` ile tam eşleşmeli. Eksik veya fazla tutar ayrı akışlara yönlendirilir (02 §4.4). 2 haneden fazla haneli bir zincir tutarı da aynı kollara düşer: büyükse fazla ödeme (beklenen kabul, fazlası iade; fazla en düşük iade eşiğinin altındaysa iade yok, admin alarmı), küçükse eksik ödeme (gelen tutar iade) |
| Mevcut veri (T144) | Migration ya da backfill **yok**: canlı veri yoktur; T144 öncesi açılmış Nile/yerel işlemler `DEPLOY_RUNBOOK §G.0b` sıfırlamasıyla gider. Sıfırlanmamış bir ortamda 6 haneli bir `ExpectedAmount` kalırsa ekran onu yuvarlamadan tam gösterir (07 §2.8); böyle bir işlem 2 haneli borsa ödemesiyle eşleşmez, iptal edilip yeniden açılır |
| Payout hesaplama | `SellerPayout = Price` (komisyon düşülmüş). Gas fee ayrı blockchain transaction'da. TRON'da payout gas fee'si komisyonun `gas_fee_protection_ratio` payını aşarsa aşan kısım satıcıdan düşülür (02 §4.7); Ethereum'da düşülmez, platform tavana kadar üstlenir (öneriyle kaydedildi — ⚠) — **uygulandı (T149):** `RefundDecisionService.ResolveSellerPayoutAsync(network, …)` Ethereum'da `Price` döner; tavanın üstünde bekleme T153/T158 |
| İade tabanı (T149) | `refundable = TotalAmount` (sweep çalışmadıysa — ağ ücreti satırı da tam iade) ya da `TotalAmount − NetworkFeeAmount` (sweep yayınlandıysa ya da `CONFIRMED` — PARA — proje sahibi kararı (2026-10-18)); iade = `refundable − iade gas fee'si`, en düşük eşik `gas × ağın çarpanı` (`FinancialCalculator.CalculateRefundableTotal`, 02 §4.6) |

> **Kritik:** Bu hesaplama sırası ve rounding modu backend, UI ve blockchain doğrulama katmanında birebir aynı olmalıdır. Farklı yuvarlama uygulanması micro-unit fark → ödeme doğrulama hatası üretir.

### 8.4 Item Asset Lineage

Steam'de trade yapıldığında asset ID değişir. P2P modelinde item tek bir trade ile satıcıdan alıcıya geçtiği için iki asset referansı tutulur:

| Field | Set Edilme Anı | Kaynak |
|-------|---------------|--------|
| `ItemAssetId` | İşlem oluşturma | Satıcının envanterinden snapshot |
| `DeliveredBuyerAssetId` | Teslimat doğrulandığında (best-effort) | Alıcının envanterinde referans anlık görüntüden sonra beliren asset |

> **Kritik ayrım — hangi tarafta hangi eşleştirme kullanılır:**
>
> - **Satıcı tarafı `ItemAssetId` ile eşleştirilir.** Item henüz hareket etmediği için asset ID geçerlidir. Teslimat doğrulamasında "bu spesifik asset satıcının envanterinden düştü mü?" sorusu bu alanla cevaplanır.
> - **Alıcı tarafı asset ID ile eşleştirilemez.** Trade sonrası Steam yeni bir asset ID atar ve platform trade'in tarafı olmadığı için receipt'i göremez. Alıcı tarafında eşleştirme `(ClassId, InstanceId)` üzerinden, `SELLER_CONFIRMED`'a girerken alınan referans anlık görüntüye göre **sayı farkıyla** yapılır (02 §9.2).
>
> `DeliveredBuyerAssetId` bu nedenle artık zorunlu bir doğrulama girdisi değil, **best-effort audit alanıdır** — yalnız envanter kanıtı üretilebildiğinde dolar, alıcı onayıyla kapanan işlemlerde `NULL` kalabilir. Durum geçiş guard'ı bu alana değil, `DeliveryEvidence` alanına bakar.
>
> `EscrowBotAssetId` kaldırılmıştır — item hiçbir zaman platform envanterinde bulunmaz.

### 8.5 Admin Aksiyonu Invariantı

Veri modelinde admin tarafından gerçekleştirilen aksiyonları kaydeden FK alanları vardır:

`EmergencyHoldByAdminId`, `ReviewedByAdminId`, `AssignedByAdminId`, `UpdatedByAdminId`, `InitiatedByAdminId`, `Dispute.AdminId`, `SellerPayoutIssue.EscalatedToAdminId`

Bu alanların tümü `FK → User` olarak tanımlıdır. DB seviyesinde "bu kullanıcı admin mi?" kontrolü yapılamaz (rol bilgisi ayrı tabloda). Bu nedenle aşağıdaki invariant **uygulama katmanında zorunlu** olarak uygulanır:

> **İnvariant:** Bu alanlara yazılan kullanıcı, aksiyon anında aktif bir admin rolüne sahip olmalıdır (`AdminUserRole` tablosunda aktif kaydı bulunmalıdır). Command handler / service layer guard'ı bu kontrolü yapar.
>
> **Tarihsel audit güvencesi:** Admin rolü sonradan kaldırılabilir. Tarihsel kayıtlarda "bu aksiyon admin tarafından yapıldı" bilgisi, `TransactionHistory` ve `AuditLog` kayıtlarındaki `ActorType = ADMIN` field'ından doğrulanır — FK hedefinin şu anki rol durumundan değil, aksiyon anındaki ActorType kaydından okunur.

### 8.6 Transaction Tarafı Aktör Invariantları

Admin aksiyonları §8.5'te tanımlanmıştır. Transaction tarafındaki kullanıcı aksiyonları da aynı netlikte uygulama katmanında zorunlu kılınır:

| Aksiyon | Invariant | Doğrulama |
|---------|-----------|-----------|
| Dispute açma | `Dispute.OpenedByUserId = Transaction.BuyerId` | Yalnızca alıcı dispute açabilir (02 §10.2) |
| Payout issue bildirme | `SellerPayoutIssue.SellerId = Transaction.SellerId` | Yalnızca satıcı payout sorunu bildirebilir (02 §10.3) |
| İşlem oluşturma | `Transaction.SellerId = authenticated user` | Satıcı kendi işlemini oluşturur |
| İşlem kabul etme | `BuyerId = authenticated user` | Alıcı kendi kabulünü yapar |
| İşlem iptali (kullanıcı) | `authenticated user IN (SellerId, BuyerId)` | Sadece taraflar iptal edebilir (02 §7) |
| Cüzdan adresi değişikliği | `authenticated user = User.Id` | Kullanıcı kendi adresini değiştirir |

> **DB seviyesinde enforce edilemez** — cross-table invariant (FK hedefi başka tablodaki field ile eşleşme). Command handler / service layer guard'ı bu kontrolü yapar. Yetkisiz aksiyon girişimi `AuthorizationException` fırlatır ve AuditLog'a kaydedilir.

### 8.6a Audit Aktör İnvariantı

TransactionHistory ve AuditLog kayıtlarındaki `ActorType + ActorId` çifti audit trail'in güvenilirliğini belirler. Aşağıdaki invariantlar **uygulama katmanında zorunlu** olarak uygulanır:

| ActorType | ActorId Kuralı | Doğrulama |
|-----------|---------------|-----------|
| `SYSTEM` | `ActorId = 00000000-0000-0000-0000-000000000001` (§8.9 sentinel) | Yalnızca platform otomatik aksiyonları (timeout tetikleme, otomatik iade, ödeme gönderimi). Sentinel GUID sabittir — başka değer kabul edilmez |
| `ADMIN` | `ActorId` aksiyon anında aktif admin rolüne sahip olmalıdır (`AdminUserRole` tablosunda aktif kaydı bulunmalıdır) | §8.5 admin invariantı ile aynı kural. Admin rolü sonradan kaldırılsa bile tarihsel kayıtta `ActorType = ADMIN` kalır |
| `USER` | `ActorId = authenticated user ID` ve kullanıcı aksiyonun gerçekleştiği bağlamda yetkili olmalıdır (§8.6 invariantları) | Kullanıcı kendi adına aksiyon yapar — başka kullanıcı adına kayıt oluşturulamaz |

> **Genel kural:** `ActorType` ve `ActorId` her zaman birlikte set edilir, hiçbir zaman biri dolu diğeri boş olamaz (her iki alan NOT NULL). ActorType enum değeri ile ActorId'nin işaret ettiği kaydın türü tutarlı olmalıdır — mismatch (ör: ActorType = SYSTEM ama ActorId normal kullanıcı) audit trail bütünlüğünü bozar.
>
> **Enforcement:** Bu invariantlar DB CHECK ile enforce edilemez (cross-table doğrulama gerektirir). Audit kayıt oluşturma tek bir merkezi servis/method üzerinden yapılır — doğrudan INSERT yasaktır. Bu merkezi nokta ActorType-ActorId tutarlılığını garanti eder.

### 8.7 Concurrency Control

> **Concurrency:** Transaction entity'sinde `RowVersion` field'ı EF Core optimistic concurrency sağlar. Concurrent state geçişlerinde (ör: timeout job + ödeme doğrulama aynı anda) ilk yazma kazanır, ikinci yazma `DbUpdateConcurrencyException` fırlatır ve retry mekanizması devreye girer.

### 8.8 DB Büyüme Stratejisi

| Konu | Karar | Kaynak |
|------|-------|--------|
| Partitioning | `CreatedAt` bazlı — 10M+ satırdan sonra | 05 §2.4 |
| Filtered index | Aktif işlemler ve pending kayıtlar için | Bu doküman §5.2 |

**Arşivleme stratejisi (05 §2.4):**

Transaction ve tüm FK-bağımlı kayıtları **birlikte** arşiv tablolarına taşınır (archive set). Arşivleme birimi tek bir Transaction ve ona bağlı tüm child kayıtlardır:

| Arşivlenen (birlikte) | Koşul |
|------------------------|-------|
| Transaction | `Status IN (COMPLETED, CANCELLED_*)` ve `CreatedAt < 6 ay önce` |
| TransactionHistory | Arşivlenen Transaction'a bağlı |
| BlockchainTransaction | Arşivlenen Transaction'a bağlı |
| PaymentAddress | Arşivlenen Transaction'a bağlı |
| Dispute | Arşivlenen Transaction'a bağlı |
| FraudFlag (TRANSACTION_PRE_CREATE) | Arşivlenen Transaction'a bağlı |
| SellerPayoutIssue | Arşivlenen Transaction'a bağlı |
| Notification | Arşivlenen Transaction'a bağlı (`TransactionId NOT NULL` olanlar) |
| NotificationDelivery | Arşivlenen Notification'a bağlı |

| Arşivlenmeyen | Sebep |
|---------------|-------|
| User, UserLoginLog, RefreshToken | Kullanıcı verisi — transaction'dan bağımsız yaşam döngüsü |
| AuditLog | Immutable, süresiz saklama — arşivleme dışı |
| ColdWalletTransfer | Transaction'a bağlı değil, bağımsız finansal kayıt |
| FraudFlag (ACCOUNT_LEVEL) | Transaction'a bağlı değil — kullanıcı bazlı, canlı tabloda kalıcı. Resolved olduktan sonra soft delete ile yönetilir, fraud geçmişi korunur |
| Notification (`TransactionId = NULL`) | Bağımsız bildirimler — ayrı retention politikası |
| Altyapı tabloları | OutboxMessage, ProcessedEvent, ExternalIdempotencyRecord — kendi retention'ı var |

> **Arşiv tabloları:** Her entity için `Archive_{EntityName}` tablosu (aynı şema). Arşiv tabloları read-only, FK constraint'siz (arşivleme sonrası referans bütünlüğü uygulama seviyesinde korunur). Taşıma sırası: child'lar önce, Transaction en son (FK bağımlılık sırası tersine).
>
> **Atomiklik:** Her transaction archive set'i tek DB transaction içinde taşınır (copy to archive + delete from live). Set ikiye bölünemez — ya tümü taşınır ya hiçbiri. Batch arşivleme job'ı transaction'ları tek tek işler; bir set başarısız olursa sadece o set rollback edilir, diğerleri etkilenmez. Retry: idempotent — arşiv tablosunda zaten mevcut olan kayıtlar `INSERT ... WHERE NOT EXISTS` ile atlanır, canlı tabloda artık olmayan kayıtlar skip edilir.
>
> **Global benzersizlik ve arşivleme:** Canlı tablodaki unique constraint'ler arşiv tablolarını kapsamaz. Aşağıdaki alanlar için bu risk değerlendirilmiştir:
> - **PaymentAddress.Address:** HD wallet derivation path'ten üretilir — aynı adres matematiksel olarak tekrar üretilemez. `HdWalletIndex` UNIQUE constraint ile canlı tabloda derivation index reuse engellenir; arşivleme sonrası yeni index her zaman öncekinden büyük olacağı için (monoton artan allocator) arşivlenmiş index'lerle çakışma imkansızdır.
> - **BlockchainTransaction.TxHash:** Blockchain'de globally unique — aynı hash iki farklı transfer için oluşamaz.
> - **Transaction.ItemAssetId / DeliveredBuyerAssetId:** Steam tarafından atanır — platform kontrolü dışında, reuse riski yok. Trade sonrası yeni asset ID atandığı için alıcı tarafındaki değer orijinaliyle eşleşmez (§8.4).
> - **ColdWalletTransfer.TxHash:** Aynı blockchain garantisi geçerli.
>
> - **Transaction.InviteToken:** Platform tarafından üretilen kriptografik rastgele token (64 karakter). Collision olasılığı matematiksel olarak ihmal edilebilir düzeydedir (CSPRNG). Ek güvence: arşivlenen transaction'lar terminal state'te olduğundan invite token'ları artık aktif değildir ve yeni işlem akışında kullanılamaz. Arşiv sonrası aynı token'ın yeniden üretilmesi pratik olarak imkansızdır.
>
> Bu alanlar için canlı + arşiv çapraz unique kontrole gerek yoktur. Diğer unique alanlar (User.SteamId, AdminRole.Name vb.) arşivleme kapsamı dışındadır.

### 8.9 Seed Data

| Kayıt | Tablo | Açıklama |
|-------|-------|----------|
| SYSTEM service account | User | Sabit GUID (`00000000-0000-0000-0000-000000000001`) ile oluşturulur. Sentinel değerler: `SteamId = "00000000000000001"` (format-uyumlu ama gerçek olmayan 17 haneli değer), `SteamDisplayName = "System"`, `MobileAuthenticatorVerified = false`, `IsDeactivated = true`. `AuditLog` ve `TransactionHistory` kayıtlarında `ActorType = SYSTEM` olduğunda `ActorId` bu kayda referans verir. Platform otomatik aksiyonlarının (timeout tetikleme, otomatik iade, ödeme gönderimi vb.) audit kaydında aktör olarak kullanılır. **Tasarım notu:** Ayrı bir actor/principal tablosu yerine User tablosunda sentinel kayıt tutmak bilinçli bir trade-off'tur — AuditLog.ActorId'nin tek bir FK hedefi olmasını sağlar, polymorphic ilişki karmaşıklığını önler. **Domain istisnası:** SteamId alanı normalde gerçek Steam 64-bit ID tutar. Bu kuralın bilinen iki istisnası vardır: (1) SYSTEM sentinel kaydı (`00000000000000001`, `IsDeactivated = true`), (2) hesabı silinen kullanıcılar (`ANON_{kısa GUID}`, `IsDeleted = true` — §6.2). **Dışlama mekanizması:** §1.3 operasyonel kullanıcı predicate'ine göre: user-facing sorgularda `IsDeactivated = 0` şartı ile otomatik dışlanır. Tarihsel/audit sorgularda dahil edilir (`ActorType = SYSTEM` ile tanınır). |
| SystemHeartbeat | SystemHeartbeat | Sabit `Id = 1` ile seed edilir. `CHECK (Id = 1)` constraint ikinci satır oluşmasını engeller. Uygulama yalnızca bu satırı UPDATE eder, INSERT yapmaz. |
| Platform parametreleri | SystemSetting | §3.17'deki tüm parametreler seed edilir. Varsayılanı olan parametreler `Value` dolu + `IsConfigured = true` olarak oluşturulur. Varsayılanı "—" olan parametreler `Value = NULL`, `IsConfigured = false` olarak seed edilir. **Startup fail-fast:** Uygulama başlatılırken `IsConfigured = false` olan zorunlu parametreler kontrol edilir; yapılandırılmamış olanlar varsa uygulama hata vererek durur — sessiz runtime hatası önlenir. **Bootstrap konfigürasyon yolu:** İlk kurulumda admin paneli henüz erişilemez olduğundan, yapılandırılmamış zorunlu parametrelerin ilk kez set edilmesi için ayrı bir mekanizma gereklidir. Desteklenen yol: environment variable override — her SystemSetting key'i `SKINORA_SETTING_{KEY_UPPER}` formatında env var ile hydrate edilebilir. Startup sırası: (1) migration + seed çalışır, (2) env var override'lar uygulanır (`Value` güncellenir, `IsConfigured = true` set edilir), (3) fail-fast kontrolü çalışır. Env var yalnızca `IsConfigured = false` olan parametreleri set eder — zaten yapılandırılmış parametreleri override etmez (güvenlik). Lansman sonrası parametreler admin panelinden yönetilir, env var bootstrap mekanizması yalnızca ilk kurulum ve CI/CD pipeline'ları içindir. |

### 8.10 Hangfire Tabloları

Hangfire kendi tablolarını otomatik oluşturur (`Hangfire.Job`, `Hangfire.State` vb.). Bu tablolar bu dokümanın kapsamı dışındadır — Hangfire SQL Server storage tarafından yönetilir.

### 8.11 Redis Veri Yapıları

Redis'te saklanan veriler (session cache, rate limiting counter'ları, envanter cache) bu dokümanın kapsamı dışındadır — kalıcı veri modeli değil, geçici cache'lerdir.

**Ziyaret ölçümü (T172s)** üç kısa ömürlü anahtar tutar; üçü de 48 saatte silinir:

| Anahtar | İçerik |
|---------|--------|
| `skinora:visits:salt:{yyyyMMdd}` | O UTC gününün rastgele tuzu (32 bayt, `SET NX`). Hiçbir yere loglanmaz ve kopyalanmaz: silindikten sonra eski `VisitorKey` değerleri kimseyle eşleştirilemez |
| `skinora:visits:events:{yyyyMMdd}` | O gün gelen adım sayısı (`monitoring.visit_event_daily_cap`) |
| `skinora:visits:events:{yyyyMMdd}:{kaynak}` | Tek bir adresten o gün gelen adım sayısı. Kaynak, IP'nin (IPv6'da /64) o günün tuzuyla özetidir; IP yazılmaz. Bir adres günlük tavanın en çok 1/20'sini kullanır (en az 1000), böylece ölçümü herkes için durduramaz |

Redis erişilemezse ziyaret **yazılmaz**; tuzsuz ya da sabit tuzlu kayıt yapılmaz, site etkilenmez.

---

## 9. Pazar Yeri Veri Modeli (hedef)

### 9.1 Genel

> **Durum: kısmen geldi.** "Geldi" işaretli satırlar uygulandı (T176, T181, T182): tablolar, ayarlar ve yetkiler var, ilan, sipariş ve ödeme akışı yok. Geri kalan hedeftir (2026-12-27). Kurallar 02 §24, davranış 05 §12. Bu bölümdeki varlık, kolon, ayar ve enum değerleri uygulanana kadar §1–§8'deki tablolara **eklenmez**: o bölümler bugünkü şemayı anlatır. Uygulayan görev, eklediği satırı ilgili bölüme taşır. "(öneriyle kaydedildi — ⚠)" işaretli değerler 02 ve 03'te açık yazmayan seçimlerdir.

| # | Varlık | Sorumluluk | Silme (§1.3) |
|---|---|---|---|
| 1 | `MarketplaceAccount` | Kullanıcının pazar yeri durumu, herkese açık rastgele kimliği ve kilit satırı | Kalıcı; hesap silinince anonimleşir |
| 2 | `MarketplaceProduct` | Aynı Steam pazar adını taşıyan eşyaların ortak kaydı ve Steam fiyatı | Kalıcı katalog |
| 3 | `MarketplaceListing` | İlan | Saklama süreli (§9.11) |
| 4 | `MarketplaceListingNetwork` | İlanın kabul ettiği ağlar | İlanla birlikte |
| 5 | `MarketplaceOrder` | Sipariş: satıcı onayına kadar tek kayıt, sonrasında `Transaction`'ın pazar yeri eki | Dönüşen kalıcı, dönüşmeyen saklama süreli |
| 6 | `MarketplaceReview` | İlan ya da satıcı incelemesi | Kalıcı |
| 7 | `MarketplaceSellerFault` | Satış yasağı sayacının olayları | Saklama süreli |
| 8 | `MarketplaceNetworkState` | Ağ başına kapı durumu ve ödeme payının kilit satırı | Ağ başına tek satır, seed |

Aksi yazmıyorsa yeni varlıklar `BaseEntity`'dir (`Id`, `CreatedAt`, `UpdatedAt`, `RowVersion`). Enum kolonları metin saklanır (`string(n)`), `UserWalletAddress` ile aynı biçimde.

### 9.2 Yeni Enum'lar

Hepsi geldi: `TransactionChannel` (T181, §2.33), `PaymentTimingDecision` (T181, §2.34), `MarketplaceListingStatus` (§2.35), `MarketplaceListingCloseReason` (§2.36), `MarketplaceOrderStatus` (§2.37), `MarketplaceOrderCloseReason` (§2.38), `MarketplaceReviewReason` (§2.39), `MarketplaceReviewStatus` (§2.40), `MarketplaceSellerFaultKind` (§2.41), `TradeEligibilitySnapshot` (§2.42), `MarketplaceProductCategory` (§2.43), `MarketplaceItemExterior` (§2.44), `MarketplaceRestrictedParty` (§2.45). §2.35–§2.45 T182 ile geldi; metin saklanır, yalnız §2.39 sayı (bit bayrağı).

### 9.3 Yeni Varlıklar

#### 9.3.1 MarketplaceAccount

**Geldi (T182) → §3.30.**

#### 9.3.2 MarketplaceProduct

**Geldi (T182) → §3.31.**

#### 9.3.3 MarketplaceListing

**Geldi (T182) → §3.32.**

#### 9.3.4 MarketplaceOrder

**Geldi (T182) → §3.33.**

#### 9.3.5 MarketplaceNetworkState

**Geldi (T182) → §3.34.**

#### 9.3.6 MarketplaceReview

**Geldi (T182) → §3.35.**

#### 9.3.7 MarketplaceSellerFault

**Geldi (T182) → §3.36.**

### 9.4 Var Olan Varlıklara Eklenen Alanlar

| Varlık | Field | Tip | Kısıt | Açıklama |
|---|---|---|---|---|
| `Transaction` | `Channel` | string(20) | NOT NULL, DEFAULT `P2P` | **Geldi (T181, §3.5).** Var olan satırlar `P2P` olur |
| `Transaction` | `PaymentGraceEndsAt` | datetime | NULL | **Geldi (T181, §3.5).** Kesinleşme payının sonu (05 §12.7). `PaymentDeadline` geçtikten sonraki dondurma yalnız bunu ilerletir |
| `Transaction` | `DeliveryTimeoutMinutes` | int | NULL | **Geldi (T181, §3.5).** Siparişte sabitlenen gönderim süresi; NULL = `delivery_timeout_minutes` ayarı |
| `Transaction` | `PayoutReleasedAt` | datetime | NULL | **⚠ PARA. Kolon geldi (T181, §3.5); okuyan ve yazan kod T201.** Ödeme payında yer açıldı; sweep ancak bundan sonra başlar, pazar yerinin toplama ve ödeme satırı ancak bu doluyken gönderilir. Yalnız `MarketplacePayoutReleaseJob` yazar ve boşaltır; takılan ödemede de boşaltır (05 §12.10) |
| `Transaction` | `PayoutApprovedAt` | datetime | NULL | **⚠ PARA.** Yönetici, para siparişin adresindeyken ödemeyi onayladı (05 §12.10). P2P satırında her zaman NULL: P2P'nin onayı bugünkü gibi `BlockchainTransaction.ApprovedAt`'tir |
| `Transaction` | `PayoutApprovedByAdminId` | guid | NULL, FK → User | Onaylayan. Ödeme kaydı doğarken ikisi `BlockchainTransaction.ApprovedAt` ve `ApprovedByAdminId`'ye kopyalanır |
| `Transaction` | `PayoutApprovedAmount` | decimal(18,6) | NULL | Yöneticinin gördüğü tutar. Ödeme kaydı bundan büyük doğarsa onay kopyalanmaz |
| `BlockchainTransaction` | `BlockTime` | datetime | NULL | **Geldi (T181, §3.8).** Gelen ödemenin girdiği bloğun zamanı (webhook `blockTimestampMs`). Webhook değeri 0, negatif, eksik ya da zaman olamayacak kadar eski veya büyükse gelmemiş sayılır, NULL yazılır. İki kanalda da yazılır; karar yalnız pazar yerinde. Geçişten önceki satırlarda NULL kalır |
| `BlockchainTransaction` | `PaymentTimingDecision` | string(10) | NULL | **⚠ PARA. Kolon geldi (T181, §3.8); yazan kod T200.** `BlockTime`'ı olmayan pazar yeri ödemesinde yöneticinin kararı: `IN_TIME` (süresinde say) ya da `REFUND` (iade et). Kim, ne zaman ve neden: denetim kaydı (§9.9). Bir kez yazılır |
| `BlockchainTransaction` | `PaymentOutcome` | string(20) | NULL | **⚠ PARA. Geldi (T176, §3.8); iki kanalda da yazılır.** Kesinleşmiş ödemenin kalıcı sonucu: `ACCEPTED`, `REFUND_QUEUED`, `REFUND_BLOCKED`, `AWAITING_DECISION` (05 §12.7). Boş = henüz işlenmedi, sonraki turda işlenir. İki sonuç sonradan değişebilir: `AWAITING_DECISION` (karar ya da işlemin sonucuyla) ve `REFUND_BLOCKED` → `REFUND_QUEUED` (günlük tartma). İade adresi bulunamayan satır da `REFUND_BLOCKED` olur (olağan akışta olamaz, 02 §4.4). Eski satırlara sonuçları T176'nın geçişi yazdı, yoksa sonuçlanmış ödemeler yeniden iade edilirdi. P2P'de eşik altı satır da `REFUND_BLOCKED` olur, ama günlük tartma yalnız pazar yeri kanalını seçer ve `RefundEvaluatedAt` P2P'de boş kalır (öneriyle kaydedildi — ⚠) |
| `BlockchainTransaction` | `RefundEvaluatedAt` | datetime | NULL | **⚠ PARA. Kolon geldi (T181, §3.8); yazan kod T200.** Eşik altı kalan (`REFUND_BLOCKED`) ödemenin son tartıldığı an. Sonuçla birlikte yazılır, 24 saatte bir yenilenir (05 §12.7). İade adresi bulunamadığı için `REFUND_BLOCKED` olan satırda NULL kalır; o satır tartılmaz |
| `BlockchainTransaction` | `RefundSourcePaymentId` | guid | NULL, FK → BlockchainTransaction | **⚠ PARA. Geldi (T176, §3.8); iki kanalda da yazılır.** İade satırının hangi ödeme satırına ait olduğu. "Gelen ve iade edilmemiş tutar" bundan hesaplanır: ödeme − (iadelerin `Amount` + `GasFee` toplamı) |
| `BlockchainTransaction` | `OutflowShareCountedAt` | datetime | NULL | **⚠ PARA.** Pazar yerinin `SELLER_PAYOUT` ve sıcak cüzdandan çıkan iade satırı ödeme payına bu anda sayıldı. `DispatchStartedAt` ile aynı veritabanı işleminde, imzadan **önce** yazılır: son denetim reddederse yazılmaz, kesin "imzalanmadı" cevabında ikisi birlikte boşalır. Eski damga kuralı (08 §11.5) bunun için de geçerlidir. TRON'da belirsiz kalan denemede ikisi de kalır, satır `FAILED` olur ve yeniden denenmez (T172t). Yeniden denemede damga 24 saatten eskiyse yeniden tartılır |
| `BlockchainTransaction` | `OutflowHeldAt` | datetime | NULL | **⚠ PARA (proje sahibi kararı, 2026-12-27; alan adı ve biçimi öneriyle kaydedildi — ⚠).** P2P satırı ortak günlük tavan yüzünden ilk kez bu anda bekletildi; doluyken satır `PENDING`'dir. İki hâlde boşalır: (1) servisin tavanı geçtiğini gösteren cevap (05 §12.10 "Satır"); (2) **satırı `PENDING`'den çıkaran her yazma, aynı güncellemede.** Boşaltmayan yazma §9.6 CHECK'ine takılır, alıcı lehine karar kaydedilemez ve gönderim turu durur. Bugünkü yollar (kodda tarandı, 2026-12-27): gönderimin başarısı ve başarısızlığı (`HandleSuccessAsync`, `HandleFailureAsync`); TRON'da sonucu belirsiz satırın `FAILED` yapılması (T172t, #429; `HandleUnknownOutcomeAsync`, alanları tek tek yazan ayrı bir güncellemedir) ve onun iki çağıranı: canlı belirsiz cevap (`DispatchOneAsync`) ile süreç çökmesinden kalan damgalı satır (`SettleInterruptedSendsAsync`); ödemenin gönderilmeden kapatılması (`CloseUnsentPayoutAsync`: alıcı lehine karar, `ClaimAsync`, gönderim işinin `SettleBlockedRowsAsync` adımı); kapatma aracı (`OutboundRowClosureService`); elle SQL (DEPLOY_RUNBOOK §N.8, §D ve T179'un yordamı). Pazar yeri satırında her zaman NULL: onun beklemesi `MarketplaceOrder.PayoutQueuedAt`'tir (05 §12.10) |
| `User` | `P2PCompletedTransactionCount` | int | NOT NULL, DEFAULT 0 | **Geldi (T181, §3.1).** P2P'nin uyuyan hesap kuralı buna bakar. `CompletedTransactionCount` iki kanalı saymaya devam eder (puan) |
| `Notification` | `MarketplaceOrderId` | guid | NULL | **Geldi (T182, §3.13).** Onay öncesi sipariş bildiriminin hedefi. FK değildir: `TransactionId` kullanılamaz (işlem henüz yok), `Skinora.Notifications` da pazar yeri modülüne başvurmaz |

Pazar yeri `Transaction`'ında doldurulanlar: `BuyerIdentificationMethod = STEAM_ID` ve `TargetBuyerSteamId` = alıcının SteamID'si (var olan CHECK böyle ister), `AcceptedAt` = sipariş anı (durum makinesi bu alana geçiş anını yazar; dönüşüm, geçişlerden sonra üzerine yazar — 05 §12.4 adım 6), `SellerReadyConfirmedAt` = onay anı, `AcceptDeadline` ve `SellerConfirmDeadline` = NULL, `MarketPriceAtCreation` = ürünün Steam fiyatı (yoksa NULL). Eşya alanları (`ItemName`, `ItemType`, `ItemExterior`, `ItemInspectLink`, görsel, sınıf ve sertifika) ilandan değil, **satıcı onayında taze okunan envanter kaydından** kopyalanır; P2P'de işlem açılırken okunan kaydın karşılığıdır. İnceleme bağlantısı ilanda tutulmaz, çünkü eşya numarasını taşır (05 §12.11).

### 9.5 İlişkiler

**Geldi (T182, §4.1).**

| Kaynak | Field | Hedef | Kardinalite |
|---|---|---|---|
| MarketplaceAccount | UserId | User | 1:1 |
| MarketplaceAccount | ActiveSellerReviewId | MarketplaceReview | N:1 (opsiyonel) |
| MarketplaceListing | SellerId, ClosedByAdminId | User | N:1 |
| MarketplaceListing | ProductId | MarketplaceProduct | N:1 |
| MarketplaceListingNetwork | ListingId | MarketplaceListing | N:1 |
| MarketplaceOrder | ListingId | MarketplaceListing | N:1 |
| MarketplaceOrder | SellerId, BuyerId, ClosedByAdminId | User | N:1 |
| MarketplaceReview | SellerId, DecidedByAdminId | User | N:1 |
| MarketplaceReview | ListingId | MarketplaceListing | N:1 (opsiyonel) |
| MarketplaceSellerFault | SellerId, BuyerId | User | N:1 |
| MarketplaceSellerFault | OrderId | MarketplaceOrder | 1:1 |

Bütün silme kuralları `NO ACTION` (§4.2). `MarketplaceOrder.Id` ↔ `Transaction.Id` için FK **yoktur**: sipariş işlemden önce vardır ve çoğu sipariş hiç işlem olmaz. Eşitliği dönüşüm kodu sağlar, `MarketplaceOutcomeReconcileJob` denetler.

### 9.6 Kısıtlar ve İndeksler

Pazar yeri tablolarının satırları **geldi** (T182); her CHECK, NULL gelen alanda da reddeder. "Dolu", NOT NULL demektir: boş metin reddedilmez, onu yazan kod denetler. `Transaction` ve `BlockchainTransaction` satırları kendi işaretini taşır.

**Benzersizlik:**

| Varlık | Field(s) | Neyi önler |
|---|---|---|
| MarketplaceListing | (SellerId, ItemAssetId) WHERE Status <> `CLOSED` | Aynı eşyanın iki açık ilanı |
| MarketplaceOrder | (ListingId) WHERE Status = `AWAITING_SELLER` | Aynı ilanın iki onay bekleyen siparişi |
| MarketplaceOrder | (SellerId, ItemAssetId) WHERE Status = `AWAITING_SELLER` | Aynı eşyanın iki onay bekleyen siparişi |
| MarketplaceOrder | (BuyerId, ClientRequestId) | Aynı isteğin iki sipariş açması |
| MarketplaceOrder | Number | — |
| MarketplaceReview | (ListingId) WHERE Status = `PENDING` AND ListingId IS NOT NULL | İlanda iki bekleyen inceleme |
| MarketplaceReview | (SellerId) WHERE Status = `PENDING` AND ListingId IS NULL | Satıcıda iki bekleyen inceleme |
| MarketplaceSellerFault | OrderId | Bir siparişten iki olay |
| MarketplaceSellerFault | (SellerId, PeriodId) WHERE PeriodId IS NOT NULL | Dönemin iki kez sayılması |
| MarketplaceAccount | PublicId | — |
| MarketplaceProduct | MarketHashName; Slug | — |
| BlockchainTransaction | (RefundSourcePaymentId, Type) WHERE RefundSourcePaymentId IS NOT NULL | Aynı ödemeye aynı türde ikinci iade. **Geldi (T176)** |
| Transaction | Bugünkü `(SellerId, ItemAssetId)` açık işlem indeksi | Değişmez; onaylanmış siparişi de kapsar |

"Aynı alıcının aynı satıcıda bir bekleyen siparişi" indeks değildir: sayı yönetici ayarıdır, satıcı ve alıcı satırı kilitliyken sayılır.

**CHECK:**

| Varlık | Kural |
|---|---|
| Transaction | `Channel = 'MARKETPLACE'` → `PaymentGraceEndsAt` ve `DeliveryTimeoutMinutes` dolu; `Channel = 'P2P'` → bu ikisi, `PayoutReleasedAt` ve üç `PayoutApproved…` alanı NULL. **Geldi (T181)**; `PayoutApproved…` kısmı 4. geçişte |
| Transaction | `PayoutApprovedAt`, `PayoutApprovedByAdminId` ve `PayoutApprovedAmount` birlikte dolu ya da birlikte boş |
| BlockchainTransaction | `PaymentTimingDecision` dolu → satır gelen ödeme (`BUYER_PAYMENT`) ve `BlockTime` NULL. **Geldi (T181)** |
| BlockchainTransaction | `PaymentOutcome` dolu → satır `BUYER_PAYMENT` ve `CONFIRMED`; `RefundSourcePaymentId` dolu → satır iade türünde (bu ikisi **geldi**, T176); `RefundEvaluatedAt` dolu → `PaymentOutcome` `REFUND_BLOCKED` ya da `REFUND_QUEUED` (**geldi**, T181); `OutflowHeldAt` dolu → satır `SELLER_PAYOUT` ya da `BUYER_REFUND` ve `PENDING` |
| MarketplaceListing | `CLOSED` ⇔ `CloseReason` ve `ClosedAt` dolu; `RESERVED` ⇔ `ActiveOrderId` dolu; `ACTIVE` / `RESERVED` → `ExpiresAt` dolu; `Price > 0`; `WearValue` 0–1 |
| MarketplaceListing | `ADMIN_REMOVED` / `REVIEW_REJECTED` → `ClosedByAdminId` ve `CloseNote` dolu |
| MarketplaceOrder | `CLOSED` ⇔ `CloseReason` ve `ClosedAt` dolu; `CONVERTED` ⇔ `ConvertedAt` dolu; `AWAITING_SELLER` → iki adres ve `BuyerTradeUrl` dolu |
| MarketplaceOrder | `RestrictedParty` dolu ⇔ `CloseReason = 'ACCOUNT_RESTRICTED'`; `SellerId <> BuyerId`; `TotalAmount = Price + CommissionAmount + NetworkFeeAmount` |
| MarketplaceOrder | ⚠ PARA: `Price > 0`; `CommissionAmount >= 0`. Toplam eşitliği tek başına eksi fiyatı yakalamaz |
| MarketplaceOrder | Dondurma üçlüsü birlikte dolu ya da birlikte boş |
| MarketplaceOrder | `CloseReason` `SELLER_SIDE_BLOCK` / `SELLER_INVENTORY_PRIVATE` / `BUYER_SIDE_BLOCK` ⇔ `CloseDetail` dolu; `ADMIN_CANCELLED` ⇔ `CloseNote` dolu |
| MarketplaceReview | `Status` `APPROVED` / `REJECTED` → karar anı ve yöneticisi dolu; `REJECTED` → `DecisionNote` dolu |

**Veritabanının tutmadığı kurallar (T182).** Aşağıdakiler yalnız belgede yazar; veritabanı aykırı satırı kabul eder. Kuralı, satırı yazan görevin kodu ve testi tutar:

| Varlık | Kural | Görev |
|---|---|---|
| Hepsi | Durum, neden, ağ ve tür metinleri §2.35–§2.45'teki listelerdendir (elle yazılan `Status = 'FOO'` kabul edilir). Zorunlu metin boş olmaz | Yazan her görev |
| MarketplaceListing | `IN_REVIEW` ilanda `ExpiresAt` boştur | T190 — **kodda** (`ListingTransitions`; test `ListingTransitionsTests`) |
| MarketplaceListing | `PendingCloseReason` yalnız `RESERVED`'da doludur; değeri yalnız `ADMIN_REMOVED` ya da `REVIEW_REJECTED`'dır | T192 — **kodda** (`ListingTransitions`; test `ListingTransitionsTests`, `MarketplaceDecisionsTests`) |
| MarketplaceReview | `HIGH_VOLUME` yalnız satıcı incelemesindedir (`ListingId` boş); `Reasons`'ta §2.39 dışında bayrak yoktur | T192 — **kodda** (`ListingTransitions`, `SellerVolumeRule`; test `Only_A_Listings_Own_Reasons_Open_Its_Review`) |
| MarketplaceOrder | ⚠ PARA: `CommissionRate` ve `NetworkFeeAmount` eksi olmaz; komisyon §8.3'teki gibi orandan hesaplanır; satıcı ve eşya numarası ilanınkiyle aynıdır | T193 — **kodda** (`OrderQuote`, `OrderPlacer`; test `OrderRulesTests`, `Every_Field_Is_Fixed_And_Stays_When_Everything_Behind_It_Changes`, `A_Broken_Network_Fee_Opens_No_Order`) |
| MarketplaceOrder | `TimeoutFreezeReason` yalnız `MAINTENANCE` ya da `STEAM_OUTAGE`'dır | T194 — **kodda** (`WaitingOrderTimeouts`; test `Only_The_Two_Stops_Stop_And_Only_What_Waits`) |
| MarketplaceSellerFault | `PeriodId` `NO_RESPONSE` ve `INVENTORY_PRIVATE`'ta doludur, öteki türlerde boştur. Boş bırakılırsa aynı dönem birden çok olay sayılır | T194 — **kodda** (`SellerFaults`; test `One_Period_Is_One_Event_And_One_Notice`) |
| MarketplaceOrder | ⚠ PARA: `PayoutQueuedAt` yalnız `CONVERTED` siparişte dolar | T201 |

**Performans:**

| Varlık | Field(s) | Kullanan |
|---|---|---|
| MarketplaceListing | (ProductId, Price) WHERE Status = `ACTIVE` | Ürün sayfası, en ucuz teklif |
| MarketplaceListing | (SellerId, Status) | S30, ilan sınırı, tek okumayla yenileme |
| MarketplaceListing | (ExpiresAt) WHERE Status = `ACTIVE` | Ömür işi |
| MarketplaceListing | (SellerId, CloseReason) WHERE CloseReason = `ADMIN_REMOVED` | "Daha önce kaldırıldı" (iz satırlarda karşılaştırılır; 1.024 karakterlik kolon indekslenmez) |
| MarketplaceProduct | (Category, Weapon) | Süzgeç |
| MarketplaceOrder | (ApprovalDeadline) WHERE Status = `AWAITING_SELLER` | Süre işi |
| MarketplaceOrder | (BuyerId, ClosedAt), (SellerId, CreatedAt) | Günlük sınır, S30, S31 |
| MarketplaceOrder | (PayoutQueuedAt) WHERE PayoutQueuedAt IS NOT NULL | Alarm, kapasite ekranı |
| MarketplaceSellerFault | (SellerId, OccurredAt) | Satış yasağı |
| MarketplaceAccount | InventoryReadAt | Arka plan sırası |
| Transaction | (Network, Status, PayoutEligibleAt) WHERE Channel = `MARKETPLACE` | Ödeme sırası, onay bekleyen ödemeler, ödenmemiş toplam |
| Transaction | (SellerId, Status) WHERE Channel = `MARKETPLACE` | Satıcının açık sipariş sınırı. **Geldi (T181)** |
| BlockchainTransaction | (Network, OutflowShareCountedAt) WHERE OutflowShareCountedAt IS NOT NULL | Kullanılan pay |
| BlockchainTransaction | (Network, OutflowHeldAt) WHERE OutflowHeldAt IS NOT NULL | Tavanda bekleyen P2P satırları: gönderim sırası, bekleyen toplam |
| BlockchainTransaction | (RefundEvaluatedAt) WHERE PaymentOutcome = `REFUND_BLOCKED` | Eşik altı ödemenin günlük tartması. **Geldi (T181)** |

### 9.7 Sistem Ayarları

Kategori `Marketplace`; hepsi seed'de yapılandırılmış gelir (**geldi**, T182; seed 89–132; 55 ve 56 yeniden kullanılmaz). Hiçbiri ortam değişkeninden doldurulmaz. Sınırı aşan ya da bağlı olduğu ayarla çelişen değer AD9'da reddedilir; açılışta yalnız ayarlar arası denetim çalışır, elle yazılmış çelişkili değerle backend açılmaz. Tek ayarın sınırına ve geçici kilide **açılışta bakılmaz**: elle SQL ile yazılan sınır dışı değer yakalanmayabilir, bu yüzden değeri okuyan kod sınırı kendisi uygular. **Geçici kilit:** `marketplace.enabled` T207'ye kadar AD9'dan `true` yapılamaz.

| Key | Tip | Varsayılan | Birim | Sınır |
|---|---|---|---|---|
| `marketplace.enabled` | bool | false | — | Açmanın ön koşulları 05 §12.13 |
| `marketplace.ethereum.enabled` | bool | true | — | |
| `marketplace.tron.enabled` | bool | false | — | `marketplace.tron.order_cap > 0`. Elle doğrulanan ön koşullar: backlog `TronRefundAfterSweepFromDeposit` ve `EventIndexGuessNotPersisted` kapandı (ikisi de karşılandı: T220; kalanlar 05 §12.13) |
| `marketplace.approval_timeout_minutes` | int | 30 | dakika | 5–1.440 |
| `marketplace.payment_timeout_minutes` | int | 60 | dakika | 15–1.440 |
| `marketplace.delivery_timeout_minutes` | int | 720 | dakika | 60–10.080 |
| `marketplace.ethereum.payment_grace_minutes` | int | 25 | dakika | 0–240 |
| `marketplace.tron.payment_grace_minutes` | int | 5 | dakika | 0–240 |
| `marketplace.listing_lifetime_days` | int | 30 | gün | 1–365 |
| `marketplace.listing_expiry_notice_days` | int | 3 | gün | 0 < x < ömür |
| `marketplace.listing_limit` | int | 100 | ilan | 1–10.000 |
| `marketplace.listing_limit_new_account` | int | 10 | ilan | 1 ≤ x ≤ olağan |
| `marketplace.seller_undelivered_limit` | int | 5 | sipariş | 1–1.000 |
| `marketplace.seller_undelivered_limit_new_account` | int | 3 | sipariş | 1 ≤ x ≤ olağan |
| `marketplace.buyer_open_order_limit` | int | 3 | sipariş | 1–100 |
| `marketplace.buyer_open_order_limit_new_account` | int | 3 | sipariş | 1 ≤ x ≤ olağan |
| `marketplace.buyer_pending_per_seller_limit` | int | 1 | sipariş | 1–10 |
| `marketplace.buyer_pending_per_seller_limit_new_account` | int | 1 | sipariş | 1 ≤ x ≤ olağan |
| `marketplace.buyer_preapproval_close_limit` | int | 5 | sipariş / 24 saat | 1–100 |
| `marketplace.buyer_preapproval_close_limit_new_account` | int | 3 | sipariş / 24 saat | 1 ≤ x ≤ olağan |
| `marketplace.buyer_unpaid_limit` | int | 3 | sipariş / 24 saat | 1–100 |
| `marketplace.buyer_unpaid_limit_new_account` | int | 2 | sipariş / 24 saat | 1 ≤ x ≤ olağan |
| `marketplace.failed_buy_attempt_limit` | int | 10 | deneme / saat | 1–1.000 |
| `marketplace.failed_buy_attempt_limit_new_account` | int | 10 | deneme / saat | 1 ≤ x ≤ olağan |
| `marketplace.seller_ban_window_days` | int | 7 | gün | 1–90 |
| `marketplace.seller_ban_event_count` | int | 3 | olay | 1–100 |
| `marketplace.seller_ban_distinct_buyers` | int | 3 | alıcı | 1 ≤ x ≤ olay sayısı |
| `marketplace.seller_ban_hours` | int | 24 | saat | 1–720 |
| `marketplace.buyer_ban_hours` | int | 24 | saat | 1–720 |
| `marketplace.steam_price_enabled` | bool | false | — | Pazar yeri açıkken kapatılamaz |
| `marketplace.price_above_ratio` | decimal | 1.00 | oran | > 0 (1.00 = %100 üstü) |
| `marketplace.price_below_ratio` | decimal | 0.60 | oran | 0 < x < 1 |
| `marketplace.high_volume_order_count` | int | 20 | sipariş | ≥ 1 |
| `marketplace.high_volume_amount_usdt` | decimal | 10000 | USDT | > 0 |
| `marketplace.high_volume_period_hours` | int | 24 | saat | 1–720; onaydan sonraki muafiyet de bu kadar |
| `marketplace.payout_share_ratio` | decimal | 0.666667 | ortak tavanın oranı | 0 < x < 1; sonuç kuruşa **aşağı** yuvarlanır (9.000 → 6.000,00) |
| `marketplace.refund_share_ratio` | decimal | 0.50 | iade tavanının oranı | 0 < x < 1 |
| `marketplace.payout_queue_close_usdt` | decimal | 60000 | USDT / ağ | > 0 |
| `marketplace.payout_queue_reopen_ratio` | decimal | 0.90 | kapanma sınırının oranı | 0 < x < 1 |
| `marketplace.payout_wait_alarm_hours` | int | 72 | saat | 1–720 |
| `marketplace.tron.order_cap` | int | 0 | sipariş | ≥ 0; 0 = TRON'da sipariş yok. Değeri TRON açılmadan belirlenir |
| `marketplace.steam_inventory_reads_per_minute` | int | 4 | istek / dakika | 4–10 (öneriyle kaydedildi — ⚠; ölçüm 08 §11.2). Biri yalnız satıcı onayına ayrılır; yayın, teslim taraması ve arka plan birlikte en çok bir yer kullanır; kalanı satın almanındır. 4'ün altında yeni alıcının üç örnekli takas denetimi bir dakikaya sığmaz. Ölçüm daha düşük bir sınır gösterirse değer değil akış değiştirilir |
| `marketplace.background_inventory_reads_per_hour` | int | 12 | satıcı / saat | 0–120; 0 = kapalı (öneriyle kaydedildi — ⚠; ölçüm 08 §11.2) |
| `retention.marketplace_days` | int | 365 | gün | ≥ 30 (öneriyle kaydedildi — ⚠) |

- **Ortak kalan ayarlar:** `commission_rate`, `min_transaction_amount`, `max_transaction_amount`, `blockchain.tron.min_transaction_amount_usdt`, `wallet.payout_address_cooldown_hours`, `wallet.refund_address_cooldown_hours`, `payout_settlement_days`, `new_account_period_days`, `timeout_warning_ratio`, `dormant_account_*`, `outbound.*`, iade günlük tavanları. Pazar yeri bunların kopyasını açmaz.
- **`marketplace.payout_queue_close_usdt` elle girilen sabittir**, günlük paydan kendiliğinden hesaplanmaz (02 §24.7 "yönetici ayarı"). Ayar ekranı güncel (mutabakat günü + 3) × pay değerini yanında gösterir.
- Teknik değerler (iş sıklıkları, 15 saniyelik önbellek, 20 saniyelik okuma süresi, istek başına 10 saniyelik kesme, yayında 5 dakikalık envanter kaydı, `DETECTED` ödemenin 60 dakikalık üst süresi, eşik altı ödemenin 24 saatlik tartma aralığı, belirsiz gönderim alarmının 30 dakikası, 10 dakikalık olumsuz uygunluk ve takas örneği saklaması, teslim taramasının 10 dakikada 5 okuması, kişi başına 10 dakikada 6 okuma) ayar değil uygulama yapılandırmasıdır; `DeliveryPolling:*` ile aynı biçim.

**Redis:** geçemeyen "Satın al" denemesi sayacı ve bir saatlik engel (`skinora:market:failed-buy:{UserId}`, son denemeden 1 saat; T193), kişi başına Steam okuması sayacı (`skinora:market:steam-reads:{UserId}`, 10 dakika; T186), süren "Satın al" isteğinin işareti (`skinora:market:order-request:{UserId}:{ClientRequestId}`, 60 saniye; T193), okunan takas örnekleri (`skinora:market:trade-samples:{UserId}`, örnek başına 10 dakika) ve takas uygunluğunun sonucu (`skinora:market:trade-result:{UserId}`; olumsuz 10 dakika, üç örnekle temiz 24 saat; ikisi de yalnız pazar yerinin anahtarlarında, P2P okumaz), satıcının son envanter okuması (`skinora:market:seller-inventory:v2:{UserId}`, okumanın başından 5 dakika; hash: `at` okumanın başladığı an, `read` liste ve tam olup olmadığı, "gizli" ve "envanteri yok" sonucunda boş; daha eski okuma yazılmaz), liste önbelleği. Steam okuma anahtarları SteamID taşımaz (T186). Redis çökerse bunlar işlemez, sipariş kuralları işler: hepsi yalnız Steam ve veritabanı yükünü azaltır (05 §2.5). Aynı isteğin iki sipariş açmasını Redis değil §9.6'daki indeks önler.

### 9.8 Bildirim Tipleri

`NotificationType` tam sayı saklandığı için değerler **sona**, bugünkü son değer `ADMIN_PAYMENT_OUTCOME_UNKNOWN`'dan (T172t) sonra bu sırayla eklenir. Dört dilde şablon aynı görevde gelir (`NotificationTemplateParityTests`). **Geldi (T183).**

| Değer | Hedef | 03 §12.4 karşılığı |
|---|---|---|
| `MARKET_ORDER_RECEIVED` | Satıcı | Sipariş geldi |
| `MARKET_ORDER_APPROVAL_REMINDER` | Satıcı | Onay süresinin yarısı kaldı |
| `MARKET_LISTINGS_HIDDEN` | Satıcı | İlanların gizlendi + neden |
| `MARKET_LISTING_EXPIRING` | Satıcı | {n} ilanının süresi bitiyor |
| `MARKET_LISTING_IN_REVIEW` | Satıcı | İlanın incelemede |
| `MARKET_LISTING_APPROVED` | Satıcı | İlanın onaylandı |
| `MARKET_LISTING_REJECTED` | Satıcı | İlanın reddedildi + gerekçe |
| `MARKET_LISTING_REMOVED` | Satıcı | İlanın kaldırıldı + gerekçe |
| `MARKET_SELLER_REVIEW_APPROVED` | Satıcı | Satış incelemen tamamlandı, ilanların yeniden satışta |
| `MARKET_SELLER_REVIEW_REJECTED` | Satıcı | Satış incelemen tamamlandı, satışların onaylanmadı |
| `MARKET_PAYOUT_QUEUED` | Satıcı | Ödemen sırada bekliyor |
| `MARKET_ORDER_APPROVED` | Alıcı | Satıcı onayladı, öde |
| `MARKET_ORDER_CLOSED` | Alıcı | Siparişin kapandı + neden + sıradaki teklif |
| `ADMIN_MARKET_REVIEW_PENDING` | Yönetici | İnceleme bekleyen ilan / satıcı |
| `ADMIN_MARKET_CAPACITY_ALERT` | Yönetici | Kapasite alarmı |

`MARKET_ORDER_CLOSED`, `ACCOUNT_RESTRICTED` nedenini karşı tarafa taşımaz; genel metin kullanılır.

### 9.9 Yetkiler ve Denetim Kaydı

**Geldi (T182):** `VIEW_MARKET` (S32'yi görür) ve `MANAGE_MARKET` (inceleme sonucu, ilan kaldırma); 04 §8.8, 07 §9.11. Sipariş iptali `CANCEL_TRANSACTIONS`, hesap kararı `MANAGE_FLAGS`, ayarlar `MANAGE_SETTINGS` ister (04 §8.13).

**Geldi (T182):** yedi `AuditAction` değeri; listesi §2.19'da. Dördünü T192 yazar; ötekileri yazan kod henüz yoktur.

**Yazılan (T192):** `UserId` satıcı, `ActorId` yönetici, IP adresi dolu. Aynı karar tekrar gelirse ikinci kayıt yazılmaz.

| Kayıt | `EntityType` | `OldValue` | `NewValue` |
|---|---|---|---|
| `MARKETPLACE_LISTING_APPROVED`, `MARKETPLACE_LISTING_REJECTED` | `MarketplaceReview` | İncelemenin ve ilanın önceki durumu | İncelemenin ve ilanın yeni durumu, ilan ve varsa süren sipariş numarası, fiyat, Steam fiyatı, nedenler, not |
| `MARKETPLACE_LISTING_REMOVED` | `MarketplaceListing` | İlanın önceki durumu | İlanın yeni durumu, varsa süren sipariş numarası, fiyat, not |
| `MARKETPLACE_SELLER_REVIEW_DECIDED` | `MarketplaceReview` | Önceki durum ve önceki gerekçe: ret onaya çevrilince inceleme satırında yenisi durur | Yeni durum, incelemenin açıldığı andaki satış sayısı ve tutarı, not |

Ayar değişikliği bugünkü `SYSTEM_SETTING_CHANGED`, pazar yeri ödemesinin onayı bugünkü `OUTBOUND_TRANSFER_APPROVED` ile yazılır (`EntityType = Transaction`: o anda ödeme kaydı yoktur).

### 9.10 Hangi Sayı Nereden Okunur

| Sayı | Kaynak |
|---|---|
| Satıcının açık siparişi | `Transaction`: `MARKETPLACE`, `SELLER_CONFIRMED` + `PAYMENT_RECEIVED` |
| Alıcının açık siparişi | `AWAITING_SELLER` siparişleri + `SELLER_CONFIRMED` pazar yeri işlemleri |
| Alıcının günlük sınırı | Son 24 saatte **ve `BuyerBannedUntil`'den sonra** `BUYER_WITHDREW` / `BUYER_SIDE_BLOCK` ile kapanan siparişler (T194; alttaki satırda da) |
| Pazar yeri iptal limiti | Son 24 saatte `CANCELLED_BUYER` ya da ödeme alınmadan (`PaymentReceivedAt` boş) `CANCELLED_TIMEOUT` olan pazar yeri işlemleri, alıcı olarak |
| Yüksek hacim (pazar yeri kararı) | P2P işlemleri bugünkü tanımla (`CreatedAt` pencerede, ödenmemiş olan dahil) + `PaymentReceivedAt` penceredeki pazar yeri işlemleri; pencere başı dahil, tutar `TotalAmount` (T192) |
| Uyuyan hesap | P2P kararı `P2PCompletedTransactionCount`; pazar yeri kararı `CompletedTransactionCount` |
| **Ödeme payı** | `OutflowShareCountedAt` son 24 saatte olan ve gitmiş olabilecek satırların `Amount` toplamı + `PayoutReleasedAt` dolu, henüz sayılmamış ve şu an gönderilebilir (`Status = ITEM_DELIVERED`, `SettlementVerifiedAt` dolu, itirazsız, dondurulmamış, hedefi yaptırımsız, toplama ve ödeme kaydı `FAILED` değil) işlemler + aynı cüzdandan çıkmayı bekleyen, hedefi yaptırımsız ve kaydı `FAILED` olmayan pazar yeri iadeleri. Kesin gitmemiş `FAILED` satır yer tutmaz, belirsiz (gitmiş olabilecek) satır tutar. Yönetici onayı bekleyen ödeme sayılmaz; onaylanınca sıraya girer. Tanımların tamamı 05 §12.10 |
| Yönetici onayı bekleyen pazar yeri ödemesi | `ITEM_DELIVERED` pazar yeri işlemi: `SettlementVerifiedAt` dolu, `PayoutEligibleAt` geçmiş, `PayoutApprovedAt` ve `PayoutReleasedAt` boş, `outbound.auto_send_enabled` kapalı |
| İade payı | `DepositRefundCountedAt` son 24 saatte olan, `DepositRefundLimitReleasedAt` boş pazar yeri satırları |
| Ödenmiş ama gitmemiş toplam | `PAYMENT_RECEIVED` + `ITEM_DELIVERED` pazar yeri işlemlerinin satıcıya gidecek tutarı |
| TRON sipariş tavanı | TRON pazar yeri işlemleri: `SELLER_CONFIRMED` + adresi `POST_CANCEL_24H` olan iptaller (05 §12.10) |
| Tavanda bekleyen P2P ödemesi (S22, S32) | 05 §12.10 "Tavanda bekleyen" tanımı; sıcak cüzdandan çıkan P2P iadesi dahil, gönderim damgası dolu (belirsiz) satır hariç: `OutflowHeldAt`'i dolu satırlar **ve** onların arkasında kalan gönderilebilir P2P satırları (sorguyla). Ağ başına sayı, `Amount` toplamı, en eskisinin bekleme yaşı |
| Yer bekleyen pazar yeri iadesi (S32) | 05 §12.10'daki tek tanım: sıcak cüzdandan çıkacak, gönderilebilir, damgası boş, **yeri açılmamış** `PENDING` pazar yeri iadeleri; ücret tavanı ya da gaz yüzünden bekleyen girmez. Ağ başına sayı ve `Amount` toplamı; alarm en eskisinin bekleme yaşına bakar |
| Bekleyen P2P çıkışı | Gitmemiş P2P ödeme ve iade satırları; yönetici onayı bekleyen, ortak tavanda bekleyen ve belirsiz (gitmiş olabilecek) olan dahil. Dondurulmuş, itirazlı (yalnız ödeme), satıcı ödemesi gitmiş olabileceği için duran iade, hedefi yaptırımlı ve kesin gitmemiş hâlde `FAILED` olan hariç (05 §12.10) |

### 9.11 Saklama ve Anonimleştirme

| Kayıt | Süre |
|---|---|
| Dönüşen sipariş ve ilanı | Süresiz; `Transaction` ile birlikte arşivlenir (§8.8) |
| Dönüşmeyen sipariş; siparişi ve incelemesi kalmamış kapanmış ilan; `MarketplaceSellerFault` (önce olay, sonra sipariş, sonra ilan silinir) | `retention.marketplace_days` (365) (öneriyle kaydedildi — ⚠) |
| `ADMIN_REMOVED` ilan, `MarketplaceReview` | Süresiz: "daha önce kaldırıldı" kuralı bunlara bakar |
| Kapanan siparişin takas bağlantısı | Kapanışta boşaltılır. Yalnız teslim için gerekliydi; dönüşende `Transaction` kendi kopyasını taşır |

**Hesap silme (§6.2'ye eklenir; aynı veritabanı işlemi; T184 ile yapıldı):**

| Kayıt | İşlem |
|---|---|
| Açık ilanlar | `CLOSED / ACCOUNT_DELETED`; siparişi az önce bitmiş `RESERVED` ilan da (`ActiveOrderId` ve `PendingCloseReason` boşalır). İlana ait `PENDING` inceleme `WITHDRAWN` olur |
| Satıcının kendi `PENDING` incelemesi | `WITHDRAWN` olur, `ActiveSellerReviewId` boşalır (T192). Sonuçlanmış inceleme değişmez |
| Bütün ilanlar | `ItemCertificate` ve `ItemAssetId` saklanır: eşyanın kaydıdır, anonimleşen `User` satırına bağlı kalır |
| `MarketplaceAccount` | `PublicId` yeni rastgele değerle değişir (eski bağlantılar 404 olur), ölçüler sıfırlanır (iki örnek sayısı, ortalama onay süresi, teslim oranı, tamamlanan satış); yasak ve olay kayıtları kalır |
| Dönüşmeyen siparişler | `SellerPayoutAddress` / `BuyerRefundAddress` içinden silinen kişiye ait olan ve `BuyerTradeUrl` boşaltılır |
| Dönüşen siparişler | `BuyerTradeUrl` boşaltılır; adresler `Transaction` kuralına uyar (korunur) |
| `Transaction.TargetBuyerSteamId` | **Silinmez**; alıcının SteamID'si işlemde kalır. Bugün P2P'de de böyledir, ama orada yalnız SteamID ile davet edilen işlemde doludur; pazar yerinde her işlemde doludur. Kolonu boşaltmak var olan CHECK'i (`STEAM_ID` → dolu) bozar. Bu saklama hukuk metnine (02 §19) yazıldı (T208); değiştirilmek istenirse iki kanalda birlikte değiştirilir (öneriyle kaydedildi — ⚠) |

Tabloda olmayan kişisel alan yoktur: T184, sekiz tablonun bütün kolonlarında kişinin Steam kimliğini, adını, adreslerini, takas bağlantısını ve eski `PublicId`'sini arayarak sınar.

Hesap **kapatma** (deaktif) ilanı silmez: yayın koşulu `IsDeactivated`'a baktığı için ilanlar gizlenir (03 §13.19).

### 9.12 Geçiş (Migration) Sırası

Her adım tek başına yayınlanabilir ve pazar yeri kapalıyken davranış değiştirmez. **Ön koşul karşılandı:** T172t birleşti (PR #429); numaralar, `AuditAction` ve `NotificationType` sırası onun üstüne gelir.

| # | Migration | İçerik | Neden bu sırada |
|---|---|---|---|
| 1 | `MarketplaceChannel` — **geldi** (`T181_MarketplaceChannel`) | `Transaction.Channel`, `PaymentGraceEndsAt`, `DeliveryTimeoutMinutes`, `PayoutReleasedAt` + bu kolonların CHECK'i ve `(SellerId, Status)` indeksi (`PayoutApproved…` alanlarını anan kısım 4. adımda eklenir); `User.P2PCompletedTransactionCount` (= `CompletedTransactionCount`, bugün bütün işlemler P2P); aynı yayında P2P sayaçlarının `Channel` süzgeci | İlk pazar yeri işlemi doğmadan P2P sayaçları ayrılmış olmalı |
| 2 | `PaymentBlockTime` — **geldi** (`T181_PaymentBlockTime`) | `BlockchainTransaction.BlockTime`, `PaymentTimingDecision`, `RefundEvaluatedAt` (indeks ve CHECK'leriyle) ve webhook'un blok zamanını yazması. `PaymentOutcome` ve `RefundSourcePaymentId`'yi T176 açtı (`T176_PaymentOutcome`) | Kesinleşme payı bu değere bağlı; açılıştan önce gerçek ödemelerle doğrulanır |
| 3 | `MarketplaceCore` — **geldi** (`T182_MarketplaceCore`) | §9.3 tabloları (`MarketplaceNetworkState` seed'iyle), **var olan her kullanıcıya bir `MarketplaceAccount` satırı** (`PublicId` rastgele; `CompletedSaleCount` kullanıcının satıcı olduğu `COMPLETED` işlemlerin sayısı), `Notification.MarketplaceOrderId`, ayarlar, yetkiler, enum değerleri. Yeni kullanıcıda satırı açan kod aynı yayındadır | Ayar kapalı gelir. P2P'nin kilidi (05 §12.5) ancak satırlar yazıldıktan sonra devreye girer. Eski sürüm çalışırken kaydolan kullanıcının satırını kod ilk ihtiyaçta açar (05 §12.5) |
| 4 | `MarketplacePayoutShare` | `BlockchainTransaction.OutflowShareCountedAt`, `BlockchainTransaction.OutflowHeldAt` (CHECK ve indeksiyle), `Transaction.PayoutApproved…` alanları, 1. adımdaki CHECK'in bu alanlarla yenilenmesi, ödeme sırası indeksleri | Para yolu ayrı incelenir |
| — | Kod | Mutabakatın bütün adresleri kapsaması, kuyruk öncelikleri, P2P portları (05 §12.2) | Migration yok; açılıştan önce |

**Geri alma:** pazar yeri siparişi oluştuktan sonra 1. adımın `Down`'ı `Channel <> 'P2P'` satır varsa hata verip durur; satırı P2P'ye çevirmek süreleri ve sayaçları bozardı (T146'daki kalıp). T181: 2. adımın `Down`'ı da aynı koşulda, hiçbir şey silmeden durur: yalnız 2. adım geri alınırsa 1. adımın denetimi hiç çalışmaz, pazar yeri ödemelerinin blok zamanı ve yönetici kararları silinirdi. T182: 3. adımın `Down`'ı ilan, sipariş, inceleme, satıcı olayı ya da `MarketplaceOrderId`'si dolu bildirim varsa hiçbir şey silmeden durur (bu belge 3. adım için kural yazmıyordu; güvenli yön seçildi). Yalnız kullanıcı satırları varsa geri alınır: yeniden `Up`'ta satırlar baştan yazılır, `PublicId` değişir.

### 9.13 İzlenebilirlik

| Kaynak | Konu | Kayıt |
|---|---|---|
| 02 §24.1 | Kanal, sayaçların ayrılması | `Transaction.Channel`, `User.P2PCompletedTransactionCount` |
| 02 §24.2 | İlan, yayın koşulu, inceleme | `MarketplaceListing`, `MarketplaceListingNetwork`, `MarketplaceReview`, `MarketplaceAccount`, `MarketplaceProduct` |
| 02 §24.3 | Ürün, satıcı ölçüleri, gizlilik | `MarketplaceProduct`, `MarketplaceAccount` (`PublicId`, ölçüler) |
| 02 §24.4 | Sipariş, sabitlenen değerler, kapanışlar, kesinleşme payı, ödeme satırının sonucu | `MarketplaceOrder`, `Transaction.PaymentGraceEndsAt`, `BlockchainTransaction.BlockTime`, `PaymentTimingDecision`, `PaymentOutcome`, `RefundEvaluatedAt`, `RefundSourcePaymentId` |
| 02 §24.5 | Süreler | `MarketplaceOrder`, `Transaction.DeliveryTimeoutMinutes`, ayarlar |
| 02 §24.6 | Limitler, yasaklar | `MarketplaceSellerFault`, `MarketplaceAccount`, ayarlar |
| 02 §24.7 | Pay, sıra, onay, kapılar | `MarketplaceNetworkState`, `Transaction.PayoutReleasedAt`, `Transaction.PayoutApproved…`, `BlockchainTransaction.OutflowShareCountedAt`, `BlockchainTransaction.OutflowHeldAt` (P2P'nin beklemesi), `MarketplaceOrder.PayoutQueuedAt` |
| 02 §24.8 | Yönetim, bildirim, saklama | `MarketplaceReview`, `AuditAction`, `NotificationType`, §9.11 |

---

*Skinora — Data Model v6.30*
