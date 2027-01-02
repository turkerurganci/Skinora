# T228 — Envanter okuma ve T227 doğrulama notları (⚠ PARA)

**Durum:** ✓ Tamamlandı (#482; bağımsız doğrulama tur 1 ✓ PASS) · **Tarih:** 2027-01-01 · **Dal:** `task/T228-envanter-okuma` · **Taban:** `feature/p2p-canli` (`58b7d1e5`) · **Backlog:** `InventoryDescriptionOnlyOnEarlierPage`, `LaterPageZeroTotalEmptiesInventory`

## Özet

1. Envanter okuyucusu kendisiyle çelişen iki cevabı artık "okunamadı" sayar.
2. Steam'in eksik listesi (269 bildirip 267 gönderme) için **yalnız çözümleme** yapıldı; kod yazılmadı. Sonuç: satışı yalnız okuma kuralını gevşeterek açmak bugünden kötüdür.
3. T227 doğrulamasının notları kapandı.
4. **Ek bölüm (sonda):** uzun süre okunamayan satıcı için yönetici uyarılır; okuyucunun kalan dört gevşek hâli kapandı; eksik listeli satıcı nedeni okur.

## 1. Okuyucu düzeltmeleri

| Cevap | Önce | Şimdi |
|---|---|---|
| "Toplam 0", ama cevap eşya taşıyor, devam sayfası bildiriyor ya da ilk sayfa değil | Envanter boş ve tam | Okunamadı |
| Eşyanın açıklaması yalnız başka sayfada | Adsız ve "takas edilemez" | Açıklamasıyla birleşir; önce eşyanın kendi sayfası |
| Eşyanın açıklaması hiçbir sayfada yok | Adsız ve "takas edilemez" | Okunamadı |

Yeni testler değişmemiş kodda kırmızıydı (12 düştü). İki cevap da gerçek Steam'de görülmedi; betikli cevaplarla sınandı.

**Eski kodla karşılaştırma:** 200.000 rastgele cevap, servis ve önbellek dahil, iki sürümden geçti.

| Cevap türü | Sayı | Sonuç |
|---|---|---|
| Olağan | 117.705 | Fark yok |
| Çelişkili: okundu → okunamadı | 53.837 | Beklenen |
| Çelişkili: açıklama başka sayfadan geldi | 2.104 | Beklenen |
| Çelişkili: iki sürümde de okunamadı, yalnız mesaj farklı | 6.731 | Beklenen |
| Beklenmeyen fark | 0 | |

Kalan cevaplar çelişkili sınıftadır ve iki sürümde aynıdır. Karşılaştırma betiği depoda değildir.

"Okunamadı" backend'de hiçbir zaman "teslim edildi" ya da "teslim edilmedi" olmaz (08 §2.3); backend'in teslim kuralı değişmedi.

## 2. Steam'in eksik listesi (çözümleme, kod yok)

**Ölçüm (T187, pazar yeri kolu):** aynı envanter 269 eşya bildirip 267 gönderdi, iki dakika sonra yine öyle. Hesaplı ve girişsiz okumada sonuç aynıydı. İkisi de herkese açık envanter ucudur; **teklif listesi bu hesapta ölçülmedi.**

### Kim okuyor, eksik listede ne olur

Taslak kural: görülen eşya vardır; görülmeyen eşya "okunamadı"dır, "yok" ya da "değişmedi" değildir.

| Okuyan yer | Liste | Bugün | Taslak kuralla |
|---|---|---|---|
| Satış açma: eşya seçimi ve açılış | Satıcı, herkese açık | Açılamaz, "Steam'e ulaşılamıyor" | Görülen eşya satılabilir; görülmeyen için "okunamadı" (eşya yok denmez) |
| Kabul | Envanter okumaz | Değişmez | Değişmez |
| Satıcı onayı: eşya hâlâ duruyor mu | Satıcı, herkese açık | Onaylanamaz | Görülüyorsa onaylanır |
| Teslim öncesi taban: eşyanın izi alıcıda var mı | Alıcı, teklif listesi | Liste tam sayılır; toplam gelmediği için eksiklik **anlaşılmaz** | Aynı. Zaten alıcıda olan ama görülmeyen iz sonra "yeni geldi" sanılabilir |
| Teslim öncesi taban: sınıf sayımı | Alıcı, herkese açık | Taban yazılmaz, sayım yolu kapanır | Eksik liste taban **olamaz**: sonradan görülen eşya "yeni geldi" sanılırdı |
| Teslim yoklaması | Satıcı, herkese açık | Okunamadı; o turun kalanı da durur | Görülüyorsa "daha gitmedi"; görülmüyorsa okunamadı |
| Teslim denetimi (yoklama, süre dolumu, itiraz) | Satıcı açık + alıcı teklif listesi | Karar yok | Eşya görülmüyorsa karar yok |
| Süre dolumu | Yukarıdakinin sonucu | Süresiz bekler, iptal yok, **uyarı da yok** | Görülüyorsa olağan iptal; görülmüyorsa aynı |
| Koruma bitişi ve mutabakat | Alıcı teklif listesi; satıcı teklif listesi ya da açık | Satıcı okunamazsa yöneticiye | Aynı. Alıcıda görülmeyen eşya yöneticiye düşer; iade için eşyanın satıcıda **görülmesi** gerekir |
| Yanlış eşya itirazı | Alıcı, herkese açık | Kendiliğinden karar yok | Aynı |

### Satış sonuna kadar doğrulanabilir mi

**Satıcı eksik listeliyse: hayır.** Platformun teslim kanıtı her yolda "eşya satıcıdan gitti" bilgisini ister; alıcıda iz görülse de bu koşul kalkmaz. Eksik liste bir eşyanın gittiğini gösteremez. Satış yalnız alıcının kendi onayıyla tamamlanır. Alıcı susarsa satıcı eşyayı vermiş olur, para süresiz bekler, yöneticiye uyarı da gitmez. Bugün bu satıcı satış açamıyor, yani kimse zarar görmüyor. **Yalnız okuma kuralını gevşetmek bugünden kötüdür.**

**Alıcı eksik listeliyse: çoğunlukla evet, ama bir açık var.** Yeni işlemlerde alıcı tarafı izle, teklif listesinden doğrulanır; herkese açık listenin eksikliği bunu bozmaz. Teklif listesi toplam bildirmediği için oradaki eksiklik ise görünmez. Teslim edilen eşya eksik kalanlar arasındaysa işlem "yanlış yere gitti" belirtisi verir ve yöneticiye düşer. Para kendiliğinden yanlış yere gitmez, ama yönetici dürüst satıcıya karşı yanıltılabilir. Bu, bugünkü kodda da vardır ve ölçülmedi.

### Seçenekler (proje sahibi kararı)

| Seçenek | Ne olur | Görüş |
|---|---|---|
| A. Bugünkü gibi kapalı kalsın, satıcıya nedeni söylensin | Satıcı satamaz, para riski yok. Bugünkü "Steam'e ulaşılamıyor" iletisi yanlış umut verir | **Öneri, şimdilik** |
| B. Satış, yeni bir teslim kanıtı kuralıyla birlikte açılsın | Eşya satıcının eksik listesinde görünmüyor **ve** izi alıcıda yeni ve tek olarak görülüyorsa teslim sayılır. Koruma bitişindeki iki gözlem ve ödeme onayı aynen kalır. Süre dolunca satıcı okunamıyorsa yöneticiye uyarı | Sıklık ölçülüp böyle satıcının çok olduğu görülürse |
| C. Satıcıyı teklif listesinden okumak | O liste toplam bildirmez; eksikliği gizler, çözmez | Önerilmez |

B'nin dayandığı nokta: eşya aynı anda iki hesapta olamaz, yani izin alıcıda yeni görülmesi satıcıdan çıktığını da gösterir. Bu bir kanıt kuralı değişikliğidir ve ayrı tasarım ister.

## 3. T227 doğrulama notları

| Not | Yapılan |
|---|---|
| Hesap kilidi bütün hesapları tutuyordu | Kimlikler sorguya sabit yazılır (`EF.Constant`); yalnız ilgili satırlar kilitlenir. İlgisiz hesap beklemez; satıcı iptali ile alıcı kabulü kilitlenmez |
| Giriş sürerken rolü alınan yönetici engelli ülkeden giriyordu | Üretilen belirteç yönetici rolü taşımıyorsa ülke reddi verilir; oturum ve kayıt yazılmaz |
| Yeniden denemede alıcı değişirse olay eski alıcıyı taşıyordu | Önceki denemenin olayı bırakılır, yerine güncel olan yazılır |
| 05 §4.6 ve §6.2 cümleleri | Düzeltildi: iptal baştan koşmaz; yeni yetkinin geçerli olduğu an iki hâle ayrıldı |
| Ülke engeli günlük metni | Yalnız ülkenin listede olduğunu söyler, sonucu değil |

### Askıdaki yönetici ve bildirimler

| Durum | Bugüne kadar | Şimdi |
|---|---|---|
| Askıdaki ya da kapanmış yönetici | Bildirim almaya devam ediyor, ödeme sorunu ona atanabiliyordu | Almaz, atanmaz |
| Etkin yönetici yok, yönetici bildirimi | Yalnız günlükte uyarı; olay işlenmiş sayılıyor, bildirim kayboluyor | Ek olarak `admin.no-active-recipient` para alarmı operatöre gider |
| Etkin yönetici yok, satıcı ödeme sorununu yükseltiyor | Satıcı hata alır, sorun kaydedilmez | Aynı; ek olarak alarm |

Bildirim sonradan kendiliğinden gönderilmez. Olayı kuyruğa geri atmak seçilmedi: kuyruk tüketicileri sırayla koşar, tarafların kendi bildirimleri de beklerdi.

## Kolların birleşmesi

- **`HttpInventoryFetcher` (#463):** çakışma beklenir. Pazar yerinde döngü `readPages` içindedir; buradaki gövde oraya taşınır: eşyalar ve açıklamalar sayfalar boyunca toplanır, sonda `mergeItems` birleştirir. `endedBySteam: true` yalnız eşya listesi olan ve `more_items` bildirmeyen sayfada kalır.
- **Pazar yerinin "eksik olabilir" kuralı** değişmez: çelişkili "toplam 0" ve açıklamasız eşya orada da okunamadı olur. Böylece satıcının ilanları yanlış "toplam 0" yüzünden kapanmaz.
- **Ad çakışması yok:** yeni adlar `mergeItems`, `SeenAsset`, `CONTRADICTORY_ZERO_MESSAGE`. Taban kuralın adları (`complete`, `MAX_MISSING_PERCENT`) burada kullanılmadı.
- **Backlog:** `LaterPageZeroTotalEmptiesInventory` pazar yeri kolunda açık duruyor; birleşmede buradaki kapalı satır kalır.
- **`AccountRowLock.WhileHeldAsync` ve `TransactionCreationService`:** T227 raporundaki birleşme notu geçerlidir; ek olarak olayın alıcısı karşılaştırması korunur.
- **Yönetici bildirimleri:** pazar yerinin yönetici alıcısı arayan kodu `ActiveAdmins`'i kullanmalıdır.
- Sürüm numaraları paralel görevlerle yarışır; ikinci birleşen kendi numarasını bir artırır.

## Değişen testler

| Test | Neden |
|---|---|
| `SteamAuthenticationPipelineTests`, ülke engelinden muaf yönetici | Taklit belirteç artık yönetici rolü taşır; gerçek üretici de öyle verir. İddia aynı |
| `InventoryService.test.ts` (bir test adı, bir açıklama), `SteamInventoryReadContract.test.ts` başlığı | Yalnız metin |

Silinen ya da zayıflatılan test yok.

## Bozmalar

Her bozma tek başına uygulandı, yazılı testler koştu, geri alındı. Hepsi en az bir testi düşürdü.

| Bozma | Düşen / geçen | Düşen |
|---|---|---|
| Sonraki sayfada "toplam 0" kabul edilir | 2 / 97 | okuyucu testleri |
| Eşya taşıyan "toplam 0" kabul edilir | 2 / 97 | okuyucu testleri |
| Devam sayfası bildiren "toplam 0" kabul edilir | 1 / 98 | okuyucu testleri |
| Açıklama öteki sayfalarda aranmaz | 3 / 96 | okuyucu testleri |
| Öteki sayfanın açıklaması öne geçer | 1 / 98 | okuyucu testleri |
| Açıklamasız eşya kabul edilir | 3 / 96 | okuyucu testleri |
| Hesap kilidi parametre listesiyle | 6 / 1 | `An_Account_Outside…` (4), `A_Seller_Withdraws…` (2) |
| Olay eski alıcıda kalır | 1 / 6 | `An_Invited_Buyer_Who_Closes_Between…` |
| Önceki denemenin olayı bırakılmaz | 1 / 6 | aynı |
| Ülke engelinde belirtecin rolü sorulmaz | 1 / 21 | `ExecuteAsync_ExemptAdminLosesTheRole…` |
| Askıdaki yönetici sayılır | 2 / 7 | `AdminRecipientResolverTests` |
| Kapanmış yönetici sayılır | 2 / 7 | `AdminRecipientResolverTests` |
| Silinmiş rol sayılır | 1 / 8 | `AdminRecipientResolverTests` |
| Yönetici kalmayınca alarm yok | 3 / 6 | `AdminRecipientResolverTests` |
| Ödeme sorunu herhangi bir atamaya gider | 3 / 1 | `PayoutEscalationAdminResolverTests` |
| Ödeme sorununda alarm yok | 1 / 3 | `PayoutEscalationAdminResolverTests` |

## Testler

Yerelde, düzeltmeli kodla:

| Küme | Sonuç | Nerede |
|---|---|---|
| `AccountClosingRaceTests` | 40 / 40 | SQL Server |
| `AdminRecipientResolverTests` | 9 / 9 | SQL Server |
| `PayoutEscalationAdminResolverTests` (yeni) | 4 / 4 | SQL Server |
| Backend birim testleri (CI süzgeci) | 3.633 / 3.633 | 11 proje |
| Steam servisi | 444 / 444; tip, lint, biçim temiz | betikli cevaplar |
| `dotnet format --verify-no-changes` | temiz | |

Düzeltmeden önce: hesap yarışı testlerinin 7'si, ülke engeli testi ve 12 okuyucu testi kırmızıydı. Yönetici alıcısı testleri düzeltmeyle birlikte yazıldı; eski kodda koşulmadı, kanıtları yukarıdaki bozma tablosudur.

Yerelde koşulmayan, CI'a kalan: öteki entegrasyon ve sözleşme sınıfları (`AdminGeoBlockExemptionTests` dahil), ön yüz. Grafana kuralının yalnız açıklama metni değişti, yüklenmesi denenmedi.

## Emin olmadıklarım ve sınırlar

- Eksik listenin ne sıklıkta geldiği ve teklif listesinde de olup olmadığı ölçülmedi.
- İkinci bölüm koddan okunarak çıkarıldı; senaryolar çalıştırılmadı.
- `EF.Constant` her kimlik için ayrı sorgu planı üretir. Etkisi küçük bekleniyor, ölçülmedi.
- Okuyucunun gevşek kalan dört hâli bu bölümde kapsam dışıydı; ek bölümde kapandı.

**Backlog:** iki satır kapandı; dört yeni satır: `ShortInventoryListBlocksPrivateSale` 🟡, `PartnerInventoryHasNoTotal` 🟡, `UnreadableSellerHoldsPaymentSilently` 🟡, `EmptyLookingInventoryAnswers` ⚪ (113 aktif / 209 çözülmüş).

**Dış varsayım:** yeni yok. **Gerçek uç:** yok; isteği kuran kod değişmedi, yalnız cevabın yorumu değişti.

## Belgeler

05 §4.6, §6.1, §6.2, karar tablosu · 08 §1, §2.3 · DEPLOY_RUNBOOK §P.4 · Steam envanter ölçüm belgesi · T224 raporu (sözleşme testi sayısı) · doküman geçmişi, backlog, durum tablosu, proje hafızası.

---

# Ek bölüm — okunamayan satıcı sessiz kalmasın (⚠ PARA)

**Durum:** yapım bitti; ilk bölümle birlikte bağımsız doğrulama bekliyor · **Tarih:** 2027-01-01 · **Karar (yönetici):** yukarıdaki A seçeneği. Eksik listeli satıcıya satış açılmaz, teslim kanıtı kuralı değişmez. İlk bölümün kodu yeniden düzenlenmedi.

## E1. Okunamayan satıcı için uyarı

Ödeme alınmış, teslim süresi dolmuş ve satıcının envanteri okunamadığı için karar verilemiyorsa, sürenin dolmasından 48 saat sonra yönetici **bir kez** uyarılır (`DELIVERY_SELLER_UNREADABLE`). Yol, eşik ve damga var olan alıcı uyarısınındır; yeni ayar, tablo ve geçiş yok.

| Durum | Uyarı |
|---|---|
| Satıcı okunamıyor, eşyanın gittiği daha önce görülmemiş | Satıcı |
| Eşyanın gittiği görülmüş, alıcı okunamıyor | Alıcı (eskisi gibi) |
| Eşyanın gittiği görülmüş, alıcı okunuyor, satıcı okunamıyor | Satıcı |
| Karar verilebiliyor | Yok |

- **Para:** uyarı hiçbir durum değiştirmez; işlem `PAYMENT_RECEIVED`'da kalır. Okuma düzelirse olağan akış sürer (eşya satıcıdaysa iptal, alıcıdaysa teslim). İkisi de testlidir.
- **Ne yapacağını söyler:** bildirimin dört dilde kendi metni var; adımlar DEPLOY_RUNBOOK §I.6 7. maddede. Yeni bildirim tipi **açılmadı**: tip sayı olarak saklanıyor ve pazar yeri kolu aynı sıraya yeni değer ekledi. Yerine var olan yükseltme tipine ikinci metin seçilebiliyor (`TemplateKey`).
- **Yönetici ekranı:** bu uyarı mutabakat ayrıntısı sanılmaz; alıcı uyarısıyla aynı süzgeçtedir.

**Steam kesintisi.** Algılanan kesintide işlem donar ve tura girmez; kesinti bitince süresi dolmuş işlemin süresi yeniden başlar, 48 saat oradan sayılır. Gerçek dondurma servisiyle sınandı. İki sınırı var:

- Kesintiyi hesap denetimleri algılar, envanter okumaları değil. **Yalnız envanter ucu** 48 saatten uzun susarsa donma olmaz ve süresi dolmuş her işlem için birer uyarı gider. Runbook bu görüntüyü anlatır.
- Sık yinelenen kesinti 48 saati her seferinde yeniden başlatır, uyarı gecikir.

**İşlem başına tek uyarı.** Satıcı için uyarı gittiyse, sonra alıcı okunamaz olursa ikinci uyarı gitmez.

### Alıcı ne görüyor (koddan okundu)

- İşlem sayfası "Ödemeniz emanette. Satıcı eşyayı Steam'den gönderecek." der, sayaç "Süre doldu" olur. Neden beklendiği yazmaz.
- Alıcı teslimat itirazı açarsa "**Envanteriniz** okunamadı, herkese açık yapın" iletisini alır. Okunamayan satıcınınkiyken bu yanlış yönlendirir.
- Yolu kapalı değildir: "Teslim Aldım" Steam okumadan çalışır, itiraz yöneticiye yükseltilebilir.

Yeni ekran yapılmadı; backlog satırı açıldı: `BuyerNotToldSellerUnreadable` ⚪.

## E2. Okuyucunun gevşek dört hâli

| Cevap | Önce | Şimdi |
|---|---|---|
| `success` var, toplam ve eşya listesi yok | Boş envanter | Okunamadı |
| Eşya var, toplam hiç gelmiyor | Tam liste | Okunamadı |
| Devam sayfası var deniyor, yeri belirsiz | Okuma biter | Okunamadı |
| Aynı eşya iki kez geliyor | İki kez sayılır, eksikliği örter | Okunamadı |

Gerçek boş envanterin cevabı ve T122'nin gerçek kaydı, repodaki hâlleriyle testten geçer: ikisi de eskisi gibi okunur. Dört hâl bu uçta gerçek Steam'de görülmedi. Toplamı yalnız ilk sayfada bildiren çok sayfalı cevap okunmayı sürdürür.

**Ek gözlem:** T122 kaydında da eksik liste var: tek tam sayfa 220 bildirip 219 eşya gönderdi. Yani T187'deki tek örnek değil; sıklık yine ölçülmedi.

## E3. Satıcıya doğru ileti

Liste eksik geldiyse satıcı "Steam'e ulaşılamıyor" yerine nedeni okur. Yeni kod 503 `INVENTORY_INCOMPLETE`: eşya seçimi, satış açma ve satıcı onayı. Dört dilde metin var, "tekrar dene" düğmesi kalır.

- **Yalnız satıcı:** kod satıcının kendi listesinden gelir. Alıcının eksik listesi eskisi gibi taban yazdırmaz ve satıcıya söylenmez.
- **Kararlar değişmez:** okuma her kanıt yolunda "okunamadı"dır (`Unavailable`); neden ayrı bir işaretle yalnız satıcı ekranına taşınır. Steam servisi aynı 503'ü ve aynı görünürlüğü gönderir; eski backend onu bugünkü gibi okur.

## Testler

Yeni testler önce değişmemiş kodda koştu:

| Madde | Değişmemiş kodda | Düzeltmeyle |
|---|---|---|
| E1 `DeliveryTimeoutRoundTests` | 9 kırmızı / 34 yeşil | 43 / 43; sonra eksik liste hâli eklendi, o da yeşil |
| E2 okuyucu sözleşme testleri | 6 kırmızı / 16 yeşil | yeşil |
| E3 Steam servisi · backend istemcisi · ön yüz | 2 · 1 · 8 kırmızı | yeşil |

E1'in bildirim metni ve yönetici ekranı testleri ile E3'ün satış açma, satıcı onayı ve uç testleri düzeltmeyle birlikte yazıldı; eski kodda koşulmadı. Bunlar için ayrıca bozma yapılmadı.

| Küme (yerel, düzeltmeli kod) | Sonuç |
|---|---|
| Satış açma, satıcı onayı, uyarı testleri (SQL Server) | 127 / 127 |
| İlgili uç testleri (SQL Server) | 30 / 30 |
| Yönetici mutabakat ayrıntısı (SQL Server) | 9 / 9 |
| Bildirim gönderici ve metinleri (SQL Server) | 49 / 49 |
| Backend birim testleri (CI süzgeci) | 3.647 / 3.647 |
| Steam servisi | 453 / 453; tip, lint, biçim temiz |
| Ön yüz: işlem ekranları, izleme, dil katalogları | 336 / 336; tip, lint, biçim ve dil eşliği temiz |
| `dotnet format --verify-no-changes` | temiz |

**T226 dala alındıktan sonra** yeniden koşuldu: backend birim 3.671 / 3.671, uyarı testleri 44 / 44, ilgili uç testleri 22 / 22, Steam servisi 461 / 461, ön yüzün ilgili testleri 519 / 519; biçim denetimi temiz. Kodda çakışma yoktu.

Birim koşusunda 16 bildirim kanalı testi önce düştü: bu sınıflar veritabanı ister, bağlantı satırı verilmemişti. Bağlantıyla aynı proje 274 / 274 geçti. Kalan entegrasyon ve sözleşme sınıfları CI'dadır.

**Silinen test (bir):** `InventoryService.test.ts`, "stays silent when no total was reported (the check disables, not fails)". Kapatılan gevşek davranışın kendisini bekliyordu; yerini E2'nin sözleşme testleri aldı. **Değişen beklenti (bir):** aynı dosyada eksik listenin kodu `STEAM_UNAVAILABLE` yerine `INVENTORY_INCOMPLETE`; okunamadı ve yeniden denenebilir olması aynı.

## Kolların birleşmesi (ek)

- **`HttpInventoryFetcher` (#463):** pazar yerinin `readPages`'i eşyaları ayrı sayar; burada yinelenen eşya okumayı düşürür. Birleşmede ikisi birlikte kalabilir: önce yineleme denetimi.
- **Pazar yerinin eksik liste kuralı** `INVENTORY_INCOMPLETE` kodunu görmez; kendi uçları isterse kullanır.
- **`AdminNotificationTemplate` ve `NotificationRequest`** sona eklenen isteğe bağlı alan aldı.

## Backlog ve belgeler (ek)

`UnreadableSellerHoldsPaymentSilently` ve `EmptyLookingInventoryAnswers` kapandı; `ShortInventoryListBlocksPrivateSale` "satış kapalı, açmak yeni kanıt kuralı ister" diye güncellendi; `PartnerInventoryHasNoTotal` açık; yeni `BuyerNotToldSellerUnreadable` ⚪. Toplam 107 aktif / 222 çözülmüş (T226 ile birlikte).

02 §9.2 · 03 §12.3 · 04 eşya seçimi · 05 teslim kanıtı ve olay tablosu · 06 `DeliveryUnreadableAlertedAt` · 07 §6.1, §7.2, §7.6a · 08 §2.3 · DEPLOY_RUNBOOK §I.6 · para alarmı kuralının açıklama metni.
