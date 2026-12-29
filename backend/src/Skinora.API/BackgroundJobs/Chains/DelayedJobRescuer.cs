using Hangfire;
using Hangfire.States;
using Hangfire.Storage;
using Microsoft.Extensions.Options;

namespace Skinora.API.BackgroundJobs.Chains;

/// <summary>Outcome of one <see cref="DelayedJobRescuer.Run"/>.</summary>
/// <param name="Overdue">Jobs whose time had passed and that Hangfire had not queued.</param>
/// <param name="Failed">Jobs Hangfire had given up on before their first run.</param>
public sealed record DelayedJobRescueResult(int Overdue, int Failed);

/// <summary>
/// T223 (⚠ PARA) — queues the delayed jobs Hangfire's own
/// <c>DelayedJobScheduler</c> did not. Two ways a delayed job is lost there
/// (1.8.18, both reproduced in <c>SelfReschedulingChainTests</c>):
/// <list type="bullet">
/// <item>its poll needs one lock for the whole database; when a broken connection
/// leaves that lock on a session the database still considers alive, every poll
/// gives up after a minute, logs it at Debug, and <em>no</em> delayed job runs;</item>
/// <item>after five failed attempts it moves the job to Failed, past the retry
/// filter; the job never ran and nothing queues it again.</item>
/// </list>
/// This covers every delayed job: the chains, payment timeouts and warnings,
/// notification retries, and Hangfire's own automatic retries.
/// </summary>
/// <remarks>
/// Each job is moved the way the scheduler moves it — under the job's own lock and
/// only from the expected state — so racing a healthy scheduler queues it once.
/// Hangfire would wait 15 minutes for that lock; a dead session may hold it too, so
/// it is taken here first with <see cref="JobLockTimeout"/> and the job is skipped
/// when it is not free.
/// </remarks>
public sealed class DelayedJobRescuer
{
    /// <summary>
    /// How far back given-up jobs are looked for. Bounded: re-running a week-old
    /// one after an upgrade would send a message that no longer means anything.
    /// </summary>
    public static readonly TimeSpan FailedLookback = TimeSpan.FromHours(1);

    public static readonly TimeSpan JobLockTimeout = TimeSpan.FromSeconds(1);

    public const int BatchSize = 100;

    /// <summary>Start of the reason Hangfire writes on a job its delayed-job poll gave up on.</summary>
    public const string GivenUpReason = "Failed to change state to the 'Enqueued' one";

    private readonly JobStorage _storage;
    private readonly BackgroundJobStateChanger _stateChanger = new();
    private readonly TimeSpan _grace;
    private readonly TimeProvider _clock;
    private readonly ILogger<DelayedJobRescuer> _logger;

    public DelayedJobRescuer(
        JobStorage storage,
        IOptions<JobChainKeeperOptions> options,
        TimeProvider clock,
        ILogger<DelayedJobRescuer> logger)
    {
        _storage = storage;
        _grace = TimeSpan.FromSeconds(options.Value.DelayedJobGraceSeconds);
        _clock = clock;
        _logger = logger;
    }

    public DelayedJobRescueResult Run()
    {
        var now = _clock.GetUtcNow();
        var result = new DelayedJobRescueResult(
            Move(OverdueJobs(now - _grace), ScheduledState.StateName),
            Move(GivenUpJobs(now - FailedLookback), FailedState.StateName));

        if (result.Overdue > 0 || result.Failed > 0)
        {
            _logger.LogWarning(
                "Hangfire's delayed-job scheduler left {Overdue} due job(s) unqueued and gave up on {Failed}; they were queued here. "
                + "If this repeats, a dead database session probably holds its lock (DEPLOY_RUNBOOK §R).",
                result.Overdue, result.Failed);
        }

        return result;
    }

    private List<string> OverdueJobs(DateTimeOffset dueBefore)
    {
        using var connection = _storage.GetConnection();
        // "queue:id" entries are jobs scheduled onto a named queue; none are created here.
        return ((JobStorageConnection)connection)
            .GetFirstByLowestScoreFromSet("schedule", 0, dueBefore.ToUnixTimeSeconds(), BatchSize)
            .Where(id => !id.Contains(':'))
            .ToList();
    }

    private List<string> GivenUpJobs(DateTimeOffset failedAfter) =>
        _storage.GetMonitoringApi().FailedJobs(0, BatchSize)
            .Where(j => j.Value is { InFailedState: true, FailedAt: { } at, Reason: { } reason }
                        && at > failedAfter.UtcDateTime
                        && reason.StartsWith(GivenUpReason, StringComparison.Ordinal))
            .Select(j => j.Key)
            .Reverse() // newest first in the listing
            .ToList();

    private int Move(List<string> jobIds, string expectedState)
    {
        var moved = 0;
        foreach (var id in jobIds)
        {
            try
            {
                using var connection = _storage.GetConnection();
                using var jobLock = connection.AcquireDistributedJobLock(id, JobLockTimeout);
                var queued = new EnqueuedState { Reason = "Queued by DelayedJobRescuer" };
                if (_stateChanger.ChangeState(
                        new StateChangeContext(_storage, connection, id, queued, expectedState)) is not null) moved++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Delayed job {JobId} could not be queued; the next pass tries again.", id);
            }
        }
        return moved;
    }
}
