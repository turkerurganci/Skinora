# T183 — Pazar yeri olayları, bildirim türleri ve şablonları

**Faz:** F10 | **Durum:** ✓ Tamamlandı — doğrulama tur 1 PASS | **Tarih:** 2026-12-30

---

## Yapılan İşler

- **On olay** (`Skinora.Shared.Events.Marketplace*`) ve yalnız bu olaylarda taşınan dört enum. Olay outbox'tan geçer; bildirim tüketicileri `Skinora.Notifications`'ta. Sonraki görevler yalnız yayınlar.
- **15 bildirim türü** 06 §9.8 sırasıyla sona eklendi; dört dilde başlık ve gövde.
- **Nedene göre değişen cümleler.** Tüketici alıcının dilini bilmez. Bu yüzden cümlenin adını verir (`NotificationRequest.Phrases`), bildirim gönderici onu alıcının dilinde çözer. Cümleler ayrı kaynakta (`MarketplaceNotificationPhrases`, dört dil), çünkü şablon dosyasına tür dışı anahtar konamıyor (parity testi).
- **Hedefler.** `Notification.MarketplaceOrderId` artık yazılıyor; dört yeni `targetType`.
- **Ön yüz.** Tür listesi, ikonlar, "Pazar yeri" kategorisi (dört dil), hedef tipi.
- Geçiş, ayar, ortam değişkeni ve paket değişikliği yok.

## Olayların alanları ve nedenleri

Her olayda `EventId` (tekrarı eleyen kimlik) ve `OccurredAt` vardır.

| Olay | Alan | Neden |
|---|---|---|
| `OrderCreated`, `OrderApprovalReminder` | `OrderId`, `SellerId`, `ItemName` | Hedef sayfa, alıcı kişi, metin |
| | `ApprovalTimeoutMinutes` / `RemainingMinutes` | Metindeki süre. Siparişe sabitlenen değer taşınır; ayar sonradan değişse metin yanlış olurdu |
| | *(alıcı kimliği yok)* | Onaydan önce satıcıya giden hiçbir şey alıcıyı tanıtamaz; alan olmayınca yazılamaz da |
| `OrderConverted` | `OrderId` | Hem sipariş hem yeni işlemin kimliği; ikinci bakış (T195) gerisini veritabanından okur |
| | `BuyerId`, `ItemName`, `PaymentTimeoutMinutes` | "60 dakika içinde öde" metni |
| `OrderClosed` | `CloseReason` | Süzülmeden taşınır; metni tüketici seçer. Böylece süzme kuralı tek yerdedir |
| | `RestrictedParty` | `ACCOUNT_RESTRICTED`'da alıcı kendi durumunu mu okur, genel metni mi. Boşsa genel metin |
| | `BuyerBlockDetail` | Engel alıcıdaysa ne yapacağını söyler (07 §13.7 kapalı listesi) |
| | `AdminNote` | Yönetici iptalinin notu; başka nedende doldurulsa da gösterilmez |
| | `NextOfferPrice` | Sıradaki teklifin yalnız fiyatı; satıcısı taşınmaz |
| | *(satıcı kimliği yok)* | Yukarıdakiyle aynı neden. Sayaç tüketicisi (T194) siparişi `OrderId` ile okur |
| `ListingsHidden` | `Reason` | Kapalı liste; ağ nedeni ve satıcının kendi yaptığı gizlenme değer olarak yok (kriter 6) |
| | `HiddenUntil` | Satış yasağının bitişi (03 §13.16 adım 4) |
| `ListingExpiring` | `ListingCount`, `NoticeDays` | Satıcı başına tek bildirim; gün sayısı ayardan |
| `ReviewOpened` | `ReviewId` | Açılışı sonucuyla eşlemek için; metinde kullanılmaz |
| | `ListingId` | Boşsa satıcı incelemesi: satıcıya bu olaydan bildirim gitmez, "gizlendi" olayı söyler |
| | `SellerId`, `ItemName`, `Reasons` | Yönetici bütün nedenleri, satıcı yalnız fiyatı ve önceki kaldırmayı okur (03 §13.17) |
| `ReviewResolved` | `Outcome` | Beş sonuç, beş tür |
| | `ItemName`, `Note` | Gerekçe yalnız ret ve kaldırmada gösterilir |
| `PayoutQueued` | `OrderId`, `SellerId`, `ItemName` | Hedef ve metin |
| `CapacityAlert` | `Network`, `Reason` | Başlık ve neden |
| | `WaitReason` | "Bekleme nedeniyle birlikte" (05 §12.12); AD63 ile aynı değerler |
| | `TransactionId` | Tek işleme ait alarmda yöneticinin arayacağı kimlik |

`ItemName` her yerde ürünün Steam pazar adıdır. Eşyanın isim etiketi yasak: sahibinin yazdığı serbest metindir, iletişim bilgisi taşıyabilir.

## Kararlar

1. **Sayfa hedeflerinde `targetId` boştur.** İlan, durum kutusu ve yönetici hedefi bir sayfaya götürür; saklanacak kolon da yok, geçiş gerekmedi (öneriyle kaydedildi — ⚠).
2. **Kapasite olayı para alarmını da çaldırır** (`admin-money-alarm-raised`). 05 §12.12 bu alarmları "Para" düzeyinde sayıyor; yönetici kanalı bağlı değilse haber yalnız gelen kutusunda kalırdı. Bedeli: T204 aynı koşula ayrıca Grafana kuralı yazarsa olay iki kez bildirilir; plana not düşüldü.
3. **Sağlayıcı kotası bu olaya girmez.** 03 §12.4 "kota yaklaştı" diyordu, 08 §11.7 tersini; 08 daha ayrıntılı ve gerekçeli olduğu için 03 düzeltildi.
4. **Bilinmeyen değerde ne olur:** gizlenme nedeni ve inceleme sonucu bilinmiyorsa bildirim gitmez, hata loglanır. Kapasite alarmı yine gider (para alarmı susmamalı). Kapanış nedeni bilinmiyorsa "ayrıntı sipariş sayfasında" yazar.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | On olay, tüketiciler, outbox | ✓ | `EveryEvent_TravelsThroughTheOutbox_ToRowLiveMessageEmailAndTelegram` (gerçek SQL Server, gerçek outbox); `Samples_CoverEveryMarketplaceEventAndType`. Sayaç ve ikinci bakış tüketicileri T194 / T195'in kriteri |
| 2 | 15 tür, dört dil, ön yüz | ✓ | `NotificationTemplateParityTests`, `NotificationType_Marketplace_Values_Follow_In_The_Documented_Order`, `EveryPhraseKey_ExistsInFourLanguages_WithNoOrphans`; ön yüzde `enums.parity`, `catalog-parity` (yeni: kategori etiketleri) |
| 3 | Dört `targetType` | ✓ | `Target_FollowsTheType` (15 tür); `OrderTarget_IsStored_AndTheInboxReturnsIt` (kayıt, gelen kutusu ve canlı mesaj aynı hedefi verir) |
| 4 | Karşı tarafın kimliği yok; genel metin | ✓ | `BeforeApproval_NoSurfaceCarriesTheOtherParty` (şablon parametresi, kaydın bütün kolonları, e-posta, Telegram, canlı mesaj ayrı ayrı); `AccountRestrictedSeller_IsIndistinguishable_OnEverySurface` (beş yüzeyde sıradan nedenle harfi harfine aynı); `EventsBeforeApproval_CannotCarryTheCounterparty` |
| 5 | Aynı olay iki kez | ✓ (tamamlanan tüketimin tekrarı; yarıda hata: aşağıda B2) | `SameEvent_DeliveredAgain_CreatesNothingNew` (art arda) ve `SameEvent_ConsumedByTwoWorkersAtOnce_CreatesOneNotification` (iki işçi de "işlenmedi" görür, biri tekil indekse takılır); ikisi de on olayın hepsiyle |
| 6 | Ağ kaynaklı gizlenme | ✓ | `ListingsHiddenReason_HasNoNetworkOrOwnActionValue`; liste dışı değerde bildirim gitmez (`EachEvent_…(hidden-unknown-reason)`) |
| 7 | O1, O3, O4, O7 | ✓ | P2P şablonları, hedefleri ve tüketicileri aynı; belgeler güncel; adlar İngilizce, dört dil; `Logs_CarryNoSteamIdNameOrMessageText` bütün koşunun loglarını tarar |

## Bozma denemeleri

Her bozma ayrı uygulandı, test koşuldu, geri alındı.

| # | Bozma | Kırmızı | Yakalayan |
|---|---|---|---|
| M1 | Kısıtlı satıcı ayrı metin alır | 2 | `OrderClosed_AccountRestricted_DependsOnWhoIsRestricted`, `AccountRestrictedSeller_IsIndistinguishable_OnEverySurface` |
| M2 | Yönetici notu her nedende yazılır | 4 | `OrderClosed_AccountRestricted_DependsOnWhoIsRestricted`, `OrderClosed_BuyerReadsTheFilteredReason`, `RenderedText_HasNoOpenPlaceholder_AndFitsTheColumns_InFourLanguages`, `BeforeApproval_NoSurfaceCarriesTheOtherParty` |
| M3 | Alıcı ayrıntısı metne düşer | 4 | `EveryPhraseKey_ExistsInFourLanguages_WithNoOrphans`, `OrderClosed_BuyerReadsTheFilteredReason`, `BeforeApproval_NoSurfaceCarriesTheOtherParty`, `Logs_CarryNoSteamIdNameOrMessageText` |
| M4 | Kısıtlı alıcıya sıradaki teklif | 1 | `OrderClosed_AccountRestricted_DependsOnWhoIsRestricted` |
| M5 | Vazgeçen alıcıya bildirim | 1 | `EachEvent_ReachesExactlyItsRecipients_WithItsType` |
| M6 | İşlendi kaydı yazılmaz | 6 | `ConsumedTwice_DispatchesOnce`, `SameEvent_ConsumedByTwoWorkersAtOnce_CreatesOneNotification`, `SameEvent_DeliveredAgain_CreatesNothingNew` |
| M7 | İşlendi mi bakışı yok | 5 | `ConsumedTwice_DispatchesOnce`, `SameEvent_DeliveredAgain_CreatesNothingNew` |
| M8 | Sipariş kimliği kayda yazılmaz | 1 | `OrderTarget_IsStored_AndTheInboxReturnsIt` |
| M9 | Canlı mesaj sipariş hedefi taşımaz | 1 | `OrderTarget_IsStored_AndTheInboxReturnsIt` |
| M10 | Gelen kutusu sipariş hedefi vermez | 1 | `OrderTarget_IsStored_AndTheInboxReturnsIt` |
| M11 | Uyuyan hesap kuralı söylenir | 1 | `ListingInReview_DormantAccount_DoesNotExplainTheRule` |
| M12 | Liste dışı gizlenme nedeni bildirilir | 1 | `EachEvent_ReachesExactlyItsRecipients_WithItsType` |
| M13 | Ağ nedeni listeye eklenir | 3 | `EachEvent_ReachesExactlyItsRecipients_WithItsType`, `ListingsHiddenReason_HasNoNetworkOrOwnActionValue`, `Marketplace_Enum_Has_Exactly_The_Documented_Values` |
| M14 | Loga bildirim metni | 1 | `Logs_CarryNoSteamIdNameOrMessageText` |
| M15 | Türkçe cümle eksik | 2 | `CapacityAlert_IsAMoneyAlarm_AndCarriesReasonWaitAndTransaction`, `EveryPhraseKey_ExistsInFourLanguages_WithNoOrphans` |
| M16 | Olay alıcıyı taşır | 1 | `EventsBeforeApproval_CannotCarryTheCounterparty` |
| M17 | Kapasite alarmı para gözlemcisine gitmez | 1 | `CapacityAlert_IsAMoneyAlarm_AndCarriesReasonWaitAndTransaction` |
| M18 | Tür sırası değişir | 1 | `NotificationType_Marketplace_Values_Follow_In_The_Documented_Order` |

18 bozmanın 18'i kırmızı ("Kırmızı" sütunu düşen test sayısıdır, çeşitler tek sayılır).

Kapanışta iki bozma daha (burada her dil ayrı test sayılır):

| # | Bozma | Kırmızı | Yakalayan |
|---|---|---|---|
| M19 | Eksik cümlenin yerine anahtar adı yazılır | 4 | `MissingPhrase_IsLeftOut_AndItsKeyNeverReachesTheText` (dört dil) |
| M20 | Çince cümleler arasına boşluk girer | 1 | `Sentences_AreJoined_WithoutASpaceOnlyInChinese` (zh) |

İlk turda betik bütün bozmaları "yeşil" yazdı: xUnit'in `[FAIL]` satırları hata çıktısına gidiyordu, betik yalnız normal çıktıyı okuyordu. Betik düzeltildi, tablo ikinci turdandır.

## Test Sonuçları

| Koşu | Sonuç |
|---|---|
| Birim, bütün çözüm (CI "3. Unit test" süzgeci) | 3966/3966 |
| `Skinora.Notifications.Tests` entegrasyon (gerçek SQL Server) | 100/100 |
| `Skinora.API.Tests`, ilgili sınıflar (pazar yeri, para alarmı bileşimi, gelen kutusu, bildirim odası, outbox, geçiş, izleme, saklama) | 118/118 |
| `dotnet format Skinora.sln --verify-no-changes --severity error` | temiz |
| Ön yüz: vitest / tip denetimi / lint / prettier / i18n | 948 geçti, 1 atlandı (eski) / temiz / temiz / temiz / temiz |

`Skinora.API.Tests`'in tamamı koşulmadı; kesin sonuç CI'dadır.

**Değişen mevcut testler** (üçü de 05 §12.2'nin izin verdiği dosyalar):

- `EnumTests.cs`: tür sayısı 31 → 46, enum sayısı 47 → 51, yeni sıra testi ve dört enum satırı.
- `AdminAlertNotificationConsumerTests.cs`: iki yeni yönetici tüketicisi para / para dışı listesine yazıldı.
- `catalog-parity.test.ts`: yeni kategori etiketi testi.

`Skinora.API.Tests.csproj`'a ortak örnek dosyasının bağı eklendi.

## Dış varsayım

Yok: görev dış servise dayanmaz. **Gerçek uç: yok** — e-posta ve Telegram gövdeleri gerçek kanal kodundan geçirildi, istemciler testte taklittir.

## Commit & PR

- PR: #454 (taban `feature/pazar-yeri`)

## Notlar

**Emin olmadıklarım**

- Pazar yeri metinleri 03 §12.4'teki gibi "sen" diliyle; P2P bildirimleri "siz" diyor. Belgeye uyuldu, iki üslup aynı listede yan yana görünecek.
- İki işçi aynı olayı aynı anda işlerse kayıt, e-posta ve Telegram bir kez oluşur, ama anlık canlı mesaj iki kez gidebilir: canlı mesaj bugün de kayıttan önce gönderiliyor. Üretimde outbox kilidi iki işçiyi engeller.
- Yöneticinin yazdığı iptal notu alıcıya olduğu gibi gider (07 §13.7). Not karşı tarafın adını içerirse kod bunu durduramaz; yönetici ekranı (T213) uyarmalı.
- İspanyolca ve Çince metinler ana dili konuşan birince okunmadı.
- Discord uçtan uca testte yok (B8): aynı işlenmiş metni gönderir, yalnız koddan okundu.
- Üslup farkı (B9): pazar yeri metinleri "sen", P2P metinleri "siz" diyor; 03 §12.4'e uygun, aynı listede yan yana görünür.

## Doğrulama (tur 1, 2026-12-30): PASS

S1–S3 yok, dokuz S4. Kapanışta yapılanlar:

- **B1** (CI: T223'ün testleri sıraya bağlı; bu görevin kodu değil): kod değişmedi, düzeltmesi PR #455'tedir.
- **B2** (yarıda kesilen tüketimde çift bildirim; ortak kod, P2P'de de var): backlog `NotificationRetryDuplicatesRow` 🟡, T193'e not. Ortak kod değişmedi.
- **B3, B4:** planda T213 ve T204'e not.
- **B5:** alarm açıklamasına `ADMIN_MARKET_CAPACITY_ALERT` eklendi.
- **B6:** `MARKET_LISTING_REJECTED` metni dört dilde süren siparişi söylüyor (05 §12.3.1). Kaldırma metninin cümlesine "sipariş bitince kapanır" eklendi; "kapandı" ifadesi kayıtsız şartsız yazılmıyor. 03 §12.4 yalnız başlığı tutuyor, değişmedi.
- **B7:** iki test eklendi (M19, M20).
- **B8, B9:** "Emin olmadıklarım"a yazıldı.

Kapanış testleri: `Skinora.Notifications.Tests` birim 294/294; uyarı kurallarını okuyan `Skinora.API.Tests` sınıfları 355/355; `dotnet format` temiz. Ön yüz değişmedi.

**Başlangıç.** Çalışma ağacı temizdi (`ef681378`). Bağımlılık T182 birleşmişti (#438). main'in son üç koşusu yeşil: `52738787601`, `52738787678`, `52735665917`.
