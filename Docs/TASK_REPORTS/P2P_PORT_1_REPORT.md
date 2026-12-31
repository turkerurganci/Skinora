# P2P kolu, ilk kopya — T177, T176, T180, T178, T223 ve ws yükseltmesi (⚠ PARA ⚠ GÜVENLİK)

**Durum:** yapım bitti, bağımsız doğrulama bekliyor · **Tarih:** 2027-01-01 · **Dal:** `port/p2p-para-duzeltmeleri-1` · **Taban:** `feature/p2p-canli` (`c3230680`)

Pazar yeri kolunda (`feature/pazar-yeri`) yapılmış ve doğrulanmış P2P düzeltmeleri, pazar yeri kodu olmadan bu kola kopyalandı. Her iş `git cherry-pick -x` ile ayrı commit'tir. Yeni davranış yazılmadı; işlerin kendi raporları (`T176`, `T177`, `T178`, `T180`, `T223_REPORT.md`) aynen geldi ve pazar yeri kolundaki yapımı anlatır.

## Kopyalanan commit'ler

| Sıra | Asıl | İş | Kod ve test dosyaları asılla aynı mı |
|---|---|---|---|
| 1 | `2944c67a` (#462) | ws güvenlik yükseltmesi | Aynı |
| 2 | `642f0dfc` (#432) | T177: yaptırımlı adrese para gitmez | Aynı |
| 3 | `bdeba19c` (#433) | T176: kesinleşen her ödeme satırı kalıcı sonuç alır | Aynı |
| 4 | `6280bdda` (#435) | T180: kota alarmı, 6 saatlik mutabakat, bütün adresler | Aynı |
| 5 | `7019a4aa` (#437) | T178: dondurulmuşken onaylanan ödeme, iptal sonrası izleme | Üretim kodu aynı; bir test dosyası uyarlandı |
| 6 | `2213fa5c` (#442) | T223: kendini yeniden kuran işler | Aynı |
| 7 | `e5c16121` (#455) | iş zinciri testleri çalışma sırasına bağlı değil | Aynı |
| 8 | `928c9269` (#465) | iş zinciri testleri geçici veritabanı hatasında düşmez | Bir satır uyarlandı, bir dosya alınmadı |

**Sıra değişti:** talimatta T176, T177'den önceydi. Asıl geçmişte T177 önce girmişti; aynı sıra kullanıldı, böylece iki commit de asıl bağlamına uygulandı.

## Koddaki farklar (üç tür)

**Üretim kodunda fark yok.** Ölçü: her commit'in dosya başına eklenen ve silinen satırları asıl commit'inkiyle karşılaştırıldı. Ayrıca T180 sonrası ağaç, pazar yeri kolunun aynı andaki ağacıyla karşılaştırıldı: `backend/` (geçişler ve testler dahil), iki ağ servisinin kaynağı ve `infra/` birebir aynı. Oradaki farklar yalnız T187'nin compose / `.env.example` satırları, ws sürümü ve bu tabandaki SQL Server kapanış süresidir. T178 sonrası ağaçta kalan üretim kodu farklarının hepsi T181'indir.

| Tür | Yer | Ne | Neden |
|---|---|---|---|
| 1. Taşınmayan pazar yeri parçası | `HeldPayoutCompletionTests` (T178) | İki kanallı iki test (`…Completes_Both_Channels_And_Counts_P2P_Only`, dört durum) tek kanallı iki teste indi (`…Completes_The_Transaction_And_Counts_It_For_Both_Parties`) | `TransactionChannel` ve `P2PCompletedTransactionCount` T181'indir, bu kolda yok. **Silinen: `MARKETPLACE` durumları (2).** P2P durumları kaldı; sayaç olarak bu koldaki `CompletedTransactionCount` okunur. Üretim kodu kanala zaten bakmıyordu |
| 1. Taşınmayan pazar yeri parçası | `MarketplaceNotificationPipelineTests` (#465) | Dosya alınmadı | Pazar yeri bildirimlerinin testi |
| 2. Çakışma çözümü | — | Kodda yok | Çakışma yalnız belgelerdeydi (aşağıda) |
| 3. Uyum | `JobChainHost.ReadAsync` (#465, test) | `DeadlockRetry.IsDeadlockVictim(ex)` yerine `ex.Number == DeadlockVictim` (1205) | `DeadlockRetry` T184'ün üretim sınıfı. Burada doğrudan `SqlException` yakalanır; iki koşul aynı sonucu verir. Yalnız test için üretim koduna sınıf eklenmedi |

**T181 ve T184 sonrası yazılmış işlerin P2P davranışı:** T178'in üretim kodunda kanal ya da blok zamanı kullanımı yoktur. T223, T184 ve T189'un hiçbir sınıfını kullanmaz.

**Kodda kalan, bu kolda etkisi olmayan iki iz** (asıl T176'da da vardı): `PaymentOutcome.AWAITING_DECISION` değeri (P2P yazmaz) ve `PaymentRefundToBuyerConsumer.HandleAsync(…, requiresAcceptedPayment)` parametresi (bu kolda her zaman `false`). Geçiş aynı kalsın diye bırakıldı.

## Son gönderim denetimiyle (T172t) birlikte çalışma

Koddan okundu; T172t, T176 ve T177'nin yarış testleri bu kolda yeşil.

| İş | Kilit ve sıra |
|---|---|
| T172t | Damgadan önce `Transactions` satırını kilitler, sonra `BlockchainTransactions`'a yazar (`PayoutRefundExclusivity`) |
| T177 | Aynı kilit, aynı veritabanı işlemi; öteki iade türleri de bu kilidi alır |
| T176 | `PaymentOutcomeProcessor` önce `Transactions`, sonra `BlockchainTransactions`; depozit adresi kilitten önce okunur |
| T178 | Para satırı yazmaz ve göndermez; `Transactions` satırını `RowVersion` korumasıyla ilerletir, okumaları tablo tablo yapar |

## Veritabanı geçişi

- `20261228071024_T176_PaymentOutcome`: adı, zaman damgası, içeriği ve `Designer` dosyası pazar yeri kolundakiyle birebir aynı; iki kol birleşince ikinci kez uygulanmaz. Bu kolun son geçişidir.
- `dotnet ef migrations has-pending-model-changes`: "No changes have been made to the model since the last migration."
- Boş veritabanı: 72 geçişin tamamı uygulandı, ikinci `update` bir şey yapmadı; T176 için Down ve yeniden Up geçti. Her adımdan sonra veritabanının geçiş kaydı okundu (bekleyen: 72, 0, 1, 0).
- Dolu veritabanı: `PaymentOutcomeMigrationRehearsalTests` (Up, Down, Up) ve öteki geçiş provaları 49/49.

## Belgeler

- Çakışmada belge metni asıl işten, bu tabandaki sonraki eklemeler (SQL Server kapanışı, iş zinciri backlog satırı) korunarak birleştirildi.
- **Alınmadı:** `plan/11_F10.md` ve ona bağlı "T176–T223" sayıları (`11_IMPLEMENTATION_PLAN.md`, `CONTEXT.md`); T181, T182, T185, T187 ve T189'un cümleleri (runbook kurulum adımları, 05'in ölçüm ve kanal satırları); asıl işlerin geçmiş kayıtları (yerlerine birer kısa satır).
- **05 §12** pazar yerinin hedef tasarımıdır ama T176–T180'in P2P'de bugün ne yaptığını da orada anlatır; bu cümleler alındı.
- Belge sürüm numaraları asıl işlerinkidir (ör. 05 v3.80); aradaki numaralar pazar yeri kolundadır.
- **Bir cümleye iki virgül eklendi** (09 §13.4, "Bağlantı koptuğunda sunucu, oturumu …"): commit öncesi sır denetimi, bu makinenin dil ayarında on iki kısa Türkçe kelimeyi cüzdan ifadesi sanıp commit'i durdurdu. Metin sır değildir; denetim atlanmadı.
- Backlog: 89 aktif / 193 çözülmüş, açık 🔴 yok. İşlerin açtığı 16 P2P satırı da geldi.

## Testler

Hepsi yerelde, 2027-01-01. Entegrasyon testleri gerçek SQL Server'da.

| Koşu | Sonuç |
|---|---|
| Çözüm derlemesi, `dotnet format` (CI ayarı) | 0 hata, temiz |
| Birim testlerin tamamı (CI süzgeci) | 3.592/3.592 |
| Geçiş provaları (bütün geçişler) | 49/49 |
| T176 (`PaymentOutcome*`, `HeldPaymentReprocessing`) | 94/94 |
| T177 (`SanctionedDestination*`, `SanctionsScanRepeat`, `AdminOutboundApprovalsEndpoint`) | 103/103 |
| T178 (`HeldPayout*`; `PostCancel*`) | 29/29; 21/21 |
| T180 (`ReconciliationAllAddresses`) | 2/2 |
| T223 (`JobChains`) | 26/26 |
| T172t (`PayoutRefund*`) | 66/66 |
| Ethereum servisi: test, tip, lint, biçim | 1.024/1.024, temiz |
| TRON servisi: test, tip, lint, biçim | 880/880, temiz |
| Ön yüz: test, tip, lint, biçim, çeviri denkliği | 944 geçti, 1 atlandı; temiz |

**Yerelde koşulmadı, CI'a kaldı:** öteki entegrasyon testleri, sözleşme testleri, ön yüzün üretim derlemesi, Docker imajları. Kritik denetimler için bozma denemesi yinelenmedi: üretim kodu, asıl işlerde bozmaları yapılan kodla aynıdır.

## Pazar yeri kolunda sonradan bulunan, P2P'yi ilgilendiren hatalar

Kopyalanmadı; karar yöneticinin. İlk dördü bu işte gelen dosyalara dokunur.

| İş | P2P'deki etkisi | Not |
|---|---|---|
| **#460** (`9335a28c`) | ⚠ PARA. Deftere sığmayan tutarlı değersiz token bildirimi 500 alır; Ethereum okuması **bütün adresler için** durur, gelen ödemeler görülmez. Herkes böyle bir token gönderebilir | Alarm kuralı ve testlerinin bir bölümü T198'in ölçümüne dayanır (`refused_events`, `progress`); o parçalar uyum ister |
| **#470** (açık PR) | ⚠ PARA. Yarıda hata veren olayın yarım kayıtları yazılabiliyor | T178'in `TransactionCompletion`, T176'nın `PaymentRefundToBuyerConsumer` ve T223'ün `OutboxDispatcher` dosyalarını değiştirir. Birleşince alınmalı |
| **T220** (#464) | ⚠ PARA, TRON. Aynı transfer iki satır olabilir; toplanmış depozitin iadesi boş depozitten istenir | **T178'in kopyası ilk riski genişletir:** iptal sonrası adresler artık yalnız TRON servisi yeniden başlayınca da baştan okunur |
| **T198** (#458) | Backend'in kaydetmediği beklenen ödeme için para alarmı. Bu kolda o alarm yok | Uçları pazar yerinindir; yalnız alarm parçası P2P'yi ilgilendirir |
| **T179** (#439) | ⚠ PARA. Başarısız satırı yeniden gönderme aracı; gönderen hesabın damgayla kaydı | F9 listesinde |
| T182 (`a100ad10`) içindeki test düzeltmesi | `HttpBlockchainTransferClientTests…An_Answer_Lost…` yük altında düşebilir | Üretim kusuru değil |

**Yalnız pazar yeri kolunun backlog'unda duran, P2P'de de var olan satırlar:** `RefundNoticeSentWhenRefundNotOpened` (iade açılmasa da alıcıya "iade edildi" gider), `CounterpartyTimeoutExtendsCancelBan`, `AccountClosingRacesWithPrivateSale`, `PlatformLoginHasNoTimeout`, `Ipv6VisitorsCountedByAddress`, `UndeliverableReportStopsScan`.

## Emin olunmayanlar

- Gerçek zincir, Steam ve sunucuyla hiçbir şey denenmedi.
- `RecurringJobsHaveNoRescuer` 🟡 (⚠ PARA) T223 ile geldi: düzenli işler aynı hatayla durursa yalnız alarm verir. Asıl kayıt "gerçek parayla açılıştan önce karar" diyor.
- T176'nın kurulum yordamı (DEPLOY_RUNBOOK §K.10) elle geri verilmiş eski ödeme varsa backend'in kapalı kalmasını ister; deneme yayınına kurulumda uygulanmalıdır.
