# T172i — Arayüz elden geçirme: admin dışı bütün sayfalar (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı — (1)–(7); deneme yayınına kuruldu 2026-12-13 (`e40258a6`) | **Tarih:** 2026-12-12

---

Görev iki ayakta yapıldı: **para ve güvenlik ayağı** (K1, K2, Orta 16; dal `task/T172i-para`, ana dala `6531fc58` ile birleşti) ve **tasarım ayağı** (görsel yenileme, adım 1–6; dal `task/T172i-arayuz`). Ayak notları: `f9-handoff\T172i_PARA_NOTLARI.md`, `f9-handoff\T172i_TASARIM_NOTLARI.md` (f9-handoff = `C:\Users\teknodeveloper\.claude\projects\c--projects-Escrow\f9-handoff\`). Tur raporu: `Docs/TEST_REPORTS/UI_TOUR_2026-12-11.md`. Görüntüler repoda değil: `f9-handoff\ui-tour-2026-12-11\shots\` (önce: A/B/C önekli; sonra: `after1…`, `s3b`, `s5`…`s10lang`).

## Yapılan İşler

### Para ve güvenlik ayağı (⚠ PARA)
- **K1** — satıcı = alıcı reddi. Oluşturmada (STEAM_ID) 422 `SELF_TRADE_NOT_ALLOWED` (yeni kod, 07 §7.2); hiçbir şey yazılmaz. Kabulde iki yolda 403 `NOT_A_PARTY` (STEAM_ID dalında satıcı kontrolü yöntem dalından öne alındı; OPEN_LINK'te zaten vardı). Sihirbaz 3. adımda "Kendi SteamID'nizi giremezsiniz" (4 dil).
- **K2** — `paymentEvents` gerçek defter kayıtlarından (`PaymentEventProjector`: gelen ödeme ↔ iade eşlemesi tür + zaman + tutarla; eşleşmeyen iade de gösterilir); detay ve liste aynı projeksiyonu kullanır. Yeni alanlar (07 §7.5): `incomingTxHash`, `refundAmount`, `refundFee`, `refundStatus`, `refundedAt`; listede `paymentIssue` (07 §7.1). Ön yüzde `PaymentEventBanners` zaman çizelgesi.
- **Orta 16** — ölçüldü, hata doğrulandı (ilk adres kaydı → `422 PAYOUT_ADDRESS_COOLDOWN_ACTIVE`). Düzeltme: kullanıcının o türde hiçbir ağda adresi yokken yaptığı ilk kayıt `ChangedAt`'i damgalamaz; değiştirme, aynı adresi yeniden kaydetme ve başka ağda ilk adres (T147 xv) yine 24 saat bekler.
- Bozma deneyi: 11 satır bilerek bozuldu, hepsi kırmızıya döndü (biri ilk koşuda yeşil kaldı → ek test) — tablo `T172i_PARA_NOTLARI.md` "Kırma deneyi".

### Tasarım ayağı
- **Adım 1–2** (`b6c5952d`): tasarım sistemi (`@theme` belirteçleri, koyu varsayılan + açık tema, camgöbeği vurgu, Inter Variable, lucide ikonları, logo/favicon), ortak bileşenler, başlık/alt bilgi, açılış, giriş + `auth/*`, hukuk, destek, 404, hata hâlleri, sekme başlıkları; 04 §11.
- **Adım 3** (`6a2c8b92`, `9389b8d0`, `2225131e`): panel baştan ("senin hamlen" şeridi, satır başına rol), sayfalayıcı (Orta 13 kök nedeni: backend `totalPages` göndermiyor), oturum bekleme durumu, sihirbaz özeti ve çift tık kilidi, profil (oranlar ×100), ayarlar (tema bölümü, Telegram talimatı), bildirimler (ikon, gövde, bildirim dili kök nedeni), kabul formu, davet (K3 ön koşul kartı).
- **Adım 4** (`576471d2`): işlem detayı ve ödeme ekranı (QR, büyük tutar + kopyala, tek geri sayım, rol bilen kart, zaman çizgisi, taraflar, iptal/bayrak/donma metinleri).
- **Adım 5** (`382eb3f5`, `140b9434`, `ed5ca2cb`): sekmeler arası yenileme kilidi, 4xx yeniden denenmez, ortalı modal, ikonlar, admin duman testi (iki tema; admin üst çubuğu düzeltmesi), 04 §11.8 (v4.19), backlog.
- **Adım 6** (`66fab2e7`): arayüz dili — TR "siz" (173 değer), düğme/etiket büyük harf kuralı (TR, EN), ES ölçüldü (değişiklik yok).

## Etkilenen Modüller / Dosyalar
- `origin/main...HEAD`: 232 dosya, +11818 / −2856 (`git diff origin/main...HEAD --stat`).
- Backend: `Skinora.Transactions` (`TransactionCreationService`, `TransactionAcceptanceService`, `PaymentEventProjector`, `TransactionDetailService/Dto`, `TransactionListService/Dtos`, `TransactionErrorCodes`), `Skinora.Users` (`WalletAddressService`), `Skinora.Notifications` (`NotificationInboxService`, `NotificationListItemDto`: `detail`), `Skinora.Admin` (`AdminUserService`: `SetAt`), `TransactionsController`; ilgili testler.
- Frontend: tasarım sistemi, ortak bileşenler, admin dışı bütün sayfalar, i18n (4 dil), yeni `lib/utils/tradeUrl.ts`; `e2e/tour/` tur betikleri.
- Belgeler: 04 UI Specs (§11 tasarım dili, §11.8, §7.3 satırı), 07 v4.33 (para ayağı v4.31, tasarım ayağı v4.32, doğrulama tur 2 v4.33), 06 v6.45, `DEFERRED_BACKLOG.md`, bu rapor, `UI_TOUR_2026-12-11.md`.
- Doğrulama tur 2 düzeltmeleri: `Skinora.Notifications` (bildirim şablonları 4 dil, `EmergencyHoldApplied`/`BuyerAccepted`/`PaymentReceived`/`HappyPathMilestone`/`PaymentRefunded`/`FlagResolved` tüketicileri, yeni `TransactionItemNameLookup`), `Skinora.Realtime` (`EmergencyHoldAppliedRealtimeConsumer`), `Skinora.Transactions` (`PaymentEventProjector.RefundStatusOf`, `HoldInfoDto`), ön yüz `TransactionDetailHoldInfo`; ilgili testler.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Tasarım sistemi: belirteçler, koyu varsayılan + açık tema (başlık ve Ayarlar; tercih saklı, yanıp sönme yok), camgöbeği vurgu, 4 aile rozet, marka yazı tipi, `tabular-nums`, ikon kütüphanesi (emoji yok), logo/favicon/sekme başlıkları, kontrast AA | ✓ | `b6c5952d`, `9389b8d0` (Ayarlar tema bölümü), `382eb3f5` (ikonlar). Tema: `<html data-theme>` + `sk_theme` çerezi sunucuda okunur (satır içi betik yok). Kontrast: `frontend/scripts/contrast-check.mjs`, iki temada bütün çiftler ≥ 4,83:1 (açık tema düğme/bağlantı #0F766E, beyaz üstü 5,47:1). Yanıp sönmenin tarayıcıda ayrıca ölçüldüğü notlarda yok — mekanizma ilk boyamada doğru tema verecek biçimde kurulu |
| 2 | Ortak bileşenler: düğme, kart, rozet, modal (ortalı, bütün `<dialog>`'lar), bildirim balonu, iskelet (3 sn sonra metin), boş hâl, hata hâli (dönüş yolu; 500/çevrimdışı/401/429/bulunamadı/erişim yok ayrı metin), eşya görseli (nadirlik ışığı, siluet), `prefers-reduced-motion` | ✓ | Tur 1'de ✗ idi (S3-2: sayfalar hatayı `ErrorState`'e geçirmiyordu, tür metinleri hiç çıkmıyordu). `7b383736` ile kapandı: bütün `ErrorState` sayfaları hatayı `error` ile verir, 401/403/404/429/5xx/çevrimdışı ayrı metin, 429'da geri sayımlı yeniden deneme. **Tur 2 bağımsız ölçüm:** ✓ — 429'da 6 sn'de 2 istek (fırtına yok), bozma F12 (429 → genel metin) ve F13 (detay sayfası hatayı vermiyor) yakalandı; `<dialog>` ortalaması `globals.css`; görseli olmayan eşyada silah silueti bütün görüntülerde. Diğer bileşenler: `b6c5952d`, `382eb3f5` (modal), `2225131e` (`ItemImage`), `382eb3f5` (`SlowLoadingHint`) |
| 3 | Admin dışı her sayfa yeni dille, kullanıcı gözüyle; 1440 + 390, iki tema; 4 dilde taşma/çevrilmemiş metin yok; admin bozulmaz (iki temada duman turu) | ✓ | Görüntüler: `shots/after1…`, `s3b`, `s5`, `s6`, `s7`, `s8`, `s10lang` (TR, 1440 + 390, iki tema). Admin duman: `shots/s9admin`, `s9admin2` (admin üst çubuğu koyu temada açık kalıyordu → düzeltildi, `140b9434`). i18n: `npm run i18n:check` 4 dil 1991 anahtar eşit (2026-12-12 ölçüldü). EN/ES/ZH ekranlarında taşma taramasının kapsamı notlarda yazılı değil (ES yalnız hitap ölçüldü, ZH'ye dokunulmadı) → doğrulamada bakılacak |
| 4 | Tur bulguları: 3 Kritik, 27 Orta, 18 Düşük kapanır ya da gerekçesiyle backlog'a yazılır; K1/K2/K3, Orta 8, Orta 16; 4 backlog satırı; Next "SecurityFatalError" | ✓ | Tur 1'de ✗ idi: K1 oluşturma kapısı ASCII olmayan rakamla aşılıyordu (S3-1, tam genişlik → 201 `SellerId = BuyerId`) ve yanlış token olayı USDT gibi yazılıyordu (S1-1). İkisi `4c46856a` (birleşme `c6516b8e`) ile kapandı: `IsSteamId64` yalnız ASCII + ikinci katman `buyerId == seller.Id`, takas bağlantısı ayrıştırıcısı yalnız ASCII; olayda `token`/`tokenContract`. **Tur 2 bağımsız ölçüm:** ✓ — tam genişlik, Arapça-Hint, Devanagari, sıfır genişlikli boşluk, baştaki sıfır, 32 bit ID hepsi 400; satıcının kendi ID'si 422; kabulde iki yöntemde 403 `NOT_A_PARTY`; K2 olayları gerçek defterden, USDC doğru; Orta 16 ✓; Orta 1–27 tek tek tarandı. Tur 2'de kalan küçük parça (Orta 7 — üç bildirim gövdesinde eşya adı yok, S4-2) bu turda kapandı (aşağıda "Doğrulama turları"). 4 backlog satırı ✅ (`ConfirmDialogsOpenTopLeft`, `AcceptFormTradeUrlEmpty`, `MultiTabSessionRevoked`, `TelegramLinkInstructionMismatch`); Next 16.5.1, derlemede SecurityFatalError yok (tur 2 ölçümü) |
| 5 | Testler: mantık düzeltmelerine birim/bileşen testi (kritik satırlar bozulup yakalanır); e2e süitleri yeşil; tur betikleri `e2e/tour/`, önce/sonra görüntüleri; bağımsız değerlendirmede her ana ekran ≥ 8/10, açık Kritik/Orta görsel bulgu yok; son söz sahibin | ✓ | Birim/bileşen: aşağıdaki "Test Sonuçları" (frontend 559/559 bu kapanışta ölçüldü); bozma: para ayağı 11 satır (`T172i_PARA_NOTLARI.md`), ön yüzde kasıtlı kırma (sekmeler arası kilit 3 test, kabul formu, sayfalayıcı vb. — `T172i_TASARIM_NOTLARI.md`). **e2e süitleri koşulmadı** (para ayağı: Docker yok; tasarım ayağında e2e koşusu notlarda yok). Tur betikleri `e2e/tour/` altında (`snap.tour.ts`, `env/`). Önce/sonra görüntüleri var. 8/10 bağımsız değerlendirme: **bekliyor**; kendi bakışım aşağıdaki tabloda, son söz proje sahibinin |
| 6 | Belgeler: 04 tasarım dili + değişen ekran tarifleri; 07'de K1 hata kodu ve `paymentEvents` doluluğu | ✓ | 04 §11 (tasarım dili), §11.8 (işlem detayı yerleşimi), §7.3 satırı (Orta 19); 07 v4.33 (§7.1, §7.2, §7.5, §7.6, §8.1, §5.1/§5.3, §11.1); 06 v6.45 (§3.1a) |
| 7 | Deneme yayınına kurulum: T172g kriter (10) ölçümünden sonra (2026-12-13T12:00Z sonrası), sahip onayıyla | ⏳ bekliyor | Kurulum 2026-12-13T12:00Z sonrası, sahip onayıyla yapılacak; bu görevde yapılmadı |

### Bulgu durumu (kriter 4)

Etiketler: **kapandı** (commit) / **backlog** (satır adı) / **bırakıldı** (gerekçe) / **kaynakta yok** (commit eşlemesi notlarda yazılı değil; uydurulmadı).

| Bulgu | Durum |
|---|---|
| K1 satıcı = alıcı | kapandı — `97f614fd` (API + sihirbaz), `4ad62caf` (belge) |
| K2 `paymentEvents` | kapandı — `97f614fd`, `4ad62caf`; ön yüz `PaymentEventBanners`; panel satırındaki ödeme olayı satırı birleştirmede yeni dile çevrildi (`6531fc58`) |
| K3 USDT ön koşulu | kapandı — açılışta ön koşul kartı `b6c5952d`; davet sayfasında kabulden önce `2225131e`. "USDT'm hazır" onay kutusu notlarda yok (yapıldığı iddia edilmiyor) |
| Orta 1 anonim başlık | kapandı — `b6c5952d`; engelleme kartında girişe bağlantı (`SignInRequired`) `6a2c8b92` |
| Orta 2 açılış | kapandı — `b6c5952d` ("0 işlem" kalktı, vaat metni düzeltildi, K3 kartı) |
| Orta 3 404 stilsiz | kapandı — `b6c5952d` |
| Orta 4 429 | kapandı — tur 1 düzeltmesi `7b383736` (S3-2): `ErrorState` 429'a ayrı metin ve geri sayımlı otomatik yeniden deneme; 4xx (408/429 hariç) yeniden denenmez (`382eb3f5`). Tur 2 bağımsız doğrulamasında bozma F12 (429 → genel metin) ve F14 (4xx yeniden deneniyor) yakalandı |
| Orta 5 hata ekranları | kapandı — tur 1 düzeltmesi `7b383736` (S3-2): bütün `ErrorState` sayfaları hatayı türüyle verir (401/403/404/429/5xx/çevrimdışı), işlem sayfasında 404 kartı. Tur 2 bağımsız doğrulamasında bozma F13 (detay sayfası 404 kartı yok) yakalandı |
| Orta 6 `<dialog>` sol üst | kapandı — `382eb3f5` (backlog `ConfirmDialogsOpenTopLeft` ✅; görüntü `shots/s8`) |
| Orta 7 bildirim dili/içeriği | kapandı — `2225131e` (`AuthInitializer` dili eşitler, bildirimde `detail`); eşya adı: `TRANSACTION_FLAGGED` tur 1 (`7b383736`), `PAYMENT_WINDOW_OPEN` / `BUYER_ACCEPTED` / `PAYMENT_RECEIVED` / `PAYMENT_REFUNDED` / `FLAG_RESOLVED` tur 2 düzeltmesi; saklanan TR iptal sebebi → backlog `BackendTextsTurkishOnly` |
| Orta 8 oranlar ×100 | kapandı — `9389b8d0` (+ test) |
| Orta 9 "1 işlem / %0" | kapandı — `2225131e` (3 işlemden azsa oran "—" + açıklama). Sayı çelişkisi (panel/profil) ölçüldü: kök neden tur verisi, ön yüz değil (`66fab2e7` notu); backend `SuccessfulTransactionRate` = 0 gözlemi için aşağıdaki Notlar |
| Orta 10 hesap yaşı boş / yıldız | kapandı — `576471d2` (taraflar; "Yeni kullanıcı"), profilde `2225131e` |
| Orta 11 dashboard rol/öncelik | kapandı — `6a2c8b92`, `2225131e` (süresi dolan işlem) |
| Orta 12 durum etiketleri rol bilmiyor | kapandı — `statusRole.<rol>.<durum>`; `6a2c8b92` (panel), `576471d2` (detay) |
| Orta 13 sayfalayıcı boş düğme | kapandı — `6a2c8b92` (`pageCountOf`, kök neden backend `totalPages` göndermemesi) |
| Orta 14 açık ilandaki eşya seçilebiliyor | kapandı — `2225131e` (backend `itemAssetId` + "Açık ilanda" rozeti, test) |
| Orta 15 özet net tutar + 7 gün | kapandı — `6a2c8b92` |
| Orta 16 ilk adres 24 saat kapısı | kapandı — `97f614fd` (⚠ ölçüldü + düzeltildi); görünüş `2225131e` (kurulum adımı kartı) |
| Orta 17 SteamID'li işlemde bağlantı | kapandı — `576471d2` |
| Orta 18 "Teslim Aldım" rehberi | kapandı — `576471d2` |
| Orta 19 "paranız iade edilir" vaadi | kapandı — `6a2c8b92` (metin + 04 §7.3 satırı) |
| Orta 20 teslim zaman aşımı | kapandı — `576471d2` |
| Orta 21 bayraklı işlem | kapandı — `576471d2` |
| Orta 22 donma | kapandı — `576471d2` |
| Orta 23 ödeme ekranı | kapandı — `576471d2` (QR, kopyala, tek geri sayım, mobil sıra, katlanan borsa metni) |
| Orta 24 kabul formu | kapandı — `2225131e` (backlog `AcceptFormTradeUrlEmpty` ✅) |
| Orta 25 kırık eşya görseli | kapandı — `2225131e` (`ItemImage`: nadirlik ışığı / siluet); bileşenin ilk sürümünün hangi commit'te girdiği **kaynakta yok** |
| Orta 26 oturum düşünce bağlam | kapandı — `b6c5952d` (`returnUrl`; ErrorState `usePathname` `6a2c8b92`) |
| Orta 27 destek sayfası | kapandı — `b6c5952d` |
| Düşük 1 `/auth/callback` sonsuz döner | kapandı — `b6c5952d` |
| Düşük 2 adım çubuğu hizası | kapandı — `576471d2` |
| Düşük 3 bildirim rozeti üst üste | **kaynakta yok** (notlarda adı geçmiyor; başlık yeniden yapıldı ama bu bulgunun ayrıca ölçüldüğü yazılı değil) |
| Düşük 4 TR "item/Trade Offer" | kapandı — `9389b8d0` / `6a2c8b92` (eşya / takas teklifi) |
| Düşük 5 çift tık 2 POST | kapandı — `6a2c8b92` (+ test) |
| Düşük 6 pasif "İtiraz Et" | kapandı — `576471d2` (basılamayan düğme gizlenir, sebebi yazılır) |
| Düşük 7 sekme başlığı "Skinora" | kapandı — `b6c5952d` (genel), `576471d2` (detay: eşya adı) |
| Düşük 8 ToS modalı arkasında 403 kartı | backlog — `TosModalOver403Card` (⚪, yeni) |
| Düşük 9 Discord "Bağla" | bırakıldı — ölçüldü: T165 kapalı kanalda bağlanmamış kullanıcıya satırı zaten göstermiyor; turda görünmesinin sebebi tur ortamında `available:true` (`2225131e` notu) |
| Düşük 10 EN profilde "2 ay" | kapandı — `2225131e` (yerelleştirildi) |
| Düşük 11 mobil dokunma hedefi | kapandı — `b6c5952d` |
| Düşük 12 odak halkası / içeriğe atla | kapandı — `b6c5952d` |
| Düşük 13 emoji ikonlar | kapandı — `b6c5952d`, `382eb3f5` (ikonlar `lucide-react`). Tur 3 bağımsız doğrulaması "emoji ikon kalmadı" dedi; 2026-12-12 taramasında admin dışı `.tsx` dosyalarında emoji yok (kalan `✓` / `★` metin işaretleri; `★` CS2 bıçak adının parçası) |
| Düşük 14 404 isteği iki kez | kapandı — `382eb3f5` (4xx yeniden denenmez) |
| Düşük 15 iptal modalı sonuç anlatmıyor | kapandı — `576471d2` |
| Düşük 16 kimlik anlamsız | kapandı — `6a2c8b92` (panel), `576471d2` (detay: eşya adı başlık, kimlik ikincil) |
| Düşük 17 donmuş işlemde "Süreniz dolmak üzere" | kapandı — `6a2c8b92` |
| Düşük 18 yavaş cevapta ipucu | kapandı — `382eb3f5` (`SlowLoadingHint`) |
| Next "SecurityFatalError" | kapandı — Next 16.5.1, derleme çıktısında görünmüyor (yükseltmeyi içeren commit'in eşlemesi notlarda yok; `git diff origin/main...HEAD -- frontend/package.json` sürümü gösterir) |

Not: bulgu → commit eşlemesi `T172i_TASARIM_NOTLARI.md`'deki adım/commit gruplamasından çıkarıldı; commit'ler adım başına birden çok bulgu içerir. Eşleme tek tek diff'le denetlenmedi.

### Ekran puanları (öncesi → sonrası; sonrası = tasarım ajanının kendi bakışı, bağımsız değerlendirme değil)

| Ekran | Önce | Sonra |
|---|---|---|
| Açılış | 3 | 8 |
| Giriş | 4 | 8 |
| Hukuk / destek | 4 | 8 |
| 404 | 1 | 8 |
| Hata kartları | 3 | 8 |
| Panel (`shots/s3b/dash-*`, düzeltme sonrası `shots/s5/dash-*`) | 4 | 8 |
| Bildirimler (`shots/s5/notif-*`) | 4 | 8 |
| Sihirbaz 1. adım | 4 | 8 |
| Profil (`shots/s5/prof-*`) | 4 | 8 |
| Ayarlar (`shots/s5/set-*`) | 4 | 8 |
| İşlem detayı + ödeme (`shots/s6`) | 4 | 8 |
| İşlem hâlleri: ödendi alıcı, teslim zaman aşımı satıcı, donma, bayrak, oluşturuldu satıcı, teslim/kontrol (`shots/s6`, `s7`) | 3–4 | 8 |
| Bildirim / profil / ayarlar / sihirbaz 1, üretim derlemesiyle (`shots/s7`) | 7 | 8 |
| İptal ve teslim alma pencereleri (`shots/s8`) | 4 | 8 |
| Admin duman testi (`shots/s9admin2`) | koyu temada açık üst çubuk | geçti |

Tur ortalaması önce 3,4/10. **Son söz proje sahibinin** (kriter 5); yukarıdaki "sonra" puanları yapımcının kendi puanlarıdır.

#### Bağımsız doğrulayıcının puanları (tur 2, HEAD `c6516b8e`) — yapımcı puanının yanında

Kaynak: `f9-handoff\T172i_VALIDATION-2.md` "Ekran puan tablosu" (TR, üretim derlemesi, doğrulayıcının kendi görüntüleri `ui-tour-2026-12-11\shots\val2\shots\`). Yapımcı sütunu yukarıdaki tablodan ve tur 1 düzeltme notundan (`T172i_TASARIM_NOTLARI.md`); ayrı puanlanmamış ekranda "—".

| Ekran | Yapımcı | Bağımsız (tur 2) |
|---|---|---|
| Açılış | 8 | 8,5 |
| Giriş | 8 | 8,5 |
| Panel (satıcı / alıcı) | 8 | 8 / 8 |
| İşlem oluşturuldu (satıcı, SteamID) | 8 | 8 |
| Kabul formu | — | 8 |
| Ödeme TRON / Ethereum | 8 | 8,5 / 8,5 |
| Eksik ödeme (alıcı / satıcı) | — | 8,5 / 8 |
| Yanlış token | — | 8,5 |
| Ödendi (alıcı) | 8 | 8,5 |
| Teslim edildi (alıcı) | 8 | 8,5 |
| Koruma süresi (satıcı) | — | 8 |
| Teslim zaman aşımı | 8 | 8 |
| Donduruldu | 8 | 8,5 (metin çelişkisi S4-1 — bu turda kapandı) |
| Bayraklı | 8 | 8 |
| Davet (girişli / anonim) | 8 | 8 / 8 |
| Sihirbaz | 8,5 | 8,5 |
| Profil | 8 | 8 |
| Ayarlar | 8 | 8 |
| Bildirimler | 8 | **7,5** (S4-2 — üç gövdede eşya adı yok; bu turda kapandı, yeni görüntü alınmadı: tur yığını Docker/Redis ister, bu turda Docker yasak) |
| Destek | 8 | 8 |
| 404 | 8 | 8,5 |
| Admin (duman turu) | geçti | bozulma yok |

Bağımsız ölçümde 26 ana ekranın 25'i ≥ 8; tek altı bildirimler (7,5).

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Frontend birim/bileşen | ✓ 559/559 | 2026-12-12 kapanışta `cd frontend; npm test` → 59 dosya, 559 test (para ayağı sonunda 509'du) |
| Frontend lint | ✓ temiz | `npm run lint` (kapanışta, çıktı yok) |
| i18n | ✓ | `npm run i18n:check` → 4 dil, 1991 anahtar eşit; 18 danışma uyarısı (çeviri terim denetimi, hata değil) |
| Unit (backend, para ayağı) | ✓ | Shared 714, Steam 104, Fraud 19, Auth 96, Disputes 25, Platform 161, Users 49, Realtime 44, API 338, Transactions 1223, Notifications 172 (para ayağı sonunda; `T172i_PARA_NOTLARI.md`) |
| Integration (LocalDB / SQLite, para ayağı) | ✓ | Transactions 209/209 + 50/50, Admin.Tests 22/22, API 164/164 ve 261/261 (para ayağı sonunda) |
| Backend (tasarım ayağı sonrası) | belirsiz | Tasarım ayağı backend'e küçük ekler yaptı (`itemAssetId`, bildirim `detail`, `AdminUserService`); kendi testleri eklendi, tam backend süitinin son HEAD'de yeniden koşulduğu notlarda **yok** — kapanışta koşulmadı |
| `npm run build` (frontend) | belirsiz | Tasarım ayağı üretim derlemesiyle görüntü aldı (`next build` + `next start`); bu kapanışta ayrıca koşulmadı |
| e2e süitleri | koşulmadı | Docker belleği ve yığın nedeniyle; e2e'de eski metinlere eşleşme olmadığı grep'le bakıldı (adım 6 notu) |
| Dal CI | yöneticide | Yapım/kapanış ajanı dal CI'ını izlemez |
| Doğrulama tur 2 düzeltmeleri (LocalDB) | ✓ | Release derleme 0 hata, `dotnet format` temiz; Notifications 287/287, Realtime 44/44, Transactions birim 1234/1234 + ilgili entegrasyon 158/158, API (işlem/bildirim/hold/flag/iade süzgeçleri) 248/248 + 158/158, Fraud 101/101, Admin 22/22; ön yüz lint temiz, Prettier temiz, i18n 2002 × 4, vitest 574/574. Bozma 14 satır, hepsi yakalandı (`T172i_PARA_NOTLARI.md` "Doğrulama tur 2 düzeltmeleri") |

## Doğrulama

| Alan | Sonuç |
|---|---|
| Doğrulama durumu | tur 1 FAIL, tur 2 FAIL (yalnız dal CI'ı, S2-1); tur 2 düzeltmeleri bu dalda — tur 3 bekliyor (yönetici başlatır) |
| Bulgu sayısı | tur 1: 3 × S3, 1 × S1, 8 × S4; tur 2: 1 × S2, 7 × S4 |
| Düzeltme gerekli mi | yapıldı (aşağıda) |

## Doğrulama turları

### Tur 1 — ✗ FAIL (HEAD `48b34c7f`; rapor `f9-handoff\T172i_VALIDATION.md`)

Para düzeltmeleri `4c46856a` (dal `task/T172i-para2`, birleşme `c6516b8e`; ayrıntı `T172i_PARA_NOTLARI.md` "Doğrulama tur 1 düzeltmeleri"), ön yüz düzeltmeleri `7b383736` + `9a1c0a58` (`T172i_TASARIM_NOTLARI.md` "Doğrulama tur 1 düzeltmeleri").

| # | Bulgu | Kapanış |
|---|---|---|
| S3-1 ⚠ | K1 oluşturma kapısı tam genişlik / Arapça-Hint rakamla aşılıyor (201, `SellerId = BuyerId`) | `4c46856a` — `IsSteamId64` yalnız ASCII; ikinci katman `buyerId == seller.Id`; `TradeUrlParser` partner/token yalnız ASCII. Tur 2'de kapandı |
| S3-2 | Hata metinleri türe göre ayrılmıyor (Orta 4/5 kısmen) | `7b383736` — bütün `ErrorState` sayfaları hatayı verir; 429/çevrimdışı/sunucu ayrı. Tur 2'de kapandı |
| S3-3 | QR, kopyalanan tutar, "fazla iade edilemedi" dalı testsiz | `4c46856a` (`PaymentInfoBlock.test.tsx`, projektör B5 testi). Tur 2'de kapandı |
| S1-1 | Yanlış token olayı USDT gibi yazılıyor | `4c46856a` — olayda `token`/`tokenContract`, ön yüz olayın token'ıyla yazar. Tur 2'de kapandı |
| S4-1 | Satıcı iade ayrıntısını görüyor | `4c46856a` — 07 §7.5 görünürlük kararı yazıldı (bilinçli), kod değişmedi |
| S4-2 | İki ağda aynı anda ilk adres yarışı | backlog `FirstAddressTwoNetworkRace` ⚪ |
| S4-3 | Kontrast betiği `*-soft` zeminleri ölçmüyor | `7b383736` — 188 çift, AA altında 0 |
| S4-4 | 04 hitabı, rapor 07 sürümü, backlog ifadesi | `7b383736` (04 "siz", backlog); rapor sürümü tur 2'de kaldı → bu turda |
| S4-5 | Bildirim GUID, davet sayfası, başlık bağlantısı | `7b383736` (`TRANSACTION_FLAGGED` eşya adı, davet başlığı, 04 §11.7) |
| S4-6 | 7 ekran 8'in altında | `7b383736`, `9a1c0a58` (bildirim sayısı, davet toplamı, sihirbaz grupları) |
| S4-7 | Yenileme kilidinde çift döndürme | `7b383736` |
| S4-8 | TR yüzde biçimi | `7b383736` |

### Tur 2 — ✗ FAIL (HEAD `c6516b8e`; rapor `f9-handoff\T172i_VALIDATION-2.md`)

Ürün tarafı temiz; FAIL'in tek sebebi dal CI'ı (S2-1). Bu turun düzeltmeleri bu commit'te (bozma tablosu `T172i_PARA_NOTLARI.md` "Doğrulama tur 2 düzeltmeleri").

| # | Bulgu | Kapanış |
|---|---|---|
| S2-1 | Dal CI'ı kırmızı: Prettier 3 dosyada | `92fd6138` (yönetici; `prettier --write`) |
| S4-1 | Donmuş işlemde sayfa "sebep paylaşılmaz" derken bildirim admin'in sebebini yazıyor (+ çift nokta) | Karar: 03 §8.8 geçerli, sebep taraflara söylenmez. `EMERGENCY_HOLD_APPLIED` gövdesinden `{Reason}` çıktı (4 dil, cümle tek noktayla biter); tüketici `Reason` parametresini vermez. Ölçülen başka kanallar da kapatıldı: işlem detayı `holdInfo.reason` (taraflara dönüyordu; ön yüz göstermiyordu ama yanıtta vardı) kaldırıldı; SignalR `EmergencyHoldApplied.message` (işlemin grubuna, yani taraflara gidiyordu) artık sabit cümle. E-posta, Telegram ve gelen kutusu `detail` saklanan gövdeyi kullanır — şablonla birlikte kapandı. Admin sebebi AD18 `emergencyHoldReason`'da görmeye devam eder. 07 v4.33 |
| S4-2 | Bildirimler 7,5: `PAYMENT_WINDOW_OPEN`, `BUYER_ACCEPTED`, `PAYMENT_RECEIVED` gövdesinde eşya adı yok | Üç şablona `{ItemName}` (4 dil, TR "siz"); tüketiciler parametreyi verir (`BuyerAccepted` olaydan, diğerleri işlem satırından). `PAYMENT_REFUNDED` ve `FLAG_RESOLVED` de GUID yerine eşya adı yazıyor (`TransactionItemNameLookup`; satır yoksa kimlik yedek); `BackendTextsTurkishOnly` satırı güncellendi (kalan: saklanan TR iptal sebebi, `{Outcome}` ham değer) |
| S4-3 | `refundStatus` `DETECTED` ham değeri dönüyor | `PaymentEventProjector.RefundStatusOf`: `DETECTED` → `PENDING`; 07 §7.5 listesi (`PENDING`, `CONFIRMED`, `FAILED`) doğru kalır, satıra not |
| S4-4 | Rapor 07'yi v4.31 diye anıyor | 07 artık v4.33 (bu tur); rapordaki üç atıf düzeltildi |
| S4-5 | K1 metin kontrolü tek başına bozulunca test kırılmıyor (B3) | Yeni test: alıcı araması boş dönerken (yüklenen satıcı varlığı veritabanında satırı olmayan bir ID tutuyor) metin kontrolü yine `SELF_TRADE_NOT_ALLOWED` verir; metin satırı bozulunca bu test düşüyor |
| S4-6 | Yerel tam Transactions entegrasyon koşusunda 16 test 1 ms'de düştü | Kod değişikliği yok; yönetici CI "4. Integration test" sonucunu okur |
| S4-7 | Evren/instance bitleri farklı SteamID64 K1'i geçiyor (not) | Değişiklik yok (doğrulayıcı önerisi "yok"; kabulde `NOT_A_PARTY`, para/itibar etkisi yok) |

### Tur 3 — ✗ FAIL (HEAD `394d969e`; rapor `f9-handoff\T172i_VALIDATION-3.md`)

Bütün bulgular tek commit'te kapandı (bu raporu içeren commit, dal `task/T172i-arayuz`).

| # | Bulgu | Kapanış |
|---|---|---|
| S1-1 | Sihirbazın "ödeme adresi yok" kartı ilk adres için "24 saat sonra kullanılabilir" diyor; Orta 16'dan sonra yanlış. 04 de aynı eski kuralı yazıyor | `walletMissing.description` 4 dilde yeni kurala göre: ilk adresle hemen işlem başlatılır, adres sonradan değişirse 24 saat beklenir (kart yalnız hiçbir ağda ödeme adresi yokken çıkar, yani her zaman ilk adres durumu). 04 §7.2 notu yeniden yazıldı (v4.21). Tarama (`24 saat`, `24 hours`, `24 horas`, `24 小时`, `cooldown`): eski kuralı yazan başka ekran metni ya da belge yok. Metni kilitleyen test yoktu; `EligibilityGate.test.tsx`'e 4 dilde test eklendi (eski TR metniyle düşüyor — denendi) |
| S4-1 | `INSUFFICIENT_PAYMENT` ve `WRONG_TOKEN_REFUND` gövdesinde eşya adı yok | Kullanıcıya giden bütün işlem bildirimleri tarandı; eşya adı taşımayan 9 tür vardı, hepsine `{ItemName}` (4 dil): `INSUFFICIENT_PAYMENT`, `WRONG_TOKEN_REFUND`, `OVERPAYMENT_REFUNDED`, `LATE_PAYMENT_REFUNDED`, `DISPUTE_RESULT`, `PAYOUT_ISSUE_RESOLVED` (olayda ad yok → yeni `ITransactionItemNameSource`, `TransactionItemNameLookup` üstünde; satır yoksa işlem kimliği), `DELIVERY_EXPECTED`, `SELLER_PAYMENT_SENT` (işlem satırı zaten okunuyordu), `TIMEOUT_WARNING` (olay adı taşıyordu, şablon kullanmıyordu). Yönetici bildirimleri bilerek kimlik yazar; `PAYMENT_INCORRECT`'in üreticisi yok. Backlog `BackendTextsTurkishOnly` güncellendi. Testler: `TransactionNotificationItemNameTests` (8 tüketici × 4 dil, sorulan kimlik olayınki), `NotificationItemNameTemplateTests` 9 tür eklendi, entegrasyon `DELIVERY_EXPECTED` / `SELLER_PAYMENT_SENT`. Bozma: `BuyerPaymentInsufficient` tüketicisinden adı kaldırınca 8 test, TR `WRONG_TOKEN_REFUND` şablonundan kaldırınca 2 test düştü (geri alındı) |
| S4-2 | Backlog durum satırı "2 yeni, net −2" | Satırlardan sayıldı: 4 kapandı, 3 yeni (`BackendTextsTurkishOnly`, `TosModalOver403Card`, `FirstAddressTwoNetworkRace`); aktif satır 63 → 62, net −1 |
| S4-3 | (a) ZH mobil açılışta dil seçici iki satır, logoya yapışık; (b) herkese açık profilde "Tamamlanan işlem" kutu kenarına değiyor | (a) Dil seçici `shrink-0` + `whitespace-nowrap`, telefonda ok ikonu gizli; giriş düğmesi telefonda kısa etiket (`nav.signInShort`: Giriş Yap / Sign In / Entrar / 登录) — uzun etiket alanı yiyordu. (b) Herkese açık profilde kutular telefonda satır (etiket solda, sayı sağda), `sm`'den itibaren üç sütun. Ölçüm: üretim derlemesi (`next start`), 390 px, 4 dil × 2 tema; dil seçici tek satır, logo ile 57–79 px boşluk, yatay taşma yok; profil etiketleri taşmıyor, sayı kutunun içinde. API yanıtları sahte (route interception, backend yok). Görüntüler `f9-handoff\ui-tour-2026-12-11\shots\fix3\` (+ `measure.json`) |
| S4-4 | Rapor kriter (4) tablosu Orta 4/5, Düşük 13 eski | Tablo güncellendi; bu bölüm eklendi |
| S4-5 | 07 başlık satırı onlarca cümle | 07 başlığı tek cümle (≤ 150); başlıkta olup DOC_CHANGELOG'da olmayan tur 1 notu oraya taşındı. Aynı durumdaki 04 (224 karakter) ve DEPLOY_RUNBOOK (190) başlıkları da kısaltıldı |
| S4-6 | Yerel LocalDB yük altında zaman aşımı (not) | Kod değişikliği yok |

### Tur 4 — ✓ PASS (HEAD `91d53912`; rapor `f9-handoff\T172i_VALIDATION-4.md`)

Kriter (1)–(6) ✓, (7) ⏳ (2026-12-13T12:00Z sonrası, sahip onayıyla). Üç S4 bulgusu, kapatan commit: `T172i: doğrulama tur 4 S4'leri (main birleştirme, Türkçe bekleme süresi metinleri) ve kayıtlar` (dal `task/T172i-arayuz`).

| # | Bulgu | Kapanış |
|---|---|---|
| S4-1 | PR main ile çakışıyor (#400, T172g kapanışı) | `origin/main` dala birleştirildi (rebase yok); `.claude/memory/MEMORY.md` ve `Docs/IMPLEMENTATION_STATUS.md` çakışmasında iki taraf korundu, T172g ✓ satırları duruyor |
| S4-2 | Türkçe arayüzde İngilizce "cooldown" | `tr.json` yalnız değerler: iptal ve ödeme adresi bekleme metinleri, `WALLET_COOLDOWN_ACTIVE`, 3 admin ayar etiketi "bekleme süresi" oldu; anahtarlar aynı, test değişmedi (i18n:check, lint, vitest 575/575) |
| S4-3 | Repo hafızasında T172i satırı eski | `.claude/memory/MEMORY.md` satırı güncellendi (tur 4 PASS, (7) bekliyor) |

## Gerçek Uç

- Gerçek uç: **yok** — dış uca (Steam, zincir, sidecar HTTP istemcisi, Telegram/Resend API) istek atan kod değişmedi. Ölçüm: `git diff origin/main...HEAD --name-only` içinde `frontend/`, `Docs/`, `e2e/` dışında yalnız `backend/src/Modules/{Transactions,Users,Notifications,Admin}` ve `Skinora.API/Controllers/TransactionsController.cs` + testleri var; sidecar dizinleri (`sidecar-steam`, `sidecar-blockchain`) hiç değişmedi. `git diff origin/main...HEAD -U0 -- . ':!frontend' ':!Docs' ':!e2e'` çıktısında `HttpClient|steamcommunity|api.telegram|resend|fetch(|SidecarClient|https?://` eşleşmesi 0. Ön yüzde yeni `fetch(` yalnız kendi backend'ine (`${API_BASE_URL}/auth/refresh`, sekmeler arası kilit) gidiyor; Telegram bağlantısı yalnız `?start=<kod>` ekleyen metin biçimlendirmesi (tarayıcı açar, kod istek atmaz).

## Altyapı Değişiklikleri
- Migration: Yok (K2 yeni alanlar yanıt DTO'su; Orta 16 mantık değişikliği, şema yok — `T172i_PARA_NOTLARI.md`).
- Config/env değişikliği: Yok. Tema tercihi çerezi `sk_theme` (istemci çerezi).
- Docker değişikliği: Yok.
- Yeni paketler (`frontend/package.json`; lisans notlardan): `@fontsource-variable/inter` 5.3.1 (OFL), `lucide-react` 1.90.0 (ISC), `qrcode.react` 4.2.0 (ISC); `next` 16.4.2 → 16.5.1 ve `eslint-config-next` aynı sürüme. `npm audit --omit=dev`: 16.4.2'de 1 orta (7 Next danışmanı), 16.5.1'de 0 (tasarım ayağı notu; kapanışta yeniden koşulmadı).

## Commit & PR
- Dal: `task/T172i-arayuz` (para dalı `task/T172i-para` `6531fc58` ile birleşik)
- Kod/belge: yapım son commit `66fab2e7` (adım 6); doğrulama tur 1 düzeltmeleri `7b383736`, `9a1c0a58`, `4c46856a` (birleşme `c6516b8e`); tur 2 `92fd6138` (prettier) ve `394d969e` (S4-1…S4-5); tur 3 düzeltmeleri bu raporu içeren commit
- PR: #398
- CI: yöneticide

## Deneme yayınına kurulum (kriter 7, 2026-12-13)

- Kurulum öncesi: E2E run 49124097259 (`e40258a6`) 12 bacağın 12'si success; `node scripts/e2e-due.mjs --deploy --target e40258a6` → "GEREKMİYOR". Kurulum sahip onayıyla ("Evet, kur").
- Yapılan: VPS'e git bundle ile `e40258a6`; `$TRIAL build skinora-backend skinora-frontend` (15:28–15:56Z); `$TRIAL up -d --wait` (15:57–15:59Z); `$TRIAL up -d --wait --force-recreate skinora-grafana-provisioning skinora-grafana skinora-prometheus` (16:00Z). Veritabanı değişikliği yok.
- Kontroller: 15 sürekli servis Up/healthy; `/tr` 200; `/api/health` 200 (tuzak düzeltildikten sonra).
- **Ölçülen tuzak:** backend yeniden oluşunca reverse-proxy (nginx) eski backend IP'sinde kaldı; `/api/*` ~5 dk 502 verdi (günlük: `connect() failed (111) … upstream: http://172.30.161.8:5000`). `$TRIAL restart skinora-reverse-proxy` sonrası `/api/health` 200. Çözüm DEPLOY_RUNBOOK §K.10 "Kod güncelleme (sunucuda)" adımlarına yazıldı.

## Known Limitations / Follow-up
- **BackendTextsTurkishOnly** (backlog ⚪, yeni): bildirim şablonları 4 dilde; işlemde saklanan TR iptal sebebi EN/ES/ZH gövdesinin içine Türkçe gömülü geliyor, `FLAG_RESOLVED` `{Outcome}` ham `APPROVED`/`REJECTED`, `DISPUTE_RESULT` `{Outcome}` sabit Türkçe. Ham işlem kimliği parçası tur 2'de, kalan eşya adsız kullanıcı bildirimleri tur 3'te kapandı.
- **TosModalOver403Card** (backlog ⚪, yeni): şart penceresinin arkasında 403 kartı (Düşük 8).
- Hukuk sayfalarında `[şirket bilgisi eklenecek]` yer tutucuları ve "taslak" etiketi — şirket kararı (T168/T173 ön koşulu).
- 04 UI Specs §7.3 S07 banner metinleri zaman çizelgesine göre yazılmadı (para ayağı notu; ekran tasarımı tasarım ayağında yeniden yapıldı, S07 metin satırlarının güncel olduğu doğrulanmadı).
- Başarı oranı: kAzE_trader 1 tamamlanan işlemle `SuccessfulTransactionRate` = 0,0000 gözlemi — tur verisindeki zaman aşımı iptallerinin satıcıya yazılmasından olabilir (**tahmin; kaynağı ölçülmedi**). Ön yüz 3 işlemden az olunca oranı zaten göstermiyor.
- `usePlatformStats` kancası duruyor (açılıştaki "0 işlem" sayacı bileşeni silindi; ileride geri gelebilir).

## Notlar
- **Working tree:** kapanış başında worktree `C:\projects\Escrow-T172i` temiz, dal `task/T172i-arayuz` `66fab2e7`'de (`git status` boş). Ana worktree `C:\projects\Escrow`'da izlenmeyen `sh.exe.stackdump` var (bu görevin dosyası değil).
- **Dış varsayımlar:** Yeni paket sürümleri ve lisansları yukarıda (Altyapı). Steam/zincir/Telegram/Resend'e bu görevde istek atılmadı. Tur ortamı gerçek backend (Production ortamı) + LocalDB + sahte sidecar (Steam/TRON/Ethereum); gerçek ürün görselleri ve gerçek Steam OpenID gezilemedi (tur raporu §1.5).
- **Tur ortamı notu:** bir Shopfolio süreci 127.0.0.1:5611'i tuttuğu için tur backend'i 127.0.0.2:5611'e yönlendirildi (`TOUR_STEAM_SIDECAR_URL`); Shopfolio'ya dokunulmadı.
- **Para dalı birleştirme:** `6531fc58`'de çakışma yalnız i18n'de, iki taraf da korundu.
- **Sürüm kayıt zinciri:** 07 para ayağında v4.31, tasarım ayağında v4.32, doğrulama tur 2 düzeltmelerinde v4.33; 06 v6.45 (para ayağı); 04 tasarım ayağında v4.19 (§11.8), tur 1 düzeltmesinde v4.20, tur 3 düzeltmesinde v4.21 (07 tur 3'te yalnız başlık kısaldı, v4.33 kaldı). Başlık satırı ve DOC_CHANGELOG girdileri her adımda yazıldı.
- **Yönetici düzeni:** rapor, status, memory ve PR kapanış ajanında; dal CI'ı ve doğrulama yöneticide.
