using Microsoft.Data.SqlClient;

namespace Skinora.Shared.Persistence;

/// <summary>
/// T184 (05 §12.5) — runs one database transaction again when SQL Server chose
/// it as the deadlock victim (error 1205): at most <see cref="MaxRetries"/>
/// times, <see cref="MinDelayMs"/>–<see cref="MaxDelayMs"/> ms apart at random.
/// </summary>
/// <remarks>
/// The attempt opens, commits and disposes its own transaction and holds
/// nothing else: whatever is inside is repeated, so an outside call (Steam, a
/// blockchain service) stays out of it. When the retries run out the original
/// error reaches the caller.
/// </remarks>
public static class DeadlockRetry
{
    public const int MaxRetries = 2;
    public const int MinDelayMs = 50;
    public const int MaxDelayMs = 250;

    /// <summary>SQL Server error 1205.</summary>
    private const int DeadlockVictim = 1205;

    /// <param name="beforeRetry">
    /// Undoes what the failed attempt left in memory — normally
    /// <c>ChangeTracker.Clear</c>, when the attempt loads its own entities.
    /// </param>
    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> attempt,
        CancellationToken cancellationToken,
        Action? beforeRetry = null)
    {
        ArgumentNullException.ThrowIfNull(attempt);

        for (var retry = 0; ; retry++)
        {
            try
            {
                return await attempt(cancellationToken);
            }
            catch (Exception ex) when (retry < MaxRetries && IsDeadlockVictim(ex))
            {
                beforeRetry?.Invoke();
                await Task.Delay(Random.Shared.Next(MinDelayMs, MaxDelayMs + 1), cancellationToken);
            }
        }
    }

    /// <summary>EF wraps the driver's error more than once, so the whole chain is read.</summary>
    public static bool IsDeadlockVictim(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is SqlException { Number: DeadlockVictim }) return true;
        }
        return false;
    }
}
