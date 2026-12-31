using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// Every state change of a listing (05 §12.3.1), in one class (T184, T190). No other
/// code writes <see cref="MarketplaceListing.Status"/>.
/// </summary>
/// <remarks>
/// <para>
/// Runs inside the caller's transaction, with the seller's account row locked
/// (05 §12.5). The caller decides whether the change is wanted (limits, prices,
/// conditions); this class only refuses one the table does not allow. Without a
/// transaction it throws; only <see cref="ExpireAsync"/> needs none.
/// </para>
/// <para>
/// <b>A refusal is an answer, not an error:</b> false, null or 0. The state is asked
/// in the <c>UPDATE</c> itself, because the job that ends listings by time holds no
/// account lock. A caller that has written something else rolls back.
/// </para>
/// </remarks>
public sealed class ListingTransitions
{
    /// <summary>Closed for good (06 §2.36). Every other closed listing can be opened again.</summary>
    public static readonly IReadOnlyList<MarketplaceListingCloseReason> NotReopenable =
    [
        MarketplaceListingCloseReason.SOLD,
        MarketplaceListingCloseReason.REVIEW_REJECTED,
        MarketplaceListingCloseReason.ADMIN_REMOVED,
        MarketplaceListingCloseReason.ACCOUNT_DELETED,
    ];

    private readonly AppDbContext _db;
    private readonly IOutboxService _outbox;

    public ListingTransitions(AppDbContext db, IOutboxService outbox)
    {
        _db = db;
        _outbox = outbox;
    }

    // ---------------- going on sale ----------------

    /// <summary>→ <c>ACTIVE</c>, or → <c>IN_REVIEW</c> when <paramref name="review"/> is given.</summary>
    /// <param name="listing">A new row; its state fields are written here.</param>
    /// <param name="expiresAt">The end when it goes on sale now. In review there is none: the life starts at the approval.</param>
    public async Task PublishAsync(
        MarketplaceListing listing, ListingReviewRequest? review, DateTime expiresAt, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listing);
        RequireTransaction();
        listing.Status = review is null ? MarketplaceListingStatus.ACTIVE : MarketplaceListingStatus.IN_REVIEW;
        listing.PublishedAt = review is null ? nowUtc : null;
        listing.ExpiresAt = review is null ? expiresAt : null;
        _db.Set<MarketplaceListing>().Add(listing);
        await _db.SaveChangesAsync(cancellationToken);
        if (review is not null)
            await OpenReviewAsync(listing.Id, listing.SellerId, review, nowUtc, cancellationToken);
    }

    /// <summary><c>CLOSED</c> → <c>ACTIVE</c> or <c>IN_REVIEW</c>: the same row, price and networks, a new life.</summary>
    /// <param name="item">The item as it was just read; its certificate may have changed since.</param>
    /// <param name="priceCheckedPrice">See <see cref="MarketplaceListing.PriceCheckedPrice"/>.</param>
    /// <returns>False when the listing is not the seller's, not closed, or closed for good.</returns>
    public async Task<bool> ReopenAsync(
        Guid sellerId, Guid listingId, ListedItem item, decimal? priceCheckedPrice, ListingReviewRequest? review,
        DateTime expiresAt, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        RequireTransaction();
        var status = review is null ? MarketplaceListingStatus.ACTIVE : MarketplaceListingStatus.IN_REVIEW;
        DateTime? end = review is null ? expiresAt : null;
        var reopened = await _db.Set<MarketplaceListing>()
            .Where(l => l.Id == listingId && l.SellerId == sellerId && l.ItemAssetId == item.AssetId
                && l.Status == MarketplaceListingStatus.CLOSED
                && l.CloseReason != null && !NotReopenable.Contains(l.CloseReason.Value))
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, status)
                .SetProperty(l => l.CloseReason, (MarketplaceListingCloseReason?)null)
                .SetProperty(l => l.PendingCloseReason, (MarketplaceListingCloseReason?)null)
                .SetProperty(l => l.ClosedAt, (DateTime?)null)
                .SetProperty(l => l.ClosedByAdminId, (Guid?)null)
                .SetProperty(l => l.CloseNote, (string?)null)
                .SetProperty(l => l.PublishedAt, l => status == MarketplaceListingStatus.ACTIVE ? nowUtc : l.PublishedAt)
                .SetProperty(l => l.ExpiresAt, end)
                .SetProperty(l => l.ExpiryNoticeSentAt, (DateTime?)null)
                .SetProperty(l => l.PriceCheckedPrice, priceCheckedPrice)
                .SetProperty(l => l.ItemClassId, item.ClassId)
                .SetProperty(l => l.ItemInstanceId, item.InstanceId)
                .SetProperty(l => l.ItemCertificate, item.Certificate)
                .SetProperty(l => l.ItemTraceKey, item.TraceKey)
                .SetProperty(l => l.UpdatedAt, nowUtc),
                cancellationToken) == 1;
        if (reopened && review is not null)
            await OpenReviewAsync(listingId, sellerId, review, nowUtc, cancellationToken);
        return reopened;
    }

    // ---------------- while on sale ----------------

    /// <summary><c>ACTIVE</c> → <c>ACTIVE</c>: a new price that passed its checks. The end does not move.</summary>
    /// <param name="expectedPrice">The price the seller was looking at.</param>
    public async Task<bool> ChangePriceAsync(
        Guid sellerId, Guid listingId, decimal expectedPrice, decimal price, decimal? priceCheckedPrice,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return await OnSale(listingId, nowUtc)
            .Where(l => l.SellerId == sellerId && l.Price == expectedPrice)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Price, price)
                .SetProperty(l => l.PriceCheckedPrice, priceCheckedPrice)
                .SetProperty(l => l.UpdatedAt, nowUtc),
                cancellationToken) == 1;
    }

    /// <summary><c>ACTIVE</c> → <c>ACTIVE</c>: a new end.</summary>
    /// <returns>False also for one whose time has already run out; that one is reopened.</returns>
    public async Task<bool> ExtendAsync(
        Guid sellerId, Guid listingId, DateTime expiresAt, DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return await OnSale(listingId, nowUtc)
            .Where(l => l.SellerId == sellerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.ExpiresAt, expiresAt)
                .SetProperty(l => l.ExpiryNoticeSentAt, (DateTime?)null)
                .SetProperty(l => l.UpdatedAt, nowUtc),
                cancellationToken) == 1;
    }

    // ---------------- review ----------------

    /// <summary>
    /// <c>ACTIVE</c> → <c>IN_REVIEW</c>, at the review's price. A <c>RESERVED</c> listing
    /// keeps its state and its price: only the review opens, and the listing goes to it
    /// when the order has ended.
    /// </summary>
    /// <returns>
    /// False when the listing is in another state or has another price, already waits for a
    /// review, or closes after its order anyway because an admin has decided so.
    /// </returns>
    public async Task<bool> SendToReviewAsync(
        Guid listingId, decimal expectedPrice, ListingReviewRequest review, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);
        RequireTransaction();
        if (await FindPendingReviewAsync(listingId, cancellationToken) is not null) return false;

        var sent = await OnSale(listingId, nowUtc)
            .Where(l => l.Price == expectedPrice)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, MarketplaceListingStatus.IN_REVIEW)
                .SetProperty(l => l.Price, review.Price)
                .SetProperty(l => l.ExpiresAt, (DateTime?)null)
                .SetProperty(l => l.UpdatedAt, nowUtc),
                cancellationToken) == 1;
        // Nothing but the review is written for a reserved listing, and its price must
        // be the one under review.
        if (!sent && !await _db.Set<MarketplaceListing>().AnyAsync(
                l => l.Id == listingId && l.Status == MarketplaceListingStatus.RESERVED && l.PendingCloseReason == null
                    && l.Price == expectedPrice && l.Price == review.Price, cancellationToken))
            return false;

        var sellerId = await _db.Set<MarketplaceListing>()
            .Where(l => l.Id == listingId).Select(l => l.SellerId).SingleAsync(cancellationToken);
        await OpenReviewAsync(listingId, sellerId, review, nowUtc, cancellationToken);
        return true;
    }

    /// <summary>
    /// An admin approves the pending review. <c>IN_REVIEW</c> → <c>ACTIVE</c>, whose life
    /// starts now; a <c>RESERVED</c> listing keeps its state. Both remember the approved
    /// price and reasons.
    /// </summary>
    /// <param name="note">For the other admins; the seller is not told.</param>
    /// <returns>False when no review is pending.</returns>
    public async Task<bool> ApproveReviewAsync(
        Guid listingId, Guid adminId, string? note, DateTime expiresAt, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (await FindPendingReviewAsync(listingId, cancellationToken) is not { } review
            || await FindReviewedAsync(listingId, cancellationToken) is not { } listing)
            return false;

        const MarketplaceReviewReason aboutPrice = MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.PRICE_BELOW;
        var ceiling = review.PriceAtOpen ?? listing.Price;
        // An earlier approval at a lower price says nothing about this one.
        var approved = listing.ApprovedPriceCeiling >= ceiling ? listing.ApprovedReasons | review.Reasons : review.Reasons;
        var checkedPrice = (review.Reasons & aboutPrice) != 0 ? ceiling : listing.PriceCheckedPrice;
        var goesOnSale = listing.Status == MarketplaceListingStatus.IN_REVIEW;
        var updated = await _db.Set<MarketplaceListing>()
            .Where(l => l.Id == listingId && l.Status == listing.Status)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, goesOnSale ? MarketplaceListingStatus.ACTIVE : listing.Status)
                .SetProperty(l => l.PublishedAt, l => goesOnSale ? nowUtc : l.PublishedAt)
                .SetProperty(l => l.ExpiresAt, l => goesOnSale ? expiresAt : l.ExpiresAt)
                .SetProperty(l => l.ExpiryNoticeSentAt, l => goesOnSale ? null : l.ExpiryNoticeSentAt)
                .SetProperty(l => l.ApprovedPriceCeiling, ceiling)
                .SetProperty(l => l.ApprovedReasons, approved)
                .SetProperty(l => l.PriceCheckedPrice, checkedPrice)
                .SetProperty(l => l.UpdatedAt, nowUtc),
                cancellationToken);
        return updated == 1
            && await DecideReviewAsync(
                review.Id, MarketplaceReviewStatus.APPROVED, adminId, note, nowUtc, cancellationToken);
    }

    /// <summary>
    /// An admin rejects the pending review. <c>IN_REVIEW</c> → <c>CLOSED</c>. A
    /// <c>RESERVED</c> listing keeps its state and its order; it closes when the order
    /// has ended. An admin's removal already waiting there stays.
    /// </summary>
    /// <param name="note">Why; the seller reads it.</param>
    /// <returns>False when no review is pending.</returns>
    public async Task<bool> RejectReviewAsync(
        Guid listingId, Guid adminId, string note, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        RequireTransaction();
        if (await FindPendingReviewAsync(listingId, cancellationToken) is not { } review
            || await FindReviewedAsync(listingId, cancellationToken) is not { } listing)
            return false;

        if (listing.Status == MarketplaceListingStatus.IN_REVIEW)
            await CloseByAdminAsync(
                listingId, MarketplaceListingCloseReason.REVIEW_REJECTED, adminId, note, nowUtc, cancellationToken);
        else if (listing.PendingCloseReason != MarketplaceListingCloseReason.ADMIN_REMOVED)
            await CloseAfterItsOrderAsync(
                listingId, MarketplaceListingCloseReason.REVIEW_REJECTED, adminId, note, nowUtc, cancellationToken);
        return await DecideReviewAsync(
            review.Id, MarketplaceReviewStatus.REJECTED, adminId, note, nowUtc, cancellationToken);
    }

    // ---------------- order ----------------

    /// <summary>
    /// <c>ACTIVE</c> → <c>RESERVED</c>. ⚠ PARA: only at the price the buyer saw. Whether
    /// the listing is visible is the caller's question (<see cref="IListingPublication"/>).
    /// </summary>
    public async Task<bool> ReserveAsync(
        Guid listingId, Guid orderId, decimal priceSeen, DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return await OnSale(listingId, nowUtc)
            .Where(l => l.Price == priceSeen)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, MarketplaceListingStatus.RESERVED)
                .SetProperty(l => l.ActiveOrderId, orderId)
                .SetProperty(l => l.UpdatedAt, nowUtc),
                cancellationToken) == 1;
    }

    /// <summary>
    /// The order ended for a reason that gives the listing back (02 §24.4). It returns to
    /// sale unless something happened meanwhile; the first that applies wins: an admin's
    /// decision closes it, a private sale closes it, its time ran out, a review waits.
    /// </summary>
    /// <returns>
    /// The listing's new state. Null when it is not reserved by this order, or the order's
    /// own transaction is still open: then nothing changes.
    /// </returns>
    public async Task<MarketplaceListingStatus?> ReturnFromOrderAsync(
        Guid listingId, Guid orderId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (await ReservedBy(listingId, orderId).AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            is not { } listing)
            return null;

        var openTransactions = await _db.Set<Transaction>()
            .Where(t => t.SellerId == listing.SellerId && t.ItemAssetId == listing.ItemAssetId
                && !TransactionStatusSets.Terminal.Contains(t.Status))
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);
        // ⚠ PARA — the order that "ended" still runs: the item is not free.
        if (openTransactions.Contains(orderId)) return null;

        MarketplaceListingCloseReason? closing =
            listing.PendingCloseReason is { } decided ? decided
            : openTransactions.Count > 0 ? MarketplaceListingCloseReason.MOVED_TO_PRIVATE_SALE
            : listing.ExpiresAt <= nowUtc ? MarketplaceListingCloseReason.EXPIRED
            : null;
        if (closing is { } reason)
        {
            if (await CloseAsync(ReservedBy(listingId, orderId), reason, nowUtc, cancellationToken) == 0) return null;
            await WithdrawReviewsAsync(r => r.ListingId == listingId, nowUtc, cancellationToken);
            return MarketplaceListingStatus.CLOSED;
        }

        var waits = await FindPendingReviewAsync(listingId, cancellationToken) is not null;
        var status = waits ? MarketplaceListingStatus.IN_REVIEW : MarketplaceListingStatus.ACTIVE;
        var returned = await ReservedBy(listingId, orderId).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Status, status)
            .SetProperty(l => l.ActiveOrderId, (Guid?)null)
            .SetProperty(l => l.ExpiresAt, l => waits ? null : l.ExpiresAt)
            .SetProperty(l => l.UpdatedAt, nowUtc),
            cancellationToken);
        return returned == 1 ? status : null;
    }

    /// <summary>
    /// <c>RESERVED</c> → <c>CLOSED</c>: the item was delivered (<c>SOLD</c>), or the order
    /// ended for a reason that does not give the listing back. An admin's waiting decision
    /// is the reason then, but not after a delivery.
    /// </summary>
    public async Task<bool> CloseWithOrderAsync(
        Guid listingId, Guid orderId, MarketplaceListingCloseReason reason, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (await ReservedBy(listingId, orderId).AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            is not { } listing)
            return false;

        var written = reason == MarketplaceListingCloseReason.SOLD ? reason : listing.PendingCloseReason ?? reason;
        if (await CloseAsync(ReservedBy(listingId, orderId), written, nowUtc, cancellationToken) == 0) return false;
        await WithdrawReviewsAsync(r => r.ListingId == listingId, nowUtc, cancellationToken);
        return true;
    }

    /// <summary>The delivery was taken back later: <c>SOLD</c> becomes <c>SELLER_DID_NOT_DELIVER</c>.</summary>
    public async Task<bool> RevertSoldAsync(Guid listingId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return await _db.Set<MarketplaceListing>()
            .Where(l => l.Id == listingId && l.Status == MarketplaceListingStatus.CLOSED
                && l.CloseReason == MarketplaceListingCloseReason.SOLD)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.CloseReason, MarketplaceListingCloseReason.SELLER_DID_NOT_DELIVER)
                .SetProperty(l => l.UpdatedAt, nowUtc),
                cancellationToken) == 1;
    }

    // ---------------- closing ----------------

    /// <summary>The seller takes it down. Not while it has an order: that is cancelled first (02 §24.2).</summary>
    public Task<bool> RemoveBySellerAsync(
        Guid sellerId, Guid listingId, DateTime nowUtc, CancellationToken cancellationToken) =>
        CloseOneAsync(
            l => l.Id == listingId && l.SellerId == sellerId,
            listingId, MarketplaceListingCloseReason.SELLER_REMOVED, nowUtc, cancellationToken);

    /// <summary>The item is gone or may no longer be sold.</summary>
    /// <param name="reason"><c>ITEM_NOT_FOUND</c> or <c>ITEM_NOT_ELIGIBLE</c>.</param>
    public Task<bool> CloseUnsellableAsync(
        Guid listingId, MarketplaceListingCloseReason reason, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (reason is not (MarketplaceListingCloseReason.ITEM_NOT_FOUND or MarketplaceListingCloseReason.ITEM_NOT_ELIGIBLE))
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a reason about the item.");
        return CloseOneAsync(l => l.Id == listingId, listingId, reason, nowUtc, cancellationToken);
    }

    /// <summary>Its time has run out. The end is asked again: an extended or reopened listing stays.</summary>
    /// <remarks>The one closing that needs no account lock, and no open transaction.</remarks>
    public async Task<bool> ExpireAsync(Guid listingId, DateTime nowUtc, CancellationToken cancellationToken) =>
        await CloseAsync(
            _db.Set<MarketplaceListing>().Where(l => l.Id == listingId
                && l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt <= nowUtc),
            MarketplaceListingCloseReason.EXPIRED, nowUtc, cancellationToken) == 1;

    /// <summary>
    /// An admin takes it down. A <c>RESERVED</c> listing keeps its state and its order; it
    /// closes when the order has ended, and this reason replaces a rejected review's. In
    /// every state a pending review ends here: there is nothing left to decide.
    /// </summary>
    /// <param name="note">Why; the seller reads it.</param>
    /// <returns>False when it is closed already.</returns>
    public async Task<bool> RemoveByAdminAsync(
        Guid listingId, Guid adminId, string note, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        RequireTransaction();
        if (!await CloseByAdminAsync(
                listingId, MarketplaceListingCloseReason.ADMIN_REMOVED, adminId, note, nowUtc, cancellationToken)
            && !await CloseAfterItsOrderAsync(
                listingId, MarketplaceListingCloseReason.ADMIN_REMOVED, adminId, note, nowUtc, cancellationToken))
            return false;
        await WithdrawReviewsAsync(r => r.ListingId == listingId, nowUtc, cancellationToken);
        return true;
    }

    /// <summary>
    /// The seller is opening a P2P transaction for the item: a listing for sale or
    /// in review closes. A <c>RESERVED</c> one stays — its order has just ended,
    /// and the step that would return it to sale finds the transaction instead.
    /// </summary>
    /// <returns>The closed listing, or null when there was none.</returns>
    public async Task<Guid?> MoveToPrivateSaleAsync(
        Guid sellerId, string itemAssetId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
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
        RequireTransaction();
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
    /// <c>RESERVED</c> one whose order has just ended, and every pending review ends, also
    /// the one of the seller himself: nobody is left to decide about.
    /// </summary>
    public async Task CloseForDeletedAccountAsync(
        Guid sellerId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
        await CloseAsync(
            _db.Set<MarketplaceListing>().Where(l =>
                l.SellerId == sellerId && l.Status != MarketplaceListingStatus.CLOSED),
            MarketplaceListingCloseReason.ACCOUNT_DELETED, nowUtc, cancellationToken);
        // First, while the review is still pending: a rejected one stays as it was decided (06 §9.11).
        await _db.Set<MarketplaceAccount>()
            .Where(a => a.UserId == sellerId && _db.Set<MarketplaceReview>().Any(r =>
                r.Id == a.ActiveSellerReviewId && r.Status == MarketplaceReviewStatus.PENDING))
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.ActiveSellerReviewId, (Guid?)null)
                .SetProperty(a => a.UpdatedAt, nowUtc), cancellationToken);
        await WithdrawReviewsAsync(r => r.SellerId == sellerId, nowUtc, cancellationToken);
    }

    // ---------------- shared steps ----------------

    private void RequireTransaction()
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A listing changes state inside the transaction that holds the account lock.");
    }

    /// <summary>For sale and not past its end, even if the job has not closed it yet.</summary>
    private IQueryable<MarketplaceListing> OnSale(Guid listingId, DateTime nowUtc) =>
        _db.Set<MarketplaceListing>().Where(l => l.Id == listingId
            && l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt > nowUtc);

    private IQueryable<MarketplaceListing> ReservedBy(Guid listingId, Guid orderId) =>
        _db.Set<MarketplaceListing>().Where(l => l.Id == listingId
            && l.Status == MarketplaceListingStatus.RESERVED && l.ActiveOrderId == orderId);

    private async Task<bool> CloseOneAsync(
        System.Linq.Expressions.Expression<Func<MarketplaceListing, bool>> which, Guid listingId,
        MarketplaceListingCloseReason reason, DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (await CloseAsync(
                _db.Set<MarketplaceListing>().Where(which).Where(l =>
                    l.Status == MarketplaceListingStatus.ACTIVE || l.Status == MarketplaceListingStatus.IN_REVIEW),
                reason, nowUtc, cancellationToken) == 0)
            return false;
        await WithdrawReviewsAsync(r => r.ListingId == listingId, nowUtc, cancellationToken);
        return true;
    }

    /// <summary>In one statement: the row must never be closed by an admin without the admin (06 §9.6).</summary>
    private async Task<bool> CloseByAdminAsync(
        Guid listingId, MarketplaceListingCloseReason reason, Guid adminId, string note, DateTime nowUtc,
        CancellationToken cancellationToken) =>
        await _db.Set<MarketplaceListing>()
            .Where(l => l.Id == listingId
                && (l.Status == MarketplaceListingStatus.ACTIVE || l.Status == MarketplaceListingStatus.IN_REVIEW))
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.Status, MarketplaceListingStatus.CLOSED)
                .SetProperty(l => l.CloseReason, reason)
                .SetProperty(l => l.ClosedAt, nowUtc)
                .SetProperty(l => l.ClosedByAdminId, adminId)
                .SetProperty(l => l.CloseNote, note)
                .SetProperty(l => l.UpdatedAt, nowUtc),
                cancellationToken) == 1;

    /// <summary>Keeps an admin's decision on a <c>RESERVED</c> listing until its order ends.</summary>
    private async Task<bool> CloseAfterItsOrderAsync(
        Guid listingId, MarketplaceListingCloseReason reason, Guid adminId, string note, DateTime nowUtc,
        CancellationToken cancellationToken) =>
        await _db.Set<MarketplaceListing>()
            .Where(l => l.Id == listingId && l.Status == MarketplaceListingStatus.RESERVED)
            .ExecuteUpdateAsync(s => s
                .SetProperty(l => l.PendingCloseReason, reason)
                .SetProperty(l => l.ClosedByAdminId, adminId)
                .SetProperty(l => l.CloseNote, note)
                .SetProperty(l => l.UpdatedAt, nowUtc),
                cancellationToken) == 1;

    private Task<MarketplaceListing?> FindReviewedAsync(Guid listingId, CancellationToken cancellationToken) =>
        _db.Set<MarketplaceListing>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == listingId
            && (l.Status == MarketplaceListingStatus.IN_REVIEW || l.Status == MarketplaceListingStatus.RESERVED),
            cancellationToken);

    private Task<MarketplaceReview?> FindPendingReviewAsync(Guid listingId, CancellationToken cancellationToken) =>
        _db.Set<MarketplaceReview>().AsNoTracking().SingleOrDefaultAsync(
            r => r.ListingId == listingId && r.Status == MarketplaceReviewStatus.PENDING, cancellationToken);

    /// <summary>The review and the event that tells the seller and the admins, in the same transaction.</summary>
    private async Task OpenReviewAsync(
        Guid listingId, Guid sellerId, ListingReviewRequest request, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // 06 §9.6 — "high volume" is about the seller, never about one listing.
        const MarketplaceReviewReason aboutListing =
            MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.PRICE_BELOW
            | MarketplaceReviewReason.DORMANT_ACCOUNT | MarketplaceReviewReason.PREVIOUSLY_REMOVED;
        if (request.Reasons == 0 || (request.Reasons & ~aboutListing) != 0)
            throw new ArgumentOutOfRangeException(nameof(request), request.Reasons, "Not a reason to review a listing.");

        var review = new MarketplaceReview
        {
            Id = Guid.NewGuid(),
            SellerId = sellerId,
            ListingId = listingId,
            Reasons = request.Reasons,
            Status = MarketplaceReviewStatus.PENDING,
            PriceAtOpen = request.Price,
            SteamPriceAtOpen = request.SteamPrice,
        };
        _db.Set<MarketplaceReview>().Add(review);
        await _outbox.PublishAsync(
            new MarketplaceReviewOpenedEvent(
                Guid.NewGuid(), review.Id, listingId, sellerId, request.ItemName, request.Reasons, nowUtc),
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> DecideReviewAsync(
        Guid reviewId, MarketplaceReviewStatus decision, Guid adminId, string? note, DateTime nowUtc,
        CancellationToken cancellationToken) =>
        await _db.Set<MarketplaceReview>()
            .Where(r => r.Id == reviewId && r.Status == MarketplaceReviewStatus.PENDING)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, decision)
                .SetProperty(r => r.DecidedAt, nowUtc)
                .SetProperty(r => r.DecidedByAdminId, adminId)
                .SetProperty(r => r.DecisionNote, note)
                .SetProperty(r => r.UpdatedAt, nowUtc),
                cancellationToken) == 1;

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

/// <summary>Why a listing must be looked at, and what the admin compares (06 §3.35).</summary>
/// <param name="Reasons">All that apply; never 0.</param>
/// <param name="Price">The price under review.</param>
/// <param name="SteamPrice">Null when Steam's price is not known.</param>
/// <param name="ItemName">Steam market name, for the notifications.</param>
public sealed record ListingReviewRequest(
    MarketplaceReviewReason Reasons, decimal Price, decimal? SteamPrice, string ItemName);
