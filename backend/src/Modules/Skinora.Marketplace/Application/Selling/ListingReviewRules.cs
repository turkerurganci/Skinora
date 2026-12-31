using Skinora.Marketplace.Application.Listings;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Calculations;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T190 — why a listing waits for an admin instead of going on sale (02 §24.2, §24.8).
/// All reasons are found, not only the first (03 §13.17).
/// </summary>
public static class ListingReviewRules
{
    /// <summary>
    /// ⚠ PARA — the price against Steam's. Exactly on a threshold passes. Without a
    /// Steam price there is nothing to compare: the check waits for the price (T192).
    /// </summary>
    public static MarketplaceReviewReason PriceReasons(decimal price, decimal? steamPrice, MarketplaceTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        if (steamPrice is not { } steam) return 0;
        if (price > steam * (1m + terms.PriceAboveRatio)) return MarketplaceReviewReason.PRICE_ABOVE;
        if (price < steam * (1m - terms.PriceBelowRatio)) return MarketplaceReviewReason.PRICE_BELOW;
        return 0;
    }

    /// <summary>02 §14.4 — P2P's rule, over the completed transactions of both channels (06 §9.10).</summary>
    public static MarketplaceReviewReason DormantReason(
        decimal price, int completedTransactions, DateTime accountOpenedAt, MarketplaceTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return terms is { DormantMinAgeDays: { } minAge, DormantValueThreshold: { } threshold }
            && FraudDetectionCalculator.IsDormantAnomaly(
                completedTransactions, Math.Max(0, (int)(terms.Now - accountOpenedAt).TotalDays), price, minAge, threshold)
                ? MarketplaceReviewReason.DORMANT_ACCOUNT
                : 0;
    }

    /// <summary>
    /// What an admin has already approved on this listing is not asked again at the
    /// approved price or below — except "too cheap" (06 §3.32 <c>ApprovedReasons</c>).
    /// </summary>
    public static MarketplaceReviewReason WithoutApproved(
        MarketplaceReviewReason reasons, decimal price, MarketplaceReviewReason approved, decimal? approvedCeiling) =>
        approvedCeiling is { } ceiling && price <= ceiling
            ? reasons & ~(approved & ~MarketplaceReviewReason.PRICE_BELOW)
            : reasons;

    /// <summary>
    /// The seller's words for them (07 MK8). The dormant account rule is not named:
    /// knowing it would show how to go around it.
    /// </summary>
    public static IReadOnlyList<string> ForSeller(MarketplaceReviewReason reasons)
    {
        var names = new List<string>();
        if ((reasons & (MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.PRICE_BELOW)) != 0)
            names.Add("PRICE");
        if (reasons.HasFlag(MarketplaceReviewReason.PREVIOUSLY_REMOVED))
            names.Add("PREVIOUSLY_REMOVED");
        if (reasons.HasFlag(MarketplaceReviewReason.DORMANT_ACCOUNT))
            names.Add("GENERAL");
        return names;
    }
}
