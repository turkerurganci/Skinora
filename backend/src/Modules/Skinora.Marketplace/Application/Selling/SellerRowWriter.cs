using Microsoft.Extensions.Logging;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T190, T191 — writes the rows of a request one by one, each in a transaction of its
/// own: a row that fails takes nothing back from the others (07 §13.5, §13.6).
/// </summary>
internal static class SellerRowWriter
{
    /// <summary>
    /// After this many unexpected errors in a row the rest is not tried: with the
    /// database gone, a hundred items would each wait for their own timeout.
    /// </summary>
    private const int MaxFailuresInARow = 3;

    /// <summary>Fills the empty rows.</summary>
    /// <param name="write">
    /// Writes one row. Runs again after a deadlock, so it opens and commits its own
    /// transaction. A stop means no further row is tried.
    /// </param>
    /// <param name="refused">The row for a code.</param>
    /// <param name="hasWritten">Whether a row changed something.</param>
    /// <returns>Null when the rows are the answer. A stop when nothing was written and the seller, not a row, is why.</returns>
    public static async Task<Stop?> WriteAsync<TRow>(
        TRow?[] rows, Func<int, CancellationToken, Task<(TRow? Row, Stop? Stop)>> write,
        Func<int, string, TRow> refused, Func<TRow, bool> hasWritten,
        ILogger logger, Guid sellerId, CancellationToken cancellationToken) where TRow : class
    {
        Stop? stop = null;
        var written = false;
        var failures = 0;
        for (var i = 0; i < rows.Length; i++)
        {
            if (rows[i] is not null) continue;
            if (stop is null)
            {
                try
                {
                    var index = i;
                    (rows[i], stop) = await DeadlockRetry.RunAsync(ct => write(index, ct), cancellationToken);
                    failures = 0;
                    written |= rows[i] is { } row && hasWritten(row);
                }
                catch (Exception ex) when (DeadlockRetry.IsDeadlockVictim(ex))
                {
                    stop = new Stop(new SellerBlocker(SellingCodes.Busy), SellerEntry.BusyRetrySeconds);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Only the type: SQL Server repeats the item's number in its messages.
                    logger.LogError(
                        "A listing could not be written for user {UserId}: {ErrorType}.", sellerId, ex.GetType().Name);
                    rows[i] = refused(i, SellingCodes.UnexpectedError);
                    if (++failures == MaxFailuresInARow)
                    {
                        // Not a refusal of the seller: every row says so itself.
                        for (var rest = i + 1; rest < rows.Length; rest++)
                            rows[rest] ??= refused(rest, SellingCodes.UnexpectedError);
                        return null;
                    }
                }
            }
            if (stop is null) continue;
            if (stop.Reason is null || !written) return stop;
            rows[i] = refused(i, stop.Reason.Code);
        }
        return null;
    }

    /// <summary>Why no further row is tried.</summary>
    /// <param name="Reason">Null when the account itself is gone.</param>
    internal sealed record Stop(SellerBlocker? Reason, int RetryAfterSeconds = 0)
    {
        public static readonly Stop AccountGone = new((SellerBlocker?)null);

        public SellingAnswer<T> To<T>() where T : class =>
            Reason is null ? SellingAnswer<T>.Gone : SellingAnswer<T>.Refused(Reason, RetryAfterSeconds);
    }
}
