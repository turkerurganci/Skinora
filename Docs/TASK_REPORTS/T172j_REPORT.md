# T172j — Alarmlar Türkçe; değerlendirme hatası para alarmı sayılmaz (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı — (1)–(7); deneme yayınına kuruldu 2026-12-13 (`e40258a6`) | **Tarih:** 2026-12-12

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
5. **İzleme kuralları (yeni, kendi 1 dk'lık grupları `Skinora Alerting Watchdog`; `severity: warning`, `category` yok → uyarı kanalı; doğrulama tur 3'ten beri iki kural):**
   - `grafana-rule-evaluation-failing` ("Alarm Kuralları Çalıştırılamıyor") — bazı kurallar hata veriyorsa: `min_over_time(((sum(increase(grafana_alerting_rule_evaluation_failures_total{job="skinora-grafana"}[3m])) or vector(0)) > bool 0)[6m:30s]) > 0`, `for: 3m`, `execErrState: KeepLast` (ilk sürüm `rate(…[2m])` + `for: 5m`; tur 1 `increase(…[5m])`; tur 2 sahip kararı ~6 dk; tur 3 KeepLast — aşağıda "Doğrulama turları").
   - `grafana-alerting-unavailable` ("Alarm Kuralları Hiç Çalışmıyor Ya Da Grafana İzlenemiyor") — bütün kurallar hata veriyorsa (Prometheus düşük, Grafana tümden kilitli) ya da Grafana kazınamıyorsa: `(max(up{job="skinora-grafana"}) or vector(0)) < bool 1`, `for: 6m`, tek `execErrState: Alerting` kuralı (KeepLast onu da susturmasın diye), pencere okumaz.
   Prometheus'a `skinora-grafana` kazıma işi eklendi (`prometheus.yml`).
6. **Yönlendirme (`policies.yml`):** ilk alt rota `alertname =~ "DatasourceError|DatasourceNoData"` → `telegram-warning` (devam yok). Böylece para kuralının "veri yok"/"veri kaynağı hatası" alarmı para yolundan değil uyarı yolundan gelir. Sonra para (`category = money`, devam yok), kritik (Telegram + e-posta). Kullanılmayan `monitoring-error` bağlantı noktası yoktu; alıcı sayısı 5.
7. **WAL:** `docker-compose.yml` `skinora-grafana` → `GF_DATABASE_WAL=true` (deneme yayını overlay'i devralır — compose testiyle).
8. **Testler:** `NotificationAlertingProvisioningTests` (yönlendirme benzetimi — her kuralın etiketleriyle hangi alıcıya gittiği; KeepLast; izleme kuralı; şablon adları tanımlı ve `$`'sız; alıcılar Türkçe; kural metinleri Türkçe ve HTML-güvenli), `dashboard-metrics.test.mjs` (Grafana'nın kendi metrikleri ve kuralların süzdüğü `job` etiketinin Prometheus'ta kazıma işi olarak varlığı), `compose-exposure.test.mjs` (WAL).
9. **Belgeler:** 05 §9.3 (v3.47), DEPLOY_RUNBOOK §P.4 (iki paragraf), §P.6 satır 4 beklenen metni, §F madde 5'te kural adı; `plan/11_F9.md` T172j (v1.39); DOC_CHANGELOG; IMPLEMENTATION_STATUS + STATUS_CHANGELOG. `06_DATA_MODEL.md` tarandı: alarm metni yok, değişmedi.

### Seçilen yol — değerlendirme hatası (yönetici kararı, ölçümle doğrulandı)

**KeepLast + ayrı izleme kuralı.** Gerekçe: (a) KeepLast Grafana 11.3.0'da destekleniyor ve hatada durumu gerçekten değiştirmiyor (Ölçüm 2) — 1 dakikalık kilit hiçbir bildirim üretmiyor; (b) KeepLast'in bedeli kör kalma: kural hata verirken izlediği sorun alarm üretmez. Bunu izleme kuralı kapatır: hata sürerse uyarı gelir (Ölçüm 3; tur 2'den beri yalnız ~6 dk kesintisiz hatada, ~3 dk'dan kısa kilitte hiç — "Doğrulama turları"); (c) izleme kuralının kendisi KeepLast olsaydı Prometheus düşünce (en olası uzun hata) o da susardı; `execErrState: Alerting` + `for: 5m` ile Prometheus düşükken de 5 dakikada uyarı geliyor (Ölçüm 4; tur 3'ten beri bu yol ayrı kuralda, `for: 6m`); (d) Grafana'nın kendi `DatasourceError`/`DatasourceNoData` alarmları kuralın `category: money` etiketini taşır (ölçüldü) — ayrı rota olmasaydı yine "PARA ALARMI" gelirdi.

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
| 2 | KeepLast; iki izleme kuralı uyarı kanalında — yalnız ~6 dk kesintisiz hatada, birkaç kural da düşse bütün kurallar (izleme dahil) da düşse (tur 3); birkaç kuralın süren hatası ~9–11 dk'da (tur 3 ölçümü 10 dk 14 sn – 10 dk 19 sn; tur 2+3 toplam 9 dk 25 sn – 10 dk 34 sn), 3 dk 20 sn ve 5 dk'lık tümden kilit bildirim üretmez, 7 dk'lık tümden kilit uyarı + ÇÖZÜLDÜ (6 dk 30 sn – 6 dk 33 sn); Prometheus düşünce (7 dk 3 sn) ve Grafana kazınamayınca (7 dk 32 sn) da susmaz; aralıklı kısa kilitler tek hata (yönetici kararı, belgelendi); `DatasourceError/NoData` para yolundan gitmez; para alarmı susmaz; `noDataState` gerekçesiz değişmez; 11.3.0'da ölçüldü | ✓ | Ölçüm 1–7, 9; "Doğrulama turları" tur 3 Y1–Y11; testler `EveryRule_KeepsItsLastStateOnAnEvaluationError_ExceptTheUnavailableWatchdog`, `Watchdog_ReadsGrafanasEvaluationFailures_FromTheScrapedGrafana_OnTheWarningChannel`, `UnavailableWatchdog_ReadsGrafanasScrape_WithNoWindow_OnTheWarningChannel`, `Watchdogs_PageOnlyOnAboutSixMinutesOfFailure_WithinTheirLongestDelay`, `GrafanasEvaluationAlerts_GoToTheWarningChannel_NeverAsAMoneyAlarm`, `Policy_EvaluationAlertRoute_MatchesOnlyGrafanasTwoAlertNames`, `MoneyRule_IsRoutedOnlyToTheMoneyAlarm` (her para kuralı), `NonMoneyRule_NeverReachesTheMoneyAlarm` |
| 3 | WAL taban compose + deneme yayını; etkisi ölçüldü | ✓ | `docker-compose.yml`; `compose-exposure.test.mjs` T172j testi; Ölçüm 10 |
| 4 | Heartbeat metni raporu | ✓ | Yukarıdaki bölüm |
| 5 | Kuralları okuyan testler yeşil; yeni testler; bozma tablosu | ✓ | Test Sonuçları, Bozma |
| 6 | Belgeler | ✓ | 05 §9.3, DEPLOY_RUNBOOK §P.4/§P.6/§F, DOC_CHANGELOG |
| 7 | Deneme yayınına kurulum | ⬚ yöneticide | 2026-12-13T12:00Z sonrası, sahip onayıyla; Grafana yeniden başlatılır (provisioning), Prometheus yapılandırması yeniden yüklenir |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Unit (backend) | ✓ 344/344 (tur 3 düzeltmesi) | `INTEGRATION_TEST_SQL_SERVER=<LocalDB> dotnet test backend/tests/Skinora.API.Tests --no-build --filter FullyQualifiedName~Monitoring` (kuralları okuyan bütün backend testleri bu ad alanında); `~NotificationAlertingProvisioningTests` ✓ 270/270 |
| Node | ✓ 275/275 (tur 3 düzeltmesi) | `node --test "scripts/**/*.test.mjs"` (0 atlanan) |
| Sidecar | ✓ 25/25, 12/12 (tur 3 düzeltmesi) | `sidecar-ethereum` ve `sidecar-blockchain` `alertRuleWiring.test.ts` (vitest) |
| Lint | ✓ (tur 3 düzeltmesi) | `dotnet format backend/Skinora.sln --verify-no-changes --severity error`; frontend/sidecar değişmedi |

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

### Tur 2 — ✗ FAIL (`73693b82`) → düzeltme: bu turun tek düzeltme commit'i (PR #399, "T172j: doğrulama tur 2 düzeltmeleri"), öncesinde `origin/main` merge'i (`eb44bb6a`, test modülü düzeltmesi)

| # | Seviye | Bulgu | Düzeltme |
|---|---|---|---|
| 1 | S1 (para dışı, uyarı kanalı) | 80 sn ve 110 sn'lik kilit izleme uyarısı + "ÇÖZÜLDÜ" üretiyordu; belgeler "2 dk'dan kısa aksaklık bildirim üretmez (ölçüldü)" diyordu | Sahip kararı (2026-12-13): uyarı yalnız ~6 dk kesintisiz hatada; ~3 dk'dan kısa kilit hiç bildirim üretmez; süren hatada en çok ~10 dk. İzleme kuralı kendi 1 dk'lık grubuna (`Skinora Alerting Watchdog`) taşındı; ifade `min_over_time((((sum(increase(…[3m])) or vector(0)) > bool 0) + ((max(up{job="skinora-grafana"}) or vector(0)) < bool 1))[6m:30s])`, eşik `> 0`, `for: 3m`; `execErrState: Alerting` aynı. Özet ölçülmemiş süre söylemiyor ("kesintisiz çalıştırılamıyor ya da Grafana izlenemiyor"); açıklama, §P.4, 05 §9.3 ve kriter (2) ölçülen gecikmeyi yazıyor |
| 2 | S4 | Çözüldü e-postasında "Başladı" çözülme dakikasını gösteriyordu | `skinora.email.alert`: çözülen alarmda yalnız "Çözüldü", süren alarmda yalnız "Başladı" (ölçüldü, aşağıda M) |
| 3 | S4 | E-postanın ilk satırı İngilizce ("1 firing alert instance") | Yapılmadı, belgelendi. Satır imajın `public/emails/ng_alert_notification.html` dosyasından (94 KB, 248 şablon eylemi; satır 128 `firing</strong> alert {{ … plural "instance" "instances" }}`); `message` yalnız alarm listesini değiştirir. Değiştirmek bu dosyanın bir kopyasını imajın üstüne bağlamak demek: her imaj yükseltmesinde Grafana'nın dosyasıyla eşitlenmeli, eşitlenmezse e-posta bozulabilir; bir test yalnız sürüm numarasını sabitleyebilir, içeriğin uyumunu değil — küçük ve güvenli değil. 05 §9.3, §P.4, `contactpoints.yml` yorumu ve Known Limitations: "bu satır ve alt bilgi İngilizce kalır" |
| 4 | S4 | Yükseltme anında ilk ~1 dk'da eski İngilizce biçim ve yinelenen bildirim | §P.4 "Kurulumdan sonra bir kez"e not |
| 5 | S4 | İngilizce kelime denetimi büyük-küçük harfe duyarlı; "Çözüldü:" ve "[İZLEME]" sabit değil | `EnglishWords` `RegexOptions.IgnoreCase \| CultureInvariant`; `ContactPoints_EveryReceiverSpeaksTurkish` "[İZLEME]" satırını (Telegram ve e-posta) ve "Çözüldü"/"Başladı" dalını sabitliyor. IgnoreCase eski bir metni yakaladı: `outbound-dispatch-paused` açıklamasındaki SQL (`… FROM SystemSettings …`) tırnağa alındı (yalnız açıklama; ifade, eşik, `for`, yönlendirme aynı) |
| 6 | S4 | Grafana kazınamazsa izleme kuralı sessizce 0 okuyordu | İfadenin ikinci terimi: `up{job="skinora-grafana"}` 0 ya da seri yoksa 1 (ölçüldü, aşağıda G0/G1) |

**Tasarım ve yönetici önerisinden farkı.** Yönetici önerisi (iç `[3m]`, dış `[6m:30s]`, "kısa bir `for`", kural 2 dk'lık grupta) kısa kilidi koşul yolunda süzer, ama izleme kuralının **kendi hatası** ayrı bir yoldur: `execErrState: Alerting` hatayı ateş sayar ve `for` hataya da uygulanır (tur 1'de ölçüldü). 2 dk'lık grupta `for` ≤ 2 dk iken kuralın art arda iki tikini düşüren ~2 dk'lık bir kilit "Pending (Error)" → "Alerting (Error)" üretir, sonraki değerlendirmede dış pencere 0 → Normal → "uyarı + ÇÖZÜLDÜ" (hesap, ölçülmedi). Bu yüzden kural kendi 1 dk'lık grubuna alındı, `for: 3m` (art arda dört doğru ya da hatalı değerlendirme). Uyarının yolları ve gerektirdiği en kısa kilit (hesap; test bunu yeniden türetir):
- yalnız kendi hatası (kilit bu kuralı da düşürür): 3 dk (`for`);
- önce kendi hatası, sonra doğru: dış 6 dk − adım 30 sn − tik 1 dk = 4 dk 30 sn;
- yalnız doğru (kural sağlam, diğerleri düşük): dış 6 dk − iç 3 dk − adım 30 sn + `for` 3 dk = 5 dk 30 sn — sahibin "~6 dk kesintisiz" sayısı.

İç pencere 3 dk: en yavaş grubun (2 dk) iki hatası arası en çok 2 dk + 30 sn (değerlendirme zaman aşımı), artış bir kazıma (15 sn) sonra görünür → 2 dk 45 sn ≤ 3 dk. Gecikme (hesap): ilk kazıma (≤ 15 sn) + dış pencere (5 dk 30 sn – 6 dk) + izleme tiki (≤ 1 dk) + `for` 3 dk + `group_wait` 30 sn → 9 dk – 10 dk 55 sn; ölçülen 9 dk 25 sn – 10 dk 6 sn (tur 1'de 7–8,5 dk). Prometheus tümden düşerse yalnız kendi hatası: tik + 3 dk + 30 sn.

**Test kuralı yeniden türetildi.** `Watchdog_Windows_SeeALastingFailure_AndNoLockUnderThreeMinutesPages` (eski `Watchdog_Window_SeesEveryFailureOfTheSlowestGroup_AtEveryScrapeAlignment`'ın yerine) `rules.yml`'den grup aralıklarını, izleme kuralının iç/dış penceresini, adımını, `for`'unu ve grubunu, `prometheus.yml`'den kazıma aralığını okur: (1) iç ≥ en uzun grup + 30 sn + kazıma; (2) dış ≥ 6 dk (sahip sayısı); (3) yukarıdaki üç yolun en kısası ≥ 3 dk. `Watchdog_ReadsGrafanasEvaluationFailures_…` ifadenin biçimini (iki terim dahil) sabitler.

**Yerel ölçüm (bu tur, Grafana 11.3.0 + Prometheus v2.53.3).** Kurulum doğrulayıcınınki (`v2/harness.mjs`, `stack.sh`, `ctl.py`, `g.py` kopyalandı, adlar `t172j-fix2-*`): iki bağımsız yığın A ve B, ağlar `t172j-fix2-net-a/b`; Grafana ve Prometheus `--memory 256m`, Grafana `first-boot.sh` ile, `GF_DATABASE_WAL=true`; provisioning dalın dosyaları değiştirilmeden (yalnız `contactpoints.yml` yer tutucuları sahte değerle), Prometheus dalın `prometheus.yml`'si; Node vekili sahte metrik uçları, hata enjekte eden Prometheus vekili (seçilen sorguya 500), sahte Telegram (yerel CA ile TLS) ve sahte SMTP. Gerçek Telegram, e-posta, Steam ya da zincire istek gitmedi; deneme yayınına ve Shopfolio'ya dokunulmadı. **Hizalar:** A'da Prometheus ana bilgisayar adı `p13` seçildi (21 ad denendi): 2 dk grubunun hatası tik +1,2 sn'de, ardından kazıma +1,6 sn'de — tur 1'in kör hizası (tur 1: kazıma tik +1,7 sn); A'nın 1 dk para grubu tik +8,3 sn, kazıma +4,4 sn sonra. B: 2 dk grubu tik +1,1 sn, kazıma +10,2 sn sonra; 1 dk para grubu tik +7,4/8,6 sn, kazıma +3,9/2,7 sn sonra. İzleme tiki A'da :40, B'de :10. **Yükseltme (Y0):** A önce `origin/main` provisioning'iyle (50 kural, hepsi `Alerting`), sonra aynı veri birimiyle dalınkiyle: 51 kural, yeni grup `Skinora Alerting Watchdog` (1 kural), 50 KeepLast + 1 Alerting, yinelenen `uid` yok.

| # | Durum | Beklenen | Görülen | Gecikme |
|---|---|---|---|---|
| Y7 | A: izleme dahil **bütün sorgular** 06:43:36–06:44:56 (80 sn; 69 sorgu düştü — izleme kuralı iki tikte (06:43:44, 06:44:43), 1 dk grupları iki tikte, 2 dk grubu bir tikte) | Bildirim yok | İzleme "Pending (Error)" 06:43:40 → Normal 06:45:40; Telegram/e-posta yok (07:03'e kadar izlendi) | — |
| Y10 | B: izleme dışı bütün sorgular 06:43:55–06:45:45 (110 sn; 71 sorgu, 1 dk grupları iki tikte) | Bildirim yok | İzleme hiç Pending olmadı; bildirim yok | — |
| K170a | A: izleme dahil bütün sorgular 06:53:35–06:56:25 (170 sn; 133 sorgu, izleme kuralı **üç** tikte kendi hatası) | Bildirim yok | "Pending (Error)" 06:53:40 → Normal 06:56:40; bildirim yok (07:03'e kadar) | — |
| K170b | B: izleme dışı bütün sorgular 06:53:05–06:55:55 (170 sn; 130 sorgu) | Bildirim yok | Hiç Pending olmadı; bildirim yok | — |
| S1 | A (kör hiza): 2 dk grubundaki tek para kuralı (`deposit-refund-daily-limit-held`) 07:03:30–07:16:30 hata, ilk hatalı değerlendirme 07:03:41,2; gerçek koşul doğru (`held_rows=2`, 07:06:48'den) | İzleme uyarısı; hata sürerken ÇÖZÜLDÜ ve para alarmı yok; hata bitince para alarmı | Kural "Normal (Error, KeepLast)". İzleme Pending 07:09:40 → Alerting 07:12:40 → Telegram 07:13:13,4 "⚠️ UYARI (1) • [UYARI] Alarm Kuralları Çalıştırılamıyor — Grafana alarm kuralları kesintisiz çalıştırılamıyor ya da Grafana izlenemiyor — alarmlar kör olabilir". İç pencere 07:03:43'ten hata bitene kadar hiç 0 olmadı (1 sn adımlı `query_range`); hata sürerken ÇÖZÜLDÜ yok. Hata bitince 07:17:54,7 "💰 PARA ALARMI (1)" Telegram + e-posta; izleme ÇÖZÜLDÜ 07:23:13 | 9 dk 32 sn |
| S2 | B: 1 dk grubundaki para kuralı (`reconciliation-mismatch`) 07:03:30–07:16:30 hata, ilk 07:04:18,6; `mismatch=1` | Aynı | Pending 07:10:10 → Alerting 07:13:10 → Telegram 07:13:43,7; iç pencere 07:04:21'den hata bitene kadar hiç 0 değil; ÇÖZÜLDÜ yok. Hata bitince 07:17:20,5 PARA ALARMI (Telegram + e-posta); izleme ÇÖZÜLDÜ 07:23:43,7 | 9 dk 25 sn |
| S3 | B: 2 dk grubu (`deposit-refund-daily-limit-held`) 07:22:30–07:35:30, ilk 07:23:11,1 | İzleme uyarısı; ÇÖZÜLDÜ yok | Pending 07:29:10 → Alerting 07:32:10 → Telegram 07:32:41,4; iç pencere 07:23:21'den hiç 0 değil; ÇÖZÜLDÜ yalnız hata bittikten sonra (07:42:41) | 9 dk 30 sn |
| S4 | A: 1 dk grubu (`reconciliation-mismatch`) 07:41:30–07:52:30, ilk 07:42:08,3 | Aynı | Pending 07:48:40 → Alerting 07:51:40 → Telegram 07:52:14,3; ÇÖZÜLDÜ yalnız hata bittikten sonra (07:57:14) | 10 dk 6 sn |
| P | A: Prometheus tümden düştü (`docker stop` 07:55:59,9; vekil her sorguya 502) | İzleme uyarısı; para alarmı yok | "Pending (Error)" 07:56:40 → "Alerting (Error)" 07:59:40 → Telegram 08:00:24,4; başka bildirim yok (KeepLast). `docker start` 08:01:02 → Normal 08:01:40 | 4 dk 24 sn |
| G0 | B: Grafana kazınamıyor — hedef `skinora-grafana:3999` (Prometheus `SIGHUP`, 07:39:42) → `up{job="skinora-grafana"}` 0, sayaç serisi yok | İzleme uyarısı (bulgu 6) | Pending 07:46:10 → Alerting 07:49:10 → Telegram 07:49:43,8. Geri alınınca (07:50:16) Normal 07:51:10, ÇÖZÜLDÜ 07:54:43,7 | 10 dk 2 sn |
| G1 | B: `skinora-grafana` işi yapılandırmadan silindi (07:52:58) → `up` serisi yok | İzleme uyarısı | Prometheus iş silinince bayatlık işareti yazmadı: eski seri 5 dk'lık bakış penceresi boyunca görünür kaldı, ikinci terim 07:57:53'ten 1. Pending 08:04:10 → Alerting 08:07:10 → Telegram 08:07:43,7 | 14 dk 46 sn (5 dk'sı bakış penceresi) |
| M | Gerçek para koşulu: B `mismatch=1` 06:32:22 (1 dk grubu); A `held_rows=2` (2 dk grubu, S1 sonrası) | PARA ALARMI, sonra ÇÖZÜLDÜ; e-postada "Başladı" / "Çözüldü" doğru | B: 06:33:27 Telegram "💰 PARA ALARMI (1) • [KRİTİK] Defter İle Zincir Uyuşmuyor — …" + e-posta "[Skinora] PARA ALARMI (1)" ("Başladı: 2026-12-13 06:33 UTC"); koşul 06:34:12'de bitti → 06:38:27 "✅ ÇÖZÜLDÜ (1)" + e-posta "[Skinora] Para alarmı çözüldü" (yalnız "Çözüldü: 2026-12-13 06:35 UTC", "Başladı" yok). A: 07:17:54 PARA ALARMI, 07:22:53 ÇÖZÜLDÜ (Telegram + e-posta, "Çözüldü: 07:21") | — |

Ayıklanan bir koşu: A'da 07:22:30'da başlatılan 1 dk denemesi enjekte edilmemiş 3 hatayla (07:20:12–07:20:27) karıştı — aynı dakikada bu bilgisayarda testler koşuyordu, Grafana'nın sorguları 07:18–07:21 arası kaydı; uyarı 07:30:14'te geldi (o hatalardan 9 dk 59 sn, enjekte edilenden 7 dk 6 sn sonra). Sayılmadı; A'da 07:41:30'da yeniden koşuldu (S4). Gözlem: aralarında 2 dk 41 sn olan iki hata dizisi 3 dk'lık iç pencerede tek kesintisiz hata sayıldı — tasarım gereği.

**Bozmalar** (`bozma.py`: tek değişiklik → `dotnet test … --no-build --filter FullyQualifiedName~NotificationAlertingProvisioningTests` (265 test) → dosya yedekten geri; sonda `git status` yalnız bu turun değişiklikleri):

| # | Bozma | Sonuç |
|---|---|---|
| R1 | İç pencere `[3m]` → `[1m]` (en uzun grup aralığının altı) | ✓ 1 kırmızı — `Watchdog_Windows_SeeALastingFailure_AndNoLockUnderThreeMinutesPages` |
| R2 | İç pencere `[3m]` → `[2m]` | ✓ 1 kırmızı — aynı test |
| R3 | Dış pencere `[6m:30s]` → `[5m:30s]` | ✓ 1 kırmızı — aynı test |
| R4 | Dış pencere `[6m:30s]` → `[4m:30s]` | ✓ 1 kırmızı — aynı test |
| R5 | İzleme `for: 3m` → `2m` | ✓ 1 kırmızı — aynı test |
| R6 | İzleme grubunun aralığı `1m` → `2m` | — yeşil. Doğru: `for: 3m` 2 dk'lık grupta 4 dk sürer, en kısa uyarı yolu 3 dk 30 sn ≥ 3 dk (yalnız gecikme uzar) |
| R7 | `up` terimi silindi (bulgu 6) | ✓ 1 kırmızı — `Watchdog_ReadsGrafanasEvaluationFailures_…` |
| R8 | İzleme `execErrState: KeepLast` | ✓ 1 kırmızı — `EveryRule_KeepsItsLastStateOnAnEvaluationError_ExceptTheWatchdog` |
| B27 | E-posta gövdesinden "Çözüldü:" satırı silindi | ✓ 1 kırmızı — `ContactPoints_EveryReceiverSpeaksTurkish` |
| B27b | Çözülen alarma yeniden "Başladı" yazıldı (bulgu 2) | ✓ 1 kırmızı — aynı test |
| B28 | Başlık "Ledger Does Not Match The Chain" | ✓ 1 kırmızı — `RuleTexts_AreTurkish_AndSafeForTelegramHtml` |
| B32 | "[İZLEME]" → önem derecesi | ✓ 1 kırmızı — `ContactPoints_EveryReceiverSpeaksTurkish` |

### Tur 3 — ✗ FAIL (`b01872e9`) → düzeltme: bu turun tek düzeltme commit'i (PR #399, "T172j: doğrulama tur 3 düzeltmeleri")

| # | Seviye | Bulgu | Düzeltme |
|---|---|---|---|
| 1a | S1 (para dışı, uyarı kanalı) | İzleme kuralını da düşüren 3–6 dk'lık kilit uyarı + ÇÖZÜLDÜ üretiyordu (3 dk 20 sn'lik tümden kilit ölçüldü): `execErrState: Alerting` + `for: 3m` | Sahip kararı (2026-12-13): tümden kilitte de eşik 6 dk; bedel Prometheus düşünce ~3,5 yerine ~6,5 dk. **İki kural** (aşağıda neden): sayaç kuralı `grafana-rule-evaluation-failing` artık `KeepLast` (pencere ve `for` aynı: `[3m]`, `[6m:30s]`, `for: 3m`; `up` terimi çıktı); yeni `grafana-alerting-unavailable` ("Alarm Kuralları Hiç Çalışmıyor Ya Da Grafana İzlenemiyor"): `(max(up{job="skinora-grafana"}) or vector(0)) < bool 1`, `for: 6m`, `execErrState: Alerting`, pencere okumaz, aynı grup, uyarı kanalı |
| 1b | S1 | Aralıklı kısa kilitler (aralarında < ~2 dk 45 sn) tek hata sayılıp uyarı üretiyor | Yönetici kararı: davranış kalır (kurallar o sürede tekrar tekrar kör). Kural açıklaması, 05 §9.3, §P.4, kriter (2) ve `rules.yml` yorumu bunu açıkça yazıyor; yeni düzende yeniden ölçüldü (Y10) |
| 2 | S4 | Gecikme metinleri ölçülenden dar ("~9,5 dk") | Açıklama, 05, §P.4, kriter (2): "~9–11 dk" (hesap en çok 10 dk 45 sn; tur 2 ve 3 ölçümleri 9 dk 25 sn – 10 dk 34 sn); öteki kural için "~6,5–7,5 dk" |
| 3 | S4 | "~6 dk kesintisiz hata uyarı üretir" her hizada doğru değil (tam 6 dk'lık hata uyarı üretmedi) | Sayaç kuralı için "hizaya göre ~6,5–7,5 dk kesintisiz hata gerekir" ve hesabı (en iyi hizada 5 dk 30 sn); öteki kural için "6 dk'dan uzun, 7 dk her hizada yeter" |
| 4 | S4 | Testler gecikmenin üst sınırını denetlemiyordu; `GF_SMTP_FROM_NAME` sabit değildi | `Watchdogs_PageOnlyOnAboutSixMinutesOfFailure_WithinTheirLongestDelay`: dış adım ≤ 30 sn; sayaç kuralında en kısa uyarı ≥ 5 dk 30 sn ve en uzun gecikme (kazıma + dış + tik + `for` + kök `group_wait`) ≤ 11 dk; öteki kuralda `for` ≥ 6 dk ve en uzun gecikme (tik + `for` + `group_wait`) ≤ 7 dk 30 sn. `UnavailableWatchdog_ReadsGrafanasScrape_WithNoWindow_OnTheWarningChannel` ifadeyi (pencere yok) sabitler. Compose testi gönderen adını "Skinora Alarmları"na sabitler |

**Neden doğrulayıcının önerisi (`[3m:30s]` + `for: 6m`, tek kural) değil — ölçüldü.** Grafana bir kuralın "Pending (Error)" durumunu kilit bittikten sonraki **doğru** değerlendirmelerle sürdürür; bekleme başlangıcı korunur. Tek kural hem kendi hatasında ateşlenip hem pencere okuyunca, kilit sırasındaki hatalı tikler ve kilitten sonra pencerenin hâlâ verdiği doğru tikler toplanır. Öneriyle 3 dk 20 sn'lik tümden kilit (B0, aşağıda): "Pending (Error)" 10:30:10 → kilit bitti, "Pending" 10:34:10 → "Alerting" 10:36:10 → Telegram 10:36:43 UYARI. Yani öneri 1a'yı kapatmıyordu. Çözüm iki yolu ayırmak: kendi hatasında ateşlenen kural pencere okumaz (kilit biter bitmez Normal), pencere okuyan kural kendi hatasında son durumunda kalır (kilit sırasında Pending'e bir şey eklenmez). Sayaç kuralının kilitten sonraki "kuyruğu" en çok 3 doğru tiktir (tikler "kilit sonu" ile "son hata + 3 dk" arasında; `for: 3m` 4 ister) — ölçüldü: 3 dk 20 sn'lık kilitten sonra 0 ve 1, 5 dk'lık kilitten sonra 2, 7 dk'lık kilitten sonra 3 tik Pending, sonra Normal.

**Hesap** (`Watchdogs_…` aynısını `rules.yml`, `prometheus.yml`, `policies.yml`'den yeniden türetir):
- Sayaç kuralı, en kısa uyarı: dış 6 dk − iç 3 dk − adım 30 sn + `for` 3 dk = 5 dk 30 sn (en iyi hiza); ölçümde 6 dk yetmedi (doğrulama tur 3 Y8): "~6,5–7,5 dk". En uzun gecikme: kazıma 15 sn + dış 6 dk + tik 1 dk + `for` 3 dk + `group_wait` 30 sn = 10 dk 45 sn.
- `grafana-alerting-unavailable`: `for: 6m` 1 dk'lık grupta art arda 7 hatalı (ya da `up` 0) değerlendirme → 6 dk'dan uzun hata; gecikme tik ≤ 1 dk + 6 dk + `group_wait` 30 sn = 6 dk 30 sn – 7 dk 30 sn.

**Yerel ölçüm (bu tur, Grafana 11.3.0 + Prometheus v2.53.3).** Kurulum doğrulayıcının tur 3 araçları (`harness.mjs`, `stack.sh`, `ctl.py`, `g.py`, `inst.py`, `ticks.py`; adlar `t172j-fix3-*`): iki bağımsız yığın A ve B, ağlar `t172j-fix3-net-a/b`; Grafana ve Prometheus `--memory 256m`, Grafana `first-boot.sh` ile, `GF_DATABASE_WAL=true`, gönderen "Skinora Alarmları"; provisioning dalın dosyaları değiştirilmeden (yalnız `contactpoints.yml` yer tutucuları sahte değerle), Prometheus dalın `prometheus.yml`'si (yapılandırma dizini bağlandı, `--web.enable-lifecycle` — Y9 için yeniden yükleme). Gerçek Telegram, e-posta, Steam ya da zincire istek gitmedi; deneme yayınına ve Shopfolio'ya dokunulmadı. A: 52 kural, `Skinora Alerting Watchdog` grubunda 2, 51 KeepLast + 1 Alerting, yinelenen `uid` yok. **Hizalar:** A — izleme tiki :30, 1 dk para grubu :50, 2 dk grubu çift dakikalarda :50, Grafana kazıması :04 / :19 / :34 / :49. B — izleme tiki :10, 1 dk para grubu :50, 2 dk grubu çift dakikalarda :30, kazıma :11,7 / :26,7 / :41,7 / :56,7. Gecikme = ilk hatalı değerlendirme (ya da ilk başarısız kazıma, Prometheus'un durması) → Telegram.

| # | Durum | Beklenen | Görülen | Gecikme |
|---|---|---|---|---|
| B0 | B, **doğrulayıcının önerisi** (tek kural, `[3m:30s]`, `for: 6m`, `Alerting`): bütün sorgular 10:30:05–10:33:25 (3 dk 20 sn) | Öneri doğruysa bildirim yok | ✗ "Pending (Error)" 10:30:10 → "Pending" 10:34:10 → "Alerting" 10:36:10 → Telegram 10:36:43 UYARI; Normal 10:37:10. Öneri reddedildi; B sonra dalın son hâliyle yeniden kuruldu (aynı veri birimi) | — |
| Y1 | A, bütün sorgular (izleme dahil) 10:30:05–10:33:25 (**3 dk 20 sn**) | Bildirim yok | ✓ `grafana-alerting-unavailable` "Pending (Error)" 10:30:30 → Normal 10:33:30 (4 hatalı tik); sayaç kuralı "Normal (Error, KeepLast)", hiç Pending olmadı. Bildirim yok | — |
| Y2 | A, bütün sorgular 10:41:05–10:46:05 (**5 dk**) | Bildirim yok | ✓ "Pending (Error)" 10:41:30 → Normal 10:46:30 (6 hatalı tik); sayaç kuralı kilitten sonra Pending 10:47:30 → Normal 10:49:30 (2 doğru tik). Bildirim yok | — |
| Y3 | B, bütün sorgular 10:44:05–10:49:05 (**5 dk**) | Bildirim yok | ✓ "Pending (Error)" 10:44:10 → Normal 10:49:10; sayaç Pending 10:50:10 → Normal 10:52:10. Bildirim yok | — |
| Y4 | A, bütün sorgular 10:53:05–11:00:05 (**7 dk**) | Uyarı, sonra ÇÖZÜLDÜ; ikinci uyarı yok | ✓ "Pending (Error)" 10:53:30 → "Alerting (Error)" 10:59:30 → Telegram 11:00:00,0 "⚠️ UYARI (1) • [UYARI] Alarm Kuralları Hiç Çalışmıyor Ya Da Grafana İzlenemiyor — …"; Normal 11:00:30; "✅ ÇÖZÜLDÜ (1)" 11:04:59,9. Sayaç kuralı Pending 11:00:30 → Normal 11:03:30 (3 doğru tik) — ikinci uyarı yok | 6 dk 30 sn (kilit başından 6 dk 55 sn) |
| Y5 | B, bütün sorgular 10:56:05–11:03:05 (**7 dk**) | Y4 gibi | ✓ "Pending (Error)" 10:56:10 → "Alerting (Error)" 11:02:10 → Telegram 11:02:42,9; Normal 11:03:10; ÇÖZÜLDÜ 11:07:42,8. Sayaç Pending 11:03:10 → Normal 11:06:10 (3 tik) | 6 dk 32,9 sn (kilitten 6 dk 37,9 sn) |
| Y6 | A, **1 dk grubu** (`reconciliation-mismatch`) süren hata 11:08:05–11:20:05, gerçek koşul doğru (`mismatch=1`, 11:08:00) | Para alarmı yok (KeepLast); sayaç uyarısı; hata sürerken ÇÖZÜLDÜ yok; hata bitince PARA ALARMI, koşul bitince ÇÖZÜLDÜ | ✓ İlk hatalı değerlendirme 11:08:50. Sayaç Pending 11:15:30 → Alerting 11:18:30 → Telegram 11:19:08,8 "• [UYARI] Alarm Kuralları Çalıştırılamıyor — Bazı alarm kuralları kesintisiz çalıştırılamıyor — o kurallar kör olabilir". İç pencere 11:09:04'ten 11:22:49'a hiç 0 olmadı (1 sn adımlı `query_range`). 11:21:07 "💰 PARA ALARMI (1) • [KRİTİK] Defter İle Zincir Uyuşmuyor" + e-posta "[Skinora] PARA ALARMI (1)"; sayaç ÇÖZÜLDÜ 11:24:05 (hata bittikten sonra); `mismatch=0` 11:23:00 → 11:26:07 para "✅ ÇÖZÜLDÜ" + e-posta "[Skinora] Para alarmı çözüldü" | 10 dk 18,8 sn |
| Y7 | B, **2 dk grubu** (`deposit-refund-daily-limit-held`) süren hata 11:10:05–11:22:05, `held_rows=2` (11:10:00) | Y6 gibi | ✓ İlk hatalı değerlendirme 11:10:30. Pending 11:17:10 → Alerting 11:20:10 → Telegram 11:20:44,3; iç pencere 11:10:41'den hata sonuna kadar hiç 0 değil; hata sürerken ÇÖZÜLDÜ yok. 11:22:41 PARA ALARMI (Telegram + e-posta); sayaç ÇÖZÜLDÜ 11:25:44; `held_rows=0` 11:26:00 → 11:27:41 para ÇÖZÜLDÜ (Telegram + e-posta) | 10 dk 14,3 sn |
| Y8 | A, **Prometheus durdu** (`docker stop` 11:30:00 – `start` 11:38:30) | `grafana-alerting-unavailable` uyarısı; para alarmı yok; dönünce ÇÖZÜLDÜ | ✓ "Pending (Error)" 11:30:30 → "Alerting (Error)" 11:36:30 → Telegram 11:37:02,6; başka bildirim yok (KeepLast). 11:38:30'da Prometheus Grafana'yı henüz kazımamıştı (`up` yok → 1, "Alerting"), Normal 11:39:30, ÇÖZÜLDÜ 11:42:02,6. Sayaç penceresi yeniden başlatmadan sonra hep 0 | 7 dk 2,6 sn (ilk hatalı tikten 6 dk 32,6 sn) |
| Y9 | B, **Grafana kazınamıyor** (hedef `skinora-grafana:3999`, yeniden yükleme 11:32:00; ilk başarısız kazıma 11:32:11, `up` 0) | Uyarı; düzelince ÇÖZÜLDÜ | ✓ Pending 11:33:10 → Alerting 11:39:10 → Telegram 11:39:42,9; hedef geri 11:41:00 → Normal 11:42:10 → ÇÖZÜLDÜ 11:44:42,9 | 7 dk 31,9 sn |
| Y10 | A, **aralıklı kilit**: bütün sorgular dört kez 60 sn (11:45:05, 11:48:05, 11:51:05, 11:54:05 başlangıçlı; aralarında 2'şer dk) | Bulgu 1b, yönetici kararı: sayaç kuralı uyarır (tek hata sayılır); `grafana-alerting-unavailable` uyarmaz | ✓ `grafana-alerting-unavailable` her kilitte 1 hatalı tik "Pending (Error)" → Normal. Sayaç kuralı kilitlerde "(Error, KeepLast)", aradaki doğru değerlendirmelerle Pending 11:52:30 → 11:54:30'da kilitte "Pending (Error, KeepLast)" → Alerting 11:55:30 → Telegram 11:56:05 "Alarm Kuralları Çalıştırılamıyor"; Normal 11:58:30, ÇÖZÜLDÜ 12:01:05 | ilk kilidin başından 11 dk 0 sn |
| Y11 | B, bütün sorgular 11:48:05–11:51:25 (**3 dk 20 sn**, ikinci hiza) | Bildirim yok | ✓ "Pending (Error)" 11:48:10 → Normal 11:52:10 (4 hatalı tik); sayaç kuralı Pending 11:54:10 → Normal 11:55:10 (1 doğru tik). Bildirim yok (12:01'e kadar izlendi) | — |

Toplam: A 11 Telegram + 2 e-posta, B 13 Telegram + 2 e-posta (B0 ve kurulumdan sonraki `DatasourceNoData` dahil). Hiçbirinde `DatasourceError` yok; para alarmı yalnız gerçek koşulda geldi; uyarılar e-postaya gitmedi. Gözlem (bulgu değil): B'de "[İZLEME] Backend Cevap Süresi Yüksek — veri gelmiyor" kurulumdan sonra ve 11:05:05'te yeniden geldi — sahte yığında backend'in histogram metriği yok (`DatasourceNoData`; doğrulama tur 3 Y12 ile aynı, bu değişiklikle ilgisiz).

**Bozmalar** (`bozma_fix3.py`: tek değişiklik → `dotnet test … --no-build --filter FullyQualifiedName~NotificationAlertingProvisioningTests` (270 test; compose bozmasında `node --test scripts/compose-exposure.test.mjs`) → dosya geri; sonda `git status` yalnız bu turun değişiklikleri). 19/19 kırmızı:

| # | Bozma | Sonuç |
|---|---|---|
| R1 | Sayaç kuralı `for: 3m` → `30m` | ✓ 1 kırmızı — `Watchdogs_PageOnlyOnAboutSixMinutesOfFailure_WithinTheirLongestDelay` (gecikme > 11 dk) |
| R2 | Dış pencere `[6m:30s]` → `[30m:30s]` | ✓ 1 kırmızı — aynı test |
| R3 | Dış adım `30s` → `2m` | ✓ 1 kırmızı — aynı test |
| R4 | Dış pencere → `[4m:30s]` | ✓ 1 kırmızı — aynı test (en kısa uyarı < 5 dk 30 sn) |
| R5 | Sayaç kuralı `for: 2m` | ✓ 1 kırmızı — aynı test |
| R6 | Sayaç kuralı `execErrState: Alerting` | ✓ 1 kırmızı — `EveryRule_KeepsItsLastStateOnAnEvaluationError_ExceptTheUnavailableWatchdog` |
| R7 | `grafana-alerting-unavailable` `for: 30m` | ✓ 1 kırmızı — `Watchdogs_…` (gecikme > 7 dk 30 sn) |
| R8 | `grafana-alerting-unavailable` `for: 5m` | ✓ 1 kırmızı — `Watchdogs_…` (< 6 dk) |
| R9 | `grafana-alerting-unavailable` `execErrState: KeepLast` | ✓ 1 kırmızı — `EveryRule_KeepsItsLastState…` |
| R10 | `grafana-alerting-unavailable` ifadesi pencereli (`min_over_time(…[3m:30s])`) | ✓ 1 kırmızı — `UnavailableWatchdog_ReadsGrafanasScrape_WithNoWindow_…` |
| R11 | `up` terimi `< bool 1` → `> bool 1` | ✓ 1 kırmızı — aynı test |
| R12 | `up` terimi `or vector(0)` → `or vector(1)` | ✓ 1 kırmızı — aynı test |
| R13 | İzleme grubu `interval: 1m` → `2m` | ✓ 1 kırmızı — `Watchdogs_…` (tur 3 B20 artık kırmızı) |
| R14 | İç pencere `[3m]` → `[2m]` | ✓ 1 kırmızı — `Watchdogs_…` |
| R15 | Compose `GF_SMTP_FROM_NAME=Skinora Alerts` | ✓ compose testi 1 kırmızı |
| R16 | Kök politika `group_wait: 30s` → `5m` | ✓ 1 kırmızı — `Watchdogs_…` |
| R17 | `grafana-alerting-unavailable`'a `category: money` | ✓ 3 kırmızı |
| R18 | Sayaç kuralından `execErrState` silindi | ✓ 1 kırmızı — `EveryRule_KeepsItsLastState…` |
| R19 | Sayaç kuralına `up` terimi geri eklendi | ✓ 1 kırmızı — `Watchdog_ReadsGrafanasEvaluationFailures_…` |

### Tur 4 — ✓ PASS (`5cb0677b`, yalnız S4) → kapanış: bu turun tek kapanış commit'i (PR #399, "T172j: doğrulama tur 4 S4 kapanışı")

Para kuralları, iki izleme kuralının ifadesi, penceresi, `for`'u ve `execErrState`'i değişmedi; yalnız metin, belge ve test.

| # | Seviye | Bulgu | Kapanış |
|---|---|---|---|
| 1 | S4 | Bütün kurallar (sayaç kuralı dahil) düşüp yalnız `grafana-alerting-unavailable`'ın `up` sorgusu cevap alırsa iki izleme kuralı da susar (yalnız seçici, yapay hata enjeksiyonuyla görüldü, 10 dk uyarı yok) | Yönetici kararı: davranış kalır, belgelendi. 05 §9.3 ve DEPLOY_RUNBOOK §P.4'te "İki izleme kuralının birlikte sustuğu durum": ne zaman olabilir (tahmin: Prometheus yalnız ağır sorgulara cevap veremezken), para alarmı kalıcı susmaz (değerlendirme dönünce çalar), elle görme (kural listesinde "(Error, KeepLast)", sayaç kuralı da öyleyken öteki Normal). Sayaç kuralının açıklaması ve `rules.yml` yorumu "öteki kural yalnız kendisi de düşerse ya da Grafana kazınamazsa bildirir" diye düzeltildi; §P.4'teki "bütün kurallar düşünce … aşağıdaki kural bildirir" cümlesi de |
| 2 | S4 | `grafana-alerting-unavailable` açıklaması "hata biter bitmez ÇÖZÜLDÜ gelir" diyordu | Açıklama: "bir sonraki değerlendirmede Normal'e döner; ÇÖZÜLDÜ mesajı 5 dk'lık grup aralığı yüzünden ~3–5 dk sonra gelir". §P.4'e ölçülen aralık eklendi (3 dk 1 sn – 4 dk 33 sn); başka belgede aynı ifade yok |
| 3 | S4 | Repo MEMORY ve IMPLEMENTATION_STATUS T172j satırları tur 2 düzenini anlatıyordu; DEPLOY_RUNBOOK başlığı 158 karakter | İki kayıt iki kurallı düzene çekildi, durum ◐ ((7) kurulum bekliyor; eski "Son güncelleme" STATUS_CHANGELOG'a taşındı). Runbook başlığı tek cümle, ≤ 150 karakter; çıkarılan §K.10 ayrıntısı DOC_CHANGELOG'da |
| 4 | S4 | E-posta gövdesindeki etiketler testte sabit değildi ("Özet:" → "Summary:" yeşil kaldı) | `ContactPoints_EveryReceiverSpeaksTurkish` "Özet:", "Açıklama:", "SÜREN (", "ÇÖZÜLEN (" satırlarını sabitler. Bozma (her biri tek değişiklik, 270 test): "Özet:" → "Summary:", "Açıklama:" → "Description:", "SÜREN (" → "FIRING (", "ÇÖZÜLEN (" → "RESOLVED (" — dördü de 1 kırmızı |

Testler: `NotificationAlertingProvisioningTests` 270/270, Monitoring 344/344 (LocalDB, `--no-build`), `node --test "scripts/**/*.test.mjs"` 303/303, `dotnet format --verify-no-changes --severity error` temiz.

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

## Deneme yayınına kurulum (kriter 7, 2026-12-13)

- Kurulum öncesi: E2E run 49124097259 (`e40258a6`) 12 bacağın 12'si success; `node scripts/e2e-due.mjs --deploy --target e40258a6` → "GEREKMİYOR". Kurulum sahip onayıyla ("Evet, kur").
- Yapılan: VPS'e git bundle ile `e40258a6`; `$TRIAL build skinora-backend skinora-frontend` (15:28–15:56Z); `$TRIAL up -d --wait` (15:57–15:59Z); `$TRIAL up -d --wait --force-recreate skinora-grafana-provisioning skinora-grafana skinora-prometheus` (16:00Z). Veritabanı değişikliği yok.
- Kontroller: 15 sürekli servis Up/healthy; §P.6 satır 9: `up{job="skinora-grafana"}` = 1, `grafana_alerting_rule_evaluation_failures_total{org="1"}` = 0; Grafana'da 52 kural yüklü (`sum(grafana_alerting_rule_group_rules)` = 52); `grafana.db-wal` var; `GF_DATABASE_WAL=true`, `GF_SMTP_FROM_NAME=Skinora Alarmları`; Grafana günlüğünde hata/uyarı yok; `/tr` 200.
- **Ölçülen tuzak:** backend yeniden oluşunca reverse-proxy (nginx) eski backend IP'sinde kaldı; `/api/*` ~5 dk 502 verdi (günlük: `connect() failed (111) … upstream: http://172.30.161.8:5000`). `$TRIAL restart skinora-reverse-proxy` sonrası `/api/health` 200. Çözüm DEPLOY_RUNBOOK §K.10 "Kod güncelleme (sunucuda)" adımlarına yazıldı.

## Known Limitations / Follow-up

- E-postada iki satır İngilizce kalır: üstteki sayı satırı ("1 firing alert instance" / "1 resolved alert instance") ve alt bilgi ("© Grafana Labs. Sent by Grafana v…") — Grafana'nın hazır HTML çerçevesi (`public/emails/ng_alert_notification.html`); değiştirmek her imaj yükseltmesinde eşitlenecek bir kopya gerektirir, yapılmadı (tur 2 bulgu 3).
- Birkaç kuralın süren hatası ~9–11 dk'da, bütün kuralların hatası (Prometheus düşük, Grafana tümden kilitli) ya da Grafana'nın kazınamaması ~6,5–7,5 dk'da duyulur (tur 1'de 7–8,5 ve ~3,5 dk; sahip kararıyla, 6 dk'dan kısa kilit sessiz kalsın diye). `skinora-grafana` işi yapılandırmadan silinirse Prometheus eski seriyi 5 dk daha gösterir: uyarı o kadar gecikir (tur 2'de ölçülen 14 dk 46 sn, o zamanki `for`'la).
- Aralıklı kısa kilitler (aralarında ~2 dk 45 sn'den kısa boşluk) tek hata sayılır ve sayaç kuralının uyarısını getirebilir — yönetici kararıyla kalır (tur 3 bulgu 1b).
- 6–7 dk'lık tümden kilitte uyarı hizaya bağlıdır (7 hatalı tik gerekir); 7 dk her hizada yeter.
- Değerlendirme hatası sayacı kural adı taşımaz: uyarı "bir kural çalışmıyor" der, hangisi olduğunu Grafana arayüzünden bakmak gerekir.
- Grafana tümden düşerse bildirim gönderemez — kalp atışı (Healthchecks) kapsar. Grafana çalışıp yalnız kazınamıyorsa izleme kuralı tur 2'den beri uyarır (`up` 0 ya da seri yok).
- Provisioning dosyadan silinen kuralı Grafana silmez; eski "Skinora Alerts" klasörü boş kalır.
- Bildirim grubu daha önce gönderim yaptıysa yeni alarm `group_interval` (uyarı/para 5 dk) kadar gecikebilir (Ölçüm 4c) — davranış değişmedi, eskiden de böyleydi.
- CI yol süzgeci: `scripts` süzgecinde `infra/grafana` yok — yalnız `infra/` değişen bir PR'da `dashboard-metrics.test.mjs` koşmaz (bu PR compose ve `scripts/` değiştirdiği için koşar). Ayrı iş.
- Heartbeat Türkçesi sahip kararına bırakıldı (yukarıda).

## Notlar

- **Working tree:** temiz (worktree `C:\projects\Escrow-T172j`, origin/main `4cf87640`; ana checkout'taki izlenmeyen `sh.exe.stackdump`'a dokunulmadı).
- **Main CI startup:** `48887672425` CI success, `48887672250` Docker Publish success (`4cf87640`); `48385685490` CI success (`ad1ae59f`).
- **Dış varsayımlar:** (1) `execErrState: KeepLast` Grafana 11.3.0'da var ve hatada durumu korur — Ölçüm 2. (2) `for` hata durumunda da sayılır — Ölçüm 3. (3) Metrik adları ve etiketleri — Ölçüm 5. (4) `DatasourceNoData` kural etiketlerini taşır — Ölçüm 6. (5) Provisioning `$AD`'ı ortam değişkeni sayar — şablonda `$` yok, testle. (6) Healthchecks metinleri — `healthchecks/healthchecks` deposunun kaynak dosyaları okundu (`gh api`).
- Yerel deneme konteynerleri (`t172j-grafana`, `t172j-prom`, `t172j-upg`), birim ve ağ iş sonunda `docker rm -f -v` / `docker volume rm` / `docker network rm` ile silindi; `prune` kullanılmadı. Entegrasyon testi gerekmedi.
