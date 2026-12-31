using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// T189 — the settings, limits and network states one marketplace request works
/// with, read once at its start (05 §12.11: they enter the query as parameters).
/// </summary>
public sealed record MarketplaceTerms
{
    public required DateTime Now { get; init; }
    public required bool IsOpen { get; init; }

    /// <summary>The networks open on the marketplace, in enum order.</summary>
    public required IReadOnlyList<MarketplaceNetworkTerms> Networks { get; init; }

    /// <summary>A payout address changed after this moment is still in its waiting time (02 §12.3).</summary>
    public required DateTime PayoutAddressUsableSince { get; init; }

    /// <summary>Listings a seller may have open: on sale, hidden or in review (02 §24.6).</summary>
    public required int ListingLimit { get; init; }
    public required int ListingLimitNewAccount { get; init; }

    /// <summary>02 §24.2 "Fiyat sapması": 1.00 = more than twice the Steam price goes to review.</summary>
    public required decimal PriceAboveRatio { get; init; }

    /// <summary>0.60 = more than 60 % under the Steam price goes to review.</summary>
    public required decimal PriceBelowRatio { get; init; }

    /// <summary>The dormant account rule shared with P2P (02 §14.4); off without both values.</summary>
    public required int? DormantMinAgeDays { get; init; }
    public required decimal? DormantValueThreshold { get; init; }

    /// <summary>Whether Steam prices are being read at all (08 §11.9).</summary>
    public required bool ReadsSteamPrices { get; init; }

    /// <summary>Orders the seller may have approved and not delivered (02 §24.6).</summary>
    public required int SellerOrderLimit { get; init; }
    public required int SellerOrderLimitNewAccount { get; init; }

    /// <summary>An account opened after this moment is new (02 §14.3).</summary>
    public required DateTime NewAccountSince { get; init; }

    /// <summary>02 §13 — below these a seller has no score.</summary>
    public required DateTime ScoredAccountsOpenedUntil { get; init; }
    public required int ScoredFromCompletedTransactions { get; init; }

    public required decimal CommissionRate { get; init; }
    public required decimal MinPrice { get; init; }
    public required decimal MaxPrice { get; init; }
    public required int ApprovalTimeoutMinutes { get; init; }
    public required int PaymentTimeoutMinutes { get; init; }
    public required int DeliveryTimeoutMinutes { get; init; }
    public required int ListingLifetimeDays { get; init; }
    public required int SettlementDays { get; init; }

    /// <summary>What a buyer may do (02 §24.6; T193).</summary>
    public required BuyerLimits BuyerLimits { get; init; }
    public required BuyerLimits BuyerLimitsNewAccount { get; init; }

    /// <summary>02 §12.3 — how long a changed refund address waits; null = it does not.</summary>
    public required int? RefundAddressCooldownHours { get; init; }

    /// <summary>How long a payment made in time may take to become final (05 §12.7).</summary>
    public required IReadOnlyDictionary<BlockchainNetwork, int> PaymentGraceMinutes { get; init; }
}

/// <param name="OpenOrders">Waiting for the seller and waiting for the payment, together.</param>
/// <param name="PendingPerSeller">Orders waiting for the approval of one seller.</param>
/// <param name="PreapprovalCloses">Closed within 24 hours before the approval, by the buyer or because of the buyer.</param>
/// <param name="Unpaid">Ended within 24 hours after the approval without a payment.</param>
/// <param name="FailedAttempts">Within an hour, because of the buyer's own account or address.</param>
public sealed record BuyerLimits(
    int OpenOrders, int PendingPerSeller, int PreapprovalCloses, int Unpaid, int FailedAttempts);

/// <param name="HasRoom">False when the payout queue limit or the order cap (02 §24.7) has closed the network.</param>
/// <param name="MinPrice">The network's own minimum price (02 §4.2); 0 when it has none.</param>
public sealed record MarketplaceNetworkTerms(BlockchainNetwork Network, bool HasRoom, decimal MinPrice);

/// <summary>Reads <see cref="MarketplaceTerms"/> from the database, uncached (05 §12.13).</summary>
public interface IMarketplaceTermsProvider
{
    /// <summary>The marketplace's single on/off switch.</summary>
    Task<bool> IsOpenAsync(CancellationToken cancellationToken);

    Task<MarketplaceTerms> GetAsync(CancellationToken cancellationToken);
}
