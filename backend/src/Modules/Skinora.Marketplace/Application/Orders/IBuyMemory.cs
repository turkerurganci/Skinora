namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T193 — what "Buy" keeps for a short time (06 §9.7): the failed attempts of the last hour
/// and the requests that are still running. When it cannot be reached nothing is known and
/// the order goes on; two orders for one request are prevented by the database.
/// </summary>
public interface IBuyMemory
{
    /// <summary>How long the buyer is blocked, after too many failed attempts; 0 = not blocked.</summary>
    Task<int> BlockedForSecondsAsync(Guid buyerId, int limit);

    /// <summary>
    /// Counts one failed attempt. The one that reaches <paramref name="limit"/> within an
    /// hour starts the hour in which nothing more is counted.
    /// </summary>
    Task RecordFailedAttemptAsync(Guid buyerId, int limit);

    /// <returns>False when the same request is still running.</returns>
    Task<bool> TryStartAsync(RunningRequest request);

    /// <summary>Ends what this request started; another one's mark stays.</summary>
    Task FinishAsync(RunningRequest request);
}

/// <param name="Mark">Tells two arrivals of the same request apart.</param>
public sealed record RunningRequest(Guid BuyerId, Guid ClientRequestId, Guid Mark)
{
    public static RunningRequest Of(Guid buyerId, Guid clientRequestId) =>
        new(buyerId, clientRequestId, Guid.NewGuid());
}
