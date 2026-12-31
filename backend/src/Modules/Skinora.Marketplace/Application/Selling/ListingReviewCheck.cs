using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T190, T191 (⚠ PARA) — the one check of a price before it goes on sale (02 §24.2,
/// §24.8): publishing, reopening and a price change all ask here.
/// </summary>
public sealed class ListingReviewCheck
{
    private const MarketplaceReviewReason AboutPrice =
        MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.PRICE_BELOW;

    private readonly AppDbContext _db;

    public ListingReviewCheck(AppDbContext db) => _db = db;

    /// <summary>Whether the price itself is allowed; null when it is.</summary>
    /// <param name="accepted">The networks the listing accepts; at least one open one must take the price.</param>
    public static string? PriceProblem(
        decimal price, IReadOnlyCollection<BlockchainNetwork> accepted, MarketplaceTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        if (price < terms.MinPrice || price > terms.MaxPrice) return TransactionErrorCodes.PriceOutOfRange;
        // Only a listing from before can accept no network that is still open here. It
        // stays hidden, and appears when the network opens.
        var minimums = terms.Networks.Where(n => accepted.Contains(n.Network)).Select(n => n.MinPrice).ToList();
        return minimums.Count > 0 && minimums.All(minimum => price < minimum)
            ? TransactionErrorCodes.NetworkMinAmountNotMet
            : null;
    }

    /// <summary>Whether an admin must look first, at an item that is coming on sale.</summary>
    /// <param name="earlier">The closed listing that is being opened again; null for a new one.</param>
    /// <returns>The review with all of its reasons, or the price that passed the Steam check; null when it could not be made yet.</returns>
    public Task<(ListingReviewRequest? Review, decimal? CheckedPrice)> ForPublishingAsync(
        SellerState seller, string traceKey, string itemName, decimal price, MarketplaceListing? earlier,
        MarketplaceProduct product, MarketplaceTerms terms, DateTime now, CancellationToken cancellationToken) =>
        CheckAsync(seller, traceKey, itemName, price, earlier, onlyPrice: false, product, terms, now, cancellationToken);

    /// <summary>
    /// The same for a new price of a listing on sale. A lower one is only compared with
    /// Steam's price: the other rules are about more money, not less (03 §13.3 step 3).
    /// </summary>
    public Task<(ListingReviewRequest? Review, decimal? CheckedPrice)> ForNewPriceAsync(
        SellerState seller, MarketplaceListing listing, decimal price,
        MarketplaceProduct product, MarketplaceTerms terms, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(product);
        return CheckAsync(
            seller, listing.ItemTraceKey, product.MarketHashName, price, listing, onlyPrice: price < listing.Price,
            product, terms, now, cancellationToken);
    }

    private async Task<(ListingReviewRequest? Review, decimal? CheckedPrice)> CheckAsync(
        SellerState seller, string traceKey, string itemName, decimal price, MarketplaceListing? known, bool onlyPrice,
        MarketplaceProduct product, MarketplaceTerms terms, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seller);
        var steamPrice = SteamPriceRules.UsablePrice(product, now);
        var approved = known?.ApprovedReasons ?? 0;
        var found = ListingReviewRules.PriceReasons(price, steamPrice, terms);

        if (!onlyPrice)
        {
            var removedAt = await _db.Set<MarketplaceListing>()
                .Where(l => l.SellerId == seller.User.Id
                    && l.CloseReason == MarketplaceListingCloseReason.ADMIN_REMOVED
                    && l.ItemTraceKey == traceKey)
                .MaxAsync(l => l.ClosedAt, cancellationToken);
            // An approval covers the removals before it, not one made since.
            if (known?.PublishedAt is not { } publishedAt || removedAt > publishedAt)
                approved &= ~MarketplaceReviewReason.PREVIOUSLY_REMOVED;
            found |= ListingReviewRules.DormantReason(
                price, seller.User.CompletedTransactionCount, seller.User.CreatedAt, terms);
            if (removedAt is not null) found |= MarketplaceReviewReason.PREVIOUSLY_REMOVED;
        }

        var reasons = ListingReviewRules.WithoutApproved(found, price, approved, known?.ApprovedPriceCeiling);
        return (
            reasons == 0 ? null : new ListingReviewRequest(reasons, price, steamPrice, itemName),
            steamPrice is not null && (reasons & AboutPrice) == 0 ? price : null);
    }
}
