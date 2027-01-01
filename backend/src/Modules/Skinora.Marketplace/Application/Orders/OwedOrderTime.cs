using System.Collections.Concurrent;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 — the time of an outage that could not be given back to the waiting orders when the
/// backend started again. As long as something is owed nobody is told to have answered too
/// late; <see cref="IOrderDeadlines"/> pays it before it looks at any deadline.
/// </summary>
/// <remarks>
/// One for the process, in memory: the recovery runs once, when the process starts. A process
/// that ends before the next run of the job (30 s) forgets it.
/// </remarks>
public sealed class OwedOrderTime
{
    private readonly ConcurrentQueue<Debt> _debts = new();
    private readonly SemaphoreSlim _paying = new(1, 1);

    public bool IsOwed => !_debts.IsEmpty;

    internal void Add(Debt debt) => _debts.Enqueue(debt);

    /// <param name="pay">True when it was paid. An unpaid debt stays, and nothing after it is tried.</param>
    /// <returns>True when nothing is owed any more.</returns>
    internal async Task<bool> SettleAsync(Func<Debt, Task<bool>> pay, CancellationToken cancellationToken)
    {
        if (!IsOwed) return true;
        // Two runs at the same moment do not both pay.
        await _paying.WaitAsync(cancellationToken);
        try
        {
            while (_debts.TryPeek(out var debt))
            {
                if (!await pay(debt)) return false;
                _debts.TryDequeue(out _);
            }
            return true;
        }
        finally
        {
            _paying.Release();
        }
    }

    /// <param name="Since">When the backend was back: orders placed later are owed nothing.</param>
    internal sealed record Debt(DateTime Since, int Seconds);
}
