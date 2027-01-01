using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// T184 — the marketplace's answer to a P2P transaction about to open
/// (05 §12.5). Runs whether the marketplace is open or closed, so that switching
/// it does not leave two code paths racing.
/// </summary>
public sealed class ItemReservationGuard : IItemReservationGuard
{
    private readonly AppDbContext _db;
    private readonly IMarketplaceAccounts _accounts;
    private readonly ListingTransitions _listings;
    private readonly TimeProvider _clock;

    public ItemReservationGuard(
        AppDbContext db, IMarketplaceAccounts accounts, ListingTransitions listings, TimeProvider clock)
    {
        _db = db;
        _accounts = accounts;
        _listings = listings;
        _clock = clock;
    }

    /// <remarks>
    /// Before the lock, in a scope of its own, and it waits for a purchase that holds the row:
    /// the marketplace added this read to P2P, so its deadlocks are not P2P's to fail on (T193).
    /// </remarks>
    public Task PrepareAsync(Guid sellerId, CancellationToken cancellationToken) =>
        DeadlockRetry.RunAsync(
            async ct =>
            {
                await _accounts.EnsureAsync(sellerId, ct);
                return true;
            },
            cancellationToken);

    public async Task<ItemReservation> ReserveForPrivateSaleAsync(
        Guid sellerId, string itemAssetId, CancellationToken cancellationToken)
    {
        await _accounts.LockAsync([sellerId], cancellationToken);

        var orderId = await _db.Set<MarketplaceOrder>()
            .Where(o => o.SellerId == sellerId && o.ItemAssetId == itemAssetId
                && o.Status == MarketplaceOrderStatus.AWAITING_SELLER)
            .Select(o => (Guid?)o.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (orderId is not null) return new ItemReservation(orderId, ClosedListingId: null);

        var closedListingId = await _listings.MoveToPrivateSaleAsync(
            sellerId, itemAssetId, _clock.GetUtcNow().UtcDateTime, cancellationToken);
        return closedListingId is null
            ? ItemReservation.Free
            : new ItemReservation(BlockingOrderId: null, closedListingId);
    }
}
