# T172p — Rootless kullanıcılarının uid'i root Docker konteynerleriyle çakışmaz; prova silme yalnız prova kullanıcısının süreçlerini durdurur (⚠ PARA ⚠ GÜVENLİK)

**Faz:** F9 | **Durum:** ⏳ Yapım bitti — doğrulama bekliyor; (6) sunucu koşusu yöneticide | **Tarih:** 2026-12-16

## Sorun

2026-12-16 kuru provasında (`70-prova.sh teardown --apply`, `systemd-run --wait` altında):
- `00-host-prepare.sh` `useradd`'a uid vermiyordu; `skinora-prova` sıradaki boş uid'i (1001) aldı.
- Root Docker'daki frontend konteynerinin süreci (`Config.User=nextjs`) host'ta da uid 1001'di — root Docker'da konteyner uid'i host uid'idir.
- Teardown'un `pgrep -u 1001` bekleme döngüsü ve `pkill -KILL -u 1001`'i canlı frontend'i öldürdü (die exit=137, `unless-stopped` ile ≈ 8 sn sonra sağlıklı); kalıntı denetimi yeniden başlayan süreci bulup çıkış 1 verdi.
- Kayıt dosyasında ve birim kaydında STOP satırı yoktu.

Kaynak: yöneticinin deneme sonuç kaydı ve kanıt dosyaları (yerel, özel repo; sunucu ayrıntısı bu repoya yazılmaz). Olgular oradan okundu: "A6 — K17" bölümü, kalıntı ölçümü (`ps -u 1001`: 1 süreç, `next-server`), konteyner süreçlerinin host uid'leri tablosu (frontend `ana=1001`; öteki uid'ler 0, 100, 101, 472, 999, 10001, 65532, 65534).

## Yapılan İşler

- **Uid/gid seçimi (`00-host-prepare.sh` + `lib.sh` `id_set_measure`, `id_choose`, `id_users`):** yeni kullanıcı `groupadd --gid N` + `useradd --uid N --gid N` ile açılır. N ölçülen kümede olmayan, **42000 ve üstündeki en küçük** değerdir (uid = gid). Küme:
  - host'taki her sürecin gerçek/etkin/saklı/dosya sistemi uid ve gid'i (`ps -e -ww -o pid=,ruid=,euid=,suid=,fuid=,rgid=,egid=,sgid=,fgid=,cgroup=`; root Docker konteynerlerinin süreçleri dahil);
  - root Docker'daki her konteynerin (durmuşlar dahil, `docker ps -aq`) `Config.User`'ı. Sayısal kısımlar doğrudan girer. Ad içeren `Config.User` aynı imajdan (`.Image`) aynı `Config.User` ile **çalışan** bir konteynerin ana sürecinden (`.State.Pid` → `ps -o euid=,egid= -p`) çözülür. Çözülemezse ölçüm eksik sayılır. Hiçbir konteyner başlatılmaz ya da oluşturulmaz;
  - her `passwd` ve `group` girdisi (`getent passwd`, `getent group`);
  - bütün subuid/subgid aralıkları.

  Önizleme seçilen değeri, kaynak sayılarını, her konteynerin `Config.User`'ını ve aralıkları kayda yazar. Ham küme `<run>/ids-in-use-<kullanıcı>.txt` ("id kaynak") ve `<run>/subid-ranges-<kullanıcı>.txt` dosyalarındadır. `--apply` `useradd`'dan hemen önce yeniden ölçer; değer arada kullanılmaya başladıysa durur. Ölçülemeyen bir kaynak varsa (Docker okunamıyor, bir `inspect` ya da `ps`/`getent` başarısız, ad çözülemiyor) önizleme uyarır, `--apply` hiçbir şey değiştirmeden durur. Kullanıcı hiç yokken aynı adlı grup varsa iki kipte de durur.
- **Var olan kullanıcı:** uid/gid'i aynı kümeyle karşılaştırılır. Kendi `passwd` girdisi, aynı adlı grubu ve kendi `user-<uid>.slice`'ındaki süreçleri kümeye girmez. Çakışma varsa betik hiçbir şey değiştirmeden "uid collision" iletisiyle durur. İleti çakışan kaynakları ve çıkış yolunu yazar (runbook §K.11 "uid çakışması").
- **Prova silme (`70-prova.sh teardown`):**
  - Yıkıcı adımlardan önce, önizlemede de koşan bir **ön denetim** vardır. Prova kullanıcısının uid/gid'iyle ya da subuid/subgid aralığındaki bir id ile çalışan ve `user-<uid>.slice` dışında olan bir süreç bulunursa teardown "uid collision" iletisiyle durur. Süreç listesi (pid, id'ler, cgroup) iletide yer alır. Süreçler okunamazsa da durur.
  - Süreçler **birimlerle** durdurulur: `systemctl stop user@<uid>.service user-<uid>.slice`. İki birim de `inactive`/`failed` değilse `userdel` koşmadan durur.
  - `pgrep -u` bekleme döngüsü ve `pkill -KILL -u` kaldırıldı.
  - Kalıntı denetimi korundu. Kullanıcı, id'ler, ev klasörü, süreçler (artık uid/gid ve iki aralıkla, dilimden bağımsız) ve dosyalar denetlenir.
  - Testler için iki yol ortamdan verilebilir: `MemoryMax` ekinin klasörü (`ROOTLESS_SYSTEMD_CONTROL_DIR`) ve kalıntı aranan klasörler (`ROOTLESS_RESIDUE_DIRS`). Varsayılanlar eskisiyle aynıdır.
- **STOP satırı (`lib.sh`):**
  - `start_log` başlatanın stdout/stderr'ini saklar ve `tee`'nin pid'ini tutar. Ardından bir EXIT trap'i (`log_finish`) ve bir ERR trap'i kurar.
  - `die` STOP satırını `tee`'ye bırakmaz, **kendisi** kayıt dosyasına ve başlatanın çıktısına yazar. Ana kabukta önce `tee`'nin elindeki satırların yazılmasını en çok 10 sn bekler; sıra korunur. Alt kabukta (`$(…)`, `< <(…)`) beklemeden doğrudan yazar.
  - Her çıkışta ana kabuk `tee` bitene kadar en çok 10 sn bekler. `set -e` ile iletisiz bir çıkışta `STOP: exit status N without a STOP message … last failed command: <komut> (line L)` satırı yazılır.
- **Testler** (`scripts/rootless/rootless.test.mjs`, 19 yeni test): aşağıda. Sahte araçlar (fake) şunları da taklit eder: süreç listesi (`ps_ids.txt`), `ps -p`, `getent` veritabanı dökümü, `groupadd`, `useradd`'ın açtığı girdi, `userdel`'in sildiği girdi ve aralıklar, `systemctl stop`'un yalnız o dilimin süreçlerini bitirmesi, `systemctl show`, `pkill`/`killall` kaydı, sahte `docker inspect`'in `Config.User` çıktısı.
- **Belgeler:**
  - DEPLOY_RUNBOOK §K.11: "Durma iletisi (STOP satırı)" paragrafı, `00-host-prepare.sh` satırı, "uid seçimi" ve "uid çakışması — çıkış yolu" kararları, kuru prova adım 8.
  - DEPLOY_RUNBOOK §K.10: rootless notuna `skinora`'nın uid'inin sabit olmadığı ve her yerde `id -u skinora` ile okunduğu yazıldı.
  - 05 §8.3 (v3.51), plan `11_F9.md` v1.45 (T172p bloğu, T172o'nun arkasına, CRLF korundu), DOC_CHANGELOG, tracker.

## Seçim kuralı ve taban (kriter 1)

- **Kural:** ölçülen kümede olmayan ve hiçbir subuid/subgid aralığına düşmeyen, `42000 ≤ N ≤ 59999` aralığındaki en küçük N; uid = gid. Boş değer yoksa betik durur.
- **Taban 42000:**
  - Ubuntu'nun olağan kullanıcı aralığının içinde: `login.defs` `UID_MIN 1000`, `UID_MAX 60000` (Ubuntu 24.04 kabında ölçüldü). Bu aralığın üstünde systemd'nin ayrılmış aralıkları ve `nobody` 65534 vardır.
  - Konteyner imajlarının kullanıcılarını koyduğu yerlerden uzak: 0–1099 (`useradd`'ın kendi bandı; node/nextjs 1000/1001, alpine/nginx 100/101, grafana 472, redis 999), 10000–10099 (mssql/loki 10001), 50000 (airflow), 65532/65534 (distroless, nobody). Deneme yayınında ölçülen süreç uid'leri bu kümelerin içinde.
  - "Sonradan çekilen bir imajın 42000 getirmesi olası değil" bir tahmindir. Güvence tahmine değil, her koşudaki ölçüme dayanır.
- **uid = gid:** tek değer, tek küme. Kümede uid ve gid kaynakları ayrılmaz; bir id herhangi bir yerde uid ya da gid olarak geçiyorsa seçilmez.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Uid/gid seçimi: açık `--uid`/`--gid`; küme (süreç uid/gid'leri, root Docker `Config.User` — durmuşlar dahil, ad → aynı imajdan çalışan konteynerin süreci, çözülemezse `--apply` durur; passwd/group; subuid/subgid); kural ve taban gerekçeli; önizleme değer + küme; var olan kullanıcı çakışırsa durur + çıkış yolu; ölçülemezse `--apply` durur | ✓ | `00-host-prepare.sh` (başlık, `measure_ids`, `step_user`), `lib.sh` (`id_set_measure`, `id_choose`, `id_users`); testler "00-host-prepare.sh — uid/gid of the user (T172p)" (9 test); runbook §K.11 "uid seçimi"; bu rapor "Seçim kuralı ve taban" |
| 2 | Prova silme birimlerle (`user@<uid>.service`, `user-<uid>.slice`); `scripts/rootless/` altında uid/ad ile sinyal gönderen komut yok; yıkıcı adımlardan önce ön denetim (slice dışında prova uid'i/aralığı → "uid çakışması", hiçbir şey değişmez); kalıntı denetimi korunur | ✓ | `70-prova.sh` teardown; testler "70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)" (5 test) ve "T172p — no uid-wide signal in scripts/rootless" (2 test, tarama + taramanın kendi denetimi); runbook §K.11 adım 8 |
| 3 | STOP satırı kayıtta ve başlatanın çıktısında; ana süreç biter bitmez grup öldürülse de kaybolmaz | ✓ (yerel benzetim) | `lib.sh` `die`/`stop_line`/`log_drain`/`log_finish`; testler "T172p (3) — the STOP line is not lost" (3 test; ikisi Linux'a özgü); yeniden üretim ve sonrası: `evidence/T172p_local-measurements_2026-12-16.md` §1. Gerçek `systemd-run` altında ölçüm kriter 6 koşusunda |
| 4 | Testler + bozma tablosu | ✓ | aşağıda "Test Sonuçları" ve "Bozma tablosu" |
| 5 | Belgeler: §K.11, §K.10 uid'e dayanan yer, 05, DOC_CHANGELOG, tracker | ✓ | `Docs/DEPLOY_RUNBOOK.md` §K.10 notu, §K.11; `Docs/05_TECHNICAL_ARCHITECTURE.md` §8.3 v3.51; `Docs/DOC_CHANGELOG.md` (05, 11, DEPLOY_RUNBOOK); `Docs/IMPLEMENTATION_STATUS.md` |
| 6 | Sunucuda koşu bu task'ta yok (VPS'e dokunulmaz) | ✓ (yöneticide) | Bu yapımda VPS'e bağlanılmadı; bütün ölçümler yerel (Docker kapları, Git Bash). Sunucu koşusu T172o (5)(9) ile birlikte yöneticide |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Betik testleri — Linux | ✓ 101/101 | `docker run --user 1000:1000 node:24-bookworm node --test scripts/rootless/rootless.test.mjs` (Debian bookworm, bash 5.2, root olmayan kullanıcı; Linux'a özgü testler dahil) |
| Betik testleri — Windows (Git Bash) | ✓ 95/95 (98 testten 3'ü atlandı) | `node --test scripts/rootless/rootless.test.mjs`; Linux dosya kipi ve POSIX süreç grubu isteyen testler atlanır (CI 3c koşar) |
| T172o testleri | ✓ 82/82 | Var olan bütün testler değişmeden geçiyor; yalnız sahte araçlar genişledi |
| `bash -n` | ✓ | `scripts/rootless/*.sh` |
| shellcheck | ✓ temiz | `koalaman/shellcheck:stable` 0.12.0: `shellcheck -x scripts/rootless/*.sh`; `test-fakes/docker` (CR'ları atılarak, Windows checkout'u) |

Yeni testler (19):
- **Tarama (2):** uid ya da kullanıcı adıyla süreç seçip sinyal gönderen komut yok: `pkill`, `killall`, `skill`, `snice`, `kill $(pgrep …)`, `` kill `pgrep …` ``, `pgrep … | xargs kill`, `loginctl kill-user|terminate-user`, `kill … -1`, `fuser -k`. Yorum satırları sayılmaz. Taramanın kendisi bilinen kötü ve iyi örneklerle sınanır (`kill -0 <pid>` ve `systemctl stop` serbest).
- **00 uid seçimi (9):**
  - Aday uid'le (ve gid'le) çalışan süreç varsa sonraki boş değer seçilir; önizleme değeri ve kümeyi yazar.
  - Adayı yalnız durmuş bir root Docker konteynerinin `Config.User`'ı tutuyorsa seçilmez. Ad, aynı imajdan çalışan konteynerin sürecinden çözülür.
  - Çözülemeyen ad: önizleme uyarır, `--apply` durur.
  - Ölçüm başarısız (4 ayrı test: Docker okunamıyor, `inspect` başarısız, `ps` başarısız, `getent` başarısız): önizleme uyarır, `--apply` durur.
  - Var olan kullanıcı çakışıyorsa (dilim dışı süreç; yalnız durmuş konteynerin `Config.User`'ı) durur ve değiştiren komut çağrılmaz. Kendi dilimindeki süreçler sayılmaz.
  - `--apply` iki kez ölçer, `groupadd --gid` ve `useradd --uid --gid` ile açar.
- **Teardown (5):**
  - Slice dışında aynı uid'li süreç (ve aralıktaki bir id) varsa durur. `userdel`, `loginctl`, `systemctl stop`, `daemon-reload`, `pkill`/`killall`, `setuptool`, `docker compose` çağrılmaz.
  - Birimlerle durdurur. Başka uid'li canlı süreç kalır, kalıntı denetimi geçer.
  - Birim `inactive` değilse `userdel` yok.
  - Ön denetimden sonra beliren süreci kalıntı denetimi yakalar.
  - Süreçler okunamıyorsa durur.
- **STOP satırı (3):**
  - `set -e` ile iletisiz çıkışa STOP satırı yazılır; alt kabuktaki `die` satırı bir kez yazar.
  - Linux: ana süreç biter bitmez süreç grubu SIGKILL'le öldürülse de STOP satırı kayıtta ve çıktıda, normal bitişte son satır ("done") da yerinde. `tee` 1 sn geç okur.
  - Linux: `tee` 30 sn takılı kalsa da STOP satırı kayıtta ve çıktıda; 10 sn sonra uyarı yazılır.

## Bozma tablosu

Her yeni durma ve seçim kuralı `scripts/rootless`'ın bir kopyasında bozuldu, bütün dosya koştu (Linux kabı). Betik ve çıktının tamamı: `evidence/T172p_local-measurements_2026-12-16.md` §3.

| # | Betik | Bozulan kural | Kırmızı test | Kırmızı testler |
|---|---|---|---|---|
| B1 | `00` | Seçim host süreçlerini saymaz | 3 | a process with the candidate uid (or gid) → the next free value; the preview writes the value and the measured set; an existing user whose uid is used outside its own slice stops before any change; its own slice does not count; --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid) |
| B2 | `00` | Sayısal `Config.User` kümeye girmez | 2 | a process with the candidate uid (or gid) → the next free value; the preview writes the value and the measured set; a root Docker container's Config.User alone holds the candidate (stopped, no process) → not chosen; a name comes from a running container of the same image |
| B3 | `00` | Çözülemeyen ad ölçüm eksiği sayılmaz | 1 | bozma: a name in Config.User that cannot be resolved → preview warns, --apply stops before any change |
| B4 | `00` | Root Docker okunamaması ölçüm eksiği sayılmaz | 1 | bozma: measurement fails (root Docker unreadable) → preview warns, --apply stops |
| B5 | `00` | Ölçüm eksiği `--apply`'ı durdurmaz | 5 | bozma: a name in Config.User that cannot be resolved → preview warns, --apply stops before any change; bozma: measurement fails (root Docker unreadable) → preview warns, --apply stops; bozma: measurement fails (a container's inspect fails) → preview warns, --apply stops; bozma: measurement fails (ps fails) → preview warns, --apply stops; bozma: measurement fails (getent fails) → preview warns, --apply stops |
| B6 | `00` | Var olan kullanıcının çakışması durdurmaz | 1 | an existing user whose uid is used outside its own slice stops before any change; its own slice does not count |
| B7 | `00` | `useradd` açık uid/gid'siz (eski davranış) | 1 | --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid) |
| B8 | `00` | `useradd`'dan hemen önce yeniden ölçüm yok | 1 | --apply measures again, then creates the user with the explicit uid and gid (never useradd's next free uid) |
| B9 | `70` | Teardown ön denetimi yok | 1 | bozma: a process with the rehearsal's uid outside its slice → stops before anything (preview and --apply) |
| B10 | `70` | Teardown yine uid'e göre öldürür (`pkill -KILL -u`) | 3 | no script selects processes by uid or user name and signals them; teardown stops the rehearsal by user@<uid>.service and user-<uid>.slice; a live process of another uid stays; the residue check passes; bozma: a process of the rehearsal's ids appears after the pre-check → the residue check stops (kept from T172o) |
| B11 | `70` | Ön denetim provanın kendi dilimini de sayar | 3 | bozma: a process with the rehearsal's uid outside its slice → stops before anything (preview and --apply); teardown stops the rehearsal by user@<uid>.service and user-<uid>.slice; a live process of another uid stays; the residue check passes; bozma: a process of the rehearsal's ids appears after the pre-check → the residue check stops (kept from T172o) |
| B12 | `70` | Birimler etkinken `userdel` durmaz | 1 | bozma: the slice still active after systemctl stop → stops, userdel not run |
| B13 | `lib` | `die` STOP satırını yalnız `tee`'ye bırakır | 1 | a log writer stuck longer than 10 s: the STOP line is still in the log file and the starter's output |
| B14 | `lib` | Çıkışta `tee` beklenmez (EXIT trap yok) | 2 | an exit under set -e without die gets a STOP line; a die in a subshell writes it once; STOP line in the log file and in the starter's output although the process group is killed as soon as the main process ends |
| B15 | `lib` | `set -e` ile iletisiz çıkışa STOP satırı yazılmaz | 1 | an exit under set -e without die gets a STOP line; a die in a subshell writes it once |

Bozulmamış kopya: 101/101 geçti. 15 bozmanın hepsi en az bir testi kırmızıya çevirdi; uygulanamayan bozma yok. Tam koşudan sonra bir testin adı değişti (virgül eklendi; deponun sır kalıbı denetimi 12 küçük harfli kelimeyi durdurdu); o adı içeren B1, B7, B8 yeni adla yeniden koşuldu, sonuç aynı (evidence §3).

## Dış Varsayımlar (Adım 4)

| Varsayım | Sonuç | Kanıt |
|---|---|---|
| Tanımda "ölçülmedi": `skinora` kullanıcısı da (K18) 1001 alırdı | **Doğrulandı** (aynı sürüm kullanıcı araçlarıyla, kapta; sunucuda değil) | `ubuntu:24.04` kabı (24.04.5): `ubuntu` 1000 varken `useradd … skinora-prova` → 1001; `userdel -r`; `useradd … skinora` → 1001. Sunucudaki başlangıç durumu ("1000'den büyük kullanıcı yok") yöneticinin kaydından. Evidence §2 |
| Tanımda "ölçülmedi": STOP satırını `tee` ana süreçten sonra yazıyor; birimin cgroup'u öldürülünce satır kayboluyor | **Doğrulandı (yerel benzetimle)**; sunucuda `systemd-run` altında değil | Değişmemiş kodda ana süreç bitince süreç grubu SIGKILL'le öldürüldü. `tee` 1 sn gecikmeli: 5/5 koşuda STOP satırı hem dosyada hem çıktıda **yok**; dosya tamamen boş. Gerçek `tee`, yük yokken 0/50; 4 meşgul çekirdek döngüsüyle `--cpus 1` altında **1/40** koşuda kayıp. Düzeltmeden sonra aynı koşular 0/5 ve 0/50. Evidence §1. Kayıp yarıştır, her koşuda olmaz; sunucudaki kaybın bu yarıştan geldiği yerelde kanıtlanamaz. Düzeltme hem bu yarışı hem takılı `tee`'yi kapatır |
| `ps` (procps-ng 4.0.4, Ubuntu 24.04) `cgroup` sütunu cgroup v2'de `0::/<yol>`, kök cgroup'ta `-` yazar; `ruid/euid/suid/fuid/rgid/egid/sgid/fgid` sütunları var | Doğrulandı | `ubuntu:24.04` kabında `ps --version` → procps-ng 4.0.4; `--cgroupns host` ile `0::/docker/<id>`, özel cgroupns'de `-`. Evidence §2 |
| `groupadd --gid` + `useradd --uid --gid` Ubuntu 24.04'te çalışır; `useradd` subuid/subgid aralığını yine kendisi ayırır; `userdel -r` aynı adlı grubu siler; `passwd -S` `L` | Doğrulandı | `ubuntu:24.04` kabı: `uid=42000 gid=42000`, `/etc/subuid`'e `skinora-prova:165536:65536`, `userdel -r` sonrası grup yok. Evidence §2 |
| Rootless kullanıcının bütün süreçleri (systemd yöneticisi, rootless `dockerd`, konteynerler) `user-<uid>.slice` altında | Belgeye dayanır, bu task'ta ölçülmedi (tahmin) | systemd: `user@<uid>.service` `user-<uid>.slice`'ın içindedir; rootless Docker kullanıcı yöneticisinin birimi olarak çalışır. Yanlışsa ön denetim **durur** (dilim dışı say) — güvenli yön. Kriter 6 koşusunda ön denetim kaydı bunu ölçer |
| `systemctl stop user@<uid>.service user-<uid>.slice` dilimin bütün süreçlerini bitirir ve dönüşte bekler | Belgeye dayanır (systemd.kill, KillMode=control-group), ölçülmedi | Bitirmezse `ActiveState` denetimi `userdel`'den önce durdurur; kalıntı denetimi ayrıca yakalar |
| Gerçek uç | yok | Dış uca istek atan kod değişmedi |

## Gerçek Uç
- Gerçek uç: yok — dış istek atan kod değişmedi.

## Altyapı Değişiklikleri
- Migration: Yok
- Config/env değişikliği: Yok. Betiklere iki test ortam değişkeni eklendi: `ROOTLESS_SYSTEMD_CONTROL_DIR`, `ROOTLESS_RESIDUE_DIRS`. Varsayılanları eski sabit değerlerdir.
- Docker değişikliği: Yok

## Commit & PR
- Branch: `task/T172p-rootless-uid`
- Commit: `5ed6df1e` (kod, testler, belgeler, kanıt) + rapor/tracker commit'i
- PR: #414
- CI: yöneticide (yönetici düzeni istisnası)

## Known Limitations / Follow-up
- **Seçimden sonra gelen uid:** seçimden sonra oluşturulan bir root Docker konteyneri aynı uid'i getirebilir. Ölçüm bunu önleyemez. Provada teardown'un ön denetimi yakalar; gerçek taşımadan sonra root Docker kapalı ve maskelidir.
- **Taşımadan sonra yeniden koşu:** root Docker maskeli olduğu için var olan `skinora` ile `00-host-prepare.sh --apply` yeniden koşulursa root Docker okunamaz ve betik durur (önizleme uyarır). Taşımadan sonra bu betiğe gerek yoktur (runbook'ta yazılı). İleride gerekirse `Config.User` `/var/lib/docker/containers/*/config.v2.json`'dan okunabilir — bu task'ın tanımındaki yöntem değildir. (öneriyle kaydedildi — ⚠)
- **Durmuş konteynerde ad:** ad içeren `Config.User`'ı olan durmuş bir konteynerin imajından çalışan konteyner yoksa `--apply` durur (tanım gereği). Sunucuda böyle bir konteyner varsa (ör. eski tek seferlik bir iş) yönetici ya onu sahip onayıyla siler ya da durumu sahibe sorar. Konteyner başlatılarak ad çözülmez.
- **Yeni kullanıcının subuid aralığı:** aralığı `useradd` ayırır (`SUB_UID_MIN` 100000 ve sonrası). Bu aralığın ölçülen kümedeki bir id'yi içerip içermediği `00`'da denetlenmiyor. Ölçülen konteyner uid'lerinin en büyüğü 65534 olduğu için bugün çakışma yoktur. Provada teardown'un ön denetimi aralığı da kapsar. (öneriyle kaydedildi — ⚠: yeni durma kuralı eklenmedi, kapsam tanımdaki küme)
- **Silinen kullanıcının uid'inin yeniden kullanılması:** prova silinip `skinora` sonra açılırsa aynı değeri (42000) alabilir. Prova teardown'unun kalıntı denetimi `/home`, `/tmp`, `/var/tmp`'de prova uid'li dosya kalmadığını ölçer; başka yerlerde kalan dosya `skinora`'ya geçmiş olur. Bu, Linux'ta uid yeniden kullanımının genel sınırıdır. Prova verisi canlı veri değildir.
- **(6) sunucu koşusu:** prova ve `skinora` kullanıcılarının uid'i, ön denetim kaydı ve STOP satırının `systemd-run` altında birim kaydında görünmesi kontrol merkezi Faz 2'nin yeni deneme planında ölçülür (yönetici).

## Notlar
- **Working tree:** ana çalışma alanında yabancı, izlenmeyen `sh.exe.stackdump` vardı (bu task'ın değil, dokunulmadı). İş ayrı worktree'de yapıldı (`C:\projects\Escrow-T172p`, `origin/main` `98ef6102`'den); worktree temizdi.
- **Main CI (Adım 0):** son tamamlanan run'lar 49718214215 success, 49718214202 success, 49606287541 success (2026-12-16 / 2026-12-15).
- **Bağımlılık:** T172o main'de (`98ef6102`, PR #413).
- **Kapsam (Adım 5):** yönetici tanımında; sahibe sorulmadı (yönetici düzeni).
- **Öneriyle verilen kararlar (⚠):**
  1. Taban 42000, üst sınır 59999, uid = gid (gerekçe yukarıda).
  2. Küme uid ve gid kaynaklarını ayırmaz; süreçlerin dört uid'i ve dört gid'i de girer. Bu, tanımdakinden geniş ve güvenli yöndedir.
  3. Ad içeren `Config.User` için eşleşme aynı imaj kimliği (`.Image`) **ve** aynı `Config.User` metniyle aranır. Aynı imajda başka bir kullanıcıyla çalışan konteyner adı çözmez.
  4. Var olan kullanıcının kendi dilimi, kendi `passwd` girdisi ve aynı adlı grubu kümeye girmez. Kendi dilimi dışında kendi uid'iyle çalışan bir süreç de (ör. bir `runuser` oturumu) çakışma sayılır ve durdurur.
  5. Teardown ön denetimi önizlemede de koşar. Gid'i ve subgid aralığını da kapsar.
  6. Teardown'da birimler durdurulduktan sonra `ActiveState` `inactive`/`failed` değilse `userdel` koşmaz (yeni durma kuralı).
  7. `set -e` ile iletisiz çıkışa da STOP satırı yazılır (yeni). `tee` beklemesi en çok 10 sn.
  8. Kalıntı denetimi uid'e ek olarak gid'i ve iki aralığı da kapsar.
  9. Yeni kullanıcının subuid aralığı kümeyle karşılaştırılmadı (Known Limitations).
- **Kimlik bilgisi / sunucu ayrıntısı:** repoya sunucu adı, IP, Tailscale adı ya da kontrol merkezinin iç ayrıntısı yazılmadı. Olay olguları zaten plandaki T172p bloğunda.
