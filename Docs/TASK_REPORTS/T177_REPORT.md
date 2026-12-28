# T177 — Yaptırımlı adrese para gitmez (⚠ GÜVENLİK ⚠ PARA)

**Faz:** F10 | **Durum:** ✓ Tamamlandı (doğrulama tur 1 ve dar tur 2 PASS) | **Tarih:** 2026-12-28

---

## Sorun

Backlog 🔴 `SanctionsScanMissesPinnedAddresses`. Üç ayrı boşluk vardı:

1. Yaptırım listesine adres eklenince geriye dönük tarama yalnız **profildeki** adreslere bakıyordu. Kullanıcı adresini sonradan değiştirdiyse, süren işleme sabitlenmiş eski adres görülmüyordu.
2. Kullanıcının bekleyen yaptırım işareti varsa işleyici hiçbir şey yapmadan dönüyordu; işaretten sonra açılan işlem donmuyordu.
3. Gönderim işi alıcı adresi listede **hiç aramıyordu**. İptal edilmiş işlem dondurulmadığı için onun iadesi yalnız burada durdurulabilir.

## Yeniden üretim

Commit `dfbed62a`: yalnız test, üretim kodu `origin/main` (`3c71cc79`) ile aynı. Gerçek servisler, geçişleri uygulanmış SQL Server (LocalDB), zincir yerine kayıt tutan istemci. Değiştirilmemiş kodda **13/13 geçti**, yani hata var:

| Ne gösterildi | Test |
|---|---|
| Sabitlenmiş ödeme adresi listeye giriyor; satıcı işaretlenmiyor, işlem donmuyor, ödeme o adrese **gidiyor** | 2 ağ |
| Bekleyen işaret varken yeni işlem donmuyor | 1 |
| İptal edilmiş işlemin beş iade türü de listedeki adrese **gidiyor** | 2 ağ × 5 tür (10) |

Düzeltmeden sonra beklentileri ters çevrildi (`SanctionedDestinationTests`).

## Yapılanlar

**Kural tek yerde: `SanctionedDestinations`.** Kapsam `SELLER_PAYOUT` + `DepositRefundDailyLimit.RefundTypes`. Karşılaştırma ağ + saklanan adres biçimi, harfi harfine.

**Gönderimde iki bakış (kriter 3–5):**
- **Aday seçimi:** hedefi listede olan satır seçilmez, partide yer tutmaz.
- **Kilit altında, damgadan hemen önce:** T172t'nin `PayoutRefundExclusivity.ClaimAsync`'i aynı satır kilidi ve aynı veritabanı işlemi içinde listeye bakar. Bugüne kadar kilit almayan öteki dört iade türü için aynı kilidi alan `ClaimOtherRefundAsync` eklendi. Ödeme / iade dışlaması onlara yine uygulanmaz.
- Reddedilen satır `PENDING` kalır, `RetryCount` ve damga değişmez, imza servisine gidilmez. Adres listeden çıkınca sonraki turda kendiliğinden gider. Başka adrese yönlendirme yolu yoktur.

**T172t korunur:** iade yoluna girmiş işlemin ödemesi yine kapatılır (nedenler sırasında yaptırımdan önce gelir), tek denemelik TRON gönderimi değişmedi. T172t'nin testleri değiştirilmeden geçiyor.

**Tarama (kriter 1, 2):**
- `AdminSanctionsService` bitmemiş işlemlerin ödeme ve iade adreslerine ve satıcının ağ seçeneklerine de bakar.
- Adres kaydedildikten sonra istek iptal edilse de tarama biter.
- `SanctionsViolationHandler` bekleyen işaret varken ikinci işaret açmaz ama donmamış aktif işlemleri dondurur.
- Toplu dondurma, işlemlerden biri o anda değişirse ya da kilitlenmeye kurban giderse yeniden dener (en çok 5). Önceden bütünüyle geri alınıyordu (backlog `CascadeHoldLosesRowVersionRace`, kapandı).

**Adres değiştirme yarışı (kriter 8):** `WalletAddressService` adresi kendi veritabanı işleminde kaydeder ve commit'ten önce listeye bir kez daha bakar. O arada listeye giren adres kaydedilmez, var olan 403 `SANCTIONS_MATCH` döner.

**Yönetici ekranı (kriter 6):** AD40'ta `blockReason: DESTINATION_SANCTIONED`; satır onaylı olsa da listede kalır, 200 sınırına sayılmaz. AD41 409 `DESTINATION_SANCTIONED` döner. Ön yüz türü ve dört dilde iki metin (neden, hata).

**Alarm (kriter 7):** gösterge `skinora_backend_outbound_sanctioned_destination{network,type,row}`, Grafana kuralı `outbound-destination-sanctioned` ("Yaptırımlı Hedef Adres", uyarı, para). Satır başına bir alarm; satır gidince ya da adres listeden çıkınca kapanır.

**Veritabanı geçişi yok.** Üretim kodunda ham SQL yok.

## Kabul kriterleri

| # | Kriter | Sonuç | Kanıt (`SanctionedDestinationTests` / `…RaceTests`) |
|---|---|---|---|
| 1 | Sabitlenmiş adresler taranır, sahip işaretlenir, işlemler donar | ✓ | `A_Pinned_Payout_Address…`, `A_Pinned_Refund_Address…`, `An_Open_Listings_Network_Address…`, `The_Scan_Finishes…` |
| 2 | Bekleyen işaret varken de dondurma | ✓ | `With_A_Pending_Flag…` (listeleme, cüzdan, giriş yolu) |
| 3 | Bütün türler iki yerde denetlenir, tür başına test | ✓ | `A_Listed_Address…` ve `An_Address_Listed_During_The_Run…` (2 ağ × tür) |
| 4 | `PENDING` kalır, hak harcanmaz, listeden çıkınca gider | ✓ | `A_Listed_Address_Is_Not_Paid_And_Is_Paid_Once_It_Is_Off_The_List` |
| 5 | 20'den çok bekleyen satır yeni ödemeyi durdurmaz | ✓ | `Held_Rows_Take_No_Batch_Slot` (2 ağ × tür) |
| 6 | AD40 nedeni, AD41 geçersiz kılmaz, yönlendirme yok, ön yüz + 4 dil | ✓ | `The_Approval_List…`, `An_Approved_Held_Row…`, `A_Limit_Release…`, `OutboundApprovalPanel.test.tsx` |
| 7 | Para alarmı, aynı satır için yinelenmez | ✓ | `The_Alarm_Gauge_Follows_Each_Held_Row`, `NotificationAlertingProvisioningTests` (4 saatlik hatırlatma için bkz. "Emin olmadıklarım" 1) |
| 8 | O2: listeleme ile gönderim; listeleme ile adres değiştirme | ✓ | `SanctionedDestinationRaceTests` (15) |
| 9 | O1, O3, O4; backlog satırı | ✓ | Aşağıda; 02 v5.10, 04 v4.35, 05 v3.69, 07 v4.48, DEPLOY_RUNBOOK |

## Bozmalar

Her satırda tek denetim üretim kodundan çıkarıldı, ilgili testler gerçek SQL Server'da koşuldu, dosya geri alındı ve geri alındığı her seferinde `git diff` ile denetlendi. **18 / 18 kırmızı.** Bozmasız kodda aynı testler yeşildir.

| # | Bozma | Kırmızı / koşulan |
|---|---|---|
| 1 | Kilit altındaki bakış listeyi görmez (ödeme, alıcı iadesi) | 7 / 17 |
| 2 | Kilit altındaki bakış listeyi görmez (öteki dört iade türü) | 10 / 17 |
| 3 | Aday seçimi listeye bakmaz | 14 / 14 |
| 4 | Tarama sabitlenmiş adreslere bakmaz | 4 / 4 |
| 5 | Tarama ağ seçeneklerine bakmaz | 1 / 4 |
| 6 | Bekleyen işaret varken dondurma yok | 3 / 3 |
| 7 | O2: `RowVersion` çakışmasında yeniden deneme yok | 2 / 3 |
| 8 | O2: kilitlenmede (1205) yeniden deneme yok | 1 / 3 |
| 9 | O2: adres kaydında commit'ten önceki ikinci bakış yok | 3 / 3 |
| 10 | AD41 listeye bakmaz | 1 / 1 |
| 11 | AD40 onaylı satırı göstermez | 2 / 2 |
| 12 | O2: öteki iade türlerinde işlem satırı kilidi yok | 1 / 1 |
| 13 | TRON adresi büyük/küçük harfe duyarsız karşılaştırılır | 1 / 1 |
| 14 | Ağ ayrımı yok | 1 / 1 |
| 15 | Tarama isteğin iptaliyle kesilir | 1 / 1 |
| 16 | Dondurma nedeni yaptırımdan önce söylenir | 2 / 2 |
| 17 | Alarm bildirimi yok | 2 / 2 |
| 18 | Kapanan satırın alarmı sıfırlanmaz | 1 / 1 |

## Testler

Bozmalardan sonra temiz derlemeyle, son kod hâlinde koşuldu:

| Küme | Sonuç |
|---|---|
| Bütün birim testleri (CI süzgeci, Release) | 3.497 / 3.497 |
| Entegrasyon, LocalDB: Fraud 82, Transactions 869, Auth 41, Disputes 62, API 1.196 | 2.250 / 2.250 |
| — bunların içinde yeni `SanctionedDestination*` | 70 |
| Ön yüz: vitest | 943 geçti, 1 atlandı (eskiden beri) |
| Ön yüz: eslint, `tsc --noEmit`, `i18n:check` (4 dil, 2.848 anahtar) | temiz |

Users modülünün ayrı entegrasyon testi yok; cüzdan ucu API kümesindedir. Docker isteyen testler ve uçtan uca testler CI'a bırakıldı.

## Değişen mevcut testler

| Dosya | Ne | Gerekçe |
|---|---|---|
| `NotificationAlertingProvisioningTests.cs` | Para kuralı listesi 36 → 37, yeni kuralın testi | 02 §24.1 istisna 13; 05 §12.2'nin izin verdiği dosya |
| `PayoutRefundScenario.cs` | Yardımcı `Dispatcher`'a isteğe bağlı `queue` parametresi | Test altyapısı; varsayılan davranış aynı, hiçbir test ya da beklenti değişmedi. 05 §12.2 listesinde değildir; alternatifi yardımcıyı kopyalamaktı |

P2P'nin geri kalan testleri değiştirilmeden geçiyor (O1).

## Emin olmadıklarım ve bilinen sınırlar

1. **"Yinelenmez":** her satır tek alarmdır, ama para alarmlarının ortak 4 saatlik hatırlatması bu alarm için de geçerlidir. Kaldırmak bütün para yolunu değiştirirdi.
2. **Biten işlemin adresi kimseyi işaretlemez.** Kriter "bitmemiş işlemler" diyor. Bitmiş ya da iptal edilmiş işlemin bekleyen iadesini yalnız gönderim denetimi durdurur.
3. **Açık ilanın kullanılmayan ağ seçeneği de satıcıyı işaretletir.** 02 §21.1 "sahibin adresi" dediği için güvenli yön seçildi.
4. **Listeden çıkarmak dondurmayı kaldırmaz** (07 §9.25, eski kural). Aktif işlemin ödemesi, dondurma da kalkınca gider.
5. **Yönetici dondurmayı kaldırıp işareti açık bırakırsa**, kullanıcının listedeki adresle sonraki girişi ya da adres kaydı işlemi yeniden dondurur. Kriter 2'nin sonucudur.
6. **Aynı anda oluşturulan / kabul edilen işlem** taramadan kaçabilir; para yine gitmez (backlog ⚪ `SanctionsListingRacesNewTransaction`). Liste kaydı ile tarama arasında süreç çökerse de aynıdır; ikisinde de aynı AD23 isteği yinelenince tarama tamamlanır.
7. **Gönderim kilitlenmeye kurban giderse** o tur hatayla biter, satır bir dakika sonra gider; T172t'den beri böyle (backlog ⚪ `ClaimDeadlockEndsDispatchRun`).
8. **İade günlük tavanı:** adres tam gönderim turu sırasında listeye girerse, gitmeyen iade o günün tavanından yer tutabilir. Yön güvenlidir (daha az para çıkar).
9. **Ethereum'da önceden denenmiş satır** listeye giriş anından önce zincire gitmiş olabilir; satır `PENDING` bekler ve damgası doludur. Runbook §M.5 "önce gezgine bakın" der.
10. **Öteki dört iade türü artık işlem satırını kilitler** ve `RowVersion`'ı ilerletir; o anda işlemi değiştiren istek var olan 409'u alabilir (doğrulama S4-4; kilidin bilinçli sonucu, pencere milisaniyelik).
11. **İşaret açıkken yapılan yeni dondurma yöneticiye bildirilmez**, yalnız denetim kaydı yazılır (S4-6; backlog ⚪ `HoldUnderOpenFlagNotNotified`).
12. **Backend yeniden başlayınca** alarm göstergesi ilk gönderim turuna kadar yok olur; Grafana aynı satır için "çözüldü" ve yeni alarm gönderebilir (S4-7; tahmin, ölçülmedi).
13. **`WalletAddressService`'teki `ChangeTracker.Clear()` testle korunmuyor** (S4-9): kaldırılınca test kırılmaz; savunma amaçlı bırakıldı.
14. **Yinelenen AD23 isteği**, incelemesi kapanmış ya da dondurması elle kaldırılmış ama adresi hâlâ taşıyan kullanıcıyı yeniden işaretler / dondurur. Girişteki kuralla aynıdır.
15. **Aynı adres için iki AD23 taraması aynı anda çalışırsa** bir kullanıcıda iki işaret doğabilir, aktif işlemi olsun olmasın (doğrulama tur 2'de ölçüldü; backlog ⚪ `ConcurrentListingDuplicatesFlag`). Para ve dondurma etkilenmez.

## Doğrulama tur 1 ve kapanış

**Sonuç: PASS** (`30777639`; 1 × S3 ⚠ GÜVENLİK, 1 × S1, 9 × S4). Yaptırımlı adrese imza isteği gidebilen bir yol bulunmadı. Bulgular birleştirmeden önce kapatıldı; önce `origin/main` (T185) birleştirildi, çakışmalar yalnız belgelerdeydi.

| Bulgu | Ne yapıldı |
|---|---|
| S3-1 tarama bir kullanıcının hatasında kesiliyor, yeniden çalışmıyor | Her kullanıcı ayrı işlenir; hata loglanır, yarım kalan kayıtlar temizlenir, ötekiler sürer. Sonunda istek 500 döner, log kaç kullanıcının işlenemediğini yazar (adres yazılmaz). Adres zaten listedeyken (iki dönüş yerinde de) tarama yeniden çalışır; tamamlanırsa 409, tamamlanmazsa 500 |
| S1-1 04 S22 eski | Yaptırımlı alıcı nedeni, onaylı satırın listede kalması ve tavan tablosundaki kapalı düğme yazıldı |
| S4-1, S4-2 eksik testler | İki test eklendi; M07 ve M21 artık kırmızı |
| S4-3 yanıltıcı yorum | `ClaimOtherRefundAsync` yorumu düzeltildi: günlük tavan damgası kalır. Davranış aynı |
| S4-5 tavana takılı ve yaptırımlı iade | AD42 409 `DESTINATION_SANCTIONED` döner ve hiçbir şey yazmaz; AD40 `limitHeldRows[].blockReason`; S22'de düğme kapalı, nedeni var olan metinle görünür. `deposit-refund-daily-limit-held` alarmı satır beklediği sürece yine çalar |
| S4-8 runbook | 37 para alarmı; alarm metni §M.5'e gönderir |
| S4-4, S4-6, S4-7, S4-9 | Yukarıda bilinen sınırlar 10–13; S4-6 backlog'da |

Yol üstünde düzeltilen belge hatası: §M.5 olmayan bir "Yaptırım listesi" ekranına gönderiyordu; artık §O.1'deki API yordamına gönderir.

**Yeni testler:** `SanctionsScanRepeatTests` (4), `SanctionedDestinationTests`'e 3, ön yüzde 1. `AdminOutboundApprovalsEndpointTests` eşleme tablolarına iki satır eklendi (var olan koruma testi yeni AD42 hatasını istiyor; eski satırlar aynı). Bu görevin kendi testi `A_Limit_Release_Does_Not_Get_A_Refund_Past_The_List`'te sıra değişti (önce serbest bırakma, sonra listeleme), çünkü AD42 artık listedeki alıcıyı reddediyor; beklenti aynı.

**Kapanış bozmaları: 12 / 12 kırmızı** (her biri ayrı derlemede; sonunda dosyaların geri alındığı diff ile denetlendi):

| Bozma | Kırmızı / koşulan |
|---|---|
| Tarama ilk hatada durur | 2 / 4 |
| Hatadan sonra `ChangeTracker` temizlenmez | 1 / 4 |
| Tamamlanmayan tarama başarı döner | 2 / 4 |
| Adres listedeyken tarama çalışmaz | 3 / 4 |
| Eklemeyi kaybeden istek taramaz | 1 / 4 |
| Eklemeyi kaybeden istek temizlemeden tarar | 1 / 4 |
| Listedeki yazım yerine girilen yazım taranır | 1 / 4 |
| AD42 listeye bakmaz | 1 / 58 |
| AD40 tavan satırında neden yok | 1 / 58 |
| M07 alıcı iadesinde neden sırası ters | 1 / 58 |
| M21 sabitlenmiş adres harf duyarsız | 1 / 58 |
| S22'de düğme açık kalır | 1 / 16 (vitest) |

**Kapanış koşuları:** birim 3.497 / 3.497 (Release, CI süzgeci); entegrasyon (LocalDB) Fraud 82 / 82, Transactions 869 / 869, API 1.202 / 1.203; tek kırmızı, yeni AD42 hatasının eşleme tablosunda satırı olmamasıydı. İki satır eklendi (yalnız test dosyası değişti), o sınıf ve ilgili testler yeniden koşuldu: 309 / 309. Tam küme bu eklemeden sonra bir daha koşulmadı; vitest 944 geçti, 1 atlandı; eslint, `tsc`, `i18n:check` temiz.

## Doğrulama tur 2 (dar)

**Sonuç: PASS** (`5920c9e3`; 6 × S4). Tur 1'in bulguları kapandı; para kuralı dosyalarında yorum dışında fark yok. Sunucuda 14 bozmanın 12'si, ön yüzde 2'nin 2'si kırmızı.

| Not | Ne yapıldı |
|---|---|
| S4-1 aynı anda iki ekleme çift işaret açabiliyor | Bilinen sınır 15 düzeltildi; backlog ⚪ `ConcurrentListingDuplicatesFlag` |
| S4-2 yinelenen ekleme elle kaldırılmış dondurmayı geri getiriyor | Runbook §O.1'e yazıldı |
| S4-3 500 cevabı ne yapılacağını söylemiyor | Backlog ⚪ `SanctionsScanErrorNotExplained`; yol §O.1'de yazılı |
| S4-4 iki davranışın testi yok (AD42 ret sırası, profil adresinde harf duyarlılığı) | Backlog ⚪ `SanctionsOrderAndCaseUntested`; kod doğru |
| S4-5 04 S22'de eksik virgül | Düzeltildi |
| S4-6 `SettlementClearance` ön yüz testi yük altında bir kez kırıldı | Görevle ilgisiz; tek başına ve CI'da yeşil |

Bu kapanışta yalnız belgeler değişti.

## Dış uçlar ve başlangıç durumu

- **Gerçek uç:** yok. Zincire, Steam'e, deneme yayınına bağlanılmadı.
- **Dış varsayım:** yok (yeni servis, paket ya da ücretli özellik yok).
- **Başlangıç:** çalışma ağacı temizdi; main'in son bitmiş CI koşuları yeşildi (52193015584, 52189704447).
- **Kurulum:** geçiş yok; yeni Grafana kuralı için olağan yayın yeterli.

## Commit'ler ve PR

`dfbed62a` yeniden üretim · `5bcc8357` kod ve testler · `f16dd047` alarm ve ön yüz · `11ca70f0` belgeler · `e6878adf` main (T185) birleştirmesi · `f02375cf` kapanış kodu ve testleri · `7a32af5c` kapanış belgeleri · PR #432
