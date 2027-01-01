using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>T193 — the buyer's account and what the limits of 02 §24.6 say about it.</summary>
/// <param name="IsFlagged">For telling the buyer beforehand (<see cref="Blockers"/>); <c>BuyerConditions</c> decides.</param>
/// <param name="BannedUntil">Null = not banned.</param>
/// <param name="AwaitingPayment">Approved orders the buyer has not paid.</param>
/// <param name="Waiting">Orders waiting for their seller, the newest first.</param>
/// <param name="PreapprovalCloses">See <see cref="BuyerLimits.PreapprovalCloses"/>.</param>
public sealed record BuyerStanding(
    User User,
    bool IsFlagged,
    DateTime? BannedUntil,
    int AwaitingPayment,
    IReadOnlyList<WaitingOrder> Waiting,
    int PreapprovalCloses,
    BuyerLimits Limits)
{
    /// <summary>Why this buyer can order nothing at all now.</summary>
    public OrderRefusal? Blocker =>
        BannedUntil is { } until ? new OrderRefusal(OrderCodes.BuyerBanned, new { bannedUntil = until })
        : Waiting.Count + AwaitingPayment >= Limits.OpenOrders
            ? new OrderRefusal(OrderCodes.OpenOrderLimit, new { limit = Limits.OpenOrders })
        : null;

    /// <summary>Why nothing of this seller can be ordered now.</summary>
    public OrderRefusal? BlockerWith(Guid sellerId)
    {
        var waiting = Waiting.Where(o => o.SellerId == sellerId).ToList();
        return waiting.Count >= Limits.PendingPerSeller ? PendingOrder(waiting[0]) : null;
    }

    /// <summary>
    /// Everything that is known, without asking Steam, to stop this buyer: what MK5 tells
    /// (07 §13.7 <c>blockers</c>) and what keeps an offer from being named. Anybody with one of
    /// these is refused whatever he orders, so both ask here.
    /// </summary>
    /// <param name="sellerId">Also why nothing of this seller can be ordered.</param>
    /// <param name="blockedForSeconds">What is left of the hour after too many failed attempts.</param>
    public IEnumerable<OrderRefusal> Blockers(DateTime nowUtc, Guid? sellerId = null, int blockedForSeconds = 0)
    {
        if (Blocker is { } limit) yield return limit;
        if (sellerId is { } seller && BlockerWith(seller) is { } pending) yield return pending;
        if (blockedForSeconds > 0)
            yield return new OrderRefusal(OrderCodes.AttemptLimit, new { retryAfterSeconds = blockedForSeconds });
        if (IsFlagged) yield return new OrderRefusal(TransactionErrorCodes.AccountFlagged);
        if (User.SteamAccountCreatedAt?.AddDays(SteamTradeEligibilityChecker.SteamTradeEligibilityWaitDays) > nowUtc)
            yield return new OrderRefusal(TransactionErrorCodes.SteamAccountTooNew);
    }

    public static OrderRefusal PendingOrder(WaitingOrder order) =>
        new(OrderCodes.PendingWithSeller, new { orderId = order.Id });

    /// <summary>How often the buyer may still withdraw before the ban.</summary>
    public int RemainingWithdrawals => Math.Max(0, Limits.PreapprovalCloses - PreapprovalCloses);
}

public sealed record WaitingOrder(Guid Id, Guid SellerId, Guid ListingId);

/// <summary>Reads <see cref="BuyerStanding"/> (06 §9.10); again under the account lock.</summary>
public sealed class BuyerStandingReader
{
    /// <summary>02 §24.6: "24 saatte". The period is the rule, not a setting.</summary>
    private static readonly TimeSpan CountedFor = TimeSpan.FromHours(24);

    private readonly AppDbContext _db;
    private readonly IFlaggedAccountsQuery _flaggedAccounts;

    public BuyerStandingReader(AppDbContext db, IFlaggedAccountsQuery flaggedAccounts)
    {
        _db = db;
        _flaggedAccounts = flaggedAccounts;
    }

    /// <returns>Null when the account is closed or deleted, or has no marketplace row yet.</returns>
    public async Task<BuyerStanding?> ReadAsync(
        Guid buyerId, MarketplaceTerms terms, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var closedByBuyer = ClosedByBuyer(buyerId, terms.Now);
        var unpaid = Unpaid(buyerId, terms.Now);
        var flagged = _flaggedAccounts.FlaggedUserIds();
        // A deleted user is left out by the global filter.
        var row = await (
            from account in _db.Set<MarketplaceAccount>().AsNoTracking()
            join user in _db.Set<User>().AsNoTracking() on account.UserId equals user.Id
            where user.Id == buyerId && !user.IsDeactivated
            select new
            {
                User = user,
                IsFlagged = flagged.Contains(user.Id),
                account.BuyerBannedUntil,
                AwaitingPayment = _db.Set<Transaction>().Count(t => t.BuyerId == user.Id
                    && t.Channel == TransactionChannel.MARKETPLACE && t.Status == TransactionStatus.SELLER_CONFIRMED),
                PreapprovalCloses = closedByBuyer.Count(),
                Unpaid = unpaid.Count(),
            }).SingleOrDefaultAsync(cancellationToken);
        if (row is null) return null;

        var waiting = await _db.Set<MarketplaceOrder>().AsNoTracking()
            .Where(o => o.BuyerId == buyerId && o.Status == MarketplaceOrderStatus.AWAITING_SELLER)
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => new WaitingOrder(o.Id, o.SellerId, o.ListingId))
            .ToListAsync(cancellationToken);

        var limits = row.User.CreatedAt > terms.NewAccountSince ? terms.BuyerLimitsNewAccount : terms.BuyerLimits;
        // Whoever closes the orders writes the ban (T194). The counts are asked here too, so
        // the limit holds in the moment between the last closing and the ban.
        DateTime?[] bans =
        [
            row.BuyerBannedUntil,
            row.PreapprovalCloses < limits.PreapprovalCloses ? null
                : await UnderLimitAtAsync(closedByBuyer, limits.PreapprovalCloses, cancellationToken),
            row.Unpaid < limits.Unpaid ? null
                : await UnderLimitAtAsync(unpaid, limits.Unpaid, cancellationToken),
        ];
        return new BuyerStanding(
            row.User, row.IsFlagged, bans.Where(until => until > terms.Now).Max(), row.AwaitingPayment, waiting,
            row.PreapprovalCloses, limits);
    }

    public Task<bool> IsUserPresentAsync(Guid userId, CancellationToken cancellationToken) =>
        _db.Set<User>().AnyAsync(u => u.Id == userId && !u.IsDeactivated, cancellationToken);

    /// <summary>When each order the buyer gave up, or could not go on with, was closed.</summary>
    private IQueryable<DateTime?> ClosedByBuyer(Guid buyerId, DateTime now)
    {
        var since = now - CountedFor;
        return _db.Set<MarketplaceOrder>().AsNoTracking()
            .Where(o => o.BuyerId == buyerId && o.ClosedAt > since
                && (o.CloseReason == MarketplaceOrderCloseReason.BUYER_WITHDREW
                    || o.CloseReason == MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK))
            .Select(o => o.ClosedAt);
    }

    private IQueryable<DateTime?> Unpaid(Guid buyerId, DateTime now)
    {
        var since = now - CountedFor;
        return _db.Set<Transaction>().AsNoTracking()
            .Where(t => t.BuyerId == buyerId && t.Channel == TransactionChannel.MARKETPLACE && t.CancelledAt > since
                && (t.Status == TransactionStatus.CANCELLED_BUYER
                    || t.Status == TransactionStatus.CANCELLED_TIMEOUT && t.PaymentReceivedAt == null))
            .Select(t => t.CancelledAt);
    }

    /// <summary>When the count falls below the limit again: 24 hours after the last one that is still too many.</summary>
    private static async Task<DateTime?> UnderLimitAtAsync(
        IQueryable<DateTime?> closings, int limit, CancellationToken cancellationToken) =>
        await closings.OrderByDescending(at => at).Skip(limit - 1).FirstOrDefaultAsync(cancellationToken) + CountedFor;
}
