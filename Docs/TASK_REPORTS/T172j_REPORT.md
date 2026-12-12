# T172j — Alarmlar Türkçe; değerlendirme hatası para alarmı sayılmaz (⚠ PARA)

**Faz:** F9 | **Durum:** ⏳ doğrulamada — yapım bitti, (1)–(6) tamam; (7) deneme yayınına kurulum yöneticide (2026-12-13T12:00Z sonrası, sahip onayıyla) | **Tarih:** 2026-12-12

---

## Hata

İki ayrı sorun:

1. **Dil.** Operatöre giden bütün Grafana metinleri İngilizceydi (kural adları, özet/açıklama, Telegram şablonları, e-posta konusu ve Grafana'nın hazır İngilizce gövdesi). Sahip isteği: "Bana gelen tüm alertleri Türkçe istiyorum".
2. **Yanlış para alarmı.** Kurallarda `execErrState` yoktu; Grafana'nın varsayılanı `Alerting`. Grafana'nın SQLite veritabanı kilitlenince ("database is locked") kural değerlendirmesi hata verdi, kural **"Alerting (Error)"** durumuna geçti ve kuralın kendi etiketleriyle alarm üretti. `category: money` etiketli kurallar bu yüzden "PARA ALARMI" olarak geldi (2026-12-12 16:12Z'de 9 kural; Docker çöküşünde 12:01–12:43Z; kilit 11 Ara 21Z, 12 Ara 00Z, 09Z, 11–13Z, 16Z). Bir dakika sonra "RESOLVED" geliyordu. Yerelde yeniden üretildi (aşağıda, Ölçüm 1).

Gerçekten süren alarm `ethereum-wallet-eth-low` (0,05 ETH < 0,06 ETH taban) bu işte **değiştirilmedi** — eşiği ve ifadesi aynı, yalnız adı ve metni Türkçe ("Ethereum Platform Cüzdanında ETH Az"). Kurulumdan sonra yeni adla bir kez daha gelir (ad değişince Alertmanager onu yeni grup sayar); eski adlı grup için bir "çözüldü" mesajı da gelebilir.

## Yapılan İşler

1. **Türkçe metinler (`rules.yml`):** 50 kuralın başlığı, özeti ve açıklaması Türkçe (sade dil, teknik terim parantezde). `uid`'ler, etiketler, grup adları, ifadeler, eşikler, `for` süreleri değişmedi. Klasör adı "Skinora Alerts" → "Skinora Alarmları" (Telegram/e-posta başlığında görünür). Başlık ve özette `<`, `>`, `&` yok (Telegram HTML kipi).
2. **Ortak şablon (`templates.yml`, yeni):** `skinora.telegram.critical` ("🔴 KRİTİK ALARM (n)"), `skinora.telegram.warning` ("⚠️ UYARI (n)"), `skinora.telegram.money` ("💰 PARA ALARMI (n)"), çözülenler "✅ ÇÖZÜLDÜ (n)"; satır biçimi "• [KRİTİK|UYARI] Alarm adı — özet". Grafana'nın kendi `DatasourceError`/`DatasourceNoData` alarmları "• [İZLEME] Kural adı (para kuralı) — veri gelmiyor, kural durumu bilinmiyor | kural çalıştırılamadı" olarak yazılır. E-posta gövdesi `skinora.email.body`: "SÜREN (n)" / "ÇÖZÜLEN (n)", her alarm için ad, Özet, Açıklama, Başladı/Çözüldü (UTC), Grafana bağlantısı. Şablonda `$` yok (Grafana provisioning `$AD`'ı ortam değişkeni sanıp siler).
3. **Bağlantı noktaları (`contactpoints.yml`):** Telegram mesajları şablondan; e-posta konuları "[Skinora] KRİTİK ALARM (n)" / "[Skinora] Kritik alarm çözüldü", para e-postası konusu zaten Türkçeydi; iki e-postada `message` Türkçe gövde. Gönderici adı `GF_SMTP_FROM_NAME=Skinora Alarmları`.
4. **Değerlendirme hatası (`rules.yml`):** 50 kuralın hepsinde `execErrState: KeepLast` — hata durumu değiştirmez; normal kural normal, süren alarm sürer kalır, kısa kilit bildirim üretmez. `noDataState` değişmedi (aşağıda gerekçe).
5. **İzleme kuralı (yeni, `grafana-rule-evaluation-failing`, "Alarm Kuralları Çalıştırılamıyor"):** `sum(increase(grafana_alerting_rule_evaluation_failures_total{job="skinora-grafana"}[5m])) or vector(0) > 0` (ilk sürümde `rate(…[2m])` idi; doğrulama tur 1 S3 ile `[5m]` — aşağıda "Doğrulama turları"), `for: 5m`, `severity: warning`, `category` yok → uyarı kanalı. Bu tek kural `execErrState: Alerting`: Prometheus düşünce (kural kendi verisini okuyamaz) KeepLast onu da susturmasın diye. Prometheus'a `skinora-grafana` kazıma işi eklendi (`prometheus.yml`).
6. **Yönlendirme (`policies.yml`):** ilk alt rota `alertname =~ "DatasourceError|DatasourceNoData"` → `telegram-warning` (devam yok). Böylece para kuralının "veri yok"/"veri kaynağı hatası" alarmı para yolundan değil uyarı yolundan gelir. Sonra para (`category = money`, devam yok), kritik (Telegram + e-posta). Kullanılmayan `monitoring-error` bağlantı noktası yoktu; alıcı sayısı 5.
7. **WAL:** `docker-compose.yml` `skinora-grafana` → `GF_DATABASE_WAL=true` (deneme yayını overlay'i devralır — compose testiyle).
8. **Testler:** `NotificationAlertingProvisioningTests` (yönlendirme benzetimi — her kuralın etiketleriyle hangi alıcıya gittiği; KeepLast; izleme kuralı; şablon adları tanımlı ve `$`'sız; alıcılar Türkçe; kural metinleri Türkçe ve HTML-güvenli), `dashboard-metrics.test.mjs` (Grafana'nın kendi metrikleri ve kuralların süzdüğü `job` etiketinin Prometheus'ta kazıma işi olarak varlığı), `compose-exposure.test.mjs` (WAL).
9. **Belgeler:** 05 §9.3 (v3.47), DEPLOY_RUNBOOK §P.4 (iki paragraf), §P.6 satır 4 beklenen metni, §F madde 5'te kural adı; `plan/11_F9.md` T172j (v1.39); DOC_CHANGELOG; IMPLEMENTATION_STATUS + STATUS_CHANGELOG. `06_DATA_MODEL.md` tarandı: alarm metni yok, değişmedi.

### Seçilen yol — değerlendirme hatası (yönetici kararı, ölçümle doğrulandı)

**KeepLast + ayrı izleme kuralı.** Gerekçe: (a) KeepLast Grafana 11.3.0'da destekleniyor ve hatada durumu gerçekten değiştirmiyor (Ölçüm 2) — 1 dakikalık kilit hiçbir bildirim üretmiyor; (b) KeepLast'in bedeli kör kalma: kural hata verirken izlediği sorun alarm üretmez. Bunu izleme kuralı kapatır: hata 5 dakikadan uzun sürerse uyarı gelir (Ölçüm 3); (c) izleme kuralının kendisi KeepLast olsaydı Prometheus düşünce (en olası uzun hata) o da susardı; `execErrState: Alerting` + `for: 5m` ile Prometheus düşükken de 5 dakikada uyarı geliyor (Ölçüm 4); (d) Grafana'nın kendi `DatasourceError`/`DatasourceNoData` alarmları kuralın `category: money` etiketini taşır (ölçüldü) — ayrı rota olmasaydı yine "PARA ALARMI" gelirdi.

**Reddedilen:** `execErrState: Error` (Grafana `DatasourceError` alarmı üretir; kural etiketlerini taşıdığı için ayrı rota şart, kısa kilitte yine bildirim gelir — sahibin istemediği "alarm + 1 dk sonra RESOLVED" çifti); `Alerting` + uzun `for` (gerçek para alarmını geciktirir).

**`noDataState` neden değişmedi:** kuralların ifadeleri `or vector(0)` ile biter, normalde "veri yok" üretmez; "veri yok" gerçek bir izleme sorunudur (metrik hiç gelmiyor — T159 `GrafanaCounterRulesNoData` dersi). Varsayılan `NoData` → `DatasourceNoData` alarmı artık uyarı kanalında "[İZLEME] … veri gelmiyor, kural durumu bilinmiyor" olarak gelir; para alarmı sayılmaz, ama susmaz.

## Ölçüm (Grafana 11.3.0, yerel tek konteyner)

Kurulum: `grafana/grafana:11.3.0` (`--memory 256m`, WAL açık, port 3094) + `prom/prometheus:v2.53.3` (`--memory 256m`), ayrı ağ; bildirimler webhook ile yereldeki bir kaydediciye (alıcı adları gerçekleriyle aynı yollar). Deneme kuralları + dalın şablonu ve yönlendirmesi. Deneme yayınına ve Shopfolio konteynerlerine dokunulmadı; sır okunmadı.

1. **Hata yeniden üretildi:** `execErrState` yazılmamış, veri kaynağı bozuk `category: money` kural → "Alerting (Error)" → `money-alarm` alıcısına "💰 PARA ALARMI (1)". (Aynı kural 16:50:50'de Prometheus durunca yine "Alerting (Error)" oldu ve para alarmı olarak gitti.)
2. **KeepLast:** Prometheus 16:33:08–16:33:47 durduruldu. Çalan kural "Alerting (Error, KeepLast)", normal kural "Normal (Error, KeepLast)"; `DatasourceError` yok, **hiç bildirim yok**.
3. **`for` hatada uygulanıyor mu:** `execErrState: Alerting` + `for: 1m`: "Pending (Error)" 16:34:40 → "Alerting (Error)" 16:35:40. Evet, `for` hatada da sayılıyor.
4. **İzleme kuralı:** (a) değerlendirme hatası sürerken Pending 16:34:40 → Alerting 16:39:40 (5 dk) → `telegram-warning`: "⚠️ UYARI (1) • [UYARI] Alarm Kuralları Çalıştırılamıyor — Grafana alarm kuralları 5 dakikadır çalıştırılamıyor — alarmlar kör olabilir"; hata bitince çözüldü. (b) Kısa aksaklık (16:42:47–16:43:09): Pending → Normal, hiç Alerting olmadı, **bildirim yok**. (c) Prometheus uzun süre kapalı (16:50:44'ten): "Pending (Error)" 16:50:50 → "Alerting (Error)" 16:55:50 → Telegram uyarısı 17:00:27 (grup daha önce bildirim gönderdiği için Alertmanager `group_interval` 5 dk aralığını bekledi; ilk bildirimde bu gecikme 30 sn `group_wait`).
5. **Metrikler:** `grafana_alerting_rule_evaluation_failures_total`, `…_evaluations_total`, `…_evaluation_attempt_failures_total`, `…_evaluation_attempts_total` — yalnız `org` etiketi var (kural adı yok); en az bir kural yüklenince görünür.
6. **Grafana alarmlarının etiketleri:** `DatasourceNoData` = `alertname=DatasourceNoData`, `rulename=<kural başlığı>`, `datasource_uid`, `ref_id` + kuralın bütün etiketleri (`category: money` dahil), `grafana_folder`. Ayrı rota gerekçesi bu.
7. **Yönlendirme (Alertmanager grupları):** `DatasourceNoData` (para kuralı) → `telegram-warning`; `category=money` → `money-alarm`; `severity=critical` → `telegram-critical` + `email-critical`; `severity=warning` → `telegram-warning`.
8. **Şablon çıktısı:** Grafana'nın şablon deneme ucu (`/api/alertmanager/grafana/config/api/v1/templates/test`) ve webhook kayıtlarıyla — Telegram üç başlık, karışık süren/çözülen, `[İZLEME]` satırı; e-posta gövdesi SÜREN/ÇÖZÜLEN listeleri.
9. **Yükseltme yolu:** main'in provisioning'i ile bir birim (volume) kuruldu (50 kural, "Skinora Alerts", 50 × `execErrState: Alerting`), sonra aynı birime dalın provisioning'i: başlangıç tamam, 51 kural "Skinora Alarmları"nda, KeepLast 50 / Alerting 1, `noDataState` 51 × NoData, şablon grubu `skinora`, rotalar `telegram-warning | money-alarm | telegram-critical | email-critical`. Eski boş klasör kalır (zararsız).
10. **WAL:** WAL açıkken `grafana.db-wal` + `grafana.db-shm`, kapalıyken `grafana.db-journal`. Yük (60 sn, not ekleme API yazımları): 16 işçi — WAL'sız 1815 başarılı / 1 × 500 / 3 "database is locked" satırı, WAL'lı 3033 / 0 / 0; 32 işçi — WAL'sız 1066 / 35 × 500 / 116 kilit satırı, WAL'lı 2793 / 0 / 0. Bu yükte kural değerlendirme hatası ikisinde de 0 (kilit API yazımlarına çarptı); deneme yayınındaki kilidin değerlendirmeye çarpması KeepLast ile zararsız, WAL ise sıklığı azaltır.

## Kalp atışı servisi (Healthchecks.io) — yalnız rapor

- `scripts/heartbeat/heartbeat.sh` yalnız `GET` ping atar (`HEARTBEAT_URL`, hata için `HEARTBEAT_URL/fail`); gövde/metin göndermez. Metni Healthchecks üretir.
- Healthchecks Telegram metni **sabit İngilizce** (`hc/integrations/telegram/templates/telegram_message.html`: "🔴 The check … is DOWN", "🟢 … is now UP"); e-posta konusu "{{ flip.new_status|upper }} | {{ check.name_then_code }}" — DOWN/UP İngilizce.
- Değiştirilebilen: **kontrol adı** serbest metin (ör. "Skinora sunucusu yanıt vermiyor") — mesajda görünür. Tam Türkçe için Healthchecks'in **Webhook** entegrasyonu: düşüş/çıkış için ayrı URL, yöntem, gövde ve `$NAME`/`$STATUS` yer tutucuları; Telegram Bot API'ye (`sendMessage`) Türkçe metinle gönderilebilir. Bedeli: bot belirteci Healthchecks'te durur (ikinci bir yer). Karar sahipte; bu işte değiştirilmedi.
- UptimeRobot bildirimleri de İngilizce (ayrıca doğrulanmadı).

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Bütün Grafana metinleri Türkçe; `uid`/etiket değişmez; başlığa bağlı yönlendirme/pano/test/belge tarandı; başlık/özette `<>&` yok | ✓ | `rules.yml`, `templates.yml`, `contactpoints.yml`; testler `ContactPoints_EveryReceiverSpeaksTurkish`, `RuleTexts_AreTurkish_AndSafeForTelegramHtml`, `Templates_EveryNamedTemplateCalled_IsDefined_AndHasNoDollarSign`; eski 50 başlık depoda tarandı — yönlendirme/pano/kod başlığa bağlı değil (yalnız `uid`/etiket), DEPLOY_RUNBOOK §F madde 5'teki tek atıf güncellendi, eski raporlar/backlog tarihçe olarak kaldı; Ölçüm 8 |
| 2 | KeepLast; 5 dk izleme kuralı uyarı kanalında, Prometheus düşünce de susmaz; `DatasourceError/NoData` para yolundan gitmez; para alarmı susmaz; `noDataState` gerekçesiz değişmez; 11.3.0'da ölçüldü | ✓ | Ölçüm 1–7, 9; testler `EveryRule_KeepsItsLastStateOnAnEvaluationError_ExceptTheWatchdog`, `Watchdog_ReadsGrafanasEvaluationFailures_FromTheScrapedGrafana_OnTheWarningChannel`, `GrafanasEvaluationAlerts_GoToTheWarningChannel_NeverAsAMoneyAlarm`, `Policy_EvaluationAlertRoute_MatchesOnlyGrafanasTwoAlertNames`, `MoneyRule_IsRoutedOnlyToTheMoneyAlarm` (her para kuralı), `NonMoneyRule_NeverReachesTheMoneyAlarm` |
| 3 | WAL taban compose + deneme yayını; etkisi ölçüldü | ✓ | `docker-compose.yml`; `compose-exposure.test.mjs` T172j testi; Ölçüm 10 |
| 4 | Heartbeat metni raporu | ✓ | Yukarıdaki bölüm |
| 5 | Kuralları okuyan testler yeşil; yeni testler; bozma tablosu | ✓ | Test Sonuçları, Bozma |
| 6 | Belgeler | ✓ | 05 §9.3, DEPLOY_RUNBOOK §P.4/§P.6/§F, DOC_CHANGELOG |
| 7 | Deneme yayınına kurulum | ⬚ yöneticide | 2026-12-13T12:00Z sonrası, sahip onayıyla; Grafana yeniden başlatılır (provisioning), Prometheus yapılandırması yeniden yüklenir |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Unit (backend) | ✓ 338/338 | `dotnet test backend/tests/Skinora.API.Tests --filter FullyQualifiedName~Monitoring` (kuralları okuyan bütün backend testleri bu ad alanında) |
| Node | ✓ 39/39 | `node --test scripts/grafana/*.test.mjs` |
| Node | ✓ 24/24 | `node --test scripts/compose-exposure.test.mjs` |
| Sidecar | ✓ 25/25, 12/12 | `sidecar-ethereum` ve `sidecar-blockchain` `alertRuleWiring.test.ts` (vitest) |
| Lint | ✓ | `dotnet format Skinora.sln --verify-no-changes --severity error` (değişen test dosyası); frontend/sidecar değişmedi |

### Bozma (kritik satırlar bilerek bozuldu, test koşuldu, geri alındı)

Betik: her satır `sed` ile bozuldu, ilgili testler koşuldu (`dotnet test … --no-build --filter FullyQualifiedName~Monitoring` ya da `node --test`), `git checkout --` ile geri alındı; sonda `git status` temiz.

| # | Bozulan satır | Kırmızı test | Yakalayan |
|---|---|---|---|
| M01 | Para rotasının eşleyicisi `category = moneyx` (para yönlendirmesi kalkar) | 37 | `MoneyRule_IsRoutedOnlyToTheMoneyAlarm` (her para kuralı), `Policy_MoneyRoute_HasNoContinue_AndRepeatsEvery4h` |
| M02 | Para rotasına `continue: true` (para alarmı kritik kanaldan da gider) | 19 | `MoneyRule_IsRoutedOnlyToTheMoneyAlarm`, `Policy_MoneyRoute_HasNoContinue_…` |
| M03 | Grafana hata rotasına `continue: true` (para kuralının "veri yok"u para yoluna da düşer) | 43 | `GrafanasEvaluationAlerts_GoToTheWarningChannel_NeverAsAMoneyAlarm`, `Policy_EvaluationAlertRoute_MatchesOnlyGrafanasTwoAlertNames` |
| M04 | Grafana hata rotası eşleyicisi `alertname =~ ".+"` (her şeyi yutar — para alarmı susar) | 43 | `MoneyRule_IsRoutedOnlyToTheMoneyAlarm`, `NonMoneyRule_NeverReachesTheMoneyAlarm`, `Policy_EvaluationAlertRoute_…` |
| M05 | Eşleyiciden `DatasourceNoData` çıkarıldı | 43 | `GrafanasEvaluationAlerts_…`, `Policy_EvaluationAlertRoute_…` |
| M06 | Bir para kuralından (`ethereum-wallet-eth-low`) `execErrState: KeepLast` silindi | 1 | `EveryRule_KeepsItsLastStateOnAnEvaluationError_ExceptTheWatchdog` |
| M07 | Bütün `KeepLast` → `Alerting` (T172j öncesi davranış) | 50 | `EveryRule_KeepsItsLastState…` (50 kural) |
| M08 | Bir kurala `noDataState: OK` eklendi | 1 (+3 ilgisiz, aşağıda) | `EveryRule_KeepsItsLastState…` |
| M09 | İzleme kuralı `execErrState: KeepLast` (Prometheus düşünce susar) | 1 (+2 ilgisiz) | `EveryRule_KeepsItsLastState…` |
| M10 | İzleme kuralı yok (`uid` değişti) | 6 | `Watchdog_ReadsGrafanasEvaluationFailures_…`, `EveryRule_IsClassified_AsMoneyOrNotMoney`, `GrafanasEvaluationAlerts_…`, `NonMoneyRule_…`, `RuleTexts_…` |
| M11 | İzleme kuralı yanlış `job` (`grafana`) | 1 | `Watchdog_ReadsGrafanasEvaluationFailures_…` |
| M12 | Prometheus'ta kazıma işi adı `grafana` (izleme kuralı boş okur) | 1 | `Watchdog_ReadsGrafanasEvaluationFailures_…` |
| M13 | İzleme kuralına `category: money` | 3 | `NonMoneyRule_NeverReachesTheMoneyAlarm`, `OnlyTheListedRules_AreMoneyRules`, `Watchdog_…` |
| M14 | İzleme kuralı `for: 1m` | 1 | `Watchdog_…` |
| M15 | İngilizce özet | 1 | `RuleTexts_AreTurkish_AndSafeForTelegramHtml` |
| M16 | Başlıkta `<` | 1 | `RuleTexts_AreTurkish_AndSafeForTelegramHtml` |
| M17 | Para Telegram'ı tanımsız şablon adı (`skinora.telegram.mony`) | 2 | `Templates_EveryNamedTemplateCalled_IsDefined_…`, `ContactPoints_EveryReceiverSpeaksTurkish` |
| M18 | Kritik e-posta konusu "[Skinora] FIRING" | 1 | `ContactPoints_EveryReceiverSpeaksTurkish` |
| M19 | Şablonda `$x` | 1 | `Templates_…_AndHasNoDollarSign` |
| M20 | `GF_DATABASE_WAL=false` | 1 (node) | `compose-exposure.test.mjs` "T172j: Grafana's SQLite runs in WAL mode in the trial" |
| M21 | Prometheus kazıma işi adı `grafana` | 1 (node) | `dashboard-metrics.test.mjs` "job labels the rules filter on are scrape jobs Prometheus has" |

İlgisiz kırmızılar (M08: `Freeze_Inner_SaveChanges_Does_Not_Duplicate_Or_Split_The_Alert`, `Tron_Outage_Freezes_Only_Tron_And_Ethereum_Keeps_Running`, `Unconfigured_Ethereum_Is_Never_An_Outage`; M09: `Counts_Scheduled_Backups_Only_Copy_Only_Is_Ignored`, `Steam_Outage_Edge_Freezes_And_Recovery_Resumes_With_Steam_Reason`) alarm dosyalarını okumaz; aynı ad alanındaki zamanlamaya duyarlı testler (nedeni tahmin: makine yükü — bu koşularda süre 48 sn'den 1–2 dk'ya çıktı). Diğer bozma koşularında ve bozmalardan sonraki temiz koşuda (338/338) yeşil.

## Doğrulama

| Alan | Sonuç |
|---|---|
| Doğrulama durumu | bekliyor (yönetici) |

## Doğrulama turları

### Tur 1 — ✗ FAIL (`fd039852`) → düzeltme: bu turun tek düzeltme commit'i (PR #399, "T172j: doğrulama tur 1 düzeltmeleri"), ardından `origin/main` merge'i

| # | Seviye | Bulgu | Düzeltme |
|---|---|---|---|
| 1 | S3 (⚠ PARA) | İzleme kuralı `rate(…[2m])`: 2 dk'lık gruptaki tek kuralın süren hatası kazıma hizalamasına göre hiç görülmüyor (9 dk sessiz, para koşulu doğruyken), hata sürerken "ÇÖZÜLDÜ" | Pencere `increase(…[5m])`. Gerekçe: sürekli hata veren kural sayaca her grup aralığında bir artış ekler; artış ancak pencerede hem öncesinden hem sonrasından bir örnek varsa görülür. Pencere ≥ en uzun grup aralığı + kazıma aralığı her hizalamada bir artışı yakalar; 2 × grup aralığı + kazıma (4 dk 15 sn) bir değerlendirme kaymasına da pay bırakır; 5 dk bunun üstündeki ilk yuvarlak değer. `rate` yerine `increase`: eşik "> 0" aynı, değer "pencerede kaç hata" diye okunur. Bedeli: tek bir hata pencerede ~4 dk 45 sn kalır; izleme kuralı 2 dk'lık grupta olduğu için `for: 5m` = art arda dört doğru değerlendirme (6 dk) — tek ya da iki hatalık (2 dk'dan kısa) aksaklık yine sessiz (ölçüldü, D ve D2); 1 dk'lık grupları art arda üç tikte düşüren kilit artık uyarı kanalına düşebilir (para yolu değil). Yeni test `Watchdog_Window_SeesEveryFailureOfTheSlowestGroup_AtEveryScrapeAlignment`: `rules.yml`'deki en uzun `interval`'ı ve `prometheus.yml`'deki `skinora-grafana` kazıma aralığını (yoksa `global`) okur, "pencere ≥ 2 × en uzun grup + kazıma" ister |
| 2 | S1 | "Error sağlık durumu" ve "günlükte görünür" ölçümle çelişiyor | Açıklama, §P.4 ve 05 §9.3: hata veren kural listede "(Error, KeepLast)" örnek durumuyla görünür, sağlık "ok" kalır; neden o örneğin `Error` notunda (ölçüldü: `[sse.dataQueryError] failed to execute query [A]: …`); API `alerts[].state` "Error", neden `alerts[].annotations.Error`. Günlük iddiası kaldırıldı: info düzeyinde hiç satır yok (bu turda da ölçüldü: hata süresince `docker logs`'ta değerlendirme satırı yok) |
| 3 | S4 | "5 dakika" ölçülene uymuyor | Özet "en az 5 dakikadır"; açıklama, §P.4, 05 §9.3: "en az 5 dk, pratikte 7–9 dk (ölçülen 7 dk 6 sn – 8 dk 33 sn)" (aşağıdaki tablo) |
| 4 | S4 | M4b, M4g, M4i yeşil kalıyordu | `ContactPoints_EveryReceiverSpeaksTurkish`: her alıcının şablonu sabit (`money-alarm-telegram` → `skinora.telegram.money` …), dört başlık (`KRİTİK ALARM`, `UYARI`, `PARA ALARMI`, `ÇÖZÜLDÜ`) kendi şablonunda, satır biçimi `alertname — summary`, iki e-posta konusu tam metin |
| 5 | S4 | Kurulumda Prometheus yeniden okuma adımı ve kontrolü yok | §P.4 "Kurulumda bir kez": `$TRIAL up -d --force-recreate skinora-prometheus`; §P.6 satır 9: `up{job="skinora-grafana"}` = 1 ve sayaç serisi (komut yerel Prometheus v2.53.3'te denendi, iki sorgu da sonuç döndü) |
| 6 | S4 | Rapordaki kalp atışı yolu; "İade … İade" başlığı | `scripts/heartbeat/heartbeat.sh`; başlık "Depozit İadesi Günlük Tavana Takıldı" (başlığı geçen başka test/belge yok — depoda arandı) |

**Yerel ölçüm (bu tur, Grafana 11.3.0 + Prometheus v2.53.3).** Kurulum doğrulayıcınınki: `grafana/grafana:11.3.0` ve `prom/prometheus:v2.53.3` (her biri `--memory 256m`, kendi ağı `t172j-fix-net`, Grafana `skinora-grafana` takma adıyla, `GF_DATABASE_WAL=true`); provisioning dalın `rules.yml`/`policies.yml`/`templates.yml`'si bayt bayt aynı (`cmp`, ölçüm başında; ölçümden sonra `rules.yml`'de yalnız izleme kuralının özeti, açıklaması ve yorumu ölçülen sayılara çekildi — ifade, `for`, eşik aynı; bu yüzden ölçülen Telegram metninde özet hâlâ "5 dakikadır"), `contactpoints.yml` yalnız yer tutucular sahte değerle; veri kaynağı yerel vekil üzerinden Prometheus'a, vekil seçilen sorguya 500 döner. Telegram: Grafana'nın kendi istemcisi, `api.telegram.org` ağ içinde yerel TLS vekiline (güven deposu yalnız yerel CA, sahte belirteç); e-posta yerel sahte SMTP. Prometheus'ta tek `skinora-grafana` hedefi; kazıma fazı `phase` etiketiyle kaydırıldı. Uyarı grubunun tiki tek dakikaların :40'ı, 1 dk'lık para grubununki :08. Gerçek Telegram/e-posta/Steam/zincire istek yok.

| Faz | Senaryo | Kazıma (tike göre) | Hata | İlk hatalı değerlendirme | Pending | Alerting | Telegram "⚠️ UYARI" | Gecikme (ilk hatadan) | Hata sürerken | Bitiş → Normal → "✅ ÇÖZÜLDÜ" |
|---|---|---|---|---|---|---|---|---|---|---|
| A | Y4: 2 dk grubundaki tek para kuralı (`deposit-refund-daily-limit-held`) hata, gerçek koşul doğru (`held_rows=2`) | p08, +1,7 sn — doğrulayıcının kör hizalaması (:11,8 / tik :10) | 20:43:13–20:58:03 (14 dk 50 sn, 8 hata) | 20:43:40,96 | 20:45:40 | 20:51:40 | 20:52:14 | 8 dk 33 sn | her değerlendirmede Alerting; ÇÖZÜLDÜ yok, para alarmı yok, başka bildirim yok | 20:58:03 → 21:03:40 → 21:07:14 |
| B | Y4 aynı | p13, +8,9 sn | 21:07:29–21:20:26 (12 dk 57 sn, 7 hata) | 21:07:40,96 | 21:09:40 | 21:15:40 | 21:16:14 | 8 dk 33 sn | aynı | 21:20:26 → 21:25:40 → 21:26:14 |
| C | Y3: 1 dk grubundaki para kuralı (`reconciliation-mismatch`, sakin) hata | p13 | 21:42:42–21:53:59 (11 dk 17 sn, 11 hata) | 21:43:08,34 | 21:43:40 | 21:49:40 | 21:50:14 | 7 dk 6 sn | her değerlendirmede Alerting; ÇÖZÜLDÜ yok, para alarmı yok | 21:53:59 → 21:59:40 → 22:00:14 |
| D | Kısa aksaklık: 1 dk kuralı, 1 hata | p13 | 21:26:31–21:28:04 | 21:27:08,34 | 21:27:40 | — | — | — | Pending 4 dk | 21:33:40 Normal; **bildirim yok** |
| D2 | Kısa aksaklık: 1 dk kuralı, art arda 2 hata | p13 | 21:33:59–21:35:22 | 21:34:08,34 | 21:35:40 | — | — | — | Pending 4 dk | 21:41:40 Normal; **bildirim yok** |

Aynı veriyle eski ve yeni ifade (`analyze.mjs compare`, Prometheus'a her izleme değerlendirmesi anında sorgu): A'da 8, B'de 7 değerlendirmenin **hepsinde** eski `sum(rate(…[2m]))` = 0 (kör — tur 1'deki hata iki hizalamada da yeniden üretildi), yeni `sum(increase(…[5m]))` ilk değerlendirmede 0 (hata henüz kazınmamış), sonra 1,05–2,11. Sayaç her 2 dk'da bir, tikten ~1 sn sonra artıyor; artış o tikten sonraki ilk kazımada görünüyor.

Gecikme: 2 dk grubundaki hata izleme kuralıyla aynı tikte başlar → her seferinde ~8,5 dk (tik + 2 dk Pending + 6 dk `for` + 30 sn `group_wait`). 1 dk grubundaki hata izleme tikinden 0–2 dk önce başlar → ölçülen 7 dk 6 sn; hesapla 6,5–8,5 dk. Bildirim grubu az önce gönderim yaptıysa `group_interval` (5 dk) kadar ek gecikme olabilir (Known Limitations, değişmedi).

**Yeni bozmalar** (`sed` → `dotnet test … --no-build --filter FullyQualifiedName~NotificationAlertingProvisioningTests` → dosya yedekten geri; sonda `git status` yalnız bu turun değişiklikleri):

| # | Bozma | Sonuç |
|---|---|---|
| S3a | İzleme penceresi `[2m]` | ✓ 1 kırmızı — `Watchdog_Window_SeesEveryFailureOfTheSlowestGroup_AtEveryScrapeAlignment` |
| S3b | Uyarı grubu `interval: 3m` (pencere değişmeden) | ✓ 1 kırmızı — aynı test |
| S3c | `skinora-grafana` işine `scrape_interval: 90s` | ✓ 2 kırmızı — aynı test + `Watchdog_ReadsGrafanasEvaluationFailures_…` (iş bloğu sabit) |
| S3d | Prometheus `global.scrape_interval: 70s` | ✓ 1 kırmızı — pencere testi (iş kendi aralığını yazmıyor, global okunuyor) |
| M4b | Para Telegram'ı `skinora.telegram.warning` | ✓ 1 kırmızı — `ContactPoints_EveryReceiverSpeaksTurkish` |
| M4g | Şablonda "PARA ALARMI (" → "MONEY ALARM (" | ✓ 1 kırmızı — aynı test |
| M4i | Telegram satırından özet düştü | ✓ 1 kırmızı — aynı test |

## Gerçek Uç

- Gerçek uç: **yöneticide / kurulumda.** Dış uca istek atan kod değişmedi (Grafana'nın Telegram/SMTP gönderimi aynı), ama Telegram'a giden metin değişti. Gerçek Telegram/e-postaya gönderim yapılmadı: deneme yayınına dokunmak yasak, sırlar okunmuyor. Telegram HTML kipine uygunluk testle (`<>&` yok) ve yerel webhook çıktısıyla gösterildi; gerçek görünüm kurulumda DEPLOY_RUNBOOK §P.6 deneme alarmıyla görülmeli.

## Altyapı Değişiklikleri

- Migration: Yok
- Config/env değişikliği: Var — `GF_DATABASE_WAL=true`, `GF_SMTP_FROM_NAME=Skinora Alarmları`; Prometheus'a `skinora-grafana` kazıma işi; yeni `templates.yml`
- Docker değişikliği: Yok (imaj aynı)

## Mini güvenlik kontrolü

- Sır sızıntısı: şablonlar yalnız etiket/özet/açıklama/bağlantı yazar; yer tutucular (`${TELEGRAM_BOT_TOKEN}` vb.) değişmedi, render adımı aynı.
- Para alarmı: hiçbir para kuralı susmaz — her `category: money` kuralının yalnız `money-alarm`'a gittiği benzetimle test ediliyor; KeepLast yalnız hata anında durumu korur, gerçek değer eşiği aşınca alarm aynen çalar.
- Yeni dış bağımlılık: yok.

## Commit & PR

- Dal: `task/T172j-alarm-tr`
- Commit'ler: `f3e0f7b7` (kod + test + belge), rapor/status commit'i (son hash PR'da)
- PR: #399
- CI: yönetici izler

## Known Limitations / Follow-up

- E-posta alt bilgisi ("© Grafana Labs. Sent by Grafana v…") İngilizce kalır — Grafana'nın hazır HTML çerçevesi; değiştirmek için özel e-posta şablon dosyası gerekir.
- Değerlendirme hatası sayacı kural adı taşımaz: uyarı "bir kural çalışmıyor" der, hangisi olduğunu Grafana arayüzünden bakmak gerekir.
- Prometheus Grafana'yı kazıyamazsa (Grafana düşük) izleme kuralı `vector(0)` görür; o durumda Grafana zaten bildirim gönderemez — kalp atışı (Healthchecks) kapsar.
- Provisioning dosyadan silinen kuralı Grafana silmez; eski "Skinora Alerts" klasörü boş kalır.
- Bildirim grubu daha önce gönderim yaptıysa yeni alarm `group_interval` (uyarı/para 5 dk) kadar gecikebilir (Ölçüm 4c) — davranış değişmedi, eskiden de böyleydi.
- CI yol süzgeci: `scripts` süzgecinde `infra/grafana` yok — yalnız `infra/` değişen bir PR'da `dashboard-metrics.test.mjs` koşmaz (bu PR compose ve `scripts/` değiştirdiği için koşar). Ayrı iş.
- Heartbeat Türkçesi sahip kararına bırakıldı (yukarıda).

## Notlar

- **Working tree:** temiz (worktree `C:\projects\Escrow-T172j`, origin/main `4cf87640`; ana checkout'taki izlenmeyen `sh.exe.stackdump`'a dokunulmadı).
- **Main CI startup:** `48887672425` CI success, `48887672250` Docker Publish success (`4cf87640`); `48385685490` CI success (`ad1ae59f`).
- **Dış varsayımlar:** (1) `execErrState: KeepLast` Grafana 11.3.0'da var ve hatada durumu korur — Ölçüm 2. (2) `for` hata durumunda da sayılır — Ölçüm 3. (3) Metrik adları ve etiketleri — Ölçüm 5. (4) `DatasourceNoData` kural etiketlerini taşır — Ölçüm 6. (5) Provisioning `$AD`'ı ortam değişkeni sayar — şablonda `$` yok, testle. (6) Healthchecks metinleri — `healthchecks/healthchecks` deposunun kaynak dosyaları okundu (`gh api`).
- Yerel deneme konteynerleri (`t172j-grafana`, `t172j-prom`, `t172j-upg`), birim ve ağ iş sonunda `docker rm -f -v` / `docker volume rm` / `docker network rm` ile silindi; `prune` kullanılmadı. Entegrasyon testi gerekmedi.
