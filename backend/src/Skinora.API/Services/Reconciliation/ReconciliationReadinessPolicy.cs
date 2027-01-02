namespace Skinora.API.Services.Reconciliation;

/// <summary>
/// T229 (05 §3.3) — how long a round waits for a blockchain service that is not
/// open yet. The services start after the backend, and the round Hangfire makes
/// up for at start would otherwise always find them closed.
/// </summary>
/// <param name="MaxWait">From the start of the round; after it a closed service fails the round as any other error.</param>
/// <param name="Interval">Wait before each new try.</param>
public sealed record ReconciliationReadinessPolicy(TimeSpan MaxWait, TimeSpan Interval)
{
    /// <summary>A closed service fails the network's round at once.</summary>
    public static readonly ReconciliationReadinessPolicy None = new(TimeSpan.Zero, TimeSpan.Zero);

    /// <summary>
    /// What the API registers. A normal start opens the services within two
    /// minutes; ten leave room for a slow one and are nothing on a daily check.
    /// A service that stays down has its own alarm within minutes.
    /// </summary>
    public static readonly ReconciliationReadinessPolicy Production = new(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(15));
}
