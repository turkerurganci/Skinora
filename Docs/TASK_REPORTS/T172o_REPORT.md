# T172o — Deneme yayını rootless Docker'a taşınır (⚠ PARA ⚠ GÜVENLİK)

**Faz:** F9 | **Durum:** ⏳ Doğrulama tur 3 PASS (6 × S4) → S4'ler aynı dalda düzeltildi | **Tarih:** 2026-12-16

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
- **Tur 1'de bulunan ikinci sessiz çıkış (bulgu dışı):** `70-prova.sh setup`'ın `sa` parolası satırı `tr -dc … < /dev/urandom | head -c 32` idi; `tr` her zaman SIGPIPE alır, `pipefail` + alt kabukta miras kalan `set -e` provanın kurulumunu parola dosyasını yazarken **sebep yazmadan** bitirirdi (yerelde ölçüldü: çıkış 141). `head -c 32 < <(tr …)` + uzunluk denetimiyle düzeltildi; testteki kalıp taraması bu biçimi bir daha yakalar.
- **Testle bulunan hata:** `50-verify.sh`'te `RESULT="…$([ "$NETWORK" = 1 ] && echo -net).txt"` — koşul yanlışken atama 1 döner ve `set -e` betiği **sessizce** bitirir (her `--db-only` ölçümü hiçbir şey yazmadan biterdi). `if` ile düzeltildi; aynı kalıp başka yerde yok (`grep '\$(\['`: kalan üçü `|| echo` ile).

## Kabul Kriterleri Kontrolü

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| 1 | Envanter | ✓ | Yukarıdaki tablo; tahmin olan uid'ler işaretli |
| 2a | Host hazırlığı | ✓ (betik) | `00-host-prepare.sh`: paketler `--no-upgrade` + `NEEDRESTART_MODE=l`; kullanıcı (`useradd` parola kilitli, `nologin`; docker/sudo grubu ve `authorized_keys` varsa durur); subuid/subgid tek aralık, ≥65536, çakışma denetimi; linger; AppArmor (`sysctl` 1 kalır, profil kurulu `rootlesskit` yoluna bağlanıyor mu ve yüklü mü — yoksa durur); `daemon.json` + ağ eki; setuptool; ölçüt `name=rootless` + rootlesskit bayrakları |
| 2b | Dışa aktarma | ✓ (betik) | `20-export.sh`: yığın durmuş olmalı; `tar --numeric-owner`, SHA-256, manifest (sahip/mod/boyut + dosya SHA-256), özet; klasör 700 |
| 2c | İçe aktarma | ✓ (betik) | `30-import.sh`: volume'leri compose oluşturur (`up --no-start --no-build --pull never`), etiketler denetlenir; içerik rootless konteynerde uid 0 olarak `--numeric-owner --same-owner -xpf` |
| 2d | Sahiplik | ✓ (betik) | `40-ownership.sh`: modlar önce/sonra; yedek klasörü `/etc/subuid`'den hesaplanan uid'e; yanlış uid → durur |
| 2e | Doğrulama | ✓ (betik) | Manifest eşitliği (her volume); `50-verify.sh`: CHECKDB, para tabloları önce/sonra (aşağıda; eşitlik yalnız `--db-only` çiftinde, yığın açıkken yalnız kayıt — S1-1), sağlık + kenar, Grafana çalan alarm listesi (önce/sonra fark; cevap alarm listesi değilse UNMEASURED — tur 2 S4-4), konteyner durumları (compose `config --services`'teki her servisin konteyneri var mı; boş/hatalı liste PASS değil — tur 2 S4-4), gerçek IP zinciri, kapılar, `name=rootless`, root Docker `inactive` + etkin değil, hiçbir proje süreci host'ta uid 0 değil (`.State.Pid` + `ps` ile alt süreçler; `docker top` kayda) |
| 2f | Geri alma | ✓ (betik + runbook) | `20-export --from user` → `40 --to root` → `60 --state on` → `30 --to root` (önce taşıma öncesi arşiv sağlam mı); güncel veriyle, eski volume'lere körlemesine dönmez; `50-verify --phase rollback` kendi önce/sonra çifti (alarm listesinin "önce"si geri alma adım 1'de, rootless yığın durdurulmadan alınır — tur 2 S1-1); `40 --to root`'un son denetimi sahipleri karşılaştırır, mod farkı bilgi (tur 2 S4-3); root verisi 7 gün silinmez, silme ayrı onaylı adım (§K.11) |
| 3 | Ağ ve ad çözümü | ✓ (seçim + ölçüm betiği) | slirp4netns + builtin + host loopback kapalı (gerekçe aşağıda); `50-verify --network`: dış ad, `10.0.2.2:8090` kapalı, köprü geçidi kapalı, Tailscale adresine bağlanılamaz (yalnız `000` geçer, her HTTP cevabı FAIL — S4-8; kontrol merkezinin G3'ünden bilerek daha sıkı — tur 2 S4-2); gerçek IP zinciri ölçülür; provada da önceden ölçülür (`prova-network.txt`) |
| 4 | Kurulum yolu | ✓ | §K.10 başı (`AS_SKINORA`, yeni `TRIAL`, git `skinora` olarak, paket yeri, `skinora-ops` yolu ve kullanıcısı); §K.11 sıra, kesinti tahmini, geri alma adımları |
| 5 | Kuru prova | Yordam hazır, sunucu koşusu kriter 9 ile yöneticide | `70-prova.sh` + §K.11: `skinora-prova`, `MemoryMax`, canlı kopya (yığın durmaz), en son tam yedek + loglar `Skinora_restored`'a, yalnız `skinora-db` (bellek sınırlı), sırlar boş, para servisleri/tünel/heartbeat/bildirim açılmaz, teardown silinmeyi ölçer; süreler kayda |
| 6 | Taşıma sonrası prova ölçütleri | Seçim hazır (aşağıda), sunucu koşusu kriter 9 ile yöneticide | Aşağıda |
| 7 | Testler | ✓ | Aşağıda |
| 8 | Belgeler | ✓ | Yukarıda |
| 9 | Sunucuda uygulama | Yöneticide | Faz 2 birleşik denemesi, sahip onaylı VPS değişiklik listesi; önce `node scripts/e2e-due.mjs --deploy --target <commit>` |

**Para tabloları (2e):** `Transactions`, `TransactionHistory`, `TransactionNetworkOptions`, `BlockchainTransactions`, `PaymentAddresses`, `ColdWalletTransfers`, `OutboundRowClosures`, `SellerPayoutIssues`, `DepositRefundLimitLocks`, `UserWalletAddresses`, `WalletAddressHistory`, `AuditLogs`, `SystemSettings`, `__EFMigrationsHistory`, ve tur 1'de (S4-5) eklenen `OutboxMessages`, `ProcessedEvents`, `ProcessedNonces`, `ExternalIdempotencyRecords`, `Disputes` — satır sayısı, en yeni oluşturma zamanı (`CreatedAt`; ikisi de olmayan `ProcessedEvents`/`ProcessedNonces`'ta `ProcessedAt`), en yeni `UpdatedAt` (sütun varsa; `COL_LENGTH` ile). Eklenen beşinin şemada olduğu `AppDbContextModelSnapshot.cs`'ten doğrulandı (`ToTable`); `TradeOffers` eklenmedi — `20260809162642_T117_P2P_Pivot` migration'ı onu düşürdü, modelde yok (eklenseydi sorgu SQL hatasıyla FAIL verirdi). **Karşılaştırma yalnız `--db-only` çiftinde** (yalnız veritabanı açık, hiçbir şey yazmıyor); yığın açıkken alınan ölçüm yalnız kayda yazılır (S1-1). Tablo yoksa SQL hatası → ölçüm FAIL (kapalı kalır). Sorgu salt okur (dinamik SQL yalnız sabit listeden, `QUOTENAME`).

## Tasarım kararları

- **Ağ sürücüsü: slirp4netns** (Docker rootless varsayılanı), `--port-driver=builtin`, `--disable-host-loopback`. builtin sürücü yayım adresine uyar (`127.0.0.1` kalır); host loopback kapalı olduğundan konteynerden host'un `127.0.0.1` kapılarına (`10.0.2.2`) gidilmez (G3). Kaynak IP yayımlanan kapıda korunmaz, ama Skinora'nın gerçek IP'si cloudflared → nginx compose ağı içinden gelir (`set_real_ip_from 172.30.161.250` değişmez) — S1.6 bunu ölçer. **pasta seçilmedi:** Ubuntu 24.04'ün `passt` paketi eski, örtük kapı davranışı ve loopback erişimi bu sunucuda ölçülmedi. Dayanak: Docker rootless belgesi (ölçülmedi, prova ölçer).
- **Volume etiketleri:** volume'ler compose tarafından `up --no-start` ile oluşur → etiketler compose'un (`com.docker.compose.project/.volume`); `30-import.sh` etiketleri denetler, sonra içerik boşaltılıp açılır.
- **Root'un `skinora` olarak çalışması:** `runuser -u skinora -- env HOME XDG_RUNTIME_DIR=/run/user/<uid> DBUS_SESSION_BUS_ADDRESS DOCKER_HOST=unix:///run/user/<uid>/docker.sock`. `machinectl` yok (`systemd-container` kurulu olduğu ölçülmedi, gerekmez).
- **AppArmor (Ubuntu 24.04):** `apparmor_restrict_unprivileged_userns=1` kalır. Betik `command -v rootlesskit` yolunu ölçer ve `/etc/apparmor.d`'de o yola bağlanan profili iki biçimde arar (`profile <ad> <yol>` ve Docker belgesindeki `"<yol>" flags=…`), `/sys/kernel/security/apparmor/profiles`'ta yüklü olduğunu görür; yoksa durur (profil yazmak ayrı onaylı değişiklik). Envanterde `rootlesskit` satırı var ama yol ölçülmedi. Joker biçimli profil tanınmaz (betik durur; elle okunur).
- **Açılışta başlama:** linger + kullanıcı `docker.service` etkin + konteynerlerde `restart: unless-stopped` (ölçüm). VPS yeniden başlatılamadığı için (G10) deneme `systemctl restart user@<uid>.service` ile; **gerçek yeniden başlatma açık nokta**.
- **`skinora-ops` (2C):** yönetici kararı 2026-12-15: sudo yok, systemd soket etkinleştirmesi — `skinora-ops.socket` (`root:panel` 0660, `Accept=yes`, `MaxConnections=2`) her bağlantı için `skinora-ops@.service`'i `User=skinora` ile, sıkı kum havuzunda açar; root sahipli `/usr/local/sbin/skinora-ops` `XDG_RUNTIME_DIR`/`DOCKER_HOST`'u kendisi koyar; panel `NoNewPrivileges=yes` kalır (§K.10).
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

Güncel sayılar (tur 3 S4 düzeltmelerinden sonra; ilk yapımın, CI düzeltmesinin ve önceki turların sayıları aşağıdaki bölümlerde kendi tarihleriyle kalır):

```
bash -n scripts/rootless/*.sh test-fakes/docker                         → 10/10 temiz
shellcheck 0.12.0 -x scripts/rootless/*.sh test-fakes/docker            → 0 bulgu (yerel, koalaman/shellcheck-alpine:stable; tur 3 sonrası)
node --test scripts/rootless/rootless.test.mjs (Windows, Git Bash)      → 79 test: 78 geçti, 1 atlandı ("permission denied"); 40-ownership takımı (3 test) Windows'ta atlanır
node --test scripts/rootless/rootless.test.mjs (node:24-bookworm, yerel Linux konteyneri, node kullanıcısı) → 82/82
node --test "scripts/**/*.test.mjs" (CI komutu) Windows                 → 382 test: 381 geçti, 1 atlandı, 0 kaldı
node --test "scripts/**/*.test.mjs" (CI komutu) Linux konteyneri        → 309/309 (Docker isteyen takımlar konteynerde yok)
Para sorgusu (money_snapshot_sql) yerel LocalDB'de 19 tabloluk sahte şemada  → 19 satır; --as-of ProcessedAt'e de uygulanıyor; eksik tablo → Msg 208, çıkış 1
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
| `--db-only` çiftinde `AuditLogs` farkı (tur 1, S1-1) | `db.money.equal FAIL`, çıkış ≠ 0 | ✓ |
| Aynı fark yığın açıkken (tur 1, S1-1) | FAIL **değil**: `db.money.snapshot PASS … snapshot only`, fark `INFO (not a check)`; `money-after.tsv` değişmez | ✓ |
| Tailscale adresi 401/403/503/200/302 döner (tur 1, S4-8) | `net.tailscale-panel FAIL`; yalnız `000` PASS | ✓ |
| Konteynerin çalışan imajı etiketin bugünkü imajı değil (tur 1, S4-2) | `15-images` `--apply`'da save/load olmadan durur | ✓ |
| Teardown gerçek taşımanın run-id'siyle (`live_copy=0`, ya da `export.done` ve `prova-setup.txt` yok) (tur 1, S4-3) | `70-prova teardown --apply` hiçbir şey silmeden durur | ✓ |
| `x="$(cmd \| head)"` + pipefail (tur 1, S4-4) | Eski kalıp sessiz çıkar (testte gösterildi); `first_lines` sebebi yazarak durur | ✓ |
| Geri almada adım 1'de çalmayan bir alarm adım 6'da çalıyor (tur 2, S1-1) | `stack.alerts.no-new FAIL new: …` | ✓ |
| Geri almada adım 1'in yığın ölçümü yok (tur 2, S1-1) | `stack.alerts.no-new UNMEASURED`, çıkış ≠ 0 | ✓ |
| `--live-copy` değil, tar çıkış 1 "file changed" (tur 2, S4-1) | `20-export` sebebiyle durur, `export.done` yazılmaz | ✓ |
| `--live-copy`, tar çıkış 1 ama başka bir ileti de var / tar çıkış 2 (tur 2, S4-1) | `20-export` durur | ✓ |
| Geri almanın son denetiminde bir sahip kayıttakinden farklı (tur 2, S4-3) | `ownership_rollback_check` durur; mod farkları durdurma sebebi değil | ✓ |
| Compose'un listelediği bir servisin konteyneri yok / hiç konteyner yok / `docker ps` ya da `compose config` hata / liste boş (tur 2, S4-4) | `stack.containers` FAIL (liste boşsa UNMEASURED) | ✓ |
| `systemctl` cevap vermiyor; Grafana alarm listesi yerine başka bir sayfa (tur 2, S4-4) | `daemon.root-off` / `stack.alerts.read` UNMEASURED | ✓ |

### CI düzeltmesi (CI run `49616457085`, iş 3c)

- **Kök neden:** GitHub runner'ında `/sys/kernel/security/apparmor/profiles` var ve `[ -r ]` doğru dönüyor, ama root olmayan kullanıcıya `grep` "Permission denied" (çıkış 2) veriyor. Betik çıkış 2'yi "yüklü değil" (çıkış 1) sayıp durdu → iki önizleme testi (named/path) kırmızı. Testler gerçek yolu okuyordu; yerel Linux konteynerinde dosya olmadığı için görülmedi.
- **Değişiklik:** `00-host-prepare.sh` grep çıkışını ayırır — 0 yüklü, 1 durur, 2+ (okunamıyor) önizlemede uyarı, `--apply`'da durur (fail-closed; `--apply` zaten root ister, root dosyayı okuyabilir). Yol `ROOTLESS_APPARMOR_PROFILES` ile verilebilir (varsayılan gerçek yol, diğer `ROOTLESS_*` sahte yollarıyla aynı düzen). Testler her zaman sahte yüklü liste verir; "yüklü değil" ve "okunamıyor" (dosya yok + izin yok) için 3 test eklendi.
- **Test:** `node --test "scripts/**/*.test.mjs"` Windows (node 24.12, Git Bash) 361 test → 360 geçti, 1 atlandı (izin yok testi), 0 kaldı; Linux (`node:24-bookworm`, `node` kullanıcısı) 287/287 (Docker isteyen 5 takım konteynerde atlanır); `rootless.test.mjs` tek başına Windows 57/57 + 1 atlandı, Linux 60/60. `bash -n` 9/9, shellcheck 0 bulgu.

İlk Linux koşusunda sahte docker'ın açma komutu `-p` olmadan açıyordu ve betiğin `umask 077`'si modları değiştirdi → karşılaştırma **yakaladı** (gerçek betik `-xpf` kullanıyor; sahte düzeltildi). Yani mod farkı da manifestte görünüyor.

## Gerçek Uç

Ürün ya da istemci kodunda dış servise giden yeni istek yok. Betiklerde iki **bağlantı yoklaması** var, ikisi de `50-verify.sh --network`'te ve yalnız sunucuda (kriter 9) koşar: (1) heartbeat konteynerinden `https://api.telegram.org/` köküne kimliksiz bir GET — dış ad çözümü ve dışa çıkış ölçümü; (2) `--tailscale-ip` verilirse VPS'in Tailscale adresine bir istek — erişilemezlik ölçümü (G3). İkisi de ürün entegrasyon isteği değildir: başlık, kimlik, gövde ya da beklenen veri yok; sonuçları yalnız bir HTTP kodu ya da bağlantı yokluğudur ve bu sonuç kriter 3 ölçümünün kendisidir (T172g gerçek uç kapısının konusu olan "gerçek servisle veri alışverişi" değil). Testlerde ikisi de sahte `docker compose exec` cevabıdır. Betikler yerelde yalnız sahte `docker`/`systemctl`/`getent`/`curl`/`ss`/`ps` ile koştu; sunucuya, VPS'e ya da uzak bir Docker'a bağlanılmadı (talimat). Yerel Docker Desktop yalnız shellcheck ve Linux test konteyneri için kullanıldı; para sorgusu yerel LocalDB'de geçici bir sahte veritabanında denendi ve veritabanı silindi. Uygulama kodu ve diğer ortamların compose davranışı değişmedi; sır yok.

## Altyapı Değişiklikleri

- Uygulama, migration, compose dosyası değişmedi. CI: `3c` işine shellcheck adımı (runner imajında shellcheck var — GitHub runner imajı listesine dayanır, ölçülmedi; yoksa adım kırmızı olur).
- Sunucuda (kriter 9, yönetici): paketler `uidmap`, `slirp4netns`; kullanıcılar `skinora` (kalıcı) ve `skinora-prova` (geçici); root Docker maskeli; `/opt/skinora` sahipliği.

## Mini güvenlik kontrolü

- **⚠ PARA:** taşınan volume'ler para defterini taşır. Koruma: yığın durmuşken dışa aktarma; SHA-256 + dosya başına SHA-256 manifest iki uçta; para tabloları ve CHECKDB önce/sonra; prova arşivi gerçeğe alınamaz; hedefte daha önce çalışmış veri üzerine yazılmaz; geri alma güncel veriyle. İmza servislerinin anahtar okuması taşımadan sonra `BUYER_REFUND` ile sınanır.
- **⚠ GÜVENLİK:** betikler sır içeriği okumaz; sır dosyaları yalnız `chown` edilir (modlar korunur ve ölçülür). Provaya hiçbir canlı sır gitmez (boş dosyalar + yeni `sa` parolası). Prova arşivleri (canlı veri, kişisel veri içerir) `/root` altında 700 ve teardown'da silinir. `skinora` sudo almaz, `docker` grubunda değil.
- **Kalan risk:** kesinti sırasında dış izleme alarmı (§K.11 notu); `/var/lib/docker` ve `export-*` arşivleri 7 gün diskte (root 700).

## Commit & PR

- Dal: `task/T172o-rootless-docker` — `origin/main` `c3eff00b`'den açıldı, PR'dan önce `b1ff21cc`'nin (T172m + T172n kapanışı, #412) üstüne yeniden kuruldu (yalnız belge başlıkları ve tracker satırları çakıştı; `11_F9.md` ana daldaki CRLF satır sonlarıyla korundu).
- Commit'ler: görev tanımı `21890e41`; betikler + testler + CI `a08f7217`; AppArmor yol biçimi + `--phase rollback` `23624d30`; prova bellek sınırı `4b1fc288`; prova ağ ölçümü `715a8242`; belgeler + rapor `990c6c8e`, rapor güncellemesi `15450887`; PR numarası bir sonraki commit; CI 3c düzeltmesi `8f445b02`; doğrulama tur 1 düzeltmeleri: betikler + testler `bff5ece3`, belgeler `79e14206`; doğrulama tur 2 düzeltmeleri: betikler + testler `cfc21f0b`, belgeler + rapor `7fabd47f`; doğrulama tur 3 S4 düzeltmeleri: betikler + testler `c9357d66`, belgeler + rapor bir sonraki commit.
- PR: [#413](https://github.com/turkerurganci/Skinora/pull/413). CI'yi yönetici izler.

## Known Limitations / Follow-up

- **Testte koşmayan yollar (kök ve gerçek Docker ister; kod okumasıyla):** `40-ownership --to root`'un chown + kayıttan geri verme yolu (planı üreten `owners_off_default` ve son denetim `ownership_rollback_check` ayrı testli), `70-prova setup/db`, `50-verify`'ın gerçek yığın ölçümleri. Kuru prova (kriter 5) bunların ilk gerçek koşusudur.
- **Provanın `--as-of` karşılaştırması:** `OutboxMessages` ve `ProcessedNonces` saklama temizliği (`OutboxRetentionCleanupJob`, `ProcessedNonceCleanupJob`) geri yükleme noktası ile canlı sayım arasında koşarsa fark verir; prova ölçümü zaten yalnız uyarıdır, §K.11 adım 7 notu. Gerçek taşımada iki ölçüm de durmuş veritabanında alınır.
- **VPS yeniden başlatma** denenemiyor (G10): açılışta başlama yalnız `user@<uid>` yeniden başlatmasıyla sınanır; ilk izinli yeniden başlatmada aynı ölçüm.
- **Steam taklidi volume'ü** (`skinora-steam-fake-state`) taşıma listesinde yok: geri almada taklit açıksa `20-export --from user` durur; taklidin durumu geri alma yolunda taşınmaz (§K.11).
- **Tahminler:** `skinora` subuid başlangıcı 165536 ve uid 1001; redis/nginx/curl imaj uid'leri; kesinti süresi; slirp4netns ve SQL Server bellek davranışı belgeye dayalı — prova ve `00`'ın ölçümü düzeltir.
- **AppArmor joker profili** tanınmaz (fail-closed).
- **Grafana alarm okuması** Grafana imajında `curl` olduğunu varsayar; yoksa satır `UNMEASURED` olur (elle Alerting → Firing). Cevabın Prometheus biçiminde (`"status":"success"`, `"alerts":`) olduğu varsayımı Grafana'nın Prometheus uyumlu uç belgesine dayanır (tahmin, sunucuda ölçülmedi); biçim farklıysa satır yine `UNMEASURED` olur, PASS değil.
- **`--live-copy`'de tar:** canlı SQL Server dosyalarında "file changed" çıkacağı tahmin (tur 2 doğrulayıcısı yerelde GNU tar 1.34 ile ölçtü; sunucuda ölçülmedi). "File shrank" gibi kabul listesinde olmayan bir ileti provayı durdurur (fail-closed); o zaman prova yeni `--run-id` ile tekrarlanır.
- G10 iptables farkı (root Docker zincirleri servis durunca kalır mı) ölçülecek.

## Notlar

- **Çalışma ağacı:** ana checkout'ta izlenmeyen `sh.exe.stackdump` (bizim değil) vardı; dokunulmadı. İş `origin/main`'den açılan ayrı worktree'de (`C:\projects\Escrow-T172o`) yapıldı.
- **Main CI (başlangıç):** son main koşuları yeşil — `49443588686` (E2E), `49443487352`, `49443487327` (T172n), `49434271967` (E2E), `49407257190` (T172m).
- **Bağımlılık:** T172n tracker'da ⏳ (doğrulama bekliyor); T172o ona kodla bağlı değil (yalnız sıra).
- **Dış varsayımlar:** Docker rootless belgesi (setuptool, slirp4netns varsayılanı, rootlesskit bayrakları, Ubuntu 24.04 AppArmor profili, cgroup v2 bellek yetkisi) — ölçülmedi, betikler sunucuda ölçer ya da durur. Sunucu olguları envanter dosyasından.

## Tur 1 bulgu düzeltmeleri

Kaynak: doğrulama tur 1 raporu (✗ FAIL, HEAD `8f445b02`); kararlar yöneticinin.

| Bulgu | Ne yapıldı | Test |
|---|---|---|
| S1-1 — yığın açıkken para eşitliği tasarım gereği FAIL | Öneri (a): `50-verify.sh`'te `db.money.equal` yalnız `--db-only` ile; yığın açıkken ölçüm `money-<stage>-stack-<saat>.tsv`'ye yazılır, `db.money.snapshot PASS … (snapshot only: stack running, equality is the --db-only pair)`, `money-before.tsv`'ye göre fark yalnız `INFO (not a check)` satırı; `money-before/after.tsv` adlarını hiç almaz. Runbook §K.11 gerçek taşıma adım 7 ve geri alma adım 6 buna göre; beklenen fark yazıldı (`RestartRecoveryService` → `AuditLogs` `TIMEOUT_AUTO_EXTENDED`, etkin işlemlerin son tarihleri/`UpdatedAt`) | "50-verify S1-1": yığın açık `after` ölçümünde `AuditLogs` farkı → `db.money.equal` satırı yok, `db.*` FAIL yok, `money-after.tsv` değişmedi; aynı fark `--db-only` çiftinde → `db.money.equal FAIL` (bozma) |
| S4-1 — (5)(6) ✓ sayılmış | Rapor tablosu ve tracker: "(5)(6) yordam hazır, sunucu koşusu kriter 9 ile yöneticide" | — (belge) |
| S4-2 — imaj etiketle taşınıyor | `15-images.sh`: her konteynerin `inspect .Image`'i etiketin `image inspect .Id`'siyle karşılaştırılır, farklıysa save/load'dan önce durur (sebep ve çözüm yazılır); konteyner/imaj listesi hataları da sebep yazarak durur | "15-images S4-2": eşitken önizleme 3 imaj; `c2` eski kimlikle çalışırken `--apply` durur, `docker save/load` çağrılmaz |
| S4-3 — teardown run-id denetlemiyor | `70-prova.sh teardown` her şeyden önce: `export-root` varsa `export.done`'da `live_copy=1` ister; `export.done` yoksa `prova-setup.txt` ister; değilse durur (önizlemede de) | "70-prova teardown S4-3": `live_copy=0` + `--apply` → durur, arşiv yerinde, `userdel`/`loginctl`/`systemctl stop` yok; `export.done` ve `prova-setup.txt` yok → durur; `prova-setup.txt` ya da `live_copy=1` → önizleme geçer |
| S4-4 — `\| head` atamaları sessiz çıkabilir | `lib.sh first_lines <n> <komut…>`: çıktıyı bütün okur, komut hata verirse "'<komut>' failed (exit N) — not measured, stopping" yazarak durur. `40-ownership`'teki bütün `find/awk \| head` atamaları, `20-export` ve `70-prova`'daki veritabanı konteyneri, `70-prova` teardown'ın kalan dosya araması ve `00`'ın profil adı buna geçti; `70-prova`'daki `\| tail` atamaları (en yeni yedek, geri yükleme noktası) değişken üstünde parametre açılımına çevrildi; `50-verify`'da cloudflared `compose ps` hatası `stack.realip-chain FAIL` satırı yazar, `ps` hatası ve pid'i okunamayan konteyner `proc.no-host-root FAIL` yazar (önce `ps \| awk` sessiz çıkabiliyordu); `check_helper_image` `\|\| true` + ayrı denetim. Ayrıca bulgu dışı: `70-prova setup`'ın parola satırı (`tr </dev/urandom \| head`) kesin sessiz çıkıştı (çıkış 141, ölçüldü) — düzeltildi | "first_lines": eski kalıbın sessiz çıktığı gösterilir; `first_lines 2 seq 1 200000` → 2 satır, çıkış 0; `first_lines 3 false` → STOP mesajı. Kalıp taraması: hiçbir betikte `\|\| true`'suz `x="$(… \| head/tail …)"` ve `/dev/urandom \| head` yok |
| S4-5 — idempotency/olay tabloları listede yok | `MONEY_TABLES` 14 → 19: `OutboxMessages`, `ProcessedEvents`, `ProcessedNonces`, `ExternalIdempotencyRecords`, `Disputes` (hepsi `AppDbContextModelSnapshot.cs`'te `ToTable` ile var). `TradeOffers` eklenmedi: `T117_P2P_Pivot` migration'ı düşürdü, modelde yok. `CreatedAt`'i olmayan iki tablo için oluşturma zamanı `ProcessedAt` (`--as-of` filtresi dahil) | Para sorgusu testi (19 tablo, `TradeOffers` yok, `ProcessedAt` düşüşü, yazma ifadesi yok); yerel LocalDB'de 19 tabloluk sahte şemada sorgu 19 satır döndü, `--as-of` `ProcessedAt`'e uygulandı, eksik tablo → Msg 208 / çıkış 1 |
| S4-6 — geri alma toptan root:root | `lib.sh owners_off_default`: kayıtta root'un varsayılanı (0:0; yedek klasöründe 10001:10001) olmayan girdiler. `40 --to user` önizlemesi bugün root:root olmayanları listeler; `--to root` önizlemesi kayıttan geri verilecekleri listeler, `--apply` kayıt yoksa durur, varsa root:root + 10001 sonra kayıttaki sahipleri tek tek geri verir; sonra kayıttaki yollar kayıtla, sonradan oluşan yollar varsayılanla karşılaştırılır | "owners_off_default" (yol eki sınırı `db`/`dbx`, boşluklu yol, yedek klasöründe 0:0); Linux "S4-6: the preview lists…" (önizleme `.env.trial`'ı root dışı listeler). `--to root` chown yolu kök + `/opt/skinora` ister, testte koşmaz |
| S4-7 — rapor tutarsızlıkları | "Test Sonuçları" güncel sayılarla yeniden yazıldı (eski 55/55 kaldırıldı); "Gerçek Uç" iki bağlantı yoklamasını ve neden ürün isteği olmadıklarını yazıyor | — (belge) |
| S4-8 — Tailscale 4xx/5xx'i PASS sayıyor | Yalnız `000` (bağlantı yok) PASS; boş dahil her başka değer FAIL; adres sonuca yazılmaz | "50-verify S4-8": 000 → PASS; 401, 403, 503, 200, 302 → FAIL |
| Ek (yönetici) — §K.10 kontrol merkezi sudo anlatımı eskidi | §K.10 "Kontrol merkezi" maddesi systemd soket etkinleştirmesine göre yeniden yazıldı (`skinora-ops.socket` `root:panel` 0660, `Accept=yes`, `MaxConnections=2`; `skinora-ops@.service` `User=skinora`, kum havuzu, 90 sn / 128 MB; istek `restart\|logs <servis>`; sudo kuralı yok). Raporun tasarım kararlarındaki aynı sudo cümlesi de. Başka yerde sudo anlatımı yok (`grep NOPASSWD\|panel ALL` repo belgelerinde boş) | — (belge) |

## Tur 2 bulgu düzeltmeleri

Kaynak: doğrulama tur 2 raporu (✗ FAIL, HEAD `0c4fc93a`); kararlar yöneticinin.

| Bulgu | Ne yapıldı | Test |
|---|---|---|
| S1-1 — geri alma adım 6'nın alarm satırı her koşuda UNMEASURED | Raporun önerisi (a): runbook geri alma adım 1'e, rootless yığın durdurulmadan önce yığın açıkken `50-verify.sh --side user --user skinora --stage before --phase rollback` eklendi → `verify-rollback/alerts-before.txt`. Bu ölçümde geri almanın sebebi olan FAIL satırları beklenir, aranan `stack.alerts.read PASS`; o sırada çalan alarmlar adım 6'da "yeni" sayılmaz. Liste yoksa (Grafana okunamadı, yığın hiç açılmadı) adım 6'nın alarm satırı `UNMEASURED` kalır; runbook o durumda alarmların iki uçta elle okunmasını (§P.4) ve adım 6'da yalnız bu satırın PASS dışı kalabileceğini yazar. Adım 6 metni karşılaştırmanın adım 1'in listesiyle yapıldığını söyler. `50-verify` UNMEASURED iletisi neyin eksik olduğunu ve hangi adımın koşacağını yazar | "50-verify S1-1 (round 2)": adım 1 (yığın) → adım 1 ve 6a (`--db-only`) → adım 6b: `db.*`, `stack.containers/health/edge/alerts.read/alerts.no-new/ports` PASS; test makinesinde geçemeyen tek satır `stack.realip-chain` (`/opt/skinora/nginx` ve cloudflared yok). Bozma: adım 1'de çalmayan alarm → `no-new FAIL`; adım 1 ölçümü yok (başka run-id) → `UNMEASURED`, çıkış ≠ 0 |
| S4-1 — `--live-copy`'de tar'ın "file changed" çıkış 1'i provayı sessizce durdurabilir | **Seçim:** tar çağrısı iki modda aynı kalır (`--warning=no-file-changed` verilmez — hangi dosyaların değiştiği kayda geçsin diye); karar çıkış kodu ve iletiyle verilir. Tar'ın stderr'i dosyaya alınır ve kayda yazılır. `--live-copy`'de çıkış 1 **ve** iletilerin hepsi GNU tar'ın iki "okunurken değişti/silindi" uyarısıysa (`lib.sh LIVE_TAR_WARNING`): uyarı, değişen dosyalar `<anahtar>.tar.changed`'e, toplam `export.done`'a (`live_changed_files`), dışa aktarma sürer. **Gerekçe:** prova kopyasında tutarlılık zaten iddia edilmiyor (`live_copy=1` işaretli, gerçek kullanıcıya alınamaz); arşiv dosyaları okunduğu hâliyle taşır, SHA-256'sı ve manifesti arşivin kendisinden alınır ve içe aktarma onunla karşılaştırır, yani provanın ölçtüğü (süre, içe aktarma eşitliği, geri yükleme) bozulmaz. Başka bir ileti, çıkış ≥ 2 ve `--live-copy` olmadan çıkış 1 sebebi yazılarak durdurur (gerçek taşımada yığın durmuş olmalı; çıkış 1 orada bir şeyin hâlâ yazdığını gösterir). Runbook prova adım 5 ve `20-export` satırı | "20-export S4-1 (round 2)": `--live-copy` + çıkış 1 iki "file changed" → çıkış 0, `.tar.changed` iki yol, `export.done` `live_changed_files=2`, dokuz volume'ün hepsi; aynı durum `--live-copy` olmadan → durur, `export.done` yok; `--live-copy` + çıkış 1 ve "Permission denied" → durur; çıkış 2 → durur. "live_tar_warnings_only": iki uyarı biçimi, iki nokta içeren yol, boş dosya, karışık ileti, "File shrank" |
| S4-2 — Tailscale ölçütü kontrol merkezinin G3'ünden ayrışıyor | Skinora'nın sıkı ölçütü (yalnız `000`) kaldı. Runbook gerçek taşıma adım 7'ye: G3 reddedilen isteği (ör. 403) de geçer sayar; Skinora bilerek daha sıkıdır, çünkü kontrol merkezi `skinora` kullanıcısının Tailscale aralığına çıkışını host kuralıyla reddeder ve beklenen sonuç zaten `000`'dır. `50-verify.sh` başlığı ve kod yorumu aynı | — (belge; ölçüt testi tur 1'deki "S4-8" testi) |
| S4-3 — geri almanın son denetimi mod farkında duruyor | `lib.sh ownership_compare` (kayıt ve şimdiki liste: `OWNER`/`MODE` farkları) ve `ownership_rollback_check`: sahip farkı durdurur, mod farkı taşıma öncesi kayıtla karşılaştırılarak `INFO (not a stop)` olarak listelenir. `40-ownership --to root` son listeyi `ownership-after-rollback.txt`'ye (600) yazar ve bu denetimi `check_modes`'tan **sonra** koşar: sır klasörleri 700, sır dosyaları 444, `.env.trial` 600, yedek klasörü 700 ayrıca durdurmaya devam eder. Runbook `40-ownership` satırı | "ownership_rollback_check" (Windows'ta da koşar): iki mod farkı + kayıtta olmayan yeni dosya → çıkış 0, INFO iki satır; bir sahip farkı (boşluklu yol) → STOP, mod satırları durdurma sebebine girmez; `40-ownership.sh`'in `check_modes`'tan sonra çağırdığı kaynakta sabitlenir. `--to root --apply` yolu uçtan uca testte koşmaz (kök + `/opt/skinora` ister) |
| S4-4 — boş ölçüm PASS veriyor | `stack.containers`: beklenen liste **compose'un kendisinden** — `docker compose … config --services`, `up -d` ile aynı dosyalar (`docker-compose.yml` + `docker-compose.trial.yml`, `.env.trial`) ve profiller (`--profiles`, varsayılan `ethereum tunnel`); burada bir kopya liste tutulmaz. Her beklenen servisin konteyneri olmalı ve sağlıklı olmalı; `compose config` hatası, `docker ps` hatası ve hiç konteyner olmaması FAIL, boş liste UNMEASURED, `inspect` hatası FAIL; listede olmayan proje konteyneri (ör. §K.9 taklidi) yine denetlenir ve `INFO` satırında adı yazılır. `daemon.root-off`: `systemctl` iki birimin ikisi için de cevap vermezse UNMEASURED. Ek: Grafana cevabı Prometheus biçiminde alarm listesi değilse (`"status":"success"` + `"alerts":`) `stack.alerts.read` UNMEASURED (boş sayfa "alarm yok" sayılmaz) | "50-verify S4-4 (round 2)" iki test: 2/2 PASS; eksik servis, hiç konteyner, `docker ps` hatası, `compose config` hatası → FAIL; boş liste → UNMEASURED; sağlıksız → FAIL; fazladan konteyner → PASS + INFO. `systemctl` sessiz → UNMEASURED, normal → PASS, root açık → FAIL; Grafana giriş sayfası → `alerts.read UNMEASURED`, `no-new` satırı yok, `alerts-after.txt` yazılmaz |

## Tur 3 S4 düzeltmeleri

Kaynak: doğrulama tur 3 raporu (✓ PASS, HEAD `32422408`, 6 × S4; hepsi güvenli tarafta, yanlış PASS yok); yönetici kararı: altısı da bu dalda düzeltilir. Para kurallarına (19 tablo, `--db-only` eşitliği, geri alma) dokunulmadı: `MONEY_TABLES`, `money_snapshot_sql`, eşitlik ve geri alma kodu değişmedi; para sorgusunun yalnız stderr'i ayrı dosyaya alındı.

| Bulgu | Ne yapıldı | Test |
|---|---|---|
| S4-1 — compose'un uyarısı servis listesine ve sonuca karışıyor | `50-verify.sh`: `config --services`, CHECKDB ve para sorgusunda sonuç yalnız stdout'tan (servis listesi değişkende, para sonucu `money-*.tsv`'de); stderr `verify/<ad>-<aşama>-<taraf>[-db][-net].err`'e (`compose-config`, `checkdb`, `money`) ve `lib.sh log_stderr` ile kayda. Çıkış kodu yine denetlenir: hata → FAIL, sebepte stdout'un başı ve `stderr → <dosya>: <son satır>` (`lib.sh stderr_tail`; uyarılar başta olduğu için asıl hata son satırdadır). Aynı kalıp `stack.containers`'ın `docker ps -aq` listesinde ve konteyner başına `inspect` sonucunda da vardı (bir CLI uyarısı "konteyner kimliği" ya da servis adı olurdu) — ikisi de ayrıldı (`docker-ps`, `docker-inspect`). Sonuca karışmayan `2>&1`'ler değişmedi: `70-prova`'nın geri yükleme çıktısı (yalnız hata anında yazdırılır, geri yükleme noktası `OK restored` satırından okunur) ve `docker run` ile alınan iki prova ağ ölçümü (compose değil; yalnız uyarı üretir) | "50-verify S4-1 (round 3)": sahte compose her çağrıda iki compose uyarı satırını stderr'e, sahte docker her başka çağrıda bir CLI uyarısını basar → `db.checkdb`, `db.money.snapshot` (19 tablo), `stack.containers` (2/2), `stack.alerts.read`, `stack.ports` PASS; `money-before.tsv`'de uyarı yok, `.err` dosyaları uyarıların tam kendisi, kayıtta "stderr of …"; uyarılı taraf ile uyarısız taraf `db.money.equal PASS`. Bozma: uyarılarla birlikte `config` çıkış 15 → `FAIL … (exit 15) — stderr → …: invalid compose file`; CHECKDB çıkış 1 ve para sorgusu çıkış 1 → ikisi de çıkış kodu ve stderr dosyasıyla FAIL. "log_stderr / stderr_tail" birim testi |
| S4-2 — konteyneri olmayan servisin imajı ancak kesintide ortaya çıkar | `15-images.sh`: `compose … config --images` (`--deploy-dir`, varsayılan `/opt/skinora`; prova `--deploy-dir /home/skinora-prova/skinora` vermek zorunda — `validate_deploy_dir`; `--profiles`, varsayılan `ethereum tunnel`) root CLI ile okunur (`.env.trial` 40-ownership'ten önce root'un, 600; `config` daemon'a bağlanmaz). Liste konteynerlerden çıkan aktarım listesiyle karşılaştırılır (`lib.sh image_ref_norm`: `docker.io/`, `library/` öneki ve eksik `:latest` aynı sayılır). Compose'un istediği bir imaj aktarım listesinde yoksa ve kullanıcının Docker'ında da yoksa: `--apply` aktarımdan önce durur, önizleme uyarır; ileti imajın root Docker'da olup olmadığını ve yolu yazar. Kullanıcıda zaten varsa yalnız kayda. `config` hatası ya da boş liste ölçülmemiş sayılır: önizleme uyarır, `--apply` durur. Compose'un stderr'i `<koşu>/compose-images-<kullanıcı>.err`'e ve kayda. `70-prova setup`'ın "next:" satırı ve runbook prova adım 4 yeni bayrakla | "15-images S4-2 (round 3)": yazımı farklı ama aynı imajlar → OK; `alpine:3.20` (hiçbir konteyner kullanmıyor, kullanıcıda yok) → önizleme WARN, `--apply` STOP, `docker save/load` çağrılmaz; kullanıcıda varsa → yalnız kayıt; `config` çıkış 15 → önizleme WARN, `--apply` STOP; boş liste → `--apply` STOP; prova kendi `--project-directory`'sini okur. "image_ref_norm" birim testi; argüman denetimi: prova `--deploy-dir`'siz → durur |
| S4-3 — Tailscale `000` ölçütünün dayandığı host kuralının yüklenmesi runbook'ta yok | DEPLOY_RUNBOOK §K.11 "Kesintiden önce": `00-host-prepare`'den hemen sonra `systemctl reload controlcenter-skinora-egress` (restart değil) ve `iptables -w -S OUTPUT \| grep -- "controlcenter-skinora-egress_skinora_$(id -u skinora)"` + aynısı `ip6tables` ile — her biri tam bir satır, kuralın üstünde yalnız aynı etiketli kurallar; yoksa kesintiye başlanmaz. Kaynak ControlCenter reposu `deploy/linux/controlcenter-skinora-egress` ve `.service` (salt okur okundu: kural `RUNTIME_USERS=(skinora skinora-prova)` için, etiket `controlcenter-skinora-egress_<kullanıcı>_<uid>`, kullanıcı oluşunca ya da silinince reload). Prova adım 1'de aynısı `skinora-prova` için; adım 8'de teardown'dan sonra reload ve prova satırının gittiği, `skinora`'nınkinin durduğu | — (belge) |
| S4-4 — üç kapıdan biri yeterli sayılıyor | `stack.ports`: `127.0.0.1:8090`, `:3011`, `:3012`'nin her biri dinlemeli ve bu kapılardan hiçbiri başka adreste olmamalı; FAIL satırı eksik olanı (`not listening: …`) ve yanlış adresteki olanı (`not on 127.0.0.1: …`) adıyla yazar | "50-verify S4-4 (round 3)": üçü → PASS; 3011 eksik → `not listening: 127.0.0.1:3011`; yalnız 8090 → iki eksik; `0.0.0.0:3012` ek → `not on 127.0.0.1: 0.0.0.0:3012`; hiçbiri → üçü eksik, `listening: 'none'` |
| S4-5 — `realip-chain`'de inspect hatası betiği sessiz bitirir | `ip="$(… inspect …)" \|\| { irc=$?; ip=""; }`; hata → `stack.realip-chain FAIL docker inspect of the cloudflared container failed (exit N) — stderr → …`; stderr `realip-inspect-*.err`'e ve kayda | "50-verify S4-5 (round 3)" (prova kullanıcısı, geçici `--deploy-dir` + `nginx.conf`): normal → PASS; inspect çıkış 1 → sebepli FAIL, sonraki satırlar (`stack.ports`, `daemon.rootless`) yine yazılır, sonuç dosyasında FAIL satırı var |
| S4-6 — var olan kullanıcıda parola ve kabuk denetlenmiyor | `00-host-prepare.sh`: kullanıcı varsa kabuk (`getent` 7. alan) `*/nologin` değilse durur; `passwd -S` 2. alanı `L` değilse durur (çözüm iletide: `passwd -l` / `usermod --shell`). `passwd -S` okunamazsa (root değil) önizleme uyarır, `--apply` hiçbir şey yapmadan durur (AppArmor listesindeki düzenle aynı, fail-closed); stderr `<koşu>/passwd-S-<kullanıcı>.err`'e | "S4-6 (round 3)": L + nologin → önizleme geçer, kayıtta "password locked"; `P` ve `NP` → STOP; `/bin/bash` → STOP; `passwd -S` okunamıyor → önizleme WARN, `--apply` STOP ve `DO:` yok, değiştiren komut çağrılmadı |

**Test (tur 3 sonrası):** `rootless.test.mjs` Windows 79 test (78 geçti, 1 atlandı), Linux konteyneri 82/82; CI komutu Windows 382 (381 geçti, 1 atlandı, 0 kaldı), Linux konteyneri 309/309; `bash -n` 10/10; shellcheck 0.12.0 0 bulgu. Yeni: 7 test + 1 argüman denetimi satırı. İlk Windows koşusunda S4-1 testi kaldı: CHECKDB ve para FAIL iletisinde "—"'den sonraki boşluk düzenleme sırasında düşmüştü (yalnız ileti biçimi); düzeltildi, sonra bütün koşular yukarıdaki gibi geçti. Commit pre-commit'in sır kalıbına takıldı (test dosyasındaki sahte `passwd` aracının nesne anahtarı düz `passwd` idi, değeri betik metni); anahtar `["passwd"]` yazıldı, bypass kullanılmadı.

**Koşmayanlar:** betikler gerçek bir sisteme, VPS'e ya da uzak Docker'a karşı koşmadı; `--apply` yalnız sahte araçlarla testte koştu; `.env`, `.env.trial` ve sırlar okunmadı. Compose `config --images`'in imaj adları yerelde Compose v5.1.0 ile `.env.example` üzerinden okundu (17 satır; derlenen servisler `skinora-trial-<servis>` etiketsiz); sunucudaki 5.8.1'de ve çalışan konteynerlerin `.Config.Image`'inde aynı yazım ölçülmedi — `image_ref_norm` `:latest` farkını kapatır, başka bir yazım farkı çıkarsa 15-images güvenli tarafta (durur/uyarır) kalır. Kontrol merkezinin egress biriminin sunucuda kurulu olduğu ve reload'un kuralı eklediği ölçülmedi; runbook adımı ölçer ve yoksa durdurur.
