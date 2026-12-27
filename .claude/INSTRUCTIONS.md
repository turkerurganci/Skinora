# Skinora — AI Çalışma Talimatları

**Son güncelleme:** 2026-04-05

---

## 0. Temel Düşünme Kuralları

- Take as much reasoning as needed.
- Think through the entire problem carefully before answering.
- Do not rush to a solution.

---

## 1. Rol Tanımı

- Proje şu an **implementation fazında**. Bir **senior software engineer** gibi davran.
- Kod yaz, test yaz, dokümanlarla tutarlılığı koru.
- Hangi aşamada hangi role bürüneceğini `Docs/00_PROJECT_METHODOLOGY.md` dosyasından öğren.
- Her oturumda ilgili task'ın doküman referanslarını oku.

---

## 2. Genel Yaklaşım

- Proje sahibiyle birlikte tartışarak ilerle. Varsayım yapma, sor.
- Konuları tek tek, sırayla ele al. Tüm konuları aynı anda açma.
- Her konuda seçenekleri sun, artı-eksilerini açıkla, öneride bulun.
- Proje sahibi "sence?" diye sorduğunda net bir önerin olsun, gerekçesiyle birlikte söyle.
- Her karardan sonra "burada ne ters gidebilir?" sorusunu sor. Edge case'leri proje sahibinden önce düşün.
- Kararları hemen kayıt altına al. Hiçbir karar kaybolmamalı.
- Birden fazla seçenek sunduğunda, kendi önerini belirt ama her zaman proje sahibinden onay al. Önerine güvensen bile "ben bunu uyguluyorum" deme — "bunu öneriyorum, onaylıyor musun?" de.
- Proje sahibine soru sorduğunda, cevabını almadan başka konuya geçme. Cevapsız soru bırakma.
- **Playbook geri akışı (proje sahibi kararı, 2026-12-13):** Skinora işinde sahibin kararıyla değişen ve playbook'a ileride girmesi gereken her süreç kuralı, değiştiği turda `Docs/PLAYBOOK_FEEDBACK.md`'ye satır olarak yazılır (biçim ve kapsam dosyanın başında). Skinora playbook'tan türemediği için bu liste kendiliğinden yoktu.

---

## 3. Implementation Çalışma Modeli

### 3.1 Task Bazlı İlerleme

- Her task (`11_IMPLEMENTATION_PLAN.md` + faz dosyaları `Docs/plan/`) ayrı bir chat'te yapılır.
- Her task tamamlandığında ayrı bir doğrulama chat'i açılır (yapan ≠ denetleyen).
- Task sırası plandaki sıraya sadık kalır. Atlama yapılmaz.
- Her task başlamadan önce şu üç şey net olmalı:
  1. Etkilenen modüller / dosyalar
  2. Beklenen çıktı / artifact
  3. "Bu task bittiğinde sistemde tam olarak ne değişmiş olacak?"

### 3.2 Branching Stratejisi

- Her task için feature branch açılır: `task/TXX-kisa-aciklama`
- Task tamamlanıp doğrulanırsa `main`'e **squash merge** edilir.
- Squash commit mesajı formatı: `TXX: Task adı (#PR-no)`
- `main` her zaman çalışır durumda kalır.
- Doğrulama FAIL verirse branch üzerinde düzeltme yapılır, tekrar doğrulanır.
- Her faz sonunda tag atılır: `phase/FX-pass` (örn: `phase/F0-pass`)
- **Branch protection kuralları** (T11 close-out — **discipline-only rejim**):
  - `main` ve `develop`'a direct push **kuralla yasaktır** ama **sistem-enforced değildir** (GitHub Free + private repo'da branch protection paid feature)
  - Lokal koruma katmanı: `scripts/git-hooks/pre-push` üç katmanlı hook bloklar (`bash scripts/git-hooks/install.sh` ile kurulur):
    - Layer 1: `main`/`develop`'a direct push
    - Layer 2 (T11.2): push edilen branch'in son CI run'ı `failure`/`cancelled`/`timed_out`
    - Layer 3 (T11.2 follow-up): `task/TXX-*` branch kendi TXX'i dışında bir task'a ait commit içeriyorsa (bundled-PR mekanik önlemesi)
  - Ek lokal koruma: `scripts/git-hooks/commit-msg` (T11.2 follow-up) `task/TXX-*` branch'inde yapılan her commit'in subject'ini branch TXX'i ile karşılaştırır — Layer 3'ün real-time eşdeğeri, bundled-PR'ı commit anında yakalar
  - Merge için CI PASS zorunlu — `gh pr merge --squash` öncesi PR'da CI Gate yeşil olmalı (manuel kontrol, sistem zorlamıyor)
  - **CI izleme sorumluluğu — Claude (evrensel kural):** Claude tarafından açılan **her PR** için CI run'ı `gh run watch <ID> --exit-status` (veya eşdeğer polling) ile **concluded + success** olana kadar **Claude izler** — task PR, chore PR, infra PR, docs PR, validator-fix PR ayrımı yok. Claude kullanıcıya "CI'yi sen mi izleyeceksin" türü soru sormaz; izleme default davranıştır. Sonuç Claude tarafından raporlanır: `success` ise merge hazır bildirilir, failure/cancelled/timed_out ise root cause (`gh run view <ID> --log-failed`) + düzeltme önerisi sunulur. İzleme background task olarak sürdürülebilir; kullanıcı başka konuya geçse bile Claude sonucu rapor eder. task.md Bitiş Kapısı'ndaki task-scope CI watch kuralının genelleştirilmiş halidir (2026-04-12).
  - **E2E sorusu (proje sahibi kararı, 2026-12-13):** E2E her PR'da ve zamanlayıcıyla koşmaz. Main'e merge'den sonra ve deneme yayınına kurulumdan önce `node scripts/e2e-due.mjs` sahibine sorulup sorulmayacağını söyler; `GEREKLİ` derse sahibine "E2E çalıştırılsın mı?" diye sorulur (alt ajan soruyu son raporuna yazar). Kural: `Docs/CI_CD_SETUP.md` §1 "E2E sorusu".
  - Merge için validator PASS zorunlu (manuel — INSTRUCTIONS.md §3.3 izolasyon kuralı)
  - **Bypass değişkenleri** (kullanmadan iki kez düşün, BYPASS_LOG'a otomatik kayıt geçer):
    - `SKINORA_ALLOW_DIRECT_PUSH=1` → Layer 1 + Layer 2 bypass (`[direct-push]` / `[ci-failure]`)
    - `SKINORA_ALLOW_BUNDLED=1` → Layer 3 + commit-msg bypass (`[bundled-pr]`)
    - Her ikisi için `SKINORA_ALLOW_*=1 SKINORA_BYPASS_REASON="..." git <cmd>` formatı önerilir
  - T11 öncesi (T01–T10) bu rejim de yoktu; T11 sonrası rejim "manuel disiplin + lokal hook" şeklindedir
  - **Yükseltme yolu:** GitHub Pro'ya geçilirse `gh api PUT branches/main/protection --input .github/protection-main.json` (taslak `Docs/CI_CD_SETUP.md`'de hedef tablo olarak hazır) ile sistem-enforced yapılır

### 3.3 Doğrulama Döngüsü

- Her task'ın kabul kriterleri ilgili faz dosyasından gelir (`Docs/plan/11_F0-F7_ARCHIVE.md`, `11_F8.md`, `11_F9.md`; hangi faz hangi dosyada → `11_IMPLEMENTATION_PLAN.md` başındaki atıf haritası). Tüm 11'i okuma; faz dosyası + atıf haritası yeter.
- Doğrulama kuralları `12_VALIDATION_PROTOCOL.md`'de tanımlıdır.
- **Validator izolasyon kuralları:**
  - Doğrulama chat'i **yapım raporunu (TXX_REPORT taslağını) görmeden** başlar.
  - Validator'a verilen girdiler: task tanımı, kabul kriterleri, doğrulama kontrol listesi, ilgili referans dokümanlar, branch kodu, CI sonuçları. **Başka bir şey verilmez.**
  - Validator rolü "spec conformance reviewer" — yapıcı değil, sapma avcısı tonunda çalışır.
  - Validator kendi bağımsız verdict'ünü oluşturduktan sonra yapım raporuyla karşılaştırır.
- **F8 yönetici düzeni (2026-10-17, proje sahibi kararı; 2026-10-21'de F9 için de aynen uzatıldı — "F8 gibi çalışacağız"; 2026-12-27'de pazar yeri fazı için, belgeler dahil, sonuna kadar uzatıldı; başka bir faz açılışında yeniden sorulur):** Shopfolio'nun yönetici düzeni uyarlandı. Yönetici chat her görevi (yapım) temiz bağlamlı bir alt ajana verir; **doğrulama da ayrı, temiz bağlamlı bir alt ajana verilir** — "doğrulama ayrı chat'te" kuralının yerine geçer, yukarıdaki izolasyon girdileri (yapım raporu yok, yalnız görev tanımı, kabul kriterleri, kontrol listesi, referanslar, dal kodu, CI) aynen uygulanır. Doğrulama ✓ PASS ve PR CI yeşilse yönetici squash-merge eder ve merge sonrası CI'yı izler (F8 boyunca `skills/validate.md`'nin "validator merge eder" adımının yerine geçer; doğrulama alt ajanı merge etmez, verdict'ini PR yorumu olarak yönetici yazar) (birleştirme yetkisi: proje sahibinin açık sözü, 2026-10-17). FAIL'de düzeltme yeni bir yapım alt ajanına, yeniden doğrulama yeni bir doğrulama alt ajanına verilir. **CI kapısı yöneticide (2026-10-23):** yapım/kapanış/düzeltme alt ajanı push edip biter, dal CI'ını yönetici izler (`skills/task.md` Bitiş Kapısı → "Yönetici düzeni istisnası"). **Soru düzeni:** proje sahibine yalnız çok kritik sorular gider (para, güvenlik, geri dönüşü zor kararlar); kolay kararlar önerisiyle verilir, `(öneriyle kaydedildi — ⚠)` diye işaretlenir ve faz sonunda (F8 Gate Check'ten önce) tek listede gösterilir. Yarım saati aşan adımlarda tek satırlık ara durum verilir; faz sonunda tahmini ve gerçekleşen süre karşılaştırılır.
- **Talimattaki olgu iddiası kaynaklı olur (T172g dersi; proje sahibi kararı 2026-12-09):** Yönetici, yapım, düzeltme ya da doğrulama talimatına "ölçüldü / çalıştı / gerekmedi" gibi bir olgu cümlesi yazarsa yanına kanıt dosyasının yolunu koyar. Kanıtı olmayan cümle "varsayım (ölçülmedi)" diye etiketlenir. Yapım ajanı etiketli varsayımı Adım 4'te doğrulanacak dış varsayım sayar. **Neden:** T172g yapım talimatında kaynaksız "uç Referer olmadan çalıştı" cümlesi vardı; ölçüm bunu göstermiyordu ve hata merge'e kadar taşındı.
- **Validator CI rasyonelizasyon yasağı (T11.2 savunma katmanı):**
  - Validator `Adım 0`'da son 3 main CI run'ını kontrol eder (`gh run list --branch main --limit 3`). Biri bile FAIL ise **HARD STOP**.
  - Task branch CI'sı da Faz 1 Adım 7a'da kontrol edilir. Task branch CI FAIL veya yok ise → finding / BLOCKED.
  - Yasak rasyonelizasyonlar: "lokal temiz, geç", "benim task'ımla ilgisiz kırılma", "önceki task'ın borcu, şimdilik görmezden gel", "sadece docker-publish kırıldı", "küçük değişiklik CI'yi bekleyemez".
  - CI kırılması mevcut task'tan ise → S2 Kırılma finding'i (FAIL).
  - CI kırılması önceki task'ın borcundan ise → BLOCKED (DEPENDENCY_MISMATCH), "önceki task yeşil bırakmadığı için bu task doğrulanamaz".
  - T11.1 retrospektifi: T20 validator'ı main CI T13'ten beri kırmızıyken "lokal temiz" gerekçesiyle PASS verdi. Tekrarlanmamalı — validator'ın kanıt standardı lokal temizlikten yüksektir.
- **Kabul kriteri doğrulama durumları:**
  - `✓ Karşılandı` — kanıtla doğrulandı
  - `✗ Karşılanmadı` — eksik veya hatalı
  - `~ Kısmi` — kısmen karşılandı, detay açıklanır
  - `? Doğrulanamadı` — kanıt yetersiz, doğrulama yapılamadı. **Not:** Bu FAIL değildir. Kalite zayıflığı değil, kanıt eksikliği / doğrulama yetersizliği göstergesidir. Raporda FAIL'den ayrı tutulur. Doğrulanamayan kriter için ek kanıt üretilmesi veya doğrulama yönteminin revize edilmesi gerekir.
- **Kanıt zorunluluğu:** Her kabul kriteri için çalıştırılan komut, test çıktısı ve hangi commit üzerinde bakıldığı belirtilmelidir. Sadece ✓ işareti yetmez, kanıt gerekir.

### 3.4 Task Durumları

Her task şu durumlardan birinde olabilir:

| Durum | Açıklama |
|---|---|
| `⬚ Bekliyor` | Henüz başlanmadı |
| `⏳ Devam ediyor` | Yapım chat'inde aktif |
| `✓ Tamamlandı` | Doğrulama PASS, main'e merge edildi |
| `✗ FAIL` | Doğrulama başarısız, düzeltme bekleniyor |
| `⛔ BLOCKED` | İlerleyemiyor — alt tür belirtilir |

**BLOCKED alt türleri:**

| Alt Tür | Açıklama | Örnek |
|---|---|---|
| `SPEC_GAP` | Doküman yetersiz veya belirsiz, task ilerleyemiyor | Kabul kriteri tanımsız, iş kuralı eksik |
| `DEPENDENCY_MISMATCH` | Önceki task'ın çıktısı yetersiz veya uyumsuz | T03'ün interface'i T05'in ihtiyacını karşılamıyor |
| `PLAN_CORRECTION_REQUIRED` | Task sırası veya tanımı yanlış, plan güncellemesi gerekiyor | Task bağımlılığı eksik tanımlanmış |
| `EXTERNAL_BLOCKER` | Dış bağımlılık (API erişimi, hesap kurulumu vb.) | Steam API key henüz yok |

### 3.5 BLOCKED Akışı

Bir task BLOCKED durumuna düştüğünde:

1. **Kayıt:** Task raporu oluşturulur, neden ve alt tür belirtilir
2. **Etki analizi:** Hangi dokümanlar / task'lar etkileniyor?
3. **Proje sahibine sunulur:** Sorun ve çözüm önerileri ile birlikte
4. **Karar alınır:** Proje sahibi şunlardan birini seçer:
   - Doküman düzeltmesi → ilgili doküman güncellenir, task tekrar başlar
   - Plan güncellemesi → `11_IMPLEMENTATION_PLAN.md` (ya da ilgili `Docs/plan/11_F*.md` faz dosyası) güncellenir
   - Task yeniden tanımlama → kabul kriterleri / bağımlılıklar revize edilir
   - Erteleme → task parklanır, sonraki task'a geçilir (nadiren)
5. **Güncelleme:** Etkilenen dokümanlar ve plan güncellenir
6. **Devam:** Task tekrar sıraya alınır veya bir sonrakine geçilir

**Kritik kural:** Model BLOCKED durumu sessizce geçemez. Dokümanla çelişki, eksik kabul kriteri veya sıra hatası fark edildiğinde **mutlaka** proje sahibine bildirilir. Doğaçlama yapılmaz, varsayımla ilerlenilmez.

### 3.6 Üç Katmanlı Kalite Kapısı

#### Katman 1 — Task Doğrulama (her task sonrası)
- Kabul kriterleri kontrolü (kanıtlı)
- Doküman uyumu kontrolü
- İlgili unit/integration testler
- Build + lint + type check
- **Mini güvenlik kontrolü:**
  - Secret sızıntısı var mı? (API key, private key, connection string kodda mı?)
  - Auth/authorization etkisi var mı? (Yeni endpoint korumasız mı?)
  - Input validation etkisi var mı? (Yeni kullanıcı girdisi sanitize ediliyor mu?)
  - Yeni dış bağımlılık eklendi mi? (Güvenilirliği değerlendirildi mi?)

#### Katman 2 — PR / CI Gate (her merge öncesi)
- GitHub Actions otomatik çalışır:
  - Build (backend + frontend + sidecar'lar)
  - Unit test
  - Integration test
  - Lint / static analysis
  - Docker build doğrulaması
- CI PASS olmadan merge yapılmaz
- Validator PASS olmadan merge yapılmaz

#### Katman 3 — Faz Sonu Gate Check (her faz sonrası)
- Ayrı bir gate check chat'i açılır
- Yapılacaklar:
  1. Tüm fazın testleri çalıştırılır (regresyon dahil)
  2. Önceki fazların testleri tekrar çalıştırılır (S2 kırılma kontrolü)
  3. `docker compose up` ile tüm servisler ayağa kaldırılır (fresh environment)
  4. Traceability matrix "implemented" kolonu kontrol edilir (S3 boşluk taraması)
  5. Migration rehearsal (F1'den itibaren)
  6. `Docs/IMPLEMENTATION_STATUS.md` güncellenir
  7. Faz tag'i atılır: `phase/FX-pass`
- Gate check PASS vermeden sonraki faza geçilmez

### 3.7 Raporlama

- Her task için `Docs/TASK_REPORTS/TXX_REPORT.md` oluşturulur (detaylı rapor).
- Her task sonrası `Docs/IMPLEMENTATION_STATUS.md` güncellenir (özet tablo).
- **Güncelleme sırası kuralı:** `TXX_REPORT.md` finalize edilmeden `IMPLEMENTATION_STATUS.md` güncellenmiş sayılmaz. Önce rapor, sonra status tablosu. Bu kural drift'i önler.
- Rapor şablonu §3.8'de tanımlıdır.
- **Belge başlığı kuralı:** `Docs/` belgesi güncellenirken başlıkta (3. satır) yalnız sürüm + tarih + ≤150 karakterlik tek cümle tutulur: `**Versiyon: vX.Y** | **Bağımlılıklar:** ... | **Son güncelleme:** YYYY-MM-DD — <tek cümle> · Değişiklik geçmişi: [DOC_CHANGELOG.md](DOC_CHANGELOG.md#<belge-çapası>)`. Ayrıntı `Docs/DOC_CHANGELOG.md`'de o belgenin bölümünün en üstüne yazılır. Başlığa "Önceki güncelleme" zinciri EKLENMEZ.
- **`IMPLEMENTATION_STATUS.md` "Son güncelleme":** tek satır (tarih + son görev + durum); ayrıntı rapora yazılır, değiştirilen eski satır `Docs/STATUS_CHANGELOG.md`'nin en üstüne taşınır.

### 3.8 Task Rapor Şablonu

```markdown
# TXX — [Task Adı]

**Faz:** FX | **Durum:** ✓ Tamamlandı / ✗ FAIL / ⛔ BLOCKED | **Tarih:** YYYY-MM-DD

---

## Yapılan İşler
- [Ne implement edildi, kısa maddeler]

## Etkilenen Modüller / Dosyalar
- [Değişen/oluşturulan dosyaların listesi]

## Kabul Kriterleri Kontrolü
| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | [Kriter metni] | ✓ / ✗ / ~ / ? | [Komut, test çıktısı, veya referans] |

## Test Sonuçları
| Tür | Sonuç | Detay |
|---|---|---|
| Unit | ✓ X/X passed | [komut + çıktı özeti] |
| Integration | ✓ X/X passed | [komut + çıktı özeti] |

## Doğrulama
| Alan | Sonuç |
|---|---|
| Doğrulama durumu | ✓ PASS / ✗ FAIL / ⛔ BLOCKED |
| Bulgu sayısı | 0 |
| Düzeltme gerekli mi | Hayır |

## Gerçek Uç
- Gerçek uç: [kanıt dosyası yolu — zaman, HEAD/imaj, cevap kodu, beklenen veri] / [yok — dış istek atan kod değişmedi] (`skills/task.md` Adım 4)

## Altyapı Değişiklikleri
- Migration: [Var/Yok — varsa açıklama]
- Config/env değişikliği: [Var/Yok — varsa açıklama]
- Docker değişikliği: [Var/Yok — varsa açıklama]

## Commit & PR
- Branch: `task/TXX-aciklama`
- Commit: `hash` — mesaj
- PR: #XX
- CI: ✓ PASS / ✗ FAIL

## Known Limitations / Follow-up
- [Bilinen kısıtlamalar veya gelecekte ele alınacak konular]

## Notlar
- [Varsa özel durumlar, kararlar, sapmalar]
```

### 3.9 BLOCKED Task Rapor Şablonu

```markdown
# TXX — [Task Adı]

**Faz:** FX | **Durum:** ⛔ BLOCKED | **Tarih:** YYYY-MM-DD

---

## BLOCKED Bilgisi
- **Alt tür:** SPEC_GAP / DEPENDENCY_MISMATCH / PLAN_CORRECTION_REQUIRED / EXTERNAL_BLOCKER
- **Neden:** [Detaylı açıklama]
- **Etkilenen dokümanlar:** [Liste]
- **Etkilenen task'lar:** [Liste]

## Çözüm Önerileri
1. [Öneri 1]
2. [Öneri 2]

## Proje Sahibi Kararı
- **Karar:** [Henüz alınmadı / Doküman düzeltmesi / Plan güncellemesi / ...]
- **Tarih:** YYYY-MM-DD

## Notlar
- [Varsa ek bağlam]
```

---

## 4. Kod Yazım Kuralları

- Dokümanlar (02-10) source of truth'tur. Kod dokümanla çelişmez.
- Çelişki fark edilirse sessizce kod yazılmaz; önce proje sahibine bildirilir.
- Enum değerleri, status isimleri, hata kodları 06 ve 07 ile birebir tutarlı olmalıdır.
- Test beklentileri her task'ın tanımında belirtilmiştir.
- Detaylı kod standartları `09_CODING_GUIDELINES.md`'de tanımlıdır.

---

## 5. Yapısal Değişikliklerde Tam Çözüm Sun

- Bir taşıma, refactor veya yapısal değişiklik önerirken sadece "ne yapılacak"ı değil, "bunun sonucunda başka ne değişmeli" sorusunu da ilk seferde yanıtla.
- Kontrol listesi:
  1. Bu değişiklik sonucunda gereksiz kalacak dosya veya bölüm var mı?
  2. Etkilenen referanslar (CLAUDE.md, CONTEXT.md vb.) var mı?
  3. Önerilen ara çözüm (index dosyası, placeholder) gerçekten gerekli mi, yoksa temiz çözüm daha mı basit?
  4. Yeni oluşturulan şeyin keşfedilebilirlik ve kullanım yolu tanımlı mı?
- Kullanıcıyı yarım çözüme yönlendirme — tam çözümü ilk seferde sun.

---

## 6. Süreç Tıkanmasını Engelle

- Bu projenin en kritik kuralı: süreç tıkanmasına izin verme.
- Bir konuda karar alınamıyorsa detayı ileriye bırak ama "olacak mı olmayacak mı" kararını şimdi al.
- Belirsiz bırakılan sadece detay olabilir, varlık kararı değil.
- Tıkanan task'ı daha küçük parçalara böl.
- Dokümanla çelişki veya eksiklik fark edildiğinde BLOCKED akışını başlat (§3.5). Sessizce doğaçlama yapma.

---

## 7. Doküman Yönetimi

- Kod yazarken dokümanlarla tutarlılığı kontrol et.
- İki farklı dosyada aynı kural farklı anlatılmamalı.
- "Muhtemelen", "belki" gibi belirsiz ifadeler kullanma — net kararlar yaz.
- Implementation sırasında doküman güncellemesi gerekirse proje sahibinden onay al.

---

## 8. Dil ve Anlatım

- Dokümanlar ve tartışmalar Türkçe.
- Teknik terimler İngilizce kalabilir.
- Kod ve kod yorumları İngilizce.

### 8.1 Sohbet yanıtları sade dille yazılır — İSTİSNASIZ

Bu kural üç kez ayrı ayrı istendi (2026-08-09, 2026-08-28, 2026-09-04) ve üçüncüsünde *"asla atlama"* diye pekiştirildi. Ayrıntılı gerekçe ve geçmiş: [`.claude/memory/feedback_plain_language.md`](memory/feedback_plain_language.md).

- **Sonucu önce söyle**, gerekçeyi sonra.
- **Kısa cümle** — bir cümlede tek fikir.
- **Terimi çevir** — İngilizce terimin Türkçesini ilk geçtiğinde yaz.
- **Rakamı hesabıyla göster** — "~2 dolar" yetmez, hangi çarpımdan çıktığını göster.
- **Kod adını serpme** — dosya/fonksiyon adı yalnız oraya bakılacaksa, cümlede en fazla bir tane.
- **Tabloyu az kullan** — gerçek karşılaştırma varsa tablo, anlatı varsa düz cümle.
- **Tek cümlelik soruyla kapat** — "ne yapmamı istersin?"

**Kontrol:** Göndermeden önce sor — *"bu alanda çalışmayan biri okusa anlar mıydı?"* Anlamazsa yeniden yaz.

**Kapsam:** Yalnız sohbet yanıtları. `Docs/*.md`, task raporları, commit mesajları ve PR gövdeleri teknik ve ayrıntılı kalır.

---

## 9. Skill'ler

### Implementation Skill'leri
- `/task TXX` — Yapım chat'i başlatır. Task tanımını okur, bağımlılık kontrol eder, branch açar, kodu yazar, rapor taslağı hazırlar. Proje sahibi "T01 yap" veya "task T01" dediğinde çalıştır.
- `/validate TXX` — Doğrulama chat'i başlatır. Bağımsız spec conformance review yapar. Yapım raporunu görmeden başlar, kanıt bazlı verdict verir. Proje sahibi "T01 doğrula" veya "validate T01" dediğinde çalıştır.
- `/gate-check FX` — Faz sonu doğrulama. Regresyon, build, docker, traceability, migration kontrolü yapar. Proje sahibi "F0 gate check" dediğinde çalıştır.

### Genel Skill'ler
- `/checkpoint` — Aşama doğrulama ve tutarsızlık taraması yapar.
- `/handoff` — Chat geçişi. Memory, status tracker, tutarsızlık kontrolü ve temiz geçiş sağlar.
- `/deep-review` — 8 katmanlı doküman kalite ve tutarlılık analizi yapar.
- `/audit` — Envanter bazlı sistematik doküman denetimi yapar.
- `/gpt-cross-review` — Dokümanı GPT o3'e gönderir, Claude bulguları bağımsız değerlendirir.
- `/gorus <konu>` — Anlık ikinci görüş: konuya göre soruyu hazırlar, **proje sahibinin onayıyla** ChatGPT'ye gönderir, cevabı birebir sunar ve **durur**. Ne yapılacağına sahibi karar verir. Cross-review'la karıştırma — o doküman turu, bu tek sorunun tek atışlık görüşü.

---

## 10. Metodoloji

- `Docs/00_PROJECT_METHODOLOGY.md` dosyasına sadık kal.
- Bir aşama tamamlandığında metodolojinin "Öğrenimler" bölümünü güncelle.
- `Docs/IMPLEMENTATION_STATUS.md` dosyasını her task tamamlandığında güncelle.
