using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Profiles;

namespace Skinora.Transactions.Application.Reputation;

/// <inheritdoc cref="IMarketplaceCompletedTransactionCounter"/>
public sealed class MarketplaceCompletedTransactionCounter : IMarketplaceCompletedTransactionCounter
{
    private readonly AppDbContext _db;

    public MarketplaceCompletedTransactionCounter(AppDbContext db)
    {
        _db = db;
    }

    public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken) =>
        _db.Set<Transaction>()
            .AsNoTracking()
            .CountAsync(
                t => t.Channel == TransactionChannel.MARKETPLACE
                    && t.Status == TransactionStatus.COMPLETED
                    && (t.SellerId == userId || t.BuyerId == userId),
                cancellationToken);
}
