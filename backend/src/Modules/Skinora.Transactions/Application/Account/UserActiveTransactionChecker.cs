using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Domain;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Account;

namespace Skinora.Transactions.Application.Account;

/// <summary>
/// EF Core-backed implementation of
/// <see cref="IUserActiveTransactionChecker"/>. Placed in
/// <c>Skinora.Transactions</c> (mirrors
/// <see cref="Skinora.Transactions.Application.Wallet.ActiveTransactionCounter"/>
/// from T34) so <c>Skinora.Users</c> stays free of a Transactions reference.
/// </summary>
public sealed class UserActiveTransactionChecker : IUserActiveTransactionChecker
{
    private readonly AppDbContext _db;
    private readonly IAwaitingMarketplaceOrders _orders;

    public UserActiveTransactionChecker(AppDbContext db, IAwaitingMarketplaceOrders? orders = null)
    {
        _db = db;
        _orders = orders ?? NoAwaitingMarketplaceOrders.Instance;
    }

    public async Task<bool> HasActiveTransactionsAsync(
        Guid userId, CancellationToken cancellationToken)
        => await _db.Set<Transaction>()
            .AsNoTracking()
            .Where(t => t.BuyerId == userId || t.SellerId == userId)
            // REFUNDED counts as terminal as of the T133a-ActiveCounterRefunded
            // fix: before it, a user whose only open row was a buyer-favour
            // refund could not close their account at all (02 §19).
            .Where(t => !TransactionStatusSets.Terminal.Contains(t.Status))
            .AnyAsync(cancellationToken)
            // T184 — an order waiting for the seller is an active transaction
            // that has no row there yet (02 §19, §24.8).
            || await _orders.AnyAsync(userId, cancellationToken);
}
