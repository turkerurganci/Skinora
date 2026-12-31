using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// The state changes of a listing (05 §12.3.1), in one class. T184 brought the
/// two that other modules cause; the rest join them here.
/// </summary>
/// <remarks>Runs inside the caller's transaction, with the seller's account row locked (05 §12.5).</remarks>
public sealed class ListingTransitions
{
    private readonly AppDbContext _db;

    public ListingTransitions(AppDbContext db) => _db = db;

    /// <summary>
    /// The seller is opening a P2P transaction for the item: a listing for sale or
    /// in review closes. A <c>RESERVED</c> one stays — its order has just ended,
    /// and the step that would return it to sale finds the transaction instead.
    /// </summary>
    /// <returns>The closed listing, or null when there was none.</returns>
    public async Task<Guid?> MoveToPrivateSaleAsync(
        Guid sellerId, string itemAssetId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var listingId = await _db.Set<MarketplaceListing>()
            .Where(l => l.SellerId == sellerId && l.ItemAssetId == itemAssetId
                && (l.Status == MarketplaceListingStatus.ACTIVE || l.Status == MarketplaceListingStatus.IN_REVIEW))
            .Select(l => (Guid?)l.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (listingId is null) return null;

        // Status is asked again: a job that closes listings by time holds no
        // account lock, and its reason must not be overwritten.
        var closed = await CloseAsync(
            _db.Set<MarketplaceListing>().Where(l => l.Id == listingId
                && (l.Status == MarketplaceListingStatus.ACTIVE || l.Status == MarketplaceListingStatus.IN_REVIEW)),
            MarketplaceListingCloseReason.MOVED_TO_PRIVATE_SALE, nowUtc, cancellationToken);
        if (closed == 0) return null;

        await WithdrawReviewsAsync(r => r.ListingId == listingId, nowUtc, cancellationToken);
        return listingId;
    }

    /// <summary>
    /// The seller's inventory was read in full: a listing for sale or in review
    /// whose item is not in it closes. A <c>RESERVED</c> one stays, its item may
    /// already be with the buyer; its order decides.
    /// </summary>
    /// <param name="presentAssetIds">Every item of a complete read. Never call this after a failed one.</param>
    /// <returns>How many listings closed.</returns>
    public async Task<int> CloseMissingItemsAsync(
        Guid sellerId, IReadOnlySet<string> presentAssetIds, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(presentAssetIds);
        var open = await _db.Set<MarketplaceListing>()
            .Where(l => l.SellerId == sellerId
                && (l.Status == MarketplaceListingStatus.ACTIVE || l.Status == MarketplaceListingStatus.IN_REVIEW))
            .OrderBy(l => l.Id)
            .Select(l => new { l.Id, l.ItemAssetId })
            .ToListAsync(cancellationToken);
        var missing = open.Where(l => !presentAssetIds.Contains(l.ItemAssetId)).Select(l => l.Id).ToList();
        if (missing.Count == 0) return 0;

        // Status is asked again for the same reason as above.
        var closed = await CloseAsync(
            _db.Set<MarketplaceListing>().Where(l => missing.Contains(l.Id)
                && (l.Status == MarketplaceListingStatus.ACTIVE || l.Status == MarketplaceListingStatus.IN_REVIEW)),
            MarketplaceListingCloseReason.ITEM_NOT_FOUND, nowUtc, cancellationToken);
        await WithdrawReviewsAsync(
            r => r.ListingId != null && _db.Set<MarketplaceListing>().Any(l => l.Id == r.ListingId
                && missing.Contains(l.Id) && l.CloseReason == MarketplaceListingCloseReason.ITEM_NOT_FOUND),
            nowUtc, cancellationToken);
        return closed;
    }

    /// <summary>
    /// The seller's account is being deleted: every open listing closes, also a
    /// <c>RESERVED</c> one whose order has just ended.
    /// </summary>
    public async Task CloseForDeletedAccountAsync(
        Guid sellerId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await CloseAsync(
            _db.Set<MarketplaceListing>().Where(l =>
                l.SellerId == sellerId && l.Status != MarketplaceListingStatus.CLOSED),
            MarketplaceListingCloseReason.ACCOUNT_DELETED, nowUtc, cancellationToken);
        await WithdrawReviewsAsync(
            r => r.SellerId == sellerId && r.ListingId != null, nowUtc, cancellationToken);
    }

    private static Task<int> CloseAsync(
        IQueryable<MarketplaceListing> listings,
        MarketplaceListingCloseReason reason,
        DateTime nowUtc,
        CancellationToken cancellationToken) =>
        listings.ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Status, MarketplaceListingStatus.CLOSED)
            .SetProperty(l => l.CloseReason, reason)
            .SetProperty(l => l.PendingCloseReason, (MarketplaceListingCloseReason?)null)
            .SetProperty(l => l.ClosedAt, nowUtc)
            .SetProperty(l => l.ActiveOrderId, (Guid?)null)
            .SetProperty(l => l.UpdatedAt, nowUtc),
            cancellationToken);

    /// <summary>A review nobody decided has no listing left to decide about.</summary>
    private Task WithdrawReviewsAsync(
        System.Linq.Expressions.Expression<Func<MarketplaceReview, bool>> which,
        DateTime nowUtc,
        CancellationToken cancellationToken) =>
        _db.Set<MarketplaceReview>()
            .Where(r => r.Status == MarketplaceReviewStatus.PENDING)
            .Where(which)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, MarketplaceReviewStatus.WITHDRAWN)
                .SetProperty(r => r.UpdatedAt, nowUtc),
                cancellationToken);
}
