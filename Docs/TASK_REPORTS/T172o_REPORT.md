# T172o — Deneme yayını rootless Docker'a taşınır (⚠ PARA ⚠ GÜVENLİK)

**Faz:** F9 | **Durum:** ⏳ Yapım bitti, doğrulama bekliyor | **Tarih:** 2026-12-15

## Sorun

Deneme yayınında (Contabo VPS) Docker servisi root'tur; backend, TRON/Ethereum/Steam servisleri, Redis, reverse-proxy ve Uptime Kuma konteynerde root çalışır. Bir konteyner kaçışı sunucunun root'unu verir. Sahip kararı (2026-12-15, kontrol merkezi Faz 2D): yöntem "Rootless Docker", 2B+2C+2D tek döngüde. Bu görev betikleri, testleri, prova yordamını ve belgeleri hazırlar; sunucuda uygulama (kriter 9) yöneticinindir.

## Envanter (kriter 1)

Kaynak: compose dosyaları + sunucu ölçümü `evidence/T172o_rootless-inventory_2026-12-15.txt` (2026-12-15T17:26:17Z, salt okur; sır içeriği yok, yalnız dosya adları). Host uid sütunu `/etc/subuid`'de `skinora` için beklenen `165536` başlangıcıyla hesaplandı — **tahmin**: `useradd` aralığı `ubuntu:100000:65536`'dan sonra ayırır; gerçek değeri `00-host-prepare.sh` ölçer, `40-ownership.sh` her seferinde dosyadan hesaplar. Formül: konteyner 0 → `skinora`'nın uid'i (ubuntu 1000 olduğundan beklenen 1001 — tahmin), konteyner n → 165536 + n − 1.

| Servis | İmaj | Konteyner kullanıcısı (uid) | Rootless'ta host uid | Bind mount (yalnız yol) | Named volume (boyut) | Host'a yayımlanan |
|---|---|---|---|---|---|---|
| backend | yerel derleme | root (0) — ölçüm `user=` boş | `skinora` | `secrets/trial/*` (13 dosya) | — | — |
| frontend | yerel derleme | `nextjs` 1001 (Dockerfile) | 166536 | — | — | — |
| steam-sidecar | yerel derleme | root (0) | `skinora` | 4 sır dosyası | — | — |
| blockchain-sidecar (TRON) | yerel derleme | root (0) | `skinora` | 6 sır dosyası (tohum, sıcak anahtar dahil) | `tron-deposit-refunds` (16K) | — |
| ethereum-sidecar (`ethereum` profili) | yerel derleme | root (0) | `skinora` | 7 sır dosyası (tohum, sıcak ve yakıt anahtarı dahil) | `ethereum-tx-journal` (60K) | — |
| db | `mssql/server:2022-latest` | `mssql` 10001 | 175536 | `mssql-entrypoint.sh`, `mssql_sa_password.txt`, `backups/trial/db` (9,5G, sahibi 10001) | `db-data` (1,4G) | — |
| db-backup | `mssql/server:2022-latest` | `mssql` 10001 | 175536 | `db-backup.sh`, `mssql_sa_password.txt`, `backups/trial/db` | — | — |
| redis | `redis:7-alpine` | root → giriş betiği `redis` 999'a düşer (repodaki yorum; tahmin) | 166534 | `redis-entrypoint.sh`, `redis_password.txt` | `redis-data` (332K) | — |
| loki | `grafana/loki:3.2.1` | 10001 | 175536 | `loki-config.yml` | `loki-data` (41M) | — |
| prometheus | `prom/prometheus:v2.53.3` | `nobody` 65534 | 231069 | `prometheus.yml` | `prometheus-data` (436M) | — |
| grafana-provisioning (tek seferlik) | `alpine:3.20` | root (0) | `skinora` | — | `grafana-provisioning` (284K) | — |
| grafana | `grafana/grafana:11.3.0` | 472 | 166007 | `first-boot.sh`, 2 sır dosyası | `grafana-data` (26M) | `127.0.0.1:3011` |
| uptime-kuma | `louislam/uptime-kuma:1` | root (0) | `skinora` | — | `uptime-kuma-data` (284K) | `127.0.0.1:3012` |
| reverse-proxy | `nginx:alpine` | root (0) ana süreç; işçiler `nginx` 101 (imaj; tahmin) | `skinora` / 165636 | `nginx.conf` | — | `127.0.0.1:8090` |
| heartbeat | `curlimages/curl:8.21.0` | `curl_user` (imajda 100 — tahmin) | 165635 | `heartbeat.sh`, `heartbeat_url.txt` | — | — |
| tunnel-preflight (tek seferlik, `tunnel`) | `alpine:3.20` | root (0) | `skinora` | token dosyası | — | — |
| cloudflared (`tunnel`) | `cloudflare/cloudflared:2026.9.3` | 65532 | 231067 | `cloudflare_tunnel_token.txt` | — | — |

Ölçülerek yazılanlar: compose'da `privileged`, `cap_add`, `network_mode: host`, Docker soketi bağlama, `pid`/`ipc: host` **yok** (`grep`; ölçüm de bind mount listesinde `docker.sock` göstermiyor); host'a yayımlanan kapılar yalnız `127.0.0.1:8090/3011/3012` (`ss`, §K.10) — 1024 altı kapı yok (konteyner içi 80 yalnız kendi ağ ad alanında); volume'ler toplam ~1,9G; Docker çağıran zamanlanmış iş yok; `docker` grubunda kimse yok; root çalışan konteynerler: backend, blockchain/ethereum/steam sidecar, redis, reverse-proxy, uptime-kuma (+ iki tek seferlik alpine). Kaynak sınırı ya da özel log sürücüsü compose'da yok; log sınırı root'ta `/etc/docker/daemon.json`'dan geliyordu — rootless için kullanıcı `daemon.json`'una aynısı yazılır.

## Yapılan İşler

- **`scripts/rootless/`** (bash, `set -euo pipefail`; ortak `lib.sh`): `00-host-prepare.sh`, `15-images.sh`, `20-export.sh`, `30-import.sh`, `40-ownership.sh`, `50-verify.sh` (salt okur), `60-root-docker.sh`, `70-prova.sh`. Varsayılan önizleme; `--apply` olmadan hiçbir şey değişmez ve her değişiklik adımı geri alma yoluyla yazılır; `--apply` root ister; her koşu `/root/skinora-rootless/<run-id>/logs/`'a kayıt yazar; kullanıcı yalnız `skinora` / `skinora-prova`; prova `/opt/skinora`'yı kullanamaz.
- **Testler:** `scripts/rootless/rootless.test.mjs` (CI'deki `node --test "scripts/**/*.test.mjs"` toplar) + `test-fakes/docker` (iki daemon'u `DOCKER_HOST`'a göre taklit eder). CI `3c` işine `shellcheck -x scripts/rootless/*.sh scripts/rootless/test-fakes/docker` adımı.
- **Belgeler:** DEPLOY_RUNBOOK §K.10 başı (rootless sonrası komutlar, `skinora-ops`), yeni §K.11 (sıra, kesinti tahmini, prova, gerçek taşıma, geri alma, silme, prova ölçütleri, G10 farkları), §N.3 notu; 05 §8.3 (v3.50); DOC_CHANGELOG; plan T172o (v1.44); tracker.
- **Testle bulunan hata:** `50-verify.sh`'te `RESULT="…$([ "$NETWORK" = 1 ] && echo -net).txt"` — koşul yanlışken atama 1 döner ve `set -e` betiği **sessizce** bitirir (her `--db-only` ölçümü hiçbir şey yazmadan biterdi). `if` ile düzeltildi; aynı kalıp başka yerde yok (`grep '\$(\['`: kalan üçü `|| echo` ile).

## Kabul Kriterleri Kontrolü

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| 1 | Envanter | ✓ | Yukarıdaki tablo; tahmin olan uid'ler işaretli |
| 2a | Host hazırlığı | ✓ (betik) | `00-host-prepare.sh`: paketler `--no-upgrade` + `NEEDRESTART_MODE=l`; kullanıcı (`useradd` parola kilitli, `nologin`; docker/sudo grubu ve `authorized_keys` varsa durur); subuid/subgid tek aralık, ≥65536, çakışma denetimi; linger; AppArmor (`sysctl` 1 kalır, profil kurulu `rootlesskit` yoluna bağlanıyor mu ve yüklü mü — yoksa durur); `daemon.json` + ağ eki; setuptool; ölçüt `name=rootless` + rootlesskit bayrakları |
| 2b | Dışa aktarma | ✓ (betik) | `20-export.sh`: yığın durmuş olmalı; `tar --numeric-owner`, SHA-256, manifest (sahip/mod/boyut + dosya SHA-256), özet; klasör 700 |
| 2c | İçe aktarma | ✓ (betik) | `30-import.sh`: volume'leri compose oluşturur (`up --no-start --no-build --pull never`), etiketler denetlenir; içerik rootless konteynerde uid 0 olarak `--numeric-owner --same-owner -xpf` |
| 2d | Sahiplik | ✓ (betik) | `40-ownership.sh`: modlar önce/sonra; yedek klasörü `/etc/subuid`'den hesaplanan uid'e; yanlış uid → durur |
| 2e | Doğrulama | ✓ (betik) | Manifest eşitliği (her volume); `50-verify.sh`: CHECKDB, para tabloları önce/sonra (aşağıda), sağlık + kenar, Grafana çalan alarm listesi (önce/sonra fark), konteyner durumları, gerçek IP zinciri, kapılar, `name=rootless`, root Docker `inactive` + etkin değil, hiçbir proje süreci host'ta uid 0 değil (`.State.Pid` + `ps` ile alt süreçler; `docker top` kayda) |
| 2f | Geri alma | ✓ (betik + runbook) | `20-export --from user` → `40 --to root` → `60 --state on` → `30 --to root` (önce taşıma öncesi arşiv sağlam mı); güncel veriyle, eski volume'lere körlemesine dönmez; `50-verify --phase rollback` kendi önce/sonra çifti; root verisi 7 gün silinmez, silme ayrı onaylı adım (§K.11) |
| 3 | Ağ ve ad çözümü | ✓ (seçim + ölçüm betiği) | slirp4netns + builtin + host loopback kapalı (gerekçe aşağıda); `50-verify --network`: dış ad, `10.0.2.2:8090` kapalı, köprü geçidi kapalı, Tailscale adresi 2xx/3xx değil; gerçek IP zinciri ölçülür; provada da önceden ölçülür (`prova-network.txt`) |
| 4 | Kurulum yolu | ✓ | §K.10 başı (`AS_SKINORA`, yeni `TRIAL`, git `skinora` olarak, paket yeri, `skinora-ops` yolu ve kullanıcısı); §K.11 sıra, kesinti tahmini, geri alma adımları |
| 5 | Kuru prova | ✓ (yordam + betik) | `70-prova.sh` + §K.11: `skinora-prova`, `MemoryMax`, canlı kopya (yığın durmaz), en son tam yedek + loglar `Skinora_restored`'a, yalnız `skinora-db` (bellek sınırlı), sırlar boş, para servisleri/tünel/heartbeat/bildirim açılmaz, teardown silinmeyi ölçer; süreler kayda |
| 6 | Taşıma sonrası prova ölçütleri | ✓ (seçim) | Aşağıda |
| 7 | Testler | ✓ | Aşağıda |
| 8 | Belgeler | ✓ | Yukarıda |
| 9 | Sunucuda uygulama | Yöneticide | Faz 2 birleşik denemesi, sahip onaylı VPS değişiklik listesi; önce `node scripts/e2e-due.mjs --deploy --target <commit>` |

**Para tabloları (2e):** `Transactions`, `TransactionHistory`, `TransactionNetworkOptions`, `BlockchainTransactions`, `PaymentAddresses`, `ColdWalletTransfers`, `OutboundRowClosures`, `SellerPayoutIssues`, `DepositRefundLimitLocks`, `UserWalletAddresses`, `WalletAddressHistory`, `AuditLogs`, `SystemSettings`, `__EFMigrationsHistory` — satır sayısı, en yeni `CreatedAt`, en yeni `UpdatedAt` (sütun varsa; `COL_LENGTH` ile). Tablo yoksa SQL hatası → ölçüm FAIL (kapalı kalır). Sorgu salt okur (dinamik SQL yalnız sabit listeden, `QUOTENAME`).

## Tasarım kararları

- **Ağ sürücüsü: slirp4netns** (Docker rootless varsayılanı), `--port-driver=builtin`, `--disable-host-loopback`. builtin sürücü yayım adresine uyar (`127.0.0.1` kalır); host loopback kapalı olduğundan konteynerden host'un `127.0.0.1` kapılarına (`10.0.2.2`) gidilmez (G3). Kaynak IP yayımlanan kapıda korunmaz, ama Skinora'nın gerçek IP'si cloudflared → nginx compose ağı içinden gelir (`set_real_ip_from 172.30.161.250` değişmez) — S1.6 bunu ölçer. **pasta seçilmedi:** Ubuntu 24.04'ün `passt` paketi eski, örtük kapı davranışı ve loopback erişimi bu sunucuda ölçülmedi. Dayanak: Docker rootless belgesi (ölçülmedi, prova ölçer).
- **Volume etiketleri:** volume'ler compose tarafından `up --no-start` ile oluşur → etiketler compose'un (`com.docker.compose.project/.volume`); `30-import.sh` etiketleri denetler, sonra içerik boşaltılıp açılır.
- **Root'un `skinora` olarak çalışması:** `runuser -u skinora -- env HOME XDG_RUNTIME_DIR=/run/user/<uid> DBUS_SESSION_BUS_ADDRESS DOCKER_HOST=unix:///run/user/<uid>/docker.sock`. `machinectl` yok (`systemd-container` kurulu olduğu ölçülmedi, gerekmez).
- **AppArmor (Ubuntu 24.04):** `apparmor_restrict_unprivileged_userns=1` kalır. Betik `command -v rootlesskit` yolunu ölçer ve `/etc/apparmor.d`'de o yola bağlanan profili iki biçimde arar (`profile <ad> <yol>` ve Docker belgesindeki `"<yol>" flags=…`), `/sys/kernel/security/apparmor/profiles`'ta yüklü olduğunu görür; yoksa durur (profil yazmak ayrı onaylı değişiklik). Envanterde `rootlesskit` satırı var ama yol ölçülmedi. Joker biçimli profil tanınmaz (betik durur; elle okunur).
- **Açılışta başlama:** linger + kullanıcı `docker.service` etkin + konteynerlerde `restart: unless-stopped` (ölçüm). VPS yeniden başlatılamadığı için (G10) deneme `systemctl restart user@<uid>.service` ile; **gerçek yeniden başlatma açık nokta**.
- **`skinora-ops` (2C):** root sahipli `/usr/local/sbin/skinora-ops`, `panel ALL=(skinora) NOPASSWD: …` ile `skinora` olarak; `env_reset` yüzünden `XDG_RUNTIME_DIR`/`DOCKER_HOST`'u betik kendisi koyar.
- **Provada SQL Server belleği:** SQL Server kendi cgroup'unun sınırına bakar, dilimin `MemoryMax`'ını görmez (tahmin, belgeye dayalı); `70-prova.sh db` başlatmadan önce `docker update --memory` (varsayılan 2560m) koyar ve compose'un konteyneri yeniden yaratmadığını denetler.
- **Root Docker:** `disable --now` + `mask` (açılışta ve socket etkinleşmesiyle başlamaz); `/var/lib/docker` korunur.
- **Kesinti tahmini:** ~15–25 dk (tahmin; dökümü §K.11) — prova dışa/içe aktarma sürelerini ölçer.

## Taşımadan sonraki prova ölçütleri (kriter 6) — seçim ve gerekçe

Kaynak: T172 prova planı (kilitli, sahibin çalışma klasöründe; senaryo kimlikleri o plandan). Ölçüt: rootless'ın değiştirdiği her şeye (dosya sahipliği, volume'ler, ağ, imza servislerinin anahtar okuması, açılış) dokunan en az bir senaryo; değişmeyen iş mantığı (kurallar, ekranlar) yeniden koşulmaz.

| Senaryo | Neden |
|---|---|
| S0.6–S0.12 (volume'ler, sağlık, kenar, açılış kayıtları, migration, tünel, Grafana kuralları) | Her konteyner yeni uid eşlemesiyle açılıyor mu, volume'ler ve bind mount'lar okunup yazılıyor mu |
| S0.14, S0.16, S0.18 (heartbeat, mutabakat işi) | Dışa giden bağlantı (slirp4netns) ve zamanlanmış işler |
| S1.1, S1.6 (HTTPS; `UserLoginLogs` IP'si gerçek, `172.30.161.x` değil) | Tünel + gerçek IP zinciri değişmedi mi |
| Steam taklidi açık + tohum (EK-4, §K.9; `steam-fake.sh` `skinora` olarak) | Üçüncü overlay ve yeni volume rootless'ta |
| S5.1–S5.4 (Nile'da küçük depozit görülür) | TRON servisi zinciri okuyor, veritabanına yazıyor |
| S8.1–S8.4 (Sepolia'da küçük depozit görülür) | Ethereum servisi, işlem günlüğü volume'ü |
| Admin iptali → `BUYER_REFUND` onaylanır ve onaylanmış görünür | **İmza** servisleri anahtar dosyalarını (444, yeni sahip) okuyor ve defter volume'leri (`tron-deposit-refunds`, `ethereum-tx-journal`) yazılabilir — en riskli para yolu |
| S17.4 (sonraki 03:00 mutabakatı temiz), S17.7 (çalan para alarmı yok) | Taşınan para kayıtları zincirle tutarlı |

## Test Sonuçları

```
bash -n scripts/rootless/*.sh                         → 9/9 temiz
shellcheck 0.12.0 -x scripts/rootless/*.sh test-fakes/docker → 0 bulgu (yerel, koalaman/shellcheck:stable)
node --test scripts/rootless/rootless.test.mjs (Windows, Git Bash)      → 55/55 (40-ownership'in 2 testi Linux mod/uid ister, Windows'ta atlanır)
node --test scripts/rootless/rootless.test.mjs (node:24-bookworm, yerel Linux konteyneri, node kullanıcısı) → 57/57
```

Kapsam: uid hesabı (`subid_range` ad/uid ile, aralık yok / iki aralık / kısa / bozuk satır; `map_container_id` 0, 1, 10001 → 175536, 65534, aralık dışı; `next_free_subid_start`; çakışma); manifest (sıradan bağımsız eşit, bir bayt fark → durur); para sorgusu (bütün tablolar, yazma ifadesi yok, `$(` yok, `--as-of` doğrulaması); `VOLUME_KEYS` = compose; 27 argüman denetimi (yasak kullanıcı, eksik/bozuk run-id, prova + `/opt/skinora`, root olmadan `--apply`, `50-verify --apply`, `--phase`, `--db-memory` vb. — hiçbirinde değiştiren komut çağrılmadı); her betik `bash -n` ve `set -euo pipefail`; host'ta sır dosyası okuyan komut yok, konteyner içi sır yolu tam iki yerde; önizleme hiçbir şey değiştirmez (00'da çağrı kaydı boş, 20'de arşiv yok); dışa→içe aktarma uçtan uca eşit; geri alma koruması; `50-verify` önce/sonra ve `--phase rollback`.

### Bozma tablosu (sahte docker ile — betik durur)

| Bozma | Beklenen | Sonuç |
|---|---|---|
| Yedek klasöründe beklenmeyen uid (yanlış uid) | `40-ownership` durur, chown yok | ✓ "owned by neither 10001:10001 nor 241072:241072 (wrong uid?)" (Linux) |
| Sır dosyası 644 | `40-ownership` durur | ✓ |
| Eksik volume (kaynakta) | `20-export` durur | ✓ |
| Listede olmayan proje volume'ü | `20-export` durur | ✓ |
| Hedefte compose sonrası eksik volume | `30-import` durur | ✓ |
| Compose etiketi olmayan volume | `30-import` durur | ✓ |
| Arşiv bozuk (SHA-256) | `30-import` hiçbir şey oluşturmadan durur | ✓ |
| İçe aktarılan içerik farklı (eşleşmeyen özet) | `30-import` durur, `import.done` yazılmaz | ✓ |
| 65535 üstü uid | `20-export` durur | ✓ |
| Prova (`--live-copy`) arşivi gerçek kullanıcıya | `30-import` durur | ✓ |
| Hedefte daha önce çalışmış konteyner | `30-import` durur | ✓ |
| Geri almada taşıma öncesi arşiv bozuk | `30 --to root` root'ta hiçbir şey oluşturmadan durur | ✓ |
| Para tablosu satır sayısı farklı / tablo eksik | `50-verify` FAIL, çıkış ≠ 0 | ✓ |
| CHECKDB çıktı verdi | `50-verify` FAIL | ✓ |
| Root'ta konteyner çalışırken root Docker'ı kapatma | `60` durur | ✓ |
| AppArmor profili kurulu yola bağlanmıyor / Ubuntu 22.04 | `00` durur | ✓ |
| AppArmor profili var ama yüklü değil (yüklü listede yok, grep çıkış 1) | `00` durur | ✓ |
| Yüklü profil listesi okunamıyor (dosya yok / izin yok, grep çıkış 2) | `00` önizlemede uyarır ("not measured"), `--apply`'da hiçbir şey yapmadan durur | ✓ (izin yok durumu yalnız Linux, root olmayan kullanıcı) |

### CI düzeltmesi (CI run `49616457085`, iş 3c)

- **Kök neden:** GitHub runner'ında `/sys/kernel/security/apparmor/profiles` var ve `[ -r ]` doğru dönüyor, ama root olmayan kullanıcıya `grep` "Permission denied" (çıkış 2) veriyor. Betik çıkış 2'yi "yüklü değil" (çıkış 1) sayıp durdu → iki önizleme testi (named/path) kırmızı. Testler gerçek yolu okuyordu; yerel Linux konteynerinde dosya olmadığı için görülmedi.
- **Değişiklik:** `00-host-prepare.sh` grep çıkışını ayırır — 0 yüklü, 1 durur, 2+ (okunamıyor) önizlemede uyarı, `--apply`'da durur (fail-closed; `--apply` zaten root ister, root dosyayı okuyabilir). Yol `ROOTLESS_APPARMOR_PROFILES` ile verilebilir (varsayılan gerçek yol, diğer `ROOTLESS_*` sahte yollarıyla aynı düzen). Testler her zaman sahte yüklü liste verir; "yüklü değil" ve "okunamıyor" (dosya yok + izin yok) için 3 test eklendi.
- **Test:** `node --test "scripts/**/*.test.mjs"` Windows (node 24.12, Git Bash) 361 test → 360 geçti, 1 atlandı (izin yok testi), 0 kaldı; Linux (`node:24-bookworm`, `node` kullanıcısı) 287/287 (Docker isteyen 5 takım konteynerde atlanır); `rootless.test.mjs` tek başına Windows 57/57 + 1 atlandı, Linux 60/60. `bash -n` 9/9, shellcheck 0 bulgu.

İlk Linux koşusunda sahte docker'ın açma komutu `-p` olmadan açıyordu ve betiğin `umask 077`'si modları değiştirdi → karşılaştırma **yakaladı** (gerçek betik `-xpf` kullanıyor; sahte düzeltildi). Yani mod farkı da manifestte görünüyor.

## Gerçek Uç

Yok. Betikler yerelde yalnız sahte `docker`/`systemctl`/`getent` ile koştu; sunucuya, VPS'e ya da uzak bir Docker'a bağlanılmadı (talimat). Yerel Docker Desktop yalnız shellcheck ve Linux test konteyneri için kullanıldı. Uygulama kodu ve diğer ortamların compose davranışı değişmedi; sır yok.

## Altyapı Değişiklikleri

- Uygulama, migration, compose dosyası değişmedi. CI: `3c` işine shellcheck adımı (runner imajında shellcheck var — GitHub runner imajı listesine dayanır, ölçülmedi; yoksa adım kırmızı olur).
- Sunucuda (kriter 9, yönetici): paketler `uidmap`, `slirp4netns`; kullanıcılar `skinora` (kalıcı) ve `skinora-prova` (geçici); root Docker maskeli; `/opt/skinora` sahipliği.

## Mini güvenlik kontrolü

- **⚠ PARA:** taşınan volume'ler para defterini taşır. Koruma: yığın durmuşken dışa aktarma; SHA-256 + dosya başına SHA-256 manifest iki uçta; para tabloları ve CHECKDB önce/sonra; prova arşivi gerçeğe alınamaz; hedefte daha önce çalışmış veri üzerine yazılmaz; geri alma güncel veriyle. İmza servislerinin anahtar okuması taşımadan sonra `BUYER_REFUND` ile sınanır.
- **⚠ GÜVENLİK:** betikler sır içeriği okumaz; sır dosyaları yalnız `chown` edilir (modlar korunur ve ölçülür). Provaya hiçbir canlı sır gitmez (boş dosyalar + yeni `sa` parolası). Prova arşivleri (canlı veri, kişisel veri içerir) `/root` altında 700 ve teardown'da silinir. `skinora` sudo almaz, `docker` grubunda değil.
- **Kalan risk:** kesinti sırasında dış izleme alarmı (§K.11 notu); `/var/lib/docker` ve `export-*` arşivleri 7 gün diskte (root 700).

## Commit & PR

- Dal: `task/T172o-rootless-docker` — `origin/main` `c3eff00b`'den açıldı, PR'dan önce `b1ff21cc`'nin (T172m + T172n kapanışı, #412) üstüne yeniden kuruldu (yalnız belge başlıkları ve tracker satırları çakıştı; `11_F9.md` ana daldaki CRLF satır sonlarıyla korundu).
- Commit'ler: görev tanımı `21890e41`; betikler + testler + CI `a08f7217`; AppArmor yol biçimi + `--phase rollback` `23624d30`; prova bellek sınırı `4b1fc288`; prova ağ ölçümü `715a8242`; belgeler + rapor `990c6c8e`, rapor güncellemesi `15450887`; PR numarası bir sonraki commit.
- PR: [#413](https://github.com/turkerurganci/Skinora/pull/413). CI'yi yönetici izler.

## Known Limitations / Follow-up

- **VPS yeniden başlatma** denenemiyor (G10): açılışta başlama yalnız `user@<uid>` yeniden başlatmasıyla sınanır; ilk izinli yeniden başlatmada aynı ölçüm.
- **Steam taklidi volume'ü** (`skinora-steam-fake-state`) taşıma listesinde yok: geri almada taklit açıksa `20-export --from user` durur; taklidin durumu geri alma yolunda taşınmaz (§K.11).
- **Tahminler:** `skinora` subuid başlangıcı 165536 ve uid 1001; redis/nginx/curl imaj uid'leri; kesinti süresi; slirp4netns ve SQL Server bellek davranışı belgeye dayalı — prova ve `00`'ın ölçümü düzeltir.
- **AppArmor joker profili** tanınmaz (fail-closed).
- **Grafana alarm okuması** Grafana imajında `curl` olduğunu varsayar; yoksa satır `UNMEASURED` olur (elle Alerting → Firing).
- G10 iptables farkı (root Docker zincirleri servis durunca kalır mı) ölçülecek.

## Notlar

- **Çalışma ağacı:** ana checkout'ta izlenmeyen `sh.exe.stackdump` (bizim değil) vardı; dokunulmadı. İş `origin/main`'den açılan ayrı worktree'de (`C:\projects\Escrow-T172o`) yapıldı.
- **Main CI (başlangıç):** son main koşuları yeşil — `49443588686` (E2E), `49443487352`, `49443487327` (T172n), `49434271967` (E2E), `49407257190` (T172m).
- **Bağımlılık:** T172n tracker'da ⏳ (doğrulama bekliyor); T172o ona kodla bağlı değil (yalnız sıra).
- **Dış varsayımlar:** Docker rootless belgesi (setuptool, slirp4netns varsayılanı, rootlesskit bayrakları, Ubuntu 24.04 AppArmor profili, cgroup v2 bellek yetkisi) — ölçülmedi, betikler sunucuda ölçer ya da durur. Sunucu olguları envanter dosyasından.
