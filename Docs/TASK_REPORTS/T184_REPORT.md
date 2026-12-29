# T184 — Aynı eşya iki kanalda satılamaz; alıcı ve satıcı koşulları ortak sınıflarda

**Faz:** F10 | **Durum:** ⏳ Yapım bitti, bağımsız doğrulama bekliyor (PR #000) | **Tarih:** 2026-12-29

---

## P2P işlem açma süresine etkisi

Eklenen: istek başına dört sorgu (satır var mı, kilit, bekleyen sipariş, açık ilan). İlanı ve siparişi olmayan satıcıda ortanca **2,3–2,7 ms** uzar. Steam okuması eklenmedi.

| Kod | Sorgu | Ortanca (1. / 2. koşu) | Ortalama | %95 |
|---|---|---|---|---|
| Görevden önceki sınıf (`ffb2ff2c`) | 6 | 12,9 / 11,3 ms | 15,7 / 13,8 ms | 39,6 / 28,3 ms |
| Yeni sınıf, boş port | 6 | 13,0 / 11,6 ms | 15,9 / 14,2 ms | 38,1 / 25,6 ms |
| Yeni sınıf, gerçek port | 10 | 15,6 / 13,6 ms | 22,9 / 19,1 ms | 43,2 / 27,0 ms |

Ölçüm: LocalDB, her sınıfta 300 açma (30 ısınma hariç), üçü sırayla karışık, satıcının 300 başka açık ilanı var; Steam ve uygunluk servisi sahte. Aynı makinede başka işler çalışıyordu, bu yüzden ortanca esas alınmalı. Kilit, ilk kilit sorgusundan commit'e kadar tutulur: yalnız veritabanı adımları, Steam okuması yok. Aynı satıcının iki isteği birbirini bu kadar bekler. Ölçüm testi silindi.

## Yapılan İşler

- **Kilit.** P2P işlem açmanın son kaydı bir veritabanı işlemine alındı. İçinde önce satıcının `MarketplaceAccount` satırı kilitlenir, sonra eşyaya bakılır, sonra kayıt yapılır (port `IItemReservationGuard`).
  - Bekleyen sipariş varsa 422 `ITEM_HAS_MARKET_ORDER` + `details.orderId`; hiçbir şey yazılmaz.
  - `ACTIVE` ya da `IN_REVIEW` ilan aynı işlemde `MOVED_TO_PRIVATE_SALE` ile kapanır; cevap `closedListingId` taşır. İlan yoksa alan dönmez.
- **Kilitlenme (1205).** `DeadlockRetry` (`Skinora.Shared`): en çok 2 yeniden deneme, 50–250 ms. Yalnız veritabanı işlemini yineler.
- **Hesap kapatma ve silme.** Aynı satır kilitlenir; aktif işlem ve bekleyen sipariş denetimi kilit altında yinelenir (port `IMarketplaceAccountLifecycle`). Silmenin sonunda 06 §9.11 tablosu uygulanır. Kapatma ilanlara dokunmaz.
- **Bekleyen sipariş sayılır.** `UserActiveTransactionChecker` ve adres uyarısının sayacı (port `IAwaitingMarketplaceOrders`).
- **Ortak sınıflar.** `BuyerConditions` ve `HandoverConditions`; P2P kabulü ve hazırlığı onları çağırır, kendi kopyaları kalmadı.
- Geçiş, yeni ayar ve ön yüz değişikliği yok.

## Kararlar

1. **Satır yoksa ve açılamıyorsa P2P isteği durur.** Satırın açılması yalnız veritabanı cevap vermezken başarısız olur; o durumda P2P kaydı da olmazdı. Kilitsiz sürdürmek eşyanın iki kez satılmasına yol açabilirdi. İstek bugünkü veritabanı hatasıyla biter, hiçbir şey yazılmaz. Kilit sırasında satır bulunamazsa da hata verir (sessizce geçmez).
2. **Satır, veritabanı işleminden önce açılır** (`PrepareAsync`). Sonra çağrılırsa istek komut süresi dolana kadar bekler: `Opening_The_Row_After_The_Callers_Own_Write_Waits_Until_The_Timeout` bunu iki hâlde gösterir (satır var, satır yok); M04 bozması da üretim kodunda gösterir.
3. **Kilit pazar yeri kapalıyken de alınır** (05 §12.5).
4. **"Satın al" iki tarafın satırını da kilitlemeli.** Yalnız satıcınınki kilitlenirse alıcı aynı anda hesabını silebilir. 05 §12.5'e ve plan T193'e yazıldı.
5. **Silmede `RESERVED` ilan da kapanır.** Silme anında bekleyen sipariş olamaz (denetim engeller), yani siparişi az önce bitmiştir. Yeni bitmiş bir satışın ilanı henüz `SOLD` olmadıysa nedeni `ACCOUNT_DELETED` kalır; plan T197'ye not.
6. **`BuyerTradeUrlUpdateService` ayrı kaldı.** Kendi ucu ve mesajları var; bağlantı ayrıştırma ve sahiplik kuralını ortak sınıftan alır.

## Kilit sırası — bütün çağıranlar

Yeni kilit (`MarketplaceAccounts`) sıranın **ilk** kilididir. Ters sıra için bir yolun önce başka bir satırı kilitleyip sonra bunu istemesi gerekir. Üretim kodunda `BeginTransactionAsync` kullanan ve `Users`'a yazan bütün yerler okundu:

| Yol | Aldığı kilitler, sırayla | Yeni kilit | Ters sıra |
|---|---|---|---|
| P2P işlem açma (`TransactionCreationService`) | `MarketplaceAccounts` → sipariş (okuma) → ilan → inceleme → `Transactions` ve bağlı satırlar, outbox | İlk | Yok |
| Hesap kapatma (`AccountLifecycleService`) | `MarketplaceAccounts` → `Transactions`, sipariş (okuma) → `Users` | İlk | Yok |
| Hesap silme (aynı sınıf) | `MarketplaceAccounts` → `Transactions`, sipariş (okuma) → `Users`, adresler, bildirim, oturum, ziyaret → sipariş → ilan → inceleme → `MarketplaceAccounts` (zaten kilitli) | İlk | Yok |
| Yeni kullanıcı (`UserProvisioningService`) | `Users` ve `MarketplaceAccounts` **ekler** | Satır yeni, kimse kilitleyemez | Yok |
| `EnsureAsync` | Kendi bağlantısında tek ekleme | Çağıranın kilidi yokken çalışır | Yok |
| İptal, süre dolması, teslim turu, itiraz, işaret, bakım, ödeme sonucu, gönderim ve kapatma işleri (`TransactionCancellationService`, `TimeoutExecutor`, `DeadlineScannerJob`, `AdminDisputeService`, `ActiveDisputeReader`, `FraudFlagService`, `AdminMaintenanceService`, `PaymentOutcomeProcessor`, `PayoutRefundExclusivity`, `OutgoingTransferDispatchJob`, `OutboundRowClosureService`) | Kendi satırları (`Transactions`, `BlockchainTransactions`, `DepositRefundLimitLocks`, `Users`) | Almaz | Yok |
| Adres kaydı, ziyaret (`WalletAddressService`, `VisitRecorder`) | Kendi satırları | Almaz | Yok |
| `Users`'a yazan öteki yerler (askı, puan, iptal yasağı, teslim etmeme, profil, ayarlar, şart kabulü) | `Users` | Almaz | Yok |

**Kalan 1205 olasılığı.** Silme, `Transactions`'ı **okuduktan** sonra `Users`'a yazar; paylaşımlı okuma kilidi sorgu bitince bırakılır (`READ COMMITTED`), bu yüzden tutulan bir kilit değildir. Dizin düzeyinde olağandışı bir 1205 olursa `DeadlockRetry` karşılar.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Son kayıttan önce kilit; üç P2P satırı | ✓ | `The_Row_Is_Prepared_Before_The_Transaction_And_Locked_Inside_It`; `An_Order_Waiting_For_The_Seller_Refuses_The_Private_Sale`, `An_Open_Listing_Closes_And_The_Answer_Names_It` (2), `A_Listing_Whose_Order_Has_Just_Ended_Is_Left_To_Its_Own_Step` |
| 2 | 422 + `orderId`; ilan aynı işlemde kapanır, `closedListingId` | ✓ | Üsttekiler, `When_The_Transaction_Is_Not_Saved_The_Listing_Stays_Open`; HTTP: `TwoChannelEndpointTests` (3) |
| 3 | İlansız satıcıda cevap ve sorgu sonucu aynı | ✓ | `A_Seller_With_Nothing_For_Sale_Gets_The_Same_Answer_And_The_Same_Rows` (boş port ile gerçek port: cevap ve yazılan satırlar) |
| 4 | 1205 yeniden denenir, Steam yinelenmez | ✓ | `A_Deadlock_Victim_Is_Run_Again_Without_Asking_Steam_Again`, `After_Two_Retries_The_Request_Fails_The_Way_It_Does_Today`, `A_Deletion_That_Was_The_Victim_Starts_Over_Cleanly` (gerçek kilitlenme) |
| 5 | O2: ilan, sipariş, ters sıra | ✓ | `TwoChannelRaceTests` (15): iki sıra da zorlanır; karşı taraf deneme yazıcısıdır (aşağıda) |
| 6 | Bekleyen sipariş kapatma ve silmeyi engeller; denetim kilit altında | ✓ | `An_Order_Waiting_For_The_Seller_Blocks_Closing_For_Both_Sides`, `Closing_An_Account_Against_Buy_The_Order_First` (4), `Deleting_An_Account_Against_Buy_The_Deletion_First` (2) |
| 7 | 06 §9.11'in her satırı | ✓ | `AccountClosingTests`: ilanlar, hesap satırı, siparişler (4 hâl), geri alma; `Nothing_That_Identifies_The_Person_Is_Left_In_Any_Marketplace_Table` bütün tabloları kolon kolon arar |
| 8 | Kapatmada ilan silinmez, yayın koşulundan düşer | ✓ | `Deactivation_Leaves_The_Listings_And_Sets_The_Flag_The_Publish_Condition_Reads`; koşulu okuyan sorgu T189'da |
| 9 | İki ortak sınıf, P2P çağırır | ✓ | `BuyerConditions`, `HandoverConditions` |
| 10 | Sıra, kod, Steam okuma sayısı aynı | ✓ | `LifecycleConditionOrderTests` (3): `f94dde95`'te değiştirilmemiş kodda yeşil, taşımadan sonra (`ffb2ff2c`) aynı dosyayla yeşil |
| 11 | İkinci kopya yok | ✓ | `SharedConditionsTests`: iki serviste koşul portu kalmadığını denetler |
| 12 | O1, O3, O7 | ✓ | İstisna 2 ve 6; ortak sınıflarda istisna yok. Belgeler güncel. Yeni kod SteamID yazmaz: ret logunda satıcının iç kimliği, asset kimliği ve sipariş kimliği var |

## Doğrulama Kontrol Listesi

- **T190 ve T193'e kalan iş (⚠ işaretli).** İlan ve sipariş açan kod henüz yok. `TwoChannelTestBase`'teki `PublishAsync` ve `BuyAsync`, 05 §12.5'teki sırayı uygulayan deneme yazıcılarıdır. O görevler gerçek kodu `TwoChannelRaceTests`'e bağlar ve yazıcıları siler; plana not düşüldü.
- **Hesap silme, tablo tablo.** Sekiz pazar yeri tablosu tarandı; 06 §9.11'de olmayan kişisel alan bulunmadı.

## Bozma denemeleri

@@MUT@@

## Test Sonuçları

@@TEST@@

**Değişen mevcut testler:** yok. Yeni dosyalar: `LifecycleConditionOrderTests`, `SharedConditionsTests`, `PrivateSaleReservationTests`, `TwoChannelRaceTests`, `AccountClosingTests`, `TwoChannelTestBase`, `TwoChannelEndpointTests`.

## Gerçek uç

Yok: görev dış uca istek eklemez.

## Altyapı Değişiklikleri

Geçiş, ayar, ortam değişkeni ve paket değişikliği yok.

## Commit & PR

- `f94dde95` karşılaştırma testi (taşımadan önce), `ffb2ff2c` ortak sınıflar, `3aa3713f` kilit ve hesap kapatma; ardından yarış testleri, belgeler ve rapor.
- PR: #000

## Notlar

**Emin olmadıklarım**

- P2P işlem açma ve kabul, hesabın açık olduğunu kilitten önce sorar. Silme önce biterse P2P işlemi silinmiş hesaba açılabilir. T184'ten önce de vardı, kapsam dışı bırakıldı: backlog `AccountClosingRacesWithPrivateSale`.
- `Transaction.BuyerTradeUrl` hesap silinince kalıyor (bugünkü P2P). Backlog `TransactionTradeUrlKeptAfterDeletion`.
- 07 §13.9 "U14'ün uyarı bilgisine ilan sayısı eklenir" diyor; U14'te böyle bir alan yok, uyarı ekrandadır. T212'ye bırakıldı.
- Yeni kilit, aynı satıcının eşzamanlı P2P açma isteklerini sıraya sokar; ikinci istek ilkinin veritabanı adımları kadar bekler.

**Başlangıç.** Çalışma ağacı temizdi. Bağımlılık T182 birleşmişti (#438). main'in koşuları: CI `52437439658`, Docker Publish `52446246932` ve `52437439783`, E2E `52437566005` yeşil; T182'nin CI'ı `52446246988` ve E2E'si `52446445384` o anda sürüyordu.
