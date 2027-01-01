using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 — the seller refuses an order (MK23), the buyer withdraws one (MK24), both before
/// the approval (03 §13.8, §13.12). Neither gives a reason. Also while the marketplace is
/// closed (07 §13.1).
/// </summary>
public interface IOrderStops
{
    Task<OrderAnswer<OrderStoppedDto>> RejectAsync(Guid sellerId, Guid orderId, CancellationToken cancellationToken);

    Task<OrderAnswer<OrderStoppedDto>> WithdrawAsync(Guid buyerId, Guid orderId, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IOrderStops"/>
public sealed class OrderStops : IOrderStops
{
    private readonly AppDbContext _db;
    private readonly OrderCloser _closer;
    private readonly OrderViews _views;
    private readonly OwedOrderTime _owed;

    public OrderStops(AppDbContext db, OrderCloser closer, OrderViews views, OwedOrderTime owed)
    {
        _owed = owed;
        _db = db;
        _closer = closer;
        _views = views;
    }

    public Task<OrderAnswer<OrderStoppedDto>> RejectAsync(
        Guid sellerId, Guid orderId, CancellationToken cancellationToken) =>
        StopAsync(sellerId, orderId, MarketplaceOrderCloseReason.SELLER_REJECTED, cancellationToken);

    public Task<OrderAnswer<OrderStoppedDto>> WithdrawAsync(
        Guid buyerId, Guid orderId, CancellationToken cancellationToken) =>
        StopAsync(buyerId, orderId, MarketplaceOrderCloseReason.BUYER_WITHDREW, cancellationToken);

    private async Task<OrderAnswer<OrderStoppedDto>> StopAsync(
        Guid userId, Guid orderId, MarketplaceOrderCloseReason reason, CancellationToken cancellationToken)
    {
        var bySeller = reason == MarketplaceOrderCloseReason.SELLER_REJECTED;
        try
        {
            if (await ReadAsync(ct => FindUserAsync(userId, ct), cancellationToken) is not { } user)
                return OrderAnswer<OrderStoppedDto>.Gone;
            if (user.IsSuspended) return OrderAnswer<OrderStoppedDto>.Refused(BuyerEntry.Suspended);

            // Somebody who is no party is not told that the order exists.
            var order = await ReadAsync(ct => FindAsync(orderId, ct), cancellationToken);
            if (order is null || (order.SellerId != userId && order.BuyerId != userId))
                return Refused(OrderCodes.OrderNotFound);
            if (userId != (bySeller ? order.SellerId : order.BuyerId))
                return Refused(bySeller ? OrderCodes.NotSeller : OrderCodes.NotBuyer);

            await _closer.CloseAsync(
                orderId,
                // The time may be over though the job has not come by yet. Then that is the
                // reason: a buyer is not charged for a seller who did not answer. Not while the
                // order is owed the time of an outage: then it is not known to be over.
                (waiting, now, _) => Task.FromResult<OrderClosing?>(
                    (_owed.IsOwed ? null : ApprovalTime.ClosingOf(waiting, now)) ?? OrderClosing.Because(reason)),
                cancellationToken, mayOfferNext: bySeller);

            // Closed by this request, or by the same one sent before: the same answer.
            var after = await ReadAsync(ct => FindAsync(orderId, ct), cancellationToken);
            return after?.CloseReason == reason
                ? OrderAnswer<OrderStoppedDto>.Of(new OrderStoppedDto(await ReadAsync(
                    ct => bySeller
                        ? _views.ForSellerAsync(orderId, ct)
                        : _views.ForBuyerAsync(orderId, ct, withRemainingWithdrawals: true),
                    cancellationToken)))
                : Refused(OrderCodes.OrderNotOpen);
        }
        catch (Exception ex) when (BuyerEntry.IsBusy(ex))
        {
            return OrderAnswer<OrderStoppedDto>.Refused(BuyerEntry.Busy);
        }
    }

    private static OrderAnswer<OrderStoppedDto> Refused(string code) =>
        OrderAnswer<OrderStoppedDto>.Refused(new OrderRefusal(code));

    private Task<Caller?> FindUserAsync(Guid userId, CancellationToken cancellationToken) =>
        _db.Set<User>().AsNoTracking()
            .Where(u => u.Id == userId && !u.IsDeactivated)
            .Select(u => new Caller(u.IsSuspended))
            .SingleOrDefaultAsync(cancellationToken);

    private Task<Parties?> FindAsync(Guid orderId, CancellationToken cancellationToken) =>
        _db.Set<MarketplaceOrder>().AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new Parties(o.SellerId, o.BuyerId, o.CloseReason))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>A plain read can be the deadlock's victim too (05 §12.5).</summary>
    private Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken) =>
        DeadlockRetry.RunAsync(read, cancellationToken, _db.ChangeTracker.Clear);

    private sealed record Caller(bool IsSuspended);

    private sealed record Parties(Guid SellerId, Guid BuyerId, MarketplaceOrderCloseReason? CloseReason);
}
