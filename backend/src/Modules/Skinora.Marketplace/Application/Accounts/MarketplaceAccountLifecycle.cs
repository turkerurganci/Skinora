using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Application.Account;

namespace Skinora.Marketplace.Application.Accounts;

/// <summary>T184 — locks the account being closed and applies the deletion table of 06 §9.11.</summary>
public sealed class MarketplaceAccountLifecycle : IMarketplaceAccountLifecycle
{
    private readonly AppDbContext _db;
    private readonly IMarketplaceAccounts _accounts;
    private readonly ListingTransitions _listings;

    public MarketplaceAccountLifecycle(
        AppDbContext db, IMarketplaceAccounts accounts, ListingTransitions listings)
    {
        _db = db;
        _accounts = accounts;
        _listings = listings;
    }

    /// <remarks>
    /// Before the lock, in a scope of its own, and it waits for whoever holds the row: as with
    /// <c>ItemReservationGuard.PrepareAsync</c>, its deadlocks are not the closing's to fail on (T194).
    /// </remarks>
    public Task EnsureAsync(Guid userId, CancellationToken cancellationToken) =>
        DeadlockRetry.RunAsync(
            async ct =>
            {
                await _accounts.EnsureAsync(userId, ct);
                return true;
            },
            cancellationToken);

    public Task LockAsync(Guid userId, CancellationToken cancellationToken) =>
        _accounts.LockAsync([userId], cancellationToken);

    public async Task EraseAsync(Guid userId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        // Orders before listings (05 §12.5). The trade link was only for the
        // delivery; a converted order's transaction has its own copy.
        await _db.Set<MarketplaceOrder>()
            .Where(o => (o.SellerId == userId || o.BuyerId == userId) && o.BuyerTradeUrl != null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.BuyerTradeUrl, (string?)null)
                .SetProperty(o => o.UpdatedAt, nowUtc), cancellationToken);

        // Only the deleted person's own address, and not on a converted order:
        // there it follows the transaction's rule and stays (06 §9.11).
        await _db.Set<MarketplaceOrder>()
            .Where(o => o.SellerId == userId && o.Status != MarketplaceOrderStatus.CONVERTED
                && o.SellerPayoutAddress != null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.SellerPayoutAddress, (string?)null)
                .SetProperty(o => o.UpdatedAt, nowUtc), cancellationToken);
        await _db.Set<MarketplaceOrder>()
            .Where(o => o.BuyerId == userId && o.Status != MarketplaceOrderStatus.CONVERTED
                && o.BuyerRefundAddress != null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.BuyerRefundAddress, (string?)null)
                .SetProperty(o => o.UpdatedAt, nowUtc), cancellationToken);

        await _listings.CloseForDeletedAccountAsync(userId, nowUtc, cancellationToken);

        // Links to the seller's page stop working; bans and fault rows stay. Made
        // here, not inside the query: only SQL Server can translate NewGuid.
        var newPublicId = Guid.NewGuid();
        await _db.Set<MarketplaceAccount>()
            .Where(a => a.UserId == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.PublicId, newPublicId)
                .SetProperty(a => a.ApprovalSampleCount, 0)
                .SetProperty(a => a.AverageApprovalSeconds, (int?)null)
                .SetProperty(a => a.DeliverySampleCount, 0)
                .SetProperty(a => a.DeliveryRate, (decimal?)null)
                .SetProperty(a => a.CompletedSaleCount, 0)
                .SetProperty(a => a.UpdatedAt, nowUtc), cancellationToken);
    }
}
