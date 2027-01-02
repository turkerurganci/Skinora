# T229B — Yalancı alarmlar (⚠ PARA görünürlüğü)

**Faz:** F9 (P2P kolu) · **Durum:** doğrulama tur 1 ✗ FAIL (bulgu 1, S1); düzeltmeler bitti, yeniden doğrulama bekliyor · **Tarih:** 2027-01-02 · **Dal:** `task/T229-alarm-yalanci` · **Taban:** `feature/p2p-canli` (`ab2a9c8c`, T226 birleşti) · **Backlog:** `GrafanaSqliteLockFalseMoneyAlert`, `StackStartReconciliationBeforePaymentServices`

T229'un öteki maddeleri ayrı daldadır (#483). Bu iş T229'un kalan iki maddesi, bir belge maddesi ve T226 doğrulamasının üç notudur.

## Yapılan işler

### 1. Yalancı para alarmı

**Bulunan:** Grafana'nın kendi hatası T172j'den beri para alarmı değildir. Kalan kusur ters yöndeydi: kuralların sonundaki `or vector(0)`, Prometheus bir servisi hiç okuyamadığında "0, sorun yok" diyor, açık para alarmı düzelmeden "ÇÖZÜLDÜ" gidiyordu.

**Yapılan:**
- (Tur 1 öncesi biçim; yenisi "Tur 1 düzeltmeleri"nde.) 47 para kuralında yedek değer yalnız o servis son 3 dakika kesintisiz okunabildiyse geçerlidir; veri yoksa kural son durumunda kalır (`noDataState: KeepLast`). Çökme alarmları (`… Çalışmıyor`) `up`'ı doğrudan okur, onlara koşul eklenmedi.
- Yeni uyarı `monitoring-data-missing` ("İzleme Verisi Gelmiyor", servis başına, Telegram, para alarmı değil). `for: 9m` = sahip kararındaki 6 dakika (2026-12-13) + 3 dakikalık pencere. Mesajda ve runbook §P.4'te yapılacaklar var.
- `outbound` duraklatma göstergesi açılışta 0 yayımlamaz; ilk turdan önce yayımlanan 0 açık alarmı kapatıyordu.
- Bağlantı testi her para kuralında iki koşulu arar; uymayan yeni kural testi düşürür.
- **Kök neden (SQLite kilidi):** WAL kipi T172j'de açılmıştı. `GF_DATABASE_QUERY_RETRIES` 11.3.0'da var, ama WAL açıkken yararı ölçülemedi (kilit satırı yalnız ilk açılıştaki taşımada, orada zaten yineleniyor). Eklenmedi.

### 2. Açılışta boşuna alarm

- Henüz açılmamış servis turu düşürmez: bağlantı kurulamıyor, adı çözülmüyor ya da Ethereum servisi ilk kesin bloğunu okumadı (`FINALIZED_UNKNOWN`). O ağ 15 saniyede bir, turun başından en çok 10 dakika yeniden denenir. Süre dolarsa bugünkü yol işler: iki yeniden okuma, sonra alarm (toplam 11 dakika).
- Öteki ağ beklemez. Beklerken hiçbir sonuç yazılmaz; T226'nın geri yüklediği son sonuç geçerli kalır.
- Zaman aşımı, öteki 5xx'ler, 400, `FINALIZED_STALE` ve tur ortasında kapanan servis bekletilmez.
- `[SkipWhenRunning]`: bekleyen tur, 03:00 turu ve T226 bekçisinin kopyası üst üste binmez; koşan varken gelen atlanır.
- Denetimler, fark hesabı ve eşikler değişmedi.

### 3. Belge

`plan/11_F9.md` T173: işletmeci bilgisinin dolu olması koşulu kalktı, yerine "şirket adı şimdilik yazılmaz" geldi.

### 4. T226 doğrulamasının notları

1. **(⚠ PARA) Süre telafisi:** telafi saati okuduktan sonra aşamaya giren işleme kesinti eklenmez; donmuş satırın saklanan süresi de değişmez.
2. **Bekçinin kendi kilidi:** iş 2 dakikadan uzun gecikmişken kilit alınamazsa uyarı logu kilidin adını yazar. Kilit atlanmaz. Ad runbook §R.3'te.
3. **Aynı anda iki yönetici:** 409 `SETTING_CHANGED_CONCURRENTLY`. Panelde bakım açma/kapama ucunu çağıran ekran yok; bakım ayarları genel ayar ekranından değişiyor. Bu yüzden aynı kod o uca da (AD9) kondu; orada da aynı yarış genel 500 dönüyordu. Ekran iletiyi dört dilde, güncel değerle gösterir.

## Testler

Her düzeltme, testi düzeltmesiz kodda kırmızı görülerek yapıldı.

| İş | Düzeltmesiz kodda |
|---|---|
| Para kuralları | Bağlantı testleri 100 kırmızı |
| Mutabakat beklemesi ve tek tur | 10 kırmızı (`ReconciliationServiceReadinessTests`, `ReconciliationJobOverlapTests`) |
| Süre telafisi | 5/5 kırmızı: 1 saatlik süreye 2 saatlik kesinti ekleniyordu |
| Bekçi kilidi | 1 kırmızı (5 dk gecikme); 1 dk gecikmede log yazılmaz |
| İki yönetici | Backend 11, ekran 1 kırmızı |

Duraklatma göstergesinin testi düzeltmeyle birlikte yazıldı, kırmızısı ayrıca görülmedi.

**Gerçek Grafana 11.3.0 + Prometheus 2.53.3 (yerel, geçici konteyner, kapatıldı):**

| Deneme | Eski kurallar | Yeni kurallar |
|---|---|---|
| Üç servis okunamaz, üç açık para alarmı | Üçü de 1,5 dakika içinde kapandı, "çözüldü" mesajları 3 dakika dolmadan gitti | Açık kaldı ("Alerting (NoData, KeepLast)") |
| 5 dakikalık kesinti | — | "İzleme Verisi Gelmiyor" mesajı yok |
| 14 dakikalık kesinti | — | Mesaj yaklaşık 10 dakika sonra, üç servis için |
| Değerler düzelince | — | Üç para alarmı o zaman kapandı |

**Yerel koşular:** bütün birim testleri 3.730/3.730 (CI süzgeci), TRON servisi 1.001/1.001, Ethereum servisi 1.203/1.203, ön yüz 948 (1 atlanan, eskiden var), Grafana ve compose betikleri 64/64. `dotnet format`, lint ve tip denetimi temiz. İlk tam koşuda süreye bağlı eski bir test (`T158i_Ethereum_Balances_Run_Under_The_Chain_Read_Budget…`) yük altında bir kez düştü, son koşuda geçti.

İlgili entegrasyon sınıfları gerçek SQL Server'da yeşil: süre telafisi, düzenli iş bekçisi, donmuş süreler, bakım uçları, ayar servisi. Tüm entegrasyon takımı yerelde koşulmadı (CI'da).

Değişen eski testler: kural metnini birebir bekleyen beş test dosyası yeni metne çevrildi. Üç bakım yarışı testi istisna yerine 409 sonucunu bekler. `Above_Threshold_Outage_Extends_All_Active_Phase_Deadlines` ilanın oluşturulma anını artık test saatine göre yazar; gerçek saat yazıldığı için ilan kesintiden sonra açılmış görünüyordu.

## Bilinen sınırlar

- Eşiği ilk kez aşıp bekleme süresini doldururken verisi kesilen kural, süre dolunca çalabilir. Doğrulama tur 1'de ölçüldü: `outbound-dispatch-paused` (bekleme 30 dk) veri yokken 01:35:40'ta çaldı. Son gerçek okuma eşiğin üstündeydi; davranış kalır.
- Servis okunuyor ama bir seriyi hiç yayımlamıyorsa kural bunu "sorun yok" sayar (yedek değeri olmayan sekiz kural hariç: onlar son durumunda kalır).
- Bekleyen tur kapanışta kesilirse Hangfire işi yeniden başlatır; tur baştan koşar.
- Mutabakat turu sürerken vakti gelen günlük tur atlanır; koşan tur onun yerine geçer.
- Ayar ekranında yalnız aynı anda kaydetme yakalanır. Yönetici sayfayı açtıktan sonra değişen değerin üstüne yazmak bugünkü gibi mümkündür.
- T175'in "işletmeci bilgisi dolu" koşuluna dokunulmadı; görevde yalnız T173 vardı.

## Tur 1 düzeltmeleri (2027-01-02)

Ölçüm düzeni: gerçek Grafana 11.3.0 + Prometheus 2.53.3, tur 1'deki kural dosyası ile yenisi aynı Grafana'da yan yana, aynı veriyle, 112 dakika (sahte ölçü kaynağı, mesajlar webhook'a). Ayrıca pencere okuyan 19 kural kaydedilmiş serilerle altı senaryoda dakika dakika hesaplandı; 2 saat ve üstü pencereler yalnız böyle ölçüldü. Konteyner yerine aynı sürümlerin ikili dosyaları yerelde çalıştırıldı.

### Bulgu 1 (S1) ve 8 — servis okunamazken "ÇÖZÜLDÜ"

**Yapılan:** eşiğin altındaki değer yalnız servis okunabiliyorken sayılır: son 3 dakikada düşen kazıma yok **ve** kuralın baktığı sürede beklenen cevaplar var (4 dakikada 16'da 14, uzun pencerede %95). Şart hem yedek 0'a hem serinin kendisine uygulanır. Eşiğin üstündeki değer hiç beklemez. Eşik, süre, etiket ve başlıklar aynı.

| Biçim (`rules.yml` başında) | Para kuralları | Önce: veri kesilince / dönünce | Şimdi: veri kesilince / dönünce |
|---|---|---|---|
| 1. Anlık değer (21) | `outbound-awaiting-approval`, `outbound-destination-sanctioned`, `hot-wallet-threshold-breached`, `hot-wallet-monitor-stale`, `reconciliation-mismatch`, `reconciliation-network-failed`, `reconciliation-overdue` (yeni), `admin-money-alarm-raised`, `ethereum-usdt-status`, `ethereum-nonce-conflict`, `ethereum-monitor-refused-events`, `ethereum-transfer-wait`, `outbound-transfer-stuck`, `outbound-transfer-backlog`, `deposit-refund-daily-limit-held`, `outbound-dispatch-paused`, `job-chain-stopped`, `restart-recovery-pending`, `outbox-not-draining`, `recurring-job-closed`, `blockchain-service-degraded` | Durum korunur / Prometheus dönünce geç gelen seri 0 okunur, yanlış kapanır (bulgu 8) | Durum korunur / en az 14 cevap (3 dk 15 sn) olmadan seri yokluğu sağlam sayılmaz |
| 2. Pencere, tek değer (16) | `ethereum-monitor-scan-failing`, `tron-api-errors-high`, `ethereum-webhook-signature-refused`, `tron-quota-projection`, `tron-quota-rejections`, `ethereum-rpc-latency-high`, `ethereum-quota-projection`, `ethereum-quota-rejections`, `ethereum-deposit-balance-mismatch`, `ethereum-deposit-native-eth`, `ethereum-transfer-status-unverified`, `ethereum-gas-estimate-abnormal`, `tron-deposit-refund-limit-refused`, `ethereum-deposit-refund-limit-refused`, `tron-energy-delegation-stranded`, `tron-incoming-transfer-held` | Değer küçülür, ilk altısı yanlış kapanır / pencerede boşluk kalır; tarama, imza ve TRON kota tahmini dönüşten sonra da yanlış kapanır | Durum korunur / pencere yeniden dolana kadar korunur |
| 3. Pencere, etiket başına (3) | `ethereum-rpc-provider-failing`, `job-scheduler-stalled`, `gas-fee-fallback-charged` | Bir örnek düşer, yalnız o kapanır (Grafana'da ölçüldü) / aynı | Örneğin son cevabını sorgu taşır (en çok 1 gün) / pencere dolana kadar |
| 4. Yedek değeri yok (8) | `blockchain-sidecar-down` (`up`'ın kendisi), `ethereum-finalized-stalled`, `tron-solid-block-stalled`, `ethereum-journal-behind-chain`, `ethereum-journal-ack-ahead-of-chain`, `ethereum-wallet-eth-low`, `ethereum-reconciliation-stale`, `reconciliation-run-too-long` | Durum korunur / yeniden başlayan servis 0 yayımlar, yanlış kapanır (bulgu 7) | Durum korunur / değer okunana kadar seri yok, korunur |

**Gerçek Grafana'da (dakika; kesinti 15–35, sorunlar sürüyor):**

| Açık alarm | Eski kurallar | Yeni kurallar |
|---|---|---|
| TronGrid API Hata Oranı Yüksek | 22,9'da yanlış "çözüldü", 43,9'da yeniden çaldı | Açık kaldı |
| Ethereum Ödeme İzleyicisi Taramada Başarısız (kritik) | 28,0'da yanlış "çözüldü" | Açık kaldı |
| Ethereum webhook imzası reddediliyor (kritik) | 33,0'da yanlış "çözüldü", 39,0'da yeniden çaldı | Açık kaldı |
| Ethereum RPC Sağlayıcısı Başarısız (iki sağlayıcıdan biri) | 25,9'da yanlış "çözüldü" | Açık kaldı |
| Öteki açık para alarmları | Açık kaldı | Açık kaldı |

- **Ters yön:** okunamazken başlayan iki sorun (TRON 429, olağan dışı gas tahmini) ve dönüşten 1,5 dakika sonra başlayan sorun (iade tavanı) iki takımda da çaldı: eski 37,9 / 36,0 / 37,9, yeni 38,5 / 36,3 / 38,3. Fark değerlendirme saatinin kaymasıdır; hesapta eşiği ilk aşma dakikası 19 kuralın 18'inde iki takımda aynıdır. `ethereum-quota-projection` 24 saatlik penceresiyle denenen 10 saatte eşiğe çıkmadı, ölçülemedi.
- **Bir iki örnek kaçınca:** altı kazımadan biri düşerken başlayan sorun (yaptırımlı alıcı adresi, 58. dakika) iki takımda da çaldı: eski 60,5, yeni 59,8. Hesapta pencere kuralları da bu durumda gecikmedi.
- **Prometheus 10 dakika kapalı, iki seri 150 sn geç (bulgu 8):** kapalılık 64–74. Eski kurallarda üç alarm yanlış kapanıp yeniden çaldı (sağlıksız servis −76,0 / +77,8; onay bekleyen ödeme, iki ağ −76,5 / +78,5). Yeni kurallarda üçü de açık kaldı, sorun 79'da bitince kapandı.
- **Bedel, kapanışta:** sorun kesinti başlarken bitmişse "ÇÖZÜLDÜ" gecikir. Kesinti başından dakika, eski → yeni: tarama 11 → 34, imza 14 → 34, TronGrid hata 4 → 25, TRON kota tahmini 20 → 77, öteki 1 saatlik kurallar 56 → 77, 2 saatlik 111 → 134, 6 saatlik 316 → 362; 7 ve 24 saatlikte fark yok.
- **İlk deneme yanlıştı:** etiket başına kuralda eksik örneği "veri yok" (NaN) yapmak yetmedi; Grafana o örneği de kapattı (ölçüldü, mesaj 25,8'de). `KeepLast` yalnız sorgu tümüyle boşken tutar. Bu yüzden 3. biçimde son cevabı sorgu taşır.

**Test:** `MoneyRule_IsHealthyOnlyOnDataItCouldRead` her para kuralında dört biçimden birini, doğru pencereyi ve kazıma aralığından hesaplanan sayıyı arar; `RulesThatSumOverAWindow_AreTheKnownOnes` sınıfı sabitler. 17 kural bozması denendi, 17'si kırmızı (tur 1'in biçimi, koşulsuz değer, kısa pencere, eşik uyuşmazlığı, tek cevabın yetmesi, 10 cevap, yeni alarmın bekletilmesi, kazıma aralığı 30 sn…).

### Bulgu 2 — sessiz atlanan mutabakat

Yeni para alarmı `reconciliation-overdue` ("Bir Ağın Defter Mutabakatı Gecikti", uyarı). Eşik: son başarının yaşı, takvimin en uzun aralığını 2 saatten fazla aşarsa. 2 saat = bir turun olağan üst sınırı (1 saat) + açılıştaki bekleme (11 dk) + pay; günlük takvimde 26 saat. Aralık `reconciliation.schedule_cron`'dan hesaplanıp yayımlanır; takvim değişince alarm yanlış çalmaz. Hiç başarı yoksa (yeni kurulum) ya da ağ kapalıysa seri yoktur, çalmaz. Gerçek Grafana'da 27 saatlik TRON kaydında çaldı, 1 saatlik Ethereum kaydında sustu. Runbook §R.3'e kilidin adı (`HangFire:skinora:blockchain-reconciliation`), §J.2'ye alarm eklendi. Aynı kilit türünü kullanan üç iş için backlog satırı: `SkippedMoneyJobsHaveNoAlarm`.
Kırmızı görülen: `ReconciliationOverdueTests` (takvim terimi silinince; en uzun yerine ilk aralık alınınca).

### Bulgu 3 — kod yok

"Bilinen sınırlar"daki cümle ölçüme çevrildi.

### Bulgu 4 — eksik test

`A_Service_That_Goes_Away_In_The_Middle_Of_A_Round_Is_Not_Waited_For`. Bozma C9 (`mayWait && !anyTarget` kaldırıldı) artık kırmızı.

### Bulgu 5 — bekçi uyarısı

İlk uyarı hemen, kilit sürdükçe saatte bir. Kilit el değiştirince ya da bırakılıp yeniden tutulunca hemen. Gerçek SQL Server'da `AKeeperLockThatStaysHeld_IsLoggedOnce_ThenHourly_AndAtOnceWhenItIsHeldAgain`. Kırmızı görülen: her geçişte yazma; el değiştirmeyi görmeme.

### Bulgu 6 — belgeler

Runbook §P.4: Ethereum servisinin "… Çalışmıyor" kuralı olmadığı yazıldı; alarm metni ve runbook aynı süreyi söyler (yaklaşık 9 dakika okunamıyor, mesaj yaklaşık 10. dakikada; ölçülen 9,4–10,5 dakika). 05 §9.3 ve §P.4 son davranışı, kapanma gecikmesini ve sınırları anlatır. §P.4'te T226 ile çelişen eski bir cümle de düzeltildi.

### Bulgu 7 — yeniden başlayan servis

**Ölçüldü:** servis yeniden başlayıp sağlayıcıya ulaşamayınca eski servisle üç açık alarm yanlış kapandı: kesinleşen blok (84,9), Ethereum günlüğü (83,3), Ethereum mutabakatı (86,8); 3–9 dakika sonra yeniden çaldılar. Düzeltme küçük olduğu için yapıldı: bilinmeyen değer artık yayımlanmaz (kesinleşen bloğun yaşı iki ağda, Ethereum günlüğünün iki ölçüsü, son Ethereum mutabakatı, son defter turunun süresi) ve bu kuralların yedek 0'ı yoktur. Servis duraklama eşiğinden uzun süre hiç okuyamazsa yaş açılıştan sayılır, yani yeni sorun yine duyulur. Aynı denemede yeni servisin davranışıyla (100. dakika, ilk okuma hiç gelmiyor) yeni kurallarda bu üçü ve cüzdanda ETH azlığı 112. dakikaya kadar açık kaldı; eski kurallar aynı anda dördünü de yanlış kapattı (105,8–108,8).
Kırmızı görülen: eski kaynaklarla Ethereum'da 4, TRON'da 1, backend'de 1 test (`No_Duration_Is_Published_Before_A_Round_Ended`).

### Koşular

Bütün birim testleri 3.748/3.748 (CI süzgeci), Ethereum servisi 1.207/1.207, TRON servisi 1.002/1.002; `dotnet format`, lint, biçim ve tip denetimi temiz; Grafana pano, compose ve git kancası betikleri 75/75. Gerçek SQL Server'da yalnız `RecurringJobRescueTests` koşuldu (20/20, ardından değişen test yeniden 1/1); öteki entegrasyon testleri CI'da.

Değişen eski testler: `MoneyRule_DoesNotReadAMissingServiceAsHealthy` yerine daha sıkı olan `MoneyRule_IsHealthyOnlyOnDataItCouldRead`; iş zinciri ve iki servisin bağlantı testleri yeni ifadeyi bekler; "ilk tura kadar 0" bekleyen süre ve mutabakat testleri "seri yok" bekler; para kuralı sayısı 47 → 48.

### Kalan sınırlar

- 3. biçimdeki üç kural son cevabı en çok bir gün tutar; daha uzun kesintide "ÇÖZÜLDÜ" gidebilir.
- Servis yeniden başladıktan sonra ilk denetlenen Ethereum hesabı sağlamsa `ethereum-journal-behind-chain`, sorunlu hesap yeniden denetlenene kadar kısa süre kapanabilir (koddan okundu, ölçülmedi).
- Mutabakat takvimi sıklaştırılırsa `reconciliation-overdue` ilk tura kadar çalabilir.

## Notlar

- Çalışma kopyası temiz başladı; main'e, sunucuya ve deneme yayınına bağlanılmadı.
- Yeni paket, migration ve ortam değişkeni yok. Dışarı giden isteklerin biçimi değişmedi.
- Alarm kuralları değişti: kurulumda Grafana'nın kuralları yeniden okuması gerekir (DEPLOY_RUNBOOK §K).
