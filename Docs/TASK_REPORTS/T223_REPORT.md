# T223 — Kendini yeniden kuran işler ölünce geri gelir (⚠ PARA)

**Faz:** F10 | **Durum:** ⏳ Yapım bitti, bağımsız doğrulama bekliyor | **Tarih:** 2026-12-29

---

## Sorun

Outbox dağıtıcısı, süre tarayıcısı ve heartbeat her turun sonunda kendini yeniden zamanlar; yalnız backend açılışında başlatılırlardı. Hangfire zamanlanan işi kuyruğa koyamazsa zincir backend yeniden başlayana kadar ölüydü: kesinleşen ödeme işlemi ilerletmez, bildirim çıkmaz, süresi dolan işlem kapanmaz.

## E2E koşusunda gerçekte ne oldu (52446445384, ilk deneme)

Talimattaki çıkarım ("iş `FailedState`'e taşındı, zincir öyle öldü") günlükle **kısmen** örtüşüyor:

| Saat | Günlük | Ne gösterir |
|---|---|---|
| 04:52:26 | `5 state change attempt(s) failed… moving job to the FailedState` (yalnız bir kez) | Ölçüldü. Ama Hangfire bu geçişi de aynı kopuk bağlantıyla yazar (1.8.18 kodu), o da düşer: iş büyük olasılıkla `Failed` değil **`Scheduled` kaldı** |
| 04:53:32 | `DelayedJobScheduler recovered from the Faulted state after 00:01:06` | Sonraki yoklama bir dakika bekleyip vazgeçti: süre, zamanlayıcı kilidinin zaman aşımıyla aynı |
| 04:54:01 → 04:56:02 | Ödeme `CONFIRMED`; işlemi dakikalık tarama tamamladı, `PayoutCompletedConsumer` hiç çalışmadı | Outbox 2 dakikadan uzun süre ölüydü; düzenli işler çalışıyordu |

**Çıkarılan neden:** kopan bağlantının sunucudaki oturumu açık kaldı ve `HangFire:locks:schedulepoller` kilidini tuttu. O sürede yalnız üç zincir değil, **hiçbir gecikmeli iş** çalışmaz; Hangfire bunu yalnız Debug düzeyinde yazar. LocalDB'de denendi: oturum yalnız kapatılınca zincir ~11 sn'de döndü; kilit başka oturumda tutulunca aynı iki günlük satırı çıktı ve outbox, kilit bırakılana kadar (~143 sn) ölü kaldı. E2E'de kilidi kimin tuttuğu doğrudan **görülmedi**, 66 saniyelik süreden çıkarıldı.

Bu yüzden iki yol da onarıldı: `Failed` kalan halka ve kilidi takılan zamanlayıcı.

## Yeniden üretim (kriter 1; ayrı commit `4f52a8f6`)

Değişmemiş kod, gerçek Hangfire SQL Server deposu, gerçek üç iş ve gerçek açılış kancaları: **9/9 kırmızı** — halka `Failed` olunca üç zincir de duruyor (3), zamanlayıcı kilidi tutulunca üçü de duruyor (3), yeniden başlatma zinciri çoğaltıyor (3; **4 açılış → 4 zincir**). Çoğalmanın nedeni: kilidi alamayan halka da kendini yeniden kuruyordu; tarayıcının kilidi hiç yok.

## Yapılan İşler

- **Kurtarma** (`DelayedJobRescuer`): vakti 20 sn geçmiş gecikmeli işi ve zamanlayıcının vazgeçtiği işi (son 1 saat, sebep metniyle) kuyruğa koyar. Zincirlerle sınırlı değil, bütün gecikmeli işler.
- **Bekçi** (`JobChainKeeper`, 10 sn): kurtarmayı koşar, 2 dakika susan zincire yeni halka verir, ölçümleri yayımlar.
- **Tek zincir** (`JobChainFilter`): halka kuşak numarası taşır, numara bir kez çalışır; fazla zincir kendiliğinden biter. Eski sürümden kalan numarasız halkalar da.
- **Alarm:** `job-chain-stopped`, `outbox-not-draining`, `job-scheduler-stalled` (kritik, para). Uygulama panosuna iki panel.

### Neden `IHostedService` döngüsü (kriter 2)

| Seçenek | Karar |
|---|---|
| Hangfire yinelenen işi | **Hayır.** Onu dağıtan yoklama da bütün veritabanına ait tek kilide bağlı (`recurring-jobs:lock`); aynı kopma ikisini birden durdurur. Üst üste beş hatada Hangfire işi kapatır |
| `IHostedService` döngüsü | **Seçildi.** Kilit istemez, her turda yeni bağlantı açar, halkayı gecikmeli değil doğrudan kuyruğa koyar. Döngüden çıkan hata yakalanır (yoksa .NET konağı kapatırdı). Birden çok örnek koşabilir, fazla halkayı süzgeç bitirir |
| Aralığı uzatmak, `Schedule`'ı yeniden denemek | Hayır: hata işin içinde değil, sonrasında |

İşin kendi kilidi de ölü oturumda kalabilir; Hangfire onu **15 dakika** beklerdi. Kurtarıcı kilidi önce 1 sn'yle kendisi ister, alamazsa işi geçer; zinciri 2 dakikada yeni halka kurtarır.

## Tek seferlik zamanlanan işler (kriter 5)

| İş | T223'ten önce ikinci yol | Şimdi |
|---|---|---|
| Ödeme süresi dolması (`ITimeoutExecutor`) | Süre tarayıcısı — ama o da aynı hatayla ölüyordu | Kurtarıcı + tarayıcı |
| Ödeme aşamasının süre uyarısı (`IWarningDispatcher`) | **Yoktu** (tarayıcı yalnız teslim aşamasını uyarır) — süreyi etkileyen boşluk | Kurtarıcı |
| Ertelenen bildirim (30 dk / 1 sa / 4 sa) | **Yoktu** (süpürücü yalnız `PENDING`'e bakar) | Kurtarıcı |
| Bildirim tesliminin 2.+ denemesi | **Yoktu** | Kurtarıcı |
| Bildirim tesliminin ilk denemesi | 2 dakikalık süpürücü | Aynı |
| Fiyat yenileme | Sonraki okuma yeniden ister | Aynı |
| Düzenli işlerin otomatik yeniden denemesi | Sonraki tur | Kurtarıcı da |
| `SettlementVerificationJob`, `PaidTransactionCompleter`, `EnsurePostCancelMonitorJob` | Tek seferlik değil, düzenli iş; sonraki tur | Aynı (düzenli zamanlayıcı takılırsa alarm; backlog `RecurringJobsHaveNoRescuer`) |
| Üç zincir | Yalnız yeniden başlatma | Kurtarıcı + bekçi |

Kurtarılan ödeme süresi işi geç çalışır; iş durumu ve süreyi çalıştığı anda yeniden denetlediği için erken ya da yanlış iptal etmez.

## Kabul Kriterleri Kontrolü (yapım)

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Yeniden üretim | ✓ | Yukarıda; `4f52a8f6` |
| 2 | Kendiliğinden geri gelir, aynı hatayla ölmez | ✓ | `AChainWhoseNextLinkFailed_…`, `AChainRuns_WhileADeadSessionHolds…` (zamanlayıcı kilidi, halkanın kilidi, talep kilidi), `AChainWithNoNextLink_IsGivenOne`, `ChainsNobodyStarted_AreStarted`. En kötü gecikme: 20–30 sn (kurtarma) ya da ~2 dk (yeni halka) |
| 3 | İkinci zincir doğmaz | ✓ | `RestartsDoNotMultiplyTheChain` (4 açılış → 1), `InstancesStartedTogether_ShareOneChain`, `LinksLeftByTheOldCode_EndInOneChain`, `ARunLongerThanTheStopLimit_…`, `HealthyChains_AreNeitherRescuedNorRevived` |
| 4 | Birikmiş outbox sırasıyla, bir kez | ✓ | `ARevivedOutbox_DeliversTheBacklogInOrder_Once` (120 kayıt) |
| 5 | Tek seferlik işler | ✓ | Yukarıdaki tablo; `APaymentTimeoutAndItsWarning_RunOnce_…` |
| 6 | Görünürlük ve alarm | ✓ | `JobChainAlarmTests`: gerçek bekçi, gerçek ölçümler, `rules.yml`'deki eşik; üç alarm da çalıp susuyor, bekçi durunca da çalıyor. Grafana'nın kendisinde koşulmadı |
| 7 | O1 | ✓ | Üç işin kodu değişmedi (yalnız yorum ve günlük metni); aralıklar aynı. Tek fark: fazla zincirler biter |
| 8 | Belgeler | ✓ | 09 §13.4, §13.5; 05 §4.4, §5.1, §9.2, §9.3; DEPLOY_RUNBOOK §R, §P.4, §K.10 |
| 9 | Bozma | ✓ | Aşağıda |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Unit | ✓ 3.669/3.669 | CI "3. Unit test" süzgeci, bütün çözüm |
| Zincir testleri | ✓ 23/23 | Gerçek SQL Server (LocalDB), `SelfReschedulingChainTests` |
| Integration — API | ✓ 1.397/1.397 | LocalDB. İlk koşuda 11'i LocalDB bağlantı zaman aşımıyla düştü (üç görev aynı sunucuyu kullanırken, 20 sn'lik tek pencerede); yeniden koşuda hepsi yeşil |
| Integration — Platform | ✓ 77/77 | Heartbeat dahil |
| Integration — Transactions, süre işleri | ✓ 147/147 | 2'si aynı nedenle düştü, sınıfları yeniden koşuldu: 40/40 |
| Grafana | ✓ 39/39 | `scripts/grafana/*.test.mjs` |
| `dotnet format --verify-no-changes --severity error` | ✓ temiz | İlk push'tan önce |

## Bozma tablosu

Her koruma tek tek bozuldu, testler koşuldu, dosya geri alındı. **22/22 kırmızı.** M19 ilk koşuda yeşil kaldı (bir saatlik sınırın testi yoktu); test eklendi, yeniden koşuldu.

| # | Bozma | Kırmızı olan |
|---|---|---|
| M1 | Kuşak denetimi yok | 8: yeniden başlatma (3), birlikte açılan örnekler, eski kodun halkaları, `Admits` (3) |
| M2 | Talep kilidi alınamazsa halka düşer | `…HoldsItsClaimLock` |
| M3 | Vakti geçen iş kurtarılmaz | `APaymentTimeoutAndItsWarning_…(givenUp: False)` ¹ |
| M4 | Vazgeçilen iş kurtarılmaz | `APaymentTimeoutAndItsWarning_…(givenUp: True)` ¹ |
| M5 | 1 sn'lik iş kilidi yok (Hangfire 15 dk bekler) | `…WhenTheWaitingLinkItselfIsLocked` |
| M6 | Susan zincir yeniden başlatılmaz | 5: halkasız zincir (3), hiç başlatılmayan, kilitli halka |
| M7 | Süren uzun tur denetimi yok | `ARunLongerThanTheStopLimit_…` |
| M8 | Vazgeçme sebebi süzülmez | `AJobThatFailedInItsBody_…` |
| M9 | Vakti gelmemiş iş de alınır | `HealthyChains_…`, `…OneThatIsNotDue…` |
| M10–M12 | Bekçi kaydı yok · süzgeç kaydı yok · bekçi kurtarma adımından önce | `Host_RegistersTheFilterAndTheKeeper_…` |
| M13, M20 | Zincir alarmı başka ölçüme bakar · eşiği 50 dk | `Rule_…` · `ChainStopped_…` (5) |
| M14, M21 | Kuyruk yaşı `FAILED` satırı da sayar · eşiği 50 dk | `OutboxNotDraining_…` |
| M15, M16, M22 | Düzenli · gecikmeli iş takılması bildirilmez · eşik 1 | `SchedulerStalled_…` |
| M17 | `heartbeat` katalogdan çıkar | `EveryJobThatSchedulesItself_…` |
| M18 | Son çalışma yayımlanmaz | `ChainStopped_…` (3) |
| M19 | Bir saatlik sınır yok | `AGivenUpJob_…(65)` |

¹ Üç zincirin testleri M3 ve M4'te yeşil kalır: ikinci yol (2 dakika susan zincire yeni halka) onları yine geri getirir. İki yol birbirinin yedeğidir.

Bozma koşularından ikisi, makine doluyken (üç görev birlikte) ek kırmızı verdi; hepsi veritabanı kurulumu ya da 30 saniyelik bekleme sınırıydı. Tabloda yüksüz koşunun sonucu var; testlerin bekleme sınırı 90 saniyeye çıkarıldı. M9–M12, sonradan değişen kod ve testle yeniden koşuldu.

## Değişen mevcut testler (O1)

- `NotificationAlertingProvisioningTests`: para kuralı listesine üç ad, sayı 40 → 43 (yeni alarm).
- `TestAssemblyModuleInitializer` (test değil, hazırlık): sınama konaklarında bekçinin ilk turu bir gün sonraya alındı; yoksa uç testlerinin paylaştığı tek SQLite bağlantısını okurdu.
- P2P davranış testi değişmedi.

## Kararlar ve emin olunmayanlar (⚠ PARA)

1. **Eşikler (öneri — ⚠):** kurtarma 20 sn, yeniden başlatma 2 dk, alarm 5 dk. Tarayıcının tek turu 5 dakikayı aşarsa `job-chain-stopped` çalar; tur bitince susar.
2. **Süren tur 15 dakika korunur.** Turun ortasında donan (ölmeyen) bir iş 15 dakikadan önce değiştirilmez; alarm 6. dakikada çalar.
3. **Düzenli işler kurtarılmıyor, yalnız alarm.** Aynı hata ödeme gönderimini durdurabilir; elle çözüm §R.3, backlog `RecurringJobsHaveNoRescuer` 🟡. Kapsam dışı bırakıldı; para gecikir, kaybolmaz.
4. **Dağıtıcının kendi kilidi** ölü oturumda kalırsa zincir çalışır ama kuyruk ilerlemez; `outbox-not-draining` yakalar (backlog `DispatcherLockHeldByDeadSession` ⚪).
5. **Failed iş kurtarması Hangfire'ın sebep metnine bakar** (1.8.18). Hangfire yükseltilip metin değişirse bu yol susar; zincirleri 2 dakikalık yol yine kurtarır, tek seferlik işler kurtarılmaz.
6. E2E'de kilidi kimin tuttuğu çıkarımdır (yukarıda).

## Dış varsayım

Hangfire 1.8.18'in davranışı (kilit adları, 1 dakikalık zaman aşımı, `Failed` geçişi, 15 dakikalık iş kilidi) paketin kodu açılarak okundu ve gerçek SQL Server'da denendi.

## Gerçek Uç

Gerçek uç: yok — dış istek atan kod değişmedi.

## Altyapı Değişiklikleri

- Migration: yok.
- Ayar: `appsettings.json` → `JobChainKeeper` (`IntervalSeconds` 10, `DelayedJobGraceSeconds` 20, `ChainStoppedAfterSeconds` 120). `.env` satırı gerekmez.
- Docker: yok. Grafana: üç kural, iki panel (kurulumda Grafana yeniden oluşturulur, §K.10).

## Commit & PR

- Dal: `task/T223-is-zinciri` (taban main `a100ad10`)
- Commit'ler: `4f52a8f6` (kırmızı test), `3c38c914` (düzeltme), `38127b43` (alarmlar), `5745982a` (belgeler), `7e2246c0` (sınır testi), `4d1e0429` (bekçi ilk turunda kurulur: Hangfire deposu olmayan uç testleri konağı açamıyordu; bütün entegrasyon koşusu buldu)
- PR: #PRNO
- CI: yönetici izler

## Known Limitations / Follow-up

- Backlog: `SelfReschedulingChainDies` 🔴 (doğrulama geçince kapanır), `RecurringJobsHaveNoRescuer` 🟡, `DispatcherLockHeldByDeadSession` ⚪.
- §R sorguları sunucuda denenmedi (bağlanma yasağı).

## Notlar

- Başlangıç denetimi: çalışma ağacı temiz; main CI'ın son üç tamamlanan koşusu yeşil (`52446246988`, `52446246932`, `52437566005`).
- LocalDB'de yalnız `T_SelfReschedulingChainTests_*` artıkları silindi; öteki `T_*` veritabanları paralel görevlerin olabilir, dokunulmadı.
- E2E yerelde koşulmadı (Docker kapalı). Düşen E2E işi ikinci denemede yeşil geçti; anlık bağlantı kopması açıklamasıyla uyumlu.
