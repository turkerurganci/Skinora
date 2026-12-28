# T187 — Pazar yeri için ikinci Steam okuma hesabı

**Faz:** F10 (G2) | **Durum:** ⏳ Devam ediyor — doğrulama bekliyor | **Tarih:** 2026-12-28

---

## Yapılan

Pazar yerinin satıcı envanteri okumaları (satın alma, onay, yayın, arka plan) ikinci bir Steam hesabının kendi kuyruğundan geçer. Hesap yoksa, doluysa ya da çalışmıyorsa okuma T185'teki girişsiz yoldan yapılır. Yalnız Steam servisi (`sidecar-steam`), compose ve belgeler değişti; backend, veritabanı ve arayüz değişmedi, geçiş yok.

| Dosya (`sidecar-steam/src`) | Ne |
|---|---|
| `platform/MarketReadAccount.ts` (yeni) | Hesabın kuyruğu, yer sözü, okuma, 5xx yinelemesi, oturum yenileme, soğuma |
| `config/marketAccountCredentials.ts` (yeni), `config/platformCredentials.ts` | Kimlik yalnız sır dosyasından; platform hesabının yükleyicisi ortaklaştırıldı, mesajları aynı |
| `queue/CommunityReadQueue.ts` | Yer ayırmada hesap seçimi; hesap okuyamazsa girişsiz yer |
| `trade/MarketInventoryService.ts` | Önce hesap, sonra girişsiz okuma |
| `platform/PlatformHttpClient.ts` | Bu hesap için ayrı izin listesi: tek `GET` yolu |
| `queue/PriorityRateLimitedQueue.ts`, `platform/PlatformAccountQueue.ts` | İsteğe bağlı en az aralık; varsayılanı yok, platform hesabı kullanmaz |
| `platform/PartnerInventoryFetcher.ts`, `trade/HttpInventoryFetcher.ts` | Yalnız tip ve dışa açılan sayfa boyu sabiti |
| `metrics.ts`, `index.ts` | Üç gösterge, bir sayaç; bağlama, açılış ve kapanış |

Compose: yeni sır `steam_market_refresh_token` yalnız Steam servisine bağlanır. Belgeler: 05 v3.68, 08 v3.73 (§2.5a, §2.6, §11.2), DEPLOY_RUNBOOK §Q.8 (sahibin adımları), §K.10 (kurulumdan önce boş dosya), §L.9; `secrets/README.md`, `.env.example`.

## Kabul kriterleri

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Dört pazar yeri sınıfı ikinci hesapta, platform hesabının kuyruğunda değil; teslim, mutabakat, ödeme doğrulaması yerinde | ✓ | `MarketReadAccount.test.ts` "which reads go…"; `MARKET_VERIFY` iki ayrı yerde kapalı. `startupWiring.test.ts` aynı yolu `index.ts` üzerinden dener |
| 2 | En az 3 sn; 500 geçici, bir kez yinelenir | ✓ | "3 seconds between reads, and the 500" (sahte saat; cevabın bitişinden sayılır, sayfalar dahil) |
| 3 | Yalnız `GET` izin listesi, teklif ucu yok | ✓ | "secrecy and read-only", `PlatformHttpClient` testleri |
| 4 | Engel, kapalı hesap, düşen oturum → girişsiz yol | ✓ | "falling back to the anonymous read" (üç hâl ayrı test). Para ve sipariş kodu değişmedi |
| 5 | Hesap tanımlı değilse T185 | ✓ | Dosya yok / boş / dizin / süresi geçmiş: servis açılır, okuma girişsiz (`startupWiring.test.ts`); T185'in testleri değişmeden yeşil |
| 6 | Kimlik yalnız sır | ✓ | Log ve ölçüm testleri; farkın taraması: yalnız uydurma SteamID'ler (`…001`, `…002`, `…099`), belirteç yok |
| 7 | Takas kısıtı denetimi hesaba geçmez | ✓ | Aynı testler: takas isteği hep çerezsiz |
| 8 | O1, O3, O7 | ✓ | Aşağıda |

## P2P'de değişen (02 §24.1)

Yok; istisna kullanılmadı. Platform hesabının izin listesi, kuyruk hızı, `/health` cevabı ve başlangıç mesajları aynı.

**Değişen mevcut test dosyaları (iki tane; hiçbir P2P beklentisi değişmedi):**
- `config/startupWiring.test.ts`: `start()` yardımcısına yeni değişkeni boşaltan iki satır; gerisi yeni testler.
- `scripts/compose-secrets.test.mjs`: sır haritasına ve yasaklı değişken listesine yeni sır; bir yeni test.

## Bozma

Her satır tek başına bozuldu, `src/platform`, `src/queue`, `src/config` ve `marketReads` testleri koşuldu, sonra geri alındı.

| Bozma | Sonuç (düşen test) |
|---|---|
| teslim okuması (`MARKET_VERIFY`) hesaba geçer | kırmızı (1) |
| pazar yeri okuması hesaba gitmez | kırmızı (25) |
| 3 sn aralık yok | kırmızı (2) |
| aralık cevaptan değil istekten sayılır | kırmızı (1) |
| 500 yinelenmez | kırmızı (3) |
| 500 sınırsız yinelenir | kırmızı (6) |
| 403 / 401 kesin sayılır, girişsiz sorulmaz | kırmızı (3) |
| girişsiz yola dönülmez | kırmızı (14) |
| 429 hesabı soğutmaz | kırmızı (1) |
| oturum düşükken hesap seçilir | önce **yeşil**, test eklenince kırmızı (1) |
| oturum yenilenmez | kırmızı (4) |
| reddedilen çerez sayılmaz | kırmızı (1) |
| üst üste hata hesabı durdurmaz | kırmızı (2) |
| doğrulanmayan ret sayılmaz | kırmızı (1) |
| hesap kendi envanterini okur | kırmızı (2) |
| onaya ayrılan yer yok | kırmızı (1) |
| girişsiz dönüş kuyruk sınırlarına bakmaz | önce **yeşil**, test eklenince kırmızı (1) |
| girişsiz dönüşe süre bırakılmaz | önce **yeşil**, test eklenince kırmızı (1) |
| örnek eksikken hesap tutulur | kırmızı (2) |
| arka planın saat sınırı hesapta yok | kırmızı (1) |
| eksik liste kabul edilir | kırmızı (1) |
| büyük envanter hesapta sürer | kırmızı (1) |
| istemci her yola izin verir | kırmızı (4) |
| istemci platform hesabının izin listesiyle açılır (`index.ts`) | kırmızı (1) |
| hesap kuyruğa bağlanmaz (`index.ts`) | kırmızı (1) |
| SteamID açılış satırında | kırmızı (1) |
| platform hesabı ikinci hesap olur | kırmızı (1) |
| okunamayan dosya servisi durdurur | kırmızı (2) |

28 bozmanın 28'i son hâlde kırmızı. İlk koşuda üçü yeşildi; bir teste beklenti, iki de yeni test eklendi.

## Testler

| Ne | Sonuç |
|---|---|
| `sidecar-steam` vitest | 573/573 (T185'te 515) |
| Tip denetimi, eslint, prettier | temiz |
| `scripts/compose-secrets` ve `compose-exposure` | 52/52 (yalnız `docker compose config`; konteyner açmaz) |
| Backend testleri | Koşulmadı: backend değişmedi (görev talimatı); CI koşar |
| `scripts/` altındaki öteki testler | Tamamlanmadı: bir kısmı Docker ister; CI koşar |

Yeniden üretim testi yok: görev hata düzeltmesi değil.

## Emin olmadıklarım (⚠ öneriler)

1. **Aynı anda en çok 3 söz** (satın alma ve yayın 2, üçüncüsü onayın, arka plan yalnız boşken). Belgede sayı yoktu; Ö9 ölçülünce değişebilir.
2. **401 / 403 `null` hesapla gelirse kesin sayılmaz**, girişsiz sorulur; bu cevabın girişli okumadaki anlamı ölçülmedi.
3. **Dönüş için son 6 saniye ayrılır.** Hesap 14 saniyede cevap veremezse vazgeçilir.
4. **3.000 eşyadan büyük envanter** ilk sayfadan sonra girişsiz okunur. Bu satıcılar her okumada bir hesap isteği de harcar ve girişsiz yerleri garanti değildir.
5. **Üst üste 3 başarısız okuma** 429 gibi soğutur.
6. **Hesabın girişsiz sayılması:** Steam geçersiz çerezi yok sayıp 200 dönerse servis oturumu açık sanır; okuma yine doğrudur, ama hız girişsiz sınırdan yenir. Ölçülmedi.
7. **Gizli envantere 200 ve 0 eşya** dönülürse boş sanılır; girişsiz yolda da böyledir. Ö9'da bakılmalı.

## Bilinen sınırlar

- Hesap düşerse ya da belirtecin süresi yaklaşırsa alarm yok, yalnız ölçüm: backlog `MarketAccountHasNoAlarm`.
- "Platform hesabıyla aynı mı" denetimi platform belirteci geçersizse yapılamaz.
- Giriş aracı ortaktır: ekranda "PLATFORM account" yazar ve SteamID'yi sahibin ekranına basar (§Q.8 uyarır).
- İkinci hesabın oturum log satırları ortak metni taşır; `steamAccount: "market"` alanıyla ayrılır.
- Pazar yerinin sunucu tarafı henüz yok (T186): birleşince hiçbir akış bu hesabı kullanmaz.

## Güvenlik

Belirteç yalnız dosyadan okunur; geliştirme dışında değişkenle verilirse servis açılmaz. Hesap yalnız `GET /inventory/{steamId}/730/2` isteyebilir. Log ve ölçümde hesap, satıcı ve çerez yok. Yeni bağımlılık yok.

## Gerçek uç

**Yöneticide.** Talimat gereği Steam'e istek atılmadı ve giriş denenmedi. Gerçek hesapla en az bir okuma (`Referer` ve çerez başlıklarıyla) birleşmeden önce, §Q.8'deki sunucu komutları kurulumda denenmeli. Ö9 (kapasite) sahibindir.

## Notlar

- Working tree: temiz (ayrı çalışma ağacı).
- Main CI: 52277440092 (CI), 52277440091 (Docker Publish), 52256020945 (E2E) — üçü de success.
- Dış varsayım: envanter ucunun girişli okumada da aynı JSON biçimini verdiği; ölçülmedi, biçim bozuksa okuma girişsiz yola döner.
- Testlerin tamamını birden koşan komut Docker isteyen testleri de başlattı; Docker kapalıydı, konteyner açılmadı, koşu durduruldu.

## Commit & PR

- Dal: `task/T187-ikinci-okuma-hesabi` · kod `de009c7c`
- PR: #434
