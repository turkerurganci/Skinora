using Hangfire;
using Hangfire.Client;
using Hangfire.Logging;
using Hangfire.Server;
using Hangfire.Storage;

namespace Skinora.API.BackgroundJobs.Chains;

/// <summary>
/// T223 (⚠ PARA) — keeps each <see cref="JobChain"/> single. Every link carries a
/// number one above the newest link that ran, and a number runs once: when two
/// chains exist (a restart enqueues a link while the old one still waits in the
/// storage, two instances start together, a link is revived that was only late)
/// both offer the same number, the first one runs, and the other ends without
/// running or scheduling anything.
/// </summary>
/// <remarks>
/// <para>
/// Before this filter a skipped link still scheduled its successor, so every
/// restart added a chain that never ended (measured: 4 starts, 4 chains).
/// </para>
/// <para>
/// The check-and-claim runs under a short lock. The lock is not needed to make
/// progress: when a dead session holds it the link goes on without it, because a
/// chain that stopped for a lock is the failure this task is about. Two links
/// could then run the same number; the next number is again claimed by one.
/// </para>
/// </remarks>
public sealed class JobChainFilter : IClientFilter, IServerFilter
{
    public const string GenerationParameter = "ChainGeneration";

    private const string ClaimedItem = "Skinora.JobChain.Claimed";

    public static readonly TimeSpan ClaimLockTimeout = TimeSpan.FromSeconds(1);

    private static readonly object RegistrationSync = new();

    private readonly ILog _logger = LogProvider.GetLogger(typeof(JobChainFilter));

    /// <summary>Adds the filter to Hangfire's global filters, once per process.</summary>
    public static void Register()
    {
        lock (RegistrationSync)
        {
            if (!GlobalJobFilters.Filters.Any(f => f.Instance is JobChainFilter))
                GlobalJobFilters.Filters.Add(new JobChainFilter());
        }
    }

    public static string ClaimLock(JobChain chain) => "skinora:job-chain-claim:" + chain.Name;

    public void OnCreating(CreatingContext context)
    {
        if (JobChain.Of(context.Job.Type) is not { } chain) return;
        context.SetJobParameter(GenerationParameter, JobChainState.Read(context.Connection, chain).Generation + 1);
    }

    public void OnCreated(CreatedContext context)
    {
    }

    public void OnPerforming(PerformingContext context)
    {
        if (JobChain.Of(context.Job.Type) is not { } chain) return;

        using var claimLock = TryLock(context.Connection, chain);
        var jobId = context.BackgroundJob.Id;
        // A link created before T223 carries no number: it runs only while no link has.
        var generation = context.GetJobParameter<long?>(GenerationParameter) ?? 0;
        if (!JobChainState.Read(context.Connection, chain).Admits(jobId, generation))
        {
            context.Canceled = true;
            _logger.Info($"Job chain {chain.Name}: link {jobId} (generation {generation}) belongs to a replaced chain and ends here.");
            return;
        }

        JobChainState.WriteStarted(context.Connection, chain, jobId, generation, DateTime.UtcNow);
        context.Items[ClaimedItem] = true;
    }

    public void OnPerformed(PerformedContext context)
    {
        if (!context.Items.ContainsKey(ClaimedItem) || JobChain.Of(context.Job.Type) is not { } chain) return;
        try
        {
            JobChainState.WriteFinished(context.Connection, chain, DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            // The next link is already scheduled; failing this one would only repeat it.
            _logger.WarnException($"Job chain {chain.Name}: the end of link {context.BackgroundJob.Id} was not recorded.", ex);
        }
    }

    private IDisposable? TryLock(IStorageConnection connection, JobChain chain)
    {
        try
        {
            return connection.AcquireDistributedLock(ClaimLock(chain), ClaimLockTimeout);
        }
        catch (DistributedLockTimeoutException)
        {
            _logger.Warn($"Job chain {chain.Name}: the claim lock is held by another session; the link goes on without it.");
            return null;
        }
    }
}
