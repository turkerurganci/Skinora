# T172p — Rootless kullanıcılarının uid'i root Docker konteynerleriyle çakışmaz; prova silme yalnız prova kullanıcısının süreçlerini durdurur (⚠ PARA ⚠ GÜVENLİK)

**Faz:** F9 | **Durum:** ◐ Doğrulama tur 1 ✓ PASS (4 × S4, bu dalda kapatıldı) — kod birleşmeye hazır; (6) sunucu koşusu yöneticide | **Tarih:** 2026-12-16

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
  - `start_log` başlatanın stdout/stderr'ini ve `tee`'ye giden akışı saklar, `tee`'nin pid'ini tutar. Ardından `set -E` (errtrace) açar, bir EXIT trap'i (`log_finish`) ve bir ERR trap'i kurar.
  - Ana kabukta `die` STOP satırını `tee`'ye bırakmaz, **kendisi** kayıt dosyasına ve başlatanın çıktısına yazar. Önce `tee`'nin elindeki satırların yazılmasını en çok 10 sn bekler; sıra korunur.
  - Alt kabukta (`$(…)`, `< <(…)`) `tee` beklenemez (akışı ana kabuk da tutuyor). `die` satırı `tee`'ye giden akışa, önceki satırların arkasına yazar; ayrıca bir bekleme dosyasına (`logs/.<kayıt>.stop-pending`). Ana kabuk çıkarken `tee`'yi bekler, kayıt dosyasında olmayan bekleyen satırı kendisi yazar ve bekleme dosyasını siler. Sıra korunur; yalnız `tee` 10 sn'den uzun takılırsa satır sona eklenir (doğrulama tur 1 S4-2).
  - Her çıkışta ana kabuk `tee` bitene kadar en çok 10 sn bekler. `set -e` ile iletisiz bir çıkışta `STOP: exit status N without a STOP message … last failed command: <komut> (line L of <dosya>, in <fonksiyon>)` satırı yazılır. `set -E` olmadan ERR trap'i fonksiyonlara geçmiyordu ve ad çoğunlukla `unknown` kalıyordu (doğrulama tur 1 S4-3).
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
| 1 | Uid/gid seçimi: açık `--uid`/`--gid`; küme (süreç uid/gid'leri, root Docker `Config.User` — durmuşlar dahil, ad → aynı imajdan çalışan konteynerin süreci, çözülemezse `--apply` durur; passwd/group; subuid/subgid); kural ve taban gerekçeli; önizleme değer + küme; var olan kullanıcı çakışırsa durur + çıkış yolu; ölçülemezse `--apply` durur | ✓ | `00-host-prepare.sh` (başlık, `measure_ids`, `step_user`), `lib.sh` (`id_set_measure`, `id_choose`, `id_users`); testler "00-host-prepare.sh — uid/gid of the user (T172p)" (11 test); runbook §K.11 "uid seçimi"; bu rapor "Seçim kuralı ve taban" |
| 2 | Prova silme birimlerle (`user@<uid>.service`, `user-<uid>.slice`); `scripts/rootless/` altında uid/ad ile sinyal gönderen komut yok; yıkıcı adımlardan önce ön denetim (slice dışında prova uid'i/aralığı → "uid çakışması", hiçbir şey değişmez); kalıntı denetimi korunur | ✓ | `70-prova.sh` teardown; testler "70-prova.sh teardown — by the rehearsal's units, after a uid pre-check (T172p)" (6 test) ve "T172p — no uid-wide signal in scripts/rootless" (2 test, tarama + taramanın kendi denetimi); runbook §K.11 adım 8 |
| 3 | STOP satırı kayıtta ve başlatanın çıktısında; ana süreç biter bitmez grup öldürülse de kaybolmaz | ✓ (yerel benzetim) | `lib.sh` `die`/`stop_line`/`log_drain`/`log_finish`; testler "T172p (3) — the STOP line is not lost" (7 test; üçü Linux'a özgü; alt kabuktaki durmada sıra ve bekleme dosyası, `set -E` ile komut adı — doğrulama tur 1 S4-2, S4-3); yeniden üretim ve sonrası: `evidence/T172p_local-measurements_2026-12-16.md` §1. Gerçek `systemd-run` altında ölçüm kriter 6 koşusunda |
| 4 | Testler + bozma tablosu | ✓ | aşağıda "Test Sonuçları" ve "Bozma tablosu" (21 bozma, hepsi kırmızı; doğrulama tur 1 S4-1 ile eksik üç kuralın testi eklendi, kapsam bölümün sonunda) |
| 5 | Belgeler: §K.11, §K.10 uid'e dayanan yer, 05, DOC_CHANGELOG, tracker | ✓ | `Docs/DEPLOY_RUNBOOK.md` §K.10 notu, §K.11; `Docs/05_TECHNICAL_ARCHITECTURE.md` §8.3 v3.51; `Docs/DOC_CHANGELOG.md` (05, 11, DEPLOY_RUNBOOK); `Docs/IMPLEMENTATION_STATUS.md` |
| 6 | Sunucuda koşu bu task'ta yok (VPS'e dokunulmaz) | ✓ (yöneticide) | Bu yapımda VPS'e bağlanılmadı; bütün ölçümler yerel (Docker kapları, Git Bash). Sunucu koşusu T172o (5)(9) ile birlikte yöneticide |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Betik testleri — Linux | ✓ 108/108 (tur 1 düzeltmesinden sonra; önce 101/101) | `docker run --user 1000:1000 node:24-bookworm node --test scripts/rootless/rootless.test.mjs` (Debian bookworm, bash 5.2, root olmayan kullanıcı; Linux'a özgü testler dahil) |
| Betik testleri — Windows (Git Bash) | ✓ 101/101 (105 testten 4'ü atlandı; önce 95/95, 3 atlandı) | `node --test scripts/rootless/rootless.test.mjs`; Linux dosya kipi ve POSIX süreç grubu isteyen testler atlanır (CI 3c koşar) |
| T172o testleri | ✓ 82/82 | Var olan bütün testler değişmeden geçiyor; yalnız sahte araçlar genişledi |
| `bash -n` | ✓ | her dosya ayrı: `for f in scripts/rootless/*.sh; do bash -n "$f"; done` (9 dosya) |
| shellcheck | ✓ temiz | `koalaman/shellcheck:stable` 0.12.0: `shellcheck -x scripts/rootless/*.sh` (tur 1 düzeltmesinden sonra yeniden koşuldu); `test-fakes/docker` (CR'ları atılarak, Windows checkout'u; değişmedi) |

Yeni testler (26; 19'u yapımda, 7'si doğrulama tur 1 S4-1/S4-2/S4-3 için):
- **Tarama (2):** uid ya da kullanıcı adıyla süreç seçip sinyal gönderen komut yok: `pkill`, `killall`, `skill`, `snice`, `kill $(pgrep …)`, `` kill `pgrep …` ``, `pgrep … | xargs kill`, `loginctl kill-user|terminate-user`, `kill … -1`, `fuser -k`. Yorum satırları sayılmaz. Taramanın kendisi bilinen kötü ve iyi örneklerle sınanır (`kill -0 <pid>` ve `systemctl stop` serbest).
- **00 uid seçimi (11):**
  - Aday uid'le (ve gid'le) çalışan süreç varsa sonraki boş değer seçilir; önizleme değeri ve kümeyi yazar.
  - Adayı yalnız durmuş bir root Docker konteynerinin `Config.User`'ı tutuyorsa seçilmez. Ad, aynı imajdan çalışan konteynerin sürecinden çözülür.
  - Çözülemeyen ad: önizleme uyarır, `--apply` durur.
  - Ölçüm başarısız (4 ayrı test: Docker okunamıyor, `inspect` başarısız, `ps` başarısız, `getent` başarısız): önizleme uyarır, `--apply` durur.
  - Var olan kullanıcı çakışıyorsa (dilim dışı süreç; yalnız durmuş konteynerin `Config.User`'ı) durur ve değiştiren komut çağrılmaz. Kendi dilimindeki süreçler sayılmaz.
  - `--apply` iki kez ölçer, `groupadd --gid` ve `useradd --uid --gid` ile açar.
  - (tur 1 S4-1) Adayları bir subuid aralığı (42000+10) ve ayrı bir subgid aralığı (42010+5) kapsıyorsa ikisinin de arkasındaki ilk değer (42015) seçilir.
  - (tur 1 S4-1) Kullanıcı yokken aynı adlı grup varsa önizleme ve `--apply` hiçbir şey değiştirmeden durur.
- **Teardown (6):**
  - Slice dışında aynı uid'li süreç (ve aralıktaki bir id) varsa durur. `userdel`, `loginctl`, `systemctl stop`, `daemon-reload`, `pkill`/`killall`, `setuptool`, `docker compose` çağrılmaz.
  - Birimlerle durdurur. Başka uid'li canlı süreç kalır, kalıntı denetimi geçer.
  - Birim `inactive` değilse `userdel` yok.
  - Ön denetimden sonra beliren süreci kalıntı denetimi yakalar.
  - Süreçler okunamıyorsa durur.
  - (tur 1 S4-1) subgid aralığı subuid aralığından farklıyken (300000+65536) yalnız subgid aralığındaki bir gid'le dilim dışında çalışan süreç → önizleme ve `--apply` hiçbir şey değiştirmeden durur.
- **STOP satırı (7):**
  - `set -e` ile iletisiz çıkışa STOP satırı yazılır; alt kabuktaki `die` satırı bir kez yazar.
  - Linux: ana süreç biter bitmez süreç grubu SIGKILL'le öldürülse de STOP satırı kayıtta ve çıktıda, normal bitişte son satır ("done") da yerinde. `tee` 1 sn geç okur.
  - Linux: `tee` 30 sn takılı kalsa da STOP satırı kayıtta ve çıktıda; 10 sn sonra uyarı yazılır.
  - (tur 1 S4-3) `act` içindeki bir `step_*` fonksiyonunda başarısız olan komut STOP satırında adıyla ve fonksiyonuyla yazılır (`false (line N, in step_x)`).
  - (tur 1 S4-3) `set -E` `set -e`'nin durmadığı yerleri değiştirmez: fonksiyon içinde `|| true`, `if`, `!`, `$(false) || true`, `||` ile çağrılan başarısız fonksiyon, `first_lines` — betik sonuna kadar koşar, STOP satırı yok; `first_lines`'ın başarısız komutu kendi iletisiyle bir kez durur.
  - (tur 1 S4-2) Alt kabuktaki `die` (`v="$(die …)"`), `tee` 1 sn geç okurken: STOP satırı önceki bütün satırların arkasında, kayıt dosyasında ve tek akışlı başlatan çıktısında bir kez; bekleme dosyası silinmiş. (Windows'ta da koşar.)
  - (tur 1 S4-2) Linux: gerçek betikte alt kabukta durma (`70-prova.sh teardown`, prova kullanıcısının subuid aralığı yok → `< <(subid_range …)` içinde `die`), grup ana süreç biter bitmez öldürülürken: `tee` 1 sn geçken satır bir kez ve önceki satırların arkasında; `tee` 30 sn takılıyken satır yine kayıtta ve çıktıda (bekleme dosyasından).

## Bozma tablosu

Bir kural `scripts/rootless`'ın bir kopyasında bozuldu, bütün test dosyası koştu (Linux kabı `node:24-bookworm`, root olmayan kullanıcı). Betik ve ilk koşunun (B1–B15, 101 test) tam çıktısı: `evidence/T172p_local-measurements_2026-12-16.md` §3. Doğrulama tur 1'den sonra B16–B21 eklendi ve `lib.sh` değiştiği için **21 bozmanın hepsi** 108 testlik dosyayla yeniden koşuldu; aşağıdaki sayılar bu koşunun, tam çıktı evidence §4.

| # | Betik | Bozulan kural | Kırmızı test | Kırmızı testler (kısaltılmış; tam adlar evidence §4) |
|---|---|---|---|---|
| B1 | `00` | Seçim host süreçlerini saymaz | 3 | aday uid'li süreç → sonraki değer; var olan kullanıcının dilim dışı çakışması; `--apply` iki ölçüm + açık uid |
| B2 | `00` | Sayısal `Config.User` kümeye girmez | 2 | aday uid'li süreç → sonraki değer; yalnız durmuş konteynerin `Config.User`'ı → seçilmez |
| B3 | `00` | Çözülemeyen ad ölçüm eksiği sayılmaz | 1 | çözülemeyen ad → `--apply` durur |
| B4 | `00` | Root Docker okunamaması ölçüm eksiği sayılmaz | 1 | ölçüm başarısız (root Docker okunamıyor) |
| B5 | `00` | Ölçüm eksiği `--apply`'ı durdurmaz | 5 | çözülemeyen ad; ölçüm başarısız × 4 (Docker, `inspect`, `ps`, `getent`) |
| B6 | `00` | Var olan kullanıcının çakışması durdurmaz | 1 | var olan kullanıcının dilim dışı çakışması |
| B7 | `00` | `useradd` açık uid/gid'siz (eski davranış) | 1 | `--apply` iki ölçüm + açık uid |
| B8 | `00` | `useradd`'dan hemen önce yeniden ölçüm yok | 1 | `--apply` iki ölçüm + açık uid |
| B9 | `70` | Teardown ön denetimi yok | 2 | dilim dışı prova uid'li süreç; dilim dışı subgid aralığındaki gid'li süreç |
| B10 | `70` | Teardown yine uid'e göre öldürür (`pkill -KILL -u`) | 3 | uid ile sinyal taraması; birimlerle durdurma; ön denetimden sonra beliren süreç |
| B11 | `70` | Ön denetim provanın kendi dilimini de sayar | 4 | dilim dışı prova uid'li süreç; birimlerle durdurma; ön denetimden sonra beliren süreç; subgid aralığı |
| B12 | `70` | Birimler etkinken `userdel` durmaz | 1 | birim `deactivating` → `userdel` yok |
| B13 | `lib` | `die` STOP satırını yalnız `tee`'ye bırakır | 2 | `tee` 10 sn'den uzun takılı; alt kabukta durma + grup öldürülür (Linux) |
| B14 | `lib` | Çıkışta `tee` beklenmez (EXIT trap yok) | 5 | iletisiz `set -e` çıkışı; errtrace `act`/`step_*`; alt kabuk sırası (`tee` 1 sn geç); grup öldürülür; alt kabukta durma + grup öldürülür |
| B15 | `lib` | `set -e` ile iletisiz çıkışa STOP satırı yazılmaz | 2 | iletisiz `set -e` çıkışı; errtrace `act`/`step_*` |
| B16 | `lib` | Seçim subuid/subgid aralıklarını dışlamaz (tur 1 S4-1, P9) | 1 | aralıklar adayları kapsıyor → 42015 |
| B17 | `00` | Kullanıcısız kalmış aynı adlı grup durdurmaz (tur 1 S4-1, P11) | 1 | kalıntı grup → iki kipte durur |
| B18 | `lib` | Ön denetim subgid aralığını yok sayar (tur 1 S4-1, T8) | 1 | dilim dışı subgid aralığındaki gid'li süreç |
| B19 | `lib` | Alt kabuktaki `die` satırı doğrudan yazar (tur 1 S4-2, eski davranış) | 2 | alt kabuk sırası (`tee` 1 sn geç); alt kabukta durma + grup öldürülür (Linux) |
| B20 | `lib` | Alt kabuktaki `die` bekleme dosyasına yazmaz (tur 1 S4-2) | 1 | alt kabukta durma + `tee` takılı (Linux) |
| B21 | `lib` | `set -E` yok (tur 1 S4-3) | 1 | errtrace `act`/`step_*` |

Bozulmamış kopya: 108/108 geçti. 21 bozmanın hepsi en az bir testi kırmızıya çevirdi; uygulanamayan bozma yok.

**Kapsam (doğrulama tur 1 S4-4 ile düzeltildi):** Yapım raporunun ilk hâli "her yeni durma ve seçim kuralı bozuldu" diyordu. Bu geniş bir iddiaydı: seçimde subid aralığı dışlaması, kullanıcısız kalan aynı adlı grup ve ön denetimde subgid aralığı bozulmamıştı ve testleri yoktu; doğrulayıcı üçünü bozdu, hiçbir test kırmızıya dönmedi. Üçünün testi eklendi (B16–B18). Tablo şimdi şunu kapsar: T172p'nin seçim kuralları, ölçüm eksiğinde durma, var olan kullanıcının çakışması, açık uid ile `useradd` ve yeniden ölçüm, teardown'un ön denetimi, birimlerle durdurma, birim denetimi ve STOP satırının kuralları. Bozulmamış, yalnız testle ya da hiç sınanmamış T172p durmaları:
- Ölçüm eksiğinin öteki kaynakları (`inspect`, `ps`, `getent`) ayrı ayrı bozulmadı; her birinin kendi testi iletisini denetler. Okunamayan subid dosyasının ölçüm eksiği sayılmasının testi yok.
- `step_user`'daki üç güvenlik ağı testsiz ve bozmasız: ilk ölçümle ikincisi arasında aday kullanılmaya başladıysa durma, 42000–59999'da boş değer yoksa durma, `useradd`'dan sonra uid/gid seçilen değer değilse durma.
- Teardown'da süreçler okunamayınca ve kalıntı süreç bulununca durmanın testleri var (yapımda bozulmadı; doğrulayıcının T7 ve T6 bozmaları kırmızıydı).

## Doğrulama

| Alan | Sonuç |
|---|---|
| Doğrulama durumu | ✓ PASS — tur 1 (2026-12-16, incelenen HEAD `1645868d`; bağımsız doğrulama alt ajanı) |
| Bulgu sayısı | 4 × S4 (engel değil); S1/S2/S3 yok |
| Düzeltme gerekli mi | Hayır (PASS); dördü de aynı dalda kapatıldı (`550e3ac0` + bu rapor) |
| Rapor | yerel, repoda değil: yöneticinin çalışma klasöründe `T172p-DOGRULAMA-RAPORU-1.md` |

Tur 1 bulgularının kapatılışı (bu dal: S4-1–S4-3 commit `550e3ac0`, S4-4 kapanış commit'i):
- **S4-1 — üç yeni kuralın testi yoktu** (seçimde subid aralığı dışlaması, kullanıcısız kalmış aynı adlı grup, ön denetimde subgid aralığı): üç test eklendi; her kural bozuldu, test kırmızıya döndü, geri alındı (bozma tablosu B16, B17, B18).
- **S4-2 — alt kabuktaki `die`'ın STOP satırı önceki satırlardan önce yazılabiliyordu:** runbook'u gerçeğe göre yazmak yerine **sıra düzeltildi**. Gerekçe: satırın kendisi zaten iki yere yazılıyordu, eksik olan yalnız sıraydı; `tee`'ye giden akış FIFO olduğu için alt kabuğun satırı o akışa yazması önceki satırların arkasına düşmesini kendiliğinden sağlar. Kaybolmama güvencesi (kriter 3) bekleme dosyasıyla korunur: ana süreç çıkarken `tee`'yi bekler, dosyada olmayan satırı kendisi yazar. Risk küçük: değişiklik alt kabuk dalında; ana kabuk yoluna yalnız `tee` beklendikten sonra bekleyen satırların yazılması eklendi; T172o ve T172p'nin bütün testleri geçiyor. Kanıt: alt kabuk sırası testi (Windows ve Linux; `tee` 1 sn geç), gerçek betikte alt kabukta durma + grup öldürülür testi (Linux; `tee` 1 sn geç ve 30 sn takılı); bozma B19 (eski davranış) 2 kırmızı, B20 (bekleme dosyası yok) 1 kırmızı. Runbook §K.11 STOP paragrafı yeni davranışa göre yazıldı (`tee` 10 sn'den uzun takılırsa satır sona eklenir).
- **S4-3 — "last failed command" çoğunlukla `unknown`:** `start_log` `set -E` açar; ERR trap'i komutu, satırı, dosyayı ve fonksiyonu yazar. Var olan davranışın bozulmadığı: `act … step_*` içindeki başarısız komut adıyla yazılır (yeni test); `|| true`, `if`, `!`, `$(…) || true`, `||` ile çağrılan fonksiyon ve `first_lines` değişmedi (yeni test); bütün dosya Linux'ta 108/108, Windows'ta 101/101. Bozma B21 (`set -E` yok) 1 kırmızı.
- **S4-4 — rapordaki bozma iddiası kapsamdan genişti:** "Bozma tablosu" bölümü yeniden yazıldı; sonunda bozulmamış ya da testsiz kalan T172p durmaları açıkça sayıldı.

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
- Commit: `5ed6df1e` (kod, testler, belgeler, kanıt) + `1645868d` (rapor, tracker, memory) + `550e3ac0` (doğrulama tur 1 S4-1/S4-2/S4-3 düzeltmesi) + kapanış commit'i (rapor, tracker, memory)
- PR: #414
- CI: yöneticide (yönetici düzeni istisnası)

## Known Limitations / Follow-up
- **Seçimden sonra gelen uid:** seçimden sonra oluşturulan bir root Docker konteyneri aynı uid'i getirebilir. Ölçüm bunu önleyemez. Provada teardown'un ön denetimi yakalar; gerçek taşımadan sonra root Docker kapalı ve maskelidir.
- **Taşımadan sonra yeniden koşu:** root Docker maskeli olduğu için var olan `skinora` ile `00-host-prepare.sh --apply` yeniden koşulursa root Docker okunamaz ve betik durur (önizleme uyarır). Taşımadan sonra bu betiğe gerek yoktur (runbook'ta yazılı). İleride gerekirse `Config.User` `/var/lib/docker/containers/*/config.v2.json`'dan okunabilir — bu task'ın tanımındaki yöntem değildir. (öneriyle kaydedildi — ⚠)
- **Durmuş konteynerde ad:** ad içeren `Config.User`'ı olan durmuş bir konteynerin imajından çalışan konteyner yoksa `--apply` durur (tanım gereği). Sunucuda böyle bir konteyner varsa (ör. eski tek seferlik bir iş) yönetici ya onu sahip onayıyla siler ya da durumu sahibe sorar. Konteyner başlatılarak ad çözülmez.
- **Yeni kullanıcının subuid aralığı:** aralığı `useradd` ayırır (`SUB_UID_MIN` 100000 ve sonrası). Bu aralığın ölçülen kümedeki bir id'yi içerip içermediği `00`'da denetlenmiyor. Ölçülen konteyner uid'lerinin en büyüğü 65534 olduğu için bugün çakışma yoktur. Provada teardown'un ön denetimi aralığı da kapsar. (öneriyle kaydedildi — ⚠: yeni durma kuralı eklenmedi, kapsam tanımdaki küme)
- **Silinen kullanıcının uid'inin yeniden kullanılması:** prova silinip `skinora` sonra açılırsa aynı değeri (42000) alabilir. Prova teardown'unun kalıntı denetimi `/home`, `/tmp`, `/var/tmp`'de prova uid'li dosya kalmadığını ölçer; başka yerlerde kalan dosya `skinora`'ya geçmiş olur. Bu, Linux'ta uid yeniden kullanımının genel sınırıdır. Prova verisi canlı veri değildir.
- **Testsiz güvenlik ağları:** `step_user`'daki üç durma (iki ölçüm arasında aday kullanılmaya başladı, boş değer yok, `useradd` sonrası uid/gid farklı) ve okunamayan subid dosyasının ölçüm eksiği sayılması testsiz (bozma tablosu "Kapsam"). Doğrulama tur 1 bunları bulgu saymadı; istenirse ayrı küçük bir test işi.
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
