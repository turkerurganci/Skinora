# T210 — Satışa koyma ve satın alma onayı ekranları (S27, S28)

**Faz:** F10 | **Durum:** ⏳ Yapım bitti, doğrulama bekliyor (⚠ PARA) | **Tarih:** 2027-01-01

---

## Yapılan İşler

- **S27 (`/market/sell`).** Eşya seçimi, fiyatlandırma, toplu fiyat araçları, ağlar, yayın özeti, eşya eşya sonuç.
- **S28 (`/market/checkout/:listingId`).** Eşya ve satıcı, ağ, takas bağlantısı ve iade adresi, ödeme özeti, sipariş; bütün ret ve durum metinleri, sıradaki teklif kartı.
- **Cevabı gelmeyen yazma isteği "olmadı" sayılmaz.** Her istek üç sonuçtan birini verir: cevap, nedeni belli ret, bilinmiyor.
  - Yayın: istek yinelenmez; satıcının kendi ilanlarına bakılır, kalanlar fiyatlarıyla formda durur.
  - Sipariş: aynı istek aynı kimlikle en çok iki kez daha sorulur; yine cevap yoksa "Sonucu öğrenemedik" yazar.
- **Aynı deneme, aynı kimlik.** Hesap, ilan, ağ, fiyat ve toplam aynıysa `clientRequestId` da aynıdır: çift basış, yenileme, geri düğmesi, ikinci sekme. Biri değişirse yeni onay ve yeni kimlik gerekir.
- **Tutarlar arka ucundur.** S28 hiçbir toplamı hesaplamaz. Değişince eski ve yeni tutar birlikte yazar.
- **Ret kodları belgeye bağlı.** Test 07'deki MK5, MK6, MK8 ve MK19 kodlarını, satır sonuçlarını ve gizlenme nedenlerini belgenin kendisinden okur; biri ekranda yoksa ya da fazlaysa düşer. MK7 ve MK14'ün belgede kendi ret tablosu yok: ilki okunamazsa "Alınamadı" yazar, ikincisi okunamazsa sonuç belirsiz kalır. Bilinmeyen kodda genel metin yazar.
- **S29'un yerinde geçici sayfa (`/market/orders/:orderId`).** Az önce verilen siparişin özetini yazar; yoksa "Bu sayfa henüz hazır değil". T211 değiştirecek.
- **İzleme kataloğu.** Üç sayfa, on beş düğme; eşya, tutar, ağ, adres ve sipariş kimliği kaydedilmez.

Veritabanı geçişi, ayar, paket ve ortam değişkeni yok. Arka uçta değişen tek dosya `TelemetryCatalog.cs`.

## Kararlar

1. **Saklananlar.** Deneme kimliği ve tutarları `localStorage`'da (ikinci sekme de bulmalı), 24 saat. Satış taslağı ve seçilen ağ `sessionStorage`'da. Adres, takas bağlantısı ve ad hiçbirinde yoktur.
2. **Cevapsız denemeyle dönen sayfa** kendiliğinden istek göndermez. İlan satıştan kalkmışsa "Sonucu denetle" çıkar; sıradaki teklif sonuç öğrenilene kadar gizlidir, yoksa ikinci siparişe götürürdü.
3. **Öğrenilemeyen eşya** sonuç listesinde "Yayınlanmadı" değil "Sonuç belirsiz" der (04'teki dört sonuca ek; ⚠).
4. **Fiyat rehberi** yalnız görünen satırlar için sorulur. "En ucuza eşitle" basılınca, rehberi bilinmeyen seçili satırlar da sorulur.
5. **Yazma isteğinin süresi 50 saniye.** Önündeki vekil sunucu 60 saniyede keser; ekran ondan önce denetime geçer.
6. **Askıdaki oturum** S03d'yi adres değişmeden gösterir; S03d'nin içeriği ortak bileşene çıkarıldı, kendi sayfası aynıdır.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | S27 iki adım, toplu araçlar, yayın özeti | ✓ | `sell.test.tsx`; tarayıcı turu |
| 2 | Seçilemeyen eşya ve engeller | ✓ | `sell.test.tsx`, `refusal.parity.test.tsx` |
| 3 | Yoğunluk ve 429'da seçim ve fiyatlar | ✓ | `sell.test.tsx`; bozma 3a–3c |
| 4 | Belirsiz yayın | ✓ | `sell.test.tsx`; bozma 4a–4d |
| 5 | Dört sonuç | ✓ | `sell.test.tsx` |
| 6 | S28 bölümleri, eksik adres U4 ve U17 ile | ✓ | `checkout.test.tsx`. Gerçek Steam onayı yapılmadı |
| 7 | Durum ve engel tabloları, yeniden onay | ✓ | `checkout.test.tsx`, `refusal.parity.test.tsx`; bozma 7a–7f |
| 8 | Aynı deneme, aynı kimlik | ✓ | `trade.test.ts`, `checkout.test.tsx`; bozma 8a–8f |
| 9 | Sıradaki teklif kendiliğinden sipariş açmaz | ✓ | `checkout.test.tsx`; bozma 9a, 9b |
| 10 | Bekleme süresi adresten önce; 7 gün ve sıra metni | ✓ | `sell.test.tsx`, `checkout.test.tsx` |
| 11 | Borsadan çekim uyarısı, ödeme süresiyle | ✓ | `checkout.test.tsx` |
| 12 | Askıdaki oturum S03d | ✓ | iki test dosyası |
| 13 | İzleme kataloğu | ✓ | `TelemetryCatalogParityTests` 3/3 |
| 14 | O3, O4, O5, O6 | ✓ | aşağıda; kapalı davranış HTML testinde |

## Tarayıcı turu

Derlenmiş sunucu, sahte arka uç, Chromium. 12 durum × 5 genişlik (375, 768, 820, 1024, 1280) × 4 dil × 2 tema = 480 görünüm.

| Denetim | Sonuç |
|---|---|
| Yatay taşma, kutusundan taşan yazı, örtüşen düğme | 0 |
| Yalnız klavyeyle sipariş (ağ seçimi, "Siparişi ver") | 8/8 |
| Kontrast | 204 çift, AA altı 0 |

Turda bulunan ve düzeltilen: sonuç listesindeki çelişkili etiket (Karar 3), S28'de iki kez yazan "Ağ" başlığı. Sahte arka uçta canlı mesaj ucu yoktu; onun bağlantı hataları sayılmadı.

## Bozma denemeleri

Her bozma uygulandı, test koşuldu, geri alındı: **21/21 kırmızı.**

| # | Bozma | Kırmızı test |
|---|---|---|
| 3a–3c | Düğme bekleme süresinde açık / süre okunmaz / ret gelince taslak silinir | 2 / 1 / 3 |
| 4a–4d | Belirsizde yeniden yayın / denetlenmeden bitti sayılır / çift basış / "Yayınlanmadı" denir | 2 / 1 / 1 / 1 |
| 7a–7b | Değişen tutar söylenmez / yeni toplam alınmaz | 2 / 3 |
| 7c–7e | Kod yanlış yerde / kod eksik / engel düğmeyi kapatmaz | 1 / 5 / 7 |
| 7f | Sayfa yeniden okunamayınca eski tutar unutulur | 2 |
| 8a–8c | Her basışta yeni kimlik / çift basış / kimlik saklanmaz | 5 / 1 / 9 |
| 8d–8f | Belirsizde "sipariş yok" / tekrar yeni kimlikle / kimlik tutara bakmaz | 4 / 3 / 3 |
| 9a–9b | Sıradaki teklif sipariş verir / kendiliğinden açılır | 2 / 2 |

7b ve 9b ilk denemede yakalanmadı, test eklendi. 7b'nin testi gerçek bir hata buldu: fiyat değiştikten sonra sayfa yeniden okunamazsa "eski → yeni" kayboluyor, yeni fiyat hep öyleymiş gibi görünüyordu. Düzeltildi (7f). Sipariş ucu beklenen tutarı denetlediği için yanlış tutarla sipariş oluşmazdı.

## Test Sonuçları

| Koşu | Sonuç |
|---|---|
| Ön yüz vitest | 1329 geçti, 1 atlandı (eski) |
| Derlenmiş sunucunun HTML'i (`test:html`) | 26/26 |
| Tip denetimi, lint, prettier (`src`), i18n (4 × 3374 anahtar) | temiz |
| `TelemetryCatalogParityTests` | 3/3 |
| `dotnet format` (değişen dosya) | temiz |

**CI'a kalan:** arka ucun bütün testleri, Docker imaj derlemeleri.

**Değişen mevcut test:** yalnız `scripts/market-html.test.mjs`; yeni sayfalar eklendi, var olan beklenti değişmedi.

## P2P (O1)

P2P testleri değiştirilmeden geçti. Ortak üç bileşene isteğe bağlı alan eklendi (`ItemCard`, `SlowLoadingHint`, `NetworkChoice`); verilmeyince eskisi gibidir. Piksel karşılaştırması yapılmadı.

## Dış varsayım

Yok. **Gerçek uç: yok** — istekler yalnız kendi arka ucumuza gider. Ekranlar gerçek arka uçla birlikte koşulmadı; yanıtlar 07 §13 ve DTO'lardan yazılan sahte uçla denendi.

## Belgelerle çelişkiler

1. **`MARKET_BUSY` (⚠).** 04 §7.13 "Sipariş oluşmadı" yazdırır; 07 §13.7'ye göre bu kod kaydın cevabının kaybolduğu hâli de kapsar. Metin 04'teki gibi bırakıldı, kimlik saklanır: yeniden deneme varsa aynı siparişi döndürür. Önceki cevap da kaybolmuşsa "oluşmadı" denmez.
2. **Siparişin oluşup oluşmadığına bakma.** MK20 ve MK21 T196'ya kadar kodda yok; denetim aynı MK19 isteğini yineleyerek yapılır.
3. **`WALLET_CHANGE_COOLDOWN_ACTIVE`** kalan süreyi vermez; süre MK5'in cevabındaki bitiş zamanından yazılır.

## Bilinen sınırlar ve emin olmadıklarım

1. "Siparişlerim" ve "Satıcı paneli" bağlantıları T212'ye kadar 404 verir. "Sonucu öğrenemedik" hâlindeki kullanıcı da oraya yönlenir; yanındaki "Yeniden dene" aynı siparişi bulur.
2. Geçici sipariş sayfası yenilenince özeti kaybeder.
3. Tarayıcı depolamayı engellerse kimlik yalnız açık sayfada yaşar; yenileme yeni kimlik üretir. İkinci siparişi o durumda ilanın tek siparişe bağlı olması engeller.
4. Çince, İspanyolca ve İngilizce metinleri anadili konuşan biri okumadı.
5. Ekran okuyucu ile dinlenmedi; roller, etiketler ve odak testle denetlendi.

## Commit & PR

- PR: #PRNO (taban `feature/pazar-yeri`)
- Başlangıç: çalışma ağacı temizdi; main'in son üç CI koşusu başarılıydı (52738787601, 52738787678, 52735665917)
- E2E sorusu yöneticinindir: ön yüz değişti.
