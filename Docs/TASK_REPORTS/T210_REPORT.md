# T210 — Satışa koyma ve satın alma onayı ekranları (S27, S28)

**Faz:** F10 | **Durum:** ⏳ Doğrulama tur 1 FAIL, düzeltme 1 bitti, yeniden doğrulama bekliyor (⚠ PARA) | **Tarih:** 2027-01-01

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

Veritabanı geçişi, ayar, paket ve ortam değişkeni yok. Arka uçta değişenler: `TelemetryCatalog.cs`; düzeltme 1'de günlük kurulumu (`HostLogging.cs`, `Program.cs`) ve testleri.

## Kararlar

1. **Saklananlar.** Deneme kimliği ve tutarları `localStorage`'da (ikinci sekme de bulmalı), 24 saat. Satış taslağı ve seçilen ağ `sessionStorage`'da. Adres, takas bağlantısı ve ad hiçbirinde yoktur.
2. **Cevapsız denemeyle dönen sayfa** kendiliğinden istek göndermez; o isteğin ağını ve tutarlarını gösterir, değiştirtmez. İlan satıştan kalkmışsa "Sonucu denetle" çıkar; sıradaki teklif sonuç öğrenilene kadar gizlidir, yoksa ikinci siparişe götürürdü.
3. **Öğrenilemeyen eşya** sonuç listesinde "Yayınlanmadı" değil "Sonuç belirsiz" der (04'teki dört sonuca ek; ⚠).
4. **Fiyat rehberi** yalnız görünen satırlar için sorulur. "En ucuza eşitle" basılınca, rehberi bilinmeyen seçili satırlar da sorulur.
5. **Yazma isteğinin süresi 50 saniye.** Önündeki vekil sunucu 60 saniyede keser; ekran ondan önce denetime geçer.
6. **Askıdaki oturum** S03d'yi adres değişmeden gösterir; S03d'nin içeriği ortak bileşene çıkarıldı, kendi sayfası aynıdır.
7. **Çıkışta (⚠).** Satış taslağı, seçilen ağ ve sonucu bilinen denemeler silinir. Sonucu bilinmeyen deneme en çok 24 saat kalır: silinirse yeniden giren kişi aynı ilana yeni kimlikle istek gönderir ve önceki siparişini öğrenemez. Kayıtta adres, bağlantı ve ad yoktur; başka hesaba gösterilmez.
8. **Fiyat rehberi** tek sırada, en az 2,1 saniye arayla sorulur (dakikada en çok 29; sınır 60). Steam fiyatı beş tekrarda da gelmezse "Alınamadı" yazar.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | S27 iki adım, toplu araçlar, yayın özeti | ✓ (tur 1 ✗) | Eşitleme ve yüzde tablo testleri (`trade.test.ts`, `sell.test.tsx`), bozma 5; ad genişliği turda ölçüldü: en dar 193 px |
| 2 | Seçilemeyen eşya ve engeller | ✓ | `sell.test.tsx`, `refusal.parity.test.tsx` |
| 3 | Yoğunluk ve 429'da seçim ve fiyatlar | ✓ | `sell.test.tsx`; bozma 3a–3c |
| 4 | Belirsiz yayın | ✓ | `sell.test.tsx`; bozma 4a–4d |
| 5 | Dört sonuç | ✓ | `sell.test.tsx` |
| 6 | S28 bölümleri, eksik adres U4 ve U17 ile | ✓ | `checkout.test.tsx`. Gerçek Steam onayı yapılmadı |
| 7 | Durum ve engel tabloları, yeniden onay | ✓ (tur 1 ~) | `checkout.test.tsx`: bekleme süresi, kapanan ağ, alanın yanındaki dört ret; bozma 3, 9, 10 |
| 8 | Aynı deneme, aynı kimlik | ✓ (tur 1 ~) | `checkout.test.tsx`: cevapsız istekte sayfa kilitli; "yoğunluk"tan sonra her kod × aynı sayfa, yenileme, ikinci sekme; bozma 1, 2 |
| 9 | Sıradaki teklif kendiliğinden sipariş açmaz | ✓ | `checkout.test.tsx`; bozma 9a, 9b |
| 10 | Bekleme süresi adresten önce; 7 gün ve sıra metni | ✓ | `sell.test.tsx`, `checkout.test.tsx` |
| 11 | Borsadan çekim uyarısı, ödeme süresiyle | ✓ | `checkout.test.tsx` |
| 12 | Askıdaki oturum S03d | ✓ | iki test dosyası |
| 13 | İzleme kataloğu | ✓ | `TelemetryCatalogParityTests` 3/3 |
| 14 | O3, O4, O5, O6 | ✓ (tur 1 ✗) | Yeni tur: 7 genişlik, odaklanan öğenin gerçekten göründüğü ölçüldü; kapalı davranış HTML testinde |

## Doğrulama tur 1 ve düzeltme 1

Tur 1 (`446e36a0`): **FAIL**, 7 S1 + 11 S4. İkinci sipariş, yanlış tutarla sipariş ya da sızıntı bulunmadı. Testler önce yazıldı, eski kodda düştükleri görüldü: S28'de 45, S27 ve kitaplıkta 26 kırmızı. B1 ve B6 yerleşim kusurudur, birim testi görmez; onları tarayıcı turu ölçer (aşağıda).

| Bulgu | Düzeltme |
|---|---|
| B3 (⚠ PARA) ekrandaki toplam gönderilecek siparişinki değil | Deneme, gönderilen ağı ve bütün tutarları saklar. İstek yolda, denetlenirken ya da cevapsızken sayfa onları gösterir; ağ, adres ve bağlantı değiştirilemez. Yenilemede ve ikinci sekmede de böyle |
| B5 (⚠ PARA) 429 belirsizliği siliyor | Belirsizliği yalnız siparişi arayan cevap kaldırır. "Yoğunluk" da cevapsız sayılır. Sonradan başka sekmede yinelenen isteğin belirsizliğini geç gelen ret silemez |
| B4 bekleme süresi kalkıyor | Bitiş zamanı ret metninden ayrı tutulur; ağ değişimi ve adres kaydı onu silmez. "Sonucu denetle", "Yeniden dene" ve S27 de bekler |
| B10 `MARKET_BUSY` metni | 04 §7.13 düzeltildi (07 §13.7 doğruydu); dört dilde "sipariş oluştu mu bilinmiyor, yeniden denemek ikinci sipariş açmaz" |
| B2 eşitleme fiyat yükseltiyor | Yalnız daha pahalı olanlar iner; kaç eşyanın değiştiği ve değişmediği yazar. Tablo testi sunucunun `ListingPriceChanger` kuralıyla aynı |
| B1 fiyat tablosu bozuk | Tablo kendi yerine bakar: dar yerde kart, geniş yerde tablo |
| B6 odaklanan düğme görünmüyor | Yapışkan başlık ve alt çubuk kadar kaydırma payı, iki ekranda |
| B7, B8 "Soruluyor…" ve istek seli | Tek sıra, tek zamanlayıcı (Karar 8). İstek yolda ya da denetlenirken rehber susar, denetim aç kalmaz |
| B9 seçili ağ kapanıyor | Kalan ağ kendiliğinden seçilmez; hangisinin kapandığı yazar, seçim yeniden istenir. S27'de de böyle |
| B11, B12 eksik testler | Eklendi |
| B13 ağ adı izlemeye gidiyor | Pazar yerindeki düğmeden kalktı. P2P'deki aynı düğme değişmedi; 05 §12.12 bunu yazar |
| B15, B16, B18 | Ağ listesi yeniden okunur; bekleme bitince ağ kendiliğinden açılır; aramada I, ı, İ, i aynı harftir; adres kaydının cevabı kaybolursa bakılır, yine bilinmiyorsa öyle yazar |
| B17 çıkıştan sonra kalanlar | Karar 7. Kutu için T211'e not |
| B14 | T211'e not |

**B3'e yol açan öbür yollar (arandı, kapatıldı):** sayfa yeniden okununca tek kalan ağa geçiş; ikinci sekmede gönderim; basışın öbür sekmenin haberinden önce gelmesi; Steam'den `?walletNetwork=` ile başka ağla dönüş; engel çıkınca yeniden sormanın kapanması; satıştan kalkmış ilanın sayfası. **Kapatılmayan:** başka sekmede profildeki adres ya da bağlantı değişirse sunucu sipariş anındaki değeri alır; tutar ve ağ değişmez.

**Ek iş (madde 16): CI'da düşen gizlilik testi** (`AdminMarketAccessTests.Logs_Hold_No_Search_Text_Person_Or_Reason`). Kök neden ölçüldü: bir test sürecindeki bütün sunucular tek ortak günlüğü kullanıyordu; biri kapanınca öbürünün günlüğü susuyordu (70 istek satırı → 0). İki test de artık kendi sunucusunun günlüğünü okur (`HostLog`); gerçek günlük kurulumu değişmedi, yalnız testle ortak kullanılsın diye `HostLogging` sınıfına taşındı. Denetim zayıflamadı: arama metnini günlüğe yazan iki bozma ve ortak günlüğe dönen bozma kırmızı (3/3). Paralel 11 koşunun 10'u 84/84; ilkinde bu testle ilgisiz bir test düştü (bilinen `ParallelTestHostsShareHangfireFilters`, ikinci görülme backlog'a yazıldı).

## Tarayıcı turu

Düzeltme 1'den sonra yeniden koşuldu. Derlenmiş sunucu, sahte arka uç, Chromium. 11 durum × 7 genişlik (375, 768, 820, 1024, 1100, 1152, 1280) × 4 dil × 2 tema = 616 görünüm.

| Denetim | Sonuç |
|---|---|
| Yatay taşma, kutusundan taşan yazı | 0 |
| Tab ve Shift+Tab ile odaklanan öğe görünmüyor (7.616 ölçüm) | 0 |
| Fiyat adımında en dar uzun eşya adı | 193 px (istenen en az 160) |
| Yalnız klavyeyle sipariş (ilk tur) | 8/8 |
| Kontrast | 204 çift, AA altı 0 |

Tur eski iki kusuru görüyor mu: ikisi geri konunca 44 görünümde 156 görünmeyen odak, 278 sorun, ad genişliği 0 px. İlk turda (480 görünüm) bu ikisi ölçülmüyordu; B1 ve B6 o yüzden kaçtı.

## Bozma denemeleri

**Düzeltme 1: 58/58 kırmızı**, bozulmamış kopya yeşil. Doğrulayıcının yeşil kalan üç bozması (12, 34, 35) artık kırmızı.

| Madde | Bozma | Kırmızı |
|---|---|---|
| 1 — ekrandaki ağ ve toplam gönderilenindir | 12 | 12 |
| 2 — belirsizliği yalnız kanıt kaldırır (12 ve 35 burada) | 14 | 14 |
| 3 — bekleme süresi | 7 | 7 |
| 5 — eşitleme ve yüzde | 4 | 4 |
| 8 — fiyat rehberi | 5 | 5 |
| 9 — kapanan ağ, değişen tutar | 3 | 3 |
| 10 — biten sipariş (34), alanın yanındaki dört ret | 5 | 5 |
| 11, 12, 13 | 8 | 8 |

**İlk yapım (tur 1'den önce): 21/21 kırmızı.**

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
| Ön yüz vitest | 1434 geçti, 1 atlandı (eski) |
| Derlenmiş sunucunun HTML'i (`test:html`) | 26/26 |
| Tip denetimi, lint, prettier (`src`), i18n (4 × 3378 anahtar) | temiz |
| Arka ucun birim testleri (CI'ın süzgeci) | 4247 geçti, 1 düştü: `T158i_Ethereum_Balances…`, yük altında düştüğü bilinen süre testi (`BalanceBudgetTestUnderLoad`); ardından API birim testleri iki kez 831/831 |
| `TelemetryCatalogParityTests` | 3/3 |
| Günlük gizliliği testlerinin paralel tekrarı | 11 koşu, yukarıda |
| `dotnet format` | temiz |

**CI'a kalan:** arka ucun bütün entegrasyon testleri, Docker imaj derlemeleri.

**Değişen mevcut testler:** `scripts/market-html.test.mjs` (yeni sayfalar eklendi). Düzeltme 1'de bu task'ın kendi testlerinden, yanlış davranışı bekleyenler değişti (`MARKET_BUSY` metni, eşitleme, tek kalan ağ). `signOut.test.ts`e yeni durumlar eklendi, var olan beklenti değişmedi. Günlük testleri artık kendi sunucusunu okur. P2P testi değişmedi.

## P2P (O1)

P2P testleri değiştirilmeden geçti. Ortak üç bileşene isteğe bağlı alan eklendi (`ItemCard`, `SlowLoadingHint`, `NetworkChoice`); verilmeyince eskisi gibidir. Piksel karşılaştırması yapılmadı.

## Dış varsayım

Yok. **Gerçek uç: yok** — istekler yalnız kendi arka ucumuza gider. Ekranlar gerçek arka uçla birlikte koşulmadı; yanıtlar 07 §13 ve DTO'lardan yazılan sahte uçla denendi.

## Belgelerle çelişkiler

1. **`MARKET_BUSY` — çözüldü.** 04 §7.13 "Sipariş oluşmadı" yazdırıyordu; 07 §13.7'ye göre sipariş oluşmuş olabilir. Düzeltme 1'de 04 ve metin 07'ye uydu.
2. **Siparişin oluşup oluşmadığına bakma.** MK20 ve MK21 T196'ya kadar kodda yok; denetim aynı MK19 isteğini yineleyerek yapılır.
3. **`WALLET_CHANGE_COOLDOWN_ACTIVE`** kalan süreyi vermez; süre MK5'in cevabındaki bitiş zamanından yazılır.

## Bilinen sınırlar ve emin olmadıklarım

1. "Siparişlerim" ve "Satıcı paneli" bağlantıları T212'ye kadar 404 verir. "Sonucu öğrenemedik" hâlindeki kullanıcı da oraya yönlenir; yanındaki "Yeniden dene" aynı siparişi bulur.
2. Geçici sipariş sayfası yenilenince özeti kaybeder.
3. Tarayıcı depolamayı engellerse kimlik yalnız açık sayfada yaşar; yenileme yeni kimlik üretir. İkinci siparişi o durumda ilanın tek siparişe bağlı olması engeller.
4. Çince, İspanyolca ve İngilizce metinleri anadili konuşan biri okumadı.
5. Ekran okuyucu ile dinlenmedi; roller, etiketler ve odak testle denetlendi.

## Commit & PR

- PR: #475 (taban `feature/pazar-yeri`)
- Başlangıç: çalışma ağacı temizdi; main'in son üç CI koşusu başarılıydı (52738787601, 52738787678, 52735665917)
- E2E sorusu yöneticinindir: ön yüz değişti.
