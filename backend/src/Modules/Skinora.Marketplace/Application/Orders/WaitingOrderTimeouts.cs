using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Timeouts;

namespace Skinora.Marketplace.Application.Orders;

/// <inheritdoc cref="IWaitingOrderTimeouts"/>
/// <remarks>
/// The first stop wins, as with the transactions: an order stopped for maintenance does not
/// start again because Steam has come back. What was left is stored and is the authority
/// when the clock starts again (06 §8.1). Outside a transaction of the caller's an error stays
/// here: the transactions' clocks are stopped next and must not wait for the marketplace (O1).
/// <see cref="IOrderDeadlines"/> makes up for it within half a minute: a stop and its end it
/// sees for itself; the time of an outage is known only here, so it is kept as
/// <see cref="OwedOrderTime"/> until it has been given back.
/// </remarks>
public sealed class WaitingOrderTimeouts : IWaitingOrderTimeouts
{
    private readonly AppDbContext _db;
    private readonly OwedOrderTime _owed;
    private readonly IPlatformStops _stops;
    private readonly SteamSight _steam;
    private readonly TimeProvider _clock;
    private readonly ILogger<WaitingOrderTimeouts> _logger;

    public WaitingOrderTimeouts(
        AppDbContext db, OwedOrderTime owed, IPlatformStops stops, SteamSight steam, TimeProvider clock,
        ILogger<WaitingOrderTimeouts> logger)
    {
        _db = db;
        _owed = owed;
        _stops = stops;
        _steam = steam;
        _clock = clock;
        _logger = logger;
    }

    public async Task FreezeAsync(TimeoutFreezeReason reason, CancellationToken cancellationToken)
    {
        // The database takes any reason (06 §9.6); this keeps the others out.
        if (reason is not (TimeoutFreezeReason.MAINTENANCE or TimeoutFreezeReason.STEAM_OUTAGE)) return;
        var now = _clock.GetUtcNow().UtcDateTime;
        // DATEDIFF counts the seconds begun; from the next whole one it never gives more than was left.
        var from = now.AddTicks((TimeSpan.TicksPerSecond - now.Ticks % TimeSpan.TicksPerSecond) % TimeSpan.TicksPerSecond);
        await RunAsync(token => Waiting().Where(o => o.TimeoutFrozenAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.TimeoutFrozenAt, now)
                .SetProperty(o => o.TimeoutFreezeReason, reason)
                .SetProperty(o => o.TimeoutRemainingSeconds, o => o.ApprovalDeadline <= from
                    ? 0
                    : EF.Functions.DateDiffSecond(from, o.ApprovalDeadline))
                .SetProperty(o => o.UpdatedAt, now), token), cancellationToken);
    }

    public async Task ResumeAsync(TimeoutFreezeReason reason, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await RunAsync(async token =>
            // The maintenance may have hidden an outage of Steam's; the job asks again (05 §12.8).
            reason == TimeoutFreezeReason.MAINTENANCE && _steam.IsAwaited(await _stops.ReadAsync(token), now)
                ? 0
                : await Waiting().Where(o => o.TimeoutFrozenAt != null && o.TimeoutFreezeReason == reason)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(o => o.ApprovalDeadline, o => now.AddSeconds(o.TimeoutRemainingSeconds!.Value))
                        .SetProperty(o => o.TimeoutFrozenAt, (DateTime?)null)
                        .SetProperty(o => o.TimeoutFreezeReason, (TimeoutFreezeReason?)null)
                        .SetProperty(o => o.TimeoutRemainingSeconds, (int?)null)
                        .SetProperty(o => o.UpdatedAt, now), token), cancellationToken);
    }

    public async Task ExtendAsync(TimeSpan outage, CancellationToken cancellationToken)
    {
        var debt = DebtOf(outage);
        if (!await GiveBackAsync(debt, cancellationToken)) _owed.Add(debt);
    }

    public void Owe(TimeSpan outage) => _owed.Add(DebtOf(outage));

    private OwedOrderTime.Debt DebtOf(TimeSpan outage) =>
        new(_clock.GetUtcNow().UtcDateTime, (int)Math.Ceiling(outage.TotalSeconds));

    public Task<bool> SettleAsync(CancellationToken cancellationToken) =>
        _owed.SettleAsync(debt => GiveBackAsync(debt, cancellationToken), cancellationToken);

    /// <summary>
    /// One statement: all of them get it or none. What was placed after the outage is owed
    /// nothing; a clock that was stopped after it gets the time added to what is left.
    /// </summary>
    private Task<bool> GiveBackAsync(OwedOrderTime.Debt debt, CancellationToken cancellationToken)
    {
        var (since, seconds) = debt;
        var now = _clock.GetUtcNow().UtcDateTime;
        return RunAsync(token => Waiting()
            .Where(o => o.CreatedAt <= since && (o.TimeoutFrozenAt == null || o.TimeoutFrozenAt >= since))
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.ApprovalDeadline, o => o.TimeoutFrozenAt == null
                    ? o.ApprovalDeadline.AddSeconds(seconds)
                    : o.ApprovalDeadline)
                .SetProperty(o => o.TimeoutRemainingSeconds, o => o.TimeoutFrozenAt == null
                    ? null
                    : o.TimeoutRemainingSeconds + seconds)
                .SetProperty(o => o.UpdatedAt, now), token), cancellationToken);
    }

    /// <returns>False when it could not be done; the error is in the log.</returns>
    private async Task<bool> RunAsync(Func<CancellationToken, Task<int>> update, CancellationToken cancellationToken)
    {
        // Mostly nobody waits; then a stop of the transactions writes nothing here (O1). An order
        // placed in between is stopped by the job, like one placed a moment later.
        async Task<int> ChangeAsync(CancellationToken token) =>
            await Waiting().AnyAsync(token) ? await update(token) : 0;

        if (_db.Database.CurrentTransaction is not null)
        {
            await ChangeAsync(cancellationToken);
            return true;
        }
        try
        {
            await DeadlockRetry.RunAsync(ChangeAsync, cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                "The clocks of the waiting marketplace orders could not be changed: {ErrorType}.", ex.GetType().Name);
            return false;
        }
    }

    private IQueryable<MarketplaceOrder> Waiting() =>
        _db.Set<MarketplaceOrder>().Where(o => o.Status == MarketplaceOrderStatus.AWAITING_SELLER);
}
