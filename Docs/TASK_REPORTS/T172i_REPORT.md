# T172i — Arayüz elden geçirme: admin dışı bütün sayfalar (⚠ PARA)

**Faz:** F9 | **Durum:** ⏳ Devam ediyor — doğrulama bekliyor | **Tarih:** 2026-12-12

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
- Belgeler: 04 UI Specs (§11 tasarım dili, §11.8, §7.3 satırı), 07 v4.31, 06 v6.45, `DEFERRED_BACKLOG.md`, bu rapor, `UI_TOUR_2026-12-11.md`.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Tasarım sistemi: belirteçler, koyu varsayılan + açık tema (başlık ve Ayarlar; tercih saklı, yanıp sönme yok), camgöbeği vurgu, 4 aile rozet, marka yazı tipi, `tabular-nums`, ikon kütüphanesi (emoji yok), logo/favicon/sekme başlıkları, kontrast AA | ✓ | `b6c5952d`, `9389b8d0` (Ayarlar tema bölümü), `382eb3f5` (ikonlar). Tema: `<html data-theme>` + `sk_theme` çerezi sunucuda okunur (satır içi betik yok). Kontrast: `frontend/scripts/contrast-check.mjs`, iki temada bütün çiftler ≥ 4,83:1 (açık tema düğme/bağlantı #0F766E, beyaz üstü 5,47:1). Yanıp sönmenin tarayıcıda ayrıca ölçüldüğü notlarda yok — mekanizma ilk boyamada doğru tema verecek biçimde kurulu |
| 2 | Ortak bileşenler: düğme, kart, rozet, modal (ortalı, bütün `<dialog>`'lar), bildirim balonu, iskelet (3 sn sonra metin), boş hâl, hata hâli (dönüş yolu; 500/çevrimdışı/401/429/bulunamadı/erişim yok ayrı metin), eşya görseli (nadirlik ışığı, siluet), `prefers-reduced-motion` | ✓ (kısmen belirsiz) | `b6c5952d`, `382eb3f5` (modal), `2225131e` (`ItemCard` → `ItemImage`), `382eb3f5` (`SlowLoadingHint`). Görüntü: `shots/s8` (modallar). `prefers-reduced-motion` desteğinin ve hata hâli 6 ayrı metninin ayrı ayrı ölçüldüğü notlarda yok → doğrulamada bakılacak |
| 3 | Admin dışı her sayfa yeni dille, kullanıcı gözüyle; 1440 + 390, iki tema; 4 dilde taşma/çevrilmemiş metin yok; admin bozulmaz (iki temada duman turu) | ✓ (kısmen belirsiz) | Görüntüler: `shots/after1…`, `s3b`, `s5`, `s6`, `s7`, `s8`, `s10lang` (TR, 1440 + 390, iki tema). Admin duman: `shots/s9admin`, `s9admin2` (admin üst çubuğu koyu temada açık kalıyordu → düzeltildi, `140b9434`). i18n: `npm run i18n:check` 4 dil 1991 anahtar eşit (2026-12-12 ölçüldü). EN/ES/ZH ekranlarında taşma taramasının kapsamı notlarda yazılı değil (ES yalnız hitap ölçüldü, ZH'ye dokunulmadı) → doğrulamada bakılacak |
| 4 | Tur bulguları: 3 Kritik, 27 Orta, 18 Düşük kapanır ya da gerekçesiyle backlog'a yazılır; K1/K2/K3, Orta 8, Orta 16; 4 backlog satırı; Next "SecurityFatalError" | ✓ | Aşağıdaki "Bulgu durumu" tablosu. 4 backlog satırı ✅ (`ConfirmDialogsOpenTopLeft`, `AcceptFormTradeUrlEmpty`, `MultiTabSessionRevoked`, `TelegramLinkInstructionMismatch`); Next 16.4.2 → 16.5.1, `npm audit --omit=dev` 0, derleme çıktısında mesaj görünmüyor (2026-12-12 derlemesi) |
| 5 | Testler: mantık düzeltmelerine birim/bileşen testi (kritik satırlar bozulup yakalanır); e2e süitleri yeşil; tur betikleri `e2e/tour/`, önce/sonra görüntüleri; bağımsız değerlendirmede her ana ekran ≥ 8/10, açık Kritik/Orta görsel bulgu yok; son söz sahibin | ~ | Birim/bileşen: aşağıdaki "Test Sonuçları" (frontend 559/559 bu kapanışta ölçüldü); bozma: para ayağı 11 satır (`T172i_PARA_NOTLARI.md`), ön yüzde kasıtlı kırma (sekmeler arası kilit 3 test, kabul formu, sayfalayıcı vb. — `T172i_TASARIM_NOTLARI.md`). **e2e süitleri koşulmadı** (para ayağı: Docker yok; tasarım ayağında e2e koşusu notlarda yok). Tur betikleri `e2e/tour/` altında (`snap.tour.ts`, `env/`). Önce/sonra görüntüleri var. 8/10 bağımsız değerlendirme: **bekliyor**; kendi bakışım aşağıdaki tabloda, son söz proje sahibinin |
| 6 | Belgeler: 04 tasarım dili + değişen ekran tarifleri; 07'de K1 hata kodu ve `paymentEvents` doluluğu | ✓ | 04 §11 (tasarım dili), §11.8 (işlem detayı yerleşimi, v4.19), §7.3 satırı (Orta 19); 07 v4.31 (§7.1, §7.2, §7.5, §7.6, §8.1, §5.1/§5.3); 06 v6.45 (§3.1a) |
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
| Orta 4 429 | kısmen — 4xx (408/429 hariç) yeniden denenmez, hata kartı beklemeden çıkar (`382eb3f5`); 429 için ayrı metin ve otomatik yeniden denemenin yapıldığı ve sayfa başı istek sınırının gözden geçirildiği notlarda **kaynakta yok** |
| Orta 5 hata ekranları | kısmen — `b6c5952d` (notlarda "kısmen" yazılı); işlem sayfası hata kartı ve dönüş düğmeleri için kalan işin kaydı **kaynakta yok** |
| Orta 6 `<dialog>` sol üst | kapandı — `382eb3f5` (backlog `ConfirmDialogsOpenTopLeft` ✅; görüntü `shots/s8`) |
| Orta 7 bildirim dili/içeriği | kapandı (arayüz) — `2225131e` (`AuthInitializer` dili eşitler, bildirimde `detail`); backend iptal/bildirim metinlerinin yalnız Türkçe olması → backlog `BackendTextsTurkishOnly` |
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
| Düşük 13 emoji ikonlar | kısmen — auth + başlık `b6c5952d`, `382eb3f5` (ikon dosyaları); kalan 13 dosyanın hepsinin temizlendiği notlarda **kaynakta yok** |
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

Tur ortalaması önce 3,4/10. **Son söz proje sahibinin** (kriter 5); yukarıdaki "sonra" puanları yapımcının kendi puanlarıdır, bağımsız değerlendirme beklenir.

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

## Doğrulama

| Alan | Sonuç |
|---|---|
| Doğrulama durumu | bekliyor (yönetici başlatır; `[dogrulama]` opus/high) |
| Bulgu sayısı | — |
| Düzeltme gerekli mi | — |

## Gerçek Uç

- Gerçek uç: **yok** — dış uca (Steam, zincir, sidecar HTTP istemcisi, Telegram/Resend API) istek atan kod değişmedi. Ölçüm: `git diff origin/main...HEAD --name-only` içinde `frontend/`, `Docs/`, `e2e/` dışında yalnız `backend/src/Modules/{Transactions,Users,Notifications,Admin}` ve `Skinora.API/Controllers/TransactionsController.cs` + testleri var; sidecar dizinleri (`sidecar-steam`, `sidecar-blockchain`) hiç değişmedi. `git diff origin/main...HEAD -U0 -- . ':!frontend' ':!Docs' ':!e2e'` çıktısında `HttpClient|steamcommunity|api.telegram|resend|fetch(|SidecarClient|https?://` eşleşmesi 0. Ön yüzde yeni `fetch(` yalnız kendi backend'ine (`${API_BASE_URL}/auth/refresh`, sekmeler arası kilit) gidiyor; Telegram bağlantısı yalnız `?start=<kod>` ekleyen metin biçimlendirmesi (tarayıcı açar, kod istek atmaz).

## Altyapı Değişiklikleri
- Migration: Yok (K2 yeni alanlar yanıt DTO'su; Orta 16 mantık değişikliği, şema yok — `T172i_PARA_NOTLARI.md`).
- Config/env değişikliği: Yok. Tema tercihi çerezi `sk_theme` (istemci çerezi).
- Docker değişikliği: Yok.
- Yeni paketler (`frontend/package.json`; lisans notlardan): `@fontsource-variable/inter` 5.3.1 (OFL), `lucide-react` 1.90.0 (ISC), `qrcode.react` 4.2.0 (ISC); `next` 16.4.2 → 16.5.1 ve `eslint-config-next` aynı sürüme. `npm audit --omit=dev`: 16.4.2'de 1 orta (7 Next danışmanı), 16.5.1'de 0 (tasarım ayağı notu; kapanışta yeniden koşulmadı).

## Commit & PR
- Dal: `task/T172i-arayuz` (para dalı `task/T172i-para` `6531fc58` ile birleşik)
- Kod/belge son commit: `66fab2e7` — T172i adım 6: arayüz dili
- PR: #PR_NO_YAZILACAK
- CI: yöneticide

## Known Limitations / Follow-up
- **BackendTextsTurkishOnly** (backlog ⚪, yeni): backend iptal/bildirim metinleri yalnız Türkçe şablon; TR iptal sebebi EN bildirim gövdesinin içine Türkçe gömülü geliyor.
- **TosModalOver403Card** (backlog ⚪, yeni): şart penceresinin arkasında 403 kartı (Düşük 8).
- Hukuk sayfalarında `[şirket bilgisi eklenecek]` yer tutucuları ve "taslak" etiketi — şirket kararı (T168/T173 ön koşulu).
- 04 UI Specs §7.3 S07 banner metinleri zaman çizelgesine göre yazılmadı (para ayağı notu; ekran tasarımı tasarım ayağında yeniden yapıldı, S07 metin satırlarının güncel olduğu doğrulanmadı).
- Başarı oranı: kAzE_trader 1 tamamlanan işlemle `SuccessfulTransactionRate` = 0,0000 gözlemi — tur verisindeki zaman aşımı iptallerinin satıcıya yazılmasından olabilir (**tahmin; kaynağı ölçülmedi**). Ön yüz 3 işlemden az olunca oranı zaten göstermiyor.
- `usePlatformStats` kancası duruyor (açılıştaki "0 işlem" sayacı bileşeni silindi; ileride geri gelebilir).
- Kriter (7) deneme yayınına kurulum bekliyor (2026-12-13T12:00Z sonrası, sahip onayıyla).

## Notlar
- **Working tree:** kapanış başında worktree `C:\projects\Escrow-T172i` temiz, dal `task/T172i-arayuz` `66fab2e7`'de (`git status` boş). Ana worktree `C:\projects\Escrow`'da izlenmeyen `sh.exe.stackdump` var (bu görevin dosyası değil).
- **Dış varsayımlar:** Yeni paket sürümleri ve lisansları yukarıda (Altyapı). Steam/zincir/Telegram/Resend'e bu görevde istek atılmadı. Tur ortamı gerçek backend (Production ortamı) + LocalDB + sahte sidecar (Steam/TRON/Ethereum); gerçek ürün görselleri ve gerçek Steam OpenID gezilemedi (tur raporu §1.5).
- **Tur ortamı notu:** bir Shopfolio süreci 127.0.0.1:5611'i tuttuğu için tur backend'i 127.0.0.2:5611'e yönlendirildi (`TOUR_STEAM_SIDECAR_URL`); Shopfolio'ya dokunulmadı.
- **Para dalı birleştirme:** `6531fc58`'de çakışma yalnız i18n'de, iki taraf da korundu.
- **Sürüm kayıt zinciri:** para ayağının belge sürümleri 07 v4.31 ve 06 v6.45; tasarım ayağı 04 v4.19 (§11.8). Başlık satırı ve DOC_CHANGELOG girdileri ayaklarda yazıldı; kapanışta ayrıca değiştirilmedi.
- **Yönetici düzeni:** rapor, status, memory ve PR kapanış ajanında; dal CI'ı ve doğrulama yöneticide.
