# T187 — Pazar yeri için ikinci Steam okuma hesabı

**Faz:** F10 (G2) | **Durum:** ✓ Tamamlandı (doğrulama tur 2 PASS, gerçek hesapla okuma denendi) | **Tarih:** 2026-12-28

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

Compose: yeni sır `steam_market_refresh_token` yalnız Steam servisine bağlanır. Belgeler: 05 v3.70, 08 v3.75 (§2.5a, §2.6, §11.2, §11.10), DEPLOY_RUNBOOK §Q.8 (sahibin adımları), §K.10 (kurulumdan önce boş dosya), §L.9; `secrets/README.md`, `.env.example`.

## Kabul kriterleri

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Dört pazar yeri sınıfı ikinci hesapta, platform hesabının kuyruğunda değil; teslim, mutabakat, ödeme doğrulaması yerinde | ✓ | `MarketReadAccount.test.ts` "which reads go…"; `MARKET_VERIFY` iki ayrı yerde kapalı. `startupWiring.test.ts` aynı yolu `index.ts` üzerinden dener |
| 2 | En az 3 sn; 500 geçici, bir kez yinelenir | ✓ | "3 seconds between reads, and the 500" (sahte saat; cevabın bitişinden sayılır, sayfalar dahil) |
| 3 | Yalnız `GET` izin listesi, teklif ucu yok | ✓ | "secrecy and read-only", `PlatformHttpClient` testleri |
| 4 | Engel, kapalı hesap, düşen oturum → girişsiz yol | ✓ | "falling back to the anonymous read" (üç hâl ayrı test); yavaş ve asılı giriş: "lost session while Steam answers the new login late or never" (tur 1, B1). Para ve sipariş kodu değişmedi |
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
| `sidecar-steam` vitest | 600/600 (tur 2'de 598, tur 1'den önce 573, T185'te 515) |
| Tip denetimi, eslint, prettier | temiz |
| `scripts/compose-secrets` ve `compose-exposure` | 52/52 (yalnız `docker compose config`; konteyner açmaz) |
| Backend testleri | Koşulmadı: backend değişmedi (görev talimatı); CI koşar |
| `scripts/` altındaki öteki testler | Tamamlanmadı: bir kısmı Docker ister; CI koşar |

Yeniden üretim testi yalnız tur 1 düzeltmesinde var (aşağıda); görevin kendisi hata düzeltmesi değildir.

## Doğrulama tur 1 (FAIL) ve düzeltmeler

Bakılan commit `ef7d623f`. Verdict'i düşüren tek bulgu B1'dir; N1–N8 küçük notlardır.

| Bulgu | Yapılan |
|---|---|
| **B1** Oturum yenilemesinin süre sınırı yok: okuma 20 sn'yi aşıyor, girişsiz yola dönmüyor | Önce kırmızı test (`43dcb43f`): 15 sn, 25 sn ve hiç bitmeyen girişte 3/3, bir saatte 20 onayda 0/20 okundu. Düzeltme: (1) okuma yenilemeyi en çok kendi son anına ya da istemci kopana kadar bekler, sonra girişsiz yola döner; (2) giriş sürerken yeni okuma hesaba verilmez; (3) bu hesabın girişi 30 sn'de kesilir: başarısız sayılır, gösterge 0 olur, 1 → 30 dk düzeni işler, geç cevap kullanılmaz. Sınır `PlatformSession`'da seçeneklidir, platform hesabında kapalıdır (test: birim ve `index.ts` üzerinden) |
| **N1** Hesaptan 0 eşya kesin sayılıyor | 0 eşya ya da toplamsız cevap girişsiz sorulur (`empty`); girişsiz cevap doğrulamazsa hesabın hatası sayılır |
| **N2** Kullanılmayan ayırma saatlik haktan düşüyor | Hak okuma başlarken yazılır; süresi dolan ya da süren okumaya katılan ayırma geri verir (kopan istemci tur 2 N1'de); girişsiz tekrarlanan okuma bir kez sayılır |
| **N3** Geçersiz tarihli belirteç servisi durduruyor | İkinci hesapta "kullanılamaz" sayılır, servis açılır. Platform belirtecinde davranış aynı: backlog `PlatformTokenImpossibleExpiryStopsService` |
| **N4** Hata metni platform hesabını gösteriyor | Metin hesabı, giriş aracını ve §Q.8'i söyler; platform hesabının metinleri aynı |
| **N5** Runbook 3. adım aynı pencerede çalışmıyor | Yol `sidecar-steam` klasörüne göre yazıldı |
| **N6**, **N8** | Bilinen sınır (aşağıda); N8 ayrıca 08 Ö9'da |
| **N7** Dönüşte alınan yerin tutulduğunu sınayan test yok | Test eklendi; koruma kaldırılınca kırmızı |
| Kapsam dışı: platform hesabında aynı sınırsız bekleme | Değiştirilmedi (O1): backlog `PlatformLoginHasNoTimeout` |

Değişen kendi testi: `startupWiring.test.ts` taklidi artık 0 yerine 1 eşya döner; 0 eşya artık hesaptan kesin sayılmıyor.

**Düzeltmenin bozmaları** (aynı yöntem, 20/20 kırmızı): okuma yenilemeyi sınırsız bekler · istemci kopması yenilemeyi kesmez · giriş sürerken hesap seçilir · girişe süre sınırı yok · süresi dolan girişte eski çerez kalır · platform hesabına da sınır gelir · `index.ts` sınırsız oturum kurar · 0 eşya kesin sayılır · toplamsız cevap kesin sayılır · doğrulanmayan boş cevap sayılmaz · doğrulanan boş cevap da sayılır · kullanılmayan ayırma hak harcar · bekleyen söz uzun sınırda sayılmaz · yeniden dene süresi sözü görmez · birleşen okuma hak harcar · girişsiz yineleme iki hak harcar · dönüş kendi hakkına takılır · dönüşte alınan yer tutulmaz · geçersiz tarih denetimi yok · hata metni platform hesabını söyler.

## Doğrulama tur 2 (PASS) ve kapanış

Bakılan commit `87ba8c51`. S1–S3 bulgu yok; beş küçük not (S4). Gerçek hesapla okuma birleştirmenin koşulu olarak kaldı.

| Not | Yapılan |
|---|---|
| **N1** Süren okumaya katılıp kopan okuma saatlik hakkını ve hesaptaki yerini geri vermiyor | Kendi okumasını başlatmayan her çağrı, nasıl biterse bitsin geri verir (`MarketInventoryService.read`). Test: 12 kopan katılma hakkı bitirmez, yer hemen boşalır |
| **N2** Çalışırken dolan belirtecin log satırı platform hesabını söylüyor | Metin değişmedi; runbook §Q.8 tablosuna `PLATFORM_REFRESH_TOKEN_EXPIRED`, §Q.4'e `steamAccount` notu |
| **N3** §Q.8'in 4. ve 5. adımının nerede koştuğu yazmıyor | Sunucu, §K.10 tanımı ve klasör yazıldı |
| **N4** `index.ts`'in platform SteamID'sini denetime verdiğini tutan test yok | `startupWiring.test.ts`: iki dosyada aynı hesap; ikincisi reddedilir, servis açılır, okuma girişsizdir |
| **N5** Giriş 14–30 sn sürer ve yeni çerez de reddedilirse hesap durdurulmaz, gösterge 1 kalır | Kod değişmedi: backlog `SlowLoginHidesRejectedCookie`; 08 Ö9'a gerçek giriş süresi; §Q.8 5. adım süreyi `PLATFORM_SESSION_REFRESHED` satırının `durationMs` alanından okur |

**Bozmalar (3/3 kırmızı):** geri verme yalnız sonuç alınınca (1 test) · kopmada yalnız yer döner, saatlik hak dönmez (1 test) · `index.ts` denetime `null` verir (1 test).

`origin/main` (T177, #432) dala birleştirildi; çakışmalar yalnız belgelerdeydi.

## Emin olmadıklarım (⚠ öneriler)

1. **Aynı anda en çok 3 söz** (satın alma ve yayın 2, üçüncüsü onayın, arka plan yalnız boşken). Belgede sayı yoktu; Ö9 ölçülünce değişebilir.
2. **401 / 403 `null`, 0 eşya ya da toplamsız cevap hesapla gelirse kesin sayılmaz**, girişsiz sorulur; bu cevabın girişli okumadaki anlamı ölçülmedi.
3. **Dönüş için son 6 saniye ayrılır.** Hesap 14 saniyede cevap veremezse vazgeçilir.
4. **3.000 eşyadan büyük envanter** ilk sayfadan sonra girişsiz okunur. Bu satıcılar her okumada bir hesap isteği de harcar ve girişsiz yerleri garanti değildir.
5. **Üst üste 3 başarısız okuma** 429 gibi soğutur.
6. **Hesabın girişsiz sayılması:** Steam geçersiz çerezi yok sayıp 200 dönerse servis oturumu açık sanır; okuma yine doğrudur, ama hız girişsiz sınırdan yenir. Ölçülmedi.
7. **Giriş süresi sınırı 30 sn** seçildi; gerçek giriş süresi ölçülmedi. Sınır dolunca çalışan bir çerez de bırakılır: süresi gelen olağan yenileme asılırsa hesap en az bir dakika kullanılmaz, okuma girişsiz yapılır.
8. **Giriş 14–30 sn sürüp başarılı olur ama Steam yeni çerezi yine reddederse** okuma girişsiz yola 14. saniyede döner; bu ret sayılmaz, çünkü yenilenen çerezle istek atılmamıştır. Hesap boştayken gelen her okuma aynı beklemeyi yaşayabilir; gösterge 1 kalır (tur 2 N5, backlog `SlowLoginHidesRejectedCookie`).
9. **Hep girişsiz sorulan boş envanter** her okumada bir hesap, bir girişsiz istek harcar.

## Bilinen sınırlar

- Hesap düşerse ya da belirtecin süresi yaklaşırsa alarm yok, yalnız ölçüm: backlog `MarketAccountHasNoAlarm`.
- "Platform hesabıyla aynı mı" denetimi platform belirteci geçersizse yapılamaz (N6). O anda platform oturumu zaten kapalıdır; belirteç düzelip servis açılınca denetim çalışır.
- Gizli envanter hesaba **gövdeli** 401 / 403 dönerse servis bunu oturum düşmesi sayar; tek satıcı hesabın oturumunu kapattırabilir (N8). Okuma yine girişsiz yapılır. Gerçek okumada bakılacak (08 §11.10, Ö9).
- Süre sınırı dolan girişin isteği iptal edilemez (`steam-session` iptal sunmuyor); cevabı yok sayılır.
- Giriş aracı ortaktır: ekranda "PLATFORM account" yazar ve SteamID'yi sahibin ekranına basar (§Q.8 uyarır).
- İkinci hesabın oturum log satırları ortak metni taşır; `steamAccount: "market"` alanıyla ayrılır.
- Pazar yerinin sunucu tarafı henüz yok (T186): birleşince hiçbir akış bu hesabı kullanmaz.

## Güvenlik

Belirteç yalnız dosyadan okunur; geliştirme dışında değişkenle verilirse servis açılmaz. Hesap yalnız `GET /inventory/{steamId}/730/2` isteyebilir. Log ve ölçümde hesap, satıcı ve çerez yok. Yeni bağımlılık yok.

## Gerçek uç denemesi

**Yapıldı** (2026-12-28 22:31; doğrulanan kod `87ba8c51`; ev IP'si; proje sahibinin tarayıcı girişi). Dalın gerçek sınıfları (`MarketReadAccount`, izin listesi, kuyruk) Steam'e 6 `GET` gönderdi, hepsi HTTP 200. Çerez, hesap adı ve SteamID yazılmadı, geçici profil silindi.

| Envanter | Hesapla | Girişsiz | Sonuç |
|---|---|---|---|
| 23 eşya | okundu, 23 / 23 | 23 / 23 | eşya kimlikleri aynı |
| 269 bildirilen, 267 gelen | eksik liste, girişsiz yola döndü | 267 / 269 (gövde boyu da aynı) | iki yol aynı eksik listeyi veriyor |
| Hesabın kendi envanteri (boş) | 0 eşya → `empty`, girişsiz soruldu | 0 | aynı |

**Bulgu:** Steam bazı envanterlerde gönderdiğinden çok eşya bildiriyor. Aynı envanter iki dakika sonra yine 267 / 269 verdi, geçici değil. Eksik liste kesin sayılmadığı için bu satıcı **hesaplı ve girişsiz yolda okunamaz**; kural P2P'de de aynıdır (T125). Backlog 🟡 `InventoryTotalAboveItems`.

**Bu görevde düzeltilen:** böyle üç satıcı arka arkaya gelince hesap boş yere durduruluyordu. Artık eksik listeyi girişsiz okuma da doğrularsa hata sayılmaz (`incomplete`; test var, koruma kaldırılınca kırmızı).

**Denenmedi:** gizli envanter, birden çok sayfalı envanter, belirteçle giriş ve süresi, sunucu IP'si (Ö9, runbook §Q.8).

## Notlar

- Working tree: temiz (ayrı çalışma ağacı).
- Main CI: 52277440092 (CI), 52277440091 (Docker Publish), 52256020945 (E2E) — üçü de success.
- Dış varsayım: envanter ucunun girişli okumada da aynı JSON biçimini verdiği; gerçek denemede doğrulandı (tek sayfalı envanter); biçim bozuksa okuma girişsiz yola döner.
- Testlerin tamamını birden koşan komut Docker isteyen testleri de başlattı; Docker kapalıydı, konteyner açılmadı, koşu durduruldu.

## Commit & PR

- Dal: `task/T187-ikinci-okuma-hesabi` · kod `de009c7c`, tur 1 yeniden üretim `43dcb43f`, düzeltme `87ba8c51`, kapanış sonraki commit
- PR: #434
