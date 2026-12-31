using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain.Seed;

namespace Skinora.Platform.Infrastructure.Persistence;

/// <summary>
/// Deterministic seed contract for <see cref="SystemSetting"/> (06 §8.9, §3.17).
/// </summary>
/// <remarks>
/// <para>
/// Parameters with a documented default (e.g. <c>commission_rate = 0.02</c>)
/// are seeded as <c>IsConfigured = true</c>. Parameters whose default is "—"
/// ship as <c>Value = NULL, IsConfigured = false</c> and must be hydrated
/// by admin or the <c>SKINORA_SETTING_{KEY_UPPER}</c> env var bootstrap
/// before the API completes startup (06 §8.9 fail-fast).
/// </para>
/// <para>
/// Key order matches 06 §3.17 row order. Guids are derived from the namespace
/// prefix plus the row index so rerunning <c>EnsureCreated</c> / regenerating
/// migrations always produces the same values.
/// </para>
/// </remarks>
public static class SystemSettingSeed
{
    private const string GuidNamespacePrefix = "0aa51010-0000-0000-0000-00000000";

    private static Guid IdFor(int index) =>
        new($"{GuidNamespacePrefix}{index:x4}");

    public static IReadOnlyList<SystemSetting> All { get; } =
    [
        Unconfigured( 1, "accept_timeout_minutes",                      "int",     "Timeout",     "Alıcı kabul timeout süresi"),
        // T123 — renamed from `trade_offer_seller_timeout_minutes` /
        // `trade_offer_buyer_timeout_minutes` (07 §7.6a, 03 §2.3, 02 §3.1).
        // Both names were custodial leftovers and BOTH were misleading in v3.0:
        // no trade offer is created by the platform any more, and — the costly
        // half — the "buyer" key now feeds the SELLER's delivery window, so an
        // admin was tuning seller non-delivery through a box labelled "buyer
        // trade offer timeout" (T119 responsibility audit). The row Ids are
        // unchanged, so the migration is an UpdateData: any value an admin has
        // already configured survives the rename.
        // Env var bootstrap follows the key automatically
        // (SettingsBootstrapService: SKINORA_SETTING_{KEY_UPPER}) — the deploy
        // names are now SKINORA_SETTING_SELLER_CONFIRM_TIMEOUT_MINUTES and
        // SKINORA_SETTING_DELIVERY_TIMEOUT_MINUTES (DEPLOY_RUNBOOK §A #2/#6).
        Unconfigured( 2, "seller_confirm_timeout_minutes",              "int",     "Timeout",     "Satıcı hazırlık onayı penceresi — alıcı kabul ettikten sonra satıcının 'göndermeye hazırım' demesi için tanınan süre (03 §2.3). Dolarsa işlem satıcı kusuruyla iptal olur (02 §3.1)."),
        Unconfigured( 3, "payment_timeout_min_minutes",                 "int",     "Timeout",     "Ödeme timeout minimum"),
        Unconfigured( 4, "payment_timeout_max_minutes",                 "int",     "Timeout",     "Ödeme timeout maksimum"),
        Unconfigured( 5, "payment_timeout_default_minutes",             "int",     "Timeout",     "Ödeme timeout varsayılan"),
        Unconfigured( 6, "delivery_timeout_minutes",                    "int",     "Timeout",     "Satıcı teslimat penceresi — ödeme emanete girdikten sonra satıcının item'ı doğrudan alıcıya göndermesi için tanınan süre (02 §2.2 adım 6). Ölçülmemiş bir değerdir; launch'ta muhafazakâr YÜKSEK tutulur (DEPLOY_RUNBOOK §A #6)."),
        // WP12 (T83a/T45) — seeded with the 06 §3.17 documented default (0.75)
        // so it is no longer deploy-mandatory. Consumed two ways: the warning
        // notification job (TimeoutSchedulingService) schedules at ratio × window,
        // and the read-path timeout DTOs (07 §7.1/§7.5 WarningThresholdPercent)
        // surface ratio × 100. Admin-tunable open-(0,1) ratio (SystemSettingsValidator).
        Default     ( 7, "timeout_warning_ratio",                       "decimal", "Timeout",     "0.75",  "Uyarı gönderim oranı (ör: 0.75)"),
        Default     ( 8, "commission_rate",                             "decimal", "Commission",  "0.02",  "Komisyon oranı (%2)"),
        Unconfigured( 9, "min_transaction_amount",                      "decimal", "Limit",       "Minimum işlem tutarı"),
        Unconfigured(10, "max_transaction_amount",                      "decimal", "Limit",       "Maksimum işlem tutarı"),
        Unconfigured(11, "max_concurrent_transactions",                 "int",     "Limit",       "Eşzamanlı aktif işlem limiti"),
        Unconfigured(12, "new_account_transaction_limit",               "int",     "Limit",       "Yeni hesap işlem limiti"),
        Unconfigured(13, "new_account_period_days",                     "int",     "Limit",       "Kaç gün yeni hesap sayılır"),
        Unconfigured(14, "cancel_limit_count",                          "int",     "Limit",       "Belirli sürede izin verilen iptal sayısı"),
        Unconfigured(15, "cancel_limit_period_hours",                   "int",     "Limit",       "İptal limit periyodu"),
        Unconfigured(16, "cancel_cooldown_hours",                       "int",     "Limit",       "İptal sonrası cooldown süresi"),
        Default     (17, "gas_fee_protection_ratio",                    "decimal", "Commission",  "0.10",  "Gas fee koruma eşiği (%10)"),
        // WP4a — seeded wide (1.0 = %100) per 08 §7.3: deviation =
        // |quoted-market|/market is a ratio that legitimately exceeds 1, and a
        // wide threshold absorbs Steam single-source variance. Admin-tunable
        // (>0, NOT an open-(0,1) ratio — SystemSettingsValidator). The
        // PRICE_DEVIATION rule fires only when both this is configured AND
        // SteamMarket:Provider=steam-market supplies a live price.
        Default     (18, "price_deviation_threshold",                   "decimal", "Fraud",       "1.0",   "Piyasa fiyat sapma eşiği (oran; 1.0 = %100). |girilen−piyasa|/piyasa bu oranı aşarsa işlem FLAGGED. 08 §7.3 tek-kaynak varyansı için geniş tutulmasını önerir; >0 olmalı (open-(0,1) ratio değil)."),
        Unconfigured(19, "high_volume_amount_threshold",                "decimal", "Fraud",       "Yüksek hacim tutar eşiği"),
        Unconfigured(20, "high_volume_count_threshold",                 "int",     "Fraud",       "Yüksek hacim işlem sayısı eşiği"),
        Unconfigured(21, "high_volume_period_hours",                    "int",     "Fraud",       "Yüksek hacim kontrol periyodu"),
        Default     (22, "monitoring_post_cancel_24h_polling_seconds",  "int",     "Monitoring",  "30",    "İptal sonrası ilk 24 saat polling aralığı (saniye)"),
        Default     (23, "monitoring_post_cancel_7d_polling_seconds",   "int",     "Monitoring",  "300",   "1-7 gün arası polling aralığı (saniye)"),
        Default     (24, "monitoring_post_cancel_30d_polling_seconds",  "int",     "Monitoring",  "3600",  "7-30 gün arası polling aralığı (saniye)"),
        Default     (25, "monitoring_stop_after_days",                  "int",     "Monitoring",  "30",    "İzleme durdurma süresi (gün)"),
        Default     (26, "min_refund_threshold_ratio",                  "decimal", "Monitoring",  "2.0",   "Minimum iade eşiği — iade < gas fee × bu oran ise iade yapılmaz"),
        Default     (27, "open_link_enabled",                           "bool",    "Feature",     "false", "Açık link yöntemi aktif mi"),
        Unconfigured(28, "hot_wallet_limit",                            "decimal", "Wallet",      "Hot wallet maksimum bakiye limiti — aşıldığında admin alert (05 §3.3)"),
        // --- T30: Access control settings (02 §21.1, 03 §11a.1, §11a.2) ---
        Default     (29, "auth.banned_countries",                       "string",  "AccessControl", "IR,KP,CU,MM", "Geo-block — ISO-3166-1 alpha-2 ülke kodları CSV; 'NONE' hiçbir ülke engellenmemiş demektir. Admin tarafından yönetilir. Varsayılan IR,KP,CU,MM = FATF eylem çağrısı listesi (İran, Kuzey Kore, Myanmar) + Küba (proje sahibi kararı 2026-10-21, T169)."),
        Default     (30, "auth.min_steam_account_age_days",             "int",     "AccessControl", "30",   "Steam hesap minimum yaş eşiği (gün) — burner/fake hesap caydırıcı. Hesap yaşı bu değerden az ise giriş engellenir (02 §21.1, 03 §11a.2)."),
        // --- T34: Wallet address change cooldown (02 §12.3, 03 §9.2) ---
        Default     (31, "wallet.payout_address_cooldown_hours",        "int",     "Wallet",        "24",   "Satıcı ödeme adresi değişikliği sonrası cooldown süresi (saat). Cooldown süresince yeni işlem başlatma engellenir; mevcut CREATED davetler eski snapshot adresle devam eder (02 §12.3)."),
        Default     (32, "wallet.refund_address_cooldown_hours",        "int",     "Wallet",        "24",   "Alıcı iade adresi değişikliği sonrası cooldown süresi (saat). Cooldown süresince yeni işlem başlatma ve işlem kabul etme engellenir (02 §12.3)."),
        // --- T43: Reputation insufficient-data thresholds (02 §13, 06 §3.1) ---
        Default     (33, "reputation.min_account_age_days",             "int",     "Reputation",    "30",   "Yeni hesap koruması — hesap yaşı bu eşiğin altındaysa composite reputationScore null döner ('Yeni kullanıcı')."),
        Default     (34, "reputation.min_completed_transactions",       "int",     "Reputation",    "3",    "İstatistiksel anlamlılık — tamamlanmış işlem sayısı bu eşiğin altındaysa composite reputationScore null döner."),
        // --- T55: Dormant-account anomaly thresholds (02 §14.3, §14.4) ---
        Default     (35, "dormant_account_min_age_days",                "int",     "Fraud",         "30",   "Dormant kontrolü için minimum hesap yaşı (gün). Bu yaşın altında hesap 'yeni hesap' sayılır ve T39 yeni hesap limitleri uygulanır; bu eşiğin üzerinde 0 işlemli hesabın yüksek tutarlı denemesi ABNORMAL_BEHAVIOR ile flag'lenir (02 §14.3)."),
        Unconfigured(36, "dormant_account_value_threshold",             "decimal", "Fraud",                  "Dormant hesap için tek işlem tutar eşiği (USDT). Hiç işlem yapmamış hesabın bu tutarın üzerinde işlem denemesi otomatik flag tetikler. Admin tarafından risk profiline göre belirlenir."),
        // --- T56: Multi-account detection — known exchange/custodial address allowlist (02 §14.3, 03 §7.4) ---
        Default     (37, "multi_account.exchange_addresses",            "string",  "Fraud",         "NONE", "Çoklu hesap kontrolünde 'aynı gönderim adresi' destekleyici sinyalinden hariç tutulan bilinen exchange/custodial cüzdan adresleri (CSV). 'NONE' = hiç adres hariç değil. Adresler exact-match (case-sensitive) karşılaştırılır."),
        // --- T63a: Platform maintenance state (07 §10.2, 03 §11.1–§11.3) ---
        // String columns store the literal "NONE" as the inactive sentinel — the
        // /platform/maintenance contract emits it as JSON null. Cross-key invariant
        // (active=true ⇒ type≠NONE) is enforced by SystemSettingsValidator.
        Default     (38, "platform.maintenance.active",                 "bool",    "Platform",      "false","Platform/Steam/blockchain bakım veya kesinti aktif mi (07 §10.2). true iken type set edilmiş olmalı."),
        Default     (39, "platform.maintenance.type",                   "string",  "Platform",      "NONE", "Bakım/kesinti tipi: PLANNED_MAINTENANCE | PLATFORM_MAINTENANCE | STEAM_OUTAGE | BLOCKCHAIN_DEGRADATION | NONE (NONE = aktif değil, 07 §10.2)."),
        Default     (40, "platform.maintenance.message",                "string",  "Platform",      "NONE", "Kullanıcıya gösterilecek bilgilendirme mesajı. 'NONE' = mesaj yok (07 §10.2 maintenance banner)."),
        Default     (41, "platform.maintenance.planned_end",            "string",  "Platform",      "NONE", "Tahmini bitiş zamanı (ISO 8601 UTC, ör: '2026-03-16T18:00:00Z'). 'NONE' = bilinmiyor / aktif değil (07 §10.2)."),
        // --- T63b: Retention job ages + batch sizes (06 §1, §3.18, §3.19, §3.21, §6.1) ---
        // Age keys store the retention window in days; the cleanup jobs read them
        // at start of each run and fall back to a code constant if unconfigured.
        // Batch sizes cap per-iteration DELETE volume so a single sweep cannot
        // monopolise the connection or saturate the log file.
        Default     (42, "retention.outbox_message_days",               "int",     "Retention",     "30",   "Processed OutboxMessage retention süresi (gün, 06 §3.18). Status=PROCESSED ve ProcessedAt bu süreden eski kayıtlar OutboxRetentionCleanupJob tarafından toplu hard delete edilir."),
        Default     (43, "retention.processed_event_days",              "int",     "Retention",     "30",   "ProcessedEvent retention süresi (gün, 06 §3.19). ProcessedAt bu süreden eski kayıtlar — OutboxMessage temizlenmeden önce — toplu hard delete edilir. FK olmadığı için silme sırası uygulama seviyesinde garanti edilir."),
        Default     (44, "retention.external_idempotency_days",         "int",     "Retention",     "30",   "ExternalIdempotencyRecord retention süresi (gün, 06 §3.21). Status=completed ve CompletedAt bu süreden eski kayıtlar toplu hard delete edilir. in_progress ve failed kayıtlar lease/retry akışına bırakılır."),
        Default     (45, "retention.orphan_notification_days",          "int",     "Retention",     "365",  "Bağımsız bildirim (Notification, TransactionId IS NULL) retention süresi (gün, 06 §1, §6.1). CreatedAt bu süreden eski kayıtlar bağlı NotificationDelivery kayıtlarıyla birlikte (önce delivery, sonra notification) toplu hard delete edilir."),
        Default     (46, "retention.user_login_log_days",               "int",     "Retention",     "365",  "UserLoginLog retention süresi (gün, 06 §1, §6.1). CreatedAt bu süreden eski kayıtlar toplu hard delete edilir (soft-delete kontrolü dışındadır — retention IsDeleted flag'inden bağımsız çalışır)."),
        Default     (47, "retention.batch_size_outbox",                 "int",     "Retention",     "1000", "Outbox retention job'unun tek SELECT+DELETE iterasyonunda işleyebileceği maksimum kayıt sayısı. Job, eligible kayıt kalmayana kadar batch'leri tekrarlar."),
        Default     (48, "retention.batch_size_notification",           "int",     "Retention",     "500",  "Bağımsız bildirim retention job'unun tek iterasyonda işleyebileceği maksimum Notification sayısı. Bağlı NotificationDelivery kayıtları aynı iterasyon içinde silinir."),
        Default     (49, "retention.batch_size_user_login_log",         "int",     "Retention",     "1000", "UserLoginLog retention job'unun tek iterasyonda işleyebileceği maksimum kayıt sayısı."),
        // --- T72: Blockchain amount validation — refund gas fee estimate (08 §3.4, 02 §4.4, 09 §14.4) ---
        // Since Prova-GasFeeChargedIsFixedGuess (2026-09-02) the charged value comes from
        // the sidecar's pre-send estimate (triggerconstantcontract + resource/price probes,
        // ChargedGasFeeResolver); this setting is only the FALLBACK when that estimate is
        // unavailable, and still feeds the 2× minimum-refund threshold in that case.
        Default     (50, "blockchain.refund_gas_fee_estimate_usdt",     "decimal", "Monitoring",    "2.80", "İade gas fee FALLBACK değeri (USDT). Normalde kesinti sidecar'ın gönderim öncesi tahmininden gelir: T169a'dan beri platformun iade için gönderdiği TRX'in tamamı (hesap açma + %10 paylı yakma takviyesi + takviyenin bandı; 02 §4.7). Tahmin alınamazsa son ölçülen tahminle bu değerin küçüğü kesilir (T160b) ve en düşük iade eşiği bu tutarla hesaplanır. 2,80 = yeni depozitten, USDT tutan alıcıya iadenin ana ağ maliyeti (8,44 TRX × 0,3313; T169a, öneriyle kaydedildi — ⚠ PARA)."),
        // --- T73: Outbound transfer dispatcher retry intervals (08 §3.3, 05 §3.3, 11 T73) ---
        // CSV (dakika) — sıralı; her transient failure'da `RetryCount` artırılır ve bu listenin
        // RetryCount'inci elemanı `NextAttemptAt`'a eklenir. Liste tükendiğinde transfer FAILED
        // edilir ve TransferDispatchFailedEvent yayınlanır. Default "1,5,15" = 3 deneme
        // exponential backoff (1dk, 5dk, 15dk). Admin tarafından değiştirilebilir.
        Default     (51, "blockchain.transfer_retry_intervals_minutes",  "string",  "Monitoring",    "1,5,15", "Outbound transfer (payout/refund/sweep) retry aralıkları (dakika, CSV). Her transient failure NextAttemptAt'i listedeki sıradaki değerle ileriye iter; liste bittiğinde transfer FAILED + admin alert. Default '1,5,15' = T73 plan'ı."),
        // --- T74: Sweep / refund TRX fallback (08 §3.3, 11 T74) ---
        // Stored as a SUN string (1 TRX = 1_000_000 SUN). Sidecar reads the matching env var
        // (SWEEP_TRX_FALLBACK_SUN) at startup; this row gives admin visibility — runtime
        // propagation from backend to sidecar is a T-future task (see T74 K1).
        // Index 52 (blockchain.sweep_energy_delegation_sun) was REMOVED 2026-09-16: the hybrid
        // energy decision made the delegated amount a per-transfer computation
        // (sidecar DelegationPlanner), so a fixed amount no longer exists to configure. Do not
        // reuse the index — the seed Id is derived from it.
        Default     (53, "blockchain.sweep_trx_fallback_sun",            "string",  "Monitoring",    "15000000",  "Depozit kaynak planı hiç hesaplanamazsa (zincir probu arızası) depozite gönderilen sabit TRX tutarı (SUN). Default 15 TRX = en pahalı TRC-20 transfer 13,03 TRX + bandı 0,35 TRX (08 §3.3). Kilidin yetmediği transfer bu ayarı kullanmaz; yakacağı TRX'i transfer başına hesaplar."),
        // --- T76: Blockchain reconciliation job (05 §3.3) ---
        // Daily on-chain vs ledger reconciliation. Cron default is 03:00 UTC
        // (admin-tunable, host restart required to re-register). The hot and
        // cold wallet addresses used to live here (indices 55/56, now free and
        // not to be reused): they became deployment configuration in the
        // 2026-09-16 custody round because a MANAGE_SETTINGS admin could
        // rewrite them and redirect real money — see
        // IPlatformWalletAddressProvider.
        Default     (54, "reconciliation.schedule_cron",                 "string",  "Monitoring",    "0 3 * * *", "Reconciliation job cron ifadesi (05 §3.3). Default '0 3 * * *' (03:00 UTC günlük). Değiştirildikten sonra host restart gerekir (admin runtime override T96 devir)."),
        // --- T77: Hot wallet monitoring job (05 §3.3) ---
        // Periodic hot wallet balance monitor (independent of the daily
        // reconciliation pass). Default 15 dakika — operationally adequate
        // without burning TronGrid quota; admin-tunable. TRX minimum is
        // 100 TRX (~50 stablecoin transfers' worth of gas headroom); below
        // that threshold a SECURITY_EVENT audit + admin SignalR alert fires.
        Default     (57, "hot_wallet.monitor_cron",                       "string",  "Monitoring",    "*/15 * * * *", "Hot wallet bakiye monitor job'unun cron ifadesi (T77 — 05 §3.3). Default '*/15 * * * *' (her 15 dakikada bir). Değiştirildikten sonra host restart gerekir (admin runtime override T96 devir)."),
        Default     (58, "hot_wallet.trx_balance_minimum",                "decimal", "Wallet",        "1500",         "Hot wallet TRX bakiye alt eşiği (TRX, gas için). Bu değerin altına düşerse HOT_WALLET_THRESHOLD_BREACHED audit + admin SignalR alert fırlar (T77 — 05 §3.3). 1500 TRX ≈ günde 10 TRON satışında 7 günlük yakma payı (satış başı ~22 TRX; T169, öneriyle kaydedildi — ⚠)."),
        // --- WP1: Seller-payout gas fee estimate (02 §4.7, 09 §14.4, 04 §7.3) ---
        // Separate from blockchain.refund_gas_fee_estimate_usdt because the
        // seller-send gas is the quantity the protection split measures against
        // the commission threshold (04 §7.3 worked example uses 0.50). Fed to
        // CalculateSellerPayout when SellerPayoutQueueJob enqueues the
        // SELLER_PAYOUT row. Since Prova-GasFeeChargedIsFixedGuess (2026-09-02)
        // the split input comes from the sidecar's pre-send estimate; this
        // setting is only the FALLBACK when that estimate is unavailable.
        Default     (59, "blockchain.payout_gas_fee_estimate_usdt",       "decimal", "Commission",    "2.25",         "Satıcı payout gas fee FALLBACK değeri (USDT). Normalde gas-fee koruma split'inin (02 §4.7) girdisi sidecar'ın gönderim öncesi zincir tahmininden gelir (Prova-GasFeeChargedIsFixedGuess, 2026-09-02); tahmin alınamazsa SellerPayoutQueueJob bu değeri kullanır: gasFee komisyon×%10 eşiğini aşarsa aşan kısım satıcının alacağından düşülür (04 §7.3 örneği: 0.50 → satıcıdan 0.30)."),
        // --- T125: Delivery evidence launch gate (02 §9.2, DEPLOY_RUNBOOK §H) ---
        // Seeded FALSE and deliberately not env-bootstrappable (Default(...) ⇒
        // IsConfigured = true, which SettingsBootstrapService never overrides):
        // the switch may only be flipped from the admin UI, by a person who has
        // read the captured evidence. T122 could not measure delivery latency,
        // assetid rotation or Item Certificate persistence without a real trade
        // (runbook §7), so until those rows exist the inventory inference is
        // recorded and surfaced but does not release money on its own.
        Default     (60, "delivery.inventory_evidence_auto_release_enabled", "bool", "Delivery",     "false",        "Envanter kanıtına dayalı OTOMATİK teslimat onayı açık mı (02 §9.2 launch kapısı). false iken `SELLER_ASSET_GONE ∧ INVENTORY_DELTA` kanıtı kayda geçer ve ekranda görünür ama parayı tek başına serbest bırakmaz — insan incelemesi gerekir. Alıcının kendi 'teslim aldım' onayı bu kapıdan ETKİLENMEZ. İlk N gerçek teslimatın kanıtı (DeliveryEvidenceCaptures) incelendikten sonra true yapılır (DEPLOY_RUNBOOK §H)."),
        // --- T129: Settlement window + trade-reversal guard (02 §4.5.1, 03 §2.4) ---
        // The wait and the check are one mechanism: waiting alone protects
        // nothing, the END-OF-WINDOW re-read is what closes the reversal path.
        // The window default is 8 days = Steam's 7-day reversal window + 1 day
        // margin; the validator floors it at 7 because a shorter window would
        // let the seller reverse the trade AFTER being paid (02 §16.2).
        // T172g (owner decision S3/K3, 2026-12-08): 8 → 7. The margin day no
        // longer protects anything — the trace settlement waits for the item
        // to leave the buyer's trade-protected context and be seen twice in
        // context 2; the window only says when that reading starts.
        Default     (61, "payout_settlement_days",                        "int",  "Settlement",   "7",            "Mutabakat penceresi (gün) — teslimat doğrulandıktan sonra eşyanın izinin sık okunmaya başlandığı an (02 §4.5.1, T172g). `PayoutEligibleAt = teslim anı + bu değer`; bu andan itibaren alıcının teklif listesi okunur ve eşya korumasız bağlamda (2) iki ayrı okumada görülünce ödeme kuyruğa girebilir (ödeme onay kapısı ayrıca). Steam'in 7 günlük takas korumasını kapsamalıdır — 7'nin altına ayarlanamaz (02 §16.2)."),
        Default     (62, "settlement.unreadable_escalation_hours",        "int",  "Settlement",   "48",           "Mutabakat sonu kontrolü envanter okunamadığı için sonuca varamadığında, kaç saat sonra admin'e eskale edileceği (03 §2.4 adım 2 üçüncü dal). Eşiğe kadar kontrol her turda tekrarlanır; eşik aşılınca admin bildirimi gider ve işlem insan incelemesine düşer. Ödeme her iki durumda da parkta kalır — eşik yalnızca 'ne zaman insana sorulur' sorusunu yanıtlar, ödemeyi serbest bırakmaz."),
        Default     (63, "settlement.reversal_auto_refund_enabled",       "bool", "Settlement",   "false",        "Geri alma tespitinde OTOMATİK iade açık mı (T129 launch kapısı, T125 kapısının ikizi). false iken imza kayda geçer ve admin'e eskale edilir, para hareket etmez; kararı admin verir — satıcı lehine AD32 clear-settlement, alıcı lehine dispute üzerinden AD29. İki kol AYNI sonucu üretmez: DeliveryReversedAt'i yalnız otomatik dal yazar, itibar paydası ve fraud flag yalnız orada oluşur. true iken imza delivery_reversed tetikler. Gerçek geri alma ölçülene kadar (T122 §7) kapalı kalır."),
        // --- Gas fee tavani (2026-09-04, gas fee turu) ---
        // Runtime tahmin bir zincir probunu CANLI kurla carpiyor; tek bir bozuk
        // kotasyon, birim kaymasi ya da yanlis okunan ondalik, kullanicinin KENDI
        // parasindan sinirsiz bir kesintiye donusebilirdi ve asagi akista bunu
        // sorgulayan hicbir kapi yoktu. Tahmin bu tavani asarsa KIRPILMAZ —
        // kirpilmis bir rakam yanlis ama makul gorunur; tahmin reddedilir,
        // statik fallback kesilir ve hata loglanir (GasFeeSource.EstimateRejected).
        Default     (64, "blockchain.max_charged_gas_fee_usdt",           "decimal", "Monitoring",   "10.0",         "Kullanicidan kesilebilecek gas fee ust siniri (USDT). Runtime tahmin bu degeri asarsa tahmin REDDEDILIR (kirpilmaz) ve statik fallback kesilir; admin logu duser. Gercek bir mainnet TRC-20 gonderimi ~6,4 TRX (~2 USDT) yaktigi icin varsayilan 10.0 saglikli hicbir tahmini tetiklemez — bozuk bir tahmini yakalamak icindir. 0 = tavan kapali."),

        // --- Teslim etmeme yaptırımı (2026-09-16, P2P-NonDeliveryAbuseWindow) ---
        // 02 §14.2: eşiği aşan ilk tekrarda ABNORMAL_BEHAVIOR flag'i, sonraki
        // tekrarda otomatik askı; 02 §16.2 "Teslimat ihlali eşikleri". Varsayılanlar
        // proje sahibi kararı (30 gün · 2. olayda flag · 3. olayda askı). Seed'li,
        // çünkü kural bir varsayılanla çalışmak üzere onaylandı; herhangi biri 0
        // ya da okunamaz olursa kural devre dışı kalır (sessizce askı üretmez).
        Default     (65, "non_delivery_window_days",                      "int",     "Fraud",        "30",           "Teslim etmeme yaptırımının yuvarlanan penceresi (gün) — 02 §14.2. Sayılan olaylar: ödeme alındıktan sonra teslimat süresinin dolması, ödeme sonrası satıcı iptali, teslimattan sonra geri alma (DeliveryReversedAt). Admin kararıyla serbest bırakılan ve alıcının Steam hesabı yüzünden dolan süreler sayılmaz. 0 = kural kapalı."),
        Default     (66, "non_delivery_flag_count",                       "int",     "Fraud",        "2",            "Pencere içindeki kaçıncı teslim etmeme olayında satıcı hesabına ABNORMAL_BEHAVIOR flag'i (pattern NON_DELIVERY_REPEAT) yazılacağı — 02 §14.2 'eşiği aşan ilk tekrar'. Hesap flag'i yeni işlem açmayı engeller; açık işlemler dondurulmaz (02 §14.0 cascade yalnız yaptırım listesi / hesap ele geçirme içindir). 0 = kural kapalı."),
        Default     (67, "non_delivery_suspend_count",                    "int",     "Fraud",        "3",            "Pencere içindeki kaçıncı teslim etmeme olayında satıcı hesabının OTOMATİK askıya alınacağı — 02 §14.2 'sonraki tekrar'. Askı süresizdir, admin incelemesiyle kalkar; giriş engellenmez, para hareketi yolları kapanır. Askı yalnız YENİ bir olayla tetiklenir: admin askıyı kaldırdıktan sonra pencere hâlâ eşiğin üstündeyse, başka bir işlemin tamamlanması askıyı geri getirmez. 0 = kural kapalı."),

        // --- T148: Ethereum per-network payment parameters (05 §3.3a, 06 §1.4 "Ayarlar") ---
        // TRON keeps its unprefixed keys (rows 50/53/58/59/64) so admin-tuned
        // values survive; Ethereum gets its own rows under the
        // blockchain.ethereum.* prefix (BlockchainNetworkSettingKeys). Values are
        // the T142 measurements (öneriyle kaydedildi — ⚠). Their consumers land
        // with T149 (fee cap, wait alarm, fallbacks), T153 (fuel wallet) and T158
        // (balance and finality alarms); the rows exist now so the per-network
        // contract and the admin catalogue are complete before the Ethereum
        // service does. The hot/cold addresses are env-sourced catalogue entries,
        // not rows (05 §3.3 "Platform adresleri").
        Default     (68, "blockchain.ethereum.refund_gas_fee_estimate_usdt",  "decimal", "Monitoring",   "0.20",         "Ethereum iade gas fee FALLBACK değeri (USDT) — runtime tahmin alınamazsa kesilir ve en düşük iade eşiğinin girdisi olur. Varsayılan 0,20: en pahalı iadeyi (88.201 gas) 0,92 gwei'ye kadar karşılar; daha pahalı günde farkı platform öder (T169, öneriyle kaydedildi — ⚠). TRON'un karşılığı blockchain.refund_gas_fee_estimate_usdt."),
        Default     (69, "blockchain.ethereum.payout_gas_fee_estimate_usdt",  "decimal", "Commission",   "0.50",         "Ethereum satıcı payout gas fee FALLBACK değeri (USDT) — runtime tahmin alınamazsa kullanılır. Ethereum'da payout ücretini platform tavana kadar üstlenir (08 §3.7.7, T149). TRON'un karşılığı blockchain.payout_gas_fee_estimate_usdt."),
        Default     (70, "blockchain.ethereum.max_charged_gas_fee_usdt",      "decimal", "Monitoring",   "10.0",         "Ethereum'da kullanıcıdan kesilebilecek gas fee üst sınırı (USDT). Runtime tahmin bu değeri aşarsa REDDEDİLİR (kırpılmaz) ve fallback kesilir. 10,0 son 30 günün en pahalı bloğunda bile (38,7 gwei) bir iade yakıtını (~7,8 $) geçirir; çöküş günlerinde tavanı aşan tahmin reddedilir (T142 ölçümü, T149 gözden geçirir)."),
        Default     (71, "blockchain.ethereum.fee_cap_usd_per_transfer",      "decimal", "Commission",   "0.50",         "Ethereum'da platformun üstlendiği ağ ücreti tavanı (USD, gönderim başına): sweep işlemi (yakıt + sweep) ve payout için ayrı ayrı; satış başı en çok 1,00 $. Tavanın üstünde sweep/payout bekler, iade beklemez (08 §3.7.7; T142 ölçümü — 30 günün p99'u satış başı 1,73 $, tavanın üstünde geçen süre %3,1)."),
        Default     (72, "blockchain.ethereum.fee_cap_wait_alarm_minutes",    "int",     "Monitoring",   "180",          "Ethereum'da ücret tavanı yüzünden KESİNTİSİZ bekleyen sweep ya da payout bu süreyi (dakika) aşarsa admin alarmı. Varsayılan 180 = 3 saat (T142: son 30 günün en uzun beklemesi 2,06 sa, 2025-10-10 çöküşünde 6,45 sa; 08 §3.7.7)."),
        Default     (73, "blockchain.ethereum.finality_stall_alarm_minutes",  "int",     "Monitoring",   "30",           "Ethereum'da son finalized bloğun zaman damgası bu süreden (dakika) eskiyse alarm — yeni ödeme kabul edilemiyordur (08 §3.7.8). Olağan gecikme 12,8–18,8 dk ölçüldü (T142)."),
        Default     (74, "blockchain.ethereum.hot_wallet_eth_balance_minimum","decimal", "Wallet",       "0.06",         "Ethereum sıcak cüzdanının ETH bakiye alt eşiği (ETH). Payout, sweep sonrası iade ve soğuk aktarımın gas'ını sıcak cüzdan kendi ETH'siyle öder; altına düşerse admin alarmı (08 §3.7.5). 0,06 = 7 gün × 20 payout × 0,000211 ETH + bir çöküş günü iadesi (T142)."),
        Default     (75, "blockchain.ethereum.fuel_wallet_eth_balance_minimum","decimal","Wallet",       "0.06",         "Ethereum yakıt cüzdanının ETH bakiye alt eşiği (ETH). Yakıt cüzdanı depozitlere gas için ETH gönderir; altına düşerse admin alarmı (08 §3.7.5). 0,06 = 7 günlük en yoğun sweep yakıtı (0,030 ETH) + bir çöküş günü iade yakıtı (0,031 ETH) (T142)."),

        // --- T149: network fee policy (11 §F8 K4/K8, 02 §4.6–§5, 08 §3.1a) ---
        // TRON's buyer-paid network fee line: the sweep cost the blockchain
        // service estimates at acceptance (activation + burn top-up with its
        // 10% margin + the top-up's Bandwidth), times the TRX price, times
        // (1 + buffer), rounded UP to the cent. The fallback is written when
        // that estimate is unavailable — acceptance never waits on it. The line
        // is fixed once and never corrected (öneriyle kaydedildi — ⚠). TRON's
        // minimum-refund multiplier keeps its unprefixed key (row 26);
        // Ethereum gets its own.
        Default     (76, "blockchain.tron.network_fee_buffer_ratio",     "decimal", "Commission",   "0.007",        "TRON ağ ücreti satırı — sweep'e kadar (~8 gün) TRX fiyat oynamasına karşı tampon oranı (11 §F8 K8). Satır = YUKARI_2_HANE(sweep maliyeti TRX × canlı TRX/USDT × (1 + bu oran)). 0,007 = 02 §5 örneği (8,44 TRX × 0,34 × 1,007 = 2,8901 → 2,90). 0 ≤ değer < 1."),
        Default     (77, "blockchain.tron.network_fee_fallback_usdt",    "decimal", "Commission",   "3.00",         "TRON ağ ücreti satırı YEDEĞİ (USDT) — kabul anında sweep tahmini alınamazsa (servis/zincir/kur erişilemez ya da tahmin blockchain.max_charged_gas_fee_usdt'yi aşar) satıra bu değer yazılır; kabul tahmine bloke olmaz. Satır sonradan düzeltilmez (08 §3.1a)."),
        Default     (78, "blockchain.ethereum.min_refund_threshold_ratio", "decimal", "Monitoring", "2.0",          "Ethereum minimum iade eşiği — net iade < gas fee × bu oran ise iade yapılmaz, admin uyarısı (02 §4.6). Canlı tahmin kullandığı için Ethereum'da yalnız tozu engeller. TRON'un karşılığı min_refund_threshold_ratio."),

        // --- T169: owner decisions 2026-10-21 ---
        // TRON per-network minimum price: below it a listing may not accept
        // TRON and a buyer may not pay on TRON (NETWORK_MIN_AMOUNT_NOT_MET) —
        // TRON's network fee would eat too much of a cheap sale. Ethereum has
        // no such row (BlockchainNetworkSettingKeys.Ethereum → null).
        Default     (79, "blockchain.tron.min_transaction_amount_usdt",  "decimal", "Limit",        "50",           "TRON için en düşük satış tutarı (USDT). Fiyatı bunun altındaki ilan TRON'u kabul edemez ve alıcı TRON'da ödeyemez (422 NETWORK_MIN_AMOUNT_NOT_MET); ilan sihirbazı ve kabul formu TRON'u devre dışı gösterir. 50 = proje sahibi kararı 2026-10-21 (T169): 50 $'ın altında TRON ağ ücreti satıcının %9'unu aşar."),
        // Payout/refund launch gate (T169, T175 "otomatik ödeme kapıları kapalı
        // başlıyor"). Seeded FALSE and deliberately not env-bootstrappable
        // (Default(...) ⇒ IsConfigured = true, which SettingsBootstrapService
        // never overrides), like the T125/T129 gates: only an admin can open
        // it, from the admin UI. While false every SELLER_PAYOUT and *_REFUND
        // row waits for an admin approval (OutgoingTransferDispatchJob skips
        // rows without ApprovedAt); SWEEP is internal and never waits.
        Default     (80, "outbound.auto_send_enabled",                    "bool",    "Settlement",   "false",        "Satıcı ödemeleri ve alıcı iadeleri OTOMATİK gönderilsin mi (T169 / T175 açılış kapısı). false iken her SELLER_PAYOUT ve *_REFUND satırı admin onayı bekler (AD40/AD41 — cüzdan ekranı, AuditLog OUTBOUND_TRANSFER_APPROVED); sweep (depozit → sıcak cüzdan) beklemez. Test boyunca kapalı (proje sahibi kararı 2026-10-21); ilk en az 5 gerçek teslimat elle incelendikten sonra açılır (11 T175)."),

        // --- T169a: deposit refund daily limit (proje sahibi kararı 2026-10-21) ---
        // Per network: the refunds that leave a DEPOSIT address (on both
        // networks not a buyer refund after the sweep, T220) may send at most this much in any 24 hours.
        // A refund that would cross it waits PENDING (no retry spent, never
        // FAILED), raises an alarm and goes out when the window has room again
        // or an admin releases it (AD42). Seeded configured (Default) — an
        // admin can change it, the env cannot hydrate it.
        Default     (81, "blockchain.tron.deposit_refund_daily_limit_usdt",     "decimal", "Limit",   "100",          "TRON'da depozit adreslerinden yapılan iadelerin herhangi bir 24 saatte gönderebileceği en çok tutar (USDT). Aşacak iade beklemede kalır (FAILED olmaz, deneme hakkı harcanmaz), admin'e alarm gider; pencerede yer açılınca ya da admin AD42 ile serbest bırakınca gider. Sıcak cüzdandan çıkan iadeler sayılmaz. 100 = proje sahibi kararı 2026-10-21 (T169a)."),
        Default     (82, "blockchain.ethereum.deposit_refund_daily_limit_usdt", "decimal", "Limit",   "100",          "Ethereum'da depozit adreslerinden (sweep'ten önce) yapılan iadelerin herhangi bir 24 saatte gönderebileceği en çok tutar (USDT). Aşacak iade beklemede kalır (FAILED olmaz, deneme hakkı harcanmaz), admin'e alarm gider; pencerede yer açılınca ya da admin AD42 ile serbest bırakınca gider. Sweep sonrası sıcak cüzdandan çıkan iadeler sayılmaz. 100 = proje sahibi kararı 2026-10-21 (T169a)."),

        // T172a — the dispatcher's stop switch (DEPLOY_RUNBOOK §N.8). Seeded
        // FALSE (normal operation) and, like the gates above, not
        // env-bootstrappable: an operator turns it on by SQL before the backend
        // starts after a restore, or from the admin UI (audited).
        // T172g — trace settlement (02 §4.5.1): the item is verified once it is
        // seen in the buyer's ordinary context (2) twice, the sightings at
        // least ten minutes apart (T172r, 60 before); outside its fast window a
        // row is re-read every 15 minutes; still in the
        // trade-protected context (16) 48 hours after the window opened → admin.
        Default     (84, "settlement.unprotected_second_sighting_minutes", "int",    "Settlement",   "10",           "Mutabakatta eşyanın izi alıcının korumasız bağlamında (2) iki AYRI okumada görülmeli; iki görüş arasındaki en kısa süre (dakika, T172g; T172r: 60 → 10). Tek bayat/aykırı okumaya ve sınırdan hemen önce başlatılmış bir geri almanın görünüme gecikmeli yansımasına karşı. Anormal bir okumanın admin'e gitmesi için de aynı süre geçmiş olmalı. 0 ya da geçersiz değer varsayılana (10) düşer — asla 'tek görüş yeter'e değil."),
        Default     (85, "settlement.trace_read_interval_minutes",        "int",     "Settlement",   "15",           "Mutabakat penceresindeki bir işlemin alıcının teklif listesinin kaç dakikada bir yeniden okunacağı (T172g). Yalnız sık okuma penceresi (PayoutEligibleAt − 10 dk ile + 2 sa arası, 20 sn'de bir; T172r) dışında geçerlidir. Her okuma platform hesabının hız sınırlı kuyruğundan (08 §2.6) iki istek harcar."),
        Default     (86, "settlement.protection_overdue_hours",           "int",     "Settlement",   "48",           "Mutabakat PayoutEligibleAt'ten bu kadar saat sonra hâlâ doğrulanmadıysa admin'e bir kez eskale edilir (SETTLEMENT_PROTECTION_OVERDUE, T172g) — nedeni ne olursa olsun: eşya hâlâ korumalı bağlamda (16), iki görüş tamamlanmadı ya da anormal ve temiz okumalar dönüşümlü. Ödeme parkta kalır; okunamama eşiği ayrıdır."),

        // T172s — admin monitoring: how long site visits are kept and the most
        // steps recorded per UTC day.
        Default     (87, "retention.visit_days",                         "int",     "Retention",    "180",          "Site ziyaretlerinin (Visit ve adımları VisitEvent) saklama süresi (gün, 06 §3.28, §6.1). Başlangıcı bu süreden eski ziyaretler gece işiyle adımlarıyla birlikte kalıcı silinir (T172s)."),
        Default     (88, "monitoring.visit_event_daily_cap",             "int",     "Monitoring",   "500000",       "Bir UTC gününde kaydedilecek en çok ziyaret adımı (06 §3.29). Aşılınca o gün yeni adım yazılmaz ve bir kez uyarı loglanır; site etkilenmez (T172s)."),

        Default     (83, "outbound.dispatch_paused",                     "bool",    "Settlement",   "false",        "Giden transfer gönderimi DURDURULSUN mu (T172a — DEPLOY_RUNBOOK §N.8). true iken gönderim işi HİÇBİR satırı göndermez (ödeme, iade, sweep, her ağ): satır PENDING kalır, deneme hakkı harcanmaz, FAILED olmaz; onay işi ve izleme sürer. Geri yüklemeden sonra imza servisleri kapatma aracının (AD33–AD37) zincir okuması için açıkken kullanılır. Normalde false."),

        // T182 — the marketplace (06 §9.7, seed indices 89–132). Defaults and
        // limits live in one table, MarketplaceSettings.
        .. MarketplaceSettings.All.Select(d =>
            Default(d.SeedIndex, d.Key, d.DataType, MarketplaceSettings.StorageCategory, d.DefaultValue, d.Description)),
    ];

    private static SystemSetting Unconfigured(
        int index,
        string key,
        string dataType,
        string category,
        string description) => new()
        {
            Id = IdFor(index),
            Key = key,
            Value = null,
            IsConfigured = false,
            DataType = dataType,
            Category = category,
            Description = description,
            CreatedAt = SeedConstants.SeedAnchorUtc,
            UpdatedAt = SeedConstants.SeedAnchorUtc,
            RowVersion = SeedConstants.SeedRowVersion,
        };

    private static SystemSetting Default(
        int index,
        string key,
        string dataType,
        string category,
        string value,
        string description) => new()
        {
            Id = IdFor(index),
            Key = key,
            Value = value,
            IsConfigured = true,
            DataType = dataType,
            Category = category,
            Description = description,
            CreatedAt = SeedConstants.SeedAnchorUtc,
            UpdatedAt = SeedConstants.SeedAnchorUtc,
            RowVersion = SeedConstants.SeedRowVersion,
        };
}
