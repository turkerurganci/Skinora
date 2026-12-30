# T208 — Pazar yeri başlığı, giriş sayfası, görünüş ve ortak bileşenler

**Faz:** F10 | **Durum:** ✓ Tamamlandı — doğrulama tur 1 PASS | **Tarih:** 2026-12-30

---

## Yapılan İşler

- **Giriş adresleri.** `/`: pazar yeri açıkken girişsize S24, girişliye panel; kapalıyken bugünkü açılış. `/market`: S24. `/private-sale`: tanıtım sayfası; kapalıyken `/`'a döner.
- **S24'ün girişi.** Tanıtım bandı, üç güvence (süre ve oran ayardan), ürün kartları, arama ve kategori. Süzgeç, sıralama, sayfalama ve görünüm seçimi T209'dadır.
- **Çerçeve.** İki satırlı başlık, sütunlu alt bilgi, kapalı ekranı, yasaklı ülkede S03a, okunamadı ekranı, askıdaki oturum başlığı.
- **P2P başlığı.** Açıkken "Pazar yeri" bağlantısı; hesap menüsünde "Siparişlerim" ve "Satıcı paneli". Menü ayrı dosyaya alındı, iki başlık aynısını kullanıyor.
- **Tema.** Varsayılan yalnız açıkken açık renk; kayıtlı tercih korunur; ilk HTML'e yazılır.
- **Sunucu okumaları (kriter 2a).** Ön yüz sunucusu MK1 ve MK2'yi ziyaretçinin IP'si ve ülkesiyle sorar. `nginx.conf`'un `location /` bölümü ülkeyi artık ezerek yazıyor.
- **Hukuk metinleri.** `/privacy` ve `/terms`'te alıcının SteamID'sinin işlemde kaldığı yazıyor; pazar yeri bölümleri dört dilde taslak.
- **Dört dil.** On yeni metin ad alanı. İzleme kataloğu: iki sayfa, dokuz düğme.
- **CI.** "2. Build" işine derlenmiş sunucunun HTML'ini okuyan adım eklendi (`npm run test:html`).

Veritabanı geçişi, ayar ve paket yok. Yeni ortam değişkenleri: `INTERNAL_API_URL`, `TRUST_PROXY_HEADERS` (compose dosyalarında, DEPLOY_RUNBOOK §B).

## Sonraki görevler neyi alacak

Bileşenler `frontend/src/components/market`; örnekleri geliştirme ortamında `/dev/components#market`.

| Görev | Bileşen | Metin ad alanı |
|---|---|---|
| T209 (S24–S26) | `MarketHome`, `ProductCard`, `ProductRow`, `OfferBox`, `WearBar`, `SellerMetrics`, `SellerName`, `MarketTag` ("En ucuz"), `RarityMark`, `ItemVariant`, `NetworkChoice` (S25 kutusu); sunucu okumaları `lib/market/server` | `marketHome`, `marketProduct`, `marketSeller` |
| T210 (S27, S28) | `OfferBox`, `NetworkChoice`, `WearBar`, `SellerMetrics`, `StatusBox`, `MarketClosed` | `marketSell`, `marketCheckout` |
| T211 (S29) | `OrderProgress`, `StatusBox`, `SellerMetrics` | `marketOrder` |
| T212 (S30, S31, P2P etkileri) | `AvailabilitySwitch`, `StatusBox`, `MarketTag` (durum etiketleri), `ProductRow`; `UserMenu` ve `Header`'daki kapalıyken menü kuralı | `marketSelling`, `marketOrders` |
| T213 (S32) | `MarketTag`, `StatusBox` | `adminMarket` |

Hepsi `MarketShell`'i kullanır (T213 hariç: yönetici çerçevesi). `marketCommon` ortaktır; ekran görevi yalnız kendi ad alanına yazar. Tek anahtar bulunan ad alanları (`title`) yer tutucudur.

## Kararlar

1. **Açık mı bilgisi bellekte (⚠).** Her sayfanın teması ve menüsü buna bağlı; sayfa başına sormak ziyaretçinin dakikada 60 hakkını yerdi. 15 saniyeden sonra arkada yenilenir, sayfa beklemez. Hiç okunamadıysa ya da bilgi 60 saniyeden eskiyse kapalı sayılır, yani site bugünküdür. Bedeli: kapatma, trafik varken yaklaşık 15 saniye, arka uç okunamıyorken ya da site sessizken en çok 60 saniye geç görünür; arka ucun kendi 15 saniyelik önbelleği buna eklenir. `/market`'in kendisi her seferinde sorar. (Kapanışta değişti; ilk hâlinde üst sınır yoktu.)
2. **Ülke kuralı ve oturum.** Oturum yalnız tarayıcıda bilindiği için sunucu girişliyi ayıramaz. Engel dönerse ve kullanıcı girişliyse sayfa tarayıcıdan jetonla bir kez daha sorar (07 §13.3: kural girişliye uygulanmaz).
3. **Yasaklı ülkede adres değişmez.** S03a aynı adreste çizilir; pazar yeri başlığı da yoktur.
4. **Hukuk bölümleri yalnız pazar yeri açıkken çizilir** ve "taslak" notu taşır (`MARKETPLACE_TEXT_IN_FORCE = false`). Sözleşme sürümü yükseltilmedi: yürürlüğe koyma sahibin kararı (soru 9). Belge bütünlüğü için bu iki sayfa "siz" dilinde kaldı.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Başlık, alt bilgi, belirteçler, bileşenler; `ItemImage` P2P'de aynı | ✓ | `market.test.tsx`; görüntü karşılaştırması |
| 2 | `/`, `/private-sale`, girişli / girişsiz, kapalı | ✓ | `market-html.test.mjs`; `MarketHome` ve `LandingPage` testleri; tarayıcıda girişli `/` → `/tr/dashboard` |
| 2a | IP ve ülke taşınır, tarayıcı değiştiremez | ✓ (nginx'in Docker testi CI'da) | `visitorHeaders.test.ts`, `marketServer.test.ts`, `market-html.test.mjs` ("a browser cannot choose…"), `edge-realip.test.mjs` |
| 3 | Tema | ✓ | `theme.test.tsx`; HTML testi; tarayıcıda belge boyunca tek tema değeri görüldü |
| 4 | Kapalı ekranı | ✓ | `market.test.tsx`, HTML testi. Süren sipariş kuralı T212 |
| 5 | Ad alanları dört dilde | ✓ | `market.test.ts`; i18n denetimi (4 × 2983 anahtar) |
| 6 | "Sen" ve "eşya"; P2P metni değişmez | ✓ | `market.test.ts`; değişen P2P metni yalnız hukuk sayfalarında (kriter 10) |
| 7 | Başlığın üç hâli, S27'ye dönüş, yasaklı ülke | ✓ | `market.test.tsx`; HTML testi `/`, `/market`, `/market?q=` için hem HTML hem sayfa içi gezinme yanıtı |
| 8 | Ağ listesi, üç eşik | ✓ | `market.test.tsx` (beş ölçü çeşidi, dört ağ hâli) |
| 9 | İzleme kataloğu | ✓ | `TelemetryCatalogParityTests` 3/3, `actionKeys.test.ts` |
| 10 | Hukuk metinleri | ✓ (taslak) | `legal.marketplace.test.tsx`, `legal.test.tsx` |
| 11 | O1, O3, O4, O5, O6 | ✓ (doğrulamada "~"; tablet örtüşmesi kapanışta düzeltildi) | Aşağıda ve "Kapanış" bölümünde |

## P2P önce / sonra (O1)

Görevden önceki ve sonraki derleme aynı sahte arka uçla, pazar yeri kapalıyken açıldı ve görüntüler piksel piksel karşılaştırıldı: 14 sayfa × koyu / açık × 1280 / 375 px = 56 çift.

| Sayfa | Fark |
|---|---|
| Açılış, ülke engeli, askı, panel, yeni işlem, işlem detayı, profil, ayarlar, bildirimler, herkese açık profil | 0 piksel (40 / 40) |
| Giriş | 4 çiftin 3'ü 0; açık temada 375 px'te 7 piksel. Sayfanın kodu değişmedi; kenar yumuşatması olduğunu tahmin ediyorum, ayrıca ölçmedim |
| Destek | yalnız "son güncelleme" tarihi (815–819 piksel) |
| Sözleşme, gizlilik | tarih ve düzeltilen SteamID cümleleri; sayfa 24–199 px uzadı |

Yatay taşma ve hidrasyon uyarısı iki tarafta da 0. İşlem ekranı tek durumda (alıcı ödeme bekliyor), yeni işlem ekranı ilk adımda çekildi.

Zorunlu P2P değişiklikleri:

| Değişiklik | Dayanak |
|---|---|
| Açıkken `/` pazar yeri, tanıtım `/private-sale` | 02 §24.1 istisna 8 |
| Açıkken varsayılan tema açık renk | istisna 9 |
| Açıkken başlıkta ve menüde pazar yeri bağlantıları; tanıtım bağlantıları `/private-sale`'e gider | istisna 10 |
| Hukuk sayfalarındaki SteamID cümleleri ve tarih (kapalıyken de) | kriter 10 |
| Tema düğmesinin simgesi ilk HTML'de de doğru (önce açık temalı ziyaretçide hidrasyondan sonra değişiyordu) | kriter 3 |

## Yeni ekranlar

| Denetim | Sonuç |
|---|---|
| 12 sayfa / durum × 2 tema × 2 genişlik (tr, en, es, zh; girişli ve girişsiz) | 48 çekim: yatay taşma 0, hidrasyon uyarısı 0, tema değişimi 0 |
| Kapalı ekranı, girişli ve girişsiz, iki genişlik | taşma 0, uyarı 0 |
| Bileşen örnekleri, 375 ve 1280 px, iki tema | taşan öğe 0; anahtarın dokunma yüksekliği 44 px |
| Klavye: `/market`'te ilk 24 sekme durağı | hepsinde odak çizgisi görünür, sıra ekrandaki sıradır |
| Kontrast | 204 çift, AA altı 0 |

Tarayıcı makinede kuruluydu (Chromium). Görüntüler repoya konmadı.

## Bozma denemeleri

Her bozma uygulandı, test koşuldu, geri alındı.

| # | Bozma | Kırmızı |
|---|---|---|
| 1 | IP `X-Forwarded-For`'dan okunur | 3 |
| 2 | Ülke `CF-IPCountry`'den de okunur | 1 |
| 3 | Güven bayrağı yok sayılır | 1 |
| 4 | Reddedilen ziyaretçi için de ürün istenir | 4 |
| 5 | `GEO_BLOCKED` tanınmaz | 3 |
| 6 | nginx `/`'da ülkeyi ezmez | 1 |
| 7 | P2P başlığı bağlantıyı kapalıyken de çizer | 1 |
| 8 | Hesap menüsü bağlantıları kapalıyken de çizer | 1 |
| 9 | Varsayılan tema hep açık renk | 1 |
| 10 | Tema düğmesi ilk HTML'deki temayı bilmez | 1 |
| 11 | "Yeni satıcı" iki kez yazar | 1 |
| 12 | Puan yokken 0 yazar | 2 |
| 13 | Tek ağda da seçim çizilir | 1 |
| 14 | Hukuk bölümü kapalıyken de çizilir | 1 |
| 15 | Girişsiz "Satışa koy" girişe gitmez | 1 |
| 16 | `/` girişliyi panele göndermez | 1 |
| 17 | `/private-sale` ön yüz kataloğundan çıkarılır | 1 (`TelemetryCatalogParityTests`) |
| 18 | Derlenmiş sunucu: kapalıyken `/private-sale` yönlenmez | 1 |
| 19 | Derlenmiş sunucu: tema hep koyu yazılır | 1 |
| 20 | Derlenmiş sunucu: reddedilen ziyaretçinin sayfasına ürün verisi konur | 1 |

18–20 tek derlemede birlikte uygulandı; her birini ayrı test yakaladı.

## Test Sonuçları

| Koşu | Sonuç |
|---|---|
| Ön yüz vitest | 1033 geçti, 1 atlandı (eski); yapımda 1005 |
| Derlenmiş sunucunun HTML'i (`test:html`) | 15/15; yapımda 12 |
| Tip denetimi, lint, prettier, i18n, kontrast, `npm audit` | temiz |
| Arka uç birim, bütün çözüm (CI süzgeci) | 3974/3974 |
| `Skinora.API.Tests` izleme entegrasyonu (gerçek SQL Server) | 88/88 |
| `dotnet format --verify-no-changes --severity error` | temiz |
| `scripts/nginx` testleri (kapanışta) | 37/37, atlanan yok: gerçek nginx ile sahte `X-Real-IP` / `X-Country-Code` bölümü de koştu |

**CI'a kalan:** Docker imaj derlemeleri.

**Değişen mevcut test:** yalnız `scripts/nginx/edge-realip.test.mjs`: sahte başlıklara iki ad eklendi, ön yüzün ülkeyi gördüğü sınanıyor, Docker istemeyen bir test eklendi. P2P testleri değişmedi.

## Dış varsayım

Yok. **Gerçek uç: yok** — istekler yalnız kendi arka ucumuza gider. Ön yüz gerçek arka uçla birlikte koşulmadı; MK1 ve MK2 yanıtları DTO'lardan yazılan sahte uçla denendi.

## Bilinen sınırlar ve emin olmadıklarım

1. **Kurulum sırası (⚠ GÜVENLİK).** Yeni ön yüz eski `nginx.conf` ile kurulursa tarayıcının yazdığı `X-Country-Code` geçer. nginx önce yenilenir (DEPLOY_RUNBOOK §B, §K.10).
2. `/market/sell`, `/market/orders`, `/market/selling`, ürün ve satıcı bağlantıları T209–T212'ye kadar 404 verir. Pazar yeri kapalı olduğu sürece P2P'den ulaşılmaz.
3. Açık bir sekmede pazar yeri açılıp kapanırsa başlık ve tema sayfa yenilenince değişir.
4. Kapalı ekranında pazar yeri başlığı ("Satışa koy", kategoriler) çizilmeye devam eder. 04 §7.8 yalnız menü bağlantılarını söylüyor; T212'de bakılmalı.
5. Hesap silme uyarısı ("Tüm kişisel verileriniz silinecek") alıcının SteamID'sinin kaldığını söylemiyor. S10 T212'nin; plana not düşüldü.
6. Yasaklı ülkede ve kapalıyken sayfa 200 döner, 403 / 503 değil.
7. Çince, İspanyolca ve İngilizce metinleri anadili konuşan biri okumadı.

## Kapanış (doğrulama tur 1: PASS; 1 S2, 10 S4)

| Bulgu | Sonuç |
|---|---|
| S2-1 açıkken P2P başlığında "Yeni işlem" bağlantının üstüne biniyor | Düzeltildi: açıkken bağlantı satırı ve menüdeki karşılığı 1024 px eşiğinde (`navBreakpoint`), kapalıyken 768 px |
| S4-1 testi olmayan beş davranış | Testleri yazıldı, her birinde bozma |
| S4-2 arka uç donunca bütün sayfalar bekliyor | Düzeltildi: tek soru, eldeki bilgiyle çizim, ilk cevapta en çok 0,5 sn bekleme, 60 sn üst sınır (⚠ Kararlar 1) |
| S4-3 bozuk gövde 500 | Düzeltildi: MK1 ve MK2 gövdesi okunurken denetlenir; sunucuda ve tarayıcıda "okunamadı" |
| S4-5 MK2'nin 429'unda "sorun bizde" | Düzeltildi: bekleme metni. 11 ve üzeri kelimelik arama T209'a not |
| S4-6 kurulum sırası | DEPLOY_RUNBOOK §K.10'a T208 maddesi |
| S4-8 kullanılmayan iki metin | Kullanılmadığı arandı, dört dilden silindi |
| S4-4, S4-7, S4-9 | Plana not: T218, T212, T209 |
| S4-10 ve kapalıyken yönetici başlığındaki örtüşme | Backlog `PrivateSaleHeaderOverlapOnTablet` ⚪ |

**Örtüşme ölçümü** (Chromium, derlenmiş sunucu; 768, 800, 820, 900, 1023, 1024, 1280 px × tr, en, es, zh × sıradan ve yönetici = 56 durum). Başlıktaki bütün bağlantı ve düğmelerin kesişimi ölçüldü.

| | Önce | Sonra |
|---|---|---|
| Açık: örtüşen durum | 14 / 56, en çok 143 px (yönetici, es, 800 px) | **0 / 56** |
| Açık: satır ile "Yeni işlem" arasındaki en dar boşluk | — | 20 px (yönetici, es, 1024 px) |
| Açık: her bağlantı ya satırda ya menüde, tam bir kez | — | 56 / 56 |
| Kapalı: başlık ve açık menü görüntüsü | — | 112 / 112 dosya bayt bayt aynı |

Kapalıyken yönetici hesabındaki eski örtüşme (4 durum) O1 gereği duruyor.

**Donmuş arka uç** (derlenmiş sunucu, aynı anda üç sayfa): önce en hızlısı 2,6–2,9 sn; sonra 0,2 sn, arka uç cevap verirken 0,2–0,7 sn.

**Bozmalar:** 19 bozma, 19'u kırmızı: satır eşiği, menü eşiği, kapalıyken geniş eşik, tek soru, eldeki bilgiyle beklemeden çizim, 60 sn üst sınır, 0,5 sn bekleme, geç gelen eski cevap, hatada son cevap, 5 sn hata belleği, 429'un susturmaması, 2 sn zaman sınırı, MK1 gövdesi, MK2 gövdesi, tarayıcıda MK2 gövdesi, 429 nedeni (okuma ve ekran), `ItemImage` varsayılanı, onay süresinin yuvarlanması. Ayrıca düzeltmeden önceki derleme yeni üç HTML testinin üçünde de kaldı.

`visitorHeaders.ts`, `nginx.conf` ve arka uç kodu kapanışta değişmedi.

## Commit & PR

- PR: #459 (taban `feature/pazar-yeri`)
- Başlangıç: çalışma ağacı temizdi; main'in son üç CI koşusu başarılıydı (52738787601, 52738787678, 52735665917)
- E2E sorusu yöneticinindir: `docker-compose.e2e.yml` ve ön yüz değişti.
