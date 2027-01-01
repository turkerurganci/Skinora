using Skinora.Shared.Enums;

namespace Skinora.Transactions.Application.Timeouts;

/// <summary>
/// T194 (05 §12.2 row 12) — the clock of the marketplace orders that wait for their
/// seller: they are not transactions yet, but the same stops hold for them (02 §3.3).
/// Implemented by <c>Skinora.Marketplace</c>; optional, falls back to
/// <see cref="NoWaitingOrderTimeouts"/>.
/// </summary>
/// <remarks>
/// Each call is one statement that is kept at once, or with the caller's transaction when
/// one is open. The orders are not in the counts and records of the transactions.
/// </remarks>
public interface IWaitingOrderTimeouts
{
    /// <summary>
    /// Stops the clock of every waiting order whose clock runs. Maintenance and a Steam
    /// outage do; a network's outage does not: the approval needs no network (05 §12.6).
    /// </summary>
    Task FreezeAsync(TimeoutFreezeReason reason, CancellationToken cancellationToken);

    /// <summary>
    /// Starts the clocks stopped for this reason again, with the time that was left. After a
    /// maintenance not before it is known whether Steam is there; the orders' own job sees to it.
    /// </summary>
    Task ResumeAsync(TimeoutFreezeReason reason, CancellationToken cancellationToken);

    /// <summary>
    /// Gives the running clocks the time the platform itself was down (05 §4.4). When that
    /// fails the time is owed, until <see cref="SettleAsync"/>.
    /// </summary>
    Task ExtendAsync(TimeSpan outage, CancellationToken cancellationToken);

    /// <summary>
    /// Only writes that time down as owed, without touching the database: for a recovery that
    /// failed, and may be made again by a backend that starts anew.
    /// </summary>
    void Owe(TimeSpan outage);

    /// <summary>Gives back what an <see cref="ExtendAsync"/> could not, or an <see cref="Owe"/> wrote down.</summary>
    /// <returns>True when nothing is owed any more; until then no order's time is known to be over.</returns>
    Task<bool> SettleAsync(CancellationToken cancellationToken);
}

/// <summary>Does nothing: the marketplace is not wired in.</summary>
public sealed class NoWaitingOrderTimeouts : IWaitingOrderTimeouts
{
    public static readonly NoWaitingOrderTimeouts Instance = new();

    private NoWaitingOrderTimeouts() { }

    public Task FreezeAsync(TimeoutFreezeReason reason, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task ResumeAsync(TimeoutFreezeReason reason, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task ExtendAsync(TimeSpan outage, CancellationToken cancellationToken) => Task.CompletedTask;

    public void Owe(TimeSpan outage) { }

    public Task<bool> SettleAsync(CancellationToken cancellationToken) => Task.FromResult(true);
}
