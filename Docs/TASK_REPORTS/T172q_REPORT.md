# T172q — Steam isteklerine dil başlığı: her istek `Accept-Language: en-US`, sunucu IP'sinde 429 kalkar (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı — #415 `6938065c`, doğrulama tur 1 PASS, deneme yayınına kuruldu (2026-12-18 23:28Z) | **Tarih:** 2026-12-19

---

## Sorun

Yönetici ölçümü (deneme VPS'i, 2026-12-18 21:53–22:14Z, `skinora-steam-sidecar` konteyneri, tek dış IP; kanıt yöneticide): envanter ucu servisin kendi başlıklarıyla (Node `fetch`) 9/9 **429**, yalnız `Accept-Language: en-US` eklenince 2/2 **200**, yalnız tarayıcı `User-Agent`'ı ile 0/2; curl/wget her denemede 200. Profil XML'i 5/5 429 (satıcıya "Steam could not be checked"), teklif listesi 503 `RATE_LIMITED` (S19'un teslim bulma ve 7 günlük okuması çalışmaz). Node `fetch` (undici) başlık verilmezse `accept-language: *` gönderir.

## Yapılan İşler

- **Tek kaynak** `sidecar-steam/src/steamRequestHeaders.ts`:
  - `STEAM_ACCEPT_LANGUAGE = 'en-US'` (ölçülen değer).
  - `withSteamRequestHeaders(headers)` — `fetch` çağrıları için: başlıkları olduğu gibi geçirir, `Accept-Language`'ı (harf büyüklüğü fark etmeksizin) `en-US` ile değiştirir/ekler.
  - `applySteamRequestHeaders(agent)` / `createSteamHttpsAgent()` — `steam-session` için: kütüphanenin başlık seçeneği yok, yalnız `agent` seçeneği var (steam-session 1.9.4 `LoginSession` options; kütüphanenin varsayılanı `new https.Agent({ keepAlive: true })`, aynısı kuruldu). Agent'ın `addRequest`'i (Node'un `ClientRequest`'i kendini agent'a kurucusunda, başlıklar yazılmadan verir) başlığı `setHeader` ile koyar; başlıklar zaten gönderilmişse dokunmaz (oturum yenilemesini `ERR_HTTP_HEADERS_SENT` ile kırmamak için) — bunun sessiz kalmadığını tel testi gösterir.
- **İstek yerleri** bu kaynağa bağlandı (envanter tablosu aşağıda): `HttpInventoryFetcher`, `LimitedAccountService`, `TradeHoldService`, `PlatformHttpClient` (← `PartnerInventoryFetcher`), `HealthController` (GetServerInfo probu), `PlatformSession.steamSessionWebCookies` ve `tools/platformLogin.createLoginSession` (ikisi de `LoginSession(..., { agent: createSteamHttpsAgent() })`).
- **Belgeler:** 08 §2.5a (yeni, v3.58), `INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md` §10, DEPLOY_RUNBOOK §Q.6 "Dil başlığı" + §K.10 "Açık kalanlar" notu, DOC_CHANGELOG (08, 11, DEPLOY_RUNBOOK), plan `11_F9.md` v1.46 görev tanımı, tracker.

## Envanter — Steam'e giden istek yerleri (kriter 1)

Tarama: `grep -rn "steamcommunity\.com\|steampowered\.com" sidecar-steam/src` + `fetch(` / `fetchImpl` / `steam-session` / `steamcommunity` kullanımları (test dışı).

| İstek yeri | Uç | Bugünkü başlıklar (main `a69cb727`) | Yeni başlıklar |
|---|---|---|---|
| `trade/HttpInventoryFetcher.ts` | `GET steamcommunity.com/inventory/{id}/730/2?l=…&count=1000[&start_assetid]` | `Referer`, `Accept` + undici varsayılanları (`accept-language: *` — yerelde ölçüldü) | `Referer`, `Accept`, **`Accept-Language: en-US`** — her sayfa, her yeniden deneme |
| `trade/LimitedAccountService.ts` | `GET steamcommunity.com/profiles/{id}?xml=1` | başlık yok (undici varsayılanları) | yalnız **`Accept-Language: en-US`** — her örnek |
| `platform/PlatformHttpClient.ts` ← `PartnerInventoryFetcher.ts` | `GET steamcommunity.com/tradeoffer/new/partnerinventory/` | `Accept`, `Cookie`, `Referer` (T172h) | aynıları + **`Accept-Language: en-US`** — her bağlam, sayfa, yenileme sonrası tekrar |
| `trade/TradeHoldService.ts` | `GET api.steampowered.com/IEconService/GetTradeHoldDurations/v1/` | `x-webapi-key` | `x-webapi-key`, **`Accept-Language: en-US`** |
| `health/HealthController.ts` | `GET api.steampowered.com/ISteamWebAPIUtil/GetServerInfo/v1/` | başlık yok | **`Accept-Language: en-US`** |
| `platform/PlatformSession.ts` (`steam-session` `getWebCookies`) | `POST login.steampowered.com/jwt/finalizelogin` + çerez aktarımları (`transfer_info`) | kütüphanenin başlıkları (`user-agent`, `accept`, `sec-fetch-*`, `Origin`/`Referer` finalizelogin'de); dil başlığı yok | aynıları + **`Accept-Language: en-US`** (agent) |
| `tools/platformLogin.ts` (`steam-session`, sahibin elle giriş aracı) | `api.steampowered.com/IAuthenticationService/*` (+ finalizelogin akışı) | kütüphanenin başlıkları; dil başlığı yok | aynıları + **`Accept-Language: en-US`** (agent) |
| `trade/InventoryService.ts` `SteamCommunityInventoryFetcher` (`steamcommunity` paketi) | — | **üretimde istek yok**: `index.ts` F2'den beri `HttpInventoryFetcher` bağlıyor; sınıf yalnız `SteamInventoryReadContract.test.ts`'te kuruluyor | değişmedi (istek atmıyor) |
| `health/CommunityHealth.ts` | — | istek atmaz (var olan çağrıların sonucunu sayar) | — |

**Kapsam dışı kalan istek: yok.** Paket üzerinden giden istekler (`steam-session`) agent ile kapsandı; `steamcommunity` paketi üretimde istek atmıyor. Bu yüzden backlog satırı açılmadı (kriter 2 yalnız "mümkün değilse" ister).

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Envanter: her istek yeri × bugünkü × yeni başlıklar | ✓ | Yukarıdaki tablo; tarama komutu tabloda |
| 2 | Tek ortak kaynaktan açık `Accept-Language: en-US`; paket istekleri mümkünse aynı | ✓ | `steamRequestHeaders.ts`; yedi istek yeri ona bağlı (diff `32d6e68d`); `steam-session` agent ile — `steamRequestHeaders.test.ts` "steam-session requests carry the header" (gerçek `LoginSession`, `https.request` yerel sokete yönlendirilerek: `login.steampowered.com/jwt/finalizelogin` ve `api.steampowered.com/IAuthenticationService/…` istekleri `en-US` taşıyor) |
| 3 | Başka davranış değişmez | ✓ | Var olan testler yeşil; ikisi bilinçli değişti (profil okumasının "başlık taşımaz" testi "yalnız dil başlığı" oldu, teklif listesinin tam başlık kontrolüne dil eklendi — Notlar) (sayfalama, 401/403/429 eşlemesi, yeniden deneme, Referer, Cookie). Başlıkları tam eşitlikle kilitleyen testler: `HttpInventoryFetcher` (her sayfa/yeniden denemede `Referer`+`Accept`+dil, `l=english`), `PlatformHttpClient` T172h (`Accept`+`Cookie`+`Referer`+dil), `TradeHoldService` (anahtar+dil), `LimitedAccountService` (yalnız dil) |
| 4 | Her istek yerinde başlık testi + bozma tablosu; var olan testler yeşil | ✓ | 13 yeni test; bozma tablosu: 11 bozmanın 11'i kırmızı; steam servisi 427/427 |
| 5 | Belgeler | ✓ | 08 §2.5a (v3.58), `STEAM_INVENTORY_READ_BEHAVIOR.md` §10, DEPLOY_RUNBOOK §Q.6 + §K.10, DOC_CHANGELOG, `11_F9.md` v1.46, tracker |
| 6 | VPS'te dalın imajıyla üç gerçek okuma 200 / `READ` | ✓ (yönetici, 2026-12-18) | 3 tur × 3 okuma: envanter 200 (Tec-9), profil 200 `limited:false` (canlı, 3 örnek), teklif listesi 200 `READ`; her turda aynı dakikada eski biçim 429 — `evidence/T172q_live_reads_vps_2026-12-18.md`, `STEAM_INVENTORY_READ_BEHAVIOR.md` §10.1 |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Steam servisi birim (vitest, tamamı) | ✓ 427/427 (26 dosya) | `cd sidecar-steam && npx vitest run` — main'de 414; +13 yeni |
| Lint | ✓ | `npm run lint` (eslint src/) temiz |
| Tip | ✓ | `npx tsc --noEmit -p .` çıkış 0; `npm run build` çıkış 0 |
| Biçim | ✓ | `npx prettier --check --end-of-line auto "src/**/*.ts"` temiz (yerel CRLF yüzünden `--end-of-line auto`; CI LF'yle çalışır) |
| `scripts/**/*.test.mjs` | — | `scripts/` değişmedi, koşulmadı |
| Entegrasyon (backend) | — | Backend değişmedi |

Yeni testler:
- `steamRequestHeaders.test.ts` (9): değer `en-US`; öteki başlıklar aynen geçer, girdi değişmez; çağıranın `accept-language`'ı harf büyüklüğünden bağımsız değiştirilir; **yerel HTTP sunucusunda Node `fetch` başlıksız `accept-language: *`, bizim başlıkla yalnız `en-US`** (ölçüm, Node 24); agent'tan geçen istek sunucuya `en-US` ile ulaşır (çağıran `*` verse de, `Referer` korunur); düz agent dil başlığı göndermez; `createSteamHttpsAgent` keep-alive'lı https agent'ı, isteği `en-US` taşır; `steamSessionWebCookies` (finalizelogin) ve `createLoginSession` (kimlik bilgisiyle başlangıç) istekleri `en-US` taşır.
- `HttpInventoryFetcher.test.ts` (+1): sayfa 1, 429 sonrası yeniden deneme, sayfa 2 — üçü de tam başlık kümesi ve `l=english`.
- `LimitedAccountService.test.ts` (+1, 1 değişti): eski "başlık taşımaz" testi "tek başlığı `Accept-Language: en-US` (anahtar/çerez yok)" oldu — asıl amaç (anahtar/çerez sızmaz) korunarak; temiz hesapta 3 örneğin üçü de başlığı taşır.
- `TradeHoldService.test.ts` (+1): başlıklar tam olarak `x-webapi-key` + dil.
- `HealthController.test.ts` (+1): GetServerInfo probu dil başlığı taşır.
- `PlatformHttpClient.test.ts` (1 değişti): T172h tam başlık eşitliğine dil eklendi.
- `PartnerInventoryFetcher.test.ts` (1 genişledi): gerçek `PlatformHttpClient`'la dört isteğin (bağlam 16 sayfa 1, 401, yenileme sonrası tekrar, bağlam 2) hepsinde dil başlığı.

## Bozma tablosu

Her bozma tek dosyada `sed` ile yapıldı, steam servisinin **bütün** birim testleri koşuldu, dosya `git checkout` ile geri alındı (HEAD `32d6e68d` üstünde).

| # | Bozma | Kırmızı test | Sayı |
|---|---|---|---|
| M1 | `STEAM_ACCEPT_LANGUAGE` `'en-US'` → `'*'` | yedi istek yerinin tamamı + ortak kaynak testleri | 15 |
| M2 | `withSteamRequestHeaders` başlığı eklemiyor | `fetch` yerlerinin hepsi (envanter, profil ×2, partnerinventory ×2, trade-hold, health) + kaynak testleri | 10 |
| M3 | agent kancası `setHeader` yapmıyor | agent tel testi, `createSteamHttpsAgent`, steam-session ×2 | 4 |
| M4 | büyük/küçük harf farklı eski başlık silinmiyor | "replaces a caller-supplied Accept-Language whatever its case" | 1 |
| M5 | `HttpInventoryFetcher` sarmalayıcısız | HttpInventoryFetcher T172q testi | 1 |
| M6 | `LimitedAccountService` başlıksız (`{ method: 'GET' }`) | LimitedAccountService ×2 | 2 |
| M7 | `TradeHoldService` yalnız `x-webapi-key` | TradeHoldService T172q testi | 1 |
| M8 | `PlatformHttpClient` `return headers` | PlatformHttpClient T172h + PartnerInventoryFetcher tel testi | 2 |
| M9 | `HealthController` probu başlıksız | HealthController T172q testi | 1 |
| M10 | `PlatformSession` `LoginSession`'a agent vermiyor | "platform session cookie refresh (finalizelogin)" | 1 |
| M11 | `platformLogin` `LoginSession`'a agent vermiyor | "login tool (credentials start)" | 1 |

## Doğrulama
| Alan | Sonuç |
|---|---|
| Doğrulama durumu | Bekliyor (bağımsız doğrulama yöneticide) |
| Bulgu sayısı | — |
| Düzeltme gerekli mi | — |

## Dış Varsayımlar (Adım 4)

| Varsayım | Durum | Kanıt |
|---|---|---|
| Node `fetch` başlık verilmezse `accept-language: *` gönderir | ✓ ölçüldü (Node 24.12.0, yerel) | `steamRequestHeaders.test.ts` "without a header Node fetch (undici) sends `accept-language: *`" — yerel HTTP sunucusu. Konteynerdeki Node 20 (Dockerfile `node:20-alpine`) için yöneticinin ölçümü; yerelde Node 20 koşulmadı. CI Node 24 |
| `Accept-Language: en-US` sunucu IP'sinde 429'u kaldırır | yönetici ölçümü (2/2), kaynak talimat; kod isteğiyle doğrulama kriter (6) — yöneticide | — |
| `steam-session` başlık seçeneği yok, `agent` seçeneği var ve bütün HTTP istekleri ondan geçer | ✓ kaynak okundu | `node_modules/steam-session/dist/LoginSession.js` (1.9.4): `new HttpClient({ httpsAgent: agent, … })`, `defaultHeaders` verilmiyor; `@doctormckay/stdlib` 2.10.0 `HttpClient`: https URL'lerde `nodeOptions.agent = httpsAgent`; `interfaces-external.d.ts` `agent?: HTTPS.Agent`. WebBrowser platformunda taşıma `WebApiTransport` (aynı istemci) |
| Node `ClientRequest` agent'ın `addRequest`'ini başlıklar yazılmadan çağırır | ✓ ölçüldü | agent tel testi (yerel sunucu başlığı aldı) + steam-session testleri (`getHeader('accept-language') === 'en-US'`) |
| Gerçek Steam'e, ağa istek yok | ✓ | Bütün yeni testler 127.0.0.1'e gider; steam-session testleri `https.request`'i yerel, bağlantıyı hemen kesen sokete yönlendirir |

## Gerçek Uç
- Gerçek uç: **yapıldı (yönetici, 2026-12-18 22:40–22:51Z)** — dalın `6f38a35e` kaynağından deneme VPS'inde (rootless Docker) `skinora-steam-sidecar` imajı derlendi ve yalnız bu servis yeniden oluşturuldu. 3 tur × 3 okuma (açık envanter `/api/inventory/<id>?refresh=true`, profil `/api/account-limited/<id>` önbellek silinerek, teklif listesi `/api/partner-inventory/<id>` platform oturumuyla): hepsi 200 / `READ`; her turda aynı dakikada eski biçimli kontrol isteği 429. Servis kaydında o andan sonra uyarı/hata 0; konteyner Node `v20.20.2`, platform oturumu agent'la yenilendi. Kanıt `evidence/T172q_live_reads_vps_2026-12-18.md`; özet `STEAM_INVENTORY_READ_BEHAVIOR.md` §10.1. Steam servisi sunucuda dalın imajıyla çalışmaya devam ediyor (merge'den sonra main'den yeniden derlenir; geri alma etiketi `:pre-t172q`).

## Altyapı Değişiklikleri
- Migration: Yok
- Config/env değişikliği: Yok
- Docker değişikliği: Yok (yalnız `skinora-steam-sidecar` imajı yeniden derlenir — DEPLOY_RUNBOOK §Q.6)
- Yeni dış bağımlılık: Yok (`node:http`/`node:https`)

## Commit & PR
- Branch: `task/T172q-steam-dil-basligi`
- Commit: `8d199eec` — görev tanımı; `32d6e68d` — kod + testler; `92c6a1f2` — belgeler; rapor/status/memory commit'i bunun üstünde
- PR: #415
- CI: yöneticide (yönetici düzeni — yapım ajanı CI izlemez)

## Known Limitations / Follow-up
- **Agent kancası Node'un `ClientRequest` → `agent.addRequest` sırasına dayanır** (`agent-base` ve proxy agent'larının da dayandığı sıra; `@types/node`'da yok). Bir Node sürümü başlıkları daha önce yazarsa kanca başlığı **sessizce** atlar (oturumu kırmamak için bilinçli); `steamRequestHeaders.test.ts`'in agent ve steam-session testleri bunu CI'da kırmızıya çevirir. Konteyner Node 20, CI Node 24. Node 20'de sıra yönetici tarafından servisin kendi konteynerinde ölçüldü (doğrulama tur 1 S4-2; `v20.20.2`, imajdaki `applySteamRequestHeaders` + yerel sunucu: kancalı agent iki istekte de `en-US`, kancasız başlık yok — `evidence/T172q_live_reads_vps_2026-12-18.md` "Ek ölçümler"); CI yalnız Node 24'te koşar, bir Node 20 güncellemesi sırayı değiştirirse CI bunu görmez.
- **`SteamCommunityInventoryFetcher` dil başlığı taşımaz** — üretimde bağlı değil (yalnız sözleşme testi). Yeniden bağlanırsa başlık eklenmeli (08 §2.5a notu).
- `*` ile başlıksız istek ayrımı ve ev IP'sinde karşılaştırma ölçülmedi (`STEAM_INVENTORY_READ_BEHAVIOR.md` §10).
- Sahibin giriş aracı (`platformLogin`) başlığı artık gönderiyor; araç elle ve nadiren koşar, bir sonraki girişte davranışı gözlenir (kimlik bilgisiyle ya da QR).

## Notlar
- **Doğrulama tur 1 (2026-12-18, HEAD `6bd556c8`): PASS, yalnız S4** (`f9-handoff/T172q_VALIDATION.md`). Kapanış (aynı dal): S4-1 kriter 3 satırı iki bilinçli test değişikliğini anıyor; S4-2 Node 20 sırası servisin konteynerinde ölçüldü (kanıt "Ek ölçümler", Known Limitations); S4-3 §10.1'deki curl ek ölçümü kanıt dosyasına yazıldı.
- Working tree: temiz (yeni worktree `C:\projects\Escrow-T172q`, `origin/main` `a69cb727`'den). Ana checkout'taki izlenmeyen `sh.exe.stackdump`'a dokunulmadı.
- Main CI (Adım 0): `49786823184` success, `49786823140` success, `49718214202` success.
- Bağımlılık: yok (T172h/T172g birleşik).
- Var olan iki test bilinçli değişti: `LimitedAccountService` "başlık taşımaz" (amacı anahtar/çerez sızmaması; şimdi tam eşitlikle "yalnız dil başlığı") ve `PlatformHttpClient` T172h tam başlık eşitliği (dil eklendi).
- Sır taraması: test parolası ilk hâlinde commit kancasına takıldı, tanınan yer tutucu (`your_password`) yapıldı; gerçek sır yok.
- Yeni adlar İngilizce (`withSteamRequestHeaders`, `applySteamRequestHeaders`, `createSteamHttpsAgent`, `STEAM_ACCEPT_LANGUAGE`).
- Kapsam dışı: yok → backlog satırı açılmadı.

## Kurulum (yönetici, 2026-12-18)
- #415 squash `6938065c` (CI tamamı yeşil, dal head `fb45df50`). Sunucu kodu `c3eff00b` → `6938065c` (paketle; aradaki fark sidecar-steam, Docs, `scripts/rootless/`, `.github/`, `.claude/` — çalışan başka servise dokunan dosya yok, betik önce bunu denetledi).
- Yalnız steam servisi main'den derlendi (2 dk 42 sn, rootless) ve yeniden oluşturuldu: 23:28:21Z healthy, site 200.
- Kurulum sonrası okuma (23:28Z): eski biçim 429; yeni servisle envanter 200 (Tec-9 görünür), profil 200 `limited:false`, teklif listesi 200 `READ`.
- Temizlik: deneme derleme klasörü, arşiv ve iki geçici imaj etiketi (`t172q-6f38a35e`, `pre-t172q`) silindi; disk %28.
