# T229B — Yalancı alarmlar (⚠ PARA görünürlüğü)

**Faz:** F9 (P2P kolu) · **Durum:** doğrulama tur 1 ✗ FAIL (bulgu 1, S1), tur 2 ✗ FAIL (bulgu 1–3, S2); tur 3 ✓ PASS (`df9d0a60`) · **Tarih:** 2027-01-02 · **Dal:** `task/T229-alarm-yalanci` · **Taban:** `feature/p2p-canli` (`ab2a9c8c`, T226 birleşti) · **Backlog:** `GrafanaSqliteLockFalseMoneyAlert`, `StackStartReconciliationBeforePaymentServices`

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
- Servis okunuyor ama bir seriyi hiç yayımlamıyorsa kural bunu "sorun yok" sayar (yedek değeri olmayan dokuz kural hariç: onlar son durumunda kalır).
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

Son hâli "Tur 2 düzeltmeleri"ndedir.

- 3. biçimdeki üç kural son cevabı en çok bir gün tutar; daha uzun kesintide "ÇÖZÜLDÜ" gidebilir.
- Servis yeniden başladıktan sonra ilk denetlenen Ethereum hesabı sağlamsa `ethereum-journal-behind-chain`, sorunlu hesap yeniden denetlenene kadar kısa süre kapanabilir (koddan okundu, ölçülmedi).
- Mutabakat takvimi sıklaştırılırsa `reconciliation-overdue` ilk tura kadar çalabilir.

## Tur 2 düzeltmeleri (2027-01-02)

### Ölçüm (asıl iş)

48 para kuralı, kural dosyasının kendisiyle, tek tek ölçüldü. Seriler gerçek Prometheus 2.53.3'e yazıldı, sorgular ona soruldu, cevaplar Grafana 11.3'ün durum kurallarıyla dakika dakika yürütüldü. Aynı veriyle üç dosya karşılaştırıldı: taban, tur 1, bu tur.

- **On olay:** servis 4 dakika / 20 dakika / 2 saat okunamaz; iki kesinti arka arkaya; Prometheus 10 dakika kapalı; servis yeniden başlar (45 sn kapalı, hiç kazıma kaçırmadan, 20 dakika kapalı kalıp); Prometheus kapalıyken servis yeniden başlar; yeniden başlamadan üç saat sonra kesinti.
- **Her olayda:** sorun sürüyor, hiç sorun yok, sorun olayın içinde başlıyor, olaydan sonra başlıyor, 9 saat önce bitmiş.

| Kural × olay | Taban | Tur 1 | Şimdi |
|---|---|---|---|
| Açık alarm düzelmeden kapandı | 259 | 23 | 7 |
| Sorun yokken alarm çaldı | 7 | 5 | 0 |
| Gerçek sorunda hiç çalmadı | 5 | 2 | 2 |
| Tabandan kötü (sustu, geç çaldı, yeni yanlış kapanma ya da yalancı alarm) | — | var | **0** |

Gerçek sorunun duyulma süresi hiçbir kuralda tabandan uzun değildir. `blockchain-sidecar-down` sayılara girmedi: kesintinin kendisini ölçer, tabanla aynı davranır.

**Kural kural** (on olaydan kaçında; taban → tur 1 → şimdi):

| Para kuralları | Yanlış kapandı | Hiç çalmadı | Yalancı alarm |
|---|---|---|---|
| `outbound-awaiting-approval`, `outbound-destination-sanctioned`, `ethereum-nonce-conflict`, `tron-api-errors-high`, `tron-quota-projection`, `ethereum-quota-rejections`, `ethereum-transfer-wait` | 7 → 0 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `hot-wallet-threshold-breached`, `hot-wallet-monitor-stale`, `reconciliation-mismatch`, `reconciliation-network-failed`, `ethereum-monitor-scan-failing`, `ethereum-webhook-signature-refused`, `tron-quota-rejections`, `ethereum-rpc-latency-high`, `restart-recovery-pending` | 5 → 0 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `outbound-transfer-stuck`, `outbound-transfer-backlog`, `deposit-refund-daily-limit-held`, `job-chain-stopped`, `job-scheduler-stalled`, `recurring-job-closed` | 6 → 0 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `ethereum-transfer-status-unverified`, `ethereum-gas-estimate-abnormal`, `tron-deposit-refund-limit-refused`, `ethereum-deposit-refund-limit-refused`, `gas-fee-fallback-charged` | 1 → 0 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `tron-energy-delegation-stranded` | 0 → 0 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `tron-solid-block-stalled` | 8 → 0 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `ethereum-finalized-stalled` | 8 → 0 → 0 | 3 → 0 → 0 | 0 → 0 → 0 |
| `ethereum-quota-projection` | 7 → 0 → 0 | 0 → 0 → 0 | 7 → 0 → 0 |
| `ethereum-reconciliation-stale` | 9 → 0 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `reconciliation-overdue` (tabanda yok) | – → 0 → 0 | – → 0 → 0 | – → 0 → 0 |
| `reconciliation-run-too-long` (**bulgu 1**) | 9 → 0 → 0 | 0 → 0 → 0, ama tur 1'de yeniden başlamadan sonra beş saat geç | 0 → 0 → 0 |
| `blockchain-service-degraded` (**bulgu 2**) | 8 → 3 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `ethereum-rpc-provider-failing` (**bulgu 3**) | 5 → 0 → 0 | 0 → 0 → 0 | 0 → 5 → 0 |
| `ethereum-wallet-eth-low` (**bulgu 4**) | 9 → 4 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `ethereum-journal-behind-chain`, `ethereum-journal-ack-ahead-of-chain` (**bulgu 4**) | 8 → 3 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `ethereum-usdt-status`, `outbound-dispatch-paused`, `outbox-not-draining` (**ölçümde bulundu**) | 8 → 1 → 0 | 0 → 0 → 0 | 0 → 0 → 0 |
| `admin-money-alarm-raised` | 9 → 3 → **3** | 0 → 0 → 0 | 0 → 0 → 0 |
| `ethereum-monitor-refused-events` | 8 → 3 → **3** | 0 → 0 → 0 | 0 → 0 → 0 |
| `tron-incoming-transfer-held` | 4 → 1 → **1** | 0 → 0 → 0 | 0 → 0 → 0 |
| `ethereum-deposit-balance-mismatch`, `ethereum-deposit-native-eth` | 0 → 0 → 0 | 1 → 1 → **1** | 0 → 0 → 0 |

**Kalanlar, hepsi tabanda da var:**
- `admin-money-alarm-raised` ve `ethereum-monitor-refused-events` servisin yeniden başlamasıyla sıfırlanır (runbook §P.4).
- `tron-incoming-transfer-held` ile iki depozit sayacı: tek olay, yeni süreç ilk kez kazınmadan önceki saniyelerde olmuşsa Prometheus artışı göremez.

**Ölçümde yeni bulunan:** servis hiç kazıma kaçırmadan yeniden başlayınca "3 dakika kesintisiz okundu" şartı tutuyor, yeni sürecin henüz yayımlamadığı seri hemen "sorun yok" sayılıyordu. Üç kural daha yanlış kapanıyordu. Okunabilirlik şartına sürecin 3 dakikadan yaşlı olması eklendi (39 kural).

### Gerçek Grafana 11.3.0 (74 dakika)

Tur 1'in kuralları ile yenileri aynı Grafana'da, aynı olaylarla; mesajlar yerel webhook'a. Eski kurallara eski servis davranışı verildi. Dakikalar denemenin başından.

| Olay | Tur 1 kuralları | Yeni kurallar |
|---|---|---|
| TRON servisi bozuk, backend dört kez yeniden başladı (14, 23, 32, 41) | 25,4'te yanlış "çözüldü", 27,4'te yeniden çaldı | Açık kaldı |
| Yeniden başlayan backend'in ilk mutabakat turu takıldı (14'ten sonra) | 74. dakikaya kadar hiç çalmadı | 21,1'de çaldı, sonraki yeniden başlamalarda açık kaldı |
| Yedek sağlayıcının eski sorunu bitti (26'da iki takımda da kapandı), servis 36–52 okunamadı | 47,4'te yalancı alarm, 62,4'te kapandı | Çalmadı |
| Ethereum servisi 56'da yeniden başladı, sıcak cüzdan okundu, yakıt cüzdanı okunamadı | Yakıt alarmı 60,4'te yanlış "çözüldü" | Açık kaldı |
| Aynı açılışta durmuş hesap 3 dakika sonra denetlendi | Günlük alarmı 60,1'de yanlış "çözüldü", 60,8'de yeniden çaldı | Açık kaldı |
| Servis 16 dakika okunamadı | "İzleme Verisi Gelmiyor" 46,4 | 45,6 |

### Bulgu 1 — yeniden başlamadan sonra takılan ilk tur

- **Yapılan:** `reconciliation-run-too-long` ifadesine süren turu tek başına okuyan parça eklendi (`or (süren tur > 3600)`). Sınırın altında değer vermez, yani açık alarmı da kapatmaz.
- **Aynı sınıf:** açılışta "bilinmiyor" sayılan göstergelerin hepsini okuyan kurallar tarandı: mutabakat süresi, gönderim duraklatma, iki ağın kesin blok yaşı, iki günlük ölçüsü, son Ethereum mutabakatı, iş zincirinin son koşusu, zamanlayıcı, en eski olay. İki seriyi birbiriyle karşılaştıran yalnız bu kuraldı; ötekiler ölçümde de susmadı.
- **Test:** `A_First_Round_After_A_Restart_That_Hangs_Fires_After_One_Hour` (süre serisi hiç yok). Parça silinince `The_Rule_Reads_Both_Published_Gauges` kırmızı.

### Bulgu 2 — yeniden başlayınca kapanan ağ alarmı

- **Yapılan:** `skinora_backend_blockchain_service_degraded` ilk başarılı yoklamaya ya da eşik sayıda başarısız yoklamaya kadar yayımlanmaz. Yeni `skinora_backend_blockchain_service_probed{network}` yoklanan ağları listeler. Kural ağın son bilinen durumunu, yalnız listelenen ağlar için okur; yedek 0 yoktur.
- **Değişmeyen:** süre dondurma ve ağın yeni işleme kapanması aynı durumdan okunur, o koda dokunulmadı. Ağ panosu son değeri gösterir, `monitoring-data-missing` son bir günü okur; ikisi de etkilenmez. Hiç kurulmamış ağın serisi yoktur.
- **Test:** `BlockchainServiceDegraded_SaysNothing_UntilTheProbeKnows`. Kırmızı görülen: eşikten önce 0 yayımlama, listeyi yayımlamama, kuralda yedek 0, kuralda listesiz okuma.

### Bulgu 3 — eski değer yeni alarm başlatıyordu

- **Kök neden:** istek gitmeyen sağlayıcının oranı 0/0'dır, yani değer yoktur. "Son cevap" bu yüzden günün başındaki kötü orandı.
- **Yapılan (aynı biçimdeki üç kural):** son bir günde görülmüş ama şu an değeri olmayan örnek, servis okunurken 0 sayılır. Bekleme süresi olan iki kuralda ancak o süre boyunca kesintisiz kötü kalmış değer taşınır. 20 dakikalık ve 2 saatlik kesintide açık alarm açık kalır.
- **Kırmızı görülen:** üç kuralda 0 terimini silmek, iki kuralda tutma süresini 1 dakikaya indirmek.
- **Bedel:** sağlayıcı kuralının sorgusu pahalılaştı. 26 saatlik veri ve 100 seriyle, yüklü makinede ölçülen işlemci süresi: taban 0,02 sn, tur 1 0,6 sn, şimdi 1,6 sn (cevap 2–4 sn; sınır 30 sn). Öteki ikisi 0,15 sn'nin altında.

### Bulgu 4 — bir hesap ötekinin alarmını kapatıyordu

- **`ethereum-wallet-eth-low`:** okunamayan cüzdanın son bakiyesi (en çok bir gün) geçerli kalır.
- **İki günlük alarmı:** boş liste ilk denetimden 10 dakika sonra "sorun yok" sayılır (`journalAlarmCount`). Bekleyen gönderimi olan hesap dakikada bir denetlendiği için liste o sürede dolar. Listeye giren hesap hemen sayılır. Öneri "bütün hesaplar denetlenmeden yayımlanmasın" idi; uygulanmadı, çünkü gönderimi olmayan hesap hiç denetlenmez ve alarm süresiz açık kalırdı.
- **Kırmızı görülen:** kuralda son bakiyeyi silmek; serviste ilk denetimde 0, hiç denetim yokken 0, beklemeyi her denetimde baştan başlatmak, listedeki hesabı da bekletmek.

### Bulgu 5 — açılışta geciken mutabakat alarmı

`reconciliation-overdue` 15 dakika bekler; 03:00'ü kapalı geçiren backend kaçan turu bu sürede koşar. Takvim sıklaştırılınca ilk tura kadar çalabilmesi sınır olarak kaldı (§J.2, §P.4). Kırmızı görülen: beklemeyi 0'a çevirmek.

### Bulgu 6 — test boşlukları

- **Günlük ölçülerinin bağlantısı:** `index.ts`'ten `wiring.ts`'e taşındı; `index.ts` test edilemiyordu. Kırmızı görülen: beklemesiz okuma, iki listenin yerini değiştirme.
- **Takvim aralığının yayımlanması:** `The_Registrar_Publishes_The_Gap_Of_The_Schedule_It_Registers`, açılışta ve takvim değişince. Yayım satırı silinince kırmızı.
- **Saate bağlı test:** neden doğrulandı. İşin sırası, testin başından en çok 1 dakika sonraya konunca aynı test kırmızı oldu; yani 02:59'da başlayan koşu düşerdi. İşin sırası artık hep yarım gün sonradır.
- **Bekçi kilidi (kod yok):** kilit aynı eksik tur için iki geçiş arasında (10 sn) el değiştirirse uyarı bir saate kadar gecikebilir.

### Bulgu 7 — belgeler

Runbook §J.2 (`ethereum-finalized-stalled`, günlük alarmları, iki mutabakat alarmı), §P.4 (yeniden başlatma ve sınır listesi), 05 §9.3 ve §3.3, `rules.yml`'in başındaki dört biçim son davranışa çevrildi.

### Koşular

Bütün birim testleri 3.771/3.771 (CI süzgeci), Ethereum servisi 1.210/1.210, TRON servisi 1.003/1.003, betik testleri 161/161. `dotnet format`, lint, biçim ve tip denetimi temiz. Gerçek SQL Server'da üç sınıf 110/110: ağ sağlığı yoklaması, donmuş süreler, iş zincirleri. Öteki entegrasyon testleri CI'da. Bu turda 22 bozma denendi, 22'si kırmızı.

Eşik, etiket ve başlık değişmedi. Bekleme süresi yalnız `reconciliation-overdue`'da değişti (0 → 15 dk).

### Ölçülmeyenler ve sınırlar

- 48 kurallık ölçümde servislerin ne yayımladığı koddan okunup modellendi; gerçek servisler yeniden başlatılmadı.
- Gerçek Grafana'da yalnız bulgu 1–4'ün kuralları denendi; ötekiler ve 2 saatlik kesinti hesapla ölçüldü.
- Gerçek Grafana'da takılan turun başlangıcı 55 dakika geriye yazıldı, bir saat beklenmedi.
- 15 dakikalık bekleme gerçek bir açılış turuyla denenmedi; yavaş bir servis yüzünden tur daha uzun sürerse alarm yine çalabilir.
- Sorgu maliyeti üretilmiş seriyle ölçüldü; deneme yayınında ölçülmedi.
- Yeniden başlamadan sonra sorunlu Ethereum hesabı 10 dakika içinde hiç denetlenmezse günlük alarmı, denetlenene kadar kapanabilir.
- Eşiği yeni aşmış, bekleme süresi dolmadan verisi kesilen kural süre dolunca çalabilir (tur 1'de kabul edilen sınır).

## Notlar

- Çalışma kopyası temiz başladı; main'e, sunucuya ve deneme yayınına bağlanılmadı.
- Yeni paket, migration ve ortam değişkeni yok. Dışarı giden isteklerin biçimi değişmedi.
- Alarm kuralları değişti: kurulumda Grafana'nın kuralları yeniden okuması gerekir (DEPLOY_RUNBOOK §K).

## Tur 3 sonrası (taban birleşmesiyle aynı commit)

Tur 3'ün altı küçük notundan üçü runbook'ta yazıldı (not 1, 3, 6), günlük listesinin 10 dakikalık beklemesi testte sabitlendi (not 4), ikisi backlog'a girdi (not 2 `CrashLoopHasNoNamedAlarm`, not 5 `EthereumWaitMetricWiringUntested`). Üretim kodu ve alarm kuralları tur 3'ten sonra değişmedi.
