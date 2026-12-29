using System.Globalization;

namespace Skinora.Platform.Application.Settings;

/// <summary>
/// T182 (06 §9.7) — the marketplace's settings in one table: the seed rows, the
/// admin catalogue entries and the limits are all read from here, so a default
/// and its limit cannot drift apart.
/// </summary>
public static class MarketplaceSettings
{
    public const string EnabledKey = "marketplace.enabled";
    public const string EthereumEnabledKey = "marketplace.ethereum.enabled";
    public const string TronEnabledKey = "marketplace.tron.enabled";
    public const string TronOrderCapKey = "marketplace.tron.order_cap";
    public const string SteamPriceEnabledKey = "marketplace.steam_price_enabled";

    /// <summary><c>SystemSettings.Category</c> (06 §3.17).</summary>
    public const string StorageCategory = "Marketplace";

    /// <summary>Category of the AD8 answer (07 §9.8).</summary>
    public const string ApiCategory = "marketplace";

    /// <summary>
    /// The marketplace is being built task by task; until T207 removes this
    /// lock nobody can open a half-built one (11 §F10 T182 (9)).
    /// </summary>
    internal const string OpeningLockedMessage =
        EnabledKey + " cannot be set to true yet: the marketplace is not finished (T207 removes this lock).";

    /// <summary>In 06 §9.7 order; seed indices 89–132.</summary>
    public static IReadOnlyList<MarketplaceSettingDefinition> All { get; } =
    [
        Flag(89, EnabledKey, false, "Pazar yeri açık", "Pazar yerinin tek açma/kapama ayarı (05 §12.13). Kapalıyken liste, yeni ilan ve yeni sipariş yoktur; onaylanmış siparişler ve özel satış sürer. T207'ye kadar açılamaz."),
        Flag(90, EthereumEnabledKey, true, "Pazar yerinde Ethereum açık", "Pazar yerinde Ethereum ile ilan ve sipariş kabul edilsin mi."),
        Flag(91, TronEnabledKey, false, "Pazar yerinde TRON açık", "Pazar yerinde TRON ile ilan ve sipariş kabul edilsin mi. Açmak için marketplace.tron.order_cap 0'dan büyük olmalı; elle doğrulanan ön koşullar 05 §12.13'tedir."),
        Int(92, "marketplace.approval_timeout_minutes", 30, "dakika", 5, 1440, "Satıcı onay süresi", "Satıcının gelen siparişi onaylaması için tanınan süre."),
        Int(93, "marketplace.payment_timeout_minutes", 60, "dakika", 15, 1440, "Ödeme süresi", "Satıcı onayından sonra alıcının ödeme süresi. Siparişte sabitlenir."),
        Int(94, "marketplace.delivery_timeout_minutes", 720, "dakika", 60, 10080, "Gönderim süresi", "Ödemeden sonra satıcının eşyayı gönderme süresi. Siparişte sabitlenir."),
        Int(95, "marketplace.ethereum.payment_grace_minutes", 25, "dakika", 0, 240, "Ethereum kesinleşme payı", "Ödeme süresi dolduktan sonra, süresinde yapılmış bir Ethereum ödemesinin kesinleşmesinin beklendiği süre (05 §12.7)."),
        Int(96, "marketplace.tron.payment_grace_minutes", 5, "dakika", 0, 240, "TRON kesinleşme payı", "Ödeme süresi dolduktan sonra, süresinde yapılmış bir TRON ödemesinin kesinleşmesinin beklendiği süre (05 §12.7)."),
        Int(97, "marketplace.listing_lifetime_days", 30, "gün", 1, 365, "İlan ömrü", "İlanın yayında kaldığı süre."),
        Int(98, "marketplace.listing_expiry_notice_days", 3, "gün", 1, null, "İlan bitiş uyarısı", "İlanın bitişinden kaç gün önce satıcıya haber verileceği. İlan ömründen kısa olmalı.", below: "marketplace.listing_lifetime_days"),
        Int(99, "marketplace.listing_limit", 100, "ilan", 1, 10000, "İlan sınırı", "Bir satıcının aynı anda açık tutabileceği ilan sayısı."),
        Int(100, "marketplace.listing_limit_new_account", 10, "ilan", 1, null, "İlan sınırı (yeni hesap)", "Yeni hesabın aynı anda açık tutabileceği ilan sayısı. Olağan sınırı aşamaz.", atMost: "marketplace.listing_limit"),
        Int(101, "marketplace.seller_undelivered_limit", 5, "sipariş", 1, 1000, "Satıcının açık sipariş sınırı", "Satıcının onaylayıp henüz teslim etmediği sipariş sayısının sınırı."),
        Int(102, "marketplace.seller_undelivered_limit_new_account", 3, "sipariş", 1, null, "Satıcının açık sipariş sınırı (yeni hesap)", "Yeni hesapta satıcının açık sipariş sınırı. Olağan sınırı aşamaz.", atMost: "marketplace.seller_undelivered_limit"),
        Int(103, "marketplace.buyer_open_order_limit", 3, "sipariş", 1, 100, "Alıcının açık sipariş sınırı", "Alıcının onay ya da ödeme bekleyen sipariş sayısının sınırı."),
        Int(104, "marketplace.buyer_open_order_limit_new_account", 3, "sipariş", 1, null, "Alıcının açık sipariş sınırı (yeni hesap)", "Yeni hesapta alıcının açık sipariş sınırı. Olağan sınırı aşamaz.", atMost: "marketplace.buyer_open_order_limit"),
        Int(105, "marketplace.buyer_pending_per_seller_limit", 1, "sipariş", 1, 10, "Aynı satıcıda bekleyen sipariş sınırı", "Bir alıcının aynı satıcıda onay bekleyen sipariş sayısının sınırı."),
        Int(106, "marketplace.buyer_pending_per_seller_limit_new_account", 1, "sipariş", 1, null, "Aynı satıcıda bekleyen sipariş sınırı (yeni hesap)", "Yeni hesapta aynı satıcıda bekleyen sipariş sınırı. Olağan sınırı aşamaz.", atMost: "marketplace.buyer_pending_per_seller_limit"),
        Int(107, "marketplace.buyer_preapproval_close_limit", 5, "sipariş / 24 saat", 1, 100, "Onaydan önce kapanan sipariş sınırı", "Alıcının vazgeçmesiyle ya da alıcı kaynaklı engelle onaydan önce kapanan siparişlerin 24 saatlik sınırı."),
        Int(108, "marketplace.buyer_preapproval_close_limit_new_account", 3, "sipariş / 24 saat", 1, null, "Onaydan önce kapanan sipariş sınırı (yeni hesap)", "Yeni hesapta onaydan önce kapanan siparişlerin 24 saatlik sınırı. Olağan sınırı aşamaz.", atMost: "marketplace.buyer_preapproval_close_limit"),
        Int(109, "marketplace.buyer_unpaid_limit", 3, "sipariş / 24 saat", 1, 100, "Ödenmeyen sipariş sınırı", "Onaylandığı hâlde ödenmeden biten siparişlerin 24 saatlik sınırı."),
        Int(110, "marketplace.buyer_unpaid_limit_new_account", 2, "sipariş / 24 saat", 1, null, "Ödenmeyen sipariş sınırı (yeni hesap)", "Yeni hesapta ödenmeden biten siparişlerin 24 saatlik sınırı. Olağan sınırı aşamaz.", atMost: "marketplace.buyer_unpaid_limit"),
        Int(111, "marketplace.failed_buy_attempt_limit", 10, "deneme / saat", 1, 1000, "Geçemeyen satın alma denemesi sınırı", "Denetimden geçemeyen \"Satın al\" denemelerinin saatlik sınırı."),
        Int(112, "marketplace.failed_buy_attempt_limit_new_account", 10, "deneme / saat", 1, null, "Geçemeyen satın alma denemesi sınırı (yeni hesap)", "Yeni hesapta geçemeyen \"Satın al\" denemelerinin saatlik sınırı. Olağan sınırı aşamaz.", atMost: "marketplace.failed_buy_attempt_limit"),
        Int(113, "marketplace.seller_ban_window_days", 7, "gün", 1, 90, "Satış yasağı penceresi", "Satış yasağı için olayların sayıldığı süre."),
        Int(114, "marketplace.seller_ban_event_count", 3, "olay", 1, 100, "Satış yasağı olay sayısı", "Pencere içinde kaç olayda satış yasağı verileceği."),
        Int(115, "marketplace.seller_ban_distinct_buyers", 3, "alıcı", 1, null, "Satış yasağı farklı alıcı sayısı", "Satış yasağı için olayların en az kaç farklı alıcıdan gelmesi gerektiği. Olay sayısını aşamaz.", atMost: "marketplace.seller_ban_event_count"),
        Int(116, "marketplace.seller_ban_hours", 24, "saat", 1, 720, "Satış yasağı süresi", "Satış yasağının süresi."),
        Int(117, "marketplace.buyer_ban_hours", 24, "saat", 1, 720, "Alıcı yasağı süresi", "Pazar yerinde satın alma yasağının süresi. Özel satışı etkilemez."),
        Flag(118, SteamPriceEnabledKey, false, "Steam fiyat kaynağı açık", "Pazar yerinin Steam fiyat istemcisi çalışsın mı. Pazar yeri açıkken kapatılamaz."),
        Decimal(119, "marketplace.price_above_ratio", "1.00", "oran", 0, null, "Üst fiyat sapması", "İlan fiyatı Steam fiyatını bu orandan fazla aşarsa ilan incelemeye düşer (1.00 = %100 üstü)."),
        Decimal(120, "marketplace.price_below_ratio", "0.60", "oran", 0, 1, "Alt fiyat sapması", "İlan fiyatı Steam fiyatının bu orandan fazla altındaysa ilan incelemeye düşer."),
        Int(121, "marketplace.high_volume_order_count", 20, "sipariş", 1, null, "Yüksek hacim sipariş sayısı", "Dönem içinde satıcıyı incelemeye düşüren sipariş sayısı."),
        Decimal(122, "marketplace.high_volume_amount_usdt", "10000", "USDT", 0, null, "Yüksek hacim tutarı", "Dönem içinde satıcıyı incelemeye düşüren toplam tutar."),
        Int(123, "marketplace.high_volume_period_hours", 24, "saat", 1, 720, "Yüksek hacim dönemi", "Yüksek hacmin sayıldığı dönem; onaydan sonraki muafiyet de bu kadardır."),
        Decimal(124, "marketplace.payout_share_ratio", "0.666667", "oran", 0, 1, "Ödeme payı", "Ağın ortak günlük tavanından pazar yeri ödemelerine ayrılan oran. Sonuç kuruşa aşağı yuvarlanır."),
        Decimal(125, "marketplace.refund_share_ratio", "0.50", "oran", 0, 1, "İade payı", "Günlük iade tavanından pazar yeri iadelerine ayrılan oran."),
        Decimal(126, "marketplace.payout_queue_close_usdt", "60000", "USDT / ağ", 0, null, "Ödeme kuyruğu kapanma sınırı", "Bir ağda ödenmiş ama gitmemiş toplamın o ağı yeni siparişe kapatan sınırı. Elle girilen sabittir."),
        Decimal(127, "marketplace.payout_queue_reopen_ratio", "0.90", "oran", 0, 1, "Ödeme kuyruğu yeniden açılma oranı", "Kapanan ağın yeniden açılacağı toplam: kapanma sınırının bu oranı."),
        Int(128, "marketplace.payout_wait_alarm_hours", 72, "saat", 1, 720, "Bekleyen ödeme alarmı", "Sırada bu süreden uzun bekleyen ödeme için yöneticiye alarm gider."),
        Int(129, TronOrderCapKey, 0, "sipariş", 0, null, "TRON sipariş tavanı", "TRON'da aynı anda sürebilecek pazar yeri siparişi. 0 = TRON'da sipariş yok; TRON açıkken 0 yapılamaz."),
        Int(130, "marketplace.steam_inventory_reads_per_minute", 4, "istek / dakika", 4, 10, "Steam envanter okuma sınırı", "Pazar yerinin dakikadaki Steam envanter okuması. Biri satıcı onayına ayrılır; 4'ün altında yeni alıcının takas denetimi bir dakikaya sığmaz (08 §11.2)."),
        Int(131, "marketplace.background_inventory_reads_per_hour", 12, "satıcı / saat", 0, 120, "Arka plan envanter taraması", "Saatte arka planda envanteri okunan satıcı sayısı. 0 = kapalı (08 §11.2)."),
        Int(132, "retention.marketplace_days", 365, "gün", 30, null, "Pazar yeri kayıtlarının saklanması", "İşleme dönüşmeyen siparişlerin, kapanmış ilanların ve satıcı olaylarının saklama süresi (06 §9.11)."),
    ];

    private static readonly Dictionary<string, MarketplaceSettingDefinition> _byKey =
        All.ToDictionary(d => d.Key, StringComparer.Ordinal);

    public static bool Contains(string key) => _byKey.ContainsKey(key);

    // --- Reading (T189, 06 §9.7) ---
    // The limits above are checked when a value is saved. A value that got into
    // the table another way must not widen a limit, so readers use these.

    /// <summary>
    /// The number to use for <paramref name="key"/>: a missing, unreadable or
    /// out-of-limit value reads as the default, and a value above the setting
    /// that bounds it is lowered to that bound.
    /// </summary>
    /// <param name="stored">Raw values by key, as they are in the table.</param>
    public static decimal ReadNumber(IReadOnlyDictionary<string, string?> stored, string key)
    {
        var definition = _byKey[key];
        if (Number(stored, key) is not { } value || !IsWhole(definition, value) ||
            ValidateRange(key, value.ToString(CultureInfo.InvariantCulture)) is not null)
        {
            value = decimal.Parse(definition.DefaultValue, NumberStyles.Number, CultureInfo.InvariantCulture);
        }

        if (definition.UpperBoundKey is not { } boundKey)
            return value;
        var bound = ReadNumber(stored, boundKey) - (definition.UpperBoundExclusive ? 1 : 0);
        return Math.Min(value, bound);
    }

    /// <inheritdoc cref="ReadNumber"/>
    public static int ReadInt(IReadOnlyDictionary<string, string?> stored, string key) =>
        (int)Math.Min(ReadNumber(stored, key), int.MaxValue);

    /// <summary>
    /// The switch as stored; a missing or unreadable one reads as off. Every
    /// marketplace switch opens something, so off is the safe side.
    /// </summary>
    public static bool ReadFlag(IReadOnlyDictionary<string, string?> stored, string key) =>
        Flag(stored, key) == true;

    /// <summary>TRON is open only with an order cap above 0 (02 §24.7).</summary>
    public static bool ReadTronOpen(IReadOnlyDictionary<string, string?> stored) =>
        ReadFlag(stored, TronEnabledKey) && ReadNumber(stored, TronOrderCapKey) > 0;

    private static bool IsWhole(MarketplaceSettingDefinition definition, decimal value) =>
        definition.DataType != "int" || decimal.Truncate(value) == value;

    /// <summary>
    /// Checks one value against its own limits. <paramref name="value"/> has
    /// already passed the type check. Returns the reason, or null when valid.
    /// </summary>
    internal static string? ValidateRange(string key, string value)
    {
        var definition = _byKey[key];
        if (definition.DataType == "bool")
            return key == EnabledKey && bool.Parse(value) ? OpeningLockedMessage : null;

        var number = decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture);
        // Integer limits include their ends; decimal limits do not (06 §9.7).
        var open = definition.DataType == "decimal";
        if (definition.Min is { } min && (open ? number <= min : number < min))
            return $"{key} must be {(open ? "greater than" : "at least")} {Text(min)} (got {value}).";
        if (definition.Max is { } max && (open ? number >= max : number > max))
            return $"{key} must be {(open ? "less than" : "at most")} {Text(max)} (got {value}).";
        return null;
    }

    /// <summary>Limits that depend on another setting. Returns the first violation, or null.</summary>
    internal static string? ValidateCrossKey(IReadOnlyDictionary<string, string?> snapshot)
    {
        foreach (var definition in All)
        {
            if (definition.UpperBoundKey is not { } boundKey ||
                Number(snapshot, definition.Key) is not { } value ||
                Number(snapshot, boundKey) is not { } bound)
                continue;

            if (definition.UpperBoundExclusive ? value >= bound : value > bound)
                return $"{definition.Key} must {(definition.UpperBoundExclusive ? "be less than" : "not exceed")} {boundKey}.";
        }

        if (Flag(snapshot, TronEnabledKey) == true && Number(snapshot, TronOrderCapKey) is <= 0)
            return $"{TronOrderCapKey} must be greater than 0 while {TronEnabledKey} is true.";

        if (Flag(snapshot, EnabledKey) == true && Flag(snapshot, SteamPriceEnabledKey) == false)
            return $"{SteamPriceEnabledKey} must be true while {EnabledKey} is true.";

        return null;
    }

    private static decimal? Number(IReadOnlyDictionary<string, string?> snapshot, string key) =>
        snapshot.TryGetValue(key, out var raw)
        && decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static bool? Flag(IReadOnlyDictionary<string, string?> snapshot, string key) =>
        snapshot.TryGetValue(key, out var raw) && bool.TryParse(raw, out var value) ? value : null;

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static MarketplaceSettingDefinition Flag(
        int seedIndex, string key, bool value, string label, string description) =>
        new(seedIndex, key, "bool", value ? "true" : "false", null, null, null, label, description);

    private static MarketplaceSettingDefinition Int(
        int seedIndex, string key, int value, string unit, int min, int? max, string label, string description,
        string? atMost = null, string? below = null) =>
        new(seedIndex, key, "int", value.ToString(CultureInfo.InvariantCulture), unit, min, max, label, description,
            atMost ?? below, below is not null);

    private static MarketplaceSettingDefinition Decimal(
        int seedIndex, string key, string value, string unit, decimal min, decimal? max, string label, string description) =>
        new(seedIndex, key, "decimal", value, unit, min, max, label, description);
}

/// <summary>One row of <see cref="MarketplaceSettings.All"/>.</summary>
/// <param name="UpperBoundKey">The setting this one may not exceed.</param>
/// <param name="UpperBoundExclusive">True when it must stay strictly below that setting.</param>
public sealed record MarketplaceSettingDefinition(
    int SeedIndex,
    string Key,
    string DataType,
    string DefaultValue,
    string? Unit,
    decimal? Min,
    decimal? Max,
    string Label,
    string Description,
    string? UpperBoundKey = null,
    bool UpperBoundExclusive = false);
