# T228 — Envanter okuma ve T227 doğrulama notları (⚠ PARA)

**Durum:** yapım bitti, bağımsız doğrulama bekliyor · **Tarih:** 2027-01-01 · **Dal:** `task/T228-envanter-okuma` · **Taban:** `feature/p2p-canli` (`58b7d1e5`) · **Backlog:** `InventoryDescriptionOnlyOnEarlierPage`, `LaterPageZeroTotalEmptiesInventory`

## Özet

1. Envanter okuyucusu kendisiyle çelişen iki cevabı artık "okunamadı" sayar.
2. Steam'in eksik listesi (269 bildirip 267 gönderme) için **yalnız çözümleme** yapıldı; kod yazılmadı. Sonuç: satışı yalnız okuma kuralını gevşeterek açmak bugünden kötüdür.
3. T227 doğrulamasının notları kapandı.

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
- Okuyucunun gevşek kalan dört hâli kapsam dışı bırakıldı (backlog `EmptyLookingInventoryAnswers` ⚪).

**Backlog:** iki satır kapandı; dört yeni satır: `ShortInventoryListBlocksPrivateSale` 🟡, `PartnerInventoryHasNoTotal` 🟡, `UnreadableSellerHoldsPaymentSilently` 🟡, `EmptyLookingInventoryAnswers` ⚪ (113 aktif / 209 çözülmüş).

**Dış varsayım:** yeni yok. **Gerçek uç:** yok; isteği kuran kod değişmedi, yalnız cevabın yorumu değişti.

## Belgeler

05 §4.6, §6.1, §6.2, karar tablosu · 08 §1, §2.3 · DEPLOY_RUNBOOK §P.4 · Steam envanter ölçüm belgesi · T224 raporu (sözleşme testi sayısı) · doküman geçmişi, backlog, durum tablosu, proje hafızası.
