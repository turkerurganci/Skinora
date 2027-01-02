# T231 — P2P kolunun son notları (⚠ PARA testi)

**Durum:** ⏳ Devam ediyor (yapım bitti, bağımsız doğrulama bekliyor) · **Tarih:** 2027-01-02 · **Dal:** `task/T231-son-notlar` · **PR:** #486 · **Taban:** `feature/p2p-canli` (`34e6b2ac`, T228 dahil)

T229 ve T228 doğrulamalarının küçük notları ve bir zamana bağlı test. Para gönderen kod değişmedi. Değişen üretim kodu: işlem sayfasının rozeti, bir hukuk başlığı, bir SQL dosyasının yazdığı açıklama metni ve kabul ile iptal uçlarının çakışmadaki cevabı.

## Yapılanlar

| Madde | Önce | Sonra |
|---|---|---|
| 1. Testsiz üç koruma | Silinseler testler yeşil kalırdı | Toplama betiği satıcı ödemesini, alıcı iadesini ve geç ödeme iadesini reddeder (⚠ PARA); izleme betiği 29 günlük iptali reddeder; iptal sayfası başka ödemelerin iadesini saymaz |
| 2. Destek adresi testi | Yedi ön ek tanınıyordu | Kendi alan adlarımızdaki her adres yakalanır; izinli beş yer tek tek yazılıdır. Eski ön ekler başka alan adlarında da aranmaya devam eder |
| 3. SQL betikleri | Başlıklar ve veritabanına yazılan metin "M.5" ve "J.3" diyordu | §V.1 ve §V.2; yazılan metin testte birebir aranır |
| 4. Hukuk başlığı | Mahkeme cümlesi kalkınca başlık kalıyordu | Başlık da yalnız "Uygulanacak hukuk" olur (dört dil, içindekiler listesi dahil). Ayar kapalıyken metin aynı |
| 5. Rozet | İade kesinleşmeden "iade edildi" | İşlem sayfasında "İade bekleniyor", "İade ediliyor", "İade inceleniyor"; "iade edildi" yalnız kesinleşince |
| 6. Belgeler | Eski cümleler | `04_UI_SPECS` §7.3 ve C01, "Son güncelleme" tek kayıt (eskiler `STATUS_CHANGELOG`'da), T175 koşulu |
| 7. Zamana bağlı test | 1 saniyelik sınır istek yazılmadan dolabiliyordu | Sınır, istek karşıya vardıktan sonra iletilir |
| 8. Aynı anda iptal ve kabul | Kaybeden taraf genel hata (500) | 409 `TRANSACTION_CHANGED_CONCURRENTLY`: "İşlemin durumu değişti. Sayfayı yenileyin." (dört dil). Kazanan aynı, yeniden deneme yok |
| 9. Canlı halkaları yazan hata iletisi | | Yapıldı, sonra geri alındı: aynı iş `fix/p2p-test-hosts-isolated` dalında geliyor. `JobChainHost.cs` bu dalda değişmedi |
| 10. Runbook | | §I.6 (48 saat kesintide baştan başlar), §T madde 6 (askıya alırken açık ödeme sorunlarını devret) |
| 11. Etkin yönetici yokken genel hata | | Yalnız backlog: `EscalateWithoutActiveAdminSaysGenericError` ⚪ |
| 12. Düzenli iş testi | Düşünce nedeni görünmüyordu | İletide işin kaydı, bütün koşuları, sunucular, kuyruk ve bekçinin gördükleri. 90 saniye ve beklentiler aynı |
| 13. Runbook §R.1 | | İş kuyruktan alınırken bağlantı koparsa ne olur |
| 14. #485'in notları | Düzenli işlerin kuyruğunu ve saatini hiçbir test sabitlemiyordu | `RecurringJobRegistrationTests`: iş `default` kuyruğuna düşer, saat UTC. İki eski yorum ve 09 §13.7 örneği güncel; `JobFilterListReadDuringInstall` ⚪ |

## Seçimler

- **Oturumsuz izleyici:** sunucu ona iadenin hâlini göndermez. Rozet "İptal edildi" der; "iade edildi" demek doğrulanamaz bir iddia olurdu.
- **Listeler ve yönetici ekranları:** uçlar iadenin hâlini taşımıyor; etiket değişmedi, backlog `RefundedBadgeInListsSaysDone` (⚪).
- **Çakışma cevabı:** yeni kod açılmadı; aynı anlamdaki kod 07'de yönetici ve itiraz uçlarında vardı. Yalnız işlem satırının çakışması böyle döner; başka bir satırın çakışması hata olarak kalır.
- **Kararsız zincir testi için backlog satırı açılmadı:** kök neden bulundu, düzeltmesi öteki dalda.
- **Zaman aşımı testi:** istemcinin gerçek 1 saniyelik sınırı duruyor; yalnız bağlantıya iletilmesi, istek varana kadar tutuluyor. Karşı taraf artık 3 saniye beklemek yerine istemci kapatana kadar susuyor. Hatanın gerçekten zaman aşımı olduğu da aranıyor.

## Değişen testler

| Test | Değişiklik |
|---|---|
| `supportAddress.test.ts` | Dosya listesi yerine dosya + adres listesi; daha sıkı |
| `DroppedSweepProcedureTests` | Yazılan metin artık birebir aranıyor (önce yalnız hash) |
| `T172t_An_Answer_Lost_…(TimedOut)` | Yukarıdaki düzeltme; iddialar aynı, biri eklendi |
| `Concurrent_Cancel_During_Accept_…` | Eski adı `…_Rethrows_…` idi ve hatanın dışarı çıkmasını bekliyordu (500); artık 409 bekler, iptalin durduğuna bakar |

Silinen test yok.

## Yeniden üretim

### Zamana bağlı test (madde 7)

Yapay yavaşlık: bağlantı açıldıktan sonra istek yazılmadan 1,5 saniye beklendi (sınır 1 saniye). Yavaşlık depoya girmedi.

| Test | `T172t_` testleri |
|---|---|
| Eski, yavaş | 1 düştü (`TimedOut`, CI'daki gibi `Assert.True`), 28 geçti |
| Yeni, yavaş | 29 / 29 |
| Yeni, olağan | 29 / 29 |

### Aynı anda iptal ve kabul (madde 8)

Servisler değişmeden iki yarış testi de yakalanmamış `DbUpdateConcurrencyException` ile düştü (ayrı commit, kırmızı); düzeltmeden sonra kabul ve iptal sınıfları 106 / 106.

### Hata iletisi dolu mu (madde 12)

Testte bekçi başlatılmadı; test 90 saniyede düştü ve iletisi şuydu (yığın izi çıkarıldı):

```
the job did not run 3 more time(s) within 90 s
  now 2027-01-01T23:26:17.7672467Z, 2 run(s) ended, 5 expected
  host 1: RecurringClosed [], RecurringReopened 0, RecurringQueued 0
  host 2: RecurringClosed [], RecurringReopened 0, RecurringQueued 0
  record of t226-job:
    Error = System.InvalidOperationException: the database went away
    LastExecution = 2027-01-01T23:24:41.0901449Z
    LastJobId = 2
    NextExecution =
    RetryAttempt = 5
    score = -1.0000000000000000e+000
  servers:
    …, last heartbeat 2027-01-01T23:26:10.777
  queue: none
  jobs:
    job 1: 23:24:41:013 Enqueued Triggered by recurring job scheduler > 23:24:41:283 Processing > 23:24:41:347 Succeeded
    job 2: 23:24:41:157 Enqueued Triggered by recurring job scheduler > 23:24:41:283 Processing > 23:24:41:347 Succeeded
```

İletinin ilk hâliyle test art arda 10 kez koşmuştu: 10 / 10, 11–17 saniye. CI'daki düşüş yerelde yinelenmedi.

## Bozmalar

Her biri tek başına uygulandı ve geri alındı.

| Bozma | Düşen / geçen |
|---|---|
| Toplama betiğinden satır türü süzgeci çıkar | 3 / 4 |
| İzleme betiğinden 30 günlük sınır çıkar | 1 / 15 |
| İptal sayfası bütün iadeleri sayar | 2 / 73 |
| Zaman aşımı "hiç ulaşmadı" sayılır | 1 / 3 |
| Her çakışma "durum değişti" sayılır | 2 / 6 |
| Düzenli iş başka kuyruğa yazılır (iki ayrı yoldan) | ikisinde de 1 / 0 |
| Düzenli iş İstanbul saatiyle yazılır | 1 / 0 |
| Kayıt yine statik `RecurringJob` ile yapılır | 1 / 0 |
| Kabul ve iptal çakışmayı yakalamaz (eski kod) | iki yarış testi düştü |
| Sayfa rozete iadenin hâlini vermez | 12 / 4 |
| Bilgi yoksa rozet "iade edildi" der | 4 / 12 |
| Rozet başarısız iadeyi yok sayar | 8 / 8 |
| Çince hukuk başlığı eski hâlinde | 1 / 64 |
| İspanyolca başlık ayar kapalıyken de kısa | 1 / 64 |
| Türkçe metinde `yardim@` adresi | 1 / 6 |
| E-posta klasöründe `iletisim@` adresi | 1 / 6 |

## Testler

| Küme | Sonuç | Nerede |
|---|---|---|
| Arka uç birim testlerin tamamı (CI süzgeci; 11 derleme) | 3675 / 3675 | yerel |
| Kabul, iptal ve işlem ayrıntısı sınıfları (veritabanı) | 181 / 181 | yerel |
| `DroppedSweepProcedureTests` · `PostCancelRearmTests` (ayrıntı sınıfıyla) | 7 / 7 · 91 / 91 | yerel |
| `RecurringJobRescueTests` + `SelfReschedulingChainTests` | 42 / 42 | yerel |
| Madde 14 (#485 yerelde geçici birleştirilerek): yeni test + `ShortPeriodJobTests` · `AuthSteamEndpointTests` + `RecurringJobRescueTests` | 6 / 6 · 35 / 35 | yerel |
| `dotnet format` | temiz | yerel |
| Ön yüzün tamamı | 1010 geçti, 1 atlandı (tabanda da atlanan) | yerel |
| Ön yüz tip, lint, biçim, dil kataloğu | temiz | yerel |
| Değişmeyen entegrasyon sınıfları | CI'a bırakıldı | CI |

## Bilinen sınırlar

- **`RecurringJobRegistrationTests` #485 olmadan düşer** (o dala kadar kayıt statik sınıftan geçiyordu). Dal #485'i içermez; PR'ın CI'ı tabanla birleşik koştuğu için içerir.
- Destek adresi testi yalnız `frontend/src` ve `backend/src` altındaki metin dosyalarına bakar; parçalanarak yazılan adresi göremez.
- `04_UI_SPECS` v4.45 ve `plan/11_F9.md` v1.51: `plan/11_F9.md` v1.50, açık duran #484'ündür.
- Açık ödeme sorunları panelde görünmez ve devredilemez; runbook'taki yol sorgu ve elden devirdir. Sorgu sunucuda denenmedi.
- T173'ün aynı koşulu #484'te değişiyor; burada dokunulmadı.

**Dış varsayım:** yok. **Gerçek uç:** yok.
