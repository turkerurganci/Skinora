# P2P kolu, ikinci kopya — T179, T198, #460, T220, #468 (Ethereum bölümü), #470 (⚠ PARA)

**Durum:** yapım bitti, bağımsız doğrulama bekliyor · **Tarih:** 2027-01-01 · **Dal:** `port/p2p-para-duzeltmeleri-2` · **Taban:** `feature/p2p-canli` (`58b70813`, ilk kopya dahil)

Pazar yeri kolunda yapılmış ve doğrulanmış altı iş, pazar yeri kodu olmadan bu kola kopyalandı. Her iş `git cherry-pick -x` ile ayrı commit'tir, asıl sırayla. İşlerin kendi raporları (`T179`, `T198`, `T220_REPORT.md`, `FIX_SPAM_TOKEN_AMOUNT_REPORT.md`, `OUTBOX_HALF_WRITTEN_ROWS_REPORT.md`) aynen geldi ve pazar yeri kolundaki yapımı anlatır; oradaki sayılar o kolundur.

## Kopyalanan commit'ler

| Sıra | Asıl | Kopya | İş | Kod ve test, asılla aynı mı |
|---|---|---|---|---|
| 1 | `8e6c70a6` (#439) | `134501f0` | T179: başarısız satırı yeniden gönderme aracı | Uyarlandı: 5 fark |
| 2 | `558015dc` (#458) | `06ec76ef` | T198: Ethereum servisinin ilerleme ve tavan uçları, reddedilen bildirim alarmı | Kod aynı; `rules.yml`'de 1 fark |
| 3 | `9335a28c` (#460) | `29af06a4` | Deftere sığmayan çöp token ödemeleri durdurmaz | Kod aynı; `rules.yml`'de 1 fark |
| 4 | `fd711872` (#464) | `f9c97e72` | T220: toplama sonrası iade sıcak cüzdandan; bir transfer tek satır | Uyarlandı: 2 fark |
| 5 | `1051819f` (#468) | `5108abb0` | Yalnız Ethereum yedek sağlayıcısının (deneme ağında Ankr) belgeleri | Kod yok; pazar yeri testi alınmadı: 1 fark |
| 6 | `5f5ec352` (#470) | `11be3ba6` | Yarıda hata veren olayın yarım kayıtları yazılmaz | Üretim kodu aynı; testler uyarlandı: 5 fark |
| 7 | — | `3105ca93` | İlk kopyanın doğrulama notları (S4-1 – S4-4) | Yalnız belge |

## Koddaki farklar (üç tür)

**Ölçü:** her commit'in dosya başına eklenen ve silinen satırları asıl commit'inkiyle karşılaştırıldı. Ayrıca bu dalda değişen belge dışı dosyalar, `5f5ec352` ağacındaki hâlleriyle karşılaştırıldı. Kalan üretim kodu farklarının hepsi bu kola gelmeyen işlerindir: T181 (`BlockTime`, kanal), T182 (denetim türleri, ayarlar), T183 (bildirim cümleleri, sipariş kimliği), T184 (ortak koşul sınıfları), pazar yeri modülü.

### T179

| Tür | Yer | Ne | P2P davranışı |
|---|---|---|---|
| 1 | `UnknownOutcomeProcedureTests` | İki pazar yeri testi (`A_Marketplace_Payout_Is_Settled_Opened_And_Leaves_Exactly_Once` 4 durum, `A_Marketplace_Payout_Of_An_Order_That_Went_The_Refund_Way_Is_Refused` 2 durum) ve iki yardımcısı **silindi** | Aynı. P2P karşılıkları duruyor: `Not_Paid_The_Tool_Accepts_The_Row_And_It_Leaves_Exactly_Once`, `Not_Paid_The_Refund_Can_Start_And_Then_The_Tool_Refuses` |
| 2 | `AuditAction`, `AuditLogCategoryMap` ve testi | T182'nin 7 `MARKETPLACE_*` türü alınmadı; T179'un 5 türü alındı | Aynı. Sütun **metindir** (`EnumToStringConverter`, `nvarchar(100)`), yani numara boşluğu gerekmez; iki kol birleşince kayıtlı değerler değişmez |
| 2 | `EnumTests` | Sayılar bu kola göre: `AuditAction` 36 → 41 (asılda 48), enum türü 33 → 34 (asılda 47) | Beklenti gevşemedi, tam sayı aranıyor |
| 2 | Ön yüz: dört dil dosyası, `enums.ts`, `catalog-parity.test.ts` | Aynı 7 tür alınmadı; katalog sayısı 41 | Aynı |
| 2 | Geçişin `Designer` dosyası ve model anlık görüntüsü | Bu kolun modelinden yeniden üretildi | `Up` ve `Down` asılla birebir aynı |

### T198 ve #460

| Tür | Yer | Ne | P2P davranışı |
|---|---|---|---|
| 2 | `rules.yml` (T198) | T183'ün `notifications.market-capacity-alert-admin` satırı alınmadı | Aynı; o bildirim bu kolda yok |
| 1 | `rules.yml` (#460), `ethereum-monitor-refused-events` açıklaması | Asıl metin "sipariş süre dolunca iptal edilmez, bekler" der; bu yalnız pazar yerinde doğrudur. Yerine P2P'de ne olduğu yazıldı: işlem süre dolunca iptal edilir; neden giderilip servis yeniden başlayınca ödeme geç ödeme olarak görülür ve iade edilir | Yalnız açıklama; eşik, süre ve etiketler aynı |

**T198 bütün alındı ama iki ucunu bu kolda kimse çağırmaz** (`/api/monitor/progress`, `/api/transfer/outflow-capacity`). Backend'de yalnız okuyan istemci sınıfı vardır. P2P'yi etkileyen tek parça, backend'in reddettiği bildirim için para alarmıdır. Pazar yeri koduna, tablosuna ya da ayarına bağlı değildir.

### T220

| Tür | Yer | Ne | P2P davranışı |
|---|---|---|---|
| 1 | `BlockchainWebhookHandler` | `recorded.BlockTime ??= …` satırı ve onu anlatan paragraf alınmadı | Aynı: `BlockTime` T181'in sütunudur, P2P'de hiçbir karar onu okumaz |
| 2 | `rules.yml` | T183'ün aynı satırı yine alınmadı | Aynı |

### #468

| Tür | Yer | Ne |
|---|---|---|
| 1 | `MarketplacePriceCheckJobTests` | Dosya alınmadı (pazar yerinin fiyat okuması) |

### #470

| Tür | Yer | Ne | P2P davranışı |
|---|---|---|---|
| 1 | `OutboxModule` | `OutboxConsumerBoundary` ve `NotificationPublisherType` alındı; pazar yeri modülünün taranması tabanda zaten yok | Aynı |
| 1 | `OutboxHalfWrittenRowsTests` | `AddMarketplaceModule()`, `IFlaggedAccountsQuery` kaydı ve iki `using` çıktı | Aynı; `AccountSuspendedEvent`'in bu kolda tek tüketicisi vardır |
| 3 | `Marketplace_Event_Failing_Halfway…` → `Transaction_Event_Failing_Halfway…` | `MarketplaceOrderCreatedEvent` yerine `BuyerTradeUrlInvalidEvent` (tek alıcı, işleme bağlı bildirim). Öteki testin adı karışmasın diye `P2P_Event…` → `Account_Event…` oldu | Aynı durum: ilk alıcıda hata → kayıt yok; yeniden denemede bir kayıt |
| 3 | `Admin_Alert_Failing_On_The_Second_Admin…` | `MarketplaceCapacityAlertEvent` yerine `ReconciliationMismatchAdminAlertEvent` | Aynı durum: iki yönetici, ikincisinde hata |
| 3 | `A_Consumer_That_Finished_Keeps_Its_Rows…` | `MarketplaceReviewOpenedEvent` yerine `FraudFlagCreatedEvent` (iki tüketici). Sıra ters: burada önce yöneticiler, sonra satıcı; hata satıcıdadır | Aynı durum: biten tüketicinin kayıtları korunur, yeniden denemede atlanır |
| 1+3 | `A_Marketplace_Refund_Without_An_Accepted_Payment_Alarms_Or_Refunds_Never_Neither` (2 durum) | Yerine `A_Refund_Without_An_Accepted_Payment_Is_Opened_Once_And_Alarms_Unless_Accepted_Meanwhile` (2 durum) | P2P kabul edilmiş ödeme kaydı olmadan da iade açar, yani "ne iade ne alarm" hâli doğmaz. Yeni test P2P'nin kuralını tutar: iade bir kez açılır, yeniden deneme ikincisini açmaz, alarm kaybolmaz |

**Silinen testlerin tam listesi:** T179'un iki pazar yeri testi (6 durum) ve #468'in pazar yeri testleri. #470'te silinen durum yok; sayı asıldaki gibi 39'dur.

## Öteki para işleriyle birlikte çalışma

| Soru | Cevap | Kanıt |
|---|---|---|
| T220 + T176: aynı transfer iki satır olup ikinci ödeme sayılır mı? | Hayır. Tahminli satır gerçek sırasına taşınır, kararı değişmez; tekrar bildirim var olan satırın karar adımına gider | `EventIndexGuessTests.An_Accepted_Guess_Is_Corrected_And_Never_Refunded_As_A_Second_Payment`, `A_Guess_And_The_Real_Index_At_The_Same_Moment_Leave_One_Row` |
| T220 + T178: iptal sonrası yeniden okuma ikinci satır yazar mı? | Hayır; transfer bir kez, geç ödeme olarak iade edilir | `A_Guess_Before_The_Cancellation_Is_Refunded_Once_As_A_Late_Payment`, `The_Services_Reports_Leave_One_Row_Per_Transfer` |
| İki gerçek transfer tek satıra düşer mi? | Hayır. Ayırt edilemeyen bildirim yazılmaz, servis yeniden gönderir, para alarmı çalar | `Two_Equal_Transfers_Stay_Two_Rows_In_Any_Order`, `Two_Equal_Transfers_At_The_Same_Moment_Leave_Two_Rows`, `A_Guess_That_May_Be_A_Recorded_Transfer_Is_Held_Not_Dropped` |
| T179 + T172t: yeniden açılan satır son gönderim denetiminden geçer mi? | Evet. Onay yalnız satırı `PENDING` yapar, işlemin kilidini alır; gönderim işi denetimi baştan yapar | `Payout_And_Refund_Rule_Each_Other_Out`, `A_Reopened_Payout_Of_A_Transaction_That_Turns_To_Refund_Is_Closed_And_Only_The_Refund_Leaves`, `Approval_And_Buyer_Ruling_At_The_Same_Moment` |
| T179 + T177: yaptırımlı adrese gider mi? | Hayır, satır bekler | `A_Reopened_Payout_Waits_For_A_Hold_A_Dispute_And_The_Sanctions_List` |
| T220'nin sıcak cüzdan iadesi aynı denetimlerden geçer mi? | Evet | `The_Stop_Switch_And_The_Sanctions_List_Hold_It`, `Payout_And_Hot_Wallet_Refund_At_The_Same_Moment_Only_One_Leaves` |
| T179 + T178 | Dondurma sırasında onaylanan yeniden gönderim işlemi bir kez tamamlar | `ReopenedPayoutCompletionTests` |

Hepsi bu dalda gerçek SQL Server'da koşuldu (aşağıda).

## Veritabanı geçişi

- `20261229060256_T179_OutboundRowRetries`: ad, damga, `Up` ve `Down` asılla aynı; iki kol birleşince ikinci kez uygulanmaz. Yalnız yeni `OutboundRowRetries` tablosunu, üç yabancı anahtarını ve indekslerini kurar; var olan satıra dokunmaz.
- `has-pending-model-changes`: "No changes have been made to the model since the last migration."
- Boş veritabanı: 73 geçişin tamamı uygulandı, T179 için Down ve yeniden Up geçti (bekleyen: 73, 0, 1, 0).
- Dolu veritabanı: `OutboundRowRetryMigrationRehearsalTests` (Up, Down, Up) ve öteki geçiş provaları (`InitialMigrationTests` ile) 58/58.

## Belgeler

- Çakışmada metin asıl işten alındı, bu tabandaki eklemeler korundu.
- **Alınmadı:** `plan/11_F10.md`; T181–T192, T208 ve T209'un cümleleri; 08 §11.9 ve §11.10 Ö9'un fiyat okuması notları; asıl işlerin geçmiş kayıtları (yerlerine birer kısa satır).
- 06 §2.33–§2.45 (pazar yeri enum'ları) yerine "o koldadır" notu kondu; 07'nin uç sayıları bu kola göre yeniden sayıldı.
- 05 §5.1'de işaret yazılmayan dalın cümlesi P2P'ye göre kısaltıldı: dal kodda durur, P2P ona girmez.
- **Bir cümleye bir virgül eklendi** (05, "Göndereni boş satırda, ağın bugünkü…"): commit öncesi sır denetimi, art arda gelen kısa Türkçe kelimeleri cüzdan ifadesi sandı. Metin sır değildir; denetim atlanmadı.
- **İlk kopyanın doğrulama notları** ayrı commit'te: T223'ün tanımının yeri (S4-1), bütün işler için tek kurulum sırası ve bu kolun kod getirme komutları (S4-2, DEPLOY_RUNBOOK §K.10), iki test satırı (S4-3, S4-4, backlog).
- Backlog: 107 aktif / 198 çözülmüş, açık 🔴 yok.
- Pazar yeri kolunun backlog'undan `RefundMissedWhenPaymentIsAcceptedBetween` ve `SteamPriceBlockLimits` alınmadı; ikisi yalnız pazar yerinde olur.

## Testler

Hepsi yerelde, 2027-01-01, dalın son kodunda. Entegrasyon testleri gerçek SQL Server'da.

| Koşu | Sonuç |
|---|---|
| Çözüm derlemesi, `dotnet format` (CI ayarı) | 0 hata, temiz |
| Birim testlerin tamamı (CI süzgeci; `rules.yml` bağlantı testleri dahil) | 3.618/3.618 |
| T179 (`OutboundRowRetryTests`, `OutboundRowRetryRaceTests`) | 86/86 |
| T179 (`UnknownOutcomeProcedure`; `UnknownOutcomeSender` + `ReopenedPayoutCompletion` + `AdminWalletsEndpoint`; `AdminOutboundRetriesEndpoint`) | 65/65; 12/12; 35/35 |
| #460 (`UnrecordableTransfer`) + `BlockchainWebhookEndpoint` | 45/45 |
| T220 (`EventIndexGuess` + `PayoutHotWalletReconciliation`; `TronHotWalletRefund*`) | 42/42; 37/37 |
| #470 (`OutboxHalfWrittenRows`; `OutboxTests`) | 39/39; 34/34 |
| Sözleşme testleri (Transactions; API) | 237/237; 24/24 |
| Geçiş provalarının hepsi + `InitialMigrationTests` | 58/58 |
| T176 (`PaymentOutcome*`, `HeldPaymentReprocessing`; geçiş provası yukarıda) | 50/50; 44/44 |
| T177 (`SanctionedDestinationTests`; `SanctionedDestinationRace` + `SanctionsScanRepeat` + `AdminOutboundApprovalsEndpoint`) | 58/58; 44/44 |
| Ethereum servisi: test, tip, lint, biçim | 1.203/1.203, temiz |
| TRON servisi: test, tip, lint, biçim | 998/998, temiz |
| Taklit servisi: test, tip, lint, biçim | 211/211, temiz |
| Ön yüz: test, tip, lint, biçim, çeviri denkliği | 944 geçti, 1 atlandı; temiz |
| Betik testleri (`mssql-entrypoint`, `compose-secrets`) | 37/37, 27/27 |

`scripts/db/settle-outbound-row.sql` ve `list-unsettled-outbound-rows.sql`'ı `UnknownOutcomeProcedureTests` gerçek veritabanında koşar.

**Yerelde koşulmadı, CI'a kaldı** (veritabanı sırası dolu olduğu için, yönetici kararı 2027-01-01): eski işlerin şu sınıfları — T178 `HeldPayout*` (başladı, süre sınırında yarıda kesildi, sonuç yok) ve `PostCancel*`; T172t `PayoutRefundExclusivity`; T180 `ReconciliationAllAddresses`, `DepositRefund*`, `OutboundApproval`; T223 `JobChains`; `OutboundRowClosureTests`, `AdminOutboundClosuresEndpoint`, `AdminAuditLogEndpoint`. Ayrıca bu işlerin dokunmadığı öteki entegrasyon testleri, ön yüzün üretim derlemesi ve Docker imajları. Bozma denemeleri yinelenmedi: üretim kodu, asıl işlerde bozmaları yapılan kodla aynıdır.

## Pazar yeri kolunda sonradan bulunan, P2P'yi ilgilendiren hatalar

`5f5ec352`, pazar yeri kolunun bugünkü son commit'idir; #470'ten sonra düzeltme yok. Altı işin dosyalarına sonradan dokunan commit'ler ya bu grupta (#460, T220, #470) ya da pazar yerine özgüdür (#454, #456, #459, #461, #463, #467, #469).

| İş | P2P'deki etkisi | Not |
|---|---|---|
| `a100ad10` (T182) içindeki test düzeltmesi | `HttpBlockchainTransferClientTests…An_Answer_Lost…` yük altında düşebilir | Üretim kusuru değil; hâlâ alınmadı |
| #463'ün bulgusu | ⚠ PARA. Steam'in bildirdiğinden az eşya gönderdiği satıcının envanteri P2P'de **hiç okunamaz**; düzeltme yalnız pazar yerine yapıldı | Asıl kayıt "P2P için ayrı karar" diyor |

**Yalnız o kolun backlog'unda duran, P2P'de de var olan satırlar:** `RefundNoticeSentWhenRefundNotOpened` (iade açılmasa da alıcıya "iade edildi" gider), `LaterPageZeroTotalEmptiesInventory`, `SuspendedAdminKeepsAdminEndpoints` (askıya alınan yönetici, rolü alınana kadar çalışır), `LinkedSettingsSavedAtOnce`, `P2PPriceClientSendsNoLanguageHeader` (istemci bugün kapalı), `TransactionTradeUrlKeptAfterDeletion`, `CounterpartyTimeoutExtendsCancelBan`, `AccountClosingRacesWithPrivateSale`, `PlatformLoginHasNoTimeout`, `Ipv6VisitorsCountedByAddress`, `ParallelTestHostsShareHangfireFilters` (yalnız test).

## Emin olunmayanlar

- Gerçek zincir, Steam ve sunucuyla hiçbir şey denenmedi.
- Ortak kurulum sırası (§K.10) belgelerden ve koddan çıkarıldı, sunucuda uygulanmadı.
- T179'un ekranı yoktur (T215'te); araç bugün yalnız yönetici uçlarından kullanılır.
- T220'den önce iki kez yazılmış bir transfer varsa ikisi de kalır ve alarm çalar; fazladan iadeyi yönetici onaylamamalıdır (DEPLOY_RUNBOOK §M.5). Kayıtlı örneği yok.
- `RefusedRefundOppositeRace` ve `RefusalMarkOutlivedByRetries` ⚪ (⚠ PARA) P2P'de de açıktır; ikisi de dağıtık kilidin kaybolması ya da 30 günlük hata gibi dar hâllerdir.
