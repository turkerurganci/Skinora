using Skinora.Platform.Application.Settings;
using Skinora.Platform.Infrastructure.Persistence;

namespace Skinora.Platform.Tests.Unit.Settings;

/// <summary>
/// T182 — the marketplace's settings against 06 §9.7: the list, the defaults and
/// every limit. The expected values are written out from the document, not read
/// from <see cref="MarketplaceSettings"/>.
/// </summary>
public class MarketplaceSettingsTests
{
    private readonly SystemSettingsValidator _validator = SystemSettingsValidator.Instance;

    /// <summary>06 §9.7 in its own order: key, type, default, unit.</summary>
    private static readonly string?[][] _documented =
    [
        ["marketplace.enabled", "bool", "false", null],
        ["marketplace.ethereum.enabled", "bool", "true", null],
        ["marketplace.tron.enabled", "bool", "false", null],
        ["marketplace.approval_timeout_minutes", "int", "30", "dakika"],
        ["marketplace.payment_timeout_minutes", "int", "60", "dakika"],
        ["marketplace.delivery_timeout_minutes", "int", "720", "dakika"],
        ["marketplace.ethereum.payment_grace_minutes", "int", "25", "dakika"],
        ["marketplace.tron.payment_grace_minutes", "int", "5", "dakika"],
        ["marketplace.listing_lifetime_days", "int", "30", "gün"],
        ["marketplace.listing_expiry_notice_days", "int", "3", "gün"],
        ["marketplace.listing_limit", "int", "100", "ilan"],
        ["marketplace.listing_limit_new_account", "int", "10", "ilan"],
        ["marketplace.seller_undelivered_limit", "int", "5", "sipariş"],
        ["marketplace.seller_undelivered_limit_new_account", "int", "3", "sipariş"],
        ["marketplace.buyer_open_order_limit", "int", "3", "sipariş"],
        ["marketplace.buyer_open_order_limit_new_account", "int", "3", "sipariş"],
        ["marketplace.buyer_pending_per_seller_limit", "int", "1", "sipariş"],
        ["marketplace.buyer_pending_per_seller_limit_new_account", "int", "1", "sipariş"],
        ["marketplace.buyer_preapproval_close_limit", "int", "5", "sipariş / 24 saat"],
        ["marketplace.buyer_preapproval_close_limit_new_account", "int", "3", "sipariş / 24 saat"],
        ["marketplace.buyer_unpaid_limit", "int", "3", "sipariş / 24 saat"],
        ["marketplace.buyer_unpaid_limit_new_account", "int", "2", "sipariş / 24 saat"],
        ["marketplace.failed_buy_attempt_limit", "int", "10", "deneme / saat"],
        ["marketplace.failed_buy_attempt_limit_new_account", "int", "10", "deneme / saat"],
        ["marketplace.seller_ban_window_days", "int", "7", "gün"],
        ["marketplace.seller_ban_event_count", "int", "3", "olay"],
        ["marketplace.seller_ban_distinct_buyers", "int", "3", "alıcı"],
        ["marketplace.seller_ban_hours", "int", "24", "saat"],
        ["marketplace.buyer_ban_hours", "int", "24", "saat"],
        ["marketplace.steam_price_enabled", "bool", "false", null],
        ["marketplace.price_above_ratio", "decimal", "1.00", "oran"],
        ["marketplace.price_below_ratio", "decimal", "0.60", "oran"],
        ["marketplace.high_volume_order_count", "int", "20", "sipariş"],
        ["marketplace.high_volume_amount_usdt", "decimal", "10000", "USDT"],
        ["marketplace.high_volume_period_hours", "int", "24", "saat"],
        ["marketplace.payout_share_ratio", "decimal", "0.666667", "oran"],
        ["marketplace.refund_share_ratio", "decimal", "0.50", "oran"],
        ["marketplace.payout_queue_close_usdt", "decimal", "60000", "USDT / ağ"],
        ["marketplace.payout_queue_reopen_ratio", "decimal", "0.90", "oran"],
        ["marketplace.payout_wait_alarm_hours", "int", "72", "saat"],
        ["marketplace.tron.order_cap", "int", "0", "sipariş"],
        ["marketplace.steam_inventory_reads_per_minute", "int", "4", "istek / dakika"],
        ["marketplace.background_inventory_reads_per_hour", "int", "12", "satıcı / saat"],
        ["retention.marketplace_days", "int", "365", "gün"],
    ];

    [Fact]
    public void Seed_And_Catalog_Match_The_Document()
    {
        // From 89 on; 55 and 56 are not reused.
        var seeded = SystemSettingSeed.All.Skip(SystemSettingSeed.All.Count - _documented.Length).ToList();
        for (var i = 0; i < _documented.Length; i++)
        {
            var (row, expected) = (seeded[i], _documented[i]);
            Assert.Equal(expected[..3], new[] { row.Key, row.DataType, row.Value });
            Assert.Equal(("Marketplace", true), (row.Category, row.IsConfigured));
            Assert.EndsWith((89 + i).ToString("x12"), row.Id.ToString(), StringComparison.Ordinal);

            var entry = SystemSettingsCatalog.All.Single(m => m.Key == row.Key);
            Assert.Equal(("marketplace", expected[3]), (entry.ApiCategory, entry.Unit));
            Assert.False(entry.EnvSourced);
        }
    }

    [Fact]
    public void Every_Default_Is_Valid_Alone_And_Together()
    {
        foreach (var row in _documented)
            Assert.True(_validator.ValidateSingle(row[0]!, row[2], row[1]!).IsValid, row[0]);
        Assert.True(_validator.ValidateCrossKey(Snapshot()).IsValid);
    }

    // ---- fixed limits: the last accepted and the first refused value on each side ----

    [Theory]
    [InlineData("marketplace.approval_timeout_minutes", 5, 1440)]
    [InlineData("marketplace.payment_timeout_minutes", 15, 1440)]
    [InlineData("marketplace.delivery_timeout_minutes", 60, 10080)]
    [InlineData("marketplace.ethereum.payment_grace_minutes", 0, 240)]
    [InlineData("marketplace.tron.payment_grace_minutes", 0, 240)]
    [InlineData("marketplace.listing_lifetime_days", 1, 365)]
    [InlineData("marketplace.listing_expiry_notice_days", 1, null)]
    [InlineData("marketplace.listing_limit", 1, 10000)]
    [InlineData("marketplace.listing_limit_new_account", 1, null)]
    [InlineData("marketplace.seller_undelivered_limit", 1, 1000)]
    [InlineData("marketplace.seller_undelivered_limit_new_account", 1, null)]
    [InlineData("marketplace.buyer_open_order_limit", 1, 100)]
    [InlineData("marketplace.buyer_open_order_limit_new_account", 1, null)]
    [InlineData("marketplace.buyer_pending_per_seller_limit", 1, 10)]
    [InlineData("marketplace.buyer_pending_per_seller_limit_new_account", 1, null)]
    [InlineData("marketplace.buyer_preapproval_close_limit", 1, 100)]
    [InlineData("marketplace.buyer_preapproval_close_limit_new_account", 1, null)]
    [InlineData("marketplace.buyer_unpaid_limit", 1, 100)]
    [InlineData("marketplace.buyer_unpaid_limit_new_account", 1, null)]
    [InlineData("marketplace.failed_buy_attempt_limit", 1, 1000)]
    [InlineData("marketplace.failed_buy_attempt_limit_new_account", 1, null)]
    [InlineData("marketplace.seller_ban_window_days", 1, 90)]
    [InlineData("marketplace.seller_ban_event_count", 1, 100)]
    [InlineData("marketplace.seller_ban_distinct_buyers", 1, null)]
    [InlineData("marketplace.seller_ban_hours", 1, 720)]
    [InlineData("marketplace.buyer_ban_hours", 1, 720)]
    [InlineData("marketplace.high_volume_order_count", 1, null)]
    [InlineData("marketplace.high_volume_period_hours", 1, 720)]
    [InlineData("marketplace.payout_wait_alarm_hours", 1, 720)]
    [InlineData("marketplace.tron.order_cap", 0, null)]
    [InlineData("marketplace.steam_inventory_reads_per_minute", 4, 10)]
    [InlineData("marketplace.background_inventory_reads_per_hour", 0, 120)]
    [InlineData("retention.marketplace_days", 30, null)]
    public void Integer_Limits(string key, int min, int? max)
    {
        Assert.True(IsValid(key, min));
        Assert.False(IsValid(key, min - 1));
        Assert.True(IsValid(key, max ?? 1_000_000));
        if (max is { } top)
            Assert.False(IsValid(key, top + 1));

        bool IsValid(string k, int value) => _validator.ValidateSingle(k, value.ToString(), "int").IsValid;
    }

    [Theory]
    [InlineData("marketplace.price_above_ratio", "0.01", "50", "0", "-1")]
    [InlineData("marketplace.price_below_ratio", "0.01", "0.99", "0", "1")]
    [InlineData("marketplace.high_volume_amount_usdt", "0.01", "9999999", "0", "-1")]
    [InlineData("marketplace.payout_share_ratio", "0.01", "0.999999", "0", "1")]
    [InlineData("marketplace.refund_share_ratio", "0.01", "0.99", "0", "1")]
    [InlineData("marketplace.payout_queue_close_usdt", "0.01", "9999999", "0", "-1")]
    [InlineData("marketplace.payout_queue_reopen_ratio", "0.01", "0.99", "0", "1")]
    public void Decimal_Limits_Exclude_Their_Ends(string key, string low, string high, string refused, string refusedToo)
    {
        Assert.True(_validator.ValidateSingle(key, low, "decimal").IsValid);
        Assert.True(_validator.ValidateSingle(key, high, "decimal").IsValid);
        Assert.False(_validator.ValidateSingle(key, refused, "decimal").IsValid);
        Assert.False(_validator.ValidateSingle(key, refusedToo, "decimal").IsValid);
    }

    [Fact]
    public void Every_Number_Has_A_Limit_Test()
    {
        var tested = new[] { nameof(Integer_Limits), nameof(Decimal_Limits_Exclude_Their_Ends) }
            .SelectMany(m => GetType().GetMethod(m)!.GetCustomAttributes(typeof(InlineDataAttribute), false))
            .Select(a => (string)((InlineDataAttribute)a).GetData(null!).Single()[0]);
        Assert.Equal(
            _documented.Where(r => r[1] != "bool").Select(r => r[0]!).Order(StringComparer.Ordinal),
            tested.Order(StringComparer.Ordinal));
    }

    // ---- limits that depend on another setting ----

    [Theory]
    [InlineData("marketplace.listing_limit_new_account", "marketplace.listing_limit")]
    [InlineData("marketplace.seller_undelivered_limit_new_account", "marketplace.seller_undelivered_limit")]
    [InlineData("marketplace.buyer_open_order_limit_new_account", "marketplace.buyer_open_order_limit")]
    [InlineData("marketplace.buyer_pending_per_seller_limit_new_account", "marketplace.buyer_pending_per_seller_limit")]
    [InlineData("marketplace.buyer_preapproval_close_limit_new_account", "marketplace.buyer_preapproval_close_limit")]
    [InlineData("marketplace.buyer_unpaid_limit_new_account", "marketplace.buyer_unpaid_limit")]
    [InlineData("marketplace.failed_buy_attempt_limit_new_account", "marketplace.failed_buy_attempt_limit")]
    [InlineData("marketplace.seller_ban_distinct_buyers", "marketplace.seller_ban_event_count")]
    public void May_Equal_But_Not_Exceed_The_Other_Setting(string key, string bound)
    {
        Assert.True(_validator.ValidateCrossKey(Snapshot((key, "8"), (bound, "8"))).IsValid);
        AssertRefused(key, Snapshot((key, "9"), (bound, "8")));
    }

    [Fact]
    public void Expiry_Notice_Is_Strictly_Shorter_Than_The_Lifetime()
    {
        const string notice = "marketplace.listing_expiry_notice_days";
        const string lifetime = "marketplace.listing_lifetime_days";
        Assert.True(_validator.ValidateCrossKey(Snapshot((notice, "9"), (lifetime, "10"))).IsValid);
        AssertRefused(notice, Snapshot((notice, "10"), (lifetime, "10")));
    }

    [Fact]
    public void Tron_Needs_An_Order_Cap()
    {
        AssertRefused("marketplace.tron.order_cap", Snapshot(("marketplace.tron.enabled", "true")));
        Assert.True(_validator.ValidateCrossKey(Snapshot(
            ("marketplace.tron.enabled", "true"), ("marketplace.tron.order_cap", "1"))).IsValid);
    }

    [Fact]
    public void Steam_Price_Cannot_Be_Off_While_The_Marketplace_Is_Open()
    {
        AssertRefused("marketplace.steam_price_enabled", Snapshot(("marketplace.enabled", "true")));
        Assert.True(_validator.ValidateCrossKey(Snapshot(
            ("marketplace.enabled", "true"), ("marketplace.steam_price_enabled", "true"))).IsValid);
    }

    /// <summary>11 §F10 T182 (9) — T207 removes the lock together with this test.</summary>
    [Theory]
    [InlineData("true")]
    [InlineData("True")]
    [InlineData("TRUE")]
    [InlineData(" true ")]
    public void The_Marketplace_Cannot_Be_Opened_Before_T207(string value)
    {
        Assert.False(_validator.ValidateSingle("marketplace.enabled", value, "bool").IsValid);
        Assert.True(_validator.ValidateSingle("marketplace.enabled", "false", "bool").IsValid);
    }

    private void AssertRefused(string key, IReadOnlyDictionary<string, string?> snapshot)
    {
        var result = _validator.ValidateCrossKey(snapshot);
        Assert.False(result.IsValid);
        Assert.Contains(key, result.ErrorMessage, StringComparison.Ordinal);
    }

    private static Dictionary<string, string?> Snapshot(params (string Key, string Value)[] changes)
    {
        var snapshot = SystemSettingSeed.All.ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        foreach (var (key, value) in changes)
            snapshot[key] = value;
        return snapshot;
    }
}
