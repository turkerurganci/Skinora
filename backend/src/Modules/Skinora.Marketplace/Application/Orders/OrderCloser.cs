using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 — closes one order in a database transaction of its own, under the lock of both
/// parties (05 §12.5). What closing means is <see cref="OrderClosings"/>.
/// </summary>
public sealed class OrderCloser
{
    private readonly AppDbContext _db;
    private readonly IMarketplaceAccounts _accounts;
    private readonly OrderClosings _closings;
    private readonly TimeProvider _clock;

    public OrderCloser(AppDbContext db, IMarketplaceAccounts accounts, OrderClosings closings, TimeProvider clock)
    {
        _db = db;
        _accounts = accounts;
        _closings = closings;
        _clock = clock;
    }

    /// <summary>Says, for the order as it is under the lock, why it closes now; null = it stays open.</summary>
    public delegate Task<OrderClosing?> Decision(MarketplaceOrder order, DateTime nowUtc, CancellationToken cancellationToken);

    /// <param name="mayOfferNext">False when the reason will hardly be one that names the next offer; then it is not looked for beforehand.</param>
    /// <returns>The reason it closed with; null when it stays open, or was closed or approved by somebody else.</returns>
    public async Task<MarketplaceOrderCloseReason?> CloseAsync(
        Guid orderId, Decision decide, CancellationToken cancellationToken, bool mayOfferNext = true)
    {
        ArgumentNullException.ThrowIfNull(decide);
        return await DeadlockRetry.RunAsync(async token =>
        {
            // Who the parties are never changes, so it is asked before the lock.
            var parties = await Waiting(orderId)
                .Select(o => new { o.SellerId, o.BuyerId }).SingleOrDefaultAsync(token);
            if (parties is null) return (MarketplaceOrderCloseReason?)null;
            // So is what other sellers ask for the same item: their rows are not looked at with
            // these two accounts held (05 §12.5).
            var nextOffers = mayOfferNext ? await _closings.ReadNextOffersAsync(orderId, token) : null;

            await using var transaction = await _db.Database.BeginTransactionAsync(token);
            await _accounts.LockAsync([parties.SellerId, parties.BuyerId], token);
            if (await Waiting(orderId).SingleOrDefaultAsync(token) is not { } order) return null;
            var now = _clock.GetUtcNow().UtcDateTime;
            if (await decide(order, now, token) is not { } closing) return null;
            if (!await _closings.CloseAsync(orderId, closing, now, token, nextOffers)) return null;
            await transaction.CommitAsync(token);
            return closing.Reason;
        }, cancellationToken, _db.ChangeTracker.Clear);
    }

    private IQueryable<MarketplaceOrder> Waiting(Guid orderId) =>
        _db.Set<MarketplaceOrder>().AsNoTracking()
            .Where(o => o.Id == orderId && o.Status == MarketplaceOrderStatus.AWAITING_SELLER);
}
