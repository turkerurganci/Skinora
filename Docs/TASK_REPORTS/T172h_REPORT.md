# T172h — Teklif listesi okuması gerçek Steam'de çalışır (⚠ PARA)

**Faz:** F9 | **Durum:** ⏳ doğrulamada — (1)–(6) tamam; doğrulama tur 2 PASS, Düşükleri kapatıldı (aşağıda); ✓ merge'den sonra | **Tarih:** 2026-12-09

## Hata

T172g servisi gerçek Steam'de alıcının teklif listesini okuyamıyordu: her istek 401 `{"success":false,"error":"missing required parameter"}` → `PLATFORM_SESSION_DOWN`, üç reddedilen çerez takımından sonra oturum `down`. Kök neden (ölçüm 2026-12-09, `delivery-verification-design/evidence/t172g_service_first_read_2026-12-09.md`): Steam bu uçta teklif sayfasını `Referer` olarak istiyor; 2026-12-08 ölçümleri tarayıcıda teklif sayfasından yapıldığı için `Referer` vardı, "Referer gerekmedi" sonucu yanlıştı. Giriş aracı da mobil doğrulayıcılı hesapta (Steam `DeviceCode` + `DeviceConfirmation` sunuyor) yalnız kod bekliyordu.

## Yapılan İşler

1. **Referer (`sidecar-steam/src/platform/tradeOfferReferer.ts`, yeni):** `steamId64ToAccountId` (SteamID64 − 76561197960265728; bireysel aralık 1 … 2³²−1, dışı null) ve `tradeOfferPageReferer(partner, token)` → `https://steamcommunity.com/tradeoffer/new/?partner=<32 bit>&token=<belirteç>` (belirteç route/backend kuralı `^[A-Za-z0-9_-]{1,20}$`).
2. **`PlatformHttpClient`:** izin listesi denetiminden sonra başlıklar tek yerde kurulur; partnerinventory isteğine `Referer` eklenir. Referer kurulamazsa (partner yok/aralık dışı/32 bit verilmiş, belirteç yok/boş/bozuk) istek **gönderilmeden** `PlatformRequestNotAllowedError` (mesajda sorgu ve Referer yok). İzin listesi değişmedi (sayfanın kendisi `GET /tradeoffer/new/` hâlâ reddedilir); sorgudaki `token` kaldı (ölçülen biçim).
3. **`PartnerInventoryFetcher`:** davranış değişmedi; 401'in neden oturumsuz sayıldığı `isSessionless` yorumunda (kriter 2).
4. **Rota (`api/routes.ts`):** bireysel aralık dışındaki SteamID64 → 400 (istemci zaten reddederdi; 500 yerine doğru 400).
5. **Giriş aracı (`tools/platformLogin.ts`):** yeni `completeSteamGuard` — `DeviceConfirmation`/`EmailConfirmation` kod sormadan beklenir (steam-session bu türlerde kendisi poll eder ve `authenticated` yayar — `LoginSession._processStartSessionResponse`, node_modules'ta okundu); kod da sunuluyorsa kod sorusu ile onay yarışır, onay önce gelirse soru (readline) kapatılır; kod gönderildikten sonra hata gelirse ve oturum zaten onaylanmışsa (kütüphane onaydan sonra handler'ını kapatır) giriş kaybolmaz; reddedilen kodda onay mümkünse yeniden sorulur, değilse giriş biter; bilinmeyen Steam Guard türü açık hata. Belirteç yazımı değişmedi (`writeTokenFile`, servis kurallarıyla).
6. **Belgeler:** 08 §2.4.1 ("Referer gerekmedi" düzeltildi, Referer zorunlu, 401 dayanağı, izin listesi maddesi), §2.7 tablosu (ölçülen 401 gövdesi); `STEAM_INVENTORY_READ_BEHAVIOR.md` §9.3 ek ölçüm, §9.5 düzeltme; DEPLOY_RUNBOOK §Q.1/§Q.4 Referer notu, §Q.2 Windows'ta host yolu birinci + konteyner yolu "Linux sunucuda doğrulanmadı" + Steam Guard anlatımı, §K.4 "Güncelleme" (aralık betiği tek batch → Msg 207; kolon ekleyen ifadelerden sonra `GO`, tek transaction, `sqlcmd -b`; `COMMIT;` öncesi satır sayısı kontrolü); DOC_CHANGELOG.

### Tasarım seçimi — Referer'ı kim kurar

**Seçilen: istemci (`PlatformHttpClient`) gönderdiği URL'den türetir.** Gerekçe: (a) Referer gönderilen sorgunun `partner`/`token`'ından kurulduğu için sorguyla ayrışamaz; (b) her sayfa ve yenileme sonrası tekrar otomatik taşır — çağıranın unutabileceği bir parametre yok; (c) çağıran başka bir sayfa adı veremez (istemci oturum başlıklarını kuran tek yer — statik test bunu zaten sabitliyor); (d) Referer kurulamayan istek hiç çıkmaz, böylece "eksik Referer" 401'i oturum kaybı sanılıp çerez takımı yakılamaz — kriter (2)'nin 401 = oturumsuz dayanağı kodda garanti olur. Bedel: istemci partnerinventory'nin sorgu anlamını bilir — izin listesi zaten tek bu yolu tanıdığı için yeni bir bağ değil. Alternatif (fetcher Referer'ı parametre olarak verir) reddedildi: istemci arayüzüne serbest başlık girer ve (c)/(d) testle değil disiplinle korunurdu.

## Kabul Kriterleri Kontrolü

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| 1 | Her istek (her sayfa dahil) `Referer: …/tradeoffer/new/?partner=<32 bit>&token=<belirteç>`; sayfa yüklenmez, teklif yok, izin listesi + statik test korunur; belirteç ve Referer log/metrik/hata gövdesinde yok | ✓ | `PlatformHttpClient.test.ts` (Referer tam başlık, URL'ye göre değişir, kurulamazsa gönderilmez), `PartnerInventoryFetcher.test.ts` "Referer on every request" (gerçek istemci: sayfalı bağlam 16 + 401 + yenileme + tekrar + bağlam 2 — dört isteğin dördü), `noOfferSending.test.ts` ve izin listesi testleri değişmeden yeşil, `partnerInventoryRoute.test.ts` T172h sızıntı testi (gerçek fetcher + gerçek istemci; 401×2, 429, arkadaş metni, 502, ağ hatası, READ — log, metrik etiketleri, gövdelerde belirteç / `tradeoffer/new/?` / 32 bit no / "Referer" yok) |
| 2 | 401 bugünkü gibi oturumsuz; dayanak kodda ve 08'de | ✓ | `PartnerInventoryFetcher.isSessionless` yorumu; 08 §2.4.1 ve §2.7; test "the measured Referer-less 401 body is read as a lost session"; bayat/yanlış takas belirteci 401 değil 200 alır (ölçüm, tur 2 S4-3 — aşağıda) |
| 3 | Giriş aracı dört onay türü; kod + onay hangisi önce; belirteç yalnız dosyaya, servis kurallarıyla | ✓ | `platformLogin.test.ts` `completeSteamGuard` (11 test: iki onay türü kodsuz, iki kod türü, onay önce → soru kapanır kod gitmez, kod önce, onaydan sonra kod hatası → giriş korunur, reddedilen kod + onay → yeniden sorar, yalnız kod + red → biter ve kodu yazmaz, zaman aşımı → soru kapanır, bilinmeyen tür); `writeTokenFile` değişmedi; tur 2'de `runLogin` / `promptLine` testleri (gizli sorular, zaman aşımı ve hata ile biter) |
| 4 | DEPLOY_RUNBOOK §Q.2 host yolu birinci, konteyner "Linux'ta doğrulanmadı"; §K.4 aralık betiği GO + satır sayısı | ✓ (tur 1'de ✗: `SET XACT_ABORT ON` eksikti — düzeltildi, aşağıda) | DEPLOY_RUNBOOK §Q.2, §K.4 "Güncelleme" |
| 5 | Testler: Referer biçimi (64→32, belirteç), her sayfada, Referer'sız 401 oturum kaybı, giriş dört tür, kritik satırlar bozulup yakalanır | ✓ | `tradeOfferReferer.test.ts` (ölçülen çift 76561199053273410 → 1093007682, C 76561198592067949 → 631802221, aralık sınırları), yukarıdakiler, bozma tablosu |
| 6 | Deneme yayınında A'nın teklif listesi servisle bir kez okunur → `READ`, S18 Tec-9 bağlam 16, iz `v1:d30:p2:w3e0e0211:s666` | ✓ | Yönetici ölçtü, 2026-12-09 17:36Z (`delivery-verification-design/evidence/t172h_live_read_2026-12-09.md`): dalın `6ebab883` imajı, servisin iç ucu → HTTP 200 **`READ`**; bağlam 16'da assetid 54796879915, bağlam 2 boş; sertifika `ItemCertificateDecoderTests.RealCertificate3` ile aynı → iz `v1:d30:p2:w3e0e0211:s666`. Doğrulama tur 2, imajdaki 52 `dist/*.js` dosyasının sha256'sını `766dfa4d`'den derlenen çıktıyla karşılaştırdı: okuma yolu aynı, tek fark `tools/platformLogin(.test).js`. Tur 2 düzeltmeleri de okuma yoluna dokunmaz (yalnız giriş aracı, testi ve `isSessionless` yorumu). Okumadan önceki 3 `STEAM_UNAVAILABLE` Docker DNS'inden (kanıt dosyasında; ortam, kod değil) |

## Test Sonuçları

- `cd sidecar-steam && npx vitest run` → **25 dosya, 414 test geçti** (2026-12-09, tur 2 düzeltmelerinden sonra; tur 1'den sonra 404, ilk yapımda 399).
- `npm run build` (tsc) temiz; `npm run lint` temiz; değişen 10 dosyada `prettier --check` temiz (tüm depoda `format:check` uyarıları yerel `core.autocrlf` CRLF artığı — CI "1. Lint" LF'te yetkili).
- Backend / frontend değişmedi.

### Bozma (kritik satırlar bilerek bozuldu, test koşuldu, geri alındı)

Betik: her satır `perl -0pi` ile bozuldu, `vitest run src/platform src/api/partnerInventoryRoute.test.ts src/tools` koşuldu, `git checkout --` ile geri alındı; sonda `git status` temiz.

| # | Bozulan satır | Kırmızı test sayısı | Örnek yakalayan |
|---|---|---|---|
| M1 | `PlatformHttpClient`: `headers.Referer = referer` kaldırıldı | 5 | "sends the trade offer page as Referer", "all four requests carry the Referer", rota sızıntı testi |
| M2 | `steamId64ToAccountId` 64 bit döndürür | 8 | Referer biçimi testleri, istemci ve fetcher Referer testleri |
| M3 | Referer'dan `token` çıkarıldı | 6 | Referer biçimi, istemci/fetcher/rota testleri |
| M4 | Referer kurulamayınca reddetme kapatıldı (`&& false`) | 6 | "refused before sending" (6 durum) |
| M5 | `isSessionless`'tan 401 çıkarıldı | 6 | "measured Referer-less 401 … lost session", 401 yenileme testleri |
| M6 | Rotada 32 bit denetimi kaldırıldı | 1 | "400 for a SteamID64 outside the individual range" |
| M7 | `completeSteamGuard`: `prompt.cancel()` kaldırıldı | 3 | "approval first → the prompt is withdrawn", zaman aşımı, reddedilen kod |
| M8 | Kod hatasında "zaten onaylandı mı" denetimi kaldırıldı | 1 | "the code fails because the login was approved meanwhile → the login is kept" |
| M9 | `DeviceConfirmation` yok sayıldı | 2 | "approval only (4)", "code + approval … approval first" |
| M10 | Hesap no alt sınırı (`<= 0n`) kaldırıldı | 5 | "no account id for the base itself", aralık dışı istemci/rota testleri |

## Doğrulama tur 1 düzeltmeleri

Doğrulama tur 1 (HEAD `6ebab883`) FAIL verdi; düzeltilen bulgular:

| Bulgu | Düzeltme | Kanıt |
|---|---|---|
| **S1-1** — §K.4 "tek transaction korunur" diyordu, `SET XACT_ABORT ON` yoktu | Uygulama adımı (d) artık iki satırlık bir sarmalayıcı koşar: `SET XACT_ABORT ON;` + `:r /tmp/update.sql` (T172g kurulumunda kullanılan yöntem). "Tek transaction" cümlesi XACT_ABORT'a bağlandı; "`XACT_ABORT` olmadan `-b` yetmez" tuzağı ve satır sayısı kontrollerinin hata veren ifadeyi yakalamadığı yazıldı | LocalDB, `sqlcmd -b -I`, doğrulayıcının deneyi yeniden koşuldu (BOM'lu betikle): sarmalayıcısız → PK ihlali, çıkış 1, ama `col_B_exists=1`, `hist_rows=1` (yarım migration "uygulandı"); sarmalayıcıyla → çıkış 1, `0/0`, açık transaction 0; hatasız betik sarmalayıcıyla → çıkış 0, `1/1` (normal COMMIT). `:r` BOM'lu dosyayı doğru okudu |
| **S4-1** — giriş aracının onay süresi steam-session varsayılanı 30 sn | `LOGIN_TIMEOUT_MS = 5 dk`; oturum `createLoginSession()` ile kurulur ve süre kurulurken (ilk yoklamadan önce — kütüphane sonradan ayarı reddeder) atanır. Gerekçe: e-posta gecikmesi + bağlantıya tıklama / uygulamayı açma / kod yazma. Zaman aşımı mesajı süreyi söyler. DEPLOY_RUNBOOK §Q.2'ye süre ve Steam'in kendi sınırının ölçülmediği yazıldı | Testler: değer 300 000 ms; gerçek `LoginSession` (1.9.4, Steam işleyicisi sahte, sahte saat) 60 sn'de hâlâ yokluyor, 4 dk 50 sn'de `timeout` yok, 5 dk'da bir kez `timeout`; statik: araç oturumu yalnız `createLoginSession` ile kurar |
| **S4-2** — kod + onay sunulurken stdin kapanırsa "onayı bekle" dalı testsizdi (M16 yakalanmadı) | İki test: kod + onay, stdin kapanır → araç bitmez, "waiting for the approval" yazar, onay gelince başarılı, kod gönderilmez; yalnız kod, stdin kapanır → "No Steam Guard code entered" | Bozma tablosu aşağıda |

**Bozma (tur 1 düzeltmeleri; yedekle boz → `vitest run src/tools` → geri yaz, sonda dosya yedekle aynı):**

| # | Bozulan satır | Kırmızı test | Yakalayan |
|---|---|---|---|
| M16 | `if (approval === null) throw …` → koşulsuz `throw` | 1 | "code + approval: stdin closes (no code) → waits for the approval" |
| M17 | `session.loginTimeout = LOGIN_TIMEOUT_MS;` kaldırıldı | 2 | "is 5 minutes…", "a pending approval still polls after … 30 s" |
| M18 | `main` oturumu `new LoginSession(…)` ile doğrudan kurar | 1 | "the tool builds its session only through createLoginSession (static)" |
| M19 | `LOGIN_TIMEOUT_MS` 30 sn | 2 | "is 5 minutes…", "a pending approval still polls…" |

Kalan bulgular: **S3-1** (kriter 6 kanıt dosyası) ve **S4-3** (dal CI'ı) yöneticide.

## Doğrulama tur 2 düzeltmeleri

Doğrulama tur 2 (HEAD `766dfa4d`) PASS verdi, dört Düşük (S4) bulguyla. Düzeltilenler:

| Bulgu | Düzeltme | Kanıt |
|---|---|---|
| **S4-2a** — `main()`'de kod sorusunun gizli sorulması testsizdi (doğrulayıcının B25'i yakalanmadı) | `main()`'in mantığı bağımlılık alan `runLogin(args, deps)`'e çıkarıldı (oturum, soru, yazma, belirteç yazıcı); davranış aynı. `promptLine` terminal akışlarını isteğe bağlı parametre olarak alır (varsayılan stdin/stdout). `main` artık yalnız `parseArgs` + `createLoginSession` + `runLogin`; `promptLine` ve `writeTokenFile`'ı sarmalamadan verir | Testler: hesap adı açık, parola ve kod gizli soruluyor; parola, kod ve belirteç ekrana yazılmıyor; `promptLine` gizliyken yazılan karakter terminale ulaşmıyor (açıkken ulaşıyor, yani test yankıyı görebiliyor); statik: `main` `prompt: promptLine` ve `writeToken: writeTokenFile` verir |
| **S4-2b** — `timeout` dinleyicisi testsizdi (B26: kaldırılırsa araç asılı kalır) | Aynı çıkarma; `runLogin` testleri sahte oturumla (EventEmitter) koşar | Testler: kod sorusu açıkken `timeout` → araç birkaç döngü turunda "timed out … 5 minutes" hatasıyla biter, soru kapanır, belirteç yazılmaz; QR beklerken `timeout` → hata; `error` → "Login failed: …"; operatör henüz yazmadan gelen `timeout` işlenmemiş hata olmaz |
| **S4-2c** — `alreadyAuthenticated` içindeki `setImmediate` (B24 etkisiz) | **Kaldırıldı**, kontrol artık doğrudan `isAuthenticated`. Gerekçe kütüphane kaynağından (steam-session 1.9.4): `_doPoll` `authenticated`'ı eşzamanlı yayar (`LoginSession.js` 528), bu yüzden `isAuthenticated` bir mikro görev sonra doğrudur; ardından gelen `cancelLoginAttempt` → `AuthenticationClient.close()` yalnız 2 sn'lik bir zamanlayıcı kurar (250–257), `WebApiTransport.close()` boştur (69; `WebBrowser` bu taşıyıcıyı kullanır, `LoginSession.js` 75–81). Yani onay, bekleyen kod isteğini kendisi düşürmez; kod isteğinin reddi kendi HTTP cevabıyla, daha sonraki bir geri çağrıda gelir — o zaman `isAuthenticated` zaten doğru. Tek fark: iki cevap aynı döngü turunda ve red önce gelirse, araç "refused the code" yazar, sonra yarış onayı görüp girişi bitirir (sonuç aynı) | Yeni test "refusal first, approval in the next callback → the login is still kept"; mevcut "the code fails because the login was approved meanwhile" testi `setImmediate`'sız da geçiyor (doğrulayıcının B24 gözlemiyle aynı) |
| **S4-3** — bayat takas belirtecinin 401 üretip üretmediği ölçülmemişti | Yönetici ölçtü (`delivery-verification-design/evidence/t172h_stale_token_read_2026-12-09.md`): eşleşmeyen 8 karakterlik belirteç sorguda ve `Referer`'da → 200, gerçek belirteçle aynı cevap. Sonuç 08 §2.4.1 ve §2.7 tablosuna, `STEAM_INVENTORY_READ_BEHAVIOR` §9.5'e ve `PartnerInventoryFetcher.isSessionless` yorumuna kanıt adıyla işlendi; ölçülmeyenler (başka ortak hesaplar, yalnız C → A; Steam'in ileride değişmesi; belirteçsiz istek hiç çıkmaz) yazıldı. Kod davranışı değişmedi | Belgeler |
| **S4-4** — rapor ve status kriter (6)'yı "yöneticide" diyordu | Kriter (6) satırı ✓ ve kanıtıyla; IMPLEMENTATION_STATUS satırı "⏳ doğrulamada" (✓ merge'den sonra yöneticide) | Bu rapor, IMPLEMENTATION_STATUS |

**Bozma (tur 2 düzeltmeleri; betik `mutate.mjs`: dosyayı boz → `vitest run src/tools/platformLogin.test.ts` → geri yaz, sonda `git status` yalnız düzeltme değişiklikleri):**

| # | Bozulan satır | Kırmızı test | Yakalayan |
|---|---|---|---|
| M20 (B25) | `runLogin`: kod sorusu `prompt(question, false)` | 1 | "asks the account name shown, the password and the Steam Guard code hidden…" |
| M21 | Parola sorusu gizli değil | 1 | aynı |
| M22 | `promptLine` `hidden`'ı yok sayar (yankı terminale gider) | 1 | "hidden: what is typed is answered but never reaches the terminal" |
| M23 (B26) | `timeout` dinlenmez | 3 | iki zaman aşımı testi + "a timeout before the operator has typed anything…" |
| M24 | `runLogin`'de erken `timeout` yakalanmaz (`authenticated.catch` kaldırıldı) | 0 test, 1 işlenmemiş hata → koşu kırmızı (çıkış 1) | "a timeout before the operator has typed anything does not surface as unhandled" |
| M25 (S4-2c) | Kod hatasında `isAuthenticated` kontrolü kaldırıldı | 1 | "the code fails because the login was approved meanwhile → the login is kept" |
| M26 | `error` dinlenmez | 1 | "a session error → Login failed" |
| M27 | Belirteç yerine boş metin yazılır | 1 | "asks the account name shown…" (`writeToken` argümanı) |
| M28 | `main` kod/parola sorusunu `promptLine(question, false)` ile sarmalar | 1 | statik "main passes the terminal prompt and the token writer as they are" |

Kalan: **S4-1** (dal CI'ında HEAD için yeşil run) yöneticide — yapımcı dal CI'ını izlemez.

## Altyapı Değişiklikleri

Yok (yeni paket yok, compose/secret değişmedi). Yeni dosyalar: `sidecar-steam/src/platform/tradeOfferReferer.ts` + testi.

## Mini güvenlik kontrolü

- Sır sızıntısı: Referer belirteci taşır; yalnız `steamcommunity.com`'a gider (köken izin listesiyle sabit), log/metrik/hata gövdesine girmediği testle gösterildi; ret mesajı sorguyu ve Referer'ı yazmaz. Giriş aracı kodu yazmaz/yansıtmaz (gizli girdi; hata mesajında kod yok — testle).
- Yazma yolu: izin listesi ve statik test değişmedi; teklif sayfası `GET`'i hâlâ reddedilir.
- Girdi doğrulama: rota bireysel aralık dışı SteamID64'ü 400'le reddeder.
- Yeni dış bağımlılık: yok.

## Commit & PR

- Dal: `task/T172h-teklif-listesi-referer`
- Commit'ler: `88b28cfc` (kod + test), belge commit'i, rapor/status commit'i (son hash PR'da)
- PR: #395

## Known Limitations / Follow-up

- Giriş aracının T172h sürümü gerçek Steam'de çalıştırılmadı (yasak); aynı yolu yapan geçici kopya 2026-12-09'da host'ta çalışmıştı. Konteyner yolu Linux sunucuda doğrulanmadı.
- Steam'in redirect / 403 / 2xx HTML oturumsuz biçimleri hâlâ ölçülmedi (T172g plan §10 madde 5); 401 gövdesi artık ölçülü.
- §K.4 güncelleme adımları deneme yayınında koşulmadı; `XACT_ABORT` sarmalayıcısının davranışı LocalDB'de ölçüldü (aşağıda). Container'daki sqlcmd (mssql-tools18) ile aynı sarmalayıcı T172g kurulumunda kullanıldı.

## Notlar

- **Working tree:** temiz (worktree `C:\projects\Escrow-T172h`, origin/main `8bf94621`).
- **Main CI startup:** `48358475218` success, `48358475118` success, `48257779578` success.
- **Dış varsayımlar:** (1) Referer zorunluluğu — kanıt dosyası 2026-12-09 (Referer'sız 401, Referer'la 200, oturumsuz Referer'lı/Referer'sız aynı 401). (2) steam-session `DeviceConfirmation`/`EmailConfirmation`'da kendisi poll eder, kod gönderimi poll'u yeniden başlatır, `authenticated`'dan sonra `cancelLoginAttempt` handler'ı kapatır — `node_modules/steam-session/dist/LoginSession.js` `_processStartSessionResponse`, `submitSteamGuardCode`, `_doPoll` okundu (paket `^1.9.4`). (3) 32 bit = SteamID64 − 76561197960265728 — backend `TransactionAcceptanceService.SteamId64ToId32Offset` ile aynı; ölçülen çift 76561199053273410 ↔ `partner=1093007682`.
- Gerçek Steam'e istek atılmadı; `secrets/**` / `.env*` okunmadı; giriş aracı çalıştırılmadı; Docker kullanılmadı.
