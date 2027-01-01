# Skinora — Technical Architecture

**Versiyon: v3.98** | **Bağımlılıklar:** `01_PROJECT_VISION.md`, `02_PRODUCT_REQUIREMENTS.md`, `03_USER_FLOWS.md`, `04_UI_SPECS.md`, `10_MVP_SCOPE.md` | **Son güncelleme:** 2027-01-01 — T194: §12.3.2 kapanış, §12.6 yaptırım ve olay anında kapatma, §12.8 süre işi, §12.12 ölçüm kodda. · Değişiklik geçmişi: [DOC_CHANGELOG.md](DOC_CHANGELOG.md#05_technical_architecturemd)

> **v3.1 (T118):** §4.2 geçiş tablosuna `ACCEPTED | seller_cancel | CANCELLED_SELLER` satırı geri eklendi. Satır v2.0'da vardı, v3.0 yazımında sehven düştü; kod, `POST /transactions/:id/cancel` ucu ve 07 §7.7 iptal yetkisi tablosu bu geçişi kesintisiz uyguluyordu. Davranış değişikliği yoktur — 05 ↔ 07 tutarsızlığı kapatıldı. **Doğrulamada eklendi:** §4.2 admin-iptal notundaki emekli `TRADE_OFFER_SENT_TO_BUYER` adı `PAYMENT_RECEIVED` ile değiştirildi (tablonun zaten söylediği sınır; yalnız adlandırma düzeltmesi).

---

## 1. Genel Bakış

Bu doküman, Skinora platformunun teknik mimarisini, teknoloji seçimlerini ve altyapı kararlarını tanımlar. Tüm kararlar ürün gereksinimlerinden türetilmiştir ve hem MVP hem de uzun vadeli büyüme göz önünde bulundurularak alınmıştır.

### 1.1 Mimari Yaklaşım

**Modüler Monolith** — tüm iş mantığı tek bir deploy birimi içinde, ancak modüller arası sınırlar net olarak tanımlı.

| Özellik | Açıklama |
|---|---|
| Deploy birimi | Tek .NET uygulaması |
| Modül sınırları | Her iş alanı (Transaction, Payment, Steam, User, Notification) kendi modülü |
| Modüller arası iletişim | In-process — interface ve domain event'ler üzerinden |
| Veritabanı | Tek SQL Server instance, tek schema — modül bazlı schema ayrımı MVP'de uygulanmaz, büyüdüğünde değerlendirilir |

**Neden monolith?**
- MVP için düşük operasyonel yük
- Tek deploy, tek debug, tek monitoring noktası
- Modüler yapı sayesinde ileride microservice'e ayrıştırma mümkün

**Neden modüler?**
- İş alanları birbirine bağımlı olmadan gelişebilir
- Test izolasyonu sağlanır
- Sınırlar net olduğu için microservice geçişi doğal bir refactor olur

---

## 2. Teknoloji Stack'i

### 2.1 Özet

| Katman | Teknoloji | Gerekçe |
|---|---|---|
| Backend | .NET 9 (C#) + ASP.NET Core | Proje sahibinin deneyimi, review edebilirlik, güçlü ekosistem |
| Frontend | Next.js (React + TypeScript) | AI kod üretim kalitesi, SSR desteği, modern ekosistem |
| Veritabanı | SQL Server 2022 | .NET ile doğal uyum, ACID compliance, proje sahibinin deneyimi |
| Cache / Session | Redis 7 | Session, cache, rate limiting — sadece çökse tolere edilebilir roller |
| ORM | Entity Framework Core | .NET standardı, migration desteği, LINQ |
| Background Jobs | Hangfire (SQL Server storage) | Persistent job scheduling, .NET native, Redis bağımsız, dashboard |
| Real-time | SignalR | WebSocket abstraction, .NET native, Next.js client desteği |

### 2.2 Backend — .NET 9 (C#)

Ana iş mantığı, API katmanı, state machine, yetkilendirme ve tüm orchestration burada yaşar.

**Temel kütüphaneler:**

| Kütüphane | Amaç |
|---|---|
| ASP.NET Core Web API | REST API |
| Entity Framework Core | ORM + migrations |
| Stateless | Transaction state machine |
| Hangfire | Background job scheduling (timeout'lar, delayed job'lar) |
| SignalR | Real-time bildirimler (WebSocket) |
| FluentValidation | Input validation |
| Serilog | Structured logging |
| MediatR | In-process domain event dispatching (modüller arası) |

**API versioning:**

| Konu | Karar |
|---|---|
| Strateji | URL prefix — `/api/v1/` |
| Breaking change politikası | Yeni versiyon açılır, eski versiyon belirli süre desteklenir |
| Deprecation süreci | Eski versiyon sunset tarihi önceden duyurulur |

### 2.3 Frontend — Next.js

| Özellik | Karar |
|---|---|
| Framework | Next.js 14+ (App Router) |
| Dil | TypeScript |
| State management | Implementasyon aşamasında belirlenir — adaylar: React Context (basit state), Zustand (karmaşık state) |
| API iletişimi | REST (fetch veya axios) |
| Real-time | SignalR client (@microsoft/signalr) |
| Styling | Implementasyon aşamasında belirlenir — Tailwind CSS öncelikli aday |
| i18n | next-intl veya next-i18next — 4 dil desteği (EN, ZH, ES, TR) |

### 2.4 Veritabanı — SQL Server 2022

| Özellik | Karar |
|---|---|
| Hosting | Docker container (başlangıç), managed'a geçiş yolu açık |
| Backup | Otomatik, günlük, offsite. **Uygulandı (T164):** Express'te SQL Agent olmadığı için compose içindeki `skinora-db-backup` konteyneri zamanlar — tam yedek 24 saatte bir, log yedeği 15 dakikada bir (FULL kurtarma modeli, ana dönüş mümkün), 14 gün saklama, host klasörüne; makine dışı kopya haftalık, şifreli, elle, yalnız USB (sahip kararı 2026-10-22; DEPLOY_RUNBOOK §N) |
| Migration | EF Core migrations — CI/CD pipeline içinde otomatik |

**DB büyüme stratejisi:**

| Konu | Karar |
|---|---|
| Partitioning | `CreatedAt` bazlı — 10M+ satırdan sonra devreye girer |
| Arşivleme | 6 ay sonra eski kayıtlar arşiv tablolarına taşınır. Arşivleme operasyonu: her transaction archive set'i tek DB transaction içinde taşınır (copy + delete). Taşıma sırası: child'lar önce, Transaction en son. Arşiv tabloları FK constraint'siz, read-only. Idempotent retry: `INSERT ... WHERE NOT EXISTS` (06 §8.8) |
| Filtered index | Aktif işlemler için (sadece `Status NOT IN (COMPLETED, CANCELLED_*)`) |
| Connection pooling | EF Core default pool + max ayarı |
| Read replica | Gerektiğinde — MVP'de tek instance yeterli |

### 2.5 Cache / Session — Redis 7

Redis sadece **çökse de sistem durmaması gereken** rolleri üstlenir:

| Rol | Kullanım | Redis çökerse |
|---|---|---|
| Session store | Refresh token cache (source of truth: DB) | Redis çökerse refresh token DB'den okunur, performans düşer ama oturum korunur |
| Cache | Sık sorgulanan veriler (kullanıcı profili, envanter cache) | Sorgular DB'ye düşer, yavaşlar ama çalışır |
| Rate limiting | Endpoint bazlı istek sınırlandırma | Geçici olarak limitler kalkar, kısa kesinti tolere edilir |

**Kritik roller Redis'te değil, SQL Server'da:**

| Rol | Nerede | Gerekçe |
|---|---|---|
| Background jobs (Hangfire) | SQL Server | Job'lar transaction ile yazılır, uygulama restart'ında kaybolmaz |
| Event dispatching (Outbox) | SQL Server | Outbox tablosu + Hangfire polling — broker katmanına gerek yok |

**Resilience stratejisi:**

| Aşama | Strateji |
|---|---|
| MVP / Development | Standalone Redis — tek instance |
| Production | Redis Sentinel (minimum 3 node) — otomatik failover |
| Büyüdüğünde | Redis Cluster — horizontal scaling gerekirse |

**SignalR scaling notu:**

| Aşama | Karar |
|---|---|
| MVP (tek instance) | Redis backplane gerekmez — tüm WebSocket bağlantıları aynı process'te |
| Horizontal scale | SignalR Redis backplane eklenir — instance'lar arası mesaj senkronizasyonu |

---

## 3. Servis Mimarisi

Skinora dört ayrı uygulama runtime'ından oluşur. Bunlar Docker Compose içinde ayrı container'lar olarak çalışır:

```
┌─────────────────────────────────────────────────────────┐
│                    Nginx (Reverse Proxy)                 │
│                    Port 80/443 (SSL)                     │
└─────────┬──────────────────────┬────────────────────────┘
          │                      │
          ▼                      ▼
┌─────────────────┐    ┌─────────────────┐
│  .NET Backend   │    │ Next.js Frontend │
│  Port 5000      │    │ Port 3000        │
│                 │    │                  │
│ - REST API      │    │ - SSR/CSR pages  │
│ - State Machine │    │ - SignalR client │
│ - Auth          │    │ - i18n           │
│ - Hangfire      │    └─────────────────┘
│ - SignalR       │
└────┬───────┬────┘
     │       │
     │       │  HTTP/Webhook
     ▼       ▼
┌─────────┐ ┌──────────────┐
│ Steam   │ │  Blockchain  │
│ Sidecar │ │  Service     │
│ Node.js │ │  Node.js     │
│ Port    │ │  Port 5200   │
│ 5100    │ │              │
│         │ │ - TronWeb    │
│ - Trade │ │ - HD Wallet  │
│   Offer │ │ - Monitoring │
│ - Bot   │ │ - Transfer   │
│   Mgmt  │ │              │
└─────────┘ └──────────────┘
     │              │
     ▼              ▼
┌─────────┐  ┌───────────┐
│ Steam   │  │ Tron      │
│ API     │  │ Blockchain│
└─────────┘  └───────────┘

     F8 hedefi: Blockchain Service ağ başına ikiye ayrılır —
     TRON servisi (bugünkü, port 5200) + Ethereum servisi
     (ayrı konteyner, ayrı tohum; §3.3a)

     Paylaşılan Altyapı:
┌─────────────┐  ┌─────────────┐
│ SQL Server  │  │   Redis     │
│ Port 1433   │  │   Port 6379 │
└─────────────┘  └─────────────┘
```

### 3.1 .NET Backend (Ana Uygulama)

Tüm iş mantığının merkezi. API katmanı, state machine, yetkilendirme, job scheduling ve event orchestration burada.

**Modüller:**

| Modül | Sorumluluk |
|---|---|
| Transaction | İşlem yaşam döngüsü, state machine, iş kuralları |
| Payment | Blockchain servisi ile iletişim, ödeme doğrulama, iade |
| Steam | Steam sidecar ile iletişim, trade offer orchestration |
| User | Profil, cüzdan adresi, itibar skoru |
| Auth | Steam OpenID, JWT, refresh token, policy-based authz, ToS kabul kaydı (03 §2.1) |
| Notification | Event → bildirim dönüşümü, kanal dispatching |
| Admin | Admin paneli API, rol/yetki yönetimi, flag yönetimi |
| Dispute | İtiraz yönetimi, otomatik doğrulama, admin eskalasyonu |
| Fraud | Piyasa fiyat kontrolü, anomali tespiti, flag'leme |
| Marketplace *(hedef — §12, kodda yok)* | İlan, ürün listesi, satıcı onayına kadar sipariş, pazar yeri limitleri, ödeme sırası |

### 3.2 Node.js Steam Sidecar

Steam ile tüm etkileşimi yönetir. .NET backend ile HTTP üzerinden haberleşir.

**v3.0 (P2P) — sidecar salt okunur bir Steam proxy'sidir.** Platform trade offer göndermez ve item emanete almaz (02 §2.1); sidecar'ın işi Steam'i okumak ve sonucu backend'e döndürmektir. Okumaların çoğu Steam'in herkese açık uçlarındandır, kimlik bilgisi gerektirmez. **Tek istisna (T172g):** takas korumalı item'lar alıcının açık envanterinde görünmez (bağlam 16), yalnız teklif ekranının "karşı tarafın envanteri" ucunda görünür; bu uç oturum ister. Sidecar bu yüzden takasla ilgisiz **tek bir platform Steam hesabının yalnız okuma yapan oturumunu** taşır.

| Bileşen | Kaynak | Görev |
|---|---|---|
| Envanter okuma | Steam Community inventory ucu (anonim) | Satıcının satılabilir item'larını listelemek; teslimat doğrulamasında satıcının envanterini okumak |
| Teklif listesi okuma (T172g) | `steamcommunity.com/tradeoffer/new/partnerinventory/` (platform oturumuyla, alıcının takas bağlantısındaki belirteçle) | Alıcının bağlam 16 (takas korumalı) ve 2 (açık) item'larını, sertifikalarıyla birlikte okumak — teslim kanıtı ve mutabakat girdisi (08 §2.4.1). Teklif **oluşturulmaz, gönderilmez** |
| Trade hold sorgusu | Steam Web API — `IEconService/GetTradeHoldDurations` | Kullanıcının Mobile Authenticator'ının aktif olup olmadığını belirlemek (02 §9.1) |
| Platform oturumu (T172g) | `steam-session` (`WebBrowser` yenileme belirteci → `getWebCookies()`) | Web çerezlerini (`sessionid`, `steamLoginSecure`) belirteçten almak ve süresi dolmadan yenilemek; parola ve mobil doğrulayıcı sırrı **hiç saklanmaz**, ilk giriş bir kerelik araçla (DEPLOY_RUNBOOK §Q.2) |
| Rate limiting | Custom kuyruk | Steam'in uç bazlı limitlerine uymak — Web API, anonim Community ve platform hesabı uçları **ayrı** kuyruklara sahiptir; Community envanter ucu belirgin biçimde daha sıkı limitlidir, oturumlu istekler anonimden de sıkıdır (08 §2.6) |
| Önbellek | Redis | Listeleme amaçlı envanter okumaları önbelleklenir. **Teslimat doğrulaması önbelleği atlar** — bayat veri haksız iadeye yol açar (02 §9.2). Teklif listesi okuması hiç önbelleklenmez |

**Kaldırılan sorumluluklar (v3.0):** trade offer gönderimi ve takibi, bot hesaplarının oturum/cookie yönetimi, 2FA onay kodu üretimi, mobil trade onayı, bot havuzu, bot seçimi, bot sağlık kontrolü, failover ve mid-trade recovery. T172g'deki platform oturumu bunların hiçbirini geri getirmez: tek hesap, tek iş (okuma), item tutmaz.

> **Güvenlik ve operasyon kazancı:** Sidecar hesap parolası, `sharedSecret` ya da `identitySecret` taşımaz; platform hesabından elinde yalnız yenileme belirteci (Docker secret, §3.5) ve ondan alınan bellekteki web çerezleri vardır. Botta mahsur kalan item ve bot havuzu tükenmesi gibi olay sınıfları ortadan kalkmıştır. Kalan risk platform hesabının kendisidir; oturumla yazma yapılamadığı **testle** gösterilir: oturumlu HTTP istemcisi yalnız `GET` + yol `/tradeoffer/new/partnerinventory/` izin listesiyle sarılıdır (başka yöntem/yol programlama hatası), kaynak kodda teklif gönderme ucu, `steam-tradeoffer-manager`, `steam-totp` ve `setCookies(` geçmez, `steamcommunity` örneğine oturum verilmez (`sidecar-steam/src/platform/noOfferSending.test.ts`, `PlatformHttpClient.test.ts`). Oturum düşerse yalnız alıcı tarafı körleşir: `/health` kontrolü `steam-platform-session` en çok `degraded` olur, asla `unhealthy` — `unhealthy` backend'e Steam kesintisi gibi görünür ve tüm zaman aşımlarını dondururdu.

**İletişim modeli:**

| Yön | Protokol | Örnek |
|---|---|---|
| .NET → Sidecar | HTTP REST | "Bu Steam ID'nin envanterini oku (önbelleksiz)", "Bu kullanıcının trade hold süresi nedir?", "Bu alıcının teklif listesini bu belirteçle oku" (`GET /api/partner-inventory/:steamId?token=`, T172g) |
| Sidecar → .NET | — | **Yok.** Platform trade'in tarafı olmadığı için Steam'den push edilecek bir olay yoktur; tüm etkileşim istek/yanıt biçimindedir |

> **Asset lineage:** Platform iki asset referansı tutar: `ItemAssetId` (satıcının envanterindeki orijinal) ve teslimat doğrulandığında alıcıda tespit edilen asset. Trade sonrası Steam yeni asset ID atadığı için alıcı tarafında **asset ID ile eşleştirme yapılamaz** — eşleştirme T172g öncesi item sınıfı üzerinden, referans anlık görüntüye göre sayı farkıyla yapılırdı; T172g ile eşya **izi** (defindex + paintindex + aşınma bitleri + desen) üzerinden alıcının teklif listesinde yapılır (§4.4a; itemid her takasta değiştiği için izde yoktur) (02 §9.2, 06 §8.4). `EscrowBotAssetId` kavramı kaldırılmıştır.

### 3.3 Node.js Blockchain Servisi

Bugünkü servis Tron blockchain (TRC-20) ile tüm etkileşimi yönetir. **F8 hedefinde her ağın ayrı bir servisi vardır** (11 §F8 K7): TRON servisi (bu bölüm) ve Ethereum servisi (kendi konteyneri, kendi tohumu — 08 §3.7). İki servisin iş kuralları bu bölümdeki kurallardır; zincire özgü ayrıntı 08 §3 (TRON) ve 08 §3.7'dedir (Ethereum). Ödeme token'ı yalnız USDT'dir (K2).

| Bileşen | Kütüphane/Yaklaşım | Görev |
|---|---|---|
| Adres üretimi | TronWeb + HD Wallet (Ethereum: `ethers` + HD Wallet) | Her işlem için, seçilen ağda benzersiz ödeme adresi |
| Blockchain monitoring | TronWeb + TronGrid API (Ethereum: JSON-RPC birincil + yedek, `eth_getLogs`) | Gelen transferleri izle, doğrula |
| Ödeme gönderimi | TronWeb (Ethereum: `ethers`, yakıt cüzdanı) | Satıcıya ödeme, alıcıya iade — ödemenin geldiği ağdan |
| Key management | HD Wallet (BIP-44) | **Ağ başına bir** master key'den sınırsız alt adres türetimi. TRON `m/44'/195'/0'/0/{i}`, Ethereum `m/44'/60'/0'/0/{i}` ayrı tohumdan (K7); ikisi de BIP-32 kök düğümünden (derinlik 0) türer — T143 öncesi TRON kodu `m/44'/60'/0'/0/0` düğümünün altına türetiyordu (08 §3.2) |

> **Finansal hesaplama:** `MidpointRounding.ToZero` (truncation), depolama ölçeği 6, payment validation tolerance yok — gelen tutar ExpectedAmount ile tam eşleşmeli (06 §8.3, 09 §14.3). Komisyon kuruşa aşağı kesilir, dolayısıyla alıcının ödeyeceği toplam her zaman 2 ondalıklıdır ve gösterilen tutar beklenen tutarın kendisidir (T144, 02 §5). HD Wallet: `HdWalletIndex` UNIQUE — monoton artan allocator, arşivleme sonrası da reuse edilmez (06 §3.7; `(Network, HdWalletIndex)` — her ağ ayrı sayar; T145'te yapıldı).

**İletişim modeli:**

| Yön | Protokol | Örnek |
|---|---|---|
| .NET → Blockchain | HTTP REST | "Bu işlem için ödeme adresi üret" |
| Blockchain → .NET | Webhook callback | "Ödeme doğrulandı: 100 USDT alındı" |

**Ödeme doğrulama parametreleri:**

| Parametre | Değer | Gerekçe |
|---|---|---|
| Minimum onay sayısı | **TRON: 20 blok** (~60 saniye) | Tron'da 19 SR (Super Representative) onayı sonrası blok finalize olur. 20 blok güvenli eşik |
| Kabul kuralı — Ethereum (F8 hedefi) | Blok **`finalized`** (~15 dk); kısa yol yok (11 §F8 K5) | Kesinleşmiş blokta görülen transfer reorg ile geri alınamaz. Ağ başına onay politikası **uygulandı (T148)**: backend kesinleşmeyi ağın politikasından okur (`BlockchainNetworkPolicy` — TRON 20 blok, Ethereum yalnız `finalized: true`); TRON'un 20 blok sabiti Ethereum'a uygulanmaz |
| Ödeme durumu | `pending` → `confirmed` | 20 blok onayına kadar "pending", sonrasında "confirmed" ve state geçişi tetiklenir |
| Polling aralığı — ödeme beklenirken (`SELLER_CONFIRMED`) | 3 saniye | Ödemenin görülme gecikmesi kullanıcıya doğrudan yansır; bu aşama en çok ödeme timeout'u kadar sürer (15–60 dk) |
| Polling aralığı — ödeme onaylandıktan sonra, sweep'e kadar (`PAYMENT_RECEIVED`, `ITEM_DELIVERED`) | 15 dakika (sidecar `PAYMENT_HOLDING_POLLING_INTERVAL_MS`) | Adres bu aşamada yalnız geç gelen ikinci ödemeyi ya da fazla ödemeyi yakalamak için izlenir ve ~8 gün açık kalır (08 §3.4). Tek 3 sn'lik kadansla adres başına günde 2 × 28.800 = 57.600 TronGrid isteği harcanıyordu; ~100.000/gün'lük ücretsiz plan aynı anda ~2 işlem taşıyordu, yani eski "rate limit'lere uygun" gerekçesi yalnız ödeme aşaması için doğruydu. 15 dk'da adres başına günde 192 istek (proje sahibi kararı 2026-10-02, `T139-ActiveMonitorQuotaAlarm`) |

**Gecikmeli ödeme izleme (iptal sonrası):**

İşlem timeout veya iptal ile sonlandığında, ödeme adresi kademeli olarak izlenmeye devam eder:

| Süre | Polling aralığı | Gerekçe |
|---|---|---|
| İlk 24 saat | 30 saniye | Büyük çoğunluk bu sürede gelir, hızlı iade önemli |
| 1-7 gün | 5 dakika | Olasılık düşük ama hala makul |
| 7-30 gün | 1 saat | Çok nadir, ama kullanıcı parasını kaybetmemeli |
| 30 gün sonra | İzleme durdurulur | Admin alert — olağandışı durumlar manuel ele alınır |

**Yeniden kurma (T178):** kayıtlar ağ servisinin belleğindedir; `EnsurePostCancelMonitorJob` 30 günlük pencerede olan her adresi dakikada bir yeniden kaydeder (08 §3.4). Servis tek başına yeniden başlasa da izleme en geç bir dakikada döner.

| Konu | Karar |
|---|---|
| İade hedefi | Alıcının işlem kabul ederken **o ağ için** belirlediği iade adresine otomatik iade (02 §12.2). Bu kural F8'de bütün reddedilen ödeme iadelerine genişledi (11 §F8 K9 — T110-K1'in "paranın geldiği adrese" kuralı tersine döndü; 08 §3.4). **Uygulandı (T147):** gecikmeli ödeme dahil bütün reddedilen ödeme iadeleri `Transaction.BuyerRefundAddress`'e gider; adres yoksa iade gönderilmez, admin uyarılır |
| İade gas fee | İade tutarından düşülür (02 bölüm 4.6 ile tutarlı). **Tutar = platformun o iade için zincir harcamasının tamamı** (T169a, proje sahibi kararı 2026-10-21 — ⚠ PARA): servislerin `estimate-fee` ucu gönderimin adımlarını izler — TRON'da açılış + yakma takviyesi (%10 paylı, transferin tamamı için, depozit bakiyesi düşülür) + takviyenin bandı, Ethereum'da yakıt (eksik kadar) + yakıtın ücreti (08 §3.1a "İadenin tam maliyeti"). Reddedilen ödeme iadeleri dahil — eksik tutar, fazla tutarın fazlası, çoklu transfer, yanlış token, gecikmeli ödeme — her iki ağda (proje sahibi kararı 2026-10-20 — ⚠ PARA; 02 §4.4 notu). **Uygulandı (T159a):** `AmountValidationService` iade satırına net tutarı (`gelen − gas`) yazar ve düşülen tahmini `GasFee`'de saklar; tahmin `BUYER_REFUND` ile aynı çözücüden (depozit → iade adresi, gönderilecek token) gelir. Servisler (TRON, Ethereum) backend'in tutarını olduğu gibi gönderir. **Kesintinin akıbeti (T160c, proje sahibi kararı 2026-10-21 "kalıntı toplansın"):** zincir ücretini platform öder (TRON: sıcak cüzdanın TRX'i, Ethereum: yakıt cüzdanının ETH'si); depozitten çıkan iadede kesilen tutar depozitte token olarak kalır ve sıcak cüzdana taşınır — aşağıdaki "Sweep mekanizması" satırı **Muhasebe (T160c düzeltme turu, ⚠ PARA):** AD38'deki gider platformun gerçek zincir harcaması (`BlockchainTransaction.PlatformNetworkCost`, yalnız transferin kendi makbuz ücreti değil): TRON'da sıcak cüzdanın depozite gönderdiği TRX (hesap açma 1 SUN, yakma / Bandwidth takviyesi, sabit yedek) + bu gönderimlerin yaktığı ücret (hesap açmada hesap oluşturma ücreti); Ethereum'da depozite gönderilen yakıt ETH'si + yakıt işleminin kendi ücreti (sıcak cüzdandan iade: kendi makbuz ücreti). Depozit transferinin kendi ücreti bu yakıttan / TRX'ten ödendiği için üstüne eklenmez; yakılmayan kısım depozitte kalır ve toplanmaz (T153), yani giderdir; servisler bunu bildirir (TRON sweep / iade cevabında `platformSpendSun`, Ethereum kesin durum cevabında `platformSpendWei`, ikisinde de durum cevabında `nativePriceUsdt`), backend `BlockchainTransaction.PlatformNetworkCost` ve onay anı fiyatıyla `PlatformNetworkCostUsdt` yazar (06 §3.8, 07 §9.33). Zararına toplama yapılmaz (proje sahibi kararı 2026-10-21) |
| Minimum iade eşiği | Gas fee iadenin büyük kısmını yutuyorsa (iade < 2× gas fee) → iade yapılmaz, admin alert |
| Yanlış token | İzleme deposit adresine gelen tüm token transferlerini (TRON: TRC-20, Ethereum: ERC-20) takip eder. Sadece beklenen token (USDT) ödeme onayını tetikler. İzin listesindeki yanlış token (USDC) gelirse → otomatik iade denemesi (gas fee düşülerek — T159a), başarısızsa admin alert. Desteklenmeyen token/kontrat → otomatik iade garanti edilemez, admin review (02 §4.4). Ethereum'da depozite yerel ETH gelirse admin alarmı (öneriyle kaydedildi — ⚠) (08 §3.7.4) |
| Admin konfigürasyonu | İzleme süreleri ve polling aralıkları admin tarafından değiştirilebilir |
| 30 gün sonra gelen ödeme | Kullanıcı destek ile iletişime geçer → admin manuel iade başlatır |

**Ödeme tutar doğrulama:**

| Senaryo | Davranış |
|---|---|
| Eksik tutar | Platform kabul etmez, gelen tutar alıcıya iade edilir (gas fee düşülerek). Timeout süresi devam eder — alıcı süre dolmadan doğru tutarı gönderebilir (02 §4.4) |
| Fazla tutar | Platform doğru tutarı kabul eder, fazla kısmı alıcıya iade eder (gas fee düşülerek). İşlem normal akışla devam eder (02 §4.4) |
| Yanlış token (izin listesindeki token) | Platform kabul etmez, alıcının iade adresine otomatik iade edilir (gas fee düşülerek; 02 §4.4, K9) |
| Desteklenmeyen token/kontrat | Platform bu varlığı işleyemez — otomatik iade garanti edilemez, manuel incelemeye (admin review) düşer (02 §4.4) |

**Satıcıya ödeme gönderimi:**

| Konu | Karar |
|---|---|
| Zamanlama | Item teslimi doğrulandıktan sonra (ITEM_DELIVERED → COMPLETED geçişi) |
| Gas fee koruma eşiği | **TRON:** satıcıya gönderim gas fee'si komisyonun admin tarafından belirlenen eşiğini (%10 varsayılan) aşarsa, aşan kısım satıcının alacağından düşülür (02 §4.7; 11 §F8 K8). **Ethereum (F8 hedefi):** gas fee'yi platform bir tavana kadar üstlenir, satıcıdan düşülmez; tavanın üstünde payout bekler ve alarm verir (öneriyle kaydedildi — ⚠) (08 §3.7.7) |
| Retry stratejisi | Gönderim başarısız olursa exponential backoff ile otomatik yeniden denenir (3 deneme: 1dk, 5dk, 15dk). Tüm denemeler başarısızsa admin'e critical alert gider, işlem COMPLETED'a geçmez — ödeme başarılı olana kadar bekler. **TRON istisnası (T172t, ⚠ PARA, proje sahibi kararı 2026-12-27; `SingleAttemptSends`):** TRON servisi satır kimliğini hatırlamaz, her deneme yeni bir işlem imzalar. Bu yüzden platformdan çıkan satır (`SELLER_PAYOUT` ve bütün `*_REFUND` türleri) yalnız **imzalanmadığı kesinse** yeniden denenir: servise bağlantı hiç kurulamadı, servis `deferred` dedi ya da kod imzadan önceki kodlar listesinde (08 §3.3b). Öteki her sonuçta (zaman aşımı, yarıda kopan bağlantı, bilinmeyen kod, çökme) satır hemen `FAILED` olur: hash boş, `DispatchStartedAt` dolu, admin'e critical alert (`TransferDispatchFailedEvent.OutcomeUnknown` → ayrı bildirim `ADMIN_PAYMENT_OUTCOME_UNKNOWN`: "para gitmiş olabilir, önce zincire bakın"); zincire elle bakılır (DEPLOY_RUNBOOK §M.5). Sweep ve iade ücreti toplaması eskisi gibi yeniden denenir (para platformda kalır). **Kesinti istisnası:** sağlık probu ağı kesintide işaretlediyse o ağın giden satırları `PENDING` bekler; deneme hakkı harcanmaz, `FAILED` olmaz, satır başına alarm yok — yerine tek kritik bileşen alarmı (§3.3a) |

**Güvenlik katmanları:**

| Katman | Uygulama |
|---|---|
| Master key saklama | **Bugün (T163): Docker secret dosyası** — tohum ve sıcak/yakıt anahtarları host'ta `secrets/*.txt`, compose `secrets:` ile yalnız kendi ağının servisine `/run/secrets/` altına bağlanır; düz ortam değişkeni değildir (`docker inspect` göstermez). TRON servisi `NODE_ENV` `development`/`test` dışındayken imza sırrını env'de bulursa **açılmaz**; Ethereum servisi yalnız dosyadan okur. **İki ayrı tohum** (TRON, Ethereum — K7); her biri yalnız kendi servisinin konteynerine girer. **Çevrimdışı yedek:** GnuPG AES-256 şifreli arşiv (iki USB) + tohumların kağıt kopyası, adres türetmeyle doğrulanan geri yükleme provası (DEPLOY_RUNBOOK §L, öneriyle kaydedildi — ⚠). Host'taki dosyanın koruması host erişimi ve disk şifrelemesidir. **Yükseltme tetiği (proje sahibi kararı 2026-09-17):** depozitlerde bekleyen para sahibin belirleyeceği eşiği geçince (T169 "KMS/HSM eşiği") imza KMS/HSM'e taşınır — bulut KMS'leri HD türetme yapmadığı için bu, depozit başına ayrı anahtar ve imza yolunun yeniden yazımıdır |
| Signing izolasyonu | İmza yalnız ağın kendi servisinde yapılır; backend ve diğer konteynerler imza materyalini görmez. **Bugünkü gerçek (T163):** tohum ve sıcak/yakıt anahtarı servis açılışında secret dosyasından **bir kez** okunur ve süreç boyunca bellekte kalır; tohumun BIP-32 kök düğümü de önbellekte tutulur. Depozit anahtarı her imzada kökten yeniden türetilir ve saklanmaz; log, hata mesajı, `/health` ve API cevapları sır taşımaz (testle). "Yalnız imza anında okunur, sonra bellekten temizlenir" hedefi KMS/HSM tetiğine bağlıdır (yukarıda) |
| Hot wallet limiti | Operasyonel miktarda fon tutulur, fazlası cold wallet'a. Limit (`hot_wallet_limit`) admin tarafından belirlenir; ödeme sweep'ini beklediği için sıcak cüzdanda biriken şey **komisyondur**, limit ona göre küçük tutulur (owner kararı 2026-09-17: limit aşılınca admin elle aktarır, otomasyon yok). Hedef adres sabittir (yukarıdaki "Platform adresleri"), yani aktarım düğmesi parayı ancak soğuk cüzdana gönderebilir |
| Transfer limitleri | **İmzalayan serviste, ortam değişkeninde, fail-closed** (owner kararı 2026-09-17; F8'de her ağın servisi kendi tavanlarını taşır — 08 §3.7.6). (1) Tek gönderim tavanı `MAX_SINGLE_TRANSFER_USDT` — payout ve iadeye uygulanır, basamak kayması gibi hesap hatalarını geçirmez. (2) Sıcak cüzdanın son 24 saatlik çıkış toplamı için tavan `MAX_DAILY_OUTFLOW_USDT` — toplam zincirden okunur (TronGrid trc20 geçmişi, `only_from`), yani sidecar yeniden başlayınca sayaç sıfırlanmaz; ele geçirilmiş bir backend cüzdanı küçük adımlarla boşaltamaz. Soğuk cüzdana konsolidasyon **iki tavanın da dışındadır** — hedefi sabitlenmiştir, para platformdan çıkmaz. Tavan aşılırsa gönderim kalıcı reddedilir (400 → FAILED + alert); geçmiş okunamazsa geçici hata (502 → retry). **Hedef (kodda yok; proje sahibi kararı, 2026-12-27; görev T203):** (2)'yi aşan satıcı ödemesi iki kanalda da `FAILED` olmaz, `PENDING` bekler (§12.10); servisin reddi ve tavanın değeri değişmez. Ayar yoksa **transfer yapılmaz** (08 §3.3). (3) **T172b — depozitten iade 24 saatlik tavanı** `DEPOSIT_REFUND_DAILY_LIMIT_USDT` / `ETHEREUM_DEPOSIT_REFUND_DAILY_LIMIT_USDT` (proje sahibi kararı 2026-10-23; varsayılan değer 100): iade parayı sıcak cüzdandan değil depozitten çıkardığı için (2) onu görmüyordu. Servis, depozit anahtarıyla imzaladığı ve hedefi sabit olmayan gönderimlerin (iki ağda da depozitten çıkan iadeler; sweep sonrası alıcı iadesi sıcak cüzdandan çıkar ve (2)'ye sayılır — TRON'da T220'den beri) son 24 saatlik toplamını kendisi tutar — TRON'da kendi volume'ündeki defter dosyasında, Ethereum'da işlem günlüğünde; ikisi de yayından önce diske yazılır, yeniden başlatma sıfırlamaz; eşzamanlı iki iade tavanı birlikte aşamaz. Aşan, ayarı boş/bozuk ya da defteri okunamayan iade **reddedilmez, bekler** (503 `deferred` → backend satırı `PENDING` tutar, deneme hakkı harcanmaz, `FAILED` olmaz; alarm `*-deposit-refund-limit-refused`). Backend'deki eşi T169a'dır; bu katman ele geçirilmiş ya da hatalı backend'e karşıdır (08 §3.3a). Tavanın üstü yalnız operatörün sunucuda komutla yazdığı tek seferlik izinle (iade kimliği + alıcı + tam tutar + ≤ 24 sa, tek kullanım; HTTP ucu yok — proje sahibi kararı 2026-10-23, modal) |
| Depozitten iade günlük tavanı | **Backend gönderim işinde** (T169a — proje sahibi kararı 2026-10-21, ⚠ PARA). Servislerin günlük tavanı yalnız sıcak cüzdanı ölçer; depozitten çıkan iadeler `OutgoingTransferDispatchJob`'da ağ başına kayan 24 saatlik tavanla (`blockchain.*.deposit_refund_daily_limit_usdt`, 100) tartılır: aşan iade `PENDING` bekler (deneme hakkı harcanmaz), alarm verir, pencere açılınca ya da admin AD42 ile gider. Admin'in ödeme onayı (T169 kapısı) tavanı aşma izni **sayılmaz**; ayrı serbest bırakma AD42 kalır (proje sahibi kararı 2026-10-23, modal). Tartı ve damga ağın `DepositRefundLimitLocks` satır kilidi altında, yayından önce commit edilir (08 §3.3c). Ele geçirilmiş ya da hatalı backend'e karşı ikinci katman imza servislerindedir (T172b — "Transfer limitleri" (3)); AD42 serbest bırakması imza servisinin tavanını kaldırmaz, onun için sunucuda tek seferlik izin gerekir |
| Yaptırımlı hedef adres | **Backend gönderim işinde, iki kez** (T177, ⚠ GÜVENLİK ⚠ PARA; kural tek yerde: `SanctionedDestinations`). `SELLER_PAYOUT` ve alıcıya giden **bütün** iade türleri (`DepositRefundDailyLimit.RefundTypes`) için: (1) aday seçilirken — hedefi listede olan satır partide yer tutmaz; (2) damgadan hemen önce, işlemin satır kilidi altında — aşağıdaki dışlama ile aynı kilit ve aynı veritabanı işlemi. `BUYER_REFUND` dışındaki iadeler de bu kilidi alır (`ClaimOtherRefundAsync`); ödeme / iade dışlaması onlara yine uygulanmaz. Karşılaştırma ağ + saklanan adres biçimi, harfi harfine. Eşleşen satır `PENDING` kalır, `RetryCount` artmaz, imza servisine gidilmez; adres listeden çıkınca (AD24) sonraki turda kendiliğinden aday olur. **Başka adrese yönlendirme yolu yoktur.** Yönetici onayı ve AD42 bu denetimi geçersiz kılmaz. Alarm: `skinora_backend_outbound_sanctioned_destination{network,type,row}` → `outbound-destination-sanctioned`, satır başına bir. Sweep ve iade ücreti toplaması platformun kendi adreslerine gittiği için kapsam dışıdır |
| Ödeme / iade dışlaması | **Backend gönderim işinde, yayından hemen önce** (T172t, ⚠ PARA; kural tek yerde: `PayoutRefundExclusivity`). `SELLER_PAYOUT` ve `BUYER_REFUND` için iş, işlemin (`Transactions`) satır kilidini alır, durumu kilit altında yeniden okur, `BlockchainTransaction.DispatchStartedAt` damgasını yazıp **commit eder**, imza servisine ancak sonra gider. Dondurma ya da açık itiraz → ödeme `PENDING` bekler; işlem iade yolunda → gönderilmemiş ödeme kapatılır (`SELLER_PAYOUT_CLOSED_FOR_REFUND`); ödeme çıkmış ya da çıkmış olabilir → iade gönderilmez. **Yarış:** kilit satırı yazarak alındığı için `RowVersion` ilerler; işlemi daha önce okumuş bir itiraz, dondurma ya da karar kaydı çakışır (409 `TRANSACTION_CHANGED_CONCURRENTLY`), sonra başlayan damgayı görür. **Açık itiraz iki yerden okunur:** `Transaction.HasActiveDispute` ve itiraz satırlarının kendisi (`IActiveDisputeReader`); biri yeter. Bayrağı yalnız `ActiveDisputeFlag` yazar: değer itiraz satırlarından hesaplanır ve işlem satırı değer değişmese de yazılır, bu yüzden aynı işlemde eşzamanlı iki itiraz yazımından ikincisi 409 alır. İtiraz satırları kilit beklemeden (`READ UNCOMMITTED`) okunur: itiraz yazan önce kendi satırını, sonra işlem satırını kilitler, beklemek karşılıklı kilitlenme olurdu; henüz commit edilmemiş açık itiraz da ödemeyi bekletir. Bu okuma kendi bağlantı havuzunu kullanır (`Skinora.ActiveDisputeReader`): SQL Server yalıtım düzeyini havuza dönen bağlantıda bırakır, ortak havuzda başka sorgular da commit edilmemiş veri okurdu. Alıcı lehine karar aynı veritabanı işleminde ödemeyi kapatır ve damgayı yeniden okur. Kilit sırası her yerde önce `Transactions`, sonra `BlockchainTransactions`. Damga, servis kesin "imzalanmadı" derse geri alınır; cevap belirsizse kalır (fail-closed: iade bekler ve operatöre alarm gider; yapılacaklar DEPLOY_RUNBOOK §M.5). TRON'da belirsiz satır ayrıca bir daha gönderilmez (yukarıda "Retry stratejisi"); böylece sonraki bir denemenin zincirde geri dönmesi ilk denemeyi gizleyemez. Bu yüzden hash'li `FAILED` satır "para çıkmadı" sayılır. **İstisna:** T172t'den önce birden çok denenmiş TRON satırı — önceki bir denemesi gitmiş, sonraki geri dönmüş olabilir; sistem bunu göremez ve iadeyi durdurmaz, alıcı lehine karardan önce zincire bakılır (DEPLOY_RUNBOOK §M.5). TRON'da damga öteki iade türlerine de yazılır, ama dışlama kuralı onlara uygulanmaz. Kapsam dışı: `BUYER_REFUND` dışındaki iadeler (emanet tutarı değildir) ve sweep |

**Custody ve fon akışı:**

| Konu | Karar |
|---|---|
| Deposit adresleri | Her işlem için, alıcının seçtiği ağda, o ağın HD Wallet'ından benzersiz adres türetilir — bu adresler platformun kontrolündedir. Adres **işlem başınadır**, kullanıcı başına değil (öneriyle kaydedildi — ⚠) (11 §F8 "(b)") |
| Enerji kilidi ayrı hesapta | **F8: kilit kodu uykuda** — hibrit kararın yerini K4/K8 aldı (sweep ücreti alıcıya, payout ücreti satıcıya); kod açık bir kapama anahtarının arkasında varsayılan kapalı durur (öneriyle kaydedildi — ⚠) — **uygulandı (T149):** blockchain servisinin `ENERGY_STAKING_ENABLED` ortam değişkeni (compose varsayılanı `false`); kapalıyken kilit okunmaz, devretme yapılmaz ve `STAKE_ACCOUNT_*` değerleri yok sayılır (08 §3.3). Aşağıdaki metin yalnız anahtar açılırsa geçerlidir. **Kilitli TRX sıcak cüzdanda durmaz** (owner kararı 2026-09-17). Hibrit enerji modelinde kilitlenen TRX, sıcak anahtarın arkasındaki en büyük değerdir — satışların parası T129'dan beri kendi depozit adreslerinde bekler, sıcak cüzdanda biriken komisyondur. Kilit kendi hesabındadır (`STAKE_ACCOUNT_ADDRESS`); **owner anahtarı çevrimdışıdır** ve sıcak cüzdanın anahtarı orada yalnız `DelegateResource` + `UnDelegateResource` yetkisi olan bir active permission ile listelidir. Sidecar devretmeyi ve geri almayı o hesap adına `Permission_id` ile imzalar (TronWeb `trx.sign` sahibi olmayan anahtarı reddeder; yol `multiSign`). **Kalan risk kabul edildi:** çalınan sıcak anahtar enerjiyi başka adrese devredebilir (mainnet en fazla ~30 gün) ama kilitli TRX'e dokunamaz — unstake, TRX transferi ve izin değiştirme `SIGERROR "Permission denied"` alır (Nile'da ölçüldü). Sidecar'ın **gönderdiği** TRX (hesap açma, yakma takviyesi, sabit yedek) yine sıcak cüzdandan çıkar: aynı izin transferi reddeder. **Ödeme enerjisi:** payout sıcak cüzdandan gider ve enerjiyi sıcak cüzdanın kendi havuzundan kullanır; kilit hesabı ödeme payını sıcak cüzdana bir kez ve kilitsiz devreder, devretme sürekli durur (owner kararı 2026-09-18, kod yok). Bozuk kilit hesabı ayarı (geçersiz adres ya da izin kimliği) sidecar'ı açılışta durdurur (owner kararı 2026-09-19). Kurulum, kalıcı devretme ve bant boyutlandırması DEPLOY_RUNBOOK §C.2; ayrıntı 08 §3.3 |
| Platform adresleri (hot / cold) | **Deployment yapılandırması, admin ayarı değil** (owner kararı 2026-09-16). `HOT_WALLET_ADDRESS` ve `COLD_WALLET_ADDRESS` hem backend'e hem blockchain sidecar'a aynı `.env`'den geçer; backend tarafında `IPlatformWalletAddressProvider` okur, sidecar **her sweep ve konsolidasyonda hedefi kendi değeriyle karşılaştırır** ve farklıysa imzalamaz (`DESTINATION_NOT_ALLOWED`). Admin panelinde yalnız görünür (07 §9.8 `isEditable: false`, yazma denemesi `SETTING_READ_ONLY`). **Neden:** eskiden `reconciliation.{hot,cold}_wallet_address` SystemSetting'leriydi ve `MANAGE_SETTINGS` yetkisi olan tek bir admin, biçim kontrolü/bekleme/ikinci onay olmadan değiştirebiliyordu — soğuk adresi değiştirip AD20 ile sıcak cüzdanı boşaltmak ya da sıcak adresi değiştirip mutabakatı biten her satışın depozitini kendine süpürtmek mümkündü (#312'nin ailesi). Adres değişikliği artık sunucu erişimi + iki servisin yeniden başlatılmasını gerektirir |
| Sweep mekanizması | Ödeme onaylandıktan sonra deposit adresindeki fon hot wallet'a sweep edilir (ağ başına tek merkezi adres — her ağın sıcak cüzdanı ayrıdır; ağlar arası para hareketi yok, 11 §F8 K3). Sweep'in ağ ücreti TRON'da alıcının kabul anında ödediği TRON ağ ücreti satırıyla karşılanır (K8), Ethereum'da platformdadır (öneriyle kaydedildi — ⚠). **Uygulandı (T149):** satır kabulde `Transaction.NetworkFeeAmount`'a yazılır ve toplama girer; sweep tutarı `TotalAmount`'tır (satır USDT olarak sıcak cüzdana geçer, sweep'in TRX'ini sıcak cüzdan öder — 08 §3.1a). **İade kesintisi kalıntısı (T160c, iki ağ — öneriyle kaydedildi — ⚠ PARA):** (1) Sweep, işlemin **onaylanmış** ve **depozitten çıkmış** iadelerinde alıcıdan kesilen ağ ücretini (`GasFee`; işlemin token'ında — fazla / çoklu / eksik ödeme iadeleri) `TotalAmount`'a ekler ve bu kısmı `RefundFeeRecovered`'a yazar (06 §3.8): transfer zaten yapıldığı için ek maliyeti yoktur. Kesinleşmemiş iadenin tabanının tamamı depozitte kalır. (2) Sweep'in taşıyamadığı kalıntıyı `RefundFeeSweepQueueJob` (10 dk) ayrı bir `REFUND_FEE_SWEEP` transferiyle (depozit → aynı ağın sıcak cüzdanı, sweep ucu, sabit hedef) toplar: sweep'e hiç ulaşmayan işlemler (`CANCELLED_*`, `REFUNDED` — sweep öncesi `BUYER_REFUND`, eksik ödeme + timeout, geç ödemeler), yanlış token iadesinin kesintisi (USDC, kesildiği token'da), sweep kuyruğa girdikten sonra kesinleşen iade. Koşullar: işlemin sweep'i `CONFIRMED` ya da işlem sweep'siz bitmiş; depozitten çıkan hiçbir şey yolda değil (iade, sweep, başka toplama); işlem askıda / uyuşmazlıkta değil; önceki bir toplama `FAILED` değil (admin bakar, yeni kimlikle yeniden açılmaz). **Asla zararına değil:** toplamanın canlı ücret tahmini (depozit → sıcak cüzdan, bu tutar ve token; Ethereum'da yakıt üst fiyatla — fazla tahmin) toplanacak tutardan **küçükse** kuyruğa girer; değilse kalıntı depozitte kalır, 24 sa sonra yeniden fiyatlanır (tahmin yok / negatif / `max_charged_gas_fee_usdt` üstü → 30 dk). Ethereum'da gönderim ayrıca `feeCapUsd = min(tavan, tutar)` ile imzalanır. Tek seferde tek token; yolda işlem başına en çok bir toplama (filtreli tekil indeks). Defter: kesilen − taşınan = depozitte kalan; admin cüzdan görünümü (AD38) ağ başına kesilen / sıcak cüzdanda / yolda / depozitte kalan ve iadelerin + toplamaların zincir ücretini gösterir (07 §9.33) |
| Sweep tetikleyicisi | `ITEM_DELIVERED` state gate'i **ve** mutabakat kapısı (`SettlementVerifiedAt NOT NULL ∧ DeliveryReversedAt NULL`) — sweep, alıcı-iade penceresi (sweep öncesi iade deposit adresinden çıkar) kapandıktan sonra başlar. Eager `PaymentReceivedEvent` tetiği depoziti erken boşaltıp yaygın "ödeme-sonrası-iptal" iadesini bozacağı için ertelendi (WP3 owner kararı 2026-06-15; `SweepQueueJob`). Mutabakat kapısı aynı gerekçenin devamıdır: mutabakat süresi boyunca iade hâlâ mümkündür (trade geri alma → REFUNDED) ve o iade de deposit adresinden çıkar, dolayısıyla depozit iadenin çekilebileceği yerde kalmalıdır. `ITEM_DELIVERED` tek başına yeterli olsaydı sweep, geri alma tespitinden günler önce depoziti boşaltırdı (T129, 06 §3.5 — aynı çift COMPLETED guard'ı ve payout kuyruğunda da okunur) |
| Payout / iade kaynağı | Satıcıya ödeme **sweep sonrası hot wallet'tan** çıkar — ve "sonrası" artık kuyruk düzeyinde zorunludur: `SellerPayoutQueueJob` işlemin kendi SWEEP satırı `CONFIRMED` olana kadar payout satırı üretmez (owner kararı 2026-09-17). Böylece sıcak cüzdan yalnız o işlem için **eline geçmiş** parayı öder; işletme bakiyesi (float) gerekmez ve orada biriken şey komisyondur. Bedeli: sweep kalıcı başarısızsa payout da bekler — mevcut sweep-hatası alarmı bunu zaten operatöre bildirir. Alıcıya iade ise **sweep öncesi (genelde teslim öncesi iptal/timeout) deposit adresinden** çıkar — aşağıdaki "Sweep öncesi refund" satırına bakınız (WP2/WP3) |
| Hot wallet limiti | Admin tarafından belirlenen limit aşıldığında admin'e alert — fazla fon cold wallet'a manuel transfer edilir (MVP) |
| Reconciliation | Günlük otomatik reconciliation job'ı — on-chain bakiye (hot wallet + aktif deposit adresleri) ile platform ledger (DB) karşılaştırılır. Uyuşmazlık tespit edilirse admin'e critical alert — **T165:** `skinora_backend_reconciliation_mismatches{network,scope}` → Grafana `reconciliation-mismatch` (kritik, para alarmı: Telegram + e-posta; aynı kapsamın sonraki dengeli turunda "çözüldü") ve her admin'e `ADMIN_RECONCILIATION_MISMATCH` (gelen kutusu + admin'in bağlı kanalları). Önceden yalnız AuditLog + açık paneldeki SignalR bandıydı (DEPLOY_RUNBOOK §P.4). **Bütün adresler (T180, ⚠ PARA):** ağ başına en eski 98 adres sınırı kalktı; adresler sayfa sayfa sonuna kadar okunur, sonuç son sayfadan sonra yazılır (§12.10). Yalnız okur |
| Reconciliation kapsamı | Her deposit adresi: beklenen tutar vs gerçek bakiye. Hot wallet: toplam beklenen bakiye vs gerçek bakiye. Cold wallet: platform ledger'daki cold wallet kayıtları vs on-chain bakiye. **Sıcak cüzdan çıkışı (T172c, ⚠ PARA):** beklenen bakiye = `CONFIRMED` sweep / iade ücreti toplama girişi − göndereni (`FromAddress`) sıcak cüzdan olan `CONFIRMED` çıkışlar (payout, sweep sonrası iade) − sıcak→soğuk defteri. Gönderim işi satıcı ödemesine (`SELLER_PAYOUT`) her denemede, imzadan önce ağın sıcak cüzdanını kanonik biçimde yazar (önceden hiçbir yer yazmıyordu; her onaylı ödemeden sonra iki ağda yanlış uyuşmazlık çıkıyordu). Göndereni boş kalmış `CONFIRMED` ödeme — T172c'den önce kuyruğa girmiş ya da sıcak cüzdan adresi tanımsızken gönderilmiş — yine sıcak cüzdan çıkışıdır ve **yalnız kendi ağının** (`Network`) hesabına girer; ödeme sıcak cüzdandan başka yerden çıkamaz. Göndereni boş başka tür (iade) sıcak cüzdana yazılmaz. **Depozit defteri (T172f, ⚠ PARA):** beklenen = depozite gelen `CONFIRMED` satırlar (`PaymentAddressId` ile: ödeme, yanlış token, spam) − depozitten çıkan `CONFIRMED` satırlar. Çıkış **zincirdeki göndereniyle** bağlanır: depozitin ağında `FromAddress` = depozit (kanonik karşılaştırma — Ethereum küçük harfe çevrilir, TRON base58 olduğu gibi kalır; karşılaştırmayı SQL kolonun varsayılan harmanlamasıyla harf duyarsız yapar — yalnız harfi farklı iki TRON adresini `UQ (Network, Address)` ve base58check zaten olanaksız kılar) olan `SWEEP`, `REFUND_FEE_SWEEP`, `BUYER_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `LATE_PAYMENT_REFUND`, `INCORRECT_AMOUNT_REFUND`; sweep ve iade ücreti toplama ayrıca `PaymentAddressId` ile de bağlıdır (her satır bir kez sayılır). İadeler `PaymentAddressId` ile bağlanamaz (`CK_BlockchainTransactions_Type_Outbound` NULL ister) — T172f'ye kadar hiç sayılmıyordu, iade görmüş her depozit her gece yanlış uyuşmazlık veriyordu (T172 provası 12-04/12-05). Sweep'ten sonraki iade sıcak cüzdandan çıkar (göndereni sıcak cüzdan) ve depozite sayılmaz. **Token:** satır zincirde taşıdığı token'a sayılır — kontratı olan satır (`ActualTokenAddress`: yanlış token, spam ve yanlış token iadesi) o ağın izin listesinde o kontratın token'ına (sıcak cüzdanda da), listede yoksa (spam, Ethereum'da yerel ETH transferinin `0xff…fe` günlüğü) hiçbir stablecoin beklentisine girmez; bu satırlarda `Token` yalnız beklenen stablecoin'dir (06 §3.8). Geç ödeme (`payment.late_detected`) ve yanlış token (`payment.wrong_token`) servisler yalnız kesinleşmiş transferi bildirdiği ve sonrasında onay olayı gelmediği için `CONFIRMED` yazılır (eskiden `DETECTED`'da kalıyor, deftere girmiyordu); T172f öncesi satırları migration `T172f_FinalInboundConfirmed` düzeltir (DEPLOY_RUNBOOK §P.4) |
| Cold wallet ledger kaydı | Hot→cold transfer yapıldığında platform ledger'ında kayıt oluşturulur (tutar, tarih, tx hash). Reconciliation bu kaydı kullanarak hot wallet bakiye düşüşünü cold wallet artışıyla eşleştirir — false mismatch önlenir |
| TRON zincir bakiyesi okuması (T172k, ⚠ PARA) | `POST /api/wallet/balances` (mutabakat, sıcak cüzdan izleyicisi, admin cüzdan özeti) her adres için TRX'i ve TRC-20 listesini TronGrid `GET /v1/accounts/{adres}`'ten okur. İzinli bir token listede yoksa bakiyesi **kontratın kendisinden** okunur: `balanceOf(adres)`, salt okur `POST /wallet/triggerconstantcontract` (`owner_address` = okunan adres; imza ve yayın yok; bir adresin token'ları paralel). Neden: hiç TRX almamış adres TRON'da aktive değildir — süpürülmeyi bekleyen her depozit — ve TronGrid onun için `{"data": [], "success": true}` döner; bu cevap TRX'in 0 olduğunu söyler, token bakiyesi hakkında hiçbir şey söylemez (token bakiyesi kontratta tutulur). T172k'den önce `data: []` "her token 0" okunuyor, her süpürülmemiş TRON depoziti yanlış uyuşmazlık veriyordu (Nile ölçümü 2026-12-13: S18 depoziti zincirde 51,77 USDT, servis 0). **Hata sıfır değildir:** TronGrid hatası, yeniden deneme bütçesini aşan 429, `success: true` + `data` dizisi taşımayan cevap, sayı olmayan bakiye, düğümün reddettiği ya da geri dönen (`REVERT`) `balanceOf`, tek 32 baytlık sözcük olmayan sonuç → istek 502, backend `Unavailable`, o ağın turu düşer (`reconciliation-network-failed`); izinli bir token'ı değersiz bırakan cevap da 502'dir. **Maliyet:** ek istek yalnız listede olmayan token için — aktive olmamış depozit ağın izinli token sayısı kadar (mainnet USDT + USDC = 2), aktive adres çoğunlukla 0. Mutabakat günde bir (03:00), sıcak cüzdan izleyicisi 15 dk'da bir tek adres, admin özeti istek üzerine ≤ 3 adres: günlük 100.000'lik bütçenin (`tron-quota-projection`) binde ~3'ünün altında (en kötü ≈ 300 istek/gün). **Süre:** aktive olmamış adres iki gidiş-dönüş (Nile 0,70–0,83 sn), bu yüzden backend TRON isteğini de 10 adreslik parçalarla gönderir (`BlockchainNetworkPolicy.Tron.BalanceSnapshotChunkSize`; 30 sn bütçe; eskiden tek istekte ≤ 100 adres) |
| Sweep hatası | Sweep başarısız olursa retry (exponential backoff, 3 deneme). Tüm denemeler başarısızsa admin'e alert ve **payout bekler** (yukarıdaki "Payout / iade kaynağı"). Teslimat öncesi iade zaten depozitten çıktığı için sweep'e bağlı değildir. **Not (2026-09-17):** bu satır daha önce "payout deposit adresinden doğrudan gönderilir (fallback)" diyordu; öyle bir yol kodda hiç olmadı — `SELLER_PAYOUT` satırı şema düzeyinde depozite bağlanamaz (`PaymentAddressId` NULL zorunlu, 06 §3.8), dolayısıyla iddia düzeltildi |
| Sweep öncesi refund | Sweep tamamlanmadan refund gerekirse (ör: TRADE_OFFER_SENT_TO_BUYER timeout) → refund deposit adresinden doğrudan alıcıya gönderilir. Hot wallet bakiyesine bağımlılık yoktur |

**TRON resource modeli (deposit adresleri):**

TRON'da TRC-20 transfer işlemleri energy ve bandwidth tüketir. Deposit adreslerinden sweep veya doğrudan refund/payout yapabilmek için resource stratejisi gereklidir:

| Konu | Karar |
|---|---|
| Sorun | Deposit adreslerinde yalnızca TRC-20 token bulunur — TRX veya energy yoksa giden transfer başarısız olur |
| Sweep modeli | Merkezi sweeper account yaklaşımı — sweep işleminde deposit adresinin private key'i ile imzalama yapılır, energy/bandwidth ise sweeper account'tan karşılanır (energy delegation veya TRX staking) |
| TRX prefunding | Kaynak kararı **hibrit** (proje sahibi, 2026-09-16 — 08 §3.3; F8'de yerini K4/K8 aldı, kilit kodu uykuda (öneriyle kaydedildi — ⚠); anahtar kapalıyken devretme yoktur, her transfer aşağıdaki (2) yakma yoluyla gider). Depozite iki durumda TRX gönderilir: (1) **hesap açma** — yalnız TRC-20 almış bir adres zincirde hesap değildir ve ona devretme de ondan gönderim de reddedilir; sweeper önce 1 SUN gönderir (açılış ücreti 1,1 TRX sweeper'dan çıkar); (2) **yakma** — kilit transferin tamamını karşılayamıyorsa depozite transferin yakacağı TRX gönderilir. Adres başına TRX takibi gerekmez: miktar her transfer için zincirden hesaplanır |
| Energy delegation | Sweeper account TRX kilitleyerek energy üretir. Kilit transferin **tamamını** karşılayabiliyorsa gönderimden önce depozite o kadar energy devredilir ve devretme bloğa girip depozitte görünmeden transfer yayınlanmaz; geri alma, transfer bir bloğa girdikten sonra yapılır (08 §3.3) |
| Fallback | Kilit transferin tamamını karşılayamıyorsa ya da devredilen energy depozitte görünmezse → depozite yakacağı TRX gönderilir (kısmi devretme yapılmaz). Plan hiç hesaplanamazsa sabit yedek TRX (`SWEEP_TRX_FALLBACK_SUN`) gönderilir. Transferin kendisi simülasyonda revert ediyorsa hiçbir şey gönderilmez ve yayınlanmaz; yeniden denenebilir hata döner (08 §3.3) |
| Doğrudan refund/payout | Deposit adresinden doğrudan gönderim gerektiğinde aynı delegation modeli uygulanır |
| Maliyet optimizasyonu | Batch delegation — aynı blokta birden fazla deposit adresi için toplu delegation yapılabilir |

### 3.3a Ağ Başına Servis Sözleşmesi (11 §F8 K3, K7; T148 ✓)

T148'den önce backend tek bir blockchain servisiyle konuşuyordu (`BlockchainSidecar` ayarları) ve sözleşmede ağ alanı yoktu; her şey örtük olarak TRON'du. **T148'den beri** backend **her ağın servisiyle ayrı** konuşur ve sözleşmenin her iki yönü ağı açıkça taşır. Aşağıdaki tablo kuralı, tablonun altındaki not uygulamayı anlatır.

| Konu | Hedef kural |
|---|---|
| Servisler | `TRON` → bugünkü blockchain servisi (`skinora-blockchain`). `ETHEREUM` → ayrı Ethereum servisi, kendi konteynerinde (§8.1), kendi tohumu ve anahtarlarıyla (§3.5, K7). Backend ağı bir istemci seçicisiyle (`Network` → servis adresi + iç anahtar) çözer; ağ bilinmeden hiçbir istek gönderilmez |
| Uçlar | İki servis aynı uç kümesini sunar: `POST /api/wallet/derive`, `POST /api/wallet/balances`, `POST /api/monitor/start` / `stop`, `POST /api/monitor/post-cancel-start` / `post-cancel-stop`, `POST /api/transfer/payout` / `refund` / `sweep` / `cold-wallet` / `estimate-fee`, `GET /api/transfer/status/:txHash`, `GET /health`, `GET /metrics`. Ethereum servisi buna yakıt cüzdanının ve sıcak cüzdanın ETH bakiyesini ekler (alarm taban 0,06 ETH; 08 §3.7.5). Yalnız Ethereum servisinde (T198; TRON T221): `POST /api/monitor/progress` ve `GET /api/transfer/outflow-capacity` (08 §11.4, §11.5) |
| Webhook yükü | Her webhook (`payment-detected`, `payment-confirmed`, `wrong-token`, `spam-token`, `late-payment-detected`, `post-cancel-monitor-state-changed`) gövdesinde `network` alanını taşır. Backend, webhook'un ağı ile ilgili `PaymentAddress.Network`'ü karşılaştırır; uyuşmazlık reddedilir ve loglanır (öneriyle kaydedildi — ⚠) (11 §F8 "Ethereum akış ayrıntıları"). Tekrar tanıma anahtarı `(Network, TxHash, EventIndex)`'tir (06 §3.8). TRON'da olay sırası tahmin olabilir: `eventIndexGuessed` / `transactionTransfers` alanları ve kayıt kuralı 08 §3.4 (T220) |
| Tutar ve ücret alanları | Token tutarları ondalık **metin** olarak taşınır (en çok 6 kesir hanesi, bugünkü kural). Ethereum ücret tahmini ve gerçekleşen ücret **wei cinsinden metin** olarak taşınır; sayıya çevrilip hassasiyet kaybedilmez (T154) **Uygulandı (T154):** aşağıdaki "Uygulandı (T154)" notu |
| Kimlik doğrulama | Her servisin kendi iç anahtarı (`X-Internal-Key`) ve kendi webhook HMAC sırrı vardır (§3.4, §3.5); bir servisin sırrını ele geçiren diğerinin adına istek ya da webhook üretemez |
| Ağ başına ayarlar | Sıcak/soğuk adresler, tek/günlük gönderim tavanları, onay politikası (TRON 20 blok, Ethereum `finalized`), ücret yedekleri, en düşük iade eşiği çarpanı, TRON ağ ücreti tamponu, Ethereum ücret tavanı. TRON'a özgü sabitler (20 onay, SUN, enerji alanları) ağ politikasına taşınır (T148, T149). **T149:** en düşük iade eşiği çarpanı ağ başına, TRON ağ ücreti satırının tamponu ve yedeği ayar; kim hangi ağ ücretini öder kuralı kodda tek yerde (`NetworkFeeRules`: TRON alıcı satırı + satıcı payout aşımı, Ethereum ikisi de yok) |
| Sağlık ve dondurma | Sağlık ağ başına ölçülür. Bir ağın servisi ya da zinciri sağlıksızsa yalnız o ağdaki işlemlerin ödeme timeout'u donar (02 §3.3) ve o ağ için yeni işlem başlatma kapanır; diğer ağ çalışmaya devam eder (11 §6.2 FK8-6) |
| Aynı ağ kuralı | Payout ve her iade, işlemin `Network`'ünün servisine gönderilir. Backend bir işlemin parasını başka bir ağın servisine göndermez (K3; 11 §6.2 FK8-2) |

**Uygulandı (T148, 2026-10-18).**

- **İstemci seçicisi:** `IBlockchainServiceRegistry` — `Sidecar(network)`, `Transfers(network)`, `GasFee(network)`. TRON'un ayarları bugünkü `BlockchainSidecar` bölümüdür (değişmedi); Ethereum'unki `EthereumSidecar` (`BaseUrl`, `InternalKey`, `TimeoutSeconds`, `TransferTimeoutSeconds`). Her ağın üç adlandırılmış HTTP istemcisi kendi zaman bütçesini taşır (TRON'unkiler eski adlarıyla). Çağıranlar ağı işlediği kayıttan alır: `PaymentAddress.Network` (adres türetme, izleme, iptal sonrası izleme, mutabakat), `BlockchainTransaction.Network` (gönderim, durum okuma, payout doğrulama), `Transaction.Network` (payout ücret tahmini). Ağın token kontratları da ağ başınadır (`StablecoinContracts` TRON, `EthereumStablecoinContracts` Ethereum; boş = o ağın mainnet kontratı).
- **Servisi olmayan ağ fail-closed (öneriyle kaydedildi — ⚠):** `BaseUrl` boşsa (Ethereum, servisi tamamlanana kadar — T151–T154; T150 iskeleti yalnız adres türetir) o ağın istemcisi hiçbir istek göndermez ve her çağrıya kendi portunun "yapılamadı" cevabını verir (`NotConfigured` / geçici hata `NETWORK_SERVICE_NOT_CONFIGURED` / `Unavailable` / tahmin yok). Gönderim işi o ağın `PENDING` satırına hiç dokunmaz — yeniden deneme hakkı harcanmaz, `FAILED` olmaz, servis gelince gider. Diğer ağ etkilenmez: en eskiden başlayıp sınırlı sayıda kayıt alan işler (gönderim, onay, depozit adresi üretimi, sweep kuyruğu) adayları sorguda servisi (sweep'te sıcak cüzdanı) olan ağlarla sınırlar, bekleyen kayıtlar diğer ağın sırasını tutmaz; servisi olmayan ağın izleme başlatma olayı outbox'ta hata olarak takılı kalmaz (log'lanır; adres servis gelince yeniden izlemeye alınır) (T148 düzeltme turu 1).
- **İstek gövdesi:** backend her POST gövdesine `"network"` yazar. TRON servisi başka bir ağ adı taşıyan isteği 400 `NETWORK_MISMATCH` ile reddeder (yanlış adrese çözülmüş servis imzalamaz); alan hiç yoksa istek kabul edilir — runbook'taki elle çağrılar alanı taşımaz (öneriyle kaydedildi — ⚠). GET uçları (`/health`, `/api/transfer/status/:txHash`) gövde taşımaz; `/health` cevabı servisin ağını (`"network": "TRON"`) söyler ve backend'in sağlık yoklaması bunu yokladığı ağla karşılaştırır.
- **Webhook:** zarfın üst düzeyinde `network` (`{ event, network, timestamp, data }`). Backend üç katmanda reddeder, hiçbirinde kayıt yazılmaz: alan yok/bilinmiyor → 400 `WEBHOOK_NETWORK_INVALID` (tek istisna: alan **hiç yoksa** ve istek TRON'un sırrıyla imzalanmışsa TRON sayılır — T148 öncesi servisin biçimi; servisin istek gövdesi kuralının eşi; açıkça yazılmış yanlış/bilinmeyen değer yine 400) (öneriyle kaydedildi — ⚠); gövdedeki ağ, isteği imzalayan sırrın ağı değil → 409 `WEBHOOK_NETWORK_MISMATCH`; gövdedeki ağ, referans verilen depozitin `PaymentAddress.Network`'ü değil → 409 `WEBHOOK_NETWORK_MISMATCH` (öneriyle kaydedildi — ⚠ — 4xx'i servis kalıcı sayar, yeniden göndermez). İki tarafın test ettiği örnek gövdeler `sidecar-blockchain/contracts/webhook/*.json`.
- **Kimlik doğrulama:** TRON'un webhook sırrı `Webhook:BlockchainSharedSecret` (değişmedi), Ethereum'unki `Webhook:EthereumSharedSecret`; nonce ad alanları ayrı. İmzayı doğrulayan sır çağıranın ağını belirler — bir servisin sırrı ele geçse bile diğer ağın adına webhook üretilemez. İki ağa aynı (boş olmayan) sır verilirse backend açılmaz, hata mesajı iki ayarı adlandırır (öneriyle kaydedildi — ⚠; T148 düzeltme turu 1 — önceden sessizce yalnız TRON'unki geçerli sayılıyordu).
- **Sağlık ve dondurma:** sağlık bileşenleri `STEAM`, `BLOCKCHAIN_TRON`, `BLOCKCHAIN_ETHEREUM` (eskiden tek `BLOCKCHAIN`; öneriyle kaydedildi — ⚠). Bir ağın bileşeni düşünce yalnız o ağın `SELLER_CONFIRMED` işlemlerinin ödeme timeout'u donar (`BLOCKCHAIN_DEGRADATION`, ağ filtreli) ve yalnız onlar çözülür; servisi olmayan ağ yoklanmaz, kesinti sayılmaz. Yeni işlem için açık ağlar 07 §7.4 `supportedNetworks`'te (servisi var ∧ donmamış). **Kod düzeyi kapı (T151):** Ethereum servisi `/health` gövdesinde `acceptsPayments` yayınlar — ödeme izleyicisi çalışıyor, webhook sırrı var ve USDT'nin ücret / durdurma / kullanımdan kaldırma anahtarları kapalı (08 §3.7.1) ise `true`. Backend'in yoklaması (`SidecarHealthClient`) Ethereum'dan bu bayrağı ister: yoksa ya da `true` değilse servis sağlıksız sayılır (eşikten sonra dondurma + alarm), ve Ethereum `supportedNetworks`'e yalnız **son** yoklama sağlıklıysa girer — backend açıldıktan sonraki ilk yoklamadan önce de kapalıdır (kesinti eşiği beklenmez). TRON'un servisi bu bayrağı yayınlamaz ve ondan istenmez (öneriyle kaydedildi — ⚠, 11 §F8 "T151 kararları"). Gerekçe: iskelet (T150) `monitor/start`'a 501 dönerdi; backend ona yönlendirilseydi depozit adresi gösterilir, ödeme görülmez, para depozitte kalırdı.
- **Ağ politikası:** `BlockchainNetworkPolicy` (`Skinora.Shared.Blockchain`) — onay kuralı (TRON 20 blok / Ethereum `finalized`), saklanan onay sayısı (TRON'da 20 tabanı, Ethereum'da bildirilen), gaz varlığı ve birimi (TRX/SUN 6 hane, ETH/wei 18 hane), TRON'a özgü Energy/SUN makbuz alanlarının yalnız TRON'da yazılması. Gerçek zamanlı `PaymentConfirmed` itişi onay sayısını ödeme satırından alır.
- **Ağ başına ayarlar:** adresler ve tavanlar dağıtım yapılandırmasıdır — TRON `HOT_WALLET_ADDRESS`/`COLD_WALLET_ADDRESS` (değişmedi), Ethereum `ETHEREUM_HOT_WALLET_ADDRESS`/`ETHEREUM_COLD_WALLET_ADDRESS` (EIP-55 kontrolü, kanonik küçük harf); gönderim tavanları her ağın kendi servisinin ortamındadır (§3.3 "Transfer limitleri"). Ayar satırları 06 §3.17'de: TRON'un mevcut anahtarları adlarıyla kalır (öneriyle kaydedildi — ⚠), Ethereum'unkiler `blockchain.ethereum.*` (iade/payout ücret yedekleri, kesilebilir ücret üst sınırı, işlem başı ücret tavanı 0,50 $, "bekle" alarmı 180 dk, `finalized` durma alarmı 30 dk, sıcak ve yakıt cüzdanı ETH tabanı 0,06 — T142 ölçümleri). Ethereum değerlerini okuyan alarmlar ve ücret politikası T149, T153, T158'de. **T149:** Ethereum'da alıcıya satır yok ve payout'tan satıcıya kesinti yok; `blockchain.ethereum.min_refund_threshold_ratio` iade eşiğinde okunuyor; ücret tavanının gönderimde uygulanması T152/T153.

**Uygulandı (T150, 2026-10-18) — Ethereum servis iskeleti.**

- **Servis:** `sidecar-ethereum/` → konteyner `skinora-ethereum-sidecar` (port 5300), compose profili `ethereum` (profil kapalıyken yığın Ethereum sırları olmadan açılır). TRON servisiyle aynı araç zinciri (TypeScript, express, vitest, eslint, prettier; `npm ci` ile kilit dosyasından kurulan imaj). Kütüphane `ethers` 6.17.0 (TRON servisinin ağacındaki sürüm; anahtar, adres, ileride imza); JSON-RPC okumaları kendi ince `fetch` istemcisiyle (aşağıda).
- **Açılış kuralları (fail-closed):** iç anahtar yoksa ya da 32 karakterden kısaysa, Ethereum tohumu (Docker secret) yoksa ya da bozuksa, birincil RPC tanımlı değilse, ya da imza anahtarları kurala uymuyorsa servis **açılmaz** ve sebebi kodla yazar (`INTERNAL_KEY_MISSING`, `HD_WALLET_NOT_CONFIGURED`, `INVALID_MASTER_MNEMONIC`, `HD_ROOT_NOT_MASTER`, `RPC_NOT_CONFIGURED`, `WALLET_KEYS_NOT_DISTINCT`, `HOT_WALLET_ADDRESS_MISMATCH`). TRON servisinden farkı: iç anahtar her `/api` isteğinde zorunludur ("anahtar yoksa doğrulama atla" modu yok) ve sabit zamanda karşılaştırılır.
- **Sırlar:** tohum, sıcak cüzdan ve yakıt cüzdanı anahtarları env değil **Docker secret** (`/run/secrets/ethereum_*`); yalnız bu servise bağlanır (compose testleri sabitler). Yakıt anahtarı sıcak anahtardan farklı olmalı ve sıcak/soğuk adresi kontrol etmemeli; sıcak anahtar `ETHEREUM_HOT_WALLET_ADDRESS`'i kontrol etmeli (öneriyle kaydedildi — ⚠).
- **Türetme:** `m/44'/60'/0'/0/{i}`, BIP-32 kök düğümünden; adres EIP-55 döner (backend küçük harfle saklar). Kök düğümü TRON servisiyle **aynı üretim fonksiyonu** kurar: `hdRoot.ts` iki serviste bayt bayt aynıdır (iki imaj ayrı dizinden kurulduğu için kopya; eşlik testi farkı yakalar). T143'ün Ethereum bilinen-cevap vektörleri bu yoldan geçer.
- **Uçlar:** `GET /health`, `GET /metrics`, `POST /api/wallet/derive` çalışır. Sözleşmenin diğer uçları (`wallet/balances`, `monitor/*`, `transfer/*`, `estimate-fee`, `GET transfer/status`) **501 `NOT_IMPLEMENTED`** döner, hiçbir yan etkisi olmadan (izleme T151, gönderim T152, ücret T154 — `estimate-fee` T154'ten beri çalışır). Her POST gövdesi `network: "ETHEREUM"` taşımalıdır; alan yoksa ya da başka ağsa 400 `NETWORK_MISMATCH` (TRON'daki "alan yoksa kabul" istisnası burada yok — öneriyle kaydedildi — ⚠). Backend'in `EthereumSidecar:BaseUrl`'i T151–T154 tamamlanana kadar **boş kalır** (DEPLOY_RUNBOOK §B).
- **RPC (08 §3.7.1, §3.7.4, §3.7.8):** birincil + yedek; taşıma hatasında (bağlantı, zaman aşımı, 429/5xx, `-32005`, arşiv reddi) sağlayıcı 30 sn atlanır, istek hakkındaki JSON-RPC cevabı (ör. `execution reverted`) yedeğe taşınmaz; `eth_chainId`'si yapılandırılmış zincir olmayan sağlayıcı hiç kullanılmaz. Durum okumaları (`getBalance`, `call`, `getLogs`) yalnız açık blok numarası alır; etiket yalnız `finalized` / `latest` başlığını öğrenmek için. `eth_getLogs` cevap veren sağlayıcının kendi blok aralığına ve 1.000'lik liste sınırına bölünür; "çok büyük" cevabı aralığı yarıya böler.
- **Sağlık ve metrikler:** `finalized` başı 30 sn'de bir okunur; `/health` bu okumadan cevaplar, sağlayıcıya ayrıca sormaz. Hiçbir sağlayıcı üç tur cevap vermezse ya da son `finalized` blok 30 dk'dan eskiyse **503** (backend `BLOCKCHAIN_ETHEREUM`'u düşmüş sayar: yalnız Ethereum donar); yalnız yedek cevap veriyorsa 200 `degraded`. Metrikler `skinora_ethereum_*` (RPC süresi ve sonucu, yedeğe geçiş, `finalized` blok numarası, `finalized` yaşı, durma eşiği); alarm `ethereum-finalized-stalled`.
- **Ortak kuyruklar (backend):** yapılandırılmış ama erişilemeyen ağ ortak kuyrukları tıkamaz. Outbox: başarısız olay üstel geri çekilmeyle (5 sn → 15 dk) yeniden denenir, yeni olaylar önce işlenir (§5.1, 06 §3.18). Gönderim, onay ve depozit adresi işleri: adaylar yalnız yapılandırılmış **ve sağlık yoklamasının kesinti ilan etmediği** ağlardan, ağ başına ayrı partiyle alınır ve sırayla (round-robin) işlenir; gönderim ve onay işinde bir ağın servisi ilk "erişilemez" cevabında o turun geri kalanını bırakır (yeniden deneme hakkı harcanmaz). Bir ağın kendi uzun bekleyen satırları arasındaki rotasyon T152'de geldi (aşağıda).

**Uygulandı (T152, 2026-10-18) — Ethereum gönderimi** (ayrıntı 08 §3.7.6–§3.7.7).

- **Uçlar:** `POST /api/transfer/payout` · `refund` · `sweep` · `cold-wallet` ve `GET /api/transfer/status/:txHash` Ethereum servisinde çalışır (501 değil). Gövdeler TRON'unkiyle aynıdır, Ethereum'a özgü iki ek alanla: payout / sweep / iade / soğuk aktarımda `feeCapUsd` (zorunlu — admin ayarı `blockchain.ethereum.fee_cap_usd_per_transfer`; iade T152 düzeltme turunda tavana bağlandı, yönetici kararı ⚠), iadede ayrıca `refundType` (zorunlu — USDC yalnız `WRONG_TOKEN_REFUND`). Kimlikler GUID, adresler `0x` + 40 hex (karışık harfte EIP-55 sağlaması).
- **Cevaplar:** 200 `{ txHash, nonce, replayed }` — imzalandı ve günlüğe yazıldı (aynı kimlik yeniden sorulursa `replayed: true`, aynı hash); 400 — kalıcı ret, hiçbir şey imzalanmadı (backend `FAILED` + admin alarmı; günlükte kaydı olan kimlik ayar değişikliği yüzünden asla 400 almaz — günlük her denetimden önce sorulur, T152 düzeltme turu 2); **503 `{ error, deferred: true, waitingSince }`** — "bekle" (ücret tavanın üstünde / ETH kuru yok / göndericide gas yok), hiçbir şey imzalanmadı; **503 `JOURNAL_BEHIND_CHAIN`** (`deferred` yok) — hesabın zincirdeki nonce'u günlüğün ilerisinde, operatör onayına kadar imza yok (yönetici kararı ⚠, DEPLOY_RUNBOOK §D adım 7); 502 / 500 — geçici (düğüm tarafı JSON-RPC hatası dahil — yalnız EVM geri dönüşü kalıcıdır). Durum ucu: 200 `{ txHash, blockNumber, contractRet, confirmations, finalized, realizedFeeWei }` (`txHash` bloğa giren deneme; `realizedFeeWei` kesinleşince metin), 404 `TRANSFER_NOT_FOUND`, 409 `TRANSFER_NONCE_CONFLICT`, 502 RPC.
- **Backend:** `TransferBroadcastStatus.Deferred` — satır `PENDING`, `RetryCount` artmaz, `NextAttemptAt = şimdi + 1 dk`, ağın diğer satırları durmaz. **Ethereum satırı geçici hatada hiç `FAILED` olmaz** (proje sahibi kararı 2026-10-18; `BlockchainNetworkPolicy.OutboundSendsAreIdempotent`): yeniden deneme bütçesi bitince de son aralıkta (15 dk) aynı kimlikle denemeye devam eder; yalnız servisin 400'ü `FAILED`'a götürür. Ağ başına görünürlük: gönderim işi her turda her ağ için bekleyen satır sayısını, en eski satırın yaşını ve eşiği (`blockchain.ethereum.fee_cap_wait_alarm_minutes` × 60) yayımlar — `skinora_backend_outbound_pending_{rows,oldest_seconds,alarm_seconds}{network}`, alarm `outbound-transfer-stuck`. TRON'da sonucu belirsiz ödeme/iade tek denemede `FAILED` olur (§3.3 "Retry stratejisi", T172t; otomatik denemenin dönmesi backlog `TronTransientExhaustionMayDoublePay`). `TransferStatusOutcome.Rejected` — durum ucunun satıra özgü 4xx'i (400/404/409; 401/403/408/429 ve 5xx servis düzeyi = `Unavailable`); onay işinin tur içi kesicisi yalnız `Unavailable`'da açılır. Onay işi her ağın partisini `NextAttemptAt` (son sorgu zamanı; hiç sorulmamış önce) sırasıyla alır — uzun bekleyen satırlar döner. Servisin bildirdiği hash satırdakinden farklıysa (aynı nonce ile ücret artırma) satır zincirdeki hash'i alır.
- **Kalıcı durum:** servis imzaladığı her işlemi kendi volume'ündeki günlükte tutar (`skinora-ethereum-tx-journal`, `/var/lib/skinora-ethereum/tx-journal`); günlüksüz açılmaz. Günlük, çift ödemeyi imkânsız kılan tek kayıttır — silinmez, yedeklenir (DEPLOY_RUNBOOK §D).

**Uygulandı (T158, 2026-10-19) — Ethereum kurulumu ve devredilen sözleşme ekleri** (ayrıntı 08 §3.7.4, §3.7.6, §3.7.8; DEPLOY_RUNBOOK §J; kararlar 11 §F8 "T158 kararları", öneriyle kaydedildi — ⚠).

- **İzleme başlangıç bloğu (⚠ PARA):** Ethereum `POST /api/wallet/derive` cevabı `watchFromBlock` taşır (ondalık metin — servisin o an okuduğu son `finalized` blok; hiç okunmadıysa 502 `FINALIZED_HEAD_UNAVAILABLE`, ayırıcı sonraki turda dener). Backend onu `PaymentAddress.MonitorFromBlock`'a yazar (06 §3.7) ve her `monitor/start` / `post-cancel-start` gövdesinde `watchFromBlock` olarak geri gönderir (yoksa alan hiç yazılmaz — TRON gövdesi değişmedi). Servis bu depoziti o bloktan sonrasından, sıfır bakiye tabanıyla okur; kesinti geri okuma süresini aşsa da ödeme log yolunda bulunur ve mutabakat tabanı oradan başlar. Ethereum derive cevabında alan yoksa ya da bozuksa adres ayrılmaz (`BlockchainNetworkPolicy.ReportsMonitorStartBlock`). Örnekler `sidecar-ethereum/contracts/wallet-derive/response.json`, `contracts/monitor/start.request.json`.
- **Sweep sonrası iade (⚠ PARA):** `BUYER_REFUND` satırının işleminde sweep `CONFIRMED` ise iade sıcak cüzdandan çıkar: gövde `{ network, blockchainTransactionId, source: "HOT_WALLET", toBuyerAddress, amount, token, refundType, feeCapUsd }` (depozit alanı yok — örnek `contracts/transfer-refund/hot-wallet.request.json`); ücret tahmini sıcak cüzdanı fiyatlar (`fromAddress` yok), satırın `FromAddress`'i sıcak cüzdan olur. Sweep yoldaysa (`PENDING`/`DETECTED`) iade bekler (`SWEEP_IN_FLIGHT`, deneme hakkı harcanmaz), sweep başarısızsa depozitten çıkar. Diğer iade türleri her zaman depozitten. **TRON (T220):** kaynak kuralı aynıdır; farklar 08 §3.3 "Sweep sonrası alıcı iadesi"nde (satıcı ödemesinin ucundan imzalanır, kesinti depozit fiyatıyla kalır, bir saati aşan bekleme para alarmı verir).
- **Durum sorgusunda beklenen transfer (⚠ PARA):** backend Ethereum durum sorgusuna satırın transferini ekler: `GET /api/transfer/status/:txHash?contract=&from=&to=&amount=` (payout'ta gönderici sıcak cüzdan). Servis günlüğünde olmayan bir hash'in makbuzunu buna göre denetler; eşleşmezse ya da beklenti yoksa `contractRet: "UNKNOWN"` — backend `TransferStatusOutcome.Unverified`: satır `DETECTED` kalır (asla `CONFIRMED`/`FAILED`), `ErrorMessage` `TRANSFER_UNVERIFIED`. Örnek `contracts/transfer-status/unknown.response.json`.
- **Webhook 401:** Ethereum servisi backend'in 401'ini (imza / sır uyuşmazlığı) yeniden denenebilir sayar — olay kalıcı düşürülmez, aralık sırlar uyuşana kadar yeniden okunur.
- **Bakiye anlık görüntüsü parçalı:** backend Ethereum `POST /api/wallet/balances` isteğini en çok 10 adreslik parçalarla gönderir (`BalanceSnapshotChunkSize`; tempolu okuma 30 sn zincir okuma bütçesini aşmasın — T158 doğrulaması; T172k ile TRON da 10, §3.3); bir parça düşerse aynı tur içinde 30 saniye arayla en çok 2 kez yeniden okunur (T180); yine düşerse o ağın turu düşer ve `reconciliation-network-failed` alarmı çalar.
- **Yeni alarmlar:** `ethereum-monitor-scan-failing`, `ethereum-webhook-signature-refused`, `ethereum-transfer-status-unverified`, `ethereum-rpc-latency-high`, `outbound-transfer-backlog` (ağ başına bekleyen satır sayısı, eşik `OutboundQueueAlarm__PendingRowsThreshold` = 25), `reconciliation-network-failed`; T180 ile `ethereum-quota-projection`, `ethereum-quota-rejections`, `reconciliation-run-too-long`; T198 ile `ethereum-monitor-refused-events` (DEPLOY_RUNBOOK §J.2).

**Uygulandı (T153, 2026-10-18) — yakıt cüzdanı** (ayrıntı 08 §3.7.5; kararlar 11 §F8 "T153 kararları", öneriyle kaydedildi — ⚠).

- **Uç yok:** yakıt, sweep ya da sweep öncesi iade isteğinin içinde gönderilir; backend'in sözleşmesi değişmedi. Depozitte gas yoksa servis yakıt cüzdanından tam eksik kadar ETH'yi servisin kendi tohumundan yeniden türetilen depozite gönderir ve 503 `{ error: "FUEL_PENDING", deferred: true }` döner; backend satırı T152'nin "bekle" yoluyla `PENDING` tutar, 1 dk sonra aynı kimlikle sorar; token gönderimi yakıt bloğa girince imzalanır. Bir isteğin bir yakıtı vardır (`fuel:<BlockchainTransaction.Id>`, servisin günlüğünde).
- **Yeni bekleme sebepleri (hepsi 503 `deferred`, hiçbiri `FAILED`'a götürmez):** `FUEL_PENDING` (yakıt bloğa girmeyi bekliyor), `FUEL_REQUIRED` (yakıt anahtarı ya da tavan ayarı yok, yakıt bugünkü ücrete yetmiyor), `FUEL_LIMIT_REACHED` (tek / 24 saatlik yakıt tavanı), `FUEL_WALLET_LOW` (yakıt cüzdanı ödeyemiyor). Ücret tavanı yakıtı da durdurur (`FEE_ABOVE_CAP`). **T159a:** `GAS_ESTIMATE_UNAVAILABLE` (gönderimin ya da yakıtının `eth_estimateGas`'ı geçici olarak alınamadı — proje sahibi kararı: bekler, `FAILED` değil), `GAS_ESTIMATE_ABNORMAL` (tahmin 21.000–1.000.000 dışında; imza yok, kritik alarm). Backend bunları da genel `deferred` yoluyla karşılar (değişiklik yok).
- **Alarm:** yakıt ve sıcak cüzdan ETH bakiyesi 0,06 ETH tabanının altında → `ethereum-wallet-eth-low` (servis metriği; taban env'i backend ayarıyla paritede, DEPLOY_RUNBOOK §D).

**Uygulandı (T154, 2026-10-18) — Ethereum ücret tahmini ve ETH fiyatı (08 §3.7.7; kararlar 11 §F8 "T154 kararları").**

- **Uç:** Ethereum servisi `POST /api/transfer/estimate-fee { network, fromAddress?, toAddress, amount, token }`'i sunar — gövde TRON'unkiyle aynı (`fromAddress` yoksa sıcak cüzdan; açık `null` 400). 200 cevabı `feeUsdt` (2 haneye yukarı) ile birlikte `feeWei`, `gasLimit`, `fuelGasLimit`, `baseFeePerGasWei`, `maxPriorityFeePerGasWei`, `maxFeePerGasWei`, `blockNumber`, `ethPriceUsdt` (6 hane), `priceSource`, `priceAgeSeconds` taşır; tamsayıların hepsi **ondalık metin**dir. 400 = bu istek fiyatlanamaz (`INVALID_ESTIMATE_REQUEST`, `TOKEN_CONTRACT_NOT_CONFIGURED`, `HOT_WALLET_NOT_CONFIGURED`), 502 = yeniden denenebilir (`ETH_PRICE_UNAVAILABLE`, `FEE_ESTIMATE_SIMULATION_FAILED`, `RPC_ALL_PROVIDERS_FAILED`). Backend iadede 502'yi (`retryable: true`) 12 sn içinde en çok 3 kez yeniden sorar, 400'ü sormaz; tahmin yine yoksa aynı türden son ölçülen tahmin (≤ 6 sa) ile ağın yedek ayarından küçüğünü, ölçüm yoksa yedek ayarı keser ve alarm verir (T160b — 08 §3.1a). Payout tek denemede kalır.
- **Hassasiyet:** servis wei, gas ve fiyatı yalnız `bigint` ile hesaplar (fiyat mikro-USDT tamsayısı); backend `feeWei` ve `ethPriceUsdt`'yi `WeiAmount` (`Skinora.Shared.Blockchain`) ile **aynı tamsayı aritmetiğiyle** `feeUsdt`'ye yeniden çevirir. İki rakam kuruşu kuruşuna tutmazsa (birim kayması, yolda sayıya dönmüş wei) tahmin kesilmez, yedek kesilir ve hata log'lanır. JSON sayısı olarak gelen wei de reddedilir. Örnek gövdeler `sidecar-ethereum/contracts/estimate-fee/` (cevapta `feeWei` 2^53 + 1 — double'a sığmayan değer); iki tarafın testi aynı dosyaları okur.
- **Gerçekleşen ücret:** `GET /api/transfer/status/:txHash` cevabının `realizedFeeWei` alanı (metin, makbuz `gasUsed × effectiveGasPrice`) `TransferStatusResult.RealizedFeeWei` → `BlockchainTransaction.RealizedFeeWei` (`decimal(38,0)`, 06 §3.8) olarak kaydedilir; yalnız ağ politikası `ReportsFeeInWei` olan ağda. Bozuk değer NULL + uyarı, onayı engellemez. Ucun kendisi T152'nin; alanın biçimi ve örneği (`contracts/transfer-status/confirmed.response.json`) T154'te sabitlendi.
- **ETH kuru:** servis içinde, iki anahtarsız kaynak (Binance `avgPrice` birincil, CoinGecko ikincil), 5 dk önbellek, 60 dk bayat tolerans, aykırı değer ve eskime kuralları 08 §3.7.7'de. Ayarları kod sabitidir (TRON'un TRX kuru gibi); yeni env değişkeni yok. Servisin dışarıya `api.binance.com` ve `api.coingecko.com`'a HTTPS çıkışı gerekir (TRON servisiyle aynı). **Açılışta iki kaynak şarttır** ve tek kaynak kontrolünün tabanı (referans fiyat) yalnız iki kaynağın uyuştuğu fiyatla ilerler — yönetici kararları (T154 doğrulaması) ⚠. Bedeli: Binance bazı bölgelerden erişimi HTTP 451 ile reddeder; üretim sunucusu oradaysa servis hiç fiyat kabul edemez ve Ethereum sweep/payout'u bekler — deploy öncesi erişim probu (DEPLOY_RUNBOOK §B, 11 T158 (e)).

### 3.4 Servisler Arası İletişim Güvenliği

Tüm internal servisler Docker internal network üzerinde haberleşir — dış dünyadan doğrudan erişilemez. Buna ek olarak, her iletişim yönü için kimlik doğrulama ve bütünlük kontrolü uygulanır:

**Outbound (.NET → Sidecar / Blockchain):**

| Katman | Uygulama |
|---|---|
| Authentication | Shared API key — her istekte `X-Internal-Key` header'ı. **Fail-closed (T161):** üç servis de iç anahtar boşsa ya da 32 karakterden kısaysa açılmaz; anahtarsız "dev modu" yoktur |
| Network | Docker internal network — port'lar dışarıya açılmaz. **Uygulandı (T161):** `docker-compose.yml` her host portunu `127.0.0.1`'e bağlar (yalnız edge `NGINX_BIND_ADDRESS` ile açılabilir); deneme yayını (`docker-compose.trial.yml`) iç servis portu hiç yayımlamaz; CI `docker compose config` çıktısını tarar (`scripts/compose-exposure.test.mjs`) |
| Key rotation | API key environment variable olarak tanımlı, deploy sırasında değiştirilebilir |

**Inbound (Sidecar / Blockchain → .NET webhook callback):**

| Katman | Uygulama |
|---|---|
| Payload signing | HMAC-SHA256 — her webhook payload'u shared secret ile imzalanır |
| Doğrulama | .NET backend gelen webhook'un `X-Signature` header'ını doğrular, imza eşleşmezse reddeder |
| Replay koruması | Timestamp + nonce — belirli süre penceresinin dışındaki veya tekrarlanan istekler reddedilir |
| Network | Docker internal network — dışarıdan webhook endpoint'lerine erişilemez |

**Threat model ve sınırlar:** Tüm servisler aynı Docker Compose stack'inde, aynı internal network'te çalışıyor. Shared key + HMAC imzalama, network seviyesinde spoofing ve payload bütünlük kontrolü için yeterli koruma sağlar. Ancak container compromise durumunda saldırgan shared secret'ları okuyarak hem outbound hem inbound istekleri sahteleyebilir — bu risk MVP'de kabul edilir. mTLS gibi daha ağır çözümler MVP'de gereksiz karmaşıklık ekler; gerekirse ileride servis bazlı kimlik (workload identity) veya mTLS ile güçlendirilebilir.

### 3.5 Secrets Management

Tüm hassas bilgiler (credentials, key'ler, connection string'ler) ortam bazında farklı stratejilerle yönetilir:

**Ortam bazlı saklama:**

| Ortam | Strateji |
|---|---|
| Development | `.env` dosyası — `.gitignore`'da, repo'ya dahil edilmez |
| Production | **İmza sırları** (tohumlar, cüzdan anahtarları): Docker secret **dosyası**, yalnız kendi ağının servisine (T150, T163); env yolu kapalı. **Ortak sırlar** (JWT imza anahtarı, iki webhook HMAC sırrı, üç iç anahtar, bildirim kanalı sırları, Grafana SMTP parolası, heartbeat URL'si): Docker secret **dosyası**, backend'e ve karşı uçtaki tek servise **aynı dosyadan** (T171a, DEPLOY_RUNBOOK §L.9); Development dışında env yolu kapalı — değişken görülürse servis açılmaz. **Üçüncü taraf kimlik bilgileri** (T171b — veritabanı ve Redis parolası, Grafana yönetici parolası, Steam Web API ve TronGrid anahtarları, Ethereum RPC URL'leri, T172g'den beri platform Steam hesabının yenileme belirteci; Discord sırları kanal açılırsa): Docker secret **dosyası**, yalnız onları kullanan servislere (DEPLOY_RUNBOOK §L.9). Bağlantı dizeleri env'den **parolasız** gelir, parola süreç içinde dosyadan eklenir; SQL Server ve Grafana dosyayı imajın kendi `*_FILE` desteğiyle okur (önlerindeki betik dosyayı fail-closed denetler), Redis'te parola giriş betiğiyle tmpfs'teki yapılandırma dosyasına yazılır — hiçbir parola komut satırında ya da `docker inspect`'te görünmez. **Env'de sır kalmadı** (e2e'nin sahte servisi hariç, yalnız test) |

**Secret envanteri ve rotation politikası:**

| Secret türü | Örnek | Rotation politikası |
|---|---|---|
| ~~Steam bot credentials~~ | ~~username, password, shared_secret, identity_secret~~ | **Yok (T133, v3.0):** bot hesabı kalmadı. Platform hesabının parolası/doğrulayıcı sırrı da saklanmaz — aşağıdaki yenileme belirteci satırı |
| Tron depozit tohumu | Depozit adresi türetme (08 §3.2) | Docker secret `tron_hd_mnemonic` (T163), yalnız TRON servisine; çevrimdışı yedek DEPLOY_RUNBOOK §L. Değişmez — değişirse eski depozitler yeni tohumdan erişilemez |
| Tron wallet private key | Hot wallet signing key | Docker secret `tron_hot_wallet_private_key` (T163), yalnız TRON servisine; açılışta `HOT_WALLET_ADDRESS`'i kontrol ettiği doğrulanır (`HOT_WALLET_ADDRESS_MISMATCH`). Çevrimdışı yedek DEPLOY_RUNBOOK §L. KMS/HSM tetiği §3.3 |
| Ethereum depozit tohumu | **Ayrı kök tohum** (11 §F8 K7) | Kendi Docker secret'ı (`ethereum_hd_mnemonic`, T150), yalnız Ethereum servisine; yoksa servis açılmaz. Çevrimdışı yedeği ve geri yükleme provası DEPLOY_RUNBOOK §L (T163; aynı arşivde, kendi adres kontrolüyle). TRON tohumuyla hiçbir konteynerde birlikte bulunmaz |
| Ethereum sıcak cüzdan anahtarı | Payout ve soğuk aktarım imzası | Docker secret `ethereum_hot_wallet_private_key` (T150), yalnız Ethereum servisine; TRON sıcak anahtarıyla aynı kural. Açılışta `ETHEREUM_HOT_WALLET_ADDRESS`'i kontrol ettiği doğrulanır. İmzada kullanımı T152 |
| Ethereum yakıt cüzdanı anahtarı | Depozitlere gas için ETH gönderimi | Docker secret `ethereum_fuel_wallet_private_key` (T150). **Sıcak cüzdan anahtarından ayrı** (öneriyle kaydedildi — ⚠) — aynı anahtar/adres ya da sıcak/soğuk adresi kontrol eden bir yakıt anahtarı servisi açılışta durdurur (T150); yalnız Ethereum servisine; tek ve günlük tavanla korunur (08 §3.7.5, T153) |
| Internal API key | Sidecar ↔ Backend `X-Internal-Key` | Sidecar başına ayrı Docker secret (`steam_/blockchain_/ethereum_sidecar_internal_key`, T171a); backend ve sidecar aynı dosyayı okur, ≥ 32 karakter. Döndürme: dosya + iki ucun birlikte yeniden oluşturulması (DEPLOY_RUNBOOK §L.9) |
| HMAC shared secret | Webhook imzalama secret'ı | Ağ başına ayrı Docker secret (`blockchain_webhook_secret`, `ethereum_webhook_secret`, T171a); backend ve ağın servisi aynı dosyayı okur, ≥ 32 karakter, iki ağınki farklı. Döndürme DEPLOY_RUNBOOK §L.9 |
| DB / Redis parolası | SQL Server `sa` parolası, Redis `requirepass` | Docker secret `mssql_sa_password` (SQL Server, yedek konteyneri, backend) ve `redis_password` (Redis, backend, Steam servisi), T171b; bağlantı dizeleri parolasız. Döndürme: DB'de önce `ALTER LOGIN`, sonra dosya; Redis'te dosya + üç servisin birlikte yeniden oluşturulması (DEPLOY_RUNBOOK §L.9) |
| Grafana yönetici parolası | Grafana `admin` kullanıcısı | Docker secret `grafana_admin_password` (T171b), yalnız Grafana'ya; boş volume'ün ilk açılışında uygulanır, sonra `grafana cli admin reset-admin-password` |
| Sağlayıcı API anahtarları | Steam Web API, TronGrid (birincil + yedek), Ethereum RPC URL'leri (anahtar URL'de) | Docker secret `steam_api_key` (backend + Steam servisi), `tron_api_key(_secondary)` (TRON servisi), `ethereum_rpc_primary_url` / `_backup_url` (Ethereum servisi), T171b. Döndürme: sağlayıcıda yenile, dosyayı yaz, servisi yeniden oluştur |
| Platform Steam hesabı yenileme belirteci (T172g) | Alıcının teklif listesini okuyan tek oturum (§3.2) | Docker secret `steam_platform_refresh_token`, **yalnız Steam servisine** (taklit servisine verilmez); değişken yolu (`STEAM_PLATFORM_REFRESH_TOKEN`) yalnız `NODE_ENV=development\|test`. Boş = oturum kurulmamış, servis açılır (uç 503 `PLATFORM_SESSION_NOT_CONFIGURED`); değişken, dosya+değişken ya da okunamayan bağlama servisi durdurur; süresi geçmiş / biçimi bozuk belirteç oturumu `down` yapar. Parola ve mobil doğrulayıcı sırrı saklanmaz. `WebBrowser` belirteci kendini yenileyemez: bitişten önce (alarm < 30 gün) giriş aracıyla yeniden alınır; sızıntıda Steam'de cihaz yetkileri kaldırılır + parola değişir (geçersiz kılıp kılmadığı **doğrulanmadı**) — DEPLOY_RUNBOOK §Q |
| Pazar yeri okuma hesabı yenileme belirteci (T187) | Pazar yerinin satıcı envanteri okumaları (§12.9) | Docker secret `steam_market_refresh_token`, **yalnız Steam servisine**; değişken yolu yalnız `NODE_ENV=development\|test`. Boş ya da geçersiz = girişsiz okuma, servis açılır (DEPLOY_RUNBOOK §Q.8) |
| JWT signing key | Access/Refresh token imzalama | Docker secret `jwt_secret` (T171a), yalnız backend'e, ≥ 32 karakter; rotation sırasında eski key `jwt_previous_secret` dosyasından geçici olarak valid kalır (grace period, DEPLOY_RUNBOOK §L.9) |

**Güvenlik kuralları:**

| Kural | Uygulama |
|---|---|
| Log maskeleme | Secret'lar asla log'a yazılmaz — middleware seviyesinde maskeleme |
| API response | Secret'lar asla API response'a dahil edilmez |
| Tron private key | Hedef: RAM'de minimum süre. **Bugün (T163):** sıcak anahtar ve tohum kökü süreç boyunca bellekte; depozit anahtarları imza başına türetilip bırakılır (§3.3 "Signing izolasyonu", KMS/HSM tetiği). Ethereum anahtarları için aynı durum |
| Git koruması | `.gitignore` + pre-commit hook ile secret dosyalarının repo'ya push edilmesi engellenir |

**Platform parametreleri bootstrap (06 §8.9):**

İlk kurulumda admin paneli henüz erişilemez olduğundan, yapılandırılmamış zorunlu SystemSetting parametreleri environment variable ile hydrate edilir. Startup sırası: (1) migration + seed, (2) `SKINORA_SETTING_{KEY_UPPER}` formatındaki env var override'lar uygulanır, (3) fail-fast kontrolü çalışır. Env var yalnızca `IsConfigured = false` parametreleri set eder — zaten yapılandırılmış parametreleri override etmez. Lansman sonrası parametreler admin panelinden yönetilir.

---

## 4. İşlem State Machine

### 4.1 Durumlar

| Durum | Açıklama |
|---|---|
| `CREATED` | İşlem oluşturuldu, alıcı bekleniyor |
| `ACCEPTED` | Alıcı kabul etti, satıcının hazırlık onayı bekleniyor |
| `SELLER_CONFIRMED` | Satıcı göndermeye hazır olduğunu onayladı, ödeme bekleniyor. Ödeme adresi bu duruma girildiğinde alıcıya açılır |
| `PAYMENT_RECEIVED` | Ödeme doğrulandı ve emanete alındı, satıcının item'ı doğrudan alıcıya göndermesi bekleniyor |
| `ITEM_DELIVERED` | Teslimat doğrulandı. İşlem **mutabakat süresinde** (varsayılan 7 gün, T172g) — Steam takas koruması bitip eşyanın izi alıcının korumasız bağlamında iki ayrı okumada görülene kadar ödeme yapılmaz (02 §4.5.1, §4.4a) |
| `COMPLETED` | İşlem tamamlandı |
| `CANCELLED_TIMEOUT` | Timeout nedeniyle iptal |
| `CANCELLED_SELLER` | Satıcı tarafından iptal |
| `CANCELLED_BUYER` | Alıcı tarafından iptal (ödeme öncesi) |
| `CANCELLED_ADMIN` | Admin tarafından iptal (flag reddi veya doğrudan iptal) |
| `REFUNDED` | Dispute alıcı lehine sonuçlandırıldı, ödeme iade edildi (terminal) |
| `FLAGGED` | Fraud tespiti nedeniyle durduruldu |

> **v3.0 değişikliği (P2P):** `TRADE_OFFER_SENT_TO_SELLER` → `SELLER_CONFIRMED`; `ITEM_ESCROWED` ve `TRADE_OFFER_SENT_TO_BUYER` kaldırıldı. Platform trade offer göndermediği ve item emanete alınmadığı için bu durumların karşılığı yoktur (02 §2.1). Durum adları bilinçli olarak yeniden adlandırıldı, yeniden anlamlandırılmadı: `TransactionHistory`, audit log ve dispute delili kalıcı kayıttır; hiçbir item'ın emanette olmadığı bir duruma `ITEM_ESCROWED` adını bırakmak bu kayıtları yanıltıcı hale getirirdi.

### 4.2 Durum Geçişleri

```
İşlem oluşturma isteği
        │
   Flag kontrol
        │
   ┌────┴─────────────────┐
   ▼                      ▼
FLAGGED                 CREATED ── (flag yoksa, normal akış)
   │
   ├── admin_approve ──→ CREATED
   └── admin_reject  ──→ CANCELLED_ADMIN

Emergency Hold: State değiştirmez — herhangi bir aktif state'te uygulanabilir (bkz. §4.5)

CREATED ──→ ACCEPTED ──→ SELLER_CONFIRMED ──→ PAYMENT_RECEIVED ──→ ITEM_DELIVERED ──→ COMPLETED
   │            │                │                     │                   │
   │ timeout    │ timeout        │ timeout             │ timeout           │ admin_resolve_refund
   │ (alıcı)    │ (SATICI)       │ (alıcı)             │ (SATICI)          ↓
   │            │                │                     │                REFUNDED
   │ seller_cancel               │ seller_cancel       │ seller_cancel
   │ buyer_cancel                │ buyer_cancel        │ (buyer_cancel YOK)
   ↓            ↓                ↓                     ↓
CANCELLED_*  CANCELLED_*     CANCELLED_*          CANCELLED_*
(iade yok — para henüz gönderilmedi)             (para alıcıya iade)

Item hiçbir durumda platformda bulunmaz — "item iadesi" diye bir geçiş yan etkisi yoktur.
```

**İptal ve red geçişleri detayı:**

| Kaynak Durum | Trigger | Hedef Durum | İade |
|---|---|---|---|
| CREATED | timeout | CANCELLED_TIMEOUT | Yok — sorumlu: alıcı |
| CREATED | seller_cancel | CANCELLED_SELLER | Yok |
| CREATED | buyer_cancel | CANCELLED_BUYER | Yok |
| ACCEPTED | seller_confirm_ready | SELLER_CONFIRMED | — (guard: item hâlâ tradeable ve izi ilandakiyle aynı, alıcı MA aktif, alıcının teklif listesi tabanı alındı — T172g, §4.4a) |
| ACCEPTED | timeout | CANCELLED_TIMEOUT | Yok — **sorumlu: satıcı** (hazırlık onayı vermedi) |
| ACCEPTED | seller_decline | CANCELLED_SELLER | Yok |
| ACCEPTED | seller_cancel | CANCELLED_SELLER | Yok — `seller_decline` ile aynı sonuç, farklı tetikleyici (07 §7.7) |
| ACCEPTED | buyer_cancel | CANCELLED_BUYER | Yok |
| SELLER_CONFIRMED | confirm_payment | PAYMENT_RECEIVED | — (ödeme doğrulandı, teslimat süresi başlar) |
| SELLER_CONFIRMED | timeout | CANCELLED_TIMEOUT | Yok — sorumlu: alıcı (ödeme yapmadı) |
| SELLER_CONFIRMED | seller_cancel | CANCELLED_SELLER | Yok (guard: `PaymentReceivedAt is null`) |
| SELLER_CONFIRMED | buyer_cancel | CANCELLED_BUYER | Yok (guard: `PaymentReceivedAt is null`) |
| PAYMENT_RECEIVED | deliver_item | ITEM_DELIVERED | — (guard: teslimat kanıtı mevcut — 02 §9.2) |
| PAYMENT_RECEIVED | timeout | CANCELLED_TIMEOUT | Para alıcıya iade — **sorumlu: satıcı**. İptal uygulanmadan önce son bir teslimat doğrulaması çalışır; kanıt bulunursa geçiş `deliver_item`'a döner. **Yanlış-teslimat imzası bulunursa geçiş bekletilir** (02 §9.2 sessiz iptali yasaklar) ve satır admin'e eskale edilir; **admin dispute'u karara bağladıktan sonra bekletme kalkar** ve geçiş uygulanır (T131 — 02 §10.4, 03 §6.4). Sistemin kendi otomatik çözümü (`CLOSED`) bekletmeyi kaldırmaz: orada kimse bakmamıştır |
| PAYMENT_RECEIVED | seller_cancel | CANCELLED_SELLER | Para alıcıya iade. Satıcı göndermekten vazgeçebilir; itibar cezası uygulanır (02 §7) |
| PAYMENT_RECEIVED | buyer_cancel | — | **Kullanılamaz.** Ödeme sonrası alıcı tek taraflı iptal edemez (02 §7) |
| ITEM_DELIVERED | complete | COMPLETED | Guard: **mutabakat süresi doldu VE son kontrolde item hâlâ alıcıda** (02 §4.5.1) — kod karşılığı `SettlementVerifiedAt NOT NULL ∧ DeliveryReversedAt NULL`. Payout on-chain onaylandıktan sonra. Aynı çift payout ve sweep üreticilerinde de okunur; guard tek başına yetmez çünkü ikisi de COMPLETED'dan önce para hareket ettirir (06 §3.5) |
| ITEM_DELIVERED | delivery_reversed | REFUNDED | **Trade geri alınmış** — mutabakat kontrolünde eşyanın izi alıcının teklif listesinde (bağlam 16 ve 2) bulunamadı **ve satıcıdan gidişi görülmüşken satıcıda yeniden belirdi** (T172g, §4.4a) (iki taraflı kontrol, 02 §4.5.1). Satıcıya ödeme yapılmaz, para alıcıya iade edilir, satıcıya fraud işareti konur ve işlem itibar paydasına yazılır (06 §3.1). Tetikleyen tek yol `SettlementVerificationJob`; launch'ta `settlement.reversal_auto_refund_enabled` kapalı olduğu için dal otomatik işlemez, imza admin'e eskale edilir |
| ITEM_DELIVERED | admin_resolve_refund | REFUNDED | Para alıcıya iade. **Item geri alınamaz** — platform item'a erişemez, zarar geri alma imkânı olmadan satıcıya devredilir (02 §10.4). Bu geçiş teslimatın kanıtlandığı bir işlemde yapıldığı için **ayrı bir gerekçe** ister (`overrideReason`, 07 §9.30 AD29 — T131) |
| FLAGGED | admin_approve | CREATED | Flag kaldırılır, işlem normal akışa girer (03 §7.1) |
| FLAGGED | admin_reject | CANCELLED_ADMIN | İşlem iptal edilir. FLAGGED yalnızca creation-time'da tetiklendiği için varlık transferi henüz olmamıştır (03 §7.1) |
| CREATED / ACCEPTED / SELLER_CONFIRMED | admin_cancel | CANCELLED_ADMIN | Ödeme alınmışsa alıcıya iade; sebep zorunlu (03 §8.7) |
| PAYMENT_RECEIVED | admin_cancel | CANCELLED_ADMIN | Para alıcıya iade |
| SELLER_CONFIRMED / PAYMENT_RECEIVED / ITEM_DELIVERED | admin_resolve_refund | REFUNDED | Dispute alıcı lehine sonuçlandı — para alıcıya iade |
| ITEM_DELIVERED | admin_cancel | — | **Kullanılamaz.** Teslimat gerçekleşmiş, standart iptal uygulanamaz. Bu aşamada yalnızca `admin_resolve_refund` veya exceptional resolution geçerlidir (02 §7) |
| FLAGGED | admin_cancel | CANCELLED_ADMIN | Flag reject ile aynı etki, farklı tetikleyici |
| _(Emergency hold için bkz. §4.5 — state değiştirmez, flag mekanizmasıdır)_ | | | |

**Yeni trigger (v3.0):** `delivery_reversed` — mutabakat süresi sonundaki kontrolde item'ın alıcının envanterinde bulunmaması. Sistem tarafından üretilir, kullanıcı veya admin tetikleyemez.

**Kaldırılan trigger'lar (v3.0):** `send_trade_offer_to_seller`, `escrow_item`, `send_trade_offer_to_buyer` — platform trade offer göndermediği için karşılıkları yoktur. `buyer_decline` de kaldırıldı; tek üreticisi platformun gönderdiği trade offer'ın reddiydi, `buyer_cancel` yeterlidir.

> **Not:** Ödeme yapıldıktan sonra **alıcı** tek taraflı iptal edemez (02 §7). Satıcı ise edebilir — bu bilinçli bir karardır: kapatılsaydı, göndermek istemeyen satıcı hiçbir şey yapmayıp timeout'u beklerdi ve alıcı parasına daha geç kavuşurdu.
>
> **Not:** ACCEPTED durumunda satıcının iki eşdeğer çıkışı vardır: `seller_decline` (hazırlık isteğini reddetme, 03 §2.3) ve `seller_cancel` (genel iptal ucu, 07 §7.7). İkisi de `CANCELLED_SELLER` üretir ve aynı iptal alanlarını damgalar; ayrı tetikleyici olarak korunmaları niyeti `TransactionHistory` üzerinde ayırt edilebilir tutar. Yukarıdaki şema genişlik nedeniyle ACCEPTED sütununun iptal etiketlerini taşımaz — normatif liste bu tablodur.
>
> **Not:** Teslimat fazının timeout sorumlusu **satıcıdır**. Custodial modelde bu faz "alıcının teslim offer'ını kabul etmesi" olduğu için alıcıya aitti; P2P'de trade'i satıcı gönderdiği için sorumluluk da satıcıya geçti (02 §3.1). İtibar hesabı bu haritayı kullanır.
>
> **Not:** FLAGGED durumu yalnızca işlem oluşturma anında tetiklenir — fiyat sapması ve yüksek hacim flag'leri (03 §7). Admin onaylarsa işlem CREATED'a geçer, reddederse CANCELLED_ADMIN olur. Anormal davranış tespiti ise hesap düzeyinde çalışır — işlem FLAGGED state'ine geçmez, kullanıcının tüm fon akışı aksiyonları engellenir (03 §7.3).
>
> **Not:** Admin doğrudan iptal (admin_cancel) CREATED'dan PAYMENT_RECEIVED'a kadar olan aktif state'lerden (+ FLAGGED) tetiklenebilir. ITEM_DELIVERED sonrası admin cancel kullanılamaz — bu aşamada yalnızca exceptional resolution geçerlidir (02 §7). Flag reddi (admin_reject) ise sadece FLAGGED state'ten. İkisi de CANCELLED_ADMIN sonucunu üretir (02 §7, 03 §8.7).
>
> **Not:** Emergency hold mekanizması için bkz. §4.5. Hold bir state değişikliği değil, mevcut state üzerine uygulanan dondurma mekanizmasıdır (06 Data Model: `TimeoutFreezeReason` enum'u ile uyumlu).

### 4.3 Teknoloji

| Bileşen | Karar | Gerekçe |
|---|---|---|
| State machine | **Stateless** (.NET kütüphanesi) | Lightweight, production-proven, guard ve side effect desteği |
| Geçiş kuralları | Deklaratif — durumlar, trigger'lar, guard'lar tek yerde | Invalid geçiş otomatik engellenir |
| Side effect'ler | OnEntry/OnExit handler'ları | Duruma girerken bildirim gönder, timeout başlat vb. |

### 4.4 Timeout Yönetimi

| Yaklaşım | Karar |
|---|---|
| Scheduler | **Hangfire** — delayed job scheduling |
| Mekanizma | Her timeout gerektiren duruma girildiğinde bir delayed job schedule edilir. Süre dolduğunda job çalışır ve state machine üzerinden `TimeoutExpired` trigger'ını ateşler. |
| Persistence | Hangfire job'ları **SQL Server'da** saklanır — Redis çökse bile timeout'lar çalışmaya devam eder |
| Uyarı eşiği | Admin tarafından oran olarak ayarlanır (02 §3.4). Süre dolmadan belirtilen oran gerildiğinde Hangfire delayed job `TimeoutWarningEvent` üretir |
| Downtime | Bakım/kesinti durumunda timeout süreleri dondurulur (ürün kararı). Mekanizma için bkz. "Platform-geneli downtime politikası" |
| Blockchain degradasyonu | Blockchain doğrulama altyapısı sağlıksız olduğunda (node/indexer erişim kaybı) ödeme adımındaki aktif işlemlerin timeout süreleri dondurulur. Health check başarısız → otomatik freeze; admin manuel tetikleme de mümkün. Altyapı normale dönünce gecikmeli ödeme tespiti otomatik yapılır (02 §3.3) |
| Emergency hold | Admin emergency hold uygulanan işlemlerde timeout durur. Hold kaldırılınca timeout kaldığı yerden devam eder (bkz. §4.5, 02 §7) |

> **Aşama ayrımı:** Ödeme aşaması (SELLER_CONFIRMED) per-transaction Hangfire delayed job ile yönetilir. Diğer aşamaların deadline'ları (`AcceptDeadline`, `SellerConfirmDeadline`, `DeliveryDeadline`) periyodik scanner/poller job ile enforce edilir (06 §3.5).
>
> **v3.0 notu:** Önceki sürümde `TradeOfferToSellerDeadline` ve `TradeOfferToBuyerDeadline` alanları tanımlıydı ancak ileri akışta hiçbir yerde set edilmiyordu — o iki timeout fazı pratikte hiç tetiklenmiyordu. P2P geçişiyle bu alanlar `SellerConfirmDeadline` ve `DeliveryDeadline` olarak yeniden adlandırıldı ve **gerçekten armlanır** hale geldi. Teslimat fazının deadline'ı, satıcı non-delivery riskine karşı tek zaman sınırı olduğu için kritiktir.

> **Teslimat timeout'unda özel davranış:** `DeliveryDeadline` dolduğunda iptal doğrudan uygulanmaz; önce bir teslimat doğrulama turu çalıştırılır (02 §9.2). Kanıt bulunursa işlem `ITEM_DELIVERED`'a ilerletilir. Bunun sebebi, satıcı item'ı göndermiş olmasına rağmen alıcı onay vermediğinde haksız iade yapılmasını önlemektir.

**Timeout job yaşam döngüsü:**

| Konu | Karar |
|---|---|
| Stale job koruması | Job çalıştığında state machine guard'ı mevcut state'i ve transaction version'ını doğrular. State zaten değişmişse (kullanıcı timeout'tan önce aksiyon aldıysa) trigger reddedilir — işlem etkilenmez |
| Eski job iptali | State değişiminde önceki state'in timeout job'ı Hangfire üzerinden iptal edilir (`BackgroundJob.Delete`). Guard koruması ek güvence sağlar (belt-and-suspenders) |
| Freeze mekanizması | Timeout dondurulduğunda: aktif job iptal edilir, kalan süre transaction'da kaydedilir (`TimeoutRemainingSeconds`). Freeze kaldırıldığında kalan süre ile yeni job schedule edilir |
| Freeze/resume kaydı | Transaction'da `TimeoutFreezeReason`, `TimeoutFrozenAt`, `TimeoutRemainingSeconds` alanları (06 Data Model ile uyumlu) |

> **Otorite:** Reschedule'ın kaynağı `TimeoutRemainingSeconds`'tır. Deadline field'ları bu değerden türetilir (06 §8.1).

**Platform-geneli downtime politikası:**

Tekil transaction freeze'den farklı olarak, planlı bakım veya beklenmedik tam kesinti durumunda platform genelinde tüm timeout'lar etkilenir:

| Senaryo | Mekanizma |
|---|---|
| Planlı bakım | Admin maintenance mode flag'i aktif eder → Hangfire `BackgroundJobServer` graceful shutdown yapılır (`Dispose`), yeni timeout job'ları schedule edilmez, mevcut job'lar tetiklenmez. Kullanıcılara önceden bildirim gönderilir (02 §3.3) |
| Beklenmedik kesinti | Backend çöker → Hangfire job'ları SQL Server'da kalır. Backend restart'ta: başlatma sırasında son bilinen uptime ile şimdiki zaman arasındaki fark (outage window) hesaplanır |
| Restart sonrası recovery | 1) Outage window boyunca overdue olmuş timeout job'ları hemen ateşlenmez. 2) Tüm aktif işlemlerin timeout süreleri outage window kadar uzatılır (reschedule). 3) Uzatma işlemi tamamlandıktan sonra Hangfire processing resume edilir |
| Uptime tracking | Heartbeat job'ı 30 saniyede bir `LastHeartbeat` timestamp'ını DB'ye yazar. Restart'ta son heartbeat ile şimdiki zaman farkı = outage window. **T223:** iş kendini yenileyen bir zincirdir; backend çalışırken durursa sonraki açılış aradaki bütün süreyi kesinti sayar ve süreleri fazladan uzatırdı. Bekçi onu 2 dakika içinde yeniden başlatır (§5.1) |
| Audit | Maintenance mode giriş/çıkış ve otomatik timeout uzatma işlemleri AuditLog'a kaydedilir |

### 4.4a Teslim ve Mutabakat Kararı — Eşya İzi (T172g)

Steam Takas Koruması (Temmuz 2025) takasla gelen eşyayı alıcının herkese açık envanterinde 7 gün göstermez; sınıf sayımı bu pencerede sonuç üretmez. Teslim ve mutabakat kararı bu yüzden eşyanın **izine** ve alıcının **teklif listesine** dayanır (02 §9.2, §4.5.1). Okuma yolu: backend → `ISteamInventoryReader.ReadPartnerTraceAsync` → sidecar `GET /api/partner-inventory/:steamId?token=` (§3.2, 08 §2.4.1). Sertifikanın çözümü **backend**'dedir (`Skinora.Shared.Steam.ItemCertificateDecoder`, `ItemTrace`; saf fonksiyonlar, karar girdisi olduğu için sidecar yalnız ham değeri taşır — 08 §2.3).

| Aşama | Ne olur | Sonuç |
|---|---|---|
| İlan (`TransactionCreationService`) | Satıcının okumasındaki sertifika çözülür; ham hex `ItemCertificate`, iz `ItemTraceKey` olur. İz yoksa (sertifika yok, aşınma/desen eksik, itemid ≠ asset id) ilan reddedilir | 422 `ITEM_NOT_TRACEABLE` |
| Hazır-onay (`TransactionReadinessService`) | Taze satıcı okumasında iz yeniden çıkarılır: aynıysa `ItemTraceConfirmedAt`, farklıysa ret (`ITEM_NO_LONGER_AVAILABLE`), izsiz ilan `ITEM_NOT_TRACEABLE`. Sonra alıcının teklif listesi (bağlam 2 + 16) okunur: `READ` → `BuyerTraceBaselineAt`; izle eşleşme varsa ayrıca `BuyerTraceAlreadyHeldAt` (otomatik teslim ve mutabakat kapanır); `INVALID_LINK` → `BUYER_TRADE_URL_INVALID` + alıcıya `BuyerTradeUrlInvalidEvent`; `UNREADABLE` → `STEAM_UNAVAILABLE` (ödemeden önce, kimsenin parası bağlı değil) | Taban |
| Teslim (`DeliveryVerificationService`; polling, süre sonu, itiraz, alıcı onayı turları) | Satıcı okuması aynen. Alıcı tarafı: iz ∧ taban dolu ∧ `AlreadyHeld` boş → alıcının listesi okunur; **tek** eşleşme (16 ya da 2) → `BUYER_TRACE_SEEN` ve alıcı tarafı "bilinen"; birden çok eşleşme, `AlreadyHeld`, okunamama → alıcı tarafı **bilinmiyor** (asla Delivered/yanlış-teslim imzası değil). İz yoksa eski sınıf sayımı | Kanıt bayrakları (06 §3.5a) |
| Mutabakat (`SettlementVerificationJob` → `SettlementVerificationService` → `SettlementTraceDecision.Decide`) | Satır `PayoutEligibleAt` (teslim + `payout_settlement_days`) çevresindeki sık okuma penceresinde 20 sn'de bir, sonrasında 15 dk'da bir (`settlement.trace_read_interval_minutes`) alıcının listesinden okunur (aşağıda "Okuma sıklığı"); karar saf fonksiyondadır | Aşağıdaki tablo |

**Teslim kanıtı.** Yeterlilik: `BUYER_CONFIRMED ∨ (SELLER_ASSET_GONE ∧ (INVENTORY_DELTA ∨ BUYER_TRACE_SEEN))`. Yanlış-teslim imzası: `SELLER_ASSET_GONE ∧ ¬INVENTORY_DELTA ∧ ¬BUYER_TRACE_SEEN` (alıcı tarafı bilinen ve izin gelmediği hâlde). **İz yolu** (`SELLER_ASSET_GONE ∧ BUYER_TRACE_SEEN`, `IsTraceProof`) açılış kapısını `delivery.inventory_evidence_auto_release_enabled` beklemeden `ITEM_DELIVERED` yapar (sahip kararı 2026-12-08); sayım yolu kapının arkasında kalır. Süre sonunda eşya satıcıdaysa iptal + iade (`SellerProvenToStillHoldTheItem`), gitmiş ama alıcı tarafı okunamıyorsa bekletme sürer ve süre sonundan `settlement.unreadable_escalation_hours` sonra admin'e **bir kez** `DELIVERY_BUYER_UNREADABLE` uyarısı gider (`DeliveryUnreadableAlertedAt`; yalnız görünürlük).

**Mutabakat kararı** (`SettlementTraceDecision`, ayarlar 06 §3.17 Id 61, 62, 84–86):

| Okuma | Adım | Sonuç |
|---|---|---|
| Okunamadı (`UNREADABLE` / `INVALID_LINK`) | `Unreadable` | `Inconclusive`: tur tekrarlanır; `settlement.unreadable_escalation_hours` (48 sa) sonra admin. `INVALID_LINK` ayrıca bildirim |
| Aynı izli > 1 eşya | `TwinTrace` | Admin — `SETTLEMENT_TRACE_AMBIGUOUS` (yapışkan) |
| Tek eşleşme, bağlam 16 | `WaitProtected` | Bekle (süre tavanı aşağıda). 2'de görülmüş damga varsa (`WaitProtectedAgain`) damga sıfırlanır + uyarı logu |
| Tek eşleşme, bağlam 2, damga yok | `WaitFirstUnprotected` | `SettlementUnprotectedFirstSeenAt` = şimdi; bekle |
| Tek eşleşme, bağlam 2, damgadan ≥ `settlement.unprotected_second_sighting_minutes` (10 dk; T172r öncesi 60) | `Verified` (`PayoutEligibleAt`'ten önceyse `VerifiedBeforeEligible`: `SettlementSightingsCompletedAt` damgalanır, bekle) | `ClearForPayoutAsync` → `SettlementVerifiedAt` (yapışkan eskalasyon denetimi aynen) |
| Tek eşleşme, bağlam 2, damgadan < 10 dk | `WaitSecondSighting` | Bekle (aynı tur iki kez sayılmaz: damga ilk okumada yazıldığı için ikinci görüş her zaman sonraki turdur) |
| Alıcıda yok, bağlam 2 damgası var | `LeftAfterUnprotected` | Admin — `SETTLEMENT_AMBIGUOUS_DEPARTURE` |
| Alıcıda yok, damga yok | `NotWithBuyer` | Satıcı tarafı okunur (kayıtlı takas bağlantısı varsa teklif listesi, yoksa anonim açık envanter): satıcıda iz var **ve** satıcıdan gidiş görülmüşse (`SELLER_ASSET_GONE` ya da alıcıda iz görülmüş) → geri alma imzası (`ReversalSignature`; `settlement.reversal_auto_refund_enabled` kapalıyken admin `SETTLEMENT_REVERSAL_GATED`); değilse `AmbiguousDeparture` (admin) |

**Okuma sıklığı (T172r, `SettlementReadSchedule`; proje sahibi kararı 2026-12-27).** Koruma bitince alıcı eşyayı taşıyabilir; platform onu korumasız bağlamda iki kez görmeden taşırsa ayrılma geri almadan ayırt edilemez ve dürüst satıcının ödemesi admin'i bekler. Bu yüzden:

- **Sık okuma penceresi** `[PayoutEligibleAt − 10 dk, PayoutEligibleAt + 2 sa)`; ilk bağlam-2 görüşü kaydedildiyse son, ikinci görüş süresi kadar (10 dk) ileri gider. Son sabittir: yeniden başlayan sayım pencereyi açık tutamaz.
- **Bütçe:** bütün işlemler için birlikte 20 sn'de **bir** okuma (= 6 istek/dk, platform kuyruğunun yarısı; 08 §2.6). Sıradaki satır en uzun süredir okunmayandır, yani 1 işlem 20 sn, 2 işlem 40 sn, 3 işlem 60 sn arayla okunur. Son okuma zamanı veritabanından gelir (`SettlementCheckedAt`); yeniden başlatma ya da ikinci örnek bütçeyi katlamaz.
- **Olağan sıra** (pencere sonrası ve eskale edilmiş satırlar): tur başına en çok bir okuma, 30 sn'de bir (sık okuma sürerken 60 sn'de bir); satır başına 15 dk, eskale edilmişte 1 saat. İki sıra dolu iken toplam en çok 8 istek/dk.
- **Okuma istemeyen satırlar** (izsiz, tabansız, erken tamamlanmış çift) sıra beklemez; tur başına en çok 10.
- **İş** 10 sn'de bir koşar (`*/10 * * * * *`; Hangfire `SchedulePollingIntervalSeconds` 5 — kütüphane varsayılanı 15 sn turları atlar, ölçüldü). Süren bir tur varken gelen tur **beklemeden biter** (`SkipWhenRunning`, dağıtık kilit, sıfır bekleme); `DisableConcurrentExecution` bekleyen turlarla ödeme gönderen worker'ları tutardı. Yeniden deneme yoktur, sonraki tur 10 sn sonradır.
- **Kapatma:** `SettlementFastPoll:Enabled=false` (yeniden başlatma ister) T172r öncesi davranışa döner: `PayoutEligibleAt`'ten önce okuma yok, sonra 15 dk.

**`PayoutEligibleAt`'ten önce karar yok (T172r).** Erken okuma yalnız kaydeder (`SettlementTraceDecision.HoldUntilEligible`); `SettlementVerifiedAt`, otomatik iade ve eskalasyon bu andan önce olmaz ve aynı kural paranın hareket ettiği yerde (`SettlementVerificationJob`) ikinci kez denetlenir. Erken tamamlanan görüş çifti `SettlementSightingsCompletedAt`'te saklanır; `PayoutEligibleAt` gelince yeniden okumadan `Verified` olur — koruma bittiği kanıtlanmıştır, alıcının eşyayı sonradan taşıması bunu bozmaz. (Varsayılan ayarlarla, ilk okuma 10 dk önce ve süre 10 dk olduğu için, çift en erken `PayoutEligibleAt`'te tamamlanır; kolon ayar küçültüldüğünde devreye girer.)

**Anomali ikinci görüş süresi kadar sürmeli (T172g doğrulama tur 1, B-1/B-4; T172r).** `TwinTrace`, `LeftAfterUnprotected` ve `NotWithBuyer` (ve bunlardan çıkan `SETTLEMENT_TRACE_AMBIGUOUS`, `SETTLEMENT_AMBIGUOUS_DEPARTURE`, geri alma imzası) yapışkan eskalasyona ancak ilk görülüşünden **en az `settlement.unprotected_second_sighting_minutes` (10 dk) sonra**, araya temiz okuma girmeden hâlâ görülüyorsa döner (`SettlementTraceDecision.ConfirmAnomaly`; T172r öncesinde "art arda iki okuma" — 20 sn arayla iki okuma aynı geçici hâli gösterebilir). O zamana kadar anormal okuma `AnomalyUnconfirmed` olur: beklenir, `SettlementAnomalySeenAt` damgalanır, satıcı tarafı okunmaz. Arada temiz bir okuma gelirse damga silinir; okunamayan tur okuma sayılmaz. Bu kural yalnız eskalasyonu geciktirir (sık okumada 10 dk, sonrasında bir okuma ≈ 15 dk), ödemeyi öne çekmez: anomaliden sonraki ilk temiz bağlam-2 görüşü **yeni ilk görüş** olur, yani `Verified` yine araya anomali girmemiş, ≥ 10 dk arayla iki bağlam-2 görüşü ister. **Tek okumada aynı assetid iki bağlamda** görülürse (koruma 16 isteği ile 2 isteği arasında bittiyse) bu tek eşleşmedir ve bağlam 2 sayılır (`PartnerTraceReadResult.Read`; teslim, mutabakat ve hazır-onay tabanı için aynı).

**Bekleme tavanı (T172g doğrulama tur 2, S1).** Bekleyen her adım (`WaitProtected`, `WaitProtectedAgain`, `WaitFirstUnprotected`, `WaitSecondSighting`, `AnomalyUnconfirmed`) `now > PayoutEligibleAt + settlement.protection_overdue_hours` (48 sa) olduğunda `ProtectionOverdue`'ya döner → admin `SETTLEMENT_PROTECTION_OVERDUE`, **bir kez** (`SettlementTraceDecision.CapOverdue`, `Decide`, `ConfirmAnomaly` ve `HoldUntilEligible`'dan sonra; idempotency `SettlementEscalatedAt`'te). Nedenden bağımsızdır: eşya hâlâ 16'da, ikinci görüş tamamlanmadı ya da anormal ve temiz okumalar dönüşümlü geliyor (ikisinin sayımı da hiç dolmuyor; tavan olmadan işlem sessizce süresiz beklerdi). Olayın ayrıntısı nedeni adıyla yazar. Tavan **ödeme açmaz**: `Verified`, eskale eden adımlar ve okunamayan tur değişmez (okunamama kendi eşiğindedir, `settlement.unreadable_escalation_hours`); damgalar taşınır. Gerekçe 0 sınıfındadır (yapışkan değil): sonra iki temiz bağlam-2 görüşü gelirse tur yine `Verified` olur ve ödeme yine `outbound.auto_send_enabled` kapısından geçer; bu arada teyit edilen bir anomali gerekçeyi yükseltir.

Savunma dalları (ön okumasız, ilk turda admin): iz yok → `SETTLEMENT_UNTRACEABLE_ITEM`; `BuyerTraceAlreadyHeldAt` dolu → `SETTLEMENT_TRACE_ALREADY_HELD`; teslim tabanı yok → `SETTLEMENT_NO_DELIVERY_REFERENCE`. **Ödeme** `Verified` ile açılmaz: satıcı ödemesi ve depozit sweep'i yine `outbound.auto_send_enabled` admin onay kapısından (§3.3) geçer. Her okuma — teslim, mutabakat ve satıcı tarafı — yalnız-ekleme `PartnerInventoryObservations` tablosuna yazılır (06 §3.5c); yalnız sayılar ve eşleşen asset id saklanır, alıcının geri kalan envanteri saklanmaz.

**Geçersiz takas bağlantısı.** Okuma `INVALID_LINK` dönerse işlem `BuyerTradeUrlInvalidSince` ile damgalanır, alıcıya `BUYER_TRADE_URL_INVALID` bildirimi gider (`BuyerTradeUrlInvalidEvent`; en çok 24 saatte bir, `BuyerTradeUrlInvalidNotifiedAt`) ve alıcı `PUT /transactions/:id/buyer-trade-url` (07 §7.6c) ile yenisini kaydeder; satıcının teslim bağlantısı aynı kolondan üretildiği için o da düzelir.

### 4.5 Emergency Hold Mekanizması

Emergency hold bir state değişikliği değil, herhangi bir aktif state üzerine uygulanan dondurma mekanizmasıdır. Transaction mevcut state'inde kalır.

> **06 Data Model ile uyum:** `EMERGENCY_HOLD`, `TransactionStatus` enum'unda bir state olarak değil, `TimeoutFreezeReason` enum'unda bir değer olarak tanımlıdır.

| Konu | Karar |
|---|---|
| Uygulama | Transaction'da `IsOnHold` flag'i + `TimeoutFreezeReason = EMERGENCY_HOLD` |
| Tetikleyici | Admin tarafından manuel (sanctions eşleşmesi, hesap ele geçirme şüphesi vb.) veya sanctions eşleşmesinde otomatik (02 §14.0) |
| Etki | Timeout durur, kullanıcı aksiyonları engellenir (state machine guard), state geçişi bekletilir |
| Yetki | Ayrı `EMERGENCY_HOLD` yetkisi gerektirir (02 §7) |
| Kaldırma | Admin hold'u kaldırır → `IsOnHold = false`, timeout kaldığı yerden devam eder (§4.4 freeze mekanizması) |
| Hold + iptal | Admin hold'daki işlemi iptal edebilir → CANCELLED_ADMIN. ITEM_DELIVERED sonrası standart iptal yapılamaz, exceptional resolution başlatılır (02 §7, 03 §8.8) |
| Toplu hold | Sanctions eşleşmesinde kullanıcının tüm aktif işlemlerine otomatik hold uygulanır (03 §11a.3) |
| Audit | Hold uygulama, kaldırma ve iptal aksiyonları AuditLog'a kaydedilir, sebep zorunlu |

> **Karşılıklı constraint:** `IsOnHold = 1` ise `TimeoutFrozenAt NOT NULL` ve `TimeoutFreezeReason = EMERGENCY_HOLD` zorunlu; `TimeoutFreezeReason = EMERGENCY_HOLD` ise `IsOnHold = 1` zorunlu (06 §3.5).

---

## 5. Event Sistemi

### 5.1 Outbox Pattern

State geçişlerinde event kaybı kabul edilemez. Outbox Pattern bu garantiyi sağlar:

```
1. State geçişi + OutboxMessages tablosuna event yazma → AYNI DB TRANSACTION
2. Outbox Dispatcher (kendini yenileyen Hangfire işi, 5 sn) → tabloyu poll eder
3. İşlenmemiş event'leri okur → ilgili consumer'ları in-process çağırır
4. Başarılı → event'i "processed" işaretler
```

**Garanti:** DB transaction commit olduysa event kesinlikle işlenecek. Uygulama çökse bile Hangfire restart'ta kaldığı yerden devam eder (job'lar SQL Server'da).

> **Dağıtıcı ölürse (T223, ⚠ PARA):** dağıtıcı kendini her turda yeniden zamanlar. Hangfire'ın zamanlayıcısı bir veritabanı kopmasında bu halkayı kuyruğa koyamayabilir; T223'ten önce backend yeniden başlayana kadar hiçbir olay işlenmezdi (kesinleşen ödeme işlemi ilerletmez, bildirim çıkmaz). Backend içindeki bekçi döngüsü (`JobChainKeeper`, 10 sn) gecikmeli işleri kuyruğa koyar ve 2 dakika susan zinciri yeniden başlatır; biriken kayıtlar yazılış sırasıyla işlenir, aynı olay iki kez etki etmez (`ProcessedEvents`). Aynı düzen süre tarayıcısı (`DeadlineScannerJob`) ve heartbeat için de geçerlidir. Kurallar 09 §13.4, alarmlar §9.3.

> **Dispatcher davranışı (T150 ile güncellendi):** Her turda önce en eski PENDING kayıtlar okunur ve önce onlar işlenir; ardından **zamanı gelmiş** FAILED kayıtlar (`NextAttemptAt <= şimdi`, en uzun bekleyen önce), PENDING'in bıraktığı yerlere artı yeniden denemelere ayrılmış sabit sayıda yere (varsayılan 10). FAILED kayıtlar PENDING'e geri dönmez. Her başarısızlıkta `RetryCount` artar ve sonraki deneme üstel geri çekilmeyle ertelenir (5 sn · 2^(n−1), en çok 15 dk). Admin alert `MaxRetryCount`'a ulaşan denemede **bir kez** verilir; kayıt bırakılmaz, 15 dk'da bir denenmeye devam eder (bir ağın servisi düştüğünde izleme başlatma olayları servis dönünce yine teslim edilmeli). Gerekçe: eskiden FAILED kayıtlar her yoklamada en eskiden yeniden okunuyordu; yapılandırılmış ama erişilemeyen bir ağın parti kadar başarısız olayı TRON'unkiler dahil bütün kuyruğu durdurabiliyordu (T148 doğrulaması N1, 06 §3.18).

> **Yarıda hata veren olay (2026-12-31, ⚠ PARA):** tüketiciler dağıtıcının veritabanı bağlamını paylaşır. Eskiden hata veren tüketicinin o ana kadar eklediği kayıtlar bağlamda kalıyor, ilk kaydetmede (tur sonunda ya da sıradaki para tüketicisinin kendi kaydında) yazılıyordu; yeniden deneme ikincisini yazıyordu. Kurallar:
>
> - **Her olay kendi iş birimidir.** Bağlam her olaydan önce ve her hatadan sonra boşaltılır. Olayın kayıtları ile `PROCESSED` durumu birlikte yazılır; tur sonunda toplu kayıt yoktur.
> - **Hata veren tüketicinin yazılmamış kayıtları hiçbir yolla yazılmaz.** `FAILED`, deneme sayısı, hata metni ve sonraki deneme anı bağlamdan ayrı, tek komutla yazılır.
> - **Bir olayın birden çok tüketicisi varsa** biten tüketicinin kayıtları `ProcessedEvents` işaretiyle birlikte, sıradaki başlamadan yazılır. Sonraki hata verirse biten korunur ve yeniden denemede atlanır.
> - **Açılmayan iade o olay için kesindir.** `PaymentRefundToBuyerConsumer` iadeyi engellediğinde (satıcı ödemesi gitmiş olabilir, eski iadenin kaynağı bilinmiyor, tutar eşiğin altında) alarmı, denetim kaydını ve kendi işaretini tek kayıtta yazar. Yeniden denemede ikinci alarm çıkmaz ve neden ortadan kalksa bile, yöneticiye "engellendi" denmiş iade kendiliğinden açılmaz. Aynı işlem için **yeni** bir iade olayına yeniden karar verilir. İşaret yazılmayan tek dal: pazar yerinde kabul edilmiş ödeme yoksa (§12.7) tüketici hiçbir şey yazmaz, alarmı olayın son tüketicisi verir; işaret yazılsaydı iki deneme arasında kabul edilen ödeme ne iade edilir ne alarm verirdi.
> - **Kaydetme hatası da o olayın hatasıdır** (1205, kısıt): yalnız o olay `FAILED` olur, turun öteki olayları etkilenmez.
> - **Bağlantı koptuysa tur bitebilir.** Ölü bağlantı, kapanması arka planda bitene kadar (ölçülen ~11 ms) yeniden kullanılabiliyor: o zaman hatanın yazımı ve sıradaki olayın okunması da düşer. Yazılamayan olay ve kalan olaylar sonraki turda, deneme sayıları artmadan verilir; hiçbir olay kaybolmaz, kimseye iki kayıt yazılmaz.
> - **Veritabanı yoksa tur biter.** Olayın satırı tüketiciden önce yeniden okunur; okunamazsa sıradaki olaylar denenmez ve deneme sayıları artmaz. Hata yazılamazsa satır olduğu gibi kalır, sonraki turda yeniden verilir.
> - **İki dağıtıcı:** satır bu arada başka dağıtıcıda ilerlediyse olay atlanır. İkisi aynı anda yazarsa `ProcessedEvents` tekliği birini reddeder; reddedilen, bitmiş olayı `FAILED` yapmaz.
>
> **Sınır:** tüketicinin kendi `SaveChanges`'i ve `ExecuteUpdate`'i hemen yazılır, geri alınmaz; canlı mesaj (SignalR) ve HTTP çağrısı da geri alınmaz (09 §9.3).

**Consumer Idempotency:** Dispatcher retry yaptığında aynı event birden fazla kez işlenebilir. Kritik consumer'larda (ödeme gönderimi, trade offer) bu kabul edilemez.

| Bileşen | Uygulama |
|---|---|
| Idempotency key | Her Outbox event'inin benzersiz `EventId`'si (GUID) |
| Tracking | `ProcessedEvents` tablosu — consumer event'i işledikten sonra `EventId`'yi kaydeder |
| Kontrol | Consumer event'i işlemeden önce `ProcessedEvents`'te var mı kontrol eder, varsa skip eder |
| Garanti | Event işleme + `ProcessedEvents` kaydı aynı DB transaction'da — ya ikisi birden olur ya hiçbiri |

**Dış sistem idempotency (Sidecar / Blockchain):**

`ProcessedEvents` mekanizması in-process consumer dedup'u sağlar. Ancak dış servislere (Steam Sidecar, Blockchain) yapılan HTTP çağrılarında ek koruma gereklidir:

| Sorun | Consumer event'i işler → sidecar'a HTTP call yapar → sidecar side effect'i gerçekleştirir (trade offer gönderir) → consumer `ProcessedEvents` commit'ten önce çöker → event replay → aynı side effect tekrar tetiklenir |
|---|---|
| **Çözüm** | **Uygulama** |
| Command-level idempotency key | Her HTTP isteğinde `X-Idempotency-Key` header'ı gönderilir (`EventId` veya `TransactionId + action türü`) |
| Receiver-side dedup | Sidecar ve blockchain servisleri gelen key'i paylaşılan SQL Server'da (idempotency tablosu) kaydeder. Aynı key ile gelen istek → önceki sonucu döndürür, side effect tekrarlanmaz. Container recreate/redeploy durumunda dedup geçmişi korunur |
| Receiver-side akış | 1) Key gelir → store'da kontrol. 2) Yoksa → key `in_progress` olarak kaydedilir. 3) Side effect çalıştırılır. 4) Sonuç key kaydına yazılır. Replay'de: key `in_progress` bulunursa → dış sistem durumu kontrol edilir (ör: trade offer var mı?), tamamlanmışsa sonuç döndürülür, yoksa retry edilir |
| Kapsam | Tüm kritik dış çağrılar: trade offer gönderimi, ödeme gönderimi, iade, sweep |

> **ExternalIdempotencyRecord detay:** DB schema: `UNIQUE(ServiceName, IdempotencyKey)` — servis bazlı scope. Concurrency: atomik insert-or-read + conditional update. Stale recovery: `LeaseExpiresAt` field — lease dolduktan sonra in_progress → failed reclaim. Exactly-once sınırı: receiver-side idempotency tek başına yeterli değil, downstream provider'da da idempotent işlem zorunlu (06 §3.21).

> **Garanti:** In-process dedup (ProcessedEvents) + dış servis dedup (X-Idempotency-Key + kalıcı store) birlikte çalışarak HTTP sınırı boyunca effectively-once (deduplicated command processing) semantik sağlar. Dağıtık sistemlerde teorik exactly-once garanti edilemez; bu model pratik olarak duplicate side effect'leri önler.

### 5.2 Event Dispatching

| Karar | Gerekçe |
|---|---|
| **Outbox + Hangfire polling** (MVP) | Broker katmanı yok — monolith'te tüm consumer'lar aynı process'te, in-process çağrı yeterli. Redis bağımlılığı ortadan kalkar, kritik event'ler SQL Server'da güvende |
| Büyüdüğünde | RabbitMQ'ya geçiş — event contract'lar aynı kalır, sadece transport değişir (dispatcher broker'a publish eder, consumer'lar broker'dan okur) |

**Neden broker yok (MVP)?** Skinora modüler monolith — tüm event consumer'ları aynı .NET process'in modülleridir. Steam ve Blockchain consumer'ları event'i in-process alır, ardından ilgili dış servise (Node.js sidecar / blockchain servisi) HTTP çağrısı yapar. Consumer'ın kendisi .NET'te çalışır; dış servisler yalnızca komut alıcısıdır. Event'i bir broker'a koyup aynı process'in başka thread'inin okuması yerine doğrudan çağırmak daha basit ve güvenilir.

### 5.3 Domain Event'ler

Her state geçişi bir domain event publish eder. Aşağıdaki tablo **kodda var olan olay adlarını** taşır — kavramsal ad değil, `Skinora.Shared/Events/` altındaki tipin kendisi. Bunun neden önemli olduğu tablonun altındaki nota yazılı.

| Event | Yayıncı | Consumer | Aksiyon |
|---|---|---|---|
| `TransactionCreatedEvent` | `TransactionCreationService` | Notification | Alıcıya davet bildirimi (`TRANSACTION_INVITE`) |
| `BuyerAcceptedEvent` | `TransactionAcceptanceService` | Notification, Realtime | Satıcıya "alıcı kabul etti, hazır mısın?" (`BUYER_ACCEPTED`) |
| `TransactionStatusChangedEvent`<br>(→ `SELLER_CONFIRMED`) | `TransactionReadinessService` | Notification, Realtime | Alıcıya ödeme adresi + tutar (`PAYMENT_WINDOW_OPEN`, 03 §3.4 adım 1) |
| `PaymentMonitorStartRequestedEvent` | `TransactionReadinessService` | `PaymentMonitorStartDispatcher` (Transactions) → Blockchain sidecar | Depozit adresinin aktif izleyicisini kur (T139). Tüketici sınıfı Transactions modülünde yaşar; "Blockchain" burada yan etkinin gittiği yerdir, tüketicinin bulunduğu modül değil |
| `PaymentReceivedEvent` | `AmountValidationService`<br>`.AdvanceStateMachineAsync` | Notification, Realtime | Satıcıya "ödeme alındı" (`PAYMENT_RECEIVED`) + `PaymentConfirmed` push. Push **işlem odasına** gider (`SendAsync(TransactionId, …)`), yani odaya katılmış her iki taraf alır. **Para bilgisini taşır** (tutar / token / txHash) |
| `TransactionStatusChangedEvent`<br>(→ `PAYMENT_RECEIVED`) | `AmountValidationService`<br>`.AdvanceStateMachineAsync` | Notification, Realtime | **Satıcıya "para emanette, item'ı doğrudan alıcıya gönder"** (`DELIVERY_EXPECTED`, 03 §3.5 adım 2) + `StatusChanged` push. Aynı unit-of-work'te teslimat penceresi damgalanır (T124). P2P'de satıcıyı dürten **tek** çağrı budur (T140) |
| `TransactionStatusChangedEvent`<br>(→ `ITEM_DELIVERED`) | `DeliveryConfirmationService`<br>`DeliveryTimeoutRound`<br>`DeliveryDisputeRound`<br>`DeliveryPollingJob` (kapı açıkken) | Realtime | **Yalnız gerçek-zamanlı rozet — inbox bildirimi YOKTUR** (03 §3.5 adım 9; 06 §2.13 kataloğunda tanımlı değil). Süre sonu turu ve teslimat taraması geçişi aynı yardımcıyla (`InventoryDeliveryTransition`) yapar |
| `DeliveryDetectedEvent` | `DeliveryPollingJob` (kapı kapalıyken; T172g: yalnız **sayım yolu** — iz yolu kapıyı beklemeden ITEM_DELIVERED yaptığı için bu olayı üretmez, §4.4a) | Notification | Teslimat taraması item'ın satıcıdan çıkıp alıcıya geldiğini aynı turda gördü ama envanter kanıtı kapısı kapalı → **alıcıya** "kontrol et, geldiyse onayla" (`DELIVERY_DETECTED`, `P2P-DeliveryPollingJob`). Kanıt bayraklarıyla aynı unit-of-work'te yayınlanır; işlem başına en çok bir kez |
| `SettlementReviewRequiredEvent` | `SettlementVerificationJob` | Notification | Mutabakat turu sonuçsuz → admin incelemesine düşer (T129). T172g gerekçeleri: `SETTLEMENT_UNTRACEABLE_ITEM`, `SETTLEMENT_TRACE_ALREADY_HELD`, `SETTLEMENT_TRACE_AMBIGUOUS`, `SETTLEMENT_PROTECTION_OVERDUE`; ayrıca `DeliveryTimeoutRound` süre sonunda alıcı uzun süre okunamazsa aynı olayı `DELIVERY_BUYER_UNREADABLE` ile bir kez yayınlar (`SettlementEscalationReason`a yazılmaz) |
| `BuyerTradeUrlInvalidEvent` (T172g) | `TransactionReadinessService`, `DeliveryVerificationService`, `SettlementVerificationService` (`PartnerTraceRecording.MarkBuyerTradeUrlInvalidAsync`) | Notification | Steam alıcının kayıtlı takas bağlantısını reddetti → **alıcıya** `BUYER_TRADE_URL_INVALID`: işlem sayfasından yenisini kaydet (07 §7.6c). İşlem başına en çok 24 saatte bir (`BuyerTradeUrlInvalidNotifiedAt`) |
| `SettlementReversalDetectedEvent` | `SettlementVerificationJob` | Notification | Trade geri alınmış → admin/taraf bildirimi. **Fraud işareti bir tüketiciden gelmez** — yayıncının kendisi aynı unit-of-work'te yazar; iade `PaymentRefundToBuyerRequestedEvent` ile ayrı yürür |
| `TransactionStatusChangedEvent`<br>(→ `REFUNDED`) | `SettlementVerificationJob` | Realtime | Mutabakatta geri alma tespit edildi → taraf ekranları mutabakat sayacını göstermeye devam etmesin. `SettlementReversalDetectedEvent` ile **aynı** unit-of-work'te yayınlanır (aşağıdaki nota bak) |
| `PayoutCompletedEvent` | `OutgoingTransferConfirmationJob` | Notification, Realtime | Payout onaylandı → `COMPLETED`; **her iki tarafa** bildirim (`TRANSACTION_COMPLETED`). **T178 (⚠ PARA):** dondurulmuş işlemi `PayoutCompletedConsumer` atlar ve olay yeniden yayınlanmaz (bildirimler ikinci kez giderdi); işlemi dondurmanın kaldırılması tamamlar, o başarısız olursa `PaidTransactionCompleter` taraması (dakikada bir, onaydan en az 2 dk sonra). Dondurma kalkarken sıra: kaldırma commit edilir, sonuçsuz ödemeler işlenir (§12.7), sonra tamamlanma; üçü ayrı commit'tir, birinin hatası ötekini geri almaz. Hiçbiri para göndermez |
| `TransactionCancelledEvent` | `TransactionCancellationService`<br>`AdminTransactionService` | Notification, Realtime | İptal bildirimleri + durum push'u. **Para iadesini bu olay sürmez** — iade ayrı `PaymentRefundToBuyerRequestedEvent` ile yürür. **Item iadesi yoktur** (aşağıdaki v3.0 notu) |
| `TransactionTimedOutEvent` | `TimeoutSideEffectPublisher` | Notification, Realtime | Süre doldu → iptal bildirimi |
| `FraudFlagCreatedEvent` | `FraudFlagService` | Notification | Admin'e alert |
| `TimeoutWarningEvent` | `WarningDispatcher` | Notification | Yaklaşan timeout bildirimi |

> **Neden bu tablo kodda var olan adları taşımak zorunda (T140):** önceki sürümü kavramsal adlar kullanıyordu (`TransactionAcceptedEvent`, `SellerConfirmedReadyEvent`, `ItemDeliveredEvent`, `SettlementCompletedEvent`, `DeliveryReversedEvent`, `TransactionCompletedEvent`, `TransactionFlaggedEvent`) ve on bir satırın **yedisinin** kodda karşılığı yoktu; `PaymentReceivedEvent` satırı da `DELIVERY_EXPECTED`'ı **yanlış olaya** bağlıyordu. Bunun bedeli ölçüldü: `DELIVERY_EXPECTED` bildirimi — P2P'de satıcıyı dürten tek çağrı — dört görev boyunca **hiç üretilemedi**, çünkü yayıncısının hangi olay olduğu hiçbir yerde doğru yazılı değildi ve `TransactionStatusChangedEvent`'in kendi XML doc'u ödeme onayını yayıncı olmaktan **açıkça meneden** bayat bir custody-dönemi kuralı taşıyordu. Kavramsal ad kullanmanın maliyeti kozmetik değildir: bir sonraki uygulayıcı tabloyu wiring talimatı olarak okur.

> **`TransactionStatusChangedEvent` neden dört ayrı satırda:** jenerik olaydır, kendi domain olayı olmayan geçişleri taşır ve tüketicileri `ToStatus`'a göre dallanır. Kendi domain olayı olan geçişler (kabul, payout, iptal, timeout, dispute, flag, emergency-hold) bu olayı yayınlamaz — çift push olmasın diye. **İki kasıtlı istisna vardır**, ikisinde de ikinci olay var çünkü birincinin hiçbir tüketicisi o işi yapmıyor: **(1) ödeme onayı** — hem `PaymentReceivedEvent` hem bu olay yayınlanır, çünkü ikisi ayrık tüketicilere farklı olgular taşır (para ↔ durum çifti) ve `DELIVERY_EXPECTED`'ın tek üreticisi bu olaydır; **(2) mutabakat geri alması** (`ITEM_DELIVERED → REFUNDED`) — `SettlementReversalDetectedEvent`'in yalnız bildirim tüketicisi vardır, durum push'u bu olaydan gelir. Realtime çift-push'u her ikisinde de bastırmayla değil **sahiplikle** önlenir: kardeş olayın tüketicisi kendi payload'ını, jenerik relay yalnız `StatusChanged`'i push eder (T140).

> **Not:** Notification consumer bu event'leri aldığında, olayın türüne ve mevcut state'e göre uygun bildirimleri üretir. Örneğin `TransactionCancelledEvent` alındığında iptal sebebi, iade durumu ve ilgili taraflara (satıcı/alıcı) göre farklı bildirim mesajları oluşturulur. Bildirim tetikleyicilerinin tam listesi için bkz. 03 §12.

> **v3.0 kaldırılan event'ler:** `ItemEscrowedEvent` (item emanete alınmıyor), `ItemRefundToSellerRequestedEvent` ve tüm item-iade zinciri (platformda item bulunmadığı için iade edilecek eşya yok), `TradeOfferDispatchFailedEvent`, `BotRestrictedEvent`, `BotSessionFailedEvent` (bot yok — §3.2). `TransactionCancelledEvent` artık yalnızca para iadesi tetikler; "item iade bildirimi + ödeme iade bildirimi" ikilisi tek bildirime indi.

### 5.4 Audit Trail

| Bileşen | Karar |
|---|---|
| Yaklaşım | **Hybrid** — state + event log |
| Transaction tablosu | Güncel durum (hızlı sorgulama) |
| TransactionHistory tablosu | Her durum geçişinin tam kaydı |
| AuditLog tablosu | Fon hareketleri, admin aksiyonları, güvenlik olayları — kalıcı, immutable |
| Kayıt içeriği | Önceki durum, yeni durum, trigger, timestamp, tetikleyen aktör, ek veri |

Full event sourcing'in karmaşıklığı olmadan tam tarihçe sağlanır. TransactionHistory işlem state geçişlerini, AuditLog ise fon/admin/güvenlik olaylarını kapsar. Dispute'larda, yasal taleplerde ve denetimlerde "tam olarak ne oldu?" sorusuna kesin cevap verilir.

---

## 6. Kimlik Doğrulama & Güvenlik

### 6.1 Authentication

| Bileşen | Karar |
|---|---|
| Giriş yöntemi | Steam OpenID |
| Token stratejisi | **JWT (access token)** + **Refresh Token** |
| Access token ömrü | Kısa (ör: 15 dakika) |
| Refresh token | **DB source of truth** — Redis cache olarak kullanılır. Ban/logout anında her ikisinden de iptal edilir. Redis çökerse DB'den okunur |
| Session yönetimi | Refresh token üzerinden — çalınan access token kısa ömürlü |

**İstemci tarafı token modeli:**

| Token | Saklama | Gerekçe |
|---|---|---|
| Access token (JWT) | JavaScript memory (değişken/state) — localStorage veya cookie'de saklanmaz | XSS ile çalınma riski minimize edilir. Sayfa yenilendiğinde refresh token ile yenilenir |
| Refresh token | **HttpOnly + Secure + SameSite=Strict cookie** | JavaScript erişemez (XSS koruması), CSRF koruması SameSite ile sağlanır |

> **CSRF modeli:** Refresh token HttpOnly cookie'de olduğu için refresh endpoint'ine CSRF koruması (SameSite + anti-forgery token) uygulanır. Access token header'da (Authorization: Bearer) gönderildiği için API endpoint'lerinde cookie tabanlı CSRF riski yoktur.

**Akış:**
1. Steam OpenID ile kimlik doğrulama
2. Platform JWT (access token) + refresh token üretir
3. Access token her istekte header'da gönderilir
4. Süresi dolunca refresh token ile yenilenir
5. Ban veya logout → refresh token iptal → access token süresi dolunca erişim kesilir

### 6.2 Authorization

| Bileşen | Karar |
|---|---|
| Yaklaşım | **Policy-based authorization** (.NET built-in) |
| Kullanıcı tarafı | Authenticated vs Anonymous, Mobile Authenticator kontrolü, resource-based erişim (kendi işlemi) |
| Admin tarafı | Süper admin + dinamik rol grupları, policy bazlı yetki atama |

### 6.3 Güvenlik Katmanları

| Katman | Uygulama |
|---|---|
| Rate limiting | Redis-based, endpoint bazlı ayrı limitler |
| CORS | Sadece kendi domain'inden |
| CSRF koruması | SameSite cookie + anti-forgery token |
| Input validation | FluentValidation — her endpoint'te |
| SQL injection | EF Core parametrized queries |
| XSS | Next.js auto-escape + CSP header'ları |
| HTTPS | Zorunlu, HTTP → HTTPS redirect |
| Sensitive data | Private key'ler, API secret'lar → environment variable veya secret manager |
| Audit logging | Login, işlem oluşturma, cüzdan değişikliği, admin aksiyonları loglanır — kritik olaylar Loki'ye ek olarak AuditLog tablosuna kalıcı yazılır (06 §3.20). **T172s:** reddedilen giriş denemesi nedeniyle birlikte `LoginRejections`'a yazılır (06 §3.27); kayıt karardan sonra gelir, yazılamaması cevabı değiştirmez |
| Abuse throttling | OpenID başlatma, callback ve token refresh endpoint'lerine progressive delay + geçici kilitleme (Steam OpenID kullanıldığı için klasik login brute-force geçerli değil) |

### 6.4 Cüzdan Adresi Güvenliği

| Kural | Uygulama |
|---|---|
| Adres değişikliği | Steam re-authentication zorunlu |
| Aktif işlem varken | Profildeki adres değişse bile aktif işlemler eski adresle tamamlanır |
| Onay adımı | Adres girişinde kullanıcıya görsel onay gösterilir |

### 6.5 Hesap Silme ve Veri Anonimleştirme

| Konu | Karar |
|---|---|
| Silme yöntemi | Soft delete — hesap deaktif edilir, kişisel veriler anonimleştirilir |
| Aktif işlem guard'ı | Aktif işlem varken hesap silinemez (02 bölüm 5.24 ile tutarlı) |
| Anonimleştirme | Steam ID, cüzdan adresi, profil bilgileri temizlenir — işlem geçmişi anonim olarak saklanır (audit trail) |
| Bildirim kanalı temizliği | UserNotificationPreference.ExternalId temizlenir + NotificationDelivery.TargetExternalId masked formata dönüştürülür (06 §6.2) — delivery kaydı korunur, kişisel hedef anonimleşir |
| Reddedilen girişler ve ziyaretler (T172s) | Hesapla bağ koparılır: `LoginRejection.SteamId`/`UserId` ve `Visit.UserId` temizlenir (06 §6.2) |
| KVKK/GDPR uyumu | Kullanıcı veri silme talebi → kişisel veriler anonimleştirilir, audit log korunur |
| Audit kayıtları | TransactionHistory ve AuditLog kayıtları asla silinmez — immutable audit trail (06 §3.20) |

---

## 7. Bildirim Altyapısı

### 7.1 Mimari

```
State geçişi → Outbox (DB) → Hangfire Dispatcher → Notification Consumer → Kanal Dispatching
                                                                                │
                                                              ┌─────────────────┼─────────────────┐
                                                              ▼                 ▼                 ▼
                                                        Platform içi        Email          Telegram/Discord
                                                        (DB + SignalR)    (Resend/SG)       (Bot API)
```

**Tek Notification Consumer + kanal dispatching:** Event alınır → kullanıcı tercihleri kontrol edilir → şablon çözümlenir (dil + içerik) → ilgili kanallara dağıtılır.

### 7.2 Kanallar

| Kanal | Teknoloji | Detay |
|---|---|---|
| Platform içi | DB (`Notifications` tablosu) + SignalR | Real-time push, okundu/okunmadı durumu |
| Email | Resend veya SendGrid | Transactional email, HTML şablonlar |
| Telegram/Discord | Bot API | Kullanıcı profilinde chat ID / user ID bağlar |

### 7.3 Lokalizasyon

| Bileşen | Karar |
|---|---|
| Desteklenen diller | İngilizce, Çince, İspanyolca, Türkçe |
| Şablon sistemi | .NET resource dosyaları (.resx) + placeholder'lar (`{ItemName}`, `{Amount}`) |
| Kanal adaptasyonu | Tek şablon → kanal bazlı format (Email: HTML, Telegram: Markdown, Platform: kısa metin) |
| Fallback | Kullanıcının dili tanımlı değilse → İngilizce |

### 7.4 Kullanıcı Tercihleri

- Platform içi bildirim her zaman aktif (kapatılamaz)
- Email ve Telegram/Discord ayrı ayrı açılıp kapatılabilir
- Bildirim tipi bazlı granüler kontrol MVP'de yok, ileride eklenebilir
- **Üreticinin kapattığı kanal (T172n):** bir bildirim, aynı olayı o kanala başka bir yol zaten taşıyorsa belirli dış kanalları kapatabilir (`NotificationRequest.SuppressedChannels`): o kanala teslim satırı açılmaz, tercih değişmez; platform içi kayıt ve SignalR anlık bildirimi her zaman yazılır. Tek kullanım: `ADMIN_PLATFORM_OUTAGE` ağ bileşenlerinde (`BLOCKCHAIN_TRON`, `BLOCKCHAIN_ETHEREUM`) Telegram ve e-postaya gitmez — aynı DEGRADED / RECOVERED geçişini Grafana para alarmı `blockchain-service-degraded` operatöre gönderir (§9.3; sahip kararı 2026-12-14). `STEAM` bütün kanallara gider: Grafana'da probun Steam durumunu okuyan kural yok

### 7.5 Retry Stratejisi

| Kanal | Retry | Backoff |
|---|---|---|
| Email | 3 deneme | Exponential (1dk, 5dk, 15dk) |
| Telegram/Discord | 3 deneme | Exponential (1dk, 5dk, 15dk) |
| Platform içi | Outbox garantisi | Event tekrar işlenir |
| Tüm kanallar başarısız | Log + admin alert | Kritik bildirimler için |

### 7.6 Teslim Satırının Yaşam Döngüsü (T172e)

Dış kanal teslimi (`NotificationDeliveries` satırı + Hangfire `NotificationDeliveryJob`) kullanıcı bildirimleri ve admin e-postaları (`ADMIN_PLATFORM_OUTAGE` — T172n'den beri yalnız Steam bileşeninde, §7.4 —, `ADMIN_PAYMENT_FAILURE` vb.) için aynı yoldan gider:

1. **Satır:** `NotificationDispatcher` satırı `PENDING`, `AttemptCount = 0` olarak üreticinin iş birimine ekler; kaydetmez, işi de kuyruğa koymaz. Outbox dispatcher satırı, tüketicinin `ProcessedEvents` işaretiyle birlikte yazar; tüketici yarıda hata verirse satır hiç yazılmaz, iş de kuyruğa girmez (§5.1).
2. **Kuyruk commit'ten sonra:** `NotificationDeliveryEnqueueInterceptor` (EF `SaveChanges` + işlem kesicisi) eklenen `PENDING` satırların kimliğini kaydetme anında yakalar; işi yalnız yazı **commit edildikten sonra** kuyruğa koyar (açık işlem yoksa `SavedChanges`, varsa `TransactionCommitted`). Kayıt başarısızsa, iptal edilirse ya da işlem geri alınırsa hiçbir şey kuyruğa girmez, hiçbir şey gönderilmez. T172e öncesi iş commit'ten önce kuyruğa giriyordu; önce çalışan iş satırı bulamayıp düşüyor, satır sonsuza dek `PENDING` kalıyordu.
3. **Satırı bulamayan iş:** sessiz değildir — uyarı logu + `skinora_backend_notification_delivery_row_missing_total`. Satır sonradan commit olursa süpürücü yakalar.
4. **İlk deneme tek işe aittir, çöküş ve kesintide teslim en çok bir kezdir (at-most-once):** iş göndermeden önce `AttemptCount`'u artırıp kaydeder ("alma kaydı"); kayıt satırın `RowVersion`'ıyla korunur (09 §10.4). Aynı satır için birden çok ilk-deneme işi (commit işi + süpürücü işi, ya da eşzamanlı iki iş) varsa yalnız satırı ilk alan gönderir; diğeri `AttemptCount ≠ 0` görür ya da eşzamanlılık hatası alır ve göndermeden çıkar. Alma kaydı satırı alan **Hangfire işinin kendisine** de yazılır (iş parametresi `DeliveryClaimedAttempt` = satırı aldığı deneme numarası): Hangfire'ın aynı işi yeniden denemesi (§7.5, 1/5/15 dk) yalnız satırı daha önce almış işte gönderir; satırı hiç almamış bir işin yeniden denemesi (ilk denemesi alma kaydından önce hata vermiş) yalnız hiç denenmemiş satırı (`PENDING`, `AttemptCount = 0`) gönderebilir. **Yarıda kalan deneme yeniden gönderilmez:** alma kaydından sonra süreç durursa ya da yeniden başlatmada gönderim iptal edilirse sonuç yazılamaz; Hangfire işi yeniden deneme saymadan aynı deneme numarasıyla yeniden çalıştırır, iş o denemenin satırı zaten aldığını görür ve **göndermez** (uyarı logu) — mesaj gitmiş olabilir, ikinci kez gitmesindense hiç gitmemesi tercih edilir. Böyle bir satır ilk denemedeyse `PENDING` + `AttemptCount ≥ 1` kalır; süpürücü onu kapatır (madde 5). **Kapsanmayan iki yol (bilinçli, T172e doğrulama tur 2 S4-1):** (a) 2. ya da sonraki deneme yarıda kalırsa satır önceki denemenin geçici hatasıyla `FAILED` kalır (durum `PENDING` değil, süpürücü bakmaz): kalan yeniden denemeler, ertelenmiş kademe ve admin uyarısı gelmez, metrik yok; (b) deploy anında eski kodla yeniden deneme bekleyen bir işte `DeliveryClaimedAttempt` parametresi yoktur, yeni kod onu satırı hiç almamış iş sayar ve `FAILED` satırı göndermeden bırakır (Information logu) — sonuç yine (a) ile aynıdır. İkisinde de çift gönderim yok, satır `PENDING`'de takılmaz; damga + metrik backlog `NotificationDeliveryRetryInterruptedStamp`. **Sınır:** "en çok bir kez" çöküş/iptal içindir — gönderim başarılı olup `SENT` kaydı geçici bir DB hatasıyla yazılamazsa satır `FAILED` olur ve Hangfire yeniden denemesi mesajı ikinci kez gönderir (T78'den kalma davranış).
5. **Süpürücü (`NotificationDeliverySweepJob`, her 2 dk, `notification-delivery-sweep`):** yalnız `Status = PENDING` satırlara bakar.
   - **Yeniden kuyruk (`AttemptCount = 0`):** son dokunuşu (`UpdatedAt`) en az `MinAge` (varsayılan 2 dk) önce olan satırın `UpdatedAt`'ini damgalar ve yalnız damgalayabildiği satıra yeni iş koyar — aynı satır `MinAge` başına en çok bir kez yeniden kuyruğa girer.
   - **Süresi geçmiş (`AttemptCount = 0`):** `CreatedAt`'i `MaxAge`'den (varsayılan 12 sa) eski satırı **göndermeden kapatır**: `Status = FAILED`, `LastError = EXPIRED_NOT_SENT: ...`, `AttemptCount = 0` kalır. Gerekçe: 12 saat bir işlemin en uzun adım penceresidir; daha eski bir bildirim zamanında bir eylem başlatamaz, göndermek ise yanıltır (ör. çoktan iptal edilmiş işlem için "ödeme penceresi açıldı"). Platform içi kopyası gelen kutusunda kalır. Satır başına admin uyarısı yok (birikmiş satırlar ortak günlük e-posta kotasını tüketir) — uyarı logu + metrik.
   - **Yarıda kalmış (`AttemptCount ≥ 1`):** alma kaydı (`UpdatedAt`) `InterruptedAge`'den (varsayılan 30 dk) eski satırı **yeniden göndermeden kapatır**: `Status = FAILED`, `LastError = INTERRUPTED_UNKNOWN: ...` (teslim edilip edilmediği bilinmiyor), `AttemptCount` olduğu gibi kalır; uyarı logu (satır kimlikleriyle) + metrik. Gerekçe: canlı bir ilk deneme bu durumda yalnız tek bir gönderim süresince kalır (kanal HTTP zaman aşımı ≤ 100 sn) ve yeniden başlatma/çöküş sonrası yeniden çalıştırma zaten göndermez; 30 dk ikisinin de çok üstünde olduğundan kapatılan satır hâlâ gönderen bir işin satırı olmaz, satır da aynı gün `PENDING`'den çıkar. Bu satırı tutan bir iş ya da onun Hangfire yeniden denemesi sonradan çalışırsa satırı kapatılmış görür ve göndermez.
   - Her güncelleme satır başına koşullu tek ifadedir ve seçimin koşulunu tekrarlar (`PENDING AND AttemptCount = 0` / `PENDING AND AttemptCount >= 1 AND UpdatedAt < eşik`); seçimle güncelleme arasında satırı almış ya da sonuçlandırmış bir iş ezilmez, satırı süpürmeden önce okumuş bir iş `RowVersion` kaydında düşer.
   - Ayarlar `NotificationDeliverySweep:MinAgeSeconds`, `:MaxAgeHours`, `:InterruptedAgeMinutes`, `:BatchSize` (varsayılan 200; yeniden başlatmayla).
6. **Gözlem:** `skinora_backend_notification_delivery_requeued_total`, `..._expired_total`, `..._interrupted_total`, `..._row_missing_total` — olağan yolda dördü de düz kalır; artış iş kaybı, yarıda kalan gönderim ya da geri alınan üretici demektir (DEPLOY_RUNBOOK §P.8). Alarm kuralı yok (backlog `NotificationDeliverySafetyNetAlerts`).

---

## 8. Deployment & Altyapı

### 8.1 Container Yapısı — Docker Compose

| Container | Base Image | Port | Açıklama |
|---|---|---|---|
| `skinora-backend` | .NET 9 runtime | 5000 | Ana uygulama |
| `skinora-frontend` | Node.js | 3000 | Next.js SSR |
| `skinora-steam-sidecar` | Node.js | 5100 | Steam bot yönetimi |
| `skinora-blockchain` | Node.js | 5200 | Tron blockchain servisi |
| `skinora-ethereum-sidecar` (T150; compose profili `ethereum`) | Node.js | 5300 | Ethereum blockchain servisi — ayrı tohum, ayrı sırlar (Docker secret), iç anahtarsız açılmaz (§3.3a, K7) |
| `skinora-db` | SQL Server 2022 | 1433 | Veritabanı |
| `skinora-redis` | Redis 7 | 6379 | Cache, session, rate limiting |
| `skinora-reverse-proxy` | Nginx | 80/443 | SSL termination, routing |
| `skinora-loki` | Grafana Loki | 3100 | Log toplama |
| `skinora-prometheus` | Prometheus | 9090 | Metrik toplama |
| `skinora-grafana` | Grafana | 3001 | Dashboard, alerting |
| `skinora-uptime-kuma` | Uptime Kuma | 3002 | Uptime monitoring |
| `skinora-cloudflared` (T161; yalnız deneme yayını, compose profili `tunnel`) | cloudflared | — (port yok, dışa doğru bağlanır) | Cloudflare Tunnel — dış trafiği edge'e (`skinora-reverse-proxy:80`) iç ağdan iletir; token Docker secret, token yoksa açılmaz (DEPLOY_RUNBOOK §K) |

### 8.2 Ortamlar

| Ortam | Amaç | Blockchain | Steam |
|---|---|---|---|
| Local (Development) | Geliştirme | Tron Testnet (Nile/Shasta); Ethereum Sepolia (F8 hedefi) | Steam test hesapları + düşük değerli test envanteri |
| Staging | Test ve QA | Tron Testnet; Ethereum Sepolia (F8 hedefi) | Steam test hesapları + düşük değerli test envanteri |
| Production | Canlı | Tron Mainnet; Ethereum Mainnet (F8 hedefi) | Gerçek Steam hesapları |

**Deneme yayını Steam taklidi (T172d — yalnız deneme yayını, mainnet'te asla).** Deneme yayınında (`skinora-trial`, Nile + Sepolia) Steam servisinin yerine isteğe bağlı bir taklit konabilir: üçüncü compose overlay'i `docker-compose.trial.steam-fake.yml`, `scripts/trial/steam-fake.sh on|off` ile ve yalnız açık işlem yokken açılır/kapanır (backend yeniden oluşturulur). Taklit `sidecar-fake` imajının ayrı giriş noktasıdır (`trialSteam`): **yalnız Steam yüzeyi** — TRON/Ethereum kodu, DB istemcisi ve webhook imzacısı yüklenmez; TRON ve Ethereum gerçek servislerde kalır; Steam girişi (OpenID) ve profil okuması gerçektir. Ağ adı `skinora-steam-fake:5100` (gerçek servisin takma adı **verilmez** — iki konteyner bir DNS adının arkasında cevapları karıştırırdı; gerçek servis ayakta kalır). Kontrol ucu konteyner içinde `127.0.0.1:5199`'dur, compose ağından ve tünelden ulaşılamaz; durum ve yalnız eklenen günlük bir volume'dedir. Üç kilit: compose işaretleri (`SKINORA_TRIAL_STACK` + `SKINORA_STEAM_FAKE`), taklidin açılış kontrolü (test ağı + test ağı sözleşmesi, webhook sırrı / DB parolası yok, iç anahtar yalnız `steam_sidecar_internal_key` dosyasından) ve **backend kilidi**: taklidin her cevabındaki `X-Skinora-Steam-Simulated` başlığı yalnız `SteamSidecar:AllowSimulated=true` iken okunur (kapalıyken Unavailable + kritik log); bu ayar mainnet sözleşmeleriyle backend'i başlatmaz (`STEAM_SIMULATION_ON_MAINNET`). Açıkken `STEAM_SIMULATION_ACTIVE` logu ve `skinora_backend_steam_simulated` göstergesi (pano; alarm yok). Ayrıntı: DEPLOY_RUNBOOK §K.9, 08 §2.3.

### 8.3 Hosting

| Aşama | Hosting | Gerekçe |
|---|---|---|
| Deneme yayını (F9, proje sahibi kararı 2026-10-21; 2026-12-13'ten beri kiralık sunucu, karar 2026-12-12) | Önce proje sahibinin bilgisayarı (Docker Desktop); şimdi Contabo Cloud VPS (Ubuntu 24.04) — Cloudflare Tunnel, yalnız test ağları; T172o ile **rootless Docker** (aşağıda) | Ayrı compose projesi `skinora-trial`; gelen trafikte yalnız SSH, dış trafik yalnız tünelden (DEPLOY_RUNBOOK §K.10) |
| MVP / Başlangıç (gerçek ağ — sunucu kararı mainnet öncesi) | VPS (Hetzner, DigitalOcean, Contabo) | Düşük maliyet, tam kontrol, Docker Compose ile deploy |
| Büyüme | VPS + managed DB | Veritabanı güvenilirliği artırılır |
| Ölçek | Kubernetes (gerekirse) | Container image'lar aynı kalır, orchestration değişir |

**Rootless Docker (T172o, sahip kararı 2026-12-15 — kontrol merkezi Faz 2D; ⚠ GÜVENLİK).** Deneme yayınının sunucusunda Docker servisi ve bütün konteynerler root değil, ayrı `skinora` kullanıcısının yetkisiyle çalışır (rootlesskit kullanıcı ad alanı): konteynerdeki uid 0 host'ta `skinora`'dır, konteyner uid n host'ta `skinora`'nın subuid aralığındaki `başlangıç + n − 1`'dir; bir konteyner kaçışı sunucunun root'unu vermez. `skinora`'nın kendi uid/gid'i ölçülerek seçilir (T172p): host'taki hiçbir sürecin, root Docker konteynerlerinin `Config.User`'ının, `passwd`/`group` girdilerinin ve subuid aralıklarının id'siyle aynı değildir — root Docker'da konteyner uid'i host uid'i olduğu için aynı uid iki ayrı sahibi tek kişi yapardı (DEPLOY_RUNBOOK §K.11 "uid seçimi"). Root Docker servisi kapalı ve maskelidir. Ağ slirp4netns (builtin kapı sürücüsü, host loopback'e erişim kapalı); yayımlanan kapılar yine yalnız `127.0.0.1:8090/3011/3012`, compose ağı ve gerçek IP zinciri (cloudflared → reverse-proxy) değişmez. Compose dosyaları ve imajlar ortamlar arasında aynıdır — fark yalnız servisi çalıştıran kullanıcı ve dosya sahipliğidir. Geçiş, prova ve geri alma: DEPLOY_RUNBOOK §K.11 (`scripts/rootless/`). Gerçek ağ sunucusu için aynı kurulum öneridir; karar mainnet öncesi.

### 8.4 CI/CD Pipeline

| Adım | Araç |
|---|---|
| Kod repo | GitHub |
| CI | GitHub Actions — lint, test, build |
| Container build | Docker (GitHub Actions içinde) |
| Container registry | GitHub Container Registry (ghcr.io) |
| CD | GitHub Actions + SSH → `docker compose pull && docker compose up -d` |
| Migration | EF Core migrations — pipeline içinde otomatik |

**Branch stratejisi:**
- `main` — production-ready kod
- `develop` — aktif geliştirme
- Feature branch'ler → `develop`'a merge → test → `main`'e merge → production deploy

### 8.5 SSL/TLS

| Bileşen | Karar |
|---|---|
| Sertifika | Let's Encrypt (ücretsiz, otomatik yenileme) |
| Reverse proxy | Nginx — SSL termination |

### 8.6 Veri Güvenliği

| Bileşen | Karar |
|---|---|
| DB backup | Otomatik, günlük, offsite (farklı lokasyona). **Uygulandı (T164):** §2.4 satırı; makine dışı kopya GnuPG ile şifreli, **yalnız USB** — bulut yok (sahip kararı 2026-10-22; DEPLOY_RUNBOOK §N.3) |
| Disaster recovery | Production öncesi tanımlanacak — RTO/RPO hedefleri. **T164 (öneriyle kaydedildi — ⚠):** RPO ≤ 15 dk (log yedeği aralığı), geri yükleme provasında ölçülen süre saniyeler (küçük veritabanı); geri yükleme ve kötü sürümden geri dönüş adımları, geri yüklemeden sonraki para mutabakatı DEPLOY_RUNBOOK §N.6–§N.8 |
| Encryption at rest | **Proje sahibi kararı 2026-10-22 (T169):** şimdilik disk şifreleme (**BitLocker**) + **şifreli, makine dışı yedek**; ücretli SQL Server sürümüne geçilince **SQL Server TDE** (Transparent Data Encryption). |

---

## 9. Monitoring & Hata Yönetimi

### 9.1 Loglama

| Bileşen | Karar |
|---|---|
| Araç | **Loki + Grafana** (self-hosted) |
| .NET logging | Serilog → Loki sink |
| Node.js logging | Pino → Loki push |
| Format | Structured JSON |
| Correlation ID | Her işlemle ilgili tüm loglar (backend, sidecar, blockchain) aynı `correlationId` ile etiketlenir |
| DB audit trail | Fon hareketleri, admin aksiyonları, güvenlik olayları → AuditLog tablosuna kalıcı yazılır (Loki retention'ından bağımsız) |

### 9.2 Metrikler

| Bileşen | Karar |
|---|---|
| Araç | **Prometheus + Grafana** (self-hosted) |
| .NET metrikleri | Prometheus .NET client — metrics endpoint expose |
| Node.js metrikleri | prom-client — metrics endpoint expose |

**İzlenen metrik kategorileri:**

| Kategori | Örnekler |
|---|---|
| Sistem | CPU, RAM, disk, network (her container) |
| Uygulama | Request/response süreleri, hata oranı, aktif bağlantı sayısı |
| İş metrikleri | Aktif işlem sayısı, tamamlanma oranı, ortalama işlem süresi, günlük hacim |
| Entegrasyon | Steam API yanıt süresi/hata oranı, Tron node yanıt süresi, email delivery oranı |
| Güvenlik | OpenID/callback/refresh başarısızlıkları, abuse throttling tetik sayısı, rate limit hit sayısı, flag'lenen işlem sayısı |
| Platform Steam hesabı (T172g) | `skinora_steam_platform_session_up` (0/1), `skinora_steam_platform_refresh_token_expires_in_seconds` (belirteç yoksa yayımlanmaz), `skinora_steam_partner_inventory_reads_total{class=P2P\|MARKET_VERIFY,result=read\|invalid_link\|unreadable\|rate_limited}`, `skinora_steam_queue_depth{queue="platform"}`, `skinora_steam_platform_cooldown_seconds` (429 sonrası kalan soğuma). Belirteç, çerez ve takas belirteci hiçbir etikete girmez |
| Pazar yeri okuma hesabı (T187) | `skinora_steam_market_account_session_up`, `…_cooldown_seconds`, `…_token_expires_in_seconds` (üçü de hesap kuruluysa yayımlanır), `skinora_steam_market_account_reads_total{class,result}` (`read` dışındaki her sonuçta okuma girişsiz denenir), `skinora_steam_queue_depth{queue="market_account"}`. Hesabı tanıtan etiket yoktur |
| Steam envanter kuyruğu (T185) | `skinora_steam_queue_depth{queue="community"\|"platform",class}`, `skinora_steam_queue_requests_total{class,result=ok\|no_access\|rate_limited\|timeout\|dropped\|error}`, `skinora_steam_market_queue_busy_total{class}`, `skinora_steam_community_requests_last_minute`, `skinora_steam_market_inventory_pages`, `skinora_steam_market_inventory_too_large_total`. SteamID ve ayırma kimliği etikete girmez |
| Arka plan işleri (T223) | `skinora_backend_job_chain_last_run_timestamp_seconds{chain}`, `skinora_backend_outbox_oldest_pending_timestamp_seconds` (0 = bekleyen yok), `skinora_backend_job_scheduler_stalled{scheduler=delayed\|recurring}`, `skinora_backend_job_chain_revived_total{chain}`, `skinora_backend_delayed_job_rescued_total{reason=overdue\|failed}`. Yaş değil zaman yayımlanır: yazan durursa değer yaşlanmaya devam eder |
| Ağ başına (T170) | Zincir ilerlemesi (TRON solid blok yaşı, Ethereum finalized yaşı), sağlayıcı hataları (TronGrid hata türleri, Ethereum RPC sağlayıcı başına hata oranı), sıcak cüzdan bakiyesi + limiti (her ağ), yakıt (TRX / ETH) + tabanı, giden kuyruk, mutabakat, servis sağlığı (backend probu) |

**Panolar (T170):** Grafana provisioning'deki altı pano (`infra/grafana/provisioning/dashboards/json/`). Ağ başına izleme **Skinora — Networks (TRON + Ethereum)** panosundadır: ağ seçimi, her ağ için ayrı satır, her alarm değeri servisin yayımladığı eşikle yan yana. Pano ve alarm sorgularının gerçek metrik adlarına bağlı olduğunu `scripts/grafana/dashboard-metrics.test.mjs` sınar (yanlış ad = boş panel). İş metrikleri (aktif işlem, tamamlanma oranı, günlük hacim) backend'de yayımlanmıyor — DEFERRED_BACKLOG `BusinessMetricsNotPublished`.

### 9.3 Alerting

| Bileşen | Karar |
|---|---|
| Araç | **Grafana Alerting** |
| Kanal | Telegram bot (operatörün sohbetine; backend'in kullanıcı bildirimleriyle aynı bot — T165) + e-posta (Grafana SMTP → Resend SMTP, T165) |

| Seviye | Koşul | Aksiyon |
|---|---|---|
| **Para alarmı** (T165, etiket `category: money`, önem derecesinden bağımsız) | Zincir / sağlayıcı / sweep / payout / iade arızaları, onay kapısında bekleyen ödeme-iade (T169), sıcak cüzdan limiti ve yakıt, ücret kesintisi yedeği, günlük mutabakat uyuşmazlığı, backend'in para ile ilgili admin olayları | **Telegram + Email birlikte**, sürdükçe 4 sa'te bir hatırlatma (DEPLOY_RUNBOOK §P.4) |
| Critical | Servis down, DB bağlantısı koptu, blockchain/Steam erişilemiyor | Anında Telegram + Email |
| Warning | Hata oranı yükseldi, yanıt süresi arttı, disk %80+, job queue birikiyor | Telegram |
| Info | Günlük özet, deployment tamamlandı | Sadece log |

**Ağ başına alarmlar (T170):** her ağ için ayrı ayrı — ağın servisi sağlıksız (`blockchain-service-degraded`), zincir ilerlemiyor (TRON `tron-solid-block-stalled`, Ethereum `ethereum-finalized-stalled`), sağlayıcı hatası (TRON `tron-api-errors-high` / kota kuralları, Ethereum `ethereum-rpc-provider-failing`), sıcak cüzdan limiti (`hot-wallet-threshold-breached`, iki ağ), yakıt (TRON TRX tabanı, Ethereum `ethereum-wallet-eth-low`), bakiye izleyicisi kör (`hot-wallet-monitor-stale`). Hepsi para alarmıdır; kapsam tablosu ve üretim eşikleri DEPLOY_RUNBOOK §P.7.

**Duran arka plan işi (T223, ⚠ PARA):** `job-chain-stopped` (outbox dağıtıcısı, süre tarayıcısı, heartbeat ya da — T194 — pazar yeri siparişlerinin süre işi 5 dakikadır çalışmadı), `outbox-not-draining` (bekleyen en eski olay 5 dakikadan eski), `job-scheduler-stalled` (Hangfire vakti gelen işleri 5 dakikadır kuyruğa koymuyor). Üçü de kritik para alarmıdır. **Yolları outbox'tan ve Hangfire'dan geçmez:** değeri backend'in bekçi döngüsü yayımlar, Prometheus okur, Grafana gönderir. Yanıt adımları DEPLOY_RUNBOOK §R.

**Dil ve değerlendirme hatası (T172j, ⚠ PARA — alarm yönlendirmesi):** operatöre giden her metin Türkçedir: kural başlıkları (Telegram ve e-postada alarm adı), özetler, açıklamalar, Telegram mesajları ve e-posta konusu / gövdesi (`infra/grafana/provisioning/alerting/templates.yml`; klasör adı "Skinora Alarmları"). E-postada iki satır İngilizce kalır: üstteki sayı satırı ("1 firing alert instance") ve alt bilgi ("Sent by Grafana"); ikisi de imajın kendi e-posta çerçevesi dosyasıdır, değiştirmek her imaj yükseltmesinde eşitlenecek bir kopya gerektirir — yapılmadı (T172j doğrulama tur 2). **Değerlendirme hatası para alarmı sayılmaz:** her kural değerlendirilemezse son durumunda kalır (`execErrState: KeepLast`); önceden varsayılan (`Alerting`) kuralı kendi etiketleriyle ateşliyor, Grafana'nın kendi SQLite'ı kilitlenince para kuralları "PARA ALARMI" olarak gidip bir dakika sonra çözülüyordu. Hata yaklaşık 6 dakika kesintisiz sürerse iki izleme kuralından biri duyurur (uyarı, Telegram; ikisi kendi 1 dakikalık grubunda; sahip kararı 2026-12-13, T172j doğrulama tur 2 ve tur 3): **bazı kurallar** hata veriyorsa `grafana-rule-evaluation-failing` — kaynak Grafana'nın kendi `grafana_alerting_rule_evaluation_failures_total` sayacı (Prometheus işi `skinora-grafana`): `min_over_time(((increase(…[3m]) > 0))[6m:30s])`, `for: 3m`; iç pencere en yavaş grubun (2 dk) süren hatasını her an görür, dış pencere kısa kilidi süzer; uyarı için hata hizaya göre yaklaşık 6,5–7,5 dk kesintisiz sürmeli (6 dk'lık hata ölçümde uyarı üretmedi), bildirim süren hatanın başlamasından yaklaşık 9–11 dk sonra gelir (11.3.0'da ölçüldü: 9 dk 25 sn – 10 dk 34 sn, iki kazıma hizasında 1 dk ve 2 dk gruplarında). **Bütün kurallar** hata veriyorsa (Prometheus düşük, Grafana'nın SQLite'ı tümden kilitli) ya da Prometheus Grafana'yı kazıyamıyorsa (`up` 0 ya da seri yok) `grafana-alerting-unavailable` — tek `execErrState: Alerting` kuralı (kendi hatası ateş sayılır), pencere okumaz, `for: 6m`: 6 dk'dan uzun kesintisiz hata gerekir, bildirim hatanın başlamasından yaklaşık 6,5–7,5 dk sonra (ölçüldü: 7 dk'lık tümden kilitte 6 dk 30 sn ve 6 dk 33 sn, Prometheus düşünce 7 dk 3 sn, Grafana kazınamayınca 7 dk 32 sn). 6 dakikadan kısa bir kilit — tümden kilit dahil — bildirim üretmez, "uyarı + ÇÖZÜLDÜ" çifti de yok (ölçüldü: 3 dk 20 sn'lik ve iki hizada 5 dk'lık tümden kilit). Sayaç kuralı kendi hatasında da son durumunda kalır: tur 3'e kadar tek kural hem kendi hatasıyla hem sayaçla ateşleniyordu; kilit bitince pencerenin verdiği doğru değerlendirmeler kilit sırasındaki "Pending (Error)"a ekleniyor, 3 dk 20 sn'lik tümden kilit uyarı + ÇÖZÜLDÜ üretiyordu (tur 3 bulgu 1a; önerilen `[3m:30s]` + `for: 6m` de yerelde aynı kilitte uyarı verdi). **Aralıklı kısa kilitler (tur 3 bulgu 1b, yönetici kararı: davranış kalır):** iç pencere iki hata arasındaki yaklaşık 2 dk 45 sn'ye kadar boşluğu köprüler; aralarında bundan kısa boşluk olan kısa kilitler tek hata sayılır ve sayaç kuralının uyarısını getirebilir (ölçüldü: dört kez 60 sn'lik tümden kilit, aralarında 2'şer dk → uyarı 11 dk sonra, sonra ÇÖZÜLDÜ) — o sürede kurallar tekrar tekrar kör kalır. **İki izleme kuralının birlikte sustuğu durum (tur 4 bulgu 1, yönetici kararı: davranış kalır, belgelendi):** sayaç kuralı dahil bütün kurallar hata verir ama `grafana-alerting-unavailable`'ın kendi sorgusu (`up`) cevap almaya devam ederse ikisi de susar; hata ne kadar sürerse sürsün uyarı gelmez (sayaç kuralı kendi hatasında son durumunda kalır, öteki kural `up` 1 okuduğu için Normal). Bu durum yalnız yapay, seçici hata enjeksiyonuyla üretildi (10 dk, uyarı yok); gerçek bir nedeni bulunamadı — SQLite kilidi ve Prometheus'un düşmesi iki kuralı birlikte düşürür (tahmin: ancak Prometheus'un ağır sorgulara cevap veremeyip basit `up` sorgusuna cevap verdiği bir yükte olabilir). Para alarmı kalıcı susmaz: değerlendirme dönünce koşul doğruysa çalar; yalnız bu sürede körlük duyurulmaz. Elle görme: Grafana kural listesinde sayaç kuralı ("Alarm Kuralları Çalıştırılamıyor") dahil kuralların örnek durumu "(Error, KeepLast)" ise bu durumdasınız (DEPLOY_RUNBOOK §P.4). Hata veren kural Grafana'nın kural listesinde "(Error, KeepLast)" örnek durumuyla görünür. Grafana'nın `DatasourceError` / `DatasourceNoData` uyarıları yönlendirmede önce uyarı kanalına gider, para alarmı olarak asla. Grafana'nın SQLite'ı WAL kipinde (`GF_DATABASE_WAL=true`). Ayrıntı DEPLOY_RUNBOOK §P.4.

**Platform Steam hesabı alarmları (T172g):** `steam-platform-session-down` (critical — `skinora_steam_platform_session_up` 10 dk boyunca 0: belirteç yok, geçersiz, süresi geçmiş, yenileme üst üste 3 kez başarısız ya da Steam üst üste 3 taze çerez takımını reddetti) ve `steam-platform-token-expiring` (warning — yenileme belirtecinin bitişine < 30 gün; `WebBrowser` belirteci kendini yenileyemez, elle giriş gerekir). İkisi de para alarmı **değildir**: oturum düşünce alıcı tarafı "bilgi yok" sayılır, para park olur (motor iptal etmez), para alarmları kendi yolundan gelir. Yanıt adımları DEPLOY_RUNBOOK §Q.4–Q.5.

Para ile ilgili backend admin bildirimleri ayrıca her admin'in panel gelen kutusuna ve admin'in kendi bağladığı e-posta / Telegram kanalına gider (05 §7). Kanal sağlayıcısı seçili ama sırrı eksik olan kanal kapalı gibi davranır ve `notification-channel-misconfigured` alarmı verir (T165).

### 9.4 Hata Takibi

| Bileşen | Karar |
|---|---|
| Yaklaşım | Structured logging + Loki + Grafana dashboard |
| Hata dashboard | `level=error` filtresine dayalı — servis bazlı hata sayısı, trend, en sık hatalar |
| Alert | Hata oranı eşiği aşıldığında Grafana Alerting tetiklenir |
| Büyüdüğünde | GlitchTip (self-hosted, Sentry SDK uyumlu) eklenebilir |

### 9.5 Uptime Monitoring

| Bileşen | Karar |
|---|---|
| Dış monitoring (T165) | **Healthchecks.io** heartbeat — bu makineden dakikada bir ping (`skinora-heartbeat`, ping yalnız site **ve Grafana** sağlıklıyken — para alarmları Grafana'dan çıkar; T165 kapanış); ping durursa e-posta + Telegram. **UptimeRobot** — dışarıdan `https://<alan-adı>/api/health` (tünel/DNS yolu). İkisi de ücretsiz plan; seçim ve kurulum DEPLOY_RUNBOOK §P.5 |
| Herkese açık sağlık ucu (T165) | `/api/health` (nginx `/health`'i de buna yönlendirir) — yalnız `{"status": …}`, DB + Redis; kontrol adı / hata metni yok |
| İç monitoring | **Uptime Kuma** (self-hosted, aynı makine — makine düşünce o da düşer) ve ayrıntılı `/health` (yalnız compose ağı içinden) — DB, Redis bağlantılarını kontrol eder |
| Ölçülen erişilebilirlik (T170) | Networks panosu: Prometheus'un servisleri kazıyabildiği oran (`up`, 30 gün) ve backend sağlık probunun Steam / her ağın servisini sağlıklı bulduğu oran (`skinora_backend_platform_component_up`, 30 gün). T166'da kaldırılan sabit "%99,9"un yerine geçen ölçüm budur; açılış sayfasına geri konmadı (makine içi ölçüm — DEPLOY_RUNBOOK §P.7) |

### 9.6 Maliyet

Tüm monitoring stack'i self-hosted ve ücretsizdir:
- Loki + Grafana + Prometheus: Açık kaynak
- Uptime Kuma: Açık kaynak
- Grafana Alerting: Grafana içinde dahili
- Sentry/GlitchTip: Gerekirse ileride eklenir (açık kaynak)

### 9.7 Uygulama İçi İzleme (T172s)

Grafana operatör içindir: servis, metrik, alarm. **S23 "İzleme"** admin içindir: kim geldi, ne yaptı, işlemler nerede takılıyor, para sayıları, şu an neye bakmalı. Uçlar 07 §9.36, veri 06 §3.27–§3.29.

| Konu | Karar |
|---|---|
| Okuma | Doğrudan işlem veritabanından, salt okur. Ayrı özet tablosu yok; toplamlar SQL'de hesaplanır, zaman aralığı en çok 366 gün |
| Olay akışı | Ayrı olay tablosu yok: on iki tür var olan tablolardan okunur. Her kaynaktan yalnız bir sayfalık anahtar istenir, birleştirilir, yalnız görünen satırların tamamı okunur |
| Sistem durumu | Sağlık yoklamasının (T157), mutabakatın ve veritabanı ölçümünün bellekte bıraktığı son sonuç. **Ekran hiçbir servise istek göndermez** — zorlanan bir bileşene yük bindirmez. Backend yeniden başlayınca ilk tura kadar "bilinmiyor" |
| Ziyaret ölçümü | Kendi ucumuz (07 §10.4), dış analitik yok, çerez yok. IP ve tarayıcı metni yazılmaz; günlük değişen tuzla anahtar (06 §8.11). Redis yoksa, günlük tavan ya da bir adresin tavandaki payı (1/20) aşıldıysa ya da yazma hata verirse kayıt atlanır; site ve cevap değişmez |
| Bitiş kuralı | Tek yerde (`VisitLifecycle`); okuma anında hesaplanır, `visit-retention-cleanup` işi (her gün 05:00 UTC) yazar ve süresi dolanı siler |

---

## 10. Testing Stratejisi

| Katman | Kapsam | Araç |
|---|---|---|
| Unit test | Domain logic, state machine kuralları, validasyonlar | xUnit + Moq |
| Integration test | DB + API — gerçek SQL Server'a karşı | xUnit + TestContainers |
| E2E test | Kritik akışlar (işlem oluşturma → tamamlanma) | Playwright veya benzeri |
| Contract test | Sidecar ↔ Backend HTTP sözleşmesi | Pact veya custom schema validation |

**Öncelikli test alanları:**

| Alan | Gerekçe |
|---|---|
| State machine geçişleri | Yanlış geçiş = veri bütünlüğü kaybı. Tüm 13 durum, geçerli/geçersiz trigger kombinasyonları ve emergency hold mekanizması (§4.5) test edilmeli |
| Ödeme doğrulama ve iade hesaplama | Yanlış hesaplama = fon kaybı. Eksik/fazla/yanlış token, gas fee koruma eşiği, iade tutarı senaryoları |
| Sidecar ↔ Backend iletişimi | Webhook imza doğrulama, idempotency (in-process + X-Idempotency-Key), replay koruması |
| Timeout yönetimi | Delayed job scheduling, stale job guard koruması, timeout freeze/resume, uyarı eşiği |
| Custody ve fon akışı | Sweep mekanizması, reconciliation, hot wallet limit kontrolü |

**CI'da test çalıştırma:** Her PR'da unit + integration testleri çalışır. E2E testleri staging deploy sonrası çalışır. Detaylar 09_CODING_GUIDELINES.md'de tanımlanacak.

---

## 11. Teknoloji Kararları Özet Tablosu

| # | Konu | Karar | Gerekçe |
|---|---|---|---|
| 1 | Genel mimari | Modüler Monolith | MVP basitliği, düşük operasyonel yük, microservice geçiş yolu açık |
| 2 | Backend | .NET 9 (C#) + ASP.NET Core | Proje sahibinin deneyimi, review edebilirlik |
| 3 | Veritabanı | SQL Server 2022 | .NET uyumu, ACID, proje sahibinin deneyimi |
| 4 | Cache/Session | Redis 7 | Session, cache, rate limiting — sadece çökse tolere edilebilir roller |
| 5 | Frontend | Next.js (React + TypeScript) | AI kod üretim kalitesi, SSR, modern ekosistem |
| 6 | Steam entegrasyonu | Node.js sidecar (steam-tradeoffer-manager) | En olgun kütüphane ekosistemi, fiili standart |
| 7 | Blockchain entegrasyonu | Kendi altyapı — TronWeb (Node.js), HD Wallet | Tam kontrol, komisyon tasarrufu, edge case yönetimi |
| 8 | State machine | Stateless + Outbox Pattern + Hangfire (SQL Server) | Event kaybı sıfır, persistent timeout'lar, Redis bağımsız, audit trail |
| 9 | Auth & güvenlik | Steam OpenID + JWT/Refresh + Policy-based authz | Anlık iptal, dinamik yetkiler, endüstri standardı |
| 10 | Bildirimler | Tek consumer + kanal dispatching, SignalR | Merkezi tercih yönetimi, real-time push |
| 11 | Deployment | Docker Compose, VPS, GitHub Actions CI/CD, Nginx | Düşük maliyet, tekrarlanabilir, taşınabilir |
| 12 | Monitoring | Loki + Prometheus + Grafana, Uptime Kuma | Tamamen self-hosted, ücretsiz, merkezi dashboard |
| 13 | Pazar yeri *(hedef, §12)* | Ayrı modül; satıcı onayında aynı kimlikle `Transaction`a dönüşen sipariş | P2P kuralları tek yerde kalır, P2P davranışı değişmez |

---

## 12. Pazar Yeri (hedef tasarım)

> **Durum: hedef — kodda henüz yok** (2026-12-27); "yapıldı" işaretli satırlar uygulandı (T176, T177, T181, T182, T184, T188, T189, T190, T191, T192, T193, T194, T198). Ürün kuralları 02 §24, akışlar 03 §13, ekranlar 04 §7.8–§7.17 ve §8.13, tablolar ve ayarlar 06 §9. Bu bölümde "bugün" diye yazılan her şey koddan okunmuştur; geri kalan her şey yapılacak iştir. HTTP uçları 07 §13'te, sidecar ve zincir sözleşmeleri 08 §11'de tanımlanır. "(öneriyle kaydedildi — ⚠)" işaretli satırlar 02 ve 03'te açık yazmayan seçimlerdir.

### 12.1 Modülün Yeri ve Sınırı

Modül: `Skinora.Marketplace` (**T182 ile geldi**: tablolar, ayarlar, kayıt dosyaları ve boş uç sınıfları; T189 ile gezme uçları, T188 ile Steam fiyatının okunması, T190 ile satışa koyma, T193 ile sipariş verme, T194 ile onaydan önceki kapanış; satıcı onayı ve ödeme akışı henüz yok). Servis kayıtları ve uçlar alan başına ayrı dosyadadır (hesap, ilan, sipariş, ödeme, yönetim), sonraki görevler aynı dosyada çakışmasın. Bağımlılık yönünü `ModuleBoundaryTests` denetler; tek istisna, modülleri birleştiren `Skinora.API`'dir. Ayrı modül seçildi, çünkü ilan ve onay bekleyen sipariş P2P'de olmayan kavramlardır; `Skinora.Transactions` içine yazılsaydı P2P kodunun her değişikliği ikisini birlikte etkilerdi.

| Konu | Karar |
|---|---|
| Bağımlılık yönü | `Skinora.Marketplace` → `Skinora.Shared`, `Skinora.Users`, `Skinora.Platform`, `Skinora.Transactions`. **Hiçbir modül pazar yerine başvurmaz.** P2P'nin pazar yerine haber vermesi gereken yerler, P2P tarafında tanımlı küçük arayüzlerdir (port); pazar yeri onları uygular |
| Portun varsayılanı | Her portun hiçbir şey yapmayan bir varsayılanı vardır ve P2P sınıflarına **isteğe bağlı kurucu parametresi** olarak eklenir. Gerekçe: mevcut testler bu sınıfları doğrudan kuruyor (ör. `new SweepQueueJob(…)`, `new TransactionCreationService(…)`); testler değişmeden derlenmeli ve geçmelidir (02 §24.1 kabul ölçütü a; adıyla sayılmış istisnalar §12.2 sonunda) |
| Pazar yerinin sahip olduğu | İlan, ürün, sipariş (satıcı onayına kadar), satıcı durumu, incelemeler, limitler ve yasaklar, liste sorgusu, ödeme sırası ve ağ kapıları |
| Ortak kalan | Satıcı onayından sonraki her şey `Transaction`'dır: ödeme, teslim, mutabakat, iade, itiraz, dondurma. Pazar yeri bunların ikinci sürümünü yazmaz |
| Kanal | `Transaction.Channel` (`P2P` / `MARKETPLACE`, 06 §9.4). Ortak kodda kanala göre ayrılan her davranış §12.2'deki listededir; liste dışında `Channel`'a bakan kod yazılmaz |

### 12.2 P2P Koduna Dokunulan Yerler

"Davranış neden değişmez" sütunu, 02 §24.1'deki istisna yoksa P2P'nin aynı sonucu verdiğini söyler.

| # | Yer (bugünkü sınıf) | Değişiklik | Neden | P2P davranışı neden değişmez |
|---|---|---|---|---|
| 1 | `Transaction` | Yeni kolonlar (06 §9.4). T181 ile yapıldı; `PayoutApproved…` alanları T201 | Kanal, pazar yerine özgü süreler ve ödeme onayı | P2P satırında `Channel = P2P`, ötekiler NULL (CHECK) |
| 2 | `TransactionCreationService` | Son kayıt açık bir veritabanı işlemine alınır; ondan önce `IItemReservationGuard` çağrılır. T184 ile yapıldı | Aynı eşya iki kanalda satılamaz (§12.5) | Yalnız satıcının o eşya için ilanı ya da süren siparişi varsa etkisi vardır (istisna 2) |
| 3 | `TransactionAcceptanceService`, `TransactionReadinessService` | Alıcı koşulları ve hazırlık kontrolleri iki ortak sınıfa çıkarılır; pazar yeri aynı sınıfları çağırır. T184 ile yapıldı: `BuyerConditions` ve `HandoverConditions` (`Skinora.Transactions`); sırayı `LifecycleConditionOrderTests` sabitler | Kuralın ikinci sürümü yazılmasın | Kod taşınır, sıra ve sonuç aynıdır; mevcut testler bunu sınar |
| 4 | `TransactionEligibilityService` | Eşzamanlı işlem ve yeni hesap sayıları yalnız `Channel = P2P` satırlarını sayar. T181 ile yapıldı | Sayaç kanala aittir (02 §24.1 tablosu) | Bugün bütün satırlar P2P'dir; sayı aynı kalır |
| 5 | `CancelCooldownEvaluator`, `TransactionReputationRefresher`, `TransactionCancellationService` | Yalnız P2P satırları sayılır. `TransactionCancellationService` bu hesabı bugün doğrudan çağırıyor; çağrı yalnız `Channel = P2P` işlemde yapılır. Yalnız sayımı süzmek yetmez: sınırı P2P iptalleriyle zaten aşmış kişinin pazar yeri iptali `User.CooldownExpiresAt`'i "şimdi + süre" yapıp P2P yasağını uzatırdı. T181 ile yapıldı: aynı nedenle `TransactionReputationRefresher`'ı çağıran `TimeoutExecutor` ve `DeadlineScannerJob` da pazar yeri işleminde yasağı hesaplatmaz (`evaluateCooldown`; sınıf kanalı kendisi bilmez) | Aynı | Aynı |
| 6 | `FraudPreCheckService` | Yüksek hacim yalnız P2P satırlarına, uyuyan hesap `User.P2PCompletedTransactionCount`'a bakar. T181 ile yapıldı | Aynı | Yeni sayaç, geçişte eski sayaçla doldurulur (06 §9.12) |
| 7 | `ReputationAggregator` | Var olan toplamın yanına P2P sayısını da yazar. T181 ile yapıldı | 6. satır | Puanın hesabı değişmez; iki kanalı zaten birlikte sayar (istisna 1) |
| 8 | `TransactionListService` (S05) | Yalnız P2P satırlarını döndürür. T181 ile yapıldı | 04 §7.17 | Bugün başka satır yok |
| 9 | `UserActiveTransactionChecker`, `ActiveTransactionCounter` | Onay bekleyen sipariş de "aktif" sayılır; ikincisi adres değiştirme uyarısındaki "eski adres şu kadar işlemde kullanılıyor" sayısıdır ve siparişe sabitlenmiş adresi de sayar (öneriyle kaydedildi — ⚠). T184 ile yapıldı (port `IAwaitingMarketplaceOrders`) | Hesap kapatma ve silme (istisna 6); sabitlenen adres siparişte de eskisi kalır | Siparişi olmayan kullanıcıda sonuç aynı |
| 10 | `AccountLifecycleService` | Silmenin veritabanı işlemi içinde **ilk iş** olarak kullanıcının `MarketplaceAccount` satırı kilitlenir (§12.5 sırası), sonra bugünkü adımlar, en sonda pazar yeri temizliği (06 §9.11) çalışır. T184 ile yapıldı (port `IMarketplaceAccountLifecycle`); hesap kapatma da aynı kilidi alır ve denetimi kilit altında yineler | İlanlar hesapla kalkar | Yeni adımlar yalnız pazar yeri tablolarına yazar |
| 11 | `SanctionsViolationHandler`, `AdminSanctionsService.AddAsync` | İşleyicinin kaydı açık bir veritabanı işlemine alınır ve önce o kullanıcının pazar yeri satırı kilitlenir (§12.6). Listeye adres eklenince, sabitlenmiş adresi eşleşen onay bekleyen siparişler port üzerinden kapatılır; aynı port, sabitlenmiş adresi eşleşen **onaylanmış** pazar yeri işlemlerini de bulur (§12.6). İşleyici kendi veritabanı işlemini açar, bu yüzden **açık bir veritabanı işleminin içinden çağrılmaz** (EF iç içe `BeginTransaction`'da hata verir) | Dönüşüm ile yaptırım dondurması yarışmasın; işleme sabitlenen adres taramadan kaçmasın (02 §21.1) | Kilitlenen satır P2P kararında kullanılmaz; işaret ve dondurma aynı. P2P işlemlerindeki aynı açık T177 ile kapandı: tarama sabitlenmiş adreslere de bakar, işleyici bekleyen işaret varken de dondurur |
| 12 | `TimeoutFreezeService`, `RestartRecoveryService` | Toplu dondurma, çözme ve kesinti uzatması onay bekleyen siparişlere de uygulanır (port). Pazar yeri işleminde ödeme süresi dolmuşsa süre yerine yalnız bekleme uzar (§12.7). "Dolmuş mu" sorusu **kesintinin başına** (`SystemHeartbeat.LastHeartbeat`) göre sorulur, yeniden başlama anına göre değil: süre kesinti sırasında dolduysa alıcının ödeme hakkı bitmemiştir, ödeme süresi P2P'deki gibi kesinti kadar uzar | 02 §24.4, §24.5 | Ayrım `Channel = MARKETPLACE` koşulundadır |
| 13 | `TimeoutExecutor`, `DeadlineScannerJob` | Pazar yeri işleminde ödeme süresi dolunca iptal etmez; kararı kesinleşme payı işi verir. Tarayıcının iki sorgusu da pazar yeri satırını **sorguda** süzer: ana aday sorgusu (200 satır) ödeme süresi dolmuş pazar yeri satırını, teslim süresi turu (`RunDeliveryTimeoutRoundsAsync`, 20 satır, Steam okur) bütün pazar yeri satırlarını almaz. Döngüde atlamak yetmez, atlanan satır partide yer tutardı. Pazar yerinin teslim süresi dolan siparişini `MarketplaceDeliveryPollingJob` ele alır (§12.9) | Kesinleşme payı; P2P'nin partisi ve okuma sınıfı dolmasın | P2P'de süre dolunca bugünkü gibi iptal; partisi aynı |
| 14 | `TransactionCancellationService` | Pazar yeri işleminde ödeme süresi dolduktan sonra taraf iptali reddedilir | 02 §24.4 "iki taraf da iptal edemez" | Yalnız `MARKETPLACE` |
| 15 | `BlockchainWebhookHandler` | Webhook'ta zaten gelen `blockTimestampMs`, `BlockchainTransaction.BlockTime`'a yazılır (T181 ile yapıldı; dört gelen tür, iki ağ). Değer zaman olamıyorsa (eksik, 0, negatif, 2020'den eski ya da taşan) NULL yazılır, webhook reddedilmez: 0 ya da saniye cinsinden bir değer yazılsaydı 1970 tarihli ödeme süresinde sayılırdı. Pazar yeri işleminde kesinleşen her ödeme §12.7'nin tek adımına verilir. Geç ödeme bildirimi satırı `DETECTED` hâlde bulursa onu kesinleştirip işler (T176 ile yapıldı, kanala bakmaz) | Ödemenin zincire girdiği an; iptalden sonra kesinleşen ödeme adreste kalmasın | P2P satırında `BlockTime` yalnız bilgidir. Tek adım ve geç bildirim P2P'de T176 ile çalışıyor |
| 16 | `AmountValidationService` | Pazar yeri işleminde ödeme satırı başına çalışan tek adım (§12.7): tutar, sonra zaman; `BlockTime > PaymentDeadline` olan ödeme gecikmiş sayılır. Kalıcı sonuç (`PaymentOutcome`), iade kaydı ve durum geçişi birlikte yazılır | 02 §24.4 | Zamana bakan kısım yalnız `MARKETPLACE`. Kalıcı sonuç ve tek adım (`PaymentOutcomeProcessor`) P2P'de T176 ile yapıldı |
| 17 | `TimeoutSchedulingService.ArmDeliveryDeadlineAsync` | `Transaction.DeliveryTimeoutMinutes` doluysa onu, boşsa bugünkü ayarı kullanır | Pazar yerinin gönderim süresi ayrı (02 §24.5) | P2P'de kolon boş |
| 18 | `DeliveryPollingJob`, `SettlementVerificationJob` | Var olan işler yalnız P2P satırlarını seçer; pazar yeri aynı kontrol sınıflarını ayrı sırada çalıştırır (§12.9) | P2P sıklığı düşmesin | P2P'nin sırası ve hızı aynı |
| 19 | `SweepQueueJob`, `SellerPayoutQueueJob`, `RefundFeeSweepQueueJob`, `OutgoingTransferConfirmationJob` | Dördü de P2P ve pazar yeri satırlarını **iki ayrı sorguyla**, her biri kendi partisiyle gezer. Pazar yeri satırı ancak `PayoutReleasedAt` doluysa sweep'e seçilir; sweep kaydı işlem satırı kilitliyken yazılır (§12.10). `SellerPayoutQueueJob` yönetici onayını işlemden ödeme satırına taşır | Bekleyen para sipariş adresinde kalır; çok sayıda pazar yeri satırı P2P'nin partisini doldurmasın | P2P sorgusu bugünkü sorgudur; önüne pazar yeri satırı giremez |
| 20 | `OutgoingTransferDispatchJob` | Pazar yeri satırları **ayrı seçimle**, kendi sırasıyla ve kendi partisiyle gezilir; P2P'nin ağ başına 20'lik partisinden yer almaz. Yer bekleyen ya da hedefi yaptırımlı satır aday sorgusuna hiç girmez (§12.10). Pay gönderimden önce tartılır; imza servisinin `DAILY_OUTFLOW_LIMIT_EXCEEDED` cevabı **iki kanalda da** `FAILED` değil bekleme olur (§12.10 "P2P ödemesi de ortak tavanda bekler"). İade tavanında pazar yerinin yarı payı da tartılır. Bilerek bekletilen satırlar (pazar yerinde yer, pay, onay, yaptırım; P2P'de §12.10 "Tavanda bekleyen" tanımına giren her satır) "kuyruk takıldı" sayımına (`ReportQueueAsync`) girmez; onların alarmları §12.12'dedir | 02 §24.7 | P2P sorgusu ve partisi bugünküdür. İki bilinçli ek vardır: hedef adresin yaptırım denetimi (§12.6, istisna 13; T177 ile yapıldı) ve tavan dolunca başarısız olmak yerine beklemek (istisna 14; proje sahibi kararı, 2026-12-27) |
| 21 | `ReconciliationService` | Bütün adresler parça parça okunur, 98 sınırı kalktı (T180 ile yapıldı) | 02 §24.7 | Okur, karar vermez (istisna 7) |
| 22 | `TransactionsHub`, `NotificationsHub`, `SystemSettingsService`, `PermissionCatalog` | Yeni oda, yeni bildirim türleri, yeni ayarlar ve iki yetki. Ayarlar ve yetkiler T182 ile, bildirim türleri T183 ile yapıldı; oda T196. `marketplace.enabled` T207'ye kadar `true` yapılamaz | §12.12, 06 §9 | Var olan değerler değişmez |
| 23 | `TransactionDetailService` | Pazar yeri işlemini yalnız taraflara gösterir: kısa herkese açık görünümü yoktur, başkasına 404 döner. Ödeme süresi dolduktan sonra ödeme adresi, tutar ve QR dönmez (07 §13.9). P2P'de satıcıya, ödemesinin ortak tavanda beklediğini (§12.10 "Tavanda bekleyen") söyleyen `sellerPayoutQueued` alanı eklenir | Bugün işlem kimliğini bilen girişsiz ziyaretçi kısa görünümü ve satıcının ham adını alır; 02 §24.4 kesinleşme beklenirken yeni ödeme istemez | Görünürlük kuralı yalnız `MARKETPLACE`; yeni alan yalnız ödemesi tavanda bekleyen P2P satıcısında `true`'dur (istisna 14) |
| 24 | `AdminTransactionQueryService`, `NotificationTargetMapper` | Kanal alanı ve süzgeci; yeni bildirimlerin hedefi (hedef T183 ile yapıldı) | 04 §7.17, §8.13 | Var olan alanlar ve hedefler değişmez |
| 25 | `HappyPathMilestoneNotificationConsumer` | Pazar yeri işleminde `→ SELLER_CONFIRMED` olayına `PAYMENT_WINDOW_OPEN` bildirimi üretmez | Aynı haberi `MARKET_ORDER_APPROVED` verir (§12.12). Üstelik ödeme adresi commit'ten sonra ayrıldığı için bildirim boş adresle gidebilirdi | Yalnız `MARKETPLACE` |
| 26 | `AdminTransactionService` (`ResumeAsync` ve iki iptal yolu) | Pazar yeri işleminde tutma kalkınca ve yönetici iptalinde bütün kesinleşmiş ödeme satırları §12.7'nin adımından geçer; önceki durumun `SELLER_CONFIRMED` olması iadeyi engellemez | Para sipariş adresinde çıkışsız kalmasın | T176 ile yapıldı; kanal koşulu yok, iki kanalda aynıdır |
| 27 | `OutboundApprovalService` | Onay listesine pazar yerinin onay bekleyen ödemeleri ayrı bir dizi olarak eklenir; onayı ayrı uçtur (§12.10; 07 §13.8 AD64) | Onay, para sipariş adresinden çıkmadan önce alınır | Bugünkü dizi, uç ve onay kaydı aynı |
| 28 | `UserProvisioningService` | Yeni kullanıcı kaydıyla aynı veritabanı işleminde `MarketplaceAccount` satırını açar (port). T182 ile yapıldı: `IMarketplaceAccountProvisioner` (`Skinora.Users`), kullanıcıyla aynı `SaveChanges`'te | Kilit satırı ilk P2P işlemi sırasında yarışlı oluşmasın (§12.5) | Yalnız yeni bir tabloya yazar |
| 29 | `PaymentRefundToBuyerConsumer` | Yalnız **yönetici iptal ettiği** pazar yeri işleminde iade tutarı işlemin toplamından değil, kabul edilmiş ödeme satırından hesaplanır: gelen tutar − o satır için açılmış iadeler (§12.7) | Gelmemiş ya da zaten iade edilmiş para iade edilmesin | P2P'nin iptal iadesi ve pazar yerinin öteki iadeleri bugünkü gibi `TotalAmount`'tan. T176: iade satırı kaynak ödemesini taşır; "kabul edilmiş satır yoksa iade açılmaz" kuralı `HandleAsync(…, requiresAcceptedPayment)` parametresidir. T181: olayı alan `Handle` kanalı okuyup pazar yeri işleminde `true` geçer |
| 30 | `PayoutRefundExclusivity` | (a) `ClaimAsync`'in, çağıranın açtığı veritabanı işlemi içinde çalışan ve commit'i çağırana bırakan bir sürümü eklenir; iade yoluna girmiş işlemin ödemesini kapatma adımı da aynı işlemdedir. (b) `OutboundBlockReason`'a `DESTINATION_SANCTIONED` eklenir (§12.6) — T177 ile yapıldı | Pay damgası ile `DispatchStartedAt` tek veritabanı işleminde yazılır (§12.10). Bugünkü `ClaimAsync` kendi işlemini açar, EF iç içe işlemi reddeder | P2P bugünkü `ClaimAsync`'i çağırmayı sürdürür. Ödeme / iade dışlaması kuralı aynıdır, ikinci sürümü yazılmaz |
| 31 | `UserProfileService` (`GET /users/me/stats`, S05) | Tamamlanan işlem sayısından pazar yeri payı düşülür (`IMarketplaceCompletedTransactionCounter`; port `Skinora.Users`'ta, uygulaması `Skinora.Transactions`'ta). T181 ile yapıldı; bu satır tabloya T181'de eklendi | S05 P2P'nin panelidir (07 §13.9 U2) | Pazar yeri işlemi olmayan kullanıcıda düşülen sayı 0'dır. Puan ve oran iki kanalı saymaya devam eder |

**Bilerek değişmeyenler.** Aşağıdakiler `Transaction` okur ama kanala bakmaz; iki kanalda aynı davranmaları istenir. Listede olmayan yeni bir okuyucu bulunursa iki tablodan birine yazılır.

| Yer | Neden kanala bakmaz |
|---|---|
| `PlatformPublicService` | Herkese açık "tamamlanan işlem" sayısı platformun toplamıdır; pazar yeri satışları da sayılır |
| `CountdownSyncBroadcaster` | Ödeme süresi geçmiş pazar yeri siparişine 0 yayınlar. Zararsızdır: S29 evreyi sayaçtan değil `stage` alanından okur |
| `AdminDashboardService`, izleme (`Monitoring*`) servisleri, `AdminUserActivityProvider` | Yönetici toplamları iki kanalı kapsar; ayrıntı S32'dedir |
| `WarningDispatcher` | Ödeme ve gönderim uyarısının metni, kanalı ve damgası iki kanalda aynıdır; pazar yerinde ödeme uyarısını başlatan iş farklıdır (§12.8) |
| `FraudFlagAdminQueryService`, `FraudFlagService` | Kişinin işlemlerini kanaldan bağımsız gösterir ve dondurur (02 §14.0) |
| `TransactionFlaggedNotificationConsumer`, `PaymentReceivedNotificationConsumer`, `PayoutCompletedNotificationConsumer`, `TransactionItemNameLookup` | Onaydan sonraki bildirimler ortaktır; yalnız taraf ve eşya adını okurlar |
| `EnsurePaymentMonitorJob`, `EnsurePostCancelMonitorJob`, `OutboundRowClosureService`, `HotWalletMonitorJob` | Adres izleme, takılan satırı elle kapatma ve cüzdan bakiyesi ağa aittir, kanala değil |
| `MultiAccountDetector`, `NonDeliveryAbuseEvaluator` | Kişiye aittir (02 §24.1 istisna 1) |
| `DeliveryConfirmationService`, `BuyerTradeUrlUpdateService`, `DisputeService`, `AdminDisputeService`, `PayoutIssueService` | Onaydan sonraki adımlar ortaktır (§12.1) |
| `PayoutCompletedConsumer`, `PaidTransactionCompleter` | Ödemenin tamamlanması iki kanalda aynıdır |
| `BlockchainPayoutVerifier` | Satıcının "param gelmedi" kaydında zincirdeki ödemeye bakar; ağa aittir (T181'de eklendi) |
| `PaymentAddressAllocator`, `EnsurePaymentAddressJob` | Her işlemin adresi aynı yolla ayrılır |

**Değişmesine izin verilen testler** (02 §24.1 kabul ölçütü a). Bunlar yalnız kataloglardaki satır sayısını sabitler ve yeni değer eklenince değişir; başka hiçbir testin beklentisi değiştirilmez:

| Dosya | Sabitlediği sayı |
|---|---|
| `Skinora.Shared.Tests/Unit/EnumTests.cs` | Bildirim türü, denetim eylemi ve enum sayısı |
| `Skinora.Platform.Tests/Integration/SeedDataTests.cs` | Sistem ayarı sayısı |
| `Skinora.Platform.Tests/Unit/Audit/AuditLogCategoryMapTests.cs` | Denetim eylemlerinin gruplara dağılımı |
| `Skinora.API.Tests/Unit/Monitoring/NotificationAlertingProvisioningTests.cs` | Para alarmı kuralı sayısı |
| `frontend/src/i18n/catalog-parity.test.ts` | Denetim eylemi sayısı |
| `Skinora.Notifications.Tests/Unit/AdminAlertNotificationConsumerTests.cs` | Yönetici bildirimi tüketicilerinin para alarmı / öteki diye sınıflandırılması; yeni tüketici bir satır ekler (T176) |
| `Skinora.API.Tests/Integration/AdminRolesEndpointTests.cs` | Yetki sayısı (T182) |
| `Skinora.API.Tests/Integration/NetworkDimension/NetworkFeePolicyMigrationRehearsalTests.cs` | Geçiş provası sonundaki ayar sayısı (T182) |

P2P ödemesinin ortak tavanda beklemesi (satır 20, 02 §24.1 istisna 14) bu listeye ek **gerektirmez**: bugün hiçbir backend testi `DAILY_OUTFLOW_LIMIT_EXCEEDED` cevabını kullanmıyor (kodda arandı, 2026-12-27). İki zincir servisinin testleri servisin reddini sınar; servis değişmediği için onlar da değişmez.

Kullanıcı satırlarını silen test hazırlığı (`AuthSteamEndpointTests.ResetFakes`) T182'den beri önce `MarketplaceAccounts` satırlarını siler; beklentiler aynıdır. T184'ten beri P2P işlem açma, hesap kapatma ve silme de eksik satırı açar; `TransactionLifecycleEndpointTests` ve `AccountLifecycleEndpointTests` temizliği aynısını yapar. Kullanıcı silen her test önce bu satırları siler.

**Değişmeyen ama bilinmesi gereken:** `ItemPriceCache` tablosu pazar yeri için **kullanılmaz**. P2P'nin fiyat denetimi (`PriceService`) önce bu tabloya, sonra kapalı duran fiyat istemcisine bakıyor; pazar yeri tabloyu doldursaydı P2P'nin denetimi kendiliğinden çalışmaya başlardı (02 §24.2 "P2P'nin fiyat denetimi bugünkü hâlinde kalır"). Pazar yerinin fiyatı ürün satırında durur (06 §9.3) ve kendi istemci kaydını kullanır.

### 12.3 Durum Makineleri

#### 12.3.1 İlan

Dört durum vardır. **"Gizli" bir durum değildir:** gizlenme nedenleri birden çok olabilir ve çoğu kendiliğinden biter; tek bir sorgu koşulu olarak hesaplanır (§12.11). Böylece "geri açmayı unutan iş" diye bir hata oluşamaz.

| Durum | Anlamı |
|---|---|
| `IN_REVIEW` | Yönetici kararı bekliyor; listede yok, fiyatı değişmez |
| `ACTIVE` | Satışa açık; yayın koşulunu (02 §24.2) sağlıyorsa görünür |
| `RESERVED` | Süren siparişi var |
| `CLOSED` | Kapandı; nedeni `CloseReason`'da (06 §9.2) |

| Geçiş | Tetikleyen | Koruma koşulu | Yan etki |
|---|---|---|---|
| → `ACTIVE` | Satıcı yayınlar ya da kapanmış ilanı yeniden açar | Satıcı koşulları, ilan sınırı, fiyat sınırı, eşya en çok 5 dakika önceki okumada satıcıda / takas edilebilir / izi var (§12.9), eşyanın açık işlemi ve başka açık ilanı yok, inceleme nedeni yok | `ExpiresAt` = şimdi + ömür |
| → `IN_REVIEW` | Aynı | Aynı, ama en az bir inceleme nedeni var | İnceleme kaydı, satıcıya ve yöneticiye bildirim. `ExpiresAt` boş; ömür onayda başlar (öneriyle kaydedildi — ⚠) |
| `ACTIVE` → `ACTIVE` | Fiyat değişikliği, uzatma | Siparişi yok; yeni fiyat denetimden geçti | Fiyat hemen geçerli; bitiş değişmez. Uzatmada `ExpiresAt` = şimdi + ömür |
| `ACTIVE` → `IN_REVIEW` | Satıcı incelemeye gönderir; ya da geç gelen Steam fiyatı eşiği aşar | Siparişi yok | İnceleme kaydı |
| `RESERVED` (değişmez) | Geç gelen Steam fiyatı eşiği aşar | Siparişi var | İnceleme kaydı açılır; ilan ancak sipariş bitince `IN_REVIEW` olur |
| `RESERVED` (değişmez) | Yönetici o incelemeyi **onaylar** | İnceleme hâlâ bekliyor | İnceleme kapanır; onaylanan fiyat ve nedenler ilana yazılır. Sipariş bitince ilan olağan kuralla döner |
| `RESERVED` (değişmez) | Yönetici o incelemeyi **reddeder** | Gerekçe yazıldı | İnceleme kapanır; `PendingCloseReason = REVIEW_REJECTED`, gerekçe ve yönetici ilana yazılır. Süren sipariş etkilenmez; bitince ilan dönmez, `CLOSED / REVIEW_REJECTED` olur |
| `IN_REVIEW` → `ACTIVE` | Yönetici onaylar | İnceleme hâlâ bekliyor | Onaylanan fiyat ve nedenler ilana yazılır; aynı nedenle o fiyat ve altı yeniden incelemeye düşmez (fiyat alt eşiği hariç) |
| `IN_REVIEW` → `CLOSED` | Yönetici reddeder | Gerekçe yazıldı | `REVIEW_REJECTED`; yeniden açılamaz |
| `ACTIVE` → `RESERVED` | Sipariş oluşur | Satır hâlâ `ACTIVE` ve fiyatı alıcının gördüğü fiyat | `ActiveOrderId` yazılır |
| `RESERVED` → `ACTIVE` | Sipariş, ilanı geri döndüren bir nedenle biter (02 §24.4) | `ActiveOrderId` o sipariş; satıcının `MarketplaceAccount` satırı kilitli (§12.5) | Saklanan kapanış nedeni (`PendingCloseReason`) varsa ilan onunla kapanır. Eşya o arada açılmış bir P2P işlemindeyse `CLOSED / MOVED_TO_PRIVATE_SALE`. Süresi dolmuşsa `CLOSED / EXPIRED`; bekleyen inceleme varsa `IN_REVIEW` |
| `RESERVED` → `CLOSED` | Sipariş, ilanı döndürmeyen bir nedenle biter ya da eşya teslim edilir | Aynı | Neden yazılır; teslimde `SOLD`. Saklanan kapanış nedeni varsa teslim dışındaki hâllerde o yazılır. Teslim sonradan geri alınırsa neden `SELLER_DID_NOT_DELIVER` olur (öneriyle kaydedildi — ⚠). Hedef (T197): yöneticinin siparişteyken kaldırdığı ya da incelemesini reddettiği ilan o hâlde de yeniden açılamaz |
| `ACTIVE` / `IN_REVIEW` → `CLOSED` | Satıcı kaldırır, yönetici kaldırır, süre dolar, eşya gitmiş ya da uygun değil, P2P işlemi açılır, hesap silinir | Satıcı kaldırmasında siparişi yok | Neden yazılır. `RESERVED` ilanı yönetici kaldırırsa neden saklanır, sipariş sürer, sipariş bitince ilan dönmez |

**Yapıldı (T190):** tablodaki bütün geçişler `ListingTransitions` sınıfındadır; ilanın durumunu başka kod yazmaz (test koruması). Sonraki görevler oradaki metotları çağırır.

- Geçiş, çağıranın veritabanı işleminde ve satıcının hesap kilidi altında çalışır; işlem açık değilse hata verir ve hiçbir şey yazmaz (test, sınıfın bütün geçişlerini dolaşır; yeni geçiş listeye kendiliğinden girer). Süresi dolanı kapatan geçiş tek istisnadır: kilit istemez, bitişi `UPDATE`'in içinde yeniden sorar.
- Ret hata değil cevaptır (`false`, boş ya da 0). Tablonun izin vermediği geçiş hiçbir şey yazmaz.
- Süresi dolmuş ama işin henüz kapatmadığı `ACTIVE` ilan satışta sayılmaz: fiyatı değişmez, uzamaz, ayrılmaz, ilan sınırına girmez. Eşya yeniden satışa konursa eski satır aynı işlemde `EXPIRED` olur (öneriyle kaydedildi — ⚠).
- Yeniden açılan ilan aynı satırdır: fiyatı, ağları ve onayı (`ApprovedReasons`) durur; ömrü, eşyanın sertifikası ve izi son okumadan yenilenir. Onay, kendisinden **sonra** yapılan yönetici kaldırmasını kapsamaz (öneriyle kaydedildi — ⚠).
- Önceki daha düşük fiyatın onayı yeni fiyata taşınmaz (öneriyle kaydedildi — ⚠).

**Yönetici kararları (T192):** onay, ret, kaldırma ve satıcı incelemesinin kararı `MarketplaceDecisions`'tadır. Her karar satıcının hesap kilidi altında tek veritabanı işlemidir: durum, denetim kaydı ve satıcı olayı birlikte yazılır ya da hiçbiri yazılmaz. Yöneticinin gördüğü durum kilit altında yeniden sorulur; iki yöneticiden yalnız biri yazar.

- Yönetici `RESERVED` ilanı kaldırırsa bekleyen inceleme de geri çekilir (`WITHDRAWN`): karar verilecek bir şey kalmamıştır, sonraki bir onay satıcıya yanlış bildirim gönderirdi (öneriyle kaydedildi — ⚠).
- Hesap silinince satıcının **kendi** bekleyen incelemesi de geri çekilir ve `ActiveSellerReviewId` boşalır; sonuçlanmış inceleme olduğu gibi kalır (06 §9.11).
- Beklenen sürede alınamayan satır, kilitten önceki okumalarda da "yoğun" cevabıdır (07 §13.8); başka veritabanı hatası hata olarak kalır.
- Kapanacağı yazılmış (`PendingCloseReason` dolu) `RESERVED` ilana yeni inceleme açılmaz (öneriyle kaydedildi — ⚠).
- İlan incelemesinin nedeni yalnız fiyat, uyuyan hesap ve önceki kaldırmadır; `HIGH_VOLUME`, sıfır ya da tanımsız bayrak hata verir.

**Yüksek hacim (T192):** kural `ISellerVolumeRule`'dadır; "Satın al" onu hesap kilidi altında, kendi işleminde, siparişi yazmadan önce sorar (kilidi kural almaz). Eşik **aşılınca** (eşitlik geçer) satıcı incelemesi, ilanların gizlenmesi ve iki olay çağıranın işleminde yazılır (gizlenme olayı §12.12'deki tek kapıdan geçer: satışta ilanı olmayana ve pazar yeri kapalıyken çıkmaz); çağıran sipariş yazmaz ama işlemi **kaydeder**. Verilmekte olan siparişin kendisi sayıma girmez (öneriyle kaydedildi — ⚠).

#### 12.3.2 Sipariş

Sipariş iki parçadır: satıcı onayına kadar `MarketplaceOrder`, sonrasında `Transaction`. İkisi **aynı kimliği** taşır (`Transaction.Id = MarketplaceOrder.Id`). Gerekçe: adres ve bağlantı baştan sona aynı kalır ve bir sipariş iki kez işleme dönüşemez, çünkü ikinci kayıt birincil anahtara takılır.

| Durum | Anlamı |
|---|---|
| `AWAITING_SELLER` | Satıcının onayı bekleniyor; işlem kaydı yok, para istenmedi |
| `CONVERTED` | Satıcı onayladı, `Transaction` oluştu. Bundan sonraki evre yalnız `Transaction.Status`'tan okunur |
| `CLOSED` | Onaydan önce kapandı; nedeni `CloseReason`'da |

| Geçiş | Tetikleyen | Koruma koşulu | Yan etki |
|---|---|---|---|
| → `AWAITING_SELLER` | Alıcı "Siparişi ver" | 03 §13.5 adım 5'in tamamı; ilan `ACTIVE` ve görünür; alıcının gördüğü toplam aynı; aynı istek daha önce sipariş açmamış | İlan `RESERVED`; fiyat, oran, ağ, ücret, iki adres, takas bağlantısı ve süreler sabitlenir; satıcıya bildirim |
| → `CONVERTED` | Satıcı "Onayla" | §12.4 | `Transaction` `SELLER_CONFIRMED` olarak doğar |
| → `CLOSED` | Aşağıdaki nedenler | Satır hâlâ `AWAITING_SELLER` | Nedene göre ilan, sayaç ve bildirim |

Kapanış nedenlerinin sonucu 02 §24.4 tablosudur; kayıttaki karşılıkları:

| `CloseReason` | İlan | Sayaç |
|---|---|---|
| `SELLER_NO_RESPONSE` | Döner, ama satıcının bütün ilanları gizlidir | Satış yasağı olayı (dönem başına bir) |
| `SELLER_REJECTED` | Kapanır | Satış yasağı olayı |
| `SELLER_SIDE_BLOCK` | Kapanır | Satış yasağı olayı |
| `SELLER_INVENTORY_PRIVATE` | Kapanır; öteki ilanlar gizlenir | Satış yasağı olayı (art arda olanlar bir) |
| `BUYER_SIDE_BLOCK` | Döner | Alıcının günlük sınırı |
| `BUYER_WITHDREW` | Döner | Alıcının günlük sınırı |
| `ACCOUNT_RESTRICTED` | Döner; kısıtlı satıcıysa zaten gizlidir | Yok. Hangi taraf olduğu yalnız yöneticiye görünen kolonda durur |
| `STEAM_UNAVAILABLE` | Döner | Yok |
| `SELLER_LIMIT_REACHED`, `SELLER_SALES_BAN`, `SELLER_UNDER_REVIEW`, `MARKETPLACE_CLOSED`, `ADMIN_CANCELLED` | Döner (koşul sağlanmıyorsa gizli) | Yok |

**Yarışlar:** her geçiş `WHERE Status = <beklenen>` koşullu tek `UPDATE` ile yapılır. Satıcı onayı, süre dolması ve alıcının vazgeçmesi aynı anda gelirse yalnız biri satırı değiştirir; diğerleri 0 satır görür ve güncel durumu döner.

> **Yapıldı (T193):** ilk geçiş (→ `AWAITING_SELLER`) `OrderPlacer`'dadır. Denetimlerin hepsi aynı metotla iki kez sorulur: önce kilitsiz (Steam en son), sonra iki tarafın hesap kilidi altında. Dönüşüm T195.

> **Yapıldı (T194, ⚠ GÜVENLİK):** kapanış. `AWAITING_SELLER`'dan onay dışındaki tek çıkış `OrderClosings.CloseAsync`'tir; sipariş, ilan, sayaç, yasak, olay ve takas bağlantısının boşaltılması tek veritabanı işlemindedir. Yukarıdaki iki tablo `OrderClosingRule`'dadır, satırı olmayan neden hatadır. Kodda netleşenler (öneriyle kaydedildi — ⚠):
>
> - **Kapanan ilanın nedeni:** ret `SELLER_REJECTED_ORDER`; satıcı engelinde eşya yoksa `ITEM_NOT_FOUND`, P2P'deyse `MOVED_TO_PRIVATE_SALE`, takas edilemiyor / izi yok / izi değişmişse `ITEM_NOT_ELIGIBLE`, hesap koşulu ve gizli envanterde `ACCOUNT_CONDITION`.
> - **İlan hâlâ bu sipariş için tutuluyorsa** (aynı kimlikle açık işlem var) hiçbir şey kapanmaz, hata olur.
> - **Süresi dolmuş ama işin henüz uğramadığı siparişte** ret ve vazgeçme, sürenin nedeniyle kapatır ve 409 `ORDER_NOT_OPEN` döner: alıcı, cevap vermeyen satıcı yüzünden sayaç yemez.
> - **Yasak, kapanışı yapan işlemde yazılır.** Satış yasağında satıcının bekleyen siparişleri de aynı işlemde kapanır. Yasak sürerken gelen olay yasağı uzatmaz. Alıcı yasağında öteki bekleyen siparişleri sürer.
> - **Alıcı yasağının kararı yazıldıktan sonra yalnız `BuyerBannedUntil`'dir;** ondan önceki kapanışlar bir daha sayılmaz. Yasağı elle kaldırmak için alan **boşaltılmaz, şimdiye çekilir**: boşaltılırsa son 24 saatin kapanışları yeniden sayılır ve alıcı yine durur.
> - **Sıradaki teklifin fiyatı** kapanış işleminde yalnız veritabanından okunur; ağa ya da Steam'e sorulmaz.

**Süre dolarken süren onay:** onay Steam okumaları yüzünden saniyeler sürer. Deneme başlarken `ApprovalStartedAt` yazılır; süre dolmadan başlamış deneme sonuçlanana kadar (en çok 2 dakika) sipariş kapatılmaz (öneriyle kaydedildi — ⚠). Deneme bu sınırı aşamaz: onay isteği en çok 45 saniye sürer (07 MK22) ve dönüşümün veritabanı işlemi, `ApprovalStartedAt`'in üstünden 2 dakika geçmişse başlamaz. Satıcı hiç denemediyse neden `SELLER_NO_RESPONSE`, denediyse ve Steam cevap vermediyse ya da okuma payı doluysa ("yoğun", §12.9) `STEAM_UNAVAILABLE` olur; "yoğun" cevabı da deneme sayılır.

### 12.4 Siparişin İşleme Dönüşmesi

Dönüşüm, satıcının onayının geçtiği andır ve tek veritabanı işlemidir.

1. **Önce, veritabanı işlemi dışında:** P2P hazırlık kontrolleri (eşya, iz, alıcının takas bağlantısı ve uygunluğu, alıcının teklif listesi tabanı). Steam okumaları kilit tutmaz.
2. **Veritabanı işlemi açılır.** İki tarafın `MarketplaceAccount` satırı `UserId` sırasıyla kilitlenir (§12.5).
3. **Kilit altında yeniden okunur:** §12.6'daki denetimler ve satıcının açık sipariş sınırı.
4. Sipariş koşullu olarak `CONVERTED` yapılır (0 satır → geri al).
5. Satıcı bu siparişle sınıra ulaşıyorsa onay bekleyen **diğer** siparişleri aynı veritabanı işleminde, `Id` sırasıyla `SELLER_LIMIT_REACHED` ile kapanır ve ilanları döner. Bu adım `Transaction` yazılmadan önce yapılır, çünkü kilit sırası böyledir (§12.5).
6. `Transaction` bellekte kurulur ve **var olan durum makinesinden** geçirilir: `CREATED → ACCEPTED → SELLER_CONFIRMED`; üç `TransactionHistory` satırı yazılır. Durum elle atanmaz, çünkü makinenin koruma koşulları (alıcı, iade adresi, takas bağlantısı, hazırlık onayı) burada da geçerlidir. Makine `ACCEPTED`'e girerken `AcceptedAt`'e o anı yazar; dönüşüm, geçişlerden **sonra** ve kayıttan önce bu alana siparişin `CreatedAt`'ini yazar (06 §9.4).
7. Yan kayıtlar: seçilen ağ için `TransactionNetworkOption`, ödeme süresi, kesinleşme payının sonu, gönderim süresi, `MarketplaceOrderConvertedEvent`, `PaymentMonitorStartRequestedEvent` ve `TransactionStatusChangedEvent (→ SELLER_CONFIRMED)`.
8. **Commit.** Ödeme adresi bugünkü gibi commit'ten sonra ayrılır (`IPaymentAddressAllocator`; olmazsa `EnsurePaymentAddressJob` yeniden dener).

`TransactionCreatedEvent` ve `BuyerAcceptedEvent` **yayınlanmaz**: ilki alıcıya davet, ikincisi satıcıya "hazır mısın" bildirimi üretir, ikisi de pazar yerinde yanlıştır. P2P'nin kimlik alanı `BuyerIdentificationMethod = STEAM_ID` olarak doldurulur; davet bağlantısı oluşmaz.

### 12.5 Eşya Ayırma

**Kural:** bir satıcının bir eşyası aynı anda en çok bir açık işlemde ya da siparişte olabilir. İki kat korunur.

**1. Tek kilit.** Satıcının `MarketplaceAccount` satırı kilit noktasıdır. Satışa koyma, yeniden açma, "Satın al", satıcı onayı ve P2P işlemi açma, son kayıttan hemen önce bu satırı `ExecuteUpdate` ile kilitler ve eşyanın durumunu kilit altında yeniden okur. Kalıp bugün `DepositRefundLimitLock`'ta kullanılıyor; ham SQL yoktur.

| İşlem | Kilit altında bakılan | Çakışma varsa |
|---|---|---|
| Satışa koyma / yeniden açma | Açık `Transaction`, kapanmamış ilan | O eşya dışarıda kalır, nedeni yazılır |
| "Satın al" | İlan `ACTIVE`, açık `Transaction` yok | "Başkası aldı" / "artık satışta değil" |
| Satıcı onayı | Açık `Transaction` yok | Sipariş `SELLER_SIDE_BLOCK` |
| P2P işlemi açma | `AWAITING_SELLER` sipariş | P2P isteği 422 `ITEM_HAS_MARKET_ORDER` ile reddedilir (07 §13.9) |
| P2P işlemi açma | `ACTIVE` ya da `IN_REVIEW` ilan | İlan `MOVED_TO_PRIVATE_SALE` ile kapanır, P2P işlemi açılır; ikisi aynı veritabanı işlemindedir |
| P2P işlemi açma | Siparişi az önce bitmiş, henüz `RESERVED` duran ilan | P2P işlemi açılır; ilanı geri döndüren adım aşağıdaki satıra takılır |
| İlanın geri dönmesi (olay tüketicisi, `MarketplaceOutcomeReconcileJob`) | Eşyanın açık P2P işlemi | İlan `ACTIVE` olmaz, `MOVED_TO_PRIVATE_SALE` ile kapanır |

**2. Benzersizlik indeksleri.** Kilit atlanırsa kayıt veritabanında durur: açık ilanda `(SellerId, ItemAssetId)`, onay bekleyen siparişte `(ListingId)`, açık işlemde bugün var olan `UQ_Transactions_SellerId_ItemAssetId_Active`. Sonuncusu iki kanalı kendiliğinden kapsar, çünkü onaylanmış sipariş de bir `Transaction`'dır.

- **P2P'de kilit pazar yeri kapalıyken de alınır.** Açma ve kapama anında iki farklı yol çalışmasın diye; bu, "açıkken ve kapalıyken aynı sonuç" ölçütünü de basitleştirir. Kilit satırı kullanıcı kaydıyla birlikte açılır (§12.2 satır 28), var olan kullanıcılara geçiş yazar (06 §9.12); böylece P2P isteği satır oluşturmaz ve iki eşzamanlı istek birincil anahtarda çarpışmaz. Satır yine de bulunamazsa oluşturulur; birincil anahtar ihlali yakalanıp satır yeniden okunur, istek 500 dönmez. **Bu adım geldi (T182):** `IMarketplaceAccounts.EnsureAsync` kendi bağlantısında çalışır, çağıranın bekleyen değişikliklerine ve veritabanı işlemine dokunmaz. Bu yüzden kilitten ve çağıran işlem `Users`'a yazmadan **önce** çağrılır; sonra çağrılırsa iki bağlantı birbirini bekler.
- **Satır açılamazsa istek durur (T184):** bu yalnız veritabanı cevap vermezken olur; P2P isteği bugünkü veritabanı hatasıyla biter, hiçbir şey yazılmaz. Kilitsiz sürdürülmez, çünkü o zaman eşya iki kez satılabilirdi.
- **Yapılanlar (T184):** kilit `IMarketplaceAccounts.LockAsync`'tir: açık veritabanı işlemi ister, birden çok kişiyi küçük `UserId`'den başlayarak kilitler. Tablodaki ilk iki P2P satırı ve `RESERVED` satırı, hesap kapatma ve silme bunu kullanır. **Satışa koyma ve yeniden açma da kullanır (T190):** Steam okuması ve ürün satırının açılması kilitten öncedir; sonra her eşya **kendi** veritabanı işleminde yazılır ve kilit altında hesap koşulları, pazar yerinin açık olması, açık işlem ve sipariş, açık ilan ve ilan sınırı yeniden okunur. Bir eşyanın hatası ötekileri geri almaz; art arda üç beklenmeyen hatada kalanlar denenmez. Ürün satırı kendi bağlantısında açılır, iki satıcı aynı anda açarsa tek satır kalır. **Fiyat, uzatma, kaldırma, "satıştayım" ve yeniden görünür yapma da kullanır (T191):** her fiyat kendi işleminde, uzatma 100 ilanlık parçalarla ve parça içinde küçük `Id`'den başlayarak yazılır; askı, pazar yerinin açık olması ve ilanın hâli kilit altında yeniden okunur. Yeniden görünür yapmanın Steam okuması kilitten öncedir. Süresi dolanı kapatan iş hesap kilidi almaz, bitişi `UPDATE`'in içinde sorar; bildirimi yazarken alır. Satıcı onayı (T195) ve ilanın geri dönmesi (T197) henüz yoktur.
- **"Satın al" (T193):** **iki tarafın** satırını da kilitler; yalnız satıcınınki kilitlenirse alıcı aynı anda hesabını silebilir. Steam okuması ve ağ ücretinin sorulması kilitten **öncedir**; kilit altında ilan, fiyat ve toplam, iki tarafın koşulları, alıcının sınırları ve yüksek hacim yeniden okunur. Steam'e yeniden sorulmaz: ilk cevap kullanılır. Alıcı takas bağlantısını arada değiştirdiyse yenisi denetlenmemiştir, sipariş açılmaz (`STEAM_UNAVAILABLE`, deneme sayılmaz; öneriyle kaydedildi — ⚠). Sipariş, satıcı olayı ve ilanın ayrılması tek işlemdedir. İlan son anda değiştiyse ya da sipariş numarası doluysa baştan bakılır, en çok 3 kez; sonra `MARKET_BUSY`. **Kilitten önceki ve sonraki düz okumalar da kilitlenmenin kurbanı olabilir** (satıcının o anda fiyat değiştirmesi yeter); onlar da aşağıdaki kuralla yeniden çalışır. Steam okuması başladıysa ikinci kez yapılmaz: hatayla bittiyse cevap `MARKET_BUSY`'dir. Hesap satırını 30 saniye alamayan istek de `MARKET_BUSY` alır (öneriyle kaydedildi — ⚠)
- **Kilit sırası (her yerde):** `MarketplaceAccount` (küçük `UserId` önce) → `Users` → `SystemSettings` → `MarketplaceNetworkState` → `DepositRefundLimitLocks` → `MarketplaceProduct` → `MarketplaceOrder` → `MarketplaceListing` (son ikisi `Id` sırasıyla) → `MarketplaceReview` → `MarketplaceSellerFault` → `FraudFlags` → `Transactions` → `BlockchainTransactions`. Son ikisinin sırası bugünkü ödeme / iade dışlamasıyla aynıdır (§3.3). Bir adımı gerekmeyen işlem o tabloyu atlar, geri dönmez.
- **Sıranın getirdiği kurallar:** hesap silme önce `MarketplaceAccount`'u kilitler, sonra `Users`'a yazar; aktif işlem ve açık sipariş denetimi veritabanı işleminden önce yapılır ve kilit altında yinelenir (T184), yoksa arada açılan sipariş silinmiş hesapta kalırdı. Pazar yerini kapatma siparişleri `Id` sırasıyla ve **her birini kendi veritabanı işleminde** kapatır (§12.13). Dönüşüm öteki siparişleri `Transaction`'dan önce kapatır (§12.4 adım 5). İade gönderimi ağ kilidini depozit iade kilidinden önce alır. `MarketplaceOrder.PayoutQueuedAt`, `Transactions` satırını kilitleyen veritabanı işleminde yazılmaz; o işlem bittikten sonra ayrı bir işlemde yazılır (§12.10).
- **Kapanış başkalarına yazmadan önce bakar (T194):** alıcıya önerilecek sıradaki teklif başka satıcıların ilan, hesap ve sayaç satırlarından okunur. Hesap kilidi de bir yazmadır; bu yüzden teklif **kilitten de önce** okunur. Bilgi amaçlıdır, o arada satılmış olabilir. Sayaçlar, yasak kararı ve takas bağlantısı kilit altında okunur, ama ilk sipariş yazılmadan önce; yazma başladıktan sonra yalnız o satıcının kendi ilanları okunur (bildirimi için). Yasak, yüksek hacim ve satıcı sınırıyla birlikte kapanan **öteki** siparişlerin teklifi, hangileri oldukları ancak kilit altında belli olduğu için kilit altında okunur.
- **Kilitlenme (SQL Server 1205):** kodda `READ_COMMITTED_SNAPSHOT` ve EF yeniden deneme ayarı bulunamadı; düz okuma da kilit bekler. Kurban seçilen veritabanı işlemi baştan, en çok 2 kez, 50–250 ms rastgele arayla yeniden çalışır (öneriyle kaydedildi — ⚠); Steam okumaları yinelenmez. Üçüncüde pazar yeri isteği 503 `MARKET_BUSY` alır, iş ise sonraki turda dener. P2P isteğinde yeniden deneme yalnız yeni kilidin alındığı veritabanı işlemini kapsar; tükenirse bugünkü hata döner. Yeniden deneme tek yerdedir (`DeadlockRetry`, `Skinora.Shared`; T184). **Satıcının istekleri (T193):** giriş (ayar, koşul, hesap satırını açma) ve kilitten önceki bütün düz okumalar aynı kuralla yeniden çalışır; tükenirse ya da kilit bekleme süresi dolarsa cevap 503 `MARKET_BUSY`'dir (`SellerEntry`). P2P işlemi açılırken pazar yerinin eklediği ilk bakış (hesap satırı var mı, `ItemReservationGuard.PrepareAsync`) da yeniden denenir; P2P'nin kendi okumaları denenmez. **T194:** `MarketplaceOrderDeadlineJob`'un düz okumaları da (ayarlar, pazar yerinin açık olması, listeler, yeniden sorulan durum) aynı kuralla yinelenir; tükenirse yalnız o bölüm sonraki tura kalır. Ret ve vazgeçmenin okumaları ile hesap silme, hesap kapatma ve yaptırım işaretinin pazar yeri hesap satırına ilk bakışı (`MarketplaceAccountLifecycle.EnsureAsync`) da yinelenir.
- **Aynı isteğin tekrarı:** "Satın al" isteği alıcının ürettiği `ClientRequestId`'yi taşır. `(BuyerId, ClientRequestId)` benzersizdir; tekrar gelen istek yeni sipariş açmaz, var olanı döner. Satışa koymada aynı görevi açık ilan indeksi görür.

### 12.6 Dönüşüm Anındaki Denetimler

02 §24.4 "denetim ile dönüşme bölünemez" der. §12.4 adım 3'te, kilit altında veritabanından yeniden okunur (önbellek yok):

| Denetim | Geçmezse |
|---|---|
| İki tarafın hesap işareti, askısı, kapalı / silinmiş hesap | Sipariş `ACCOUNT_RESTRICTED` |
| Sabitlenen iki adres güncel yaptırım listesinde mi | Sipariş `ACCOUNT_RESTRICTED`; eşleşen tarafa bugünkü `ISanctionsViolationHandler` ayrıca işler. İşleyici, sipariş kapanışı commit edildikten **sonra**, ayrı veritabanı işleminde çağrılır; süreç o arada ölürse kapanış olayının tüketicisi aynı çağrıyı yapar |
| Pazar yeri açık mı | Sipariş `MARKETPLACE_CLOSED` |
| Bakım ya da Steam kesintisi var mı | Onay verilmez, sipariş durur (süresi zaten donmuştur); satıcı sonra yeniden dener |
| Seçilen ağ kesintide mi | Onay verilir, işlem **donmuş doğar** (`BLOCKCHAIN_DEGRADATION`), ödeme süresi ağ dönünce işler |

**Yaptırım dondurması yarışı nasıl kapanıyor:** `SanctionsViolationHandler` önce kullanıcının aktif işlemlerini bulup dondurur, sonra kaydeder. Arada bir sipariş dönüşseydi o işlem listede olmaz ve dondurulmadan kalırdı. Bu yüzden işleyici (**yapıldı, T194**) kendi veritabanı işlemini açar, açık bir işlemin içinden çağrılırsa hata verir ve aynı `MarketplaceAccount` satırını **işlemleri aramadan önce** kilitler. İki sıra kalır, ikisi de doğrudur:

- Önce dönüşüm biterse işleyici yeni işlemi görür ve dondurur.
- Önce yaptırım kaydı biterse dönüşüm işareti görür ve sipariş kapanır.

Dondurma getirmeyen işaretler ve askı (çoklu hesap, teslim etmeme) kilit almaz: 02 §14.0'a göre onaylanmış işlem zaten sürer, dolayısıyla dönüşümün işaretten bir an önce bitmesi hata değildir.

**Kesinti yarışı:** toplu dondurma, commit edilmemiş işlemi göremez. Bu yüzden dönüşüm commit'ten **sonra** bakım, ağ kesintisi ve yaptırım listesine bir kez daha bakar; gerekiyorsa dondurur ya da yaptırım işleyicisini çağırır. İkinci bakış, süreç o anda ölse de yapılsın diye `MarketplaceOrderConvertedEvent` tüketicisinde çalışır ve tekrarı zararsızdır.

**Olay anında kapatma:** `FraudFlagCreatedEvent` ve `AccountSuspendedEvent` tüketicisi, kişinin onay bekleyen siparişlerini kapatır. Yaptırım listesine yeni adres eklenince sabitlenmiş adresi eşleşen onay bekleyen siparişler de kapanır. Tüketicinin birkaç saniye gecikmesi güvenliği etkilemez: o arada gelen onay yukarıdaki denetime takılır. **Yapıldı (T194):** `RestrictedAccountOrderConsumer`. Kısıt, kilit altında yeniden okunur: arada kalkmışsa sipariş kapanmaz; kimin kısıtlı olduğu (`RestrictedParty`) o anda belli olur. Hatası olayın P2P'ye ait tüketicilerini durdurmaz; geride kalanı süre işi her turda arayıp kapatır.

**Listeye yeni adres eklenince işlemlere sabitlenmiş adresler (⚠ GÜVENLİK):** 02 §21.1, eşleşen adresin sahibinin bütün aktif işlemlerinin dondurulmasını ister. Kullanıcı adresini sonradan değiştirdiyse eski adres süren işlemde sabit kalır; yalnız profile bakan tarama onu görmez. **P2P'de yapıldı (T177):** `AdminSanctionsService.AddAsync` profildeki adreslerin (`UserWalletAddress`) yanında, bitmemiş işlemlerin `SellerPayoutAddress`, `BuyerRefundAddress` ve satıcının ağ seçenekleri (`TransactionNetworkOption.SellerPayoutAddress`) alanlarına da bakar. Adres kaydedildikten sonra tarama, istek iptal edilse de sonuna kadar sürer. Kullanıcılar ayrı ayrı işlenir: birinin hatası ötekileri durdurmaz, sonunda istek hata ile döner. Aynı istek yinelenince (adres zaten listede) tarama yeniden çalışır ve kalan kullanıcıyı tamamlar (07 §9.24). **Adres değiştirme ile yarış:** profil adresi kaydı kendi veritabanı işleminde yazılır ve commit'ten önce listeye bir kez daha bakılır; o arada listeye giren adres kaydedilmez (403 `SANCTIONS_MATCH`). Pazar yerinde tarama şöyledir (**yapıldı, T194**):

| Adım | Kural |
|---|---|
| Nereye bakılır | Yeni adresin ağındaki, bitmemiş pazar yeri işlemlerinin `SellerPayoutAddress` ve `BuyerRefundAddress` alanlarına, onay bekleyen siparişlerin aynı iki alanına ve **adres listeye girdikten sonra kapanmış** siparişlerin aynı iki alanına (kapanış nedeni sorulmaz) |
| Neden kapanmış siparişler | Sahibi işaretleyen adım yarıda kalsa da sipariş kapanır (aynı istek, süre işi, ret, vazgeçme). Yalnız bekleyenlere bakan ikinci istek sahibi bulamazdı. Ölçüt `ClosedAt` ile liste satırının oluştuğu andır (`ListedAt` daha geçse o): adres kaldırılıp yeniden eklenirse yeni satır açılır ve yalnız **son** eklemeden sonra kapananlar sayılır. Daha önce kapanmış sipariş kimseyi işaretletmez (T194) |
| Karşılaştırma | Ağ + adresin saklanan biçimi, harfi harfine; profil taramasıyla aynı |
| Eşleşen işlem | Adresin sahibi (ödeme adresinde satıcı, iade adresinde alıcı) `ISanctionsViolationHandler`'a verilir: hesabı işaretlenir, iki kanaldaki bütün aktif işlemleri dondurulur |
| Eşleşen sipariş | Bekliyorsa `ACCOUNT_RESTRICTED` ile kapanır; bekleyenin de kapanmışın da sahibi aynı işleyiciye verilir |
| Sonucu (T194) | Önce adresin sahipleri işleyiciye verilir, sonra siparişler kapanır; sahiplerden biri hata verse de siparişler kapanır. Kapanamayan sipariş varsa istek 500 döner ve yinelenince tamamlanır; 30 saniyelik süre işi de kapatır |
| İşaret zaten varsa | İşleyici ikinci işaret açmaz ama donmamış aktif işlemleri yine dondurur (T177). Toplu dondurma, işlemlerden biri o anda değişirse ya da kilitlenmeye (1205) kurban giderse en çok 5 kez yeniden denenir. Pazar yeri taraması aynı işleyiciyi kullanır |
| Yarış | Tarama, adres listeye yazıldıktan sonra çalışır. Okuma sırası: bekleyen siparişler → kapanmış siparişler → işlemler. Sipariş yalnız bu yönde ilerler; o sırada kapanan ya da işleme dönüşen sipariş sonraki okumada görülür, ikisinin arasında kaybolmaz (T194). Kapanış anı, kapanışın başında damgalandığı için liste anından **en çok 1 dakika önce** kapanmış sipariş de sayılır; kapanışı bundan uzun süren siparişin sahibi bu taramada bulunmaz, daha eski kapanış ise bilerek sayılmaz. Taramadan sonra dönüşen sipariş §12.6'nın ikinci bakışına takılır |

**Gönderim anında hedef adres denetimi (⚠ GÜVENLİK):** iptal edilmiş işlem aktif sayılmaz ve dondurulmaz, ama iadesi henüz gönderilmemiş olabilir. Bu yüzden imzaya gitmeden hemen önce satırın **hedef adresi** güncel yaptırım listesinde aranır.

| Konu | Kural |
|---|---|
| Hangi satırlar | `SELLER_PAYOUT` ve alıcının adresine giden **bütün** iade türleri (`DepositRefundDailyLimit.RefundTypes`: `BUYER_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `INCORRECT_AMOUNT_REFUND`, `LATE_PAYMENT_REFUND`). Pazar yerinde en olağan iade geç ödemenin iadesidir; yalnız `BUYER_REFUND`'a bakmak onu kaçırırdı. İki kanalda da çalışır; P2P tarafı T177 ile yapıldı (§3.3) |
| Nerede | Aday sorgusunda (hedefi listede olan satır seçilmez, partide yer tutmaz) ve satır kilitliyken, damgadan hemen önce bir kez daha |
| Eşleşirse | Satır gönderilmez, `PENDING` kalır, deneme hakkı harcanmaz. Yöneticiye para alarmı gider |
| Yönetici listesi | Satır, onaylı olsa da AD40'ta `DESTINATION_SANCTIONED` nedeniyle görünür (07 §13.9). Yönetici onayı bu denetimi geçersiz kılmaz |
| Nasıl biter | Adres listeden çıkarılınca (AD24) satır sonraki turda kendiliğinden aday olur ve gider. Çıkarılmazsa bekler. **Başka adrese yönlendirme yolu yoktur ve açılmaz** |
| Uzun bekleyen para | Ne kadar bekletileceği ve sonunda ne olacağı hukuk sorusudur; açılıştan önce sahibe sorulur (§12.13) |

Hiç oluşmamış ödeme kaydı için de aynıdır: satıcının sabitlenmiş ödeme adresi listedeyse o siparişe yer açılmaz (§12.10), para siparişin adresinde kalır.

P2P işlemlerindeki aynı açık T177 ile kapandı (backlog `SanctionsScanMissesPinnedAddresses`). Onay bekleyen siparişler de taranır ve kapatılır (T194). Tarama tek istektir; siparişleri `IRestrictedOrders`, işlemleri T177'nin sorgusu bulur. İşlem sorgusu kanala bakmadığı için onaylanmış pazar yeri işlemini de kapsar.

### 12.7 Kesinleşme Payı

Bugün P2P'de ödeme süresi dolunca `TimeoutExecutor` işlemi iptal eder. Pazar yeri işleminde iptal kararını yalnız `MarketplacePaymentGraceJob` verir.

**Tutulan iki an:** `PaymentDeadline` (ödeme hakkının sonu) ve `PaymentGraceEndsAt` (beklemenin sonu; dönüşümde `PaymentDeadline` + ağın payı).

**İptal için dördü birden gerekir:**

1. `PaymentGraceEndsAt` geçti; işlem dondurulmuş ya da tutulmuş değil.
2. Ağın servisi, bu adres için **okuyup backend'e teslim ettiği** son kesinleşmiş bloğun zamanını bildirdi ve bu zaman `PaymentDeadline`'dan sonra (sözleşme 08 §11.4).
3. Bu işlemde **bekleten ödeme satırı** yok (aşağıda).
4. `PaymentReceivedAt` boş (durum makinesinin koruma koşulu; aynı anda kesinleşen ödeme `RowVersion` ile yarışı kazanır).

| Durum | Sonuç |
|---|---|
| Servis cevap vermiyor ya da zaman geride | Bekler. Ek bekleme 60 dakikayı aşarsa yöneticiye kapasite alarmı (öneriyle kaydedildi — ⚠). Yöneticinin yapabilecekleri: servisi düzeltmek (iptal ya da kabul sonraki turda kendiliğinden olur) ya da siparişi bugünkü yönetici iptaliyle (AD19) kapatmak; o anda kesinleşmiş ya da sonradan gelen ödeme iade edilir |
| `BlockTime ≤ PaymentDeadline`, tutar yeterli | Sipariş sürer; fazlası 02 §4.4'e göre iade edilir |
| `BlockTime > PaymentDeadline` | Sipariş yaşamaz; ödeme gecikmiş ödeme olarak iade edilir. İşlem hâlâ `SELLER_CONFIRMED` olsa da böyledir |
| `BlockTime` gelmedi, tutar yeterli, ama satır `PaymentDeadline`'dan önce kaydedildi (`CreatedAt ≤ PaymentDeadline`) | Süresinde sayılır: platformun süre dolmadan gördüğü ödeme zincire de süre dolmadan girmiştir. Yönetici kararı gerekmez |
| `BlockTime` gelmedi, tutar yeterli, satır `PaymentDeadline`'dan sonra kaydedildi | Ödeme kendiliğinden kabul edilmez, iptal de edilmez; yöneticiye alarm. İki yönde de tahminle para kararı verilmez; kararı yönetici verir (aşağıda). Tutar yetersizse zamana bakılmaz, ödeme iade edilir |
| İşlem, ödeme süresi dolmadan donmuşken ödeme zincire girdi | Süresinde sayılır: saat duruyordu. `PaymentDeadline` dondurma çözülünce ileri taşındığı için, donmuşken bu alanla karşılaştırma yapılmaz; `TimeoutRemainingSeconds > 0` olmasına bakılır |
| Ödeme süresi dolmadan başlayan dondurma | Bugünkü kural: kalan süre çözülünce işler; `PaymentGraceEndsAt` aynı kadar kayar |
| Ödeme süresi dolduktan sonra başlayan dondurma ya da platform kesintisi | `PaymentDeadline` **değişmez**; yalnız `PaymentGraceEndsAt` dondurulan süre kadar ileri gider |
| Platform kesintisi sırasında süre doldu | Kesinti başladığında süre dolmamıştı: ödeme süresi kesinti kadar uzar (§12.2 satır 12) |

**Ödeme satırının sonucu (⚠ PARA).** İşlenen birim işlem değil, **ödeme satırıdır** (`BUYER_PAYMENT`). Kesinleşmiş her satır kalıcı bir sonuç alır (`PaymentOutcome`, 06 §9.4). Gerekçe: bugün sonuç, iade kaydının varlığından ve işlemin durumundan anlaşılıyor; eşik altı ödemede iade kaydı hiç açılmaz, ikinci ödeme ise işlem ilerleyince unutulurdu.

| Sonuç | Ne zaman | Para |
|---|---|---|
| `ACCEPTED` | Süresinde, tutarı yeterli, işlem ödeme bekliyor | Siparişin ödemesidir; fazlası `EXCESS_REFUND` ile iade edilir |
| `REFUND_QUEUED` | Tutar yetersiz, ödeme geç, sipariş zaten ödenmiş ya da bitmiş, ya da yönetici "iade et" dedi | O satırın iade kaydı açıldı |
| `REFUND_BLOCKED` | Aynı hâller, ama net iade **o anki ağ ücretiyle** en düşük eşiğin altında (02 §4.6) | Şimdilik iade edilmez, adreste kalır; yöneticiye **bir** alarm. Günde bir yeniden tartılır (aşağıda). Alıcı sipariş ekranında bunu görür (öneriyle kaydedildi — ⚠) |
| `AWAITING_DECISION` | Tutarı yeterli, zamanı bilinmiyor (`BlockTime` yok ve satır ödeme süresinden sonra kaydedildi), işlem ödeme bekliyor | Yönetici karar verene kadar adreste; bir alarm |

**Tek adım.** Webhook, tutmanın kalkması, yönetici kararı, iptal ve her `MarketplacePaymentGraceJob` turu aynı metodu çağırır:

| Konu | Kural |
|---|---|
| Hangi satır | `CONFIRMED` ve sonucu boş; ya da `AWAITING_DECISION` olup kararı verilmiş veya işlemi artık ödeme beklemeyen. İşlemin durumu ne olursa olsun seçilir; yalnız yönetici tutması (`IsOnHold`) sürerken seçilmez |
| Nasıl | İşlem satırı kilitliyken, her satır kendi veritabanı işleminde. Sonuç, iade kaydı ve durum geçişi birlikte commit edilir |
| Sıra | Eskiden yeniye: `COALESCE(BlockTime, CreatedAt)`, eşitlikte `Id`. İki tam ödemede hangisinin `ACCEPTED` olduğu yalnız buna bağlıdır |
| İade ücreti | Ağ ücreti tahmini (`ResolveRefundFeeAsync`, dış servise gider) işlem satırı kilitlenmeden **önce** alınır, kilit altında yalnız kullanılır. Kilit altında iade gerektiği görülür ama tahmin alınmamışsa satır sonuçsuz bırakılır, tahmin alınıp adım yeniden çalışır |
| Karar sırası | Önce tutar, sonra zaman (yukarıdaki tablo). İşlem ödemesini almışsa çoklu ödeme, bitmişse geç ödeme kuralı (02 §4.4) |
| Tutma sırasında | Hiçbir `BUYER_PAYMENT` satırına karar verilmez, fazlanın iadesi dahil bu satırlardan hiçbir iade açılmaz. **Yanlış token iadesi bugünkü gibi sürer:** `ValidateWrongTokenIncomingAsync` tutmaya bakmaz, gelen token siparişin ödemesi değildir. Tutma kalkınca `PaymentDeadline` ileri taşınmış olduğu için o sırada zincire giren ödeme süresinde sayılır |
| Tekrar | Sonucu olan satır bu adımda bir daha seçilmez, ikinci alarm doğurmaz; tek istisna `REFUND_BLOCKED`'ın günlük tartmasıdır (aşağıda). İade kaydı kaynak ödemesini taşır (`RefundSourcePaymentId`); aynı ödemeye aynı türde ikinci iade veritabanında durur |
| Yönetici iptali | Sonucu boş ya da karar bekleyen satırlar bu adımla geç ödeme gibi iade edilir. `ACCEPTED` satır `BUYER_REFUND` ile, gelen tutardan o satır için açılmış iadeler düşülerek iade edilir. Sonucu `REFUND_QUEUED` ya da `REFUND_BLOCKED` olan satırlara dokunulmaz; ikincisi günlük tartmada kalır |
| Kabul edilmiş ödeme satırı yoksa | İşlem `PAYMENT_RECEIVED` ama `ACCEPTED` satırı bulunmuyorsa paranın geldiğini gösteren kayıt yoktur. İade istenince: P2P'de bugünkü hesap (`TotalAmount` − ağ ücreti) sürer ve para alarmı verilir; pazar yerinde iade **açılmaz**, yöneticiye para alarmı gider (⚠ PARA; öneriyle kaydedildi — ⚠). P2P'de alarm `PaymentRefundToBuyerConsumer`'ın `IRefundBlockedAlertService`'iyle verilmez, tüketicinin kurucusu da değişmez: mevcut testler ödeme satırı kurmadan bu alarm listesinin boş kalmasını bekler (`PaymentRefundToBuyerConsumerTests`). Alarmı iade isteği olayının ikinci tüketicisi verir (`RefundWithoutAcceptedPaymentAdminNotificationConsumer`, T176); böylece iadeyi isteyen bütün yolları kapsar |

**Eşik altı ödemenin yeniden tartılması (⚠ PARA; yönetici kararı, öneriyle kaydedildi — ⚠).** Eşik sabit değildir, o anki ağ ücretine bağlıdır (`RefundDecisionService`): ücret düşünce aynı ödeme iade edilebilir hâle gelir. Bu yüzden `REFUND_BLOCKED` son söz değildir.

| Konu | Kural |
|---|---|
| Ne zaman | `MarketplacePaymentGraceJob`, son tartması (`RefundEvaluatedAt`, 06 §9.4) 24 saatten eski `REFUND_BLOCKED` satırları güncel ücretle yeniden tartar. İşlemin durumuna bakmaz, bitmiş işlemde de sürer; yalnız yönetici tutması sürerken seçmez |
| Nasıl | Ücret tahmini kilitten önce alınır. İşlem satırı kilitlenir, satırın hâlâ `REFUND_BLOCKED` olduğu yeniden okunur; iade artık mümkünse sonuç `REFUND_QUEUED` olur ve iade kaydı **aynı** veritabanı işleminde açılır. `RefundSourcePaymentId` tekilliği ikinci iadeyi durdurur |
| Mümkün değilse | Yalnız `RefundEvaluatedAt` yenilenir; alarm tekrarlanmaz |
| Değişmeyen | Tartma yalnız "iade gidebilir mi" sorusunu sorar: ödemeyi hiçbir zaman `ACCEPTED` yapmaz, siparişi canlandırmaz. Başka hiçbir sonuç değişmez. Açılan iade olağan iade yolundan geçer (günlük tavan, pay, hedef adres denetimi) |
| Kapsam dışı | İade adresi bulunamadığı için `REFUND_BLOCKED` olan satır (`RefundEvaluatedAt` boş) ve kabul edilmiş ödemenin eşik altında kalan fazlası. P2P: orada da `REFUND_BLOCKED` yazılır ama bugünkü davranış sürer (iade engellenir, alarm verilir); günlük tartma yalnız pazar yeri kanalını seçer ve `RefundEvaluatedAt` P2P'de boş kalır (öneriyle kaydedildi — ⚠) |
| Açık soru | Ücret hiç düşmezse para adreste kalır. Ne kadar süre kalacağı ve sonu sahibin kararıdır (§12.13) |

**Bekleten satır:** sonucu boş kesinleşmiş satır; `AWAITING_DECISION`; ya da tutarı yeterli, zamanı süresinde veya bilinmeyen, henüz kesinleşmemiş (`DETECTED`) satır. Sonucu iade olan satır iptali **durdurmaz**. `DETECTED` satır en çok `PaymentGraceEndsAt` + 60 dakika bekletir (öneriyle kaydedildi — ⚠): sonra yöneticiye para alarmı gider, öteki üç koşul sağlanınca sipariş ödenmemiş sayılıp `CANCELLED_TIMEOUT` olur. Ödeme sonradan kesinleşirse geç ödeme gibi iade edilir.

**Hâller (masa başı denemesi; test listesi buradan çıkar):**

| Hâl | Satırın sonucu ve para | Sipariş ve ilan |
|---|---|---|
| Tek tam ödeme, süresinde | `ACCEPTED`; teslim ve mutabakattan sonra satıcıya | Sürer; ilan ayrılmış kalır |
| İki tam ödeme | İlki `ACCEPTED`; ikincisi `REFUND_QUEUED`, tamamı iade | Sürer |
| Eksik, sonra tam | Eksik `REFUND_QUEUED` (küçükse `REFUND_BLOCKED`, günlük tartmada kalır); tam `ACCEPTED` | Sürer |
| Tam + fazla (tek transfer) | `ACCEPTED`; fazlası iade. Fazla eşik altındaysa adreste kalır, bir alarm | Sürer |
| Yalnız eksik ya da geç | `REFUND_QUEUED`, iade | Payın sonunda `CANCELLED_TIMEOUT`; ilan listeye döner |
| Yalnız eşik altı | `REFUND_BLOCKED`; adreste kalır, bir alarm. Ücret düşerse günlük tartmada `REFUND_QUEUED`, iade | Aynı: payın sonunda iptal, ilan döner. Sonradan açılan iade siparişi ve ilanı değiştirmez |
| Yalnız zamanı bilinmeyen tam | Süre dolmadan kaydedildiyse `ACCEPTED`. Sonra kaydedildiyse `AWAITING_DECISION`; "süresinde say" → `ACCEPTED`, "iade et" → `REFUND_QUEUED` | Karara kadar bekler; sonra sürer ya da iptal olur ve ilan döner |
| `BlockTimestampMs` 0 ya da negatif geldi | `BlockTime` NULL yazılır; bir üst satır gibi. 1970 tarihiyle kabul edilmez | Bir üst satır gibi |
| Zamanı bilinmeyen + ikinci tam | İkincisi `ACCEPTED`; ilki karar beklemeden çoklu ödeme gibi iade edilir. Karar önce "süresinde say" ise ilki `ACCEPTED`, ikincisi iade | Sürer |
| Bunlardan biri tutma sırasında | Tutma boyunca sonuç yok, para adreste. Tutma kalkınca satırlar sırayla yukarıdaki gibi. Yanlış token iadesi tutmayı beklemez | Tutma kalkana kadar bekler |
| Yönetici iptali | Sonuçsuz ve karar bekleyen satırlar tek tek, `ACCEPTED` satır kalan tutarıyla iade; iade edilmiş satır ikinci kez iade edilmez | `CANCELLED_ADMIN`; ilan dönmez (02 §24.4) |
| Hiç kesinleşmeyen (`DETECTED`) | Sonuç yok; üst sürede alarm. Sonradan kesinleşirse iade | İptal, ilan döner |
| İşin iki kez çalışması | Sonuç dolu: seçilmez. Aynı anda çalışan ikinci tur işlem kilidini bekler ve sonucu dolu görür. Günlük tartmada da öyle: ikinci tur `REFUND_QUEUED` görür ve bırakır | Değişmez |

**P2P'de bugün (T176, ⚠ PARA).** Yukarıdaki adım P2P'de çalışır; zamana bakan kısımlar (`AWAITING_DECISION`, günlük tartma, `MarketplacePaymentGraceJob`) pazar yeriyle gelir. `BlockTime` T181'den beri P2P satırına da yazılır ama P2P kararı ona **bakmaz**: alan boş, süresinde, geç ya da ters sırada olsa da sonuç aynıdır (test: `P2P_Decision_Is_The_Same_Whatever_The_Block_Time`). Eskiden tutma sırasında kesinleşen ödeme hiç işlenmiyor, süre dolunca işlem iadesiz iptal oluyordu.

| Konu | P2P'deki hâli |
|---|---|
| Adım | `PaymentOutcomeProcessor`. Çağıranlar: ödeme ve geç ödeme webhook'u, tutmanın kalkması, tutmadan iptal, yönetici iptali, `TimeoutExecutor`, `DeadlineScannerJob`'un her turu |
| Kesinleşme ve karar | İki ayrı commit'tir: önce satır `CONFIRMED` yazılır, sonra adım çalışır; böylece ücret tahmini hiçbir kilit altında alınmaz. Arada süreç ölürse satır sonuçsuz kalır; webhook'un yinelenmesi ya da taramanın sonraki turu tamamlar |
| Sıra | `CreatedAt`, eşitlikte `Id`; `BlockTime` sırayı değiştirmez |
| Ödeme süresi dolunca | Önce sonuçsuz satırlara karar verilir. Karar verilemeyen satır varken işlem "ödenmedi" diye iptal edilmez, sonraki turda yeniden denenir |
| Bitmiş işleme gelen ödeme | Bitmiş bütün durumlarda (`COMPLETED`, `CANCELLED_*`, `REFUNDED`) `LATE_PAYMENT_REFUND` açılır; yalnız yeni gelen para döner. T172t'nin "ödeme ve iade birlikte gidemez" kuralı bu türe bakmaz: satıcıya giden ödeme bu iadeyi durdurmaz |
| Karar verilemeyen ödeme | Depozit adresi kaydı yoksa ya da ücret çözücü hata verirse satır sonuçsuz kalır ve her turda yeniden denenir. Başarısız her tur satırın `RetryCount`'unu artırır; 10. başarısız tur (30 sn'lik taramayla yaklaşık 5 dk) yöneticiye **bir kez** para alarmı verir (`PaymentUndecided`, `IRefundBlockedAlertService` yoluyla) ve sayaç orada durur. Geçici hata (ör. kilitlenme) alarm doğurmaz, tutma sırasında sayılmaz. Zaman aşımı başarısız turdur; yalnız çağıranın kendi iptali sayılmaz. **Her turda hata veren ödeme aynı işlemin sonraki ödemelerini de bekletir** (sıra eskiden yeniye): alarm yalnız eskisini söyler, yönetici o işlemin bütün ödemelerine bakmalıdır. Hatasız ama karar verilemeyen ödeme (depozit adresi kaydı yok) atlanır, sonrakiler işlenir |
| İptal cevabı | `paymentRefunded: true`, kabul edilmiş ödemenin iadesinin **istendiğini** ya da iptalle birlikte sonuçsuz bir ödemenin iadesinin açıldığını söyler. İstenen iadenin tutarını iade tüketicisi sonradan tartar: ağ ücreti düşünce eşiğin altında kalırsa iade açılmaz, para depozitte kalır ve yönetici alarm alır; cevap yine `true`'dur. `false`: iade istenmedi ve açılmadı (ödeme yok, ödemeye karar verilemedi, sonuçsuz ödeme eşik altında kaldı, alıcının iade adresi yok ya da kaynağı bilinmeyen eski iade durdurdu). İptalin denetim kaydındaki `PaymentRefunded` da yalnız kabul edilmiş ödemenin iadesinin istendiğini söyler; `HadUndecidedPayment`, sonuçsuz ödeme olduğunu (07 §9.20) |
| Kilit sırası | `Transactions`, sonra `BlockchainTransactions`. Depozit adresi kilitten **önce** okunur: süre dolması ve iptal önce adresi, sonra işlemi yazar. Adım yine de kilitlenmede (1205) kurban seçilirse hiçbir şey yazılmamıştır, en çok 3 kez yeniden dener |
| Eşzamanlı yönetici işlemi | Tutmayı kaldıran ya da iptal eden yönetici işlemi, o sırada ödemeye karar verildiyse 409 `TRANSACTION_CHANGED_CONCURRENTLY` alır; hiçbir şey yazılmaz |
| Kaynağı bilinmeyen eski iade | Geçişin tek ödemeye bağlayamadığı iade (06 §3.8) olan işlemde ne bu adım ne iptal iadesi yeni iade açar; satır `REFUND_BLOCKED` olur, yönetici `RefundSourceUnknown` nedeniyle uyarılır |
| Sonucu yazılmamış kabul | İşlem ödemesini almış, `ACCEPTED` satırı yok ve satır `PaymentReceivedAt`'ten önce kesinleşmiş son tam ödemeyse `ACCEPTED` yazılır, para hareket etmez. Geçişten sonra eski sürüm bir ödeme kabul ettiyse oluşur; ikinci ödeme sanılıp iade edilmez |

**`BlockTime`'ı olmayan ödeme (⚠ PARA; öneriyle kaydedildi — ⚠):** yönetici zincir gezgininden bloğun zamanına bakar ve karar verir (07 §13.8 AD65). Karar `BlockchainTransaction.PaymentTimingDecision`'a (06 §9.4) ve gerekçesiyle denetim kaydına (`MARKETPLACE_PAYMENT_TIMING_DECIDED`) yazılır; parayı yukarıdaki tek adım hareket ettirir.

| Karar | Sonuç |
|---|---|
| "Süresinde say" | Ödeme `BlockTime ≤ PaymentDeadline` gibi işlenir; tutar yeterliyse sipariş sürer |
| "İade et" | Ödeme gecikmiş ödeme gibi iade edilir; sipariş kesinleşme payının kuralıyla iptal olur |

### 12.8 İşler ve Zamanlayıcılar

Bütün işler Hangfire üzerinde çalışır ve durumunu veritabanından okur; 30 saniyelik olanlar bugünkü `DeadlineScannerJob` gibi kendini yeniden planlar, diğerleri yinelenen iştir. Sipariş başına ayrı zamanlanmış iş açılmaz; böylece yeniden başlatma, dondurma ve süre kayması ayrıca ele alınmaz.

**`MarketplaceOrderDeadlineJob` (T194):** sıklığı P2P tarayıcısının ayarıdır (`DeadlineScannerIntervalSeconds`), zinciri 09 §13.4'ün kurallarına uyar. Her turda sırayla: kısıtlı tarafı olan siparişleri kapatır; kaçmış bir durdurmayı ya da durdurmanın sonunu uygular; süresi dolanları, önce dolan önce olmak üzere kapatır (bir yokluk, ilk dolan siparişin alıcısıyla sayılır); hatırlatır. Pazar yeri kapalıysa yalnız bekleyenleri `MARKETPLACE_CLOSED` ile kapatır. Her sipariş kendi işlemindedir; birinin hatası ötekileri durdurmaz.

- **Saatin durması:** yalnız platform bakımı ve Steam kesintisi durdurur; tek ağın kesintisi durdurmaz, çünkü onay ağa bağlı değildir (§12.6). İlk durdurma geçerlidir ve yalnız onun bitişi çözer; ikinci neden sürüyorsa sipariş ona geçer. Kalan süre saklanır, dönünce `ApprovalDeadline` ileri alınır. Backend'in kendi kapalı kaldığı süre de geri verilir. Sıra: önce P2P'nin telafisi ve heartbeat yazılır, sonra siparişlerin süresi uzar. P2P'nin telafisi hata verirse hata yukarı çıkar ve siparişlerin süresi yalnız borç yazılır; heartbeat eski kaldığı için hemen yeniden başlayan süreç kesintiyi baştan ölçer, süre iki kez verilmez. Heartbeat satırı hiç okunamazsa kesintinin uzunluğu bilinmez, borç da yazılamaz. Geri verilemeyen süre (veritabanı hatası) da **borç** olarak bellekte tutulur ve süre işinin her turunda yeniden denenir; ödenene kadar süre dolması hiçbir siparişi kapatmaz ve hatırlatma gitmez, geç kalan ret ve vazgeçme de süresi dolmuş sayılmaz (T194). Süreç borç ödenmeden yeniden ölürse o kesinti unutulur (P2P'deki eşi: backlog `FailedRecoveryPassIsForgotten`).
- **Bakım düğmesi:** yönetici bakımı açıp kapatınca siparişlerin saati, P2P'nin veritabanı işlemi bittikten sonra kendi adımında durur ya da yürür; kilitlenmede yinelenir, tükenirse süre işi sonraki turda düzeltir. Yönetici isteği bu adım yüzünden hata almaz (T194).
- **Kaçan durdurma:** durdurma ve çözme anında verilen komut siparişe ulaşmadıysa iş, bakım ayarına ve Steam yoklamasının son sonucuna bakıp düzeltir. Yeniden başlatmadan sonra ilk yoklamaya kadar, ayrıca başarısız yoklamalar eşiğe varana kadar Steam "bilinmiyor"dur; o sırada durmuş saat yürütülmez. Bakım bu sırada biterse de saat bekler: Steam "iyi" bilinince yürür, "kesinti" bilinince `STEAM_OUTAGE` ile durmaya devam eder. Bekleme sınırlıdır: Steam kesintisiz **10 dakikadır** bilinmiyorsa (yoklama kapalı ya da yapılandırılmamış olabilir) bakımın bitişi saati yürütür; süre bakımın bitişinden değil, Steam'in bilinmez olduğu andan sayılır ve bellektedir (`SteamSight`; öneriyle kaydedildi — ⚠). Bu düzeltme yalnız siparişlerdedir, P2P işlemlerinde yoktur (backlog `RestartDuringSteamOutageLeavesClocksStopped`).
- **Hatırlatma** saklanan süreye değil ayara göre hesaplanır: durdurma bitişi ileri aldığı için "yarısı" sorusunda siparişin kendi aralığı ile ayarın küçüğü kullanılır.

**"Süre doluyor" uyarıları (02 §24.5):** P2P'de ödeme uyarısını işlem başına kurulan zamanlanmış iş atar (§4.4); onu kuran `TransactionReadinessService`'ten pazar yeri siparişi geçmez. Pazar yerinde bu uyarıyı `MarketplacePaymentGraceJob` atar: kalan süre `PaymentTimeoutMinutes` × (1 − `timeout_warning_ratio`) altına inmiş, dondurulmamış ve `TimeoutWarningSentAt`'i boş işlem için aynı `WarningDispatcher`'ı çağırır; damga ikinci uyarıyı önler. Gönderim uyarısı bugün de veritabanından okuyarak çalışır (`DeadlineScannerJob`) ve iki kanala bakar.

| İş | Sıklık | Ne yapar | Tekrar çalışınca |
|---|---|---|---|
| `MarketplaceOrderDeadlineJob` | 30 sn | Onay süresinin yarısında hatırlatır; süresi dolanı kapatır (**yapıldı, T194**; aşağıda) | Hatırlatma damgası ve koşullu güncelleme: ikinci kez etkisi yok |
| `MarketplacePaymentGraceJob` | 30 sn | §12.7: önce sonucu olmayan ödeme satırlarını işler, sonra ödeme uyarısını atar, sonra iptal koşullarına bakar. Eşik altı kaldığı için iade edilmemiş satırları günde bir yeniden tartar | Sonuç, uyarı damgası, tartma zamanı ve durum koşulludur; işlenmiş satırı, uyarılmış ya da iptal olmuş işlemi seçmez |
| `MarketplaceListingLifetimeJob` | 1 saat | 3 gün kalanlara satıcı başına **tek** bildirim; süresi dolanı `CLOSED / EXPIRED` yapar (**yapıldı, T191**; aşağıda) | Bildirim damgası; süresi dolan ilan iş çalışmadan da görünmez, çünkü sorgu `ExpiresAt`'e bakar |
| `MarketplaceCapacityJob` | 1 dk | Ağ başına ödenmemiş toplamı ve TRON tavanını hesaplar, ağı kapatır ya da açar, alarm üretir (§12.10) | Her turda baştan hesaplanır; durum değişmediyse yazmaz |
| `MarketplacePayoutReleaseJob` | 1 dk | Sırası gelen, yönetici onayı gerekmeyen ya da onaylanmış ödemeye yer açar; gönderilemez hâle gelenin yerini geri alır (§12.10) | `PayoutReleasedAt` bir kez yazılır; ağ kilidi iki turun aynı yeri vermesini önler |
| `MarketplacePriceCheckJob` | 10 sn; satıcı yeni bir ürüne bakınca hemen | Fiyatı eski ya da eksik ürünün Steam fiyatını alır (**yapıldı, T188**; 08 §11.9). Tur, son 60 saniyenin boş bıraktığı kadar istek gönderir; dakikadaki 10 hakkın 3'ü satıcının baktığı ürüne ayrılmıştır; ardından denetlenmemiş ilanları denetler (**yapıldı, T192**; aşağıda) | Denetlenen fiyat ilana yazılır; aynı fiyat iki kez incelemeye düşmez |
| `MarketplaceInventoryScanJob` | 5 dk | En uzun süredir okunmamış satıcının envanterini okur (§12.9) | Sıra `InventoryReadAt`'ten gelir; kaçan tur kaybolmaz |
| `MarketplaceDeliveryPollingJob`, `MarketplaceSettlementJob` | 1 dk | Pazar yeri siparişlerinin teslim taraması (süresi dolanın son kontrolü dahil) ve mutabakatı; dakikalık okuma bütçesi §12.9 | P2P işlerinin aynı sınıfları; aynı damgalar |
| `MarketplaceOutcomeReconcileJob` | 5 dk | Sonuçlanmış işlemi olup ilanı hâlâ `RESERVED` duranları tamamlar | Olay kaybolduysa düzeltir; işlem yoksa boş döner |
| `MarketplaceSellerMetricsJob` | Her gece | Son 90 günün iki ölçüsünü ve satıcının tamamlanan satış sayısını (`CompletedSaleCount`, iki kanal, bütün geçmiş) yeniden hesaplar | Baştan hesaplar, eklemez |
| `MarketplaceRetentionJob` | Her gece | 06 §9.11 | Silinecek satır yoksa boş döner |

**İlan ömrü işi (T191):**

- Bir tur, satıcının pencereye girmiş ve henüz haber verilmemiş ilanlarını tek olayda toplar; damga ile olay aynı veritabanı işlemindedir, yarıda ölen tur ikisini de yazmamıştır. Olaydaki sayı, o an 3 gün içinde bitecek bütün ilanlardır. Farklı saatlerde pencereye giren ilanlar ayrı turda, ayrı bildirimle söylenir (öneriyle kaydedildi — ⚠).
- Siparişi süren (`RESERVED`) ilana dokunmaz; sonunu sipariş belirler.
- Pazar yeri kapalıyken süresi dolanlar yine kapanır, bildirim gitmez: o sırada uzatılamaz. Askıdaki ya da kapatılmış hesaba da gitmez. İkisinde de damga yazılmaz; engel kalkınca, süre dolmadıysa bildirim gider (öneriyle kaydedildi — ⚠).
- 200'lük parçalarla ilerler. Bir kaydın hatası ötekileri durdurmaz; art arda beş hatada tur biter. Sonraki tur kaldığı yerden değil, baştan başlar (backlog `LifetimeJobStartsOverAfterErrors` ⚪).

**İşlem bitince ilan ne olur:** `TransactionCancelledEvent`, `TransactionTimedOutEvent`, `TransactionStatusChangedEvent` ve `PayoutCompletedEvent` tüketicisi, pazar yeri işlemiyse ilanı ve sayaçları günceller. Satıcının tamamlanan satış sayısı iki kanalı sayar: P2P işlemi tamamlanınca da bir kez artar (06 §9.3.1). P2P koduna çağrı eklenmez; olaylar zaten yayınlanıyor. İşleyici ile `MarketplaceOutcomeReconcileJob` aynı metodu çağırır.

**Kendiliğinden biten gizlenme** (satış yasağı, sipariş sınırı, ağ, adres bekleme süresi, hesap koşulu, açma-kapama) bir iş gerektirmez: sorgu o anki değere bakar. Yalnız cevapsızlık ve gizli envanter, satıcı açana kadar duran damgalardır.

**Geç gelen fiyatın denetimi (T192; `ListingPriceCheck`, fiyat işinin turunun sonunda; iki anahtar da açıkken).** Steam'e istek atmaz, okunmuş ve 48 saatten genç fiyatı kullanır; fiyat okumasının hızına ve sırasına dokunmaz.

- **Kim denetlenir:** satıştaki (süresi dolmamış) ya da siparişi süren ilan; `PriceCheckedPrice`'ı boş ya da fiyatından farklı, bekleyen incelemesi ve `PendingCloseReason`'ı yok. Turda en çok 100 ilan (öneriyle kaydedildi — ⚠), en eski yayın önce.
- **Nasıl yazılır:** her ilan kendi veritabanı işleminde, satıcının hesap kilidi altında baştan okunur. Bu arada kapanan, kaldırılan, süresi dolan ya da fiyatı değişen ilana eski sonuç yazılmaz; koşul `UPDATE`'in içindedir. Eşik aşıldıysa inceleme açılır, aşılmadıysa `PriceCheckedPrice` yazılır.
- **Hata:** bir ilanın hatası ne turu ne fiyat işini durdurur. O satıcının kalan ilanları o turda atlanır, yerlerine öteki satıcıların ilanları alınır. Hesap satırı alınamadıysa **satıcı** bütün ilanlarıyla, hata ilanın kendisindeyse yalnız o ilan 5 dakika kenara konur (süreç belleğinde). Art arda 3 hatada tur biter (öneriyle kaydedildi — ⚠).
- **Süre:** denetim turu 10 saniyeyle sınırlıdır; sınır dolunca yeni ilana başlanmaz, kalanlar sonraki turadır. Hesap satırı en çok 2, öteki sorgular en çok 5 saniye bekler (öneriyle kaydedildi — ⚠).
- **Log:** yalnız ürün numarası ve hatanın türü yazılır.

### 12.9 Steam Okumaları

Bugün iki ayrı kuyruk vardır (sidecar, 08 §2.6): **anonim envanter** (satıcının envanteri) ve **platform hesabı** (alıcının envanteri ve iz). T185'ten beri ikisinde de öncelik sınıfları vardır (yalnız Steam servisi; 08 §11.2, §11.3); sınıf taşıyan ilk çağrı T186'nın okuma katmanıdır, teslim ve mutabakat okumaları T205 ile gelir. **İkinci okuma hesabı kuruluysa** (T187, yalnız Steam servisi) üçüncü bir kuyruk vardır: satın alma, onay, yayın ve arka planın envanter okumaları oradan gider ve anonim kuyrukta yer tutmaz; hesap okuyamazsa girişsiz yola dönülür (08 §11.2). Aşağıdaki sınırlar anonim kuyruğundur.

| Konu | Karar |
|---|---|
| Öncelik | Her istek bir sınıf taşır. Sıra: `P2P` → `MARKET_VERIFY` (teslim, mutabakat) → `MARKET_APPROVE` → `MARKET_BUY` → `MARKET_PUBLISH` → `MARKET_BACKGROUND`. Sınıf verilmeyen istek `P2P` sayılır; var olan çağrılar değişmeden en üstte kalır |
| Pazar yeri üst sınırı | Pazar yeri sınıflarının **toplamı** 60 saniyede `marketplace.steam_inventory_reads_per_minute` (4) okumadır. Bir pazar yeri okuması ayrıca ancak son 60 saniyedeki **bütün** okumalar 10'un altındaysa ve P2P kuyruğu boşsa başlar. Sınır kuyruğun içindedir, çünkü bütün istekleri gören tek yer orasıdır. Değerin ölçümü 08 §11.2 |
| Yer işleme ayrılır | Okumalar başlamadan yerleri ayrılır; yer yoksa kullanıcı hemen "yoğun, az sonra dene" alır (`MARKET_BUSY`), kuyrukta bekletilmez. Alıcının takas denetimi **kısmen** ayrılabilir: kaç örneğe yer varsa o kadarı okunur ve saklanır, eksik kaldıysa cevap yine "yoğun"dur, sonraki deneme kaldığı yerden sürer. Örnekler tam, yalnız satıcının envanterine yer yoksa envanter "geçici olarak okunamadı" sayılır ve sipariş açılır (08 §11.2). 4 yerin 1'i yalnız satıcı onayınındır; yayın, envanter yenileme, teslim taraması ve arka plan birlikte en çok 1 yer kullanır; satın almaya en az 2 yer kalır (öneriyle kaydedildi — ⚠) |
| Kişi başına | Bir kullanıcı 10 dakikada en çok 6 pazar yeri okuması başlatabilir, bunun en çok 3'ü yayın ve envanter yenilemeye gider (ortak tavan aynı sürede 40, yayının payı 3–10'dur; yayında art arda işlem yapan tek satıcı payın alt ucunu doldurabilir); satıcının kendi siparişini onaylaması sayılmaz, aynı siparişte denemeler arası en az 60 saniyedir (öneriyle kaydedildi — ⚠) |
| P2P gelince | P2P'nin dakikada 10 okuma hakkı yalnız P2P okumalarını sayar; pazar yeri yüzünden **beklemez**. Bedeli: P2P, pazar yerinin okumalarından hemen sonra yoğunlaşırsa iki kanalın toplamı 60 saniyede kısa süre 10'u aşabilir (en çok 14; çok sayfalı envanter okunduysa 20; P2P tarafı istek değil iş sayar, 08 §11.2) ve Steam'in engel koyma riski biraz artar (02 §24.1 istisna 12) |
| Süre sınırı | Yeri ayrılmış işlemin Steam okumaları toplam 20 saniyede biter; aşan okuma "Steam geçici olarak cevap vermiyor" sayılır (öneriyle kaydedildi — ⚠; bütün süreler 08 §11.2). 02 §24.7 tablosu işler: satın almada satıcının envanteri okunamazsa sipariş açılır, alıcının takas denetimi okunamazsa **açılmaz**; onayda onay verilmez, yayında ilan yayınlanmaz |
| Önbellek | "Satın al" ve onay önbelleği atlar. Satışa koyma ve yeniden açma, satıcının en çok 5 dakikalık son pazar yeri okumasını kullanır; yoksa bir kez okur. Gerekçe: satın alma ve onay zaten taze okur; aynı envanteri S27'de ve yayında iki kez okumak yayın payını yarıya indirirdi. Her sonuç pazar yerinin kendi kaydına yazılır (backend, T186); Steam servisinin P2P önbelleğine yazılmaz (T185) |
| Satıcının takas denetimi (T190) | Satışa koyma, yeniden açma ve S27, satıcının Steam takas engeline P2P'nin denetimiyle bakar (02 §9.1a). Temiz sonuç 24 saat, "takas edemez" sonucu 10 dakika `MarketplaceAccount`'ta saklanır; yayın koşulu da onu okur. "Okunamadı" saklanmaz: yayın 503 `STEAM_UNAVAILABLE` ile durur, önceki sonuç silinmez (öneriyle kaydedildi — ⚠). Üç örnek P2P kuyruğunun hakkındandır, kişisel sınıra yazılmaz. **"24 saatte bir" yalnız temiz sonuçta geçerlidir** (öneriyle kaydedildi — ⚠): "takas edemez" 10 dakika sonra, "okunamadı" ise her istekte yeniden sorulur; Steam cevap vermezken bir satıcı, istek sınırı içinde dakikada en çok 10 kez P2P'nin payından okuma başlatabilir (backlog `TradeCheckRepeatsWhileSteamIsDown`). Temiz sonuç en çok **48 saat** kullanılabilir (öneriyle kaydedildi — ⚠): Steam servisi kendi 24 saatlik kaydından "temiz" diyebilir, backend o cevabı yeni sorulmuş gibi 24 saat daha saklar |
| Engel (429) | Arka plan taraması o an durur ve kuyruğun engel penceresi + 10 dakika boyunca başlamaz (öneriyle kaydedildi — ⚠). Etkileşimli okuma hemen "cevap vermiyor" döner. Engel hem envanter hem takas kısıtı ucunda ayrıca bildirilir (08 §11.3). P2P'nin bugünkü davranışı aynı kalır |
| Tek okuma | Bir okuma satıcının bütün ilanlarını yeniler: olmayan eşyanın ilanı `ITEM_NOT_FOUND` ile kapanır (yalnız **tam** listede; aşağıda "Eksik olabilen liste"), envanter gizliyse satıcının ilanları gizlenir |
| Arka plan hızı | Saatte en çok 12 satıcı (`marketplace.background_inventory_reads_per_hour`; öneriyle kaydedildi — ⚠, değer 08 §11.2'deki ölçümle kesinleşir). 100 satıcıda bir tur yaklaşık 8 saat sürer (hesap) |
| Alıcının takas denetimi | Üç ayrı Steam örneği ister. Okunan her örnek 10 dakika saklanır (öneriyle kaydedildi — ⚠): yarıda kalan denetim yeniden denemede kaldığı yerden sürer. Başka bir çağrının okumasına katılan cevap (`joined: true`) örnek sayılmaz (08 §11.2). Temiz sonuç bugünkü gibi 24 saat, "takas edemez" sonucu 10 dakika saklanır (öneriyle kaydedildi — ⚠); "okunamadı" sonucu saklanmaz. Örnekler ve "takas edemez" sonucu yalnız pazar yerinindir: P2P onları okumaz, bugünkü gibi yeniden sorar |
| Aynı istek iki kez | Aynı istek kimliğiyle süren "Satın al" varken ikinci okuma başlamaz (07 MK19). Aynı hesabın süren pazar yeri okuması varsa ikinci istek onun sonucunu alır |

**Kodda netleşenler (T186; `Skinora.Marketplace`, `IMarketplaceSteamReads`; çağıranlar: T190 satışa koyma, S27 ve yeniden açma; T191 gizlenen ilanları yeniden görünür yapma (MK18); T193 satın alma; kalanlar T195–T197'de gelir):**

| Konu | Davranış |
|---|---|
| Dört kullanım | Satışa koyma (`MARKET_PUBLISH`), satın alma (`MARKET_BUY`), onay (`MARKET_APPROVE`), arka plan (`MARKET_BACKGROUND`). Cevap ya bir **ret** (kapalı, yoğun, kişisel sınır) ya da sonuçtur |
| Kilit yok | Katman açık bir veritabanı işlemi içinde çağrılırsa hata verir: okuma saniyeler sürer, kilit tutmaz. Pazar yeri kapalıysa Steam servisine istek çıkmaz |
| Kişisel sınır | Yer ayrılmadan önce eksik örnek sayısı + 1 okuma yazılır; kalan hak daha azsa **kalan kadarı** yazılır ve servisten en çok o kadar okuma istenir (`maxReads`), önce örnekler. Örnekler tamam, envantere hak kalmadıysa sipariş envantersiz açılır; örnekler hak yüzünden eksik kaldıysa okunanlar saklanır, cevap 429'dur. Yer verilmeyen ve hiç başlamayan okumalar geri verilir. Takas denetimi okunamama ya da engel yüzünden yarıda durursa hiç başlamadığı kesin olan örnekler de geri verilir; okunanlar ve hata veren okuma sayılı kalır. Servisin cevabı kaç örnek okunduğunu söylemiyorsa (zaman aşımı, tanınmayan cevap) hepsi sayılı kalır (öneriyle kaydedildi — ⚠). "Takas edemez" kaydı olan alıcıda Steam'e de sınıra da dokunulmaz (öneriyle kaydedildi — ⚠) |
| İptal edilen istek | İstemci ilk okuma başlamadan koparsa yazılan okumaların hepsi geri verilir. Okuma Steam servisine gönderildiyse geri verilmez, sayfayı yenileyerek sınır aşılamaz; servis kaç örneğin başladığını kopan isteğe bildiremediği için başlamamış örnekler de sayılı kalır (öneriyle kaydedildi — ⚠) |
| Sayaç kısa süre fazla gösterebilir | İki hâl; ikisi de yalnız fazla sayar, sınırı gevşetmez (öneriyle kaydedildi — ⚠). (1) Aynı alıcının eşzamanlı satın almaları önce en çok sayıda okumayı yazar, gereksiz olanlar yer ayrılınca geri verilir; o arada gelen istek, hak aslında varken "sınır doldu" ve 10 dakikaya varan bekleme alabilir. Hemen sonraki deneme geçer. (2) Redis 250 ms'den geç cevap verirse istek sayılmamış gibi ilerler, Redis yazmayı sonra yine de işler; bu fazlalık geri verilmez, 10 dakikada kendiliğinden düşer |
| Alıcının 24 saatlik temiz sonucu | Yalnız pazar yerinin kendi üç örneğinden sonra yazılır. Alıcıyı Steam servisi temiz biliyorsa (ör. P2P denetiminden geçti) servis yer ayırırken örneğe yer tutmaz ve kaydın kalan süresini bildirir: satın alma da onay da **1 okuma**dır, envanter okunur. Bu bilgi yalnız o istekte ve kaydın kalan süresi içinde geçerlidir; süre okuma sürerken dolarsa alıcı temiz sayılmaz, cevap "yoğun, 5 saniye sonra dene"dir. Backend onu yeniden yazmaz, 24 saat uzamaz. Bedeli: kayıt okunduktan sonra elle silinirse o istek yine de temiz sayar (öneriyle kaydedildi — ⚠ PARA) |
| Kesin sonuç | Yalnız eksiksiz liste, gizli ve "envanteri yok" cevabı kesindir. 429, 5xx, zaman aşımı, bozuk ya da eksik gövde ve **toplam sayısı olmayan 200** "okunamadı"dır: hiçbir ilan kapanmaz, gizlenmez, sonuç saklanmaz. P2P toplamsız 200'ü bugünkü gibi kabul eder. Tek ara hâl aşağıdaki satırdadır |
| Eksik olabilen liste (⚠ PARA) | Steam bazı envanterlerde gönderdiğinden çok eşya bildirir (ölçüm: 269 bildirip 267 gönderdi). Bütün sayfalar okunduysa, Steam başka sayfa olmadığını söylediyse ve fark bildirilen toplamın onda birini aşmıyorsa liste **okundu, ama eksik olabilir** sayılır (`SellerInventory.IsComplete = false`; öneriyle kaydedildi — ⚠; eşik ve gerekçesi 08 §11.2). Listede **görülen** eşya vardır: satışa konabilir, satın alma ve onayda "yerinde" sayılır. **Görülmeyen** eşya için sonuç çıkmaz: `Find` "okunamadı" döner, ilanı kapanmaz, incelemesi geri çekilmez. Kapatma ancak tam listeyle olur. `InventoryReadAt` ilerler, tarama sıradaki satıcıya geçer. 5 dakikalık kayıt aynı bilgiyi taşır (`v2`). Bedeli: listesi hep eksik gelen satıcının artık elinde olmayan eşyasının ilanı okumayla kapanmaz; satın alınırsa satıcının onayında "okunamadı" görülür ve onay verilmez. Süre dolunca ilan 02 §24.4'e göre listeye döner ve sıradaki alıcı aynı sonucu alır; ilan ömrü dolana ya da satıcı kaldırana kadar sürer (para istenmez). **Öneri — ⚠ (kodda yok):** onay "görülmedi" yüzünden düşerse ilan listeye dönmez, satıcı yeniden açana kadar kapalı kalır (backlog `UnseenItemListingLoops`, T195'ten önce). Bir eşya iki kez gelirse liste tam sayılmaz (08 §11.2). P2P'nin okuması ve teslim kuralı değişmedi: orada böyle liste "okunamadı"dır |
| Tek okumanın ilanlara etkisi | Satıcının kilidi (§12.5) altında, kendi kısa işleminde. Satışta ve incelemede olup listede bulunmayan ilan kapanır, incelemesi geri çekilir; `RESERVED` ilana dokunulmaz, eşyası alıcıya geçmiş olabilir. Gizli envanter ilk görüldüğünde dönem açılır (`InventoryPrivateSince`, `InventoryPrivatePeriodId`; kapanmamış ilanı olan satıcıda); sonraki başarılı okuma damgayı **silmez**, satıcı yeniden açar (02 §24.2). "Envanteri yok" (Steam 401) P2P'deki gibi eşya hakkında bir şey kanıtlamaz: ilan kapanmaz (öneriyle kaydedildi — ⚠) |
| Geç gelen eski okuma | `InventoryReadAt` okumanın **başladığı** andır ve yalnız ileri gider; daha eski başlamış okuma ilanlara uygulanmaz, saklanmaz. Redis'e yazarken de okumanın başladığı an karşılaştırılır: eski liste yenisini ezemez, "gizli" sonucundan sonra geri gelemez |
| Redis | Kapalı, yavaş (çağrı başına en çok 250 ms) ya da bozuk değerde "bilinmiyor" sayılır: okumalar canlı sürer, kişisel sınır işlemez. Üç örnek şartı ve yer ayırma aynen kalır |

**Teslim ve mutabakat:** var olan iki iş yalnız P2P satırlarını seçer. Pazar yeri işi aynı doğrulama sınıflarını kendi sırasıyla çağırır ve platform kuyruğunda bekleyen P2P isteği varken yeni okuma başlatmaz. Böylece karar kuralı tek yerde kalır, P2P'nin sıklığı düşmez.

**Teslim taramasının bütçesi** (anonim kuyruk; öneriyle kaydedildi — ⚠): dakikada en çok 1, 10 dakikada en çok 5 okuma. Kalan yer yayına bırakılır; yoksa çok sayıda bekleyen teslim, satışa koymayı tümüyle durdururdu. Aynı siparişe en az 10 dakika arayla dönülür (P2P'deki süre). Sıra: önce gönderim süresi dolmuş siparişin son kontrolü, sonra en uzun süredir okunmayan. Bekleyen N sipariş varsa her biri yaklaşık 2 × N dakikada bir okunur (hesap): 5 siparişte 10, 40 siparişte 80 dakika. Son kontrol yer bulamazsa sipariş iptal edilmez, sıradaki yeri bekler.

**Taşınabilen yük (hesap; Steam engel koymazsa ve P2P kuyruğu boşsa):** ortak yer doluyken saatte yaklaşık 30 sipariş (her alıcı yeniyse) ile 90 sipariş (alıcı son 24 saatte denetlenmişse), ortak yer boşken 45 ile 120 arası. Yeni alıcıda dakikada en çok bir satın alma, ortak yer doluyken iki dakikada bir. Satışa koyma ve yeniden açma birlikte saatte yaklaşık 18–60 işlemdir; işlem başına 100 eşyaya kadar. Bunlar bugünkü oturumsuz yolun sayılarıdır; hesap ve ikinci okuma hesabı kararı 08 §11.2.

### 12.10 Para

Pazar yeri yeni bir ödeme yolu açmaz; var olan zincirin (sweep → ödeme kaydı → gönderim) önüne bir **yer açma** adımı ekler.

**İki tanım (bu bölümün her yerinde, iki kanalda):**

- **İtirazsız:** `Transaction.HasActiveDispute` kapalı **ve** açık ya da yükseltilmiş itiraz kaydı yok (`IActiveDisputeReader`, T172t, PR #429). Biri bile itiraz gösteriyorsa ödeme itirazlıdır. Son denetim de aynı tanımı kullanır; yalnız bayrağa bakılsaydı son denetimin durduracağı ödemeye yer ayrılabilirdi. P2P'nin sweep ve ödeme kaydı işleri bugünkü sorgularını korur.
- **Kesin gitmemiş / belirsiz `FAILED` satır:** ayrım `PayoutRefundExclusivity.MayHaveLeft`'tir. Kesin gitmemiş = imzaya hiç verilmemiş, imza servisi kesin "imzalanmadı" demiş ya da zincirde geri dönmüş. Belirsiz = **imza servisinin imzalamış olabileceği** bir deneme var, hash yok; para gitmiş olabilir. Hangi cevabın "imzalanmadı" demek olduğu tek yerde, 08 §11.5 "Kesin 'imzalanmadı' cevapları" tablosundadır; tabloda olmayan her cevap belirsizdir. Kod durumu ve hash'i **birlikte** okur: `FAILED` satırda hash varsa "zincirde geri döndü, para çıkmadı" demektir. Bu okuma, belirsiz kalmış önceki denemesi olmayan satırda doğrudur: Ethereum'da her satır (aynı kimlik aynı işlemdir), TRON'da T172t'den beri oluşan ödeme ve iade satırları. İstisnaları aşağıda "TRON'da belirsiz gönderim"dedir. Belirsiz `FAILED` satıra durumu değiştirmeden hash yazılmaz; koruma kalkar. Kesin gitmemiş satır yer tutmaz, belirsiz satır **tutmaya devam eder**.

**Sayılan kayıtlar (ağ başına):**

| Büyüklük | Nereden okunur |
|---|---|
| Kullanılan pay | Son 24 saatte `BlockchainTransaction.OutflowShareCountedAt` damgası almış ve **gitmiş olabilecek** satırların `Amount` toplamı: pazar yerinin satıcı ödemeleri ve sıcak cüzdandan çıkan iadeleri. "Gitmiş olabilir" T172t'nin tanımıdır (`PayoutRefundExclusivity.MayHaveLeft`); kesin gitmemiş ve kapatılmış (`REFUND_SUPERSEDED_PAYOUT`) satır sayılmaz |
| Ayrılan yer | `PayoutReleasedAt` dolu, henüz damga almamış ve **şu an gönderilebilir** pazar yeri ödemeleri + aynı cüzdandan çıkmayı bekleyen, **hedefi yaptırımsız ve takılmamış** pazar yeri iadeleri. Ödemede "gönderilebilir" = `Status = ITEM_DELIVERED`, mutabakatı doğrulanmış (`SettlementVerifiedAt` dolu), itirazsız, dondurulmamış, hedef adresi yaptırımsız, yönetici onayı beklemiyor ve takılmamış (toplama ya da ödeme kaydı `FAILED` değil). İadede "takılmamış" = kaydı `FAILED` değil. Durum koşulu şarttır: alıcı lehine kapanan itirazda işlem öteki koşullara yine uyardı ve hiç gitmeyecek ödemeye yer ayrılırdı |
| Yolda | Damga almış ama zincir kimliği (hash) henüz yazılmamış ve gitmiş olabilecek pazar yeri satırları; belirsiz gönderimle `FAILED` olanlar dahil. İmza servisi onları henüz bildirmeyebilir; ortak tavandan ayrıca düşülür. Kısa süre iki kez düşülebilir, bu yalnız bekletir. Hash hiç yazılmazsa satır gitmiş olabileceği için düşüm sürer. Bugünkü `outbound-transfer-stuck` alarmı bu hâli yakalamaya yetmez: yalnız `PENDING` satıra bakar, TRON'da ise belirsiz satır hemen `FAILED` olur (T172t). Bu yüzden ayrı alarm vardır: "Sonucu belirsiz gönderim" (§12.12). Hash bulunursa ve satır hâlâ `PENDING` ise satır bugünkü kapatma aracıyla bağlanır, düşüm biter. Araç `FAILED` satırı kabul etmez (`OutboundRowClosureService`; tek istisna geri yükleme kopyası), o satır elle çözülür. "Gönderilmedi" beyanı aracı yapılmaz (proje sahibi kararı, 2026-12-27); satır elle çözülene kadar düşüm sürer (aşağıda "Belirsiz gönderimin çözümü") |
| Ortak tavan ve kalanı | İmza servisinin bildirdiği değer (08 §11.5). Backend tavanı ikinci bir ayarda tutmaz; iki kopya ayrışırsa yanlış yer açılırdı |
| Bekleyen P2P çıkışı | Sıcak cüzdandan çıkacak ve henüz gitmemiş her P2P parası: gönderilmemiş `SELLER_PAYOUT` satırları, mutabakatı bitmiş ama sweep'i süren ya da ödeme kaydı henüz oluşmamış işlemlerin satıcı tutarı, sıcak cüzdandan çıkacak P2P iadeleri. Ortak tavandan düşülür, çünkü öncelik P2P'nindir: düşülmeseydi pazar yeri, tavanda bekleyen P2P ödemesinin yerini alır ve onu sürekli bekletirdi. Tavanda bekleyen P2P satırları da sayılır. **Hedefi yaptırımsız ve takılmamış** olma koşulu ödemeye ve iadeye birlikte uygulanır: dondurulmuş, itirazlı (yalnız ödemede; itiraz iadeyi durdurmaz), satıcı ödemesi gitmiş olabileceği için duran iade, hedefi yaptırımlı ve toplama, ödeme ya da iade kaydı **kesin gitmemiş** hâlde `FAILED` olan P2P satırı **sayılmaz**. Belirsiz satır (`FAILED` olsa da) **sayılır**: para gitmiş olabilir. Yönetici onayı bekleyen **sayılır**: sayılmasaydı yönetici onayları topluca verince tavan dolar ve P2P ödemesi pazar yeri yüzünden beklerdi; öncelik P2P'nindir. Pazar yeri bu yüzden bekliyorsa neden S32 Kapasite'de ve alarmda yazar (07 AD63 `waitReason`) |
| Ödenmiş ama gitmemiş toplam | `PAYMENT_RECEIVED` ve `ITEM_DELIVERED` durumundaki pazar yeri işlemlerinin satıcıya gidecek tutarı |

Damga için T172t'nin `DispatchStartedAt` kolonu kullanılmadı: onun anlamı "gitmiş olabilir"dir ve yeniden denemede yenilenmez; pay penceresi ise son denemenin anını ister. Aynı ayrım bugün `DepositRefundCountedAt`'te var.

**Yönetici onayı sweep'ten önce alınır (⚠ PARA).** Bugün ödeme kaydı sweep bittikten sonra oluşur ve onay o kayda verilir; P2P'de böyle kalır. Pazar yerinde aynı sıra kullanılsaydı onay bekleyen ödemelerin parası sıcak cüzdanda birikirdi (`outbound.auto_send_enabled` kapalı başlar, yani istisna değil açılış hâlidir). Bu yüzden:

| An | Kural |
|---|---|
| Mutabakat bitti, elle onay açık | İşlem onay bekler: `PayoutEligibleAt` geçmiş, `PayoutApprovedAt` boş. Para siparişin adresindedir; ne sweep ne ödeme kaydı vardır. Payda ve ortak tavanda yer **tutmaz**, arkasındakileri durdurmaz |
| Yönetici onaylar (S22, 07 §13.8 AD64) | `Transaction.PayoutApprovedAt`, `PayoutApprovedByAdminId` ve onaylanan tutar yazılır; bugünkü `OUTBOUND_TRANSFER_APPROVED` denetim kaydı düşer. Tutulmuş, itirazlı, iade yolunda ya da hedefi yaptırımlı işlem onaylanamaz |
| Onaylandı | Olağan sıraya girer: yer varsa açılır, yoksa sırada bekler. Para yine siparişin adresindedir |
| Yer açıldı | Sweep olur; ödeme kaydı **onaylı doğar** (`ApprovedAt` ve yönetici işlemden kopyalanır). Ağ ücreti yüzünden tutar onaylanandan **büyük** çıkarsa kayıt onaysız doğar ve bugünkü AD41 onayını bekler |
| Göndermeden hemen önce | Son denetim yine çalışır; onay onu geçersiz kılmaz |
| Elle onay kapalıyken | Onay aranmaz. Yer açıldıktan sonra elle onay açılırsa ödeme kaydı onaysız doğar ve AD41'i bekler; parası o hâlde sıcak cüzdandadır (öneriyle kaydedildi — ⚠) |

Pazar yerinin iadelerinde onay değişmez: depozitten çıkan iadenin parası onay beklerken zaten siparişin adresindedir.

**Yer açma (`MarketplacePayoutReleaseJob`):** ağın kilit satırı (`MarketplaceNetworkState`) alınır. Mutabakatı bitmiş, gönderilebilir (yukarıdaki tanım) ve ödeme günü gelmiş işlemler `PayoutEligibleAt`, sonra `Id` sırasıyla gezilir.

- Ödeme hem paya hem ortak tavanda kalan yere sığıyorsa `PayoutReleasedAt` yazılır. `SweepQueueJob` onu ancak bundan sonra görür.
- Sığmıyorsa **durulur**: arkasındaki küçük ödeme öne geçmez. İlk kez bekleyen siparişe `PayoutQueuedAt` yazılır ve satıcıya "Ödemen sırada bekliyor" gider; ikisi, yer açma işlemi commit edildikten sonra **ayrı** bir veritabanı işlemindedir (kilit sırası, §12.5). Arada kesinti olursa sonraki tur yazar; alan yalnız boşken yazıldığı için bildirim bir kez gider.
- Para bu sürede siparişin kendi adresindedir; ne sweep ne ödeme kaydı vardır. İtiraz ve dondurma olağan etkisini gösterir.
- İmza servisi cevap vermezse yer açılmaz (bekler).
- Her turda ağın bekleme nedeni yazılır: pay dolu, ortak tavan dolu, P2P çıkışları bekliyor, P2P yönetici onayı bekliyor, yeri gidemeyen satırlar tutuyor, imza servisi cevap vermiyor. "Yeri gidemeyen satırlar tutuyor" = baştaki ödeme, yalnız sonucu belirsiz satırlar (iki kanal) ve ilerleyemeyen iadeler yer tuttuğu için sığmıyor. Birden çok neden varsa yöneticinin çözebileceği yazılır: önce bu neden, sonra P2P yönetici onayı (öneriyle kaydedildi — ⚠).

**Açılan yerin geri alınması:** `PayoutReleasedAt`'i yalnız bu iş boşaltır; itiraz ve dondurma koduna çağrı eklenmez. Her turda, ağ kilidi altında, sweep kaydı olmayan ve artık gönderilebilir olmayan işlemlerin alanı koşullu güncellemeyle boşalır. Arada geçen sürede yanlış sweep oluşmaz: `SweepQueueJob` pazar yeri satırında önce `Transactions` satırını kilitler, `PayoutReleasedAt`, durum, itiraz ve dondurmayı kilit altında yeniden okur ve sweep kaydını aynı veritabanı işleminde yazar. Sweep kaydı oluştuktan sonra gelen itirazda para sıcak cüzdana geçer, ödemeyi gönderim anındaki son denetim durdurur.

**Takılan ödeme (⚠ PARA):** toplama ya da ödeme kaydı kesin gitmemiş hâlde `FAILED` olan işlem ayrılan yerden çıkar: aynı iş `PayoutReleasedAt`'i boşaltır, ayrı para alarmı verir (§12.12) ve arkadaki ödemeler ilerler. Gönderim işi pazar yerinin toplama ve ödeme satırını yalnız `PayoutReleasedAt` doluyken aday yapar.

- **`FAILED` satırın tek çıkışı iki kişilik yeniden gönderme aracıdır** (T179; 07 §9.37), iki kanalda da. Kendiliğinden `PENDING`'e dönen yol yoktur, `SweepQueueJob` ve `SellerPayoutQueueJob` da aynı türde satır varken yenisini açmaz. Araç kullanılana kadar takılan işlem `ITEM_DELIVERED`'da, ilanı `RESERVED`'de, parası platformda kalır; kaybolmaz.
- **Araç** (T179, sunucu tarafı yapıldı; ekranı T215; pazar yerinin açılış ön koşulu, §12.13; yönetici önerisi — ⚠): iki kişilik onayla, **yalnız gitmediği kanıtlanan** satırı yeniden gönderime açar. `MayHaveLeft`'in yanlış olması tek başına yetmez: hash'i olan `FAILED` satırda araç işlemin kesinleşmiş ve geri dönmüş olduğunu zincirden okur; işlem başarılıysa, kesinleşmediyse ya da okunamıyorsa reddeder. TRON'da **her satır türünde** (ödeme, bütün iadeler, toplama) ayrıca zincirde arar: satırın gerçek göndereninden (sıcak cüzdan ya da depozit) aynı alıcıya, satırın zincirde taşıdığı token'la (`OutboundTransferExpectation.ChainToken`; yanlış token iadesinde `Token` alanı değil, gelen token) ve aynı tutarda, başka satıra ait olmayan başarılı bir gönderim varsa reddeder, çünkü önceki bir deneme gitmiş olabilir. Arama damga ile kaydın oluşma anının (`CreatedAt`) erken olanından bir saat önce başlar; geri yüklemede yeniden yazılmış satırda (`POST_RESTORE_DUPLICATE`) işlemin oluşma anından bir saat önce, çünkü yinelediği ödeme satırdan eskidir. Arama yapılamıyorsa da reddeder. Göndereni boş satırda ağın bugünkü sıcak cüzdanı ancak kayıtlar başka bir sıcak cüzdan göstermiyorsa varsayılır; gösteriyorsa reddeder. Satıcı ödemesinde arama ağın **bilinen bütün** sıcak cüzdanlarında yapılır: satır yalnız son denemenin hesabını taşır, eski bir deneme o günkü cüzdandan çıkmış olabilir. Arama token kontratına göre süzülmez, çünkü satır kontratı kaydetmez ve ayar değişmiş olabilir. Yeniden açarken satır `PENDING` olur; eski hash istek ve denetim kaydına yazılır, satırın hash'i, damgaları ve göndereni aynı güncellemede boşalır (toplamada gönderen depozittir, kalır), `RetryCount` ve `ConfirmationCount` 0 olur (`RetryCount` kalsaydı deneme hakkı bitmiş satır ilk geçici hatada yine `FAILED` olurdu; `ConfirmationCount` geri dönmüş TRON satırında 20'den büyüktür, `PENDING` CHECK'ine takılırdı). Belirsiz satırda çalışmaz; onun yolu aşağıdadır. Pazar yeri satırında yer baştan istenir, son denetim yine çalışır. **Uygulamada (T179):** kanıt istekte ve onayda ayrı ayrı okunur, arada değişen satır reddedilir; onay satırı işlemin kilidi altında koşullu güncellemeyle açar. Ödemenin gönderim onayı (`ApprovedAt`) ve iadenin tavan sayımı da boşalır, ikisi yeniden aranır (öneriyle kaydedildi — ⚠). Ethereum'da her satır için servisin imza günlüğü de okunur ve **sağlam** olması aranır (tanımı aşağıda): satırın hash'i ya da günlükte kaydı olsa da. Eski yedekten dönmüş günlük yeniden açılmış satırın geri dönen eski işlemini gösterir, sonradan giden yenisini göstermez; onu yalnız açıklanamayan nonce ele verir. Hash bilinip günlükte kayıt yoksa da reddeder. Gönderim işi servise geri dönen hash'i `replacesRevertedTxHash` ile söyler (08 §3.7.6 "Geri dönenin yerine").

**Belirsiz gönderimin çözümü (⚠ PARA; proje sahibi kararı, 2026-12-27):** yöneticiye "gönderilmedi" beyanı aracı (backlog `PayoutNotSentAttestationTool`, kapandı) **yapılmaz**. Belirsiz ödeme alarm verir (§12.12), yer tutmaya devam eder ve elle, veritabanı işiyle çözülür. Yordam DEPLOY_RUNBOOK §S'dedir (T179): SQL elle yazılmaz, koşulları kendisi denetleyen hazır dosya doldurulur (`scripts/db/settle-outbound-row.sql`). Kuralları (öneriyle kaydedildi — ⚠):

- **Önce gönderim durdurulur:** `outbound.dispatch_paused` açılır ve en az 300 saniye beklenir (backend'in gönderim isteği zaman aşımı; ayar büyütülmüşse o kadar). İş anahtarı her satırdan önce yeniden okur, yani beklenen yalnız o an süren istektir; anahtar onu kesmez. Durdurulmazsa iş, `PENDING` belirsiz satıra dokunur (Ethereum'da yeniden sorar, TRON'da `FAILED` yapar) ve elle yazılan SQL ile yarışır. Anahtar satır yazılıp denetlendikten sonra kapatılır.
- **Kanıt:** TRON'da satırın göndereninin (ödemede sıcak cüzdan, depozitten iadede ve toplamada depozit; toplama satırı olan işlemin alıcı iadesinde depozit **ve** bilinen bütün sıcak cüzdanlar — T220) kesinleşmiş gönderimlerinde alıcı, token, tutar ve zaman aranır (TRON servisinin imza günlüğü yoktur); aralık aracınkiyle aynıdır: `DispatchStartedAt` ile `CreatedAt`'in erken olanından, geri yüklemede yeniden yazılmış satırda işlemin oluşma anından bir saat önce başlar. Kanıt satırın **gerçek göndereni** için okunur; üç sonuçta da gönderen yazılır ve satırla karşılaştırılır, karşılaştırılamıyorsa satıra dokunulmaz. Başka satıra ait hash sayılmaz. Ethereum'da önce servisin imza günlüğü, sonra zincir okunur. Kanıt iki yönde de kesin değilse satıra dokunulmaz.
- **Gönderen damgayla birlikte kaydedilir (T179 doğrulama tur 2):** `DispatchStartedAt` ve `FromAddress`, para gitmeden önce, aynı güncellemede yazılır (`DispatchStamp`). Eskiden gönderen ancak cevapla yazılırdı: arada ölen süreç satırda önceki denemenin cüzdanını bırakıyor, cüzdan değişmişse "gitmedi" kanıtı satırın hiç çıkmadığı hesaptan okunuyordu. Damga geri alınınca ("imzalanmadı" cevabı) gönderen kalır: sorulan son hesaptır, sonraki damga kendininkini yazar. İkinci deneme (yalnız Ethereum) ilk denemenin göndereni değiştirmez. Backend gönderimde bu hesabı servise söyler; servis başka cüzdanla imzalamaz (`HOT_WALLET_MISMATCH`, satır bekler; 08 §3.7.6). Göndereni boş satırda SQL ayrıca panelin bugünkü adresini ister.
- **Cüzdan ya da kontrat değişmeden önce** gönderim durdurulur, 300 saniye beklenir ve o ağın belirsiz satırları **eski** ayarla sonuca bağlanır; liste boşalmadan adres değişmez (DEPLOY_RUNBOOK "Adres değiştirme yordamı", 0. adım).
- **TRON'da ne zaman "gitmedi" denir:** imzalı işlem yaklaşık 60 saniye geçerlidir (düğümün koyduğu süre), kesinleşmiş blok da zincirin yaklaşık 60 saniye gerisindedir. Gönderim durdurulduktan sonra TRON servisi yeniden başlatılır: backend beklemeyi bıraksa da servis eski isteği sürdürüyor olabilir. Kesinleşmiş bloğun zamanı bu yeniden başlatmadan en az 60 saniye **sonraya** geçmeden "gitmedi" denmez. Bu yaklaşık 2 dakikadır (hesap); yordam en az 10 dakika bekletir ve bloğun zamanını ayrıca denetler.
- **Ethereum'da ne zaman "gitmedi" denir:** imzalı işlemin süresi dolmaz ve servis onu yeniden yayınlar; süre geçmesi kanıt değildir. Yalnız iki hâlde denir: (1) günlük sağlam ve kimliğin kaydı yok (hiç imzalanmamış); (2) kaydın nonce'u `finalized` blokta **başka** bir işlemle tüketilmiş ve kaydın hiçbir deneme hash'inin makbuzu yok. İşlem `finalized` blokta ve geri dönmüşse **ve günlük sağlamsa** sonuç "gitti ama zincirde geri döndü"dür. (2) hâlinde açıklanamayan tek nonce kaydınki olmalıdır; onu kullanan işlem satırın alıcısına satırın tutarını gönderiyorsa sonuç "gitti"dir. İşlem hâlâ bekliyorsa beklenir. Günlük kaybolmuşsa satıra dokunulmaz, önce günlük yordamı (DEPLOY_RUNBOOK §D) bitirilir. Günlükte kaydı olan kimliği servis kendiliğinden yeniden imzalamaz: zincirde **geri dönmüş** kayıtta araç yeni imzayı açıkça ister (08 §3.7.6 "Geri dönenin yerine"). (2) hâlindeki satır `FAILED` yazılır ve iade açılabilir, ama araç onu yeniden göndermez (`SIGNER_RECORD_CONFLICT`): günlükteki işlemin geri döndüğü zincirden okunamaz (güvenli yön, öneriyle kaydedildi — ⚠).
- **Ethereum'da günlüğe ne zaman bakılır:** gönderim durdurulduktan sonra Ethereum servisi de yeniden başlatılır, günlüğe **ondan sonra** bakılır. Backend 300 saniyede beklemeyi bırakır, servis isteği kesmez; işlem günlüğe ancak imzada girer. Yeniden başlatılmazsa "kayıt yok" denen istek sonradan imzalanabilir ve ödeme + iade birlikte gider. **"Günlük sağlam"** şöyle ölçülür: satırı gönderen hesabın (ödemede sıcak cüzdan) zincirdeki nonce'u, `latest` ve `pending` ikisi de, günlüğün bildiği sıradaki nonce'tan büyük değildir ve zincirde kullanılmış her nonce'un günlükte kaydı vardır. Operatörün §D ile onayladığı ama günlükte kaydı olmayan nonce da **eksik** sayılır: o hesapta ne "kaydı yok" ne "geri döndü" kanıt olur, satıra dokunulmaz ve araç hiçbir satırı açmaz (T179; güvenli yön, öneriyle kaydedildi — ⚠). Damganın anından sonra günlük geri yüklenmiş ya da volume değişmişse bu ölçüm yetmez, önce §D bitirilir. Servisin kendi alarmı yerine geçmez: `JOURNAL_BEHIND_CHAIN` yalnız sıradaki nonce'a bakar, aradaki eksiği ve operatörün onayladığını görmez. "Bekle" cevabından önce de sorulur (08 §11.5).
- **Satır:** üç sonuçtan biri yazılır (aşağıdaki tablo). Hash tek başına yazılmaz; durum, hash ve damgalar **tek güncellemede** değişir. Güncelleme satırın okunan hâlini koşul alır (durum, okunan hash ya da boşluğu, aynı damga) ve tam bir satır değiştirmezse geri alınır. Satırı `PENDING`'den çıkaran SQL `OutflowHeldAt`'i de boşaltır (06 §9.4).
- **İki kişi:** biri kanıtı toplar ve işi hazırlar, başka biri aynı kanıta bakıp onaylar.
- **Kayıt:** kim, ne zaman, hangi kanıt, satırın önceki ve sonraki hâli denetim kaydına yazılır (`OUTBOUND_ROW_SETTLED`, satır güncellemesiyle aynı veritabanı işleminde).

| Sonuç | Kanıt | Satırın son hâli | Nasıl yazılır | Yeniden gönderme aracı kabul eder mi | Alıcı iadesi açılabilir mi |
|---|---|---|---|---|---|
| **Gitti** | İşlem kesinleşmiş ve başarılı; gönderen, alıcı, token ve tutar satırla aynı; hash başka satıra ya da kapatma kaydına bağlı değil | `DETECTED` + hash; gönderim damgası kalır. Onay işi oradan `CONFIRMED` yapar | `PENDING` satırda (ve geri yükleme notlu `FAILED` satırda) elle SQL değil **kapatma aracı** (AD33–AD37). Öteki `FAILED` satırda SQL, aracın yazdığı alanları aynı biçimde yazar: hash küçük harfle, `Status = DETECTED`, `ConfirmationCount = 0`, `NextAttemptAt` boş, gönderen boşsa doldurulur. **Benzer açık satır:** aynı ağda aynı alıcı, token ve tutarda başka açık ya da belirsiz satır varsa araç reddeder (`AMBIGUOUS_ROW_MATCH`), SQL yolu da aynı denetimi yapar; o hâlde DEPLOY_RUNBOOK §D adım 7.4'teki "Benzer açık satır" elle yolu izlenir. TRON'da imza günlüğü olmadığı için onun yalnız "N özdeş satır, N işlem" kolu kullanılabilir; sayı tutmazsa hiçbir satıra dokunulmaz. **Satırda geri dönmüş bir hash zaten varsa** (aşağıda "TRON'da belirsiz gönderim", istisnalar) giden işlemin hash'i onun yerine yazılır, geri dönen hash denetim kaydına geçer. **Aynı satır için iki başarılı gönderim bulunursa** (yalnız T172t'den önce oluşmuş satırda, toplamada ya da elle hatada) ilki bağlanır, öteki fazla gönderim olarak denetim kaydına ve proje sahibine yazılır | Hayır: satır `FAILED` değil | Hayır: ödeme gitmiş sayılır (`PAYOUT_MAY_HAVE_LEFT`) |
| **Gitti ama zincirde geri döndü** | İşlem kesinleşmiş ve başarısız; **ayrıca** damganın anından beri başarılı bir gönderim yok. Ethereum'da günlük sağlam olmalı. TRON'da yukarıdaki bekleme ölçütü de dolmuş olmalı; geri dönen işlem token transferi listesinde görünmez, cüzdanın işlem listesine bakılır | `FAILED` + hash; `NextAttemptAt` boş. Aynı hâli onay işi de kendiliğinden yazar; T172t'den beri oluşan ödeme ve iade satırında o da bu sonuçtur, çünkü belirsiz denemenin ardından ikinci deneme yapılmaz. TRON'da T172t'den önce oluşmuş satırda bu hâl tek başına kanıt değildir | SQL; kapatma aracı başarısız işlemi reddeder | Evet; aynı kanıtı zincirden kendisi de okur | Evet |
| **Kesin gitmedi** | Yukarıdaki "gitmedi" ölçütü (TRON ya da Ethereum) | `FAILED`, hash boş, gönderim damgası boş (pazar yeri satırında pay damgası da), `NextAttemptAt` boş. `ErrorMessage` yordamın kendi notudur: `POST_RESTORE_DUPLICATE` ile başlayan not kalırsa satır belirsiz sayılmaya devam eder, `REFUND_SUPERSEDED_PAYOUT` ile başlarsa araç reddeder | SQL. `PENDING` satır da `FAILED` olur; kendiliğinden değil, iki kişilik araçla gider | Evet; TRON'da aynı aramayı kendisi de yapar. İstisna: Ethereum'da nonce'u başka işlemin kullandığı satırda hayır | Evet |

Son sütun satıcı ödemesinin satırı içindir. Belirsiz satır alıcı iadesiyse: iade satırı var olduğu sürece, hangi hâlde olursa olsun, satıcı ödemesi gitmez (`OnRefundPath`); üç sonuç aynen yazılır. Son iki sonuçta hem yeniden gönderme hem iade açılsa da ikisi birlikte gitmez: gönderimden önceki son denetim, işlemin kilidi altında yalnız birine izin verir.

**P2P ödemesi de ortak tavanda bekler (⚠ PARA; proje sahibi kararı, 2026-12-27; hedef, görev T203).** Bugün servisin `DAILY_OUTFLOW_LIMIT_EXCEEDED` cevabı kalıcı ret sayılır ve satır `FAILED` olur. Hedefte bekler; pazar yeri ayarına bağlı değildir, tavanın değeri değişmez.

| Konu | Kural |
|---|---|
| Ne başlatır | İmza servisinin reddi. Backend P2P ödemesi için tavanı önceden hesaplamaz: tavan ucu (08 §11.5) TRON'da ancak T221 ile gelir, P2P ise TRON'da da çalışır. Servisin tavanı böylece son sınır olarak kalır |
| Satır | `PENDING` kalır, `RetryCount` artmaz. Bu denemenin `DispatchStartedAt` damgası boşalır: iki servis de tavanı imzadan önce denetler, ret "imzalanmadı" demektir. İlk beklemede `OutflowHeldAt` yazılır. Alan ancak servisin tavanı **geçtiği** belli olunca (gönderim ya da 08 §11.5 tablosunda "tavandan sonra" yazan cevap) ve satır `PENDING`'den çıkınca boşalır (06 §9.4); tavanı okuyamayan ya da servise ulaşamayan deneme onu boşaltmaz, sırayı ve bekleme süresini bozmaz |
| **Tavanda bekleyen** (tek tanım) | Sıcak cüzdandan çıkacak, **şu an gönderilebilir** ve gönderim damgası **boş** P2P satırı olup (a) `OutflowHeldAt`'i dolu, ya da (b) aynı ağda (a)'daki bir satırdan sonra oluşmuş (`CreatedAt`, `Id`). "Şu an gönderilebilir": `PENDING`, hash'siz, dondurulmamış, onayı tamam ya da onay aranmıyor, hedefi yaptırımsız; **satıcı ödemesinde ayrıca** itirazsız ve iade yolunda değil; **alıcı iadesinde ayrıca** satıcı ödemesi gitmiş olamaz (`PAYOUT_MAY_HAVE_LEFT` engeli yok). İade satırına "iade yolunda değil" ve "itirazsız" koşulları uygulanmaz: iade satırı olan her işlem zaten iade yolundadır, koşul uygulansa hiçbir iade bekleyen sayılmazdı. Damgası dolu satır tavanda bekleyen değil, sonucu belirsiz gönderimdir. Arkadaki satıra alan yazılmaz, sorguyla bulunur. Engelli satır engeli sürdükçe sayılmaz. Bekleme yaşı onay anından, onay yoksa kaydın oluşmasından (`ApprovedAt`, yoksa `CreatedAt`) ölçülür; itirazda geçen süreyi de sayar, yani alarm erken çalabilir, geç çalmaz. Sayı, toplam, en eski, `sellerPayoutQueued`, 72 saat alarmı ve "kuyruk takıldı" dışlaması **yalnız bu tanımı** kullanır; `sellerPayoutQueued` yalnız ödeme satırına bakar, ötekiler iadeyi de sayar (öneriyle kaydedildi — ⚠) |
| Beklerken hata | `OutflowHeldAt`'i dolu satırda 08 §11.5 tablosundaki **geçici** cevap (tavan geçmişi okunamadı, servise bağlanılamadı, 401 gibi) damgayı boşaltır, deneme hakkı harcamaz; satır 15 dakika sonra yeniden denenir. "Tavandan sonra" kümesindeki cevap ise alanı boşaltır ve bugünkü gibi sayılır: satır artık tavanda beklemiyordur. Kalıcı ret bugünkü gibi işler. Belirsiz cevapta Ethereum satırı bugünkü aralıklarla yeniden sorulur, TRON satırı yeniden denenmez: hemen `FAILED` olur, damgası kalır, `OutflowHeldAt`'i boşalır (T172t; öneriyle kaydedildi — ⚠) |
| Yeniden deneme | 15 dakikada bir (`NextAttemptAt`; emsal depozit iade tavanı). Yer açılınca kendiliğinden gider (öneriyle kaydedildi — ⚠) |
| Sıra | En eski önce: bir ağda tavanda bekleyen P2P satırı varken ondan sonra oluşmuş P2P sıcak cüzdan çıkışı gönderilmez, küçük ödeme öne geçmez. Bekleyenler ve onların arkasındakiler, **süresi gelmiş (`NextAttemptAt`) baştaki satır hariç**, aday sorgusuna girmez; toplama ve depozitten iade satırlarının parti yerini almaz. Baştaki satır = ağda (a)'ya giren en eski satır; 15 dakikada bir yeniden denenen odur. Tanımdaki engellerden birini taşıyan satır (itirazlı ödeme, dondurulmuş, onay bekleyen, hedefi yaptırımlı gibi) arkasındakileri tutmaz. Gönderim damgası dolu (belirsiz) satır arkada tutulmaz: parası gitmiş olabilir, sonucu sıra beklememelidir. Ethereum'da bugünkü aralıklarla yeniden sorulur; TRON'da (yalnız süreç çökmesinden kalır) servise sorulmaz, ilk turda `FAILED` olur (öneriyle kaydedildi — ⚠) |
| Son denetim | Her denemede itiraz, dondurma, iade ve hedef adres yeniden denetlenir. Para sıcak cüzdandadır: P2P'de ödeme kaydı toplamadan sonra açılır |
| Önceki deneme belirsizse | Damga (`DispatchStartedAt`) bu denemeden önce de doluysa önceki deneme imzalanmış olabilir; imzadan önce kesin dönen cevap kendi damgasını zaten sildiği için bu hâl zaman aşımında, kopan bağlantıda, süreç çökmesinde ve tabloda kesin sayılmayan cevapta doğar. **TRON:** ikinci deneme yapılmaz (aşağıda "TRON'da belirsiz gönderim"); bu yüzden belirsiz denemenin ardından tavan reddi ya da başka bir cevap hiç gelmez. **Ethereum:** satır aynı kimlikle yeniden sorulur; tavan reddi gelirse eski damga da silinir, satır bekler. Neden silinebildiği ve sınırı 08 §11.5 "Eski damga"dadır. Aynı kural pazar yeri satırında da geçerlidir: damgası dolu satır, yer hesabı beklenmeden işlenir (Ethereum'da yeniden sorulur, TRON'da `FAILED` olur) (öneriyle kaydedildi — ⚠) |
| Sıcak cüzdandan çıkan P2P iadesi | Aynı tavana takılır ve aynı biçimde bekler (öneriyle kaydedildi — ⚠; sahibin kararı yalnız satıcı ödemesini anar) |
| Değişmeyen | Tek gönderim tavanının aşılması ve tavan ayarının eksikliği bugünkü gibi `FAILED`'dır. Depozitten iade tavanı (08 §3.3c) ayrıdır |
| Görünürlük | Satıcı S07'de (07 T5 `sellerPayoutQueued`), yönetici S22 ve S32'de bekleyen sayı ve toplamı görür (07 AD38, AD63); hepsi "Tavanda bekleyen" tanımını okur. Yeni bildirim türü yoktur; 72 saati aşan bekleme alarm verir (§12.12) |

**Gönderim (`OutgoingTransferDispatchJob`), pazar yeri satırları:**

- **Ayrı seçim.** Pazar yeri satırları P2P'den ayrı sorguyla ve ayrı partiyle (ağ başına 20) gezilir. Sıra: ödemede `PayoutEligibleAt`, sıcak cüzdandan çıkan iadede kaydın oluşma anı; eşitlikte `Id`. Sığmayan satırda durulur. `Transactions` ile `BlockchainTransactions` tek sorguda **birleştirilmez**, ayrı ayrı okunur: birleşik sorgu paylaşımlı kilitleri karar yolunun tersine alıp onunla kilitlenir (T172t `ReadBlockedRowsAsync`'teki kısıt).
- **Bekleyen satır aday olmaz.** İş önce ağ kilidi altında kalan yeri hesaplar ve yalnız sıradaki sığan satırları seçer. Yer bekleyen, hedefi yaptırımlı, onay bekleyen ya da engelli satır sorguya girmez; bu yüzden ne kadar satır birikirse biriksin sıradakileri ve P2P'yi durdurmaz. Depozitten çıkan iadede payı aşan satır bugünkü bekleme alanını (`NextAttemptAt`, 15 dakika) kullanır.
- **Tek veritabanı işlemi.** Satır için ağ kilidi, sonra `Transactions` satırı alınır; T172t'nin son denetimi (§3.3 "Ödeme / iade dışlaması"), hedef adres denetimi ve pay tartısı kilit altında yapılır; pay damgası (`OutflowShareCountedAt`) ile `DispatchStartedAt` **birlikte** commit edilir. Denetimlerden biri reddederse ikisi de yazılmaz; gitmeyen ödeme payı yemez.
- **Damga geri alma.** İmza servisi kesin "imzalanmadı" derse (08 §11.5 tablosu) bu denemenin yazdığı iki damga birlikte boşalır; önceki denemenin damgası için yukarıdaki "Önceki deneme belirsizse" kuralı geçerlidir.
- Yer yoksa ya da imza servisi tavan yüzünden reddederse satır `PENDING` kalır, deneme hakkı harcanmaz; ilk beklemede `PayoutQueuedAt` yazılır, satıcıya "Ödemen sırada bekliyor" gider. Bu yazma, satırın kilitlendiği veritabanı işlemi bittikten sonra ayrı bir işlemdedir (§12.5).

**Yer bekleyen pazar yeri iadesi** (tek tanım; öneriyle kaydedildi — ⚠): sıcak cüzdandan çıkacak, `PENDING`, hash'siz, gönderim damgası boş, dondurulmamış, onayı tamam ya da onay aranmayan, hedefi yaptırımsız, satıcı ödemesi gitmiş olamayacak **ve yeri açılmamış** pazar yeri iadesi. "Yeri açılmamış": kendisi ya da sırada önündeki satır paya veya ortak tavana sığmadığı için gönderilmiyor, ya da son cevabı `DAILY_OUTFLOW_LIMIT_EXCEEDED`. Başka nedenle bekleyen iade (Ethereum'da ücret tavanı ya da gaz yokluğu, servise ulaşılamaması) bu tanıma girmez, "kuyruk takıldı" sayımında kalır. Bekleme yaşı onay anından, onay yoksa kaydın oluşmasından ölçülür. Tanıma giren iade "kuyruk takıldı" sayımına girmez; bu yüzden sayısı ve toplamı S32'de görünür (07 AD63), 72 saati aşan "Ödeme uzun bekledi" alarmını çaldırır (§12.12). Depozitten çıkan iade bu tanıma girmez, onun beklemesi 08 §3.3c'dedir.

**Kabul ölçütü (⚠ PARA):** bir ağda 20'den çok bekleyen pazar yeri satırı (yer bekleyen, onay bekleyen ve yaptırımlı hedefli karışık) varken aynı ağdaki daha yeni P2P ödemesi, iadesi ve sweep'i **aynı turda** işlenir.

**Birikmenin sınırı:** onay bekleyen ödeme "ödenmiş ama gitmemiş" toplama girer; toplam kuyruk sınırını (60.000 USDT) aşınca ağ yeni siparişe kapanır. Onay bekleyen pazar yeri toplamı bir günlük payı aşınca yöneticiye alarm gider: satıcılar yönetici yüzünden bekliyordur ve onaylar bir günde taşınamaz.

**Ödeme imzalandıktan sonra gelen alıcı lehine karar:** T172t'nin kuralı aynen geçerlidir; pazar yeri ikinci bir kural yazmaz. Damga yazılmışsa ödeme gitmiş olabilir: karar 409 alır, iade gönderilmez. Damga yoksa karar ödemeyi aynı veritabanı işleminde kapatır ve iade yürür. Pazar yerinde bu pencere daha dardır, çünkü sırada bekleyen paranın ödeme kaydı yoktur. Pazar yerinin ön koşulu olan T172t birleşti (PR #429, 2026-12-28).

**TRON'un ön koşulu (⚠ PARA) — yapıldı (T220):** sweep bittikten sonra, ödeme gönderilmeden alıcı lehine karar çıkarsa TRON iadesi de Ethereum'daki gibi sıcak cüzdandan gider; sweep yoldaysa bekler (08 §3.3 "Sweep sonrası alıcı iadesi"). P2P hatasıydı (boşalmış depozitten denenip başarısız oluyordu); pazar yerinde TRON'un açılması için kapanması gerekiyordu (§12.13).

**TRON'da belirsiz gönderim (⚠ PARA; proje sahibi kararı, 2026-12-27; T172t'den beri, #429):** TRON'da sonucu belirsiz kalan gönderim kendiliğinden yeniden gönderilmez; durur, alarm verir, elle çözülür. Neden: TRON servisi satır kimliğini hatırlamaz, her deneme yeni bir işlem imzalar; ikinci deneme ödeme + ödeme ya da ödeme + iade doğurabilirdi.

| Konu | Kural |
|---|---|
| Sonuç "imzadan önce kesin döndü" değilse | Satır hemen `FAILED` olur; hash boş, gönderim damgası dolu kalır, alarm çıkar. Alıcı iadesi engelli kalır (`PAYOUT_MAY_HAVE_LEFT`) |
| Süreç çökmesi | Damgası dolu, hash'siz `PENDING` satır servise sorulmaz, aynı hâle geçer |
| İmzadan önce kesin dönen | Servise bağlantı hiç kurulamadı ya da 08 §11.5 tablosundaki kodlardan biri geldi: damga boşalır; geçici olan bugünkü aralıklarla yeniden denenir, kalıcı ret `FAILED` olur |
| Kapsam | Dışarıya para gönderen bütün TRON satırları: satıcı ödemesi ve bütün iade türleri; damga hepsinde yazılır. Toplama kendi cüzdanımıza gittiği için yeniden denenmeye devam eder. Ethereum değişmez |
| Sonucu | Belirsiz denemenin ardından ikinci deneme olmadığı için hash'li `FAILED` ödeme ve iade satırı yalnız o denemenin geri dönmesidir; para çıkmamıştır |
| İstisnalar | (1) T172t'den önce oluşmuş satır: önceki denemesi gitmiş, sonraki geri dönmüş olabilir ve sistem bunu göremez, iadeyi durdurmaz. Bu yüzden elle yordam o satırları listeler ve alıcı lehine karardan ya da yeniden göndermeden önce zincire bakılır. (2) Toplama: aynı hâl doğabilir; ikinci gönderim de kendi cüzdanımıza gider, para platformdan çıkmaz. İkisinde de gitmiş gönderim bulunursa "Gitti" sonucu yazılır |

TRON'da yeniden denemeyi anlatan eski satırları #429 güncelledi: §3.3 ve §3.3a, 06 §3.8, 08 §3.3b, §3.7.6 ve 08'in hata tablosu. Backlog `TronTransientExhaustionMayDoublePay`'in para riski bu kuralla kapanır. Kalan iş görev T222'dir: TRON servisine gönderim günlüğü (satır kimliği → imzalı işlem; aynı kimliğe aynı işlem) eklenir, ardından otomatik deneme geri gelir (öneri — ⚠; sahibin kararı yalnız durma ve elle çözümdür). T222, pazar yerinde TRON açılmadan önce biter (§12.13); F10 kapısını, T173'ü ve T175'i bekletmez.

**Kuyruk sınırı:** `MarketplaceCapacityJob` "ödenmiş ama gitmemiş" toplamı kapanma sınırını aşınca `QueueClosedAt` yazar, yeniden açılma eşiğine inince siler. İki ayrı eşik olduğu için durum saklanır; tek eşik olsaydı ağ sınırda sürekli açılıp kapanırdı. Sipariş oluşturulurken toplam bir kez daha hesaplanır. Aynı anda gelen birkaç sipariş sınırı biraz aşabilir; sınır para güvenliği değil bekleme süresi içindir, bu yüzden kilit alınmaz.

**TRON sipariş tavanı:** "ödeme bekleyen ve yeni iptal edilmiş" sipariş sayılır: işlemi `SELLER_CONFIRMED` olan ya da adresi iptal sonrası ilk 24 saatte (`POST_CANCEL_24H`) olan pazar yeri siparişleri (öneriyle kaydedildi — ⚠). Ödenmiş siparişin adresi toplama kesinleşene kadar izlenir ama seyrek okunur; tavanda yer tutmaz, tavanın hesabına ayrı terimle girer (08 §11.7).

**İade payı:** depozitten çıkan pazar yeri iadesi bugünkü günlük tavana (08 §3.3c) ek olarak pazar yerinin yarı payına da tartılır; aynı ağ kilidi altında. Yarı paya yalnız **kendiliğinden** giden pazar yeri iadeleri yazılır; yöneticinin serbest bıraktığı iade ortak toplama yazılır, yarı paya yazılmaz. Takılan iade bugünkü bekleme ve AD42 yolunu kullanır.

**Hiç geçemeyecek ödeme:** tek satışın ödemesi paydan büyükse sıranın başında sonsuza kadar bekler ve arkasını tutar. Bugünkü değerlerle olamaz (pay 6.000, en yüksek satış 2.900 USDT). Ayar değişirse `MarketplaceCapacityJob` "en yüksek işlem tutarı > pay" hâlini alarm yapar. P2P'de aynı şey **ortak tavandan** büyük tek ödemede olur: bugün hemen `FAILED` olup alarm verir, hedefte sıranın başında kalıp o ağın bütün P2P çıkışını tutardı. Bugünkü değerlerle olamaz (tavan 9.000). "En yüksek işlem tutarı > ortak tavan" da alarmdır ve pazar yeri kapalıyken de çalışır (öneriyle kaydedildi — ⚠).

**Günlük defter mutabakatı (T180 ile yapıldı, ⚠ PARA):** `ReconciliationService` izlenen bütün adresleri `Id` sırasıyla 98'lik sayfalarda sonuna kadar okur. Sayfa imleci son okunan `Id`'dir: tur sırasında adres eklenmesi ya da izlemesinin bitmesi başka bir adresi atlatmaz ve iki kez okutmaz (imlecin gerisine düşen yeni adres ertesi gün okunur). Her parça okunur okunmaz defterle karşılaştırılır; bulunan farklar bellekte bekler, ancak bütün sayfalar ve cüzdanlar bitince yazılır. Düşen parça 30 saniye arayla en çok 2 kez yeniden okunur; yine düşerse ya da tur yarıda kesilirse "eksik okuma" kuralı işler: o ağ için sonuç bildirilmez, uyuşmazlık da uydurulmaz. Öteki ağın turu etkilenmez. Sağlayıcı kotasına yükü 08 §11.8'dedir.

### 12.11 Liste, Arama ve Gizlilik

> **Yapıldı (T189):** yayın koşulu, liste, ürün ve satıcı sorguları, önbellek, ad süzme ve gizlilik sınaması. "Satın al" ve satın almadaki sıradaki teklif de aynı ifadeyi kullanır (T193). "En ucuza eşitle" ve canlı mesaj sonraki görevlerdedir.

**Tek yayın koşulu:** 02 §24.2'deki kural `PublishedListings(...)` adlı tek bir EF sorgu ifadesidir. Liste, ürün sayfası, satıcı profili, sıradaki teklif, "en ucuza eşitle" ve "Satın al" aynı ifadeyi kullanır; ikinci bir kopya yazılmaz. Açık ağlar, alt tutarlar, süreler ve sınırlar sorguya parametre olarak girer. Satıcının sipariş sınırı, adresinin bekleme süresi ve hesap koşulu alt sorguyla o an okunur.

| Konu | Karar |
|---|---|
| Ürün | `MarketplaceProduct`: Steam pazar adı başına bir satır; adres parçası (`itemSlug`), silah türü, aşınma sınıfı, StatTrak / Souvenir, nadirlik önceden ayrılmıştır. Ad araması bu tabloda yapılır, ilan tablosu taranmaz |
| Kartlar | Süzgeci sağlayan ilanlar ürüne göre gruplanır; en düşük fiyat ve satıcı sayısı aynı sorgudan çıkar |
| Teklif sırası | Fiyat ↑ → puan ↓ → puansızlar sonra → eski ilan. Puan, ekranda görünen yuvarlanmış değerdir (`SuccessfulTransactionRate × 5`); ekranda eşit görünen iki satıcı sıralamada da eşittir |
| Önbellek | Girişsiz isteklerin cevabı Redis'te 15 saniye tutulur (öneriyle kaydedildi — ⚠); anahtar süzgecin düzenlenmiş hâlinin özetidir. Önbelleğe bakmadan önce pazar yerinin açık olduğu ve ziyaretçinin ülkesi denetlenir (07 §13.1). Redis yoksa doğrudan veritabanına gidilir. "Satın al" önbelleğe hiç bakmaz; bayat liste en çok "artık satışta değil" mesajı üretir |
| Kötüye kullanım | Girişsiz liste uçlarına istek sınırı (07 §13.1) |

**Satıcı kimliği onaydan önce sızmaz.** Kimlik taşıyan alanlar pazar yerinin cevap sınıflarında **hiç tanımlı değildir**; sonradan silinmez, baştan yoktur.

| Yol | Kural |
|---|---|
| Kimlik | Dışarıya `MarketplaceAccount.PublicId` çıkar: rastgele GUID, `UserId`'den ya da SteamID'den türetilmez, sıralı üretilmez |
| Cevap ve hata | SteamID, `UserId`, eşya numarası (`assetId`), takas ve inceleme bağlantısı, eşya sertifikası, avatar adresi yoktur. Sertifika ve inceleme bağlantısı eşya numarasını içerdiği için satıcıya çıkar. **Tek istisna:** satıcı kendi envanterini ve kendi ilanlarını okurken kendi eşya numarasını alır, çünkü yayın isteği eşyayı onunla gösterir (07 §13.3) |
| Görünen ad | Sunucuda süzülür; ham ad cevaba konmaz |
| Resim | Yalnız ürünün Steam görseli (kişiye bağlı değildir). Satıcının avatarı yerine baş harfi. Avatar dosyası SteamID'yi bulmaya yaradığı için adresi de verilmez |
| Adres çubuğu | `listingId`, `PublicId`, `itemSlug`, `orderId`; hepsi rastgele ya da ürüne ait. Sipariş numarası (`SK-…`) rastgeledir, sıralı değildir: sıra, sipariş sayısını ele verirdi |
| Canlı güncelleme ve bildirim | Onaydan önce karşı tarafa ait hiçbir ad ya da kimlik taşımaz |
| Log | Pazar yeri istek loglarında sorgu metni (arama) yazılmaz. Steam sidecar bugün okuma hatalarını SteamID ile loglar; bu satırlara ilan, sipariş ya da `PublicId` eklenmez, pazar yeri loglarına da SteamID yazılmaz. Böylece tek bir log satırı ikisini birleştirmez. **P2P'den kalan istisna:** takas denetiminin istemcileri (`HttpSteamTradeHoldClient`, `HttpSteamAccountLimitedClient`) hata satırına SteamID yazar ve pazar yeri için de çalışır; satırda ilan, sipariş ve `PublicId` yoktur (backlog `TradeCheckClientLogsSteamId`) |
| Alıcı | Aynı kural satıcıya giden cevapta alıcı için geçerlidir |
| Onaydan sonra | Taraflar birbirinin Steam profilini `Transaction` üzerinden, bugünkü kuralla görür |

**Sınama:** sözleşme testi, girişsiz ve onay öncesi her pazar yeri cevabında 17 haneli SteamID kalıbı, `steamcommunity.com`, `assetId` ve avatar adresi arar; bulursa kalır.

### 12.12 Olaylar, Bildirim, Canlı Güncelleme, Ölçüm ve Alarm

Olaylar bugünkü outbox'tan geçer (§5.1); kayıt ile olay aynı veritabanı işlemindedir.

| Event | Yayınlayan | Sonuç |
|---|---|---|
| `MarketplaceOrderCreatedEvent` | Sipariş oluşturma | Satıcıya `MARKET_ORDER_RECEIVED` |
| `MarketplaceOrderApprovalReminderEvent` | `MarketplaceOrderDeadlineJob` | Satıcıya `MARKET_ORDER_APPROVAL_REMINDER` |
| `MarketplaceOrderConvertedEvent` | Satıcı onayı | Alıcıya `MARKET_ORDER_APPROVED`; ikinci bakış (§12.6). Bu işlemde P2P'nin `PAYMENT_WINDOW_OPEN` bildirimi gitmez, aynı haberi iki kez verirdi |
| `MarketplaceOrderClosedEvent` | Her kapanış | Alıcıya `MARKET_ORDER_CLOSED` (kendisi vazgeçtiyse gitmez); sayaçlar |
| `MarketplaceListingsHiddenEvent` | Cevapsızlık, gizli envanter, satış yasağı, satıcı incelemesi, hesap koşulu | Satıcıya `MARKET_LISTINGS_HIDDEN`. Ağ kaynaklı ve satıcının kendi yaptığı gizlenmede yayınlanmaz |
| `MarketplaceListingExpiringEvent` | `MarketplaceListingLifetimeJob` | Satıcıya `MARKET_LISTING_EXPIRING` |
| `MarketplaceReviewOpenedEvent` | Yayın, fiyat denetimi, sipariş anındaki yüksek hacim | Yöneticilere `ADMIN_MARKET_REVIEW_PENDING`; ilan incelemesinde satıcıya `MARKET_LISTING_IN_REVIEW` |
| `MarketplaceReviewResolvedEvent` | Yönetici kararı, ilan kaldırma | Satıcıya sonuç bildirimi (06 §9.8) |
| `MarketplacePayoutQueuedEvent` | `MarketplacePayoutReleaseJob` | Satıcıya `MARKET_PAYOUT_QUEUED` (sipariş başına bir kez) |
| `MarketplaceCapacityAlertEvent` | `MarketplaceCapacityJob`, kesinleşme payı işi | Yöneticilere `ADMIN_MARKET_CAPACITY_ALERT` |

**Durum (T183):** on olay (`Skinora.Shared.Events`) ve "Sonuç" sütunundaki bildirimlerin tüketicileri kodda. Sayaçlar yayınlayan işlemin içinde yazılır, tüketicide değil (T194); ikinci bakış T195'tedir. Yayınlayan görevin uyacağı kurallar (öneriyle kaydedildi — ⚠):

- Olay `IOutboxService.PublishAsync` ile, kaydı yazan `SaveChanges`'in içinde yayınlanır. Bir olay bir haberdir: "bir kez" kuralını yayınlayan tutar, tüketici yalnız aynı `EventId`'nin tekrarını eler.
- Satıcıya giden sipariş olaylarında alıcının kimliği, alıcıya giden kapanış olayında satıcının kimliği alan olarak **yoktur** ve eklenmez. `ItemName` ürünün Steam pazar adıdır, eşyanın isim etiketi asla değildir: etiket sahibinin yazdığı serbest metindir.
- `MarketplaceOrderClosedEvent` nedeni süzülmeden taşır; alıcıya gidecek metni 07 §13.7 tablosuna göre tüketici seçer. Satıcının hesap durumundan gelen bütün nedenler harfi harfine aynı metni verir. Sıradaki teklifin yalnız fiyatı taşınır.
- `MarketplaceListingsHiddenReason` kapalı listedir: ağ nedeni ve satıcının kendi yaptığı gizlenme değer olarak yoktur.
- **Gizlenme olayını kim yayınlar (T191):** nedeni yazan kod, yazdığı veritabanı işleminde `ListingsHiddenNotices.AnnounceAsync`'i çağırır. O an satışta ilanı olmayan satıcıya ve pazar yeri kapalıyken olay çıkmaz. Aynı neden sürerken ikinci olay çıkmaz; neden bitip yeniden başlarsa çıkar. Nedenler birbirini susturmaz: hesabı askıda olan satıcının envanteri de gizlenirse onu ayrıca duyar, çünkü askı kalkınca ilanları açmak için yapması gereken iş odur (öneriyle kaydedildi — ⚠).

| Neden | Ne zaman | Durum |
|---|---|---|
| `INVENTORY_PRIVATE` | Gizli envanterin **ilk** okunduğu an | Yapıldı (T191) |
| `ACCOUNT_CONDITION` | Takas uygunluğu "uygun"dan "uygun değil"e dönünce, hesap askıya alınınca ya da işaretlenince. Üçü satıcı için **tek nedendir**: yalnız o an sürenlerin en erken başlayanı olay çıkarır (`AccountConditionNotices`), sıra ve olayların geç dağıtılması sonucu değiştirmez. Askıyı ve işareti var olan P2P olaylarının pazar yeri tüketicisi (`HiddenByAccountConditionConsumer`) çevirir; koşul o arada kalktıysa olay çıkmaz, hatası P2P'nin aynı olaydaki bildirimini durdurmaz | Yapıldı (T191) |
| `NO_RESPONSE`, `SALES_BAN` | Cevapsızlık dönemi açılınca; satış yasağı başlayınca, bekleyen siparişler kapandıktan **sonra** (bütün ilanları siparişte olan satıcı da duysun diye), bitiş zamanıyla. Yüksek hacim kapanışında da sıra budur | Yapıldı (T194) |
| `SELLER_REVIEW` | Yüksek hacim kuralı satıcı incelemesini açınca, incelemeyi satıcıya bağlayan işlemde (`ISellerVolumeRule`, §12.3.1). Ayrı nedendir; inceleme sürerken soran sonraki satın almalar olay çıkarmaz | Yapıldı (T192; T191 tek kapıya bağladı). Kuralı soran "Satın al" T193'tedir |

  Mobile Authenticator'ın kapatılması bildirim üretmez: bilgi yalnız kullanıcının kendi isteğinde yenilenir, neden panelde görünür (öneriyle kaydedildi — ⚠).
- `MarketplaceCapacityAlertEvent` yöneticinin gelen kutusuyla birlikte `admin-money-alarm-raised` alarmını da çaldırır (`kind = notifications.market-capacity-alert-admin`). Aynı koşula ayrıca Grafana kuralı yazılmaz, yoksa iki kez bildirilir. Sağlayıcı kotası, takılan ödeme, sonucu belirsiz gönderim ve yaptırımlı hedef bu olaya girmez; kendi alarmları vardır.
- Bildirim metninin nedene göre değişen cümleleri alıcının dilinde `MarketplaceNotificationPhrases` kaynaklarından gelir; dört dil testle zorlanır.

**Canlı güncelleme:** onaydan önce oda `market-order:{orderId}`; yalnız siparişin iki tarafı ve yetkili yönetici katılır. Yük yalnız evre, kalan süre ve kapanış metninin kodudur; `ACCOUNT_RESTRICTED` karşı tarafa genel kodla gider. Dönüşümden sonra aynı kimlikle bugünkü `tx:{id}` odası kullanılır. Liste sayfalarına canlı güncelleme yoktur (15 saniyelik önbellek yeter).

**Ölçümler (Prometheus, ağ etiketiyle):** ödenmemiş toplam ve sınırı, kullanılan pay ve payı, en eski bekleyen ödemenin yaşı, iade payı, TRON sipariş tavanı doluluğu, onay bekleyen sipariş sayısı, kapanış nedeni sayacı (T194: `skinora_backend_market_orders_closed_total`, etiketler `reason` ve `network`; kapanış olayından sayılır, yinelenen olay iki sayılır), onay süresi, Steam okumaları (sınıf ve sonuç; Steam servisinde), "yoğun" cevabı (işlem türüne göre; T186: `skinora_backend_market_steam_read_results_total`, `operation` = `publish` / `buy` / `approve` / `scan`, `result` = `busy` ve öteki sonuçlar; eksik olabilen liste `read_not_complete`), teslim taramasının en eski okuması, arka plan taramasının en eski satıcı yaşı, liste sorgusunun süresi (T189: `skinora_backend_market_list_query_seconds`, uç etiketiyle; önbellekten dönen cevap sayılmaz).

| Alarm | Koşul | Seviye |
|---|---|---|
| Ödeme uzun bekledi | Bir ödeme ya da yer bekleyen pazar yeri iadesi (§12.10'daki tanım; öneriyle kaydedildi — ⚠) `marketplace.payout_wait_alarm_hours` (72) saattir sırada; bekleme nedeniyle birlikte, iade olduğu yazılır. Ortak tavanda bekleyen P2P satırları da sayılır (§12.10 "Tavanda bekleyen"; öneriyle kaydedildi — ⚠). T204 gelene kadar P2P bekleyişini T203'ün basit alarmı gösterir: ağ başına tavanda en uzun bekleme ölçümü 72 saati aşarsa çalar; T204'te bu satırla birleşir | Para |
| Ödeme kaydı olmayan iade | İade istenen `PAYMENT_RECEIVED` işlemde kabul edilmiş ödeme satırı yok (§12.7); iki kanalda (öneriyle kaydedildi — ⚠). P2P'de T176 ile çalışıyor: yönetici gelen kutusu (`REFUND_WITHOUT_ACCEPTED_PAYMENT` koduyla) + `admin-money-alarm-raised` | Para |
| Karar verilemeyen ödeme | Kesinleşmiş ödemeye 10 turda karar verilemedi (§12.7); satır başına bir kez. T176 ile çalışıyor: yönetici gelen kutusu (`REFUND_BLOCKED:PaymentUndecided`) + `admin-money-alarm-raised` | Para |
| Takılan ödeme | Toplama ya da ödeme kaydı kesin gitmemiş hâlde `FAILED`; yeri geri alındı (§12.10) | Para |
| Sonucu belirsiz gönderim | Pazar yerinin damga almış, hash'i olmayan ve gitmiş olabilecek satırı 30 dakikadır çözülmedi; `PENDING` ya da `FAILED`, iki ağda da (öneriyle kaydedildi — ⚠). TRON'da satır `FAILED` olduğu anda T172t'nin alarmı ayrıca çıkar. Satır elle çözülene kadar yeri tutar (§12.10 "Yolda", "Belirsiz gönderimin çözümü") | Para |
| Ağ kuyrukla kapandı | `QueueClosedAt` yazıldı | Para |
| Sıra ilerlemiyor | 30 dakikadır hiçbir ödemeye yer açılmadı; oysa yer var, ya da yeri yalnız yönetici onayı bekleyen P2P ödemeleri veya gidemeyen satırlar tutuyor (§12.10). Alarm nedeni yazar | Para |
| Kesinleşme beklemesi uzadı | §12.7 | Para |
| Paydan büyük satış mümkün | En yüksek işlem tutarı > pay, ya da en yüksek işlem tutarı > ortak tavan (P2P için de; §12.10) | Para |
| Onay bekleyen birikti | Yönetici onayı bekleyen pazar yeri ödemelerinin toplamı bir günlük payı aştı; satıcılar onay yüzünden bekliyor (§12.10) | Para |
| Yaptırımlı hedef adres | Çıkmayı bekleyen ödeme ya da iadenin hedefi yaptırım listesinde; satır bekletiliyor (§12.6). P2P'de yapıldı (T177): kural `outbound-destination-sanctioned`, satır başına bir alarm | Para |
| Ödeme zamanı bilinmiyor | Tutarı yeterli kesinleşmiş ödemenin `BlockTime`'ı yok ve satır ödeme süresinden sonra kaydedildi, yönetici kararı bekliyor (§12.7) | Para |
| Ödeme kesinleşmedi | Görülen ödeme (`DETECTED`) payın bitişinden 60 dakika sonra hâlâ kesinleşmedi (§12.7) | Para |
| Sağlayıcı kotası | Eşik ve kaynak 08 §11.7. İki ağda da var (Ethereum T180 ile: `ethereum-quota-projection`, `ethereum-quota-rejections`) | Para |
| Kabul edilmeyen bildirim | Ethereum servisinin gelen transfer bildirimini backend kalıcı reddetti ya da düşürdü (08 §11.4). Yapıldı (T198): kural `ethereum-monitor-refused-events`; iki kanalda, servis yeniden başlayana kadar sürer. Değersiz token'ın reddi sayılır, alarm çalmaz (⚠ öneri, 2026-12-30). TRON'unki T221'de | Para |
| Yanlış ağın servisi | İlerleme ya da tavan sorusuna başka ağın servisi cevap verdi (08 §11.5). Yapıldı (T198): `admin-money-alarm-raised`, `kind = blockchain.service-wrong-network` | Para |
| İlan takılı | Bitmiş işlemin ilanı 15 dakikadır `RESERVED` | Warning |

**İzleme (S23):** pazar yeri sayfaları ve düğmeleri `TelemetryCatalog`'a eklenir; arama metni kaydedilmez (02 §24.8). T208 `/market`, `/private-sale` ve dokuz düğmeyi ekledi; seçilen kategori de kaydedilmez. T209 ürün ve satıcı sayfalarını ve on bir düğmeyi ekledi; seçilen süzgeç ve sıralama kaydedilmez (`data-track-detail` boş).

**Ön yüz sunucusunun istekleri (T208, ⚠ GÜVENLİK):** pazar yeri sayfası sunucuda çizilirken MK1 ve MK2, ziyaretçinin IP'si ve ülkesiyle sorulur; yoksa bütün ziyaretçiler ön yüzün tek IP'siyle sayılır ve ülke engeli işlemezdi (öneriyle kaydedildi — ⚠). Zincir Cloudflare → nginx → ön yüz → arka uçtur. Ön yüz yalnız nginx'in **ezerek** yazdığı `X-Real-IP` ve `X-Country-Code`'a, o da yalnız `TRUST_PROXY_HEADERS=true` iken bakar; tarayıcıdan gelen öteki başlıklar taşınmaz (`frontend/src/lib/market/server/visitorHeaders.ts`). Pazar yeri açık mı bilgisi (tema, menü) bütün site için bellekte tutulur (öneriyle kaydedildi — ⚠): 15 saniyeden sonra yeniden sorulur, aynı anda tek soru gider ve sayfalar cevabı beklemeden eldeki bilgiyle çizilir. Okunamazsa 5 saniye yeniden sorulmaz. **60 saniyeden eski bilgi kullanılmaz:** sayfa yeni cevabı en çok yarım saniye bekler, gelmezse pazar yeri kapalı sayılır. Yani kapatma, trafik varken yaklaşık 15 saniyede, arka uç okunamıyorken ya da site sessizken en geç 60 saniyede tema ve menüye yansır (arka ucun kendi 15 saniyelik önbelleği buna eklenir, 07 §13.4). Pazar yeri sayfalarının kendisi ve ülke engeli bu belleğe bakmaz, her seferinde sorar. Başarı koduyla gelen ama beklenen alanları taşımayan gövde "okunamadı" sayılır. MK3 ve MK4 de aynı yolla sorulur (T209). MK2, MK3 ve MK4'ün gövdesi sayfaya **alan alan kopyalanır** (`frontend/src/lib/market/access.ts`): arka uç yanlışlıkla SteamID, avatar ya da `assetId` yollasa bile ilk HTML'e ve sayfa içi gezinme yanıtına geçmez. Sunucu kimin baktığını bilmediği için girişli kullanıcının kendi ilanı tarayıcının ikinci sorgusuyla işaretlenir.

### 12.13 Açma ve Kapatma

Tek ayar: `marketplace.enabled` (06 §9.7), kapalı başlar. Sunucuda her pazar yeri isteği ayarı veritabanından okur.

| Kapalıyken | Davranış |
|---|---|
| Liste, ürün, satıcı profili, yeni ilan, fiyat değişikliği, yeni sipariş | "Pazar yeri şu an kapalı" |
| İlan kaldırma, satıcı paneli | Açık (04 §7.8; T191). Süresi dolan ilan da kapanmaya devam eder |
| Onay bekleyen siparişler | Kapatma isteği önce ayarı commit eder, sonra siparişleri `Id` sırasıyla, her birini kendi veritabanı işleminde kapatır (`MARKETPLACE_CLOSED`). Yarıda kalırsa ya da o anda yeni bir sipariş oluşuyorsa geride kalan sipariş onaylanamaz (§12.6) ve `MarketplaceOrderDeadlineJob` onu 30 saniye içinde kapatır (bu son adım yapıldı, T194; kapatma isteği T207) |
| Onaylanmış siparişler | Ödeme, teslim, mutabakat, ödeme sırası, kesinleşme payı işleri **çalışmaya devam eder** |
| Arka plan taraması ve fiyat işi | Durur |
| P2P | Aynı. §12.2'deki değişiklikler ayara bakmaz; açıkken ve kapalıyken aynı kod çalışır |

**Açmanın ön koşulları** (ayar kaydedilirken denetlenir; eksikse reddedilir): en az bir ağ açık; pazar yerinin Steam fiyat kaynağı açık (02 §24.2); TRON açıksa sipariş tavanı 0'dan büyük. **Elle doğrulanan ön koşullar:** T172t birleşti (karşılandı: PR #429, 2026-12-28); backlog `HeldPaymentNeverReprocessed` kapandı (T176); backlog `SanctionsScanMissesPinnedAddresses` kapandı (karşılandı: T177, sipariş tarafı T194); backlog `FailedOutboundRowRetryTool` kapandı (⚠ PARA; yoksa takılan ödemenin çıkışı yoktur, §12.10; yönetici önerisi — ⚠); backlog `HeldPayoutConfirmationNeverCompletes` kapandı (T178; dondurulmuşken zincirde onaylanan ödeme işlemi tamamlamıyordu: ilan `RESERVED`'de, tutar "ödenmiş ama gitmemiş" toplamda kalırdı; yönetici önerisi — ⚠); backlog `PostCancelRearmOnlyOnBackendStart` kapandı (T178; iptal sonrası izleme servis yeniden başlayınca durabiliyordu; pazar yerinde iptal sayısı artacağı için ön koşuldur; öneriyle kaydedildi — ⚠); mutabakat bütün adresleri kapsıyor; Ethereum bakiye mutabakatı 6 saatte bire çekildi ve kota alarmı kuruldu (üçü de kodda: T180; sunucuda da kurulu olmalı ve `.env`'deki eski aralık değiştirilmiş olmalı, DEPLOY_RUNBOOK §K.10; proje sahibi kararı, 2026-12-27; 02 §24.7, 08 §11.6). **TRON'u açmadan önce ayrıca:** backlog `TronRefundAfterSweepFromDeposit` kapandı (karşılandı: T220); backlog `EventIndexGuessNotPersisted` kapandı (karşılandı: T220; ⚠ PARA: aynı transfer iki satır olursa ikincisi "ikinci tam ödeme" gibi iade edilirdi; `RefundSourcePaymentId` tekilliği bunu durdurmaz, çünkü kaynak satır farklıdır; yönetici önerisi — ⚠); TRON servisinin gönderim günlüğü çalışıyor (görev T222; backlog `TronTransientExhaustionMayDoublePay`); TRON izleme kapasitesi büyütüldü.

**Açılıştan önce proje sahibine sorulacaklar:**

| Soru | Neden sahibindir |
|---|---|
| Yaptırımlı adrese gidecek para ne kadar bekletilir, sonunda ne olur? | Hukuki yönü var; sistem yalnız bekletir, başka adrese göndermez (§12.6) |
| Alıcının SteamID'sinin işlemde kaldığını yazan `/privacy` ve pazar yerini kapsayan `/terms` metni ne zaman yürürlüğe girer? | Hukuki metindir; taslağı T208 yazar, yürürlüğe koyma sahibin kararıdır. Deneme yayınında pazar yeri açılmadan önce alınır (görev T218) |
| Teslimi sonradan geri alınan satışın "eşyayı göndermedin" sayılması | Satıcının ölçüsünü etkiler (§12.3.1) |
| İade eşiğinin altında kalan para platformda kalır mı, ne kadar süre? | Alıcının parasıdır. Sistem günde bir yeniden tartar, ama ücret hiç düşmezse para sipariş adresinde süresiz kalır (§12.7) |
| Steam okuma kapasitesi açılış için yeterli mi? | Bugünkü oturumsuz yolla dakikada en çok bir yeni alıcı taşınır (hesap; 02 §24.7). İkinci okuma hesabı satıcı envanterinin yükünü alır, alıcının takas denetimini almaz; kazancı ölçülmeden bilinmez (08 §11.2, Ö9) |

**Cevaplanan sorular (2026-12-27):**

| Soru | Cevap | Uygulayan |
|---|---|---|
| Ethereum kotası: ücretli plan mı, 6 saatlik mutabakat mı, ayrı sağlayıcı hesabı mı? | **Sahip kararı:** ücretsiz planda kalınır, bakiye mutabakatı 6 saatte bir çalışır (iki kanal birlikte). Kota %80 alarmı gelince ücretli plan yeniden sorulur. T180 ile yapıldı | T180 |
| P2P ödemesi de ortak tavanda beklesin mi, tavan büyütülsün mü? | **Sahip kararı:** P2P satıcı ödemesi de sırada bekler, tavan (ağ başına 24 saatte 9.000 USDT) büyütülmez (§12.10) | T201, T203, T204; ekranlar T212, T213, T215 |
| Belirsiz gönderim için "gönderilmedi" beyanı aracı yapılsın mı? | **Sahip kararı:** yapılmaz; alarm, yer tutma ve elle çözüm (§12.10) | T179 (yordam yazıldı: DEPLOY_RUNBOOK §S) |
| Zamanı belirsiz ödemede tek yöneticinin kararı yeterli mi? | Tek yönetici, zorunlu not ve denetim kaydı yeter (öneriyle kaydedildi — ⚠; §12.7, 07 AD65) | T200, T213 |

**Sahibin kararı (2026-12-27) — ikinci Steam okuma hesabı:** pazar yerinin envanter okumaları için sahibin sağladığı ikinci bir Steam hesabı kullanılır. Bugünkü okuma hesabı teslim, mutabakat ve ödeme doğrulamasında kalır; pazar yerinin envanter yükü ona binmez. İkinci hesap engellenir, kapanır ya da oturumu düşerse girişsiz okumaya dönülür, para tarafı etkilenmez. Ayrı çıkış adresi yalnız yedek seçenektir. Kurallar ve ölçülmemiş noktalar 08 §11.2; açılıştan önceki ölçüm 08 §11.10, Ö9. Steam servisinde kodda (T187); hesabın kurulumu DEPLOY_RUNBOOK §Q.8.

### 12.14 07 ve 08'deki Karşılıkları

| Konu | Yer |
|---|---|
| Pazar yeri uçları, hata kodları, tekrar gelen istek | 07 §13.4–§13.8 |
| P2P işlem açmanın yeni ret kodu, var olan uçlara etkisi | 07 §13.9 |
| Satıcı adını süzme, kimlik alanlarının alan alan dökümü | 07 §13.2, §13.3 |
| İstek sınırları (`GET /users/:steamId` dahil) | 07 §13.1 |
| `market-order` odasının mesajları | 07 §13.10 |
| S32 uçları, `VIEW_MARKET` / `MANAGE_MARKET`; ödeme onayı ve ödeme zamanı kararı | 07 §13.8 |
| "Yoğun" cevabı ve kişi başına okuma sınırı | 07 §13.1, §13.7 |
| Envanter kuyruğunun sınıfları ve sınırı, engelin ayırt edilmesi | 08 §11.2, §11.3 |
| "Okunup teslim edilmiş son kesinleşmiş blok zamanı" | 08 §11.4 |
| İmza servisinin tavan ve kalanı bildirmesi, onay bekleyen kayıt | 08 §11.5 |
| Ethereum mutabakat sıklığı, kota hesabı ve alarmı | 08 §11.6, §11.7 |
| Günlük defter mutabakatının yükü | 08 §11.8 |
| Pazar yerinin Steam fiyat istemcisi | 08 §11.9 |

---

*Skinora — Technical Architecture v3.20*
