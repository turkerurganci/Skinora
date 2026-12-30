# T209 — Liste, ürün ve satıcı profili ekranları (S24, S25, S26)

**Faz:** F10 | **Durum:** ⏳ Devam ediyor — yapım bitti, doğrulama bekliyor | **Tarih:** 2026-12-31

---

## Yapılan İşler

- **S24 (`/market`).** Süzgeç paneli (1024 px'ten itibaren solda, altında tam ekran), seçili süzgeç etiketleri, sıralama, sayfalama, ızgara / satır seçimi. Hepsi adrestedir.
- **S25 (`/market/items/:itemSlug`).** Ürün bilgisi, "En ucuz teklif" kutusu, teklifler (geniş ekranda tablo, altında kart).
- **S26 (`/market/sellers/:sellerId`).** Etiketler, dört ölçü, uyarı, ilanlar, kendi profili notu.
- **Sunucu okumaları (⚠ GÜVENLİK).** MK3 ve MK4 de ziyaretçinin IP'si ve ülkesiyle sorulur. MK2, MK3 ve MK4 yanıtları alan alan kopyalanır: arka uç fazladan SteamID ya da `assetId` yollasa bile sayfaya geçmez.
- **Girişli kullanıcı.** Sayfa sunucuda girişsiz çizilir; tarayıcı jetonla bir kez daha sorar ve kendi ilanında "Düzenle" çıkar.
- **T208 notları.** (a) Arama sınırı (2–100 karakter, 10 kelime) ekranda yazar, istek gitmez. (b) 1024 px'in altında başlığın üst iki satırı kaydırınca çekilir; sabit kalan yükseklik 154 px'ten 46 px'e indi. (c) MK2, MK3 ve MK4'ün 429'unda bekleme metni çıkar.
- **İzleme kataloğu.** İki sayfa, on bir düğme; seçilen süzgeç ve sıralama kaydedilmez.
- **Metinler.** Dört dilde `marketHome`, `marketProduct`, `marketSeller`. Ortak `marketCommon`'a tek ek: `seller.minutes`. Gizlilik metnine (yalnız pazar yeri açıkken çizilen taslak bölüm) görünüm çerezinin cümlesi eklendi.

Veritabanı geçişi, ayar, paket ve ortam değişkeni yok; başlangıç denetimi değişmedi.

## Kararlar

1. **Anlaşılmayan adres istek göndermez (⚠).** T208 bilinmeyen değeri sessizce atıyordu; o zaman süzgecin dışladığı ürünler görünürdü. Artık nedeni yazar. Bilinmeyen sıralama ve sayfa varsayılana döner (07 §2.7).
2. **Görünüm seçimi çerezde** (`sk_market_view`): ilk HTML seçilen görünümle gelir.
3. **Bulunamayan ürün ve satıcı gerçek 404 döner.** Next bu durumda gövdeyi tarayıcıda çizer; betiksiz tarayıcı boş sayfa görür. Yükleniyor dosyası (`loading.tsx`) bu yüzden yok: akış başlayınca 404 yazılamaz, yasaklı ülkede de başlık görünürdü. Bağlantıyla ilk girişte bu yüzden iskelet yoktur; süzgeç, sıralama ve sayfa değişiminde vardır.
4. **En ucuz teklifin sahibi.** MK3 bunu söylemez. Satırı o sayfada yoksa tarayıcı varsayılan sıralamayı bir kez daha sorar.
5. **Yoğunlukta** teklif satırları durur, "Satın al" çizilmez (⚠).
6. **Tarayıcıda S24'ün listesi okunamazsa** bütün sayfa değil, yalnız liste hata verir; sunucuyla aynı.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Üç ekran 04'e uyar, alanlar 07'den | ✓ | `screens.test.tsx`; 320 sayfalık tarayıcı turu |
| 2 | Adres, paylaşım, geri düğmesi, geçersiz aralık | ✓ | `addresses.test.ts`, HTML testi; tarayıcıda geri düğmesi ve arka uca giden istek sayısı |
| 3 | S09 bağlantısı yok, ilk HTML gizlilik taraması | ✓ | HTML testi: sahte arka uç SteamID, avatar, `assetId` yollar, HTML'de ve gezinme yanıtında yok |
| 4 | "Satın al" girişten aynı teklife döner | ✓ | `screens.test.tsx`, HTML testi, tarayıcı. Gerçek Steam girişi yapılmadı; dönüş adresi denetlendi |
| 5 | Dar ekran | ✓ | `screens.test.tsx` (pencere, odak), 375 px turu |
| 6 | S24 ayarları, görünüm, "ilk ilanı sen koy" | ✓ | `screens.test.tsx` (altı hâl), HTML testi |
| 7 | S25 kutusu, "En ucuz", "Düzenle" | ✓ | `screens.test.tsx`, `lib/api/market.test.ts`. En düşük toplamlı ağı arka uç seçer (MK3), ekran onu yazar |
| 8 | S26 nedeni yazmaz | ✓ | `screens.test.tsx` |
| 9 | Yasaklı ülke | ✓ | HTML testi: üç ekran, HTML ve gezinme yanıtı |
| 10 | İzleme kataloğu | ✓ | `TelemetryCatalogParityTests` 3/3, `tracker.test.ts` |
| 11 | O1, O3, O4, O5, O6 | ✓ | Aşağıda |

## P2P (O1)

P2P sayfası, bileşeni ve metni değişmedi; mevcut P2P testleri değiştirilmeden geçti. Ortak iki yer değişti: ziyaret kaydı artık bir seçim kutusundaki boş `data-track-detail`'i de sayar (P2P'de böyle bir kutu yok), gizlilik metninin eki yalnız pazar yeri açıkken çizilir. Piksel karşılaştırması bu görevde yapılmadı.

## Tarayıcı turu

Derlenmiş sunucu, sahte arka uç, Chromium. 8 sayfa / durum × 5 genişlik (375, 768, 820, 1024, 1280) × 4 dil × 2 tema = 320 görünüm.

| Denetim | Sonuç |
|---|---|
| Yatay taşma, örtüşen bağlantı / düğme, hidrasyon uyarısı | 0 |
| Kutusundan taşan öğe | yalnız aşınma çubuğunun ucundaki işaret, 2 px (T208 bileşeni; dokunulmadı) |
| Etkileşim (17 adım): `/`'dan süzünce panel açık kalır, 40 Tab panelde kalır, odak düğmeye döner, geri düğmesi, yanlış aralık istek göndermez, satır görünümü yenilemede kalır | 17/17 |
| Kontrast | 204 çift, AA altı 0 |

Tur bir kusur buldu: `/`'da ilk süzgeçten sonra panel kapanınca odak kayboluyordu. Düzeltildi; sonra etkileşim turu ve HTML testi yeniden koştu, 320 görünümlük tur koşmadı (değişen yalnız odak kodu).

## Bozma denemeleri

Her bozma uygulandı, test koşuldu, geri alındı: **18/18 kırmızı.**

| # | Bozma | Kırmızı test |
|---|---|---|
| 1–2 | Anlaşılmayan adreste ürün istenir (sunucu / tarayıcı) | 1 / 1 |
| 3 | Kapalı ya da yasaklıyken ürün ve satıcı istenir | 2 |
| 4 | Ters aralık kabul edilir | 4 |
| 5–6 | Fazladan alan kopyalanır (satıcı / teklif) | 3 / 1 |
| 7–8 | Her ürün adresi / SteamID satıcı kimliği olarak kabul edilir | 1 / 1 |
| 9 | Kendi ilanında "Satın al" | 1 |
| 10 | Girişten sonra teklif unutulur | 1 |
| 11 | Yoğunlukta "Satın al" çizilir | 1 |
| 12 | "En ucuz" etiketi yanlış satırda | 1 |
| 13 | En ucuz teklifin sahibi sorulmaz | 1 |
| 14 | Yoğunlukta "ilk ilanı sen koy" | 2 |
| 15 | Görünüm hatırlanmaz | 1 |
| 16–17 | Seçilen silah ziyaret kaydına gider (ekran / kayıt) | 1 / 1 |
| 18 | Yasaklı ülkede girişliye yeniden sorulmaz | 2 |

17. bozma ilk denemede yakalanmadı: testteki `AK-47` zaten kayıt biçimine uymuyordu. Test `Negev` ile düzeltildi.

## Test Sonuçları

| Koşu | Sonuç |
|---|---|
| Ön yüz vitest | 1110 geçti, 1 atlandı (eski) |
| Derlenmiş sunucunun HTML'i (`test:html`) | 22/22 |
| Tip denetimi, lint, prettier, i18n (4 × 3101 anahtar), kontrast | temiz |
| `TelemetryCatalogParityTests` | 3/3 |
| `dotnet format --verify-no-changes --severity error` | temiz |

**CI'a kalan:** arka ucun bütün testleri (değişen tek dosya `TelemetryCatalog.cs`), Docker imaj derlemeleri.

**Değişen mevcut test (hepsi T208'in pazar yeri testi, Kararlar 1 ve 6 yüzünden):**

- `lib/market/market.test.ts`: `q=a` ve `category=rifle` artık atılmaz, sorun sayılır.
- `lib/api/market.test.ts`: listenin 429'unda sayfa açık kalır, yalnız liste bekletir.
- `scripts/market-html.test.mjs`: `?q=a&category=STICKER` artık ürün istemez.
- `marketServer.test.ts`, `market.test.tsx`: yalnız sorgu nesnesinin biçimi.

## Dış varsayım

Yok. **Gerçek uç: yok** — istekler yalnız kendi arka ucumuza gider. Ekranlar gerçek arka uçla birlikte koşulmadı; yanıtlar 07 §13.4 ve DTO'lardan yazılan sahte uçla denendi.

## Bilinen sınırlar ve emin olmadıklarım

1. "Satın al" ve "Düzenle" S28 ile S30'a gider; o sayfalar T210 ve T212'ye kadar 404 verir.
2. Girişli kullanıcı kendi ilanında, tarayıcının cevabı gelene kadar kısa süre "Satın al" görür. Cevap gelmezse öyle kalır; kendi ilanını almayı siparişi açan uç engellemelidir (T210'da bakılmalı).
3. MK4 nadirlik ve StatTrak alanı vermez; S26 kartında nadirlik karesi çoğu eşyada yoktur, StatTrak yalnız adda yazar. 04 §7.11 "S24 kartları" der.
4. Silah listesi ön yüzde sabittir (arka uçta kapalı liste yok). Listede olmayan silah arama ve bağlantıyla çalışır; eldivende silah seçimi yoktur.
5. Girişli kullanıcı S25 ve S26'da sayfa başına bir ya da iki ek istek yapar; 07 §13.1'in sınırından düşer.
6. Çince, İspanyolca ve İngilizce metinleri anadili konuşan biri okumadı.

## Commit & PR

- PR: #PRNO (taban `feature/pazar-yeri`)
- Başlangıç: çalışma ağacı temizdi; main'in son üç CI koşusu başarılıydı (52738787601, 52738787678, 52735665917)
- E2E sorusu yöneticinindir: ön yüz değişti.
