using System.Globalization;
using Hangfire.Storage;

namespace Skinora.API.BackgroundJobs.Chains;

/// <summary>
/// T223 — what is remembered about a chain: its newest link that ran. Kept in
/// Hangfire's own storage (a hash per chain), next to the jobs it describes.
/// </summary>
/// <param name="Generation">Number of the newest link that ran; 0 before the first one.</param>
/// <param name="JobId">Hangfire id of that link.</param>
/// <param name="StartedAt">When its run began (UTC).</param>
/// <param name="FinishedAt">When a link of the chain last ran to its end (UTC).</param>
public sealed record JobChainState(long Generation, string? JobId, DateTime? StartedAt, DateTime? FinishedAt)
{
    public static readonly JobChainState Empty = new(0, null, null, null);

    /// <summary>Last sign of life.</summary>
    public DateTime? LastRunAt => FinishedAt > StartedAt || StartedAt is null ? FinishedAt : StartedAt;

    /// <summary>
    /// May this link run? Each generation runs once: a link that is not newer than
    /// the newest one that ran belongs to a chain that has been replaced. The same
    /// job may run again — Hangfire repeats one whose process died.
    /// </summary>
    public bool Admits(string jobId, long generation) =>
        JobId is null || jobId == JobId || generation > Generation;

    public static JobChainState Read(IStorageConnection connection, JobChain chain)
    {
        var hash = connection.GetAllEntriesFromHash(Key(chain));
        if (hash is null) return Empty;
        return new JobChainState(
            long.TryParse(hash.GetValueOrDefault(nameof(Generation)), CultureInfo.InvariantCulture, out var g) ? g : 0,
            hash.GetValueOrDefault(nameof(JobId)),
            Time(hash.GetValueOrDefault(nameof(StartedAt))),
            Time(hash.GetValueOrDefault(nameof(FinishedAt))));
    }

    public static void WriteStarted(
        IStorageConnection connection, JobChain chain, string jobId, long generation, DateTime startedAt) =>
        connection.SetRangeInHash(Key(chain), new Dictionary<string, string>
        {
            [nameof(Generation)] = generation.ToString(CultureInfo.InvariantCulture),
            [nameof(JobId)] = jobId,
            [nameof(StartedAt)] = startedAt.ToString("O", CultureInfo.InvariantCulture),
        });

    public static void WriteFinished(IStorageConnection connection, JobChain chain, DateTime finishedAt) =>
        connection.SetRangeInHash(Key(chain), new Dictionary<string, string>
        {
            [nameof(FinishedAt)] = finishedAt.ToString("O", CultureInfo.InvariantCulture),
        });

    private static string Key(JobChain chain) => "skinora:job-chain:" + chain.Name;

    private static DateTime? Time(string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) ? time : null;
}
