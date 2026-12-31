# T192 — İlan ve satıcı incelemeleri

**Faz:** F10 (G6) | **Durum:** ✓ Tamamlandı — doğrulama tur 1 PASS (2026-12-31) | **Tarih:** 2026-12-31

---

## Yapılan İşler

- **Yedi yönetici ucu.** AD53 ilan incelemeleri, AD54 satıcı incelemeleri, AD55 onay, AD56 ret, AD57 satıcı kararı, AD58 ilan arama, AD59 ilan kaldırma. Sıra: giriş → yetki → hesap duruyor mu, askıda mı → istek. Hepsi `no-store`.
- **Kararlar tek sınıfta** (`MarketplaceDecisions`): satıcının hesap kilidi altında tek veritabanı işlemi. Durum, denetim kaydı ve satıcı olayı birlikte yazılır ya da hiçbiri yazılmaz.
- **Geç gelen Steam fiyatı** (`ListingPriceCheck`): fiyat işinin turunun sonunda, denetlenmemiş ilanları okunmuş fiyatla karşılaştırır. Steam'e istek atmaz; #463'ün hız ve sıra kuralları değişmedi.
- **Yüksek hacim kuralı** (`SellerVolumeRule`): iki kanalı sayar; eşik aşılınca inceleme, ilanların gizlenmesi ve olaylar çağıranın işleminde yazılır. Çağıranı "Satın al"dır (T193); bugün üretimde çağıran yoktur.
- `ListingTransitions`: onay notu yazılır; yöneticinin kaldırdığı `RESERVED` ilanın incelemesi geri çekilir; kapanacağı yazılmış ilana inceleme açılmaz; ilan incelemesine `HIGH_VOLUME` yazılamaz.

## Etkilenen Modüller / Dosyalar

| Dosya | Ne |
|---|---|
| `Skinora.Marketplace/Application/Administration/*` (yeni, 5 dosya) | Kararlar, listeler, yüksek hacim kuralı, yönetici hesabının durumu, cevap ve istek tipleri |
| `…/Application/Pricing/ListingPriceCheck.cs` (yeni), `MarketplacePriceCheckJob.cs` | Geç gelen fiyatın denetimi ve turun sonuna bağlanması |
| `…/Application/Listings/ListingTransitions.cs` | Yukarıdaki dört ek |
| `…/Application/Selling/SellerEntry.cs` | Zaman aşımı tanıması modül içinde ortak |
| `AdministrationRegistration.cs`, `PricingRegistration.cs` | Kayıtlar |
| `Skinora.API/Controllers/AdminMarketController.cs` | Yedi uç ve hata kodlarının HTTP karşılığı |

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Beş inceleme nedeni; geç gelen fiyat eşiği aşarsa ilan incelemeye düşer | ✓ | Yayındaki dört neden T190: `What_An_Admin_Must_See_First_Waits_With_Every_Reason`. Geç fiyat: `A_Late_Price_Beyond_A_Threshold_Sends_The_Listing_To_Review` (eşik, bir sent üstü, alt eşik). Yüksek hacim: `The_Seller_Goes_To_Review_And_Is_Hidden`, `Only_A_Listings_Own_Reasons_Open_Its_Review` |
| 2 | Onaylanan fiyat ve altı yeniden incelemeye düşmez; kaldırılan eşyanın yeni ilanı her fiyatta düşer | ✓ | `An_Approved_Price_Is_Not_Asked_Again_At_Or_Below_It`; kaldırılan eşya `What_An_Admin_Must_See_First_Waits_With_Every_Reason` (T190) |
| 3 | Siparişi süren ilanda onay ve ret, 05 §12.3.1'in `RESERVED` satırları | ✓ | `During_An_Order_The_Order_Goes_On`, `A_Second_Removal_During_An_Order_Keeps_The_First_Reason`, `A_Reserved_Listing_Keeps_Its_Order` |
| 4 | Yüksek hacim iki kanalı sayar, ilanlar gizlenir, onaydan sonra muafiyet | ✓ (çağıranı T193) | `Both_Channels_Count_Together`, `The_Window_Is_The_Last_24_Hours_To_The_Second`, `The_Seller_Goes_To_Review_And_Is_Hidden`, `The_Exemption_Ends_To_The_Second` |
| 5 | Reddedilen satıcı sonra onaylanabilir, tersi olmaz | ✓ | `A_Rejected_Seller_Stays_Hidden_Until_A_Later_Approval_Which_Is_Final` |
| 6 | AD53–AD59 yetki, tekrar, hata; zorunlu gerekçe | ✓ | `Only_An_Unsuspended_Admin_With_The_Permission_Is_Served` (yedi uç: girişsiz, yetkisiz, yanlış yetkili, askıda), `Without_A_Reason_It_Is_400`, `A_Mandatory_Reason_Has_10_To_500_Characters`, `Every_Refusal_Has_Its_Documented_Status`, `A_Repeated_Decision_Is_The_First_One_And_The_Opposite_Is_Refused` |
| 7 | Her karar denetim kaydı ve satıcı bildirimi yazar | ✓ | `Each_Decision_Leaves_One_Audit_Row_And_One_Message` (uçtan bildirim satırına kadar), `Without_Its_Audit_Row_Or_Event_There_Is_No_Decision` |
| 8 | O2 yarışları, gerçek SQL Server | ✓ | Aşağıdaki tablo |
| 9 | O1, O3, O7 | ✓ | O1: değişen P2P testi yok. O3: 03, 04, 05, 06, 07, plan. O7: `Logs_Hold_No_Search_Text_Person_Or_Reason`, `The_Log_Names_No_Seller_And_No_Listing`; ölçüm etiketi eklenmedi |

**Yarışlar** (rakip yazarken durdurulur, ikincisi o sırada başlar):

| Yarış | Test | Sonuç |
|---|---|---|
| İki yönetici, aynı ilan incelemesi (aynı ve ters yön) | `Two_Admins_On_One_Listing_Review_Write_One_Decision` | Tek karar, tek denetim kaydı, tek olay; ters yöndeki 409 alır |
| İki yönetici, aynı satıcı incelemesi | `Two_Admins_On_One_Seller_Review_Write_One_Decision` | Aynı |
| Karar ile satıcının kaldırması, iki sıra | `A_Decision_Comes_Before_The_Sellers_Removal`, `The_Sellers_Removal_Comes_Before_A_Decision` | Önce yazan geçerli; geç kalan karar 409. Kaldırma, T191'in ucu olmadığı için `ListingTransitions` geçişiyle denendi |
| İki yönetici aynı ilanı kaldırır | `Two_Admins_Remove_One_Listing_Once` | İlk gerekçe kalır |
| Fiyat denetimi ile kaldırma | `The_Price_Check_And_A_Removal_Leave_One_Result` | Tek sonuç |
| Onay ile fiyat denetimi | `An_Approval_And_The_Price_Check_Do_Not_Ask_Twice` | İkinci inceleme açılmaz |
| Satıcı onayı ile yeni yüksek hacim tetiği | `An_Approval_Comes_Before_A_New_Purchase_And_Its_Exemption_Counts` | Muafiyet sayılır, yeni inceleme açılmaz |
| İki kanalda aynı anda satış; aynı anda iki satın alma | `A_P2P_Sale_Arriving_At_The_Same_Time_Is_Counted`, `Two_Purchases_At_Once_Open_One_Review` | İkisi de sayılır; tek inceleme |

**Geç gelen fiyat, ilanın bu arada değiştiği hâller:** kapanmış, kaldırılmış, süresi dolmuş, fiyatı değişmiş, siparişe girmiş: `What_Changes_Before_The_Lock_Is_Seen`, `A_Result_For_The_Old_Price_Never_Meets_The_New_One`, `A_Listing_That_Is_Not_On_Sale_Is_Left_Alone`, `A_Reserved_Listing_Keeps_Its_Order`. Tek ilanın hatası: `One_Listings_Error_Stops_Neither_The_Others_Nor_The_Run`.

## Kapanış (doğrulama tur 1 PASS sonrası)

Doğrulama `fe52c9ee` üzerinde PASS verdi; S1, S2 ve S3 bulgu yok, dokuz S4 not var. Hepsi burada kapatıldı ya da sahibi yazıldı.

| Not | Ne yapıldı | Kanıt |
|---|---|---|
| N1. Siparişteyken reddedilen ilan, teslim geri alınınca yeniden açılabilir (bugün ulaşılamaz) | T197'nin plan notu `ADMIN_REMOVED` ile birlikte `REVIEW_REJECTED`'ı da kapsar; 05 §12.3.1 tablosu hedefi söyler | `plan/11_F10.md` |
| N2. Silinen hesabın satıcı incelemesi listede kalıyordu | Bekleyen satıcı incelemesi de `WITHDRAWN` olur, `ActiveSellerReviewId` boşalır; AD54'te görünmez, karar 409 `REVIEW_NOT_PENDING` alır. Sonuçlanmış inceleme değişmez | `Deleting_The_Account_Withdraws_The_Sellers_Own_Review` (önce kırmızı), `Deleting_The_Account_Keeps_A_Decided_Review` |
| N3. Hesap satırı tutulan satıcı fiyat denetiminde sırayı tıkıyordu | Satıcı bütün ilanlarıyla 5 dakika kenara konur; yerine öteki satıcıların ilanları **aynı turda** alınır. Hata ilanın kendisindeyse yalnız o ilan kenara konur. Tur 10 saniyeyle sınırlı, hesap satırı en çok 2 saniye beklenir (⚠) | `A_Held_Seller_With_Many_Listings_Does_Not_Stop_The_Others`, `A_Round_Ends_When_Its_Time_Is_Up` (ikisi de önce kırmızı), `An_Error_With_One_Listing_Does_Not_Set_Its_Seller_Aside` |
| N4. Kilitten önceki okumada zaman aşımı 500 oluyordu | Dört kararda da 503 `MARKET_BUSY`; başka veritabanı hatası aynı kalır | `A_Row_Held_Too_Long_Before_The_Lock_Is_Busy` (beş hâl, önce kırmızı), `Another_Database_Error_Before_The_Lock_Is_Not_Called_Busy` |
| N5. Tekrarlanan onayın 409'u yanıltıcı fiyat gösteriyordu | `details.price` karşılaştırılan (incelenen) fiyattır; 07 §13.8'de yazılı | `A_Repeated_Approval_Is_Told_The_Reviewed_Price` (önce kırmızı) |
| N6. Eşit zamanlı satırların sırası | `Id` ile sabit, SQL Server'ın karşılaştırmasıyla (`SqlGuid`): sayfa içi sıra sayfaların kesildiği sıradır. Sorgu sayısı: backlog `AdminMarketListQueriesPerRow` ⚪ | `Rows_Of_The_Same_Moment_Keep_One_Order` |
| N7. Testsiz davranışlar | B49, B55, B11, B26, B29, B36 için test | aşağıdaki tablo |
| N8. Denetim kaydının tarifi | 06 §9.9 kayıt türü başına tablo; kod değişmedi | — |
| N9. Görünmez karakterli gerekçe | Backlog `InvisibleReasonAccepted` ⚪ | §16 |
| Kararsız test | 1 saniyelik sınır yalnız tutulan satırı bekleyen komuta (`ShortWait`); iki testte de. Sınanan şey aynı: zaman aşımı tanıması bozulunca ikisi de kırmızı (`k9`) | `An_Account_Row_Held_Too_Long_Is_Busy`, `A_Seller_Whose_Row_Is_Held_Too_Long_Is_Busy` |
| T193 notu | Kural kilidi kendisi almaz; kilitsiz çağrıda aynı anda gelen istek 2601 alır | `plan/11_F10.md` |

**Satıcının kenara konması neden bekleme süresini de değiştirdi:** hesap satırı eskiden 5 saniye bekleniyordu; 10 saniyelik turda iki tutulan satıcı bütün süreyi yerdi ve ötekilere sıra gelmezdi. #463'ün fiyat okuma kodu değişmedi.

**Bozma (kapanış):** 21 bozma, 21 kırmızı. Her biri tek başına uygulandı; doğrulamada yeşil kalan altısı (B11, B26, B29, B36, B49, B55) artık kırmızı.

| # | Bozma | Kırmızı test |
|---|---|---|
| n2a | yalnız ilan incelemesi geri çekilir | `Deleting_The_Account_Withdraws_The_Sellers_Own_Review` |
| n2b | hesaptaki inceleme bağı kalır | aynı |
| n2c | sonuçlanmış incelemenin bağı da silinir | `Deleting_The_Account_Keeps_A_Decided_Review` |
| n3a | satıcı değil ilan kenara konur | `A_Held_Seller_With_Many_Listings_Does_Not_Stop_The_Others` |
| n3b | ilanın hatasında da satıcı kenara konur | `An_Error_With_One_Listing_Does_Not_Set_Its_Seller_Aside` |
| n3c | atlanan satıcının yerine başkası alınmaz | `A_Held_Seller_With_Many_Listings_Does_Not_Stop_The_Others` |
| n3d | turun süre sınırı yok | `A_Round_Ends_When_Its_Time_Is_Up` |
| b26 | hata veren satıcının kalan ilanları aynı turda denenir | `An_Error_With_One_Listing_Does_Not_Set_Its_Seller_Aside` (+1) |
| b29 | başarı hata sayacını sıfırlamaz | `A_Success_Between_Failures_Keeps_The_Round_Going` |
| n4a | zaman aşımı "yoğun" sayılmaz | `A_Row_Held_Too_Long_Before_The_Lock_Is_Busy`, `A_Seller_Whose_Row_Is_Held_Too_Long_Is_Busy` |
| n4b | her hata "yoğun" sayılır | `Another_Database_Error_Before_The_Lock_Is_Not_Called_Busy` (+1) |
| k9 | zaman aşımı tanınmaz (ortak kod) | `An_Account_Row_Held_Too_Long_Is_Busy`, `A_Seller_Whose_Row_Is_Held_Too_Long_Is_Busy` (+1) |
| n5 | ilanın bugünkü fiyatı döner | `A_Repeated_Approval_Is_Told_The_Reviewed_Price` |
| n6a, n6b, n6c | .NET'in sırası (bekleyen, sonuçlanan, ilan listesi) | `Rows_Of_The_Same_Moment_Keep_One_Order` |
| b55 | hacim penceresi 24 saat sabit | `The_Window_Is_As_Long_As_The_Setting_Says` |
| b11 | karar zamanı kilitten önce alınır | `A_Decision_Is_Stamped_After_The_Wait` |
| b36 | ilanın kendi kaldırılması "önceki" sayılır | `A_Listings_Own_Removal_Is_Not_A_Previous_One` |
| b49a, b49b | `Retry-After` yok; 503 yerine 500 | `A_Seller_Whose_Row_Is_Held_Is_503_With_Retry_After` |

| Test | Sonuç |
|---|---|
| `Skinora.Marketplace.Tests`: kararlar, yarışlar, yüksek hacim, yönetici listeleri | ✓ 116/116 (kol alındıktan sonra) |
| Fiyat denetimi, geçişler, satış sayfası, hesap kapatma | ✓ 141/141 (kol alındıktan sonra) |
| `MarketplacePriceCheckJobTests` (#463'ün hız ve sıra testleri, #468'in ekleriyle) | ✓ 73/73 |
| API: `AdminMarketAccessTests`, `AccountLifecycleEndpointTests`, `TwoChannelEndpointTests` | ✓ 45/45 |
| Çözüm derlemesi, `dotnet format --verify-no-changes --severity error` | ✓ 0 hata, temiz |
| Birim testler (CI süzgeci, Debug, bütün projeler) | 4188 testin 4187'si ilk koşuda yeşil. Düşen `DiscordNotificationChannelHandlerTests.SendAsync_NoCacheEntry_CreatesDmThenSends` bu görevin dokunmadığı koddadır; tekrarında o proje 374/374. Hata metni saklanmadı, neden ölçülmedi (tahmin: test veritabanı ister, ilk koşuda bağlantı satırı tanımsızdı) |

Öteki entegrasyon ve sözleşme testleri yerelde koşulmadı; CI koşar.

## Test Sonuçları (yapım)

Hepsi #466'nın birleşmiş hâli üzerinde koşuldu (gerçek SQL Server; her koşu 15 dakikanın altında).

| Tür | Sonuç |
|---|---|
| Yeni sınıflar: kararlar, yarışlar, yüksek hacim, fiyat denetimi, yönetici listeleri | ✓ 122/122; testler güçlendikten sonra fiyat denetimi, listeler ve `SellPageTests` birlikte 69/69 |
| `ListingTransitionsTests`, `ListingPublisherTests`, `PublishRaceTests` | ✓ 169/169 |
| İki kanal, P2P ayırma, hesap kapatma, satış sayfası, satış kuralları, yayın koşulu, sınır ve şema sınıfları | 222/223 ilk koşuda; düşen test aşağıda, tekrarında ✓ |
| `MarketplacePriceCheckJobTests` (#463'ün hız ve sıra testleri) | ✓ 70/70 (11 dk 23 sn; taşımadan önceki derlemeyle, kod aynı) |
| API: `Integration.Marketplace` sınıflarının tamamı | ✓ 62/62 |
| Birim testleri (CI süzgeci, Debug, bütün projeler) | ✓ 4180/4180 |
| Çözüm derlemesi, `dotnet format --verify-no-changes --severity error` | ✓ 0 hata, temiz |

Öteki entegrasyon ve sözleşme testleri yerelde koşulmadı; CI koşar.

**Düşen test:** `SellPageTests.An_Account_Row_Held_Too_Long_Is_Busy` (T190) bir kez zaman aşımına uğradı. Test sorgu süresini 1 saniyeye indirir; düşen satır, kilit bırakıldıktan sonraki sıradan bir okumadır. Üç tekrarda yeşil. Bu görev o kodu değiştirmedi. Neden ölçülmedi; tahmin: makine yükü. Kapanışta düzeltildi (yukarıda).

**Fiyat işinin süresi:** tur artık bir ayar okuması ve bir ilan sorgusu daha yapar. Bunun test süresine etkisi ayrıca ölçülmedi.

## Bozma tablosu (yapım)

Her satır tek başına bozuldu, ilgili testler koşuldu: 53 bozma, 52 kırmızı, 1 eşdeğer (`v10`).

**Yolda bulunan test açıkları.** Beş bozma ilk koşuda yeşil kaldı; testler güçlendirildi, beşi de sonra kırmızı oldu. `p02`, `p08`, `p09`, `p13`: denetimin "fiyat uygun" dalı, artık satışta olmayan, kapanacak ya da incelemesi süren ilanla sınanmıyordu. `q04`: aynı satıcının iki eşyası aynı sayfada hiç görülmüyordu.

| # | Bozma | Kırmızı test |
|---|---|---|
| d01 | karar hesap kilidi almaz (⚠) | `The_Price_Check_And_A_Removal_Leave_One_Result` (+3) |
| d02 | yöneticinin gördüğü fiyat sorulmaz (⚠) | `An_Approval_Is_For_The_Price_The_Admin_Saw` |
| d03 | aynı karar tekrar gelince 409 | `A_Repeated_Decision_Is_The_First_One_And_The_Opposite_Is_Refused` |
| d04 | satıcının onayı geri alınabilir | `A_Rejected_Seller_Stays_Hidden_Until_A_Later_Approval_Which_Is_Final` |
| d05 | reddedilen satıcı sonradan onaylanamaz | `A_Rejected_Seller_Stays_Hidden_Until_A_Later_Approval_Which_Is_Final` |
| d06 | gerekçenin alt sınırı 11 | `A_Mandatory_Reason_Has_10_To_500_Characters` |
| d07 | gerekçenin üst sınırı 501 | `A_Mandatory_Reason_Has_10_To_500_Characters` |
| d08 | boşluk gerekçe sayılır | `A_Mandatory_Reason_Has_10_To_500_Characters` |
| d09 | muafiyet yazılmaz | `An_Approved_Seller_Is_Seen_Again_And_Left_Alone_For_The_Period` |
| d10 | onaylanan satıcı gizli kalır | `An_Approved_Seller_Is_Seen_Again_And_Left_Alone_For_The_Period` |
| d11 | onay notu satıcıya gider (GÜVENLİK) | `An_Approval_Puts_The_Listing_On_Sale_And_Is_Written_Down_Once` |
| d12 | satıcı reddinin iç gerekçesi satıcıya gider (GÜVENLİK) | `A_Rejected_Seller_Stays_Hidden_Until_A_Later_Approval_Which_Is_Final` |
| d13 | denetim kaydı kaydedilmez | `An_Approval_Puts_The_Listing_On_Sale_And_Is_Written_Down_Once` |
| d14 | ikinci kaldırma ilk gerekçeyi ezer | `A_Second_Removal_During_An_Order_Keeps_The_First_Reason` |
| d15 | zaman aşımı 500 olur | `A_Seller_Whose_Row_Is_Held_Too_Long_Is_Busy` |
| d16 | satıcı incelemesi AD55 ile onaylanır | `An_Unknown_Review_Or_Listing_Is_Not_Found` |
| t01 | kaldırılan `RESERVED` ilanın incelemesi açık kalır | `During_An_Order_The_Order_Goes_On` |
| t02 | kapanacak ilana inceleme açılır | `An_Admins_Removal_Is_Not_Replaced_By_A_Rejected_Review` |
| t03 | ilan incelemesine `HIGH_VOLUME` yazılır | `Only_A_Listings_Own_Reasons_Open_Its_Review` |
| v01 | P2P penceresinin kenarı dışarıda | `The_Window_Is_The_Last_24_Hours_To_The_Second` |
| v02 | pazar yeri penceresinin kenarı dışarıda | `The_Window_Is_The_Last_24_Hours_To_The_Second` |
| v03 | pazar yeri siparişi ödenince değil açılınca sayılır | `What_Was_Not_Paid_Or_Is_Not_The_Sellers_Does_Not_Count` |
| v04 | sayıda yalnız P2P | `Both_Channels_Count_Together` |
| v05 | tutarda yalnız P2P | `Exactly_The_Amount_Is_Still_Allowed` |
| v06 | muafiyetin bitiş anı muaf sayılır | `The_Exemption_Ends_To_The_Second` |
| v07 | muafiyet okunmaz | `The_Exemption_Ends_To_The_Second` |
| v08 | süren inceleme sorulmaz | `The_Seller_Goes_To_Review_And_Is_Hidden` |
| v09 | ilanlar gizlenmez | `The_Seller_Goes_To_Review_And_Is_Hidden` |
| v10 | silinen işlem sayılır | eşdeğer: genel "silinmiş satır" süzgeci aynı işi yapar; davranışı `What_Was_Not_Paid_Or_Is_Not_The_Sellers_Does_Not_Count` sınar |
| p01 | fiyat denetimi kilit almaz (⚠) | `A_Result_For_The_Old_Price_Never_Meets_The_New_One` (+1) |
| p02 | ilanın durumu kilit altında sorulmaz | `What_Changes_Before_The_Lock_Is_Seen` |
| p03 | bir ilanın hatası turu durdurur | `One_Listings_Error_Stops_Neither_The_Others_Nor_The_Run` |
| p04 | hatalı ilan kenara konmaz | `One_Listings_Error_Stops_Neither_The_Others_Nor_The_Run` |
| p05 | art arda hatada tur bitmez | `When_Everything_Fails_The_Round_Ends_Without_An_Error` |
| p06 | onaylanan fiyat yeniden sorulur | `An_Approved_Price_Is_Not_Asked_Again_At_Or_Below_It` |
| p07 | denetimin sonucu yazılmaz | `A_Late_Price_Beyond_A_Threshold_Sends_The_Listing_To_Review` |
| p08 | incelemesi süren ilan yeniden denetlenir | `A_Reserved_Listing_Keeps_Its_Order` |
| p09 | süresi dolan ilan denetlenir | `A_Listing_That_Is_Not_On_Sale_Is_Left_Alone` (+1) |
| p10 | hatanın metni loga yazılır (GÜVENLİK) | `One_Listings_Error_Stops_Neither_The_Others_Nor_The_Run` |
| p11 | 48 saatten eski fiyat kullanılır | `Without_A_Usable_Price_Nothing_Is_Decided` |
| p12 | siparişi süren ilan denetlenmez | `A_Reserved_Listing_Keeps_Its_Order` |
| p13 | kapanacak ilan denetlenir | `A_Listing_That_Is_Not_On_Sale_Is_Left_Alone` |
| j01 | anahtar kapalıyken ilan denetlenir | `While_A_Switch_Is_Off_No_Listing_Is_Compared` |
| q01 | inceleme sırası ters | `The_Longest_Waiting_Comes_First_And_The_State_Is_A_Filter` |
| q02 | eşyanın başka satışta olduğu söylenmez | `Why_A_Listing_Is_Not_Seen_Agrees_With_The_Publication_Rule` |
| q03 | aramada `%` ve `_` kaçırılmaz | `Listings_Are_Found_By_Item_Seller_And_Number` |
| q04 | başka eşyanın kaldırılması gösterilir | `Each_Item_Of_A_Seller_Shows_Only_Its_Own_Removals` |
| q05 | eski incelemenin siparişleri gösterilir | `A_Seller_Review_Shows_Both_Channels_As_They_Were` |
| q06 | inceleme açıldıktan sonraki satış sayılır | `A_Seller_Review_Shows_Both_Channels_As_They_Were` |
| a01 | askıdaki yönetici girer (GÜVENLİK) | `Only_An_Unsuspended_Admin_With_The_Permission_Is_Served` |
| a02 | karar yetkisi sorulmaz (GÜVENLİK) | `Only_An_Unsuspended_Admin_With_The_Permission_Is_Served` |
| a03 | görme yetkisi sorulmaz (GÜVENLİK) | `Only_An_Unsuspended_Admin_With_The_Permission_Is_Served` |
| a04 | `no-store` yok | `Only_An_Unsuspended_Admin_With_The_Permission_Is_Served` |

## Değişen mevcut testler (O1)

**Mevcut hiçbir P2P testi değişmedi.** Değişenler pazar yerinin kendi testleridir:

| Dosya | Neden |
|---|---|
| `ListingTransitionsTests.cs` | Onayın yeni `note` alanı. `An_Admins_Removal_Is_Not_Replaced_By_A_Rejected_Review`'ın **beklentisi değişti**: kaldırılan ilanın incelemesi artık geri çekilir, sonraki karar reddedilir (karar 1). Yeni test: `Only_A_Listings_Own_Reasons_Open_Its_Review` |
| `MarketplacePriceCheckJobTests.cs` | İşin yeni bağımlılığının kaydı, iki yeni test (üç durum); hız ve sıra testlerinin beklentisi aynı |
| `MarketReadTestBase.cs` | Test yöneticisine yetki verilebilir |
| `SellPageTests.cs` | Kapanış: 1 saniyelik sınır yalnız tutulan satırı okuyan komutta; beklenti aynı |

## Kararlar ve emin olunmayanlar

⚠ işaretliler belgelere de "(öneriyle kaydedildi — ⚠)" diye yazıldı.

1. **⚠ Yöneticinin kaldırdığı `RESERVED` ilanın incelemesi geri çekilir.** Karar verilecek bir şey kalmamıştır; sonraki onay satıcıya yanlış bildirim gönderirdi.
2. **⚠ Yüksek hacimde verilmekte olan sipariş sayıma girmez, eşitlik geçer.** Yani 10 eşiğinde kural, 10'u aşan sayımda çalışır; belge kenarı söylemiyordu.
3. **⚠ Gerekçe 10–500 karakter**, AD56 gibi AD57 `REJECT` ve AD59'da da. Belge son ikisi için uzunluk vermiyordu.
4. **⚠ Askıdaki yönetici okuma uçlarında da 403 alır.** Öteki yönetici uçları askıyı sormuyor: backlog `SuspendedAdminKeepsAdminEndpoints`.
5. **⚠ Yalnız `MANAGE_MARKET` yetmez**, kararlar `VIEW_MARKET` de ister.
6. **⚠ Pazar yeri kapalıyken** yönetici uçları çalışır (04 §8.13); fiyat denetimi çalışmaz.
7. **⚠ AD54'ün iki kanal ayrımı saklanmaz**; incelemenin açıldığı ana göre yeniden sayılır, eşikler bugünkü ayardır. Ayar sonradan değişirse ekrandaki eşik o günkü değildir.
8. **⚠ AD58'in iki ek gizlenme kodu:** `EXPIRED`, `ITEM_IN_OTHER_SALE`.
9. **Satıcıya giden metin:** ilan reddinin ve kaldırmanın gerekçesi gider (06 ve 07 böyle diyor); satıcı incelemesinin ret gerekçesi ve onay notu gitmez. Yöneticinin kimliği hiçbirinde yoktur.
10. **Yönetici kendi ilanı ya da kendi satıcı incelemesi hakkında karar verebilir.** Belgeler susuyor, engel konmadı; denetim kaydında görünür. Sahip kararı gerekebilir.
11. **⚠ Fiyat denetiminin sayıları** (turda 100 ilan, art arda 3 hatada tur biter, 5 dakika kenara koyma, tur 10 saniye, hesap satırında 2, öteki sorgularda 5 saniye bekleme) benim seçimimdir.

## Bilinen sınırlar

- Silinen hesabın **reddedilmiş** satıcı incelemesi "Onaylanmayanlar"da kalır ve sonradan onaylanabilir; para etkisi yok, kapanış yalnız süren incelemeyi kapsadı.
- Satıcı incelemeye düşünce bekleyen siparişlerin kapanması (`SELLER_UNDER_REVIEW`) T194'tedir; plana not yazıldı.
- Yönetici ekranı T213'tedir; bugün uçları çağıran arayüz yok.
- `ListingPriceCheck`'in sonucu yazan `UPDATE`'indeki "fiyat aynı mı" koşulu kilit altında ikinci bir güvencedir; tek başına kaldırılması hiçbir testi düşürmez.

## Gerçek Uç

- Gerçek uç: yok — dış istek atan kod değişmedi.

## Altyapı Değişiklikleri

- Migration: yok. Config/env: yok. Docker: yok. Yeni paket: yok.

## Mini güvenlik kontrolü

- Sır yok; ham SQL yok; arama metni `LIKE` için kaçırılır ve en çok 100 karakterdir, loga yazılmaz.
- Yetki belirteçten, hesabın durumu her istekte veritabanından okunur.
- Log: beklenmeyen hatanın yalnız türü ve ürün numarası; satıcı, ilan, SteamID ve gerekçe yok.

## Commit & PR

- Dal: `task/T192-incelemeler`; `efa87dda`'dan kesildi, #466 birleşince `eb6f5f3f` üzerine taşındı (iki taban içerik olarak aynı)
- PR: #467 (`--base feature/pazar-yeri`)
- CI: yönetici izler

## Notlar

- Çalışma ağacı başlangıçta temizdi. Ana dalın son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`.
- Dış varsayım: yeni yok.
