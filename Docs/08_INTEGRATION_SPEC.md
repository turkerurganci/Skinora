# Skinora — Integration Specifications

**Versiyon: v3.90** | **Bağımlılıklar:** `02_PRODUCT_REQUIREMENTS.md`, `03_USER_FLOWS.md`, `05_TECHNICAL_ARCHITECTURE.md`, `06_DATA_MODEL.md`, `07_API_DESIGN.md` | **Son güncelleme:** 2026-12-31 — Ethereum yedek sağlayıcısı (deneme ağında Ankr); §11.9 fiyat okumasının sınırları; §11.10 Ö9. · Değişiklik geçmişi: [DOC_CHANGELOG.md](DOC_CHANGELOG.md#08_integration_specmd)

---

## İçindekiler

1. [Genel Bakış](#1-genel-bakış)
2. [Steam Entegrasyonu](#2-steam-entegrasyonu)
3. [Blockchain Entegrasyonu — TRON (TRC-20) ve Ethereum (ERC-20)](#3-blockchain-entegrasyonu--tron-trc-20-ve-ethereum-erc-20)
4. [Email Servisi](#4-email-servisi)
5. [Telegram Bot API](#5-telegram-bot-api)
6. [Discord Bot API](#6-discord-bot-api)
7. [Piyasa Fiyat Verisi](#7-piyasa-fiyat-verisi)
8. [Bağımlılık Risk Matrisi](#8-bağımlılık-risk-matrisi)
9. [Ortam Konfigürasyonu](#9-ortam-konfigürasyonu)
10. [Geolocation ve VPN Sinyali (Geo-block)](#10-geolocation-ve-vpn-sinyali-geo-block--02-211-03-11a1)
11. [Pazar Yeri Entegrasyonları (hedef)](#11-pazar-yeri-entegrasyonları-hedef)

---

## 1. Genel Bakış

Bu doküman, Skinora platformunun üçüncü parti servislerle olan entegrasyonlarını detaylandırır. Her entegrasyon için API detayları, limitleri, hata senaryoları, retry stratejisi ve bağımlılık riski tanımlanır.

**Kapsam:** Sadece dış servis entegrasyonları. İç servis iletişimi (sidecar ↔ backend) 05 §3.4'te tanımlıdır.

### 1.1 Entegrasyon Envanteri

| # | Entegrasyon | Runtime | Kullanım | Kritiklik |
|---|-------------|---------|----------|-----------|
| 1 | Steam OpenID | .NET Backend | Kullanıcı kimlik doğrulama | Kritik — giriş yapılamaz |
| 2 | Steam Web API | Node.js Sidecar | Profil bilgisi, MA kontrolü | Kritik — profil çekilemez |
| 3 | Steam Community (Inventory + Trade Offer) | Node.js Sidecar | Envanter okuma, trade offer gönderme/takip/onay | Kritik — işlem başlatılamaz, item transferi durur |
| 4 | Tron Blockchain (TronWeb) | Node.js Blockchain Service (TRON) | Adres üretimi, transfer, imzalama | Kritik — TRON'da ödeme durur |
| 5 | TronGrid API | Node.js Blockchain Service (TRON) | Blockchain sorgulama, monitoring | Kritik — TRON'da ödeme doğrulama durur |
| 5a | Ethereum ağı + JSON-RPC sağlayıcısı (birincil + yedek) — **F8 hedefi, T150–T154** | Node.js Ethereum Service (ayrı konteyner, K7) | Adres üretimi, izleme (`eth_getLogs`, `finalized`), transfer, imzalama, yakıt | Kritik — Ethereum'da ödeme durur; TRON çalışmaya devam eder (§3.0) |
| 6 | Email Servisi (Resend) | .NET Backend | Transactional email bildirimleri | Yüksek — bildirim gecikmesi |
| 7 | Telegram Bot API | .NET Backend | Kullanıcı + admin bildirimleri | Orta — alternatif kanallar var |
| 8 | Discord Bot API | .NET Backend | Kullanıcı bildirimleri | Orta — alternatif kanallar var |
| 9 | Steam Market Price API | .NET Backend | Fraud tespiti için fiyat verisi | Orta — cache ile tolere edilir |

### 1.2 Ortak Yaklaşımlar

Tüm entegrasyonlarda uygulanan ortak pattern'ler:

| Pattern | Uygulama |
|---------|----------|
| **Retry** | Exponential backoff — her entegrasyona özel parametreler (bu dokümanda tanımlı) |
| **Circuit breaker** | Ardışık hata eşiği aşıldığında entegrasyon devre dışı, periyodik deneme ile otomatik iyileşme |
| **Timeout** | Her dış çağrı için bağlantı ve okuma timeout'u tanımlı |
| **Logging** | Tüm dış çağrılar `correlationId` ile loglanır (05 §9.1) |
| **Health check** | Her entegrasyon `/health` endpoint'inde kontrol edilir (05 §9.5) |
| **Credential yönetimi** | Tüm secret'lar 05 §3.5'teki stratejiyle yönetilir |

### 1.3 Circuit Breaker Parametreleri

| Parametre | Varsayılan | Açıklama |
|-----------|-----------|----------|
| Failure threshold | 5 ardışık hata | Devreyi açar (trip) |
| Recovery timeout | 30 saniye | Devre açıkken bekleme süresi |
| Half-open probe | 1 istek | Recovery sonrası deneme |
| Success threshold | 2 ardışık başarı | Devreyi kapatır (reset) |

> **Not:** Değerler entegrasyon bazında farklılaştırılabilir. Kritik entegrasyonlar (Steam, Blockchain) için daha agresif recovery (daha kısa timeout) uygulanır.

---

## 2. Steam Entegrasyonu

Steam entegrasyonu **iki** bileşenden oluşur: OpenID (kimlik doğrulama) ve Web API + Community (veri sorgulama — envanter okuma, trade-hold probu). Üçüncü bileşen olan Trade Offer (item transferi) v3.0'da kaldırıldı: platform trade'in tarafı değildir (§2.4, 02 §2.1) ve onu yöneten `steam-tradeoffer-manager` bağımlılığı T133'te düştü (§2.5).

### 2.1 Steam OpenID (Kimlik Doğrulama)

**Protokol:** OpenID 2.0 (OAuth değil — erişim token'ı vermez, sadece kimlik doğrular)

**Akış:**

```
1. Frontend → kullanıcıyı Steam login sayfasına yönlendirir
2. Kullanıcı Steam üzerinde onay verir
3. Steam → callback URL'e redirect (claimed_id içinde SteamID64)
4. Backend → Steam'e assertion doğrulama isteği gönderir
5. Doğrulama başarılı → SteamID64 çıkarılır
6. Backend → Sidecar üzerinden Steam Web API'den profil bilgilerini çeker (05 §3.2)
```

**Endpoint'ler:**

| Adım | URL | Method |
|------|-----|--------|
| Login yönlendirme | `https://steamcommunity.com/openid/login` | GET (redirect) |
| Assertion doğrulama | `https://steamcommunity.com/openid/login` | POST (backend → Steam) |

**OpenID Parametreleri (login yönlendirme):**

| Parametre | Değer |
|-----------|-------|
| `openid.ns` | `http://specs.openid.net/auth/2.0` |
| `openid.mode` | `checkid_setup` |
| `openid.return_to` | `https://getskinora.com/api/v1/auth/steam/callback` |
| `openid.realm` | `https://getskinora.com` |
| `openid.identity` | `http://specs.openid.net/auth/2.0/identifier_select` |
| `openid.claimed_id` | `http://specs.openid.net/auth/2.0/identifier_select` |

**Doğrulama sonrası elde edilen veri:**

| Veri | Kaynak | Örnek |
|------|--------|-------|
| SteamID64 | `claimed_id` URL'inden parse | `76561198012345678` |
| Profil bilgileri | Ayrı Web API çağrısı (§2.2) | Persona name, avatar, profil URL |

**Güvenlik kontrolleri:**

| Kontrol | Açıklama |
|---------|----------|
| Assertion doğrulama | Backend, her login'de Steam'e doğrulama isteği gönderir — client tarafından gelen `claimed_id` güvenilmez |
| Return URL kontrolü | `openid.return_to` sadece kendi domain'imizi kabul eder |
| Replay koruması | Nonce kontrolü — aynı assertion tekrar kullanılamaz |
| HTTPS zorunlu | Tüm OpenID iletişimi HTTPS üzerinden |

### 2.2 Steam Web API

**Base URL:** `https://api.steampowered.com/`

**Kimlik doğrulama:** API Key — tercih edilen yöntem `x-webapi-key` HTTP header'ı (log/proxy'lerde secret sızıntısını önler). Legacy fallback: query parameter `?key={API_KEY}`.

**API Key alma:** `https://steamcommunity.com/dev/apikey` — bir Steam hesabı ile kayıt

**Kullanılan endpoint'ler:**

| Endpoint | Amaç | Kullanım yeri |
|----------|-------|---------------|
| `ISteamUser/GetPlayerSummaries/v2` | Kullanıcı profil bilgileri (isim, avatar, profil URL, hesap görünürlüğü) | Login sonrası profil çekme, profil sayfası |
| `IEconService/GetTradeHoldDurations/v1` | Trade hold süresi — Mobile Authenticator aktifliğini doğrulama | **İki çağrı yeri:** (1) trade URL kaydı sonrası MA kontrolü, (2) alıcı kabulü — `POST /transactions/:id/accept` (07 §7.6 md.3) |

**GetPlayerSummaries örnek istek:**

```
GET https://api.steampowered.com/ISteamUser/GetPlayerSummaries/v2/?steamids={STEAMID64}
Header: x-webapi-key: {API_KEY}
```

**GetPlayerSummaries response'tan kullanılan field'lar:**

| Field | Kullanım | 06 eşlemesi |
|-------|----------|-------------|
| `steamid` | SteamID64 | User.SteamId |
| `personaname` | Steam görünen ismi | User.SteamDisplayName |
| `avatarfull` | Profil fotoğrafı URL | User.SteamAvatarUrl |

**Mobile Authenticator kontrolü:**

Steam Web API'de doğrudan "Mobile Authenticator aktif mi?" endpoint'i yoktur. Bunun yerine trade hold süresi kontrol edilir:

| Durum | Trade Hold Süresi | Anlam |
|-------|-------------------|-------|
| MA aktif | 0 gün | Kullanıcı Mobile Authenticator kullanıyor |
| MA aktif değil | 15 gün | Kullanıcı escrow'a düşer — platform bunu kabul etmez |

**Yaklaşım:** `GetTradeHoldDurations` çağrısı login sonrası **yapılmaz**. Sebep: bu endpoint arkadaş olmayan kullanıcılar için `trade_offer_access_token` parametresi gerektirir — bu token trade URL'den parse edilir, yani çağrı ancak elde bir trade URL varken mümkündür. Çağrının iki yeri vardır:

| # | Çağrı anı | Token kaynağı | Sonuç nereye yazılır | Başarısızlık davranışı |
|---|---|---|---|---|
| 1 | Kullanıcı **trade URL'ini kaydettiği anda** (§5.16a — U17) | Kaydedilen URL | `User.MobileAuthenticatorVerified` (06 §3.1) — kalıcı | Kayıt tamamlanır, `STEAM_API_UNAVAILABLE` yüzeye çıkar; kullanıcı işlem başlatamaz |
| 2 | **Alıcı kabulünde** (07 §7.6 md.3 — `POST /transactions/:id/accept`) | İsteğin gövdesindeki URL, profilden değil | **Hiçbir yere** — sonuç yalnız o isteğin kapısıdır | Fail-closed: kabul edilmez, 503 `STEAM_UNAVAILABLE` |

Hold süresi > 0 ise 1. çağrıda kullanıcıya "Mobile Authenticator aktif etmelisiniz" uyarısı gösterilir (03 §2.1), 2. çağrıda kabul 403 `MOBILE_AUTHENTICATOR_REQUIRED` ile reddedilir.

> **Neden 2. çağrı kalıcı bayrağı okumuyor (T119a):** `User.MobileAuthenticatorVerified` yalnız U17/A7 yollarında tazelenir. Alıcı bu yolların hiçbirini çalıştırmamış olabilir; ayrıca MA'sını kaydettikten sonra kapatan alıcıyı bayat bir bayrak yakalayamaz. 02 §9.1 kontrolü **kabul adımına** bağladığı için kabul anındaki tek doğru kanıt canlı probe'tur.

**GetTradeHoldDurations parametreleri:**

| Parametre | Kaynak | Açıklama |
|-----------|--------|----------|
| `key` | Platform API key | Steam Web API key |
| `steamid_target` | Kullanıcının SteamID64 | Kontrol edilecek kullanıcı |
| `trade_offer_access_token` | Trade URL'den parse | Arkadaş olmayan kullanıcılar için zorunlu |

### 2.2a Steam Takas Uygunluğu — limited account + 15 günlük bekleme

> **Bu bölüm §2.2'nin düzeltmesidir.** Yukarıdaki çıkarım — *"bekletme 0 saniye → MA aktif"* — doğrudur, ama **üçüncü adımı yanlıştır**: "demek ki bu hesap takas edebilir". `GetTradeHoldDurations` *"takas ne kadar bekletilir"* sorusuna cevap verir, *"bu hesap takas edebilir mi"* sorusuna değil.

**Takas edebilirlik üç bağımsız koşuldur ve platform bunları ayrı ayrı okur:**

| # | Koşul | Kaynak | Bu koşul sağlanmazsa |
|---|---|---|---|
| 1 | Hesap **limited değil** | Steam Community profil XML'i (aşağıda) | Hesap hiç takas edemez |
| 2 | Hesap **15 günü doldurmuş** | `GetPlayerSummaries.timecreated` → `User.SteamAccountCreatedAt` (06 §3.1) | Steam ilk 15 gün takasa izin vermez |
| 3 | Escrow bekletmesi **0** | `GetTradeHoldDurations` (§2.2) | Takas 15 gün Steam emanetinde bekler |

**Neden ayrı ayrı:** limited bir hesap ve 15 günü dolmamış bir hesap da `escrow_end_duration_seconds = 0` döndürür. 2026-09-02 canlı provası tam buna takıldı — alıcının parası zincirde onaylandıktan **sonra** item'ın teslim edilemeyeceği ortaya çıktı (`Docs/TEST_REPORTS/REHEARSAL_2026-09-02.md`, backlog 🔴 `Prova-LimitedAccountNeverChecked`).

**Uç (sidecar-steam):**

```
GET /api/account-limited/{steamId64}        → { limited, samples, source }
DELETE /api/account-limited/{steamId64}/cache → 204
```

Sidecar arkada **anonim** profil belgesini okur — Web API anahtarı ve trade token GEREKMEZ, bu yüzden kontrol satıcı kapısında da kullanılabilir:

```
GET https://steamcommunity.com/profiles/{steamId64}?xml=1
→ <isLimitedAccount>0</isLimitedAccount>   (0 = takas edebilir · 1 = limited)
```

**Bu uç §2.3'ün Community kotasını paylaşır** (§2.6: ~10 istek/dk, IP başına) — envanter okumalarıyla aynı kuyruğa girer.

**Arıza, cevap gibi görünür (2026-09-14 canlı ölçümü):**

| Deneme | Steam'in cevabı | Platform kararı |
|---|---|---|
| Geçerli profil | HTTP 200 + XML + alan | Okunur |
| **Olmayan SteamID64** | **HTTP 200 + HTML hata sayfası** | Fail-closed |
| **Bozuk id** | **HTTP 200 + `<error>` XML'i** | Fail-closed |
| Bayat cevap | HTTP 200 + alan, ama değer eski | Aşağıdaki teyit kuralı |

`response.ok` bu uçta geçerlilik testi **değildir**. Tek geçerlilik testi `<isLimitedAccount>` alanının kendisidir; alan yoksa sonuç okunamamış sayılır ve kapı **kapanır** (503 `STEAM_PROFILE_UNREADABLE`, Steam 429 verdiyse `STEAM_RATE_LIMITED` (T185, §11.3) → ikisi de backend'de `STEAM_UNAVAILABLE`). Alanın yokluğunu "limited değil" saymak kapıyı doğduğu gün fail-open yapardı.

**Asimetrik teyit.** Profil XML'i arada bayat cevap döndürüyor ve ölçülmüş yalan yönü **tek taraflı**: 2026-09-02'de iki kez "limit kalktı" (`0`) dedi, ardışık örnekleme ikisini de yalanladı; ters yönde hiç gözlenmedi. Bu yüzden:

- `1` okundu → **tek okuma bağlayıcıdır**, anında blok.
- `0` okundu → varsayılan **3 ardışık örnek** (aralarında 3 sn) aynı sonucu vermeden kabul edilmez.
- Cevap okunamadı → blok, hiçbir şey saklanmaz.

> Örnek sayısı `DEPLOY_RUNBOOK §G.5`'in insan prosedüründeki **5**'in altındadır ve bu bilinçlidir: runbook'taki kural tek seferlik çalışır, buradaki her soğuk kullanıcı için kotadan örnek sayısı kadar görev harcar. Değer `STEAM_LIMITED_ACCOUNT_SAMPLES` ile rebuild olmadan yükseltilebilir.

**Önbellek — yalnız "temiz" sonuç saklanır (24 saat, `REDIS_URL` ile kalıcı).** Kısıtlı sonuç ve arıza **saklanmaz**: 5 USD'yi harcayıp kısıtı kaldıran kullanıcı anında geçebilmeli, ve dakikalık bir kesinti bir güne yayılmamalı. Kabul edilen bedel: temiz okunduktan sonra 24 saat içinde kısıtlanan bir hesap bir kapıdan daha geçebilir; kaçış yolu yukarıdaki `DELETE .../cache` ucudur.

**Pazar yeri açıkken elle silme iki yerde yapılır (T186).** `DELETE .../cache` yalnız Steam servisinin kaydını siler. Backend, pazar yerinin kendi üç örneğinden çıkan "temiz" sonucunu Redis'te ayrıca 24 saate kadar tutar; o durdukça satın alma ve satıcı onayı hesabı yeniden sormaz. Kısıtlandığından şüphelenilen hesapta backend'in kullandığı Redis'te şu iki anahtar da silinir: `skinora:market:trade-result:{UserId}` (sonuç) ve `skinora:market:trade-samples:{UserId}` (yarım kalmış denetimin örnekleri, en çok 10 dakika). `{UserId}` SteamID değil, platformun kullanıcı kimliğidir (06 §9.7). Sıra: önce servisin kaydı, sonra backend'inki.

**Kapılar ve hata kodları (07 §7.2/§7.6/§7.6a):**

| Kapı | Kim kontrol edilir | Limited | 15 gün dolmamış | Okunamadı |
|---|---|---|---|---|
| `GET /transactions/eligibility` + `POST /transactions` | Satıcı | `STEAM_ACCOUNT_LIMITED` (403) | `STEAM_ACCOUNT_TOO_NEW` (403) | `STEAM_UNAVAILABLE` (503) |
| `POST /transactions/:id/accept` | Alıcı | `STEAM_ACCOUNT_LIMITED` (403) | `STEAM_ACCOUNT_TOO_NEW` (403) | `STEAM_UNAVAILABLE` (503) |
| `POST /transactions/:id/confirm-ready` | **Alıcı**, satıcıya raporlanır | `BUYER_STEAM_ACCOUNT_LIMITED` (403) | `BUYER_STEAM_ACCOUNT_TOO_NEW` (403) | `STEAM_UNAVAILABLE` (503) |

"Okunamadı" ayrı bir koddur ve bilerek geçicidir: bilgi yokluğu ile olumsuz bulgu aynı koda çöktürülmez (06 §3.5 ailesi).

**Kalan gün sayısı yalnız satıcı kapısında taşınır.** `GET /transactions/eligibility`, `STEAM_ACCOUNT_TOO_NEW` sebebinin yanında `steamAccountRemainingDays` alanını da döndürür (07 §7.3) ve arayüz bunu banner'da gösterir (04 §7.2). Diğer iki sebepte alan **hiç yazılmaz**. Alıcı kapılarında sayı ayrı bir alanla taşınmaz: oradaki sunucu mesajı zaten sayıyı içerir, istemci ise metni **hata koduna** göre seçer, dolayısıyla sayıyı ek bir alanla taşımak hata zarfının sözleşmesini (07 §2.4 `details` yalnız doğrulama hataları içindir) değiştirmeyi gerektirirdi.

**Satıcı kapısı, daha ucuz bir kural zaten reddetmiş olsa bile Steam'e sorar.** Ucun sözleşmesi **eksiksiz sebep listesidir**: iki engeli olan satıcı ikisini birden görür, birini çözüp diğerine çarpmaz. Kota da bundan kazanmazdı — sorgu temiz sonucu 24 saat önbelleğe alır, kısıtlı sonucu hiç almaz; yani kotayı harcayan hesaplar, sıralama değişse de harcamaya devam ederdi. (Alıcı kabul kapısı bunun tersini yapar ve orada erken çıkış testle pinlidir: o uç tek bir karar döndürür, liste değil.)

**Timeout kusuru.** Teslimat ya da hazırlık onayı süresi, karşı tarafın Steam hesabı yüzünden dolduysa kusur o tarafa yazılmaz — `Transaction.TimeoutBlockedByCounterpartyAt` (06 §3.5) damgalanır ve hem itibar hesabı hem iptal cooldown'u o satırı atlar. Damga yalnız **olumlu bulguda** yazılır; okunamayan bir cevap kusuru temizlemez, yoksa herhangi bir Steam kesintisi gerçek teslim etmemeyi de silerdi.

**Sağlık izleme.** Sidecar'ın `/health` ucu Web API'yi yokluyordu; bu kontrol Community host'una bağlı olduğu için ikinci bir kontrol eklendi (`steam-community`). Ek istek harcamaz — zaten yapılan çağrıların sonuçlarını sayar, üst üste 3 başarısızlıkta arıza bildirir ve 5 dakika sessizlikten sonra sağlıklıya döner. Bu olmadan community-only bir kesintide kapılar reddederken timeout'lar donmazdı (02 §3.3).

### 2.3 Steam Envanter Okuma

> **Deneme yayını taklidi (T172d, yalnız deneme yayını — mainnet'te asla).** Deneme yayınında Steam servisinin yerine isteğe bağlı bir taklit (`sidecar-fake`, giriş noktası `trialSteam`; DEPLOY_RUNBOOK §K.9) konabilir. Bu bölümdeki ve §2.2/§2.2a'daki sözleşmeyi aynen cevaplar (envanter + `?refresh` doğrulaması, önbellek silme, trade-hold — `accessToken` zorunlu, 503 kolu —, limited — 503 kolu —, `NO_INVENTORY` 404 gerçek servisin örnek gövdesiyle birebir, `contracts.test.ts`) ve her cevaba `X-Skinora-Steam-Simulated: 1` başlığını koyar. Backend bu başlıklı cevabı yalnız `SteamSidecar:AllowSimulated=true` iken okur; kapalıyken cevap **Unavailable** sayılır ve `STEAM_SIMULATED_ANSWER_REFUSED` kritik logu yazılır — taklit gerçek servisin adresine bağlansa bile teslimat/mutabakat kararı taklit cevaba dayanmaz. Ayar açıkken TRON (ve açıksa Ethereum) USDT sözleşmesi boş ya da mainnet, ya da USDC sözleşmesi dolu ve mainnet ise backend açılmaz (`STEAM_SIMULATION_ON_MAINNET`); boş USDC iki ağda da bilinçli olarak kabul edilir (DEPLOY_RUNBOOK §K.9 notu). Taklit eşya adları `[TAKLİT] ` önekiyle gelir (`Transactions.ItemName`).

**Endpoint:** `https://steamcommunity.com/inventory/{steamId}/730/2`

| Parametre | Değer | Açıklama |
|-----------|-------|----------|
| `{steamId}` | Kullanıcının SteamID64 | Hedef envanter |
| `730` | CS2 App ID | CS2 oyunu |
| `2` | Context ID | CS2 item context |
| `l` | `english` | Dil (item açıklamaları) |
| `count` | `5000` | Sayfa başına item (max 5000) |

> **Önemli:** Bu endpoint resmi Steam Web API'nin parçası değildir — Steam Community endpoint'idir. Rate limiting daha agresiftir ve belgelenmemiştir. Envanter verisi node.js sidecar üzerinden `steamcommunity` kütüphanesi ile çekilir.

**Pagination (5000+ item envanterler için):**

| Parametre | Açıklama |
|-----------|----------|
| `start_assetid` | Bir önceki response'taki `last_assetid` değeri — sonraki sayfaya geçiş |
| `more_items` | Response'ta `1` ise daha fazla item var — `last_assetid` ile devam et |
| `last_assetid` | Sonraki sayfa isteğinde `start_assetid` olarak kullanılacak değer |

> **Not:** Sidecar, `more_items=1` olduğu sürece pagination döngüsünü sürdürür. Tüm sayfalar birleştirildikten sonra cache'e yazılır.

**Response modeli (assets + descriptions merge):**

Steam envanter response'u iki ayrı koleksiyon içerir:
- `assets[]` — her item'ın `assetid`, `classid`, `instanceid`, `amount` bilgilerini taşır
- `descriptions[]` — her `classid + instanceid` çifti için item metadata'sını (isim, ikon, tradable vb.) taşır

Item bilgileri, `assets[].classid + instanceid` ile `descriptions[].classid + instanceid` eşleştirilerek (join) elde edilir. Aynı classid+instanceid birden fazla asset'e karşılık gelebilir (örn: aynı skin'den birden fazla).

**Merge sonrası kullanılan veri:**

| Veri | Kaynak koleksiyon | 06 eşlemesi |
|------|-------------------|-------------|
| `assetid` | `assets[]` | Transaction.ItemAssetId |
| `classid` + `instanceid` | `assets[]` (merge key) | Transaction.ItemClassId, Transaction.ItemInstanceId |
| `market_hash_name` | `descriptions[]` | Transaction.ItemName |
| `icon_url` | `descriptions[]` | Transaction.ItemIconUrl |
| `tradable` | `descriptions[]` (0/1) | İşlem başlatma kontrolü (03 §2.2 adım 8) |

**Envanter cache stratejisi:**

| Konu | Karar |
|------|-------|
| Cache süresi | 2 dakika — envanter sık değişebilir |
| Cache yeri | Redis (05 §2.5) |
| Invalidation | İşlem başlatma sonrası cache temizlenir |
| **Cache bypass (v3.0)** | Teslimat doğrulaması ve satıcı hazırlık onayı okumaları cache'i **atlar** (`refresh` parametresi). Bayat veri iki yönde de zarar verir: teslim edilmiş bir item'ı görmemek haksız iade, satılmış bir item'ı hâlâ görmek ise alıcının bayat ilana ödeme yapması demektir |
| Herkese açık envanter | Kullanıcının Steam profili public değilse envanter okunamaz |

**Envanter görünürlüğü — üç değerli sonuç (v3.0):**

Teslimat doğrulaması için "envanter okunamadı" ile "envanter okundu ve item yok" arasındaki fark **kritiktir**: ilki bilgi yokluğu, ikincisi kanıttır. Bu nedenle okuma sonucu üç durumdan biri olarak döner:

| Sonuç | Anlamı | Teslimat doğrulamasındaki etkisi |
|-------|--------|----------------------------------|
| `Public` | Envanter okundu | Kanıt üretilebilir — sayı farkı hesaplanır |
| `Private` | Profil/envanter gizli | Kanıt yolu kapalı; yalnız alıcı onayı geçerli, kullanıcı uyarılır |
| `Unavailable` | Steam erişilemedi / hata | Karar verilmez, tekrar denenir. **Asla "teslim edilmedi" olarak yorumlanmaz** |

> **Steam'in 401'i — hesabın CS2 envanteri hiç yok (P2P-InventoryUnauthorizedMapping, ölçüm 2026-10-02).** Anonim envanter ucu dört statü döndürür: 200 (okundu), 403 + `null` (gizli), 401 + `null`, 429 (hız sınırı). 401 envanterin **var olmadığını** söyler ve gizlilikten önce gelir: envanteri gizli bir hesap, envanteri olan bir oyunda (TF2, `440/2`) 403, hiç olmayan bir oyunda (Dota 2, `570/2`) 401 döndürdü; CS2 envanteri boş ama var olan bir hesap 200 + `total_inventory_count: 0` döndürdü; Community profili kurulmamış üç hesap `730/2`'de 401, `753/6`'da 403 verdi (kurulmamış profil gizlidir; CS2 envanterleri yoktur). Sidecar bu cevabı ayrı raporlar (`NO_INVENTORY`, HTTP 404 — 422 backend'de zaten "gizli" demektir); satıcıya bakan üç uç onu 422 `INVENTORY_NOT_FOUND` olarak gösterir (07 §6.1). **Teslimat kanıtı tarafında `Unavailable` gibi işlenir:** alıcının 401'i sıfır başlangıç sayımı yazdırmaz (proje sahibi kararı 2026-10-02: yalnız mesaj). Ham ölçüm: [`INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md`](INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md) §2.

> Bu ayrım yapılmazsa, Steam kesintisi sırasında teslim edilmiş bir işlem "item gelmemiş" sayılıp haksız yere iade edilebilir.

**Teslimat doğrulamasında kullanılan alanlar (v3.0):**

| Veri | Kullanım |
|------|----------|
| `assetid` | **Yalnız satıcı tarafında** — `ItemAssetId` hâlâ envanterde mi? Trade sonrası Steam yeni ID atadığı için alıcı tarafında kullanılamaz; sertifikadaki `itemid`'nin okunan `assetid`'ye eşitliği ise iz güvenliğinin parçasıdır (§2.3.1) |
| `asset_properties` `propertyid 6` (sertifika) | **T172g — karar girdisi:** eşya izi (§2.3.1). Satıcı okumasında ilan/hazır-onay izi; alıcı tarafında teklif listesi okumasında (§2.4.1) aynı iz aranır. Hem açık envanter (bağlam 2) hem teklif listesi (bağlam 2 ve 16) aynı alanı taşır |
| `classid` + `instanceid` | **Alıcı tarafında — eski sayım yolu** — referans anlık görüntüye göre sayı farkı (02 §9.2); takas korumasında (7 gün) alıcının açık envanterinde görünmediği için sonuç üretmez, yalnız izsiz eski işlemlerde ve `WRONG_ITEM` denetiminde kalır |
| `tradable` | İşlem oluşturma ve hazırlık onayı kapısı; trade-protected item'lar da burada elenir |

#### 2.3.1 Item Certificate — eşya izi artık karar girdisi (T172g)

**Neden.** Takas her seferinde `assetid`'i değiştirir ve kalıcı bir kimlik yoktur (`original_id` Valve'ce 2017'de kapatıldı; `IEconItems_730/GetPlayerItems` 410 döndürür). Steam'in takas koruması alıcının açık envanterinde item'ı 7 gün göstermediği için sınıf sayımı da yoktur (§2.4.1). Geriye item'ın **üretilmiş görünümü** kalır — tanım, boya, tam aşınma float'ı ve desen tohumu, varsa çıkartma ve anahtarlıklar (üçüncü taraf float veritabanlarının izlediği aynı demet). Bu görünüm envanter cevabının `asset_properties` alanındaki `propertyid 6` ("Item Certificate") değerinde taşınır. T122'de bu alanlar "karar girdisi değildi" (kapsam dışı: `WRONG_ITEM`, 02 §9.2); **T172g'den itibaren karar girdisidir** (teslim kanıtı ve mutabakat — 02 §9.2, §4.5.1).

**Çözüm** (`Skinora.Shared.Steam.ItemCertificateDecoder`, saf fonksiyon; sidecar ham değeri olduğu gibi taşır — `assetProperties` değişmedi, çözüm backend'dedir):

1. Değer hex dizisidir (≤ 2048 karakter, çift uzunluk). Bayt 0 **XOR anahtarıdır**; her bayt bu anahtarla XOR'lanınca düz tampon çıkar (düz tamponun 0. baytı 0'dır).
2. Düz bayt `1 … n-5` bir `CEconItemPreviewDataBlock` protobuf'udur; **son 4 bayt sağlamadır**.
3. Kullanılan alanlar: `2` itemid, `3` defindex, `4` paintindex, `7` paintwear (**uint32 varint = float32 bit deseni**), `8` paintseed, `12` çıkartmalar, `20` anahtarlıklar (`11` customname okunur ama ize **girmez**). Bilinen bir alan beklenmeyen tel türünde gelirse yapısal bozukluktur (atlanmaz).

**İz** (`ItemTrace`, anahtar `v1:d{defindex}:p{paintindex}:w{paintwear bitleri, hex}:s{paintseed}` + sıralı `:st[…]` ve `:kc[…]`): `itemid` (her takasta değişir), `inventory` alanı (aynı eşyanın iki okumasında farklı çıktı), accountid, killeater sayacı (oyunda artar; korumadaki eşya oyunda kullanılabilir) ve **isim etiketi** (sahip kararı K8: koruma bittikten sonra uygulanan etiket ikinci görüşü bozmasın; ham sertifika denetim için `Transaction.ItemCertificate`'ta saklanır) izin **dışındadır**. Aşınma **bit düzeyinde** karşılaştırılır; Steam'in yanına yazdığı `float_value` metni altı haneye yuvarlandığı için hiç okunmaz. Ölçüm (2026-12-08): bir Tec-9'un üç sertifikası iki takas boyunca aynı ize çözüldü (defindex 30, paintindex 2, paintwear `0x3e0e0211`, paintseed 666), `itemid` her seferinde farklıydı (18514036356, 53879295069, 54796879915).

**Sağlama baytı denetlenmez — gerekçe.** Formülü belgelenmemiştir; topluluğun yayımladığı aday (düz tamponun crc32'si ile protobuf uzunluğunun karışımı) kayıtlı gerçek sertifikalarda on iki bayt sırası/girdi varyantının hiçbirinde tutmadı. Gerçek sertifikaların hepsini reddeden bir denetim hiç denetim olmamasından kötüdür. Güvenlik bunun yerine üç şeye dayanır: protobuf'un **tam** ayrışması (kalan bayt, kesik alan ya da yanlış tel türü yok) ve `itemid` taşıması, izin `paintwear` ve `paintseed` alanlarının varlığı (`defindex` / `paintindex` yoksa iz anahtarında `-` yazılır; ikisi tek başına izi bozmaz), ve **çözülen `itemid`'nin sertifikanın okunduğu `assetid`'ye eşit olması** (başka bir asset'i adlandıran sertifika bu eşya için kanıt değildir). Bunlardan biri tutmazsa iz geçersizdir.

**Sonuçlar** (`ItemTraceStatus`): `Traced` (iz kuruldu); `Untraceable` (sertifika yok ya da paintwear/paintseed eksik — kasa, çıkartma, ajan gibi; iz anahtarı 1024 karakteri aşarsa da); `Invalid` (sertifika ayrışmıyor ya da başka bir asset'in itemid'sini taşıyor). **İlan ve hazır-onayında yalnız `Traced` kabul edilir** (`ITEM_NOT_TRACEABLE`, 07 §7.2); hazır-onayında okuma sertifikasız/güvenilmezse bu bir kanıt değil bir okunamama sayılır (`STEAM_UNAVAILABLE`, tekrar denenir). İlan okuması önbellekten gelebilir; hazır-onay okuması önbelleği atlar (§2.3 cache bypass), iz bu taze okumada yeniden çıkarılır ve ilandakiyle eşit olmalıdır.

**Neden iz yetmeyebilir (bilinen sınır).** İz tekil kimlik değildir: aynı üretilmiş görünüme sahip iki eşya (kopya/dupe) aynı alıcıda bulunabilir. Bir okumada izle eşleşen birden çok asset **hiçbir zaman** otomatik karara dönüşmez (teslimde "bilinmiyor", mutabakatta ilk görülüşünden ≥ 10 dk sonra hâlâ görülüyorsa `SETTLEMENT_TRACE_AMBIGUOUS` — admin). İstisna: **aynı assetid** bir okumanın hem bağlam 16 hem bağlam 2 cevabında görünürse bu tek eşyadır (okuma 16'yı sonra 2'yi ister; koruma ikisinin arasında bittiyse eşya iki cevapta da görünür) ve bağlam 2 sayılır (`PartnerTraceReadResult.Read`). Alıcıda aynı iz hazır-onay anında zaten varsa otomatik yol o işlemde kapanır (`BuyerTraceAlreadyHeldAt`). Aralıklı görünen bir ikiz ya da Steam'in aralıklı boş cevabı anormal ve temiz okumaları dönüşümlü getirebilir; o zaman ne iki görüş ne anomali teyidi tamamlanır. Bunun için mutabakatın bekleme tavanı vardır: `PayoutEligibleAt` + `settlement.protection_overdue_hours` (48 sa) geçip hâlâ doğrulanmamış her bekleme admin'e bir kez düşer (`SETTLEMENT_PROTECTION_OVERDUE`; 05 §4.4a "Bekleme tavanı").

### 2.4 Trade Offer Yönetimi

**Bu entegrasyon kaldırılmıştır (v3.0, P2P geçişi).**

Platform trade offer oluşturmaz, göndermez, onaylamaz ve takip etmez. Trade doğrudan satıcı ile alıcı arasında, Steam'in kendi arayüzü üzerinden gerçekleşir (02 §2.1). Platformun rolü, satıcıya alıcının trade URL'ini içeren hazır bir bağlantı sunmakla sınırlıdır:

```
https://steamcommunity.com/tradeoffer/new/?partner=<partner>&token=<token>
```

Bu bağlantı `Transaction.BuyerTradeUrl` alanından üretilir (06 §3.5); item seçimi Steam arayüzünde satıcı tarafından yapılır — ön-doldurulamaz.

**Kaldırılan bağımlılıklar:** `steam-tradeoffer-manager`, `steamcommunity` (oturum/çerez yönetimi), `steam-totp` (2FA ve mobil trade onayı), bot hesabı kimlik bilgileri, `trade_offer.*` webhook sözleşmesi ve `TradeOfferDirection` sözlüğü.

> **Doğrulama nasıl yapılır:** Platform trade'in tarafı olmadığı için Steam'den "offer kabul edildi" bildirimi alamaz ve `getExchangeDetails` ile yeni asset ID'yi çözemez. Teslimat, satıcı tarafında **public envanter** okunarak, alıcı tarafında **eşya izinin alıcının teklif listesinde** (bağlam 16 ya da 2, §2.4.1) belirmesiyle doğrulanır: satıcının `ItemAssetId`'si düştü mü ve izi alıcıda tabanda olmadığı hâlde göründü mü (T172g; eski yol: alıcıda beklenen item sınıfının sayısı arttı mı) (02 §9.2, 06 §2.24). Ayrıntılar §2.3, §2.3.1.

**Trade offer durumları:** Kaldırıldı (v3.0). Steam'in offer durum kodlarının (`Active`, `Accepted`, `Countered`, `Declined`, `Expired`, `Canceled`, `InvalidItems`, `CreatedNeedsConfirmation`) platformda bir karşılığı yoktur — offer'ı platform göndermediği için durum kodunu görebileceği bir kanal da yoktur; kod yalnız trade'in taraflarına görünür. Counter offer, red ve süre dolması artık taraflar arasında geçer, platform yalnız **sonucu** gözlemler: item el değiştirdi mi (§2.3, 02 §9.2). Aynı ifade 03 §2.3/5'te de yazılıdır.

**Polling stratejisi:** Kaldırıldı (v3.0). Takip edilecek bir offer olmadığı için poll döngüsü de yoktur; `steam-tradeoffer-manager` bağımlılığı T133'te kaldırıldı (§2.5). Teslimatın ilerlemesi envanter okumasıyla anlaşılır (§2.3).

**Mobile confirmation:** Kaldırıldı (v3.0). Trade'i platform göndermediği için onaylayacağı bir offer da yoktur; mobil onayı kendi trade'i için **satıcı** kendi telefonundan yapar. `steam-totp` bağımlılığı ve `identity_secret` gereksinimi ortadan kalkmıştır.

#### 2.4.1 Teklif listesi okuması — teklif okunur, asla gönderilmez (T172g)

**Neden.** Takasla gelen item alıcının envanterinde takas koruması süresince bağlam **16**'da durur; anonim envanter ucu (§2.3, bağlam 2) onu göstermez. Item'ı gören uç, teklif ekranının "karşı tarafın envanteri" ucudur ve oturum ister. Platform bu yüzden takasla ilgisiz **kendi Steam hesabıyla** oturum açar ve alıcının teklif listesini okur. Teklif **oluşturulmaz, gönderilmez, iptal edilmez**; oturumla yazma yapılamadığı testle gösterilir (aşağıda).

**Steam isteği (ölçüm, 2026-12-08, `b32_partnerinventory_B_to_A` ve `b32_unrelated_account_C`):** oturum çerezleriyle (`sessionid`, `steamLoginSecure`), yalnız `GET`:

```
https://steamcommunity.com/tradeoffer/new/partnerinventory/?sessionid=<sid>&partner=<SteamID64>&appid=730&contextid=<16|2>&token=<takas belirteci>
```

- Bağlamlar 16 sonra 2 okunur. Bağlam 16'da `rgInventory` / `rgDescriptions` boş, `rgAssetProperties` dolu geldi; item **sertifikadan** ("Item Certificate", özellik 6) çıkan izle tanınır (§2.3).
- Takasla ilgisiz, yeni, ücretsiz, Steam Guard'sız bir hesap (C) aynı item'ın sertifikasını okudu; teklif **sayfası** Steam Guard istedi, bu uç istemedi. Sayfa ön yüklemesi gerekmedi; takas belirteci parametresiz de okundu ama gönderilir (ölçülen biçim bu; gerekip gerekmediği eşyalı, hiç ziyaret edilmemiş bir hesapla **doğrulanmadı**).
- **`Referer` zorunlu (T172h, ölçüm 2026-12-09, `t172g_service_first_read_2026-12-09.md`):** her istek teklif sayfasını `Referer` olarak taşır: `https://steamcommunity.com/tradeoffer/new/?partner=<alıcının 32 bit hesap no>&token=<takas belirteci>` (32 bit = SteamID64 − 76561197960265728). Servisin kendi çerez seçimi ve HTTP istemcisiyle: `Referer`'sız istek → **401** `{"success":false,"error":"missing required parameter"}`; aynı istek bu `Referer`'la → 200 ve Tec-9'un sertifikası. 2026-12-08 ölçümleri tarayıcıda teklif sayfasından yapıldığı için `Referer` vardı; "gerekmedi" sonucu o yüzden yanlıştı. Sayfa yine **yüklenmez** (izin listesinde değil); yalnız adresi `Referer` olarak gönderilir. `Referer`'ı `PlatformHttpClient` gönderdiği URL'nin `partner` ve `token`'ından kurar (sorguyla ayrışamaz, her sayfa ve her tekrar taşır, çağıran başka bir sayfa adı veremez); kuramazsa (partner bireysel hesap aralığında değil, belirteç yok ya da bozuk) istek gönderilmeden programlama hatası olarak reddedilir. Sidecar ucu bireysel aralık dışındaki SteamID64'ü 400 ile geri çevirir.
- **401 neden yine "oturumsuz" sayılır:** Steam oturumsuz isteğe de `Referer`'sız isteğe de aynı 401'i veriyor (ölçüm 2026-12-09) — cevap ikisini ayırmaz. `Referer` her istekte gönderildiği (gönderilemeyen istek hiç çıkmadığı) için "eksik `Referer`" nedeni kodda dışlanır ve 401 oturum kaybı okunur (§2.7; `PartnerInventoryFetcher.isSessionless`). **Bayat ya da yanlış takas belirteci 401 üretmez** (ölçüm 2026-12-09, `t172h_stale_token_read_2026-12-09.md`): eşleşmeyen 8 karakterlik belirteç hem sorguda hem `Referer`'da gönderildi, Steam 200 ve gerçek belirteçle aynı cevabı (aynı assetid, sertifika) verdi; uç belirtecin değerini denetlemiyor. Yani tek bir alıcının bayat bağlantısı platformun çerez takımını "reddedildi" saydıramaz. **Ölçülmedi:** başka ortak hesaplar (yalnız platform C → A), Steam'in davranışının ileride değişmesi; belirtecin hiç olmaması ölçülmez çünkü öyle istek ağa çıkmaz (`Referer` kurulamaz).
- Oturum: `steam-session` `WebBrowser` yenileme belirteci → `getWebCookies()`; parola ve mobil doğrulayıcı sırrı saklanmaz (05 §3.2, §3.5; DEPLOY_RUNBOOK §Q).

**Sidecar ucu** (`internalKeyAuth` arkasında, önbelleksiz): `GET /api/partner-inventory/:steamId?token=<takas belirteci>`. `steamId` SteamID64; `token` `^[A-Za-z0-9_-]{1,20}$` (backend `TradeUrlParser` kuralı). Bozuk ya da eksik → 400 (değer cevaba yazılmaz). Gövde camelCase; backend `result` alanını ve HTTP kodunu **birlikte** okur:

| HTTP | `result` | `code` | Anlam |
|---|---|---|---|
| 200 | `READ` | — | `contexts` **her zaman** iki eleman, `contextId` 16 ve 2 bu sırayla; her birinde `assets: [{ assetId, assetProperties: [{ propertyId, name, intValue, floatValue, stringValue }] }]` (alan adları `/api/inventory` öğesiyle aynı). `assets` = `rgInventory` anahtarları ∪ `rgAssetProperties` anahtarları. Sayfalı cevapta `more_start` ile devam, en çok 10 sayfa |
| 422 | `INVALID_LINK` | `TRADE_LINK_INVALID` | Yalnız ölçülmüş biçim: cevap metninde "Trade Offers can only be sent to friends" geçer |
| 503 | `UNREADABLE` | `STEAM_UNAVAILABLE` · `RATE_LIMITED` · `PLATFORM_SESSION_DOWN` · `PLATFORM_SESSION_NOT_CONFIGURED` | Başka her şey — ayrıntı §2.7 |

Bağlamlardan biri okunamazsa bütün cevap `UNREADABLE`'dır (yarım `READ` yok). Tanınmayan `rgAssetProperties` biçimi tahminle okunmaz, `UNREADABLE` olur. Başarılı bir JSON sayfası (`success: true`) önce kabul edilir; böylece item ad etiketine yazılmış "Trade Offers can only be sent to friends" metni sonucu `INVALID_LINK`'e çeviremez. Takas belirteci, `Referer` ve çerezler hiçbir log satırına, metrik etiketine, hata gövdesine girmez (gelen isteğin log satırında `token=***`; T172h testi gerçek istemciyle her sonuç türünde gösterir).

**Teklif gönderme yolunun olmadığının testi** (`sidecar-steam/src/platform/`):
1. Oturumlu HTTP istemcisi (`PlatformHttpClient`) dondurulmuş bir izin listesiyle sarılıdır: yalnız `GET https://steamcommunity.com/tradeoffer/new/partnerinventory/`. Başka yöntem, köken ya da yol (ör. `POST …/tradeoffer/new/send`, `POST …/tradeoffer/<id>/cancel`, teklif sayfasının kendisi `GET …/tradeoffer/new/`) ağa çıkmadan programlama hatası fırlatır. T172h'nin `Referer`'ı bu listeyi genişletmez: sayfa adı yalnız başlıkta gider.
2. Statik test: kaynak kodda teklif gönderme ucu, `TradeOfferManager`, `steam-tradeoffer-manager`, `steam-totp`, `setCookies(` geçmez; `package.json`'da bu paketler yok; `steamcommunity` örneği oturumsuz kurulur. Oturum çerezi yalnız `PlatformHttpClient`'ta isteğe eklenir.

`steam-session`'ın kendi giriş/yenileme çağrıları (Steam'in kimlik doğrulama API'si) bu istemciden geçmez; kütüphanenin işidir ve teklif uçlarına dokunmaz.

### 2.5 Kütüphaneler ve Versiyonlama

| Kütüphane | Amaç | Minimum Versiyon |
|-----------|-------|-----------------|
| `steamcommunity` | **Yalnız anonim envanter okuma** — oturum/login/confirmation kullanılmaz | ^3.x |

> **v3.0 — üç kütüphane kaldırıldı (T133).** `steam-tradeoffer-manager`, `steam-totp` ve `steam-user` sidecar'ın `package.json`'ından düştü; üçü de yalnız bot oturumu ve trade offer gönderimi için vardı (§2.4). `steamcommunity` kaldı ama **rolü daraldı**: sidecar hiç login olmaz, anonim `SteamCommunity` örneğiyle public envanter okur — teslimat doğrulamasının tek aracı (§2.3, 02 §9.2). Trade-hold probu (§2.2) kütüphane değil, doğrudan Web API çağrısıdır.

**Versiyon sabitleme politikası:**

| Kural | Gerekçe |
|-------|---------|
| `package-lock.json` commit edilir | Deterministic build |
| Major versiyon yükseltmeleri manuel | Breaking change riski — Steam kütüphaneleri community-maintained |
| Güvenlik yaması | Otomatik (dependabot veya benzeri) |

### 2.5a Steam istek başlıkları — `Accept-Language: en-US` (T172q, ⚠ PARA)

Steam servisinin Steam'e giden **her** isteği açık `Accept-Language: en-US` taşır. Başlığın tek kaynağı `sidecar-steam/src/steamRequestHeaders.ts`'tir (`withSteamRequestHeaders` — `fetch` çağrıları; `createSteamHttpsAgent` — `steam-session` istekleri); çağıranın verdiği `Accept-Language` (büyük/küçük harf fark etmeksizin) bununla değiştirilir, öteki başlıklar olduğu gibi geçer.

**Neden (yönetici ölçümü, deneme VPS'i, 2026-12-18 21:53–22:14Z, servis konteyneri, aynı dış IP):** envanter ucu (§2.3, `?l=english&count=1000`) servisin kendi başlıklarıyla (Node `fetch`) 9/9 **429** (gövde `null`); yalnız `Accept-Language: en-US` eklenince 2/2 **200**; yalnız tarayıcı `User-Agent`'ı eklenince 0/2; aynı URL curl (host) ve wget (konteyner) ile her denemede 200. Aynı pencerede profil XML'i (§2.2a) 5/5 429 (HTML) ve teklif listesi (§2.4.1) `RATE_LIMITED`. Node `fetch` (undici) başlık verilmezse `accept-language: *` gönderir (yerel sunucuda ölçüldü — `steamRequestHeaders.test.ts`). Deneme yayını 2026-12-13'e kadar ev IP'sindeydi; bu istekler sunucu IP'sinde daha önce ölçülmemişti. Ayrıntı `INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md` §10. Değer ölçülmüş değerdir; sunucu IP'sinden yeni ölçüm olmadan değiştirilmez.

| İstek yeri | Uç | Bugün giden başlıklar (T172q'dan sonra) |
|---|---|---|
| `HttpInventoryFetcher` (§2.3) | `GET steamcommunity.com/inventory/{id}/730/2` | `Referer` (profil envanter sayfası), `Accept`, `Accept-Language` — her sayfa ve her yeniden denemede |
| `LimitedAccountService` (§2.2a) | `GET steamcommunity.com/profiles/{id}?xml=1` | yalnız `Accept-Language` (anahtar, çerez yok) — her örnekte |
| `PlatformHttpClient` ← `PartnerInventoryFetcher` (§2.4.1) | `GET steamcommunity.com/tradeoffer/new/partnerinventory/` | `Accept`, `Cookie`, `Referer` (teklif sayfası, T172h), `Accept-Language` — her bağlam, sayfa ve tekrarda |
| `PlatformHttpClient` ← `MarketReadAccount` (§11.2, T187; yalnız ikinci hesap kuruluysa) | `GET steamcommunity.com/inventory/{id}/730/2` | `Accept`, `Cookie`, `Referer` (profil envanter sayfası), `Accept-Language` — her sayfa ve yinelemede |
| `TradeHoldService` (§2.2) | `GET api.steampowered.com/IEconService/GetTradeHoldDurations/v1/` | `x-webapi-key`, `Accept-Language` |
| `/health` probu (`HealthController`) | `GET api.steampowered.com/ISteamWebAPIUtil/GetServerInfo/v1/` | `Accept-Language` |
| `steam-session` — platform oturumunun çerez yenilemesi (`PlatformSession`) ve sahibin giriş aracı (`tools/platformLogin.ts`) | `login.steampowered.com/jwt/finalizelogin`, çerez aktarımları, `api.steampowered.com/IAuthenticationService/*` | kütüphanenin kendi başlıkları + `Accept-Language` (kütüphanenin başlık seçeneği yok; `LoginSession`'ın `agent` seçeneğine başlığı ekleyen agent verilir) |
| **Backend**, pazar yerinin fiyat istemcisi (§11.9, T188; `PricingRegistration`) | `GET steamcommunity.com/market/priceoverview/` | yalnız `Accept-Language` (gerçek konaktan giden istekle sınanır) |
| **Backend**, P2P'nin fiyat istemcisi (§7.2; bugün kapalı) | `GET steamcommunity.com/market/priceoverview/` | **başlık yok**; açılırsa 429 alması beklenir (backlog `P2PPriceClientSendsNoLanguageHeader`) |

`steamcommunity` paketi üretimde istek atmaz: envanter F2'den beri `HttpInventoryFetcher` ile okunur, `SteamCommunityInventoryFetcher` yalnız sözleşme testinde kurulur. `CommunityHealth` istek atmaz (var olan çağrıların sonucunu sayar). Başka davranış değişmedi: `Referer`, `Cookie`, yeniden deneme, sayfalama, hata eşlemesi ve `l=` parametresi T172q'dan önceki gibidir.

### 2.6 API Limitleri ve Rate Limiting

> **Hedef (pazar yeri; kodda yok):** kuyruğun öncelik sınıfları ve üst sınırı §11.2, Steam engelinin ayırt edilmesi §11.3.

Steam resmi rate limit belgeleri yayınlamaz. Aşağıdaki değerler topluluk deneyimi ve pratik gözlemlere dayanır:

| Kaynak | Tahmini Limit | Platform Stratejisi |
|--------|--------------|-------------------|
| Steam Web API | ~100.000 istek/gün (API key başına) | Yeterli — günlük kullanıcı sayısı bu limiti zorlamaz |
| Steam Web API (burst) | ~1 istek/saniye önerilen | İstekler arası minimum 1 saniye bekleme |
| Envanter endpoint (Community) | ~10-20 istek/dakika (IP başına) | Cache + **ayrı** rate limiter — bkz. aşağıdaki not |

> **v3.0 — envanter okuma artık kritik yoldadır.** Trade offer gönderimi kalktığı için bot hesabı ve login limitleri anlamsızlaştı; buna karşılık envanter okuma, teslimat doğrulamasının tek aracı hâline geldi (§2.3, 02 §9.2). Community envanter ucu Web API'den belirgin biçimde daha sıkı limitlidir ve **ayrı bir kuyrukta** yönetilmelidir — Web API kuyruğuyla paylaşılırsa doğrulama okumaları trade-hold sorgularının arkasında kuyruklanır.

> **T122 ölçümü (2026-08-13) — pencere bir dakikadan UZUN, ve bu tabloyu okuma biçimini değiştirir (WP7).** `STEAM_COMMUNITY_REQUESTS_PER_MINUTE=10` yukarıdaki 10-20/dk aralığının muhafazakâr ucu olarak seçilmişti; ölçüm bu okumayı yetersiz buldu. 6 sn aralıkla (= tam 10/dk) sürdürülen bir koşuda **~90 saniyede / ~18 istekte 429 başladı**; ~40 sn sonra kısmen toparlandı, ama **aralık 15 sn'ye (4/dk) düşürüldüğü hâlde 429 sürdü**. Yani limitleyici yalnız dakikalık hızı değil, **daha uzun bir pencereyi** ölçüyor ve sadece dakikalık hıza bakan bir kuyruk o bütçeyi farkında olmadan tüketebilir.
>
> **`Retry-After` başlığı gözlenmedi** (gövde `null`), dolayısıyla backoff **tahmin** olmak zorunda — yukarıdaki "exponential backoff" satırı sunucudan gelen bir süreye dayanmıyor.
>
> **Ölçümün kendi sınırı:** koşu **residential bir TR IP'sinden** yapıldı. Üretim trafiği datacenter IP'sinden çıkacak ve Steam'in datacenter aralıklarına daha sıkı davrandığı biliniyor — yani gerçek üretim tavanı bu ölçümden **daha düşük** olabilir. Bu yüzden ölçüm yeni bir varsayılan sayı üretmedi: `10/dk` değeri değiştirilmedi, çünkü onu değiştirmek için gereken şey üretim IP'sinden alınmış ikinci bir ölçümdür. Kapasite planlaması yaparken bu belirsizlik girdi olarak alınmalıdır (10 §4). **Yeniden ölçüm (2026-10-02, aynı residential IP, anonim):** 8 sn arayla (7,5/dk) 15 istek geçti, 16.'sı ve 17.'si 429 aldı; aynı hesap 4 dk sonra yine 200/401/403 döndü. Desen T122 ile aynı: dakikalık hızdan bağımsız, ~15–18 isteklik bir pencere.

> **Platform hesabı ölçümü (2026-12-08, `b32_ratelimit_partnerinventory`) — teklif listesi ucu (§2.4.1), oturumlu, residential TR IP'si:** rampa 15 sn → 6 sn → 3 sn aralıkla 52 istek (4, 10, 20/dk) hepsi 200; 1 sn aralıkta (≈ 46/dk) 28 istekten sonra 429 (o an son 60 sn'de 35 istek). İki ek koşuda 1 sn aralıkla 30 ve 29 istekten sonra 429. Engel son 429'dan **30–60 sn** sonra kalktı (ilk koşuda ≤ ~4 dk); 30 sn'de bir yoklama engeli uzatmadı. **Oturumsuz** istek aynı IP'den aynı anda 200 alırken **oturumlu** istek 429 aldı — engel en azından oturumlu isteklere özgü (hesap mı, IP + oturum mu ayırt edilmedi), bu yüzden platform hesabının kuyruğu anonim Community kuyruğundan ayrıdır. Tek gün, tek IP; pencere mi toplam sayı mı ayırt edilmedi; datacenter IP'si ölçülmedi.

**Platform tarafı korumalar:**

| Koruma | Uygulama |
|--------|----------|
| Request queue | Sidecar'da tüm Steam istekleri kuyruğa alınır. **Web API, anonim Community ve platform hesabı uçları ayrı kuyruklarda** — limitleri farklıdır |
| Platform hesabı kuyruğu (`PlatformAccountQueue`, T172g) | Hesap başına bir kuyruk (platform hesabı; pazar yerinin ikinci okuma hesabı T187 ile kendi kuyruğundadır, sınırları §11.2). `STEAM_PLATFORM_REQUESTS_PER_MINUTE` varsayılan **12** (ölçülen temiz 20/dk'nın %60'ı; `.env` `STEAM_SIDECAR_PLATFORM_REQUESTS_PER_MINUTE`). 429'da istek **tekrarlanmaz**, hesap soğumaya girer: `STEAM_PLATFORM_COOLDOWN_SECONDS` (varsayılan 60, ölçülen engel 30–60 sn), üst üste 429'da 120 → 240 → 480 → en çok 600 sn; kabul edilen bir cevap sıfırlar. Soğumadaki ya da kuyrukta 20 sn'den uzun bekleyecek istek kuyruğa girmeden `RATE_LIMITED` döner (backend zaman aşımı 30 sn). Bir okuma 2 istektir (bağlam 16 + 2; sayfalıysa fazlası), yani varsayılanla dakikada ~6 okuma. Metrikler `skinora_steam_queue_depth{queue="platform"}`, `skinora_steam_platform_cooldown_seconds` |
| Envanter cache | 2 dakikalık cache ile listeleme çağrıları azaltılır. **Teslimat doğrulaması cache'i atlar** — bayat veri haksız iadeye yol açar (02 §9.2) |
| Doğrulama okuma bütçesi | Teslimat doğrulaması istek başına iki okuma gerektirir (satıcı + alıcı). Bu, **eşzamanlı aktif teslimat sayısına pratik bir tavan koyar**; sınır 10 §4'te kayıt altındadır |
| Teslimat taraması bütçesi (`P2P-DeliveryPollingJob`, 2026-10-02) | Tarama dakikada en çok **1** işleme, işlem başına en çok **10 dk**'da bir bakar (`DeliveryPolling:BatchSize` / `RecheckSeconds`). Önce yalnız satıcının envanterini okur; item hâlâ oradaysa tur tek okumadır. Item satıcıdan çıktığında tam doğrulama koşar (satıcı + alıcı, toplam 3 okuma). Satıcı envanteri okunamazsa o dakikanın kalan işlemleri okunmaz. 60 dk'lık bir teslimat penceresi işlem başına çoğunlukla 6 okumayı geçmez. `DeliveryPolling:Enabled=false` taramayı deploy'suz kapatır |
| Mutabakat okuma bütçesi (T172r) | Platform hesabı kuyruğunun (12 istek/dk) en çok **yarısı** sık okumaya gider: bütün işlemler için birlikte 20 sn'de bir okuma = 6 istek/dk (1 işlem 20 sn, 2 işlem 40 sn, 3 işlem 60 sn arayla). Olağan 15 dk'lık okumalar ayrı sıradadır: 30 sn'de bir, sık okuma sürerken 60 sn'de bir (+2 istek/dk) — mutabakatın toplamı en çok 8 istek/dk, kalanı hazırlık onayı tabanı ve teslim doğrulamasına kalır. İstek biçimi ve 429 soğuması değişmedi: soğumadaki okuma `RATE_LIMITED` döner, satır okunamadı sayılır ve sırası gelince yeniden denenir. Anormal (iz alıcıda yok) teyit turunda satıcı tarafı da okunur (+2 istek; admin'e düşmüş satırda saatte bir yinelenir). `SettlementFastPoll:Enabled=false` sık okumayı kapatır (05 §4.4a) |
| Exponential backoff | 429/rate limit hatalarında artan bekleme (platform hesabında istek tekrarı yok, yalnız hesap soğuması — yukarıda) |

### 2.7 Hata Senaryoları ve Retry

| Hata | HTTP Kodu | Aksiyon | Retry |
|------|----------|---------|-------|
| Rate limit aşıldı | 429 | Bekleme süresi uygula | Evet — exponential backoff (5s, 15s, 45s) |
| Steam API geçici hatası | 500, 502 | Log + retry | Evet — 3 deneme (5s, 15s, 45s) |
| Steam 503 | 503 | Aşağıdaki 503 karar ağacına göre işlenir | Karar ağacına bağlı |
| API key geçersiz | 403 | Admin alert | Hayır — manuel müdahale |
| Envanter private | — | Kullanıcıya "Envanterinizi public yapın" uyarısı | Hayır — kullanıcı aksiyonu gerekli |
| CS2 envanteri yok | 401 | Kullanıcıya "bu hesapta CS2 envanteri yok" (07 §6.1 `INVENTORY_NOT_FOUND`); teslimat kanıtında `Unavailable` | Hayır — hesap bir CS2 item'ı edinene kadar kalıcı |

**503 karar ağacı:**

```
1. 503 alındı → retry (3 deneme, 5s/15s/45s)
2. Retry'lar başarısız → Steam health check endpoint'i kontrol et
   2a. Health check da başarısız → Steam bakımda kabul et → aktif işlemlerde timeout dondurma tetikle (03 §11.2), 60 saniye aralıkla health check tekrarla
   2b. Health check başarılı → izole geçici hata, log + admin alert
```

**Okuma sonucunun karar karşılığı:**

| Durum | Aksiyon |
|-------|---------|
| Envanter okunamadı (Steam hatası) | `Unavailable` döner — karar verilmez, tekrar denenir. Teslimat "yapılmadı" sayılmaz (§2.3) |
| Envanter gizli | `Private` döner — kanıt yolu kapanır, alıcı onayı istenir |
| Trade-hold sorgusu başarısız | Fail-closed: MA doğrulanamadığı için işlem ilerlemez (02 §9.1) |

> **v3.0:** Bot hesaplarının oturum süresi dolması, cookie yenileme ve re-login senaryoları kaldırıldı. **T172g:** tek istisna platform hesabının yalnız okuma yapan oturumudur — senaryoları aşağıda.

**Teklif listesi okuması (§2.4.1, T172g) — sonuç türleri:**

| Steam'den gelen | Sidecar cevabı | Retry |
|---|---|---|
| Her iki bağlam 2xx, `success: true`, tanınan biçim (gerekirse tüm sayfalar) | 200 `READ` | — |
| Cevap metninde "Trade Offers can only be sent to friends" (ölçülmüş tek biçim) | 422 `INVALID_LINK` / `TRADE_LINK_INVALID` | Hayır — alıcı yeni bağlantı verir |
| 429 | 503 `UNREADABLE` / `RATE_LIMITED`; hesap soğumaya girer (§2.6) | **Hayır** — sidecar tekrarlamaz; okuma bir sonraki turda yeniden istenir |
| Soğuma sürüyor ya da kuyruk 20 sn'i aşacak | 503 `RATE_LIMITED` (Steam'e gidilmez) | Hayır |
| Oturumsuz cevap (401/403, yönlendirme, 2xx HTML; 401 gövdesi `{"success":false,"error":"missing required parameter"}` ölçüldü 2026-12-09 — `Referer`'sız istek de aynı 401'i alır, `Referer` her istekte gittiği için oturumsuz sayılır, §2.4.1; bayat/yanlış takas belirteci bu 401'i üretmez, 200 döner — `t172h_stale_token_read_2026-12-09.md`, yalnız C → A ölçüldü; diğer biçimler **doğrulanmadı**) | Çerezler bir kez yenilenir, istek **bir kez** tekrarlanır; yine oturumsuzsa 503 `PLATFORM_SESSION_DOWN` ve o çerez takımı "reddedildi" sayılır. Bir reddedilmeden sonraki yenileme 1-2-4-…-30 dk bekler; bu sırada oturumsuz cevap yenilemesiz 503 `PLATFORM_SESSION_DOWN` olur | Bir kez (geri çekilme içinde hiç) |
| Oturum `down` — yenileme (`getWebCookies`) üst üste 3 kez başarısız | 503 `PLATFORM_SESSION_DOWN` | Oturum kendi geri çekilmesiyle (1-2-4-…-30 dk) yenilemeyi dener |
| Oturum `down` — Steam üst üste 3 taze çerez takımını reddetti (sayaç yalnız kabul edilen sayfayla sıfırlanır, başarılı `getWebCookies` ile değil) | 503 `PLATFORM_SESSION_DOWN` | Geri çekilme dolunca tek okuma deneme olarak gider; sayfa kabul edilirse oturum `up` |
| Oturum `down` — belirteç geçersiz ya da süresi geçmiş | 503 `PLATFORM_SESSION_DOWN` | Hayır — elle yeniden giriş (DEPLOY_RUNBOOK §Q.5) |
| Yenileme belirteci yok | 503 `PLATFORM_SESSION_NOT_CONFIGURED` | Hayır — DEPLOY_RUNBOOK §Q.2 |
| Ağ hatası, zaman aşımı (8 sn), 5xx, bozuk JSON, `success` true değil, `rgInventory` yok, tanınmayan özellik biçimi, 10 sayfa aşıldı | 503 `STEAM_UNAVAILABLE` | Hayır (bir sonraki tur) |
| Alıcının envanteri gizli | **Doğrulanmadı** — ölçülene dek yukarıdaki satırlardan biri, `UNREADABLE` | — |

Bağlamlardan biri okunamazsa bütün cevap `UNREADABLE`'dır. Yanlış sınıflama yönü güvenli tarafa bakar: geçersiz bağlantıyı okunamaz sanmak yalnız bekletir; okunamazı geçersiz sanmak alıcıdan gereksiz yeni bağlantı isterdi. Backend `UNREADABLE`'ı "bilgi yok" sayar (para park olur, karar verilmez). Oturum kaybı sidecar'ın `/health` durumunu en çok `degraded` yapar, asla `unhealthy` — `unhealthy` aşağıdaki 503 karar ağacını tetikleyip tüm zaman aşımlarını dondururdu (05 §3.2).

### 2.8 Bağımlılık Riski — "Steam Çökerse Ne Olur?"

| Senaryo | Etki | Mitigasyon |
|---------|------|-----------|
| **Steam servislerinin tamamı down** | Yeni giriş yapılamaz, MA kontrolü ve envanter okuması yapılamaz. **Trade'in kendisi etkilenmez** — taraflar Steam çalışıyorsa birbirine gönderebilir; etkilenen şey platformun bunu *doğrulayabilmesidir*. Bileşen bazlı etkiler §8 risk matrisinde. | Aktif session'lar çalışmaya devam eder (JWT). Teslimat fazındaki işlemlerin timeout'u dondurulur — aksi hâlde satıcı, platform doğrulayamadığı için haksız yere teslim etmemiş sayılır (03 §11.2). Ödeme kabul ve doğrulama etkilenmez (blockchain bağımsız). |
| **Steam planlanmış bakım** | Geçici kesinti (genelde 15-30 dakika, Salı günleri) | Health check ile otomatik tespit → timeout dondurma → normale dönünce devam |
| **Valve trade politikası değişikliği** | Trade kuralları değişebilir — **bu pivotun sebebi tam olarak budur** (Trade Protection, 02 §2.1) | Platform trade mekaniğine bağımlı değildir: item'ı taşımaz, yalnız envanterde el değiştirdiğini gözlemler. Cooldown/hold kuralları değişse bile doğrulama yöntemi çalışmaya devam eder |
| **Envanter ucu davranış değişikliği** | Teslimat doğrulaması bozulur — **v3.0'ın en kritik tek nokta bağımlılığı** | Alıcı onayı yolu envanterden bağımsız çalışır ve tipik akışta zaten birincil yoldur; envanter kanıtı yalnız pasif alıcı için gereklidir. Bozulma hâlinde akış onaya düşer, durmaz |
| **Steam hesap kimlik bilgisi sızıntısı** | — | **Artık mümkün değil:** platform Steam hesabı işletmez, sidecar kimlik bilgisi taşımaz (05 §3.2) |

---

## 3. Blockchain Entegrasyonu — TRON (TRC-20) ve Ethereum (ERC-20)

Tüm blockchain işlemleri (adres üretimi, ödeme izleme, transfer, iade) ağ başına ayrı bir Node.js servisinde yönetilir. TRON servisi tamdır; **Ethereum servisi T150'den beri iskelet olarak vardır** (`sidecar-ethereum`, kendi konteyneri — adres türetme, RPC bağlantısı, `finalized` takibi, sağlık); izleme T151, gönderim T152, yakıt T153, ücret tahmini T154. Ödeme token'ı **yalnız USDT**'dir (11 §F8 K2): TRON'da USDT TRC-20, Ethereum'da USDT ERC-20. USDC ürün yüzeyinden kalkar (bugünkü kodda satıcı hâlâ USDC seçebiliyor — kaldıran görev T166); USDC yalnız **yanlış token izin listesinde** kalır, yani yanlışlıkla gönderilen USDC otomatik iade edilir (§3.4, §3.7.4).

§3.1–§3.6 TRON'u, §3.7 Ethereum'u anlatır. İki ağın ortak kuralları §3.0'dadır.

### 3.0 Ağ modeli (F8 — 11 §F8 K1–K9)

| Kural | Karar | Uygulayan |
|---|---|---|
| **Ağlar** | TRON (USDT TRC-20, `TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t`) ve Ethereum (USDT ERC-20, `0xdAC17F958D2ee523a2206206994597C13D831ec7`, 6 ondalık). Açılış ikisi hazır olunca (K1). Arbitrum ve Avalanche açılıştan sonra aynı EVM servisine ayar + prova ile eklenir, her biri ayrı karar | T150–T159 |
| **Ağ seçimi** | Satıcı ilanda kabul ettiği ağları seçer; yalnız kayıtlı ödeme adresi olan ağları seçebilir. Alıcı kabul ederken bunlardan birini seçer (K3). **Uygulandı (T147):** 07 §7.2 `acceptedNetworks`, §7.6 `network` (ikisi de verilmezse TRON — öneriyle kaydedildi — ⚠); servisi olmayan (Ethereum, `EthereumSidecar:BaseUrl` boşken — T151–T154 tamamlanana kadar) ya da donmuş ağ ilanda ve kabulde 503 `NETWORK_UNAVAILABLE` (fail-closed) | T147 ✓ |
| **Aynı ağ kuralı** | Ödeme, satıcıya payout ve her türlü iade, alıcının seçtiği ağda yapılır. Ağlar arası para taşıma, köprü ya da borsa üzerinden dengeleme **yoktur** (K3). Her ağın sıcak ve soğuk cüzdanı ayrıdır; bir ağın bakiyesi diğerinin ödemesini karşılamaz. **T147:** kabul `Transaction.Network`'ü ve o ağın payout snapshot'ını yazar; depozit o ağda ayrılır, başka ağda mevcut bir depozit verilmez (`NetworkMismatch`, onarılmaz). **T148:** depozit o ağın servisinden türer; iade, payout ve sweep satırları `Network`'ü depozitten/işlemden yazar ve o ağın servisinden gider; sweep o ağın sıcak cüzdanına | T147 ✓, T148 ✓ |
| **Ağ başına servis** | Her ağın kendi servisi, kendi konteyneri ve kendi tohumu vardır (K7). Backend her ağın servisiyle ayrı konuşur; webhook yükü ağı taşır (05 §3.3a). Bir ağın servisi ya da zinciri durursa yalnız o ağın işlemlerinin timeout'u donar; diğer ağ çalışır. **Uygulandı (T148):** istemci seçicisi `IBlockchainServiceRegistry` (TRON `BlockchainSidecar`, Ethereum `EthereumSidecar` ayarları; servisi olmayan ağ hiçbir istek göndermez — fail-closed); her POST gövdesi ve her webhook zarfı (`{ event, network, timestamp, data }`) `network` taşır; TRON servisi başka ağ adı taşıyan isteği 400 `NETWORK_MISMATCH` ile reddeder; backend `network`'ü eksik webhook'u 400 `WEBHOOK_NETWORK_INVALID` (alan hiç yoksa ve TRON'un sırrıyla imzalanmışsa TRON sayılır — T148 düzeltme turu 1), imzalayan sırrın ağıyla ya da depozitin `PaymentAddress.Network`'üyle uyuşmayanı 409 `WEBHOOK_NETWORK_MISMATCH` ile reddeder (kayıt yazılmaz); webhook sırrı ağ başına (`Webhook:EthereumSharedSecret`; iki ağa aynı sır verilirse backend açılmaz); en eskiden başlayan toplu işler adaylarını servisi olan ağlarla sınırlar (bekleyen Ethereum satırı TRON'un sırasını tutmaz); sağlık bileşenleri `BLOCKCHAIN_TRON` / `BLOCKCHAIN_ETHEREUM`, dondurma ağ filtreli | T148 ✓ **T150:** yapılandırılmış ama **erişilemeyen** ağ da ortak kuyrukları tıkamaz — outbox başarısız olayı üstel geri çekilmeyle yeniden dener ve yeni olayları bekletmez (06 §3.18); gönderim, onay ve depozit adresi işleri adaylarını sağlık yoklamasının kesinti ilan etmediği ağlardan ağ başına ayrı partiyle alır ve sırayla işler, gönderim ve onay işi bir ağın ilk "erişilemez" cevabında o ağın turunu bırakır (05 §3.3a) |
| **Depozit adresi** | **İşlem başınadır** (öneriyle kaydedildi — ⚠) (11 §F8 "(b)"). Seçilen ağda, o ağın HD indeksinden türer; HD indeksi ağ başına monoton artar. **Uygulandı (T147):** adres artık ilan oluştururken değil **kabul anında** ayrılır (ağ o anda belli olur; alıcı adresi zaten `SELLER_CONFIRMED`'dan sonra görür). `EnsurePaymentAddressJob` `ACCEPTED` ve `SELLER_CONFIRMED` işlemlerini tamamlar (öneriyle kaydedildi — ⚠); ağı olmayan işleme adres türetilmez; servisi olmayan ağdaki işlem kurtarma işinin adayı değildir (T148) | T147 ✓ |
| **Ödeme kabulü** | TRON: 20 blok (§3.4). Ethereum: blok **`finalized`** olunca (~15 dk), kısa yol yok (K5). Backend tarafı **uygulandı (T148)**: kesinleşme ve saklanan onay sayısı ağın politikasından (`BlockchainNetworkPolicy` — Ethereum'da yalnız `finalized: true` sayılır, TRON'un 20 tabanı Ethereum satırına yazılmaz) | T148 ✓, T151 **T151:** Ethereum servisi yalnız `finalized` blokları okur ve transferi `payment.detected` + `payment.confirmed` olarak art arda bildirir (§3.7.4); servis `/health`'te `acceptsPayments: true` yayınlamadıkça backend ağı sağlıksız sayar ve `supportedNetworks`'e almaz (05 §3.3a) |
| **İade hedefi** | Reddedilen ödemeler de dahil her iade, alıcının kabul anında **o ağ için** kaydettiği iade adresine gider (K9; §3.4 "Refund politikası") | T146 ✓, T147 ✓ |
| **Ağ ücreti** | TRON: sweep ücreti alıcıya (kabul anında ayrı satır), payout ücreti satıcıya mevcut %10 kuralıyla (K8; §3.1a, 02 §4.6–§4.7). Ethereum: sweep ve payout ücretini platform bir tavana kadar üstlenir (öneriyle kaydedildi — ⚠) (§3.7.7). İade her iki ağda ölçülen ücreti düşer; TRON'da sweep öncesi iadede ağ ücreti satırı tam iade edilir, sweep sonrası iadede edilmez (§3.1a). **Uygulandı (T149):** satır kabulde sabitlenir (`Transaction.NetworkFeeAmount`, 06 §3.5), payout hesabı ağ başına (`NetworkFeeRules`), en düşük iade eşiği çarpanı ağ başına (06 §3.17) | T149 ✓ |
| **Adres biçimi** | TRON base58check (`T…`, 34 karakter). EVM: `0x` + 40 hex; küçük harfle saklanır ve karşılaştırılır, EIP-55 ile gösterilir (öneriyle kaydedildi — ⚠) (06 §1.4). Aynı `0x` adresi birçok EVM ağında geçerlidir — arayüz ağ etiketini ve yanlış ağ uyarısını gösterir (T156). **Saklama ve karşılaştırma uygulandı (T145):** kural biçimden okunur (`0x` + hex → küçük harf, TRON değeri olduğu gibi); backend kolon dönüştürücüsü + `BlockchainAddress`, sidecar `src/address/canonicalAddress.ts` (`canonicalAddress` / `sameAddress`) — izleyici anahtarları, sözleşme sınıflandırması, transfer bekçisi, imzacı adres kontrolü, bakiye uç noktası aynı kuralı kullanır. EIP-55 doğrulayıcısı (`EvmAddress`, bağımsız test vektörleriyle) yaptırım listesinde kullanılıyor; kullanıcı adreslerinde T146 | T145 ✓, T146, T156 |
| **Yanlış ağ** | TRON adresine Ethereum'dan ya da tersi gönderim zincir düzeyinde imkânsızdır (adres biçimleri farklı). Yanlış **EVM** ağına (ör. Ethereum adresine BSC'den) gelen para kaybolmaz: depozit anahtarı her EVM ağında aynı adresi kontrol eder, kurtarma Ethereum tohumuyla elle yapılır ve TRON anahtarlarına dokunmaz (K6, K7). Otomatik kurtarma yoktur; alıcı destek talebi açar, para runbook'taki elle adımlarla kurtarılır (öneriyle kaydedildi — ⚠) | T158 ✓ (DEPLOY_RUNBOOK §J.4 — çevrimdışı türetme, o ağda gas, iki kişi kuralı; gelen tutarın tamamı iade edilir, kurtarma gas'ı platformda — yönetici kararı, T158 düzeltme turu, ⚠ PARA) |

### 3.1 TronWeb ve TronGrid API

**TronWeb:**

| Özellik | Detay |
|---------|-------|
| Kütüphane | `tronweb` (Tron Foundation resmi SDK) |
| Versiyon | ^5.x |
| Sorumluluk | Transaction oluşturma, imzalama, broadcasting, smart contract etkileşimi |
| Runtime | Node.js (Blockchain Service container) |

**TronGrid API:**

| Özellik | Detay |
|---------|-------|
| Sağlayıcı | Tron Foundation (resmi hosted API node) |
| Mainnet URL | `https://api.trongrid.io` |
| Testnet URL (Shasta) | `https://api.shasta.trongrid.io` |
| Testnet URL (Nile) | `https://nile.trongrid.io` |
| Kimlik doğrulama | API Key (header: `TRON-PRO-API-KEY`) |
| API Key alma | `https://www.trongrid.io/` — ücretsiz kayıt |

**Kullanılan TronGrid endpoint'leri:**

| Endpoint | Amaç | Kullanım sıklığı |
|----------|-------|-------------------|
| `POST /wallet/broadcasttransaction` | İmzalanmış transaction yayınlama | Her transfer işleminde |
| `GET /v1/accounts/{address}/transactions/trc20` | Adrese gelen TRC-20 transferlerini sorgulama | Ödeme monitoring (ödeme beklenirken 3 sn, onaylandıktan sonra sweep'e kadar 15 dk — 05 §3.3, §3.4) |
| `POST /wallet/triggersmartcontract` | TRC-20 token transfer fonksiyonu çağrısı | Satıcıya ödeme, iade |
| `GET /v1/accounts/{address}` | Adresin TRX bakiyesi ve TRC-20 listesi; hiç TRX almamış (aktive olmamış) adres için `{"data": [], "success": true}` — token bakiyesi hakkında bilgi değildir | Bakiye anlık görüntüsü (`POST /api/wallet/balances`): mutabakat günde bir, sıcak cüzdan izleyicisi 15 dk, admin cüzdan özeti (05 §3.3) |
| `POST /wallet/triggerconstantcontract` | Salt okur kontrat çağrısı (imza ve yayın yok): transfer Energy simülasyonu ve TRC-20 `balanceOf` — T172k: hesabın listesinde olmayan izinli token'ın bakiyesi (aktive olmamış depozitin her token'ı), `owner_address` = okunan adres (Nile 2026-12-13: aktive olmamış adreste çalışıyor; `owner_address` yoksa düğüm reddediyor). Reddedilen, geri dönen ya da tek sözcük döndürmeyen çağrı hatadır, sıfır değil | Ücret tahmini; bakiye anlık görüntüsü (05 §3.3) |
| `POST /walletsolidity/gettransactioninfobyid` | Confirmed/solidified transaction detayı sorgulama (tx block numarası dahil) | Onay sayısı kontrolü — yalnızca solidified veri döner, mempool dahil edilmez |
| `GET /walletsolidity/getnowblock` | Mevcut solidified block yüksekliğini sorgulama | Finality hesabı: `currentSolidBlock - txBlock >= 20` ise PAYMENT_RECEIVED |
| `POST /wallet/createtransaction` | TRX transfer transaction oluşturma | Gas (Energy) yönetimi |
| `POST /wallet/delegateresource` | Deposit adresine geçici Energy delegation (sweep/refund öncesi) | Sweep ve doğrudan refund/payout akışlarında (05 §3.3) |
| `POST /wallet/undelegateresource` | Delegation geri alımı (sweep/refund sonrası) | Delegation kaynağını serbest bırakma |
| `POST /wallet/getaccountresource` | Hesabın harcanabilir Energy/Bandwidth durumu + ağ Energy/TRX oranı | Gönderim öncesi gas fee tahmini (§3.1a) — kontrat sahibinin kalan enerjisi dahil (adım 2) |
| `GET /wallet/getchainparameters` | Zincir birim fiyatları (`getEnergyFee`, `getTransactionFee`) | Gönderim öncesi gas fee tahmini (§3.1a) |
| `POST /wallet/getcontract` | Kontratın `consume_user_resource_percent` ayarı, `origin_energy_limit`'i ve sahibi (`origin_address`) — enerjiyi kim öder | Gönderim öncesi gas fee tahmini (§3.1a adım 2) |
| `POST /wallet/gettransactioninfobyid` (full node) | Bir işlemin bloğa girip girmediği — blok numarası; hiçbir blok tutmuyorsa boş gövde `{}` | Deposit kaynak akışında her adımın onayı (§3.3 "Blok onayı") |

### 3.1a Kullanıcıdan kesilen gas fee — gönderim öncesi zincir tahmini

Kullanıcıdan kesilen gas fee (iade kesintisi 02 §4.6, payout koruma split'i 02 §4.7) sabit bir ayardan değil, sidecar'ın **gönderim öncesi zincir tahmininden** gelir (`POST /api/transfer/estimate-fee`, Prova-GasFeeChargedIsFixedGuess — 2026-09-02 proje sahibi kararı: kesin tutar kesilir):

1. `triggerconstantcontract` ile **tam bu transferin** enerjisi simüle edilir (alıcının token bakiyesi var/yok farkı ~64k/~130k Energy — tek sabit bunu ifade edemezdi). **Simülasyonun başarısız olduğu ayrıca kontrol edilir:** TRON, revert eden bir çağrıya da `result.result: true` ile cevap verir ve başarısızlığı `result.message` / `transaction.ret` alanlarına koyar (Nile'da ölçüldü: revert **1.984** enerji döndürür, aynı transferin başarılısı **29.650**). Böyle bir cevap tahmin sayılmaz, reddedilir ve aşağıdaki fallback devreye girer — yoksa gönderen tokenı tahmin anında elinde tutmadığında (yanlış-token iadesi tanımı gereği; payout, sweep hot cüzdanı beslemeden önce koşarsa) kesinti sessizce sıfıra iner ve gerçek maliyeti platform üstlenir.
2. **Enerjiyi kim ödeyecek?** Zincirin gerçekte uyguladığı bölüşüm hesaplanır (java-tron `ReceiptCapsule.payEnergyBill`): **sahibin payı = min(⌊toplam × (100 − yüzde) / 100⌋, sahibin kalan enerjisi, `origin_energy_limit`)**, gerisini çağıran öder. Yüzde (`consume_user_resource_percent`), `origin_energy_limit` ve sahip (`origin_address`) `getcontract`'tan, sahibin kalan enerjisi sahibin kendi `getaccountresource`'undan okunur. **Yüzde tek başına cevap değildir:** mainnet Tether 30 der, ama sahibinin kalan enerjisi 0'dır (`EnergyLimit` 9.203 = `EnergyUsed` 9.203) ve 2026-09-17'de ardışık örneklenen 5 bloktaki **542 USDT çağrısının 542'sinde** çağıran toplam enerjinin **%100,00**'ünü ödedi (sahip bloğu başına en fazla 1 enerji). Yalnız yüzdeyi okuyan tahmin mainnet kullanıcısından gerçek maliyetin %30'unu kesiyordu. Yüzde alanı 0 iken cevapta **hiç dönmez**, yani yokluğu "sahip öder" demektir — ama `getcontract` kontrat olmayan bir adrese de **boş gövdeyle** cevap verir (Nile'da ölçüldü) ve o boşluk meşru sıfırdan ayırt edilemez; bu yüzden kimliksiz gövde cevap değil **başarısız prob** sayılır. Provalarda kullanılan Nile test USDT'si (`TXYZop…`) sahibinin ödediği bir kontrattır (yüzde 0, sahibin ~197,5 milyon enerjisi var) ve **provadaki `fee: 0`'ın gerçek sebebi budur**. Sahibin ödediği pay kullanıcıdan kesilmez; kimsenin ödemediği bir maliyeti faturalamak olurdu. Kontrat ya da sahibin hesabı okunamazsa ya da sahip bildirilmezse **"sahip hiçbir şey ödemez"** varsayılır — tahmin yalnızca büyür, asla küçülmez.
3. **Platform ne kadar enerji getirebilir?** Payout'ta hot wallet doğrudan gönderdiği için havuzunun tamamı geçerlidir (kilit ayrı bir hesaptaysa, o hesabın sıcak cüzdana **kalıcı** devrettiği ödeme payı bu havuzdadır — §3.3 "Kilidin sahibi ve imzacısı"); eksik kalanı zincir yakar. İadede gönderen bir deposit adresidir ve iade, gönderimin izleyeceği **aynı planla** fiyatlanır (`DelegationPlanner`, aşağıdaki "Deposit adresi resource modeli"): plan, gönderim gibi **transferin tamamı** için yapılır; kilidi tutan hesap bu açığın **tamamını** devredebiliyorsa enerji kredisi tam, devredemiyorsa **sıfır**. Kilidi tutan hesap, gönderimin devrettiği hesaptır (ayrı kilit hesabı; yoksa hot cüzdan) ve tahmin onu teslim akışının **kendisine sorar** — ayrı okuyan bir tahmin, kilit taşınınca sıcak cüzdanda devredilecek bir şey bulamayıp yakma planlıyor ve alıcının iadesinden olmayan bir yakma kesiyordu (#325 doğrulaması, 2,16–4,38 USDT) — kısmi kredi yoktur, çünkü gönderim kısmi devretme yapmaz. Yakma yolunda **T169a'dan beri** kullanıcıdan zincirin depozitten yakacağı pay değil, gönderimin depozite **gönderdiği TRX'in tamamı** kesilir (aşağıdaki "İadenin tam maliyeti"): plan transferin tamamı için %10 payla yapılır ve sahibin payı için gönderilen TRX yakılmaz, depozitte kalır ve toplanmaz — bu kalıntı T169a'ya kadar platformun maliyetiydi, artık iadenin kesintisindedir. Adım 2'nin bölüşümü iadede yalnız raporlanır (`energyPayableByCaller`); payout'ta kesintiyi belirlemeye devam eder. Kilitli bir hot cüzdanın büyük **havuzu** tek başına hiçbir şey ifade etmez; sayılan, bu transfer için devredilebilecek miktardır. Hiç TRX almamış bir deposit adresi 0 bant genişliği bildirir, ama gönderimden önce açıldığı için ücretsiz günlük banttan (600 bayt) yararlanır ve tahmin bunu hesaba katar.
4. Açık kalan enerji + gönderenin bandwidth açığı, zincirin **güncel** birim fiyatlarıyla (`getchainparameters`) yakılacak TRX'e çevrilir. Bandwidth TRON'da **ya hep ya hiç**: tam byte sayısını karşılayamayan hesap eksik kalan kısmı değil, **işlemin tamamını** yakar. **İadede depozit açılışı da bu toplama girer** (`RefundActivationCostNotCharged`, proje sahibi kararı 2026-10-02: alıcı öder — 02 §4.6). Hiç TRX almamış bir depozit zincirde hesap değildir; gönderim onu sıcak cüzdandan 1 SUN ile açar ve zincir açılış ücretini **sıcak cüzdandan** yakar: `getCreateNewAccountFeeInSystemContract` (1 TRX) + sıcak cüzdanın **kilitli** (ya da ona devredilmiş) bandı açılış işleminin byte'larını (`ACTIVATION_TX_BYTES` 270 × `getCreateNewAccountBandwidthRate`) karşılamıyorsa `getCreateAccountFee` (0,1 TRX). Ücretsiz günlük bant hesap açmaya **kullanılamaz** (java-tron `consumeForCreateNewAccount`). Ölçüm (Nile, 2026-10-02): sıcak cüzdandan yapılan her 1 SUN'luk açılış 1.100.000 SUN yaktı (`fee` 1 TRX, içinde `receipt.net_fee` 0,1 TRX; `raw_data` 131 bayt, tek imza); mainnet aynı parametreleri döndürüyor. Ücretler zincirden okunur: açılış ücreti okunamazsa tahmin başarısız sayılır ve aşağıdaki fallback kesilir; oran okunamazsa "kilitli bant karşılamıyor" sayılır (kesinti yalnız büyüyebilir). Açılmış depozitte ve payout'ta bu kalem sıfırdır. Sweep'te bu adımdan kesinti yapılmaz: sweep'in tamamı (açılış dahil) alıcının kabul anında ödediği "TRON ağ ücreti" satırıyla önceden karşılanır (aşağıdaki "Sweep ücreti alıcıya" paragrafı — T149'da uygulandı). **Bilinen sapma:** tahmin ile gönderim arasında aynı depozitten başka bir iade (ör. fazla ödeme iadesi) depoziti açarsa, ikinci iade açılmamış depozit için fiyatlanmış olur ve alıcıdan bir kez fazladan 1,1 TRX kesilir; aynı depozitten eşzamanlı iki iade nadir olduğu için kabul edildi.
5. TRX → USDT çevrimi canlı kurla yapılır (birincil Binance `TRXUSDT` ticker, yedek CoinGecko; sidecar içinde 5 dk cache + 60 dk bayat-tolerans). İki sağlayıcı da anahtarsızdır.
6. Sonuç 2 ondalığa **yukarı** yuvarlanır ve `BlockchainTransaction.GasFee`'ye snapshot'lanır (07 §7.5 kırılımı değişmez).

**İadenin tam maliyeti (T169a — proje sahibi kararı 2026-10-21, ⚠ PARA).** Reddedilen ödeme iadelerinde (eksik / fazla / çoklu / yanlış token / geç) ve iptal iadesinde (`BUYER_REFUND`) alıcıdan kesilen tutar, **platformun o iade için yaptığı zincir harcamasının tamamıdır** — T160c düzeltme turunun (F1) admin defterinde gider saydığı `PlatformNetworkCost` ile aynı tanım. Tahmin, gönderimin adımlarını birebir izler; iki servis de alanı kendi tarafında hesaplar, backend `feeUsdt`'yi olduğu gibi keser:

| Ağ / gönderen | Kesilen (wei / SUN) | Gönderimde karşılığı |
|---|---|---|
| TRON, depozit (her iade) | hesap açılmamışsa **1 SUN + açılış ücreti** (adım 4: 1 TRX + kilitli bant yetmezse 0,1 TRX) **+ yakma takviyesi** `topUpSun` = ⌈(enerji açığı × `getEnergyFee` + bant açığı) × %110⌉ − depozitin bakiyesi (açılıştan sonra 1 SUN; yakma yolunda enerji açığı transferin **tamamı** − depozitin enerjisi, devretme yolunda 0) **+ takviyenin bandı** (sıcak cüzdanın kalan bandı 270 baytı taşıyamıyorsa 270 × `getTransactionFee`; aynı gönderimde açılış sıcak cüzdanın kilitli bandından 270 × `getCreateNewAccountBandwidthRate` bayt harcadıysa takviye kalanı görür — oran okunamazsa 1 sayılır; T169a doğrulama S4-4, öneriyle kaydedildi — ⚠ PARA) | `EnergyDelegationService.withDelegation` → `platformSpendSun` (açılışın 1 SUN'u + yaktığı ücret, takviye + yaktığı ücret) |
| Ethereum, depozit (sweep öncesi iade) | **yakıt** = max(0, imzacının gas limiti × (2 × base + tip) − depozitin aynı bloktaki ETH'si) **+ yakıtın kendi ücreti** (yakıt gas'ı × beklenen fiyat); yakıt gerekmiyorsa 0 | `TransferService.sendFuel` (gönderim ihtiyacı − depozitin kullanılabilir ETH'si) → `platformSpendWei` (yakıt değeri + yakıt makbuzu; kendi yakıtı yoksa 0) |
| Ethereum, sıcak cüzdan (sweep sonrası iade) | gas × beklenen fiyat (değişmedi) | makbuz ücreti |
| TRON, sıcak cüzdan (sweep sonrası `BUYER_REFUND`, T220) | **birinci satırla aynı** (depozit fiyatı; `PricesSweptRefundFromHotWallet` = `false`) | satıcı ödemesindeki gibi sıcak cüzdanın yaktığı; genellikle kesilenden az, fark platformda (backlog `TronSweptRefundPricedFromDeposit`) |

Token transferinin kendi ücreti ayrıca eklenmez: depozit onu platformun gönderdiği TRX'ten / yakıt ETH'sinden öder (T160c F1 — eklense iki kez sayılırdı). Payout değişmedi (zincirin sıcak cüzdandan yaktığı; satıcının koruma eşiği kuralı 02 §4.7). **Ölçülen açık kapandı** (T160c F1 sayıları, ETH 2.444,861904 / TRX 0,3313): Nile 6 `INCORRECT_AMOUNT_REFUND` önce **0,37** kesiliyordu (yalnız açılış ücreti; Nile sahibi enerjiyi ödediği için yakma 0 sayılıyordu), gerçek harcama 2.711.500 SUN = **0,898320**; T169a ile aynı adımlar 1 + 1.100.000 + 1.611.499 = 2.711.500 SUN → **0,90** kesilir (`FeeEstimationService.test.ts` "Nile 6"). Ana ağ, yeni depozit, USDT tutan alıcı, sıcak cüzdanın bandı bitmiş: önce 7.528.500 SUN → 2,50; şimdi 1 + 1.100.000 + 7.071.349 + 270.000 = 8.441.350 SUN → **2,80**; alıcı token'ı ilk kez alıyorsa 4,69 → **5,21**. Ethereum'da formül zaten yakıtın tamamını + ücretini kesiyordu (Sepolia 4c: 0,92 kesildi, gerçek 0,913254); Sepolia 2'nin açığı (0,50 kesildi, gerçek 0,913317) tahminin değil **sabit yedeğin** açığıydı (T159b "block not found" — T160b yeniden denemesiyle artık tahmin alınır). T169a Ethereum'da depozitin elindeki ETH'yi düşer: aynı depozitten ikinci iade ilk yakıtın kalıntısıyla gidiyorsa kesinti 0'a iner (T159b çifti: önce ~0,25 fazla kesilirdi). **Üst sınır:** kesinti iade tutarını aşamaz — en düşük iade eşiği aynı tutarla çalışır (`net < gas × 2` → iade yazılmaz), yani gönderilen her iadede `gas ≤ taban ÷ 3`; ayrıca `blockchain.*.max_charged_gas_fee_usdt` (10,0) tavanı geçerli (ana ağın en pahalı TRON iadesi ~5,21). Eşik yeni toplamla TRON'da ~8,4–15,6 $ altındaki iadeleri bekletir. **Görünürlük:** düşülen tutar işlem detayında "Ağ ücreti (iadenin zincir maliyeti)" satırında ve reddedilen ödeme bildirimlerinde (`{GasFee}`) gösterilir, 4 dil. **Yedek:** yeniden deneme ve min(ölçülen, sabit) sırası (aşağıda, T160b) yeni toplamla çalışır — ölçüm önbelleği artık tam maliyet tahminlerini tutar. TRON iade yedeği 2,60 → **2,80** (yeni tanımın ana ağdaki alt kolu: yeni depozit + USDT tutan alıcı, 8,44 TRX × 0,3313; T169a, öneriyle kaydedildi — ⚠ PARA; migration yalnız hâlâ 2,60 olan satırı taşır). Ethereum iade yedeği 0,20 kaldı (ana ağın tam maliyeti ~0,05–0,08; Sepolia'nın ~0,7–0,9'u yedekte karşılanmaz — test ağı, alarmlı). **Eski satırlar yeniden fiyatlanmaz:** kesinti kuyruğa alma anında sabitlenir (aşağıdaki ilke); T169a'dan önce kuyruğa girmiş, admin onayı ya da gönderim bekleyen iade eski kesintiyle gider. **Tahminin zamanı (T169a doğrulama S4-5 — öneriyle kaydedildi, ⚠ PARA):** tahmin iade **kuyruğa alınırken** alınır (`PaymentRefundToBuyerConsumer`, `AmountValidationService`), gönderim anında değil; satır onay kapısında (§3.3b) ya da günlük tavanda (§3.3c) saatler, günler bekleyebilir. Kesinti yine de yeniden hesaplanmaz: alıcıya bildirilen ve işlem sayfasında gösterilen tutar kesilen tutarla aynı kalır; bu sürede TRON takviye bandı, Ethereum depozit ETH'si ya da fiyatlar değişirse gerçek maliyetle fark iki yönde de platformda kalır. Kullanıcı Sözleşmesi "İadeler" bölümü bunu böyle söyler (4 dil; T168'in "gönderimden hemen önce" ifadesi düzeltildi).

**Tahmin, gönderilecek token ile alınır — beklenen token ile değil.** Adım 1'in simüle ettiği transfer, gönderimin yayınlayacağı transferin **aynısı** olmalıdır: gönderen, alıcı, tutar **ve token**. İade ailesinin çoğunda bu beklenen stablecoin'dir (ödeme o token'la gelmiştir). **Yanlış token iadesi** tek istisnadır: 06 §3.8 satırın `Token` alanında beklenen stablecoin'i tutar, ama gönderim deposit adresine **fiilen gelen** token'ı `ActualTokenAddress`'ten çözüp yayınlar. Tahmin de aynı çözümle alınır. Beklenen token'la alınan bir tahmin, deposit adresinde hiç olmayan bir token'ın transferini simüle ederdi — iki kontrat hem enerji tüketiminde hem `consume_user_resource_percent` ayarında (adım 2) ayrışır, sapma bir transfer mertebesindedir (~65.000 Energy × 100 SUN = 6,5 TRX ≈ 2,1 USD) ve yönü belirsizdir (`WrongTokenRefundFeeEstimatesExpectedToken`). Kontrat hiçbir izinli stablecoin'e çözülemezse (yalnız backend ve sidecar allowlist'leri ayrışırsa) gönderim iadeyi yayınlamadan terminal olarak düşürür; fiyatlanacak gerçek bir transfer olmadığı için tahmin beklenen token'la alınır.

**Üst sınır — `blockchain.max_charged_gas_fee_usdt` (varsayılan 10.0).** Tahmin bir zincir probunu **canlı kurla** çarpar; tek bir bozuk kotasyon, birim kayması ya da yanlış okunan ondalık, kullanıcının kendi parasından sınırsız bir kesintiye dönüşürdü ve aşağı akışta bunu sorgulayan hiçbir kapı yoktu. Tahmin bu tavanı aşarsa **kırpılmaz, reddedilir** (kırpılmış bir rakam yanlış ama makul görünür ve sessizce geçerdi): akışın yedeği kesilir (iade ailesinde aşağıdaki sıra — taze ölçüm varsa min(ölçülen, sabit ayar), yoksa sabit ayar; payout'ta sabit ayar), `GasFeeSource.EstimateRejected` üretilir ve hata loglanır. `0` tavanı kapatır.

**Geçici hatada yeniden deneme ve yedek (T160b, öneriyle kaydedildi — ⚠ PARA).** Kesinti bir kez sabitlendiği için (aşağıda) iade ailesinin tahmini tek denemeyle bırakılmaz: servis `retryable: true` döndüğünde (zarfsız 5xx / 408 / 429 da), bağlantı kurulamadığında ya da backend'in tahmin istemcisi kendi zaman aşımına düştüğünde tahmin yeniden sorulur — en çok **3 çağrı, 1 sn ve 3 sn arayla, ilk çağrıdan itibaren 12 sn içinde**. Bütçeyi ilk çağrıda tüketen (30 sn okuma zaman aşımı) yeniden denenmez; böylece çağıranın en kötü beklemesi T160b öncesiyle aynı kalır. Çağıranlar outbox dağıtıcısı (iptal / zaman aşımı / uyuşmazlık iadesi) ve ödeme webhook'udur (reddedilen ödeme iadesi); ikisinin de kısa bir süre sınırı yoktur (servislerin webhook isteği zaman aşımı koymaz) ve bekleme sırasında açık veritabanı işlemi yoktur — beklemenin bedeli arkadaki olayların gecikmesidir. 400 ve inanılmayan cevap (ayrıştırılamayan, negatif, wei'den çıkmayan) yeniden sorulmaz. Yine tahmin yoksa kesilen tutar **min(son ölçülen tahmin, ağın sabit ayarı)**'dır (T160b düzeltme turu B1, yönetici kararı — öneriyle kaydedildi — ⚠ PARA). Ölçülen tahmin **aynı ağ, gönderen (depozit / sıcak cüzdan) ve token için son kesilen tahmindir** — en çok 6 saat eski, süreç belleğinde (yeniden başlatmada unutulur), payout tahmini sıcak cüzdan kaydını da besler; taze ölçüm yoksa ağın sabit ayarı kesilir (`blockchain.refund_gas_fee_estimate_usdt` / `blockchain.ethereum.refund_gas_fee_estimate_usdt`). Gerekçe: sabit ayar her an ve her ortam için tek sayıdır — Ethereum'un 0,50'si ana ağdaki iadenin (~0,05–0,08 $, T142) ~6–10 katı; ölçüm onu tarifeye yaklaştırır. Ama ölçüm anahtarında alıcının adres durumu (token tutup tutmaması; TRON ~64k / ~130k Energy, Ethereum ~47k / ~70k gas) ve depozitin önce yakıt isteyip istemediği yok: T159b'de aynı Sepolia depozitinden iki iadenin gerçek maliyeti 0,87 $ ve 0,18 $ idi (≈4,8×). Ölçüm tek başına kesilseydi alıcıdan T160b öncesindeki sabit ayardan fazla kesebilirdi (ör. önbellekte 0,87, iade 0,18 → 0,69 fazla; sabit 0,50'de 0,32; TRON'da ~130k'lık bir ölçümden sonra ~64k'lık iadede ≈2 USDT fazla, oysa sabit 2,00 fazla kesmiyordu). Sabit ayarla sınırlanınca **alıcı hiçbir durumda T160b öncesinden fazla ödemez**; ayarın tarifenin çok üstünde olduğu yerde (Ethereum ana ağı) ölçülen kesilir, ayarın altında kalan iadede (TRON depozit iadesi, Sepolia) eskisi gibi ayar kesilir ve aradaki farkı platform üstlenir. Ölçüm ayara eşit ya da üstündeyse yedek "sabit" sayılır (`GasFeeSource.StaticFallback`, alarmda `basis="static"`). Tavanı aşan tahmin ölçüm sayılmaz. Her yedek `skinora_backend_gas_fee_fallback_charged_total{network, flow, reason, basis}` sayacını artırır ve `gas-fee-fallback-charged` (warning) alarmı çalar (DEPLOY_RUNBOOK §J.7). **Payout değişmedi:** tek çağrı, sabit payout ayarı (satıcının split kuralı); yalnız alarma bağlandı. Sebep: T159b'de iki admin iptalinin ikisinde Ethereum servisi `502 FEE_ESTIMATE_SIMULATION_FAILED` (`eth_estimateGas: block not found` — sağlayıcının yük dengeli düğümlerinden biri bir blok geride) döndü ve 0,50 sabit yedek kesildi; gönderim tarafı aynı hatada bekleyip bir sonraki turda doğru fiyatladı. Bu cevap `sidecar-ethereum/contracts/estimate-fee/error.block-not-found.json` örneğidir: servisin handler testi onu üretir, backend'in sözleşme testi onu oynatıp ikinci cevabın kesildiğini doğrular.

**Gerçekleşen ücret kaydedilir, tahsil edilmez.** Onay anında zincir makbuzundan `fee` / `energy_usage_total` / `origin_energy_usage` okunup `BlockchainTransaction`'a yazılır. Kesinti kuyruğa alma anında sabitlenmiştir ve **geriye dönük düzeltilmez** — farkı toplamak ikinci bir transfer gerektirir ve o transfer (mainnet'te ~6,4 TRX ≈ 2 USDT) farkın kendisinden (sent mertebesi) pahalıdır. Kayıt, tahminin ne kadar tutturduğunu **varsaymak yerine ölçmek** içindir. `origin_energy_usage` sıfırdan büyükken `fee: 0` görmek, transferin bedava olduğu değil **kontratın ödediği** anlamına gelir.

**İstek sözleşmesi — gönderen alanı.** Payout isteği `fromAddress` alanını **hiç taşımaz**: sidecar alanın yokluğunu "sıcak cüzdan" diye okur, açık bir `null`'ı ise `400 INVALID_ESTIMATE_REQUEST` ile reddeder. Backend 2026-09-23 provasına kadar payout gövdesine `"fromAddress": null` yazıyordu ve her payout tahmini sessizce sabit ayara düştü (`PayoutGasEstimateAlwaysFallsBack`) — iki tarafın testleri yalnız kendi varsayımlarına karşı koştuğu için görünmedi. İki tarafın uyması gereken gövdeler `sidecar-blockchain/contracts/estimate-fee/` altındadır: backend'in sözleşme testi bu gövdeleri gerçek çözücü + tahminciyle birebir ürettiğini, sidecar'ın testi aynı dosyaları kabul ettiğini ve tutarlarının servisin kendi tutar kuralından (pozitif ondalık, en çok 6 kesir hanesi) geçtiğini doğrular. Payout örneğinin tutarı altı kesir hanesinin hepsini kullanır; yalnız böyle bir değer biçimi tam hassasiyette sabitler. İade ailesinde gönderen depozit adresidir; depozit adresi bilinmiyorsa tahmin **istenmez**, iade yedeği kesilir (yukarıdaki sıra: taze depozit ölçümü varsa min(ölçülen, sabit ayar), yoksa sabit ayar). Alan yazılmasa sidecar başka bir hesabı (sıcak cüzdanı) fiyatlardı; sıcak cüzdanın enerjisi ve bandı depozitinkinden farklı olduğu için tahmin iki yönde de sapabilirdi (depozit yakacakken düşük, enerji devredilecekken yüksek). Böyle bir iade zaten yayınlanamaz: gönderim işi depozit adresini çözemediği iade satırını atlar (uyarı log'u); satır `PENDING` kalır, alarm üretmez.

**Sweep ücreti alıcıya — TRON ağ ücreti satırı (11 §F8 K8; uygulandı — T149).** Sweep'in maliyetini (açılış + yakma + bant) alıcı öder: alıcı TRON'u seçip işlemi **kabul ettiği anda** sweep'in tahmini maliyeti ayrı bir "TRON ağ ücreti" satırı olarak sabitlenir ve ödenecek toplama eklenir (02 §5, 06 §8.3). Bugünkü değer 1,1 + 6,43 + 0,64 + ~0,3 = 8,47 TRX ≈ 2,88 $ (TRX 0,34 $); dokümanlardaki **2,90** örnektir ve TRX fiyat tamponunu içerir (~%0,7). Satır bir kez sabitlenir, **sonradan düzeltilmez** (öneriyle kaydedildi — ⚠): alıcıdan ek ücret istenmez, alıcıya fark iade edilmez. Sweep'in gerçekleşen ücreti satırı aşarsa eksik kalan kısım platformda, altında kalırsa artı da platformda kalır (yukarıdaki "Gerçekleşen ücret kaydedilir, tahsil edilmez" ile aynı ilke). Payout ücreti bu satıra girmez: satıcı mevcut kuralla öder (02 §4.7; TRON'da 2,29–4,53 $, olağan kol 13,03 TRX). Ethereum'un ücret politikası §3.7.7.

| Adım | Uygulama (T149) |
|---|---|
| Maliyet tahmini | Sidecar `POST /api/transfer/estimate-sweep-fee` `{ network, token }` (gövde örneği `sidecar-blockchain/contracts/estimate-fee/sweep.request.json`; backend'in sözleşme testi aynı dosyayı üretir ve cevabı satıra çevirir). Depozit henüz yoktur; servis **kilit kapalıyken** depozit akışının izleyeceği yakma yolunu fiyatlar: (1) hesap açma — `activationBurnSun` (1 TRX + sıcak cüzdanın kilitli bandı yetmezse 0,1 TRX); (2) yakma gönderimi — transferin **tamamının** enerjisi × `getEnergyFee` × %110, eksi açılışın depozitte bıraktığı 1 SUN (sahibin payı boyutlandırmada sayılmaz — 2026-09-17 kararı; gönderilen TRX'in yakılmayan kısmı depozitte kalır, geri toplanmaz, yani hepsi platformun maliyetidir); (3) o TRX gönderiminin bandı — 270 bayt × `getTransactionFee`, sıcak cüzdanın ücretsiz günlük bandı 8 gün sonrası için sayılamadığından yakılmış varsayılır. Depozitin kendi transferi açılışın verdiği 600 baytlık ücretsiz banttan yararlanır. Enerji, sıcak cüzdandan sıcak cüzdana 1 birimlik transferin simülasyonudur: sweep token'ı zaten taşıyan bir hesaba gider ve mainnet'te tutan → tutan transferi ile kendine transfer aynı enerjiyi ölçtü (64.285, 2026-10-18, T149 raporu). Sıcak cüzdanda hiç USDT yoksa simülasyon revert eder ve yedek yazılır. Cevap: `sweepCostSun`, `activationSun`, `burnTopUpSun`, `bandwidthSun`, `energyRequired`, `trxPriceUsdt`, `priceSource`, `costUsdt` |
| Satır | Backend: `satır = YUKARI_2( sweepCostSun ÷ 10⁶ × trxPriceUsdt × (1 + blockchain.tron.network_fee_buffer_ratio) )` (`FinancialCalculator.CalculateTronNetworkFeeLine`). Yuvarlama yalnız sonda, bir kez. Örnek: (1.100.000 + 7.071.349 + 270.000) = 8.441.349 SUN × 0,34 = 2,870059 × 1,007 = 2,8901 → **2,90**. Tampon ağ başına ayardır, varsayılan 0,007 (öneriyle kaydedildi — ⚠) |
| Teklif = sabitlenen satır | Tahmin (SUN + fiyat; satır değil) süreç içinde ağ ve token başına **5 dakika** önbelleklenir — sidecar'ın kendi TRX fiyat önbelleğiyle aynı süre. İşlem detayındaki `networkQuotes` (07 §7.5) ile kabuldeki satır 5 dakika içinde aynı tahminden çıkar (öneriyle kaydedildi — ⚠). Ayarlar (tampon, yedek) her çağrıda yeniden okunur. Başarısız tahmin 1 dakika hatırlanır (çökmüş servis her detay görüntülemesini bekletmesin) |
| Yedek | Tahmin alınamazsa (servis yok/kapalı, zincir ya da kur probu düşer, cevap bozuk) `blockchain.tron.network_fee_fallback_usdt` (varsayılan 3,00, 2 haneye yukarı) yazılır — kabul tahmin servisi yüzünden **reddedilmez** (öneriyle kaydedildi — ⚠): önbellek boşken en çok okuma zaman aşımı kadar (varsayılan ~30 sn, `BlockchainSidecar:TimeoutSeconds` × 3) bekler, sonra yedek yazılır; başarısız tahmin 1 dk hatırlanır, o sürede gelen kabuller beklemeden yedeği alır. Tahmin `blockchain.max_charged_gas_fee_usdt` tavanını (10,0) aşarsa kırpılmaz, reddedilir ve yedek yazılır (hata log'u) |
| Kabul | Satır, kabulü reddedebilecek her kuraldan (ağ, iade adresi, yaptırım, trade URL, cooldown, Steam yoklamaları) **sonra** okunur — reddedilecek bir kabul tahmin harcamaz ve hiçbir şey yazmaz. `NetworkFeeAmount` ve `TotalAmount = fiyat + komisyon + satır` aynı kayıtta yazılır; depozitin `ExpectedAmount`'ı ondan türer (06 §8.3). T147 öncesi oluşturulmuş bir ilanın oluşturmada türetilmiş TRON depoziti varsa, `ExpectedAmount`'ı aynı kayıtta yeni toplama çekilir — aksi hâlde alıcının gönderdiği toplam, satır kadar fazla ödeme sayılırdı (depozit `SELLER_CONFIRMED`'dan önce gösterilmez, izleyici tutarı taşımaz). Yanıt `networkFeeAmount` taşır (07 §7.6) |
| Sweep | Sweep satırının tutarı `TotalAmount`'tır (satır dahil): satır USDT olarak sıcak cüzdana geçer, sweep'in TRX'ini sıcak cüzdan öder |
| İade — sweep'ten önce | Alıcının ödediği satır, komisyon gibi, **tam** iade edilir: iade tabanı `TotalAmount`; iadenin kendi ücreti bu bölümün adımlarıyla ayrıca kesilir. Örnek: 23,30 − 2,00 = 21,30 |
| İade — sweep'ten sonra | Satır iade **edilmez** (PARA — proje sahibi kararı (2026-10-18); T141'in açık bıraktığı nokta): satır ödediği sweep'e harcanmıştır. İade tabanı `TotalAmount − NetworkFeeAmount` (fiyat + komisyon tam). "Sweep yapıldı" = SWEEP satırı `CONFIRMED` ya da yayınlanmış (`TxHash` dolu, `PENDING`); kuyrukta bekleyen ya da `FAILED` sweep yapılmamış sayılır. Böyle bir iade yalnız sweep ile payout arasındaki dar aralıkta doğar: mutabakat doğrulandıktan sonra, işlem `COMPLETED` olmadan önce açılan `DELIVERY`/`WRONG_ITEM` itirazının admin tarafından alıcı lehine çözülmesi (`AdminResolveRefund`; `ITEM_DELIVERED`'da standart admin iptali yoktur, 05 §4.2). Bu iade T220'den beri sıcak cüzdandan kendiliğinden gider; sweep yoldaysa bekler (§3.3 "Sweep sonrası alıcı iadesi"). Kural onun tutarını belirler. Örnek: 20,40 − 2,00 = 18,40 |
| Kilit açılırsa | Satır her zaman yakma yolunu fiyatlar. Kilit (hibrit enerji) anahtarı açılırsa (§3.3) sweep daha ucuza çıkar ve fark platformda kalır; anahtarı açmak bu satırın yeniden ele alınmasını gerektirir (öneriyle kaydedildi — ⚠) |

Tahmin alınamazsa (sidecar/zincir/kur erişilemez) backend `blockchain.refund_gas_fee_estimate_usdt` / `blockchain.payout_gas_fee_estimate_usdt` ayarlarına düşer — para yolu tahmin servisine asla bloke olmaz. Sidecar'ın ret kodu (`INVALID_ESTIMATE_REQUEST`, `TRX_PRICE_UNAVAILABLE`, `FEE_ESTIMATE_SIMULATION_FAILED` …) ve mesajı uyarı log'una yazılır; bozuk istek ile kur kesintisi log'da ayrışır. Tahmin ile gerçekleşen arasındaki kalıntı fark tasarım gereği platformda kalır.

### 3.2 HD Wallet (BIP-44) Yönetimi

Her işlem için benzersiz bir ödeme adresi üretilir. TRON adreslerinin hepsi TRON servisinin tek master seed'inden türetilir. Ethereum depozitleri **ayrı bir tohumdan**, ayrı konteynerdeki Ethereum servisinde türer (11 §F8 K7, §3.7.2); TRON servisi Ethereum tohumunu hiç okumaz.

**Derivation path:** `m/44'/195'/0'/0/{index}`

> **Yol, BIP-32 kök düğümünden (derinlik 0) mutlak yol olarak türetilir (T143, 2026-10-18).** BIP-39 parolası (passphrase) boştur; aynı tohumu standart BIP-44 kullanan bir TRON cüzdanına girmek aynı adresleri verir. **T143 öncesi sapma (kayıt için):** kod kökü `HDNodeWallet.fromMnemonic(mnemonic)` ile kuruyordu; ethers v6 yol verilmeyen bu çağrıda kökü değil varsayılan Ethereum yolu `m/44'/60'/0'/0/0`'daki düğümü döndürür ve göreli TRON yolu onun altına ekleniyordu — gerçek yol `m/44'/60'/0'/0/0/44'/195'/0'/0/{index}` idi, API ise `derivationPath` alanında standart yolu bildiriyordu. Düzeltme: kök `fromMnemonic(mnemonic, "m")` ile kurulur ve derinliği 0 / yolu `m` değilse servis türetmeyi reddeder (`HD_ROOT_NOT_MASTER`); adres ve imza anahtarı tek bir türetme fonksiyonundan çıkar ve düğümün kayıtlı yolu istenen yolla karşılaştırılır, yani `derivationPath` cevabı fiilen kullanılan yoldur. İndeks üst sınırı `2^31 − 1`'dir (sertleştirilmemiş aralık); üstü `INVALID_DERIVATION_INDEX` (400). Bilinen-cevap vektörleri (TRON ve Ethereum yolları, indeks 0–4, 1.000.000 ve 2^31 − 1) ethers/TronWeb'den bağımsız bir uygulamayla (`@scure/bip32` + `@scure/bip39` + `@noble/curves` + `@noble/hashes` + `@scure/base`) üretildi; kaynak ve yöntem `sidecar-blockchain/src/wallet/HdWalletService.test.ts`'te. **Eski yoldan türemiş adresler bu koddan erişilemez** — bir depozitin anahtarı yeniden türetilince kayıtlı adresle uyuşmaz ve gönderim `DEPOSIT_ADDRESS_MISMATCH` ile reddedilir. Mainnet'te o yoldan açılmış adres yoktur (canlıya çıkış F9); Nile ortamı için sıfırlama adımı DEPLOY_RUNBOOK §G.0b.

| Segment | Değer | Açıklama |
|---------|-------|----------|
| `44'` | BIP-44 standardı | HD Wallet |
| `195'` | Tron coin type | SLIP-44 kayıtlı |
| `0'` | Account | Tek hesap (MVP) |
| `0` | Change | External (alım adresleri) |
| `{index}` | İşlem sıra numarası | Her işlem için artırılır |

**Adres üretim akışı:**

```
1. .NET backend → Blockchain Service'e "adres üret" isteği (Transaction ID ile)
2. Blockchain Service → DB'den son kullanılan index'i okur
3. Index + 1 ile yeni adres türetir (master seed + derivation path)
4. Adresi ve index'i DB'ye kaydeder
5. .NET backend'e adresi döner
```

> **Atomiklik garantisi:** `PaymentAddress.HdWalletIndex` üzerinde UNIQUE constraint tanımlıdır (06 §3.7; tekillik `(Network, HdWalletIndex)` — her ağın indeksi ayrı sayar ve allocator `MAX(index)`'i ağ başına okur, T145). Monoton artan allocator kullanılır, arşivlenen index'ler asla reuse edilmez (05 §3.3). Eşzamanlı isteklerde constraint violation oluşursa → retry ile yeni index alınır. Bu mekanizma duplicate adres üretimini imkansız kılar.

**Güvenlik:**

| Konu | Uygulama |
|------|----------|
| Master seed saklama | Production: Docker Secrets veya vault. Development: environment variable (05 §3.5) |
| Private key kullanımı | Sadece imzalama anında memory'ye yüklenir, işlem sonrası temizlenir |
| Index yönetimi | DB'de saklanır (06 §3.7: PaymentAddress.HdWalletIndex), gap oluşmaması için sequential |
| Backup | Master seed'in güvenli yedeği — kaybedilirse tüm adresler ve fonlar erişilemez. F8'den sonra **iki** tohum vardır (TRON ve Ethereum, K7); her biri ayrı çevrimdışı yedeklenir ve ayrı geri yükleme provası yapılır (T163) |

### 3.3 USDT Token Kontrat Detayları (USDC yalnız yanlış token izin listesinde)

| Token | Ağ | Kontrat Adresi | Ondalık | Rol |
|-------|-----|---------------|---------|-----|
| USDT | Tron Mainnet (TRC-20) | `TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t` | 6 | Ödeme token'ı |
| USDC | Tron Mainnet (TRC-20) | `TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8` | 6 | Yalnız yanlış token izin listesi (otomatik iade). Ödeme token'ı değildir (K2; Circle TRON'daki USDC'yi 2024'te bıraktı) |
| USDT | Nile Testnet | Testnet faucet'ten alınan test token kontratı | 6 | Ödeme token'ı |
| USDC | Nile Testnet | Testnet faucet'ten alınan test token kontratı | 6 | Yalnız yanlış token izin listesi |

> **Testnet standardı:** Development ve staging ortamlarında **Nile Testnet** kullanılır (§9.1 ile tutarlı). Shasta yalnızca izole birim testleri için opsiyoneldir. Her iki token (USDT/USDC) için test kontratları Nile faucet'ten alınır.
>
> **Yalnız USDT (11 §F8 K2).** Bugünkü kodda satıcı işlem oluştururken USDC'yi de seçebiliyor (07 §7.2, `supportedStablecoins`); F8 hedefinde ödeme token'ı yalnız USDT'dir ve USDC seçeneği ürün yüzeyinden kalkar (T166). USDC kontratı sidecar'ın izin listesinde kalır: bir alıcı yanlışlıkla USDC gönderirse para spam sayılmaz, §3.4'ün yanlış token kuralıyla otomatik iade edilir.

**TRC-20 transfer fonksiyonu:**

```
function transfer(address to, uint256 value) returns (bool)
```

| Parametre | Açıklama |
|-----------|----------|
| `to` | Hedef adres |
| `value` | Tutar (6 ondalık ile çarpılmış — 100 USDT = 100000000) |

**Energy ve Bandwidth gereksinimleri:**

| İşlem | Energy | TRX maliyeti (Energy yoksa) |
|-------|--------|------------------------------|
| TRC-20 transfer — **alıcının o token'da bakiyesi VAR** | **64.285** (ölçüldü) | ~6,4 TRX |
| TRC-20 transfer — **alıcı o token'ı ilk kez alıyor** | **130.285** (ölçüldü) | ~13,0 TRX |
| TRX transfer | Energy gerekmez | ~0.1 TRX (sadece bandwidth) |

> **Ölçüm (2026-08-29), tahmin değil.** `POST /wallet/triggerconstantcontract` ile mainnet Tether kontratına `transfer(address,uint256)` simüle edildi (broadcast yok); dönen `energy_used` değerleri yukarıdaki tablo. Eski "~65.000 / ~13-15 TRX" satırı **doğruydu ama eksikti** — yalnız birinci kolu anlatıyor, sıfır bakiyeli alıcı kolu iki katı ve tabloda hiç yoktu. TRX karşılığı `getchainparameters` → `getEnergyFee = 100` SUN/Energy üzerinden.
>
> **Enerji kilitleme oranı ağ genelinde bir değerdir ve sabit değildir:** `TotalEnergyLimit / TotalEnergyWeight`. Mainnet'te **~9,57** (2026-08-29) ve **~9,52** (2026-09-16) Energy / kilitlenen TRX, Nile'da **~73,7**. Bu yüzden devredilecek miktar bir ayar değil, **her transfer için** güncel orandan hesaplanır (aşağıdaki model). Eski sabit 200 TRX'lik delegasyon mainnet'te bir transferin **~%3'ünü** karşılıyordu ve testnet provası bunu **gizliyordu**.

> **F8 — hibrit kararın yerini K4/K8 aldı; kilit kodu uykuda (öneriyle kaydedildi — ⚠) (11 §F8).** TRON'da sweep ücretini alıcı (kabul anında sabitlenen "TRON ağ ücreti" satırı, §3.1a), payout ücretini satıcı (02 §4.7) öder; platformun TRX kilitleyerek ücreti düşürmesine gerek kalmaz. Kilit kodu (devretme planı, kilit hesabı, kalıcı devretme) **silinmez**: açık bir kapama anahtarının arkasında **varsayılan kapalı** durur ve kullanılmazsa sonra kaldırılır. **Uygulandı (T149):** anahtar blockchain servisinin `ENERGY_STAKING_ENABLED` ortam değişkenidir (compose varsayılanı `false`; yalnız `true`/`false`/boş kabul edilir, başka değer servisi açılışta durdurur). Kapalıyken servis hiçbir kilidi okumaz (`getcandelegatedmaxsize` çağrılmaz), devretme yapmaz, `STAKE_ACCOUNT_ADDRESS` / `STAKE_ACCOUNT_PERMISSION_ID` değerlerini yok sayar (doğrulamaz da) ve iade ücret tahmini de kilit okumadan yakma yolunu fiyatlar; açılış satırı `Energy delegation: OFF` yazar. Her sweep, iade ve payout aşağıdaki "Yakma" sütunuyla çalışır; payout'ta sıcak cüzdanın kendi enerji havuzu (varsa) yine kullanılır. Aşağıdaki hibrit metin ve DEPLOY_RUNBOOK §C.2 yalnız anahtar açılırsa geçerlidir.

**Enerji kararı — HİBRİT (proje sahibi, 2026-09-16; F8'de yerini K4/K8 aldı, yukarıdaki not).** Beklenen günlük taban hacim kadar TRX ENERGY için kilitlenir; kilidin karşılayamadığı her transfer yakar. Kilit 2026-09-17'den beri ayrı bir **kilit hesabında** durur ve ödeme payı oradan sıcak cüzdana **kalıcı** devredilir (2026-09-18 — aşağıdaki "Kilidin sahibi ve imzacısı"). Ölçülen maliyetler (2026-09-16, TRX 0,336 $, `getEnergyFee` 100 SUN):

| Satış başına | Yakma | Hibrit (kilit yeterliyse) |
|---|---|---|
| Deposit hesabını açma | 1,1 TRX | 1,1 TRX |
| Sweep enerjisi (64.285) | 6,43 TRX | 0 (devredilir) |
| Payout enerjisi (64.285 / 130.285) | 6,43–13,03 TRX | 0 (sıcak cüzdanın kendi havuzu: kilit hesabının ona kalıcı devrettiği ödeme payı — kilit hesabı yoksa kendi kilidi) |
| Bant genişliği — ücretsiz kota bittiyse (yakma: yakma parasının gönderimi + payout; hibrit: devretme + geri alma + payout — kilit hesabı ayrıysa devretme ile geri almanın bandı **onun** hesabından çıkar, DEPLOY_RUNBOOK §C.2) | ~0,6 TRX | ~0,9 TRX |
| Yakma payı — sweep'e gönderilen TRX'in yakılmayan %10'u depozitte kalır, geri toplanmaz (64.285 × 100 SUN × 0,1; 2026-09-17'de eklendi) | ~0,64 TRX | 0 |
| **Toplam** | **~15,2–21,8 TRX ≈ 5,1–7,3 $** | **~2 TRX ≈ 0,67 $** |

Günde bir satışlık kapasite ≈ satış başına enerji ÷ oran = 128.570–194.570 ÷ 9,52 ≈ **13.500–20.400 TRX** kilit. Kilitli TRX harcanmaz (14 gün beklemeyle geri alınır); **kullanılan** her kilitli TRX yılda ≈ 9,52 × 365 × 100 SUN ≈ 0,35 TRX yakmayı önler. Kullanılmayan enerji birikmez. Kilit boyutlandırma adımı: `DEPLOY_RUNBOOK` §C.2.

**Hot wallet TRX bakiyesi:**

| Konu | Karar |
|------|-------|
| Zorunluluk | Hot wallet'ta her zaman yeterli TRX bulunmalı — Energy/Bandwidth için |
| Minimum TRX | Admin tarafından ayarlanabilir eşik |
| Eşik altı | Admin alert — TRX eklenmeli |
| Monitoring | Blockchain Service hot wallet TRX bakiyesini periyodik kontrol eder |

**Hot wallet token bakiye limiti** (ödeme token'ı USDT; yanlış token iadesi depozitten çıktığı için sıcak cüzdanda USDC birikmez)**:**

| Konu | Karar |
|------|-------|
| Limit | Admin tarafından belirlenir (06 §3.17 SystemSetting: `hot_wallet_limit`) |
| Amaç | Operasyonel miktarda token tutulur — güvenlik riski azaltılır |
| Eşik aşıldığında | Admin alert — cold wallet'a manuel transfer gerekir (MVP) |
| Cold wallet transfer | MVP'de admin tarafından manuel başlatılır, ileride otomasyon eklenebilir (05 §3.3) |

**Deposit adresi resource modeli (sweep/refund):**

Deposit adreslerinden sweep veya doğrudan refund/payout yapabilmek için Energy/Bandwidth stratejisi:

| Konu | Karar | Kaynak |
|------|-------|--------|
| Sorun | Deposit adreslerinde yalnızca TRC-20 token var — TRX/Energy yoksa giden transfer başarısız | 05 §3.3 |
| **Hesap açma** | Yalnız TRC-20 almış bir adres zincirde **hesap değildir**: ona devretme (`Account[…] not exists`) ve ondan gönderim (`account […] does not exist`) doğrulamada reddedilir (Nile'da ölçüldü, 2026-09-16). Sweeper önce **1 SUN** gönderir; hesap açma ücretini (1 TRX + 0,1 TRX bant) **gönderen** öder. Açılan hesap günlük 600 bayt ücretsiz bant alır | 2026-09-16 ölçümü |
| **Plan** | Transfer simüle edilir; açık = **transferin tamamı** − depozitin mevcut enerjisi. Kontrat sahibinin payı boyutlandırmada **hesaba katılmaz** (proje sahibi kararı, 2026-09-17): o pay, kontratın diğer çağıranlarının aynı blokta tükettiği bir havuzdan gelir; ona göre boyutlanan transfer havuz plan ile blok arasında boşalınca zincirde enerjisiz kalıp düşer, fazla boyut ise kalıcı maliyet değildir (devretme geri alınır, TRX depozitte kalır). Devredilecek miktar = ⌈açık ÷ oran × 1,1⌉ TRX (tam TRX'e yukarı yuvarlanır, dolayısıyla en az 1 TRX). **Hep ya hiç:** kilidi tutan hesabın — ayrı kilit hesabı, tanımlı değilse sıcak cüzdan (aşağıda "Kilidin sahibi ve imzacısı") — devredebildiği (`getcandelegatedmaxsize`) bu miktarı karşılıyorsa devredilir, karşılamıyorsa hiç devredilmez | `DelegationPlanner`, 2026-09-17 |
| **Devretme yolu** | Devret → işlem bir bloğa girene ve depozitin enerjisi **transferin tamamına** ulaşana kadar bekle → transfer → **transfer bir bloğa girene kadar bekle** → geri al. Enerji gelmezse (devretme bloğa girmez ya da oran kaymıştır) geri alınır ve yakma yoluna geçilir: kısmi enerjiyle gönderilen transfer zincirde başarısız olur ve arkasından hiçbir yedek çalışmaz | 2026-09-16, 2026-09-17 |
| **Yakma yolu** | Depozite yakacağı kadar TRX gönderilir (⌈açık × enerji ücreti × %110⌉ + gerekirse bant, eldeki bakiye düşülür), işlemin bloğa girmesi ve bakiyede görünmesi beklenir, sonra transfer. %10 pay depozitte kalır (~0,64 TRX / 64.285 enerji, ~1,30 TRX / 130.285); sahibin ödediği bir kontratta gönderilen TRX'in tamamı yakılmadan kalır (Nile'da her transferde ~1,6 TRX) | 2026-09-16, 2026-09-17 |
| **Blok onayı** | Her adım — hesap açma, devretme, TRX gönderimi ve geri almadan önce transferin kendisi — `gettransactioninfobyid` bir blok numarası döndürene kadar beklenir. Hesap okumaları (`getaccount`, `getaccountresource`) düğümün **bekleyen** durumunu gösterir, onay değildir: 2026-09-16 Nile koşusunda devretme, "enerji geldi" kontrolünden **sonra** oluşturulan transfer ve geri alma **aynı bloğa** girdi (71.019.348 #2/#5/#6) — sıraları yalnız blok üreticisine varış sırasıydı. Bloktan sonra hesap okumasının da bloğu göstermesi beklenir (TronGrid istekleri farklı düğümlere dağıtır). Bekleme iki boydadır: vazgeçmenin yalnız "sonra tekrar dene" demek olduğu adımlarda (hesap açma, TRX gönderimi; geç inen işlem bir sonraki denemede görülür) ~30 sn; erken vazgeçmenin devretmeyi sahipsiz bırakabileceği ya da transferin önüne geçirebileceği adımlarda (devretme, geri alma öncesi transfer) düğümün her işleme koyduğu **60 sn'lik son kullanma süresinden** uzun, ~75 sn — o süreden sonra hiçbir blok tutmayan işlem artık inemez | 2026-09-17 |
| **Yayın penceresi** | Sidecar, çağrının başından **150 sn** geçtiyse transferi yayınlamaz: devretmeyi geri alır ve yeniden denenebilir hata (`TRANSFER_WINDOW_ELAPSED`) döner. Backend'in transfer çağrısı zaman aşımı **300 sn**'dir (`BlockchainSidecar:TransferTimeoutSeconds`) — bu pencere + transferin ~75 sn'lik blok beklemesini kapsar. Aksi hâlde backend vazgeçip yeniden denerken sidecar ilk transferi yayınlamış olur, deneme boşalmış depozitte çalışır ve ilk transfer hiç kaydedilmez. Aynı sebeple gönderim işi (`OutgoingTransferDispatchJob`) aynı anda tek tur çalışır; durum sorgusu kendi 30 sn'lik bütçesini korur | 2026-09-17 |
| **Yedek** | Plan hiç hesaplanamazsa (zincir probu arızası) sabit `SWEEP_TRX_FALLBACK_SUN` (15 TRX) gönderilir — en pahalı transfer 13,03 TRX + bandı 0,35 TRX (hesap açma ücreti yedekten değil, 1 SUN'u gönderen sweeper'dan çıkar). **Hesap açma adımındaki hata** (hesap probu, 1 SUN gönderimi ya da bloğa girmemesi) yedeğe gitmez: yeniden denenebilir hata döner ve backend çağrıyı tekrar dener. **Transferin kendisi revert ediyorsa** yedek de gitmez (proje sahibi kararı, 2026-09-17): simülasyonu düğüm **çalıştırıp** başarısız bulduysa (`result.result: true` + `REVERT opcode executed` ya da başarısız `ret` — mainnet'te ölçüldü) bu bir prob arızası değil, transferin zincirde düşeceği cevabıdır. Depozite TRX gönderilmez, transfer yayınlanmaz, yeniden denenebilir `DEPOSIT_TRANSFER_WOULD_REVERT` döner; backend 1, 5 ve 15 dk sonra dener, sonra satır `FAILED` olur ve admin uyarısı gider. En olası sebep, önceki bir denemenin token'ı göndermiş ama backend'in bunu kaydedememiş olmasıdır — hata metni iadeyi yeniden başlatmadan önce depozitin giden transferlerine bakılmasını söyler. Düğümün çağrıyı **reddetmesi** (`OTHER_ERROR`, `CONTRACT_VALIDATE_ERROR` — `result: true` taşımaz) revert sayılmaz, prob arızasıdır. Simülasyonun kendi hatası diğer probların hatasından önce gelir; aynı anda başka bir okuma düşse de revert yedeğe dönüşmez. Nile'da ölçüldü (2026-09-17, derlenmiş kod): 0 USDT tutan depozit #9010'dan 1 USDT → `DEPOSIT_TRANSFER_WOULD_REVERT`, hiçbir işlem yayınlanmadı, depozitin TRX bakiyesi değişmedi | 08 §3.3, 2026-09-17 |
| **Canlı doğrulama** | **2026-09-17 (düzeltilmiş kod):** *Nile* — hiç TRX almamış depozit #9010, 0 USDT sweep (sahip öder, %100 boyut → 100 TRX'lik kilit 218 TRX'lik devretmeye yetmez → yakma): hesap açma `26af8cf4…` blok **71.041.351** → yakma TRX'i 1.604.239 SUN `6c062b4d…` blok **71.041.352** → transfer `b8b27d71…` blok **71.041.354** (`SUCCESS`); çağrı 11,6 sn. *Mainnet, hiçbir şey yayınlanmadan* (derlenmiş kod + canlı okumalar + kayıt tutan sahte imzacı; depozit 0 enerji / 0 TRX): simülasyon **64.285**, oran 9,5177, Tether sahibinin enerjisi 0 → kilit yeterliyse **7.430 TRX** devredilir = 70.716 enerji; kilit yoksa **7.071.350 SUN** gönderilir = 70.713 enerjilik yakma; ikisi de ≥ 64.285. Kesinti 64.285 × 100 SUN = 6,43 TRX (eski kod 19.286 enerji → 0,65 USDT kesiyordu). **2026-09-16 (ilk kod):** üç yol Nile'da geçti ama adımlar aynı bloğa düştü (yukarıdaki "Blok onayı") | 2026-09-16, 2026-09-17 |
| **Kilidin sahibi ve imzacısı** | Kilit ayrı bir hesapta durur (`STAKE_ACCOUNT_ADDRESS`, owner kararı 2026-09-17). Devretme ve geri alma o hesap adına kurulur: işleme `Permission_id` yazılır ve sıcak cüzdanın anahtarıyla `multiSign` ile imzalanır. **`trx.sign` bu yolu reddeder** — *"Private key does not match address in transaction"* (2026-09-18'de ölçüldü). İzinsiz imza zincirde `SIGERROR … is not contained of permission` alır. **Ama akış bu reddi yakalayıp yakmaya geçer:** biçimce geçerli ama yanlış bir izin kimliğinde operatör yalnız WARN satırını ve `transfers_total{type="delegate",status="broadcast_failed"}` sayacını görür, alarm kuralı yok (backlog `StakeAccountUnmonitored`). Biçimi bozuk ayar — geçersiz ya da base58 olmayan adres, 2'den küçük ya da tam sayı olmayan kimlik — sidecar'ı açılışta durdurur (`STAKE_ACCOUNT_MISCONFIGURED`, proje sahibi kararı 2026-09-19). Hex adres (`41…`) TronWeb'in adres kontrolünden geçer ama düğüm `visible: true` okumalarında onu HTTP 200 + `Error` gövdesiyle reddeder ve kilit 0 görünürdü — bu yüzden yalnız base58 kabul edilir (Nile'da ölçüldü 2026-09-19). İki değişken yalnız blockchain sidecar'a gider (compose); açılan sidecar devretmenin sahibini, izin kimliğini ve iade tahmininin kilidi okuduğu hesabı tek bir `Energy delegation:` log satırında yazar — .env'den iki servise uzanan kablo bu satırı okuyan bir testle sabitli (#325 yeniden doğrulaması). **Ödeme enerjisi:** payout sıcak cüzdandan gider ve enerjiyi sıcak cüzdanın **kendi havuzundan** kullanır; kilit taşınınca o havuz boşalır, bu yüzden kilit hesabı ödeme payını (`N × 130.285 ÷ oran`) sıcak cüzdana bir kez ve kilitsiz devreder, devretme sürekli durur (proje sahibi kararı 2026-09-18 — kod yok, DEPLOY_RUNBOOK §C.2 adım 8). `getcandelegatedmaxsize` bu kalıcı devretmeyi düşer; depozit transferleri kalanı kullanır. **Ücret tahmini aynı hesabı okur** (§3.1a adım 3). **Ücret kilit hesabından çıkar:** ücretsiz bant 600 bayt/gün ve bir devret+geri al çifti 558 baytını yer; ötesi işlem başına ~0,28 TRX yakar (ölçülen 279.000 / 281.000 SUN). Boyutlandırma DEPLOY_RUNBOOK §C.2. Sidecar'ın **gönderdiği** TRX (hesap açma, bant ve yakma takviyesi, sabit yedek) aynı izin transferi reddettiği için sıcak cüzdandan çıkmaya devam eder — dört yolun dördü de testle ölçülür | 05 §3.3 |
| **Canlı doğrulama (kilit hesabı)** | **2026-09-18, Nile, derlenmiş kod:** kilit hesabı `TVqvXQ…EyQ6` (18 TRX ENERGY kilitli, pid 2 = sıcak cüzdan anahtarı) → sıcak cüzdana 1 TRX devretme blok **71.069.450** (ücret 279.000 SUN), geri alma blok **71.069.452** (281.000 SUN), **ayrı bloklar**. Enerji gerçekten ulaştı: alıcının `EnergyLimit` 7.370 → **7.444** → 7.370. Kilit hesabının bakiyesi 5.161.000 → 4.601.000 SUN, yani ücret **kilit hesabından** çıktı. Kontrol probu: aynı çağrı `ownerPermissionId` olmadan reddedildi. **Devretme yolu Nile'da uçtan uca koşulamadı** — 18 TRX'lik kilit, bir Nile TRC-20 transferinin istediği ~218 TRX'lik boyuta yetmiyor (#323'ün çarptığı aynı sınır); akışın kilit hesabını seçtiği sahte zincir testleri ve 13/13 bozmayla ölçüldü (düzeltme turu 2026-09-19: 21/21) | 2026-09-18 |
| Batch optimizasyon | Aynı blokta birden fazla deposit adresi için toplu delegation | 05 §3.3 |

#### 3.3a Hedef sabitleme ve tutar tavanları (imzalayan servis, owner kararı 2026-09-16/17)

Blockchain sidecar yalnız *nasıl* imzalayacağını değil, **neyi imzalamayacağını** da bilir. Backend hangi transferin yapılacağına karar verir; backend, veritabanı ya da bir admin hesabı ele geçirilirse "hayır" diyebilecek tek bileşen imzalayan servistir (05 §3.3).

| Kural | Uygulama | Hata |
|---|---|---|
| **Sweep hedefi sabit** | `toHotWalletAddress` sidecar'ın kendi `HOT_WALLET_ADDRESS` değeriyle karşılaştırılır. Alan istekte kalır ki backend ile sidecar ayrışırsa gönderim **sessizce başka yere gitmek yerine** burada dursun | 400 `DESTINATION_NOT_ALLOWED` (kalıcı) |
| **Soğuk cüzdan hedefi sabit** | `toColdAddress` sidecar'ın `COLD_WALLET_ADDRESS` değeriyle karşılaştırılır; ayar yoksa konsolidasyon hiç yapılmaz | 400 `DESTINATION_NOT_ALLOWED` / `COLD_WALLET_NOT_CONFIGURED` |
| **Tek gönderim tavanı** | `MAX_SINGLE_TRANSFER_USDT` — payout ve iadeye uygulanır (satıcının/alıcının adresi sabitlenemez, tavan onların yolunu korur). Sweep ve soğuk konsolidasyon muaftır: hedefleri sabittir | 400 `TRANSFER_AMOUNT_ABOVE_LIMIT` |
| **Günlük çıkış tavanı** | `MAX_DAILY_OUTFLOW_USDT` — sıcak cüzdanın son 24 saatteki TRC-20 çıkış toplamı + bu gönderim. Toplam **zincirden** okunur (`/v1/accounts/{addr}/transactions/trc20?only_from=true&only_confirmed=true&min_timestamp=…`, allowlist kontratları, soğuk cüzdana gidenler hariç) ve sidecar'ın kendi henüz zincirde görünmeyen yayınları eklenir; yeniden başlatma sayacı sıfırlamaz. **Hedef (görev T203; proje sahibi kararı, 2026-12-27):** servisin cevabı aynı kalır, backend iki kanalda da satırı `FAILED` yapmaz, bekletir (§11.5) | 400 `DAILY_OUTFLOW_LIMIT_EXCEEDED` |
| **Depozitten iade 24 saatlik tavanı** (T172b — proje sahibi kararı 2026-10-23) | `DEPOSIT_REFUND_DAILY_LIMIT_USDT` — depozitten çıkan iadelerin (TRON'da `/api/transfer/refund`'un hepsi: servis depozit anahtarını istekteki indeksten kendisi türetir ve adresle karşılaştırır; istekte tavanı kapatacak bir tür alanı yoktur) son **kayan 24 saatteki** toplamı + bu iade; tavana eşit geçer. USDT ve USDC 1:1 (ikisi de 6 ondalık). Toplam zincirden okunamaz (her depozit ayrı adres), bu yüzden servisin kendi volume'ündeki defter dosyasında tutulur (`DEPOSIT_REFUND_LEDGER_DIR`, volume `skinora-tron-deposit-refunds`): kayıt **TRX harcanmadan ve imzadan önce** geçici dosya → fsync → yeniden adlandırma ile yazılır, yeniden başlatma sıfırlamaz. Pencereden çıkan giriş yalnız sayımdan düşer, dosyadan ancak **7 gün** sonra silinir (T172b doğrulaması S4-3): konak saati bir süre ileri sıçrayıp düzelirse sayılmış girişler kaybolmaz; ileri tarihli giriş gerçek saat onu geçene kadar sayılır (güvenli yön). Okuma-karşılaştırma-yazma tek kesintisiz adımdır — eşzamanlı iki iade aynı toplamı okuyamaz. Kayıt yalnız transfer **kesin olarak** ağa çıkmadıysa silinir (kurulamadı ya da enerji adımı transferden önce düştü); reddedilen/başarısız yayın sayılmaya devam eder (fail-closed). Aynı kimliğin yeniden denemesi yeni imza girişimidir ve yeniden sayılır | 503 `DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED` `deferred: true` — **bekler**: backend satırı `PENDING` tutar, deneme hakkı harcanmaz, `FAILED` olmaz; alarm `tron-deposit-refund-limit-refused` (kritik) |
| **Tek seferlik izin** (T172b — proje sahibi kararı 2026-10-23, modal) | **Tek seferlik izin (proje sahibi kararı 2026-10-23, modal):** tavanın üstüne çıkmanın tek yolu, operatörün **sunucuda** servis konteynerinde komutla yazdığı izindir (`docker exec <servis> node dist/cli/depositRefundPermit.js create --tx <BlockchainTransaction.Id> --to <alıcı> --amount <tutar> --by <operatör> --reason <gerekçe> [--hours ≤24]`). İzin ağ + iade kimliği + alıcı adresi + **tam tutar** (üst sınır değil — öneriyle kaydedildi ⚠: tutar satırda kesin bellidir; yazım hatası iadeyi bekletir, güvenli yön) + geçerlilik süresiyle (varsayılan ve en çok 24 sa) bağlıdır; tek kullanımlıktır (imzadan önce diske "kullanıldı" yazılır); izinli iade de 24 saatlik toplama yazılır, tavan başka iadelere açılmaz. İzin servisin kendi volume'ündedir (`deposit-refund-permits/`, izin başına bir dosya); **HTTP ucu yoktur** — backend ya da ağ üzerinden izin yaratılamaz. Oluşturma/görülme/kullanma/geri verme/süre dolma log + `…_deposit_refund_permits_total{event}`. Yalnız tavan aşımını geçer: ayar boşsa ya da defter bozuksa izin de işe yaramaz. İzin yalnız tavan aşılınca okunur; transfer kesin olarak ağa çıkmadıysa (kurulamadı, enerji adımı transferden önce düştü) izin geri verilir | izinsiz/uyuşmayan: yukarıdaki 503 `DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED` (bekler) |
| **Fail-closed** | Tavan ayarlanmamış ya da bozuksa payout/iade **yapılmaz** (sınırsız çalışmaz). Sabitlenen adres bozuksa sidecar hiç açılmaz. **T172b:** depozit iade tavanı boş/bozuksa ya da defter dizini yoksa/yazılamıyorsa/dosya okunamıyorsa servis açılır (izleme ve sweep sürer) ama hiçbir depozit iadesi imzalanmaz — bekler | 400 `TRANSFER_LIMIT_NOT_CONFIGURED`; T172b: 503 `DEPOSIT_REFUND_LIMIT_NOT_CONFIGURED` / `DEPOSIT_REFUND_LEDGER_UNAVAILABLE` (`deferred`) |
| **Geçmiş okunamazsa** | Günlük tavan değerlendirilemez: yeniden denenebilir hata döner (backend 1/5/15 dk sonra dener). Bu hata imzadan öncedir, gönderim damgasını boşaltır (T172t, #429). **Hedef (görev T203):** tavanda bekleyen satırda deneme hakkı harcamaz (§11.5). Geçmiş sayfa bütçesini aşarsa kalıcı hata — operatör bütçeyi ya da tavanı gözden geçirir | 502 `OUTFLOW_HISTORY_UNAVAILABLE` / 400 `OUTFLOW_HISTORY_INCOMPLETE` |

**Yeni ortam değişkenleri:** `COLD_WALLET_ADDRESS` (boş = konsolidasyon kapalı), `MAX_SINGLE_TRANSFER_USDT`, `MAX_DAILY_OUTFLOW_USDT` (ikisi de ondalık USDT, boş = payout/iade kapalı); T172b: `DEPOSIT_REFUND_DAILY_LIMIT_USDT` (ondalık USDT, `.env.example` 100, boş = depozit iadesi bekler) + `DEPOSIT_REFUND_LEDGER_DIR` (compose sabit verir). `HOT_WALLET_ADDRESS` zaten vardı; artık backend de aynı iki adresi okur (05 §3.3), böylece `.env` tek kaynaktır. Değer boyutlandırması `DEPLOY_RUNBOOK §C.3`.

#### 3.3b Admin onay kapısı — gönderim işi (T169, ⚠ PARA)

**Sahip kararı 2026-10-21:** test boyunca bütün ödemeler admin onayı gerektirir (11 T175: "otomatik ödeme kapıları kapalı başlıyor"). Kapı backend'dedir; imzalayan servisin kuralları (§3.3a) onaydan bağımsız olarak aynen uygulanır.

| Konu | Kural |
|---|---|
| **Ayar** | `outbound.auto_send_enabled` (06 §3.17; seed `false`, env'den doldurulamaz). Yalnız yapılandırılmış ve `true` okunan değer kapıyı açık sayar; satır yok, yapılandırılmamış ya da bozuksa kapı **kapalı** |
| **Tuttuğu türler** | `SELLER_PAYOUT` ve bütün iadeler (`BUYER_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `INCORRECT_AMOUNT_REFUND`, `LATE_PAYMENT_REFUND`). `SWEEP` ve `REFUND_FEE_SWEEP` (depozit → sıcak cüzdan) ile sıcak→soğuk aktarım beklemez: platformun kendi adresleri arası |
| **Tek gönderim noktası** | `OutgoingTransferDispatchJob` (dakikalık; `BroadcastAsync`'in tek çağıranı). Kapı kapalıyken onaysız satır aday sorgusuna girmez — gönderilmez, `RetryCount` artmaz, `FAILED` olmaz, parti yeri (`BatchSize` = 20) almaz |
| **Tur ortası kapatma** | İş, onaysız her ödeme/iade satırını açarken (göndermeden hemen önce) ayarı veritabanından **yeniden okur** (önbellek yok): tur sürerken kapı kapanırsa turda kalan onaysız satırlar gönderilmez. Kapanma anında imzalanmakta olan tek satır geri alınamaz. Kapalı → açık geçiş sonraki turda (≤ 1 dk) etkili olur |
| **Onay** | AD41 (07 §9.35) yalnız `BlockchainTransaction.ApprovedAt` / `ApprovedByAdminId` yazar ve `OUTBOUND_TRANSFER_APPROVED` audit satırını ekler; tutar ve alıcı değişmez, onay para göndermez. Satırı sonraki tur gönderir — kapı yokmuş gibi, aynı istekle |
| **Alarm** | Ethereum ücret "bekle" alarmı (§3.7.7, `FeeCapWaitAlarmMinutes`) onay bekleyen satırı saymaz; onaylanan satırın yaşı onay anından başlar |
| **Durdurma anahtarı (T172a)** | `outbound.dispatch_paused` (06 §3.17; seed `false`). `false` dışında okunan her değer — ve satırın yokluğu (T172a doğrulama S4-2, öneriyle kaydedildi — ⚠ PARA) — gönderim işini durdurur: **hiçbir** satır (onaylı ödeme/iade, sweep, toplama; her ağ) gönderilmez, deneme hakkı harcanmaz, `FAILED` olmaz. Tur başında ve her satırdan önce yeniden okunur. Onay işi sürer. Her tur durum `skinora_backend_outbound_dispatch_paused` göstergesine yazılır; 30 dk açık kalırsa `outbound-dispatch-paused` alarmı (S4-4). **Kapsamadığı:** Ethereum servisinin keeper'ı günlükteki zaten imzalanmış işlemleri yeniden yayınlar / ücret yükseltir (aynı nonce, ikinci ödeme yok — S4-3); AD39 elle aktarım. Kullanım: veritabanı geri yüklemesinden sonra imza servisleri kapatma aracının (07 §9.32) zincir okuması için açıkken — DEPLOY_RUNBOOK §N.8 |
| **Son denetim (T172t)** ⚠ PARA | `SELLER_PAYOUT` ve `BUYER_REFUND` satırı servise verilmeden hemen önce işlem, satır kilidi altında yeniden okunur (05 §3.3 "Ödeme / iade dışlaması"); geçerse `DispatchStartedAt` commit edilir. **Damganın geri alınması (kesin "imzalanmadı"), Ethereum:** `deferred` cevabı (servis günlüğü satır kimliğiyle tutar, imzalanmış kimliğe `deferred` demez); 400 — yalnız ilk denemede ve kod `IDEMPOTENCY_CONFLICT` / `TRANSFER_NONCE_CONFLICT` değilse. Öteki her cevapta (zaman aşımı, 5xx) damga kalır. **TRON:** aşağıdaki satır. İstek gövdesi ve cevap biçimi değişmedi |
| **TRON'da tek deneme (T172t, proje sahibi kararı 2026-12-27)** ⚠ PARA | TRON servisi satır kimliğini hatırlamaz: her çağrı yeni bir işlem imzalar. `SELLER_PAYOUT` ve bütün `*_REFUND` satırları yalnız **imzalanmadığı kesinse** yeniden denenir; damga o zaman silinir. Kesin sayılanlar: (1) servise bağlantı hiç kurulamadı (ad çözülemedi ya da TCP bağlantısı açılamadı); (2) `deferred: true`; (3) yalnız imzadan önce dönen kodlar: `Unauthorized`, `NETWORK_MISMATCH`, `INVALID_TRANSFER_REQUEST`, `HOT_WALLET_NOT_CONFIGURED`, `TOKEN_CONTRACT_NOT_CONFIGURED`, `INVALID_TRANSFER_AMOUNT`, `DELEGATION_NOT_WIRED`, `DEPOSIT_ADDRESS_MISMATCH`, `HD_WALLET_NOT_CONFIGURED`, `INVALID_DERIVATION_INDEX`, `HD_ROOT_NOT_MASTER`, `INVALID_MASTER_MNEMONIC`, `DERIVATION_FAILED`, `TRANSFER_LIMIT_NOT_CONFIGURED`, `TRANSFER_AMOUNT_ABOVE_LIMIT`, `DAILY_OUTFLOW_LIMIT_EXCEEDED`, `OUTFLOW_HISTORY_UNAVAILABLE`, `OUTFLOW_HISTORY_INCOMPLETE`, `DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED`, `DEPOSIT_REFUND_LIMIT_NOT_CONFIGURED`, `DEPOSIT_REFUND_LEDGER_UNAVAILABLE`, `SWEEPER_NOT_CONFIGURED`, `INVALID_FALLBACK_AMOUNT`, `FEE_ESTIMATE_HTTP_ERROR`, `FALLBACK_TRX_BUILD_FAILED`, `FALLBACK_TRX_BROADCAST_REJECTED`, `FALLBACK_TRX_BROADCAST_FAILED`, `DEPOSIT_ACTIVATION_NOT_CONFIRMED`, `DEPOSIT_TRANSFER_WOULD_REVERT`, `DELEGATION_AND_FALLBACK_FAILED`, `TRX_TOP_UP_NOT_CONFIRMED`, `TRANSFER_WINDOW_ELAPSED`, `TRANSFER_NO_PRIVATE_KEY`, `TRANSFER_BUILD_FAILED`. **Öteki her sonuç belirsizdir** — `TRANSFER_BROADCAST_REJECTED`, `TRANSFER_BROADCAST_FAILED`, `INTERNAL_ERROR`, bilinmeyen kod, boş gövde, zaman aşımı, yarıda kopan bağlantı, gönderim sırasında çökme (`DISPATCH_INTERRUPTED`): satır hemen `FAILED`, `TxHash` NULL, damga dolu, `TransferDispatchFailedEvent` bir kez; servise bir daha sorulmaz. Belirsiz iade depozit iade tavanına sayılmaya devam eder (§3.3c). **Serviste yeni kod eklenirse** varsayılan belirsizdir; listeye yalnız her fırlatıldığı yer imzadan önceyse eklenir (`SingleAttemptSends.NotSignedCodes`). Sweep'ler kapsam dışıdır |
| **Yeniden gönderme için zincir araması (T179)** ⚠ PARA | `POST /api/transfer/search { network, token, from, to, amount, sinceMs }` → `200 { matches: [{ txHash, blockTimestampMs }], solidBlockTimestampMs }`; gövde sözleşmesi `sidecar-blockchain/contracts/transfer-search/`, iki yanın testi aynı dosyaları okur. Salt okunur. Servis gönderen hesabın TRC-20 gönderimlerini `sinceMs`'ten itibaren **sonuna kadar** okur ve tam tutarda, aynı alıcıya giden başarılı gönderimleri döner. Liste kontrata göre süzülmez (`contract_address` gönderilmez; T179 doğrulama tur 2): satır, gönderildiği günkü kontratı kaydetmez, ayar sonradan değişmişse süzgeç gönderimi gizlerdi. Yalnız ayardaki **öteki** token'ın kontratı elenir; tanınmayan kontrat eşleşme sayılır (araç gereksiz reddedebilir, yanlış kabul etmez). Başka alıcının kaydı okunmadan atlanır; `solidBlockTimestampMs` cevabın hangi ana kadar tam olduğudur. Sayfa eksik, düğüm geride ya da cevap çözülemezse 502: hiçbir zaman "bulunamadı" denmez. Backend sahipli hash'leri kendisi düşer, cevap yoksa satırı açmaz (07 §9.37) **Ölçüldü (2026-12-29, gerçek uç, yalnız okur, 35 istek):** üç gerçek gönderim hash'iyle bulundu; tutar bir birim artınca ya da öteki token'la sorulunca eşleşme yok; geçmişi izin verilen sayfadan uzun hesapta `TRANSFER_SEARCH_UNREADABLE`; kesinleşmiş blok ~61 sn geride. TronGrid `min_timestamp`'i saniyeye **aşağı** yuvarlar: en çok bir saniye fazla okunur, gönderim atlanmaz. Dört parçaya bölünen okuma bütünüyle aynı 151 kaydı verdi. Bu ölçüm kontrat süzgeçli istekle yapıldı. **Kontratsız istek de ölçüldü (2026-12-29 ve 2026-12-30, bu kodun aramasıyla, ana ağ, yalnız okur):** aynı denemeler aynı sonucu verdi; 10 gönderen hesapta ve birden çok token gönderen 4 hesapta (2–10 token, en çok 279 kayıt, iki sayfa) süzgeçsiz liste süzgeçli listenin tamamını içeriyordu; okunamayan kayıt yok; dört parçalı okuma bütünle aynı. **Ölçülmedi:** zincirde gerçekten geri dönmüş satır |
| **Beklenen gönderen (T179)** ⚠ PARA | `POST /api/transfer/payout` isteğe bağlı `expectedFromAddress` alır: backend'in satıra damgayla birlikte yazdığı sıcak cüzdan. Servisin kendi cüzdanından farklıysa hiçbir şey imzalanmaz, 503 `HOT_WALLET_MISMATCH` + `deferred: true` döner; satır `PENDING` bekler, damga silinir. Alan yoksa denetim yapılmaz (backend'de cüzdan adresi tanımsız). Örnek `sidecar-blockchain/contracts/transfer-payout/request.json` |
| **Sweep sonrası alıcı iadesi (T220)** ⚠ PARA | İşlemin SWEEP satırı `CONFIRMED` ise TRON `BUYER_REFUND` satırı sıcak cüzdandan çıkar (`RefundSourceResolver`). İstek **`POST /api/transfer/payout`**'a gider: tek gönderim tavanı, sıcak cüzdanın 24 saatlik çıkış tavanı (`MAX_DAILY_OUTFLOW_USDT`; ödeme ile iade aynı toplamda) ve `expectedFromAddress` denetimi orada; T220'den eski servis de bu ucu bilir. İsteğe bağlı `transferType: "BUYER_REFUND"` yalnız servisin log etiketidir (örnek `contracts/transfer-payout/hot-wallet-refund.request.json`). Sweep `PENDING` / `DETECTED` ise iade bekler (`SWEEP_IN_FLIGHT`, deneme hakkı harcanmaz; bir saati aşarsa para alarmı `refund-waits-for-sweep`). Sweep yoksa ya da `FAILED` ise depozitten denenir: para oradaysa gider; belirsiz sweep aslında gitmişse depozit boştur, servis imzalamadan reddeder, satır `FAILED` + alarm olur; sıcak cüzdan tahminle ödeme yapmaz. Damga, tek deneme, sonucu belirsiz satır, onay kapısı, yaptırım, dondurma ve durdurma anahtarı satıcı ödemesindekiyle aynıdır. Depozit iade tavanına (§3.3c) sayılmaz. Tavan aşımı bugün satıcı ödemesindeki gibi `FAILED` + alarmdır; bekletme T203'te. Tutar ve kesinti değişmedi (§3.1a). Öteki iade türleri hep depozitten |

Prosedür (günlük onay, kapıyı açma/kapatma) DEPLOY_RUNBOOK §M.

#### 3.3c Depozitten iade günlük tavanı — gönderim işi (T169a, ⚠ PARA)

**Sahip kararı 2026-10-21:** depozit adresinden yapılan iadelerin günlük toplamı ağ başına 100 USDT'yi aşarsa aşan iade bekler (`FAILED` olmaz, deneme hakkı harcanmaz), alarm verir, ertesi gün ya da admin kararıyla devam eder. İmzalayan servislerin günlük tavanı (§3.3a) yalnız sıcak cüzdan çıkışını ölçüyordu; iade depozitten çıktığı için günde ne kadar iade gidebileceğini hiçbir şey sınırlamıyordu (DEFERRED_BACKLOG `DepositRefundDailyLimitUndecided`).

| Konu | Kural |
|---|---|
| **Ayar** | `blockchain.tron.deposit_refund_daily_limit_usdt`, `blockchain.ethereum.deposit_refund_daily_limit_usdt` (06 §3.17; seed **100**, yapılandırılmış — env'den doldurulmaz, admin AD9 ile değiştirir). Satır yok / bozuk / ≤ 0 → 100 okunur (tavan sessizce kalkmaz) |
| **Sayılan** | Gönderim işinin **depozitten** yaptığı iadeler: `BUYER_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `INCORRECT_AMOUNT_REFUND`, `LATE_PAYMENT_REFUND` — iki ağda da depozitten çıkanlar (`RefundSourceResolver` `Deposit`). Sıcak cüzdandan çıkan iade (sweep sonrası `BUYER_REFUND`; Ethereum T158, TRON T220), payout, sweep ve kesinti toplaması (`REFUND_FEE_SWEEP`) sayılmaz. Tutar = satırın `Amount`'ı (alıcıya giden net); USDC (yanlış token iadesi) 1:1 |
| **Pencere** | **Kayan 24 saat** (öneriyle kaydedildi — ⚠ PARA; servislerin sıcak cüzdan tavanı `OUTFLOW_WINDOW_MS` gibi): son 24 saatte `DepositRefundCountedAt` damgası almış, `FAILED` olmayan satırların toplamı. Gece yarısı sıfırlanmaz — "ertesi gün" = 24 saat önceki iadelerin pencereden çıkması |
| **Karar** | Gönderim işi depozit iadesini **yayından hemen önce** tartar: `kullanılan + Amount ≤ tavan` ise satıra `DepositRefundCountedAt = şimdi` yazılır ve gönderilir; değilse satır **bekler**: `PENDING` kalır, `RetryCount` artmaz, `NextAttemptAt = şimdi + 15 dk`, `ErrorMessage = DEPOSIT_REFUND_DAILY_LIMIT: …`, ilk beklemede `DepositRefundLimitHeldAt` yazılır. Tavana tam eşit geçer, bir sent üstü bekler. Tavandan büyük tek bir iade hiçbir zaman kendiliğinden geçmez |
| **Eşzamanlılık** | Tartı ve damga tek veritabanı işleminde, ağın `DepositRefundLimitLocks` satırını UPDATE ile kilitleyerek yapılır (06 §3.26; kilit işlem bitene kadar tutulur, öteki ağı etkilemez) ve **yayından önce** commit edilir: başka bir dağıtıcı (ikinci tur, ikinci makine) yolda olan iadeyi kullanılmış sayar. İşin `[DisableConcurrentExecution]` kilidi ilk katman olarak kalır. Daha önce kabul edilmiş (24 saat içinde damgalı) bir satırın yeniden denemesi kendini iki kez saymaz ve yer açmak için damgası silinmez |
| **Onay kapısıyla (§3.3b)** | Önce kapı: onay bekleyen satır tavana hiç tartılmaz. Onaylanan iade tavanı aşacaksa **bekler** — onay tavanı kaldırmaz (**proje sahibi kararı 2026-10-23, modal:** admin onayı tavanı aşma izni SAYILMAZ, ayrı serbest bırakma AD42 kalır). Tavanın üstüne çıkmak ayrı ve audit'li bir admin kararıdır: AD42 (07 §9.35) satıra `DepositRefundLimitReleasedAt` / `…ByAdminId` yazar, `NextAttemptAt`'i temizler; satır sonraki turda gider ve **toplama yine sayılır** |
| **Alarm** | İlk beklemede outbox `DepositRefundLimitHeldEvent` → bütün adminlere `ADMIN_PAYMENT_FAILURE` bildirimi (`ErrorCode = DEPOSIT_REFUND_DAILY_LIMIT:<ağ>:<tür>`, satır başına bir kez). Her turda ağ başına `skinora_backend_deposit_refund_limit_held_rows` / `_used_usdt` / `_limit_usdt` göstergeleri → Grafana `deposit-refund-daily-limit-held` (warning, bekleyen satır > 0). Bekleyen satır kuyruk takılma alarmlarına (`outbound-transfer-stuck`, `-backlog`) sayılmaz |
| **Admin ekranı** | S22 "Onay bekleyen ödemeler" panelinin altında "Günlük iade tavanı": ağ başına son 24 saat / tavan, bekleyen iadeler, "Tavanı aşarak gönder" (uyarılı onay penceresi). AD40 bu bilgiyi taşır |

**İkinci katman (T172b):** imza servisleri de aynı tavanı kendileri sayar (§3.3a, §3.7.6) — ele geçirilmiş ya da hatalı bir backend'in istediği depozit iadesi tavanı aşıyorsa imzalanmaz, satır bekler (DEFERRED_BACKLOG `DepositRefundLimitBackendOnly` ✅). AD42 serbest bırakması **imza servisinin** tavanını kaldırmaz: tavanın üstündeki iade için operatör ayrıca sunucuda tek seferlik izin yazar (§3.3a "Tek seferlik izin"). Prosedür DEPLOY_RUNBOOK §M.4, §D.

### 3.4 Monitoring ve Polling Stratejisi

**Aktif ödeme izleme (işlem devam ederken):**

| Parametre | Değer | Kaynak |
|-----------|-------|--------|
| Polling aralığı | Ödeme beklenirken (`SELLER_CONFIRMED`) 3 saniye; ödeme onaylandıktan sonra sweep'e kadar (`PAYMENT_RECEIVED`, `ITEM_DELIVERED`) 15 dakika | 05 §3.3 |
| Minimum onay | 20 blok (~60 saniye) | 05 §3.3 |
| İzlenen token | İşlemde belirlenen token — F8 hedefinde yalnız USDT (K2; bugünkü kodda USDT veya USDC, T166) | 02 §4.2 |
| İzleme yöntemi | TronGrid `trc20` transaction endpoint'i + aşağıdaki filtre/idempotency kuralları | |

**Aktif izlemenin yaşam döngüsü (T139) — kim kurar, kim durdurur:**

Yukarıdaki parametreler *nasıl* izlendiğini anlatır; aşağıdaki tablo *ne zaman* izlendiğini anlatır. Sidecar'ın `MonitorRegistry`'si bellek içidir ve tek doğru kaynak veritabanıdır (`PaymentAddress.MonitoringStatus`, 06 §3.7) — sidecar yeniden başlarsa kayıt kaybolur, dolayısıyla kurma işi tek seferlik bir olay değil, sürekli mutabakattır.

| Aşama | Tetikleyici | Mekanizma |
|---|---|---|
| **Kurma** | `ACCEPTED → SELLER_CONFIRMED` — deposit adresinin alıcıya ilk gösterildiği an (02 §2.2 adım 3), yani paranın gelebileceği ilk an | Geçişle **aynı** `SaveChanges` içinde outbox'a `PaymentMonitorStartRequestedEvent`; `PaymentMonitorStartDispatcher` `POST /api/monitor/start` çağırır |
| **Yeniden kurma** | Her dakika, koşulsuz | `EnsurePaymentMonitorJob` açık penceredeki her adresi, işlemin statüsünün gerektirdiği sıklıkla (`cadence`: `SELLER_CONFIRMED` → `PAYMENT`, sonrası → `HOLDING`) yeniden kurar; sidecar zaten izlenen bir adresin yalnız sıklığını günceller, imleç ve tekilleştirme durumu korunur. Ödeme onaylanan bir adres böylece en geç bir dakika içinde yavaş sıklığa geçer. Backend restart'ı, **sidecar restart'ını** ve düşen outbox teslimini tek mekanizmayla kapatır; `start` adres bazında idempotent olduğu için tekrar kurma cursor/dedup durumunu bozmaz |
| **Durdurma — devir** | İptal/timeout | `PostCancelMonitorStartDispatcher` gecikmeli izleyiciyi kurmadan **önce** aktif izleyiciyi durdurur. Devir bir kopyalama değil taşımadır: iki registry aynı adresi yoklarsa her biri kendi webhook'unu üretir |
| **Durdurma — pencere kapanışı** | Deposit sweep ile boşaldığında (`SWEEP` satırı `CONFIRMED`, 05 §3.3) **veya** işlem terminal statüye ulaştığında | `EnsurePaymentMonitorJob` `POST /api/monitor/stop` çağırır ve satırı `STOPPED` damgalar — damga yalnız sidecar onayladıysa yazılır |

> **`PAYMENT_RECEIVED` ve `ITEM_DELIVERED` bilinçli olarak izlemede kalır.** Ödeme onaylandığında durdurmak ucuz olurdu ama bu bölümün kendi tutar doğrulama tablosundaki *fazla tutar* kolunu ve 03 §5.5'in *ikinci ödeme* kolunu öldürür: ikisi de ödeme kabul edildikten **sonra** gelen bir transferi tarif eder ve onayda duran bir izleyici o transferi hiç görmez. Pencereyi kapatan şey işlemin ilerlemesi değil, **depozitin boşalmasıdır**.

> **Bu kararın ölçülmüş bedeli — eşzamanlı izleyici sayısı iki saatlik değil bir haftalık hacimle ölçeklenir (T139 doğrulaması, bulgu N1).** Yukarıdaki polling aralığı satırı 2026-10-02'ye kadar tek bir "3 saniye" değeri taşıyordu ve ödeme bacağını (30-120 dakika) tarif ediyormuş gibi okunuyordu, ama pencereyi kapatan sweep `SettlementVerifiedAt` damgalanmadan kuyruklanamaz ve `payout_settlement_days`'in **sert tabanı 7 gündür** (`SystemSettingsValidator.MinimumSettlementDays`, 02 §16.2). Yani her deposit adresi teslimattan sonra **bir hafta veya daha uzun süre** izlenir; 2026-10-02'ye kadar bu sürenin tamamı 3 saniyelik aktif kadansta yoklanıyordu (aşağıdaki "Kadans ikiye ayrıldı" paragrafı). Sonuç: aynı anda izlenen adres sayısı ≈ *bir haftalık* işlem hacmi, ve TronGrid istek hacmi bu sayıyla doğru orantılıdır (izleyici başına yoklama başına iki sorgu fazı). Bu, D3'ün kabul edilmiş bedelidir — pencereyi kısaltmak yukarıdaki iki kolu öldürür — ama **kapasite planlamasının girdisidir**: throughput artırılmadan önce `skinora_blockchain_active_monitors` sağlayıcının rate limit'ine karşı izlenmelidir.
>
> **Kadans ikiye ayrıldı (proje sahibi kararı 2026-10-02, `T139-ActiveMonitorQuotaAlarm`).** Tek 3 sn'lik kadansla bir adres (tick başına iki liste sorgusu) günde 2 × 28.800 = **57.600** istek harcıyordu; TronGrid'in ücretsiz planı ~**100.000**/gün (2026 raporu — TronGrid'in resmî sayfası 2026-09-08'den beri sabit sayı vermiyor ve "aynı hesabın anahtarları toplam kotayı paylaşabilir" diyor) ve adresler ~8 gün açık kaldığı için aynı anda ~2 işlem taşınıyordu. Pencere aynı kalıyor (D3'ün iki kolu yaşıyor), değişen yalnız sıklık: ödeme beklenirken 3 sn, onaylandıktan sonra 15 dk. Hesap: işlem başına ödeme aşaması en çok 30 dk (varsayılan timeout) = 600 tick × 2 = 1.200 istek, tutma penceresi 8 gün × 192 = 1.536 istek → günde D işlemde ≈ 2.736 × D istek; 100.000'lik bütçe ≈ **36 işlem/gün** (alarmın %80 eşiğinde ≈ 29). İptal edilen işlemlerin gecikmeli izleyicisi ayrıca ilk 24 saatte 30 sn'de yoklar (günde 5.760 istek) ve aynı bütçeden harcar; gerçek tavan iptal oranıyla düşer. Daha fazlası için plan büyütülür ya da kendi düğüm kullanılır (DEPLOY_RUNBOOK §B). Tutma aşamasında yeni bir transfer görülürse kesinlik kontrolleri (20 blok) tick'te sürer — fazla ödeme iadesi 15 dk beklemez.
>
> **Önleyici yarı kuruldu (2026-10-02):** `tron-quota-projection` (warning, `for: 15m`) ölçülen TronGrid istek hızını — son 1 saatin ortalaması, güne çevrilmiş — sidecar'ın açılışta yayımladığı `skinora_blockchain_trongrid_daily_request_budget` gauge'una böler ve oran 0,8'i geçince uyarır. Bütçe varsayılmaz, yapılandırılır (`TRONGRID_DAILY_REQUEST_BUDGET`, varsayılan 100.000; geçersiz değerle sidecar açılmaz). Sayılan istekler: `TronGridClient` (izleme listeleri, kesinlik) ve fetch tabanlı probların hepsi (gas tahmini, devretme planı, transfer durumu); TronWeb'in kendi kurduğu yayın çağrıları sayılmaz — giden transfer başına birkaç istek, %20'lik boşluğun içinde. Aşağıdaki 2026-08-29 paragrafı kuralın tarihçesidir.
>
> **Alarm bugün kısmen kuruldu ve eksik kalan yarısı ölçülmüş bir sebeple eksik (2026-08-29).** İki ayrı alarm sorulabilir ve ancak biri dış bilgi gerektirmeden yazılabilir. **Kotanın dolduğunu gözleyen** kural kuruldu — `tron-quota-rejections` (`error_type="http_429"` oranı > 0, `for: 2m`, severity `critical`): TronGrid'in kendi 429'u kotanın fiilen dolduğunun doğrudan kanıtıdır. **İzleyici sayısına dayalı ÖNLEYİCİ eşik yazılmadı**, çünkü sayı eşiği sağlayıcının istek bütçesini gerektirir ve **TronGrid bu bütçeyi yanıt başlığında döndürmez** (canlı probe: Nile `trc20` ucu 200 dönüyor, rate/quota başlığı yok). Ölçülmemiş bir bütçeden türetilen eşik, kurulduğu gün ölü doğan bir bekçi olurdu; eşik kapasite planlamasına ait kalıyor (`DEFERRED_BACKLOG` → `T139-ActiveMonitorQuotaAlarm`).
>
> **Gauge iki registry'yi birden sayar (T139 doğrulaması tur 2, bulgu N2).** `skinora_blockchain_active_monitors` aktif ödeme izleyicileri (T71) **ve** gecikmeli izleyicileri (T75) toplar; ikisi de aynı TronGrid bütçesinden harcadığı için kapasite planlamasının istediği sayı bu toplamdır. Daha önce iki registry aynı etiketsiz gauge'a ayrı ayrı `.set(size)` yazıyordu — yani yayınlanan değer toplam değil **en son yazan** registry'nin sayısıydı, ve birinin `shutdown()`'ı diğeri hâlâ yoklarken düz 0 yayınlıyordu. Yazım tek bir toplayıcıdan (`sidecar-blockchain/src/monitor/activeMonitorGauge.ts`) geçer; metrik adı ve etiket kümesi değişmediği için `integration-metrics` Grafana paneli dokunulmadan doğru sayıyı çizer.

**İzleme iki aşamalıdır:** Beklenen token sorgusu (birincil) ve yanlış token taraması (ikincil) ayrı çağrılardır.

**Aşama 1 — Beklenen token sorgusu (birincil):**

| Parametre | Değer | Amaç |
|-----------|-------|-------|
| `contract_address` | Beklenen token kontrat adresi (§3.3) | Yalnızca beklenen token transferlerini filtrele |
| `only_confirmed` | `true` | Yalnızca confirmed transaction'ları döndür |
| `limit` | `20` | Sayfa başına sonuç (MVP trafiğinde yeterli) |
| `order_by` | `block_timestamp,asc` | Eskiden yeniye — tarama ileri doğru okunur |
| `min_timestamp` | Bu aşamanın su işareti: işlenen en yeni kaydın `block_timestamp`'i (ilk yoklamada yok → adresin en eski kaydından başlar) | Her yoklama yalnız son işlenen bloktan itibaren okur |
| `fingerprint` | Yalnız aynı yoklamanın sonraki sayfası için | Yoklama son sayfaya kadar okur (yoklama başına en çok 5 sayfa) |

**Aşama 2 — Yanlış token taraması (ikincil):**

| Parametre | Değer | Amaç |
|-----------|-------|-------|
| `contract_address` | **Belirtilmez** (filtresiz) | Tüm TRC-20 transferlerini döndür |
| `only_confirmed` | `true` | Yalnızca confirmed |
| `limit` | `20` | Sayfa başına sonuç |
| `order_by` · `min_timestamp` · `fingerprint` | Aşama 1 ile aynı kural, **ayrı su işareti** (birincilden bağımsız) | Spam'le dolan adreste de yeni transfer görülür; daha yeni bir USDT kaydı eski spam'i gizlemez |

> **Neden su işareti, neden `fingerprint` değil (2026-10-03, backlog `MonitorCursorPagesBackward`).** T71'den beri izleyici cevaptaki `meta.fingerprint`'i saklayıp sonraki yoklamada geri gönderiyordu; bu tablo da onu "deterministic pagination" diye anlatıyordu. `fingerprint` aynı sorgunun **kendi sırasındaki** sonraki sayfasıdır ve TronGrid'in varsayılan sırası en yeni öncedir — yani imleç **eskiye** gidiyordu (Nile probu 2026-10-02: ilk sayfa 09-22, imleçle gelen ikinci sayfa 09-02). Bir aşamada 20'den fazla kayıt birikince izleyici eski sayfalara kayıyor, son sayfa imleç taşımadığı için hep o eski sayfayı istiyor ve yeni transferleri hiç görmüyordu. **Ölçülen TronGrid davranışı (Nile, 2026-10-03):** `order_by=block_timestamp,asc` eskiden yeniye döner ve `fingerprint` o sırada ileri gider; `min_timestamp` **dahildir ve saniyeye yuvarlanır** (T'deki kayıt `T+999` ile hâlâ gelir, `T+1000` ile gelmez); son sayfa — tam `limit` uzunlukta olsa bile — `fingerprint` taşımaz. Su işareti dahil olduğu için son işlenen blok her yoklamada bir kez daha okunur; tekrar okunan kayıt aşağıdaki idempotent işleme kuralıyla atlanır, o bloktan kayıt kaçmaz. Su işareti bir sayfanın **bütün kayıtları işlendikten sonra** ilerler: webhook yarıda düşerse o sayfa sonraki yoklamada yeniden okunur. Bir yoklama 5 sayfada durur, kalanı sonrakine bırakır (yeniden başlayan sidecar'ın uzun geçmişi ya da spam seli tick'i ve kotayı tek adrese bağlamasın diye); 5 sayfanın hepsi aynı saniyede kalırsa su işareti ilerleyemez, o durumda yalnız o sorgunun `fingerprint`'i saklanır ve sonraki yoklama oradan devam eder. Kod: `sidecar-blockchain/src/monitor/ForwardScan.ts` (aktif ve gecikmeli izleyici aynı taramayı kullanır).

Filtresiz sonuçtan, beklenen token kontratı dışında kalan transferler aşağıdaki kurala göre işlenir:

**Wrong-token işleme kuralı (spam/griefing koruması):**

| Koşul | Aksiyon |
|-------|---------|
| Token, desteklenen allowlist'te (USDT/USDC kontratları) ve beklenen tokenden farklı | `WRONG_TOKEN_INCOMING` → otomatik iade denemesi (§3.4 tutar doğrulama tablosu) |
| Token, desteklenen allowlist'te değil (bilinmeyen/spam token) | `SPAM_TOKEN_INCOMING` → ignore + log. Otomatik iade yapılmaz — TRX/Energy israfı önlenir. Admin dashboard'da görünür, manuel değerlendirme opsiyonel. |
| Transfer tutarı < minimum iade eşiği (2× gas fee) | Desteklenen token olsa bile iade yapılmaz — log + admin alert. Eşik çarpanı ağ başına bir ayardır (öneriyle kaydedildi — ⚠) — **uygulandı (T149):** TRON `min_refund_threshold_ratio`, Ethereum `blockchain.ethereum.min_refund_threshold_ratio` (06 §3.17) |

> **Gerekçe:** Deposit adresleri public olduğundan üçüncü taraflar spam/dust token gönderebilir. Tüm bilinmeyen token'ları otomatik refund'a sokmak TRX/Energy tüketir ve operasyonel DoS yüzeyi oluşturur. Yalnızca desteklenen token'lar (USDT/USDC) otomatik iade akışına girer. F8'de ödeme token'ı yalnız USDT olduğu için izin listesindeki "beklenenden farklı" token pratikte USDC'dir. Ethereum'un izin listesi aynı kuralı izler (§3.7.4).

**Deftere sığmayan bildirim (⚠ PARA; iki ağ, dört gelen yol: ödeme, yanlış token, sahte token, geç ödeme).** Gelen transferin değerleri zincirden gelir; sahte token'da hepsini token'ı yapan belirler. Satırın alamayacağı bir değer her denemede aynı hatayı verir. Bu yüzden backend böyle bir bildirimi kaydetmez, hata da (5xx) dönmez: cevap 200 ve `Invalid`'dir. 5xx yalnız "sonra yeniden dene" demektir; servis o bildirimi yineler ve arkasındaki ödemeler bekler.

| Değer | Kaydedilmeyen |
|---|---|
| Tutar | Sayı olarak okunamayan, eksi, ya da 6 basamağa yuvarlanınca 999.999.999.999,999999'u aşan. Tutar **kırpılmaz**, yerine başka sayı yazılmaz |
| Olay sırası | Eksi |
| Metinler | İşlem hash'i 100'den, gönderen ya da alıcı adresi 50'den, yazılacak token adresi 50'den uzun |

- Sınırlar tek yerdedir (`IncomingTransferLimits`) ve veritabanı modelinden okunur. Uyarı log'una ham tutar, token adresi, işlem hash'i ve neden yazılır.
- 6 basamaktan uzun kesir sığmama değildir: eskisi gibi 6 basamağa yuvarlanır. 0 tutar da kaydedilir.
- **Beklenen token'da** da kural aynıdır: `Invalid` alan ödemenin satırı yoktur, ardından gelen `payment-confirmed` `Unknown` alır, sipariş ödeme beklemeye devam eder. Bu sessiz kalmaz: Ethereum'da §11.4'teki para alarmı (T198), iki ağda da günlük defter mutabakatı (05 §3.3) farkı gösterir. Gerçek USDT'de bu büyüklükte bir transfer beklenmez.
- **TRON'da sahte token'ın basamak sayısı** (`token_info.decimals`) kontratın söylediğidir. 0–255 (kontratın döndürebileceği bütün değerler) aynen yazılır. Bunun dışındaki ya da okunamayan bir değerle, ya da ham tutar rakamlardan oluşan bir metin değilse, doğru tutar yazılamaz: o transfer bildirilmez, bir kez uyarı log'una yazılır, tarama sürer. Alan hiç yoksa eskisi gibi 6 sayılır. Beklenen token'da ve izin listesindeki token'larda kural değişmedi: okunamayan tutar bildirilmez, o adresin yoklaması yeniden denenir.

> **Not:** İki ayrı çağrı yerine tek filtresiz çağrı + uygulama tarafı ayrıştırma da teknik olarak mümkündür. Ancak ayrı çağrılar tercih edilir: birincil sorgu `contract_address` filtresiyle daha az veri döner ve daha hızlıdır; wrong-token taraması yalnızca ek güvenlik katmanıdır.

**Kayıt türü ön filtresi:** TronGrid `trc20` endpoint'i yalnızca TRC-20 transfer kayıtları değil, TRC-721 transfer ve authorization kayıtları da döndürebilir. Her iki aşamada da response'tan gelen kayıtlar eşleştirme mantığına girmeden önce `type` alanına göre filtrelenir: yalnızca `Transfer` türündeki kayıtlar işlenir. Authorization, Approval ve TRC-721 kayıtları skip edilir (log seviyesi: debug).

**İdempotent işleme kuralı:** Her iki aşamada da eşleşen transfer, `txid` + `event_index` (aynı transaction'da birden fazla TRC-20 event olabilir) bileşik anahtarıyla işlenir. Bu anahtar `BlockchainTransaction` tablosunda unique olarak saklanır (06 §3.8). Daha önce işlenmiş txid+event_index tekrar görülürse skip edilir. Final kabul formülü: `walletsolidity/gettransactioninfobyid` ile tx'in `blockNumber`'ı alınır, `walletsolidity/getnowblock` ile mevcut solid block yüksekliği alınır. `currentSolidBlock - txBlock >= 20` ise transfer kesinleşmiş sayılır → PAYMENT_RECEIVED state geçişi tetiklenir.

> **`event_index` çözüm kaynağı (WP10):** TronGrid'in `/v1/accounts/{address}/transactions/trc20` list endpoint'i `event_index` alanı **döndürmez** (canlı probe + resmi doküman ile doğrulandı — yalnız `transaction_id, token_info, block_timestamp, from, to, type, value`). Bu yüzden sidecar, list kaydını **`walletsolidity/gettransactioninfobyid`'nin `log[]` dizisindeki** ilgili `Transfer` log'una eşleyerek (kontrat + alıcı + `value`) gerçek on-chain log index'ini türetir; bu index `(txid, event_index)` bileşik anahtarını besler. `only_confirmed=true` kayıtlar solidleştiği için log'lar detection anında normalde erişilebilirdir (Nile ölçümü 2026-10-03: düğüm üç işlemin üçünü de onaylı listede görünmesinden 3–7 sn **önce** tanıyordu). Hiçbir log eşleşmezse index `0`'a düşülür — ama yalnız düğüm işlemi tanıyorsa (aşağıda). Backend `(TxHash, EventIndex)` UNIQUE indeksi aynı anahtarla gelen tekrarı engeller — **aynı transferin farklı index'le ikinci kez bildirilmesini engellemez**. Tekrar okumada index'in aynı çıkması sidecar'ın işidir (2026-10-03); sidecar belleğini kaybederse aynı transferi backend tanır (T220, son madde):
>
> - **Tekrar okuma.** Eşleşen log'ların hepsi zaten bildirilmişse kayıt onlardan biridir (su işaretinin bloğu yeniden okundu ya da aşama 2 aşama 1'in transferine rastladı) ve **bildirilmiş index** döner, kayıt atlanır. Eskiden bu durumda `0`'a düşülüyordu: log index'i 0 olmayan bir transfer (ör. bir kontrat üzerinden gelen ödeme) bir sonraki okumada `(txid, 0)` ile ikinci kez bildiriliyor, backend onu ikinci bir ödeme olarak kaydediyordu.
> - **Log sorgusu hata verirse** (`gettransactioninfobyid` 5xx / 429) yoklama o noktada kesilir, hiçbir şey bildirilmez ve su işareti ilerlemez; sonraki yoklama yeniden dener. Eskiden hata da boş liste sayılıp `0`'a düşülüyordu ve aynı ikinci bildirim sorgu düzelince doğuyordu. Hatasız dönen ama eşleşen log'u olmayan cevap, düğüm işlemi tanıyorsa `0` geri düşüşünü korur.
> - **Düğüm işlemi tanıyınca cevabı saklanır.** Tanınan işlemin cevabı `id` ve log'ların hepsiyle birlikte gelir (Nile ölçümü), yani son hâlidir: log'u eşleşmeyen standart dışı bir token beklemeye girmez, hemen `0` ile bildirilir. Bu cevap işlem + token başına izleyicinin ömrü boyunca saklanır ve o işlem için düğüme bir daha sorulmaz. Sebep: yük dengeli düğümlerin biri geride kalabilir; işlemi tanıyıp index 2'yle bildirdikten sonra geride kalan düğüm aynı işleme `{}` dönerse, eskiden tahmin yolu `0`'ı seçiyor ve aynı transfer ikinci kez bildiriliyordu (#333 doğrulaması, 2026-10-03). Backend kaydı yazıp cevap kaybolduysa (504) da aynı index yeniden bulunur, UNIQUE tekrarı reddeder. Yan kazanç: su işaretinin bloğu her yoklamada yeniden okunsa da log sorgusu bir kez yapılır.
> - **Düğüm işlemi henüz tanımıyorsa** (`gettransactioninfobyid` boş nesne `{}` döner, `id` yok) **yalnız o kayıt bekler**, en çok **2 dakika** (`LOG_WAIT_MS`, proje sahibi kararı 2026-10-03; süre işlem + token başına, ilk "tanımıyor" cevabından sayılır). Tarama sayfanın kalan kayıtlarını bildirmeye devam eder, sayfa sonunda su işareti o sayfanın önünde kalır ve sonraki yoklama kaydı yeniden dener; öbür aşama ve onay kontrolleri (`payment-confirmed`) de koşar (proje sahibi kararı 2026-10-04 — eskiden bekleme yoklamanın tamamını kesiyordu: arkadaki ödemeler ve zaten tespit edilmiş bir ödemenin onayı da bekliyordu, N bilinmeyen işlem N × 2 dk sürüyordu). Bekleme sırasında adres bir sonraki tick'te yeniden yoklanır — ödeme sonrası izlemede (`HOLDING`, 15 dk) ve gecikmeli izlemenin yavaş aşamalarında da; yoksa ikinci bakış süre dolduktan sonra gelirdi. Eskiden `{}` de boş liste sayılıp `0`'a düşülüyordu; log'lar sonraki yoklamada gelince aynı transfer gerçek index'iyle (ör. 2) ikinci kez bildiriliyor, backend ikinci bir ödeme kaydediyordu (`EventIndexFallbackDoubleReport`).
> - **2 dakika dolarsa** kayıt `0` ile bildirilir (uyarı log'u) ve bu tahmin, webhook gittikten sonra hatırlanır (gönderim başarısızsa hatırlanmaz; sonraki yoklama gerçek index'i bulabilir — backend kaydı yazıp cevap kaybolduysa satırı backend düzeltir, aşağıdaki son madde). Log'lar sonradan gelirse tahmin aynı değerdeki ilk log'a bağlanır ve o index bildirilmiş sayılır — **aynı izleyici** aynı transferi ikinci kez bildirmez.
> - **Tahminin kapattığı transferler bekletilir (T220, ⚠ PARA).** Bir işlemde index `0` tek anahtardır; tahmin onu aldıktan sonra aynı işlemin başka bir transferi (başka değer, başka token ya da eş ikinci transfer) düğüm işlemi hâlâ tanımıyorken bildirilemez. Eskiden atlanıyordu ve su işareti ilerlerse kayboluyordu. Şimdi **bekletilir** (`TransferHeldError`): su işareti o sayfanın önünde kalır, transfer adresin olağan sıklığında yeniden okunur, düğüm işlemi tanıyınca gerçek index'iyle bildirilir. Arkadan gelen transferler beklemez. Gerçek index'i `0` olan transfer, yerinde başka bir transferin tahmini olsa da bildirilir; yeri backend açar. Her durumda **hata log'u** ("Transfer HELD", transfer başına bir kez) ve `tron-incoming-transfer-held` alarmı. Sınır: aynı adreste bir sayfa dolusu (20) yeni transfer birikirse bekleyen transfer onların arkasını da bekletir.
> - **Tahmin sidecar belleği kaybolsa da tek satırdır (T220, ⚠ PARA; backlog `EventIndexGuessNotPersisted` ✅).** Bellek üç yolda kaybolur: sidecar yeniden başlar, iptal edilen işlemin adresi gecikmeli izleyiciye geçer, tahmin webhook'unu backend yazar ama cevabı kaybolur. Üçünde de transfer sonra gerçek index'iyle (ör. 2) gelir. Eskiden ikinci satır oluyor, ikinci ödeme ya da geç ödeme gibi iade istenebiliyordu.
>   - **Bildirim.** Dört gelen transfer bildirimi iki yeni alandan **birini** taşır: `eventIndexGuessed: true` (index tahmin) ya da `transactionTransfers: [{ eventIndex, amount }]` (index gerçek; işlemde bu adrese gelen aynı token ve tutardaki **bütün** transferler, kendisi dahil; 100'den çoksa gönderilmez). Ethereum bu alanları göndermez (index zincirin kendisindendir) ve kaydı değişmedi.
>   - **Kayıt (`IncomingTransferRecorder`).** Karar ve yazma, depozit satırının kilidi altında tek veritabanı işlemindedir; aynı anda gelen iki bildirim ikinci satırı yazamaz. Aynı depozit, tür, token ve tutardaki bir satırın index'i zincirin listesinde yoksa o satır tahmindir. Zincirdeki transfer kadar satır varsa, ya da bildirim satırı olmayan **ilk** eş transferse ve göndereni aynıysa, satır gerçek index'e **taşınır**; değilse yeni transferdir, kendi satırını alır. Aynı işlemdeki iki gerçek eş transfer böylece iki satır kalır.
>   - **Eski satırlar.** Satırda "tahmin" işareti yoktur, tanıma listeden yapılır; bu yüzden T220'den önce tahminle yazılmış satır da tanınır ve taşınır (yeni servis açılışta geçmişi yeniden okur). T220'den önce **zaten iki kez** yazılmış transferde iki satır da kalır, para alarmı çalar (DEPLOY_RUNBOOK §M.5).
>   - **Şüphede düşürülmez.** Tahmin, gerçek index'iyle kayıtlı eş bir transfer olabiliyorsa ya da `0` başka bir transferinse hiçbir şey yazılmaz: cevap **425** `TRANSFER_INDEX_NOT_KNOWN`, hata log'u ve para alarmı `incoming-transfer-index-unresolved` (değersiz token'da alarm yok). Servis transferi bekletir ve gerçek index'iyle yeniden bildirir. Gerçek index'i `0` olan transfer, yerindeki tahmini `1.000.000.000` ve üstüne kaydırıp yerine geçer; kaydırılan satır `(tx, 0)` onayıyla birlikte onaylanır ve gerçek index'i gelince ona taşınır.
>   - **Sürüm farkı.** Eski servis iki alanı da göndermez: backend eskisi gibi yalnız index'e bakar, aynı işlemde eş bir satır varsa hata log'u ve aynı para alarmı verir. Eski backend yeni alanları yok sayar. Kurulumda **önce backend** (DEPLOY_RUNBOOK §K.10).
>   - Bu yolların bildirimleri `sidecar-blockchain/contracts/webhook-sequences/*.json` dosyalarındadır: servis testi onları gerçek izleyiciyle üretir, backend testi aynı dosyaları gerçek SQL Server'a oynatıp satırları sayar.

**Gecikmeli ödeme izleme (iptal sonrası) — 05 §3.3 ile tutarlı:**

| Süre | Polling aralığı |
|------|----------------|
| İlk 24 saat | 30 saniye |
| 1-7 gün | 5 dakika |
| 7-30 gün | 1 saat |
| 30 gün sonra | İzleme durdurulur, admin alert |

**İptal sonrası izlemenin yeniden kurulması (T178, iki ağ):**

| Aşama | Mekanizma |
|---|---|
| **Her dakika** | `EnsurePostCancelMonitorJob`, penceresi süren her `POST_CANCEL_*` adresi için önce `POST /api/monitor/stop`, sonra `POST /api/monitor/post-cancel-start` çağırır (devirdeki çift). Durum ve bitişi satırdan gider; iptal anı onlardan geri hesaplanır |
| **Zaten izlenen adres** | Servis kaydı olduğu gibi bırakır: imleç geri sarılmaz, bildirilmiş transfer yeniden bildirilmez, sağlayıcıya istek gitmez |
| **Kaybolmuş kayıt** (servis yeniden başladı) | Adres yeniden okunur. Önceden bildirilen transferler aynı kimlikle bir kez daha gelir; backend tekrarı tanır |
| **Pencere bitti** | Adres yeniden kurulmaz. Servisin `STOPPED` bildirimi 10 dk beklenir; gelmediyse (servis o anda kapalıydı) iş `post-cancel-stop` çağırır ve onay gelince satırı `STOPPED` damgalar |
| **Servis cevap vermiyor** | O ağın adresleri o turda bırakılır (tur başına bir çağrı); öteki ağ etkilenmez |

Backend açılışında `PostCancelMonitorRecoveryHook` aynı kaydı bir kez hemen yapar. Yeniden başlatmanın istek bedeli DEPLOY_RUNBOOK §J.3'tedir.

> **Kayıt durumu (T172f, ⚠ PARA):** iptal sonrası izleyicinin bildirdiği geç ödeme (`payment.late_detected`) ve iki izleyicinin bildirdiği yanlış token (`payment.wrong_token`) yalnız kesinleşmiş transfer içindir (TRON `only_confirmed=true` listesi + solidity düğümünde olay çözümü; Ethereum yalnız `finalized` blok) ve ardından `payment.confirmed` gelmez. Backend bu satırları kayıt anında `CONFIRMED` yazar (TRON'da 20 onay tabanı, Ethereum'da 0 — bu yüklerde onay sayısı alanı yoktur, politikanın "bildirilmediyse 0" kuralı) — iade aynı birimde zaten kuyruğa giriyordu. Önceden `DETECTED`'da kalıyor, depozit mutabakatına girmiyordu (05 §3.3). Geç ödemeye `payment.confirmed` gönderilmesi çözüm değildir: o yol iptal edilmiş işlemde tutar doğrulamasını yeniden koşar.

**Tutar doğrulama (05 §3.3 ile tutarlı):**

| Senaryo | Aksiyon |
|---------|---------|
| Doğru tutar | Kabul → PAYMENT_RECEIVED state geçişi |
| Eksik tutar | Red → iade (gas fee düşülerek), timeout devam |
| Fazla tutar | Doğru tutar kabul + fazla iade (gas fee düşülerek) |
| Yanlış token (desteklenen) | Red → iade denemesi (gas fee düşülerek; USDT/USDC allowlist'te), başarısızsa admin alert |
| Spam/bilinmeyen token | Ignore + log → otomatik iade yapılmaz, admin dashboard'da görünür |

> **Not:** Yanlış token tespiti: izlenen adreste beklenen token dışında TRC-20 transfer tespit edildiğinde `BlockchainTransaction` kaydı `WRONG_TOKEN_INCOMING` type ile oluşturulur. `ActualTokenAddress` field'ında yanlış token'ın contract adresi saklanır. Otomatik iade denemesi `WRONG_TOKEN_REFUND` kaydı ile takip edilir (06 §3.8). **Broadcast'e giden token bu tek tipte satırın `Token` alanı değildir:** `Token` beklenen stablecoin'i tutar (06 §3.8 semantiği), oysa depozit adresinde duran ve iade edilecek olan `ActualTokenAddress`'tir; dispatcher kontratı sembole çevirip `/api/transfer/refund` gövdesine onu koyar. Çeviri yapılmazsa sidecar beklenen token'ın kontratını seçer ve transfer bakiye yokluğundan yayınlanamaz (2026-09-06 ölçümü).

| Minimum iade eşiği | İade tutarı < 2× gas fee ise iade yapılmaz — gas fee iadenin büyük kısmını yutar. Admin alert gönderilir, manuel değerlendirme (05 §3.3). Çarpan ağ başına ayardır (öneriyle kaydedildi — ⚠) — **uygulandı (T149)**, iadenin ağının çarpanı okunur. Eşik canlı ücret tahminini kullandığı için Ethereum'da yalnız tozu, TRON'da ~8,4–15,6 $ altındaki iadeleri engeller (T169a: ücret = platformun tam harcaması, §3.1a) |

> **İadenin ağ ücreti — reddedilen ödemelerin tamamında (proje sahibi kararı 2026-10-20 — ⚠ PARA; uygulandı T159a):** Yukarıdaki tablonun bütün iade satırlarında — eksik tutar, fazla tutarın fazlası, yanlış token, iptal sonrası gecikmeli ödeme, fazladan (çoklu) transfer — iadenin ağ ücreti iade edilen tutardan **her iki ağda** düşülür: `net = gelen tutar (fazla tutarda: gelen − beklenen) − gas`. `gas`, `BUYER_REFUND` ile aynı çözücüden gelir: depozitten alıcının iade adresine gönderilecek transferin (gönderilecek token ile — yanlış tokende gelen token) canlı tahmini; TRON'da §3.1a (hesap açma + enerji/yakma, canlı TRX/USDT), Ethereum'da §3.7.7 (token gas'ı imzacının gas limitiyle + depozitin yakıtı, canlı ETH/USDT — T154/T159a); tahmin alınamazsa ağın `refund_gas_fee_estimate` yedeği. En düşük iade eşiği aynı kararın üstünde çalışır: `net < gas × çarpan` (ağ başına, varsayılan 2) ya da `net < 0` → iade satırı yazılmaz, `REFUND_BLOCKED` admin uyarısı, para depozitte elle karara bekler. `AmountValidationService` iade satırına `Amount = net` ve `GasFee = gas` yazar (06 §3.8); servisler bu tutarı olduğu gibi gönderir (TRON `RefundService`, Ethereum `TransferService` — tutardan bir şey düşmezler). Olaylar ve bildirimler net tutarı ve düşülen ücreti taşır. Kesinti tahmini, **gelen transferin tutarıyla** yapılır — fazla tutarda fazlanın değil tüm gelen tutarın transferi fiyatlanır (`AmountValidationService.ResolveRefundGasFeeAsync` → `incoming.Amount`); gönderilen net tutardır (`BUYER_REFUND` ile aynı). Transferin gas'ı tutara bağlı olmadığından fark sonucu değiştirmez. *T159a'dan önce* bu satırlar brüt yazılıyor ve hiçbir katman düşmüyordu; gas'ı platform ödüyordu (T159 provası: Ethereum'da yanlış token ve geç ödeme iadeleri tam gitti). **Kesilen tutarın akıbeti (T160c, proje sahibi kararı 2026-10-21 — toplanır; öneriyle kaydedildi — ⚠ PARA):** zincir ücretini platform ödediği için kesilen `gas` depozitte token olarak kalır (yanlış tokende gelen token cinsinden). Satışın sweep'i, işlemin onaylanmış, depozitten çıkmış iadelerinin kesintisini (işlemin token'ında) taşır (`SWEEP.Amount = TotalAmount + Σ GasFee`, `RefundFeeRecovered`); kalanı — sweep'e ulaşmayan işlem, USDC kesintisi, sweep'ten sonra kesinleşen iade — `REFUND_FEE_SWEEP` ile `/api/transfer/sweep` ucundan toplanır, yalnız toplamanın canlı tahmini toplanacak tutardan küçükse (05 §3.3 "Sweep mekanizması"). İki ağın servisi bu transferi sweep gibi imzalar (sabit hedef: kendi sıcak cüzdanı); Ethereum servisi sweep'te USDC'ye de izin verir (§3.7.6). **Zararına toplama yapılmaz — proje sahibi kararı 2026-10-21:** tahmin toplanacak tutardan küçük değilse kalıntı depozitte kalır, 24 sa sonra yeniden fiyatlanır ve admin ekranında "hâlâ depozitlerde" görünür. **Platform harcamasının bildirimi (T160c düzeltme turu, ⚠ PARA):** muhasebe gideri transferin makbuz ücreti değil platformun harcamasıdır. TRON servisi `POST /api/transfer/sweep` ve `/refund` cevabına `platformSpendSun` ekler — bu çağrıda sıcak cüzdanın depozite gönderdiği TRX (hesap açma 1 SUN, yakma / Bandwidth takviyesi, sabit yedek) + o gönderimlerin `gettransactioninfobyid` `fee`'si (hesap açmada hesap oluşturma ücreti); `GET /api/transfer/status` cevabına işlem bloktayken `nativePriceUsdt` (TRX/USDT, 6 ondalık; fiyat 5 sn içinde gelmezse null). Ethereum servisi kesin durum cevabına `platformSpendWei` (depozit gönderimi: isteğin `fuel:<id>` yakıtının değeri — yakıt geri döndüyse 0 — + yakıt makbuzunun `gasUsed × effectiveGasPrice`'ı; kendi yakıtı yoksa `"0"`; sıcak cüzdan gönderimi: makbuz ücreti; günlükte olmayan hash: null) ve `nativePriceUsdt` (ETH/USDT) ekler (`sidecar-ethereum/contracts/transfer-status/`). Backend TRON değerini gönderimde, Ethereum değerini onayda yazar; USDT karşılığını onaydaki fiyatla bir kez hesaplar (06 §3.8 `PlatformNetworkCost`, `PlatformNetworkCostUsdt`).

> **Refund politikası (11 §F8 K9, 2026-10-17 — T110-K1'i tersine çevirir):** Reddedilen ödeme iadeleri (eksik tutar · fazla tutarın fazlası · yanlış token · iptal sonrası gecikmeli ödeme · fazladan transferler) **alıcının kabul anında o ağ için kaydettiği iade adresine** (`Transaction.BuyerRefundAddress`, 06 §3.5) gönderilir — gönderen adrese **değil**. Kabul edilmiş ödemenin iadesi (`BUYER_REFUND`) zaten bu adrese gidiyordu; artık iade ailesinin tamamı tek hedefe gider. Depozit adresi yalnız `SELLER_CONFIRMED`'dan sonra gösterildiği için depozite para geldiğinde iade adresi her zaman doludur. **İstisna (T147 doğrulaması):** T147'den önce oluşturulmuş ilanlar zaten bir TRON depozit adresi taşır; böyle bir ilan kabulden önce iptal edilirse ve adrese başıboş bir transfer gelirse alıcı iade adresi yoktur — iade gönderilmez, `REFUND_BLOCKED` (`RefundAddressMissing`) admin uyarısı çıkar ve karar admine kalır (elle).
>
> **Neden tersine döndü:** Eski kural ("iade, gönderim yapan kaynak adrese — standart blockchain iade pratiği") alıcının kendi cüzdanından ödediğini varsayıyordu ve borsadan ödeyen alıcıyı yalnız "Exchange'den gönderim yapmayın" uyarısıyla koruyordu. MASAK düzenlemesiyle alıcıların çoğu doğrudan bir Türk borsasından ödeyecek; borsanın gönderen adresi paylaşılan bir sıcak cüzdandır ve oraya dönen iade ya kaybolur ya da destek talebi ister. Uyarı bu alıcıya uygulanabilir bir yol bırakmıyordu. İade adresi alıcının kendisinin girdiği, biçim ve yaptırım kontrolünden geçmiş ve adres değişikliği korumasına (02 §12.3) tabi bir adrestir.
>
> **Uygulandı (T147).** `AmountValidationService` beş ret türünün (eksik tutar, fazla tutarın fazlası, çoklu/fazladan transfer, yanlış token, iptal sonrası gecikmeli ödeme) iade satırına `Transaction.BuyerRefundAddress`'i yazar; ücret tahmini de depozit → iade adresi transferini fiyatlar. Gelen transferin `FromAddress`'i yalnız gelen satırda ve olayların `SourceAddress` alanında kanıt olarak kalır; olaylar ve bildirim metinleri iadenin gittiği adresi (`RefundAddress`) gösterir. İşlemin iade adresi yoksa (normal akışta olamaz) iade gönderen adrese **düşmez**: iade satırı yazılmaz, `REFUND_BLOCKED` admin uyarısı (`RefundAddressMissing`) çıkar ve para depozitte elle karara bekler (öneriyle kaydedildi — ⚠). Ödeme ekranındaki "Exchange'den gönderim yapmayın" uyarısı arayüzle birlikte kalkar (02 §12.2, T156).

### 3.5 Hata Senaryoları ve Retry

| Hata | Aksiyon | Retry |
|------|---------|-------|
| TronGrid rate limit / key suspension (429) | İkinci TronGrid API key'e geç (§3.6), backoff uygula | Evet — exponential (5s, 15s, 45s) |
| TronGrid provider-wide outage (tüm key'ler başarısız) | MVP: bekleme + admin alert. Büyüme: alternatif sağlayıcıya geç (§3.6) | Evet — 3 deneme (3s, 10s, 30s), sonra bekleme |
| Transaction broadcast başarısız | Log + retry | Evet — 3 deneme (5s, 15s, 45s). TRON ödeme ve iadesinde **hayır**: sonuç belirsizdir (§3.3b "TRON'da tek deneme") |
| Yetersiz Energy/TRX | Admin alert — hot wallet'a TRX eklenmeli | Hayır — manuel müdahale sonrası retry |
| Transaction onaylanmadı (timeout) | Log + admin alert | Evet — belirli süre sonra tekrar kontrol |
| İade transferi başarısız | Exponential backoff (05 §3.3) | Evet — 3 deneme (1dk, 5dk, 15dk); TRON'da yalnız imzalanmadığı kesinse (§3.3b). Kesinti istisnası: ağ kesintideyse satır `PENDING` bekler, deneme hakkı harcanmaz, satır başına alarm yok (05 §3.3a) |
| Satıcıya ödeme başarısız | Exponential backoff (05 §3.3) | Evet — 3 deneme (1dk, 5dk, 15dk), sonra admin alert; TRON'da yalnız imzalanmadığı kesinse (§3.3b). Kesinti istisnası: ağ kesintideyse satır `PENDING` bekler, deneme hakkı harcanmaz, satır başına alarm yok (05 §3.3a) |
| Kontrat çağrısı revert | Log + hata analizi | Duruma göre — genelde hayır |

> **Okuma yolu (TronGrid `TronGridClient`) dayanıklılık uygulaması (WP10):** 429 / key-suspension (403) durumunda istek **anında** ikincil `TRON_API_KEY`'e geçer (ayrı rate-limit havuzu, §3.6) — backoff yok; yalnız her iki key de throttled olduğunda kısa, sınırlı exponential backoff uygulanır. 5xx sağlayıcı hatalarında aynı key üzerinde sınırlı retry yapılır (key değil, sağlayıcı bozuk). **Tasarım sapması:** Yukarıdaki `5s/15s/45s` şeması transfer/broadcast retry'ı için uygundur; aktif ödeme izleme **zaten `paymentPollingIntervalMs` (3 sn) aralığında yeniden poll** ettiğinden, tek bir isteği 45 sn'ye kadar bloke eden in-request backoff tüm monitor tick'ini durdururdu. Bu yüzden okuma yolunda backoff, poll aralığının çok altında tutulur (`TRONGRID_RETRY_BACKOFF_BASE_MS`/`_CAP_MS`, `TRONGRID_MAX_RETRIES`) ve kalıcı throttle bir sonraki tick'e bırakılır. Broadcast yolu (transfer/refund/payout) backend dispatch job'ı tarafından `5s/15s/45s` ile retry edilmeye devam eder — çift-retry olmaması için sidecar transfer yolu bu dayanıklılık katmanına dahil edilmedi.

### 3.6 Bağımlılık Riski — "Blockchain Erişilemezse Ne Olur?"

| Senaryo | Etki | Mitigasyon |
|---------|------|-----------|
| **TronGrid rate limit / key suspension** | İstekler reddedilir | İkinci TronGrid API key ile ayrı rate limit havuzu (MVP). Büyümede Ankr/GetBlock. |
| **TronGrid provider-wide outage** | Ödeme izleme durur, transfer yapılamaz | MVP: bekleme + admin alert (alternatif provider yok). Büyüme: Ankr/GetBlock veya self-hosted Tron full node. |
| **Tron ağı congestion** | Transaction'lar gecikmeli onaylanır, Energy maliyeti artar | Onay bekleme süresini dinamik uzat. Energy artışı admin alert tetikler. |
| **USDT kontratı bir ağda dondurulursa** | O ağda işlem yapılamaz | F8'de ödeme token'ı yalnız USDT olduğu için eski "USDC ile devam" yolu yoktur; yedek **diğer ağdır** (TRON donmuşsa Ethereum, tersi). O ağ için yeni işlem başlatma devre dışı, o ağdaki aktif işlemler admin alert (ağ başına sağlık dondurması, T148). |
| **Hot wallet compromise** | Fonlara yetkisiz erişim | Hot wallet limit mekanizması (05 §3.3) — operasyonel miktarda fon. Anomali tespitinde tüm giden transferler durdurulur. |
| **Master seed kaybı** | O ağın tüm türetilmiş adreslerine erişim kaybı (iki ağın tohumu ayrıdır, K7) | Her tohum için güvenli backup zorunlu. Recovery prosedürü ve geri yükleme provası T163'te. |

**Yedek node stratejisi (MVP sonrası):**

| Senaryo | MVP Fallback | Büyüme Fallback |
|---------|-------------|-----------------|
| **Rate limit / key suspension** | İkinci TronGrid API key (ayrı rate limit havuzu) | Ankr/GetBlock (ücretli, daha yüksek limit) |
| **Provider-wide outage** | Bekleme + admin alert — MVP'de alternatif provider yok | Ankr/GetBlock (farklı sağlayıcı) veya self-hosted Tron full node |

| Aşama | Strateji |
|-------|----------|
| MVP | TronGrid (primary) + ikinci TronGrid API key (rate limit fallback). Provider outage'de bekleme. |
| Büyüme | TronGrid + Ankr/GetBlock (hem rate limit hem outage fallback) |
| Ölçek | Self-hosted Tron full node (tam bağımsızlık) |

### 3.7 Ethereum (ERC-20) Entegrasyonu — F8 hedefi

> **Durum:** Bu bölüm **hedef sözleşmedir**; Ethereum servisinin **iskeleti T150'de yazıldı** (servis, anahtarlar, RPC istemcisi, `finalized` takibi, sağlık — aşağıda "T150 ✓" işaretli satırlar), izleme, gönderim, yakıt ve ücret T151–T154'tedir (ücret tahmini ve ETH kuru **T154'te yazıldı** — §3.7.7). Kaynak kararlar 11 §F8 K1–K9 ve T141 yönetici kararlarıdır (`(öneriyle kaydedildi — ⚠)` işaretliler). Kararla gelmeyen uygulama ayrıntıları — yakıtın bir bloğa girmesinin yeterli sayılması, imzalanan işlem tipleri (0 ve 2), giden işlemin `finalized`'da `CONFIRMED` kaydı, açılışta USDT ücret anahtarı kontrolü, kara liste için yayın öncesi `eth_call` simülasyonu — T141 yapımcı önerisidir (öneriyle kaydedildi — ⚠) (11 §F8 "Ethereum akış ayrıntıları"). Sağlayıcı seçimi, ücret tavanı, bekleme eşiği ve `finalized` gecikmesi gibi sayıları **T142 ölçtü** (2026-10-17; mainnet + Sepolia salt okuma, anahtarsız; komutlar, ham çıktılar ve UTC zamanları `TASK_REPORTS/T142_REPORT.md`'de). Ölçülen değer aşağıda ilgili satırda yazar; ölçümden çıkan öneriler (öneriyle kaydedildi — ⚠) işaretlidir (11 §F8 "Yönetici kararları — T142"). Anahtarlı sağlayıcıların sınırları hesap açmadan ölçülemedi, belgelerinden alındı; T150 anahtarlar gelince aynı probu koşar. Akışın her adımı TRON'daki karşılığıyla aynı iş kuralını izler (02 §4, 05 §3.3); farklar yalnız zincirin kendisinden doğar.

#### 3.7.1 Ağ, token ve sağlayıcı

| Konu | Karar | Kaynak / görev |
|---|---|---|
| Ağ | Ethereum mainnet, `chainId` **1**. Test ağı **Sepolia**, `chainId` **11155111** | K1; T152 |
| Token | USDT ERC-20, Tether kontratı `0xdAC17F958D2ee523a2206206994597C13D831ec7`, **6 ondalık** (zincirden okundu, T142). **Sepolia'da Tether'in resmî bir test token'ı yoktur** (Tether yalnız mainnet adresini yayımlar; WDK belgesi üçüncü taraf musluklara yönlendirir). Aave'nin Sepolia "USDT"si (`0xaA8E23Fb1079EA71e0a56F48a2aA51851D8433D0`, 6 ondalık) `transfer`'de `bool` **döndürür** — mainnet USDT'nin davranışını sınamaz. Bu yüzden T159, Tether kontratının Etherscan'de doğrulanmış kaynağından Sepolia'ya **kendi kopyasını** kurar (`bool` döndürmeyen `transfer`, kara liste ve ücret anahtarı aynen) ve adresini ayarlara yazar (öneriyle kaydedildi — ⚠). Yanlış token provası Circle'ın resmî Sepolia USDC'siyle yapılır: `0x1c7D4B196Cb0C7B01d743Fbc6116a902379C7238`, 6 ondalık (Circle belgesi + zincir) | K1, K2; T142, T159 |
| USDT'nin zincir davranışı | **Zincirden okundu (T142, blok 26.214.908):** `transfer` dönüş verisi **boş** (0 bayt; USDC 32 baytlık `true` döndürür) — başarı yalnız makbuzun `status = 1` olması ve `Transfer` log'uyla anlaşılır. Ücret anahtarı kapalı: `basisPointsRate = 0`, `maximumFee = 0`; kontrat yayımlandığından beri hiç `Params` olayı yok (ücret hiç açılmadı). `paused = false` (hiç `Pause` olayı yok), `deprecated = false`, `upgradedAddress = 0`. Kara liste: `isBlackListed(address)` okunabilir; 3.173 `AddedBlackList` olayı var. **Kara liste yalnız göndereni denetler:** kara listedeki adresten transfer düşer (revert), kara listedeki adrese transfer **başarılı olur** ve para orada donar (USDC ise iki yönde de düşer). Servis açılışta ücret anahtarının kapalı olduğunu, `deprecated == false` ve `paused == false` olduğunu doğrular ve **her gönderimden önce aynı kontrolü tekrarlar** (ya da `Params` / `Deprecate` / `Pause` olaylarını izler) (öneriyle kaydedildi — ⚠); alıcı tarafının kara liste kontrolü §3.7.6 | T142, T151, T152 **T151 ✓ (izleme tarafı):** `src/token/UsdtStatus.ts` dört anahtarı (`basisPointsRate`, `maximumFee`, `paused`, `deprecated`) `finalized` blokta açılışta (ilk okuma `finalized` baş okunmadan düşerse durum `unknown` iken 15 saniyede bir yeniden denenir — yeniden başlatma ~10 dk kapalı kalmaz; T151 doğrulaması) ve sonra 10 dakikada bir okur (`ETHEREUM_USDT_STATUS_INTERVAL_MS`); biri açıksa ya da hiç okunamadıysa servis `acceptsPayments: false` yayınlar, `skinora_ethereum_usdt_status_ok` 0 olur ve `ethereum-usdt-status` alarmı çalar. Okuma bir kez başarılı olduktan sonraki geçici okuma hatası son bilinen durumu korur. Gönderim öncesi tekrar T152'de; okuma `readUsdtSwitches` olarak paylaşılır |
| Kütüphane | `ethers` **6.17.0** (TRON servisinin ağacındaki sürüm, `package.json`'da birebir sabit) — anahtar, adres (EIP-55), ileride imza. **JSON-RPC okumaları `ethers` sağlayıcılarıyla değil, kendi ince `fetch` istemcisiyle** (`sidecar-ethereum/src/rpc/RpcClient.ts`, öneriyle kaydedildi — ⚠): `FallbackProvider` çoğunluk oyuyla cevaplar ve hangi sağlayıcının cevap verdiğini gizler, `JsonRpcProvider` istekleri toplu (batch) gönderir ve ağı kendi yoklar; burada gereken kurallar (taşıma hatasında yedeğe geçiş, açık blok numarası, sağlayıcı başına sınır) görünür ve test edilebilir olmalı. Bağımlılık yüzeyi `ethers` ile sınırlı kaldı | T150 ✓ |
| RPC sağlayıcısı | **Birincil + yedek** JSON-RPC sağlayıcısı. Her okuma açık bir blok numarasıyla yapılır (`latest` değil); yedeğe geçiş TRON'daki ikinci anahtar kuralının eşidir. **Birincil Alchemy (Free)**, iki ağda da (öneriyle kaydedildi — ⚠). **Yedek, ağa göre ayrıdır.** **Deneme ağı (Sepolia): Ankr (Freemium, ücretsiz)**; 29 Kasım 2026'da deneme yayınında Chainstack Developer'ın yerine geçti, çünkü Chainstack'in ücretsiz planı geçmiş blokları yeterince geriye okuyamıyordu. **Canlı ağ (mainnet): yedek canlıya çıkarken seçilir, geçmiş blok okuması önce ölçülür** (öneriyle kaydedildi — ⚠). Yedek yalnız birincil hata verince istek alır. Skinora yükünde birincil ücretsiz planla yeter: mainnet (30 sn yoklama) + Sepolia ≈ Alchemy'de ayda 18,5 M CU (kota 30 M). Ücretsiz plan aşılırsa Alchemy'nin kullandıkça öde planı bu yükte ayda ~10 $ tutar. Anahtarsız PublicNode yalnız yerel geliştirmede kullanılır, üretimde kullanılmaz (yalnız son ~127 bloğun durumunu okur, eski aralıkta 403 döner). Ölçülen sınırlar §3.7.4 "Sorgu" satırında | T142, T150 **Uygulandı (T150):** istemci önce birincile sorar; taşıma hatasında (bağlantı, zaman aşımı, HTTP 429/5xx, `-32005`, arşiv reddi) o sağlayıcı 30 sn atlanır ve yedek cevap verir; istek hakkındaki JSON-RPC cevabı (ör. `execution reverted`) yedeğe taşınmaz. `eth_chainId`'si yapılandırılmış zincir olmayan sağlayıcı hiç kullanılmaz. Durum okumaları (`eth_getBalance`, `eth_call`, `eth_getLogs`) yalnız açık blok numarası alır; etiket yalnız `finalized` / `latest` başlığını öğrenmek için kullanılır. URL'ler (API anahtarı içinde) yalnız sunucu adıyla log'lanır. **Anahtarlı uçların probu koşulamadı** — hesap/anahtar yok (öneriyle kaydedildi — ⚠, T158/T169'a devredildi); istemci 2026-10-18 09:30 UTC'de anahtarsız Sepolia uçlarında (PublicNode, ölü birincil → yedeğe geçiş) canlı denendi: 200 bloktaki 615 USDC transferi, 1.621 adreslik alıcı listesi iki parçaya bölünerek aynı 615 log olarak döndü |

#### 3.7.2 Servis, anahtarlar ve cüzdanlar (K7)

| Konu | Karar |
|---|---|
| Servis | Ayrı bir Node.js servisi, **kendi konteynerinde**. İmza anahtarları yalnız bu serviste bulunur; iç anahtarsız açılmaz (05 §3.4) **Uygulandı (T150):** `sidecar-ethereum/` → `skinora-ethereum-sidecar` (port 5300, compose profili `ethereum`). İç anahtar yoksa ya da 32 karakterden kısaysa, tohum yoksa ya da birincil RPC tanımlı değilse açılmaz. Tohum, sıcak ve yakıt cüzdanı anahtarları Docker secret (`/run/secrets/ethereum_*`), yalnız bu servise. Yakıt anahtarı sıcak anahtardan farklı ve sıcak/soğuk adresi kontrol etmiyor olmalı; sıcak anahtar `ETHEREUM_HOT_WALLET_ADDRESS`'i kontrol etmeli — aksi hâlde açılmaz |
| Depozit tohumu | **Ayrı kök tohum** — kendi mnemonic'i, kendi Docker secret'ı, kendi çevrimdışı yedeği. TRON tohumu bu servise hiç girmez, bu tohum TRON servisine hiç girmez (K7) |
| Türetme yolu | `m/44'/60'/0'/0/{index}`, BIP-32 kök düğümünden (derinlik 0, §3.2 notu); indeks Ethereum'a özel sayar ve monoton artar (06 §3.7, `(Network, HdWalletIndex)` tekil). Bilinen-cevap vektörleri T143'te bağımsız bir uygulamadan üretildi (indeks 0–4, 1.000.000, 2^31 − 1; kaynak ve yöntem `sidecar-blockchain/src/wallet/HdWalletService.test.ts`) — Ethereum servisi (T150) kendi türetmesini aynı vektörlerle sınar **Uygulandı (T150):** servis aynı yedi vektörü kendi üretim yolundan (`EthereumHdWallet.derive` / `deriveSigner`) geçirir; kök düğümü TRON servisiyle bayt bayt aynı `hdRoot.ts` kurar (iki imaj ayrı dizinden kurulduğu için kopya, eşlik testi sabitler); kök düğüm kontrolü (`HD_ROOT_NOT_MASTER`) iki serviste de servis üzerinden testli |
| Sıcak cüzdan | Payout ve soğuk aktarımın kaynağı; adresi deployment yapılandırmasıdır, admin ayarı değildir (05 §3.3 "Platform adresleri" kuralının Ethereum eşi) |
| Soğuk cüzdan | Çevrimdışı; adresi deployment yapılandırması; hedef sabitlenir (§3.7.6) |
| Yakıt cüzdanı | Depozitlere gas için ETH gönderen ayrı cüzdan. **Kendi anahtarı vardır, sıcak cüzdanın anahtarından ayrıdır** (öneriyle kaydedildi — ⚠) — yakıt anahtarını ele geçiren kişi yalnız küçük ETH tutarlarını ve yalnız servisin kendi depozitlerine gönderebilir (§3.7.5) |
| Servisin cüzdanları (admin ekranı, T157) | `POST /api/wallet/platform { network }` → `{ hotWalletAddress, fuelWalletAddress, coldWalletAddress }` (EIP-55 ya da `null`). Yakıt cüzdanının adresi **anahtardan türer**, hiçbir yapılandırmada yazılmaz; admin panelinin bunu (ve yakıtı ETH ile doldururken operatörün göndereceği adresi) servisten alması gerekir, başlangıç log'undan kopyalanmasına bırakılmaz. Backend aynı cevapla kendi `ETHEREUM_HOT_WALLET_ADDRESS` ayarını imza anahtarının adresiyle karşılaştırır; farklıysa panel uyarır (07 §9.33). Sözleşme dosyası `sidecar-ethereum/contracts/platform-wallets/response.json` — servis ve backend testi aynı dosyayı okur. Salt okunur; anahtar sızmaz |
| Neden ayrı tohum | Bir servisteki sızıntı yalnız o ağı açar. Yanlış EVM ağına gelen paranın kurtarılması (§3.0 "Yanlış ağ") Ethereum tohumuyla yapılır ve TRON anahtarlarına dokunmaz. Bedel: iki çevrimdışı yedek, iki geri yükleme provası (T163) |

#### 3.7.3 Depozit adresi (K6)

- Her işlem için Ethereum tohumundan sıradan bir HD adresi türetilir. **İşlem başınadır** (öneriyle kaydedildi — ⚠) (11 §F8 "(b)"): kullanıcı başına sabit adres borsaların 2 ondalıkla gönderdiği tutarda ödemeyi işleme bağlamayı bozar, geç ödemeyi belirsizleştirir ve birkaç işlemin 8 günlük bekleyişini tek adreste karıştırır.
- Akıllı kontrat **kullanılmaz** (CREATE2, EIP-7702, `permit` yok — K6). Depozit sıradan bir hesaptır; aynı anahtar her EVM ağında aynı adresi kontrol eder, bu yüzden yanlış EVM ağına gelen para kurtarılabilir kalır.
- Depozit adresi alıcıya `SELLER_CONFIRMED`'dan sonra gösterilir (02 §2.2 adım 3) — TRON'la aynı.

#### 3.7.4 Ödeme izleme ve kabul (K5)

> **Pazar yeri:** okuma ilerlemesini bildiren uç §11.4 (T198 ile kodda), bakiye mutabakatının sıklığı ve kota hesabı §11.6.

| Konu | Karar |
|---|---|
| Sorgu | Tek bir `eth_getLogs` çağrısı, token kontratlarının `Transfer(address,address,uint256)` olayını **alıcı adresi aktif depozitlerden biri olan** kayıtlara süzerek tüm aktif depozitleri birlikte okur (adres başına ayrı sorgu yok). **Ölçülen sınırlar (T142):** (1) **Adres listesi tek sorguda en çok 1.000** — geth'in varsayılan `LogQueryLimit`'i; mainnet PublicNode 5.000'i hata ile reddetti (Sepolia PublicNode 5.000'i kabul etti), Tenderly Sepolia'da 5.000'lik listeyle **hata vermeden eksik** döndü (aynı 20 gerçek adres için 1.569 yerine 622 log, iki kez tekrarlandı). Liste 1.000'i aşarsa en çok 1.000'lik parçalara bölünür. (2) **Blok aralığı sağlayıcı başına bir ayardır:** Alchemy Free 10 blok, Chainstack Developer 100 blok (belgeleri); anahtarsız uçlarda dRPC ~100, 1RPC 50, PublicNode 8.000 (geçmişte en çok ~8–9 bin blok geriye) ölçüldü. Aralık sınırı aşarsa parçalara bölünür. (3) Sonuç sayısı da sınırlıdır (Tenderly 20.000, Infura 10.000) — sınır hatası alan parça yarıya bölünüp yeniden sorulur. `finalized` her epoch'ta 32 blok ilerlediği için olağan bir yoklama 32 blokluk tek aralık okur **Uygulandı (T151):** `sidecar-ethereum/src/monitor/PaymentScanner.ts` — aralık başına iki sorgu: (1) kontrat filtresiz `Transfer`, `topic2` = izlenen depozitler (beklenen token, izin listesindeki yanlış token ve spam tek sorguda; ERC-721 `Transfer` dört konulu olduğu için atlanır); (2) USDT/USDC kontratlarından `topic1` = depozitler (depozitten çıkan transferler — bildirilmez, yalnız mutabakatta sayılır). **Adressiz sorgu her sağlayıcıda açık değil (T151 canlı probu, 2026-10-18 12:45 UTC, Sepolia, anahtarsız):** PublicNode adressiz `eth_getLogs`'u `-32701 Please specify an address` ile reddetti; dRPC, Tenderly ve 1RPC aynı 10 blokta aynı 87 log'u (21'i USDC, 23 kontrat) döndürdü. Sağlayıcı reddederse (1) aynı alıcı listesiyle yalnız USDT/USDC kontratlarına daraltılır: ödeme ve yanlış token yine görülür, o aralıkta yalnız spam görünmez (`skinora_ethereum_monitor_spam_scan_unavailable_total` + uyarı). Alchemy ve Chainstack anahtarsız denenemedi — anahtarlı prob T158/T169. Bölme kuralları T150 istemcisinden; sahte zincir testleri 1.500 depozit + 10 blokluk aralıkla ve sonuç sınırı yarılamasıyla koşar |
| İmleç | İleri giden **blok** imleci: yalnız son işlenen bloktan sonrası okunur. İmleç, bir aralığın bütün kayıtları işlendikten sonra ilerler (TRON'daki su işareti kuralının eşi, §3.4) **Uygulandı (T151):** imleç bir aralığın bütün olayları teslim edilince (ya da backend 4xx ile kalıcı reddedince) ilerler; RPC hatası ya da yeniden denenebilir webhook hatası (5xx/408/429/bağlantı) aralığı bir sonraki tikte yeniden okutur, teslim edilmiş olaylar bellekteki `(txHash, logIndex)` kümesiyle atlanır. Geride kalan sağlayıcıdan gelen daha eski `finalized` başı imleci geri almaz. **Başlangıç bloğu:** bellek yeniden başlatmada kaybolur ve backend açık adresleri dakikada bir yeniden kurar; bu yüzden servis açıldıktan sonraki 5 dakikada (`ETHEREUM_MONITOR_REARM_WINDOW_MS`) kurulan, HOLDING ya da post-cancel adres `ETHEREUM_MONITOR_RESTART_LOOKBACK_BLOCKS` (7.200 ≈ 24 sa) geri okunur (tik başına en çok 500 blok, tempolu); taze PAYMENT depozitinin bakiyesi `finalized` blokta okunur — sıfırsa oradan başlar, değilse aynı mesafe geri okunur. Aktif → post-cancel devri okunmuş durumu taşır (10 dk saklanır). Geri okumadan eski bir transfer log yolunda bulunmaz (öneriyle kaydedildi — ⚠, 11 §F8 "T151 kararları") **Uygulandı (T158 — kalıcı başlangıç bloğu, ⚠ PARA):** `POST /api/wallet/derive` cevabı servisin o an okuduğu son `finalized` bloğu `watchFromBlock` (ondalık metin) olarak verir; henüz baş okunmadıysa 502 `FINALIZED_HEAD_UNAVAILABLE` (ayırıcı sonraki turda dener). Backend onu `PaymentAddress.MonitorFromBlock`'a yazar ve her izleme başlatmasında (dakikalık yeniden kurma, ödeme penceresi açılışı, iptal sonrası devir, açılış kurtarması) `watchFromBlock` olarak geri gönderir. Adres o yanıtla ilk kez gösterildiği için bu bloğa kadar ona para gelemez: servis depoziti `watchFromBlock + 1`'den itibaren okur ve mutabakat tabanını o blokta **sıfır** bakiye olarak kurar — kesinti 7.200 bloğu aşsa da ödeme log yolunda bulunur, sağlayıcının sakladığı bir transfer de ilk mutabakatta uyuşmazlık verir (canlandıran test: `PaymentScanner.outage.test.ts` — türetme 1.000. blokta, ödeme ~1.010, 10.000 blokluk kesinti; kontrol testleri aynı hikâyeyi başlangıç bloğu olmadan koşar ve ödemeyi görmez). Baş başlangıç bloğunun gerisindeyse (geride kalan sağlayıcı) başa indirilir. Başlangıç bloğu olmayan (T158 öncesi) depozitlere yukarıdaki geri okuma kuralı uygulanır. **İki şerit (T158 düzeltme turu, yönetici kararı, ⚠ PARA):** backend yeniden başlatmadan sonra her depoziti türetildiği bloktan yeniden kurar (iptal sonrası depozitte 30 güne kadar geri); tek şeritte eskiden yeniye okunan bu geçmiş taze ödemeyi bitene kadar bekletiyordu (ölçüm: 8 günlük HOLDING depozit varken ~24 dk, tempolu ~52 dk; 30 günlük iptal sonrası depozit varken ~1,7 sa, tempolu ~3,5 sa → ödeme zaman aşımı → yanlış iptal). Artık her depozitin blokları ikiye ayrılır: **canlı şerit** T158 öncesi kuralın başlatacağı yerden (yeniden kurulan depozitte başlatma bloğunun 7.200 blok gerisi, taze depozitte kendi başlangıç bloğu; hiçbir zaman başlangıç bloğundan önce değil) her tikte, normal geri okuma bütçesiyle okunur — bütçeye sığan kısa boşluklar önce, tik aralığının en çok %90'ı (`LIVE_TICK_SHARE`); **tarih şeridi** başlangıç bloğundan canlı şeridin başladığı yere kadar olan geçmişi tikte kalan blok bütçesiyle ve tik aralığının yalnız ilk yarısında (`HISTORY_TICK_SHARE`) arka planda okur — hız bütçesinin geri kalanı baş okuması, saatlik mutabakat ve backend'in bakiye istekleri için boş kalır. İki şerit aynı `(txHash, logIndex)` kümesini kullanır (çift bildirim yok); sıfır taban başlangıç bloğunda kalır ve mutabakat bir depoziti ancak tarih şeridi bitince karşılaştırır (`contiguousThrough`). Ölçüm (aynı hikâyeler, `PaymentScanner.lanes.test.ts`): taze ödeme her durumda 15 sn'de (T158 öncesi kuralla 15 sn, tempolu geri okuma sürerken 30 sn). Bedel artık her yeniden başlatmada taze ödemeye değil, yalnız arka plan geçmiş okumasına düşer: 30 günlük depozitin geçmişi tempolu (200 CU/s, 10 blokluk aralık) ~7,4 sa, 8 günlük ~1,9 sa sürer; o sürede o depozitin eski geçmişindeki bir geç ödeme o kadar geç bildirilir ve depozit mutabakata girmez (`skinora_ethereum_monitor_history_deposits`). Yeniden kurma, kaydın ilk kurulumunda olmayan ya da daha erken bir başlangıç bloğu getirirse kayıt onu alır (daha geç blok kayıt ilerletmez — blok atlatabilirdi) ve tarih şeridi o bloğa kadar uzar; sıfır taban, mutabakat henüz bir okuma almadıysa o bloğa taşınır. **Webhook 401** (T158 (j)): backend'in imzayı reddetmesi (sır uyuşmazlığı) artık yeniden denenebilir — aralık geçilmez, olay düşürülmez; `skinora_ethereum_webhook_rejected_total{status}` ve `ethereum-webhook-signature-refused` alarmı |
| Kabul | Yalnız **`finalized`** bloklar okunur (~15 dk). Kısa yol (birkaç blok onayı) yoktur (K5). Kesinleşmiş blokta görülen transfer doğrudan `CONFIRMED` sayılır; bu yüzden reorg, kabul edilmiş bir ödemeyi geri alamaz. **Ölçülen gecikme (T142, 2026-10-17, 20 örnek, 21:35–21:55 UTC):** mainnet'te `finalized` başın 63–93 blok gerisinde, 768–1.128 sn (12,8–18,8 dk); Sepolia'da 58–87 blok, 780–1.140 sn. `finalized` 32 blokluk adımlarla, ~6,4 dakikada bir ilerler **Uygulandı (T151):** aralığın üst ucu her zaman FinalityTracker'ın son okuduğu `finalized` başıdır; `confirmationCount` = `finalized` − blok (bilgi amaçlı, kabul kuralı değil — backend Ethereum'da onu olduğu gibi yazar, T148). Sahte zincirde: `latest`'teki transfer `finalized` olana kadar bildirilmez; `finalized` üstündeki reorg'da kaybolan transfer hiç bildirilmez |
| Yoklama | `finalized` başı **30 saniyede bir** sorulur (öneriyle kaydedildi — ⚠). Daha sık yoklama kazandırmaz: baş ~6,4 dakikada bir ilerler; 30 sn, 13–19 dakikalık kesinleşmenin üstüne en çok 30 sn ekler. Yeni aralık yalnız baş ilerlediğinde okunur (günde ~225 kez) **Uygulandı (T150):** `FinalityTracker` başı 30 sn'de bir okur (`ETHEREUM_FINALIZED_POLL_INTERVAL_MS`); `/health` ve metrikler bu okumayı kullanır, ek RPC çağrısı yapmaz. İzleyici (T151) aynı okumayı kullanır **T151:** izleyici kendi zamanlayıcısıyla (`ETHEREUM_MONITOR_TICK_MS`, 15 sn) FinalityTracker'ın anlık görüntüsüne bakar; baş ilerlemediyse RPC çağrısı yapmaz, izlenen adres yoksa imleci isteksiz ilerletir |
| Tekillik | `(Network, TxHash, LogIndex)` — `LogIndex` zincirin kendi log index'idir ve `getLogs` cevabında doğrudan gelir (TRON'daki tahmin yolu burada yoktur). Backend'in anahtarı `(Network, TxHash, EventIndex)` (06 §3.8) **Uygulandı (T151):** olay `eventIndex` = zincirin `logIndex`'i; aynı işlemdeki birden çok transfer kendi index'iyle ayrı bildirilir; yeniden okuma (yeniden başlatma dahil) aynı anahtarı üretir, backend tekrarı idempotent kabul eder. Webhook gövdeleri TRON'unkiyle alan alana aynı (`sidecar-ethereum/contracts/webhook/*.json`, iki tarafta da testli) |
| Tutar doğrulama | TRON'la aynı: doğru tutar kabul; eksik tutar red + iade; fazla tutar kabul + fazla iade; tolerans yok (02 §4.4, §3.4 tablosu) |
| Yanlış token | **İzin listesi** (öneriyle kaydedildi — ⚠): USDT (ödeme token'ı) + Circle USDC `0xA0b86991c6218b36c1d19D4a2e9Eb0cE3606eB48` (6 ondalık). Sınıflandırma TRON'un `classifyToken`'ının aynısıdır: beklenen token → ödeme · izin listesindeki farklı token → `WRONG_TOKEN_INCOMING` ve en düşük iade kontrolüyle otomatik iade · listede olmayan token → `SPAM_TOKEN_INCOMING`, iade yok, admin panelinde görünür. Listede olmayan token'ların log'u yalnız depozitlere gelen transferler için okunur (filtresiz tarama, TRON'daki aşama 2'nin eşi) **Uygulandı (T151):** `src/monitor/tokenRules.ts` (`classifyToken`); spam kontratı hiçbir zaman çağrılmaz (kötü niyetli bir `decimals()` taramayı durdurabilirdi) — spam tutarı 18 ondalıkla yazılır. `monitor/start` gövdesindeki `expectedContract` servisin o semboldeki kontratı değilse 400 `EXPECTED_CONTRACT_MISMATCH` (yanlış kontratla izlenen depozit gerçek ödemeyi yanlış token sayıp iade ederdi) |
| Yerel ETH | Depozite **ETH** gelirse (Transfer log'u yoktur) bakiye mutabakatı yakalar ve **admin alarmı** üretilir; otomatik iade yapılmaz. Yakıt cüzdanının gönderdiği ETH beklenen kalemdir ve alarm üretmez **Uygulandı (T151):** mutabakat (6 saatte bir, §11.6) depozitin ETH bakiyesindeki artışı aynı bloklar için kaydedilmiş yakıtla (`src/reconcile/FuelLedger.ts`; yakıtı gönderen T153 her transferi bloğuyla kaydeder) karşılaştırır; fazlası `skinora_ethereum_native_eth_received_total` + `ethereum-deposit-native-eth` alarmı ve hata log'u (adres, işlem, wei). Düşüş (depozitin kendi gönderiminin gas'ı) beklenir **T172f (⚠ PARA) — yerel ETH'nin Transfer günlüğü:** Sepolia'da (T172 provası, 2026-12-04) her yerel ETH transferi sistem adresi `0xfffffffffffffffffffffffffffffffffffffffe`'den ERC-20 biçiminde bir `Transfer(from,to,value)` günlüğü de üretti (EIP-7708); izleyici bunu spam token sayıp `payment.spam_token` bildirdi (5 satır), backend de USDT beklentisine karıştırdı. İki katmanlı çözüm: (1) `decodeTransferLog` bu yayıcının günlüğünü token transferi saymaz (o adreste kontrat olamaz; yerel ETH bu satırın işidir) — bildirilmez; (2) backend mutabakatı izin listesinde olmayan kontratlı satırı (spam ve eski `0xff…fe` satırları) hiçbir stablecoin beklentisine saymaz (05 §3.3). Seçim gerekçesi: (1) yalnız ileriye dönük gürültüyü keser, (2) var olan satırları ve gerçek spam'i de kapsar; ikisi birlikte veri düzeltmesi gerektirmez |
| Bakiye mutabakatı | İzlenen her depozitin zincir bakiyesi (token ve ETH) kayıtlarla karşılaştırılır; uyuşmazlık admin alarmıdır (05 §3.3 "Reconciliation" kuralının Ethereum eşi). Bakiye `finalized` blokta okunur; bu, başın ~60–95 blok gerisindeki **durumu** okumak demektir. Birincil ve yedek sağlayıcı bu derinlikte durum okuyabilmelidir; `finalized` 25 dakikadan uzun durursa fark büyür ve eski blokta durum okumak arşiv erişimi isteyebilir (Chainstack'te istek başına 2 RU; PublicNode'da imkânsız). Alchemy Free'nin hız sınırı saniyede 300 CU'dur: bir mutabakat turu en az ~46 sn'ye yayılarak yapılır (300 depozit) — anahtarsız PublicNode'da başın 128 blok gerisi zaten reddediliyor (T142), bu yüzden üretimde kullanılmaz **Uygulandı (T151):** servis içinde, 6 saatte bir (`ETHEREUM_RECONCILIATION_INTERVAL_MS`; T180'e kadar saatlikti, §11.6). **Delta modeli:** iki okuma arasında token bakiyesi, izleyicinin o bloklarda gördüğü giriş − çıkış kadar değişmeli; taze depozit sıfırdan karşılaştırılır (ilk okumadan önce kaçan ödeme de yakalanır), yeniden kurulan adreste ilk okuma tabandır. Fark → `skinora_ethereum_reconciliation_mismatch_total{asset}` + `ethereum-deposit-balance-mismatch` (critical). Okunan: ETH + USDT + USDC, tek blokta (`finalized` ya da izleyicinin imleci, hangisi gerideyse); geri okuması bitmemiş adresi tur bırakır, 1 saat sonraki ara tur yalnız onu okur (T180, §11.6). Okumalar `RatePacer`'dan geçer (varsayılan `ETHEREUM_RECONCILIATION_CU_PER_SECOND` = 200; 300 CU/s'de USDT + ETH ile 300 depozit ≥ 46 sn — testli). `finalized` 25 dakikadan (`ETHEREUM_RECONCILIATION_MAX_FINALIZED_AGE_SECONDS` = 1.500) eskiyse tur atlanır (`skipped_total{reason="finalized_stale"}` + uyarı), okuma düşerse (arşiv reddi dahil) `reason="read_failed"`; atlanan tur 1 saat sonra yeniden denenir (T180; öneriyle kaydedildi — ⚠); 2,5 aralık (15 saat) boyunca tur tamamlanmazsa `ethereum-reconciliation-stale`. `POST /api/wallet/balances` (backend'in günlük defter mutabakatı) aynı kurallarla `finalized` blokta, tempolu okur; `finalized` eskiyse 502 `FINALIZED_STALE` **T158 (i):** tempolu okuma (~0,36 sn/adres) backend'in 10 sn zaman aşımını ~27 adresin üstünde aşıyordu; backend Ethereum isteğini en çok **10** adreslik parçalarla ve **30 sn** zincir okuma bütçesiyle (`ResolveChainReadTimeout`, ayrı `ChainRead` istemcisi; derive / izleme çağrıları 10 sn'de kalır) gönderir (`BlockchainNetworkPolicy.BalanceSnapshotChunkSize`; T158 düzeltme turu, yönetici kararı — 20'lik parça, hız bütçesi doluyken ~14 sn sürüp 10 sn'yi aşıyordu). Tarayıcı bütçeyi **çağrı başına** ayırır (bir aralığın tamamını tek seferde ayırmaz): bakiye isteğinin her çağrısı en çok bir tarayıcı (60 CU) ve bir mutabakat (≤ 26 CU) çağrısı bekler — adres başına en kötü 330 CU ≈ 1,65 sn, 10 adres ≈ 16,5 sn < 30 sn (yalnız tarayıcıyla ölçülen 12,5 sn; 20 adres ≈ 33 sn > 30 sn). Bir parça düşerse 30 sn arayla en çok 2 kez yeniden okunur (T180, §11.8); yine düşerse o ağın turu düşer (kısmi kontrol yok) ve backend `skinora_backend_reconciliation_last_run_failed{network}` = 1 yayımlar → `reconciliation-network-failed` admin alarmı |
| Ödeme sonrası izleme | TRON'la aynı pencere: adres sweep ile boşalana ya da işlem terminal statüye ulaşana kadar izlenir (§3.4 "Aktif izlemenin yaşam döngüsü"). Ethereum'da sorgu adres başına değil blok aralığı başına olduğu için izlenen adres sayısı istek sayısını çoğaltmaz |
| Geç ödeme (iptal sonrası) | **30 gün** izleme, TRON'la aynı (05 §3.3); gelen ödeme alıcının iade adresine iade edilir (K9). 30 gün sonra izleme durur, admin alarmı **Uygulandı (T151):** post-cancel adresi aynı sorguda okunur; beklenen token `payment.late_detected` (`monitorState` ile), yanlış token ve spam aktif adresteki gibi. 24 sa / 7 g / 30 g durumları duvar saatiyle ilerler ve `monitor.post_cancel_state_changed` gönderilir; 30 günde adres bırakılır. Aynı adres hem aktif hem post-cancel kayıtlıysa post-cancel geçerlidir (işlem iptal edilmiştir) |
| Dondurma | `finalized` başı ilerlemezse ya da iki sağlayıcı da yanıt vermezse yalnız Ethereum'daki işlemlerin ödeme timeout'u donar (02 §3.3). TRON işlemleri etkilenmez. Ağ başına dondurma mekanizması **uygulandı (T148)**: `BLOCKCHAIN_ETHEREUM` sağlık bileşeni düşünce yalnız Ethereum işlemleri donar; servisin bu durumları `/health`'te sağlıksız bildirmesi T150/T151'in işidir **Uygulandı (T150):** son `finalized` blok `ETHEREUM_FINALIZED_STALL_SECONDS`'tan (1.800) eskiyse ya da hiçbir sağlayıcı üç yoklama boyunca cevap vermezse `/health` **503** döner; yalnız yedek cevap veriyorsa 200 `degraded` **T151 — kod düzeyi kapı:** `/health` gövdesi `acceptsPayments` taşır (izleyici çalışıyor ∧ webhook sırrı var ∧ USDT anahtarları kapalı); backend Ethereum yoklamasında bayrak `true` değilse servisi sağlıksız sayar (eşikten sonra dondurma + alarm) ve ağı `supportedNetworks`'e yalnız son yoklama sağlıklıysa alır (ilk yoklamadan önce kapalı). Durum kodu canlılık olarak kalır |

#### 3.7.5 Yakıt (gas besleme)

- Depozitten yapılan her gönderimden (sweep, iade) **önce** yakıt cüzdanı depozite **tam gereken kadar** ETH gönderir: gönderimin tahmini `gasLimit` × o anki ücret üst sınırı. Yakıt işlemi `finalized` olmadan beklenmez; bir bloğa girmesi ve depozitin bakiyesinde görünmesi yeterlidir, çünkü yakıt kendi cüzdanımızdan kendi depozitimize gider.
- Yakıtın hedefi **yalnız servisin kendi türettiği** depozit adresleridir; servis hedefi gönderimden önce kendi tohumundan yeniden türeterek doğrular. Yakıt için tek gönderim ve günlük toplam tavanı vardır (fail-closed — §3.3a'nın eşi).
- **Ücret tavanı sweep yakıtını da iade yakıtını da durdurur** (T152 yönetici kararı 2026-10-18 — öneriyle kaydedildi — ⚠; önceki kural "iade yakıtı tavana takılmaz" idi). Ücret tavanın üstündeyse yakıt gönderilmez, sweep ya da iade bekler (§3.7.7). İade yine ölçülen ağ ücretini iade tutarından düşer ve en düşük iade eşiğine bağlıdır (§3.7.7 "İade", §3.4). Yukarıdaki yakıt güvenlik tavanları (tek gönderim, günlük toplam) ücret tavanından ayrıdır ve her iki durumda geçerlidir.
- Yakıt cüzdanının ETH bakiyesi bir tabanın altına inerse admin alarmı (T153, T158). **Taban 0,06 ETH** (öneriyle kaydedildi — ⚠). Hesap (ETH 2.364,48 $, 2026-10-17): en yoğun yükte (günde 20 sweep) 7 günlük sweep yakıtı, tavanda 7 × 20 × 0,000211 ETH = **0,030 ETH**; artı tavana takılmayan bir iade yakıtının 2025-10-10 çöküş günündeki p99 fiyatla tutarı, 85.031 gas × 360 gwei = **0,031 ETH**. Toplam ~0,06 ETH ≈ 142 $.
- **Sıcak cüzdan da ETH taşır** (öneriyle kaydedildi — ⚠): payout, sweep sonrası iade ve soğuk aktarımın gas'ını sıcak cüzdan kendi ETH'siyle öder; yakıt cüzdanı yalnız depozitleri besler (§3.7.6 "İmzacı izin listesi"). Sıcak cüzdanın ETH'si de **0,06 ETH** tabanının altına inerse admin alarmı (aynı hesap: 7 gün × 20 payout × 0,000211 ETH + bir çöküş günü iadesi). Sıcak cüzdanın ETH'si elle doldurulur; adımlar DEPLOY_RUNBOOK'un Ethereum bölümünde (T158).
- **Ölçülen gas birimleri (T142, mainnet makbuzları, bloklar 26.214.869–26.214.908, 430 sade USDT transferi):** depoziti boşaltan transfer (sweep: gönderen sıfıra iner, alıcı sıcak cüzdan gibi zaten bakiyeli) **41.273** gas (n = 278) — ama `eth_estimateGas` **46.201** döner, çünkü boşalan bakiyenin gas iadesi işlem bittikten sonra düşülür. Yakıt `gasLimit` için tahmin kullanılır, harcanan değil. Gönderen bakiyesi kalan transfer: bakiyeli alıcıya **46.097**, ilk kez USDT alan adrese **63.209** (borsa depozit adresine payout bu koldur; tahmin 64.031). Yerel ETH gönderimi (yakıt) **21.000**. **Bu sayılar referans / ölçümdür, girdi değil (T159a, yönetici kararı ⚠ PARA):** servis hiçbir gas miktarını sabit varsaymaz; her gönderimi ve yakıtı o anki `eth_estimateGas` ile fiyatlar. Gerekçe (T159 Sepolia provası, 2026-10-19, PublicNode `reth/v2.7.0`): Sepolia'nın güncel tarifesinde boş hesaba ETH **204.600** gas (tahmin 207.391), daha önce token almamış adrese USDT ~**153.000** (makbuzlar 152.393–152.417), Circle USDC 169.926 tahmin; aynı gün mainnet 21.000 / 64.007. Sabit 21.000'lik yakıt Sepolia'da zincirde geri döndü (status 0, ücret yandı) ve sweep / sweep öncesi iade `FUEL_REQUIRED`'da durdu.
- Depozitte gönderimden sonra kalan küçük ETH artığı geri toplanmaz; ücret tahminine dahildir (TRON'daki %10 yakma payının eşi). Ölçülen artık küçüktür: yakıt `46.201 × (2 × baseFee + tip)` ile hesaplanırsa satış başı maliyet 30 günün medyanında 0,054 $ yerine 0,069 $ olur (T142).
- Toplanmamasının gerekçesi (T153): toplama, depozit anahtarına yeni bir imza türü (ETH gönderimi) açardı ve kendisi 21.000 gas tutar; artık servisin tohumuyla her zaman kurtarılabilir.
- **Uygulandı (T153, 2026-10-18)** — `sidecar-ethereum/src/transfer/TransferService.ts` (yakıt bölümü), `SignerPolicy.ts` (`assertSignableFuel`), `wallet/WalletBalanceMonitor.ts`; kararlar 11 §F8 "T153 kararları" (öneriyle kaydedildi — ⚠):
  - **Yol:** ayrı bir yakıt ucu yoktur. Sweep ya da sweep öncesi iade, §3.7.6'nın bütün imza öncesi denetimlerinden (USDT durumu, alıcı kara listesi, simülasyon — depozit gönderdiği token'ı tutuyor olmalı —, ücret tavanı, depozitin nonce / `JOURNAL_BEHIND_CHAIN` denetimi) geçtikten sonra depozitin bu isteğe ayrılabilir ETH'si gönderimin en kötü ücretinden (`gasLimit × maxFeePerGas`) azsa yakıt cüzdanı **tam eksik kadarını** gönderir. Ayrılabilir ETH = bakiye − depozitin henüz kazılmamış gönderimlerinin en kötü ücreti − başka isteklerin bloğa girmiş ama sahibi henüz imzalanmamış yakıtı.
  - **Hedef ve imza:** hedef, istekteki indeksten servisin tohumundan yeniden türetilen depozittir; yakıt anahtarı yalnız ona, calldata'sız, **tahmin edilen gas limitiyle** (T159a: yakıt cüzdanından bu depozite `eth_estimateGas`, payı yok; 21.000 ile 1.100.000 arası; eskiden sabit 21.000), tip 2, yapılandırılmış `chainId` ile ETH gönderir; platform cüzdanına (sıcak, soğuk, yakıtın kendisi) asla; değer gönderimin eksiğini (bütçe − depozitte bu isteğe ayrılabilir ETH) aşamaz; tek (`ETHEREUM_FUEL_MAX_SINGLE_ETH`, değer) ve 24 saatlik (`ETHEREUM_FUEL_MAX_DAILY_ETH`, günlükten sayılır: değer **+ yakıt işleminin kendi en kötü ücreti** `gasLimit × maxFeePerGas`) tavan içinde. **Kendi ücretinden küçük yakıt yok:** eksik, yakıt işleminin en kötü ücretinden azsa yakıt gönderilmez — depozit kendi ETH'sinin karşıladığı ücretle (en az taban + bahşiş) imzalar, karşılamıyorsa `FUEL_REQUIRED` ile bekler (11 T153 (xviii)). **T159a uyarlaması (öneriyle kaydedildi — ⚠ PARA):** kural yalnız depozitin bu isteğe ayrılabilir **kendi** ETH'si varken uygulanır; hiç ETH'si olmayan depozit (her yeni depozit) hiçbir ücretle imzalayamaz, bu durumda yakıt kendi ücretinden küçük olsa da gönderilir (hesap oluşturmayı fiyatlayan tarifede — Sepolia 207.391 gas — yakıt taşıdığı ~53.000 gas'lık sweep'ten pahalıdır; toplamı tavan bölüşümü sınırlar). Mainnet tarifesinde bu durum oluşamaz (boş depozitin eksiği en az 23.100 gas × ücret, 21.000 gas'lık yakıtınkinden büyük), kuralın uygulandığı her durum aynen geçerlidir. Yalnız yakıtı imzalanmış bir kimlik başka depozit / tutar / akışla gelirse `IDEMPOTENCY_CONFLICT`. İmzacı politikası bunları imzadan hemen önce işlemin kendisinde yeniden denetler.
  - **Bir istek, bir yakıt:** kayıt `fuel:<BlockchainTransaction.Id>`; günlüğe yayından önce yazılır; yeniden deneme, eşzamanlı istek, yeniden başlatma aynı kaydı bulur. Bekçi yakıtı da her gönderim gibi yeniden yayınlar ve aynı nonce'la (aynı değerle) ücretini artırır.
  - **Sıra:** yakıt gönderilince istek 503 `FUEL_PENDING` (`deferred: true`) döner; backend 1 dk sonra yeniden sorar. Token gönderimi yalnız yakıt fiyatlanan `latest` başın altında bir bloğa girmişken imzalanır. Bloğa girmiş yakıt sonradan yükselen ücrete yetmezse üstüne yakıt yok: gönderim yakıtın karşıladığı ücretle (en az taban + bahşiş) imzalanır, karşılamıyorsa bekler (`FUEL_REQUIRED`).
  - **Ücret tavanı:** tek 0,50 $ iki işleme bölünür — token işlemi kendi gas limiti / (token gas limiti + yakıtın tahmini gas'ı), yakıt işlemi kendi tahmini gas'ı / aynı toplam payını alır — ikisi aynı gas başı tavanda, aynı ETH okumasıyla (T159a; önceden sabit referanslar: sweep 46.201 / 67.201, iade 64.031 / 85.031, yakıt 21.000). Tavan aşılırsa (token payı ya da yakıt payı) yakıt gönderilmez, gönderim `FEE_ABOVE_CAP` ile bekler; 3 sa `ethereum-transfer-wait` alarmı geçerlidir.
  - **Bekleme, ret değil:** yakıt anahtarı ya da tavan ayarı yoksa `FUEL_REQUIRED`, tek/günlük tavan `FUEL_LIMIT_REACHED`, yakıt cüzdanı (bekleyen yakıtlar ayrılmış sayılarak) yetmiyorsa `FUEL_WALLET_LOW` — hepsi 503 `deferred`; reddedilmiş bir sweep yeni kimlikle yeniden açılıp ikinci kez yakıtlanırdı.
  - **Mutabakat:** bloğa giren her yakıt hash + blokla `FuelLedger`'a yazılır (açılışta günlükten yeniden kurulur); kayıtlı yakıt `ethereum-deposit-native-eth` alarmı vermez.
  - **Bakiye alarmı:** yakıt ve sıcak cüzdanın ETH'si 5 dk'da bir okunur (`ETHEREUM_WALLET_BALANCE_INTERVAL_MS`); `skinora_ethereum_wallet_eth_balance{wallet}` / `skinora_ethereum_wallet_eth_floor{wallet}`, alarm `ethereum-wallet-eth-low` (taban `ETHEREUM_FUEL_WALLET_MIN_ETH` / `ETHEREUM_HOT_WALLET_MIN_ETH` = 0,06; backend `blockchain.ethereum.{fuel,hot}_wallet_eth_balance_minimum` ile parite, DEPLOY_RUNBOOK §D).
- **Uygulandı (T159a, 2026-10-19) — gas tahminden, sabit yok** (yönetici kararı ⚠ PARA; kararlar 11 §F8 "T159a kararları"). `sidecar-ethereum/src/transfer/TransferService.ts`, `FeePolicy.ts`, `SignerPolicy.ts`, `fee/feeMath.ts`, `fee/FeeEstimationService.ts`:
  - **Yakıtın gas'ı:** yakıt cüzdanından depozite 1 wei'lik düz ETH gönderiminin `eth_estimateGas`'ı, fiyatlanan blokta — depozitin hesap durumu (yeni hesap mı) tahminin içindedir. Pay eklenmez: o durum yalnız ucuzlayabilir (hesap bir kez oluşunca kalır). 1 wei: gas'ı hesabın oluşup oluşmadığı belirler, tutar değil; gerçek tutar tavan bölüşümünden sonra belli olur. İsteğin yakıtı günlüğe yazıldıysa onun gas limiti kullanılır (bölüşüm yakıtın imzalandığı hâliyle kalır). Yakıt cüzdanı yoksa (yakıt gidemez) bölüşüm 21.000 sayar.
  - **Token gönderimi:** tahmin + %10 (T152); imzacının üst sınırı 1.100.000 (eskiden 150.000).
  - **Tavan bölüşümü:** tek 0,50 $ token ve yakıtın **tahmini** gas'ına bölünür: token payı = tavan × token gas limiti ÷ (token + yakıt), yakıt payı = tavan × yakıt gas'ı ÷ aynı toplam; ikisi aynı gas başı tavanda, toplamları tavanı aşmaz. Payout, soğuk aktarım ve sıcak cüzdan iadesinde yakıt yoktur, tavanın tamamı işlemindir (değişmedi).
  - **İmzacı:** yakıt işlemi çağıranın tahmin ettiği gas limitini taşımalı (fee bump'ta kayıttaki), 21.000 ≤ gas limiti ≤ 1.100.000; fazla değer, kendi ücret payı, tek / günlük tavan (değer + `gasLimit × maxFeePerGas`), bir istek bir yakıt, idempotency kuralları aynen (T152/T153).
  - **Tahmin alınamazsa** (geçici RPC — `eth_estimateGas` düğüm hatası ya da taşıma arızası; token ya da yakıt tahmini) gönderim **bekler**: 503 `GAS_ESTIMATE_UNAVAILABLE` (`deferred: true`), backend satırı `PENDING` tutar, deneme hakkı harcanmaz (proje sahibi kararı — `FAILED` değil). Token tahminin **revert**'ü ret olarak kalır (zincirin transfer hakkındaki cevabı). `eth_call` simülasyonunun düğüm hatası önceki gibi geçici 502'dir.
  - **Tahmin anormalse** (< 21.000 ya da > 1.000.000) imza yok, gönderim bekler: 503 `GAS_ESTIMATE_ABNORMAL` + `skinora_ethereum_gas_estimate_abnormal_total{flow,leg}` + kritik alarm `ethereum-gas-estimate-abnormal` (hemen). İki bekleme nedeni de 3 sa `ethereum-transfer-wait` alarmının (`kind="fee_cap"`) saatine girer. Tahmin tavanın üstündeyse mevcut `FEE_ABOVE_CAP` yolu.
  - **Kendi ücretinden küçük yakıt:** kural yalnız depozitin kendi ETH'si varken uygulanır (yukarıdaki "Hedef ve imza" maddesi, T159a uyarlaması ⚠).
  - **Ücret tahmini ucu (T154) ve iade kesintisi aynı tahmini kullanır:** depozit yolunda yakıt gas'ı aynı probla tahmin edilir, token gas'ı imzacının gas limitidir (tahmin + %10), bahşiş imzacının kuralıdır (son 20 bloğun medyanlarının üst ortası, en az 0,01 gwei). Anormal tahmin `GAS_ESTIMATE_ABNORMAL` (502) → backend yedeği.
  - **Sepolia'da prova notu:** Sepolia'nın bugünkü fiyatında (taban 16 wei, bahşiş medyanı ~1 gwei) yeni depozitten sweep ≈ (50.822 + 207.391) × 1 gwei ≈ 0,61 $, ilk kez alan adrese iade ≈ (168.300 + 207.391) × 1 gwei ≈ 0,89 $ — 0,50 $ tavanının üstünde, gönderim `FEE_ABOVE_CAP` ile bekler (hiçbir şey yanmaz). Sepolia provasında `blockchain.ethereum.fee_cap_usd_per_transfer` geçici olarak ≥ 1,00 yapılır (DEPLOY_RUNBOOK §J "Gas tahmini"); mainnet'te bugünkü bahşiş (~0,01 gwei) ile aynı akış ~0,01 $'dır.

#### 3.7.6 Gönderim: sweep, payout, iade, soğuk aktarım

| Konu | Karar |
|---|---|
| Kaynaklar | Sweep: depozit → sıcak cüzdan. Payout: sıcak cüzdan → satıcının Ethereum ödeme adresi (satırın `FromAddress`'i gönderimde ağın sıcak cüzdanı — T172c, iki ağda; defter mutabakatı sıcak cüzdan çıkışı sayar, 05 §3.3). İade: sweep öncesi depozitten, sonrası sıcak cüzdandan → alıcının Ethereum iade adresi (K9). Soğuk aktarım: sıcak → soğuk. Zamanlama ve kapılar TRON'la aynıdır (05 §3.3: sweep mutabakat kapısından sonra, payout kendi sweep'i `CONFIRMED` olduktan sonra) **Uygulandı (T158 (f), ⚠ PARA):** kaynağı backend satırın işleminin SWEEP satırından belirler (`RefundSourceResolver`, ücret tahmini ve gönderim aynı kararı okur): `BUYER_REFUND` ve sweep `CONFIRMED` → sıcak cüzdan (ücret tahmini `fromAddress`'siz, yani sıcak cüzdanı fiyatlar; gövde `source: "HOT_WALLET"`, depozit alanı yok; satırın `FromAddress`'i sıcak cüzdan — defter mutabakatı sıcak cüzdan çıkışı sayar); sweep `PENDING` / `DETECTED` → iade **bekler** (`SWEEP_IN_FLIGHT`, satır `PENDING`, deneme hakkı harcanmaz — Ethereum'da `PENDING` sweep imzalanmış olabilir, T152 (xvii)); sweep `FAILED` ya da yok → depozit. Fazla ödeme, yanlış token ve geç ödeme iadeleri sweep'e girmediği için her zaman depozitten. **T160c:** iadede kesilen ağ ücreti depozitte kalır; sweep işlemin token'ındaki kesintiyi taşır, kalanı `REFUND_FEE_SWEEP` (sweep ucu, sabit hedef; yanlış token iadesinin kesintisi için **USDC sweep'i** — imzacı izin listesinde USDC artık `WRONG_TOKEN_REFUND` ve sweep'te; depozitten başka hiçbir akışta USDC yok) toplar (§3.4 notu, 05 §3.3). Servis tarafında sıcak cüzdan iadesi payout gibi imzalanır: yalnız USDT (`WRONG_TOKEN_REFUND` sıcak cüzdandan asla), tek gönderim tavanı, sıcak cüzdanın **günlük tavanı** (imzalanıp zincirde henüz görünmeyen sıcak iadeler dahil), tavanın tamamı (referans 64.031, yakıt yok), sıcak cüzdanın kendi ETH'si (`HOT_WALLET_GAS_LOW`); aynı kimlik depozit iadesi olarak gelirse `IDEMPOTENCY_CONFLICT`. **Fiyat farkı (T158 düzeltme turu, yönetici kararı — ⚠ PARA):** sweep yoldayken kuyruğa giren iade sıcak cüzdan ücretiyle fiyatlanır; sweep sonra başarısız olup iade depozitten (yakıtlı) çıkarsa alıcı satırdaki tutarı alır, gas farkı platformda kalır — gönderimde yeniden fiyatlanmaz (imzalanmış olabilecek satırın tutarı değişirdi, T152), yalnız sweep arızasında olur. TRON aynı kaynak kuralını T220'den beri kullanır (§3.3 "Sweep sonrası alıcı iadesi") |
| Çift ödeme imkânsız | Her gönderen hesabın **nonce**'u tek bir yerde yönetilir. İmzalı işlem (ham baytlar + hash) **yayından önce** kalıcı olarak saklanır; yeniden deneme **aynı baytları** yayınlar; ücret artırma **aynı nonce** ile yeni bir imzadır, böylece iki işlemden en çok biri zincire girer. Servis yeniden başlarsa saklanmış işlemlerden devam eder (FK8-5) |
| Kesinleşme | Giden işlem `finalized` olunca `CONFIRMED` kaydedilir; makbuz `status = 0` ise `FAILED` |
| İmzacı izin listesi | İmzacı yalnız şunu imzalar: izin listesindeki token kontratına `transfer(address,uint256)` çağrısı (ve yakıt için yerel ETH gönderimi, yalnız yakıt cüzdanından); yapılandırılmış `chainId` (mainnet 1, Sepolia 11155111); standart işlem tipleri (tip 0 ve tip 2). **Tip 4 (EIP-7702) ve keyfi kontrat çağrısı asla** imzalanmaz (öneriyle kaydedildi — ⚠) |
| Kara liste (alıcı tarafı) | USDT kara listesi yalnız **göndereni** denetler: kara listedeki bir adrese transfer zincirde başarılı olur ve para orada donar; `eth_call` simülasyonu bunu **görmez** (T142 ölçümü: kara listedeki adrese `transfer` simülasyonu `0x` döndü, kara listedeki adresten transfer revert etti). Bu yüzden payout ve iadeden önce USDT kontratının `isBlackListed(hedef)` değeri okunur; `true` ise gönderim yapılmaz ve admin alarmı verilir (öneriyle kaydedildi — ⚠). Gönderen tarafı (depozit ya da sıcak cüzdan kara listede) simülasyonda revert olarak görünür. USDC iki yönü de revert ile reddeder (`Blacklistable: account is blacklisted`) |
| Sabit hedefler ve tavanlar | §3.3a'nın Ethereum eşi: sweep hedefi = servisin kendi sıcak cüzdan adresi, soğuk aktarım hedefi = kendi soğuk cüzdan adresi; payout ve iadeye tek gönderim tavanı; sıcak cüzdanın 24 saatlik çıkışına günlük tavan (toplam zincirden okunur). Ayar yoksa ya da bozuksa gönderim yapılmaz (fail-closed). Tavan değerleri ağ başınadır (T148, T169) |
| Yeniden deneme | 1 / 5 / 15 dk. **Ethereum'da geçici hata (zaman aşımı, bağlantı kopması, 5xx, servisin "bekle" cevabı) satırı hiç `FAILED` yapmaz:** satır aynı istek kimliğiyle son aralıkta (15 dk) denemeye devam eder — servis aynı kimliğe hep aynı imzalı işlemi döndürdüğü için ikinci ödeme imkânsızdır; `FAILED` ise satırın yerine yeni kimlikle elle gönderim açtırabilirdi (proje sahibi kararı 2026-10-18). Yalnız servisin **kalıcı ret** cevabı (400 — ör. USDT durdurulmuş/kaldırılmış, imzacı reddi, kara liste, simülasyon geri dönüşü, aynı kimlik farklı parametre) `FAILED` + admin alarmına götürür. Uzun takılma ağ başına görünür: `skinora_backend_outbound_pending_rows{network}`, `skinora_backend_outbound_pending_oldest_seconds{network}`, eşik `skinora_backend_outbound_pending_alarm_seconds{network}` (= `blockchain.ethereum.fee_cap_wait_alarm_minutes` × 60, 3 sa) ve alarm `outbound-transfer-stuck`. TRON'da sonucu belirsiz ödeme/iade yeniden gönderilmez, hemen `FAILED` olur (§3.3b "TRON'da tek deneme", T172t) |

**Uygulandı (T152, 2026-10-18)** — `sidecar-ethereum/src/transfer/`, uçlar `POST /api/transfer/payout` · `refund` · `sweep` · `cold-wallet`, `GET /api/transfer/status/:txHash` (T157'de salt okunur `POST /api/transfer/verify` eklendi — aşağıda "Admin aracı" (b)):

- **Tek kimlik, tek nonce, önce disk:** istek kimliği (`BlockchainTransaction.Id`; soğuk aktarımda `coldTransferId`, ikisi de GUID) bir **işlem günlüğü** kaydına ve dolayısıyla tek bir nonce'a bağlanır. Günlük, servisin kendi Docker volume'ündeki dizinde (`ETHEREUM_TX_JOURNAL_DIR`, `skinora-ethereum-tx-journal`) kayıt başına bir JSON dosyasıdır; geçici dosya → fsync → yeniden adlandırma ile yazılır. Dizin yazılamıyorsa ya da bir kayıt okunamıyorsa servis **açılmaz** (`TX_JOURNAL_UNAVAILABLE` / `TX_JOURNAL_CORRUPT`). İmzalı baytlar yayından **önce** günlüğe yazılır. Aynı kimlikle gelen her çağrı (backend zaman aşımı, yeniden deneme, eşzamanlı iki tur, yeniden başlatma) yeni bir şey imzalamaz; kayıtlı hash'i döner ve kayıtlı baytları yeniden yayınlar. Aynı kimlik başka alıcı/tutar/akış/kaynakla gelirse 400 `IDEMPOTENCY_CONFLICT`. **Günlük önce sorulur** (T152 düzeltme turu 2): kaydı olan kimlik, ayarı okuyan **hiçbir** denetimden (tek gönderim tavanı, günlük tavan, sıcak anahtar, sabit hedefler, istekteki `feeCapUsd`, ETH fiyatı, USDT durumu) geçmeden kayıtlı hash'le döner — imzalanmış bir gönderime ayar değişti diye 400 dönmek backend'de `FAILED` → yeni kimlikle yeniden açma → çift ödeme demekti; karşılaştırılan yalnız isteğin kendi kimliğidir (akış, token, alıcı, tutar, depozit, iade tipi). **Kimlik başına kilit:** aynı kimlikle gelen ikinci istek (başka akış olsa da — ör. aynı kimlikle payout + iade) birincinin sonucunu bekler; ikinci imza olmaz. Bir hesabın her gönderimi ayrıca o hesabın kilidi altında çalışır; nonce = max(zincirin açık blokta bildirdiği sayı, düğümün `pending` sayısı, günlükteki en yüksek nonce + 1) (öneriyle kaydedildi — ⚠) — zincir günlüğün önündeyse imza yok (aşağıda "Günlük zincirin gerisinde").
- **Teslim servisindir:** imzalanıp günlüğe yazılan gönderim, o anki yayın denemesi başarısız olsa da 200 + hash ile döner; backend satırı `DETECTED` yapar ve servis bekçisi (30 sn) aynı baytları kazılana kadar yeniden yayınlar. Backend de Ethereum satırını geçici hatada hiç `FAILED` yapmaz, aynı kimlikle sormaya devam eder (yukarıdaki "Yeniden deneme"; proje sahibi kararı 2026-10-18) — imzalı baytlar hâlâ zincire girebilirken hiç kimse aynı ödemeyi yeni bir kimlikle yeniden açmaz. Bir düğümün "already known" cevabı kabul sayılır.
- **Ücret artırma:** sıradaki (nonce'u zincirin beklediği) gönderim 5 dk içinde bir bloğa girmezse **aynı nonce** ile iki ücret alanı da en az %12,5 artırılarak yeniden imzalanır (geth'in değiştirme kuralı +%10); tavanlı gönderimde artış tavanda durur, tavanda daha fazla artış yoksa yeniden imzalanmaz, bekler. Durum sorgusu kaydın **bütün** denemelerine bakar ve hangisi bloktaysa onun hash'ini döner; backend satırın `TxHash`'ini onunla günceller (06 §3.8) (öneriyle kaydedildi — ⚠).
- **Yabancı nonce kullanımı:** hesabın nonce'u kaydın ilerisine geçmiş ama kaydın hiçbir denemesi zincirde değilse (iki bekçi turu arayla iki okuma) kayıt **çakışma** olarak işaretlenir: hiçbir şey otomatik yeniden imzalanmaz, durum sorgusu 409 `TRANSFER_NONCE_CONFLICT`, metrik `skinora_ethereum_outgoing_nonce_conflicts`, kritik alarm `ethereum-nonce-conflict` (anahtar ele geçmiş ya da elle gönderim yapılmış olabilir).
- **Günlük zincirin gerisinde — imza durur (yönetici kararı, T152 doğrulaması 2026-10-18 ⚠):** yeni bir imzadan hemen önce hesabın zincirdeki sıradaki nonce'u (`latest` ve `pending` sayısının büyüğü) günlüğün bildiği sıradaki nonce'tan (en yüksek + 1; operatör onayı varsa onun büyüğü) **ilerideyse**, aradaki nonce'ları günlüğün tanımadığı işlemler kullanmıştır: günlük volume'ü kaybolmuş, eski bir yedekten geri yüklenmiş ya da anahtarla servis dışında gönderim yapılmıştır. O işlemlerden biri günlükte olması gereken bir kimlikse, aynı kimlik yeni nonce'la **ikinci kez** imzalanırdı (çift ödeme). Bu yüzden o hesap için hiçbir yeni işlem imzalanmaz: **503 `JOURNAL_BEHIND_CHAIN`** (`deferred` yok; backend için geçici — satır `PENDING` kalır, aynı kimlikle dener), metrik `skinora_ethereum_journal_behind_chain` (durdurulmuş hesap sayısı), kritik alarm `ethereum-journal-behind-chain` (anında). Açmak operatörün işidir (DEPLOY_RUNBOOK §D): önce en yeni günlük yedeği geri yüklenir (genelde kendiliğinden çözer); yedek yoksa aradaki işlemler Etherscan'de bir Skinora satırıyla eşlenir, sonra `ETHEREUM_JOURNAL_ACKNOWLEDGED_NONCES=0xadres:nonce` ile servis yeniden başlatılır ("bu nonce'a kadar zincir hesaplandı"). Onay hesabın o anki zincir nonce'undan (`pending` dahil) **büyükse** (yazım hatası, eski değer) zincirde olmamış hiçbir şeyi hesaplamaz ve **yok sayılır** (yönetici kararı, T152 doğrulaması ⚠): günlük gerideyse durma sürer; ayrı hata log'u, metrik `skinora_ethereum_journal_ack_ahead_of_chain` ve kritik alarm `ethereum-journal-ack-ahead-of-chain` (anında) — iki alarm birlikte görünür. Kayıtlı bir işlemin nonce'unu yabancı bir işlemin kullanması (yukarıdaki "Yabancı nonce kullanımı") ayrı durumdur: kayıt çakışma olarak işaretlenir, ama günlük o nonce'u bildiği için yeni gönderim durmaz.
- **İmzadan önce, tek bir açık numaralı `latest` blokta:** USDT `deprecated`/`paused`/ücret anahtarı ve alıcının `isBlackListed`'i (§3.7.1, aşağıdaki "Kara liste"); payout'ta günlük tavan; ücret tahmini ve tavan (§3.7.7); `eth_estimateGas` + göndericiden `eth_call` simülasyonu (geri dönerse 400 `TRANSFER_SIMULATION_REVERTED` — kara listedeki gönderici, boş bakiye; USDC `false` dönerse de). **Kalıcı ret yalnız gerçek geri dönüştür** (T152 düzeltme turu 2): EVM'in geri dönüş cevabı — JSON-RPC kod 3, geri dönüş verisi (`data` `0x…`) taşıyan hata ya da `execution reverted` / `VM Exception while processing transaction: revert` kalıbı (yönetici kararı, T152 doğrulaması: içinde yalnız "revert" kelimesi geçen `revision id 3 cannot be reverted`, `upstream block reverted (reorg)` gibi düğüm mesajları geri dönüş sayılmaz); düğümün o anki durumuyla ilgili öteki JSON-RPC hataları (`header not found`, `missing trie node`, iç hata) — USDT durum okuması dahil — **geçicidir**: 502 `RPC_UNAVAILABLE`, hiçbir şey imzalanmaz, backend aynı kimlikle yeniden dener. Sonra ücret tavanı işlem başına (§3.7.7); göndericinin gas için ETH'si (depozitte yoksa yakıt gönderilir ve `FUEL_PENDING` ile beklenir — T153, §3.7.5 —; sıcak cüzdanda yoksa `HOT_WALLET_GAS_LOW` ile bekler). Gas limiti tahmin + %10.
- **İmzacı izin listesi:** her işlem imzadan hemen önce alan alan denetlenir (`SignerPolicy.ts`): yalnız yapılandırılmış `chainId`; yalnız tip 0 ve 2; erişim listesi yok; token anahtarlarında (sıcak cüzdan, depozit) yalnız izin listesindeki kontrata `transfer(address,uint256)` — tam 68 bayt, temiz adres sözcüğü, istenen alıcı ve tutar, `value = 0`, gas limiti ≤ 1.100.000 (T159a: anormal tahmin tavanı 1.000.000 + %10; eskiden 150.000 — Sepolia'da ilk kez USDC alan adrese iade 169.926 tahminle bunu aşıyordu), tavanlı akışta ücret tavanı aşılmaz; USDC yalnız `WRONG_TOKEN_REFUND`'da (backend iade gövdesine `refundType` yazar) ve — T160c — sweep'te (yanlış token iadesinde kesilen ücretin depozitten sabit sıcak cüzdana toplanması; ücret artırmada da akış korunur). Tek istisna yakıt anahtarıdır (T153'ten beri kullanılıyor, §3.7.5): yalnız servisin kendi tohumundan türettiği adrese — platform cüzdanına asla —, calldata'sız, servisin bu yakıt için tahmin ettiği gas limitiyle (21.000 ile 1.100.000 arası — T159a; eskiden tam 21.000), gönderimin ihtiyacından fazla olmayan, kendi ücret payını aşmayan, tek ve 24 saatlik tavan içinde ETH (`ETHEREUM_FUEL_MAX_SINGLE_ETH` / `_DAILY_ETH`; yoksa ret). İmzadan sonra işlemden geri çıkarılan gönderici beklenen hesap değilse yayın yapılmaz.
- **Sabit hedefler ve tavanlar:** sweep yalnız `ETHEREUM_HOT_WALLET_ADDRESS`'e, soğuk aktarım yalnız `ETHEREUM_COLD_WALLET_ADDRESS`'e; payout ve iadeye `ETHEREUM_MAX_SINGLE_TRANSFER_USDT`; payout'ta sıcak cüzdanın 24 saatlik çıkışına `ETHEREUM_MAX_DAILY_OUTFLOW_USDT` — toplam **zincirden** (sıcak cüzdandan çıkan izinli token `Transfer` log'ları, son 7.200 blok ≈ 24 sa, soğuk aktarım hariç; tarama artımlı) + günlükte imzalanıp zincirde henüz görünmeyen payout'lar. Ayar yoksa ya da bozuksa gönderim yok (fail-closed; bozuk değerle servis açılmaz). Depozit anahtarı istekteki `depositIndex`'ten türetilir ve `depositAddress` ile aynı adresi vermelidir (`DEPOSIT_ADDRESS_MISMATCH`). **T172b — depozitten iade 24 saatlik tavanı** `ETHEREUM_DEPOSIT_REFUND_DAILY_LIMIT_USDT` (proje sahibi kararı 2026-10-23): depozit anahtarının imzaladığı `REFUND` kayıtlarının (sweep öncesi iade; sıcak cüzdan iadesi sıcak cüzdan tavanına girer) son 24 saatte günlüğe yazılmış toplamı (`createdAt`; geri dönen — `status 0` — ve nonce çakışmalı kayıt para taşımadığı için sayılmaz) + bu iade; tavana eşit geçer, USDC 1:1. Denetim yalnız günlükte olmayan kimlikte, yakıttan ve her RPC okumasından önce yapılır; günlükteki kimlik (zaten sayıldı) yeniden yayınlanır. Bütün depozitlerin iadeleri tek kilit altında denetlenip günlüğe yazılır — iki depozitin eşzamanlı iadesi tavanı birlikte aşamaz. Aşan ya da tavanı boş iade **bekler** (503 `deferred`, `DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED` / `DEPOSIT_REFUND_LIMIT_NOT_CONFIGURED`; hiçbir şey imzalanmaz, yakıt gönderilmez; alarm `ethereum-deposit-refund-limit-refused`); bozuk değerle servis açılmaz (`INVALID_CONFIG`). Tek seferlik izin TRON'daki gibidir (§3.3a; izinler işlem günlüğünün volume'ünde `deposit-refund-permits/`); izin, iade imzalanıp günlüğe yazılmadan hemen önce tüketilir — yakıt ya da ücret beklemesi izni yakmaz; günlük kaydı izni `depositRefundPermitId` ile taşır.
- **Kesinleşme:** durum ucu makbuzu `finalized` başla karşılaştırır ve o yükseklikteki bloğun hash'ini yeniden okur (yeniden düzenleme koruması); `finalized: true` + `contractRet` `SUCCESS` (durum 1 **ve** istenen `Transfer` olayı makbuzda: kaydın token kontratından, göndericiden, alıcıya, tam tutarla, kaldırılmamış log) / `REVERT` / `NO_TRANSFER_LOG` (durum 1 ama o olay yok — backend `FAILED`, asla `CONFIRMED`). Kesinleşmiş cevapta `realizedFeeWei` = makbuz `gasUsed × effectiveGasPrice` (ondalık metin; kesinleşmeden `null`) — T154 karar (vi), örnek `sidecar-ethereum/contracts/transfer-status/confirmed.response.json`'u servis testi de backend sözleşme testi de okur. Kazılmamışsa `confirmations: -1`. Günlükte ve zincirde olmayan hash 404 `TRANSFER_NOT_FOUND`. **Günlükte olmayan ama zincirde olan hash (T158 (g), ⚠ PARA — günlük kaybı / eski yedek):** önceden durum 1 tek başına `SUCCESS` sayılıyordu. Backend artık her Ethereum durum sorgusuna satırın transferini ekler (`?contract=&from=&to=&amount=`; payout'ta gönderici sıcak cüzdan, yanlış token iadesinde gelen token'ın kontratı); servis makbuzda bu `Transfer` olayını (servisin bildiği bir token kontratından, göndericiden, alıcıya, tam tutarla, kaldırılmamış) arar. Bulursa `SUCCESS`; bulamazsa ya da beklenti gelmediyse **`UNKNOWN`** (fail-closed) + `skinora_ethereum_transfer_status_unverified_total{reason}` + kritik alarm `ethereum-transfer-status-unverified`. Backend `UNKNOWN`'u `Unverified` sayar: satır `DETECTED` kalır, asla `CONFIRMED` ya da `FAILED` olmaz, `ErrorMessage` `TRANSFER_UNVERIFIED`; çözüm elle (DEPLOY_RUNBOOK §J.5). Günlükteki hash'te kayıt otoriterdir (beklenti yok sayılır); revert her durumda `REVERT`. Yarım ya da bozuk beklenti 400 `INVALID_STATUS_EXPECTATION` (satıra özgü — onay işi ağın diğer satırlarını durdurmaz).
- **Backend tarafı:** gönderim işi her Ethereum gönderim isteğine (payout, sweep, iade) admin ayarı `blockchain.ethereum.fee_cap_usd_per_transfer`'i `feeCapUsd` olarak ekler (TRON'da yok). Geçici hata Ethereum satırını `FAILED` yapmaz ("Yeniden deneme"). Servisin "bekle" cevabı (`503` + `deferred: true`) satırı `PENDING` bırakır, `RetryCount` artmaz, 1 dk sonra yeniden sorulur, ağın diğer satırlarını durdurmaz. Onay işi her ağın partisini en uzun süredir sorulmamış satırdan alır (rotasyon) ve tur içi kesicisi yalnız taşıma hatası ve 5xx'te açılır; satıra özgü 4xx (400/404/409) o ağın diğer satırlarını durdurmaz (401/403/408/429 servis düzeyi sayılır).
- **Admin aracı (T157):** (a) AD39 sıcak→soğuk aktarım Ethereum'da `POST /api/transfer/cold-wallet`'u `feeCapUsd` ile çağırır (`blockchain.ethereum.fee_cap_usd_per_transfer`; gövde sözleşmesi `contracts/cold-wallet/request.json`, iki yanın testi aynı dosyayı okur); servisin "bekle" cevabı (503 + `deferred`, ya da `JOURNAL_BEHIND_CHAIN`) hata sayılmaz — hiçbir şey imzalanmadı, admin'e 503 `TRANSFER_DEFERRED`, defter ve audit satırı yazılmaz. (b) Günlük kaybından sonra giden satırı zincirdeki hash'le kapatan iki aşamalı araç (07 §9.32) servise onayda iki şey sorar, ikisi de salt okunur: (1) `GET /api/transfer/status/:txHash` **satırın beklentisiyle** (`?contract=&from=&to=&amount=`, T158 (g) — onay işinin göndereceği beklentinin aynısı) — yalnız **kesinleşmiş + başarılı** cevapta ilerler; günlükte olmayan hash'in Transfer log'u beklentiye uymazsa `UNKNOWN` → ret; (2) `POST /api/transfer/verify { network, txHash, token, from?, to, amount }` → `200 { outcome, matches, blockNumber, matchingTransfers }` (`MATCH` / `NO_MATCHING_TRANSFER` / `REVERTED` / `NOT_FOUND`; `matches` yalnız `MATCH`'te `true`; gövde sözleşmesi `contracts/transfer-verify/`, iki yanın testi aynı dosyaları okur) — işlem başarılı ve token'ın kontratından, gönderenden, alıcıya, tam tutarda kaldırılmamış bir `Transfer` log'u taşıyor mu (yalnız `Transfer` olay imzası; aynı biçimli `Approval` eşleşme sayılmaz). Biçimsiz istek 400, düğüm cevap vermezse 502 — hata hiçbir zaman 200 değildir; backend yalnız `MATCH` + `matches: true`'yu geçer sayar, 200 ile gelen bir hata gövdesi de ret'tir. **Beklenti tek kuraldan çıkar** (`OutboundTransferExpectation`, T157 düzeltme turu, ⚠ PARA): gönderim işinin imzaladığı token (yanlış token iadesinde `ActualTokenAddress`'teki izinli token), gönderen satırın `FromAddress`'i (depozit ya da sweep sonrası iadede sıcak cüzdan, T158 (f); ödemede gönderim işinin imzadan önce yazdığı ağın sıcak cüzdanı, T172c), göndereni boş ödemede ağın sıcak cüzdanı; çözülemezse araç satırı reddeder (onay işi de onaylayamazdı). Aynı ağda aynı alıcı + token + tutarda başka açık (`PENDING`/`DETECTED`) giden satır varsa araç reddeder (`AMBIGUOUS_ROW_MATCH`, yönetici kararı). Cevap vermeyen servis = ret. Araç para göndermez; satıra hash yazar, satır `DETECTED` olur ve olağan onay işi aynı beklentiyle zincirden bitirir. **T172a — TRON servisi de aynı sözleşmeyi sunar** (`sidecar-blockchain`, `POST /api/transfer/verify`, gövde sözleşmesi `sidecar-blockchain/contracts/transfer-verify/`, iki yanın testi aynı dosyaları okur): `txHash` 64 onaltılık hane (öneksiz), adresler base58; servis **solidity** düğümünün `walletsolidity/gettransactioninfobyid`'sini okur (yalnız geri dönülmez işlem görülür; bilinmeyen kimlik `{}` → `NOT_FOUND`), `receipt.result = SUCCESS` değilse `REVERTED`, sonra token kontratının (20 bayt hex) tam üç konulu `Transfer` log'unu alıcıya, gönderenden (verilmişse), tam tutarda (tek kelimelik veri) arar; düğüm başka bir kimlik için cevap verirse ya da HTTP hatası 502. TRON'un durum okuması (`GET /api/transfer/status`) beklenti taşımaz; kesinlik ≥ 20 onay + `SUCCESS`.
- **Geri dönenin yerine (T179, ⚠ PARA; öneriyle kaydedildi — ⚠):** kimlik başına tek imza kuralının tek istisnası. `payout`, `refund` ve `sweep` gövdesi isteğe bağlı `replacesRevertedTxHash` alır. **Günlükte kimliğin kaydı varsa** servis yeni işlemi yalnız şu üçü birden doğruysa imzalar: hash bu kimliğin günlükteki **son** kaydının bir denemesidir, zincirde `finalized` ve `status = 0`'dır, istek (alıcı, tutar, token, gönderen) kayıtla aynıdır. Yeni kayıt `<kimlik>:r1`, sonra `:r2`… adıyla, **yeni nonce**'la ve imzadan önce günlüğe yazılır; aynı istek tekrarlanırsa aynı yeni işlem döner. **Günlükte kimliğin hiç kaydı yoksa** yalnız zincire bakılır (`requireRevertedOnChain`): hash `finalized` ve `status = 0` olmalı, göndereni isteğin hesabı, hedefi token kontratı olmalıdır; tutar ve alıcı makbuzdan okunamaz. O zaman kimlik ilk kez, kendi adıyla imzalanır; öteki bütün denetimler (nonce kuralı dahil) aynen çalışır. Bu kolda hash henüz kesin değilse ya da makbuzu yoksa `REVERTED_HASH_NOT_FINAL` (geçici): hiçbir şey imzalanmaz, backend yeniden sorar. Makbuz okunamazsa da geçicidir. Hash tutmuyorsa hiçbir şey imzalanmaz (`REVERTED_HASH_MISMATCH`; backend bunu "kimlik altında imza var" sayar). Alan yoksa davranış değişmez: geri dönmüş kimlik eski hash'le cevaplanır. **Eski imaj** `:r1` kaydını tanımaz ve açılmaz (`TX_JOURNAL_CORRUPT`). Örnek `contracts/transfer-payout/replacement.request.json`.
- **Beklenen gönderen (T179 doğrulama tur 2, ⚠ PARA):** `payout` ve `source: "HOT_WALLET"` iade gövdesi isteğe bağlı `expectedFromAddress` taşır: backend'in satıra damgayla birlikte yazdığı sıcak cüzdan. Günlükte imzası olan kimlik önce ondan cevaplanır. Yeni imza gerekiyorsa ve servisin sıcak cüzdanı farklıysa imzalanmaz: önce **beklenen** hesabın nonce'u okunur, günlük orada gerideyse `JOURNAL_BEHIND_CHAIN` (satır belirsiz kalır), değilse `HOT_WALLET_MISMATCH` (`deferred`; satır bekler). Alan yoksa denetim yapılmaz.
- **İmza günlüğü okuması (T179):** `POST /api/transfer/signing-record { network, blockchainTransactionId, from }` → `200 { record, sender }` (`contracts/signing-record/`). `record`: kimliğin son kaydı (`hashes`, `nonceConflict`, zincirden okunan `mined`) ya da `null` (hiç imzalanmamış). `sender`: `journalNext`, `latestNonce`, `pendingNonce`, `missingNonces` (zincirde kullanılmış, günlükte kaydı olmayan nonce sayısı). Salt okunur; düğüm cevap vermezse 502.

#### 3.7.7 Ücret politikası (öneriyle kaydedildi — ⚠)

- **Sweep ve payout:** ağ ücretini platform **bir tavana kadar** üstlenir. Alıcıya ayrı bir ağ ücreti satırı eklenmez; satıcının alacağından ağ ücreti düşülmez. Örnek: 20 $'lık satışta alıcı 20,40 öder, satıcı 20,00 alır (11 §F8 K8).
- **Tavanın üstünde** sweep, payout, iade ve soğuk aktarım gönderilmez (iade ve soğuk aktarım T152 yönetici kararlarıyla — aşağıdaki "İade"): transfer bekler ve alarm verir; ücret tavanın altına inince kendiliğinden gönderilir. Sweep mutabakat doğrulandıktan **sonra** çalışır — teslimden en erken 7 gün + Steam'in gün sınırı payı + iki görüş (≥ 60 dk) sonra (05 §3.3, 02 §4.5.1); bu yüzden tavanın üstündeki bir sweep'in beklemesi pencereye sığmaz ve **sabit bir üst sınırı yoktur**. Beklerken o işlemin payout'u da bekler (payout kendi sweep'i `CONFIRMED` olmadan çıkmaz — §3.7.6) ve admin alarmı verilir (aşağıdaki "bekle" eşiği).
- **Tavan: işlem başına 0,50 $** (öneriyle kaydedildi — ⚠) (T142). Sweep işlemi (yakıt gönderimi + sweep) için 0,50 $, payout için ayrıca 0,50 $; satış başı en çok **1,00 $**. Tavan gönderim anında canlı ETH/USDT kuruyla gwei'ye çevrilir: T142'nin referans örneğinde sweep tavanı = 0,50 $ ÷ (67.201 gas × ETH fiyatı), payout tavanı = 0,50 $ ÷ (64.031 gas × ETH fiyatı); bugün (ETH 2.364,48 $) bu ~3,1 ve ~3,3 gwei'dir. **T159a'dan beri (yönetici kararı, ⚠ PARA) gas sabit varsayılmaz:** bölen, akışın kendi işlemlerinin `eth_estimateGas` tahminidir (token işlemi tahmin + %10, yakıt kendi tahmini); 67.201 / 64.031 / 85.031 yalnız ölçüm ve örnektir (aşağıda "Uygulandı (T159a)"). **Tavan işlem başına uygulanır (yönetici kararı, T152 doğrulaması ⚠):** imzalanan işlemin en kötü ücreti `gasLimit × maxFeePerGas` tavanı (wei) aşmaz; gas başına tavan, gas tahmini referansın üstündeki bir işlemde tavanı aşıyordu (136.000 gas tahmini → gas limiti 149.600 × 2,05 gwei ≈ 0,725 $). Gönderim, `gasLimit × (baseFee + tip)` tavanın altındaysa yapılır. ETH kuru alınamazsa sweep ve payout bekler (fail-closed). Tavan ve "bekle" eşiği ağ başına ayardır (02 §16.2, 06 §1.4; anahtar adları T148/T149).
- **"Bekle" eşiği: 3 saat** (öneriyle kaydedildi — ⚠) (T142). Tavan yüzünden **3 saat kesintisiz** bekleyen bir sweep ya da payout admin alarmı verir. Beklemenin başlaması alarm değildir, yalnız metriktir; olağan bekleme yarım saat sürer.
- **Ölçüm (T142, 2026-10-17; satış başı gas = yakıt 21.000 + sweep 41.273 + payout 63.209 = 125.482; fiyatlar ETH 2.364,48 $ ile):**
  - Bugün (blok 26.214.992): baseFee 0,167 + tip 0,050 = 0,217 gwei → satış başı **0,064 $**.
  - Son 30 gün (215.040 bloğun tamamı): etkin fiyat (baseFee + son 20 bloğun medyan tip'i) p50 0,18 · p90 1,45 · p99 5,82 · p99,9 19,7 · en yüksek 38,7 gwei → satış başı p50 **0,054 $** · p90 0,43 $ · p99 1,73 $.
  - Son 365 gün (her gün bir 1.024 blokluk pencere, 373.760 blok): p50 0,12 · p90 0,68 · p99 3,34 · p99,9 7,39 · en yüksek 168 gwei → satış başı p50 **0,035 $** · p99 0,99 $.
  - 2025-10-10 çöküşü (6.144 blok): p50 2,47 · p90 51,5 · p99 360 · en yüksek 552 gwei. O günün ETH fiyatıyla (~3.950 $) en pahalı blokta satış başı ~274 $ (2026-10-04 araştırmasının "~254 $"ının ölçülmüş karşılığı).
  - Tavanda bekleme (~3 gwei eşiği): 365 günde blokların %1,2'si, son 30 günde %3,1 tavanın üstünde. Son 30 günde 10 dakikadan uzun **29 bekleme**; medyanı 26 dk, p90'ı 1,7 sa, en uzunu **2,06 sa**. 2025-10-10 çöküşünde en uzun bekleme **6,45 sa**. 3 saatlik alarm olağan günlerde susar, çöküş gibi günlerde çalar.
  - Gerekçe: medyan satış ~0,05 $ tutar; 0,50 $'lık tavan buna ~10 kat pay bırakır, platformun satış başı maliyetini 1 $'la sınırlar ve beklemeyi zamanın %1–3'üne indirir (TRON'da payout bugün 2,29–4,53 $).
- **İade:** iadenin **ölçülen** ağ ücreti iade tutarından düşülür (02 §4.6) — reddedilen ödeme iadeleri dahil (§3.4, T159a). **Ücret tavanı iadeyi de durdurur** (T152 yönetici kararı 2026-10-18, öneriyle kaydedildi — ⚠): tavan üstünde iade bekler ve aynı 3 saatlik alarm geçerlidir; platform iadede tahmin edilemeyen yüksek bir ücret ödemez. İade tavanının referans gas'ı **85.031** (yakıt 21.000 + ilk kez USDT alan adrese transfer 64.031, §3.7.5) — 0,50 $ ve 2.364,48 $/ETH ile ~2,49 gwei. T159a'dan beri bu bir ölçümdür: tavan iadenin ve yakıtının **tahmini** gas'ına bölüşülür (mainnet bugün ilk kez alan adrese 70.435 + 21.000; Sepolia'da 168.300 + 207.391). En düşük iade eşiği ağ başına ayardır (öneriyle kaydedildi — ⚠) — **uygulandı (T149):** `blockchain.ethereum.min_refund_threshold_ratio` (2,0); canlı tahmin kullandığı için Ethereum'da yalnız tozu engeller.
- **Uygulanan kısım (T149):** alıcıya satır yok (kabulde `networkFeeAmount` `"0.00"`, toplam fiyat + komisyon); payout hesabı satıcının alacağından kesinti yapmaz (`RefundDecisionService.ResolveSellerPayoutAsync` Ethereum'da fiyatı döner; payout satırına tahmin yine yazılır). Tavanın gönderimde uygulanması (gwei'ye çevrim hesabı T154'te, aşağıda md. 6), tavanın üstünde bekleme ve 3 saat alarmı Ethereum gönderim/yakıt görevlerinin işidir (T152, T153, T158).
- **Ücret tahmini** wei cinsinden alınır ve backend'e hassasiyet kaybı olmadan (metin olarak) ulaşır; USDT'ye çevrim canlı ETH/USDT kuruyla yapılır (T154). Gerçekleşen ücret makbuzdan okunup kaydedilir, tahsil edilmez (§3.1a ilkesi). **Uygulandı (T154, 2026-10-18)** — kararlar 11 §F8 "T154 kararları" (öneriyle kaydedildi — ⚠):
  1. **Gas:** `eth_estimateGas` ile **tam bu transfer** (gönderen, token kontratı, `transfer(alıcı, tutar)`), açık blok numarasıyla (son blok). Gas fiyatı gönderilmez, bu yüzden düğüm gönderenin ETH bakiyesini sormaz — depozit, yakıt gelmeden fiyatlanabilir. Revert (bakiye yok, gönderen kara listede) `FEE_ESTIMATE_SIMULATION_FAILED` (502, TRON'daki gibi) → backend yedeği.
  2. **Gas fiyatı:** `eth_feeHistory` son 20 blok — bir sonraki bloğun base fee'si (dizinin son elemanı) ve blokların medyan tip'inin medyanı (T142'nin "son 20 bloğun medyan tip'i"). Beklenen fiyat = base + tip; üst fiyat = 2 × base + tip.
  3. **Kim ne öder:** gönderen **sıcak cüzdansa** (payout, sweep sonrası iade) ücret = gas × beklenen fiyat. Gönderen **depozitse** (sweep öncesi iade) yakıt cüzdanı önce depozite gas × üst fiyat kadar ETH gönderir (§3.7.5); artık depozitte kalır ve toplanmaz, bu yüzden ücret = **yakıtın tamamı** + yakıt gönderiminin kendi gas'ı × beklenen fiyat. **T169a (proje sahibi kararı 2026-10-21 — ⚠ PARA):** yakıt, imzacının gönderdiği gibi "ihtiyaç − depozitin ETH'si"dir; servis depozitin bakiyesini aynı blokta okur (`depositBalanceWei` cevapta) ve ihtiyacı karşılayan depozitte kesinti 0'dır (§3.1a "İadenin tam maliyeti"). **T159a:** yakıtın gas'ı sabit 21.000 değil, yakıt cüzdanından bu depozite 1 wei'lik düz ETH gönderiminin `eth_estimateGas`'ıdır (depozitin hesap durumu dahil; mainnet 21.000, Sepolia'da yeni hesaba 207.391); yakıtın tamamı imzacının gas limitinden boyutlandığı için depozit yolunda token gas'ı **tahmin + %10**'dur (`gasLimit` alanı) ve bahşiş imzacınınkiyle aynı kuralla seçilir (üst orta değer, en az 0,01 gwei). Yakıt gönderiminin ücretinin iade kesintisine girmesi TRON'daki depozit açılış ücretinin alıcıya kesilmesinin eşidir (2026-10-02 sahip kararı, §3.1a adım 4). Ethereum depozit iadesinde alıcıdan yakıtın tamamı + yakıt gönderim ücreti kesilir (bugün ~0,05 $) — yönetici kararı (T154 doğrulaması) ⚠, F8 gate'te gösterilecek.
  4. **USDT:** wei × kur (mikro-USDT tamsayısı) → 2 haneye **yukarı**; para hiçbir yerde double'dan geçmez. Cevapta bütün tamsayılar ondalık metindir; backend `feeUsdt`'yi `feeWei` ve `ethPriceUsdt`'den aynı tamsayı aritmetiğiyle yeniden türetir, kuruşu tutmazsa tahmini reddeder ve yedeği keser. Backend'in `blockchain.ethereum.max_charged_gas_fee_usdt` (10,0) tavanı aynen geçerli (aşan tahmin reddedilir, yedek kesilir).
  5. **ETH/USDT kuru** (`EthPriceService`): Binance `GET /api/v3/avgPrice?symbol=ETHUSDT` (5 dk ortalama — tek bir uç işlem fiyatı oynatmaz; `closeTime` son işlem) birincil, CoinGecko `simple/price?ids=ethereum&include_last_updated_at=true` ikincil; ikisi de anahtarsız ve ücretsiz (Binance istek ağırlığı 2, IP başına dakikada 6.000; CoinGecko anahtarsız IP başına sınırlı, Demo planı dakikada 100). Her yenilemede ikisine de sorulur; sonuç 5 dk önbellekte (saatte ~12 istek). Bir kaynağın cevabı ancak şu koşullarda geçerlidir: düz pozitif ondalık, **1–1.000.000 USDT** bandında (birim kayması ya da yanlış parite dışarıda kalır), kendi zaman damgası **10 dk**'dan taze (duran piyasa ya da donmuş önbellek HTTP 200 ile eski fiyat döner). İki geçerli cevap en çok **%2** farkla uyuşmalı (birincilin değeri kullanılır); uyuşmazlarsa ikisine de güvenilmez. Tek geçerli cevap (öteki kaynak düşük) yalnız **referans fiyata** — son 24 saatte **iki kaynağın uyuştuğu** fiyat — **±%20** içindeyse kullanılır; daha büyük hareketi iki kaynak birlikte doğrulamalı. Referansı **yalnız iki kaynağın uyuşması** ilerletir: tek kaynaktan kabul edilen fiyat kullanılır ve önbelleğe girer ama bir sonraki ±%20 kontrolünün tabanı olmaz ve 24 saatlik pencereyi yeniden başlatmaz (yönetici kararı, T154 doğrulaması ⚠ — yoksa tek kaynak her 5 dk'lık yenilemede %20 kaydırarak 1 saatte 2.000 → 16.128'e çıkabilirdi). Servis yeni açılmışsa (referans yok) **tek kaynak yetmez**, iki kaynak şarttır (yönetici kararı, T154 doğrulaması ⚠). Bu şartın bedeli: Binance bazı bölgelerden erişimi **HTTP 451** ile reddeder; üretim sunucusu oradaysa ve CoinGecko'yla uyuşma hiç kurulamıyorsa servis hiç fiyat kabul edemez — geçici kesinti değil, kalıcı durumdur; deploy öncesi iki uca erişim probu DEPLOY_RUNBOOK §B ve 11 T158 (e). Güvenilir cevap yoksa son kabul edilen fiyat **60 dk**'ya kadar kullanılır (TRON'la aynı tolerans), sonra `ETH_PRICE_UNAVAILABLE` (502): iade yedeği kesilir, tavan kur istediği için sweep, payout, iade ve soğuk aktarım bekler (T152).
  6. **Ücret tavanının gwei'ye çevrimi** (`feeCapPerGasWei`): tavan ÷ (gas × kur), **aşağı** yuvarlanır (0,50 $, 67.201 gas, 2.364,48 $ → 3.146.723.791 wei ≈ 3,15 gwei); kur yoksa hesap yapılmaz. Tavanı gönderimde uygulayan T152/T153.
  7. **Gerçekleşen ücret:** durum cevabında `realizedFeeWei` (metin) = makbuz `gasUsed × effectiveGasPrice`; backend `BlockchainTransaction.RealizedFeeWei`'e (`decimal(38,0)`, 06 §3.8) yazar. Bozuk ya da sayı olarak gelen değer NULL + uyarı, onayı engellemez. Durum ucu T152'nin.
- **Uygulandı (T152):** tavan **imzacıda** uygulanır. Backend, admin ayarı `blockchain.ethereum.fee_cap_usd_per_transfer`'i (0,50) sweep, payout, iade ve soğuk aktarım isteğinde `feeCapUsd` olarak gönderir (tek kaynak admin ayarı; değişiklik bir sonraki turda geçerli). Servis tavanı mikro-dolar ve wei üzerinden tamsayı hesapla **işlemin ücret bütçesine** (wei) çevirir — **işlem başına, yönetici kararı (T152 doğrulaması 2026-10-18) ⚠**: bütçe = `feeCapUsd ÷ ETH fiyatı × (transfer gas'ı ÷ referans gas)`, aşağı yuvarlanır. Payout ve soğuk aktarımda yakıt yoktur, işlem tavanın tamamını alır (0,50 $ ve 2.364,48 $/ETH → 211.462.985.519.014 wei); iki depozit akışında yakıt gönderimi (T153) aynı 0,50 $'dan ödenir, depozitin kendi işlemi payını alır — **T159a'dan beri tahmini gas'larla:** token işleminin gas limiti / (token gas limiti + yakıtın tahmini gas'ı); mainnet tarifesinde sweep 50.822 / 71.822 (149.633.424.995.786 wei). T159a öncesi sabit referanslar (sweep 46.201 / 67.201 → 145.381.785.895.507 wei, iade 64.031 / 85.031 → 159.238.235.770.107 wei) artık hesapta kullanılmaz. Ücret = taban ücret (`latest` bloğun `baseFeePerGas`'ı) + bahşiş (son 20 bloğun `eth_feeHistory` medyanı, en az 0,01 gwei — anahtarsız bir uç `eth_maxPriorityFeePerGas`'a 0 döndü); gas limiti = tahmin + %10; `maxFeePerGas = min(2 × taban + bahşiş, ⌊bütçe ÷ gas limiti⌋)` — böylece `gasLimit × maxFeePerGas ≤ bütçe`. Ücret artırma da aynı sınırda durur, imzacı da işlemi bu sınıra göre denetler. `gasLimit × (taban + bahşiş) > bütçe` ise ya da ETH fiyatı yoksa imza **yok**: 503 `FEE_ABOVE_CAP` / `ETH_PRICE_UNAVAILABLE` + `deferred: true`; backend satırı yeniden deneme hakkı harcamadan `PENDING` tutar. **ETH fiyatı T154'ün `EthPriceService`'inden gelir — ücret tahminiyle aynı örnek** (main bütünleştirmesi: `wiring.ts` `buildOutbound` tek fiyat servisi kurar; tavan ile tahmin aynı fiyatı, önbelleği ve referansı kullanır, `wiring.test.ts`). Güvenilir fiyat yoksa (md. 5) tavanlı gönderim bekler (fail-closed). Soğuk aktarım da tavana bağlıdır (yönetici kararı 2026-10-18, öneriyle kaydedildi — ⚠). İade de tavana bağlıdır (yönetici kararı 2026-10-18, öneriyle kaydedildi — ⚠; yukarıdaki "İade").
- **"Bekle" alarmı (T152):** servis her bekleyen gönderimin kesintisiz bekleme başlangıcını günlük dizininde saklar (yeniden başlatma saati sıfırlamaz; backend 15 dk boyunca sormazsa bekleme biter). Metrik `skinora_ethereum_transfer_wait_seconds{kind="fee_cap"|"unmined"|"gas"}` ve eşik `skinora_ethereum_transfer_wait_alarm_seconds` (`ETHEREUM_FEE_CAP_WAIT_ALARM_SECONDS`, 10.800 — backend ayarı `blockchain.ethereum.fee_cap_wait_alarm_minutes` × 60 ile eşit tutulur, DEPLOY_RUNBOOK §D); alarm `ethereum-transfer-wait`: tavan/kur yüzünden imzalanmamış **ya da** imzalanıp bloğa girmemiş bir gönderim eşiği aşınca (öneriyle kaydedildi — ⚠).

#### 3.7.8 Hata senaryoları ve bağımlılık riski

| Senaryo | Etki | Karar |
|---|---|---|
| Birincil RPC hata veriyor / sınırlıyor | Okuma ve yayın gecikir | Yedek sağlayıcıya geçilir (T150). Sınır hataları ölçüldü: 429 / `-32005 rate limit exceeded`, aralık hatası (`-32600` / `-32602`), sonuç sayısı hatası, PublicNode'da `403 Archive requests require a personal token` (T142) **T150 ✓** (`RpcClient`: yedeğe geçiş, sınır hatasında aralığı yarıya bölme, `skinora_ethereum_rpc_failover_total`) |
| Sağlayıcı hata vermeden eksik log döndürür | Ödeme görülmez | Adres listesi tek sorguda en çok 1.000 (§3.7.4 "Sorgu"); Tenderly 5.000'lik listede sessizce eksik döndü (T142). Bakiye mutabakatı, log'un kaçırdığı ödemeyi yakalayan ikinci yoldur |
| İki sağlayıcı da erişilemez | Ethereum'da izleme ve gönderim durur | Ethereum işlemlerinin timeout'u donar, admin alarmı; TRON çalışır (§3.0) |
| `finalized` ilerlemiyor | Yeni ödeme kabul edilemez | Alarm (T158); dondurma kuralı §3.7.4. Olağan gecikme 12,8–18,8 dk ölçüldü (T142); alarm, son `finalized` bloğun zaman damgası **30 dakikadan** eskiyse çalar (öneriyle kaydedildi — ⚠) **T150:** metrik `skinora_ethereum_finalized_block_age_seconds` (scrape anında bloğun zaman damgasından) ve alarm kuralı `ethereum-finalized-stalled` (yaş / servisin yayımladığı eşik > 1) eklendi **T158 ✓:** runbook DEPLOY_RUNBOOK §J.2. Kural `or vector(0)` ile yazıldığı için **servis kapalıyken susar**; servisin düşmesini backend'in sağlık yoklaması (`BLOCKCHAIN_ETHEREUM` kesinti bildirimi + dondurma) görür |
| Gas fiyatı tavanın üstünde | Sweep / payout / iade / soğuk aktarım bekler | §3.7.7; 3 sa sonra `ethereum-transfer-wait` (servis) ve `outbound-transfer-stuck` (backend, ağ başına) alarmları |
| ETH/USDT kuru alınamıyor, eski ya da aykırı (bant dışı, iki kaynak %2'den fazla ayrışıyor, tek kaynak %20'den fazla sıçradı) | Ücret USDT'ye çevrilemez | Son kabul edilen kur 60 dk'ya kadar kullanılır; sonra `ETH_PRICE_UNAVAILABLE`: iade backend'in yedek ücretini keser, sweep / payout / iade / soğuk aktarım bekler (tavan kur ister, fail-closed; T152). Ayrışma ve sıçrama hata log'u yazar (§3.7.7 madde 5). Binance bölge engeli (HTTP 451) + açılıştaki iki kaynak şartı = sunucunun konumundan gelen **kalıcı** fiyat yokluğu; deploy öncesi erişim probu (DEPLOY_RUNBOOK §B, 11 T158 (e)) **T154 ✓** |
| Takılan işlem (düşük ücret) | Gönderim kesinleşmez | Aynı nonce ile ücret artırma (§3.7.6) |
| Ağın gas tarifesi değişir (yeni hard fork hesap / durum oluşturmayı pahalılaştırır — Sepolia 2026-10-19: yeni hesaba ETH 204.600, ilk token alımı ~153.000) | Sabit gas'la imzalanan yakıt zincirde geri dönerdi (ücret yanar, sweep / iade durur — T159 B1) | **T159a ✓:** hiçbir gas sabit varsayılmaz; yakıt ve token gönderimi `eth_estimateGas` ile, tavan tahminlere bölüşülür (§3.7.5 "Uygulandı (T159a)"). Pahalılaşan tarife tavanı aşarsa `FEE_ABOVE_CAP` beklemesi + 3 sa alarm |
| `eth_estimateGas` alınamıyor (düğüm hatası, taşıma arızası) | Gönderim fiyatlanamaz | İmza yok, 503 `GAS_ESTIMATE_UNAVAILABLE` (`deferred`) — satır `PENDING`, deneme hakkı harcanmaz (proje sahibi kararı); 3 sa `ethereum-transfer-wait` **T159a ✓** |
| Tahmin anormal (< 21.000 ya da > 1.000.000 gas — kontrat değişikliği, bozuk düğüm cevabı) | Gönderim fiyatlanamaz | İmza yok, 503 `GAS_ESTIMATE_ABNORMAL`, `ethereum-gas-estimate-abnormal` (critical, hemen); ücret tahmini ucu 502 → backend yedeği **T159a ✓** |
| İzleme turu sürekli düşüyor (RPC ya da backend webhook'u) | Yeni ödeme backend'e bildirilmez (aralık yeniden okunur, kayıp yok); ödeme penceresi dolabilir | `skinora_ethereum_monitor_scan_failures_total` → `ethereum-monitor-scan-failing` (15 dk'da > 20, critical) **T158 ✓** |
| Backend webhook imzasını reddediyor (401 — sır uyuşmazlığı) | Olay bildirilemez | Yeniden denenir (olay düşürülmez), `ethereum-webhook-signature-refused` (critical) **T158 ✓** |
| Günlükte olmayan bir hash'in makbuzu satırın transferini taşımıyor | Satır doğrulanamaz | `UNKNOWN` → satır `DETECTED` kalır (fail-closed), `ethereum-transfer-status-unverified` (critical), elle çözüm (DEPLOY_RUNBOOK §J.5) **T158 ✓** |
| RPC yavaş (p95 > 3 sn, 15 dk) | İzleme, mutabakat ve backend bakiye parçaları gecikir | `ethereum-rpc-latency-high` (warning) **T158 ✓** |
| Kesintide giden satırlar birikiyor | Payout / iade / sweep gecikir | `outbound-transfer-backlog` (ağ başına `PENDING` sayısı / yayımlanan eşik > 1, 15 dk; eşik `OutboundQueueAlarm__PendingRowsThreshold` = 25) — en eski satır 3 sa'e ulaşmadan ve TRON'da da görünür **T158 ✓** |
| Backend defter mutabakatı bir ağın bakiyelerini okuyamadı | O turda defter kontrol edilmedi | `reconciliation-network-failed` (warning; sonraki başarılı tur kapatır) **T158 ✓** |
| Yakıt cüzdanının ya da sıcak cüzdanın ETH'si biter | Depozit yakıtlanamaz (`FUEL_WALLET_LOW`) ya da payout gas'sız kalır (`HOT_WALLET_GAS_LOW`); gönderim bekler, para hareket etmez | Bakiye 0,06 ETH tabanının altına inince `ethereum-wallet-eth-low` alarmı; cüzdan elle doldurulur (DEPLOY_RUNBOOK §D adım 8) **T153 ✓** |
| USDT kontratı adresi kara listeye alır | **Gönderen** kara listedeyse transfer düşer; **alıcı** kara listedeyse transfer başarılı olur ve para alıcıda donar (T142 ölçümü) | Gönderen tarafı: simülasyon (`eth_call`) yayından önce düşüşü görür; gönderim yayınlanmaz, admin alarmı. Alıcı tarafı: simülasyon görmez; payout ve iade öncesi `isBlackListed(hedef)` okunur, kara listedeyse gönderim yapılmaz, admin alarmı (öneriyle kaydedildi — ⚠) (§3.7.6) |
| Ethereum tohumu kaybı | Ethereum depozitlerine erişim kaybı; TRON etkilenmez | Ayrı çevrimdışı yedek ve geri yükleme provası (T163) |

---

## 4. Email Servisi

### 4.1 Provider Seçimi

| Kriter | Resend | SendGrid |
|--------|--------|----------|
| API tasarımı | Modern, minimalist REST | Kapsamlı, kurumsal |
| .NET SDK | Community paketi (`Resend.net`) — basit HTTP wrapper da yeterli | Resmi Twilio SendGrid SDK |
| Ücretsiz plan | 3.000 email/ay, 100/gün | 100/gün (~3.000/ay) |
| Ücretli başlangıç | ~$20/ay (50K email) | ~$20/ay (50K email) |
| Deliverability | İyi — DKIM, SPF, DMARC desteği | Çok iyi — endüstri standardı |
| Olgunluk | 2023'te kurulan — yeni ama hızla büyüyen | 2009'dan beri — battle-tested |
| Template desteği | API üzerinden HTML gönderim | Gelişmiş template engine |

**Karar: Resend**

**Gerekçe:**
- MVP için yeterli ücretsiz plan
- Basit API — daha az kod, daha hızlı entegrasyon
- Skinora zaten .NET resource dosyaları (.resx) ile template yönetecek (05 §7.3) — provider'ın template engine'ine ihtiyaç yok
- Deliverability yeterli
- Geçiş maliyeti düşük — abstraction layer ile provider değişikliği birkaç saatlik iş

### 4.2 API Detayları

**Base URL:** `https://api.resend.com`

**Kimlik doğrulama:** API Key (header: `Authorization: Bearer {API_KEY}`)

**Kullanılan endpoint:**

| Endpoint | Method | Amaç |
|----------|--------|-------|
| `/emails` | POST | Email gönderimi |

**Örnek istek:**

```json
{
  "from": "Skinora <noreply@getskinora.com>",
  "to": ["user@example.com"],
  "subject": "İşleminiz tamamlandı — Skinora",
  "html": "<h1>İşleminiz başarıyla tamamlandı...</h1>"
}
```

**DNS ayarları (zorunlu):**

| Kayıt | Tür | Amaç |
|-------|-----|-------|
| DKIM | TXT/CNAME | Email imzalama — spam filtrelerinden geçiş |
| SPF | TXT | Yetkili gönderici sunucu doğrulama |
| DMARC | TXT | DKIM + SPF politikası |
| Return-Path | MX/CNAME | Bounce yönetimi |

**Email türleri (tümü transactional):**

| Tür | Örnek | Şablon |
|-----|-------|--------|
| İşlem bildirimleri | "Item emanete alındı", "Ödeme doğrulandı" | .resx şablon + placeholder'lar |
| Güvenlik | "Cüzdan adresi değiştirildi", "Yeni cihazdan giriş" | .resx şablon |
| Hesap | "Hoş geldiniz", "Hesabınız silindi" | .resx şablon |
| Timeout uyarıları | "Ödeme süreniz dolmak üzere" | .resx şablon |

### 4.3 Hata Senaryoları ve Retry

| Hata | Aksiyon | Retry |
|------|---------|-------|
| API erişilemez (5xx) | Log + retry | Evet — 3 deneme (1dk, 5dk, 15dk) (05 §7.5) |
| Rate limit (429) | Backoff | Evet — exponential |
| Geçersiz email adresi (422) | Log, kullanıcıya bilgi | Hayır |
| API key geçersiz (401) | Admin alert | Hayır |
| Webhook olayları (async) | Aşağıdaki olay matrisine göre işlenir | Platform outbound retry yok; inbound redelivery Resend/Svix tarafından yapılır |
| Geçici hata — immediate retry'lar tükendi | Outbox kaydı `DEFERRED` state'e alınır — arka plan job'ı ile artan aralıklarla (30dk, 1sa, 4sa) yeniden denenir. Platform içi bildirim zaten gönderilmiş — email tek kanal değil. | Evet — arka plan job ile |
| Kalıcı hata (422, email.failed, email.suppressed) | Outbox kaydı `FAILED` olarak kapatılır — retry yapılmaz. Log + admin alert. | Hayır |

**Resend Webhook Olay Matrisi:**

| Event | Aksiyon |
|-------|---------|
| `email.bounced` | Email adresini invalid/suppressed olarak işaretle. Kullanıcıya platform-içi bildirim: "Email adresinize ulaşılamıyor, lütfen güncelleyin." |
| `email.delivery_delayed` | Adresi kapatma — geçici sorun. Log + monitoring seviyesi artır. Tekrarlayan delay'lerde admin alert. |
| `email.complained` | Spam şikayeti — email kanalını devre dışı bırak (kullanıcı tekrar aktif edebilir). Log + admin dashboard'da görünür. |
| `email.failed` | Gönderim kalıcı olarak başarısız (Resend tarafı). Log + admin alert. Aynı mesaj için retry yapılmaz — outbox kaydı `FAILED` olarak kapatılır. |
| `email.suppressed` | Adres Resend suppression listesinde — email kanalını devre dışı bırak, gönderim durdur. Kullanıcıya platform-içi bildirim: "Email adresiniz kara listede, lütfen farklı bir adres girin." |

**Bounce Webhook Güvenliği:**

| Konu | Karar |
|------|-------|
| Endpoint | `POST /webhooks/resend` (07 webhook endpoint'leri ile tutarlı) |
| İmza doğrulama | Resend, Svix altyapısı kullanır — `svix-id`, `svix-timestamp`, `svix-signature` header'ları doğrulanmalı |
| Raw body | İmza doğrulama için request body raw (unparsed) olarak okunmalı — middleware JSON parse'dan önce raw body'yi yakalamalı |
| Idempotency | `svix-id` header'ı event-id olarak kullanılır — aynı event-id ile gelen duplicate webhook ignore edilir (DB'de processed event tablosu) |
| Replay koruması | `svix-timestamp` ile 5 dakikadan eski event'ler reddedilir |
| Başarısız doğrulama | 401 dön, event işlenmez |
| Persistence başarısız | 2xx dönülmez (5xx dön) — Svix redelivery tetiklenir. Event-id idempotency ile duplicate koruması sağlanır. Transient DB hatalarında event kaybolmaz. |
| Signing secret | Resend dashboard'dan alınan webhook signing secret (§9.2'de credential envanterine eklenmiştir) |

### 4.4 Bağımlılık Riski

| Senaryo | Etki | Mitigasyon |
|---------|------|-----------|
| **Resend API down** | Email bildirimleri gitmez | Platform içi bildirimler her zaman aktif (05 §7.4). Telegram/Discord kanalları yedek. Outbox pattern ile email'ler kuyrukta bekler, servis dönünce gönderilir. |
| **Resend kapanırsa** | Provider değişikliği gerekir | Abstraction layer (IEmailSender interface) ile SendGrid'e geçiş birkaç saatte yapılabilir |
| **Domain kara listeye alınırsa** | Email'ler spam'e düşer | DKIM/SPF/DMARC yapılandırması + dedicated IP (ücretli planda) |

---

## 5. Telegram Bot API

### 5.1 Bot Kurulumu ve Bağlantı

**Bot oluşturma:** Telegram üzerinde `@BotFather` ile:
1. `/newbot` komutu → bot adı ve username belirlenir
2. Bot token alınır (format: `123456789:ABCdefGhIJKlmNoPQRsTUVwxYZ`)

**Kullanıcı-bot bağlantı akışı (Deep Link):**

```
1. Kullanıcı Skinora'da profil ayarlarından "Telegram Bildirimlerini Aç" tıklar
2. Skinora benzersiz bir bağlantı kodu üretir (örn: "abc123xyz")
3. Kullanıcı deep link'e yönlendirilir: https://t.me/{bot_username}?start=abc123xyz
4. Telegram açılır, kullanıcı /start butonuna basar
5. Bot, start parametresindeki kodu Skinora backend'e doğrulatır
6. Backend kodu User ile eşleştirir → chat_id kaydedilir (06: UserNotificationPreference)
7. Kullanıcıya "Bağlantı başarılı" mesajı gider (hem Telegram hem platform)
```

**Bağlantı kodu yaşam döngüsü:**

| Konu | Karar |
|------|-------|
| TTL | 10 dakika — süre aşımında kod otomatik geçersizleşir |
| Kullanım | Single-use — başarılı eşleşmeden sonra anında invalidate edilir |
| Session binding | Kod üretilirken aktif kullanıcı session'ına bağlanır — farklı session'dan kullanılamaz |
| Brute-force koruması | Aynı kullanıcı için 5 başarısız doğrulama denemesinden sonra kod geçersizleşir, yeni kod üretilmesi gerekir |
| Entropy | En az 122 bit efektif rastgelelik — UUIDv4 (122 bit random + 6 bit version/variant) veya 128+ bit CSPRNG tabanlı opaque token |

**Bot token yönetimi:**
- Production: Docker Secrets / vault (05 §3.5)
- Development: `.env` dosyası
- Token değişikliği: BotFather'da `/revoke` → yeni token → redeploy

### 5.2 API Detayları

**Base URL:** `https://api.telegram.org/bot{token}/`

**Kullanılan method'lar:**

| Method | Amaç |
|--------|-------|
| `sendMessage` | Bildirim gönderimi |
| `setWebhook` | Webhook URL ve `secret_token` ayarı (kurulum sırasında bir kez) |

**Webhook vs Polling:**

| Yaklaşım | Karar |
|----------|-------|
| MVP | **Webhook** — Telegram yeni mesajları Skinora endpoint'ine push eder |
| Webhook URL | `https://getskinora.com/api/v1/webhooks/telegram` |
| Neden webhook? | Polling gereksiz yük oluşturur, webhook anlık teslimat sağlar |
| Endpoint | `POST /webhooks/telegram` (07 §5.11b W1) |
| Güvenlik | `setWebhook` çağrısında `secret_token` parametresi zorunlu. Handler, gelen her update'te `X-Telegram-Bot-Api-Secret-Token` header'ını doğrular — eşleşmezse 401 döner, update işlenmez (07 §5.11b). |
| Idempotency | Telegram başarısız webhook teslimatlarını yeniden dener. Handler, gelen her update'in `update_id` değerini kontrol eder — daha önce işlenmiş `update_id` tekrar gelirse no-op (skip). İşlenmiş `update_id`'ler kısa süreli cache'te (Redis, TTL: 24 saat) tutulur. Bu kural özellikle `/start` deep-link bağlama akışında aynı kodun tekrar işlenmesini önler. |

> **Not:** `getUpdates` yöntemi Telegram'da webhook ile karşılıklı dışlayıcıdır — webhook kuruluyken `getUpdates` çağrılamaz. MVP'de yalnızca webhook kullanılır. `getUpdates` yalnızca webhook kurulmadan önce test/debug amacıyla kullanılabilir.

**Mesaj formatı:**

| Konu | Karar |
|------|-------|
| Format | Markdown V2 (`parse_mode: "MarkdownV2"`) |
| Escaping | MarkdownV2 `_ * [ ] ( ) ~ \ > # + - = \| { } . !` karakterlerinin escape edilmesini zorunlu tutar. Tüm user-generated ve item-derived string'ler (item adı, kullanıcı adı, transaction notu) mesaja gömülmeden önce MarkdownV2 escape helper'ından geçirilir. |
| Dil | Kullanıcının platform dil tercihine göre (05 §7.3) |
| Maksimum uzunluk | 4096 karakter |

### 5.3 API Limitleri

| Limit | Değer |
|-------|-------|
| Mesaj gönderimi (aynı chat) | 1 mesaj/saniye |
| Mesaj gönderimi (farklı chat'ler) | 30 mesaj/saniye |
| Grup mesajı | 20 mesaj/dakika (per group) |
| Webhook eşzamanlı bağlantı | 1-100 arası (varsayılan 40). Skinora production'da `max_connections=40` kullanır — MVP trafiği için yeterli. |

**setWebhook kurulum parametreleri:**

| Parametre | Skinora değeri | Açıklama |
|-----------|---------------|----------|
| `url` | `https://getskinora.com/api/v1/webhooks/telegram` | Webhook endpoint URL |
| `secret_token` | Production secret (§9.2) | `X-Telegram-Bot-Api-Secret-Token` header doğrulaması için |
| `max_connections` | `40` (varsayılan) | Eşzamanlı bağlantı limiti — MVP trafiği için yeterli |
| `allowed_updates` | `["message"]` | Yalnızca mesaj update'leri alınır — gereksiz update türleri filtrelenir |
| `drop_pending_updates` | `true` (ilk kurulumda) | Bot yeniden başlatıldığında eski update'ler atlanır |

**Platform stratejisi:** Bildirimler sıralı kuyrukta gönderilir, chat başına 1 mesaj/saniye limiti aşılmaz.

### 5.4 Hata Senaryoları ve Retry

| Hata | Kod | Aksiyon | Retry |
|------|-----|---------|-------|
| Rate limit | 429 | `retry_after` değerini bekle | Evet — Telegram'ın belirttiği süre kadar |
| Mesaj gönderilemedi | 403 (Forbidden) | Birden fazla nedeni olabilir (aşağıya bakınız) — `error_description` değerine göre ayrıştırılır | Hayır |
| Chat bulunamadı | 400 (Bad Request) | Chat ID geçersiz — bağlantı kopmuş | Hayır — kullanıcıya tekrar bağlanma uyarısı |
| Telegram API down | 5xx | Log + retry | Evet — 3 deneme (1dk, 5dk, 15dk) |

**403 neden ayrıştırma (Telegram `error_description` değerine göre):**

| Error description | Neden | Aksiyon |
|-------------------|-------|---------|
| `Forbidden: bot was blocked by the user` | Kullanıcı botu engelledi | Telegram kanalını devre dışı bırak, kullanıcıya platform-içi bildirim |
| `Forbidden: user is deactivated` | Telegram hesabı silinmiş/deaktif | Telegram kanalını devre dışı bırak |
| `Forbidden: bot can't send messages to bots` | Chat ID bir bota ait | Log + bağlantıyı sil (veri tutarsızlığı) |
| `Forbidden: bot can't initiate conversation with a user` | Kullanıcı botu hiç /start'lamadı veya conversation geçmişi silindi | Kullanıcıya "Telegram botunu tekrar başlatın" yönlendirmesi |
| Diğer 403 | Bilinmeyen neden | Log + admin alert, kanal geçici devre dışı |

### 5.5 Bağımlılık Riski

| Senaryo | Etki | Mitigasyon |
|---------|------|-----------|
| **Telegram API down** | Telegram bildirimleri gitmez | Platform içi bildirimler her zaman aktif. Email yedek kanal. Outbox pattern ile kuyrukta bekler. |
| **Bot token sızdırılırsa** | Bot kötüye kullanılabilir | Anında `/revoke` → yeni token → redeploy. Chat ID'ler güvende — yeni token ile bildirim devam eder. |

---

## 6. Discord Bot API

### 6.1 Bot Kurulumu ve Bağlantı

**Bot oluşturma:** Discord Developer Portal (`https://discord.com/developers/applications`):
1. Yeni Application oluştur
2. Bot sekmesinden bot ekle
3. Bot token al
4. OAuth2 scope: `identify` (minimum — yalnızca kullanıcı kimliği bağlama için)

**MVP Guild Install (Skinora Discord sunucusu):**

MVP'de bot DM gönderebilmesi için mutual guild önkoşulu kullanılır. Bunun için:

| Adım | Açıklama |
|------|----------|
| 1. Sunucu oluştur | Skinora resmi Discord sunucusu oluşturulur |
| 2. Bot invite | Bot, Skinora sunucusuna invite edilir. Invite URL scope'ları: `bot` |
| 3. Bot permissions | Permission seti: **yok (0)** — MVP'de bot yalnızca DM kullanır, guild permission gerekmez. DM gönderimi bot token ile Create DM + Send Message API çağrılarıyla yapılır ve guild permission'dan bağımsızdır. Sunucu içi mesajlaşma gerekirse ileride eklenir. |
| 4. Kullanıcı katılımı | Kullanıcılara platform üzerinden "Skinora Discord sunucusuna katılın" yönlendirmesi gösterilir (Discord bağlantısı kurulurken) |

> **Not:** Guild install, kullanıcı kimlik bağlama (OAuth2 identify) akışından ayrıdır. OAuth2 ile discord_user_id alınır; mutual guild ise bot'un o kullanıcıya DM açabilmesinin önkoşuludur. Büyüme aşamasında user-install desteği değerlendirilir (§6.1 DM önkoşulları tablosu).

**Kullanıcı-bot bağlantı akışı (OAuth2):**

```
1. Kullanıcı Skinora'da "Discord Bildirimlerini Aç" tıklar
2. Discord OAuth2 sayfasına yönlendirilir (scope: identify)
3. Kullanıcı izin verir
4. Callback'te Discord user ID alınır → UserNotificationPreference'e kaydedilir
5. Bot, kullanıcıya DM göndermeyi dener (aşağıdaki koşullara bağlı)
```

**Güvenlik:** Discord OAuth `state` parametresine server-side session correlation token yazılır. Backend callback'te state'i doğrular, içindeki user ID ile mevcut kullanıcıyı bağlar. Bu yaklaşım CSRF koruması sağlar ve refresh token cookie'sinin path kısıtlamasından (`Path=/api/v1/auth`) bağımsız çalışır (07 U10b).

> **Önemli — OAuth2 ve DM ayrımı:** OAuth2 `identify` scope'u yalnızca kullanıcı kimliğini bağlar, DM gönderim yetkisi vermez. Bot'un DM gönderebilmesi için aşağıdaki önkoşullardan en az biri gerekir:
>
> | Önkoşul | Açıklama |
> |---------|----------|
> | **Ortak sunucu (mutual guild)** | Bot ve kullanıcı aynı Discord sunucusunda bulunur — klasik yöntem |
> | **User-install** | Uygulama, Discord Developer Portal'da user-install destekli olarak yapılandırılır ve kullanıcı uygulamayı kendi hesabına kurar. Bu durumda ortak sunucu gerekmez. |
>
> **Skinora yaklaşımı:** MVP'de Skinora Discord sunucusu kurulur ve kullanıcıların katılması teşvik edilir (mutual guild yöntemi). User-install desteği büyüme aşamasında değerlendirilir. DM gönderimi her iki yöntemde de başarısız olabilir (kullanıcı DM'leri kapatmışsa) — bu durumda §6.4'teki hata tablosu geçerlidir ve fallback kanalları (email, platform-içi bildirim) kullanılır.

**Bot token yönetimi:** Email ve Telegram ile aynı strateji (05 §3.5).

### 6.2 API Detayları

**Base URL:** `https://discord.com/api/v10`

**Kullanılan endpoint'ler:**

| Endpoint | Method | Amaç |
|----------|--------|-------|
| `/oauth2/token` | POST | OAuth2 authorization code → access token. **Zorunlu:** `Content-Type: application/x-www-form-urlencoded` (JSON body desteklenmez). Gerekli alanlar: `client_id`, `client_secret`, `grant_type=authorization_code`, `code`, `redirect_uri`. |
| `/users/@me` | GET | OAuth2 token ile kullanıcı bilgisi alma (id, username) |
| `/users/@me/channels` | POST | DM kanalı oluşturma (bot token ile) |
| `/channels/{channel.id}/messages` | POST | Mesaj gönderme (bot token ile) |

**OAuth2 callback akışı (kimlik bağlama):**

```
1. Kullanıcı Discord'dan authorization code ile callback'e döner
2. POST /oauth2/token → code exchange → access_token alınır
3. GET /users/@me (Bearer: access_token) → discord_user_id alınır
4. discord_user_id → UserNotificationPreference'e kaydedilir
5. access_token atılır — sonraki işlemler bot token ile yapılır
```

**DM gönderim akışı (bot token ile):**

```
1. POST /users/@me/channels → body: { "recipient_id": "{discord_user_id}" }
2. Response'tan channel_id al (cache'lenir — Redis)
3. POST /channels/{channel_id}/messages → body: { "content": "...", "allowed_mentions": { "parse": [] } }
```

**Mesaj formatı:**

| Konu | Karar |
|------|-------|
| Format | Discord Markdown |
| Embed | Zengin bildirimler için Discord Embed kullanılır (opsiyonel — MVP'de düz metin yeterli) |
| Maksimum uzunluk | 2000 karakter |
| Mention koruması | Tüm outbound mesajlarda `allowed_mentions: { "parse": [] }` varsayılan — kullanıcı adı, item adı gibi user-generated string'lerde istenmeyen mention/ping önlenir. Bilinçli mention gereken şablonlarda explicit istisna tanımlanır. |

### 6.3 API Limitleri

**Bilinen tipik değerler (referans — hard-code edilmez):**

| Limit | Tipik Değer | Not |
|-------|-------------|-----|
| Global rate limit | ~50 istek/saniye | Discord tarafından değiştirilebilir |
| DM kanal oluşturma | Cacheable | Aynı kullanıcı için tekrar oluşturma gerekmez |
| Mesaj gönderimi (per channel) | ~5 mesaj/5 saniye | Endpoint bazında farklılık gösterebilir |

**Platform stratejisi (header-driven):** Yukarıdaki değerler sabit kabul edilmez. Tüm Discord API çağrılarında response header'ları parse edilir ve rate limit davranışı buna göre belirlenir:

| Header | Kullanım |
|--------|----------|
| `X-RateLimit-Limit` | Mevcut penceredeki maksimum istek sayısı |
| `X-RateLimit-Remaining` | Kalan istek hakkı |
| `X-RateLimit-Reset-After` | Pencere sıfırlanana kadar kalan saniye |
| `X-RateLimit-Bucket` | Rate limit bucket kimliği — aynı bucket'taki endpoint'ler limiti paylaşır |
| `Retry-After` (429 response) | Beklenmesi gereken süre (saniye) |

DM channel ID cache'lenir (Redis). Mesaj gönderimi sıralı kuyrukta, header-driven rate limit'e uygun şekilde throttle edilir.

### 6.4 Hata Senaryoları ve Retry

**OAuth2 callback hataları (bağlantı kurulumu):**

| Hata | Tetikleyen | Aksiyon |
|------|-----------|---------|
| `access_denied` | Kullanıcı Discord izin ekranında reddetti | Redirect: `/settings?discord=error&reason=denied`. Kullanıcıya "İzin verilmedi" mesajı, tekrar deneme butonu. |
| `invalid_grant` | Authorization code süresi dolmuş veya zaten kullanılmış | Redirect: `/settings?discord=error&reason=expired`. Kullanıcıya "Süre doldu, tekrar deneyin" mesajı. |
| State mismatch | `state` parametresi server-side correlation token ile eşleşmiyor (CSRF girişimi veya session timeout) | 403 dön, bağlantı yapılmaz, güvenlik logu. |
| Token exchange başarısız | Discord `/oauth2/token` 5xx döndü | Log + kullanıcıya "Geçici hata, tekrar deneyin" mesajı. Retry yok — kullanıcı yeniden başlatır. |
| `/users/@me` başarısız | Discord API erişilemez | Log + kullanıcıya "Geçici hata". access_token saklanmaz, bağlantı yapılmaz. |
| `already_linked` | discord_user_id zaten başka bir Skinora hesabına bağlı | Redirect: `/settings?discord=error&reason=already_linked`. Hesaplar arası sahiplik invariantı (06 §3.4). |

**DM gönderim hataları:**

| Hata | Kod | Aksiyon | Retry |
|------|-----|---------|-------|
| Bot token geçersiz / expired | 401 | Admin alert — bot token rotate edilmiş veya bozulmuş. Tüm DM gönderim kuyruğu duraklatılır. | Hayır — manuel müdahale |
| Rate limit | 429 | `retry_after` header'ını bekle | Evet |
| DM başarısız (erişim kısıtı) | 403 | Birden fazla nedeni olabilir (aşağıya bakınız) — neden ayrıştırılarak uygun aksiyon uygulanır | Hayır |
| Kullanıcı bulunamadı | 404 | Bağlantı kopmuş — Discord kanalını devre dışı bırak, kullanıcıya tekrar bağlanma uyarısı | Hayır |
| Discord API down | 5xx | Log + retry | Evet — 3 deneme (1dk, 5dk, 15dk) |

**403 neden ayrıştırma (yalnızca erişim kısıtı / policy kaynaklı 403 için):**

| Olası neden | Tespit | Aksiyon |
|-------------|--------|---------|
| Kullanıcı DM'leri kapatmış | Create DM başarılı ama mesaj gönderimde 403 | Discord kanalını geçici devre dışı bırak, kullanıcıya "DM ayarlarınızı açın" bildirimi (email/platform-içi) |
| Mutual guild yok ve user-install yok | Create DM'de 403 | Kullanıcıya "Skinora Discord sunucusuna katılın" yönlendirmesi (email/platform-içi) |

### 6.5 Bağımlılık Riski

| Senaryo | Etki | Mitigasyon |
|---------|------|-----------|
| **Discord API down** | Discord bildirimleri gitmez | Platform içi + email + Telegram yedek. Outbox kuyrukta bekler. |
| **Bot token sızdırılırsa** | Bot kötüye kullanılabilir | Token reset → Developer Portal → redeploy |
| **Discord politika değişikliği** | DM gönderimi kısıtlanabilir | OAuth2 scope güncellemesi veya alternatif yaklaşım (sunucu bazlı) |

---

## 7. Piyasa Fiyat Verisi

> **Pazar yeri (T188):** aynı uca ayrı bir istemci kaydıyla gider; P2P kaydı ve isteği değişmez (§11.9). P2P'nin isteği dil başlığı taşımaz; açılmadan önce eklenir ve ölçülür (§2.5a).

### 7.1 Veri Kaynağı

**Karar:** Steam Market Price API (unofficial) — ücretsiz

**Gerekçe:** MVP'de tüm entegrasyonlar ücretsiz tutulur. Steam Market API fraud tespiti için yeterli doğruluğu sağlar. İşlem hacmi düşükken rate limit sorunu oluşmaz. Büyüme aşamasında ücretli agregator'a (PriceEmpire vb.) geçiş abstraction layer ile kolaydır.

**Kullanım amacı:** Yalnızca fraud tespiti (02 §14.1, 03 §7.1). Kullanıcıya fiyat gösterilmez.

**Bilinen kısıtlamalar:**

| Kısıtlama | Etki | Mitigasyon |
|-----------|------|-----------|
| Resmi API değil — belgelenmemiş | Valve değiştirebilir/kaldırabilir | Abstraction layer ile alternatif kaynağa hızlı geçiş |
| ~20 istek/dakika rate limit | Toplu fetch yavaş | İşlem anında tek item sorgusu yeterli (MVP hacmi düşük) |
| $1800+ item'lar Steam Market'ta listelenemiyor | Bu aralıkta fiyat verisi yok | Yüksek tutarlı işlemler zaten admin dikkatini çeker. Cache'te fiyat yoksa kontrol atlanır, log'a yazılır |
| Tek kaynak — Buff163 fiyatıyla %20-30 sapma | Fraud eşiği buna göre ayarlanmalı | Admin eşiğini daha geniş tutmak (ör: %100 yerine %150) tek kaynak sapmasını tolere eder |

### 7.2 API Detayları

**Endpoint:**

```
GET https://steamcommunity.com/market/priceoverview/?appid=730&currency=1&market_hash_name={item_name}
```

| Parametre | Değer | Açıklama |
|-----------|-------|----------|
| `appid` | `730` | CS2 App ID |
| `currency` | `1` | USD |
| `market_hash_name` | URL-encoded item ismi | Örn: `AK-47%20%7C%20Redline%20(Field-Tested)` |

**Örnek response:**

```json
{
  "success": true,
  "lowest_price": "$12.50",
  "volume": "1,234",
  "median_price": "$13.10"
}
```

**Fiyat parse kuralı (canonical):**

| Öncelik | Alan | Koşul | Aksiyon |
|---------|------|-------|---------|
| 1 | `median_price` | Mevcut ve parse edilebilir | Kullan — en güvenilir değer |
| 2 | `lowest_price` | `median_price` yok veya parse edilemez | Fallback olarak kullan |
| 3 | Her ikisi de yok | `success: true` ama fiyat alanları boş | `no-price` olarak logla, fiyat kontrolü güvenli şekilde atla (§7.4 karar ağacı adım 3b) |

> **Not:** Response string formatındadır (currency sembolü ve virgüllü sayılar: `"$13.10"`, `"1,234"`). Parse sırasında: currency sembolü strip, binlik ayracı kaldır, nokta ondalık ayracı olarak kullan. Locale-aware dönüşümden kaçınılır — sabit format parse kuralı uygulanır.

**Kimlik doğrulama:** Yok — public endpoint, API key gerekmez.

### 7.3 Cache Stratejisi

| Konu | Karar |
|------|-------|
| Yaklaşım | **On-demand + cache** — işlem oluşturulduğunda ilgili item'ın fiyatı sorgulanır ve cache'lenir |
| Cache yeri | SQL Server — `ItemPriceCache` tablosu (06 §3.24) |
| Cache süresi | 24 saat (normal), 48 saat (stale ama kullanılabilir), 48+ saat (expired) |
| Batch fetch | MVP'de yok — on-demand yeterli. Büyüme aşamasında batch job eklenebilir |

**On-demand fetch akışı:**

```
1. Satıcı işlem oluşturur (item: AK-47 | Redline FT)
2. Backend cache'te bu item'ın fiyatını arar
3a. Cache'te var ve ≤24 saat → cache'teki değer kullanılır
3b. Cache'te var ve 24-48 saat (stale) → cache kullanılır, arka planda yenilenir
3c. Cache'te yok veya >48 saat → Steam Market API'den çekilir
4. Rate limit'e takılırsa → fiyat kontrolü atlanır, log + devam
5. Fiyat alınırsa → cache güncellenir (upsert)
```

**Fraud kontrolünde kullanım:**

```
1. Satıcı işlem oluşturur (fiyat: 50 USDT, item: AK-47 | Redline FT)
2. Sistem cache'ten veya API'den median_price okur (örn: 13.10 USD)
3. Sapma hesaplar: |50 - 13.10| / 13.10 = %282
4. Admin eşiği (örn: %100) aşılıyor → işlem FLAGGED
```

> **Not:** Fraud sapma eşiği Steam Market'ın tek kaynak olmasını telafi etmek için agregator senaryosuna göre daha geniş tutulmalıdır. Admin tarafından ayarlanabilir (06 §3.17 SystemSetting).

> **Kapsam notu:** Fiyat API'si yalnızca piyasa fiyat sapması kontrolü için kullanılır. Kısa sürede yüksek hacim tespiti (02 §14.4) fiyat API'sinden bağımsızdır — iç transaction sayacı ile çalışır (05 §3.1 Fraud modülü).

### 7.4 Hata Senaryoları ve Fallback

**Canonical karar ağacı (fiyat kontrolü):**

```
1. Cache'te fiyat var ve ≤24 saat (fresh) → cache kullan
2. Cache'te fiyat var ve 24-48 saat (stale) → cache kullan, arka planda yenileme dene
3. Cache'te fiyat yok veya >48 saat (expired) → API'den çek
   3a. API başarılı → cache güncelle, fiyat kontrolü yap
   3b. API başarısız (down/rate limit/item yok) → fiyat kontrolü atla, log + devam
4. Fiyat kontrolü atlandığında → işlem oluşturulur, diğer fraud kontrolleri çalışır
```

| Hata | Aksiyon | Etkisi |
|------|---------|--------|
| API erişilemez (Steam down) | Karar ağacı adım 3b: cache ≤48 saat ise cache kullan, yoksa fiyat kontrolü atla + log | İşlem oluşturulur — diğer fraud kontrolleri devam eder |
| Rate limit (~20 req/dk aşıldı) | Bekleme, sonraki istek kuyruğa. Cache varsa kullan. | Kısa süreli gecikme — MVP hacminde nadir |
| Item cache'te yok + API'den alınamıyor | Fiyat kontrolü atlanır, log | Beklenen durum ($1800+ item'lar veya nadir item'lar) |
| Steam Market API kalıcı değişiklik | Alternatif kaynağa geçiş | Abstraction layer (IPriceService) ile ücretli agregator'a geçiş birkaç saatlik iş |

### 7.5 Bağımlılık Riski

| Senaryo | Etki | Mitigasyon |
|---------|------|-----------|
| **Steam Market API down** | Fraud fiyat kontrolü degraded | Cache ≤48 saat ise cache'teki fiyat kullanılır (§7.4 karar ağacı). Cache yoksa veya >48 saat ise fiyat kontrolü atlanır, diğer fraud kontrolleri bağımsız çalışmaya devam eder. Steam tamamen down ise zaten işlem başlatılamaz (envanter okunamaz). |
| **Steam Market API kaldırılırsa** | Kalıcı kaynak kaybı | Abstraction layer ile ücretli agregator'a (PriceEmpire vb.) geçiş. Bu geçiş önceden planlanmış — interface hazır. |
| **Fiyat manipülasyonu (tek kaynak)** | Yanlış flag'leme veya flag kaçırma | Sapma eşiği geniş tutulur (%100+). Admin son karar verici — otomatik flag sadece dikkat çeker, kararı admin alır. Büyüme aşamasında çoklu kaynak agregasyonuna geçiş planlanmıştır. |

**Büyüme yolu:**

| Aşama | Strateji |
|-------|----------|
| MVP | Steam Market API (ücretsiz, on-demand + cache) |
| Büyüme | Ücretli agregator (PriceEmpire vb.) — batch fetch + çoklu kaynak median |
| Ölçek | Birden fazla kaynak + kendi agregasyon mantığı |

---

## 8. Bağımlılık Risk Matrisi

Tüm entegrasyonların çökme senaryosunda platform davranışı:

| Entegrasyon | Çökme Etkisi | Kullanıcı Etkisi | SLA Beklentisi | Fallback |
|-------------|--------------|-------------------|---------------|----------|
| **Steam OpenID** | Yeni giriş yapılamaz | Mevcut session'lar çalışır (JWT) | %99.5+ (Steam geçmişi) | Bekleme — alternatif yok |
| **Steam Web API** | Profil çekilemez, MA kontrolü yapılamaz | Yeni kullanıcı profili eksik kalır, trade URL kaydı/MA doğrulaması bloke olur — yeni işlem başlatılamaz | %99.5+ | Cache'teki profil verisi geçici kullanılır. MA doğrulaması: trade URL kaydı pending state'e alınır, kullanıcıya "Steam servisleri geçici olarak erişilemez, trade URL kaydınız otomatik tamamlanacak" bildirimi gösterilir. API dönene kadar kullanıcı işlem başlatamaz. |
| **Steam Community (Inventory + Trade)** | Envanter okunamaz, item transferi durur | İşlem başlatılamaz, aktif işlemler timeout dondurulur (03 §11.2) | %99.5+ | Bekleme + timeout dondurma |
| **TronGrid API** | Ödeme izleme ve transfer durur | Ödeme doğrulama gecikmesi | %99.9+ (blockchain) | Rate limit: ikinci API key. Provider outage: bekleme (MVP), alternatif sağlayıcı (büyüme) — §3.6 |
| **Tron Ağı** | TRON'daki blockchain işlemleri durur | TRON'da ödeme ve iade durur; Ethereum çalışır (§3.0) | %99.99+ | Bekleme — blockchain kendi kendini düzeltir |
| **Ethereum RPC sağlayıcıları** (F8 hedefi) | Ethereum'da izleme ve gönderim durur | Ethereum'da ödeme doğrulama gecikmesi; TRON çalışır | Birincil Alchemy; yedek deneme ağında Ankr, canlı ağda canlıya çıkarken seçilir, geçmiş blok okuması önce ölçülür (öneriyle kaydedildi — ⚠) (§3.7.1); ücretsiz planlar SLA vermez — iki ayrı altyapı bunun telafisidir (T142) | Birincil → yedek sağlayıcı; ikisi de yoksa bekleme + Ethereum işlemlerinin timeout'u donar (§3.7.8) |
| **Ethereum Ağı** (F8 hedefi) | Ethereum'daki işlemler durur ya da `finalized` ilerlemez | Ethereum'da ödeme ve iade durur; TRON çalışır | Hiç tam durması yok (11 §F8 araştırması) | Bekleme + alarm (§3.7.8) |
| **Email (Resend)** | Email bildirimleri gitmez | Hafif — diğer kanallar aktif | %99.9+ | Platform içi + Telegram/Discord |
| **Telegram API** | Telegram bildirimleri gitmez | Hafif — diğer kanallar aktif | %99.9+ | Platform içi + email |
| **Discord API** | Discord bildirimleri gitmez | Hafif — diğer kanallar aktif | %99.9+ | Platform içi + email + Telegram |
| **Steam Market Price API** | Fiyat kontrolü çalışmaz | Yok — arka plan süreci | %99.5+ (Steam) | Cache (48 saat), diğer fraud kontrolleri devam. Steam down ise zaten işlem başlatılamaz |

**Eşzamanlı çökme senaryoları:**

| Senaryo | Etki | Karar |
|---------|------|-------|
| Steam + Blockchain aynı anda down | Platform işlem yapamaz | Maintenance mode'a geç, kullanıcılara bildirim (03 §11.1) |
| Tüm bildirim kanalları down | Bildirimler gitmez | Platform içi bildirimler DB'ye yazılır (Redis bağımsız) — kullanıcı sayfayı yenilediğinde görür |
| Steam tamamen down (tüm servisler) | Giriş, envanter, trade offer, fiyat — hepsi durur | Yeni işlem başlatma devre dışı, mevcut işlemler timeout dondurulur |

---

## 9. Ortam Konfigürasyonu

### 9.1 Ortam Bazlı Entegrasyon Ayarları

| Entegrasyon | Development | Staging | Production |
|-------------|-------------|---------|------------|
| **Steam OpenID** | Steam test hesapları | Steam test hesapları | Gerçek Steam hesapları |
| **Steam Web API** | Gerçek API key (test hesaplarıyla) | Aynı | Aynı (ayrı key önerilir) |
| **Steam Sidecar** | Steam Web API key (salt okunur) | Steam Web API key | Steam Web API key. **Bot hesabı gerekmez** (v3.0, 05 §3.2) |
| **Tron Blockchain** | Nile Testnet (Shasta opsiyonel — izole birim testleri) | Nile Testnet | Tron Mainnet |
| **TronGrid** | Testnet API key | Testnet API key | Mainnet API key |
| **USDT/USDC Kontrat** | Test token kontratları | Test token kontratları | Gerçek kontrat adresleri (§3.3; USDC yalnız yanlış token izin listesi) |
| **Ethereum** (F8 hedefi) | Sepolia (`chainId` 11155111) | Sepolia | Ethereum mainnet (`chainId` 1) |
| **Ethereum RPC** (F8 hedefi) | Sepolia uçları (birincil Alchemy + bir yedek; yerelde anahtarsız PublicNode da olur) | Sepolia uçları (Alchemy + Ankr) | Mainnet uçları (Alchemy + yedek canlıya çıkarken seçilir, geçmiş blok okuması önce ölçülür; plan T169) (öneriyle kaydedildi — ⚠) (§3.7.1) |
| **Ethereum USDT/USDC kontratı** (F8 hedefi) | Sepolia: kendi kurduğumuz Tether kopyası (T159) + Circle USDC `0x1c7D4B196Cb0C7B01d743Fbc6116a902379C7238` (§3.7.1) | Aynı | `0xdAC17F958D2ee523a2206206994597C13D831ec7` / `0xA0b86991c6218b36c1d19D4a2e9Eb0cE3606eB48` (§3.7) |
| **Email (Resend)** | Sandbox mode veya test domain | Test domain | Production domain (getskinora.com) |
| **Telegram** | Test bot | Test bot | Production bot |
| **Discord** | Test bot + test application | Test bot | Production bot + application |
| **Steam Market Price** | Mock data veya gerçek API (test item'lar) | Gerçek API (düşük sıklıkta) | Gerçek API (on-demand — §7.3) |

### 9.2 Credential Envanteri

Her ortam için gerekli credential'lar ve saklama yeri:

| Credential | Ortam | Saklama |
|------------|-------|---------|
| Steam API Key | Tümü | `.env` (dev), Docker Secrets (prod) |
| Tron HD Wallet Master Seed | Tümü | `.env` (dev), Vault/Docker Secrets (prod) |
| TronGrid API Key | Tümü | `.env` (dev), Docker Secrets (prod) |
| Ethereum HD depozit tohumu (F8 hedefi — **ayrı tohum**, K7) | Tümü | `.env` (dev), kendi Docker Secret'ı (prod) — yalnız Ethereum servisine gider; ayrı çevrimdışı yedek (T163) |
| Ethereum sıcak cüzdan anahtarı (F8 hedefi) | Tümü | `.env` (dev), Docker Secrets (prod) — yalnız Ethereum servisine |
| Ethereum yakıt cüzdanı anahtarı (F8 hedefi — sıcak cüzdandan ayrı) (öneriyle kaydedildi — ⚠) | Tümü | `.env` (dev), Docker Secrets (prod) — yalnız Ethereum servisine |
| Ethereum RPC anahtarları (birincil + yedek, F8 hedefi) | Tümü | `.env` (dev), Docker Secrets (prod) |
| Resend API Key | Tümü | `.env` (dev), Docker Secrets (prod) |
| Telegram Bot Token | Tümü | `.env` (dev), Docker Secrets (prod) |
| Telegram Webhook Secret Token | Tümü | `.env` (dev), Docker Secrets (prod) |
| Discord Bot Token | Tümü | `.env` (dev), Docker Secrets (prod) |
| Discord Client ID | Tümü | `.env` (dev), Docker Secrets (prod) |
| Discord Client Secret | Tümü | `.env` (dev), Docker Secrets (prod) |
| Resend Webhook Signing Secret | Tümü | `.env` (dev), Docker Secrets (prod) |
> **Not:** Steam Market Price API credential gerektirmez (public endpoint). Internal servis credential'ları (sidecar API key, HMAC secret, JWT signing key, DB connection string) 05 §3.5'te tanımlıdır.
>
> **v3.0 — Steam bot credential'ları kaldırıldı (T133).** Platform hiçbir Steam hesabı çalıştırmaz; bot `username`/`password`/`shared_secret`/`identity_secret` dörtlüsü ve onları taşıyan `secrets/steam-bots.json` dosyası kaldırıldı. Steam sidecar'ın tek credential'ı **Steam API Key**'dir (envanter okuma + trade-hold probu) ve env olarak taşınır. Sidecar webhook göndermediği için HMAC shared secret'ının Steam yarısı da yoktur — kalan tek webhook yüzeyi blockchain'dir (05 §3.4).
>
> **Telegram credential ayrımı:** Bot Token API çağrıları için kimlik doğrulama, Webhook Secret Token ise gelen webhook update'lerinin `X-Telegram-Bot-Api-Secret-Token` header'ı ile doğrulanması içindir — farklı amaçlara hizmet ederler ve ayrı saklanmalıdır.

### 9.3 Development Ortamı Kolaylıkları

| Kolaylık | Açıklama |
|----------|----------|
| Steam Market Price mock | Development'ta gerçek API yerine sabit fiyat listesi kullanılabilir (IPriceService mock implementasyonu) |
| Email sandbox | Resend sandbox mode — gerçek email gönderilmez, API yanıtı simüle edilir |
| Telegram test bot | Ayrı bir test bot token'ı ile gerçek Telegram API kullanılır (mesajlar test grubuna) |
| Blockchain testnet | Nile faucet'ten test TRX ve test token alınır — gerçek para riski yok (Shasta opsiyonel). Ethereum için Sepolia (F8 hedefi). Test ETH, hesap ya da mainnet bakiyesi istemeyen musluklardan alınır: **QuickNode musluğu** (`faucet.quicknode.com/ethereum/sepolia`, 12 saatte bir) ve **pk910 PoW musluğu** (`sepolia-faucet.pk910.de`, tarayıcıda iş yaparak 0,05–2,5 ETH) (öneriyle kaydedildi — ⚠). Yedek musluklar: Alchemy (24 saatte 0,1 ETH, mainnet'te en az 0,001 ETH ister), Chainlink (0,5 ETH, cüzdan bağlantısı ister). Test token: §3.7.1 "Token" satırı (T142) |
| Steam sandbox | Test Steam hesapları — düşük değerli veya test item'larıyla çalışılır |
| E2E sahte servis (T107; Ethereum T155) | `docker-compose.e2e.yml` gerçek servislerin yerine tek `sidecar-fake` konteyneri koşturur: Steam 5100, TRON 5200, Ethereum 5300. TRON ve Ethereum aynı sözleşme yollarını kendi ağlarının biçimiyle cevaplar (TRON base58 adres ve 64-hex hash; Ethereum EIP-55 adres, `0x` hash, `finalized: true` kesinleşme, wei dizeleriyle ücret tahmini) ve gerçek servisin reddettiğini reddeder: başka ağı adlandıran istek, başka ağın adres/hash biçimi, başka ağın token kontratı. Ödeme webhook'larını depozitin ağının sırrıyla imzalar; her çağrıyı ağıyla günlüğe yazar. Üretime hiç çıkmaz (`sidecar-fake/README.md`). |
| Deneme yayını Steam taklidi (T172d) | Aynı imajın ayrı giriş noktası (`dist/trialSteam.js`), yalnız deneme yayınında üçüncü overlay `docker-compose.trial.steam-fake.yml` ile: **yalnız Steam yüzeyi** (TRON/Ethereum gerçek servislerde, gerçek test ağlarında; Steam girişi ve profil okuması gerçek). Ayrı ad `skinora-steam-fake:5100`, host portu yok; kontrol ucu konteyner içinde `127.0.0.1:5199` (CLI `scripts/trial/steam-fake.sh`). İç anahtar backend'in `steam_sidecar_internal_key` dosyasından; webhook sırrı / DB parolası verilirse ve test ağı dışında açılmaz. Her cevap `X-Skinora-Steam-Simulated: 1` → backend yalnız `SteamSidecar:AllowSimulated=true` iken okur (§2.3 notu). Mainnet'te asla (DEPLOY_RUNBOOK §K.9). |

---

## 10. Geolocation ve VPN Sinyali (Geo-block — 02 §21.1, 03 §11a.1)

### 10.1 Provider Seçimi (T83)

| Karar | Detay |
|---|---|
| IP → Ülke | MaxMind GeoLite2-Country MMDB (embedded reader). `MaxMind.GeoIP2` 5.4.x (Apache 2.0). Periyodik güncelleme: ops MMDB dosyasını MaxMind'tan indirir, mount eder. Repo'ya commit edilmez (license terms). |
| Edge fallback | `X-Country-Code` header (Cloudflare `CF-IPCountry`, AWS CloudFront viewer country, nginx GeoIP modülü). MMDB yoklukta veya edge tarafından set edilmişse öncelikli. |
| Resolver zinciri | `ChainedCountryResolver`: header → MaxMind → null. Header en güvenilir (edge zaten kullanıcıya en yakın); MMDB self-hosted/testcontainers fallback. Her iki katman da `null` döndüğünde geo-block **fail-open** olur (`SettingsBasedGeoBlockCheck` semantiği — misconfiguration kullanıcıyı kilitlemez). |
| Yasaklı liste | `auth.banned_countries` SystemSetting (T26 seed, default `NONE`). ISO-3166-1 alpha-2 CSV. Admin AdminSettings endpoint (07 §9.16) üzerinden yönetir. |
| VPN/proxy sinyali | Tor exit node listesi (`check.torproject.org/torbulkexitlist`). 1 saat in-memory cache, ETag/Last-Modified destekli. **02 §21.1 — destekleyici sinyal**: tek başına engelleme sebebi değildir; `UserLoginLog.HasVpnSignal` kolonuna yazılır (06 §3.2), gelecek fraud kuralları tüketir. |

### 10.2 MaxMind GeoLite2-Country MMDB

**Lisans:** MaxMind GeoLite2 — ücretsiz, kullanıcı sözleşmesi MaxMind hesap kaydı sonrası onaylanır. Dosya redistribution kısıtlı → repo'ya commit edilmez; ops indirir + mount eder. Detay: `Docs/INTEGRATION_RUNBOOKS/GEOIP_SETUP.md`.

**Konfigürasyon:**

```jsonc
"Geolocation": {
  "DatabasePath": ""   // Boş veya dosya yoksa header-only fallback
}
```

**Runtime davranışı:**

| Durum | Sonuç |
|---|---|
| `DatabasePath` boş veya dosya yok | MaxMind katmanı registrasyona girmez, info-level log "header-only resolution" |
| MMDB yüklenir | Info-level log "MaxMind GeoLite2 resolver enabled" |
| MMDB yüklenirken hata | Warn-level log + fail-open header-only (DI'ya eklenmez) |
| Lookup miss (private IP, malformed) | `null` döner, sonraki katmana düşer veya geo-block fail-open |
| Lookup exception | Warn-level log + `null` döner — login bloke olmaz |

### 10.3 VPN/Proxy Destekleyici Sinyal

**Tor exit node listesi:**

- Kaynak: `https://check.torproject.org/torbulkexitlist`
- Format: satır başına bir IPv4/IPv6
- Cache: 1 saat (torproject hourly publish)
- Refresh: lazy on first request, 24 saatte yenilenir veya cache miss
- Timeout: 10 saniye
- Soft failure: tüm hata yolları `false` döner (network outage login'i kilitlemez)
- Cache eski snapshot korunur ve refresh fail olsa bile sunulur (stale-better-than-locked-out)

**Konfigürasyon:**

```jsonc
"VpnDetection": {
  "Enabled": false,                                         // Default kapalı (Provider=logging pattern)
  "TorExitListUrl": "https://check.torproject.org/torbulkexitlist",
  "CacheDurationMinutes": 60,
  "RefreshTimeoutSeconds": 10
}
```

**Davranış:**

| Durum | Sonuç |
|---|---|
| `Enabled=false` (default) | `NoOpVpnProxyDetector` — her zaman `false` döner |
| `Enabled=true` + IP listede | `HasVpnSignal=true` → `UserLoginLog` |
| `Enabled=true` + IP listede değil | `HasVpnSignal=false` |
| Network/parse hata | `false` döner, login bloke olmaz |

**Tüketici:** Fraud module (T54+) `UserLoginLog.HasVpnSignal` kolonunu okur. MVP'de doğrudan flag tetikleyicisi değil — risk skorlamasında supportive feature olarak kullanılır.

### 10.4 Hata Senaryoları

| Senaryo | Davranış |
|---|---|
| MMDB dosyası bozuk | Module DI'a eklenmez (warn log), header-only çalışır |
| Tor exit list 5xx | Detector eski cache'i sunmaya devam eder; cache yoksa `false` |
| Tor exit list timeout | Aynı — soft fail |
| `auth.banned_countries` malformed | `SettingsBasedGeoBlockCheck` fail-open (T30 semantiği) |
| Header ve MMDB ikisi de null | Geo-block "country could not be resolved" log + login devam |

### 10.5 Bağımlılık Riski

| Senaryo | Etki | Fallback |
|---|---|---|
| MaxMind MMDB downstream taze değil | Yeni ülke kodları eksik → eski liste kullanılır | Aylık MMDB güncellemesi ops cron'unda |
| torproject.org outage | VPN sinyali stale veya `false` | Soft fail — login bloke olmaz, supportive nature |
| Cloudflare CF-IPCountry header gelmemesi | MaxMind katmanına düşer veya `null` → fail-open | Operasyonel: edge config check |

---

## 11. Pazar Yeri Entegrasyonları (hedef)

> **Durum: hedef — kodda henüz yok** (2026-12-27); **istisna: §11.2 (T185; ikinci okuma hesabı T187) ve §11.3 (T185) Steam servisinde kodda (2026-12-28)**, sunucu tarafı T186'da kodda (2026-12-30; ilk çağıranlar T190'ın uçları); **§11.4 ve §11.5 Ethereum servisinde ve backend istemcisinde kodda (T198, 2026-12-30)**, TRON tarafı T221'de, cevabı kullanan kararlar T199 ve T201'de; **§11.6–§11.8 (T180) ve §11.9 (T188) kodda**. Kurallar 02 §24.7, davranış 05 §12.7–§12.10, ayarlar 06 §9.7. "Bugün" diye yazılan her şey koddan okunmuştur. "(öneriyle kaydedildi — ⚠)" işaretli değerler 02'de yazmayan teknik seçimlerdir.
>
> **Sayıların etiketi:** **ölçüm** = gerçek sisteme sorularak görüldü (tarihi yazılıdır). **hesap** = ölçülmüş ya da belgedeki sayılardan çarpma ve bölmeyle çıktı. **tahmin** = kanıtı yok. Ölçülmemiş her sayının ne zaman ve nasıl ölçüleceği §11.10'dadır.

### 11.1 Özet

| # | Sözleşme | Bugün | Hedef |
|---|---|---|---|
| 1 | Envanter kuyruğu | **Yapıldı** (Steam servisi T185, backend T186) | Altı sınıf, pazar yerine üst sınır, okuma yeri işleme baştan ayrılır (§11.2) |
| 2 | Steam engeli (429) | **Yapıldı** (Steam servisi T185; pazar yeri okumalarında backend T186). P2P'nin iki istemcisi koda bakmaz | Envanter ve takas kısıtı uçlarında ayrı kod ve bekleme süresi (§11.3) |
| 3 | Okuma ilerlemesi | **Ethereum servisinde yapıldı (T198);** TRON T221; backend kararı henüz sormaz (T199) | `POST /api/monitor/progress` (§11.4) |
| 4 | Çıkış tavanı ve kalanı | **Ethereum servisinde yapıldı (T198);** TRON T221; backend kararı henüz sormaz (T201) | `GET /api/transfer/outflow-capacity` (§11.5) |
| 5 | Ethereum bakiye mutabakatı | **Yapıldı (T180)** | 6 saatte bir, bütün adresler (proje sahibi kararı; §11.6) |
| 6 | Ethereum kota alarmı | **Yapıldı (T180)** | Sayaç + aylık gidiş alarmı (§11.7) |
| 7 | Günlük defter mutabakatı | **Yapıldı (T180)** | Bütün adresler (§11.8) |
| 8 | Pazar yerinin Steam fiyatı | **Yapıldı (T188);** ayarı kapalı | Ayrı istemci kaydı (§11.9) |

### 11.2 Envanter Kuyruğunun Sınıfları

Satıcının herkese açık envanteri ve hesabın takas kısıtı (limited account) denetimi aynı anonim Community kuyruğunu kullanır (§2.2a, §2.6). Sınıflar ve ayırma T185 ile kodda (`CommunityReadQueue`, `PriorityRateLimitedQueue`; ikinci okuma hesabı T187, `MarketReadAccount`). Aşağıda P2P için "bugünkü" denen davranış T185'te de aynıdır. Kuyruk bugün dakikada 10 istekle yapılandırılmıştır.

**P2P çağrıları değişmez.** Sınıf taşımayan istek `P2P` sayılır; yolu, denemeleri ve önbelleği bugünkü gibidir (02 §24.1).

**Pazar yeri çağrıları iki adımdır:** önce işlemin okumaları için yer ayrılır, sonra okumalar bu ayırmayla yapılır. `tradeSamples`, takas denetiminde eksik olan örnek sayısıdır (0–3); servis kaçına yer varsa o kadarını verir.

`POST /api/inventory-queue/reservations`

```json
{
  "queueClass": "MARKET_BUY",
  "inventory": "76561198000000001",
  "tradeCheck": "76561198000000002",
  "tradeSamples": 3,
  "acceptKnownClean": true,
  "maxReads": 4,
  "marketLimitPerMinute": 4
}
```

```json
{
  "reservationId": "6f1c2f0e-6c0b-4e55-9a51-0d5a1f0f8a11",
  "granted": { "inventory": false, "tradeSamples": 3 },
  "expiresInSeconds": 20
}
```

(İki SteamID örnektir.) Yer önce örneklere, kalırsa envantere verilir. Hiç yer yoksa cevap 503 `MARKET_QUEUE_BUSY` + `retryAfterSeconds`'tır ve Steam'e istek gitmez; backend kullanıcıya `MARKET_BUSY` döner (07 §13.1). Yer varsa backend, `GET /api/inventory/:steamId` ve takas kısıtı uçlarını `reservationId` parametresiyle çağırır. Kullanılmayan yer süre dolunca geri döner. `marketLimitPerMinute` backend'den gelir; servis ikinci bir ayar tutmaz.

**İki isteğe bağlı alan (T186):**

- `acceptKnownClean: true` — servisin 24 saatlik temiz kaydı alıcıyı tanıyorsa örneğe **yer ayrılmaz**; cevap (200 de, iki 503 de) `tradeCheckCleanForSeconds` taşır: kaydın kalan tam saniyesi. Çağıran "temiz"i yalnız bu süre içinde sayar. Kayıt yoksa, son saniyesindeyse ya da 250 ms içinde okunamadıysa alan yoktur ve örnekler her zamanki gibi ayrılır. Yalnız envanter de isteniyorsa uygulanır.
- `maxReads` (1–4) — örnek ve envanter birlikte en çok bu kadar okuma verilir, önce örnekler: kişinin 10 dakikalık hakkından kalan (07 §13.1).

Alanları göndermeyen çağrı eskisi gibi cevap alır; P2P bu ucu kullanmaz.

**Kodda netleşenler (T185):**

| Konu | Davranış |
|---|---|
| Ayırma isteği | `P2P` sınıfı, 1–10 dışındaki `marketLimitPerMinute`, 0–3 dışındaki `tradeSamples`, 1–4 dışındaki `maxReads`, hesapsız `tradeSamples` ve boş istek 400 alır. Engel penceresi açıksa 503 `STEAM_RATE_LIMITED` |
| `reservationId` ile okuma | Ayırmanın her parçası bir kez ve yalnız ayrılan hesap için kullanılır; aksi 409 `RESERVATION_MISMATCH`. Süresi geçmiş ya da servisin tanımadığı (ör. servis yeniden başladı) ayırma okunamadı sayılır: envanterde `STEAM_UNAVAILABLE`, takas kısıtında `STEAM_PROFILE_UNREADABLE`. Pazar yeri sınıfı `reservationId`'siz gelirse 400 |
| Envanter | Her zaman canlı okunur. P2P'nin 2 dakikalık önbelleği **okunmaz ve yazılmaz**; pazar yerinin son okumasını backend saklar (T186) |
| Sözleşme örnekleri (T186) | `sidecar-steam/contracts/market-reads/answers.json`: ayırma, envanter ve takas kısıtının 25 cevabı, başarısızlar dahil. Dosyayı servisin gerçek uçları üretir (`marketReads.test.ts`), backend'in istemcisi okur (`MarketReadsContractTests`); biri değişirse öteki kırmızı olur. `requests.json` ters yöndür: backend'in gönderdiği beş ayırma isteği; servis testi onları gerçek kuyruğa verir. Sahte servis de aynı biçimi verir, ama 24 saatlik kaydı yoktur |
| Backend'in okuması (T186) | HTTP durumu ve gövde birlikte tutmalıdır; tutmayan, eksik ya da tanınmayan her cevap "okunamadı"dır. `complete: true` ile `totalCount` = eşya sayısı → tam liste. `complete: false` ile `totalCount` > eşya sayısı → "eksik olabilir" (aşağıda). Alan yoksa (eski servis) sayılar eşit olmalıdır ve liste yine **tam sayılmaz**: görülen eşya vardır, hiçbir ilan kapanmaz. Başka her birleşim ve tam olmayan boş liste "okunamadı"dır. Ayrılandan çok `samples`, `maxReads`'ten çok yer kabul edilmez |
| Eksik olabilen liste (⚠ PARA) | Pazar yeri okumasında: bütün sayfalar okunmuş, son sayfada eşya listesi alanı var (liste boş olabilir), Steam devam sayfası bildirmiyor ve eksik kalan, bildirilen toplamın **%10'unu aşmıyorsa** (`MAX_MISSING_PERCENT`) cevap 200'dür: `complete: false`, `totalCount` Steam'in kendi toplamı (öneriyle kaydedildi — ⚠). Anlamı 05 §12.9'dadır: görülen eşya var, görülmeyen için sonuç yok. **%10'un gerekçesi:** ölçülen fark 269'da 2'dir (%0,7); onda birden büyük fark Steam'in tutarsız sayımından çok yarım kalmış bir cevaba benzer. Sınır tek ölçüme dayanan bir tahmindir, para kararı ona bağlı değildir: içeride kalan fark yalnız "bilinmiyor" üretir. **Satır değil, farklı eşya (`assetId`) sayılır:** ikinci sayfa baştan başlarsa ya da bir eşya iki sayfada gelirse her eşya bir kez verilir ve liste tam sayılmaz; farklı eşya sayısı yine de toplama ulaşıyorsa liste okunurken değişmiştir, cevap "okunamadı"dır (öneriyle kaydedildi — ⚠). 10'dan az eşya bildirilen envanterde tek eksik bile %10'u aşar, "okunamadı" kalır. **"Okunamadı" kalanlar:** yarım sayfa ya da devam işareti olup yeri olmayan cevap, eşya listesi alanı olmayan sayfayla biten okuma, toplamsız 200, toplamı olup 0 eşyalı cevap, 10 sayfayı aşan envanter. **P2P'nin okuması aynıdır:** satır sayılır, eksik liste `STEAM_UNAVAILABLE`, cevabında `complete` alanı yoktur. Eski backend yeni servisin `complete: false` cevabını sayılar tutmadığı için "okunamadı" sayar |
| Toplamsız cevap (T186) | Steam 200 verip `total_inventory_count` göndermezse pazar yeri okuması `STEAM_UNAVAILABLE`'dır: listenin tam olduğu bilinemez, boş sanılsa satıcının bütün ilanları kapanırdı. İkinci okuma hesabı bunu zaten kabul etmiyordu. P2P'nin okuması değişmez |
| Takas kısıtı | Bir çağrı ayrılan örneklerin hepsini 3 sn arayla okur; `samples` o çağrıda okunan sayıdır, hata cevabında da bulunur (yarıda kalan denetim için). `limited: false` tek başına "takas edebilir" demek değildir, üç örneği tamamlamak çağıranın işidir. P2P'nin de güvendiği 24 saatlik temiz kaydı yalnız bütün örnekler **tek çağrıda** okunduysa yazılır; kayıt varsa Steam'e gidilmez (`samples: 0`, `source: "cache"`) |
| Birleşen takas denetimi (⚠ PARA) | Aynı hesabın süren denetimine katılan çağrı `samples: 0` ve `joined: true` alır; `limited` ya da hata kodu okumanın sonucudur. Okunan örnekleri yalnız okumayı **başlatan** çağrı bildirir (onun cevabında `joined` alanı yoktur). Kural: çağıran yalnız `samples` kadar örnek ekler; `joined: true` cevabı üç örnek şartına hiçbir şey katmaz, eksik örnek yeni bir ayırmayla okunur. Böylece bildirilen örneklerin toplamı Steam'e giden isteği aşamaz. Başlatan çağıran cevabı almadan koparsa okuduğu örnek kimseye bildirilmez, yeniden okunur (güvenli yön) |
| Uzun süreli sınırlar | 10 dakikada 5 (teslim) ve saatte 12 (arka plan) serviste sabittir ve **istek** sayar: çok sayfalı envanterin her sayfası düşer |

| Sıra | `queueClass` | Kim kullanır | Kullanabildiği yer (dakikada) | Yer yoksa |
|---|---|---|---|---|
| 1 | `P2P` | P2P'nin bütün okumaları | 10, yalnız P2P okumaları sayılarak | Kuyrukta bekler (bugünkü) |
| 2 | `MARKET_VERIFY` | Pazar yerinin teslim taraması ve mutabakatı | Ortak yer (en çok 1); ayrıca 10 dakikada en çok 5 | O turu atlar |
| 3 | `MARKET_APPROVE` | Satıcı onayı | 4'ün tamamı; 1'i yalnız ona ayrılmıştır | Hemen "yoğun" |
| 4 | `MARKET_BUY` | "Satın al" | En çok 3; ortak yer doluyken 2 | Hemen "yoğun"; verilen örnekler okunup saklanır |
| 5 | `MARKET_PUBLISH` | Satışa koyma, yeniden açma, S27 envanteri | Ortak yer (en çok 1) | Hemen "yoğun" |
| 6 | `MARKET_BACKGROUND` | Arka plan taraması | Ortak yer (en çok 1); ayrıca saatte en çok 12 | O turu atlar |

(Sıra 02 §24.7'dendir. İki sayı servis içinde denetlenir: onay dışındaki sınıfların toplamı sınır − 1'i, yayın + teslim + arka plan toplamı 1'i geçemez. Onaya ayrılan yerin gerekçesi: kullanıcı işlemleri kuyrukta beklemediği için sıra onlar arasında işlemez; ayrılmış yer olmasaydı satın alma yoğunken satıcı 30 dakika boyunca "yoğun" alıp siparişi kaybedebilirdi. Değerler öneriyle kaydedildi — ⚠.)

**Süreler:**

| Süre | P2P | Pazar yeri | Not |
|---|---|---|---|
| Kuyrukta bekleme | Sınırsız (bugünkü) | Yok; yer baştan ayrılır | Yeri ayrılmış okuma, o arada gelen P2P isteklerini bekler |
| İşlemin bütün okumaları | Takas denetimi 20 sn (bugünkü) | 20 sn (öneriyle kaydedildi — ⚠) | Aşan okuma "Steam geçici olarak cevap vermiyor" sayılır |
| Backend'in bağlantıyı kesmesi | 30 sn (bugünkü) | 30 sn | 20 saniyeden uzundur; servis her zaman önce cevap verir |
| Steam'e giden tek isteğin kesilmesi | Yok (bugünkü) | 10 sn (öneriyle kaydedildi — ⚠) | Kuyruk tek sıradır; takılan bir pazar yeri isteği bir P2P isteğini bundan uzun bekletemez |
| 429'da yeniden deneme | En çok 3 (bugünkü) | Yok | |

**Kurallar:**

- **P2P pazar yerini beklemez.** P2P'nin 60 saniyede 10 okuma hakkı yalnız P2P okumalarını sayar. Kuyruk her boşaldığında önce P2P isteği gider; P2P'nin pazar yeri yüzünden beklemesi en çok o an Steam'e gitmiş bir isteğin süresi kadardır, yani **istek başına** en çok 10 saniye. Çok istekli bir P2P işleminde (üç örnekli takas denetimi, platform hesabında çok istekli okuma) her isteğin önüne bir pazar yeri isteği girebilir ve bekleme **birikir**: pazar yeri istekleri asılı kalırsa işlem kendi 20 saniyelik sınırını aşıp "okunamadı" olabilir (sahte saatle ölçüldü, T185 doğrulaması: takas denetimi 2 örnekte 23 sn; platform hesabında 8 sn'lik pazar yeri istekleri arasında 4 istekli okuma 20,2 sn). Sonuç güvenli yöndedir; T205 bunu hesaba katar.
- **Pazar yeri okuması ne zaman başlar:** son 60 saniyedeki **bütün** okumalar 10'un altındaysa, P2P kuyruğu boşsa ve pazar yeri kendi sınırının (`marketplace.steam_inventory_reads_per_minute` = 4) altındaysa.
- **Bedeli:** pazar yeri okuduktan hemen sonra P2P yoğunlaşırsa iki kanalın toplamı 60 saniyede kısa süre 10'u aşar, en çok 14 olur; az önce çok sayfalı bir envanter okunduysa en çok 20 (hesap). Bu sayılar P2P tarafında **iş** sayar: P2P'nin bir envanter okuması bütün sayfalarını ve en çok 3 denemesini tek kuyruk işinde yapar, gerçek istek sayısı daha yüksek olabilir (bugünkü kod). Steam'in engel koyma riski biraz artar (02 §24.1 istisna 12).
- **İstek sayılır, okuma değil.** Yeniden denemeler ve envanterin her sayfası pazar yeri sınıflarında sınıra ayrı yazılır.
- **Çok sayfalı envanter:** ayırma ilk sayfa içindir, çünkü sayfa sayısı ancak ilk cevapta görülür. Öteki sayfalar pazar yerinin 4'lük sınırını beklemeden istenir ve pencereye yazılır; pencere 4'ün altına inene kadar yeni pazar yeri işlemi başlamaz. "Toplam 10'un altında ve P2P kuyruğu boş" kuralı her sayfada yine geçerlidir: araya gelen P2P isteği önce gider, P2P yoğunken büyük envanter 20 saniyede bitmeyip "okunamadı" sayılabilir. En çok 10 sayfa okunur; daha büyüğü "okunamadı" sayılır ve ölçüme yazılır (öneriyle kaydedildi — ⚠). 1.000 eşyadan büyük envanterin seyrek olduğu tahmindir (§11.10, Ö1).
- **"Satın al"ın yeri:** alıcının takas denetiminde eksik olan 0–3 örnek + satıcının envanteri 1 okuma. Takas denetimi olmadan sipariş açılamaz: bütün örneklere yer yoksa verilen örnekler okunup saklanır, cevap "yoğun"dur, sonraki deneme yalnız eksiği ister. Örnekler tamam ama envantere yer yoksa envanter "geçici olarak okunamadı" sayılır ve sipariş açılır, satıcının onayında yeniden okunur (öneriyle kaydedildi — ⚠; 02 §24.7 tablosu). Satın alma dakikada en çok 3 yer kullandığı için **üç örneği tek seferde okunan yeni alıcının siparişi envanter okunmadan açılır**; satılmış eşya o hâlde ancak onayda görülür.
- **Onayın yeri:** 1 okuma. Alıcının denetimi satın almada saklanmıştır ya da Steam servisinin temiz kaydındadır (`acceptKnownClean`). Saklanan sonuç kaybolmuşsa 4 okuma gerekir ve "Satın al"daki kısmi ayırma işler; ama onayda envanter okunmadan geçilmez.
- **Saklanan örnekler:** takas denetiminin okunan her örneği 10 dakika saklanır (öneriyle kaydedildi — ⚠). Yarıda kalan denetim kaldığı yerden sürer. Üç örnek tamamlanınca sonuç bugünkü gibi 24 saat saklanır. Örnekler ve "takas edemez" sonucu yalnız pazar yerinin kaydındadır, **P2P bu kayıtları okumaz**: P2P bugün olumsuz sonucu bilerek saklamaz (`LimitedAccountService`).
- **Yayın ve yeniden açma:** satıcının en çok 5 dakikalık son pazar yeri okuması kullanılır; yoksa 1 okuma. Okuma satıcının bütün eşyasını kapsadığı için bir işlemde 100 eşyaya kadar yayınlanır ya da yeniden açılır.
- **Tek okuma:** aynı hesabın süren pazar yeri okuması varsa ikinci istek yeni okuma başlatmaz, onun sonucunu alır. Katılan okuma **ilk ayırmanın** 20 saniyesine bağlıdır: kendi ayırması taze olsa da ilkinin süresi dolunca "okunamadı" alır, yeni ayırmayla yeniden dener. İlk çağıran bağlantıyı kapatırsa okuma sürer, ancak bütün çağıranlar kapatınca bırakılır.
- Yeri ayrılmış okuma P2P kuyruğu dolduğu için 20 saniyede bitmezse Steam'e gitmeden bırakılır. İstemci bağlantıyı kapatırsa da bırakılır.
- Ölçüm: `skinora_steam_queue_depth` metriğine `class` etiketi, sınıf ve sonuç başına istek sayacı (`skinora_steam_queue_requests_total`), "yoğun" cevabı sayacı (`skinora_steam_market_queue_busy_total`), 60 saniyedeki toplam okuma (`skinora_steam_community_requests_last_minute`), okuma başına sayfa (`skinora_steam_market_inventory_pages`) ve 10 sayfayı aşan envanter (`skinora_steam_market_inventory_too_large_total`). Platform hesabında okuma sonucu sayacı (`skinora_steam_partner_inventory_reads_total`) da `class` taşır (`P2P` ya da `MARKET_VERIFY`).

**Platform hesabı kuyruğu** (alıcının envanteri ve iz; §2.6) yalnız `queueClass` alır, ayırma kullanmaz. Pazar yerinden yalnız teslim ve mutabakat okumaları girer; satın alma, onay, yayın ve arka planın envanter okumaları girmez. Pazar yerinin mutabakatı P2P'nin sık okuma bütçesine (6 istek/dk) girmez; kuyrukta P2P isteği varken yeni okuma başlatmaz. T185: `GET /api/partner-inventory` yalnız `P2P` ve `MARKET_VERIFY` alır, ötekiler 400. P2P'nin dakikada 12 hakkı yalnız P2P isteklerini sayar; pazar yeri kuyruk hızının en çok yarısını (6 istek/dk) kullanır ve toplam 12'nin altındayken başlar. Böylece iki kanal birlikte en çok 18 olur, ölçülmüş temiz 20'nin altında (öneriyle kaydedildi — ⚠).

**Değerler:**

| Sayı | Değer | Tür |
|---|---|---|
| Anonim kuyruk, ev IP'si | 6 sn arayla ~18 istekte (~90 sn) 429; 15 sn arayla engel sürdü | ölçüm, 2026-08-13 |
| Aynı, ikinci koşu | 8 sn arayla 15 istek geçti, 16.'sı 429; 4 dakika sonra açıldı | ölçüm, 2026-10-02 |
| Uzun süre dayanılan hız | Bilinmiyor; engel dakikalık hızdan uzun bir pencereye bakıyor | — |
| Sunucunun (VPS) sınırı | Bilinmiyor. `Accept-Language` başlığı düzeltildikten sonra yalnız birkaç okuma yapıldı (§2.5a) | — |
| Pazar yeri sınırı 4 / dk | Kuyruğun %40'ı | tahmin (⚠) |
| Arka plan 12 satıcı / saat | Dakikada 0,2 istek; 100 satıcıda bir tur ~8 saat | hesap; değerin kendisi tahmin (⚠) |

**Ne kadar sipariş taşınır (hesap; P2P kuyruğu boşsa ve Steam engel koymazsa):**

| | Alıcı yeni denetlenecek | Alıcı son 24 saatte denetlenmiş |
|---|---|---|
| Bir siparişin okuması | 4 satın alma + 1 onay = 5 (envanteri okunmadan açılırsa 4) | 1 + 1 = 2 |
| Dakikada satın alma | 1 (envanter okunmadan); ortak yer doluyken 2 dakikada 1 | 3; ortak yer doluyken 2 |
| Dakikada onay | Satın alma yoğunken 1, yoksa 3–4 | Aynı |
| Ortak yer hep doluysa (3 yer) | Saatte ~30 sipariş | Saatte ~90 sipariş |
| Ortak yer boşsa (4 yer) | Saatte ~45 sipariş | Saatte ~120 sipariş |
| Yayın, yeniden açma ve S27 envanteri | 10 dakikada 3–10 okuma (ortak yerden teslim taraması ve arka plan düşülünce) = saatte ~18–60 işlem; işlem başına 1 okuma | Aynı |

Yeni alıcı satırları siparişin 5 okumasıyla hesaplandı. Satıcı fiyatları 5 dakikadan uzun sürede girerse yayın ikinci bir okuma ister ve işlem sayısı yarıya iner. Kişi başına yayın payı (10 dakikada 3, 07 §13.1) bu payın alt ucuna eşittir: art arda okuma başlatan tek satıcı yoğun anda payı doldurabilir. Aynı dakikada iki yeni alıcı taşınamaz: ikincisi "yoğun" alır. P2P okudukça bu sayılar düşer; P2P dakikada 10 okuyorsa pazar yeri hiç okuyamaz.

**Büyüme yolu: ikinci okuma hesabı (proje sahibi kararı, 2026-12-27).** Pazar yerinin envanter okumaları için ikinci bir Steam okuma hesabı kullanılır. Hesabı proje sahibi sağlar; yeni açılmış olması gerekmez. Ayrı çıkış adresi (ikinci IP) yalnız yedek seçenektir.

| Konu | Kural |
|---|---|
| Dayanak (ölçüm, §2.6 ve §2.4.1) | Oturumlu hesapta dakikada 20 istek temiz geçti; aynı IP'de oturumlu istek engelliyken oturumsuz istek 200 aldı (2026-12-08). Steam Guard'sız bir hesap başka birinin eşyasını okuyabildi |
| Görev ayrımı | Bugünkü okuma hesabı teslim, mutabakat ve ödeme doğrulamasında kalır. Pazar yerinin envanter okumaları (satın alma, onay, yayın, arka plan) onun kuyruğuna **girmez** (⚠ PARA) |
| Nasıl okur | Var olan `PlatformAccountQueue` düzeni: hesap başına bir kuyruk, 429'da yalnız o hesap soğur. İstemci yalnız `GET` izin listesiyle çalışır (§2.4.1) |
| Yapmadığı | Platform bu hesapla teklif göndermez, eşya ve para taşımaz |
| Hesap engellenir, kapanır ya da oturumu düşerse | Okuma bugünkü girişsiz yola döner. Para tarafı etkilenmez |
| Hesabın listesi eksik gelirse | Girişsiz yol da okunur, çünkü o tam gelebilir. O da eksikse "eksik olabilen liste" kuralı işler ve hesap suçlanmaz; girişsiz yol hiç okunamazsa hesabın listesi aynı kuralla kullanılır (öneriyle kaydedildi — ⚠) |
| Kapsam dışı | Alıcının takas kısıtı denetimi profil sayfasını okur. Bu uç hesapla ölçülmedi, bu yüzden bugünkü sınırda kalır |
| Gizlilik | Hesabın adı ve SteamID'si belgelere ve repoya yazılmaz; kimlik bilgisi bugünkü okuma hesabınınki gibi yalnız sır olarak verilir |
| Ölçüm (2026-12-27, ev IP'si, ikinci hesap tarayıcıda oturumlu, `GET /inventory/{steamId}/730/2`, hedef hesabın kendi envanteri) | Üç turda 240 hızlı istek, tur başına ~2,4 dakika, turlar arasında 1 dakika ara: **429 hiç gelmedi**. Ama başarılı okumadan sonraki 2 saniye içinde gelen her istek (119 istek) **500** aldı; 2 saniyeden uzun beklenince 200 döndü. 2026-12-08'de `partnerinventory` ucu benzer sıklıkta ~29 istekte 429 vermişti (§2.6); iki uç farklı davranıyor. Nedeni bilinmiyor |
| Ölçümden çıkan kural | Bu hesapta iki okumanın arası en az 3 saniyedir. 500 geçici sayılır: envanter gizli ya da eşya yok anlamına **gelmez**, okuma bir kez, en az 3 saniye sonra yinelenir (öneriyle kaydedildi — ⚠) |
| Ölçülmedi | (1) Aynı IP'deki iki hesabın sınırının ayrı sayılıp sayılmadığı (2026-12-27 denemesinde sınıra ulaşılmadığı için cevap çıkmadı; sahip kararıyla sonraya bırakıldı, yapımı bekletmez) ve sunucu IP'sindeki durum. (2) Hesabın `partnerinventory` yoluyla kendi envanterini, takas bağlantısı platformda kayıtlı olmayan satıcıyı ve gizli envanteri okuyup okuyamadığı (§11.10, Ö9) |

**Kodda netleşenler (T187, `MarketReadAccount`; "öneri" yazanlar öneriyle kaydedildi — ⚠):**

| Konu | Davranış |
|---|---|
| Ne zaman hesapla okunur | Hesap kurulu, oturumu açık, o sırada giriş yenilemiyor, soğumada değil ve boş yeri varsa. Ayırma cevabının biçimi değişmez; çağıran hangi yolla okunduğunu bilmez. Envanter hesaba verilince anonim kuyrukta yer tutmaz, üç takas örneği ile envanter aynı işlemde sığabilir. Anonim yolun engel penceresi hesapla okumayı durdurmaz |
| Hesaba verilmeyen | `P2P`, `MARKET_VERIFY`, takas denetimi; örnekleri eksik kalan satın alma; hesabın **kendi** envanteri (ne cevap geldiği ölçülmedi) |
| Aynı anda söz verilen okuma (öneri) | En çok 3; üçüncüsü yalnız satıcı onayınındır, arka plan yalnız hesap boşken. Dolu ise anonim yer aranır, o da yoksa "yoğun". Dakikalık bir kapasite sayısı değildir (Ö9). `marketLimitPerMinute` yalnız anonim yolu sınırlar; arka planın saatte 12 sınırı iki yolun toplamıdır: girişsiz tekrarlanan okuma bir kez sayılır, kullanılmayan ya da süren okumaya katılan (sonucu beklemeden kopan dahil) ayırma hak harcamaz |
| Aralık | Bir cevabın bitişi ile sonraki isteğin başlangıcı arası en az 3 sn; sayfalar ve yinelemeler dahil |
| Sonuç sayılan | Yalnız eksiksiz okunmuş, içinde eşya olan envanter. 401 / 403 `null` ("yok" / "gizli"), **0 eşya** ve toplam sayısı olmayan cevap hesapla ölçülmediği için kesin sayılmaz, girişsiz sorulur (öneri). Girişsiz cevabın anlamı değişmez |
| Yineleme | 5xx bir kez. Oturumsuz cevap (yönlendirme, HTML, gövdeli 401 / 403): oturum bir kez yenilenir, istek bir kez yinelenir. Okuma yenilemeyi en çok kendi 14. saniyesine kadar bekler, sonra girişsiz yola döner. 429 yinelenmez, yalnız bu hesap 60 → 600 sn soğur; üst üste 3 başarısız okuma da aynı soğumayı başlatır (öneri) |
| Giriş süresi sınırı | Bu hesabın bir girişi en çok 30 sn sürer (öneri). Aşılırsa başarısız giriş sayılır: oturum göstergesi 0 olur, okumalar girişsiz yapılır, giriş 1 → 2 → 4 → … → 30 dk arayla yeniden denenir; geç gelen cevap kullanılmaz. Giriş sürerken yeni okuma hesaba verilmez. Platform hesabında sınır yoktur (P2P değişmez; backlog `PlatformLoginHasNoTimeout`) |
| Girişsiz yola dönüş | Okuma o anda anonim kuyrukta olağan sınırlarla yer arar. Aynı 20 saniye içindedir; son 6 saniye buna ayrılır (öneri). Yer yoksa `STEAM_UNAVAILABLE`, engel penceresi açıksa `STEAM_RATE_LIMITED` |
| Büyük envanter | 3.000 eşyadan büyük envanter ilk sayfadan sonra girişsiz okunur: 3 sn aralıkla 20 saniyeye sığmaz (öneri) |
| İstek | `GET /inventory/{steamId}/730/2`; başka yol, yöntem ya da teklif ucu göndermeden reddedilir. `Referer` o profilin envanter sayfasıdır |

Yukarıdaki sayılar girişsiz yolun hesabıdır ve alt sınır olarak kalır: ikinci hesap düşerse bu yola dönülür. Steam girişsiz yola da engel koyarsa onlar da tutmaz (aşağıdaki uyarı). İkinci hesap için ölçümden önce kapasite sayısı yazılmaz. Ölçümden sonra bu bölümün kuyruk tablosu güncellenir.

> **Uyarı:** ölçülen pencere ~15–18 istektir. Dakikada 4 istek bile bu pencereyi yaklaşık 4 dakikada doldurabilir; yukarıdaki sipariş sayıları bu yüzden üst sınırdır, söz değildir. Sınırın değeri açılıştan önce **sunucunun IP'sinden** ölçülür (§11.10, Ö1). Engel gelince: satıcının envanteri okunamazsa sipariş yine açılır; **alıcının takas denetimi okunamazsa sipariş açılmaz**; onayda satıcı yeniden dener.

### 11.3 Steam Engelinin Ayırt Edilmesi

T185 ile Steam servisinde kodda. Öncesinde sidecar 429'u içeride 3 kez dener, sonra 503 `STEAM_UNAVAILABLE` dönerdi; backend kota engelini gerçek kesintiden ayıramazdı. P2P'de 3 deneme ve cevabın kendisi değişmedi, yalnız kod ayrıldı ve `retryAfterSeconds` eklendi. Tablo envanter ucu içindir; takas kısıtı ucu altındadır:

| Hâl | HTTP | `code` | Ek alan | Kim nasıl davranır |
|---|---|---|---|---|
| Okundu | 200 | — | — | — |
| Gizli / envanter yok | 422 / 404 | Bugünkü | — | Gizli envanter "cevap vermedi" sayılmaz |
| Steam engel koydu (429) | 503 | `STEAM_RATE_LIMITED` | `retryAfterSeconds` | Pazar yeri okuması hemen "cevap vermiyor" sayılır; arka plan taraması bu süre + 10 dakika durur |
| Pazar yeri okumasına yer yok | 503 | `MARKET_QUEUE_BUSY` | `retryAfterSeconds` | Yalnız yer ayırma ucundan gelir (§11.2). Kullanıcı "yoğun" görür; engel sayılmaz, arka plan durmaz |
| Steam hatası, ağ hatası, 20 saniye doldu | 503 | `STEAM_UNAVAILABLE` | — | Bugünkü |

- **P2P değişmez:** P2P çağrıları 503'ü bugünkü gibi "okunamadı" sayar; yeni kodlara bakmaz.
- **Takas kısıtı ucu** (`/api/account-limited/:steamId`, §2.2a) aynı kuyruğu kullanır ve engeli ilk gören o olabilir. T185'ten önce 429 ile bozuk sayfayı ayırmaz, ikisine de `STEAM_PROFILE_UNREADABLE` dönerdi. Artık 429 burada da 503 `STEAM_RATE_LIMITED` + `retryAfterSeconds` olur ve aşağıdaki engel penceresini açar; öteki bütün okunamama hâlleri `STEAM_PROFILE_UNREADABLE` kalır. P2P yeni koda da "okunamadı" der (yalnız HTTP durumuna bakar).
- **Engel penceresi:** Steam `Retry-After` göndermiyor (ölçüm, 2026-08-13). Kuyruk 429 görünce pazar yeri sınıflarına 240 saniye kapanır; üst üste engelde süre ikiye katlanır, en çok 1.800 saniye olur; ilk başarılı okuma sıfırlar (öneriyle kaydedildi — ⚠). 240 saniye, ölçümde engelin 4 dakika sonra kalkmış olmasından gelir. T185: bir P2P işi denemeleriyle birlikte tek engel sayılır; pencere açıkken gelen P2P 429'u da süreyi katlar; gizli envanter ve öteki hatalar pencereyi kapatmaz.
- Pencere açıkken gelen pazar yeri isteği Steam'e gitmeden `STEAM_RATE_LIMITED` alır. P2P isteği bugünkü gibi gider; başarılı olursa pencere kapanır.
- `STEAM_RATE_LIMITED` platform hesabının bugünkü `RATE_LIMITED` kodundan ayrıdır: iki kuyruğun sınırı ayrıdır (§2.6).
- **Kesinti sayılmaz:** engel tek başına `STEAM_OUTAGE` dondurması başlatmaz; dondurmayı bugünkü sağlık yoklaması başlatır.

### 11.4 Okunup Teslim Edilmiş Son Blok Zamanı (⚠ PARA)

**Neden gerekir:** ödeme süresi dolan sipariş, ancak süre içinde zincire girmiş bir ödemenin kalmadığı kesinleşince iptal edilir (05 §12.7). Zincirin ilerlediğini bilmek yetmez; servisin o bloğa kadar **okuyup backend'e teslim ettiğini** bilmek gerekir. Ethereum servisi bunu T198'den beri bildirir; TRON servisi henüz bildirmez.

**Uç (iki zincir servisinde de):** `POST /api/monitor/progress`

> **Yapım sırası:** ilk açılış yalnız Ethereum ile olduğu için önce Ethereum servisinin ucu yapıldı (11 §F10 T198). TRON servisinin ucu, TRON pazar yerinde açılmadan önce yapılır (T221).

```json
{ "network": "ETHEREUM", "addresses": ["0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed"] }
```

```json
{
  "network": "ETHEREUM",
  "readAt": "2026-12-27T18:20:05Z",
  "addresses": [
    {
      "address": "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed",
      "state": "OK",
      "deliveredThroughBlock": "21500031",
      "deliveredThroughTime": "2026-12-27T18:05:11Z"
    }
  ]
}
```

En çok 100 adres. Cevap servisin belleğinden gelir, sağlayıcıya istek **atılmaz**; bu yüzden kotaya yükü yoktur ve her 30 saniyede sorulabilir. Diğer uçlar gibi `X-Internal-Key` ve ağ denetimi ister.

**Verilen söz:** `deliveredThroughTime` = T ise, bu adrese T anına kadar (T dahil) kesinleşmiş bloklarda gelen, siparişin beklenen token'ındaki **her** transfer backend'e bildirilmiş ve backend tarafından **kabul edilmiştir**. "Kabul edildi" = 200 ve cevabın gövdesindeki `data.result` `Applied` ya da `Idempotent`. HTTP 200 tek başına kabul değildir: backend tanımadığı ya da geçersiz saydığı bildirimi bugün 200 ve `Unknown` / `Invalid` ile **düşürür**.

| `state` | Anlamı | Backend |
|---|---|---|
| `OK` | Söz geçerli | T, `PaymentDeadline`'dan sonraysa iptal koşulu 2 sağlanır |
| `CATCHING_UP` | Servis geçmişi okuyor (yeniden başlama) | Bekler |
| `REFUSED_EVENT` | Backend, **beklenen token'ın** ödeme bildirimini kabul etmedi: 4xx, ya da 200 ile `Applied` / `Idempotent` dışında ya da okunamayan bir `result` | Bekler; yöneticiye para alarmı |
| `NOT_WATCHED` | Adres bu serviste kayıtlı değil | Bekler; dakikalık yeniden kurma işi adresi ekler |

`OK` dışındaki hâllerde iki `deliveredThrough…` alanı `null`'dır. Cevap yoksa, 5xx ise ya da adres cevapta yoksa backend **bekler**. Hiçbir hata iptal sonucuna çevrilmez.

**Servislerin değeri nereden ürettiği:**

| | Ethereum | TRON |
|---|---|---|
| Bugün var olan | Adres başına kesintisiz okunmuş blok (`contiguousThrough`); imleç, olaylar teslim edilince ilerler | Aşama başına zaman imleci; kesinleşmiş blok 60 saniyede bir okunur (`SolidBlockTracker`) |
| Blok | `contiguousThrough` | Yoklamadan **önce** okunmuş son kesinleşmiş blok |
| Zaman | O blok bir `finalized` başıysa başın zamanı; değilse geçilmiş son başın zamanı | O bloğun zamanı |
| Ne zaman ilerler | O bloğa kadar bütün bildirimler kabul edilince | O yoklama iki aşamayı da son sayfasına kadar okudu, bütün kayıtlar işlendi **ve** o blokta ya da öncesinde kesinleşme bekleyen kayıt yok |
| Olağan gecikme | Kesinleşme 12,8–18,8 dk (ölçüm, 2026-10-17) + en çok 45 sn yoklama (hesap) | Kesinleşme ~1 dk (hesap: 20 blok × 3 sn) + en çok 60 sn blok okuması (hesap) |

- **Reddedilen bildirim (⚠ PARA):** iki servis de kalıcı ret (4xx) alan bildirimi düşürüp **işlenmiş sayar** ve ilerler. 200 + `Unknown` / `Invalid` cevabını da teslim sayar; TRON servisi gövdeyi hiç okumaz, Ethereum servisi T198'den beri yalnız bu uç için okur. Bu uçta ikisi de öyle sayılamaz: ödeme backend'e ulaşmamıştır. Değişen taraf **servistir**: gövdedeki `result`'ı okur ve yalnız bu ucun değerinde kullanır. Backend'in cevabı, HTTP kodu ve P2P'nin teslim ve yeniden deneme yolu değişmez; backend 4xx dönseydi P2P'nin bildirimleri de etkilenirdi. Reddedilen bildirim siparişin beklenen token'ıysa servis adresi `REFUSED_EVENT` durumuna alır ve değer ilerlemez. Yanlış ya da sahte token bildirimi aynı yoldan gider ama siparişin ödemesi değildir: onun reddi adresi kilitlemez; yanlış token'ınki yalnız alarm verir, sahte token'ınki yalnız sayılır ve loga yazılır (⚠ öneri, 2026-12-30: para değildir, nedeni giderilemez ve gerçek alarmı örter); yoksa adrese çöp token yollayan biri siparişin iptalini durdurabilirdi. Bu söz **reddedilen** bildirim içindir; hep 5xx alan bildirim reddedilmiş sayılmaz ("Deftere sığmayan transfer" maddesi). Alarm: `skinora_*_monitor_refused_events{token_class}` > 0 (`spam_token` hariç), para seviyesinde. Bildirimin kendisi bugünkü gibi yeniden gönderilmez; yönetici nedeni giderip servisi yeniden başlatınca adres baştan okunur.
- **TRON'un liste gecikmesi:** TronGrid'in liste ucu, kesinleşmiş bir transferi bir süre göstermeyebilir. Bu gecikme ölçülmedi (§11.10, Ö4). Ölçülene kadar TRON'da değer 60 saniye geriden bildirilir (öneriyle kaydedildi — ⚠). TRON pazar yerinde zaten kapalıdır.
- **Deftere sığmayan transfer (§3.4):** backend 200 ve `Invalid` döner, yani bildirim reddedilmiştir. Beklenen token'daysa yukarıdaki kural işler: adres `REFUSED_EVENT` olur, sipariş iptal edilmez, para alarmı gelir. Yanlış token'daysa değer ilerler, yalnız alarm gelir. Sahte token'daysa değer ilerler, alarm gelmez; ham tutar backend log'undadır. Bildirimi kalıcı olarak 5xx alan bir transfer ise ilerlemeyi durdurur; Ethereum'da okuma sırası bütün adreslerde ortak olduğu için hepsinde (backlog `UndeliverableReportStopsScan`).
- **Yeniden başlama:** kayıt bellektedir. Servis açılınca adresler `NOT_WATCHED`, sonra `CATCHING_UP` olur; hiçbir an yanlış `OK` dönmez.
- **Ethereum'da `OK` için ek koşullar (T198; öneriyle kaydedildi — ⚠).** Emin olunamayan her hâl `CATCHING_UP` döner, yani sipariş bekler:
  - Adresin başlangıç bloğu (`watchFromBlock`) kayıtlıdır ve okuma o bloktan ya da öncesinden başlamıştır. Başlangıcı bilinmeyen adres hiç `OK` olmaz; "bundan önce de ödeme yoktu" denemez.
  - 6 saatlik bakiye mutabakatı adreste siparişin token'ı için açıklanamayan fark bulmamıştır. Bulduysa bir transfer kaçmıştır; `OK` geri alınır.
  - Sağlayıcı kesinleşmiş zincirde kendisiyle çelişmemiştir. Çelişki: aynı numarada başka hash ya da zaman, geriye giden zaman, `removed` işaretli kayıt, istenen aralığın dışında kayıt, izinli token'ın okunamayan transferi. Olursa **bütün** adresler servis yeniden başlatılıp baştan okunana kadar `CATCHING_UP` kalır ve servis log'una hata yazılır.
  - Başın zamanı servisin saatinden ileri değildir; ileri zaman hiç kullanılmaz, son geçerli zaman kalır.
- **Bölünen bildirim:** ödeme iki bildirimle gider (`PaymentDetected`, `PaymentConfirmed`). İkisi de kabul edilmeden transfer kabul edilmiş sayılmaz. Cevabın gövdesi 5 saniyede okunamazsa sonuç okunamamış sayılır; bildirim yine teslim edilmiştir ve yeniden gönderilmez.
- **Geçersiz istek:** 1–100 geçerli adres taşımayan gövde 400 `INVALID_PROGRESS_REQUEST` alır.
- **Backend istemcisi (T198):** `IBlockchainSidecarClient.ReadMonitorProgressAsync`. Cevap yok, zaman aşımı, 200 dışı kod, okunamayan ya da yarım gövde, başka ağ, cevapta olmayan ya da iki kez geçen adres ve tanınmayan `state` "bekle"dir. §11.5'teki 60 saniye kuralı burada da uygulanır; servisin saati en çok 5 saniye ileri olabilir ve T, `readAt`'ten ya da backend'in saatinden ileri olamaz (öneriyle kaydedildi — ⚠). **Bedeli:** iki sunucunun saati 60 saniyeden çok ayrışırsa bütün siparişler bekler.
- **Sınırı:** sağlayıcı bir transferi listede hiç göstermezse servis bunu o an anlayamaz; farkı yalnız 6 saatlik bakiye mutabakatı bulur (backlog `ProviderOmittedLogsLookRead`).
- **Sözleşme örnekleri:** `sidecar-ethereum/contracts/monitor-progress/`; servisin ve backend'in testleri aynı dosyaları okur.
- **Tek kaynak:** kesinleşme payının uzunluğu (25 ve 5 dakika) ile bu uç ayrı işlerdir. Pay dolmadan iptal yok; pay dolunca da bu uç onaylamadan iptal yok.

### 11.5 İmza Servisinin Tavanı ve Kalanı Bildirmesi (⚠ PARA)

**Uç (iki zincir servisinde de):** `GET /api/transfer/outflow-capacity`

> **Yapım sırası:** §11.4'teki gibi; Ethereum servisinin ucu T198 ile yapıldı, TRON servisinin ucu, TRON pazar yerinde açılmadan önce yapılır (11 §F10 T221).

```json
{
  "network": "ETHEREUM",
  "token": "USDT",
  "windowHours": 24,
  "dailyCap": "9000.00",
  "usedOnChain": "2450.00",
  "inFlight": "120.00",
  "remaining": "6430.00",
  "maxSingleTransfer": "3000.00",
  "readAt": "2026-12-27T18:20:05Z"
}
```

(`maxSingleTransfer` örnek değerdir.)

| Konu | Kural |
|---|---|
| Hesap | İmza anındaki denetimin (`TransferGuard`) **aynı metodu**; ikinci bir hesap yazılmaz. `remaining` = tavan − zincirde görülen − imzalanmış ama görülmemiş; sıfırın altına inmez |
| Hangi blok | Bu uç metodu **kesinleşmiş son blokla** çağırır; imza anındaki denetim bugünkü gibi son blokla sürer. Kesinleşmiş blokta henüz görülmeyen gönderimler imza günlüğünden `inFlight`'a girer; yani kalan, gerçekte olduğundan büyük bildirilmez. **Bu iki kural yalnız Ethereum içindir.** TRON servisinde kesinleşmiş blok parametresi ve imza günlüğü yoktur, `inFlight` bellektedir ve yeniden başlamada kaybolur; kalan o anda büyük görünebilir. Son sözü imza anındaki denetim söylediği için ödeme aşırı gitmez, yalnız bekler. TRON açılmadan önce bu fark yeniden değerlendirilir |
| Hangi ağ | Servisin ağ denetimi yalnız `POST` gövdesine bakar, bu uç `GET`'tir. Backend cevaptaki `network` alanını sorduğu ağla karşılaştırır; tutmuyorsa cevabı okunamamış sayar, yer açmaz ve para alarmı verir. **Alarmın sınırı:** yalnız başka ağ adı taşıyan 200 cevabında çalar. Ethereum adresinde TRON servisi varsa bugün ilerleme sorusu 400 ya da 404, tavan sorusu 404 alır: cevap yine kullanılmaz ("bekle", "yer yok") ama para alarmı gelmez, yalnız uyarı log'u yazılır. Bunu T201'in bekleme nedeni ve alarmları görünür kılar |
| Kapsam | Sıcak cüzdandan çıkan her şey: iki kanalın ödemeleri ve sıcak cüzdandan çıkan iadeler. Soğuk cüzdana aktarım sayılmaz |
| Uçta imzadan sıkı sayılanlar (Ethereum, T198; öneriyle kaydedildi — ⚠) | İmza anındaki denetim değişmedi. Bu uç ayrıca iki gönderimi `inFlight`'ta tutar: 24 saatten önce imzalanıp pencerenin dışında bloğa girdiği bilinmeyen gönderim ve geri döndüğü henüz kesinleşmemiş gönderim. Kalan bu yüzden imza servisinin izin vereceğinden küçük olabilir, büyük olamaz |
| İmza günlüğüne güvenilemiyorsa (Ethereum, T198; öneriyle kaydedildi — ⚠) | `inFlight` günlükten geldiği için günlüğün eksik olduğu bilinen hâllerde sayı verilmez, 503 `OUTFLOW_HISTORY_INCOMPLETE` döner: zincir günlüğün ilerisinde (nonce kuralı), yöneticinin onayladığı nonce henüz kesinleşmedi, ya da son 24 saatte bir nonce'u günlükte olmayan bir işlem aldı |
| Bağlayıcı mı | Hayır. Yer ayırmaz; son söz imza anındadır. Backend pay hesabını kendi kilidi altında yapar (05 §12.10) |
| Okunamazsa | 503 `OUTFLOW_HISTORY_UNAVAILABLE` / `OUTFLOW_HISTORY_INCOMPLETE`; tavan ayarlı değilse 503 `TRANSFER_LIMIT_NOT_CONFIGURED`. Backend yer açmaz, ödeme bekler. Son kesinleşmiş blok bayatsa da `OUTFLOW_HISTORY_UNAVAILABLE` döner; sıcak cüzdan, USDT adresi ya da tek transfer tavanı ayarlı değilse de `TRANSFER_LIMIT_NOT_CONFIGURED` döner. Başka hata kodu bu uçtan çıkmaz |
| Ne zaman sorulur | Yalnız sırada aday varken, dakikada en çok bir. Cevap 60 saniyeden eskiyse kullanılmaz; `readAt` okumalar başlamadan alınır. Karar kilit altında verilirken yaşa yeniden bakılır (`OutflowCapacity.IsFreshAt`) |
| Backend istemcisi (T198) | `IBlockchainSidecarClient.ReadOutflowCapacityAsync`. Okunamayan her cevap, USDT dışı token, 24 dışı pencere ve parçaları kalanı vermeyen gövde "yer yok"tur. Başka ağ adı taşıyan cevap ayrıca para alarmı verir: `admin-money-alarm-raised`, `kind = blockchain.service-wrong-network` (ilerleme ucunda da) |
| İmza anında ret | `DAILY_OUTFLOW_LIMIT_EXCEEDED` **iki kanalda da** "bekle" demektir: satır `PENDING` kalır, deneme hakkı harcanmaz (P2P için proje sahibi kararı, 2026-12-27; bugün P2P satırı `FAILED` olur). İki servis de tavanı imzadan önce denetler, bu cevap "imzalanmadı" demektir. Öteki kesin cevaplar ve önceki denemenin damgası aşağıdadır |
| P2P'de kullanım | P2P ödemesi bu uca sormaz, servisin reddiyle bekler: uç TRON'da ancak T221 ile gelir |

**Kesin "imzalanmadı" cevapları (⚠ PARA; liste iki servisin kodundan çıkarıldı, 2026-12-27).** TRON sütunu T172t'den beri uygulanır (#429); tek listesi koddadır (`SingleAttemptSends.NotSignedCodes`, 08 §3.3b "TRON'da tek deneme"), buradaki sütun onun kümelere ayrılmış hâlidir ve ayrışırsa kod geçerlidir. Ethereum sütununun bir kısmı bugün var (ilk denemede gelen 400 ve her `deferred` cevap damgayı siler, 08 §3.3b); kalanı ve iki ağda tavanda bekleme hedeftir, görev T203. Backend gönderim damgasını (`DispatchStartedAt`; pazar yeri satırında pay damgası da) imzadan önce yazar. Aşağıdaki cevap gelirse **bu denemenin** yazdığı damga boşalır. **Tabloda olmayan her cevap belirsizdir** ve damga kalır; TRON'da ödeme ve iade satırı o anda `FAILED` olur ve yeniden denenmez (05 §12.10 "TRON'da belirsiz gönderim"). Yeni bir kod eklenirse listeye yalnız her döndüğü yer imzadan önceyse girer; TRON'da önce koddaki listeye, aynı PR'da bu tabloya yazılır.

| Küme | TRON servisi | Ethereum servisi |
|---|---|---|
| Servise hiç ulaşılmadı ya da istek kapıda döndü (geçici) | Bağlantı kurulamadı ya da ad çözülemedi; 401 (iç anahtar tutmuyor; backend bugün de geçici hata sayar). Zaman aşımı, bağlanırken olsa da, bu kümede **değildir** | Aynı |
| Tavandan önce ya da tavanda, kalıcı ret | `NETWORK_MISMATCH`, `INVALID_TRANSFER_REQUEST`, `INVALID_TRANSFER_AMOUNT`, `HOT_WALLET_NOT_CONFIGURED`, `TOKEN_CONTRACT_NOT_CONFIGURED`, `TRANSFER_LIMIT_NOT_CONFIGURED`, `TRANSFER_AMOUNT_ABOVE_LIMIT`, `OUTFLOW_HISTORY_INCOMPLETE` | `NETWORK_MISMATCH`, `INVALID_TRANSFER_REQUEST`, `INVALID_TRANSFER_AMOUNT`, `HOT_WALLET_NOT_CONFIGURED`, `TOKEN_NOT_ALLOWED`, `TOKEN_CONTRACT_NOT_CONFIGURED`, `TOKEN_CONTRACT_UNSAFE`, `RECIPIENT_BLACKLISTED`, `TRANSFER_LIMIT_NOT_CONFIGURED`, `TRANSFER_AMOUNT_ABOVE_LIMIT` |
| Cüzdan uyuşmazlığı (`deferred`, tavandan önce; T179) | `HOT_WALLET_MISMATCH` | `HOT_WALLET_MISMATCH` |
| Tavan reddi (bekleme) | `DAILY_OUTFLOW_LIMIT_EXCEEDED` | `DAILY_OUTFLOW_LIMIT_EXCEEDED` |
| Tavan ölçülemedi ya da yeri belli değil (geçici) | `OUTFLOW_HISTORY_UNAVAILABLE` | `OUTFLOW_HISTORY_UNAVAILABLE`, `RPC_UNAVAILABLE`, `RPC_ALL_PROVIDERS_FAILED`; kalıcı: `RPC_ERROR`, `RPC_CHAIN_MISMATCH` |
| **Tavandan sonra**, imzadan ya da yayından önce | Geçici: `TRANSFER_BUILD_FAILED`; kalıcı: `TRANSFER_NO_PRIVATE_KEY` | Geçici: `FEE_QUOTE_UNAVAILABLE`, `JOURNAL_BEHIND_CHAIN`, `REVERTED_HASH_NOT_FINAL` ve `deferred` cevaplar (`FEE_ABOVE_CAP`, `ETH_PRICE_UNAVAILABLE`, `GAS_ESTIMATE_UNAVAILABLE`, `GAS_ESTIMATE_ABNORMAL`, `HOT_WALLET_GAS_LOW`); kalıcı: `TRANSFER_SIMULATION_REVERTED`, `SIGNER_POLICY_REJECTED`, `SIGNER_KEY_MISMATCH` (günlüğe yazılmadan reddedilir) |
| Yalnız depozitten çıkan iade | `DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED`, `DEPOSIT_REFUND_LIMIT_NOT_CONFIGURED`, `DEPOSIT_REFUND_LEDGER_UNAVAILABLE`; `DELEGATION_NOT_WIRED`, `DEPOSIT_ADDRESS_MISMATCH`, `HD_WALLET_NOT_CONFIGURED`, `INVALID_DERIVATION_INDEX`, `HD_ROOT_NOT_MASTER`, `INVALID_MASTER_MNEMONIC`, `DERIVATION_FAILED`, `SWEEPER_NOT_CONFIGURED`, `INVALID_FALLBACK_AMOUNT`; token transferinden önceki TRX adımı: `FEE_ESTIMATE_HTTP_ERROR`, `FALLBACK_TRX_BUILD_FAILED`, `FALLBACK_TRX_BROADCAST_REJECTED`, `FALLBACK_TRX_BROADCAST_FAILED`, `DEPOSIT_ACTIVATION_NOT_CONFIRMED`, `DEPOSIT_TRANSFER_WOULD_REVERT`, `DELEGATION_AND_FALLBACK_FAILED`, `TRX_TOP_UP_NOT_CONFIRMED`, `TRANSFER_WINDOW_ELAPSED` | `deferred` `DEPOSIT_REFUND_…` ve `FUEL_…` cevapları; `DEPOSIT_REFUND_PERMIT_UNAVAILABLE`, `DEPOSIT_ADDRESS_MISMATCH`, `HD_WALLET_NOT_CONFIGURED`, `INVALID_DERIVATION_INDEX`, `HD_ROOT_NOT_MASTER`, `DERIVATION_FAILED` |
| **Belirsiz** (örnekler) | `TRANSFER_BROADCAST_REJECTED`, `TRANSFER_BROADCAST_FAILED` (işlem kurulurken düşen bağlantı da bu kodu döner), `INTERNAL_ERROR` (depozitten iadede imzadan önceki düğüm okuması düşünce de). İmzadan önceki bu iki hâl güvenli yönde belirsiz sayılır; T222 (14) imza öncesi koda çevirir (backlog `TronPreSignErrorsLookUnknown`) | `IDEMPOTENCY_CONFLICT`, `TRANSFER_NONCE_CONFLICT` (kimlik altında imza vardır), `INTERNAL_ERROR` |

İki serviste de zaman aşımı, kopan bağlantı, boş ya da çözülemeyen cevap ve tanınmayan 4xx / 5xx belirsizdir. "Tavandan sonra" kümesi ve başarılı gönderim, tavanın geçildiğini gösterir ve `OutflowHeldAt`'i boşaltır; öteki cevaplar boşaltmaz (05 §12.10). T172t'den önce backend "bağlantı kurulamadı" ile "bağlantı koptu"yu aynı kodla (`TRANSPORT_FAILURE`) görüyordu; T172t ikisini TRON için ayırır, T203 ayrımı Ethereum'da da kullanır. Ağın kalan turunu durduran kesici ikisinde de çalışır.

**Eski damga (önceki deneme belirsizken gelen kesin cevap; ⚠ PARA, öneriyle kaydedildi — ⚠):**

- **TRON: bu hâl doğmaz.** Servisin imza günlüğü yoktur, cevap yalnız o denemeyi anlatır; bu yüzden belirsiz denemeden sonra servise yeniden sorulmaz (proje sahibi kararı, 2026-12-27; T172t) ve damga yalnız elle çözümle silinir. Gönderim günlüğü T222 ile gelince bu madde yeniden yazılır.
- **Ethereum: yalnız `deferred` cevap ve `DAILY_OUTFLOW_LIMIT_EXCEEDED` siler.** Servis her denetimden önce imza günlüğüne bakar: kimlik daha önce imzalansaydı ret değil, kayıtlı hash dönerdi (imza yayından önce günlüğe yazılır). Bu gerekçe **günlük sağlamken** geçerlidir. Günlük kaybolmuşsa ve uçuşta tek işlem varsa ikinci çıkışı **nonce kuralı** durdurur: eski işlem zincirde görünüyorsa yeni imza `JOURNAL_BEHIND_CHAIN` ile durur; görünmüyorsa yeni işlem aynı nonce'u alır ve ikisinden yalnız biri bloğa girebilir. **Sınırı:** birden çok işlem uçuştaysa ve düğüm ilkini görmüyorsa yeni işlem ilk boş nonce'u alır, eskisi sonrakinde kalır ve ikisi de girebilir. **Bekleme cevabı günlük kaybını örtmez (T179, ⚠ PARA):** tavan, ücret ve kur beklemeleri nonce denetiminden önce karara bağlanır; servis böyle bir cevap vermeden önce hesabın nonce'unu da okur, günlük gerideyse "bekle" değil `JOURNAL_BEHIND_CHAIN` döner ve damga kalır. Okuyamazsa geçici hata döner, damga yine kalır. (Önce damga siliniyordu: gönderilmiş ödemenin üstüne alıcı iadesi açılabiliyordu.) Birden çok işlemin uçuşta olduğu hâl için günlük kaybolur ya da yedekten geri yüklenirse DEPLOY_RUNBOOK §D yordamı bitmeden gönderim açılmaz (`outbound.dispatch_paused`; §D adım 7). Ayrıca operatör günlük kaybından sonra nonce'u elle onaylarsa bu koruma kalkar; DEPLOY_RUNBOOK §D bu yüzden önce satırların zincirle eşlenmesini ister. Öteki kesin cevaplar eski damgayı silmez: bir kısmı (401, istek biçimi, bağlantı hatası) günlüğe bakılmadan döner, kalanında bugünkü kural korunur.

**Backend'in yer hesabı:** pazar yeri ödemesi ancak iki koşul birden sağlanırsa serbest kalır:

1. kullanılan pay + ayrılan yer + bu ödeme ≤ tavan × `marketplace.payout_share_ratio` (bugün 6.000 USDT)
2. bu ödeme ≤ `remaining` − bekleyen P2P çıkışı − ayrılan yer − yolda (dört büyüklüğün tanımı 05 §12.10)

**Yönetici onayı bekleyen ödeme:** pazar yerinde onay, para siparişin adresinden çıkmadan önce alınır (02 §24.7, 05 §12.10). Onay bekleyen ödeme yer tutmaz, "ayrılan yer"e girmez ve arkasındakileri durdurmaz. Onaylanınca olağan sıraya girer; iki koşul sağlanınca yeri açılır. P2P'nin onay yolu değişmez.

**Sözleşme örneği:** `sidecar-ethereum/contracts/outflow-capacity/response.json`.

**Yük:** Ethereum'da yalnız son okumadan sonraki bloklar okunur. Kesinleşmiş blokla, sürekli aday varken ayda en çok ~3,4 M CU (hesap): bloklar ~1,6 M (günde 225 baş × 4 aralık × 60 CU × 30), nonce kuralının iki okuması ~1,7 M (günde 1.440 soru × 2 × 20 CU × 30; T198). Yöneticinin onayladığı nonce varsa soru başına 20 CU daha. **Servis yeniden başladıktan sonraki ilk okuma** pencerenin bütününü tarar, çünkü okunmuş bloklar bellektedir: 7.200 blok ÷ 10 = ~720 istek, ~43 bin CU (hesap). İmza anındaki denetim aynı belleği kullanır; hangisi önce gelirse yükü o öder. Bu okuma ödeme taramasının hız sınırlayıcısından geçmez, süresi ölçülmedi; backend'in 30 saniyelik okuma süresine sığmazsa o soru "yer yok" sayılır. Son blokla sorulsaydı her dakika yeni blok bulunur, ~3,5 M olurdu (hesap: 1.440 × 80 CU × 30). TRON'da her çağrı cüzdanın 24 saatlik gönderim listesini sayfa sayfa okur: çağrı başına 1–10 istek, sürekli aday varken günde en az 1.440 istek (hesap).

### 11.6 Ethereum Bakiye Mutabakatının Sıklığı ve Kota

**Kota:** Alchemy Free, ayda 30 M CU (belge, §3.7.1). Üç yük vardır: sabit yük, adres başına mutabakat ve ödenmiş sipariş başına gönderim.

**Sabit yük, aylık (koddaki çağrılar × belgedeki CU; çağrı sayısı T180'de sahte sağlayıcıyla sayıldı):**

| Çağrı | Mainnet |
|---|---|
| `finalized` başı, 30 sn'de bir | 1,73 M |
| Ödeme taraması: günde 225 kez, 10 blokluk 4 aralık, aralık başına **iki** sorgu | 3,24 M |
| Cüzdan bakiyesi 5 dk'da bir (iki cüzdan, turun başında bir blok okumasıyla), USDT anahtarları 10 dk'da bir | 0,97 M |
| Backend'in sıcak cüzdan izleyicisi, 15 dk'da bir (`POST /api/wallet/balances`) | 0,21 M |
| **Toplam** | **~6,1 M** |

Deneme yayını (Sepolia) aynı sağlayıcı hesabını kullanıyorsa onun yükü de aynı kotadan çıkar: birlikte ~12,3 M. Tavan ucuyla (§11.5; sürekli aday varken) ~15,6 M. Deneme yayını ayrı hesaptaysa tavan ucuyla ~9,5 M. T198'den önce tavan ucu ~1,6 M sayılmıştı (~13,9 M ve ~7,8 M); fark nonce kuralının okumalarıdır.

> **T180 sayımı (2026-12-28; taklitle, gerçek sağlayıcıya bağlanılmadı).** Servis varsayılan ayarlarla, sahte sağlayıcı ve hızlandırılmış saatle çalıştırıldı, giden istekler yönteme göre sayıldı (`sidecar-ethereum/src/rpcFixedLoad.test.ts`). Bir saatte: `eth_getBlockByNumber` 132, `eth_getLogs` 80, `eth_getBalance` 28, `eth_call` 32 istek, **8.832 CU** (o saate 10 baş ilerlemesi düştü, ortalama 9,4'tür). Bir günde 204.768 CU, ayda **6,14 M**. Servisin kendi sayacı aynı sayıyı verdi. Önceki hesap ~6,4 M idi: "Ağ ücreti okumaları 0,43 M" satırının kodda zamanlayıcısı yok (ücret yalnız gönderim sırasında okunur, sipariş başına yüke dahildir), buna karşılık sıcak cüzdan izleyicisi sayılmamıştı. **Sağlayıcının faturaladığı CU ölçülmedi** (Ö5).

**Adres başına yük (hesap; turdaki 72 CU T180'de sayıldı):** mutabakat turunda 72 CU (ETH 20 + USDT 26 + USDC 26) + günlük defter mutabakatında günde 72 CU. Saatlik mutabakatta adres başına ayda 54.000 CU, 6 saatlikte 10.800, günlükte 4.320.

**Ödenmiş sipariş başına gönderim yükü (koddan sayıldı, ölçülmedi):** sipariş üç gönderimdir (yakıt, toplama, satıcı ödemesi). Gönderim başına imza öncesi okumalar ve gönderme ~350 CU, kesinleşene kadar 30 saniyede bir makbuz okuması ~640 CU, backend'in dakikada bir durum sorusu ~320 CU (yakıtta yok). Toplam **~3.600 CU**; günde bir ödenmiş sipariş ayda ~0,11 M eder. Kesinleşme ~16 dakika ve tek deneme sayılmıştır.

**Kaç adres izlenir (hesap):** ödenmemiş sipariş adresi 30 gün, ödenmiş sipariş adresi ~7,7 gün izlenir. Yani adres ≈ 30 × günlük ödenmemiş + 7,7 × günlük ödenmiş. İki kanal birlikte sayılır. Ödemesi sırada bekleyen siparişin adresi bekleme kadar daha uzun izlenir.

**Üç yük birlikte (hesap; her 5 ödenmiş siparişe 1 ödenmemiş, yani günlük ödenmiş sipariş başına 13,7 adres).** Hücrede önce izlenen adres, sonra günlük ödenmiş sipariş yazar. "Alarm" kotanın %80'i, "dolu" %100'üdür:

| Mutabakat aralığı | Aynı hesap: alarm | Aynı hesap: dolu | Ayrı hesap: alarm | Ayrı hesap: dolu |
|---|---|---|---|---|
| 1 saat (T180'den önce) | 156 / 11 | 253 / 18 | 259 / 19 | 356 / 26 |
| 2 saat | 268 / 19 | 435 / 32 | 445 / 32 | 612 / 45 |
| 4 saat | 419 / 30 | 680 / 50 | 696 / 51 | 957 / 70 |
| **6 saat (seçilen)** | 516 / 38 | 837 / 61 | 857 / 63 | 1.178 / 86 |
| 12 saat | 671 / 49 | 1.089 / 79 | 1.115 / 81 | 1.533 / 112 |
| 24 saat | 790 / 58 | 1.282 / 94 | 1.312 / 96 | 1.804 / 132 |

"Aynı hesap" = deneme yayını canlıyla aynı sağlayıcı hesabını kullanır (sabit yük 14,4 M). "Ayrı hesap" = deneme yayını kendi hesabındadır (8,0 M). Tablo T180 sayımından önceki sabit yükle hesaplandı. T198'den sonra yük, ödeme sırasında sürekli aday varken 15,6 M ve 9,5 M'dir; o hâlde 6 saatlik satır aynı hesapta ~450 / 33 (alarm) ve ~770 / 56 (dolu), ayrı hesapta ~780 / 57 ve ~1.100 / 80 olur (hesap). Sırada aday yokken uç sorulmaz ve tablodaki sayılar geçerlidir. Tablo değiştirilmedi, çünkü kararı (6 saat, ücretsiz plan) değiştirmez; kota alarmı gerçek tüketime bakar.

> **02 §24.7'nin sayıları:** saatlik mutabakatta kota, **deneme yayını aynı hesabı kullanırken**, yalnız ödenmemiş siparişle günde ~10, yalnız ödenmişle günde ~30 siparişte dolar; deneme yayını ayrı hesaptaysa ~14 ve ~42 (hesap). v5.2'ye kadar yazan ~14 / ~54, T142'nin yük modelinden geliyordu ve deneme yayınını, tavan ucunu, günlük defter okumasını ve sipariş başına gönderimi saymıyordu. Sonuç aynıdır: saatlik sıklık ücretsiz planla açılışa yetmez.

**Karar (proje sahibi, 2026-12-27): ücretsiz planda kalınır, bakiye mutabakatı 6 saatte bir çalışır** (iki kanal birlikte, P2P dahil). Gelen ödemenin algılanması değişmez: onu 30 saniyelik baş okuması ve ödeme taraması yapar. Kota alarmı (%80, §11.7) gelince ücretli plan sahibe **o zaman** yeniden sorulur. **T180 ile yapıldı.** Değerlendirilen yollar:

| Yol | Maliyet | Sonucu |
|---|---|---|
| Saatlik kalır, kullandıkça öde planı (seçilmedi; kota alarmında yeniden sorulur) | 300 adreste ayda ~17 $, 1.500 adreste ~58 $, 3.000 adreste ~108 $ (hesap: 1 M CU = 0,525 $, T142 belgesi; gönderimler ve 1.000 adres üstündeki ek tarama dahil) | Sapma T180'den önceki gibi en geç ~1 saatte görülürdü |
| **Ücretsiz plan, mutabakat 6 saatte bir (seçilen)** | 0 $; kota ~835 adreste, günde ~61 ödenmiş siparişte dolar, alarm ~515 adreste, günde ~38 siparişte çalar | Kaçan ya da eksik okunan bir ödeme en geç ~6 saatte görülür. P2P işlemlerinde de böyledir (02 §24.1 istisna 7) |
| Deneme yayını ayrı sağlayıcı hesabında (seçilmedi; ek yol) | 0 $; kapasite saatlikte ~%40, 6 saatlikte ~%40 artar (yukarıdaki tablo) | Tek başına saatlik sıklığa yetmez. **Sağlayıcı koşulu denetlenmedi:** aynı kişinin ikinci ücretsiz hesap açmasına izin verilip verilmediği bilinmiyor |

Sıklık `ETHEREUM_RECONCILIATION_INTERVAL_MS` ile değişir; varsayılan **21.600.000**'dir (T180; önceden 3.600.000) ve dört yerde aynıdır: servisin `config/index.ts`'i, `docker-compose.yml`, `.env.example`, DEPLOY_RUNBOOK §B. `.env.example` değeri açıkça yazdığı için ondan kopyalanmış bir sunucu `.env`'i yeni varsayılanı ezer: kurulumda o dosyadaki değer de değiştirilir (DEPLOY_RUNBOOK §K.10).

**6 saate göre yeniden bakılan eşikler (T180 ile yapıldı):**

| Eşik | T180'den önce | 6 saatte |
|---|---|---|
| Bayatlama alarmı (`ethereum-reconciliation-stale`) | Son başarılı turun yaşı ÷ aralık > 2,5 (saatlikte 2,5 saat) | Orana bakar, kendiliğinden 15 saat olur; yanlış çalmaz |
| Atlanan tur (`finalized_stale`, `read_failed`) | Bir sonraki tur tam aralık sonradır | 6 saat beklenseydi tek atlama farkı ~12 saate çıkarırdı; bu yüzden atlanan tur 1 saat sonra yeniden denenir (öneriyle kaydedildi — ⚠). Okuma turun sonunda düşerse (`read_failed`) her saat adreslerin neredeyse hepsi yeniden okunur ve yük eski saatlik düzeye çıkar (837 adreste günde en çok ~1,45 M CU, hesap); bunu kota alarmı (§11.7), 15 saatte de bayatlama alarmı gösterir. `finalized_stale` atlaması CU harcamaz |
| Turun bıraktığı adres (geçmişi henüz okunmamış) | Bir sonraki tura kalır, o da 1 saat sonradır | 1 saat sonra bir **ara tur** yalnız bırakılan adresleri okur; hâlâ bırakılan varsa saatte bir yinelenir. Tam turun zamanı kaymaz, bayatlama ölçüsünü yalnız tam tur yazar. Aralık 1 saat ya da daha kısaysa ara tur yoktur |
| `ethereum-deposit-balance-mismatch`, `ethereum-deposit-native-eth` | Son 2 saatin artışına bakar | Yanlış çalmaz, ama sonraki turdan önce kendiliğinden kapanır; pencere aralıktan uzun yapılır (7 saat; öneriyle kaydedildi — ⚠) |
| Okuma hızı (`ETHEREUM_RECONCILIATION_CU_PER_SECOND` = 200) | Bir turun hızını sınırlar | Değişmez: sınır turun içindedir, sıklığa bağlı değildir. 837 adres ~5 dk (hesap) |
| Kota alarmı (§11.7) | — | Pencere 24 saat olduğu için turların toplandığı saat alarm doğurmaz |

**Servis yeniden başlarsa** bellekteki taban silinir, ama fark kaybolmaz: backend adresi başlangıç bloğuyla birlikte yeniden kaydeder (T158), taban o blokta **sıfırdır** ve adresin geçmişi baştan okunur. Yeniden başlamadan önce doğan fark (yerel ETH dahil) bu yüzden görülür, yalnız geçmiş okunana kadar bekler. İlk tur açılıştan 2 dakika sonradır; birkaç saatten eski adresin geçmişi o anda bitmemiştir, tur onu bırakır ve ara tur okur. Taklitle ölçüldü: 1 saatlik adreste ~2, 5 / 10 / 23 saatlik adreste ~62 dakika (`Reconciler.interim.test.ts`). Geçmişi 1 saatten uzun süren adres, okuma bittikten sonraki ara turda görülür. Fark son turdan hemen sonra doğduysa ve servis bir sonraki turdan hemen önce yeniden başladıysa toplam gecikme ~7 saattir (hesap). Başlangıç bloğu olmayan adreste (T158'den önce açılmış) ilk okuma yeni tabandır; yeniden başlamadan önceki farkı orada yalnız günlük defter mutabakatı görür (§11.8; yerel ETH'ye bakmaz).

**Yeniden başlatmada geçmiş okuması (T178; istek sayısı sahte zincirle sayıldı, CU hesap):** 10 blok başına 2 `eth_getLogs`; bedel en eski depozitindir, adres sayısı 1.000'e kadar değiştirmez (`PostCancelRearm.test.ts`). En eski iptal 30 günlükse ≈ 43.200 istek ≈ **2,6 M CU**, her Ethereum servisi yeniden başlatmasında; yalnız aktif adres varken (~8 gün) ≈ 0,7 M. T178'den önce iptal sonrası kısım ancak backend de yeniden başlatılınca okunuyordu. **Yukarıdaki kapasite tablosunda bu yük yoktur** ve tablonun ~0,5 M'lik payı tek bir yeniden başlatmayı bile karşılamaz.

**Aylık bütçeye kaç yeniden başlatma sığar (hesap; en eski iptal 30 günlük, yeniden başlatma başına ~2,7 M CU: geçmiş 2,6 M + ara tur en çok 0,06 M):**

| Aylık yük | %100'e kadar | %80'e (alarm) kadar |
|---|---|---|
| Yalnız sabit yük, ayrı hesap (7,8 M) | 8 | 6 |
| Yalnız sabit yük, aynı hesap (13,9 M) | 6 | 3 |
| Alarm sınırında (24 M; aynı hesapta 516 adres / günde 38 sipariş) | 2 | 0 |
| Tablonun "dolu" satırında (837 adres / 61 sipariş) | 0 | 0 |

İlk iki satır T198'den önceki yükledir. Ödeme sırasında sürekli aday varsa (9,5 M ve 15,6 M) ayrı hesapta 7 / 5, aynı hesapta 5 / 3 olur (hesap).

Sayılar aylık toplam içindir. Kota tahmini alarmı son 24 saati 30'la çarptığı için tek bir yeniden başlatmada da bir güne kadar çalar. İzlenen adres 1.000'i geçerse geçmiş istekleri, dolayısıyla bedel, ikiye katlanır. Kalıcı çözüm imlecin saklanmasıdır (backlog `EthereumRestartRereadsHistory`).

**Ara turun yükü (hesap):** yalnız okunabilen adres CU harcar (72 CU), geçmişi bitmemiş adres harcamaz; bu yüzden saatte bir yinelenmesi yük getirmez. Her yeniden başlatma, bırakılan adres başına bir kez 72 CU ekler: 837 adresin hepsi bırakılsa 0,06 M CU. Yeni açılan adres, geçmişi kısa olduğu için genellikle sonraki tarama adımında okunmuş olur; günde açılan ~73 adresin (61 ödenmiş sipariş) hepsi bir kez ek okunsa bile ayda 0,16 M eder. Sabit yük (~6,1 M) değişmez. Ara tur kapasite tablosunu da değiştirmez: yeniden başlatma başına kotanın en çok %0,2'sidir. Yeniden başlatmanın asıl bedeli ara tur değil, yukarıdaki geçmiş okumasıdır; kaç yeniden başlatmanın sığdığını o belirler.

Mutabakat yalnız alarm üretir, hiçbir ödemeyi durdurmaz ya da başlatmaz; bu yüzden seyrekleşmesi ödeme kararını değiştirmez, bir hatanın fark edilmesini geciktirir.

**1.000 adresin üstü:** ödeme taraması adresleri en çok 1.000'lik parçalara böler (§3.7.4). 1.001. adreste tarama yükü ikiye katlanır (+3,24 M CU / ay, hesap); yukarıdaki tabloda 1.000'in üstündeki değerler bu kadar iyimserdir.

### 11.7 Sağlayıcı Kotası Alarmı

| Ağ | Alarmlar | Pazar yeriyle |
|---|---|---|
| TRON | `tron-quota-projection`: son 1 saatin istek hızı × 24 saat, günlük bütçenin %80'ini 15 dakika aşarsa. `tron-quota-rejections`: ilk 429 | Değişmez; pazar yeri istekleri aynı sayaca girer |
| Ethereum | `ethereum-quota-projection`, `ethereum-quota-rejections` (T180; aşağıda) | Değişmez; pazar yeri istekleri aynı sayaca girer |

**Ethereum için (T180 ile yapıldı):**

- Sayaç `skinora_ethereum_rpc_compute_units_total{provider,method}`: gönderilen her çağrı, yöntemin belgedeki CU değeriyle toplanır (`sidecar-ethereum/src/rpc/computeUnits.ts`). Sayım istek gönderilmeden hemen önce yapılır; başarısız ve yeniden denenen çağrılar da sayılır.
- Ayar `ETHEREUM_RPC_MONTHLY_CU_BUDGET` (varsayılan 30.000.000). Aynı sağlayıcı hesabını iki ortam paylaşıyorsa her ortama kendi payı yazılır, çünkü sayaç yalnız kendi ortamını görür. Değer `skinora_ethereum_rpc_monthly_compute_unit_budget{provider}` olarak yayımlanır, yalnız birincil sağlayıcı için; yedeğin kullanımı sayılır ama alarma girmez.
- Alarm `ethereum-quota-projection` (para, uyarı): son **24 saatin** CU toplamı × 30, bütçenin %80'ini 1 saat aşarsa. Alarm gelince ücretli plan sahibe yeniden sorulur (proje sahibi kararı, 2026-12-27). Pencere 24 saattir; mutabakat 6 saatte bir çalışınca 1 saatlik pencere yanlış alarm verirdi (öneriyle kaydedildi — ⚠).
- Alarm `ethereum-quota-rejections` (para, kritik): birincil sağlayıcının ilk kota reddi. Sayaç `skinora_ethereum_rpc_quota_rejections_total{provider}`: HTTP 429 ya da gövdedeki kota hatası (JSON-RPC 429 / -32005 ya da "compute units", "rate limit" gibi metin). "Çok geniş blok aralığı" reddi kota sayılmaz. Gövde metinleri belgelerden alındı, gerçek redde görülmedi. Saniyelik hız sınırı da 429 döner; ikisi bu sayaçta ayrılmaz (runbook §J.2).
- **Doğrulama:** sayaç belgedeki değerlerle hesaplar, sağlayıcının faturasını görmez. Yayından sonra 7 günlük toplam, sağlayıcı panelindeki sayıyla karşılaştırılır (§11.10, Ö5).

S32 "Kapasite" sekmesi iki ağın yüzdesini bu sayaçlardan gösterir; okunamayan değer "Okunamadı" yazar. İki alarm da `ADMIN_MARKET_CAPACITY_ALERT` değil, bugünkü Grafana para alarmı yolunu kullanır: aynı olay iki kez bildirilmez.

**Kota dolarsa:** Ethereum'da yedek sağlayıcı devreye girer (§3.7.1); o da dolarsa ağ bugünkü kuralla donar. Pazar yeri ağı `BLOCKCHAIN_DEGRADATION` süresince yeni siparişe kapalıdır.

**TRON kotası (hesap; 100.000 istek / gün ücretsiz plan, §3.4'teki sıklıklar):**

| Yük | İstek |
|---|---|
| Ödenmemiş sipariş, ilk gün | 8.160 (1 saat × 3 sn'de bir × 2 + 24 saat × 30 sn'de bir × 2) |
| Ödenmemiş sipariş, 30 günün toplamı | ~12.700 |
| Ödenmiş sipariş, toplam | En çok ~3.900 (ödeme aşaması en çok 2.400 + 8 gün × 192) |
| Kesinleşmiş blok okuması | Günde 1.440 |
| Tavan ucu (§11.5) | Aday varken günde en az 1.440 |

Ödenmemiş siparişte 5 dakikalık kesinleşme payı ~200 istek daha ekler (hesap); aşağıdaki sonuçları değiştirmez. Günlük yük ≈ 12.700 × ödenmemiş + 3.900 × ödenmiş + ~2.900. Alarm sınırı 80.000 istektir: yalnız ödenmemiş siparişle günde ~6, yalnız ödenmişle günde ~20. P2P'nin yükü de aynı bütçeden çıkar. TRON bu yüzden kapasite büyütülmeden açılmaz.

**`marketplace.tron.order_cap` nasıl belirlenir:** tavanın saydığı yer başına günde en çok ~12.200 istek gider (hesap: 12.700 × 24 ÷ 25 saat). Tavan yalnız ödeme bekleyen ve ilk 24 saatindeki iptal edilmiş siparişi sayar (05 §12.10). Ödenmiş siparişin adresi günde yalnız 192 istek harcar; tavanda yer tutmaz, hesaba ayrı girer: `order_cap` ≤ (günlük bütçe × 0,8 − P2P'nin ölçülen günlük yükü − 2.900 − 192 × izlenen ödenmiş adres) ÷ 12.200. Örnek: bütçe 1.000.000, P2P yükü 60.000 ve günde 30 ödenmiş sipariş (~231 adres) ise ~56. Gerçek değer, plan alınınca ölçülen P2P yüküyle hesaplanır.

### 11.8 Günlük Defter Mutabakatının Yükü

98 adres sınırı kalktı (T180, 05 §12.10): backend iki ağda bütün izlenen adreslerin bakiyesini günde bir kez okur. Servis ucu (`POST /api/wallet/balances`) ve 10'luk parça değişmez.

| | Ethereum | TRON |
|---|---|---|
| Adres başına | 72 CU | Boş adreste 1, sweep edilmemiş ödemesi olan adreste en çok 3 istek |
| 1.000 adreste günlük kota | 72.000 CU (aylık 2,2 M; kotanın %7'si) | 1.000–3.000 istek (kotanın %1–3'ü) |
| 1.000 adreste süre | ~6 dk; tarama ve mutabakat aynı anda çalışırsa en çok ~28 dk | Ölçülmedi (§11.10, Ö6) |
| Kaynak | hesap (0,36 sn ve en kötü 1,65 sn / adres, §3.7.4) | hesap (koddan istek sayısı) |

- Bir parça okunamazsa tur içinde en çok 2 kez, 30 saniye arayla yeniden okunur (öneriyle kaydedildi — ⚠); yine okunamazsa o ağın turu düşer, sonuç bildirilmez, uyuşmazlık uydurulmaz. Yeniden okuma gerekir, çünkü adres çoğaldıkça bir parçanın düşme olasılığı artar.
- Tur uzadıkça zincir ile defter arasında gerçek hareket olabilir. Bu yüzden defter her parça için ayrı, bakiye cevabı gelir gelmez okunur. Tur bir saati geçerse uyarı alarmı verilir (`reconciliation-run-too-long`, para; süre iki ağın toplamıdır, tur sürerken de çalar; öneriyle kaydedildi — ⚠).

### 11.9 Pazar Yerinin Steam Fiyat İstemcisi

**Kodda (T188; ayarı kapalı).** P2P'nin fiyat istemcisi (`ISteamMarketPriceClient`) `STEAM_MARKET_PROVIDER` ile açılır; varsayılanı `logging`'dir, yani kapalıdır ve P2P'nin fiyat denetimi çalışmaz. Aynı kaydı pazar yeri için açmak P2P'yi de açardı (02 §24.2 buna izin vermez).

| Konu | Karar |
|---|---|
| Kayıt | Aynı sınıfın ikinci, **adlı** kaydı: `marketplace`. P2P'nin kaydı ve ayarı değişmez. Gerekçe: istek ve ayrıştırma kodu tek kalır, açma-kapama ayrılır |
| Açma | `marketplace.steam_price_enabled` (06 §9.7). Kapalıyken istek çıkmaz; pazar yeri kapalıyken de çıkmaz (05 §12.13). Her istekten önce yeniden okunur |
| Nereye yazılır | `MarketplaceProduct.SteamPrice…`; `ItemPriceCache`'e **yazılmaz ve ondan okunmaz** (05 §12.2) |
| Başlık | İstek `Accept-Language: en-US` taşır; tarayıcı adı eklenmez. Yalnız pazar yerinin kaydındadır, P2P'nin isteği değişmez. Başlıksız istek bu istemcide 429 alır (ölçüm aşağıda) |
| Uç, ayrıştırma | Uç ve öncelik (ortanca, yoksa en düşük) §7.2 ile aynı; para birimi USD, 1 USD = 1 USDT sayılır. **Biçim daha katıdır** (öneriyle kaydedildi — ⚠)**:** `success: true` şarttır ve fiyat `$1,234.56` biçiminde, 0'dan büyük olmalıdır. P2P'nin ayrıştırıcısı `12,50€` metnini 1250 okur; pazar yerinde bu, başarısız okumadır. Bozuk metin (yarım karakter) de başarısız okumadır |
| Tazelik | 24 saatten eski fiyat yenilenir. 48 saatten eski fiyat denetimde kullanılmaz ve satıcıya "Alınamadı" gösterilir (§7.3'teki süreler) |
| Sıra | Önce satıcının o an baktığı ürünler, sonra denetim bekleyen ilanlar, sonra en eski fiyat (en uzun süredir denenmemiş ürün). "O an" = son 5 dakika; `ISteamPriceRequests.Request` ile bildirilir (fiyat rehberi MK7 çağırır, satıcı başına 5 dakikada en çok 20 ürün; T190) ve yeni ürün işi hemen başlatır. Bakılan ürün listesi en çok 200'dür; doluyken yeni ürün olağan sırasını bekler (öneriyle kaydedildi — ⚠). **Bakan satıcının beklemesi:** birikme varken en çok 9 sn (aynı deneme; eski düzende 80 sn, ekran 15 sn bekler). Sınırları: dakikada 3'ten çok yeni ürüne bakılırsa sonrakiler yer açılmasını bekler; liste sunucu örneğinin belleğindedir |
| Hız | Üst sınır son 60 saniyede 10 istek; bunun **3'ü yalnız satıcının baktığı ürünlerindir, ötekiler en çok 7 kullanır**, kimse bakmıyorsa 3 hak boş kalır (öneriyle kaydedildi — ⚠). İş 10 saniyede bir uyanır ve pencerenin boş bıraktığı kadar gönderir. Bakılan ürünün isteği de sayıldığı için birikme o kadar yavaşlar: yarım saatlik sahte saat denemesinde dakikada 1,3 ürüne bakılırken toplam 6,6, bunun kimsenin bakmadığı ürünlere düşeni 5,4'tür (eski düzende 6,6); birikmenin isteksiz geçtiği en uzun süre 69 saniyedir (eski düzende 91). Veritabanından, isteğin damgasından sayılır; damga yazıldıktan sonra bir kez daha sayılır, sınır aşıldıysa damga geri alınıp istek gönderilmez: yeniden başlatma, ikinci örnek (**saatler eşitse**) ve aynı anda koşan iki tur sınırı aşmaz. Sayım uygulama saatine dayanır: saati 40 sn ileride bir ikinci örnekle 60 saniyede 14 istek ölçüldü; bugün tek örnek kuruludur. Uygulama saati geri alınırsa gelecekte kalan damgalar son 60 saniyede sayılır ve okuma o süre kadar durur (sınır aşılmaz). İki istemci de açılırsa ortak sınırlayıcı (20 / dk) ikisini birlikte sayar, P2P önce gider: pazar yeri yalnız boş yeri alır, beklemez |
| Engel (429) | Yalnız **pazar yerinin** fiyat okuması durur, P2P'ninki durmaz (öneriyle kaydedildi — ⚠): 5 dakika, üst üste engelde ikiye katlanarak en çok 60 dakika (öneriyle kaydedildi — ⚠). Steam daha uzun süre söylerse o geçerlidir, yine en çok 60 dakika. Engel bellekte durur; yeniden başlayan servis tek istekle yeniden öğrenir. **Ürün ilk 429'da sırasından düşmez:** gönderilen istek o dakikanın sayımında kalır, 2 dakika sonra gecikmeli iş ürünün eski sırasını geri verir (`SteamPriceTurns.Return`; yeniden başlatmada kaybolmaz). Satıcı bakıyorduysa engel bitince **ilk** o sorulur. **Aynı ürün, arada kendisi cevap almadan ikinci kez 429 alırsa** sırası geri verilmez: fiyatı gelmeyen ürün gibi 6 saat, satıcı bakıyorsa 1 saat kenarda bekler; öteki ürünlere gelen cevap bu sayımı silmez. **Her ikinci engelden sonra bir istek sınıfa bakılmadan en uzun süredir denenmemiş ürüne gider** (sırası yeni geri verilmiş ürünler en sona kalır; o istek de 429 alırsa sonraki yine böyle seçilir), sonra olağan sıra sürer. Böylece, **servis sık yeniden başlamadıkça**, hep 429 alan adlar, kaç tane olurlarsa olsunlar ve satıcı ne kadar sık bakarsa baksın, bütün fiyatları durduramaz (öneriyle kaydedildi — ⚠). Reddedilen adlar bellekte durur: sekiz ad 429 alırken servis sürekli yeniden başlarsa ötekiler hiç okunmayabilir (ölçüm: 6 ilanlı + 2 bakılan ad, 60 ya da 240 dakikada bir yeniden başlatma, 48 saatte öteki 100 üründen 0'ı okundu). Ölçüm (sahte saat, öteki 20 ürünün hepsi okunana kadar): denetim bekleyen ilanı olan 1, 2, 3, 6 ve 12 ad hep 429 alırken 18, 43, 93, 293 ve 712 dakika; satıcının 4 dakikada bir baktığı 1 ve 6 ad 429 alırken 18 ve 308 dakika. **Çok ad 429 alırken okuma yavaşlar:** ikinci engelden sonra istek, cevap gelene kadar hep en uzun süredir denenmemiş ürüne gider ve bakılan ürün atlanır; bakan satıcı saatlerce bekleyebilir (sağlam ürün için en uzun: 6 ilanlı ad 429 alırken 235 dakika, 12 ad 595 dakika; 1–2 adda en çok 15 dakika). Günlük hız yaklaşık 96 ürüne iner (iki engel, 15 dakika, bir ürün; ilanlı ve sürekli bakılan 6 adda görüldü): 200 ürünün en eskisi 50 saati buldu, 48 saati aşan fiyat kullanılmaz. Steam'in tek bir ada hep 429 verdiği görülmedi |
| Fiyat gelmeyen ürün | Eski fiyat ve tarihi değişmez. Ürün 6 saat, satıcı bakıyorsa 1 saat sonra yeniden denenir; bir turda üç başarısız okuma turu bitirir. Arada cevap gelmeden üç başarısız okumadan sonra bir dakika yalnız bakılan ürün sorulur: Steam kapalıyken her istek bir ürünü 6 saat geriye atar (öneriyle kaydedildi — ⚠) |
| Alınamazsa | İlan yayınlanır, fiyat gelince denetlenir (02 §24.2) |
| Yük | 1.000 ürün günde 1.000 istek ≈ dakikada 0,7 (hesap). Fiyatsız 1.000 ürünün ilk dolması yaklaşık 150 dakika (hesap, dakikada 6,6 ile). 10.000 ürünün günlük yenilenmesi (7 / dk) bu hıza sığmaz |

**Başlık ölçümü (2026-12-30, yönetici; geliştirme sunucusunun IP'si, istekler arası 3 saniye; deneme sunucusunda ölçülmedi):**

| İstek | Sonuç |
|---|---|
| .NET, başlıksız (o günkü istemci ve aynı ham istek) | 4/4 **429** |
| .NET, yalnız `Accept-Language: en-US` | 3/3 200 |
| .NET, yalnız `Accept-Encoding: gzip` | 3/3 200 |
| .NET, ikisi birlikte | 3/3 200 |
| curl: başlıksız · yalnız dil · yalnız tarayıcı adı | her biri 2/2 200 |
| curl: dil + tarayıcı adı | 2/2 **429** |

Başlıksız ve başlıklı istekler aynı ölçümde, sırası değiştirilerek gitti: neden hız değil, isteğin biçimidir. Değer ölçüm olmadan değiştirilmez, başka başlık eklenmez. Kabul edilen cevaplar katı biçime uyuyordu (`$143.01`); fiyatı olmayan üründe `{"success":true}` geldi.

| Sayı | Tür |
|---|---|
| Fiyat ucunun sınırı ~20 istek / dk | tahmin (topluluk bilgisi, §7.1) |
| Fiyat ucu ile envanter okumasının aynı IP sınırını paylaşıp paylaşmadığı | **bilinmiyor.** İkisi de `steamcommunity.com`'a aynı sunucudan gider. Paylaşıyorsa fiyat okuması P2P envanterini de geciktirebilir; bu yüzden Ö2 açılıştan önce ölçülür |
| 1.800 $ üstü eşyada fiyat yok | tahmin (§7.1); pazar yerinin üst sınırı 2.900 USDT olduğu için bu aralıktaki ilanlar fiyat denetimsiz yayınlanır |

### 11.10 Ölçülecekler

Görev numaraları 11'e pazar yeri fazı yazılınca verilir; "Hangi iş" sütunu o işin konusudur. Dış uca giden ölçümler sahip onayıyla ve sunucudan yapılır.

| # | Ne ölçülecek | Nasıl | Hangi iş | Neyi belirler |
|---|---|---|---|---|
| Ö1 | Sunucu IP'sinden anonim envanter okumasının dayandığı hız | Sunucuda, kendi hesabımızın envanteriyle 4, 6, 10 ve 14 istek / dk'da ikişer saat; ilk 429'un anı ve kalkma süresi yazılır. Araç T185'te yazıldı (`sidecar-steam/src/tools/measureInventoryRate.ts`, kullanımı DEPLOY_RUNBOOK §Q.7); ilk 429'da durur, daha yüksek hızlara geçmez. Çalıştırma T217'dedir. Ayrıca 1.000 eşyadan büyük envanterin sıklığı pazar yeri okumalarından sayılır | Kuyruk sınıfları; açılıştan önce | `steam_inventory_reads_per_minute`, onaya ayrılan yer, teslim taramasının bütçesi, `background_inventory_reads_per_hour`, 240 sn, 10 sayfa |
| Ö2 | Fiyat ucu ile envanter ucunun sınırı ortak mı | Biri engellenince öteki hemen denenir; iki yön ayrı koşulur. Araç T188'de yazıldı (`sidecar-steam/src/tools/measurePriceRate.ts`, DEPLOY_RUNBOOK §Q.9); çalıştırma T217'dedir | Fiyat istemcisi; açılıştan önce | Fiyat hızı (10 / dk) |
| Ö3 | Fiyat ucunun kendi sınırı | 5, 10 ve 20 istek / dk'da birer saat; ilk 429'da durur. Aynı araç | Fiyat istemcisi | Aynı |
| Ö4 | TronGrid listesinin kesinleşmiş bloğun gerisinde kalma süresi | Nile'da 50 transfer: kesinleşme anı ile listede görünme anı | İlerleme ucu; TRON açılmadan önce | TRON'un 60 sn payı |
| Ö5 | Alchemy'nin gerçek CU sayısı ve ödenmiş sipariş başına gönderim yükü (~3.600 CU koddan sayıldı) | 7 günlük sayaç, sağlayıcı paneliyle karşılaştırılır; sipariş başına yük aynı sayaçtan ayrılır | Ethereum kota sayacı | §11.6 tablosu |
| Ö6 | Defter mutabakatının süresi | Test ağında 200 ve 1.000 adresle tam tur | Mutabakatın bütün adresleri kapsaması | Tur süresi alarmı |
| Ö7 | Fazla sayıda adreste ilerleme ucunun doğruluğu | Sahte zincir testi: geciken, bölünen ve reddedilen bildirim; ayrıca servis yeniden başlatılarak. **Ethereum'da yapıldı (T198):** `sidecar-ethereum/src/monitor/MonitorProgress.test.ts`; 60 rastgele öyküde her adım, zinciri ve backend'in kabul ettiklerini bilen bir denetçiyle karşılaştırılır. TRON T221'de | İlerleme ucu; açılıştan önce | §11.4'teki söz |
| Ö8 | TRON kesinleşme payı (5 dk) | Ana ağda 100 bloğun kesinleşme süresi | TRON açılmadan önce | `marketplace.tron.payment_grace_minutes` |
| Ö9 | İkinci okuma hesabı: aynı IP'deki iki hesabın sınırı ayrı mı sayılıyor, sunucu IP'sinde durum ne; satıcının envanteri bu yolla eksiksiz okunuyor mu; hesabın kendi envanteri, takas bağlantısı kayıtlı olmayan satıcı ve gizli envanter ne cevap veriyor | Sunucudan, kendi hesaplarımızla: iki hesap aynı anda okur, biri 429 alınca öteki ve girişsiz yol hemen denenir; sonra üç özel hâl tek tek okunur. **Gerçek okumada bakılacaklar:** gizli ve boş envanterde hesaba ne dönüyor (`null`, 0 eşya, gövdeli 401 / 403); gövdeli 401 / 403 gelirse servis bunu oturum düşmesi sayar ve tek satıcı hesabın oturumunu kapattırabilir (okuma yine girişsiz yapılır). **İki sayfalı (1.000'den çok eşyalı) envanter** de okunur: Steam sayfa sınırındaki eşyayı iki kez gönderiyorsa o satıcının okuması hep "okunamadı" olur. **Ölçüldü (2026-12-28, ev IP'si, tarayıcı girişi):** 23 eşyalı envanterde girişli ve girişsiz liste aynı; hesabın kendi boş envanteri 200 ve 0 eşya; bir envanterde Steam iki yolda da 269 bildirip 267 gönderdi (kural §11.2 "Eksik olabilen liste"; ne sıklıkta görüldüğü ölçülmedi, canlıda `read_not_complete` sayacından okunur). **Gerçek giriş süresi ölçülecek** (DEPLOY_RUNBOOK §Q.8): 30 sn'yi aşarsa hesap hiç açılmaz; 14–30 sn sürerse okuma yenilemeyi bekleyemez (backlog `SlowLoginHidesRejectedCookie`) | İkinci okuma hesabı; açılıştan önce | §11.2 kuyruk tablosu, hangi okumanın girişsiz yolda kalacağı |

### 11.11 İzlenebilirlik

| Kaynak | Konu | Yer |
|---|---|---|
| 02 §24.7 öncelik, arka plan, "yoğun" cevabı; 02 §24.1 istisna 12 | Kuyruk sınıfları, sınır, işleme ayrılan yer | §11.2 |
| 02 §24.4 "Steam cevap vermedi" | Engelin iki uçta ayrılması | §11.3 |
| 02 §24.4 "okuyup işlediği son blok", 05 §12.7 | İlerleme sözleşmesi | §11.4 |
| 02 §24.7 pay ve tavan, onay bekleyen kayıt | Tavan ucu | §11.5 |
| 02 §24.7 "bakiye mutabakatı 6 saatte bir", ücretsiz plan; 02 §24.1 istisna 7 | Sıklık ve kota | §11.6 |
| 02 §24.7 "kota izlenir, alarm gider" | Kota alarmı, TRON tavanı | §11.7 |
| 02 §24.7 defter mutabakatı | Bütün adresler | §11.8 |
| 02 §24.2 fiyat kaynağı | Ayrı istemci | §11.9 |

---

*Skinora — Integration Specifications v3.27*
