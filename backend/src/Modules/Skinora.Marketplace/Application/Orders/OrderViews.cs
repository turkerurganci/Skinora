using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T193, T194 — an order as one of its parties sees it: MK21's answer (07 §13.7), which
/// MK19, MK23 and MK24 return too.
/// </summary>
/// <remarks>
/// Complete for an order that waits for the seller, and to the seller for one that closed
/// before the approval. The fields of the later stages (next offer, refund, payment notices)
/// come with the page's own endpoint (T196).
/// </remarks>
public sealed class OrderViews
{
    private readonly AppDbContext _db;
    private readonly BuyerStandingReader _buyers;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly IReputationScoreCalculator _scores;
    private readonly ISellerConditions _sellers;
    private readonly IListingPublication _publication;
    private readonly TimeProvider _clock;

    public OrderViews(
        AppDbContext db, BuyerStandingReader buyers, IMarketplaceTermsProvider terms,
        IReputationScoreCalculator scores, ISellerConditions sellers, IListingPublication publication,
        TimeProvider clock)
    {
        _db = db;
        _buyers = buyers;
        _terms = terms;
        _scores = scores;
        _sellers = sellers;
        _publication = publication;
        _clock = clock;
    }

    /// <param name="orderId">An order of the caller's; whose it is was checked before.</param>
    /// <param name="withRemainingWithdrawals">Also for an order that is no longer open (MK24).</param>
    public async Task<MarketOrderDto> ForBuyerAsync(
        Guid orderId, CancellationToken cancellationToken, bool withRemainingWithdrawals = false)
    {
        var row = await ReadAsync(orderId, isBuyer: true, cancellationToken);
        var publicId = await _db.Set<MarketplaceAccount>().AsNoTracking()
            .Where(a => a.UserId == row.Order.SellerId).Select(a => a.PublicId).SingleAsync(cancellationToken);
        var displayName = SellerDisplayName.Filter(row.Counterparty.SteamDisplayName);
        var isWaiting = row.Order.Status == MarketplaceOrderStatus.AWAITING_SELLER;
        return await ViewAsync(row, cancellationToken) with
        {
            Role = "BUYER",
            Counterparty = new OrderSellerDto(
                publicId, displayName, SellerDisplayName.Initial(displayName),
                await ScoreAsync(row.Counterparty, cancellationToken)),
            Closing = Closing(row.Order),
            RemainingWithdrawals = isWaiting || withRemainingWithdrawals
                ? await RemainingWithdrawalsAsync(row.Order.BuyerId, cancellationToken)
                : null,
            Actions = isWaiting ? ["WITHDRAW"] : [],
        };
    }

    /// <summary>T194 — for MK23, whose order has closed. What the seller may press next comes with T195 and T196.</summary>
    /// <inheritdoc cref="ForBuyerAsync" path="/param[@name='orderId']"/>
    public async Task<MarketOrderDto> ForSellerAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var row = await ReadAsync(orderId, isBuyer: false, cancellationToken);
        return await ViewAsync(row, cancellationToken) with
        {
            Role = "SELLER",
            Counterparty = new OrderBuyerDto(await ScoreAsync(row.Counterparty, cancellationToken)),
            SellerReceives = MarketPrice.Format(row.Order.Price),
            Listing = row.Order.Status == MarketplaceOrderStatus.CLOSED
                ? await ListingAsync(row.Listing, cancellationToken)
                : null,
            Closing = ClosingForSeller(row.Order),
        };
    }

    private async Task<OrderRow> ReadAsync(Guid orderId, bool isBuyer, CancellationToken cancellationToken) =>
        await (
            from order in _db.Set<MarketplaceOrder>().AsNoTracking()
            join listing in _db.Set<MarketplaceListing>().AsNoTracking() on order.ListingId equals listing.Id
            join product in _db.Set<MarketplaceProduct>().AsNoTracking() on listing.ProductId equals product.Id
            // Somebody who deleted the account stays in the order's history.
            join other in _db.Set<User>().IgnoreQueryFilters().AsNoTracking()
                on (isBuyer ? order.SellerId : order.BuyerId) equals other.Id
            where order.Id == orderId
            select new OrderRow(order, listing, product, other))
            .SingleAsync(cancellationToken);

    /// <summary>What both parties read; the rest is left empty.</summary>
    private async Task<MarketOrderDto> ViewAsync(OrderRow row, CancellationToken cancellationToken)
    {
        var (placed, now) = (row.Order, _clock.GetUtcNow().UtcDateTime);
        var transaction = placed.Status != MarketplaceOrderStatus.CONVERTED
            ? null
            : await _db.Set<Transaction>().AsNoTracking()
                .Where(t => t.Id == placed.Id)
                .Select(t => new Progress(t.Status, t.PaymentDeadline, t.TimeoutFrozenAt != null))
                .SingleOrDefaultAsync(cancellationToken);
        var isWaiting = placed.Status == MarketplaceOrderStatus.AWAITING_SELLER;
        var stage = Stage(placed.Status, transaction, now);

        return new MarketOrderDto(
            placed.Id,
            string.Create(CultureInfo.InvariantCulture, $"SK-{placed.Number}"),
            Role: string.Empty,
            stage,
            !isWaiting ? null
                : placed.TimeoutRemainingSeconds
                    ?? Math.Max(0, (int)Math.Ceiling((placed.ApprovalDeadline - now).TotalSeconds)),
            IsFrozen: isWaiting ? placed.TimeoutFrozenAt is not null : transaction?.IsFrozen == true,
            IsExtended: false,
            ApprovalTimeoutMinutes: (int)Math.Round((placed.ApprovalDeadline - placed.CreatedAt).TotalMinutes),
            placed.PaymentTimeoutMinutes,
            placed.DeliveryTimeoutMinutes,
            new OrderItemDto(
                row.Product.Slug, ProductNames.ItemName(row.Product.MarketHashName, row.Product.Exterior),
                row.Product.Exterior?.ToString(), row.Product.IconUrl,
                MarketplaceBrowseService.WithoutTrailingZeros(row.Listing.WearValue), row.Listing.PaintSeed,
                row.Listing.PhaseName, MarketplaceBrowseService.Stickers(row.Listing.Stickers)),
            Counterparty: string.Empty,
            MarketPrice.Format(placed.Price),
            MarketPrice.Format(placed.CommissionAmount),
            MarketPrice.Format(placed.NetworkFeeAmount),
            MarketPrice.Format(placed.TotalAmount),
            placed.Network.ToString(),
            SellerReceives: null,
            Listing: null,
            Closing: null,
            NextOffer: null,
            PayoutState: null,
            RefundState: null,
            PaymentNotices: [],
            RemainingWithdrawals: null,
            Actions: [],
            Log(placed),
            placed.CreatedAt);
    }

    private async Task<decimal?> ScoreAsync(User user, CancellationToken cancellationToken) =>
        await _scores.ComputeAsync(
            user.CompletedTransactionCount, user.SuccessfulTransactionRate, user.CreatedAt,
            _clock.GetUtcNow().UtcDateTime, cancellationToken) is { } score
            ? MarketplaceBrowseService.WithoutTrailingZeros(score)
            : null;

    /// <summary>The seller's panel says the same of it (07 §13.6).</summary>
    private async Task<OrderListingDto> ListingAsync(MarketplaceListing listing, CancellationToken cancellationToken)
    {
        var terms = await _terms.GetAsync(cancellationToken);
        var isOver = listing.Status == MarketplaceListingStatus.ACTIVE && listing.ExpiresAt <= terms.Now;
        IReadOnlyList<string> hidden = [];
        if (listing.Status == MarketplaceListingStatus.ACTIVE && !isOver
            && !await _publication.PublishedListings(terms).AnyAsync(o => o.Listing.Id == listing.Id, cancellationToken)
            && await _sellers.ReadAsync(listing.SellerId, terms, cancellationToken) is { } seller)
        {
            var networks = await _db.Set<MarketplaceListingNetwork>().AsNoTracking()
                .Where(n => n.ListingId == listing.Id).Select(n => n.Network).ToListAsync(cancellationToken);
            hidden = HiddenReasons.Of(
                seller, await _sellers.ReadAddressesAsync(listing.SellerId, cancellationToken), listing.Price,
                networks, terms);
            if (hidden.Count == 0) hidden = [HiddenReasons.ItemInSale];
        }
        return new OrderListingDto(
            listing.Id, (isOver ? MarketplaceListingStatus.CLOSED : listing.Status).ToString(), hidden);
    }

    private sealed record OrderRow(
        MarketplaceOrder Order, MarketplaceListing Listing, MarketplaceProduct Product, User Counterparty);

    private sealed record Progress(TransactionStatus Status, DateTime? PaymentDeadline, bool IsFrozen);

    private static string Stage(MarketplaceOrderStatus order, Progress? transaction, DateTime now) => order switch
    {
        MarketplaceOrderStatus.AWAITING_SELLER => "AWAITING_SELLER",
        MarketplaceOrderStatus.CLOSED => "CLOSED",
        _ => transaction?.Status switch
        {
            TransactionStatus.SELLER_CONFIRMED when transaction.PaymentDeadline <= now && !transaction.IsFrozen =>
                "AWAITING_FINALITY",
            TransactionStatus.PAYMENT_RECEIVED => "AWAITING_DELIVERY",
            TransactionStatus.ITEM_DELIVERED => "DELIVERED",
            TransactionStatus.COMPLETED => "COMPLETED",
            TransactionStatus.REFUNDED => "REFUNDED",
            TransactionStatus.CANCELLED_ADMIN or TransactionStatus.CANCELLED_BUYER
                or TransactionStatus.CANCELLED_SELLER or TransactionStatus.CANCELLED_TIMEOUT => "CANCELLED",
            _ => "AWAITING_PAYMENT",
        },
    };

    /// <summary>
    /// ⚠ GÜVENLİK — the reason as the buyer may hear it: a block of the seller's, a flag or a
    /// sanction on the seller are not told apart, and a detail goes only to its owner (07 §13.7).
    /// </summary>
    private static OrderClosingDto? Closing(MarketplaceOrder order) => order.CloseReason switch
    {
        null => null,
        MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK or MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE =>
            new OrderClosingDto("SELLER_CANNOT_COMPLETE", null, null),
        MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK => new OrderClosingDto("BUYER_SIDE_BLOCK", order.CloseDetail, null),
        MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED or MarketplaceOrderCloseReason.SELLER_SALES_BAN
            or MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW => new OrderClosingDto("SELLER_UNAVAILABLE", null, null),
        MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED => new OrderClosingDto(
            order.RestrictedParty == MarketplaceRestrictedParty.SELLER ? "SELLER_UNAVAILABLE" : "OWN_ACCOUNT_RESTRICTED",
            null, null),
        MarketplaceOrderCloseReason.ADMIN_CANCELLED => new OrderClosingDto("ADMIN_CANCELLED", null, order.CloseNote),
        { } reason => new OrderClosingDto(reason.ToString(), null, null),
    };

    /// <summary>
    /// ⚠ GÜVENLİK — the same from the seller's side: the buyer's flag, suspension or sanction
    /// reads like any other block of the buyer's, and the detail of that block is not told.
    /// </summary>
    private static OrderClosingDto? ClosingForSeller(MarketplaceOrder order) => order.CloseReason switch
    {
        null => null,
        MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK or MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE =>
            new OrderClosingDto("SELLER_SIDE_BLOCK", order.CloseDetail, null),
        MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK => new OrderClosingDto("BUYER_CANNOT_COMPLETE", null, null),
        MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED => new OrderClosingDto("SELLER_UNAVAILABLE", "ORDER_LIMIT", null),
        MarketplaceOrderCloseReason.SELLER_SALES_BAN => new OrderClosingDto("SELLER_UNAVAILABLE", "SALES_BAN", null),
        MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW => new OrderClosingDto("SELLER_UNAVAILABLE", "SELLER_REVIEW", null),
        MarketplaceOrderCloseReason.ACCOUNT_RESTRICTED => new OrderClosingDto(
            order.RestrictedParty == MarketplaceRestrictedParty.BUYER ? "BUYER_CANNOT_COMPLETE" : "OWN_ACCOUNT_RESTRICTED",
            null, null),
        MarketplaceOrderCloseReason.ADMIN_CANCELLED => new OrderClosingDto("ADMIN_CANCELLED", null, order.CloseNote),
        { } reason => new OrderClosingDto(reason.ToString(), null, null),
    };

    private static List<OrderLogEntryDto> Log(MarketplaceOrder order)
    {
        var log = new List<OrderLogEntryDto> { new("ORDER_CREATED", order.CreatedAt, null) };
        if (order.ConvertedAt is { } approvedAt) log.Add(new OrderLogEntryDto("SELLER_APPROVED", approvedAt, null));
        if (order.ClosedAt is { } closedAt) log.Add(new OrderLogEntryDto("ORDER_CLOSED", closedAt, null));
        return log;
    }

    private async Task<int?> RemainingWithdrawalsAsync(Guid buyerId, CancellationToken cancellationToken) =>
        (await _buyers.ReadAsync(buyerId, await _terms.GetAsync(cancellationToken), cancellationToken))
            ?.RemainingWithdrawals;
}
