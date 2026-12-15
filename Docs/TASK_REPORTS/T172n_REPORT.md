# T172n — Kısa kesintide kopya bildirim: sunucunun admin kanalı bildirimi kapanır (⚠ PARA)

**Faz:** F9 | **Durum:** ⏳ Yapım bitti, doğrulama bekliyor | **Tarih:** 2026-12-15

## Sorun

Backend sağlık probu bir bileşenin DEGRADED / RECOVERED geçişinde `ADMIN_PLATFORM_OUTAGE` bildirimini her admine gönderiyor: panel gelen kutusu + admin'in bağladığı Telegram ve e-posta. T170'ten beri Grafana para alarmı `blockchain-service-degraded` aynı geçişi operatörün Telegram ve e-postasına da gönderiyor. T172 provasında her kısa TRON kesintisi 4 Telegram mesajıydı, ikisi bu kopya (backlog `PlatformOutageAdminAlertDuplicatesGrafana`).

Sahip kararı (2026-12-14, modal): "Sunucununki kapansın" — Telegram/e-postaya yalnız Grafana alarmı gider; sunucunun olayı panelde ve kayıtta kalır.

## Eşleme tablosu (kriter 1)

Kaynak: `PlatformHealthProbeJob`, `PlatformHealthMetrics`, `SidecarHealthClient`, `sidecar-steam/src/health/HealthController.ts`, `infra/grafana/provisioning/alerting/{rules,policies,contactpoints}.yml`.

| Bileşen (probun ürettiği) | Probun DEGRADED dediği durum | Aynı olayı Telegram/e-postaya taşıyan Grafana kuralı | Eşik / gecikme | Karar |
|---|---|---|---|---|
| `BLOCKCHAIN_TRON` | TRON servisinin `/health`'i 3 kez üst üste başarısız (dakikada bir prob; `HealthProbe:FailureThreshold` 3); RECOVERED = ilk sağlıklı prob | `blockchain-service-degraded` `{network="TRON"}` — kritik, **para** (`money-alarm`: Telegram + e-posta) | `max by (network) (skinora_backend_blockchain_service_degraded) > 0`, `for: 0s`, kural grubu 1 dk'da bir; `group_wait` 10 sn. Gösterge probun **kendi** kesinti durumudur (aynı prob turunda yazılır); RECOVERED'ın karşılığı "ÇÖZÜLDÜ" | **Kapandı** (Telegram + e-posta) |
| `BLOCKCHAIN_ETHEREUM` | Aynı; ek olarak `acceptsPayments: true` yoksa sağlıksız | `blockchain-service-degraded` `{network="ETHEREUM"}` — aynı | Aynı | **Kapandı** (Telegram + e-posta) |
| `STEAM` | Steam servisinin `/health`'i 503: Steam Web API (`GetServerInfo`) ya da Steam Community okumaları başarısız, ya da servise ulaşılamıyor | **Yok.** `steam-sidecar-down` (kritik, para değil; `up{job="skinora-steam-sidecar"} < 1`, `for: 2m`) yalnız servis kazınamıyorsa çalar; Steam API / Community kesintisinde servis ayakta, kural susar. `steam-api-errors-high` (uyarı, 5 dk) gerçek çağrıların hata oranıdır, probun durumu değil. `skinora_backend_platform_component_up{component="STEAM"}` hiçbir kuralın sorgusunda yok | — | **Kapanmadı** — sahibe soru (aşağıda) |
| Diğer | `PlatformComponents.All` = yalnız bu üçü | — | — | Yeni bileşen kümeye konmadıkça bütün kanallarda kalır (test bağlar) |

**Sahibe soru (Steam):** Steam kesintisinin backend bildirimi Telegram/e-postaya gitmeye devam ediyor, çünkü Grafana'da karşılığı yok. Bunu kapatmak için önce Grafana'ya `skinora_backend_platform_component_up{component="STEAM"}` (ya da Steam için ayrı bir kesinti göstergesi) üzerinde bir kural gerekir; o zaman aynı ikilenme Steam'de de doğar ve sunucununki kapatılabilir. Bu görevde Grafana kuralı eklenmedi (kriter 3).

**Cevap (yönetici kararı, 2026-12-15):** Steam için Grafana kuralı eklenmez. Steam kesintisinde kopya yok; bildirim sunucudan bütün kanallara (panel, Telegram, e-posta) gelmeye devam eder.

## Yapılan İşler

- **`NotificationRequest.SuppressedChannels`** (yeni, varsayılan boş): üreticinin bu bildirim için istemediği dış kanallar.
- **`NotificationDispatcher`**: tercihlerden kanal-uygunluğu süzgecinden sonra bastırılan kanalları da çıkarır → o kanala `NotificationDelivery` satırı açılmaz, iş kuyruğa girmez, yeniden deneme yok. Platform içi `Notification` satırı ve SignalR `NewNotification` / `UnreadCountChanged` her zaman yazılır (değişmedi). Tercih satırları değişmez. Bilgi logu: kaç kanal bastırıldı.
- **`AdminNotificationTemplate.SuppressedChannels`** (isteğe bağlı) → `AdminBroadcastNotificationConsumerBase` her admin isteğine geçirir. Diğer admin tüketicileri `null` verir (değişmedi).
- **`PlatformOutageAdminNotificationConsumer`**: `ComponentsAlertedByGrafana` = {`BLOCKCHAIN_TRON`, `BLOCKCHAIN_ETHEREUM`} için `ChannelsCoveredByGrafana` = {TELEGRAM, EMAIL} bastırılır. `STEAM` ve bilinmeyen bileşen bütün kanallarda. DISCORD bastırılmadı: Grafana'nın Discord alıcısı yok (para alarmı yalnız Telegram + e-posta); üretimde Discord zaten kapalı (T165).
- **Değişmeyenler:** `PlatformHealthProbeJob` (audit `PLATFORM_OUTAGE_DETECTED`, outbox `PlatformOutageAlertEvent`, donma/çözülme, metrikler), Grafana kuralları, `policies.yml`, contact point'ler.
- **Belgeler:** 05 §7.4 (üreticinin kapattığı kanal) + §7.6 notu (v3.49), 03 §12.3 (v3.16), DEPLOY_RUNBOOK §P.4 madde 3 + §P.7 tablo satırı, DOC_CHANGELOG, backlog (`PlatformOutageAdminAlertDuplicatesGrafana` ✅, `AlertNoiseTelegramVolume` notu), plan T172n.

## Kabul Kriterleri Kontrolü

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| 1 | Eşleme tablosu | ✓ | Yukarıda; kural blokları ve gösterge `NotificationAlertingProvisioningTests` T172n testleriyle sabit |
| 2 | Grafana karşılığı olan bileşende Telegram + e-posta kapanır; uygulama içi / bant / outbox / audit değişmez; karşılığı olmayan kapanmaz, sahibe soru | ✓ | TRON + Ethereum kapandı; STEAM kalır (soru yukarıda). Uygulama içi + SignalR: `DispatchAsync_SuppressedChannels_GetNoDeliveryRow_InAppAndRealtimeStay`, `AdminPlatformOutage_NetworkComponent_NoTelegramOrEmail_InAppStays`. Outbox + audit: `PlatformHealthProbeJob` değişmedi, `PlatformHealthProbeJobTests` yeşil |
| 3 | Grafana kuralları ve politika değişmez | ✓ | `git diff origin/main -- infra/` boş. `NotificationAlertingProvisioningTests` (T172m para rotası testi dahil) yeşil |
| 4 | Mesaj sayısı önce/sonra | ✓ (tahmin) | Aşağıda |
| 5 | Testler + bozma tablosu | ✓ | Aşağıda |
| 6 | Belgeler | ✓ | Yukarıda. 06 §2.13 ve 07 §8.1 kanal yazmıyor (yalnız tip + açıklama), değişmedi |
| 7 | Deneme yayınına kurulum | Yöneticide | Yalnız backend imajı; Grafana yeniden başlatılmaz (provisioning değişmedi) |

## Mesaj sayısı (kriter 4) — tahmin, ölçülmedi

- **Önce (provada ölçülen, T172 provası 670):** kısa TRON kesintisi = 4 Telegram mesajı: backend DEGRADED + RECOVERED (admin'in Telegram'ı) ve Grafana "PARA ALARMI" + "ÇÖZÜLDÜ".
- **Sonra (tahmin — hesap):** 2 Telegram mesajı (Grafana'nın ikisi). E-posta da aynı oranda: admin e-postası bağlıysa backend'in iki e-postası düşer, Grafana'nın iki e-postası kalır.
- T172m raporunun saydığı 12-04 günü için ~14 backend mesajı düşerdi (tahmin). Kesinti başına hesap admin sayısıyla çarpılır: her admin backend'den ayrı mesaj alıyordu.
- Ölçülmedi: deneme yayınına bağlanılmadı, gerçek Telegram'a istek atılmadı (talimat). Kurulumdan sonraki ilk kısa kesintide ölçülebilir.

## Test Sonuçları

Derleme: `dotnet build backend/Skinora.sln` — başarılı, dokunulan dosyalarda uyarı yok.

```
INTEGRATION_TEST_SQL_SERVER='Server=(localdb)\MSSQLLocalDB;...' dotnet test tests/Skinora.Notifications.Tests --no-build --filter "AdminAlertNotificationConsumerTests|NotificationDispatcherTests|NotificationDeliveryLifecycleTests"
  Passed! 55/55
INTEGRATION_TEST_SQL_SERVER='...' dotnet test tests/Skinora.API.Tests --no-build --filter "NotificationAlertingProvisioningTests|PlatformHealthProbeJobTests"
  Passed! 284/284
```

Geniş koşu (aynı LocalDB değişkeniyle, `--no-build`):

| Komut | Sonuç |
|---|---|
| `dotnet test Skinora.sln --filter "Category=Unit"` | Auth 9, Notifications 188, Steam 12, Disputes 24, Platform 18, Users 41, API 514, Transactions 473 — hepsi geçti (1279) |
| `dotnet test tests/Skinora.Notifications.Tests` (tamamı) | 368/368 |
| `dotnet test tests/Skinora.API.Tests --filter "FullyQualifiedName~Notification\|FullyQualifiedName~Monitoring"` | 381/381 |
| `dotnet format Skinora.sln --verify-no-changes --severity error` (CI'deki komut) | çıkış 0 |
| `node --test "scripts/**/*.test.mjs"` | 303/303 |

Ön yüz değişmedi (lint / tip / birim koşulmadı).

Yeni testler:
- `AdminAlertNotificationConsumerTests`: `PlatformOutage_NetworkComponent_SuppressesTelegramAndEmail_ForEveryAdmin` (TRON/ETH × DEGRADED/RECOVERED), `PlatformOutage_ComponentWithoutGrafanaRule_KeepsEveryChannel` (STEAM × 2, bilinmeyen bileşen), `OtherAdminAlerts_SuppressNoChannel`.
- `NotificationDispatcherTests.DispatchAsync_SuppressedChannels_GetNoDeliveryRow_InAppAndRealtimeStay` (LocalDB; üç kanal bağlı → yalnız DISCORD satırı + iş; uygulama içi satır, iki SignalR çağrısı, tercihler değişmedi).
- `NotificationDeliveryLifecycleTests.AdminPlatformOutage_NetworkComponent_NoTelegramOrEmail_InAppStays` (LocalDB; gerçek tüketici, admin'in e-posta + Telegram'ı bağlı; DEGRADED + RECOVERED → teslim satırı yok, iş yok, e-posta yok, 2 uygulama içi bildirim). Mevcut `AdminPlatformOutageEmail_IsEnqueuedAfterCommit_AndSent` (T172e) `STEAM`'e çevrildi — Steam'in e-postası commit'ten sonra kuyruğa girip gider.
- `NotificationAlertingProvisioningTests`: `SilencedOutageComponents_AreExactlyTheProbedNetworks` (bastırılan küme = `PlatformComponents.All` içinde ağı olanlar; yeni ağ bilinçli konmadan yeşil olmaz), `SilencedOutageComponents_AreCoveredByTheMoneyAlarm_OnTelegramAndEmail_WithNoDelay` (kural ifadesi gösterge adıyla, `for: 0s`, yalnız `money-alarm`'a yönlenir, alıcı Telegram + e-posta, bastırılan kanallar tam bu ikisi, gösterge ağ başına 1/0), `Steam_HasNoRuleOnItsProbeState_SoItsOutageNoticeKeepsEveryChannel` (hiçbir kural sorgusu `skinora_backend_platform_component_up` okumaz; okursa Steam kararı yeniden verilmeli).

### Bozma (satırı boz → derle → T172n testleri → geri yaz)

Betik: `mutate.sh` (scratchpad; sed ile bozar, iki test projesini derler, iki filtreyi koşar, dosyayı geri yazar). N = Notifications.Tests filtresi (55 test), A = `NotificationAlertingProvisioningTests` (274 test).

| # | Bozma | N kırmızı | A kırmızı | Yakalayan |
|---|---|---|---|---|
| M1 | Dağıtıcı bastırmayı yok sayar (`RemoveAll` → 0) | 3 | 0 | dağıtıcı testi + yaşam döngüsü TRON/ETH |
| M2 | `STEAM` kümeye eklenir | 3 | 3 | birim STEAM × 2 + Steam e-posta (yaşam döngüsü); kümenin ağlara eşitliği, kapsama, Steam kuralı |
| M3 | `BLOCKCHAIN_ETHEREUM` kümeden çıkar | 3 | 1 | birim ETH × 2 + yaşam döngüsü ETH; kümenin ağlara eşitliği |
| M4 | DISCORD da bastırılır | 4 | 1 | birim ağ × 4 (kanal kümesi); kapsama testi (kanallar = Telegram + e-posta) |
| M5 | Taban sınıf `SuppressedChannels`'ı isteğe geçirmez | 6 | 0 | birim ağ × 4 + yaşam döngüsü × 2 |
| M6 | Bastırılan istek uygulama içi kaydı da atlar (erken `return`) | 3 | 0 | dağıtıcı testi (uygulama içi satır, SignalR) + yaşam döngüsü × 2 (2 bildirim) |
| M7 | Yalnız Telegram bastırılır, e-posta gider | 6 | 1 | birim ağ × 4 + yaşam döngüsü × 2 (e-posta gitti); kapsama testi |

Yedi bozmanın yedisi kırmızı; her dosya geri yazıldı (`git diff` bozma içermiyor), son derleme ve koşu yeşil.

## Gerçek Uç

Yok. Dış uca (Steam, TRON, Ethereum, Telegram, e-posta) istek atan kod değişmedi; değişiklik yalnız bir teslim satırının açılıp açılmamasıdır.

## Altyapı Değişiklikleri

- Yok: migration, yeni paket, yeni env, Grafana provisioning değişikliği yok. Kurulum yalnız backend imajı.
- Doğrulama tur 1 kapanışı: `policies.yml`'de yalnız bir yorum değişti (S4-3); hiçbir anahtar/değer değişmedi, Grafana'nın davranışı aynı. Grafana yeniden oluşturması (`--force-recreate skinora-grafana-provisioning skinora-grafana`) T172m kurulumunda zaten var (DEPLOY_RUNBOOK §P.4); bu yorum için ayrıca yeniden başlatma gerekmez.

## Mini güvenlik kontrolü

- **⚠ PARA etkisi:** kapanan bildirim ağın donduğunu ve yeni işlemlere kapandığını haber veriyordu. Operatöre aynı haberi para alarmı (`for: 0s`, `group_wait` 10 sn) getirir; para alarmının hiçbir kuralı, süresi ya da yönü değişmedi. Panel gelen kutusu ve anlık bildirim sürer.
- **Kalan risk (tahmin, ölçülmedi):** (a) Grafana ya da Prometheus düşükken ağ kesintisi artık Telegram/e-postaya hiç gelmez, yalnız panelde görünür; Grafana'nın düşmesini `grafana-alerting-unavailable` ve dış heartbeat (§P.5) duyurur. Sahip kararı bu yolu seçti. (b) En kısa kesinti (DEGRADED'den bir prob sonra RECOVERED, ~1 dk) Grafana'dan hiç duyurulmayabilir. **Düzeltildi (doğrulama tur 1, S4-1):** ilk yazılan "hesapla en az bir değerlendirme denk gelir" yanlıştı. Gösterge 1 penceresi başarısız prob turunun bitişinden sağlıklı turun bitişine kadardır; başarısız tur daha uzun sürdüğü için (provada ~4,0 sn / sağlıklı ~0,8 sn, `T172_PROVA_SONUC` 670) pencere ~56,8 sn'dir, kural dakikada bir anlık değer okur. Kaçırma olasılığı ≈ (4,0 − 0,8) / 60 ≈ %5 (tahmin, ölçülmedi); fazlar yeniden başlatmaya kadar sabit kaldığı için kötü hizalı kurulumda bu tip kesintilerin çoğu kaçabilir (provada 7/7 geldi). O zaman ne "PARA ALARMI" ne "ÇÖZÜLDÜ" gelir. Para etkisi ~1 dk otomatik donma ve kendiliğinden çözülme; olay panelde ve denetim kaydında kalır. Sahip kararı 2026-12-15 (modal): "Kabul, belgeye yaz" — DEPLOY_RUNBOOK §P.4 madde 3'e bilinen sınır olarak yazıldı, Grafana kuralı değişmedi. (c) Grafana ayakta ama gönderemiyorsa (geçersiz bot belirteci vb.) bunu izleyen kural yok — backlog `GrafanaNotificationDeliveryFailureAlert` ⚪ (S4-2).
- **Yetki / girdi:** değişmedi. Yeni alan yalnız iç çağıranlardan dolar; dışarıdan gelen bir istek onu dolduramaz.
- Sır okunmadı ya da yazdırılmadı. Gerçek ağa, Steam'e, Telegram'a istek gitmedi. Deneme yayınına bağlanılmadı.

## Commit & PR

- Dal: `task/T172n-kopya-alarm` (`origin/main` `18cc510e`'den).
- Görev tanımı: `766371a0`.
- Yapım: `da52a575`. Rapor, durum satırı ve proje hafızası: bir sonraki commit (dalın son commit'i).
- PR: [#411](https://github.com/turkerurganci/Skinora/pull/411). CI'yi yönetici izler.

## Known Limitations / Follow-up

- **Steam kesintisi kopyasız ama Grafana karşılığı da yok** → backend bildirimi bütün kanallarda kalır; yönetici kararı (2026-12-15): Steam için Grafana kuralı eklenmez (Eşleme tablosu).
- **Kısa kesinti Grafana'dan kaçabilir** (~%5, tahmin) — sahip kabul etti, DEPLOY_RUNBOOK §P.4 madde 3'te bilinen sınır (S4-1).
- ~~**`policies.yml` yorumu bayat**~~ → doğrulama tur 1 kapanışında düzeltildi (S4-3; yalnız yorum, aşağıda).
- **Mesaj sayısı ölçülmedi** (kriter 4 tahmin); kurulumdan sonraki ilk kısa TRON kesintisinde Telegram'da sayılabilir.
- `AlertNoiseTelegramVolume` açık: kalan gürültü (sık kısa kesinti, diğer kurallar).

## Doğrulama tur 1 kapanışı (✓ PASS, yalnız S4 — 2026-12-15)

| Bulgu | Nasıl kapandı |
|---|---|
| S4-1 kısa kesinti Grafana'dan kaçabilir (⚠ PARA) | Sahip kararı "Kabul, belgeye yaz": DEPLOY_RUNBOOK §P.4 madde 3'e bilinen sınır; rapordaki "en az bir değerlendirme denk gelir" hesabı düzeltildi (Kalan risk (b)); tüketicinin XML yorumuna sınır notu. Grafana kuralı değişmedi |
| S4-2 Grafana gönderim hatası izlenmiyor | Backlog §14 ⚪ `GrafanaNotificationDeliveryFailureAlert` (kapsam: bütün para alarmları + ağ kesintisi bildirimi; mevcut satır kapsamıyordu); runbook §P.4 madde 3'te not |
| S4-3 `policies.yml` bayat yorum | Yorum düzeltildi, anahtar/değer değişmedi (`git diff` yalnız `#` satırları); T172m para rotası testi yeşil; Grafana yeniden oluşturması T172m kurulumunda zaten var |
| Steam sorusu | Yönetici kararı: Steam için Grafana kuralı eklenmez, bildirim sunucudan gelmeye devam eder |
| Ek (sahip kararı) | Backlog §7 🟡 `DependabotAlertsBeforeMainnet` (224 açık, kritik 22; T173 ön koşulu), Öne Çıkanlar'da da |

## Deneme yayınına kurulum (kriter 7, 2026-12-15)

T172m ile birlikte kuruldu (yalnız backend imajı), sahip onayıyla, `c3eff00b` (main). E2E main `c3eff00b` run 49443588686: 12 bacak, 43 passed, 0 failed. Kurulum sonrası kontroller (17:34Z): 15 sürekli servis Up/healthy, dış adreste `/api/health` healthy, Grafana `up{job="skinora-grafana"}` = 1, alarm değerlendirme hatası 0, backend günlüğünde ilk 10 dk hata satırı 0. Ayrıntı ve ölçülen `sqlcmd -l 60` tuzağı: `T172m_REPORT.md` §"Deneme yayınına kurulum".

## Notlar

- **Çalışma ağacı:** worktree `C:\projects\Escrow-T172n` `origin/main` `18cc510e`'den temiz açıldı. Ana checkout'taki izlenmeyen `sh.exe.stackdump`'a dokunulmadı.
- **Main CI (başlangıç):** son tamamlanan üç main koşusu yeşil — `49407257190`, `49407257187`, `49373013987` (E2E `49434271967` sürüyordu, sayılmadı).
- **Dış varsayım:** yok (dış servis, paket, plan katmanı kullanılmadı). Grafana davranışı (`for: 0s`, `group_wait`) repodaki provisioning ve T172m ölçümlerine dayanır.
