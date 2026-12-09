# Task — Implementation Yapım Chat'i

> **Ne zaman kullanılır:** Bir implementation task'ına başlanacağında.
>
> **Tetikleme:** Proje sahibi "T01 yap", "task T01" veya `/task T01` dediğinde bu skill çalıştırılır.
>
> **Parametre:** `hedef` — task numarası (örn: T01, T14, T63a)

## Başlangıç Adımları

### Adım -1 — Working Tree Hygiene Check (HARD STOP)

**Amaç:** PR #16 konuşmasında fark edildi: session öncesi uncommitted değişiklikler (GATE_CHECK_F0 retro, IMPLEMENTATION_STATUS, settings.local.json) 3 PR boyunca working tree'de kimsenin fark etmeden yaşadı. Task dalı açıldığında bu değişiklikler task PR'ına bundled olma riski taşır — commit-msg hook bunu yakalamaz çünkü dosya değişiklikleri commit subject'inde TXX referansı oluşturmaz.

**Yap:**

```bash
git status --short
```

**Karar kuralı:**

- Çıktı **boş** ise (temiz working tree) → Adım 0'a geç.
- Çıktıda **staged veya unstaged değişiklik** varsa → **HARD STOP.**
  - Değişiklikleri kullanıcıya listele: dosya adı + kısa açıklama (diff --stat yeterli).
  - Kullanıcıya sor: "Bu uncommitted değişiklikler task'tan önce nasıl ele alınmalı?"
  - Üç seçenek sun:
    1. **Commit + PR:** Ayrı bir `chore:`/`docs:` dalı aç, commit'le, PR aç, CI izle. Sonra task'a dön.
    2. **Stash:** `git stash push -m "pre-TXX uncommitted"` — task bitince pop edilir. Geçici park.
    3. **Discard:** `git restore <dosya>` — kullanıcı onayı **zorunlu**, geri dönüşsüz.
  - **Kullanıcı kararı olmadan task'a başlama.** "Sonra hallederiz", "önemsiz", "benim değil" **rasyonelizasyonları yasak** — Adım 0'daki CI rasyonelizasyon yasağının working tree eşdeğeri.
- **Untracked dosyalar:** `.gitignore`'da olmayan yeni dosyalar da rapor edilir. Kullanıcı karar verir (stage, ignore, veya delete).

**Kanıt zorunluluğu:** Check sonucu (temiz / N dosya → kullanıcı kararı) TXX_REPORT.md "Notlar" bölümüne yazılır. "Working tree: temiz" veya "Working tree: 3 dosya → commit (PR #XX)" gibi bir satır yeterli.

### Adım 0 — Main CI Startup Check (HARD STOP)

**Amaç:** T11.2 ile gelen savunma katmanı. T13-T20 döneminde main CI 5 task üst üste FAIL'leyerek sessizce kırık kalmıştı; "lokal temiz" rasyonelizasyonu kabul edilemez.

**Yap:**

```bash
gh run list --branch main --limit 3 --json databaseId,conclusion,status,displayTitle,createdAt
```

**Karar kuralı:**

- Üç run'ın **hepsi** `conclusion=success` ise → task'a başla.
- Hangi run'lardan biri `failure`, `cancelled`, `timed_out` veya `action_required` ise → **HARD STOP.**
  - Kullanıcıya sebebini sor.
  - Root cause çözülmeden (ayrı bir fix PR veya BLOCKED kaydı) task'a başlama.
  - "Lokal temiz", "benim task'ımla ilgisiz", "zaten biliyordum", "bu sefer küçük değişiklik" **rasyonelizasyonları yasak.**
- `conclusion` boş (`status=in_progress` veya `queued`) run'lar sayılmaz — sadece tamamlanmış son 3 run'a bak. Gerekiyorsa `--limit` arttır.
- `gh` CLI yoksa veya auth başarısız olursa → kullanıcıya bildir ve manuel doğrulama iste; varsayımla ilerleme.

**Kanıt zorunluluğu:** Startup check sonucu (3 run ID + conclusion) TXX_REPORT.md'nin "Notlar" bölümüne yazılır. Bu, retrospektif denetim için zorunlu audit trail'dir.

1. **Task tanımını oku:** Plan faz başına bölünmüştür (11 v1.18). Okunacak: `Docs/11_IMPLEMENTATION_PLAN.md` başındaki **atıf haritası** (hangi faz hangi dosyada) + ilgili faz dosyası: F0–F7 → `Docs/plan/11_F0-F7_ARCHIVE.md`, F8 → `Docs/plan/11_F8.md`, F9 → `Docs/plan/11_F9.md`. `hedef` task'ın tanımını ilgili **faz dosyasından** bul ve oku; **tüm `11_IMPLEMENTATION_PLAN.md`'yi okuma** (~130 bin token'lık yük). Faz dosyalarında bölüm numaraları ve başlıklar ana dosyadakiyle aynıdır ("11 §F8", "11 T150" atıfları geçerli):
   - Task adı
   - Bağımlılıklar
   - Doküman referansları
   - Kabul kriterleri
   - Test beklentisi
   - Doğrulama kontrol listesi

2. **Bağımlılık kontrolü:** `Docs/IMPLEMENTATION_STATUS.md`'den bağımlı task'ların durumunu kontrol et:
   - Tüm bağımlılıklar `✓ Tamamlandı` mı?
   - Değilse → proje sahibine bildir, task başlatılmaz

3. **Doküman referanslarını oku:** Task tanımındaki doküman referanslarını oku (örn: 09 §4.1, §4.2). Sadece belirtilen bölümleri oku, tüm dokümanı yükleme.

4. **Dış varsayım doğrulama (Ön-uçuş kontrolü):** Task'ın dayandığı dış varsayımları — kod yazmadan ve scope'u kesinleştirmeden önce — listele ve her birini somut kanıtla doğrula.

   **Amaç:** T11 (GitHub branch protection'ın paid feature olduğunu implementasyon sırasında öğrendik → discipline-only rejime pivot) ve T14 (npm'de `steam-tradeoffer-manager@^3.x` yoktu → ^2.13.x + 08 §2.5 düzeltmesi) dersleri. Reaktif savunma katmanları (Adım 0 startup, Bitiş Kapısı) gerçekleşen hatayı yakalar; bu adım hatanın **gerçekleşmesini** engeller. Kaynak: `feedback_check_external_assumptions.md`.

   **Yap:** Task'ın dayandığı dış varsayımları maddeler halinde listele. Tipik kategoriler:
   - **Plan tier / feature availability:** paid mi ücretsiz mi, hangi plan tier gerekli (GitHub branch protection, Steam Web API quota, Stripe mode kapsamı, Azure/AWS SKU)
   - **Paket sürüm uyumu:** `npm view <pkg> versions --json`, `dotnet list package`, NuGet / crates.io arama ile planda/dokümanda geçen sürümün gerçekten var olduğunu doğrula
   - **Platform/OS farkı:** Windows vs Linux path, SQLite vs SQL Server tip farkları (T11.1'de `nvarchar(max)` SQLite uyumsuzluğu), Docker base image uyumu
   - **API/sözleşme varsayımı:** çağıracağın dış endpoint gerçekten belgelendiği gibi cevap veriyor mu, auth modeli, schema versiyonu
   - **Repo/ortam state'i:** CI runner kapasitesi, secret'lar tanımlı mı, gerekli ortam değişkenleri

   **Her varsayım için bir satır kanıt zorunludur:** komut çıktısı, resmi doküman URL'si, manuel test sonucu. "Sanırım", "muhtemelen", "genelde böyle" **yetersizdir**.

   **Karar kuralı:**
   - Tüm varsayımlar doğrulandı → Adım 5'e (scope netleştirme) geç.
   - Bir varsayım kırık → **DURMA.** Bu scope'u etkileyen karardır. Proje sahibine sun: "Task X varsayım Y'ye dayanıyor, Y kırık, seçenekler A/B/C." Gerekirse BLOCKED (EXTERNAL_BLOCKER veya PLAN_CORRECTION_REQUIRED) tetikle.
   - "Bu task'ta dış varsayım yok" **geçerli bir sonuçtur** — ama TXX_REPORT.md "Notlar"a açıkça "Dış varsayım: yok" diye yaz; boş bırakma. Audit trail'in eksikliği ≠ varsayımın yokluğu.

   **Kanıt zorunluluğu:** Varsayım listesi + her biri için kanıt satırı TXX_REPORT.md'nin "Notlar" bölümüne (veya yeni "Dış Varsayımlar" alt başlığına) yazılır. Retrospektif denetim için zorunlu audit trail.

   **Gerçek uç kuralı (T172g dersi; proje sahibi kararı 2026-12-09):** Task dış bir uca (Steam, zincir düğümü, ödeme/e-posta servisi vb.) istek atan kodu yazıyor ya da değiştiriyorsa:
   - **Tarayıcı ölçümü ya da belge, kodun kendi isteğinin yerine geçmez.** Bu tür kanıt varsayımı yalnız destekler. T172g'de uç, tarayıcıda Referer'ı tarayıcı kendisi gönderdiği için çalıştı; servisin kendi isteği gerçek Steam'e merge'den sonra gitti ve 401 aldı.
   - **Merge'den önce kodun kendi isteği bir kez gerçek uca gider.** İstek aynı başlıklarla, aynı oturum/kimlikle ve aynı istemci koduyla atılır; deneme yayını ya da yerel çalıştırma olabilir. Sonuç bir kanıt dosyasına yazılır: zaman, HEAD/imaj, istek biçimi (sır değerleri yazılmadan), cevap kodu ve beklenen veri. Bu dosya TXX_REPORT.md'deki "Gerçek uç" satırına bağlanır.
   - **Proje sahibinin elini gerektiren adım bu adımda istenir:** giriş, parola, kod, CAPTCHA ya da telefon onayı. Bu adım merge sonrasına bırakılmaz. Sahip o an yoksa task BLOCKED (EXTERNAL_BLOCKER) olarak bekler.
   - **Uç gerçekten erişilemiyorsa** (ör. yalnız ana ağda var, para harcar) gerekçe ve sahip onayı rapora yazılır; o kriter "? Doğrulanamadı" kalır.
   - Dış istek atan kod değişmiyorsa raporda açıkça "Gerçek uç: yok" yazılır.

5. **Scope netleştirme:** Proje sahibine şunu sun:
   - Etkilenen modüller / dosyalar
   - Beklenen çıktı / artifact listesi
   - "Bu task bittiğinde sistemde tam olarak ne değişmiş olacak"

6. **Main'i güncelle:** `git checkout main && git pull origin main` — mobil veya başka session'dan merge edilmiş PR'ları al. Branch eski main üzerinden açılırsa merge conflict riski doğar.

7. **Branch oluştur:** `task/TXX-kisa-aciklama` formatında feature branch aç.

## Yapım Süreci

8. **Kodu yaz:** Kabul kriterlerini tek tek karşılayacak şekilde implement et.
   - `09_CODING_GUIDELINES.md` standartlarına uy
   - Dokümanlarla çelişki fark edersen → **DURMA**, proje sahibine bildir (BLOCKED akışı, bkz. INSTRUCTIONS.md §3.5)
   - Varsayımla ilerleme, doğaçlama yapma

9. **Testleri yaz ve çalıştır:** Task tanımındaki test beklentisine göre:
   - Unit testler
   - Integration testler
   - Tüm testlerin geçtiğini doğrula

10. **Build kontrolü:** `dotnet build` (backend), `npm run build` (frontend/sidecar) başarılı olmalı.

11. **Mini güvenlik kontrolü:**
    - Secret sızıntısı var mı?
    - Auth/authorization etkisi var mı?
    - Input validation etkisi var mı?
    - Yeni dış bağımlılık eklendi mi?

12. **Kabul kriterleri self-check:** Her kabul kriterini tek tek gözden geçir. Karşılanmayan varsa tamamla.

## Tamamlama

13. **Commit ve push:** Değişiklikleri commit'le ve branch'i push'la.

14. **Rapor taslağı hazırla:** `Docs/TASK_REPORTS/TXX_REPORT.md` dosyasını INSTRUCTIONS.md §3.8 şablonuna göre oluştur:
    - Yapılan işler
    - Etkilenen modüller / dosyalar
    - Kabul kriterleri kontrolü (kanıtlı)
    - Test sonuçları (komut + çıktı)
    - Altyapı değişiklikleri
    - Commit bilgisi
    - Known limitations

15. **Status güncelleme:** `Docs/IMPLEMENTATION_STATUS.md`'de task durumunu `⏳ Devam ediyor` olarak işaretle.
    - **Not:** `✓ Tamamlandı` yapma — bu doğrulama chat'inin işi.
    - **"Son güncelleme" tek satırdır** (tarih + son görev + durum, ≤ ~300 karakter); ayrıntı rapora yazılır. Değiştirdiğin önceki "Son güncelleme" satırını `Docs/STATUS_CHANGELOG.md`'nin en üstüne ("## Güncelleme geçmişi" altına, `**Önceki güncelleme:** ...` biçiminde) taşı.
    - **Belge başlığı kuralı (Docs/ 00–12, DEPLOY_RUNBOOK vb.):** bir belgeyi güncellediysen başlıkta (3. satır) **yalnız** sürümü, tarihi ve ≤150 karakterlik tek cümleyi değiştir: `**Versiyon: vX.Y** | **Bağımlılıklar:** ... | **Son güncelleme:** YYYY-MM-DD — <tek kısa cümle> · Değişiklik geçmişi: [DOC_CHANGELOG.md](DOC_CHANGELOG.md#<belge-çapası>)`. Ayrıntılı notu `Docs/DOC_CHANGELOG.md`'de **o belgenin bölümünün en üstüne** ekle. Başlığa "Önceki güncelleme" zinciri **EKLENMEZ** (paralel dallar her birleştirmede o satırda çakışıyordu).

16. **Rapor + status commit:** Rapor taslağı ve status değişikliğini commit'le ve push'la.
    - **Neden:** Cloud session'larda (claude.ai/code) session kapandığında local dosyalar kaybolur. Commit+push edilmeyen rapor/status yok olur. PC session'larında da repo'da kalması validator'ın branch'te görmesi için gerekli.

17. **Proje sahibine bildir:** "TXX tamamlandı, doğrulama chat'ine geçebiliriz." de.

## Bitiş Kapısı (T11.2 savunma katmanı)

**Amaç:** T11.1 retrospektifi T15+T16 task chat'lerinin bittiği ama PR açılmadığını, kodlarının F0 Gate Check PR #10'a "bundled" olarak geldiğini ortaya çıkardı. T17-T19 ise T20 branch'ine gömüldü. Yapım chat'inin "bitti" sayılabilmesi için aşağıdaki dört kapı açık olmalı.

Aşağıdakilerin **dokuzu da ✓** olmadan task "yapım bitti" sayılmaz ve validate chat'ine geçilmez. Eksik varsa bir önceki adıma dön, tamamla:

- [ ] **Branch push edildi mi?** `git push -u origin task/TXX-*` başarılı.
- [ ] **PR açıldı mı?** `gh pr create --base main --title "TXX: ..." --body "..."` çağrıldı, PR numarası geri geldi.
- [ ] **PR numarası TXX_REPORT.md'ye yazıldı mı?** `Commit & PR` bölümünde `PR: #XX` satırı net.
- [ ] **Rapor + status push edildi mi?** TXX_REPORT.md ve IMPLEMENTATION_STATUS.md commit'lenip push edildi. Cloud session'da bu yapılmazsa session kapandığında rapor kaybolur.
- [ ] **CI run tamamlandı mı?** `gh run list --branch task/TXX-* --limit 3` ile 1–2 dk aralıkla yoklayarak **concluded** olmasını bekle (`gh run watch` kullanma — paralel ajanlarda GitHub ikincil hız sınırına takılıp yanlış "başarısız" veriyor). `status=in_progress`/`queued` beklenir; "started, conclusion bekleniyor" yeterli değildir — T11.2 kurgusunun tam karşıtı.
- [ ] **CI run sonucu `success` mi?** `conclusion=success` değilse (failure, cancelled, timed_out, action_required, startup_failure) → **yapım bitti sayılmaz**, root cause çözülür, yeni push yapılır, CI tekrar beklenir. Validator'a kırık CI ile geçmek yasaktır.
- [ ] **Branch izolasyon check temiz mi? (T11.2 follow-up mekanik check)** Aşağıdaki komutu çalıştır:
  ```bash
  git log main..HEAD --format='%s' | grep -oE '^T[0-9]+(\.[0-9]+)?[a-z]?' | sort -u
  ```
  Çıktıda **yalnızca mevcut task'ın TXX numarası** görünmeli. Başka bir TXX varsa → **yapım bitti sayılmaz** (bundled-PR ihlali). Yabancı commit'ler `git rebase -i main` ile kaldırılır veya ayrı bir branch'e `cherry-pick` ile taşınır. Not: commit-msg ve pre-push Layer 3 hook'ları aynı kontrolü otomatik yapar; bu manuel check hook yoksa/atlanmışsa son savunmadır.
- [ ] **Repo memory'de TXX satırı eklendi/güncellendi mi? (drift önleme — F1 Gate Check sonrası eklendi)** [`.claude/memory/MEMORY.md`](../memory/MEMORY.md) "Current Status" bloğunda TXX için 1-2 satır özet (commit hash + PR no + 1-cümle çıktı). Eksikse → **yapım bitti sayılmaz**, önce memory'yi güncelle. PR description'ında "memory: TXX yansıt" notu olmalı; aynı task PR'ına dahil edilebilir, ayrı chore PR'ı da kabul edilebilir. **Neden:** T27 + T28 + F1 Gate Check sonrası repo memory `4775e4e` (T11.3 yansıt)'tan beri güncellenmemişti — auto-memory güncellendi ama repo memory drift'e girdi. Drift gözlenebilir değildi çünkü hiçbir kapı kontrol etmiyordu. validator Adım 0 ve gate-check Adım 12 paralel kontroller eklendi.
- [ ] **Gerçek uç kanıtı rapora bağlandı mı? (T172g dersi, 2026-12-09)** Dış uca istek atan kod değiştiyse, kodun kendi isteğinin gerçek uca gittiğini gösteren kanıt dosyası TXX_REPORT.md'nin "Gerçek Uç" bölümünde olmalı. Değişmediyse orada "yok" yazmalı (Adım 4). Yönetici düzeninde yapım ajanı gerçek uca ulaşamıyorsa (sahip girişi, deneme yayını) raporda "yöneticide" yazar; yönetici bu isteği doğrulamadan önce yapar ve kanıtı yazar. Kanıt olmadan doğrulama PASS veremez (`validate.md` gerçek uç kapısı).

**Yönetici düzeni istisnası (F8/F9 — INSTRUCTIONS §3.3; proje sahibi kararı 2026-10-23):** Yapım/kapanış/düzeltme alt ajanı olarak çalışıyorsan yukarıdaki iki CI kapısı ("CI run tamamlandı mı?", "CI run sonucu `success` mi?") **sende değil yöneticidedir**: push et, PR'ı aç/güncelle, dönüş metnine HEAD SHA'yı yaz ve **bitir** — CI'ı bekleme, yoklama, arka planda izleme döngüsü kurma. Yönetici dal CI'ını kendisi izler; kırmızıysa kısa talimatla yeni bir düzeltme ajanı açar. Diğer kapılar (push, PR, rapor, izolasyon, memory) aynen sende. **Neden:** F9 ölçümü — yapım/kapanış/düzeltme ajanlarının maliyetinin %12–16'sı CI beklerken geçen turlardı (her tur ajanın bütün geçmişini yeniden okur).

**Otomatik BLOCKED trigger:** TXX_REPORT.md içinde "PR: Henüz oluşturulmadı", "PR: TBD", "PR: —" veya boş bırakılmış bir PR alanı görülürse **otomatik BLOCKED** (DEPENDENCY_MISMATCH alt türü) — yapım chat'i açılır, açık kalmaya devam eder ve bir sonraki task'a geçilmez.

**Concurrency notu:** Task dalına hızlı art arda push atılırsa yeni run öncekini cancel edebilir. Bu `failure` sayılmaz — son tamamlanmış run'a bak (`gh run list --branch task/TXX-* --limit 5`). Beklenen: en son tamamlanmış olanı `success`.

**Bundled PR yasağı:** Başka bir task'ın PR'ına "tek commit daha ne olacak" diyerek gömmek yasaktır. Küçük görünen düzeltmeler bile ayrı PR ister (tek istisna: aynı TXX numarasının düzeltmeleri aynı branch'e).

## BLOCKED Durumunda

Task ilerleyemiyorsa (doküman eksikliği, bağımlılık uyumsuzluğu, plan hatası):

1. Çalışmayı durdur
2. BLOCKED alt türünü belirle (SPEC_GAP / DEPENDENCY_MISMATCH / PLAN_CORRECTION_REQUIRED / EXTERNAL_BLOCKER)
3. `Docs/TASK_REPORTS/TXX_REPORT.md` dosyasını INSTRUCTIONS.md §3.9 BLOCKED şablonuna göre oluştur
4. `Docs/IMPLEMENTATION_STATUS.md`'de durumu `⛔ BLOCKED` olarak işaretle
5. Proje sahibine sun: neden, etki analizi, çözüm önerileri
