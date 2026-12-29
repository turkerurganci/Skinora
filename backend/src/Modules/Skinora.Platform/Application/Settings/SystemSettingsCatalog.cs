namespace Skinora.Platform.Application.Settings;

/// <summary>
/// Per-key presentation metadata for the 07 §9.8 <c>GET /admin/settings</c>
/// response. Augments the storage-side <see cref="Skinora.Platform.Domain.Entities.SystemSetting"/>
/// (which only carries Key/Value/DataType/Category/Description) with the
/// label, unit and lowercase API category dialect documented by the contract.
/// </summary>
/// <remarks>
/// <para>
/// The DB <c>Category</c> column is intentionally coarser than the API
/// category set (e.g. several "Limit" rows split into <c>transaction_limits</c>,
/// <c>cancel_rules</c> and <c>new_account</c> in 07 §9.8). The catalog is the
/// single source of truth for response shaping; the DB column stays as a
/// simple index target (see <c>IX_SystemSettings_Category</c>).
/// </para>
/// <para>
/// Keys not present here are omitted from the GET response — every seed key
/// must have an entry. <see cref="SystemSettingsCatalogTests"/> enforces 1:1
/// coverage against <see cref="Skinora.Platform.Infrastructure.Persistence.SystemSettingSeed"/>.
/// </para>
/// </remarks>
public static class SystemSettingsCatalog
{
    /// <summary>API valueType per 07 §9.8 — numeric for int/decimal.</summary>
    public const string ValueTypeNumber = "number";
    public const string ValueTypeBoolean = "boolean";
    public const string ValueTypeString = "string";

    /// <summary>
    /// The platforms own wallet addresses. They are listed here so the admin
    /// panel still shows what the deployment is pointed at, but they are
    /// <see cref="SystemSettingMetadata.EnvSourced"/>: their value comes from
    /// the same environment variables the signer pins itself to and the update
    /// endpoint refuses to write them (05 §3.3, owner decision 2026-09-16).
    /// </summary>
    public const string HotWalletAddressKey = "reconciliation.hot_wallet_address";
    public const string ColdWalletAddressKey = "reconciliation.cold_wallet_address";

    /// <summary>
    /// Ethereum's own pair (T148 — 05 §3.3a: every network has its own hot and
    /// cold wallet). Same rule as the TRON keys above: listed so the panel
    /// shows where the deployment points, read from
    /// <c>ETHEREUM_HOT_WALLET_ADDRESS</c> / <c>ETHEREUM_COLD_WALLET_ADDRESS</c>,
    /// never writable.
    /// </summary>
    public const string EthereumHotWalletAddressKey = "blockchain.ethereum.hot_wallet_address";
    public const string EthereumColdWalletAddressKey = "blockchain.ethereum.cold_wallet_address";

    private static readonly Dictionary<string, SystemSettingMetadata> _byKey =
        BuildCatalog().ToDictionary(m => m.Key, StringComparer.Ordinal);

    /// <summary>All catalog entries, in 06 §3.17 row order (mirrors seed order).</summary>
    public static IReadOnlyList<SystemSettingMetadata> All { get; } = BuildCatalog();

    public static SystemSettingMetadata? TryGet(string key) =>
        _byKey.TryGetValue(key, out var entry) ? entry : null;

    public static bool Contains(string key) => _byKey.ContainsKey(key);

    /// <summary>Map storage <c>DataType</c> ('int','decimal','bool','string') to 07 §9.8 valueType.</summary>
    public static string ValueTypeFor(string dataType) => dataType switch
    {
        "int" or "decimal" => ValueTypeNumber,
        "bool" => ValueTypeBoolean,
        "string" => ValueTypeString,
        _ => ValueTypeString,
    };

    private static List<SystemSettingMetadata> BuildCatalog() =>
    [
        // --- Timeout (06 §3.17 / 02 §16.2 timeout süreleri) ---
        new("accept_timeout_minutes",                     "timeout",              "Alıcı kabul timeout süresi",                                "dakika"),
        // T123 — renamed from trade_offer_seller_timeout_minutes /
        // trade_offer_buyer_timeout_minutes. v3.0 creates no trade offer at all
        // (03 §2.3 note), and the old names pointed at the wrong party: the
        // second box manages the SELLER's delivery window (02 §3.1, T119).
        new("seller_confirm_timeout_minutes",             "timeout",              "Satıcı hazırlık onayı penceresi",                           "dakika"),
        new("payment_timeout_min_minutes",                "timeout",              "Ödeme timeout minimum",                                     "dakika"),
        new("payment_timeout_max_minutes",                "timeout",              "Ödeme timeout maksimum",                                    "dakika"),
        new("payment_timeout_default_minutes",            "timeout",              "Ödeme timeout varsayılan",                                  "dakika"),
        new("delivery_timeout_minutes",                   "timeout",              "Satıcı teslimat penceresi",                                 "dakika"),
        new("timeout_warning_ratio",                      "timeout",              "Timeout uyarı gönderim oranı",                              "oran"),

        // --- Commission ---
        new("commission_rate",                            "commission",           "Komisyon oranı",                                            "oran"),
        new("gas_fee_protection_ratio",                   "gas_fee",              "Gas fee koruma eşiği",                                      "oran"),

        // --- Transaction limits + new account + cancel rules ---
        new("min_transaction_amount",                     "transaction_limits",   "Minimum işlem tutarı",                                      "USDT"),
        new("max_transaction_amount",                     "transaction_limits",   "Maksimum işlem tutarı",                                     "USDT"),
        new("max_concurrent_transactions",                "transaction_limits",   "Eşzamanlı aktif işlem limiti",                              "adet"),
        new("new_account_transaction_limit",              "new_account",          "Yeni hesap işlem limiti",                                   "adet"),
        new("new_account_period_days",                    "new_account",          "Yeni hesap kabul edilme süresi",                            "gün"),
        new("cancel_limit_count",                         "cancel_rules",         "İptal limiti — periyot içinde izin verilen iptal sayısı",   "adet"),
        new("cancel_limit_period_hours",                  "cancel_rules",         "İptal limit periyodu",                                      "saat"),
        new("cancel_cooldown_hours",                      "cancel_rules",         "İptal sonrası cooldown süresi",                             "saat"),

        // --- Fraud detection (price + high-volume + dormant anomaly T55) ---
        new("price_deviation_threshold",                  "fraud_detection",      "Piyasa fiyatı sapma eşiği",                                 "oran"),
        new("high_volume_amount_threshold",               "fraud_detection",      "Yüksek hacim tutar eşiği",                                  "USDT"),
        new("high_volume_count_threshold",                "fraud_detection",      "Yüksek hacim işlem sayısı eşiği",                           "adet"),
        new("high_volume_period_hours",                   "fraud_detection",      "Yüksek hacim kontrol periyodu",                             "saat"),
        new("dormant_account_min_age_days",               "fraud_detection",      "Dormant hesap minimum yaş eşiği",                           "gün"),
        new("dormant_account_value_threshold",            "fraud_detection",      "Dormant hesap işlem tutar eşiği",                           "USDT"),
        new("multi_account.exchange_addresses",           "fraud_detection",      "Bilinen exchange/custodial adres listesi (CSV; NONE = yok)", null),
        new("non_delivery_window_days",                   "fraud_detection",      "Teslim etmeme yaptırımı — sayım penceresi",                 "gün"),
        new("non_delivery_flag_count",                    "fraud_detection",      "Teslim etmeme yaptırımı — kaçıncı olayda hesap flag'lenir", "adet"),
        new("non_delivery_suspend_count",                 "fraud_detection",      "Teslim etmeme yaptırımı — kaçıncı olayda otomatik askı",    "adet"),

        // --- Blockchain monitoring + refund threshold ---
        new("monitoring_post_cancel_24h_polling_seconds", "blockchain_health",    "İptal sonrası ilk 24 saat polling aralığı",                 "saniye"),
        new("monitoring_post_cancel_7d_polling_seconds",  "blockchain_health",    "İptal sonrası 1-7 gün polling aralığı",                     "saniye"),
        new("monitoring_post_cancel_30d_polling_seconds", "blockchain_health",    "İptal sonrası 7-30 gün polling aralığı",                    "saniye"),
        new("monitoring_stop_after_days",                 "blockchain_health",    "İzleme durdurma süresi",                                    "gün"),
        new("min_refund_threshold_ratio",                 "blockchain_health",    "Minimum iade eşiği — gas fee × bu oran altı iade yapılmaz", "oran"),
        new("blockchain.refund_gas_fee_estimate_usdt",    "blockchain_health",    "İade gas fee fallback'i (runtime tahmin alınamazsa)",       "USDT"),
        new("blockchain.payout_gas_fee_estimate_usdt",    "blockchain_health",    "Satıcı payout gas fee fallback'i (runtime tahmin alınamazsa)", "USDT"),
        new("blockchain.max_charged_gas_fee_usdt",        "blockchain_health",    "Kesilebilecek gas fee üst sınırı — aşan tahmin reddedilir", "USDT"),
        new("blockchain.transfer_retry_intervals_minutes","blockchain_health",    "Outbound transfer retry aralıkları (CSV, dakika — T73)",    "dakika"),
        new("blockchain.sweep_trx_fallback_sun",          "blockchain_health",    "Kaynak planı hesaplanamazsa gönderilen yedek TRX (T74)",    "SUN"),
        new("reconciliation.schedule_cron",               "blockchain_health",    "Reconciliation job cron ifadesi (T76)",                     null),
        new(HotWalletAddressKey,                          "blockchain_health",    "Hot wallet adresi (ortam değişkeni, salt okunur)",          null, EnvSourced: true),
        new(ColdWalletAddressKey,                         "blockchain_health",    "Cold wallet adresi (ortam değişkeni, salt okunur)",         null, EnvSourced: true),
        new("hot_wallet.monitor_cron",                    "blockchain_health",    "Hot wallet monitor job cron ifadesi (T77)",                 null),
        new("hot_wallet.trx_balance_minimum",             "wallet_security",      "Hot wallet TRX bakiye alt eşiği (gas için)",                "TRX"),
        // T149 — TRON network fee line (11 §F8 K8): the buyer pays the sweep.
        new("blockchain.tron.network_fee_buffer_ratio",   "blockchain_health",    "TRON ağ ücreti satırı — TRX fiyat tamponu (oran)",          "oran"),
        new("blockchain.tron.network_fee_fallback_usdt",  "blockchain_health",    "TRON ağ ücreti satırı — tahmin alınamazsa yazılan yedek",   "USDT"),
        // T169 — TRON's own minimum price (owner decision 2026-10-21).
        new("blockchain.tron.min_transaction_amount_usdt", "transaction_limits",  "TRON için en düşük satış tutarı — altında TRON kapalı",     "USDT"),
        // T169a — the deposit refund daily limit (owner decision 2026-10-21).
        new("blockchain.tron.deposit_refund_daily_limit_usdt", "wallet_security", "TRON — depozitten iadeye 24 saatlik tavan (aşan iade bekler)", "USDT"),

        // --- Ethereum per-network parameters (T148 — 05 §3.3a, 06 §1.4 "Ayarlar") ---
        // TRON keeps the unprefixed keys above. Values are the T142
        // measurements; consumers land with T149 (fee cap / fallbacks in the
        // fee policy), T153 (fuel wallet) and T158 (alarms).
        new(EthereumHotWalletAddressKey,                  "blockchain_health",    "Ethereum hot wallet adresi (ortam değişkeni, salt okunur)", null, EnvSourced: true),
        new(EthereumColdWalletAddressKey,                 "blockchain_health",    "Ethereum cold wallet adresi (ortam değişkeni, salt okunur)", null, EnvSourced: true),
        new("blockchain.ethereum.refund_gas_fee_estimate_usdt", "blockchain_health", "Ethereum — iade gas fee fallback'i (runtime tahmin alınamazsa)", "USDT"),
        new("blockchain.ethereum.payout_gas_fee_estimate_usdt", "blockchain_health", "Ethereum — satıcı payout gas fee fallback'i (runtime tahmin alınamazsa)", "USDT"),
        new("blockchain.ethereum.max_charged_gas_fee_usdt",     "blockchain_health", "Ethereum — kesilebilecek gas fee üst sınırı (aşan tahmin reddedilir)", "USDT"),
        new("blockchain.ethereum.fee_cap_usd_per_transfer",     "blockchain_health", "Ethereum — platformun üstlendiği ücret tavanı (gönderim başına)", "USD"),
        new("blockchain.ethereum.fee_cap_wait_alarm_minutes",   "blockchain_health", "Ethereum — tavan yüzünden kesintisiz bekleme alarm eşiği", "dakika"),
        new("blockchain.ethereum.finality_stall_alarm_minutes", "blockchain_health", "Ethereum — son finalized blok bu süreden eskiyse alarm", "dakika"),
        new("blockchain.ethereum.hot_wallet_eth_balance_minimum",  "wallet_security", "Ethereum — hot wallet ETH bakiye alt eşiği (gas için)", "ETH"),
        new("blockchain.ethereum.fuel_wallet_eth_balance_minimum", "wallet_security", "Ethereum — yakıt cüzdanı ETH bakiye alt eşiği", "ETH"),
        new("blockchain.ethereum.min_refund_threshold_ratio",      "blockchain_health", "Ethereum — minimum iade eşiği (gas fee × bu oran altı iade yapılmaz)", "oran"),
        new("blockchain.ethereum.deposit_refund_daily_limit_usdt", "wallet_security", "Ethereum — depozitten iadeye 24 saatlik tavan (aşan iade bekler)", "USDT"),

        // --- Buyer identification (open link toggle, 02 §16.2 "Yöntem 2'yi aktif/pasif") ---
        new("open_link_enabled",                          "buyer_identification", "Açık link yöntemi aktif",                                   null),

        // --- Wallet security ---
        new("hot_wallet_limit",                           "wallet_security",      "Hot wallet maksimum bakiye limiti",                         "USDT"),
        new("wallet.payout_address_cooldown_hours",       "wallet_security",      "Satıcı ödeme adresi değişikliği cooldown",                  "saat"),
        new("wallet.refund_address_cooldown_hours",       "wallet_security",      "Alıcı iade adresi değişikliği cooldown",                    "saat"),

        // --- Access control (T30 settings — geo + age gate) ---
        new("auth.banned_countries",                      "geo_blocking",         "Yasaklı ülkeler (ISO-3166-1 alpha-2 CSV; NONE = yok)",      null),
        new("auth.min_steam_account_age_days",            "age_verification",     "Steam hesap minimum yaş eşiği",                             "gün"),

        // --- Reputation thresholds (T43 — 02 §13, 06 §3.1) ---
        new("reputation.min_account_age_days",            "reputation",           "Hesap yaşı eşiği — altında reputationScore null",           "gün"),
        new("reputation.min_completed_transactions",      "reputation",           "Tamamlanmış işlem eşiği — altında reputationScore null",    "adet"),

        // --- Platform maintenance (T63a — 07 §10.2, 03 §11.1–§11.3) ---
        // String columns use 'NONE' as the spec sentinel for "not set"; the
        // /platform/maintenance endpoint maps NONE → JSON null per the contract.
        new("platform.maintenance.active",                "platform_maintenance", "Bakım/kesinti aktif",                                       null),
        new("platform.maintenance.type",                  "platform_maintenance", "Bakım/kesinti tipi (enum, NONE = yok)",                     null),
        new("platform.maintenance.message",              "platform_maintenance", "Kullanıcıya gösterilecek mesaj (NONE = yok)",               null),
        new("platform.maintenance.planned_end",          "platform_maintenance", "Tahmini bitiş zamanı (ISO 8601 UTC, NONE = yok)",           null),

        // --- Retention jobs (T63b — 06 §1, §3.18, §3.19, §3.21, §6.1) ---
        new("retention.outbox_message_days",              "retention",            "Outbox mesaj retention süresi",                             "gün"),
        new("retention.processed_event_days",             "retention",            "ProcessedEvent retention süresi",                           "gün"),
        new("retention.external_idempotency_days",        "retention",            "ExternalIdempotencyRecord retention süresi",                "gün"),
        new("retention.orphan_notification_days",         "retention",            "Bağımsız bildirim retention süresi",                        "gün"),
        new("retention.user_login_log_days",              "retention",            "UserLoginLog retention süresi",                             "gün"),
        new("retention.batch_size_outbox",                "retention",            "Outbox cleanup batch boyutu",                               "adet"),
        new("retention.batch_size_notification",          "retention",            "Bildirim cleanup batch boyutu",                             "adet"),
        new("retention.batch_size_user_login_log",        "retention",            "UserLoginLog cleanup batch boyutu",                         "adet"),
        // T172s — site visits.
        new("retention.visit_days",                       "retention",            "Site ziyaretlerinin saklama süresi",                        "gün"),
        new("monitoring.visit_event_daily_cap",           "retention",            "Günde kaydedilecek en çok ziyaret adımı",                   "adet"),

        // --- Delivery verification launch gate (T125 — 02 §9.2, DEPLOY_RUNBOOK §H) ---
        new("delivery.inventory_evidence_auto_release_enabled", "delivery_verification",
            "Envanter kanıtıyla otomatik teslimat onayı",                                     null),

        // --- Settlement window + trade-reversal guard (T129 — 02 §4.5.1) ---
        new("payout_settlement_days",                     "settlement",           "Mutabakat süresi — satıcı ödemesinin bekletilme süresi",    "gün"),
        new("settlement.unreadable_escalation_hours",     "settlement",           "Okunamayan envanterde admin eskalasyon eşiği",              "saat"),
        new("settlement.reversal_auto_refund_enabled",    "settlement",           "Geri alma tespitinde otomatik iade",                        null),
        // T172g — trace settlement.
        new("settlement.unprotected_second_sighting_minutes", "settlement",       "Korumasız bağlamda iki görüş arası en kısa süre",            "dakika"),
        new("settlement.trace_read_interval_minutes",     "settlement",           "Mutabakatta teklif listesi okuma aralığı",                   "dakika"),
        new("settlement.protection_overdue_hours",        "settlement",           "Mutabakat süre aşımı eskalasyon eşiği",                       "saat"),
        // T169 — payout/refund launch gate (11 T175).
        new("outbound.auto_send_enabled",                 "settlement",           "Satıcı ödemesi ve iadeleri otomatik gönder (kapalı = admin onayı)", null),
        // T172a — dispatcher stop switch (DEPLOY_RUNBOOK §N.8).
        new("outbound.dispatch_paused",                   "settlement",           "Giden transfer gönderimini durdur (geri yükleme sonrası)",   null),

        // --- T182: marketplace (06 §9.7) ---
        .. MarketplaceSettings.All.Select(d =>
            new SystemSettingMetadata(d.Key, MarketplaceSettings.ApiCategory, d.Label, d.Unit)),
    ];
}

/// <summary>One row of <see cref="SystemSettingsCatalog.All"/>.</summary>
public sealed record SystemSettingMetadata(
    string Key,
    string ApiCategory,
    string Label,
    string? Unit,
    /// <summary>
    /// True when the value is deployment configuration rather than an
    /// admin-editable row: it has no <c>SystemSetting</c> record, the list
    /// endpoint reads it from configuration and the update endpoint refuses
    /// it (05 §3.3, owner decision 2026-09-16).
    /// </summary>
    bool EnvSourced = false);
