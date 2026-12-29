# T179 — Başarısız giden satırı yeniden gönderme aracı, sunucu tarafı (⚠ PARA)

**Faz:** F10 | **Durum:** ✓ Tamamlandı (doğrulama tur 1, 2 ve 3 FAIL; tur 3'ün tek engeli ölçümle kapandı) | **Tarih:** 2026-12-29

---

## Sorun

1. `FAILED` olan giden satır (ödeme, iade, toplama) bir daha gönderilemiyordu; elle SQL yazmaktan başka yol yoktu.
2. Yanlış satırı yeniden açmak parayı iki kez gönderir. TRON servisi imza günlüğü tutmaz, bu yüzden satırın hatırlamadığı bir ilk deneme yalnız zincirden bulunabilir.
3. Ethereum servisi aynı kimliği yeniden imzalamaz: geri dönen satır kuyruğa alınsa bile eski hash'i geri verir ve para gitmez.
4. Sonucu belirsiz kalan gönderim için yazılı ve denenmiş bir yordam yoktu.

## Yeniden üretim

Hata düzeltmesi değil, yeni araç; ayrı bir "önce kırmızı" commit'i yok. Sorun 3 testle gösteriliyor: `Replacement.test.ts` "without the reverted hash: the journal answers with the old one" (eski istek biçimi, yeni imza yok).

## Yapılanlar

**Araç (backend, 07 §9.37, AD66–AD70):**
- Bir yönetici ister, başka bir yönetici onaylar ya da reddeder. Tablo `OutboundRowRetries` (06 §3.8c); satır başına tek açık istek.
- Kanıt istekte ve onayda ayrı ayrı okunur:
  - Hash varsa: işlem kesinleşmiş **ve** geri dönmüş olmalı; iki ayrı okuma aynı şeyi söylemeli.
  - TRON, her satır türü: aynı göndericiden aynı alıcıya, zincirdeki token'la, aynı tutarda sahipsiz başarılı gönderim olmamalı. Arama satırın damgası ve oluşma anının eskisinden 1 saat önce başlar; kesin blok, satırın son gönderilebileceği andan 10 dakika sonrasını geçmiş olmalı.
  - Ethereum: imza günlüğü satırla çelişmemeli ve **her satırda** hesabın bütün nonce'larını açıklamalı (tur 1 düzeltmesi).
- Okunamayan, eksik ya da çelişen cevap rettir. Belirsiz satır, iade için kapatılmış ödeme, yaşayan kapatma kaydı, iade yoluna girmiş işlem de rettir.
- Onay, işlemin kilidi altında kayıtları yeniden okur; satır istekten beri değiştiyse reddeder. Satır tek güncellemede `PENDING` olur; hash, damgalar, sayaçlar, gönderim onayı ve günlük iade sayacı boşalır. Eski hâli denetim kaydındadır.
- Açılan satır sıradan satırdır: gönderim onayı (AD41), T172t son denetimi, T177 yaptırım denetimi ve günlük iade sınırı yeniden uygulanır.

**TRON servisi:** `POST /api/transfer/search` (yalnız okur; bütün sayfalar okunmadan cevap vermez).

**Ethereum servisi:** `POST /api/transfer/signing-record` (yalnız okur). Gönderim isteğine `replacesRevertedTxHash`: kimlik, ancak servisin kendisi o hash'i kesin ve geri dönmüş okursa, hash başına bir kez, yeni nonce ile yeniden imzalanır (günlük kaydı `…:r1`).

**Yordam:** DEPLOY_RUNBOOK §S; `scripts/db/list-unsettled-outbound-rows.sql` (okur), `scripts/db/settle-outbound-row.sql` (koşulları kendi denetler, önizlemesi vardır, denetim kaydını yazar).

## Kabul kriterleri

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | İki kişi | ✓ | `The_Admin_Who_Asked_Cannot_Approve`; ayrıca veritabanı kısıtı |
| 2 | Yalnız gitmediği kanıtlanan satır; TRON araması; eski hash kayda, alanlar boş | Tur 2'ye kadar burada ✓ yazıyordu; **yanlıştı**: yeniden açılan satırda arama gerçek gönderenden yapılmıyordu (tur 2, bulgu 1). Düzeltildi, yeniden doğrulanacak | `Anything_But_A_Final_Revert…`, `A_Tron_Row_Whose_Earlier_Attempt_Left…` (8 tür/hâl), `The_Ethereum_Journal_Must_Agree` (12), `A_Reverted_Payout_Is_Opened…`, `A_Reopened_Payout_That_Left_Is_Never_Paid_Again` |
| 3 | Belirsiz ve `REFUND_SUPERSEDED_PAYOUT` ret | ✓ | `A_Row_Whose_Outcome_Is_Unknown…`, `A_Payout_Closed_For_A_Refund…` |
| 4 | Kanıt iki kez; değişen satır ret | ✓ | `A_Transfer_That_Turns_Up_Between…`, `A_Row_That_Changed…` (7 alan) |
| 5 | T172t ve T177 yeniden | ✓ | `A_Reopened_Payout_Waits_For_A_Hold_A_Dispute_And_The_Sanctions_List`, `A_Reopened_Payout_Of_A_Transaction_That_Turns_To_Refund…` |
| 6 | O2 yarışları | ✓ | `OutboundRowRetryRaceTests` (9) |
| 7 | Denetim kaydı, dört dil, §N.8 | ✓ | `catalog-parity.test.ts` (41); DEPLOY_RUNBOOK §N.8 |
| 8 | Önce 06, 07, 04 | ✓ | 06 v6.65, 07 v4.54, 04 v4.36 (öneriler ⚠ ile) |
| 9 | Beyan yok; yordam; üç sonuç; §D adımı | ✓ | DEPLOY_RUNBOOK §S, §D; `UnknownOutcomeProcedureTests` |
| 10 | Ağ başına ölçüt; Ethereum'da gerçekten yeniden gönderim | ✓ (taklit zincir) | `Not_Paid_The_Tool_Accepts…`, `Nothing_Is_Written_Before…`, `Replacement.test.ts` |
| 11 | Eski metin kalmadı | ✓ | §M.5, §N.8; "T179 ile gelir" taraması temiz |
| 12 | T172t'den önceki TRON satırları | ✓ | `An_Old_Tron_Payout_Whose_First_Attempt_Left…`, `The_List_Shows_Every_Row…`; §S.7 |
| 13 | O1, O3, O4 | ✓ | Aşağıda |

## Bozmalar

Her satırda tek denetim çıkarıldı, ilgili testler koşuldu, dosya birebir geri alındı (SHA-256 ile denetlendi). **94 bozmanın 93'ü kırmızı.**

| Grup | Sayı | Çıkarılan denetimler |
|---|---|---|
| Kayıt retleri | 12 | aynı yönetici · yalnız `FAILED` · yalnız giden · belirsiz · iade için kapatılmış · yaşayan kapatma · iade başladı · ödeme çıkmış olabilir · iade yolunda toplama · kesinti iki kez · gönderen çözülemiyor · istek bir kez |
| Onay ve kilit | 5 | kanıtın yeniden okunması · parmak izi · işlem kilidi · kilit altında yeniden okuma · koşullu güncellemeyle birlikte |
| Hash kanıtı | 4 | geri dönmüş · kesinleşmiş · başka hash için cevap · ikinci okuma |
| TRON araması | 7 | sahipsiz gönderim · gerçek token · başlangıç anı · `FAILED` satır sahip değil · soğuk cüzdan · kesin blok · 10 dakika |
| Ethereum günlüğü | 4 | bilinmeyen imza · nonce çatışması · geri dönmemiş · eksik nonce |
| Açılan satır | 9 | hash · damga · `RetryCount` · `ConfirmationCount` · gönderim onayı · iade sayacı · ret kaydı · eski hash'in gönderime yazılması · `REVERTED_HASH_MISMATCH` damgayı silmez |
| Backend'in servis cevabını okuması | 7 | eksik alan, boş hash, başka hesap, kesin değil, eksik ve bekleyen nonce |
| Ethereum servisi | 12 | durum, kesinlik, çatışma, bilinmeyen hash, bir kez, kayıp günlük (3), başka parametre, nonce sayımı (3) |
| TRON servisi | 10 | sayfalar, sayfa sınırı, kesinleşmiş, okunamayan kayıt, tutar, alıcı, sözleşme, başarısız cevap, HTTP hatası, blok zamanı |
| SQL betiği | 24 | 23 ret koşulu ve önizleme |

- **İlk koşuda yeşil kalan 8 bozma** için test eklendi ya da sıkılaştırıldı, hepsi kırmızıya döndü. En önemlisi **işlem kilidiydi**: eski yarış testleri kilit olmadan da geçiyordu. Yeni test (`No_Ruling_Can_Be_Saved_Between_The_Approvals_Last_Reading_And_Its_Write`) alıcı lehine kararı onayın son okuması ile yazması arasına sokuyor.
- **Yeşil kalan 1 bozma:** SQL betiğinde `51050` (güncelleme anında satır değişmiş). Satır o ana kadar kilitli olduğu için bu hâl oluşamaz; ikinci emniyet olarak duruyor.
- Onaydaki koşullu güncelleme de tek başına denenemez: satırın değiştiğini önce kilit altındaki parmak izi yakalar.

## Test sonuçları

| Küme | Sonuç |
|---|---|
| Bütün birim testleri (CI süzgeci, Release) | 3.547 / 3.547 |
| Entegrasyon ve sözleşme: Transactions, Shared, Platform, Disputes | 1.000 · 21 · 77 · 62, hepsi yeşil |
| Entegrasyon: API projesinin tamamı (LocalDB) | 1.432 / 1.432 |
| Ethereum servisi: vitest, eslint, prettier, `tsc` | 1.052 / 1.052, temiz |
| TRON servisi: vitest, eslint, prettier, `tsc` | 911 / 911, temiz |
| Ön yüz: vitest (`src/i18n`, `src/types`), eslint, prettier, `tsc`, `i18n:check` | 163 / 163, temiz |

**SQL gerçek `sqlcmd` ile de denendi** (LocalDB, bütün geçişlerle kurulmuş ayrı veritabanı): liste ve önceki/sonraki satırlar kesilmeden çıkıyor; boş dosya `Msg 51001`; önizleme `PREVIEW ONLY`; uygulama `WRITTEN` ve denetim kaydı; ikinci uygulama `Msg 51010`.

**LocalDB zaman aşımı:** ara koşuda (392 test) dört test `Connection Timeout Expired` / `Execution Timeout Expired` ile düştü (`OutboundRowClosureTests` 2, `PayoutRefundExclusivityTests` 1, `SanctionedDestinationTests` 1); yeniden koşuda dördü de yeşil.

## Değişen mevcut testler

| Dosya | Ne | Gerekçe |
|---|---|---|
| `EnumTests.cs`, `AuditLogCategoryMapTests.cs`, `catalog-parity.test.ts` | Yeni denetim eylemleri (41 değer) | Eylem listesi eşitliği; 05 §12.2 |
| `AdminWalletsEndpointTests.cs` | Yeni servisin taklidi kaydedildi | Beklenti değişmedi |

P2P'nin öteki testleri değiştirilmeden geçiyor (O1).

## Emin olmadıklarım ve bilinen sınırlar

1. **`NONCE_TAKEN` satırı araçla açılamaz.** Servis aynı kimliği çatışma varken yeniden imzalamaz; satıcı ödenmemiş kalır, sahibe sorulur (§S.5).
2. **Günlüğü eksik Ethereum hesabında** (`missingNonces` > 0) araç **hiçbir** satırı açmaz, ve bu durum **kendiliğinden düzelmez** (backlog `AcknowledgedNonceClosesRetryTool` 🟡; bedeli artık §D 7.5'te ve ilk kurulum notunda yazılı); "gitmedi" ve "geri döndü" de yazılamaz. (Tur 1'e kadar burada "hash'siz satır hiç açılamaz" yazıyordu; yanlıştı: günlükte eski kaydı olan, yeniden açılmış hash'siz satır kabul ediliyordu.) Güvenli yön, ama günlük bir kez kaybolduysa ya da sıcak cüzdan Skinora'dan önce kullanıldıysa o hesap için kalıcıdır; operatörün §D onayı eksiği kapatmaz. Hash'i geri dönmüş ödemede alıcı iadesi yine açılabilir.
3. **Gönderim onayı (AD41) ve günlük iade sınırı yeniden istenir** (öneri ⚠): ilk onay eski denemeye aitti.
4. **TRON'da onay, istekten en az ~11 dakika sonra verilebilir.** Kesin blok istekten sonraki 10 dakikayı geçmelidir.
5. **Günlüğü olmayan Ethereum hash'inde** alıcı ve tutar makbuzdan denetlenmez (geri dönen işlem transfer kaydı bırakmaz); gönderen, sözleşme, durum ve kesinlik denetlenir.
6. **Göndereni boş satırda** ağın kayıtları ve bugünkü ayar birden çok sıcak cüzdan gösteriyorsa araç ve SQL reddeder; satır proje sahibine kalır. (Tur 2'ye kadar burada yalnız göndereni **boş** satır anılıyordu; asıl tehlike göndereni dolu ama **bayat** satırdaydı.) T179'dan sonra damgalanan satırda gönderen gerçek hesaptır. **T179'dan önce** damgalanmış satırda bayat olabilir ve SQL bunu ayırt edemez: §S.1 bütün sıcak cüzdanları aratır.
7. **Geri dönen denemenin ağ ücreti** (`PlatformNetworkCost`) satırda yeni denemeninkiyle değişir; eskisi yalnız denetim kaydında kalır.
8. **Yeni imzadan sonra Ethereum servisinin eski sürümüne dönülemez:** eski sürüm `:r1` kaydını tanımaz ve açılmaz (§S.6 "Sürüm geri alma uyarısı").
9. **`OUTBOUND_ROW_SETTLED`** denetim eylemi kriterde yoktu, yordamın kaydı için eklendi (öneri ⚠).
10. **Ekran T215'te.** O güne kadar araç API çağrısıyla kullanılır (§S.6).
11. **Çalışma ortamı kopyalama listesi** (`scripts/rootless/lib.sh`, `MONEY_TABLES`) yeni tabloyu saymıyor: geçiş kurulmadan koşulursa betik bozulurdu.
12. `OutflowHeldAt` gelince (T201/T203) araç ve SQL betiği onu da boşaltmalıdır (06 §9.4'te yazılı).

## Gerçek uç denemesi (2026-12-29, yönetici; yalnız okur)

TRON araması ana ağdaki gerçek uçta iki kez denendi. **Birincisi** tur 2 düzeltmesinden önceki, kontrat süzgeçli istekleydi (iki koşu, ilkinde 35 istek; aşağıdaki tablo). **İkincisi** bugünkü, süzgeçsiz istekle: "Doğrulama tur 3" bölümünde.

| Soru | Cevap |
|---|---|
| Üç gerçek gönderim, kendi tutarı ve token'ıyla | Üçü de bulundu, doğru hash |
| Tutar bir birim fazla; öteki token | Eşleşme yok |
| Geçmişi izin verilen sayfa sayısından uzun hesap | `TRANSFER_SEARCH_UNREADABLE`; "bulunamadı" demiyor |
| Başlangıç anı | `min_timestamp` saniyeye **aşağı** yuvarlanıyor: en çok bir saniye fazla okunur, gönderim atlanmaz |
| Kesinleşmiş blok ne kadar geride | ~61 sn |
| Aynı aralık tek parça ve dört parça | 151 ve 151 kayıt, eksik yok |

**Ölçülmedi:** zincirde gerçekten geri dönmüş bir satır; §S.3'teki `wget` komutları çalışan konteynerlerde; Ethereum günlük okuması gerçek uçta.

## Dış varsayımlar

- TronGrid listesi `meta.fingerprint` bitene kadar tamdır ve geri dönen işlemi göstermez (TronGrid belgesi). Alan okunamazsa arama hata verir.
- Kesinleşmiş ve geri dönmüş Ethereum işlemi bir daha başarılı olamaz (nonce tüketilmiştir).

## Altyapı

- **Geçiş:** bir tane, `20261229060256_T179_OutboundRowRetries`; yalnız kendi tablosu, kısıtları ve dizinleri. Geri alma, kayıt varsa `50179` ile durur. T182'nin geçişinden sonra gelir (aşağıda "Main ile üçüncü birleştirme").
- **Ayar:** yok.
- **Kurulum sırası:** iki zincir servisi ve backend birlikte. Eski servisle backend açılırsa araç "zincir servisi cevap vermedi" der ve reddeder.
- **Paralel işler:** T178 ve T181'in dosyalarına dokunulmadı.

## Başlangıç durumu

Çalışma ağacı temizdi. Main'in son bitmiş üç CI koşusu yeşildi: 52407827439, 52402233944, 52402164894. Bağımlılık T177 ✓ (PR #432).

## Main ile birleştirme (2026-12-29)

`origin/main` iki adımda alındı: `7da8ae1b` (T181, #436) ve iş sürerken giren `7019a4aa` (T178, #437). Çakışma yalnız belgelerde ve `EnumTests.cs`'teydi; üretim kodunda yalnız bir yorumdaki bölüm numarası değişti.

- **Belgeler:** 05 v3.77, 06 v6.65, 07 v4.54, 08 v3.79. 06 §2.33'ü T181 aldı; `OutboundRowRetryStatus` §2.35 oldu. Backlog yeniden sayıldı: 94 aktif / 191 çözülmüş, main ile aynı. Enum sayısı 36.
- **Geçiş:** sıra T181, T181, T179. Model görüntüsü EF'e yeniden ürettirildi (deneme geçişi boş çıktı, silindi), T179'un `Designer`'ı birleşik modelden; `Up` / `Down` değişmedi. `has-pending-model-changes` temiz; prova testleri (boş ve dolu veritabanı) yeşil.
- **T181 kolonları:** `BlockTime`, `PaymentTimingDecision` ve `RefundEvaluatedAt` yalnız gelen ödemeye aittir; açılan giden satırda boştur, araca ekleme gerekmedi. Araç ve SQL kanala bakmaz: `MARKETPLACE` işleminde aynı retler ve tek gönderim (`A_Marketplace_Payout_…`, 6 durum).
- **`PayoutReleasedAt`:** araç dokunmaz, 05 §12.10'a göre yalnız `MarketplacePayoutReleaseJob` (T201) boşaltır. O iş çalışmadan satır araçla açılırsa eski yer dolu kalır; "yer baştan istenir" kuralını T201 sağlamalıdır. Bugün alanı okuyan ve yazan kod yok.
- **T178:** araçla açılan ödeme dondurma sırasında onaylanınca kaldırma ya da dakikalık tarama işlemi bir kez tamamlar; dondurmada gelen ikinci ödeme önce karara bağlanır (`ReopenedPayoutCompletionTests`, iki ağ, 4 durum).

| Küme (birleşik ağaç) | Sonuç |
|---|---|
| Birim testler (CI süzgeci) | 3.553 / 3.553 |
| API: `OutboundRow*`, yordam, araç uçları, T178 etkileşimi | 242 / 242 |
| API: T176 ve T181 geçiş provaları, blok zamanı, T178, T172t, T177 | 207 / 207 |
| Transactions: kanal ve sözleşme | 154 / 154 |
| TRON servisi · Ethereum servisi (vitest, `tsc`) | 914 · 1.058, temiz |

Birim koşusunda 16 bildirim testi önce kırmızıydı: komutta LocalDB değişkeni yoktu, testler Docker aradı. Değişkenle yeniden koşuda 271 / 271. İlk birleştirmenin yüklü koşusunda `T172t_An_Answer_Lost_After_The_Request_Arrived_Proves_Nothing(TimedOut)` bir kez düştü (gerçek sokette zaman aşımı); son koşuda yeşil. API entegrasyonunun tamamı yeniden koşulmadı, CI'a kaldı.

## Doğrulama tur 1: FAIL (2026-12-29) ve düzeltme

### Bulgular

| # | Bulgu | Yapılan |
|---|---|---|
| 1 | ⚠ PARA: hash'i boş ama günlükte eski kaydı olan (yeniden açılmış) satırda araç eksik nonce'u kanıta yazıp **kabul ediyordu**; yordamın "geri döndü" kolu da bakmıyordu | Günlük artık **her** Ethereum satırında sağlam olmalı (araç: istekte ve onayda; SQL: `REVERTED` ve `NOT_SENT`). 05 §12.10, 07 §9.37, §S.3 aynı kuralı söyler. Aynı sınıfın geri kalanı aşağıda |
| 2 | Lint kırmızıydı | Tur sırasında kapanmıştı |
| 3 | Main ile çakışma | Aşağıda "Main ile üçüncü birleştirme" |
| 4 | Listede arama başlangıcının payı yok | Araçtaki gibi bir saat erken; yedekten dönmüş satırda işlemin oluşma anından |
| 5 | "Gitmedi"de gönderen sorulmuyor | `@sender` üç sonuçta da zorunlu ve satırın gerçek göndereniyle (depozit ya da sıcak cüzdan) karşılaştırılır; bilinemiyorsa ret (`51043`, `51045`) |
| 6 | Testsiz üç davranış | Üç test: tavan muafiyetinin silinmesi, `:r1` kaydında izin, on ve üstü yeniden imzanın sırası |
| 7 | Yetkisi alınan yönetici belirteç süresince işlem yapabilir | Backlog `RevokedAdminActsUntilTokenExpires` ⚪ (T179'dan önce de vardı) |

**Önce kırmızı:** `ec8f4c97`; değişmemiş kodda 9 backend ve 4 servis testi düştü.

### 4. adım: günlük tavan cevabı damgayı silince ne oluyordu

Başlangıç: ödeme imzalandı ve zincire girdi, cevap kayboldu (damga dolu), günlük imzadan önceki yedekten döndü. Servis tavan, ücret ya da kur yüzünden nonce'a bakmadan "bekle" diyordu; backend "bekle"yi "imzalanmadı" sayıp damgayı siliyordu.

| Damga silindikten sonraki yol | Düzeltmeden önce | Yalnız araç düzeltilseydi | Şimdi |
|---|---|---|---|
| Aynı satırın yeniden gönderimi | Nonce kuralı durdurur; operatör §D'de satırı eşlemeden onaylarsa **çift ödeme** | aynı | Damga silinmez; satır belirsiz kalır |
| **Alıcı lehine karar, toplanmamış depozitten iade** | **Ödeme + iade.** Depozit ayrı hesaptır, sıcak cüzdanın nonce kuralı onu durdurmaz | **açık kalırdı** | Kapalı: `JOURNAL_BEHIND_CHAIN` döner, damga kalır, `PAYOUT_MAY_HAVE_LEFT` |
| Alıcı lehine karar, sıcak cüzdandan iade | Nonce kuralı durdurur | aynı | Kapalı |
| Elle "gitmedi" (SQL) | Satır artık belirsiz görünmediği için reddeder ve listelemez | aynı | Satır belirsizdir; günlük sağlam olmadan yazılamaz |
| Yeniden gönderme aracı | **Kabul** | Ret | Ret |
| Kapatma aracı | Yalnız doğrulanmış hash bağlar, para göndermez | aynı | aynı |

**Düzeltme servistedir:** `TransferService.signNew` "bekle" demeden önce hesabın nonce'unu okur; günlük gerideyse cevap `JOURNAL_BEHIND_CHAIN`'dir. Sağlam günlükte cevap değişmez, bekleyen gönderim başına birkaç okuma eklenir. **Kalan sınır** (08 §11.5): düğüm kayıp işlemi görmüyorsa ya da operatör satırı eşlemeden nonce'u onaylarsa bu denetim yetmez; §D gönderimi o yüzden kapalı tutar.

### Aynı sınıf: kanıt eksikken kabul eden dallar

**Bu tablo eksikti (tur 2):** yalnız *boş* alanları saydı. Dolu ama eski göndereni taşıyan satır listede yoktu ve araç da SQL de onu kabul ediyordu. Tam tablo "Doğrulama tur 2" altındadır.

| Yer | Eksik olabilen kanıt | Önce | Şimdi |
|---|---|---|---|
| Araç, Ethereum: hash'siz, günlükte eski kayıt | Sonraki imzanın kaydı | **Kabul** | `SIGNER_RECORD_CONFLICT` |
| Araç, Ethereum: hash'li, geri dönmüş | Aynı kimliğin başka imzası | **Kabul** | Aynı ret |
| Araç, Ethereum: hash biliniyor, günlükte kayıt yok | Kaydın kendisi | **Kabul** | Aynı ret |
| Araç, Ethereum: kayıt yok, hash yok | Nonce'lar | Ret | Ret |
| Araç, TRON: göndereni boş satır | Gerçek gönderen (cüzdan değişmişse) | **Kabul**, bugünkü cüzdan aranıyordu | `ROW_TRANSFER_UNRESOLVED` |
| Araç, TRON: yedekten dönmüş satır | Satırdan eski gönderim | **Kabul**, arama satırdan başlıyordu | Arama işlemin oluşma anından |
| Araç, TRON: sayfa, blok zamanı, hash okuması | Cevabın bir kısmı | Ret | Ret |
| SQL `REVERTED`, Ethereum | Nonce'lar | **Kabul** | `51035` |
| SQL `NOT_SENT` + `NONCE_TAKEN` | Başka açıklanamayan nonce | **Kabul** | `51035` (tam bir eksik nonce olmalı) |
| SQL `NOT_SENT` ve `REVERTED` | Kanıtın hangi hesap için okunduğu | **Kabul** | `51043` / `51045` (satırdaki gönderen bayatsa yine kabul ediyordu; tur 2'de kapandı) |
| SQL `SENT` | Başarı | Kabul: ikinci ödeme doğurmaz, onay işi zincirden okur | Aynı; gönderen de karşılaştırılır |
| Yordam §S.3 "nonce'u başkası kullanmış" | O işlemin ne olduğu | Bakılması istenmiyordu | İşlem açılır; satırı ödüyorsa sonuç "gitti" |
| Yordam §S.7 (eski TRON satırı, iade) | İlk denemenin hash'i | Sistem durdurmaz, operatör adımı | Değişmedi |

### Düzeltmenin bozmaları

20 bozmanın 20'si kırmızı; her birinden sonra dosya SHA-256 ile birebir geri alındı.

| Yer | Çıkarılan | Kıran test |
|---|---|---|
| Ethereum servisi | "Bekle"den önce nonce okuması: ücret, kur ve iade tavanı | `Replacement.test.ts` (3) |
| Ethereum servisi | Aynı okuma: günlük tavan | `Replacement.test.ts` (1) |
| Ethereum servisi | On ve üstü yeniden imzanın sırası | `Replacement.test.ts` (3) |
| Ethereum servisi | `:r1` kaydında izin satır kimliğiyle | `Replacement.test.ts` (1) |
| Araç | Günlük her satırda sağlam olmalı | `A_Reopened_Row_Without_A_Hash…` (4), `The_Ethereum_Journal_Must_Agree` |
| Araç | Hash biliniyor, kayıt yok | `The_Ethereum_Journal_Must_Agree(none)` |
| Araç | Yedekten dönmüş satırın arama başlangıcı | `A_Row_Written_Again_By_A_Restore…` |
| Araç | Başka sıcak cüzdan | `A_Payout_Without_A_Sender…` (2) |
| Araç | Tavan muafiyetinin silinmesi | `A_Reopened_Deposit_Refund_Needs_A_New_Release…` |
| SQL | `REVERTED`'da nonce'lar | `A_Reopened_Ethereum_Row…`, `A_Row_That_Was_Never_Reopened…` (4) |
| SQL | Boş sayı | 4 test |
| SQL | `NONCE_TAKEN`'da tek eksik nonce | `An_Ethereum_Nonce_Used_By_Another…` |
| SQL | Gönderen karşılaştırması; gönderen zorunlu | `Every_Result_Names_The_Rows_Own_Sender` ve öteki (7; 6) |
| SQL | Tek sıcak cüzdan | `A_Sender_The_Records_Cannot_Tell…` (2) |
| SQL | Toplamadan sonraki iadenin göndereni | `Every_Result_Names…(ETHEREUM, BUYER_REFUND)` |
| SQL | Toplaması yoldaki iade | `An_Ethereum_Refund_Whose_Sweep…` |
| Liste (3 bozma) | Bir saat; yedekten dönmüş satır; iki andan erkeni | `The_Search_Starts_Where_The_Tool_Starts_It` (ilk ikisi), `The_List_Shows_Every_Row…` (üçüncüsü) |

Araçtaki beş bozma tek koşuda birlikte denendi; her biri ayrı testi kırdı.

### Main ile üçüncü birleştirme (T182, `a100ad10`)

- **Kod:** çakışma yalnız iki görevin aynı listeye eklediği satırlardaydı; ikisi de duruyor (main'inkiler önce). Denetim eylemi 48, enum 47.
- **Belgeler:** 04 v4.37, 05 v3.78, 06 v6.66, 07 v4.55, 08 v3.80, plan v1.10. 06 §2.35–§2.45'i T182 aldı; `OutboundRowRetryStatus` §2.46 oldu. Backlog 96 aktif / 192 çözülmüş (`awk`).
- **Geçiş:** eskisi silindi, model görüntüsü main'den alınıp EF'e yeniden ürettirildi: `20261229060256_T179_OutboundRowRetries`, T182'den sonra. `Up` eskisiyle aynı, `Down`'ın kayıt varken duran koşulu geri kondu. `has-pending-model-changes` temiz.

| Küme (birleşik ağaç) | Sonuç |
|---|---|
| Birim testler (CI süzgeci, Release) | 3.639 / 3.639 |
| API: geçiş provaları (T176 → T181 → T182 → T179), `Down`, SQL yordamı | 136 / 136 |
| API: yeniden gönderme ve kapatma aracı, yarışlar, ayar ve yetki uçları | 217 / 217 (3'ü ikinci koşuda) |
| Pazar yeri modülü (şema, hesaplar) · ayar tohumu | 99 / 99 · 7 / 7 |
| Sözleşme testleri (API, Shared, Transactions) | 24 · 5 · 131, hepsi yeşil |
| Ethereum servisi (vitest, `tsc`, eslint) | 1.065 / 1.065, temiz |
| Ön yüz: `src/i18n`, `src/types`, `tsc`, `i18n:check` | 163 / 163, temiz |
| `dotnet format` | temiz |

LocalDB'yi dört çalışma ağacı aynı anda kullanıyordu: ilk koşuda geçiş provalarının 35'i, araç kümesinin 3'ü bağlantı ya da sorgu zaman aşımıyla düştü (doğrulama hatası yok). İki iş parçacığıyla yeniden koşuda hepsi yeşil. API entegrasyonunun tamamı birleşik ağaçta yerelde koşulmadı, CI'a kaldı.

### Emin olmadıklarım (bu tur)

- **Kural istenenden geniş:** günlük yalnız hash'siz satırda değil, her Ethereum satırında ve her "geri döndü" sonucunda sağlam olmalı. Bedeli: günlüğü bir kez kaybolmuş ya da Skinora'dan önce kullanılmış hesapta araç hiç satır açmaz.
- **Zincirde görünmeyen kayıp işlem:** düğüm onu görmüyorsa hiçbir nonce denetimi yakalamaz; §D'nin gönderimi kapalı tutma adımı tek emniyettir.

## Doğrulama tur 2: FAIL (2026-12-29) ve düzeltme

### Bulgular

| # | Bulgu | Yapılan |
|---|---|---|
| 1 | ⚠ PARA: gönderen hesap damgayla kaydedilmiyordu. Cüzdan değişmiş ve yeniden açılan ödeme gönderilirken süreç ölmüşse satır **eski** cüzdanı gösteriyor, kanıt orada aranıyor, satıcı iki kez ödeniyordu | Aşağıda |
| 2 | Nonce onayı aracı o hesapta kalıcı kapatıyor, adım bunu söylemiyordu | §D 7.5 ve ilk kurulum notu; backlog `AcknowledgedNonceClosesRetryTool` 🟡 |
| a | §S.7'de `SearchSinceMs` cümlesi bayattı | Düzeltildi |
| b | 08 §3.7.6 ikinci imza kolunu ve `REVERTED_HASH_NOT_FINAL`'ı yazmıyordu | Yazıldı (§3.7.6, §11.5) |
| — | Yük altında bir kez düşen `A_Tron_Row_Whose_Earlier_Attempt_Left…` | Aşağıda "Yük altında düşen test" |

**Önce kırmızı:** `d029883e`; değişmemiş kodda 18 yeni testin 10'u ve TRON servisinin 1 testi düştü. Baştan yeşil kalan 8'i, hatanın olmadığı hâllerdir (cüzdan değişmemiş; cevap kaybolmuş ama süreç ölmemiş; depozitten iade; toplama).

### Düzeltme (bulgu 1)

- **Kök neden:** `DispatchStamp` damgayı ve göndereni para gitmeden önce tek güncellemede yazar; damga yazan iki yol da (`ClaimAsync`, `TryStampAsync`) onu kullanır.
- **Damga geri alınınca gönderen kalır:** "imzalanmadı" cevabını veren hesaptır; sonraki damga kendininkini yazar. Damga yokken kanıt o alana dayanmaz.
- **İkinci deneme** (yalnız Ethereum) ilk denemenin göndereni değiştirmez.
- **Cüzdan adresi tanımsızken** satır eski adresi taşımaz, boş kalır; boş satırı araç ve SQL ayrıca denetler.
- **Satır yeniden açılınca** gönderen boşalır (toplamada depozittir, kalır). Eski değer denetim kaydında.
- **Backend ile servis ayrı cüzdan tanıyorsa:** backend göndereni istekte söyler (`expectedFromAddress`); servis başka cüzdanla imzalamaz (`HOT_WALLET_MISMATCH`, satır bekler). Yoksa damgayla yazılan gönderen yine yanlış olurdu.
- **Araç** satıcı ödemesinde ağın bilinen bütün sıcak cüzdanlarını arar. **SQL** göndereni boş satırda panelin bugünkü adresini de ister (`@panelHotWallet`).

**Göndereni erken yazmak neyi değiştirdi:**

| Yer | Sonuç |
|---|---|
| Mutabakat çıkış sayımı | Değişmedi: yalnız `CONFIRMED` satırları sayar (`PayoutHotWalletReconciliationTests`, belirsiz satır testi eklendi) |
| İade kesintisi toplama sorguları | Değişmedi: yalnız `CONFIRMED` iadeler |
| Çoklu hesap tespiti | Değişmedi: yalnız gelen ödeme (`BUYER_PAYMENT`) |
| Kapatma aracı | İyileşti: kesilen satırın hash'ini bugünkü değil, satırın gerçek cüzdanına göre doğrular |
| P2P'nin olağan sonucu (O1) | Aynı; P2P testleri değişmeden geçiyor |

### Alan tablosu: "gitmedi" kanıtında kullanılan her alan

| Alan | Servise giden = satırda kayıtlı mı (süreç ölse de) | Bayatlayabilir mi | Bayatsa ne oluyordu → şimdi |
|---|---|---|---|
| Gönderen | **Eskiden hayır**, cevapla yazılıyordu. Şimdi evet, damgayla | Cüzdan değişir, satır yeniden açılır, eski kod damgalamış | Araç ve SQL kabul ediyordu → damgayla yazılır, açılırken boşalır, servis başka cüzdanla imzalamaz, araç bütün cüzdanları arar. **Kalan:** T179'dan önce damgalanmış satır; §S.1 kuralı (operatör) |
| Gönderen, boş | — | Yeni cüzdanın kayıtlarda izi yoksa | SQL kayıttaki tek cüzdanı kabul ediyordu → `@panelHotWallet`, `51045`. Araç bugünkü ayarı zaten sayıyordu |
| Alıcı (`ToAddress`) | Evet; istek satırdan okur | Hayır. Alıcının ya da satıcının profil adresini değiştirmesi satıra dokunmaz (`A_Changed_Profile_Address…`). Toplama satırı eski sıcak cüzdanı gösterebilir: servis `DESTINATION_NOT_ALLOWED` der, para gitmez | Değişmedi |
| Token | Evet; `Token`, yanlış token iadesinde `ActualTokenAddress` | Hayır; sonradan yazan kod yok | Değişmedi |
| Token kontratı | **Hayır**, satırda yok, servisin ayarındadır. CHECK satıra yazılmasına izin vermez | Ayar değişince | TRON araması yeni kontratta arıyor, bulamıyordu → arama kontratsız; tanınmayan kontrat eşleşme sayılır. Ethereum'da günlük satır kimliğine bakar |
| Tutar | Evet | Hayır; sonradan yazan kod yok | Değişmedi |
| Ağ | Evet | Hayır | Değişmedi |
| Damga | Evet, paradan önce | Yedekten dönünce kaybolabilir | §N.8 satırı `POST_RESTORE_DUPLICATE` yapar; arama işlemin oluşma anından bir saat önce başlar (tur 1) |
| Oluşma anı | Evet | Yedekten sonra yeniden yazılan satırda yenidir | Aynı |
| Hash | Yalnız cevapla; öncesinde bilinmez | Son denemenindir; öncekini göstermez | TRON'da arama, Ethereum'da günlük her satırda okunur (tur 1) |

**Sonuç:** bayatlayıp kabul edilen iki alan vardı (gönderen, kontrat), ikisi kapandı. Biri yordam kuralına kalıyor: T179'dan önce damgalanmış satır.

### Bozmalar (tur 2)

25 bozmanın 25'i kırmızı; her birinden sonra dosya SHA-256 ile birebir geri alındı.

| Yer | Çıkarılan | Kıran test |
|---|---|---|
| Damga | Gönderen damgayla yazılmaz | `A_Reopened_Payout_That_Left_Is_Never_Paid_Again`, `…Never_Refunded_As_Well`, `…Names_The_Old_Wallet` (8) |
| Damga | `ClaimAsync` göndereni vermez | Aynı testler (5) |
| Damga | `ClaimOtherRefundAsync` göndereni vermez | `The_Stamp_Itself_Writes_The_Sender_Of_Every_Refund` |
| Gönderim işi | Cüzdan tanımsızken eski gönderen kalır | `Without_A_Configured_Wallet…` |
| Gönderim işi | İkinci deneme göndereni değiştirir; bugünkü cüzdanı bekler (2) | `A_Later_Attempt_Does_Not_Rename…` |
| Gönderim işi | Servise gönderen söylenmez | `A_Service_With_Another_Hot_Wallet_Signs_Nothing` |
| Gönderim işi | Boş gönderen başarıda dolmaz | `A_Row_Stamped_Before_Gets_Its_Sender…` |
| İstek gövdesi (2) | Ödemede; sıcak cüzdan iadesinde alan yok | `AHotWalletSend_NamesItsSender…` |
| Araç | Açılırken gönderen kalır; toplamada da silinir (2) | `Opening_A_Row_Again…`, `A_Reopened_Fee_Collection…` |
| Araç | Yalnız satırın cüzdanı aranır; bugünkü ayar bilinen cüzdan sayılmaz (2) | `A_Payout_That_Left_Another_Hot_Wallet…` |
| Araç | Aramaların en erken sonu yerine sonuncusu | `Every_Wallet_Must_Be_Read_Late_Enough` |
| SQL | Panel cüzdanı karşılaştırılmaz | `A_Row_Without_A_Sender_Is_Refused_When_Only_The_Setting…` |
| TRON servisi (6) | Cüzdan denetimi; alanın aktarılması; kontratsız istek; tanınmayan kontrat; öteki token; başkasının kaydı | `TransferService`, `transferHandlers`, `TransferSearcher` testleri |
| Ethereum servisi (3) | Cüzdan denetimi; "bekle"den önce beklenen hesabın nonce'u; alanın aktarılması | `Replacement`, `replacement` testleri |

İlk koşuda iki bozma yeşildi. Biri iade kolundaydı: depozit iadesinin göndereni günlük sınır sayılırken de kaydediliyor ve eksiği örtüyordu; damganın kendisini sınayan test eklendi. Öteki ikinci denemede servise söylenen cüzdandı; teste denetim eklendi.

### Yük altında düşen test

`A_Tron_Row_Whose_Earlier_Attempt_Left…` doğrulayıcının koşusunda bir kez düştü. Yığın izi duruyor: aday listesi okunurken (`ListCandidatesAsync` → `ActiveDisputeReader`), veritabanı sürücüsünden, içinde ikinci bir hata taşıyan bir istisna; beklenti (assert) hatası değil. Hata metninin kendisi kaydedilmemiş. SQL Server zaman aşımının biçimi budur, ama metni görmeden kesin diyemiyorum. Testte saat ya da sıra bağımlılığı bulmadım; bu turda üç ajan aynı LocalDB'yi kullanırken 8/8 yeşil, yeniden üretilemedi. Kod değişmedi.

### Testler (tur 2)

| Küme | Sonuç |
|---|---|
| Birim testler (CI süzgeci, Release, birleşik ağaç) | 3.639 / 3.639 |
| Sözleşme (Shared, Transactions, API) | 5 · 134 · 24, hepsi yeşil |
| API: yordam (SQL) ve yeniden gönderme aracı, yarışları (birleşik ağaç) | 156 / 156 |
| API: ödeme/iade dışlaması, yaptırım, kapatma aracı, onay, mutabakat, iade sınırı | 458 / 458 |
| API: geçiş provaları, dondurma, ödeme sonuçları, şema | 279 / 279 |
| Transactions: gönderim, iade kesintisi, toplama | 591 / 591 |
| TRON servisi · Ethereum servisi (vitest, `tsc`, eslint, prettier) | 923 · 1.073, temiz |
| `dotnet format` | temiz |

Entegrasyonun tamamı yerelde yeniden koşulmadı, CI'a kaldı. Main #443–#445 yalnız SQL Server konteynerini ve belgeleri değiştirdi; çakışma üç belgedeydi, iki tarafın satırları duruyor. Yeni geçiş yok.

**Değişen kendi testleri (T179'un, P2P değil):** `A_Reverted_Payout_Is_Opened…` açılan satırda göndereni artık boş bekler; `A_Request_Is_Used_Once…` satırı eski hâline döndürürken göndereni de geri yazar.

### Emin olmadıklarım (tur 2)

- **Kontratsız TRON araması** bu tur yazılırken gerçek uçta denenmemişti; tur 3'te denendi (aşağıda). Sahte bir token kaydı aracı gereksiz yere reddettirebilir (güvenli yön).
- **T179'dan önce damgalanmış satır** (deneme yayını) yalnız §S.1 kuralıyla korunur; ağın sıcak cüzdanı hiç değişmediyse etkisi yok.
- **Kayıtlarda ve ayarda hiç izi olmayan** eski bir sıcak cüzdanı araç bilemez. Kayıtlı ödeme ya da toplama olmadan para çıkaran cüzdan beklenmez.
- **Kurulum:** iki servis ve backend birlikte kurulmalı. Eski servis `expectedFromAddress`'i yok sayar; davranış eskisi gibi olur, para yanlış yere gitmez ama uyuşmazlık denetimi çalışmaz.

## Doğrulama tur 3: FAIL (2026-12-30), tek engel ölçümle kapandı

Bağımsız doğrulama `89a93af9` üstünde tam kapsamla yapıldı. Tur 2'nin bütün bulguları kapanmış; çift ödeme ya da hem ödeme hem iade doğuran sıra bulunmadı; 43 bozmanın 43'ü kırmızı; yordam gerçek `sqlcmd` ile 16 hâlde beklendiği gibi çalıştı. FAIL'in tek nedeni, tur 2 düzeltmesinin TRON aramasının isteğini değiştirmesi ve yeni biçimin gerçek uçta denenmemiş olmasıydı. Doğrulayıcı kapanış için kod değişikliği ve yeni tam tur istemedi.

| Bulgu | Seviye | Sonuç |
|---|---|---|
| 1. Kontratsız arama gerçek uçta denenmedi | S3 | **Kapandı.** Yönetici aynı kodun aramasıyla koştu (yalnız okur; aşağıda) |
| 2. TRON'da cüzdan uyuşmazlığının alarmı yok | S4 | Backlog `TronWalletMismatchHasNoAlarm`; runbook'ta elle bakma notu |
| 3. `bash.exe.stackdump` depoda | S4 | Silindi |
| 4. Yordamın doldurma tablosu kopuk | S4 | Düzeltildi |
| 5. Uyuşmazlık notu Ethereum'da fazla temkinli | S4 | Düzeltildi |
| 6. `FAILED` toplama, cüzdan değişince açılamaz | S4 | Adres değiştirme yordamına yazıldı |
| 7. Main ile çakışma | S4 | Birleştirildi; T223 de §R açtığı için bu görevin yordamı **§S** oldu |

**Gerçek uç, kontratsız istek (2026-12-29 23:21 ve 2026-12-30, TRON ana ağı, herkese açık adresler):**

| Soru | Cevap |
|---|---|
| Üç gerçek gönderim, kendi tutarıyla | Üçü de bulundu, doğru hash |
| Tutar bir birim fazla; öteki token | Eşleşme yok |
| 10 gönderen hesap: süzgeçsiz liste, süzgeçli listenin tamamını içeriyor mu | Evet, eksik 0; en çok 279 kayıt, iki sayfa |
| Birden çok token gönderen 4 hesap (10, 2, 2 ve 2 token) | Eksik 0; okunamayan kayıt yok; aranan gönderim dördünde de bulundu |
| Bu hesapların ikisinde tek okuma ve dört parça | Fark 0 |

### Testler (main ile birleşik ağaç, `2213fa5c`)

| Küme | Sonuç |
|---|---|
| API: yeniden gönderme, yordam, yeniden açılan ödeme | 160 / 160 |
| API birim | 714 / 714 |
| TRON servisi · Ethereum servisi · dil dosyaları | 923 · 1.073 · 137 |

## Commit'ler ve PR

`bd091932` kod, testler, betikler · ardından belgeler ve rapor · tur 1 düzeltmesi: `ec8f4c97` kırmızı testler, `455545ef` düzeltme, `8ddebe1e` main · tur 2 düzeltmesi: `d029883e` kırmızı testler, ardından düzeltme · PR #439
