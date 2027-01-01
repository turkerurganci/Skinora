using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Timeouts;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 (05 §12.8) — the self-rescheduling job around <see cref="IOrderDeadlines"/>, every
/// 30 s, as often as P2P's deadline scanner and by the same setting. One of the chains the
/// API host keeps alive (T223, 09 §13.4).
/// </summary>
public interface IMarketplaceOrderDeadlineJob
{
    Task RunAndRescheduleAsync();
}

/// <inheritdoc cref="IMarketplaceOrderDeadlineJob"/>
public sealed class MarketplaceOrderDeadlineJob : IMarketplaceOrderDeadlineJob
{
    private readonly IOrderDeadlines _deadlines;
    private readonly IBackgroundJobScheduler _scheduler;
    private readonly TimeoutSchedulingOptions _options;
    private readonly ILogger<MarketplaceOrderDeadlineJob> _logger;

    public MarketplaceOrderDeadlineJob(
        IOrderDeadlines deadlines, IBackgroundJobScheduler scheduler, IOptions<TimeoutSchedulingOptions> options,
        ILogger<MarketplaceOrderDeadlineJob> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _deadlines = deadlines;
        _scheduler = scheduler;
        _options = options.Value;
        _logger = logger;
    }

    public async Task RunAndRescheduleAsync()
    {
        try
        {
            await _deadlines.RunAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError("Marketplace order deadlines: the run failed: {ErrorType}.", ex.GetType().Name);
        }
        finally
        {
            try
            {
                _scheduler.Schedule<IMarketplaceOrderDeadlineJob>(
                    j => j.RunAndRescheduleAsync(), TimeSpan.FromSeconds(_options.DeadlineScannerIntervalSeconds));
            }
            catch (Exception ex)
            {
                _logger.LogCritical(
                    ex, "The marketplace order deadline job could not reschedule itself — the job chain keeper restarts the chain.");
            }
        }
    }
}

/// <summary>T194 — one look at the orders that wait for their seller.</summary>
public interface IOrderDeadlines
{
    /// <summary>
    /// Closes those whose time has run out, whose party is restricted, or all of them when
    /// the marketplace is closed; reminds each seller once when half of the time is gone.
    /// </summary>
    Task RunAsync(CancellationToken cancellationToken);
}

/// <inheritdoc cref="IOrderDeadlines"/>
/// <remarks>
/// Running twice, also at the same moment, changes nothing: a closing asks for the order's
/// state again, under the lock, and a reminder belongs to the one that wrote the stamp.
/// Every order is a transaction of its own, so a run that dies leaves no half of one. Every
/// part of a run is on its own too: a read is made again when it was a deadlock's victim
/// (05 §12.5), and one that cannot be made costs its part only, until the next run.
/// </remarks>
public sealed class OrderDeadlines : IOrderDeadlines
{
    private readonly AppDbContext _db;
    private readonly OrderCloser _closer;
    private readonly IRestrictedOrders _restricted;
    private readonly IPlatformStops _stops;
    private readonly IWaitingOrderTimeouts _clocks;
    private readonly SteamSight _steam;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly IOutboxService _outbox;
    private readonly TimeProvider _clock;
    private readonly ILogger<OrderDeadlines> _logger;

    public OrderDeadlines(
        AppDbContext db,
        OrderCloser closer,
        IRestrictedOrders restricted,
        IPlatformStops stops,
        IWaitingOrderTimeouts clocks,
        SteamSight steam,
        IMarketplaceTermsProvider terms,
        IOutboxService outbox,
        TimeProvider clock,
        ILogger<OrderDeadlines> logger)
    {
        _db = db;
        _closer = closer;
        _restricted = restricted;
        _stops = stops;
        _clocks = clocks;
        _steam = steam;
        _terms = terms;
        _outbox = outbox;
        _clock = clock;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // Null = it could not be read. Then the parts below ask for themselves.
        bool? isOpen = null;
        await PartAsync(
            "the marketplace's switch", async token => isOpen = await ReadAsync(_terms.IsOpenAsync, token), cancellationToken);
        if (isOpen == false)
        {
            await PartAsync("what the closed marketplace left", CloseEverythingAsync, cancellationToken);
            return;
        }

        // The orders that fail are in the log; the others have a deadline too.
        await PartAsync("restricted orders", _restricted.CloseAllAsync, cancellationToken);

        var isTimeOwed = true;
        await PartAsync(
            "the time of an outage", async token => isTimeOwed = !await _clocks.SettleAsync(token), cancellationToken);
        await PartAsync("the clocks", SetClocksAsync, cancellationToken);
        if (isTimeOwed)
        {
            // Nobody is blamed for, or reminded of, an end that is too early (02 §3.3).
            _logger.LogError("Marketplace order deadlines: the time of an outage is still owed; no order is closed for its time.");
            return;
        }
        await PartAsync("orders whose time is over", CloseLateAsync, cancellationToken);
        await PartAsync("reminders", RemindAsync, cancellationToken);
    }

    /// <summary>05 §12.13 — what the closing itself left behind. A stopped clock stops nothing here.</summary>
    private Task CloseEverythingAsync(CancellationToken cancellationToken) =>
        EachAsync(
            Waiting().OrderBy(o => o.Id), "closed with the marketplace",
            async (id, token) => await _closer.CloseAsync(
                id,
                async (_, _, ct) => await _terms.IsOpenAsync(ct) ? null : ClosedMarketplace,
                token, mayOfferNext: false) is not null,
            cancellationToken);

    private Task CloseLateAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        // The first to run out first: an absence is counted with that order's buyer (02 §24.6).
        return EachAsync(
            Waiting().Where(o => o.TimeoutFrozenAt == null && o.ApprovalDeadline <= now)
                .OrderBy(o => o.ApprovalDeadline).ThenBy(o => o.Id),
            "closed",
            async (id, token) => await _closer.CloseAsync(
                id,
                // Asked again here: a seller is not blamed for an order nobody could approve.
                async (order, at, ct) => await _terms.IsOpenAsync(ct) ? ApprovalTime.ClosingOf(order, at) : ClosedMarketplace,
                token) is not null,
            cancellationToken);
    }

    private static OrderClosing ClosedMarketplace => OrderClosing.Because(MarketplaceOrderCloseReason.MARKETPLACE_CLOSED);

    /// <summary>Makes up for a stop, or the end of one, that did not reach every order.</summary>
    private async Task SetClocksAsync(CancellationToken cancellationToken)
    {
        var stops = await ReadAsync(_stops.ReadAsync, cancellationToken);
        // At every run, also while nothing has to start: how long it has not been known counts.
        _steam.IsAwaited(stops, _clock.GetUtcNow().UtcDateTime);
        (TimeoutFreezeReason Reason, bool? IsOn)[] known =
            [(TimeoutFreezeReason.MAINTENANCE, stops.Maintenance), (TimeoutFreezeReason.STEAM_OUTAGE, stops.SteamOutage)];
        // First the ends: an order may have to go over from one reason to the other.
        foreach (var stop in known.Where(s => s.IsOn == false)) await _clocks.ResumeAsync(stop.Reason, cancellationToken);
        foreach (var stop in known.Where(s => s.IsOn == true)) await _clocks.FreezeAsync(stop.Reason, cancellationToken);
    }

    private async Task RemindAsync(CancellationToken cancellationToken)
    {
        var terms = await ReadAsync(_terms.GetAsync, cancellationToken);
        if (!terms.IsOpen) return;
        var setting = terms.ApprovalTimeoutMinutes;
        var now = _clock.GetUtcNow().UtcDateTime;
        var latest = now.AddMinutes(setting / 2d);
        await EachAsync(
            Unreminded(now).Where(o => o.ApprovalDeadline <= latest).OrderBy(o => o.Id),
            "reminded",
            (id, token) => DeadlockRetry.RunAsync(
                ct => RemindAsync(id, setting, ct), token, _db.ChangeTracker.Clear),
            cancellationToken);
    }

    /// <summary>The stamp and the event are one transaction: both or neither.</summary>
    private async Task<bool> RemindAsync(Guid orderId, int settingMinutes, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var order = await (
            from o in Unreminded(now)
            join listing in _db.Set<MarketplaceListing>().AsNoTracking() on o.ListingId equals listing.Id
            join product in _db.Set<MarketplaceProduct>().AsNoTracking() on listing.ProductId equals product.Id
            where o.Id == orderId
            select new { o.SellerId, o.CreatedAt, o.ApprovalDeadline, product.MarketHashName })
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null
            || !ApprovalTime.IsHalfGone(order.CreatedAt, order.ApprovalDeadline, settingMinutes, now)
            || await Unreminded(now).Where(o => o.Id == orderId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.ApprovalReminderSentAt, now)
                    .SetProperty(o => o.UpdatedAt, now), cancellationToken) != 1)
            return false;

        await _outbox.PublishAsync(
            new MarketplaceOrderApprovalReminderEvent(
                Guid.NewGuid(), orderId, order.SellerId, order.MarketHashName,
                Math.Max(1, (int)(order.ApprovalDeadline - now).TotalMinutes), now),
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>A part that fails is left for the next run and does not stop the others.</summary>
    private async Task PartAsync(string what, Func<CancellationToken, Task> run, CancellationToken cancellationToken)
    {
        try
        {
            await run(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _db.ChangeTracker.Clear();
            // Only the type: a database message can repeat an address.
            _logger.LogError(
                "Marketplace order deadlines: {What} left for the next run: {ErrorType}.", what, ex.GetType().Name);
        }
    }

    /// <summary>A plain read can be the deadlock's victim too (05 §12.5).</summary>
    private Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken) =>
        DeadlockRetry.RunAsync(read, cancellationToken, _db.ChangeTracker.Clear);

    /// <summary>One that fails is left for the next run and does not stop the others.</summary>
    private async Task EachAsync(
        IQueryable<MarketplaceOrder> orders, string what, Func<Guid, CancellationToken, Task<bool>> handle,
        CancellationToken cancellationToken)
    {
        var done = 0;
        foreach (var id in await ReadAsync(orders.Select(o => o.Id).ToListAsync, cancellationToken))
        {
            try
            {
                if (await handle(id, cancellationToken)) done++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _db.ChangeTracker.Clear();
                // Only the type: a database message can repeat an address.
                _logger.LogError(
                    "Marketplace order deadlines: {OrderId} could not be {What}: {ErrorType}.", id, what, ex.GetType().Name);
            }
        }
        if (done > 0) _logger.LogInformation("Marketplace order deadlines: {Count} {What}.", done, what);
    }

    private IQueryable<MarketplaceOrder> Waiting() =>
        _db.Set<MarketplaceOrder>().AsNoTracking().Where(o => o.Status == MarketplaceOrderStatus.AWAITING_SELLER);

    private IQueryable<MarketplaceOrder> Unreminded(DateTime now) =>
        Waiting().Where(o => o.ApprovalReminderSentAt == null && o.TimeoutFrozenAt == null && o.ApprovalDeadline > now);
}
