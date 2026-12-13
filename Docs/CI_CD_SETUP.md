# Skinora — CI/CD Setup Kılavuzu

**Son güncelleme:** 2026-12-13 — E2E yalnız istek üzerine: merge sonrası ve kurulumdan önce proje sahibine sorulur.

Bu doküman, T11 ile kurulan CI/CD pipeline'ının repo ayarlarında nasıl aktifleştirileceğini ve operasyonel bilgileri içerir. Workflow dosyaları kod tabanında olduğu için git ile yönetilir; ama **branch protection kuralları, secret'lar ve repo ayarları GitHub UI/API'den manuel** yapılmalıdır.

---

## 1. Workflow Envanteri

| Dosya | Ne Yapar | Trigger |
|---|---|---|
| `.github/workflows/ci.yml` | 09 §21.4'teki 6 adımlı pipeline + Docker build doğrulaması | `pull_request` ve `push` (main, develop) |
| `.github/workflows/docker-publish.yml` | 4 servis image'ini ghcr.io'ya push | `push` (main) + `workflow_dispatch` |
| `.github/workflows/e2e.yml` | E2E takımları (12 bacak, uyarı amaçlı — CI Gate'e girmez) | yalnız `workflow_dispatch` (`gh workflow run e2e.yml --ref <dal>`); ne zaman sorulacağı aşağıda |
| `.github/pull_request_template.md` | PR şablonu (09 §21.3 kuralları) | PR açılınca otomatik |

**Dakika bütçesi (2026-12-12, proje sahibi kararı):** Repo private yapıldı; GitHub Free'de private repoya ayda 2.000 Actions dakikası düşer. 16 CI koşusunun ölçümünde (2026-11-12 → 12-12) E2E bacakları iş dakikalarının %84'üydü (1.770'in 1.482'si; tam takım ~135 dk). Bu yüzden E2E artık her PR'da koşmaz. Para, mutabakat ya da E2E düzeneğinin kendisini değiştiren PR'da merge'den önce `gh workflow run e2e.yml --ref <dal>` ile koşturulur. Tahmini aylık kullanım: PR CI ~1.100 + yayın ~65 dk + sahibin onayladığı her E2E koşusu için ~135 dk.

**E2E sorusu (2026-12-13, proje sahibi kararı):** E2E'nin zamanlayıcısı yok; haftalık koşu, sınadığı kod değişmeyen haftalarda da ~135 dk harcıyordu. Yerine:
- **Main'e merge'den sonra:** `node scripts/e2e-due.mjs` E2E'nin sınadığı kod (`backend/`, `frontend/`, `nginx/`, `e2e/`, `sidecar-fake/`, `docker-compose.e2e.yml`, `e2e.yml`) son **tam yeşil** koşudan beri değişti mi diye bakar. `GEREKLİ` derse (çıkış 3) proje sahibine "E2E çalıştırılsın mı?" diye sorulur; art arda merge'lerde tek soru. Evet → `gh workflow run e2e.yml --ref main`, koşu bitince her bacağın sonucu bildirilir. Hayır → `node scripts/e2e-due.mjs --decline`; sonraki merge'ler yalnız bundan sonraki değişiklikleri sorar. Durum belirlenemezse (çıkış 1) de sorulur. Merge'ü alt ajan yaptıysa soru onun son raporunda yöneticiye, oradan sahibine gider.
- **Deneme yayınına kurulumdan önce:** `node scripts/e2e-due.mjs --deploy` — `--decline` kaydını saymaz; son tam yeşil koşudan beri bu kod değiştiyse her zaman sorulur ([DEPLOY_RUNBOOK §K.10](DEPLOY_RUNBOOK.md)).
- **"Tam yeşil" bacak bacak ölçülür**, koşunun sonucuyla değil: bacaklar `continue-on-error` olduğundan kırmızı bacaklı koşu da `success` biter (ölçüldü: `ci.yml` koşusu 48230120588 yedi kırmızı E2E bacağıyla `success`).
- **Güvence:** proje sahibinin makinesinde kullanıcı düzeyi bir hook, bu repoda her `gh pr merge`'den sonra betiği koşar ve sonucu oturumun bağlamına koyar. Betik koşu başlatmaz; yalnız sorunun gerekip gerekmediğini söyler.

### `ci.yml` job sırası

```
1. lint              → 09 §21.4 step 1
2. build             → 09 §21.4 step 2
3. unit-test         → 09 §21.4 step 3
4. integration-test  → 09 §21.4 step 4
5. contract-test     → 09 §21.4 step 5  [PLACEHOLDER — T12 sonrası dolacak]
6. migration-dry-run → 09 §21.4 step 6  [PLACEHOLDER — T28 sonrası dolacak]
7. docker-build-check → image build doğrulaması (push yok)
ci-gate              → tüm job'ların sonucunu toplar (branch protection için tek required check)
```

**Job bağımlılıkları:**
- `lint` → `build` → `unit-test`, `integration-test`, `docker-build-check` (paralel)
- `integration-test` → `contract-test`, `migration-dry-run`
- Hepsi → `ci-gate`

---

## 2. İlk Kurulum Adımları (T11 sonrası bir kez)

### 2.1 Repo Ayarları

GitHub repo → **Settings** sekmesi:

**Actions → General:**
- "Workflow permissions" → **Read and write permissions** seç (docker-publish workflow'unun ghcr.io'ya yazabilmesi için)
- "Allow GitHub Actions to create and approve pull requests" → Kapalı bırak

**Actions → General → Fork pull request workflows:**
- "Run workflows from fork pull requests" → Kapalı (yalnızca repo collaborator'ların PR'ları CI tetiklesin — secret sızıntısı önlemi)

### 2.2 Secret'lar

Şu an T11 için **ek secret gerekmiyor** — `docker-publish.yml` `GITHUB_TOKEN`'ı kullanır (otomatik sağlanır).

İleride eklenecek secret'lar (T78+, F4 entegrasyonları için):
- `RESEND_API_KEY` (T78)
- `STEAM_API_KEY` (T64+)
- `TRONGRID_API_KEY` (T70+)
- `TELEGRAM_BOT_TOKEN` (T79)
- `DISCORD_BOT_TOKEN` (T80)

### 2.3 Branch'leri Hazırla

```bash
# main zaten mevcut
# develop branch'ini ilk defa olusturmak icin (T11 ile birlikte):
git checkout main
git pull
git checkout -b develop
git push -u origin develop
```

`main` ve `develop` artık ikisi de "long-lived" branch — feature branch'ler `develop`'tan ayrılır, `develop`'a merge olur, sonra `main`'e promote edilir.

> **Not:** T01–T10 dönemine ait squash merge'ler doğrudan `main`'e yapıldı (T11 öncesi rejim). T11 sonrası feature → develop → main akışı uygulanır.

### 2.4 Branch Protection Kuralları

> ## ℹ️ Discipline-Only Branch Protection (T11 close-out, 2026-04-08)
>
> **Geçmiş:** T11 close-out sırasında `gh api PUT branches/main/protection` ve `gh api POST rulesets` her ikisi de HTTP 403 "Upgrade to GitHub Pro" yanıtı verdi. Doğrulama: GitHub branch protection ve rulesets özel repo'larda **paid feature** (individual Pro ~$4/ay veya org Team ~$4/kullanıcı/ay). Free organization plan da yeterli değil.
>
> **Proje sahibi kararı: Seçenek C — Discipline-only protection** (maliyet $0).
>
> **Aktif koruma katmanları (T11 sonrası rejim):**
>
> 1. **Lokal pre-push hook:** `scripts/git-hooks/pre-push` main/develop'a direct push'u bloklar
>    - Kurulum: `bash scripts/git-hooks/install.sh`
>    - Bypass (acil): `SKINORA_ALLOW_DIRECT_PUSH=1 git push origin main` — kullanmadan iki kez düşün
> 2. **Manuel disiplin:** Her task feature branch → PR → CI yeşil → validator chat PASS → `gh pr merge --squash`
> 3. **INSTRUCTIONS.md §3.2:** Discipline-only rejim açıklaması
> 4. **CI Gate workflow yine çalışıyor:** PR'larda CI yeşil olmadan `gh pr merge` çağırılırsa GitHub merge'e izin verir ama disiplin kuralı bunu yasaklar (manuel kontrol)
>
> **Sistem-enforced rejime yükseltme yolu:**
>
> Eğer GitHub Pro'ya yükseltilirse (~$4/ay), aşağıdaki **HEDEF konfigürasyon** tabloları aynen `gh api PUT branches/main/protection` ile uygulanabilir. JSON taslakları repo geçmişinde `T11: Close-out` commit'leri sırasında yazılmış olarak bulunabilir.

---

**Aşağıdaki tablolar HEDEF konfigürasyondur — yukarıdaki kararlardan biri uygulandığında `gh api` veya UI ile aktifleştirilebilir.**

**Approvals = 0 kararı:** "Require approvals" sayısı **0** olarak hedeflendi. Gerekçe:

1. **Solo developer:** Skinora şu an tek developer ile yürüyor. "Approvals: 1" konulursa her PR için ikinci GitHub hesabı veya collaborator gerekir → workflow tıkanır.
2. **Validator chat = ikinci göz:** INSTRUCTIONS.md §3.3 izolasyon kuralı ile her task ayrı bir validator chat'te bağımsız doğrulanır. Bu zaten "second pair of eyes" görevi görür.
3. **CI Gate yeterli koruma:** `ci-gate` aggregate job branch protection'ın required status check'i. Lint + build + test + docker build hepsi yeşil olmadan merge edilemez.
4. **Geri alınabilir:** İleride collaborator gelirse tek komutla 1'e çıkarılır.

**main** branch protection (HEDEF — paid feature aktiflendiğinde):

| Ayar | Değer | Gerekçe |
|---|---|---|
| Branch name pattern | `main` | |
| Require a pull request before merging | ✅ | Direct push yasağı |
| → Required approving review count | **0** | Solo dev + validator chat workflow'u |
| → Dismiss stale reviews on new push | ✅ | İleride approvals 1+ olunca işe yarar |
| Require status checks to pass before merging | ✅ | |
| → Strict (branches up to date) | ✅ | Stale branch merge engeli |
| → Required status checks | `CI Gate` | ci.yml içindeki aggregate job |
| Require conversation resolution before merging | ✅ | |
| Require linear history | ✅ | Squash merge ile uyumlu |
| Enforce admins | ❌ | Acil müdahale için admin override mümkün kalsın |
| Allow force pushes | ❌ | History koruması |
| Allow deletions | ❌ | Branch koruması |

**develop** branch protection (HEDEF):

| Ayar | Değer |
|---|---|
| Branch name pattern | `develop` |
| Require a pull request before merging | ✅ |
| → Required approving review count | **0** |
| Require status checks to pass before merging | ✅ |
| → Required status checks | `CI Gate` |
| Allow force pushes | ❌ |
| Allow deletions | ❌ |
| Enforce admins | ❌ |

> **Aktivasyon notu:** CI Gate required status check olarak listede görünebilmesi için workflow'un en az bir kez çalışmış olması gerekir — bu PR #1'in ilk run'ı (#24103601508) ile zaten sağlandı. Paid feature aktif olur olmaz `gh api PUT branches/main/protection --input .github/protection-main.json` çalıştırılabilir (json hazır taslak için bu repo geçmişine bakılabilir).

### 2.5 Repository Settings → General → Pull Requests

| Ayar | Değer |
|---|---|
| Allow merge commits | ❌ |
| Allow squash merging | ✅ (default — INSTRUCTIONS.md §3.2) |
| → Default to PR title and description | ✅ |
| Allow rebase merging | ❌ |
| Always suggest updating pull request branches | ✅ |
| Automatically delete head branches | ✅ |

---

## 3. Operasyonel Notlar

### 3.1 Image İsimleri

ghcr.io'da yayınlanan image'lar:

- `ghcr.io/<owner>/<repo>-backend`
- `ghcr.io/<owner>/<repo>-frontend`
- `ghcr.io/<owner>/<repo>-sidecar-steam`
- `ghcr.io/<owner>/<repo>-sidecar-blockchain`

Tag stratejisi:
- `latest` — main'in en son hali
- `<short-sha>` — commit'e bağlı iz sürülebilirlik (örn: `a1b2c3d`)
- `main-<run-number>` — workflow run sayısı (rollback için sıralı tag)

### 3.2 Image'lara İlk Erişim

İlk push sonrası ghcr.io'daki paketler **private** olarak başlar. Public yapmak için:

GitHub profil/org → **Packages** → ilgili paket → **Package settings** → **Change visibility** → Public (veya private bırakılıp deploy makinesine pull token verilir).

### 3.3 CI Çalışma Süresi (Tahmin)

| Job | Tahmini süre |
|---|---|
| lint | ~1 dk |
| build | ~2 dk (ilk run, sonra cache) |
| unit-test | ~1-2 dk |
| integration-test | ~3-5 dk (TestContainers SQL Server start) |
| contract-test | <10 sn (placeholder) |
| migration-dry-run | <10 sn (placeholder) |
| docker-build-check (4 paralel) | ~3-4 dk |
| **Toplam (paralel)** | **~6-8 dk** |

### 3.4 Test Filtreleme

Workflow şu filtreleri kullanır:

| Job | Filter | Açıklama |
|---|---|---|
| unit-test | `FullyQualifiedName!~.Integration` | Namespace'i `.Integration` içermeyen tüm testler |
| integration-test | `FullyQualifiedName~.Integration` | Namespace'i `.Integration` içeren testler |

Bu, mevcut klasör/namespace yapısına dayanır (`*.Tests.Integration`, `*.Tests.Unit`, vb.). T12 test altyapısı `[Trait("Category", "Integration")]` attribute'larını eklediğinde filter `Category=Integration` formuna geçirilebilir.

---

## 4. Bakım

### Workflow güncellemesi
Workflow değişiklikleri normal PR akışıyla yapılır. `develop` üzerinde test edilir, `main`'e promote edilir.

### Action versiyonları
Pinned versiyonlar (örn: `actions/checkout@v4`) güvenlik için major version'da pinli. Dependabot'a açık tutulabilir (gelecekte).

### Cache temizleme
GitHub Actions cache'i 7 gün dokunulmayınca expire olur. Manuel temizlik gerekirse: repo → Actions → Caches.

---

## 5. T11 Sonrası Yapılacaklar (Follow-up)

| # | Konu | Hangi task | Ne yapılacak |
|---|---|---|---|
| 1 | Contract test gerçek implementasyon | T12 | `contract-test` job'u dolacak — sidecar↔backend JSON schema doğrulama |
| 2 | Migration dry-run gerçek implementasyon | T28 | `migration-dry-run` job'u dolacak — staging DB'ye karşı `dotnet ef database update --dry-run` |
| 3 | Frontend/sidecar ESLint | T13/T14/T15 | `lint` job'una `npm run lint` adımları eklenecek |
| 4 | CD (deploy) workflow | F0 sonrası | `docker compose pull && up -d` SSH ile staging'e otomatik deploy |
| 5 | Test trait migration | T12 sonrası | Filter'ı `FullyQualifiedName~.Integration` yerine `Category=Integration` yapmak |
