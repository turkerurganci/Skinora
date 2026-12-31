using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>T190 — which of the seller's items are taken, on either channel (02 §2.3).</summary>
public sealed class SellerItems
{
    private readonly AppDbContext _db;

    public SellerItems(AppDbContext db) => _db = db;

    /// <summary>The open listing of each item. One whose time has run out is not open, even if no job has closed it yet.</summary>
    public async Task<IReadOnlyDictionary<string, Guid>> OpenListingsAsync(
        Guid sellerId, DateTime nowUtc, CancellationToken cancellationToken) =>
        await _db.Set<MarketplaceListing>().AsNoTracking()
            .Where(l => l.SellerId == sellerId
                && l.Status != MarketplaceListingStatus.CLOSED
                && !(l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt <= nowUtc))
            .ToDictionaryAsync(l => l.ItemAssetId, l => l.Id, StringComparer.Ordinal, cancellationToken);

    /// <summary>Items in an open transaction, or in an order that waits for the seller.</summary>
    public async Task<IReadOnlySet<string>> InSaleAsync(Guid sellerId, CancellationToken cancellationToken)
    {
        var transactions = await _db.Set<Transaction>()
            .Where(t => t.SellerId == sellerId && !TransactionStatusSets.Terminal.Contains(t.Status))
            .Select(t => t.ItemAssetId)
            .ToListAsync(cancellationToken);
        var orders = await _db.Set<MarketplaceOrder>()
            .Where(o => o.SellerId == sellerId && o.Status == MarketplaceOrderStatus.AWAITING_SELLER)
            .Select(o => o.ItemAssetId)
            .ToListAsync(cancellationToken);
        return transactions.Concat(orders).ToHashSet(StringComparer.Ordinal);
    }
}
