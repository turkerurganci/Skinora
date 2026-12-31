using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.SteamReads;

/// <summary>
/// T186 — one inventory read refreshes all of the seller's listings (05 §12.9
/// "Tek okuma"): the listing of an item that is gone closes; a private inventory
/// hides them all. A list that is not complete shows no item to be gone.
/// </summary>
public sealed class SellerInventoryRefresh
{
    private readonly AppDbContext _db;
    private readonly IMarketplaceAccounts _accounts;
    private readonly ListingTransitions _listings;
    private readonly ListingsHiddenNotices _notices;
    private readonly TimeProvider _clock;

    public SellerInventoryRefresh(
        AppDbContext db, IMarketplaceAccounts accounts, ListingTransitions listings, ListingsHiddenNotices notices,
        TimeProvider clock)
    {
        _db = db;
        _accounts = accounts;
        _listings = listings;
        _notices = notices;
        _clock = clock;
    }

    /// <param name="inventory">
    /// A definite answer. An unavailable one changes nothing and is refused here,
    /// so that a passing fault can never close or hide a listing.
    /// </param>
    /// <returns>False when a later read has been applied already; this one then changes nothing.</returns>
    public async Task<bool> ApplyAsync(
        Guid sellerId, SellerInventory inventory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (inventory is not { Status: not SellerInventoryStatus.Unavailable, ReadAt: { } readAt })
            throw new ArgumentException("Only an inventory that was read can refresh listings.", nameof(inventory));

        await _accounts.EnsureAsync(sellerId, cancellationToken);
        return await DeadlockRetry.RunAsync(async token =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(token);
            await _accounts.LockAsync([sellerId], token);

            var account = _db.Set<MarketplaceAccount>().Where(a => a.UserId == sellerId);
            var isLatest = await account
                .Where(a => a.InventoryReadAt == null || a.InventoryReadAt <= readAt)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.InventoryReadAt, readAt), token) == 1;
            if (!isLatest) return false;

            var nowUtc = _clock.GetUtcNow().UtcDateTime;
            switch (inventory.Status)
            {
                case SellerInventoryStatus.Read when inventory.IsComplete:
                    // A stamp left by an earlier private read stays: the seller
                    // lifts it (02 §24.2).
                    await _listings.CloseMissingItemsAsync(
                        sellerId, inventory.Items.Select(i => i.AssetId).ToHashSet(StringComparer.Ordinal),
                        nowUtc, token);
                    break;

                case SellerInventoryStatus.Private
                    when await _db.Set<MarketplaceListing>().AnyAsync(
                        l => l.SellerId == sellerId && l.Status != MarketplaceListingStatus.CLOSED, token):
                    // The first private read opens the period; the next ones belong to it.
                    var periodId = Guid.NewGuid();
                    var isFirst = await account
                        .Where(a => a.InventoryPrivateSince == null)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(a => a.InventoryPrivateSince, nowUtc)
                            .SetProperty(a => a.InventoryPrivatePeriodId, periodId)
                            .SetProperty(a => a.UpdatedAt, nowUtc), token) == 1;
                    if (isFirst)
                    {
                        await _notices.AnnounceAsync(
                            sellerId, MarketplaceListingsHiddenReason.INVENTORY_PRIVATE, null, nowUtc, token);
                        await _db.SaveChangesAsync(token);
                    }
                    break;
            }

            await transaction.CommitAsync(token);
            return true;
        }, cancellationToken, _db.ChangeTracker.Clear);
    }
}
