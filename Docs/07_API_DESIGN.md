# Skinora — API Design

**Versiyon: v4.67** | **Bağımlılıklar:** `02_PRODUCT_REQUIREMENTS.md`, `03_USER_FLOWS.md`, `04_UI_SPECS.md`, `05_TECHNICAL_ARCHITECTURE.md`, `06_DATA_MODEL.md`, `10_MVP_SCOPE.md` | **Son güncelleme:** 2027-01-01 — T194: §13.7 MK23 ve MK24 kodda; §9.24 liste taraması onay bekleyen siparişleri de kapatır. · Değişiklik geçmişi: [DOC_CHANGELOG.md](DOC_CHANGELOG.md#07_api_designmd)

---

## İçindekiler

1. [Genel Bakış](#1-genel-bakış)
2. [Konvansiyonlar](#2-konvansiyonlar)
3. [Traceability Matrix](#3-traceability-matrix)
4. [Auth Endpoints](#4-auth-endpoints)
5. [Users Endpoints](#5-users-endpoints)
6. [Steam Endpoints](#6-steam-endpoints)
7. [Transaction Endpoints](#7-transaction-endpoints)
8. [Notification Endpoints](#8-notification-endpoints)
9. [Admin Endpoints](#9-admin-endpoints)
10. [Platform Endpoints](#10-platform-endpoints)
11. [SignalR Hubs](#11-signalr-hubs)
12. [GAP Kararları](#12-gap-kararları)
13. [Pazar Yeri Uçları (hedef)](#13-pazar-yeri-uçları-hedef)

---

## 1. Genel Bakış

Bu doküman, Skinora platformunun frontend-backend API iletişimini tanımlar. Tüm endpoint'ler UI spesifikasyonlarından (04) ve kullanıcı akışlarından (03) türetilmiştir.

### 1.1 Özet

| Kategori | Endpoint Sayısı |
|----------|----------------|
| Auth | 9 |
| Users | 18 |
| Webhooks | 1 |
| Steam | 1 |
| Transactions | 14 |
| Notifications | 4 |
| Admin | 45 |
| Platform | 2 |
| **Toplam REST** | **94** |
| SignalR Hub | 2 |
| **Genel Toplam** | **96** |
| Pazar yeri (MK1–MK4, T189) | 4 |
| **Toplam REST** | **93** |
| SignalR Hub | 2 |
| **Genel Toplam** | **95** |

> Pazar yerinin öteki uçları (MK5–MK24, AD52–AD65; §13) kodda olmadığı için bu sayıya girmez.

### 1.2 Base URL

```
https://getskinora.com/api/v1/
```

Versioning: URL prefix tabanlı (05 §2.2).

### 1.3 Ağ Boyutu — F8 Hedef Sözleşmesi (11 §F8; T141)

Bugünkü API tek ağlıdır: hiçbir istek ağ taşımaz ve `payment.network` makine değeridir (`"TRON"` / `"ETHEREUM"`; etiket ve gezgin bağlantısı istemcide üretilir — T156). F8 hedefinde ağ, sözleşmenin açık bir alanıdır. Aşağıdaki kurallar ilgili uç bölümlerindeki "F8 hedefi" notlarıyla bağlanır; biçim (alan adları, hata kodları) T141 yapımcı önerisidir (öneriyle kaydedildi — ⚠) (11 §F8 "F8 veri modeli ve API biçimi").

| Konu | Hedef sözleşme | Görev |
|---|---|---|
| Değer kümesi | `network`: `"TRON"` \| `"ETHEREUM"` (06 §2.25 — enum T145'te kodda). Token alanı (`stablecoin`) yalnız `"USDT"` kabul eder (11 §F8 K2); `"USDC"` → 400 `VALIDATION_ERROR` | T145 ✓ (enum), T166 ✓ |
| Kullanıcı adresleri | §5.3 / §5.4 gövdesi `network` alır; doğrulayıcı ağa göre seçilir (TRON base58check; EVM `0x` + 40 hex, karışık harfte EIP-55 sağlaması zorunlu, tümü küçük harfte gövdede `confirmLowercase: true` zorunlu — yoksa 400 `INVALID_WALLET_ADDRESS`). Cooldown ve `X-ReAuth-Token` ağ başına işler. §5.1 `GET /users/me` yanıtı `wallets: [{ network, type: "PAYOUT" \| "REFUND", address, changedAt }]` döner. **Uygulandı (T146):** `network` verilmezse `TRON` (arayüz ağ seçimini T156'da getirene kadar bugünkü istemci çalışsın diye; tanınmayan değer 400 `VALIDATION_ERROR`) (öneriyle kaydedildi — ⚠); onay kuralı tümü **büyük** harfli adrese de uygulanır — tek harfli girdide sağlama kanıtı yoktur (11 §F8 T145 kararı iv) (öneriyle kaydedildi — ⚠); ayrıntılar §5.3 | T146 ✓ |
| İlan oluşturma (§7.2) | Gövde `acceptedNetworks: ["TRON", "ETHEREUM"]` taşır (en az bir, tekrarsız). Her ağ için profilde ödeme adresi olmalı; yoksa 422 `SELLER_WALLET_ADDRESS_MISSING` + `details.network`. Ağın ödeme adresi cooldown'daysa 422 `PAYOUT_ADDRESS_COOLDOWN_ACTIVE` + `details.network`. **Uygulandı (T147):** alan verilmezse `["TRON"]` (öneriyle kaydedildi — ⚠); boş liste, tekrar ya da tanınmayan değer 400 `VALIDATION_ERROR`; ağın biçim/yaptırım hatası da `details.network` taşır; servisi olmayan ya da donmuş ağ 503 `NETWORK_UNAVAILABLE` + `details.network` (öneriyle kaydedildi — ⚠) | T147 ✓ |
| Form parametreleri (§7.4) | `supportedStablecoins: ["USDT"]`; `supportedNetworks`: yeni işlem için açık olan ağlar (sağlık dondurmasındaki ağ listede yer almaz). **`supportedNetworks` uygulandı (T148):** servisi yapılandırılmış ∧ sağlık dondurmasında olmayan ağlar, enum sırasıyla | T148 ✓, T147, T166 |
| Kabul (§7.6) | Gövde `network` taşır (zorunlu; ilanın `acceptedNetworks`'ünden biri — değilse 422 `NETWORK_NOT_ACCEPTED`; ağ o an dondurulmuşsa 503 `NETWORK_UNAVAILABLE`). `refundWalletAddress` o ağın doğrulayıcısından geçer. TRON seçilirse ağ ücreti satırı bu anda sabitlenir; yanıt `network`, `networkFeeAmount`, `totalAmount` döner. **Uygulandı (T147):** `network` verilmezse `TRON` (bugünkü istemci için — öneriyle kaydedildi — ⚠); iki hata da `details.network` taşır; "açık" T148'in `IBlockchainNetworkAvailability`'sidir (servisi yapılandırılmış ∧ sağlık dondurmasında değil — `supportedNetworks` ile aynı kaynak); yanıt `network` ve `totalAmount` döner. **Uygulandı (T149):** ücret satırı kabulü reddedebilecek her kuraldan sonra okunur ve kabulle aynı kayıtta yazılır; yanıt `networkFeeAmount` taşır (TRON'da satır, Ethereum'da `"0.00"`), `totalAmount` satırı içerir; tahmin alınamazsa ağ başına yedek yazılır ve kabul beklemez (08 §3.1a) | T147 ✓, T149 ✓ |
| İşlem detayı (§7.5) | Kabulden önce `acceptedNetworks` ve ağ başına teklif: `networkQuotes: [{ network, networkFeeAmount, totalAmount }]` (alıcıya ağ seçerken ücret farkı — TRON'da tahmini ağ ücreti, Ethereum'da `"0.00"`). Kabulden sonra `network`, `networkFeeAmount`; `payment.network` makine değeri olur (`"TRON"`/`"ETHEREUM"`), gösterim etiketi ve gezgin bağlantısı (Tronscan / Etherscan) istemcide ağa göre üretilir. `refund.refundAddress` reddedilen ödeme iadelerinde de alıcının iade adresidir (K9). **Uygulandı (T147):** `acceptedNetworks`, `networkQuotes` (yalnız taraflar ve aday alıcı; herkese açık kısa biçimde yok), `network`; K9 iade yönlendirmesi. `payment.network` şimdilik ağa göre gösterim metnidir (`"Tron (TRC-20)"` / `"Ethereum (ERC-20)"`) — makine değerine geçiş arayüzle birlikte T156'da (öneriyle kaydedildi — ⚠); Ethereum depozit adresi EIP-55 gösterilir. **Uygulandı (T156):** `payment.network` makine değeridir (`"TRON"` / `"ETHEREUM"`) ve depozit satırının (`PaymentAddress.Network`) ağından okunur — adresin bulunduğu ağ, alıcının göndereceği ağdır (ayırıcı başka ağın depozitini vermez, T147 kararı xiii); etiket (`TRON (TRC-20)` / `Ethereum (ERC-20)`) ve gezgin (Tronscan / Etherscan) istemcide üretilir. **Uygulandı (T149):** `networkQuotes[].networkFeeAmount` TRON'da ağ ücreti satırının o anki değeri (kabulde aynı önbellekteki tahminden sabitlenir — 5 dk), Ethereum'da `"0.00"`; `networkQuotes[].totalAmount` = fiyat + komisyon + satır; kabulden sonra üst düzey `networkFeeAmount` (kabulde sabitlenen satır; T149 öncesi kabul edilmiş işlemde `"0.00"`) | T147 ✓, T149 ✓, T156 |
| Tutarlar | Para alanları bugünkü gibi ondalık metindir; alıcının ödeyeceği tutarlar (`totalAmount`, `networkQuotes[].totalAmount`, `networkFeeAmount`) 2 ondalıklıdır ve metin tutarın kendisidir — T144 bunu tek ağlı bugünkü sözleşmede uyguladı (§2.8, 06 §8.3); T149 ağ ücreti satırını 2 haneye **yukarı** yuvarlayarak ekledi | T144 ✓, T149 ✓ |
| Admin | İşlem listesi/detayı (§9.6/§9.7) `network` alanı ve filtresi taşır; ayarlar (§9.8) ağ başına anahtarları gösterir; dashboard ve cüzdan ekranları sıcak/soğuk/yakıt bakiyelerini ağ başına verir; yaptırım listesi (§9.23–§9.24) `network` değerleri `TRON`/`ETHEREUM` (✓ T145). **Uygulandı (T157):** §9.6 liste satırı ve §9.7 detay `network` taşır (kabulden önce `null`), §9.6 `network` süzgeci alır; cüzdan, bakiye, yakıt cüzdanı ve transferler §9.33 (AD38) ile ağ başına; sıcak→soğuk aktarım gövdesi `network` alır (§9.34); Ethereum giden satırı kapatma aracı §9.32 (öneriyle kaydedildi — ⚠) | T157 ✓, T145 |

---

## 2. Konvansiyonlar

### 2.1 URL Yapısı (K1)

| Kural | Örnek |
|-------|-------|
| Küçük harf, kebab-case | `/audit-logs`, `/sanctions/addresses` |
| Collection isimleri çoğul | `/transactions`, `/notifications` |
| Nested resource max 2 seviye | `/transactions/:id/disputes/:disputeId/escalate` |
| Aksiyon endpoint'leri fiil ile, POST method | `/accept`, `/cancel`, `/approve`, `/reject` |
| ID formatı GUID | `/transactions/550e8400-e29b-41d4-...` |
| Steam ID parametresi string | `/users/76561198012345678` |

### 2.2 HTTP Method Kullanımı (K2)

| Method | Kullanım |
|--------|----------|
| GET | Veri okuma, listeleme |
| POST | Kaynak oluşturma, iş aksiyonu tetikleme |
| PUT | Kaynak güncelleme |
| DELETE | Kaynak silme, bağlantı koparma |

PATCH kullanılmaz — MVP için PUT yeterli.

### 2.3 Authentication (K3)

| Konu | Karar |
|------|-------|
| Access token | JWT, `Authorization: Bearer <token>` header'ında |
| Refresh token | HttpOnly + Secure + SameSite=Strict cookie |
| Access token ömrü | 15 dakika |
| Token yenileme | `POST /api/v1/auth/refresh` — cookie'den refresh token okunur |
| Access token storage | JavaScript belleğinde (memory), cookie'ye yazılmaz |

**Public endpoint'ler (auth gerektirmeyen):** P1, P2, P3, A1, A2, T5 (public varyant), U5, MK1–MK4 (§13.1).

### 2.4 Response Envelope (K4)

Tüm response'lar aynı yapıda sarmalanır:

**Başarılı:**
```json
{
  "success": true,
  "data": { ... },
  "error": null,
  "traceId": "00-abc123..."
}
```

**Hatalı:**
```json
{
  "success": false,
  "data": null,
  "error": {
    "code": "VALIDATION_ERROR",
    "message": "Giriş verileri geçersiz.",
    "details": {
      "price": ["İşlem tutarı minimum 10 USDT olmalıdır"]
    }
  },
  "traceId": "00-def456..."
}
```

| Field | Tip | Her zaman var | Açıklama |
|-------|-----|---------------|----------|
| `success` | boolean | Evet | `true` / `false` |
| `data` | object \| null | Evet | Başarılıysa veri, hatalıysa `null` |
| `error` | object \| null | Evet | Başarılıysa `null`, hatalıysa hata detayı |
| `error.code` | string | Hata varsa | Makine-okunabilir hata kodu |
| `error.message` | string | Hata varsa | İnsan-okunabilir mesaj (lokalize edilebilir) |
| `error.details` | object \| null | Hata varsa | Validation: field → mesaj listesi. Diğerlerinde `null` |
| `traceId` | string | Evet | İstek takip ID'si |

Backend: `ApiResponse<T>` generic wrapper + global action filter.

### 2.5 HTTP Status Kodları (K5)

| Kod | Kullanım |
|-----|----------|
| 200 | Başarılı GET, PUT, aksiyon POST'ları |
| 201 | Kaynak oluşturma (POST) — `Location` header ile |
| 400 | Validation hatası |
| 401 | Kimlik doğrulama gerekli |
| 403 | Yetki yok — ayrıca `TOS_NOT_ACCEPTED`: hesap Kullanım Şartları + 18+ beyanını kabul etmeden yetkili uçlar reddedilir (T166, §4.4) |
| 404 | Kaynak bulunamadı |
| 409 | Conflict (geçersiz state geçişi, duplicate) |
| 422 | İş kuralı ihlali |
| 429 | Rate limit aşıldı |
| 500 | Sunucu hatası |

**Not:** 204 kullanılmaz — tutarlılık için 200 + boş envelope döner.

### 2.6 Pagination (K6)

**Request:** `?page=1&pageSize=20`

| Param | Varsayılan | Min | Max |
|-------|-----------|-----|-----|
| `page` | 1 | 1 | — |
| `pageSize` | 20 | 1 | 100 |

**Response (`data` içinde):**
```json
{
  "items": [ ... ],
  "totalCount": 142,
  "page": 1,
  "pageSize": 20
}
```

### 2.7 Filtering & Sorting (K7)

| Konu | Karar |
|------|-------|
| Filtre | Query param: `?status=COMPLETED&stablecoin=USDT` |
| Çoklu değer | Virgülle: `?status=COMPLETED,CANCELLED_TIMEOUT` (OR) |
| Çoklu filtre | AND birleşim |
| Tarih aralığı | `dateFrom`, `dateTo` — ISO 8601 |
| Tutar aralığı | `minAmount`, `maxAmount` |
| Metin arama | `search` |
| Sıralama | `?sortBy=createdAt&sortOrder=desc` |
| Varsayılan sıralama | `createdAt desc` |
| Geçersiz param | Yok sayılır (hata dönmez) |

### 2.8 JSON Naming (K8)

| Konu | Karar |
|------|-------|
| Property isimleri | camelCase (`transactionId`, `createdAt`) |
| Enum değerleri | UPPER_SNAKE_CASE (`CANCELLED_ADMIN`, `PRICE_DEVIATION`) — 06 ile birebir |
| Tarih formatı | ISO 8601 UTC (`2026-03-16T14:32:00Z`) |
| Null handling | `null` döner, field gizlenmez |
| Para tutarları | String, 2 ondalık (`"100.00"`). **Alıcının ödeyeceği tutarlar** (`price`, `commissionAmount`, `totalAmount`, `payment.expectedAmount`; F8'de `networkFeeAmount`) T144'ten beri **tam 2 ondalıklıdır**: komisyon kuruşa aşağı kesilir (02 §5, 06 §8.3), metin tutarın kendisidir ve ödeme doğrulaması tam bu değeri bekler. Bu alanlar yuvarlanmaz — T144 öncesi kalmış bir satırda daha fazla hane varsa tam gösterilir (`"10.761"`, 06 §8.3 "Mevcut veri"). Zincirden ölçülen bilgi tutarları (gas fee, iade net tutarı, payout dökümü) gösterimde 2 haneye yuvarlanır |

### 2.9 Rate Limiting (K9)

**Response header'ları (her istekte):**
```
X-RateLimit-Limit: 60
X-RateLimit-Remaining: 58
X-RateLimit-Reset: 1710600000
```

**Aşıldığında:** 429 + `Retry-After` header.

**Limitler:**

| Grup | Pencere | Limit |
|------|---------|-------|
| Auth (login, refresh) | 1 dk | 10 |
| Okuma (GET) — kullanıcı | 1 dk | 60 |
| Yazma (POST/PUT/DELETE) — kullanıcı | 1 dk | 20 |
| Steam inventory | 1 dk | 5 |
| Admin okuma | 1 dk | 120 |
| Admin yazma | 1 dk | 30 |
| Public | 1 dk | 30 |
| Ziyaret ölçümü (P4, T172s) — IP başına | 1 dk | 120 |
| Pazar yeri okuma (`market-read`, T189) — girişliyse kullanıcı, değilse IP | 1 dk | 60 |
| Pazar yeri Steam (`market-steam`, T189; MK6, MK8 ve MK12 kullanır, T190) — kullanıcı | 1 dk | 10 |
| Herkese açık profil (U5, `public-profile`, T189) | 1 dk | Girişsiz IP başına 10, girişli kişi başına 30 |

Son üç grupta IPv6 ziyaretçi tek adresiyle değil /64 ağıyla sayılır: bir ev bağlantısının o kadar adresi vardır (öneriyle kaydedildi — ⚠).

> **P4 istisnası:** limit aşıldığında ve sayaç deposu erişilemezken cevap yine 204'tür ve yukarıdaki header'lar yazılmaz (§10.4).

### 2.10 İç Tutarlılık (K10)

| Kural | Açıklama |
|-------|----------|
| Tarih field isimleri | 06 ile birebir: `createdAt`, `updatedAt`, `completedAt`, `cancelledAt` |
| ID field isimleri | 06 FK ile birebir: `transactionId`, `sellerId`, `buyerId` |
| Enum değerleri | 06 §2 ile birebir aynı string |
| Cüzdan adresleri | Her zaman tam adres, maskeleme frontend'in işi |
| Para tutarları | Her zaman 2 ondalık (ödenecek alanların istisnası §2.8): `"100.00"`; ödenecek tutarlarda metin tutarın kendisidir (T144 — §2.8) |

> **İstisna:** API response field isimleri kullanıcı perspektifinden anlamlı isimler kullanabilir, doğrudan DB entity field adlarını yansıtmak zorunda değildir. Örneğin 06'daki TRON `PAYOUT` `UserWalletAddress.Address` (T146 öncesi `User.DefaultPayoutAddress`) API'de `sellerWalletAddress` olarak döner. Eşleştirme semantik düzeyde yapılır — aynı kavramı temsil eden field'lar farklı isimlenebilir.

---

## 3. Traceability Matrix

### 3.1 İleri İzlenebilirlik: Ekranlar → Endpoint'ler

| Ekran | Veri (GET) | Aksiyon (POST/PUT/DELETE) |
|-------|-----------|--------------------------|
| S01 | P1, P2 | — |
| S02 | A1, A2 | A3 |
| S03 | — | U17 (A7 otomatik tetiklenir) |
| S05 | T1, U2, N2 | — |
| S06 | S1, T3, T4 | T2 |
| S07 | T5, T5a, P3 | T6, T6a, T6b, T6c, T7, T8, T9, T10, T11 |
| S08 | U1, P3 | U3, U4, A5, A6 |
| S09 | U5 | — |
| S10 | U6 | U7, U8, U9, U10, U10b, U11, U12, U13, U14, U15, U16, U17 |
| S11 | N1 | N3, N4 |
| S12 | AD1 | — |
| S13 | AD2 | — |
| S14 | AD3 | AD4, AD5 |
| S15 | AD6 | — |
| S16 | AD7 | AD4, AD5, AD19, AD19b, AD19c |
| S17 | AD8 | AD9 |
| S19 | AD11, AD15 | AD12, AD13, AD14, AD17 |
| S20 | AD16, AD16b | — |
| S21 | AD18 | — |
| S23 | AD43–AD51 | — |

> **Hedef (pazar yeri):** S24–S32 ve 03 §13 akışlarının uçları §13.11'dedir.

**Ekrana bağlı olmayan endpoint'ler:**

| Endpoint | Açıklama |
|----------|----------|
| A8 | Logout — tüm authenticated sayfalardaki header'dan tetiklenir |
| A9 | Token refresh — auth interceptor tarafından otomatik çağrılır |
| W1 | Telegram webhook — Telegram sunucuları tarafından çağrılır, kullanıcı ekranıyla ilişkisi yok |
| P4 | Ziyaret ölçümü — `/admin` ve `/dev` dışındaki her sayfadan arka planda (T172s) |

### 3.2 İleri İzlenebilirlik: Akışlar → Endpoint'ler

| Akış (03) | Endpoint'ler |
|-----------|-------------|
| §2.1 Satıcı giriş/kayıt | A1, A2, A3, A4, A8, A9 |
| §2.1 Trade URL kaydı + MA kontrolü | U17, A7 |
| §2.2 İşlem başlatma | T3, T4, S1, T2 |
| §2.3 Satıcı hazırlık onayı | T6a, T5 (real-time: RT1) |
| §2.4 Satıcıya ödeme | T5, T11 (real-time: RT1) |
| §2.5 Satıcı iptal | T7 |
| §3.1 Alıcı giriş | A1, A2, A3 |
| §3.2 İşlemi kabul | T6 |
| §3.3 Alıcı iptal | T7 |
| §3.4 Ödeme gönderme | T5 (real-time: RT1) |
| §3.5 Item teslimi ve doğrulanması | T6b, T5 (real-time: RT1) |
| §4.1-4.5 Timeout akışları | T5 (real-time: RT1) |
| §5.1-5.4 Ödeme edge case | T5 (real-time: RT1) |
| §6.1-6.3 Dispute | T8, T9 |
| §6.4 Admin eskalasyonu | T10 |
| §7.1-7.4 Fraud/flag | T5 (FLAGGED state), AD2, AD3, AD4, AD5 |
| §8.1 Admin giriş | AD1 |
| §8.2 Flag inceleme | AD2, AD3, AD4, AD5 |
| §8.3 İşlem listesi | AD6, AD7 |
| §8.4 Parametre yönetimi | AD8, AD9 |
| §8.6 Rol yönetimi | AD11, AD12, AD13, AD14, AD15, AD17 |
| §9.1-9.2 Cüzdan yönetimi | U3, U4, A5, A6 |
| §9.3 Profil görüntüleme | U1, U5 |
| §10.1-10.2 Hesap yönetimi | U13, U14 |
| §11a.3 Sanctions screening | AD19b, AD19c (otomatik tetikleme), AD22, AD23, AD24 (admin liste yönetimi) |
| §12 Bildirimler | N1, N2, N3, N4 (real-time: RT2) |
| Telegram webhook | W1 (dış tetikleme — 08 §5.2) |

### 3.3 Geri İzlenebilirlik: Endpoint → Kaynaklar

Tüm endpoint'lerin en az bir ekran (04), akış (03) veya dış tetikleme kaynağı mevcuttur. Kaynaksız endpoint yoktur.

---

## 4. Auth Endpoints

### 4.1 Genel Auth Akışı

```
Kullanıcı                Frontend              Backend                Steam
  │                        │                      │                     │
  │── "Giriş Yap" tıkla ─→│                      │                     │
  │                        │── GET /auth/steam ──→│                     │
  │                        │                      │── 302 redirect ───→│
  │                        │                      │←── callback ────────│
  │                        │←── redirect + cookie │                     │
  │                        │── POST /auth/refresh →│                     │
  │                        │←── accessToken ───────│                     │
```

### 4.2 A1 — `GET /auth/steam`

**Amaç:** Steam OpenID authentication başlatma.

| Konu | Değer |
|------|-------|
| Auth | Public |
| Davranış | 302 redirect → Steam OpenID |

**Query Params:**

| Param | Zorunlu | Açıklama |
|-------|---------|----------|
| `returnUrl` | Hayır | Login sonrası frontend URL. Varsayılan: `/dashboard` |

**`returnUrl` güvenlik kuralları:**
- Yalnızca relative path kabul edilir (`/dashboard`, `/transactions/guid`). Absolute URL reddedilir.
- Protocol-relative (`//evil.com`) ve dış domain URL'leri reddedilir.
- Geçersiz değer → varsayılan `/dashboard` kullanılır, hata dönmez.

Backend Steam OpenID URL'ini oluşturur, `returnUrl`'i doğruladıktan sonra state'e kaydeder, 302 redirect.

**Hatalar:**
- Steam erişilemezse → redirect: `/auth/callback?error=steam_unavailable`
- Brute force koruması (05 §6.3): Belirli sayıda başarısız login denemesi sonrası geçici kilitleme → redirect: `/auth/callback?error=temporarily_locked&retryAfter=300`

### 4.3 A2 — `GET /auth/steam/callback`

**Amaç:** Steam callback. Token üretir, frontend'e yönlendirir.

| Konu | Değer |
|------|-------|
| Auth | Public (Steam callback) |
| Davranış | Doğrula → cookie set → redirect |

**Akış:**

1. Steam OpenID yanıtını doğrular
2. Kullanıcı arar:
   - **Yeni** → Hesap oluştur → redirect: `/auth/callback?status=new_user`
   - **Mevcut** → redirect: `/auth/callback?status=success`
3. Refresh token üretir, HttpOnly cookie set eder
4. `returnUrl` varsa query param olarak ekler

**Cookie:**
```
Set-Cookie: refreshToken=...; HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth; Max-Age=604800
```

**Frontend `/auth/callback` sayfası:**
- `status=success` → `POST /auth/refresh` → `returnUrl` veya `/dashboard`
- `status=new_user` → `POST /auth/refresh` → access token → ToS modal → `POST /auth/tos/accept` → dashboard
- `error=*` → Hata mesajı + "Tekrar Dene"

**Hatalar:** Redirect ile: `?error=auth_failed`, `?error=account_banned`

### 4.4 A3 — `POST /auth/tos/accept`

**Amaç:** Terms of Service kabul + 18+ yaş beyanı (ilk kayıt **veya versiyon değişiminde yeniden kabul**). Tek adımda ToS kabul ve soft yaş gate self-attestation (02 §21.1, 03 §11a.2).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Request:**
```json
{ "tosVersion": "1.0", "ageOver18": true }
```

| Field | Açıklama |
|-------|----------|
| `tosVersion` | Kabul edilen ToS versiyonu (maks. 20 karakter) |
| `ageOver18` | 18+ yaş self-attestation — `false` veya eksik ise 400 |

**Response (200) `data`:**
```json
{ "accepted": true, "acceptedAt": "2026-03-16T14:32:00Z" }
```

**Versiyon davranışı (WP11 — T30 reprompt):** İstenen `tosVersion` kullanıcının kayıtlı `tosAcceptedVersion`'ından **farklıysa** (ilk kabul veya versiyon yükseltme) kabul kaydedilir/güncellenir; `tosAcceptedVersion` + `tosAcceptedAt` yeniden damgalanır, ilk kabuldeki 18+ beyanı (`ageConfirmedAt`) **korunur**. İstenen versiyon **aynı** ise 409 döner (gerçek mükerrer). İstemci, mevcut sürümle eşleşmeyen kabulde re-prompt eder (`tosAcceptedVersion` `/auth/me`'den okunur, §4.5).

**Hatalar:** 409 `TOS_ALREADY_ACCEPTED` (yalnızca **aynı** versiyon yeniden gönderildiğinde **ve** hesap kabul kuralını zaten karşılıyorsa — aşağıya bkz.), 400 `VALIDATION_ERROR` (ageOver18 false/eksik veya tosVersion eksik)

**Sunucu tarafı zorunluluk (T166):** kabul yalnız istemcinin modalına bırakılmaz. Hesap **iki damgayı birden** (`tosAcceptedAt` + `ageConfirmedAt`) taşımadıkça yetki gerektiren her uç 403 `TOS_NOT_ACCEPTED` döner (rolden bağımsız; adminler de Steam hesabıdır). Kapsam dışı: (a) anonim uçlar; (b) oturum yüzeyi (`/auth/*` — `me`, `tos/accept`, `refresh`, `logout`, `steam/re-verify`, `check-authenticator`), çünkü kabul etmemiş hesap durumunu okuyabilmeli, kabul edebilmeli ve çıkış yapabilmelidir; (c) **T168'den beri** hesap yaşam döngüsünün iki ucu — `POST /users/me/deactivate` (U13) ve `DELETE /users/me` (U14, §5.17), çünkü şartları kabul etmeyen kullanıcı hesabını kapatabilmeli ve silebilmelidir (KVKK silme hakkı; DEFERRED_BACKLOG `TosNotAcceptedAccountCannotSelfDelete`, öneriyle kaydedildi — ⚠ GÜVENLİK/HUKUK). Muafiyet uç başınadır: `/users/me` altındaki diğer her uç kapıda kalır; iki ucun kendi kuralları (aktif işlem yokken, silmede birebir `SİL`) aynen geçerlidir. **Sürüm zorunlu tutulmaz** — yeni sürümde yeniden onay istemcide kalır (WP11); sunucunun yetkili "geçerli sürüm" bilgisi yoktur ve uydurulması iki tarafın ayrıştığı anda tüm hesapları kilitlerdi (öneriyle kaydedildi — ⚠ GÜVENLİK; T168'de yeniden ele alındı ve değişmedi: şirket bilgisi eklenip taslak etiketi kalktığında istemcinin `NEXT_PUBLIC_TOS_VERSION` değeri artırılır ve her hesaptan yeniden onay istenir). İstemcinin onay penceresi her iki modda (ilk kabul ve yeni sürümün yeniden onayı) "Şartları kabul etmiyorum" → hesabı kapat / sil yolunu gösterir (T168 düzeltme turu): pencere tam ekrandır ve ayarlar sayfasını da örter, yeni sürümü kabul etmeyen hesabın başka çıkışı yoktur; sunucu U13/U14'ü iki durumda da kabul eder (ilkinde muafiyetle, ikincisinde sürüm zorunlu olmadığı için). Yalnız ToS damgası olup 18+ damgası olmayan hesap (T30 öncesi kabul) aynı sürümü yeniden gönderdiğinde 409 değil 200 alır ve beyan tamamlanır — aksi hâlde çıkışı olmayan bir kilit oluşurdu. SignalR hub'ları (§11) MVC dışında olduğu için bu kapının dışındadır; yalnız hesabın kendi işlem/bildirim olaylarını iter ve kapıdan geçmemiş bir hesabın işlemi olamaz.

### 4.5 A4 — `GET /auth/me`

**Amaç:** Mevcut oturum bilgisi. Frontend sayfa yüklemesinde çağırır.

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{
  "id": "guid",
  "steamId": "76561198012345678",
  "displayName": "PlayerOne",
  "avatarUrl": "https://steamcdn.../abc.jpg",
  "mobileAuthenticatorActive": true,
  "tosAccepted": true,
  "tosAcceptedVersion": "1.0",
  "role": "user",
  "language": "tr",
  "hasSellerWallet": true,
  "hasRefundWallet": false,
  "createdAt": "2026-03-10T08:00:00Z",
  "isSuspended": false,
  "permissions": []
}
```

| Field | Açıklama |
|-------|----------|
| `role` | `"user"` veya `"admin"` — routing kararı |
| `mobileAuthenticatorActive` | İşlem başlatma kontrolü |
| `tosAccepted` | `false` → ToS modal. **T166:** `true` yalnız hesap hem ToS'u kabul etmiş hem 18+ beyanını vermişse (§4.4 sunucu kapısıyla aynı kural) — yani `false` tam olarak "yetkili uçlar 403 `TOS_NOT_ACCEPTED` döner" demektir |
| `tosAcceptedVersion` | Kabul edilen ToS versiyonu (`null` = hiç kabul edilmemiş). İstemci mevcut sürümle karşılaştırır; uyuşmazsa re-prompt (WP11/T30, §4.4) |
| `isSuspended` | `true` → kısıtlı oturum (SuspendedHeader + S03d), fon-akışı mutation'ları reddedilir (T105a, 02 §14.0, 03 §2.1) |
| `hasSellerWallet` / `hasRefundWallet` | Kullanıcının **herhangi bir ağda** kayıtlı ödeme / iade adresi var mı (T146 — adresler ağ başına, §5.1 `wallets[]`). Hangi ağın ilanda kullanılabileceği bu bayrakla değil, ağ başına kontrolle belirlenir (T147: §7.2 kabul edilen her ağın adresini ayrı denetler) (öneriyle kaydedildi — ⚠) |
| `permissions` | Token'ın taşıdığı admin yetki anahtarları (§9.11 kataloğu). İstemci **yalnız görünürlük** için kullanır — hangi admin yüzeyinin gösterileceğine karar verir; yetkilendirmenin yetkili kaynağı her uçtaki `Permission:<KEY>` policy'sidir ve 403 döndürmeye devam eder. Non-admin için `[]`. **Süper admin için de `[]`** — `PermissionAuthorizationHandler` role üzerinden kısa devre yaptığı için süper admine hiç Permission claim'i üretilmez; istemci bu listeyi harfi harfine okumaz, `super_admin` rolünü "hepsine sahip" sayar (WP2c) |

### 4.6 A5 — `POST /auth/steam/re-verify`

**Amaç:** Güvenlik-kritik işlemler için Steam re-auth başlatma (cüzdan değişikliği).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Request:**
```json
{ "purpose": "wallet_change", "returnUrl": "/profile" }
```

**Response (200) `data`:**
```json
{ "steamAuthUrl": "https://steamcommunity.com/openid/login?..." }
```

Frontend `window.location.href` ile yönlendirir.

### 4.7 A6 — `GET /auth/steam/re-verify/callback`

**Amaç:** Re-verify callback. ReAuth token üretir.

| Konu | Değer |
|------|-------|
| Auth | Public (Steam callback) |
| Davranış | Doğrula → reAuthToken üret → redirect |

**Akış:**
1. Steam yanıtını doğrular
2. Steam ID mevcut oturumla eşleşiyor mu kontrol eder
3. ReAuth token üretir (5 dk TTL, tek kullanımlık)
4. Redirect: `{returnUrl}?reAuthToken=xyz123` — `returnUrl` A5 request'indeki değer (aynı güvenlik kuralları: yalnızca relative path, varsayılan `/profile`)

Frontend wallet update'te header'a ekler: `X-ReAuth-Token: xyz123`

**Güvenlik mitigasyonları (query param token taşıma):**
- Frontend callback sonrası `history.replaceState()` ile URL'den token'ı anında temizler
- Token backend'de kullanıldıktan sonra anında invalidate edilir (tek kullanımlık)
- `Referrer-Policy: same-origin` header zorunlu — token dış sitelere sızmaz

**Hatalar:** Redirect ile: `?error=re_verify_failed`, `?error=steam_id_mismatch`

### 4.8 A7 — `POST /auth/check-authenticator`

**Amaç:** Steam Mobile Authenticator durumu kontrolü.

| Konu | Değer |
|------|-------|
| Auth | Authenticated |
| Çağrı zamanı | **Trade URL kaydı sırasında** (login'de değil). `GetTradeHoldDurations` endpoint'i `trade_offer_access_token` gerektirir — bu token trade URL'den parse edilir (08 §2.2). Bu nedenle A7, trade URL kayıt endpoint'i (U17) içinde otomatik tetiklenir. |

**Request body:**
```json
{ "tradeOfferAccessToken": "abc123xyz" }
```

**Response (200) `data`:**
```json
{ "active": true }
```

```json
{ "active": false, "setupGuideUrl": "https://help.steampowered.com/..." }
```

Steam sidecar üzerinden yapılır (05 §3.2). Steam API yanıt vermezse trade URL kaydı pending state'e alınır (08 §8 fallback kuralı).

### 4.9 A8 — `POST /auth/logout`

**Amaç:** Oturum sonlandırma.

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:** `null`

Davranış: Refresh token silinir, cookie temizlenir (`Set-Cookie: refreshToken=; Max-Age=0`).

### 4.10 A9 — `POST /auth/refresh`

**Amaç:** Access token yenileme.

| Konu | Değer |
|------|-------|
| Auth | Refresh cookie (HttpOnly) |

**Response (200) `data`:**
```json
{ "accessToken": "eyJhbGciOiJIUzI1NiIs...", "expiresIn": 900 }
```

| Field | Açıklama |
|-------|----------|
| `expiresIn` | Token ömrü (saniye) — 900 = 15 dk |

**Hatalar:** 401 `REFRESH_TOKEN_MISSING`, 401 `REFRESH_TOKEN_INVALID`, 401 `REFRESH_TOKEN_EXPIRED`

---

## 5. Users Endpoints

### 5.1 U1 — `GET /users/me`

**Amaç:** Kendi profil sayfası verisi (S08).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{
  "id": "guid",
  "steamId": "76561198012345678",
  "displayName": "PlayerOne",
  "avatarUrl": "https://steamcdn.../abc.jpg",
  "accountAge": "6 ay",
  "createdAt": "2025-09-16T08:00:00Z",
  "reputationScore": 4.8,
  "completedTransactionCount": 24,
  "successfulTransactionRate": 0.96,
  "cancelRate": 0.04,
  "sellerWalletAddress": "TXyz1234567890abcdef1234567890ab",
  "refundWalletAddress": "TAbcdef1234567890abcdef12345678cd",
  "mobileAuthenticatorActive": true,
  "steamTradeUrl": "https://steamcommunity.com/tradeoffer/new/?partner=123456789&token=AbCdEfGh",
  "wallets": [
    { "network": "TRON", "type": "PAYOUT", "address": "TXyz1234567890abcdef1234567890ab", "changedAt": "2026-03-01T10:00:00Z" },
    { "network": "TRON", "type": "REFUND", "address": "TAbcdef1234567890abcdef12345678cd", "changedAt": null },
    { "network": "ETHEREUM", "type": "PAYOUT", "address": "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed", "changedAt": "2026-10-18T09:00:00Z" }
  ]
}
```

`sellerWalletAddress` / `refundWalletAddress`: Tam adres, `null` ise tanımlanmamış. **T146'dan beri yalnız TRON adresleridir** — bugünkü istemci için korunur; ağ başına bütün adresler `wallets[]`'tadır.

`wallets` *(T146)*: kayıtlı her adres, ağ başına ve tür başına bir giriş (06 §3.1a); sıra TRON → ETHEREUM, her ağda `PAYOUT` → `REFUND`. `address` gösterim biçimindedir (06 §1.4): Ethereum adresi EIP-55 karışık harfle, TRON adresi olduğu gibi. `changedAt` son değişiklik — o ağ ve türün cooldown başlangıcı; değişiklik takibinden önce kaydedilmiş, taşınmış adreste ve *(T172i)* kullanıcının o türdeki ilk adresinde (hiç değişmedi) `null`.

`steamTradeUrl` *(v3.0 — T119a)*: §5.16a ile kaydedilmiş normalize trade URL; kaydedilmemişse `null`. Salt okunur — yazma yolu yalnız §5.16a'dır. §7.6 kabul formundaki zorunlu `steamTradeUrl` alanının ön-doldurma kaynağıdır.

### 5.2 U2 — `GET /users/me/stats`

**Amaç:** Dashboard hızlı istatistikleri (S05).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{
  "completedTransactionCount": 24,
  "successfulTransactionRate": 0.96,
  "reputationScore": 4.8
}
```

> **Kanal (T181, §13.9):** `completedTransactionCount` yalnız P2P işlemleridir. `successfulTransactionRate` ve `reputationScore` iki kanalı birlikte sayar (02 §24.1).

### 5.3 U3 — `PUT /users/me/wallet/seller`

**Amaç:** Satıcı ödeme adresi kaydet/güncelle (S08).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |
| Ek Auth | O ağda mevcut adres varsa **ya da (T147) başka bir ağda aynı türde adres varsa** `X-ReAuth-Token` header zorunlu |

**Request:**
```json
{ "walletAddress": "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed", "network": "ETHEREUM", "confirmLowercase": false }
```

| Alan | Açıklama |
|------|----------|
| `walletAddress` | Kaydedilecek adres. Kırpılmaz — boşluk içeren girdi geçersizdir |
| `network` *(T146)* | `"TRON"` \| `"ETHEREUM"` (06 §2.25; büyük/küçük harfe duyarlı enum adı). **Verilmezse `TRON`** — ağ seçimi arayüze T156'da gelene kadar bugünkü gövde (`{ walletAddress }`) aynı çalışır (öneriyle kaydedildi — ⚠). Başka bir değer (ör. `"tron"`, `"TRC-20"`) → 400 `VALIDATION_ERROR` |
| `confirmLowercase` *(T146)* | Kullanıcının ikinci onayı: EIP-55 sağlaması taşımayan (tümü küçük ya da tümü büyük harfli) Ethereum adresi yalnız `true` ile kaydedilir. TRON'da ve sağlamalı adreste etkisizdir; geçersiz bir adresi kurtarmaz |

**Doğrulama:** `walletAddress` merkezi doğrulama pipeline'ından geçer (02 §12.3): (1) **ağın** format geçerliliği — TRON: base58check (`T` ile başlar, 34 karakter, 0x41 sürüm baytı ve SHA-256 sağlaması; T146 öncesi yalnız alfabe/uzunluk/önek bakılıyordu); Ethereum: `0x` + 40 hex, karışık harfte EIP-55 sağlaması zorunlu, tek harfte `confirmLowercase: true` zorunlu; (2) **o ağın** yaptırım listesinde tarama (06 §3.25). Geçersiz veya yaptırımlı adres → ilgili hata. Adres kanonik biçimde saklanır (06 §1.4 — Ethereum küçük harf).

**Ağ başına kurallar (T146):** adres, `X-ReAuth-Token` gereği, cooldown (`wallet.payout_address_cooldown_hours`) ve geçmiş satırı ağ başınadır. Bir ağda ilk kez adres kaydetmek de, kullanıcının başka bir ağda aynı türde adresi varsa yeniden onay ister (T147 — ele geçirilmiş oturum ikinci bir ödeme hedefi ekleyemesin; 11 §F8 T146 kararı xv); o türde hiç adresi olmayan kullanıcının ilk kaydı onaysızdır. Bir ağın adresini değiştirmek yalnız o ağın cooldown'unu başlatır. **İlk adres cooldown başlatmaz (T172i):** 02 §12.3 cooldown'u "değişiklik sonrası" kurar; kullanıcının o türde **hiçbir ağda** adresi yokken yaptığı ilk kayıt bir değişiklik değildir, `changedAt` `null` kalır ve satıcı ilk ilanını hemen açabilir (önceden her yeni satıcı ilk ilanı için 24 saat bekliyordu — 422 `PAYOUT_ADDRESS_COOLDOWN_ACTIVE`). Muafiyet yeniden onay muafiyetiyle aynı koşuldur; yeniden onay isteyen her kayıt — adres değiştirme, aynı adresi yeniden kaydetme, başka bir ağda aynı türün ilk adresi (T147 xv) — cooldown'u yine başlatır. Aynı adresin farklı harf yazımı (Ethereum) değişiklik sayılmaz — geçmiş satırı yazılmaz. Format ve onay kontrolü `X-ReAuth-Token` tüketilmeden **önce** yapılır: onay isteyen 400 yanıtı tek kullanımlık token'ı yakmaz, istemci aynı token'la `confirmLowercase: true` gönderir.

**Response (200) `data`:**
```json
{
  "walletAddress": "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed",
  "network": "ETHEREUM",
  "updatedAt": "2026-03-16T14:32:00Z",
  "activeTransactionsUsingOldAddress": 2,
  "checksumVerified": true
}
```

`walletAddress`: kaydedilen adresin gösterim biçimi (Ethereum EIP-55, TRON olduğu gibi). `network`: adresin ağı (T146). `updatedAt`: adresin kaydedildiği an — o ağın cooldown başlangıcı (T172i: türünün ilk adresinde cooldown başlamaz, `updatedAt` yalnız kayıt anıdır). `activeTransactionsUsingOldAddress`: aynı ağ ve türdeki eski adresle devam eden işlem sayısı (03 §9.2/6). `checksumVerified` *(T146)*: girdiyi bir sağlama korudu mu — TRON base58check ve karışık harfli EIP-55'te `true`, `confirmLowercase` ile kabul edilen tek harfli Ethereum adresinde `false`.

**400 `INVALID_WALLET_ADDRESS` `error.details`** *(T146)*: `{ "network": "ETHEREUM", "reason": "CHECKSUM_CONFIRMATION_REQUIRED", "requiresConfirmation": true }`. `reason`: `INVALID_FORMAT` (ağın biçimi değil), `CHECKSUM_MISMATCH` (biçim doğru, sağlama yanlış — TRON base58check ya da karışık harfli EIP-55), `CHECKSUM_CONFIRMATION_REQUIRED` (tek harfli Ethereum adresi, `confirmLowercase` yok). `requiresConfirmation` yalnız sonuncusunda `true` — istemci kullanıcıya adresi yeniden gösterip onay ister ve `confirmLowercase: true` ile tekrar gönderir (02 §12.1 "yanlış adres koruması").

**Hatalar:** 400 `VALIDATION_ERROR` (gövde yok, tanınmayan `network`), 400 `INVALID_WALLET_ADDRESS`, 403 `SANCTIONS_MATCH`, 403 `RE_AUTH_REQUIRED`, 403 `RE_AUTH_TOKEN_INVALID`

### 5.4 U4 — `PUT /users/me/wallet/refund`

**Amaç:** Alıcı iade adresi kaydet/güncelle (S08). U3 ile aynı yapı (aynı gövde — `walletAddress`, `network`, `confirmLowercase` —, aynı doğrulama pipeline'ı: ağın formatı + o ağın sanctions screening'i, aynı yanıt ve hatalar). Cooldown anahtarı `wallet.refund_address_cooldown_hours`; ağ başınadır (T146). İşlem kabulünde (§7.6) iade cooldown'u alıcının **işlemin ağındaki** iade adresinden okunur (T147 — seçilen ağ).

### 5.5 U5 — `GET /users/:steamId`

> **İstek sınırı (T189, §13.1):** girişsizde IP başına dakikada 10, girişlide kişi başına 30. Cevap değişmedi.

**Amaç:** Public profil (S09, S07 C04 user card).

| Konu | Değer |
|------|-------|
| Auth | Public |

**Response (200) `data`:**
```json
{
  "steamId": "76561198012345678",
  "displayName": "PlayerOne",
  "avatarUrl": "https://steamcdn.../abc.jpg",
  "accountAge": "6 ay",
  "reputationScore": 4.8,
  "completedTransactionCount": 24,
  "successfulTransactionRate": 0.96
}
```

**API'de döndürülmez:** cüzdan adresi, iptal oranı, ayarlar. **Frontend'de gösterilmez:** tam Steam ID (URL path parametresi olarak zaten biliniyor, API response'ta döner ancak frontend UI'da göstermez — 04 §7.5).

**Hatalar:** 404 `USER_NOT_FOUND`

### 5.6 U6 — `GET /users/me/settings`

**Amaç:** Hesap ayarları sayfası (S10).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{
  "language": "tr",
  "notifications": {
    "email": { "enabled": true, "address": "user@example.com", "verified": true, "available": true },
    "telegram": { "enabled": true, "connected": true, "username": "@playerone", "available": true },
    "discord": { "enabled": false, "connected": true, "username": "PlayerOne#1234", "available": false },
    "platform": { "enabled": true, "canDisable": false }
  }
}
```

`platform.canDisable`: Her zaman `false` — kapatılamaz (04 §7.6).

`available` (T165): kurulum o kanaldan gönderim yapabiliyor mu. `false` = kanal kapalı (`Provider=disabled` — üretimde Discord, proje sahibi kararı 2026-10-21) ya da sağlayıcısının sırrı eksik ("misconfigured", DEPLOY_RUNBOOK §P.1). `false` iken açma (U7 `enabled: true`), bağlama (U9, U10) ve e-posta doğrulama kodu (U15) 409 `CHANNEL_UNAVAILABLE` döner; kapatma ve bağlantı kaldırma serbesttir; bu kanala bildirim teslimatı açılmaz (platform-içi bildirim her zaman yazılır).

### 5.7 U15 — `POST /users/me/settings/email/send-verification`

**Amaç:** Email doğrulama kodu gönderme (S10). Email adresi kaydedildikten sonra doğrulama gereklidir.

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{
  "sentTo": "u***@example.com",
  "expiresIn": 600
}
```

`expiresIn`: Kodun geçerlilik süresi (saniye) — 10 dk.

**Hatalar:** 422 `NO_EMAIL_SET` (email adresi henüz tanımlanmamış), 429 `VERIFICATION_COOLDOWN` (çok sık istek), 409 `CHANNEL_UNAVAILABLE` (e-posta bu kurulumda kullanılamıyor — §5.6 `available`, T165)

429 `VERIFICATION_COOLDOWN` yanıtı, §2.9'daki rate limit 429'u gibi **`Retry-After` header'ı** taşır: kalan bekleme saniye cinsinden, yukarı yuvarlanmış (cooldown sürerken `0` olmaz). Aynı sayı insan için `error.message` içinde de yazılıdır; iki değer aynı kaynaktan üretilir.

### 5.8 U16 — `POST /users/me/settings/email/verify`

**Amaç:** Email doğrulama kodunu onaylama (S10).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Request:**
```json
{ "code": "482910" }
```

**Response (200) `data`:**
```json
{ "verified": true, "verifiedAt": "2026-03-16T14:35:00Z" }
```

**Hatalar:** 400 `INVALID_VERIFICATION_CODE`, 422 `VERIFICATION_CODE_EXPIRED`, 422 `NO_EMAIL_SET`

### 5.9 U7 — `PUT /users/me/settings/notifications`


**Amaç:** Bildirim tercihleri güncelleme (S10).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Request:**
```json
{
  "email": { "enabled": true, "address": "new@example.com" },
  "telegram": { "enabled": false },
  "discord": { "enabled": true }
}
```

Sadece değiştirilen kanallar gönderilir.

**Response (200):** U6 ile aynı yapıda güncel settings.

**Hatalar:** 400 `VALIDATION_ERROR`, 422 `CHANNEL_NOT_CONNECTED`, 409 `CHANNEL_UNAVAILABLE` (`enabled: true` istenen kanal bu kurulumda kullanılamıyor — §5.6 `available`, T165; `enabled: false` ve yalnız adres değişikliği etkilenmez)

### 5.10 U8 — `PUT /users/me/settings/language`

**Amaç:** Dil tercihi güncelleme (S10).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Request:**
```json
{ "language": "en" }
```

Geçerli değerler: `en`, `zh`, `es`, `tr`

**Response (200) `data`:**
```json
{ "language": "en" }
```

### 5.11 U9 — `POST /users/me/settings/telegram/connect`

**Amaç:** Telegram bağlantısı başlatma (S10).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{
  "verificationCode": "SKN-482910",
  "botUrl": "https://t.me/SkinoraBot",
  "expiresIn": 300
}
```

Bot doğruladığında SignalR (RT2) ile `TelegramConnected` event'i push edilir.

**Hatalar:** 409 `CHANNEL_UNAVAILABLE` (Telegram bu kurulumda kullanılamıyor — §5.6 `available`, T165)

### 5.11b W1 — `POST /webhooks/telegram`

**Amaç:** Telegram Bot API webhook — Telegram'dan gelen update'leri alır (08 §5.2).

| Konu | Değer |
|------|-------|
| Auth | Telegram imzası doğrulaması (secret token header) |
| Kullanım | Telegram `/start` komutu ile kullanıcı-bot bağlantısını tamamlama |
| Çağıran | Telegram sunucuları (dış → platform) |

**Davranış:** Telegram update'i alınır → `/start {verificationCode}` komutu parse edilir → kod doğrulanır → kullanıcıya bağlanır → SignalR `TelegramConnected` push edilir.

**Güvenlik:** Telegram `X-Telegram-Bot-Api-Secret-Token` header'ı ile doğrulama (webhook set edilirken belirtilen secret ile eşleşme kontrolü).

### 5.12 U10 — `POST /users/me/settings/discord/connect`

**Amaç:** Discord OAuth bağlantısı başlatma (S10).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{ "discordAuthUrl": "https://discord.com/api/oauth2/authorize?..." }
```

Frontend bu URL'e yönlendirir.

**Hatalar:** 409 `CHANNEL_UNAVAILABLE` (Discord bu kurulumda kapalı — üretimde kapalı, §5.6 `available`, T165)

### 5.13 U10b — `GET /users/me/settings/discord/callback`

**Amaç:** Discord OAuth callback.

| Konu | Değer |
|------|-------|
| Auth | OAuth state correlation (aşağıda açıklanmıştır) |
| Davranış | Discord token al → kullanıcıya bağla → redirect |

**Auth detayı:** Refresh token cookie'si `Path=/api/v1/auth` ile sınırlı olduğundan bu path'e gönderilmez. Bunun yerine Discord OAuth `state` parametresine server-side session correlation token yazılır. Backend callback'te state'i doğrular, içindeki user ID ile mevcut kullanıcıyı bağlar. Bu yaklaşım aynı zamanda CSRF koruması sağlar.

Başarı: redirect `/settings?discord=connected` + SignalR `DiscordConnected` push.

**Hatalar:** Redirect: `?discord=error&reason=denied`, `?discord=error&reason=already_linked`

### 5.14 U11 — `DELETE /users/me/settings/telegram`

**Amaç:** Telegram bağlantısını kaldırma (S10).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:** `null`

Telegram bildirim tercihi otomatik `enabled: false` olur.

### 5.15 U12 — `DELETE /users/me/settings/discord`

**Amaç:** Discord bağlantısını kaldırma (S10). U11 ile aynı yapı.

### 5.16a U17 — `PUT /users/me/settings/steam/trade-url`

**Amaç:** Steam trade URL kaydetme + Mobile Authenticator doğrulaması (03 §2.1 adım 8, 08 §2.2).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Request:**
```json
{ "tradeUrl": "https://steamcommunity.com/tradeoffer/new/?partner=123456&token=abc123xyz" }
```

**Davranış:**
1. Trade URL parse edilir → `partner` ve `token` çıkarılır
2. `trade_offer_access_token` ile sidecar üzerinden `GetTradeHoldDurations` çağrısı yapılır (A7 otomatik tetiklenir)
3. MA aktif → trade URL kaydedilir, `User.MobileAuthenticatorVerified = true` (06 §3.1)
4. MA aktif değil → trade URL kaydedilir ama `MobileAuthenticatorVerified = false`, kullanıcıya uyarı döner — işlem başlatamaz

**Response (200) `data`:**
```json
{
  "tradeUrl": "https://steamcommunity.com/tradeoffer/new/?partner=123456&token=abc123xyz",
  "mobileAuthenticatorActive": true
}
```

```json
{
  "tradeUrl": "https://steamcommunity.com/tradeoffer/new/?partner=123456&token=abc123xyz",
  "mobileAuthenticatorActive": false,
  "setupGuideUrl": "https://help.steampowered.com/..."
}
```

**Steam API erişilemezse:** Trade URL kaydedilir ama MA doğrulaması pending state'e alınır. Kullanıcıya "MA doğrulaması bekliyor" bilgisi döner. API dönene kadar işlem başlatma bloke (08 §8 fallback kuralı).

**Hatalar:** 422 `INVALID_TRADE_URL` (parse edilemez), 503 `STEAM_API_UNAVAILABLE` (MA kontrolü pending)

### 5.17 U13 — `POST /users/me/deactivate`

**Amaç:** Hesap deaktif etme (S10, 03 §10.1).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{
  "deactivatedAt": "2026-03-16T14:32:00Z",
  "message": "Hesabınız deaktif edildi. Tekrar giriş yaparak aktif edebilirsiniz."
}
```

Oturum sonlandırılır.

**Hatalar:** 422 `HAS_ACTIVE_TRANSACTIONS`

### 5.17 U14 — `DELETE /users/me`

**Amaç:** Hesap kalıcı silme (S10, 03 §10.2).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Request:**
```json
{ "confirmation": "SİL" }
```

**Response (200) `data`:**
```json
{
  "deletedAt": "2026-03-16T14:32:00Z",
  "message": "Hesabınız silindi. Kişisel verileriniz temizlendi."
}
```

Kişisel veriler temizlenir, işlem geçmişi + AuditLog anonim korunur (03 §10.2). Oturum sonlandırılır.

**Hatalar:** 422 `HAS_ACTIVE_TRANSACTIONS`, 400 `VALIDATION_ERROR`

---

## 6. Steam Endpoints

### 6.1 S1 — `GET /steam/inventory`

**Amaç:** Satıcının Steam envanteri (S06 item picker).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |
| Rate Limit | 5/dk |

**Response (200) `data`:**
```json
{
  "items": [
    {
      "assetId": "27348562891",
      "name": "AK-47 | Redline",
      "type": "Rifle",
      "imageUrl": "https://steamcdn.../abc.png",
      "wear": "Field-Tested",
      "tradeable": true
    }
  ],
  "totalCount": 87,
  "tradeableCount": 62
}
```

`tradeable: false` → S06'da gri/devre dışı. `wear`: varsa string, yoksa `null`.

> **Not (T172g):** Bu uç item'ın izlenebilirliğini (Item Certificate) bildirmez; liste aynı kalır. İzi olmayan bir item'la ilan açma girişimi §7.2'de 422 `ITEM_NOT_TRACEABLE` ile reddedilir.

**Hatalar:** 503 `STEAM_UNAVAILABLE`, 422 `INVENTORY_PRIVATE`, 422 `INVENTORY_NOT_FOUND` *(2026-10-02 — hesabın CS2 envanteri hiç yok; Steam 401, 08 §2.3)*

> **`INVENTORY_NOT_FOUND` (P2P-InventoryUnauthorizedMapping, 2026-10-02):** Steam'in envanter ucu, hesabın bu uygulama için **hiç envanteri yoksa** 401 döner — gizlilikten önce gelir; boş ama var olan bir envanter 200 + `total_inventory_count: 0` döner (ölçüm: 08 §2.3). Durum kalıcıdır, hesap bir CS2 item'ı edinene kadar tekrar denemek düzeltmez; bu yüzden 503 `STEAM_UNAVAILABLE` değil, kendi koduyla 422 döner. Satıcıya söylenen: bu hesapta CS2 envanteri yok, item başka bir Steam hesabındaysa o hesapla giriş yapmalı. Aynı kod §7.2 ve §7.6a'da kullanılır. Teslimat kanıtı tarafında hiçbir şey değişmez: alıcının 401'i hâlâ "bilgi yok"tur, sıfır başlangıç sayımı yazılmaz (proje sahibi kararı: yalnız mesaj).

---

## 7. Transaction Endpoints

### 7.1 T1 — `GET /transactions`

**Amaç:** Kullanıcının işlem listesi (S05). Yalnız P2P işlemleri (T181, §13.9).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |
| Paginated | Evet |

**Query Params:**

| Param | Açıklama |
|-------|----------|
| `tab` | `active`, `completed`, `cancelled` |

**Tab → Status:**

| Tab | Status'ler |
|-----|-----------|
| `active` | Terminal olmayan tüm statüler: CREATED, ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED, FLAGGED |
| `completed` | COMPLETED |
| `cancelled` | CANCELLED_TIMEOUT, CANCELLED_SELLER, CANCELLED_BUYER, CANCELLED_ADMIN, REFUNDED |

> **Terminal statüler:** COMPLETED, CANCELLED_TIMEOUT, CANCELLED_SELLER, CANCELLED_BUYER, CANCELLED_ADMIN, REFUNDED. `active` sekmesi bunların dışında kalan tüm statüleri kapsar; üç sekmenin birleşimi 12 statünün tamamını verir ve kesişimleri boştur.
>
> **EMERGENCY_HOLD projection notu:** Backend'de EMERGENCY_HOLD bir `TransactionStatus` değeri değildir — herhangi bir aktif statü üzerine uygulanan dondurma overlay'idir (`Transaction.IsOnHold` bayrağı + `TimeoutFreezeReason = EMERGENCY_HOLD`, 05 §4.5, 06 §3.5). Bu yüzden **sekme filtresinde yer almaz**: filtre gerçek `Status` kolonu üzerinde çalışır, hold'daki satır alttaki gerçek statüsünün sekmesinde (`active`) listelenir. API response'ta ise `status: "EMERGENCY_HOLD"` olarak **computed status** sunulur; bu projection frontend'in hold durumunu ayrı bir durum gibi işlemesini sağlar. Backend gerçek statü `PreviousStatusBeforeHold` alanında korunur (03 satır 38, 05 §4.5).

**Response (200) `data.items[]`:**
```json
{
  "id": "guid",
  "itemName": "AK-47 | Redline",
  "itemImageUrl": "https://steamcdn.../abc.png",
  "status": "SELLER_CONFIRMED",
  "price": "100.00",
  "stablecoin": "USDT",
  "counterparty": {
    "steamId": "76561198099999999",
    "displayName": "BuyerPlayer",
    "avatarUrl": "https://steamcdn.../xyz.jpg"
  },
  "userRole": "seller",
  "activeTimeout": {
    "type": "payment",
    "expiresAt": "2026-03-16T18:00:00Z",
    "remainingSeconds": 7200,
    "warningThresholdPercent": 75
  },
  "createdAt": "2026-03-16T10:00:00Z"
}
```

`counterparty`: Karşı taraf, henüz alıcı yoksa `null`. `activeTimeout`: Aktif countdown, yoksa `null`.

`paymentIssue` *(T172i, isteğe bağlı)*: Satır hâlâ ödeme bekliyorken (`SELLER_CONFIRMED`, askıda değil) reddedilmiş bir ödeme geldiyse son olayın türü — §7.5 `paymentEvents[].type` değerlerinden biri (`INCORRECT_AMOUNT`, `WRONG_TOKEN`, …). Liste, iade edilmiş bir eksik ödemeyi düz "ödeme bekleniyor" ile karıştırmasın diye vardır; yoksa alan hiç dönmez. Kaynak ve kurallar §7.5 ile aynıdır (tek projeksiyon).

`itemAssetId` *(T172i, isteğe bağlı)*: İlandaki eşyanın Steam asset kimliği; **yalnız satıcı satırlarında** döner (alıcı satırında yok). Yeni işlem sihirbazı, açık ilandaki eşyayı seçilemez gösterir (aksi hâlde hata ancak son adımda `ITEM_ALREADY_LISTED` olarak geliyordu; tur Orta 14).

### 7.2 T2 — `POST /transactions`

> **Pazar yeri (§13.9; T184):** eşyanın satıcı onayı bekleyen siparişi varsa 422 `ITEM_HAS_MARKET_ORDER` + `details.orderId`; satıştaki eşyanın ilanı aynı işlemde kapanır ve cevap `closedListingId` taşır. İlan yoksa bu alan hiç dönmez.

**Amaç:** Yeni işlem oluşturma (S06, 03 §2.2).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Request:**
```json
{
  "itemAssetId": "27348562891",
  "stablecoin": "USDT",
  "price": "100.00",
  "paymentTimeoutHours": 24,
  "buyerIdentificationMethod": "STEAM_ID",
  "buyerSteamId": "76561198099999999"
}
```

| Field | Zorunlu | Açıklama |
|-------|---------|----------|
| `itemAssetId` | Evet | Steam asset ID |
| `stablecoin` | Evet | Yalnız `USDT` (11 §F8 K2 — **uygulandı, T166**). `USDC` → 400 `VALIDATION_ERROR`; enum değeri yanlış token iadesi ve mevcut kayıtlar için kalır |
| `acceptedNetworks` *(T147)* | Hayır | İlanın kabul ettiği ağlar: `"TRON"` / `"ETHEREUM"` (büyük/küçük harfe duyarlı enum adı), en az bir, tekrarsız. **Verilmezse `["TRON"]`** — ağ seçen arayüz T156'da gelene kadar bugünkü gövde aynı çalışır (öneriyle kaydedildi — ⚠). Her ağın ödeme adresi profilden okunur ve ilana sabitlenir (06 §3.5b) |
| `price` | Evet | String, 2 ondalık |
| `paymentTimeoutHours` | Evet | Admin min-max aralığında |
| `buyerIdentificationMethod` | Evet | `STEAM_ID` veya `OPEN_LINK` |
| `buyerSteamId` | Koşullu | Method=STEAM_ID ise zorunlu |

> **Ödeme adresi gövdede TAŞINMAZ (v3.1).** Satıcının ödeme adresi profilden okunur (kabul edilen **her ağın** `PAYOUT` `UserWalletAddress` satırı — T146/T147; tek yazıcısı §5.3 U3 `PUT /users/me/wallet/seller`). Gövdede `sellerWalletAddress` gönderilirse **yok sayılır**. Gerekçe 02 §12.3: adres değişikliğine atanan iki kontrol — Steam yeniden-onayı ve `wallet.payout_address_cooldown_hours` penceresi — profil yazma yolunda duruyor; adres gövdeden gelirken ödeme (`SellerPayoutQueueJob`) gövdedeki adrese gidiyordu, yani **iki kontrol de fiilen ödenen değeri korumuyordu**. Adres artık yalnız profilden geldiği için yazma yolu tek kapıdır.

**Response (201) `data`:**
```json
{
  "id": "guid",
  "status": "CREATED",
  "inviteUrl": "/transactions/guid",
  "createdAt": "2026-03-16T14:32:00Z"
}
```

> **`inviteUrl` formatı:** STEAM_ID yönteminde `/transactions/{id}`, OPEN_LINK yönteminde opaque token'lı `/invite/{token}` döner (04 §7.2 — enumeration koruması). OPEN_LINK linki §7.5a `GET /transactions/by-invite/:token` ile çözülür. Backend host-agnostic relative path döndürür; mutlak origin'i frontend ekler.

FLAGGED olursa `status: "FLAGGED"` + `flagReason: "PRICE_DEVIATION"` döner.

Response header: `Location: /api/v1/transactions/guid`

**Doğrulama:** Satıcının **profil** ödeme adresi merkezi doğrulama pipeline’ından geçer: (1) TRC-20 format geçerliliği, (2) sanctions screening (02 §12.3). Kontroller satıcı kaydı yüklendikten sonra koşar ve U3’ün yazma anındaki taramasıyla **çakışmaz**: format kontrolü kolona servis dışından (migration, seed, test harness) ulaşan satırlara karşı savunma derinliğidir; sanctions taraması ise listenin adres kaydedildikten **sonra** büyüyebilmesine karşı tek zamansal korumadır — U3 yalnız o günkü listeye bakabilir, bu nokta bugünküne bakar.

**Ağ başına doğrulama (T147):** profil ödeme adresi pipeline'ı (format, yaptırım) ve cooldown kabul edilen **her ağ için** ayrı koşar; hata hangi ağda çıktıysa `error.details.network` onu söyler. Ağ kontrolleri enum sırasıyla (TRON önce) yapılır. Servisi olmayan (Ethereum, `EthereumSidecar:BaseUrl` boşken — T151–T154 tamamlanana kadar; T150 iskeleti yalnız adres türetir) ya da sağlık dondurmasındaki ağ ilana konamaz: 503 `NETWORK_UNAVAILABLE` + `details.network` — ilan hiçbir alıcının ödeyemeyeceği bir yol sunmasın (öneriyle kaydedildi — ⚠). Depozit adresi bu uçta **ayrılmaz**; ağ kabulde seçildiği için §7.6'da ayrılır.

**Ağın kendi en düşük tutarı (T169, proje sahibi kararı 2026-10-21):** bir ağın kendi en düşük satış tutarı olabilir — bugün yalnız TRON: `blockchain.tron.min_transaction_amount_usdt` (50; 06 §3.17). Fiyatı bunun altındaki ilan o ağı kabul edemez: 422 `NETWORK_MIN_AMOUNT_NOT_MET` + `details.network` + `details.minAmount` (2 ondalık metin). İlan sessizce ağdan arındırılmaz — satıcı ağı işaretlediyse nedenini duyar (sihirbaz zaten devre dışı gösterir, §7.4). Kontrol fiyat aralığı (`PRICE_OUT_OF_RANGE`) kontrolünden sonra, Steam yoklamalarından önce koşar; hiçbir şey yazılmaz.

**Hatalar:** 400 `VALIDATION_ERROR` (T147: `acceptedNetworks` boş, tekrarlı ya da tanınmayan değer), 400 `INVALID_WALLET_ADDRESS` (+ `details.network`), 403 `SANCTIONS_MATCH` (+ `details.network`), 422 `SELLER_WALLET_ADDRESS_MISSING` *(v3.1 — profilde ödeme adresi yok; T147: kabul edilen ağda, + `details.network`)*, 422 `PAYOUT_ADDRESS_COOLDOWN_ACTIVE` *(v3.1 — adres kaydedileli `wallet.payout_address_cooldown_hours` dolmadı; T147: o ağın adresi, + `details.network`)*, 503 `NETWORK_UNAVAILABLE` *(T147 — kabul edilen bir ağın servisi yok ya da donmuş, + `details.network`; tekrar denenebilir)*, 422 `NETWORK_MIN_AMOUNT_NOT_MET` *(T169 — fiyat kabul edilen bir ağın kendi en düşük tutarının altında; + `details.network`, `details.minAmount`)*, 422 `CONCURRENT_LIMIT_REACHED`, 422 `CANCEL_COOLDOWN_ACTIVE`, 422 `NEW_ACCOUNT_LIMIT_REACHED`, 422 `MOBILE_AUTHENTICATOR_REQUIRED`, 422 `ITEM_NOT_TRADEABLE`, 422 `ITEM_NOT_TRACEABLE` *(T172g — item'ın kullanılabilir izi yok: Item Certificate okunamıyor ya da paintwear/seed eksik; teslimat Steam'in takas koruması boyunca doğrulanamayacağı için ilan açılmaz — proje sahibi kararı S2. Item için kalıcıdır, tekrar denemek düzeltmez; satıcıya başka item seçmesi söylenir)*, 422 `ITEM_NOT_IN_INVENTORY`, 422 `ITEM_ALREADY_LISTED` *(v3.0)*, 422 `INVENTORY_PRIVATE` *(v3.0)*, 422 `INVENTORY_NOT_FOUND` *(2026-10-02 — satıcının CS2 envanteri yok, §6.1)*, 503 `STEAM_UNAVAILABLE` *(v3.0 — tekrar denenebilir)*, 422 `PRICE_OUT_OF_RANGE`, 422 `TIMEOUT_OUT_OF_RANGE`, 422 `OPEN_LINK_DISABLED`, 422 `BUYER_STEAM_ID_NOT_FOUND`, 422 `SELF_TRADE_NOT_ALLOWED` *(T172i — `buyerSteamId` satıcının kendi Steam ID'si; satıcı kendisiyle işlem yapamaz, 02 §6. Satıcı kaydı okunduktan hemen sonra, ödeme adresi kontrollerinden ve Steam çağrılarından önce koşar; hiçbir şey yazılmaz)*, 403 `STEAM_ACCOUNT_LIMITED` *(v3.2 — satıcının Steam hesabı kısıtlı, hiç takas edemez; 08 §2.2a)*, 403 `STEAM_ACCOUNT_TOO_NEW` *(v3.2 — Steam'in 15 günlük takas beklemesi sürüyor)*

> **Aynı item ikinci kez listelenemez (v3.0, 02 §2.3 — T128):** Satıcının aynı `itemAssetId` üzerinde terminal olmayan bir işlemi varsa uç 422 `ITEM_ALREADY_LISTED` döner. Kural bir düzen kuralı değil, para güvenliği kuralıdır: teslimat kanıtı item **sınıfı** üzerinden sayılır (02 §9.2), dolayısıyla aynı asset'i hedefleyen iki canlı işlem gelen item'ı yanlış işleme atfeder ve parayı yanlış satıcıya gönderir. Aynı değişmez 06 §5.1'de `UQ_Transactions_SellerId_ItemAssetId_Active` filtered unique index'i olarak yazılıdır; uç, indeksin filtresini birebir aynalayan bir ön-kontrolle aynı cevabı verir ve iki eşzamanlı isteğin yarıştığı durumda indeksin ürettiği çakışmayı da aynı koda çevirir — yani cevap tek, kaynak iki. Terminal statüler (`COMPLETED`, dört `CANCELLED_*`, `REFUNDED`) kapsam dışıdır: işlem bittikten sonra satıcı aynı item'ı yeniden listeleyebilir.

> **Envanter okumasının üç sonucu (v3.0, 08 §2.3 — T121):** Bu uç satıcının envanterini yeniden okur ve okumanın üç sonucu **ayrı** raporlanır. Envanter okunduysa ve item yoksa `ITEM_NOT_IN_INVENTORY` döner — bu bir **kanıttır**. Profil gizliyse `INVENTORY_PRIVATE`, Steam'e ulaşılamadıysa `STEAM_UNAVAILABLE` döner; ikisi de **bilgi yokluğudur** ve item hakkında hiçbir şey söylemez. Üçünü tek koda çöktürmek, Steam kesintisindeki satıcıyı envanterinde duran bir item'ı aramaya gönderir. Kodlar §6.1'deki envanter listeleme ucuyla birebir aynıdır — satıcı aynı akışta tek bir sözlük görür.

### 7.3 T3 — `GET /transactions/eligibility`

**Amaç:** İşlem başlatma uygunluk kontrolü (S06 form öncesi).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{
  "eligible": true,
  "mobileAuthenticatorActive": true,
  "concurrentLimit": { "current": 3, "max": 5 },
  "cancelCooldown": { "active": false, "expiresAt": null },
  "newAccountLimit": { "isNewAccount": false, "current": null, "max": null }
}
```

Uygun değilse `eligible: false` + `reasons: ["CONCURRENT_LIMIT_REACHED"]`. Her zaman 200 döner.

`reasons` içinde `STEAM_ACCOUNT_TOO_NEW` varsa yanıta **tek sayısal alan** eklenir (08 §2.2a):

```json
{
  "eligible": false,
  "mobileAuthenticatorActive": true,
  "concurrentLimit": { "current": 0, "max": 5 },
  "cancelCooldown": { "active": false, "expiresAt": null },
  "newAccountLimit": { "isNewAccount": true, "current": 0, "max": 2 },
  "reasons": ["STEAM_ACCOUNT_TOO_NEW"],
  "steamAccountRemainingDays": 4
}
```

| Alan | Tip | Kural |
|------|-----|-------|
| `steamAccountRemainingDays` | `int?` | Steam'in 15 günlük takas beklemesinden kalan gün. **Yalnız** `reasons` içinde `STEAM_ACCOUNT_TOO_NEW` varken yazılır; diğer tüm durumlarda alan yanıtta **hiç yer almaz**. Yukarı yuvarlanır ve en az `1` olur — hâlâ engelliyken "0 gün kaldı" yanlış olurdu. Bu listedeki diğer engeller beklemekle değil bir eylemle biter (kısıtlı hesapta 5 USD harcama gibi), dolayısıyla onlara gün sayısı iliştirilmez |

### 7.4 T4 — `GET /transactions/params`

**Amaç:** İşlem oluşturma form parametreleri (S06).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{
  "minPrice": "10.00",
  "maxPrice": "50000.00",
  "commissionRate": 0.02,
  "paymentTimeout": { "minHours": 6, "maxHours": 72, "defaultHours": 24 },
  "openLinkEnabled": false,
  "supportedStablecoins": ["USDT"],
  "supportedNetworks": ["TRON"],
  "networkMinPrices": [{ "network": "TRON", "minPrice": "50.00" }]
}
```

> **T169:** `networkMinPrices` — kendi en düşük satış tutarı olan her ağ için `{ network, minPrice }` (enum sırası; bugün yalnız TRON, `blockchain.tron.min_transaction_amount_usdt`). Listede olmayan ağın `minPrice`'tan başka sınırı yoktur. Sihirbaz, girilen fiyat bu değerin altındaysa ağı devre dışı gösterir ve nedenini yazar (4 dil); `POST /transactions` aynı kuralı sunucuda uygular (§7.2).

> **F8 (§1.3):** `supportedNetworks` **uygulandı (T148)** — yeni işlem için açık ağlar: servisi yapılandırılmış ve sağlık dondurmasında olmayan ağlar (05 §3.3a). Ethereum servisi gelince (T150) ve sağlıklıyken `["TRON", "ETHEREUM"]` olur — **T151:** "sağlıklı" Ethereum için servisin `/health`'te `acceptsPayments: true` yayınlaması ve son yoklamanın başarılı olması demektir (ilk yoklamadan önce Ethereum listede yoktur; 05 §3.3a kod düzeyi kapı); bir ağın servisi düşerse o ağ listeden çıkar, diğeri kalır. Alıcının bu ağlardan birini seçmesi T147'de; `supportedStablecoins: ["USDT"]` **uygulandı (T166)**.

### 7.5 T5 — `GET /transactions/:id`

> **Hedef (pazar yeri, §13.9; kodda yok):** pazar yeri işlemini yalnız tarafları görür; kesinleşme beklenirken ödeme adresi, tutar ve QR dönmez. P2P'de satıcıya `sellerPayoutQueued` (02 §24.1 istisna 14).

**Amaç:** İşlem detay (S07). Platformun en karmaşık endpoint'i — state × role'e göre farklı veri döner.

> **F8 hedefi (§1.3; T147, T149, T156):** yanıt kabulden önce `acceptedNetworks` ve `networkQuotes`, kabulden sonra `network` ve `networkFeeAmount` taşır; `payment.network` makine değeridir (`"TRON"` / `"ETHEREUM"`), etiket ve gezgin bağlantısı istemcide üretilir — **uygulandı (T156)**, aşağıdaki örnek güncellendi.
>
> **Uygulandı (T149):** `networkQuotes[].networkFeeAmount` artık gerçek değerdir — örnek: `[{ "network": "TRON", "networkFeeAmount": "2.90", "totalAmount": "104.90" }, { "network": "ETHEREUM", "networkFeeAmount": "0.00", "totalAmount": "102.00" }]` (100 USDT fiyat, %2 komisyon); üst düzey `totalAmount` kabulden önce fiyat + komisyondur (`"102.00"`). Kabulden sonra `networkFeeAmount: "2.90"` ve `totalAmount: "104.90"` (TRON) döner.

> **T169:** fiyat bir ağın kendi en düşük tutarının altındaysa o ağın `networkQuotes` girdisi yine listelenir (ilan o ağı kabul ediyor) ama `unavailableReason: "NETWORK_MIN_AMOUNT_NOT_MET"` ve `minAmount` (2 ondalık) taşır; kabul formu ağı devre dışı gösterir, §7.6 o ağı reddeder. Seçilebilir ağda iki alan yazılmaz (yanıtta hiç yoktur).
>
> **Uygulandı (T147):** kimliği doğrulanmış her görünümde (taraflar ve davet bağlantılı aday alıcı) kabulden önce `acceptedNetworks: ["TRON", "ETHEREUM"]` (enum sırası) ve `networkQuotes: [{ "network": "TRON", "networkFeeAmount": "0.00", "totalAmount": "102.00" }, …]` — `networkFeeAmount` TRON ücret satırı gelene kadar (T149) her ağda `"0.00"`, `totalAmount` bugünkü `totalAmount`; kabulden sonra bu iki alan yerine `network: "TRON"`. Herkese açık kısa biçim değişmedi. `payment.network` T156'ya kadar ağa göre gösterim metnidir (`"Tron (TRC-20)"` / `"Ethereum (ERC-20)"`) — bugünkü istemci etiketi değişmesin diye (öneriyle kaydedildi — ⚠; T156'da makine değerine geçti, §1.3); `payment.address` Ethereum'da EIP-55 gösterilir (06 §1.4).

| Konu | Değer |
|------|-------|
| Auth | Public (sınırlı) / Authenticated (tam) |

**Response (200) `data` — authenticated, tam:**
```json
{
  "id": "guid",
  "status": "SELLER_CONFIRMED",
  "userRole": "buyer",

  "item": {
    "assetId": "27348562891",
    "name": "AK-47 | Redline",
    "type": "Rifle",
    "imageUrl": "https://steamcdn.../abc.png",
    "wear": "Field-Tested"
  },

  "price": "100.00",
  "stablecoin": "USDT",
  "commissionRate": 0.02,
  "commissionAmount": "2.00",
  "totalAmount": "102.00",

  "seller": {
    "steamId": "76561198012345678",
    "displayName": "SellerPlayer",
    "avatarUrl": "https://steamcdn.../abc.jpg",
    "reputationScore": 4.8,
    "completedTransactionCount": 24
  },
  "buyer": {
    "steamId": "76561198099999999",
    "displayName": "BuyerPlayer",
    "avatarUrl": "https://steamcdn.../xyz.jpg",
    "reputationScore": 4.2,
    "completedTransactionCount": 8
  },

  "timeout": {
    "type": "payment",
    "expiresAt": "2026-03-16T18:00:00Z",
    "remainingSeconds": 7200,
    "warningThresholdPercent": 75,
    "frozen": false,
    "frozenReason": null,
    "frozenAt": null
  },

  "payment": {
    "address": "TPaymentAddr1234567890abcdef1234",
    "expectedAmount": "102.00",
    "stablecoin": "USDT",
    "network": "TRON",
    "status": "CONFIRMED",
    "txHash": "0x9f2c…",
    "confirmedAt": "2026-03-16T11:04:00Z"
  },

  "sellerPayout": null,
  "refund": null,
  "cancelInfo": null,
  "flagInfo": null,
  "holdInfo": null,
  "dispute": null,
  "inviteInfo": null,
  "paymentEvents": [],

  "deliveredBuyerAssetId": null,
  "steamTradeOfferUrl": null,
  "buyerInventoryVisible": true,

  "availableActions": {
    "canAccept": false,
    "canConfirmReady": false,
    "canConfirmReceipt": false,
    "canCancel": true,
    "canDispute": true,
    "disputableTypes": ["PAYMENT"],
    "canEscalate": false
  },

  "createdAt": "2026-03-16T10:00:00Z",
  "updatedAt": "2026-03-16T12:30:00Z"
}
```

**Koşullu bölümler (state'e göre dolar veya `null`):**

| Bölüm | Ne zaman dolar |
|--------|---------------|
| `buyer` | ACCEPTED'dan itibaren. CREATED ve FLAGGED statülerinde `null` — STEAM_ID yönteminde alıcı kaydı işlem oluşturulurken bağlansa bile blok açılmaz |
| `timeout` | Aktif bir sayaç varsa dolar. `type` değerleri: `accept` (CREATED), `seller_confirm` (ACCEPTED), `payment` (SELLER_CONFIRMED), `delivery` (PAYMENT_RECEIVED), `settlement` (ITEM_DELIVERED — mutabakat penceresi; dolduğunda iptal değil, payout uygunluğu doğar, 02 §4.5.1). Terminal statülerde ve FLAGGED'de `null`. Freeze durumunda `frozen: true` + `frozenReason` + `frozenAt` dolar |
| `payment` | SELLER_CONFIRMED'dan itibaren — ödeme adresi alıcıya satıcının hazırlık onayıyla açılır (§7.6a). Kapı onay damgasıdır, bu yüzden pencere açıldıktan sonra iptal edilen işlemlerde de görünür kalır (geç gelen transferin eşlenebilmesi için, 03 §5.4). Yalnız işlem taraflarına döner; public/prospective görünümde `null`. Adres henüz tahsis edilmemişse blok komple `null` |
| `payment.status` / `payment.txHash` / `payment.confirmedAt` | **(WP6b)** İlgili `BUYER_PAYMENT` `BlockchainTransaction` satırından okunur — `status` `BlockchainTransactionStatus` adıdır (`DETECTED` / `PENDING` / `CONFIRMED` / `FAILED`). Henüz transfer görülmemişse **üçü de** yoktur; bu "hiçbir şey gelmedi" demektir ve "0 alındı"dan farklıdır. Birden fazla gelen satır varsa (çoklu ödeme, gecikmeli ödeme) **en yenisi** anlatılır |
| `sellerPayout` | COMPLETED'da (satıcı view) |
| `refund` | Alıcı görünümünde, işlem için bir `BUYER_REFUND` kaydı oluşturulmuşsa — `CANCELLED_*` ve `REFUNDED` statüleri bu kapsamdadır. Satıcı görünümünde her zaman `null`; `txHash`/`refundedAt` zincir onayına kadar `null` |
| `cancelInfo` | İşlem iptal damgası taşıyorsa (`cancelledAt` + `cancelledBy` dolu) — dört `CANCELLED_*` statüsü ve `REFUNDED` bu kapsamdadır |
| `flagInfo` | FLAGGED state'te |
| `dispute` | **(WP6b)** İşlemin **en yeni** dispute'u; hiç yoksa `null`. Yalnız işlem taraflarına döner — dispute iki taraf ve admin arasında özeldir, public görünümde sorgulanmaz bile. 02 §10.2 tür başına tek dispute'a izin verdiği için bir işlem birden çok taşıyabilir; blok tarafın **üzerinde işlem yaptığı** olanı anlatır. `canSubmitTxHash` / `canEscalate` uçların fiilen uyguladığı guard'lardan **türetilir** (submit-txhash: PAYMENT türü + `OPEN`; escalate: `ESCALATED`/`CLOSED`/iki admin çözüm statüsü dışında), auto-checker yeniden koşturulmaz — checker bir POST'un yaptığı iştir ve cevabı o ana aittir, her sayfa yüklemesine değil |
| `holdInfo` | `IsOnHold = true` iken (yanıtta `status: "EMERGENCY_HOLD"` projeksiyonu ile birlikte) — hold bir statü değil, aktif statünün üzerine binen overlay'dir (05 §4.5). `previousStatus` alanı alttaki gerçek statüyü taşır. *(T172i doğrulama tur 2)* Admin'in yazdığı hold sebebi bu blokta **dönmez** — sebep taraflara söylenmez (03 §8.8, 04 §7.3); yalnız admin işlem detayında (`emergencyHoldReason`, AD18) görünür |
| `inviteInfo` | CREATED, satıcı, alıcı kayıtlı değilse |
| `paymentEvents` | SELLER_CONFIRMED'dan itibaren — ödeme edge case olayları (eksik/fazla/yanlış tutar, gecikmeli ödeme). CREATED, ACCEPTED ve FLAGGED statülerinde alan hiç dönmez |
| `deliveredBuyerAssetId` | ITEM_DELIVERED'dan itibaren — teslimat doğrulaması sırasında yazılır (06 §8.4); alıcının envanterinde tespit edilen asset ID. Public view'de `null` |
| `steamTradeOfferUrl` | **(v3.0)** PAYMENT_RECEIVED + **satıcı** görünümünde — alıcının kabul sırasında verdiği kendi Steam trade URL'i (`Transaction.BuyerTradeUrl`, §7.6). Satıcı item'ı doğrudan bu adrese gönderir; platform trade offer oluşturmaz (02 §2.2 adım 6, 04 §7.3 "Steam'de Trade Offer Gönder" butonu). Diğer statülerde, alıcı görünümünde ve public view'de `null` |
| `buyerInventoryVisible` | **(v3.0, T135)** Satıcının hazırlık onayından itibaren — teslimat baseline'ının alınıp alınamadığı (03 §2.3 adım 3). Kapı `payment` bloğuyla **aynı** kilometre taşı damgasıdır (`SellerReadyConfirmedAt`), statü adı değil; bu yüzden pencere açıldıktan sonra iptal edilen işlemlerde de görünür kalır. Kaynağı `Transaction.BuyerBaselineCapturedAt`'in NULL olup olmamasıdır (06 §3.5) — ayrı bir kolon değil, aynı kararın projeksiyonu. **Her iki tarafa da** döner; public/prospective görünümde ve satıcı onayından **önce** alan hiç dönmez (okuma henüz yapılmadı — "bilinmiyor", "görünür" değil) |
| `buyerTradeUrlInvalidSince` | **(T172g)** Steam'in alıcının kayıtlı takas bağlantısını ilk geçersiz saydığı an (`Transaction.BuyerTradeUrlInvalidSince`). **Yalnız alıcı** görünümünde ve yalnız §7.6c'nin yeni bağlantı kabul ettiği durumlarda (`ACCEPTED`, `SELLER_CONFIRMED`, `PAYMENT_RECEIVED`, `ITEM_DELIVERED`; askıda değilken) döner — uyarı formla birlikte gösterilir, formu çalışmayan bir uyarı çıkmaz yol olurdu. Alıcı yeni bağlantıyı kaydedince alan dönmez. Doluyken teslim denetimi ve ödeme bekler |

> **Not (`buyerInventoryVisible`, T135):** Aynı olgu §7.6a'nın confirm-ready yanıtında da bir kez döner. Burada tekrar edilmesinin sebebi olgunun **kalıcı** olmasıdır: `false` iken 02 §9.2'nin envanter kanıtı yolu işlemin sonuna kadar kapalıdır ve teslimat yalnız alıcının "Teslim Aldım" onayıyla kanıtlanabilir. Yükümlülüğü taşıyan taraf **alıcıdır** ve alıcı confirm-ready yanıtını hiç görmez — tek yüzey o yanıt olsaydı, ekranı yenileyen satıcı da uyarıyı kaybederdi. 04 §7.3 ACCEPTED ve 03 §3.5 notlarının FE dayanağı bu alandır.

> **Not:** Steam trade sonrası asset ID değişir — v3.0'da tek bir trade vardır (satıcı → alıcı) ve alıcının envanterinde oluşan yeni asset ID `deliveredBuyerAssetId` alanında audit ve dispute doğrulaması için döndürülür (06 §8.4).

**`paymentEvents` (SELLER_CONFIRMED+, 04 §7.3 S07 banner'ları):**
```json
[
  {
    "type": "INCORRECT_AMOUNT",
    "receivedAmount": "84.90",
    "expectedAmount": "102.00",
    "incomingTxHash": "def456...",
    "refundAmount": "82.90",
    "refundFee": "2.00",
    "refundStatus": "CONFIRMED",
    "refundTxHash": "abc123...",
    "refundedAt": "2026-03-16T15:12:00Z",
    "occurredAt": "2026-03-16T15:10:00Z",
    "token": "USDT"
  }
]
```

**Kaynak (T172i — önceden dizi hep boş dönüyordu):** `BlockchainTransactions` defteri. Gelen satırlar `BUYER_PAYMENT` ve `WRONG_TOKEN_INCOMING`, yalnız `CONFIRMED` (tutar doğrulaması onayda koşar; `DETECTED` satırı `payment` bloğu anlatır). İade satırları dört tür: `INCORRECT_AMOUNT_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `LATE_PAYMENT_REFUND`; iptal iadesi `BUYER_REFUND` buraya girmez (`refund` bloğunun konusu). İade satırı gelen satıra anahtarla bağlı değildir; ikisi aynı birim işte yazılır ve iade satırının brüt tabanı (`Amount + GasFee`) gelen tutara ya da fazla ödemede `gelen − beklenen`'e eşittir — eşleme bu eşitliğe, uyumlu türe ve zamana bakar. Kabul edilen ödeme (beklenen tutara eşit ya da üstünde, işlemi PAYMENT_RECEIVED'a taşıyan ilk satır) olay değildir; fazlası varsa `EXCESS_AMOUNT` olur. İadesi olmayan reddedilmiş ödeme de olaydır (iade eşiğin altında ya da iade adresi yok — para platformda, admin inceler). Eşleşmeyen iade satırı da gösterilir (`receivedAmount` olmadan). Olaylar zamana göre sıralıdır.

**Görünürlük (T172i doğrulama tur 1, bilinçli karar):** olay listesi — iade tx'i, iade tutarı ve düşülen ücret dahil — hem satıcıya hem alıcıya döner. Gerekçe: gelen ödemenin tx'i `payment` bloğunda zaten iki tarafa açıktır ve iade, aynı depozit adresinden zincirde herkesin görebileceği bir transferdir; satıcı da işlemin neden hâlâ ödeme beklediğini bu listeden okur. Aynı yanıttaki `refund` bloğu (iptal iadesi, alıcının iade adresi) ise yalnız alıcıya döner — o blok alıcının kendi iade sürecini anlatır, olay listesi ise işlemin ödeme geçmişini.

| Alan | Açıklama |
|------|----------|
| `receivedAmount`, `incomingTxHash` | Gelen ödemenin tutarı ve tx'i (eşleşmeyen iadede yok) |
| `expectedAmount` | İşlemin beklenen tutarı (`PaymentAddress.ExpectedAmount`) |
| `refundAmount` | Alıcıya giden net iade |
| `refundFee` | İadeden düşülen ağ ücreti (T159a); brüt = `refundAmount + refundFee` |
| `refundStatus` | `PENDING`, `CONFIRMED`, `FAILED`; iade satırı yoksa alan yok. *(T172i doğrulama tur 2)* Defterdeki `DETECTED` (iade zincirde görüldü, henüz onaysız) `PENDING` olarak döner — para henüz varmadı; iç değer dışarı çıkmaz |
| `refundTxHash`, `refundedAt` | İade yayınlandıysa tx; `refundedAt` yalnız `CONFIRMED`'da |
| `occurredAt` | Gelen satırın onay anı (eşleşmeyen iadede iade satırının yazıldığı an) |
| `token` | *(T172i doğrulama tur 1)* Olaydaki paranın token'ı (`USDT`, `USDC`): `receivedAmount`, `refundAmount` ve `refundFee` bu birimdedir; `expectedAmount` her zaman işlemin kendi stablecoin'indedir. `WRONG_TOKEN`'da gelen (ve aynı token'la iade edilen) token, defter satırının `ActualTokenAddress` kontratından ağın izinli listesiyle çözülür (06 §3.8: satırın `Token` sütunu beklenen token'ı tutar); diğer türlerde işlemin token'ı. Kontrat izinli listede değilse alan dönmez — ekran tutarı birimsiz yazar ve "desteklenmeyen token" der, işlemin token'ını yazmaz |
| `tokenContract` | *(T172i doğrulama tur 1)* Yalnız `WRONG_TOKEN`: gelen token'ın kontrat adresi (`token` boş olsa da döner) |

Yeni alanlar isteğe bağlıdır (boşsa dönmez). S07 kartı olayı zaman çizelgesi olarak gösterir: geldi → neden sayılmadı → iade (net, düşülen ücret, tx) → işlem hâlâ `SELLER_CONFIRMED` ise alıcıya "kalan sürede tam tutarı yeniden gönderin".

| `type` değerleri | Açıklama | S07 banner |
|-----------------|----------|-----------|
| `INCORRECT_AMOUNT` | Eksik tutar gönderildi, iade edildi | Uyarı banner |
| `EXCESS_AMOUNT` | Fazla tutar gönderildi, fazlası iade edildi | Bilgi banner |
| `WRONG_TOKEN` | Yanlış token gönderildi, iade edildi | Uyarı banner |
| `LATE_PAYMENT` | İptal sonrası gecikmeli ödeme, iade edildi | Bilgi banner (CANCELLED state) |

Olay yoksa boş array `[]` döner.

**`sellerPayout` (COMPLETED):**
```json
{
  "grossAmount": "100.00",
  "gasFee": "0.50",
  "gasFeeFromCommission": "0.20",
  "gasFeeFromSeller": "0.30",
  "netAmount": "99.70",
  "walletAddress": "TXyz1234567890abcdef1234567890ab",
  "txHash": "abc123def456...",
  "sentAt": "2026-03-16T17:00:00Z"
}
```

**`refund` (CANCELLED_* + ödeme iadesi):**
```json
{
  "originalAmount": "102.00",
  "gasFee": "0.30",
  "netRefundAmount": "101.70",
  "refundAddress": "TAbcdef1234567890abcdef12345678cd",
  "txHash": "def789ghi012...",
  "refundedAt": "2026-03-16T19:00:00Z"
}
```

**`cancelInfo` (CANCELLED_*):**
```json
{
  "cancelledBy": "SELLER",
  "reason": "Fiyat konusunda anlaşamadık",
  "cancelledAt": "2026-03-16T15:00:00Z",
  "paymentRefunded": false,
  "statusAtCancellation": "PAYMENT_RECEIVED"
}
```

`statusAtCancellation` akışın **durduğu andaki** statüdür — timeline kırmızı X'i bu adıma koyar (04 §C05); alan olmadan iptal edilen her işlem 1. adımda durmuş gibi görünüyordu. Sunucu bunu `TransactionHistory`'nin **mevcut terminal statüye giren** geçişinin `previousStatus`'undan türetir (yeni kolon/migration yok); birden fazla giriş varsa **en yenisi** alınır. Geçiş kaydı bulunmayan (history öncesi) kayıtlarda alan **yoktur** ve istemci eski davranışına döner (WP2c).

**`flagInfo` (FLAGGED):**
```json
{
  "flagType": "PRICE_DEVIATION",
  "message": "İşleminiz incelemeye alındı. Sonuç size bildirilecektir."
}
```

**`holdInfo` (EMERGENCY_HOLD):**
```json
{
  "previousStatus": "PAYMENT_RECEIVED",
  "frozenAt": "2026-03-20T10:00:00Z",
  "message": "İşleminiz güvenlik incelemesi nedeniyle donduruldu. Süreç admin tarafından yönetilmektedir."
}
```

EMERGENCY_HOLD state'inde `timeout.frozen: true`, `timeout.frozenReason: "EMERGENCY_HOLD"` döner. Tüm `availableActions` `false` olur — kullanıcı hiçbir aksiyon alamaz.

**Kanonik `frozenReason` değerleri (timeout freeze):**

| Değer | Tetikleyici | Freeze kalktığında |
|-------|-------------|-------------------|
| `MAINTENANCE` | Aktif platform bakımı (P2 `type: PLATFORM_MAINTENANCE`) | Bakım sona erdiğinde otomatik — `expiresAt` bakım süresi kadar ileri kaydırılır |
| `STEAM_OUTAGE` | Steam kesintisi (P2 `type: STEAM_OUTAGE`) | Steam servisleri düzeldiğinde otomatik — `expiresAt` kesinti süresi kadar ileri kaydırılır |
| `BLOCKCHAIN_DEGRADATION` | Blockchain altyapısı degradasyonu (node/indexer erişim kaybı) | Altyapı düzeldiğinde otomatik — yalnızca ödeme adımındaki işlemlerin timeout'ları etkilenir |
| `EMERGENCY_HOLD` | Admin emergency hold (AD19b) | Admin release-hold (AD19c) — `expiresAt` hold öncesi kalan süre kadar ileri kaydırılır |

> **Not:** Enum değerleri 06 §2.20 `TimeoutFreezeReason` ile birebir aynıdır (K10).

Freeze semantiği: Freeze süresince `remainingSeconds` azalmaz. Freeze kalktığında `expiresAt` freeze süresi kadar ileri kaydırılır (kullanıcının kalan süresi korunur). RT1 `CountdownSync` event'i freeze başlangıcında ve bitişinde push edilir.

**`dispute` (aktif):**
```json
{
  "id": "dispute-guid",
  "type": "PAYMENT",
  "status": "OPEN",
  "autoCheckResult": "Blockchain üzerinde ödeme bulunamadı",
  "canSubmitTxHash": true,
  "canEscalate": true,
  "createdAt": "2026-03-16T16:00:00Z"
}
```

**`inviteInfo` (CREATED, satıcı):**
```json
{
  "inviteUrl": "/invite/{token}",
  "buyerRegistered": false,
  "buyerNotified": false
}
```

> `inviteUrl` relative path'tir: OPEN_LINK'te `/invite/{token}` (§7.5a ile çözülür), STEAM_ID'de `/transactions/{id}`. Mutlak origin frontend tarafından eklenir.

**`availableActions` kuralları:**

| Aksiyon | Koşul |
|---------|-------|
| `canAccept` | buyer + CREATED + Steam ID eşleşme (veya açık link) |
| `canConfirmReady` | **(v3.0)** seller + ACCEPTED — satıcı hazırlık onayı (T6a) |
| `canConfirmReceipt` | **(v3.0)** buyer + PAYMENT_RECEIVED — alıcı teslim onayı (T6b) |
| `canCancel` | seller: aktif state (PAYMENT_RECEIVED dâhil — 02 §7) · buyer: aktif state **ve** ödeme gönderilmemiş |
| `canDispute` | buyer + {SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED} + aktif dispute yok + aynı tür daha önce açılmamış |
| `disputableTypes` | (WP5) buyer + aktif dispute yok iken işlemin mevcut state'inde açılabilen dispute türleri: `DisputeType[]` (PAYMENT→{SELLER_CONFIRMED, PAYMENT_RECEIVED}, DELIVERY→{PAYMENT_RECEIVED, ITEM_DELIVERED}, WRONG_ITEM→{PAYMENT_RECEIVED, ITEM_DELIVERED}). `canDispute` = `disputableTypes` boş değil. Public/prospective/hold zarflarında omit. |
| `canEscalate` | dispute var + otomatik kontrol tamamlanmış + henüz eskalasyon yok |

> **v3.0 — `canCancel` artık role göre asimetriktir.** Ödeme gönderildikten sonra alıcı iptal edemez ama satıcı edebilir (item göndermekten vazgeçme hakkı). Önceki tek koşullu kural her iki tarafı da bloklardı.
>
> **v3.0 — `WRONG_ITEM` dispute'una `PAYMENT_RECEIVED` eklendi.** Satıcı farklı bir item gönderirse beklenen sınıfın sayısı artmayacağı için işlem `ITEM_DELIVERED`'a hiç ulaşmaz; alıcının bu durumda da yanlış item itirazı açabilmesi gerekir (02 §10.1, 03 §6.3).

> **EMERGENCY_HOLD kısıtlaması:** EMERGENCY_HOLD state'inde tüm `availableActions` `false` döner. Kullanıcı hiçbir aksiyon alamaz — işlem admin tarafından yönetilir.

**Public varyant (unauthenticated):**
```json
{
  "id": "guid",
  "status": "CREATED",
  "userRole": null,
  "item": { "name": "AK-47 | Redline", "imageUrl": "https://steamcdn.../abc.png" },
  "price": "100.00",
  "stablecoin": "USDT",
  "seller": { "displayName": "SellerPlayer" },
  "availableActions": { "canAccept": false, "requiresLogin": true }
}
```

**Hatalar:** 404 `TRANSACTION_NOT_FOUND`, 403 `NOT_A_PARTY`

### 7.5a T5a — `GET /transactions/by-invite/:token`

**Amaç:** OPEN_LINK davet linkini (opaque token) çözer ve S07 public-invite kabul yüzeyini döndürür (04 §7.3 public varyant, 03 §3.2). Token enumeration-safe olduğundan link işlem ID'sini sızdırmaz. Literal `by-invite` segmenti `{id:guid}` detay route'u ile çakışmaz.

**Yetki:** Public + authenticated (token erişim anahtarıdır).

**Davranış (rol çözümü §7.5'ten farklı):**
- **Unauthenticated:** §7.5 ile aynı trimlenmiş public shape (`userRole: null`, `availableActions.requiresLogin: true`). "Giriş Yap ve Kabul Et" CTA aynı `/invite/:token`'a döner (giriş sonrası locale eklenir).
- **Authenticated, taraf değil, davet hâlâ açık (CREATED + alıcı yok):** *prospective buyer* — tam kabul yüzeyi (`userRole: "buyer"`, `availableActions.canAccept: true`; `canCancel`/`canDispute` null, çünkü bunlar gerçek taraflara aittir). Kabul yine ID-bazlı `POST /transactions/:id/accept` ile yapılır; 02 §6.2 ilk-gelen-alır kuralını acceptance servisi uygular.
- **Authenticated satıcı:** satıcı görünümü ("alıcı bekleniyor" + davet linki bloğu).
- **Harcanmış / kabul edilmiş davet, taraf değil:** trimlenmiş public shape (FE "davet artık geçerli değil" gösterir); taraf olan alıcı/satıcı canonical `/transactions/:id`'e yönlendirilir.

**Response (200):** §7.5 ile aynı `TransactionDetail` şeması.

**Hatalar:** 404 `TRANSACTION_NOT_FOUND` (geçersiz/bilinmeyen/boş token)

### 7.6 T6 — `POST /transactions/:id/accept`

**Amaç:** Alıcı işlemi kabul eder (S07, 03 §3.2).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Request:**
```json
{
  "refundWalletAddress": "TAbcdef1234567890abcdef12345678cd",
  "steamTradeUrl": "https://steamcommunity.com/tradeoffer/new/?partner=123456789&token=AbCdEfGh",
  "network": "TRON",
  "confirmLowercase": false
}
```

`network` *(T147)*: alıcının ödeyeceği ağ — ilanın `acceptedNetworks`'ünden biri (`"TRON"` / `"ETHEREUM"`, büyük/küçük harfe duyarlı). **Verilmezse `TRON`** — ağ seçen arayüz T156'da gelene kadar bugünkü istemci aynı çalışır (öneriyle kaydedildi — ⚠); tanınmayan değer 400 `VALIDATION_ERROR`. `refundWalletAddress` bu ağın adresi olmalıdır.

`confirmLowercase` *(T156 doğrulaması — GÜVENLİK, yönetici kararı)*: isteğe bağlı mantıksal değer, profil cüzdan uçlarıyla (§5.3) aynı sözleşme. Seçilen ağ Ethereum ise ve `refundWalletAddress` tümü küçük ya da tümü büyük harfliyse (EIP-55 sağlaması yok — yazım hatası yakalanamaz, bütün iadeler bu adrese gider) alıcının açık ikinci onayı gerekir: alan `true` değilse sunucu kabulü **reddeder** — istemci arayüzünün onay göstermiş olmasına güvenilmez. Karışık harfli (sağlaması tutan) Ethereum adresi onay istemez; sağlaması tutmayan karışık harfli adres onayla da geçmez (`CHECKSUM_MISMATCH`). TRON'da alan yok sayılır.

`steamTradeUrl`: **Zorunlu (v3.0)**. Satıcı item'ı doğrudan bu adrese göndereceği için gereklidir (02 §2.2 adım 6). Kullanıcının profilinde kayıtlı trade URL'i varsa istemci tarafından ön-doldurulur — kaynak §5.1 `GET /users/me` yanıtındaki `steamTradeUrl` alanıdır. Sunucuda profil fallback'i **yoktur**: değer yalnız istekten okunur ve normalize edilmiş biçimiyle `Transaction.BuyerTradeUrl`'e yazılır (06 §3.5).

**Response (200) `data`:**
```json
{ "status": "ACCEPTED", "acceptedAt": "2026-03-16T14:45:00Z", "network": "TRON", "totalAmount": "104.90", "networkFeeAmount": "2.90" }
```

`network` ve `totalAmount` *(T147)*: seçilen ağ ve o ağda ödenecek tutar (2 ondalıklı metin). `networkFeeAmount` *(T149)*: bu anda sabitlenen ağ ücreti satırı (02 §5, 08 §3.1a) — TRON'da sweep maliyeti (2 haneye yukarı yuvarlanmış), Ethereum'da `"0.00"`; `totalAmount` onu içerir (örnek: 100 + 2 + 2,90 = 104,90). Satır sonradan düzeltilmez.

**Doğrulama (sıra bağlayıcıdır — MA kontrolü tek dış çağrı olduğu için en sondadır):**
0. **Ağ (T147):** seçilen ağ ilanın kabul ettiği ağlardan biri olmalıdır — değilse 422 `NETWORK_NOT_ACCEPTED` + `details.network`; ağın servisi yoksa (Ethereum, `EthereumSidecar:BaseUrl` boşken — T151–T154 tamamlanana kadar; T150 iskeleti yalnız adres türetir) ya da sağlık dondurmasındaysa 503 `NETWORK_UNAVAILABLE` + `details.network` (fail-closed, tekrar denenebilir). İkisi de hiçbir şey yazmaz ve Steam kotası harcamaz **T169:** fiyat seçilen ağın kendi en düşük tutarının altındaysa (TRON < 50) 422 `NETWORK_MIN_AMOUNT_NOT_MET` + `details.network` + `details.minAmount` — kural sonradan konduysa ya da yükseltildiyse eski ilan da kapsanır; hiçbir şey yazılmaz.
1. `refundWalletAddress` merkezi doğrulama pipeline'ından geçer: **seçilen ağın** format geçerliliği (TRON base58check, Ethereum EIP-55) + o ağda sanctions screening (02 §12.3); hata `details.network` taşır. Sağlamasız Ethereum adresi `confirmLowercase: true` olmadan 400 `INVALID_WALLET_ADDRESS` + `details: { network: "ETHEREUM", reason: "CHECKSUM_CONFIRMATION_REQUIRED", requiresConfirmation: true }` döner (§5.3 ile aynı gövde); diğer reddedilen adresler `reason` olarak `INVALID_FORMAT` / `CHECKSUM_MISMATCH` taşır. Bu ret durum değişikliğinden ve depozit tahsisinden **önce** yapılır — reddedilen kabul ilanı açık bırakır. Bu adres o işlemde reddedilenler dahil bütün iadelerin hedefidir (11 §F8 K9 — T147'de uygulandı); iade cooldown'u alıcının **o ağdaki** iade adresinden okunur. TRON'da ağ ücreti satırı (K8) bu adımda değil, aşağıdaki bütün kurallar geçtikten sonra — kabulle aynı kayıtta — sabitlenir (T149): reddedilecek bir kabul tahmin harcamaz
2. `steamTradeUrl` format doğrulaması (partner + token parametreleri ayrıştırılabilmeli) **ve sahiplik doğrulaması**: `partner` değeri kabul eden alıcının kendi SteamID64'üne çözülmelidir (`partner = SteamID64 − 76561197960265728`). Gerekçe: P2P'de item'ın hedefini belirleyen tek alan budur — başkasının trade URL'i verilirse satıcı item'ı yabancıya gönderir, para yine satıcıya akar. İki durum da 400 `INVALID_TRADE_URL` döner
3. **Alıcının Mobile Authenticator'ı doğrulanır** (v3.0, 02 §9.1) — Steam `GetTradeHoldDurations` ile hold süresi 0 değilse kabul reddedilir. Gerekçe: MA aktif değilse satıcının göndereceği trade 15 gün Steam escrow'una düşer. Sorgu için gereken `trade_offer_access_token` **isteğin gövdesindeki URL'den** ayrıştırılır (profilden değil). Steam'e ulaşılamazsa **fail-closed** davranılır (08 §2.2): kabul edilmez, 503 `STEAM_UNAVAILABLE` döner — 403 `MOBILE_AUTHENTICATOR_REQUIRED` değil, çünkü alıcının MA'sında bir sorun olmayabilir ve düzeltemeyeceği bir işe yönlendirilmemelidir. §7.6a aynı durumu aynı kodla karşılar
3a. **Alıcının Steam takas uygunluğu doğrulanır** (v3.2, 08 §2.2a) — hold süresi "takas ne kadar bekletilir" sorusunu cevaplar, "bu hesap takas edebilir mi" sorusunu değil: **limited** bir hesap ve Steam'in **15 günlük** beklemesindeki bir hesap da 0 saniye döndürür. İkisi de ayrı kodla reddedilir (`STEAM_ACCOUNT_LIMITED` / `STEAM_ACCOUNT_TOO_NEW`), çünkü çareleri farklıdır (5 USD harcama / beklemek / MA açmak). Okunamayan cevap yine 503 `STEAM_UNAVAILABLE` — bilgi yokluğu olumsuz bulguyla aynı koda çöktürülmez

**Kabulün yazdıkları (T147):** `Transaction.Network` = seçilen ağ, `Transaction.SellerPayoutAddress` = ilanın o ağdaki snapshot'ı (06 §3.5b), `BuyerRefundAddress` = kanonik iade adresi. Kayıttan sonra depozit adresi **seçilen ağda** ayrılır (en iyi çaba; ayrılamazsa `EnsurePaymentAddressJob` dakikalık taramayla tamamlar — adres zaten yalnız §7.6a'dan sonra gösterilir).

**Hatalar:** 409 `INVALID_STATE_TRANSITION`, 403 `STEAM_ID_MISMATCH`, 409 `ALREADY_ACCEPTED`, 400 `VALIDATION_ERROR` (T147: tanınmayan `network`), 400 `INVALID_WALLET_ADDRESS` (+ `details.network`, `details.reason`, `details.requiresConfirmation` — T156 doğrulaması), 422 `NETWORK_NOT_ACCEPTED` *(T147)*, 422 `NETWORK_MIN_AMOUNT_NOT_MET` *(T169)*, 503 `NETWORK_UNAVAILABLE` *(T147)*, 400 `INVALID_TRADE_URL` *(v3.0 — format veya sahiplik)*, 403 `MOBILE_AUTHENTICATOR_REQUIRED` *(v3.0)*, 403 `STEAM_ACCOUNT_LIMITED` *(v3.2 — 08 §2.2a)*, 403 `STEAM_ACCOUNT_TOO_NEW` *(v3.2 — 08 §2.2a)*, 503 `STEAM_UNAVAILABLE` *(v3.0 — MA ya da takas uygunluğu doğrulanamadı, tekrar denenebilir)*, 403 `SANCTIONS_MATCH`, 403 `WALLET_CHANGE_COOLDOWN_ACTIVE`, 403 `ACCOUNT_FLAGGED` (hesap-flag accept gate, 02 §14.0 — WP4a), 403 `NOT_A_PARTY` (satıcı kendi ilanını kabul edemez, 02 §6 — OPEN_LINK'te ve *(T172i)* STEAM_ID'de; kontrol yöntem dalından önce koşar, ilan kendi Steam ID'sini hedeflese bile)

> **Not (T119a):** `INVALID_TRADE_URL` bu uçta **400**, §5.16a (U17 profil kaydı) ucunda **422** döner. İki ucun statüsü bilinçli olarak farklı bırakılmıştır (her biri kendi bölümünde tanımlıdır); ortaklaştırma T133a doküman turunun konusudur.

### 7.6a T6a — `POST /transactions/:id/confirm-ready` *(v3.0 — yeni)*

**Amaç:** Satıcı item'ı göndermeye hazır olduğunu onaylar; ödeme adresi alıcıya bu adımdan sonra açılır (S07, 03 §2.3).

| Konu | Değer |
|------|-------|
| Auth | Authenticated (yalnız satıcı) |

**Request:** gövde yok.

**Response (200) `data`:**
```json
{ "status": "SELLER_CONFIRMED", "sellerReadyConfirmedAt": "2026-03-16T14:50:00Z", "paymentDeadline": "2026-03-16T16:50:00Z", "buyerInventoryVisible": true }
```

`buyerInventoryVisible` **her yanıtta döner** (T123), yalnız `false` olduğunda değil: satıcıya bu işlemde 02 §9.2'nin hangi kanıt yollarının açık olduğu bildirilmektedir ve yalnız kötü durumda beliren bir alanı istemci okumayı unutabilir. `false` **başarısızlık değildir** — işlem her hâlükârda ilerler; teslimatın yalnızca alıcı onayıyla doğrulanabileceği anlamına gelir.

`paymentDeadline` işlem oluşturulurken satıcının seçtiği `PaymentTimeoutMinutes`'tan hesaplanır (07 §7.2'de min/max SystemSetting'lerine karşı zaten doğrulanmıştır) — alıcıya ilanda gösterilen pencerenin aynısı armlanır.

**Doğrulama (üçü de geçmeden ilerlenmez, 03 §2.3):**
1. Item hâlâ satıcının envanterinde ve tradeable mı — envanter **önbelleksiz** okunur
2. Alıcının Mobile Authenticator'ı hâlâ aktif mi
3. Alıcının envanteri okunabiliyorsa teslimat doğrulaması için referans anlık görüntü (baseline) alınır. Okunamıyorsa işlem bloklanmaz; envanter kanıtı yolu kapanır ve yanıtta `buyerInventoryVisible: false` döner (02 §9.2)

**Hatalar:** 409 `INVALID_STATE_TRANSITION`, 403 `NOT_A_PARTY`, 409 `ITEM_NO_LONGER_AVAILABLE` *(item envanterde yok veya artık tradeable değil)*, 422 `INVENTORY_PRIVATE` *(v3.0 — satıcının profili gizli, item doğrulanamadı)*, 422 `INVENTORY_NOT_FOUND` *(2026-10-02 — satıcının CS2 envanteri yok; 409 değil, çünkü item'ın gittiği bulunmadı, bakılamadı — §6.1)*, 403 `BUYER_MOBILE_AUTHENTICATOR_INACTIVE`, 403 `BUYER_STEAM_ACCOUNT_LIMITED` *(v3.2 — alıcının hesabı kısıtlı, takas ona ulaşamaz; 08 §2.2a)*, 403 `BUYER_STEAM_ACCOUNT_TOO_NEW` *(v3.2 — alıcı Steam'in 15 günlük beklemesinde)*, 422 `ITEM_NOT_TRACEABLE` *(T172g — ilanda item izi yok: T172g'den önce açılmış ilan ya da sertifikasız item türü; proje sahibi kararı S2 — ödeme penceresi açılmaz. İz bu okumada okunamazsa 503 `STEAM_UNAVAILABLE`, ilandakinden farklıysa 409 `ITEM_NO_LONGER_AVAILABLE` döner)*, 422 `BUYER_TRADE_URL_INVALID` *(T172g — Steam alıcının kayıtlı takas bağlantısını geçersiz saydı, alıcı bağlantısını yenilemiş; alıcıya `BUYER_TRADE_URL_INVALID` bildirimi gider ve yenisini §7.6c ile kaydetmesi istenir. Satıcıya söylenen: "alıcının takas bağlantısı geçersiz, alıcıdan yenisi istendi"; alıcı kaydettikten sonra tekrar denenir)*, 503 `STEAM_UNAVAILABLE`

> **Envanter okumasının üç sonucu (T123 — 08 §2.3, §7.2 ile aynı ayrım):** md.1 satıcının envanterini okur ve okumanın üç sonucu **ayrı** raporlanır. Envanter **okunduysa** ve item yok/artık tradeable değilse `ITEM_NO_LONGER_AVAILABLE` döner — bu bir **kanıttır** ve 409 bunu iddia eder. Profil gizliyse `INVENTORY_PRIVATE` (422), Steam'e ulaşılamadıysa `STEAM_UNAVAILABLE` (503) döner; ikisi de **bilgi yokluğudur**. Gizli profili `ITEM_NO_LONGER_AVAILABLE`'a çöktürmek, envanterinde duran bir item'ı arayan satıcıya yanlış talimat verir; `STEAM_UNAVAILABLE`'a çöktürmek ise 08 §2.7 uyarınca **tekrar denemeyle düzelmeyecek** bir duruma retry önerir — doğru talimat "profilini aç"tır. Kodlar §7.2 ve §6.1 ile birebir aynıdır.

> **Not (T123):** md.3'ün baseline'ı `(ClassId, InstanceId)` çifti için **sayım** olarak alınır, varlık olarak değil (06 §3.5, 02 §9.2 — T122 ölçümü). Okuma **başarısızsa** üç `BuyerBaseline*` kolonu da NULL bırakılır: sıfır yazmak, okunamayan bir envanteri gerçekten boş olandan ayırt edilemez kılar ve sonraki delta hesabı alıcının önceden sahip olduğu her kopyayı yeni teslimat sanardı.

### 7.6b T6b — `POST /transactions/:id/confirm-receipt` *(v3.0 — yeni)*

**Amaç:** Alıcı item'ı teslim aldığını onaylar (S07, 03 §3.5).

| Konu | Değer |
|------|-------|
| Auth | Authenticated (yalnız alıcı) |

**Request:** gövde yok.

**Response (200) `data`:**
```json
{ "status": "ITEM_DELIVERED", "deliveryVerifiedAt": "2026-03-16T15:10:00Z", "evidence": ["BUYER_CONFIRMED"] }
```

**Notlar:**
- Onay alıcının kendi aleyhinedir (onaylayınca ödeme satıcıya gider), bu yüzden tek başına yeterli kanıttır (06 §2.24)
- **İdempotenttir** — zaten `ITEM_DELIVERED` olan bir işlemde tekrar çağrılırsa 200 ve mevcut durum döner
- Onay sonrası ödeme, bekleme penceresi dolduğunda gönderilir (02 §4.5)

**Hatalar:** 409 `INVALID_STATE_TRANSITION`, 403 `NOT_A_PARTY`

### 7.6c T6c — `PUT /transactions/:id/buyer-trade-url` *(T172g — yeni)*

**Amaç:** Alıcı, kabulde verdiği takas bağlantısını Steam geçersiz saydıktan sonra (alıcı bağlantısını yenilemiş) yenisini kaydeder (T172g kabul kriteri 7). Platform alıcının takas teklifi envanterini bu bağlantıdaki token'la okur ve satıcının teslim bağlantısı da aynı kolondan üretilir (`Transaction.BuyerTradeUrl`, 08 §2.4) — tek yazım ikisini birden düzeltir.

| Konu | Değer |
|------|-------|
| Auth | Authenticated (yalnız alıcı) |

**Request:**
```json
{ "tradeUrl": "https://steamcommunity.com/tradeoffer/new/?partner=123456789&token=NeWtOkEn" }
```

**Response (200) `data`:**
```json
{ "status": "PAYMENT_RECEIVED", "tradeUrl": "https://steamcommunity.com/tradeoffer/new/?partner=123456789&token=NeWtOkEn", "updatedAt": "2026-12-09T12:00:00Z" }
```

`tradeUrl` saklanan **normalize** biçimdir (§7.6 ile aynı). `status` değişmez — bu uç bir durum geçişi değildir.

**Doğrulama (sıra bağlayıcıdır):**
1. Çağıran işlemin alıcısı olmalıdır — değilse 403 `NOT_A_PARTY` (durum denetiminden önce; yabancı bir id'nin durumunu öğrenemez). Satıcı da reddedilir: bağlantı item'ın gideceği yeri belirler
2. Durum `ACCEPTED`, `SELLER_CONFIRMED`, `PAYMENT_RECEIVED` ya da `ITEM_DELIVERED` olmalıdır (bağlantının hâlâ okunduğu durumlar: hazırlık onayı, teslim turları, mutabakat) — değilse 409 `INVALID_STATE_TRANSITION`; acil askıdaysa (`IsOnHold`) 409 `TRANSACTION_ON_HOLD`
3. Biçim §7.6 md.2 ile **aynı** ayrıştırıcıdan geçer — eksik ya da bozuksa 400 `INVALID_TRADE_URL`
4. Sahiplik §7.6 md.2 ile **aynı** kuraldır: `partner` alıcının kendi SteamID64'üne çözülmelidir — değilse 422 `INVALID_TRADE_URL` (biçim doğru, hesap yanlış)
5. Mobile Authenticator §7.6 md.3 ile **aynı** yoklamadır (`GetTradeHoldDurations`, token **yeni** bağlantıdan): kapalıysa 403 `MOBILE_AUTHENTICATOR_REQUIRED`; Steam cevap vermezse fail-closed 503 `STEAM_UNAVAILABLE` (tekrar denenebilir). §7.6 md.3a'nın hesap uygunluğu (limited / 15 gün) burada tekrarlanmaz: hesap kabulde denetlendi ve bağlantı değişikliği onu değiştirmez

**Başarıda yazılanlar (tek kayıt):** `BuyerTradeUrl` = normalize bağlantı; `BuyerTradeUrlInvalidSince` ve `BuyerTradeUrlInvalidNotifiedAt` = null; bir `TransactionHistory` satırı — `Trigger = "BuyerTradeUrlUpdate"`, `PreviousStatus = NewStatus` (durum değişmez; `AdminClearSettlement` ile aynı kalıp), aktör alıcı (USER). Satırın `AdditionalData`'sına bağlantı **yazılmaz** (token alıcının takas teklifi envanterine erişim verir); yalnız önceki `previousLinkInvalidSince` yazılır. Eşzamanlılık `RowVersion` ile korunur: arka plan turu satırı bu arada kaydettiyse hiçbir şey yazılmaz, 409 `TRANSACTION_ROWVERSION_MISMATCH` döner, istemci tekrar dener.

Bağlantı hiç geçersiz sayılmamış olsa da uç çalışır (alıcı bağlantısını önceden yenilediyse). Kaydedilen bağlantı yine geçersizse sonraki okuma `BuyerTradeUrlInvalidSince`'i yeniden damgalar ve bildirim yeniden gider.

**Hatalar:** 403 `NOT_A_PARTY`, 404 `TRANSACTION_NOT_FOUND`, 409 `INVALID_STATE_TRANSITION`, 409 `TRANSACTION_ON_HOLD`, 409 `TRANSACTION_ROWVERSION_MISMATCH`, 400 `INVALID_TRADE_URL` *(biçim)*, 422 `INVALID_TRADE_URL` *(başka hesabın bağlantısı)*, 403 `MOBILE_AUTHENTICATOR_REQUIRED`, 503 `STEAM_UNAVAILABLE`, 400 `VALIDATION_ERROR` *(gövde yok)*

### 7.7 T7 — `POST /transactions/:id/cancel`

> **Hedef (pazar yeri, §13.9; kodda yok):** pazar yeri işleminde ödeme süresi dolduktan sonra 422 `PAYMENT_FINALITY_PENDING`.

**Amaç:** İşlem iptali — satıcı veya alıcı (S07, 03 §2.5, §3.3).

| Konu | Değer |
|------|-------|
| Auth | Authenticated (taraf) |

**Request:**
```json
{ "reason": "Fiyat konusunda anlaşamadık" }
```

`reason`: Zorunlu, min 10 karakter.

**Response (200) `data`:**
```json
{
  "status": "CANCELLED_SELLER",
  "cancelledAt": "2026-03-16T15:00:00Z",
  "paymentRefunded": false
}
```

> **v3.0:** `itemReturned` alanı kaldırıldı — item hiçbir zaman platformda bulunmadığı için iade edilecek eşya yoktur (02 §9).

**İptal yetkisi (v3.0, 02 §7):**

| Durum | Satıcı | Alıcı |
|---|---|---|
| CREATED / ACCEPTED / SELLER_CONFIRMED | ✓ | ✓ |
| PAYMENT_RECEIVED | ✓ — item göndermekten vazgeçer, para alıcıya iade edilir, itibar cezası uygulanır | ✗ `PAYMENT_ALREADY_SENT` |

**Hatalar:** 422 `PAYMENT_ALREADY_SENT` *(yalnız alıcı için)*, 409 `INVALID_STATE_TRANSITION`, 403 `NOT_A_PARTY`, 400 `VALIDATION_ERROR`

### 7.8 T8 — `POST /transactions/:id/disputes`

**Amaç:** Dispute açma — sadece alıcı (S07, 03 §6.1-6.3).

| Konu | Değer |
|------|-------|
| Auth | Authenticated (alıcı) |

**Request:**
```json
{ "type": "PAYMENT" }
```

`type`: `PAYMENT`, `DELIVERY`, `WRONG_ITEM`

**Response (200) `data`:**
```json
{
  "id": "dispute-guid",
  "type": "PAYMENT",
  "status": "OPEN",
  "autoCheckResult": {
    "resolved": false,
    "message": "Blockchain üzerinde ödeme bulunamadı",
    "canSubmitTxHash": true,
    "canEscalate": true
  },
  "createdAt": "2026-03-16T16:00:00Z"
}
```

Sistem otomatik kontrol yapar ve sonucu döner. `autoCheckResult.resolved: true` ise dispute anında çözülmüş demektir.

> **Lokalizasyon (WP17):** `autoCheckResult.message` (§7.8), `checkResult.message` (§7.9) ve escalate `message` (§7.10) örneklerde Türkçe gösterilir ama alanlar **itiraz açan alıcının `PreferredLanguage`'ine göre** lokalize edilir (en/tr/es/zh, EN fallback — `DisputeAutoCheckMessages`).

**Hatalar:** 403 `NOT_BUYER`, 409 `INVALID_STATE_TRANSITION`, 409 `DUPLICATE_DISPUTE`, 409 `TRANSACTION_CHANGED_CONCURRENTLY` *(T172t — işlem okunduktan sonra değişti, ör. tam o anda ödeme gönderildi ya da başka bir itiraz karara bağlandı; itiraz yazılmaz, istemci yeniler ve yeniden dener)*

> **Not (WP5):** `ACTIVE_DISPUTE_EXISTS` bu listeden kaldırıldı — 03 §6 farklı türde eşzamanlı aktif dispute'a bilinçli izin verir, dolayısıyla bu kod tasarım gereği erişilemezdir (yalnızca aynı türün tekrarı `DUPLICATE_DISPUTE` ile engellenir).

### 7.9 T9 — `POST /transactions/:id/disputes/:disputeId/submit-txhash`

**Amaç:** Ödeme itirazında TX hash ile yeniden doğrulama (S07, 03 §6.1/4).

| Konu | Değer |
|------|-------|
| Auth | Authenticated (alıcı) |

**Request:**
```json
{ "txHash": "abc123def456789..." }
```

**Response (200) `data`:**
```json
{
  "checkResult": {
    "resolved": true,
    "message": "Ödemeniz doğrulandı, işlem devam ediyor"
  }
}
```

**Hatalar:** 422 `NOT_PAYMENT_DISPUTE`, 400 `VALIDATION_ERROR`, 409 `DISPUTE_CLOSED`, 409 `TRANSACTION_CHANGED_CONCURRENTLY` *(T172t — işlem ya da itiraz o sırada değişti; hiçbir şey yazılmaz, yeniden denenir)*

### 7.10 T10 — `POST /transactions/:id/disputes/:disputeId/escalate`

**Amaç:** Dispute'u admin'e iletme (S07, 03 §6.4).

| Konu | Değer |
|------|-------|
| Auth | Authenticated (alıcı) |

**Request:**
```json
{ "detail": "Ödemeyi gönderdim ama sistem hala görmüyor..." }
```

`detail`: Zorunlu, min 10 karakter.

**Response (200) `data`:**
```json
{
  "status": "ESCALATED",
  "escalatedAt": "2026-03-16T16:30:00Z",
  "message": "İtirazınız admin ekibine iletildi"
}
```

**Hatalar:** 409 `ALREADY_ESCALATED`, 409 `DISPUTE_CLOSED` *(kapanmış ya da karara bağlanmış itiraz: `CLOSED`, `RESOLVED_FOR_SELLER`, `RESOLVED_FOR_BUYER` — T172t)*, 400 `VALIDATION_ERROR`, 409 `TRANSACTION_CHANGED_CONCURRENTLY` *(T172t — işlem ya da itiraz o sırada değişti; hiçbir şey yazılmaz, yeniden denenir)*

### 7.11 T11 — `POST /transactions/:id/report-payout-issue`

**Amaç:** Satıcı payout sorununu bildirme (02 §10.3). İşlem COMPLETED state'inde olmalı.

| Konu | Değer |
|------|-------|
| Auth | Authenticated (satıcı) |

**Request:**
```json
{ "detail": "İşlem tamamlandı ancak ödeme cüzdanıma ulaşmadı" }
```

`detail`: Zorunlu, min 10 karakter.

**Response (201) `data`:**
```json
{
  "issueId": "guid",
  "status": "REPORTED",
  "createdAt": "2026-03-20T14:00:00Z",
  "message": "Payout sorununuz kaydedildi. Sistem tx hash doğrulaması yapacak."
}
```

`status` değeri `PayoutIssueStatus` enum'unu takip eder (06 §2.22):

| Değer | Açıklama |
|-------|----------|
| `REPORTED` | Satıcı bildirdi, henüz doğrulama başlamadı |
| `VERIFYING` | Sistem blockchain tx hash doğrulaması yapıyor |
| `RETRY_SCHEDULED` | Payout retry planlandı |
| `ESCALATED` | Otomatik çözüm başarısız, admin'e eskalasyon |
| `RESOLVED` | Sorun çözüldü |

**Otomatik akış:** Bildirim sonrası sistem payout tx hash'ini blockchain üzerinden doğrular. Blockchain'de onaylıysa satıcıya tx hash gösterilir. Sorun tespit edilirse admin'e eskale edilir (03 §2.4a Senaryo A).

> **Doğrulama yalnız zincir onayıyla kapanır** (backlog `StubPayoutVerifier`, owner kararı 2026-08-25). Doğrulayıcı önce işlemin `SELLER_PAYOUT` kaydını okur, gerekiyorsa blockchain sidecar'ına sorar. **Yalnız onaylanmış bir transfer** `RESOLVED` üretir; zincirde başarısız transfer, hiç payout kaydı bulunmaması, kayıtla beklenen hash'in uyuşmaması ve sidecar'a ulaşılamaması hallerinde satır `ESCALATED` olur ve admin'e düşer. **Sonucu belirsiz gönderim (T172t, ⚠ PARA;** `FAILED`, hash yok, `DispatchStartedAt` dolu**)** de `ESCALATED` olur, ama `message` "başarısız" demez: satıcının kayıtlı dilinde (4 dil) ödemesinin incelendiğini söyler. **Tamamlanmış bir işlemde payout kaydının hiç olmaması** özellikle admin'e taşınır: bu durumda satıcının şikâyeti doğrudur.
>
> **Çözüldüğünde satıcı haberdar edilir:** `RESOLVED` geçişi `PAYOUT_ISSUE_RESOLVED` bildirimi üretir (§8.1). Bu tip her iki çözüm yolunu da (zincir onayı ve admin kararı) aynı metinle anlatır; `SELLER_PAYMENT_SENT` kullanılamaz çünkü şablonu tutar ister ve admin yolunda gözlenmiş bir transfer yoktur.

> **Not:** Bu endpoint yalnızca COMPLETED işlemler içindir. ITEM_DELIVERED state'inde stuck payout durumunda sistem otomatik retry yapar (exponential backoff, 3 deneme — 06 §3.8). Satıcının ayrıca bildirim yapmasına gerek yoktur (03 §2.4a Senaryo B).

**Hatalar:** 409 `TRANSACTION_NOT_COMPLETED`, 409 `ISSUE_ALREADY_REPORTED`, 403 `NOT_SELLER`, 400 `VALIDATION_ERROR`

---

## 8. Notification Endpoints

### 8.1 N1 — `GET /notifications`

**Amaç:** Bildirim listesi (S11).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |
| Paginated | Evet (varsayılan 20) |

**Response (200) `data.items[]`:**
```json
{
  "id": "notif-guid",
  "type": "BUYER_ACCEPTED",
  "message": "Alıcı işlemi kabul etti",
  "detail": "AK-47 | Redline (Field-Tested) işlemini alıcı kabul etti.",
  "targetType": "transaction",
  "targetId": "transaction-guid",
  "isRead": false,
  "createdAt": "2026-03-16T14:45:00Z"
}
```

**Bildirim `type` değerleri (06 §2.13 ile birebir):**

| type | Hedef | Açıklama | targetType |
|------|-------|----------|------------|
| `TRANSACTION_INVITE` | Alıcı | Yeni işlem daveti | transaction |
| `BUYER_ACCEPTED` | Satıcı | Alıcı işlemi kabul etti | transaction |
| `PAYMENT_WINDOW_OPEN` | Alıcı | Satıcı hazır, ödeme yapabilirsin (v3.0: eski `ITEM_ESCROWED`) | transaction |
| `PAYMENT_RECEIVED` | Satıcı | Ödeme doğrulandı | transaction |
| `DELIVERY_EXPECTED` | Satıcı | Ödeme alındı, item'ı alıcıya gönder (v3.0: eski `TRADE_OFFER_SENT_TO_BUYER`; hedef taraf alıcıdan satıcıya değişti) | transaction |
| `TRANSACTION_COMPLETED` | Her ikisi | İşlem tamamlandı | transaction |
| `SELLER_PAYMENT_SENT` | Satıcı | Ödeme cüzdana gönderildi | transaction |
| `TIMEOUT_WARNING` | İlgili taraf | Süre dolmak üzere | transaction |
| `TRANSACTION_CANCELLED` | Her ikisi | İşlem iptal oldu | transaction |
| `TRANSACTION_FLAGGED` | Satıcı | İşlem incelemeye alındı | transaction |
| `PAYMENT_INCORRECT` | Alıcı | Eksik/fazla/yanlış ödeme | transaction |
| `LATE_PAYMENT_REFUNDED` | Alıcı | Gecikmeli ödeme iade edildi | transaction |
| `PAYMENT_REFUNDED` | Alıcı | İptal/timeout sonrası ödeme iade edildi | transaction |
| `DISPUTE_RESULT` | Alıcı | Dispute sonucu | transaction |
| `FLAG_RESOLVED` | Satıcı | Flag sonuçlandı (onay veya red) | transaction |
| `ADMIN_FLAG_ALERT` | Admin | Flag'lenmiş işlem | flag |
| `ADMIN_ESCALATION` | Admin | Yeni dispute eskalasyonu | transaction |
| `ADMIN_PAYMENT_FAILURE` | Admin | Satıcıya ödeme gönderim hatası (tekrarlayan) ya da hesaplanan ödeme sıfır/negatif çıktığı için üç kez ertelendi (hata kodu `SELLER_PAYOUT_DEFERRED`, 02 §4.7) | transaction |
| `ADMIN_PLATFORM_OUTAGE` | Admin | Platform kesintisi tespit edildi (02 §3.3) | null |
| `EMERGENCY_HOLD_APPLIED` | Her ikisi | Admin işlemi acil dondurma uyguladı (§9.21) | transaction |
| `EMERGENCY_HOLD_RELEASED` | Her ikisi | Admin acil dondurmayı kaldırdı (§9.22) | transaction |
| `INSUFFICIENT_PAYMENT` | Alıcı | Eksik ödeme tespit edildi (02 §4.4) | transaction |
| `OVERPAYMENT_REFUNDED` | Alıcı | Fazla ödeme iade edildi | transaction |
| `WRONG_TOKEN_REFUND` | Alıcı | Yanlış token iade edildi (08 §3.4) | transaction |
| `ACCOUNT_SUSPENDED` | İlgili kullanıcı | Hesap askıya alındı (02 §14.0) | null |
| `ACCOUNT_UNSUSPENDED` | İlgili kullanıcı | Hesap askısı kaldırıldı | null |
| `PAYOUT_ISSUE_RESOLVED` | Satıcı | Bildirdiği ödeme sorunu çözüldü (§7.11, 02 §10.3) | transaction |
| `DELIVERY_DETECTED` | Alıcı | Teslimat taraması eşyanın geldiğini gördü; alıcıdan kontrol edip onaylaması istenir (02 §9.2) | transaction |
| `ADMIN_RECONCILIATION_MISMATCH` | Admin | Günlük mutabakat bir ağda defter ile zincir arasında uyuşmazlık buldu (T165, 05 §3.3) | null |
| `BUYER_TRADE_URL_INVALID` | Alıcı | Steam alıcının kayıtlı takas bağlantısını reddetti; işlem sayfasından yenisi kaydedilir (T172g, §7.6c) | transaction |
| `ADMIN_PAYMENT_OUTCOME_UNKNOWN` | Admin | Ödeme ya da iade gönderiminin sonucu belirsiz, para gitmiş olabilir; önce zincire bakılır (T172t, 05 §3.3) | transaction |
| `MARKET_ORDER_RECEIVED` | Satıcı | Sipariş geldi, süresinde onayla (T183) | market-order |
| `MARKET_ORDER_APPROVAL_REMINDER` | Satıcı | Onay süresinin yarısı kaldı (T183) | market-order |
| `MARKET_LISTINGS_HIDDEN` | Satıcı | İlanların gizlendi + neden (ağ nedeninde gitmez) (T183) | market-selling |
| `MARKET_LISTING_EXPIRING` | Satıcı | İlanlarının süresi doluyor (T183) | market-listing |
| `MARKET_LISTING_IN_REVIEW` | Satıcı | İlanın incelemede (T183) | market-listing |
| `MARKET_LISTING_APPROVED` | Satıcı | İlanın onaylandı (T183) | market-listing |
| `MARKET_LISTING_REJECTED` | Satıcı | İlanın reddedildi + gerekçe (T183) | market-listing |
| `MARKET_LISTING_REMOVED` | Satıcı | İlanın kaldırıldı + gerekçe (T183) | market-listing |
| `MARKET_SELLER_REVIEW_APPROVED` | Satıcı | Satış incelemen tamamlandı, onaylandı (T183) | market-selling |
| `MARKET_SELLER_REVIEW_REJECTED` | Satıcı | Satış incelemen tamamlandı, onaylanmadı (T183) | market-selling |
| `MARKET_PAYOUT_QUEUED` | Satıcı | Ödemen sırada bekliyor (T183) | market-order |
| `MARKET_ORDER_APPROVED` | Alıcı | Satıcı onayladı, öde (T183) | market-order |
| `MARKET_ORDER_CLOSED` | Alıcı | Siparişin kapandı + neden + sıradaki teklifin fiyatı (T183) | market-order |
| `ADMIN_MARKET_REVIEW_PENDING` | Admin | İnceleme bekleyen ilan ya da satıcı (T183) | market-admin |
| `ADMIN_MARKET_CAPACITY_ALERT` | Admin | Pazar yerinin kapasite ve kesinleşme alarmı (⚠ PARA, 05 §12.12) (T183) | market-admin |

`message` bildirimin başlığı (`Notification.Title`), `detail` gövdesi (`Notification.Body` — eşya adı, sebep; boşsa `null`; T172i, aynı tipteki satırlar ayırt edilsin diye). İkisi de kullanıcının kayıtlı dilinde üretilir (`User.PreferredLanguage`); ön yüz kayıtlı dili oturum açık kullanıcının arayüz diline eşitler (§5.10 U8).

`targetType`: Frontend route mapping için. `null` → tıklama yönlendirmez. Eşleme `NotificationTargetMapper`'da tutulur: `ADMIN_FLAG_ALERT` kendi `FlagId` kolonuna, `ADMIN_PLATFORM_OUTAGE` platform geneli, `ADMIN_RECONCILIATION_MISMATCH` ağ başına olduğu için hiçbir hedefe bağlanmaz; hesap seviyesi iki tip bir işleme bağlı olmadığı için `null` döner, kalan P2P tipleri işlem referansını taşır.

Pazar yeri hedefleri (T183, §13.9 N1): `market-order`'da `targetId` siparişin kimliğidir. `market-listing`, `market-selling` ve `market-admin` bir kayda değil bir sayfaya götürür; `targetId` **`null`** döner, adres yalnız `targetType`'tır.

> **Parity çapası (T133a):** Katalog 06 §2.13 ile birebir aynıdır — ad, hedef ve sıra dahil; normatif kaynak kod enum'u `NotificationType`'dır. v3.0'da `ITEM_ESCROWED` → `PAYMENT_WINDOW_OPEN`, `TRADE_OFFER_SENT_TO_BUYER` → `DELIVERY_EXPECTED` (hedef taraf alıcıdan **satıcıya** geçti); `ITEM_RETURNED` ve `ADMIN_STEAM_BOT_ISSUE` kaldırıldı — item hiçbir zaman platformda bulunmadığı için iade edilecek eşya yok, platform Steam botu işletmiyor (02 §2.1, §15). Enum'a tip eklendiğinde bu tablo ve 06 §2.13 aynı commit'te güncellenir.

### 8.2 N2 — `GET /notifications/unread-count`

**Amaç:** Okunmamış bildirim sayısı (S05 header badge).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{ "unreadCount": 3 }
```

### 8.3 N3 — `POST /notifications/mark-all-read`

**Amaç:** Tümünü okundu işaretle (S11).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:**
```json
{ "markedCount": 3 }
```

### 8.4 N4 — `PUT /notifications/:id/read`

**Amaç:** Tek bildirim okundu (S11).

| Konu | Değer |
|------|-------|
| Auth | Authenticated |

**Response (200) `data`:** `null`

**Hatalar:** 404 `NOTIFICATION_NOT_FOUND`, 403 `FORBIDDEN`

---

## 9. Admin Endpoints

Tüm admin endpoint'leri `Authenticated + Admin rolü` gerektirir. Her endpoint kendi permission'ını kontrol eder.

**Permission listesi:**

| Permission | Açıklama |
|-----------|----------|
| `VIEW_FLAGS` | Flag'leri görüntüle |
| `MANAGE_FLAGS` | Flag onayla/reddet (AD4, AD5) + hesabı askıya al / askıyı kaldır (AD20, AD21) |
| `VIEW_TRANSACTIONS` | İşlemleri görüntüle |
| `MANAGE_SETTINGS` | Parametreleri yönet (AD9) + bakım/kesinti kontrolü (AD30, AD31) + cüzdan ekranı, ödeme/iade onayı ve depozit iade tavanını aşma (AD38–AD42) |
| `VIEW_USERS` | Kullanıcı detay görüntüle |
| `MANAGE_ROLES` | Rolleri yönet (süper admin) |
| `VIEW_AUDIT_LOG` | Audit log görüntüle |
| `CANCEL_TRANSACTIONS` | İşlemleri iptal et |
| `EMERGENCY_HOLD` | İşlemleri acil dondurma/kaldırma (AD19b, AD19c) + kullanıcı bazlı toplu dondurma (AD19d) |
| `VIEW_DISPUTES` | İtiraz kuyruğunu görüntüle (AD27, AD28) |
| `MANAGE_DISPUTES` | İtirazları çöz (AD29) + eskale edilmiş mutabakatı satıcı lehine kapatma (AD32) |
| `MANAGE_SANCTIONS` | Sanctions listesi yönet (AD22, AD23, AD24) |
| `VIEW_MONITORING` | İzleme ekranlarını görüntüle (AD43–AD51, T172s) |
| `VIEW_MARKET` | Pazar yeri ekranını görüntüle (§13.8; AD53, AD54, AD58 kodda, T192) |
| `MANAGE_MARKET` | Pazar yeri incelemesini sonuçlandır, ilan kaldır (§13.8; AD55–AD57, AD59; T192). Tek başına yetmez, `VIEW_MARKET` de gerekir |

> **Tek doğru kaynak §9.11'dir.** Yukarıdaki tablo okuma kolaylığı içindir; yetki kataloğunun normatif nüshası §9.11 `availablePermissions` (kodda `PermissionCatalog`, **15 giriş**).

### 9.1 AD1 — `GET /admin/dashboard`

> **Hedef (pazar yeri, §13.9; kodda yok):** `summaryCards.pendingMarketReviews`.

**Amaç:** Admin dashboard özet (S12). Permission: herhangi bir admin.

**Response (200) `data`:**
```json
{
  "summaryCards": {
    "activeTransactions": 42,
    "pendingFlags": 5,
    "dailyCompleted": 18,
    "weeklyCompleted": 128
  },
  "recentFlags": [
    {
      "id": "flag-guid",
      "transactionId": "tx-guid",
      "type": "PRICE_DEVIATION",
      "reviewStatus": "PENDING",
      "createdAt": "2026-03-16T13:00:00Z"
    }
  ]
}
```

`recentFlags`: Son 5 flag.

### 9.2 AD2 — `GET /admin/flags`

**Amaç:** Flag listesi (S13). Permission: `VIEW_FLAGS`. Paginated.

**Query Params:** `scope`, `type`, `reviewStatus`, `dateFrom`, `dateTo`, `sortBy`, `sortOrder`

`scope` (04 §8.2 "Flag kategorisi" filtresi — T100): `ACCOUNT_LEVEL` | `TRANSACTION_PRE_CREATE` (06 §2.21). Boş bırakılırsa tüm kategoriler döner; sunucu tarafı filtre olduğu için sayfalama + `totalCount` kategori seçiminde tutarlı kalır.

**Response (200) `data.items[]`:**
```json
{
  "id": "flag-guid",
  "transactionId": "tx-guid",
  "type": "PRICE_DEVIATION",
  "reviewStatus": "PENDING",
  "seller": { "steamId": "...", "displayName": "...", "avatarUrl": "..." },
  "itemName": "AK-47 | Redline",
  "price": 100.00,
  "stablecoin": "USDT",
  "marketPrice": 50.00,
  "createdAt": "2026-03-16T13:00:00Z"
}
```

Ek field: `pendingCount` — bekleyen flag sayısı (badge).

> **Hesap-flag kolonları (T100a — 04 §8.2):** `scope = ACCOUNT_LEVEL` satırlarında üç ek alan dolar (işlem flag'lerinde `null`): `signalSummary` (eşleşen ham tanımlayıcı — MULTI_ACCOUNT için cüzdan adresi, ABNORMAL_BEHAVIOR için patern; çevrilebilir değildir, frontend yalnız kolonu etiketler; tam IP/cihaz kanıtı AD3 `supportingSignals`'tedir), `linkedAccountCount` (MULTI_ACCOUNT eşleşen hesap sayısı; tipte yoksa `null`), `activeTransactionCount` (kullanıcının aktif işlem sayısı — AD3 `activeTransactions` ile aynı predikat).

> **Para alanları (T100 netleştirme):** AD2/AD3 flag yüzeyindeki para alanları (`price`, `marketPrice`, `flagDetail` sayısal alanları) JSON **number** olarak serialize olur (`decimal` DTO, kayıtlı `flagDetail` JSON'u zaten number). Bu, işlem (S07/S15) DTO'larındaki `string Price` (scale-6 string) konvansiyonundan **farklıdır** — flag fiyatları 2 ondalıklı item fiyatları olduğundan double precision riski ihmal edilebilir; flag yüzeyi kendi içinde tutarlıdır.

### 9.3 AD3 — `GET /admin/flags/:id`

**Amaç:** Flag detay (S14). Permission: `VIEW_FLAGS`.

**Response (200) `data`:**
```json
{
  "id": "flag-guid",
  "userId": "flagged-user-guid",
  "type": "PRICE_DEVIATION",
  "reviewStatus": "PENDING",
  "createdAt": "2026-03-16T13:00:00Z",

  "flagDetail": {
    "inputPrice": 100.00,
    "marketPrice": 50.00,
    "deviationPercent": 100.0
  },

  "transaction": {
    "id": "tx-guid",
    "status": "FLAGGED",
    "itemName": "AK-47 | Redline",
    "itemImageUrl": "https://steamcdn.../abc.png",
    "price": 100.00,
    "stablecoin": "USDT",
    "paymentTimeoutHours": 24,
    "createdAt": "2026-03-16T12:55:00Z"
  },

  "seller": {
    "steamId": "...", "displayName": "...", "avatarUrl": "...",
    "reputationScore": 4.8, "completedTransactionCount": 24, "accountAge": "6 ay"
  },
  "buyer": null,

  "historicalTransactionCount": 2,

  "activeTransactions": [
    {
      "id": "tx-guid",
      "status": "PAYMENT_RECEIVED",
      "itemName": "AWP | Asiimov",
      "price": 80.00,
      "stablecoin": "USDT",
      "role": "SELLER",
      "isOnHold": false,
      "createdAt": "2026-03-16T11:00:00Z"
    }
  ],

  "reviewedBy": null,
  "reviewedAt": null,
  "adminNote": null
}
```

> **`activeTransactions` (T100a — 04 §8.3 hesap-flag madde 4):** Flag'lenen kullanıcının aktif (terminal-olmayan) işlemleri; sayı = liste uzunluğu. "Aktif" tanımı AD19d (§9.22a) ile birebir: her iki taraf (`role` ∈ `SELLER` | `BUYER`), beş terminal durum (`COMPLETED`, `CANCELLED_TIMEOUT`/`_SELLER`/`_BUYER`/`_ADMIN`) hariç, `FLAGGED` dahil. `isOnHold = true` satırlar hâlâ aktiftir (listede kalır) ama bir sonraki toplu Hold'un (idempotent) atlayacağı satırları gösterir. Tüm flag türleri için döner; öncelikle hesap-flag S14 varyantı tüketir.

**`flagDetail` türe göre:**

| Tür | Yapı |
|-----|------|
| PRICE_DEVIATION | `{ inputPrice, marketPrice, deviationPercent }` |
| HIGH_VOLUME | `{ periodHours, transactionCount, totalVolume }` |
| ABNORMAL_BEHAVIOR | `{ pattern, description }` — `pattern` üreticiyi adlandırır: `DORMANT_ACCOUNT_HIGH_VALUE` (işlem öncesi, 02 §14.4) · `NON_DELIVERY_REPEAT` (hesap düzeyi, 02 §14.2 — `description` penceredeki işlemleri id, tür ve tarihle sayar) |
| MULTI_ACCOUNT | `{ matchType, matchValue, linkedAccounts: [{steamId, displayName}], supportingSignals: [{type, value, linkedAccounts: [{steamId, displayName}]}] }` |
| SANCTIONS_MATCH | Tipli projeksiyon **yok** — `flagDetail: null`. Eşleşen adres ve kaynak audit kaydındadır (§9.19, `SANCTIONS_LIST_ADDRESS_ADDED`); admin ekranı bu tip için jenerik bir not gösterir (T82) |
| DELIVERY_REVERSED | `{ transactionId, itemName, itemAssetId, deliveredBuyerAssetId, itemDeliveredAt, payoutEligibleAt, detectedAt, buyerVisibility, sellerVisibility, observedClassCount, expectedClassCount, detail }` |

`DELIVERY_REVERSED` (T129 — 02 §4.5.1): **hesap düzeyi** flag olduğu için satırın kendisi `transactionId` taşımaz (06 §3.12); işlem kimliği payload'dadır ve §14.2'nin saydığı tekrarın hangi işlemlerden geldiğini gösteren tek yerdir. `buyerVisibility` / `sellerVisibility` ∈ `Public` | `Private` | `Unavailable` (08 §2.3 üç değerli okuma); `observedClassCount` / `expectedClassCount` yalnız sayım rotası kullanıldığında dolar (teslimatta asset ID kaydedilmemişse), `detail` kontrolün ne gördüğünün insan-okur özetidir.

`MULTI_ACCOUNT.matchType` değerleri (güçlü sinyal — flag tetikleyici, 02 §14.3, 03 §7.4): `WALLET_PAYOUT`, `WALLET_REFUND`.
`MULTI_ACCOUNT.supportingSignals[].type` değerleri (destekleyici sinyal — tek başına flag tetiklemez, güçlü sinyal eşliğinde admin kanıtı olarak listelenir): `IP_ADDRESS`, `DEVICE_FINGERPRINT`, `SOURCE_ADDRESS`. Bilinen exchange/custodial adresleri admin tarafından `multi_account.exchange_addresses` SystemSetting'inde tutulur ve `SOURCE_ADDRESS` karşılaştırmasından hariç bırakılır (`NONE` = hariç adres yok).

### 9.4 AD4 — `POST /admin/flags/:id/approve`

**Amaç:** Flag onayla (S14). Permission: `MANAGE_FLAGS`.

**Request:**
```json
{ "note": "Fiyat makul, geçmişi temiz" }
```

`note`: Opsiyonel. Maksimum 2000 karakter (06 §3.12 `AdminNote` kolon genişliği); aşılırsa 400 `VALIDATION_ERROR`.

**Response (200) `data`:**
```json
{ "reviewStatus": "APPROVED", "transactionStatus": "CREATED", "reviewedAt": "..." }
```

**Hatalar:** 409 `ALREADY_REVIEWED`, 404 `FLAG_NOT_FOUND`, 400 `VALIDATION_ERROR` (note > 2000 karakter)

> **UI terminoloji notu:** API endpoint `/approve` kullanır, UI'da bu aksiyonun karşılığı **"İşleme Devam Et"** butonudur (flag false positive). Frontend mapping: `approve` → "İşleme Devam Et" (04 §S14).

### 9.5 AD5 — `POST /admin/flags/:id/reject`

**Amaç:** Flag reddet — işlem CANCELLED_ADMIN olur (S14). Permission: `MANAGE_FLAGS`.

> **UI terminoloji notu:** API endpoint `/reject` kullanır, UI'da bu aksiyonun karşılığı **"İptal Et"** butonudur (fraud doğrulanmış). Frontend mapping: `reject` → "İptal Et" (04 §S14).

**Request:**
```json
{ "note": "Fiyat manipülasyonu şüphesi" }
```

`note`: Opsiyonel. Maksimum 2000 karakter; aşılırsa 400 `VALIDATION_ERROR`.

**Response (200) `data`:**
```json
{ "reviewStatus": "REJECTED", "transactionStatus": "CANCELLED_ADMIN", "reviewedAt": "..." }
```

**Hatalar:** AD4 ile aynı (404 `FLAG_NOT_FOUND`, 409 `ALREADY_REVIEWED`, 400 `VALIDATION_ERROR`).

### 9.6 AD6 — `GET /admin/transactions`

> **Hedef (pazar yeri, §13.9; kodda yok):** `channel` alanı ve süzgeci.

**Amaç:** Tüm işlem listesi (S15). Permission: `VIEW_TRANSACTIONS`. Paginated.

**Query Params:** `status`, `statusGroup`, `stablecoin`, `network` *(T157: `TRON` \| `ETHEREUM` — kabul edilmiş işlemlerde ağa göre süzer; kabulden önceki ilan ağsızdır, süzgeçle gelmez)*, `dateFrom`, `dateTo`, `minAmount`, `maxAmount`, `search`, `sortBy`, `sortOrder`

`statusGroup` — 04 §8.4 "Durum" filtresinin çok-durumlu gruplarını sunucu tarafında ifade eder (tek `status` paramı yetmediği için). Değerler:

| `statusGroup` | Kapsadığı durumlar |
|---|---|
| `ACTIVE` | Terminal olmayan tüm durumlar (CREATED…ITEM_DELIVERED + FLAGGED) — AD1 dashboard `activeTransactions` sayacı ile birebir (`?tab=active` deep-link tutarlılığı). |
| `COMPLETED` | `COMPLETED` |
| `CANCELLED` | `CANCELLED_TIMEOUT`, `CANCELLED_SELLER`, `CANCELLED_BUYER`, `CANCELLED_ADMIN` |
| `FLAGGED` | `FLAGGED` (ACTIVE'in daralan alt kümesi) |
| `SETTLEMENT_REVIEW` *(T172l)* | Mutabakatı admin kararı bekleyenler: `ITEM_DELIVERED` ∧ `SettlementEscalatedAt` NOT NULL ∧ `SettlementVerifiedAt` NULL ∧ `DeliveryReversedAt` NULL (hold'da ya da aktif dispute'lu olanlar dahil — karar hâlâ bekleniyor). Durum kümesi değil; S15'te eskale vakaları SQL'siz bulmanın yolu. Kural tek yerde: `SettlementClearanceRule.AwaitsAdmin` |

`status` ve `statusGroup` birlikte verilirse ikisi de uygulanır (AND); S15 UI yalnızca birini gönderir.

**Response (200) `data.items[]`:**
```json
{
  "id": "tx-guid",
  "itemName": "AK-47 | Redline",
  "itemImageUrl": "https://steamcdn.../abc.png",
  "price": "100.00",
  "stablecoin": "USDT",
  "status": "COMPLETED",
  "seller": { "steamId": "...", "displayName": "...", "avatarUrl": "..." },
  "buyer": { "steamId": "...", "displayName": "...", "avatarUrl": "..." },
  "createdAt": "2026-03-16T10:00:00Z",
  "completedAt": "2026-03-16T17:00:00Z",
  "cancelledAt": null,
  "network": "ETHEREUM",
  "settlementAwaitingAdmin": false
}
```

`completedAt` / `cancelledAt`: işlemin terminal durumuna göre biri dolu, diğeri null (04 §8.4 "Tamamlanma/İptal" kolonu).

`settlementAwaitingAdmin` *(T172l)*: satır `SETTLEMENT_REVIEW` kümesindeyse `true` (04 §8.4 "Karar bekliyor" rozeti); süzgeç ve rozet aynı kuraldır.

`network` *(T157)*: işlemin ödeme ağı (`"TRON"` / `"ETHEREUM"`, makine değeri; etiket istemcide üretilir); alıcı kabul etmeden önce `null` (06 §1.4).

### 9.7 AD7 — `GET /admin/transactions/:id`

> **Hedef (pazar yeri, §13.9; kodda yok):** `channel`, sipariş no, sipariş süreleri, `payoutState`.

**Amaç:** İşlem tam admin görünümü (S16). Permission: `VIEW_TRANSACTIONS`.

T5'teki tüm alanlar + admin'e özel bölümler. **`network` *(T157)*:** işlemin ödeme ağı (`"TRON"` / `"ETHEREUM"` ya da kabulden önce `null`) — `paymentDetail`, `sellerPayoutDetail` ve `refundDetail` içindeki tx hash'leri bu ağın zincirindedir; istemci bağlantıyı ağa göre Tronscan ya da Etherscan olarak üretir (hash'in ağı satırın kendisinden okunur, tahmin edilmez; `null` = TRON, T148 kararı vi):

**Ek bölümler:**

| Bölüm | Açıklama |
|--------|----------|
| `statusHistory` | Her state geçişi: `[{ fromStatus, toStatus, changedAt, trigger }]` |
| `paymentDetail` | Blockchain detay: `{ paymentAddress, receivedAmount, receivedTxHash, blockConfirmations, confirmedAt }` |
| `sellerPayoutDetail` | Satıcı ödeme: `{ grossAmount, commission, gasFee, gasFeeFromCommission, gasFeeFromSeller, netAmount, txHash, sentAt }` |
| `refundDetail` | İade: `{ originalAmount, gasFee, netRefundAmount, refundAddress, txHash, refundedAt }` |
| `notificationHistory` | Gönderilen bildirimler: `[{ type, recipient, channels, sentAt, content }]` (`content` = gönderilen bildirim gövdesi, 04 §8.5 "içerik") |
| `disputeHistory` | Dispute'lar: `[{ id, type, status, autoCheckResult, escalatedAt, closedAt }]` |
| `flagHistory` | Flag'ler: `[{ id, type, reviewStatus, adminNote, reviewedAt }]` |
| `adminActions` | `{ canApproveFlag, canRejectFlag, canCancel, canClearSettlement }` — `canClearSettlement` *(T172l)*: AD32 (§9.22b) şu an kabul eder mi; AD32'nin ön koşullarının birebir aynısı (`SettlementClearanceRule.CanClear`, eşlik testi `ClearSettlement_Predicate_Matches_The_Endpoint_On_Every_Visibility_Row`). Çağıranın yetkisini içermez — istemci `MANAGE_DISPUTES` kontrolünü ekler |
| `settlement` *(T172l)* | Mutabakat (02 §4.5.1): `{ payoutEligibleAt, escalatedAt, escalationReason, escalationDetail, escalationDetailReason, verifiedAt, clearedByAdmin: { id, displayName, steamId } \| null, deliveryReversedAt, awaitingAdmin }`. İşlem ödeme penceresine girmeden (`PayoutEligibleAt`, eskalasyon, doğrulama, geri alma hepsi NULL) `null`. `escalationReason` kayıtlı `SettlementReviewReasons` kodudur (yalnız güçlenir — DEPLOY_RUNBOOK §I.1; etiket istemcide). `escalationDetail` kontrolün eskalasyon anındaki kendi özeti — tek kaydı `SettlementReviewRequiredEvent` outbox satırı olduğu için oradan okunur (`DELIVERY_BUYER_UNREADABLE` uyarısı atlanır) ve `retention.outbox_message_days` sonra `null` olur; `escalationDetailReason` özetin yazıldığı koddur, gerekçe sonradan güçlendiyse `escalationReason`'dan farklıdır (güçlendirme ikinci olay yayınlamaz). `clearedByAdmin` AD32 ile kapatan admin (`SettlementClearedByAdminId`), kontrol kendisi kapattıysa `null`. `awaitingAdmin` = AD6 `SETTLEMENT_REVIEW` kuralı |

### 9.8 AD8 — `GET /admin/settings`

**Amaç:** Platform parametreleri (S17). Permission: `MANAGE_SETTINGS`.

**Response (200) `data`:**
```json
{
  "settings": [
    {
      "key": "commission_rate",
      "value": "0.02",
      "category": "commission",
      "label": "Komisyon oranı",
      "description": "Komisyon oranı (%2)",
      "unit": "oran",
      "valueType": "number",
      "isEditable": true
    }
  ]
}
```

**Kategoriler (API lehçesi):** `timeout`, `commission`, `gas_fee`, `transaction_limits`, `new_account`, `cancel_rules`, `fraud_detection`, `buyer_identification`, `geo_blocking`, `age_verification`, `blockchain_health`, `wallet_security`, `reputation`, `platform_maintenance`, `retention`, `delivery_verification`, `settlement`, `marketplace` (T182; 06 §9.7'nin 44 ayarı)

> **Notlar:**
> - Yalnızca `SystemSettingsCatalog` (kod) içindeki anahtarlar döner (**133 giriş**: 129 `SystemSetting` satırı, 44'ü pazar yerinin (T182), + 4 ortam değişkeninden okunan cüzdan adresi — TRON ve Ethereum'un sıcak/soğuk adresleri; 2026-12-29 sayımı). `category`, DB `Category` kolonunun (06 §3.17, daha kaba) ince API lehçesidir — eşleme kataloğda tanımlıdır.
> - `valueType` ∈ `number` (int/decimal) | `boolean` | `string`. `value`, henüz yapılandırılmamış anahtarlarda `null` döner (06 §3.17 `IsConfigured = false`).
> - `isEditable` (bool, varsayılan `true`): `false` olan girişler **deployment yapılandırmasıdır**, `SystemSetting` satırları yoktur ve değerleri ortam değişkeninden okunur — bugün yalnız `reconciliation.hot_wallet_address` ve `reconciliation.cold_wallet_address` (05 §3.3, owner kararı 2026-09-16). S17 bu satırları düzenleme düğmesi olmadan gösterir; yine de denenirse AD9 422 `SETTING_READ_ONLY` döner.
> - DTO **etki-kapsamı** alanı taşımaz; S17 UI etkiyi (yeni işlem / runtime) kategoriden türetir (04 §8.6).
> - Sanctions taraması (yaptırımlı adres listesi) ayrı bir admin yüzeyinden yönetilir (T82) — SystemSetting değildir; bu yüzden kategori listesinde `sanctions_screening` yoktur.

### 9.9 AD9 — `PUT /admin/settings/:key`

> **Pazar yeri (T182):** `marketplace.enabled` T207'ye kadar `true` yapılamaz; 400 `VALIDATION_ERROR` döner. Bir ayarı bağlı olduğu ayarla çelişen değere getirmek de 400'dür (06 §9.7 "Sınır"; ör. yeni hesap sınırı olağan sınırı aşamaz, `marketplace.tron.order_cap` 0 iken TRON açılamaz).
>
> **Hedef (pazar yeri, §13.8; kodda yok, T207):** ön koşulu sağlanmayan açma 422 `SETTING_PRECONDITION_NOT_MET`.

**Amaç:** Tek parametre güncelleme (S17). Permission: `MANAGE_SETTINGS`.

**Request:**
```json
{ "value": "3" }
```

**Response (200) `data`:**
```json
{ "key": "commission_rate", "value": "3", "updatedAt": "..." }
```

**Hatalar:** 404 `SETTING_NOT_FOUND`, 400 `VALIDATION_ERROR`, 422 `SETTING_READ_ONLY` (ortam değişkeninden okunan anahtar — panelden değiştirilemez; sunucudaki değeri değiştirip backend ile blockchain sidecar'ı yeniden başlatmak gerekir, 05 §3.3)

### 9.10 AD10 — `GET /admin/steam-accounts`

**Bu endpoint kaldırılmıştır (v3.0, P2P geçişi).**

Platform Steam hesabı işletmediği için listelenecek bot hesabı, izlenecek emanet item sayısı veya günlük trade offer kotası yoktur (02 §15, 05 §3.2, 06 §3.10). `VIEW_STEAM_ACCOUNTS` yetkisi, S18 admin ekranı ve `PlatformSteamBotStatus` enum'u da kaldırılmıştır.

Steam tarafındaki tek izleme noktası salt okunur API çağrılarının sağlığıdır; bu, genel platform sağlık göstergeleri içinde raporlanır.

> Alt bölüm numarası bilinçli korundu — §9.11 ve sonrası referanslarının kayması engellendi.

### 9.11 AD11 — `GET /admin/roles`

**Amaç:** Rol listesi (S19). Permission: `MANAGE_ROLES`.

**Response (200) `data`:**
```json
{
  "roles": [
    {
      "id": "role-guid",
      "name": "Flag Yöneticisi",
      "description": "Flag'leri görüntüleyebilir ve yönetebilir",
      "permissions": ["VIEW_FLAGS", "MANAGE_FLAGS"],
      "assignedUserCount": 3,
      "createdAt": "2026-03-01T10:00:00Z"
    }
  ],
  "availablePermissions": [
    { "key": "VIEW_FLAGS", "label": "Flag'leri görüntüle" },
    { "key": "MANAGE_FLAGS", "label": "Flag'leri yönet" },
    { "key": "VIEW_TRANSACTIONS", "label": "İşlemleri görüntüle" },
    { "key": "MANAGE_SETTINGS", "label": "Parametreleri yönet" },
    { "key": "VIEW_USERS", "label": "Kullanıcı detay görüntüle" },
    { "key": "MANAGE_ROLES", "label": "Rolleri yönet" },
    { "key": "VIEW_AUDIT_LOG", "label": "Audit log görüntüle" },
    { "key": "CANCEL_TRANSACTIONS", "label": "İşlemleri iptal et" },
    { "key": "EMERGENCY_HOLD", "label": "İşlemleri acil dondurma/kaldırma" },
    { "key": "VIEW_DISPUTES", "label": "İtirazları görüntüle" },
    { "key": "MANAGE_DISPUTES", "label": "İtirazları çöz" },
    { "key": "MANAGE_SANCTIONS", "label": "Sanctions listesi yönet" },
    { "key": "VIEW_MONITORING", "label": "İzleme ekranlarını görüntüle" },
    { "key": "VIEW_MARKET", "label": "Pazar yerini görüntüle" },
    { "key": "MANAGE_MARKET", "label": "Pazar yerini yönet" }
  ]
}
```

> **Not (v3.0, P2P geçişi):** Katalog **14 → 12** yetkiye indi. `VIEW_STEAM_ACCOUNTS` ve `MANAGE_STEAM_RECOVERY` kaldırılmıştır (T132) — platform Steam hesabı işletmediği için koruyacakları S18 ekranı, emanet item listesi ve recovery kuyruğu yoktur (02 §15, 05 §3.2; kaldırılan uçlar §9.10 AD10, §9.28 AD25, §9.29 AD26). Kaldırılan iki yetki hiçbir endpoint'te enforce edilmiyordu; katalogda kalmaları yalnızca var olmayan bir ekran için rol tanımlanabilmesine yol açıyordu.
>
> **Parity çapası (T133a):** Bu liste kod kataloğunun (`PermissionCatalog.All`, `backend/src/Modules/Skinora.Admin/Application/Permissions/PermissionCatalog.cs`) birebir aynasıdır — anahtar, etiket ve sıra dahil. Katalogda bir yetki eklenir veya kaldırılırsa üç doküman nüshası **aynı commit'te** güncellenir: §9.11 (tek doğru kaynak), §9 permission tablosu ve 04 §8.8 yetki matrisi. Doğrulama: üç tablonun anahtar kümesi ile `PermissionCatalog.All` arasındaki fark boş olmalıdır.
>
> **Not:** `MANAGE_SANCTIONS` 04 §8.8 "Sanctions listesi yönet" satırının string identifier'ıdır — 02 §21.1 sanctions screening listesinin admin CRUD'unu (AD22/AD23/AD24) kapsar. `MANAGE_SETTINGS`'ten ayrıdır (least-privilege): sanctions listesi yöneten admin sistem ayarlarına dokunmaz. T82 wire eder; T39 yalnızca katalog girişini sağlar.

### 9.12 AD12 — `POST /admin/roles`

**Amaç:** Yeni rol oluşturma (S19). Permission: `MANAGE_ROLES`.

**Request:**
```json
{
  "name": "İşlem Denetçisi",
  "description": "İşlemleri görüntüleyebilir",
  "permissions": ["VIEW_TRANSACTIONS", "VIEW_FLAGS"]
}
```

**Response (201) `data`:**
```json
{ "id": "role-guid", "name": "İşlem Denetçisi", "permissions": [...], "createdAt": "..." }
```

**Hatalar:** 409 `ROLE_NAME_EXISTS`, 400 `VALIDATION_ERROR`

### 9.13 AD13 — `PUT /admin/roles/:id`

**Amaç:** Rol güncelleme (S19). Permission: `MANAGE_ROLES`. AD12 ile aynı request/response yapısı.

**Hatalar:** AD12 + 404 `ROLE_NOT_FOUND`

### 9.14 AD14 — `DELETE /admin/roles/:id`

**Amaç:** Rol silme (S19). Permission: `MANAGE_ROLES`.

**Response (200) `data`:** `null`

**Hatalar:** 404 `ROLE_NOT_FOUND`, 422 `ROLE_HAS_USERS`

### 9.15 AD15 — `GET /admin/users`

**Amaç:** Kullanıcı dizini — hem S19 rol atamasının listesi, hem S20 kullanıcı detayının giriş kapısı. Permission: **`VIEW_USERS` VEYA `MANAGE_ROLES`** (herhangi biri yeterli). Paginated.

> **Neden iki yetki:** uç salt-okunur bir listelemedir; rol *atama* AD12–AD14/AD17'de kalır ve `MANAGE_ROLES` ister. Yalnız `MANAGE_ROLES` istendiği sürece, `VIEW_USERS` taşıyan bir admin AD16 detay sayfasını açabiliyor ama ona giden dizini göremiyordu — SteamID'yi ezbere bilmediği sürece sayfaya hiç ulaşamıyordu (backlog `AdminUsersDirectoryPermissionMismatch`).

**Query Params:** `search`, `roleId`

**Response (200) `data.items[]`:**
```json
{
  "id": "user-guid",
  "steamId": "76561198012345678",
  "displayName": "AdminUser1",
  "avatarUrl": "https://steamcdn.../abc.jpg",
  "role": { "id": "role-guid", "name": "Flag Yöneticisi" }
}
```

### 9.16 AD16 — `GET /admin/users/:steamId`

> **Hedef (pazar yeri, §13.9; kodda yok):** `market` bölümü.

**Amaç:** Kullanıcı detay (S20). Permission: `VIEW_USERS`.

**Response (200) `data`:**
```json
{
  "profile": {
    "id": "user-guid",
    "steamId": "76561198012345678",
    "displayName": "PlayerOne",
    "avatarUrl": "https://steamcdn.../abc.jpg",
    "accountStatus": "ACTIVE",
    "accountAge": "6 ay",
    "createdAt": "2025-09-16T08:00:00Z",
    "reputationScore": 4.8,
    "isSuspended": false,
    "suspendedAt": null,
    "suspensionReason": null,
    "suspensionExpiresAt": null,
    "activeTransactionCount": 1,
    "hasTransactionOnHold": false,
    "completedTransactionCount": 24,
    "successfulTransactionRate": 0.80,
    "cancelRate": 0.20
  },
  "stats": {
    "totalTransactions": 30,
    "completedTransactions": 24,
    "cancelledTransactions": 4,
    "flaggedTransactions": 2,
    "successfulTransactionRate": 0.80,
    "totalVolume": "5420.00",
    "lastTransactionAt": "2026-03-15T18:00:00Z"
  },
  "walletHistory": [
    { "type": "seller", "network": "TRON", "address": "TXyz...", "setAt": "2026-03-01T00:00:00Z", "current": true },
    { "type": "seller", "network": "ETHEREUM", "address": "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed", "setAt": "2026-10-18T09:00:00Z", "current": true },
    { "type": "seller", "network": "TRON", "address": "TPrev...", "setAt": "2025-11-01T00:00:00Z", "current": false }
  ],
  "flagHistory": [
    { "id": "...", "type": "PRICE_DEVIATION", "transactionId": "...", "reviewStatus": "APPROVED", "createdAt": "..." }
  ],
  "disputeHistory": [
    { "id": "...", "type": "PAYMENT", "transactionId": "...", "status": "CLOSED", "createdAt": "..." }
  ],
  "frequentCounterparties": [
    { "steamId": "...", "displayName": "...", "transactionCount": 3, "lastTransactionAt": "..." }
  ]
}
```

`accountStatus`: `ACTIVE`, `SUSPENDED`, `DEACTIVATED`, `DELETED`. `flagHistory[].transactionId` ACCOUNT_LEVEL flag'lerde `null` (06 §3.12). `stats.totalVolume` tamamlanan işlemlerin toplamı (invariant 2-ondalık string); tamamlanan işlem yoksa `null`. `frequentCounterparties` en sık işlem yapılan en fazla 10 karşı taraf (wash-trading sinyali, 04 §8.9.7). `profile.activeTransactionCount` / `hasTransactionOnHold` → 04 §8.9.1 koşullu durum badge'leri (terminal-olmayan işlem sayısı + EMERGENCY_HOLD; AD1/AD19d "aktif" tanımıyla birebir). `profile.completedTransactionCount` / `successfulTransactionRate` / `cancelRate` → 04 §8.9.1 itibar skoru breakdown'u (skoru oluşturan denormalize sayaçlar; `cancelRate = 1 − successfulTransactionRate`, ikisi de 0..1 kesir, oran `null` ise ikisi de `null` — 07 §5.1 deseni). `walletHistory` mevcut adresleri (`current: true`, ağ başına `UserWalletAddress` satırlarından — T146; önce `seller` sonra `buyer`, her türde TRON → ETHEREUM) + her değişimde kaydedilen önceki adresleri (`current: false`, en yeni önce; 04 §8.9.3, WalletAddressHistory T105b) içerir. Her giriş `network` taşır (T146); Ethereum adresi EIP-55 gösterim biçimindedir. İşlem geçmişi bu response'a dahil değil — AD16b.

### 9.17 AD16b — `GET /admin/users/:steamId/transactions`

**Amaç:** Kullanıcının işlem geçmişi (S20 tablo). Permission: `VIEW_USERS`. Paginated.

Response: AD6 ile aynı yapı, bu kullanıcıya filtrelenmiş.

### 9.18 AD17 — `PUT /admin/users/:id/role`

**Amaç:** Kullanıcıya rol ata/değiştir (S19). Permission: `MANAGE_ROLES`.

**Request:**
```json
{ "roleId": "role-guid" }
```

`roleId: null` → rol kaldırır.

**Response (200) `data`:**
```json
{ "userId": "user-guid", "role": { "id": "...", "name": "..." }, "assignedAt": "..." }
```

**Hatalar:** 404 `USER_NOT_FOUND`, 404 `ROLE_NOT_FOUND`

### 9.19 AD18 — `GET /admin/audit-logs`

**Amaç:** Audit log listesi (S21). Permission: `VIEW_AUDIT_LOG`. Paginated.

**Query Params:** `category`, `dateFrom`, `dateTo`, `search`, `transactionId`

**Response (200) `data.items[]`:**
```json
{
  "id": "log-guid",
  "category": "FUND_MOVEMENT",
  "action": "WALLET_ESCROW_RELEASE",
  "actor": { "steamId": "...", "displayName": "System" },
  "subject": { "steamId": "...", "displayName": "SellerPlayer" },
  "transactionId": "tx-guid",
  "detail": { "amount": "99.70", "stablecoin": "USDT", "txHash": "abc123..." },
  "createdAt": "2026-03-16T17:00:00Z"
}
```

`category`: `FUND_MOVEMENT`, `ADMIN_ACTION`, `SECURITY_EVENT`. `subject`: Opsiyonel.

`search`: serbest metin filtresi — hem `EntityId` (ayar anahtarı, işlem/varlık ID) hem de ilgili kullanıcının (actor veya subject) Steam ID'si / görünen adı üzerinde eşleşir; böylece 04 §8.10 "Kullanıcı: Steam ID veya kullanıcı adı" filtresi gerçek kişilere çözümlenir (EntityId bir Guid taşısa bile). Kullanıcı eşleşmesi soft-delete query filter'ını yok sayar (anonimleştirilmiş kullanıcı kimliği silindiği için eşleşmeyi durdurur — 02 §19). (T106)

### 9.20 AD19 — `POST /admin/transactions/:id/cancel`

**Amaç:** Admin doğrudan işlem iptali. Permission: `CANCEL_TRANSACTIONS`.

**Request:**
```json
{ "reason": "Yasal talep nedeniyle işlem iptal edildi" }
```

`reason`: Zorunlu, min 10 karakter.

**Response (200) `data`:**
```json
{
  "status": "CANCELLED_ADMIN",
  "cancelledAt": "2026-03-16T15:00:00Z",
  "paymentRefunded": true
}
```

**İptal edilebilir state'ler:** CREATED, ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED, FLAGGED (02 §7).

**İptal edilemez:** ITEM_DELIVERED (item alıcıya teslim edilmiş ve mutabakat penceresi işliyor — standart iptal/para iadesi uygulanamaz; alıcı lehine tek çıkış AD29 dispute çözümüdür, §9.30), COMPLETED, CANCELLED_*, REFUNDED. Hold'daki işlem de reddedilir: hold bir statü değil, statünün üzerine binen bir bayraktır (`isOnHold`) — önce AD19c ile kaldırılır (§9.22).

**İade kuralları:** Yalnızca para hareket eder. Ödeme alınmışsa (PAYMENT_RECEIVED) alıcıya iade edilir — fiyat + komisyon (+ TRON'da ağ ücreti satırı, sweep öncesi iadede tam — 02 §4.6, K8) − gas fee (02 §4.4); ödeme alınmamışsa iade yoktur. **T176 (⚠ PARA):** depozite gelmiş ama henüz işlenmemiş ödeme varsa (05 §12.7) o da satır satır iade edilir; işlem durumu tek başına ölçü değildir. **`paymentRefunded`:** `true`, kabul edilmiş ödemenin iadesinin **istendiğini** ya da iptalle birlikte henüz işlenmemiş bir ödemenin iadesinin açıldığını söyler. İstenen iade birkaç saniye sonra açılır; ağ ücreti düşünce eşiğin altında kalırsa **açılmaz**, para depozittedir ve yönetici alarm alır (cevap yine `true`'dur). `false`: iade istenmedi ve açılmadı — ödeme yok, işlenmemiş ödeme iade eşiğinin altında, ödemeye karar verilemedi, alıcının iade adresi yok ya da işlemde kaynağı bilinmeyen eski bir iade var. Karar verilemeyen ödeme sonraki taramalarda yeniden denenir, iadesi sonradan açılabilir. Denetim kaydındaki `PaymentRefunded` yalnız kabul edilmiş ödemenin iadesinin istendiğini söyler (05 §12.7). **Item iadesi diye bir işlem yoktur:** platform item'ı hiçbir aşamada tutmaz, iptal anında item nerede duruyorsa orada kalır (02 §3.2). Yanıttaki `itemReturned` alanı v3.0'da kaldırıldı (§7.7 ile aynı gerekçe).

**Hatalar (T176 eki):** 409 `TRANSACTION_CHANGED_CONCURRENTLY` — işlem okunduktan sonra değişti (ör. tam o anda ödemeye karar verildi); hiçbir şey yazılmaz, yeniden denenir.

**Hatalar:** 409 `INVALID_STATE_TRANSITION`, 422 `CANNOT_CANCEL_AT_DELIVERY_STAGE` (ITEM_DELIVERED+), 404 `TRANSACTION_NOT_FOUND`, 400 `VALIDATION_ERROR`

### 9.21 AD19b — `POST /admin/transactions/:id/emergency-hold`

**Amaç:** Aktif işlemi acil dondurma (sanctions, hesap ele geçirme vb.). Permission: `EMERGENCY_HOLD`.

> **Otomatik tetikleme:** Sanctions screening eşleşmesi tespit edildiğinde sistem bu endpoint'i kullanıcının tüm aktif işlemleri için otomatik olarak çağırır (03 §11a.3). Admin panelinde otomatik hold'lar "Auto-Hold — Sanctions Match" etiketi ile gösterilir.

**Request:**
```json
{ "reason": "Sanctions eşleşmesi tespit edildi — cüzdan adresi OFAC listesinde" }
```

`reason`: Zorunlu, min 10 karakter.

**Response (200) `data`:**
```json
{
  "status": "EMERGENCY_HOLD",
  "frozenAt": "2026-03-20T10:00:00Z",
  "previousStatus": "PAYMENT_RECEIVED"
}
```

**Hold uygulanabilir state'ler:** Tüm aktif state'ler (CREATED → ITEM_DELIVERED + FLAGGED).

**Hatalar:** 409 `ALREADY_ON_HOLD`, 409 `INVALID_STATE_TRANSITION` (COMPLETED, CANCELLED_*), 409 `TRANSACTION_CHANGED_CONCURRENTLY` *(T172t — işlem o sırada değişti; dondurma yazılmaz, yeniden denenir)*, 404 `TRANSACTION_NOT_FOUND`, 403 `INSUFFICIENT_PERMISSION`

### 9.22 AD19c — `POST /admin/transactions/:id/release-hold`

**Amaç:** Emergency hold kaldırma — işlem kaldığı yerden devam eder. Permission: `EMERGENCY_HOLD`.

**Request:**
```json
{ "action": "RESUME", "note": "Sanctions kontrolü temiz — hold kaldırıldı" }
```

`action`: `RESUME` (devam et) veya `CANCEL` (iptal et). `note`: Zorunlu.

**RESUME response (200) `data`:**
```json
{
  "status": "PAYMENT_RECEIVED",
  "releasedAt": "2026-03-20T12:00:00Z",
  "action": "RESUME"
}
```

İşlem `previousStatus`'a döner. Timeout freeze kalkar, kalan süre korunarak `expiresAt` ileri kaydırılır. **T176 (⚠ PARA):** dondurma sırasında kesinleşmiş ödeme varsa hemen işlenir; `status` ödeme işlendikten sonraki durumdur (ör. `SELLER_CONFIRMED`'de dondurulmuş işlemde `PAYMENT_RECEIVED`). **T178 (⚠ PARA):** satıcı ödemesi dondurma sırasında zincirde onaylandıysa işlem hemen tamamlanır ve `status` `COMPLETED` döner. Tamamlanma o anda yazılamazsa cevap yine 200'dür (`ITEM_DELIVERED`); dakikalık tarama tamamlar.

**CANCEL response (200) `data`:**
```json
{
  "status": "CANCELLED_ADMIN",
  "releasedAt": "2026-03-20T12:00:00Z",
  "action": "CANCEL",
  "paymentRefunded": true
}
```

**CANCEL dalı kuralları:**

| `previousStatus` | CANCEL izinli mi | İade kuralları |
|-------------------|------------------|----------------|
| CREATED, ACCEPTED, SELLER_CONFIRMED | Evet | Ödeme henüz alınmamıştır → iade doğmaz; item zaten satıcının envanterindedir. İstisna (T176, ⚠ PARA): dondurma sırasında kesinleşmiş ödeme geç ödeme gibi iade edilir; `paymentRefunded` bu iade açıldıysa `true` döner (§9.20) |
| PAYMENT_RECEIVED | Evet | Ödeme alıcıya iade edilir (fiyat + komisyon (+ TRON'da ağ ücreti satırı, sweep öncesi iadede tam — 02 §4.6, K8) − gas fee). Item'a dokunulmaz — iptal anında nerede duruyorsa orada kalır (02 §3.2). `paymentRefunded: true` iadenin istendiğini söyler; eşik altında kalırsa açılmaz, yönetici alarm alır (§9.20) |
| FLAGGED | Evet | İade yok — FLAGGED yalnız işlem oluşturma anında set edilir, o noktada ödeme henüz alınmamıştır (05 §4.2) |
| ITEM_DELIVERED | **Hayır** | Item zaten alıcıda ve mutabakat penceresi işliyor — standart iptal/para iadesi uygulanamaz. CANCEL reddedilir (422 `CANNOT_CANCEL_AT_DELIVERY_STAGE`), yalnızca RESUME izinli; alıcı lehine çıkış yolu AD29 dispute çözümüdür (§9.30) |

> **Tasarım kararı:** ITEM_DELIVERED → EMERGENCY_HOLD → CANCEL zinciri yasaktır. Bu, AD19'daki "ITEM_DELIVERED'da standart iptal uygulanamaz" kuralıyla tutarlıdır. Admin bu durumda yalnızca RESUME yapabilir; exceptional resolution (ör. yanlış item teslimi) ayrı bir süreçle ele alınır. **(WP5)** Bu yetkilendirilmiş "ayrı süreç" admin dispute çözümüdür (AD29 §9.30): ITEM_DELIVERED'da açılan WRONG_ITEM/DELIVERY dispute'u buyer-favor çözüldüğünde işlem `AdminResolveRefund` ile `REFUNDED`'a geçer (alıcıya iade). Fiziksel item geri-alma WP6/manuel kapsamındadır.

**Hatalar:** 409 `NOT_ON_HOLD`, 400 `VALIDATION_ERROR`, 422 `CANNOT_CANCEL_DELIVERED_HOLD` (ITEM_DELIVERED hold'unda CANCEL denemesi), 409 `TRANSACTION_CHANGED_CONCURRENTLY` *(T176 — işlem o sırada değişti; hiçbir şey yazılmaz, yeniden denenir)*

### 9.22a AD19d — `POST /admin/transactions/hold-by-user/:userId`

**Amaç:** Bir kullanıcının **tüm aktif işlemlerine** toplu EMERGENCY_HOLD uygulama (04 §8.3 hesap-flag "Hold" aksiyonu, 03 §8.8 — T100). Permission: `EMERGENCY_HOLD` (AD19b/c ile aynı yetki). `:userId`, flag detayında (AD3 `userId`) dönen flag'lenmiş kullanıcının iç Guid'idir.

**Request:**
```json
{ "reason": "Çoklu hesap tespiti — tüm aktif işlemler donduruldu" }
```

`reason`: Zorunlu, ≥ 10 karakter (AD19b ile tutarlı).

**Response (200) `data`:**
```json
{
  "heldCount": 3,
  "appliedAt": "2026-03-20T12:00:00Z",
  "heldTransactionIds": ["tx-guid-1", "tx-guid-2", "tx-guid-3"]
}
```

**Davranış:** Kullanıcının (satıcı **veya** alıcı olduğu) silinmemiş, hold'da olmayan, terminal olmayan işlemleri seçilir; her biri için AD19b ile birebir aynı sıra uygulanır (T50 freeze pre-pass → state machine `ApplyEmergencyHold` → `EmergencyHoldAppliedEvent` bildirim fan-out → `EMERGENCY_HOLD_APPLIED` audit), tek `SaveChanges` ile atomik commit. Zaten hold'da olan işlemler `!IsOnHold` filtresiyle atlanır → çağrı **idempotent**'tir (tekrar koşumu `heldCount: 0` döner). Aktif işlem yoksa 200 + `heldCount: 0` (no-op). Mevcut T54 `FraudFlagService` sanctions otomatik cascade'i ile aynı seçim mantığını paylaşır.

**Hatalar:** 400 `VALIDATION_ERROR` (reason < 10 karakter), 409 `TRANSACTION_CHANGED_CONCURRENTLY` *(T172t — işlemlerden biri o sırada değişti; hiçbiri dondurulmaz, yeniden denenir)*

> **Not:** Hesap-flag varyantının diğer iki aksiyonu — "Flag Kaldır" (AD4 approve) ve "Askıya Al" (hesap askıya alma) — bu endpoint kapsamı dışındadır. "Askıya Al" için kullanıcı durum modeli + auth pipeline enforcement gerektiğinden ayrı bir görevde (S20 / kullanıcı yönetimi, AD20) ele alınır.

### 9.22b AD32 — `POST /admin/transactions/:id/clear-settlement`

**Amaç:** Eskale edilmiş bir **mutabakat kontrolünü satıcı lehine kapatma** (02 §4.5.1, T129 düzeltme turu). Permission: `MANAGE_DISPUTES` — bu bir iptal değil, platformun karara bağlayamadığı bir mutabakatta iki taraf arasında hakemliktir; AD29 ile aynı yetki sınıfı.

> **Neden ayrı bir uç gerekti:** payout kuyruğu, sweep kuyruğu ve `COMPLETED` guard'ının üçü de `SettlementVerifiedAt`'i okur ve o kolonun tek yazarı, sonuca varamayan kontrolün kendisiydi. Karar girdisi hiç üretilememiş işlemlerde (bkz. `SETTLEMENT_NO_DELIVERY_REFERENCE`, DEPLOY_RUNBOOK §I.5) kontrol sonsuza kadar sonuçsuz kalıyor, `admin_resolve_refund` ise yalnız **alıcının** açabileceği bir dispute üzerinden ateşlendiği için erişilemiyordu: dürüst satıcı hiç ödenemiyor, alıcının parası süresiz donuyordu. Bu uç o boşluğu kapatır. Kolonu veritabanında elle damgalamak **yasaktır** (DEPLOY_RUNBOOK §I.4) — bu uç aynı damgayı audit + history + gerekçe ile atar.

**Request:**
```json
{ "reason": "Alıcı teslimatı onaylamış, Steam trade geçmişinde geri alma yok" }
```

`reason`: Zorunlu, min 10 karakter (AD19 ile tutarlı).

**Response (200) `data`:**
```json
{
  "status": "ITEM_DELIVERED",
  "settlementVerifiedAt": "2026-03-20T12:00:00Z",
  "escalationReason": "SETTLEMENT_NO_DELIVERY_REFERENCE"
}
```

**Davranış:** `SettlementVerifiedAt` (karar anı) ve `SettlementClearedByAdminId` (kararı veren) damgalanır; **statü değişmez** ve hiçbir state machine trigger'ı ateşlenmez — `COMPLETED` yine payout'un arkasından, `PayoutCompletedConsumer` üzerinden gelir. Yan etkiler: `AdminClearSettlement` etiketli `TransactionHistory` satırı (aktör ADMIN; geçiş olmadığı için enum trigger değil etiket — genesis satırı emsali) ve `SETTLEMENT_CLEARED_ADMIN` audit satırı (`OldValue` eskalasyonu, `NewValue` damgayı ve gerekçeyi taşır). Hepsi tek `SaveChanges` ile atomik. Payout bir sonraki `SellerPayoutQueueJob` turunda kuyruğa girer.

**Ön koşullar:** İşlem `ITEM_DELIVERED` olmalı, hold'da ve aktif dispute'lu olmamalı, mutabakat henüz sonuçlanmamış olmalı (`SettlementVerifiedAt` ve `DeliveryReversedAt` NULL) ve **eskale edilmiş** olmalı (`SettlementEscalatedAt` NOT NULL). Sonuncusu bilinçli bir sınırdır: admin, platformun sorduğu vakayı kapatır — kontrolün penceresi dolmadan satıcıyı ödeme yoluna sokmanın bir yolu değildir.

**Karşı yön yoktur.** Alıcı lehine karar (iade) dispute üzerinden AD29'dur; iki kol **aynı sonucu üretmez** — yalnız otomatik geri alma dalı `DeliveryReversedAt` yazar, dolayısıyla itibar paydası (06 §3.1) ve `DELIVERY_REVERSED` fraud flag'i yalnız orada oluşur.

**Hatalar:** 422 `SETTLEMENT_NOT_ESCALATED`, 422 `SETTLEMENT_ALREADY_RESOLVED`, 409 `INVALID_STATE_TRANSITION` (statü ITEM_DELIVERED değil / hold / aktif dispute), 409 `TRANSACTION_CHANGED_CONCURRENTLY` *(T172l — ön koşullar geçtikten sonra satır değişti: aynı anda gelen ikinci AD32, dispute ya da hold; `RowVersion` çakışması. Damga, history ve audit tek `SaveChanges`'ta olduğu için hiçbiri yazılmaz; istemci detayı yeniler ve yeniden karar verilir. Önceden işlenmemiş 500'dü)*, 404 `TRANSACTION_NOT_FOUND`, 400 `VALIDATION_ERROR`

**Ön yüz *(T172l)*:** S16 "Satıcı lehine kapat" düğmesi (04 §8.5) — AD7 `adminActions.canClearSettlement` ∧ `MANAGE_DISPUTES` ise görünür; her hata kodu kendi Türkçe mesajıyla gösterilir.

### 9.23 AD22 — `GET /admin/sanctions/addresses`

**Amaç:** Sanctions listesindeki cüzdan adreslerini sayfalı görüntüleme (02 §21.1, 03 §11a.3, 06 §3.25). Permission: `MANAGE_SANCTIONS`. Paginated.

**Query Params:** `network` (`TRON` | `ETHEREUM`, default `TRON` — §1.3, T145; tanınmayan değer, ör. T145 öncesinin `TRC-20`'si, boş sayfa döner), `source` (`OFAC` | `EU` | `UN` | `MANUAL`), `search` (adres substring eşleşmesi), `isActive` (default `true` — admin paneli aktif satırları gösterir, deaktif arşiv görmek için `false`), `sortBy` (`listedAt` default, `address`), `sortOrder` (`asc`, `desc` default), `page`, `pageSize` (max 100).

**Response (200) `data.items[]`:**
```json
{
  "id": "guid",
  "address": "TXyz1234567890abcdef1234567890abcd",
  "network": "TRON",
  "source": "MANUAL",
  "reason": "FBI bildirim no. 2026-04-12 / sahtekarlık şikayeti",
  "listedAt": "2026-04-12T10:00:00Z",
  "addedBy": { "id": "admin-guid", "displayName": "AdminUser1" },
  "isActive": true,
  "createdAt": "2026-04-12T10:00:00Z",
  "updatedAt": "2026-04-12T10:00:00Z"
}
```

`addedBy`: MANUAL kaynak için admin objesi (`null` döndürülmez); OFAC/EU/UN auto-sync için `null` (SYSTEM aktör — post-MVP).

`createdAt` / `updatedAt` **nullable (T172m, backlog `CreatedAtNotStampedOnNonAuditable`):** T172m'den önce kaydedilen satırlarda bu iki alan veritabanında damgasızdır (`0001-01-01`); uç o değeri `null` döndürür, uydurma tarih yazılmaz. T172m'den sonra eklenen satırda `createdAt = updatedAt = listedAt`; AD24 devre dışı bırakınca `updatedAt` tazelenir. Satırın listeye giriş zamanı her zaman `listedAt`'tedir.

**Hatalar:** 403 `INSUFFICIENT_PERMISSION`, 400 `VALIDATION_ERROR` (sayfalama parametreleri)

### 9.24 AD23 — `POST /admin/sanctions/addresses`

> **Pazar yeri (T194, ⚠ GÜVENLİK):** onay bekleyen siparişlere sabitlenmiş adresler de taranır: adresin sahibi işaretlenir, sipariş `ACCOUNT_RESTRICTED` ile kapanır (05 §12.6). Sahibi, adres listeye girdikten **sonra** kapanmış siparişlerde de aranır: sipariş arada kapansa da (süre işi, ret, vazgeçme) işaret kaçmaz. Sahibi işaretlenemeyen ya da kapanamayan sipariş kalırsa istek 500 `INTERNAL_ERROR` döner; yinelenince kalan sahip işaretlenir, kalan sipariş kapanır. Adres listeye girmeden 1 dakikadan daha önce kapanmış sipariş kimseyi işaretletmez; son 1 dakikada kapanan sayılır, çünkü kapanış anı işlemin başında yazılır.

**Amaç:** Listeye yeni yaptırımlı adres ekleme. Permission: `MANAGE_SANCTIONS`.

**Request:**
```json
{
  "address": "TXyz1234567890abcdef1234567890abcd",
  "network": "TRON",
  "source": "MANUAL",
  "reason": "FBI bildirim no. 2026-04-12 / sahtekarlık şikayeti"
}
```

`address`: Zorunlu. Doğrulayıcı ağa göre seçilir (T145): `TRON` → TRC-20 base58 format (`T` + 33 karakter, case-sensitive — 02 §12.3 ile aynı validator); `ETHEREUM` → `0x` + 40 hex, karışık harfte EIP-55 sağlaması zorunlu, tümü küçük ya da tümü büyük harf sağlamasız kabul edilir (öneriyle kaydedildi — ⚠ — liste admin'in kaynak listeden kopyaladığı adreslerden oluşur; kullanıcı adreslerindeki ikinci onay kuralı T146'nındır). Adres kanonik biçimde saklanır ve yanıtta öyle döner (Ethereum küçük harf — 06 §1.4). `network`: `TRON` | `ETHEREUM` (verilmezse `TRON`; T145 öncesinin `'TRC-20'`'si 400 `VALIDATION_ERROR`). Aynı adres farklı ağlarda ayrı satırdır; tekillik `(network, address)` aktif satırlar arasında. `source`: Zorunlu, `'OFAC' | 'EU' | 'UN' | 'MANUAL'` — MVP'de admin yalnız `'MANUAL'` set'ler; OFAC/EU/UN auto-sync job (post-MVP) için reserved. `reason`: Opsiyonel, max 500 karakter.

**Response (201) `data`:** AD22 satır formatı (`isActive: true`).

**Yan etkiler:**
- 06 §3.25 `SanctionedAddress` satırı yazılır (`ListedAt = CreatedAt`, `AddedByAdminId = caller`).
- `AuditLog` SECURITY_EVENT kategorisinde yeni `SANCTIONS_LIST_ADDRESS_ADDED` aksiyon yazılır (06 §3.20).
- **Retroaktif eşleşme kontrolü:** Yeni adres, **aynı ağda** mevcut bir kullanıcının ödeme ya da iade adresiyle (`UserWalletAddress`, T146 — Ethereum listesi de artık profil adresleriyle eşleşir) kanonik biçimde birebir eşleşirse → o kullanıcı için `FraudFlagType.SANCTIONS_MATCH` (`cascadeEmergencyHold = true`) tetiklenir; tüm aktif işlemleri EMERGENCY_HOLD'a alınır (03 §11a.3 ile aynı kural — admin tarafından adres eklemek de retro pipeline'ı tetikler). **T177 (⚠ GÜVENLİK):** aynı kural bitmemiş işlemlere **sabitlenmiş** adreslere de uygulanır: ödeme adresinde (satıcının ağ seçenekleri dahil) satıcı, iade adresinde alıcı. Kullanıcının bekleyen `SANCTIONS_MATCH` işareti varsa ikinci işaret açılmaz ama donmamış aktif işlemleri yine dondurulur. Adres kaydedildikten sonra istek iptal edilse de tarama tamamlanır.
- **Tarama bir kullanıcıda hata verirse (T177, ⚠ GÜVENLİK):** öteki kullanıcılar yine işlenir, sonra istek 500 `INTERNAL_ERROR` ile döner; adres listeye **girmiştir**. Kaç kullanıcının işlenemediği loga yazılır (adres yazılmaz). Yönetici aynı isteği yineler: adres zaten listedeyken tarama yeniden çalışır, tamamlanırsa cevap her zamanki 409 `SANCTIONS_ADDRESS_ALREADY_LISTED`'dir, tamamlanmazsa yine 500. İşareti bekleyen ve işlemleri donmuş kullanıcıda yeni kayıt doğmaz. İnceleme bitip işaret kapatılmış ya da dondurma elle kaldırılmışsa ve adres hâlâ listedeyse, yinelenen istek kullanıcıyı yeniden işaretler / işlemini yeniden dondurur (girişteki kuralla aynı).
- **Çıkmayı bekleyen para (T177, ⚠ PARA):** hedefi bu adres olan ödeme ve iadeler gönderilmez, bekler (AD40 `DESTINATION_SANCTIONED`; 05 §3.3). Bitmiş ya da iptal edilmiş işlemin iadesi de buna dahildir.

**Hatalar:** 400 `VALIDATION_ERROR` (format / network / source / reason uzunluğu), 400 `INVALID_WALLET_ADDRESS` (seçilen ağın adres doğrulaması başarısız), 409 `SANCTIONS_ADDRESS_ALREADY_LISTED` (aktif olarak listede; geriye dönük tarama yeniden çalıştı ve tamamlandı), 500 `INTERNAL_ERROR` (adres listede, tarama tamamlanmadı; isteği yineleyin), 403 `INSUFFICIENT_PERMISSION`

### 9.25 AD24 — `DELETE /admin/sanctions/addresses/:id`

**Amaç:** Adresi listeden çıkarma (soft deactivate). Permission: `MANAGE_SANCTIONS`.

**Davranış:** Hard delete uygulanmaz — satırın `IsActive = false` olur, `UpdatedAt` güncellenir. Audit izi korunur; aynı adres daha sonra tekrar eklenebilir (06 §3.25 filtered UQ izin verir).

**Response (200) `data`:**
```json
{
  "id": "guid",
  "address": "TXyz...",
  "isActive": false,
  "deactivatedAt": "2026-04-20T15:00:00Z"
}
```

**Yan etkiler:**
- 06 §3.25 satırı `IsActive = false`, `UpdatedAt` set edilir.
- `AuditLog` SECURITY_EVENT kategorisinde yeni `SANCTIONS_LIST_ADDRESS_REMOVED` aksiyon yazılır.
- **Mevcut hold'lar kalkmaz:** Deactivation, daha önce sanctions match nedeniyle uygulanmış EMERGENCY_HOLD'ları otomatik kaldırmaz. Admin AD19c (`/release-hold`) ile hold'u manuel kaldırır (incelemeyi tamamladıktan sonra).
- **Bekleyen para kendiliğinden gider (T177, ⚠ PARA):** yalnız bu adres yüzünden bekleyen ödeme ya da iade gönderim işinin sonraki turunda gönderilir; onaylıysa yeniden onay istenmez. İşlem ayrıca donmuşsa satır önce hold'un kalkmasını bekler.

**Hatalar:** 404 `SANCTIONS_ADDRESS_NOT_FOUND` (kayıt yok), 409 `SANCTIONS_ADDRESS_ALREADY_INACTIVE` (zaten deaktif), 403 `INSUFFICIENT_PERMISSION`

### 9.30 AD27 / AD28 / AD29 — Admin dispute çözümü (`/admin/disputes`, WP5)

**Amaç:** ESCALATED dispute çıkmaz sokağını kapatma (02 §10.4, 03 §6.4). Admin eskalasyon kuyruğunu listeler, itirazı inceler ve **satıcı lehine** (işlem onaylanır) veya **alıcı lehine** (işlem `REFUNDED` + iade) çözer. SLA/atama/şablon-kural MVP-dışıdır (minimal çıkmaz-sokak-açıcı).

#### AD27 — `GET /admin/disputes`
Permission: `VIEW_DISPUTES`. Query: `status` (DisputeStatus, **default ESCALATED**), `type` (DisputeType), `page`, `pageSize`. Response: `PagedResult` — `items[]`: `{ id, transactionId, type, status, itemName, transactionStatus, openedBy { userId, steamId, displayName }, createdAt }`.

#### AD28 — `GET /admin/disputes/:id`
Permission: `VIEW_DISPUTES`. Response: `{ id, type, status, systemCheckResult?, deliveredItemName?, userDescription?, adminId?, adminNote?, resolutionOverrideReason?, buyerFavorRequiresOverride, resolvedAt?, createdAt, updatedAt, transaction { id, status, itemName, price, stablecoin, isOnHold, hasActiveDispute, seller, buyer? } }`. **Hatalar:** 404 `DISPUTE_NOT_FOUND`.

> **`deliveredItemName` (T130):** yanlış item vakasında gerçekten gelen item'ın adı (06 §3.11). Yalnız WRONG_ITEM otomatik eskalasyonunda ve tek bir yeni sınıf geldiğinde döner — admin `transaction.itemName` ile bunu yan yana görür ve karşılaştırmayı elle yapmak zorunda kalmaz (02 §10.1). Diğer tüm dispute'larda alan yoktur. **Yüzey (T131):** alan admin çözüm ekranında `transaction.itemName`'in hemen altında çizilir; alan yoksa satır **hiç çizilmez** — yokluk "bilinmiyor" değil "bu vaka değil" demektir.

> **`buyerFavorRequiresOverride` (T131):** bu dispute `BUYER_FAVOR` ile çözülecek olsaydı AD29 ayrıca bir `overrideReason` ister miydi (02 §10.4)? Sunucuda hesaplanır ve **her zaman** döner (opsiyonel değil). Amacı, ekranın gerekçeyi admin karar verirken sorabilmesidir — kuralı istemcide yeniden türetmek, aynı predicate'i iki dilde iki kez yazmak ve sürüklenmeye açık bırakmak olurdu. Bugünkü değeri `transaction.status == ITEM_DELIVERED`'dır.

> **`resolutionOverrideReason` (T131):** geçmiş bir kararın kanıta rağmen verildiğini gösteren kayıtlı gerekçe (06 §3.11). Yalnız o kararlarda döner.

#### AD29 — `POST /admin/disputes/:id/resolve`
Permission: `MANAGE_DISPUTES`. Body: `{ outcome: "SELLER_FAVOR" | "BUYER_FAVOR", adminNote (1..2000), overrideReason? (20..2000) }`.
- **SELLER_FAVOR:** dispute → `RESOLVED_FOR_SELLER`; `HasActiveDispute` temizlenir (başka aktif dispute yoksa) → WP1 satıcı payout ITEM_DELIVERED'da devam eder. Transaction state geçişi yok. **Yanlış-teslimat imzası nedeniyle bekletilen bir işlemde (02 §9.2) bu karar, teslimat timeout'unun kilidini açar (T131):** sonraki tarama turu satırı artık Held'de tutmaz ve süresi dolmuş pencere olağan seyrini izler → `CANCELLED_TIMEOUT` + alıcıya iade (03 §4.4, §6.4). Karar öncesinde iptal yasaktı çünkü 02 §9.2 **sessiz** iptali yasaklar; admin baktıktan sonra iptal sessiz değildir. Sistemin kendi otomatik çözümüyle kapanmış (`CLOSED`) bir itiraz bu kilidi **açmaz**.
- **BUYER_FAVOR:** dispute → `RESOLVED_FOR_BUYER`; işlem `AdminResolveRefund` tetikleyicisiyle `REFUNDED`'a geçer; alıcı ödediyse `PaymentRefundToBuyerRequestedEvent` (WP2) yayınlanır. **Item iadesi bacağı yoktur** (T131 — platform item tutmaz, 02 §3.2): karar yalnızca parayı hareket ettirir; item kararın verildiği anda neredeyse orada kalır, fiziksel geri-alma ayrı manuel/WP6 sürecidir.
- **`overrideReason` (T131 — 02 §10.4, 03 §6.4):** işlem `ITEM_DELIVERED` durumundayken verilen `BUYER_FAVOR` kararında **zorunludur** (≥20 karakter, trim'lenir); o durumda eksikse istek reddedilir. `ITEM_DELIVERED` teslimatın kanıtlanmış olması demektir (duruma girişin ön koşulu 02 §9.2 kanıtıdır), dolayısıyla karar platformun kendi bulgusunu geri çevirir ve zararı geri alınamaz biçimde satıcıya devreder. Diğer tüm durumlarda alan **yok sayılır ve saklanmaz** — dolu kolonun tek bir anlamı olsun diye (06 §3.11). Kapı **duruma** bakar, kanıt bayraklarına değil: bayrağa bağlamak yükümlülüğü Steam'in o an okunabilir olmasına bağlardı. Kapının cevabı AD28'de `buyerFavorRequiresOverride` olarak önceden verilir.
- Her iki sonuç: `AdminId`/`AdminNote`/`ResolvedAt` set; `DISPUTE_RESOLVED` audit (gerekçe audit `NewValue`'suna da yazılır — kolon okunduğu yer, audit değiştirilemediği yer, 06 §3.20); `DisputeResolvedEvent` → buyer + seller `DISPUTE_RESULT` bildirimi. Tüm yan etkiler tek `SaveChanges` ile atomik.

**Response (200) `data`:** `{ id, status, transactionStatus, resolvedAt, buyerRefunded }`.

**Hatalar:** 400 `VALIDATION_ERROR` (adminNote eksik / > 2000 / geçersiz outcome / overrideReason > 2000), 400 `OVERRIDE_REASON_REQUIRED` (kanıtlanmış teslimatta BUYER_FAVOR, gerekçe yok veya <20 karakter — T131), 404 `DISPUTE_NOT_FOUND`, 409 `DISPUTE_NOT_ESCALATED` (yalnız ESCALATED çözülebilir), 409 `TRANSACTION_ON_HOLD` (önce AD19c ile hold release), 409 `INVALID_STATE_TRANSITION`. **T172t (⚠ PARA):** 409 `PAYOUT_MAY_HAVE_LEFT` (yalnız BUYER_FAVOR — satıcı ödemesi zincirde ya da gidip gitmediği belirsiz), 409 `OUTBOUND_DISPATCH_PAUSED` (yalnız BUYER_FAVOR — gönderim durdurulmuş ve gönderilmemiş ödeme satırı var; geri yüklemeden sonra satır ödemenin gittiğini bilmeyebilir, DEPLOY_RUNBOOK §N.8), 409 `TRANSACTION_CHANGED_CONCURRENTLY` (işlem o sırada değişti).

> **Ödeme / iade dışlaması (T172t, ⚠ PARA):** BUYER_FAVOR, gönderilmemiş `SELLER_PAYOUT` satırını **aynı veritabanı işleminde** kapatır (`SELLER_PAYOUT_CLOSED_FOR_REFUND` audit). Kapatamadıysa karar hiç yazılmaz. Reddedilen kararda itiraz `ESCALATED` kalır; SELLER_FAVOR her zaman verilebilir.

> **Kapı sırası (T131):** durum guard'ları (`ESCALATED`, hold) `overrideReason` kontrolünden **önce** çalışır — zaten reddedilecek bir karar için admin'den gerekçe istenmez.

### 9.26 AD20 — `POST /admin/users/:userId/suspend`

**Amaç:** Hesabı askıya alma (02 §14.0/§16.2, 03 §8.3 — T105a). Permission: `MANAGE_FLAGS` (flag'lenmiş hesap yönetimi kapsamı). `:userId` kullanıcının iç Guid'idir.

**Enforcement modeli — kısıtlı oturum:** Askıya alma login'i engellemez (`IsDeactivated`'dan farklı). Suspended kullanıcı giriş yapar + aktif işlemlerini salt-okunur görür, ancak fon-akışı mutation'ları (işlem oluştur/kabul + cüzdan adresi değiştir) reddedilir; `/auth/me` `isSuspended=true` döner → istemci SuspendedHeader + S03d gösterir.

**Request:**
```json
{ "reason": "Çoklu hesap tespiti", "durationDays": 7 }
```

`reason`: Zorunlu, ≥10 karakter. `durationDays`: `null` = kalıcı; pozitif sayı = geçici blok (süre dolunca `AutoUnsuspendJob` otomatik kaldırır, 6 saatte bir tarar).

**Response (200) `data`:**
```json
{ "userId": "guid", "suspendedAt": "2026-06-05T12:00:00Z", "reason": "Çoklu hesap tespiti", "expiresAt": "2026-06-12T12:00:00Z" }
```

**Yan etkiler:** `User.IsSuspended/SuspendedAt/SuspensionReason/SuspensionExpiresAt` set edilir; `AuditLog` ADMIN_ACTION kategorisinde `USER_BANNED`; `AccountSuspendedEvent` → kullanıcıya `ACCOUNT_SUSPENDED` bildirimi. Tek `SaveChanges` ile atomik.

**Hatalar:** 400 `VALIDATION_ERROR` (reason <10 veya durationDays ≤0), 404 `USER_NOT_FOUND`, 409 `ALREADY_SUSPENDED`, 403 `INSUFFICIENT_PERMISSION`

> **Not:** Askıya alma, otomatik EMERGENCY_HOLD uygulamaz (S14 "Hold" ayrı aksiyon — AD19d). SignalR canlı force-restrict ertelendi; kullanıcının sonraki isteği/login'i suspended durumu algılar.

### 9.27 AD21 — `DELETE /admin/users/:userId/suspend`

**Amaç:** Askıyı kaldırma. Permission: `MANAGE_FLAGS`. (Geçici blok süresi dolduğunda aynı yol `AutoUnsuspendJob` tarafından SYSTEM aktörü ile otomatik çağrılır.)

**Response (200) `data`:**
```json
{ "userId": "guid", "unsuspendedAt": "2026-06-08T09:00:00Z" }
```

**Yan etkiler:** Suspension alanları temizlenir; `AuditLog` `USER_UNBANNED`; `AccountUnsuspendedEvent` → `ACCOUNT_UNSUSPENDED` bildirimi.

**Hatalar:** 404 `USER_NOT_FOUND`, 409 `NOT_SUSPENDED`, 403 `INSUFFICIENT_PERMISSION`

---

### 9.28 AD25 — `GET /admin/steam-accounts/:botId/recovery-queue`

**Bu endpoint kaldırılmıştır (v3.0, P2P geçişi).** Platform item tutmadığı için bir bota mahsur kalabilecek item ve dolayısıyla recovery kuyruğu yoktur (02 §15, 06 §3.10a). `MANAGE_STEAM_RECOVERY` yetkisi, `BotRecoveryItem` entity'si ve S18 admin ekranı (04 §8.7) da kaldırılmıştır; backend yüzeyi T132'de, sidecar tarafı T133'te silindi.

> Alt bölüm numarası bilinçli korundu — §9.29 ve sonrası referanslarının kayması engellendi.

### 9.29 AD26 — `PATCH /admin/steam-accounts/recovery/:id`

**Bu endpoint kaldırılmıştır (v3.0, P2P geçişi)** — AD25 ile aynı gerekçe: recovery kuyruğu diye bir kavram kalmamıştır. `MANAGE_STEAM_RECOVERY` yetkisi, `BotRecoveryItem` entity'si (06 §3.10a) ve `BOT_RECOVERY_UPDATED` audit aksiyonu (06 §2.19) da kaldırılmıştır.

> Alt bölüm numarası bilinçli korundu — §9.30 ve sonrası referanslarının kayması engellendi.

---

### 9.31 AD30 / AD31 — Admin bakım/kesinti kontrolü (`/admin/maintenance`, WP7)

**Amaç:** Platform bakımı veya Steam/blockchain kesintisi penceresini admin tarafından başlatma/bitirme (02 §3.3, 05 §4.4). Tek bir atomik işlemde: (1) dört `platform.maintenance.*` ayarını yazar (P2 `GET /platform/maintenance` banner read-model'i), (2) tipe göre aktif işlemlerin timeout'larını topluca dondurur/çözer (`TimeoutFreezeService.FreezeManyAsync`/`ResumeManyAsync`), (3) 30 sn public cache'i invalidate eder, (4) RT2 `MaintenanceStatusChanged` push'unu yayınlar. Permission: **`MANAGE_SETTINGS`** (bakım bir platform-ayar işlemidir; AD9 ile aynı yetki).

> **Tip → freeze eşlemesi (07 §10.2 birebir):** `PLANNED_MAINTENANCE` → freeze YOK (yalnız banner); `PLATFORM_MAINTENANCE` → tüm aktif timeout'lar (`MAINTENANCE`); `STEAM_OUTAGE` → Steam-bağımlı state'ler (`STEAM_OUTAGE`); `BLOCKCHAIN_DEGRADATION` → ödeme adımı (`BLOCKCHAIN_DEGRADATION`). Freeze enum değerleri 06 §2.20 `TimeoutFreezeReason` ile birebir.

> **MVP notu (WP7):** Otomatik tespit (Steam/blockchain health check → otomatik freeze, 02 §3.3) bu sürümde **manuel-only**; health-probe altyapısı WP16'da kurulunca bu endpoint'lerin üstüne biner. `suspend-signalr` canlı force-restrict MVP-dışı (§9.22a).

#### AD30 — `POST /admin/maintenance/freeze`

**Request:**
```json
{ "type": "PLATFORM_MAINTENANCE", "message": "Platform şu an bakımda.", "plannedEnd": "2026-07-01T18:00:00Z" }
```

| Alan | Zorunlu | Açıklama |
|------|---------|----------|
| `type` | Evet | `PLANNED_MAINTENANCE` \| `PLATFORM_MAINTENANCE` \| `STEAM_OUTAGE` \| `BLOCKCHAIN_DEGRADATION`. `NONE` reddedilir (çıkış için AD31). |
| `message` | Hayır | Kullanıcıya gösterilecek mesaj. Boş/eksik → `"NONE"` sentinel (banner mesajsız). |
| `plannedEnd` | Hayır | ISO-8601 UTC. Boş/eksik → `"NONE"`. |

**Response (200) `data`:**
```json
{ "active": true, "type": "PLATFORM_MAINTENANCE", "message": "Platform şu an bakımda.", "plannedEnd": "2026-07-01T18:00:00Z", "affectedTransactions": 12 }
```
`affectedTransactions` = dondurulan işlem sayısı (`PLANNED_MAINTENANCE`'te 0).

**Hatalar:** 400 `VALIDATION_ERROR` (geçersiz `type` veya `plannedEnd`), 403 `INSUFFICIENT_PERMISSION`, 401.

#### AD31 — `POST /admin/maintenance/resume`

**Amaç:** Aktif bakım/kesinti penceresini bitir: mevcut tipe ait dondurulmuş timeout'ları çöz (kalan süre korunarak ileri kaydırılır, 05 §4.4), dört ayarı `active=false`/`type=NONE` yap, cache invalidate + push. Bakım aktif değilken **idempotent** (no-op, 200).

**Request:** Gövde yok.

**Response (200) `data`:**
```json
{ "active": false, "type": null, "message": null, "plannedEnd": null, "affectedTransactions": 8 }
```
`affectedTransactions` = çözülen işlem sayısı.

**Hatalar:** 403 `INSUFFICIENT_PERMISSION`, 401.

> **Audit:** AD30/AD31 her ikisi de `MAINTENANCE_MODE_CHANGED` audit satırı yazar (`EntityType=Maintenance`, `EntityId`=yeni tip, eski/yeni dört ayar + işlem sayısı). 05 §4.4 "maintenance mode giriş/çıkış AuditLog'a kaydedilir".

> **Doğrudan ayar düzenleme:** `platform.maintenance.*` anahtarları AD9 (`PUT /admin/settings/:key`) ile de düzenlenebilir; bu yolda da cache invalidate + push yapılır (banner stale kalmaz) ama **freeze tetiklenmez** (freeze AD30/AD31'e özgü). `active=true` + `type=NONE` kombinasyonu cross-key invariant ile reddedilir → bakıma giriş AD30 üzerinden yapılır.

### 9.32 AD33–AD37 — Gönderim satırı kapatma aracı (`/admin/wallets/outbound-closures`, T157) ⚠ PARA

> **T172a — iki ağ ve geri yükleme (⚠ PARA):** araç TRON satırlarını da kapatır ve veritabanı geri yüklendikten sonra (DEPLOY_RUNBOOK §N.8) kullanılır. (1) AD33 ve AD34 `?network=TRON|ETHEREUM` süzgeci alır (yönetici ekranında ağ başına bir panel); kayıtlar ve adaylar `network` taşır. (2) Aday/kapatılabilir satır: giden, hash'siz ve **ya** `PENDING` **ya da** `ErrorMessage`'ı `POST_RESTORE_DUPLICATE` ile başlayan `FAILED` (§N.8 adım 5'te elle kapatılmış satır; büyük harf duyarlı — aday listesi, öneri ve onay aynı kuralla eşler, küçük harfli not satırı aday değildir, T172a doğrulama S4-5) — adayın `rowStatus`'u bunu söyler; onay böyle bir satırı **aynı satır üzerinde** `FAILED → DETECTED` yapar (eski not `ErrorMessage`'da kalır), onay işi zincirden `CONFIRMED` yapar. Başka sebeple `FAILED` satır açılamaz (`ROW_NOT_OPEN`). (3) `txHash` biçimi satırın ağına göre: Ethereum `0x` + 64, TRON 64 onaltılık hane (öneksiz, Tronscan'deki gibi); ikisi de küçük harfle saklanır. (4) TRON'da zincir denetimi TRON servisinin `GET /api/transfer/status` (≥ 20 onay + `SUCCESS`) ve yeni `POST /api/transfer/verify` (08 §3.7.6 ile aynı sözleşme; solidity düğümünden TRC-20 `Transfer` log'u) okumalarıdır. (5) Satır gönderen kaydetmiyorsa (gönderilmeden geri yüklenmiş / yeniden açılmış satır) gönderen gönderim işinin kuralıyla çözülür (ödeme: ağın sıcak cüzdanı; iade: işlemin ödemesinin geldiği depozit, onaylı sweep sonrası alıcı iadesinde iki ağda da sıcak cüzdan — TRON'da T220'den beri; sweep'i yolda olan iade çözülmez → `ROW_TRANSFER_UNRESOLVED`) ve onayda satıra yazılır. (6) `ROW_NOT_ETHEREUM` artık dönmez. Onay kaydı (`OUTBOUND_ROW_CLOSURE_APPROVED`) `network`, `rowStatus` (önceki durum) ve `rowError` taşır. Veritabanı kuralı: `Network IN ('TRON','ETHEREUM')`.

**Amaç:** Ethereum servisi işlem günlüğünü kaybedince (`JOURNAL_BEHIND_CHAIN`, DEPLOY_RUNBOOK §D adım 7) zincirde bulunan ama backend'de hâlâ `PENDING` görünen **gönderim satırlarını** zincirdeki hash'le kapatmak. Servis günlüğünü hatırlamadığı bir satırı yeniden imzalar (çift ödeme); bu araç satırı "zincirde zaten gitti" diye bağlayıp yeniden imzalanmasını engeller. **Araç para göndermez** — onay yalnız satıra `TxHash` yazar ve durumunu `PENDING → DETECTED` yapar; sonrasını olağan onay işi (`OutgoingTransferConfirmationJob`) zincirden bitirir.

**Yetki:** hepsi `MANAGE_SETTINGS` (AD39 ve AD8 ile aynı anahtar; ayrı bir cüzdan izni katalog değişikliği olur — yapımcı önerisi, öneriyle kaydedildi — ⚠). **İki aşamalı:** öneren ile onaylayan **farklı** admin olmalıdır; kimlik her zaman oturumdan okunur, gövdedeki hiçbir alan öneren/onaylayan sayılmaz.

| Uç | Amaç |
|----|------|
| AD33 `GET /admin/wallets/outbound-closures/candidates` | Kapatma önerilebilecek satırlar: Ethereum, giden (`SELLER_PAYOUT`, iade türleri, `SWEEP`), `PENDING`, hash'siz. `hasLiveClosure` bu satır için bekleyen/onaylı kayıt var mı. `token` işlemin beklediği token, `chainToken` satırın zincirde **taşıdığı** token (yanlış token iadesinde gelen token, ör. USDC; çözülemezse `null` — araç o satırı reddeder) |
| AD34 `GET /admin/wallets/outbound-closures?status=` | Kapatma kayıtları (`PROPOSED` / `APPROVED` / `REJECTED`), satır ayrıntısıyla (tür, tutar, `token`, `chainToken`, alıcı, durum), en yeni üstte, en çok 200 |
| AD35 `POST /admin/wallets/outbound-closures` | Öneri: `{ blockchainTransactionId, txHash, reason }` |
| AD36 `POST /admin/wallets/outbound-closures/:id/approve` | Onay: `{ txHash }` — onaylayan hash'i **yeniden yazar** |
| AD37 `POST /admin/wallets/outbound-closures/:id/reject` | Ret ya da geri çekme: `{ note }` (öneren de kendi önerisini geri çekebilir) |

**Kurallar (hepsi testli ve bozmayla sabitlenmiş — 11 §F8 "T157 kararları"):**

- Yalnız `Network = ETHEREUM`, yalnız giden tür, yalnız `Status = PENDING` ve `TxHash = NULL` satır. Öneri anında ve onay anında yeniden denetlenir; arada satır gönderilmiş/kapanmışsa onay reddedilir ve onay yazımı satırın durumuna karşı **koşullu** güncellemedir (kayıt kaybı yok).
- `txHash` = `0x` + 64 onaltılık hane; küçük harfe çevrilip saklanır. Aynı hash başka bir satıra ya da canlı (reddedilmemiş) başka bir kayda **bağlanamaz** (servis denetimi + veritabanında süzgeçli tekil indeks). Bir satırın tek canlı kaydı olur.
- `reason` 20–2.000 karakter: hangi hesabın hangi nonce'u, zincirde neyle eşleştirildi.
- **Satırın zincirdeki transferi** (T157 düzeltme turu, ⚠ PARA): token ve gönderen, gönderim işinin imzaladığı ve onay işinin beklediği **tek kuraldan** çıkar (`OutboundTransferExpectation`): yanlış token iadesinde token `ActualTokenAddress`'teki izinli token'dır (USDT işlemine gelen USDC'nin iadesi USDC taşır), değilse satırın `Token`'ı; gönderen satırın `FromAddress`'idir (depozit ya da sweep sonrası iadede sıcak cüzdan, T158 (f); ödemede gönderim işinin yazdığı ağın sıcak cüzdanı, T172c), göndereni boş ödemede (hiç gönderilmemiş ya da T172c'den önce gönderilmiş) ağın sıcak cüzdanı. Token ya da gönderen çözülemiyorsa öneri ve onay **ret**tir (`ROW_TRANSFER_UNRESOLVED`, fail-closed) — onay işi de o satırı hiç onaylayamazdı.
- **Benzer açık satır** (yönetici kararı, ⚠ PARA): aynı ağda aynı alıcıya, aynı (zincirdeki) token'la ve aynı tutarda başka bir **açık** (`PENDING` ya da `DETECTED`) giden satır varsa öneri de onay da **ret**tir (409 `AMBIGUOUS_ROW_MATCH`): zincirdeki hash hangisini ödediğini söyleyemez. İmzalanmamış satıra hash bağlansaydı öbür satır kendi gönderiminde tekil hash indeksine takılır, satıcı bir ödeme eksik alabilirdi. Operatör runbook'taki elle yolu izler (DEPLOY_RUNBOOK §D adım 7.4). Kural onayda yeniden denetlenir (öneriden sonra kuyruğa giren benzer satır).
- Onay: öneren ≠ onaylayan; onaylayan hash'i yeniden yazar (öneridekiyle aynı olmalı); servis hash'i zincire sorar ve yalnız **kesinleşmiş ve başarılı** (`Confirmed`) cevapta ilerler — bekleyen, başarısız, bilinmeyen ya da cevap vermeyen servis **ret**tir (fail-closed). Durum sorgusu satırın beklentisini (kontrat, gönderen, alıcı, tutar) taşır (T158 (g)); günlükte olmayan hash'in Transfer log'u buna uymazsa servis `UNKNOWN` der → ret (`HASH_DOES_NOT_MATCH_ROW`).
- Ardından servis hash'i satıra karşı **doğrular** (`POST /api/transfer/verify`, 08 §3.7.6): başarılı işlem + zincirdeki token'ın kontratından, gönderenden, alıcıya, tam tutarda `Transfer` log'u. Yalnız tam eşleşme (`MATCH`) ilerler; eşleşmeyen transfer, geri alınmış işlem, bilinmeyen hash, cevap vermeyen ya da bu denetimi sunmayan servis **ret**tir.
- Her adım audit log'a yazılır (`OUTBOUND_ROW_CLOSURE_PROPOSED` / `_APPROVED` / `_REJECTED`; onayın reddedilme sebebi güvenlik açısından önemliyse `_REFUSED`: aynı admin, hash uyuşmazlığı, zincirde başarısız/bilinmeyen hash, satıra uymayan hash, çözülemeyen satır, benzer açık satır). Öneri ve onay kaydı `chainToken` ve gönderen adresini de taşır. Onaylanmış ya da reddedilmiş kayıt yeniden karara açılmaz (`CLOSURE_NOT_OPEN`). Veritabanı da kuralı tekrarlar: ağ yalnız Ethereum, onaylayan öneren olamaz.

**Hatalar:** 400 `VALIDATION_ERROR`, `INVALID_TX_HASH`, `HASH_CONFIRMATION_MISMATCH`; 403 `INSUFFICIENT_PERMISSION`, `SELF_APPROVAL_FORBIDDEN`; 404 `ROW_NOT_FOUND`, `CLOSURE_NOT_FOUND`; 422 `ROW_NOT_OUTBOUND`, `HASH_NOT_SUCCESSFUL`, `HASH_NOT_FOUND`, `HASH_DOES_NOT_MATCH_ROW`, `ROW_TRANSFER_UNRESOLVED`; 409 `ROW_NOT_OPEN`, `CLOSURE_NOT_OPEN`, `HASH_ALREADY_BOUND`, `CLOSURE_ALREADY_PROPOSED`, `HASH_NOT_FINAL`, `CLOSURE_CONFLICT`, `AMBIGUOUS_ROW_MATCH`; 502 `CHAIN_SERVICE_UNAVAILABLE`; 401.

> **Makine denetimi ve sınırı:** Alıcı, tutar, token ve gönderen eşleşmesini makine yapar (yukarıdaki iki denetim); iki admin yine de satırı gezgin sayfasıyla yan yana karşılaştırır — makine ikinci çizgidir, tek çizgi değil. Makinenin cevaplayamadığı tek soru "aynı alıcı/token/tutarda iki açık satırdan hangisi" sorusudur; onu araç cevaplamaz, reddeder (`AMBIGUOUS_ROW_MATCH`).

### 9.33 AD38 — `GET /admin/wallets` (T157)

> **Hedef (pazar yeri, §13.9; kodda yok):** ağ başına `marketPayoutsPendingTotal` ve tavanda bekleyen P2P ödemeleri (`p2pPayoutsWaitingCount`, `p2pPayoutsWaitingTotal`, `p2pPayoutsWaitingOldestAt`).

**Amaç:** Platform cüzdanları, bakiyeler ve transferler **ağ başına** (S22, 04 §8.11). Permission: `MANAGE_SETTINGS` (cüzdan adreslerini salt okunur gösteren AD8 ile aynı).

**Response (200) `data`:** `{ networks: [...] }` — enum sırasıyla (TRON, ETHEREUM) her ağ için bir blok:

| Alan | Açıklama |
|------|----------|
| `network`, `nativeAsset` | `TRON`/`TRX`, `ETHEREUM`/`ETH` |
| `serviceConfigured`, `degraded` | Ağın servisi yapılandırılmamışsa `false`; sağlık yoklaması kesinti görüyorsa `degraded` |
| `balancesStatus`, `balancesBlock` | `OK` / `UNAVAILABLE` (servis cevap vermedi) / `NOT_CONFIGURED`; bakiyelerin okunduğu blok. **Okunamayan bakiye asla 0 gösterilmez** |
| `wallets[]` | `role` (`HOT`, `COLD`, Ethereum'da `FUEL`), `address` (gösterim biçimi — Ethereum EIP-55; `null` = tanımsız), `configuredAddress`, `addressMismatch` (backend'in `…_HOT_WALLET_ADDRESS` ayarı servisin imzaladığı adresten farklı), `balances` (`[{symbol, amount}]` — yerel varlık + USDT + USDC; `null` = okunamadı), `nativeFloor` ve `belowNativeFloor` (sıcak ve yakıt cüzdanının ETH/TRX alarm tabanı) |
| `outbound` | `pendingCount`, `oldestPendingAt`, `inFlightCount` — o ağın giden satırları |
| `recentColdTransfers[]` | Son 10 sıcak→soğuk aktarım (`ColdWalletTransfer`) |
| `recentOutbound[]` | Son 20 giden satır (ödeme, iade, sweep, T160c'den beri iade kesintisi toplaması `REFUND_FEE_SWEEP`) |
| `refundFees` | **T160c** — iadelerde alıcıdan kesilen ağ ücretinin defteri (02 §4.7, 05 §3.3, 06 §3.8 `RefundFeeRecovered`); ondalık metin. `withheld` (onaylanmış iadelerin `GasFee` toplamı — gelir), `collected` (sıcak cüzdanda: sıcak cüzdandan çıkan iadelerin kesintisi + onaylanmış sweep / toplamaların taşıdığı), `inTransit` (yoldaki sweep / toplamaların taşıdığı), `onDeposits` (hâlâ depozitlerde: kesilen − sıcak cüzdanda − yolda), USDT cinsinden (yanlış token kesintisi USDC, 1:1); `refundChainCost` ve `collectionChainCost` (gider — **T160c düzeltme turu, ⚠ PARA:** platformun gerçek zincir harcaması (`BlockchainTransaction.PlatformNetworkCost`, yalnız transferin kendi makbuz ücreti değil): TRON'da sıcak cüzdanın depozite gönderdiği TRX (hesap açma 1 SUN, yakma / Bandwidth takviyesi, sabit yedek) + bu gönderimlerin yaktığı ücret (hesap açmada hesap oluşturma ücreti); Ethereum'da depozite gönderilen yakıt ETH'si + yakıt işleminin kendi ücreti (sıcak cüzdandan iade: kendi makbuz ücreti). Depozit transferinin kendi ücreti bu yakıttan / TRX'ten ödendiği için üstüne eklenmez; yakılmayan kısım depozitte kalır ve toplanmaz (T153), yani giderdir; satışın kendi sweep'i sayılmaz) ağın yerel varlığında (`nativeAsset`) — harcaması ölçülmemiş satır makbuz ücretiyle (alt sınır) girer; `refundChainCostUsdt` ve `collectionChainCostUsdt` aynı giderin USDT karşılığı: her satırın harcaması, **satır CONFIRMED olurken** servisin o kesin durum okumasıyla bildirdiği yerel varlık fiyatıyla (`PlatformNetworkCostUsdt`; ücret tahminiyle aynı fiyat kaynağı — Binance, yedek CoinGecko) bir kez değerlenir ve toplanır, sonradan bugünkü fiyatla yeniden değerlenmez; `netUsdt` = `withheld` − iki USDT gideri (negatif = zarar); `costUnmeasured` (sayı) harcaması ya da fiyatı kaydedilmemiş iade / toplama satırı sayısı — bu satırlar USDT toplamlarına girmez, `netUsdt` o durumda üst sınırdır |

Bakiyeler her ağın **kendi servisinden** (Ethereum `finalized`, TRON solidity) okunur; bir ağın cevabı ötekini etkilemez. **Yakıt cüzdanının adresi yapılandırmada yoktur** (anahtardan türer): backend onu yalnız Ethereum servisinden alır (`POST /api/wallet/platform`, 08 §3.7.5); servis cevap vermezse `FUEL` satırı `address: null` ile listelenir, tahmin edilmez.

### 9.34 AD39 — `POST /admin/wallets/hot-to-cold-transfer` (T77; T157'de ağ eklendi)

**Amaç:** Sıcak cüzdandan soğuk cüzdana elle konsolidasyon (05 §3.3). Permission: `MANAGE_SETTINGS`. (Kod yorumlarında T77 döneminden "AD20" diye geçer; 07'nin AD20'si hesap askısıdır, §9.26.)

**Request:** `{ "amount": 1500.25, "token": "USDT", "network": "ETHEREUM" }` — `network` verilmezse `TRON` (07 §1.3 geriye uyum, öneriyle kaydedildi — ⚠); tanınmayan değer 400 `INVALID_NETWORK`. Ethereum yalnız **USDT** taşır (11 §F8 K2): `USDC` → 400 `INVALID_TOKEN`. Hedef adres isteğin parçası değildir: ağın `…_COLD_WALLET_ADDRESS` dağıtım ayarıdır ve imzalayan servis başkasına imzalamaz.

**Response (200) `data`:** `{ coldTransferId, txHash, amount, token, fromAddress, toAddress, network }`.

**Ethereum'da ek kurallar:** istek servise platformun ücret tavanıyla (`blockchain.ethereum.fee_cap_usd_per_transfer`) gider; servis tavanın üstünde ya da ETH kuru/yakıt yokken **imzalamaz, bekler** → 503 `TRANSFER_DEFERRED` (hiçbir şey gönderilmedi, defter/audit satırı yazılmadı, admin sonra tekrar dener). Servisi yapılandırılmamış ağ → 503 `NETWORK_UNAVAILABLE`.

**Hatalar:** 400 `INVALID_AMOUNT`, `INVALID_TOKEN`, `INVALID_NETWORK`; 422 `HOT_WALLET_NOT_CONFIGURED`, `COLD_WALLET_NOT_CONFIGURED`; 502 `SIDECAR_UNAVAILABLE` (servis cevap vermedi, zaman aşımı ya da okunamayan cevap — aktarım **imzalanmış ve gönderilmiş olabilir**; ekran bunu söyler ve yeniden denemeden önce gezginde kontrol ister, T157 düzeltme turu); 503 `NETWORK_UNAVAILABLE`, `TRANSFER_DEFERRED`; 401/403.

> **Bilinen sınır:** Ethereum servisi aktarımı istek kimliğiyle günlüğe bağlar; backend defter satırını gönderim **başarılı olduktan sonra** yazdığı için, servis imzalayıp cevap yolda kaybolursa admin'in yeniden denemesi yeni bir kimlikle ikinci bir aktarım yapabilir (para soğuk cüzdana gider, kayıp yok; mutabakat bir fazla aktarım gösterir). Yeniden denemeden önce Etherscan'de sıcak cüzdanın son çıkışına bakılması runbook'a yazıldı (DEPLOY_RUNBOOK §D).

### 9.35 AD40 / AD41 / AD42 — Ödeme ve iade onayı, depozit iade tavanı (`/admin/wallets/outbound-approvals`, T169 / T169a) ⚠ PARA

**Amaç:** `outbound.auto_send_enabled` (06 §3.17) `false` iken — test boyunca ve açılışta (11 T175) — her satıcı ödemesi (`SELLER_PAYOUT`) ve her alıcı iadesi (`BUYER_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `INCORRECT_AMOUNT_REFUND`, `LATE_PAYMENT_REFUND`) gönderilmeden önce bir admin onayı bekler (proje sahibi kararı 2026-10-21). Sweep ve iade kesintisi toplaması (`SWEEP`, `REFUND_FEE_SWEEP` — T160c; depozit → sıcak cüzdan) platformun kendi adresleri arasında olduğu için **beklemez**. Permission: `MANAGE_SETTINGS` (AD38/AD39 ile aynı; ayrı cüzdan izni gerekmez — öneriyle kaydedildi — ⚠). Onaylayan her zaman oturumdaki admindir; tek admin yeterlidir (bugün platformda tek admin var).

| Uç | Açıklama |
|---|---|
| AD40 `GET /admin/wallets/outbound-approvals` | `{ autoSendEnabled, rows[], depositRefundLimits[], limitHeldRows[] }` — kapının durumu ve onay bekleyen satırlar (her ağ, en eski önce, en çok 200): `blockchainTransactionId`, `transactionId`, `network`, `type`, `token` (işlemin beklediği), `chainToken` (satırın zincirde taşıdığı; çözülemezse `null`), `amount`, `gasFee` (iadede düşülmüş, payout'ta satıcıya yansıyan ücret; yoksa `null`), `toAddress`, `retryCount`, `createdAt`, `blockReason` (T172t; aşağıdaki tablo, engel yoksa `null`). Yalnız `PENDING`, hash'siz, onaysız ödeme/iade satırları; **T177:** hedefi yaptırım listesinde olan satır onaylı olsa da listelenir ve 200 sınırına sayılmaz. **T169a:** `depositRefundLimits[]` her ağ için `{ network, limitUsdt, usedLast24hUsdt }` (depozitten iade günlük tavanı ve son 24 saatin toplamı — 08 §3.3c); `limitHeldRows[]` tavanın şu an beklettiği iadeler (ilk bekleme önce, en çok 200): `blockchainTransactionId`, `transactionId`, `network`, `type`, `chainToken`, `amount`, `gasFee`, `toAddress`, `heldAt`, `approvedAt` (T169 onayı; yoksa `null`), `createdAt`, `blockReason` (T177: alıcı yaptırım listesindeyse `DESTINATION_SANCTIONED`, değilse `null`) |
| AD41 `POST /admin/wallets/outbound-approvals/:id/approve` | Gövde yok. Satıra `ApprovedAt` + `ApprovedByAdminId` yazar ve aynı kayıtta `OUTBOUND_TRANSFER_APPROVED` audit satırı ekler (ağ, tür, token, tutar, ücret, alıcı, IP). **Hiçbir şey göndermez:** gönderim işi sonraki turunda (dakikada bir) satırı **olduğu gibi** gönderir — aynı kimlik, aynı tutar, aynı alıcı, imzalayan servisin kendi tavanları. Yanıt `{ blockchainTransactionId, network, type, amount, toAddress, approvedAt, approvedByAdminId }` |
| AD42 `POST /admin/wallets/outbound-approvals/:id/release-daily-limit` | **T169a ⚠ PARA.** Gövde yok. Ağın depozit iade günlük tavanının beklettiği iadeyi tavanın üstünde gönderime bırakır: satıra `DepositRefundLimitReleasedAt` + `DepositRefundLimitReleasedByAdminId` yazar, `NextAttemptAt`'i temizler ve aynı kayıtta `DEPOSIT_REFUND_LIMIT_RELEASED` audit satırı ekler (ağ, tür, token, tutar, alıcı, tavan, son 24 saatin toplamı, ilk bekleme, IP). **Hiçbir şey göndermez:** gönderim işi sonraki turunda satırı gönderir (onay kapısı yine geçerlidir) ve tutarı toplama sayar. Yanıt `{ blockchainTransactionId, network, type, amount, toAddress, limitUsdt, usedLast24hUsdt, releasedAt, releasedByAdminId }`. Bilinmeyen kimlik 404 `ROW_NOT_FOUND`; tavanın şu an beklemediği satır 409 `ROW_NOT_HELD`; ikinci kez 409 `ALREADY_RELEASED`; alıcı adres yaptırım listesindeyse 409 `DESTINATION_SANCTIONED` (T177) — reddedilen istek hiçbir şey yazmaz |

**Kurallar:** yalnız ödeme/iade satırı (sweep → 422 `ROW_NOT_APPROVABLE`); yalnız `PENDING` ve hash'siz (değilse 409 `ROW_NOT_OPEN`); bir kez (409 `ALREADY_APPROVED`); bilinmeyen kimlik 404 `ROW_NOT_FOUND`. Reddedilen her istek hiçbir şey yazmaz. Kapı açıkken verilen onay da kaydedilir; kapı kapanana kadar etkisi yoktur.

**Engel nedenleri (T172t, T177; ⚠ PARA):** AD40 `blockReason`'un değeri, AD41'in 409 kodunun **aynısıdır**. Engelli satır onaylanamaz ve onaylı olsa da gönderilmez.

| Kod | Hangi satır | Anlamı |
|---|---|---|
| `TRANSACTION_ON_HOLD` | `SELLER_PAYOUT`, `BUYER_REFUND` | İşlem dondurulmuş; kalkınca satır yeniden onaylanabilir / gider |
| `ACTIVE_DISPUTE` | `SELLER_PAYOUT` | Açık ya da eskale itiraz var |
| `REFUND_STARTED` | `SELLER_PAYOUT` | İşlem iade yolunda; satır kalıcı olarak kapatılır |
| `PAYOUT_MAY_HAVE_LEFT` | `BUYER_REFUND` | Satıcı ödemesi gitmiş ya da gitmiş olabilir; operatör ödemeyi zincirde arar (DEPLOY_RUNBOOK §M.5). AD33–AD37 yalnız `PENDING` ödeme satırını bağlayabilir; `FAILED` olmuş satırı (TRON'da sonucu belirsiz her ödeme) bağlayamaz |
| `DESTINATION_SANCTIONED` | `SELLER_PAYOUT` ve bütün iade türleri | T177: alıcı adres, satırın ağında yaptırım listesinde. AD41 ve AD42 bu satırı reddeder, daha önce verilmiş onay ya da serbest bırakma da bunu geçersiz kılmaz; adres listeden çıkınca (AD24) satır kendiliğinden gider. Başka adrese yönlendirme yolu yoktur |

Birden çok neden varsa sıra: iade yolu / ödeme gitmiş olabilir, yaptırım, dondurma, itiraz.

**Gönderim işi (08 §3.3b):** kapı kapalıyken onaysız ödeme/iade satırı aday sayılmaz — gönderilmez, `RetryCount` artmaz, `FAILED` olmaz, parti yerini de almaz; işin ikinci katmanı satırı tek tek açarken ayarı veritabanından yeniden okuyarak aynı koşulu sınar, böylece tur ortasında kapatılan kapı turda kalan onaysız satırları da durdurur (kapalı → açık geçiş sonraki turda). Ayar okunamazsa (satır yok, yapılandırılmamış, bozuk) kapı **kapalı** sayılır. Ethereum ücret "bekle" alarmı (`FeeCapWaitAlarmMinutes`) onay bekleyen satırı saymaz; onaylanan satır onay anından itibaren sayılır. Kapıyı açmak/kapatmak AD9 (`PUT /admin/settings/outbound.auto_send_enabled`) ile olur ve her ayar değişikliği gibi audit'lenir; env'den doldurulamaz. Açılış prosedürü DEPLOY_RUNBOOK §M.

**Ekran:** S22 cüzdan ekranının üstünde "Onay bekleyen ödemeler" paneli (kapı durumu, liste, onay penceresi — ağ, tür, tutar, alıcı ve "geri alınamaz" uyarısı). **T169a:** panelin altında "Günlük iade tavanı (depozitten)" — ağ başına son 24 saat / tavan, bekleyen iadeler ve "Tavanı aşarak gönder" (AD42; uyarılı onay penceresi).

**Depozit iade tavanı ile onay (T169a, 08 §3.3c):** gönderim işi önce onay kapısını, sonra tavanı sınar; onay bekleyen satır tavana tartılmaz. Onaylanmış bir iade tavanı aşacaksa bekler — onay tavanı kaldırmaz, tavanı aşmak AD42'nin ayrı ve audit'li kararıdır (öneriyle kaydedildi — ⚠ PARA).

### 9.36 AD43–AD51 — İzleme (`/admin/monitoring/*`, T172s)

**Amaç:** S23 "İzleme" ekranının sekmeleri: site ziyaretleri, girişler, işlemler, para sayıları, bakılması gerekenler ve sistemin durumu. **Hepsi salt okurdur**; işlem, ödeme ya da hesap durumunu değiştiren uç yoktur. Permission: `VIEW_MONITORING`. Limit: admin okuma (§2.9).

| Uç | İçerik |
|---|---|
| AD43 `GET /admin/monitoring/overview` | Sayılar, önceki döneme göre karşılaştırma, zaman serisi, işlem hunisi, aşama süreleri |
| AD44 `GET /admin/monitoring/activity` | Birleşik olay akışı |
| AD45 `GET /admin/monitoring/logins` | Başarılı ve reddedilen girişler |
| AD46 `GET /admin/monitoring/visits` | Ziyaret özeti |
| AD47 `GET /admin/monitoring/visits/sessions` | Ziyaret listesi |
| AD48 `GET /admin/monitoring/visits/sessions/:id` | Bir ziyaretin zaman çizgisi |
| AD49 `GET /admin/monitoring/attention` | Şu an bakılması gerekenler |
| AD50 `GET /admin/monitoring/system` | Bileşenler, kuyruklar, mutabakat, veritabanı |
| AD51 `GET /admin/monitoring/export` | CSV |

**Ortak sorgu değerleri**

| Alan | Kural |
|---|---|
| `from`, `to` | ISO 8601 UTC; aralık `[from, to)`. Verilmezse `to` = şimdi, `from` = `to` − 24 saat. En çok 366 gün |
| `tzOffset` (AD43, AD46) | UTC'den **ileri** dakika (Türkiye `180`), −840..840, varsayılan 0. Yalnız günlük kovaların gün sınırını belirler |
| `page`, `pageSize` | §2.6; `pageSize` 100'ün üstündeyse 100'e indirilir |

Bozuk değer → 400 `VALIDATION_ERROR`; mesaj alanı adıyla söyler. Zaman UTC, para ondalık metin (en çok 6 hane, binlik ayracı yok).

**Kovalar:** aralık 48 saate kadarsa `HOUR` (UTC saati), uzunsa `DAY` (`tzOffset`'e göre yerel gün). Boş kovalar 0 ile döner. İlk kova `from`'dan önce başlayabilir; içinde yalnız aralıktaki kayıtlar sayılır.

#### AD43 — `GET /admin/monitoring/overview?from&to&tzOffset`

```json
{
  "period": { "from": "…", "to": "…" }, "previousPeriod": { "from": "…", "to": "…" },
  "bucket": "HOUR", "generatedAt": "…",
  "kpis": [{ "key": "COMPLETED_VOLUME", "value": "1250.5", "previousValue": "900", "unit": "USDT" }],
  "series": [{ "bucketStart": "…", "visits": 0, "visitors": 0, "logins": 0, "rejectedLogins": 0, "newUsers": 0,
               "transactionsCreated": 0, "transactionsCompleted": 0, "transactionsCancelled": 0, "completedVolume": "0" }],
  "acquisition": { "visitors": 0, "logins": 0, "usersLoggedIn": 0, "newUsers": 0, "usersCreatedTransaction": 0 },
  "transactionFunnel": [{ "stage": "CREATED", "reached": 10, "lost": 2, "inProgress": 1 }],
  "stageDurations": [{ "from": "CREATED", "to": "ACCEPTED", "sampleSize": 7, "medianMinutes": 12.5, "p90Minutes": 40 }],
  "statusDistribution": [{ "status": "CREATED", "count": 3 }],
  "cancellations": [{ "status": "CANCELLED_TIMEOUT", "stage": "ACCEPTED", "count": 1 }],
  "networks": [{ "network": "TRON", "completedCount": 4, "completedVolume": "800" }]
}
```

`previousPeriod` aynı uzunlukta, hemen önceki aralıktır. `value`, tanımsızsa `null`'dur (bölünecek kayıt ya da örnek yok); 0 ile karışmaz.

**Sayıların tanımı** (`kpis`, bu sırayla). "Aralıkta" = zaman `[from, to)` içinde.

| `key` | Birim | Tanım |
|---|---|---|
| `VISITS` | COUNT | Aralıkta başlayan ziyaret (`Visit.StartedAt`) |
| `VISITORS` | COUNT | O ziyaretlerin farklı `VisitorKey` sayısı. Anahtar her UTC gününde değiştiği için birden çok günde **günlük tekillerin toplamıdır** |
| `LOGINS` | COUNT | Başarılı giriş (`UserLoginLog.CreatedAt`; silinmiş hesaplarınki dahil) |
| `USERS_LOGGED_IN` | COUNT | O girişlerin farklı hesap sayısı |
| `REJECTED_LOGINS` | COUNT | Reddedilen giriş (`LoginRejection.CreatedAt`) |
| `NEW_USERS` | COUNT | Açılan hesap (`User.CreatedAt`; sistem hesabı hariç, silinmişler dahil) |
| `TRANSACTIONS_CREATED` | COUNT | Oluşturulan işlem (`Transaction.CreatedAt`) |
| `TRANSACTIONS_COMPLETED` | COUNT | `Status = COMPLETED`, `CompletedAt` aralıkta (AD1'in "tamamlanan" tanımı) |
| `TRANSACTIONS_CANCELLED` | COUNT | Durumu iptal kümesinde (`CANCELLED_*` ve `REFUNDED`), `CancelledAt` aralıkta |
| `COMPLETION_RATE` | PERCENT | 100 × tamamlanan / (tamamlanan + iptal) |
| `COMPLETED_VOLUME` | USDT | Σ `Price` — tamamlanan işlemler (komisyon hariç eşya fiyatı) |
| `AVERAGE_TRANSACTION_VALUE` | USDT | `COMPLETED_VOLUME` / tamamlanan, 2 hane |
| `COMMISSION_REVENUE` | USDT | Σ `CommissionAmount` — aynı işlemler. Brüttür: ağ maliyeti düşülmez |
| `NETWORK_COST` | USDT | Σ `BlockchainTransaction.PlatformNetworkCostUsdt` — `CONFIRMED`, `ConfirmedAt` aralıkta, her tür. Maliyeti ölçülmemiş satır (`NULL`) 0 sayılır, yani **alt sınırdır** |
| `REFUNDED_AMOUNT` | USDT | Σ `Amount` — onaylanmış iade satırları (`BUYER_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `INCORRECT_AMOUNT_REFUND`, `LATE_PAYMENT_REFUND`), `ConfirmedAt` aralıkta. Alıcının eline geçen net tutardır; kesilen ağ ücreti (`GasFee`) içinde değildir (AD38 `refundFees` ile aynı satırlar) |
| `DISPUTES_OPENED` | COUNT | `Dispute.CreatedAt` |
| `FLAGS_CREATED` | COUNT | `FraudFlag.CreatedAt` |
| `MEDIAN_COMPLETION_MINUTES` | MINUTES | Tamamlanan işlemlerde `CompletedAt − CreatedAt` medyanı |

USDC tutarlar USDT ile 1:1 toplanır (AD38'deki gibi).

- **`transactionFunnel` kohorttur:** aralıkta **oluşturulan** işlemlerden her aşamaya kaçı ulaştı. `lost` = o aşamada kalıp kapanan, `inProgress` = o aşamada bekleyen. Sonraki aşamaya ulaşan öncekine de ulaşmış sayılır; bu yüzden her satırda `reached = sonraki reached + lost + inProgress` tutar. Aşamanın zaman damgası yoksa `TransactionHistory`'ye bakılır.
- **`stageDurations`** adımın **bittiği** ana göre seçilir. Yüzdelikler ara değer hesabıyladır (SQL `PERCENTILE_CONT` tanımı). Medyanlar en yeni 20.000 satırdan hesaplanır; `sampleSize` kullanılan satır sayısıdır.
- **`statusDistribution`** aralığa bakmaz: şu anki bütün işlemler.
- **`cancellations.stage`** iptalden önceki durumdur; geçmiş söylemiyorsa `null`.

#### AD44 — `GET /admin/monitoring/activity?types&steamId&transactionId&from&to&cursor&pageSize`

En yeni üstte. `types` virgüllü çoklu; `pageSize` varsayılan 50. Yanıt `{ items, nextCursor }`; `nextCursor` `null` ise son sayfa. İmleç (zaman, tür, kimlik) konumudur: aynı ana denk gelen olaylar ne atlanır ne yinelenir. Bozuk imleç → 400.

`items[]`: `id`, `occurredAt`, `type`, `severity` (`INFO` / `SUCCESS` / `WARNING` / `CRITICAL`), `user` (`{ steamId, displayName }` ya da `null`), `actorType` (`USER` / `ADMIN` / `SYSTEM` / `null`), `transactionId`, `transactionItemName`, `data` (düz metin alanlar).

| `type` | Zamanı | `data` |
|---|---|---|
| `LOGIN` | giriş | `ipAddress, countryCode, device, isVpn` |
| `LOGIN_REJECTED` | ret | `reason, ipAddress, countryCode, detail` |
| `USER_REGISTERED` | hesap açılışı | — |
| `TRANSACTION_STATUS` | durum geçişi | `previousStatus, newStatus, trigger, price` |
| `PAYMENT_MOVEMENT` | satırın yazıldığı an; `status` şu anki durum | `movementType, status, network, token, amount, txHash` |
| `DISPUTE_OPENED`, `DISPUTE_RESOLVED` | açılış / çözüm | `disputeType, status` |
| `FLAG_CREATED`, `FLAG_REVIEWED` | oluşma / inceleme | `flagType, status, scope` |
| `ADMIN_ACTION` | denetim kaydı | `action, category` — eski ve yeni değer **taşınmaz**, yeri AD18'dir (ayrı yetki) |
| `NOTIFICATION_FAILED` | vazgeçildiği an | `channel, error` — alıcı adresi hata metninden de çıkarılır |
| `VISIT_STARTED` | ziyaretin başı | `entryRouteKey, referrerHost, device, countryCode, visitId` |

`steamId` süzgeci hesabın kendisini, taraf olduğu işlemleri ve (hesap yoksa) o kimliğin reddedilen girişlerini getirir. `transactionId` süzgeci işleme bağlı olmayan türleri dışarıda bırakır.

#### AD45 — `GET /admin/monitoring/logins?outcome&reason&search&countryCode&from&to&page&pageSize`

`{ items, totalCount, page, pageSize, summary }`. `outcome`: `SUCCESS` / `REJECTED`; `reason` (06 §2.28) verilirse yalnız retler. `search` (en çok 100 karakter): Steam kimliği ya da IP başlangıcı, görünen adın içi. `countryCode`: iki harf.

- `items[]`: `id` (`S-12` başarılı, `R-7` ret), `occurredAt`, `outcome`, `reason`, `detail`, `user`, `steamId`, `ipAddress`, `countryCode`, `device`, `userAgent`, `isVpn` (rette `null`: VPN işareti yalnız başarılı girişte okunur).
- `summary`: `success, rejected, distinctUsers, distinctIps, vpn, byReason[], byCountry[]` (en çok 20), `topRejectedIps[]` (en çok 10). Aralığa, aramaya ve ülkeye uyar; `outcome` ve `reason` süzgeçleri özeti **daraltmaz**.

#### AD46 — `GET /admin/monitoring/visits?from&to&tzOffset`

`{ totalViews, dailyVisitors, authenticatedViews, totalVisits, knownVisits, averageDurationSeconds, averageActiveSeconds, series[{bucketStart, views, visitors}], topPages[], referrers[], devices[], countries[], locales[], topActions[], topErrors[], exitPages[] }` — listeler en çok 20.

Görüntüleme sayıları sayfanın açıldığı ana, ziyaret sayıları ziyaretin başına göre seçilir. `dailyVisitors` = AD43 `VISITORS`. `authenticatedViews`: şu an bir hesaba bağlı ziyaretlerin görüntülemeleri (girişten önceki adımlar dahil). `exitPages` yalnız bitmiş ziyaretleri sayar. Ortalamalar ziyaret yoksa `null`.

#### AD47 — `GET /admin/monitoring/visits/sessions?steamId&identity&transactionId&hasErrors&from&to&page&pageSize`

`identity`: `ALL` (varsayılan) / `KNOWN` / `ANONYMOUS`. Sayfalı; her öğe: `id, user, startedAt, lastSeenAt, durationSeconds` (baştan sona), `activeSeconds` (sitenin ekranda olduğu süre), `endedAt, endReason` (06 §2.31), `presence` (`ACTIVE` / `BACKGROUND` / `ENDED`), `entryRouteKey, exitRouteKey, referrerHost, device, deviceType, countryCode, locale, pageViews, actions, errors, visitNumber`. `visitNumber` hesabın **saklanan** ziyaretleri içinde kaçıncı olduğudur (06 §6.1; süresi dolanlar sayılmaz), kimliksizde `null`.

#### AD48 — `GET /admin/monitoring/visits/sessions/:id`

AD47 alanları + `timeline[]`: `occurredAt, source` (`SITE` / `SYSTEM`), `kind` (06 §2.30), `routeKey, transactionId, transactionItemName, actionKey, detail, durationSeconds` (sonraki sayfaya kadar; son sayfada ve öteki adımlarda `null`), `activity` (yalnız `SYSTEM`; AD44 öğesi). `SYSTEM` satırları hesabın ziyaret boyunca ve son işaretten sonraki 2 dakikada kendisinin yaptıklarıdır: `LOGIN`, `USER_REGISTERED`, kendi tetiklediği `TRANSACTION_STATUS`, `DISPUTE_OPENED` (en çok 500). Ziyaret yoksa 404 `NOT_FOUND`.

#### AD49 — `GET /admin/monitoring/attention`

`{ generatedAt, items[{ key, severity, count, oldestAt, samples[{ transactionId, label, at }] }] }` — yalnız `count > 0`, en çok 5 örnek, eskiden yeniye.

| `key` | Önem | Ne sayılır |
|---|---|---|
| `COMPONENT_OUTAGE` | CRITICAL | Sağlık yoklamasının kesinti saydığı bileşenler; Redis bağlantısı koptuysa o da |
| `RECONCILIATION_MISMATCH` | CRITICAL | Son mutabakatta uyuşmazlık bulunan ağlar. Backend yeniden başladıktan sonra henüz karşılaştırma yapılmadıysa son 25 saatin denetim kayıtları |
| `PAYOUT_AWAITING_APPROVAL` | WARNING | AD40'ın satırları; otomatik gönderim açıkken yok. `blockReason`'u dolu satır sayılmaz (T172t) |
| `OUTBOUND_FAILED` | CRITICAL | `FAILED` giden satırlar. Aynı işlem, tür, alıcı ve tutarla **sonradan onaylanmış** bir satır varsa sayılmaz. İade nedeniyle kapatılan ödeme (`REFUND_SUPERSEDED_PAYOUT`) da sayılmaz (T172t) |
| `SETTLEMENT_AWAITING_ADMIN` | WARNING | Admin kararı bekleyen mutabakat (AD32'nin koşulu) |
| `DISPUTE_ESCALATED` | WARNING | Eskale edilmiş itiraz |
| `FLAG_PENDING` | WARNING | İncelenmemiş flag |
| `TRANSACTION_OVERDUE` | WARNING | Bulunduğu aşamanın son tarihi 15 dakikadan uzun geçmiş; süresi donmuş ya da beklemede olan sayılmaz |
| `TRANSACTION_ON_HOLD` | WARNING | Acil beklemedeki işlemler |
| `NOTIFICATION_FAILED` | WARNING | Son 24 saatte vazgeçilen dış bildirimler |
| `LOGIN_REJECTION_SPIKE` | WARNING | Son 1 saatte 10 ve üzeri ret alan IP'ler |

#### AD50 — `GET /admin/monitoring/system`

`{ generatedAt, components[], outbound[], notifications[], reconciliation[], database, heartbeat }`. Veritabanından ve arka plan yoklamalarının bellekte bıraktığından okunur; **ekranı açmak hiçbir servise istek göndermez**. Bilinmeyen değer uydurulmaz: `UNKNOWN` ya da `null`.

- `components[]`: `DATABASE, REDIS, STEAM, BLOCKCHAIN_TRON, BLOCKCHAIN_ETHEREUM` — `status` (`UP` / `DOWN` / `UNKNOWN`), `lastCheckedAt`, `note` (`OUTAGE` = kesinti ilan edildi, `PROBE_FAILED` = son yoklama başarısız ama henüz kesinti değil, yoksa `null`).
- `outbound[]` (ağ başına): `pending`, `awaitingApproval`, `failed` (bütün `FAILED` giden satırlar; AD49'un eleme kuralı uygulanmaz), `oldestPendingAt`.
- `notifications[]` (kanal başına): `sent` ve `failed` son 24 saat; `pending` yaşı ne olursa olsun bekleyenler.
- `reconciliation[]`: `lastRunAt, lastRunOk, mismatchCount` — backend yeniden başlayınca ilk tura kadar `null`.
- `database`: `usedBytes, limitBytes, lastFullBackupAt` ya da `null`. `heartbeat`: `lastAt` (06 §3.23) ya da `null`.

#### AD51 — `GET /admin/monitoring/export?dataset&from&to`

`dataset`: `ACTIVITY`, `LOGINS`, `TRANSACTIONS` ya da `VISITS` (ziyaret adımı başına satır). Yanıt `text/csv; charset=utf-8` (BOM'lu), dosya adı `skinora-<dataset>-<from>-<to>.csv`; zarf yoktur. En yeni 10.000 satır; fazlası varsa `X-Export-Truncated: true`. `=`, `+`, `-`, `@`, TAB ya da CR ile başlayan hücrenin başına `'` konur: ad ve tarayıcı metni dışarıdan gelir, elektronik tabloda formül olarak çalışmamalıdır. İndiren admin, veri kümesi, aralık ve satır sayısı yapılandırılmış loga yazılır.

---

### 9.37 AD66–AD70 — Yeniden gönderme aracı (`/admin/wallets/outbound-retries`, T179) ⚠ PARA

**Amaç:** Gitmediği **kanıtlanan** `FAILED` bir giden satırı (ödeme, iade, toplama) yeniden gönderime açmak. Araç kendisi para göndermez: onay satırı `PENDING` yapar, gönderim işi (05 §3.3) satırı olağan denetimleriyle gönderir — ödeme/iade dışlaması (T172t), yaptırım denetimi (T177), ödeme onayı (AD41), günlük iade tavanı, imzalayan servisin tavanları. Numaralar pazar yerinin ayırdığı AD52–AD65'ten sonra başlar (öneriyle kaydedildi — ⚠).

**Yapmadığı:** sonucu belirsiz satır için "gönderilmedi" beyanı (sahip kararı). Belirsiz satırı operatör DEPLOY_RUNBOOK §S'deki yordamla kesin sonuca bağlar; satır ancak ondan sonra bu araca girebilir.

**Yetki:** hepsi `MANAGE_SETTINGS`. **İki aşamalı:** isteyen ile onaylayan farklı admin olmalıdır; kimlik oturumdan okunur.

| Uç | Amaç |
|----|------|
| AD66 `GET /admin/wallets/outbound-retries/candidates?network=` | `FAILED` giden satırlar (en yeni üstte, en çok 200): `blockchainTransactionId`, `transactionId`, `network`, `type`, `token`, `chainToken`, `amount`, `fromAddress`, `toAddress`, `txHash`, `errorMessage`, `createdAt`, `blockedBy` (kayıtlardan görünen engelin kodu; engel yoksa `null`), `hasOpenRetry`. Bu liste zincire sormaz; kanıt istekte okunur. İade yüzünden kapatılmış ödeme (`REFUND_SUPERSEDED_PAYOUT`) listelenmez |
| AD67 `GET /admin/wallets/outbound-retries?status=&network=` | İstek kayıtları, satır ayrıntısıyla; en yeni üstte, en çok 200. `previousTxHash`, `reason`, `proposalEvidence`, `decisionEvidence` dahil (son ikisi JSON nesnesi; karar verilmemişse `decisionEvidence` = `null`) |
| AD68 `POST /admin/wallets/outbound-retries` | İstek: `{ blockchainTransactionId, reason }` — `reason` 20–2.000 karakter |
| AD69 `POST /admin/wallets/outbound-retries/:id/approve` | Onay; gövde yok. Kanıt yeniden okunur |
| AD70 `POST /admin/wallets/outbound-retries/:id/reject` | Ret ya da geri çekme: `{ note }` (isteyen de kendi isteğini geri çekebilir) |

**Hangi satır:** giden tür, `Status = FAILED`, ve para gitmiş olamaz. Hash'siz ama `DispatchStartedAt` damgalı ya da `POST_RESTORE_DUPLICATE` notlu satır belirsizdir → `ROW_MAY_HAVE_LEFT`. Yalnız kayda bakmak yetmez; aşağıdaki kanıt istekte **ve** onayda ayrı ayrı okunur. Okunamayan, eksik ya da çelişkili kanıt her hâlde rettir.

| Kanıt | Ne zaman | Kabul koşulu |
|---|---|---|
| Eski hash zincirde | Satırda hash varsa | Ağın servisi hash'i **kesinleşmiş ve geri dönmüş** gösterir; iki ayrı okuma (durum ve doğrulama) aynı şeyi söyler. Başarılı → `HASH_SUCCEEDED`; kesinleşmemiş → `HASH_NOT_FINAL`; bilinmiyor → `HASH_NOT_FOUND`; başka her sonuç (kontrat `false` döndü, `Transfer` kaydı yok, okumalar çelişiyor) → `HASH_NOT_REVERTED` |
| TRON'da sahipsiz gönderim araması | TRON'da **her** satırda | Satırın gerçek göndereninden aynı alıcıya, zincirde taşınan token'la (`chainToken`; kontrat ayarı değişmiş olsa da), aynı tutarda, hiçbir kayda bağlı olmayan başarılı bir gönderim **yoktur** (08 §3.3b). Satıcı ödemesinde ağın bilinen bütün sıcak cüzdanları aranır (kanıtta `alsoFrom`); kesin blok hepsinin en eskisidir. Arama `DispatchStartedAt` ile `CreatedAt`'in erken olanından bir saat öncesinden başlar; notunda `POST_RESTORE_DUPLICATE` geçen satırda işlemin oluşma anından bir saat öncesinden. Bulunursa `UNMATCHED_TRANSFER_FOUND`. Aramanın gördüğü son kesinleşmiş blok istekte satırın bu iki anından, onayda **isteğin yazıldığı andan** en az 10 dk sonra olmalıdır; değilse `EVIDENCE_TOO_EARLY`. Yani TRON'da onay istekten en erken ~11 dk sonra verilebilir |
| Ethereum'da imza günlüğü | Ethereum'da **her** satırda | Günlük, kaydı ya da hash'i olsun olmasın **her** satırda **sağlam** olmalıdır: gönderen hesabın `latest` ve `pending` nonce'u günlüğün sıradaki nonce'unu aşmaz ve kullanılmış her nonce'un kaydı vardır. Bu satır için kayıt varsa son kayıt satırın bilinen son hash'ini taşır (yeniden açılmış satırda önceki geri dönen hash) ve kesinleşmiş olarak geri dönmüştür; bilinen hash varken kayıt yoksa günlük eksiktir. Uymayan → `SIGNER_RECORD_CONFLICT` |

**Kayıttan okunan retler:** iade yüzünden kapatılmış ödeme → `PAYOUT_SUPERSEDED_BY_REFUND`; işlem iade yolundaysa ödeme → `REFUND_STARTED`; satıcı ödemesi gitmiş ya da gitmiş olabilirse alıcı iadesi → `PAYOUT_MAY_HAVE_LEFT` (kodlar §9.35 `blockReason` ile aynı); iade yoluna girmiş işlemin toplaması ve artık toplanacak kesinti kalmamış iade kesintisi toplaması → `ROW_NO_LONGER_DUE`; satırın canlı kapatma kaydı varsa (§9.32) → `CLOSURE_ALREADY_PROPOSED`. Token ya da gönderen çözülemiyorsa `ROW_TRANSFER_UNRESOLVED`; göndereni boş satırda ağın ödeme ve toplama kayıtları bugünkünden başka bir sıcak cüzdan gösteriyorsa da. Dondurma, itiraz ve yaptırım araçta ret sebebi değildir: satır `PENDING` olur ama gönderim işi onu §9.35'teki nedenle bekletir.

**Onay:** isteyen ≠ onaylayan (`SELF_APPROVAL_FORBIDDEN`); satır istekten beri değişmişse `ROW_CHANGED`; kanıt yeniden okunur; sonra işlemin satır kilidi alınır, kayıttan okunan retler kilit altında yinelenir ve satır **koşullu** güncellemeyle açılır (06 §3.8c); ödeme ve iadede `FromAddress` de boşalır, yeni deneme kendi hesabını yazar. İki onay aynı anda gelirse yalnız biri geçer; alıcı lehine karar aynı anda gelirse önce kaydedilen kazanır, iki yol birlikte açılmaz.

**Hatalar:** 400 `VALIDATION_ERROR`; 403 `INSUFFICIENT_PERMISSION`, `SELF_APPROVAL_FORBIDDEN`; 404 `ROW_NOT_FOUND`, `RETRY_NOT_FOUND`; 422 `ROW_NOT_OUTBOUND`, `ROW_TRANSFER_UNRESOLVED`, `HASH_SUCCEEDED`, `HASH_NOT_FOUND`, `HASH_NOT_REVERTED`; 409 `ROW_NOT_FAILED`, `ROW_MAY_HAVE_LEFT`, `ROW_CHANGED`, `ROW_NO_LONGER_DUE`, `PAYOUT_SUPERSEDED_BY_REFUND`, `REFUND_STARTED`, `PAYOUT_MAY_HAVE_LEFT`, `HASH_NOT_FINAL`, `UNMATCHED_TRANSFER_FOUND`, `EVIDENCE_TOO_EARLY`, `SIGNER_RECORD_CONFLICT`, `RETRY_ALREADY_PROPOSED`, `CLOSURE_ALREADY_PROPOSED`, `RETRY_NOT_OPEN`, `RETRY_CONFLICT`; 502 `CHAIN_SERVICE_UNAVAILABLE`; 401.

**Denetim kaydı:** `OUTBOUND_ROW_RETRY_PROPOSED` / `_APPROVED` / `_REJECTED`; aracın kanıta ya da kurala dayanarak verdiği ret `_REFUSED` (istekteki rette EntityType `BlockchainTransaction`, onaydaki rette `OutboundRowRetry`). Kaydedilmeyenler: biçim hatası, bulunamayan kayıt, zaten açık istek (`RETRY_ALREADY_PROPOSED`), karara bağlanmış istek (`RETRY_NOT_OPEN`) ve cevap vermeyen servis.

**Ekran:** S22 "Yeniden gönderme" bölümü (04 §8.11) — T215.

---

## 10. Platform Endpoints

### 10.1 P1 — `GET /platform/stats`

**Amaç:** Landing page güven göstergeleri (S01).

| Konu | Değer |
|------|-------|
| Auth | Public |
| Cache | 15 dk TTL |

**Response (200) `data`:**
```json
{
  "totalCompletedTransactions": 12480
}
```

> **T166:** `platformUptimePercent` kaldırıldı. Ölçüm değil, yapılandırma sabitiydi (`Platform:UptimePercent = 99.9`) ve açılış sayfası onu ölçülmüş bir değer gibi gösteriyordu. Gerçek bir değer heartbeat geçmişi gerektirir (06 §3.23) ve izleme işine (F9 T170) aittir. **T170:** ölçüm Grafana Networks panosundadır (servis ve bileşen erişilebilirliği, 30 gün); API'ye geri eklenmedi (DEPLOY_RUNBOOK §P.7).

### 10.2 P2 — `GET /platform/maintenance`

**Amaç:** Platform bakım/kesinti durumu (04 C08 Maintenance Banner, 03 §11.1-11.2).

| Konu | Değer |
|------|-------|
| Auth | Public |
| Cache | 30 sn TTL |

**Response (200) `data`:**
```json
{
  "active": true,
  "type": "PLATFORM_MAINTENANCE",
  "message": "Platform şu an bakımda. İşlem süreleri donduruldu.",
  "plannedEnd": "2026-03-16T18:00:00Z"
}
```

**Bakım/kesinti yoksa:**
```json
{
  "active": false,
  "type": null,
  "message": null,
  "plannedEnd": null
}
```

**`active` + `type` kombinasyonları:**

| `active` | `type` | Anlam | C08 varyantı | Timeout freeze |
|----------|--------|-------|-------------|----------------|
| `true` | `PLANNED_MAINTENANCE` | Planlı bakım yaklaşıyor, platform çalışıyor | Sarı banner | Hayır — işlemler normal devam eder |
| `true` | `PLATFORM_MAINTENANCE` | Aktif bakım, platform kısıtlı | Kırmızı banner | Evet — tüm timeout'lar dondurulur |
| `true` | `STEAM_OUTAGE` | Steam servisleri çalışmıyor | Turuncu banner | Evet — Steam bağımlı timeout'lar dondurulur |
| `true` | `BLOCKCHAIN_DEGRADATION` | Blockchain altyapısı sorunlu | Turuncu banner | Evet — ödeme adımındaki timeout'lar dondurulur |
| `false` | `null` | Herhangi bir durum yok | Banner gösterilmez | Hayır |

> **Semantik:** `active: true` "frontend'in kullanıcıya göstermesi gereken bir durum var" anlamına gelir. `type` değeri durumun ciddiyetini ve etkisini belirler. `PLANNED_MAINTENANCE`'te platform tam işlevseldir, yalnızca bilgilendirme amaçlı banner gösterilir.

Frontend sayfa yüklemesinde P2'yi çağırır. Anlık değişiklikler RT2 ile push edilir.

### 10.3 P3 — `GET /platform/payout-sources`

**Amaç (T167 — MASAK):** Satıcıya ödemenin hangi adresten çıkacağını önceden göstermek. Türk borsası, hiçbir kripto varlık hizmet sağlayıcısında kayıtlı olmayan bir cüzdandan gelen transferde müşterisinden göndericiyi beyan etmesini ister (Tedbirler Yönetmeliği m. 24/A-6). Skinora'nın her payout'u bir ağda hep o ağın **sıcak cüzdanından** çıkar (05 §3.3; T167'de kodda ölçüldü — payout ucu depozit indeksi almaz, yalnız sıcak anahtarla imzalar), dolayısıyla satıcı tek bir adresi bir kez beyan edebilir. Kullanım: S07 satıcı görünümü (ITEM_DELIVERED, COMPLETED ödeme özeti), S08 "Satıcı Ödeme Adresi" bölümü, destek sayfası `#masak` bölümü (04 §7.3).

| Konu | Değer |
|------|-------|
| Auth | Public |
| Rate limit | Public grubu (§2.9: 1 dk'da 30; kodda `[RateLimit("public")]`) |
| Cache | Yok — adresler dağıtım yapılandırmasıdır (ortam değişkeni, `IPlatformWalletAddressProvider`); istemci 1 sa bayat tutar |

**Response (200) `data`:**
```json
{
  "sources": [
    { "network": "TRON", "address": "TJRabPrwbZy45sbavfcjinPJC18kjpRTv8" },
    { "network": "ETHEREUM", "address": "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed" }
  ]
}
```

- Yalnız sıcak cüzdan adresi yapılandırılmış ağlar listelenir (enum sırası); yapılandırılmamış ağ `null` değerle değil, **hiç** gönderilmez. Hiçbiri yoksa `sources: []`.
- `address` gösterim biçimindedir (Ethereum EIP-55, 06 §1.4). Soğuk cüzdan ve yakıt cüzdanı **gösterilmez** — payout onlardan çıkmaz.
- **Herkese açık olmasının gerekçesi** (öneriyle kaydedildi — ⚠ GÜVENLİK): adres, payout alan her satıcının zincirde gördüğü adrestir; gizli değildir. Sayfa yardım metninde oturumsuz da okunur. Bedeli: sıcak cüzdan bakiyesinin herkesçe izlenebilmesi (zaten zincirde açık).

### 10.4 P4 — `POST /telemetry/events` (T172s)

**Amaç:** Tarayıcı, ziyarette ne olduğunu bildirir: açılan sayfa, kullanılan düğme, görülen hata, sitenin öne/arkaya geçmesi. Kayıt 06 §3.28–§3.29; okuyan ekran S23 (§9.36). `/admin` ve `/dev` ölçülmez. Dış analitik servisi yoktur, veri dışarı çıkmaz.

| Konu | Değer |
|------|-------|
| Auth | Public. Geçerli `Bearer` varsa ziyaret o hesaba bağlanır; süresi geçmiş ya da bozuk belirteç **anonim** sayılır, 401 dönmez |
| Rate limit | Ziyaret ölçümü grubu (§2.9: IP başına 1 dk'da 120) |
| Gövde | En çok 16 KB, en çok 50 olay |

**Request:**
```json
{
  "visitId": "3f0c…", "locale": "tr", "referrerHost": "google.com",
  "events": [
    { "kind": "PAGE_VIEW", "routeKey": "/transactions/[id]", "transactionId": "9a1b…", "ageMs": 1200 },
    { "kind": "ACTION", "routeKey": "/transactions/[id]", "actionKey": "PAYMENT_ADDRESS_COPY", "ageMs": 0 },
    { "kind": "HEARTBEAT" }
  ]
}
```

**Response: her zaman 204, gövdesiz.** Kabul, ret, limit, tavan ve Redis kesintisi aynı cevabı verir: çağıran neyin yazıldığını öğrenemez ve ölçümün arızası siteye yansımaz.

**Kurallar:**
- `kind`: 06 §2.30 değerleri + `HEARTBEAT` (satır yazılmaz).
- `routeKey` ve `actionKey` sunucudaki izin listesinde olmalıdır (`TelemetryCatalog`; ön yüzün `src/lib/telemetry` kataloğuna eşlik testiyle bağlı). `detail` yalnız `^[A-Z0-9_]{1,100}$`. Uymayan **olay** tek başına atılır, ötekiler yazılır.
- `ageMs`: olayın kaç ms önce olduğu; 60.000'e kırpılır. Zaman sunucu saatinden hesaplanır.
- Gövdedeki kullanıcıya bakılmaz. Aynı `visitId` iki hesapla gelirse iki ayrı ziyaret olur; adımlar karışmaz.
- Yalnız yaşam işareti (`HEARTBEAT`, `HIDDEN`, `VISIBLE`, `LEFT`) yeni ziyaret açmaz.
- Robotların isteği (tarayıcı metnine göre; metin yoksa da) yazılmaz. IP ve tarayıcı metni saklanmaz.

---

## 11. SignalR Hubs

### 11.1 RT1 — `/hubs/transactions`

> **Hedef (pazar yeri, §13.10; kodda yok):** aynı hub üstünde `market-order` odası.

**Amaç:** İşlem detay sayfası (S07) real-time güncellemeleri.

| Konu | Değer |
|------|-------|
| Auth | JWT query param: `?access_token=eyJ...` |
| Bağlantı | S07 açılışında join, ayrılışta leave |

**Client → Server:**

| Method | Param | Açıklama |
|--------|-------|----------|
| `JoinTransaction` | `transactionId` | İşlem odasına katıl |
| `LeaveTransaction` | `transactionId` | İşlem odasından ayrıl |

**Server → Client:**

| Event | Payload | Tetikleyici |
|-------|---------|-------------|
| `TransactionStatusChanged` | `{ transactionId, fromStatus, toStatus, timestamp }` | State geçişi |
| `CountdownSync` | `{ transactionId, timeoutType, remainingSeconds, frozen, frozenReason }` | 30 sn periyodik + freeze/unfreeze |
| `PaymentDetected` | `{ transactionId, amount, txHash, status }` | Blockchain'de ödeme tespiti |
| `PaymentConfirmed` | `{ transactionId, amount, txHash, confirmations }` | 20 blok onay |
| `DisputeUpdate` | `{ transactionId, disputeId, status, autoCheckResult }` | Dispute durumu değişimi |
| `FlagResolved` | `{ transactionId, reviewStatus }` | Admin flag kararı |
| `EmergencyHoldApplied` | `{ transactionId, message }` | İşlem EMERGENCY_HOLD'a alındı. *(T172i doğrulama tur 2)* `message` sabit cümledir, admin'in hold sebebini taşımaz (yayın işlemin grubuna, yani taraflara gider; 03 §8.8) |
| `EmergencyHoldReleased` | `{ transactionId, action, resumedStatus }` | EMERGENCY_HOLD kaldırıldı (RESUME/CANCEL) |

### 11.2 RT2 — `/hubs/notifications`

**Amaç:** Anlık bildirim push (S05 header, S11, toast).

| Konu | Değer |
|------|-------|
| Auth | JWT query param |
| Bağlantı | Login sonrası otomatik, logout'ta disconnect |

**Server → Client:**

| Event | Payload | Tetikleyici |
|-------|---------|-------------|
| `NewNotification` | `{ id, type, message, targetType, targetId, createdAt }` | Yeni bildirim. `targetType` ve `targetId` §8.1'deki gibidir |
| `UnreadCountChanged` | `{ unreadCount }` | Okunmamış sayı değişimi |
| `TelegramConnected` | `{ username }` | Telegram bağlantısı tamamlandı |
| `DiscordConnected` | `{ username }` | Discord bağlantısı tamamlandı |
| `MaintenanceStatusChanged` | `{ active, type, message, plannedEnd }` | Bakım/kesinti durumu değişti (C08 banner) |

**Admin grubu (WP9):** Aşağıdaki **iki** olay yalnızca **admin grubuna** (`admins`) push edilir — admin (`role ∈ {admin, super_admin}`) bağlantıları RT2'ye bağlanırken otomatik bu gruba katılır; admin olmayan istemciler bu payload'ları almaz (`Clients.All` yerine grup kapsamı). Kalıcı kayıt: ilgili AuditLog satırı (`RECONCILIATION_MISMATCH` / `HOT_WALLET_THRESHOLD_BREACHED`).

> **Not (v3.0, P2P geçişi):** Bu liste T132'ye kadar **üç** olaydı. `AdminBotStatusChanged` (T69 — platform Steam bot'u RESTRICTED/BANNED/OFFLINE'a geçti veya havuzdan çıkarıldı) **kaldırılmıştır**: platform Steam hesabı işletmediği için bildirilecek bot durumu, kalıcı kaydı tutan `PlatformSteamBot` tablosu (T117'de düştü) ve backend'de payload / publisher portu / SignalR event sabiti yoktur (02 §15, 05 §3.2).

| Event | Payload | Tetikleyici |
|-------|---------|-------------|
| `AdminReconciliationMismatch` | `{ scope, address, token, expected, actual, delta, blockNumber, detectedAt }` | Günlük mutabakat zincir↔ledger uyuşmazlığı tespit etti (T76) |
| `AdminHotWalletThresholdBreached` | `{ token, direction, threshold, actual, blockNumber, detectedAt, network }` | Hot wallet bakiyesi eşik aştı/altına düştü (T77). T170: `network` (`TRON` / `ETHEREUM`) — her ağın sıcak cüzdanı izlenir; `direction: Lower` (gaz tabanı) yalnız TRON'da (TRX) |

---

## 12. GAP Kararları

Traceability matrix oluşturulurken tespit edilen ve çözülen GAP'ler:

| # | GAP | Karar |
|---|-----|-------|
| GAP-1 | S01 platform istatistikleri — 03'te tanımsız | P1 public endpoint, 15 dk cache |
| GAP-2 | Cüzdan değişikliğinde Steam re-auth detayı | A5-A6 ayrı re-verify + 5 dk TTL tek kullanımlık reAuthToken |
| GAP-3 | Telegram doğrulama — frontend nasıl öğrenir | SignalR push (RT2 `TelegramConnected`), sayfa yenileme fallback (U6) |
| GAP-4 | Discord OAuth callback eksik | U10b — settings domain'inde callback, SignalR push |
| GAP-5 | Admin doğrudan işlem iptali | AD19 — ayrı endpoint, `CANCEL_TRANSACTIONS` permission. **Downstream etki:** 02 §7/§16, 03 §8, 04 S16/S19, 05 §4.2, 06 kontrol |
| GAP-6 | Logout endpoint eksik | A8 — `POST /auth/logout` |
| GAP-7 | Admin detay sayfalarında nested veri | Tümü nested response, tek istisna: AD16b işlem geçmişi ayrı paginated endpoint |
| GAP-8 | Bildirim tıklama navigasyonu | `targetType` + `targetId` — frontend route mapping |

---

## 13. Pazar Yeri Uçları (hedef)

> **Durum: hedef — kodda henüz yok** (2026-12-27); **MK1–MK4, §13.1'in sınır grupları ve nginx kuralı ile §13.2 kodda (T189)**; **MK6, MK7, MK8 ve MK12 kodda (T190)**; **MK9–MK11, MK13, MK14, MK17, MK18 ve U3'ün yeni alanı kodda (T191)**; **AD53–AD59 kodda (T192)**; **MK5 ve MK19 kodda (T193)**; **MK23 ve MK24 kodda (T194)**; MK1–MK4'ü sayfa çizilirken ön yüz sunucusu da ziyaretçinin IP'si ve ülkesiyle çağırır (T208, T209; 05 §12.12). Kurallar 02 §24, akışlar 03 §13, ekranlar 04 §7.8–§7.17 ve §8.13, tasarım 05 §12, tablolar 06 §9. Bu bölümdeki uçlar uygulanana kadar §1.1 ve §9 sayılarına **eklenmez**. Zarf, sayfalama, para biçimi ve durum kodları §2'deki gibidir. "(öneriyle kaydedildi — ⚠)" işaretli satırlar 02–04'te yazmayan teknik seçimlerdir.

### 13.1 Uç Listesi ve İstek Sınırları

| # | Uç | Ekran | Giriş | Sınır grubu |
|---|---|---|---|---|
| MK1 | `GET /market/status` | Hepsi | Gerekmez | `market-read` |
| MK2 | `GET /market/products` | S24 | Gerekmez | `market-read` |
| MK3 | `GET /market/products/:itemSlug` | S25 | Gerekmez | `market-read` |
| MK4 | `GET /market/sellers/:sellerId` | S26 | Gerekmez | `market-read` |
| MK5 | `GET /market/listings/:listingId/checkout` | S28 | Gerekir | Kullanıcı okuma |
| MK6 | `GET /market/sell/inventory` | S27 | Gerekir (kendi) | `market-steam` |
| MK7 | `POST /market/sell/price-hints` | S27, S30 | Gerekir (sahibi) | Kullanıcı okuma |
| MK8 | `POST /market/listings` | S27 | Gerekir (kendi) | `market-steam` |
| MK9 | `PUT /market/listings/prices` | S30 | Gerekir (sahibi) | Kullanıcı yazma |
| MK10 | `POST /market/listings/extend` | S30 | Gerekir (sahibi) | Kullanıcı yazma |
| MK11 | `DELETE /market/listings/:listingId` | S30 | Gerekir (sahibi) | Kullanıcı yazma |
| MK12 | `POST /market/listings/reopen` | S30 | Gerekir (sahibi) | `market-steam` |
| MK13 | `GET /market/selling` | S30 genel bakış | Gerekir | Kullanıcı okuma |
| MK14 | `GET /market/selling/listings` | S30 | Gerekir (sahibi) | Kullanıcı okuma |
| MK15 | `GET /market/selling/orders` | S30 | Gerekir | Kullanıcı okuma |
| MK16 | `GET /market/selling/payments` | S30 | Gerekir | Kullanıcı okuma |
| MK17 | `PUT /market/selling/availability` | S30 | Gerekir | Kullanıcı yazma |
| MK18 | `POST /market/selling/reopen` | S30, S29 | Gerekir | `market-steam` |
| MK19 | `POST /market/orders` | S28 | Gerekir | `market-steam` |
| MK20 | `GET /market/orders` | S31 | Gerekir | Kullanıcı okuma |
| MK21 | `GET /market/orders/:orderId` | S29 | Gerekir (taraf) | Kullanıcı okuma |
| MK22 | `POST /market/orders/:orderId/approve` | S29 | Gerekir (satıcı) | `market-steam` |
| MK23 | `POST /market/orders/:orderId/reject` | S29 | Gerekir (satıcı) | Kullanıcı yazma |
| MK24 | `POST /market/orders/:orderId/withdraw` | S29 | Gerekir (alıcı) | Kullanıcı yazma |
| AD52–AD65 | §13.8 | S32; AD64 S22 | Yönetici | Admin okuma / yazma |

Satıcı onayından sonra ayrı pazar yeri ucu yoktur: ödeme, iptal, teslim onayı, takas bağlantısı ve itiraz `:id = orderId` ile §7'deki T5, T6b, T6c, T7–T11 uçlarından yürür (§13.9).

**Yeni sınır grupları** (T189; pencere 1 dakika; değerler öneriyle kaydedildi — ⚠):

| Grup | Sınır | Neye göre sayılır | Gerekçe |
|---|---|---|---|
| `market-read` | 60 | Girişliyse kullanıcı, değilse IP | Liste gezmek bugünkü ortak "Public" kovasını (IP başına 30; P1–P3 ile paylaşılır) hemen doldururdu |
| `market-steam` | 10 | Kullanıcı | Her istek Steam okuması başlatabilir; aşağıdaki iki sınır ayrıca işler |
| `public-profile` (U5) | Girişsiz 10, girişli 30 | Girişsizde IP, girişlide kullanıcı | Aşağıda |

**Steam okuyan uçlar** (MK6 yenileme, MK8, MK12, MK18, MK19, MK22) istek sınırından ayrı iki sınıra daha tabidir (05 §12.9, 08 §11.2):

| Sınır | Kural | Cevap |
|---|---|---|
| Kişi başına okuma | Bir kullanıcı 10 dakikada en çok 6 Steam okuması başlatabilir; bunun en çok 3'ü MK6, MK8, MK12 ve MK18'e gider. Kendi satışını onaylaması (MK22) sayılmaz; aynı siparişte iki onay denemesi arasında en az 60 saniye olmalıdır (öneriyle kaydedildi — ⚠). Bütün pazar yerinin tavanı aynı sürede 40'tır, bir kişi onu tek başına dolduramaz. Yayının payı 3–10'dur; art arda işlem yapan tek satıcı bu payın alt ucunu doldurabilir (08 §11.2) | 429 `RATE_LIMIT_EXCEEDED` + `Retry-After` |
| Ortak yer | İşlemin okumalarına o an yer yoksa istek kuyrukta beklemez, Steam'e hiç gidilmez | 503 `MARKET_BUSY` + `details.retryAfterSeconds`. Ekran: "Şu an yoğunluk var, az sonra yeniden dene" |

`MARKET_BUSY` ile `MARKET_CONGESTED` ayrıdır: ilki saniyelik okuma yoğunluğudur, ikincisi ödeme kuyruğu ya da sipariş tavanı yüzünden yeni satışın kapalı olmasıdır. `MARKET_BUSY` alan istek hiçbir şey değiştirmemiştir, saatlik deneme sayacına (02 §24.6) yazılmaz ve onaydaki 60 saniyelik arayı başlatmaz. Yazan pazar yeri uçları, veritabanı kilitlenmesi yeniden denemelerle çözülmezse de bu kodu döner (05 §12.5). MK6–MK14, MK17 ve MK18, satıcının hesap satırını başka bir işlem veritabanı süresinden (30 sn) uzun tutarsa girişte aynı kodu döner, MK11, MK17 ve MK18 yazarken de; hiçbir şey yazılmaz (T190, T191; öneriyle kaydedildi — ⚠).

**`GET /users/:steamId` (U5) sınırı:** T189'a kadar "Public" grubundaydı: IP başına dakikada 30, girişli kullanıcı dahil. Artık kendi kovası var; girişsizde IP başına 10, girişlide kişi başına 30. Gerekçe: SteamID denemesini yavaşlatır, P2P'de karşı tarafın profiline bakan girişli kullanıcı etkilenmez. **Önlemez, yavaşlatır:** elinde az sayıda aday olan biri sınırdan etkilenmez; bu yol 02 §24.3'te kabul edilen sınırdır. Ucun cevabı değişmez.

Sınır aşılınca §2.9'daki 429 `RATE_LIMIT_EXCEEDED` ve `Retry-After` döner. Pazar yeri uçlarının adresinde SteamID olmadığı için sınır aşımı logu da SteamID içermez; arama metni (`q`) hiçbir loga yazılmaz. **nginx (T189):** erişim logu **bütün yollarda** hem adresi hem `Referer`'ı ilk `?` ya da `#` işaretinden kesip yazar. `Referer` de kesilir, çünkü `/market?q=…` sayfasından giden her istek, pazar yeri dışındaki uçlar dahil, arama metnini oradan taşır. Hata logunun biçimi değiştirilemediği için istek hataları oraya yazılmaz (`alert` ve üstü kalır); aynı olaylar erişim logunda durum kodu ve arka uç adresiyle görünür. Sınama: `scripts/nginx/edge-log.test.mjs`.

**Ülke engeli (T189; cevap kodu öneriyle kaydedildi — ⚠):** girişsiz istek yasaklı ülkeden gelirse MK1–MK4 403 `GEO_BLOCKED` döner; hata gövdesinde ürün, fiyat ya da satıcı bilgisi yoktur (03 §13.1 adım 1, §11a.1). Ülke ve liste Steam girişindekiyle aynıdır (`auth.banned_countries`); ülkesi bulunamayan istek girişte olduğu gibi geçer. Girişli istekte ülkeye yeniden bakılmaz: kişi denetimden girişte geçmiştir (öneriyle kaydedildi — ⚠). Sıra sabittir: istek sınırı → pazar yeri açık mı (değilse aşağıdaki cevap) → ülke → önbellek. Bu yüzden önbellekteki cevap yasaklı ülkeye çıkmaz, oradan gelen istek de önbelleği doldurmaz. Dört uç da `Cache-Control: no-store` döner; tarayıcı ya da Cloudflare cevabı saklayıp engeli atlatamaz.

**Redis yokken (T189):** MK1–MK4 çalışır; cevap veritabanından gelir, istek sınırı o süreçte bellekte sayılır. Öteki uçların davranışı değişmedi.

**Kapalı pazar yeri:** `marketplace.enabled = false` iken MK2–MK10, MK12 ve MK17–MK19 503 `MARKETPLACE_CLOSED` döner; hata gövdesinde ürün, fiyat ya da satıcı bilgisi yoktur. MK1, MK11, MK13–MK16 ve MK20–MK24 çalışır (MK14'te `cheapestOtherPrice` ve `isCheapest` `null` döner). MK22, kapatmadan geriye kalmış bir sipariş bulursa onu onaylamaz, `MARKETPLACE_CLOSED` ile kapatır ve sonucu §13.7'deki gibi 200 ile bildirir.

**Askıdaki oturum:** MK1–MK4, MK13–MK16, MK20 ve MK21 çalışır. S27 ve S28'in okumaları (MK5–MK7) ile yazan bütün uçlar 403 `ACCOUNT_SUSPENDED` döner (bugünkü kod, §9.26).

### 13.2 Satıcı Adını Süzme

Steam görünen adı, taraflar birbirini görene kadar yalnız süzülmüş hâliyle döner. Süzme sunucuda, cevap üretilirken yapılır; ham ad cevaba, loga ya da pazar yeri tablosuna yazılmaz.

| Adım | Kural | Örnek |
|---|---|---|
| 1 | Unicode NFKC biçimine çevrilir; görünmez, denetim ve yön karakterleri atılır | `ste\u200Bam` → `steam` |
| 2 | Şemalı ya da `www.` ile başlayan bağlantı atılır | `https://x.y/z` → boş |
| 3 | Alan adı biçimi atılır: harf ya da rakam + nokta + en az 2 harfli uzantı, varsa ardındaki yol. Art arda noktalar tek nokta sayılır; noktanın iki yanındaki boşluk aranmayı engellemez. Nokta yerine geçenler de sayılır: `(.)`; iki yanı harf ya da rakam olmayan `dot` ve `nokta` sözcüğü (` dot `, `(dot)`, `-dot-`); araya boşluk konmadan yazılmış virgül ve orta nokta benzeri işaretler (`·`, `•`, `●`, `‧`, `・`) | `Ali skinsite.com` → `Ali` |
| 4 | SteamID biçimleri atılır: 17 haneli `7656119…`, `STEAM_0:1:123`, `[U:1:123]`, `profiles/…`, `id/…`. Rakamlar arasındaki harf ve rakam olmayan **her** karakter yok sayılarak aranır. 17 haneli biçimde ve `STEAM_` biçiminin ilk iki hanesinde 0 yerine yazılmış `o`, 1 yerine yazılmış `i` ve `l` de rakam sayılır | `7656★1198:0123 45678` → boş |
| 5 | 8 ve daha uzun rakam dizisi ile `ABCDE-1234` biçimindeki CS2 arkadaş kodu atılır | `Ali 123456789` → `Ali` |
| 6 | Boşluklar teke iner, baştaki ve sondaki noktalama atılır; en çok 32 karakter | — |
| 7 | Geriye 2'den az harf ya da rakam kaldıysa `displayName` `null` döner; istemci "Satıcı" yazar | `null` |

- Adım 2–5, adın yalnız aramada kullanılan bir kopyasında arar: Latin harfe benzeyen harfler (Kiril, Yunan, Ermeni, küçük büyük harf biçimleri, aksanlılar), iki nokta ve eğik çizgi benzerleri orada asıl karaktere çevrilir. Bulunan parça adın kendisinden çıkarılır; kalan harfler değişmez (`Дмитрий` olduğu gibi kalır).
- Adım 2–5, sonuç değişmeyene kadar yinelenir; iç içe yazılmış bağlantı (`sksite.comite.com`) geçmez.
- Yanlış pozitif kabul edilir: `Mr.Bean`, `Ali,Veli`, `Ali... Veli`, `Red Dot Sight` ve `Ромка-Вова` (arkadaş kodu biçimi) gibi adlar da kısalır ya da boşalır (öneriyle kaydedildi — ⚠). Sızıntı, eksik addan kötüdür.
- Süzme S09'u, P2P ekranlarını ve onaydan sonraki sayfaları **etkilemez**.
- `initial`, süzülmüş adın ilk harfidir; ad `null` ise `null`.
- Rakam içeren olağan adlar kalır: `Ali 1998`, `xX_2024_Xx`, `3.5 kg`.
- Sınır: işaretsiz bitişik yazım (`skinsitedotcom`) ve rakamı sözcükle yazmak yakalanmaz.
- Sosyal medya takma adı (`@ali`) süzülmez: 02 §24.3 yalnız bağlantı ve SteamID benzeri metni sayar.

### 13.3 Hangi Alan Kime Döner

"—" = alan o cevabın sınıfında **tanımlı değildir**; sonradan boşaltılmaz.

| Alan | MK1–MK4 (girişsiz) | MK5, hata gövdesi, sıradaki teklif | MK21 onaydan önce, alıcı | MK21, MK15 onaydan önce, satıcı | Canlı mesaj | Onaydan sonra (T5, taraflar) |
|---|---|---|---|---|---|---|
| Satıcının SteamID'si | — | — | — | — | — | Var |
| Satıcının Steam profil / S09 adresi | — | — | — | — | — | Var |
| Satıcının takas bağlantısı | — | — | — | — | — | — |
| Satıcının avatar adresi | — (`initial`) | — (`initial`) | — (`initial`) | — | — | Var |
| Satıcının ham Steam adı | — (süzülmüş `displayName`) | — (süzülmüş) | — (süzülmüş) | — | — | Var |
| Satıcının ödeme adresi | — | — | — | — (kendisininki MK6 ve MK16'da) | — | T5'in bugünkü kuralı |
| `UserId` | — | — | — | — | — | T5'in bugünkü kuralı |
| Eşya numarası (`assetId`, `classId`, `instanceId`) | — | — | — | — | — | T5'in bugünkü kuralı |
| Sertifika, iz, inceleme bağlantısı | — | — | — | — | — | — |
| Alıcının SteamID'si, adı, avatarı, profili | — | — | — | — ("Bir alıcı" + puan) | — | Var |
| Alıcının takas bağlantısı | — | — (kendisininki U1'den) | — | — | — | T5'in bugünkü kuralı |
| Alıcının iade adresi | — | — (kendisininki U1'den) | — | — | — | T5'in bugünkü kuralı |
| Steam fiyatı | — | — | — | — | — | — |
| `sellerId` (rastgele) | Var | Var | Var | — | — | Var |

**Satıcının kendi verisi:** MK6, MK7, MK8 ve MK14, istek sahibinin **kendi** eşya numarasını (`assetId`) taşır; yayın isteği eşyayı onunla gösterir. MK7'de Steam fiyatı da yalnız satıcıya döner; MK14 Steam fiyatı taşımaz, ekran onu MK7'den alır. Bu dört uç ayrı cevap sınıfları kullanır; alıcıya dönen sınıflarla ortak alanları yoktur.

**Ürün görseli** Steam'in eşya görseli adresidir, kişiye bağlı değildir.

**Sınama:** sözleşme testi yukarıdaki "—" hücrelerini cevap metninde arar (05 §12.11). Kendi verisi istisnası yalnız adı yazılı dört uçtadır; onlar için ayrı bir test vardır: MK6, MK7, MK8 ve MK14 **başka bir kullanıcının** eşya ya da ilan numarasıyla çağrılınca o kayda ait hiçbir alan (numara, fiyat, varlık bilgisi) dönmez.

**Başkasının kaydı — bütün yeni uçlar için tek kural:** sahibi ya da tarafı olmayan kullanıcı, kayıt hiç yokmuş gibi cevap alır. Tek kayıtlı uçta 404, toplu uçta satır ya hiç dönmez (MK7, MK14) ya da `NOT_FOUND` / `ITEM_NOT_IN_INVENTORY` olur (MK8–MK10, MK12). 403 `NOT_ORDER_SELLER` ve `NOT_ORDER_BUYER` yalnız siparişin **öteki tarafına** döner.

### 13.4 Gezme (S24, S25, S26)

**Ortak parça — `SellerSummary`:**

```json
{
  "sellerId": "0b9c1f5e-7a34-4c7e-9a51-3f7f0f6f2c11",
  "displayName": "Ali",
  "initial": "A",
  "reputationScore": 4.9,
  "completedSaleCount": 24,
  "averageApprovalSeconds": 540,
  "deliveryRate": 0.98
}
```

`reputationScore`: puanı oluşmamışsa `null`. `averageApprovalSeconds` ve `deliveryRate`: kendi örnek sayısı 3'ün altındaysa `null`; istemci "Yeni satıcı" yazar.

#### MK1 — `GET /market/status`

Her zaman 200 döner; başlık, tanıtım bandı ve kapalı sayfası bunu okur.

```json
{
  "isOpen": true,
  "acceptsNewOrders": true,
  "networks": [ { "network": "ETHEREUM", "acceptsNewOrders": true } ],
  "commissionRate": 0.02,
  "approvalTimeoutMinutes": 30,
  "paymentTimeoutMinutes": 60,
  "deliveryTimeoutMinutes": 720,
  "listingLifetimeDays": 30,
  "settlementDays": 7,
  "minPrice": "10.00",
  "maxPrice": "2900.00"
}
```

Kapalıyken yalnız `{ "isOpen": false }` döner. `networks`: pazar yerinde açık ağlar. `acceptsNewOrders = false`: yoğunluk (kuyruk ya da sipariş tavanı) ya da ağ kesintisi; bütün ağlar `false` ise üstteki de `false` olur ve ekran yoğunluk metnini yazar. Cevap 15 saniye önbellekte tutulur.

#### MK2 — `GET /market/products`

| Parametre | Değer |
|---|---|
| `q` | Eşya adında arama; en az 2, en çok 100 karakter. Satıcı adında aranmaz |
| `category` | 06 §9.3.2'deki kapalı listeden: `RIFLE`, `SNIPER_RIFLE`, `PISTOL`, `SMG`, `HEAVY`, `KNIFE`, `GLOVES` |
| `weapon` | Silah adı (06 §9.3.2) |
| `exterior` | 06 §9.3.2'deki kapalı listeden biri ya da virgülle birkaçı: `FACTORY_NEW`, `MINIMAL_WEAR`, `FIELD_TESTED`, `WELL_WORN`, `BATTLE_SCARRED` |
| `wearMin`, `wearMax` | 0–1 |
| `priceMin`, `priceMax` | Satıcının fiyatı; komisyon katılmaz |
| `minReputation` | Ör. `4.5` |
| `maxApprovalMinutes` | Ör. `15` |
| `statTrak`, `souvenir` | `true` |
| `network` | `TRON` / `ETHEREUM` |
| `sortBy`, `sortOrder` | `price` (varsayılan, `asc`), `price` + `desc`, `publishedAt` + `desc` |
| `page`, `pageSize` | §2.6 |

```json
{
  "items": [
    {
      "itemSlug": "ak-47-redline-field-tested",
      "name": "AK-47 | Redline",
      "exterior": "FIELD_TESTED",
      "isStatTrak": false,
      "isSouvenir": false,
      "rarity": "Classified",
      "imageUrl": "https://…/economy/image/…",
      "lowestPrice": "50.00",
      "sellerCount": 4
    }
  ],
  "exteriorCounts": { "FIELD_TESTED": 12, "MINIMAL_WEAR": 7 },
  "totalCount": 12, "page": 1, "pageSize": 20
}
```

- Ürün, **bütün** süzgeçlere aynı anda uyan en az bir teklifi varsa gelir; `lowestPrice` ve `sellerCount` uyan tekliflerdendir. `exteriorCounts`, aşınma sınıfı dışındaki süzgeçlere göre sayılır.
- `minReputation` ve `maxApprovalMinutes`, ölçüsü oluşmamış satıcının teklifini getirmez.
- `q` boşluktan bölünür; her parça adın içinde aranır, sıra önemsizdir, en çok 10 parça. `%`, `_` ve `[` düz karakterdir. Uzunluğu sınırın dışındaki `q`, sayı olmayan ya da aralık dışı sayı süzgeci ve tanınmayan `network` 400 alır; tanınmayan sıralama ve sayfa değeri varsayılana döner (§2.7). Hata metni parametrenin adını yazar, değerini yazmaz (T189; öneriyle kaydedildi — ⚠).
- En az değer en çoktan büyükse 400 `VALIDATION_ERROR`. Kapalı listede olmayan `category` ya da `exterior` değeri de 400 alır; yok sayılsaydı yanlış yazılmış bir değer sessizce süzmeden geçerdi (öneriyle kaydedildi — ⚠). Adı tanınmayan parametre §2.7'deki gibi yok sayılır.
- Sıfır sonuç 200 ve boş listedir. Yoğunluk hâli MK1'den okunur.

#### MK3 — `GET /market/products/:itemSlug`

`sortBy`: `price` (varsayılan), `wear`, `approvalTime`. Teklifler sayfalıdır.

```json
{
  "product": {
    "itemSlug": "ak-47-redline-field-tested", "name": "AK-47 | Redline",
    "category": "RIFLE", "weapon": "AK-47", "exterior": "FIELD_TESTED",
    "isStatTrak": false, "isSouvenir": false, "rarity": "Classified",
    "imageUrl": "https://…/economy/image/…",
    "sellerCount": 4, "wearMin": 0.1534, "wearMax": 0.3712
  },
  "cheapestOffer": {
    "listingId": "…", "price": "50.00", "commissionAmount": "1.00",
    "network": "ETHEREUM", "networkFeeAmount": "0.00", "totalAmount": "51.00",
    "seller": { "…": "SellerSummary" }
  },
  "offers": {
    "items": [
      {
        "listingId": "7d0c…", "price": "50.00",
        "seller": { "…": "SellerSummary" },
        "wear": 0.2214, "paintSeed": 412, "phase": null,
        "stickers": [ { "name": "Titan | Katowice 2014", "wear": 0.12 } ],
        "sellableNetworks": ["ETHEREUM"],
        "isCheapest": true, "isOwn": false
      }
    ],
    "totalCount": 4, "page": 1, "pageSize": 20
  }
}
```

- Varsayılan sıra: fiyat ↑, puan ↓, puansızlar sonra, eski ilan önce. `approvalTime` sırasında ölçüsü olmayan satıcı sona gelir. `isCheapest`, seçilen sıradan bağımsız olarak varsayılan sıranın ilk teklifindedir.
- `cheapestOffer`: en düşük toplamı veren ağla hesaplanır. Teklif yoksa `null`; ürün bilgisi yine döner.
- `isOwn`: girişli satıcının kendi ilanı. Girişsizde her zaman `false`. Girişsiz cevap 15 saniye önbellektedir. Girişli istek önbelleği ne okur ne doldurur (T189).
- **Hata:** 404 `PRODUCT_NOT_FOUND`.

#### MK4 — `GET /market/sellers/:sellerId`

```json
{
  "seller": { "…": "SellerSummary" },
  "memberSince": "2026-03",
  "labels": ["STEAM_SIGN_IN", "MOBILE_AUTHENTICATOR", "SELLING_NOW"],
  "isOwn": false,
  "listings": { "items": [ { "listingId": "…", "itemSlug": "…", "name": "…", "exterior": "…", "imageUrl": "…", "price": "50.00", "wear": 0.2214, "sellableNetworks": ["ETHEREUM"] } ], "totalCount": 3, "page": 1, "pageSize": 20 }
}
```

- `memberSince` yalnız ay ve yıldır; tam tarih adayı doğrulamayı kolaylaştırırdı (öneriyle kaydedildi — ⚠).
- Görünür ilan yoksa liste boş döner; neden **yazılmaz**.
- Süreli olmayan her engelde (yasak, inceleme, kapalı anahtar) cevap aynıdır.
- **Hata:** 404 `SELLER_NOT_FOUND` — silinmiş ya da sahibinin kapattığı hesap (kapalı hesap U5'te de 404 alır; öneriyle kaydedildi — ⚠), tanınmayan ya da kimlik biçiminde olmayan değer ve hiç ilan açmamış kullanıcı için aynı cevap. Pazar yeri hesabı satırı her kullanıcı için vardır (06 §9.3.1); cevap satırın varlığına değil, kullanıcının en az bir ilan açmış olmasına bakar.

### 13.5 Satışa Koyma (S27)

**Satıcının engelleri** (MK6 cevabında `blockers`, MK8 ve MK12'de hata):

| Kod | HTTP | `details` |
|---|---|---|
| `MARKET_SALES_BANNED` | 403 | `bannedUntil` |
| `SELLER_UNDER_REVIEW` | 403 | — |
| `SELLER_REVIEW_REJECTED` | 403 | — |
| `LISTING_LIMIT_REACHED` | 422 | `limit`, `current` |
| `SELLER_WALLET_ADDRESS_MISSING` | 422 | `networks` — bugünkü T2 kodu |
| `PAYOUT_ADDRESS_COOLDOWN_ACTIVE` | 422 | `network`, `availableAt` — bugünkü T2 kodu |
| `MARKET_CONGESTED` | 503 | — |
| `MOBILE_AUTHENTICATOR_REQUIRED`, `STEAM_ACCOUNT_LIMITED`, `STEAM_ACCOUNT_TOO_NEW`, `ACCOUNT_FLAGGED`, `SANCTIONS_MATCH` | T2'deki | T2'deki |

#### MK6 — `GET /market/sell/inventory`

Pazar yerinin en çok 5 dakikalık okuması varsa onu döner, yoksa envanteri okur. `refresh=true` saklanan okumayı atlar.

```json
{
  "blockers": [],
  "networks": [
    { "network": "ETHEREUM", "acceptsNewOrders": true, "payoutAddress": "0x5aAe…", "cooldownEndsAt": null, "newAddressCooldownHours": 24, "minPrice": "10.00" }
  ],
  "remainingListingSlots": 88,
  "inventoryComplete": true,
  "items": [
    { "assetId": "27348562891", "itemSlug": "…", "name": "AK-47 | Redline", "exterior": "FIELD_TESTED", "imageUrl": "…", "wear": 0.2214, "paintSeed": 412, "phase": null, "stickers": [], "unsellableReason": null, "listingId": null }
  ]
}
```

- `unsellableReason`: `TRADE_LOCKED`, `NOT_TRACEABLE`, `IN_PRIVATE_SALE`, `ALREADY_LISTED` (o zaman `listingId` dolu) ya da `null`.
- `newAddressCooldownHours`: bu ağda adresi yok ama başka ağda varsa doludur; ekran kayıttan önce uyarır.
- Pazar yerinin sınıfıyla okunur (`MARKET_PUBLISH`, 08 §11.2). S1 ucu P2P'nindir ve değişmez.
- Yalnız isteği yapanın envanteri okunur; istek başka bir SteamID ya da kullanıcı kimliği almaz.
- `inventoryComplete`: `false` ise Steam bildirdiğinden az eşya göndermiştir (05 §12.9 "Eksik olabilen liste"). Listedeki eşya satılabilir; ekran listede olmayan eşya için "envanterinde yok" demez, bazı eşyaların görünmeyebileceğini yazar (öneriyle kaydedildi — ⚠).
- **Hatalar:** 422 `INVENTORY_PRIVATE`, 404 `INVENTORY_NOT_FOUND`, 503 `STEAM_UNAVAILABLE`, 503 `MARKET_BUSY`, 429 `RATE_LIMIT_EXCEEDED`.
- **T190 (öneriyle kaydedildi — ⚠):** `blockers` engellerin hepsini taşır, ilkini değil. Satıcının takas engeli okunamadıysa listede `STEAM_UNAVAILABLE` durur, envanter yine döner. `itemSlug`, ürünü sitede henüz kimse satmadıysa `null`'dır. `phase` hep `null`, `stickers` hep boştur: Steam servisinin cevabı bu ikisini taşımaz.
- **Steam okuması:** en çok 5 dakikalık kayıt varsa 0, yoksa 1 envanter okuması; satıcının takas denetimi en çok 3 örnek. Temiz sonuç 24 saat saklanır ve en çok 48 saatlik olabilir; "takas edemez" 10 dakika saklanır; "okunamadı" saklanmaz, sonraki istekte yeniden sorulur (öneriyle kaydedildi — ⚠) (05 §12.9).

#### MK7 — `POST /market/sell/price-hints`

Satıcının kayıtlarını değiştirmez; uzun liste adrese sığmadığı için `POST`'tur. Steam'e gitmez. Tek yazdığı, ürünün ortak satırıdır: sitede henüz kimsenin satmadığı ürünün satırı burada açılır, çünkü satır olmadan fiyatı sıraya alınamaz (T190). `{ "assetIds": ["27348562891"] }` ya da `{ "listingIds": ["…"] }`; en çok 100.

```json
{ "items": [ { "assetId": "27348562891", "listingId": null, "cheapestPrice": "50.00", "steamPrice": "61.20", "steamPriceStatus": "READY" } ] }
```

`cheapestPrice`: **başka** satıcıların satın alınabilir en ucuz teklifi; yoksa `null`. `steamPriceStatus`: `READY`, `PENDING` (sıraya alındı; istemci 3 saniye sonra en çok 5 kez yeniden sorar), `UNAVAILABLE`. Eşya numarası istek sahibinin son okunan envanterinde yoksa satırı dönmez. İlan numarası **istek sahibinin ilanı değilse** ya da tanınmıyorsa satırı dönmez ve var olduğu söylenmez: ilan numaraları herkese açıktır, eşya numarası ve Steam fiyatı değildir.

**Hangi fiyatlar öne alınır (T190; öneriyle kaydedildi — ⚠):** yalnız sorulan, satılabilen ve fiyatı olmayan ya da eskimiş (08 §11.9) ürünler, sorulduğu sırayla, **satıcı başına 5 dakikada en çok 20 ürün**. Öne alınanlar listesi bütün satıcılar için ortak ve 200'lüktür; pay olmasa iki büyük envanter onu doldururdu. Pay dışında kalan ürün olağan sırasını bekler; ekran görünen satırları sormalıdır. Sitede ürün satırı henüz olmayan eşya pay dışında kalırsa satırı da açılmaz: `PENDING` döner ama hiçbir sıraya girmemiştir. Satıcının payı boşalınca yeniden sorulursa ya da eşya yayınlanınca sıraya girer. Son bir saatte Steam'in fiyat vermediği ürün `UNAVAILABLE` döner.

#### MK8 — `POST /market/listings`

```json
{
  "networks": ["ETHEREUM"],
  "items": [ { "assetId": "27348562891", "price": "50.00" }, { "assetId": "27348562999", "price": "12.00" } ]
}
```

En çok 100 eşya. S27'nin en çok 5 dakikalık okuması kullanılır (05 §12.9); daha eskiyse envanter bir kez yeniden okunur. Engel ya da okuma hatası **bütün** isteği durdurur; eşyaya ait sorun yalnız o satırı.

**Response (200):**

```json
{
  "results": [
    { "assetId": "27348562891", "outcome": "PUBLISHED", "listingId": "…", "hiddenReasons": [], "reviewReasons": [], "reason": null },
    { "assetId": "27348562999", "outcome": "NOT_PUBLISHED", "listingId": null, "hiddenReasons": [], "reviewReasons": [], "reason": "ITEM_NOT_TRADEABLE" }
  ]
}
```

| `outcome` | Ek alan |
|---|---|
| `PUBLISHED` | — |
| `PUBLISHED_HIDDEN` | `hiddenReasons` (§13.6) |
| `IN_REVIEW` | `reviewReasons`: `PRICE`, `PREVIOUSLY_REMOVED`, `GENERAL`. Uyuyan hesap yalnız `GENERAL` döner; kuralın adı söylenmez |
| `NOT_PUBLISHED` | `reason`: `ITEM_NOT_IN_INVENTORY`, `ITEM_NOT_TRADEABLE`, `ITEM_NOT_TRACEABLE`, `ITEM_IN_PRIVATE_SALE`, `ITEM_ALREADY_LISTED` (`listingId` = var olan ilan), `PRICE_OUT_OF_RANGE`, `NETWORK_MIN_AMOUNT_NOT_MET`, `LISTING_LIMIT_REACHED`, `DUPLICATE_ITEM`, `STEAM_UNAVAILABLE` (Steam eksik liste gönderdi, eşya görülmedi), `UNEXPECTED_ERROR` |

- 201 değil 200 döner: tek istekte birden çok kayıt ve başarısız satır vardır, tek `Location` yazılamaz.
- Fiyat biçimi: metin olarak rakamlar ve noktadan sonra en çok iki ondalık (`"50"`, `"50.5"`, `"50.00"`). Virgül, binlik ayırıcı, işaret, boşluk, üstel yazım ve on ikiden çok basamak kabul edilmez, yuvarlama yapılmaz; bozuksa bütün istek 400 `VALIDATION_ERROR`. P2P'nin ayrıştırıcısı kullanılmaz: o `1,000`'i bin sayar (T190).
- **Eksik olabilen liste** (05 §12.9) (öneriyle kaydedildi — ⚠): listede görülmeyen eşyanın satırı `ITEM_NOT_IN_INVENTORY` değil `STEAM_UNAVAILABLE` olur ("okunamadı"); görülen eşyalar yayınlanır. Görülmeyen eşya istek sahibinin açık ilanındaysa `ITEM_ALREADY_LISTED` döner. MK12'de de aynıdır.
- `DUPLICATE_ITEM`: aynı eşya istekte iki kez varsa **hiçbiri** yayınlanmaz; hangi fiyatın istendiği tahmin edilmez (öneriyle kaydedildi — ⚠).
- **Yarıda duran istek (T190; öneriyle kaydedildi — ⚠):** her eşya ayrı yazılır. Yazma sırasında satıcıdan ya da pazar yerinden gelen bir engel çıkarsa (kapandı, askıya alındı, veritabanı yoğun) ve henüz hiçbir eşya yayınlanmadıysa bütün istek o hatayı döner. En az biri yayınlandıysa cevap 200'dür, kalan satırların `reason`'ı o engelin kodudur (`MARKETPLACE_CLOSED`, `MARKET_BUSY`, `ACCOUNT_SUSPENDED` ve yukarıdaki engeller). Beklenmeyen hata yalnız o satırı `UNEXPECTED_ERROR` yapar; art arda üç olursa kalanlar denenmez. **`UNEXPECTED_ERROR` "ilan açılmadı" demek değildir:** veritabanı yazıp cevabı kaybolduysa ilan satıştadır. İstemci sayfayı yeniler; aynı istek tekrarlanırsa ikinci ilan açılmaz, satır `ITEM_ALREADY_LISTED` ve ilan numarasıyla döner.
- `networks`: pazar yerinde kapalı ağ 422 `NETWORK_NOT_SELLABLE` + `network`.
- **Tekrar gelen istek:** satıştaki eşya `ITEM_ALREADY_LISTED` ve var olan `listingId` ile döner; ikinci ilan oluşmaz (06 §9.6 indeksi). Fiyatı da değişmez. `listingId` yalnız istek sahibinin kendi ilanıysa döner; envanter denetimi önce gelir, başkasının eşyası `ITEM_NOT_IN_INVENTORY` alır.
- **Sonuç gelmezse:** istemci `GET /market/selling/listings?assetIds=…` ile hangilerinin yayınlandığına bakar, yalnız kalanları yeniden gönderir.
- **Hatalar:** yukarıdaki engeller, 422 `INVENTORY_PRIVATE`, 404 `INVENTORY_NOT_FOUND`, 503 `STEAM_UNAVAILABLE`, 503 `MARKET_BUSY` (hiçbir ilan yayınlanmadı), 429 `RATE_LIMIT_EXCEEDED`, 503 `MARKETPLACE_CLOSED`.
- **İlan sınırı:** tekrar gelen istekte sınır doluysa istek durmaz, satırlar `ITEM_ALREADY_LISTED` döner; sınırı dolduran, cevabı kaybolmuş ilk istek olabilir (T190).

### 13.6 Satıcı Paneli (S30)

**Gizlenme nedenleri (`hiddenReasons`):**

| Kapsam | Değerler |
|---|---|
| Bütün ilanlar | `NO_RESPONSE`, `INVENTORY_PRIVATE`, `NOT_SELLING`, `ORDER_LIMIT`, `SALES_BAN`, `SELLER_REVIEW`, `SELLER_REVIEW_REJECTED`, `ACCOUNT_CONDITION`, `MARKETPLACE_CLOSED` |
| Tek ilan | `NO_SELLABLE_NETWORK`, `PAYOUT_ADDRESS_COOLDOWN`, `CONGESTED` (kuyruk sınırı ya da sipariş tavanı). Bütün ilanlar `CONGESTED` yüzünden gizliyse MK13 de döner. `ITEM_IN_SALE`: eşyanın başka bir açık işlemi ya da siparişi var; hiçbir akış ilanı bu hâlde bırakmaz, "gizli ama nedensiz" cevap olmasın diye durur (T191; öneriyle kaydedildi — ⚠) |

Yalnız `NO_RESPONSE` ve `INVENTORY_PRIVATE` satıcının açmasını ister (MK18). `NOT_SELLING` MK17 ile açılır, ötekiler kendiliğinden biter.

#### MK9 — `PUT /market/listings/prices`

Tek ve toplu fiyat değişikliği aynı uçtur.

```json
{
  "preview": true,
  "mode": "MATCH_CHEAPEST",
  "percent": null,
  "items": [ { "listingId": "…", "price": null, "expectedPrice": "50.00" } ],
  "sendToReview": false
}
```

| Alan | Kural |
|---|---|
| `preview` | `true`: hiçbir şey yazılmaz, eski ve yeni fiyat döner |
| `mode` | `SET` (satırdaki `price`), `MATCH_CHEAPEST`, `PERCENT` (`percent` −90 … 900, 0 dışında; sınır öneriyle kaydedildi — ⚠) |
| `expectedPrice` | Satıcının ekranda gördüğü fiyat. Farklıysa satır değişmez, `PRICE_CHANGED` döner |
| `sendToReview` | `true`: inceleme isteyen yeni fiyat ilanı incelemeye gönderir. `false`: eski fiyat kalır |

`MATCH_CHEAPEST` ve `PERCENT` uygulanırken istemci önizlemede gördüğü fiyatları `SET` ile gönderir; böylece satıcının onaylamadığı bir fiyat yazılmaz (öneriyle kaydedildi — ⚠).

```json
{ "results": [ { "listingId": "…", "outcome": "CHANGED", "oldPrice": "50.00", "newPrice": "48.50", "reason": null } ] }
```

`outcome`: `CHANGED`, `UNCHANGED`, `SENT_TO_REVIEW`. `UNCHANGED` nedenleri: `ALREADY_CHEAPEST`, `NO_OTHER_OFFER`, `REVIEW_REQUIRED`, `HAS_ORDER`, `IN_REVIEW`, `PRICE_CHANGED`, `PRICE_OUT_OF_RANGE`, `NETWORK_MIN_AMOUNT_NOT_MET`, `LISTING_CLOSED`, `NOT_FOUND`. Bir satırın geçememesi ötekileri durdurmaz. **Tekrar:** aynı fiyat yeniden gelirse `PRICE_CHANGED` ya da `UNCHANGED` döner, etkisi yoktur.

**T191 (öneriyle kaydedildi — ⚠):**

- 1–100 satır; aynı ilan iki kez gelirse 400 `VALIDATION_ERROR`. `preview: false` yalnız `SET` ile gelir, öteki iki kip 400 alır: yukarıdaki kural sunucuda da tutulur.
- Nedenlerin sırası: `NOT_FOUND` → `LISTING_CLOSED` / `HAS_ORDER` / `IN_REVIEW` → `PRICE_CHANGED` → kipin kendi nedenleri → fiyat sınırları → `REVIEW_REQUIRED`. Yeni fiyat eskisiyle aynıysa `UNCHANGED`, `reason: null`.
- `oldPrice` yalnız `NOT_FOUND`'da `null`'dır; `newPrice` hesaplanmadıysa `null`. `REVIEW_REQUIRED` satırı istenen yeni fiyatı taşır.
- Fiyat düşerken yalnız fiyat sapması denetlenir, artarken ilk yayının bütün nedenleri (03 §13.3).
- Her satır ayrı yazılır; yarıda duran istek MK8'deki gibidir. Envanter okunmaz.

#### MK10, MK11, MK12

| Uç | İstek | Sonuç | Tekrar gelirse | Hatalar |
|---|---|---|---|---|
| MK10 `POST /market/listings/extend` | `{ "all": true }` ya da `{ "listingIds": [] }` | `{ "extendedCount": 14, "expiresAt": "…", "skipped": [ { "listingId": "…", "reason": "HAS_ORDER" } ] }`. Gizli ilanın süresi de uzar, `hiddenReasons` MK14'te görünür. Başkasının ilanı `skipped` içinde `NOT_FOUND` alır. Öteki nedenler `IN_REVIEW`, `LISTING_CLOSED`. `listingIds` en çok 100; ikisi birden ya da hiçbiri 400. Hiçbiri uzamadıysa `expiresAt` `null` (T191; öneriyle kaydedildi — ⚠) | Bitiş yine şimdi + 30 gün olur; zararsız | — |
| MK11 `DELETE /market/listings/:listingId` | — | 200 `{ "status": "CLOSED", "closeReason": "SELLER_REMOVED" }`. İncelemedeki ilan da kaldırılır | Kapalı ilanda 200 ve var olan `closeReason` | 409 `LISTING_HAS_ORDER` + `orderId`, 404 `LISTING_NOT_FOUND` |
| MK12 `POST /market/listings/reopen` | `{ "listingIds": ["…"] }`, en çok 100 | MK8'in cevabı; satırlar `assetId` yerine `listingId` ile döner. Eski fiyat ve ağlarla açılır; envanter MK8'deki gibi **bir kez** okunur, kaç ilan olursa olsun. Satır nedenlerine iki değer eklenir: `LISTING_NOT_REOPENABLE` (reddedilen, yöneticinin kaldırdığı, satılan) ve `NOT_FOUND`. Bütün satırlar baştan reddedilirse Steam'e gidilmez. Kabul ettiği ağ artık kapalıysa ilan gizli açılır (T190; öneriyle kaydedildi — ⚠). İlanın ağında satıcının ödeme adresi yok, ama başka bir açık ağda varsa da gizli açılır (`NO_SELLABLE_NETWORK`); MK8 aynı durumda 422 `SELLER_WALLET_ADDRESS_MISSING` verir (öneriyle kaydedildi — ⚠). `UNEXPECTED_ERROR` satırında ilan açılmış olabilir, sayfa yenilenir (MK8) | Açık ilanda satır `ITEM_ALREADY_LISTED` | MK8 hataları |

Başkasının ilanı MK11'de 404, MK12'de `NOT_FOUND` satırıdır; var olduğu söylenmez.

#### MK13 — `GET /market/selling`

```json
{
  "isSelling": true,
  "hiddenReasons": [ { "code": "NO_RESPONSE", "until": null, "count": null, "conditions": [], "canReopen": true } ],
  "pendingOrders": [ { "orderId": "…", "number": "SK-20418", "itemName": "AK-47 | Redline", "approvalRemainingSeconds": 1458 } ],
  "listedValue": "1240.00", "awaitingSettlementTotal": "310.00",
  "averageApprovalSeconds": 540, "reputationScore": 4.9,
  "hasExternalNotificationChannel": false, "listingCount": 12,
  "listingCountByNetwork": [ { "network": "ETHEREUM", "count": 12 } ],
  "openOrderCount": 2
}
```

`hiddenReasons[].until`: satış yasağının sonu; `count`: sipariş sınırındaki sayı; `conditions`: `ACCOUNT_CONDITION`'da eksik olan koşulların §13.5'teki kodları (ör. `MOBILE_AUTHENTICATOR_REQUIRED`), ötekilerde boş. Birden çok neden varsa hepsi döner. `listingCount`: kapanmamış ilanlar. `openOrderCount`: kullanıcının alıcı ya da satıcı olduğu, onay bekleyen ve süren siparişler. İki sayı 04 §7.8'in "Pazar yeri kapalıyken menü" kuralının, `listingCountByNetwork` ise S08'in adres değiştirmeden **önceki** uyarısının kaynağıdır; MK13 kapalıyken de çalışır.

**T191 (öneriyle kaydedildi — ⚠):** `listedValue`, o an görünen ilanların fiyat toplamıdır; gizli, incelemedeki ve siparişi süren ilan girmez. `awaitingSettlementTotal`, teslim edilmiş ve mutabakatı bitmemiş pazar yeri satışlarının fiyat toplamıdır (brüt; net tutar MK16'dadır); mutabakatı biten satış, ödemesi henüz gitmediyse de girmez, MK16'dadır. `conditions` değerleri: `ACCOUNT_SUSPENDED`, `MOBILE_AUTHENTICATOR_REQUIRED`, `ACCOUNT_FLAGGED`, `STEAM_ACCOUNT_LIMITED`, `STEAM_ACCOUNT_TOO_NEW`, `STEAM_UNAVAILABLE` (takas uygunluğu hiç okunmadı; ilanı olmayan satıcıya yazılmaz). Süresi dolmuş ama işin henüz kapatmadığı ilan sayılara girmez. `averageApprovalSeconds` ve `reputationScore` veri yoksa `null`'dır. Steam'e gidilmez.

#### MK14 — `GET /market/selling/listings`

Süzgeç `state`: `ON_SALE`, `HIDDEN`, `IN_REVIEW`, `CLOSED`. `assetIds`: MK8'in sonuç denetimi için, en çok 100. Yalnız istek sahibinin ilanları döner; başkasına ait eşya numarası sonuçsuz kalır. Satır:

```json
{
  "listingId": "…", "assetId": "27348562891", "itemSlug": "…", "name": "…", "exterior": "…", "imageUrl": "…", "wear": 0.2214,
  "status": "ACTIVE", "isCheapest": true, "hiddenReasons": [],
  "closeReason": null, "closeNote": null, "canReopen": false,
  "price": "50.00", "cheapestOtherPrice": "51.00",
  "expiresAt": "2027-01-26T18:04:00Z", "networks": ["ETHEREUM"], "activeOrderId": null
}
```

**T191 (öneriyle kaydedildi — ⚠):** `ON_SALE` görünen ve siparişi süren ilanlardır; `HIDDEN` satışta olup görünmeyenlerdir, `hiddenReasons` hesap nedenlerinin **hepsini** taşır. Ağ nedenlerinden (`CONGESTED`, `PAYOUT_ADDRESS_COOLDOWN`, `NO_SELLABLE_NETWORK`) yalnız en belirleyicisi döner: adresi hazır bir ağ varsa `CONGESTED`, yoksa bekleyen adres varsa `PAYOUT_ADDRESS_COOLDOWN`, o da yoksa `NO_SELLABLE_NETWORK`. `ITEM_IN_SALE` yedek nedendir, yalnız başka neden yokken yazılır. Görünürlüğe listeyi süzen aynı kural karar verir (05 §12.11), nedenler onu yalnız açıklar. Süresi dolmuş ama işin henüz kapatmadığı ilan `CLOSED` / `EXPIRED` döner. `canReopen`: MK12'nin açabileceği kapalı ilan; aynı eşyanın başka açık ilanı, süren işlemi (P2P dahil) ya da onay bekleyen siparişi varsa `false`. Yöneticinin kaldırdığı ama siparişi süren ilanda `closeNote` doludur, `closeReason` `null`'dır: ilan henüz kapanmamıştır, not sipariş bitince kapanacağını anlatır. Süzgeç verilmezse bütün ilanlar, en yeni önce. Tanınmayan `state` ya da bozuk `assetIds` (virgülle ayrılmış rakamlar) 400 `VALIDATION_ERROR`.

#### MK15 — `GET /market/selling/orders`

`state`: `AWAITING_APPROVAL`, `ACTIVE`, `FINISHED`. Satır: `orderId`, `number`, `itemName`, `imageUrl`, `price`, `stage` (§13.7), `remainingSeconds`, `createdAt`. Alıcıya ait hiçbir alan yoktur.

#### MK16 — `GET /market/selling/payments`

```json
{
  "totals": { "AWAITING_SETTLEMENT": "310.00", "QUEUED": "120.00", "PREPARING": "0.00", "SENT": "4210.00" },
  "items": [
    { "orderId": "…", "number": "SK-20418", "itemName": "…", "section": "QUEUED", "amount": "49.00", "network": "ETHEREUM", "earliestPayoutAt": null, "sectionSince": "2027-01-04T09:12:00Z", "isUnderReview": false, "sentAt": null, "payoutAddress": null, "txHash": null }
  ],
  "totalCount": 9, "page": 1, "pageSize": 20
}
```

| `section` | Koşul |
|---|---|
| `AWAITING_SETTLEMENT` | Teslim edildi, mutabakat bitmedi. `earliestPayoutAt` dolu |
| `QUEUED` | Mutabakat bitti, ödeme gönderilebilir ama pay ya da ortak tavanda yer yok: `PayoutQueuedAt` dolu ve `PayoutReleasedAt` boş. Yönetici onayı gerekiyorsa onaydan sonraki bekleme de buradadır |
| `PREPARING` | Mutabakat bitti, henüz gitmedi ve `QUEUED` değil: yönetici onayı bekleniyor, yeri açılmış ama gönderilmemiş (toplama, yeniden deneme, ücret ertelemesi), takılan ödeme, hedef adres engeli. Yeri açılan ödeme daha önce sırada beklemiş olsa da buradadır. Neden **yazılmaz** |
| `SENT` | Gönderildi. `sentAt`, `amount` (net), `payoutAddress`, `txHash` dolu |

Teslim edilmiş her sipariş, ödemesi gidene ya da iade edilene kadar tam bir bölümdedir. İtirazlı ya da dondurulmuş ödemede `isUnderReview: true` döner, bölümü değişmez. Süzgeç: `section`. `amount`: `SENT`'te gerçekten giden net tutar; ondan önce **beklenen net tutar**, yani satıcının fiyatından o an bilinen kesinti düşülmüş hâli. Ağ ücreti gönderim anında kesinleştiği için sonradan küçülebilir (02 §4.7).

#### MK17 ve MK18

| Uç | İstek | Sonuç | Tekrar gelirse | Hatalar |
|---|---|---|---|---|
| MK17 `PUT /market/selling/availability` | `{ "isSelling": false }` | `{ "isSelling": false, "hiddenReasons": [] }` | Aynı değer: etkisiz 200 | — |
| MK18 `POST /market/selling/reopen` | — | `{ "visibleCount": 11, "hiddenReasons": [] }`. Cevapsızlık damgası silinir; gizli envanter nedeni varsa envanter önce taze okunur, eşyası olmayan ilan kapanır | Neden kalmadıysa etkisiz 200 | 422 `INVENTORY_PRIVATE` (hâlâ gizli), 503 `STEAM_UNAVAILABLE` ya da `MARKET_BUSY`, 404 `INVENTORY_NOT_FOUND`, 429 `RATE_LIMIT_EXCEEDED` (hiçbir neden silinmez). Envanter okuması gerekmiyorsa hiçbiri okuma yüzünden dönmez |

**T191 (öneriyle kaydedildi — ⚠):** `hiddenReasons` ikisinde de MK13'ün nesneleridir ve işlemden sonra kalan nedenleri taşır; `visibleCount` görünen ilan sayısıdır. MK18 eksik olabilen listeyle de açar: envanter okunabilmiştir, görülmeyen eşyanın ilanı kapanmaz (05 §12.9). Okuma sürerken envanter başka bir okumada yeniden gizli görüldüyse 503 `MARKET_BUSY` döner ve neden silinmez.

### 13.7 Sipariş (S28, S29, S31)

#### MK5 — `GET /market/listings/:listingId/checkout`

```json
{
  "listing": { "listingId": "…", "itemSlug": "…", "name": "AK-47 | Redline", "exterior": "FIELD_TESTED", "imageUrl": "…", "wear": 0.2214, "paintSeed": 412, "phase": null, "stickers": [], "seller": { "…": "SellerSummary" } },
  "price": "50.00", "commissionRate": 0.02, "commissionAmount": "1.00",
  "networkQuotes": [ { "network": "ETHEREUM", "networkFeeAmount": "0.00", "totalAmount": "51.00", "hasRefundAddress": true, "refundCooldownEndsAt": null, "newAddressCooldownHours": null } ],
  "hasTradeUrl": true,
  "approvalTimeoutMinutes": 30, "paymentTimeoutMinutes": 60,
  "blockers": []
}
```

Alıcının kendi takas bağlantısı ve iade adresi bu cevapta **yoktur**; ekran maskeli hâlini U1'den (`steamTradeUrl`, `wallets[]`) yazar. Böylece alıcıya dönen hiçbir pazar yeri cevabında Steam bağlantısı bulunmaz ve §13.3 sınaması istisnasız işler. `newAddressCooldownHours`: bu ağda iade adresi yok ama başka ağda varsa doludur. `blockers`: aşağıdaki alıcı kodlarının o an bilinenleri; Steam'e sorulmaz. İlan artık alınamıyorsa 409 `LISTING_NOT_AVAILABLE` + `details.nextOffer` (MK19'daki gibi), kendi ilanıysa 422 `OWN_LISTING`, hiç yoksa 404 `LISTING_NOT_FOUND`.

Takas bağlantısı ve iade adresi bu uçla değil, bugünkü U17 ve U4 ile kaydedilir; Steam onayı ve bekleme süresi kuralları oradadır.

**Kodda netleşenler (T193):** yalnız sipariş verilebilecek ağlar döner; ağın kendi servisi kapalıysa o ağ da listede yoktur. Siparişe ayrılmış ilan burada `LISTING_NOT_AVAILABLE` alır; `LISTING_TAKEN` yalnız MK19'dadır (öneriyle kaydedildi — ⚠). `blockers` satırı `{ "code", "details" }` biçimindedir; deneme engelinde `details.retryAfterSeconds` taşır. Steam'e hiç sorulmaz. `hasTradeUrl` yalnız **kaydın varlığıdır**: bağlantı artık geçersizse ya da başkasınınsa da `true` döner, bunu MK19 `BUYER_TRADE_URL_MISSING` ile söyler.

#### MK19 — `POST /market/orders`

```json
{ "clientRequestId": "b7c2…", "listingId": "…", "network": "ETHEREUM", "expectedPrice": "50.00", "expectedTotal": "51.00" }
```

`clientRequestId`: tarayıcının, alıcı "Siparişi ver"e bastığında ürettiği rastgele GUID. Aynı basışın yeniden denemesinde aynı değer, yeni fiyatı onaylayınca yeni değer gider.

**Response (201):** MK21'in cevabı; `Location: /api/v1/market/orders/{orderId}`. Satıcının envanteri geçici olarak okunamadıysa ya da yalnız ona yer kalmadıysa (08 §11.2) sipariş yine açılır (02 §24.7); cevap bunu söylemez, çünkü alıcının yapacağı bir şey yoktur.

**Tekrar gelen istek:** aynı alıcı ve aynı `clientRequestId` için sipariş varsa yenisi açılmaz, **200** ile var olan döner; hiçbir denetim yeniden çalışmaz ve sayaç artmaz. Aynı kimlik farklı ilanla gelirse 409 `REQUEST_ID_REUSED`. İstemci cevabı alamazsa aynı isteği yineler; sipariş oluşmuşsa onu, oluşmamışsa yeni sonucu alır. **İlk istek hâlâ sürüyorsa** ikinci Steam okuması başlamaz: 409 `ORDER_REQUEST_IN_PROGRESS` + `details.retryAfterSeconds` (2) döner, istemci aynı isteği o süre sonra yineler.

**Kodda netleşenler (T193; hepsi öneriyle kaydedildi — ⚠):**

- Aynı kimlik farklı **ağ, fiyat ya da toplamla** gelirse de `REQUEST_ID_REUSED` döner: eski siparişi göstermek, alıcıya yeni koşulun kabul edildiğini düşündürürdü.
- Pazar yeri kapalıyken (503) ve hesap askıdayken (403) tekrar gelen istek de bu cevabı alır; var olan sipariş dönmez.
- İlan alıcının **kendi** bekleyen siparişine ayrılmışsa kod `LISTING_TAKEN` değil `ORDER_PENDING_WITH_SELLER`'dır.
- Kayıtlı takas bağlantısı alıcınınki değilse ya da artık okunamıyorsa `BUYER_TRADE_URL_MISSING` döner; yenisi istenir.
- Fiyat ağın alt tutarının altındaysa ya da ağın servisi kapalıysa `NETWORK_NOT_SELLABLE` döner. `NETWORK_MIN_AMOUNT_NOT_MET` yalnız alt tutar istek sürerken değişirse görülür.
- Steam satıcının envanteri için "yok" (401) derse sipariş açılmaz, ama ilan kapanmaz (05 §12.9).
- Günlük sınırlar (kapanan ya da ödenmeyen siparişler) yasak yazılmadan da satın almayı durdurur; `bannedUntil`, sayının sınırın altına ineceği andır.
- Veritabanı kilitlenmesi ya da kilit bekleme süresi dolarsa `MARKET_BUSY` (5 saniye); deneme sayılmaz. Kayıt cevapsız kaldıysa sipariş oluşmuş olabilir, aynı kimlikle yinelenen istek onu bulur.
- Gövdesi çözülemeyen istek (sayı olarak yazılmış tutar, GUID olmayan kimlik) öteki uçlardaki gibi çatının kendi 400'ünü alır; zarf taşımaz.

**Hatalar — ilan ve toplam:**

| Kod | HTTP | `details` |
|---|---|---|
| `ORDER_TOTAL_CHANGED` | 409 | `price`, `commissionRate`, `commissionAmount`, `networkFeeAmount`, `totalAmount` (yeni değerler). Sipariş oluşmaz |
| `LISTING_TAKEN` | 409 | `nextOffer` |
| `LISTING_NOT_AVAILABLE` | 409 | `nextOffer`. Satıcı tarafındaki bütün nedenler (süre, inceleme, yasak, yüksek hacim, adres bekleme süresi, gizli envanter, eşya gitmiş) bu tek kodu alır; neden alıcıya söylenmez. Adres bekleme süresi yalnız ilanın **satılabilir ağı kalmadıysa** bu kodu verir; bir ağ kaldıysa aşağıdaki `NETWORK_NOT_SELLABLE` döner |
| `LISTING_NOT_FOUND` | 404 | — |
| `OWN_LISTING` | 422 | — |
| `NETWORK_NOT_SELLABLE` | 422 | `network`, `sellableNetworks`. İki ağlı ilanda istenen ağın ödeme adresi bekliyorsa da bu döner; `sellableNetworks` kalan ağdır, neden söylenmez |
| `MARKETPLACE_CLOSED` | 503 | — |

**Hatalar — alıcı:**

| Kod | HTTP | `details` | Saatlik deneme sayacına yazılır mı |
|---|---|---|---|
| `BUYER_MARKET_BANNED` | 403 | `bannedUntil` | Hayır |
| `OPEN_ORDER_LIMIT_REACHED` | 422 | `limit` | Hayır |
| `ORDER_PENDING_WITH_SELLER` | 422 | `orderId` (kendi siparişi) | Hayır |
| `BUY_ATTEMPT_LIMIT_REACHED` | 429 | `retryAfterSeconds` + `Retry-After` | — |
| `BUYER_TRADE_URL_MISSING`, `BUYER_REFUND_ADDRESS_MISSING` | 422 | `network` (yalnız ikincide) | Evet |
| `MOBILE_AUTHENTICATOR_REQUIRED`, `ACCOUNT_FLAGGED`, `STEAM_ACCOUNT_LIMITED`, `STEAM_ACCOUNT_TOO_NEW`, `WALLET_CHANGE_COOLDOWN_ACTIVE`, `SANCTIONS_MATCH`, `INVALID_WALLET_ADDRESS`, `NETWORK_MIN_AMOUNT_NOT_MET` | T6'daki | T6'daki | Evet |
| `STEAM_UNAVAILABLE` (alıcının hesabı doğrulanamadı) | 503 | — | Hayır |
| `MARKET_BUSY` (alıcının takas denetimi tamamlanamadı) | 503 | `retryAfterSeconds`. Sipariş oluşmaz. Yer olan örnekler okunup saklandığı için sonraki deneme yalnız eksiği okur | Hayır |
| `ORDER_REQUEST_IN_PROGRESS` | 409 | `retryAfterSeconds` | Hayır |

**`nextOffer`:** `listingId`, `price`, `totalAmount`, `priceDifference`, `wear`, `seller` (`SellerSummary`) ya da `null`. MK21'de satıcı kaynaklı kapanışta, Steam cevap vermediğinde ve satıcının onaydan sonra, ödemeden önceki iptalinde de dolar. Aynı ürünün satın alınabilir en ucuz teklifidir; alıcının kendi ilanı ve az önce kapanan ilan önerilmez. Alıcı yasaklıysa ya da engel alıcıdansa dönmez. MK5 ve MK19'da (T193; öneriyle kaydedildi — ⚠): MK5'in `blockers`'ında hesaba ait bir engel varsa da dönmez (açık sipariş sınırı, işaretli hesap, çok yeni Steam hesabı, süren deneme engeli; ikisi aynı listeye bakar); alıcının onay beklediği satıcının ilanı atlanır. `totalAmount`, istenen ağ o ilanda satılabiliyorsa o ağda, değilse en ucuz ağda hesaplanır.

#### MK21 — `GET /market/orders/:orderId`

Siparişin iki tarafı görür; başkasına 404 `ORDER_NOT_FOUND` döner (var olduğu söylenmez; ekran "Bu siparişe erişimin yok" yazar — öneriyle kaydedildi — ⚠).

```json
{
  "orderId": "…", "number": "SK-20418", "role": "BUYER",
  "stage": "AWAITING_SELLER", "remainingSeconds": 1458, "isFrozen": false, "isExtended": false,
  "approvalTimeoutMinutes": 30, "paymentTimeoutMinutes": 60, "deliveryTimeoutMinutes": 720,
  "item": { "itemSlug": "…", "name": "AK-47 | Redline", "exterior": "FIELD_TESTED", "imageUrl": "…", "wear": 0.2214, "paintSeed": 412, "phase": null, "stickers": [] },
  "counterparty": { "sellerId": "…", "displayName": "Ali", "initial": "A", "reputationScore": 4.9 },
  "price": "50.00", "commissionAmount": "1.00", "networkFeeAmount": "0.00", "totalAmount": "51.00", "network": "ETHEREUM",
  "sellerReceives": null, "listing": null,
  "closing": null, "nextOffer": null,
  "payoutState": null, "refundState": null, "paymentNotices": [],
  "remainingWithdrawals": 5,
  "actions": ["WITHDRAW"],
  "log": [ { "code": "ORDER_CREATED", "at": "2026-12-27T18:04:00Z", "txHash": null } ],
  "createdAt": "2026-12-27T18:04:00Z"
}
```

| Alan | Kural |
|---|---|
| `counterparty` | Satıcıya onaydan önce yalnız `{ "reputationScore": 4.6 }` döner; ekran "Bir alıcı" yazar. Onaydan sonra iki tarafın kimliği T5'ten okunur |
| `sellerReceives` | Yalnız satıcıya |
| `isExtended` | Yalnız `AWAITING_FINALITY`'de `true` olabilir: kesinleşme payı doldu ama beklemeye devam ediliyor. Ekran "Ağ yavaş" yazar |
| `approvalTimeoutMinutes`, `paymentTimeoutMinutes`, `deliveryTimeoutMinutes` | Siparişe **sabitlenen** süreler; adım çubuğu bunları yazar. MK1'deki süreler yalnız yeni siparişler içindir ve pazar yeri kapalıyken dönmez |
| `listing` | Yalnız satıcıya ve yalnız biten siparişte: `{ "listingId": "…", "status": "ACTIVE", "hiddenReasons": [] }`. Ekran "İlanın listeye döndü" sözünü ancak `status` `ACTIVE` ve `hiddenReasons` boşsa yazar; değilse nedeni yazar (04 §7.14) |
| `stage` | Aşağıdaki tablo |
| `closing` | Yalnız `CLOSED`'da: `{ "code": "…", "detail": "…", "note": "…" }`. `code` role göredir. `detail` yalnız engelin **sahibine** döner (değerler aşağıda); `note` yöneticinin yazdığı nottur (06 §9.3.4 `CloseNote`) |
| `payoutState` | Yalnız satıcıya, teslimden sonra: MK16'nın `section` değeri |
| `refundState` | Yalnız alıcıya: `QUEUED` ya da `NEEDS_STAFF_APPROVAL` (tek başına paydan büyük iade) |
| `paymentNotices` | Yalnız alıcıya: `[ { "code": "REFUND_TOO_SMALL", "amount": "0.50", "txHash": "…", "willRetry": true } ]`. İade edilemeyecek kadar küçük olduğu için adreste kalan tutar: sonucu `REFUND_BLOCKED` olan ödeme ya da kabul edilmiş ödemenin iade edilemeyen fazlası (05 §12.7; öneriyle kaydedildi — ⚠). `willRetry`: ödeme günde bir yeniden tartılıyor, ücret düşerse iade edilecek (`RefundEvaluatedAt` dolu `REFUND_BLOCKED`); fazlada `false`. İade açılınca kayıt listeden çıkar. İptal olmuş siparişte de döner |
| `remainingWithdrawals` | Yalnız alıcıya, onaydan önce |
| `actions` | O an basılabilecek düğmeler: `APPROVE`, `REJECT`, `WITHDRAW`, `REOPEN_LISTINGS`. Onaydan sonra T5'in `availableActions`'ı geçerlidir |
| `log` | `ORDER_CREATED`, `ITEM_VERIFIED`, `SELLER_NOTIFIED`, `SELLER_APPROVED`, `PAYMENT_FINALIZED`, `DELIVERY_VERIFIED`, `PAYOUT_SENT` (`txHash` ile), `ORDER_CLOSED`. Karşı tarafın engel ayrıntısı yazılmaz |

| `stage` | Kaynak |
|---|---|
| `AWAITING_SELLER` | Onay bekleyen sipariş |
| `CLOSED` | Onaydan önce kapandı |
| `AWAITING_PAYMENT` | `SELLER_CONFIRMED`, ödeme süresi işliyor |
| `AWAITING_FINALITY` | `SELLER_CONFIRMED`, ödeme süresi doldu. `isExtended: true` = pay uzadı, "Ağ yavaş" |
| `AWAITING_DELIVERY` / `DELIVERED` / `COMPLETED` | `PAYMENT_RECEIVED` / `ITEM_DELIVERED` / `COMPLETED` |
| `CANCELLED` / `REFUNDED` | `CANCELLED_*` / `REFUNDED` |

**Kapanış kodları (`closing.code`):**

| 05 §12.3.2 nedeni | Alıcıya | Satıcıya |
|---|---|---|
| `SELLER_NO_RESPONSE` | `SELLER_NO_RESPONSE` | `SELLER_NO_RESPONSE` |
| `SELLER_REJECTED` | `SELLER_REJECTED` | `SELLER_REJECTED` |
| `SELLER_SIDE_BLOCK`, `SELLER_INVENTORY_PRIVATE` | `SELLER_CANNOT_COMPLETE` | `SELLER_SIDE_BLOCK` + `detail` |
| `BUYER_SIDE_BLOCK` | `BUYER_SIDE_BLOCK` + `detail` | `BUYER_CANNOT_COMPLETE` |
| `BUYER_WITHDREW` | `BUYER_WITHDREW` | `BUYER_WITHDREW` |
| `STEAM_UNAVAILABLE` | `STEAM_UNAVAILABLE` | `STEAM_UNAVAILABLE` |
| `SELLER_LIMIT_REACHED`, `SELLER_SALES_BAN`, `SELLER_UNDER_REVIEW` | `SELLER_UNAVAILABLE` | `SELLER_UNAVAILABLE` + `detail` |
| `ACCOUNT_RESTRICTED`, kısıtlı taraf satıcı | `SELLER_UNAVAILABLE` | `OWN_ACCOUNT_RESTRICTED` |
| `ACCOUNT_RESTRICTED`, kısıtlı taraf alıcı | `OWN_ACCOUNT_RESTRICTED` | `BUYER_CANNOT_COMPLETE` |
| `ACCOUNT_RESTRICTED`, iki taraf | `OWN_ACCOUNT_RESTRICTED` | `OWN_ACCOUNT_RESTRICTED` |
| `MARKETPLACE_CLOSED` | `MARKETPLACE_CLOSED` | `MARKETPLACE_CLOSED` |
| `ADMIN_CANCELLED` | `ADMIN_CANCELLED` + `note` | `ADMIN_CANCELLED` + `note` |

**`closing.detail` değerleri (kapalı liste).** Yalnız sahibine döner; öteki tarafa alan `null`'dır. Kaynak `MarketplaceOrder.CloseDetail`; `ApprovalAttempts` hiçbir tarafa verilmez.

| Sahibi | Değerler |
|---|---|
| Satıcı (`SELLER_SIDE_BLOCK`) | `ITEM_NOT_IN_INVENTORY`, `ITEM_NOT_TRADEABLE`, `ITEM_NOT_TRACEABLE`, `ITEM_TRACE_CHANGED`, `ITEM_IN_PRIVATE_SALE`, `INVENTORY_PRIVATE`, `MOBILE_AUTHENTICATOR_REQUIRED`, `STEAM_ACCOUNT_LIMITED`, `STEAM_ACCOUNT_TOO_NEW` |
| Satıcı (`SELLER_UNAVAILABLE`) | `ORDER_LIMIT`, `SALES_BAN`, `SELLER_REVIEW` — saklanmaz, kapanış nedeninden üretilir |
| Alıcı (`BUYER_SIDE_BLOCK`) | `BUYER_TRADE_URL_INVALID`, `MOBILE_AUTHENTICATOR_REQUIRED`, `STEAM_ACCOUNT_LIMITED`, `STEAM_ACCOUNT_TOO_NEW` |

Yaptırım ve hesap işareti, karşı tarafa olağan bir engelle **aynı kodu** verir; kod karşılaştırarak ayırt edilemez. **Kabul edilen sınır:** olağan alıcı engeli yalnız satıcı "Onayla"ya basınca bulunur. Hiç basmamış satıcı `BUYER_CANNOT_COMPLETE` görürse nedenin alıcının hesap durumu olduğunu çıkarabilir; hangi durum olduğunu göremez, alıcının kimliğini de bilmez. Ayrı bir kod ya da geciktirme eklenmedi (öneriyle kaydedildi — ⚠).

#### MK20 — `GET /market/orders`

`state`: `ACTIVE`, `COMPLETED`, `CLOSED`. Satır: `orderId`, `number`, `itemName`, `imageUrl`, `sellerDisplayName` (onaydan önce süzülmüş), `totalAmount`, `stage`, `remainingSeconds`, `createdAt`. Üstte `buyerBan`: `{ "until": "…", "reason": "UNPAID_ORDERS" }` / `"PREAPPROVAL_CLOSES"` ya da `null`. Ödeme bekleyen satırlar önce gelir.

#### MK22 — `POST /market/orders/:orderId/approve`

İstek gövdesi yoktur. Steam okumaları sürerken istek açık kalır: okumalar en çok 20 saniye (08 §11.2), isteğin tamamı en çok 45 saniye (öneriyle kaydedildi — ⚠; vekil sunucunun varsayılan 60 saniyesinden kısa olmalı, yoksa sonuç yerine 504 dönebilir).

| Sonuç | Cevap |
|---|---|
| Onaylandı | 200 `{ "outcome": "APPROVED", "order": { … } }` |
| Kalıcı engel bulundu | 200 `{ "outcome": "CLOSED", "order": { … } }`; `closing` satıcıya söylenecek nedeni taşır. İstek işlendi ve sipariş değişti, bu yüzden hata kodu değildir |
| Steam cevap vermedi ya da bakım var | 503 `STEAM_UNAVAILABLE`. Sipariş açık kalır, satıcı yeniden dener |
| Okumaya yer yok | 503 `MARKET_BUSY` + `retryAfterSeconds`. Sipariş açık kalır. Deneme sayılır: süre bu yüzden dolarsa sipariş `STEAM_UNAVAILABLE` ile kapanır, satıcıya kusur yazılmaz |
| Önceki deneme sürüyor | 409 `APPROVAL_IN_PROGRESS`. İkinci okuma başlamaz |
| Sipariş artık açık değil | 409 `ORDER_NOT_OPEN`; neden yazılmaz, sayfa MK21'i okur |

**Tekrar gelen istek:** onaylanmış siparişte 200 `APPROVED` ve aynı sipariş; ikinci işlem oluşmaz (`Transaction.Id = orderId`). **Diğer hatalar:** 403 `NOT_ORDER_SELLER` (isteği yapan siparişin alıcısı), 404 `ORDER_NOT_FOUND` (tarafı değil ya da yok), 429 (son denemeden 60 saniye geçmedi; §13.1).

#### MK23 ve MK24

| | MK23 Reddet | MK24 Vazgeç |
|---|---|---|
| İstek | Gövde yok; sebep sorulmaz | Gövde yok; sebep sorulmaz |
| Sonuç | 200 `{ "order": { … } }`, `stage: "CLOSED"` | Aynı; `remainingWithdrawals` güncel |
| Tekrar gelirse | Kendi reddiyle kapanmışsa aynı 200; sayaç ikinci kez artmaz | Aynı |
| Hatalar | 409 `ORDER_NOT_OPEN`, 403 `NOT_ORDER_SELLER`, 404 | 409 `ORDER_NOT_OPEN` (satıcı o an onayladıysa da: alıcı artık T7 ile iptal eder), 403 `NOT_ORDER_BUYER`, 404 |

**Kodda netleşenler (T194; öneriyle kaydedildi — ⚠):**

- Süresi dolmuş ama henüz kapatılmamış siparişte istek siparişi **sürenin** nedeniyle kapatır ve 409 `ORDER_NOT_OPEN` döner; sayaç isteği yapanın sayılmaz.
- Saati durmuş siparişte ve pazar yeri kapalıyken iki uç da çalışır. Askıdaki hesap 403 `ACCOUNT_SUSPENDED`, kapatılmış hesap 401 alır.
- MK24, kapanan siparişte de `remainingWithdrawals` döner; yasak bu istekle başladıysa 0'dır. MK23'ün cevabında `listing` ilanın son hâlini taşır.
- Hesap satırı 30 saniyede alınamazsa ya da kilitlenme üç kez yinelenirse 503 `MARKET_BUSY` (5 saniye).

### 13.8 Yönetici Uçları (S32)

Okuma `VIEW_MARKET`, karar `MANAGE_MARKET` ister; aksi yazılıdır. Yönetici cevapları SteamID ve ham ad taşır, §13.3 bunlara uygulanmaz. Her karar denetim kaydına yazılır (06 §9.9).

| # | Uç | Ne döner / yapar |
|---|---|---|
| AD52 | `GET /admin/market/summary` | `isOpen`, `pendingListingReviews`, `pendingSellerReviews`, `pendingOrders` (onay bekleyen), `approvedOrders` (süren), `pendingPaymentTimingDecisions` (⚠ PARA; AD65'i bekleyen sipariş), `openCapacityAlerts`. Kapatma penceresindeki {n} ve {m} buradandır |
| AD53 | `GET /admin/market/listing-reviews` | `status` (`PENDING` varsayılan). Satır: `reviewId`, `listing`, `seller`, `price`, `steamPrice`, `deviationRatio`, `reasons[]` (`PRICE_ABOVE`, `PRICE_BELOW`, `DORMANT_ACCOUNT`, `PREVIOUSLY_REMOVED`), `previousRemovals[]` (gerekçe, tarih, yönetici), `waitingSeconds` |
| AD54 | `GET /admin/market/seller-reviews` | `status` (`PENDING`, `REJECTED` = "Onaylanmayanlar"). Satır: `reviewId`, `seller`, `p2pOrderCount`, `p2pAmount`, `marketOrderCount`, `marketAmount`, `thresholdCount`, `thresholdAmount`, `hiddenListingCount`, `closedOrderCount` |
| AD55 | `POST /admin/market/listing-reviews/:reviewId/approve` | `{ "expectedPrice": "50.00", "note": null }`. İlanın süren siparişi varsa ilan `RESERVED` kalır, onaylanan fiyat kaydedilir; sipariş bitince ilan olağan kuralla döner (05 §12.3.1) |
| AD56 | `POST /admin/market/listing-reviews/:reviewId/reject` | `{ "note": "…" }` — zorunlu, 10–500 karakter; satıcı görür. İlanın süren siparişi varsa sipariş sürer, ilan sipariş bitince listeye dönmez ve `REVIEW_REJECTED` ile kapanır. Cevapta `listingStatus` ve `activeOrderId` bulunur |
| AD57 | `POST /admin/market/seller-reviews/:reviewId/decide` | `{ "decision": "APPROVE" \| "REJECT", "note": "…" }`; `REJECT`'te not zorunlu. `REJECTED` inceleme sonradan `APPROVE` edilebilir, tersi olmaz |
| AD58 | `GET /admin/market/listings` | `q` (eşya, satıcı adı, SteamID, ilan no), `status`, `network`. Satırda `hiddenReasons`'ın tamamı, `expiresAt`, `activeOrderId` |
| AD59 | `POST /admin/market/listings/:listingId/remove` | `{ "note": "…" }` zorunlu. 200 `{ "status": "CLOSED" \| "RESERVED", "activeOrderId": "…" }`; süren sipariş iptal **olmaz** |
| AD60 | `GET /admin/market/orders` | `q` (sipariş no, taraf, eşya), `stage`, `network`, `dateFrom`, `dateTo`, `needsPaymentTimingDecision`. Satır: `orderId`, `number`, `itemName`, `seller`, `buyer`, `totalAmount`, `network`, `stage`, `closeReason`, `createdAt`, `needsPaymentTimingDecision` (sonucu `AWAITING_DECISION` olan ödemesi var). Bu alanı `true` olanlar her zaman en üsttedir, sonra yeni sipariş önce |
| AD61 | `GET /admin/market/orders/:orderId` | Taraflar, sabitlenen değerler (adresler ve takas bağlantısı dahil), gerçek `closeReason`, `restrictedParty`, `approvalAttempts[]` (`at`, `result`; 06 §9.3.4), işlem kaydı. `paymentDeadline` ve `payments[]`: gelen her ödeme (`blockchainTransactionId`, `txHash`, `amount`, `status`, `blockTime`, `outcome`, `timingDecision`, `refundedAmount`); `outcome = AWAITING_DECISION` olan AD65'i bekler |
| AD62 | `POST /admin/market/orders/:orderId/cancel` | Yetki `CANCEL_TRANSACTIONS`. `{ "reason": "…" }` zorunlu, 10–500 karakter; `CloseNote`'a yazılır, iki taraf da görür. Yalnız onay bekleyen sipariş |
| AD63 | `GET /admin/market/capacity` | Ağ başına: `queuedCount`, `queuedTotal`, `oldestQueuedAt`, `shareUsed`, `shareLimit`, `sharedCap`, `sharedRemaining`, `awaitingApprovalCount`, `awaitingApprovalTotal`, `unpaidOutTotal`, `queueCloseLimit`, `queueReopenLimit`, `isQueueClosed`, `refundShareUsed`, `refundShareLimit`, `providerQuotaRatio`, `tronOrderCap`, `tronOrderCount`, `stuckPayoutCount`, `pendingP2pTotal`, `pendingP2pAwaitingApprovalTotal`, `p2pPayoutsWaitingCount`, `p2pPayoutsWaitingTotal`, `p2pPayoutsWaitingOldestAt` (05 §12.10 "Tavanda bekleyen" tanımı: reddedilen satır ve arkasında kalanlar, sıcak cüzdandan çıkan P2P iadeleri dahil; `pendingP2pTotal`'ın içindedir; `…OldestAt` = bekleme yaşının başladığı an), `marketRefundsWaitingCount`, `marketRefundsWaitingTotal` (yer bekleyen pazar yeri iadeleri, 05 §12.10; `queuedCount` ve `queuedTotal` yalnız ödemedir; öneriyle kaydedildi — ⚠), `waitReason`. `waitReason` sıranın neden beklediğidir: `SHARE_FULL`, `SHARED_CAP_FULL`, `P2P_PENDING`, `P2P_AWAITING_APPROVAL` (yeri yalnız yönetici onayı bekleyen P2P ödemeleri tutuyor), `HELD_BY_STUCK_ROWS` (yeri gidemeyen satırlar tutuyor: sonucu belirsiz gönderim ya da ilerleyemeyen iade; 05 §12.10), `SIGNER_UNAVAILABLE` ya da `null`. `stuckPayoutCount` kesin gitmemiş `FAILED` ödemeleri sayar; onlar yer tutmaz. Okunamayan alan `null` döner; ekran "Okunamadı" yazar, 0 yazmaz |
| AD64 | `POST /admin/market/orders/:orderId/approve-payout` | **⚠ PARA.** Satıcı ödemesini, para siparişin adresinden çıkmadan **önce** onaylar (05 §12.10). Yetki `MANAGE_SETTINGS` (AD41 ile aynı). `{ "expectedAmount": "49.00" }` — yöneticinin listede gördüğü tutar. `PayoutApprovedAt`, `PayoutApprovedByAdminId`, `PayoutApprovedAmount` ve `OUTBOUND_TRANSFER_APPROVED` denetim kaydı aynı kayıtta yazılır. **Hiçbir şey göndermez:** ödeme sıraya girer, yer açılınca toplama yapılır, ödeme kaydı onaylı doğar ve son denetim yine çalışır. Cevap `{ "orderId", "network", "amount", "toAddress", "approvedAt", "approvedByAdminId" }` |
| AD65 | `POST /admin/market/orders/:orderId/payment-timing` | **⚠ PARA (öneriyle kaydedildi — ⚠).** Blok zamanı gelmemiş, ödeme süresinden sonra kaydedilmiş ve sonucu `AWAITING_DECISION` olan ödeme için yönetici kararı (05 §12.7). Yetki `CANCEL_TRANSACTIONS`. `{ "blockchainTransactionId": "…", "decision": "IN_TIME" \| "REFUND", "note": "…" }`; not zorunlu, en az 10 karakter (yöneticinin zincir gezgininde gördüğü zaman). `IN_TIME`: ödeme süresinde sayılır. `REFUND`: gecikmiş ödeme gibi iade edilir. Karar bir kez verilir; `MARKETPLACE_PAYMENT_TIMING_DECIDED` denetim kaydı düşer. Tek yöneticinin kararı yeter, ikinci onay yoktur (öneriyle kaydedildi — ⚠; 05 §12.13) |

| Uç | Tekrar gelen istek | Hatalar |
|---|---|---|
| AD55, AD56 | Aynı karar verilmişse 200 ve var olan karar | 409 `REVIEW_NOT_PENDING` (başkası karara bağladı, satıcı kaldırdı), 409 `REVIEW_PRICE_CHANGED`, 400 `VALIDATION_ERROR`, 404 `REVIEW_NOT_FOUND` |
| AD57 | Aynı | 409 `REVIEW_NOT_PENDING`, 400, 404 |
| AD59 | Kaldırılmış ilanda 200; ilk gerekçe korunur | 409 `LISTING_ALREADY_CLOSED` (başka nedenle), 400, 404 `LISTING_NOT_FOUND` |
| AD62 | İptal edilmişse 200 | 409 `ORDER_ALREADY_APPROVED` + `transactionId` (bundan sonra AD19), 409 `ORDER_NOT_OPEN`, 400, 404 |
| AD64 | Onaylanmışsa 200 ve var olan onay; ikinci denetim kaydı yazılmaz | 409 `PAYOUT_NOT_AWAITING_APPROVAL` (mutabakat bitmedi, onay gerekmiyor ya da ödeme kaydı oluşmuş — o zaman AD41), 409 `PAYOUT_AMOUNT_CHANGED` + yeni tutar, 409 `TRANSACTION_ON_HOLD` / `ACTIVE_DISPUTE` / `REFUND_STARTED` (T172t'nin kodları), 409 `DESTINATION_SANCTIONED`, 404 `ORDER_NOT_FOUND` |
| AD65 | Aynı karar 200; farklı karar 409 `PAYMENT_TIMING_ALREADY_DECIDED` | 409 `PAYMENT_TIMING_NOT_PENDING` (ödeme karar beklemiyor: sonuçlandı, ör. alıcının ikinci ödemesi kabul edildi ve bu ödeme iade edildi), 400, 404 |

**AD53–AD59, kodda (T192).** Bu paragraftaki seçimler öneriyle kaydedildi — ⚠:

- **Yetki:** yedi ucun hepsi `VIEW_MARKET` ister, kararlar ayrıca `MANAGE_MARKET`. Askıdaki yönetici, belirteci hâlâ yetki taşısa da 403 `ACCOUNT_SUSPENDED`; kapalı ya da silinmiş hesap 401. Pazar yeri kapalıyken hepsi çalışır (04 §8.13). Cevaplar `no-store`.
- **Gerekçe:** AD56, AD59 ve AD57'nin `REJECT`'i aynı kurala uyar: baştaki ve sondaki boşluk atılır, 10–500 karakter. Onayın notu isteğe bağlıdır, en çok 500; boşluksa yok sayılır. Onay notu ve AD57 gerekçesi satıcıya gitmez, denetim kaydında durur. AD56 ve AD59 gerekçesi gider; kararı verenin kim olduğu hiçbir zaman gitmez.
- **AD55 `expectedPrice`:** §13.5'teki fiyat yazımı. İncelenen fiyattan farklıysa 409 `REVIEW_PRICE_CHANGED` + `details.price`; aynı karar tekrar gelse de bakılır. `details.price` karşılaştırılan, yani incelenen fiyattır; satıcı onaydan sonra fiyatı değiştirdiyse ilanın bugünkü fiyatı değildir.
- **Karar cevabı:** AD55 ve AD56 `reviewId`, `status`, `decidedAt`, `decidedByAdminId`, `note`, `listingId`, `listingStatus`, `activeOrderId`; AD57 ilk beşi. Tekrarda ilk kararı verenin bilgisi döner. İlan incelemesinin numarası AD57'de, satıcınınki AD55 ve AD56'da 404'tür.
- **Yoğunluk:** satıcının hesap satırı ya da ondan önce okunan bir satır beklenen sürede alınamazsa 503 `MARKET_BUSY` + `Retry-After`; hiçbir şey yazılmamıştır.
- **Listeler:** `{ items, totalCount, page, pageSize }`; bekleyenlerde en uzun bekleyen önce, sonuçlananlarda son karar önce, AD58'de yeni ilan önce; aynı andaki satırların sırası numarayla sabittir. Bilinmeyen `status` ya da `network` 400. `status` bütün inceleme durumlarını kabul eder. `seller`: `userId`, `steamId`, `displayName`, `avatarUrl`.
- **AD53:** `listing`: `listingId`, `itemName`, `imageUrl`, `wear`, `status`, `activeOrderId`. `deviationRatio` = (fiyat − Steam) / Steam, dört ondalık. `previousRemovals[]`: `listingId`, `note`, `removedAt`, `adminId`, `adminName`. Ek alanlar: `status`, `decidedAt`, `note`.
- **AD54:** iki kanalın ayrımı saklanmaz; incelemenin açıldığı ana göre yeniden sayılır, eşikler bugünkü ayardır. Ek alanlar: `status`, `openedAt`, `decidedAt`, `note`.
- **AD58:** `q` en çok 100 karakter; SteamID ve ilan no tam yazılır; arama metni loga yazılmaz. `hiddenReasons` yalnız `ACTIVE` ilanda doludur ve kod listesidir (§13.6). İki kod yalnız buradadır: `EXPIRED` (süresi doldu, iş henüz kapatmadı) ve `ITEM_IN_OTHER_SALE` (eşya başka açık işlemde ya da siparişte). Ek alanlar: `closeReason`, `pendingCloseReason`, `networks`, `publishedAt`.

**Ayarlar:** S17'nin "Pazar yeri" grubu bugünkü AD8 ve AD9'dur; kategori `marketplace`. AD9'a pazar yeri anahtarlarında eklenen davranış:

- Ön koşulu sağlanmayan açma 422 `SETTING_PRECONDITION_NOT_MET` + `details.missing` (`NO_OPEN_NETWORK`, `STEAM_PRICE_DISABLED`, `TRON_ORDER_CAP_ZERO`). 05 §12.13'teki elle doğrulanan ön koşullar burada denetlenmez; istemci onay penceresinde listeler.
- `marketplace.enabled = false`: önce ayar kaydedilir, sonra onay bekleyen siparişler tek tek, her biri kendi veritabanı işleminde kapatılır (05 §12.13); cevap `closedOrderCount` taşır. Yarıda kalırsa geride kalan sipariş onaylanamaz ve 30 saniye içinde kendiliğinden kapanır. Tekrarı etkisizdir.

**Yetkiler:** `VIEW_MARKET` "Pazar yerini görüntüle", `MANAGE_MARKET` "Pazar yerini yönet". **Geldi (T182)** — §9, §9.11, 04 §8.8.

### 13.9 Var Olan Uçlara Etkisi

P2P isteği ve cevabı aşağıdakiler dışında değişmez.

| Uç | Değişiklik |
|---|---|
| **T2** `POST /transactions` | Yeni ret: **422 `ITEM_HAS_MARKET_ORDER`** + `details.orderId` — eşyanın satıcı onayı bekleyen siparişi var. Metin 04 §7.17. Onaylanmış siparişteki eşya bugünkü `ITEM_ALREADY_LISTED`'ı alır, çünkü artık açık bir işlemdir; istemci iki kodda da siparişe bağlantı verir. Satıştaki eşyada hata yoktur: ilan aynı işlemde kapanır, cevap `closedListingId` taşır. Sunucu tarafı T184 ile yapıldı; ekran metni T212 |
| **T1**, **U2** | Yalnız P2P işlemleri; puan ve başarı oranı iki kanalı sayar. **Yapıldı (T181)** |
| **T5** `GET /transactions/:id` | Pazar yeri işleminde: yalnız taraflar, başkasına ve girişsize 404 (herkese açık kısa biçim **yoktur**). Cevap `channel: "MARKETPLACE"` ve `marketOrder: { "number", "stage" }` ekler. `stage = AWAITING_FINALITY` iken `payment.address`, `payment.amount` ve QR verisi `null` döner; iptal `availableActions`'ta yoktur. P2P işleminde `channel: "P2P"` ve yalnız satıcıya `sellerPayoutQueued`: ödemesi 05 §12.10 "Tavanda bekleyen" tanımına giriyorsa `true`; tavanda bekleyenin arkasında kalan ödemede de `true`'dur, itiraz ya da dondurma sürerken `false` (02 §24.1 istisna 14; alan öneriyle kaydedildi — ⚠). Alıcıya ve taraf olmayana dönmez. Pazar yeri siparişinde bu bilgi MK21 `payoutState`'tir |
| **T5a**, **T6**, **T6a** | Pazar yeri işleminde 404 / 409: davet bağlantısı yoktur, kabul ve hazırlık adımları geçilmiştir |
| **T7** `POST …/cancel` | Pazar yeri işleminde ödeme süresi dolduktan sonra iki tarafa da 422 `PAYMENT_FINALITY_PENDING` |
| **U4**, **U17** | Değişmez; S28 bunları çağırır |
| **U3** | Cevaba `marketListingsAffected`: bekleme süresi yüzünden o ağda satılamayacak ilan sayısı. Değişiklikten **önceki** uyarının kaynağı MK13'tür. **Yapıldı (T191):** yalnız satıcı adresinde; pazar yeri kapalıysa, kullanıcının açık ilanı yoksa ya da sayı okunamadıysa ya da 2 saniyede gelmediyse alan **hiç yazılmaz** (adres kaydının cevabı sayıyı beklemez), cevap eskisiyle bayt bayt aynıdır. Açık ilanı olup o ağda bekleyeni yoksa 0 (öneriyle kaydedildi — ⚠) |
| **U5** | Yalnız istek sınırı (§13.1). `sellerId` dönmez |
| **U13**, **U14** | Onay bekleyen sipariş aktif işlem sayılır: `HAS_ACTIVE_TRANSACTIONS` (T184 ile yapıldı). U14'ün uyarı bilgisine açık ilan sayısı eklenir (T212: uyarı bugün yalnız ekrandadır, uçta alanı yoktur) |
| **N1** | 06 §9.8'deki 15 tür. Yeni `targetType`: `market-order` (S29; `targetId` = `orderId`), `market-listing` (S30 ilanlar), `market-selling` (S30 durum kutusu), `market-admin` (S32); son üçünde `targetId` `null`'dır (öneriyle kaydedildi — ⚠). T183 ile yapıldı (§8.1). Onaydan önceki bildirimde karşı tarafa ait ad yoktur |
| **AD1** | `summaryCards.pendingMarketReviews` |
| **AD6**, **AD7** | `channel` alanı, AD6'da `channel` süzgeci. AD7'de sipariş no, süreler, `payoutState` |
| **AD16** | `market` bölümü: ilan sayıları, siparişler, satış yasağı olayları, alıcı sınırları ve yasakları, ölçüler |
| **AD23** | Yan etki: onay bekleyen siparişlere ve pazar yeri işlemlerine sabitlenmiş adresler de taranır (05 §12.6). Yapıldı (T177, T194; §9.24) |
| **AD19** | Pazar yeri işleminde iade, işlemin toplamından değil gelen ve iade edilmemiş paradan hesaplanır; her ödeme satırı ayrı iade edilir, tutma sırasında gelen ve zamanı bilinmeyen ödeme dahil (05 §12.7). P2P işleminde bugünkü gibi |
| **AD38** | S22 için ağ başına `marketPayoutsPendingTotal` (sırada ve yönetici onayında). Sırada bekleyenin ödeme kaydı oluşmadığı için AD40'ta görünmez; onay bekleyen AD40'ın `marketPayouts` dizisindedir. Ayrıca ortak tavanda bekleyen P2P ödemeleri: `p2pPayoutsWaitingCount`, `p2pPayoutsWaitingTotal`, `p2pPayoutsWaitingOldestAt` (AD63 ile aynı kaynak: 05 §12.10 "Tavanda bekleyen", sıcak cüzdandan çıkan P2P iadeleri dahil; pazar yeri kapalıyken de döner) |
| **AD40** | Yeni dizi `marketPayouts[]`: yönetici onayı bekleyen pazar yeri ödemeleri — `orderId`, `number`, `network`, `amount`, `toAddress`, `eligibleAt`, `blockReason`. Sıra `eligibleAt`, en çok 200. Onayı AD64'tür. Var olan `rows[]` ve AD41 aynı kalır (pazar yeri iadeleri `rows[]` içindedir); AD41 engelli satırda bugünkü gibi engel nedenini 409 kodu olarak döner, aşağıdaki yeni neden de bu kodlara eklenir. `blockReason`'a yeni değer `DESTINATION_SANCTIONED` (`rows[]` için yapıldı: T177, §9.35): hedef adres yaptırım listesinde. Bu nedenle bekleyen satır onaylı olsa da listede kalır ve onaylanamaz; adres listeden çıkınca kendiliğinden gider |
| **AD43–AD51** | "Bakılması gerekenler"deki `PAYOUT_AWAITING_APPROVAL`, `marketPayouts` dizisini de sayar; engelli satır sayılmaz |
| **P4** | Pazar yeri sayfaları ve düğmeleri kataloğa eklenir; adres süzgeçsiz, arama metinsiz yazılır |

**Tasarım notu:** 02 §24.2 "süren siparişi olan eşya için P2P işlemi reddedilir" der. Onay bekleyen siparişle onaylanmış siparişin iki ayrı kod alması yalnız teknik kaynağı gösterir (sipariş kaydı ya da açık işlem); kullanıcı ikisinde de 04 §7.17'nin metnini görür.

### 13.10 Canlı Mesajlar (`market-order` odası)

Bugünkü `/hubs/transactions` (RT1) üstünde; ayrı bağlantı açılmaz.

| İstemci → sunucu | Kural |
|---|---|
| `JoinMarketOrder(orderId)` | Yalnız siparişin iki tarafı ve `VIEW_MARKET` yetkisi olan yönetici. Başkasına `HubException` `ORDER_NOT_FOUND`; oturumsuza `AUTH_INVALID` |
| `LeaveMarketOrder(orderId)` | — |

| Sunucu → istemci | İçerik | Ne zaman |
|---|---|---|
| `MarketOrderChanged` | `{ "orderId", "stage", "remainingSeconds", "isFrozen", "isExtended", "closingCode" }` | Evre, dondurma ya da kesinleşme payının uzaması değişince |

- `closingCode`, §13.7 tablosundaki **role göre** koddur. Bu yüzden oda rol başına ikiye ayrılır (`market-order:{id}:buyer`, `:seller`); bağlantı kendi rolününkine konur. Yönetici gerçek nedeni AD61'den okur.
- Mesajda ad, adres, tutar, SteamID, `detail` ve `note` yoktur. İstemci mesajı alınca MK21'i okur.
- `stage` `AWAITING_PAYMENT` olunca istemci `JoinTransaction(orderId)` ile bugünkü odaya geçer. `AWAITING_FINALITY`'ye geçiş `MarketOrderChanged` ile o odaya da gönderilir.
- Mesaj kaçarsa zarar yoktur: sayfa açıkken 30 saniyede bir ve bağlantı dönünce MK21 yeniden okunur (öneriyle kaydedildi — ⚠).
- Liste, ürün ve satıcı sayfalarında canlı mesaj yoktur.

### 13.11 İzlenebilirlik

**Ekran → uç:**

| Ekran | Okuma | Yazma |
|---|---|---|
| S24 | MK1, MK2 | — |
| S25 | MK1, MK3 | — |
| S26 | MK1, MK4 | — |
| S27 | MK1, MK6, MK7, MK14 (sonuç denetimi) | MK8 |
| S28 | MK1, MK5, U1 | MK19, U4, U17 |
| S29 | MK21, T5, RT1 | MK22, MK23, MK24, MK18, T6b, T6c, T7–T11 |
| S08 (adres uyarısı), menüler (kapalıyken) | MK13 | — |
| S30 | MK7, MK13–MK16 | MK9–MK12, MK17, MK18 |
| S31 | MK20 | — |
| S32 | AD52–AD54, AD58, AD60, AD61, AD63 | AD55–AD57, AD59, AD62, AD65, AD19 |
| S22 | AD38, AD40 (`marketPayouts`) | AD64 |
| S17 "Pazar yeri" | AD8, AD52, AD63 (kuyruk sınırının yanındaki güncel pay hesabı) | AD9 |

**Akış → uç:**

| Akış (03) | Uç |
|---|---|
| 03 §13.1 Gezme | MK1–MK4 |
| 03 §13.2 Satışa koyma | MK6–MK8 |
| 03 §13.3 Fiyat değiştirme | MK7, MK9 |
| 03 §13.4 Uzatma, kaldırma, yeniden açma, "Satıştayım" | MK10–MK12, MK17 |
| 03 §13.5 Satın alma | MK5, MK19 |
| 03 §13.6, 03 §13.8–§13.11 Onay, ret, engeller | MK22, MK23, MK21 |
| 03 §13.7 Cevapsızlık | MK18 |
| 03 §13.12 Vazgeçme, ödememe | MK24, T7 |
| 03 §13.13, 03 §13.14 İptal, kesinleşme payı | T5, T7, AD65 |
| 03 §13.15, 03 §13.16 Gizlenme, yasaklar | MK13, MK14, MK20 |
| 03 §13.17 Yönetici | AD52–AD65, AD9 |
| 03 §13.18 Ödeme sırası | MK16, MK21, AD40, AD63, AD64 |
| 03 §13.19 P2P ile kesişme | T2, U13, U14 |

**02 §24 → bölüm:** 02 §24.1 → §13.9 · 02 §24.2 → §13.5, §13.6 · 02 §24.3 → §13.2–§13.4 · 02 §24.4 → §13.7 · 02 §24.6 → §13.5, §13.7 kodları · 02 §24.7 → §13.1 (okuma sınırları), §13.6 MK16, AD63, AD64 · 02 §24.8 → §13.8, N1.

---

*Skinora — API Design v4.13*
