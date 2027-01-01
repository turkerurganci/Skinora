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
/// T193 — an order as its buyer sees it: MK21's answer (07 §13.7), which MK19 returns too.
/// </summary>
/// <remarks>
/// Complete for an order that waits for the seller. One that has gone on can come back from
/// a request sent again; its stage and closing reason are right, the fields of the later
/// stages (next offer, refund, payment notices) come with the page's own endpoint (T196).
/// </remarks>
public sealed class OrderViews
{
    private readonly AppDbContext _db;
    private readonly BuyerStandingReader _buyers;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly IReputationScoreCalculator _scores;
    private readonly TimeProvider _clock;

    public OrderViews(
        AppDbContext db, BuyerStandingReader buyers, IMarketplaceTermsProvider terms,
        IReputationScoreCalculator scores, TimeProvider clock)
    {
        _db = db;
        _buyers = buyers;
        _terms = terms;
        _scores = scores;
        _clock = clock;
    }

    /// <param name="orderId">An order of the caller's; whose it is was checked before.</param>
    public async Task<MarketOrderDto> ForBuyerAsync(Guid orderId, CancellationToken cancellationToken)
    {
        // Sellers who deleted their account stay in the order's history.
        var row = await (
            from order in _db.Set<MarketplaceOrder>().AsNoTracking()
            join listing in _db.Set<MarketplaceListing>().AsNoTracking() on order.ListingId equals listing.Id
            join product in _db.Set<MarketplaceProduct>().AsNoTracking() on listing.ProductId equals product.Id
            join account in _db.Set<MarketplaceAccount>().AsNoTracking() on order.SellerId equals account.UserId
            join seller in _db.Set<User>().IgnoreQueryFilters().AsNoTracking() on order.SellerId equals seller.Id
            where order.Id == orderId
            select new { Order = order, Listing = listing, Product = product, account.PublicId, Seller = seller })
            .SingleAsync(cancellationToken);
        var (placed, now) = (row.Order, _clock.GetUtcNow().UtcDateTime);
        var transaction = placed.Status != MarketplaceOrderStatus.CONVERTED
            ? null
            : await _db.Set<Transaction>().AsNoTracking()
                .Where(t => t.Id == orderId)
                .Select(t => new Progress(t.Status, t.PaymentDeadline, t.TimeoutFrozenAt != null))
                .SingleOrDefaultAsync(cancellationToken);
        var isWaiting = placed.Status == MarketplaceOrderStatus.AWAITING_SELLER;
        var stage = Stage(placed.Status, transaction, now);

        var displayName = SellerDisplayName.Filter(row.Seller.SteamDisplayName);
        var score = await _scores.ComputeAsync(
            row.Seller.CompletedTransactionCount, row.Seller.SuccessfulTransactionRate, row.Seller.CreatedAt, now,
            cancellationToken);

        return new MarketOrderDto(
            placed.Id,
            string.Create(CultureInfo.InvariantCulture, $"SK-{placed.Number}"),
            Role: "BUYER",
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
            new OrderCounterpartyDto(
                row.PublicId, displayName, SellerDisplayName.Initial(displayName),
                score is { } value ? MarketplaceBrowseService.WithoutTrailingZeros(value) : null),
            MarketPrice.Format(placed.Price),
            MarketPrice.Format(placed.CommissionAmount),
            MarketPrice.Format(placed.NetworkFeeAmount),
            MarketPrice.Format(placed.TotalAmount),
            placed.Network.ToString(),
            SellerReceives: null,
            Listing: null,
            Closing(placed),
            NextOffer: null,
            PayoutState: null,
            RefundState: null,
            PaymentNotices: [],
            RemainingWithdrawals: isWaiting ? await RemainingWithdrawalsAsync(placed.BuyerId, cancellationToken) : null,
            Actions: isWaiting ? ["WITHDRAW"] : [],
            Log(placed),
            placed.CreatedAt);
    }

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
