using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>T191 — a listing as its seller finds it.</summary>
internal static class ListingStates
{
    /// <summary>
    /// Why a listing is not on sale; null when it is (hidden or not). One whose time has
    /// run out is closed, even if the job has not written it yet.
    /// </summary>
    public static string? WhyNotOnSale(MarketplaceListing listing, DateTime nowUtc) => listing.Status switch
    {
        MarketplaceListingStatus.RESERVED => "HAS_ORDER",
        MarketplaceListingStatus.IN_REVIEW => "IN_REVIEW",
        MarketplaceListingStatus.ACTIVE when listing.ExpiresAt > nowUtc => null,
        _ => SellingCodes.ListingClosed,
    };
}

/// <summary>T191 — a longer life for listings (MK10) and taking one down (MK11); 03 §13.4.</summary>
public interface IListingKeeper
{
    Task<SellingAnswer<ExtendedDto>> ExtendAsync(
        Guid sellerId, ExtendRequest? request, CancellationToken cancellationToken);

    /// <summary>Also while the marketplace is closed.</summary>
    /// <param name="listingId">Null for text that is not an id: there is no such listing.</param>
    Task<SellingAnswer<RemovedListingDto>> RemoveAsync(
        Guid sellerId, Guid? listingId, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IListingKeeper"/>
public sealed class ListingKeeper : IListingKeeper
{
    private readonly AppDbContext _db;
    private readonly SellerEntry _entry;
    private readonly SellerLock _lock;
    private readonly ListingTransitions _listings;
    private readonly TimeProvider _clock;
    private readonly ILogger<ListingKeeper> _logger;

    public ListingKeeper(
        AppDbContext db,
        SellerEntry entry,
        SellerLock sellerLock,
        ListingTransitions listings,
        TimeProvider clock,
        ILogger<ListingKeeper> logger)
    {
        _db = db;
        _entry = entry;
        _lock = sellerLock;
        _listings = listings;
        _clock = clock;
        _logger = logger;
    }

    public Task<SellingAnswer<ExtendedDto>> ExtendAsync(
        Guid sellerId, ExtendRequest? request, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => ExtendCoreAsync(sellerId, request, cancellationToken));

    private async Task<SellingAnswer<ExtendedDto>> ExtendCoreAsync(
        Guid sellerId, ExtendRequest? request, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<ExtendedDto>() is { } ended) return ended;
        var terms = entry.Terms;

        List<Guid> ids;
        switch (request)
        {
            case { All: true, ListingIds: null }:
                ids = await DeadlockRetry.RunAsync(ct => _db.Set<MarketplaceListing>()
                    .Where(l => l.SellerId == sellerId && l.Status != MarketplaceListingStatus.CLOSED
                        && !(l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt <= terms.Now))
                    .OrderBy(l => l.Id).Select(l => l.Id).ToListAsync(ct), cancellationToken);
                break;
            case { All: not true, ListingIds: { Count: > 0 and <= ListingPublisher.MaxItems } asked }:
                ids = asked.Distinct().ToList();
                break;
            default:
                return SellingAnswer<ExtendedDto>.Refused(TransactionErrorCodes.ValidationError);
        }

        // One end for the whole request, however long it takes.
        var expiresAt = terms.Now.AddDays(terms.ListingLifetimeDays);
        var parts = ids.Chunk(ListingPublisher.MaxItems).ToArray();
        var done = new Part?[parts.Length];
        var stop = await SellerRowWriter.WriteAsync(
            done, (i, ct) => ExtendPartAsync(sellerId, parts[i], expiresAt, terms, ct),
            (i, code) => new Part(0, parts[i].Select(id => new NotExtendedDto(id, code)).ToList()),
            part => part.Extended > 0, _logger, sellerId, cancellationToken);
        if (stop is not null) return stop.To<ExtendedDto>();

        var extended = done.Sum(p => p!.Extended);
        return SellingAnswer<ExtendedDto>.Of(new ExtendedDto(
            extended, extended > 0 ? expiresAt : null, done.SelectMany(p => p!.Skipped).ToList()));
    }

    private async Task<(Part? Row, SellerRowWriter.Stop? Stop)> ExtendPartAsync(
        Guid sellerId, Guid[] ids, DateTime expiresAt, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var (_, stop) = await _lock.TakeAsync(sellerId, terms, SellerDoor.Selling, cancellationToken);
        if (stop is not null) return (null, stop);

        var now = _clock.GetUtcNow().UtcDateTime;
        var extended = 0;
        var skipped = new List<NotExtendedDto>();
        // Smallest id first, like everybody who takes several listings (05 §12.5).
        foreach (var id in ids.Order())
        {
            if (await _listings.ExtendAsync(sellerId, id, expiresAt, now, cancellationToken))
            {
                extended++;
                continue;
            }
            // Asked after the attempt: it says what stood in the way.
            var listing = await FindAsync(sellerId, id, cancellationToken);
            skipped.Add(new NotExtendedDto(id, listing is null
                ? SellingCodes.NotFound
                : ListingStates.WhyNotOnSale(listing, now) ?? SellingCodes.UnexpectedError));
        }
        await transaction.CommitAsync(cancellationToken);
        return (new Part(extended, skipped), null);
    }

    public Task<SellingAnswer<RemovedListingDto>> RemoveAsync(
        Guid sellerId, Guid? listingId, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => RemoveCoreAsync(sellerId, listingId, cancellationToken));

    private async Task<SellingAnswer<RemovedListingDto>> RemoveCoreAsync(
        Guid sellerId, Guid? listingId, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken, SellerDoor.WhileClosed);
        if (entry.Ended<RemovedListingDto>() is { } ended) return ended;
        if (listingId is not { } id) return SellingAnswer<RemovedListingDto>.Refused(SellingCodes.ListingNotFound);

        return await _lock.ChangeAsync<RemovedListingDto>(sellerId, entry.Terms, SellerDoor.WhileClosed, async (_, token) =>
        {
            if (await _listings.RemoveBySellerAsync(sellerId, id, _clock.GetUtcNow().UtcDateTime, token))
                return Removed(MarketplaceListingCloseReason.SELLER_REMOVED);
            return await FindAsync(sellerId, id, token) switch
            {
                { CloseReason: { } reason } => Removed(reason),
                { Status: MarketplaceListingStatus.RESERVED } reserved => SellingAnswer<RemovedListingDto>.Refused(
                    SellingCodes.ListingHasOrder, new { orderId = reserved.ActiveOrderId }),
                // Another seller's listing gets the same answer as one that does not exist.
                _ => SellingAnswer<RemovedListingDto>.Refused(SellingCodes.ListingNotFound),
            };
        }, cancellationToken);
    }

    private static SellingAnswer<RemovedListingDto> Removed(MarketplaceListingCloseReason reason) =>
        SellingAnswer<RemovedListingDto>.Of(
            new RemovedListingDto(nameof(MarketplaceListingStatus.CLOSED), reason.ToString()));

    private Task<MarketplaceListing?> FindAsync(Guid sellerId, Guid id, CancellationToken cancellationToken) =>
        _db.Set<MarketplaceListing>().AsNoTracking()
            .SingleOrDefaultAsync(l => l.Id == id && l.SellerId == sellerId, cancellationToken);

    private sealed record Part(int Extended, IReadOnlyList<NotExtendedDto> Skipped);
}
