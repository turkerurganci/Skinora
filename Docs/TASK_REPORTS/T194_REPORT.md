# T194 — Onaydan önce kapanan sipariş, satış yasağı ve alıcı yasağı (⚠ GÜVENLİK)

**Faz:** F10 (G9) | **Durum:** ✓ Tamamlandı — doğrulama tur 1 FAIL, tur 2 PASS | **Tarih:** 2027-01-01

---

## Doğrulama tur 2 ve kapanış (2027-01-01)

**Tur 2: ✓ PASS** (`631f25b7`). On bir kriter sağlanıyor, tur 1'in iki büyük bulgusu kapanmış; yedi küçük not (S4). Bu bölüm aşağıdakilerin üstündedir; çelişirse bu geçerlidir.

| Not | Sonuç |
|---|---|
| **S4-1:** CI'da `HealthyChains_AreNeitherRescuedNorRevived` düştü | T194 ile ilgisi bulunmadı. Backlog `HealthyChainsTestIsUnstable` ⚪ |
| **S4-2:** P2P'nin telafisi düşerse siparişlerin süresi ne uzuyor ne borç oluyordu | Düzeltildi: P2P hata verirse süre **borç** yazılır, hata yine yukarı çıkar. P2P'nin sırası ve davranışı aynı |
| **S4-3:** bakım, Steam henüz bilinmiyorken biterse saat yürüyordu | Düzeltildi: saat Steam'in cevabını bekler, en çok 10 dakika (`SteamSight`) |
| **S4-4, S4-6** | Backlog: `OwedTimeAddedToStoppedClock`, `BannedBuyerToldOfNextOffer` ⚪ |
| **S4-5:** kapanış sürerken listeye giren adresin sahibi bulunmuyordu | Düzeltildi: kapanış anına 1 dakikalık pay |
| **S4-7:** testsiz sekiz koruma | Sekizine de test; bozmaları artık kırmızı |

**Süre neden iki kez verilmez.** Siparişlerin süresi artık heartbeat yazıldıktan sonra uzar. P2P'nin adımı düşerse heartbeat eski kalır ve hemen yeniden başlayan süreç kesintiyi baştan ölçer; süreyi o anda vermek ikinci kez verdirirdi. Bu yüzden yalnız bellekte borç yazılır, süre işi öder; süreç önce ölürse borç da gider, yeni süreç bir kez verir. Eski kodda denetim kaydı ya da heartbeat yazılamayınca bu iki kez verme gerçekten oluyordu (test, 20 dakika).

**Steam hiç bilinmezse.** Yoklama kapalı ya da yapılandırılmamış olabilir. Steam kesintisiz 10 dakikadır bilinmiyorsa bakımın bitişi eskisi gibi saati hemen yürütür. Yoklama dakikada bir, kesinti eşiği üç başarısız yoklamadır; olağan bekleyiş 1–3 dakikadır. Süre ve sınıf benim seçimim (05 §12.8, ⚠).

### Önce kırmızı (kapanış)

| Test | Değiştirilmemiş kod |
|---|---|
| `A_Recovery_That_Fails_At_The_Transactions_Still_Gives_The_Order_Its_Time_Once` | 6 durumun 3'ü kırmızı: okuma ve yazma hatasında sipariş cevapsızlıkla kapandı; heartbeat hatasında süre iki kez verildi |
| `The_End_Of_A_Maintenance_Waits_Until_Steam_Is_Known`, `A_Steam_That_Stays_Unknown_Holds_The_Clock_Ten_Minutes` | 4 / 4 ve 1 / 1 kırmızı |
| `The_Owner_Is_Found_Behind_An_Order_That_Closed_Since` | Yeni iki durum (1 ve 60 saniye önce kapanan) kırmızı |

### Bozma (kapanış)

Hepsi ayrı bir kopyada, tek denetim bozularak; hepsi kırmızı, bozma kapalıyken aynı testler yeşil (40 / 40 ve 7 / 7).

| Bozulan denetim | Kırmızı test |
|---|---|
| S4-2: hatada borç yazılması | `A_Recovery_That_Fails_…` (3 / 6) |
| S4-2: borç yerine hemen verme (iki kez) | aynı (3 / 6) |
| S4-2: olağan telafide uzatma | `A_Restart_After_An_Outage_Gives_The_Order_Its_Time_Back` (1 / 1) |
| S4-3: Steam'in beklenmesi | `The_End_Of_A_Maintenance_…`, `A_Steam_That_…` (5 / 5) |
| S4-3: 10 dakikalık sınır | `A_Steam_That_…`, `What_Was_Unknown_All_Along_…` (2 / 6) |
| S4-3: her turda bakılması / bilinince sıfırlanması | `What_Was_Unknown_All_Along_…` (1 / 1) / `The_End_Of_A_Maintenance_…` (4 / 4) |
| S4-5: pay yok / pay 5 dakika | `The_Owner_Is_Found_…` (2 / 8 ve 2 / 8) |
| S4-7, 23: başarılı telafinin borç yazmaması | `What_Was_Given_Back_Is_Not_Owed` (1 / 1) |
| S4-7, 13: yasaktan sonra ödenmemişlerin sayımı | `A_Ban_Settles_The_Unpaid_Orders_Too` (1 / 1) |
| S4-7, 31: ret ve vazgeçmenin kilit dışı okumaları | `Whichever_Read_Is_The_Victim_The_Answer_Is_The_Same` (2 / 2) |
| S4-7, 47: hatırlatmanın yinelenmesi | `A_Reminder_That_Was_A_Deadlocks_Victim_…` (1 / 1) |
| S4-7, 14: kapanan siparişin bekleyen sayılmaması | `The_Order_That_Ends_Does_Not_Stand_In_The_Way_…` (2 / 2) |
| S4-7, 35: süresi bitmiş ilanın "kapalı" görünmesi | `The_Seller_Sees_A_Listing_Closed_From_Its_Last_Moment` (1 / 2) |
| S4-7, 15 / 37: yasağın tam bitiş anı, alıcı / satıcı | `The_Last_Moment_Of_A_Ban_Still_Belongs_To_It` (1 / 4 ve 1 / 4) |

### Koşular (kapanış, son kod)

Kolun ucu değişmedi (`0ee69ac0`), birleştirme gerekmedi. Gerçek SQL Server:

| Koşu | Sonuç |
|---|---|
| Çözüm derlemesi; `dotnet format --verify-no-changes` | 0 hata; temiz |
| Birim testlerin tamamı (CI süzgeci) | 4295 / 4295 |
| Pazar yeri: süre işi, okumalar, kısıt, ret / vazgeçme | 104 / 104 |
| Pazar yeri: kapanış, yasak, alıcı sınırı, yarış, hesap kapatma | 132 / 132 |
| API: durdurma, yeniden başlatma, sipariş taraması, bakım, sağlık yoklaması, açılış | 66 / 66 |
| API: yaptırım uçları ve yinelenen tarama | 25 / 25 |
| API: iş zincirleri (`HealthyChains_…` dahil) | 29 / 29 |
| API: `SanctionedDestinationTests` (T177) | hepsi yeşil; sınıf 15 dakikayı aştığı için iki parça koşuldu (ilk parça süre sınırında 31 yeşil ile kesildi, kalanı 52 / 52) |
| İşlem süreleri (Transactions) | 92 / 92 |

**Değişen mevcut testler (hepsi T194'ün kendi testi; P2P testi değişmedi):** sipariş taramasının üç testinde "önceden kapanmış" artık 2 dakika öncedir (1 dakikalık pay yüzünden) ve ilk liste satırı 10 dakika geriye alınır; tek siparişli teori testinde 1 saniye önce kapanan artık bulunur; bakımı çözen iki API testi önce Steam'i "iyi" yapar.

**Kalan sınırlar:** heartbeat satırının kendisi okunamazsa kesintinin uzunluğu bilinmez ve siparişler de onu alamaz; heartbeat yazıldıktan hemen sonra, uzatmadan önce süreç ölürse o kesinti unutulur. P2P'nin kendi açığı backlog'da (`FailedRecoveryPassIsForgotten`).

## Doğrulama tur 1 ve düzeltme 1 (2027-01-01)

**Tur 1: ✗ FAIL.** İki S1, altı küçük not. Kapanış kapısı, sayaçlar, yasaklar, saat durması ve gizlilik sağlam bulundu. Bu bölüm aşağıdaki ilk yapım kayıtlarının üstündedir; çelişirse bu geçerlidir.

| Bulgu | Düzeltme |
|---|---|
| **S1-1 (⚠ GÜVENLİK):** sahibi işaretleme yarıda kalıp sipariş kapanırsa, yinelenen istek sahibi bulamıyordu | Sahip, adres listeye girdikten sonra **kapanmış** siparişlerde de aranır; kapanış nedeni sorulmaz |
| **S1-2:** süre işinin tek okuması kilitlenince bütün tur bitiyordu | Bütün düz okumalar `DeadlockRetry` ile; okuması tükenen bölüm ötekileri durdurmaz |
| **S4-1:** ilgisiz kapanışlar birbirini kilitliyordu | Kapanış önce okur ve karar verir, sonra yazar; sıradaki teklif hesap kilidinden de önce okunur |
| **S4-2:** yaşayan altı bozma | Altısına da test (aşağıdaki tablo) |
| **S4-3:** geri verilemeyen kesinti süresi unutuluyordu | Borç olarak tutulur (`OwedOrderTime`), her turda yeniden denenir; ödenene kadar kimse geç kalmış sayılmaz |
| **S4-4:** bakım düğmesi kilitlenmeyle düşüyordu | Siparişlerin saati, P2P işleminden sonra kendi adımında ve yinelenerek değişir |
| **Ek (yönetici, #472'den sonra):** hesap silme ve kapatmanın pazar yeri hesap satırına ilk bakışı kilitlenmede yinelenmiyordu | Koddan doğrulandı; `MarketplaceAccountLifecycle.EnsureAsync` aynı sarmalla yinelenir |
| **S4-5, S4-7** | Backlog: `ClosingManyOrdersIsSlow`, `FlagThenCloseGapDetails` ⚪ |
| **S4-6** | 02 §24.6'ya cümle (⚠) |

**Boşluk kalmadığının gerekçesi (S1-1).** Sipariş yalnız bir yönde ilerler: bekliyor → kapandı ya da bekliyor → işlem. Tarama aynı yönde okur: bekleyenler, sonra kapanmışlar, en son işlemler. Okumalar arasında ilerleyen sipariş bir sonrakinde görülür. Eskiden işlemler siparişlerden önce okunuyordu; o arada işleme dönüşen sipariş ikisinde de görünmüyordu. Doğrulamada yoktu, testle üretildi ve sıra değiştirildi.

**Hangi kapanışlar sayılır.** Yalnız yürürlükteki liste satırı doğduktan sonrakiler: satırın oluşma anı ile `ListedAt`'inden geç olanı. Kaldırılıp yeniden eklenen adres yeni satırdır, önceki dönemde ya da arada kapanan sipariş kimseyi işaretletmez. Bundan daha dar bir ölçüt (yalnız `ACCOUNT_RESTRICTED`) ret, vazgeçme ya da süre ile kapanan siparişin sahibini kaçırırdı. Geçiş gerekmedi.

### Önce kırmızı

| Test | Değiştirilmemiş kod | Düzeltilmiş kod |
|---|---|---|
| `OrderSanctionsScanTests` | 11 testin 7'si kırmızı: yinelenen istek (satıcı ve alıcı adresi × iki ağ, 4), süre işinin araya girmesi (2), tarama sırasında işleme dönüşme (1) | ✓ |
| `DeadlineReadsTests` | 3 testin 3'ü kırmızı | ✓ |
| `AccountClosingTests.A_Deadlock_At_The_First_Look_Does_Not_Stop_The_Closing` | 4 / 4 kırmızı (silme ve kapatma × 1 ve 2 kilitlenme) | ✓ |

### Aynı anda kapanan ilgisiz siparişler (S4-1)

Cevap `MARKET_BUSY` olan istek sayısı; gerçek SQL Server, 10 tur, aynı test, aynı makine. Veri iki hâlde de doğru.

| Durum | Önce | Sonra |
|---|---|---|
| 3 satıcı aynı anda, ret | 11 / 30 | **0 / 30** |
| 3 satıcı aynı anda, vazgeçme | 1 / 30 | **0 / 30** |
| 6 satıcı 1 saniyede, ret | 17 / 60 | **0 / 60** |
| 3 satıcı, 6.000 kapanmış sipariş, ret | 11 / 30 | **0 / 30** |
| 3 satıcı, 6.000 kapanmış sipariş, vazgeçme | 0 / 30 | **0 / 30** |
| 6 satıcı 1 saniyede, 6.000 kapanmış sipariş, ret | 13 / 60 | **0 / 60** |
| Ortanca süre | 0,2–3,6 sn | 0,2–0,4 sn |
| En uzun süre | 12,5–17,7 sn | 0,5–2,7 sn |

Ölçüm sırasında makine yükü 2,6–11,4 (önce) ve 7,9–9,5 (sonra) idi.

### Bozma (düzeltme 1)

Her satırda tek denetim, ayrı bir kopyada bozuldu. Hepsi kırmızı.

| Bozulan denetim | Kırmızı test |
|---|---|
| Kapanmış siparişlere bakma | `A_Failing_Owner_Is_Flagged_By_The_Second_Request` ve `An_Order_The_Job_Closes_Before_The_Scan_…` (6) |
| Yalnız listeden sonra kapananlar | `An_Order_That_Ended_Before_The_Listing_Flags_Nobody`, `Only_The_Listing_In_Force_Counts` (3) |
| Liste anında yalnız `ListedAt` / yalnız oluşma anı | `Of_The_Two_Dates_Of_A_Listing_The_Later_Counts` (1 / 1) |
| Kapanış nedeninden bağımsızlık | `The_Owner_Is_Found_Behind_An_Order_That_Closed_Since` |
| Önce bekleyen, sonra kapanmış okuma | `An_Order_That_Closes_During_The_Search_Is_Not_Missed` |
| Siparişlerin işlemlerden önce okunması | `An_Order_That_Becomes_A_Transaction_During_The_Scan_Is_Found_And_Frozen` |
| Kapanmışta ağ / harf duyarlılığı | `An_Address_Is_Of_One_Network_And_Letter_For_Letter` (1 / 2) |
| Kısıt aramasının okumalarının yinelenmesi | `Whichever_Read_Is_The_Victim_The_Run_Does_Everything` |
| Süre işinde liste / ayar / durdurma okumasının yinelenmesi | `Whichever_Read_Is_The_Victim_The_Run_Does_Everything` (üçü ayrı ayrı) |
| Süre işinde pazar yeri anahtarının yinelenmesi | `The_Switch_Is_Read_Again` |
| Tükenen bölümün ötekileri durdurmaması | `A_Read_That_Keeps_Failing_Costs_Only_Its_Own_Part` |
| Anahtar bilinmezken kilit altında / hatırlatmada yeniden sorma | `An_Unknown_Switch_Is_Asked_Again_Under_The_Lock` (ikisi ayrı ayrı) |
| Teklifin kilitten önce okunması | `A_Closing_Holds_Nothing_While_It_Looks_At_Others` |
| Borcun yazılması, her turda ödenmesi, ödenmeden kapatmama, ret / vazgeçmede sorulması, kime ne kadar, ödenmeden silinmemesi (8 bozma) | `The_Time_Of_An_Outage_Is_Owed_Until_It_Is_Given_Back` |
| Borcun bir kez ödenmesi | `What_Is_Owed_Is_Paid_Once` |
| Bakımda ayrı adım, yineleme, P2P işleminin dışında kalma, hatanın yutulması | `The_Maintenance_Switch_Outlives_A_Deadlock_On_The_Orders` (dördü ayrı ayrı) |
| Tur 1'de yaşayan 36 (kısıt hatası turu bitirmez) | `A_Read_That_Keeps_Failing_Costs_Only_Its_Own_Part` |
| 42 (yeniden açılan pazar yeri) | `A_Marketplace_That_Has_Just_Opened_Again_Closes_Nothing` |
| 58 (kapanamayan sipariş bildirilir) | `An_Order_That_Cannot_Be_Closed_Is_Reported_And_The_Others_Are_Closed` |
| 73 (hata veren sahibe karşın sipariş kapanır) | `A_Failing_Owner_Is_Flagged_By_The_Second_Request` |
| 74 (kapanamayan siparişte istek hata verir) | `An_Order_That_Cannot_Be_Closed_Fails_The_Request_And_The_Second_One_Closes_It` |
| 78 (işin açılışta başlaması) | `Every_Chain_Is_Primed_Once_After_The_Recovery` |

İlk koşuda dört bozma yeşil kaldı (liste anının iki yarısı, durdurma okuması, kesintiden önce durmuş saat); beşincisi (anahtarın yinelenmesi) yalnız sonucu geciktiriyordu. Testler eklendi ya da güçlendirildi, tablo son hâldir.

### Koşular (düzeltme 1, son kod)

Taban `0ee69ac0` (#472 ve #470 dahil) üstünde, gerçek SQL Server:

| Koşu | Sonuç |
|---|---|
| Çözüm derlemesi; `dotnet format --verify-no-changes` | 0 hata; temiz |
| Birim testlerin tamamı (CI süzgeci) | 4295 / 4295 |
| Pazar yeri: hesap kapatma, süre işi, okumalar, kısıt, ret / vazgeçme | 110 / 110 |
| Pazar yeri: yarış, kapanış, yasak, alıcı sınırı, satın alma özeti | 142 / 142 |
| Pazar yeri: sipariş verme, satın alma ve iki kanal yarışları, satıcı istekleri | 160 / 160 |
| Pazar yeri: yönetici kararları, yüksek hacim, ilan yönetimi, satıcı paneli | 224 / 224 (biri kaynak dosyaları okuduğu için kopyadan değil, çalışma ağacından koşuldu) |
| API: yaptırım taraması ve uçları, durdurma, bakım, askı, cüzdan adresi | 189 / 189 |
| API: `OutboxHalfWrittenRowsTests`, outbox, yeniden başlatma, gizlilik, bildirim hattı, hesap uçları | 115 / 115 |
| API: iş zincirleri, sağlık yoklaması, pazar yeri erişimi, iki kanal | 101 / 102; düşen test iki sunucunun aynı anda açılmasındaki bilinen kusur (backlog `ParallelTestHostsShareHangfireFilters`), iş zinciri sınıfları yeniden 30 / 30 |
| İşlem süreleri (Transactions) / Fraud entegrasyon | 74 / 74, 82 / 82 |
| `ClosingRaceTests`, 31 test, 4 meşgul süreçle işlemci yükü altında, art arda | **20 / 20** tur yeşil (yük 8–22, 6 çekirdek) |

Taban taşınmadan önce aynı yarış 6 turda yeşildi; yedinci tur 240 saniyelik kendi süre sınırımda kesildi (o ana kadar 30 / 31 yeşil, kırmızı yok). Sınır 400 saniyeye çıkarıldı.

### Bilinen sınırlar (düzeltme 1)

- **Kapanış anı ile listeye giriş anı** saatle karşılaştırılır. Kapanış, adres yazılmadan hemen önceki anı damgalayıp ondan sonra commit edilirse, okuma onu bekleyen olarak görebilir (sahip bulunur) ya da tam o aralıkta "önce kapanmış" sayabilir. Kişinin süren işlemleri yine ayrıca taranır.
- **Kapanış anı sınırı kapanışta daraltıldı:** son 1 dakikada kapanan da sayılır (yukarıda).
- **Borçlu süre bellektedir.** Süreç, borcu ödeyemeden (30 sn'de bir denenir) yeniden ölürse kesinti unutulur; P2P'deki eşi backlog `FailedRecoveryPassIsForgotten`.
- **Yasak, yüksek hacim ve satıcı sınırıyla toplu kapanan** öteki siparişlerin teklifi kilit altında okunur: hangileri oldukları daha önce bilinmez. Bu yollarda kilitlenme hâlâ olabilir ve yinelenir.

## Yapılan İşler

- **Kapanışın tek kapısı** (`OrderClosings.CloseAsync`): onay bekleyen siparişten onay dışındaki tek çıkış. Sipariş, ilan, sayaç, yasak, olay ve takas bağlantısının boşaltılması tek veritabanı işlemindedir; durum `UPDATE`'in içinde sorulur. 13 nedenin sonucu tek tablodadır (`OrderClosingRule`), satırı olmayan neden hatadır.
- **Satış yasağı** (`SellerFaults`): 7 gün, 3 olay, 3 farklı alıcı; bir yokluk ve art arda gizli envanter tek olaydır. Yasak başlayınca satıcının bekleyen siparişleri aynı işlemde kapanır, satıcı bitiş zamanıyla haber alır; süre bitince ilanlar kendiliğinden döner.
- **Alıcı yasağı:** son kapanışla aynı işlemde yazılır, "Satın al"ın kullandığı sayımla (`BuyerStandingReader`). P2P etkilenmez.
- **Ret (MK23) ve vazgeçme (MK24)** uçları; satıcının sipariş görünümü.
- **Süre işi** (`MarketplaceOrderDeadlineJob`, 30 sn; T223 kurallarına uyan dördüncü zincir): süresi dolanı kapatır, yarısında bir kez hatırlatır, başlamış onayı en çok 2 dakika bekler, kısıtlı tarafı olanı ve kapalı pazar yerinde kalanı kapatır.
- **Saat durması:** bakım, Steam kesintisi ve yeniden başlatma, siparişlerin süresini P2P ile aynı yerden durdurur, çözer, uzatır.
- **Hesap işareti, askı, yaptırım:** kişinin bekleyen siparişleri kapanır; listeye eklenen adres siparişe sabitlenmiş adresle eşleşirse sahibi işaretlenir ve sipariş kapanır. Karşı taraf olağan engelle aynı metni görür.
- **`SanctionsViolationHandler`** kendi işlemini açar, işlemleri aramadan önce kişinin pazar yeri satırını kilitler; açık bir işlemin içinden çağrılırsa hata verir.
- **Yüksek hacim** kuralı incelemeyi açtığı işlemde bekleyen siparişleri kapatır.
- **Ölçüm:** `skinora_backend_market_orders_closed_total{reason,network}`.

## Etkilenen Modüller / Dosyalar

| Yer | Ne |
|---|---|
| `Skinora.Marketplace/Application/Orders` | Yeni: `OrderClosing`, `OrderClosings`, `OrderCloser`, `SellerFaults`, `ApprovalTime`, `RestrictedOrders`, `MarketplaceOrderDeadlineJob`, `OrderStops`, `OrderEventConsumers`, `WaitingOrderTimeouts`, `IPlatformStops`. Değişen: `BuyerStanding`, `NextOfferFinder`, `OrderDtos`, `OrderViews` |
| `Skinora.Marketplace` öteki | `SellerVolumeRule`, `OrdersRegistration` |
| `Skinora.Transactions` | Yeni port `IWaitingOrderTimeouts`; `TimeoutFreezeService` onu çağırır (05 §12.2 satır 12) |
| `Skinora.Fraud` | `SanctionsViolationHandler` (05 §12.2 satır 11) |
| `Skinora.API` | `MarketOrdersController`, `AdminSanctionsService`, `RestartRecoveryService`, `TimeoutSchedulerStartupHook`, `JobChain`, `PlatformStopsReader`, `PrometheusOrderClosingObserver`, `Program` |
| `infra/grafana` | Yalnız `job-chain-stopped` alarmının metni: dördüncü iş |
| Belgeler | 03, 05, 06, 07, 09, runbook, `plan/11_F10.md`, backlog |

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | 13 nedenin ilan, sayaç, bildirim sonucu; nedene göre ölçüm | ✓ | `Every_Reason_Leaves_What_The_Table_Says`, `OrderClosingRuleTests` (41), `Two_Reasons_Hide_The_Sellers_Listings`, `A_Closing_Is_Measured_By_Reason_And_Network`, `A_Closing_Is_Counted_By_Reason_And_Network` (gerçek ölçüm ucu) |
| 2 | Tek metot, durum koşulu, takas bağlantısı | ✓ | `What_No_Longer_Waits_Is_Not_Closed_Again`, `Nothing_Closes_Outside_The_Transaction_That_Holds_The_Locks`, `The_Order_Does_Not_Close_Without_Its_Listing`, `A_Closing_That_Dies_Before_Its_End_Leaves_Nothing` |
| 3 | Satış yasağı, tek olay, ilanların dönmesi | ✓ | `MarketBanTests`: `The_Third_Event_With_A_Third_Buyer_…`, `Any_Number_Of_Events_With_Two_Buyers_Is_No_Ban`, `The_Window_Is_Seven_Days_To_The_Second`, `One_Period_Is_One_Event_And_One_Notice`, `After_A_Ban_The_Count_Starts_Again` |
| 4 | Alıcının günlük sınırı, yalnız pazar yeri | ✓ | `The_Last_Allowed_Withdrawal_Starts_The_Ban_And_The_Other_Orders_Go_On`, `A_Private_Sale_Opens_Between_Two_People_Banned_From_The_Marketplace`, `Cancelled_Private_Sales_Count_For_No_Ban` |
| 5 | Hatırlatma bir kez, süren onay en çok 2 dk | ✓ | `The_Seller_Is_Reminded_Once_…`, `An_Approval_On_Its_Way_Is_Waited_For_Two_Minutes`, `A_Reminder_That_Was_Not_Kept_Is_Sent_By_The_Next_Run`, `Two_Runs_At_The_Same_Moment_Do_Everything_Once` |
| 6 | İşaret, askı, yaptırım; listeye eklenen adres; genel metin | ✓ (tur 1'de ✗, düzeltme 1 ile) | Yarıda kalan tarama: `A_Failing_Owner_Is_Flagged_By_The_Second_Request`, `An_Order_The_Job_Closes_Before_The_Scan_Still_Names_Its_Owner`, `An_Order_That_Cannot_Be_Closed_Fails_The_Request_And_The_Second_One_Closes_It`. Ayrıca `RestrictedOrdersTests` (iki adres, iki ağ, harf duyarlılığı), `Listing_An_Address_Flags_Its_Owner_And_Closes_The_Order`, `Each_Party_Reads_Only_Of_Itself`, `A_Detail_Goes_Only_To_Its_Owner` |
| 7 | İşleyicinin kilidi, açık işlemden çağrılmaması | ✓ | `A_Match_Waits_For_The_Order_That_Is_Becoming_A_Transaction`, `A_Match_Is_Not_Recorded_Inside_An_Open_Transaction`, `Matches_Purchases_And_A_Closing_Account_Do_Not_Lock_Each_Other_Out` |
| 8 | Bakım ve Steam kesintisi, yeniden başlatma | ✓ | `After_A_Stop_The_Time_Goes_On_With_What_Was_Left`, `Of_Two_Stops_The_First_Holds_…`, `The_Job_Makes_Up_For_A_Missed_Stop_And_A_Missed_End`, `A_Restart_After_An_Outage_Gives_The_Order_Its_Time_Back` |
| 9 | O2: vazgeçme–süre, ret–süre | ✓ (tur 1'de ~, düzeltme 1 ile) | `Whoever_Comes_Second_Finds_The_Order_Closed` (12 sıra), `Everybody_At_Once_Closes_It_Once`; bütün sınıf işlemci yükü altında art arda 20 / 20 yeşil |
| 10 | Askıda MK23 ve MK24 403 | ✓ | `Only_A_Signed_In_Unsuspended_User_Is_Served` (HTTP), `A_Suspended_Or_Closed_Account_Stops_Nothing` |
| 11 | O1, O3, O7 | ✓ | O1: aşağıda. O3: belgeler. O7: `MarketPrivacyContractTests`'e iki uç eklendi, `Neither_Answer_Names_The_Other_Party` |

**Yarışlar** (gerçek SQL Server, gerçek kod; biri kilitliyken öteki başlar):

| Yarış | Beklenen | Test |
|---|---|---|
| Vazgeçme, ret, süre, kısıt; 12 sıra | Tek neden, tek olay, tek sayaç | `Whoever_Comes_Second_Finds_The_Order_Closed` |
| Hepsi aynı anda | Aynı | `Everybody_At_Once_Closes_It_Once` |
| İki ayrı siparişin kapanışı, üçüncü olay | Yasak kaçmaz | `Two_Closings_At_Once_Do_Not_Both_Miss_The_Third_Event` |
| Alıcının son iki vazgeçmesi | Yasak kaçmaz | `Two_Withdrawals_At_Once_Do_Not_Both_Miss_The_Limit` |
| Karşılıklı alışveriş yapan iki kişi | Kilitlenme yok | `Orders_In_Opposite_Directions_Do_Not_Deadlock` |
| Dönen ilanı o an satın alan | Tek bekleyen sipariş | `A_Purchase_Of_The_Offer_That_Comes_Back_…`, `Many_Closings_And_Purchases_…` |
| İlanı kaldırma; hesap silme | Siparişsiz ilan, silinmiş hesapta sipariş kalmaz | `Taking_The_Listing_Down_…`, `Deleting_An_Account_…` |
| Listeye adres ekleme ile satın alma | Taramadan kaçanı iş kapatır | `An_Order_That_Slips_Past_The_Scan_Is_Closed_By_The_Job` |
| Kapanışın her komutu kilitlenme kurbanı | Yinelenir, bir kez kapanır | `Whichever_Command_Is_The_Victim_The_Order_Closes_Once` |

## Test Sonuçları

İlk yapımın koşuları; son kodun koşuları yukarıda, "Koşular (düzeltme 1)" başlığındadır.

| Koşu | Sonuç |
|---|---|
| Birim testlerin tamamı (Release, CI süzgeci, son kod) | ✓ 4294 / 4294 |
| Pazar yeri: yeni sınıflar ve yarışlar (gerçek SQL Server) | ✓ 161 / 161; son düzeltmeden sonra kısıt ve yarış sınıfları yeniden 59 / 59 |
| Pazar yeri: mevcut sınıflar | ✓ 399 / 399, ayrıca 232 / 255; kalan 23'ün hepsi eksik sahteydi, düzeltmeden sonra 33 / 33 |
| API: durdurma, yaptırım uçları, yaptırımlı adres (son kod) | ✓ 97 / 97 |
| API: durdurma ve bildirim hattı | ✓ 23 / 23 |
| API: P2P uçları ve servis kaydı (SQLite'lı 15 sınıf, yönetici bakımı dahil) | ✓ 255 / 255 |
| API: yönetici, satıcı paneli, satış, gezme, fiyat işi | ✓ 62 / 62 |
| Yaptırım modülü (Fraud) entegrasyon | ✓ 82 / 82 |
| İşlem süreleri (Transactions: durdurma, uyarı, tarayıcı, süre işi) | ✓ 66 / 66 |
| `dotnet format --verify-no-changes`, Release derlemesi | ✓ temiz, 0 hata |

Bu tablodaki koşular T193'ün `bcd6d98a` commit'inin üstünde yapıldı; yeni tabandaki koşular yukarıdadır.

**Yolda bulunan ve düzeltilen kod kusurları:**

- Süre uzatma sorgusu SQLite'ta çevrilemiyordu; yönetici bakım uçlarının dört P2P testini kırdı. Bekleyen sipariş yoksa artık hiç yazılmaz.
- Kalan süre milisaniyeyle hesaplanıyordu; 24,8 günden uzun sürede taşardı. Saniyeye çevrildi.
- Kapanış ölçümü kaydı olmayan sunucuda kapanış bildirimi kayboluyordu. Ölçüm isteğe bağlı yapıldı.

## Bozma tablosu

Her satırda koddaki tek denetim bozuldu, derlendi ve yalnız ilgili testler koşuldu. Beklenen: kırmızı.

| # | Bozulan denetim | Kırmızı / koşulan | İlk düşen test |
|---|---|---|---|
| 1 | Kapanış `UPDATE`'inden durum koşulu | ✓ 13 / 41 | `What_No_Longer_Waits_Is_Not_Closed_Again` |
| 2 | Takas bağlantısının boşaltılması | ✓ 13 / 13 | `Every_Reason_Leaves_What_The_Table_Says` |
| 3 | İlan hâlâ tutuluyorsa hata | ✓ 1 / 1 | `The_Order_Does_Not_Close_Without_Its_Listing` |
| 4 | Açık işlem zorunluluğu | ✓ 1 / 1 | `Nothing_Closes_Outside_The_Transaction_That_Holds_The_Locks` |
| 5 | Satıcının engel ayrıntısının olaydan süzülmesi | ✓ 4 / 22 | `A_Detail_Goes_Only_To_Its_Owner` |
| 6 | Yasakta bekleyenlerin kapanması | ✓ 1 / 1 | `The_Third_Event_With_A_Third_Buyer_Stops_The_Sales_Until_The_Ban_Ends_By_Itself` |
| 7 | Alıcı yasağının yazılması | ✓ 2 / 2 | `The_Last_Allowed_Withdrawal_Starts_The_Ban_And_The_Other_Orders_Go_On` |
| 8 | Sınır dolunca aynı satıcının teklif edilmemesi | ✓ 1 / 16 | `All_Waiting_Orders_Of_A_Seller_Close_And_Nobody_Is_Blamed` |
| 9 | `STEAM_UNAVAILABLE` satırının tablodan düşmesi | ✓ 2 / 54 | `Every_Reason_Has_Its_Consequences` |
| 10 | Dönem başına tek olay | ✓ 2 / 2 | `One_Period_Is_One_Event_And_One_Notice` |
| 11 | 7 günlük pencerenin kenarı (`>` → `>=`) | ✓ 2 / 4 | `What_Happened_Before_The_Count_Starts_Is_Forgotten` |
| 12 | Yasaktan sonra sayımın sıfırlanması | ✓ 3 / 4 | `An_Event_During_A_Ban_Does_Not_Make_It_Longer` |
| 13 | Farklı alıcı koşulu | ✓ 1 / 1 | `Any_Number_Of_Events_With_Two_Buyers_Is_No_Ban` |
| 14 | Alıcıda yasaktan önceki kapanışların sayılmaması | ✓ 2 / 2 | `A_Ban_Ends_At_Its_Time` |
| 15 | Alıcı sayımında kanal koşulu (05 §12.2) | ✓ 1 / 1 | `Cancelled_Private_Sales_Count_For_No_Ban` |
| 16 | Süren onayın beklenmesi | ✓ 4 / 9 | `An_Approval_On_Its_Way_Holds_The_Order_Two_Minutes` |
| 17 | Beklemenin 2 dakika sınırı | ✓ 4 / 9 | `An_Approval_On_Its_Way_Holds_The_Order_Two_Minutes` |
| 18 | Durmuş saatin bitmemesi | ✓ 1 / 2 | `Before_The_End_And_Under_A_Stopped_Clock_It_Is_The_Partys` |
| 19 | Geç ret ve vazgeçmede sürenin nedeni | ✓ 2 / 2 | `After_The_End_Of_The_Time_It_Is_The_Time_That_Closed_It` |
| 20 | Hatırlatma damgasının yazılması | ✓ 1 / 1 | `The_Seller_Is_Reminded_Once_When_Half_Of_The_Time_Is_Gone` |
| 21 | Damganın sorulması | ✓ 2 / 2 | `The_Seller_Is_Reminded_Once_When_Half_Of_The_Time_Is_Gone` |
| 22 | Durdurma nedeni süzgeci | ✓ 1 / 1 | `Only_The_Two_Stops_Stop_And_Only_What_Waits` |
| 23 | İlk durdurmanın geçerli olması | ✓ 1 / 1 | `Of_Two_Stops_The_First_Holds_And_Only_Its_End_Lets_Go` |
| 24 | Yalnız kendi bitişinin çözmesi | ✓ 1 / 1 | `Of_Two_Stops_The_First_Holds_And_Only_Its_End_Lets_Go` |
| 25 | Kaçan durdurmanın düzeltilmesi | ✓ 3 / 3 | `The_Job_Makes_Up_For_A_Missed_Stop_And_A_Missed_End` |
| 26 | Süre işinin kısıtlı siparişi araması | ✓ 2 / 3 | `An_Order_That_Slips_Past_The_Scan_Is_Closed_By_The_Job` |
| 27 | Kapalı pazar yerinde kapatma | ✓ 1 / 1 | `When_The_Marketplace_Is_Closed_Every_Waiting_Order_Closes` |
| 28 | Kısıtın kilit altında yeniden sorulması | ✓ 1 / 1 | `What_Is_No_Longer_True_Closes_Nothing` |
| 29 | Askının kısıt sayılması | ✓ 2 / 4 | `A_Restricted_Account_Closes_Its_Waiting_Orders` |
| 30 | Adres eşleşmesinde ağ | ✓ 1 / 5 | `An_Address_Is_Of_One_Network_And_Letter_For_Letter` |
| 31 | Adres eşleşmesinde harf duyarlılığı | ✓ 1 / 5 | `An_Address_Is_Of_One_Network_And_Letter_For_Letter` |
| 32 | Satıcıya kısıtın genel kodla gitmesi | ✓ 3 / 3 | `Each_Party_Reads_Only_Of_Itself` |
| 33 | Alıcının engel ayrıntısının satıcıdan gizlenmesi | ✓ 1 / 9 | `A_Detail_Goes_Only_To_Its_Owner` |
| 34 | Hesap kilidi | ✓ 4 / 4 | `A_Closing_Takes_Both_Accounts_Before_The_Order` |
| 35 | Kilidin alıcıyı da kapsaması | ✓ 2 / 4 | `A_Closing_Takes_Both_Accounts_Before_The_Order` |
| 36 | Yüksek hacimde bekleyenlerin kapanması | ✓ 1 / 2 | `A_Volume_Review_And_Its_Closings_Are_One` |
| 37 | Askıdaki hesabın reddi | ✓ 2 / 2 | `A_Suspended_Or_Closed_Account_Stops_Nothing` |
| 38 | Taraf olmayana 404 | ✓ 2 / 2 | `Only_The_Right_Party_May_And_A_Stranger_Learns_Nothing` |
| 39 | Kilitlenme kurbanının yinelenmesi | ✓ 1 / 3 | `Whichever_Command_Is_The_Victim_The_Order_Closes_Once` |
| 40 | Olay hatasının P2P'yi durdurmaması | ✓ 1 / 1 | `An_Error_Stays_Here_And_The_Job_Makes_Up_For_It` |
| 41 | Yaptırım işleyicisinin kilidi | ✓ 2 / 2 | `MarketOrderStopTests` |
| 42 | Kilidin aramadan önce olması | ✓ 2 / 2 | `MarketOrderStopTests` |
| 43 | Açık işlemden çağrılmama | ✓ 1 / 1 | `MarketOrderStopTests` |
| 44 | Sipariş adresinin sahibinin aranması | ✓ 2 / 2 | `MarketOrderStopTests` |
| 45 | Listelenen adresin siparişini kapatma | ✓ 2 / 2 | `MarketOrderStopTests` |
| 46 | Durdurmanın siparişlere iletilmesi | ✓ 1 / 1 | `MarketOrderStopTests` |
| 47 | Yeniden başlatma telafisinin iletilmesi | ✓ 1 / 1 | `MarketOrderStopTests` |
| 48 | Satıcı cevabında alıcının kimliği (eklendi) | ✓ 2 / 9 | `MarketOrderStopTests` |
| 49 | Yeni zincirin kataloğa yazılması | ✓ 1 / 1 | `AChainWithNoNextLink_IsGivenOne` |

Son satırda test kırmızıyı verdi, koşu sonra 420 saniyelik sınırda kesildi.

**İlk koşuda yeşil kalan altı bozma** test açığıydı: harf duyarlılığı, hesap kilidi, yalnız satıcının kilidi, yaptırım işleyicisinin kilidi, kilidin aramadan önce olması, açık işlemden çağrılmama. Testler güçlendirildi; tablo son hâli gösterir.

## Değişen mevcut testler (O1)

**Mevcut hiçbir P2P testinin beklentisi değişmedi.** Değişenler:

| Dosya | Neden |
|---|---|
| `BuyerLimitTests.A_Ban_Ends_At_Its_Time` (T193) | Beklenti değişti: yazılmış yasağın bitişini artık yalnız `BuyerBannedUntil` belirler. Yönetici kararı (görev talimatı, karar 1) |
| `OrderRulesTests` (T193) | "Her kod burada adıyla yazılır" listesine dört yeni kod |
| `SellingTestBase`, `SellerPanelTestBase`, `PurchaseRaceTests` | Yeni bağımlılığın sahtesi; iki yardımcı sınıf `Common/`'a taşındı. Beklenti aynı |
| `JobChainHost`, `SelfReschedulingChainTests` (T223) | Dördüncü zincir kataloğa girdi; testler bütün kataloğu sınar |
| `SanctionedDestinationTests` (T177) | Yalnız iki yeni test (backlog `SanctionsOrderAndCaseUntested` kapandı) |
| `MarketPrivacyContractTests` | İki uç eklendi |

## Kararlar ve emin olunmayanlar

⚠ işaretliler belgelere de "(öneriyle kaydedildi — ⚠)" diye yazıldı.

1. **⚠ Alıcı yasağı sırasında kapanan siparişler sayılmaz**, yasak uzamaz; yasak bitince sayım sıfırdan başlar. Satış yasağıyla aynı kuraldır. Yasağı elle kaldırmak için alan boşaltılmaz, şimdiye çekilir.
2. **⚠ Gizli envanterle kapanan ilanın nedeni** `ACCOUNT_CONDITION`: belge nedeni yazmıyordu. Satıcı ilanı yeniden yayınlar.
3. **⚠ Süresi dolmuş ama işin uğramadığı siparişte** ret ve vazgeçme, sürenin nedeniyle kapatır ve 409 döner.
4. **Ağ kesintisi siparişin süresini durdurmaz.** Görev talimatı "zincir" kesintisini de sayıyordu; 05 §12.6 ve 06 §9.6 yalnız bakım ve Steam der. Belgeye uyuldu: onay ağa bağlı değildir.
5. **Ekranda yazan onay süresi** durdurmadan sonra uzar. Alan eklemeden tam çözüm yok (durma süresi saklanmıyor, ayar değişmiş olabilir); T196'ya not yazıldı. Hatırlatma bundan etkilenmez.
6. **Kısıtlı hesabın siparişini kapatan olay hata verirse** hata yutulur, P2P'nin aynı olaydaki tüketicileri beklemez; sipariş en geç 30 saniyede süre işiyle kapanır. O arada onay T195'in kilit altındaki denetimine takılmalıdır.
7. **Listeye eklenen adreste** işaretlenemeyen sahip ya da kapanamayan sipariş kalırsa istek 500 döner; yinelenince tamamlanır (T177'nin kuralıyla aynı; sahip için düzeltme 1 ile doğru oldu).
8. **TRON'da yalnız harfi farklı adres** süre işinin sorgusunda her turda aday görünür, ama sipariş kapanmaz: son karar harfi harfinedir.
9. **Kapanış sayacı** olay iki kez teslim edilirse iki sayar; bu bir ölçümdür, kayıt değil.
10. **Yeni zincir durursa para alarmı çalar** (T223'ün kuralı bütün zincirleri kapsar). Pazar yeri kapalıyken de çalar; iş boş döner.

**Kapsam dışı bulunan (backlog `RestartDuringSteamOutageLeavesClocksStopped`, 🟡):** P2P'de backend Steam kesintisinin ortasında yeniden başlarsa durmuş süreler kendiliğinden yürümeyebilir. Koddan okundu, denenmedi; düzeltilmedi.

## Bilinen sınırlar

- Onay yoktur (T195): sipariş bugün yalnız kapanır. `BUYER_SIDE_BLOCK`, `SELLER_SIDE_BLOCK`, `SELLER_INVENTORY_PRIVATE`, `SELLER_LIMIT_REACHED`, `ADMIN_CANCELLED` ve `STEAM_UNAVAILABLE` nedenlerini üreten gerçek kod yok; kapanışları doğrudan kapıdan sınandı.
- Onaydan sonraki iptal ve ödenmeyen sipariş yasak sayacını T197'de besler; iki metot hazır.
- Kapatma isteğinin kendisi (bekleyenleri `Id` sırasıyla kapatan) T207'dedir; geride kalanı kapatan süre işi hazır.

## Gerçek Uç

- Gerçek uç: yok — dış istek atan kod yok.

## Altyapı Değişiklikleri

- Migration: yok. Config/env: yok (sıklık var olan `DeadlineScannerIntervalSeconds`). Docker: yok. Yeni paket: yok. Grafana: alarm metni (kurulumda provisioning yeniden oluşturulur).

## Mini güvenlik kontrolü

- Sır yok; üretim kodunda ham SQL yok; kimlik belirteçten okunur.
- Taraf olmayan 404 alır, siparişin varlığını öğrenmez. Karşı tarafın engel ayrıntısı, işareti, askısı ve yaptırımı cevapta da olayda da yoktur; gerçek taraf yalnız yönetici kolonundadır.
- Loga yalnız sipariş numarası ve hata türü yazılır; veritabanı mesajı adres içerebileceği için yazılmaz.

## Commit & PR

- **Taban:** #472 birleştikten sonra dal `origin/feature/pazar-yeri` (`0ee69ac0`) üstüne alındı; T193'ün dal commit'leri düştü. PR #476, kola açıldı.
- **Elle çözülen kod çakışmaları:** `NextOfferFinder` (koşul T193'ün kapanışındaki `buyer.Blockers(terms.Now).Any()`; T194'ün fiyat sorgusu da aynı koşulu kullanır), `VictimAt` (kolun hâli). Belgelerde iki tarafın satırları kaldı, sürümler bir artırıldı.
- **#470 ve #472 ile uyum:** `RestrictedAccountOrderConsumer` kendi kapsamında çalışır, dağıtıcının bağlamına yazmaz, işaret tutmaz; kapatma tekrarı zararsızdır (09 §9.3). `OrderClosingMeter` yalnız okur. Ret ve vazgeçme, `SellerEntry.OrBusyAsync`'in alıcı tarafındaki eşi olan ortak `BuyerEntry.IsBusy` + `DeadlockRetry` kalıbını kullanır (`OrderPlacer` ve `CheckoutService` ile aynı); ayrı bir kopya yok.

## Notlar

- Çalışma ağacı başlangıçta temizdi. Ana dalın son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`.
- Dış varsayım: yeni yok.
