using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 (⚠ GÜVENLİK) — the one way out of <c>AWAITING_SELLER</c> other than the seller's
/// approval (05 §12.3.2). The order, its listing, the counters, a ban, the event and the
/// end of the trade link are one database transaction.
/// </summary>
/// <remarks>
/// <para>
/// Runs in the caller's transaction, under the seller's account lock; under the buyer's too
/// when the reason counts for the buyer (05 §12.5). <see cref="OrderCloser"/> does this for
/// a single order.
/// </para>
/// <para>
/// Everything is read and decided before the first row is written: two closings of people who
/// have nothing to do with each other must not wait for each other's rows (05 §12.5). The
/// account locks keep what the counters and the bans are decided by; the next offer is only
/// told, so <see cref="OrderCloser"/> reads it even before the locks.
/// </para>
/// <para>
/// The state is asked in the <c>UPDATE</c> itself. Of an approval, a refusal, a withdrawal
/// and the end of the time at the same moment one changes the row; the others get false and
/// have written nothing.
/// </para>
/// </remarks>
public sealed class OrderClosings
{
    private const string BuyerBanHoursKey = "marketplace.buyer_ban_hours";

    private readonly AppDbContext _db;
    private readonly ListingTransitions _listings;
    private readonly SellerFaults _faults;
    private readonly BuyerStandingReader _buyers;
    private readonly NextOfferFinder _nextOffers;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly ListingsHiddenNotices _notices;
    private readonly IOutboxService _outbox;
    private readonly ILogger<OrderClosings> _logger;

    public OrderClosings(
        AppDbContext db,
        ListingTransitions listings,
        SellerFaults faults,
        BuyerStandingReader buyers,
        NextOfferFinder nextOffers,
        IMarketplaceTermsProvider terms,
        ListingsHiddenNotices notices,
        IOutboxService outbox,
        ILogger<OrderClosings> logger)
    {
        _db = db;
        _listings = listings;
        _faults = faults;
        _buyers = buyers;
        _nextOffers = nextOffers;
        _terms = terms;
        _notices = notices;
        _outbox = outbox;
        _logger = logger;
    }

    /// <param name="nextOffers">What <see cref="ReadNextOffersAsync"/> found; null = read here, under the locks.</param>
    /// <returns>False when the order no longer waits for its seller: then nothing changed.</returns>
    public async Task<bool> CloseAsync(
        Guid orderId, OrderClosing closing, DateTime nowUtc, CancellationToken cancellationToken,
        NextOffers? nextOffers = null)
    {
        RequireTransaction();
        return await PrepareAsync(orderId, closing, nextOffers, nowUtc, cancellationToken) is { } prepared
            && await WriteAsync(prepared, nowUtc, cancellationToken);
    }

    /// <summary>
    /// Every order that waits for this seller, for a reason that is nobody's fault: the order
    /// limit, a sales ban or a review. The buyers' account rows need no lock: nothing is
    /// counted for them.
    /// </summary>
    public async Task<int> CloseAllOfSellerAsync(
        Guid sellerId, MarketplaceOrderCloseReason reason, DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (!IsAboutWholeSeller(reason))
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a reason about the seller as a whole.");

        return await WriteAllAsync(
            await PrepareAllAsync(sellerId, null, reason, nowUtc, cancellationToken), nowUtc, cancellationToken);
    }

    /// <summary>
    /// Holds an event against the seller. When it hides the listings or starts a sales ban,
    /// the seller is told and the orders that still wait are closed, in this transaction.
    /// </summary>
    /// <remarks>Also for an order that ends after its approval (T197): the ban has one home.</remarks>
    public async Task RecordSellerFaultAsync(
        Guid sellerId, Guid buyerId, Guid orderId, MarketplaceSellerFaultKind kind, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        RequireTransaction();
        await WriteFaultAsync(
            await PrepareFaultAsync(sellerId, buyerId, orderId, kind, nowUtc, cancellationToken), nowUtc, cancellationToken);
    }

    /// <summary>
    /// Writes the buyer's ban when one of the 24-hour limits has been reached (02 §24.6),
    /// with the count "Buy" uses. The buyer's other orders go on.
    /// </summary>
    /// <remarks>
    /// Under the buyer's account lock. Whoever ends an order the buyer did not pay calls it
    /// too (T197).
    /// </remarks>
    public async Task BanBuyerOverLimitAsync(Guid buyerId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (await FindBuyerBanAsync(buyerId, null, nowUtc, cancellationToken) is { } until)
            await BanBuyerAsync(buyerId, until, nowUtc, cancellationToken);
    }

    /// <summary>
    /// The price the buyer is told when the order closes. Only for information, so it is read
    /// outside any transaction: it looks at other people's listings and accounts, which are
    /// locked while they close orders of their own.
    /// </summary>
    public async Task<NextOffers> ReadNextOffersAsync(Guid orderId, CancellationToken cancellationToken)
    {
        if (await FindAsync(orderId, cancellationToken) is not { } order) return NextOffers.None;
        // Nothing of anybody's: then nothing of the others' either.
        return await NextOfferPriceAsync(order, null, cancellationToken) is { } any
            ? new NextOffers(any, await NextOfferPriceAsync(order, order.SellerId, cancellationToken))
            : NextOffers.None;
    }

    // ---------------- what will be written ----------------

    private async Task<Prepared?> PrepareAsync(
        Guid orderId, OrderClosing closing, NextOffers? nextOffers, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var rule = OrderClosingRule.Of(closing);
        if (await FindAsync(orderId, cancellationToken) is not { } order) return null;

        var fault = rule.Fault is { } kind
            ? await PrepareFaultAsync(order.SellerId, order.BuyerId, order.Id, kind, nowUtc, cancellationToken)
            : null;
        var buyerBan = rule.CountsForBuyer
            ? await FindBuyerBanAsync(order.BuyerId, new EndingOrder(order.Id, CountsForBuyer: true), nowUtc, cancellationToken)
            : null;
        decimal? nextOffer = null;
        if (rule.OffersNext)
        {
            // The offer is what the buyer can have afterwards: nothing of a seller who is hidden by then.
            var hidesSeller = IsAboutWholeSeller(closing.Reason) || fault?.Plan.HidesSeller == true;
            nextOffer = nextOffers is null
                ? await NextOfferPriceAsync(order, hidesSeller ? order.SellerId : null, cancellationToken)
                : hidesSeller ? nextOffers.OfOthers : nextOffers.OfAnybody;
        }
        return new Prepared(order, closing, rule, fault, buyerBan, nextOffer);
    }

    private async Task<IReadOnlyList<Prepared>> PrepareAllAsync(
        Guid sellerId, Guid? exceptOrderId, MarketplaceOrderCloseReason reason, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        // Smallest id first, like everybody who takes several orders (05 §12.5).
        var waiting = await _db.Set<MarketplaceOrder>()
            .Where(o => o.SellerId == sellerId && o.Status == MarketplaceOrderStatus.AWAITING_SELLER
                && o.Id != exceptOrderId)
            .OrderBy(o => o.Id).Select(o => o.Id).ToListAsync(cancellationToken);
        var prepared = new List<Prepared>();
        foreach (var id in waiting)
        {
            if (await PrepareAsync(id, OrderClosing.Because(reason), null, nowUtc, cancellationToken) is { } one)
                prepared.Add(one);
        }
        return prepared;
    }

    private async Task<PreparedFault> PrepareFaultAsync(
        Guid sellerId, Guid buyerId, Guid orderId, MarketplaceSellerFaultKind kind, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var plan = await _faults.PlanAsync(sellerId, buyerId, orderId, kind, nowUtc, cancellationToken);
        return new PreparedFault(plan, plan.BannedUntil is null
            ? []
            : await PrepareAllAsync(
                sellerId, orderId, MarketplaceOrderCloseReason.SELLER_SALES_BAN, nowUtc, cancellationToken));
    }

    /// <param name="ending">The order that is about to end; counted as if it had.</param>
    /// <returns>The end of the ban that begins now; null = none does.</returns>
    private async Task<DateTime?> FindBuyerBanAsync(
        Guid buyerId, EndingOrder? ending, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var terms = await _terms.GetAsync(cancellationToken) with { Now = nowUtc };
        if (await _buyers.ReadAsync(buyerId, terms, cancellationToken, ending) is not { HasReachedLimit: true }) return null;

        var stored = await _db.Set<SystemSetting>().AsNoTracking()
            .Where(s => s.Key == BuyerBanHoursKey && s.IsConfigured)
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        return nowUtc.AddHours(MarketplaceSettings.ReadInt(stored, BuyerBanHoursKey));
    }

    // ---------------- writing it ----------------

    private async Task<bool> WriteAsync(Prepared prepared, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var (order, closing, rule, fault, buyerBan, nextOffer) = prepared;
        var closed = await _db.Set<MarketplaceOrder>()
            .Where(o => o.Id == order.Id && o.Status == MarketplaceOrderStatus.AWAITING_SELLER)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, MarketplaceOrderStatus.CLOSED)
                .SetProperty(o => o.CloseReason, closing.Reason)
                .SetProperty(o => o.CloseDetail, closing.Detail)
                .SetProperty(o => o.CloseNote, closing.Note)
                .SetProperty(o => o.RestrictedParty, closing.RestrictedParty)
                .SetProperty(o => o.ClosedByAdminId, closing.AdminId)
                .SetProperty(o => o.ClosedAt, nowUtc)
                // It was only for the delivery (06 §9.11).
                .SetProperty(o => o.BuyerTradeUrl, (string?)null)
                .SetProperty(o => o.TimeoutFrozenAt, (DateTime?)null)
                .SetProperty(o => o.TimeoutFreezeReason, (TimeoutFreezeReason?)null)
                .SetProperty(o => o.TimeoutRemainingSeconds, (int?)null)
                .SetProperty(o => o.UpdatedAt, nowUtc),
                cancellationToken);
        if (closed != 1) return false;

        await ReleaseListingAsync(order, rule, nowUtc, cancellationToken);
        if (fault is not null) await WriteFaultAsync(fault, nowUtc, cancellationToken);
        if (buyerBan is { } until) await BanBuyerAsync(order.BuyerId, until, nowUtc, cancellationToken);

        await _outbox.PublishAsync(
            new MarketplaceOrderClosedEvent(
                Guid.NewGuid(), order.Id, order.BuyerId, order.ItemName, closing.Reason, closing.RestrictedParty,
                // ⚠ GÜVENLİK — the seller's detail does not travel towards the buyer.
                closing.Reason == MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK ? closing.Detail : null,
                closing.Note, nextOffer, nowUtc),
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<int> WriteAllAsync(
        IReadOnlyList<Prepared> orders, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var closed = 0;
        foreach (var order in orders)
        {
            if (await WriteAsync(order, nowUtc, cancellationToken)) closed++;
        }
        return closed;
    }

    private async Task WriteFaultAsync(PreparedFault fault, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var plan = fault.Plan;
        await _faults.WriteAsync(plan, cancellationToken);
        if (plan.PeriodBegins)
            await _notices.AnnounceAsync(
                plan.SellerId,
                plan.Kind == MarketplaceSellerFaultKind.NO_RESPONSE
                    ? MarketplaceListingsHiddenReason.NO_RESPONSE
                    : MarketplaceListingsHiddenReason.INVENTORY_PRIVATE,
                null, nowUtc, cancellationToken);
        if (plan.BannedUntil is { } until)
        {
            // First the orders: a seller whose only listings were reserved has something to hide then.
            await WriteAllAsync(fault.Others, nowUtc, cancellationToken);
            await _notices.AnnounceAsync(
                plan.SellerId, MarketplaceListingsHiddenReason.SALES_BAN, until, nowUtc, cancellationToken);
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    private Task BanBuyerAsync(Guid buyerId, DateTime until, DateTime nowUtc, CancellationToken cancellationToken) =>
        _db.Set<MarketplaceAccount>().Where(a => a.UserId == buyerId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.BuyerBannedUntil, until)
                .SetProperty(a => a.UpdatedAt, nowUtc), cancellationToken);

    private async Task ReleaseListingAsync(
        ClosedOrder order, OrderClosingRule rule, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var released = rule.ListingCloses is { } reason
            ? await _listings.CloseWithOrderAsync(order.ListingId, order.Id, reason, nowUtc, cancellationToken)
            : await _listings.ReturnFromOrderAsync(order.ListingId, order.Id, nowUtc, cancellationToken) is not null;
        if (released) return;

        // ⚠ PARA — still held for this order, though it has just ended: a transaction with
        // its id is open. Nothing may be closed then; the caller's transaction rolls back.
        if (await _db.Set<MarketplaceListing>().AnyAsync(
                l => l.Id == order.ListingId && l.ActiveOrderId == order.Id, cancellationToken))
            throw new InvalidOperationException($"Order {order.Id} cannot close: its listing is still held for it.");
        _logger.LogWarning("Order {OrderId} closed, but its listing was not reserved for it.", order.Id);
    }

    /// <param name="exceptSeller">A seller who is hidden once the order has closed.</param>
    private async Task<decimal?> NextOfferPriceAsync(
        ClosedOrder order, Guid? exceptSeller, CancellationToken cancellationToken)
    {
        var terms = await _terms.GetAsync(cancellationToken);
        if (!terms.IsOpen) return null;
        var buyer = await _buyers.ReadAsync(
            order.BuyerId, terms, cancellationToken, new EndingOrder(order.Id, CountsForBuyer: false));
        if (buyer is null || buyer.User.IsSuspended) return null;
        return await _nextOffers.FindPriceAsync(
            order.ProductId, order.ListingId, exceptSeller, buyer, terms, cancellationToken);
    }

    private Task<ClosedOrder?> FindAsync(Guid orderId, CancellationToken cancellationToken) => (
        from o in _db.Set<MarketplaceOrder>().AsNoTracking()
        join listing in _db.Set<MarketplaceListing>().AsNoTracking() on o.ListingId equals listing.Id
        join product in _db.Set<MarketplaceProduct>().AsNoTracking() on listing.ProductId equals product.Id
        where o.Id == orderId
        select new ClosedOrder(o.Id, o.ListingId, o.SellerId, o.BuyerId, product.Id, product.MarketHashName))
        .SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Reasons that hide everything the seller has. The approval that fills the limit has no
    /// transaction yet when the others close (05 §12.4), so nothing else would say it.
    /// </summary>
    private static bool IsAboutWholeSeller(MarketplaceOrderCloseReason reason) =>
        reason is MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED
            or MarketplaceOrderCloseReason.SELLER_SALES_BAN or MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW;

    private void RequireTransaction()
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("An order closes inside the transaction that holds the account locks.");
    }

    private sealed record ClosedOrder(
        Guid Id, Guid ListingId, Guid SellerId, Guid BuyerId, Guid ProductId, string ItemName);

    private sealed record Prepared(
        ClosedOrder Order, OrderClosing Closing, OrderClosingRule Rule, PreparedFault? Fault, DateTime? BuyerBannedUntil,
        decimal? NextOfferPrice);

    /// <param name="Others">The seller's other waiting orders, when the event starts a ban.</param>
    private sealed record PreparedFault(SellerFaults.Plan Plan, IReadOnlyList<Prepared> Others);
}

/// <summary>T194 — the lowest price, from others, that the buyer could order the same product for.</summary>
/// <param name="OfOthers">Without the seller of the order, whom its closing may hide.</param>
public sealed record NextOffers(decimal? OfAnybody, decimal? OfOthers)
{
    public static readonly NextOffers None = new(null, null);
}
