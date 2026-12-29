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
}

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
