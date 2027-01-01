# T229B — Yalancı alarmlar (⚠ PARA görünürlüğü)

**Faz:** F9 (P2P kolu) · **Durum:** yapım bitti, bağımsız doğrulama bekliyor · **Tarih:** 2027-01-02 · **Dal:** `task/T229-alarm-yalanci` · **Taban:** `feature/p2p-canli` (`ab2a9c8c`, T226 birleşti) · **Backlog:** `GrafanaSqliteLockFalseMoneyAlert`, `StackStartReconciliationBeforePaymentServices`

T229'un öteki maddeleri ayrı daldadır (#483). Bu iş T229'un kalan iki maddesi, bir belge maddesi ve T226 doğrulamasının üç notudur.

## Yapılan işler

### 1. Yalancı para alarmı

**Bulunan:** Grafana'nın kendi hatası T172j'den beri para alarmı değildir. Kalan kusur ters yöndeydi: kuralların sonundaki `or vector(0)`, Prometheus bir servisi hiç okuyamadığında "0, sorun yok" diyor, açık para alarmı düzelmeden "ÇÖZÜLDÜ" gidiyordu.

**Yapılan:**
- 47 para kuralında yedek değer yalnız o servis son 3 dakika kesintisiz okunabildiyse geçerlidir; veri yoksa kural son durumunda kalır (`noDataState: KeepLast`). Çökme alarmları (`… Çalışmıyor`) `up`'ı doğrudan okur, onlara koşul eklenmedi.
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

- Eşiği ilk kez aşıp bekleme süresini doldururken verisi kesilen kural, süre dolunca çalabilir (koddan okundu, ölçülmedi). Son gerçek okuma eşiğin üstündeydi.
- Servis okunuyor ama bir seriyi hiç yayımlamıyorsa kural bunu "sorun yok" sayar.
- Bekleyen tur kapanışta kesilirse Hangfire işi yeniden başlatır; tur baştan koşar.
- Mutabakat turu sürerken vakti gelen günlük tur atlanır; koşan tur onun yerine geçer.
- Ayar ekranında yalnız aynı anda kaydetme yakalanır. Yönetici sayfayı açtıktan sonra değişen değerin üstüne yazmak bugünkü gibi mümkündür.
- T175'in "işletmeci bilgisi dolu" koşuluna dokunulmadı; görevde yalnız T173 vardı.

## Notlar

- Çalışma kopyası temiz başladı; main'e, sunucuya ve deneme yayınına bağlanılmadı.
- Yeni paket, migration ve ortam değişkeni yok. Dışarı giden isteklerin biçimi değişmedi.
- Alarm kuralları değişti: kurulumda Grafana'nın kuralları yeniden okuması gerekir (DEPLOY_RUNBOOK §K).
