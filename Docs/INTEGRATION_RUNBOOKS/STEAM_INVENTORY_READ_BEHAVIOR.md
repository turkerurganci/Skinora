# Steam Envanter Okuma — Canlı Davranış Ölçümü — T122

Gerçek Steam'e karşı yapılmış **salt-okunur** ölçümün kaydı. Referans: 02 §9.2, 08 §2.3, 08 §2.6, 08 §2.7. **T172g (2026-12-08): takas koruması, teklif listesi okuması ve sertifikanın kalıcılığı §9'da. T172q (2026-12-18): sunucu IP'sinde 429 ve `Accept-Language` §10'da.**

> **Bu runbook neden var:** T122'nin plandaki hâli iki gerçek Steam hesabı arasında bir trade yapılmasını
> şart koşuyordu (11 §P2.5). Proje sahibi bu ölçümü yapamayacağını bildirdi (2026-08-13). Ölçümün
> **trade gerektirmeyen kısmı** ayrıştırıldı ve canlı Steam'e karşı yapıldı; trade gerektiren kalan üç
> bilinmeyen §7'de izole edildi. `sidecar-fake` bu davranışların hiçbirini kanıtlayamaz — ne yazarsak onu
> döner. Buradaki her satır **gerçek `steamcommunity.com` yanıtından** çıkarılmıştır.

**Ölçüm künyesi**

| | |
|---|---|
| Tarih | 2026-08-13 (UTC 17:06–17:35) |
| Uç | `GET https://steamcommunity.com/inventory/{steamId64}/730/2?l=english&count={n}` (anonim, auth yok) |
| Yardımcı uç | `GET https://steamcommunity.com/profiles/{steamId64}?xml=1` (statü semantiğini ayırmak için) |
| Çıkış noktası | Proje sahibinin residential IP'si, TR (`steamCountry=TR`) |
| Toplam istek | ~45 (rate limit gözlemi §3'te — kasıtlı olarak erken durduruldu) |
| Örneklem | 6 elle seçilmiş + 20 rastgele SteamID64 + 5 `csgotraders` grup üyesi |

---

## §1 Statü Kümesi — Gerçekte Dönen Yanıtlar

Anonim envanter ucu ölçümde **dört** statü döndürdü. Başarısızlık gövdelerinin **hepsi** literal `null` (gzip'li 4 byte, `Content-Type: application/json`).

| Statü | Gövde | Anlamı (ölçülen) |
|---|---|---|
| `200` | `{assets, descriptions, asset_properties, more_items*, last_assetid*, total_inventory_count, success, rwgrsn}` | Envanter okundu |

<sup>\* `more_items` ve `last_assetid` **koşulludur** — yalnız devam eden bir sayfa varken gelirler; son sayfada anahtar olarak hiç bulunmazlar (§4.2, B9).</sup>
| `401` | `null` | **Private değil** — hesabın bu uygulama için **hiç envanteri yok** (2026-10-02 ölçümü, §2) |
| `403` | `null` | Envanter gizli (**private**) |
| `429` | `null` | Rate limit, §3 |

Ham 403 yanıtının başlıkları:

```
HTTP/1.1 403 Forbidden
Server: nginx
Content-Type: application/json; charset=utf-8
Cache-Control: no-cache
Content-Length: 24            # gzip; decode edilince: null
```

> **08 §2.3 etkisi:** doküman envanter okumasını "üç durumdan biri" (Public/Private/Unavailable) olarak
> tanımlıyor ve bu **doğru bir soyutlama**; ama alttaki wire protokolünde dört statü var ve bunların
> ikisi (`401`, `429`) dokümanda hiç anılmıyor. §2 bu boşluğun kullanıcıya dönen bir sonucu olduğunu gösteriyor.

---

## §2 `401` ≠ `403` — ve Bu Ayrım Bugün Kayboluyor

### Ölçüm

`?xml=1` profil ucuyla çapraz kontrol edildi:

| SteamID64 | Envanter | `privacyState` | Profil mesajı |
|---|---|---|---|
| `76561197960287930` | **403** | `friendsonly` | — |
| `76561198311457678` | **403** | `public` | — (profil açık, **envanter** gizli) |
| `76561198347608388` | **401** | — | *"This user has not yet set up their Steam Community profile."* |
| `76561199494563496` | **401** | — | *"This user has not yet set up their Steam Community profile."* |
| `76561199601092865` | **401** | — | *"This user has not yet set up their Steam Community profile."* |
| `76561199593523305` | **401** | `public` | — (profil **açık**, yine de 401) |

**Kanıtlanan:** `403` = envanter gizli. Kütüphanenin varsayımı doğru; hem `friendsonly` profil hem de
"profil açık ama envanter gizli" vakası 403 üretiyor.

**Kanıtlanan:** `401` **private değil.** Üç vakada Community profili hiç kurulmamış. Dördüncü vakada profil
açık — yani 401 tek bir sebebe indirgenemiyor (bu runbook onu tek sebebe bağlamıyor).

### Kaybolduğu yer — tam zincir

```
Steam 401
  └─> steamcommunity kütüphanesi (ölçüm günündeki okuyucu; T224'te kaldırıldı): yalnız `HTTP error 403 && body === null` özel-kasa
      (node_modules/steamcommunity/components/users.js:599-606) → 401 generic Error'a düşer
      └─> sidecar InventoryService: message !== 'This profile is private.'  → UNAVAILABLE
          (sidecar-steam/src/trade/InventoryService.ts:165)
          └─> sidecar route: UNAVAILABLE → HTTP 503
              (sidecar-steam/src/api/routes.ts:134)
              └─> backend HttpSteamSidecarInventoryClient: !IsSuccessStatusCode → Unavailable
                  (…/Steam/Application/Inventory/HttpSteamSidecarInventoryClient.cs:76-81)
                  └─> T121 create ucu: Unavailable → 503 STEAM_UNAVAILABLE  ← "tekrar deneyin"
```

**Sonuç:** Community profilini kurmamış bir satıcıya *"Steam şu an erişilemiyor, tekrar deneyin"* deniyor.
Bu durum **kalıcıdır** — kullanıcı profilini kurana kadar hiçbir tekrar denemede düzelmez. Kullanıcı
sonsuz bir retry döngüsüne yönlendiriliyor; doğru yönlendirme *"Steam Community profilinizi kurun"*.

> **Bu, T121'in öldürdüğü çöktürmenin sınıfça aynısı, bir katman yukarısı.** T121 "item yok"u
> "envanter okunamadı"dan ayırdı. Burada ayrılmayan şey **kalıcı ile geçici**: `Unavailable`'ın sözleşmesi
> "tekrar denenebilir" (07 §6.1, 503) ama içine kalıcı bir durum akıyor.
> Fail-safe yönü doğru (asla "item yok" kanıtı üretmiyor) — kırık olan **kullanıcıya verilen talimat**.

**Kapsam:** platformda SteamID OpenID login'den geldiği için hesap her zaman *vardır*; kırılan senaryo
"hesabı olmayan kullanıcı" değil, **Community profilini hiç kurmamış kullanıcı** — yeni Steam
hesaplarında yaygın bir durum.

**Sahiplik:** bu görev kod teslim etmez (11 §P2.5 *"spike, kod teslimi yok"*). Kayıt:
`DEFERRED_BACKLOG` → `P2P-InventoryUnauthorizedMapping`.

### 2026-10-02 ölçümü — 401'in sebebi: uygulama envanteri yok

Aynı altı hesap + üç hesap daha, anonim, istekler arası 8–20 sn (Community ucu 8 sn arayla 15 istekten sonra 429 verdi; o hesap 4 dk sonra yeniden ölçüldü):

| SteamID64 | `730/2` (CS2) | `753/6` (Steam) | Diğer uygulama | Profil (`?xml=1`) |
|---|---|---|---|---|
| `76561197960287930` | 403 | 403 | — | `friendsonly` |
| `76561198311457678` | 403 | 403 | `440/2` (TF2) **403** · `570/2` (Dota 2) **401** | `public` |
| `76561198347608388` | 401 | 403 | — | *"has not yet set up their Steam Community profile"* |
| `76561199494563496` | 401 | 403 | — | (aynı) |
| `76561199601092865` | 401 | 403 | — | (aynı) |
| `76561199593523305` | 401 | 403 | — | `public` |
| `76561199053273410` | **200**, `total_inventory_count: 0` | 200, `0` | `440/2` **401** | — |
| `76561198652999063` | 200, `1` | — | `440/2` **401** | — |

**Kanıtlanan:** 401 = hesabın **o uygulama için envanteri hiç yok**, ve bu kontrol gizlilikten **önce** gelir — envanteri gizli olan hesap, envanteri bulunan bir oyunda (TF2) 403, hiç bulunmayan bir oyunda (Dota 2) 401 döndürdü. Boş ama var olan bir envanter 401 değil, 200 + `total_inventory_count: 0` döner. Yukarıdaki dört 401 vakası da böyle açıklanıyor: profili kurulmamış üç hesabın `753/6`'sı 403 (kurulmamış profil gizlidir) ama CS2 envanterleri hiç yok; dördüncü vakada profil açık ama envanteri gizli (`753/6` 403) ve CS2 envanteri yok. 2026-08-29 prova hesabı (`730/2` 401, `753/6` 200) da aynı kurala uyuyor.

**Düzeltilen kayıt:** backlog satırındaki *"ikisi de 401 → gizlilik"* ayırt etme kuralı yanlıştı — profili kurulmamış hesaplar 401/403 veriyor, gizli hesaplar 403/403; iki 401'e hiç rastlanmadı. İkinci bir Steam çağrısına (`753/6`) gerek yok: 401'in kendisi cevaptır.

**Uygulanan (proje sahibi kararı 2026-10-02 — yalnız mesaj):** fetcher ilk sayfadaki 401 + `null`'ı ayrı bir dizgeyle fırlatır, sidecar `NO_INVENTORY` (HTTP 404) döner, backend `SteamSidecarStatus.InventoryNotFound`'a çevirir; satıcıya bakan üç uç 422 `INVENTORY_NOT_FOUND` gösterir (07 §6.1, §7.2, §7.6a). Teslimat kanıtı, mutabakat ve başlangıç sayımı için okuma `Unavailable` olarak kalır — 401'den sıfır sayım türetilmez. Yukarıdaki *"Kaybolduğu yer"* zinciri bu nedenle artık satıcı mesajında kopmuyor.

---

## §3 Rate Limit — 08 §2.6'nın Tahmini İlk Kez Ölçüldü

08 §2.6 IP başına **10–20 istek/dk** *tahmin* ediyor; T120 muhafazakâr uç olarak 10/dk'yı varsayılan yaptı
(`STEAM_COMMUNITY_REQUESTS_PER_MINUTE`). Ölçülen:

| Gözlem | Veri |
|---|---|
| 429 başlangıcı | ~90 sn içinde ~18 istek (6 sn aralık = **10/dk** sürdürülebilir hız) |
| Kısmi toparlanma | ~40 sn sonra normal yanıtlar geri geldi (17:19:09) |
| **Burst sonrası kalıcılık** | **15 sn aralıkta (4/dk) bile 429 sürdü** — 5 istekte 3× 429 |

**Çıkarım:** limitleyicinin penceresi **bir dakikadan uzun**. Yalnız dakikalık hıza bakan bir limiter
(bugünkü `RateLimitedQueue`, 10/60sn) uzun pencereli bir bütçeyi tüketip 429'a girebilir; dakikalık hız
"uyumlu" görünürken.

> **T120'nin 10/dk seçimi güvenli tarafta ama "bol" değil — sınırın hemen altında.** Bu ölçüm 10/dk'yı
> *çürütmüyor*, "10 rahat bir değer" okumasını çürütüyor. Üstelik ölçüm **residential TR IP'sinden**
> yapıldı; üretim datacenter IP'sinden çıkacak ve Steam datacenter aralıklarına tipik olarak **daha sert**
> davranır — yani gerçek üretim marjı buradan dar olabilir, geniş olamaz.

**429 yanıtı gövde taşımıyor** (`null`) ve `Retry-After` başlığı **gözlenmedi** — yani bekleme süresi
yanıttan okunamıyor, geri çekilme (backoff) tahmini olmak zorunda.

**Ölçümün kendi sınırı:** kesin eşik (pencere uzunluğu, bütçe) ölçülmedi. Ölçmek Steam'e kasıtlı ve
sürekli aşırı yük bindirmeyi gerektirirdi; proje sahibinin IP'si üzerinden bu yapılmadı. Kesin
karakterizasyon istenirse ayrı bir çıkış IP'sinden yapılmalıdır.

---

## §4 `200` Yanıtının Şekli

`total_inventory_count: 220` olan gerçek bir envanterden (`count=200`):

```jsonc
{
  "assets": [                      // 199 kayıt — İNCE, yalnız kimlik
    { "appid": 730, "contextid": "2", "assetid": "47366849065",
      "classid": "7993036716", "instanceid": "519977179", "amount": "1" }
  ],
  "descriptions": [ /* 159 kayıt — (classid,instanceid) başına BİR tane */ ],
  "asset_properties": [ /* 91 kayıt — asset başına, §5 */ ],
  "more_items": 1,                 // sayfalama devam ediyor
  "last_assetid": "44319851424",   // sonraki sayfanın start_assetid'i
  "total_inventory_count": 220,    // sayfadan bağımsız GERÇEK toplam
  "success": 1,
  "rwgrsn": -2
}
```

`descriptions[]` alanları: `appid, classid, instanceid, currency, background_color, icon_url, descriptions,
tradable, actions, name, name_color, type, market_name, market_hash_name, market_actions, commodity,
market_tradable_restriction, market_marketable_restriction, marketable, tags, sealed,
market_bucket_group_name, market_bucket_group_id, sealed_type, market_name_inside_group, market_bucket_id`

### §4.1 `(classid, instanceid)` bir item'ı **tanımlamaz**

199 asset → **159 ayrık** `(classid, instanceid)`. 19 sınıfın birden fazla kopyası var; en kalabalığı **9 asset**.

> **02 §9.2'nin sayım tabanlı kanıt kararı bununla doğrulanmıştır.** "Beklenen item sayısı referans anlık
> görüntüye göre arttı" ifadesi zorunlu: sınıf başına *varlık* kontrolü yapan bir tasarım, alıcının o
> skin'den zaten bir kopyası varken teslimatı hiç göremezdi.

### §4.2 Sayfalama

`count=200` → 199 asset döndü, `more_items: 1`, `last_assetid` dolu. 08 §2.3'ün `start_assetid`/`more_items`
döngüsü gerçek; ölçüm günü bu döngüyü `steamcommunity` kütüphanesi yürütüyordu, bugün `HttpInventoryFetcher` yürütür (paket T224'te kaldırıldı).
`total_inventory_count` sayfadan bağımsız gerçek toplamı veriyor — **eksik sayfalanmış bir okumanın tespiti
için kullanılabilir**; T125'ten beri kullanılıyor.

**Son sayfada `more_items` ve `last_assetid` alanları hiç gelmiyor** (T122-B capture'ı, tek item'lık envanter:
üst seviye anahtarlar yalnız `assets, descriptions, asset_properties, total_inventory_count, success, rwgrsn`).
Yani "devam yok" sinyali `more_items: 0` **değil**, alanın **yokluğu**dur. `more_items`'ı her yanıtta var
sayan bir tüketici `undefined` okur; JS'te bu doğru dallanır (`if (more_items)`), ama alanın varlığını
şart koşan bir şema doğrulaması son sayfayı geçersiz sayar.

---

## §5 `asset_properties` — 02 §9.2'yi Değiştiren Keşif

Anonim yanıt, **asset başına** şu alanları taşıyor:

```jsonc
{ "appid": 730, "contextid": "2", "assetid": "45172914261",
  "asset_properties": [
    { "propertyid": 1, "int_value": "744",                  "name": "Pattern Template" },
    { "propertyid": 2, "float_value": "0.0608838982880115509", "name": "Wear Rating" },
    { "propertyid": 6, "string_value": "B0A0654…3FF0",      "name": "Item Certificate" }
  ] }
```

Gözlenen property tipleri: **Pattern Template · Wear Rating · Item Certificate · Name Tag · Charm Template**.
199 asset'in 91'inde mevcut (silahlarda var, madalya/rozet gibi kolektiblelerde yok).

**Etki — 02 §9.2 son maddesi artık teknik olarak yanlış.** Doküman şunu diyordu:

> *"Aynı sınıftan iki item arasındaki aşınma/desen farkı otomatik doğrulamanın kapsamı dışındadır — bu
> ayrım `WRONG_ITEM` dispute'una tabidir."*

Aşınma (`Wear Rating`, float) ve desen (`Pattern Template`) **anonim olarak, teslimat doğrulamasının zaten
yaptığı okumanın içinde** geliyor. Kapsam dışı olmalarının teknik gerekçesi ortadan kalktı.

**Bu runbook kuralı değiştirmiyor, gerekçesini düzeltiyor** (revizyon 02 §9.2'de yapıldı): ayrım artık
"veri yok" diye değil, **kanıt eşiği kararı** olarak kapsam dışı — hangi float farkının "yanlış item"
sayılacağı bir ürün kararıdır ve T125/T130'un konusudur.

> **`Item Certificate`** asset başına benzersiz görünen bir string. Trade'i hayatta kalıyorsa `assetid`
> değişse bile item'ı takip etmenin doğru anahtarı olabilir — bu, kanıt motorunun temelini değiştirir.
> **Ölçülemedi** (§7); anlamı ve kalıcılığı doğrulanmadan hiçbir tasarım buna dayandırılmamalıdır.
> **T172g güncellemesi (2026-12-08): ölçüldü** — sertifika takasta kalıcı bir iz verir (§9.4); eşya artık bu izle tanınır.

---

## §6 Anonim Görünümün Sınırı — Cooldown Tarihi Okunamıyor

Ölçülen envanterlerde `owner_descriptions` ve `cache_expiration` alanları **yok** (`undefined`). Bunlar
Steam'in yalnız **sahibinin kendi oturumuna** döndürdüğü alanlar; "Tradable After &lt;tarih&gt;" bilgisi
buradan gelir.

Platform envanteri **anonim** okuyor (sidecar'ın Steam hesabı kimlik bilgisi taşımaması T115/T133 kararı).
Dolayısıyla:

- Bir item'ın **7 günlük Trade Protection kilidinin bitiş tarihi anonim görünümde okunamıyor.**
- `tradable` alanı `descriptions[]` üzerinde, yani **sınıf seviyesinde** — aynı skin'in biri kilitli biri
  serbest iki kopyası tek kayıtla temsil ediliyor. Asset başına kilit durumu bu yapıda ifade edilemiyor
  (Steam'in kilitli kopyayı ayrı bir `instanceid`'ye ayırıp ayırmadığı **ölçülemedi** — §7).
- Gözlenen tüm `market_tradable_restriction` değerleri `7` — 7 gün kuralı sınıf seviyesinde sabit olarak
  görünüyor, asset başına geri sayım olarak değil.

Bulunan 14 adet `tradable: 0` item'ın hepsi **doğası gereği** trade edilemez (madalya, rozet, müzik kiti) —
hiçbiri cooldown vakası değil. Cooldown'lu bir silahın anonim görünümde nasıl işaretlendiği, yeterli sayıda
public envanter örneklenemediği için **ölçülemedi** (§3 rate limit).

### §6.1 TUZAK — `market_tradable_restriction: 7` bir kilit göstergesi **değildir**

Proje sahibinin kendi hesabından alınan capture (T122-B, 2026-08-13) bunu kesinleştirdi: **`tradable: 1`**
olan, yani **şu anda serbestçe trade edilebilen** bir item'da da `market_tradable_restriction: 7` geliyor.

```jsonc
{ "name": "Tec-9 | Groundwater", "tradable": 1, "marketable": 1,
  "market_tradable_restriction": 7, "market_marketable_restriction": 7 }
```

Alan, item'ın **o anki kilit durumunu** değil, sınıfının **politikasını** taşıyor: *"bu sınıftan bir item
market/trade yoluyla edinildiğinde 7 gün kısıtlanır."* Kilitli ve serbest item'da **aynı değeri** alır.

> **Neden tuzak:** `market_tradable_restriction`'ı "bu item 7 gün kilitli" diye okuyan bir tüketici, serbest
> her item'ı kilitli sanır. Kilidin tek göstergesi `tradable` alanıdır — o da §6'da anlatıldığı gibi **sınıf
> düzeyindedir** ve anonim görünümde bitiş tarihi taşımaz. T125 bu alanı kanıt olarak kullanmamalıdır.

### §6.2 T122-B — sahip oturumu capture'ı (kısmi sonuç)

Proje sahibi kendi hesabından tek item'lık envanterinin JSON'unu verdi. Sonuç:

| Alan | Sahip capture'ında |
|---|---|
| `owner_descriptions` | **YOK** |
| `owner_actions` | **YOK** |
| `cache_expiration` | **YOK** |
| Alan kümesi | Anonim görünümle **birebir aynı** — fazladan ya da eksik tek alan yok |

> **Doğrulamada teyit edildi (2026-08-13):** capture ([`data/T122_owner_capture.json`](data/T122_owner_capture.json))
> ile validator'ın anonim ölçümü programatik olarak karşılaştırıldı — aynı sınıftaki (silah) bir
> `descriptions[]` kaydında **her iki tarafta da 26 alan, sıfır fark**. `owner_descriptions`,
> `owner_actions`, `cache_expiration` **hiçbirinde** yok. Capture aynı zamanda B9'un ikinci bağımsız
> kanıtıdır: tek item'lık envanterde de (`total_inventory_count: 1`) `more_items` ve `last_assetid`
> anahtarları gelmiyor.

**B7 kapanmadı.** Capture'daki tek item `tradable: 1`, yani **kilitli değil**; dolayısıyla iki açıklama
ayırt edilemiyor: (a) sahip-özel alanlar yalnız bir kilit/hold varken üretiliyor, (b) yanıt zaten anonim
şekil (oturum çerezleri bu uçta etkili değil). Tek bir kilitsiz capture bu ikisini ayıramaz.

> **Doğru deney sahip görünümü değil, anonim görünümdür.** Platform envanterleri anonim okuduğu için asıl
> soru *"kilitli bir item ANONİM görünümde nasıl görünür"*dur — sahip görünümü öğrenilse bile platformun
> **göremediği** bir şeyi anlatır. Deney tasarımı: hesapta kilitli bir item oluştur (market alımı veya oyun
> içi drop — ikisi de 7 gün trade kısıtı doğurur) → envanteri Public yap → **anonim** oku → buradaki
> kilitsiz baseline ile karşılaştır. Tek fark, kilidin platforma görünen imzasıdır.

**KARAR (proje sahibi, 2026-08-13): bu deney yapılmayacak.** B7 bu görevde **ölçülemedi** olarak kapanır ve
açık bir eylem maddesi değildir. Kilit imzası bilinmediği için T125'in kanıt değerlendirmesi item'ın **kilit
durumuna dayanamaz** — bu, T125'e kabul kriteri olarak yazıldı (11 §P3). Bilinmeyen, bir varsayıma
dönüşmeden önce tasarımdan **dışlandı**.

---

## §7 Ölçülemeyenler — ve Neden T125'i Bloklamıyorlar

Trade yapılmadan **hiçbir yolla** ölçülemeyen üç bilinmeyen:

| # | Bilinmeyen | Neden ölçülemez |
|---|---|---|
| B1 | Kabul → item'ın alıcı envanterinde görünmesi arasındaki gecikme | Gerçek bir trade'in kabul anı gerekiyor |
| B2 | `assetid`'nin trade'de gerçekten değişmesi | Aynı fiziksel item'ın iki sahipteki kaydını eşleştirmek gerekiyor |
| B3 | `Item Certificate`'in trade'i hayatta kalması + cooldown'un anonim işaretlenmesi | Aynı sebep. **T172g (2026-12-08): sertifikanın kalıcılığı ölçüldü ve kapandı (§9.4); B2 de aynı ölçümle doğrulandı. Cooldown işareti: §9.1 — korumadaki eşya anonim envanterde hiç görünmez.** |

**B2 için ikincil kaynak var (ölçüm değil):** repo'nun kendi tip tanımı — `new_assetid` *"the id the item now
carries in the recipient's inventory after the trade settled (the original assetid is stale once moved)"*
(`sidecar-steam/src/types/steam-tradeoffer-manager.d.ts:27-31`). Kütüphane seviyesinde belgelenmiş bir
sözleşme; varsayımdan güçlü, ölçümden zayıf.

### İzolasyon stratejisi (proje sahibi kararı, 2026-08-13)

Bu üçü **mantığı değil sabitleri** belirliyor. T125 aşağıdaki kurallara uyduğu sürece bilinmeyenlerden
bağımsız yazılabilir:

1. **`BUYER_CONFIRMED` tek başına yeterli yol olarak kalır.** Zaten öyle
   (`DeliveryEvidence.IsSufficientForDelivery`) — alıcının onayı kendi aleyhine olduğu için gecikme
   ölçümüne ihtiyaç duymaz.
2. **Envanter kanıtı tek başına para hareketi tetiklemez.** `SELLER_ASSET_GONE ∧ INVENTORY_DELTA`
   konjonksiyonu korunur; yanlış-teslimat imzası (`IsMisdeliverySignature`) **admin'e** gider, para
   hareketine değil — yani B1/B2 yanlışsa sonuç bir insana düşer, bir ödemeye değil.
3. **Gecikmeye duyarlı her sayı config'de kalır.** `delivery_timeout_minutes` bugün zaten
   `Unconfigured` (`SystemSettingSeed.All`, satır Id 6) — T122 bir varsayılan **dayatmıyor**, muhafazakâr
   yüksek bir değerle açılmasını ve ölçüm geldiğinde daraltılmasını öneriyor.
   *(Anahtar T122 sırasında `trade_offer_buyer_timeout_minutes` adındaydı; T123'te
   `delivery_timeout_minutes` olarak yeniden adlandırıldı — 06 §8. Ölçüm iddiası değişmedi.)*
4. **T124'ün "tüketmeyen kapı" kararı bu riski zaten karşılıyor:** teslimat timeout'u T127'ye kadar iptal
   uygulamıyor. Yani B1 yanlış tahmin edilse bile kimsenin işlemi haksız iptal edilmiyor.
5. **Kanıt motoru saf kalır** (T125 AC'si). Ölçüm sonradan geldiğinde **sabitler** değişir, mantık değişmez.

### Kapanış kapısı (ölçüm üretimden gelsin)

Manuel spike yerine: ilk **N** gerçek teslimatta alıcı+satıcı envanterinin ham yanıtı saklanır ve **insan
incelemesinden geçmeden** envanter kanıtına dayalı otomatik para bırakma açılmaz. Böylece B1–B3 üretimin
kendisinden ölçülür. Bu kapı `DEPLOY_RUNBOOK` launch checklist'ine bağlanmalıdır — sahiplik T125.

> **UYGULANDI (T125, 2026-08-14) — bir sapmayla.** Kapının kendisi kuruldu:
> `delivery.inventory_evidence_auto_release_enabled` (06 §8, seed default `false`), kanıt tablosu
> `DeliveryEvidenceCaptures` (06 §3.5a) ve açma prosedürü **DEPLOY_RUNBOOK §H**.
>
> **Sapma — "ham yanıt" saklanmıyor; kapsam bilinçli olarak daraltıldı.** Sidecar envanteri
> `steamcommunity` kütüphanesi üzerinden okur ve kütüphane sayfalama + `assets[] × descriptions[] ×
> asset_properties` birleştirmesini **kendi içinde** yapıp `CEconItem[]` döndürür (`components/users.js`).
> Kütüphanenin **public API'ı** ham gövdeyi vermez; erişilebilir en zengin katman `CEconItem`'dır ve
> `asset_properties` orada mevcuttur (`classes/CEconItem.js:89-91`).
> *(Bugün: okuyucu F2'den beri `HttpInventoryFetcher`; kütüphane T224'te bağımlılıklardan kaldırıldı.)*
>
> *(Düzeltme — T125 doğrulaması, 2026-08-14: bu satır önce "ham JSON hiçbir noktada dışarı verilmez"
> diyordu. Bu **fazla kesin**: `SteamCommunity.prototype.httpRequest` değiştirilebilir bir seam'dir ve ham
> sayfa gövdeleri oradan geçer — T125'in kendi contract testi `SteamInventoryReadContract.test.ts` tam o
> seam'i kullanıyor. Yani ham yakalama teknik olarak **mümkündü**; yapılmama sebebi imkânsızlık değil,
> aşağıdaki kapsam kararıdır. Bu ayrım önemli: "imkânsız" diye okuyan bir sonraki görev, var olmayan bir
> sınırı veri sanardı.)*
>
> **Kapsam kararı:** ham gövdeyi saklamak, kütüphanenin private bir metodunu sarmalamayı (sürüm
> yükseltmelerinde sessizce kırılabilir) ve iki tarafın **tüm** envanterini — işlemle ilgisiz üçüncü şahıs
> varlıkları dahil — DB'ye indirmeyi gerektirirdi (§8 kişisel veri). Kanıt kaydı bu yüzden işlemin **kendi
> item sınıfıyla** sınırlandı.
>
> **Onun yerine saklanan:** işlemin **kendi item sınıfı** için iki tarafın gözlemi — görünürlükler, baseline ↔
> gözlenen sayımlar, asset ID listeleri, **asset başına `asset_properties`** ve gecikme türetmek için zaman
> damgaları. B1 (`ObservedAt` − `PaymentReceivedAt`), B2 (`SellerItemAssetId` ↔ `NewAssetIds`) ve
> B3 (`Item Certificate` iki tarafta) **üçü de bu kayıttan cevaplanabilir**; kaybedilen tek şey işlemle
> ilgisiz asset'lerin gövdesidir, ki o zaten üçüncü şahıs verisidir (§8).
>
> **Ölçüm nasıl işlenir:** DEPLOY_RUNBOOK §H.3 adım 3 — inceleme sonucu bu bölüme (§7) geri yazılır ve
> B1–B3'ün "ölçülemez" satırları kapatılır veya revize edilir.

---

## §8 Ham Veri

**Neyin commit edildiği, neyin edilmediği:**

| Kaynak | Repo'da | Gerekçe |
|---|---|---|
| Proje sahibinin kendi tek-item capture'ı (T122-B) | ✓ [`data/T122_owner_capture.json`](data/T122_owner_capture.json) — ham gövde, olduğu gibi | Sahibin kendi hesabı, üçüncü şahıs verisi yok; yanıt SteamID64 taşımıyor. **B8** ve **B9**'un birincil kanıtı ve ikisi de T125 kabul kriteri oldu (11 §P3) → repo içinden tekrar üretilebilir olmalı. Commit kararı T122 doğrulamasında alındı (2026-08-13) |
| Üçüncü şahıs envanterlerinin ham gövdeleri (~45 istek) | ✗ | Başka kullanıcıların envanter içeriği = kişisel veri. §1–§6'da **türetilmiş bulgu** olarak özetlendi |
| Bağımsız doğrulama ölçümü (validator) | ✓ [`data/T122_validation_shape.json`](data/T122_validation_shape.json) | Yalnız **şekil** — SteamID / assetid / classid / item adı taşımaz |

> **Dikkat — §2 anonim değildir.** Yukarıdaki "kişisel veri" gerekçesi ham *envanter içeriği* içindir.
> §2'nin tablosu, statü semantiğinin kanıtı olarak **altı gerçek SteamID64'ü** profil ve envanter gizlilik
> durumlarıyla birlikte listeler. SteamID64 public bir tanımlayıcıdır ve bu repo private'tır, ama bu bölüm
> "anonimleştirilmiş özet" **değildir** — bulguyu doğrulamak isteyen okuyucunun aynı hesapları sorgulaması
> gerektiği için bilinçli olarak bırakılmıştır.

### Bağımsız doğrulama (validator, 2026-08-13)

Bu runbook'un ölçüme dayalı iddiaları, yapım turundan **bağımsız** bir oturumda, ayrı bir istemciden,
6 salt-okunur istekle yeniden üretildi. Sonuç: **B1, B2, B3, B5, B6, B7, B8, B9 birebir tuttu.**

| İddia | Yeniden üretilen kanıt |
|---|---|
| B1/B2 (§1, §2) | `403` + gövde literal `null` (4 byte) |
| B3 (§2) | `401` + `null`; `?xml=1` → *"has not yet set up their Steam Community profile"* |
| B2 ince ayrım (§2) | `privacyState=public` **olan** bir hesabın envanteri yine `403` |
| B3 ince ayrım (§2) | profili `public` olan bir hesapta yine `401` — 401 tek sebebe indirgenemiyor |
| B5 (§5) | `asset_properties` anonim; gözlenen adlar `Pattern Template · Wear Rating · Item Certificate · Name Tag · Charm Template` |
| B6 (§4.1) | 219 asset → **174 ayrık** `(classid,instanceid)`, en kalabalık sınıf **9 kopya** |
| B7 (§6) | `owner_descriptions` ve `cache_expiration` **yok** |
| B8 (§6.1) | Envanterdeki **tüm** `market_tradable_restriction` değerleri `7` — `tradable: 1` ve `tradable: 0` ayrımsız |
| B9 (§4.2) | Tam sayfa (`count=500`, 219/220 asset) yanıtında `more_items` ve `last_assetid` **anahtarları yok** |
| B4 (§3) | **Yeniden üretilmedi** — Steam'e kasıtlı aşırı yük gerektirirdi (§3'ün kendi gerekçesi) |

`data/T122_validation_shape.json` bu tablonun makine tarafından üretilmiş hâlidir. B6'nın sayıları
`total_inventory_count: 220` ile eşleştiği için ölçümün **aynı envanterden** geldiği değerlendirilmiştir —
yani B6 bağımsız bir örneklem değil, bağımsız bir **yeniden üretimdir**; şekil iddiaları (B5/B7/B8/B9)
örneklemden bağımsızdır.

### Tekrar üretmek için

```bash
# Tek bir public envanterin ham yanıtı
curl -s --compressed "https://steamcommunity.com/inventory/<STEAMID64>/730/2?l=english&count=200"

# Statü semantiğini ayırmak için profil ucu
curl -s --compressed "https://steamcommunity.com/profiles/<STEAMID64>?xml=1"
```

> **Tekrar ederken:** 4 istek/dk'yı aşma ve burst yapma (§3). Steam'in limiti dakikadan uzun pencereli;
> art arda birkaç dakikalık tarama IP'yi 429'a sokar.

---

## §9 Takas Koruması ve Teklif Listesi Okuması — 2026-12-08 ölçümleri (T172g)

Bu bölüm T122'nin yapamadığı şeyi kapatır: **gerçek bir takasın alıcıda nasıl göründüğü**. Ölçüm S18 işleminin ardından (Tec-9 | Groundwater, takas 2026-12-05 ~17:12Z) üç Steam hesabıyla yapıldı; ham gözlem dosyaları `delivery-verification-design/evidence/b32_*.md` (repo dışı, proje sahibinin klasörü). §1–§8 anonim envanter ucunu anlatır; **bu bölüm anonim ucun gördüğünü değiştirmez, ona bir sınır ekler.** Tüketen: 02 §9.2, §4.5.1; 08 §2.3.1, §2.4.1.

### §9.1 Takas koruması — bağlam 16, 7 gün

Steam'in Takas Koruması (Temmuz 2025; SSS "Trade Protected Items" v13): CS2 eşyası takasla gelince **hemen teslim edilir** (oyunda kullanılabilir) ama **7 gün** "korumalıdır" — tüketilemez, değiştirilemez, devredilemez; bu sürede takasın **her iki tarafı** takası geri alabilir (geri alan hesaba 30 gün takas/market yasağı gelir); 7 gün dolunca *"the trade can no longer be reversed"*. CS2 eşyaları trade hold/escrow'a tabi değildir (SSS). Korumadaki eşya, alıcının envanterinde ayrı bir **bağlam 16 — "Trade-protected Items"** altında durur (`owner_only 1`, `hide_context true`, `trade_permissions FULL`). Bağlam 2 ("Inventory") korumadayken boştur.

> **Sınır (SSS'ye dayanır, platform ölçmedi):** "bağlam 2'de = koruma bitti = geri alınamaz" varsayımı SSS metnine dayanır. Hesaba özgü geç bitiş ya da etiketi kalkmış ama geri alınabilir eşya ölçülmedi (02 §9.2 notu).

### §9.2 Açık envanterde görünmeme

Aynı gün, takas sonrası, **oturumsuz** (anonim) okuma: alıcı B için `inventory/<B>/730/2` → `total_inventory_count 0`; `inventory/<B>/730/16` → `{"success":1,"rwgrsn":-2}`. Eşyanın yeni sahibi A için de aynı (bağlam 2: 0, bağlam 16: boş). **Yani anonim envanter ucu korumadaki eşyayı hiçbir bağlamda göstermez** — §1–§7'deki "alıcıda sınıf sayısı arttı" kanıtı koruma süresince (7 gün) hiçbir zaman oluşmaz; S18'de yanlış teslim imzası ve `SETTLEMENT_AMBIGUOUS_DEPARTURE` böyle doğdu. Satıcının takas geçmişinde (oturumlu) satır yalnız profil bağlantıları taşır: "These items are trade protected until 12 December. You traded with …".

### §9.3 Eşyayı gösteren uç — teklif listesi (`partnerinventory`)

Korumadaki eşyayı gösteren tek uç, teklif ekranının "karşı tarafın envanteri" ucudur ve **oturum ister**:

```
GET https://steamcommunity.com/tradeoffer/new/partnerinventory/?sessionid=<sid>&partner=<SteamID64>&appid=730&contextid=<16|2>
```

| Gözlem | Sonuç |
|---|---|
| Belirteçsiz teklif sayfası (`tradeoffer/new/?partner=<SteamID32>`) | "Trade Offers can only be sent to friends. … is not on your Steam friends list." (arkadaş olmayan hesaba belirteç şart) |
| Belirteçli sayfa | Açıldı; `g_rgPartnerAppContextData['730']`: toplam `asset_count 1`, bağlam 2 = 0, bağlam 16 = 1 |
| `partnerinventory`, `contextid=16` | `200`, `rgInventory []`, `rgDescriptions []` (**eşya listelenmiyor**), ama `rgAssetProperties {"<assetid>": [propertyid 1: 666 (desen), 2: 0.138680 (aşınma, 6 haneye yuvarlı), 6: <Item Certificate hex>]}` |
| `contextid=2` | `200`, her şey boş |

Eşyanın kendisi (`rgInventory`) listelenmez; yalnız sayı (bağlam 16) ve `assetid`'ye bağlı özellikler döner. Eşya bu yüzden **sertifikadan** tanınır (§9.4). Teklif hiçbir aşamada gönderilmedi.

**Ek ölçüm 2026-12-09 (T172h; `delivery-verification-design/evidence/t172g_service_first_read_2026-12-09.md`, platform hesabı C, servisin kendi çerez seçimi ve HTTP istemcisi):** yukarıdaki okumalar tarayıcıda teklif sayfasından yapıldığı için istekler `Referer: https://steamcommunity.com/tradeoffer/new/?partner=<SteamID32>&token=<belirteç>` taşıyordu. Aynı istek **`Referer`'sız** → `401` `{"success":false,"error":"missing required parameter"}`; bu `Referer`'la → `200`, aynı `assetid` ve sertifika. **Oturumsuz** istek `Referer` olsun olmasın aynı `401`'i aldı — cevap iki nedeni ayırmaz. Servis bu yüzden her isteğe `Referer` koyar (08 §2.4.1).

### §9.4 Item Certificate kalıcıdır — iz

`propertyid 6` değeri (§5'te "ölçülemedi" denen alan): ilk bayt XOR anahtarı, son 4 bayt sağlama, arası `CEconItemPreviewDataBlock` protobuf'u. Aynı Tec-9'un üç sertifikası (Eylül A, 5 Aralık öncesi B, 8 Aralık A'nın korumalı bağlamı) çözüldü: **defindex 30, paintindex 2, paintwear bitleri `0x3e0e0211`, paintseed 666 üçünde de aynı**; `itemid` her takasta değişti (18514036356 → 53879295069 → 54796879915) ve her seferinde o anki `assetid`'ye eşitti; `inventory` alanı farklıydı. Aşınma sertifikada **tam float32 bitleriyle** vardır (`float_value` metni 6 haneye kısaltılmış olsa da). Çıkartma (12) ve anahtarlık (20) alanları bu eşyada yoktu; dolu hâli görülmedi. Kalıcı bir kimlik alanı (`original_id` benzeri) **yoktur** (Valve 2017'de kapattı; `IEconItems_730/GetPlayerItems` 410). Sonuç: §7'deki B3 kapandı — sertifika **iz** olarak kullanılır (08 §2.3.1); B2 (asset id rotasyonu) doğrulandı. Sağlama baytının formülü bulunamadı (kayıtlı üç örnekte topluluk adayı tutmadı); denetlenmez, yerine tam protobuf ayrışması + `itemid = assetid` denetimi kullanılır.

### §9.5 Takasla ilgisiz hesap da okuyabilir

C hesabı (yeni açılmış, ücretsiz, Steam Guard'sız, envanteri/cüzdanı boş, A ve B ile arkadaş değil, takasa hiç katılmadı) aynı korumadaki eşyanın `assetid`'sini ve sertifikasını **bire bir aynı** okudu (bağlam 16). Teklif **sayfası** C için Steam Guard istedi ve açılmadı; ama `partnerinventory` **ucu** istemedi, takas belirteci parametresi **olmadan** da okudu. Sonuç: platform hesabının 5 $ harcaması ya da Steam Guard'ı gerekmediği gözlendi (DEPLOY_RUNBOOK §Q.1); platform okumayı sayfayı yüklemeden doğrudan uca yapar — ama teklif sayfasının adresini `Referer` olarak gönderir (§9.3 ek ölçüm 2026-12-09: `Referer`'sız 401; bu C okuması tarayıcıdan, `Referer`'la yapılmıştı). **Geçersiz belirteç (ölçüm 2026-12-09, T172h doğrulama tur 2 S4-3; `delivery-verification-design/evidence/t172h_stale_token_read_2026-12-09.md`):** platform hesabı C, servisin kendi çerez seçimi ve HTTP istemcisiyle A'yı (bağlam 16) okudu; A'nın gerçek belirteci yerine aynı biçimde, eşleşmeyen 8 karakterlik bir belirteç hem `token=` sorgusunda hem `Referer`'da gönderildi → `200`, `success:true`, gerçek belirteçle aynı cevap (aynı assetid 54796879915, aynı özellikler ve sertifika). Uç belirtecin **değerini** denetlemiyor; bayat ya da yanlış belirteç 401 üretmez, dolayısıyla oturum kaybı sayılmaz (08 §2.4.1). **Doğrulanmadı:** belirtecin hiç gerekmediği (eşyalı, hiç ziyaret edilmemiş bir hesapla; servis belirteçsiz isteği zaten göndermez), alıcı envanterini gizliyken bu ucun ne döndürdüğü, başka ortak hesaplarda geçersiz belirtecin cevabı (yalnız C → A ölçüldü), Steam'in bu davranışı ileride değiştirmesi.

### §9.6 Hız sınırı — oturumlu okuma anonimden ayrı

Okuyan A oturumu, hedef B, `contextid=2`, teklif sayfası belirteçli açık. Rampa (ilk 429'da durur): 4/dk, 10/dk, 20/dk aşamalarında **52 istek hepsi 200**; 1 sn aralıkla (~46/dk) 28 × 200 sonra 81. istek **429**. Üç koşu: 28–30 hızlı istekten sonra 429; engel son 429'dan **30–60 sn** sonra kalktı (ilk koşuda ≤ ~4 dk); 30 sn'de bir yoklama engeli uzatmadı. 429 anında son 60 sn'de 35, 120 sn'de 50, 300 sn'de 72 istek vardı. **Aynı IP'den oturumsuz `inventory` okuması 200 alırken oturumlu okuma 429 aldı** → engel oturum/hesap ya da IP+oturum bazlıdır ve anonim Community kuyruğundan ayrı bir bütçe gerekir (08 §2.6). Eşiğin pencere mi toplam sayı mı olduğu ve sınırın hesap mı IP+oturum mu olduğu **ayırt edilmedi**; tek gün, tek ev IP'si; üretim (veri merkezi) IP'si daha sıkı olabilir.

### §9.7 Açık ölçümler (görev kapanışının koşulu)

11 §T172g kriter 10: S18 Tec-9'unun **12 Aralık 2026** korumasız geçişi — bağlam 16 → 2, sertifika alanlarının aynı kalması, assetid'nin aynı kalıp kalmadığı ve **geçiş anı** (Steam'in gün sınırına yuvarlama payı). Okuma ~15 dk arayla 12 Aralık 00:00Z – 13 Aralık 12:00Z önerilir; sonuç `PartnerInventoryObservations` (06 §3.5c) ya da elle kayıtla bu dosyaya §9.8 olarak işlenir. Sonuç beklenenle uyuşmazsa görev kapanmaz. **Ölçüldü (2026-12-12, kriter 10 kapandı):** geçiş 17:52:01Z ile 18:07:05Z arasında, yani takas + 7 gün + 40–55 dk; gün sınırına yuvarlama gözlenmedi; sertifika alanları ve assetid aynı; kanıt `Docs/TASK_REPORTS/evidence/T172g_b32_s18_protection_end_2026-12-12.md`.

## §10 Sunucu IP'sinde 429 — `Accept-Language` başlığı (T172q, 2026-12-18)

Deneme yayını 2026-12-13'te ev IP'sinden kiralık sunucuya (veri merkezi IP'si, DEPLOY_RUNBOOK §K.10) taşındı. Servisin Steam istekleri sunucu IP'sinde bu tarihe kadar hiç ölçülmemişti. **Ölçüm yöneticinin** (deneme VPS'i, `skinora-steam-sidecar` konteyneri, tek dış IP, 2026-12-18 21:53–22:14Z; kanıt yöneticide, sunucu ayrıntısı bu repoya yazılmaz):

| İstek | Başlıklar | Sonuç |
|---|---|---|
| `/inventory/<A>/730/2?l=english&count=1000` | servisin başlıkları (Node `fetch`: `Referer`, `Accept`; undici'nin `accept-language: *`'ı) | **9/9 429**, gövde `null` |
| aynı | + yalnız `Accept-Language: en-US` | **2/2 200** |
| aynı | + yalnız tarayıcı `User-Agent` (`Mozilla…`) | 0/2 (429) |
| aynı URL | curl (host), wget (konteyner) | her denemede 200 |
| profil XML'i `?xml=1` (`LimitedAccountService`) | servisin başlıkları | 21:53–22:01Z 5/5 429 (HTML), sonra 200 — satıcıya "Steam could not be checked" |
| `/api/partner-inventory` (platform oturumu, B) | servisin başlıkları | 503 `RATE_LIMITED` → S19'un teslim bulma ve 7 günlük okuması çalışmaz |

**Okuma:** ayırt edici değişken `Accept-Language`'dir: User-Agent tek başına sonucu değiştirmedi; curl ve wget varsayılanlarıyla `Accept-Language` göndermez (araçların varsayılanı — bu ölçümde istek başlıkları kaydedilmedi) ve 200 aldı. Yani 429'u getiren başlığın yokluğu değil, `*` değeri olabilir; bu ayrım ölçülmedi. Node `fetch`'in başlık verilmezse `accept-language: *` gönderdiği yerelde ölçüldü (`sidecar-steam/src/steamRequestHeaders.test.ts`, yerel HTTP sunucusu; Node 24 — konteynerdeki Node 20 için yöneticinin ölçümü). Ev IP'sinde servis aynı başlıklarla okuyordu ve 200 alıyordu (ör. teklif listesi, servisin kendi istemcisiyle 2026-12-09 — 08 §2.4.1, `t172g_service_first_read_2026-12-09.md`); Steam'in `*`'ı yalnız veri merkezi IP'lerinde cezalandırdığı buradan çıkan bir **varsayımdır (ölçülmedi)** — ev IP'sinde `*` ile `en-US` karşılaştırması yapılmadı. Benzer eski bulgular: F2 #269 (`steamcommunity` paketinin `request` yığını 429, düz `fetch` 200 — §2 ve 08 §2.3), T172h #395 (`Referer`'sız partnerinventory 401).

**Düzeltme (T172q):** Steam'e giden her istek tek kaynaktan açık `Accept-Language: en-US` taşır (08 §2.5a; istek yerleri tablosu orada). **Merge'den önce** dalın imajıyla sunucuda üç gerçek okuma (envanter, profil, teklif listesi) 200 / `READ` vermelidir — yönetici yapar ve sonucu bu bölüme §10.1 olarak işler.

### 10.1 Merge öncesi gerçek uç — dalın imajıyla deneme VPS'i (2026-12-18)

Kanıt: `Docs/TASK_REPORTS/evidence/T172q_live_reads_vps_2026-12-18.md` (yönetici). Dalın `6f38a35e` kaynağı VPS'te `skinora`'nın rootless Docker'ında derlendi (2 dk 56 sn), yalnız `skinora-steam-sidecar` yeniden oluşturuldu (Node `v20.20.2`; platform oturumu agent'la yenilendi).

| Tur | Eski biçim kontrol (Node `fetch`, dil başlığı yok, doğrudan Steam envanteri) | Envanter `/api/inventory` | Profil `/api/account-limited` (önbellek silinip, 3 örnek) | Teklif listesi `/api/partner-inventory` |
|---|---|---|---|---|
| 1 (22:44Z) | 429 | 200 | 200 `limited:false` | 200 `READ` |
| 2 (22:48Z) | 429 | 200 | 200 `limited:false` | 200 `READ` |
| 3 (22:51Z) | 429 | 200 | 200 `limited:false` | 200 `READ` |

Değiştirmeden sonra servis kaydında uyarı/hata 0. Ek ölçüm (değiştirmeden önce, 22:07:31Z, 1/1): curl'e Node'un varsayılan başlıkları (`user-agent: node`, `accept-language: *`, `sec-fetch-mode: cors`) elle verilince de **200** — yani `*` tek başına curl'ü reddettirmedi; ret yalnız Node istemcisi + `*` birleşiminde görüldü (nedeni ölçülmedi). Açık `en-US` Node istemcisinde üç okumayı da düzeltiyor.
