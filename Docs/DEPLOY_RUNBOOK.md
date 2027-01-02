# Skinora — Deploy Runbook

**Oluşturma:** WP14 (2026-06-19) · **Son güncelleme:** 2027-01-02 — T229 (⚠ PARA): §P.4 "İzleme Verisi Gelmiyor" alarmında yapılacaklar, §J.2 açılışta mutabakatın beklemesi, §R.3 bekçinin kendi kilidi. Doğrulama tur 1: §J.2 geciken mutabakat alarmı, §P.4 kapanma gecikmesi, §R.3 mutabakat kilidi. Doğrulama tur 2: §J.2 ve §P.4 yeniden başlatmada alarmın durumu ve sınırlar. 2027-01-01 — T229: §U log saklama, §V dar hâller (⚠ PARA), §O.3 hukuk metni, §P.2a destek adresi. 2027-01-01 — T226 (⚠ PARA): §R düzenli işlerin bekçisi, §C.3 ve §P.4 yeni alarm türü, §Q.4. 2027-01-01 — T227 (⚠ GÜVENLİK): yeni §T, yasaklı ülke ekleme sırası ve tek süper yönetici uyarısı. 2027-01-01 — §K.4 kollar birleşince aralık betiği yerine `--idempotent` betiği. §K.10 P2P kolunun ortak kurulum sırası. 2026-12-31 — Ethereum yedek sağlayıcısı (§B, §J.1, §O). 2026-12-31 — T220 (⚠ PARA): TRON'da toplama sonrası iade sıcak cüzdandan; §K.10 kurulum sırası (önce backend, sonra TRON servisi), §M.5 iki yeni para alarmı. 2026-12-30 — çöp token düzeltmesi: §J.2 `ethereum-monitor-refused-events` satırında deftere sığmayan çöp token. 2026-12-30 — T198 (⚠ PARA): §J.2 kabul edilmeyen bildirim alarmı (`ethereum-monitor-refused-events`), §P.4 yanlış ağın servisi. 2026-12-29 — T179 (⚠ PARA): yeni §S sonucu belirsiz gönderim ve başarısız satırı yeniden gönderme; §D, §J.5, §M.5, §N.8 ona bağlandı; "Adres değiştirme yordamı" 0. adım. 2026-12-29 — yeni §R: duran iş zinciri nasıl anlaşılır, ne yapılır; üç yeni para alarmı (§P.4), §K.10 T223 kurulumu (⚠ PARA). §J.3: iptal sonrası izleme kendiliğinden döner, geçici yordam kalktı; §K.10 kurulum notu (T178). T180: Ethereum mutabakatı 6 saatte bir, kota ayarı ve üç yeni para alarmı (§B, §J.2, §K.10, §P.4, §P.7). §K.10 T176 kurulumu (⚠ PARA): inceleme listesinin ayrıntı sorgusu ve elle geri verilmiş ödemede ne yapılacağı; §M.5 karar verilemeyen ödeme. 2026-12-28 — T177: yaptırımlı alıcı adresi yüzünden bekleyen ödeme/iade ve `outbound-destination-sanctioned` alarmı (§J.2, §M.4, §M.5, §P.4); yarıda kalan yaptırım taraması (§O.1). · Değişiklik geçmişi: [DOC_CHANGELOG.md](DOC_CHANGELOG.md#deploy_runbookmd)

> Bu runbook, "uygulama prod'da açılması için neyin set edilmesi gerekir?" sorusunun tek doğru kaynağıdır. `06_DATA_MODEL §3.17` (SystemSetting kataloğu) ve `08_INTEGRATION_SPEC` (sidecar env) ile tutarlıdır. Değer kaynakları: backend `SystemSettingSeed.cs` (78 satır — T172a sonrası), `SettingsBootstrapService` (06 §8.9 fail-fast), sidecar `config/index.ts`.

---

## 0. Hızlı özet

| Katman | Zorunluluk | Davranış |
|---|---|---|
| **A. Zorunlu SystemSetting (19)** | **Prod açılışı için ZORUNLU** | Eksikse `SettingsBootstrapService` startup'ta **fail-fast** eder (06 §8.9). Bilinçli güvenlik — iş-kritik değere yanlış default sessizce prod'a kaçmaz. |
| **B. Operasyonel secret/altyapı** | **ZORUNLU** | DB / JWT / wallet / webhook / internal key olmadan servis açılmaz veya kör çalışır. |
| **C. Production'da önerilen** | Önerilir | Seed default ile açılır ama ilgili kapsam (reconciliation, geo-block, PRICE_DEVIATION fiyat kaynağı) çalışmaz. |
| **D. Sidecar parity (cadence/sweep)** | Sidecar env'i otoriter | Backend DB kopyası admin-görünür; **runtime'a yansımaz** — sidecar env değişimi + sidecar restart gerekir. |
| **E. Runtime-tunable** | — | Admin UI'dan değişir; cron'lar **restart'sız** re-register olur (WP14), gas/retry her çalıştırmada taze okunur. |
| **G. Lokal gerçek-konfigürasyon provası** | — | Uçtan uca çalıştırma reçetesi: sır yönetimi, migration, bootstrap SQL'leri, doğrulama listesi, bilinen tuzaklar. |
| **J. Ethereum kurulumu ve alarmları (F8)** | Ethereum açılmadan ZORUNLU | Sırlar, RPC, fiyat kaynağı probu, cüzdan doldurma, açılış adımı (`ETHEREUM_SIDECAR_BASE_URL`), her Ethereum alarmının anlamı ve yordamı, uzun kesinti ve yanlış EVM ağı kurtarması (T158). |
| **L. İmza sırları — Docker secret + çevrimdışı yedek (T163); ortak sırlar (T171a)** | Para girmeden önce ZORUNLU | İki ağın tohumu ve anahtarları yalnız secret dosyası (env yolu üretimde kapalı); şifreli yedek (`scripts/wallet-backup/`), saklama, geri yükleme ve prova kaydı. **§L.9:** JWT, webhook sırları, iç anahtarlar ve bildirim sırları da yalnız secret dosyası (backend + karşı uç aynı dosya); T171b: DB/Redis/Grafana parolaları, Steam/TronGrid anahtarları, Ethereum RPC URL'leri de |
| **K. Deneme yayını (bu PC, Docker Desktop + Cloudflare Tunnel — T161)** | Deneme yayınından önce ZORUNLU | Ayrı compose projesi (`skinora-trial`, ayrı volume / `.env.trial` / `secrets/trial/`); dışarıya açık port yok, dış trafik yalnız tünelden; tünel token'sız açılmaz. Gelecekteki Linux sunucu için 80/443 + güvenlik duvarı notu §K.6. |
| **M. Launch checklist — ödeme onay kapısı (T169)** | **Test boyunca KAPALI, açılış T175'te** | `outbound.auto_send_enabled` `false` seed edilir: her satıcı ödemesi ve alıcı iadesi admin onayı (S22 paneli, 07 §9.35) bekler; sweep beklemez. Açma prosedürü §M. |
| **N. Veritabanı yedeği ve geri dönüş planı (T164)** | Deneme yayınından önce ZORUNLU | `skinora-db-backup` tam 24 sa + log 15 dk, 14 gün, host klasörü; 10 GB ve yedek yaşı alarmları; geri yükleme yeni ada + `swap`; kötü sürüm/migration geri dönüşü; **geri yüklemeden sonra para mutabakatı ve açılış sırası (⚠ PARA, §N.8 — §M onay kapısına dayanır)**. |
| **O. Kurulum günü kontrol listesi (T171)** | **Kurulumda ZORUNLU** | T169 sahip kararlarının değerleri (tutar sınırları, teslimat 720 dk, tavanlar, yasaklı ülkeler, kapılar) kurulan ortamda tek tek doğrulanır; yaptırım listesi yordamı ve KMS/HSM notu. |
| **H. Launch checklist — teslimat kanıtı kapısı** | **Launch'ta ZORUNLU adım** | `delivery.inventory_evidence_auto_release_enabled` `false` seed edilir. İlk N gerçek teslimatın kanıtı insan tarafından incelenmeden envanter kanıtına dayalı otomatik para bırakma **açılmaz** (02 §9.2, T125). |

---

## A. Zorunlu SystemSetting env var'ları (19)

Bu 19 ayar `SystemSettingSeed.cs`'te **Unconfigured** (default'suz) gelir. `SettingsBootstrapService` startup'ta her birini `SKINORA_SETTING_<UPPER_KEY>` env var'ından hydrate eder; **herhangi biri eksik/hatalı ise `InvalidOperationException` ile fail-fast** (test: `SettingsBootstrapTests`). Zaten configured (admin UI'dan girilmiş) bir satır env ile **override edilmez** (06 §8.9 güvenlik klozu).

> **Neden default yok?** Bunlar iş-kritik değerler (işlem limitleri, hot wallet limiti, dormant eşiği). Yanlış bir seed-default sessizce prod'da çalışır; fail-fast bilinçli tercihtir. WP14 owner kararı (2026-06-19): seed-default DEĞİL → runbook.

| # | Env var | SystemSetting key | Tip | Örnek | Anlam |
|---|---|---|---|---|---|
| 1 | `SKINORA_SETTING_ACCEPT_TIMEOUT_MINUTES` | accept_timeout_minutes | int | 60 | Alıcı kabul timeout |
| 2 | `SKINORA_SETTING_SELLER_CONFIRM_TIMEOUT_MINUTES` | seller_confirm_timeout_minutes | int | 60 | Satıcı hazırlık onayı penceresi (03 §2.3) — T123'te yeniden adlandırıldı |
| 3 | `SKINORA_SETTING_PAYMENT_TIMEOUT_MIN_MINUTES` | payment_timeout_min_minutes | int | 15 | Ödeme timeout min |
| 4 | `SKINORA_SETTING_PAYMENT_TIMEOUT_MAX_MINUTES` | payment_timeout_max_minutes | int | 60 | Ödeme timeout max |
| 5 | `SKINORA_SETTING_PAYMENT_TIMEOUT_DEFAULT_MINUTES` | payment_timeout_default_minutes | int | 30 | Ödeme timeout varsayılan (min ≤ x ≤ max) |
| 6 | `SKINORA_SETTING_DELIVERY_TIMEOUT_MINUTES` | delivery_timeout_minutes | int | **720** | Satıcı teslimat penceresi (02 §2.2 adım 6) — T123'te yeniden adlandırıldı, T124'te tüketilmeye başlandı. **T169: 720 dk = sahibin 12 saatlik teslimat süresi (2026-10-04; hukuk metni "12 saat" der)** — aşağıdaki uyarıya bak |
| 7 | `SKINORA_SETTING_MIN_TRANSACTION_AMOUNT` | min_transaction_amount | decimal | **10** | Minimum işlem tutarı (USDT). **T169 (proje sahibi kararı 2026-10-21): 10** — Ethereum'da komisyon (0,20) platformun satış başı ağ maliyetini (bugün ~0,11 $) karşılar. TRON'un ayrıca kendi en düşük tutarı vardır: `blockchain.tron.min_transaction_amount_usdt` = 50 (seed, env değil). **1 önerilmez:** sıcak cüzdanın ödeme enerjisi bittiğinde bir payout 6,43–13,03 TRX yakar (TRX 0,34 $ ile ~2,2–4,4 USDT); fiyatı bunun altındaki satışta satıcıya kalan tutar sıfırın altına düşer ve ödeme ertelenir (02 §4.7). Ucuz satışları açık tutup tutmamak iş kararıdır, kod zorlamaz |
| 8 | `SKINORA_SETTING_MAX_TRANSACTION_AMOUNT` | max_transaction_amount | decimal | **2900** | Maksimum işlem tutarı (USDT). **T169 (proje sahibi kararı 2026-10-21): 2900** — Türk borsasından günlük sabit değerli kripto çekim sınırı 3.000 $ (MASAK Tebliğ 29 m. 4/4); TRON'da alıcı fiyat × 1,02 + ağ ücreti satırı öder, 2.900 bu payı bırakır. Tek gönderim tavanı (§C.3) bundan türer |
| 9 | `SKINORA_SETTING_MAX_CONCURRENT_TRANSACTIONS` | max_concurrent_transactions | int | 5 | Eşzamanlı aktif işlem limiti |
| 10 | `SKINORA_SETTING_NEW_ACCOUNT_TRANSACTION_LIMIT` | new_account_transaction_limit | int | 3 | Yeni hesap işlem limiti |
| 11 | `SKINORA_SETTING_NEW_ACCOUNT_PERIOD_DAYS` | new_account_period_days | int | 14 | Kaç gün yeni hesap sayılır |
| 12 | `SKINORA_SETTING_CANCEL_LIMIT_COUNT` | cancel_limit_count | int | 3 | Periyotta izin verilen iptal sayısı |
| 13 | `SKINORA_SETTING_CANCEL_LIMIT_PERIOD_HOURS` | cancel_limit_period_hours | int | 24 | İptal limit periyodu (saat) |
| 14 | `SKINORA_SETTING_CANCEL_COOLDOWN_HOURS` | cancel_cooldown_hours | int | 1 | İptal sonrası cooldown (saat) |
| 15 | `SKINORA_SETTING_HIGH_VOLUME_AMOUNT_THRESHOLD` | high_volume_amount_threshold | decimal | 5000.0 | Yüksek hacim tutar eşiği |
| 16 | `SKINORA_SETTING_HIGH_VOLUME_COUNT_THRESHOLD` | high_volume_count_threshold | int | 10 | Yüksek hacim işlem sayısı eşiği |
| 17 | `SKINORA_SETTING_HIGH_VOLUME_PERIOD_HOURS` | high_volume_period_hours | int | 24 | Yüksek hacim kontrol periyodu (saat) |
| 18 | `SKINORA_SETTING_HOT_WALLET_LIMIT` | hot_wallet_limit | decimal | **4000** | Hot wallet max bakiye limiti (aşılırsa admin alert). **T169 (öneriyle kaydedildi — ⚠): 4000** = tek gönderim tavanı 3.000 + ~25 günlük komisyon; alarm gelince sıcakta ≤ 500 $ kalacak şekilde soğuğa aktar (AD39). T170: her ağın sıcak cüzdanı ayrı ayrı izlenir (TRON + Ethereum, aynı limit — `hot-wallet-threshold-breached`, §P.7) |
| 19 | `SKINORA_SETTING_DORMANT_ACCOUNT_VALUE_THRESHOLD` | dormant_account_value_threshold | decimal | 1000.0 | Dormant hesap tek-işlem tutar eşiği (USDT) |

> Örnek değerler `SettingsBootstrapTests.AllRequiredEnvVars()` ile birebir; gerçek prod değerleri risk profiline göre **bilinçli** belirlenir. `payment_timeout_*` cross-key invariant: `min < max` ve `min ≤ default ≤ max` (`SystemSettingsValidator`). Tarihsel olarak 21 sayılıyordu; WP4a (`price_deviation_threshold`) ve WP12 (`timeout_warning_ratio`) seed-default verince **19**'a indi.

> **Anahtar yeniden adlandırma (T123, 2026-08-13):** #2 ve #6'nın hem SystemSetting anahtarı hem env var adı değişti (`trade_offer_seller_timeout_minutes` → `seller_confirm_timeout_minutes`, `trade_offer_buyer_timeout_minutes` → `delivery_timeout_minutes`). Env adı anahtardan türetildiği için (`SettingsBootstrapService`: `SKINORA_SETTING_{KEY_UPPER}`) **eski env var adları artık hiçbir şeyi doldurmaz** — bu ikisini `.env`'inde eski adla taşıyan bir ortam startup'ta fail-fast eder. `.env.example`, `docker-compose.yml` ve `docker-compose.e2e.yml` güncellendi; kendi `.env` dosyanı elle güncelle. DB tarafında migration `T123_RenameTimeoutSettings` bir `UpdateData`'dır (satır `Id`'leri sabit) → admin UI'dan girilmiş değerler korunur.

> **#6 uyarısı (T122 doğrulaması, 2026-08-13; anahtar adı T123'te düzeltildi, tüketici T124'te bağlandı, **doğrulama turu T127'de canlı**) — `delivery_timeout_minutes` örneği (60 dk) ölçülmemiş bir sayıdır.** Bu ayar **satıcının teslimat penceresini** besliyor: `TimeoutSchedulingService.ArmDeliveryDeadlineAsync` ödeme onayında (`ConfirmPayment`) okuyup `DeliveryDeadline`'ı yazıyor. **T127 itibarıyla bu değeri düşük vermek doğrudan para hareketi üretir** — süre dolduğunda scanner bir doğrulama turu çalıştırır ve tur "item hâlâ satıcıda" derse iptal + alıcıya iade + satıcıya kusur uygular (03 §4.4). T127 öncesinde süre dolması bir şey tetiklemiyordu; artık tetikliyor. T122'nin canlı ölçümü teslimat gecikmesini **ölçemedi** (trade yapılamadı — 11 §P2.5), dolayısıyla 60 dk bir teslimat penceresi olarak **doğrulanmadı**; T122 runbook §7.3 launch'ta **muhafazakâr yüksek** bir değerle açılmasını ve ölçüm üretimden geldiğinde daraltılmasını öneriyor. ~~Bu satırdaki 60, `SettingsBootstrapTests` ile hizalı bir **örnek**tir — launch değeri olarak kopyalanmamalıdır.~~ **T169 (2026-10-22):** satırın değeri artık **720**'dir (sahibin 12 saatlik teslimat süresi, 2026-10-04); `.env.example`, deneme yayını overlay'i (`docker-compose.trial.yml`: `.env.trial` boş bırakırsa 720) ve `SettingsBootstrapTests` aynı değeri taşır. Migration `T169_OwnerDecisions` hâlâ 60 olan bir veritabanını 720'ye çeker (admin'in değiştirdiği değer korunur). Ölçüm üretimden gelince daraltma kuralı (§H.4) aynen geçerli. Kurulum günü kontrolü: §O satır 1. Kapanış T125 launch kapısına bağlı ([`INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md`](INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md) §7).

---

## B. Operasyonel secret / altyapı env'leri (ZORUNLU)

SystemSetting değil; servisin açılması ve dış entegrasyonlar için zorunlu. `.env.example` referans alınır.

| Env var | Servis | Anlam |
|---|---|---|
| `DB_CONNECTION_STRING` / `ConnectionStrings__DefaultConnection` | backend | SQL Server connection string (Hangfire de aynı bağlantıyı kullanır). **T171b — parolasız** (`Server=skinora-db,1433;Database=Skinora;User Id=sa;TrustServerCertificate=True;`); parola `secrets/mssql_sa_password.txt`'ten süreç içinde eklenir (§L.9). Development dışında parolalı dize backend'i durdurur (`CREDENTIAL_IN_ENV`) |
| `REDIS_CONNECTION_STRING` | backend | Redis (distributed lock, cache). **T171b — parolasız** (`skinora-redis:6379`); parola `secrets/redis_password.txt` (§L.9) |
| ~~`MSSQL_SA_PASSWORD`~~ / ~~`REDIS_PASSWORD`~~ / ~~`GRAFANA_ADMIN_PASSWORD`~~ → `secrets/mssql_sa_password.txt`, `secrets/redis_password.txt`, `secrets/grafana_admin_password.txt` | veritabanı + yedek + backend · Redis + backend + Steam servisi · Grafana | **T171b — Docker secret (§L.9)**; üçü de zorunlu ve boş olamaz. SQL Server ve Grafana dosyayı kendisi okur (`*_FILE`), önlerindeki betik dosyayı denetler; Redis parolası giriş betiğiyle tmpfs'teki yapılandırma dosyasına yazılır — komut satırına girmez |
| `REVERSE_PROXY_KNOWN_NETWORK` | backend | **Reverse proxy arkasında ZORUNLU (F3a).** Backend istemci IP'sini yalnız bu ağdan gelen `X-Forwarded-For` başlığına güvenerek çözer. Boş bırakılırsa forwarded header **hiç işlenmez** ve `RemoteIpAddress` proxy'nin IP'si olarak kalır → `auth` rate limit izolasyonu, geo-block ve VPN sinyali **sessizce etkisiz** olur. Compose varsayılanı `172.20.0.0/16` (skinora-network). **Üretimde yalnız reverse proxy'nin bulunduğu ağ/adres yazılmalıdır** — geniş aralık güveni sulandırır |
| nginx `geo $skinora_trusted_edge` (`nginx/nginx.conf`, env değil) | reverse-proxy | **Ülke başlığı güveni (T166).** Geo-block'un ülkesi deneme yayınında Cloudflare'in `CF-IPCountry` başlığından gelir (Cloudflare Tunnel → nginx → backend, sahip kararı 2026-10-21). nginx bu değeri backend'e `X-Country-Code` olarak **yalnız kendi TCP eşi tünel bağlayıcısıysa** (bu `geo` listesindeki adres) taşır; başka her eşte başlığı **boş** gönderir, yani istemcinin yazdığı `X-Country-Code`/`CF-IPCountry` backend'e hiç ulaşmaz. Backend de başlığa yalnız kendi eşi `REVERSE_PROXY_KNOWN_NETWORK` içindeyse (yani nginx'ten gelmişse) inanır. Varsayılan liste compose ağı `172.20.0.0/16` (`docker-compose.yml` `skinora-network` için `ipam` ile bu alt ağı **sabitler**; başka alt ağ atanırsa güven boşa düşer ve geo-block sessizce açık kalır, bu yüzden alt ağı değiştirirseniz nginx `geo` ve `REVERSE_PROXY_KNOWN_NETWORK`'ü de birlikte değiştirin), **ağ geçidi `172.20.0.1` hariç** — Docker'ın userland proxy'sinde (Docker Desktop, localhost) yayımlanmış porta gelen istek nginx'e ağ geçidi adresinden ulaşır, bu ölçüldü (T166). **T162'den beri** liste yalnız tünel bağlayıcısının sabit adresi `172.30.161.250/32`'dir ve `$realip_remote_addr` (soket adresi) ile okunur; geliştirme ağında hiçbir eş eşleşmez (§K.5.1). Liste hiçbir şeyle eşleşmezse ülke backend'in IP tabanlı (MaxMind) çözümüne düşer — "eksik bilgi", "yanlış güven" değil |
| `REVERSE_PROXY_FORWARD_LIMIT` | backend | Zincirdeki proxy sayısı, varsayılan `1` (tek nginx). Önünde CDN varsa artırın. **Olduğundan büyük vermek istemcinin zincire sahte girdi eklemesine izin verir** — ölçüldü: `ForwardLimit=1` ile nginx üzerinden sahte `X-Forwarded-For` gönderen istemci kendi kovasından kaçamıyor |
| ~~`JWT_SECRET`~~ → `secrets/jwt_secret.txt` (≥32 char) | backend | Access/refresh token imzası. **T171a — env değil, Docker secret dosyası (§L.9)**; Development dışında `Jwt__Secret` değişkeni backend'i durdurur (`SHARED_SECRET_IN_ENV`) |
| `JWT_ISSUER` / `JWT_AUDIENCE` | backend | Token issuer/audience |
| ~~`WEBHOOK_SECRET`~~ → `secrets/blockchain_webhook_secret.txt` (≥32 char) | backend + **blockchain** sidecar (aynı dosya) | Sidecar→backend HMAC-SHA256 webhook imzası (05 §3.4). Steam sidecar webhook göndermez (T133) — kalan tek imzalı yüzey blockchain'dir. **T171a — Docker secret (§L.9)**; TRON servisi bu sır olmadan ya da kısa sırla açılmaz (`WEBHOOK_SECRET_MISSING` / `_TOO_SHORT`) |
| ~~`INTERNAL_KEY`~~ (+ ~~`STEAM_SIDECAR_INTERNAL_KEY`~~ / ~~`BLOCKCHAIN_SIDECAR_INTERNAL_KEY`~~) → `secrets/steam_sidecar_internal_key.txt`, `secrets/blockchain_sidecar_internal_key.txt` | backend + sidecar'lar (sidecar başına tek dosya) | **T171a — Docker secret (§L.9), env yolu üretimde kapalı.** Backend↔sidecar internal API `X-Internal-Key` auth. **T161 — fail-closed: Steam ve TRON servisi iç anahtar boşsa ya da 32 karakterden kısaysa AÇILMAZ** (`INTERNAL_KEY_MISSING` / `INTERNAL_KEY_TOO_SHORT`, Ethereum servisiyle aynı kural). T161 öncesi boş anahtar "dev modu" sayılıp kimlik doğrulaması atlanıyordu — servisin portuna ulaşan herkes `/api` uçlarını çağırabiliyordu. Üretim: `openssl rand -hex 32`, servis başına ayrı değer |
| ~~`STEAM_API_KEY`~~ → `secrets/steam_api_key.txt` | steam sidecar + backend (aynı dosya) | Steam Web API (envanter + trade-hold probu) + OpenID profil adı/avatar (`SteamOpenId:WebApiKey`; boşsa login çalışır ama profil placeholder'a düşer). **Steam sidecar'ın tek credential'ı budur** — bot hesabı gerekmez (T133, 08 §9.1). **T171b — Docker secret (§L.9)**; üretimde değişken servisleri durdurur (`CREDENTIAL_IN_ENV`) |
| `STEAM_OPENID_REALM` / `_RETURN_TO` / `_REVERIFY_RETURN_TO` / `_FRONTEND_CALLBACK` | backend | Steam OpenID 2.0 (08 §2.1). **`appsettings.json` default'u `https://getskinora.com`** (deneme yayınında `.env.trial` aynı değeri yazar, §K.5) — override edilmezse gerçek login ölü bir domaine yönlenir |
| `PUBLIC_ORIGIN` | backend | Tarayıcıya bakan tek origin → `Cors__AllowedOrigins__0` |
| `STEAM_SIDECAR_REDIS_URL` | steam sidecar | Envanter cache (08 §2.3); boşsa in-memory fallback. **T171b — parolasız** (`redis://skinora-redis:6379`); servis `secrets/redis_password.txt`'i ekler, üretimde URL'deki parola `CREDENTIAL_IN_ENV` |
| `STEAM_SIDECAR_COMMUNITY_REQUESTS_PER_MINUTE` | steam sidecar | Steam Community envanter ucunun kuyruk tavanı, istek/dakika (08 §2.6, T120). Web API kuyruğundan **ayrı**. Boş/geçersiz → **10/dk** (tahmini 10-20/dk/IP aralığının muhafazakâr ucu; aşım IP bloğuyla cezalandırılır). Her teslimat doğrulaması **iki** okuma harcadığı için (satıcı + alıcı) bu değer aynı zamanda eşzamanlı doğrulama tavanıdır (10 §4). Yalnız proxy havuzu arkasında veya T122 gerçek limiti ölçtükten sonra yükseltilir. Değişiklik sidecar restart gerektirir |
| `STEAM_SIDECAR_LIMITED_ACCOUNT_SAMPLES` (+ `_SAMPLE_DELAY_MS`, `_DEADLINE_MS`, `_CACHE_TTL_SECONDS`) | steam sidecar | Limited-account probunun örnekleme ayarları (08 §2.2a). Aynı Community kotasını harcar. `0` (kısıtlı değil) ancak bu kadar **ardışık** örnek aynı sonucu verirse kabul edilir; `1` tek okumada bağlayıcıdır. Boş → **3 örnek / 3 sn ara / 20 sn üst sınır / 24 sa temiz-önbellek**. Varsayılan 3, §G.5'teki insan yordamının **5**'inin altındadır ve bilerek öyledir: oradaki kural tek seferlik koşar, buradaki her soğuk kullanıcı için örnek sayısı kadar Community isteği harcar. Gerçek IP limiti ölçüldüğünde **rebuild'siz** yükseltilir — yalnız sidecar restart gerekir. `_DEADLINE_MS` backend istemcisinin 30 sn'lik timeout'unun **altında** kalmalı, yoksa arıza kodlu 503 yerine "backend timeout" olarak görünür |
| **TRON servisi — Docker secret dosyaları** (`secrets/tron_hd_mnemonic.txt`, `secrets/tron_hot_wallet_private_key.txt`; deneme yayını `secrets/trial/`) | **yalnız** blockchain sidecar | **T163 — DEFERRED_BACKLOG `SigningSecretsInPlainEnv`.** Depozit tohumu (BIP-39, `m/44'/195'/0'/0/{index}` kök düğümden, 08 §3.2) ve sıcak cüzdan anahtarı env değil **dosya**; compose `secrets:` ile yalnız bu servise `/run/secrets/` altına bağlar. Dosyalar **her stack'te** gerekir (boş olabilir: boş tohum → derive 503, boş anahtar → payout/iade/sweep reddedilir). **Env yolu kapalı:** `NODE_ENV` tam `development`/`test` değilken `HD_WALLET_MNEMONIC` ya da `HOT_WALLET_PRIVATE_KEY` doluysa servis açılmaz (`SIGNING_SECRET_IN_ENV`). Doluysa sıcak anahtar `HOT_WALLET_ADDRESS`'i kontrol etmeli (`HOT_WALLET_ADDRESS_MISMATCH`). Eksik kaynak dosyada Docker o yolda **boş dizin** açar → `SIGNING_SECRET_UNREADABLE`. Yedek, geri yükleme, prova: **§L**; hazırlama ve `.env`'den geçiş: [`secrets/README.md`](../secrets/README.md) |
| `TRON_USDT_CONTRACT` / `TRON_USDC_CONTRACT` | blockchain sidecar **+ backend** | **Yalnız testnet'te (nile/shasta) zorunlu** — mainnet adresleri koda gömülü. Boşsa desteklenen-token allowlist'i boş kalır ve gelen her transfer wrong/spam token sayılır (08 §3.3). **Aynı iki değer backend'e de `StablecoinContracts__Usdt` / `__Usdc` olarak geçer** (`docker-compose.yml`); ikisi ayrışırsa ödeme sessizce ölür — backend izleyiciyi `expectedContract` ile kurar, sidecar geleni ona göre sınıflar, ve eşleşmeyen **doğru** bir ödeme `wrong_token` sayılıp otomatik iadeye gider |
| `TRONSCAN_TX_BASE_URL` | frontend (**build-time**) | İşlem hash'lerinin bağlandığı blok gezgini. `NEXT_PUBLIC_*` derleme anında bundle'a gömülür, bu yüzden `build.args` ile geçer — **değiştirmek frontend imajının yeniden kurulmasını gerektirir**. Boş = mainnet `tronscan.org`. Nile'da `https://nile.tronscan.org/#/transaction/` |
| `ETHERSCAN_TX_BASE_URL` *(T156)* | frontend (**build-time**) | Ethereum işlem hash'lerinin bağlandığı gezgin; kural `TRONSCAN_TX_BASE_URL` ile aynı (derleme anında gömülür, değiştirmek yeni frontend imajı ister). Boş = mainnet `etherscan.io`. Sepolia'da `https://sepolia.etherscan.io/tx/`. T156'dan önce boş bırakılan Tronscan değeri istemcide boş metin olarak kalıyordu (`??`); artık boş değer de mainnet'e düşer |
| `HOT_WALLET_ADDRESS` | blockchain sidecar **+ backend** | Platformun sıcak cüzdan adresi. Sidecar sweep hedefini bununla karşılaştırır ve başka adrese imzalamaz; backend aynı değeri `IPlatformWalletAddressProvider` üzerinden okur (sweep `ToAddress`, reconciliation kapsamı, hot wallet monitörü). **Tek kaynak `.env`** — ikisi ayrışırsa sweep `DESTINATION_NOT_ALLOWED` ile durur. Değiştirmek iki servisin de yeniden başlatılmasını gerektirir (05 §3.3, owner kararı 2026-09-16) |
| `COLD_WALLET_ADDRESS` | blockchain sidecar **+ backend** | Soğuk cüzdan adresi, aynı sabitleme kuralı. Boş bırakılırsa hot→cold konsolidasyon **kapalıdır** (AD20 `COLD_WALLET_NOT_CONFIGURED`) ve reconciliation'ın cold kapsamı atlanır |
| `MAX_SINGLE_TRANSFER_USDT` / `MAX_DAILY_OUTFLOW_USDT` | blockchain sidecar | Tek gönderim ve sıcak cüzdanın 24 saatlik çıkış tavanı (ondalık USDT, 08 §3.3a). **Fail-closed: boş ya da bozuksa payout ve iade yapılmaz.** Boyutlandırma §C.3 |
| `DEPOSIT_REFUND_DAILY_LIMIT_USDT` + volume `skinora-tron-deposit-refunds` (`DEPOSIT_REFUND_LEDGER_DIR`) | blockchain sidecar | **T172b (proje sahibi kararı 2026-10-23) — imzalayıcının depozitten iade 24 saatlik tavanı** (ondalık USDT, USDC 1:1, kayan 24 sa; `.env.example` **100**; 08 §3.3a). **Fail-closed: boş ya da bozuksa hiçbir depozit iadesi imzalanmaz — reddedilmez, bekler** (satır `PENDING`, alarm `tron-deposit-refund-limit-refused`). Sayım servisin kendi defter dosyasındadır; compose yolu sabit verir ve adlandırılmış volume bağlar — **`docker compose down -v` ile silmeyin** (silinirse son 24 saatin iadeleri unutulur, tavan bir gün boyunca iki kat açılabilir). Mevcut `.env` / `.env.trial`'a satırı **ekleyin**: eksikse yükseltmeden sonra bütün iadeler bekler. Backend'deki `blockchain.tron.deposit_refund_daily_limit_usdt` (T169a) ile aynı değer (§D) |
| `STAKE_ACCOUNT_ADDRESS` (+ `STAKE_ACCOUNT_PERMISSION_ID`) | blockchain sidecar | Enerji kilidinin durduğu ayrı hesabın **adresi**. Owner anahtarı çevrimdışıdır ve hiçbir servise verilmez; sıcak cüzdanın anahtarı bu hesapta yalnız devretme/geri alma yetkisiyle listelidir. Boş = sıcak cüzdan kendi kilidini kullanır (eski düzen, kırılma yok). Bozuk ya da base58 olmayan adres (`41…` hex dahil) ya da 2'den küçük / tam sayı olmayan izin kimliği sidecar'ı açılışta durdurur (`STAKE_ACCOUNT_MISCONFIGURED`); açılan sidecar hangi hesaptan devredeceğini `Energy delegation:` satırında yazar. Kurulum, ödeme payının sıcak cüzdana kalıcı devretilmesi ve bant boyutlandırması §C.2. **F8 (T141): kilit uykuda — boş bırakın** (§C.2 başındaki not); T149'dan sonra `ENERGY_STAKING_ENABLED` kapalıyken bu iki değer okunmaz bile |
| `ENERGY_STAKING_ENABLED` | blockchain sidecar | **T149 — hibrit kilidin kapama anahtarı, varsayılan `false`** (compose `:-false`). Kapalıyken kilit okunmaz, devretme yapılmaz, her depozit transferi yakar; `true` yalnız proje sahibi kilidi yeniden açarsa (§C.2). Yalnız `true`/`false`/boş kabul edilir — başka değer sidecar'ı açılışta durdurur. Açılış log'unun `Energy delegation:` satırı `stakingEnabled` alanını yazar |
| `TRON_NETWORK` (+ `TRON_*_CONTRACT` testnet'te) | blockchain sidecar | mainnet/nile/shasta + token kontratları (08 §3.3) |
| ~~`TRON_API_KEY`~~ (+ ~~`TRON_API_KEY_SECONDARY`~~) → `secrets/tron_api_key.txt`, `secrets/tron_api_key_secondary.txt` | blockchain sidecar | **T171b — Docker secret (§L.9).** TronGrid rate-limit + failover (WP10). **Aynı TronGrid hesabının anahtarları toplam kotayı paylaşabilir** (TronGrid belgesi, 2026-09-08) — ikinci anahtar bütçe ekleyecekse başka bir hesaptan alınmalıdır |
| `TRONGRID_DAILY_REQUEST_BUDGET` | blockchain sidecar | Planın günlük istek bütçesi; açılışta `skinora_blockchain_trongrid_daily_request_budget` gauge'una yazılır ve `tron-quota-projection` alarmı ölçülen istek hızını buna böler (oran > 0,8 → uyarı). Varsayılan 100.000 = 2026'da raporlanan ücretsiz plan; TronGrid bütçeyi ne yanıtta ne belgede veriyor, **gerçek planın değeri girilir**. Pozitif tam sayı değilse sidecar açılmaz. Kapasite hesabı 08 §3.4 |
| `ETHEREUM_SIDECAR_BASE_URL` / iç anahtar `secrets/ethereum_sidecar_internal_key.txt` (T171a — eskiden `ETHEREUM_SIDECAR_INTERNAL_KEY`) | backend (+ iç anahtar Ethereum servisine, aynı dosya) | **T148 — Ethereum servisinin adresi ve iç anahtarı (`EthereumSidecar__*`).** Servis T158 itibarıyla **tamamdır** (izleme T151, gönderim T152, yakıt T153, ücret ve kur T154). `ETHEREUM_SIDECAR_BASE_URL`'i doldurmak Ethereum'u **yeni işlemlere açar** — bu bir açılış kararıdır, varsayılan değil: §J.1'in sırası (sırlar, RPC, fiyat kaynağı probu, cüzdanlar, alarmlar) tamamlanmadan doldurmayın. Değer: `http://skinora-ethereum-sidecar:5300`. Boş = backend Ethereum'a hiçbir istek göndermez; Ethereum'a ait her çağrı "yapılamadı" döner, Ethereum gönderim satırları `PENDING` bekler (yeniden deneme hakkı harcanmaz), sağlık yoklaması Ethereum'u yoklamaz. TRON bundan etkilenmez: bekleyen Ethereum satırları TRON'un gönderim/onay/adres/sweep sırasını tutmaz (iş adayları sorguda yapılandırılmış ağlarla sınırlı — 05 §3.3a, T148 düzeltme turu 1). **Yapılandırılmış ama erişilemeyen** Ethereum servisi de TRON'u tutmaz (T150): toplu işler ağ başına ayrı parti alır, sırayla işler, bir ağın servisi ilk "erişilemez" cevabında o turu bırakır; sağlık yoklaması kesinti ilan edince o ağa hiç dokunulmaz; outbox başarısız olayı geri çekilmeyle (5 sn'den 15 dk'ya) yeniden dener. İç anahtar TRON'unkinden (`BLOCKCHAIN_SIDECAR_INTERNAL_KEY`/`INTERNAL_KEY`) **farklı** olmalı; Ethereum servisi kendi iç anahtarı olmadan ya da 32 karakterden kısa anahtarla **açılmaz** (`INTERNAL_KEY_MISSING` / `INTERNAL_KEY_TOO_SHORT`) — `INTERNAL_KEY`'e düşen bir yedek yoktur |
| **Ethereum servisi — Docker secret dosyaları** (`secrets/ethereum_hd_mnemonic.txt`, `secrets/ethereum_hot_wallet_private_key.txt`, `secrets/ethereum_fuel_wallet_private_key.txt`) | **yalnız** Ethereum servisi | **T150 — 11 §F8 K7.** Tohum (BIP-39, yol `m/44'/60'/0'/0/{index}` kök düğümden) ve iki imza anahtarı env değil **dosya** olarak, compose `secrets:` ile `/run/secrets/` altına bağlanır; başka hiçbir konteynere gitmez, TRON tohumu bu servise hiç girmez. Tohum dosyası yoksa ya da boşsa servis açılmaz (`HD_WALLET_NOT_CONFIGURED`). Anahtar dosyaları T152/T153'e kadar boş olabilir; doluysa sıcak anahtar `ETHEREUM_HOT_WALLET_ADDRESS`'i kontrol etmeli (`HOT_WALLET_ADDRESS_MISMATCH`), yakıt anahtarı sıcak anahtardan farklı olmalı ve sıcak/soğuk adresi kontrol etmemeli (`WALLET_KEYS_NOT_DISTINCT`, öneriyle kaydedildi — ⚠). Dosyalar yalnız `ethereum` profiliyle gerekir: `docker compose -f docker-compose.yml --profile ethereum up -d`. Okunamayan secret (Docker'ın eksik dosya yerine açtığı dizin) servisi `SECRET_UNREADABLE` ile durdurur (T163). Hazırlama: [`secrets/README.md`](../secrets/README.md); çevrimdışı yedek §L |
| `ETHEREUM_NETWORK` (+ `ETHEREUM_SIDECAR_PORT`) | Ethereum servisi | `sepolia` (chainId 11155111, varsayılan) ya da `mainnet` (chainId 1) (08 §3.7.1). Sağlayıcının `eth_chainId`'si bu zincir değilse o sağlayıcı hiç kullanılmaz (log'a yazılır, yedek cevap verir) |
| ~~`ETHEREUM_RPC_PRIMARY_URL`~~ / ~~`ETHEREUM_RPC_BACKUP_URL`~~ → `secrets/ethereum_rpc_primary_url.txt`, `secrets/ethereum_rpc_backup_url.txt` (+ env'de `_NAME`, `_MAX_BLOCK_RANGE`, `_MAX_ADDRESSES`) | Ethereum servisi | **T171b — URL'ler Docker secret (§L.9).** **T150 — birincil + yedek JSON-RPC (08 §3.7.1, öneriyle kaydedildi — ⚠: Alchemy Free birincil). Yedek deneme ağında (Sepolia) Ankr Freemium'dur (29 Kasım 2026'da Chainstack Developer'ın yerine geçti: ücretsiz planı geçmiş blokları yeterince geriye okuyamıyordu); env'de `ETHEREUM_RPC_BACKUP_NAME=ankr` ve `ETHEREUM_RPC_BACKUP_MAX_BLOCK_RANGE=1000` birlikte verilir, verilmezse ad `chainstack`, aralık 100 kalır. Canlı ağın yedeği canlıya çıkarken seçilir, geçmiş blok okuması önce ölçülür (⚠).** URL'ler sağlayıcının API anahtarını taşır — sır gibi davranın; log'lara yalnız sunucu adı yazılır. Birincil zorunlu (yoksa servis açılmaz: `RPC_NOT_CONFIGURED`); yedek yoksa açılır ama uyarır (yedeğe geçiş yok). `eth_getLogs` sınırları sağlayıcı başına ayardır (08 §3.7.4): blok aralığı Alchemy Free **10**, Ankr (deneme yayını) **1.000**; arama konumu başına en çok **1.000** adres. Sağlayıcı yine "çok büyük" derse istek yarıya bölünür. Taşıma hatası (bağlantı, zaman aşımı, 429/5xx, `-32005`, arşiv reddi) alan sağlayıcı 30 sn atlanır, diğeri cevap verir. Anahtarlı sınırlar belgeden alındı; anahtarlar gelince T142 probu bu uçlara koşulmalı (11 §F8 T150 ⚠) |
| `ETHEREUM_FINALIZED_POLL_INTERVAL_MS` / `ETHEREUM_FINALIZED_STALL_SECONDS` | Ethereum servisi | `finalized` başı 30 sn'de bir okunur (08 §3.7.4); son `finalized` bloğun zaman damgası **1.800 sn**'den (30 dk) eskiyse servis `/health`'te **503** verir (backend Ethereum'u dondurur, yeni işleme kapatır; TRON etkilenmez) ve `ethereum-finalized-stalled` alarmı çalar (08 §3.7.8). Eşik `skinora_ethereum_finalized_stall_threshold_seconds` gauge'una yazılır; alarm aynı değere böler. Backend'deki `blockchain.ethereum.finality_stall_alarm_minutes` ile parite §D |
| `ETHEREUM_MAX_SINGLE_TRANSFER_USDT` / `ETHEREUM_MAX_DAILY_OUTFLOW_USDT` (+ `ETHEREUM_FUEL_MAX_SINGLE_ETH` / `ETHEREUM_FUEL_MAX_DAILY_ETH`) | Ethereum servisi | **T152 — gönderim tavanları (08 §3.7.6, TRON'un `MAX_*` kuralının eşi; boyutlandırma §C.3).** Tek gönderim tavanı payout ve iadeye, günlük tavan sıcak cüzdanın 24 saatlik payout çıkışına uygulanır (zincirden okunur: son 7.200 blok, soğuk aktarım hariç). **Boş = o gönderim reddedilir (fail-closed);** bozuk değerle (sıfır, eksi, 6'dan fazla ondalık) servis **açılmaz** (`INVALID_CONFIG`). **Yakıt tavanları (T153) ETH cinsindendir** ve her depozit yakıtına uygulanır: tek yakıt `ETHEREUM_FUEL_MAX_SINGLE_ETH`'i, son 24 saatin yakıtı — değer **ve** yakıt işleminin kendi en kötü ücreti, servisin günlüğünden sayılır — `ETHEREUM_FUEL_MAX_DAILY_ETH`'i aşamaz. **Boş = hiç yakıt gönderilmez: Ethereum sweep'leri ve sweep öncesi iadeler `FUEL_REQUIRED` ile bekler** (satır `PENDING`, `FAILED` olmaz); tavana takılan yakıt `FUEL_LIMIT_REACHED` ile bekler. Önerilen değerler §C.3 |
| `ETHEREUM_DEPOSIT_REFUND_DAILY_LIMIT_USDT` | Ethereum servisi | **T172b — TRON satırının eşi** (`.env.example` **100**). Sayım işlem günlüğünden yapılır (ayrı defter yok). Boş = depozit iadesi bekler; bozuk değerle servis **açılmaz** (`INVALID_CONFIG`). Sıcak cüzdan iadesi (sweep sonrası) bu tavana değil sıcak cüzdan tavanına girer. Backend'deki `blockchain.ethereum.deposit_refund_daily_limit_usdt` (T169a) ile aynı değer (§D) |
| `ETHEREUM_TX_JOURNAL_DIR` + volume `skinora-ethereum-tx-journal` | Ethereum servisi | **T152 — imzalanan her işlemin kaydı (08 §3.7.6).** Compose yolu sabit verir (`/var/lib/skinora-ethereum/tx-journal`) ve adlandırılmış volume bağlar. Dizin yazılamıyorsa ya da bir kayıt okunamıyorsa servis **açılmaz** (`TX_JOURNAL_UNAVAILABLE` / `TX_JOURNAL_CORRUPT`). Çift ödemeyi imkânsız kılan kayıt budur: **silmeyin**, veritabanıyla birlikte yedekleyin (§D "Ethereum gönderim günlüğü") |
| `ETHEREUM_JOURNAL_ACKNOWLEDGED_NONCES` | Ethereum servisi | **T152 düzeltme turu 2 — varsayılan boş; yalnız §D adım 7 ile doldurulur.** Biçim `0xadres:nonce[,0xadres:nonce]`: "bu hesabın zinciri bu nonce'a kadar hesaplandı". Hesabın zincirdeki nonce'u günlüğün bildiğinin ilerisindeyse servis o hesaptan imza atmaz (`JOURNAL_BEHIND_CHAIN`); bu değer, operatör inceledikten sonra durmayı kaldırır. Bozuk değerle servis **açılmaz** (`INVALID_CONFIG`). Değer hesabın o anki zincir nonce'undan (`pending` dahil) **büyükse** (yazım hatası, ör. 10 yerine 1000) servis onu **yok sayar** — durma kalkmaz, `ethereum-journal-ack-ahead-of-chain` alarmı çalar (yönetici kararı, T152 doğrulaması). İş bitince satırı boşaltmak gerekmez (değer yalnız o nonce'a kadarını kapsar; sonraki yabancı kullanım yine durdurur) |
| `ETHEREUM_FEE_CAP_WAIT_ALARM_SECONDS` (+ `ETHEREUM_FEE_BUMP_AFTER_SECONDS`) | Ethereum servisi | **T152.** Tavan ya da ETH kuru yüzünden imzalanmamış ya da imzalanıp bloğa girmemiş bir gönderim bu kadar beklerse `ethereum-transfer-wait` alarmı (varsayılan 10.800 sn = 3 sa; 08 §3.7.7). Backend'deki `blockchain.ethereum.fee_cap_wait_alarm_minutes` ile parite §D. Sıradaki gönderim 300 sn içinde bloğa girmezse aynı nonce ile ücret artırılır |
| `ETHEREUM_FUEL_WALLET_MIN_ETH` / `ETHEREUM_HOT_WALLET_MIN_ETH` (+ `ETHEREUM_WALLET_BALANCE_INTERVAL_MS`) | Ethereum servisi | **T153 — yakıt ve sıcak cüzdanın ETH tabanı** (varsayılan **0,06** ETH, T142; 08 §3.7.5). Servis iki cüzdanın ETH bakiyesini 5 dk'da bir (300.000 ms) okur ve `skinora_ethereum_wallet_eth_balance{wallet}` ile tabanı `skinora_ethereum_wallet_eth_floor{wallet}` yan yana yayımlar; bakiye tabanın altına inince `ethereum-wallet-eth-low` alarmı (§D adım 8). Anahtarı bağlanmamış cüzdan okunmaz. Backend'deki `blockchain.ethereum.fuel_wallet_eth_balance_minimum` / `hot_wallet_eth_balance_minimum` ile parite §D. Bozuk değer (sıfır, eksi, 18'den fazla ondalık) servisi **açmaz** (`INVALID_CONFIG`) |
| `ETHEREUM_MONITOR_RESTART_LOOKBACK_BLOCKS` | Ethereum servisi | **T151.** Varsayılan **7.200** blok (≈ 24 sa). **T158'den beri yalnız başlangıç bloğu bilinmeyen (T158 öncesi ayrılmış) depozitler için geçerlidir:** backend her yeni Ethereum depozitinin türetildiği andaki `finalized` bloğu (`PaymentAddresses.MonitorFromBlock`) saklar ve her izleme başlatmasında gönderir; servis o depoziti o bloktan itibaren okur, kesinti ne kadar uzun olursa olsun (§J.3). Başlangıç bloğu olmayan depozit eski kurala bağlıdır: servis yeniden başladıktan sonraki 5 dakikada backend'in yeniden kurduğu (ya da HOLDING / post-cancel) depozit bu kadar geri okunur; taze PAYMENT depoziti bakiyesi sıfırsa geri okunmaz. Böyle depozitler varken servis bundan uzun kapalı kaldıysa değeri kesinti süresini kapsayacak kadar büyütüp servisi yeniden başlatın (08 §3.7.4 "İmleç") |
| `ETHEREUM_RECONCILIATION_INTERVAL_MS` / `ETHEREUM_RECONCILIATION_CU_PER_SECOND` / `ETHEREUM_RECONCILIATION_MAX_FINALIZED_AGE_SECONDS` | Ethereum servisi | **T151.** Bakiye mutabakatı **6 saatte bir** (21.600.000 ms; T180, proje sahibi kararı — önceden 3.600.000). **Sunucu `.env`'inde eski değer yazılıysa yeni varsayılanı ezer: orada da değiştirin (§K.10).** Atlanan tur 1 saat sonra yeniden denenir. Okumalar **200** CU/s ile tempolu (Alchemy Free sınırı 300 CU/s — bunu aşmayın, tarayıcıya pay kalsın); `finalized` **1.500 sn**'den (25 dk) eskiyse tur atlanır (arşiv derinliği). Alarmlar: `ethereum-deposit-balance-mismatch` (critical — bir transfer kaçmış olabilir), `ethereum-deposit-native-eth` (warning — depozite yakıt olmayan ETH geldi, otomatik iade yok), `ethereum-reconciliation-stale` (warning — 2,5 aralık, yani 15 saat tur yok), `ethereum-usdt-status` (critical — USDT ücret/durdurma/kullanımdan kaldırma anahtarı açık; servis `acceptsPayments=false` yayınlar, backend Ethereum'u yeni işlemlere kapatır) |
| `ETHEREUM_RPC_MONTHLY_CU_BUDGET` | Ethereum servisi | **T180.** Birincil RPC sağlayıcısının aylık planı, compute unit (CU) olarak. Varsayılan **30.000.000** = Alchemy ücretsiz planı (proje sahibi kararı, 2026-12-27). `ethereum-quota-projection` alarmı servisin kendi saydığı kullanımı buna böler (%80 → uyarı). **Deneme yayını ile canlı aynı sağlayıcı hesabını kullanıyorsa her birine kendi payını yazın** (toplamları 30 M): sayaç yalnız kendi ortamını görür. Pozitif tam sayı değilse servis açılmaz. Hesap 08 §11.6 |
| `secrets/ethereum_webhook_secret.txt` (T171a — eskiden `WEBHOOK_SECRET` (Ethereum servisi) / `Webhook__EthereumSharedSecret` (backend)) | ikisi, aynı dosya | **T151'den itibaren zorunlu.** Boşsa servis açılır ama ödemeyi bildiremez: `/health` `acceptsPayments: false` (`WEBHOOK_SECRET_MISSING`) ve backend Ethereum'u `supportedNetworks`'e almaz. İki taraf aynı değeri taşır, TRON'un sırrından farklı olmalı (T148) |
| ~~`ETHEREUM_WEBHOOK_SECRET`~~ → `secrets/ethereum_webhook_secret.txt` | backend + Ethereum servisi (servis T151'den itibaren imzalar) | **T148 — Ethereum servisinin kendi webhook HMAC sırrı (`Webhook__EthereumSharedSecret`).** T171a'dan beri Docker secret (§L.9); doluysa ≥ 32 karakter. Boş = hiçbir webhook Ethereum adına doğrulanamaz. **TRON'un `BLOCKCHAIN_WEBHOOK_SECRET`'ından farklı olmak zorunda** — aynı verilirse backend **açılmaz** (`OptionsValidationException`, mesaj iki ayarı adlandırır; T148 düzeltme turu 1). Backend, gövdedeki `network`'ü imzalayan sırrın ağıyla karşılaştırır: bir servisin sırrı başka ağın adına webhook üretemez |
| `ETHEREUM_USDT_CONTRACT` / `ETHEREUM_USDC_CONTRACT` | backend + Ethereum servisi | **T148 — Ethereum'un token kontratları (`EthereumStablecoinContracts__*`).** Boş = Ethereum mainnet USDT `0xdac17f…1ec7` / USDC `0xa0b869…eb48`. Sepolia'da T159'un kurduğu USDT kopyası yazılır; Ethereum servisinin izlediği adresle aynı olmalı (TRON'daki `TRON_*_CONTRACT` kuralının eşi) |
| `ETHEREUM_HOT_WALLET_ADDRESS` / `ETHEREUM_COLD_WALLET_ADDRESS` | backend + Ethereum servisi | **T148 — Ethereum'un sıcak/soğuk cüzdan adresi** (TRON'un `HOT/COLD_WALLET_ADDRESS` kuralının eşi; her ağın çifti ayrıdır, 05 §3.3a). `0x` + 40 hex; karışık harfli değer geçerli EIP-55 sağlaması taşımalı, yoksa backend açılmaz. Boş = Ethereum depozitleri sweep kuyruğuna girmez, Ethereum mutabakatının sıcak/soğuk kapsamı atlanır. Panelde `blockchain.ethereum.{hot,cold}_wallet_address` olarak salt okunur görünür |
| `OUTBOUND_PENDING_ROWS_ALARM_THRESHOLD` (`OutboundQueueAlarm__PendingRowsThreshold`) | backend | **T158 (a).** Bir ağda bu sayıdan fazla `PENDING` giden satır (payout, iade, sweep) 15 dk boyunca beklerse `outbound-transfer-backlog` alarmı. Varsayılan **25** (bir gönderim partisinden — ağ başına dakikada 20 satır — fazlası). Sıfır ya da eksi değer varsayılana düşer. Backend `skinora_backend_outbound_pending_rows_alarm_threshold{network}` olarak yayımlar; kural ona böler (§J.2) |
| `PAYMENT_ADDRESS_MIN_NEXT_INDEX_TRON` / `_ETHEREUM` (`PaymentAddresses__MinimumNextIndex__<AĞ>`) | backend | **T172a ⚠ PARA — yalnız veritabanı geri yüklendikten sonra.** Ağ başına bir sonraki depozit HD indeksinin tabanı: sonraki indeks = `max(MAX(HdWalletIndex) + 1, taban)`. Olağan işletimde **0** (taban yok). Taban yalnız yükseltir — mevcut en büyük indeksin altındaki ya da ona eşit değer etkisizdir, yeniden kullanım üretemez. **Değer yalnız rakamdır** (ayraçsız: `11000`; `11.000` / `11,000` / `1e4` / boşluklu / işaretli ya da 2147483647'den büyük değer **hatadır**) — hatalı değer ya da bilinmeyen ağ adı backend'i **açmaz** (fail-fast; T172a doğrulama F1: önceden bu değerler sessizce "taban yok" sayılıyordu). Boş = taban yok. Açılışta log'a ağ başına etkin taban yazılır: `Deposit index floor at start-up: TRON = …, ETHEREUM = …`. Doldurma kuralı §N.8 (b) |
| `secrets/telegram_bot_token.txt` (T171a — eskiden `TELEGRAM_BOT_TOKEN`) / `TELEGRAM_CHAT_ID` / `ALERT_EMAIL_TO` | monitoring (Grafana) + backend (token) | Alert kanalı — **ayrıca Grafana'nın açılması için zorunlu** (boş token dosyası Grafana'yı açmaz; geliştirmede yer tutucu yazın). `contactpoints.yml` bir Telegram kanalı tanımlar; Grafana provisioning'inde koşul yoktur, tanımlı kanal doğrulanamazsa Grafana startup'ta abort eder ve container crash-loop'a girer. Değerler `skinora-grafana-provisioning` render adımıyla yerine konur (§G.6) |

> **Deploy sırası — blockchain servisi backend'le birlikte ya da ondan önce (T148).** T148'den itibaren servis her webhook'a `network` yazar, backend her isteğe `network` yazar. İki tarafın da eski karşı tarafla çalışma yolu var ama dar: backend `network`'süz webhook'u **yalnız TRON'un sırrıyla imzalanmışsa** TRON sayar (açıkça yazılmış yanlış değer yine reddedilir), servis de `network`'süz isteği kabul eder. Yine de backend ile `sidecar-blockchain` imajını **aynı deploy'da** (ya da önce servisi) güncelleyin: servisin 4xx'i kalıcı saydığı webhook'lar yeniden gönderilmez, iki tarafın sürümlerinin ayrı kalması elle kurtarma gerektiren bir ödeme olayı kaybına yol açabilir. Ethereum servisi (T150) baştan `network` yazar; onun için bu istisna yoktur.

> **Ethereum servisi — ETH/USDT kuru dışarıdan alınır (T154; T154 doğrulaması).** Servis kuru anahtarsız iki kaynaktan okur: Binance `https://api.binance.com/api/v3/avgPrice?symbol=ETHUSDT` ve CoinGecko `https://api.coingecko.com/api/v3/simple/price` (08 §3.7.7 md. 5). **Açılışta iki kaynağın %2 içinde uyuşması şarttır** (yönetici kararı ⚠) ve ±%20'lik tek kaynak kontrolünün tabanı yalnız iki kaynağın uyuştuğu fiyatla ilerler. Binance bazı bölgelerden ve bulut sağlayıcılarından erişimi **HTTP 451** (bölge engeli) ile reddeder; üretim sunucusu böyle bir yerdeyse servis açıldığından beri hiç fiyat kabul edemez — `ETH_PRICE_UNAVAILABLE`: Ethereum iadesinde ücret tahmini yerine statik yedek kesilir, tavan kur istediği için sweep ve payout bekler. Bu durum bir kesinti gibi geçici değildir, sunucunun konumundan gelir ve kendiliğinden düzelmez. Deploy öncesi üretim sunucusundan `bash scripts/probe-eth-price-sources.sh` koşun (T158 (e); §J.1 adım 4): iki ucu servisin kurallarıyla dener ve 451 / 403 / 429 / cevapsızlık durumunu adlandırır; çıkış 0 olmalıdır. 451 / 403 dönerse Ethereum ağını açmadan önce karar gerekir (başka çıkış noktası ya da kaynak değişikliği — kod değişikliği ister). Servisin log'unda `Binance ETHUSDT quote rejected` (`HTTP 451`) satırı aynı durumu gösterir. Probun kendisi T158'in kabul kriteridir (11 T158 (e)).

---

## C. Production'da ayarlanması önerilen SystemSetting'ler

Seed default'u `NONE`/varsayılan ile açılır ama set edilmezse ilgili kapsam **çalışmaz** (warn log ile atlanır, fail-fast DEĞİL).

> **⚠ Bunlar `SKINORA_SETTING_*` env ile set EDİLEMEZ — yalnızca admin UI'dan.** (Platformun iki cüzdan adresi 2026-09-16'da bu listeden çıktı: artık `HOT_WALLET_ADDRESS` / `COLD_WALLET_ADDRESS` ortam değişkenidir, §B.) Aşağıdaki sekiz satırın hepsi `SystemSettingSeed`'de `Default(...)` ile, yani `IsConfigured = true` olarak gelir. `SettingsBootstrapService` yalnız `IsConfigured = false` satırları env'den hydrate eder ve configured bir satırı **asla** override etmez (06 §8.9 güvenlik klozu). §A'daki 19 satır `Unconfigured(...)` olduğu için env yolu yalnız orada çalışır. (Doğrulandı 2026-07-29 — `SystemSettingSeed.cs`'te tam 19 `Unconfigured` satırı var.)

| Key | Default | Set edilmezse |
|---|---|---|
| `auth.banned_countries` (ülke ekleme sırası §T) | **IR,KP,CU,MM** (T169) | Varsayılan FATF eylem çağrısı listesi + Küba (proje sahibi kararı 2026-10-21). `NONE` yapılırsa geo-block uygulanmaz (02 §21.1). Ülke tünelden sonra `CF-IPCountry`'den okunur (T166) |
| `multi_account.exchange_addresses` | NONE | Çoklu-hesap kontrolünde exchange adres allowlist'i boş |
| `price_deviation_threshold` | 1.0 (= %100) | Seed default'la PRICE_DEVIATION fraud kuralı pratikte hiç ateşlemez (WP4a bilinçli geniş default). Prod'da daraltılmalı (02 §14.4) — **aşağıdaki `SteamMarket__Provider` ile birlikte** anlamlı olur |
| `delivery.inventory_evidence_auto_release_enabled` | `false` | **Launch'ta bilinçli olarak `false` kalır** — envanter kanıtı kaydedilir ve gösterilir ama parayı tek başına serbest bırakmaz. Açma prosedürü §H'de; alıcının kendi onayı bundan etkilenmez (T125, 02 §9.2). **T172g:** kapı yalnız eski sayım yolunu tutar; iz yolu (`SELLER_ASSET_GONE ∧ BUYER_TRACE_SEEN`) kapıyı beklemez (§H.5) |
| `outbound.auto_send_enabled` | `false` | **Test boyunca ve açılışta bilinçli olarak `false` kalır** — her satıcı ödemesi ve alıcı iadesi admin onayı bekler (07 §9.35, S22 paneli); sweep beklemez. Açma prosedürü §M (T169, 11 T175) |
| `settlement.reversal_auto_refund_enabled` | `false` | **Launch'ta bilinçli olarak `false` kalır** — mutabakat sonu kontrolü geri alma imzası bulursa admin'e eskale eder, otomatik iade + fraud flag uygulamaz. Açma prosedürü §I'de (T129, 02 §4.5.1) |
| `payout_settlement_days` | `7` | **T172g (sahip kararı 2026-12-08): seed 8 → 7.** Değer, teklif listesinin sık okunmaya başladığı andır (güvenlik artık bağlam 2'de iki görüş kuralındadır — §H.5, §I.6); 8'in marj günü bir şey korumaz. **7'nin altına inilemez** — validator reddeder (02 §16.2). Migration değeri yalnız hâlâ eski varsayılan (8) ise çeker; elle değiştirilmiş değer korunur |
| `settlement.unprotected_second_sighting_minutes` | `10` | **(T172g, seed 84; T172r: 60 → 10 — kurulumda migration yalnız hâlâ `60` olan satırı taşır, elle değiştirilmiş değer kalır)** İzin korumasız bağlamda (2) iki ayrı okuması arasındaki en kısa süre. Büyütmek ödemeyi geciktirir, güvenliği artırır; 0 ya da geçersiz değer **varsayılana (10) düşer**, asla "tek görüş yeter"e değil. 10'un altına indirilmez: iki görüşün arası, sınırda başlatılan bir geri almanın geç görünmesine karşı tek paydır (§H.5). Anormal okumanın teyidi de bu süreyi kullanır |
| `settlement.trace_read_interval_minutes` | `15` | **(T172g, seed 85)** Mutabakat penceresindeki her işlemin alıcı teklif listesi kaç dakikada bir okunur — sık okuma penceresinin dışında (T172r; §I.6 "Okuma sıklığı"). Her okuma platform hesabının kuyruğundan 2 istek harcar (dakikada 12 istek, 08 §2.6 — ~50–100 eşzamanlı işlem tavanı tahmini); kısaltmak 429 riskini artırır |
| `settlement.protection_overdue_hours` | `48` | **(T172g, seed 86)** Mutabakat `PayoutEligibleAt`'ten bu kadar saat sonra hâlâ doğrulanmadıysa admin'e bir kez düşer (`SETTLEMENT_PROTECTION_OVERDUE`, §I.6 "Bekleme tavanı") — nedeni ne olursa olsun (16'da bekleme, ikinci görüş, dönüşümlü anomali). Ödeme parkta kalır |
| `settlement.unreadable_escalation_hours` | `48` | Mutabakat kontrolü envanter okunamadığı için sonuca varamadığında admin'e ne kadar sonra düşeceği. Kısaltmak admin kuyruğunu şişirir, uzatmak satıcının ödemesini geciktirir — ödeme her iki hâlde de parkta kalır (03 §2.4) |

### C.3 Gönderim tavanları ve platform adresleri (SystemSetting değil)

> **Owner kararı 2026-09-16/17.** Platformun kendi adresleri ve giden transferlerin tutar tavanları imzalayan servisin yapılandırmasıdır; panelden değiştirilemezler (panelde salt okunur görünürler, 07 §9.8).

**Tavanları boyutlandır:**

1. **Tek gönderim tavanı** = platformun izin verdiği en büyük işlem tutarı (`max_transaction_amount`, §A satır 8). Payout bundan büyük olamaz; büyükse hesap hatasıdır.
2. **Günlük çıkış tavanı** = beklenen günlük ödeme hacmi × 3. Üç kat, yoğun bir günün ödemelerini ertesi güne itmeden bırakırken ele geçirilmiş bir backend'in bir günde çıkarabileceği tutarı sınırlar.
3. Tavan aşılırsa gönderim kalıcı reddedilir ve mevcut "gönderim başarısız" alarmı admin'e gider. Soğuk cüzdana konsolidasyon günlük tavana **sayılmaz** (hedefi sabittir).
4. **Ethereum yakıt tavanı (T153) farklıdır:** aşılırsa yakıt gönderilmez ve sweep / iade **bekler** (`FUEL_LIMIT_REACHED`, satır `PENDING`) — reddedilseydi satır `FAILED` olur, yeni kimlikle yeniden açılır ve depozit ikinci kez yakıtlanırdı. Günlük tavan son 24 saatin yakıtını servisin günlüğünden sayar; saat ilerledikçe kendiliğinden açılır. Tek yakıt tavanı ETH fiyatı çok düşerse (tavan ETH cinsinden büyür) yetmeyebilir — o zaman değeri yükseltip servisi yeniden başlatın.
5. **Depozitten iade tavanı (T172b) de bekletir, reddetmez:** iade parayı depozitten çıkarır, sıcak cüzdan tavanı (madde 2) onu görmez. Servis kendi 24 saatlik sayımını tutar; aşan iade `PENDING` bekler (deneme hakkı harcanmaz), pencere boşalınca kendiliğinden gider. **Tavandan büyük tek bir iade kendi başına hiç geçmez** — işlem tutarı 10–2.900 $ olduğu için 100 $'dan büyük her iade operatör kararı ister (§D "Depozitten iade tavanı — imza servisi").

```bash
# T169 (öneriyle kaydedildi — ⚠, mainnet öncesi sahibe yeniden sorulur):
# tek = en büyük iade (2.900 × 1,02 + ağ ücreti satırı ≈ 2.961) → 3000;
# günlük = en büyük üç satış → 9000 (madde 2'nin formülü 20 × 100 × 3 = 6.000
# aynı gün üç 2.900'lük satışta üçüncü payout'u FAILED yapardı).
MAX_SINGLE_TRANSFER_USDT=3000
MAX_DAILY_OUTFLOW_USDT=9000
# Ethereum servisinin kendi tavanları (T152) — aynı kural, ağ başına ayrı değer
ETHEREUM_MAX_SINGLE_TRANSFER_USDT=3000
ETHEREUM_MAX_DAILY_OUTFLOW_USDT=9000
# T172b (proje sahibi kararı 2026-10-23) — imza servislerinin depozitten iade
# 24 saatlik tavanı, ağ başına; backend'deki T169a ayarıyla aynı değer.
DEPOSIT_REFUND_DAILY_LIMIT_USDT=100
ETHEREUM_DEPOSIT_REFUND_DAILY_LIMIT_USDT=100
# Ethereum yakıt tavanları (T153) — ETH cinsinden. Tavanda bir sweep yakıtı
# bugün ~0,000145 ETH (0,50 $ × 46.201 / 67.201 ÷ ETH fiyatı); 0,001 ETH, ETH
# ~344 $'a düşene kadar tek yakıta yeter. Günlük: en yoğun gün ~30 gönderim ×
# ETH 500 $'daki tavan yakıtı (~0,000687) ≈ 0,02 ETH. Günlük toplam yakıt
# işleminin kendi ücretini de sayar (T153 doğrulaması): ETH 500 $'da en kötü
# hâlde yakıt + ücreti ≤ 0,50 $ ≈ 0,001 ETH → 0,02 ETH ~20 yakıt; aşan gün
# FUEL_LIMIT_REACHED ile bekler (para kaybı değil), gerekirse değeri yükseltin.
ETHEREUM_FUEL_MAX_SINGLE_ETH=0.001
ETHEREUM_FUEL_MAX_DAILY_ETH=0.02
```

**Adres değiştirme yordamı** (sıcak ya da soğuk cüzdan taşınıyorsa; **token kontratı değişiyorsa** da 0. adım uygulanır):

0. **Önce açık giden satırlar (T179, ⚠ PARA).** Sonucu belirsiz bir satır eski cüzdandan çıkmış olabilir. Cüzdan değişince "gitmedi" kanıtı yanlış hesapta aranırsa aynı satır ikinci kez ödenir. Bu yüzden değişiklikten **önce**:
   1. Ağın yoldaki toplamalarının (`SWEEP`, `REFUND_FEE_SWEEP`; `PENDING` ya da `DETECTED`) bitmesini bekleyin. Satır eski sıcak cüzdana yazılmıştır; servis yeni adresle onu `DESTINATION_NOT_ALLOWED` ile reddeder.
   2. Ayarlar → `outbound.dispatch_paused` = `true`; **en az 300 saniye** bekleyin (süren istek kesilmez).
   3. §S.1'i koşun. O ağda `UNKNOWN_OUTCOME` satırı varsa **eski** adres hâlâ ayardayken §S.3–S.5 ile sonuca bağlayın. Liste o ağ için boşalmadan adres değişmez. Bağlanamayan satır varsa proje sahibine sorulur.
   4. Eski adresi saklayın: §S.3'te daha sonra da aranır.
   5. Damgasız `PENDING` satırlara dokunulmaz; yeni cüzdandan gider. `FAILED` ödeme ve iadeler sonra da açılabilir: araç ağın bilinen bütün sıcak cüzdanlarında arar. **`FAILED` toplama (`SWEEP`, `REFUND_FEE_SWEEP`) sonra açılamaz:** eski sıcak cüzdana yazılıdır, servis `DESTINATION_NOT_ALLOWED` der ve para depozitte kalır. Bunları eski adres ayardayken §S.6 ile çözün.
   6. Aşağıdaki 3. adım doğrulanınca `outbound.dispatch_paused` = `false`.

   **`HOT_WALLET_MISMATCH`** (servis cevabı; satır `PENDING` bekler, imza yok): backend ile imza servisi farklı sıcak cüzdan tanıyor — 2. adımı birlikte yapın. İkisi aynıysa satırın ilk denemesi **eski** cüzdandan yapılmıştır. TRON'da sonucu belirsizdir: §S. Ethereum'da servis önce eski hesabın nonce'larını denetler: temizse satır sonraki turda yeni cüzdandan kendiliğinden gider; birkaç tur sonra hâlâ bekliyorsa §S.

   **TRON'da alarmı (T226, ⚠ PARA):** `admin-money-alarm-raised`, `kind="tron-hot-wallet-mismatch"`; ilk redde çalar. Yapılacaklar: (a) backend ile TRON servisinin `HOT_WALLET_ADDRESS` değerini karşılaştırın; farklıysa doğrusunu ikisine de yazıp **ikisini birlikte** yeniden başlatın, satırlar sonraki turda kendiliğinden gider. (b) Aynıysa §S'yi izleyin. Alarm son redden bir saat sonra söner. Ethereum'da aynı bekleyişi `outbound-transfer-stuck` gösterir.
1. `.env`'de `HOT_WALLET_ADDRESS` / `COLD_WALLET_ADDRESS` değerini değiştir.
2. **Backend ve blockchain sidecar'ı birlikte** yeniden başlat. Yalnız birini başlatmak sweep'i `DESTINATION_NOT_ALLOWED` ile durdurur — para yanlış adrese gitmez ama kuyruk birikir.
3. `GET /api/v1/admin/settings` çıktısında iki satırın yeni değeri gösterdiğini doğrula (`isEditable: false`).
4. Sıcak cüzdan değiştiyse mutabakat beklentisi de değişir: yeni adres eski bakiyeyi taşımıyorsa ilk `reconciliation` turu uyuşmazlık yazar; taşıma tamamlanana kadar beklenir.
5. **Göndereni boş eski satıcı ödemeleri (T172c, ⚠ PARA).** T172c'den önce gönderilmiş (ya da sıcak cüzdan adresi tanımsızken gönderilmiş) `SELLER_PAYOUT` satırlarının `FromAddress`'i boştur; mutabakat bu `CONFIRMED` satırları **o anki** sıcak cüzdan adresinin çıkışı sayar. Adres değişince bu satırlar yeni adresin beklenen bakiyesinden düşülür ve toplamları kadar **kalıcı, yanlış bir uyuşmazlık** doğar (yön ihtiyatlı: alarm fazla çalar, kayıp gizlenmez). Bunu önlemek için **adımı 1'den önce**, eski adres hâlâ geçerliyken, o ağın bu satırlarına eski adresi yaz:
   - Önce say: `SELECT COUNT(*) FROM BlockchainTransactions WHERE Type = 'SELLER_PAYOUT' AND Status = 'CONFIRMED' AND Network = '<AĞ>' AND FromAddress = '';` — sonucu not et (beklenen sayı).
   - Sonra tek işlemde doldur, sayı tutmazsa geri al: `BEGIN TRAN; UPDATE BlockchainTransactions SET FromAddress = '<ESKİ ADRES, kanonik>' WHERE Type = 'SELLER_PAYOUT' AND Status = 'CONFIRMED' AND Network = '<AĞ>' AND FromAddress = ''; IF @@ROWCOUNT <> <beklenen> ROLLBACK ELSE COMMIT;`
   - Kanonik biçim: Ethereum adresi küçük harf `0x…`, TRON base58 olduğu gibi (06 §1.4). Kolon adı/enum biçimini çalıştırmadan önce şemadan doğrula; canlı ön kontrol kuralı (önce sayan SELECT, sonra beklenen satır sayısı kontrollü tek işlem) geçerlidir.
   - Gerçek ağ DB'si temiz başladıysa (T172c'den sonra) göndereni boş ödeme yalnız adres tanımsızken gönderilmiş olabilir; sayım 0 ise bu adım atlanır.

### C.1 PRICE_DEVIATION için uygulama config'i (SystemSetting değil)

Fraud PRICE_DEVIATION kuralının kod yolu tamdır (WP4a: `IMarketPriceProvider` → `PriceServiceMarketPriceProvider` → `IPriceService` → `ISteamMarketPriceClient`), ancak **fiyat kaynağı varsayılan olarak kapalıdır**: `Program.cs` yalnız `SteamMarket:Provider == "steam-market"` iken gerçek HTTP istemcisini kaydeder; aksi halde `LoggingSteamMarketPriceClient` her çağrıda `NoPrice()` döner ve kural fail-open davranır (08 §7.4). Bu, taze checkout / CI'ın kazara `steamcommunity.com`'a çıkmasını engellemek için bilinçli bir default'tur.

| Env var | Default | Prod'da |
|---|---|---|
| `SteamMarket__Provider` | `logging` | PRICE_DEVIATION isteniyorsa **`steam-market`** yapılmalı; aksi halde kural sessiz kalır |
| `SteamMarket__BaseUrl` | `https://steamcommunity.com` | Değiştirmeye gerek yok |
| `SteamMarket__RateLimitPerMinute` | 20 | Steam Market rate-limit penceresi (08 §7.2) |
| `SteamMarket__TimeoutSeconds` | 10 | HTTP timeout |
| `SteamMarket__FreshTtlHours` / `SteamMarket__StaleTtlHours` | 24 / 48 | Fiyat cache TTL'leri (08 §7.3) |

> **Kontrol:** `Provider=logging` bırakılırsa işlem oluşturmada `MarketPriceAtCreation` null kalır, PRICE_DEVIATION flag'i üretilmez ve admin flag kuyruğunda bu tip hiç görünmez. Bu, deploy'un **bilinçli** bir kararı olmalıdır.

> **Doğrulama — backend açılış log'u (WP1/T81).** Bu iki ayarın birlikte doğru olup olmadığı artık tahmin edilmiyor: backend her açılışta verdict'i basar. Kesin olarak birini göreceksiniz:
>
> ```
> PRICE_DEVIATION rule ACTIVE — SteamMarket:Provider=steam-market, price_deviation_threshold=0.3 (30% deviation flags a transaction).
> ```
>
> ```
> PRICE_DEVIATION rule INEFFECTIVE — it will never flag a transaction. Price source: NO PRICE (logging stub, fail-open) ...
> ```
>
> `INEFFECTIVE` bir hata değildir — fail-open bir deploy geçerli bir tercihtir (yukarıdaki kontrol) — ama **sessiz** olmamalıdır. Bu satır `ForwardedHeadersNotRegistered` dersinin fraud config'e uygulanmış hâlidir: varsayılan duruşta etkisiz kalan bir kontrolün bunu açılışta söylemesi gerekir, yoksa fark etmenin tek yolu "hiçbir şey flaglenmemiş" olduğunu bir gün fark etmektir. Kontrol komutu:
>
> ```bash
> docker logs skinora-backend 2>&1 | grep "PRICE_DEVIATION rule"
> ```

### C.2 Enerji kilidi ve kilit hesabı (hibrit enerji kararı — SystemSetting değil) — **UYKUDA (F8, T141)**

> **Bu bölüm uykudadır — kurulumda UYGULANMAZ (öneriyle kaydedildi — ⚠) (2026-10-17; 11 §F8).** Hibrit kararın (2026-09-16) yerini 11 §F8 **K4/K8** aldı: TRON'da sweep ücretini alıcı ("TRON ağ ücreti" satırı, kabul anında sabitlenir), payout ücretini satıcı öder (02 §4.6–§4.7, 08 §3.1a). Platformun TRX kilitleyerek ücreti düşürmesine gerek kalmaz ve ~35 bin $ TRX'in 14 gün çözülemeyecek şekilde bağlanması önlenir. Kilit kodu silinmedi; açık bir kapama anahtarının arkasında **varsayılan kapalı** durur ve kullanılmazsa sonra kaldırılır. **Anahtar (T149): `ENERGY_STAKING_ENABLED`** — yalnız blockchain servisine gider, compose varsayılanı `false`. Kapalıyken servis kilidi hiç okumaz, devretmez, `STAKE_ACCOUNT_ADDRESS` / `STAKE_ACCOUNT_PERMISSION_ID`'yi yok sayar (doğrulamaz da) ve her depozit transferi yakar; açılış log'u `Energy delegation: OFF (ENERGY_STAKING_ENABLED is not true)` yazar — kurulumdan sonra bu satırı kontrol edin. Yalnız `true` / `false` / boş kabul edilir; başka bir değer (`1`, `yes`, yazım hatası) servisi açılışta durdurur. Kilidi yeniden açmak = `.env`'de `ENERGY_STAKING_ENABLED=true` + aşağıdaki adımlar + servisin yeniden başlatılması; TRON ağ ücreti satırı yine yakma yolunu fiyatladığı için açılırsa satır yeniden ele alınır (08 §3.1a). Aşağıdaki adımlar yalnız proje sahibi kilidi yeniden açmaya karar verirse geçerlidir; o durumda backlog `StakeAccountUnmonitored` (kilit hesabı bakiyesi alarmı) kilit açılmadan önce kapatılır.

> **Proje sahibi kararı (2026-09-16): HİBRİT.** Beklenen günlük **taban** satış hacmi kadar TRX ENERGY için kilitlenir; kilidin karşılayamadığı her transfer otomatik yakar. Kilit yapılmazsa hiçbir şey kırılmaz — her sweep ve payout yakma yoluna düşer ve satış başına ~15,2–21,8 TRX harcanır (08 §3.3). Deposit'ten yapılan transferlerde devredilecek miktar **ayar değildir**; sidecar her transfer için güncel orandan hesaplar.
>
> **Proje sahibi kararı (2026-09-17): kilit AYRI BİR HESAPTA durur.** Kilitli TRX, sıcak anahtarın arkasındaki en büyük değerdir (satışların parası T129'dan beri kendi depozit adreslerinde bekler; sıcak cüzdanda biriken komisyondur). Kilit sıcak cüzdanda dururken, anahtarı çalan kişi hesabın izinlerini değiştirip kilidi kendine geçirebilirdi. Artık kilit kendi hesabındadır: **owner anahtarı çevrimdışıdır**, sıcak cüzdanın anahtarı o hesapta yalnız *enerji devret / geri al* yetkisi olan bir active permission ile listelidir. Çalınan sıcak anahtar enerjiyi başka adrese devredebilir (mainnet en fazla ~30 günlük yakma zararı) ama **kilitli TRX'e dokunamaz**: unstake, TRX transferi ve izin değiştirme `SIGERROR "Permission denied"` alır (Nile'da ölçüldü 2026-09-17).

**Kilit miktarını hesapla:**

1. Beklenen günlük taban satış sayısını belirle (`N`). Zirveleri değil, her gün kesin kullanılacak hacmi al — kullanılmayan enerji birikmez, boşa gider.
2. Güncel oranı zincirden oku (hot cüzdan adresiyle):
   ```bash
   curl -s -X POST https://api.trongrid.io/wallet/getaccountresource \
     -H 'Content-Type: application/json' \
     -d '{"address":"<HOT_WALLET_ADDRESS>","visible":true}'
   # oran = TotalEnergyLimit / TotalEnergyWeight   (2026-09-16: ≈ 9,52)
   ```
3. Kilit iki paydan oluşur (proje sahibi kararı 2026-09-18, kalıcı devretme):
   - **Ödeme payı** `P = N × 130.285 ÷ oran` TRX. Payout'u sıcak cüzdan kendisi gönderir ve enerjiyi **kendi havuzundan** kullanır; bu pay adım 8'de sıcak cüzdana kalıcı devredilir. 130.285 = alıcısı token'ı ilk kez alan bir payout (üst sınır); satıcıların çoğu USDT tutuyorsa alt sınır `N × 64.285 ÷ oran`.
   - **Depozit payı** `D = (N + 0,1) × 64.285 ÷ oran` TRX. Sweep ve depozitten yapılan iade için sidecar her transferde anlık devreder, transfer bitince geri alır. Her devretme %10 pay içerir; gönderim işi transferleri sırayla yaptığı için kilitte aynı anda yalnız bir devretmenin payı durur — `+ 0,1` odur. Depozitten iade oranı yüksekse `N`'i o kadar artır.
   - Kilit = `P + D`. Örnek, `N = 5`, oran 9,52: `P = 651.425 ÷ 9,52 ≈ 68.430`, `D = 327.854 ÷ 9,52 ≈ 34.440`, kilit ≈ **102.870 TRX**.

**Kilit hesabını kur (hesap başına bir kez):**

4. **Yeni bir Tron hesabı üret ve owner anahtarını çevrimdışı sakla.** Bu anahtar hiçbir sunucuya, hiçbir konteynere, hiçbir `.env` dosyasına girmez — yalnız kilidi çözmek ya da izni değiştirmek gerektiğinde elle kullanılır. **Hesabı fonla:** kilit (`P + D`, adım 3) + **100 TRX izin güncelleme ücreti** (adım 5 — `getUpdateAccountPermissionFee` = 100.000.000 SUN, mainnet ve Nile'da ölçüldü) + bant kilidi (aşağıda "Bant genişliği") + birkaç TRX serbest tampon. İlk gönderim hesabı açar; açma ücretini gönderen öder.
5. **Sıcak cüzdanın anahtarına yalnız devretme yetkisi veren active permission ekle.** Bu işlem kilit hesabından **100 TRX** alır — bakiye yetmezse zincir reddeder. İşlemi **düğüm API'siyle** kur — TronWeb 5.3.5 ile kurma: `updateAccountPermissions` işlemi zincirde `CONTRACT_VALIDATE_ERROR No contract!` alıyor ve `permissionId` seçeneğini sessizce düşürüyor (2026-09-17'de ölçüldü; iki farklı izin aynı txid'i üretti, yani "reddedilmeli" testleri izin hiç kurulmadığı hâlde geçmiş göründü).
   ```bash
   # owner anahtarıyla imzalanır (çevrimdışı makinede), sonra broadcasthex ile yayınlanır
   curl -s -X POST https://api.trongrid.io/wallet/accountpermissionupdate \
     -H 'Content-Type: application/json' \
     -d '{
       "owner_address": "<STAKE_ACCOUNT_ADDRESS>",
       "owner": {"type":0,"permission_name":"owner","threshold":1,
                 "keys":[{"address":"<STAKE_ACCOUNT_ADDRESS>","weight":1}]},
       "actives": [{"type":2,"permission_name":"energy-delegation","threshold":1,
                    "operations":"0000000000000006000000000000000000000000000000000000000000000000",
                    "keys":[{"address":"<HOT_WALLET_ADDRESS>","weight":1}]}],
       "visible": true
     }'
   # operations = yalnız DelegateResource + UnDelegateResource. Başka hiçbir bit açık değil.
   ```
6. **İzni doğrula — kabul ve ret ayrı ayrı görülmeli.** `getaccount` çıktısında `active_permission` içinde `id: 2` ve yukarıdaki `operations` dizisi görünmeli. Ardından kilit hesabı adına iki işlem kur, ikisinin gövdesine de `"Permission_id": 2` ekle ve **sıcak anahtarla** imzala: bir **devretme** (kabul edilmeli) ve bir **TRX transferi** (`SIGERROR` almalı; mesaj `Permission denied`). Aynı kimlikle bir `unfreezebalancev2` denemesi de `Permission denied` almalı. Retleri de koşmadan izin kurulmuş sayılmaz.
   ```bash
   curl -s -X POST https://api.trongrid.io/wallet/createtransaction \
     -H 'Content-Type: application/json' \
     -d '{"owner_address":"<STAKE_ACCOUNT_ADDRESS>","to_address":"<HOT_WALLET_ADDRESS>",
          "amount":1,"Permission_id":2,"visible":true}'
   # sıcak anahtarla imzala → broadcasttransaction → SIGERROR, "Permission denied"
   ```
   **`Permission_id` vermeden kurulan ret hiçbir şey kanıtlamaz.** Kimlik 0 (owner izni) olur; zincir önce kimliği 0'dan farklı işlemlerde izin kapsamını, sonra imzacıyı denetler (java-tron `TransactionCapsule.checkPermission` → `checkWeight`). Kimliksiz denemede ilk denetim atlanır ve sıcak anahtar owner izninde olmadığı için `"… is not contained of permission"` gelir — active izin "her şeye yetki" diye kurulmuş olsa bile. İznin kapsamını yalnız `Permission denied` gösterir.
7. **Kilit miktarını (`P + D`) bu hesapta** ENERGY için kilitle (Stake 2.0 `freezebalancev2`, kaynak `ENERGY`). Kilit **14 gün** (mainnet) beklemeden çözülemez.
8. **Ödeme payını sıcak cüzdana kalıcı devret** (proje sahibi kararı 2026-09-18). Kilit bu hesaba taşınınca sıcak cüzdanın kendi havuzu boşalır ve her payout 6,43–13,03 TRX yakar; bu adım o havuzu geri doldurur. Bir kez ve **kilitsiz** (`lock: false`) devret — devretme sürekli durur. Sidecar ona dokunmaz: yalnız depozitlere yaptığı devretmeleri geri alır.
   ```bash
   # P_SUN = P × 1.000.000 (TRX → SUN). İmza: kurulum oturumunda owner anahtarıyla (çevrimdışı), ya da
   # gövdeye "Permission_id": 2 eklenip sıcak anahtarla — izin devretmeyi kapsar. Sonra broadcasttransaction.
   curl -s -X POST https://api.trongrid.io/wallet/delegateresource \
     -H 'Content-Type: application/json' \
     -d '{"owner_address":"<STAKE_ACCOUNT_ADDRESS>","receiver_address":"<HOT_WALLET_ADDRESS>",
          "balance":<P_SUN>,"resource":"ENERGY","lock":false,"visible":true}'
   ```
   Doğrula: sıcak cüzdanın `getaccountresource` çıktısında `EnergyLimit` ≈ `P × oran` olmalı. Devredilen enerji alıcının kendi `EnergyLimit`'inde görünür (Nile'da ölçüldü 2026-09-18: 1 TRX için 7.370 → 7.444); payout ve payout ücret tahmini bu havuzu okur.
9. Doğrula — devredilebilir miktar **depozit payına** (`D`) yakın dönmeli; kalıcı devretme bu değerden zaten düşülür:
   ```bash
   curl -s -X POST https://api.trongrid.io/wallet/getcandelegatedmaxsize \
     -H 'Content-Type: application/json' \
     -d '{"owner_address":"<STAKE_ACCOUNT_ADDRESS>","type":1,"visible":true}'
   # {"max_size": <SUN>}   — boş gövde {} = devredilebilir hiçbir şey yok
   ```
10. `.env`'e `ENERGY_STAKING_ENABLED=true` (T149 — kapalıyken aşağıdaki değerler okunmaz) ve **yalnız adresi** yaz: `STAKE_ACCOUNT_ADDRESS=<...>`, `T…` ile başlayan base58 biçiminde (ve izin kimliği 2 değilse `STAKE_ACCOUNT_PERMISSION_ID`). Blockchain sidecar'ı yeniden başlat — iki değişken yalnız o servise gider. Adres geçersizse ya da base58 değilse (`41…` hex biçimi dahil — düğüm okumaları onu reddeder ve kilit 0 görünürdü) ya da izin kimliği 2'den küçük / tam sayı değilse sidecar **açılmaz** ve sebebi logda yazar (`STAKE_ACCOUNT_MISCONFIGURED`). Açıldıysa ilk sweep'i beklemeden doğrula:
   ```bash
   docker logs skinora-blockchain-sidecar 2>&1 | grep "Energy delegation:"
   # delegationOwner ve refundEstimateReadsStakeFrom = kilit hesabı, permissionId = 2 (ya da verdiğin kimlik).
   # Sıcak cüzdan görünüyorsa değişken sidecar'a ulaşmamıştır: her sweep ve iade yakar.
   ```
   Boş bırakılırsa sıcak cüzdan kendi kilidini kullanır — eski düzen: o durumda kilidi (`P + D`) sıcak cüzdanın kendisinde yap, kalıcı devretme gerekmez.
11. İlk sweep'ten sonra sidecar logunda `Deposit transfer resource plan` satırının `kind: "delegate"` olduğunu, ardından `Energy delegation confirmed in a block` geldiğini gör. `Energy delegation broadcast` satırındaki `owner` alanı **kilit hesabının** adresi olmalı; sıcak cüzdanınki görünüyorsa `STAKE_ACCOUNT_ADDRESS` sidecar'a ulaşmamıştır. `kind: "burn"` + `reason: "insufficient-stake"` ise kilit o transfer için yetmemiştir. Plan transferin **tamamı** için yapılır (kontrat sahibinin payı düşülmez) ve devretme %10 pay içerir: mainnet'te bir sweep için o an ~7.430 TRX devredilebilir olmalıdır (64.285 ÷ 9,52 × 1,1). İlk payout'tan sonra makbuza bak (`gettransactioninfobyid`): `receipt.energy_usage` > 0 ve `receipt.energy_fee` 0 olmalı — enerji sıcak cüzdanın havuzundan geldi, TRX yakılmadı. `energy_fee` > 0 ise adım 8 yapılmamış ya da yetmemiştir.

**Transfer çağrısının süresi (backend).** Depozitten yapılan her gönderimde sidecar her adımın bir bloğa girmesini bekler (08 §3.3 "Blok onayı"); bir çağrı olağan durumda ~10–25 sn sürer (Nile ölçümü, hesap açma + yakma: 11,6 sn). Backend bu çağrıya `BlockchainSidecar__TransferTimeoutSeconds` kadar (varsayılan **300**) bekler; sidecar çağrının 150. saniyesinden sonra transfer yayınlamaz. **300'ün altına indirme:** backend sidecar'dan önce vazgeçerse yeniden dener, ilk çağrının yayınladığı transfer kaydedilmez. Logda `TRANSFER_WINDOW_ELAPSED` görmek, zincir okumalarının ya da blokların yavaşladığını gösterir — transfer yayınlanmamıştır, backend bir sonraki denemede baştan başlar.

**`DEPOSIT_TRANSFER_WOULD_REVERT` görürsen.** Sidecar transferi zincirde simüle etti ve transfer düşüyor; hiçbir şey gönderilmedi, hiçbir şey yayınlanmadı. Backend yeniden dener (varsayılan 1, 5, 15 dk — `blockchain.transfer_retry_intervals_minutes`), sonra satır `FAILED` olur ve admin uyarısı gelir. **İadeyi ya da sweep'i elle yeniden başlatmadan önce** depozitin giden TRC-20 transferlerine bak (`GET /v1/accounts/<DEPOZIT>/transactions/trc20?only_from=true`): en olası sebep, önceki bir denemenin token'ı göndermiş ama backend'in bunu kaydedememiş olmasıdır. Transfer oradaysa para yerine ulaşmıştır; yeniden başlatmak ikinci bir iade demektir.

**Bant genişliği — kilit hesabında da BANDWIDTH kilitle (proje sahibi kararı 2026-09-17).** Devretme ve geri alma işlemlerinin ücreti **kilit hesabının** bakiyesinden çıkar, sıcak cüzdanınkinden değil: imza sıcak anahtarla atılsa da işlemin sahibi kilit hesabıdır. Her hesabın günlük ücretsiz bandı 600 bayttır ve **bir devret+geri al çifti bunun 558 baytını yer** (Nile'da ölçüldü 2026-09-18) — yani ücretsiz kota günde ancak tek bir çifte yeter. Ötesinde işlem başına ~0,28 TRX yakılır (ölçülen: devretme 279.000 SUN, geri alma 281.000 SUN).

Boyutlandırma: günlük `N` satış → `2N` işlem × ~280 bayt. `N = 5` için ~2.800 bayt/gün, yani ~2,8 TRX/gün yakma (yılda ~1.000 TRX). Bunun yerine kilit hesabında **BANDWIDTH için** birkaç yüz TRX kilitlemek aynı işlemleri ücretsiz hâle getirir ve kilitlenen TRX geri alınabilir (mainnet 14 gün). Kilitledikten sonra doğrula:

```bash
curl -s -X POST https://api.trongrid.io/wallet/getaccountresource \
  -H 'Content-Type: application/json' \
  -d '{"address":"<STAKE_ACCOUNT_ADDRESS>","visible":true}'
# NetLimit  = kilitten gelen bant (0 ise yalnız ücretsiz 600 bayt var)
# freeNetUsed / freeNetLimit = günün ücretsiz kotası
```

Kilit hesabında yine de küçük bir serbest TRX tamponu bırak: bant kilidi yetmezse işlemler yakmaya düşer ve bakiye biterse **devretme başarısız olur**, akış pahalı yakma yoluna geçer. **Bu bakiyeyi izleyen bir alarm henüz yok** (backlog `StakeAccountUnmonitored`) — launch'a kadar haftada bir elle bak (`getaccount` → `balance`). Sıcak cüzdanın kendi bandı ayrı bir kalemdir — payout ve depozite gönderilen TRX oradan çıkar.

**`SELLER_PAYOUT_DEFERRED` alarmı gelirse.** Bir satıcı ödemesinin gas tahmini fiyatı tüketti ve ödeme üç kez ertelendi (02 §4.7); iş yeniden denemeye devam ediyor — alarmdan sonraki deneme 12 saat sonra, ondan sonrakiler 24 saatte bir. En olası sebep sıcak cüzdanın ödeme enerjisinin bitmesidir: `getaccountresource` ile sıcak cüzdanın `EnergyLimit − EnergyUsed` değerine bak. Gün içindeki ödeme sayısı `N`'i aştıysa enerji 24 saat içinde kendiliğinden yenilenir ve ödeme bir sonraki denemede çıkar; sık tekrarlıyorsa adım 8'deki kalıcı devretmeyi büyüt. İşleme elle dokunmak gerekmez — enerji geri geldiğinde sıradaki deneme ödemeyi kuyruğa alır. **Kilit uykudayken (F8 varsayılanı)** sıcak cüzdanın yenilenen enerjisi yoktur: payout her seferinde yakar (2,29–4,53 $) ve tahmin kendiliğinden düşmez. Satış fiyatı payout ücretinin altında kalan bir TRON işleminde ödeme her denemede yeniden ertelenir; bu, TRON için ayrı en düşük satış tutarı kararına (T169) bağlı açık kalemdir.

**Hacim değişince** 1–3. adımları yeniden koş. Oran ağın toplam kilidiyle oynar; aylık kontrol yeterlidir. Kilidi büyütmek owner anahtarını ister (adım 7). Kalıcı devretmeyi büyütmek ya da küçültmek (adım 8) owner anahtarı olmadan da yapılır: sıcak anahtarın izni devretme ve geri almayı kapsar (`Permission_id: 2`).

---

## D. Sidecar config parity (cadence / sweep) — env otoriter, restart-bound

Aşağıdaki ayarlar **hem** backend SystemSetting **hem** sidecar env olarak yaşar. Sidecar config'i **env-only boot** okur (`sidecar-blockchain/config/index.ts`); backend SystemSetting kopyası **admin görünürlüğü** ve tek-kanonik-kaynak içindir ama **çalışan sidecar'a runtime'da yansımaz**. Bu değerlerin değişimi sidecar env güncellemesi + **sidecar restart** gerektirir.

> **WP14 owner kararı (2026-06-19):** runtime push/pull DEĞİL → env parity + runbook. Runtime propagasyon post-MVP (T74 K1 / T96). MVP'de bu cadence'ler nadiren değişen operasyonel knob'lar; env + restart yeterli.

| Backend SystemSetting | Sidecar env | Default | Anlam |
|---|---|---|---|
| monitoring_post_cancel_24h_polling_seconds | `POST_CANCEL_CADENCE_24H_MS` | 30 sn | İptal sonrası 0-24 saat polling |
| monitoring_post_cancel_7d_polling_seconds | `POST_CANCEL_CADENCE_7D_MS` | 300 sn | 1-7 gün polling |
| monitoring_post_cancel_30d_polling_seconds | `POST_CANCEL_CADENCE_30D_MS` | 3600 sn | 7-30 gün polling |
| blockchain.sweep_trx_fallback_sun | `SWEEP_TRX_FALLBACK_SUN` | 15000000 | Kaynak planı hesaplanamazsa (zincir probu arızası) depozite gönderilen sabit TRX (SUN). Devretme miktarı artık ayar değil, transfer başına hesaplanır (08 §3.3) |
| blockchain.ethereum.finality_stall_alarm_minutes | `ETHEREUM_FINALIZED_STALL_SECONDS` (Ethereum servisi) | 30 dk / 1800 sn | **T150.** `finalized` bloğu bu kadar eskiyse Ethereum servisi sağlıksız ve `ethereum-finalized-stalled` alarmı çalar (08 §3.7.8). Servisin env'i otoriterdir (sağlık + alarm aynı gauge'u okur); backend satırı görünürlük içindir — ikisini aynı değerde tutun (dakika × 60 = saniye). T158 ayrı bir backend alarmı eklemedi: servis kapalıyken `ethereum-finalized-stalled` susar (`or vector(0)`), o durumu backend'in sağlık yoklaması (`BLOCKCHAIN_ETHEREUM` kesinti bildirimi + dondurma) görür (§J.2) |
| blockchain.ethereum.fee_cap_wait_alarm_minutes | `ETHEREUM_FEE_CAP_WAIT_ALARM_SECONDS` (Ethereum servisi) | 180 dk / 10800 sn | **T152.** Tavan/kur yüzünden bekleyen ya da imzalanıp bloğa girmemiş Ethereum gönderimi bu kadar sürerse `ethereum-transfer-wait` alarmı (08 §3.7.7). Servisin env'i otoriterdir (alarm `skinora_ethereum_transfer_wait_alarm_seconds`'a böler); ikisini aynı değerde tutun. **Not:** ücret tavanının kendisi (`blockchain.ethereum.fee_cap_usd_per_transfer`) paritede değildir — backend onu her gönderim isteğinde gönderir, panelden değişiklik bir sonraki turda geçerlidir |
| blockchain.ethereum.fuel_wallet_eth_balance_minimum | `ETHEREUM_FUEL_WALLET_MIN_ETH` (Ethereum servisi) | 0,06 ETH | **T153.** Yakıt cüzdanının ETH'si bu tabanın altına inerse `ethereum-wallet-eth-low` alarmı (`wallet="fuel"`, 08 §3.7.5). Servisin env'i otoriterdir (alarm `skinora_ethereum_wallet_eth_floor`'a böler); backend satırı görünürlük içindir — ikisini aynı değerde tutun |
| blockchain.tron.deposit_refund_daily_limit_usdt *(T169a)* | `DEPOSIT_REFUND_DAILY_LIMIT_USDT` (TRON servisi) | 100 | **T172b.** Depozitten iade 24 saatlik tavanı — backend (T169a) önce tutar, imza servisi ele geçirilmiş/hatalı backend'e karşı ikinci katmandır. İki değer **aynı** olmalı: servisinki küçükse backend'in geçirdiği iade serviste bekler ve alarm çalar; büyükse ikinci katman gevşer. Değiştirirken ikisini birlikte güncelleyin, sonra servisi yeniden oluşturun (aşağıda "Depozitten iade tavanı — imza servisi") |
| blockchain.ethereum.deposit_refund_daily_limit_usdt *(T169a)* | `ETHEREUM_DEPOSIT_REFUND_DAILY_LIMIT_USDT` (Ethereum servisi) | 100 | **T172b.** Aynı kural, Ethereum (sweep öncesi iade) |
| blockchain.ethereum.hot_wallet_eth_balance_minimum | `ETHEREUM_HOT_WALLET_MIN_ETH` (Ethereum servisi) | 0,06 ETH | **T153.** Sıcak cüzdanın ETH'si (payout ve soğuk aktarımın gas'ı) bu tabanın altına inerse aynı alarm (`wallet="hot"`). Aynı parite kuralı |

**Ethereum gönderim günlüğü (T152, 08 §3.7.6).** Servis imzaladığı her işlemi `skinora-ethereum-tx-journal` volume'ünde kayıt başına bir dosya olarak tutar; bir istek kimliğine bir nonce, yeniden deneme aynı baytlar. Kurallar:

1. **Volume'ü silmeyin, `docker compose down -v` kullanmayın.** Günlük kaybolursa (ya da eski bir yedekten geri yüklenirse) servis kayıtlı işlemleri unutur: bekleyen (henüz bloğa girmemiş) bir gönderimin baytları kaybolur ve backend satırı `DETECTED`'da kalır — durum ucu 404 `TRANSFER_NOT_FOUND` döner. Zincirde nonce'u kullanılmış ama günlükte olmayan işlem varsa servis o hesaptan **yeni imza atmaz** (adım 7) — kaybolan bir kimliğin yeni nonce'la ikinci kez imzalanmasını (çift ödeme) bu durdurma önler.
2. **Yedek:** veritabanı yedeğiyle aynı anda alın (`docker run --rm -v skinora-ethereum-tx-journal:/j -v "$PWD":/b alpine tar czf /b/eth-journal.tgz -C /j .`). Geri yüklerken önce servisi durdurun.
3. **`ethereum-nonce-conflict` alarmı (kritik):** bir hesabın nonce'unu servisin imzalamadığı bir işlem kullandı. Servisi durdurun, hesabın işlemlerini Etherscan'de inceleyin (anahtar ele geçmiş olabilir ya da biri elle gönderim yaptı). Servis bu kaydı **otomatik yeniden imzalamaz**; satır `DETECTED`'da kalır. Para gerçekten gönderilmediyse satırın sonucu §S ile yazılır (§S.3 "nonce'u başka bir işlem kullanmış"). Yeniden gönderme aracı bu satırı kabul etmez; satıcı ödenmemişse karar proje sahibinindir.
4. **`FAILED` bir Ethereum gönderim satırını elle yeniden göndermeden önce** günlükte o satırın kaydına bakın: `docker run --rm -v skinora-ethereum-tx-journal:/j alpine ls /j | grep <BlockchainTransaction.Id>`. T152 düzeltme turundan beri (proje sahibi kararı 2026-10-18) Ethereum satırı **yalnız servisin kalıcı reddiyle** `FAILED` olur (USDT durdurulmuş/kaldırılmış, imzacı reddi, kara liste, simülasyon geri dönüşü, aynı kimlik farklı parametre — satırın `ErrorMessage`'ındaki kod); geçici hatada satır `PENDING` kalır ve aynı kimlikle denemeye devam eder, elle hiçbir şey yapılmaz. Kalıcı retten sonra kayıt **yoksa** hiçbir şey imzalanmamıştır — sebebi giderip (ör. USDT yeniden çalışınca) satır iki kişilik araçla yeniden gönderilir (§S.6). Kayıt **varsa ve zincirde geri dönmüşse** yol yine §S.6'dır. Kayıt **varsa** ve işlem geri dönmemişse (beklenmez: ret imzadan önce verilir) servis o işlemi imzalamış ve teslim ediyor demektir — **yeniden göndermeyin**, kayıttaki hash'i Etherscan'de izleyin.
5. **`ethereum-transfer-wait` alarmı:** `skinora_ethereum_transfer_wait_seconds`'ın `kind` etiketine bakın — `fee_cap`: ağ ücreti tavanın üstünde ya da ETH fiyatı yok (tavanı panelden geçici yükseltmek bir sonraki turda etkili olur); `unmined`: imzalanmış gönderim bloğa girmiyor (göndericinin ETH'si, sağlayıcı yayını, tavanda takılan ücret). Gas eksikliği (`kind="gas"`: yakıt bekleyen ya da yakıtlanamayan depozit, ETH'si bitmiş sıcak cüzdan) bu alarma girmez — `ethereum-wallet-eth-low` (adım 8) ve backend'in `outbound-transfer-stuck`'ı (adım 6) görür.
6. **`outbound-transfer-stuck` alarmı (backend, ağ başına):** bir ağın en eski `PENDING` giden satırı eşiği aştı (Ethereum: `blockchain.ethereum.fee_cap_wait_alarm_minutes` × 60 = 3 sa). Ethereum satırları geçici hatada `FAILED` olmadığı için servise ulaşılamaması, ücretin tavan üstünde kalması ya da ETH fiyatının olmaması burada görünür. `skinora_backend_outbound_pending_rows{network}` kaç satırın beklediğini söyler; Ethereum servisinin `/health`'ine, `skinora_ethereum_transfer_wait_seconds`'a ve backend log'undaki "still failing transiently after the retry budget" satırlarına bakın. Satırları elle `FAILED` yapmayın ve yeniden göndermeyin — servis dönünce aynı kimliklerle kendiliğinden gider.
7. **`ethereum-journal-behind-chain` alarmı (kritik; yönetici kararı, T152 doğrulaması 2026-10-18):** yeni bir imzadan önce servis bir hesabın zincirdeki nonce'unu (`pending` dahil) günlüğün bildiğinin ilerisinde buldu; o hesaptan **hiçbir yeni işlem imzalanmıyor** (gönderim ucu 503 `JOURNAL_BEHIND_CHAIN`, backend satırları `PENDING` kalır, kendiliğinden yeniden dener). Servis log'undaki `JOURNAL BEHIND CHAIN` satırı hesabı, zincirin nonce'unu (`chainNonce`) ve günlüğün bildiğini (`journalNext`) yazar. Sırayla:
   0. **Önce gönderimi durdurun (T179, ⚠ PARA):** Ayarlar → `outbound.dispatch_paused` = `true`. Günlük kaybolduysa ya da yedekten geri yüklendiyse, alarm çalmasa da, bu yordam **bitene kadar açık kalır**. Neden: birden çok işlem uçuştaysa kaybolan kayıt nonce denetiminde görünmeyebilir ve aynı ödeme ikinci kez imzalanır. Kapatma aracı durdurma açıkken de çalışır. 5. alt adım bitip bütün satırlar eşlenince `false` yapın.
   1. **Servisi durdurun** (`docker compose --profile ethereum stop skinora-ethereum-sidecar`) — sebep belli olana kadar başka bir şey imzalanmasın.
   2. **Sebebi bulun.** Volume değişti mi / geri yükleme yapıldı mı (adım 2), biri anahtarla elle gönderim yaptı mı, anahtar sızmış olabilir mi (sızma şüphesinde dur, adım 3'teki gibi anahtarı döndürme kararı yöneticinin).
   3. **Daha yeni bir günlük yedeği varsa onu geri yükleyin** (servis durmuşken; adım 2'deki `tar` komutunun tersi). Genelde bu yeter: günlük aradaki nonce'ları yeniden tanır, durma kendiliğinden kalkar — 4. ve 5. adıma gerek kalmaz.
   4. **Yedek yoksa** aradaki her nonce'un (`journalNext` … `chainNonce − 1`) işlemini Etherscan'de bulun ve bir Skinora satırıyla eşleyin (alıcı adresi + tutar → `BlockchainTransactions` satırı). Eşlenen satır için servis kaydı **yoktur**: o satır aynı kimlikle yeniden sorulursa servis onu **yeniden imzalar** (çift ödeme). Bu satırların gönderimini açmadan önce yöneticiyle karar verin (satır zincirdeki hash'le elle kapatılır ya da gönderim işi o satır için durdurulur) — bu adım bitmeden 5. adıma geçmeyin. Bu adım **admin aracıyla** yapılır (T157; panelde **Cüzdanlar → Ethereum → Giden satırı kapatma**, API 07 §9.32) — veritabanında elle satır değiştirilmez. İki ayrı admin gerekir (`MANAGE_SETTINGS`): **(a) Öneren**, her nonce için Etherscan'de hesabın o nonce'taki işlemini bulur, alıcı adres ve tutarı bir Skinora satırıyla eşleştirir ve satırda **hash + gerekçe** (hangi hesap, hangi nonce, neyle eşleşti) ile öneri açar. **(b) Onaylayan**, öneren olmayan başka bir admin, aynı hash'i Etherscan'de **kendisi** açar, işlemin `Success` ve kesinleşmiş (`Finalized`) olduğunu, alıcının ve tutarın panelde satır için gösterilenle aynı olduğunu doğrular ve hash'i **yeniden yazarak** onaylar. Panel/API bunu şöyle korur: öneren kendi önerisini onaylayamaz; hash `0x` + 64 hane olmalı ve başka bir satıra ya da başka bir canlı öneriye bağlı olamaz; satır yalnız Ethereum, giden türde, `PENDING` ve hash'siz olabilir; onay anında Ethereum servisi hash'i **kesinleşmiş ve başarılı** göstermezse (bekleyen, başarısız, bilinmeyen ya da servis cevap vermiyor) onay reddedilir; her adım audit log'a yazılır (`OUTBOUND_ROW_CLOSURE_*`, Fon grubu; reddedilen onaylar güvenlik grubunda). **Araç para göndermez**: onay yalnız satıra hash yazar ve `PENDING → DETECTED` yapar; olağan onay işi satırı zincirden `CONFIRMED` yapar (ödeme satırıysa satıcı ödemesi tamamlandı olayı da ondan çıkar). **Makinenin denetledikleri (T157 düzeltme turu):** onayda servis hash'in `Transfer` olayını satırla karşılaştırır — token'ın kontratı, gönderen, alıcı, tam tutar (durum sorgusu satırın beklentisiyle + `POST /api/transfer/verify`); uymazsa onay `HASH_DOES_NOT_MATCH_ROW` ile reddedilir. Panelde tutarın yanındaki token satırın **zincirde taşıdığı** token'dır: yanlış token iadesinde gelen token (ör. USDT işlemine gelen USDC'nin iadesi USDC — panel "işlemin beklediği USDT" notunu da gösterir); Etherscan'de o token'ın transferini arayın. Sweep sonrası iadenin göndereni sıcak cüzdandır. Token'ı ya da göndereni belirlenemeyen satırı araç kapatmaz (`ROW_TRANSFER_UNRESOLVED`; onay işi de onaylayamazdı) — o satır aşağıdaki elle yoldan gider. Makine ikinci çizgidir: iki admin yine de gözle karşılaştırır; yanlış hash'i onaylamak başka birinin işlemini bu satırın ödemesi saymaktır ve geri alınamaz. Emin olunmayan satır için öneri **reddedilir** ve satır `PENDING` kalır (günlük onayı 5. adımda verilene kadar servis o hesaptan zaten imzalamaz).

      **Benzer açık satır — araç reddeder (yönetici kararı, ⚠ PARA):** aynı ağda aynı alıcıya, aynı token'la ve aynı tutarda başka bir açık (`PENDING` ya da `DETECTED`) giden satır varsa araç öneriyi de onayı da reddeder (`AMBIGUOUS_ROW_MATCH`): zincirdeki hash hangisini ödediğini söyleyemez. Hash imzalanmamış satıra bağlansaydı öbür satır kendi gönderiminde tekil hash indeksine takılabilir, satıcı bir ödeme eksik alabilirdi. **Elle yol:** (i) aradaki nonce'larda o alıcıya o tutarda **kaç** işlem gittiğini sayın; (ii) hangi satırın imzalandığını kanıtlayın — eski günlük yedeği (satır kimliği günlükte kayıtlıdır) ya da servis log'unda o hash'in imza satırı. **N özdeş satır/işlem (yönetici kararı, T157 kapanışı):** aynı alıcıya, aynı token'la ve aynı tutarda N açık satır ve aradaki nonce'larda o alıcıya o tutarda N işlem varsa satır başı kanıt aranmaz — işlem sayısı satır sayısına, işlemlerin toplam tutarı satırların toplam tutarına eşitse (ör. 3 satır × 75 USDT ↔ 3 işlem, toplam 225 USDT) N hash N satıra herhangi bir eşlemeyle bağlanabilir; sayı ya da toplam tutmazsa (iv) uygulanır; (iii) **bağlamadan önce, her hash için iki şart:** (1) Ethereum servisinin `POST /api/transfer/verify` ucu (08 §3.7.6) hash'i o satırın zincirdeki token'ı, göndereni, alıcısı ve tutarıyla sorduğunda **`MATCH`** dönmeli — başka her cevap (`NO_MATCHING_TRANSFER`, `REVERTED`, `NOT_FOUND`, hata) bağlamayı durdurur; (2) bağlama bir **AuditLog satırıyla** yazılmalı (hangi satır, hangi hash, hangi kanıt, verify cevabı, iki adminin kimliği; veritabanında yapılıyorsa satır güncellemesiyle aynı veritabanı işleminde `AuditLogs`'a eklenir) — serbest metin not yetmez. İki şart sağlanınca yöneticinin kararıyla, iki kişiyle hash o satıra veritabanında bağlanır (`TxHash` + `DETECTED`, olağan onay işi bitirir); (iv) kanıt yoksa satırların hiçbirine hash bağlanmaz, hepsi `PENDING` kalır ve yönetici karar verene kadar o hesabın günlük onayı (alt adım 5) **verilmez**. Aynı yol `ROW_TRANSFER_UNRESOLVED` satırları için de geçerlidir. Bu adım bitmeden 5. adıma geçmeyin; alt adım 4'te bulunan nonce'ların **hepsi** ya bir satıra bağlanmış (onaylı kayıt) ya da hiçbir Skinora satırına ait olmadığı yazıyla not edilmiş olmalıdır.
   5. `.env`'e `ETHEREUM_JOURNAL_ACKNOWLEDGED_NONCES=<hesap>:<chainNonce>` yazın (birden çok hesap virgülle) ve servisi yeniden oluşturun (`docker compose --profile ethereum up -d skinora-ethereum-sidecar`). Açılışta değer okunur; bozuksa servis açılmaz. Yeniden başlatma göstergeyi sıfırlar (`skinora_ethereum_journal_behind_chain` 0); onay yetmiyorsa o hesabın bir sonraki gönderim denemesinde alarm yeniden çalar.
      **Bu onayın bedeli (T179):** onay göndermeyi açar ama eksik kaydı geri getirmez. O hesapta yeniden gönderme aracı (§S.6) **kalıcı olarak kapanır** (`SIGNER_RECORD_CONFLICT`), "kesin gitmedi" ve "geri döndü" de yazılamaz (`Msg 51035`). Sonradan `FAILED` olan satır kapalı kalır, proje sahibine sorulur. Bu yüzden önce alt adım 3 (günlük yedeği) denenir. Çıkış yeni, hiç kullanılmamış bir sıcak cüzdandır ("Adres değiştirme yordamı"); eski cüzdanda kapanan satırlar yine sahibe kalır.
   6. **`ethereum-journal-ack-ahead-of-chain` alarmı (kritik):** yazılan onay hesabın zincirdeki nonce'undan (`pending` dahil) büyük — yazım hatası ya da eski bir değer. Servis bu onayı **yok sayar** (zincirde olmamış nonce'ları "hesaplandı" saymak, günlük kaybında aynı kimliğin yeniden imzalanmasına yol açardı); günlük gerideyse durma sürer ve iki alarm birlikte görünür. Servis log'undaki `JOURNAL ACKNOWLEDGEMENT AHEAD OF CHAIN` satırı yazılan değeri (`acknowledged`) ve zincirin nonce'unu (`chainNonce`) verir. Değeri alt adım 5'teki gibi `chainNonce`'a düzeltip servisi yeniden oluşturun.

   **İlk kurulum notu:** daha önce (Skinora dışında, ya da başka bir kurulumda) kullanılmış bir sıcak cüzdanla servis ilk kez açıldığında günlük boştur ama hesabın zincirde nonce'u vardır — ilk gönderim denemesi hemen `JOURNAL_BEHIND_CHAIN` verir ve bu alarm çalar. Bu bir arıza değildir; onay adımıdır: alt adım 2 ve 4'ü (o nonce'ların hiçbiri bir Skinora satırına ait olmamalı) yapıp alt adım 5 ile onaylayın. **Önerilen (T179):** ilk kurulumda **hiç kullanılmamış** bir sıcak cüzdan seçin. Kullanılmış cüzdanda alt adım 5'in bedeli baştan ödenir: yeniden gönderme aracı o hesapta hiç çalışmaz ve kapalı kalan her satır proje sahibine sorulur.

8. **Yakıt ve sıcak cüzdan ETH'si (T153; `ethereum-wallet-eth-low` alarmı, warning).** Depozitler kendi gas'ını tutmaz: her Ethereum sweep'i ve sweep öncesi iadesi önce **yakıt cüzdanından** depozite tam gerektiği kadar ETH alır (08 §3.7.5); payout ve soğuk aktarımın gas'ını **sıcak cüzdan** kendi ETH'siyle öder. İkisi de **elle** doldurulur.
   1. **Adresler:** yakıt cüzdanının adresi admin panelinde **Cüzdanlar → Ethereum → Yakıt** satırında görünür (T157; adres servisten gelir, anahtardan türetilir — yapılandırmada ayrıca yazılmaz; servisin açılış log'undaki `Ethereum service configured` satırında `fuelWalletAddress` aynı değerdir). Aynı ekran sıcak ve yakıt cüzdanının ETH bakiyesini ve 0,06 ETH tabanının altındaysa uyarıyı gösterir; bakiye "Okunamadı" ise sayı 0 değildir, servis cevap vermiyordur. Sıcak cüzdan `ETHEREUM_HOT_WALLET_ADDRESS`; panel bu adresin imzalayan anahtarın adresiyle aynı olduğunu da denetler, farklıysa kırmızı uyarı verir — **o uyarı varken oradan ETH göndermeyin**, `.env`'i düzeltin.
   2. **Doldurma:** operatörün kendi cüzdanından o adrese düz ETH gönderin (en az 0,06 ETH tabanı + bir haftalık pay; T142 hesabı 7 günlük en yoğun yük ~0,030 ETH). Gelen ETH nonce kullanmaz — `JOURNAL_BEHIND_CHAIN`'i tetiklemez. **Yakıt ya da sıcak cüzdan anahtarıyla servis dışında işlem göndermeyin**: günlüğün bilmediği nonce o hesaptan imzayı durdurur (adım 7).
   3. **Alarmı okuyun:** `skinora_ethereum_wallet_eth_balance{wallet}` / `skinora_ethereum_wallet_eth_floor{wallet}` < 1, 10 dk boyunca. Anahtarı bağlanmamış cüzdan seri yayımlamaz (alarm susar) — yakıt anahtarı yoksa sweep'ler `FUEL_REQUIRED` ile bekler ve `outbound-transfer-stuck` 3 sa sonra çalar.
   4. **Bekleme sebepleri** (Ethereum servisi log'u ve backend satırının `ErrorMessage`'ı; hepsi 503 `deferred`, satır `PENDING` kalır, `FAILED` olmaz): `FUEL_PENDING` — yakıt gönderildi, bloğa girmesi bekleniyor (olağan, ~1 dk); `FUEL_WALLET_LOW` — yakıt cüzdanı bu yakıtı ödeyemiyor (doldurun); `FUEL_LIMIT_REACHED` — tek ya da 24 saatlik yakıt tavanı (§C.3; günlük tavan kendiliğinden açılır); `FUEL_REQUIRED` — yakıt anahtarı ya da yakıt tavanları ayarlı değil, ya da bloğa girmiş yakıt bugünkü ücrete yetmiyor (ücret düşünce gider; bir gönderime ikinci yakıt gönderilmez); `HOT_WALLET_GAS_LOW` — sıcak cüzdanın ETH'si payout'a yetmiyor (doldurun); **T159a:** `GAS_ESTIMATE_UNAVAILABLE` — gönderimin ya da yakıtının gas'ı tahmin edilemedi (geçici RPC; kendiliğinden geçer, sürerse §J.7), `GAS_ESTIMATE_ABNORMAL` — tahmin 21.000–1.000.000 dışında (§J.7). Yakıt gas'ı artık sabit 21.000 değildir: servis her yakıtı depozite tahmin eder (yeni hesabı fiyatlayan bir ağda yakıt 200.000 gas'ı geçebilir) — yakıt cüzdanı tabanı ve günlük yakıt tavanı yakıtın bu tahmini ücretini de sayar.
   5. **Depozitte kalan ETH:** gönderimden sonra depozitte küçük bir ETH artığı kalır ve **toplanmaz** (08 §3.7.5); artık servisin tohumuyla her zaman kurtarılabilir. Bu bir alarm değildir; kayıtlı yakıt `ethereum-deposit-native-eth`'i tetiklemez.
   6. **Sıcak→soğuk aktarım (T157, panelde Cüzdanlar → Ethereum; API 07 §9.34):** yalnız USDT, hedef `ETHEREUM_COLD_WALLET_ADDRESS`'tir ve formda değiştirilemez. Servis ücret tavanının üstünde ya da ETH kuru/gas yokken **imzalamaz**; panel "servis şimdilik imzalamadı" der (503 `TRANSFER_DEFERRED`), hiçbir şey gönderilmemiştir ve defter satırı yazılmamıştır — birkaç dakika sonra yeniden deneyin. **Cevap hiç gelmezse** (zaman aşımı, 502 `SIDECAR_UNAVAILABLE`) aktarım imzalanmış olabilir: yeniden denemeden önce Etherscan'de sıcak cüzdanın son çıkışlarına bakın; çıkış varsa yeniden denemeyin (her deneme yeni kimliktir, ikinci bir aktarım yapar — para soğuk cüzdana gider, kayıp olmaz, ama günlük mutabakat bir fazla aktarım gösterir ve defter satırı yoktur).

**Depozitten iade tavanı — imza servisi (T172b, proje sahibi kararı 2026-10-23, ⚠ PARA).** İki imza servisi depozitten çıkan iadelerin kayan 24 saatlik toplamını kendisi tutar ve tavanı aşan iadeyi imzalamaz (TRON: `DEPOSIT_REFUND_DAILY_LIMIT_USDT`, defter `skinora-tron-deposit-refunds`; Ethereum: `ETHEREUM_DEPOSIT_REFUND_DAILY_LIMIT_USDT`, işlem günlüğünden). Backend'in kendi tavanı (T169a) önce tutar; servisin reddetmesi ikisinin ayrıştığını gösterir.

1. **Alarm `tron-deposit-refund-limit-refused` / `ethereum-deposit-refund-limit-refused` (kritik):** servis bir iadeyi imzalamadı; hiçbir şey imzalanmadı, TRX/ETH harcanmadı, satır `PENDING` bekler ve backend her dakika yeniden sorar (backend log'u: `Blockchain sidecar refused deposit refund … under its own 24-hour deposit refund cap`). Serinin `reason` etiketine bakın:
   - `DEPOSIT_REFUND_DAILY_LIMIT_EXCEEDED` — son 24 saatin sayımı + bu iade tavanı aşıyor. Önce **neden** backend'in tutmadığını bulun: admin AD42 ile tavanın üstüne serbest bıraktıysa (backend tavanı kaldırır, imza servisi kaldırmaz) ya da tek iade tavandan büyükse beklenen durumdur (adım 2); hiçbiri değilse backend'in sayımı ile servisinkini karşılaştırın (adım 3) — fark backend'in ele geçirildiğini ya da hatalı olduğunu gösterebilir: **tavanı yükseltmeyin**, gönderim işini durdurun (`outbound.auto_send_enabled=false`, §M) ve inceleyin.
   - `DEPOSIT_REFUND_LIMIT_NOT_CONFIGURED` — env boş ya da bozuk: `.env`'e değeri yazıp servisi yeniden oluşturun.
   - `DEPOSIT_REFUND_LEDGER_UNAVAILABLE` (yalnız TRON) — defter dizini yok, yazılamıyor ya da `deposit-refunds.json` okunamıyor; açılış log'u `Deposit refund daily limit: NOT usable` yazar. Dosyayı **silmeyin**: önce kopyasını alın (`docker run --rm -v <proje>_skinora-tron-deposit-refunds:/d -v "$PWD":/b alpine cp /d/deposit-refunds.json /b/`) ve inceleyin. Dosyayı boşaltmak son 24 saatin iadelerini unutturur — yalnız son iadeden 24 saat geçtiyse ya da o 24 saatin iadeleri Tronscan'den sayılıp tavan geçici olarak o kadar düşürülerek yapılır.
2. **Tavanı aşan tek iade (ör. 500 $'lık işlemin iadesi, ya da AD42 ile serbest bırakılan iade) — sunucuda tek seferlik izin (proje sahibi kararı 2026-10-23, modal):** servis onu kendi başına hiçbir pencerede imzalamaz. Yordam:
   1. Backend'de satır onaylı (§M) ve gerekiyorsa AD42 ile serbest bırakılmış olsun. Admin ekranından satırın **kimliğini** (`BlockchainTransaction.Id`), **alıcı adresini** ve **tutarını** (alıcıya giden net tutar, 6 ondalığa kadar) alın; iadenin gerçek olduğunu doğrulayın (iki kişi kuralı — izni yazan ile doğrulayan ayrı kişi).
   2. Sunucuda, servisin konteynerinde (deneme yayınında konteyner adı `skinora-trial-skinora-blockchain-sidecar-1` biçimindedir; `docker ps` ile bulun):
      ```bash
      # TRON
      docker exec skinora-blockchain-sidecar node dist/cli/depositRefundPermit.js create \
        --tx <BlockchainTransaction.Id> --to <alıcı adresi> --amount <tutar> \
        --by <operatör> --reason "<gerekçe, ör. 500 $ iptal iadesi, AD42 2026-10-23>" [--hours 24]
      # Ethereum: skinora-ethereum-sidecar, aynı komut
      ```
      Komut izni JSON olarak yazar (kimlik, `expiresAt`). Geçerlilik varsayılan ve en çok **24 saat**tir. Tutar **tam** eşleşmelidir (üst sınır değil); alıcı, iade kimliği ve ağ da tutmalıdır — tutmazsa iade bekler, izin kullanılmaz.
   3. Gönderim işi satırı bir dakika içinde yeniden sorar; servis izni bulur, iadeyi **bir kez** imzalar, izni "kullanıldı" işaretler (log `Deposit refund permit USED`, metrik `…_deposit_refund_permits_total{event="used"}`). İzinli iade de 24 saatlik toplama yazılır — tavan başka iadelere açılmaz.
   4. İzin kullanılmadan kalırsa süresi dolar (log `EXPIRED unused`, metrik `event="expired"`); vazgeçilirse `… depositRefundPermit.js revoke --id <izin kimliği>`; liste `… depositRefundPermit.js list`. TRON'da transfer **kesin olarak** ağa çıkmadıysa (kurulamadı / enerji adımı düştü) izin geri verilir (`event="restored"`); belirsiz biten yayında verilmez. **Yeni izin yazmadan ÖNCE ilk denemenin zincire ulaşmadığını doğrulayın (T172b doğrulaması S4-4, ⚠ PARA):** (a) TRON defterinde o satırın girişini bulun (adım 3; `blockchainTransactionId` = iade kimliği) — `txHash` doluysa gezginde (Tronscan / Etherscan) o hash'e bakın; (b) `txHash` boşsa ya da Ethereum'daysanız, gezginde **depozit adresinin** ve **alıcı adresinin** token hareketlerine bakın: girişimin zamanından sonra depozitten alıcıya o tutarda bir transfer var mı, depozitin bakiyesi hâlâ iade tutarı kadar mı? Transfer zincirde görünüyorsa iade **zaten gitmiştir**: yeni izin yazmayın (aynı iade ikinci kez çıkar), backend satırının izleyicinin hash'i yakalamasını bekleyin ya da §J'deki takılan gönderim akışıyla eşleyin. Görünmüyorsa ve depozit bakiyesi duruyorsa en az birkaç dakika (TRON ~1 dk, Ethereum ~5 dk) daha bekleyip bir kez daha bakın; ancak ondan sonra yeni izin yazın.
   5. **İzin yolu yoksa son çare:** iki kişi kuralıyla `.env`'deki o ağın değerini **iade tutarı + son 24 saatte sayılan** kadar geçici yükseltip servisi yeniden oluşturun, satır gidince **hemen** eski hâline getirip yeniden oluşturun. Env değişikliği uygulamada iz bırakmaz; izin yolu tercih edilir.
   İzin dosyaları servisin volume'ündedir (TRON: `skinora-tron-deposit-refunds/deposit-refund-permits/`, Ethereum: `skinora-ethereum-tx-journal/deposit-refund-permits/`); **HTTP ile izin yaratılamaz** — backend ele geçirilse bile tavanın üstüne çıkamaz.
3. **Sayımı okumak:** Prometheus'ta `skinora_blockchain_deposit_refund_window_usdt` / `skinora_ethereum_deposit_refund_window_usdt` (son denetimdeki 24 saatlik sayım) ve `…_deposit_refund_daily_limit_usdt` (ayar; ayar boşsa seri yoktur). TRON defteri: `docker run --rm -v <proje>_skinora-tron-deposit-refunds:/d alpine cat /d/deposit-refunds.json` — her giriş bir imza girişimidir (`blockchainTransactionId`, `units` 6 ondalık, `at` ms, yayın başarılıysa `txHash`). Ağa çıkmış olabilecek belirsiz biten girişim de sayılır — aynı satırın yeniden denemesi tavanı ikinci kez tüketebilir (fail-closed; pencere 24 saatte boşalır). Dosyada son **7 günün** girişleri durur; yalnız son 24 saattekiler sayılır (daha eskileri ancak 7 gün sonra silinir — aşağıda saat notu).
4. **Volume:** `skinora-tron-deposit-refunds`'ı silmeyin, `docker compose down -v` kullanmayın. Yedeği zorunlu değildir (kaybı çift ödeme yaratmaz, yalnız 24 saatlik sayımı unutturur); geri yüklemeden sonra (§N) servis boş defterle açılırsa ilk 24 saat iadeleri Tronscan'den izleyin.
5. **Sunucu saati (T172b doğrulaması S4-3):** iki servis de pencereyi konak saatiyle hesaplar. Saat **geri** giderse sayım sıkılaşır (güvenli yön). Saat **ileri** sıçrarsa (NTP arızası, elle ayar) sıçrama sürdükçe eski iadeler pencerenin dışında kalır ve tavan erken açılır; saat düzelince yeniden sayılırlar — TRON defteri girişleri 7 gün tutar, Ethereum işlem günlüğü hiç silmez. Sıçrama sırasında yazılan giriş ileri tarihli kalır ve gerçek saat onu geçene kadar sayılmaya devam eder (güvenli yön). **7 günden büyük bir ileri sıçrama** TRON defterindeki girişleri kalıcı siler: konakta NTP'yi açık tutun (`timedatectl` → `System clock synchronized: yes`); saat kaydıysa düzeltene kadar gönderim işini durdurun (`outbound.auto_send_enabled=false`, §M) ve adım 3'teki sayımı Tronscan'le karşılaştırın.

**Yalnız sidecar'da yaşayan sıklık (backend kopyası yok):** `PAYMENT_HOLDING_POLLING_INTERVAL_MS` (varsayılan 900000 = 15 dk) — ödemesi onaylanmış bir depozit adresinin sweep'e kadar yoklanma sıklığı (08 §3.4). Ödeme beklenirken `PAYMENT_POLLING_INTERVAL_MS` (3 sn) geçerlidir. Değer ödeme aralığından kısa ya da sayı değilse sidecar açılmaz. İkisi de açılışta `Payment monitoring:` satırında, bütçeyle birlikte yazılır — restart sonrası oradan doğrulanır.

**Parite kuralı:** Bir cadence/sweep değerini değiştirirken **hem** backend SystemSetting'i (admin görünürlüğü/audit için) **hem** sidecar env'ini güncelle, sonra sidecar'ı restart et. Yalnız backend SystemSetting'i değiştirmek runtime davranışı değiştirmez.

---

## E. Runtime-tunable ayarlar (restart gerektirmez)

| Ayar | Davranış | Kaynak |
|---|---|---|
| **`reconciliation.schedule_cron`**, **`hot_wallet.monitor_cron`** | Admin UI'dan değişince Hangfire recurring job **restart'sız re-register** olur (WP14). Geçersiz cron → 400 (validator). | `CronSettingChangePropagator` → registrar `Reconfigure` |
| `blockchain.refund_gas_fee_estimate_usdt`, `blockchain.payout_gas_fee_estimate_usdt` | Her operasyonda DB'den taze okunur — değişim bir sonraki çalıştırmada etkili. | `GasFeeSettingsProvider` (cache yok) |
| `blockchain.transfer_retry_intervals_minutes` | Her dispatcher tick'inde taze okunur. | `SystemSettingsTransferRetryPolicy` |
| Diğer limit/timeout/fraud SystemSetting'leri | İlgili servis okuma anında taze okur. | per-run reader |

> **Not (cron):** Cron değeri artık admin değişiminde anında re-register olduğu için seed yorumundaki "host restart gerekir / T96 devir" ifadesi WP14 ile **kapandı**. `monitoring_post_cancel_*` ve `sweep_*` ise (Bölüm D) hâlâ sidecar-restart-bound.

---

## F. Doğrulama (deploy sonrası)

> **F3a — proxy güveni açık mı?** Backend başlangıç logunda tam olarak bir satır olmalı:
> `Forwarded headers ENABLED — trusting networks [...]`. Bunun yerine
> `Forwarded headers DISABLED` görüyorsanız istemci IP'si çözülmüyor demektir ve
> üç güvenlik kontrolü hata vermeden etkisizdir. **Uç doğrulama:** bir giriş sonrası
> `UserLoginLogs.IpAddress` proxy'nin IP'si DEĞİL, gerçek istemcinin IP'si olmalı.

> **T172d — Steam taklidi kapalı mı?** Gerçek ağ kurulumunda backend açılış logunda `STEAM_SIMULATION_ACTIVE` satırı **olmamalı** ve `skinora_backend_steam_simulated` **0** olmalı (§O satır 14). Bu ayar mainnet sözleşmeleriyle zaten açılmaz (`STEAM_SIMULATION_ON_MAINNET`); kontrol, overlay'in yanlışlıkla komuta eklenmediğini teyit eder.

> **T166 — üç ek kontrol.**
> (a) **`_diag` kapalı mı?** `GET /api/v1/_diag/ping` → **404** olmalı (ortam `Development` değilse rota hiç kaydedilmez; 200 dönüyorsa `ASPNETCORE_ENVIRONMENT=Development` kalmış demektir).
> (b) **Ülke başlığı sahte değer taşıyor mu?** Sunucuya Cloudflare'i atlayarak doğrudan `curl -H "X-Country-Code: US" -H "CF-IPCountry: US" …/api/v1/auth/steam/callback` gönderilen bir isteğin backend'e başlıksız ulaşması gerekir (nginx §B satırı). Ters sınama: yasaklı listesine kendi ülkenizi yazıp Cloudflare üzerinden **yönetici olmayan bir hesapla** giriş denemesi `geo_blocked` vermeli (yönetici T227'den beri engellenmez, §T).
> (c) **Yaş kapısı üretim değerinde mi?** Açılış logunda `Age gate at production value — auth.min_steam_account_age_days=30` satırı olmalı. `Age gate BelowProduction`/`Disabled`/`Unreadable` uyarısı görüyorsanız değer elle düşürülmüş demektir (§G.5'teki prova ayarı) — kasıtlı bir admin kararı değilse AD9'dan **30**'a geri alın.

1. **Startup fail-fast kontrolü:** 19 zorunlu env eksikse backend açılırken `InvalidOperationException` log'u + container çıkışı → eksik anahtar mesajda görünür.
2. **SystemSetting listesi:** `GET /api/v1/admin/settings` ile tüm katalog + configured/value kontrol.
3. **Cron re-register:** Admin UI'dan `reconciliation.schedule_cron` değiştir → log `ReconciliationJob re-registered with cron '...'` → Hangfire dashboard'da recurring job cron'u güncel.
4. **Sidecar parity:** cadence/sweep değişikliği sonrası sidecar env güncellenip restart edildiğini doğrula.
5. **TronGrid bütçesi ve izleme sıklığı:** blockchain sidecar açılış logunda `Payment monitoring:` satırı `paymentPollingIntervalMs` / `holdingPollingIntervalMs` / `tronGridDailyRequestBudget` değerlerini gösterir; bütçe planın gerçek değeri olmalı (§B). Grafana'da `TronGrid Günlük Kota Tahmini` kuralı (uid `tron-quota-projection`; T172j öncesi adı `TronGrid Daily Quota Projection`) `health: ok` görünmeli.
6. **Eski ilanlarda iade adresi yok (T147):** T147 öncesi oluşturulmuş ilanlar kabulden önce de bir TRON depozit adresi taşır. Böyle bir ilan kabulden önce iptal edilir ve adrese başıboş transfer gelirse alıcı iade adresi yoktur: iade gönderilmez, `REFUND_BLOCKED` admin uyarısı (sebep `RefundAddressMissing`) çıkar, para depozitte kalır ve admin elle karar verir (08 §3.4).

---

### F.1 T132 öncesi bir veritabanında ölü yetki satırları (WP5)

`VIEW_STEAM_ACCOUNTS` ve `MANAGE_STEAM_RECOVERY` v3.0'da (T132) kaldırıldı. **Taze bir kurulum etkilenmez** — ölçüldü: bu iki anahtar hiçbir migration'da seed edilmiyor ve `PermissionCatalog`'da yok, dolayısıyla yeni bir DB onları hiç görmez.

Yalnızca T132 **öncesinde** bir admin tarafından bir role elle atanmışlarsa `AdminRolePermissions` satırları olarak kalmış olabilirler (tipik olarak uzun ömürlü bir dev/staging DB'si). Bu bir tuzak değildir ve kendiliğinden temizlenir:

- `PermissionAuthorizationHandler` bu anahtarları isteyen bir policy bulamaz → fazladan yetki vermezler;
- rolün ilk düzenlemesinde `UpdateAsync` gönderilen küme dışındaki satırları soft-delete eder;
- frontend gönderilecek kümeyi katalogdan türettiği için ölü anahtar geri yollanamaz → `INVALID_PERMISSION` 400 doğmaz.

Kalan etki kozmetiktir: AD14 rol detayında fazladan bir eleman görünür. Migration yazılmadı — seed edilmemiş ve kendiliğinden düzelen satırlar için migration maliyeti karşılığını vermez. Erken temizlemek isteyen operatör için ilgili rolü bir kez kaydetmek yeterlidir.

## G. Lokal gerçek-konfigürasyon provası

> **Bağlam (2026-07-29).** F6'nın 8 E2E süiti self-contained `docker-compose.e2e.yml` + tek `sidecar-fake` container'ı üzerinde koştu; Steam OAuth ve on-chain finality backend seam'inde simüle edildi. Asıl `docker-compose.yml` **hiç boot edilmemişti** ve ayağa kalkmayı engelleyen eksikleri vardı (backend'e 19 `SKINORA_SETTING_*` geçilmiyordu → fail-fast; iki sidecar'a `INTERNAL_KEY` geçilmiyordu; bot/hot-wallet/testnet-kontrat env'leri ve `SteamOpenId__*` yoktu). Bu bölüm o boşluğu kapatan çalışmanın sonucudur — gerçek Steam hesabı + Nile testnet ile `http://localhost:8080` üzerinde tam stack. **T133 notu:** o turdaki "gerçek bot" ön koşulu kalktı; sidecar hiçbir Steam hesabı taşımaz (§G.0, 05 §3.2), prova için gereken tek Steam credential'ı `STEAM_API_KEY`'dir. **T133b notu:** §G.4'ün happy path anlatısı v3.0 P2P akışına çekildi ve **ikiye ayrıldı** — tek oturumda gözlenebilen kısım (kontrol 10) ile mutabakat penceresinin ardındaki payout kuyruğu (kontrol 10a). Bölünmenin sebebi bir doküman tercihi değil, ölçülen bir kısıt: `payout_settlement_days`'in tabanı **7 gün**dür ve admin altına inemez (`SystemSettingsValidator.MinimumSettlementDays`, 02 §16.2), dolayısıyla eski tek satırın vaat ettiği "→ `COMPLETED` + payout" bir oturumda **hiçbir zaman** gözlenemezdi.

### G.0 Ön koşullar

| Gereken | Not |
|---|---|
| Docker Desktop (çalışır durumda) | 11 container + SQL Server |
| .NET 9 SDK + `dotnet-ef` | Migration host'tan uygulanır — backend startup'ta **auto-migrate yoktur** |
| `STEAM_API_KEY` → `secrets/steam_api_key.txt` (T171b) | steamcommunity.com/dev/apikey. Steam sidecar'ın **tek** kimlik bilgisi — bot hesabı gerekmez (T133) |
| Tron testnet cüzdanı | HD mnemonic + ayrı hot wallet (adres + private key), içinde faucet TRX. Mnemonic T143'ten önce depozit açmak için kullanıldıysa önce §G.0b |
| `TRON_API_KEY` → `secrets/tron_api_key.txt` (T171b) | trongrid.io ücretsiz plan — yoksa monitor 429 yer |
| Nile USDT/USDC kontrat adresleri | Testnet'te koda gömülü değil, env'den gelir |

### G.0a F6 → F7 yükseltmesi (mevcut bir ortam için)

> **Kimin için:** bu bölümü **F7 öncesi** (2026-08-08'den önce) kurmuş ve `.env` + veritabanını o günden beri taşımış bir ortam için. **Sıfırdan kuranlar bu adımı atlar** — `.env.example` ve migration zinciri zaten v3.0'dır.
>
> **Neden gerekli (F7 Gate Check, 2026-08-22 — bulgu F7-N4):** F7 üç yerde geriye dönük uyumsuz değişiklik yaptı ve hiçbiri kendiliğinden uygulanmaz. Backend startup'ta **auto-migrate yoktur** (§G.0), env anahtar adları koda gömülü değildir ve `SettingsBootstrapService` yalnız **yapılandırılmamış** satırlara dokunur (06 §8.9) — yani eski adlı satırlar sessizce yerinde kalır. Gate ölçümünde bu makinedeki ortam tam olarak bu durumdaydı: image'ler 2026-07-26 tarihli, veritabanında 31/40 migration, `SystemSettings`'te hâlâ custody adları.

| # | Adım | Komut / kontrol | Neden |
|---|---|---|---|
| 1 | **Şemayı en güncel migration'a çıkar** | `dotnet ef database update --project src/Skinora.Shared/Skinora.Shared.csproj --startup-project src/Skinora.API/Skinora.API.csproj --context AppDbContext` (host'tan, §G.2 deseni) | F7 dokuz migration ekledi: `T117_P2P_Pivot` · `T123_RenameTimeoutSettings` · `T125_DeliveryEvidenceCapture` · `T127_AddDeliveryRoundAt` · `T129_SettlementCheckColumns` · `T129_SettlementEscalationColumns` · `T130_WrongItemEvidenceColumns` · `T131_DisputeResolutionOverrideReason` · `T131_TimeoutReleasedByAdminRulingAt`. `T117_P2P_Pivot` emekli tabloları (`TradeOffers`, `PlatformSteamBots`, `BotRecoveryItems`) düşürür |
| 2 | **Doğrula: migration sayısı repo ile eşit** | `SELECT COUNT(*) FROM __EFMigrationsHistory;` → repo'daki migration **dosyası** sayısına eşit olmalı. Beklenen sayı **sabit değildir, türetilir**: `ls backend/src/Skinora.Shared/Persistence/Migrations/*.cs \| grep -vE "Designer\|ModelSnapshot" \| wc -l` (2026-08-23 itibarıyla **41**; F7 kapanışında 40 idi, [#262](https://github.com/turkerurganci/Skinora/pull/262) `OutboxSequenceOrdering` ekledi) | Adım 1'in kanıtı. **Sabit sayı bilinçli olarak yazılmıyor:** bu satır F7 gate'inde **40** olarak yazıldı ve ertesi gün tek bir chore PR'ı onu bayatlattı. Aynı kusur aynı gün `DEFERRED_BACKLOG` başlık sayacında da yaşandı — türetilebilir bir sayının elle tutulan kopyası her PR'da yeniden bozulur |
| 3 | **`.env`'de iki anahtarı yeniden adlandır** | `SKINORA_SETTING_TRADE_OFFER_SELLER_TIMEOUT_MINUTES` → **`SKINORA_SETTING_SELLER_CONFIRM_TIMEOUT_MINUTES`**; `SKINORA_SETTING_TRADE_OFFER_BUYER_TIMEOUT_MINUTES` → **`SKINORA_SETTING_DELIVERY_TIMEOUT_MINUTES`** | T123 adlandırma kararı. Eski adlar custodial dönemden kalma ve **sorumluluğu ters** anlatıyordu (teslimat penceresi satıcınındır, alıcının değil — T119 denetimi). Yapmazsan `docker compose config` iki `variable is not set` uyarısı verir ve `SettingsBootstrapService` bu iki satırı hidrate edemez |
| 4 | **`.env`'den `STEAM_BOTS_CONFIG_PATH` satırını sil** | — | T133'te konusuz kaldı: `secrets/steam-bots.json` ve onu okuyan katman silindi; sidecar hiçbir Steam hesabı kimlik bilgisi taşımaz |
| 5 | **Doğrula: uyarısız config** | `docker compose config --quiet` → `variable is not set` uyarısı **yok** | Adım 3–4'ün kanıtı |
| 6 | **Doğrula: v3.0 ayar adları DB'de** | `SELECT [Key] FROM SystemSettings WHERE [Key] LIKE '%timeout_minutes%';` → `accept_timeout_minutes`, **`delivery_timeout_minutes`**, **`seller_confirm_timeout_minutes`** (custody adları **yok**) | Migration `UpdateData` ile satır Id'leri sabit tutup adı değiştirir; **admin tarafından girilmiş değerler korunur** |
| 7 | **Image'leri F7 kodundan yeniden kur** | `docker compose build` → `docker compose up -d` | Eski image F7 şemasını okuyamaz. Image tarihini `docker inspect --format '{{.Created}}' escrow-skinora-backend` ile teyit et |
| 8 | **Doğrula: 63 SystemSetting** | `SELECT COUNT(*) FROM SystemSettings;` → **63** (F6: 59; T125 `delivery_verification` + T129 üç `settlement` anahtarı) | 07 §9.8 ile hizalı |

> **Sıra bağlayıcıdır:** adım 7'yi adım 1'den önce koşarsan F7 backend'i F6 şemasına bakar. Adım 3'ü atlarsan stack ayağa kalkar ama iki timeout ayarı env'den hidrate edilemez.

### G.0b T143 HD türetme yolu düzeltmesi (2026-10-18'den önce kullanılmış bir Nile ortamı için)

> **Kimin için:** `HD_WALLET_MNEMONIC`'i T143'ten önce depozit açmak için kullanılmış bir ortam. **Sıfırdan kuranlar atlar.** Mainnet'te bu tohumla hiç depozit açılmadı (canlıya çıkış F9), yani adım yalnız Nile içindir.
>
> **Neden gerekli (T143, 08 §3.2):** T143 öncesi kod depozitleri `m/44'/60'/0'/0/0/44'/195'/0'/0/{i}`'den türetiyordu; T143'ten sonra standart `m/44'/195'/0'/0/{i}`'den türetir. Aynı mnemonic ve aynı indeks artık **başka bir adres** verir. Üç sonucu var: (1) eski depozitlerdeki bakiye yeni koddan imzalanamaz — sweep ve iade, yeniden türetilen adres kayıtlı adresle uyuşmadığı için `DEPOSIT_ADDRESS_MISMATCH` (400, yeniden denenmez) ile reddedilir. Para kaybolmaz (tohum aynı) ama yalnız eski yolu bilen elle bir araçla çıkarılabilir. (2) Veritabanındaki `PaymentAddresses` satırları eski adresleri taşır; ödeme penceresi açık bir işlem ödeme alabilir ama iadesi ve sweep'i yapılamaz — iptal sonrası 30 günlük geç ödeme izlemesi de aynı adresleri izlemeye devam eder. (3) Yeni işlemler sıradaki indeksten yeni yolla doğru açılır; indeks çakışması olmaz. Bu yüzden yerel veritabanı sıfırlanır.

| # | Adım | Komut / kontrol | Neden |
|---|---|---|---|
| 1 | **Yükseltmeden ÖNCE envanter** | `SELECT HdWalletIndex, Address, MonitoringStatus, TransactionId FROM PaymentAddresses ORDER BY HdWalletIndex;` → adres listesiyle `POST /api/wallet/balances` (en çok 100 adres). Ürün dışında elle açılmış test depozitlerini de ekleyin (2026-09-16 enerji ölçümü: indeks 9001, 9003, 9004, 9005 — veritabanında satırları yok) | Hangi eski depozitte TRX/USDT kaldığını bilmeden sıfırlarsanız o adresler kayıttan da düşer |
| 2 | **Bakiyeleri boşaltın ya da bilerek bırakın** | Karar operatörün; Nile değeri yoktur. Boşaltmak için anahtar **eski yolla** türetilir: `HDNodeWallet.fromMnemonic(Mnemonic.fromPhrase(mnemonic))` (yol verilmeden — `m/44'/60'/0'/0/0` düğümü) `.derivePath("44'/195'/0'/0/<indeks>")`; türetilen adresin adım 1'deki adresle aynı olduğunu **önce** doğrulayın, sonra TronWeb ile USDT'yi (`trc20` `transfer`) ve TRX'i sıcak cüzdana gönderin. Mnemonic `.env`'den okunur, ekrana ve log'a basılmaz | Sıfırlamadan sonra bu paranın kayıtla bağı kalmaz; eski yol yalnız bu dipnotta yaşar |
| 3 | **İmajı T143 kodundan yeniden kurun** | `docker compose -f docker-compose.yml up -d --build --wait` (§G.3) | Eski imaj eski yolla türetmeye devam eder |
| 4 | **Yerel veritabanını sıfırlayın** | `docker compose -f docker-compose.yml down` → `docker volume ls \| grep skinora-db-data` ile bulunan birimi `docker volume rm <ad>` → §G.2 adım 2, 3, 4 ve 6 (veritabanı, migration, stack, süper admin) | Eski adres satırlarının hiçbiri artık imzalanabilir değil (yukarıdaki (1)–(2)). **Sıfırlamanın bedeli:** kullanıcılar, ilanlar ve admin ayarları gider; satıcı ödeme adresi yeniden girildiğinde **24 saatlik bekleme** baştan başlar ve prova planı ona göre kurulur (§G.5, `wallet.payout_address_cooldown_hours`) |
| 5 | **Doğrulayın: yeni yol** | `POST /api/wallet/derive {"index":0}` → `derivationPath` = `m/44'/195'/0'/0/0` ve adres, adım 1'deki eski indeks-0 adresinden **farklı**. Bağımsız kontrol: aynı mnemonic'i **çevrimdışı** çalışan bir BIP-44 aracına (coin 195, hesap 0, değişim 0) girip indeks 0'ı karşılaştırın — mnemonic çevrimiçi bir sayfaya yapıştırılmaz | Kod yolu artık standart: aynı tohumu tanıyan her TRON cüzdanı aynı adresi görmeli |
| 6 | **Sıcak cüzdan ve kilit hesabı değişmez** | Bu ikisi HD tohumundan türemez (05 §3.3 — sıcak cüzdan ayrı anahtardır). **Ölçüldü (2026-10-18, bu makinedeki `.env`):** `HOT_WALLET_ADDRESS` ve `STAKE_ACCOUNT_ADDRESS`, tohumun eski ve yeni yolunda indeks 0–50 ve 9001–9005 ile iki kök düğümün hiçbirine eşit değil. Başka bir ortamda sıcak cüzdan bu tohumdan türetilmişse: yeni sıcak cüzdan üretin, `HOT_WALLET_ADDRESS` + `HOT_WALLET_PRIVATE_KEY`'i birlikte değiştirin (adres backend'e de aynı `.env`'den gider), iki servisi yeniden başlatın ve eski sıcak cüzdanın bakiyesini taşıyın | Sıcak cüzdan değişmediği sürece payout ve sweep hedefi aynı kalır |

> **Sıra bağlayıcıdır:** adım 1–2 eski imaj ve eski veritabanı ayaktayken koşulur; adım 3'ten sonra eski adreslerin anahtarı yalnız adım 2'deki elle yolla türetilebilir.

> **T144 notu (ödenecek tutar 2 ondalıklı):** T144 için ayrı bir migration ya da backfill yoktur (06 §8.3 "Mevcut veri"). Adım 4'teki sıfırlama T144 öncesi açılmış işlemlerin 6 haneli `TotalAmount` / `ExpectedAmount` değerlerini de temizler. Sıfırlanmamış bir ortamda böyle bir işlem ekranda tutarını yuvarlamadan tam gösterir (ör. `10.761`) ve 2 haneli bir borsa ödemesiyle eşleşmez; o işlem iptal edilip yeniden açılır. T144'ten sonra açılan her işlemin tutarı 2 ondalıklıdır.

### G.1 Sırlar

Değerler **hiçbir zaman** repo'ya girmez. Yerleri:

- `.env` — env olarak taşınan sırlar (gitignored; şablon `.env.example`). **Ortak sırlar env değildir (T171a):** JWT, webhook sırları, iç anahtarlar, bildirim kanalı sırları `secrets/*.txt` — backend + karşı uçtaki servis aynı dosyayı okur (§L.9). **İmza sırları env değildir:** TRON'un tohumu ve sıcak anahtarı `secrets/tron_*.txt` (T163, her stack'te), Ethereum'unkiler `secrets/ethereum_*.txt` (T150, yalnız `ethereum` profiliyle); compose `secrets:` ile her biri yalnız kendi servisine bağlanır — bkz. [`secrets/README.md`](../secrets/README.md), çevrimdışı yedek §L
- `scripts/git-hooks/pre-commit` — staged içerikte sır kalıbı bulursa **commit'i** bloklar (`bash scripts/git-hooks/install.sh` ile kurulur)

`docker-compose.yml` yalnız `${VAR}` referansı taşır. Her servis **yalnız kendi** env'ini alır. TRON'un tohumu ve sıcak anahtarı yalnız blockchain sidecar'a, Ethereum'un tohumu ve anahtarları yalnız Ethereum servisine **Docker secret** olarak gider (T163, T150, K7) — backend imza materyalini hiç görmez (F4 gate check garantisi).

### G.2 Adımlar

```bash
# 0) Hook'lar (yeni clone sonrası bir kez)
bash scripts/git-hooks/install.sh

# 1) .env'i şablondan üret ve doldur (§A'daki 19 + §B'deki secret'lar + §G.0 dış değerler)
cp .env.example .env
#    Rastgele secret üretimi:  openssl rand -hex 32
#    PUBLIC_ORIGIN ve STEAM_OPENID_* → http://localhost:8080
#    Sır DOSYALARI (T163/T171a/T171b — env'de değiller): secrets/README.md
#    "Geliştirme ortamı, sıfırdan" — DB/Redis/Grafana parolaları dahil, compose
#    hepsinin var olmasını ister (yoksa Docker yerine dizin açar, servis açılmaz)

# 2) Veritabanı + Redis
docker compose -f docker-compose.yml up -d skinora-db skinora-redis
#    healthy olmasını bekleyin:
docker inspect --format '{{.State.Health.Status}}' skinora-db

# 3) Şema (host'tan; backend auto-migrate ETMEZ)
cd backend
# T171b — parola secrets/mssql_sa_password.txt'ten okunur, ekrana yazılmaz (host'taki Development aracı)
ConnectionStrings__DefaultConnection="Server=localhost,1433;Database=Skinora;User Id=sa;Password=$(cat ../secrets/mssql_sa_password.txt);TrustServerCertificate=True;" \
  dotnet ef database update \
    --project src/Skinora.Shared/Skinora.Shared.csproj \
    --startup-project src/Skinora.API/Skinora.API.csproj \
    --context AppDbContext
cd ..

# 4) Tüm stack — -f ZORUNLU (bkz. G.3)
docker compose -f docker-compose.yml up -d --build --wait

# 5) Steam ile giriş yapın → http://localhost:8080

# 6) Süper admin (scripts/bootstrap/README.md)
#    Sonrasında çıkış+giriş yapın: super_admin claim'i yeni token'da gelir
```

### G.3 `-f docker-compose.yml` neden zorunlu

Çıplak `docker compose up` komutu `docker-compose.override.yml`'i de katmanlar. Override, frontend ve iki sidecar'a host kaynağını bind-mount eder (`./frontend:/app` vb.) — ama bu imajlar **production build**'dir (Next.js `.next/standalone`, sidecar `dist/`). Bind mount entrypoint'leri gizler ve container'lar açılmaz. Override bir **dev şablonu**dur; gerçek çalıştırmada devre dışı bırakılır.

Aynı sebeple `NEXT_PUBLIC_API_URL`'in compose'daki runtime değeri **etkisizdir**: Next.js `NEXT_PUBLIC_*`'ı build-time inline eder ve frontend Dockerfile'ı build-arg almaz. İmaj same-origin default'larıyla (`/api/v1`, `/hubs`) build edilmiştir — nginx tek-origin kurulumunda doğru olan da budur.

### G.4 Doğrulama

| # | Kontrol | Beklenen |
|---|---|---|
| 1 | `docker compose -f docker-compose.yml ps` | tüm servisler `healthy` |
| 2 | `curl http://localhost:8080/health` | 200 |
| 3 | `docker logs skinora-backend` | fail-fast **yok**; `SettingsBootstrap` 19 anahtarı configured yaptı |
| 4 | `curl http://localhost:5100/health` | 200 döner ve `status: healthy` der — ama **bu satır bir bağlantı kanıtı DEĞİLDİR** (ölçüm 2026-08-23): tek check `steam-api`'nin sonucu kaynakta sabittir (`sidecar-steam/src/health/HealthController.ts:29`, mesaj *"Connectivity probe deferred to T67"*), yani uç Steam'e hiç çıkmaz ve 200'den başkasını döndüremez. Aynısı blockchain sidecar'ın `tron-node` / `hot-wallet` check'leri için de geçerlidir. Bu satır yalnız **sürecin ayakta ve HTTP'ye cevap verir** olduğunu gösterir; bot kimlik bilgisi **beklenmez** (T133). Gerçek bağlantı kanıtı **kontrol 5–6'daki log satırlarıdır**. Backlog: `SidecarHealthChecksArePlacebo` |
| 5 | `docker logs skinora-steam-sidecar` | `Steam sidecar listening {port: 5100}`; bot/credential satırı **yok** |
| 6 | `docker logs skinora-blockchain-sidecar` | nile bağlantısı + USDT/USDC allowlist dolu + `Energy delegation:` satırı beklenen kilit sahibini gösteriyor (§C.2 adım 10) |
| 7 | Tarayıcı → `http://localhost:8080` | gerçek Steam login, profil adı/avatar gerçek |
| 8 | `GET /api/v1/admin/settings` | **66** giriş — 64 `SystemSetting` satırı (`SeedDataTests` bu sayıyı assert eder) + ortam değişkeninden okunan 2 cüzdan adresi (`isEditable: false`, değerleri `HOT_WALLET_ADDRESS`/`COLD_WALLET_ADDRESS` boşsa `null`); başarılı boot'ta **hiçbir satırın `value`'su null değildir**. Yanıt `isConfigured` **taşımaz** (07 §9.8 gereği configured'lık bilinçli olarak projekte edilmez; gözlenebilir vekil `value != null`), dolayısıyla 45 seed + 19 env dağılımı bu uçtan **okunamaz** — 19'un kanıtı kontrol 3'teki `SystemSetting bootstrap complete — {N} env-hydrated` log satırı, 45'inki `SELECT COUNT(*) FROM SystemSettings WHERE IsConfigured = 1` (seed sonrası, boot öncesi) |
| 9 | Envanter listesi | gerçek CS2 envanteri (`steam-inventory` limiti 5/dk) |
| 10 | Happy path — **tek oturumda gözlenebilen** kısım | işlem oluşturma → alıcı kabulü (`POST /transactions/:id/accept`; trade URL + iade adresi, alıcının MA'sı canlı probe ile doğrulanır) → `ACCEPTED` → satıcı hazırlık onayı (`POST /transactions/:id/confirm-ready`; item hâlâ tradeable + alıcı MA aktif + alıcı envanterinin **baseline**'ı alınır) → `SELLER_CONFIRMED` — **deposit adresi alıcıya ancak burada açılır** → ödeme izleyicisi **aynı geçişte otomatik kurulur** (T139; kurulum kanıtı aşağıdaki notta) → Nile USDT transferi → `payment-detected` → 20 blok → `payment-confirmed` → `PAYMENT_RECEIVED` (+ `DeliveryDeadline` kurulur) → **satıcı item'ı doğrudan alıcıya gönderir** (detay yanıtındaki `steamTradeOfferUrl` = alıcının kendi trade URL'i, **yalnız satıcıya** döner; platform trade offer oluşturmaz, taraf değildir — 02 §2.2 adım 6) → alıcı "teslim aldım" (`POST /transactions/:id/confirm-receipt`) → `ITEM_DELIVERED`, `PayoutEligibleAt` damgalandı |
| 10a | Mutabakat kuyruğu — **pencere dolduktan sonra** | `settlement-verification` (cron `*/10 * * * * *`; T172r: süre bitiminin 10 dk öncesinden 2 sa sonrasına 20 sn'de bir, sonra 15 dk'da bir) alıcının **teklif listesini** okur ve eşyanın izini arar → iz korumasız bağlamda (2) iki ayrı okumada, en az 10 dk arayla görülürse `SettlementVerifiedAt` damgalanır (§I.6) → `seller-payout-queue` (cron `* * * * *`) `SELLER_PAYOUT` satırını kuyruklar → `OutgoingTransferDispatchJob` yayınlar, `OutgoingTransferConfirmationJob` on-chain onaylar, `PayoutCompletedConsumer` `Complete` geçişini ateşler → `COMPLETED`. **Tek oturumda gözlenemez:** `payout_settlement_days` varsayılanı 7 gün (T172g; öncesi 8), **tabanı 7** (`SystemSettingsValidator.MinimumSettlementDays`, 02 §16.2) — admin altına inemez, ayardan kısaltılamaz. Kuyruğu aynı gün görmek için aşağıdaki prova kısayolu |


> **§G.4 kontrolleri 1–9 + satıcı uygunluğu 2026-08-29'da koşuldu (prova provası — alıcı bacağı MA beklemesi yüzünden koşulamadı).** Sonuçlar: `:8080/health` 200 · `SystemSetting bootstrap complete`, fail-fast yok · `:5100/health` `steam-api reachable` · steam sidecar `listening`, bot/credential satırı yok · blockchain sidecar `network: nile` · `GET /admin/settings` **63 satır / 0 null** (o günkü sayı; bugün 64 satır + 2 env girişi) · `GET /steam/inventory` **gerçek CS2 envanteri** (`Tec-9 | Groundwater`, `assetId 18514036356`). **Kontrol 7 (tarayıcıda Steam girişi) bu turda koşulmadı** — JWT enjeksiyon yolu kullanıldı, o yol OpenID callback'ini atlar.
>
> **Satıcı uygunluğu (`GET /transactions/eligibility`) prova gününden ÖNCE okunmalıdır.** Bu turda okundu ve tek bir engel çıktı: `SELLER_WALLET_ADDRESS_MISSING` → adres kaydedildikten sonra `PAYOUT_ADDRESS_COOLDOWN_ACTIVE` (24 saat). Ayrıntı ve zamanlama kuralı §G.5'te. Diğer kapılar temizdi: MA aktif · eşzamanlı 0/5 · iptal cooldown'ı yok · yeni hesap limiti 0/3.

> **Kontrol 10'un ödeme bacağı artık otomatik kurulur (T139).** `confirm-ready` geçişi, geçişle aynı `SaveChanges` içinde `PaymentMonitorStartRequestedEvent`'i outbox'a yazar; `PaymentMonitorStartDispatcher` bunu tüketip sidecar'ın `POST /api/monitor/start` ucunu çağırır ve `EnsurePaymentMonitorJob` (cron `* * * * *`) açık penceredeki her adresi her dakika **yeniden** kurar — yani backend ya da sidecar prova sırasında yeniden başlarsa izleyici kendi kendine geri gelir. Bu satır T133b provasında ölçülen boşluğun kapanmasıdır: o tarihte `POST /api/monitor/start`'ı çağıran hiçbir backend kodu yoktu ve prova `SELLER_CONFIRMED`'da sessizce dururdu.
>
> **Kurulduğunu doğrulayın** (Nile transferini göndermeden önce — izleyici kurulu değilse transfer `payment-detected` üretmez):
>
> ```bash
> docker logs skinora-backend   2>&1 | grep "Payment monitor armed with sidecar"
> docker logs skinora-blockchain-sidecar 2>&1 | grep "Monitor started"
> curl -s http://localhost:5200/metrics | grep skinora_blockchain_active_monitors
> ```
>
> Üç kanıt da aynı şeyi söylemelidir: adres kayıtlı ve `skinora_blockchain_active_monitors` ≥ 1. Hiçbiri görünmüyorsa outbox teslimi düşmüş demektir — bir dakika bekleyin (reconciler kurar) ve `EnsurePaymentMonitorJob complete: ... armed=` log satırını arayın. `PaymentAddress` satırı hiç yoksa izleyici de kurulamaz; önce `ensure-payment-address` job'ının adresi tahsis etmesini bekleyin.
>
> **Pencerenin kapanışı da gözlenebilir:** işlem terminal olduğunda veya depozit sweep edildiğinde aynı reconciler `POST /api/monitor/stop` çağırır ve satırı `MonitoringStatus = STOPPED` damgalar. Prova sonunda `SELECT MonitoringStatus FROM PaymentAddresses WHERE TransactionId = '<transaction-id>'` → `STOPPED` beklenir; `ACTIVE` kalmışsa disarm kolu çalışmamıştır.

> **Kontrol 10a'nın prova kısayolu.** Mutabakat penceresi bir ayar değişikliğiyle kısaltılamaz — `payout_settlement_days` için 7 günlük taban `SystemSettingsValidator`'da sert kuraldır (02 §16.2) ve Steam'in 7 günlük trade geri alma penceresini kapatmak için vardır (02 §4.5.1). Kuyruğu aynı oturumda görmek isteyen prova, **yalnız provada**, işlemin uygunluk saatini geri alır:
>
> ```sql
> UPDATE Transactions SET PayoutEligibleAt = SYSUTCDATETIME() WHERE Id = '<transaction-id>';
> ```
>
> Kısayol hiçbir guard'ı zayıflatmaz ve **kuyruğu doğrudan açmaz**: `UPDATE` satırı yalnız `settlement-verification`'a **aday** yapar (o iş `PayoutEligibleAt`'ten 10 dk önce okumaya başlar, ondan önce karar vermez — T172r). `SettlementVerificationJob` alıcının envanterini **gerçekten** yeniden okur (item alıcıda kesin olarak bulunamazsa satıcınınkini de) ve `SettlementVerifiedAt`'i ancak item alıcıda durduğu için damgalar; `seller-payout-queue` ise o damgayı **önkoşul** olarak arar (`SettlementVerifiedAt != null`, `SellerPayoutQueueJob`). Yani doğrulama kuyruğun ardılı değil **öncülüdür** ve kuyruk tek adımda değil **iki iş turunda** görünür (≤10 sn + ≤1 dk; iki görüşün arası ayrıca ≥ 10 dk). Sahte olan tek şey saattir — verdict değil. **Üretimde yapılmaz:** orada beklemenin kendisi korumanın parçasıdır.
>
> **T172g — kısayol yalnız ilk görüşü öne çeker.** Mutabakat artık iki ayrı okumada, en az 10 dk arayla (T172r; öncesi 60) bağlam 2'de görülmeyi ister (§I.6); `UPDATE PayoutEligibleAt` okumayı başlatır ama ikinci görüşü atlatmaz ve `settlement.unprotected_second_sighting_minutes` 0 yapılamaz (varsayılana düşer). Prova bu yüzden kısayoldan sonra en az 10 dk bekler. Sidecar taklidinde korumayı bitirmek için `expire-protection` komutu vardır (§K.9). Eşya izsiz ya da taban alınmamışsa (`SETTLEMENT_UNTRACEABLE_ITEM` / `NoDeliveryReference`) kısayol işlemez.
>
> **Kısayolun ön koşulu.** Alıcının **teklif listesi** (eski sürümde: Steam envanteri) hem `confirm-ready` anında (taban alınırken) hem de mutabakat turunda **okunabilir** olmalıdır. Değilse işlemin teslimat referansı oluşmaz, verdict `NoDeliveryReference` olur ve satır kuyruğa girmek yerine **eskale edilir** (§I.5) — kısayol beklendiği gibi çalışmaz ve bunu söyleyen bir hata mesajı da yoktur.
>
> **Kontrol 10 bilinçli olarak alıcı onayı yolundan geçer.** 02 §9.2'nin ikinci yolu (envanter kanıtı) launch'ta otomatik para hareketine bağlı değildir — `delivery.inventory_evidence_auto_release_enabled` kapalıyken kanıt üretilir ve kaydedilir ama teslimatı tek başına onaylamaz (§H). Alıcı onayı bu kapıdan etkilenmez, dolayısıyla provanın kendiliğinden ilerleyen tek yolu odur. Envanter kanıtı bacağını da görmek isteyen prova `DeliveryEvidenceCaptures` satırlarını okur (§H.3 sorgusu).

### G.5 Bilinen tuzaklar

> **Prova raporu:** son canlı prova ve bulguları [`Docs/TEST_REPORTS/REHEARSAL_2026-09-02.md`](TEST_REPORTS/REHEARSAL_2026-09-02.md)'de; §8 prova öncesi kontrol listesidir.

- **⛔ PROVA HESAPLARININ İKİSİ DE “limited” OLMAMALI — 2026-09-02'de canlı provada ölçüldü ve provayı tam da teslimat adımında durdurdu.** Steam, **en az 5 USD** harcamamış hesabı *limited* sayar ve **takas etmesini tümüyle engeller**. Bu, MA'dan ve trade hold'dan **bağımsız** bir kapıdır.
  **✅ 2026-09-14 itibarıyla platform bu kısıtı OKUYOR** (08 §2.2a): üç kapının üçü de sorguluyor, kısıtlı hesap kabul/ilan/hazırlık adımında **kendi hata koduyla** reddediliyor ve kullanıcıya ne yapması gerektiği söyleniyor. Aşağıdaki prova kontrolü yine de geçerli — ürün artık engeli erken söylüyor ama **kısıtı kaldıran yine harcamadır**, ve provayı kısıtlı hesapla kurmak yalnız kapıya çarpmakla sonuçlanır. **Eski durum (tarihsel):** platform kısıtı hiç okumuyordu, tüm kapılar geçiliyordu ve engel ancak satıcı trade offer'ı açmaya çalıştığında görünüyordu — o noktada alıcının parası çoktan zincirde onaylanmış oluyordu.
  **Neden MA probu bunu yakalamıyor:** `GetTradeHoldDurations` *“takas ne kadar bekletilir”* sorusuna cevap verir, *“bu hesap takas edebilir mi”* sorusuna değil; limited hesap da `escrow_end_duration_seconds = 0` döndürür. `TradeHoldService.ts:8-13` MA'yı bu değerden **çıkardığını** kendi yorumunda söylüyor — çıkarımın üçüncü adımı (“demek ki takas edebilir”) yanlıştır.
  **Prova öncesi kontrol (ucuz, tek komut, HER İKİ hesap için):**
  ```bash
  curl -s "https://steamcommunity.com/profiles/<steamid64>?xml=1" | grep -o '<isLimitedAccount>[01]</isLimitedAccount>'
  # 0 = takas edebilir · 1 = LIMITED, prova bu hesapla teslimat adımını GEÇEMEZ
  ```
  **⚠️ Bu uç GÜVENİLİR DEĞİL — tek okumaya karar bağlamayın (2026-09-02'de iki kez yanlış alarm verdi).** Ürün tarafında aynı kural koda geçti: `1` tek okumada bağlayıcı, `0` varsayılan **3 ardışık** örnekle teyit ediliyor (08 §2.2a). Buradaki **5** insan prosedürüdür ve tek seferlik koştuğu için daha katı kalabilir. Profil XML'i arada bir `0` döndürüyor (bayat/CDN'li cevap) ve hemen ardından yine `1` diyor. İki turda da “limit kalktı” sanıldı, peş peşe 5 örnekleme ikisini de yalanladı. **Kural: en az 5 ardışık okuma aynı değeri vermeden karar vermeyin**, ve nihai testi ürün üzerinden yapın (trade offer sayfası açılıyor mu).

  **İkinci kapı: 15 GÜNLÜK BEKLEME.** Limited kalksa bile Steam ayrıca hesap yaşı / Steam Guard süresi için **15 gün** bekletiyor. Yani takas edebilirlik **üç bağımsız koşul**: (1) limited değil · (2) 15 gün dolmuş · (3) escrow bekletmesi 0 (MA, 7 gün). **Prova hesabı açılırken sayaç (2) için de başlar** — hesabı prova gününden **en az 15 gün önce** açın ve 5 USD'yi o zaman harcayın.
  **Çözümü beklemekle olmaz, harcamayla olur:** hesaba gerçek bir ödeme yöntemiyle 5+ USD (cüzdan yüklemesi veya oyun). **Prova gününden önce yapılmalı.**
  **Bedeli neden ağır:** teslimat süresi dolunca tarama turu item'ı satıcıda bulur, işlemi iptal eder ve **kusuru SATICIYA yazar** (03 §4.4) — oysa engel tamamen alıcının hesap kısıtıdır. Süre dolmadan admin iptali (02 §16, `CANCEL_TRANSACTIONS`) bu kusuru önler.

- **Steam trade hold (en büyük risk).** Prova hesaplarında Mobile Authenticator 7 günden yeniyse Steam trade'i 15 günlük kendi escrow'una alır (02 §9.1). Riskin iki ayrı yüzü vardır ve P2P'de ağır olanı ikincisidir:
  - **Platform kapıları — üç tane, ama ikisi canlı.** Satıcı için işlem oluştururken (`TransactionEligibilityService`), alıcı için hem kabul (`TransactionAcceptanceService`) hem **hazırlık onayı** (`TransactionReadinessService`) adımında. **Alıcı tarafındaki iki kapı** canlı `GetTradeHoldDurations` probuyla çalışır (U17 `SidecarTradeHoldChecker`, WP6) ve **fail-closed**'dır: Steam sorgulanamazsa 503 `STEAM_UNAVAILABLE`, MA aktif değilse işlem ilerlemez. **Satıcı kapısı Steam'e hiç çıkmaz** — kalıcı `User.MobileAuthenticatorVerified` bayrağını okur (bayrak U17 trade-URL kaydında yazılır) ve MA yoksa `MOBILE_AUTHENTICATOR_REQUIRED` döner; yani **bayat bir `true` satıcıyı geçirebilir**. Alıcı tarafının canlı probe kullanmasının sebebi tam olarak bu bayatlama riskidir. Provada satıcının MA'sını Steam üzerinden **kendiniz** teyit edin, platformun geçirmesine güvenmeyin.
  - **Steam'in kendi hold'u.** Kapıları geçen bir işlemde bile, trade'i **satıcı** gönderdiği için (02 §2.2 adım 6) taraflardan birindeki hold item'ı 15 gün Steam escrow'unda tutar. Platform bu trade'e taraf değildir — onu göremez, hızlandıramaz. Kontrol 10 `PAYMENT_RECEIVED`'da durur ve `delivery_timeout_minutes` dolduğunda tarama turu **ne gördüğüne göre** davranır (§H.2): item satıcının envanterinde duruyorsa iptal + alıcıya iade + satıcıya kusur (03 §4.4); envanterinden düşmüş ama alıcıda belirmemişse iptal **etmez**, dispute'a yükseltir (02 §9.2). İkisi de provanın happy path'ini bitirir. Custodial modelde bu riskin ağır tarafı alıcıydı; P2P'de **satıcıdır**.

  Her iki prova hesabının da MA yaşını **baştan** kontrol edin — hold ortaya çıktıktan sonra provayı kurtaran bir yol yoktur.

  **MA'nın 7 günü dolmadan prova BAŞLATILAMAZ — ve bu, bekleyerek çözülür, kısayolla değil (2026-08-29'da ölçüldü).** Alıcı kapıları `User.MobileAuthenticatorVerified` bayrağını **okumuyor**; `TransactionAcceptanceService.cs:209` bunu yorumunda açıkça yazıyor (*"Live probe, not the persisted `User.MobileAuthenticatorVerified` flag"*), `TransactionReadinessService` de aynı canlı probe'u kullanıyor. Dolayısıyla **bayrağı veritabanında elle `1` yapmak kapıyı AÇMAZ** — denendi, işe yaramadı, geri alındı. Bayrak yalnız **satıcı** kapısını (`TransactionEligibilityService`) besler. Beklenecek tarih Steam'in verdiği `escrow_end_date` **değildir**: o alan *şimdi başlatılacak bir takasın* bitişidir (ölçümde MA 4 günlükken 15 gün sonrası), MA'nın geçerli olacağı tarih ise **MA'nın etkinleştirildiği gün + 7**. İkisi karıştırılırsa prova gereksiz yere ~2 hafta ertelenir.

- **Alıcının envanteri okunamıyorsa prova DURMAZ — CS2 kurmayın (2026-08-29'da ölçüldü).** `TransactionReadinessService` Stage 6 teslimat referansını **bilerek non-blocking** tutuyor (*"Blocking here would punish both parties for the buyer's privacy setting"*, 03 §2.3 adım 3). Sonucu: kanıt yolu kapanır ve teslimat yalnız **alıcı onayıyla** ilerler (02 §9.2) — ki §G.4 kontrol 10 zaten o yoldan geçiyor. Prova hesabına yalnız envanter açılsın diye ~30 GB CS2 indirmek **gereksizdir**. **401'i teşhis ederken:** `730/2` 401 verip `753/6` 200 veriyorsa sebep gizlilik değil, o hesapta **CS2 envanterinin hiç olmamasıdır** (oyun bir kez bile çalıştırılmamış); gizlilik kapalıysa ikisi de 401 verir.
- **⚠️ PROVA SONRASI GERİ ALINACAK: `auth.min_steam_account_age_days` 30 → 1 (2026-08-29'da değiştirildi).** Prova hesabının Steam hesabı 4 günlüktü ve **giriş kapısında** duruyordu, bu yüzden eşik admin API üzerinden `1`'e çekildi (audit kaydı var). **Bu bir prova ayarıdır ve unutulursa yaş kapısı üretimde fiilen açık kalır** — 30 günlük eşik, taze hesapla dolandırıcılığın ilk bariyeridir (02 §14.3). Prova biter bitmez AD9'dan **30**'a geri alın ve DB'den teyit edin. Bu satır, değişikliğin hiçbir yerde yazılı olmadığı fark edildiği için eklendi; ölçülmeyen bir geri alma, yapılmamış bir geri almadır. **T166:** repodaki üretim değeri zaten 30'dur (seed + T30 migration; yeni veritabanı 30 ile açılır). Elle düşürülmüş bir veritabanını artık backend her açılışta söyler: `Development` dışındaki ortamda değer 30'un altındaysa `Age gate BelowProduction …` uyarısı basılır (§F (c)). Uyarı yalnız teşhistir, açılışı durdurmaz — prova yığını da `Production` ortamıyla çalışıyor ve 1 değeri şimdilik bilerek duruyor (2026-09-30 sahip kararı).

- **Prova öncesi kod/imaj kontrol listesi ([#306](https://github.com/turkerurganci/Skinora/pull/306) sonrası).** Provanın üç adımı, kodun kendisi düzeltilmeden geçilemiyordu; düzeltmeler merge edildi ama **çalışan imajlara ancak yeniden kurulumla** girer:
  1. `.env` → `TRONSCAN_TX_BASE_URL=https://nile.tronscan.org/#/transaction/`. Boş bırakılırsa ekrandaki her işlem hash'i **mainnet** gezginine gider ve provada hiçbir şey bulunmaz. **Build-time değer** — sonradan değiştirmek yeni bir frontend imajı gerektirir.
  2. `StablecoinContracts__Usdt` ek giriş **istemez** — mevcut `TRON_USDT_CONTRACT`'tan besleniyor. Ama backend imajı yeniden kurulmadan düzeltme devreye girmez ve **eski imaj ödemeyi sessizce otomatik iadeye gönderir**.
  3. `docker compose -f docker-compose.yml up -d --build --wait` → ardından **mutlaka** `docker compose restart skinora-reverse-proxy` (bir alttaki bayat upstream IP tuzağı) **ve `docker compose restart skinora-grafana`** (bir alttaki ölü alarm tuzağı).
  4. Doğrulama, "healthy" değil **davranış**: `GET /api/v1/transactions/params` → `paymentTimeout.minHours` **0 DEĞİL** (0 görüyorsanız eski imaj çalışıyor). **2026-08-29'da koşuldu: `minHours: 1` döndü, ayrıca backend `StablecoinContracts__Usdt` ile sidecar `TRON_USDT_CONTRACT` aynı Nile adresini taşıyor ve frontend bundle'ında `nile.tronscan.org` gömülü — #306'nın üç yarısı da canlı.**

- **⏳ PROVADAN 24 SAAT ÖNCE YAPILMASI GEREKEN TEK ŞEY: satıcının ödeme adresi (2026-08-29'da ölçüldü).** İlan açma yolu iki kapıdan geçiyor ve ikincisi **zaman** kapısıdır. `POST /transactions` önce `SELLER_WALLET_ADDRESS_MISSING` ile 422 döner; adres `PUT /users/me/wallet/seller` ile kaydedilince kapı `PAYOUT_ADDRESS_COOLDOWN_ACTIVE`'e dönüşür ve **`wallet.payout_address_cooldown_hours` = 24 saat** boyunca açılmaz. Yani **adres prova günü girilirse prova bir gün kayar** — ayarın kendisi bir güvenlik kararıdır, kısayolu yoktur. Prova hesabının uygunluğu `GET /api/v1/transactions/eligibility` ile önceden okunabilir; `reasons` boş olmalıdır.

- **⚠️ TERSİ DE DOĞRU: alıcı prova öncesinde profil iade adresine DOKUNMAMALI (2026-08-29'da kod okunarak ölçüldü).** Sezgi "alıcı da adresini önceden girsin" der; **yanlıştır.** Kabul adımı iade adresini **işlem bazlı anlık görüntü** olarak alır (WP12/T90 K4 — profil `DefaultRefundAddress` yazılmaz, profil cooldown'ı başlamaz), yani alıcının profilde adresi **olması gerekmez**. Ama `TransactionAcceptanceService` Stage 5 kapısı **profil** cooldown'ına bakar (T146'dan beri alıcının işlemin ağındaki `UserWalletAddress` `REFUND` satırının `ChangedAt`'i; T147'ye kadar TRON — T146 öncesi `RefundAddressChangedAt`): alıcı iyi niyetle profilinden adres girerse **kabul 24 saat bloke olur**. Adresi olmayan alıcı bloke değildir (satır yok → kapı geçer). Başka ağın (Ethereum) iade adresini değiştirmek TRON kabulünü bloke etmez.


- **Grafana'nın ölü alarmları — yeniden kurmak YETMEZ, container'ı yeniden başlatın (2026-08-29'da ölçüldü).** [#307](https://github.com/turkerurganci/Skinora/pull/307) `datasources/prometheus.yml`'ye `uid: prometheus` ekledi, ama `docker compose -f docker-compose.yml up -d --build --wait` **Grafana'yı yeniden başlatmaz**: servis tanımı değişmemiştir, değişen tek şey mount edilen volume'ün *içeriği*dir. Render servisi (`skinora-grafana-provisioning`, §G.6) volume'ü günceller; Grafana provisioning'i **yalnız açılışta** okur. **Ölçüm:** render 13:12'de koştu, Grafana 18 saattir ayaktaydı, yedi kuralın yedisi de hâlâ `health: error / failed to build query 'A': data source not found` idi — yani düzeltme merge edilmiş, imajlar tazelenmiş, stack 11/11 `healthy`, **ve alarmlar hâlâ ölü**. `docker compose -f docker-compose.yml restart skinora-grafana` sonrası yedisi de **ilk kez** `health: ok` oldu. **Kanıt "healthy" değil, kuralın kendi sağlığıdır:**

  ```bash
  curl -s -u "admin:$(cat secrets/grafana_admin_password.txt)" \
    http://localhost:3001/api/prometheus/grafana/api/v1/rules \
    | grep -c '"health":"error"'   # 0 olmalı
  ```

  Yeniden başlatmanın hemen ardından kısa süre `firing` görmek normaldir — hata döneminden **devreden** durumdur; bir değerlendirme turu sonra (1-2 dk) `inactive`'e döner. §G.6 bu adımı zaten `--force-recreate skinora-grafana` olarak yazıyordu, ama yukarıdaki prova kontrol listesi onu çağırmıyordu; iki bölüm pratikte çelişiyordu.
- **nginx'in bayat upstream IP'si — yeniden kurduktan sonra reverse proxy'yi yeniden başlatın (2026-08-23'te ölçüldü).** `docker compose up -d --build` backend ve frontend container'larını **yeniden yaratır** ve yeni IP alırlar; `skinora-reverse-proxy` değişmediği için **yeniden başlatılmaz** ve eski IP'leri tutmaya devam eder. Sebep [`nginx/nginx.conf:29-34`](../nginx/nginx.conf#L29-L34)'te: `upstream` blokları hostname taşıyor (`skinora-backend:5000`, `skinora-frontend:3000`) ve dosyada **`resolver` direktifi yok** — nginx bu adları config yüklenirken **bir kez** çözer ve süreç ömrü boyunca saklar.

  **Tuzağı tehlikeli yapan şey belirtisi:** `docker compose ps` **11/11 `healthy`** der, `--wait` başarıyla döner, backend ve frontend kendi portlarında (`:5000`, `:3000`) doğru cevap verir — ama tek giriş kapısı olan `:8080` **502** döndürür. nginx'in kendi healthcheck'i bunu göremez, çünkü `docker-compose.yml`'de `wget http://127.0.0.1:80/nginx-health` olarak tanımlıdır: **kendi kendine** bakan, upstream'e hiç dokunmayan bir kontrol. Yani container "sağlıklı"lığını yapısal olarak upstream'den bağımsız ilan eder.

  **Çözüm:** `docker compose -f docker-compose.yml restart skinora-reverse-proxy`. **Teşhis:** `docker logs skinora-reverse-proxy` içinde `connect() failed (111: Connection refused) while connecting to upstream, upstream: "http://172.20.0.X:5000/..."` satırındaki IP ile `docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' skinora-backend` çıktısını karşılaştırın; tutmuyorsa tuzak budur.
- **Nile kontratları.** Testnet USDT/USDC adresleri sabit değildir; faucet'in verdiğini kullanın ve sidecar'ın bakiye çağrısıyla teyit edin. Boş bırakılırsa allowlist boş kalır.
- **Energy (2026-09-17 ölçüldü).** Nile test USDT'sinde enerjiyi kontrat sahibi öder, ama akış yine **transferin tamamı** için plan yapar (08 §3.3). Bir transfer 14.584 enerji ister → 14.584 ÷ 73,7 × 1,1 ≈ **218 TRX** devretme gerekir; hot cüzdandaki 100 TRX'lik kilit buna yetmediği için Nile'da her sweep/iade **yakma yoluna** düşer: hiç TRX almamış depozit için hesap açma 1,1 TRX (sweeper öder) + depozite 1.604.239 SUN (~1,6 TRX). Sahip ödediği için bu TRX yakılmaz, depozitte kalır. Hot cüzdanda işlem başına ~3 TRX bulunsun; sabit 15 TRX yedeği yalnız zincir probları okunamazsa gider.
- **`SteamMarket__Provider`.** Provada `logging` (default) bırakmak önerilir — PRICE_DEVIATION sessiz kalır ve `steamcommunity.com`'a çıkılmaz (§C.1).
- **Hangfire dashboard.** nginx `/hangfire`'ı proxy'lemez (`/` frontend'e gider); doğrudan `http://localhost:5000/hangfire` kullanın.

### G.6 Grafana provisioning render adımı

`skinora-grafana` artık `./infra/grafana/provisioning` dizinini **doğrudan mount etmez**; `skinora-grafana-provisioning` adlı tek seferlik bir servis dizini bir volume'e kopyalar, `${TELEGRAM_BOT_TOKEN}` / `${TELEGRAM_CHAT_ID}` / `${ALERT_EMAIL_TO}` yer tutucularını doldurur ve çıkar (T171a: token Docker secret `telegram_bot_token` dosyasından okunur; dosyanın yerinde dizin varsa `TELEGRAM_BOT_TOKEN_UNREADABLE` ile durur). Grafana bu **render edilmiş kopyayı** okur (`depends_on: service_completed_successfully`).

**Neden:** Grafana'nın kendi `${VAR}` interpolasyonu, yerine koyduğu değeri yeniden tipler. Telegram chat ID'leri her zaman numeriktir → JSON *number* olarak gelir → entegrasyonun *string* alanına oturmaz:

```
cannot unmarshal number into Go struct field Config.chatid of type string
```

Grafana bunun üzerine startup'ı iptal eder. `grafana/grafana:11.3.0` üzerinde ölçüldü: literal tırnaklı chat id ile **açılıyor**, `${VAR}` ve `$__env{VAR}` ile **açılmıyor**. Render'ı Grafana dosyayı ayrıştırmadan önce yapmak değeri YAML tırnakları içinde bırakır, string olarak kalır.

**Sonuçları:**
- Provisioning dosyalarını değiştirdikten sonra render'ı yeniden koşturun: `docker compose -f docker-compose.yml up -d --force-recreate skinora-grafana` (bağımlılık zinciri render'ı otomatik tetikler).
- `TELEGRAM_*` boş bırakılamaz — bkz. §B. Gerçek bot yoksa lokal provada boş olmayan herhangi bir değer yeterlidir.
- Render adımı ayrıca `plugins/` dizinini oluşturur (Grafana yokluğunda hata log'lar; zararsız ama gürültülü).

---

## H. Launch checklist — teslimat kanıtı doğrulama kapısı (T125)

> **Sahiplik:** T125 (11 §P3 kabul kriteri) · **Kaynak ölçüm:** [`INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md`](INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md) §7 · **İş kuralı:** 02 §9.2

**Kapı bu:** `delivery.inventory_evidence_auto_release_enabled` (bool, seed default **`false`**). Bu ayar `false` iken envanter kanıtına dayalı **otomatik para bırakma açılmaz**.

> **T172d — Steam taklidi bu kapının kanıtı değildir.** Deneme yayınında Steam taklidi (§K.9) açıkken üretilen teslimat kanıtları (`[TAKLİT]` işlemler) kapıyı açma kararında sayılmaz; "ilk N gerçek teslimat" yalnız overlay kapalıyken gerçek Steam takaslarından sayılır.

### H.1 Neden bir kapı var

T122'nin canlı Steam ölçümü, iki gerçek hesap arasında **trade yapılamadığı** için üç bilinmeyeni kapatamadı (runbook §7):

| # | Bilinmeyen | T125'e etkisi |
|---|---|---|
| B1 | Kabul → item'ın alıcı envanterinde görünmesi arasındaki gecikme | Kanıtın ne zaman aranacağını belirler; mantığı değil **sabiti** etkiler |
| B2 | `assetid`'nin trade'de gerçekten değişmesi | Alıcı tarafında sınıf bazlı eşleşmenin gerekçesi (ikincil kaynak var, ölçüm yok) |
| B3 | `Item Certificate`'in trade'i hayatta kalması | İleride daha güçlü bir eşleştirme anahtarı olabilir; bugün kullanılmıyor. **T172g (2026-12-08): ölçüldü, kapandı — sertifika iz olarak kullanılıyor (§H.5)** |

Proje sahibi kararı (2026-08-13): manuel spike yerine **ölçüm üretimden gelsin**. İlk gerçek teslimatlarda platformun ne gördüğü kaydedilir, bir insan okur, kapı **ondan sonra** açılır.

### H.2 Kapı kapalıyken ne olur / ne olmaz

| Yol | Kapı kapalı (`false`) |
|---|---|
| Alıcı "teslim aldım" onayı | **Etkilenmez.** Onay alıcının kendi aleyhinedir (parası satıcıya gider), platformun çıkarımı değildir — normal akar (02 §9.2). |
| `SELLER_ASSET_GONE ∧ INVENTORY_DELTA` | Kanıt üretilir, `DeliveryEvidenceCaptures`'a yazılır, verdict `InventoryEvidencePendingReview` olur. **Para otomatik hareket etmez.** İşlem iptal de **edilmez** — kanıt item'ın ulaştığını söylüyor. |
| **İz yolu (T172g):** `SELLER_ASSET_GONE ∧ BUYER_TRACE_SEEN` | **Kapıdan etkilenmez — işlem kapıyı beklemeden `ITEM_DELIVERED` olur** (sahip kararı 2026-12-08, §H.5). Para yine iz mutabakatından (§I.6) ve `outbound.auto_send_enabled` kapısından (§M) geçer. |
| Yanlış-teslimat imzası (`SELLER_ASSET_GONE`, delta yok; T172g: iz de yok) | **Etkilenmez.** Bu bir para hareketi değil, admin'e yükseltmedir (02 §10.1) — kapı bastırmaz. |
| Okunamayan envanter (private/unavailable) | Kapıdan bağımsız `Inconclusive`. Bilgi yokluğu asla olumsuz bulgu sayılmaz (08 §2.3). |
| Alıcının açtığı **teslim itirazı** (T130) | Aynı tur taze koşar. `InventoryEvidencePendingReview` → dispute **OPEN kalır ve eskale edilebilir**, alıcıya "teslimat kanıtı bulundu, inceleniyor" denir (03 §6.2 Sonuç E). "Teslim edildi" diye **kapatılmaz** — kapatılırsa otomatik yol kapalı, elle yol da kapalı olur ve alıcının parasının çıkışı kalmaz. |

> **Teslimat timeout'u da bu tabloya uyar (T127, 2026-08-15).** `DeliveryDeadline` dolduğunda scanner
> aynı turu çalıştırır ve **yalnız turun sonucuna** göre davranır: `Delivered` → `ITEM_DELIVERED`;
> `InventoryEvidencePendingReview` → **iptal etmez, teslim de etmez** (satır burada birikir, bu bölümün
> incelemesi tam olarak o satırları okur); yanlış-teslimat imzası → dispute'a yükseltir; okunamayan
> envanter → hiçbir şey yapmaz, sonraki taramada tekrar dener. İptal **tek bir** olumlu kanıtla üretilir:
> satıcının envanteri okunabildi **ve** item hâlâ orada. Kapı kapalıyken teslimatı doğrulanmış bir işlemin
> parası bu yüzden emanette bekler — bekleme, kapının kabul edilmiş maliyetidir (§H.3 ile kapatılır).

> **Biriken satırların tarama maliyeti (T127 düzeltme turu, 2026-08-15).** Kapıda bekleyen satırlar
> sorgudan çıkmadığı için tarama penceresi **deadline sırasına göre değil**, `Transaction.DeliveryRoundAt`
> ("bu satıra en son ne zaman bakıldı", NULL'lar önce) sırasına göre doldurulur; bir satır
> `Timeouts:DeliveryRoundRecheckSeconds` (varsayılan **900 sn**) geçmeden pencereye geri giremez.
> Operasyonel sonucu: (1) süresi yeni dolan bir teslimat, kaç satır birikmiş olursa olsun **ilk taramada**
> incelenir; (2) biriken satırların her biri saatte ~4 kez yeniden değerlendirilir — okunamayan bir envanter
> okunur hâle geldiğinde en geç bir saat içinde yakalanır; (3) `DeliveryEvidenceCaptures`'a yazılan satır
> sayısı da bu ritme bağlıdır, §H.3'ün sorgusu aynı işleme ait birden çok gözlem satırı görebilir —
> `ORDER BY ObservedAt` ile en güncel olan okunur.

> **Teslimat taraması (2026-10-02, `P2P-DeliveryPollingJob`).** Kapı kapalıyken artık süre sonunu beklemeden de kanıt toplanıyor: tarama her `PAYMENT_RECEIVED` işlemine en çok 10 dk'da bir bakar ve item'ın satıcıdan çıkıp alıcıya geldiğini **aynı turda** görürse `DeliveryEvidenceCaptures`'a satır yazar (verdict `InventoryEvidencePendingReview`) ve alıcıya `DELIVERY_DETECTED` bildirimi gönderir — alıcı kendi onayıyla (kapıdan bağımsız) işlemi kapatabilir. Sonuç: aşağıdaki B1 ölçümünün `ObservedAt`'ı artık teslimattan en çok ~10 dk sonrasını gösterir — aynı anda en çok 10 açık teslimat varken; tarama dakikada tek işleme baktığı için N > 10 açık teslimatta her işleme ~N dakikada bir bakılır ve `ObservedAt` o kadar gecikir (B1'i okurken o günkü açık teslimat sayısına bakın); önceden yalnız süre sonunda ya da dispute'ta yazıldığı için gecikmeyi değil kontrolün zamanını ölçüyordu. Kapı açıkken tarama işlemi doğrudan `ITEM_DELIVERED`'a geçirir (süre sonu turuyla aynı geçiş). Ayarlar `DeliveryPolling` bölümünde (`Enabled`, `BatchSize` = 1, `RecheckSeconds` = 600; env `DeliveryPolling__Enabled` vb.) ve restart-bound'dur; Steam 429 fırtınasında `DeliveryPolling__Enabled=false` taramayı durdurur.

### H.3 Kapıyı açma adımları

1. **İlk N gerçek teslimatı topla.** N'yi deploy sahibi belirler; öneri **≥ 5** ayrı işlem (farklı satıcı/alıcı çiftleri, en az biri alıcının o skinden zaten kopyası olduğu vaka). Kayıtlar:
   ```sql
   SELECT Id, TransactionId, ObservedAt, Verdict, Evidence, Payload
   FROM   DeliveryEvidenceCaptures
   WHERE  AutoReleaseGated = 1
   ORDER  BY ObservedAt;
   ```
2. **Her satırı insan incele.** `Payload` JSON'unda cevaplanacaklar:
   - **B1** — `ObservedAt` − `PaymentReceivedAt` farkı: teslimat gerçekten ne kadar sürüyor? Bu sayı `delivery_timeout_minutes`'in (§A #6) launch değerini daraltmanın tek meşru dayanağıdır.
   - **B2** — `SellerItemAssetId` ile `NewAssetIds` farklı mı? Farklıysa asset ID rotasyonu ölçümle teyit edilmiş olur.
   - **B3** — satıcı tarafındaki `SellerAssetProperties` ile alıcı tarafındaki `ObservedAssets[].Properties` içindeki `Item Certificate` aynı mı?
   - **Yanlış pozitif taraması** — kanıtın gerçekten bu işlemin teslimatını anlattığından emin ol (`BaselineClassCount` → `ObservedClassCount` artışı, `BaselineAssetIdsTruncated = false`).
3. **Bulguları yaz.** İnceleme sonucu `INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md` §7'ye işlenir (B1–B3 "ölçülemedi" satırları kapatılır veya revize edilir).
4. **Kapıyı aç.** Admin UI → Ayarlar → *Teslimat Doğrulama* → `Envanter kanıtıyla otomatik teslimat onayı` = `true`.
   > `SKINORA_SETTING_*` env ile **açılamaz**: satır `IsConfigured = true` olarak seed edilir ve `SettingsBootstrapService` configured bir satırı asla override etmez (06 §8.9). Bu bilinçlidir — kapı bir insan kararıdır, bir deploy değişkeni değil.
5. **Geri alınabilir.** Şüpheli bir vaka görülürse aynı ayar `false` yapılır; kanıt toplanmaya devam eder, otomatik bırakma durur.

### H.4 Kapı açılmadan yapılmaması gerekenler

- `delivery_timeout_minutes`'i (§A #6) düşürmek. T127'den beri süre dolması gerçekten iptal üretebiliyor, dolayısıyla ölçüm gelmeden daraltmak teslim etmiş satıcıyı haksız iptale sokar.
- `DeliveryEvidenceCaptures` satırlarını silmek/düzenlemek. Tablo append-only'dir (06 §4.2); UPDATE/DELETE uygulama katmanında reddedilir.

### H.5 Kanıt artık iz — iz yolu kapı dışında, sayım yolu kapıda (T172g)

**Ne değişti.** Steam Takas Koruması (Temmuz 2025) takasla gelen eşyayı alıcının herkese açık envanterinde 7 gün göstermiyor; yukarıdaki B1–B3 ölçüm tablosundaki "sınıf sayımı" yolu bu sürede sonuç üretmiyor (S18, 2026-12-05: yanlış teslim imzası). T172g teslim kanıtını eşyanın **izine** (08 §2.3.1) ve alıcının **teklif listesine** (08 §2.4.1) taşıdı:

| Yol | Koşul | Kapı (`delivery.inventory_evidence_auto_release_enabled`) |
|---|---|---|
| **İz yolu** | `SELLER_ASSET_GONE ∧ BUYER_TRACE_SEEN` — satıcıdan gitti, alıcının teklif listesinde (bağlam 16 ya da 2) tabanda olmayan **tek** eşleşme | **Beklemez** — verdict `Delivered`, işlem `ITEM_DELIVERED` |
| Sayım yolu (eski) | `SELLER_ASSET_GONE ∧ INVENTORY_DELTA` | **Kapıda** — kapalıyken yukarıdaki §H.2 davranışı (`InventoryEvidencePendingReview`). Yalnız izi olmayan eski işlemlerde kalır |
| Alıcı onayı | `BUYER_CONFIRMED` | Etkilenmez |

**Neden iz yolu kapıyı beklemez.** İz yolu bu eşyanın **kendisini** adlandırır (aynı sayım yolundaki "aynı sınıftan başka kopya" belirsizliği yok); tabanda zaten var olan iz ya da çoklu eşleşme alıcı tarafını "bilinmiyor" yapar ve hiçbir otomatik sonuç üretmez. İşlemin ITEM_DELIVERED olması para hareketi değildir: satıcı ödemesi (a) iz mutabakatından (bağlam 2'de iki ayrı okuma, §I.6) ve (b) `outbound.auto_send_enabled` admin onay kapısından (§M) geçer. Üçüncü bir anahtar eklenmedi (plan K11).

**Yanlış teslim imzası** artık `SELLER_ASSET_GONE ∧ ¬INVENTORY_DELTA ∧ ¬BUYER_TRACE_SEEN` demektir ve yalnız alıcı tarafı **okunabildiğinde** (tek ya da sıfır eşleşme, taban var, `BuyerTraceAlreadyHeldAt` boş) üretilir; alıcı okunamıyorsa bekletilir, 48 saat sonra admin'e **bir kez** `DELIVERY_BUYER_UNREADABLE` uyarısı gider (para parkta; §I.6 madde 6). S18'deki imza ("alıcı Public + sayım artışı yok") alıcı tarafı artık bağlam 16'yı gördüğü için oluşmaz.

**Gözlem (B1–B3 yerine).** Gerçek teslimatlarda her teklif listesi okuması `PartnerInventoryObservations`'a yazılır (06 §3.5c) — bağlam 16 → 2 geçiş anı, ilk/ikinci görüş ve "takas → `SELLER_PAYOUT`" süresi buradan okunur:

```sql
SELECT TransactionId, Phase, ObservedAt, Outcome, Context16MatchCount, Context2MatchCount, MatchedAssetId
FROM   PartnerInventoryObservations
WHERE  TransactionId = '<transaction-id>'
ORDER  BY ObservedAt;
```

B3 ("Item Certificate trade'i hayatta kalır mı") **2026-12-08 ölçümüyle kapandı**: aynı Tec-9'un üç sertifikası iki takas boyunca aynı ize çözüldü, `itemid` her seferinde değişti (08 §2.3.1). B2 (asset id rotasyonu) aynı ölçümle doğrulandı; 16 → 2 geçişinde asset id'nin korunup korunmadığı ve Steam'in gün sınırına yuvarlama payı **12 Aralık 2026 ölçümüyle** kapanır (11 §T172g kriter 10; sonuç beklenenle uyuşmazsa görev kapanmaz).

---

## I. Launch checklist — mutabakat geri alma kapısı (T129)

> **T172d:** Steam taklidiyle (§K.9 `reverse`) üretilen geri alma imzaları bu kapının gözlem sayımına **girmez** — kapı kararı yalnız gerçek Steam takaslarına dayanır.

### I.1 Neden ikinci bir kapı var

Teslimat kapısı (§H) "item geldi mi?" sorusunun otomatik cevabını tutar; bu kapı "**trade geri mi alındı?**" sorusununkini tutar. İkisi ayrı sorulardır ve ikinci sorunun yanlış cevabı daha pahalıdır: yanlış "geri alındı" kararı alıcıya tam iade yapar, satıcıya `DELIVERY_REVERSED` fraud flag'i koyar ve item'ı kimsede bırakmaz. T122 gerçek bir geri almayı **ölçemedi** (runbook §7), dolayısıyla imza — "item alıcıdan gitti, satıcının orijinal asset'i geri döndü" — doğrulanmamış bir çıkarımdır.

Kapı kapalıyken imza **kaybolmaz**: işlem `ITEM_DELIVERED`'da parkta kalır, `SettlementEscalatedAt` + `SettlementEscalationReason` damgalanır ve admin'lere `ADMIN_ESCALATION` bildirimi gider. İmza **yapışkandır**: ayrılmayı gözlemlemiş bir eskalasyon (`SETTLEMENT_AMBIGUOUS_DEPARTURE` / `SETTLEMENT_REVERSAL_GATED`) açıkken sonraki tur "item duruyor" dese bile kontrol `SettlementVerifiedAt` damgalamaz — sayım rotası, alıcı aynı skinden başka kopya edindiği anda "duruyor" der ve o okuma parayı admin haberdar edilmeden serbest bırakırdı.

Yapışkanlık gerekçe kolonunun **değerine** bağlı olduğu için gerekçe de korunur: kayıtlı kod **yalnız güçlendirilebilir** (`UNREADABLE` = `NO_DELIVERY_REFERENCE` < `AMBIGUOUS_DEPARTURE` < `REVERSAL_GATED`), düşürülemez. Operasyonel sonucu: **§I.3'ün ilk sorgusunda gördüğünüz gerekçe, o işlem için gözlenmiş en güçlü bulgudur** — sonraki turların zayıf okumaları onu değiştirmez. Bu, kapı açma kararının kanıt sayımını korur: sıra olmadan, satıcı geri dönen item'ı devrettiğinde bir sonraki tur `AMBIGUOUS_DEPARTURE` okuyup `REVERSAL_GATED` kaydını siliyordu ve kuyruk "hiç gerçek geri alma gözlenmedi" gibi görünüyordu; alıcı envanterini gizlediğinde ise gerekçe `UNREADABLE`'a düşüyor, ardından ilk "item duruyor" okuması parayı açık eskalasyonun üstünden serbest bırakıyordu (T129 ikinci düzeltme turu, bulgu B4).

> **Admin'in iki kolu ayrı sonuçlar üretir — karıştırmayın (T129 düzeltme turu).** `admin_resolve_refund` (AD29) **alıcı lehine** karardır: yalnız ESCALATED bir dispute üzerinden ateşlenir, dispute'u yalnız alıcı açabilir, `DeliveryReversedAt` **yazmaz** — dolayısıyla ne satıcının itibar paydasına girer (06 §3.1) ne de `DELIVERY_REVERSED` fraud flag'i yazılır. **Satıcı lehine** karar için ayrı bir kol vardır: AD32 `POST /admin/transactions/:id/clear-settlement` (yetki `MANAGE_DISPUTES`), dispute gerektirmez ve `SettlementVerifiedAt` + `SettlementClearedByAdminId` damgalayarak payout'u açar. Bir vaka her iki kolla da "aynı sonuca" varmaz; hangi tarafın lehine karar verildiği kolun kendisidir.

### I.2 Kapı kapalıyken ne olur / ne olmaz

| Durum | Kapı kapalı (`false`) | Kapı açık (`true`) |
|---|---|---|
| Item hâlâ alıcıda | `SettlementVerifiedAt` damgalanır → payout + sweep akar | Aynı |
| Item gitti, satıcıda geri belirdi **ve teslimatta satıcıdan ayrıldığı gözlenmişti** | Admin'e eskale (`SETTLEMENT_REVERSAL_GATED`), para parkta | `delivery_reversed` → REFUNDED + alıcıya iade + satıcıya fraud flag |
| Item gitti, satıcıda görünüyor ama **ayrıldığı hiç gözlenmedi** | Admin'e eskale (`SETTLEMENT_AMBIGUOUS_DEPARTURE`) | Admin'e eskale (kapıdan bağımsız) |
| Item gitti, satıcıda görünmüyor | Admin'e eskale (`SETTLEMENT_AMBIGUOUS_DEPARTURE`) | Admin'e eskale (kapıdan bağımsız — ayrım kanıtlanamıyor) |
| Envanter okunamıyor | Eşik dolunca admin'e eskale (`SETTLEMENT_UNREADABLE`) | Aynı |
| Kontrolün karar girdisi hiç üretilememiş | **İlk turda** admin'e eskale (`SETTLEMENT_NO_DELIVERY_REFERENCE`) — §I.5 | Aynı (kapıdan bağımsız) |

> **Sıcak cüzdanda işletme bakiyesi tutmaya gerek yok (owner kararı 2026-09-17 — T129'un bu başlıktaki N9 notunun yerini alır).** Mutabakat kontrolü hem ödemenin hem süpürmenin kapısıdır (05 §3.3 "Sweep tetikleyicisi"; `SweepQueueJob` da `SettlementVerifiedAt NOT NULL ∧ DeliveryReversedAt NULL` çiftini okur), yani T129'dan sonra iki job aynı pencerede açılıyordu: ödeme saniyeler içinde çıkıyor, delegasyonlu süpürme hesap açma + enerji adımlarını geçiyordu. Aradaki farkı platformun sıcak cüzdanda park ettiği bir işletme bakiyesi kapatıyordu ve bu satır onun **en büyük tek ödeme kadar** boyutlandırılmasını istiyordu. **Artık `SellerPayoutQueueJob`, işlemin kendi `SWEEP` satırı `CONFIRMED` olmadan payout kuyruklamıyor:** sıcak cüzdan yalnız o işlem için eline geçmiş parayı ödüyor, orada biriken şey komisyon oluyor ve `hot_wallet_limit` (§A satır 18) komisyon birikimine göre **küçük** ayarlanıyor — aşılınca admin AD20 ile soğuk cüzdana aktarıyor (hedef sabit, §C.3). **Bedeli kayda geçti:** satıcı parasını süpürme süresi kadar (birkaç dakika) daha geç alır; süpürme kalıcı olarak başarısızsa ödeme bekler ve mevcut süpürme alarmı operatöre gider. Kapının kendisi doğrudur ve değiştirilmemelidir — depozit, geri alma tespit edilirse iadenin çekilebileceği yerde kalmalıdır (02 §4.5.1 "Bilinen sonuçları").

> **T172g (§I.6):** bu tablonun "item alıcıda" ifadeleri artık **eşyanın izi alıcının teklif listesinde** anlamındadır; "hâlâ alıcıda" yalnız iz korumasız bağlamda (2) iki ayrı okumada görüldüğünde sayılır, bağlam 16 yalnız "bekle"dir. Yeni gerekçeler (`UNTRACEABLE_ITEM`, `TRACE_ALREADY_HELD`, `TRACE_AMBIGUOUS`, `PROTECTION_OVERDUE`) kapının dışındadır.

Son dört satır kapının **dışındadır**. Alıcının item'ı başkasına devretmesi ile geri alma tek taraflı okumada aynı görünür ve mutabakat eşyayı ancak Steam'in 7 günlük koruması bittikten sonra korumasız bağlamda (2) iki ayrı okumada (≥ 10 dk arayla) gördüğünde doğrular; korumadan çıkan eşya artık devredilebilir, yani devir meşru bir ihtimaldir (§I.6). Üçüncü satır aynı kuralın satıcı tarafındaki karşılığıdır: 02 §4.5.1 item'ın satıcıya **dönmesini** arar, oysa alıcı onayıyla kapanan bir teslimatta platform satıcı envanterini hiç okumaz — satıcı aynı sınıftan başka bir kopya göndermiş olabilir (§9.2 sayım kuralı bunu geçerli teslimat sayar) ve orijinal asset'i yerinde durur. Bunu geri alma saymak dürüst satıcıyı cezalandırırdı, o yüzden imza artık **ayrılmanın gözlenmiş olmasını** da şart koşar (`DeliveryEvidence.SELLER_ASSET_GONE`).

### I.3 Kapıyı açma adımları

1. **En az bir gerçek geri alma vakası gözlenmiş olmalı.** **Açık vakalar SQL'siz (T172l):** Admin UI → İşlemler → Durum: *Mutabakat kararı bekleyen* (AD6 `statusGroup=SETTLEMENT_REVIEW`); satırda "Karar bekliyor" rozeti, işlem detayında (S16) **Mutabakat** bölümü — ödeme uygun zamanı, eskale zamanı, gerekçe (Türkçe etiket + anlamı), kontrolün kaydı, doğrulanma zamanı ve kapatan admin. Aşağıdaki SQL yalnız **kapanmış** vakaların dökümü (kapı kararı için sayım) için kalır:
   ```sql
   SELECT Id, SellerId, BuyerId, ItemDeliveredAt, PayoutEligibleAt,
          SettlementCheckedAt, SettlementEscalatedAt, SettlementEscalationReason,
          SettlementVerifiedAt, SettlementClearedByAdminId, DeliveryReversedAt
   FROM   Transactions
   WHERE  SettlementEscalatedAt IS NOT NULL
   ORDER  BY SettlementEscalationReason, SettlementEscalatedAt;
   ```
   Son üç kolon **kapalı** vakaları ayırt etmek içindir: `SettlementVerifiedAt` doluysa mutabakat kapanmıştır (`SettlementClearedByAdminId` doluysa kararı bir admin verdi, boşsa kontrol kendi sonuçlandı), `DeliveryReversedAt` doluysa geri alma uygulanmıştır. `SettlementEscalationReason` ile gruplayın — `SETTLEMENT_NO_DELIVERY_REFERENCE` satırları bu kapıyla ilgili **değildir**, prosedürleri §I.5'tedir.
2. **Her vakayı insan incele:** Steam trade geçmişi gerçekten bir rollback gösteriyor mu, yoksa alıcı item'ı mı devretti? Sonuç `INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md` §7'ye işlenir — geri alma sonrası asset ID'nin korunup korunmadığı bu incelemede öğrenilir ve servisin imzası ona göre daraltılabilir.
3. **Karar veren kolu doğru seç.** Satıcı lehine kapatma AD32 (`clear-settlement`) — **T172l'den beri S16'daki "Satıcı lehine kapat" düğmesi** (yetki `MANAGE_DISPUTES`; düğme yalnız AD32'nin kabul edeceği durumda görünür, hold'da ya da açık itirazda yerine nedeni yazılır); alıcı lehine iade AD29 (`admin_resolve_refund`, dispute gerektirir). §I.1'deki uyarıya bakın — ikisi aynı sonucu üretmez.
4. **Kapıyı aç.** Admin UI → Ayarlar → *Mutabakat* → `Geri alma tespitinde otomatik iade` = `true`. Env ile açılamaz (§C'deki aynı gerekçe).
5. **Geri alınabilir.** Şüpheli bir vaka görülürse `false` yapılır; tespit ve eskalasyon sürer, otomatik iade durur.

### I.4 Kapı açılmadan yapılmaması gerekenler

- `payout_settlement_days`'i 7'nin altına indirmek (validator reddeder). **T172g:** varsayılan artık 7'dir; "tam 7 marjsızdır" kaygısını marj günü değil iz kuralı karşılar — ödeme, iz korumasız bağlamda (2) en az 10 dk arayla iki okumada görülmeden açılmaz (§I.6); bu yüzden değeri 7'nin üstüne çıkarmak da gerekmez.
- Eskale edilmiş işlemi **veritabanında** `SettlementVerifiedAt` elle damgalayarak "çözmek". O damga payout'u serbest bırakır ve `COMPLETED` guard'ını açar, ama ne audit satırı ne history satırı ne de kararı verenin kaydı kalır. Satıcı lehine karar için **AD32** (`POST /admin/transactions/:id/clear-settlement`; S16 "Satıcı lehine kapat" düğmesi, T172l) kullanılır: aynı damgayı atar, üstüne `SettlementClearedByAdminId` + `SETTLEMENT_CLEARED_ADMIN` audit satırı + `AdminClearSettlement` history satırı yazar ve en az 10 karakterlik gerekçe ister. Alıcı lehine karar dispute üzerinden AD29'dur.

### I.5 Karar girdisi üretilememiş vakalar (`SETTLEMENT_NO_DELIVERY_REFERENCE`)

Bu sınıf kapıyla ilgili **değildir** ve §I.3'ün "Steam trade geçmişi rollback gösteriyor mu" triyajı buna **uymaz** — ortada bir imza yoktur, ölçülecek referans hiç doğmamıştır.

**Nasıl oluşur:** alıcının envanteri `SELLER_CONFIRMED` anında gizliyse baseline bilinçli olarak NULL bırakılır (03 §2.3 — gizli envanter işlemi durdurmaz, yalnız kanıt yolunu kapatır) ve teslimat alıcı onayıyla kapanırsa envanter hiç okunmadığı için `DeliveredBuyerAssetId` de yazılmaz. Mutabakat kontrolünün iki rotası da girdisiz kalır ve **iki kolon da ITEM_DELIVERED'dan sonra hiçbir yolla dolmaz**. Bu yüzden bu sınıf eşiği beklemez: ilk turda eskale edilir, çünkü tekrar denemenin kazanacağı bir şey yoktur.

**Triyaj:** Admin UI → İşlemler → Durum: *Mutabakat kararı bekleyen*; gerekçesi "Ölçülecek teslimat kaydı yok" olan satırlar (T172l). SQL karşılığı (yedek):

```sql
SELECT Id, SellerId, BuyerId, ItemName, ItemDeliveredAt, PayoutEligibleAt, SettlementEscalatedAt
FROM   Transactions
WHERE  SettlementEscalationReason = 'SETTLEMENT_NO_DELIVERY_REFERENCE'
  AND  SettlementVerifiedAt IS NULL
  AND  DeliveryReversedAt IS NULL
ORDER  BY SettlementEscalatedAt;
```

1. **Alıcının teslimatı onayladığını doğrula.** `BuyerConfirmedReceiptAt` dolu ve `DeliveryEvidence` `BUYER_CONFIRMED` içeriyorsa alıcı item'ı aldığını kendisi beyan etmiştir; bu, platformun elindeki tek kanıttır ve 02 §9.2 onu yeterli sayar.
2. **Alıcı tarafında açık bir şikâyet olmadığını doğrula.** Dispute varsa AD29 yolu işler; AD32 zaten aktif dispute'ta reddeder.
3. **Satıcı lehine kapat.** İşlem detayında (S16) "Satıcı lehine kapat" düğmesi (AD32 → `POST /admin/transactions/:id/clear-settlement`), gerekçe alanına neye bakıldığı yazılır. Önce depozit süpürülür, ardından payout bir sonraki `SellerPayoutQueueJob` turunda kuyruğa girer; para §M onay kapısından çıkar.
4. **Alıcı sonradan geri alma bildirirse** olağan yol dispute'tur (03 §8.8); AD32 kararı `SETTLEMENT_CLEARED_ADMIN` audit satırıyla izlenebilir durumdadır.

**Hacim beklentisi:** bu sınıf gizli envanterli alıcılarla sınırlıdır. Kuyruk şişerse çare admin sayısı değil, alıcı envanterini `SELLER_CONFIRMED` anında okunabilir hâle getiren ürün tarafı düzeltmesidir — kayıt: `Docs/DEFERRED_BACKLOG.md`.
### I.6 Mutabakat eşya izine bakar — karar tablosu ve yeni gerekçe kodları (T172g)

**Ne değişti.** Mutabakat artık "item hâlâ alıcının açık envanterinde mi" diye bakmaz (takas koruması 7 gün boyunca orada göstermez, §H.5); alıcının **teklif listesinde** eşyanın **izini** arar (08 §2.3.1, §2.4.1). Karar tablosu `SettlementTraceDecision` saf fonksiyonundadır; her okuma `PartnerInventoryObservations`'a yazılır:

| Okuma | Sonuç |
|---|---|
| İz bağlam **16**'da (korumada) | Bekle (bekleme tavanı aşağıda) |
| İz bağlam **2**'de, ilk görüş | `SettlementUnprotectedFirstSeenAt` damgalanır; bekle |
| İz bağlam 2'de, damgadan ≥ `settlement.unprotected_second_sighting_minutes` (10 dk) sonra | **`SettlementVerifiedAt`** (süre bitmediyse `SettlementSightingsCompletedAt`; süre bitince damgalanır) → payout + sweep kuyruğa girer (ödeme yine §M onay kapısından) |
| İz 2'de görüldü, sonra 16'ya döndü | Damga sıfırlanır, uyarı logu; sayım baştan |
| İz 2'de görüldü, sonra alıcıda yok | Admin: `SETTLEMENT_AMBIGUOUS_DEPARTURE` (koruma bitmişken alıcı devretmiş olabilir) |
| İz alıcıda yok (hiç 2'de görülmedi) | Satıcı tarafı okunur: satıcıda iz var **ve** satıcıdan gidiş görülmüşse geri alma imzası (`settlement.reversal_auto_refund_enabled` kapalıyken admin: `SETTLEMENT_REVERSAL_GATED`); değilse `SETTLEMENT_AMBIGUOUS_DEPARTURE` |
| Aynı izli > 1 eşya | Admin: `SETTLEMENT_TRACE_AMBIGUOUS` (yapışkan). Aynı assetid tek okumada 16'da ve 2'de → tek eşya, bağlam 2 |
| Okunamadı / geçersiz bağlantı | `Inconclusive` — tekrarlanır; 48 sa (`settlement.unreadable_escalation_hours`) sonra `SETTLEMENT_UNREADABLE` |

Anormal sonuçlar (iz alıcıda yok, ikiz iz → `AMBIGUOUS_DEPARTURE`, `REVERSAL_GATED`/geri alma, `TRACE_AMBIGUOUS`) admin'e ancak ilk görülüşünden **≥ 10 dk sonra** hâlâ görülüyorsa düşer (T172r; öncesinde art arda iki okuma). İlk anormal okumada `SettlementAnomalySeenAt` damgalanır ve beklenir; temiz okuma damgayı siler, okunamayan tur dokunmaz. Ödeme öne çekilmez (anomaliden sonra yine iki temiz bağlam-2 görüşü). Damgalı ama eskalasyonsuz satır teyidi bekleyen satırdır — admin işi değildir.

**Okuma sıklığı (T172r).** Sık okuma `PayoutEligibleAt − 10 dk` ile `+ 2 sa` arasındadır (ilk bağlam-2 görüşü varsa + 2 sa 10 dk): bütün işlemler için birlikte 20 sn'de bir okuma, sırayla (1 işlem 20 sn, 2 işlem 40 sn, 3 işlem 60 sn). Sonrası 15 dk'da birdir; admin'e düşmüş satır saatte bir okunur. Süre bitmeden yapılan okuma karar vermez.

- **Gözlem satırları artar:** her okuma `PartnerInventoryObservations`'a yazılır; olağan işlemde ~60, koruma uzarsa en çok ~390 satır. Bekleyen turun log satırı yalnız damga değişince `Information`'dır, tekrarı `Debug`.
- **Steam 429'u sürerse:** platform hesabı soğumadadır, okumalar `RATE_LIMITED` / `UNREADABLE` yazar; para hareket etmez, soğuma bitince okuma sürer. 429 kendiliğinden geçmiyorsa sık okumayı kapat: `.env` `SETTLEMENT_FAST_POLL_ENABLED=false` + backend'i yeniden başlat (derleme gerekmez) → `PayoutEligibleAt`'ten önce okuma yok, sonra 15 dk'da bir. Sorun geçince `true`.
- **İş görünmüyorsa:** Hangfire panelinde `settlement-verification` 10 sn'de bir koşar; süren tur varken gelen turlar *Deleted* olarak biter — hata değildir.

**Bekleme tavanı (doğrulama tur 2, S1).** `PayoutEligibleAt + settlement.protection_overdue_hours` (48 sa) geçmiş ve hâlâ `SettlementVerifiedAt` yoksa bekleyen her tur admin'e **bir kez** düşer: `SETTLEMENT_PROTECTION_OVERDUE`. Nedenden bağımsızdır — iz hâlâ 16'da, ikinci bağlam-2 görüşü tamamlanmadı ya da anormal ve temiz okumalar dönüşümlü (ör. aralıklı görünen bir ikiz; o zaman ne iki görüş ne anomali teyidi tamamlanır ve tavan olmadan işlem sessizce süresiz beklerdi). Olayın ayrıntısı (admin bildirimi) nedeni adıyla yazar. Ödeme açılmaz; okunamama eşiği (`settlement.unreadable_escalation_hours`) ayrıdır. Admin alarmı mevcut `admin-money-alarm-raised` kuralından gelir (`kind = notifications.settlement-review-admin`); yeni Grafana kuralı gerekmez.

**Yeni gerekçe kodları ve admin adımları** (hepsinde para parkta; satıcı lehine kapatma AD32 — S16 "Satıcı lehine kapat" düğmesi, T172l —, alıcı lehine dispute üzerinden AD29 — §I.1 uyarısı geçerli). Triyaj: Admin UI → İşlemler → Durum: *Mutabakat kararı bekleyen* (detayda gerekçe etiketi, anlamı ve kontrolün kaydı); SQL karşılığı (yedek, iz kolonlarıyla):

```sql
SELECT Id, SellerId, BuyerId, ItemName, ItemDeliveredAt, PayoutEligibleAt, SettlementEscalatedAt,
       SettlementEscalationReason, ItemTraceKey, BuyerTraceAlreadyHeldAt, BuyerTraceFirstSeenContext,
       SettlementUnprotectedFirstSeenAt
FROM   Transactions
WHERE  SettlementEscalationReason IN ('SETTLEMENT_UNTRACEABLE_ITEM','SETTLEMENT_TRACE_ALREADY_HELD',
         'SETTLEMENT_TRACE_AMBIGUOUS','SETTLEMENT_PROTECTION_OVERDUE')
  AND  SettlementVerifiedAt IS NULL AND DeliveryReversedAt IS NULL
ORDER  BY SettlementEscalationReason, SettlementEscalatedAt;
```

1. **`SETTLEMENT_UNTRACEABLE_ITEM`** — işlemde `ItemTraceKey` yok. Yeni ilanda izsiz eşya reddedildiği için (`ITEM_NOT_TRACEABLE`) bu gerekçe yalnız **T172g öncesi açılmış** işlemlere düşer (deploy'dan önce ilan edilip sonra teslim edilenler). Otomatik doğrulayacak iz yoktur; kanıt alıcı onayı (`BUYER_CONFIRMED`), satıcının ve alıcının Steam takas geçmişi ve itiraz yokluğudur. Alıcı onayladıysa ve itiraz yoksa AD32 ile satıcı lehine kapatılır (§I.5 triyajı gibi, gerekçe alanına neye bakıldığı yazılır); alıcı onaylamadıysa alıcıyla iletişim kurulur.
2. **`SETTLEMENT_TRACE_ALREADY_HELD`** — hazır-onayında alıcının teklif listesinde aynı iz **zaten vardı** (alıcı aynı üretilmiş görünüme sahip bir eşyaya sahipti). Otomatik teslim ve mutabakat bu işlemde kapalıdır. Eşyanın teslim edildiğini ayırt edecek otomatik girdi yoktur: alıcı onayı ve Steam takas geçmişiyle karar verilir; teslimden sonraki okumalarda eşleşme sayısı `PartnerInventoryObservations`'tan okunur (taban 1 ise ve sonra 2 görülüyorsa yeni bir kopya gelmiştir). Karar AD32 ya da AD29.
3. **`SETTLEMENT_TRACE_AMBIGUOUS`** — bir okumada aynı izli birden çok eşya görüldü (dupe ya da alıcı sonradan aynı görünümlü ikinci bir eşya edindi). Yapışkandır; sonraki turun tek eşleşmesi parayı kendiliğinden bırakmaz. `PartnerInventoryObservations`'tan hangi turda kaç eşleşme olduğuna bakılır; kontrol alıcı onayı ve takas geçmişidir.
4. **`SETTLEMENT_PROTECTION_OVERDUE`** — mutabakat `PayoutEligibleAt`'tan 48 saat sonra hâlâ doğrulanmadı. Bildirimdeki ayrıntı nedeni söyler; son gözlemler `PartnerInventoryObservations`'tan okunur (§H.5 sorgusu):
   - **"korumalı bağlamında (16)"** — koruma Steam'in 7 gününden uzun sürmüş (ör. alıcının hesabına özgü uzatma) ya da ölçülen gün sınırı payından büyük bir gecikme var. Eşya 16'dan 2'ye geçtiyse tur kendiliğinden ilerler; değilse alıcının Steam hesabının korumasını doğrula, gerekirse eşiği (`settlement.protection_overdue_hours`) büyüt.
   - **"anormal (teyitsiz)"** ya da **"iki temiz görüş tamamlanamadı"** — gözlemlerde anormal (ikiz, yok) ve temiz bağlam-2 okumaları dönüşümlü. Aralıklı görünen ikiz bir dupe'a, aralıklı boşluk Steam'in tutarsız cevabına işaret eder; `SETTLEMENT_TRACE_AMBIGUOUS` ve `SETTLEMENT_AMBIGUOUS_DEPARTURE` gibi ele alınır (alıcı onayı, takas geçmişi; AD32 ya da AD29).
   
   Eskalasyon yapışkan değildir: sonra iki temiz bağlam-2 görüşü (≥ 10 dk, arada anomali yok) gelirse tur kendiliğinden doğrulanır (ödeme yine §M onay kapısından); teyit edilen bir anomali (≥ 10 dk sürer) gerekçeyi daha güçlü koda yükseltir. Para parkta beklemeye devam edebilir; **hiçbir şey otomatik bırakılmaz**.
5. **`SETTLEMENT_AMBIGUOUS_DEPARTURE` (T172g yorumu)** — iz bağlam 2'de görüldükten sonra kayboldu ya da hiç 2'de görülmeden alıcıdan kaybolup satıcıya da dönmedi. Koruma bitmiştir, yani trade artık geri alınamaz; olası açıklama alıcının eşyayı devretmesidir (geri alma değil). Geri alma kanıtı değildir; karar admin'dindir (tahmin: devir olasılığı yüksek, ama otomatik sonuç üretilmez). Satıcıda iz görünüyorsa ve gidiş gözlenmişse ayrıntı §I.1–§I.3.
6. **`DELIVERY_BUYER_UNREADABLE`** (admin uyarısı; `SettlementEscalationReason`'a yazılmaz, yalnız `DeliveryUnreadableAlertedAt` damgalanır ve **bir kez** `SettlementReviewRequiredEvent` gider) — teslim süresi dolmuş, eşya satıcıdan gitmiş, alıcı tarafı 48 saatten uzun süredir okunamıyor. Çoğu zaman nedeni: alıcının takas bağlantısı geçersiz (`BuyerTradeUrlInvalidSince` dolu → alıcıdan yenisi istenmiştir, 03 §3.5a; takibi alıcıya bildirim ve destek), platform oturumu düşmüş (§Q.4 alarmı), ya da Steam/alıcı envanteri sorunu. İşlem kendiliğinden ilerlemez; sebep giderilince bir sonraki teslim turu karar verir, alıcı beklemek istemezse "Teslim Aldım" der.
7. **`DELIVERY_SELLER_UNREADABLE`** (T228; aynı uyarı yolu, aynı 48 saat, işlem başına **tek** uyarı; bildirimin başlığı "satıcının envanteri okunamıyor") — ödeme alınmış, teslim süresi dolmuş, satıcının envanteri okunamadığı için eşyanın gönderilip gönderilmediği bilinmiyor. Alıcının parası bekler; hiçbir şey kendiliğinden iptal ya da iade edilmez. **48 saat kesintide baştan başlar** (6. maddede de): süre kesinti için donup açıldığında, süresi dolmuş teslimde sayım sıfırdan başlar; kesinti 48 saatten sık yineleniyorsa uyarı hiç gelmeyebilir, böyle günlerde süresi dolmuş teslimlere uyarı beklemeden bakılır. Sırayla:
   - **Nedeni bul.** Backend günlüğünde `DELIVERY_SELLER_UNREADABLE` satırı envanterin gizli mi (`Private`) okunamıyor mu (`Unavailable`) olduğunu yazar. Gizliyse satıcıdan Steam envanterini herkese açmasını iste. `Unavailable` ise nedenler: Steam listeyi eksik gönderiyor, hesapta CS2 envanteri yok, ya da envanter ucu cevap vermiyor; bunları satıcı düzeltemeyebilir. Aynı anda birçok işlem için uyarı geldiyse sorun satıcıda değil, envanter okumasındadır: Steam servisinin günlüğüne bak.
   - **Alıcıya sor.** Eşya geldiyse alıcı "Teslim Aldım" der; bu yol Steam okumaz ve işlemi ilerletir.
   - **Alıcı gelmedi diyorsa** satıcıdan Steam takas geçmişini iste. Okuma düzelirse teslim turu kendisi karar verir: eşya satıcıdaysa iptal ve iade, alıcıda izi görülürse teslim.
   - **İade son çaredir.** Eşyanın gönderilmediğinden emin olunca işlem iptal edilir (AD19; para alıcıya döner) ya da alıcının yükselttiği itiraz karara bağlanır (AD29). Eşya gitmişken iade edilirse satıcı hem eşyayı hem parayı kaybeder.

**Önemli: `UNTRACEABLE_ITEM` ve T172g öncesi açık işlemler.** Deploy günü ITEM_DELIVERED öncesi durumda olan işlemlerden izsiz olanlar (`ItemTraceKey IS NULL`) hazır-onayında `ITEM_NOT_TRACEABLE` ile reddedilir (satıcı iptal edip yeniden ilan açar); hazır-onayını çoktan geçmiş olanlar eski sayım yoluyla (alıcı baseline'ı varsa; açılış kapısı kapalıyken alıcı onayıyla) teslim edilir ve mutabakata geldiklerinde yukarıdaki 1. maddeye düşer. Deploy'dan sonra bu sorguyu bir kez çalıştırıp kuyruğu temizleyin.

**Ödeme beklemesi ölçümü.** Satıcının ödeme bekleme süresi (takas → `SELLER_PAYOUT` satırı) kabul kriteri 6 gereği raporlanır: takas anı = satıcının Steam takas geçmişi (deneme yayınında taklit günlüğündeki `deliver` satırı), bitiş = `BlockchainTransactions.CreatedAt` (`Type = SELLER_PAYOUT`); aradaki 16 → 2 geçişi, ilk ve ikinci görüş `PartnerInventoryObservations`'tadır. Bileşenler: teslim doğrulama gecikmesi + 7 gün + Steam gün sınırı payı (12 Aralık ölçümü) + ≥ 60 dk (ikinci görüş) + ≤ 15 dk (okuma aralığı) + ödeme onayı (§M) + ≤ 1 dk (`SellerPayoutQueueJob`).


---

## J. Ethereum — kurulum, açılış, alarmlar ve elle kurtarma (F8, T158)

> **Kapsam.** Ethereum servisinin (`skinora-ethereum-sidecar`, 08 §3.7) üretimde kurulup açılması, alarmlarının ne dediği ve ne yapılacağı, iki elle kurtarma yordamı (uzun kesinti, yanlış EVM ağına gelen para). Env satırlarının tek tek anlamı §B'de, gönderim günlüğü / yakıt / sıcak cüzdan ETH'si yordamları §D'dedir; burası sıra ve karar noktalarını verir. Gerçek ağda ilk prova T159 (Sepolia), canlı açılış F9'dur.

### J.1 Kurulum sırası

1. **Sırlar (Docker secret, env değil — K7).** `secrets/ethereum_hd_mnemonic.txt` (TRON'unkinden **farklı**, yeni BIP-39 tohum; çevrimdışı yedeği alınmadan devam etmeyin — T163), `secrets/ethereum_hot_wallet_private_key.txt`, `secrets/ethereum_fuel_wallet_private_key.txt` (sıcak anahtardan farklı). Hazırlama ve izinler: [`secrets/README.md`](../secrets/README.md). Sıcak ve yakıt anahtarı artık **kullanılır** (T152/T153): boş bırakılırsa payout / soğuk aktarım `HOT_WALLET_NOT_CONFIGURED` ile reddedilir, sweep ve sweep öncesi iade `FUEL_REQUIRED` ile bekler.
2. **RPC.** Birincil Alchemy (Free) + yedek sağlayıcının anahtarlı URL'leri (`secrets/ethereum_rpc_primary_url.txt` / `secrets/ethereum_rpc_backup_url.txt`; sır gibi davranın). Yedek deneme ağında (Sepolia) Ankr Freemium'dur (`ETHEREUM_RPC_BACKUP_NAME=ankr`, `_MAX_BLOCK_RANGE=1000`; §B). Canlı ağın yedeği canlıya çıkarken seçilir; seçmeden önce geçmiş blok okuması (`eth_getLogs` ve durum, `finalized` bloğun gerisinde) o sağlayıcıda ölçülür (⚠). Mainnet uçlarında anahtarlı sınır probu **koşulmadı** (T169).
3. **Env (§B, §C.3, §D).** `ETHEREUM_NETWORK`, `secrets/ethereum_sidecar_internal_key.txt` (≥ 32, TRON'unkinden farklı) ve `secrets/ethereum_webhook_secret.txt` (≥ 32, TRON'unkinden farklı) — T171a: Docker secret, backend ve servis aynı dosyayı okur (§L.9), `ETHEREUM_HOT_WALLET_ADDRESS` / `ETHEREUM_COLD_WALLET_ADDRESS` (backend + servis aynı değer), Sepolia'da `ETHEREUM_USDT_CONTRACT` (T159'un kopyası), tavanlar (`ETHEREUM_MAX_SINGLE_TRANSFER_USDT`, `ETHEREUM_MAX_DAILY_OUTFLOW_USDT`, `ETHEREUM_FUEL_MAX_SINGLE_ETH`, `ETHEREUM_FUEL_MAX_DAILY_ETH` — boş = o gönderim yok), §D parite satırları.
4. **Fiyat kaynağı probu — ÜRETİM SUNUCUSUNDAN (11 T158 (e)).** `bash scripts/probe-eth-price-sources.sh` (ya da `--json`). Betik servisin çağırdığı iki ucu (Binance `avgPrice`, CoinGecko `simple/price`) aynı kurallarla dener: HTTP 200, 1–1.000.000 USDT bandı, kaynak zaman damgası ≤ 10 dk, iki fiyat ≤ %2 farkla. **Çıkış 0 değilse Ethereum açılmaz.** Başarısızlık biçimleri: `HTTP 451` (Binance bölge engeli — kalıcıdır, sunucu konumundan gelir), `HTTP 403` (WAF / bulut sağlayıcı engeli), `HTTP 429` (hız sınırı), `no HTTP answer` (DNS/TLS/güvenlik duvarı). Yalnız bir kaynak çalışıyorsa da başarısızdır: yeni açılmış servis iki kaynak şartı arar (T154 doğrulaması yönetici kararı) ve hiç fiyat kabul etmez. İkisinden biri kalıcı kapalıysa karar gerekir (başka çıkış noktası ya da kaynak değişikliği — kod değişikliği ister). Yerel ölçüm 2026-10-18 21:48 UTC (Türkiye ev bağlantısı): iki kaynak 200, fark < %0,1; 451 biçimi `PROBE_BINANCE_URL=https://httpbin.org/status/451` ile prova edildi (T158 raporu).
5. **Cüzdanları doldurun.** Sıcak cüzdan ve yakıt cüzdanı ETH'si (§D adım 8; taban 0,06 ETH + bir haftalık pay). Sıcak cüzdana payout için USDT de gerekir (sweep'ler gelene kadar). Yakıt cüzdanının adresi açılış log'unda `fuelWalletAddress`.
6. **Servisi açın.** `docker compose -f docker-compose.yml --profile ethereum up -d skinora-ethereum-sidecar`. Açılış log'unda `Ethereum service configured` satırı; `curl -s http://skinora-ethereum-sidecar:5300/health` → 200, `acceptsPayments: true` (izleyici çalışıyor ∧ webhook sırrı var ∧ USDT anahtarları kapalı).
7. **İzleme.** Prometheus `skinora-ethereum-sidecar:5300`'ü kazıyor olmalı (`infra/prometheus/prometheus.yml`); Grafana'da §J.2'deki kurallar yüklü olmalı (`infra/grafana/provisioning/alerting/rules.yml`).
8. **Açın (geri dönülebilir).** Backend `.env`'inde `ETHEREUM_SIDECAR_BASE_URL=http://skinora-ethereum-sidecar:5300`, backend'i yeniden başlatın. Doğrulama: sağlık yoklaması Ethereum'u yokluyor, `supportedNetworks` Ethereum'u içeriyor. Kapatmak için değeri boşaltıp backend'i yeniden başlatmak yeter (açık işlemler sürer; yeni Ethereum işlemi açılmaz).
9. **Sürüm sırası.** Backend ile Ethereum servisini **aynı deploy'da** güncelleyin. T158'den itibaren backend Ethereum derive cevabında `watchFromBlock` arar (yoksa adres ayırmaz, sonraki turda dener), sweep sonrası iadeyi `source: "HOT_WALLET"` gövdesiyle ister ve durum sorgusuna beklenen transferi ekler; eski servis bunları tanımaz.

### J.2 Ethereum alarmları — ne demek, ne yapılır

| Alarm | Önem | Ne demek | Ne yapılır |
|---|---|---|---|
| `ethereum-finalized-stalled` | critical | Son `finalized` blok 30 dk'dan eski — yeni ödeme kabul edilemez; servis `/health` 503 verir, backend Ethereum işlemlerini dondurur | Ağın kendisi mi (Etherscan'de finality), sağlayıcı mı (`skinora_ethereum_rpc_failover_total`, `ethereum-rpc-latency-high`)? Sağlayıcıysa `ETHEREUM_RPC_PRIMARY_URL`'i değiştirip servisi yeniden başlatın. **Not (11 T158 (d)):** **servis kapalıyken bu alarm yeni çalmaz**: seri yokken kural son durumunda kalır, açık alarm açık, susan susmuş kalır (T229; yedek değeri yoktur). Servisin kendisinin düştüğünü bu alarm değil, backend'in sağlık yoklaması görür: `BLOCKCHAIN_ETHEREUM` bileşeni eşik sayıda üst üste düşünce admin kesinti bildirimi (`PlatformOutageAlertEvent`) ve Ethereum dondurması. Grafana'da ayrı bir "Ethereum servisi kapalı" kuralı yoktur — Ethereum açılmamış kurulumlarda sürekli çalardı |
| `ethereum-monitor-scan-failing` | critical | 15 dk'da 20'den fazla izleme turu düştü — yeni ödeme backend'e bildirilmiyor (aralık her turda yeniden okunur, kayıp yok) | Servis log'unda `payment monitor pass failed` satırının `reason`'ı: RPC (iki sağlayıcı da `eth_getLogs` düşürüyor) ya da webhook (5xx/408/429/401 — backend'e ulaşılamıyor). 401 ise bir sonraki satır |
| `ethereum-webhook-signature-refused` | critical | Backend Ethereum webhook imzasını reddediyor (401): iki taraf farklı sır taşıyor | İki taraf T171a'dan beri aynı dosyayı okur (`secrets/ethereum_webhook_secret.txt`, §L.9): dosya değiştiyse ikisini de yeniden oluşturun; biri eski değerle çalışıyorsa bu alarm gelir. Olaylar kaybolmaz: servis aralığı sırlar uyuşana kadar yeniden okur ve gönderir (T158 (j); önceden 401 kalıcı sayılıp olay düşürülüyordu) |
| `ethereum-gas-estimate-abnormal` | critical | Bir gönderimin (`leg="token"`) ya da yakıtının (`leg="fuel"`) `eth_estimateGas` cevabı 21.000–1.000.000 dışında — servis inanmadı, imza yok, satır `PENDING` (`GAS_ESTIMATE_ABNORMAL`, T159a) | §J.7 "Gas tahmini" |
| `ethereum-transfer-status-unverified` | critical | Günlüğün tanımadığı bir hash'in (günlük kaybı / eski yedek) makbuzu, backend satırının beklediği transferi (kontrat, gönderici, alıcı, tutar) taşımıyor ya da backend beklenti göndermedi; servis `UNKNOWN` dedi | §J.5 "Doğrulanamayan gönderim" |
| `ethereum-deposit-balance-mismatch` | critical | Bir depozitin bakiyesi izleyicinin gördüğü transferlerle uyuşmuyor — bir log kaçmış olabilir. Mutabakat 6 saatte bir çalışır (T180): fark en çok ~6 saat önce doğmuştur. Yeni fark çıkmazsa alarm 7 saatte kapanır; **kapanması farkın düzeldiği anlamına gelmez** | Servis log'undaki adres/varlık/blok aralığı; Etherscan'de o aralıktaki transferler; kaçan ödeme varsa backend kaydı yok demektir — admin incelemesi (otomatik düzeltme yok) |
| `ethereum-usdt-status` | critical | USDT ücret / durdurma / kullanımdan kaldırma anahtarı açık ya da okunamıyor; servis ödemeleri kabul etmiyor | Etherscan'de USDT kontratı; Tether duyurusu. Kendiliğinden düzelince alarm kapanır |
| `ethereum-monitor-refused-events` | critical, para (§P.4) | T198: depozit adresine gelen bir transferin bildirimini backend kalıcı reddetti (4xx) ya da 200 ile düşürdü. Bildirim yeniden gönderilmez. `token_class="expected"`: müşterinin parası backend'de kayıtlı değil; pazar yeri siparişi iptal edilmez, bekler. `wrong_token`: siparişi bekletmez. Değersiz token'ın (`spam_token`) reddi sayılır ama alarm çalmaz; log'da ayrı bir uyarı satırıdır (`Backend did not record a junk token transfer`), yapılacak bir şey yoktur | 1) Servis log'unda `Backend did not accept the report of an incoming transfer` satırından adresi ve işlem kimliğini alın. 2) Backend log'unda aynı işlemin neden reddedildiğini bulup giderin. 3) Ethereum servisini yeniden başlatın: adresler baştan okunur, bildirim yeniden gider. 4) `expected` ise ödemenin işlemde göründüğünü doğrulayın. **Alarm yalnız yeniden başlatınca söner**; neden sürüyorsa yeniden çalar. Yeniden başlatmanın kota bedeli 08 §11.6'da |
| `ethereum-nonce-conflict` / `ethereum-journal-behind-chain` / `ethereum-journal-ack-ahead-of-chain` | critical | Gönderim günlüğü ile zincir uyuşmuyor | §D "Ethereum gönderim günlüğü" adım 3 ve 7. Nedeni giderip servisi yeniden başlattıysanız günlük alarmları ilk gönderim denetiminden 10 dakika sonra kapanır (§P.4) |
| `ethereum-transfer-wait` | warning | Tavan / kur / gas tahmini (`GAS_ESTIMATE_UNAVAILABLE`, `GAS_ESTIMATE_ABNORMAL` — T159a) yüzünden ya da bloğa girmeden 3 sa bekleyen gönderim | §D adım 5; tahmin sebebi ise §J.7 |
| `ethereum-wallet-eth-low` | warning | Yakıt ya da sıcak cüzdanın ETH'si tabanın altında | §D adım 8 |
| `ethereum-deposit-native-eth` | warning | Depozite yakıt olmayan ETH geldi (otomatik iade yok); 6 saatlik mutabakat bulur, alarm 7 saat açık kalır | Gönderen ve tutar log'da; iade kararı admin'in (§J.4'teki elle gönderim yolu, Ethereum mainnet üzerinde) |
| `ethereum-reconciliation-stale` | warning | Servis içi 6 saatlik mutabakat 2,5 aralıktır (15 saat) tamamlanmadı; atlanan tur saatte bir yeniden denenir. Yalnız tam tur sayılır, bırakılan adresleri okuyan ara tur sayılmaz | `skinora_ethereum_reconciliation_skipped_total{reason}`: `finalized_stale` (finality), `read_failed` (sağlayıcı / arşiv reddi) |
| `ethereum-quota-projection` | warning, para (§P.4) | T180: son 24 saatin CU toplamı × 30, `ETHEREUM_RPC_MONTHLY_CU_BUDGET`'ın %80'ini 1 saattir aşıyor — bu gidişle aylık kota bitecek | **Ücretli plan sahibe yeniden sorulur** (proje sahibi kararı, 2026-12-27). Önce sağlayıcı panelindeki gerçek sayıya bakın (servis belgedeki değerlerle sayar). Hangi çağrının harcadığı: "Skinora — Networks" panosu, yönteme göre CU grafiği. Çok `eth_getLogs` = tarama; çok `eth_getBalance` / `eth_call` = mutabakat ya da adres sayısı; `.env`'de eski 3.600.000 kalmış olabilir (§B). Seçenekler 08 §11.6 |
| `ethereum-quota-rejections` | critical, para (§P.4) | T180: birincil sağlayıcı son 1 saatte en az bir isteği 429 / kota hatasıyla reddetti | Panelde aylık kota mı bitti, saniyelik sınır mı (300 CU/s) bakın. Aylık kotaysa plan yükseltilir ya da birincil değişir; yedek o arada devrededir (`ethereum-rpc-provider-failing`), o da dolarsa ağ donar. Saniyelik sınırsa `ETHEREUM_RECONCILIATION_CU_PER_SECOND` düşürülür. Para hareketi kaybolmaz: okunamayan blok aralığı yeniden okunur |
| `ethereum-rpc-latency-high` | warning | RPC çağrılarının p95'i 15 dk boyunca 3 sn'nin üstünde | Sağlayıcının durum sayfası; sürüyorsa birincili değiştirin. Yavaş okuma izlemeyi, mutabakatı ve backend'in bakiye parçalarını (`reconciliation-network-failed`) etkiler |
| `outbound-transfer-stuck` | warning | Bir ağın en eski `PENDING` giden satırı eşiği aştı (Ethereum 3 sa) | §D adım 6 |
| `outbound-transfer-backlog` | warning | Bir ağda 15 dk boyunca eşikten fazla `PENDING` giden satır (varsayılan 25, `OUTBOUND_PENDING_ROWS_ALARM_THRESHOLD`) — kesintide satırlar birikiyor; TRON'da yaş eşiği olmadığı için oradaki tek birikme alarmı budur | O ağın servisinin `/health`'i, gönderim işinin log'u ("waits", "transient failure"). Satırları elle `FAILED` yapmayın |
| `reconciliation-network-failed` | warning | Backend'in günlük defter mutabakatı bir ağın bakiyelerini okuyamadı — o turda defter kontrol edilmedi (uyuşmazlık değildir) | Ethereum'da bakiyeler 10'luk parçalarla, her parça 30 sn zincir okuma bütçesi altında okunur (T158 (i), düzeltme turu); bir parça düşerse 30 sn arayla iki kez daha okunur (T180), yine düşerse o ağın turu düşer ve **hiçbir uyuşmazlık yazılmaz**. Servis hiç açılmadıysa tur önce 10 dakika bekler (T229; log `Reconciliation waits for the blockchain service of …`): açılıştan sonra bu alarm geldiyse servis 10 dakikada kalkmamış demektir, konteynerine ve log'una bakın; düzelince sonraki tur alarmı kapatır. Servis `/health`'i, `ethereum-rpc-latency-high`. Sonraki başarılı tur alarmı kapatır; backend'in yeniden başlaması kapatmaz (T226). **TRON (T172k):** yanlış ya da erişilemez token kontratı (`TRON_USDC_CONTRACT` dahil) bütün bakiye okumasını düşürür — mutabakat turu ve sıcak cüzdan izleyicisinin turu iptal olur, USDT eşik alarmı da o sürede değerlendirilmez; izleyicinin susması `hot-wallet-monitor-stale` ile 2 saatte çalar. Kontrol: servis log'unda `unexpected response`, `skinora_blockchain_tron_api_errors_total{error_type="unexpected_response"}` |
| `reconciliation-run-too-long` | warning, para (§P.4) | T180: backend'in günlük defter mutabakatı turu (iki ağ birlikte) bir saati geçti ya da bir saattir sürüyor. Bütün adresler okunduğu için süre adres sayısıyla uzar | Uyuşmazlık değildir, ödemeler etkilenmez. Beklenen: Ethereum'da 1.000 adres ~6 dk (hesap). `ethereum-rpc-latency-high`, `tron-api-errors-high` ve backend log'unda yeniden okunan parçalar. Bir sonraki kısa tur kapatır. Backend yeniden başladıysa açık alarm, açılıştan sonraki ilk tur bitene kadar açık kalır; o turun kendisi takılırsa bir saat dolunca yine çalar (T229) |
| `reconciliation-overdue` | warning, para (§P.4) | T229: bir ağın son başarılı defter mutabakatı, takvimin (`reconciliation.schedule_cron`) izin verdiğinden 2 saatten fazla eski. Varsayılan günlük takvimde son başarılı turdan 26 saat 15 dakika sonra çalar: 15 dakikalık bekleme, 03:00'ü kapalı geçiren backend açılınca kaçan turu koşabilsin diyedir. Uyuşmazlık değildir; defter zincirle karşılaştırılmıyor demektir | `reconciliation-network-failed` de çalıyorsa tur koşuyor ama bakiyeleri okuyamıyor: önce onu giderin. Çalmıyorsa tur hiç koşmuyor: §R.3'te mutabakatın kilidi. Sonraki başarılı tur kapatır. Hiç başarılı tur olmamış yeni kurulumda ve kapalı ağda çalmaz. Takvimi sıklaştırdıysanız ilk tura kadar çalabilir |
| `gas-fee-fallback-charged` | warning | Backend, son 1 saatte bir iade kesintisini ya da payout split'ini canlı gas tahmini olmadan yazdı (iki ağ; iadede 12 sn içinde 3 deneme sonrası — T160b). `basis="measured"`: aynı türden son ölçülen tahmin (≤ 6 sa) ayardan düşüktü ve o kesildi, `basis="static"`: ayar (taze ölçüm yok ya da ölçüm ayara eşit/üstünde — yedek min(ölçülen, ayar)) | §J.7 madde 5 |
| `deposit-refund-daily-limit-held` | warning | Backend, iki ağ (T169a): bir ağın depozit adreslerinden son 24 saatte yapılan iadeler `blockchain.*.deposit_refund_daily_limit_usdt` (100) tavanına geldi ve sıradaki iade bekliyor (`skinora_backend_deposit_refund_limit_held_rows` > 0). Para hareket etmedi; iade `PENDING`, deneme hakkı harcanmadı | §M.4 |
| `outbound-destination-sanctioned` | warning, para (§P.4) | Backend, iki ağ (T177, ⚠ GÜVENLİK ⚠ PARA): çıkmayı bekleyen bir ödeme ya da iadenin alıcı adresi yaptırım listesinde; satır bekletiliyor (`row` = satır kimliği). Para hareket etmedi, deneme hakkı harcanmadı | §M.5 "Engelli satırlar" |
| `outbound-dispatch-paused` | warning, para (§P.4) | Backend (T172a doğrulama S4-4, ⚠ PARA): `outbound.dispatch_paused` 30 dk'dır durdurulmuş okunuyor (değer `false` değil ya da satır yok) — hiçbir ödeme, iade, sweep gitmiyor, iki ağ | Geri yükleme sürüyorsa beklenir (§N.8 adım 2–7). Sürmüyorsa: `SELECT [Key], Value FROM SystemSettings WHERE [Key] = 'outbound.dispatch_paused'` — `false` değilse Admin → Ayarlar'dan `false` (audit'lenir); satır yoksa migration'ları uygulayın |

### J.3 Uzun kesinti (servis 24 saatten uzun kapalı)

- **T158'den sonra ayrılan depozitler** kesintiden etkilenmez: backend her depozitin türetildiği andaki `finalized` bloğu (`PaymentAddresses.MonitorFromBlock`) saklar ve her izleme başlatmasında (dakikada bir yeniden kurma, iptal sonrası devir, açılış kurtarması) servise gönderir; servis depoziti o bloktan itibaren, sıfır bakiye tabanıyla okur.
- **İki şerit (T158 düzeltme turu, yönetici kararı — ⚠ PARA):** yeniden başlatmadan sonra her depozitin son ~24 saati (7.200 blok; taze depozitte yalnız kendi başlangıç bloğundan sonrası) **canlı şeritte** her tikte okunur — taze ödeme T158 öncesi kadar hızlı bildirilir (ölçüm: 15 sn), geçmiş ne kadar uzun olursa olsun. Başlangıç bloğundan oraya kadar olan geçmiş **tarih şeridinde**, arka planda, tikin yalnız ilk yarısında okunur. **Bedel artık her yeniden başlatmada taze ödemeye değil, yalnız bu arka plan okumasına düşer:** 30 günlük bir iptal sonrası depozitin geçmişi tempolu (200 CU/s, 10 blokluk aralık) ~7,4 sa, 8 günlük bir depozitinki ~1,9 sa sürer; maliyet aynıdır (30 günde ≈ 216.000 blok ≈ 43.200 `eth_getLogs` ≈ 2,6 M CU — Alchemy Free aylık 30 M CU; kota planlamasında sayın). Bu sürede o depozitin eski geçmişindeki bir geç ödeme geç bildirilir (kaybolmaz) ve depozit saatlik mutabakata girmez. İzleyin: `skinora_ethereum_monitor_history_deposits` (geçmişi okunan depozit sayısı) sıfıra inince arka plan okuması bitmiştir; `skinora_ethereum_monitor_catch_up_deposits` canlı şeridin geri okumasıdır (dakikalar).
- **T158'den önce ayrılmış depozitler** (`MonitorFromBlock` NULL) eski kurala bağlıdır: yeniden başlatmadan sonra yalnız `ETHEREUM_MONITOR_RESTART_LOOKBACK_BLOCKS` (7.200 ≈ 24 sa) geri okunur. Kesinti daha uzunsa değeri kesinti süresini kapsayacak kadar büyütüp servisi yeniden başlatın (§B), iş bitince eski değere döndürün.
- **İptal sonrası izleme (T178):** backend, 30 günlük pencerede olan iptal sonrası adresleri dakikada bir servise yeniden kaydeder (`EnsurePostCancelMonitorJob`). Servis tek başına yeniden başlarsa izleme en geç bir dakikada döner; **backend'i yeniden başlatmak gerekmez.** Pencerenin sonu servis kapalıyken geçtiyse adres yeniden kurulmaz, satır `STOPPED` olur; o arada para gelmiş olabilir, §V.2 ile bakılır.
- **Yeniden başlatmanın bedeli (T178'de sahte zincirle sayıldı):** Ethereum'da 10 blok başına 2 `eth_getLogs`; bedeli en eski depozit belirler, adres sayısı değil (sorgu başına 1.000 adrese kadar). En eski iptal 30 günlükse yukarıdaki ≈ 43.200 istek ≈ 2,6 M CU, **her Ethereum servisi yeniden başlatmasında** (hesap; aylık 30 M CU kotanın ~%9'u). Servis çalışırken ek istek yoktur. **`ethereum-quota-projection` yeniden başlatmadan sonra bir güne kadar çalabilir:** alarm son 24 saati 30'la çarpar, bu ise bir kerelik okumadır; aylık toplama sağlayıcı panelinden bakın. Servis art arda çöküp kalkıyorsa önce durdurun, sonra nedenini arayın. TRON'da yeniden başlatma, adres başına 2 liste isteği ve eski transfer başına 1 olay sorgusudur; sonrası olağan sıklıktır.

### J.4 Yanlış EVM ağına gelen para — elle kurtarma (08 §3.0 "Yanlış ağ", K6/K7)

Alıcı ödemeyi Ethereum depozit adresine ama başka bir EVM ağında (BSC, Arbitrum, Polygon, Base …) gönderdiyse para kaybolmaz: aynı anahtar her EVM ağında aynı adresi kontrol eder. **Otomatik kurtarma yoktur;** alıcı destek talebi açar.

1. **Talebi doğrulayın.** Alıcıdan zinciri ve işlem hash'ini alın; o ağın gezgininde (bscscan, arbiscan, polygonscan …) hash'in Skinora depozit adresine (işlemin `PaymentAddresses.Address`'i) gittiğini, token'ı ve tutarı doğrulayın. Depozitin `HdWalletIndex`'ini veritabanından alın. Hash başka bir adrese gidiyorsa kurtarılacak bir şey yoktur.
2. **İade adresini teyit edin.** Para alıcının **o ağdaki** bir adresine gönderilecek. Alıcıdan o ağdaki adresini yazılı alın ve sahipliğini teyit edin (ör. o adresten küçük bir test transferi ya da imzalı mesaj); borsa adresi ise borsanın o ağı desteklediğini doğrulayın.
3. **Anahtarı çevrimdışı türetin.** Ethereum tohumunun çevrimdışı yedeğini **ağ bağlantısı olmayan** bir makinede kullanın; yol `m/44'/60'/0'/0/{HdWalletIndex}` (BIP-32 kök düğümünden, BIP-39 parolası boş — 08 §3.7.2). Türetilen adresin depozit adresiyle aynı olduğunu doğrulayın. Tohumu ya da anahtarı hiçbir çevrimiçi araca, tarayıcı eklentisine, servise girmeyin. **TRON tohumu bu işlemde kullanılmaz** (K7).
4. **Gas'ı o ağda sağlayın.** Depozit adresine o ağın yerel token'ından (BNB, ETH, POL …) gönderim için gereken kadarını operatörün kendi cüzdanından gönderin. Skinora'nın yakıt / sıcak cüzdanını kullanmayın: onların her işlemi servisin günlüğüne girmelidir (§D adım 7 — Ethereum mainnet'teki nonce'ları etkilemez ama alışkanlık olarak ayrı tutun).
5. **Transferi imzalayın.** Çevrimdışı makinede, o ağın `chainId`'siyle, token kontratına `transfer(alıcı, tutar)` işlemini imzalayıp çevrimiçi makineden yayınlayın. Tutar: **gelen tutarın tamamı** iade edilir; kurtarma gas'ını platform üstlenir, alıcıdan kesinti ya da hizmet ücreti alınmaz (⚠ PARA — yönetici kararı, T158 düzeltme turu; 11 §F8 "T158 kararları").
6. **Kaydedin.** Destek talebine iki hash'i (gelen, iade), ağı, tutarı, işlemi yapan iki kişiyi yazın; admin audit notu düşün. Bu transferler Skinora defterine (`BlockchainTransactions`) girmez — Ethereum mainnet mutabakatını etkilemez.
7. **Anahtarı imha edin.** Türetilmiş özel anahtar çevrimdışı makinede bellekte kaldıysa makineyi kapatın; anahtarı hiçbir yere yazmayın.

İki kişi kuralı: adım 3–5'i iki kişi birlikte yapar (biri imzalar, öteki adres / tutar / zinciri sesli kontrol eder).

### J.5 Doğrulanamayan gönderim (`ethereum-transfer-status-unverified`)

Ne zaman olur: servisin gönderim günlüğü bir satırın hash'ini tanımıyor (günlük volume'ü kayboldu ya da eski yedekten geri yüklendi — §D adım 1–2) ve zincirdeki makbuz backend satırının beklediği `Transfer` olayını (kontrat, gönderici, alıcı, tam tutar) taşımıyor. Servis `UNKNOWN` döner; backend satırı **onaylamaz ve başarısız saymaz**: `DETECTED` kalır, `ErrorMessage` `TRANSFER_UNVERIFIED: …` (11 T158 (g) — ⚠ PARA, fail-closed).

1. Satırı bulun: `SELECT Id, TransactionId, Type, Network, TxHash, FromAddress, ToAddress, Amount, Token FROM BlockchainTransactions WHERE Status = 'DETECTED' AND ErrorMessage LIKE 'TRANSFER_UNVERIFIED%';`
2. Hash'i Etherscan'de açın; makbuzun `Transfer` olaylarını satırla karşılaştırın.
3. **Para satırın alıcısına gitmişse** (ör. sıcak cüzdandan, doğru tutar — günlük kaybolduğu için servis bilemedi; ya da satırın `FromAddress`'i boş bir payout ve backend'de `ETHEREUM_HOT_WALLET_ADDRESS` tanımlı değildi): satır elle onaylanır (iki kişi, audit notu — §D adım 7.4'teki elle yolun kuralı). T157'nin admin aracı burada kullanılmaz: araç yalnız `PENDING` ve hash'siz satırı kapatır, bu satır zaten hash taşıyor. **Yeniden göndermeyin.**
4. **Para gitmemişse** (başka bir transfer, başka alıcı/tutar): o hash bu satırın gönderimi değildir. Satırın gerçek durumunu günlük yedeğinden ve zincirden (gönderen hesabın o nonce'taki işlemi) çıkarın; yeniden gönderim kararı yöneticinindir (madde 6).
5. Günlüğü kurtardıysanız (yedekten geri yükleme) servis hash'i yeniden tanır ve satır kendiliğinden ilerler.
6. Bu satır `DETECTED` olduğu için §S'nin SQL'i ve yeniden gönderme aracı onu kabul etmez; yeniden gönderilmesi gerekiyorsa önce proje sahibine sorulur.

### J.6 Sweep sonrası iade (bilgi)

Sweep olmuş bir Ethereum işleminin alıcı iadesi (`BUYER_REFUND` — mutabakat geri alma, uyuşmazlık sonucu) **sıcak cüzdandan** çıkar (08 §3.7.6 "Kaynaklar", 11 T158 (f)): ücret tahmini sıcak cüzdanı fiyatlar, gönderim `source: "HOT_WALLET"` ile imzalanır, sıcak cüzdanın günlük çıkış tavanına sayılır, satırın `FromAddress`'i sıcak cüzdandır (defter mutabakatı onu sıcak cüzdan çıkışı sayar). Sweep yoldayken (`PENDING` / `DETECTED`) iade bekler (`SWEEP_IN_FLIGHT`, satır `PENDING`, deneme hakkı harcanmaz); sweep başarısızsa iade depozitten çıkar. ⚠ PARA: sweep yoldayken kuyruğa giren iade sıcak cüzdan ücretiyle fiyatlanır; sweep sonra başarısız olur ve iade depozitten (yakıtlı, daha pahalı) çıkarsa alıcı yine satırdaki tutarı alır, **gas farkını platform üstlenir** (yakıt cüzdanı öder). Gönderimde yeniden fiyatlanmaz — gönderim işi her denemede koşar, yeniden fiyat imzalanmış olabilecek bir satırın tutarını değiştirirdi (T152: bir kimlik, bir imza). Yalnız sweep başarısız olursa (platform tarafı arıza, nadir) olur (yönetici kararı, T158 düzeltme turu). Fazla ödeme, yanlış token ve geç ödeme iadeleri sweep'e girmediği için her zaman depozitten çıkar. TRON da T220'den beri aynı kaynak kuralını kullanır (08 §3.3; bekleyen iade §M.5). Sıcak cüzdanda USDT ve gas için ETH bulunmalıdır (§D adım 8).

### J.7 Gas tahmini (`GAS_ESTIMATE_UNAVAILABLE`, `GAS_ESTIMATE_ABNORMAL`, `ethereum-gas-estimate-abnormal` — T159a)

Servis hiçbir gas miktarını sabit varsaymaz (yönetici kararı, ⚠ PARA; 08 §3.7.5 "Uygulandı (T159a)"): token gönderimi `eth_estimateGas` + %10, yakıt yakıt cüzdanından depozite 1 wei'lik düz ETH gönderiminin tahmini (depozitin hesap durumu dahil); ücret tavanı bu tahminlere bölüşülür. Sebep: T159 Sepolia provasında boş hesaba ETH 204.600 gas tuttu, sabit 21.000'lik yakıt zincirde geri döndü.

1. **`GAS_ESTIMATE_UNAVAILABLE` (satır `PENDING`, ErrorMessage'da kod):** düğüm tahmini veremedi (`header not found`, `block not found`, taşıma arızası). Kendiliğinden geçer — backend dakikada bir yeniden sorar, deneme hakkı harcanmaz. 3 saati aşarsa `ethereum-transfer-wait` çalar: servis log'unda "could not be estimated" satırının sebebi; sağlayıcıysa `ETHEREUM_RPC_PRIMARY_URL`'i değiştirin (§J.2 `ethereum-rpc-latency-high` ile aynı yol). Yakıt tahmini yakıt cüzdanında en az 1 wei ister: yakıt cüzdanı tamamen boşsa tahmin de düşer (önce `ethereum-wallet-eth-low` çalmış olur — §V.5).
2. **`GAS_ESTIMATE_ABNORMAL` + `ethereum-gas-estimate-abnormal` (critical):** tahmin 21.000'in altında ya da 1.000.000'un üstünde. İmza yok. Sırayla: (a) log'daki `leg` ve `estimate`; (b) `leg="token"` ise USDT / USDC kontratı değişti mi (Etherscan'de proxy / implementation olayı, Tether / Circle duyurusu) — değiştiyse gönderimleri durdurun ve yöneticiye bildirin; (c) aynı çağrıyı ikinci sağlayıcıya elle sorun (`eth_estimateGas`, aynı gönderen / alıcı / calldata) — yalnız biri anormalse sağlayıcıyı değiştirin; (d) ağ bir hard fork'la gas tarifesini değiştirdiyse ve gerçek tahmin 1.000.000'u geçiyorsa bu sınır kod sabitidir (`MAX_GAS_ESTIMATE`), değiştirmek yönetici kararıdır. Sınır geçince satırlar kendiliğinden ilerler.
3. **Tavanın üstünde bekleme (`FEE_ABOVE_CAP`):** gas pahalılaşınca (yeni hesaba yakıt, ilk kez token alan adres) aynı 0,50 $ tavanı daha az gas başı fiyata izin verir; gönderim ücret düşünce kendiliğinden çıkar. **Sepolia provası:** Sepolia'nın bahşiş medyanı ~1 gwei'dir (taban 16 wei) — yeni depozitten sweep ≈ 0,61 $, ilk kez alan adrese iade ≈ 0,89 $ tutar ve 0,50 $ tavanında bekler. Provada `blockchain.ethereum.fee_cap_usd_per_transfer`'i geçici olarak `1.00` yapın, prova bitince `0.50`'ye döndürüp veritabanından teyit edin. Mainnet'te bugünkü bahşişle (~0,01 gwei) aynı akış ~0,01 $'dır.
4. **Elle müdahale gerekmez:** T159 provasındaki geçici çareler (depozite elle ETH, alıcı adresine önceden token) artık gereksizdir. Bir depozite dışarıdan ETH gönderilirse servis onu depozitin kendi ETH'si sayar (yakıt 21.000 gas'a düşer) ve `ethereum-deposit-native-eth` çalar — yapmayın.
5. **`gas-fee-fallback-charged` (warning, backend, iki ağ — T160b):** bir kesinti canlı tahmin olmadan yazıldı ve **sonradan düzeltilmez** (08 §3.1a). Etiketler: `network`, `flow` (`refund`, `hot-wallet refund`, `payout`), `reason` (`unavailable` — 3 denemede tahmin gelmedi; `rejected` — tahmin `max_charged_gas_fee_usdt`'yi aştı; `no_sender` — depozit adresi yok), `basis` (`measured` / `static`). Sırayla: (a) backend log'unda "charged without a live estimate" satırı ve önceki "asking again" satırlarının `Failure`'ı; (b) o ağın servisi ayakta mı, `estimate-fee` log'unda hangi kod (`FEE_ESTIMATE_SIMULATION_FAILED`, `RPC_ALL_PROVIDERS_FAILED`, `ETH_PRICE_UNAVAILABLE`, TronGrid hatası); (c) `basis="static"` tekrarlıyorsa ayarın (`blockchain.refund_gas_fee_estimate_usdt` / `blockchain.ethereum.refund_gas_fee_estimate_usdt`) ağın bugünkü tarifesine yakın olduğunu kontrol edin — süreç yeniden başladıysa ölçüm bellekten silinmiştir ya da ölçüm ayarın üstündedir (yedek min(ölçülen, ayar) olduğu için ayar kesilir, aradaki farkı platform üstlenir); (d) iade onaylanınca satırın `GasFee`'sini gerçekleşen ücretle karşılaştırın (Ethereum `RealizedFeeWei`). Alarm son yedekten 1 saat sonra kendiliğinden kapanır.

---

## K. Deneme yayını — bu PC, Docker Desktop + Cloudflare Tunnel (T161)

> **Bağlam (proje sahibi kararı, 2026-10-21).** Kiralık sunucu yok. Deneme yayını proje sahibinin bilgisayarında, **mevcut Docker Desktop** ve **Cloudflare Tunnel** ile yapılır; yalnız test ağları (TRON Nile + Ethereum Sepolia). **Modemde port açılmaz** — dış trafik yalnız tünelden gelir: cloudflared Cloudflare'a **dışarı doğru** bağlanır ve isteği compose iç ağından edge'e (`skinora-reverse-proxy:80`) iletir. Alan adı **`getskinora.com`** (T162, 2026-10-24; `skinora.com` alınamadı); tünel ve Cloudflare Access §K.5. Gerçek ağ (mainnet) için sunucu kararı sonra verilir — aynı compose orada da çalışır (§K.6).
>
> **Güncelleme (proje sahibi kararı, 2026-12-12):** deneme yayını **2026-12-13'te kiralık bir Linux sunucuya taşındı** (Contabo Cloud VPS 6) — §K.10. Bu bölümdeki "bu PC" anlatımı ilk kurulumun kaydıdır; komutlar sunucuda aynıdır (klasör `/opt/skinora`, Git Bash öneki ve `MSYS_NO_PATHCONV` gerekmez). Gerçek ağ kararı değişmedi (T171).
>
> Deneme yayını, geliştirme stack'inin (`-f docker-compose.yml`, proje `escrow`) **yanında** çalışır ve ona dokunmaz: ayrı proje adı, ayrı container'lar, ayrı ağ, ayrı volume'ler, ayrı `.env.trial`, ayrı `secrets/trial/`.

### K.1 Geliştirme stack'inden farkı

| Konu | Geliştirme (`-f docker-compose.yml`) | Deneme yayını (`+ -f docker-compose.trial.yml`) |
|---|---|---|
| Compose projesi | dizin adı (`escrow`) | **`skinora-trial`** (overlay'deki `name:`; `-p` verilirse o geçer) |
| Container adları | sabit (`skinora-backend` …) | projeden türer (`skinora-trial-skinora-backend-1` …) — çakışmaz |
| Volume'ler | `escrow_skinora-db-data` … | `skinora-trial_skinora-db-data` … — **ayrı veritabanı** |
| Ağ | otomatik alt ağ | **`172.30.161.0/24`** (sabit, değişkensiz — T162; dinamik aralık `.0/25`, tünel bağlayıcısı `172.30.161.250`); backend'in `X-Forwarded-For`/`-Proto` güveni (`ReverseProxy__KnownNetworks__0`) bu aralığa sabitlenir |
| Değerler | `.env` | **`.env.trial`** (`--env-file`; `.env.*` gitignored). İçinde **`SKINORA_TRIAL_STACK=1`** işareti zorunludur: yoksa overlay render bile etmez (§K.4) |
| Docker secret'lar | `secrets/` | **`secrets/trial/`** ([`secrets/README.md`](../secrets/README.md)) |
| Host portları | hepsi `127.0.0.1` (§K.2) | iç servis portu **yok**; yalnız operatör için `127.0.0.1:8090` (edge), `127.0.0.1:3011` (Grafana), `127.0.0.1:3012` (Uptime Kuma) |
| Ortam modu | `.env`'den | **zorlanır**: `ASPNETCORE_ENVIRONMENT=Production`, `NODE_ENV=production` |
| Grafana parolası | `secrets/grafana_admin_password.txt` | `secrets/trial/grafana_admin_password.txt` — T171b'den beri iki stack'te de **dosya yoksa/boşsa Grafana açılmaz** (`first-boot.sh`, `CREDENTIAL_MISSING`); `admin` geri düşüşü kalktı |
| Tünel | yok | `skinora-cloudflared` (profil `tunnel`), token'sız açılmaz (§K.5) |
| Steam taklidi (T172d) | yok | isteğe bağlı üçüncü overlay `docker-compose.trial.steam-fake.yml`, yalnız `scripts/trial/steam-fake.sh on\|off` ile; `.env.trial`'da `SKINORA_STEAM_FAKE=1` ister (§K.9) |

### K.2 Port politikası (T161 kabul kriteri)

- **`docker-compose.yml` (geliştirme ve gelecekteki sunucu):** her host portu `127.0.0.1`'e bağlıdır — veritabanı (1433), Redis (6379), backend (5000), frontend (3000), sidecar'lar (5100/5200/5300), Loki (3100), Prometheus (9090), Grafana (3001), Uptime Kuma (3002). Bu portlar yalnız bu makineden açılır, LAN'dan ya da internetten **açılmaz**. Servisler birbirine compose ağıyla ulaşır; host portuna ihtiyaçları yoktur. Ayarı olan tek servis edge'dir: `NGINX_BIND_ADDRESS` (varsayılan `127.0.0.1`).
- **`docker-compose.trial.yml`:** iç servislerin portları `ports: !reset []` ile tamamen kaldırılır; yalnız üç operatör portu `127.0.0.1`'de kalır. Dış trafik **yalnız** tünelden gelir.
- **`docker-compose.override.yml`** artık port yayımlamaz: compose override'daki port listesini taban dosyanınkine **ekler**, yani oradaki çıplak `"5000:5000"` aynı porta ikinci bir `0.0.0.0` bağı açardı.
- **CI kapısı:** `scripts/compose-exposure.test.mjs` (job "3c. Script test") üç kombinasyonu `docker compose config` ile render eder ve `127.0.0.1` dışına bağlı her portta, deneme yayınında port yayımlayan her iç serviste, sabit container adında, `secrets/trial/` dışından gelen secret'ta, Grafana yönetici parolasının değişken olarak geçmesinde (T171b'den beri dosya) ve `.env.trial` işareti (`SKINORA_TRIAL_STACK`) olmayan render'da **kırmızı** olur. Metin değil render edilmiş model okunur: `!reset` etiketi YAML anchor'ı (`<<: *x`) üzerinden verildiğinde compose onu **sessizce düşürür** ve taban portlar kalır (Compose v5.1.0'da ölçüldü) — overlay etiketleri bu yüzden her serviste tek tek yazılıdır.
- **E2E stack'i (`docker-compose.e2e.yml`) kapsam dışıdır:** sabit test değerleri taşır, CI runner'ında host portlarına bağlanan Playwright/harness tarafından kullanılır ve deneme yayınıyla aynı anda çalıştırılmaz.

### K.3 Ön koşullar

| Gereken | Not |
|---|---|
| Docker Desktop + Compose ≥ 2.24 | `!reset` / `!override` etiketleri. Bu makinede v5.1.0 |
| .NET 9 SDK + `dotnet-ef` 9.0.3 | Yalnız migration **betiğini üretmek** için (host'tan veritabanına bağlanılmaz — deneme yayınında DB portu yok) |
| Deneme yayınına **ayrı** testnet cüzdanları | TRON: `secrets/trial/tron_*.txt` (tohum + sıcak anahtar, T163), sıcak/soğuk adres `.env.trial`'da; Ethereum: `secrets/trial/ethereum_*.txt`. İkisi de üretildiği gün yedeklenir (§L). **Geliştirme stack'inin cüzdanları paylaşılmaz:** iki veritabanı aynı tohumdan aynı indeksleri (0, 1, 2 …) türetir ve iki stack aynı depozit adreslerini izler; iki imzacı aynı sıcak cüzdandan gönderir (Ethereum'da aynı hesabın nonce'u iki ayrı günlükle yarışır, günlük çıkış tavanları ikiye bölünmez) |
| Yeni sırlar | `secrets/trial/` altında JWT, iki webhook sırrı, üç iç anahtar (≥ 32, servis başına ayrı — T171a, §L.9) + T171b: `mssql_sa_password.txt`, `redis_password.txt`, `grafana_admin_password.txt` — hepsi **yeniden** üretilir, geliştirmeden kopyalanmaz. `mssql_sa_password` için `openssl rand -hex` **tek başına yetmez** (yalnız küçük harf + rakam; SQL Server parola kuralı dört kümeden üçünü ister, boş volume'de `not complex enough` ile exit 255 — ölçüldü): `printf '%sAa1!\n' "$(openssl rand -hex 24 \| tr -d '\r')"`; giriş betiği kuralı karşılamayan dosyada SQL Server'ı başlatmaz (`CREDENTIAL_WEAK`). Diğer ikisi `openssl rand -hex 32 \| tr -d '\r'` (Grafana sondaki CR'yi reddeder) |
| Steam Web API anahtarı, TronGrid anahtarı, Ethereum RPC URL'leri | §G.0, §J.1 ile aynı değerler — T171b'den beri `secrets/trial/steam_api_key.txt`, `tron_api_key.txt` (+ `_secondary`), `ethereum_rpc_primary_url.txt` (+ `_backup`) |
| Bilgisayar açık ve uyumaz | Deneme yayını bu makine kadar ayaktadır; Windows uyku/hazırda bekletme kapatılır (Güç seçenekleri), Docker Desktop "Start when you sign in" açık |

**RAM (ölçüldü 2026-10-21, Docker/WSL2 sınırı 3 GB):** tam deneme yığını (12 servis, ethereum dahil) boştayken ≈ **1,56 GiB** tutar (db 829 MiB, backend 183, uptime-kuma 125, grafana 83, frontend 79 …); sığar, OOM ya da yeniden başlama yok. **Yığın açıkken imaj derlemesi yapmayın:** frontend'i sıfırdan derlemek (`build --no-cache`) kullanılabilir belleği 431 MB'a, swap'ı 1024/1024 MB'a (tamamen dolu) çekti ve veritabanını swap'a itti (RSS 829 → 334 MiB). Önce derleyin, sonra açın: `$TRIAL build` yığın **durmuşken** (`$TRIAL down`), ardından `$TRIAL up -d --wait`. Güncelleme gerekiyorsa aynı sıra. Soğuk backend + frontend derlemesi yığın açıkken denenmedi; kaçının.

### K.4 Kurulum adımları

Komutlar Git Bash içindir (`MSYS_NO_PATHCONV=1`, `/opt/...` yollarının Windows yoluna çevrilmesini önler). Bütün komutlar **repo kökünden** ve **aynı önekle** koşulur. `-f docker-compose.trial.yml` ya da `-p` unutulursa komut geliştirme projesine gider. `--env-file .env.trial` unutulursa komut **trial projesine** gider ama değerleri geliştirme `.env`'inden alırdı (aynı TRON tohumu, anahtarlar, DB parolası); bunu overlay'deki `SKINORA_TRIAL_STACK` kapısı keser: işaret yalnız `.env.trial`'da tanımlıdır, yoksa komut `SKINORA_TRIAL_STACK is not set` hatasıyla durur (`config`, `up`, `down` dahil):

```bash
TRIAL="docker compose -p skinora-trial --env-file .env.trial -f docker-compose.yml -f docker-compose.trial.yml"
# Ethereum açıksa her komuta --profile ethereum, tünel açıksa --profile tunnel eklenir.

# 1) Değerler — şablondan, deneme yayınına özgü değerlerle
cp .env.example .env.trial
echo 'SKINORA_TRIAL_STACK=1' >> .env.trial     # zorunlu işaret; .env.example'a KONMAZ (hook yalnız .env.example'ı commit'e bırakır)
#    §A'daki 19 + §B secret'ları (K.3: hepsi YENİ) + test ağı değerleri:
#    TRON_NETWORK=nile, TRON_USDT_CONTRACT=<Nile>, TRONSCAN_TX_BASE_URL=https://nile.tronscan.org/#/transaction/
#    ETHEREUM_NETWORK=sepolia, ETHERSCAN_TX_BASE_URL=https://sepolia.etherscan.io/tx/
#    (T171b — DB/Redis/Grafana parolaları ve sağlayıcı anahtarları .env.trial'a YAZILMAZ: adım 2)
#    PUBLIC_ORIGIN ve STEAM_OPENID_* → https://getskinora.com (tünelin public hostname'i, §K.5 adım 6)
#    ASPNETCORE_ENVIRONMENT / NODE_ENV yazılsa da overlay Production'a zorlar.
#    NGINX_* deneme yayınında etkisizdir (portlar overlay'den gelir).

# 2) Sırlar — dosya olarak taşınanlar
umask 077; mkdir -p secrets/trial
: > secrets/trial/cloudflare_tunnel_token.txt          # token §K.5 adım 2 (boşsa tünel açılmaz)
: > secrets/trial/tron_hd_mnemonic.txt; : > secrets/trial/tron_hot_wallet_private_key.txt   # T163 — HER ZAMAN gerekir; testnet tohumu/anahtarı yazılır
#    --profile ethereum için: secrets/trial/ethereum_*.txt (secrets/README.md)
#    T171a — ortak sırlar (HER ZAMAN; deneme yayını Production: eksik/kısa → backend açılmaz, §L.9)
for f in jwt_secret blockchain_webhook_secret steam_sidecar_internal_key blockchain_sidecar_internal_key; do
  [ -s secrets/trial/$f.txt ] || openssl rand -hex 32 > secrets/trial/$f.txt; done
for f in ethereum_sidecar_internal_key ethereum_webhook_secret; do   # Ethereum açıksa doldurun, değilse boş
  [ -e secrets/trial/$f.txt ] || : > secrets/trial/$f.txt; done
for f in resend_api_key resend_webhook_signing_secret telegram_bot_token telegram_webhook_secret_token grafana_smtp_password heartbeat_url; do
  [ -e secrets/trial/$f.txt ] || : > secrets/trial/$f.txt; done   # değerleri §P adımları yazar
#    T171b — üçüncü taraf kimlik bilgileri (§L.9): üç parola ZORUNLU ve YENİ (boşsa DB/Redis/Grafana açılmaz)
#    sa parolası SQL Server kuralına uymalı (dört kümeden üçü — hex tek başına uymaz, CREDENTIAL_WEAK); CR'siz yazılır (Grafana CR'yi reddeder)
[ -s secrets/trial/mssql_sa_password.txt ] || printf '%sAa1!\n' "$(openssl rand -hex 24 | tr -d '\r')" > secrets/trial/mssql_sa_password.txt
for f in redis_password grafana_admin_password; do
  [ -s secrets/trial/$f.txt ] || openssl rand -hex 32 | tr -d '\r' > secrets/trial/$f.txt; done
for f in steam_api_key tron_api_key tron_api_key_secondary ethereum_rpc_primary_url ethereum_rpc_backup_url; do
  [ -e secrets/trial/$f.txt ] || : > secrets/trial/$f.txt; done   # değerleri printf '%s\n' '<değer>' > ile yazın
#    Sırlar yazıldıktan sonra çevrimdışı yedek: §L.4

# 3) Render kontrolü — uyarısız ve hatasız olmalı
$TRIAL config --quiet

# 4) Veritabanı + şema (host'tan bağlantı YOK — betik container içinde koşar)
$TRIAL up -d --wait skinora-db
#    T171b — sa parolası konteynerin kendi secret dosyasından, SQLCMDPASSWORD ile (komut satırına girmez)
sa_sqlcmd() { MSYS_NO_PATHCONV=1 $TRIAL exec -T skinora-db bash -c 'SQLCMDPASSWORD="$(cat /run/secrets/mssql_sa_password)" exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C "$@"' sa_sqlcmd "$@"; }
(cd backend && dotnet ef migrations script --idempotent \
   --project src/Skinora.Shared/Skinora.Shared.csproj \
   --startup-project src/Skinora.API/Skinora.API.csproj \
   --context AppDbContext -o "${TMPDIR:-/tmp}/trial-migrate.sql")
MSYS_NO_PATHCONV=1 $TRIAL cp "${TMPDIR:-/tmp}/trial-migrate.sql" skinora-db:/tmp/migrate.sql
sa_sqlcmd -b -Q "IF DB_ID('Skinora') IS NULL CREATE DATABASE [Skinora]"
sa_sqlcmd -b -I -d Skinora -i /tmp/migrate.sql > /dev/null
#    Doğrula: migration sayısı repo'daki dosya sayısına eşit (§G.0a adım 2'deki türetme)
sa_sqlcmd -h -1 -d Skinora -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM __EFMigrationsHistory"

# 5) Tüm stack — skinora-db-backup da başlar ve ilk tam yedeği alır (§N, T164)
$TRIAL up -d --build --wait
#    (§G.5 tuzakları burada da geçerli: yeniden kurulumdan sonra
#     $TRIAL restart skinora-reverse-proxy skinora-grafana)

# 6) Yerel duman testi (yalnız bu makineden)
curl -s http://127.0.0.1:8090/nginx-health                              # ok
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:8090/health   # 200

# 7) Süper admin — önce tarayıcıdan Steam ile bir kez giriş (Users satırı oluşsun)
#    -I zorunlu: onsuz Msg 1934 (QUOTED_IDENTIFIER) ve işlem geri alınır (2026-10-24 ölçüldü)
sa_sqlcmd -b -I -d Skinora -v SteamId="<steamid64>" -i /dev/stdin < scripts/bootstrap/01-super-admin.sql
#    Sonra tarayıcıda çıkış + giriş; panel ana başlıkta bağlantısız: /tr/admin/dashboard
```

**Ölçülen iki tuzak (2026-10-21, adım 4):**
- **BOM:** `dotnet ef migrations script` dosyayı UTF-8 **BOM**'la yazar; `sqlcmd -i /dev/stdin` (stdin'den okuma) BOM'u tanımaz ve ilk satırda `Incorrect syntax near ''` ile durur. Dosyayı `docker compose cp` ile container'a kopyalayıp `-i <dosya>` ile okutmak BOM'u doğru işler. (`01-super-admin.sql` BOM'suzdur; stdin yolu onun için çalışır.)
- **`QUOTED_IDENTIFIER`:** `sqlcmd` bu ayarı varsayılan olarak **kapalı** açar; filtreli indeksler `CREATE INDEX failed because the following SET options have incorrect settings: 'QUOTED_IDENTIFIER'` ile reddedilir. `-I` bayrağı zorunludur. Betik idempotenttir — yarıda kalırsa düzeltilip yeniden koşulur (her migration kendi transaction'ında).

**Güncelleme — çalışan deneme yayınına yeni migration'lar (T172h; 2026-12-09 T172g kurulumunda ölçüldü).** Kurulu bir veritabanına yalnız yeni migration'lar **aralık betiğiyle** uygulanır (önce §N yedeği, yığın durdurulmuşken imajlar derlenir — Docker VM belleği):

```bash
# a) Son uygulanan migration (aralığın başı)
sa_sqlcmd -h -1 -d Skinora -Q "SET NOCOUNT ON; SELECT TOP 1 MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC"
# b) Aralık betiği: <önceki> = (a)'nın adı, <sonraki> = repodaki son migration
(cd backend && dotnet ef migrations script <önceki> <sonraki> \
   --project src/Skinora.Shared/Skinora.Shared.csproj \
   --startup-project src/Skinora.API/Skinora.API.csproj \
   --context AppDbContext -o "${TMPDIR:-/tmp}/trial-update.sql")
```

- **Tuzak — kollar birleşince aralık betiği geçiş atlar (⚠ PARA; 2027-01-01 ölçüldü):** yukarıdaki (a) en büyük adı verir, ama eksik geçişler ondan **eski** damgalı olabilir. `feature/p2p-canli` kurulmuş bir veritabanında en büyük ad `20261229060256_T179…`'dur; pazar yerinin üç geçişi (T181 × 2, T182) daha eskidir, aralık betiği **boş** çıkar ve yeni kod eksik tabloyla açılır. Kollar birleşince (b) yerine `dotnet ef migrations script --idempotent` (aynı `--project`, `--startup-project`, `--context`, `-o`) kullanılır. Hangi yolla olursa olsun uygulamadan sonra `SELECT COUNT(*) FROM __EFMigrationsHistory` repodaki geçiş sayısına eşit olmalıdır (iki kol birleşince 76); eşit değilse backend açılmaz.
- **Tuzak — tek batch, Msg 207:** EF aralık betiği (`migrations script <önceki> <sonraki>`) ifadeleri **`GO`'suz tek batch** olarak üretir. SQL Server batch'i bütünüyle derler: aynı migration'da önce eklenen bir kolona bakan ifade (ör. yeni kolon üzerinde `CHECK` kısıtı) derleme anında `Msg 207, Invalid column name` verir ve **bütün batch düşer — hiçbir şey uygulanmaz** (T172f → T172g, 2026-12-09).
- **Uygulamadan önce dosyayı düzeltin:** kolon ekleyen her `ALTER TABLE … ADD …;` ifadesinden **sonra** ayrı bir satıra `GO` yazın. `GO` batch'i böler, transaction'ı bölmez; betiğin `BEGIN TRANSACTION;` … `COMMIT;` aralığı **tek transaction** olarak kalır — **ancak `SET XACT_ABORT ON;` ile** (adım d'deki sarmalayıcı dosya). Açıkken hata veren ilk ifade transaction'ın tamamını geri alır ve batch'i durdurur; `sqlcmd -b` de sqlcmd'yi o batch'ten sonra durdurur, sonraki batch'ler (artık transaction dışında) çalışmaz. İkisi de zorunludur.
- **Tuzak — `XACT_ABORT` olmadan `-b` yetmez:** ifade düzeyinde kalan bir hata (PK/FK/`CHECK` ihlali yapan `INSERT`/`UPDATE` gibi) batch'i durdurmaz. Hata son batch'teyse aynı batch'teki migration geçmişi `INSERT`'i, geçmiş sayısı kontrolü ve `COMMIT;` yine çalışır: migration **yarım uygulanır ve "uygulandı" diye kaydedilir**; sqlcmd 1 ile çıksa da geri alınacak bir şey kalmaz. Ölçüldü (LocalDB, `-b -I`, 2026-12-09, T172h doğrulaması ve düzeltmesi): sarmalayıcısız betikte PK ihlalinden sonra yeni kolon ve geçmiş satırı kaldı (1/1); aynı betik sarmalayıcıyla koşunca ikisi de geri alındı (0/0), hatasız betik sarmalayıcıyla normal `COMMIT` oldu. T172g kurulumunda (2026-12-09) migration bu sarmalayıcıyla uygulandı.
- **`COMMIT;`'ten önce beklenen satır sayısı kontrolü** (betikte birden çok `COMMIT;` varsa her birinden önce): veri değiştiren her `UPDATE`/`INSERT`'in hemen arkasına (aynı batch'te) önizlemede sayılan değerle `IF @@ROWCOUNT <> <beklenen> BEGIN ROLLBACK TRANSACTION; THROW 50001, 'satır sayısı tutmadı', 1; END` ve `COMMIT;`'in hemen önüne migration geçmişi kontrolü. Bu kontroller yanlış satır sayısını yakalar, hata veren ifadeyi yakalamaz — onu `XACT_ABORT` yakalar:

```sql
IF (SELECT COUNT(*) FROM [__EFMigrationsHistory] WHERE [MigrationId] IN (N'<göç-1>', N'<göç-2>')) <> <beklenen>
BEGIN ROLLBACK TRANSACTION; THROW 50002, 'migration geçmişi sayısı tutmadı', 1; END;
COMMIT;
```

```bash
# c) Önizleme (yazmayan): etkilenecek satırları sayan SELECT'ler — beklenen değerler buradan alınır
# d) Uygulama — sarmalayıcı XACT_ABORT'u açar ve betiği :r ile içine alır (betiğin kendisine
#    dokunulmaz; :r BOM'lu dosyayı doğru okur — ölçüldü). Dosyalar container'a kopyalanır
#    (BOM tuzağı yukarıda); -b -I zorunlu. Sarmalayıcıyı atlayıp update.sql'i doğrudan koşmayın.
printf 'SET XACT_ABORT ON;\n:r /tmp/update.sql\n' > "${TMPDIR:-/tmp}/trial-apply.sql"
MSYS_NO_PATHCONV=1 $TRIAL cp "${TMPDIR:-/tmp}/trial-update.sql" skinora-db:/tmp/update.sql
MSYS_NO_PATHCONV=1 $TRIAL cp "${TMPDIR:-/tmp}/trial-apply.sql" skinora-db:/tmp/apply.sql
sa_sqlcmd -l 60 -b -I -d Skinora -i /tmp/apply.sql   # -l 60: backend durunca DB AUTO_CLOSE yüzünden kapanır; yük altında ilk giriş 8 sn'yi aşabilir (T172m kurulumu, 2026-12-15)
# e) Doğrula: (a) artık <sonraki>'yi verir; migration sayısı repodaki dosya sayısına eşit
```

### K.5 Tünel, alan adı ve HTTPS (T162)

**Durum (2026-10-24):** alan adı **`getskinora.com`** (Cloudflare'de; `skinora.com` alınamadı — marka Skinora kalır, yalnız dağıtım adresi değişti). Tünel `skinora-trial` Cloudflare'de hazır; public hostname `getskinora.com` → **`http://skinora-reverse-proxy:80`** (DNS CNAME tünele). Token `secrets/trial/cloudflare_tunnel_token.txt`'de. Önünde **Cloudflare Access** var (§K.5.2) — tünel açıkken bile dışarıdan gelen herkes önce giriş ekranına düşer.

1. **Tünel (yeniden kurulurken):** Zero Trust → Networks → Tunnels → *Create a tunnel* (Cloudflared). Kurulum ekranındaki **token**'ı kopyalayın — `cloudflared service install` komutunu **çalıştırmayın** (Windows servisi değil, compose içindeki container kullanılır).
2. **Token'ı dosyaya yazın** (tek satır, tırnaksız): `secrets/trial/cloudflare_tunnel_token.txt`. Token env değişkeni olarak taşınmaz (`docker inspect` göstermesin diye); cloudflared onu `TUNNEL_TOKEN_FILE` ile Docker secret'tan okur.
3. **Public hostname:** `getskinora.com` → Service **`http://skinora-reverse-proxy:80`**. Container adı değil **servis adı** yazılır — deneme yayınında container adları projeden türer. `www` tanımlı değil (gerekirse aynı servise ikinci hostname + Access uygulamasına ikinci alan adı).
4. **Başlatın:** `$TRIAL --profile tunnel up -d --wait`. Önce `skinora-tunnel-preflight` koşar; token dosyası boşsa `TUNNEL_TOKEN_MISSING` yazıp **1** ile çıkar ve cloudflared **hiç başlatılmaz** (fail-closed). Token doluysa `$TRIAL --profile tunnel logs skinora-cloudflared` içinde dört `Registered tunnel connection` satırı görünür. **Durdurma:** `$TRIAL --profile tunnel stop skinora-cloudflared` (yığın açık kalır, site Cloudflare'den `530` döner).
5. **cloudflared host'ta port açmaz.** Kendi metrik ucu container içindedir; yayımlanmaz.
6. **`.env.trial`:** `PUBLIC_ORIGIN=https://getskinora.com` ve dört `STEAM_OPENID_*` → `https://getskinora.com` (realm), `…/api/v1/auth/steam/callback`, `…/api/v1/auth/steam/re-verify/callback`, `…/auth/callback`. Steam `return_to` doğrulaması tam metin eşitliğidir; adres yanlışsa giriş `openid.return_to mismatch` ile düşer.

#### K.5.1 Gerçek istemci IP'si ve `https` şeması (nasıl çalışıyor)

- **Sertifika:** TLS Cloudflare kenarında biter; sertifikayı Cloudflare alır ve **kendisi yeniler** (ölçüm: Let's Encrypt, `getskinora.com` + `*.getskinora.com`, 90 gün). Bizim tarafta sertifika dosyası yoktur; cloudflared → nginx düz HTTP'dir, compose ağının içinde.
- **Bağlayıcının sabit adresi:** `docker-compose.trial.yml` cloudflared'ı **`172.30.161.250`**'ye sabitler; ağın dinamik aralığı `172.30.161.0/25`'tir (`ip_range`), yani bu adres başka bir container'a verilemez. Ağ ve adres **değişkensiz**dir (eski `TRIAL_NETWORK_SUBNET` kalktı): nginx yapılandırması değişken okuyamaz, alt ağ tek başına kayarsa istemci IP'si sessizce kaybolurdu. Adresi değiştirmek `nginx/nginx.conf` ile **aynı commit'te** yapılır; `scripts/compose-exposure.test.mjs` ikisi ayrışırsa CI'ı kırar.
- **nginx (`nginx/nginx.conf`):** `set_real_ip_from 172.30.161.250` + `real_ip_header CF-Connecting-IP` — `$remote_addr` yalnız bağlayıcıdan gelen istekte Cloudflare'in yazdığı ziyaretçi IP'si olur. Başka her eşin (yerel `127.0.0.1:8090` operatör portu — Docker Desktop'ta ağ geçidi `172.30.161.1`'den gelir —, başka bir container) `CF-Connecting-IP`'si yok sayılır. Aynı kural `CF-IPCountry` (`$skinora_trusted_edge`, T166; artık `$realip_remote_addr` ile, yani **soket** adresine göre) ve `X-Forwarded-Proto` için geçerlidir: backend'e giden şema bağlayıcıdan gelen istekte Cloudflare'inki (`https`), diğerlerinde nginx'in kendi `$scheme`'i (`http`). Cloudflare'den düz `http` ile gelen istek nginx'te `301 → https://<host><yol>` alır. Davranış `scripts/nginx/edge-realip.test.mjs`'te gerçek nginx imajıyla sınanır.
- **Backend:** `ReverseProxy__KnownNetworks__0=172.30.161.0/24`, `ForwardLimit=1` — `X-Forwarded-For`'un son halkası (nginx'in yazdığı ziyaretçi IP'si) `RemoteIpAddress`, `X-Forwarded-Proto` `Request.Scheme` olur. Rate limit kovası (`skinora:ratelimit:auth:ip:<ip>`), geo-block ve VPN sinyali böylece ziyaretçiye göre çalışır.
- **Geliştirme stack'i** (`172.20.0.0/16`) bu adresi içermez: orada hiçbir başlığa güvenilmez — "eksik bilgi", "yanlış güven" değil.
- **Cloudflare'in kendi koruması:** istemcinin kendisi `CF-Connecting-IP` gönderirse Cloudflare isteği kenarda **403** ile reddeder (ölçüldü); sahte `X-Forwarded-For` ise kovaya etki etmez (son halka gerçek IP).

#### K.5.2 Cloudflare Access (deneme yayını kapısı)

Deneme yayını herkese açık değildir. Access uygulaması tünelin önünde durur; kimlik doğrulamasız istek uygulamaya (nginx'e) **hiç ulaşmaz**.

| Öğe | Değer |
|---|---|
| Uygulama | `skinora-trial` (self-hosted), alan adı `getskinora.com` (tüm yollar), oturum 24 sa — id `c4ce39b7-cae7-4f7b-a026-847909d3dd01` |
| Politika 1 — `ev-ip` | **Bypass**, kaynak IP `<ev IP>/32` (bu PC'nin evdeki genel IP'si). Bu IP'den gelen istek giriş ekranı görmez. Gerçek değer repoda yazılmaz (repo public; ev adresinin ifşası istenmez) — yalnız Cloudflare'de `ev-ip` politikasında tutulur. Güncel değer: `curl -s https://api.ipify.org`. Yeniden kullanılabilir politika, id `632baa07-a637-411b-a76b-17d6eed92d01` |
| Politika 2 — `sahip` | **Allow**, sahibin e-posta adresleri; giriş yöntemi **One-time PIN** (e-postaya kod) |
| Kurulum | Yönetici, API ile (2026-10-24). Panelde: Zero Trust → Access → Applications → `skinora-trial` |

**Kurulum (yeniden gerekirse, panelden):** Zero Trust → Settings → Authentication → *One-time PIN* ekli olmalı. Access → Applications → *Add an application* → Self-hosted → ad `skinora-trial`, alan adı `getskinora.com`, oturum 24 sa → politikalar: (1) `ev-ip` Action **Bypass**, Include → *IP ranges* → `<ev IP>/32`; (2) `sahip` Action **Allow**, Include → *Emails* → sahip adresleri. Bypass, Allow'dan önce gelir.

**Ev IP'si değişince (`ev-ip` güncelleme).** Ev bağlantısının genel IP'si sabit değilse (modem yeniden başlaması, operatör) bu PC'den açılan site de giriş ekranına düşer; site yine çalışır, yalnız bypass bozulur. Yeni IP: `curl -s https://api.ipify.org`.
- **Panel:** Zero Trust → Access → Policies → `ev-ip` → Include → IP ranges → yeni `<ip>/32` (eskisini silin) → Save.
- **API** (Access: Apps and Policies Edit yetkili token; token **ekrana/geçmişe yazılmaz**, dosyadan okunur):
  ```bash
  T="$(tr -d '\r\n' < secrets/cloudflare_api_token.txt)"
  ACC="<hesap id>"   # panel → hesap ana sayfası; ya da zones?name=getskinora.com cevabındaki account.id
  NEW_IP="$(curl -s https://api.ipify.org)"
  curl -s -X PUT "https://api.cloudflare.com/client/v4/accounts/$ACC/access/policies/632baa07-a637-411b-a76b-17d6eed92d01" \
    -H "Authorization: Bearer $T" -H "Content-Type: application/json" \
    -d "{\"name\":\"ev-ip\",\"decision\":\"bypass\",\"include\":[{\"ip\":{\"ip\":\"$NEW_IP/32\"}}]}" | grep -o '"success":[a-z]*'
  ```
  Beklenen `"success":true`. PUT listenin tamamını değiştirir; eski IP kalmaz — eski adres başka bir aboneye geçmiş olabilir, kalması bir açıktır.
- **Doğrulama:** bu PC'den `curl -s -o /dev/null -w '%{http_code}\n' https://getskinora.com/nginx-health` → `200`; Access'e düşüyorsa `302` (`*.cloudflareaccess.com`).

**İleride: webhook yolları için bypass (yalnız belge — henüz oluşturulmadı).** Access, insan olmayan çağrıları da giriş ekranına çevirir. Dış servislerin bize çağrı yaptığı uçlar açıldığında (§P) her biri için **yol bazlı bypass** gerekir; yoksa çağrı `302 → cloudflareaccess.com` alır ve servis teslimatı "başarısız" sayar:
- **Telegram:** `getskinora.com/api/v1/webhooks/telegram` — bypass, kaynak IP'leri Telegram'ın yayımladığı aralıklarla (`149.154.160.0/20`, `91.108.4.0/22`) sınırlı; uçta ayrıca `X-Telegram-Bot-Api-Secret-Token` doğrulanır.
- **Resend:** `getskinora.com/api/v1/webhooks/resend` — Resend sabit IP yayımlamaz; yol bazlı **Everyone** bypass, uçta Svix imzası (`resend_webhook_signing_secret`) doğrulanır.
- **Nasıl:** Access → Applications → *Add* → Self-hosted, alan adı `getskinora.com`, **path** `api/v1/webhooks/telegram` (ayrı uygulama; daha özel yol önceliklidir) → tek politika Action **Bypass**. Yalnız webhook yolu açılır — `/api/` geneli değil. Sonra sağlayıcının test çağrısıyla `2xx` görülür.
- **Steam OpenID dönüşü** (`/api/v1/auth/steam/callback`) bypass **gerektirmez**: tarayıcı yönlendirmesidir, Access çerezini taşıyan kullanıcının kendisi gelir.
- Deneme yayını herkese açılırken (pilot) Access uygulaması kaldırılır ya da politikası değişir — karar sahibin (T175).

#### K.5.3 T162 ölçümü (2026-10-24, bu PC)

Yığın §K.4 ile sıfırdan kuruldu (yeni sırlar, testnet cüzdan dosyaları boş, Steam/TronGrid anahtarı geliştirmeden kopya; migration 65/65). Grafana ölçümde kapalıydı: deneme yayınının `telegram_bot_token.txt`'i boş ve boş token Grafana'yı açmaz (§L.9, §P — sahip adımı).

| Kontrol | Komut | Sonuç |
|---|---|---|
| Tünel | `$TRIAL --profile tunnel up -d …` · logs | 4 × `Registered tunnel connection` (fra03, ist03, ist07, fra10) |
| **Dış erişim (Access)** | dış bir getirici üzerinden (`r.jina.ai`) `https://getskinora.com/?p=<rastgele>` ve `/api/health?q=<rastgele>` | ikisi de **`<takım>.cloudflareaccess.com` "Log in to skinora-trial"** (e-posta kodu); nginx access log'unda bu istekler **yok** — uygulamaya ulaşmadı |
| Sertifika | `openssl s_client -connect getskinora.com:443 -servername getskinora.com` | `CN=getskinora.com`, SAN `getskinora.com, *.getskinora.com`, Let's Encrypt, `Verify return code: 0 (ok)` |
| İstemci IP'si (nginx) | bu PC'den istek → nginx access log | `<ev IP>` (bağlayıcının adresi değil) |
| İstemci IP'si (backend) | Redis `--scan --pattern '*ip:*'` | `skinora:ratelimit:auth:ip:<ev IP>` |
| Sahte başlık | tünelden `-H 'CF-Connecting-IP: 1.2.3.4'` · `-H 'X-Forwarded-For: 1.2.3.4'` · yerel `127.0.0.1:8090`'a ikisi + `X-Forwarded-Proto: https` | Cloudflare **403** · kova yine `<ev IP>` · yerelde log `172.30.161.1`, kova `ip:172.30.161.1` |
| Şema + Steam | `curl -D - 'https://getskinora.com/api/v1/auth/steam?returnUrl=%2Fen%2Fdashboard'` | `302` Steam; `openid.return_to=https://getskinora.com/api/v1/auth/steam/callback`, `openid.realm=https://getskinora.com`; `Set-Cookie: skinora_oid_rt=…; path=/api/v1/auth; secure; samesite=lax; httponly` (Domain özniteliği yok → çerez yalnız `getskinora.com`'a bağlı) |
| Düz http | `curl 'http://getskinora.com/api/v1/auth/steam?returnUrl=%2F'` | `301 → https://getskinora.com/…` (nginx'in kuralı — access log'da `301`) |
| Tünel kapalı | `stop skinora-cloudflared` sonrası | `530` |

**Bu ölçümün söylemediği:** backend'in `https` gördüğü canlıda doğrudan okunmadı (istek log'u şemayı yazmıyor); gösteren: Steam'e giden `return_to`/çerez, nginx testi (bağlayıcıdan `X-Forwarded-Proto: https`) ve backend entegrasyon testi (`ForwardedProto_IsBelievedOnlyFromTheTrustedProxy`). Steam ile tarayıcıdan tam giriş yapılmadı — **sahip adımı:** tarayıcıda `https://getskinora.com` → *Sign in with Steam* → dönüşte giriş yapılmış olmalı; geliştirici araçları → Application → Cookies → `https://getskinora.com` altında `refreshToken` (`Secure`, `HttpOnly`, yol `/api/v1/auth`).

### K.6 Gelecekteki Linux sunucu (gerçek ağ — karar sonra)

Aynı `docker-compose.yml` çalışır; iki seçenek:

| Seçenek | Nasıl | Host güvenlik duvarı |
|---|---|---|
| **(a) Tünel (önerilen)** | Bu bölümün aynısı: overlay ya da eşdeğer bir üretim overlay'i, cloudflared dışarı bağlanır | Gelen trafikte **yalnız SSH** (tercihen yalnız yönetici IP'sinden); 80/443 bile açılmaz |
| **(b) Doğrudan 80/443** | `.env`'de `NGINX_BIND_ADDRESS=0.0.0.0`; sertifika nginx'te (tünelsiz seçenek — bugün yapılandırılmadı; T162 tünel yolunu kurdu) | Gelen trafikte 22 + 80 + 443; geri kalan her şey `deny` |

**⚠ Docker, ufw'yu atlar.** Docker yayımlanan portlar için kendi iptables zincirlerini (`DOCKER`, `DOCKER-USER`) ufw'nun `INPUT` kurallarından **önce** işler; `0.0.0.0`'a yayımlanmış bir port, `ufw deny` olsa bile internetten açılır. Bu yüzden taban dosya iç portları `127.0.0.1`'e bağlar ve bunun için bir ayar sunmaz. Ek kısıt gerekiyorsa ufw değil `DOCKER-USER` zinciri kullanılır.

**Doğrulama (sunucuda):** `ss -ltnp` → `127.0.0.1` dışında yalnız 22 (ve (b)'de 80/443) dinlenir; ayrıca **başka bir makineden** `nmap -Pn -p- <sunucu-ip>` aynı sonucu vermelidir. Yerel tarama yetmez: kural "makine ne dinliyor" değil "dışarıdan ne açılıyor" sorusudur.

### K.7 T161 ölçümü (2026-10-21, bu PC)

Yığın `-p skinora-t161` proje adıyla (geliştirme projesi `escrow`'a dokunmadan), §K.4 adımlarıyla kuruldu: migration 60/60 (repo'daki migration dosyası sayısı 60), `up -d --build --wait` → 11 servis `healthy` (+ render servisi `Exited (0)`). Ölçüm, geliştirme stack'i kapalıyken; aynı makinede başka ajanların testcontainers konteynerleri çalışıyordu.

| Kontrol | Komut | Sonuç |
|---|---|---|
| Docker'ın yayımladığı portlar | `docker ps --format '{{.Names}} {{.Ports}}'` | yalnız `reverse-proxy 127.0.0.1:8090->80`, `grafana 127.0.0.1:3011->3000`, `uptime-kuma 127.0.0.1:3012->3001`; db, redis, backend, frontend, iki sidecar, loki, prometheus yalnız container portu (`1433/tcp`, `5000/tcp` …) — host'a bağ **yok** |
| Host'ta Docker'ın dinlediği soketler | `Get-NetTCPConnection -State Listen` (sahibi `com.docker.backend`) · `netstat -ano` | projeye ait yalnız `127.0.0.1:3011`, `127.0.0.1:3012`, `127.0.0.1:8090`. Listede görünen `[::]:64110` / `[::]:64120` başka bir ajanın testcontainers konteynerleri (`testcontainers-ryuk-*`, `epic_tesla`) — bu projeden değil. `0.0.0.0:80` PID 4 (Windows System/http.sys) — Docker değil |
| LAN adresinden erişim | `TcpClient.Connect` → `127.0.0.1` ve Wi-Fi adresi `192.168.1.104`, portlar 8090 3011 3012 1433 6379 5000 5100 5200 3100 9090 | `127.0.0.1`: 8090/3011/3012 **açık**, diğerleri kapalı · `192.168.1.104`: **hepsi kapalı** |
| Edge duman testi | `curl http://127.0.0.1:8090/nginx-health` · `/health` · `/` · Grafana `/api/health` | `ok` · 200 · 307 (frontend yönlendirmesi) · 200 |
| İç anahtar, iç ağdan | backend container'ından `curl http://skinora-steam-sidecar:5100/api/inventory/<id>` ve `POST http://skinora-blockchain-sidecar:5200/api/wallet/derive` | anahtarsız **401** · doğru anahtarla 503 (`HD_WALLET_NOT_CONFIGURED` — rota çalıştı, tohum ölçümde bilerek boştu) |
| İç anahtarsız açılış | `$TRIAL run --rm --no-deps -e INTERNAL_KEY= skinora-steam-sidecar` · `-e INTERNAL_KEY=<13 karakterlik test değeri> skinora-blockchain-sidecar` | `refused to start: INTERNAL_KEY_MISSING`, çıkış **1** · `refused to start: INTERNAL_KEY_TOO_SHORT`, çıkış **1** |
| Token'sız tünel | boş ve yalnız boşluklu `cloudflare_tunnel_token.txt` ile `$TRIAL --profile tunnel up -d skinora-cloudflared` | preflight `TUNNEL_TOKEN_MISSING`, `exit 1`; `up` çıkışı 1; cloudflared **`Created`** (hiç başlatılmadı) |
| Token'lı tünel (sahte değer) | `not-a-real-token` | preflight `tunnel token present`; cloudflared başladı, `Provided Tunnel token is not valid.` (token dosyadan okundu); container env'inde yalnız `TUNNEL_TOKEN_FILE=/run/secrets/cloudflare_tunnel_token`; port **yok** |
| Ağ ve güven aralığı | `docker network inspect` · backend env | `172.30.161.0/24` · `ReverseProxy__KnownNetworks__0=172.30.161.0/24`, `ASPNETCORE_ENVIRONMENT=Production` |
| Temizlik | `$TRIAL --profile tunnel --profile ethereum down -v --rmi local --remove-orphans` | `skinora-t161` container/volume/ağ **0**; `escrow_*` volume'leri **8** (dokunulmadı) |

**Bu ölçümün söylemediği:** dışarıdan (internetten ya da LAN'daki başka bir cihazdan) tarama yapılmadı — LAN kontrolü bu makinenin kendi Wi-Fi adresine bağlanma denemesidir. Docker Desktop `127.0.0.1` bağını host'un loopback'ine kurar; Wi-Fi adresinde dinleyen soket yoktur (`Get-NetTCPConnection`). Modemde port yönlendirme yoktur (sahip kararı). Gerçek dış tarama T162'de, tünel bağlandıktan sonra alan adı üzerinden yapılır.

**Bağımsız doğrulamanın ek gözlemleri (2026-10-21):**
- **Bu makinede IIS (HTTP.sys, PID 4) `0.0.0.0:80` dinliyor** (Sarus/ICA uygulamaları) ve `192.168.1.104:80` LAN'dan 200 döner. Skinora'dan değildir ve modemde yönlendirme yoktur; ama deneme yayını bu makinede olacağı için sahibin bilmesi gerekir.
- **Geçersiz ama boş olmayan tünel token'ı** cloudflared'ı `restart: unless-stopped` yüzünden yeniden başlatma döngüsüne sokar (~2 dk'da 9 yeniden başlama); port açmaz, sır sızdırmaz, yalnız log gürültüsüdür. Preflight bilerek yalnız boş token'ı keser.
- **Yerel E2E stack'i (`docker-compose.e2e.yml`) portları `0.0.0.0`'da bırakır** (14333 DB — bilinen `sa` parolası —, 5000, 5100–5300, 8080). Bu PC'de E2E koşulurken koşu boyunca LAN'dan erişilebilir; E2E'yi ağa güvenmediğiniz bir yerde koşmayın.

### K.8 Durdurma ve silme

- **Durdur (veri kalır):** `$TRIAL down` — tünel profiliyle başlatıldıysa `$TRIAL --profile tunnel down`.
- **Sil (veritabanı dahil, geri dönüşü yok):** `$TRIAL down -v`. Yalnız `skinora-trial_*` volume'lerini siler. **Öneksiz `docker compose down -v` koşmayın** — geliştirme projesinin volume'lerini siler. Veritabanı yedekleri host klasöründedir (`backups/trial/db`, §N) ve `down -v` ile **silinmez**.
- Geliştirme stack'i bu komutlardan etkilenmez; iki proje aynı anda çalışabilir (port çakışması yoktur: deneme yayını iç port yayımlamaz, operatör portları 8090/3011/3012).

### K.9 Steam taklidi (T172d) — yalnız deneme yayını, mainnet'te ASLA

> **Ne zaman:** satıcı hesabında takas edilebilir eşya yokken (takastan ya da pazardan gelen eşya 7 gün kilitli) Steam'e bağlı senaryoları (ilan, kabul, hazırlık, teslimat, mutabakat) sınamak için. **Yalnız Steam taklit edilir:** TRON ve Ethereum gerçek servislerde ve gerçek test ağlarında (Nile / Sepolia) kalır; Steam girişi (OpenID) ve profil okuması gerçektir. Sahip kararları 2026-12-01: overlay + backend yeniden oluşturma, sürme CLI ile (admin sayfası yok — backlog `SteamFakeAdminPanel`), alarm yok, A/B hesapları, eşya adları `[TAKLİT]` önekli, açık işlem varken mod değişimi reddedilir.

**Parçalar.** Overlay `docker-compose.trial.steam-fake.yml` iki şey ekler: (1) `skinora-steam-fake` servisi — `sidecar-fake` imajının **ayrı giriş noktası** (`dist/trialSteam.js`; TRON/Ethereum kodu, DB istemcisi, webhook imzacısı yüklenmez); kendi adı var, gerçek servisin takma adını **almaz**, host portu yok; kontrol ucu konteyner içinde `127.0.0.1:5199` (ağdan ulaşılamaz); durum ve günlük `skinora-trial_skinora-steam-fake-state` volume'ünde. (2) Backend'e `SteamSidecar__BaseUrl=http://skinora-steam-fake:5100` ve `SteamSidecar__AllowSimulated=true`. Gerçek Steam servisi ayakta kalır (Prometheus işi ve `steam-sidecar-down` alarmı etkilenmez).

**Üç kilit.**

| # | Kilit | Ne yapar |
|---|---|---|
| 1 | Compose | Overlay `SKINORA_TRIAL_STACK` **ve** `SKINORA_STEAM_FAKE` olmadan render olmaz. `SKINORA_STEAM_FAKE=1` yalnız `.env.trial`'a elle yazılır, `.env.example`'a **asla** (CI testi tutar) |
| 2 | Taklidin açılışı | `TRON_NETWORK` ∉ {nile, shasta}, `TRON_USDT_CONTRACT` boş ya da mainnet, `TRON_USDC_CONTRACT` dolu ve mainnet, Ethereum açıkken `ETHEREUM_NETWORK` ≠ sepolia, Ethereum USDT boş/mainnet ya da `ETHEREUM_USDC_CONTRACT` dolu ve mainnet, webhook sırrı / DB parolası (değişken ya da bağlı dosya), `INTERNAL_KEY` değişkeni, iç anahtar dosyası yok/kısa → **açılmaz** (`STEAM_FAKE_*`, `SHARED_SECRET_*`, `INTERNAL_KEY_*`). Değerler gerçek ödeme servislerini besleyen `.env.trial` değişkenlerinin aynısıdır |
| 3 | Backend | Taklidin her cevabı `X-Skinora-Steam-Simulated: 1` taşır. Backend bunu yalnız `AllowSimulated=true` iken okur; kapalıyken cevap **Unavailable** sayılır ve `STEAM_SIMULATED_ANSWER_REFUSED` kritik logu düşer (envanter, önbellek, trade-hold, limited, sağlık; T172g'den beri teklif listesi okuması da — okunamadı sayılır). `AllowSimulated=true` iken TRON USDT boş/mainnet, TRON USDC dolu ve mainnet, ya da Ethereum açıkken Ethereum USDT boş/mainnet veya Ethereum USDC dolu ve mainnet ise backend **açılmaz** (`STEAM_SIMULATION_ON_MAINNET`); ayar boolean değilse de açılmaz (`STEAM_SIMULATION_SETTING_INVALID`) |

**Görünürlük.** Açıkken backend her açılışta `STEAM_SIMULATION_ACTIVE` uyarısı yazar ve `skinora_backend_steam_simulated` = 1 olur; Grafana **System Overview** panosunda "Steam taklidi" göstergesi **TAKLİT AÇIK** (turuncu) gösterir. Alarm kuralı **yoktur** (sahip kararı S4). Taklit eşyaların adı `[TAKLİT] ` ile başlar; bu ad `Transactions.ItemName`'e yazılır, ekranda, bildirimlerde ve raporlarda görünür. Taklidin kendi logu `service=skinora-steam-fake` ile Loki'de; açılış satırı `STEAM_FAKE_ACTIVE` (`internalKeySource: "file"`).

**Açma.**

```bash
# Bir kez: işaret (yalnız .env.trial)
echo 'SKINORA_STEAM_FAKE=1' >> .env.trial
# Ethereum / tünel açıksa profiller:
export STEAM_FAKE_PROFILES="--profile ethereum --profile tunnel"
scripts/trial/steam-fake.sh on
#  1) açık işlem sayısı 0 değilse DURUR (CREATED, FLAGGED, ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED, ITEM_DELIVERED)
#  2) skinora-steam-fake'i derler ve açar (--wait)
#  3) backend'i overlay'le yeniden oluşturur (~30 sn kesinti)
#  4) backend logunda STEAM_SIMULATION_ACTIVE yoksa hata verir (STEAM_SIMULATION_ON_MAINNET olabilir)
```

**Sürme (CLI).** Her yazan komut `--note "<senaryo>"` ister; not günlükte (`journal.jsonl`, yalnız eklenir, `reset` dahil asla kısalmaz) ve Loki'de görünür. `--tx <işlemId>` verilen komutlarda betik satıcı/alıcı SteamID'sini, `ItemAssetId`, `ItemClassId`, `DeliveredBuyerAssetId` değerlerini **salt okur tek bir SELECT** ile alır (sa parolası DB konteynerinin kendi secret dosyasından; komut satırına girmez); yalnız `[TAKLİT]` işlemlerde çalışır.

**Takas koruması ve teklif listesi (T172g).** Gerçek Steam'deki gibi takasla gelen eşya alıcıda **7 gün korumadadır**: herkese açık envanterde (`/api/inventory`) ne listelenir ne sayılır; platform hesabının okuduğu teklif listesinde (`/api/partner-inventory/<steamId>?token=…`) **bağlam 16**'da görünür; başkasına verilemez (Steam SSS); yalnız geri alınabilir. Süre dolunca kendiliğinden **bağlam 2**'ye geçer ve açık envanterde görünür (beklemeden: `expire-protection`). Her eşyanın bir **izi** vardır (defindex, paintindex, aşınma bitleri, desen — eşyadan eşyaya farklı, ilk asset id'den türetilir) ve asset özelliklerinde desen (1), aşınma (2) ve **sertifika** (6) gelir; takasta asset id değişir, sertifika yeni id ile yeniden kodlanır, iz aynı kalır. Teklif listesi cevabı: 200 `READ` (bağlam 16 ve 2), 422 `INVALID_LINK` (bağlantı geçersiz), 503 `UNREADABLE` (`STEAM_UNAVAILABLE` / `RATE_LIMITED` / `PLATFORM_SESSION_DOWN`; gizli / okunamayan / CS2 envanteri olmayan profil de buraya düşer — gerçek cevabı ölçülmedi). Takas belirteci taklidin günlüğüne, durum dosyasına ve loguna yazılmaz (yalnız `sha256:` kısa özeti).

| Komut | Etki → backend davranışı |
|---|---|
| `scripts/trial/steam-fake.sh catalog` | Katalog anahtarları (`AK47_REDLINE_FT`, `AWP_ASIIMOV_FT`, `M4A1S_HYPER_BEAST_FT`, `GLOCK_WATER_ELEMENTAL_MW`, `USP_CORTEX_FT`, `DEAGLE_BLAZE_FN`) |
| `… seed <A-steamId> AK47_REDLINE_FT --note S5.1` (`add` ekler, `remove <steamId> --asset <id>` siler; `--untraceable` → sertifikasız "izsiz eşya") | Satıcı envanteri → ilan sihirbazında `[TAKLİT]` eşya; izsiz eşya ilana kapalı (T172g sahip kararı S2) |
| `… twin <steamId> --asset <id> --note …` | Var olan eşyanın **aynı izli** ikizi `<steamId>`'ye eklenir (yeni asset id, korumasız) → ikiz iz: otomatik karar yok, admin |
| `… visibility <steamId> public\|private\|unavailable\|no-inventory --note …` | 422 `INVENTORY_PRIVATE` / 503 / 404 `INVENTORY_NOT_FOUND`; mutabakatta Inconclusive |
| `… hold <steamId> --ma on\|off\|unavailable [--seconds N] --note …` | `off` → kabulde 403 `MOBILE_AUTHENTICATOR_REQUIRED`; `unavailable` → 503 (kapı kapanır) |
| `… limited <steamId> on\|off\|unavailable --note …` | 403 `STEAM_ACCOUNT_LIMITED`; `unavailable` → kapı kapanır |
| `… deliver --tx <id> [--protection-days N] --note S5.5` ("teslim edildi") | Asset satıcıdan alıcıya yeni id ile geçer; alıcı kopyası **N gün korumada** (varsayılan 7, `0` = korumasız). Korumadayken açık envanterde **yok** → eski sayım kanıtı (`INVENTORY_DELTA`) oluşmaz; teklif listesi bağlam 16'da izi gösterir → iz yolu teslimi görür (`BUYER_TRACE_SEEN`). Mutabakat izi bağlam 2'de bekler: korumanın sonunu beklemek yerine `expire-protection` |
| "teslim edilmedi" | Komut yok — envantere dokunulmaz; teslim süresi dolar → iptal + iade (süre kısaltma taklidin işi değil) |
| `… expire-protection --steamId <B-steamId> --asset <DeliveredBuyerAssetId> --note …` | Koruma şimdi biter: bağlam 16 → 2, eşya açık envanterde görünür → mutabakatın iki görüşü (bağlam 2'de, aralarında ≥ 10 dk) başlayabilir. `--tx` desteklemez; alıcı asset id'si `state <B-steamId>` çıktısındaki `protectedAssets`'ten |
| `… send-elsewhere --tx <id> --to <steamId> [--protection-days N] --note …` | Satıcı eşyayı üçüncü kişiye verir (üçüncü kişide korumalı) → belirsiz kanıt |
| `… reverse --tx <id> [--rotate] [--seller-context 2\|16] --note …` ("geri alındı") | **Yalnız korumadaki** eşya geri alınır (Steam SSS); koruması bitmişse komut reddedilir. Eşya alıcıdan satıcıya döner; varsayılan **orijinal `ItemAssetId`** ile → `ReversalSignature`; `--rotate` yeni id → `AmbiguousDeparture`. Satıcıda bağlam 2 (varsayılan, açık envanterde görünür) ya da 16 (korumada; kalan koruma süresiyle) — gerçek davranış **ölçülmedi**. Sertifika dönen id ile yeniden kodlanır. Mutabakat okumasından (`SettlementVerificationJob`, 5 dk) sonra anlamlı; §I kapısı kapalıyken para hareket etmez, admin'e eskale |
| `… sell-on --tx <id> --to <steamId> [--protection-days N] --note …` | Alıcı eşyayı başkasına verir → `AmbiguousDeparture`. Alıcının kopyası korumadayken **reddedilir** (korumalı eşya devredilemez) — önce `expire-protection` |
| `… wrong-item --tx <id> --catalog USP_CORTEX_FT [--protection-days N] --note …` | Satıcının eşyası gider, alıcıya başka sınıf eşya düşer (korumalı) → yanlış eşya denetimi |
| `… link-invalid --steamId <B-steamId> --token <belirteç> --note …` · `… link-valid --steamId <B-steamId> [--token <belirteç>] --note …` | Alıcı takas bağlantısını yeniledi: o belirteçle teklif listesi okuması 422 `TRADE_LINK_INVALID`; başka belirteç okunur → alıcıdan yeni bağlantı istenir, okunamama eşikleri işler. `link-valid` geri alır (belirteçsiz: o hesabın hepsi) |
| `… partner-unavailable <steamId> on\|off --note …` | O hesabın teklif listesi 503 `STEAM_UNAVAILABLE` → okunamadı: para park, eşik sonrası admin |
| `… rate-limit --seconds N --note …` | **Bütün** teklif listesi okumaları N sn 503 `RATE_LIMITED` (`0` kaldırır); açık envanter okumaları etkilenmez |
| `… session-down on\|off --note …` | Platform hesabının oturumu düştü: teklif listesi 503 `PLATFORM_SESSION_DOWN`, `/health` `steam-platform-session: degraded` (HTTP 200 — **asla** `unhealthy`, süreler dondurulmaz) |
| `… state [<steamId>]` · `… journal --tail 20` · `… status` | Okuma (günlüğe yazılmaz). `state` her hesap için `protectedAssets` (bitiş zamanıyla), `untraceableAssets`, `partnerUnavailable`, `invalidLinks`; tüm durumda ayrıca `platform` (`sessionDown`, `rateLimitedUntil`) |
| `… reset --confirm --note …` | Bütün taklit durumu silinir (koruma, geçersiz bağlantılar, hız sınırı, oturum dahil); günlük kalır |

**Kapatma (gerçek Steam'e dönüş).**

```bash
scripts/trial/steam-fake.sh off
#  1) açık işlem 0 değilse DURUR (gerekirse işlem admin panelinden iptal edilir)
#  2) backend'i overlay'SİZ yeniden oluşturur, sonra taklidi durdurur (volume ve günlük kalır)
#  3) backend logunda hâlâ STEAM_SIMULATION_ACTIVE varsa hata verir
#  4) kalıntıyı listeler: [TAKLİT] işlemlerine katılan hesapların açık flag sayısı,
#     son 30 günün YAKLAŞIK teslim etmeme sayımı, askı durumu  (ayrıca: scripts/trial/steam-fake.sh residue)
```

> **Kalıntı listesindeki teslim etmeme sütunu (`NonDeliveryApprox30d`) yaklaşıktır**, askı kuralının sayımı değildir: betik pencereyi `CreatedAt`'ten, iptali `PaymentReceivedAt`'ten sayar; backend'in `NonDeliveryAbuseEvaluator`'ı `CancelledAt` + geçmiş satırındaki önceki durumu kullanır, admin kararıyla ya da karşı taraf yüzünden düşen zaman aşımlarını saymaz. Sütun yalnız "bu hesaba bak" işaretidir; flag/askı kararı admin ekranındaki gerçek kayda göre verilir.

Doğrulama: `skinora_backend_steam_simulated` = 0 (pano göstergesi **KAPALI**), `/health` Steam bileşeni gerçek servisten sağlıklı. **Kalıntı temizliği admin ekranından yapılır** (AuditLog'lu: flag inceleme, askı kaldırma) — DB'ye elle yazılmaz. Taklit döneminde kapanmış işlemler test ağı geçmişidir, `[TAKLİT]` önekiyle ayrılır, silinmez. Kullanıcıların trade URL'leri ve cüzdanları gerçek kaldığı için dokunulmaz. Durum volume'ü (`skinora-trial_skinora-steam-fake-state`) günlük için saklanır; istenirse önce `reset --confirm`.

**Notlar.**
- Taklit kanıtı §H "ilk N gerçek teslimat" sayımına ve §I geri alma gözlemine **girmez**; o sayımlar yalnız overlay kapalıyken yapılan gerçek Steam teslimatlarıyla tutulur.
- Overlay yalnız deneme yayınına aittir; gerçek ağ kurulumunda (§O satır 14) `SteamSidecar__AllowSimulated` **yoktur**.
- T172d birleşmesi imajları değiştirir: T172 provasında P12 (imajlar birleşme commit'inden yeni) yeniden yapılır; taklitli koşu kilitli prova planına ek (EK-4) ister.
- Taklit eşyaların ikonu yoktur (ölçülebilir CDN yolu bulunamadı, T172d raporu); ekranda resimsiz görünür.
- **Boş USDC iki ağda da kabul edilir (bilinçli).** Kilit 2 ve 3 USDT için "boş = mainnet" sayar ve reddeder; USDC için yalnız **dolu ve mainnet** değeri reddeder. Bu kural TRON'da (Nile'da USDC yok, `TRON_USDC_CONTRACT` boş kalabilir) **ve Ethereum'da** (`ETHEREUM_USDC_CONTRACT`) aynıdır. Boş USDC'de backend mainnet USDC adresine düşer (`StablecoinContractOptions.Fallback`), ama ödeme servisleri test ağındadır (kilit 2 ağ adını ister) — o adres orada gerçek para taşımaz. USDC ile denenecekse test ağı kopyasının adresi yazılır.
- **Kilit 2 düğüm adresini (`TRON_FULL_NODE_URL` / `TRON_SOLIDITY_URL`) denetlemez (bilinçli).** Gerçek TRON servisi `TRON_NETWORK=nile` iken bile bu değişkenle başka bir düğüme bağlanabilir. Para koruması sözleşme kuralındadır: USDT mainnet-dışı olmak zorunda olduğundan mainnet düğümünde bile izlenen token gerçek USDT değildir. Ana makine adına bakan bir liste her sağlayıcıyı tanıyamaz, yanlış güven verirdi. Açmadan önce `.env.trial`'da düğüm adresinin Nile olduğuna gözle bakın (`.env.example`: `https://nile.trongrid.io`).
- **Compose işareti (kilit 1) yalnız tanımsız ya da boş `SKINORA_STEAM_FAKE`'i reddeder**; Compose ara değer yerleştirmesi eşitlik denetleyemez. "Tam olarak `=1`" kuralını aç/kapa betiği uygular (`^SKINORA_STEAM_FAKE=1$`); kilit 2 ve 3 bu işarete hiç bakmaz. Overlay'i betik dışında elle vermeyin.

### K.10 Deneme yayını kiralık sunucuda (2026-12-13)

> **Bağlam (proje sahibi kararı, 2026-12-12).** Contabo Cloud VPS 6 — 6 vCPU, 12 GB RAM, 200 GB SSD, AB bölgesi, Ubuntu 24.04; aylık sözleşme, taahhütsüz. Yalnız test ağları; §K.6 seçenek (a): dış trafik yalnız tünelden, gelen trafikte yalnız SSH. **Sunucunun IP adresi repoya yazılmaz** (tünelin sakladığı köken adresi).

> **Rootless Docker'dan sonra (T172o — §K.11'deki taşıma sunucuda yapıldığı andan itibaren geçerli).** Yığın root Docker'da değil, `skinora` kullanıcısının rootless Docker servisinde çalışır; root Docker kapalı ve maskelidir. Bu bölümdeki ve §K.4/§K.9/§N'deki **bütün compose ve git komutları `skinora` kullanıcısıyla, `XDG_RUNTIME_DIR` ve `DOCKER_HOST` açıkça verilerek** koşar (`runuser`/`sudo` ikisini de taşımaz):
> ```bash
> U=$(id -u skinora)
> AS_SKINORA="runuser -u skinora -- env HOME=/home/skinora XDG_RUNTIME_DIR=/run/user/$U DOCKER_HOST=unix:///run/user/$U/docker.sock"
> cd /opt/skinora
> TRIAL="$AS_SKINORA docker compose -p skinora-trial --env-file .env.trial -f docker-compose.yml -f docker-compose.trial.yml"
> ```
> - **`skinora`'nın uid'i sabit değildir** (T172p): `00-host-prepare.sh` ölçerek seçer (§K.11 "uid seçimi"; 42000 ve üstü, 1001 **değil**). Bu bölümdeki komutlar uid'i `id -u skinora` ile okur (`/run/user/<uid>`, `DOCKER_HOST`, çıkış kuralının etiketi); kontrol merkezi yardımcısına kurulumda yazılan uid de `id -u skinora`'dan alınır — hiçbir yerde 1001 ya da başka bir sayı varsayılmaz.
> - Root kabuğunda düz `docker ps` artık bağlanamaz (root Docker maskeli) — beklenen durum; `$AS_SKINORA docker ps`. Steam taklidi betiği (§K.9) de aynı önekle: `$AS_SKINORA env STEAM_FAKE_PROFILES="--profile ethereum --profile tunnel" scripts/trial/steam-fake.sh …`.
> - **Kod getirme:** paket `skinora`'nın okuyabileceği yere konur ve git `skinora` olarak koşar (root koşarsa yeni dosyalar root sahipli olur, rootless servis okuyamaz): `install -o skinora -g skinora -m 600 /root/x.bundle /home/skinora/x.bundle && $AS_SKINORA git -C /opt/skinora fetch /home/skinora/x.bundle refs/remotes/origin/main:refs/remotes/origin/main && $AS_SKINORA git -C /opt/skinora checkout -B main origin/main && rm /home/skinora/x.bundle`. İzin düzeltmesi (adım 3) de `$AS_SKINORA chmod …`.
> - **Sahiplik:** `/opt/skinora` `skinora:skinora` (modlar aynı: `secrets/trial/` 700, sır dosyaları 444, `.env.trial` 600); `backups/trial/db` konteyner uid 10001'in eşlendiği host uid'i (`/etc/subuid` başlangıcı + 10000; `40-ownership.sh` hesaplar ve yazar), 700. §N.3'teki `chown 10001:10001` rootless'ta bu uid'dir.
> - **Kontrol merkezi (2C — yönetici kararı 2026-12-15: sudo yok, systemd soket etkinleştirmesi):** panel `skinora-ops.socket`'e bağlanır (`/run/controlcenter/skinora-ops/` altında, `root:panel` 0660, `Accept=yes`, `MaxConnections=2`); systemd her bağlantı için `skinora-ops@.service` örneğini **`User=skinora`** ile açar: bağlantı betiğin stdin/stdout'u, sıkı kum havuzu (yetki yok, `NoNewPrivileges`, dosya sistemi salt okur, ağ yok — yalnız `AF_UNIX`; görünen tek kullanıcı klasörü `/run/user/<uid>`, salt okur; root Docker ve containerd soketleri görünmez), 90 sn / 128 MB sınır. İstek tek satır: `restart <servis>` ya da `logs <servis>` (servis izin listesinde olmalı). Yardımcı `/usr/local/sbin/skinora-ops` root sahiplidir ve `XDG_RUNTIME_DIR=/run/user/<uid>` ile `DOCKER_HOST=unix:///run/user/<uid>/docker.sock` değerlerini **kendisi** koyar (uid kurulumda yer tutucuya yazılır; root olarak ya da başka kullanıcıyla çalıştırılırsa durur). Panel birimi `NoNewPrivileges=yes` kalır; **sudo kuralı yoktur**. Kaynak: kontrol merkezi reposu `deploy/linux/` (`skinora-ops.socket`, `skinora-ops@.service`, `skinora-ops`). G10 ölçümlerindeki `docker ps` / `StartedAt` de `DOCKER_HOST` ile okunur. `skinora` sudo almaz, `docker` grubunda ve `panel` grubunda değildir.

| Konu | Sunucudaki hâli |
|---|---|
| Erişim | Yalnız SSH anahtarı (ed25519); parola girişi kapalı (`/etc/ssh/sshd_config.d/00-skinora-hardening.conf`: `PasswordAuthentication no`, `KbdInteractiveAuthentication no`, `PermitRootLogin prohibit-password` — `50-cloud-init.conf`'tan önce okunur, o yüzden geçerli olan bu). Root parolası yalnız sağlayıcı panelinin konsolundan geçer (anahtar kaybında kurtarma yolu) |
| Güvenlik duvarı | ufw: gelen trafik `deny`, yalnız `22/tcp`. Yığın host'ta yalnız `127.0.0.1:8090/3011/3012` yayımlar (§K.2), ufw'yu atlama tuzağı (§K.6) bu yüzden etkisiz |
| Sistem | `unattended-upgrades` açık, 4 GB swap, Docker Engine + Compose Docker'ın resmi apt deposundan (29.10 / v5.8.1), log sınırı `/etc/docker/daemon.json` (json-file, 10m × 5) |
| Klasör ve kod | `/opt/skinora` (root, 700). Sunucuda GitHub kimliği yok (repo private): yönetici PC'sinde `git bundle create x.bundle refs/remotes/origin/main` → `scp` → sunucuda `git -C /opt/skinora fetch /root/x.bundle refs/remotes/origin/main:refs/remotes/origin/main && git -C /opt/skinora checkout -B main origin/main` |
| İzinler | Repo dosyaları 644/755 · `secrets/trial/` 700, içindeki dosyalar 444 (konteyner kullanıcıları okur; host'ta root dışında kullanıcı yok) · `.env.trial` 600 · `backups/trial/db` 10001:10001, 700 (§N.3) |

**Kurulumdan önce E2E sorusu (proje sahibi kararı, 2026-12-13):** sunucuya yeni kod kurulmadan önce yönetici PC'sinde, kurulacak commit'le `node scripts/e2e-due.mjs --deploy --target <commit>` koşulur. `GEREKLİ` (çıkış 3) ya da belirlenemedi (çıkış 1) derse proje sahibine "E2E çalıştırılsın mı?" diye sorulur. Evet → `gh workflow run e2e.yml --ref main`; koşu bitince bacak sonuçları sahibine bildirilir, kurulum ondan sonra yapılır. Hayır → kurulur. E2E zamanlayıcıyla koşmadığı için (CI_CD_SETUP §1) kurulan kodun E2E'den geçip geçmediğini yalnız bu soru gösterir.

**Ölçülen tuzak — `umask 077` ile checkout (2026-12-13):** dosyalar 600 oldu, root olmayan konteyner kullanıcıları bind-mount edilen dosyaları okuyamadı: `skinora-db` `Restarting (126)`, logda `/opt/skinora/mssql-entrypoint.sh: Permission denied`. Düzeltme: `secrets`, `backups`, `.env.trial` ve `.git` dışındaki her şeye `chmod -R u+rwX,go+rX`; ardından yığın açıldı.

**Taşıma (2026-12-13):** PC yığını `$TRIAL stop -t 120` ile durduruldu (SQL Server temiz kapandı: `RecoveryUnit::Shutdown`). Dokuz volume `tar --numeric-owner` arşiviyle birebir taşındı — veritabanı, `ethereum-tx-journal`, `tron-deposit-refunds`, Redis, Grafana, Grafana provisioning, Loki, Prometheus, Uptime Kuma; arşivlerin SHA-256 özetleri iki uçta eşleşti. `steam-fake-state` PC'de kaldı (taklit kapalı, §K.9). Sırlar ve `.env.trial` değiştirilmeden kopyalandı: aynı tohumlar, aynı adres indeksleri, veritabanıyla tutarlı. Sunucudaki SQL Server imajı PC'dekinden yeni (ileri yükseltme; ters yön çalışmaz).

| Kontrol (2026-12-13) | Sonuç |
|---|---|
| `$TRIAL up -d --wait` | 16 servis `healthy` / çalışıyor |
| Veritabanı | `__EFMigrationsHistory` 67 (repo ile eşit); ilk tam yedek `verified` |
| Tünel | 4 bağlantı (Frankfurt); sunucunun IP'sinden istek Access giriş ekranına (302), `ev-ip` bypass'ı değişmedi |
| Steam platform oturumu | sunucu IP'sinden yenilendi (`PLATFORM_SESSION_REFRESHED`), telefon onayı gerekmedi |
| Sunucuda dinlenen | `ss -ltnup`: `22` + `127.0.0.1:8090/3011/3012` |
| Başka makineden tarama | `nmap -Pn -p-`: yalnız `22/tcp open`, 65534 port `filtered` |

**PC'de çift yığın kilidi:** PC'deki `.env.trial` → `.env.trial.moved-to-vps-20261213` yapıldı; PC'de `$TRIAL` artık `couldn't find env file` ile durur. Aynı tohum ve sıcak anahtarla iki yığın aynı anda açılmaz (§K.3); aynı tünel iki yerde açılırsa Cloudflare trafiği iki ayrı veritabanına böler. PC'deki volume'ler geri dönüş için silinmedi.

**Kod güncelleme (sunucuda) — ölçülen sıra (T172i + T172j kurulumu, 2026-12-13):**

1. Yönetici PC'sinde `node scripts/e2e-due.mjs --deploy --target <commit>` (yukarıdaki E2E sorusu); gerekirse sahibe sor, onay al.
2. Kodu getir: PC'de `git bundle create x.bundle refs/remotes/origin/main` → `scp` → sunucuda `git -C /opt/skinora fetch /root/x.bundle refs/remotes/origin/main:refs/remotes/origin/main && git -C /opt/skinora checkout -B main origin/main`.
3. İzin kontrolü: `umask 077` ile checkout edildiyse yukarıdaki `chmod -R u+rwX,go+rX` düzeltmesi (`secrets`, `backups`, `.env.trial`, `.git` hariç); aksi hâlde `skinora-db` `Permission denied` ile döner.
4. `$TRIAL build <değişen imajlar>` (örnek: `skinora-backend skinora-frontend`; 28 dk sürdü, 15:28–15:56Z).
5. `$TRIAL up -d --wait` (yaklaşık 2 dk).
6. Değişen yapılandırmaya göre ek `$TRIAL up -d --wait --force-recreate <servisler>` (örnek: Grafana alarm dosyaları değiştiyse `skinora-grafana-provisioning skinora-grafana skinora-prometheus`).
7. **Backend ya da frontend yeniden oluştuysa `$TRIAL restart skinora-reverse-proxy`.** Ölçülen tuzak: nginx eski backend IP'sinde kalır, `/api/*` ~5 dk 502 verir (günlük: `connect() failed (111) … upstream`). Yerel yığındaki aynı tuzak gibi.
8. Doğrula: `/api/health` 200, `/tr` 200, 15 sürekli servis Up/healthy, §P.6 kontrolleri (alarm kuralları değiştiyse satır 9: `up{job="skinora-grafana"}` = 1, `grafana_alerting_rule_evaluation_failures_total{org="1"}` = 0, kural sayısı).

**P2P kolunun ortak kurulum sırası (`feature/p2p-canli`; T172t, T176–T180, T198, T220, T223, #460, #470; ⚠ PARA):** kol bu işleri **birden** kurar. Sıra budur; aşağıdaki "kurulumuna özel" notları ayrıntı için okunur, kendi sıraları ayrıca uygulanmaz. Bu sıra henüz sunucuda denenmedi.

1. **Eski sürüm çalışırken:** E2E sorusu (yukarıda; koşulacaksa `gh workflow run e2e.yml --ref feature/p2p-canli`) ve §N yedeği. İsteğe bağlı: §R.2 sorguları (zincir ölmüş mü; yeniden başlatma izi siler). Sonra `outbound.dispatch_paused` = `true` ve en az 300 saniye bekleme; T172t daha önce kurulmadıysa onun iki salt okur sorgusu da şimdi koşulur.
2. **Kod getirme (kol ana dala birleşmediyse).** Yukarıdaki komutlar `origin/main` içindir; bu kol için (önce "SQL Server'ın temiz kapanışı" notunun 1. adımı):
   ```bash
   # yönetici PC'sinde
   git fetch origin && git bundle create x.bundle refs/remotes/origin/feature/p2p-canli
   # sunucuda (x.bundle /root'a kopyalandıktan sonra)
   install -o skinora -g skinora -m 600 /root/x.bundle /home/skinora/x.bundle
   $AS_SKINORA git -C /opt/skinora fetch /home/skinora/x.bundle refs/remotes/origin/feature/p2p-canli:refs/remotes/origin/feature/p2p-canli
   $AS_SKINORA git -C /opt/skinora checkout -B p2p-canli origin/feature/p2p-canli
   rm /home/skinora/x.bundle
   ```
   Ardından izin kontrolü ("Kod güncelleme" adım 3).
3. **`.env.trial`:** T180 notunun 1. ve 2. maddesi (`ETHEREUM_RECONCILIATION_INTERVAL_MS`, `ETHEREUM_RPC_MONTHLY_CU_BUDGET`).
4. **İmajlar:** `$TRIAL build skinora-backend skinora-frontend skinora-blockchain-sidecar skinora-ethereum-sidecar`.
5. **Durdur:** `$TRIAL stop skinora-backend`. Buradan 8. adıma kadar backend kapalı kalır.
6. **Geçiş:** §K.4 "Güncelleme" aralık betiği, son uygulanandan `20261229060256_T179_OutboundRowRetries`'e kadar. Kolda 73 geçiş vardır; sonra `__EFMigrationsHistory` 73'tür. Betikteki üç yeni geçiş: T172t (sütun ve damga), T176 (sonuç sütunları, eski satırların doldurulması), T179 (yalnız yeni `OutboundRowRetries` tablosu; var olan satır değişmez).
7. **T176 inceleme listesi** (T176 notu, 3. adım). Elle geri verilmiş ya da emin olunamayan ödeme varsa burada durulur, backend açılmaz.
8. **Önce backend:** `$TRIAL up -d --wait --no-deps skinora-backend skinora-frontend`, sonra `$TRIAL restart skinora-reverse-proxy`.
9. **Sonra iki ağ servisi:** `$TRIAL up -d --wait --no-deps skinora-blockchain-sidecar skinora-ethereum-sidecar`. Ters sıra TRON'da bir transferi iki kez kaydettirir (T220 notu). Gönderim bu adım bitmeden açılmaz: eski servis, T179'un gönderen hesap denetimini (`expectedFromAddress`) yok sayar.
10. **Kalanlar:** `$TRIAL up -d --wait`, sonra `$TRIAL up -d --wait --force-recreate skinora-grafana-provisioning skinora-grafana`.
11. **Kontrol:** "Kod güncelleme" adım 8; T176 notunun 5. maddesi (AD40 listesi); T223'ün 1. ve 2., T180'in 4., T220'nin 5. maddesi. `skinora_ethereum_monitor_refused_events` 0 olmalıdır (§J.2).
12. **En son** `outbound.dispatch_paused` = `false`.

**Geri dönüş** ters sıradadır: gönderim durdurulur, önce iki ağ servisi, sonra backend. Bir Ethereum satırı araçla yeniden gönderildiyse Ethereum servisi eski imaja döndürülmez (§S.6).

**T172m kurulumuna özel (⚠ PARA):**
- **Migration:** `20261214201608_T172m_AuditLogEntityIdLength` — `AuditLogs.EntityId` nvarchar(50) → nvarchar(100); yalnız genişletme, satır değişmez. Backend açılışta migration uygulamaz: §K.4 "Güncelleme" aralık betiğiyle (`<önceki>` = `20261208224523_T172g_TradeProtectionTrace`); `__EFMigrationsHistory` sonra 68. Betik (ölçüldü) tek işlemde `IX_AuditLogs_EntityType_EntityId`'yi düşürür, sütunu genişletir, indeksi yeniden kurar; kolon ekleyen ifade yok (Msg 207 tuzağı yok). İndeks yeniden kurulumu `AuditLogs` satır sayısıyla uzar (deneme yayınında küçük). Uygulanmazsa 51 karakterlik iki ayar (`blockchain.ethereum.fuel_wallet_eth_balance_minimum`, `blockchain.ethereum.deposit_refund_daily_limit_usdt`) admin panelinden yine 500 ile kaydedilemez.
- **Grafana:** `policies.yml` değişti (para alarmı her örnek ayrı grup, §P.4) → adım 6'daki `--force-recreate skinora-grafana-provisioning skinora-grafana` zorunlu; yalnız `up -d` eski yönlendirmede bırakır (§G.5). Kontrol §P.4'teki `/api/v1/provisioning/policies` okuması.
- **Hukuk metni tarihi:** kullanım koşulları teslim maddesi ve sorumluluk maddesindeki "satıcıya aktarılması" cümlesi (mutabakat süresi eklendi) düzeltildi, `LEGAL_TEXT_DATE` 2026-12-15; ToS sürümü değişmedi (kullanıcıdan yeniden onay istenmez — T168 kararı, T172g'deki gibi). Frontend imajı yeniden derlenir.

**T172s kurulumuna özel (admin izleme sistemi):**
- **Migration:** `T172s_AdminMonitoring` (zaman damgası için `backend/src/Skinora.Shared/Persistence/Migrations`) — üç yeni tablo (`LoginRejections`, `Visits`, `VisitEvents`), `UserLoginLogs.CountryCode` (NULL), `SystemSettings`'e iki satır (`retention.visit_days` = 180, `monitoring.visit_event_daily_cap` = 500000), yedi zaman indeksi (`Users`, `UserLoginLogs`, `TransactionHistory`, `BlockchainTransactions`, `Disputes`, `FraudFlags` → `CreatedAt`; `NotificationDeliveries` → `UpdatedAt`). Var olan satır değişmez, kolon silinmez. Backend açılışta migration uygulamaz: §K.4 "Güncelleme" aralık betiğiyle, **yeni backend imajı açılmadan önce**. Uygulanmadan açılırsa başarılı giriş kaydı da yazılamaz (`UserLoginLogs.CountryCode` yok) ve **kimse giriş yapamaz**.
- **İmajlar:** `skinora-backend` ve `skinora-frontend` birlikte (menü, izleme ekranı ve ziyaret ölçümü ön yüzde). Kenar servisler değişmez. Ters vekil ayarı değişmez: yeni uçlar var olan `/api/` yolundan geçer; sonunda adım 7'deki yeniden başlatma yine gerekir.
- **Grafana:** `security-metrics.json` değişti ("Kimlik doğrulama hataları" paneli gerçek log metnini arar: `assertion rejected`; eski sorgu hiçbir satırla eşleşmiyordu) → adım 6'daki `--force-recreate skinora-grafana-provisioning skinora-grafana`.
- **Yetki:** `VIEW_MONITORING` hiçbir role kendiliğinden eklenmez. Süper admin ekranı hemen görür; öteki roller için S19'dan işaretlenir ve o admin yeniden giriş yapar (yetki belirteçte taşınır).
- **Kontrol:** (1) admin panelinde İzleme açılır, "Sistem" sekmesinde Redis ve veritabanı çalışıyor görünür; Steam ve ağlar birkaç dakika "bilinmiyor" kalabilir, mutabakat ilk günlük tura kadar boştur; (2) gizli pencerede ana sayfa açılıp bir sayfa gezilir → "Ziyaretler"de kimliksiz ziyaret; (3) giriş yapılır → aynı ziyaret hesaba bağlanır ve "Girişler"de ülke görünür. Ziyaret hiç görünmüyorsa önce Redis'e bakılır: Redis yokken kayıt sessizce atlanır.
- **Beklenen boşluk:** ziyaretler ve giriş retleri kurulumdan önceki tarihler için yoktur; geriye doldurulamaz.

**T172t kurulumuna özel (⚠ PARA):**
- **Önce gönderimi durdurun:** Admin → Ayarlar → `outbound.dispatch_paused` = `true`, en az **300 saniye** bekleyin, kurulum bitince `false`. Neden 300: anahtar her satırdan önce okunur ama o an süren isteği kesmez, ve backend bir gönderim isteğinin cevabını 300 sn'ye kadar bekler (`BlockchainSidecar:TransferTimeoutSeconds`; büyütülmüşse o kadar bekleyin). Neden durdurulur: migration damgayı yalnız denendiği görülen satırlara yazar; eski sürümün **yarıda kalmış ilk ödeme gönderimi** iz bırakmaz.
- **Kurulumdan önce bakın** (gönderim durduktan sonra, migration'dan önce; ikisi de salt okur):
  1. Migration'ın damgalayacağı satırlar. TRON'da `PENDING` olanlar kurulumdan sonraki ilk turda `FAILED` olur ve her biri için bir admin uyarısı gelir; §M.5'e göre bakılır. Sayı 0 ise yapılacak bir şey yok:
     ```sql
     SELECT Network, [Type], [Status], COUNT(*) AS RowCnt, SUM(Amount) AS Total
     FROM Skinora.dbo.BlockchainTransactions
     WHERE TxHash IS NULL AND [Status] IN ('PENDING', 'FAILED') AND (
           ([Type] IN ('SELLER_PAYOUT', 'BUYER_REFUND') AND RetryCount > 0)
        OR (Network = 'TRON' AND [Type] IN ('BUYER_REFUND', 'EXCESS_REFUND', 'WRONG_TOKEN_REFUND', 'INCORRECT_AMOUNT_REFUND', 'LATE_PAYMENT_REFUND')
            AND (RetryCount > 0 OR ([Status] = 'PENDING' AND DepositRefundCountedAt IS NOT NULL))))
     GROUP BY Network, [Type], [Status];
     ```
  2. Denenip denenmediği **bilinemeyen** satırlar (migration bunları damgalamaz, gönderim açılınca gider). Onaylı ya da kapı açıkken bekleyen her satırı gezginde alıcı adres ve tutarla arayın; zincirde varsa gönderimi açmadan önce hash'i kapatma aracıyla (AD33–AD37) bağlayın:
     ```sql
     SELECT Id, TransactionId, Network, [Type], ToAddress, Amount, CreatedAt, ApprovedAt
     FROM Skinora.dbo.BlockchainTransactions
     WHERE TxHash IS NULL AND [Status] = 'PENDING' AND RetryCount = 0
       AND ([Type] = 'SELLER_PAYOUT' OR (Network = 'ETHEREUM' AND [Type] = 'BUYER_REFUND'));
     ```
- **Migration:** `20261227161046_T172t_OutboundDispatchStartedAt` — `BlockchainTransactions.DispatchStartedAt` (NULL) ve denenmiş, hash'siz ödeme/iade satırlarının doldurulması (yukarıdaki 1. sorgunun satırları; TRON'da bütün iade türleri, toplama hariç). §K.4 "Güncelleme" aralık betiğiyle, **yeni backend imajı açılmadan önce**; uygulanmadan açılırsa giden satır sorguları hata verir ve hiçbir şey gönderilmez. Dolduran ifade `EXEC` içindedir (Msg 207 tuzağı yok).
- **İmajlar:** `skinora-backend` ve `skinora-frontend` birlikte. İmza servisleri değişmez.

**T176 kurulumuna özel (⚠ PARA):**
- **Sıra (hiçbir adım atlanmaz):**
  1. `$TRIAL stop skinora-backend`.
  2. Geçiş uygulanır.
  3. **İnceleme listesi okunur (aşağıdaki iki sorgu), backend hâlâ kapalıyken.** Her `BUYER_PAYMENT` satırı için zincir gezgininde depozit adresinden **çıkan** transferlere bakılır: ödeme daha önce elle geri verilmiş mi?
     - **Verilmemişse** 4. adıma geçilir.
     - **Verilmişse ya da emin olunamıyorsa backend açılmaz.** Açılışta sistem bu ödemeyi hiç geri verilmemiş sayar: bitmiş işlemde bir kez daha iade eder, ödeme bekleyen işlemde kabul eder ve teslimi başlatır. Elle yapılan iadeyi sisteme bildiren bir **araç yok** (kapatma aracı AD33–AD37 yalnız giden satırı bağlar, gelen ödemeyi değil). İşlem kimliği, ödemenin ve elle yapılan iadenin zincir işlem numarasıyla **sahibe sorulur**, karar çıkana kadar backend kapalı kalır. Veri SQL ile elle değiştirilmez.
  4. Elle geri verilmiş ödeme yoksa yeni imajla `$TRIAL up -d --wait`.
  5. Açılıştan birkaç dakika sonra panelin "Gönderilecek ödemeler" listesine (AD40) bakılır; eski işlemlerden yalnız 3. adımın listesindekilere yeni iade açılmış olmalıdır.
- **Geçiş yalnız eski backend DURDURULMUŞKEN uygulanır.** Eski sürüm geçişten sonra bir ödeme işlerse satırın sonucu boş kalır. Kod bu hâlde kabul edilmiş ödemeyi iade etmez, ama eski sürümün o arada açtığı iadenin kaynağı bilinmez ve o işlem elle inceleme ister. Webhook'lar kaybolmaz: servisler yeniden dener.
- **Migration:** `20261228071024_T176_PaymentOutcome` — `BlockchainTransactions.PaymentOutcome` ve `RefundSourcePaymentId`; eski satırlar doldurulur, `Type` `nvarchar(40)` olur (yeni tekil indeksin parçası; onu okuyan CHECK ve indeksler düşürülüp aynen geri konur). §K.4 "Güncelleme" aralık betiğiyle. Dolduran ifade `EXEC` içindedir (Msg 207 tuzağı yok).
- **Süre:** yerel ölçüm (LocalDB, 2026-12-28): 60.008 satırda (20.000 işlem) geçişin tamamı 2,7 sn, karışık geçmişli 79.829 satırda 5,2 sn. Backend bu sürece kapalıdır; sunucuda ölçülmedi
- **İnceleme listesi, 3. adım** (salt okur). Boşsa yapılacak bir şey yok:
  ```sql
  SELECT EntityId AS TransactionId, NewValue, CreatedAt
  FROM Skinora.dbo.AuditLogs
  WHERE [Action] = 'REFUND_BLOCKED' AND NewValue LIKE '%T176_MIGRATION_REVIEW%'
  ORDER BY CreatedAt;
  ```
  Aynı satırların ayrıntısı (salt okur; panel kapalıyken de çalışır, §K.4'teki `sa_sqlcmd`'ye `-W -s "|"` eklenirse okunur çıkar). Geçişten sonra, backend açılmadan önce koşulur; açıldıktan sonra işlenen satırlar listeden düşer:
  ```sql
  SELECT t.Id AS TransactionId, t.Status AS TransactionStatus, t.IsOnHold, b.Network,
         p.Address AS DepositAddress, b.Type AS RowType, b.Amount, b.Token, b.TxHash,
         b.Status AS RowStatus, b.ConfirmedAt, b.Id AS RowId
  FROM Skinora.dbo.BlockchainTransactions b
  INNER JOIN Skinora.dbo.Transactions t ON t.Id = b.TransactionId
  LEFT JOIN Skinora.dbo.PaymentAddresses p ON p.TransactionId = b.TransactionId
  WHERE (b.Type = 'BUYER_PAYMENT' AND b.Status = 'CONFIRMED' AND b.PaymentOutcome IS NULL)
     OR (b.RefundSourcePaymentId IS NULL AND b.Type IN ('BUYER_REFUND', 'EXCESS_REFUND',
         'INCORRECT_AMOUNT_REFUND', 'LATE_PAYMENT_REFUND', 'WRONG_TOKEN_REFUND'))
  ORDER BY t.Id, b.CreatedAt;
  ```
  `BUYER_PAYMENT` satırları `unprocessedPayments`'tır, ötekiler `refundsWithoutKnownPayment`.
  - `unprocessedPayments`: dondurma yüzünden hiç işlenmemiş ödemeler. **Backend açılınca kendiliğinden işlenir** (30 sn'de bir tarama; dondurulmuş işlemde dondurma kalkınca): işlem hâlâ ödeme bekliyorsa ödeme kabul edilir, bitmişse iade edilir. Daha önce elle geri verilmiş ödemeyi sistem bilmez; 3. adım bunun içindir.
  - `refundsWithoutKnownPayment`: hangi ödemeye ait olduğu bilinemeyen iadeler. Bu işlemlerde sistem kendiliğinden yeni iade açmaz, istenirse yöneticiyi uyarır; ne kadarının geri verildiğine zincirden bakılır.
- **Geri dönüş:** eski imaja dönülecekse önce `Down` uygulanır; yeniden yükseltmede geçiş satırları baştan değerlendirir, bağlayamadığı iadeyi yine boş bırakır (ikinci iade açılmaz).
- **İmajlar:** `skinora-backend`. `rules.yml`'de yalnız para alarmının açıklaması değişti → adım 6'daki Grafana yenilemesi.
- **Yönetici alarm kodları:** `REFUND_BLOCKED:RefundSourceUnknown` (işlemde kaynağı bilinmeyen eski iade var, yeni iade açılmadı), `REFUND_BLOCKED:PaymentUndecided` (kesinleşmiş ödemeye 10 turda karar verilemedi; para depozitte; §M.5 "Karar verilemeyen ödeme"), `REFUND_WITHOUT_ACCEPTED_PAYMENT` (iade istendi ama kabul edilmiş ödeme kaydı yok; göndermeden önce paranın geldiği zincirden doğrulanır).

**T178 kurulumuna özel (⚠ PARA):** migration yok, yeni ayar yok. İmajlar: backend ve TRON servisi (yalnız log seviyesi; sırası önemsiz). Ödemesi onaylanmış ama dondurma yüzünden `ITEM_DELIVERED`'da kalmış işlemleri backend açıldıktan sonraki ilk dakikada `paid-transaction-completion` işi tamamlar; elle SQL yazılmaz. Dondurması süren işlem dondurma kalkınca tamamlanır.

**T223 kurulumuna özel (kendini yenileyen işler; ⚠ PARA):** migration yok; ayarlar `appsettings.json`'da (`JobChainKeeper`), `.env` satırı gerekmez. İmaj: backend. Grafana kuralları değişti: adım 6'daki `--force-recreate skinora-grafana-provisioning skinora-grafana` gerekir.
1. Backend açılınca, eski sürümün her yeniden başlatmada bıraktığı fazla zincirler ilk dakikada kendiliğinden biter: log'da `belongs to a replaced chain and ends here` satırları, sayıları eski yeniden başlatma sayısı kadar olabilir, sonra kesilir.
2. İki dakika sonra Prometheus'ta `time() - skinora_backend_job_chain_last_run_timestamp_seconds` üç zincirde de 60'ın altındadır; `skinora_backend_job_scheduler_stalled` 0'dır.
3. Kurulumdan önceki sürümde zincir ölmüş mü bilmek istenirse §R.2'nin sorguları **eski sürüm çalışırken** koşulur; yeniden başlatma izi siler.

**T220 kurulumuna özel (⚠ PARA):** migration yok, yeni ayar ve ortam değişkeni yok. İmajlar: `skinora-backend` ve `skinora-blockchain-sidecar`; Grafana kuralları değişti.
1. `$TRIAL build skinora-backend skinora-blockchain-sidecar`.
2. **Önce backend:** `$TRIAL up -d --wait --no-deps skinora-backend`, ardından adım 7 (nginx yeniden başlatılır). Yeni backend eski servisle çalışır: gelen transfer eskisi gibi kaydedilir, şüpheli çift satırda alarm çalar; sweep sonrası iade eski servisin ödeme ucundan imzalanır.
3. **Sonra TRON servisi:** `$TRIAL up -d --wait --no-deps skinora-blockchain-sidecar`. Ters sırada kurulursa servis açılışta geçmişi yeniden okur ve eski backend tahminle yazılmış bir transferi ikinci kez kaydeder.
4. Adım 6: `--force-recreate skinora-grafana-provisioning skinora-grafana` (`tron-incoming-transfer-held`).
5. **Kontrol:** TRON servisi açıldıktan 5 dakika sonra backend günlüğünde `Guessed event index corrected` satırı varsa eski bir tahmin düzeltilmiştir (olağan). `admin-money-alarm-raised` `kind="incoming-transfer-index-unresolved"` ile çalarsa: §M.5.
- **Kurulumdan önce `FAILED` olmuş sweep sonrası TRON iadesi** kendiliğinden gitmez; iki kişilik araçla yeniden açılır (§S.6), bu kez sıcak cüzdandan çıkar.
- **Geri dönüş ters sıradadır:** önce TRON servisi, sonra backend. Eski backend'e dönülürse bekleyen sweep sonrası iadeler yine boş depozitten denenir ve `FAILED` olur.

**SQL Server'ın temiz kapanışı — deneme sunucusuna KURULDU (2026-12-29 20:17–20:19Z):** yalnız `scripts/db/mssql-entrypoint.sh` kopyalandı; sunucunun geri kalanı `7d0cc9e5` (#425) sürümünde kaldı. Ölçülen: `sqlservr` çıkış 0, sinyalden konteynerin çıkışına 22 sn, yeniden sağlıklı olana kadar 77 sn, site ~75 sn cevap vermedi; açılışta 127 işlem ileri, 1 işlem geri sarıldı. Komutlar aşağıdadır (başka bir sunucuda bir kez gerekirse).
1. **Sonraki kurulumda, kod getirmeden önce:** sunucuda iki yerel fark var, ikisi de repodakiyle aynı içerik ve `git checkout`'u durdurur: `docker-compose.yml` (yalnız `stop_grace_period: 60s` satırı) ve `scripts/db/mssql-entrypoint.sh` (sha256 `8549233c…`). `$AS_SKINORA git -C /opt/skinora diff -- docker-compose.yml` yalnız o satırı gösteriyorsa `$AS_SKINORA git -C /opt/skinora checkout -- docker-compose.yml scripts/db/mssql-entrypoint.sh`, **hemen ardından** kod getirilir (arada veritabanı yeniden başlarsa eski giriş geri gelir). Başka fark varsa durun. `docker-compose.yml.bak-20261229` ve `/root/mssql-entrypoint.before-20261229` sonra silinir.
2. **Kod geldikten sonra, `up`'tan önce** SQL Server'ın kendisine kapanma sinyali verilir; konteyner temiz çıkar, `restart: unless-stopped` onu yeni girişle hemen geri açar:
   ```bash
   $AS_SKINORA docker exec skinora-trial-skinora-db-1 pkill -TERM -o -x sqlservr
   ```
   `docker stop`, `$TRIAL restart skinora-db` ya da `--force-recreate` **kullanmayın**: çalışan konteyner hâlâ eski girişledir, 60 sn bekleyip zorla öldürülür. Yalnız `$TRIAL up -d` ise yetmez: giriş betiğinin içeriği değişince compose konteyneri yenilemez.
3. **Doğrulama:** `$AS_SKINORA docker exec skinora-trial-skinora-db-1 cat /proc/1/comm` → `sqlservr` (eski girişte `launch_sqlservr`); konteyner `healthy`; `/api/health` 200; `systemctl show user@$(id -u skinora).service -p TimeoutStopUSec` → `1min 30s` (sunucuya 2026-12-29'da elle konuldu; yeni sunucuda `00-host-prepare.sh` koyar, §K.11).
4. Bundan sonra `$TRIAL stop/restart/up` veritabanını temiz kapatır.

**T180 kurulumuna özel (6 saatlik Ethereum mutabakatı, kota alarmı; ⚠ PARA):**
1. **`up`'tan önce `.env.trial`'a bakın** (canlıda sunucunun `.env`'i): `ETHEREUM_RECONCILIATION_INTERVAL_MS=3600000` yazıyorsa `21600000` yapın ya da satırı silin. Kalırsa mutabakat saatlik sürer, kota tahmini ona göre çıkar ve hiçbir şey hata vermez.
2. İki ortam aynı sağlayıcı hesabını kullanıyorsa `ETHEREUM_RPC_MONTHLY_CU_BUDGET`'a her ortamın payını yazın; tek ortamsa varsayılan (30.000.000) yeterlidir.
3. İmajlar: `skinora-backend` ve `skinora-ethereum-sidecar`; migration yok. Üç yeni Grafana kuralı var: Grafana yeniden başlatılır.
4. **Doğrulama:** Ethereum servisinin açılış logunda aralık ve bütçe görünür; `skinora_ethereum_reconciliation_interval_seconds` = 21600, `skinora_ethereum_rpc_monthly_compute_unit_budget` = yazdığınız pay. İlk mutabakat turu açılıştan 2 dakika sonradır; logundaki `leftOut`, geçmişi henüz okunmadığı için bırakılan adres sayısıdır. Bırakılan varsa 1 saat sonra `scope: left_out` turu yalnız onları okur ve `leftOut` 0'a iner; saatlerce inmiyorsa adresin geçmişi okunamıyordur (`skinora_ethereum_monitor_history_deposits`, `ethereum-monitor-scan-failing`). Backend'in başlangıç bloğunu verdiği adreslerde taban sıfırdır: yeniden başlatmadan önce doğan fark da görülür, eski adreste yaklaşık 1 saat gecikmeyle (08 §11.6).
5. Yayından 7 gün sonra servisin CU toplamı sağlayıcı panelindeki sayıyla karşılaştırılır (08 §11.10, Ö5).

**Açık kalanlar (⚠ — gerçek ağdan önce karar):**
- **Disk şifreli değil.** Sağlayıcı sözleşmesine göre sağlayıcı şifresiz veriye teknik olarak erişebilir. 2026-10-22 kararındaki BitLocker'ın sunucuda karşılığı yok; §O.2 (KMS/HSM) ile birlikte karar verilir. Şifreli diskin bedeli: her yeniden başlatmada kilidin elle açılması.
- **SSH anahtarı yönetici PC'sinde parolasız.** Gerçek ağdan önce parolalı yeni bir anahtarla değiştirilir.
- **Yedeğin ikinci kopyası:** yedekler artık sunucunun diskinde. §N.3 kuralı (şifreli arşiv, yalnız USB) için arşiv yönetici PC'sine çekilip USB'ye yazılmalı — yordam henüz yazılmadı.
- **Steam hız sınırları** ev IP'sinden ölçüldü; veri merkezi IP'sinden ilk ay yeniden ölçülmeli. İlk sunucu bulgusu (2026-12-18): Node `fetch`'in `accept-language: *`'ıyla envanter ve profil okumaları 429 aldı — T172q, §Q.6 "Dil başlığı".
- **KVKK:** sunucu yurt dışında (AB) — yurt dışına aktarım hukuki kontrolü gerçek ağdan önce.

### K.11 Rootless Docker'a geçiş ve geri alma (T172o, ⚠ PARA ⚠ GÜVENLİK)

> **Neden (sahip kararı 2026-12-15, kontrol merkezi Faz 2D):** root Docker servisi ve konteynerlerdeki root süreçler host'ta root'tur; bir konteyner kaçışı sunucunun tamamını verir. Rootless'ta Docker servisi ve bütün konteynerler `skinora` kullanıcısının yetkisiyle çalışır. Uygulama sunucuda yönetici tarafından, kontrol merkezi Faz 2 birleşik denemesinin içinde ve sahip onaylı VPS değişiklik listesiyle yapılır (11 T172o kriter 9); o sırada deneme yayınına başka kurulum yapılmaz.

**Betikler** (`scripts/rootless/`, hepsi root ile `sudo` altında koşar): varsayılan **önizleme** — `--apply` verilmeden hiçbir şey değişmez, salt okur ölçümler koşar ve her değişiklik adımı geri alma yoluyla birlikte "PREVIEW (not run)" diye yazılır. Her koşu `/root/skinora-rootless/<run-id>/logs/` altına kayıt yazar (klasör 700). Hiçbiri sır içeriği okumaz ya da yazdırmaz: sırlar yalnız `chown` edilir; veritabanı parolası veritabanı konteynerinin, Grafana parolası Grafana konteynerinin içinde okunur. Bütün adımlar aynı `--run-id` ile koşar (örnek `rl-20261216`).

**Durma iletisi (STOP satırı, T172p):** betik durduğunda `… STOP: <sebep>` satırı **hem kayıt dosyasında hem başlatanın çıktısında** (`systemd-run` altında birimin kaydında) bulunur. Kayıt dosyasını ayrı bir `tee` süreci yazar; `systemd-run --wait` ana süreç bitince birimin kalan süreçlerini öldürdüğü için (KillMode=control-group) 2026-12-16 provasında son satırlar ve STOP satırı iki yerde de yoktu. Şimdi: STOP satırını betik `tee`'ye bırakmadan **kendisi** dosyaya ve başlatanın çıktısına yazar (önce `tee`'nin elindeki satırlar yazılsın diye en çok 10 sn bekler, sıra korunur). Durma bir alt kabuktaysa (`$(…)`, `< <(…)`) satır `tee`'ye giden akışa önceki satırların arkasına ve bir bekleme dosyasına yazılır; ana süreç çıkarken `tee`'yi bekledikten sonra dosyada olmayan satırı kendisi yazar — sıra burada da korunur, yalnız `tee` 10 sn'den uzun takılırsa satır sona eklenir. Her çıkışta ana süreç `tee` bitene kadar (en çok 10 sn) bekler; `set -e` ile iletisiz bir çıkışta da `STOP: exit status N without a STOP message … last failed command: <komut> (line L of <dosya>, in <fonksiyon>)` satırı yazılır. Birim kaydında satır yoksa kayıt dosyasına, dosyada yoksa birim kaydına bakılır — biri eksikse bu bir hatadır, bildirilir.

| Betik | Ne yapar | Geri alma |
|---|---|---|
| `00-host-prepare.sh --user skinora` | `uidmap` + `slirp4netns` (`apt-get install --no-upgrade`, `NEEDRESTART_MODE=l` — hiçbir servisi yeniden başlatmaz); kullanıcı **açık uid/gid ile** (`groupadd --gid N` + `useradd --uid N --gid N`; `useradd`'ın sıradaki boş uid'i kullanılmaz — aşağıda "uid seçimi"; önizleme seçilecek değeri ve ölçülen kümeyi kayda yazar, `--apply` `useradd`'dan hemen önce yeniden ölçer; ölçülemeyen bir kaynak varsa önizleme uyarır, `--apply` durur) (parola kilitli, `nologin`, sudo/docker grubu/SSH anahtarı yok; kullanıcı zaten varsa aynısı denetlenir, uid/gid'i ölçülen kümeyle çakışıyorsa hiçbir şey değiştirmeden durur — "uid çakışması" — parola `passwd -S`'in 2. alanı `L` değilse, kabuk `nologin` değilse, grup ya da `authorized_keys` varsa durur; `passwd -S` okunamazsa önizleme uyarır, `--apply` durur); çakışmayan 65536'lık subuid/subgid aralığı; `user@<uid>.service` durma süresi 90 sn (`/etc/systemd/system/user@<uid>.service.d/zz-skinora-stop.conf` + `daemon-reload`; aşağıda "Durma süreleri"); `loginctl enable-linger`; AppArmor ölçümü (`kernel.apparmor_restrict_unprivileged_userns` 1 kalır, kurulu `rootlesskit` yoluna bağlanan profil bulunur ve yüklü olduğu görülür — yoksa durur); kullanıcı `daemon.json` (json-file 10m × 5, root'takiyle aynı) ve ağ ayarı; `dockerd-rootless-setuptool.sh install`. Ölçüt: `docker info` güvenlik seçeneklerinde `name=rootless`, rootlesskit `--net=slirp4netns --port-driver=builtin --disable-host-loopback` ile | `skinora` olarak `dockerd-rootless-setuptool.sh uninstall`; `loginctl disable-linger skinora`; `systemctl stop user@<uid>`; `userdel -r skinora`; `rm -r /etc/systemd/system/user@<uid>.service.d && systemctl daemon-reload`; `apt-get remove uidmap slirp4netns` (kayıt: `host-prepare-skinora.changes`) |
| `15-images.sh --user skinora` | Önce her konteynerin **çalışan** imaj kimliği (`inspect .Image`) etiketinin bugünkü kimliğiyle (`image inspect .Id`) karşılaştırılır; farklıysa durur (etiket sonradan yeniden çekilmiş/derlenmiş — taşınacak olan çalışan imaj olmazdı; konteyner etikete göre yeniden oluşturulur ya da imaj yeniden etiketlenir). Liste compose'un kendi listesiyle karşılaştırılır (`config --images`, `up -d` ile aynı dosyalar ve profiller, `--deploy-dir` altında; provada `--deploy-dir /home/skinora-prova/skinora`): compose'un istediği bir imajı hiçbir proje konteyneri kullanmıyorsa (ör. konteyneri silinmiş tek seferlik servis) ve kullanıcının Docker'ında da yoksa `--apply` taşımadan önce durur, önizleme uyarır — yoksa `30-import`'un `--pull never`'ı kesinti içinde dururdu. Sonra yığının imajları + yardımcı imaj `docker save` (root) → `docker load` (skinora), tek akış, diske dosya yazmaz; iki uçta `RootFS.Layers` eşit. **Kesinti dışında** koşar (canlı yığın çalışırken) | `skinora` olarak `docker image rm …` |
| `50-verify.sh` | Salt okur ölçüm (aşağıda); `--apply` almaz. Listeler ve sorgu sonuçları yalnız komutun stdout'undan okunur; compose'un uyarıları (ör. `.env.trial`'da eksik bir değişken — stderr) `verify/<ad>-<aşama>-<taraf>.err`'e ve kayda yazılır, servis listesine ya da sonuç satırına karışmaz; komutun çıkış kodu yine denetlenir | — |
| `20-export.sh --from root` | Yığın **durmuşken** her named volume'ü yardımcı konteynerde (ağsız, volume salt okur) `tar --numeric-owner` ile `export-root/`'a; arşiv SHA-256, sahip/mod/boyut + dosya başına SHA-256 manifesti, özet `export.tsv`; veritabanı yedek bind mount'unun yolu konteynerden okunur. Eksik ya da listede olmayan proje volume'ü, çalışan yığın, var olan arşiv, 65535 üstü uid, yardımcı konteynerdeki tar'ın her hatası (okunurken değişen dosyanın çıkış 1'i dahil) → sebebiyle durur | Gerekmez (yalnız okur). `export-root/` veritabanı verisi taşır — §K.11 "Silme" |
| `60-root-docker.sh --state off` | Root Docker'da konteyner çalışıyorsa durur; `systemctl disable --now` + `mask docker.service docker.socket` (açılışta ve `docker` çağrısıyla başlamaz). `/var/lib/docker`'a dokunmaz | `60-root-docker.sh --state on` (unmask + enable --now) |
| `40-ownership.sh --to user --user skinora` | Önce her girdinin sahip ve modu `ownership-before.txt`'ye; modlar denetlenir (sır klasörleri 700, sır dosyaları 444, `.env.trial` 600, yedek klasörü 700 — değilse durur); `/opt/skinora` → `skinora:skinora` (yedek klasörü hariç), `backups/trial/db` → konteyner 10001'in **`/etc/subuid`'den hesaplanan** host uid/gid'i. Yedek klasöründe 10001 ya da hedef uid dışında sahip → durur (yanlış uid). Sonra modların değişmediği ölçülür. Önizleme bugün root:root olmayan girdileri listeler (kayda girer, geri almada tek tek geri verilir) | `40-ownership.sh --to root` (kayıt şart — yoksa `--apply` durur): root:root, yedek klasörü 10001:10001, sonra `ownership-before.txt`'de başka sahibi olan her girdiye **o sahip** geri verilir (toptan root:root değil); taşımadan sonra oluşan girdiler root:root kalır. Sonunda **sahipleri** kayıtla karşılaştırır (fark durdurur); mod farkları yalnız bilgi olarak listelenir (taşımadan sonra `skinora`'nın umask'ıyla yapılan checkout ya da §K.10'daki bilinçli `chmod` meşrudur); sır klasörleri 700, sır dosyaları 444, `.env.trial` 600 ve yedek klasörü 700 ayrıca denetlenir ve durdurur. Son liste `ownership-after-rollback.txt` |
| `30-import.sh --to user --user skinora` | `export-root/` tam mı (`export.done`) ve her arşiv SHA-256'sıyla eşit mi; prova (`--live-copy`) arşivi gerçek kullanıcıya **asla** alınmaz; hedefte daha önce çalışmış proje konteyneri varsa durur. Volume'leri **compose oluşturur** (`up --no-start --no-build --pull never` — etiketler compose'un; hiçbir şey başlamaz); her volume boşaltılır, arşiv stdin'den rootless yardımcı konteynerde uid 0 olarak `--numeric-owner` ile açılır, yeniden arşivlenip manifest dışa aktarılanla karşılaştırılır — tek fark durdurur | `skinora` olarak `$TRIAL down -v` (root volume'leri hiç değişmedi) |
| `70-prova.sh setup\|db\|teardown` | Kuru prova (aşağıda) | `teardown` |

**Tasarım kararları ve gerekçeleri:**
- **Ağ: slirp4netns** (Docker'ın rootless varsayılanı), port sürücüsü `builtin`, `--disable-host-loopback`. Yayımlanan `127.0.0.1:8090/3011/3012` aynı adreste dinlenir (builtin sürücü yayımlama adresine uyar); konteynerden host'un `127.0.0.1` kapıları (`10.0.2.2`) kapalıdır — kontrol merkezi G3. Bedeli: yayımlanan kapıda kaynak IP konteynere `127.0.0.1`/iç adres olarak gelir; Skinora'nın gerçek IP zinciri bundan etkilenmez, çünkü dış trafik yalnız tünelden, compose ağı içinde cloudflared (`172.30.161.250`) → reverse-proxy (`set_real_ip_from 172.30.161.250`) yolundan gelir (değişmeyen compose ağı). **pasta seçilmedi:** Ubuntu 24.04'teki `passt` sürümü eski; pasta'nın örtük kapı yönlendirmesi ve host loopback davranışı bu sunucuda ölçülmedi; slirp4netns'in davranışı belgeli ve yaygın. Bedel: slirp4netns'in ağ hızı düşüktür (tahmin; deneme yayınının trafiği küçük).
- **İmajlar:** rootless servisin ayrı imaj deposu var; yeniden derleme (28 dk, §K.10) ve yeni etiket çekme riski yerine aynı imajlar taşınır.
- **Volume etiketleri:** volume'leri `docker volume create` değil compose oluşturur; aksi hâlde compose onları "dış" sayıp uyarır ya da yeniden oluşturmaya kalkar.
- **uid eşlemesi:** rootlesskit konteyner uid 0'ı `skinora`'nın kendisine, uid n'yi (1 ≤ n ≤ 65536) `subuid başlangıcı + n − 1`'e eşler. Sabit yazılmaz: `useradd` aralığı ayırır (`ubuntu:100000:65536`'dan sonra beklenen `165536` — tahmin; betik ölçer). Envanter ve beklenen host uid'leri: `Docs/TASK_REPORTS/T172o_REPORT.md`.
- **uid seçimi (T172p, ⚠ GÜVENLİK):** root Docker'daki bir konteynerin süreci host'ta **konteynerdeki uid'iyle** çalışır. 2026-12-16 provasında `useradd` `skinora-prova`'ya sıradaki boş uid'i (1001) verdi; root Docker'daki frontend konteynerinin süreci (`Config.User=nextjs`) de host'ta 1001'di ve teardown'un uid'e göre öldürmesi canlı frontend'i düşürdü (≈ 8 sn, `unless-stopped` geri getirdi). Aynı `useradd` `skinora`'ya da 1001 verirdi (aynı Ubuntu 24.04.5 kullanıcı araçlarıyla kapta ölçüldü). Bu yüzden `00-host-prepare.sh` uid/gid'i **ölçerek** seçer. Ölçülen küme: host'taki her sürecin gerçek/etkin/saklı/dosya sistemi uid ve gid'leri (root Docker konteynerlerinin süreçleri dahil); root Docker'daki **her** konteynerin (durmuş olanlar dahil) `Config.User`'ı — sayısal değilse aynı imajdan aynı `Config.User` ile **çalışan** bir konteynerin sürecinden çözülür (konteyner başlatılmaz, oluşturulmaz), çözülemezse `--apply` durur; her `passwd`/`group` girdisi; bütün subuid/subgid aralıkları. **Kural:** bunların hiçbirinin kullanmadığı **42000 ve üstündeki en küçük** değer, uid ve gid aynı. **Taban 42000'in gerekçesi:** Ubuntu'nun olağan kullanıcı aralığında (`login.defs` UID_MIN 1000 – UID_MAX 60000; üstü systemd'nin ayrılmış aralıkları ve `nobody` 65534) ve konteyner imajlarının kullanıcılarını koyduğu yerlerden uzak — 0–1099 (`useradd`'ın kendi bandı; node/nextjs 1000/1001, alpine/nginx 100/101, grafana 472, redis 999), 10000–10099 (mssql/loki 10001), 50000 (airflow), 65532/65534 (distroless, nobody) — sonradan çekilen bir imajın bu uid'i getirmesi olası değil (tahmin; ölçüm her koşuda yine yapılır). Seçim kaydı: `/root/skinora-rootless/<run-id>/ids-in-use-<kullanıcı>.txt` (her satır "id kaynak") ve `subid-ranges-<kullanıcı>.txt`; kayıtta "ids in use", kaynak sayıları, her konteynerin `Config.User`'ı ve seçilen değer. **Bilinen sınır:** seçimden sonra oluşturulan bir root Docker konteyneri aynı uid'i getirebilir — bunu ölçüm önleyemez; provada teardown'un ön denetimi (aşağıda) yakalar. Taşımadan sonra root Docker maskeli olduğu için var olan `skinora` ile `00-host-prepare.sh --apply` yeniden koşulursa root Docker okunamaz ve betik durur (önizleme uyarır); taşımadan sonra bu betiğe gerek yoktur.
- **uid çakışması — çıkış yolu:** `00-host-prepare.sh` var olan kullanıcıda ya da `70-prova.sh teardown` ön denetiminde "uid collision" ile durduysa **hiçbir şey değişmemiştir**; çakışan süreç başka bir şeye aittir (ör. canlı yığının bir konteyneri) ve **ona dokunulmaz** (uid'e göre `kill`/`pkill` yok). Kullanıcı henüz yük taşımıyorsa (prova kullanıcısı ya da taşımadan önceki `skinora`): yalnız **onun birimleri** durdurulur — `systemctl stop user@<uid>.service user-<uid>.slice` (ardından `systemctl show -p ActiveState --value user-<uid>.slice` → `inactive`), `loginctl disable-linger <kullanıcı>`, `userdel -r <kullanıcı>`, prova ise `rm -r /run/systemd/system.control/user-<uid>.slice.d && systemctl daemon-reload` ve koşunun arşivleri (`70-prova.sh teardown`'ın yaptığı, ön denetimsiz); sonra `00-host-prepare.sh` yeniden koşar ve boş bir uid seçer. Bu elle yol sahip onaylı VPS değişiklik listesine yazılmadan uygulanmaz. Kullanıcı yığını taşıyorsa uid değişikliği (`usermod --uid/--gid` + `chown`) ayrı, onaylı bir değişikliktir; betik yapmaz.
- **Root'un `skinora` olarak çalışması:** `runuser -u skinora -- env HOME=… XDG_RUNTIME_DIR=/run/user/<uid> DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/<uid>/bus DOCKER_HOST=unix:///run/user/<uid>/docker.sock …` (`lib.sh as_user`). `machinectl shell` kullanılmaz (sunucuda `systemd-container` kurulu olduğu ölçülmedi; gerekmez).
- **AppArmor:** Ubuntu 24.04'te `apparmor_restrict_unprivileged_userns=1` iken rootlesskit kullanıcı ad alanını ancak kendisine bağlanan bir profille açabilir. Betik profili ad biçimiyle (`profile <ad> <yol>`) ya da yol biçimiyle (`"<yol>" flags=…` — Docker belgesindeki biçim) arar; yol `command -v rootlesskit` ile ölçülür. Profil yoksa ya da yüklü değilse **durur**; profil yazmak ayrı, onaylı bir değişikliktir. Joker (`/{,usr/}bin/…`) biçimli bir profil tanınmaz — betik durur, profil elle okunur.
- **Root Docker:** taşımadan sonra kapalı **ve maskeli**; `/var/lib/docker` en az 7 gün silinmez.
- **Durma süreleri (2026-12-29):** sunucu kapanırken SQL Server'ın süresini üç ayar birlikte belirler; en küçüğü geçerlidir.
  - `user@<uid>.service`: Ubuntu 24.04'ün `timeout.conf`'u **5 sn** verir; 2026-12-16'daki yeniden başlatmada `sqlservr` bu yüzden SIGKILL aldı (açılışta kurtarma, CHECKDB 0 hata). `00-host-prepare.sh` 90 sn yapar.
  - `skinora-db`'nin `stop_grace_period`'u: 60 sn (Docker'ın varsayılanı 10). 90 sn'nin altında kalmalı; `rootless.test.mjs` denetler.
  - Giriş betiği: `sqlservr` konteynerin 1 numaralı süreci olmalı. İmajın `launch_sqlservr.sh`'ı araya sinyali iletmeyen bir bash koyuyordu; `docker stop` 60 sn bekleyip öldürüyordu (sunucuda ölçüldü, çıkış 137). `init: true` çözmez: tini sinyali yine o bash'e verir.
  - **Ölçüm (CI, gerçek imaj `sha256:aa8b3d8c…`, bir oturum yazarken):** `docker stop` ve bütün süreçlere birden sinyal (sunucu kapanışının yolu) — ikisi de çıkış 0, 0,3 sn. Sunucudaki 1,4 GB'lık veritabanında süre ölçülmedi. Test: `scripts/db/mssql-graceful-stop.test.mjs`.

**Beklenen kesinti (tahmin — prova süreleri düzeltir):** yığını durdurma ~2 dk + veritabanı ölçümü (CHECKDB, 1,4 GB) ~2–4 dk + dışa aktarma (~1,9 GB) ~3–5 dk + sahiplik ~1 dk + içe aktarma ve karşılaştırma ~5–8 dk + yığını açma ~2–3 dk (imajlar hazır) + ölçüm ~3 dk = **~15–25 dk**. Dış izleme (§P, Healthchecks) bu sürede alarm verir: kesintiden önce bekletilir ya da beklenen alarm olarak sahibe önceden bildirilir.

**Kuru prova (gerçek taşımadan önce; canlı yığın durdurulmaz — kriter 5):**
1. `00-host-prepare.sh --user skinora-prova --memory-max <değer> --run-id P --apply` — prova kullanıcısının bütün süreçleri `user-<uid>.slice`'ta, `MemoryMax` canlı yığını korur (2026-12-15 ölçümü: 11 GiB, 8,7 GiB kullanılabilir; öneri **4G**, tahmin). Hemen ardından kontrol merkezinin Tailscale çıkış kuralı yeni kullanıcı için yüklenir ve ölçülür (aşağıda "Gerçek taşıma → Kesintiden önce"deki adım, kullanıcı `skinora-prova`): `systemctl reload controlcenter-skinora-egress`; `iptables -w -S OUTPUT | grep -- "controlcenter-skinora-egress_skinora-prova_$(id -u skinora-prova)"` ve aynısı `ip6tables` ile — her biri tam bir satır vermeli; vermezse prova burada durur.
2. `70-prova.sh setup --run-id P --apply` — `/home/skinora-prova/skinora`: kurulu commit'in `git archive`'ı (`.git` ve sır yok), compose'un andığı her sır için **boş** dosya (444; hiçbir para anahtarı provaya gelmez) + yeni rastgele `sa` parolası (yazdırılmaz), yalnız `SKINORA_TRIAL_STACK=1` içeren `.env.trial`, en yeni tam yedek ve ondan sonraki log yedeklerinin kopyası.
3. `40-ownership.sh --to user --user skinora-prova --deploy-dir /home/skinora-prova/skinora --run-id P --apply`
4. `15-images.sh --user skinora-prova --deploy-dir /home/skinora-prova/skinora --run-id P --apply` (compose'un imaj listesi provanın kendi kopyasından okunur)
5. `20-export.sh --from root --live-copy --run-id P --apply` — canlı yığın çalışırken kopya (tutarlı yedek değil; işaretlenir, gerçek kullanıcıya alınamaz). Süre = kesinti tahmininin dışa aktarma kalemi. Okunurken değişen dosyada (canlı SQL Server, Prometheus WAL, Loki) GNU tar uyarı yazar ve çıkış 1 verir: `--live-copy`'de bu, iletilerin hepsi "file changed / File removed … as we read it" ise **uyarıdır** — değişen dosyalar kayda ve `export-root/<anahtar>.tar.changed`'e, sayı `export.done`'a (`live_changed_files`) yazılır, dışa aktarma sürer (arşiv dosyaları okunduğu hâliyle taşır, SHA-256'sı ve manifesti alınır, adım 6 onunla karşılaştırır; kopyanın tutarlılığı zaten iddia edilmiyor). Başka bir tar iletisi ya da çıkış kodu durdurur; gerçek taşımada (`--live-copy` yok, yığın durmuş) çıkış 1 de durdurur.
6. `30-import.sh --to user --user skinora-prova --deploy-dir /home/skinora-prova/skinora --run-id P --apply` — süre ve manifest karşılaştırması = içe aktarma kalemi.
7. `70-prova.sh db --run-id P --apply` — kopyalanan veritabanı volume'ü boşaltılır, **yalnız `skinora-db`** başlar (konteyner bellek sınırı `--db-memory`, varsayılan 2560m — SQL Server dilimin sınırını görmez), yedek zinciri `db-backup.sh restore Skinora_restored` ile geri yüklenir (§N.6 yolu); `50-verify.sh` CHECKDB'yi ve para tablolarını, canlı veritabanının **aynı ana kadar** sayımıyla karşılaştırır (`--as-of` = geri yükleme noktası; canlıda CHECKDB koşmaz; oluşturma zamanı `CreatedAt`, yoksa `ProcessedAt`). Canlı sayım geri yükleme noktasından sonra alındığı için `OutboxMessages` ve `ProcessedNonces`'ta fark çıkarsa önce o arada saklama süresi temizliğinin (`OutboxRetentionCleanupJob`, `ProcessedNonceCleanupJob`) koşup koşmadığına bakılır (gerçek taşımada iki ölçüm de durmuş veritabanında alınır, bu fark orada olmaz). Sonra prova konteynerinden dış ad çözümü ve host `127.0.0.1:8090`'ın kapalı olduğu ölçülür (`prova-network.txt`). Para servisleri, tünel, heartbeat ve bildirim kanalları hiç başlamaz; para defteri volume'leri (`ethereum-tx-journal`, `tron-deposit-refunds`) içe aktarma manifestiyle ölçülür.
8. `70-prova.sh teardown --run-id P --apply` — önce bu koşunun **prova** koşusu olduğu denetlenir: `export-root/export.done`'da `live_copy=1` (ya da bitmiş dışa aktarma yoksa koşu klasöründe `prova-setup.txt`); değilse hiçbir şey yapmadan durur (yanlış `--run-id` ile gerçek taşımanın geri alma şartı olan `export-root/` silinmez). **Ön denetim (T172p; önizlemede de koşar):** prova kullanıcısının uid/gid'iyle ya da subuid/subgid aralığındaki bir id ile çalışan ve `user-<uid>.slice` **dışında** olan bir süreç varsa (ör. aynı uid'li bir root Docker konteyneri) teardown hiçbir şeyi değiştirmeden "uid collision" iletisiyle durur (süreç listesi kayıtta; çıkış yolu yukarıda "uid çakışması"); süreçler okunamazsa da durur. Sonra `down -v`, servis kaldırılır, linger kapanır; prova kullanıcısının süreçleri **uid'e göre değil, birimleriyle** durdurulur: `systemctl stop user@<uid>.service user-<uid>.slice` (systemd yöneticisi, rootless `dockerd` ve bütün konteynerleri bu dilimdedir; dilimin dışındaki hiçbir sürece dokunulmaz), iki birimin de `inactive` olduğu ölçülür (değilse `userdel` koşmadan durur); `userdel -r`, `MemoryMax` eki silinir, bu koşunun arşivleri (canlı veri) silinir; kullanıcının, id'lerinin, ev klasörünün, süreçlerinin (uid/gid ve aralıklar, dilimden bağımsız) ve dosyalarının kalmadığı ölçülür. `scripts/rootless/` altında uid ya da kullanıcı adıyla süreç seçip sinyal gönderen komut yoktur (test taraması). Kayıtlar ve ölçümler kalır. Süreler rapora (kesinti tahmini). Kullanıcı silindiği için ardından `systemctl reload controlcenter-skinora-egress` (kaynak: ControlCenter reposu, kullanıcı silinince de reload); `iptables -w -S OUTPUT` ve `ip6tables -w -S OUTPUT`'ta `controlcenter-skinora-egress_skinora-prova_` artık yok, `skinora`'nınki duruyor.

**Gerçek taşıma (sıra):**
- *Kesintiden önce:* §K.10 E2E sorusu; `00-host-prepare.sh --user skinora --run-id R --apply`; **kontrol merkezinin Tailscale çıkış kuralı yeni kullanıcı için yüklenir:** `systemctl reload controlcenter-skinora-egress` (restart değil — restart kuralları silip yeniden ekler, arada kuralsız bir an kalır) ve varlığı ölçülür: `iptables -w -S OUTPUT | grep -- "controlcenter-skinora-egress_skinora_$(id -u skinora)"` ve `ip6tables -w -S OUTPUT | grep -- "controlcenter-skinora-egress_skinora_$(id -u skinora)"` — her biri tam bir satır (`-j REJECT`) vermeli ve `iptables -w -S OUTPUT | head -3`'te kuralın üstünde yalnız aynı etiketli kurallar olmalı. Satır yoksa kesintiye **başlanmaz**: adım 7'nin Tailscale satırı (`net.tailscale-panel`, yalnız `000` geçer) bu kurala dayanır ve kesinti içinde FAIL olurdu. Kaynak: ControlCenter reposu, `deploy/linux/controlcenter-skinora-egress` ve `.service` — birim açılışta kuralları kullanıcı yöneticilerinden önce kurar, kullanıcı sonradan oluşunca ya da silinince reload ister; kural yalnız kullanıcının kendi uid'ini kapsar (birim kontrol merkezinin kurulumuyla gelir, bu bölüm yalnız reload eder ve ölçer). Sonra `15-images.sh --user skinora --run-id R --apply`; `50-verify.sh --side root --stage before --run-id R` (yığın açıkken: sağlık, alarm listesi, gerçek IP zinciri, kapılar).
- *Kesinti:*
  1. `$TRIAL --profile ethereum --profile tunnel stop -t 120` (root Docker, §K.10 eski `TRIAL`; profiller verilmezse tünel ve Ethereum servisi açık kalır — `20-export.sh` o zaman durur), sonra `$TRIAL start skinora-db` ve sağlıklı olunca `50-verify.sh --side root --stage before --db-only --run-id R` (CHECKDB + para tabloları, hiçbir şey yazmıyorken), `$TRIAL stop -t 120 skinora-db`.
  2. `20-export.sh --from root --run-id R --apply`
  3. `60-root-docker.sh --state off --run-id R --apply`
  4. `40-ownership.sh --to user --user skinora --run-id R --apply`
  5. `30-import.sh --to user --user skinora --run-id R --apply`
  6. Yeni `TRIAL` (§K.10 başı) ile `$TRIAL --profile ethereum --profile tunnel up -d --wait skinora-db`; `50-verify.sh --side user --user skinora --stage after --db-only --run-id R` → `db.money.equal PASS` olmadan devam edilmez.
  7. `$TRIAL --profile ethereum --profile tunnel up -d --wait`; `50-verify.sh --side user --user skinora --stage after --network --tailscale-ip <VPS Tailscale adresi> --run-id R` — her satır PASS (compose'un `config --services` listesindeki — `up -d` ile aynı dosyalar ve profiller — her servisin konteyneri var ve sağlıklı, yeni alarm yok, yayımlanan üç kapının üçü de (8090, 3011, 3012) `127.0.0.1`'de ve başka adreste değil — eksik olan adıyla yazılır, hiçbir Skinora süreci host'ta uid 0 değil, root Docker kapalı ve etkin değil, dış ad çözülür, host loopback ve köprü geçidi kapalı, Tailscale adresine **hiç bağlanılamaz** — yalnız `000` geçer, 401/403/5xx dahil her HTTP cevabı FAIL; boş, okunamayan ya da beklenmedik biçimli bir ölçüm PASS değil UNMEASURED/FAIL'dir). Kontrol merkezinin G3 tanımı reddedilen isteği (ör. 403) de geçer sayar; Skinora'nın ölçütü bilerek daha sıkıdır: kontrol merkezi `skinora` kullanıcısının Tailscale aralığına çıkışını host kuralıyla reddettiği için beklenen sonuç zaten `000`'dır ve bir HTTP cevabı o kuralın çalışmadığını gösterir. **Para tabloları bu adımda karşılaştırılmaz:** para eşitliği adım 6'daki `--db-only` çiftinin işidir. Yığın açıkken alınan ölçüm yalnız kayda yazılır (`db.money.snapshot … snapshot only`, dosya `verify/money-after-stack-<saat>.tsv`; `money-before.tsv`'ye göre fark kayıtta `INFO (not a check)` satırıyla görünür). **Beklenen fark:** backend açılırken `RestartRecoveryService` kesinti eşiği (varsayılan 60 sn) aşıldığı için `AuditLogs`'a bir `TIMEOUT_AUTO_EXTENDED` satırı yazar ve etkin işlemlerin (CREATED, ACCEPTED, SELLER_CONFIRMED, PAYMENT_RECEIVED) son tarihlerini kesinti kadar uzatır (`Transactions` en yeni `UpdatedAt` değişir); yığın açıkken başka işler de yazabilir. Bu fark FAIL değildir; adım 6'nın `db.money.equal PASS`'ı yoksa zaten devam edilmemiştir.
- *Kesintiden sonra:* aşağıdaki prova ölçütleri; açılışta kendiliğinden başlama denemesi: `systemctl restart user@<uid>.service` (yığın ~2 dk iner) → linger ile servis ve `restart: unless-stopped` konteynerler geri gelir, `50-verify.sh … --stage after` yeniden PASS. **VPS yeniden başlatma denemesi yapılmaz** (G10, Faz 2'de yasak) — açık nokta: ilk izinli yeniden başlatmada aynı ölçüm.

**Geri alma (2f):** rootless'ta yeni para kaydı oluşmuş olabilir; eski root volume'lerine **körlemesine dönülmez**, rootless'taki güncel veri geri taşınır:
1. Steam taklidi açıksa önce §K.9 ile kapatılır. `skinora-trial_skinora-steam-fake-state` volume'ü taşıma listesinde yok; `20-export.sh` onu görünce durur (taklidin durumu geri alma yolunda taşınmaz — açık nokta; volume ancak taklit kapalıyken ve sahip onayıyla silinir). **Rootless yığın durdurulmadan önce, yığın açıkken** alarm listesinin "önce" ölçümü: `50-verify.sh --side user --user skinora --stage before --phase rollback --run-id R` → `verify-rollback/alerts-before.txt`. Aranan satır `stack.alerts.read PASS`'tır; geri almanın sebebi olan FAIL satırları burada beklenir ve durdurmaz (o sırada çalan alarmlar listeye girer, adım 6'da "yeni" sayılmaz). Grafana okunamazsa ya da rootless yığın hiç açılamıyorsa liste yazılmaz ve adım 6'nın alarm satırı `UNMEASURED` olur: o zaman alarmlar iki uçta elle okunur (§P.4, Grafana Alerting → Firing; buradaki liste not edilir) ve adım 6'da yalnız bu satır PASS dışı kalabilir. Sonra `$TRIAL --profile ethereum --profile tunnel stop -t 120` (rootless), `$TRIAL start skinora-db` → `50-verify.sh --side user --user skinora --stage before --db-only --phase rollback --run-id R` → `$TRIAL stop -t 120 skinora-db`.
2. `20-export.sh --from user --user skinora --run-id R --apply` (`export-user/`).
3. `40-ownership.sh --to root --user skinora --run-id R --apply` — taşımadaki `ownership-before.txt`'yi okur (önizleme geri verilecek root dışı sahipleri listeler); kayıt yoksa durur (taşımada adım 4 hiç koşmadıysa sahiplik değişmemiştir, bu adım atlanır).
4. `60-root-docker.sh --state on --run-id R --apply`
5. `30-import.sh --to root --user skinora --run-id R --apply` — önce taşımadan önceki `export-root/` da sağlam mı bakılır (geri dönüşün geri dönüşü için); root volume'leri **güncel** veriyle üzerine yazılır.
6. Eski `TRIAL` ile `up -d --wait skinora-db` → `50-verify.sh --side root --stage after --db-only --phase rollback --run-id R` (`db.money.equal PASS` olmadan devam edilmez), sonra yığın; `50-verify.sh --side root --stage after --phase rollback --run-id R` — her satır PASS (alarm satırı adım 1'in yığın açıkken aldığı listeyle karşılaştırılır; liste yoksa `UNMEASURED` — adım 1'deki elle okuma yolu); para tabloları burada da **karşılaştırılmaz**, yalnız kayda yazılır (gerçek taşıma adım 7'deki beklenen fark: `AuditLogs` `TIMEOUT_AUTO_EXTENDED`, etkin işlemlerin `UpdatedAt`'i).
7. `skinora`'nın rootless servisi: `$AS_SKINORA systemctl --user disable --now docker` (kullanıcı ve veri, sebep anlaşılana kadar kalır).

**Silme (ayrı, onaylı adım):** taşımadan en az 7 gün sonra ve sahip onayıyla: root Docker'ın verisi (`/var/lib/docker`, önce `du -sh` ölçülür) ve `/root/skinora-rootless/R/export-*` arşivleri (veritabanı ve para defteri verisi taşır). Kayıtlar ve ölçüm dosyaları kalır.

**Taşımadan sonra Skinora prova ölçütleri (kriter 6 — T172 prova planından seçim, gerekçe raporda):** sağlık ve açılış (S0.6–S0.12: volume'ler, sağlık, kenar, açılış kayıtları, migration, tünel, Grafana kuralları), heartbeat ve mutabakat işi (S0.14, S0.16, S0.18), HTTPS ve gerçek IP (S1.1, S1.6 — `UserLoginLogs` IP'si `172.30.161.x` değil), Steam taklidi açık + tohum (EK-4, §K.9), Nile'da küçük depozit görülür (S5.1–S5.4), Sepolia'da küçük depozit görülür (S8.1–S8.4), ardından admin iptali → `BUYER_REFUND` onaylanır ve onaylanmış görünür (imza servisleri anahtarlarını okuyor ve defter volume'leri yeni uid eşlemesinde yazılabilir), sonraki 03:00 mutabakatı temiz (S17.4), çalan para alarmı yok (S17.7).

**Kontrol merkezi G10 için beklenen farklar (deneme planı önceden yazar):** bütün Skinora konteynerleri yeniden oluşur (yeni `StartedAt`), `docker ps` `DOCKER_HOST` ile okunur; konteyner süreçleri host'ta `skinora` ve onun subuid aralığındaki uid'lerle görünür; volume'ler `~skinora/.local/share/docker` altında; `/opt/skinora` sahipliği değişir; Docker'ın root `iptables` zincirleri root servis durunca kalır ya da silinir (ölçülecek); rootless ağın kuralları kendi ağ ad alanındadır. `/etc/resolv.conf` ve `resolvectl status` değişmez.

---

## L. İmza sırları — Docker secret ve çevrimdışı yedek (T163)

> **Bağlam (proje sahibi kararı, 2026-09-17; DEFERRED_BACKLOG `SigningSecretsInPlainEnv`).** İki ağın tohumları ve cüzdan anahtarları **düz ortam değişkeni değil, Docker secret dosyasıdır** ve **çevrimdışı, şifreli** yedeklenir. Sunucunun (bugün: deneme yayını PC'si) diski kaybolursa depozitlerde bekleyen para da, iadeler de, sıcak cüzdan da **yalnız bu yedekten** geri alınır — başka kopya yoktur. Bu bölüm prosedürü **öneriyle** yazar; işaretli noktalar (⚠) proje sahibinin seçimidir.

### L.1 Hangi sırlar, nerede, kaybolursa ne olur

| Dosya (`secrets/` · deneme yayını `secrets/trial/`) | Servis | Kaybolursa |
|---|---|---|
| `tron_hd_mnemonic.txt` | yalnız TRON servisi | Bütün TRON depozit adreslerinin anahtarı: sweep edilmemiş ödemeler ve iadeler **erişilemez** |
| `tron_hot_wallet_private_key.txt` | yalnız TRON servisi | TRON sıcak cüzdanındaki bakiye (komisyon, payout bakiyesi) erişilemez |
| `ethereum_hd_mnemonic.txt` | yalnız Ethereum servisi | Ethereum depozitleri (aynı sonuç) |
| `ethereum_hot_wallet_private_key.txt` | yalnız Ethereum servisi | Ethereum sıcak cüzdanı |
| `ethereum_fuel_wallet_private_key.txt` | yalnız Ethereum servisi | Yakıt cüzdanındaki ETH |

- **Env yolu kapalı (T163).** TRON servisi `NODE_ENV` tam olarak `development`/`test` değilken `HD_WALLET_MNEMONIC` ya da `HOT_WALLET_PRIVATE_KEY` değişkeni doluysa **açılmaz** (`SIGNING_SECRET_IN_ENV`); compose bu iki değişkeni hiç geçmez. Ethereum servisi zaten yalnız dosyadan okur (T150, T158 (c)). Kontrol: `docker inspect <container> --format '{{range .Config.Env}}{{println .}}{{end}}' | grep -ciE 'MNEMONIC|PRIVATE_KEY'` → **0**.
- **Açılış kuralları.** Sıcak anahtar `HOT_WALLET_ADDRESS`'i kontrol etmiyorsa TRON servisi açılmaz (`HOT_WALLET_ADDRESS_MISMATCH` — yanlış yedekten geri yükleme ilk payout'ta değil açılışta yakalanır); 64 hex değilse `INVALID_SIGNING_KEY`. Okunamayan secret (çoğunlukla Docker'ın eksik dosya yerine açtığı **dizin**, bkz. [`secrets/README.md`](../secrets/README.md)) iki serviste de açılışı durdurur: TRON `SIGNING_SECRET_UNREADABLE`, Ethereum `SECRET_UNREADABLE`.
- **Hiçbir yere değer yazılmaz.** Açılış satırları yalnız **kaynağı** ve **açık adresleri** yazar: TRON `Signing secrets: loaded` (`hdMnemonicSource`, `hotWalletKeySource`, `hotWalletAddressFromKey`) + `HD wallet initialized` (`depositIndex0`); Ethereum `Ethereum service configured` (`depositIndex0`, `hotWalletAddress`, `fuelWalletAddress`). Bunlar yedeğin özetiyle karşılaştırılan değerlerdir (§L.6).
- **Kapsam dışı.** Soğuk cüzdanların ve kilit hesabının anahtarları bu makineye hiç girmez; onların yedeği kendi donanım cüzdanı/tohumudur (T171). Cloudflare tünel token'ı panelden yeniden alınır. JWT, webhook ve iç anahtarlar yeniden üretilebilir (kayıpları para kaybı değildir); T171a'dan beri onlar da Docker secret dosyasıdır ama bu yedeğe **girmez** — kaybolurlarsa §L.9'a göre yeniden üretilir. Veritabanı yedeği T164.

### L.2 Araç: GnuPG (öneriyle kaydedildi — ⚠ GÜVENLİK)

Betik: [`scripts/wallet-backup/wallet-backup.sh`](../scripts/wallet-backup/wallet-backup.sh) (+ adres kontrolü `wallet-manifest.mjs`). Şifreleme **GnuPG simetrik**: AES-256, parola türetme S2K SHA-512 en yüksek yineleme sayısıyla (65.011.712), bütünlük korumalı (MDC — bir baytı değiştirilmiş arşiv açılmaz, testle). Arşiv içinde `MANIFEST.json`: her dosyanın SHA-256'sı ve dosyalardan türetilen **açık adresler** (tohum başına 5 depozit adresi, sıcak ve yakıt cüzdanı).

| Seçenek | Artı | Eksi |
|---|---|---|
| **GnuPG (öneri)** | Git for Windows'la **gelir** (bu PC'de 2.2.41, kurulum yok), Linux'ta hazır; açık standart (OpenPGP) — yıllar sonra herhangi bir makinede açılır (Windows'ta Gpg4win/Kleopatra arayüzüyle de); bütünlük denetimi; betikle uçtan uca test edildi | Komut satırı |
| 7-Zip AES-256 | Windows'ta sağ tık ile kolay; "dosya adlarını şifrele" seçeneği | Bu PC'de **kurulu değil**; bütünlük yalnız CRC; betik bu yolu desteklemiyor (elle) |
| `age` | Modern, sade | Kurulum gerekir (`winget install FiloSottile.age`); betik desteklemiyor |

Gerekenler: Git Bash (`bash`, `tar`, `gpg`, `shred`), `node` ve bir kez `npm ci` (sidecar-ethereum — adres kontrolü servislerin kendi `ethers` sürümüyle yapılır). **Ağ gerekmez.** Betik parolayı ekrana yazmadan iki kez sorar, gpg'ye argüman değil dosya tanımlayıcısıyla verir; gpg geçici bir `GNUPGHOME` ile çalışır (kendi anahtarlığınıza hiçbir şey yazılmaz, parola önbelleğe alınmaz); açık metin yalnız geçici özel bir dizinde (`$TMPDIR/skinora-wallet-backup.*`) durur ve çıkışta `shred` ile silinir — iş Ctrl+C (INT), pencereyi kapatma (HUP) ya da `kill` (TERM) ile kesildiğinde de (testle). Yakalanamayan kesintide (`kill -9`, elektrik kesilmesi) dizin kalır: §L.8. `--passphrase-file` yalnız prova ve testler içindir.

### L.3 Parola (⚠ GÜVENLİK — saklama yeri sahibin kararı)

- **Güç (öneri):** 6 rastgele kelime (diceware) ya da ≥ 20 rastgele karakter. Betik **16 karakterin altını reddeder.**
- **testnet ve mainnet için ayrı parola** (öneri).
- **Parola şifreli arşivle aynı yerde durmaz.** Nerede durduğu sahibin kararıdır; öneri: (a) parola yöneticisi + (b) kapalı zarfta kağıt, USB'lerden **ayrı** bir yerde. Parola kaybolursa arşiv açılamaz — kağıt tohum (§L.5) tek kurtuluştur.

### L.4 Yedek alma — kim, ne zaman

- **Kim (öneri):** proje sahibi, tek başına; ekran paylaşımı / uzak masaüstü kapalıyken.
- **Ne zaman (öneri):** (1) cüzdan **üretildiği gün, para girmeden önce** — mainnet için T171 kurulum günü; (2) bir sır **değiştiğinde** (sıcak/yakıt cüzdanı döndürme); (3) **6 ayda bir geri yükleme provası** (§L.6: yedeği açıp adresleri karşılaştırmak). Tohum değişmedikçe yeni yedek gerekmez: türetme deterministiktir, yeni depozit indeksleri aynı tohumdan aynı adresi verir.

```bash
# Deneme yayını (testnet) — USB E: sürücüsünde
bash scripts/wallet-backup/wallet-backup.sh backup secrets/trial /e/skinora-backup --label testnet
#   1) parola iki kez, 2) arşiv yazılır, 3) parola BİR KEZ DAHA istenir ve arşiv
#   geri açılıp manifestle + kaynak dizinle karşılaştırılır (parolanın bilindiği kanıtlanır).
#   Çıktı: arşiv yolu, arşivin SHA-256'sı, dahil edilen/eksik dosyalar, adresler.

# İkinci kopya — ikinci USB'ye kopyala ve her kopyayı doğrula
cp /e/skinora-backup/skinora-wallets-testnet-*.tar.gpg* /f/skinora-backup/
(cd /f/skinora-backup && sha256sum -c skinora-wallets-testnet-*.tar.gpg.sha256)
bash scripts/wallet-backup/wallet-backup.sh verify /f/skinora-backup/skinora-wallets-testnet-<zaman>.tar.gpg
```

Çıktıdaki **adresleri** `.env`'deki `HOT_WALLET_ADDRESS` / `ETHEREUM_HOT_WALLET_ADDRESS` ve admin panelindeki depozit adresleriyle karşılaştırın; USB etiketine label, tarih ve sıcak cüzdan adreslerini yazın (**parolayı değil**).

### L.5 Yedek ortamı ve saklama (öneri — ⚠ PARA, sahip seçer)

- **Şifreli arşiv:** iki USB bellek (farklı marka), **iki ayrı yerde** (ör. ev + ikinci adres / banka kiralık kasası). Mainnet arşivi buluta konmaz (öneri); testnet arşivi için kısıt yok.
- **Kağıt (yalnız iki tohum):** TRON ve Ethereum tohum kelimeleri elle, kalıcı mürekkeple, numaralı; başlık "Skinora mainnet — TRON — m/44'/195'/0'/0, BIP-39 parolası yok" / "… Ethereum — m/44'/60'/0'/0". **Fotoğraf, tarama, yazıcı, bulut notu yok.** Kağıt tohum şifresizdir — arşivden daha hassastır; iki kopya, mühürlü zarflarda.
- **Paylaştırma şeması:** öneri **yok** — iki tam kopya iki ayrı güvenli yerde. Shamir/SLIP-39 (ör. 2-of-3) tek kişilik işletmede payların kaybolma riskini çalınma riskinden fazla artırır; ama bu geri dönüşü zor bir karardır, **sahibin seçimidir**.
- **Sıcak/yakıt anahtarları (64 hex) kağıda yazılmaz** (öneri): elle kopyalama hatası riski yüksek, kayıpları sıcak cüzdan limitiyle sınırlı, ve USB arşivlerinde vardır. Sahibin seçimi.
- **testnet / mainnet ayrımı:** ayrı `--label` (arşiv adında ve manifestte; `restore` etiketi tutmayan arşivi **reddeder**), ayrı parola, ayrı USB/zarf. Testnet sırları geliştirme PC'sinde durabilir; **mainnet sırları bu PC'ye girmez** ([`secrets/README.md`](../secrets/README.md)) — mainnet yedeği T171'de, cüzdanların üretildiği makinede alınır.

### L.6 Geri yükleme

```bash
TRIAL="docker compose -p skinora-trial --env-file .env.trial -f docker-compose.yml -f docker-compose.trial.yml --profile ethereum"
# 1) İki servisi durdur
$TRIAL stop skinora-blockchain-sidecar skinora-ethereum-sidecar
# 2) Geri yükle — dolu ve FARKLI bir dosyanın üstüne yazmaz (--force yalnız onu yedekledikten sonra);
#    Docker'ın eksik dosya yerine bıraktığı boş dizinleri kaldırır; geri yüklenen dizinden
#    adresleri yeniden türetip arşivdekilerle karşılaştırır.
bash scripts/wallet-backup/wallet-backup.sh restore /e/skinora-backup/skinora-wallets-testnet-<zaman>.tar.gpg secrets/trial --label testnet
# 3) Başlat ve servislerin bildirdiği adresleri betiğin özetiyle karşılaştır
$TRIAL up -d --no-deps skinora-blockchain-sidecar skinora-ethereum-sidecar
$TRIAL logs skinora-blockchain-sidecar | grep -E 'Signing secrets:|HD wallet initialized'   # hotWalletAddressFromKey, depositIndex0
$TRIAL logs skinora-ethereum-sidecar | grep 'Ethereum service configured'                   # depositIndex0, hotWalletAddress, fuelWalletAddress
```

İlk beş depozit adresi için servisin kendi ucu da sorulabilir (`POST /api/wallet/derive {"index":N,"network":"TRON"|"ETHEREUM"}`, `X-Internal-Key` ile; Ethereum ucu bir `finalized` blok okumuş olmalı). Adreslerden **biri bile** farklıysa servisi açık bırakmayın: yanlış arşiv ya da yanlış ortam.

### L.7 Prova (2026-10-21, bu PC — T163 kabul kriteri)

Rastgele üretilmiş **test** sırları (5 dosya; hiçbir ağda bakiyesi yok, ekrana yazılmadı, prova sonunda `shred` ile silindi), ayrı compose projesi `-p skinora-t163`, yalnız iki imza servisi (`--no-deps`, `NODE_ENV=production`, Ethereum için anahtarsız genel Sepolia RPC'si).

| Adım | Sonuç |
|---|---|
| 1. Servisler sırlarla açıldı | İkisi `healthy`; TRON `hdMnemonicSource: file`, `hotWalletKeySource: file`; iki konteynerin env'inde `MNEMONIC`/`PRIVATE_KEY` adlı değişken **0**; mount'lar yalnız `/run/secrets/tron_*` (TRON) ve `/run/secrets/ethereum_*` + günlük volume'ü (Ethereum) |
| 2. Servislerin bildirdiği adresler = betiğin türettiği adresler | TRON 5 depozit + sıcak, Ethereum 5 depozit + sıcak + yakıt — **hepsi eşit** |
| 3. `backup … --label testnet` | Arşiv + `.sha256`; parola ikinci kez okunup arşiv geri açıldı, manifest ve kaynak eşleşti |
| 4. Sırlar silindi (`shred`), servisler yeniden başlatıldı | Docker host'ta 5 **boş dizin** açtı; TRON `SIGNING_SECRET_UNREADABLE`, Ethereum açılamadı (o turda adsız `STARTUP_FAILED`; T163 bu durumu adlandırdı — düzeltmeden sonra aynı durum konteynerde yeniden ölçüldü: `SECRET_UNREADABLE`, çıkış 1) — ikisi de yeniden başlama döngüsünde, **para yolu açık değil** |
| 5. `restore … --label testnet` | 5 boş dizini kaldırdı, 5 dosyayı geri yazdı, adresler arşivle eşleşti |
| 6. Servisler yeniden açıldı | İkisi `healthy`; bildirilen adresler **1. adımla birebir aynı** (karşılaştırma JSON'u eşit) |
| 7. Sızıntı taraması | 5 sır dosyasının içeriği servis log'larında **0**, `docker inspect` çıktısında **0**, iki `/health` cevabında **0** |

Prova adresleri (açık adres — sır değil): TRON depozit #0–#4 `TSQeyjaVwWP7qnZRMtj5Lf1364qYGGypwb`, `TTdE4esWS34u9aBSCThkCbSty9e8agSusf`, `TP47xVF4hVNBcQCW64jMStBLq2qFn18uog`, `TLK5B6vH5p7RuRztSHTZzLPmpDjSZGniZa`, `TJoReQi6VYopwLV5ZRWTk2zZWQye657YD6`; TRON sıcak `TChQy2yUsZgzcsyCBc4iidG5cSHf7tvytt`; Ethereum depozit #0–#4 `0x119FDBcC121851e6F8bE3e63B3a8d0FAaf7c64B5`, `0x41ed71BfB186796CBD11EC386e0867F56676b0E7`, `0x791E4ED0484D8d7245703306975E75c039F36f70`, `0xe9d9de38AA70AB6B07428984d2fB2c88186E4A8a`, `0xb118DFA72a576272329CE46eD97D99b44ba94B04`; Ethereum sıcak `0xcc61C48c0119edf378128BeE64C0eaD1005E1411`, yakıt `0x323C053007B96B9E471DF279D61565B2FCcCdA40`.

Aynı akışın küçük hâli CI'da her Ethereum servisi değişikliğinde koşar (`sidecar-ethereum/src/config/walletBackupScript.test.ts`: yedek → sil → Docker dizini → geri yükle → aynı adresler; yanlış parola, değiştirilmiş arşiv, yanlış label ve üstüne yazma reddi).

### L.8 Bilinen sınırlar

- **Disk.** `secrets/*.txt` host'ta düz metindir (compose secret'ı swarm dışında bir bind mount'tur); koruma host erişimi ve **disk şifrelemesidir** — bu PC'de BitLocker açık olmalı (öneri, ⚠ GÜVENLİK). `shred` NTFS/SSD'de silmeyi garanti etmez (aşınma dengeleme, günlük); bu yüzden de disk şifrelemesi.
- **Bellek.** İki servis tohumun kök düğümünü süreç boyunca bellekte tutar (05 §3.3). **KMS/HSM tetiği:** depozitlerde bekleyen para sahibin belirleyeceği eşiği (T169 "KMS/HSM eşiği") geçince imza KMS/HSM'e taşınır; bulut KMS'leri HD türetme yapmadığı için bu, depozit başına ayrı anahtar ve imza yolunun yeniden yazımı demektir.
- **Yakalanamayan kesinti.** `kill -9` ya da elektrik kesilmesi betiğin temizliğini çalıştırmaz; `$TMPDIR/skinora-wallet-backup.*` dizini (içinde açık metin sırlar) kalabilir. Böyle bir kesintiden sonra o dizini `find … -type f -exec shred -u {} +` ve `rm -rf` ile elle silin.
- **Ortak sırlar** (JWT, iki webhook sırrı, üç iç anahtar, bildirim sırları) T171a'dan, **üçüncü taraf kimlik bilgileri** (veritabanı/Redis/Grafana yönetici parolaları, Steam/TronGrid anahtarları, Ethereum RPC URL'leri) T171b'den beri Docker secret dosyasıdır (§L.9). Env'de sır kalmadı (e2e'nin sahte servisi hariç — yalnız test).

### L.9 Ortak sırlar ve üçüncü taraf kimlik bilgileri — Docker secret (T171a, T171b)

Backend'in bir karşı uçla **paylaştığı** sırlar da env değil Docker secret dosyasıdır (DEFERRED_BACKLOG `SharedSecretsInPlainEnv`, 05 §3.5). Dosyalar, kim okur ve hangisi zorunlu: [`secrets/README.md`](../secrets/README.md) "Ortak sırlar". Özet:

| Dosya (`secrets/` · deneme yayını `secrets/trial/`) | Bağlandığı servisler | Zorunlu |
|---|---|---|
| `jwt_secret.txt` | backend | evet, ≥ 32 |
| `blockchain_webhook_secret.txt`, `blockchain_sidecar_internal_key.txt` | backend + TRON servisi | evet, ≥ 32 |
| `steam_sidecar_internal_key.txt` | backend + Steam servisi | evet, ≥ 32 |
| `ethereum_webhook_secret.txt`, `ethereum_sidecar_internal_key.txt` | backend + Ethereum servisi | dosya evet; boş = Ethereum kapalı; doluysa ≥ 32, TRON'unkinden farklı |
| `resend_api_key.txt`, `resend_webhook_signing_secret.txt`, `telegram_webhook_secret_token.txt` | backend | dosya evet; boş = kanal "misconfigured" (§P.1) |
| `telegram_bot_token.txt` | backend + Grafana render adımı | dosya evet; **boşsa Grafana açılmaz** |
| `grafana_smtp_password.txt` | Grafana (`GF_SMTP_PASSWORD__FILE`) | dosya evet; boş = e-posta alarmı gönderilemez (Telegram gider); SMTP açıkken **dosya yoksa Grafana açılmaz** (`GRAFANA_SMTP_PASSWORD_UNREADABLE`, `scripts/grafana/first-boot.sh`) |
| `heartbeat_url.txt` (yalnız deneme yayını) | heartbeat (`HEARTBEAT_URL_FILE`) | dosya evet; boş = boşta bekler |

**Kurallar.** Backend `ASPNETCORE_ENVIRONMENT=Development` dışında (Production, Staging, yazım hatası) bu sırları **yalnız** `/run/secrets/<ad>` dosyasından okur ve diğer bütün kaynakların (appsettings dahil) üstüne koyar; bir ortam değişkeni ya da komut satırı argümanı `SHARED_SECRET_IN_ENV`, eksik/boş zorunlu dosya `SHARED_SECRET_MISSING`, 32 karakterden kısa anahtar `SHARED_SECRET_TOO_SHORT`, dosyanın yerinde dizin `SHARED_SECRET_UNREADABLE` ile açılışı durdurur — bütün sorunları tek mesajda, değer yazmadan sayar. İsteğe bağlı bir dosya yoksa ilgili ayar boşaltılır (appsettings'in `REPLACE_IN_ENV` yer tutucuları üretime ulaşmaz). Sidecar'lar `NODE_ENV` tam `development`/`test` değilken aynı kuralı uygular (`SHARED_SECRET_IN_ENV`, `_AMBIGUOUS`, `_UNREADABLE`, `INTERNAL_KEY_MISSING`/`_TOO_SHORT`, TRON'da `WEBHOOK_SECRET_MISSING`/`_TOO_SHORT`, Ethereum'da doluysa `WEBHOOK_SECRET_TOO_SHORT`). Sabit zamanlı karşılaştırmalar değişmedi; hangi servisin hangi sırrı gördüğünü `scripts/compose-secrets.test.mjs` derlenmiş compose modelinden sabitler.

**Doğrulama (her açılışta).** Backend açılış satırı yalnız kaynakları yazar:

```bash
docker compose -f docker-compose.yml logs skinora-backend | grep "Shared secrets loaded"
# Beklenen (Production): environment path closed; Jwt:Secret=file, Webhook:BlockchainSharedSecret=file,
#   SteamSidecar:InternalKey=file, BlockchainSidecar:InternalKey=file (Ethereum açıksa onlar da file)
docker compose -f docker-compose.yml logs skinora-blockchain-sidecar | grep -o '"internalKeySource":"[a-z]*"\|"webhookSecretSource":"[a-z]*"'
```

**Kurulum günü (T171) — sırayla:**

1. **Yeni değerler.** Sunucuda (ya da deneme yayınında `secrets/trial/`) dört zorunlu dosya ve — Ethereum açılacaksa — iki Ethereum dosyası `openssl rand -hex 32` ile **yeniden** üretilir; geliştirme/deneme değerleri kopyalanmaz (§K.4 adım 2'deki döngü, dizin `secrets/`). Resend, Telegram, Grafana SMTP ve heartbeat dosyalarına gerçek değerler §P.2/§P.3/§P.5 adımlarıyla yazılır.
2. **İzinler (Linux sunucu).** `chmod 700 secrets; chmod 600 secrets/*.txt` — servis konteynerleri root olarak çalışır (Dockerfile'larda `USER` yok; cloudflared hariç, onun token'ı `444`, §K). Disk şifrelemesi §L.8.
3. **`.env`'de kalıntı yok.** Aşağıdaki komut **boş** dönmeli; dönerse satırları silin (compose onları zaten geçirmez, ama düz metin kopya diskte durur):
   ```bash
   grep -nE '^(JWT_SECRET|WEBHOOK_SECRET|BLOCKCHAIN_WEBHOOK_SECRET|INTERNAL_KEY|STEAM_SIDECAR_INTERNAL_KEY|BLOCKCHAIN_SIDECAR_INTERNAL_KEY|ETHEREUM_SIDECAR_INTERNAL_KEY|ETHEREUM_WEBHOOK_SECRET|RESEND_API_KEY|RESEND_WEBHOOK_SIGNING_SECRET|TELEGRAM_BOT_TOKEN|TELEGRAM_WEBHOOK_SECRET_TOKEN|GRAFANA_SMTP_PASSWORD|HEARTBEAT_URL)=' .env
   ```
4. **Render kontrolü.** `docker compose -f docker-compose.yml config` çıktısında bu sırların hiçbiri `environment` altında görünmez; `secrets:` blokları §L.9 tablosundaki servislerle sınırlıdır.
5. **Başlat ve oku.** Yukarıdaki "Doğrulama" satırları: Production'da her zorunlu sır `file`. Eksik dosya → Docker yerine dizin açar → `SHARED_SECRET_UNREADABLE`: dizini silin, dosyayı yazın, yeniden başlatın.
6. **Yedek yok, yeniden üretim var.** Bu sırlar çevrimdışı yedeğe (§L.4) **girmez**: kaybolurlarsa yeniden üretilir ve iki uç birlikte yeniden başlatılır (para kaybı değildir). JWT anahtarı değişince bütün oturumlar düşer — kullanıcılar yeniden giriş yapar.

**Mevcut bir geliştirme ortamından geçiş (bir kez).** `.env`'deki değerleri ekrana yazdırmadan dosyalara taşıyan komutlar ve eski geri düşüşlerin (`WEBHOOK_SECRET`, tek `INTERNAL_KEY`) çözümü: `secrets/README.md` "Mevcut bir geliştirme `.env`'inden geçiş". Taşımadan sonra `docker compose -f docker-compose.yml up -d` öncesi **bütün** dosyaların var olduğunu kontrol edin (backend on birini de bağlar; eksik olan Docker'ın açtığı dizinle açılışı durdurur). Development'ta (`docker-compose.override.yml`) backend dosya yoksa env/appsettings'e düşer, dosya varsa dosyayı kullanır; sidecar konteynerleri override'da `NODE_ENV=development` alır.

**Döndürme.** Bir webhook sırrı ya da iç anahtar: önce karşı uçtaki servisi durdurun (eski sırla imzalanan bir webhook yeni backend'de 401 alır ve TRON servisi 4xx'i kalıcı sayar), dosyayı yeni değerle yazın, backend'i ve servisi yeniden oluşturun: `docker compose -f docker-compose.yml stop skinora-blockchain-sidecar && docker compose -f docker-compose.yml up -d --force-recreate skinora-backend skinora-blockchain-sidecar`. JWT: geçiş süresince eski anahtar `Jwt:PreviousSecret` olarak `secrets/jwt_previous_secret.txt`'den okunabilir; compose bu dosyayı varsayılan olarak **bağlamaz** (öneriyle kaydedildi — ⚠ GÜVENLİK: kullanılmayan bir sırrı her konteynerde taşımamak için) — döndürme sırasında backend'in `secrets:` listesine `jwt_previous_secret` eklenir, erişim token'larının ömrü (15 dk) dolunca kaldırılır.

**Ölçüm (2026-10-24, bu PC, Docker Desktop + Compose v5.1.0, backend imajı bu daldan).** Production backend konteyneri: (a) dört zorunlu sır dosyadan → açılış satırı `environment path closed`, dördü `file`, diğerleri `none`; JWT değeri log'da 0 kez; (b) aynı dosyalar + `Jwt__Secret` değişkeni → `SHARED_SECRET_IN_ENV: Jwt:Secret (/run/secrets/jwt_secret)`, konteyner çıktı (sıfırdan farklı kod); (c) `jwt_secret.txt` silinmiş → Docker host'ta `secrets/.../jwt_secret.txt/` **dizini** açtı → `SHARED_SECRET_UNREADABLE: Jwt:Secret`.

**Sınırlar.** Dosyalar host'ta düz metindir (§L.8 "Disk"): `docker inspect` artık göstermez, host'u okuyabilen dosyayı da okur. Kalan env sırları (veritabanı/Redis/Grafana parolaları, sağlayıcı anahtarları, Discord) T171b ile aşağıda dosyaya taşındı.

#### Üçüncü taraf kimlik bilgileri (T171b)

DEFERRED_BACKLOG `ThirdPartyCredentialsInPlainEnv` (proje sahibi kararı 2026-10-24: kurulum gününden önce). Veritabanı ve Redis parolası, Grafana yönetici parolası, Steam / TronGrid API anahtarları ve Ethereum RPC adresleri de env değil Docker secret dosyasıdır; her biri yalnız onu kullanan servise bağlanır (`scripts/compose-secrets.test.mjs` derlenmiş modelden sabitler).

| Dosya (`secrets/` · deneme yayını `secrets/trial/`) | Bağlandığı servisler | Zorunlu |
|---|---|---|
| `mssql_sa_password.txt` | veritabanı + yedek konteyneri + backend | **evet**, boş olamaz; tek satır, CR ve baş/son boşluk yok |
| `redis_password.txt` | Redis + backend + Steam servisi | **evet**, boş olamaz; yalnız `A-Z a-z 0-9 . _ ~ + = -` (`openssl rand -hex 32`) |
| `grafana_admin_password.txt` | Grafana | **evet**, boş olamaz (boşsa Grafana `admin/admin` ile açılırdı) |
| `steam_api_key.txt` | backend + Steam servisi | dosya evet; boş = trade-hold probu 503, OpenID profili yer tutucu |
| `tron_api_key.txt`, `tron_api_key_secondary.txt` | TRON servisi | dosya evet; boş = anahtarsız TronGrid (429) / yedek anahtar yok |
| `ethereum_rpc_primary_url.txt`, `ethereum_rpc_backup_url.txt` | Ethereum servisi (`ethereum` profili) | profil açıkken birincil zorunlu (`RPC_NOT_CONFIGURED`); yedek boş = geçiş yok |
| `discord_client_secret.txt`, `discord_bot_token.txt` | backend (yalnız Discord açılırsa) | compose **bağlamaz** — kanal üretimde kapalı (`Discord__Provider=disabled`); açılırsa backend'in `secrets:` listesine eklenir |
| `steam_platform_refresh_token.txt` (T172g) | **yalnız** Steam servisi (backend ve deneme yayınının Steam taklidi bağlamaz) | dosya evet; boş = platform hesabı yok: teklif listesi okuması 503 `PLATFORM_SESSION_NOT_CONFIGURED`, `/health` `degraded`, `steam-platform-session-down` alarmı. İçerik giriş aracının yazdığı WebBrowser yenileme belirteci; değişken (`STEAM_PLATFORM_REFRESH_TOKEN`) Production'da `CREDENTIAL_IN_ENV`. Kurulum, yenileme, iptal: §Q |

**Üçüncü taraf imajlarda yöntem — neden bu seçim:**

- **SQL Server — imajın kendi `MSSQL_SA_PASSWORD_FILE` desteği + giriş betiği.** `mcr.microsoft.com/mssql/server:2022-latest` (digest `sha256:2dca9ee5…`) `MSSQL_SA_PASSWORD_FILE`'ı **kendisi okur** — ölçüldü 2026-10-24: dosyadaki parola giriş yapar, yanlış parola reddedilir, sondaki satır sonu atılır. Bu yüzden parola hiçbir ortam değişkenine girmez (`docker inspect` yalnız yolu gösterir). Ama SQL Server dosya **yokken de açılır** — ölçüldü: yerinde dizin varken de, hiç parola yokken de sunucu kalktı. Boş bir veri volume'ünde bu, master'ı kimsenin bilmediği bir sa parolasıyla kurar ve sonradan düzeltilen dosya hiçbir şeyi değiştirmez (sa parolası yalnız ilk kurulumda uygulanır) — volume silinmeden kurtulunmaz. Bu yüzden önüne `scripts/db/mssql-entrypoint.sh` konur: dosyayı denetler (`CREDENTIAL_IN_ENV` — `MSSQL_SA_PASSWORD`/`SA_PASSWORD` değişkeni; `CREDENTIAL_MISSING`; `CREDENTIAL_UNREADABLE`; `CREDENTIAL_INVALID` — CR ya da baş/son boşluk, çünkü backend kırpar ama SQL Server'ın kırptığı ölçülmedi) ve sonra **yerini `sqlservr`'a bırakır** (`exec`; konteynerin 1 numaralı süreci SQL Server'ın kendisidir, durma sinyalini doğrudan alır). İmajın `launch_sqlservr.sh`'ı 2026-12-29'dan beri kullanılmaz: sinyali iletmiyordu (§K.11 "Durma süreleri"). Sağlık yoklaması aynı betiğin `--healthcheck` kipidir: parola `sqlcmd`'ye `SQLCMDPASSWORD` ortamıyla gider, komut satırına girmez.
- **Redis — giriş betiği.** Resmî `redis:7-alpine` imajında `*_FILE` desteği **yok** (giriş betiği yalnız redis kullanıcısına geçip çalıştırır). Eski `redis-server --requirepass ${REDIS_PASSWORD}` parolayı **komut satırına** koyuyordu (`docker inspect` Config.Cmd ve `ps` gösterir). `scripts/redis/redis-entrypoint.sh` dosyayı okur, `requirepass` satırını bir **tmpfs** üzerindeki yapılandırma dosyasına (`/run/skinora-redis`, yalnız bellek, yalnız redis kullanıcısı okur) yazar ve `redis-server`'ı o dosyayla başlatır; parola ne argv'de ne env'de. Sağlık yoklaması `--healthcheck`: `redis-cli` parolayı `REDISCLI_AUTH` ortamından alır.
- **Grafana — imajın kendi `__FILE` desteği + `first-boot.sh` denetimi.** `GF_SECURITY_ADMIN_PASSWORD__FILE` Grafana'nın belgelenmiş yoludur. Ama Grafana dosya yokken/boşken durmaz, yerleşik `admin/admin` ile açılır; `scripts/grafana/first-boot.sh` (T165'ten beri Grafana'nın giriş noktası) değişkeni (`CREDENTIAL_IN_ENV`), eksik/boş (`CREDENTIAL_MISSING`) ve okunamayan (`CREDENTIAL_UNREADABLE`) dosyayı reddeder. **Not:** yönetici parolası yalnız **boş bir Grafana veri volume'ünün ilk açılışında** uygulanır; var olan bir kurulumda parolayı değiştirmek `grafana cli admin reset-admin-password` ister.
- **Backend ve sidecar'lar — kendi kodu.** Backend `ThirdPartyCredentialFiles` (T171a'nın `SharedSecretFiles`'ı ile aynı dizin ve kurallar): bağlantı dizeleri env'den **parolasız** gelir (`DB_CONNECTION_STRING`, `REDIS_CONNECTION_STRING`), parola dosyadan dizeye süreç içinde eklenir; Development dışında parolalı bir dize ya da `SteamOpenId__WebApiKey`/`Discord__*` değişkeni `CREDENTIAL_IN_ENV`, eksik zorunlu dosya `CREDENTIAL_MISSING`, dizin `CREDENTIAL_UNREADABLE`, Redis parolasında izinsiz karakter ya da çözülemeyen dize `CREDENTIAL_INVALID` (dize mesaja yazılmaz). Sidecar'lar `config/providerCredentials.ts`: TRON `TRON_API_KEY(_SECONDARY)`, Steam `STEAM_API_KEY` + `REDIS_URL` içindeki parola, Ethereum `ETHEREUM_RPC_PRIMARY/BACKUP_URL` — `NODE_ENV` tam `development`/`test` değilken değişken `CREDENTIAL_IN_ENV`.

**Doğrulama (her açılışta):**

```bash
docker compose -f docker-compose.yml logs skinora-backend | grep "Third-party credentials loaded"
# Beklenen (Production): environment path closed; ConnectionStrings:DefaultConnection (password)=file,
#   Redis:ConnectionString (password)=file, SteamOpenId:WebApiKey=file|none, Discord:*=none
docker compose -f docker-compose.yml logs skinora-redis | grep "password loaded from"   # değer yazılmaz
docker compose -f docker-compose.yml logs skinora-steam-sidecar | grep -o '"steamApiKeySource":"[a-z]*"\|"redisPasswordSource":"[a-z]*"'
docker compose -f docker-compose.yml logs skinora-blockchain-sidecar | grep -o '"tronApiKeySource":"[a-z]*"'
# docker inspect'te parola yok (çıktı BOŞ olmalı):
for c in $(docker compose -f docker-compose.yml ps -q); do docker inspect "$c"; done | grep -c -F -f secrets/mssql_sa_password.txt
```

**Kurulum günü (T171) — üçüncü taraf kimlik bilgileri:**

1. **Yeni değerler** (geliştirme/deneme değerleri kopyalanmaz): `printf '%sAa1!\n' "$(openssl rand -hex 24 | tr -d '\r')" > secrets/mssql_sa_password.txt` — `openssl rand -hex` **tek başına hiçbir zaman** SQL Server parola kuralını karşılamaz (yalnız küçük harf + rakam; kural 8–128 karakter ve büyük harf / küçük harf / rakam / sembolden üçünü ister; boş volume'de `not complex enough`, exit 255 — ölçüldü); giriş betiği böyle bir dosyada SQL Server'ı başlatmaz (`CREDENTIAL_WEAK`). `openssl rand -hex 32 | tr -d '\r' > secrets/redis_password.txt`, `openssl rand -hex 32 | tr -d '\r' > secrets/grafana_admin_password.txt`. Steam Web API anahtarı **yenilenir** (eskisi iptal), mainnet TronGrid anahtarı **ayrı hesaptan** (§O #12), Alchemy/Chainstack mainnet URL'leri — her biri `printf '%s\n' '<değer>' > secrets/<ad>.txt` ile, ekrana yazdırmadan.
2. **Sıra önemli:** veritabanı ve Grafana parolaları **boş volume'ün ilk açılışında** uygulanır. Mainnet stack'i boş volume'lerle kurulur; dosyalar `up`'tan **önce** yazılmış olmalıdır.
3. **İzinler (Linux sunucu).** SQL Server konteyneri `mssql` (uid 10001), Grafana `grafana` (uid 472) kullanıcısıyla çalışır ve compose secret'ı dosyanın host izinleriyle bağlar: `chmod 444 secrets/mssql_sa_password.txt secrets/grafana_admin_password.txt` (dizin `chmod 700` — dışarıdan girilemez). Okuyamazlarsa açılmazlar (`CREDENTIAL_UNREADABLE`). Redis betiği root olarak okur, sonra yalnız redis kullanıcısına açık kopyayı tmpfs'e yazar.
4. **`.env`'de kalıntı yok** — boş dönmeli:
   ```bash
   grep -nE '^(MSSQL_SA_PASSWORD|REDIS_PASSWORD|GRAFANA_ADMIN_PASSWORD|STEAM_API_KEY|TRON_API_KEY|TRON_API_KEY_SECONDARY|ETHEREUM_RPC_PRIMARY_URL|ETHEREUM_RPC_BACKUP_URL)=' .env
   grep -nE '^(DB_CONNECTION_STRING|REDIS_CONNECTION_STRING)=.*[Pp](assword|wd)=|^STEAM_SIDECAR_REDIS_URL=redis://:' .env
   ```
5. **Render kontrolü.** `docker compose -f docker-compose.yml config | grep -niE 'password=|requirepass|redis-cli.* -a [^ ]'` boş döner. (T172m: eski desen `-a [^ ]` `redis-cli -a <parola>` yerine her `-a` bayrağını arıyordu ve prova kurulumunun `cp -a /src/. /out/` satırını yakalıyordu — T172 provası; desen yalnız `redis-cli` satırına daraltıldı.)
6. **Başlat ve oku** — yukarıdaki "Doğrulama"; `docker inspect` sayımı **0**.

**Mevcut bir geliştirme ortamından geçiş (bir kez).** Veritabanı ve Grafana volume'leri **eski parolayı** saklar: dosyaya `.env`'deki **aynı** değer yazılır (yenisi değil), yoksa backend bağlanamaz. Komutlar (değer yazdırmadan, sonra `.env` temizlenir): `secrets/README.md` "Üçüncü taraf kimlik bilgileri — geçiş". Grafana'da eski kurulum `.env`'de boş parolayla (`:-admin`) açıldıysa yönetici parolası hâlâ `admin`dir: dosyaya yeni parolayı yazın ve bir kez `docker compose -f docker-compose.yml exec skinora-grafana sh -c 'grafana cli admin reset-admin-password "$(cat /run/secrets/grafana_admin_password)"'` koşun. Tek tırnak şarttır: `$(cat …)` konteynerin `sh`'ında açılır, parola konteyner içinde okunur (host'un `ps`'ine girmez, konteynerin içindekine birkaç saniye girer). Tırnaksız biçimde `$(cat …)` host'ta açılır, host'ta o dosya olmadığı için boş değer gider ve parola `admin` kalır (ölçüldü).

**Döndürme.** Redis: dosyayı yazın, `docker compose -f docker-compose.yml up -d --force-recreate skinora-redis skinora-backend skinora-steam-sidecar` (üçü aynı dosyayı okur). Veritabanı: önce SQL Server'da `ALTER LOGIN sa WITH PASSWORD = ...` (`SQLCMDPASSWORD` ile, §N.6'daki `sqlq` gibi), sonra dosyayı yazın ve `skinora-db-backup`, `skinora-backend` yeniden oluşturulur — sırayı ters çevirmek backend'i yeni parolasız bırakır. Sağlayıcı anahtarları: dosyayı yazın, ilgili servisi `--force-recreate` ile yeniden oluşturun.

**Ölçüm (2026-10-24, bu PC, Docker Desktop + Compose v5.1.0, ayrı proje `t171b-probe`, `escrow` volume'lerine dokunulmadı):** T171b_REPORT "Konteyner ölçümü".

**Sınırlar.** Dosyalar host'ta düz metindir (§L.8 "Disk"). SQL Server süreci parolayı kendi okur; Redis'in tmpfs kopyası konteyner yaşadıkça bellekte durur. `docker exec` yetkisi olan konteyner içini, host'u okuyabilen dosyayı okur. Bağlantı dizesi (parolasıyla) backend sürecinin belleğindedir — eskisi gibi. Kalan env sırrı yok; e2e stack'inin sahte servisi (yalnız test) DB parolasını env'den okur.

---

## M. Launch checklist — ödeme onay kapısı (T169)

> **Proje sahibi kararı 2026-10-21:** test boyunca bütün ödemeler admin onayı gerektirir. 11 T175: "otomatik ödeme kapıları kapalı başlıyor ve ilk en az 5 gerçek teslimat elle incelendikten sonra açılıyor."

### M.1 Kapı kapalıyken ne olur
- `outbound.auto_send_enabled` = `false` (seed; env'den doldurulamaz, T125/T129 kapıları gibi). Satır okunamazsa kapı **kapalı** sayılır.
- Gönderim işi `SELLER_PAYOUT` ve bütün iade türlerini (`BUYER_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `INCORRECT_AMOUNT_REFUND`, `LATE_PAYMENT_REFUND`) admin onaylayana kadar **göndermez**: satır `PENDING` kalır, `RetryCount` artmaz, `FAILED` olmaz. Log her turda ağ başına bir uyarı satırı yazar (`… wait for an admin approval`).
- Sweep (depozit → sıcak cüzdan) ve sıcak→soğuk aktarım bundan etkilenmez.
- Onay **tutarı ve alıcıyı değiştirmez**; yalnız gönderim anını tutar. İmzalayan servisin tavanları (§C.3) onaydan sonra da aynen uygulanır.

### M.2 Günlük iş (kapı kapalıyken)
1. Admin paneli → **Cüzdanlar** (S22) → üstteki **"Onay bekleyen ödemeler"** paneli.
2. Her satır için: işlemi (`transactionId`) aç, durumu ve teslimatı kontrol et; ağ, tür, tutar ve alıcı adresinin işlemle uyuştuğunu doğrula.
3. **Onayla** → onay penceresindeki özet son kez kontrol edilir → onay. Satır sonraki dakikada gönderilir; panelden düşer, cüzdan ekranının "son giden satırlar" listesine geçer.
4. Her onay AuditLog'da `OUTBOUND_TRANSFER_APPROVED` (Fon kategorisi) — kim, ne zaman, hangi satır, IP.

### M.3 Kapıyı açma (T175)
1. En az 5 gerçek teslimat elle incelenmiş, ödemeleri onayla gönderilmiş ve zincirde doğrulanmış olmalı.
2. Proje sahibinin açık kararı alınır. **Ayrıca iki kez yazılmış gelen transfer kalmadığına bakılır** (T220, §M.5 "Otomatik gönderimi açmadan önce"): kapı açılınca fazla satırın iadesini durduran onay kalkar.
3. Admin → Ayarlar → `outbound.auto_send_enabled` = `true` (AD9; ayar değişikliği audit'lenir).
4. Doğrula: `SELECT Value FROM SystemSettings WHERE [Key]='outbound.auto_send_enabled'` → `true`; panel "Otomatik gönderim açık" der; bekleyen onaysız satırlar sonraki turda gönderilir.
5. Geri kapatmak (acil durdurma dahil) aynı ayarla yapılır ve **hemen** etkilidir: gönderim işi onaysız her ödeme/iade satırını göndermeden hemen önce ayarı veritabanından yeniden okur (önbellek yok), yani o anda süren turda henüz gönderilmemiş onaysız satırlar da bekler. Kapatma anında imzalanmakta olan tek satır (en çok bir tane) geri alınamaz. Daha önce onaylanmış satırlar ve sweep'ler gitmeye devam eder — **bütün** gönderimi (onaylı satırlar, sweep'ler, her ağ) durdurmak için ayrı anahtar `outbound.dispatch_paused` (§N.8 adım 2, T172a). Ters yön (kapalı → açık) bir tur gecikmeli işler: açma, süren turu değiştirmez; onaysız satırlar sonraki turda (≤ 1 dk) gider.

### M.4 Depozitten iade günlük tavanı (T169a, ⚠ PARA)
> **Proje sahibi kararı 2026-10-21:** depozit adreslerinden yapılan iadelerin günlük toplamı ağ başına 100 $'ı aşarsa aşan iade bekler, alarm verir, ertesi gün ya da admin kararıyla devam eder (08 §3.3c).

- **Ayar:** `blockchain.tron.deposit_refund_daily_limit_usdt`, `blockchain.ethereum.deposit_refund_daily_limit_usdt` (seed 100; AD9 ile değişir, env'den doldurulmaz). Pencere **kayan 24 saat**tir — gece yarısı sıfırlanmaz.
- **Sayılan:** depozitten çıkan iadeler (iki ağda da; sweep sonrası alıcı iadesi depozitten çıkmaz). Sıcak cüzdandan çıkan iade, payout, sweep sayılmaz. Onay kapısı (§M.1) önce gelir: onay bekleyen iade tavana tartılmaz; onaylanan iade tavanı aşacaksa **yine bekler** (proje sahibi kararı 2026-10-23, modal: admin onayı tavanı aşma izni sayılmaz — tavanı aşmak 3. adımdaki ayrı serbest bırakmadır, AD42).
- **Alarm:** ilk beklemede admin bildirimi (`ADMIN_PAYMENT_FAILURE`, kod `DEPOSIT_REFUND_DAILY_LIMIT:<ağ>:<tür>`) ve Grafana `deposit-refund-daily-limit-held` (bekleyen satır kaldıkça; açıklama tavanı sabit yazmaz, geçerli değer `skinora_backend_deposit_refund_limit_usdt` göstergesindedir).
- **Kesinti beklerken değişmez:** iadenin ağ ücreti kuyruğa alınırken hesaplanıp satıra yazılır; bekleme (onay ya da tavan) sonrasında yeniden hesaplanmaz — alıcıya gösterilen tutar kesilen tutardır (08 §3.1a "Tahminin zamanı").
- **Ne yapılır:**
  1. Admin → **Cüzdanlar** (S22) → "Onay bekleyen ödemeler" panelinin altındaki **"Günlük iade tavanı (depozitten)"**: ağ başına "son 24 saatte X / 100 USDT" ve bekleyen iadeler.
  2. **Beklenmeyen bir iade dalgası mı?** Son 24 saatin iadelerini (cüzdan ekranı "son giden satırlar", işlemler) gözden geçir. Sebebini bilmediğin bir dalga bu tavanın var olma sebebidir — serbest bırakma, önce incele (gerekirse `outbound.auto_send_enabled` = `false` ile bütün ödemeleri durdur, §M.3 madde 5).
  3. İade gerçekse iki yol: **bekle** — 24 saat önceki iadeler pencereden çıkınca kendiliğinden gider (her 15 dk yeniden tartılır); **serbest bırak** — satırda "Tavanı aşarak gönder" → uyarılı pencere → onay (AD42). Satır sonraki dakikada gider ve toplama yine sayılır (sonraki iadeler bu yüzden bekleyebilir). Düğme kapalıysa alıcı adres yaptırım listesindedir (T177): serbest bırakılamaz, §M.5 "Engelli satırlar".
  4. Tavandan büyük tek bir iade (ör. 100 $ üstü bir satışın iptali) hiçbir zaman kendiliğinden gitmez; her zaman 3. adımın serbest bırakması gerekir. **T172b:** imza servisi de aynı tavanı sayar ve AD42 onu kaldırmaz — serbest bıraktığın iade tavanı aşıyorsa servis için ayrıca **sunucuda tek seferlik izin** yaz (§D "Depozitten iade tavanı — imza servisi" adım 2); yoksa satır bekler ve `*-deposit-refund-limit-refused` alarmı çalar.
  5. Her serbest bırakma AuditLog'da `DEPOSIT_REFUND_LIMIT_RELEASED` (Fon) — kim, ne zaman, hangi satır, o anki toplam ve tavan, IP.
- **Tavanı değiştirmek** (ör. hacim artınca) AD9 ile `blockchain.*.deposit_refund_daily_limit_usdt`; değer sonraki turda geçerli. Geçici bir dalga için tavanı yükseltmek yerine satır satır serbest bırakmak tercih edilir (yükseltilen tavan unutulursa koruma kalkar).
- **İkinci katman (T172b):** imza servisleri de tavanı kendileri sayar; ele geçirilmiş ya da hatalı backend'in istediği depozit iadesi tavanı aşıyorsa imzalanmaz (DEFERRED_BACKLOG `DepositRefundLimitBackendOnly` ✅). Prosedür §D.

---

### M.5 Engelli ödeme ve iade satırları (T172t, ⚠ PARA)
**Sonucu belirsiz TRON satırı — önce Tronscan.** TRON servisi satır kimliğini hatırlamaz; cevabı alınamayan bir ödeme ya da iade bu yüzden **kendiliğinden yeniden gönderilmez**. Belirtisi: "ödeme sonucu belirsiz" admin bildirimi (`ADMIN_PAYMENT_OUTCOME_UNKNOWN`); satır `FAILED`, `TxHash` boş, `DispatchStartedAt` dolu, `ErrorMessage` içinde `Outcome unknown`. Para gitmiş olabilir:
1. **Hiçbir şey göndermeden önce §S yordamını uygulayın:** gönderimi durdurma, bekleme, zincirde arama ve sonucun yazılması oradadır. "Zincirde yok" demek, §S.3'teki bekleme ölçütü dolmadan geçerli değildir.
2. **Zincirde var ve başarılı:** para gitmiştir, yeniden göndermeyin. Hash satıra §S.4 / §S.5 ile bağlanır; satır `CONFIRMED` olur, işlem kendiliğinden tamamlanır.
3. **Zincirde yok ya da geri dönmüş:** para gitmemiştir. Sonuç §S.5 ile yazılır; satır sonra iki kişilik araçla yeniden gönderilir (§S.6) ya da alıcı iadesi açılır. Kanıtsız "gönderilmedi" beyanı aracı yapılmaz (sahip kararı 2026-12-27). `Status`'u elle `PENDING` yapmak işe yaramaz: damga durduğu için satır ilk turda yine `FAILED` olur.
4. **Satıra elle yalnız hash yazmayın.** `FAILED` + hash "zincirde geri döndü, para çıkmadı" demektir ve aynı işlemin iadesini açar.
5. **İstisna — T172t'den önce birden çok denenmiş TRON satırı:** sistemin kendi yazdığı `FAILED` + hash bile "para çıkmadı" kanıtı değildir. Hash son denemenindir; önceki bir deneme gitmiş olabilir ve sistem iadeyi durdurmaz. Böyle bir satırda (`RetryCount > 0`; çökmeyle kesilen deneme sayaca yazılmadığı için kuşkuda 0 olan da) alıcı lehine karardan önce §S.7'yi uygulayın. Yeniden gönderme aracı bu aramayı kendisi yapar.

Belirsiz iade, depozit iade günlük tavanına (§M.4) sayılmaya devam eder.

**Karar verilemeyen ödeme (T176, alarm `REFUND_BLOCKED:PaymentUndecided`).** Kesinleşmiş bir ödemeye 10 turda (yaklaşık 5 dk) karar verilemedi; para depozittedir, sistem her turda yeniden dener, engel kalkınca kendiliğinden işler. Nedeni backend günlüğündedir: "could not be decided" ya da "Payment step failed". **Alarm yalnız en eski ödemeyi söyler;** o ödeme hata verdikçe aynı işlemin sonraki ödemeleri de bekler ve kendi alarmlarını vermez, bu yüzden işlemin bütün ödemelerine bakın.

**Engelli satırlar.** Bir işlemin parası bir kez çıkar: ya satıcıya ya alıcıya. Gönderim işi bunu her gönderimden hemen önce denetler; onay bunu geçersiz kılmaz. S22 listesinde engelin nedeni yazar:
- **Dondurma / açık itiraz:** yapılacak bir şey yok. Dondurma kalkınca ya da itiraz satıcı lehine kapanınca satır yeniden onaylanabilir; önceden onaylıysa kendiliğinden gider.
- **Alıcı adres yaptırım listesinde (T177, ⚠ GÜVENLİK ⚠ PARA; alarm `outbound-destination-sanctioned`):** satır listede kalır ve onaylı olsa da gitmez; para platformda durur. Önce liste kaydının doğru olduğuna bakın (yönetici ekranı yoktur; API ile, §O.1 "Kontrol"). **Kayıt yanlışsa** adresi listeden çıkarın (§O.1, `DELETE`): satır bir dakika içinde kendiliğinden yeniden aday olur; işlem ayrıca donmuşsa dondurmayı ayrıca kaldırın. **Kayıt doğruysa** satır bekler. Parayı başka adrese yönlendirmeyin, elle göndermeyin, SQL ile adres değiştirmeyin; uzun bekleyen paranın sonu proje sahibinin kararıdır. Ethereum satırı listeye giriş anından önce bir kez denendiyse para gitmiş olabilir: karar vermeden önce alıcı adresi gezginde arayın.
- **İade yoluna girdi:** satır kendiliğinden kapanır (`FAILED`, `REFUND_SUPERSEDED_PAYOUT`; audit `SELLER_PAYOUT_CLOSED_FOR_REFUND`). Başarısız transfer değildir, elle işlem gerekmez.
- **Satıcı ödemesi gitmiş olabilir** (AD29 / AD41 409 `PAYOUT_MAY_HAVE_LEFT`, log `Buyer refund row … is NOT sent`): ödemeyi gezginde alıcı adres ve tutarla arayın, sonra ödeme satırının durumuna bakın:
  - **Zincirde var, satır `PENDING`:** hash'i kapatma aracıyla (AD33–AD37) satıra bağlayın. Satıcı ödenmiştir, iade yapılmaz.
  - **Zincirde var, satır `FAILED`** (TRON'da sonucu belirsiz): kapatma aracı bu satırı kabul **etmez**; hash §S.5 ile (`SENT`) bağlanır. Satıcı ödenmiştir, iade yapılmaz; açık itiraz satıcı lehine kapatılır ve işlem tamamlanır.
  - **Zincirde yok:** kendi SQL'inizi yazmayın. Kesin gitmediği §S.3'teki ölçütle kanıtlanırsa sonuç §S.5'teki hazır dosyayla, iki kişiyle yazılır; ondan sonra iade açılabilir ya da ödeme yeniden gönderilir (§S.6). Ölçüt dolmuyorsa satıra dokunulmaz. İtiraz satıcı lehine kapanırsa `PENDING` satır (Ethereum) aynı kimlikle kendiliğinden yeniden denenir, ikinci ödeme olmaz; `FAILED` satır yalnız §S.6 ile gider.
  - Böyle bir iade beklerken `outbound-awaiting-approval` alarmı çalar (onaylı olsa da, otomatik gönderim açık olsa da).
- **`OUTBOUND_DISPATCH_PAUSED`:** gönderim durdurulmuşken gönderilmemiş ödemesi olan işlemde alıcı lehine karar verilmez. Önce §N.8 mutabakatı bitirilir, sonra durdurma kaldırılır.

**Toplamayı bekleyen alıcı iadesi (T220, alarm `admin-money-alarm-raised`, `kind="refund-waits-for-sweep"`).** TRON'da toplama yoldayken gelen alıcı iadesi bekler (satır `PENDING`, `SWEEP_IN_FLIGHT`). Olağan süre birkaç dakikadır; alarm bir saatte çalar. İşlemin `SWEEP` satırına bakın:
- **`PENDING`:** toplama gönderilemiyor; nedeni satırın `ErrorMessage`'ındadır. Gidince iade kendiliğinden yürür.
- **`DETECTED`:** hash'i Tronscan'de açın. Kesinleşmişse iade birkaç dakikada yürür. Zincirde **yoksa** toplama düşmüştür ve satır kendiliğinden değişmez: §V.1 (24 saat bekleme, iki kişi). `Status`'u kendi SQL'inizle değiştirmeyin; para depozittedir.

**İki kez yazılmış olabilecek gelen transfer (T220, ⚠ PARA; alarm `kind="incoming-transfer-index-unresolved"`, admin bildirimi yoktur).** Backend günlüğünde işlemin hash'i yazar:
- **`Transfer HELD`:** transfer kaydedilmedi, TRON servisi onu bekletiyor ve kendiliğinden yeniden bildiriyor (`tron-incoming-transfer-held` da çalar). İki saat içinde sönmezse hash'i Tronscan'de açın; işlem kesinleşmişse ve düğüm hâlâ tanımıyorsa TronGrid'e bakın (§P.7). TRON servisini yeniden başlatmak zararsızdır.
- **`more than one row` ya da `has N rows … but only M such transfers on chain`:** aynı transferin iki satırı olabilir. Hash'i Tronscan'de açın, depozite gelen **eş** transferleri (aynı token, aynı tutar) sayın ve satırlarla karşılaştırın:
  ```bash
  sqlq -d Skinora -Q "SELECT Id, TransactionId, Type, Status, EventIndex, Amount, PaymentOutcome FROM BlockchainTransactions WHERE TxHash = '<hash>' ORDER BY EventIndex"
  ```
  Satır sayısı zincirdekinden çoksa fazla satırın iadesini S22'de **onaylamayın** (iade satırının `RefundSourcePaymentId`'si fazla satırı gösterir) ve proje sahibine bildirin. Satır silmeyin, index değiştirmeyin. Sayılar eşitse bir şey yapılmaz.

**Otomatik gönderimi açmadan önce (T220, ⚠ PARA; §M.3).** T220'den önce iki kez yazılmış bir transferin fazla satırını bugün yalnız yönetici onayı durdurur; `outbound.auto_send_enabled` açılınca iadesi kendiliğinden gider. Açmadan önce aynı işlemde aynı depozite eş satır (aynı tür, token ve tutar) var mı diye bakın. Sorgu yalnız okur:
```bash
sqlq -d Skinora -Q "SELECT TxHash, TransactionId, Type, Amount, COUNT(*) AS SatirSayisi, STRING_AGG(CONCAT(EventIndex, ':', Status), ', ') WITHIN GROUP (ORDER BY EventIndex) AS IndexVeDurum FROM BlockchainTransactions WHERE Network = 'TRON' AND Type IN ('BUYER_PAYMENT', 'WRONG_TOKEN_INCOMING') GROUP BY TxHash, TransactionId, PaymentAddressId, Type, Token, ActualTokenAddress, Amount HAVING COUNT(*) > 1"
```
- **Boş çıktı:** eş satır yok, bu adım tamam.
- **Satır çıkarsa:** her hash için depozite gelen eş transferleri Tronscan'de sayın. Sayı `SatirSayisi` ile aynıysa bunlar gerçekten ayrı transferlerdir. Daha azsa fazla satır vardır: **kapıyı açmayın**, yukarıdaki maddeyi uygulayın.

## N. Veritabanı yedeği ve geri dönüş planı (T164)

> Bölüm harfi **N**: §L = imza sırları (T163), §M = ödeme onay kapısı (T169), §O = kurulum günü listesi (T169/T171).

> **Bağlam (proje sahibi kararları 2026-10-04 / 2026-10-21).** Veritabanı **SQL Server Express** (bir veritabanının veri dosyaları en çok **10 GB**); hacim günde 5–20 satış; deneme yayını bu PC'de (§K), PC gece yeniden başlayabilir. Express'te **SQL Agent yoktur** — sunucu kendi kendine yedek almaz. Bu bölüm yedeği, saklamayı, geri yüklemeyi, 10 GB alarmını ve kötü bir sürümden geri dönüşü anlatır. `(öneriyle kaydedildi — ⚠)` işaretli değerler sahibin değiştirebileceği önerilerdir.
>
> **En önemli kural (⚠ PARA):** zincirdeki para veritabanından önce gelir. Geri yüklenen veritabanı yedek anına döner; o andan sonra zincirde olanları (gelen ödemeler, gönderilen ödemeler/iadeler/sweep'ler, verilen depozit adresleri) **bilmez**. Bu yüzden geri yükleme son çaredir ve her geri yüklemeden sonra §N.8 mutabakatı, **imza servisleri açılmadan önce** yapılır.

### N.1 Ne, ne sıklıkla, nerede (öneriyle kaydedildi — ⚠)

| Konu | Değer | Neden |
|---|---|---|
| Tam yedek | **24 saatte bir** (en yeni tam yedek 24 saatten eskiyse) | Veritabanı küçük (2026-10-22: tam yedek 8,8 MB); tam yedek ucuz |
| Log yedeği | **15 dakikada bir**, veritabanı **FULL** kurtarma modelinde | Kayıp en çok 15 dk; istenen ana dönüş (point-in-time, ör. "yanlış silmeden 1 dk öncesi") yalnız log yedeğiyle olur |
| Fark (differential) yedeği | **yok** | Tam yedek zaten küçük; tam + log her anı kapsar, fark yedeği yalnız geri yüklemeyi hızlandırırdı |
| Saklama | **14 gün**; ayrıca 14 günden eski **en yeni tam yedek** (ve sonraki loglar) kalır; en yeni **2 tam yedek her zaman** kalır | 2 haftalık geri dönüş penceresi — 14 gün önceki bir ana dönmek için ondan önceki tam yedek gerekir, o yüzden pencere tam 14 gündür (düzeltme turu: önce 13–14 gündü); zamanlayıcı durursa son iyi yedekler silinmez. En eski kalan tam yedekten eski log yedekleri silinir (tek başına işe yaramazlar) |
| Başarısız tam yedek | log yedekleri **sürer** (önceki tam yedeğin zincirinde); tam yedek **60 dakikada bir** yeniden denenir | Tam yedek düşünce (disk dolu, doğrulama hatası) kayıp penceresi yine en çok 15 dk kalır; her dakika yarım bir tam yedek yazılıp silinmez. 26 saat sonra `db-backup-full-stale` çalar (§N.5) |
| Doğrulama | her yedek `WITH CHECKSUM` alınır ve hemen `RESTORE VERIFYONLY` ile okunur; geçmeyen dosya silinir, `FAILED` yazılır | Bozuk dosya "var" sayılmasın |
| Yer | host klasörü — geliştirme `backups/db`, deneme yayını **`backups/trial/db`** (`TRIAL_DB_BACKUP_DIR` ile başka diske alınabilir) | Veritabanı volume'ünün **dışında**: `down -v`, silinen ya da bozulan volume yedekleri götürmez. `.gitignore`'dadır |
| Sıkıştırma | yok | Express desteklemez (`BACKUP DATABASE WITH COMPRESSION is not supported on Express Edition`, ölçüldü) |

**Disk:** 15 tam yedek + loglar ≈ 15 × veritabanı boyutu. Bugün ~15 × 9 MB; 10 GB'a yaklaşan bir veritabanında ~150 GB olur. **Disk doluluğu için alarm yoktur** (§N.5 yalnız veritabanının 10 GB sınırını izler; %70'te yedekler zaten ~100 GB'tır): haftalık ikinci kopyayı alırken (§N.3) yedek klasörünün diskinde boş yer bakın (`Get-PSDrive C` / `df -h backups`); boş yer yedek klasörünün iki katından azsa saklamayı kısaltın ya da klasörü başka diske alın (`TRIAL_DB_BACKUP_DIR`).

Ayarlar `.env` / `.env.trial`: `DB_BACKUP_FULL_INTERVAL_HOURS`, `DB_BACKUP_LOG_INTERVAL_MINUTES` (**0** = log yedeği yok, model SIMPLE'a alınır), `DB_BACKUP_RETENTION_DAYS`. Saklama tam yedek aralığından kısa olamaz (betik açılmaz).

### N.2 Zamanlayıcı: compose içindeki yedek konteyneri (seçim ve gerekçe)

| Seçenek | Artı | Eksi |
|---|---|---|
| **(a) `skinora-db-backup` konteyneri (seçildi)** | Compose'un parçası: `$TRIAL up` ile gelir, `restart: unless-stopped` ile Docker Desktop açılınca kendiliğinden başlar; aynı dosya gelecekteki Linux sunucuda da çalışır; veritabanının kendi imajı (sqlcmd hazır, yeni imaj indirilmez); `sqlservr` başlatılmaz, yalnız betik koşar | Docker Desktop açılmazsa yedek de yok (o zaman site de yok) |
| (b) Windows Görev Zamanlayıcı | Docker'dan bağımsız | Compose dışında elle kurulum, Linux sunucuya taşınmaz, sırrı Windows tarafında tutmak gerekir |
| (c) Backend içinde Hangfire işi | Kod içinde | İşlerin deposu yedeklenen veritabanının içinde; backend çökünce yedek de durur; eski dosyaları silmek backend'in değil veritabanı sunucusunun diskinde |

Betik: [`scripts/db-backup/db-backup.sh`](../scripts/db-backup/db-backup.sh). Takvim saat değil **yaştır**: her dakika "en yeni tam yedek 24 saatten, en yeni log 15 dakikadan eski mi?" diye bakar. PC gece kapalı kaldıysa açıldığı ilk dakikada eksik yedeği alır — atlamaz (testle: `scripts/db-backup/db-backup.test.mjs` "catch-up after a restart"). Veritabanı henüz yoksa, `RESTORING` ya da çevrimdışıysa bekler. Parola `sqlcmd`'ye komut satırında değil ortam değişkeniyle (`SQLCMDPASSWORD`) gider. Elle bir yedek ile zamanlayıcı aynı anda koşmaz (kilit).

### N.3 Klasör, izinler, şifreleme, ikinci kopya

**Yedekte ne var:** veritabanının tamamı — kullanıcıların e-posta, IP, Steam takas bağlantısı ve takas token'ı, oturum kayıtları, işlemler, admin kayıtları. **Cüzdan tohumları ve anahtarları yoktur** (onlar `secrets/`'tadır; yedekleri §L'de — T163, çevrimdışı yedek). Yine de kişisel veri ve sır taşır: **hiçbir yedek commit'e, buluta ya da e-postaya şifresiz girmez.**

- **Git:** `backups/` `.gitignore`'dadır (testle: `scripts/db-backup/compose-backup.test.mjs`); `git add -f` kullanmayın.
- **İzin (bu PC, öneri — ⚠ GÜVENLİK):** klasörü yalnız Windows kullanıcınıza ve SYSTEM'e açın:
  ```powershell
  icacls backups /inheritance:r /grant:r "${env:USERNAME}:(OI)(CI)F" "SYSTEM:(OI)(CI)F"
  ```
  Sonra bir yedek alıp çalıştığını görün (`$TRIAL exec skinora-db-backup bash /opt/skinora/db-backup.sh full izin-testi`). Disk **BitLocker** ile şifreli olmalı (§L'deki — T163 — öneriyle aynı; sahip kararı 2026-10-22: deneme yayınında veritabanı şifrelemesi **BitLocker + şifreli yedek**, 05 §8.6).
- **İzin (Linux sunucu):** Docker eksik klasörü `root` sahipli açar ve SQL Server (uid 10001) yazamaz — betik `backup directory ... is missing or not writable` diyerek durur. Önce: `mkdir -p backups/db && sudo chown 10001:10001 backups/db && sudo chmod 700 backups/db`. **Rootless Docker'da (§K.11, T172o)** 10001 yerine konteyner uid 10001'in eşlendiği host uid'i yazılır (`/etc/subuid`'deki `skinora` başlangıcı + 10000; `scripts/rootless/40-ownership.sh` hesaplar).
- **İkinci kopya (⚠ PARA; yer: sahip kararı 2026-10-22 — yalnız USB, bulut yok):** yedekler bu PC'nin diskinde durur — disk ya da PC kaybolursa yedekler de gider. **Haftada bir** (ve her kurulum/güncellemeden önce) en yeni tam yedek ile ondan sonraki loglar **şifrelenip** makine dışına kopyalanır. Araç imza sırlarının çevrimdışı yedeğiyle (§L, T163) aynı: **GnuPG simetrik**, AES-256, S2K SHA-512 / 65.011.712. Parola aynı kuralla (uzun, rastgele, kâğıtta ve parola yöneticisinde), cüzdan arşivinin parolasından **ayrı**:
  ```bash
  D=backups/trial/db
  FULL=$(ls $D/Skinora_FULL_*.bak | tail -n 1)                       # en yeni tam yedek
  TS=$(basename "$FULL" | sed -E 's/.*_FULL_([0-9TZ]+).*/\1/')
  FILES=$(cd $D && { basename "$FULL"; ls Skinora_LOG_*.trn 2>/dev/null | awk -v t="Skinora_LOG_$TS" '$0 > t'; })
  OUT=/e/skinora-db/skinora-db-$TS.tar.gpg                           # USB (E:)
  (cd $D && tar -cf - $FILES) | gpg --symmetric --cipher-algo AES256 --s2k-digest-algo SHA512 \
      --s2k-mode 3 --s2k-count 65011712 --force-mdc -o "$OUT"
  sha256sum "$OUT" > "$OUT.sha256"
  gpg -d "$OUT" | tar -tvf -          # parola bir kez daha: arşivin açıldığını görün
  ```
  Yer (sahip kararı 2026-10-22): **yalnız USB** — imza sırları yedeğinin USB'lerinden **ayrı** bir USB/harici disk, evde, makineden ayrı yerde. **Bulut kullanılmaz** (şifreli arşiv dahil). Saklama: son 8 haftalık arşiv; USB'de yer azalınca en eskisi silinir.

### N.4 Günlük işletim

```bash
TRIAL="docker compose -p skinora-trial --env-file .env.trial -f docker-compose.yml -f docker-compose.trial.yml"
BK="$TRIAL exec -T skinora-db-backup bash /opt/skinora/db-backup.sh"
export MSYS_NO_PATHCONV=1     # Git Bash: /opt/... yolu Windows yoluna çevrilmesin (§K.4)

$TRIAL logs --tail 20 skinora-db-backup    # "OK FULL …", "OK LOG …" satırları; "FAILED" olmamalı
$BK list                                   # dosyalar ve boyutları
$BK full predeploy                         # elle tam yedek (her kurulum/güncellemeden ÖNCE — §N.7)
```

- `$TRIAL up -d` yedek konteynerini de başlatır (§K.4 adım 5). İlk dakikada, veritabanı varsa, ilk tam yedeği alır; FULL modelde değilse modeli FULL'a alıp zinciri tam yedekle başlatır.
- `$TRIAL down -v` veritabanı volume'ünü siler ama **`backups/trial/db`'ye dokunmaz**; o klasör elle silinmedikçe kalır.
- Zaman damgaları dosya adında, **UTC**'dir (`Skinora_FULL_20261022T163603Z.bak` = 22 Ekim 19:36 Türkiye saati).

### N.5 Alarmlar — 10 GB sınırı ve yedeğin yaşı

**Metrik nereden (gerekçe):** backend, kendi bağlantısıyla 5 dakikada bir `sys.database_files` (veri ve log dosyası boyutu, kullanılan alan), `SERVERPROPERTY('EngineEdition')` (Express = 4) ve `msdb.dbo.backupset`'i (en yeni tam ve log yedeğinin yaşı, copy-only hariç) okur ve Prometheus'a yayımlar (`DatabaseStorageMonitorService`). Ayrı bir exporter (ör. `sql_exporter`) **seçilmedi**: yeni imaj, yeni bir veritabanı kullanıcısı ve 3 GB'lık RAM'de bir konteyner daha demekti; backend'in bağlantısı zaten var ve Prometheus backend'i zaten okuyor. Bedeli: backend kapalıyken bu seriler güncellenmez — o durumu `backend-down` alarmı yakalar.

**Okuma başarısız olursa (düzeltme turu):** boyut ve yedek kuralları `or vector(0)` ile biter — seri hiç yayımlanmazsa değer 0 olur ve **çalmazlar**. Örnek: backend `msdb` okuma izni olmayan bir kullanıcıyla (sa dışında) yeniden başlatılırsa yedek zaman damgası hiç yayımlanmaz; veritabanı açılıştan beri okunamıyorsa boyut da yayımlanmaz. Bu yüzden backend her okumada `skinora_backend_db_probe_success{part="storage"|"backup_history"}` (1 = okundu, 0 = okunamadı) yayımlar ve **`db-monitor-probe-failing`** (critical) bir bölüm 15 dakika boyunca hiç okunamazsa çalar. Zamanlama (yeniden doğrulamada ölçüldü): açılıştan beri hiç okunamayan bölümde ilk değerlendirmede beklemeye girer, `for: 5m` ile **≈5 dk** sonra çalar; önce okunup sonra düşen bölümde `max_over_time[15m]` yüzünden **≈15 + 5 = 20 dk** sonra çalar. Süreç içinde en az bir başarılı okuma olduysa yedek yaşı son değerinde donar ve ayrıca eskime alarmına da düşer. `DatabaseStorageMonitor__Enabled=false` ile izleme kapatılırsa hiçbir seri yoktur ve bu alarmların hiçbiri çalmaz (bilinçli seçim).

| Alarm | Önem | Ne zaman | Ne yapılır |
|---|---|---|---|
| `db-data-size-warning` | warning | kullanılan veri alanı > sınırın **%70**'i, 15 dk | Planlayın: hangi tablolar büyüyor (`EXEC sp_spaceused` / tablo başına), saklama işleri (§E) çalışıyor mu, ücretli sürüm (Standard) ya da arşivleme |
| `db-data-size-critical` | critical | > **%85**, 5 dk | Şimdi: %100'de **her yazma düşer** (Msg 1105 / 1827) — satış, ödeme, iş kuyruğu durur. Saklama/temizlik, ya da sürüm değişikliği (Developer üretimde lisanslı değildir) |
| `db-backup-full-stale` | critical | en yeni tam yedek **26 saatten** eski ya da hiç yok | `$TRIAL logs skinora-db-backup` → `FAILED` satırı; klasör dolu mu, izin; veritabanı `ONLINE` mı |
| `db-backup-log-stale` | warning | FULL modeldeyken en yeni log yedeği **45 dakikadan** eski | Aynı; log yedeği almadan log dosyası büyümeye devam eder (log dosyası 10 GB sınırına **sayılmaz**, ama diske sayılır) |
| `db-monitor-probe-failing` | critical | `part` etiketindeki bölüm (storage = `sys.database_files`; backup_history = `msdb`) **15 dakika** boyunca hiç okunamadı (çalma: hiç okunmamışsa ≈5 dk, okunup düştüyse ≈20 dk) | Üstteki dört alarm körleşmiştir. Backend logunda `Database storage reading failed`; veritabanı `ONLINE` mı; backend'in kullanıcısı `msdb.dbo.backupset`'i okuyabiliyor mu (sa okur; başka kullanıcıya `msdb`'de okuma izni) |

- **Sınır:** Express'te 10.240 MB (yalnız veri dosyaları; log hariç). Kural **kullanılan** alanı böler (dosya ayrılmış ama boş alanla büyümeden önce de yazılabilir). Express değilse sınır serisi yayımlanmaz, boyut alarmı çalmaz. Ayar: `DatabaseStorageMonitor__DataLimitMegabytes` (başka bir sürümü bir disk sınırına göre izlemek ya da test için), `DatabaseStorageMonitor__FullBackupMaxAgeHours` (26), `DatabaseStorageMonitor__LogBackupMaxAgeMinutes` (45), `DatabaseStorageMonitor__IntervalSeconds` (300, en az 30).
- **Deneme yayını Express'tir:** `docker-compose.trial.yml` `MSSQL_PID=Express`'i zorlar (`.env.trial` ne derse desin). Geliştirme stack'i `.env`'deki `MSSQL_PID`'i (varsayılan Developer) kullanır; orada boyut alarmı çalmaz.
- **Seriler:** `skinora_backend_db_data_used_bytes`, `…_data_allocated_bytes`, `…_data_limit_bytes`, `…_log_allocated_bytes`, `…_recovery_model_full`, `…_last_backup_timestamp_seconds{type="full"|"log"}` (0 = hiç yok), `…_backup_alarm_age_seconds{type}`, `…_probe_success{part}`.

### N.6 Geri yükleme adımları

Betik veritabanını **hiçbir zaman üstüne yazarak** geri yüklemez: önce yeni bir ada geri yükler, kontrol edilir, sonra **yer değiştirir** ve canlı veritabanını `Skinora_before_restore_<zaman>` adıyla **saklar** — §N.8 mutabakatının en iyi kaynağı odur.

```bash
# 0) Kullanıcıları ve parayı durdur — yazma yok, gönderim yok
$TRIAL --profile tunnel stop skinora-cloudflared                       # dışarıdan erişim kapanır
$TRIAL --profile ethereum stop skinora-blockchain-sidecar skinora-ethereum-sidecar skinora-steam-sidecar
$TRIAL stop skinora-backend skinora-frontend
# (DİKKAT: skinora-ethereum-tx-journal volume'üne dokunmayın — veritabanıyla birlikte GERİ ALINMAZ, §N.8)

# 1) Canlı veritabanı hâlâ okunabiliyorsa (yanlış DELETE, kötü migration): son yazılanlar da bir
#    yedekte olsun — kuyruk log yedeği. Okunamıyorsa (disk/volume kaybı) bu adım atlanır.
$BK log
# 2) Hangi noktaya? En yenisi mi, belirli bir an mı (UTC)?
$BK list
# 3) Yeni bir ada geri yükle — en yeni tam yedek + sonraki bütün loglar, sırayla
$BK restore Skinora_restored                                 # en yeni hâl
$BK restore Skinora_restored 2026-10-22T17:01:27Z            # o ana kadar (point-in-time)
#    Son satır ulaşılan anı söyler: "OK restored … to the end of <dosya> (taken <an>)" ya da
#    "… to the <stopat> (STOPAT)". Bu an T_yedek'tir — not edin (§N.8 ondan sonrasını arar).
#    stopat en yeni yedekten sonraysa betik DURUR (sessizce daha erken bir ana dönmez):
#    önce adım 1, ya da stopat'sız (yedeklerin tuttuğu en yeni an).
#    Betik yarıda durursa (bozuk dosya, Msg 3186) hedef RESTORING kalır:
#    sqlq -Q "DROP DATABASE [Skinora_restored]" sonra yeniden.
# 4) Kontrol — parola komut satırına girmez, konteynerin kendi ortamından okunur
sqlq() { MSYS_NO_PATHCONV=1 $TRIAL exec -T skinora-db bash -c 'SQLCMDPASSWORD="$(cat /run/secrets/mssql_sa_password)" exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -I -h -1 -W -s "|" "$@"' sqlq "$@"; }
sqlq -d Skinora_restored -Q "DBCC CHECKDB WITH NO_INFOMSGS"            # çıktı boş olmalı
sqlq -d Skinora_restored -Q "SELECT COUNT(*), MAX(MigrationId) FROM __EFMigrationsHistory"
#    migration sayısı ve sonuncusu, geri dönülen sürümün migration listesiyle aynı olmalı (§N.7)
# 5) Yer değiştir: canlı → Skinora_before_restore_<zaman> (SAKLANIR), Skinora_restored → Skinora,
#    ardından yeni zinciri başlatan "postrestore" tam yedeği
$BK swap Skinora_restored
# 6) §N.8 — açılış sırası ve para mutabakatı. Backend dahil hiçbir uygulama konteyneri
#    §N.8 adım 1–2 bitmeden açılmaz.
```

- Fiziksel dosyalar `/var/opt/mssql/data/Skinora_restored_<zaman>.mdf` adını taşır (yer değiştirmeden sonra da); zararsızdır.
- Saklanan eski kopya da 10 GB'ı **kendi başına** sayar (sınır veritabanı başınadır) ama diski doldurur: mutabakat bitince `DROP DATABASE [Skinora_before_restore_<zaman>]` (öncesinde istenirse `BACKUP DATABASE … TO DISK = N'/var/opt/mssql/backup/…'`).
- Disk ya da volume tamamen kaybolduysa: §K.4 adım 1–3 ile boş bir veritabanı sunucusu açın (**adım 4'teki migration'ı koşmayın**), `$TRIAL up -d --wait skinora-db skinora-db-backup`, sonra yukarıdaki 2–5 (eski kopya olmaz; §N.8 zincirden yapılır).

### N.7 Geri dönüş planı — kötü sürüm ya da kötü migration

**Her kurulum/güncellemeden önce (zorunlu):**
1. `git rev-parse HEAD` → çalışan sürümün commit'i (not edin); `sqlq -d Skinora -Q "SELECT MAX(MigrationId) FROM __EFMigrationsHistory"` (`sqlq`: §N.6 adım 4) → son migration.
2. `$BK full predeploy` → `Skinora_FULL_<zaman>_predeploy.bak`.
3. Yeni sürümün getirdiği migration'lara bakın (`git diff <eski>..<yeni> --stat -- backend/src/Skinora.Shared/Persistence/Migrations`): veri silen / kolon düşüren var mı?

**Sorun çıkınca — üç durum:**

| Durum | Yapılacak | Veritabanı geri yüklenir mi? |
|---|---|---|
| **(1) Kötü uygulama sürümü, şema değişmedi** (ya da yeni migration yalnız ekleme yaptı: yeni tablo/kolon, eski sürüm onu yok sayar) | Önceki sürüme dön: `git checkout <eski commit>` → yığın **durmuşken** `$TRIAL build` (§K.3 RAM notu) → `$TRIAL up -d --wait`. Main'e birleşmiş her commit'in imajı `ghcr.io/turkerurganci/skinora-<servis>:sha-<kısa commit>` olarak da vardır (Docker Publish); sunucuda derleme yerine o imaj çekilebilir | **Hayır.** Veri doğrudur; yalnız kod geri döner |
| **(2) Kötü migration** (veri bozan / silen, ya da eski kodun okuyamadığı şema) | Önce **ileri düzeltme** (yeni bir düzeltici migration) düşünün — para kayıtları canlı veritabanında doğru durur. Olmuyorsa ve migration geri alınabilirse: `dotnet ef migrations script <yeni> <eski> --idempotent` ile **Down** betiği üretip okuyun, veri kaybetmiyorsa uygulayın, sonra (1). Down veri kaybettiriyorsa: `predeploy` yedeğine **point-in-time** geri yükleme (§N.6) + (1) + **§N.8** | Yalnız son çare |
| **(3) Veri kaybı / bozulma** (disk, volume, yanlış `DELETE`) | §N.6 ile en yeni hâle ya da olaydan bir an öncesine geri yükleme + **§N.8** | Evet |

**Karar kuralı (⚠ PARA, öneri):** yedek anından sonra zincirde para hareket ettiyse (§N.8 sorgularında satır varsa) ve eski veritabanı hâlâ okunabiliyorsa, **eski veritabanını ileri düzeltmek** geri yüklemekten güvenlidir. Geri yükleme, eski veritabanı kullanılamaz olduğunda ya da yedek anından sonra hiçbir para hareketi olmadığında seçilir.

### N.8 Geri yüklemeden sonra para mutabakatı (⚠ PARA)

Geri yüklenen veritabanı `T_yedek` anındadır (§N.6 adım 3'ün yazdığı an). `T_yedek` ile şimdi arasında zincirde olan her şey ya veritabanında **yoktur** ya da **eski durumdadır**. `OLD` = `swap`'ın sakladığı `Skinora_before_restore_<zaman>` (disk/volume kaybında yoktur).

**Ön koşul — ödeme onay kapısı (§M, T169, `outbound.auto_send_enabled`).** Bu bölümün sırası o kapıya dayanır: kapı kapalıyken (`false`, varsayılan) gönderim işi satıcı ödemesini ve iadeleri **admin onayı olmadan göndermez**. Kapısı olmayan bir sürümde (T169 öncesi) geri yüklemeden sonra imza servisleri **açılmaz**; önce T169'lu sürüme geçilir.

#### Tehlikeler

**(a) Tekrar gönderim — en ciddisi.** `T_yedek`'ten sonra zincire çıkmış bir ödeme/iade/sweep iki biçimde geri gelir:
- **Geri yüklenen veritabanında `PENDING` satır** (aynı kimlik). İmza servisi açılınca **TRON**'da satırın damgasına (`DispatchStartedAt`) bağlıdır: **damgasızsa yeniden gönderilir** (TRON servisinin gönderim günlüğü yok; satır yedekten sonra gönderilmiş olabilir); **damgalıysa** ödeme/iade gönderilmez, gönderim açılınca ilk turda `FAILED` olur ve "sonuç belirsiz" uyarısı gelir (T172t). Kapatma aracı `FAILED` olan bu satırı kabul etmez: zincirde bulunanın hash'i gönderim **durdurulmuşken**, satır `PENDING` iken bağlanır (adım 5). Sweep'e damga yazılmaz. **Ethereum**'da satır imzalı işlem günlüğünden (`skinora-ethereum-tx-journal` volume'ü) **tekrar oynatılır, yeniden imzalanmaz** — bu yüzden günlük volume'ü veritabanıyla birlikte geri alınmaz.
- **Hiç olmayan satır — backend açılır açılmaz yeniden oluşur, YENİ kimlikle.** `SellerPayoutQueueJob` her dakika "teslim edilmiş, sweep'i onaylı, ödeme satırı olmayan" işlemlere `SELLER_PAYOUT` açar; yedek anında işlenmemiş outbox olayları yeniden işlenir (ör. `PaymentRefundToBuyerRequestedEvent` → `BUYER_REFUND`); `SweepQueueJob` / `RefundFeeSweepQueueJob` aynı biçimde. Yeni kimlik = günlükte yok = **yeni imza**: iki ağda da **ikinci ödeme/iade**. Bu satırlar `OLD`'da yoktur; yalnız "OLD'da olup burada olmayan" ya da "iki tarafta durumu farklı" satırları arayan bir karşılaştırma onları **göstermez** (T164 doğrulaması F1).
- **EMERGENCY_HOLD kilit değildir.** Hold yalnız o işlem için **yeni satır açılmasını** durdurur (`SellerPayoutQueueJob`, `SweepQueueJob` hold'daki işlemi atlar). Var olan bir `PENDING` satırı gönderim işi (`OutgoingTransferDispatchJob`) hold'a bakmadan gönderir.
- **Kilit iki katmandır:** (1) imza servisleri kapalıyken hiçbir şey imzalanmaz; (2) onay kapısı kapalıyken `SELLER_PAYOUT` ve `*_REFUND` satırı, imza servisleri açıldıktan sonra da **onaysız gitmez** — geri yüklemeden sonra açılan her yeni satır onaysızdır. Geri yüklenen veritabanında **önceden onaylanmış** (`ApprovedAt` dolu) ama `PENDING` satırlar ise kapıdan geçer: aşağıda adım 5'te tek tek bakılır. `SWEEP`, `REFUND_FEE_SWEEP` ve sıcak→soğuk aktarım kapıya takılmaz (platformun kendi cüzdanları arası); tekrar edilen bir sweep zaten boşalmış depozitten gönderemez (TRON'da enerji/TRX yakabilir, para platformdan çıkmaz) — yine de adım 5'te kapatılır.

**(b) Depozit adresinin yeniden verilmesi.** Yeni adres indeksi `max(MAX(HdWalletIndex) + 1, taban)`'dır (ağ başına). Geri yüklenen veritabanının en büyük indeksi küçüktür → taban konmazsa `T_yedek`'ten sonra **zaten verilmiş** adresler yeni işlemlere **tekrar verilir**; kayıp işlemin alıcısı geç öderse para yeni işleme yazılabilir. **Taban (T172a):** `PAYMENT_ADDRESS_MIN_NEXT_INDEX_TRON` / `_ETHEREUM` (§B) backend açılmadan **önce** (adım 3; açılışta `EnsurePaymentAddressJob` kabul edilmiş işlemlere hemen adres ayırır) `.env.trial`'a yazılır: **eski kopyadaki en büyük indeks + 1000**; eski kopya yoksa **geri yüklenenin en büyüğü + 10000** (öneriyle kaydedildi — ⚠ PARA: atlanan indeks hiç türetilmez, maliyeti yoktur; pay, kayıp dönemin bilinmeyen satış sayısını örter).

> **⚠ Sayıyı ayraçsız yazın (Türkçe binlik ayıracı tuzağı).** `PAYMENT_ADDRESS_MIN_NEXT_INDEX_TRON=11234` doğru; `11.234`, `11,234`, `11 234`, `1e4` yanlış. Yanlış biçimli değerde backend **açılmaz** ve log'da `PaymentAddresses:MinimumNextIndex:<AĞ> = '…' — must be a whole number written with digits only` yazar (T172a doğrulama F1 — önceki sürüm bu değerleri sessizce "taban yok" sayıyordu). Toplamayı sorgu sonucuna ekleyerek yapın; değer adım 3'teki açılış satırında görünür.

```sql
SELECT Network, MAX(HdWalletIndex) AS EnBuyuk FROM [OLD].dbo.PaymentAddresses GROUP BY Network;      -- eski kopya
SELECT Network, MAX(HdWalletIndex) AS EnBuyuk FROM Skinora.dbo.PaymentAddresses GROUP BY Network;    -- geri yüklenen
```
Taban yalnız yükseltir: mevcut en büyüğün altındaki ya da ona eşit değer etkisizdir, yeniden kullanım üretemez; yalnız rakamdan oluşmayan değer ya da bilinmeyen ağ adı backend'i açmaz. Backend açılışta etkin tabanı yazar (`Deposit index floor at start-up: TRON = <taban>, ETHEREUM = <taban ya da none>` — adım 3'te kontrol edilir) ve ilk yeni adreste `Deposit index floor applied on <ağ>` görünür. Taban bir sonraki geri yüklemeye kadar kalabilir (zararsız). Eski kopyada olup geri yüklenende olmayan adresler (adım 1c) izlenmez — onlara gelen geç ödeme mutabakatta da görünmez; o adresler gezginde elle izlenir.

**(c) Gelen ödemeler.** `T_yedek`'ten sonra depozitlere gelen ödemeler veritabanında yoktur. Mutabakat turu (`ReconciliationJob`, 03:00 UTC) depozit bakiyelerini zincirle karşılaştırır ve fark alarmı verir; geri yüklemeden sonra bir tur **hemen** koşulur (adım 7). Zincirde veritabanından **fazla** görünen bakiye (`ethereum-deposit-balance-mismatch`, mutabakat ekranı) bir kayıp gelen ödemedir: işlem geri yüklenen veritabanında durumuna göre el ile ilerletilir ya da iade edilir. **Eksik** fark (zincirde veritabanından az) ise çoğunlukla adım 5'te `FAILED POST_RESTORE_DUPLICATE` ile kapatılmış ama zincirde gerçekten yapılmış bir ödeme/iadedir — kayıp ödeme diye yorumlanmaz, adım 5'teki geri getirmeyle kapanır.

#### Açılış sırası (geri yüklemeden sonra — sırayla, atlamadan)

Sorgular `sqlq` ile (§N.6 adım 4); `OLD` yerine saklanan kopyanın adını yazın.

**1. Backend kapalıyken — eski kopyayla karşılaştırma** (hiçbir iş koşmuyor; satır oluşmuyor):
```sql
-- 1a) T_yedek'ten sonra açılmış zincir satırları (geri yüklenende yok)
SELECT o.Id, o.TransactionId, o.Network, o.Type, o.Status, o.TxHash, o.ToAddress, o.Amount, o.CreatedAt
FROM [OLD].dbo.BlockchainTransactions o
WHERE NOT EXISTS (SELECT 1 FROM Skinora.dbo.BlockchainTransactions r WHERE r.Id = o.Id);
-- 1b) iki tarafta olup durumu ya da hash'i farklı olanlar (ör. geri yüklenen PENDING, eski CONFIRMED)
SELECT r.Id, r.TransactionId, r.Network, r.Type, r.Status AS Restored, o.Status AS Old, o.TxHash
FROM Skinora.dbo.BlockchainTransactions r JOIN [OLD].dbo.BlockchainTransactions o ON o.Id = r.Id
WHERE r.Status <> o.Status OR ISNULL(r.TxHash, '') <> ISNULL(o.TxHash, '');
-- 1c) (b) — tekrar verilecek depozit adresleri
SELECT o.Network, o.HdWalletIndex, o.Address, o.TransactionId, o.CreatedAt
FROM [OLD].dbo.PaymentAddresses o
WHERE NOT EXISTS (SELECT 1 FROM Skinora.dbo.PaymentAddresses r WHERE r.Network = o.Network AND r.HdWalletIndex = o.HdWalletIndex);
```
Çıktıyı saklayın: 1a/1b'deki her işlem "`T_yedek`'ten sonra zincirde parası hareket etmiş" işlemdir. `OLD` yoksa (disk kaybı): sıcak cüzdanların ve depozit adreslerinin `T_yedek`'ten sonraki **giden** transferleri TronScan / Etherscan'den listelenir; Ethereum için ayrıca servis günlüğü (açılışta `ethereum-journal-ack-ahead-of-chain` / `-behind-chain` alarmları, §D).

**2. Kapı kapalı mı?** (hâlâ backend kapalı)
```sql
SELECT [Key], Value, IsConfigured FROM Skinora.dbo.SystemSettings WHERE [Key] = 'outbound.auto_send_enabled';
```
`false` olmalı (satır yoksa ya da okunamazsa kapı kapalı sayılır). **Gönderimi durdurun (T172a, ⚠ PARA)** — hâlâ backend kapalıyken:
```sql
UPDATE Skinora.dbo.SystemSettings SET Value = 'true', UpdatedAt = SYSUTCDATETIME() WHERE [Key] = 'outbound.dispatch_paused';
--   (1 row affected) olmalı. 0 ise yedek T172a migration'ından eskidir: önce migration'ları uygulayın
--   (§N.7 / §K.4 adım 4 deseni — migration satırı 'false' ile ekler), sonra bu UPDATE'i yeniden koşun.
SELECT [Key], Value FROM Skinora.dbo.SystemSettings WHERE [Key] IN ('outbound.auto_send_enabled', 'outbound.dispatch_paused');
```
**Satır yoksa durdurulmuş sayılır** (T172a doğrulama S4-2, öneriyle kaydedildi — ⚠ PARA): migration'sız bir veritabanında `UPDATE` 0 satır etkiler; gönderim işi o hâlde de hiçbir şey göndermez ve her tur `the outbound.dispatch_paused row is missing` uyarısını yazar. Migration satırı `false` ile eklediği için **sıra önemlidir: önce migration, sonra `UPDATE`** — `UPDATE`'ten sonra uygulanan migration satırı `false` ile getirir ve gönderim açılır; bu yüzden `SELECT` her migration'dan sonra yeniden koşulur.
`outbound.dispatch_paused = true` iken gönderim işi **hiçbir** satırı göndermez (ödeme, iade, sweep; her ağ; onaylı ya da değil): satır `PENDING` kalır, deneme hakkı harcanmaz, `FAILED` olmaz; anahtar her satırdan önce yeniden okunur. Onay işi, izleme ve kuyruklama sürer. Bu, imza servislerinin adım 5'te kapatma aracının zincir okuması için **açılabilmesini** sağlar. Değer `false` dışında herhangi bir şeyse (bozuk, boş) ya da satır yoksa durdurulmuş sayılır. **Durdurmanın kapsamadığı:** Ethereum servisi kendi günlüğündeki çözülmemiş, **zaten imzalanmış** işlemleri yeniden yayınlar ve ücretini yükseltir (keeper, `TransferService` `keepAll`) — aynı nonce'la gittiği için ikinci ödeme doğmaz, yalnız gas harcanabilir (T172a doğrulama S4-3); admin'in elle sıcak→soğuk aktarımı (AD39) da durmaz. Durdurma 30 dk'dan uzun açık kalırsa `outbound-dispatch-paused` alarmı (§J.2) çalar — geri yükleme sürdükçe beklenir. Aynı adımda (b)'deki taban `.env.trial`'a yazılır. Kapı `true` ise (geri yüklenen hâl T175'te kapı açıldıktan sonrasından): adım 3'te backend açılır açılmaz, imza servisleri hâlâ kapalıyken, Admin → Ayarlar → `outbound.auto_send_enabled` = `false` (audit'lenir) ve bu sorguyla doğrulayın.

**3. Backend + frontend (+ Redis) açılır; imza servisleri ve tünel KAPALI.** Adım 2'deki durdurma açıkken (T172a) gönderim işi hiçbir satırı denemez; aşağıdaki deneme penceresi yalnız durdurma uygulanmamışsa geçerlidir.
```bash
$TRIAL up -d --wait skinora-redis skinora-backend skinora-frontend skinora-reverse-proxy   # imza servisleri ve tünel YOK
$TRIAL logs skinora-backend | grep "Deposit index floor at start-up"   # (b)'de yazdığınız taban: TRON = <sayı>, ETHEREUM = <sayı>
```
Açılış satırındaki taban (b)'de yazdığınız sayı değilse (ör. `none`) backend'i durdurun ve `.env.trial`'ı düzeltin — o ağda yeni adres verilmeden önce. Backend hiç açılmıyorsa log'da `MinimumNextIndex` hatası arayın (ayraçlı sayı, F1).
Backend imza servisini kesinti sayar: o ağın giden satırları **bekler** (gönderim yok, deneme hakkı harcanmaz — `OutgoingTransferDispatchJob`). **Ama kesinti algılanana kadar değil:** sağlık sinyali kesintiyi ≈3 dk'da (3 başarısız prob, dakikada bir) görür; o pencerede gönderim işi onaylı satırları ve sweep'leri (kapı açıksa onaysızları da) dener, her deneme `TRANSPORT_FAILURE` ile `RetryCount`'u artırır. Para çıkmaz (imza servisi kapalı); TRON'un deneme bütçesi (1/5/15 dk) bu pencerede normalde tükenmez. Tükenirse satır `FAILED` olur ve admin uyarısı gelir — o satır adım 4 listesinde **görünmez**, `Status = 'FAILED'` ile ayrıca bakılır. Kapı `true` ise en temizi adım 2'de backend açılmadan kapıyı SQL ile kapatmaktır (`UPDATE Skinora.dbo.SystemSettings SET Value = 'false' WHERE [Key] = 'outbound.auto_send_enabled'`, denetim notuyla). Süre sayaçları açılışta uzatılır (WP16 yeniden başlatma kurtarması) ve kesintide dondurulur. Admin paneline bu makineden girilir (`http://127.0.0.1:8090`). Dakikalık işler ve outbox ilk turlarında yukarıdaki (a) satırlarını **yeniden açar** — bu beklenir; **en az 5 dakika** bekleyin (bütün dakikalık işler ve outbox en az bir tur koşsun).

**4. Gönderilmeyi bekleyen bütün giden satırlar** (her tür, iki ağ — `OLD`'da olsun olmasın):
```sql
SELECT r.Id, r.TransactionId, r.Network, r.Type, r.Amount, r.ToAddress, r.CreatedAt, r.ApprovedAt,
       CASE WHEN o.Id IS NULL THEN 'YENI' ELSE 'ESKI' END AS Kaynak,
       (SELECT TOP 1 CONCAT(x.Status, ' ', x.TxHash, ' ', x.Id) FROM [OLD].dbo.BlockchainTransactions x
         WHERE x.TransactionId = r.TransactionId AND x.Type = r.Type AND x.Network = r.Network
         ORDER BY x.CreatedAt DESC) AS OldAyniTur
FROM Skinora.dbo.BlockchainTransactions r
LEFT JOIN [OLD].dbo.BlockchainTransactions o ON o.Id = r.Id
WHERE r.Status = 'PENDING'
  AND r.Type IN ('SELLER_PAYOUT', 'BUYER_REFUND', 'EXCESS_REFUND', 'WRONG_TOKEN_REFUND',
                 'INCORRECT_AMOUNT_REFUND', 'LATE_PAYMENT_REFUND', 'SWEEP', 'REFUND_FEE_SWEEP')
ORDER BY r.CreatedAt;
```
`Kaynak = YENI`: geri yüklemeden **sonra** açılmış satır (adım 3'teki işler). `OldAyniTur`: aynı işlemin aynı türdeki satırı eski kopyada (ör. `CONFIRMED <hash> <id>` = o ödeme zaten yapılmış). `OLD` yoksa `LEFT JOIN` ve `OldAyniTur` çıkarılır, her satır zincirle karşılaştırılır.

**5. Karar — satır satır, iki kişi, denetim notu (işlem kimliği, hash, kim, ne zaman):**

**5a. İmza servisleri — gönderim durdurulmuşken (T172a).** Önce adım 2'nin sorgusu: `outbound.dispatch_paused` = `true`. Sonra (tünel kapalı kalır):
```bash
$TRIAL --profile ethereum up -d --wait skinora-blockchain-sidecar skinora-ethereum-sidecar
$TRIAL logs --since 3m skinora-backend | grep "Outgoing transfers are paused"   # her tur — hiçbir şey gönderilmiyor
```
Servisler şimdi backend adına yalnız zincir okur (gönderim işi durdurulmuş); onay işi `DETECTED` satırları bitirir. **İstisna — Ethereum servisinin keeper'ı:** servis açılınca kendi günlüğündeki çözülmemiş, **zaten imzalanmış** işlemleri yeniden yayınlar ve ücret yükseltir; aynı nonce'la gittiği için ikinci ödeme yaratmaz, yalnız gas harcayabilir (T172a doğrulama S4-3).

- **Zincirde gönderilmiş** (`OldAyniTur` `CONFIRMED` ya da gezginde `T_yedek`'ten sonra bu alıcıya bu tutarda transfer var):
  - **Kapatma aracı — iki ağda, iki kişi (AD33–AD37; Admin → Cüzdanlar → ağın "Giden satır kapatma" paneli; T172a, ⚠ PARA):** satır ağın aday listesindedir (`PENDING`, hash'siz). Bir admin zincirdeki işlem kimliğini (TRON: Tronscan'deki 64 onaltılık, `0x`'siz; Ethereum: `0x` + 64) ve gerekçeyi önerir; **farklı** bir admin kimliği yeniden yazarak onaylar. Onay servise sorar ve yalnız şu hâlde geçer: işlem kesinleşmiş ve başarılı (TRON ≥ 20 onay, solidity düğümü; Ethereum `finalized`) **ve** token kontratının, satırın göndereninden (ödemede ağın sıcak cüzdanı, iadede işlemin depozitosu ya da — iki ağda da, TRON'da T220'den beri — sweep sonrası alıcı iadesinde sıcak cüzdan), satırın alıcısına, **tam** tutarda `Transfer` olayı var. Eksik/yanlış kanıt, cevap vermeyen servis → ret (fail-closed). Onaylanan satır hash'i taşır ve `DETECTED` olur — gönderim işi onu bir daha göndermez; onay işi zincirden `CONFIRMED` yapar, ödeme satırı işlemi de tamamlar (`ITEM_DELIVERED → COMPLETED`). Kaydedilmemiş gönderen satıra yazılır (mutabakat ve iade kesinti defteri satırı doğru adresten sayar). **Aynı işlem kimliği ikinci bir satırı kapatamaz** (servis + veritabanı tekil indeksleri). Geri yüklemeden sonra **yeni kimlikle** açılmış (`YENI`) satır da aynı yolla kapanır: zincirdeki ödeme onun alıcısına, onun tutarında yapılmıştır. Ethereum `ESKI` satırı da bu araçla (§D adım 7.4). Araç reddederse (`AMBIGUOUS_ROW_MATCH` — aynı alıcı/token/tutarda iki açık satır, `ROW_TRANSFER_UNRESOLVED`, servis cevap vermiyor) aşağıdaki elle yol.
  - **Elle yol (araç kullanılamıyorsa) — `SELLER_PAYOUT` / `*_REFUND`:** satır kapatılır; gönderim işi yalnız `PENDING` okur, `SellerPayoutQueueJob` ve iade tüketicisi aynı işlemde aynı türde **herhangi bir** satır varken yenisini açmaz:
    ```sql
    BEGIN TRAN;
    UPDATE Skinora.dbo.BlockchainTransactions
       SET Status = 'FAILED',
           ErrorMessage = N'POST_RESTORE_DUPLICATE: zincirde gönderildi <hash> — YENİDEN DENEMEYİN (<tarih>, <iki kişi>)'
     WHERE Id = '<Id>' AND Status = 'PENDING';      -- (1 row affected) olmalı
    COMMIT;
    ```
    `FAILED` satır kendiliğinden `PENDING`'e dönmez, elle de döndürülmez; tek yol iki kişilik yeniden gönderme aracıdır (§S.6) ve o araç `POST_RESTORE_DUPLICATE` notlu satırı belirsiz sayıp reddeder. **Kapatma defterde bir açık bırakır:** mutabakat (`ReconciliationService`) yalnız `CONFIRMED` satırları saydığı için ilgili depozit/sıcak cüzdan **eksik** fark gösterir (bkz. (c)); iade kesinti defteri `FAILED` iadeyi "hiçbir şey taşımadı" sayar (tutulan kesinti toplanmaz); ödeme şikâyeti doğrulayıcısı satırı anomali olarak admin'e gönderir. Açık, satır gerçek ödemenin değerlerine getirilince kapanır — **aynı satır üzerinde güncellenir**, yanına eski satır eklenmez (filtreli tekil indeksler `UQ_BlockchainTransactions_SellerPayout_TransactionId`, `…_BuyerRefund_TransactionId`, `…_Sweep_TransactionId` ikinci satırı reddeder; silip eklemek arada `SellerPayoutQueueJob`'a yeni satır açtırabilir):
    ```sql
    BEGIN TRAN;
    UPDATE r SET r.Status = o.Status, r.TxHash = o.TxHash, r.BlockNumber = o.BlockNumber,
           r.ConfirmationCount = o.ConfirmationCount, r.ConfirmedAt = o.ConfirmedAt,
           r.GasFee = o.GasFee, r.RealizedFeeSun = o.RealizedFeeSun, r.RealizedFeeWei = o.RealizedFeeWei,
           r.RefundFeeRecovered = o.RefundFeeRecovered,
           r.PlatformNetworkCost = o.PlatformNetworkCost, r.PlatformNetworkCostUsdt = o.PlatformNetworkCostUsdt,
           r.ErrorMessage = CONCAT(r.ErrorMessage, N' | eski kopyadan getirildi ', o.Id)
      FROM Skinora.dbo.BlockchainTransactions r JOIN [OLD].dbo.BlockchainTransactions o ON o.Id = '<OLD Id>'
     WHERE r.Id = '<Id>' AND r.Status = 'FAILED' AND o.Status = 'CONFIRMED';   -- (1 row affected) olmalı
    COMMIT;
    ```
    İşlemin kendi durumu (`Transactions`) da eski kopyadakine elle getirilir. Bu yapılana kadar mutabakatta o adres için eksik fark **beklenir**.
    **Araçla geri getirme (T172a — tercih edilen yol, ⚠ PARA):** yukarıdaki SQL yerine aynı iki kişilik araç. `FAILED` + `POST_RESTORE_DUPLICATE` notlu, hash'siz satır ağın aday listesinde "geri yüklemeden sonra elle kapatıldı" işaretiyle görünür; öneri + farklı admin onayı satırı **aynı satır üzerinde** zincirdeki ödemeye getirir (`FAILED → DETECTED → CONFIRMED`; blok, onay sayısı ve gerçek ücret zincirden, gönderen yazılır, ödeme satırında işlem tamamlanır). Eski kopya gerekmez. Not ile başlamayan `FAILED` satırı bu araç kabul etmez: gittiyse §S.5, gitmediyse §S.6. Notlu satırın aslında gitmediği anlaşılırsa sonuç §S.5 ile (`NOT_SENT`) yazılır, sonra §S.6. Sınırlar: `ConfirmedAt` onay anıdır (özgün an değil); TRON depozit gönderiminin platform harcaması (`PlatformNetworkCost`) ölçülmemiş kalır (AD38 `costUnmeasured`).
  - **`SWEEP` / `REFUND_FEE_SWEEP`:** satır eski kopyadaki değerlere getirilir (`Status`, `TxHash`, `ConfirmedAt`, `ConfirmationCount`) — sweep'in `CONFIRMED` olması satıcı ödemesinin ön koşuludur.
- **Zincirde yok** (gönderilmemiş): satır kalır. Onaylıysa (`ApprovedAt` dolu) imza servisi açılınca gider — doğrudur, ödeme hiç yapılmamıştır. Onaysızsa onay kapısının panelinde bekler (adım 8).
- **Karar verilemiyor** (gezgin cevap vermiyor, tutar/adres eşleşmiyor): onaylıysa onay geri alınır — satır kapının arkasında bekler:
  ```sql
  UPDATE Skinora.dbo.BlockchainTransactions SET ApprovedAt = NULL, ApprovedByAdminId = NULL
   WHERE Id = '<Id>' AND Status = 'PENDING';
  ```
  Kapıya takılmayan türdeyse (sweep) işlem EMERGENCY_HOLD'a alınır **ve** satır `FAILED` yapılır (yukarıdaki gibi; hold yalnız yeni satırı durdurur).
- (b) satırları için yeni satış açılmaz (tünel kapalı kalır) — yukarıda.

**6. Son kontrol — gönderimi açmadan hemen önce:** adım 2 sorgusu `auto_send_enabled = false`, `dispatch_paused = true`; adım 4 sorgusu yeniden: her satır ya `Kaynak = ESKI` ve "zincirde yok" diye işaretlenmiş, ya da **onaysız** (kapının arkasında). Adım 5'ten sonra açılan yeni satırlar da onaysızdır — onay verilmedikçe gitmez.

**7. Gönderimi açma, mutabakat turu, tünel:** Admin → Ayarlar → `outbound.dispatch_paused` = `false` (audit'lenir; T172a) — onaylı satırlar ve sweep'ler sonraki turda (≤ 1 dk) gider, onaysızlar kapının arkasında bekler; `outbound-dispatch-paused` alarmı kendiliğinden kapanır.
```bash
$TRIAL --profile ethereum up -d --wait skinora-blockchain-sidecar skinora-ethereum-sidecar skinora-steam-sidecar   # 5a'da açılmadıysa
$TRIAL logs --since 5m skinora-backend | grep -E "wait for an admin approval|picked up"   # onaysızlar bekliyor
```
Ethereum günlük alarmlarını izleyin (§D). Mutabakat turu (c): admin panelinden `reconciliation.schedule_cron`'u geçici olarak `*/10 * * * *` yapın (yeniden başlatmadan uygulanır, §E), ilk tur bitince eski değere döndürün. Fark kalmayınca tünel: `$TRIAL --profile tunnel up -d --wait`.

**8. Onaylar (mutabakattan sonra):** onay kapısının panelinde bekleyen her satır için, onaydan önce işlemin `OLD`'daki ve zincirdeki durumuna bakılır (adım 1 çıktısındaki işlemler özellikle). Kapı, mutabakat bitene kadar açılmaz (`true` yapılmaz).

**9.** Eski kopyayı mutabakat bitince silin (§N.6).

**Prova (düzeltme turu, 2026-10-22):** yukarıdaki senaryo — yedek anından sonra yapılmış bir satıcı ödemesi, geri yüklemeden sonra yeni kimlikle yeniden açılan satır, eski sorguların onu göstermemesi, adım 4'ün göstermesi, kapının ve kapatmanın gönderimi durdurması — gerçek SQL Server'da ölçüldü; ayrıntı T164 raporu "Düzeltme turu".

### N.9 Geri yükleme provası (2026-10-22, bu PC — T164 kabul kriteri)

Ayrı proje `-p skinora-t164` (deneme yayını overlay'i, yani **SQL Server Express 16.0.4250.1**, `EngineEdition` 4), yalnız `skinora-db` + `skinora-db-backup`; ölçüm hızlı olsun diye log aralığı **1 dk**. İlk tam yedek veritabanı **boşken** alındı; 62 migration, test verisi ve bozma sonradan log yedekleriyle geldi — yani geri yükleme şemanın kendisini de loglardan yeniden kurdu.

| Adım | Sonuç |
|---|---|
| 1. Yedek klasörü host'ta (Docker Desktop bind mount) | `Skinora_FULL_20261022T163603Z.bak` (2.936.832 bayt) + dakikada bir `…_LOG_….trn`, hepsi `verified` |
| 2. Migration (§K.4 adım 4) | 62/62, son `20261021121631_T160c_PlatformNetworkCost` |
| 3. Test verisi A (16:57:13Z) | Users 501, UserLoginLogs 2.000, AuditLogs 1.000 (Türkçe karakterli adlar) |
| 4. Test verisi B (16:59:53Z) | Users 601, AuditLogs 1.001, kullanıcı #250 `CompletedTransactionCount` 28 → 1.028 |
| 5. Bozma (17:01:31Z) | `DELETE FROM UserLoginLogs`, `DROP TABLE AuditLogs`, bütün adlar `BOZULDU` |
| 6. `restore Skinora_restored 2026-10-22T17:01:27Z` | 1 tam + 25 log, **5,6 sn**; 32 tablonun **hepsi** (satır sayısı + `CHECKSUM_AGG(BINARY_CHECKSUM(*))`) B ile **birebir aynı**, migration 62, `DBCC CHECKDB` temiz |
| 7. `swap Skinora_restored` | canlı → `Skinora_before_restore_20261022T170436Z` (Users 601, UserLoginLogs 0, AuditLogs yok — bozuk hâli saklandı), geri yüklenen → `Skinora`; `…_postrestore.bak` alındı; 1 dk sonra log zinciri devam etti |
| 8. Volume kaybı: `down -v` | veritabanı volume'ü **silindi**; host klasöründe 31 dosya (23 MB) **kaldı** |
| 9. Boş sunucu (`msdb`'de 0 yedek kaydı) → `restore` + `swap` | `postrestore` tam + 2 log; 32 tablo B ile **aynı** |
| 10. Aynı boş sunucuda point-in-time `restore Skinora_pit 2026-10-22T16:59:31Z` | ilk tam + 23 log; 32 tablo **A ile aynı** (B'nin 100 kullanıcısı ve güncellemesi yok), `DBCC CHECKDB` temiz |
| 11. Alarm (aynı projede backend + Prometheus + Grafana; test ayarı `DataLimitMegabytes=10`, `LogBackupMaxAgeMinutes=1`, yedek konteyneri durduruldu) | metrikler: kullanılan 9.699.328 / sınır 10.485.760 bayt (%92,5), `recovery_model_full` 1; Grafana: **`db-data-size-critical` firing**, **`db-data-size-warning` firing**, **`db-backup-log-stale` firing**, `db-backup-full-stale` normal (tam yedek dakikalar önce) — ayrıntı ve saatler T164 raporunda |
| 12. Temizlik | `down -v --rmi local` — `skinora-t164` konteyner/volume/ağ **0**; prova yedek klasörü silindi; `escrow_*` volume'lerine dokunulmadı |

Aynı akışın veritabanısız hâli CI'da koşar: `scripts/db-backup/db-backup.test.mjs` (takvim, saklama, geri yükleme zinciri, point-in-time, üstüne yazmama, parola argv'de yok) ve `scripts/db-backup/compose-backup.test.mjs` (iki konteyner aynı host klasörünü aynı yolda görüyor; deneme yayını kendi klasöründe ve Express).

**Önerilen tekrar (⚠):** ayda bir, deneme yayınının kendi yedeğinden §N.6 adım 3–4 (`restore Skinora_drill` + `DBCC CHECKDB` + tablo parmak izi), sonra `DROP DATABASE Skinora_drill` — `swap` yapılmaz. Parmak izi için `CHECKSUM_AGG(BINARY_CHECKSUM(*))` **yetmez** (XOR tabanlı: çift sayıda satırda aynı değişiklik toplamı değiştirmez — T164 doğrulamasında 62 satırlık `__EFMigrationsHistory`'de ölçüldü); her tablo için `COUNT_BIG(*)` + `SUM(CAST(BINARY_CHECKSUM(*) AS bigint))` kullanın:
```bash
FP="SET NOCOUNT ON; SELECT CONCAT('SELECT ''', name, ''', COUNT_BIG(*), SUM(CAST(BINARY_CHECKSUM(*) AS bigint)) FROM dbo.[', name, '];') FROM sys.tables WHERE schema_id = 1 ORDER BY name"
for db in Skinora Skinora_drill; do sqlq -d $db -Q "$FP" | sqlq -d $db -i /dev/stdin > fp_$db.txt 2>&1; done
diff fp_Skinora.txt fp_Skinora_drill.txt     # yedekten sonra yazılan tablolar dışında aynı olmalı
```

### N.10 Bilinen sınırlar

- **Geri yükleme sonrası para araçları (T172a; DEFERRED_BACKLOG `PostRestoreChainReconciliationTooling` kapandı):** gönderim durdurma anahtarı, depozit indeks tabanı, iki ağda kapatma aracı ve `FAILED POST_RESTORE_DUPLICATE` satırını geri getirme §N.8'de. Kalan sınırlar (⚠ PARA): araçla getirilen satırın `ConfirmedAt`'i onay anıdır; TRON depozit gönderiminin platform harcaması ölçülmemiş kalır (AD38 `costUnmeasured`); sweep'i yolda olan Ethereum alıcı iadesinin göndereni çözülemez (araç reddeder — sweep kesinleşince yeniden önerilir); durdurma anahtarı admin'in elle sıcak→soğuk aktarımını (AD39) ve Ethereum servisinin zaten imzalanmış işlemleri yeniden yayınlamasını (keeper; aynı nonce, ikinci ödeme yok, gas harcanabilir — S4-3) durdurmaz; aynı alıcı/token/tutarda iki açık satır araçla kapanmaz (`AMBIGUOUS_ROW_MATCH`, elle yol).
- **Yedek ile site aynı makinede.** İkinci kopya (§N.3) elle; unutulursa disk kaybında yedek de gider.
- **Yedeğin yaşı `msdb`'den okunur:** SQL Server'ın "yedek alındı" demesidir; dosyanın sonradan elle silinmesini görmez. `RESTORE VERIFYONLY`'den geçmeyen dosya silinir ama `msdb` kaydı kalır.
- **Saklama yalnız `Skinora` adlı veritabanını** yedekler; `Skinora_before_restore_*` gibi kopyalar yedeklenmez.
- **Geri yüklemeden sonra `msdb`, okunan yedekleri de "alınmış" gösterir:** boş bir sunucuya geri yükleme `msdb.dbo.backupset`'e geri yüklenen yedeklerin satırlarını yazar; yedek yaşı alarmı bir süre o sunucunun hiç almadığı yedekleri görür. Zararsızdır (yaş, yedeğin özgün bitiş anıdır) ve `swap`'ın `postrestore` tam yedeği zinciri hemen yeniler.
- **Kilit konteynerin içindedir:** elle komutlar `$TRIAL exec skinora-db-backup …` ile koşulur (zamanlayıcıyla aynı kilit). `docker compose run` ile açılan ikinci bir konteyner kilidi görmez — kullanmayın. Aynı saniyede iki yedek artık birbirinin üstüne yazmaz (ikincisi bir sonraki saniyeyi bekler).
- **Disk doluluğu için alarm yok** (§N.1 "Disk"): elle, haftalık.
- **§N.8'in sırası T169'un onay kapısına dayanır** (`outbound.auto_send_enabled`); kapı açıksa geri yüklemeden sonra ilk iş kapatılır, kapısı olmayan sürümde imza servisleri açılmaz.

---

## O. Kurulum günü kontrol listesi (T171) — T169 değerleri

Gerçek ağ kurulumunda (T171) ve deneme yayınında (§K) bu liste satır satır doğrulanır. Değerler: 02 §4.2/§8/§21.1, 06 §3.17, `.env.example`. "⚠" = öneriyle kaydedildi; mainnet öncesi sahibe yeniden sorulur.

| # | Kontrol | Beklenen | Nasıl |
|---|---|---|---|
| 1 | **Teslimat süresi 720 dk mı?** | `delivery_timeout_minutes` = **720** | `SELECT Value FROM SystemSettings WHERE [Key]='delivery_timeout_minutes'` → `720`; `.env` / `.env.trial`'da `SKINORA_SETTING_DELIVERY_TIMEOUT_MINUTES=720`. Düşük değer teslim etmiş satıcıyı iptal + kusurla cezalandırır (§A #6); hukuk metni "12 saat" der |
| 2 | En düşük / en yüksek işlem tutarı | 10 / 2900 | `min_transaction_amount`, `max_transaction_amount` |
| 3 | TRON'un kendi en düşük tutarı | 50 | `blockchain.tron.min_transaction_amount_usdt`; sihirbazda 49 $'lık fiyatta TRON devre dışı |
| 4 | Ödeme onay kapısı kapalı | `outbound.auto_send_enabled` = `false` | §M |
| 5 | Yasaklı ülkeler | `IR,KP,CU,MM` | `auth.banned_countries` |
| 6 | Gönderim tavanları (⚠) | TRON + Ethereum: tek 3000 / günlük 9000 | `MAX_SINGLE_TRANSFER_USDT`, `MAX_DAILY_OUTFLOW_USDT`, `ETHEREUM_MAX_SINGLE_TRANSFER_USDT`, `ETHEREUM_MAX_DAILY_OUTFLOW_USDT` (boşsa payout/iade hiç imzalanmaz) |
| 6a | Depozitten iade tavanı — imza servisleri (T172b) | TRON + Ethereum: **100** (sahip kararı 2026-10-23) | `DEPOSIT_REFUND_DAILY_LIMIT_USDT`, `ETHEREUM_DEPOSIT_REFUND_DAILY_LIMIT_USDT` (boşsa hiçbir depozit iadesi imzalanmaz, bekler); backend ayarlarıyla aynı (§D); TRON açılış log'unda `Deposit refund daily limit: active`; volume `skinora-tron-deposit-refunds` bağlı |
| 7 | Ethereum yakıt tavanları (⚠) | 0.001 / 0.02 ETH | `ETHEREUM_FUEL_MAX_SINGLE_ETH`, `ETHEREUM_FUEL_MAX_DAILY_ETH` |
| 8 | Sıcak cüzdan limiti (⚠) | 4000 (aşınca sıcakta ≤ 500 $ kalacak kadar soğuğa) | `hot_wallet_limit` |
| 9 | TRON sıcak TRX alt eşiği (⚠) | 1500 | `hot_wallet.trx_balance_minimum` |
| 10 | Yedek ücretler (⚠) | TRON iade 2.80 (T169a; T172m düzeltmesi — eski satır 2.60 diyordu, seed 50 2.80) / payout 2.25 / ağ ücreti satırı 3.00; Ethereum iade 0.20, payout 0.50, tavan 0.50 | `blockchain.refund_gas_fee_estimate_usdt`, `blockchain.payout_gas_fee_estimate_usdt`, `blockchain.tron.network_fee_fallback_usdt`, `blockchain.ethereum.*` |
| 11 | Fiyat sapma kuralı kapalı (⚠) | `price_deviation_threshold` = 1.0, `STEAM_MARKET_PROVIDER=logging` | §C.1; pilottan sonra yeniden bakılır |
| 12 | Sağlayıcı planları (⚠) | TronGrid ücretsiz (mainnet anahtarı Nile'dan **ayrı hesaptan**); Alchemy Free + Ethereum yedeği (mainnet için canlıya çıkarken seçilir, geçmiş blok okuması önce ölçülür; §J.1 adım 2) | %80 kota alarmı gelirse ya da günde 25'ten fazla TRON satışı olursa TronGrid özel plan; Alchemy %80'i geçerse kullandıkça öde |
| 12b | Üçüncü taraf kimlik bilgileri dosyadan (T171b) | Backend `Third-party credentials loaded … environment path closed`; DB/Redis parolası `file`; Redis/Steam/TRON/Ethereum açılış satırlarında kaynak `file`; `docker inspect`'te parola **0** kez; `.env`'de kalıntı yok | §L.9 "Üçüncü taraf kimlik bilgileri" adım 1–6 |
| 12a | Ortak sırlar dosyadan (T171a) | Backend açılış satırı `environment path closed`; zorunlu dört sır `file`; `.env`'de kalıntı yok | §L.9 adım 3–5; sidecar'larda `internalKeySource` / `webhookSecretSource` = `file` |
| 13 | Yaptırım listesi yüklendi | OFAC SDN "Digital Currency Address – TRX / ETH / USDT" adresleri **API ile** girildi (ekran yok — sahip kararı 2026-10-23) | §O.1: `GET /api/v1/admin/sanctions/addresses?source=OFAC` ile hem `TRON` hem `ETHEREUM` satırları görünmeli |
| 14 | Steam taklidi kapalı (T172d, ⚠ PARA) | Gerçek ağda `SteamSidecar__AllowSimulated` **yok**, `skinora_backend_steam_simulated` = **0**, backend logunda `STEAM_SIMULATION_ACTIVE` yok, `docker-compose.trial.steam-fake.yml` komutta yok | `docker compose … exec skinora-backend printenv SteamSidecar__AllowSimulated` boş; System Overview "Steam taklidi" **KAPALI** (§K.9) |

### O.1 Yaptırım listesi yordamı (öneriyle kaydedildi — ⚠)
- **Kaynak:** OFAC SDN listesi (resmî, ücretsiz: sanctionslist.ofac.treas.gov) — "Digital Currency Address – TRX", "– ETH", "– USDT" alanları.
- **Açılışta:** bu adresler **API çağrısıyla** girilir. Yönetici ekranı **yapılmayacak** (proje sahibi kararı, 2026-10-23); `AdminSanctionsController` uçları (AD22 liste, AD23 ekle, AD24 kaldır) yeterlidir. İzin `MANAGE_SANCTIONS` (`super_admin` bunu taşır).
- **Admin JWT'si nasıl alınır:** admin hesabıyla sitede Steam ile giriş yapın (hesap önce `scripts/bootstrap/README.md` ile süper admin yapılmış ve çıkış+giriş yapılmış olmalı; yoksa yetki token'a girmez). Tarayıcı geliştirici konsolunda `localStorage.getItem("access_token")` değeri JWT'dir. **Ömrü 15 dakikadır** (`AccessTokenExpiryMinutes`); süresi dolarsa sayfayı yenileyip yeniden okuyun. Token'ı dosyaya, sohbete ya da komut geçmişine kalıcı yazmayın; kabukta `export TOKEN='...'` ile oturumluk tutun.
- **Adres ekleme (bir adres bir çağrı):**
  ```bash
  curl -sS -X POST "https://<ALAN_ADI>/api/v1/admin/sanctions/addresses" \
    -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
    -d '{"address":"<ADRES>","network":"TRON","source":"OFAC","reason":"OFAC SDN <YYYY-MM-DD>, <listedeki kimlik/ad>"}'
  ```
  - `network`: `TRON` ya da `ETHEREUM` (boşsa `TRON` sayılır — Ethereum adresinde **mutlaka** `ETHEREUM` yazın; yanlış ağ `INVALID_WALLET_ADDRESS` verir). Ethereum'da karışık harfli adres EIP-55 sağlama toplamına uymalıdır; tamamı küçük harfli adres kabul edilir.
  - `source`: `OFAC` (açılışta hep bu; `EU`, `UN`, `MANUAL` de geçerli). `reason`: en çok 500 karakter — hangi liste/tarih ve listedeki kayıt; denetimde "neden bu adres" sorusunun cevabı budur.
  - Cevap: `201` ve eklenen satır. `409` (`SANCTIONS_ADDRESS_ALREADY_LISTED`) aynı ağda aynı aktif adres zaten var demektir, sorun değil: tarama yeniden çalışmış ve tamamlanmıştır (T177). **`500` alırsanız aynı isteği yineleyin:** adres listeye girmiş ama bazı sahiplerinin işaretlenmesi yarıda kalmış olabilir (log `SANCTIONS SCAN INCOMPLETE`, kullanıcı kimlikleri `SANCTIONS SCAN` satırlarında); `409` gelince tarama bitmiştir. **Listedeki bir adresi gereksiz yere yeniden göndermeyin:** tarama, adresi hâlâ taşıyan kullanıcıyı yeniden işaretler ve elle kaldırılmış dondurmayı geri getirir; aylık gözden geçirmede yalnız listede olmayan adresleri gönderin ("Kontrol" ile karşılaştırın). `400` doğrulama ya da adres hatası; `401`/`403` token süresi dolmuş ya da `MANAGE_SANCTIONS` yok.
  - Yazma uçlarında hız sınırı vardır (`admin-write`); çok adres varsa betikle ve aralıklı gönderin. Her ekleme audit log'a yazılır.
- **Kontrol:** `curl -sS -H "Authorization: Bearer $TOKEN" "https://<ALAN_ADI>/api/v1/admin/sanctions/addresses?source=OFAC&network=TRON&pageSize=100"` (sonra `ETHEREUM`; sayfa en çok 100 satır, fazlası için `&page=2`…) — sayılar kaynak listedeki adet ile aynı olmalı. Yanlış girileni kaldırmak: `DELETE /api/v1/admin/sanctions/addresses/<id>` (pasife alır, satır silinmez).
- **Takvim:** ayda bir ve OFAC her güncelleme duyurduğunda gözden geçirilir; sorumlu kişi admin (bugün proje sahibi). Otomatik besleme açılıştan sonra ayrı görev (`sanctions-expansion`, DEFERRED_BACKLOG ⚪). Ethereum'da USDT kontratının kendi kara liste kontrolü (`isBlackListed`, T152) ek katmandır.

### O.2 KMS/HSM (karar yok)
Anahtarların donanım güvenlik modülüne taşınma eşiği **kararlaştırılmadı** — pilot (T173) sonrası proje sahibine sorulacak (T169, 2026-10-21). O zamana kadar tohum ve imza anahtarları Docker secret + çevrimdışı yedekte (T163) yazılım anahtarı olarak durur (DEFERRED_BACKLOG `SigningSecretsInPlainEnv`).

### O.3 Hukuk metinlerini taslaktan çıkarma (T229)

Sahip kararı (2026-12-31): şirket adı şimdilik yazılmaz. Metinlerin şirket bilgisi istemeyen hâli hazırdır ama **yayında değildir**; sayfalar "TASLAK" uyarısıyla durur. Yayına tek ayar alır ve yalnız **proje sahibinin açık onayıyla** değiştirilir.

1. Sahip değişen cümleleri okur: [T229 raporu](TASK_REPORTS/T229_REPORT.md), "Hukuk metni: anlamı değişen cümleler".
2. Onay yazılı gelince `frontend/src/lib/legal/operator.ts` içinde `LEGAL_TEXT_APPROVED` = `true`, `LEGAL_TEXT_DATE` = yayın günü. Sayfanın taslak olduğunu sınayan üç test (`legal.test.tsx`) aynı değişiklikte güncellenir.
3. **Yeniden onay istenecek mi?** Kullanıcıya sözleşmeyi yeniden onaylatan sürüm numarası `NEXT_PUBLIC_TOS_VERSION`'dır (bugün `1.0`). Bu değer frontend derlemesine **geçirilmiyor**; `.env`'e yazmak işe yaramaz. Yükseltilecekse önce `frontend/Dockerfile` ve `docker-compose.yml`'e derleme değeri olarak eklenir.
4. Destek adresi çalışmadan yayınlanmaz (§P.2a): kalan tek iletişim yolu odur.
5. Kontrol, dört dilde: sözleşme, gizlilik ve yardım sayfalarında ve ödeme ekranında "TASLAK" ve "şirket bilgisi eklenecek" yazmamalı.

Şirket bilgisi sonradan gelirse aynı dosyadaki `OPERATOR_INFO` doldurulur; işletmeci cümleleri kendiliğinden geri gelir, bu ayarın değeri artık önemsizdir.

---

## P. Bildirim kanalları, para alarmları ve dış izleme (T165)

> **Proje sahibi kararı 2026-10-21:** canlıda **e-posta (Resend) + Telegram botu açık, Discord kapalı**. Resend hesabı ve Telegram botu henüz açılmadı; anahtarlar sonra güvenli yoldan gelir. Kod ve yapılandırma, anahtarlar `.env.trial`'a yazılıp backend yeniden başlatılınca açılacak biçimde hazırdır; gerçek gönderim provası T172'dedir. Webhook adresleri (`https://<alan-adı>/api/v1/webhooks/…`) alan adı ve tünel (T162) bağlanınca çalışır.

### P.1 Kanalların durumu

Her kanalın (`Resend__Provider`, `Telegram__Provider`, `Discord__Provider`) dört hâli vardır; backend açılışta bir kez karar verir:

| Durum | Ne zaman | Davranış |
|---|---|---|
| `stub` | `Provider=logging` (geliştirme, CI) | Mesaj yalnız loga yazılır, "gönderildi" sayılır. Geliştirme stack'inin varsayılanı |
| `live` | gerçek sağlayıcı + bütün sırlar dolu ve biçimi doğru | Gerçek gönderim |
| `disabled` | `Provider=disabled` | Kanal kapalı: kullanıcıya bağlama seçeneği gösterilmez (Discord satırı hiç görünmez), teslimat satırı açılmaz |
| `misconfigured` | gerçek sağlayıcı seçili ama bir sır boş, yer tutucu (`your_…`, `REPLACE_IN_ENV`) ya da biçimi yanlış | **Kapalı gibi davranır** (bağlama / doğrulama uçları 409 `CHANNEL_UNAVAILABLE`, arayüzde "şu an kullanılamıyor", teslimat yok) + backend açılış logunda **hata satırı** (eksik anahtarların **adları**, değerleri asla) + `notification-channel-misconfigured` alarmı. Site çalışmaya devam eder |

**Deneme yayını overlay'i** (`docker-compose.trial.yml`) üretim seçimini **zorlar**: `Resend__Provider=resend`, `Telegram__Provider=telegram`, `Discord__Provider=disabled` — `.env.trial` ne derse desin. Anahtarlar gelmeden açılan deneme yayınında e-posta ve Telegram `misconfigured` görünür; bu beklenen durumdur. Açılış logunda kontrol:

```bash
$TRIAL logs skinora-backend | grep "Notification channel"
# Notification channel EMAIL: MISCONFIGURED (provider resend) — … Resend:ApiKey (missing), Resend:WebhookSigningSecret (missing) …
# Notification channel TELEGRAM: LIVE (provider telegram).
# Notification channel DISCORD: DISABLED (provider disabled) …
```

Sırlar T171a'dan beri Docker secret **dosyasıdır** (§L.9): `secrets/trial/resend_api_key.txt`, `resend_webhook_signing_secret.txt`, `telegram_bot_token.txt`, `telegram_webhook_secret_token.txt`, `grafana_smtp_password.txt`, `heartbeat_url.txt` — `.env.trial`'a yazılmaz. Dosyayı yazdıktan sonra ilgili servisi yeniden oluşturun (`$TRIAL up -d --force-recreate <servis>`).

### P.2 E-posta — Resend (sahibin adımları)

Ayrıntı ve DNS tablosu: [RESEND_SETUP.md](INTEGRATION_RUNBOOKS/RESEND_SETUP.md). Sıra:

1. resend.com'da hesap aç (ücretsiz plan: ayda 3.000, **günde 100** e-posta, 1 webhook ucu — resend.com/pricing, 2026-10-23).
2. **Domains → Add domain** → alan adı (`getskinora.com`). Verilen DKIM/SPF/Return-Path kayıtlarını Cloudflare DNS'e ekle, "Verify" yeşil olana kadar bekle (RESEND_SETUP §2).
3. **API Keys → Create** → izin **Sending access**, alan adına kısıtlı → backend anahtarı → `secrets/trial/resend_api_key.txt` (`re_…`, tek satır).
4. **API Keys → Create** (ikinci, yine Sending access) → **Grafana** anahtarı → `secrets/trial/grafana_smtp_password.txt` (`re_…`). Ayrı anahtar: biri sızarsa ya da iptal edilirse diğer yol çalışmaya devam eder (öneriyle kaydedildi — ⚠ GÜVENLİK).
5. **Webhooks → Add endpoint** → `https://<alan-adı>/api/v1/webhooks/resend`, olaylar `email.bounced`, `email.complained`, `email.delivery_delayed`, `email.failed`, `email.suppressed` → signing secret → `secrets/trial/resend_webhook_signing_secret.txt` (`whsec_…`, önek dahil).
6. `.env.trial`: `RESEND_FROM_ADDRESS="Skinora <noreply@<alan-adı>>"`, `GRAFANA_SMTP_FROM_ADDRESS=alerts@<alan-adı>`, `ALERT_EMAIL_TO=<sahibin alarm adresi>`.
7. `$TRIAL up -d --wait skinora-backend skinora-grafana` → log `Notification channel EMAIL: LIVE`.

> **Not (T165 bulgusu):** Resend, `User-Agent` başlığı olmayan her isteği anahtar geçerli olsa da **403** ile reddeder (resend.com/docs/knowledge-base/403-error-1010). .NET `HttpClient` bu başlığı kendiliğinden göndermez; T165'ten önce üretimdeki her e-posta kalıcı hata alacaktı. İstemci artık `User-Agent: Skinora/1.0` gönderir (testli). `curl` başlığı kendisi eklediği için elle duman testi bunu göstermez.

**Grafana e-postası:** Grafana kendi SMTP istemcisiyle Resend SMTP'sine bağlanır — `smtp.resend.com:587`, STARTTLS zorunlu, kullanıcı `resend`, parola = Grafana'nın Resend anahtarı (resend.com/docs/send-with-smtp). Taban dosyada kapalı, deneme yayınında açık (`GF_SMTP_ENABLED=true`); parola boşken e-posta entegrasyonları gönderim anında hata loglar, Telegram yine çalışır. Seçim gerekçesi: Grafana'nın e-posta için tek yolu SMTP'dir; ikinci bir sağlayıcı açmak yerine aynı Resend hesabı kullanılır (öneriyle kaydedildi — ⚠).

### P.2a Destek adresi — gelen postanın yönlendirilmesi (sahibin adımları, T229)

Site her yerde tek bir destek adresi gösterir (`frontend/src/lib/legal/operator.ts`, `SUPPORT_EMAIL`; başka yerde yazılırsa test düşer). Resend yalnız **gönderir**: aşağıdaki adımlar yapılmadan bu adrese yazan kullanıcının postası kimseye ulaşmaz. Kişisel adres repoya, `.env`'e ya da belgeye **yazılmaz**; yalnız Cloudflare hesabında durur.

1. Cloudflare → **Compute → Email Service → Email Routing → Onboard Domain** → `<alan-adı>`. Önerilen DNS kayıtlarını (MX, SPF ve DKIM için TXT) inceleyin → **Done**.
   - Kayıtlar **kök** alan adına gelir; Resend'inkiler `send.` ve `resend._domainkey.` altındadır, **silinmez**.
   - Kökte zaten bir SPF kaydı (`v=spf1 …`) varsa ikincisi eklenmez, iki değer tek kayıtta birleştirilir: kökte iki SPF kaydı geçersizdir.
   - Başka sağlayıcının MX kaydı var diye reddederse (hata 2008) **durun**, Resend'in `send.` kaydını silmeyin. Bu hatanın alt alandaki kayıt için de çıkıp çıkmadığı bilinmiyor.
2. **Destination Addresses** → postanın gideceği kişisel adres → gelen kutusundaki **Verify email address** bağlantısı.
3. **Routing Rules → Create routing rule**: `support` → **Send to an email** → 2. adımdaki adres → **Save**.
4. DNS 5–15 dakikada, en geç 24 saatte yayılır: `dig +short mx <alan-adı>` Cloudflare sunucularını göstermeli.

**Deneme adımı:**

1. Hedef adresten **farklı** bir hesaptan destek adresine yazın (aynı hesaptan yazılan posta görünmeyebilir). Birkaç dakikada gelmeli; gelmediyse istenmeyen klasörüne ve Cloudflare'deki Email Routing kaydına bakın.
2. Sitedeki bir "destek" düğmesine basın: açılan postada alıcı aynı adres olmalı.
3. Resend'in bozulmadığını görün: siteden bir doğrulama e-postası isteyin, gelmeli.

**Cevap yazarken:** yönlendirme yalnız gelen postadır. Kişisel kutudan "Yanıtla" denirse kullanıcı **kişisel adresi görür**. Destek adresinden cevap için posta programına "farklı gönder" hesabı eklenir: sunucu `smtp.resend.com`, kapı `587` (STARTTLS), kullanıcı `resend`, parola ayrı bir Resend anahtarı (**Sending access**, alan adına kısıtlı). Ayarlayana kadar cevap yazmayın.

**Doğrulanmadı:** adımlar Cloudflare'in belgesinden yazıldı (2027-01-01), hesapta denenmedi.

### P.3 Telegram botu (sahibin adımları)

Ayrıntı: [TELEGRAM_SETUP.md](INTEGRATION_RUNBOOKS/TELEGRAM_SETUP.md). **Tek bot iki iş görür** (öneriyle kaydedildi — ⚠): backend kullanıcıların (ve adminlerin) bildirimlerini DM ile gönderir, Grafana operatör alarmlarını `TELEGRAM_CHAT_ID`'ye gönderir.

1. Telegram'da `@BotFather` → `/newbot` → ad + kullanıcı adı (ör. `SkinoraBot`; alınmışsa başka) → token → `secrets/trial/telegram_bot_token.txt`; `.env.trial`: `TELEGRAM_BOT_USERNAME=<@ olmadan kullanıcı adı>`. `/setjoingroups` → Disable.
2. Webhook sırrı üret: `openssl rand -hex 32 > secrets/trial/telegram_webhook_secret_token.txt`.
3. **Sohbet kimliği (webhook kurulmadan önce):** kendi Telegram hesabınla bota `/start` yaz, sonra
   ```bash
   curl -s "https://api.telegram.org/bot$(cat secrets/trial/telegram_bot_token.txt)/getUpdates" | grep -o '"chat":{"id":-\?[0-9]*'
   ```
   → `.env.trial`: `TELEGRAM_CHAT_ID=<sayı>`. (Webhook kurulduktan sonra `getUpdates` 409 verir; sıra önemli. Bir alarm grubu istenirse botu gruba ekleyip aynı yolla grubun negatif kimliği alınır — bu durumda `/setjoingroups` Enable kalmalı.)
4. `$TRIAL up -d --wait skinora-backend skinora-grafana-provisioning skinora-grafana` → log `Notification channel TELEGRAM: LIVE`.
5. Alan adı + tünel bağlıysa webhook'u kur (TELEGRAM_SETUP §4): `url=https://<alan-adı>/api/v1/webhooks/telegram`, `secret_token=<secrets/trial/telegram_webhook_secret_token.txt içeriği>`, `allowed_updates=["message"]`, `drop_pending_updates=true`. `getWebhookInfo` → `pending_update_count: 0`, `last_error_date` yok.
6. Admin hesabın sitede **Ayarlar → Bağlı hesaplar → Telegram → Bağla** ile bota bağlanır; ayrıca **Bildirimler → E-posta** adresini doğrular. Böylece panelin admin bildirimleri (para alarmları dahil) admin'in kendi Telegram'ına ve e-postasına da gelir.

> **Token loglara yazılmaz (T165, ⚠ GÜVENLİK):** Bot API token'ı istek yolunda taşır (`/bot<token>/sendMessage`). `IHttpClientFactory`'nin varsayılan kayıt işleyicileri bu URL'yi Information seviyesinde loga (ve Loki'ye) yazardı — logu okuyan botu ele geçirirdi. Telegram istemcisinin varsayılan logları kaldırıldı (`TelegramTransportRegistration`, testte "varsayılan kayıt token'ı loglar / bizimki loglamaz" karşılaştırmasıyla).

**Discord** üretimde kapalıdır (`Discord__Provider=disabled`): kullanıcı ayarlarında bağlama seçeneği görünmez, uçlar 409 döner, bildirim gitmez. Açmak sahibin kararıdır; adımlar [DISCORD_SETUP.md](INTEGRATION_RUNBOOKS/DISCORD_SETUP.md).

### P.4 Para alarmları ve kanal eşlemesi

**"Para alarmı"** = zincir / sweep / payout / iade / cüzdan / ücret ile ilgili her alarm. İki bağımsız yolla panel dışına çıkar:

1. **Grafana yolu (operatöre):** `category: money` etiketli her kural, önem derecesi ne olursa olsun **önce** `money-alarm` contact point'ine gider: **Telegram (`TELEGRAM_CHAT_ID`) + e-posta (`ALERT_EMAIL_TO`) birlikte**. İlk bildirim ~10 sn içinde, sürdükçe **4 saatte bir** hatırlatma, bitince "resolved" (policies.yml). **T172m (backlog `AlertNoiseTelegramVolume`):** her alarm örneği (kural + ağ + diğer etiketler) kendi grubudur (`group_by: ['...']`); grup eskisi gibi 5 dk'da bir gönderilir (`group_interval: 5m`). Sonuç: yeni örnek yeni gruptur, 10 sn'de gider (eskiden aynı adlı açık bir grubun 5 dk'lık sırasını bekleyebiliyordu); aynı anda açılan iki ağ (TRON + ETHEREUM) iki ayrı mesajdır. Mesaj sayısı bununla azalmaz. **Operatör kuralı (⚠ PARA, T172m'den önce de böyleydi):** bir alarm ancak "ÇÖZÜLDÜ" gelince bitmiştir. Kapanan bir alarm grubun bir sonraki 5 dk'lık sırasından önce yeniden açılırsa ne "ÇÖZÜLDÜ" ne yeni "PARA ALARMI" gider; sonraki mesaj 4 saatlik hatırlatmadır. Para alarmının etiketleri olayları ayırt etmez (ör. onay bekleyen ödeme alarmı ağ başına tektir), bu yeniden açılış **yeni bir olay** olabilir: ödeme #1'i onayladıktan sonra ~7 dk (tahmin) içinde (kural dakikada bir çalışır, sonra en çok 5 dk'lık sıra) "ÇÖZÜLDÜ" gelmediyse admin panelinde onay bekleyen başka satır var mı bak. 30 dk'lık aralık denendi ve geri alındı: bu pencereyi 30 dk'ya çıkarıp ikinci olayı 4 saate kadar duyurmuyordu (T172m doğrulaması tur 1, S2-1); test para rotasında `group_interval` ≤ 5 dk'yı bağlar. "ÇÖZÜLDÜ"den sonraki 15 dk içinde (Grafana `resolved_alert_retention` varsayılanı) yeniden açılan alarm da en çok 5 dk bekleyebilir (tahmin, ölçülmedi; T172m'den önce de aynı). Kuralların `for:` süreleri ve eşikleri değişmedi. Provisioning değiştiği için kurulumda `skinora-grafana` **yeniden başlatılır** — `up -d --build` yetmez (§G.5 "Grafana'nın ölü alarmları", backlog `GrafanaProvisioningRestartCoupling`); kontrol (admin girişiyle): `GET /api/v1/provisioning/policies` cevabında `category = money` rotası `"group_by":["..."]` ve `"group_interval":"5m"` taşır. Para dışı kritik alarmlar eskisi gibi: Telegram saatte bir + e-posta 4 saatte bir; uyarılar Telegram 4 saatte bir.
2. **Backend yolu (adminlere):** para ile ilgili admin bildirimleri (aşağıda) her admin'in panel gelen kutusuna **ve** admin'in kendi bağladığı e-posta / Telegram kanalına gider (P.3 adım 6). Aynı olaylar ayrıca `skinora_backend_admin_money_alarm_last_seconds{kind}` yayımlar ve `admin-money-alarm-raised` kuralı onları 1. yola da taşır — hiçbir admin kanal bağlamamış olsa bile.
3. **Platform kesintisi bildirimi (`ADMIN_PLATFORM_OUTAGE`, T172n — sahip kararı 2026-12-14: "Sunucununki kapansın"):** backend sağlık probunun DEGRADED / RECOVERED bildirimi **ağ bileşenlerinde (TRON, Ethereum) admin'in Telegram ve e-postasına gitmez**; aynı geçişi 1. yoldaki para alarmı `blockchain-service-degraded` operatöre taşır (probun kendi kesinti durumu, `for: 0s`; RECOVERED'ın karşılığı "ÇÖZÜLDÜ"). Panel gelen kutusu, açık paneldeki anlık bildirim, `PLATFORM_OUTAGE_DETECTED` denetim kaydı ve donma/çözülme değişmedi. Kısa TRON kesintisi: T172n'den önce 4 Telegram mesajı (iki backend + iki Grafana), sonra 2 (tahmin — hesap, ölçülmedi). **Steam kesintisi bütün kanallara gitmeye devam eder:** Grafana'da probun Steam durumunu okuyan kural yok (`steam-sidecar-down` yalnız servis kazınamazsa çalar; Steam Web API / Community erişilemezken susar). **Sınır:** Grafana ya da Prometheus düşükken ağ kesintisi Telegram/e-postaya hiç gelmez, yalnız panelde görünür; bunu `grafana-alerting-unavailable` ve dış heartbeat (P.5) duyurur. **Bilinen sınır — kısa kesinti (⚠ PARA, sahip kararı 2026-12-15: "Kabul, belgeye yaz"; T172n doğrulama S4-1):** yalnız ~1 prob aralığı süren kesinti (DEGRADED'den bir prob sonra RECOVERED) Grafana'nın dakikalık değerlendirmesine hiç düşmeyebilir; o zaman ne "PARA ALARMI" ne "ÇÖZÜLDÜ" gelir. Neden: gösterge 1 penceresi başarısız prob turunun bitişinden sağlıklı turun bitişine kadardır; başarısız tur daha uzun sürdüğü için (provada ~4,0 sn / sağlıklı ~0,8 sn) pencere 60 sn'nin altına iner (~56,8 sn), kural dakikada bir anlık değer okur. Kaçırma olasılığı ≈ (başarısız − sağlıklı süre) / 60 sn ≈ %5 (tahmin, ölçülmedi); fazlar yeniden başlatmaya kadar sabit kaldığı için kötü hizalı bir kurulumda bu tip kesintilerin çoğu kaçabilir (provada 7/7 kısa kesinti Grafana'dan da geldi). Para etkisi: ~1 dk otomatik donma ve kendiliğinden çözülme; olay panel gelen kutusunda ve `PLATFORM_OUTAGE_DETECTED` denetim kaydında kalır. Grafana kuralı bu yüzden değiştirilmedi (sahip kararı). **Grafana'nın kendi gönderim hatası izlenmez:** Grafana ayakta ama Telegram/e-postaya gönderemiyorsa (ör. bot belirteci geçersiz) bunu duyuran kural yok; bu bütün para alarmları için ve T172n'den beri ağ kesintisi için de tek yoldur (backlog `GrafanaNotificationDeliveryFailureAlert`). Kurulum yalnız backend imajıdır; Grafana provisioning değişmedi, Grafana yeniden başlatılmaz.

| Alarm | Kaynak | Yol |
|---|---|---|
| `outbound-awaiting-approval` — onay kapısında bekleyen ödeme/iade (T169, §M); satıcı ödemesi gitmiş olabileceği için bekletilen iade (T172t, §M.5) | dispatch işi her dakika ağ başına sayar | Grafana (uyarı, para): bekleme başlayınca bir kez, 4 sa'te bir hatırlatma, hepsi onaylanınca "resolved" |
| `hot-wallet-threshold-breached` — sıcak cüzdan limiti aşıldı (T170: TRON **ve** Ethereum) / TRX tabanının altında (TRON) | T77 izleyicisi (T170: ağ başına) | Grafana (uyarı, para). Önceden yalnız AuditLog + açık paneldeki SignalR bandı vardı |
| `admin-money-alarm-raised` — payout/iade/sweep denemeleri tükendi (FAILED), iade yapılamadı, satıcı ödemesi ertelendi, park edilmiş settlement | backend admin olayları | Grafana (kritik, para) + panel + admin kanalları |
| `admin-money-alarm-raised`, `kind="blockchain.service-wrong-network"` — bir zincir servisinin adresinde başka ağın servisi cevap verdi (T198) | backend'in zincir servisi istemcisi | Yalnız Grafana (kritik, para); admin bildirimi yoktur. Cevap kullanılmadı, siparişler ve ödemeler bekler. Yapılacak: backend'in o ağa ait servis adresi ayarını (`…:BaseUrl`; tam adı backend log'unda) düzeltip backend'i yeniden başlatın |
| `admin-money-alarm-raised`, `kind="tron-hot-wallet-mismatch"` — TRON imza servisi backend'in beklediğinden başka bir sıcak cüzdanla çalışıyor (T226, §C.3) | backend: gönderim işi | Yalnız Grafana (kritik, para); admin bildirimi yoktur. TRON ödeme ve iadeleri imzalanmadan bekler |
| `tron-incoming-transfer-held` — TRON'da gelen bir transfer index'i öğrenilene kadar bekletiliyor (T220, §M.5) | TRON servisi, `skinora_blockchain_incoming_transfer_held_total` | Grafana (uyarı, para); transfer kaydedildikten sonra iki saat içinde söner |
| `admin-money-alarm-raised`, `kind="admin.no-active-recipient"` — bir yönetici bildirimi ya da yükseltilen ödeme sorunu için açık ve askıda olmayan yönetici yok (T228) | backend: yönetici alıcısı seçimi | Yalnız Grafana (kritik, para). Yapılacak: bir yönetici ata ya da askısını kaldır. Sonra backend günlüğünde `no admin recipients` satırlarındaki olaylara bak: o bildirimler sonradan gönderilmez |
| `admin-money-alarm-raised`, `kind="incoming-transfer-index-unresolved"` / `kind="refund-waits-for-sweep"` (T220, §M.5) | backend: gelen transfer kaydı / gönderim işi | Yalnız Grafana (kritik, para); admin bildirimi yoktur |
| `ethereum-monitor-refused-events` — gelen transferin bildirimi kabul edilmedi (T198, §J.2) | Ethereum servisi, `skinora_ethereum_monitor_refused_events{token_class}` | Grafana (kritik, para); servis yeniden başlayana kadar 4 sa'te bir hatırlatma |
| `reconciliation-mismatch` — günlük mutabakat defter ile zincir arasında uyuşmazlık buldu (ağ + kapsam: deposit / sıcak / soğuk; tolerans sıfır, 05 §3.3) | mutabakat turu, `skinora_backend_reconciliation_mismatches{network,scope}` | Grafana (kritik, para): ilk tur bir kez, 4 sa'te bir hatırlatma, aynı kapsamın sonraki dengeli turunda "çözüldü" + her admin'e `ADMIN_RECONCILIATION_MISMATCH` (gelen kutusu + kanalları, her uyuşmazlıklı turda). Ayrıntı (beklenen, gerçek, fark, blok) paneldeki `RECONCILIATION_MISMATCH` denetim kayıtlarında; açıklanana kadar o ağda ödeme onaylanmaz. Önceden yalnız AuditLog + açık paneldeki SignalR bandıydı (T165 düzeltme turu). **T172c (⚠ PARA):** T172c'den önceki sürüm onaylı satıcı ödemelerini sıcak cüzdan çıkışı saymıyordu — ilk ödemeden sonra sıcak cüzdan kapsamında, gerçek bakiye beklenenden ödeme toplamı kadar **az** görünen yanlış uyuşmazlık. T172c'li sürümle göndereni boş eski ödemeler de kendi ağında sayılır; o fark sürümden sonraki ilk turda kendiliğinden kapanır (veri düzeltmesi yok). Fark ödeme toplamına eşit değilse gerçek uyuşmazlıktır. **T172f (⚠ PARA):** T172f'den önceki sürüm depozitten çıkan iadeleri (`BUYER_REFUND`, `EXCESS_REFUND`, `WRONG_TOKEN_REFUND`, `LATE_PAYMENT_REFUND`, `INCORRECT_AMOUNT_REFUND`) depozit çıkışı saymıyor (iade satırında `PaymentAddressId` NULL), geç ödeme ile yanlış token satırını `DETECTED`'da bırakıp hiç saymıyor, spam satırlarını (Ethereum'da yerel ETH'nin `0xff…fe` günlüğü dahil) USDT beklentisine katıyordu — iade görmüş her depozit her gece deposit kapsamında yanlış uyuşmazlık verirdi (beklenen > 0 iken zincir 0; geç ödemede beklenen negatif). T172f'li sürüm çıkışı göndereniyle (aynı ağda `FromAddress` = depozit) bağlar, satırı zincirdeki token'ına sayar; eski `DETECTED` geç ödeme / yanlış token satırlarını migration `T172f_FinalInboundConfirmed` (yalnız veri, şema yok) `CONFIRMED` yapar. **Migration'dan önce** dokunacağı satırları say (salt okur; sorgunun `FROM … WHERE` kısmı migration'daki `SelectionSql` sabitinin elle kopyasıdır — ikisini bağlayan test yok, migration değişirse bu satır da aynı tutulmalı): `SELECT bt.Id, bt.Network, bt.Type, bt.Amount, bt.CreatedAt, t.CancelledAt FROM BlockchainTransactions bt INNER JOIN Transactions t ON t.Id = bt.TransactionId WHERE bt.Status = 'DETECTED' AND bt.TxHash IS NOT NULL AND bt.PaymentAddressId IS NOT NULL AND (bt.Type = 'WRONG_TOKEN_INCOMING' OR (bt.Type = 'BUYER_PAYMENT' AND t.CancelledAt IS NOT NULL AND bt.CreatedAt >= t.CancelledAt));` — deneme yayını DB'sinde beklenen: iki geç ödeme (`TASUAP…` 62,05 TRON, `0x525b…` 10,20 Ethereum) + varsa yanlış token satırları; başka satır çıkarsa durup incele. Sürümden sonraki ilk tur o depozitlerde dengeli olmalı; kalan fark gerçek uyuşmazlıktır. İptalden **önce** kaydedilip onayı hiç gelmemiş `DETECTED` ödemeye dokunulmaz (zincirde olup olmadığı bilinmez — mutabakat onu gösterirse doğru sinyaldir). **T172k (⚠ PARA):** T172k'den önceki sürüm hiç TRX almamış (TRON'da aktive olmamış) adresin token bakiyesini **0** okuyordu — TronGrid `GET /v1/accounts/{adres}` böyle bir adres için `data: []` döner ve servis bunu "her token 0" sayıyordu. Süpürülmeyi bekleyen her TRON depoziti deposit kapsamında yanlış uyuşmazlık verirdi (gerçek 0, fark = −beklenen; deneme yayınında S18 depoziti 2026-12-07'den beri). T172k'li sürüm listede olmayan izinli token'ı kontratın `balanceOf`'u ile okur (05 §3.3); TronGrid hata ya da 429 verirse, cevap beklenmedik biçimdeyse sıfır yazılmaz, tur düşer (`reconciliation-network-failed`). Kurulumdan sonraki ilk tur bu depozitlerde dengeli olmalı; fark sürerse gerçek uyuşmazlıktır. TRON bakiye isteği artık 10 adreslik parçalarla gider (aktive olmamış adres iki TronGrid gidiş-dönüşü) |
| `reconciliation-overdue` — bir ağın günlük mutabakatı zamanında başarıyla bitmedi (T229, §J.2) | `skinora_backend_reconciliation_last_success_timestamp_seconds{network}`, `skinora_backend_reconciliation_schedule_gap_seconds` | Yalnız Grafana (uyarı, para): takvimin en uzun aralığı + 2 saat geçip 15 dakika öyle kalınca, 4 sa'te bir hatırlatma, sonraki başarılı turda "resolved" |
| `deposit-refund-daily-limit-held` — depozitten iade ağın 24 saatlik tavanına takıldı, bekliyor (T169a, §M.4) | gönderim işi, `skinora_backend_deposit_refund_limit_held_rows{network}` | Grafana (uyarı, **para** — T165 kapanışında main birleştirilirken etiketlendi): bekleme başlayınca bir kez, 4 sa'te bir hatırlatma, iade çıkınca "resolved" + her admin'e `ADMIN_PAYMENT_FAILURE` (`DEPOSIT_REFUND_DAILY_LIMIT`; panel + admin kanalları). Admin tüketicisi bilinçli olarak **para alarmı gözlemcisiz**: operatöre giden yol bu kural, gözlemci aynı beklemeyi `admin-money-alarm-raised` olarak ikinci kez duyururdu |
| `outbound-destination-sanctioned` — çıkmayı bekleyen ödeme/iadenin alıcı adresi yaptırım listesinde (T177, §M.5) | gönderim işi, `skinora_backend_outbound_sanctioned_destination{network,type,row}` | Grafana (uyarı, para): satır başına bir alarm (aynı satır yeni alarm açmaz), 4 sa'te bir hatırlatma, satır gidince ya da adres listeden çıkınca "resolved" |
| `outbound-dispatch-paused` — gönderim durdurma anahtarı 30 dk'dır açık ya da satırı yok; hiçbir ödeme/iade/sweep gitmiyor (T172a, §N.8) | gönderim işi, `skinora_backend_outbound_dispatch_paused` | Grafana (uyarı, **para** — T172a düzeltme turunda main birleştirilirken etiketlendi): 30 dk sonra bir kez, 4 sa'te bir hatırlatma, anahtar `false` olunca "resolved" |
| `job-chain-stopped`, `outbox-not-draining`, `job-scheduler-stalled` — outbox dağıtıcısı, süre tarayıcısı ya da heartbeat durdu; olay kuyruğu ilerlemiyor; Hangfire vakti gelen işi kuyruğa koymuyor (T223, §R); `recurring-job-closed` — Hangfire bir düzenli işi kapattı (T226, §R); `restart-recovery-pending` — açılıştaki süre telafisi başarısız (T226, §R) | backend'in bekçi döngüsü, `skinora_backend_job_chain_last_run_timestamp_seconds{chain}`, `skinora_backend_outbox_oldest_pending_timestamp_seconds`, `skinora_backend_job_scheduler_stalled{scheduler}`, `skinora_backend_recurring_job_closed_last_seconds{recurring_job}`, `skinora_backend_restart_recovery_pending` | Grafana (kritik, **para**): 5 dk eşik + bekleme, 4 sa'te bir hatırlatma, düzelince "resolved". Backend'in admin bildirimi yoktur: o yol outbox'tan geçer, outbox ölüyken ulaşmaz |
| `tron-deposit-refund-limit-refused`, `ethereum-deposit-refund-limit-refused` — imza servisi depozitten iadeyi kendi 24 saatlik tavanında reddetti, satır bekliyor (T172b, §D "Depozitten iade tavanı — imza servisi") | TRON / Ethereum servisi, `…_deposit_refund_limit_refusals_total{reason}` | Grafana (kritik, **para** — T172b'de main T165 birleştirilirken etiketlendi). Backend tavanı önce tuttuğu için olağan durumda çalmaz; çalarsa AD42 ile serbest bırakılmış/tavandan büyük iade (tek seferlik izin gerekir) ya da backend ile servisin ayrışması |
| Zincir / sağlayıcı / Ethereum günlüğü / mutabakat / yakıt / ücret kuralları (T151–T160b; 23 kural) | servis + backend metrikleri | Grafana (para) |
| `notification-channel-misconfigured`, `notification-delivery-exhausted` | backend | Grafana (uyarı, para değil) — kanalın kendisi bozuksa |

**Yeni bir para alarmı eklemek** (T169a günlük iade tavanı eklendi; T172b imza servisi iade tavanı iki kural; T170 ağ başına beş kural; T172a gönderim durdurma; T177 yaptırımlı hedef adres; T180 Ethereum kotası iki kural ve uzun süren defter turu; T223 duran arka plan işleri üç kural; T198 kabul edilmeyen bildirim; T220 bekletilen gelen transfer; T226 kapanan düzenli iş ve bekleyen süre telafisi; T229 geciken defter mutabakatı — 48 para kuralı; T170 kuralları §P.7): Grafana kuralına `severity`'nin yanına `category: money` yazılır ve ifadesi `rules.yml`'in başındaki dört biçimden birini izler (okunamayan servis sağlam sayılmaz; test arar); backend olayından geliyorsa admin tüketicisi `IAdminMoneyAlarmObserver`'lı kurucuyu kullanır (kendi metrik + kuralı olan olay hariç: o zaman gözlemcisiz, yukarıdaki iki örnek gibi). Testler listeyi sabitler: `NotificationAlertingProvisioningTests` her kuralı **para** (`MoneyRules`) ya da **para dışı** (`NonMoneyRules`) listesinde ister — başka daldan etiketsiz gelen bir kural da (T169a'da olduğu gibi) bilinçli sınıflandırılmadan yeşil olmaz; `AdminAlertNotificationConsumerTests.MoneyAlarmCategory_IsExactlyTheMoneyConsumers` tüketiciler için aynısını yapar.

**Türkçe metinler (T172j, sahip isteği 2026-12-12):** Telegram mesajları ve e-postalar Türkçedir. Başlıklar: `🔴 KRİTİK ALARM (n)`, `⚠️ UYARI (n)`, `💰 PARA ALARMI (n)`, bitince `✅ ÇÖZÜLDÜ (n)`; her satır `• [KRİTİK|UYARI] <kural başlığı> — <özet>`. E-posta konusu `[Skinora] KRİTİK ALARM (n)` / `[Skinora] PARA ALARMI (n)` (bitince "… çözüldü"), gövdesi her alarm için özet, açıklama, süren alarmda "Başladı", çözülende yalnız "Çözüldü" (UTC; Grafana çözülen alarmın başlangıç saatini çözülme anına çeker — doğrulama tur 2'de "Başladı" çözülme dakikasını gösteriyordu) ve Grafana bağlantısı (`templates.yml` → `skinora.email.body`); gönderen adı "Skinora Alarmları". Kural başlıkları, özetleri ve açıklamaları Türkçe (kural kimlikleri — `uid` — ve etiketler değişmedi; bu runbook kuralları kimlikleriyle anar). **E-postada iki satır İngilizce kalır:** en üstteki sayı satırı ("1 firing alert instance" / "1 resolved alert instance") ve alt bilgi ("© Grafana Labs. Sent by Grafana v11.3.0"). İkisi de Grafana'nın e-posta çerçevesinden gelir (imajın `public/emails/ng_alert_notification.html` dosyası, 94 KB, 248 şablon eylemi); `message` yalnız alarm listesini değiştirir. Çerçeveyi değiştirmek bu dosyanın bir kopyasını imajın üstüne bağlamak demek: her imaj yükseltmesinde Grafana'nın dosyasıyla yeniden eşitlenmeli, eşitlenmezse e-posta bozulabilir — küçük ve güvenli değil, yapılmadı (T172j doğrulama tur 2 bulgu 3). **Kurulumdan sonra bir kez:** başlık (alarm adı) değiştiği için süren alarmlar (ör. `ethereum-wallet-eth-low`) yeni adlarıyla bir kez yeniden bildirilir; eski adlı grup için "çözüldü" mesajı gelebilir. **Kurulumdan sonraki ilk ~1 dakika içinde bir bildirim eski İngilizce biçimde ve iki kez gelebilir** (doğrulama tur 2 bulgu 4, ölçüldü): Grafana açılışta önce veritabanındaki eski bildirim yapılandırmasını uygular, provisioning'den gelen yenisini yaklaşık 1 dakika sonra; arada giden bildirim eski şablonla ("⚠️ WARNING: 1 alert(s) …") gider ve aynı alarm yeni biçimle bir kez daha gelir. Hatada kalan bir kuralın eski etiketli örneği (İngilizce ad, "Skinora Alerts" klasörü) KeepLast yüzünden bir süre listede kalabilir. Grafana'da eski "Skinora Alerts" klasörü boş kalır (kurallar "Skinora Alarmları"na taşınır — yerelde ölçüldü), silinebilir.

**Backend yeniden başlayınca (T226, ⚠ PARA):** `reconciliation-mismatch`, `reconciliation-network-failed`, `hot-wallet-threshold-breached` ve `hot-wallet-monitor-stale` açık kalır; "ÇÖZÜLDÜ" ancak sonraki tur düzelmiş bulunca gelir. Son sonuç açılışta veritabanından yayımlanır, 10 dakikadan kısa kapalılık alarmı söndürmez. T226'nın ilk kurulumunda saklı sonuç yoktur: seriler ilk turla (izleyici en geç 15 dk, mutabakat ertesi gün) doğar, kurulumdan önce açık bir uyuşmazlık alarmı varsa o tura kadar bir kez daha söner. Backend iki saatten uzun kapalı kaldıysa `hot-wallet-monitor-stale` açılışta bir kez çalıp ilk turda sönebilir. `admin-money-alarm-raised` yeniden başlatmada yine unutulur; olayların kaydı panel bildirimleridir.

**Değerlendirme hatası para alarmı değildir (T172j, ⚠ PARA):** Grafana bir kuralı çalıştıramazsa (ör. kendi SQLite veritabanı kilitli — "database is locked", ya da Prometheus cevap vermiyor) kural **son durumunda kalır** (`execErrState: KeepLast`): çalan alarm çalmaya, sakin kural sakin kalmaya devam eder; bildirim üretilmez. T172j'den önce varsayılan davranış kuralı kendi etiketleriyle ateşliyordu — para kuralları "PARA ALARMI" olarak geliyor, bir dakika sonra "çözüldü" diyordu (12 Ara 16:12Z: 9 kural; 12:01–12:43Z Docker çöküşünden sonra çok sayıda). Hata sürerse kör kalınmasın diye **iki izleme kuralı** var (uyarı → Telegram, ikisi de kendi 1 dakikalık grubunda, `Skinora Alerting Watchdog`). Sahip kararı (2026-12-13, doğrulama tur 2 ve tur 3 bulgu 1a): uyarı **yalnız hata yaklaşık 6 dakika kesintisiz sürerse** gelir — birkaç kural da düşse, bütün kurallar (izleme kuralları dahil) da düşse; daha kısa bir kilit ne uyarı ne "uyarı + ÇÖZÜLDÜ" çifti üretir. Kabul edilen bedel: birkaç kuralın süren hatası ~9–11 dk'da, Prometheus'un düşmesi ~3,5 yerine ~6,5 dk'da duyulur.

- **`grafana-rule-evaluation-failing`** ("Alarm Kuralları Çalıştırılamıyor") — **bazı kurallar** hata veriyorsa. Grafana'nın kendi `grafana_alerting_rule_evaluation_failures_total` sayacı (Prometheus işi `skinora-grafana`, `infra/prometheus/prometheus.yml`) kesintisiz artarsa çalar. İfade üç parçadır: iç pencere `increase(…[3m]) > 0` ("son 3 dakikada bir hata"); dış pencere `min_over_time(…[6m:30s])` ("son 6 dakikanın her yarım dakikasında"); `for: 3m` (art arda dört doğru değerlendirme). Uyarı için hata hizaya göre **yaklaşık 6,5–7,5 dk** kesintisiz sürmeli (hesap: bir hatanın doğru değerlendirmeleri "hata + 3 dk − 6 dk + 30 sn"den kısa sürer, `for` 3 dk ister → en iyi hizada 5 dk 30 sn; ölçümde tam 6 dk'lık hata uyarı üretmedi, doğrulama tur 3 Y8). Bildirim süren hatanın başlamasından **yaklaşık 9–11 dk** sonra gelir (hesapla en çok kazıma 15 sn + dış pencere 6 dk + tik 1 dk + `for` 3 dk + `group_wait` 30 sn = 10 dk 45 sn; 11.3.0'da ölçüldü: 9 dk 25 sn – 10 dk 34 sn, iki kazıma hizasında 1 dk ve 2 dk gruplarında). **İç pencere (T172j doğrulama tur 1, ⚠ PARA):** sürekli hata veren bir kural sayaca her grup aralığında (en çok 2 dk + 30 sn değerlendirme zaman aşımı) bir artış ekler, artış bir kazıma (15 sn) sonra görünür; 3 dakika bu boşluğu tutar, 2 dakikalık gruptaki tek bir kuralın süren hatası da her an görülür ve hata sürerken "ÇÖZÜLDÜ" gelmez (ölçüldü: iki kazıma hizası, iç pencere hata boyunca hiç 0 olmadı). Tur 1'den önceki `rate(…[2m])` bu hatayı kazıma hizalamasına göre hiç görmüyordu; tur 1'in `increase(…[5m])` + `for: 5m` kuralı 80 sn ve 110 sn'lik kilitte uyarı + ÇÖZÜLDÜ gönderiyordu. **Aralıklı kısa kilitler (tur 3 bulgu 1b, yönetici kararı: davranış kalır):** iç pencere iki hata arasındaki yaklaşık 2 dk 45 sn'ye kadar boşluğu köprüler, yani aralarında bundan kısa boşluk olan kısa kilitler tek "kesintisiz" hata sayılır ve bu uyarıyı getirir (ölçüldü, tur 3 düzeltmesi Y10: dört kez 60 sn'lik tümden kilit, aralarında 2'şer dk → sayaç kuralı kilitler arasındaki doğru değerlendirmelerle Pending, kilitte KeepLast ile Pending kalır, ilk kilidin başından 11 dk sonra uyarı, sonra ÇÖZÜLDÜ; `grafana-alerting-unavailable` her kilitte 1 hatalı tikten sonra Normal). Bu yerindedir: kurallar o sürede tekrar tekrar kör kalıyor. Bu kural da kendi hatasında son durumunda kalır (`KeepLast`): bütün kurallar düşünce susar; o durumu aşağıdaki kural yalnız kendisi de düşerse ya da Grafana kazınamazsa bildirir (aşağıda "İki izleme kuralının birlikte sustuğu durum"). Sayaç kural adı taşımaz.
- **`grafana-alerting-unavailable`** ("Alarm Kuralları Hiç Çalışmıyor Ya Da Grafana İzlenemiyor") — **bütün kurallar** hata veriyorsa (Prometheus düşük ya da cevap vermiyor, Grafana'nın SQLite'ı tümden kilitli) ya da Prometheus Grafana'yı kazıyamıyorsa. İfadesi `(max(up{job="skinora-grafana"}) or vector(0)) < bool 1`: `up` 0 ya da seri yoksa 1 okur (tur 2 bulgu 6 — sayaç o zaman sessizce 0 okurdu). Tek `execErrState: Alerting` kuralı: kendi hatası ateş sayılır, `for` hataya da uygulanır (11.3.0'da ölçüldü: önce "Pending (Error)", sonra "Alerting (Error)"). `for: 6m` → art arda yedi hatalı değerlendirme, yani **6 dakikadan uzun** kesintisiz hata (7 dk'lık kilit her hizada yeter); bildirim hatanın başlamasından **yaklaşık 6,5–7,5 dk** sonra (ölçüldü: 7 dk'lık tümden kilitte iki hizada 6 dk 30 sn ve 6 dk 33 sn; Prometheus durunca 7 dk 3 sn; Grafana kazınamayınca 7 dk 32 sn). Pencere okumadığı için hata biter bitmez bir sonraki değerlendirmede "Normal"e döner; ÇÖZÜLDÜ mesajı kök politikanın `group_interval`'ı (5 dk) yüzünden yaklaşık 3–5 dk sonra gelir (doğrulama tur 4'te ölçüldü: 3 dk 1 sn – 4 dk 33 sn); kısa bir tümden kilit bildirim üretmez (ölçüldü: 3 dk 20 sn'lik ve iki hizada 5 dk'lık tümden kilit — bildirim yok). **Neden iki kural (tur 3 bulgu 1a):** tur 3'e kadar tek kural hem sayacı okuyor hem kendi hatasında ateşleniyordu. Grafana kilit sırasındaki "Pending (Error)"ı kilitten sonraki doğru değerlendirmelerle sürdürür (bekleme başlangıcı korunur); pencere kilitten sonra birkaç dakika daha doğru verdiği için 3 dk 20 sn'lik tümden kilit uyarı + ÇÖZÜLDÜ üretiyordu. Doğrulayıcının önerisi (`[3m:30s]` + `for: 6m`, tek kural) de yerelde aynı 3 dk 20 sn'lik kilitte uyarı verdi (Pending (Error) → kilit bitti → Pending → 6 dk sonra Alerting, Telegram kilitten 6 dk 38 sn sonra).

**İzleme verisi gelmiyor (T229, ⚠ PARA) — `monitoring-data-missing`** ("İzleme Verisi Gelmiyor", uyarı → Telegram; backend, TRON ve Ethereum servisi için ayrı). Prometheus o servisi yaklaşık 9 dakikadır okuyamıyor; mesaj kesintinin başından yaklaşık 10 dakika sonra gelir (ölçülen: 9 dk 40 sn ve 10 dk 8 sn). **Para alarmı değildir, ama o servisin para alarmları bu sürede kördür:** yeni sorun görülmez, açık para alarmı açık kalır ve "ÇÖZÜLDÜ" gelmez. Kısa kesinti (servis yeniden başlatma) mesaj üretmez. Yapılacaklar:

1. Servis ayakta mı: `$TRIAL ps` ve `$TRIAL logs --tail 100 <servis>`. Düşükse kaldırın. Backend ve TRON servisi için "… Çalışmıyor" alarmı da daha önce gelmiş olmalıdır; Ethereum servisinin böyle bir kuralı yoktur, yokluğu bir şey göstermez.
2. Servis ayaktaysa Prometheus → Status → Targets: satırdaki hata nedeni söyler (ağ, yanlış port, `/metrics` cevap vermiyor). Prometheus'un kendisi düşükse bu alarm değil `grafana-alerting-unavailable` gelir.
3. Veri dönünce bu alarm kendiliğinden kapanır ve yeni bir para olayı hemen çalar. **Açık para alarmının kapanması gecikir:** "ÇÖZÜLDÜ" için servisin, kuralın baktığı süre boyunca okunmuş olması gerekir: çoğu kuralda yaklaşık 4 dakika, sayaçtan hesaplanan kurallarda 5 dakikadan 24 saate kadar (ifadedeki pencere, ör. `[1h]`). Bu sürede açık duran alarm sorunun sürdüğünü kanıtlamaz; servisin log'una bakın. Kesinti boyunca olan biteni ayrıca arayın: admin panelinde onay bekleyen gönderimler ve son mutabakat sonucu.

Ethereum servisi yalnız son bir günde ağ açıksa izlenir.

**Servis yeniden başlayınca** açık para alarmı açık kalır: ilk 3 dakikada hiçbir kural seri yokluğunu "sorun yok" saymaz, sonrasında da servis henüz bilmediği değeri (kesinleşen bloğun yaşı, cüzdan bakiyesi, ağın sağlık durumu) yayımlamaz. `blockchain-service-degraded` ancak backend o ağı bir kez sağlam görünce kapanır. İki istisna, ikisi de yeniden başlatmayla sıfırlanır: `admin-money-alarm-raised` backend açıldıktan birkaç dakika sonra kapanır (yukarıda "Backend yeniden başlayınca"), `ethereum-monitor-refused-events` Ethereum servisi açılınca kapanır ve bildirim yine kabul edilmezse yeniden çalar (§J.2).

Sınırlar: (1) eşiği aşıp bekleme süresini doldururken verisi kesilen kural, süre dolunca çalabilir (ölçüldü: gönderim durdurma kuralı); son gerçek okuma eşiğin üstündeydi. (2) Sağlayıcı başına, iş zamanlayıcısı başına ve ücret türü başına alarm veren üç kural (`ethereum-rpc-provider-failing`, `job-scheduler-stalled`, `gas-fee-fallback-charged`) son durumunu en çok bir gün tutar; kesinti bir günü geçerse "ÇÖZÜLDÜ" gönderebilir. Taşınan değer açık alarmı açık tutar, yeni alarm başlatmaz. Ethereum sağlayıcısı kesintiden 2–3 dakika önce bozulduysa `ethereum-rpc-provider-failing` kesinti içinde çalıp kapanabilir, veri döndükten yaklaşık 11 dakika sonra yeniden çalar (ölçüldü). Cüzdan başına çalan `ethereum-wallet-eth-low` da okunamayan cüzdanın son bakiyesini bir gün tutar: bu sürede bakiyeyi panelden ya da zincirden doğrulayın. (3) Ethereum servisi yeniden başladıktan sonra iki günlük alarmı (`ethereum-journal-behind-chain`, `ethereum-journal-ack-ahead-of-chain`) ilk gönderim denetiminden 10 dakika sonra "sorun yok" sayabilir; sorunlu hesap bu sürede hiç denetlenmediyse alarm kapanır, denetlenince yeniden çalar. Bekleyen gönderimi olan hesap dakikada bir denetlenir. Hiç gönderim yoksa alarm o zamana kadar açık görünür. (4) Mutabakat takvimini sıklaştırırsanız `reconciliation-overdue` ilk tura kadar çalabilir. 03:00'ü kapalı geçiren backend açıldıktan sonra telafi turu 15 dakikada bitmezse de çalabilir; tur başarıyla bitince kapanır.

**İki izleme kuralının birlikte sustuğu durum (doğrulama tur 4 bulgu 1, yönetici kararı: davranış kalır, belgelendi):** sayaç kuralı dahil bütün kurallar hata verir ama `grafana-alerting-unavailable`'ın kendi sorgusu (`max(up{job="skinora-grafana"})`) cevap almaya devam ederse **iki kural da susar; hata ne kadar sürerse sürsün uyarı gelmez** — sayaç kuralı kendi hatasında son durumunda kalır, öteki `up` 1 okuduğu için Normal. Ölçülen: yalnız o sorguyu esirgeyen yapay hata enjeksiyonu, 10 dk, uyarı yok; hata bitince sayaç kuralı 3 tik Pending, sonra Normal. Gerçek bir nedeni bulunamadı: SQLite kilidi ve Prometheus'un düşmesi iki kuralı birlikte düşürür (o durumlar yukarıdaki gibi ~6,5–7,5 dk'da duyulur). **Ne zaman olabilir (tahmin, ölçülmedi):** aynı tikte çalışan iki kuraldan birinin hep düşüp ötekinin hiç düşmemesi gerekir — ör. Prometheus'un yalnız ağır sorguları (alt sorgu, `increase`) zaman aşımına uğratıp basit `up` sorgusuna cevap verdiği bir yük. **Para alarmı kalıcı susmaz:** değerlendirme dönünce koşul doğruysa çalar; yalnız bu sürede körlük duyurulmaz. **Elle görme:** Grafana → Alerting → Alert rules listesinde örnek durumu **"(Error, KeepLast)"** olan kurallar; "Alarm Kuralları Çalıştırılamıyor" (sayaç kuralı) da "Normal (Error, KeepLast)" ise ve "Alarm Kuralları Hiç Çalışmıyor Ya Da Grafana İzlenemiyor" Normal ise bu durumdasınız. API karşılığı aşağıda ("Hangi kural hata veriyor").

`NotificationAlertingProvisioningTests` bunları `rules.yml`, `prometheus.yml` ve `policies.yml`'den okuyarak denetler: iç pencere ≥ en uzun grup aralığı + 30 sn + kazıma aralığı; dış adım ≤ 30 sn; sayaç kuralında uyarı üretebilen en kısa hata ≥ 5 dk 30 sn ve en uzun gecikme (kazıma + dış pencere + tik + `for` + `group_wait`) ≤ 11 dk; öteki kuralda `for` ≥ 6 dk ve en uzun gecikme (tik + `for` + `group_wait`) ≤ 7 dk 30 sn; sayaç kuralı `KeepLast`, öteki `Alerting` ve pencere okumaz. **Grafana kazınamazsa:** iş yapılandırmadan silinince seri Prometheus'un 5 dk'lık bakış penceresi boyunca görünmeye devam eder, uyarı o kadar gecikir (tur 2'de ölçüldü). **Kurulumda bir kez:** yeni `skinora-grafana` kazıma işi Prometheus yapılandırmayı yeniden okuyunca devreye girer — `$TRIAL up -d --force-recreate skinora-prometheus` (veri volume'da kalır; yalnız `restart` tek dosyalık bağlamada eski dosyayı görebilir). Yapılmazsa `grafana-alerting-unavailable` `up` serisi olmadığı için ~6,5 dk sonra uyarı verir; kontrol §P.6 satır 9. **Hangi kural hata veriyor:** Grafana → Alerting → Alert rules listesinde örnek (instance) durumu **"(Error, KeepLast)"** olan kural — ör. "Normal (Error, KeepLast)" ya da "Alerting (Error, KeepLast)". Kuralın sağlık durumu "ok" kalır, `lastError` boştur ve Grafana günlüğüne varsayılan (info) düzeyde satır düşmez (11.3.0'da ölçüldü; doğrulama 25 dk izledi). Nedeni o örneğin `Error` notundadır (ölçülen: `[sse.dataQueryError] failed to execute query [A]: …`). API karşılığı (admin girişiyle): `/api/prometheus/grafana/api/v1/rules` cevabında `alerts[].state` alanında "Error" geçen kurallar, neden `alerts[].annotations.Error`. Grafana'nın kendi `DatasourceError` / `DatasourceNoData` uyarıları (kuralın etiketlerini taşır, `category: money` dahil) yönlendirmede **önce uyarı kanalına** gider (`policies.yml` ilk rota), para alarmı olarak asla; Telegram'da `• [İZLEME] <kural> — veri gelmiyor` biçiminde. Veri gelmeyen para kuralı da son durumunda kalır (`noDataState: KeepLast`, T229; aşağıda). Grafana'nın SQLite'ı WAL kipindedir (`GF_DATABASE_WAL=true`, taban compose — deneme yayını da): yerel yük denemesinde WAL'sız 60 sn'de 116 "database is locked" satırı ve 35 HTTP 500, WAL'lı 0 (T172j_REPORT).

**Spam sınırı:** Resend ücretsiz planı günde 100 e-posta (kullanıcı bildirimleriyle paylaşılır). Grafana e-postası grup başına en çok 4 saatte bir; `repeat_interval` dakikalara indirilmez.

**Aynı türde ikinci olay (öneriyle kaydedildi — ⚠ PARA):** `admin-money-alarm-raised` tür (`kind`) başına tek alarmdır: ateşteyken gelen ikinci, üçüncü olay operatöre **ayrı** Telegram / e-posta üretmez; alarmın bir saatlik penceresi son olaydan yeniden başlar ve 4 saatlik hatırlatma sürer. Olay kimliği grup anahtarına **eklenmedi**: (1) her olay zaten her admin'e ayrı bildirim olarak (işlem kimliğiyle) panelde ve admin kanallarında gelir; operatör alarmının işi "para tarafında bakılacak bir şey var" demek, olay defteri tutmak değil; (2) olay başına etiket Prometheus'ta sınırsız seri demektir; (3) bir arıza dalgası (ör. sıcak cüzdan boşken 30 ödemenin tükenmesi) operatöre 30 e-posta atar ve kullanıcı bildirimleriyle paylaşılan günlük 100 e-posta kotasını tüketir. Backend yeniden başlarsa zaman damgası unutulur; alarm erken "çözüldü" der, panel bildirimleri kalır. Mutabakat ve sıcak cüzdan alarmlarında bu sınır T226'dan beri yoktur (yukarıda "Backend yeniden başlayınca").

**Grafana ilk açılış koruması (T165 düzeltme turu, ⚠ GÜVENLİK):** boş veri volume'uyla ilk açılışta Grafana 11.3 Alertmanager'ı önce kendi varsayılan yönlendirmesiyle (e-posta → `example@email.com`, gerçek bir alan adı) başlatır, provision edilmiş yönlendirmeyi ancak bir sonraki yoklamada (60 sn) yükler; o arada ateşleyen alarm, içeriğiyle birlikte gerçek SMTP üzerinden o adrese gider (ölçüldü; 11.3'te varsayılan yapılandırma ayarlanamıyor). `skinora-grafana` bu yüzden `scripts/grafana/first-boot.sh` ile açılır: veri volume'unda `.skinora-alerting-provisioned` işareti yoksa Grafana bir kez **kural çalıştırma kapalı** (`GF_UNIFIED_ALERTING_EXECUTE_ALERTS=false`) ve yalnız loopback'te açılır, "finished to provision alerting" satırını görünce kapatılır, işaret yazılır, sonra normal açılır — Alertmanager ilk kuraldan önce bizim yönlendirmeyle başlar. İlk açılış ~5 sn uzar; sonraki açılışlarda koruma atlanır. Logda: `skinora: first boot — provisioning alerting with rule execution off` → `skinora: alerting provisioned — starting Grafana`. Koruma başarısız olursa (provision hatası, 300 sn) Grafana açılmaz ve container yeniden dener; işaret yazılmaz — bunu dışarıya heartbeat haber verir (P.5: Grafana'nın `/api/health`'i heartbeat kontrollerinden biri). **Log ayarından bağımsız (T165 kapanış, yeniden doğrulama Y1, ⚠ PARA):** koruma tek bir **info** log satırını bekler; korumalı ilk açılış bu yüzden kendi log ayarını sabitler (`GF_LOG_LEVEL=info`, `GF_LOG_MODE=console`, `GF_LOG_CONSOLE_LEVEL=info`, `GF_LOG_CONSOLE_FORMAT=text`, `GF_LOG_FILTERS=provisioning.alerting:info`); operatörün `GF_LOG_*` ayarları (warn, file, json) normal açılışta geçerli kalır. Sabitleme yokken `GF_LOG_LEVEL=warn` Grafana'yı hiç açtırmıyordu (yeniden doğrulamada ölçüldü); sabitlemeyle gerçek 11.3.0 imajında warn + json + filtreyle ilk açılış tamamlandı (kapanışta ölçüldü). **Grafana sürümü yükseltilirken** bu log satırı (`msg="finished to provision alerting"`) yeni sürümde yeniden ölçülür; compose testi sürümü 11.3.0'a bu yüzden sabitler. Volume'u sıfırlamak (`docker volume rm …grafana-data`) korumayı yeniden çalıştırır.

### P.5 Dış izleme — site çökerse haber (sahibin adımları)

**Sorun:** Grafana bu PC'de çalışır; PC, Docker Desktop ya da internet bağlantısı düşerse alarm verecek olan da düşer. Dışarıdan bakan bir hizmet gerekir.

**Seçim (öneriyle kaydedildi — ⚠):** iki ücretsiz hizmet, iki ayrı yön:

| Hizmet | Yön | Neyi yakalar | Ücretsiz plan (resmî sayfa, 2026-10-23) |
|---|---|---|---|
| **Healthchecks.io** (birincil) | **heartbeat** — PC'den dışarı ping; ping **durursa** alarm | PC kapandı/uyudu, Docker durdu, yığın çöktü, backend/DB/Redis/nginx/frontend yanıt vermiyor, **Grafana düştü ya da hiç açılmadı** (para alarmları onun üstünden gider), ev interneti kesildi | 20 kontrol, kontrol başına 100 log; e-posta ve Telegram (HealthchecksBot) bildirimi; ticari kullanım kısıtı yok (healthchecks.io/pricing) |
| **UptimeRobot** (ikincil) | dışarıdan HTTP isteği | alan adı / DNS / Cloudflare / tünel yolu kırıldı (PC ayakta ama dışarıdan erişilemiyor) | 50 monitör, 5 dk aralık; şartlar ticari kullanıma izin veriyor ("available for any use, including commercial", uptimerobot.com/terms, 2026-05-26 sürümü) |

Elenenler: **Cloudflare Health Checks** ücretsiz planda yok (yalnız Pro ve üstü — developers.cloudflare.com/health-checks); **Better Stack** ücretsiz planı 10 monitör+heartbeat, yalnız e-posta/Slack, Telegram yok. Tünel arkasında hepsinden önemlisi: **heartbeat yönü porta ve tünele ihtiyaç duymaz** (yalnız dışarı bağlantı), bu yüzden birincildir.

**Herkese açık sağlık ucu:** `https://<alan-adı>/api/health` (ve `/health`, nginx aynı uca yönlendirir) yalnız `{"status":"healthy"}` döner — 200 sağlıklı/degraded, 503 sağlıksız; veritabanı + Redis kontrolleri; kontrol adı, süre, hata metni **yok**, önbelleğe alınmaz, giriş gerektirmez. Ayrıntılı `/health` (kontrol adları + hata mesajları — bir SQL bağlantı hatası sunucu adı taşıyabilir) artık yalnız compose ağı içinden (`http://skinora-backend:5000/health`, compose healthcheck, Uptime Kuma) okunur; T165'ten önce nginx onu internete açıyordu (⚠ GÜVENLİK).

**Healthchecks.io kurulumu:**
1. healthchecks.io'da hesap aç → **Add Check** → ad `skinora-trial` → **Period 1 dakika, Grace 5 dakika** (ping 60 sn'de bir; PC düşünce en geç ~6 dk'da alarm).
2. **Integrations** → e-posta (hesap e-postası hazır) + **Telegram** (HealthchecksBot'a `/start` → gelen bağlantıyla projeye bağla).
3. Kontrolün ping URL'si (`https://hc-ping.com/<uuid>`) → `secrets/trial/heartbeat_url.txt` (sır gibi sakla: URL'yi bilen sahte ping atabilir); `$TRIAL up -d --force-recreate skinora-heartbeat`.
4. `$TRIAL up -d skinora-heartbeat` → `$TRIAL logs skinora-heartbeat` → `started - every 60s …`. Panelde kontrol "up" olur.

`skinora-heartbeat` (deneme yayını overlay'i, `curlimages/curl:8.21.0`, `scripts/heartbeat/heartbeat.sh`): her turda `http://skinora-reverse-proxy/api/health`, ön sayfayı (`/`, yönlendirmeler izlenir) ve **Grafana'nın sağlık ucunu** (`http://skinora-grafana:3000/api/health`, konteyner ağı adresi — Grafana dışarıya yalnız 127.0.0.1:3001'de açık) dener; üçü de 2xx ise ping atar; **3 tur üst üste** başarısızsa **bir kez** `…/fail` gönderir (anında alarm), düzelince yeniden ping (Healthchecks "up" bildirir). `restart: unless-stopped`: Docker Desktop açılınca kendiliğinden devam eder. **PC yeniden başlayınca otomatik devam için** Windows oturumu açılmalı ve Docker Desktop "Start Docker Desktop when you sign in" açık olmalı (§K.3); oturum açılmazsa yığın da heartbeat de başlamaz ve Healthchecks alarm verir — istenen davranış. `HEARTBEAT_URL` boşsa container bekler ve bunu bir kez loglar. Port yayımlamaz.

**Neden Grafana da (T165 kapanış, yeniden doğrulama Y1, ⚠ PARA):** 45 para alarmının hepsi Grafana'dan çıkar (P.4; T172b ile 28 → 30, T172a ile 31, T170 ile 36, T177 ile 37, T180 ile 40, T223 ile 43, T198 ile 44, T220 ile 45). Grafana çöker ya da ilk açılış koruması onu açmazsa bu alarmlar **sessizce** kaybolur; backend admin yolu (panel + admin kanalları) sürer ama Grafana kurallarının çoğu backend olayı değil, metriktir. Heartbeat'in Grafana'yı da yoklaması, Grafana düşünce ping'i durdurur; Healthchecks sahibe haber verir. Hangi kontrolün düştüğü `$TRIAL logs skinora-heartbeat` içinde: `CHECK_FAILED - http://skinora-grafana:3000/api/health …`. Kontrol listesi `docker-compose.trial.yml` içinde sabittir (`HEARTBEAT_CHECK_URLS`), `.env.trial` ile değişmez.

**UptimeRobot kurulumu (alan adı + tünel bağlandıktan sonra):**
1. uptimerobot.com'da hesap → **New monitor** → tür **HTTP(s)**, URL `https://<alan-adı>/api/health`, aralık 5 dk.
2. Alarm kişisi: e-posta (ücretsiz). İkinci monitör: `https://<alan-adı>/` (ön sayfa).
3. Cloudflare'de **Bot Fight Mode** açıksa izleme isteklerine meydan okuma (challenge) dönebilir; o durumda Cloudflare → Security → WAF → Custom rules ile `/api/health` yoluna "Skip" kuralı eklenir.

### P.6 Doğrulama (T172 provasında)

| # | Adım | Beklenen |
|---|---|---|
| 1 | `$TRIAL logs skinora-backend \| grep "Notification channel"` | EMAIL LIVE, TELEGRAM LIVE, DISCORD DISABLED |
| 2 | Kullanıcı ayarları ekranı | Discord satırı yok; Telegram "Bağla" çalışır; e-posta doğrulama kodu gelir |
| 3 | Grafana → Alerting → Contact points → `money-alarm` → **Test** | Telegram'a "PARA ALARMI" mesajı **ve** `ALERT_EMAIL_TO`'ya e-posta |
| 4 | Onay kapısı kapalıyken bir satış tamamla | ≤ 3 dk içinde Telegram + e-posta (T172 provası: satırın oluşmasından bildirime 2 dk 28 sn — kural dakikada bir çalışır, `for: 1m`, sonra 10 sn): "💰 PARA ALARMI (1) • [UYARI] Admin Onayı Bekleyen Ödeme Ya Da İade — TRON ağında bir ödeme ya da iade admin onayı bekliyor"; onaydan sonra "✅ ÇÖZÜLDÜ (1)" (T172j) — onaydan sonra en çok ~7 dk içinde (tahmin; kural dakikada bir, sonra grubun en çok 5 dk'lık sırası; §P.4). O sürede gelmezse ve aynı ağda onay bekleyen başka satır varsa alarm o satır için sürüyordur; yeni "PARA ALARMI" gelmez (§P.4 operatör kuralı) |
| 5 | `curl -s https://<alan-adı>/api/health` | `{"status":"healthy"}`, başka alan yok |
| 6 | `$TRIAL stop skinora-backend`, 4 dk bekle | heartbeat `CHECK_FAILED … (3 in a row)` + `fail signal sent`; Healthchecks'ten e-posta/Telegram; UptimeRobot "down". `$TRIAL start skinora-backend` → ikisi de "up" |
| 7 | Docker Desktop'ı kapat (ya da PC'yi uyut) | ≤ 6 dk içinde Healthchecks alarmı |
| 7a | `$TRIAL stop skinora-grafana`, 4 dk bekle | heartbeat `CHECK_FAILED - http://skinora-grafana:3000/api/health … (3 in a row)` + `fail signal sent`; Healthchecks alarmı. `$TRIAL start skinora-grafana` → "up" |
| 8 | İlk kurulumda `$TRIAL logs skinora-grafana \| grep "skinora:"` | `first boot — provisioning alerting with rule execution off` ve `alerting provisioned — starting Grafana`; `example@email.com`'a hiçbir e-posta gitmez (Resend panelinde alıcı listesi) |
| 9 | T172j kurulumundan sonra (§P.4 "Kurulumda bir kez"): `$TRIAL exec skinora-prometheus wget -qO- --post-data 'query=up{job="skinora-grafana"}' http://localhost:9090/api/v1/query` ve aynısı `query=grafana_alerting_rule_evaluation_failures_total{job="skinora-grafana"}` ile | İlkinde tek sonuç, değeri `"1"`; ikincisinde `org="1"` etiketli bir seri (sayaç Prometheus'ta). Boş sonuç = kazıma işi devrede değil: sayaç kuralı (`grafana-rule-evaluation-failing`) kör, `grafana-alerting-unavailable` yaklaşık 6,5 dk sonra uyarı verir |

### P.7 Ağ başına izleme — alarmlar, panolar, üretim değerleri (T170)

**Ne değişti:** T170'e kadar ağ başına izleme TRON'da eksikti (zincirin ilerleyip ilerlemediğine bakan bir alarm yoktu; cevap vermeyen TronGrid hata sayacına yansımıyordu), Ethereum'da sıcak cüzdanın USDT üst limiti hiç okunmuyordu (DEFERRED_BACKLOG `EthereumHotWalletUsdtLimitUnmonitored`) ve bir ağın servisi sağlıksız olduğunda (ödeme süreleri donar, ağ yeni işleme kapanır) haber yalnız admin paneline gidiyordu. Panolar T16'dan kalmaydı: yarısı var olmayan metriklere ya da yanlış iş (`job`) adlarına bağlıydı ve boş görünüyordu. T170'in beş yeni kuralı ayrı bir grupta durur (`Skinora Network Alerts`, `rules.yml` sonu); hepsi **para alarmı**dır (§P.4: Telegram + e-posta, 4 sa'te bir hatırlatma).

**Kapsam — ağ başına hangi alarm neyi yakalar** (🆕 = T170):

| Ne bozuldu | TRON | Ethereum |
|---|---|---|
| Ağın servisi sağlıksız (backend probu 3 kez üst üste; ağ yeni işleme kapalı, ödeme süreleri donuk) | 🆕 `blockchain-service-degraded` (kritik) — T172n'den beri Telegram/e-postaya bu olay için yalnız bu kural gider; backend'in `ADMIN_PLATFORM_OUTAGE`'i panelde kalır (§P.4 madde 3) | 🆕 `blockchain-service-degraded` (kritik) — aynı (§P.4 madde 3) |
| Servis süreci kazınamıyor | `blockchain-sidecar-down` (kritik, 2 dk) | ayrı `up` kuralı yok — servis kurulu olmayabilir; backend'de yapılandırılmışsa `blockchain-service-degraded` yakalar |
| **Zincir ilerlemiyor** | 🆕 `tron-solid-block-stalled` (kritik): solid blok yaşı > 300 sn, 2 dk | `ethereum-finalized-stalled` (kritik): finalized yaşı > 1800 sn, 2 dk |
| **Sağlayıcı hatası** | `tron-api-errors-high` (uyarı, > 0,1/sn, 5 dk — 🆕 cevapsız istek artık `error_type="network"` olarak sayılıyor; T172k: HTTP 200 ama kullanılamaz cevap — reddedilen `balanceOf`, beklenmedik gövde — `error_type="unexpected_response"`), `tron-quota-rejections` (kritik, 429), `tron-quota-projection` (uyarı, bütçenin %80'i) | 🆕 `ethereum-rpc-provider-failing` (uyarı: sağlayıcı başına taşıma hatası ya da yanlış zincir oranı > 0,5, 10 dk — yanlış zincirdeki sağlayıcı her reddedilen denemede `outcome="chain_mismatch"` olarak sayılır; birincil sağlıklıyken hiç denenmeyen yanlış zincirdeki **yedek** ancak ilk kullanıldığında görünür), `ethereum-rpc-latency-high`, `ethereum-monitor-scan-failing` (kritik), `ethereum-quota-rejections` (kritik, 429; T180), `ethereum-quota-projection` (uyarı, bütçenin %80'i; T180) |
| **Sıcak cüzdan üst limiti** (USDT/USDC > `hot_wallet_limit`) | `hot-wallet-threshold-breached` (`direction=upper`) | 🆕 aynı kural, `network="ETHEREUM"` (izleyici artık her ağın sıcak cüzdanını okuyor) |
| **Yakıt / gaz alt eşiği** | `hot-wallet-threshold-breached` (`asset="TRX"`, `direction=lower`) | `ethereum-wallet-eth-low` (yakıt + sıcak cüzdan ETH) |
| Bakiye izleyicisi kör (2 saattir okuyamadı) | 🆕 `hot-wallet-monitor-stale` | 🆕 `hot-wallet-monitor-stale` |
| Enerji kilidi geri alınamadı | 🆕 `tron-energy-delegation-stranded` (kilit uykudayken hiç ateşlemez) | — |

**Üretim değerleri** — kural sayıyı tekrar etmez; eşiği servis ya da backend kendi ayarından yayımlar ve kural ona böler. Deneme yayını (`docker-compose.trial.yml`) bunların hiçbirini ezmez, yani deneme yayınında da bu değerler geçerlidir:

| Eşik | Üretim değeri | Nereden gelir | Karar |
|---|---|---|---|
| Sıcak cüzdan üst limiti (ağ başına) | **4000** USDT | `hot_wallet_limit` (env `SKINORA_SETTING_HOT_WALLET_LIMIT`, §A #18; boşsa backend açılmaz) | T169 karar 10 (⚠) |
| TRON sıcak cüzdan TRX tabanı | **1500** TRX | `hot_wallet.trx_balance_minimum` (seed 58) | T169 karar 11 (⚠) |
| Ethereum yakıt / sıcak cüzdan ETH tabanı | **0,06** ETH | `ETHEREUM_FUEL_WALLET_MIN_ETH`, `ETHEREUM_HOT_WALLET_MIN_ETH` (backend seed 74/75 ile eş) | T142/T153 (⚠) |
| TRON solid blok durma eşiği | **300** sn (olağan 60–120 sn: ~19 blok × 3 sn + 60 sn okuma aralığı) | `TRON_SOLID_BLOCK_STALL_SECONDS`; okuma `TRON_SOLID_BLOCK_POLL_INTERVAL_MS` = 60000 (günde 1.440 TronGrid isteği) | T170 (öneriyle kaydedildi — ⚠) |
| Ethereum finalized durma eşiği | **1800** sn (olağan 13–19 dk) | `ETHEREUM_FINALIZED_STALL_SECONDS` | T142 ölçümü |
| TronGrid günlük istek bütçesi | **100.000** (ücretsiz plan) | `TRONGRID_DAILY_REQUEST_BUDGET` | T169 karar 18 (⚠) |
| Ethereum sağlayıcı hata oranı | **> 0,5**, 10 dk pencere, 10 dk sürerse | kural (`ethereum-rpc-provider-failing`) | T170 (öneriyle kaydedildi — ⚠) |
| Sıcak cüzdan izleyicisi bayat | **7200** sn (varsayılan 15 dk cron'da 8 kaçırılmış tur) | kural (`hot-wallet-monitor-stale`); cron `hot_wallet.monitor_cron` 2 saatten seyrek yapılırsa bu kural da yükseltilmeli. Servisi yapılandırılmış ama sıcak adresi boş ağda da ateşler (bilinçli: o ağda ödeme gönderilemez, limit izlenemez) | T170 (öneriyle kaydedildi — ⚠) |
| Servis sağlıksız sayılması | **3** ardışık başarısız prob (dakikada bir) | `HealthProbe:FailureThreshold` | WP1 |
| Giden kuyruk satır eşiği | **25** satır / ağ | `OUTBOUND_PENDING_ROWS_ALARM_THRESHOLD` | T158 (⚠) |
| Ethereum gönderim bekleme alarmı | **10.800** sn | `ETHEREUM_FEE_CAP_WAIT_ALARM_SECONDS` | T152 |
| Depozitten iade günlük tavanı | **100** USDT / ağ | `blockchain.*.deposit_refund_daily_limit_usdt` | T169a (sahip) |

**Panolar** (Grafana → Dashboards → Skinora):

- **Skinora — Networks (TRON + Ethereum)** (`skinora-networks`, 🆕): üstte `network` seçimi. Satırlar: *Her iki ağ* (servis durumu, onay bekleyen ödemeler, sıcak cüzdan son kontrol, mutabakat uyuşmazlığı, sıcak cüzdan USDT bakiye + limit, giden kuyruk + eşik, en eski bekleyen + eşik, depozitten iade + tavan, yedek ücret), *TRON* (solid blok yaşı + eşik, TronGrid hata türleri, günlük istek projeksiyonu + bütçe, TRX bakiye + taban, p95, gelen olaylar — spam token dahil, servis up, izlenen adres, takılı kilit), *Ethereum* (finalized yaşı + eşik, sağlayıcı hata oranı, ETH bakiye + taban, gönderim beklemesi + eşik, RPC p95, izleyicinin finalized'a uzaklığı, gelen olaylar, mutabakat yaşı, servis up, USDT kontratı, izlenen depozit, aylık kota tahmini ve yönteme göre CU — T180), *Erişilebilirlik* (aşağıda). Eşik çizgileri yayımlanan ayarlardan çizilir; ayar değişirse çizgi de değişir.
- **Application / Business / Integration / Security / System** panoları gerçek metrik adlarına ve iş adlarına (`skinora-blockchain-sidecar` …) bağlandı. Var olmayan iş metrikleri (aktif işlem, tamamlanma oranı, günlük hacim) ve cAdvisor'a bağlı konteyner ağ paneli kaldırıldı — backend bunları yayımlamıyor (DEFERRED_BACKLOG `BusinessMetricsNotPublished`).
- Bekçi: `scripts/grafana/dashboard-metrics.test.mjs` (CI "Script test") her pano sorgusunun ve her alarm ifadesinin, servislerin kaynakta tanımladığı bir metriği okuduğunu, iş adlarının Prometheus'ta olduğunu ve Networks panosunun her alarm değerini eşiğiyle yan yana çizdiğini sınar. Yanlış ad = boş panel; test kırmızı.

**Ölçülen erişilebilirlik (uptime):** T166'da açılış sayfasından kaldırılan sabit "%99,9" yerine artık ölçüm var: Networks panosunun *Erişilebilirlik* satırı (1) Prometheus'un servisleri kazıyabildiği zaman oranını (`avg_over_time(up[30d])`) ve (2) backend sağlık probunun her bileşeni (Steam, TRON, Ethereum servisi) sağlıklı bulduğu oranı (`avg_over_time(skinora_backend_platform_component_up[30d])`) gösterir; Prometheus saklama süresi 30 gün. Sitenin dışarıdan görünürlüğü UptimeRobot'ta (§P.5). Bu değer açılış sayfasına **geri konmadı** (öneriyle kaydedildi — ⚠): ölçüm makinenin kendi içinden yapılır ve makine düşünce ölçüm de durur; kullanıcıya gösterilecek bir sayı UptimeRobot gibi dış bir ölçümden gelmelidir.

**Bilinçli olarak alarm olmayanlar:** spam token (zincir gürültüsü, iade yok, para etkisi yok — panoda *Gelen olaylar*), izleme `STOPPED` geçişi (iptal sonrası 30 günlük izlemenin olağan sonu), Ethereum servisinin `up` serisi (servis kurulu olmayan kurulumda sürekli ateşlerdi; yapılandırılmışsa `blockchain-service-degraded` yakalar).

**Doğrulama (T172 provasında):**

| # | Adım | Beklenen |
|---|---|---|
| 1 | Grafana → Dashboards → *Skinora — Networks* — backend açıldıktan **en az 15 dk sonra** | TRON satırında solid blok yaşı 60–120 sn, Ethereum satırında finalized yaşı 13–19 dk; *Her iki ağ* satırında iki ağın sıcak cüzdan USDT bakiyesi ve 4000 limit çizgisi. Olağan "No data" (T172 provası, T172m düzeltmesi): (a) sıcak cüzdan panelleri (son kontrol, USDT bakiye/limit, TRX) backend açılışından sonraki ilk izleyici turuna kadar (`*/15`, en çok 15 dk) boştur; (b) *Mutabakat uyuşmazlığı* backend açılışından sonraki ilk 03:00Z turuna kadar, *TronGrid hata hızı* ise TRON servisi açıldığından beri hiç hata yoksa boştur. Bunların dışında "No data" panel yok (Ethereum kapalıysa yalnız Ethereum satırı boş) |
| 2 | TRON servisine geçici bozuk solid adresi ver. **`.env.trial` satırı işe yaramaz**: `docker-compose.yml` `TRON_SOLIDITY_URL`'i servise geçirmez, değişken konteynere ulaşmaz (T172 provası S13.1; aynı `up -d` backend'i de yeniden yarattı). Bunun yerine yalnız şunu içeren geçici bir override dosyası yaz: `services: skinora-blockchain-sidecar: environment: TRON_SOLIDITY_URL: http://127.0.0.1:9` → `$TRIAL -f <override> up -d skinora-blockchain-sidecar` → `$TRIAL exec skinora-blockchain-sidecar printenv TRON_SOLIDITY_URL` adresi göstermeli | ~3 dk sonra `blockchain-service-degraded` (TRON) firing (provada 3 dk 10 sn); ~6 dk sonra `tron-solid-block-stalled` pending, 2 dk sonra firing (provada toplam 8 dk 10 sn) ve Telegram + e-posta "PARA ALARMI"; `skinora_blockchain_tron_api_errors_total{error_type="network"}` artar. Geri al: override'sız `$TRIAL up -d --wait skinora-blockchain-sidecar` (`printenv` artık adresi göstermez), override dosyasını sil → alarmlar "ÇÖZÜLDÜ" — grubun en çok 5 dk'lık sırasıyla (§P.4; provada ~4 dk) |
| 3 | Ethereum **birincil** sağlayıcı URL'sini bozuk ver. Yedeği bozmak alarm üretmez: yedek yalnız birincil hata verince denenir, birincil sağlıklıyken yedeğe hiç istek gitmez, sayacı hiç oluşmaz (T172 provası S14.1: 20 dk boyunca yedeğe sıfır istek, alarm yok) | 10 dk + 10 dk sonra `ethereum-rpc-provider-failing` (`provider=<birincil>`); ödemeler yedek sağlayıcıdan sürer. Yedeği sınamak için önce birincil bozulur, sonra yedek de bozuk verilirse (ikisi bozuk) yedeğin serisi de görünür |
| 3b | Ethereum **birincil** sağlayıcı URL'sini başka zincirin (ör. ana ağ yerine Sepolia ya da tersi) URL'si yap | ERROR logu "RPC provider is on another chain"; 10 dk + 10 dk sonra `ethereum-rpc-provider-failing` (`provider=<birincil>`; `outcome="chain_mismatch"` her 30 sn'de bir sayılır); ödemeler yedekten sürer. Satırı geri al → servis yeniden başlatılınca sağlayıcı tekrar kullanılır |
| 4 | Admin S22 ekranında Ethereum sıcak cüzdan bakiyesi. **Okuma koşulu** (T172 provası S12.2, T172m): ekranı ve panoyu aynı izleyici turundan sonra oku — sıcak cüzdanın son kontrol zamanı o ağdaki son onaylı giden/gelen transferden sonra olmalı ve o ağda `PENDING` giden satır olmamalı; değilse sonraki tura (`*/15`) kadar bekle | Panodaki `bakiye ETHEREUM` ile aynı |
| 5 | **Gerçek backend ile uçtan uca** (T170 doğrulamasından devir): Ethereum sıcak adresine 4000 USDT üstü bakiye koy; backend'in Ethereum servis URL'sini geçici bozuk ver; sıcak cüzdan izleyicisinin cron'unu 2 saatten seyrek yap | Sırasıyla `hot-wallet-threshold-breached` (`network="ETHEREUM"`, `direction="upper"`), ~3 dk içinde `blockchain-service-degraded` (`network="ETHEREUM"`), 2 saat sonra `hot-wallet-monitor-stale` (`network="ETHEREUM"`); üçü de "PARA ALARMI" olarak Telegram + e-postaya. T170'te bu üç alarm yalnız C# koddaki ad ve etiketlerle beslenen yapay seriyle canlı ateşletildi; gerçek backend'in yayımladığı seriyle ateşlemesi bu adımda görülür |

### P.8 Bildirim teslimi — kaybolan satırlar ve süpürücü (T172e)

**Ne değişti:** Bildirim teslim işi (`NotificationDeliveryJob`) artık teslim satırı commit edildikten sonra kuyruğa girer; her 2 dakikada bir çalışan `notification-delivery-sweep` işi `PENDING` + hiç denenmemiş (`AttemptCount = 0`) satırları yeniden kuyruğa koyar ya da 12 saatten eskiyse göndermeden kapatır. Çöküş ve kesintide teslim **en çok bir kezdir** (gönderim başarılı olup sonuç kaydı geçici bir DB hatasıyla yazılamazsa Hangfire yeniden denemesi ikinci kez gönderir — T78'den kalma): gönderimi yarıda kalmış satır (alma kaydı yazıldı — `PENDING` + `AttemptCount ≥ 1` — ama süreç durdu ya da yeniden başlatmada gönderim iptal edildi) yeniden gönderilmez; süpürücü onu 30 dakika sonra `FAILED` + `INTERRUPTED_UNKNOWN` ile kapatır (mesaj gitmiş de olabilir, gitmemiş de). Süpürücü yalnız ilk denemede yarıda kalanı görür: 2. ya da sonraki denemede yarıda kalan satır ve deploy anında eski kodla yeniden deneme bekleyen işin satırı önceki denemenin geçici hatasıyla `FAILED` kalır, kalan yeniden denemeler gelmez, metrik artmaz (çift gönderim yok; backlog `NotificationDeliveryRetryInterruptedStamp`). Kullanıcı bildirimleri ve admin e-postaları aynı yoldan gider. Ayrıntı: 05 §7.6.

**Metrikler** (backend `/metrics`; olağan yolda dördü de düz kalır; alarm kuralı yok — backlog `NotificationDeliverySafetyNetAlerts`):

| Metrik | Artarsa |
|---|---|
| `skinora_backend_notification_delivery_requeued_total` | Bir satırın işi kaybolmuş, süpürücü yeniden kuyruğa koydu (bildirim ≤ ~4 dk gecikmeyle gider) |
| `skinora_backend_notification_delivery_expired_total` | Hiç denenmemiş satır 12 saati geçti, gönderilmeden kapatıldı (`Status = FAILED`, `LastError` `EXPIRED_NOT_SENT:` ile başlar) |
| `skinora_backend_notification_delivery_interrupted_total` | Bir gönderim yarıda kaldı (çöküş / gönderim sırasında yeniden başlatma), satır 30 dk sonra yeniden gönderilmeden kapatıldı (`Status = FAILED`, `LastError` `INTERRUPTED_UNKNOWN:` ile başlar). Deploy anında uçuşta gönderim varsa tek tük artış beklenir; deploy dışı artış süreç çöküşü demektir. Kullanıcı bildirimi gitmemiş olabilir — önemliyse (ör. admin e-postası) olayı loglardan / platform içi bildirimden kontrol et |
| `skinora_backend_notification_delivery_row_missing_total` | Bir iş satırını bulamadı (üretici işlem geri alındı ya da satır arşivlendi) |

**Loglar:** `Notification delivery sweep re-queued …` / `… closed … unsent …` / `… closed … interrupted first attempt(s) …` (uyarı, satır kimlikleriyle), `NotificationDelivery … attempt … was already claimed by this job and interrupted … not resent` (uyarı — yarıda kalan denemenin yeniden çalıştırılması), `NotificationDelivery … not found — job skipped …` (uyarı).

**Ayarlar** (backend ortamı, yeniden başlatmayla): `NotificationDeliverySweep__MinAgeSeconds` (varsayılan 120), `NotificationDeliverySweep__MaxAgeHours` (12), `NotificationDeliverySweep__InterruptedAgeMinutes` (30), `NotificationDeliverySweep__BatchSize` (200).

**Deneme yayınında ilk açılış:** günlerce `PENDING` kalmış eski satırlar (T172 provası) ilk süpürmede **kapatılır, gönderilmez** — beklenen tek seferlik bir `closed … unsent` uyarısı ve `expired_total` artışı (provada `PENDING` + `AttemptCount ≥ 1` kalmış satır varsa onlar da `INTERRUPTED_UNKNOWN` ile kapanır, `interrupted_total` artar). 12 saatten yeni hiç denenmemiş olanlar gönderilir. Kontrol — `PENDING`'de kalan her satır, hiç denenmemiş ya da yarıda kalmış:

```bash
sa_sqlcmd -I -d Skinora -Q "SELECT Status, CASE WHEN AttemptCount = 0 THEN 'never-attempted' ELSE 'attempted' END AS Attempts, LEFT(ISNULL(LastError, ''), 19) AS Code, COUNT(*) AS Rows, MIN(UpdatedAt) AS OldestTouchUtc FROM NotificationDeliveries WHERE Status = 'PENDING' OR LastError LIKE 'EXPIRED_NOT_SENT%' OR LastError LIKE 'INTERRUPTED_UNKNOWN%' GROUP BY Status, CASE WHEN AttemptCount = 0 THEN 'never-attempted' ELSE 'attempted' END, LEFT(ISNULL(LastError, ''), 19)"
```

Beklenen: ilk süpürmeden (≤ 2 dk) sonra `PENDING`/`never-attempted` satır yok ya da `OldestTouchUtc` son birkaç dakikada; `PENDING`/`attempted` satır yok ya da `OldestTouchUtc` son 30 dakikada (uçuşta / kapatılmayı bekliyor); kapatılanlar `FAILED` + `EXPIRED_NOT_SE…` ya da `INTERRUPTED_UNKNO…`. 30 dakikadan eski `PENDING`/`attempted` satır süpürücünün çalışmadığını gösterir (Hangfire panosu → `notification-delivery-sweep`).

**Doğrulama (bir sonraki prova turunda):**

| # | Adım | Beklenen |
|---|---|---|
| 1 | Backend açılış logu | `NotificationDeliverySweepJob registered with cron '*/2 * * * *'` |
| 2 | Hangfire panosu → Recurring jobs | `notification-delivery-sweep` var, son çalışması başarılı |
| 3 | Bir işlem akışı (kabul, ödeme penceresi, tamamlanma, iade/iptal) | Her bildirim için `NotificationDeliveries` satırı `SENT`; yukarıdaki sorguda kalıcı `PENDING` yok (ne `never-attempted` ne `attempted`) |
| 4 | Admin uyarısı tetikleyen bir olay (ör. ödeme hatası) | `ADMIN_PAYMENT_FAILURE` satırı `SENT`, e-posta gelir |
| 5 | Bir gönderim sürerken backend'i yeniden başlat (ya da bir bildirim tetikleyip hemen `docker compose restart backend`) | Satır ya `SENT` olur ya da `PENDING`/`attempted` kalır ve en geç ~32 dk sonra `FAILED` + `INTERRUPTED_UNKNOWN`; `interrupted_total` +1; aynı bildirim iki kez gelmez |

---

## Q. Platform Steam hesabı (T172g)

**Ne.** Steam servisi tek bir **platform Steam hesabıyla** oturum açar ve yalnız alıcının **teklif listesini** okur (`tradeoffer/new/partnerinventory`, bağlam 16 = takas korumalı, bağlam 2 = açık; 08 §2.4). Hesap hiçbir takasa katılmaz; **teklif hiçbir koşulda oluşturulmaz, gönderilmez, iptal edilmez** — oturum çerezlerini taşıyan tek HTTP istemcisi yalnız `GET /tradeoffer/new/partnerinventory/`'e izin verir, başka her istek gönderilmeden programlama hatası olarak reddedilir (`sidecar-steam/src/platform/PlatformHttpClient.ts`; statik test `platform/noOfferSending.test.ts`). Okumalar hesap başına ayrı bir kuyruktan geçer (§Q.6).

### Q.1 Hesap gereksinimleri

- **Yeni, ücretsiz, takasla ilgisiz bir hesap yeter** — ölçüldü 2026-12-08 (ölçüm C, `delivery-verification-design/evidence/b32_unrelated_account_C_2026-12-08.md`): hiç harcama yapmamış (5 $ gerekmedi), Steam Guard'sız, A ve B ile arkadaş olmayan yeni hesap, korumadaki eşyanın assetid'ini ve sertifikasını aldı. Teklif **sayfası** Steam Guard istedi, ama okunan **uç** istemedi; servis sayfayı hiç yüklemez, yalnız adresini `Referer` olarak gönderir (T172h — `Referer`'sız istek 401 alır, 08 §2.4.1).
- Envanteri ve cüzdanı **boş** kalır; hesapla takas, alım, satım yapılmaz; başka bir yerde oturum açılmaz.
- Parolası sahipte (parola yöneticisi). Parola ve (varsa) mobil doğrulayıcı sırrı **hiçbir yerde saklanmaz** — servis yalnız yenileme belirtecini (refresh token) taşır (T172g sahip kararı K1, 2026-12-08).
- **Yedek hesap:** aynı koşullarla ikinci bir hesap açılır ve parolası aynı yerde saklanır; birincisi yasaklanır ya da kilitlenirse §Q.5 adımlarıyla ona geçilir.
- **Doğrulanmadı:** hesabın yaşı / sınırlı (limited) olması ileride erişimi değiştirir mi; Steam'in otomatik oturumlu okumaya tepkisi (hesap yasağı riski — okumalar düşük hızda tutulur, §Q.6).

### Q.2 İlk giriş — giriş aracı

Araç `sidecar-steam/src/tools/platformLogin.ts` (imajda `dist/tools/platformLogin.js`). Platform türü **WebBrowser**: belirtecin hedef kitlesi `web` (steam-session README "EAuthTokenPlatformType"). Etkileşimlidir; hesap adı ve parola terminalde girilir (parola ekrana yansımaz). **Steam Guard (T172h):** Steam'in sunduğu her yol desteklenir — telefondaki Steam uygulamasında onay ve e-postadaki bağlantıyla onay **kod sorulmadan** beklenir; kod da sunuluyorsa (mobil doğrulayıcılı hesap: Steam hem onay hem kod sunar, 2026-12-09 ölçüldü) ekran "uygulamada onaylayın ya da kodu yazın — hangisi önce" der: uygulamada onaylarsanız kod sorusu kendiliğinden kapanır; kodu yazarsanız gönderilir. Kod reddedilirse ve onay hâlâ mümkünse yeniden sorulur; onay zaten geldiyse oturum kaybolmaz. Girdi kapanırsa (kod yazılmadan terminal kapanır) araç onayı beklemeye devam eder. **Süre: 5 dakika** — onay sunulduğunda (ve `--qr`'de) steam-session yoklamaya hemen başlar; onaylamak, taramak ya da kodu yazmak bu süreye girer. Kütüphanenin varsayılanı 30 sn'dir (e-postayı açıp bağlantıya tıklamaya yetmez), araç onu ilk yoklamadan önce 5 dakikaya çıkarır (T172h doğrulama düzeltmesi). Süre dolarsa araç `Login timed out … — start again.` der; aracı baştan çalıştırın. Steam'in bekleyen bir girişe kendi koyduğu süre ölçülmedi; Steam daha önce keserse araç `Login failed: …` der. `--qr` ile hesap adı/parola yerine bir QR adresi yazılır (yalnız mobil doğrulayıcılı hesap; adresi **bu makinede** QR'a çevirin, ör. `qrencode -t ansiutf8 '<adres>'` — dış bir siteye yapıştırmayın). Çıktı **yalnız** belirteç dosyasıdır (geçici dosyaya `0600` ile yazılıp yerine taşınır); ekrana belirteç değil, hesabın SteamID'si ve belirtecin bitiş tarihi yazılır. Araç belirteci servisin kurallarıyla denetler (§Q.3); uymayan belirteç yazılmaz.

**Windows'ta birinci yol host'tur (T172h).** 2026-12-09 deneme yayını kurulumunda konteyner yolu (`docker compose run … platformLogin.js`) PowerShell penceresinde **hiçbir soru göstermedi** (konteyner süreci girdi bekliyordu, ekran boştu); host'ta `npx tsx` ile çalıştı. Host'ta Node 20+ gerekir; belirteç dosyası yine yalnız `--out` dosyasına yazılır.

```powershell
# Windows (birinci yol) — repo kökünden, PowerShell:
cd sidecar-steam; npm ci; npx tsx src/tools/platformLogin.ts --out ..\secrets\trial\steam_platform_refresh_token.txt   # deneme yayını
#                                                         --out ..\secrets\steam_platform_refresh_token.txt          # üretim
```

```bash
# Linux sunucu — konteyner yolu (Linux sunucuda DOĞRULANMADI; çıktı gelmezse host yoluna geçin):
# (dosya secrets/ altında var olmalı — boş olabilir; compose onsuz dizin açar)
docker compose -f docker-compose.yml run --rm --no-deps -v "$PWD/secrets:/out" \
  skinora-steam-sidecar node dist/tools/platformLogin.js --out /out/steam_platform_refresh_token.txt
# Deneme yayını (§K.4'teki $TRIAL):
$TRIAL run --rm --no-deps -v "$PWD/secrets/trial:/out" \
  skinora-steam-sidecar node dist/tools/platformLogin.js --out /out/steam_platform_refresh_token.txt
# Host'ta Node 20+ varsa, konteynersiz:
(cd sidecar-steam && npm ci && npx tsx src/tools/platformLogin.ts --out ../secrets/steam_platform_refresh_token.txt)
```

**Ölçülen:** host yolu Windows'ta çalıştı (2026-12-09, platform hesabı C, mobil onay — o gün geçici bir kopyayla; T172h'den sonra repo aracı aynı yolu destekler). **Doğrulanmadı:** konteyner yolu Linux sunucuda; T172h sürümünün gerçek girişi (yönetici, deneme yayınında).

### Q.3 Sır dosyası

| | |
|---|---|
| Dosya | `secrets/steam_platform_refresh_token.txt` · deneme yayını `secrets/trial/steam_platform_refresh_token.txt` |
| Bağlanan | **yalnız** `skinora-steam-sidecar`, `/run/secrets/steam_platform_refresh_token` (`scripts/compose-secrets.test.mjs` sabitler); backend ve Steam taklidi görmez |
| Boş dosya | Servis açılır (T172g sahip kararı K6): teklif listesi ucu 503 `PLATFORM_SESSION_NOT_CONFIGURED`, `/health` `steam-platform-session: degraded`, `skinora_steam_platform_session_up 0` → `steam-platform-session-down` alarmı. Satıcı tarafı envanter okumaları ve trade-hold çalışmaya devam eder |
| Değişken | `STEAM_PLATFORM_REFRESH_TOKEN` yalnız `NODE_ENV=development\|test`; başka her yerde servis açılmaz (`CREDENTIAL_IN_ENV`). Dosya + değişken: `CREDENTIAL_AMBIGUOUS` (açılmaz) |
| Dosyanın yerinde dizin | `CREDENTIAL_UNREADABLE` — servis açılmaz (Docker'ın eksik kaynak tuzağı, `secrets/README.md`) |
| Biçim bozuk / süresi dolmuş | JWT değil, `aud` içinde `web` ya da `derive` yok, `sub` SteamID64 değil, `exp` geçmiş → `CREDENTIAL_INVALID`. Servis **açılır**, oturum `down` kalır (süresi konteyner kapalıyken dolan bir belirteç satıcı okumalarını da durdurmasın diye) |
| İzinler (Linux) | `chmod 600 secrets/steam_platform_refresh_token.txt` (servis root olarak okur) |

Belirteç ve çerezler hiçbir log satırına, metrik etiketine ya da hata gövdesine yazılmaz; açılış satırı yalnız kaynağı (`platformTokenSource`), hesabın SteamID'sini ve bitiş tarihini yazar. Bu sır çevrimdışı yedeğe (§L.4) girmez: kaybolursa §Q.2 yeniden yapılır.

### Q.4 Sağlık, metrikler, alarmlar

Oturum açılışta `getWebCookies()` ile kurulur (steam-session README: belirteç atanıp çağrılınca parola/2FA istemeden web çerezleri gelir), `steamLoginSecure` çerezinin kalan ömrünün **yarısında** yenilenir. Steam bir okumaya oturumsuz cevap verirse (giriş sayfasına yönlendirme, 401/403, JSON yerine HTML) oturum bir kez yenilenir ve istek bir kez tekrarlanır. 401 `missing required parameter` `Referer`'sız isteğe de gelir; servis `Referer`'ı her isteğe koyduğu için 401 oturumsuz sayılır (T172h, 08 §2.4.1) — `PLATFORM_SESSION_COOKIES_REJECTED` görülürse önce çalışan imajın T172h içerdiğini doğrulayın. İki ayrı sayaç vardır:

- **Yenileme hatası** (`getWebCookies` hata verir): 1 → 2 → 4 → … → 30 dk arayla yeniden denenir; **üst üste 3 hata → `down`** (log `PLATFORM_SESSION_REFRESH_FAILED`). Steam 30 saniyede cevap vermezse o deneme de hatadır (T226); eskiden yenileme hiç bitmez, alarm da çalmazdı.
- **Steam taze çerezi reddeder** (yenilemeden sonra tekrarlanan istek yine oturumsuz): her çerez takımı bir kez sayılır; sayaç `getWebCookies` başarısıyla **sıfırlanmaz**, yalnız Steam bir sayfayı oturumla kabul edince sıfırlanır. Bir reddedilmeden sonraki yenileme 1 → 2 → 4 → … → 30 dk bekler; bu arada oturumsuz cevap alan okuma yenileme yapmadan `PLATFORM_SESSION_DOWN` döner (okuma başına `getWebCookies` yok). **Üst üste 3 reddedilen takım → `down`** (log `PLATFORM_SESSION_COOKIES_REJECTED`; sağlık `degraded`, `skinora_steam_platform_session_up` 0). `down`'dayken yeni çerez almak oturumu açmaz; bekleme dolunca tek bir okuma deneme olarak gider, Steam sayfayı kabul ederse oturum `up`'a döner (log `PLATFORM_SESSION_ACCEPTED_AGAIN`).

```bash
docker compose -f docker-compose.yml logs skinora-steam-sidecar | grep -o '"platformTokenSource":"[a-z]*"\|PLATFORM_[A-Z_]*' | sort | uniq -c
# Beklenen: "platformTokenSource":"file" ve PLATFORM_SESSION_REFRESHED (açılışta ve sonra ~yarı ömürde)
docker compose -f docker-compose.yml exec skinora-steam-sidecar wget -qO- http://127.0.0.1:5100/health
# Beklenen: checks içinde {"name":"steam-platform-session","status":"healthy",...}
docker compose -f docker-compose.yml exec skinora-steam-sidecar wget -qO- http://127.0.0.1:5100/metrics | grep '^skinora_steam_platform\|partner_inventory'
```

**Sağlık asla `unhealthy` olmaz** (yalnız `healthy`/`degraded`, HTTP 200): `unhealthy` 503 döner, backend bunu Steam kesintisi sayar ve **bütün** işlem sürelerini `STEAM_OUTAGE` ile dondurur; oysa platform oturumunun kaybı yalnız alıcı tarafını körleştirir ve o durumda para zaten park kalır (hazır-onayı reddeder, teslim/mutabakat bekler). Uyarıyı bu yüzden sağlık değil, alarm verir:

| Alarm (`infra/grafana/provisioning/alerting/rules.yml`) | Koşul | Ne yapılır |
|---|---|---|
| `steam-platform-session-down` (critical) | `skinora_steam_platform_session_up` 10 dk 0 | Log'daki nedene bak: `PLATFORM_SESSION_NOT_CONFIGURED` → §Q.2; `PLATFORM_REFRESH_TOKEN_INVALID` / `_EXPIRED` → §Q.2 (yeniden giriş); `PLATFORM_SESSION_REFRESH_FAILED` (Steam'e erişim / Steam reddi) → Steam durumu, ağ; sürerse yeniden giriş, o da olmazsa yedek hesap (§Q.5); `PLATFORM_SESSION_COOKIES_REJECTED` (Steam çerez veriyor ama okumada kabul etmiyor — hesap kısıtı ya da Steam tarafı değişiklik olabilir) → yeniden giriş, o da olmazsa yedek hesap (§Q.5) |
| `steam-platform-token-expiring` (warning) | `skinora_steam_platform_refresh_token_expires_in_seconds` < 30 gün | §Q.5 "Yenileme" |

Diğer metrikler: `skinora_steam_partner_inventory_reads_total{result="read|invalid_link|unreadable|rate_limited"}`, `skinora_steam_queue_depth{queue="platform"}`, `skinora_steam_platform_cooldown_seconds` (429 soğumasında kalan saniye).

### Q.5 Yenileme, sızıntı, yedek hesaba geçiş

- **Yenileme (belirteç bitmeden).** WebBrowser belirteci kendini yenileyemez (steam-session README "renewRefreshToken": WebBrowser'da `AccessDenied`) — elle yeniden giriş: §Q.2'deki komut aynı dosyanın üstüne yazar → `docker compose -f docker-compose.yml up -d --force-recreate skinora-steam-sidecar` → §Q.4 doğrulaması. Belirtecin ömrü belgede yok (**doğrulanmadı**; topluluk ~200 gün diyor) — gerçek bitiş açılış satırında ve `…_expires_in_seconds` metriğinde.
- **Sızıntı (belirteç dosyası başkasının eline geçtiyse).** (1) Steam'de platform hesabıyla: Steam Guard'ı yönet → **tüm diğer cihazların yetkisini kaldır** ve parolayı değiştir; (2) §Q.2 ile yeni belirteç, servisi yeniden oluştur; (3) eski dosyanın kopyalarını sil. **Doğrulanmadı:** cihaz yetkisi kaldırma / parola değişiminin eski yenileme belirtecini gerçekten geçersiz kıldığı — emin olunamıyorsa yedek hesaba geçin ve sızan hesabı bırakın (hesapta para ya da eşya yok; belirteç yalnız okuma yetkisi taşır ama hesabın web oturumudur).
- **Yedek hesaba geçiş.** §Q.2'yi yedek hesapla çalıştırın (aynı dosya), servisi yeniden oluşturun, §Q.4 ile doğrulayın. Kuyruk ve soğuma hesap başınadır; geçişte sıfırlanır.

### Q.6 Hız sınırı

Okumalar anonim Community kuyruğundan **ayrı** bir kuyruktan geçer (ölçüm 2026-12-08, `b32_ratelimit_partnerinventory_2026-12-08.md`: aynı IP'den oturumsuz okuma 200 alırken oturumlu okuma 429 aldı; 4–20/dk'da 52 istek temiz, ~30 hızlı istekten sonra 429, engel son 429'dan 30–60 sn sonra kalktı). Bir okuma = bağlam 16 + bağlam 2 = en az 2 istek (sayfa başına bir istek daha).

| `.env` (`docker-compose.yml` servise geçirir) | Servis değişkeni | Varsayılan |
|---|---|---|
| `STEAM_SIDECAR_PLATFORM_REQUESTS_PER_MINUTE` | `STEAM_PLATFORM_REQUESTS_PER_MINUTE` | 12 (temiz ölçülen 20/dk'nın %60'ı) |
| `STEAM_SIDECAR_PLATFORM_COOLDOWN_SECONDS` | `STEAM_PLATFORM_COOLDOWN_SECONDS` | 60 |

429'da istek **tekrarlanmaz** (okuma `RATE_LIMITED` döner); hesap soğumaya girer, üst üste 429'da 60 → 120 → 240 → … en çok 600 sn. Soğumadaki ya da kuyrukta okumanın başından itibaren 20 sn'yi aşacak istek hemen `RATE_LIMITED` döner (backend istemcisi 30 sn'de keser). Üretim IP'si (veri merkezi) ev IP'sinden sıkı olabilir — ilk haftada `rate_limited` sayacı izlenir, gerekirse değer düşürülüp servis yeniden oluşturulur.

**Dil başlığı (T172q, ⚠ PARA).** Steam servisinin Steam'e giden **her** isteği `Accept-Language: en-US` taşır (tek kaynak `sidecar-steam/src/steamRequestHeaders.ts`, 08 §2.5a). Başlık verilmezse Node `fetch` `accept-language: *` gönderir; sunucu IP'sinde (2026-12-18, yönetici ölçümü) bu başlıkla envanter 9/9 ve profil XML'i 5/5 **429** aldı, teklif listesi `RATE_LIMITED` döndü; yalnız `Accept-Language: en-US` eklenince envanter 2/2 200 (`INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md` §10). Yani sunucuda süreklileşen 429'u **hız ayarı sanıp değeri düşürmeden önce** isteklerin başlığı taşıdığına bakılır: çalışan imaj T172q'yu içeriyor mu (`$TRIAL images` / imajın commit'i), ve aynı URL'ye konteynerden `wget` 200 alıyor mu. T172q kurulumu yalnız `skinora-steam-sidecar` imajını değiştirir (§K.10 "Kod güncelleme" adım 4'te `$TRIAL build skinora-steam-sidecar`, adım 5); kurulumdan sonra üç gerçek okuma — açık envanter (`/api/inventory/<id>`), profil (`/api/account-limited/<id>`), teklif listesi (`/api/partner-inventory/<id>`) — 200 / `READ` vermelidir. Değer ölçülmüş değerdir; sunucu IP'sinden yeni ölçüm olmadan değiştirilmez.

## R. Duran arka plan işi — iş zinciri (T223, ⚠ PARA)

Üç iş kendini her turda yeniden kurar: `outbox-dispatcher` (5 sn; ödeme olayları ve bildirimler), `deadline-scanner` (30 sn; süresi dolan işlemler), `heartbeat` (30 sn; yeniden başlatmada süre telafisi). Hangfire'ın zamanlayıcısı bir veritabanı kopmasında bu işleri kuyruğa koyamayabilir (09 §13.4). Backend'in bekçisi onları kendiliğinden geri getirir; bu bölüm, bekçi de yetmediğinde ya da **T223 kurulmamış bir sürüm** çalışırken içindir. T226'dan beri bekçi düzenli işlere de bakar: ödeme gönderimi, teslim doğrulaması, mutabakat ve ötekiler.

### R.1 Alarm geldiyse

| Alarm | Ne demek | Ne yapılır |
|---|---|---|
| `job-chain-stopped` (`chain`) | Zincir 5 dakikadır çalışmadı; bekçi 2. dakikada yeniden başlatmayı denedi | R.2 sorguları. Üç zincir birden: veritabanına ulaşılamıyor ya da bekçinin kendisi durdu (üç değeri de o yazar); önce veritabanına bakın. Backend durduysa bu alarm değil `backend-down` çalar: ölçümler kaybolur. Tek zincir: Hangfire panosunda o iş `Processing`'de mi takılı; değilse backend'i yeniden başlatın. Süre tarayıcısının tek turu 5 dakikayı aşarsa da çalar, tur bitince kapanır |
| `outbox-not-draining` | İşlenmemiş en eski olay 5 dakikadan eski | `job-chain-stopped` da varsa kök neden odur. Yoksa dağıtıcı çalışıyor ama kendi kilidini alamıyor: R.3, kilit adı `outbox-dispatcher` (bu kilit için bekleme süresi farklıdır). Uzun bir kesintiden sonra birikmiş kuyruk erirken de bir kez çalabilir |
| `job-scheduler-stalled` (`scheduler`) | Hangfire vakti gelen işleri kuyruğa koymuyor | `delayed`: bekçi işleri 20–30 sn geç koyar, sistem çalışır; R.3 ile kilidi açın. `recurring` (T226): ödeme gönderimi, teslim doğrulaması ve mutabakat gibi işleri de bekçi koyar; her iş vaktinden 30–40 sn geç çalışır, **T226'sız sürümde bu işler durur, R.3 hemen**. İki durumda da kilidi R.3 ile açın |
| `recurring-job-closed` (`recurring_job`; T226) | Hangfire bu düzenli işi art arda altı kez kuyruğa koyamadı ve kapattı. Bekçi işi açıp hemen kuyruğa koyar | Tek seferse iş dönmüştür: alarm 15 dakikada söner, backend log'undaki `had been switched off by Hangfire` satırından nedeni okuyun (çoğunlukla veritabanı kopması). Sönmüyorsa iş açılamıyor ya da yeniden kapanıyor: `Recurring job … could not be queued` satırındaki hatayı giderin, sonra R.3 |
| `restart-recovery-pending` (T226) | Backend kapalıyken geçen süre açık işlemlere eklenemedi; ekleme 10 saniyede bir yineleniyor. O ana kadar hiçbir işlemin süresi dolmaz; ödeme, teslim ve iade işleri çalışır | Backend log'unda `Restart recovery failed` satırındaki hatayı giderin; ilk başarılı denemede alarm söner (log `Restart recovery applied`). Yeniden başlatmak kesintiyi unutturmaz. **`SystemHeartbeats` satırına elle dokunmayın:** kesintinin tek kaydıdır. Alarm sürerken acil bekletme kaldırılamaz ve bakım kapatılamaz: uçlar 503 `RESTART_RECOVERY_PENDING` döner, hiçbir şey yazmaz; alarm sönünce yeniden deneyin. Bekletme koymak, bakım açmak ve bekletmedeki işlemi iptal etmek çalışır |

Bekçinin yaptıkları log'da: `Job chain … had not run since` (zincir yeniden başlatıldı) , `delayed-job scheduler left … due job(s) unqueued` (gecikmeli işler kuyruğa kondu) ve `recurring-job scheduler left … due job(s) unqueued` (düzenli işler kuyruğa kondu). **İş bilerek durdurulacaksa** ayarından durdurulur (ör. §M, §N.8) ya da kaydı silinir; bekçi yalnız vakti geçmiş ya da hatayla kapanmış işe dokunur. Sayıları "Skinora — Application Metrics" panosunda. Arada bir görülmesi zararsızdır; sürekliyse veritabanı bağlantısı kopuyor demektir.

**İş kuyruktan alınırken bağlantı koparsa.** O iş kaybolmaz: en çok 5 dakika bekler (Hangfire `SlidingInvisibilityTimeout`), sonra bir kez çalışır. Üç zinciri bekçi zaten yaklaşık 2. dakikada yeniden kurar. Ödeme süresinin dolması işinin yedeği 30 saniyelik süre tarayıcısıdır. Ödeme süresi uyarısının yedeği yoktur, 5 dakika geç gidebilir. Bu hâlin alarmı yoktur; kopma bir zinciri vurduysa izi log'daki `had not run since … a new link was queued` satırı ve `skinora_backend_job_chain_revived_total` sayacıdır, öteki işlerde iz kalmaz. Yapılacak bir şey yoktur; bekleme 5 dakikayı aşarsa Hangfire panosunda işçilere bakın.

### R.2 Zincir ölmüş mü (salt okur; T223'süz sürümde de çalışır)

```sql
-- 1) Heartbeat: birkaç dakikadan eskiyse zincir ölü.
SELECT DATEDIFF(SECOND, LastHeartbeat, GETUTCDATE()) AS HeartbeatAgeSeconds FROM SystemHeartbeats;
-- 2) Outbox: en eski bekleyen; sağlıklı sistemde birkaç saniye, bekleyen yoksa NULL.
SELECT COUNT(*) AS Pending, DATEDIFF(SECOND, MIN(CreatedAt), GETUTCDATE()) AS OldestSeconds
FROM OutboxMessages WHERE Status = 'PENDING';
-- 3) Vakti geçtiği hâlde kuyruğa girmemiş gecikmeli işler; sağlıklı sistemde 0.
SELECT COUNT(*) AS Overdue FROM HangFire.[Set]
WHERE [Key] = 'schedule' AND Score < DATEDIFF(SECOND, '1970-01-01', GETUTCDATE()) - 30;
-- 4) Üç zincirin canlı halkası; bir iş hiç görünmüyorsa zinciri ölü. T223'süz sürümde
--    yeniden başlatma sayısı kadar fazlası olabilir.
SELECT COALESCE(JSON_VALUE(InvocationData, '$.t'), JSON_VALUE(InvocationData, '$.Type')) AS Job, StateName, COUNT(*) AS Links
FROM HangFire.Job
WHERE StateName IN ('Scheduled', 'Enqueued', 'Processing')
  AND (InvocationData LIKE '%IOutboxDispatcher%' OR InvocationData LIKE '%IDeadlineScannerJob%' OR InvocationData LIKE '%IHeartbeatJob%')
GROUP BY COALESCE(JSON_VALUE(InvocationData, '$.t'), JSON_VALUE(InvocationData, '$.Type')), StateName;
```

Backend log'unda izi: `5 state change attempt(s) failed due to an exception, moving job to the FailedState` ve ardından `DelayedJobScheduler recovered from the Faulted state`. **İkinci satır düzeldi demek değildir:** zamanlayıcının kilidi ölü oturumda kaldıysa sonraki zaman aşımları yalnız Debug düzeyinde yazılır.

**T223'süz sürümde çözüm:** R.3, sonra backend'i yeniden başlatın (açılış üç zinciri de yeniden kurar). Kuyruktaki kayıtlar kaybolmaz. **Dikkat:** heartbeat uzun süre ölü kaldıysa açılış o süreyi kesinti sayar ve açık işlemlerin sürelerini o kadar uzatır; önce 1. sorgunun sonucunu not edin.

### R.3 Kilidi tutan oturum

```sql
SELECT l.request_session_id AS session_id, l.resource_description, s.status, s.last_request_end_time, s.host_name, s.program_name
FROM sys.dm_tran_locks l
JOIN sys.dm_exec_sessions s ON s.session_id = l.request_session_id
WHERE l.resource_type = 'APPLICATION' AND l.request_status = 'GRANT';
```

- `HangFire:locks:schedulepoller` gecikmeli, `HangFire:recurring-jobs:lock` düzenli işlerin kilididir (ikincisinde `locks:` yoktur); `outbox-dispatcher` dağıtıcının kendisidir.
- Sorgu adı `0:[ad]:(özet)` biçiminde ve adın yalnız ilk 32 harfiyle gösterir. Yukarıdaki üç ad sığar, köşeli parantezin içiyle birebir eşleşir; kesilmiş görünenler (`HangFire:skinora:job-chain-claim`, `HangFire:lock:recurring-job:…`) ve `HangFire:job:<no>:state-lock` başka kilitlerdir, bu adımda aranmaz. Tek istisna bekçinin kendi kilididir (aşağıda).
- **İki zamanlayıcı kilidi:** sağlıklı sistemde bir an görünür ve gider. **Aynı `session_id` bir dakika arayla iki sorguda da duruyor ve `last_request_end_time` ilerlemiyorsa** oturum ölüdür.
- **`outbox-dispatcher`:** dağıtıcı kilidi tur boyunca tutar ve o oturumda başka sorgu çalıştırmaz; bir dakikayı aşan **canlı** tur da ölü görünür. Önce Hangfire panosunda (§G.5'teki adres) `Processing` listesine bakın: aynı `IOutboxDispatcher` işi orada duruyorsa tur sürüyordur, kapatmayın. Orada değilse (ya da yalnız bir an görünüp gidiyorsa) ve aynı `session_id` **15 dakika** arayla iki sorguda da duruyorsa oturum ölüdür. Canlı turun oturumu yanlışlıkla kapatılırsa para kaybolmaz (aynı olay iki kez etki etmez), ama iki tur üst üste binebilir.
- Oturum ölüyse kapatın: `KILL <session_id>`. Kilit düşer, zamanlayıcı en geç bir dakikada döner. Kilit bilgisini tutmaz, yarım iş bırakmaz; o oturumun açık bir işlemi varsa geri alınır.
- **Düzenli bir işin kendi kilidi** de ölü oturumda kalabilir; bekçi 2 dakika sonra onsuz devam eder (log `The lock of recurring job … is held by another session`). Oturum ölü değil de takılıysa o iş bir tur iki kez çalışabilir; zararsızdır (09 §13.5). Aynı satır sürerse zamanlayıcı kilitlerindeki ölçüyle o oturum da kapatılır.
- **Bekçinin kendi kilidi (T229):** `HangFire:skinora:recurring-job-rescue:<iş>`; sorguda kesilmiş görünür: `HangFire:skinora:recurring-job-r`. Bekçi bu kilidi atlamaz (atlarsa iş iki kez kuyruğa girebilir), alamayınca `… another session holds its rescue lock …` yazar. Satır ilk seferde hemen, kilit sürdükçe saatte bir yazılır; kilit el değiştirirse hemen yeniden yazılır. Tek satır kaldıysa ve iş çalışıyorsa öteki bekçi yavaştır, bir şey yapmayın. İş hâlâ çalışmıyorsa ya da satır bir saat sonra yinelendiyse o adı taşıyan oturumu zamanlayıcı kilitlerindeki ölçüyle bulup kapatın; bekçi bir sonraki geçişte işi kuyruğa koyar.
- **Günlük mutabakatın kendi kilidi (T229):** `HangFire:skinora:blockchain-reconciliation`; sorguda kesilmiş görünür: `HangFire:skinora:blockchain-reco`. Aynı anda tek tur koşsun diyedir. Ölü oturumda kalırsa her tur atlanır: Hangfire panosunda iş *Deleted* görünür, log yazılmaz; `reconciliation-overdue` son başarılı turdan 26 saat 15 dakika sonra çalar (§J.2). Canlı tur da kilidi tutar ve bir saati bulabilir: önce panoda `Processing` listesine bakın, mutabakat işi orada duruyorsa kapatmayın. Orada değilse ve aynı `session_id` **15 dakika** arayla iki sorguda da duruyorsa oturumu kapatın; sonraki tur kendiliğinden koşar.
- Oturum bulunamıyor ama iş yine çalışmıyorsa backend'i yeniden başlatın. Veritabanı uzun süre kapalı kaldıysa önce 5 dakika bekleyin: Hangfire'ın işçileri hatadan sonra giderek uzayan aralıkla (en çok 5 dk) yeniden dener, bu sürede kuyruktaki iş de bekler.

**Doğrulanmadı:** R.2 ve R.3 sorguları yerel SQL Server'da (LocalDB) denendi, sunucuda denenmedi.

---

## S. Sonucu belirsiz gönderim ve başarısız satırı yeniden gönderme (T179, ⚠ PARA)

Bu bölüm iki iş içindir: (1) paranın gidip gitmediği **bilinmeyen** satırın sonucunu bulup kayda geçirmek (S.1–S.5), (2) **gitmediği kanıtlanmış** satırı yeniden göndermek (S.6). Yanlış karar parayı iki kez gönderir. **Kanıt eksik, okunamıyor ya da çelişkiliyse satıra dokunulmaz**; para platformda durur, kaybolmaz.

**Hangi satırda ne yapılır:**

| Satır | Anlamı | Yol |
|---|---|---|
| `PENDING` ya da `FAILED`, hash boş, `DispatchStartedAt` dolu | Belirsiz: istek imza servisine gitti, cevap gelmedi | S.2 → S.3 → S.4 ya da S.5 |
| `FAILED`, hash boş, not `POST_RESTORE_DUPLICATE` | Belirsiz: geri yüklemede elle kapatılmış (§N.8) | aynı |
| `FAILED`, hash dolu, **Ethereum** | Zincirde geri döndü | S.6 |
| `FAILED`, hash dolu, **TRON** | Son deneme geri döndü; **önceki bir deneme gitmiş olabilir** | S.7, sonra S.6 |
| `FAILED`, hash ve damga boş | İmzalanmadan reddedildi (TRON'da eski satırda yine arama gerekir) | S.6; araç kendisi arar |
| `FAILED`, not `REFUND_SUPERSEDED_PAYOUT` | Ödeme gönderilmeden iade için kapatıldı | Yapılacak iş yok |

**İki kişi gerekir.** Biri (hazırlayan) kanıtı toplar ve dosyayı doldurur; **başka** biri (onaylayan) aynı kanıta kendisi bakar, sonra çalıştırılır. İkisinin de sitede hesabı olmalıdır (`Users.Id` kayda yazılır).

Komutlar sunucuda, repo kökünde, §K.10'daki `$TRIAL` ve §N.6 adım 4'teki `sqlq` tanımıyla koşar. Bütün saatler **UTC**'dir: `date -u +%Y-%m-%dT%H:%M:%S`.

### S.1 Satırları listeleyin (yalnız okur)

```bash
sqlq -d Skinora -i /dev/stdin < scripts/db/list-unsettled-outbound-rows.sql
```

Satır başına bir JSON satırı gelir. `Kind`: `UNKNOWN_OUTCOME` (belirsiz) ya da `TRON_FAILED_HASH` (S.7). Çıktıyı saklayın; sonraki adımlarda satırın değerleri **buradan kopyalanır**. Liste boşsa yapılacak iş yoktur.

`SearchSinceMs`, TRON aramasının başlangıcıdır: `DispatchStartedAt` ile `CreatedAt`'in erken olanından **bir saat öncesi** (araç da oradan başlar; sunucu saati zincirden ileri olabilir). `POST_RESTORE_DUPLICATE` satırında işlemin oluşma anından bir saat öncesi: o satır geri yüklemeden sonra yazılmıştır, ödeme ondan eski olabilir.

**Gönderen hesap** = `FromAddress`. Gönderim işi onu damgayla (`DispatchStartedAt`) **aynı anda** kaydeder, yani damgalı satırda son denemenin gerçek hesabıdır (T179'dan sonra damgalanan satırlarda). **T179 kurulmadan önce damgalanmış satır** ve T172t'den önceki TRON satırı (S.7) için, ağın sıcak cüzdanı bir kez bile değiştiyse, satıcı ödemesinin kanıtı eski ve yeni **bütün** sıcak cüzdanlarda okunur; biri bile doluysa ya da okunamıyorsa "gitmedi" yazılmaz. Boşsa: satıcı ödemesinde ağın sıcak cüzdanı (yönetici paneli, Cüzdanlar); iadede ve toplamada `DepositAddress`; toplaması `CONFIRMED` işlemin alıcı iadesinde (`BUYER_REFUND`) **iki ağda da** sıcak cüzdan (TRON: T220). Toplama hâlâ yoldaysa ya da sonucu belirsizse gönderen bilinemez: önce toplama satırı çözülür. S.3 **bu** hesap için okunur ve üç sonuçta da `@sender`'a yazılır: yanlış hesap için okunan kanıt hep temiz görünür. Göndereni boş, sıcak cüzdandan çıkan satırda panelin **bugünkü** adresi `@panelHotWallet`'a da yazılır. Ağın sıcak cüzdanı bir kez değiştiyse göndereni boş satırın hangisinden çıktığı kayıttan bilinemez; SQL de araç da reddeder (`Msg 51045`, `ROW_TRANSFER_UNRESOLVED`), proje sahibine sorulur.

**Token:** `WRONG_TOKEN_REFUND` satırında zincirde giden token `ActualTokenAddress`'tekidir, `Token` alanı değil.

### S.2 Gönderimi durdurun, bekleyin, servisi yeniden başlatın

1. Yönetici paneli → Ayarlar → `outbound.dispatch_paused` = `true`. Bütün ağların gönderimi durur, satırlar bekler. Saati not edin.
2. **En az 300 saniye bekleyin** (backend'in tek gönderim isteği bu kadar sürebilir; `TransferTimeoutSeconds` büyütülmüşse o kadar). Anahtar süren isteği kesmez.
3. Satırın ağının imza servisini yeniden başlatın ve saati not edin — `serviceRestartedAt` budur:

   ```bash
   $TRIAL restart skinora-blockchain-sidecar                       # TRON
   $TRIAL --profile ethereum restart skinora-ethereum-sidecar      # Ethereum
   date -u +%Y-%m-%dT%H:%M:%S
   ```

   Neden: backend beklemeyi bıraksa da servis eski isteği sürdürüyor ve sonradan imzalıyor olabilir. Kanıt **yeniden başlatmadan sonra** okunur.

`outbound.dispatch_paused`, S.4 / S.5 bitip denetlenene kadar **açık kalır**. Yordam 30 dakikayı geçerse `outbound-dispatch-paused` alarmı çalar; beklenir.

### S.3 Kanıt: para gitti mi?

Aşağıdaki sorgular yalnız okur, imzalamaz. `wget` hata verirse (`server returned error`) **cevap yok** demektir, "bulunamadı" değil: bekleyip yeniden sorun, gelmezse satıra dokunmayın.

**TRON**

1. Yeniden başlatmadan sonra **en az 10 dakika** bekleyin.
2. Aynı gönderimi zincirde arayın. `<...>` alanlarını S.1 çıktısından doldurun; `sinceMs` = `SearchSinceMs`:

   ```bash
   $TRIAL exec -T skinora-blockchain-sidecar sh -c 'wget -qO- \
     --header "Content-Type: application/json" \
     --header "X-Internal-Key: $(cat /run/secrets/blockchain_sidecar_internal_key)" \
     --post-data "$1" http://127.0.0.1:5200/api/transfer/search' sh \
     '{"network":"TRON","token":"<USDT|USDC>","from":"<gönderen>","to":"<ToAddress>","amount":"<Amount>","sinceMs":<SearchSinceMs>}'
   date -u +%Y-%m-%dT%H:%M:%S        # evidenceReadAt
   date -u -d @$(( <solidBlockTimestampMs> / 1000 )) +%Y-%m-%dT%H:%M:%S   # tronSolidBlockAt
   ```

   Token kontratı ayarı sonradan değişmişse de arama geçerlidir: liste kontrata göre süzülmez, yalnız ayardaki **öteki** token'ın gönderimleri atlanır. Tanınmayan bir kontratın kaydı `matches`'e girer; gezginde bakın.

   `matches`: bu göndericiden bu alıcıya, tam bu tutarda başarılı gönderimler. `solidBlockTimestampMs`: cevabın zincirin hangi anına kadar tam olduğu; **yeniden başlatmadan 60 saniyeden fazla sonra** olmalıdır, değilse bekleyip yeniden sorun.
3. `matches` doluysa her hash'in **başka bir satıra ait olup olmadığına** bakın (aynı satıcıya aynı tutarda iki satış olabilir):

   ```bash
   sqlq -d Skinora -Q "SELECT Id, Type, Status, TxHash FROM BlockchainTransactions WHERE TxHash = '<hash>'; SELECT Id, Status, TxHash FROM ColdWalletTransfers WHERE TxHash = '<hash>'"
   ```

   Sahibi olan hash sayılmaz.
4. Sahipsiz hash yoksa Tronscan'de gönderen hesabın **işlem listesine** bakın (token transferi listesine değil; geri dönen işlem orada görünmez): aynı aralıkta başarısız (`REVERT`, `OUT_OF_ENERGY`…) gönderim var mı?

| Bulunan | Sonuç |
|---|---|
| Sahipsiz, başarılı bir gönderim | **Gitti** (`SENT`) |
| Sahipsiz iki başarılı gönderim | **Gitti**: ilki bağlanır; öteki **fazla gönderimdir**, hash'i `@evidence` metnine yazılır ve proje sahibine bildirilir |
| Başarılı gönderim yok, bu satırın başarısız işlemi var | **Geri döndü** (`REVERTED`) |
| Hiçbiri yok | **Kesin gitmedi** (`NOT_SENT`) |

**Ethereum**

Süre kanıt değildir: imzalı işlem haftalar sonra da bloğa girebilir. Servisin imza günlüğüne sorulur:

```bash
$TRIAL --profile ethereum exec -T skinora-ethereum-sidecar sh -c 'wget -qO- \
  --header "Content-Type: application/json" \
  --header "X-Internal-Key: $(cat /run/secrets/ethereum_sidecar_internal_key)" \
  --post-data "$1" http://127.0.0.1:5300/api/transfer/signing-record' sh \
  '{"network":"ETHEREUM","blockchainTransactionId":"<Id>","from":"<gönderen>"}'
date -u +%Y-%m-%dT%H:%M:%S        # evidenceReadAt
```

| Cevap | Sonuç |
|---|---|
| `mined.status` = 1, `mined.final` = `true` | **Gitti** (`SENT`), hash = `mined.txHash` |
| `mined.status` = 0, `mined.final` = `true` **ve günlük sağlam** (aşağıda) | **Geri döndü** (`REVERTED`), hash = `mined.txHash` |
| `mined.status` = 0, `mined.final` = `true` ama günlük sağlam değil | **Karar yok.** Günlük eski bir yedekten dönmüş olabilir: satırın geri dönen **eski** işlemini gösterir, sonradan giden yenisini göstermez. §D adım 7 |
| `record` = `null` **ve günlük sağlam** | **Kesin gitmedi** (`NOT_SENT`), `ethereumRecord` = `NONE` |
| `record` = `null` ama günlük sağlam değil | **Karar yok.** Günlük eksiktir: §D adım 7 |
| `mined` = `null`, `nonceConflict` = `true`, `missingNonces` = 1 | Nonce'u başka bir işlem kullanmış. Etherscan'de gönderen hesabın **o nonce'taki işlemini açın**. Satırın alıcısına satırın tutarını gönderiyorsa para gitmiştir: **Gitti** (`SENT`), hash = o işlem. Göndermiyorsa, `Finalized` ise ve `hashes`'in hiçbiri görünmüyorsa **kesin gitmedi**, `ethereumRecord` = `NONCE_TAKEN`; değilse karar yok |
| `nonceConflict` = `true`, `missingNonces` > 1 | **Karar yok.** Satırın nonce'undan başka açıklanamayan nonce da var: §D adım 7 |
| Başka her şey (`mined` = `null`, `final` = `false`) | **Karar yok.** İşlem hâlâ bekliyor; servis onu yayınlamayı sürdürür. Bekleyin |

**"Günlük sağlam"** = `latestNonce` ve `pendingNonce` `journalNext`'ten büyük değil **ve** `missingNonces` = 0. Satır daha önce hiç yeniden açılmamış olsa da aranır: açıklanamayan bir nonce bu satırın kendi ödemesi olabilir. Koşulu SQL dosyası da denetler (`Msg 51035`).

Damganın anından (`DispatchStartedAt`) sonra günlük geri yüklenmişse ya da volume'ü değişmişse yukarıdaki "kayıt yok" yetmez: önce §D adım 7 bitirilir.

**İki ağda da son kontrol (gitti / geri döndü):** hash'i gezginde açın. Gönderen, alıcı, token ve tutar satırla aynı olmalı; durum `Success` ya da `Failed` yazmalı; işlem kesinleşmiş olmalı. Biri tutmuyorsa satıra dokunmayın.

### S.4 "Gitti": önce kapatma aracı

- **Satır `PENDING`, ya da `FAILED` + `POST_RESTORE_DUPLICATE`:** hash yönetici panelinden bağlanır (Cüzdanlar → ağ → "Giden satır kapatma", AD33–AD37, iki yönetici). SQL bu satırları reddeder (`Msg 51020`).
- **Öteki `FAILED` satır:** araç kabul etmez, S.5 `SENT` ile yazılır.
- **Benzer açık satır** (araçta `AMBIGUOUS_ROW_MATCH`, SQL'de `Msg 51044`): aynı alıcıya aynı tutarda başka açık ya da belirsiz satır vardır; hash hangisinin bilinmez. §D adım 7.4 "Benzer açık satır" yolu izlenir. TRON'da imza günlüğü olmadığı için yalnız "N özdeş satır, N işlem" kolu kullanılabilir: sayı ve toplam tutuyorsa S.5'te `@identicalRowsCounted = 1`; tutmuyorsa hiçbir satıra dokunulmaz.

Bağlandıktan sonra satır `DETECTED`, bir–iki dakika içinde `CONFIRMED` olur ve satıcı ödemesinde işlem kendiliğinden tamamlanır. Alıcı lehine karar artık verilemez (`PAYOUT_MAY_HAVE_LEFT`); açık itiraz satıcı lehine kapatılır.

### S.5 Sonucu SQL ile yazın

Elle `UPDATE` yazılmaz; hazır dosya doldurulur. Dosya koşulları kendisi denetler, tutmazsa **hiçbir şey yazmadan** durur.

1. Kopyalayın: `cp scripts/db/settle-outbound-row.sql /tmp/settle-<Id>.sql`
2. Yalnız `FILL IN` bölümünü doldurun. Metinler tek tırnak içinde ve Türkçe harfsiz; boş değer `NULL`:

   | Alan | Değer |
   |---|---|
   | `@result` | `'SENT'`, `'REVERTED'` ya da `'NOT_SENT'` |
   | `@rowId`, `@seenStatus`, `@seenTxHash`, `@seenDispatchStartedAt` | S.1 çıktısından **aynen** (boşsa `NULL`) |
   | `@sender` | **Her sonuçta:** kanıtın okunduğu gönderen hesap (S.1). Dosya satırın gerçek göndereniyle karşılaştırır |
   | `@panelHotWallet` | Yalnız S.1'de `FromAddress` boş **ve** `@sender` bir sıcak cüzdansa: panelin (Cüzdanlar) o ağ için bugün gösterdiği sıcak cüzdan. Kayıtlardaki tek cüzdanla aynı değilse dosya reddeder |
   | `@txHash` | Gitti / geri döndü: bulunan hash. Kesin gitmedi: `NULL` |
   | `@serviceRestartedAt`, `@evidenceReadAt` | S.2 adım 3 ve S.3'ün saatleri (`SENT`'te gerekmez) |
   | `@tronSolidBlockAt` | TRON, `REVERTED` ve `NOT_SENT` |
   | `@ethereumRecord` | Ethereum `NOT_SENT`: `'NONE'` ya da `'NONCE_TAKEN'` |
   | `@journalNextNonce`, `@latestNonce`, `@pendingNonce`, `@missingNonces` | Ethereum, `REVERTED` ve `NOT_SENT`: S.3 cevabındaki `journalNext`, `latestNonce`, `pendingNonce`, `missingNonces` |
   | `@preparedBy`, `@approvedBy` | İki kişinin kullanıcı kimliği (aşağıdaki sorgu) |
   | `@evidence` | Nereye bakıldı, ne bulundu (en az 20 karakter; varsa fazla gönderimin hash'i) |

   ```bash
   sqlq -d Skinora -Q "SELECT Id, SteamDisplayName FROM Users WHERE SteamId IN ('<SteamID 1>', '<SteamID 2>')"
   ```
3. **Önizleme** (`@apply = 0`): `sqlq -d Skinora -i /dev/stdin < /tmp/settle-<Id>.sql`. Son satır `PREVIEW ONLY - nothing was written` olmalı; üstünde satırın önceki ve sonraki hâli yazar.
4. **Onaylayan** çıktıyı kanıtla karşılaştırır. Sonra `@apply = 1` yapılır ve aynı komut yeniden koşulur; son satır `WRITTEN` olmalı.
5. S.1'i yeniden koşun: satır listeden çıkmış olmalı. (TRON'da "geri döndü" yazılan satır `TRON_FAILED_HASH` olarak **kalır**; beklenir.)

`Msg 51…` = reddedildi, yazılmadı; metin nedenini ve adımı söyler. Koşulu dosyadan silmeyin. En sık görülenler: `51002` / `51003` gönderim durdurulmamış ya da 300 saniye dolmamış; `51010` satır arada değişmiş, S.1'den başlayın; `51032` / `51033` TRON'da bekleme dolmamış; `51034` / `51035` Ethereum'da günlük kanıtı yok ya da eksik ("geri döndü" sonucunda da); `51042` hash başka kayda ait; `51043` `@sender` boş ya da satırın göndereni değil; `51045` satırın göndereni kayıttan bilinemiyor, ya da `@panelHotWallet` boş / kayıtlardaki cüzdandan farklı.

**Sonuç neye yol açar:**

| Yazılan | Satır | Yeniden gönderme (S.6) | Alıcı iadesi (satır satıcı ödemesiyse) |
|---|---|---|---|
| `SENT` | `DETECTED` + hash → `CONFIRMED` | Reddedilir | Açılamaz |
| `REVERTED` | `FAILED` + hash | Kabul edilir | Açılabilir |
| `NOT_SENT` | `FAILED`, hash ve damga boş | Kabul edilir. İstisna: `NONCE_TAKEN` satırında araç reddeder (`SIGNER_RECORD_CONFLICT`), servis aynı kimliği yeniden imzalamaz; satıcı ödenmemiş kalır, proje sahibine sorulur | Açılabilir |

Son iki sonuçta ikisi birden açılsa da para bir kez çıkar: son denetim gönderimden hemen önce yalnız birine izin verir.

Denetim kaydı kendiliğinden yazılır (`OUTBOUND_ROW_SETTLED`): iki kişi, saatler, kanıt metni, satırın önceki ve sonraki hâli.

**6. Bitirin:** bütün satırlar bitince Ayarlar → `outbound.dispatch_paused` = `false`.

### S.6 Gitmediği kanıtlanan satırı yeniden gönderme

İki kişilik araç: yönetici paneli S22, API 07 §9.37 (AD66–AD70). İzin `MANAGE_SETTINGS`. Ekranı T215'te gelir; o güne kadar API çağrısıyla kullanılır (`$TOKEN`: §O.1 "Admin JWT'si nasıl alınır"; iki yönetici kendi token'ıyla):

```bash
API="https://<ALAN_ADI>/api/v1/admin/wallets/outbound-retries"
curl -sS -H "Authorization: Bearer $TOKEN" "$API/candidates"                                   # adaylar; blockedBy boş olan istenebilir
curl -sS -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"blockchainTransactionId":"<Id>","reason":"<neden başarısız oldu, bugün neden gidecek>"}' "$API"      # 1. yönetici
curl -sS -X POST -H "Authorization: Bearer $TOKEN" "$API/<istek kimliği>/approve"              # 2. yönetici
curl -sS -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"note":"<neden>"}' "$API/<istek kimliği>/reject"                                        # vazgeçmek
```

- Araç kanıtı istekte ve onayda **kendisi** zincirden okur; okuyamazsa reddeder. TRON'da onay, istekten **en az 10 dakika sonra** verilebilir (`EVIDENCE_TOO_EARLY`: bekleyin).
- Onay para göndermez, satırı kuyruğa döndürür. Satır olağan yoldan gider: ödeme ve iadede gönderim onayı (§M) ve iade günlük tavanı (§M.4) **yeniden** aranır, dondurma, itiraz ve yaptırım denetimi yeniden çalışır.
- Satıcı ödemesi ve iade satırı açılırken `FromAddress` **boşalır**; yeni deneme çıktığı hesabı kendisi yazar. Eski değer denetim kaydındadır. Toplama satırında depozit sabittir, kalır.
- TRON'da satıcı ödemesi için araç yalnız satırdaki hesabı değil, ağın **bilinen bütün** sıcak cüzdanlarını (kayıtlı ödeme ve toplamalar, bugünkü ayar) arar; biri okunamazsa reddeder. Toplama satırı olan işlemin alıcı iadesinde (T220) hem bunları hem depoziti arar.
- **Alıcı iadesi "depozit boş" diye `FAILED` olduysa (TRON, T220):** işlemin toplaması büyük olasılıkla gitmiş ama sonucu belirsiz kalmıştır. Önce **toplama satırı** çözülür. TRON toplaması damga taşımadığı için S.1 listesinde görünmez; değerleri doğrudan okuyun: `sqlq -d Skinora -Q "SELECT Id, Status, TxHash, DispatchStartedAt, FromAddress, ToAddress, Token, Amount, CreatedAt FROM BlockchainTransactions WHERE TransactionId = '<işlem>' AND Type = 'SWEEP'"`. S.2, sonra S.3'teki arama: gönderen depozit, alıcı sıcak cüzdan, `sinceMs` = `CreatedAt`'ten bir saat öncesi. Sahipsiz başarılı gönderim bulunursa S.5 ile yazılır (`@result = 'SENT'`); toplama birkaç dakikada `CONFIRMED` olur. Bulunmazsa dokunulmaz, proje sahibine sorulur. Sonra iade bu araçla yeniden açılır ve sıcak cüzdandan gider.
- **Önce nedeni giderin** (sıcak cüzdanda bakiye, enerji, durdurulmuş kontrat). Giderilmeden açılan satır yeniden `FAILED` olur; Ethereum'da her deneme gas harcar.
- **Ethereum'da eski işlem ne olur:** servis satır kimliğini hatırlar ve normalde eski işlemle cevap verir. Yeniden açılan satırda backend geri dönen hash'i de söyler (`replacesRevertedTxHash`); servis, o hash kendi günlüğündeki son işlemse ve zincirde kesinleşmiş ve geri dönmüşse **yeni nonce'la bir kez** yeni işlem imzalar. Günlükte satırın **hiç** kaydı yoksa servis yalnız zincire bakar: hash kesinleşmiş, geri dönmüş, aynı hesaptan ve aynı kontrata olmalıdır. Hash henüz kesin değilse `REVERTED_HASH_NOT_FINAL` döner, hiçbir şey imzalanmaz, satır `PENDING` bekler ve kendiliğinden yeniden sorulur.
- **Sürüm geri alma uyarısı:** bir Ethereum satırı bu yolla yeniden gönderildikten sonra Ethereum servisi T179 öncesi bir imaja döndürülmez: eski servis yeni günlük kaydını tanımaz ve açılmaz. Günlüğü silerek açmayın (§D adım 7).

| Ret kodu | Yapılacak |
|---|---|
| `ROW_MAY_HAVE_LEFT` | Satır belirsiz: S.2'den başlayın |
| `UNMATCHED_TRANSFER_FOUND` | TRON'da bu satıra uyan, sahibi olmayan bir gönderim var; para gitmiş olabilir: S.7 |
| `HASH_SUCCEEDED` | Satırın hash'i zincirde **başarılı**: para gitmiştir. Yeniden göndermeyin; yöneticiye ve proje sahibine bildirin |
| `HASH_NOT_FINAL`, `EVIDENCE_TOO_EARLY`, `CHAIN_SERVICE_UNAVAILABLE` | Bekleyip yeniden deneyin |
| `HASH_NOT_FOUND`, `HASH_NOT_REVERTED`, `SIGNER_RECORD_CONFLICT` | Kanıt yok ya da çelişkili. `SIGNER_RECORD_CONFLICT` günlük hesabın bütün nonce'larını açıklamıyorsa **her** Ethereum satırında gelir: §D adım 7. En yeni günlük yedeği geri yüklenemiyorsa satır kapalı kalır, proje sahibine sorulur |
| `ROW_TRANSFER_UNRESOLVED` | Satırın hangi hesaptan ya da hangi token'la gittiği kayıttan bilinemiyor (S.1 "Gönderen hesap"); proje sahibine sorulur |
| `REFUND_STARTED`, `PAYOUT_SUPERSEDED_BY_REFUND` | İşlem iade yolunda; ödeme gitmez |
| `PAYOUT_MAY_HAVE_LEFT` | İade isteniyor ama satıcı ödemesi gitmiş olabilir: önce ödeme satırını çözün |
| `ROW_CHANGED`, `RETRY_CONFLICT` | Satır arada değişti; yeni istek açın |

### S.7 T172t'den önceki TRON satırları: hash yanıltabilir

T172t'den önce bir TRON satırı birden çok kez denenebiliyordu; toplama (`SWEEP`, `REFUND_FEE_SWEEP`) bugün de denenir. Satırdaki hash **son** denemenindir: ilk deneme gitmiş, ikincisi geri dönmüş olabilir ve satır yine `FAILED` + hash görünür. Sistem böyle bir satırda iadeyi **durdurmaz**.

- **Alıcı lehine karar vermeden önce** S.1'i koşun. İşlemin satıcı ödemesi `TRON_FAILED_HASH` olarak listedeyse S.3'teki TRON aramasını yapın (`sinceMs` = `SearchSinceMs`: damga ile oluşma anının erken olanından **bir saat öncesi**, damgasız satırda da). Ağın sıcak cüzdanı bir kez değiştiyse aramayı eski ve yeni **her** sıcak cüzdan için ayrı yapın: ilk deneme o günkü cüzdandan çıkmıştır, satırda yalnız son denemeninki yazar.
- **Sahipsiz başarılı gönderim yoksa** hash doğrudur; karar verilebilir ya da satır S.6 ile yeniden gönderilir.
- **Varsa** para gitmiştir: S.2'yi uygulayın, S.5 ile `@result = 'SENT'`, `@seenTxHash` = satırdaki (geri dönen) hash, `@txHash` = giden hash. Geri dönen hash denetim kaydına geçer; satır `CONFIRMED` olur ve iade engellenir.
- Aynı arama öteki türlerde de geçerlidir (`EXCESS_REFUND`; `WRONG_TOKEN_REFUND`'da giden token `ActualTokenAddress`'tekidir; toplama satırında alıcı sıcak cüzdandır). S.6'daki araç bu aramayı her TRON satırında kendisi yapar ve gönderim bulursa reddeder.

**Doğrulanmadı:** sunucu komutları ve zincirde gerçekten geri dönmüş bir satır. TRON araması gerçek uçta bugünkü istek biçimiyle denendi (2026-12-29 ve 2026-12-30, yalnız okur; 08 §3.3b). İki SQL dosyası gerçek SQL Server'da örnek veriyle denendi (`UnknownOutcomeProcedureTests`).

---

## T. Yasaklı ülke ekleme sırası ve yönetici erişimi (T227, ⚠ GÜVENLİK)

`auth.banned_countries` her girişte okunur, değişiklik hemen geçerlidir. Yöneticinin bulunduğu ülke (ör. Türkiye, `TR`) eklenmeden önce bu sıra izlenir. Kural: 02 §21.1, 05 §6.1.

**1. Önce sürüm.** T227'yi içermeyen sürümde yönetici de engellenir ve dışarıda kalır. Çalışan imaj T227'yi içermiyorsa ülke eklenmez.

**2. Yöneticiler hazır mı?** Rolü olan her hesap, son girişinin ülkesiyle:

```bash
sqlq -d Skinora -Q "SELECT u.Id, r.Name, r.IsSuperAdmin, u.IsSuspended, u.IsDeactivated, (SELECT TOP 1 l.CountryCode FROM UserLoginLogs l WHERE l.UserId = u.Id ORDER BY l.CreatedAt DESC) AS SonUlke FROM AdminUserRoles ur JOIN Users u ON u.Id = ur.UserId JOIN AdminRoles r ON r.Id = ur.AdminRoleId WHERE ur.IsDeleted = 0 AND r.IsDeleted = 0 AND u.IsDeleted = 0"
```

- Panele girecek herkes listede, `IsSuspended` ve `IsDeactivated` = 0 olmalı.
- `SonUlke` dolu olmalı. Boşsa ülke çözülmüyordur: engel kimseye uygulanmaz, önce ülke başlığı düzeltilir (§F "Ülke başlığı").
- **Listede olmayan kişi engelden sonra hesap açamaz.** Yeni yönetici önce hesabını açar ve rolünü alır, ülke sonra eklenir. Engelden sonra gerekirse hesabını izin verilen bir ülkeden açar.
- **En az iki süper yönetici** olmalı. Askı yönetici yetkisini hemen bitirir ve askıya otomatik de alınabilir; tek süper yönetici askıya düşerse paneli açacak kimse kalmaz.

**3. Bir yönetici oturumunu açık tutun.** Ayarı değiştiren pencere kapatılmaz; geri dönüş yolu odur.

**4. Ülkeyi listeye ekleyin.** Ayarlar → yasaklı ülkeler: var olan değerin **sonuna** eklenir (ör. `IR,KP,CU,MM,TR`); eski kodlar silinmez.

**5. Deneyin** (gizli pencerede, eklenen ülkeden):

| Deneme | Beklenen | Kayıt |
|---|---|---|
| Yönetici girişi | Girer, panel açılır | `SELECT TOP 5 CreatedAt, ActorId, NewValue FROM AuditLogs WHERE Action = 'ADMIN_LOGIN_GEO_EXEMPTED' ORDER BY Id DESC` |
| Yönetici olmayan hesap | "Erişim Engellendi" sayfası | `SELECT TOP 5 CreatedAt, Reason, CountryCode FROM LoginRejections WHERE Reason = 'GEO_BLOCKED' ORDER BY Id DESC` |

Birinci deneme başarısızsa açık pencereden ülke listeden çıkarılır, sonra neden aranır.

**6. Bilinmesi gerekenler**

- **Açık oturumlar kapanmaz.** Ülke eklenmeden önce giriş yapmış sıradan kullanıcının oturumu, kullandıkça sürer: yenileme ülkeye bakmaz (backlog `OpenSessionsOutliveCountryBlock`).
- Yetkisi alınan ya da askıya alınan yönetici, panelden sonraki isteğinde düşer; engelli ülkedeyse oturumu da en geç 15 dakikada biter.
- **Askıya alırken açık ödeme sorunlarını devret.** Yalnız yeni sorunlar etkin yöneticiye gider; önceden atananlar askıdaki yöneticide kalır ve kimseye yeniden bildirilmez. Açık olanlar `sqlq -d Skinora -Q "SELECT TransactionId, EscalatedToAdminId FROM SellerPayoutIssues WHERE VerificationStatus = 'ESCALATED'"` ile bulunur ve başka bir yöneticiye elden verilir (panelde devretme düğmesi yoktur).
- İstisna girişedir: giren yönetici sitenin kalanını da sıradan kullanıcı gibi kullanabilir.
- Bütün yöneticiler dışarıda kaldıysa engelsiz bir ülkeden giriş denenir; sebep ülke değil askı ya da roldür, çünkü engel etkin yöneticiye uygulanmaz.

**Doğrulanmadı:** sunucuda ve gerçek bir ülke başlığıyla denenmedi; kurallar yerel testlerle sınandı (`AdminGeoBlockExemptionTests`).

---

## U. Logların saklanması — 7 günlük silme (T229)

Loki 3.2.1 silmeyi kendisi yapar (`infra/loki/loki-config.yml`, `compactor`): 7 günden (168 saat) eski log silinir. Bu ayarın ilk kurulduğu güne kadar **hiçbir log silinmemişti**; kurulumdan birkaç saat sonra birikmiş bütün eski loglar **bir kerede ve geri alınamaz biçimde** gider. Para ve yetki kayıtları etkilenmez: onlar veritabanındadır (`AuditLogs`).

**1. Kurulumdan önce ölçün** (yalnız okur; çıktıyı kurulum kaydına yazın):

```bash
$TRIAL exec -T skinora-loki sh -c '
  du -sh /loki                                                                      # toplam boyut
  find /loki/chunks -type f -exec stat -c "%y" {} + | sort | head -1                # en eski log dosyası
  find /loki/chunks -type f | wc -l; find /loki/chunks -type f -mtime +7 | wc -l'   # bütün dosyalar; 7 günden eski olanlar
```

**2. Süren bir inceleme var mı?** Açık itiraz, sonucu belirsiz gönderim (§S), güvenlik olayı ya da süren prova kanıtı 7 günden eski bir loga dayanıyorsa önce bütün logları dışarı alın. Loki durur, servisler çalışmayı sürdürür; bu birkaç dakikanın logu eksik kalabilir:

```bash
df -h .                                                     # boş yer, 1. adımdaki boyuttan büyük olmalı
$TRIAL stop skinora-loki
$TRIAL run --rm --no-deps -T --entrypoint tar skinora-loki cf - -C /loki . > loki-oncesi-$(date -u +%Y%m%d).tar
$TRIAL start skinora-loki
tar tf loki-oncesi-*.tar | wc -l                            # 1. adımdaki dosya sayısından az olmamalı
```

Arşiv kullanıcı verisi (IP, hesap kimliği) taşır: yalnız yöneticinin okuyabildiği bir yerde durur, inceleme bitince silinir. Okumak için ayrı bir Loki'ye açılır ve o Loki'de `retention_enabled: false` yapılır; yoksa o da siler.

**3. Kurun.** Ayar dosyası değişince servis yeniden oluşturulur: `$TRIAL up -d --force-recreate skinora-loki`. Kalkmıyorsa `$TRIAL logs skinora-loki` ayarın hangi satırının geçersiz olduğunu yazar; log toplanmaması siteyi durdurmaz.

**4. Ertesi gün bakın.** 1. adımı yeniden koşun: 7 günden eski dosya sayısı sıfıra yakın olmalı (silme günlük dizinlerle ilerler, bir gün pay bırakın), boyut düşmüş olmalı.

- Silinmediyse: `$TRIAL logs skinora-loki | grep -i compactor`.
- **Logu elle silme kapalıdır** (`deletion_mode: disabled`): açık olsaydı ağdaki her servis kimlik sormayan bir uçla log silebilirdi. Bunun yüzünden Loki sorgu sırasında kendi günlüğüne `deletion is not available for this tenant` yazar; zararsızdır.
- Süreyi değiştirmek: `retention_period`. Kısaltmak yine geri alınamaz bir silmedir, 1. adımdan başlayın.

**Doğrulanmadı:** sunucuda koşulmadı. Ayar gerçek imajla denendi: 8 günlük log silindi, 6 günlük kaldı; eski ayarla hiçbiri silinmedi.

---

## V. Kendiliğinden çözülmeyen dar hâller (T229, ⚠ PARA)

Beş dar hâlin elle yordamı. Hepsinde para platformdadır ya da zincirde görünür, kaybolmaz. `sqlq` ve `$TRIAL`: §S girişi. Saatler UTC. SQL dosyaları önce **önizleme** koşar (`@apply = 0`, hiçbir şey yazmaz), sonra yazar; satır sayısı tutmazsa `Msg 51…` ile hiçbir şey yazmadan durur.

| Hâl | Nasıl fark edilir | Yol |
|---|---|---|
| TRON toplaması yayınlandı ama zincirde yok | `refund-waits-for-sweep` alarmı ya da saatlerdir `DETECTED` duran `SWEEP` satırı | V.1 |
| İptalden 30 gün sonraki kapanış kesintiye denk geldi | **Alarm yoktur**; ağ servisi kesintisinden sonra bakılır | V.2 |
| Ethereum hesabında açıklanamayan nonce | Yeniden gönderme aracı `SIGNER_RECORD_CONFLICT`, SQL `Msg 51035` | V.3 |
| Ethereum tavan ucunun "kalan" sayısı büyük | Uç, gezgindeki son 24 saatle uyuşmuyor | V.4 |
| Yakıt cüzdanı tamamen boş | Ethereum satırları `GAS_ESTIMATE_UNAVAILABLE` ile bekliyor | V.5 |

### V.1 Zincirde olmayan toplama (TRON)

**Belirti:** alıcı iadesi `SWEEP_IN_FLIGHT` ile bekliyor ve alarm çalıyor; iade yoksa satıcı ödemesi hiç açılmıyor.

**Neden 24 saat:** TRON işlemi imzadan en çok 24 saat sonra geçersizdir. O süreden sonra zincirde olmayan hash bir daha gelemez; daha erken karar verilirse eski işlem sonradan gerçekleşebilir.

1. **İlk bakış** (yalnız okur). Çıktıyı saklayın; `FirstSeenAt` bu bakışın saatidir:

   ```bash
   sqlq -d Skinora -Q "SELECT Id, TransactionId, TxHash, FromAddress, ToAddress, Token, Amount, CreatedAt, SYSUTCDATETIME() AS FirstSeenAt, DATEDIFF_BIG(MILLISECOND, '1970-01-01', DATEADD(HOUR, -1, CreatedAt)) AS SearchSinceMs FROM BlockchainTransactions WHERE Network = 'TRON' AND Type = 'SWEEP' AND Status = 'DETECTED' AND CreatedAt < DATEADD(HOUR, -1, SYSUTCDATETIME())"
   ```

   Hash'i Tronscan'de açın. **Görünüyorsa** bu yordam gerekmez, onay işi birkaç dakikada bitirir.
2. **`FirstSeenAt`'ten en az 24 saat sonra** aynı sorguyu yeniden koşun: satır hâlâ `DETECTED` ve hash aynı olmalı. Hash değiştiyse saat baştan başlar.
3. **Zincirde arayın:** §S.3 TRON araması, `from` = `FromAddress`, `to` = `ToAddress`, `sinceMs` = `SearchSinceMs`. Üçü birden doğru olmalı:
   - hash Tronscan'de yok,
   - `matches` içinde sahipsiz gönderim yok (sahiplik sorgusu §S.3 adım 3),
   - depozit adresinin bakiyesi en az `Amount`.

   Biri tutmuyorsa satıra **dokunmayın**, proje sahibine bildirin: toplama başka bir hash'le gitmiş olabilir.
4. `cp scripts/db/settle-dropped-sweep.sql /tmp/settle-sweep-<Id>.sql`, `FILL IN` bölümünü doldurun (`@tronSolidBlockAt` = aramanın `solidBlockTimestampMs`'i). İki farklı kişi gerekir. Önizleme, karşılaştırma, sonra `@apply = 1` (§S.5 adım 3–4 ile aynı).
5. **Sonra:** satır `FAILED` olur, hash silinir (eskisi denetim kaydında, `OUTBOUND_ROW_SETTLED`). Bekleyen alıcı iadesi, onaylıysa, birkaç dakikada depozitten kendiliğinden gider. İade yoksa toplama iki kişilik araçla yeniden gönderilir (§S.6).

Ethereum toplaması bu yordama girmez: servis imzaladığı işlemi kendisi yeniden yayınlar (§D adım 5).

### V.2 İptal sonrası 30. günün sonu kesintiye denk geldiyse

**Belirti:** yoktur. Ağ servisi 30. günün sonunda kapalıysa ya da Ethereum servisi yeniden başladıktan sonra geçmişi okurken (~8 saat) süre dolduysa, adres okunmadan kapanır. O arada gelen ödeme adreste kalır; günlük mutabakat da kapanmış adresi okumaz. Bu yüzden **10 dakikadan uzun her ağ servisi kesintisinden sonra** bakılır.

1. Kesintide kapanan adresler (yalnız okur). Bitiş saati: TRON'da servisin kalktığı an, Ethereum'da ondan 8 saat sonrası:

   ```bash
   sqlq -d Skinora -Q "SELECT p.Id, p.Network, p.Address, t.CancelledAt, DATEADD(DAY, 30, t.CancelledAt) AS WindowEnd, p.MonitorFromBlock FROM PaymentAddresses p JOIN Transactions t ON t.Id = p.TransactionId WHERE p.MonitoringStatus = 'STOPPED' AND p.IsDeleted = 0 AND t.Status LIKE 'CANCELLED[_]%' AND DATEADD(DAY, 30, t.CancelledAt) BETWEEN DATEADD(HOUR, -1, '<kesinti başı>') AND DATEADD(HOUR, 1, '<bitiş>')"
   ```

   Boşsa iş bitmiştir.
2. Her adresi gezginde açın (Tronscan / Etherscan). USDT ve USDC bakiyesi 0 ise yapılacak iş yoktur. Bakiye varsa transferin saatine bakın: **`WindowEnd`'den sonra** gelen para bu yordama girmez, proje sahibine sorulur.
3. Adresi yeniden izlemeye alın: `cp scripts/db/reopen-post-cancel-watch.sql /tmp/reopen-<Id>.sql`, `FILL IN`: `@paymentAddressId` ve gezgindeki `@address`. Önizleme, sonra `@apply = 1`. Adres üç gün daha izlenir; dosya para göndermez. Kim, ne zaman, neden: kurulum kaydına yazın (dosya denetim kaydı yazmaz).
   - Ethereum'da `MonitorFromBlock` boşsa servis yalnız son ~24 saati okur: önce §J.3 "T158'den önce ayrılmış depozitler" uygulanır.
4. **Kontrol:** TRON'da birkaç dakikada, Ethereum'da ~8 saate kadar ödeme kaydedilir ve geç ödeme iadesi kendiliğinden açılır; S22'de onay bekler (§M).

   ```bash
   sqlq -d Skinora -Q "SELECT Type, Status, Amount, TxHash, CreatedAt FROM BlockchainTransactions WHERE TransactionId = (SELECT TransactionId FROM PaymentAddresses WHERE Id = '<Id>') ORDER BY CreatedAt"
   ```

   Üç gün sonra adres kendiliğinden yeniden kapanır. Ödeme hâlâ kaydedilmediyse proje sahibine bildirin.

### V.3 Ethereum hesabında açıklanamayan nonce

**Belirti:** yeniden gönderme aracı o hesabın **her** satırını `SIGNER_RECORD_CONFLICT` ile reddeder; "kesin gitmedi" ve "geri döndü" de yazılamaz (`Msg 51035`). Üç meşru nedeni vardır: günlük kaybından sonra verilen onay (§D adım 7.5), sıcak cüzdandan elle gönderim, daha önce kullanılmış cüzdanla kurulum.

**Bakılacak:** §S.3 Ethereum sorgusu; `missingNonces` > 0 ya da `latestNonce` > `journalNext`.

**Çözüm, sırayla:**

1. Daha yeni bir günlük yedeği varsa geri yükleyin (§D adım 7.3). Bu **tek tam çözümdür**; araç yeniden açılır.
2. Yedek yoksa Etherscan'de eksik nonce'ların işlemlerini açın. Biri bekleyen satırın alıcısına satırın tutarını göndermişse para gitmiştir: §S.4 / §S.5 `SENT` yazılır, bu yol çakışmadan etkilenmez.
3. Hiçbiri bu satırın ödemesi değilse satır **kapalı kalır** ve proje sahibine sorulur. Bugün bunu kayda geçirecek araç yoktur (backlog `AcknowledgedNonceClosesRetryTool`). Satırı SQL ile açmayın: bu denetim çift ödemeyi engeller.
4. Sonraki satırlar için yeni, hiç kullanılmamış bir sıcak cüzdana geçilir ("Adres değiştirme yordamı"). Eski cüzdanda kapanan satırları açmaz.

### V.4 Ethereum tavan ucunun "kalan" sayısı büyük çıkarsa

**Belirti:** `GET /api/transfer/outflow-capacity` (Ethereum servisi) gerçekte kalandan büyük `remaining` verir. Ucu bugün hiçbir ekran ve hiçbir iş kullanmaz; tavan **imza anında ayrıca** denetlenir.

**Bakılacak:** iki hâlde sayıya güvenilmez: (a) `ethereum-nonce-conflict` çalıyor ya da bir gönderim zincirde bulunamıyor, (b) günlük son 24 saatte yedekten döndü.

**Çözüm:** düzeltilecek kayıt yoktur. Kalan gerekiyorsa elle hesaplayın: günlük tavan (`ETHEREUM_MAX_DAILY_OUTFLOW_USDT`) eksi sıcak cüzdanın Etherscan'de son 24 saatte gönderdiği USDT toplamı, eksi bekleyen satırlar. (a)'da §D adım 3; (b)'de `.env`'deki `ETHEREUM_JOURNAL_ACKNOWLEDGED_NONCES` satırını onayı verdikten sonra **en az 24 saat silmeyin**.

### V.5 Yakıt cüzdanı tamamen boş

**Belirti:** Ethereum toplama ve iade satırları `PENDING`, `ErrorMessage` = `GAS_ESTIMATE_UNAVAILABLE`. Kod "tahmin alınamadı" der, asıl neden yakıttır. Kendi ETH'si yeten depozitin gönderimi de bekler. Satıcı ödemesi etkilenmez (gazını sıcak cüzdan öder).

**Bakılacak:** panel → Cüzdanlar → Ethereum → **Yakıt** bakiyesi 0 mı; `ethereum-wallet-eth-low` (`wallet="fuel"`) çalıyor mu. Bakiye 0 değilse neden başkadır: §J.7.

**Çözüm:** yakıt cüzdanını doldurun (§D adım 8.2). Satırlar sonraki turlarda kendiliğinden gider; satırı değiştirmeyin, yeniden göndermeyin.

**Doğrulanmadı:** sunucu komutları ve gerçek zincirde düşmüş bir toplama. İki SQL dosyası gerçek SQL Server'da örnek veriyle denendi (`DroppedSweepProcedureTests`, `PostCancelRearmTests`).
