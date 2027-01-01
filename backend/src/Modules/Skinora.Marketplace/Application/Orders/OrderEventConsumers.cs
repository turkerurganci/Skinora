using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 (05 §12.6 "Olay anında kapatma") — an account flag or a suspension closes the
/// person's waiting orders.
/// </summary>
/// <remarks>
/// <para>
/// In a scope of its own: the dispatcher's context is shared by every consumer of the event,
/// and closing opens transactions and clears what is tracked (09 §9.3).
/// </para>
/// <para>
/// An error stays here: the same event carries P2P's own work, which must not wait for the
/// marketplace (O1). What is left is closed by <see cref="IOrderDeadlines"/> within half a
/// minute, and an approval in that time is refused by its own check. Closing twice changes
/// nothing, so no record is kept of the event.
/// </para>
/// </remarks>
public sealed class RestrictedAccountOrderConsumer
    : INotificationHandler<AccountSuspendedEvent>, INotificationHandler<FraudFlagCreatedEvent>
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<RestrictedAccountOrderConsumer> _logger;

    public RestrictedAccountOrderConsumer(IServiceScopeFactory scopes, ILogger<RestrictedAccountOrderConsumer> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    public Task Handle(AccountSuspendedEvent notification, CancellationToken cancellationToken) =>
        CloseAsync(notification.EventId, notification.UserId, cancellationToken);

    public Task Handle(FraudFlagCreatedEvent notification, CancellationToken cancellationToken) =>
        notification.Scope == FraudFlagScope.ACCOUNT_LEVEL
            ? CloseAsync(notification.EventId, notification.UserId, cancellationToken)
            : Task.CompletedTask;

    private async Task CloseAsync(Guid eventId, Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IRestrictedOrders>()
                .CloseForUserAsync(userId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                "The waiting orders behind event {EventId} are left to the deadline job: {ErrorType}.",
                eventId, ex.GetType().Name);
        }
    }
}

/// <summary>T194 — how many orders closed before the approval, and why (05 §12.12). The API host publishes it.</summary>
public interface IOrderClosingObserver
{
    void Closed(MarketplaceOrderCloseReason reason, BlockchainNetwork network);
}

/// <summary>
/// T194 — counts a closing from its event: whoever closed the order, and only when the
/// database kept it. An event delivered twice is counted twice; it is a measure, not a
/// record, and never a reason for the buyer's notice to wait.
/// </summary>
public sealed class OrderClosingMeter : INotificationHandler<MarketplaceOrderClosedEvent>
{
    private readonly AppDbContext _db;
    private readonly IOrderClosingObserver? _observer;
    private readonly ILogger<OrderClosingMeter> _logger;

    /// <param name="observer">Null in a host without metrics: the event has other consumers, which must not miss it.</param>
    public OrderClosingMeter(AppDbContext db, ILogger<OrderClosingMeter> logger, IOrderClosingObserver? observer = null)
    {
        _db = db;
        _observer = observer;
        _logger = logger;
    }

    public async Task Handle(MarketplaceOrderClosedEvent notification, CancellationToken cancellationToken)
    {
        if (_observer is null) return;
        try
        {
            var network = await _db.Set<MarketplaceOrder>().AsNoTracking()
                .Where(o => o.Id == notification.OrderId).Select(o => (BlockchainNetwork?)o.Network)
                .SingleOrDefaultAsync(cancellationToken);
            if (network is { } on) _observer.Closed(notification.CloseReason, on);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                "The closing of order {OrderId} was not counted: {ErrorType}.", notification.OrderId, ex.GetType().Name);
        }
    }
}
