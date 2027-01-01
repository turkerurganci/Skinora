using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Settlement;
using Skinora.Users.Application.Reputation;

namespace Skinora.Marketplace.Application.Listings;

/// <inheritdoc cref="IMarketplaceTermsProvider"/>
public sealed class MarketplaceTermsProvider : IMarketplaceTermsProvider
{
    private const string EthereumGraceKey = "marketplace.ethereum.payment_grace_minutes";
    private const string TronGraceKey = "marketplace.tron.payment_grace_minutes";
    private const string NewAccount = "_new_account";

    /// <summary>In the order of <see cref="BuyerLimits"/>'s fields; each also exists for new accounts.</summary>
    private static readonly string[] BuyerLimitKeys =
    [
        "marketplace.buyer_open_order_limit",
        "marketplace.buyer_pending_per_seller_limit",
        "marketplace.buyer_preapproval_close_limit",
        "marketplace.buyer_unpaid_limit",
        "marketplace.failed_buy_attempt_limit",
    ];

    private static readonly string[] Keys =
    [
        MarketplaceSettings.EnabledKey,
        MarketplaceSettings.EthereumEnabledKey,
        MarketplaceSettings.TronEnabledKey,
        MarketplaceSettings.TronOrderCapKey,
        "marketplace.approval_timeout_minutes",
        "marketplace.payment_timeout_minutes",
        "marketplace.delivery_timeout_minutes",
        "marketplace.listing_lifetime_days",
        "marketplace.seller_undelivered_limit",
        "marketplace.seller_undelivered_limit_new_account",
        "marketplace.listing_limit",
        "marketplace.listing_limit_new_account",
        "marketplace.price_above_ratio",
        "marketplace.price_below_ratio",
        MarketplaceSettings.SteamPriceEnabledKey,
        FraudPreCheckService.DormantMinAgeDaysKey,
        FraudPreCheckService.DormantValueThresholdKey,
        EthereumGraceKey,
        TronGraceKey,
        BuyerConditions.RefundCooldownKey,
        .. BuyerLimitKeys,
        .. BuyerLimitKeys.Select(key => key + NewAccount),
    ];

    private readonly AppDbContext _db;
    private readonly ITransactionLimitsProvider _limits;
    private readonly ISettlementSettingsProvider _settlement;
    private readonly IReputationThresholdsProvider _reputation;
    private readonly TimeProvider _clock;

    public MarketplaceTermsProvider(
        AppDbContext db,
        ITransactionLimitsProvider limits,
        ISettlementSettingsProvider settlement,
        IReputationThresholdsProvider reputation,
        TimeProvider clock)
    {
        _db = db;
        _limits = limits;
        _settlement = settlement;
        _reputation = reputation;
        _clock = clock;
    }

    public async Task<bool> IsOpenAsync(CancellationToken cancellationToken) =>
        MarketplaceSettings.ReadFlag(
            await ReadAsync([MarketplaceSettings.EnabledKey], cancellationToken), MarketplaceSettings.EnabledKey);

    public async Task<MarketplaceTerms> GetAsync(CancellationToken cancellationToken)
    {
        var stored = await ReadAsync(Keys, cancellationToken);
        var limits = await _limits.GetAsync(cancellationToken);
        var settlement = await _settlement.GetAsync(cancellationToken);
        var reputation = await _reputation.GetAsync(cancellationToken);
        var networksWithRoom = await _db.Set<MarketplaceNetworkState>()
            .AsNoTracking()
            .Where(s => s.QueueClosedAt == null && s.OrderCapClosedAt == null)
            .Select(s => s.Network)
            .ToListAsync(cancellationToken);
        var now = _clock.GetUtcNow().UtcDateTime;

        return new MarketplaceTerms
        {
            Now = now,
            IsOpen = MarketplaceSettings.ReadFlag(stored, MarketplaceSettings.EnabledKey),
            Networks = Enum.GetValues<BlockchainNetwork>()
                .Where(n => IsOpenOnMarketplace(n, stored))
                .Select(n => new MarketplaceNetworkTerms(
                    n, networksWithRoom.Contains(n), limits.NetworkMinimums?.GetValueOrDefault(n) ?? 0m))
                .ToList(),
            PayoutAddressUsableSince = now.AddHours(-(limits.PayoutAddressCooldownHours ?? 0)),
            SellerOrderLimit = MarketplaceSettings.ReadInt(stored, "marketplace.seller_undelivered_limit"),
            SellerOrderLimitNewAccount = MarketplaceSettings.ReadInt(
                stored, "marketplace.seller_undelivered_limit_new_account"),
            ListingLimit = MarketplaceSettings.ReadInt(stored, "marketplace.listing_limit"),
            ListingLimitNewAccount = MarketplaceSettings.ReadInt(stored, "marketplace.listing_limit_new_account"),
            PriceAboveRatio = MarketplaceSettings.ReadNumber(stored, "marketplace.price_above_ratio"),
            PriceBelowRatio = MarketplaceSettings.ReadNumber(stored, "marketplace.price_below_ratio"),
            ReadsSteamPrices = MarketplaceSettings.ReadFlag(stored, MarketplaceSettings.SteamPriceEnabledKey),
            DormantMinAgeDays = ReadDormantAge(stored),
            DormantValueThreshold = ReadDormantValue(stored),
            // Without the setting nobody is a new account, as in P2P.
            NewAccountSince = limits.NewAccountPeriodDays is { } days ? now.AddDays(-days) : DateTime.MaxValue,
            ScoredAccountsOpenedUntil = now.AddDays(-reputation.MinAccountAgeDays),
            ScoredFromCompletedTransactions = reputation.MinCompletedTransactions,
            CommissionRate = limits.CommissionRate ?? TransactionParamsService.DefaultCommissionRate,
            MinPrice = limits.MinTransactionAmount ?? TransactionParamsService.DefaultMinPrice,
            MaxPrice = limits.MaxTransactionAmount ?? TransactionParamsService.DefaultMaxPrice,
            ApprovalTimeoutMinutes = MarketplaceSettings.ReadInt(stored, "marketplace.approval_timeout_minutes"),
            PaymentTimeoutMinutes = MarketplaceSettings.ReadInt(stored, "marketplace.payment_timeout_minutes"),
            DeliveryTimeoutMinutes = MarketplaceSettings.ReadInt(stored, "marketplace.delivery_timeout_minutes"),
            ListingLifetimeDays = MarketplaceSettings.ReadInt(stored, "marketplace.listing_lifetime_days"),
            SettlementDays = settlement.SettlementDays,
            BuyerLimits = ReadBuyerLimits(stored, string.Empty),
            BuyerLimitsNewAccount = ReadBuyerLimits(stored, NewAccount),
            RefundAddressCooldownHours = ReadRefundCooldown(stored),
            PaymentGraceMinutes = new Dictionary<BlockchainNetwork, int>
            {
                [BlockchainNetwork.ETHEREUM] = MarketplaceSettings.ReadInt(stored, EthereumGraceKey),
                [BlockchainNetwork.TRON] = MarketplaceSettings.ReadInt(stored, TronGraceKey),
            },
        };
    }

    private static BuyerLimits ReadBuyerLimits(IReadOnlyDictionary<string, string?> stored, string suffix)
    {
        var limits = BuyerLimitKeys.Select(key => MarketplaceSettings.ReadInt(stored, key + suffix)).ToArray();
        return new BuyerLimits(limits[0], limits[1], limits[2], limits[3], limits[4]);
    }

    // As BuyerConditions reads it, which decides; this one only tells the buyer beforehand.
    private static int? ReadRefundCooldown(IReadOnlyDictionary<string, string?> stored) =>
        int.TryParse(
            stored.GetValueOrDefault(BuyerConditions.RefundCooldownKey),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) && hours > 0 ? hours : null;

    // Read the way FraudPreCheckService does: an unusable value switches the rule off.
    private static int? ReadDormantAge(IReadOnlyDictionary<string, string?> stored) =>
        int.TryParse(
            stored.GetValueOrDefault(FraudPreCheckService.DormantMinAgeDaysKey),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var days) && days >= 0 ? days : null;

    private static decimal? ReadDormantValue(IReadOnlyDictionary<string, string?> stored) =>
        decimal.TryParse(
            stored.GetValueOrDefault(FraudPreCheckService.DormantValueThresholdKey),
            NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    private static bool IsOpenOnMarketplace(BlockchainNetwork network, IReadOnlyDictionary<string, string?> stored) =>
        network switch
        {
            BlockchainNetwork.TRON => MarketplaceSettings.ReadTronOpen(stored),
            BlockchainNetwork.ETHEREUM => MarketplaceSettings.ReadFlag(stored, MarketplaceSettings.EthereumEnabledKey),
            _ => false,
        };

    private async Task<Dictionary<string, string?>> ReadAsync(string[] keys, CancellationToken cancellationToken) =>
        await _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => keys.Contains(s.Key) && s.IsConfigured)
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
}
