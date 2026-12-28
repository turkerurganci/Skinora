namespace Skinora.API.Services.Reconciliation;

/// <summary>
/// T180 (08 §11.8) — how often a balance chunk that could not be read is read
/// again within the same reconciliation round. The more deposits a round reads
/// the likelier one of its chunks hits a passing outage; without a second try a
/// single timeout would cost the network its whole daily check.
/// </summary>
/// <param name="MaxRetries">Extra attempts after the first one.</param>
/// <param name="Delay">Wait before each extra attempt.</param>
public sealed record ReconciliationChunkRetryPolicy(int MaxRetries, TimeSpan Delay)
{
    /// <summary>A failed chunk ends the network's round at once.</summary>
    public static readonly ReconciliationChunkRetryPolicy None = new(0, TimeSpan.Zero);

    /// <summary>08 §11.8 — at most 2 more times, 30 seconds apart. What the API registers.</summary>
    public static readonly ReconciliationChunkRetryPolicy Production = new(2, TimeSpan.FromSeconds(30));
}
