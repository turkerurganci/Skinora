# Skinora — UI Specifications

**Versiyon: v4.24** | **Bağımlılıklar:** `02_PRODUCT_REQUIREMENTS.md`, `03_USER_FLOWS.md`, `10_MVP_SCOPE.md` | **Son güncelleme:** 2026-12-27 — T172s: S23 İzleme ekranı, `VIEW_MONITORING` yetkisi, S20 ve S16'ya izleme bağlantıları. · Değişiklik geçmişi: [DOC_CHANGELOG.md](DOC_CHANGELOG.md#04_ui_specsmd)

---

## İçindekiler

1. [Genel Bakış](#1-genel-bakış)
2. [Ekran Envanteri](#2-ekran-envanteri)
3. [Traceability Matrix](#3-traceability-matrix)
4. [Ekran Navigasyon Haritası](#4-ekran-navigasyon-haritası)
5. [Ortak Bileşen Kütüphanesi](#5-ortak-bileşen-kütüphanesi)
6. [Genel Ekranlar](#6-genel-ekranlar)
7. [Kullanıcı Ekranları](#7-kullanıcı-ekranları)
8. [Admin Ekranları](#8-admin-ekranları)
9. [Responsive Tasarım Notları](#9-responsive-tasarım-notları)
10. [Lokalizasyon Notları](#10-lokalizasyon-notları)
11. [Tasarım Dili (T172i)](#11-tasarım-dili-t172i)

---

## 1. Genel Bakış

Bu doküman, Skinora platformunun ekran bazında kullanıcı arayüzü tanımlarını içerir. Her ekranın bilgi hiyerarşisini, kullanıcı aksiyonlarını, state varyantlarını ve ekranlar arası geçişleri tanımlar.

**Tasarım seviyesi:** Wireframe düzeyinde bilgi mimarisi ve etkileşim tanımı. Pixel-perfect görsel tasarım bu dokümanın kapsamı dışındadır.

**Platform:** Web-first, mobil uyumlu (responsive). MVP'de mobil uygulama yok.

**Dil desteği:** İngilizce, Çince, İspanyolca, Türkçe.

---

## 2. Ekran Envanteri

### 2.1 Özet

| Kategori | Ekran Sayısı | Oran |
|----------|-------------|------|
| Genel (public + auth + erişim kontrolü) | 7 | %30 |
| Kullanıcı | 7 | %30 |
| Admin | 9 | %40 |
| **Toplam** | **23** | **%100** |

### 2.2 Ekran Listesi

| # | Ekran | Kategori | URL Pattern |
|---|-------|----------|-------------|
| S01 | Landing Page | Genel | `/` |
| S02 | Steam Login (+ ToS modal) | Genel | `/auth/steam`, `/auth/callback` |
| S03 | Mobile Authenticator Uyarısı | Genel | `/auth/authenticator-required` |
| S03a | Erişim Engeli (Geo-Block) | Genel | `/access-denied/geo` |
| S03b | Yaş Gate | Genel | `/access-denied/age` |
| S03c | Sanctions Uyarı | Genel | `/access-denied/sanctions` |
| S03d | Hesap Askıya Alındı | Genel | `/account-suspended` |
| S05 | Dashboard | Kullanıcı | `/dashboard` |
| S06 | İşlem Oluşturma | Kullanıcı | `/transactions/new` |
| S07 | İşlem Detay | Kullanıcı | `/transactions/:id`, `/invite/:token` (public invite) |
| S08 | Profil (Kendi) | Kullanıcı | `/profile` |
| S09 | Profil (Başkası — Public) | Kullanıcı | `/users/:steamId` |
| S10 | Hesap Ayarları | Kullanıcı | `/settings` |
| S11 | Bildirimler | Kullanıcı | `/notifications` |
| S12 | Admin Dashboard | Admin | `/admin/dashboard` |
| S13 | Flag Kuyruğu | Admin | `/admin/flags` |
| S14 | Flag Detay / İnceleme | Admin | `/admin/flags/:id` |
| S15 | İşlem Listesi & Arama | Admin | `/admin/transactions` |
| S16 | İşlem Detay (Admin) | Admin | `/admin/transactions/:id` |
| S17 | Parametre Yönetimi | Admin | `/admin/settings` |
| ~~S18~~ | ~~Platform Steam Hesapları~~ | — | **v3.0'da kaldırıldı** — platform Steam hesabı işletmez (02 §15) |
| S19 | Rol & Yetki Yönetimi | Admin | `/admin/roles` |
| S20 | Kullanıcı Detay (Admin) | Admin | `/admin/users/:steamId` |
| S21 | Audit Log | Admin | `/admin/audit-logs` |
| S22 | Cüzdanlar | Admin | `/admin/wallets` |
| S23 | İzleme | Admin | `/admin/monitoring` |

> **Not:** S04 numarası atlanmıştır. ToS kabul adımı S02 içinde modal olarak yer alır (ayrı ekran gerektirmez).

---

## 3. Traceability Matrix

### 3.1 İleri İzlenebilirlik: Akışlar → Ekranlar

#### Satıcı Akışları (03 §2)

| Akış | Adım | Açıklama | Ekran |
|------|------|----------|-------|
| 2.1 | 1-2 | Platforma gelir, "Steam ile Giriş" tıklar | S01 → S02 |
| 2.1 | 3-5 | Steam auth + callback | S02 (harici redirect) |
| 2.1 | 6 | Mobile Authenticator kontrolü | S03 (işlem blocker — navigasyon serbest, işlem başlatma engeli) |
| 2.1 | 7 | Hesap oluşturma + ToS kabul | S02 (ToS modal) |
| 2.1 | 8 | Dashboard'a yönlendirilir | S05 |
| 2.2 | 1 | "Yeni İşlem Başlat" | S05 → S06 |
| 2.2 | 2-4 | Limit/cooldown kontrolleri | S06 (error state'ler) |
| 2.2 | 5-8 | Envanter okuma, item seçimi, tradeable kontrolü | S06 (item picker) |
| 2.2 | 9-12 | Stablecoin, fiyat, timeout | S06 (işlem detayları) |
| 2.2 | 13 | Alıcı belirleme (cüzdan adresi v3.1'de bu adımdan kalktı — profilden okunur) | S06 (alıcı) |
| 2.2 | 15-16 | Özet ve onay | S06 (review step) |
| 2.2 | 17-20 | Oluşturma, bildirim, bekleme | S07 (seller, CREATED) |
| 2.3 | 1-8 | Satıcı hazırlık onayı (adım 3) | S07 (seller, ACCEPTED → SELLER_CONFIRMED) |
| 2.4 | 1-7 | Satıcıya ödeme (mutabakat penceresi dahil) | S07 (seller, ITEM_DELIVERED → COMPLETED) |
| 2.5 | 1-9 | Satıcı iptal akışı | S07 (cancel modal) |

#### Alıcı Akışları (03 §3)

| Akış | Adım | Açıklama | Ekran |
|------|------|----------|-------|
| 3.1 | 1 | Davet linkine tıklar | S07 (public varyant) |
| 3.1 | 2-5 | Login + hesap oluşturma | S02 → S07 |
| 3.1 | 6 | İşlem detay sayfasına yönlendirilir | S07 (buyer, CREATED) |
| 3.2 | 1-8 | İşlemi kabul etme (iade adresi dahil) | S07 (buyer, CREATED → ACCEPTED) |
| 3.3 | 1-7 | Alıcı iptal akışı | S07 (cancel modal) |
| 3.4 | 1-8 | Ödeme gönderme | S07 (buyer, SELLER_CONFIRMED) |
| 3.5 | 1-10 | Item teslimi ve doğrulanması | S07 (buyer, PAYMENT_RECEIVED → ITEM_DELIVERED → COMPLETED) |

#### Timeout Akışları (03 §4)

| Akış | Açıklama | Ekran |
|------|----------|-------|
| 4.1 | Alıcı kabul timeout'u | S07 (countdown + CANCELLED_TIMEOUT) |
| 4.2 | Satıcı hazırlık onayı timeout'u | S07 (countdown + CANCELLED_TIMEOUT) |
| 4.3 | Ödeme timeout'u | S07 (countdown + CANCELLED_TIMEOUT + iade) |
| 4.4 | Satıcı teslimat timeout'u | S07 (countdown + CANCELLED_TIMEOUT + alıcıya ödeme iadesi) |
| 4.5 | Timeout yaklaşıyor uyarısı | S07 (uyarı banner) + S11 (bildirim) |

#### Ödeme Edge Case Akışları (03 §5)

| Akış | Açıklama | Ekran |
|------|----------|-------|
| 5.1 | Eksik tutar | S07 (ödeme error state) |
| 5.2 | Fazla tutar | S07 (fazla iade bilgisi) |
| 5.3 | Yanlış token | S07 (ödeme error state) |
| 5.4 | Gecikmeli ödeme | S07 (CANCELLED state + iade bildirimi) |

#### Dispute Akışları (03 §6)

| Akış | Açıklama | Ekran |
|------|----------|-------|
| 6.1-6.3 | Ödeme / teslim / yanlış item itirazı | S07 (dispute form + sonuç) |
| 6.4 | Admin eskalasyonu | S07 → S13/S14 |

#### Fraud / Flag Akışları (03 §7)

| Akış | Açıklama | Ekran |
|------|----------|-------|
| 7.1-7.3 | Flag'leme (fiyat sapma, hacim, davranış) | S07 (FLAGGED state) + S13/S14 (admin) |
| 7.4 | Çoklu hesap tespiti | S13/S14 (admin) |

#### Admin Akışları (03 §8)

| Akış | Adım | Açıklama | Ekran |
|------|------|----------|-------|
| 8.1 | 1-3 | Admin giriş, dashboard | S12 |
| 8.2 | 1-4 | Flag inceleme | S13, S14 |
| 8.3 | 1-3 | İşlem listesi ve detay | S15, S16 |
| 8.4 | 1-4 | Parametre yönetimi | S17 |
| 8.6 | 1-4 | Rol ve yetki yönetimi | S19 |

#### Profil, Hesap ve Diğer Akışlar (03 §9-12)

| Akış | Açıklama | Ekran |
|------|----------|-------|
| 9.1-9.2 | Cüzdan adresi tanımlama / değişikliği | S08 |
| 9.3 | Profil görüntüleme (kendi / başkası) | S08, S09 |
| 10.1-10.2 | Hesap deaktif / silme | S10 |
| 11.1-11.2 | Downtime / bakım | Global banner bileşeni |
| 12.1-12.3 | Bildirimler | S11 |

### 3.2 İleri İzlenebilirlik: Gereksinimler → Ekranlar

| Gereksinim (02) | Ref | Ekran(lar) |
|-----------------|-----|------------|
| Temel işlem akışı | §2 | S06, S07 |
| Timeout yapısı | §3 | S07 (countdown), S17 (config) |
| Ödeme altyapısı + edge case | §4 | S06 (seçim), S07 (ödeme bölümü) |
| Komisyon | §5 | S06, S07 (gösterim), S17 (config) |
| Alıcı belirleme | §6 | S06 (input), S17 (yöntem 2 toggle) |
| İptal kuralları | §7 | S07 (iptal modal) |
| İşlem limitleri | §8 | S06 (validation), S17 (config) |
| Item yönetimi | §9 | S06 (envanter + seçim), S07 (teslimat doğrulama — §9.2), S17 (envanter kanıtı toggle'ı) |
| Dispute | §10 | S07 (dispute flow) |
| Kullanıcı kimlik / giriş | §11 | S01, S02, S03 |
| Cüzdan güvenliği | §12 | S07 (alıcı iade adresi), S08, S06 |
| İtibar skoru | §13 | S08, S09, S07 |
| Fraud / abuse | §14 | S07 (FLAGGED), S13, S14, S17 |
| Admin paneli | §16 | S12–S17, S19–S21, S23 |
| Kullanıcı dashboard | §17 | S05 |
| Bildirimler | §18 | S11, S10 (tercihler) |
| Hesap yönetimi | §19 | S10 |
| Platform sorumluluğu | §20 | S01 (landing), S02 (ToS modal) |
| Erişim / dil desteği | §21 | Tüm ekranlar (responsive + i18n) |
| Kullanıcı sözleşmesi | §22 | S02 (ToS modal) |
| Downtime yönetimi | §23 | Global banner bileşeni |

### 3.3 Geri İzlenebilirlik: Ekranlar → Kaynaklar

| Ekran | Akışlar (03) | Gereksinimler (02) |
|-------|--------------|--------------------|
| S01 | 2.1/1-2 | §11, §20, §21 |
| S02 | 2.1/2-7, 3.1/2-5 | §11, §22 |
| S03 | 2.1/6 | §11 |
| S03a | 11a.1 (geo-block) | §21.1 (yasaklı bölgeler, geo-block) |
| S03b | 11a.2 (yaş gate) | §21.1 (yaş kısıtı) |
| S03c | 11a.3 (sanctions) | §21.1 (sanctions screening) |
| S03d | S14 hesap flag → Askıya Al kararı | §14.0 (hesap flag'i), §16.2 (flag'lenmiş hesap yönetimi) |
| S05 | 2.1/8, 2.2/1 | §17 |
| S06 | 2.2/2-16 | §2, §4, §5, §6, §8, §9, §12 |
| S07 | 2.2/17-20, 2.3-2.5, 3.2-3.5, 4.x, 5.x, 6.x, 7.x | §2-§5, §7, §10, §12.2, §13, §14 |
| S08 | 9.1-9.3 | §12, §13 |
| S09 | 9.3 | §13 |
| S10 | 10.1-10.2 | §18.1, §19 |
| S11 | 12.1-12.3 | §18 |
| S12 | 8.1 | §16 |
| S13 | 8.2/1-2, 7.x | §14, §16 |
| S14 | 8.2/3-4 | §14, §16 |
| S15 | 8.3/1-2 | §16 |
| S16 | 8.3/3 | §16 |
| S17 | 8.4 | §3, §4.6, §5, §6.2, §8, §14, §16.2 |
| ~~S18~~ | — | **v3.0'da kaldırıldı** — kaynak akış (03 §8.5) ve gereksinim (02 §15) da kaldırıldı (§2.2, §8.7) |
| S19 | 8.6 | §16.1 |
| S20 | — (GAP-6'dan türetildi) | §16 (implied) |
| S21 | — | §16.2 (audit log görüntüleme) |
| S23 | — (T172s'ten türetildi) | §16 (platform durumunun izlenmesi) |

---

## 4. Ekran Navigasyon Haritası

### 4.1 Genel Akış

```
[Dış dünya]
    │
    ├─── Direkt ziyaret ──→ S01 Landing ──→ S02 Steam Login
    │                                              │
    ├─── Davet linki ────→ S07 Public ────→ S02 ───┤  (kaynak: davet/direkt)
    │                      varyant                  │
    │                                               ▼
    │                                    ┌─ 0. Auth başarısız → Hata
    │                                    ├─ 1. Geo-block? → S03a
    │                                    ├─ 2. Sanctions? → S03c (+ auto-hold)
    │                                    ├─ 3. Askıya alınmış? → S03d
    │                                    └─ Geçti ↓
    │                                         İlk giriş?
    │                                          ├─ Evet → 18+ beyan + ToS modal
    │                                          │          ├─ Yaş gate başarısız → S03b
    │                                          │          └─ Geçti → MA kontrolü
    │                                          └─ Hayır → MA kontrolü
    │                                                        │
    │                                                   MA aktif?
    │                                                    ├─ Hayır → S03
    │                                                    └─ Evet ─→ Kaynak davet?
    │                                                                ├─ Evet → S07
    │                                                                └─ Hayır → S05
    │
    └─── Admin giriş ───→ S02 ──→ S12 Admin Dashboard
```

> MA = Mobile Authenticator. Pipeline sırası S02 §Callback ile birebir hizalıdır.

### 4.2 Kullanıcı Navigasyonu

```
S05 Dashboard
 ├── "Yeni İşlem Başlat" ──→ S06 İşlem Oluşturma ──→ S07 İşlem Detay
 ├── İşlem satırı tıkla ───→ S07 İşlem Detay
 ├── Bildirim ikonu ────────→ S11 Bildirimler
 ├── Profil ikonu ──────────→ S08 Profil (Kendi)
 ├── Ayarlar ───────────────→ S10 Hesap Ayarları
 └── Yönetici paneli ───────→ S12 Admin Dashboard (yalnız admin rolünde, T172m)

S07 İşlem Detay
 ├── Satıcı/alıcı avatarı tıkla ──→ S09 Profil (Public)
 ├── İtiraz Et ────────────────────→ S07 (dispute form, inline)
 ├── Admin'e İlet ─────────────────→ S07 (eskalasyon formu, inline)
 └── İşlemi İptal Et ─────────────→ S07 (iptal modal)

S08 Profil (Kendi)
 └── Ayarlar linki ──→ S10

S11 Bildirimler
 └── Bildirim tıkla ──→ S07 (ilgili işlem)
```

> **Yönetici paneli bağlantısı (T172m, backlog `FE-AdminPanelLinkInMainHeader`):** Kullanıcı arayüzünün üst çubuğunda (masaüstü gezinme satırı ve mobil kullanıcı menüsü) "Yönetici paneli" bağlantısı `/{locale}/admin/dashboard`'a gider. Kural AdminGuard'ınkiyle aynıdır: `isAdminRole(me.role)`. Admin olmayan ve giriş yapmamış kullanıcıda bağlantı DOM'da hiç yoktur (gizlenmiş değil, çizilmemiş). Bağlantı erişim vermez; panel sayfaları ve API yetkileri değişmedi.

### 4.3 Admin Navigasyonu

```
S12 Admin Dashboard
 ├── İzleme ───────────────→ S23 İzleme
 ├── Flag sayısı kartı ────→ S13 Flag Kuyruğu
 ├── İşlem sayısı kartı ──→ S15 İşlem Listesi
 ├── Ayarlar ──────────────→ S17 Parametre Yönetimi
 ├── Roller ───────────────→ S19 Rol & Yetki
 ├── Cüzdanlar ────────────→ S22 Cüzdanlar
 └── Audit Log ────────────→ S21 Audit Log

S13 Flag Kuyruğu
 └── Flag satırı tıkla ──→ S14 Flag Detay

S14 Flag Detay
 ├── Kullanıcı adı tıkla ──→ S20 Kullanıcı Detay
 └── İşlem ID tıkla ───────→ S16 İşlem Detay (Admin)

S15 İşlem Listesi
 └── İşlem satırı tıkla ──→ S16 İşlem Detay (Admin)

S16 İşlem Detay (Admin)
 ├── Kullanıcı adı tıkla ──→ S20 Kullanıcı Detay
 └── İlgili ziyaretler ────→ S23 İzleme (bu işlem)

S20 Kullanıcı Detay
 ├── İşlem satırı tıkla ──→ S16 İşlem Detay (Admin)
 └── Giriş / ziyaret ──────→ S23 İzleme (bu kullanıcı)

S23 İzleme
 ├── Dikkat satırı ────────→ S13, S15, S22 veya itiraz kuyruğu
 ├── Kullanıcı adı ────────→ S20 Kullanıcı Detay
 └── İşlem ────────────────→ S16 İşlem Detay (Admin)
```

---

## 5. Ortak Bileşen Kütüphanesi

Bu bölüm, birden fazla ekranda tekrar eden UI pattern'lerini tanımlar. Her ekran tanımında bu bileşenlere referans verilir.

### C01 — Status Badge

İşlem durumunu gösteren renk kodlu etiket.

| Durum | Etiket Metni | Renk Tonu |
|-------|-------------|-----------|
| CREATED | Oluşturuldu | Mavi |
| ACCEPTED | Satıcı Onayı Bekleniyor | Mavi |
| SELLER_CONFIRMED | Ödeme Bekleniyor | Sarı |
| PAYMENT_RECEIVED | Teslimat Bekleniyor | Sarı |
| ITEM_DELIVERED | Teslim Edildi — Ödeme Bekleniyor | Yeşil (açık) |
| COMPLETED | Tamamlandı | Yeşil |
| CANCELLED_TIMEOUT | Zaman Aşımı | Kırmızı |
| CANCELLED_SELLER | Satıcı İptal | Kırmızı |
| CANCELLED_BUYER | Alıcı İptal | Kırmızı |
| CANCELLED_ADMIN | Admin İptal | Turuncu-Kırmızı |
| REFUNDED | İade Edildi | Kırmızı |
| FLAGGED | İnceleniyor | Turuncu |
| EMERGENCY_HOLD | Donduruldu | Kırmızı-Turuncu |

> **v3.0 (P2P):** `TRADE_OFFER_SENT_TO_SELLER` → `SELLER_CONFIRMED`; `ITEM_ESCROWED` ve `TRADE_OFFER_SENT_TO_BUYER` kaldırıldı. `PAYMENT_RECEIVED`'ın etiketi "Ödeme Alındı"dan **"Teslimat Bekleniyor"a** değişti — bu durumda beklenen aksiyon artık platformun teslimatı değil, **satıcının item'ı göndermesidir** (02 §2.2). `REFUNDED` daha önce bu tabloda eksikti.

> **Not (EMERGENCY_HOLD overlay):** `EMERGENCY_HOLD` bir `TransactionStatus` enum değeri **değildir** — işlemin gerçek `status`'ünün üzerine binen `IsOnHold` freeze flag'inin overlay/efektif-durum rozetidir. `FLAGGED` ise **kanonik bir `TransactionStatus` değeridir** (06 §2.1; fraud tespitinde oluşturmada atanır — `TransactionStatus.cs`, 07 §9.6 `statusGroup`), yalnızca aktif fraud-flag/inceleme rozeti olarak da görünür. Kanonik statü kümesi için 06 §2 `TransactionStatus` geçerlidir.

**Lokalizasyon notu:** Etiket metinleri 4 dilde farklı uzunluklarda olabilir. Badge genişliği metin uzunluğuna göre esnemelidir.

### C02 — Countdown Timer

Timeout geri sayım göstergesi. Birden fazla ekranda (S07) farklı timeout'lar için kullanılır.

**Görünüm:**
- Kalan süre: `2s 14dk` veya `00:14:32` formatında
- Renk geçişi (admin tarafından belirlenen uyarı eşiğine göre — bkz. S17 "Timeout uyarı eşiği"):
  - %0 – eşiğin yarısı → Yeşil
  - Eşiğin yarısı – eşik → Sarı
  - Eşik – %100 → Kırmızı (yanıp sönen)
- Uyarı eşiğine ulaşıldığında inline uyarı metni gösterilir: "Süreniz dolmak üzere"

**Davranış:**
- Gerçek zamanlı güncellenir
- Timeout dolduğunda → ekran otomatik güncellenir (state transition)
- Timeout dondurulduysa (bakım/kesinti) → "Donduruldu" etiketi + donma sebebi

### C03 — Item Card

CS2 item'ını gösteren kart bileşeni.

**İçerik:**
- Item görseli (Steam CDN)
- Item adı
- Item tipi (silah, bıçak, eldiven vb.)
- Wear durumu (Factory New, Minimal Wear vb.) — varsa
- Tradeable badge (yeşil tik) veya Non-tradeable badge (kırmızı kilit)

**Görsel yüklenemezse:** Varsayılan CS2 item placeholder görseli gösterilir.

**Varyantlar:**
- **Compact:** Liste görünümü için (küçük görsel + ad)
- **Detailed:** Detay sayfası için (büyük görsel + tam bilgi)
- **Selectable:** İşlem oluşturmada seçim için (tıklanabilir, seçili state)

### C04 — User Card

Kullanıcı bilgilerini gösteren kart bileşeni.

**İçerik:**
- Steam avatar
- Kullanıcı adı
- İtibar skoru (yıldız veya sayısal)
- Tamamlanan işlem sayısı
- Platformdaki hesap yaşı

**Varyantlar:**
- **Compact:** İşlem detayında satıcı/alıcı gösterimi (avatar + ad + skor)
- **Detailed:** Profil sayfasında tam bilgi

### C05 — Transaction Timeline

İşlemin hangi adımda olduğunu gösteren ilerleme göstergesi.

**Yapı:** 6 adımlık yatay progress bar (v3.0 — terminal olmayan durum kümesiyle birebir):
1. Oluşturuldu → 2. Kabul Edildi → 3. Satıcı Hazır → 4. Ödeme Alındı → 5. Teslim Edildi → 6. Tamamlandı

> **v3.0 (P2P):** "Item Emanet" adımı kaldırıldı — platform item'ı hiçbir aşamada emanete almaz (02 §2.1). "Ödeme Doğrulama" ve "Teslim Doğrulama" ayrı adım değildir; doğrulama, kendisinden sonraki duruma geçişin koşuludur. 5. adımda (ITEM_DELIVERED) mutabakat penceresi geri sayımı gösterilir (§7.3, 02 §4.5.1).

- Tamamlanan adımlar: dolu (yeşil)
- Aktif adım: vurgulu (mavi, animasyonlu)
- Bekleyen adımlar: boş (gri)
- İptal durumunda: aktif adımda kırmızı X
- FLAGGED durumunda: aktif adımda turuncu duraklatma ikonu

**Responsive:** Mobilde dikey layout'a geçer.

### C06 — Cancel Modal

İptal onay modal'ı. S07'de satıcı ve alıcı için kullanılır.

**İçerik:**
1. Uyarı başlığı: "İşlemi iptal etmek istediğinize emin misiniz?"
2. İptal sebebi (zorunlu textarea, min 10 karakter)
3. İade bilgisi: ödeme alınmışsa "Ödeme alıcıya iade edilecektir (fiyat + komisyon − gas fee)", alınmamışsa "İade edilecek bir ödeme yok". F8 hedefinde TRON işleminde ilk metin "(fiyat + komisyon + TRON ağ ücreti − gas fee)" olur (02 §4.6, K8; T156). Item iadesi diye bir işlem yoktur — item hiçbir aşamada platformda bulunmaz (02 §3.2)
4. "İptal Et" butonu (kırmızı) + "Vazgeç" butonu (gri)

### C07 — Dispute Form

İtiraz formu. S07'de alıcı için kullanılır.

**Adım 1 — Tür Seçimi:**
- Ödeme itirazı: "Ödeme gönderildi ama doğrulanmadı"
- Teslim itirazı: "Item teslim edilmedi"
- Yanlış item: "Yanlış item teslim edildi"

**Adım 2 — Otomatik Kontrol:**
- Sistem kontrolü çalışır (loading state)
- Sonuç gösterilir (başarılı çözüm veya çözümsüz)

**Adım 3 — Eskalasyon (opsiyonel):**
- Otomatik çözüm tatmin etmediyse → "Admin'e İlet" butonu
- İtiraz detayı textarea (zorunlu)
- Gönder butonu

### C08 — Maintenance Banner

Global bakım/kesinti banner'ı. Tüm ekranların üstünde gösterilir.

**Varyantlar:**
- **Planlı bakım:** Sarı banner — "Platform bakımı: [tarih/saat]. Aktif işlemlerin süreleri dondurulacaktır."
- **Aktif bakım:** Kırmızı banner — "Platform şu an bakımda. İşlem süreleri donduruldu."
- **Steam kesintisi:** Turuncu banner — "Steam servisleri geçici olarak kullanılamıyor. İşlem süreleri donduruldu."
- **Blockchain degradasyonu:** Turuncu banner — "Ödeme doğrulama geçici olarak yavaşlayabilir. Ödeme adımındaki işlem süreleri donduruldu." (02 §3.3)

**Davranış:** Kapatılamaz (aktif bakım/kesinti sırasında). Planlı bakım bildirimi kapatılabilir.

### C09 — Toast Notification

Anlık bildirim göstergesi. Ekranın sağ üst köşesinde belirip kaybolan mesaj.

**Varyantlar:**
- **Bilgi:** Mavi — genel bilgilendirme
- **Başarı:** Yeşil — işlem başarılı
- **Uyarı:** Sarı — dikkat gerektiren durum
- **Hata:** Kırmızı — hata oluştu

**Davranış:** 5 saniye sonra otomatik kapanır. Tıklanarak kapatılabilir. Birden fazla toast üst üste yığılır.

### C10 — Language Selector

Dil seçici. Header'da her zaman erişilebilir.

**Görünüm:** Aktif dilin bayrağı veya kodu + dropdown
**Seçenekler:** EN | 中文 | ES | TR
**Davranış:** Seçim anında sayfa içeriği değişir. Tercih localStorage + kullanıcı profili (giriş yapıldıysa) olarak saklanır.

### C11 — Wallet Address Input

Cüzdan adresi giriş bileşeni. S06 ve S08'de kullanılır.

**İçerik:**
- TRC-20 adresi input alanı
- Format validation (T ile başlar, 34 karakter)
- **F8 hedefi (T146/T156):** bileşen ağ alır; Ethereum adresinde `0x` + 40 hex ve EIP-55 sağlaması (tümü küçük harfli adreste ek onay kutusu) — 02 §12.3
  - **Uygulandı (T156):** etiket ve yer tutucu ağa göre (`T…` / `0x…`); istemci biçimi denetler (TRON `T` + 33 base58, Ethereum `0x` + 40 hex) ve harflerin tümü küçük ya da tümü büyük olan Ethereum adresinde onay adımında ek bir onay kutusu ister — kutu işaretlenmeden "Onayla" pasiftir, işaretlenince istek `confirmLowercase: true` taşır (07 §5.3). EIP-55 ve base58check sağlamasının kendisini sunucu doğrular (istemcide Keccak/SHA-256 yok — 11 §F8 T156 kararı ii). Onay adımı adresin yanında ağ etiketini gösterir; Ethereum'da "aynı 0x adresi başka EVM ağlarında da bulunur, bu adres yalnız Ethereum için kaydedilir" notu vardır
- Sanctions screening kontrolü (02 §12.3, 03 §11a.3) — geçersiz format veya yaptırımlı adres → error state, kayıt engellenir
- Onay adımı: "Bu adres doğru mu?" + adresin tam gösterimi
- "Onayla" + "Düzenle" butonları

> **Merkezi doğrulama:** Bu bileşen tüm cüzdan adresi giriş noktalarında (S07, S08, profil) aynı doğrulama pipeline’ını uygular (02 §12.3). **S06 v3.1'de listeden düştü** — satıcı ödeme adresi artık ilan sihirbazında girilmiyor, profilden okunuyor (§7.2 adım 3).

### C12 — Copy Button

Tek tıkla kopyalama butonu. Adresler, linkler, ID'ler için.

**Davranış:** Tıklandığında → içerik clipboard'a kopyalanır → buton ikonu "✓ Kopyalandı" olarak değişir → 2 saniye sonra eski haline döner.

### C13 — Empty State

Veri olmadığında gösterilen boş durum bileşeni.

**İçerik:**
- İlgili ikon
- Açıklayıcı mesaj (örn: "Henüz işleminiz yok")
- CTA butonu (opsiyonel, örn: "İlk işlemini başlat")

### C14 — Loading State

Veri yüklenirken gösterilen durum.

**Varyantlar:**
- **Skeleton:** Tablo ve kart alanları için iskelet animasyonu
- **Spinner:** Tek bir aksiyon için dönen yükleme ikonu
- **Progress:** Uzun süren işlemler için ilerleme çubuğu

### C15 — Error State

Hata durumlarında gösterilen bileşen.

**İçerik:**
- Hata ikonu
- Hata mesajı (kullanıcı dostu, teknik değil)
- "Tekrar Dene" butonu (uygunsa)

### C16 — Pagination

Liste ve tablolar için sayfalama.

**Görünüm:** « Önceki | 1 2 3 ... 10 | Sonraki »
**Davranış:** URL parametresi olarak sayfa numarası (`?page=2`)

### C17 — Filter Bar

Filtreleme çubuğu. Admin ekranlarında (S13, S15) ve dashboard'da kullanılır.

**Yapı:**
- Filtre alanları (dropdown, date picker, text input)
- "Filtrele" butonu
- "Temizle" linki
- Aktif filtreler chip olarak gösterilir

---

## 6. Genel Ekranlar

### 6.1 S01 — Landing Page

**Amaç:** Ziyaretçiyi platforma tanıtmak ve kayıt/giriş yaptırmak.

**Erişim:** Herkese açık (auth gerekmez). Giriş yapmış kullanıcı `/` adresine gelirse S05'e yönlendirilir.

**Bilgi Hiyerarşisi:**

1. **Hero Section**
   - Başlık: Platform değer önerisi (örn: "CS2 Item Ticaretinde Güvenli Escrow")
   - Alt başlık: Tek cümlelik açıklama
   - CTA: "Steam ile Giriş" butonu (birincil, büyük)

2. **Nasıl Çalışır**
   - 4 adımlık görsel akış:
     1. Satıcı işlemi başlatır ve alıcıyı davet eder
     2. Satıcı göndermeye hazır olduğunu onaylar, alıcı ödemeyi emanete gönderir
     3. Satıcı item'ı Steam üzerinden doğrudan alıcıya gönderir
     4. Platform teslimatı doğrular ve ödemeyi satıcıya aktarır
   - Her adım: ikon + kısa açıklama

3. **Güven Göstergeleri**
   - Toplam tamamlanan işlem sayısı
   - Otomatik doğrulama vurgusu
   - *(T166 — "Platform çalışma süresi (uptime)" göstergesi kaldırıldı: ölçülmüş bir değer değil, sabit bir "%99,9" yazısıydı. Gerçek ölçüm F9 T170 izleme işinde. T170: ölçüm Grafana Networks panosunda (servis + bileşen erişilebilirliği, 30 gün); makine içi ölçüm olduğu için açılış sayfasına geri konmadı — DEPLOY_RUNBOOK §P.7.)*

4. **Footer**
   - Terms of Service linki
   - Privacy Policy linki (ileride)
   - Dil seçici (C10)

**Aksiyonlar:**

| Aksiyon | Hedef |
|---------|-------|
| "Steam ile Giriş" tıkla | → S02 (Steam OAuth) |
| Dil değiştir | Sayfa içeriği güncellenir |
| ToS linki | Yeni sekmede açılır |

**State'ler:**

| State | Görünüm |
|-------|---------|
| Normal | Tam sayfa, tüm bölümler |
| Bakım (C08 aktif) | Banner üstte, CTA devre dışı |

---

### 6.2 S02 — Steam Login

**Amaç:** Steam OAuth üzerinden kullanıcı girişi ve ilk kayıt.

**Erişim:** Giriş yapmamış kullanıcılar.

**Akış:**

1. **Pre-redirect:** Kullanıcı "Steam ile Giriş" tıklar → loading indicator → Steam'e yönlendirilir
2. **Steam sayfası:** Harici (platform kontrolü dışı)
3. **Callback:** Steam'den döner → `/auth/callback` → loading indicator gösterilir

**Callback Sonrası Kontrol Pipeline'ı (deterministik sıra):**

> Kontroller aşağıdaki sırayla çalışır. Bir blocker tetiklendiğinde sonraki kontroller çalışmaz.

| Sıra | Kontrol | Sonuç |
|------|---------|-------|
| 0 | Steam auth başarısız | → Hata mesajı + "Tekrar Dene" butonu |
| 1 | Geo-block (IP kontrolü) | → S03a — erişim engeli (en önce, auth sonucu fark etmez) |
| 2 | Sanctions eşleşmesi (mevcut profil adresi) | → S03c — sanctions uyarı + aktif işlemlere auto EMERGENCY_HOLD. **Not:** Sanctions side-effect (auto-hold) her durumda çalışır — askıya alınmış hesaplarda bile |
| 3 | Hesap askıya alınmış mı? | → S03d — suspended session |
| 4a | Yeni kullanıcı: 18+ beyan + ToS | → ToS modal (18+ checkbox + ToS checkbox). Yaş gate başarısızsa → S03b |
| 4b | Mevcut kullanıcı: MA kontrolü | → MA aktifse → S05 (veya davet linkinden geldiyse S07). MA aktif değilse → S03 |

**ToS Kabul Modal'ı (İlk Kayıt):**

- Başlık: "Skinora'ya Hoş Geldiniz"
- ToS özeti (kısa maddeler)
- "En az 18 yaşında olduğumu beyan ederim" checkbox (yaş gate — 03 §11a.2)
- "Kullanıcı Sözleşmesi'ni okudum ve kabul ediyorum" checkbox
- Tam sözleşme linki (yeni sekmede açılır)
- "Devam Et" butonu (her iki checkbox işaretlenmeden devre dışı)
- 18+ beyan + Steam hesap yaşı kontrolü → Yaş gate başarısızsa → S03b. Geçerse → MA kontrolü → MA aktifse: kaynak davetse S07, değilse S05. MA aktif değilse → S03

---

### 6.3 S03 — Mobile Authenticator Uyarısı

**Amaç:** Steam Mobile Authenticator aktif olmayan kullanıcıları bilgilendirmek.

**Erişim:** MA kontrolü başarısız olan giriş yapmış kullanıcılar.

**Bilgi Hiyerarşisi:**

1. **Uyarı ikonu ve başlık:** "Steam Mobile Authenticator Gerekli"
2. **Açıklama:** "İşlem başlatabilmek için Steam Mobile Authenticator'ınızın aktif olması gerekiyor."
3. **Adım adım talimatlar:** MA nasıl aktif edilir (Steam mobil uygulama linki)
4. **"Kontrol Et" butonu:** MA durumunu tekrar kontrol eder
5. **"Dashboard'a Git" linki:** Kullanıcı platformu gezebilir ama işlem başlatamaz

**Davranış:**
- Bu ekran blocker değil, kullanıcı dashboard'a geçebilir
- İşlem başlatma sayfasına (S06) giderse aynı uyarı S06'da da gösterilir
- MA aktif edildiğinde "Kontrol Et" → S05'e yönlendirilir

### 6.4 S03a — Erişim Engeli Ekranı (Geo-Block)

**Amaç:** Yasaklı bölgeden erişen kullanıcıyı bilgilendirmek (02 §21.1, 03 §11a.1).

**Tetikleme:** Login öncesi veya sonrası IP bazlı geo-block tespiti.

**İçerik:**
1. **Uyarı ikonu ve başlık:** "Erişim Engellendi"
2. **Açıklama:** "Bulunduğunuz bölgeden bu platforma erişim kısıtlanmıştır."
3. **Ek bilgi:** Platforma erişilemeyen bölgeler hakkında genel bilgi (spesifik ülke listesi gösterilmez)
4. **Destek linki:** İletişim bilgileri

**Davranış:** Tam blocker — platform hiçbir şekilde kullanılamaz. Login yapılamaz.

### 6.5 S03b — Yaş Gate Ekranı

**Amaç:** 18 yaş altı beyan eden kullanıcıyı bilgilendirmek (02 §21.1, 03 §11a.2).

**Tetikleme:** Kayıt/giriş sürecinde yaş beyanı kontrolü.

**İçerik:**
1. **Uyarı ikonu ve başlık:** "Yaş Gereksinimi Karşılanmıyor"
2. **Açıklama:** "Bu platformu kullanmak için en az 18 yaşında olmanız gerekmektedir."

**Davranış:** Tam blocker — hesap oluşturulamaz.

### 6.6 S03c — Sanctions Uyarı Ekranı

**Amaç:** Cüzdan adresi yaptırım listesiyle eşleşen kullanıcıyı bilgilendirmek (02 §21.1, 03 §11a.3).

**Tetikleme varyantları:**
- **Login/profil kontrolü:** Login sonrası mevcut profil adresi sanctions listesiyle eşleşiyor (S02 callback kontrolü)
- **Adres girişi:** Yeni cüzdan adresi tanımlama veya değiştirme sırasında eşleşme (C11 validation pipeline)
- **Ödeme tespiti:** Gelen ödemenin kaynak adresi sanctions listesiyle eşleşiyor

**İçerik:**
1. **Uyarı ikonu ve başlık:** "İşlem Engellenmiştir"
2. **Açıklama:** "Platform politikaları nedeniyle hesabınız kısıtlanmıştır."
3. **Destek linki:** İletişim bilgileri

**Davranış:**
- İlgili aksiyon engellenir (adres kaydı, ödeme kabulü veya platform erişimi)
- Hesap flag'lenir (hesap flag'i)
- Kullanıcının tüm aktif işlemlerine otomatik EMERGENCY_HOLD uygulanır (03 §11a.3, S17 runtime etki)
- Admin inceleme başlatılır

### 6.7 S03d — Hesap Askıya Alındı Ekranı

**Amaç:** Hesabı askıya alınmış kullanıcıyı bilgilendirmek (S14 hesap flag → Askıya Al kararı).

**Tetikleme:** Login sonrası hesap askıya alınmış durumda tespit edildiğinde. Kullanıcı oturum açıkken askıya alınırsa normal oturum sona erer ve yerine kısıtlı (suspended) oturum başlatılır — kullanıcı S03d'ye yönlendirilir (real-time SignalR bildirimi ile).

**İçerik:**
1. **Uyarı ikonu ve başlık:** "Hesabınız Askıya Alınmıştır"
2. **Açıklama:** "Hesabınız platform politikaları nedeniyle askıya alınmıştır. Yeni işlem başlatamaz, mevcut işlemleri kabul edemezsiniz."
3. **Aktif işlem bilgisi:** Kullanıcının aktif işlemleri varsa: "Bazı aktif işlemleriniz otomatik olarak devam edebilir. Ancak sizden aksiyon gerektiren adımlarda işlem ilerlemeyebilir veya süre aşımına düşebilir. Detayları işlem ekranında görüntüleyebilirsiniz." (salt okunur erişim)
4. **Destek linki:** İletişim bilgileri

**Davranış:** Normal oturum yerine kısıtlı (suspended) oturum verilir. Bu oturumda: fon akışı aksiyonları engellenir (yeni işlem, kabul, açık link). Aktif işlem detay sayfaları salt okunur erişilebilir — kullanıcı durumu görebilir ama aksiyon alamaz. Diğer tüm korumalı sayfalar erişilemez (S05 dashboard hariç — salt okunur). Trade offer kabul gibi Steam tarafı aksiyonlar etkilenmez (platform kontrolü dışında).

---

## 7. Kullanıcı Ekranları

### 7.1 S05 — Dashboard

**Amaç:** Kullanıcının ana sayfası. Aktif işlemler, geçmiş, hızlı istatistikler.

**Erişim:** Giriş yapmış kullanıcılar.

**Layout:**

```
┌──────────────────────────────────────────────┐
│  Header: Logo | Bildirimler (S11) | Profil   │
│          (C10 dil) | Ayarlar (S10)           │
├──────────────────────────────────────────────┤
│  [ + Yeni İşlem Başlat ]     Hızlı İstatistik│
│                               ┌─────────────┐│
│  ┌─ Tab: Aktif | Tamamlanan   │ İşlem: 24   ││
│  │         | İptal            │ Başarı: %96 ││
│  │                            │ Skor: 4.8   ││
│  │  İşlem Listesi             └─────────────┘│
│  │  ┌────────────────────────┐               │
│  │  │ #1234 | Item | Status  │               │
│  │  │ Fiyat | Tarih | Karşı  │               │
│  │  └────────────────────────┘               │
│  │  ┌────────────────────────┐               │
│  │  │ #1235 | Item | Status  │               │
│  │  └────────────────────────┘               │
│  └───────────────────────────                │
│                                    Pagination │
└──────────────────────────────────────────────┘
```

**Bilgi Hiyerarşisi:**

1. **Üst bar (global)**
   - Logo (→ S05)
   - Bildirim ikonu + okunmamış sayısı (→ S11)
   - Profil avatarı (→ S08)
   - Dil seçici (C10)

2. **CTA: "Yeni İşlem Başlat"** (birincil buton, → S06)

3. **Hızlı İstatistikler** (sağ panel veya üst kartlar)
   - Toplam tamamlanan işlem sayısı
   - Başarılı işlem oranı (%)
   - İtibar skoru

4. **İşlem Listesi** (tab'lı)
   - **Aktif tab:** Terminal olmayan tüm işlemler (CREATED → ITEM_DELIVERED + FLAGGED + EMERGENCY_HOLD)
   - **Tamamlanan tab:** COMPLETED durumundaki işlemler
   - **İptal tab:** CANCELLED_* durumundaki işlemler

**İşlem Satırı İçeriği:**
- İşlem ID
- Item görseli (küçük) + adı
- Status badge (C01)
- Fiyat + stablecoin
- Karşı taraf (avatar + ad)
- Tarih
- Aktif işlemlerde: countdown timer (C02) — varsa

**Aksiyonlar:**

| Aksiyon | Koşul | Hedef |
|---------|-------|-------|
| "Yeni İşlem Başlat" | MA aktif, limit aşılmamış | → S06 |
| "Yeni İşlem Başlat" | MA aktif değil | → Uyarı (S03 içeriği inline) |
| "Yeni İşlem Başlat" | Limit aşılmış / cooldown | → Hata mesajı (sebep + kalan süre) |
| İşlem satırı tıkla | — | → S07 |
| Tab değiştir | — | Liste güncellenir |

**Suspended Session Override (S03d kısıtlı oturumda):**
- "Yeni İşlem Başlat" butonu gizlenir
- İşlem listesi salt okunur görüntülenir (tıklama → S07 salt okunur)
- Üstte turuncu banner: "Hesabınız askıya alınmıştır. İşlemlerinizi görüntüleyebilirsiniz ancak yeni işlem başlatamaz veya mevcut işlemlere müdahale edemezsiniz."

**State'ler:**

| State | Görünüm |
|-------|---------|
| Yeni kullanıcı (hiç işlem yok) | Empty state (C13): "Henüz işleminiz yok" + "İlk İşlemini Başlat" CTA |
| Aktif işlem var | İşlem listesi, aktif tab varsayılan |
| Yükleniyor | Skeleton (C14) |
| Hata | Error state (C15) |

---

### 7.2 S06 — İşlem Oluşturma

**Amaç:** Satıcının yeni bir escrow işlemi başlatması. Çok adımlı form.

**Erişim:** Giriş yapmış, MA aktif, limit/cooldown uygun kullanıcılar.

**Form Adımları:**

#### Adım 1: Item Seçimi

**İçerik:**
- Başlık: "Satmak istediğiniz item'ı seçin"
- Steam envanter grid (2-4 kolon)
  - Her item: C03 (Selectable varyant)
  - Non-tradeable item'lar: C03 (gri, devre dışı) + "Takas edilemez" tooltip
- Arama/filtre: Item adına göre
- Seçili item vurgulanır (border + tik)

**Büyük Envanter:** İlk 50 item gösterilir, aşağı scroll ile daha fazla yüklenir (infinite scroll). Toplam item sayısı grid üstünde gösterilir: "X tradeable item".

**State'ler:**
- Yükleniyor: Skeleton grid
- Envanter boş: "Steam envanterinizde tradeable item bulunamadı"
- Steam API hatası: "Envanter okunamadı, lütfen tekrar deneyin"
- Envanter gizli (`INVENTORY_PRIVATE`): "Envanteriniz gizli — işlem başlatmak için herkese açık yapın"; tekrar dene butonu yok
- Hesabın CS2 envanteri yok (`INVENTORY_NOT_FOUND`, Steam 401 — 07 §6.1): "Bu hesapta CS2 envanteri yok — item başka bir Steam hesabındaysa o hesapla giriş yapın"; tekrar dene butonu yok (kalıcı durum)
- **İzsiz item (T172g, `ITEM_NOT_TRACEABLE`, 422 — ilan oluşturma gönderiminde):** "Bu item Steam'in takas koruması boyunca izlenemiyor, bu yüzden ilana konamaz. Lütfen başka bir item seçin." (`newTransaction.gate.errors.ITEM_NOT_TRACEABLE`; kasa, çıkartma, ajan gibi sertifikasız eşyalar). Kalıcı durum: tekrar dene butonu yok, seçim adımına dönülür ve başka item seçilir. Envanter listesi izi önceden göstermez (07 §6.1 listesi değişmedi); ret ilan gönderiminde döner

#### Adım 2: İşlem Detayları

**İçerik:**
- Seçili item özeti (C03 Compact, değiştirilebilir → adım 1'e geri)
- **Stablecoin seçimi:** ~~USDT / USDC toggle butonları~~ — **kalktı (T166; 02 §4.2):** token her zaman USDT'dir (fiyat kutusunun yanında yazar); yerine **kabul edilen ağlar** seçimi gelir (TRON / Ethereum çoklu seçim; yalnız profilde ödeme adresi kayıtlı ağlar seçilebilir)
  - **Uygulandı (T156):** "Kabul ettiğiniz ağlar" onay kutuları. Listede **yalnız** `GET /transactions/params` `supportedNetworks`'teki ağlar vardır — açık olmayan ağ hiç gösterilmez. Açık ama profilde ödeme adresi olmayan ağ gösterilir, seçilemez ve "Bu ağda ödeme adresiniz yok — profilinizden ekleyin" der. Her seçenek ödeme adresini maskeli gösterir ve ağın ücret notunu taşır (TRON: alıcı ayrıca kabulde sabitlenen TRON ağ ücretini öder, satıcıya ödemenin komisyonla karşılanmayan ağ ücreti alacaktan düşer — 02 §4.7; Ethereum: iki taraftan da ağ ücreti alınmaz). Başlangıçta seçilebilir **bütün** ağlar işaretlidir; hiçbiri işaretli değilse adım geçilmez. Stablecoin toggle'ı T166'ya kadar yerinde (11 §F8 T156 kararları)
  - **Uygulandı (T169 — sahip kararı 2026-10-21: 50 $ altında TRON yok):** girilen fiyat bir ağın kendi en düşük satış tutarının altındaysa (bugün yalnız TRON: `blockchain.tron.min_transaction_amount_usdt` = 50 USDT; `GET /transactions/params` `networkMinPrices`, 07 §7.4) o ağın onay kutusu gösterilir ama **devre dışıdır** ve işareti kalkar; altında neden yazar: "TRON, 50 USDT altındaki satışlarda kullanılamaz: ağ ücreti satış tutarına göre çok yüksek kalır. Bu fiyatta öteki ağı seçin ya da fiyatı yükseltin." (4 dil, `belowNetworkMin`). Fiyat yükseltilince kutu yeniden seçilebilir. Boş ya da sayı olmayan fiyat kutulara dokunmaz (fiyat alanı kendi hatasını gösterir). Sunucu aynı kuralı uygular: kural altındaki ağla gelen istek 422 `NETWORK_MIN_AMOUNT_NOT_MET` (`details.network`, `details.minAmount`) ile döner
- **Fiyat girişi:**
  - Input alanı + seçili stablecoin etiketi (örn: `[___] USDT`)
  - Min/max bilgisi altında gösterilir: "Min: X, Max: Y"
  - Validation: boş, min altı, max üstü
- **Ödeme timeout süresi:**
  - Slider veya select: admin'in belirlediği min–max aralığında
  - Varsayılan değer ön seçili
  - Açıklama: "Alıcının ödeme yapması gereken süre"
- **Komisyon bilgisi (salt okunur):** "Alıcı %2 komisyon ödeyecek: X USDT"

#### Adım 3: Alıcı ve Cüzdan

**İçerik:**
- **Alıcı belirleme:**
  - **Yöntem 1 (varsayılan):** "Alıcının Steam ID'si" input alanı
    - Format validation
    - "Steam ID nasıl bulunur?" yardım linki
  - **Yöntem 2 (admin aktif ettiyse):** "Açık link oluştur" toggle
    - Aktifleştirildiğinde Steam ID alanı gizlenir
    - Açıklama: "İlk kabul eden kişi alıcı olur"
    - Oluşturulan link opaque invite token kullanır: `/invite/:token` (transaction ID bazlı değil — enumeration koruması). Token tek kullanımlık, kabul sonrası geçersiz olur (06 §3.5 InviteToken)
> **Cüzdan adresi alanı bu adımdan KALDIRILDI (v3.1).** Satıcının ödeme adresi artık yalnız profilden okunur (02 §12.3) ve bu ekranda girilmez. Adresi olmayan satıcı sihirbaza hiç giremez: `SELLER_WALLET_ADDRESS_MISSING` bloke edici bir uygunluk sebebidir ve S05 üstünde profile yönlendiren bir banner gösterilir.
>
> **Neden kaldırıldı — satır içi giriş hiçbir zaman çalışmıyordu.** Eski metin *“profilde yoksa: boş, zorunlu”* diyordu ve sihirbaz bunu uyguluyordu; ama girilen adres istek gövdesine konuyor, backend kapısı ise **profile** bakıyordu, dolayısıyla satıcı dört adımı doldurup 422 ile duvara çarpıyordu (`Prova-InlineSellerWalletUnreachable`). Aynı ayrışmanın güvenlik yüzü daha ağırdı: 02 §12.3'ün adrese atadığı iki kontrol (Steam yeniden-onayı + 24 saatlik cooldown) profil yazma yolunda dururken ödeme gövdedeki adrese gidiyordu.
>
> **İlk adres hemen kullanılır (T172i):** ödeme adresi olmayan yeni satıcı, adresi profilden kaydettiği anda ilk ilanını açabilir — kullanıcının o türde hiçbir ağda adresi yokken yaptığı ilk kayıt bir değişiklik değildir ve cooldown başlatmaz (07 §5.1/§5.3, 06 §3.1a). Cooldown (`wallet.payout_address_cooldown_hours`, varsayılan 24 saat) yalnız adres sonradan değiştirildiğinde başlar. S05'teki "profilinizde ödeme adresi yok" kartı bunu söyler: adresi ekleyin, hemen işlem başlatın; değiştirirseniz 24 saat beklenir. *(v3.1'den T172i'ye kadar ilk adres de 24 saat bekletiyordu ve bu metin onu "kabul edilen bedel" olarak yazıyordu; Orta 16 ile kalktı.)*

#### Adım 4: Özet ve Onay

**İçerik:**

```
┌─────────────────────────────────┐
│  İşlem Özeti                    │
├─────────────────────────────────┤
│  Item:     [görsel] AK-47 | .. │
│  Fiyat:    100 USDT             │
│  Komisyon: 2 USDT (alıcı öder) │
│  Token:    USDT (TRC-20)        │
│  Timeout:  24 saat              │
│  Alıcı:    Steam ID: 7656...   │
│  Cüzdan:   TXyz...abc          │
├─────────────────────────────────┤
│  [Geri]          [İşlemi Başlat]│
└─────────────────────────────────┘
```

> **F8 hedefi (T156; 02 §4.2):** özetteki "Token" satırı satıcının kabul ettiği ağları gösterir (TRON TRC-20 / Ethereum ERC-20); tek ağ etiketi kalkar.
>
> **Uygulandı (T156):** "Ağlar" satırı her kabul edilen ağı `USDT · TRON (TRC-20)` biçiminde listeler; "Cüzdan" satırı her ağın ödeme adresini ağ adıyla gösterir. İstek gövdesi `acceptedNetworks` taşır (07 §7.2). Ağa bağlı bir ret (`SELLER_WALLET_ADDRESS_MISSING`, `PAYOUT_ADDRESS_COOLDOWN_ACTIVE`, `INVALID_WALLET_ADDRESS`, `SANCTIONS_MATCH`, `NETWORK_UNAVAILABLE`, T169: `NETWORK_MIN_AMOUNT_NOT_MET`) hata panelinde `details.network`'ten okunan ağ adıyla gösterilir.

- Tüm bilgiler salt okunur gösterilir
- "Geri" butonu → önceki adımlara dönüş
- "İşlemi Başlat" butonu (birincil)
- Onay sonrası → loading → S07'ye yönlendirilir

**Genel Form Davranışı:**
- Adım göstergesi: `1 ── 2 ── 3 ── 4` (hangi adımda olduğu)
- Geri/ileri navigasyon — girilen veriler korunur
- Tarayıcı geri butonu → önceki adıma döner (veri kaybı yok)

**Error State'ler (Form Öncesi Engeller):**

| Engel | Görünüm |
|-------|---------|
| Eşzamanlı işlem limiti | "Aktif işlem limitinize ulaştınız (X/Y). Mevcut işlemleriniz tamamlandığında yeni işlem başlatabilirsiniz." |
| İptal cooldown'u | "Geçici işlem başlatma yasağınız var. Y süre sonra tekrar deneyebilirsiniz." + Countdown |
| Yeni hesap limiti | "Yeni hesap işlem limitinize ulaştınız (X/Y)." |
| MA aktif değil | S03 içeriği inline gösterilir |
| Satıcı payout-address cooldown | "Ödeme adresiniz yakın zamanda değiştirildi. Güvenlik nedeniyle Y süre boyunca yeni işlem başlatılamaz." + Countdown. Not: mevcut CREATED davetler eski snapshot adresle devam edebilir (S07 Cooldown Karar Matrisi) |
| Alıcı refund-address cooldown | "İade adresiniz yakın zamanda değiştirildi. Güvenlik nedeniyle Y süre boyunca yeni işlem başlatılamaz ve mevcut davetler kabul edilemez." + Countdown (03 §9.2) |
| Hesap flag'i aktif | "Hesabınız inceleme altında. Yeni işlem başlatılamaz." (02 §14.0) |
| Steam hesabı kısıtlı (limited) | "Steam hesabınız kısıtlı. Steam, hiç harcama yapmamış hesapların takas yapmasına izin vermiyor; en az 5 USD tutarında bir alışveriş bu engeli kaldırır." Gün sayısı **gösterilmez** — engel beklemekle değil harcamayla biter (02 §9.1a, 08 §2.2a) |
| Steam hesabı 15 günden yeni | "Steam, yeni hesapların ilk 15 gün takas yapmasına izin vermiyor. **Kalan süre: N gün.**" N sunucudan gelir (`steamAccountRemainingDays`, 07 §7.3); alan gelmezse sayısız metin gösterilir |
| Steam'e sorulamadı | "Takas uygunluğunuz Steam üzerinden doğrulanamadı. Bu geçici bir durum — biraz sonra tekrar deneyin." Kalıcı ret gibi gösterilmez (02 §9.1a) |
| Açık ağda ödeme adresi yok *(T156)* | "Açık ağlarda ödeme adresiniz yok — Yeni işlem şu ağlarda açılabilir: <ağlar>. İşlem başlatmak için profilinizden adres ekleyin." + profil butonu. Uygunluk ucu bu durumu bildirmez ("herhangi bir ağda adres var mı" sorusunu cevaplar, ağ erişilebilirliğine bakmaz — 11 §F8 T147 kararı iv); form `supportedNetworks` ile profildeki ağ başına adresleri karşılaştırıp gösterir |
| Açık ağ yok *(T156)* | "Yeni işlem için açık ağ yok — ödemeler şu anda hiçbir ağda kullanılamıyor; geçici bir durum." (`supportedNetworks` boş) |

> **Not:** Bu üç satır engeli **form açılmadan** gösterir. Aynı üç kod `POST /transactions` yanıtından da dönebilir (07 §7.2) ve adım 4 hata panelinde kendi metinleriyle gösterilir — gün sayısı orada taşınmaz, çünkü kapı geçildikten sonra bir hesap "15 günden yeni" durumuna geri **düşemez**; o yolda ulaşılabilen tek Steam reddi kısıtlı hesaptır.

---

### 7.3 S07 — İşlem Detay

**Amaç:** Bir işlemin tüm detaylarını göstermek ve duruma göre aksiyon almak. Platformun en karmaşık ekranı.

**Erişim:**
- Public varyant: Herkese açık (sadece CREATED durumunda, sınırlı bilgi)
- Buyer/Seller varyant: İşlemin tarafları (giriş yapmış)
- İşlemin tarafı olmayan giriş yapmış kullanıcı: "Bu işleme erişiminiz yok"

**Sabit Layout (Tüm State'lerde):**

```
┌──────────────────────────────────────────────┐
│  Header (global)                             │
├──────────────────────────────────────────────┤
│  İşlem #1234          [Status Badge C01]     │
│  Transaction Timeline (C05)                  │
├──────────────────────────────────────────────┤
│  ┌─────────────────┐  ┌────────────────────┐ │
│  │  Item Card (C03) │  │  İşlem Bilgileri   │ │
│  │  Detailed        │  │  Fiyat: 100 USDT   │ │
│  │                  │  │  Komisyon: 2 USDT   │ │
│  │                  │  │  Toplam: 102 USDT   │ │
│  │                  │  │  Token: USDT TRC-20 │ │
│  └─────────────────┘  │  Ödeme Timeout: 24s │ │
│                        │  Oluşturma: tarih   │ │
│                        └────────────────────┘ │
│  Satıcı (C04) ←──────→ Alıcı (C04)          │
├──────────────────────────────────────────────┤
│  === Aksiyon Alanı (state'e göre değişir) === │
│                                              │
│  [Countdown Timer C02] (varsa)               │
│  [Aksiyon butonları / bilgi mesajları]       │
│                                              │
├──────────────────────────────────────────────┤
│  === İkincil Aksiyonlar ===                  │
│  [İtiraz Et] [İşlemi İptal Et] (koşullu)    │
└──────────────────────────────────────────────┘
```

#### S07 — State × Role Varyant Matrisi

##### CREATED Durumu

| Alan | Satıcı (Seller) | Alıcı (Buyer) | Public (Unauth) |
|------|-----------------|----------------|-----------------|
| Aksiyon alanı | "Alıcının kabul etmesi bekleniyor" | "Kabul Ediyorum" butonu (birincil) | "Bu işlemi kabul etmek için giriş yapın" + Login CTA |
| Countdown | Alıcı kabul timeout'u (C02) | Alıcı kabul timeout'u (C02) | Gösterilmez |
| Davet linki / bildirim bilgisi | Alıcı kayıtlı değilse: kopyalanabilir davet linki (C12). Alıcı kayıtlıysa: "Alıcıya bildirim gönderildi" bilgi metni | — | — |
| Ödeme ağı *(T156)* | — | İlanın kabul ettiği ağlar (`acceptedNetworks`) radyo düğmesi olarak; her biri `networkQuotes`'tan gelen tutarı birebir gösterir ("Göndereceğiniz tutar: 23.30 USDT"; TRON'da altında "TRON ağ ücreti dahil: 2.90 USDT", Ethereum'da ücret satırı yok). Tek ağ varsa önden seçili, birden çoksa hiçbiri seçili değil ve seçim yapılmadan "Kabul Ediyorum" pasif. Kabul isteği `network` taşır; `NETWORK_NOT_ACCEPTED` / `NETWORK_UNAVAILABLE` ağ adıyla gösterilir. **T169 (50 $ altında TRON yok):** satış fiyatı ağın kendi en düşük tutarının altındaysa (`networkQuotes[].unavailableReason` = `NETWORK_MIN_AMOUNT_NOT_MET` + `minAmount`, 07 §7.5 — kural konmadan önce açılmış ilanlar da) o ağın radyo düğmesi gösterilir ama **devre dışıdır**, tutar yerine neden yazar: "Bu satışta TRON kullanılamaz: TRON ile en az 50 USDT'lik satışlar ödenebilir." (4 dil); seçilebilir tek ağ kalırsa önden seçilidir. Sunucu kabulde aynı kuralı uygular (422 `NETWORK_MIN_AMOUNT_NOT_MET`) | — |
| İade adresi | — | Profildeki iade adresi gösterilir (varsa, maskeli) + "Değiştir" linki → yalnızca bu işlem için geçerli adres değişikliği, profil adresi etkilenmez (02 §12.2). Yoksa C11 (Wallet Address Input) zorunlu alan. Adres olmadan "Kabul Ediyorum" devre dışı. **T156:** adres **seçilen ağın** adresidir — profilde o ağın iade adresi varsa doldurulur, yoksa alan boş ve ağın biçimiyle denetlenir; ağ değişince yazılan adres silinir; sağlamasız Ethereum adresi ek onay kutusu ister (kabul ucu `confirmLowercase` almadığı için ikinci onay formda) | — |
| İptal | "İşlemi İptal Et" butonu aktif | "İşlemi İptal Et" butonu aktif | — |
| Ek bilgi | — | Satıcı skoru, item detayı, toplam tutar | Sınırlı: item adı, fiyat, satıcı adı |

> **Public varyant (unauthenticated):** Davet linkiyle gelen anonim kullanıcı sınırlı bilgi görür: item adı, görseli, fiyat, satıcı adı. Fiyat dışındaki detaylar (komisyon, timeout, cüzdan) gizlidir. "Giriş Yap ve Kabul Et" CTA'sı gösterilir.

> **Steam ID kontrolü (Yöntem 1):** Giriş yapmış kullanıcının Steam ID'si işlemdeki alıcı Steam ID'si ile eşleşmiyorsa → "Bu işlem size ait değil" uyarısı, kabul butonu devre dışı.

> **Açık link kontrolü (Yöntem 2):** Birisi zaten kabul ettiyse → "Bu işlem başka bir kullanıcı tarafından kabul edildi" mesajı.

##### ACCEPTED Durumu

| Alan | Satıcı | Alıcı |
|------|--------|-------|
| Aksiyon alanı | "Alıcı kabul etti! Göndermeye hazır mısınız?" + **[Göndermeye Hazırım]** birincil butonu | "Satıcının onayı bekleniyor" |
| Countdown | Hazırlık onayı timeout'u (C02) | Hazırlık onayı timeout'u (C02) |
| İptal | "İşlemi İptal Et" aktif | "İşlemi İptal Et" aktif |

> **[Göndermeye Hazırım] butonu (v3.0):** Tıklandığında platform üç kontrolü yapar (item hâlâ tradeable mı, alıcı MA aktif mi, alıcı envanteri okunabilir mi — 03 §2.3). Kontroller sırasında buton yükleniyor durumuna geçer.
> - **Item artık yok/tradeable değil →** hata bildirimi: "Item artık gönderilebilir durumda değil." + iptal önerisi
> - **Eşya izsiz (T172g, `ITEM_NOT_TRACEABLE`) →** hata: "Bu item Steam'in takas koruması boyunca izlenemiyor, bu yüzden işlem devam edemez. İşlemi iptal edip başka bir item ile ilan açın." (`transactionDetail.actions.accepted.errors.ITEM_NOT_TRACEABLE`; T172g öncesi açılmış ilanlar bu kapıya düşer). Kalıcı: yeniden dene yok, "İşlemi İptal Et" önerilir
> - **Alıcının takas bağlantısı geçersiz (T172g, `BUYER_TRADE_URL_INVALID`, 422) →** hata: "Alıcının takas bağlantısı geçersiz. Alıcıdan yenisi istendi — alıcı yeni bağlantıyı kaydettiğinde tekrar deneyebilirsiniz." Geçici: buton yeniden aktif kalır; alıcı tarafında `BuyerTradeUrlNotice` açılır (aşağıda)
> - **Alıcının teklif listesi okunamadı (`STEAM_UNAVAILABLE`) →** mevcut Steam hatası: "Steam'e ulaşılamadı, lütfen tekrar deneyin"; ödemeden önce olduğu için tekrar denenir
> - **Alıcı MA aktif değil →** bilgi bildirimi, işlem beklemede kalır
> - **Alıcı envanteri gizli →** işlem ilerler ama uyarı gösterilir (`InventoryHiddenNotice`, `transactionDetail.inventoryHidden.seller`; T172m metni): "Alıcının Steam envanteri herkese kapalı. Teslimatı alıcının takas teklifi listesinden izliyoruz; bu liste okunamazsa teslimat alıcının "Teslim Aldım" onayıyla kaydedilir." **T172m düzeltmesi:** eski metin "teslimatı otomatik doğrulayamayacağız" diyordu; T172g'den beri iz yolu herkese açık envanteri değil teklif listesini okur. Uyarı yalnız herkese açık sınıf tabanı alınamadığında (`buyerInventoryVisible=false`) çıkar; davranış değişmedi. Gizli envanterde teklif listesinin cevabı ölçülmedi (backlog `PrivateInventoryForcesManualPayout`)

##### SELLER_CONFIRMED Durumu

| Alan | Satıcı | Alıcı |
|------|--------|-------|
| Aksiyon alanı | "Hazır olduğunuzu onayladınız. Alıcının ödemesi bekleniyor." | Ödeme bilgileri bölümü (aşağıda detaylı) |
| Countdown | Ödeme timeout'u (C02) | Ödeme timeout'u (C02) |
| İptal | "İşlemi İptal Et" aktif (ödeme gelmediği sürece) | "İşlemi İptal Et" aktif |

**Alıcı — Ödeme Bilgileri Bölümü:**

```
┌──────────────────────────────────┐
│  Ödeme Bilgileri                 │
├──────────────────────────────────┤
│  Ödeme Adresi:                   │
│  ┌──────────────────────────┐    │
│  │ TXyz...full_address      │[📋]│
│  └──────────────────────────┘    │
│                                  │
│  Gönderilecek Tutar: 102 USDT   │
│  Token: USDT (TRC-20)           │
│  Ağ: Tron                       │
│                                  │
│  ⏱ Kalan Süre: [Countdown C02]  │
│                                  │
│  ⚠ Uyarılar:                    │
│  • Sadece USDT (TRC-20) gönderin │
│  • Tam tutarı tek seferde gönderin│
│  • Farklı token göndermeyin      │
│  • Exchange'den gönderim yapmayın │
│    — iade adresinize ulaşamayabilir│
└──────────────────────────────────┘
```

> **Uygulandı (T156):** blok başlığın altında belirgin bir "Ağ: TRON (TRC-20)" / "Ağ: Ethereum (ERC-20)" etiketi taşır (`payment.network` makine değerinden); adres etiketi ağ adını içerir. "Gönderilecek Tutar" `payment.expectedAmount`'un kendisidir; altında fiyat, komisyon ve TRON'da "TRON ağ ücreti" satırı API değerleriyle — istemci toplama yapmaz. Uyarılar: "Yalnız <ağ> ağında USDT gönderin", Ethereum'da ayrıca "Aynı 0x adresi başka EVM ağlarında da bulunur (ör. BSC, Arbitrum, Polygon). Başka bir ağdan gönderilen ödeme bu işleme sayılmaz ve otomatik iade edilmez — destek talebi açmanız gerekir" (08 §3.0 "Yanlış ağ"), "Tam tutarı tek seferde gönderin", "Farklı token göndermeyin"; borsa uyarısı kalktı. Ağ okunamazsa adres gösterilmez, "hiçbir şey göndermeyin" uyarısı çıkar. İşlem bilgileri kutusunda kabulden sonra ağ etiketi ve TRON'da ayrı "TRON ağ ücreti" satırı (Ethereum'da yok); kabulden önce "Kabul edilen ağlar" ve TRON kabul ediliyorsa toplam satırı "Toplam (TRON ağ ücreti hariç)" der.
>
> **Uygulandı (T167 — MASAK):** uyarıların altında "Türkiye'deki bir borsadan ödeyecekseniz" kutusu: (1) USDT önceden hazır olmalı — borsalar aldığınız ya da yatırdığınız kriptoyu harici cüzdana en erken 48 saat sonra, ilk çekimde en az 72 saat sonra gönderir (MASAK Genel Tebliği Sıra No: 29 m. 4/3); (2) sabit değerli kripto çekiminde günlük 3.000 $ / aylık 50.000 $ sınırı, tutar sınırı aşarsa ödeme tek seferde bir Türk borsasından gönderilemez (m. 4/4); (3) alıcı beyanı — alıcı Skinora, adres bu işlemin ödeme adresi; her işlemin ödeme adresi farklıdır (Tedbirler Yönetmeliği m. 24/A-6; depozit işlem başına — 11 §F8 T141(b)); (4) en az 20 karakterlik açıklama (m. 4/5); "kuralları borsanız uygular, hukuki tavsiye değildir" notu ve destek sayfasının `#masak` bölümüne bağlantı. **Kabul formu (CREATED, alıcı):** gönder butonunun üstünde kısa not — USDT'yi şimdiden alın (48/72 saat, günlük 3.000 $) + bağlantı. Kaynak metin karşılaştırması: `Docs/TASK_REPORTS/T167_REPORT.md`.
>
> **F8 hedefi (T156; 02 §4.2, §5, §12.2):** "Token" ve "Ağ" satırları alıcının seçtiği ağı gösterir (TRON TRC-20 ya da Ethereum ERC-20, açık ağ etiketiyle); TRON'da "Gönderilecek Tutar" altında fiyat + komisyon + **TRON ağ ücreti** kırılımı görünür; tutar 2 ondalıklıdır ve beklenen tutarın aynısıdır (T144). "Exchange'den gönderim yapmayın" uyarısı **kalkar** — reddedilen ödemeler artık alıcının iade adresine döner (11 §F8 K9). Yerine **ağ uyarısı** gelir: "Yalnız <ağ> ağında USDT gönderin" (aynı `0x` adresi birçok EVM ağında geçerlidir). Gezgin bağlantısı ağa göre Tronscan / Etherscan.

##### PAYMENT_RECEIVED Durumu

**Bu ekranın en kritik durumu (v3.0).** Beklenen aksiyon platformda değil, **satıcıdadır**: item'ı Steam üzerinden doğrudan alıcıya göndermelidir.

| Alan | Satıcı | Alıcı |
|------|--------|-------|
| Aksiyon alanı | "Ödeme emanete alındı — item'ı şimdi gönderin." + **[Steam'de Trade Offer Gönder]** birincil butonu (alıcının trade URL'ine açılır) + gönderilecek item'ın adı/görseli hatırlatma olarak | "Ödemeniz emanete alındı. Satıcı item'ı gönderiyor." + **[Teslim Aldım]** butonu |
| Countdown | Teslimat timeout'u (C02) | Teslimat timeout'u (C02) |
| İptal | "İşlemi İptal Et" **aktif** — modal'da uyarı: "İptal ederseniz ödeme alıcıya iade edilir ve itibar puanınız etkilenir." | Devre dışı — "Ödeme gönderildiği için iptal edemezsiniz" |

> **[Steam'de Trade Offer Gönder] (v3.0):** `https://steamcommunity.com/tradeoffer/new/?partner=…&token=…` adresine yeni sekmede açılır. **Item önceden seçili gelmez** — Steam arayüzünde item seçimini satıcı yapar. Buton altında hatırlatma: "Yalnızca işlemdeki item'ı gönderin; farklı bir item gönderirseniz teslimat doğrulanmaz."
>
> **[Teslim Aldım] (v3.0):** Alıcı item'ın envanterine geçtiğini onaylar → işlem anında `ITEM_DELIVERED`'a geçer. Onay geri alınamaz olduğu için tıklamadan önce doğrulama modal'ı gösterilir (T172m metni, `transactionDetail.actions.paymentReceived.buyer.confirmModal.body`): "Eşyayı Steam envanterinizde gördüğünüzü onaylıyor musunuz? Onayınız teslimi kaydeder; ödeme satıcıya hemen gitmez. Ödeme, Steam'in takas koruması bitip eşyanın sizde kaldığı doğrulandıktan sonra yapılır. Bu onay geri alınamaz." **T172m düzeltmesi:** eski metin "Onayladığınızda ödeme satıcıya aktarılacak" diyordu; kod öyle çalışmıyor — onay `ITEM_DELIVERED` + ödeme uygunluk zamanı damgalar, ödeme iz mutabakatı geçince yapılır (02 §4.5.1, T172g). Düğme **ikincil** görünümdedir (birincil değil) ve yanında kısa ipucu durur (`ctaHint`): "Çoğu işlemde teslimi Skinora kendisi doğrular. Eşya envanterinize geldiği hâlde bu sayfa hâlâ teslimat bekliyorsa basın; onay geri alınamaz." Alıcı onaylamazsa arka planda envanter kanıtı da teslimatı doğrulayabilir (02 §9.2) — buton tek yol değildir.
>
> **İptal asimetrisi:** Bu durumda satıcı iptal edebilir ama alıcı edemez (02 §7). Sebep: alıcının parası emanettedir ve satıcı göndermekten vazgeçebilmelidir; kapatılsaydı satıcı hiçbir şey yapmayıp timeout'u bekler, alıcı parasına daha geç kavuşurdu.

##### ITEM_DELIVERED Durumu

| Alan | Satıcı | Alıcı |
|------|--------|-------|
| Aksiyon alanı | "Item teslim edildi. Ödemeniz **en erken {tarih}** tarihinde yapılacak." + kısa açıklama (tarih `PayoutEligibleAt`, tahmindir — aşağıdaki not; T172g doğrulama tur 2, S3) | "Item'ınız teslim edildi!" + koruma bilgisi |
| Countdown | Mutabakat süresi — gün/saat cinsinden geri sayım | — |

> **Mutabakat süresi gösterimi (v3.0):** Bu durumda işlem en az 7 gün açık kalır (02 §4.5.1; T172g öncesi 8 gün; ödeme tarihi koruma bitişine ve iki görüşe bağlı olduğundan gösterilen tarih tahminidir — kesin an koruma bittiğinde belli olur). Kullanıcı neden beklediğini anlamalı, aksi hâlde "param neden gelmedi?" destek yükü doğar.
>
> - **Satıcıya:** "Steam, trade'leri 7 gün boyunca geri alınabilir tutuyor. Ödemeniz bu süre kapandıktan sonra, item'ın alıcıda kaldığı doğrulanarak yapılacak." + en erken ödeme tarihi ("en erken" ifadesiyle; kesin tarih gibi yazılmaz)
> - **Alıcıya:** "Satıcı koruma süresi içinde takası geri alırsa ödeme satıcıya gönderilmez; durum incelenir ve kararı ekibimiz verir." — alıcı için bu bir **güvence** mesajıdır, uyarı değil (T172i Orta 19: otomatik iade kapalıyken — `settlement.reversal_auto_refund_enabled` = false — "paranız iade edilir" vaadi kaldırıldı)
> - Geri sayım gün ve saat cinsinden gösterilir (dakika hassasiyeti gereksiz)
> - Ödeme öncesi son kontrol başarısız olursa (trade geri alınmışsa) işlem REFUNDED'a geçer; her iki tarafa açıklayıcı bildirim gider
>
> **Uygulandı (T167 — MASAK):** satıcı görünümünde ödemenin çıkacağı adres gösterilir — "Skinora ödeme gönderim adresi (<ağ>)" + kopyala; Türk borsası göndericiyi sorarsa gönderici Skinora'dır, Skinora'nın ödemeleri her ağda hep aynı adresten (o ağın sıcak cüzdanı) çıkar (Tedbirler Yönetmeliği m. 24/A-6). Adres `GET /platform/payout-sources`'tan (07 §10.3) okunur; okunamazsa "ödeme geldiğinde göndericiyi işlem hash'inden görebilirsiniz" yazar. Aynı kutu COMPLETED ödeme özetinin altında da vardır.

##### COMPLETED Durumu

| Alan | Satıcı | Alıcı |
|------|--------|-------|
| Aksiyon alanı | Ödeme özeti (aşağıda) | "İşlem başarıyla tamamlandı." |
| Ek bilgi | Blockchain tx hash (satıcıya gönderilen ödeme) | — |

**Satıcı — Ödeme Özeti (COMPLETED):**

> **Not:** Komisyon alıcı tarafından fiyata ek olarak ödenir — satıcının alacağından düşülmez (bkz. 02 §5). Gas fee ise önce komisyondan karşılanır; komisyonun admin tarafından belirlenen eşiğini (%10 varsayılan) aşan kısım satıcının alacağından kesilir (bkz. 02 §4.7). Gas fee tutarı gönderim öncesi zincirden hesaplanır (08 §3.1a); aşağıdaki 0.50 bir örnek değerdir — hesaplama yapılamadığında kullanılan fallback ayarına denk gelir, tipik gerçek değer delege enerji yeterliyken 0'a iner.

```
┌──────────────────────────────────┐
│  Ödeme Özeti                     │
├──────────────────────────────────┤
│  Item Fiyatı:       100.00 USDT  │
│  Gas Fee (sizden):   -0.30 USDT  │
│  ──────────────────────────────  │
│  Net Ödeme:          99.70 USDT  │
│                                  │
│  Gas Fee Detay:                  │
│   Toplam gas fee:    0.50 USDT   │
│   Komisyondan:      -0.20 USDT   │
│   Sizden kesilen:    0.30 USDT   │
│                                  │
│  Gönderim Adresi: TXyz...abc     │
│  TX Hash: abc123... [📋]         │
│  Gönderim Tarihi: 2026-03-14     │
└──────────────────────────────────┘
```

**Varyant — Gas fee tamamen komisyondan karşılandığında:**

```
┌──────────────────────────────────┐
│  Ödeme Özeti                     │
├──────────────────────────────────┤
│  Item Fiyatı:       100.00 USDT  │
│  ──────────────────────────────  │
│  Net Ödeme:         100.00 USDT  │
│                                  │
│  Gönderim Adresi: TXyz...abc     │
│  TX Hash: abc123... [📋]         │
│  Gönderim Tarihi: 2026-03-14     │
└──────────────────────────────────┘
```

##### CANCELLED_* Durumları

| Alan | Satıcı | Alıcı |
|------|--------|-------|
| Aksiyon alanı | İptal bilgisi (sebep, tür) | İptal bilgisi (sebep, tür) |
| İade bilgisi (CANCELLED_TIMEOUT, ödeme sonrası) | "Item'ı zamanında göndermediniz; ödeme alıcıya iade edildi" — item sizde kaldı, iade edilecek bir eşya yoktur | İade özeti: orijinal tutar (fiyat + komisyon; TRON'da + ağ ücreti satırı — 02 §4.6), gas fee kesintisi, net iade tutarı, tx hash |
| İade bilgisi (CANCELLED_TIMEOUT, ödeme öncesi) | İade yok — para gönderilmedi, item sizde kaldı | — |
| İade bilgisi (CANCELLED_SELLER/BUYER, ödeme sonrası) | "Ödeme alıcıya iade edildi" bilgisi | İade özeti: orijinal tutar (fiyat + komisyon; TRON'da + ağ ücreti satırı — 02 §4.6), gas fee kesintisi, net iade tutarı, tx hash |
| İade bilgisi (CANCELLED_ADMIN) | Ödeme alınmışsa iade bilgisi gösterilir (fiyat + komisyon (+ TRON'da ağ ücreti satırı — 02 §4.6) − gas fee, tx hash) | Aynı |
| Ek bilgi (CANCELLED_ADMIN) | "İşleminiz admin tarafından reddedildi" + admin notu (varsa) | Aynı |

##### FLAGGED Durumu

| Alan | Satıcı | Alıcı |
|------|--------|-------|
| Banner | Turuncu: "İşleminiz incelemeye alındı. Sonuç size bildirilecektir." | Aynı |
| Aksiyonlar | Tümü devre dışı | Tümü devre dışı |
| Countdown | Donduruldu (C02 frozen state) | Donduruldu |

##### EMERGENCY_HOLD Durumu

| Alan | Satıcı | Alıcı |
|------|--------|-------|
| Banner | Kırmızı-Turuncu: "İşleminiz inceleme nedeniyle geçici olarak donduruldu. Süreç hakkında bilgilendirileceksiniz." | Aynı |
| Aksiyonlar | Tümü devre dışı | Tümü devre dışı |
| Countdown | Donduruldu (C02 frozen state) — "Süre donduruldu" etiketi gösterilir | Donduruldu |
| Timeline | "İşlem admin tarafından donduruldu" girişi (tarih, hold sebebi gösterilmez — güvenlik) | Aynı |

##### Suspended Session Override (tüm state'ler — S05 ve S07 ortak)

**Suspended Header:** Askıya alınmış oturumda global header yalnızca güvenli öğeleri gösterir: Logo (→ S05), Dil seçici (C10), Destek linki, Çıkış butonu. Korumalı navigasyon girişleri gizlenir: Bildirimler (S11), Profil (S08), Ayarlar (S10). Tıklama ile erişim denemesi → S03d'ye redirect.

**S07'de:** Tüm aksiyonlar devre dışı/gizli: "Kabul Ediyorum", "İşlemi İptal Et", "İtiraz Et", "Ödeme Sorunu Bildir", adres "Değiştir" linki. Üstte turuncu banner: "Hesabınız askıya alınmıştır. İşlem detaylarını görüntüleyebilirsiniz ancak aksiyon alamazsınız." İşlem bilgileri, timeline, countdown salt okunur görüntülenir.

#### S07 — Takas Bağlantısı Uyarısı ve Formu: `BuyerTradeUrlNotice` (T172g, 07 §7.6c)

Steam alıcının işleme kayıtlı takas bağlantısını reddettiğinde (alıcı bağlantısını Steam'de yeniden üretmiştir) platform alıcının teklif listesini okuyamaz; teslim denetimi ve satıcının ödemesi alıcı yenisini kaydedene dek bekler (03 §3.5a).

**Görünürlük:** yalnız **alıcı** görünümünde, işlem detay yanıtında `buyerTradeUrlInvalidSince` doluyken (sunucu, uç noktanın reddedeceği durumlarda alanı bastırır: yalnız ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED). State'e göre birincil aksiyonun **üstünde** durur (aksiyonun beklediği şeyi engellediği için); suspended oturumda form devre dışıdır (Suspended Session Override).

```
┌───────────────────────────────────────────────┐
│  ⚠ Steam takas bağlantınız artık çalışmıyor   │
│  Steam bu işlem için verdiğiniz takas         │
│  bağlantısını reddetti; büyük olasılıkla      │
│  bağlantınızı yenilediniz. Yeni bağlantınızı  │
│  aşağıya kaydedin; kaydedene dek teslim       │
│  denetimi ve satıcının ödemesi bekler.        │
│                                               │
│  Yeni Steam takas bağlantısı                  │
│  [ https://steamcommunity.com/tradeoffer/… ]  │
│  Bağlantıyı Steam gizlilik ayarlarınızın      │
│  altındaki "Üçüncü Taraf Siteler" bölümünde   │
│  bulabilirsiniz: Steam takas ayarlarını aç    │
│                                               │
│  [Takas bağlantısını kaydet]                  │
└───────────────────────────────────────────────┘
```

- Tek metin alanı + gönder butonu; alan boşken ya da kayıt sürerken buton devre dışı ("Kaydediliyor..."); başarıda alan temizlenir, işlem yeniden çekilir (uyarı kendiliğinden kalkar)
- **Profil ayarlarındaki takas bağlantısı bölümü (S08/S10) değildir:** o profile yazar, bu form işleme yazar; ikisi karıştırılmaz
- Hata mesajları (`transactionDetail.actions.buyerTradeUrlInvalid.errors.*`), `PUT /transactions/:id/buyer-trade-url` yanıtının kodundan:
  - `INVALID_TRADE_URL` (400/422): "Bu, kendi hesabınıza ait geçerli bir Steam takas bağlantısı değil. Bağlantıyı Steam'den yeniden kopyalayın."
  - `MOBILE_AUTHENTICATOR_REQUIRED`: "Item'ı alabilmeniz için hesabınızda Steam Mobile Authenticator aktif olmalı."
  - `STEAM_UNAVAILABLE`: "Bağlantıyı denetlemek için Steam'e ulaşılamadı. Lütfen biraz sonra tekrar deneyin."
  - `INVALID_STATE_TRANSITION`, `TRANSACTION_ON_HOLD`, `TRANSACTION_ROWVERSION_MISMATCH`, `NOT_A_PARTY` ve diğer her kod için genel "Takas bağlantısı kaydedilemedi. Lütfen tekrar deneyin."
- Satıcı bu uyarıyı görmez; satıcıya yalnız hazırlık onayında `BUYER_TRADE_URL_INVALID` hatası (yukarıda ACCEPTED) ve teslim bağlantısının güncellenmesi yansır

#### S07 — Ödeme Edge Case Gösterimleri

| Senaryo | Alıcı Görünümü |
|---------|----------------|
| Eksik tutar gönderildi | Uyarı banner: "Eksik tutar gönderildi (X USDT). Ödemeniz iade edildi. Lütfen doğru tutarı gönderin: Y USDT" |
| Fazla tutar gönderildi | Bilgi banner: "Fazla tutar gönderildi. Z USDT iade edildi. İşlem devam ediyor." |
| Yanlış token gönderildi | **F8 hedefi (T156):** metindeki ağ etiketi alıcının seçtiği ağı gösterir (TRC-20 / ERC-20). **Uygulandı (T156)**; iade işlem hash'i ağın gezginine (Tronscan / Etherscan) bağlanır. Uyarı banner: "Yanlış token gönderildi. İade edildi. Lütfen USDT (TRC-20) gönderin." |
| Gecikmeli ödeme (iptal sonrası) | CANCELLED state'te bilgi: "Gecikmeli ödemeniz tespit edildi ve iade edildi." + tx hash |

#### S07 — Dispute Gösterimi

Dispute aktifken işlem detay sayfasında ek bir bölüm gösterilir:

```
┌──────────────────────────────────┐
│  ⚠ Aktif İtiraz                  │
├──────────────────────────────────┤
│  Tür: Ödeme itirazı              │
│  Durum: Otomatik kontrol yapıldı │
│  Sonuç: "Blockchain üzerinde     │
│   ödeme bulunamadı"              │
│                                  │
│  [TX Hash Gir]  [Admin'e İlet]   │
└──────────────────────────────────┘
```

#### S07 — Conditional Buton Kuralları

| Buton | Görünür Olma Koşulu | Aktif Olma Koşulu |
|-------|--------------------|--------------------|
| "Kabul Ediyorum" | Alıcı + CREATED | Steam ID eşleşiyor (veya açık link) + geçerli iade adresi mevcut (profil veya işlem bazlı) + alıcının refund-address cooldown'u aktif değil (cüzdan değişikliği sonrası bekleme süresi — 03 §9.2). Not: iptal cooldown'u yalnızca yeni işlem başlatmayı etkiler, kabul etmeyi etkilemez |
| "İşlemi İptal Et" | Satıcı veya alıcı + aktif state | Ödeme gönderilmemiş |
| "İtiraz Et" | Alıcı + SELLER_CONFIRMED/PAYMENT_RECEIVED/ITEM_DELIVERED | Aktif dispute yok VE aynı türde daha önce çözülmüş dispute yok (bkz. 02 §10.2) |
| "Göndermeye Hazırım" | Satıcı + ACCEPTED | v3.0 — hazırlık onayı (03 §2.3) |
| "Teslim Aldım" | Alıcı + PAYMENT_RECEIVED | v3.0 — teslim onayı (03 §3.5) |
| "Admin'e İlet" | Dispute sonucu gösterildikten sonra | — |

**Cooldown Karar Matrisi (03 §9.2, 02 §12.3):**

| Cooldown Türü | Yeni İşlem Başlat (S06) | İşlem Kabul Et (S07) | ACCEPTED+ Aktif İşlem |
|---------------|------------------------|---------------------|----------------------|
| Satıcı payout-address cooldown | Engellenir | Satıcı olarak etkisiz (alıcı aksiyonu). Mevcut CREATED davet satıcının eski adresiyle snapshot'lanmıştır — alıcı kabul edebilir, eski adresle devam eder | Eski adresle devam eder (snapshot prensibi — 02 §12.3) |
| Alıcı refund-address cooldown | Engellenir | Engellenir (alıcı yeni iade adresiyle kabul edemez) | Eski adresle devam eder (snapshot prensibi) |
| İptal cooldown'u | Engellenir | Etkilenmez | Etkilenmez |

---

### 7.4 S08 — Profil (Kendi)

**Amaç:** Kullanıcının kendi profil bilgilerini ve cüzdan adresini yönetmesi.

**Erişim:** Giriş yapmış kullanıcı.

**Bilgi Hiyerarşisi:**

1. **Profil Başlığı**
   - Steam avatar (büyük)
   - Kullanıcı adı
   - Steam ID (kopyalanabilir, C12)
   - Platformdaki hesap yaşı

2. **İtibar Skoru**
   - Genel skor (sayısal veya yıldız)
   - Detay:
     - Tamamlanan işlem sayısı
     - Başarılı işlem oranı (%)
     - İptal oranı (%)

3. **Cüzdan Adresleri**

   **T167 — MASAK:** "Satıcı Ödeme Adresi" bölümünde, ağ satırlarının üstünde Skinora'nın her ağdaki ödeme gönderim adresi (07 §10.3) ve borsaya gönderici beyanı notu gösterilir — satıcı ilk ödeme gelmeden beyanını hazırlayabilsin.

   **T156 — ağ başına (02 §12.1–§12.2, 03 §9.1):** her iki bölüm de her ağ (TRON, Ethereum) için ayrı bir satır taşır: ağ etiketi, o ağın adresi (maskeli + "Tüm Adresi Göster"), kendi "Adres Ekle / Adresi Değiştir" butonu. Steam yeniden doğrulaması kullanıcının **o türde herhangi bir ağda** adresi varsa istenir — değişiklikte ve **yeni bir ağdaki ilk adreste** de (11 §F8 T146 kararı xv); yalnız o türdeki ilk adres doğrulamasızdır. Doğrulama dönüşü hangi ağ için başlatıldıysa (`walletNetwork`) o satırın giriş alanı açılır. Adresler sunucunun gösterim biçimiyle (Ethereum EIP-55) gösterilir. Profil ağları `supportedNetworks` ile süzülmez — adres kaydı ağ erişilebilirliğine bağlı değildir.

   **Satıcı Ödeme Adresi** (satıcı olarak ödeme almak için):
   - Mevcut adres (kısmen maskeli gösterim: `TXyz...abc`)
   - "Tüm Adresi Göster" toggle
   - "Adresi Değiştir" butonu → ek doğrulama akışı (aşağıda)
   - Henüz adres yoksa: C11 (Wallet Address Input) + "Kaydet" butonu

   **Alıcı İade Adresi** (alıcı olarak iade almak için):
   - Aynı yapı: mevcut adres (maskeli), "Tüm Adresi Göster" toggle, "Adresi Değiştir" butonu
   - Henüz adres yoksa: C11 (Wallet Address Input) + "Kaydet" butonu
   - Bilgi notu: "İade adresi olmadan işlem kabul edemezsiniz"

4. **Hızlı Linkler**
   - "Hesap Ayarları" → S10
   - "İşlem Geçmişi" → S05

**Cüzdan Adresi Değişikliği Akışı:**
1. "Adresi Değiştir" tıkla
2. Steam ile tekrar doğrulama istenir (re-auth)
3. Kullanıcı Steam onayını tamamlar
4. Yeni adres giriş alanı açılır (C11)
5. Onay adımı: "Bu adres doğru mu?"
6. Kaydet
7. Uyarı notu: "Aktif işlemleriniz mevcut eski adresle tamamlanacaktır."

---

### 7.5 S09 — Profil (Başkası — Public)

**Amaç:** Başka bir kullanıcının public profil bilgilerini görüntülemek.

**Erişim:** Herkese açık (giriş zorunlu değil).

**Bilgi Hiyerarşisi:**

1. **Profil Başlığı**
   - Steam avatar
   - Kullanıcı adı
   - Platformdaki hesap yaşı

2. **İtibar Skoru**
   - Genel skor
   - Tamamlanan işlem sayısı
   - Başarılı işlem oranı (%)

**Gösterilmeyenler:**
- Cüzdan adresi
- İptal oranı detayı
- Steam ID (tam)
- Ayarlar veya düzenleme butonları

---

### 7.6 S10 — Hesap Ayarları

**Amaç:** Bildirim tercihleri, bağlı hesaplar, dil tercihi, hesap silme/deaktif.

**Erişim:** Giriş yapmış kullanıcı.

**Bölümler:**

#### Bildirim Tercihleri

| Kanal | Kontrol | Not |
|-------|---------|-----|
| Platform içi | Her zaman açık (devre dışı bırakılamaz) | — |
| Email | Toggle + email adresi input | Email doğrulama gerekli |
| Telegram | Toggle + bağlantı durumu | Bağlı değilse "Bağla" butonu |
| Discord | Toggle + bağlantı durumu | Bağlı değilse "Bağla" butonu |

#### Bağlı Hesaplar

| Hesap | Durum | Aksiyon |
|-------|-------|---------|
| Telegram | Bağlı / Bağlı Değil | "Bağla" → bot link + doğrulama kodu |
| Discord | Bağlı / Bağlı Değil | "Bağla" → Discord OAuth |

**Telegram bağlama akışı:**
1. "Bağla" tıkla
2. Platform bir doğrulama kodu gösterir
3. Telegram bot linkine yönlendirilir
4. Kullanıcı bot'a kodu gönderir
5. Platform doğrular → "Bağlandı" durumuna geçer

#### Dil Tercihi

- Dropdown: EN | 中文 | ES | TR
- Değişiklik anında kaydedilir

#### Hesap Yönetimi

**Hesabı Deaktif Et:**
1. "Hesabı Deaktif Et" butonu (gri)
2. Aktif işlem kontrolü → varsa hata mesajı
3. Onay modal: "Hesabınız deaktif edilecek. Tekrar giriş yaparak aktif edebilirsiniz."
4. "Deaktif Et" + "Vazgeç"

**Hesabı Sil:**
1. "Hesabı Sil" butonu (kırmızı)
2. Aktif işlem kontrolü → varsa hata mesajı
3. Ciddi uyarı modal: "Bu işlem geri alınamaz. Tüm kişisel verileriniz silinecek. İşlem geçmişiniz anonim olarak saklanacaktır."
4. Onay: Kullanıcı "SİL" yazarak onaylar (input confirmation)
5. "Hesabı Sil" + "Vazgeç"

---

### 7.7 S11 — Bildirimler

**Amaç:** Tüm platform bildirimlerini listelemek.

**Erişim:** Giriş yapmış kullanıcı.

**Bilgi Hiyerarşisi:**

1. **Üst bar:** "Tüm Bildirimleri Okundu İşaretle" linki
2. **Bildirim listesi** (kronolojik, en yeni üstte)

**Bildirim Satırı:**
- Okunmamış göstergesi (mavi nokta)
- Bildirim ikonu (türe göre)
- Bildirim metni
- Zaman damgası (göreli: "5 dk önce", "2 saat önce", "dün")
- Tıklanabilir → ilgili ekrana yönlendirir (genellikle S07)

**Bildirim Türleri ve İkonları:**

| Tür | İkon | Örnek |
|-----|------|-------|
| İşlem güncellemesi | 🔄 | "Alıcı işlemi kabul etti" |
| Ödeme | 💰 | "Ödeme doğrulandı" |
| Uyarı | ⚠ | "Süreniz dolmak üzere" |
| Tamamlanma | ✅ | "İşlem tamamlandı" |
| İptal | ❌ | "İşlem iptal oldu" |
| Flag | 🔍 | "İşleminiz incelemeye alındı" |

**State'ler:**

| State | Görünüm |
|-------|---------|
| Bildirim yok | Empty state (C13): "Bildiriminiz yok" |
| Yeni bildirimler var | Okunmamışlar üstte, vurgulu |
| Yükleniyor | Skeleton (C14) |

**Pagination:** C16 — sayfa başına 20 bildirim.

---

## 8. Admin Ekranları

### 8.1 S12 — Admin Dashboard

**Amaç:** Admin'in platform durumunu tek bakışta görmesi.

**Erişim:** Admin rolü olan kullanıcılar.

**Layout:**

```
┌──────────────────────────────────────────────┐
│  Admin Header: Logo | Admin Adı | Çıkış      │
├──────────────────────────────────────────────┤
│  Sol Menü         │  Dashboard İçeriği        │
│  ┌─────────────┐  │                           │
│  │ Dashboard    │  │  ┌─────┐ ┌─────┐ ┌─────┐│
│  │ Flag'ler     │  │  │Aktif│ │Flag │ │Günlük││
│  │ İşlemler     │  │  │ 42  │ │ 5   │ │ 128 ││
│  │ Ayarlar      │  │  └─────┘ └─────┘ └─────┘│
│  │ Roller       │  │                           │
│  │ Audit Log    │  │                           │
│  │              │  │                           │
│  │              │  │  Son Flag'lenmiş İşlemler │
│  │              │  │  (son 5, tablo)           │
│  └─────────────┘  │                           │
└──────────────────────────────────────────────┘
```

**Özet Kartları:**

| Kart | Değer | Tıklanabilir |
|------|-------|--------------|
| Aktif İşlemler | Toplam sayı | → S15 (aktif filtre) |
| Bekleyen Flag'ler | Sayı (kırmızı badge — acil) | → S13 |
| Günlük Tamamlanan | Sayı | → S15 (bugün filtre) |
| Haftalık Tamamlanan | Sayı | → S15 (bu hafta filtre) |

**Son Flag'lenmiş İşlemler:**
- Son 5 flag (tablo: ID, tür, tarih, durum)
- "Tümünü Gör" linki → S13

---

### 8.2 S13 — Flag Kuyruğu

**Amaç:** Flag'lenmiş işlemleri listelemek ve filtrelemek.

**Erişim:** Admin (flag görüntüleme yetkisi).

**İçerik:**

**Filter Bar (C17):**
- Flag kategorisi: Tümü / İşlem Flag'leri / Hesap Flag'leri
- Flag türü: Tümü / Fiyat Sapması / Yüksek Hacim / Anormal Davranış / Çoklu Hesap / Sanctions Match (02 §14.0, §21.1)
- Durum (kategori duyarlı):
  - İşlem flag'leri: Bekliyor / Devam Etti / İptal Edildi
  - Hesap flag'leri: Bekliyor / Kaldırıldı / Askıya Alındı / Hold Uygulandı
- Tarih aralığı

**Tablo Kolonları — İşlem Flag'leri:**

| Kolon | Açıklama |
|-------|----------|
| İşlem ID | Tıklanabilir → S14 |
| Flag Türü | Fiyat Sapması / Yüksek Hacim / Anormal Davranış |
| Kullanıcı | Satıcı adı + avatar |
| Item | Item adı (kısa) |
| Tutar | Fiyat + stablecoin |
| Piyasa Fiyatı | Referans fiyat (fiyat sapması flag'i için) |
| Tarih | Oluşturulma tarihi |
| Durum | Bekliyor / Devam Etti / İptal Edildi |

**Tablo Kolonları — Hesap Flag'leri:**

| Kolon | Açıklama |
|-------|----------|
| Kullanıcı | Kullanıcı adı + avatar → S20 |
| Flag Türü | Çoklu Hesap / Anormal Davranış / Sanctions Match |
| Sinyal Detayı | Eşleşen adres, IP/cihaz bilgisi (kısa) |
| İlişkili Hesaplar | Eşleşen diğer hesap sayısı |
| Aktif İşlem Sayısı | Kullanıcının mevcut aktif işlem sayısı |
| Tarih | Flag oluşturulma tarihi |
| Durum | Bekliyor / Kaldırıldı / Askıya Alındı / Hold Uygulandı |

**Sıralama:** Varsayılan olarak en yeni üstte. Kolon başlıkları tıklanarak sıralama değiştirilebilir.

**Pagination:** C16

**Bekleyen flag sayısı:** Sayfa başlığında vurgulu gösterilir: "Flag Kuyruğu (5 bekleyen)"

---

### 8.3 S14 — Flag Detay / İnceleme

**Amaç:** Tek bir flag'lenmiş işlemi incelemek ve karar vermek.

**Erişim:** Admin (flag yönetim yetkisi).

**Bilgi Hiyerarşisi:**

1. **Flag Bilgisi**
   - Flag türü (badge)
   - Flag sebebi detayı:
     - Fiyat sapması: "Girilen fiyat: 100 USDT, Piyasa fiyatı: 50 USDT, Sapma: %100"
     - Yüksek hacim: "Son 24 saatte X işlem, toplam Y USDT"
     - Anormal davranış: Tespit edilen patern açıklaması
     - Çoklu hesap: "Aynı cüzdan adresi: TXyz...abc — Hesap A, Hesap B" veya "Aynı IP/cihaz: Hesap A, Hesap B"

2. **İşlem Detayları**
   - İşlem ID, durum, oluşturulma tarihi
   - Item (C03 Detailed)
   - Fiyat, stablecoin, timeout

3. **Taraf Bilgileri**
   - **Satıcı:** Avatar, ad, skor, işlem sayısı, hesap yaşı, son işlemler → S20 linki
   - **Alıcı:** Aynı bilgiler (alıcı belirlendiyse)
   - İki taraf arasındaki geçmiş işlem sayısı (wash trading göstergesi)

4. **Aksiyon Alanı**

```
┌──────────────────────────────────┐
│  Admin Notu (opsiyonel textarea) │
├──────────────────────────────────┤
│  [İşleme Devam Et ✓] [İptal Et ✗]│
│  (yeşil)               (kırmızı) │
└──────────────────────────────────┘
```

**İşleme Devam Et** (eski: Onayla): Flag yanlış alarm — işlem flag'lenmeden önceki durumuna döner ve normal akışla devam eder. Taraflara bildirim gider.
**İptal Et** (eski: Reddet): Flag doğrulanmış — işlem iptal edilir, taraflara bildirim gider.

Her iki aksiyonda onay modal'ı: "Bu işlemi [devam ettirmek/iptal etmek] istediğinize emin misiniz?"

> **Terminoloji notu:** Buton isimleri işlem sonucunu yansıtır, flag kararını değil. "Devam Et" = flag false positive, "İptal Et" = fraud doğrulandı.

#### S14 — Hesap Flag Varyantı

S13'te hesap flag'i seçildiğinde S14 farklı bir layout gösterir:

**İçerik:**
1. **Flag Bilgisi:** Flag türü (Çoklu Hesap / Anormal Davranış / Sanctions Match), sinyal detayı (eşleşen adresler, IP/cihaz bilgisi, sanctions match için: eşleşen cüzdan adresi + yaptırım listesi kaynağı)
2. **Kullanıcı Bilgileri:** Avatar, ad, skor, işlem sayısı, hesap yaşı → S20 linki
3. **İlişkili Hesaplar:** Eşleşen diğer hesaplar listesi (tıklanabilir → S20)
4. **Aktif İşlemler:** Kullanıcının mevcut aktif işlem sayısı ve listesi

**Aksiyon Alanı:**

```
┌────────────────────────────────────────────┐
│  Admin Notu (opsiyonel textarea)            │
├────────────────────────────────────────────┤
│ [Flag Kaldır ✓] [Askıya Al ⚠] [Hold ⛔]   │
│ (yeşil)         (turuncu)      (kırmızı)   │
└────────────────────────────────────────────┘
```

**Flag Kaldır:** False alarm — kullanıcı kısıtlamaları kalkar, fon akışı aksiyonları tekrar aktif olur.
**Askıya Al:** Hesap askıya alınır — kullanıcı fon akışı aksiyonlarını kullanamaz (S03d kısıtlı oturum). Mevcut aktif işlemlerin otomatik/Steam-side adımları (ödeme doğrulama, trade offer gönderimi vb.) devam eder. Ancak kullanıcı aksiyonu gerektiren adımlarda (ödeme gönderme, trade offer kabul, işlem kabul) kullanıcı platform tarafında aksiyon alamaz — bu adımlar timeout'a düşer veya Steam tarafında bağımsız ilerler. Admin, gerekirse aktif işlemlere ayrıca EMERGENCY_HOLD uygulayabilir.
**Aktif İşlemleri Hold'a Al:** Kullanıcının tüm aktif işlemlerine EMERGENCY_HOLD uygulanır (yüksek risk durumlarında — 03 §8.8).

---

### 8.4 S15 — İşlem Listesi & Arama

**Amaç:** Tüm işlemleri listelemek, filtrelemek, aramak.

**Erişim:** Admin (işlem görüntüleme yetkisi).

**Filter Bar (C17):**
- Durum: Tümü / Aktif / Tamamlanan / İptal / Flag'lenmiş / Mutabakat kararı bekleyen *(T172l — mutabakatı admin'e eskale edilmiş ve henüz karara bağlanmamış işlemler: ITEM_DELIVERED, `SettlementEscalatedAt` dolu, doğrulanmamış ve geri alınmamış; hold'da ya da dispute'lu olanlar da listelenir — karar hâlâ bekleniyor. Açık vakalar için DEPLOY_RUNBOOK §I.3'teki SQL'in yerini alır; o SQL yalnız kapanmış vakaların sayımı için kalır)*
- Tarih aralığı: Başlangıç — Bitiş
- Kullanıcı: Steam ID veya kullanıcı adı (arama)
- Tutar aralığı: Min — Max
- Stablecoin: USDT / USDC / Tümü
- Ağ: TRON / Ethereum / Tümü *(T157 — uygulandı; kabulden önceki ilan ağsızdır, bu süzgeçle gelmez. Stablecoin süzgeci kalktı sayılmadı: K2 sonrası yeni işlem yalnız USDT'dir ama eski USDC işlemleri veritabanında durur — öneriyle kaydedildi, ⚠)*

**Tablo Kolonları:**

| Kolon | Açıklama |
|-------|----------|
| İşlem ID | Tıklanabilir → S16 |
| Item | Görsel (küçük) + ad |
| Fiyat | Tutar + stablecoin |
| Ağ *(T157)* | `TRON (TRC-20)` / `Ethereum (ERC-20)`; kabulden önce "—" |
| Satıcı | Ad + avatar, tıklanabilir → S20 |
| Alıcı | Ad + avatar (varsa), tıklanabilir → S20 |
| Durum | Status badge (C01); mutabakatı admin kararı bekleyen satırda yanında sarı "Karar bekliyor" rozeti *(T172l)* |
| Oluşturulma | Tarih |
| Tamamlanma/İptal | Tarih (varsa) |

**Sıralama:** Kolon başlıklarına tıklanarak. Varsayılan: en yeni üstte.

**Pagination:** C16

---

### 8.5 S16 — İşlem Detay (Admin)

**Amaç:** Tek bir işlemin tam admin görünümü.

**Erişim:** Admin (işlem görüntüleme yetkisi).

**İçerik:**

Başlıkta, `VIEW_MONITORING` yetkisi varsa, "Bu işlemle ilgili ziyaretler" bağlantısı (→ S23, bu işlemle süzülmüş).

S07'deki tüm bilgiler + admin'e özel ek bilgiler:

1. **İşlem Bilgileri** (S07 ile aynı)
   - Item, fiyat, stablecoin, komisyon, taraflar

2. **Durum Geçmişi (Timeline)**
   - Her state değişikliği: tarih/saat + eski durum → yeni durum
   - Örn: "2026-03-14 14:32 — CREATED → ACCEPTED"

3. **Taraf Detayları**
   - Satıcı: Ad, skor, tıklanabilir → S20
   - Alıcı: Ad, skor, tıklanabilir → S20

4. **Ödeme Detayları** (ödeme yapıldıysa)
   - Alıcının gönderdiği tutar
   - Blockchain tx hash (tıklanabilir → explorer; **T157:** işlemin ağına göre Etherscan ya da Tronscan — ağ etiketi detayda gösterilir, ağı olmayan kayıt TRON sayılır)
   - Doğrulama zamanı

5. **Satıcıya Ödeme Detayları** (tamamlandıysa)
   - Brüt tutar, komisyon, gas fee, net tutar
   - Blockchain tx hash
   - Gönderim zamanı

6. **İade Detayları** (iptal olduysa)
   - İade edilen tutar (fiyat + komisyon (+ TRON'da ağ ücreti satırı — 02 §4.6) − gas fee) — item iadesi diye bir kalem yoktur (02 §3.2)
   - İade tx hash'leri

7. **Bildirim Geçmişi**
   - Gönderilen tüm bildirimler: tarih, alıcı, kanal, içerik

8. **Dispute Geçmişi** (varsa)
   - Dispute türü, açılma tarihi, otomatik kontrol sonucu, eskalasyon durumu

9. **Flag Geçmişi** (varsa)
   - Flag türü, tarih, admin kararı, admin notu

10. **Mutabakat** *(T172l — işlem ödeme penceresine girdikten sonra; sağ sütunda, aksiyonların üstünde)*
    - Ödeme uygun zamanı, eskale zamanı (ya da "Eskale edilmedi"), doğrulanma zamanı (ya da "Henüz doğrulanmadı"), kapatan (admin adı + Steam ID ya da "Otomatik kontrol"), geri alma (iade) zamanı (varsa)
    - Gerekçe: kodun Türkçe etiketi + ne anlama geldiği ve neye bakılarak karar verileceği (8 kod: `SETTLEMENT_UNREADABLE`, `_NO_DELIVERY_REFERENCE`, `_AMBIGUOUS_DEPARTURE`, `_REVERSAL_GATED`, `_UNTRACEABLE_ITEM`, `_TRACE_ALREADY_HELD`, `_TRACE_AMBIGUOUS`, `_PROTECTION_OVERDUE`; bilinmeyen kod kendisiyle gösterilir)
    - "Kontrolün kaydı": kontrolün eskalasyon anında yazdığı ayrıntı (07 §9.7 `settlement.escalationDetail`). Gerekçe sonradan güçlendiyse kaydın ilk bulguya ait olduğu yazılır; saklama süresi dolduysa (`retention.outbox_message_days`) "artık yok" yazılır
    - Karar bekleniyorsa sarı "Karar bekliyor" rozeti; düğme gösterilemiyorsa nedeni: acil bekletmede (önce hold kaldırılır), açık itiraz (karar İtirazlar ekranından), yetki yok (`MANAGE_DISPUTES`)

**Aksiyonlar:**
- FLAGGED durumundaysa: yalnızca "İşleme Devam Et" / "İptal Et" butonları gösterilir (S14 terminolojisi). Genel "İşlemi İptal Et" butonu FLAGGED state'te gizlenir — flag resolution aksiyonları ile operasyonel cancel karışmasını önlemek için
- CREATED → PAYMENT_RECEIVED arası aktif state'lerde (FLAGGED hariç — FLAGGED için yukarıdaki flag resolution aksiyonları geçerlidir): "İşlemi İptal Et" butonu (kırmızı) — `CANCEL_TRANSACTIONS` yetkisi gerektirir. Tıklandığında iptal modal'ı açılır: sebep (zorunlu textarea) + iade bilgisi + onay/vazgeç butonları (03 §8.7)
- ITEM_DELIVERED state'inde: "İşlemi İptal Et" butonu görünmez. Bunun yerine "Exceptional Resolution Başlat" butonu (turuncu) — item alıcıya teslim edilmiş, standart iptal uygulanamaz (02 §7)
- *(T172l)* Mutabakat eskale edilmiş ve AD32'nin kabul edeceği durumdaysa (07 §9.7 `adminActions.canClearSettlement`: ITEM_DELIVERED, hold yok, aktif dispute yok, eskale, doğrulanmamış, geri alınmamış) **ve** admin `MANAGE_DISPUTES` yetkisine sahipse (super_admin her zaman): "Satıcı lehine kapat" butonu (yeşil). Tıklandığında onay modal'ı: ne olacağı (depozit süpürülür, ardından satıcı ödemesi kuyruğa girer, işlem ödeme gönderilene kadar ITEM_DELIVERED kalır; para ancak giden ödeme onayıyla çıkar — Cüzdanlar → Onay bekleyen ödemeler; alıcı lehine karar bu butonla değil, alıcının açtığı itiraz üzerinden; kararı geri alan buton yok) + karar gerekçesi (zorunlu, ≥ 10 karakter) + onay/vazgeç. AD32 (07 §9.22b) çağrılır; başarıda detay yenilenir ve "Mutabakat satıcı lehine kapatıldı" yazılır. Hatalar modal içinde Türkçe: 404 işlem bulunamadı, 422 eskale edilmemiş / zaten sonuçlanmış, 409 durum değişti (teslim edildi değil, hold ya da itiraz), 409 `TRANSACTION_CHANGED_CONCURRENTLY` işlem bu arada değişti, hiçbir şey kaydedilmedi (aynı anda gelen ikinci karar, itiraz ya da hold), 400 gerekçe kısa, 403 yetki yok, diğerleri genel mesaj; 404/409/422'de detay arkada yenilenir ve yenilenen detayda düğme artık uygun değilse modal'ın onay butonu kapanır, yerine "artık bu düğmeyle kapatılamaz" yazılır. Oturumdaki admin işlemin satıcısı ya da alıcısıysa (Steam ID) modal'ın başında kırmızı uyarı: "kendi işleminizin mutabakatını kapatıyorsunuz" — ara önlem, buton yine çalışır; görevler ayrılığı kararı açık (DEFERRED_BACKLOG `AdminCanClearOwnSettlement`). "Para ancak giden ödeme onayıyla çıkar" maddesi otomatik gönderim kapısı kapalıyken doğrudur; kapı açılırken (T175) güncellenir. Alıcı lehine karşılığı yoktur (03 §8.8 itiraz yolu)
- Tüm aktif state'lerde: "Emergency Hold Uygula" butonu (sarı) — `EMERGENCY_HOLD` yetkisi gerektirir. Tıklandığında hold modal'ı açılır: sebep (zorunlu textarea) + onay/vazgeç butonları (03 §8.8)
- EMERGENCY_HOLD state'inde: "Hold Kaldır (Devam)" ve "Hold Kaldır (İptal Et)" butonları + hold sebebi ve süresi gösterilir. Otomatik tetiklenen hold'larda (sanctions match) "Auto-Hold — Sanctions Match" etiketi gösterilir. ITEM_DELIVERED'da "İptal Et" → exceptional resolution akışına yönlendirir (03 §8.8)
- Terminal state'lerde (COMPLETED, CANCELLED_*): salt okunur

---

### 8.6 S17 — Parametre Yönetimi

**Amaç:** Platform parametrelerini görüntülemek ve düzenlemek.

**Erişim:** Admin (parametre yönetim yetkisi).

**Yapı:** Kategorize edilmiş parametre grupları. Her parametre inline düzenlenebilir.

#### Timeout Süreleri

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| Alıcı kabul timeout'u | Alıcının işlemi kabul etme süresi | Sayı | Saat |
| Satıcı hazırlık onayı timeout'u | Satıcının hazırlık onayı verme süresi (adım 3) | Sayı | Saat |
| Ödeme timeout — minimum | Satıcının seçebileceği minimum süre | Sayı | Saat |
| Ödeme timeout — maksimum | Satıcının seçebileceği maksimum süre | Sayı | Saat |
| Ödeme timeout — varsayılan | Ön seçili süre | Sayı | Saat |
| Teslimat timeout'u | **Satıcının** item'ı gönderme süresi (adım 6–7) | Sayı | Saat |
| Timeout uyarı eşiği | Süre dolmadan ne zaman uyarı gönderileceği (oran olarak). Aynı eşik C02 countdown timer renk değişimi için de kullanılır | Sayı | % |

> **v3.0 sorumluluk hizalaması (T119 doğrulaması, 2026-08-10):** Teslimat penceresinin sahibi custodial modelde alıcıydı ("alıcı teslim trade offer'ını kabul eder"); P2P'de trade'i satıcı gönderdiği için pencere de sorumluluk da **satıcınındır** (02 §3.1, 06 §3.1). Bu tablo o çevirmeden önce yazılmıştı ve teslimat kutusunu alıcıya atfediyordu. Ayrıca adım 3 artık "satıcı trade offer'ı" değil **hazırlık onayı**dır (03 §2.3). **Kapandı (T123, 2026-08-13):** Bu iki kutuyu besleyen SystemSetting anahtarları da yeniden adlandırıldı — `trade_offer_seller_timeout_minutes` → **`seller_confirm_timeout_minutes`**, `trade_offer_buyer_timeout_minutes` → **`delivery_timeout_minutes`** (06 §8, proje sahibi kararı). Yukarıdaki satır etiketleri zaten uyumluydu; artık anahtar adı da aynı şeyi söylüyor, yani admin panelinde satıcının teslimat penceresini "alıcı" adlı bir kutu yönetmiyor.

#### Komisyon

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| Komisyon oranı | Alıcıdan alınan komisyon | Sayı | % |

#### İşlem Limitleri

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| Minimum işlem tutarı | İzin verilen en düşük fiyat | Sayı | USD |
| Maksimum işlem tutarı | İzin verilen en yüksek fiyat | Sayı | USD |
| Eşzamanlı aktif işlem limiti | Kullanıcı başına | Sayı | Adet |

#### İptal Kuralları

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| İptal limiti | X iptalden sonra cooldown | Sayı | Adet |
| İptal periyodu | İptal sayısının sayıldığı süre | Sayı | Gün |
| Cooldown süresi | Geçici yasak süresi | Sayı | Saat |

#### Yeni Hesap

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| Yeni hesap işlem limiti | İlk N gün içinde max işlem | Sayı | Adet |
| Yeni hesap süresi | Kaç gün "yeni" sayılır | Sayı | Gün |

#### Gas Fee

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| Koruma eşiği | Gas fee komisyonun bu oranını aşarsa karşı taraftan kesilir | Sayı | % |

#### Fraud Tespiti

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| Piyasa fiyatı sapma eşiği | Bu orandan fazla sapma → flag | Sayı | % |
| Yüksek hacim tutarı | Bu tutarı aşan işlem hacmi → flag | Sayı | USD |
| Yüksek hacim periyodu | Hacim sayıldığı süre | Sayı | Saat |

#### Alıcı Belirleme

| Parametre | Açıklama | Tür |
|-----------|----------|-----|
| Açık link (Yöntem 2) | Aktif / Pasif | Toggle |

#### Erişim ve Uyumluluk (02 §21.1)

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| Geo-blocking | Aktif / Pasif | Toggle | — |
| Yasaklı ülke listesi | Engellenen ülke kodları | Liste | ISO 3166 |
| Sanctions screening | Aktif / Pasif | Toggle | — |
| Yaptırımlı adres listesi | Engellenen cüzdan adresleri | Liste | Ağ başına: TRON (T145 ile `TRON`, eski `TRC-20` değeri taşındı) / ETHEREUM (F8 — ekran T156) |
| Minimum yaş | Platform kullanım yaşı | Sayı | Yıl |
| VPN tespiti | Aktif / Pasif (destekleyici sinyal) | Toggle | — |

#### Blockchain Health Check

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| Blockchain health check | Aktif / Pasif | Toggle | — |
| Health check aralığı | Kontrol sıklığı | Sayı | Saniye |
| Otomatik timeout freeze | Health check başarısız olunca otomatik freeze | Toggle | — |

#### Teslimat Doğrulama (T125 — 02 §9.2)

| Parametre | Açıklama | Tür | Birim |
|-----------|----------|-----|-------|
| Envanter kanıtıyla otomatik teslimat onayı | Kapalıyken envanter kanıtı kaydedilir ve gösterilir ama parayı tek başına serbest bırakmaz; alıcının kendi "teslim aldım" onayı etkilenmez | Toggle | — |

> **Launch kapısı — kapalı doğmuş bir toggle.** Seed default'u `false`'tur ve bu bilinçlidir: T122 gerçek bir trade yapamadığı için teslimat gecikmesi, `assetid` rotasyonu ve `Item Certificate` kalıcılığı ölçülemedi. Toggle, ilk gerçek teslimatların kanıtı (06 §3.5a `DeliveryEvidenceCaptures`) bir insan tarafından okunduktan sonra açılır — açma prosedürü ve inceleme soruları `DEPLOY_RUNBOOK` §H'dedir. **Yalnız admin UI'dan açılabilir**; `SKINORA_SETTING_*` env yolu bu satırda çalışmaz (06 §8.9), çünkü kapı bir deploy değişkeni değil bir insan kararıdır.

**Her Parametre Satırı:**
- Parametre adı + açıklama
- Mevcut değer
- "Düzenle" ikonu → inline edit mode
- Kaydet / İptal butonları
- Kaydetme sonrası: toast bildirimi (C09): "Parametre güncellendi"

**Etki Kapsamı Notu:**
- **Yalnızca yeni işlem parametreleri** (timeout süreleri, komisyon oranı, işlem limitleri, iptal kuralları, yeni hesap limiti, gas fee eşiği, fraud eşikleri, alıcı belirleme): Değişiklikler yeni işlemler için geçerli olur, aktif işlemleri etkilemez.
- **Runtime etkili parametreler** (geo-blocking, sanctions screening, yaş kontrolü, blockchain health check): Değişiklikler anında aktif olur, mevcut oturumları ve aktif işlemleri de etkiler. **Aktif işlem davranışı:** Sanctions eşleşmesi → kullanıcının tüm aktif işlemlerine otomatik EMERGENCY_HOLD (03 §11a.3). Geo-blocking/yaş değişiklikleri → yeni oturumları etkiler, aktif işlemler mevcut state'te devam eder (kullanıcı zaten doğrulanmış). Blockchain health check → ödeme adımında timeout freeze (03 §11.3).
- **Destekleyici sinyal parametreleri** (VPN tespiti): Yalnızca risk skorlama ve flag değerlendirmesinde kullanılır. Tek başına blocker veya EMERGENCY_HOLD tetikleyicisi değildir (02 §21.1). Aktif işlemlere doğrudan etkisi yoktur.

Bu ayrım sayfanın üstünde bir bilgi kutusu olarak gösterilir. Her parametre satırında etki kapsamı (yeni işlem / runtime) etiketi bulunur.

---

### 8.7 S18 — Platform Steam Hesapları

**Bu ekran kaldırılmıştır (v3.0, P2P geçişi).**

Platform Steam hesabı işletmediği için izlenecek bot hesabı, emanet item sayısı, günlük trade kotası veya recovery kuyruğu yoktur (02 §15, 06 §3.10, 07 §9.10). `VIEW_STEAM_ACCOUNTS` ve `MANAGE_STEAM_RECOVERY` yetkileri, admin navigasyonundaki "Steam hesapları" girişi ve `/admin/steam-accounts` rotası da kaldırılmıştır.

> Alt bölüm numarası bilinçli korundu — §8.8 ve sonrası referanslarının kayması engellendi.

---

### 8.8 S19 — Rol & Yetki Yönetimi

**Amaç:** Admin rollerini ve yetkilerini yönetmek.

**Erişim:** Sadece süper admin.

**İçerik:**

#### Roller Listesi

| Kolon | Açıklama |
|-------|----------|
| Rol Adı | Tıklanabilir → yetki düzenleme |
| Açıklama | Rolün kısa tanımı |
| Atanmış Kullanıcı | Sayı |
| Aksiyonlar | Düzenle / Sil |

**"Yeni Rol Oluştur" butonu** → modal:
- Rol adı (zorunlu)
- Açıklama (opsiyonel)
- Yetki seçimi (checkbox listesi)

#### Yetki Matrisi

> Bu tablo kod kataloğunun (`PermissionCatalog.All`) ve 07 §9.11 `availablePermissions` nüshasının aynasıdır — **anahtar, etiket ve sıra dahil, 13 giriş**. Katalog değişirse bu tablo aynı commit'te güncellenir; doğrulama anahtar kümesinin `PermissionCatalog.All` ile farkının boş olmasıdır (T133a).

| Anahtar | Yetki | Açıklama |
|---------|-------|----------|
| `VIEW_FLAGS` | Flag'leri görüntüle | S13, S14'e erişim |
| `MANAGE_FLAGS` | Flag'leri yönet | İşlem flag: Devam Et / İptal Et aksiyonları. Hesap flag: Flag Kaldır / Askıya Al / Hold aksiyonları |
| `VIEW_TRANSACTIONS` | İşlemleri görüntüle | S15, S16'ya erişim |
| `MANAGE_SETTINGS` | Parametreleri yönet | S17'ye erişim |
| `VIEW_USERS` | Kullanıcı detay görüntüle | S20'ye erişim |
| `MANAGE_ROLES` | Rolleri yönet | S19'a erişim (sadece süper admin) |
| `VIEW_AUDIT_LOG` | Audit log görüntüle | S21'e erişim |
| `CANCEL_TRANSACTIONS` | İşlemleri iptal et | S16'da aktif işlemleri doğrudan iptal etme — CREATED, ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED ve FLAGGED durumları (02 §7, 03 §8.7). ITEM_DELIVERED'da standart iptal uygulanamaz |
| `EMERGENCY_HOLD` | İşlemleri acil dondurma/kaldırma | S16'da aktif işlemlere emergency hold uygulama ve kaldırma (03 §8.8) |
| `VIEW_DISPUTES` | İtirazları görüntüle | Eskale edilmiş itiraz kuyruğuna ve itiraz detayına erişim — `/admin/disputes` (02 §10.4, 07 §9.30 AD27/AD28) |
| `MANAGE_DISPUTES` | İtirazları çöz | Eskale edilmiş itirazı satıcı veya alıcı lehine karara bağlama ve eskale edilmiş mutabakat kontrolünü satıcı lehine kapatma (07 §9.30 AD29, §9.22b AD32). `VIEW_DISPUTES`'ten ayrıdır: kuyruğu okuyan admin karar veremez (least-privilege) |
| `MANAGE_SANCTIONS` | Sanctions listesi yönet | Yaptırımlı cüzdan adresleri listesinin yönetimi — ekleme/listeleme/deaktive (02 §21.1, 03 §11a.3, 07 §9.23–§9.25 AD22/AD23/AD24). `MANAGE_SETTINGS`'ten ayrıdır: sanctions admin'i sistem ayarlarına dokunmaz (least-privilege) |
| `VIEW_MONITORING` | İzleme ekranlarını görüntüle | S23'e, S20'deki giriş geçmişi ve ziyaretler bölümlerine, S16'daki ziyaret bağlantısına erişim — ziyaretler, girişler, işlem ve para sayıları, sistem durumu (07 §9.36 AD43–AD51). Salt okur; IP adresi ve kişilerin site hareketleri göründüğü için öteki görüntüleme yetkilerinden ayrıdır (T172s) |

> **Not (v3.0, P2P geçişi):** "Steam hesaplarını görüntüle" (`VIEW_STEAM_ACCOUNTS`) ve "Steam recovery yönet" (`MANAGE_STEAM_RECOVERY`) satırları kaldırılmıştır (T132) — koruyacakları S18 ekranı ve recovery kuyruğu yoktur (02 §15, §8.7).

#### Kullanıcı-Rol Atama

- Admin kullanıcı listesi
- Her kullanıcı yanında: atanmış rol
- "Rol Ata" / "Rol Değiştir" dropdown

---

### 8.9 S20 — Kullanıcı Detay (Admin)

**Amaç:** Admin'in tek bir kullanıcıyı derinlemesine incelemesi.

**Erişim:** Admin (kullanıcı detay görüntüleme yetkisi).

**Bilgi Hiyerarşisi:**

1. **Kullanıcı Profili**
   - Steam avatar, ad, Steam ID
   - Platformdaki hesap yaşı
   - Hesap durumu: Aktif / Askıya Alındı / Deaktif / Silinmiş. Badge'ler ayrı: askıya alınmış + aktif işlem varsa "Aktif İşlem Var" (sarı); gerçekten EMERGENCY_HOLD uygulanmışsa "Hold Altında Aktif İşlem Var" (kırmızı). İkisi farklı durumlar — askıya alma otomatik hold uygulamaz (S14 ayrı aksiyon)
   - İtibar skoru (detaylı breakdown): genel skor + tamamlanan işlem sayısı, başarılı işlem oranı (%), iptal oranı (%) — 04 §7.4 / 07 §5.1 deseni (oranlar 0..1 kesir, UI'da % gösterilir)

2. **İstatistikler**
   - Toplam işlem sayısı
   - Tamamlanan / İptal / Flag'lenmiş işlem sayıları
   - Başarılı işlem oranı
   - Toplam işlem hacmi (USD)
   - Son işlem tarihi

3. **Cüzdan Adresi Geçmişi**
   - Mevcut adres
   - Önceki adresler (değişiklik tarihleriyle) — her adres değişiminde kaydedilir (06 §3.1 `WalletAddressHistory`); özellik etkinleştirilmeden önceki değişiklikler geçmişe dahil değildir

4. **İşlem Geçmişi (Tablo)**
   - Son işlemler listesi (tablo formatı, S15 ile aynı kolonlar)
   - Her satır tıklanabilir → S16
   - "Tümünü Gör" → S15 (kullanıcı filtreli)

5. **Flag Geçmişi**
   - Bu kullanıcıyı içeren flag'ler
   - Flag türü, tarih, sonuç

6. **Dispute Geçmişi**
   - Bu kullanıcının taraf olduğu dispute'lar
   - Dispute türü, işlem ID (tıklanabilir → S16), tarih, sonuç (otomatik çözüm / eskalasyon)

7. **Alıcı-Satıcı İlişkileri**
   - En sık işlem yaptığı karşı taraflar (wash trading tespiti için)
   - Her çift: karşı taraf adı, işlem sayısı, son işlem tarihi

8. **Giriş geçmişi ve ziyaretler** *(T172s, yalnız `VIEW_MONITORING`)*
   - Son 20 giriş denemesi (zaman, sonuç, ülke, cihaz, IP) ve son 10 ziyaret (→ S23 ziyaret ayrıntısı); "Tümünü gör" → S23, bu kullanıcıyla süzülmüş
   - "Bu kullanıcının yaptığı her şey" → S23 Canlı akış
   - Yetki yoksa bölümler hiç görünmez, isteği de gitmez

---

### 8.10 S21 — Audit Log

**Amaç:** Platform üzerindeki fon hareketlerini, admin aksiyonlarını ve güvenlik olaylarını kronolojik olarak görüntülemek (bkz. 02 §16.2).

**Erişim:** Admin (audit log görüntüleme yetkisi).

**Filter Bar (C17):**
- Kategori: Tümü / Fon Hareketleri / Admin Aksiyonları / Güvenlik Olayları
- Tarih aralığı: Başlangıç — Bitiş
- Kullanıcı: Steam ID veya kullanıcı adı (arama)
- İşlem ID: Belirli bir işlemle ilgili loglar

**Tablo Kolonları:**

| Kolon | Açıklama |
|-------|----------|
| Tarih/Saat | Log zamanı |
| Kategori | Fon Hareketi / Admin Aksiyonu / Güvenlik Olayı |
| Aksiyon | Yapılan işlem (örn: "Satıcıya ödeme gönderildi", "İşlem flag — devam kararı verildi", "Hesap flag kaldırıldı", "Sanctions match — auto-hold uygulandı", "Cüzdan adresi değiştirildi") |
| Kullanıcı | İlgili kullanıcı (varsa), tıklanabilir → S20 |
| İşlem ID | İlgili işlem (varsa), tıklanabilir → S16 |
| Detay | Ek bilgi (tutar, tx hash, eski/yeni değer vb.) |

**Sıralama:** Varsayılan olarak en yeni üstte. Kolon başlıkları tıklanarak sıralama değiştirilebilir.

**Pagination:** C16

**State'ler:**

| State | Görünüm |
|-------|---------|
| Log var | Tablo görünümü |
| Filtre sonucu boş | "Filtrelere uygun kayıt bulunamadı" |
| Yükleniyor | Skeleton (C14) |

### 8.11 S22 — Cüzdanlar *(T157)*

**Amaç:** Test boyunca satıcı ödemelerini ve alıcı iadelerini göndermeden önce onaylamak (T169); platformun cüzdanlarını, bakiyelerini ve giden transferlerini **ağ başına** görmek (TRON ve Ethereum ayrı bölümlerde — bir ağın bakiyesi ötekinin yerine geçmez); sıcak→soğuk aktarım başlatmak; Ethereum servisi günlüğünü kaybettiğinde takılı kalan giden satırları zincirdeki hash'le kapatmak (07 §9.32–§9.34).

**Erişim:** Admin (`MANAGE_SETTINGS` — ayarlar ekranındaki salt okunur cüzdan adresleriyle aynı izin; ayrı bir cüzdan izni katalog değişikliği olur, öneriyle kaydedildi — ⚠).

**Onay bekleyen ödemeler paneli (T169 — ⚠ PARA; sahip kararı 2026-10-21: test boyunca bütün ödemeler admin onaylı; 07 §9.35 AD40/AD41):** ekranın en üstünde, ağ kartlarından önce.

- **Kapı durumu:** `outbound.auto_send_enabled` kapalıysa belirgin uyarı "Otomatik gönderim KAPALI: her satıcı ödemesi ve alıcı iadesi siz onaylayana kadar bekler."; açıksa "Otomatik gönderim açık: ödemeler ve iadeler onay beklemeden gönderilir." Kısa açıklama: onay satırı olduğu gibi gönderime bırakır (tutar ve alıcı satır oluşurken sabitlenmiştir), gönderimi sonraki dakikalık tur yapar, sweep onay beklemez, kapı Ayarlar ekranındaki ayardır.
- **Liste (en eski önce):** onay bekleyen `SELLER_PAYOUT` / `*_REFUND` satırları — ağ, tür, tutar (iadede düşülen ağ ücreti ayrı satırda), alıcı adres (kopyalanabilir), oluşma zamanı, **Onayla**. Boşsa "Onay bekleyen ödeme ya da iade yok."
- **Onay penceresi:** ağ, tür, tutar, alıcı adres ve işlem kimliği; uyarı "Onaydan sonra bu tutar zincirde gerçekten gönderilir ve geri alınamaz. Ağı, tutarı ve alıcı adresini kontrol edin."; düğmeler "Vazgeç" / "Onayla ve gönderime bırak". Onaylanan satır panelden düşer. Reddedilen onay (`ROW_NOT_APPROVABLE`, `ROW_NOT_OPEN`, `ALREADY_APPROVED`, `ROW_NOT_FOUND`) hata olarak gösterilir; hiçbir şey yazılmaz.
- Onay işlemi kendisi para göndermez ve tutara/alıcıya dokunmaz; her onay AuditLog `OUTBOUND_TRANSFER_APPROVED` (runbook §M).
- **Günlük iade tavanı (depozitten) — T169a, ⚠ PARA (07 §9.35 AD40/AD42, 08 §3.3c):** panelin altında. Ağ başına "{ağ}: son 24 saatte depozitlerden {kullanılan} / {tavan} USDT iade edildi"; açıklama (kayan 24 saat, aşan iade bekler, tavandan büyük iade kendiliğinden gitmez, sıcak cüzdan iadesi sayılmaz, ayar adı); tavanın beklettiği iadeler tablosu (ağ, tür, tutar, alıcı adres, bekleme başlangıcı, **Tavanı aşarak gönder**), boşsa "Tavana takılan iade yok.". Onay penceresi ağ, tür, tutar, alıcı ve işlem kimliğini gösterir; uyarı "Bu iade bugünkü depozit iade tavanını aşacak. Serbest bıraktıktan sonra tutar zincirde gerçekten gönderilir ve geri alınamaz; tutar yine günlük toplama sayılır…"; düğmeler "Vazgeç" / "Serbest bırak ve gönderime bırak". Her serbest bırakma AuditLog `DEPOSIT_REFUND_LIMIT_RELEASED` (runbook §M.4).

**Bölümler (her ağ için ayrı kart, ağ etiketiyle: "TRON (TRC-20)" / "Ethereum (ERC-20)"):**

1. **Durum:** servis yapılandırılmamış / sağlık yoklaması kesinti görüyor uyarısı.
2. **Cüzdanlar tablosu:** sıcak, soğuk ve (yalnız Ethereum) **yakıt** cüzdanı — adres (kopyalama düğmesiyle; Ethereum EIP-55), yerel varlık (TRX / ETH), USDT ve USDC bakiyesi, sıcak ve yakıt cüzdanı için yerel varlık alarm tabanı ve tabanın altındaysa uyarı. **Okunamayan bakiye "0" olarak gösterilmez:** "Okunamadı" ya da "Yapılandırılmadı" yazılır. Yakıt cüzdanının adresi yalnız Ethereum servisinden gelir; servis cevap vermezse "bilinmiyor" yazılır. Backend'deki sıcak cüzdan adresi servisin imzaladığı adresten farklıysa belirgin uyarı.
3. **Giden satırlar:** bekleyen sayısı ve en eskinin yaşı, kesinleşmeyi bekleyen sayısı, son 20 satır (tür, durum, tutar, alıcı, tx hash — ağın gezgini), son 10 soğuk aktarım.
4. **Sıcak→soğuk aktarım formu:** tutar, token (Ethereum'da yalnız USDT); gönderen ve hedef adres salt okunur (hedef dağıtım ayarıdır); **onay penceresi** ağı, token'ı, tutarı ve hedef adresi açıkça yazar. "Servis şimdilik imzalamadı" (503 `TRANSFER_DEFERRED`) hata değil bekleme olarak anlatılır.
5. **Giden satırı kapatma aracı (yalnız Ethereum, ⚠ PARA):** (a) aday satırlar (PENDING, hash'siz) ve "Kapatma öner" eylemi — hash (`0x` + 64 hane) ve gerekçe (en az 20 karakter) ister; pencere açıkça "bu araç para göndermez; satır zincirde zaten gitmiş sayılır" der; (b) öneriler listesi (varsayılan: bekleyenler) — satırın alıcısı ve tutarı, önerilen hash'in gezgin bağlantısı, öneren ve gerekçeyle birlikte; **Onayla** yalnız öneren olmayan admin'e sunulur ve **hash'in yeniden yazılmasını** ister (öneriden doldurulmaz); **Reddet / Geri çek** not ister; karar verilmiş kayıtlar salt okunurdur.

**Responsive:** tablolar kart görünümüne geçer (§9.4); form ve pencereler tek kolon.

---

### 8.12 S23 — İzleme *(T172s)*

**Amaç:** Teknik olmayan platform sahibinin üç soruya tek yerden cevap alması: "Şu an bir sorun var mı?", "İşler nasıl gidiyor?", "Tam olarak ne oldu?". Ekran salt okurdur; hiçbir kaydı değiştirmez.

**Erişim:** Admin (`VIEW_MONITORING`). Yetkisi olmayan admin menüde bu satırı görmez; adresi elle açarsa "bu bölümü görme yetkiniz yok" cümlesini görür (boş hata yok).

**Adres:** `/admin/monitoring?tab=…&period=…` — sekme, dönem, süzgeçler ve açık ziyaret adreste durur; bağlantı paylaşılabilir, tarayıcının geri düğmesi çalışır.

**Ortak kurallar:**
- **Dönem:** Son 24 saat (varsayılan) / 7 / 30 / 90 gün / özel aralık (en çok 365 gün). 24 saat kayandır; gün seçenekleri yerel gece yarısından başlar, bugün dahildir. Sistem sekmesinde dönem yoktur, hep şimdiyi gösterir.
- **Yenileme:** 30 sn'de bir kendiliğinden (düğmeyle kapatılır), "Son güncelleme" saati ve "Şimdi yenile". Yenileme sayfayı oynatmaz, süzgeci ve açık açıklamayı kapatmaz. Yenileme başarısızsa eldeki veri kalır, üstünde uyarı çıkar. Canlı akışta eski olaylar yüklenmişse yenileme durur (liste kaymaz) ve bunu yazar.
- **"?" açıklaması:** her sayı, grafik ve bölümün yanında; üç soruya cevap verir: ne anlama gelir, nasıl hesaplanır, ne yapmalıyım. Klavye ve dokunmayla açılır; Esc ya da dışarı tıklamayla kapanır.
- **Dil:** ekranda kod adı, boş değer işareti ya da ham hata metni görünmez; tanınmayan değer okunur bir cümleye düşer. Tek istisna: tanınmayan hata kodu, genel cümlenin yanında "destek kodu" olarak yazılır.
- **Karşılaştırma:** önceki eşit uzunluktaki dönemle; yön (arttı/azaldı) ve anlam (iyi/kötü) ayrı yazılır. Önceki değer 0 ise yüzde yazılmaz ("önceki dönemde yoktu"). Kayıt başlangıcından (2026-12-27) önceye denk gelen ziyaret ve reddedilen giriş sayıları 0 değil "veri yok" gösterir.
- **Grafikler:** satır içi SVG; eksenli, birimli; değer fareyle, dokunmayla ve ok tuşlarıyla okunur; "Tablo olarak göster" aynı sayıları verir. Çizgiler renk yanında çizgi biçimiyle de ayrılır.
- **CSV:** seçili dönemin tamamını indirir (ekrandaki süzgeçler uygulanmaz, düğmenin yanında yazar); 10.000 satırda kesilirse uyarır.

**Sekmeler:**

| Sekme | İçerik |
|-------|--------|
| Genel bakış | "Şu an ilgilenmeniz gerekenler" (önem, sayı, en eskisi, örnekler, ne yapılacağı, ilgili sayfaya bağlantı; boşsa "Her şey yolunda"); 18 gösterge dört grupta (ziyaret ve üyelik, işlemler, para, sorunlar); zaman grafikleri; işlem hunisi (her aşamada kalan, duran, bekleyen); aşama süreleri (tipik ve 10 işlemin 9'u; 5'ten az örnekte "güvenilir değil"); durum dağılımı; bitmeme nedenleri; ağlar |
| Canlı akış | Olan her şey en yeni üstte, tam cümlelerle; olay türü, kullanıcı ve işlem süzgeci; "Daha fazla yükle" |
| Girişler | Başarılı ve reddedilen giriş denemeleri: zaman, kişi, sonuç ve nedeni, ülke, cihaz, IP; özet sayılar, red nedenleri, ülkeler, en çok reddedilen adresler |
| Ziyaretler | Ziyaret listesi (kim, kaçıncı ziyareti, süre ve ekranda kalan süre, sayfa/düğme/hata sayısı, "şu an sitede" / "sekme arka planda" / nasıl bitti); kullanıcı, işlem, kimlik ve "hata görenler" süzgeci; en çok görülen ve terk edilen sayfalar, en çok kullanılan düğmeler, en sık hatalar, kaynak, cihaz, ülke, dil |
| Sistem | Bağlı servisler, gönderilecek ödemeler, son 24 saatin bildirimleri, para kontrolü, veritabanı doluluğu ve son yedek, arka plan işleri |

**Ziyaret ayrıntısı (`?tab=visits&visit=<id>`):** ziyaretin künyesi ve adım adım zaman çizgisi — açılan sayfalar (kalınan süreyle), basılan düğmeler, görülen hatalar, başka sekmeye geçip dönmeler ve aynı andaki sistem olayları tek listede. Bitiş dört türlüdür: siteyi kapattı · çıkış yaptı · sekmeyi açık bırakıp ayrıldı · bağlantısı kesildi ya da tarayıcı kapandı (sonuncusu kesin değildir, "?" bunu söyler). Silinmiş ziyaret: "Bu ziyaret bulunamadı" (180 gün saklanır).

**Ziyaret kaydı (sitenin her sayfasında, `/admin` ve `/dev` hariç):** sayfa şablonu, işlem kimliği, eylem anahtarı (`data-track`), hata kodu ve ziyaretin başı/sonu yazılır. Yazılan metin, cüzdan adresi, takas bağlantısı, e-posta, davet kodu ve adres sorgusu hiçbir olayda yer almaz. Kayıt kullanıcıya görünmez: hatası sessizdir, oturuma dokunmaz.

**State'ler:** yükleniyor (iskelet) · veri yok (cümle) · yüklenemedi ("Tekrar dene") · yetki yok (tekrar deneme düğmesi olmadan).

**Responsive:** sekmeler satıra sığmazsa alta geçer; tablolar kart görünümüne geçer (§9.4); açıklama kutusu 360 px'te pencerenin içinde kalır.

---

## 9. Responsive Tasarım Notları

### 9.1 Breakpoint'ler

| Breakpoint | Genişlik | Hedef |
|-----------|----------|-------|
| Desktop | ≥ 1024px | Birincil deneyim |
| Tablet | 768–1023px | Uyumlu layout |
| Mobil | < 768px | Temel kullanılabilirlik |

### 9.2 Ekran Bazlı Responsive Kurallar

| Ekran | Desktop | Tablet | Mobil |
|-------|---------|--------|-------|
| S05 Dashboard | İşlem listesi + sağ panel (istatistikler) | Tek kolon, istatistikler üstte | Tek kolon, kompakt kart |
| S06 İşlem Oluşturma | Merkezi form (max 600px) | Aynı | Tam genişlik |
| S07 İşlem Detay | Item sol, bilgiler sağ | Tek kolon | Tek kolon, kompakt |
| S12-S23 Admin | Sol menü + içerik | Hamburger menü + içerik | Hamburger menü + tam genişlik |
| Tablolar (S13, S15) | Tam tablo | Yatay scroll | Kart görünümüne geçiş |

### 9.3 C05 Transaction Timeline

- Desktop/Tablet: Yatay 6 adım
- Mobil: Dikey timeline (adımlar alt alta)

### 9.4 Tablo → Kart Dönüşümü

Mobilde tablo kolonları kart içine alınır:

```
Desktop:
| ID | Item | Fiyat | Durum | Tarih |

Mobil:
┌─────────────────────┐
│ #1234        [Badge] │
│ AK-47 | 100 USDT    │
│ 2026-03-14           │
└─────────────────────┘
```

---

## 10. Lokalizasyon Notları

### 10.1 Metin Uzunluk Farkları

| Dil | Ortalama Uzunluk (EN baz) | Etki |
|-----|--------------------------|------|
| EN | 1x (baz) | — |
| TR | ~1.3x | Buton ve badge genişliği etkilenir |
| ES | ~1.3x | Aynı etki |
| 中文 | ~0.6x | Daha kompakt, ama karakter genişliği farklı |

**Tasarım kuralı:** Tüm metin alanları EN'nin 1.5x uzunluğuna kadar kırılmadan destek vermeli. Badge ve buton genişlikleri metin uzunluğuna göre esnemeli.

### 10.2 Tarih/Saat Formatı

| Dil | Tarih Formatı | Saat Formatı |
|-----|--------------|-------------|
| EN | Mar 14, 2026 | 2:30 PM |
| TR | 14 Mar 2026 | 14:30 |
| ES | 14 mar 2026 | 14:30 |
| 中文 | 2026年3月14日 | 14:30 |

### 10.3 Sayı Formatı

| Dil | Binlik Ayracı | Ondalık Ayracı | Örnek |
|-----|-------------|---------------|-------|
| EN | , | . | 1,234.56 |
| TR | . | , | 1.234,56 |
| ES | . | , | 1.234,56 |
| 中文 | , | . | 1,234.56 |

> **Not:** Stablecoin tutarları her zaman `.` (nokta) ile gösterilir — blockchain standardı. Sadece non-crypto tutarlar lokalize formatı kullanır.

### 10.4 Çevrilmeyecek Terimler

Aşağıdaki terimler tüm dillerde İngilizce kalır:
- USDT, USDC, TRC-20, Tron, ERC-20, Ethereum
- Steam, Steam ID, Mobile Authenticator
- Trade offer
- CS2
- Gas fee

---

## 11. Tasarım Dili (T172i)

Bu bölüm görsel dili tanımlar; sonraki her ön yüz işi buna uyar. Kaynak kod: `frontend/src/app/globals.css` (belirteçler), `frontend/src/components/ui/*` (temel bileşenler), `frontend/src/components/brand/Logo.tsx`. Önceki bölümlerdeki "pixel-perfect kapsam dışı" notu bilgi mimarisi için geçerlidir; görünüş bu bölümden okunur.

### 11.1 Temalar

| | Koyu (varsayılan) | Açık |
|---|---|---|
| Zemin `bg` | `#0B0E14` | `#F4F6F9` |
| Yüzey `surface` / `surface-2` / `raised` | `#121722` / `#1A2130` / `#1D2535` | `#FFFFFF` / `#F1F4F8` / `#FFFFFF` |
| Çizgi `line` / `line-strong` | `#263043` / `#36435B` | `#E2E7EF` / `#CBD3DF` |
| Metin `fg` / `fg-muted` / `fg-subtle` | `#E8EDF5` / `#A6B1C4` / `#8591A7` | `#0F1520` / `#4A5568` / `#5F6B80` |
| Vurgu `accent` (düğme zemini) | `#2DD4BF`, üstünde `#042F2E` | `#0F766E`, üstünde `#FFFFFF` |
| Vurgu rengi (marka, odak, ikon) | `#2DD4BF` | `#0D9488` |

- Grafik renkleri (T172s, S23): `chart-1` / `chart-2` / `chart-3` koyuda `#14A899` / `#E8690F` / `#8B5CF6`, açıkta `#0D9488` / `#D9560B` / `#7C3AED`. Sıra sabittir; renk seriye aittir. Renk körlüğü ayrımı ve zemin kontrastı ölçüldü; çizgi biçimi ikinci ayraçtır.
- Tema `<html data-theme>` özniteliğindedir. Tercih `sk_theme` çerezinde (1 yıl) saklanır; kök düzen çerezi sunucuda okur ve ilk HTML'e yazar. İlk boyamada doğru tema gelir; satır içi betik yoktur, CSP'ye dokunmaz. Seçim başlıktaki düğmeden ve Ayarlar'dan yapılır.
- Açık temada vurgu `#0D9488`'dir; ama bu rengin üstünde beyaz metin 3,74:1 kalır (AA değil). Bu yüzden düğme zemini ve metin bağlantısı bir ton koyu `#0F766E` (5,47:1).
- Eski bileşenler yeniden yazılmadan iki temada okunur kalsın diye Tailwind ölçekleri temaya bağlanır: koyu temada `gray-*` ters çevrilir (`gray-900` açık metin), `white` yüzey rengine döner, `blue-*` vurguya, `red/amber/green/…-50..300` saydam zemine, `-600..900` açık metne gider. Yeni kod bu ölçekleri değil, anlamsal belirteçleri (`bg-surface`, `text-fg-muted`, `bg-accent` …) kullanır.

### 11.2 Kontrast (ölçülen)

`node frontend/scripts/contrast-check.mjs` belirteçleri `globals.css`'ten okur; iki temada bütün metin/zemin çiftlerini ve yumuşak zeminleri (`*-soft`: rozet, uyarı ve bildirim kutusu; her opak zeminin üstüne saydamlığıyla bindirilerek, kendi `*-text` rengi ve `fg` / `fg-muted` ile) hesaplar, AA altında hata verir. 2026-12-12 sonucu (188 çift): opak zeminde en düşük 4,83:1 (koyu: `fg-subtle` üstü `raised`; açık: tehlike düğmesi), yumuşak zeminde en düşük 4,53:1 (açık: `accent-text` üstü `accent-soft` / `surface-2`; bunun için açık temada `accent-soft` saydamlığı 0,10 → 0,08), koyuda en düşük 5,27:1; hepsi ≥ 4,5:1.

### 11.3 Yazı ve sayılar

- Yazı tipi Inter Variable (`@fontsource-variable/inter`, kendi barındırılan; Latin + Latin Ext., Türkçe dahil). Çince için sistem yedeği (PingFang SC, Microsoft YaHei, Noto Sans CJK SC).
- Ölçek: 12 / 13 / 14 / 15 / 16 / 20 / 28 / 32–52 (kahraman). Başlıklar 600 ve hafif eksi harf aralığı, gövde 400, satır yüksekliği 1,5–1,6.
- Tutarlar ve sayaçlar `num` yardımcı sınıfıyla `tabular-nums`. Tutar biçimi her yerde aynı: `100.00 USDT`.

### 11.4 Şekil, derinlik, hareket

- Köşe: kart 14 px, kontrol 10 px. Aralık 4 px ızgarası; kart içi 20–24, bölümler arası 48–80.
- Katmanlar: zemin → yüzey (`surface-card`: 1 px çizgi + iç üst kenar ışığı) → yükseltilmiş (modal, menü, bildirim balonu: `shadow-raised`). Vurgulu kart `shadow-glow`.
- Hareket 150–220 ms ease-out (`animate-rise`, `animate-fade-in`); düğmede basınç `scale(.98)`. `prefers-reduced-motion` açıkken bütün animasyon ve geçişler kapanır.

### 11.5 Durum rozetleri — dört aile

| Aile | Durumlar |
|---|---|
| Nötr (süren) | CREATED, ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED |
| Başarı | ITEM_DELIVERED, COMPLETED |
| Uyarı | FLAGGED, EMERGENCY_HOLD |
| Tehlike | CANCELLED_*, REFUNDED |
| Vurgu | rol verildiğinde, sıra izleyicideyse ("Sıra sizde") |

Rozet rol alırsa (`role="seller" \| "buyer"`) metin `statusRole.<rol>.<durum>`'dan gelir (ör. alıcıya ITEM_DELIVERED "Eşya sizde"). Admin ekranları rolsüz, tarafsız metni kullanır.

### 11.6 Temel bileşenler

| Bileşen | Dosya | Kural |
|---|---|---|
| Düğme | `ui/Button.tsx` (`buttonClasses` bağlantıya da uygulanır) | primary / secondary / outline / ghost / danger; sm 32, md 40, lg 48 px. Sayfada tek birincil eylem. |
| Kart | `ui/Card.tsx`, `surface-card` | Başlık + açıklama + isteğe bağlı eylem (`CardHeader`). |
| Rozet | `ui/Badge.tsx`, `common/StatusBadge.tsx` | §11.5. |
| Modal | bütün `<dialog>`'lar | Ortalı (`margin:auto` taban kuralı), karartma + 4 px bulanık zemin, `raised` yüzey. |
| Bildirim balonu | `common/ToastNotification.tsx` | Opak `raised` yüzey, solda anlam renginde 4 px şerit. |
| İskelet | `common/LoadingState.tsx` + `common/SlowLoadingHint.tsx` | 3 sn'den uzun sürerse "Yükleniyor…" metni. |
| Boş hâl | `common/EmptyState.tsx` | İkon + başlık + açıklama + isteğe bağlı tek eylem. |
| Hata hâli | `common/ErrorState.tsx` | Tür başına ayrı metin: 500 / çevrimdışı / 401 / 429 / bulunamadı / erişim yok. Her zaman dönüş yolu (panel ya da ana sayfa + destek). 401'de dönüş adresli giriş; 429'da `Retry-After` kadar sayıp kendiliğinden yeniden dener. |
| Eşya görseli | `ui/ItemImage.tsx` | Nadirlik ışığı (Steam `type` metninden: Covert kırmızı, Classified pembe …) + alt kenar şeridi. Görsel yoksa ya da yüklenemezse silah sınıfı silueti; kırık resim görünmez. |
| Logo | `brand/Logo.tsx`, `app/icon.svg` | Kalkan + anahtar deliği; 16 px'te okunur. |
| İkonlar | `lucide-react` (sabit sürüm) | Emoji ikon kullanılmaz. |
| Tema düğmesi | `ui/ThemeToggle.tsx` | Başlıkta; Ayarlar'da da seçim. |

### 11.7 Sayfa iskeleti

- Başlık: anonimde logo, (açılışta) sayfa içi menü, dil, tema, "Steam ile giriş". Oturum açmışta logo, Panel, "Yeni işlem", bildirim, dil, tema, hesap menüsü (Profil, Ayarlar, Destek, Çıkış). Ayrı "İşlemler" bağlantısı yoktur: işlem listesi panelin kendisidir (sekmeler + sayfalama), `/transactions` panele yönlenir; ikinci bir bağlantı aynı sayfaya iki ad verip kullanıcıya "başka bir liste var" izlenimi verirdi. Mobilde dokunma hedefleri ≥ 44 px; menü panel / yeni işlem bağlantılarını da taşır. "İçeriğe geç" bağlantısı ilk odak durağıdır.
- Alt bilgi her sayfada: logo, güven cümlesi, hukuk ve destek.
- Sekme başlığı "<Sayfa> — Skinora" (`lib/i18n/pageMetadata.ts`).
- 404 `[locale]` düzeninde, kullanıcının dilinde, panel/ana sayfa ve destek çıkışlıdır.

### 11.8 İşlem detayı (S07) yerleşimi

- Başlık eşya adıdır; işlem kimliği ikincil satırda kopyalanabilir; "bu işlemde alıcısınız/satıcısınız" ve role göre rozet metni. Sekme başlığı eşya adı.
- Zaman çizgisi kartta; her adım `done / current / failed / held / pending`. Başarısız işlemde X durduğu adımın bir sonrasındadır; bayrak ve donmada duraklat işareti.
- İki sütun (geniş ekranda sağ sütun 360 px): eylem sütunu DOM'da önce gelir (mobilde ödeme bilgisi üstte), sağda eşya, tutarlar ve taraflar. Bayrak ve donmada eylem paneli yerine "ne oluyor / para nerede / nasıl biter" şeridi.
- Ödeme bloğu: tek geri sayım, ağ etiketi, borsa kuralının belirleyici cümlesi üstte, QR (her temada beyaz zemin), büyük tutar + kopyala, adres + kopyala; diğer borsa kuralları katlanır.
- Alıcı ödeme sonrası: önce teklifi tanıma rehberi (gönderen, içerik, karşılığında bir şey istenmez), "Teslim Aldım" ikincil düğme.
- Basılamayan ve sebebi gösterilmeyen düğme (İptal, İtiraz) gizlenir; geri sayım kimin süresi olduğunu söyler.

---

*Skinora — UI Specifications v4.10*
