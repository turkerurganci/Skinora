using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T191 — the "I am selling" switch (MK17), and lifting what only the seller may lift: not
/// having answered an order, and a private inventory (MK18); 02 §24.2, 03 §13.7, §13.15.
/// </summary>
public interface ISellerAvailability
{
    Task<SellingAnswer<AvailabilityDto>> SetAsync(
        Guid sellerId, AvailabilityRequest? request, CancellationToken cancellationToken);

    Task<SellingAnswer<SellingReopenedDto>> ReopenAsync(Guid sellerId, CancellationToken cancellationToken);
}

/// <inheritdoc cref="ISellerAvailability"/>
public sealed class SellerAvailability : ISellerAvailability
{
    private readonly AppDbContext _db;
    private readonly SellerEntry _entry;
    private readonly SellerLock _lock;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly ISellerConditions _conditions;
    private readonly SellerVisibility _visibility;
    private readonly IMarketplaceSteamReads _steam;
    private readonly TimeProvider _clock;

    public SellerAvailability(
        AppDbContext db,
        SellerEntry entry,
        SellerLock sellerLock,
        IMarketplaceTermsProvider terms,
        ISellerConditions conditions,
        SellerVisibility visibility,
        IMarketplaceSteamReads steam,
        TimeProvider clock)
    {
        _db = db;
        _entry = entry;
        _lock = sellerLock;
        _terms = terms;
        _conditions = conditions;
        _visibility = visibility;
        _steam = steam;
        _clock = clock;
    }

    public Task<SellingAnswer<AvailabilityDto>> SetAsync(
        Guid sellerId, AvailabilityRequest? request, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => SetCoreAsync(sellerId, request, cancellationToken));

    private async Task<SellingAnswer<AvailabilityDto>> SetCoreAsync(
        Guid sellerId, AvailabilityRequest? request, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<AvailabilityDto>() is { } ended) return ended;
        if (request?.IsSelling is not { } isSelling)
            return SellingAnswer<AvailabilityDto>.Refused(TransactionErrorCodes.ValidationError);

        return await _lock.ChangeAsync<AvailabilityDto>(sellerId, entry.Terms, SellerDoor.Selling, async (_, token) =>
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            await _db.Set<MarketplaceAccount>()
                .Where(a => a.UserId == sellerId && a.IsSelling != isSelling)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.IsSelling, isSelling)
                    .SetProperty(a => a.UpdatedAt, now), token);
            return await VisibleAsync(sellerId, entry.Terms, token) is { } state
                ? SellingAnswer<AvailabilityDto>.Of(new AvailabilityDto(isSelling, state.Reasons))
                : SellingAnswer<AvailabilityDto>.Gone;
        }, cancellationToken);
    }

    public Task<SellingAnswer<SellingReopenedDto>> ReopenAsync(Guid sellerId, CancellationToken cancellationToken) =>
        SellerEntry.OrBusyAsync(() => ReopenCoreAsync(sellerId, cancellationToken));

    private async Task<SellingAnswer<SellingReopenedDto>> ReopenCoreAsync(Guid sellerId, CancellationToken cancellationToken)
    {
        var entry = await _entry.EnterAsync(sellerId, cancellationToken);
        if (entry.Ended<SellingReopenedDto>() is { } ended) return ended;
        var terms = entry.Terms;

        // Steam first, outside the transaction. The read also closes the listings of items
        // that are gone; it does not lift the stamp (05 §12.9).
        DateTime? readAt = null;
        if (entry.Seller!.Account.InventoryPrivateSince is not null)
        {
            var read = await _steam.ReadForSellingAsync(sellerId, fresh: true, cancellationToken);
            if (InventoryAnswers.Refusal<SellingReopenedDto>(read) is { } unread) return unread;
            readAt = read.Value.ReadAt;
            // Seconds may have passed.
            terms = await DeadlockRetry.RunAsync(_terms.GetAsync, cancellationToken);
        }

        return await _lock.ChangeAsync<SellingReopenedDto>(sellerId, terms, SellerDoor.Selling, async (seller, token) =>
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            var account = _db.Set<MarketplaceAccount>().Where(a => a.UserId == sellerId);
            if (seller.Account.InventoryPrivateSince is not null)
            {
                // Hidden since this request looked, or read again after it did: what was read
                // here says nothing about now. Nothing is lifted.
                if (readAt is null || seller.Account.InventoryReadAt > readAt)
                    return SellingAnswer<SellingReopenedDto>.Refused(
                        new SellerBlocker(SellingCodes.Busy), SellerEntry.BusyRetrySeconds);
                await account.ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.InventoryPrivateSince, (DateTime?)null)
                    .SetProperty(a => a.InventoryPrivatePeriodId, (Guid?)null)
                    .SetProperty(a => a.UpdatedAt, now), token);
            }
            if (seller.Account.NoResponseSince is not null)
                await account.ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.NoResponseSince, (DateTime?)null)
                    .SetProperty(a => a.NoResponsePeriodId, (Guid?)null)
                    .SetProperty(a => a.UpdatedAt, now), token);

            return await VisibleAsync(sellerId, terms, token) is { } state
                ? SellingAnswer<SellingReopenedDto>.Of(new SellingReopenedDto(state.Visible.Count, state.Reasons))
                : SellingAnswer<SellingReopenedDto>.Gone;
        }, cancellationToken);
    }

    /// <summary>The seller as the change left it.</summary>
    private async Task<SellerVisibilityState?> VisibleAsync(
        Guid sellerId, MarketplaceTerms terms, CancellationToken cancellationToken) =>
        await _conditions.ReadAsync(sellerId, terms, cancellationToken) is { } seller
            ? await _visibility.ReadAsync(seller, terms, cancellationToken)
            : null;
}
