# T232 — Ödemeden sonra kalan süre uyarısı işi (⚠ PARA yolu)

**Durum:** ⏳ Doğrulama tur 1 ✗ FAIL (B1 kırık test, B2 eksik metin); düzeltildi, yeniden doğrulama bekliyor · **Tarih:** 2027-01-02 · **Dal:** `task/T232-kalan-uyari-isi` · **PR:** #489 · **Taban:** `feature/p2p-canli` (`aa9bfa7c`; #484 sonradan alındı, `b8bc0391`)

**Kusur (T231 doğrulaması, B1):** ödeme kabul edilince, alıcıyı uyaran iş zamanlayıcıda kalıyordu. Durum makinesi aşamadan çıkarken işin kimliğini boşaltıyor, silme ondan sonra geliyordu. Kalan iş satıcıya teslim uyarısını saatler önce gönderiyor ve "uyarıldı" damgasını basıyordu; zamanı gelen uyarı hiç gitmiyordu.

**Şimdi:** satıcı teslim uyarısını zamanında ve bir kez alır. Tutar kararları, iade yolu, teslim süresi, olaylar, uyarı oranı ve taramanın seçtiği satırlar değişmedi.

## Yapılanlar

| Konu | Şimdi |
|---|---|
| Ödemenin kabulü | İşlerin kimliği geçişten önce alınır, işler kayıt kesinleştikten sonra silinir. Kayıt düşer ya da yinelenirse işler yerinde kalır; silme hatası günlüğe yazılır, kabulü düşürmez |
| Yönetici iptali, bekletmeden iptal | Aynı sıra, aynı yardımcı (`EndedTimeoutJobs`) |
| İkinci engel | Zamanlayıcıdaki uyarı işi yalnız ödeme aşamasında uyarır. Teslim uyarısının ayrı yöntemi var (`DispatchDeliveryWarningAsync`) ve onu yalnız tarama çağırır. Eski işin adı ve tek parametresi aynı: bu sürümden önce kuyruğa yazılmış işler çalışır |
| Metinler | `AmountValidationService` yorumu, `WarningDispatcher` ve `CancelTimeoutJobsAsync` açıklamaları, 05 §4.4, 09 §13.3 örneği, `T231_REPORT` düzeltme notu |
| "İşlem bu arada değişti" iletisi | İngilizce, Türkçe, İspanyolca ve Çince metin kabul ve iptal ekranlarında sabitten sınanır |

**Kaydı kim kesinleştirir (koddan):**

| Yol | Kesinleştiren | Silme |
|---|---|---|
| Ödeme (webhook, tarama, bekletme kalkınca, süre dolunca, yönetici iptalinde) | `PaymentOutcomeProcessor`, kendi veritabanı işlemi; dışarıda açık işlem varsa hata verir | commit'ten sonra, aynı sınıfta |
| Yönetici iptali, bekletmeden iptal | `AdminTransactionService`, kendi `SaveChangesAsync`'i | hemen sonrasında |

`ValidateConfirmedBuyerPaymentAsync`'in üretimde çağıranı yok; işleri silmez, açıklamasına yazıldı. `CancelTimeoutJobsAsync`'in de üretimde çağıranı kalmadı; arayüzden çıkarılmadı.

## Aynı sınıfın araması (koddan okundu)

- Durum makinesinin boşalttığı alanlar: uyarı işinin kimliği, uyarı damgası, dondurma alanları. Geçişten sonra okuyan başka yer bulunmadı.
- **Başka kusur, backlog ⚪ `FreezeDeletesJobsBeforeSave`:** dondurma ve devam ettirme işleri çağıranın kaydından önce siler ya da kurar. Kimliği doğru okurlar.
- **Başka kusur, `FailedDeliveryWarningStopsTheScan`:** bir teslim uyarısının kaydı düşerse o taramadaki sonraki uyarılar ve süre iptalleri de düşer. Doğrulama ölçtü, tur 1 sonrasında düzeltildi (aşağıda).
- **Zararsız:** ödeme süresi dolunca ve itiraz iadesinde kalan iş, işlemi bitmiş bulur ve bir şey yapmaz.
- Kullanıcı iptali (T231'de düzeldi) kendi kopyasını kullanıyor; kapsam dışı, dokunulmadı.

## Kanıt

Gerçek SQL Server ve gerçek Hangfire deposu: `PaymentPhaseJobsTests` (21).

| | Düşen / geçen |
|---|---|
| Düzeltmeden önce (ayrı commit `03767441`) | 19 / 2 |
| Düzeltmeden sonra | 0 / 21 |

Önce de geçen ikisi: ödeme uyarısının alıcıya gitmesi ve eski kuyruk kaydının çalışması. İkisi değişmemesi gereken davranıştır.

Yollar: tam, fazla ve sonradan tamamlanan ödeme × webhook ve tarama; kayıt ve commit hatası; gerçek kilitlenmeyle yineleme; silme hatası; satırın bilmediği iş; yönetici iptali ve bekletmeden iptal, kazanırken ve kaybederken.

### Bozmalar

Kopya ağaçta, her biri tek başına; yalnız ilgili testler koşuldu.

| Bozma | Düşen / geçen |
|---|---|
| Ödeme: kimlik geçişten sonra alınır (eski kusur) | 6 / 0 |
| Ödeme: işler kayıttan önce silinir | 5 / 0 |
| Ödeme: işler kayıt ile commit arasında silinir | 4 / 1 |
| Ödeme: işler hiç silinmez | 6 / 0 |
| Ödeme: yalnız fazla tutarda silme unutulur | 2 / 4 |
| Silme hatası yakalanmaz | 3 / 1 |
| İlk silme hatasında durulur | 3 / 1 |
| Uyarı işi teslim uyarısı da gönderir | 2 / 0 |
| Tarama ödeme yöntemini çağırır | 7 / 0 |
| Yönetici iptali: kimlik geçişten sonra alınır | 2 / 4 |
| Yönetici iptali: işler kayıttan önce silinir | 2 / 4 |
| Bekletmeden iptal: kimlik geçişten sonra alınır | 2 / 4 |
| Bekletmeden iptal: işler kayıttan önce silinir | 2 / 4 |
| Bozmasız | 0 / 21 |
| TR, ES, ZH ileti metni değişir | 6 / 45 |

### Testler

| Küme | Sonuç |
|---|---|
| `Skinora.Transactions.Tests`'in tamamı (iki küme: 520 + 2010) | 2530 / 2530 |
| API: ödeme sonucu, iptal yarışı, yeni testler, yönetici işlem sınıfı | 130 / 130 |
| API: bekletme, ödeme webhook'u, donma, yeniden başlatma, iş zinciri, işlem uçları | 286 / 286 |
| `FraudFlagServiceTests` | 18 / 18 |
| Birim testlerin tamamı (CI süzgeci, 11 derleme) | 3676 / 3676 |
| Ön yüzün tamamı; tip, lint, biçim | 1016 geçti, 1 atlandı (önceden de); temiz |
| `dotnet format` | temiz |

Hepsi yerelde. Öteki entegrasyon sınıfları CI'a bırakıldı.

**#484 alındıktan sonra yeniden koşulanlar:** birim testlerin tamamı 3772 / 3772; API'de yeni testler, ödeme sonucu, iptal yarışı, donma ve yeniden başlatma 189 / 189; işlem tarafında uyarı, tarama, zamanlayıcı, dondurma, yönetici işlemi ve tutar sınıfları 178 / 178; `FraudFlagServiceTests` 18 / 18; iki ön yüz testi 51 / 51; `dotnet format` ve tip denetimi temiz. Yukarıdaki tablo ve bozmalar birleşmeden öncedir.

### Değişen davranışa bakan testler

`CancelTimeoutJobsAsync`, `TimeoutWarningJobId`, `DispatchWarningAsync` ve `TimeoutWarningSentAt` bütün test projelerinde arandı; hepsi yukarıdaki kümelerde koştu.

- **API:** `PaymentPhaseJobsTests` (yeni), `CancellationRaceTests`, `FrozenTimeoutReleaseTests`, `RestartRecoveryServiceTests`, `SelfReschedulingChainTests`.
- **İşlem:** `AdminTransactionServiceTests`, `NetworkChoiceLifecycleTests`, `TransactionCancellationServiceTests`, `TransactionReadinessServiceTests`, `DeadlineScannerJobTests`, `TimeoutFreezeServiceTests`, `TimeoutSchedulingServiceTests`, `WarningDispatcherTests`, `TransactionStateMachineTests`, `AmountValidationServiceTests`.
- **Sahtecilik:** `FraudFlagServiceTests`.

**Değiştirilen testler:**

| Test | Değişiklik |
|---|---|
| `WarningDispatcherTests` | Ödeme işi teslim aşamasında uyarmaz, teslim süresi yazılı olsa da (önce süre boş olduğu için geçiyordu); teslim yöntemi yalnız teslim aşamasında satıcıyı uyarır (yeni) |
| `TimeoutTestSupport` | Taramanın sahte göndericisi ödeme yöntemini kabul etmez |
| `AmountValidationServiceTests` | Sahte zamanlayıcı yalnız kimlik bırakmayı kabul eder; erken silme testi düşürür |
| `PaymentOutcomeTests`, `FraudFlagServiceTests` | Yalnız arayüz uyumu |
| `AcceptForm.test.tsx`, `StateActionPanel.test.tsx` | İleti dört dilde |

Silinen test yok.

## Ölçülmeyenler

- Deneme yayınında ve gerçek takasta görülmedi.
- Bu sürümden önce erken damgalanmış işlemler onarılmaz: satıra bakarak ayırt edilemez, o işlemlerde teslim uyarısı gitmez.
- Backlog'daki `FreezeDeletesJobsBeforeSave` koddan okundu, koşulmadı.

**Sürümler:** 05 v3.105, 09 v1.14. 07'nin sözleşmesi değişmedi. Plan satırı yok: bu kolun T223 ve sonrası görevlerinin plan belgesinde satırı yok, kayıt durum tablosunda.

**Dış varsayım:** yok. **Gerçek uç:** yok.

**CI sonrası (koşu 53264663633):** `NetworkContractTests`in üç testi düştü: sahte tutar servisi (`Mock.Of`) yeni `PaymentDecision` için boş değer döndürüyordu. Sahte servis artık "karar yok" cevabı verir; iki sınıf yerelde 28 / 28. Üretim kodu değişmedi.

## Tur 1 düzeltmeleri

- **B1 (kırık test):** yukarıdaki "CI sonrası" notu. Neden: aramada dönüş türü değişen `IAmountValidationService`'i taklit eden testler aranmamıştı.
- **B2 (⚠ PARA yolu, kod):** metin yerine davranış düzeltildi. Düşen teslim uyarısından sonra `DeadlineScannerJob` izlenenleri temizler; uyarılar artık süresi dolan satırlar okunmadan **önce** gönderilir, böylece temizlik o satırları düşürmez. Yeni test gerçek uyarı servisiyle bir satırı kayıttan hemen önce değiştirir: öteki uyarı gider, süresi dolan işlem aynı turda iptal edilir. İki bozma da kırmızı: temizlik yok; uyarılar satırlar okunduktan sonra.
- **Not 3:** backlog satırına satıcının hazır bildirimi eklendi. **Not 5:** eski iş metni üretimdeki gerçek biçimiyle sınanıyor (`System.Guid, mscorlib`). **Belgeler:** 06 §3.5 (v6.80) ve 09 §13.3, `TimeoutWarningSentAt`'in teslim aşamasında da kullanıldığını ve devam ettirmede sıfırlanmadığını yazıyor.
- **Dokunulmadı:** not 1 (`ChangeTracker.Clear`'ın testi; üretimde bu redde giden yol yok), not 2 (çağıranı kalmayan `CancelTimeoutJobsAsync`), not 4 (itirazdan kalan zararsız işler).
- **Koşular:** `PaymentPhaseJobsTests` 21 / 21, `DeadlineScannerJobTests` + `WarningDispatcherTests` 36 / 36; biçim temiz. Kalanı CI'da.
