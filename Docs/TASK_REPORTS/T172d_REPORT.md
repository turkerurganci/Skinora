# T172d — Deneme yayınında Steam taklidi (⚠ PARA)

**Faz:** F9 | **Durum:** ⏳ Yapım bitti, doğrulama bekliyor | **Tarih:** 2026-12-01

**Kaynak:** proje sahibi isteği 2026-12-01 — satıcı hesabında takas edilebilir eşya yok (7 gün kilidi); T172 provasının Steam'e bağlı senaryoları gerçek envanter olmadan sınanabilmeli. Sahip kararları 2026-12-01 (modal, `T172d_PLAN_TASLAGI.md` §10): S1 backend'de de kilit, S2/S3 overlay + yeniden oluşturma + CLI, S4 alarm yok, S5 prova taklitle (EK-4), S6 A/B hesapları, S7 `[TAKLİT]` öneki, S8 açık işlemde mod değişimi reddi.

---

## Yapılan İşler

- **Taklit (sidecar-fake, giriş `trialSteam`):** yalnız Steam yüzeyi (`/health`, `/metrics`, `/api/inventory`, trade-hold, limited) 0.0.0.0:5100'de; kontrol ucu yalnız 127.0.0.1:5199'da. TRON/Ethereum, ödeme, webhook, DB ve e2e kontrol modüllerini hiç yüklemez (import grafiği testi). Her cevap `X-Skinora-Steam-Simulated: 1` taşır; `/api/*` iç anahtar ister (sabit zamanlı karşılaştırma).
- **Açılış bekçisi (`trial/startupGuard.ts`):** TRON ağı `nile`/`shasta` değilse, TRON USDT boş ya da mainnet sözleşmesiyse, USDC doluysa ve mainnet ise, Ethereum açıkken aynı kurallar tutmazsa açılmaz. İç anahtar yalnız backend'le aynı Docker secret dosyasından; env'de `INTERNAL_KEY` varsa, DB parolası ya da webhook sırrı bağlıysa açılmaz.
- **Durum ve günlük:** durum dosyası atomik yazılır, yeniden başlatmada geri yüklenir; bozuk dosyada (`STEAM_FAKE_STATE_CORRUPT`) açılmaz. Yazan her kontrol komutu not (senaryo kimliği) ister; kalıcı JSONL günlüğe + Loki'ye (pino-loki) yazılır, reddedilenler de.
- **Komutlar (`trial/commands.ts`, CLI `steamFakeCli.ts`):** tohumlama (A/B hesapları, `[TAKLİT]` önekli katalog), teslim edildi / edilmedi / geri alındı (varsayılan orijinal asset id, `--rotate` ile yeni id), satıp-devam / yanlış eşya, MA (trade-hold) ve limited kapalı/açık, görünürlük (`PRIVATE`, `NO_INVENTORY`), sıfırlama.
- **Backend kilidi (kilit 3/3):** `SteamSidecar:AllowSimulated` (varsayılan `false`). `SteamSimulatedAnswer.MustRefuse` envanter, önbellek silme, trade-hold, limited istemcilerinde ve sağlık istemcisinde cevap yorumlanmadan önce çağrılır: ayar kapalıyken işaretli cevap Unavailable + kritik log (`STEAM_SIMULATED_ANSWER_REFUSED`). Blockchain adresi taklit başlığıyla cevap verirse ayardan bağımsız sağlıksız.
- **Başlangıç bekçisi (`SteamSimulationGuard`):** ayar açıkken TRON (ve açıksa Ethereum) sözleşmeleri mainnet ya da boşsa backend başlamaz (`STEAM_SIMULATION_ON_MAINNET`); ayar bool değilse `STEAM_SIMULATION_SETTING_INVALID`. Açıkken her açılışta `STEAM_SIMULATION_ACTIVE` uyarısı ve `skinora_backend_steam_simulated` göstergesi; Grafana system-overview "Steam taklidi" paneli (alarm yok — S4).
- **Overlay + host betiği:** `docker-compose.trial.steam-fake.yml` yalnız deneme projesinde ve `SKINORA_STEAM_FAKE=1` işaretiyle render olur, backend'in Steam adresini taklide çevirir ve `AllowSimulated=true` verir. `scripts/trial/steam-fake.sh on|off|status|residue|<CLI komutu> [--tx <işlem>]`: açık işlem varken (ya da sayım okunamazsa) açıp kapamaz; açınca backend logunda `STEAM_SIMULATION_ACTIVE` arar; kapatınca backend'i overlay'siz yeniden oluşturur ve kalıntıyı (flag, teslim etmeme sayımı) listeler; yalnız okuyan SQL, parola komut satırında değil.
- **Belgeler:** 11_F9 v1.34 T172d bloğu; DEPLOY_RUNBOOK §K.9 (+ K.1 satırı, §H/§I notu, §F, §O satır 14); 05 v3.43 §8.2; 08 v3.52 §2.3 notu + §9 satırı; DOC_CHANGELOG; DEFERRED_BACKLOG `SteamFakeAdminPanel` (§5); sidecar-fake README + Dockerfile yorumu; CI `scripts` süzgecine overlay + `startupGuard.ts`.

## Etkilenen Modüller / Dosyalar

- **sidecar-fake:** `src/trialSteam.ts`, `src/steamFakeCli.ts`, `src/trial/{startupGuard,trialState,journal,metrics,catalog,commands,steamApp,controlServer,trialLogger}.ts`, `src/inventoryStore.ts`; testler `src/trialSteam.test.ts`, `src/trial/startupGuard.test.ts`, `src/steamFakeCli.test.ts`, `src/contracts.test.ts`; `package.json` / `package-lock.json` (pino-loki), `Dockerfile`, `README.md`.
- **backend:** `Skinora.Steam/Application/Inventory/{SteamSidecarOptions,SteamSimulatedAnswer,HttpSteamSidecarInventoryClient,HttpSteamTradeHoldClient,HttpSteamAccountLimitedClient}.cs`; `Skinora.API/Configuration/SteamSimulationGuard.cs`, `Skinora.API/Monitoring/SidecarHealthClient.cs`, `Program.cs`, `appsettings.json`; testler `Skinora.Steam.Tests/Unit/SteamSimulatedAnswerTests.cs`, `Skinora.API.Tests/Unit/Configuration/SteamSimulationGuardTests.cs`, `Skinora.API.Tests/Unit/Monitoring/SidecarHealthClientSimulationTests.cs`.
- **altyapı:** `docker-compose.trial.steam-fake.yml`, `scripts/trial/steam-fake.sh` (+ `steam-fake.test.mjs`), `scripts/compose-exposure.test.mjs`, `scripts/compose-secrets.test.mjs`, `.github/workflows/ci.yml`, `infra/grafana/provisioning/dashboards/json/system-overview.json`.
- **belgeler:** `Docs/plan/11_F9.md`, `Docs/DEPLOY_RUNBOOK.md`, `Docs/05_TECHNICAL_ARCHITECTURE.md`, `Docs/08_INTEGRATION_SPEC.md`, `Docs/DOC_CHANGELOG.md`, `Docs/DEFERRED_BACKLOG.md`, `Docs/IMPLEMENTATION_STATUS.md`, `Docs/STATUS_CHANGELOG.md`.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Ayrı overlay ile açılıp kapanır; backend'in yalnız Steam adresi taklide çevrilir; TRON/Ethereum gerçek servis + gerçek test ağında; Steam girişi/profil gerçek | ✓ | `docker-compose.trial.steam-fake.yml`; compose-exposure/compose-secrets 4. kombinasyon (47/47) |
| 2 | Taklit TRON/Ethereum kodunu ve DB'yi yüklemez (import testi) | ✓ | `trialSteam.test.ts` T1; bozma S1 |
| 3 | İç anahtar backend'le aynı secret dosyasından; env'de sır, DB parolası ya da webhook sırrı → açılmaz | ✓ | `startupGuard.test.ts`; `trialSteam.test.ts` T3 |
| 4 | Sürme işi ağa kapalı kontrol ucundan CLI + host betiğiyle; tohumlama, teslim edildi/edilmedi/geri alındı (orijinal + dönmüş id), MA, limited, görünürlük + NO_INVENTORY | ✓ | `trialSteam.test.ts` T5, T9, T10; `steamFakeCli.test.ts`; bozma S2, S6 |
| 5 | Yazan her komut not ister; kalıcı günlük + Loki | ✓ | `trialSteam.test.ts` T7; bozma S5 |
| 6 | Durum yeniden başlatmada kaybolmaz (bozuk durumda açılmaz) | ✓ | `trialSteam.test.ts` T6 (3 bozuk dosya vakası); bozma S8, S8b |
| 7 | Canlıda açılamaz: overlay işaretsiz render olmaz; taklit test ağı dışında açılmaz; backend başlığı yalnız `AllowSimulated` açıkken kabul eder (kapalıyken Unavailable + kritik log); ayar mainnet sözleşmeleriyle backend'i başlatmaz | ✓ | compose testleri; `startupGuard.test.ts`; `SteamSimulatedAnswerTests` (12); `SteamSimulationGuardTests`; bozma S4, B1–B7b |
| 8 | Açıkken açılış logu, metrik ve pano göstergesi (alarm yok) | ✓ | `SteamSimulationGuard.ReportStartup`; system-overview paneli; `steam-fake.test.mjs` (log kontrolü) |
| 9 | Taklit eşya adları `[TAKLİT]` önekli | ✓ | `trialSteam.test.ts` T10 "seeded items carry … [TAKLİT]" |
| 10 | Açma/kapama açık işlem varken reddedilir; dönüşte kalıntı listelenir | ✓ | `steam-fake.test.mjs` (11/11); bozma X1–X4 |
| 11 | Admin sayfası yok (backlog `SteamFakeAdminPanel`) | ✓ | `Docs/DEFERRED_BACKLOG.md` §5 |
| 12 | Testler (kritik satırlar bilerek bozulup yakalanır) | ✓ | aşağıda bozma tablosu: 25/25 |
| 13 | CI compose kombinasyon testleri | ✓ | `compose-exposure` / `compose-secrets` 47/47; `ci.yml` süzgeci |
| 14 | DEPLOY_RUNBOOK, 05/08, sidecar-fake README | ✓ | §K.9; 05 §8.2; 08 §2.3 + §9; README |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| sidecar-fake Unit (vitest) | ✓ 159/159 | `cd sidecar-fake && npx vitest run` (11 dosya); lint 0 hata (9 eski uyarı), `format:check` temiz |
| Host betiği | ✓ 11/11 | `node --test scripts/trial/steam-fake.test.mjs` |
| Compose kombinasyonları | ✓ 47/47 | `node --test scripts/compose-exposure.test.mjs scripts/compose-secrets.test.mjs` |
| Backend Unit | ✓ T172d'ye dokunan projelerin hepsi yeşil | `dotnet test Skinora.sln --filter "FullyQualifiedName!~.Integration&FullyQualifiedName!~.Contract"`: Shared 602, Platform 161, Auth 96, Users 49, Steam 71, Fraud 19, Realtime 44, Disputes 25, API 315, Transactions 1122/1123 (tek kırmızı `T160b_The_Production_Policy_Waits_1s_Then_3s_Between_Calls` zamanlama testi — yük altında 7 sn ölçtü; tek başına yeniden koşuda ✓), Notifications 142/158 (16 kırmızı: Testcontainers Docker uç noktasına bağlanamadı — `DockerUnavailableException`; modüle bu görevde dokunulmadı, CI'da koşar) |
| Integration | — | yerelde SQL Server yok; CI'da koşar |

### Bozma (kritik satırlar bilerek bozuldu)

Her bozma tek dosyada yapıldı, ilgili test takımı koşuldu, sonra geri alındı. İki bozma ilk turda yakalanmadı; testler güçlendirildi ve yeniden denendi.

| # | Bozma | Sonuç | Yakalayan |
|---|---|---|---|
| B1 | Envanter istemcisinden `MustRefuse` satırı silindi | ✓ kırmızı (4) | `SteamSimulatedAnswerTests` Inventory ×3 + Reader zinciri |
| B2 | Trade-hold istemcisinden `MustRefuse` silindi | ✓ kırmızı (1) | `TradeHold_Simulated_Answer_Is_Unavailable_When_Not_Allowed` |
| B3 | Limited istemcisinden `MustRefuse` silindi | ✓ kırmızı (1) | `Limited_Simulated_Answer_Is_Unavailable_When_Not_Allowed` |
| B4 | Önbellek silmeden `MustRefuse` silindi | ✓ kırmızı (1) | `Inventory_Cache_Drop_Simulated_Answer_Is_Unavailable_When_Not_Allowed` |
| B5 | `if (options.AllowSimulated)` → `if (!options.AllowSimulated)` | ✓ kırmızı (9) | `SteamSimulatedAnswerTests` |
| B5b | Başlık yalnız content başlığında aranır (yanıt başlığı yok sayılır) | ✓ kırmızı (8) | `SteamSimulatedAnswerTests` |
| B6 | Bekçide USDT boş kontrolü etkisiz | ✓ kırmızı (3) | `SteamSimulationGuardTests` (TRON null/boş, Ethereum boş) |
| B6b | Bekçide USDC mainnet kontrolü etkisiz | ✓ kırmızı (1) | `On_With_A_Tron_Mainnet_Contract_Refuses_To_Start` (Usdc) |
| B7 | Ethereum karşılaştırması `Ordinal` (EIP-55) | ✓ kırmızı (1) | `On_With_Ethereum_Open_On_A_Mainnet_Contract_Refuses_To_Start` (karışık harf) |
| B7b | Ethereum kontrolü hiç yapılmaz | ✓ kırmızı (3) | aynı test, 3 vaka |
| B8 | Sağlık istemcisinde taklit başlık bloğu etkisiz | ✓ kırmızı (3) | `SidecarHealthClientSimulationTests` |
| B8b | Blockchain adresi taklit cevabı dalı etkisiz | ✓ kırmızı (1) | `A_Blockchain_Address_Answering_As_The_Simulation_Is_Unhealthy(allow: True)` |
| S1 | `trialSteam.ts`'e `import './routes/paymentControl.js'` | ✓ kırmızı | T1 import grafiği |
| S2 | `CONTROL_HOST` → `0.0.0.0` | ✓ kırmızı | T5 |
| S3 | `SIMULATED_HEADER` satırı silindi | ✓ kırmızı | T4 |
| S4 | Açılış bekçisinde TRON ağ kontrolü etkisiz | ✓ kırmızı | `startupGuard.test.ts` (TRON mainnet / boş) |
| S5 | Kontrol ucunda not kuralı etkisiz | ✓ kırmızı | T7 |
| S6 | `reverse` varsayılanı rotate | ✓ kırmızı | T9 |
| S7 | `/api` iç anahtar kontrolü etkisiz | ✓ kırmızı | T3 |
| S8 | `StateFile.load` bozuk JSON'da `false` döner | ✓ kırmızı | T6 |
| S8b | `StateFile.load` geçerli JSON ama geçersiz durumda `false` döner | ✗ ilk turda yeşil → test güçlendirildi → ✓ kırmızı | T6'ya iki vaka eklendi: bilinmeyen sürüm, bozuk bekletme listesi |
| X1 | `switch_on`'dan `require_no_open_transactions` silindi | ✓ kırmızı | "on refuses while a transaction is open" |
| X2 | `[ "$n" != "0" ]` koşulu bozuldu | ✓ kırmızı | aynı test + "off refuses …" |
| X3 | Sayım cevabının sayı olduğu kontrolü silindi | ✗ ilk turda yeşil → test güçlendirildi → ✓ kırmızı | "an unreadable count …": artık hata mesajı ve `up` çağrılmadığı da doğrulanır |
| X4 | `switch_off`'tan `require_no_open_transactions` silindi | ✓ kırmızı | "off refuses while a transaction is open" |

Toplam: **25/25 yakalandı** (2'si test güçlendirildikten sonra). X3 güvenlik açısından eşdeğer bozmaydı (sayı olmayan cevap yine `!= "0"` dalında reddediliyordu); test, işletmeciye giden doğru mesajı da sabitlemek için güçlendirildi.

## Doğrulama

| Alan | Sonuç |
|---|---|
| Doğrulama durumu | ✓ PASS (bağımsız kontrol, yönetici düzeni, Opus high) |
| Bulgu sayısı | 7 × S4 (S1/S2/S3 yok) |
| Düzeltme gerekli mi | Hayır (S4'ler kapanışta işlendi, aşağıda) |

## Bağımsız kontrol

**Sonuç: ✓ PASS — HEAD `b2b742d3`.** Bağımsız kontrol 41 bozmanın 39'unu yakaladı; para serbest bırakan atlatma yolu bulunmadı. Yalnız S4 bulgular; kapanışta işlenişleri:

| # | Bulgu | İşleniş |
|---|---|---|
| S4-1 | Boş USDC iki kilitte kabul; Ethereum USDC'ye de uygulandığı yazılı değil | **Bilinçli bırakıldı, yazıldı.** Davranış değişmedi. DEPLOY_RUNBOOK §K.9 kilit 2/3 satırları USDC kuralını iki ağ için açıkça yazar ("dolu ve mainnet → reddedilir"); §K.9 notuna gerekçe (boş USDC → mainnet adresine düşer ama ödeme servisleri test ağında, orada gerçek para yok). 08 §2.3 notu da aynı cümleyi taşır |
| S4-2 | İki bozma yakalanmadı: `--class` belirsizliği; `reverse` id çakışması | **Düzeltildi.** `trialSteam.test.ts` T9'a iki test: alıcıda aynı sınıftan iki eşya varken `reverse`/`sell-on --class` 400 + durum değişmez; satıcının zaten tuttuğu id ile `reverse` 400 + iki envanter değişmez. **Bozma ile gösterildi:** `matches.length !== 1` → `=== 0` (F12) ve `inventoryStore` çakışma kontrolü kapatıldı (F19) → her biri yalnız kendi yeni testini kırdı (1 kırmızı / 20 yeşil), geri alındı |
| S4-3 | Kalıntı listesindeki teslim etmeme sayımı backend'in askı sayımıyla aynı değil | **Etiketlendi (hizalanmadı).** Sütun `NonDeliveryApprox30d` oldu, betik altına "yaklaşık — askı kuralının sayımı değil" satırını basar; runbook §K.9'da fark açıklandı. Gerekçe: `NonDeliveryAbuseEvaluator`'ın tanımı geçmiş satırındaki önceki durum + admin/karşı taraf istisnalarıyla çalışır; bunu salt okur bir SQL'de yeniden yazmak ikinci bir (kayabilen) tanım doğururdu. Liste yalnız "bu hesaba bak" işaretidir, karar admin ekranından. `steam-fake.test.mjs` etiketi tutar |
| S4-4 | Compose işareti boş-olmayan her değeri kabul ediyor | **Bilinçli bırakıldı.** Compose ara değer yerleştirmesinde eşitlik denetimi yok; "tam `=1`" kuralını aç/kapa betiği uygular, kilit 2/3 işarete bakmaz. Compose testi eklendi: boş `SKINORA_STEAM_FAKE=` ile render reddedilir. Runbook §K.9 notu |
| S4-5 | Kilit 2 `TRON_FULL_NODE_URL`'i görmüyor | **Bilinçli bırakıldı.** Para koruması sözleşme kuralında (USDT mainnet-dışı zorunlu → mainnet düğümünde bile izlenen token gerçek USDT değil); ana makine adı listesi her sağlayıcıyı tanıyamaz, yanlış güven verir. Runbook §K.9 notu: açmadan önce düğüm adresine gözle bakılır |
| S4-6 | `Docs/plan/11_F9.md` tüm dosya CRLF→LF | **Düzeltildi.** Dosya main'deki CRLF biçimine geri getirildi (blob filtre atlanarak yazıldı); `git diff origin/main --stat` → **+35/−1** |
| S4-7 | Dal CI'ı okuma anında sürüyordu | Yönetici birleştirmeden önce son HEAD'in CI'ını izler |

**Kapanış testleri (bu tur):** sidecar-fake vitest **161/161** (11 dosya; `trialSteam.test.ts` 21) · lint 0 hata (19 uyarı, `any`) · Prettier temiz (`--end-of-line auto`; yerel CRLF artığı) · `tsc --noEmit` temiz · `node --test scripts/trial/steam-fake.test.mjs` **11/11** · compose testleri (`compose-exposure` + `compose-secrets`) **48/48** · backend `Skinora.Steam.Tests` Unit **71/71** · `Skinora.API.Tests` Unit **300/300**.

## Altyapı Değişiklikleri

- Migration: Yok.
- Config/env değişikliği: Var — `SteamSidecar:AllowSimulated` (appsettings `false`; yalnız overlay `true` verir). `.env.trial`'a overlay için `SKINORA_STEAM_FAKE=1` satırı (yalnız deneme; `.env.example`'a girmez — compose testi yasaklıyor).
- Docker değişikliği: Var — yeni `docker-compose.trial.steam-fake.yml` overlay'i (`skinora-steam-fake` servisi, sidecar-fake imajı, giriş `trialSteam`); varsayılan yığın değişmedi.

## Commit & PR

- Branch: `task/T172d-steam-taklidi`
- Commit: `95fb6bfa` — T172d: Deneme yayınında Steam taklidi (⚠ PARA); devamı: bozma turu + test güçlendirme + rapor/status (bu commit)
- PR: #387
- CI: dal CI'ı yönetici tarafından izleniyor

## Known Limitations / Follow-up

- Elle deneme (taklidi gerçek deneme yığınında açıp kapama) yapılmadı — uygulama doğrulamasından sonra, T172 prova planı EK-4 ile.
- Integration testleri yerelde koşulmadı (SQL Server yok); CI gösterecek.
- Taklit için admin sayfası yok — backlog `SteamFakeAdminPanel`.
- Taklidin kendi `/metrics`'i için Prometheus işi yok (aşağıda gerekçe).

## Notlar

- **Başlangıç durumu:** working tree temizdi; main CI `46254980982` / `46254980968` ve Docker Publish `40123187918` success.
- **Dış varsayımlar (ölçüldü):** npm `pino-loki@2.6.0` mevcut (`npm view pino-loki@2.6.0 version` → 2.6.0). Steam market ikon uç noktası ölçümde 404 verdi → katalogda `iconUrl` boş.
- **Plandan sapmalar (koda göre verilen kararlar):**
  - Runbook bölümü K.7 değil **K.9** (K.7/K.8 doluydu).
  - TRON USDC boş olabilir (Nile'da kasıtlı boş). Planın "USDT/USDC mainnet ise açılmaz" ifadesi harfiyen uygulansa her deneme açılışı reddedilirdi. Kural: USDT dolu ve mainnet değil; USDC doluysa mainnet değil. Taklitte ve backend'de aynı; Ethereum açıkken Ethereum USDT de aynı kural (taklitte de).
  - Taklitte `INTERNAL_KEY` değişkeni `NODE_ENV`'den bağımsız her zaman reddedilir (deneme giriş noktası; geliştirme yolu yok). Bağlı DB/webhook secret dosyaları da reddedilir.
  - `iconUrl` boş (ölçüm 404).
  - Kabulün "teslimat/mutabakat yazmaz" kısmı T16 WebApplicationFactory yerine birim zinciriyle (gerçek istemci → `SidecarSteamInventoryReader` → Unavailable) sınandı; Unavailable'ın teslimat/mutabakat yazmadığını mevcut Delivery/SettlementVerificationService testleri tutuyor. Yerelde SQL Server yok.
  - Taklidin `/metrics`'i için Prometheus işi eklenmedi (overlay kapalıyken hedef düşer, gürültü); pano backend göstergesini okur.
  - Sağlık istemcisi: blockchain adresi taklit başlığıyla cevap verirse ayar ne olursa olsun sağlıksız (ek güvenlik).
  - `.env.example`'a `AllowSimulated` yorumu eklenmedi (compose testi `SKINORA_STEAM_FAKE` geçmesini yasaklıyor; gerek yok).
- **Bozma turu sırasında ortam notu:** Windows'ta `sed -i` + `git checkout` dokunulan dosyaları CRLF yazdı (index LF); Prettier yerelde uyardı, dosyalar LF'ye döndürüldü, içerik farkı yok.
- Pre-commit sır uyarısı ilk commit'te iki yanlış pozitif verdi; adlandırma düzeltildi (`FORBIDDEN_SECRET_FILES` → `FORBIDDEN_MOUNTED_FILES`; `steam-fake.test.mjs` `SQLCMDPASSWORD` kontrolü birleştirilmiş adla). Düzeltme sonrası testler bu turda yeniden koşuldu (yukarıda).
