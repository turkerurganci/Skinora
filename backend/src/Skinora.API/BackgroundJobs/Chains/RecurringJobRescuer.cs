using System.Globalization;
using Cronos;
using Hangfire;
using Hangfire.Client;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;
using Microsoft.Extensions.Options;

namespace Skinora.API.BackgroundJobs.Chains;

/// <summary>Outcome of one <see cref="RecurringJobRescuer.Run"/>.</summary>
/// <param name="Late">Jobs found past their time, whether or not they could be queued.</param>
/// <param name="Queued">Of which queued here.</param>
/// <param name="Closed">Jobs Hangfire had switched off, whether or not they could be reopened.</param>
/// <param name="Reopened">Of which reopened and queued here.</param>
public sealed record RecurringJobRescueResult(
    int Late, int Queued, IReadOnlyList<string> Closed, int Reopened)
{
    public static readonly RecurringJobRescueResult Nothing = new(0, 0, [], 0);
}

/// <summary>
/// T226 (⚠ PARA) — queues the recurring jobs Hangfire's own
/// <c>RecurringJobScheduler</c> did not, and reopens the ones it switched off
/// (1.8.18, both reproduced in <c>RecurringJobRescueTests</c>):
/// <list type="bullet">
/// <item>its poll needs one lock for the whole database
/// (<c>recurring-jobs:lock</c>); while a dead session holds it no recurring job
/// runs: no payout is sent, no delivery is verified, nothing is reconciled;</item>
/// <item>after one failed attempt to queue a job and five more, a few seconds
/// apart, it writes the job off: no next time, and so never late either.</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>
/// <b>Once per due time.</b> The job is queued the way the scheduler does it:
/// under the recurring job's own lock, from the record read inside that lock, and
/// the next time is written in the same transaction as the queued job. Another
/// keeper or a scheduler that comes back finds the next time already moved.
/// A job whose last run still waits or works is not queued again. Keepers first
/// take a lock of their own (<see cref="KeeperLock"/>), always in that order, so
/// two of them never work on one job, however slow the first is; Hangfire never
/// takes it, so the two locks cannot be waited for in a circle.
/// </para>
/// <para>
/// <b>The job's own lock may be held by the same dead session.</b> Hangfire waits
/// a minute for it. When the job is <see cref="LockedJobGrace"/> late nobody is
/// making progress behind that lock, and the job is queued without it. No lock is
/// broken and no session is ended. Only Hangfire's own scheduler can still hold it:
/// should that be alive after all and stuck between reading the record and writing
/// it, it queues the same turn a second time. Recurring jobs are written for that
/// (09 §13.5), and the ones that send money hold their own lock.
/// </para>
/// <para>
/// <b>Closed on purpose stays closed.</b> Hangfire leaves the error on a job it
/// switched off. A record without one (a schedule that never comes, a hand-closed
/// job) is left alone, and a removed job has no record. A job whose code is gone
/// cannot be reopened; it is left closed and logged once.
/// </para>
/// </remarks>
public sealed class RecurringJobRescuer
{
    /// <summary>Hangfire's sorted set of recurring job ids; the score is the next time, −1 = none.</summary>
    private const string JobSet = "recurring-jobs";

    /// <summary>How long each of the two locks is waited for.</summary>
    public static readonly TimeSpan JobLockTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Twice the minute Hangfire's scheduler itself waits for the job's lock.</summary>
    public static readonly TimeSpan LockedJobGrace = TimeSpan.FromMinutes(2);

    /// <summary>A keeper's lock that stays held is logged again after this long, not at every pass.</summary>
    public static readonly TimeSpan HeldLockReminder = TimeSpan.FromHours(1);

    public const int BatchSize = 100;

    private readonly JobStorage _storage;
    private readonly BackgroundJobFactory _factory = new();
    private readonly TimeSpan _grace;
    private readonly TimeProvider _clock;
    private readonly ILogger<RecurringJobRescuer> _logger;

    // After a start every job that came due while the backend was down is late at
    // once; Hangfire gets one grace period to hand them out.
    private readonly DateTime _startedAt;
    private readonly HashSet<string> _unusable = [];

    // Jobs whose rescue lock was held in the last pass: the turn that is missing and when it was logged.
    private Dictionary<string, (DateTime? DueAt, DateTime LoggedAt)> _heldLocks = [];
    private Dictionary<string, (DateTime? DueAt, DateTime LoggedAt)> _heldLocksOfThisPass = [];

    public RecurringJobRescuer(
        JobStorage storage,
        IOptions<JobChainKeeperOptions> options,
        TimeProvider clock,
        ILogger<RecurringJobRescuer> logger)
    {
        _storage = storage;
        _grace = TimeSpan.FromSeconds(options.Value.RecurringJobGraceSeconds);
        _clock = clock;
        _logger = logger;
        _startedAt = clock.GetUtcNow().UtcDateTime;
    }

    public RecurringJobRescueResult Run()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        if (now - _startedAt < _grace) return RecurringJobRescueResult.Nothing;

        _heldLocksOfThisPass = [];
        int late = 0, queued = 0, reopened = 0;
        foreach (var id in Ids(0, JobHelper.ToTimestamp(now - _grace)))
        {
            var (found, done) = Rescue(id, now);
            if (found != Condition.Late) continue;
            late++;
            if (done) queued++;
        }

        var closed = new List<string>();
        foreach (var id in Ids(-1, -1))
        {
            var (found, done) = Rescue(id, now);
            if (found != Condition.Closed) continue;
            closed.Add(id);
            if (done) reopened++;
        }

        // A lock not met in this pass was released: held again, it is news again.
        _heldLocks = _heldLocksOfThisPass;

        if (queued > 0)
        {
            _logger.LogWarning(
                "Hangfire's recurring-job scheduler left {Late} due job(s) unqueued; {Queued} queued here. "
                + "If this repeats, a dead database session probably holds its lock (DEPLOY_RUNBOOK §R).",
                late, queued);
        }

        return new RecurringJobRescueResult(late, queued, closed, reopened);
    }

    private List<string> Ids(double fromScore, double toScore)
    {
        using var connection = _storage.GetConnection();
        return ((JobStorageConnection)connection).GetFirstByLowestScoreFromSet(JobSet, fromScore, toScore, BatchSize) ?? [];
    }

    private (Condition Found, bool Done) Rescue(string id, DateTime now)
    {
        var found = Condition.Fine;
        try
        {
            using var connection = _storage.GetConnection();
            var record = Record.Read(connection, id);
            found = record.ConditionAt(now - _grace);
            if (found == Condition.Fine || LastRunIsNotOver(connection, record, now)) return (found, false);

            using var keeperLock = TryLock(connection, KeeperLock(id));
            if (keeperLock is null)
            {
                // Another keeper is at it. One that died leaves the lock in its session; going
                // around it would queue the job twice beside a slow one, so the log asks for help.
                if (!(now - record.DueAt < LockedJobGrace)) ReportHeldLock(id, record.DueAt, now);
                return (found, false);
            }
            // The resource Hangfire itself locks for one recurring job.
            using var jobLock = TryLock(connection, $"lock:recurring-job:{id}");
            if (jobLock is null)
            {
                if (now - record.DueAt < LockedJobGrace) return (found, false);
                _logger.LogWarning("The lock of recurring job {RecurringJob} is held by another session; going on without it.", id);
            }

            // Read again inside the locks: whoever held them may have queued the job.
            record = Record.Read(connection, id);
            if (record.ConditionAt(now - _grace) != found || LastRunIsNotOver(connection, record, now)) return (found, false);
            if (JobOf(id, record) is not { } job) return (Condition.Fine, false);

            var jobId = Queue(connection, id, record, job, now);
            if (jobId is null) return (found, false);
            if (found == Condition.Closed)
            {
                _logger.LogError(
                    "Recurring job {RecurringJob} had been switched off by Hangfire after repeated errors; it is open again "
                    + "and was queued (Hangfire job {JobId}). Last error: {Error}", id, jobId, record.Error);
            }
            return (found, true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Recurring job {RecurringJob} could not be queued; the next pass tries again.", id);
            return (found, false);
        }
    }

    /// <summary>Logs at once, then every <see cref="HeldLockReminder"/> while the same turn waits behind the lock.</summary>
    private void ReportHeldLock(string id, DateTime? dueAt, DateTime now)
    {
        if (_heldLocks.TryGetValue(id, out var known) && known.DueAt == dueAt && now - known.LoggedAt < HeldLockReminder)
        {
            _heldLocksOfThisPass[id] = known;
            return;
        }

        _heldLocksOfThisPass[id] = (dueAt, now);
        _logger.LogWarning(
            "Recurring job {RecurringJob} is late and another session holds its rescue lock {Lock}; it is not queued here. "
            + "Logged again every {Reminder} while it lasts: then that session is probably dead (DEPLOY_RUNBOOK §R.3).",
            id, KeeperLock(id), HeldLockReminder);
    }

    /// <summary>
    /// Is the last run still waiting for a worker or working? Trusted for
    /// <see cref="JobChainKeeper.LongestRun"/> only: a run may also hang.
    /// </summary>
    private static bool LastRunIsNotOver(IStorageConnection connection, Record record, DateTime now) =>
        record.LastJobId is { } last
        && now - record.LastExecution < JobChainKeeper.LongestRun
        && connection.GetStateData(last)?.Name is var state
        && (state == EnqueuedState.StateName || state == ProcessingState.StateName);

    public static string KeeperLock(string recurringJobId) => "skinora:recurring-job-rescue:" + recurringJobId;

    private static IDisposable? TryLock(IStorageConnection connection, string resource)
    {
        try
        {
            return connection.AcquireDistributedLock(resource, JobLockTimeout);
        }
        catch (DistributedLockTimeoutException)
        {
            return null;
        }
    }

    private Job? JobOf(string id, Record record)
    {
        try
        {
            return InvocationData.DeserializePayload(record.Payload).DeserializeJob();
        }
        catch (Exception ex)
        {
            if (_unusable.Add(id))
            {
                _logger.LogWarning(
                    ex, "Recurring job {RecurringJob} names code this version does not have; it is left as it is.", id);
            }
            return null;
        }
    }

    /// <summary>What Hangfire's <c>TriggerRecurringJob</c> + <c>UpdateRecurringJob</c> do, in one transaction.</summary>
    private string? Queue(IStorageConnection connection, string id, Record record, Job job, DateTime now)
    {
        var next = record.NextAfter(now);
        var context = new CreateContext(_storage, connection, job, initialState: null);
        context.Parameters["RecurringJobId"] = id;
        context.Parameters["Time"] = JobHelper.ToTimestamp(now);
        var created = _factory.Create(context);
        if (created is null) return null; // a client filter refused it

        using var transaction = connection.CreateWriteTransaction();
        _factory.StateMachine.ApplyState(new ApplyStateContext(
            _storage, connection, transaction, created,
            new EnqueuedState { Reason = "Queued by RecurringJobRescuer" }, oldStateName: null));
        transaction.SetRangeInHash(Record.Key(id), new Dictionary<string, string>
        {
            ["LastExecution"] = JobHelper.SerializeDateTime(now),
            ["LastJobId"] = created.Id,
            ["NextExecution"] = next is { } at ? JobHelper.SerializeDateTime(at) : string.Empty,
            ["Error"] = string.Empty,
            ["RetryAttempt"] = "0",
        });
        transaction.AddToSet(JobSet, id, next is { } score ? JobHelper.ToTimestamp(score) : -1);
        transaction.Commit();
        return created.Id;
    }

    private enum Condition
    {
        Fine,
        Late,
        Closed,
    }

    /// <summary>Hangfire's record of one recurring job (the hash <c>recurring-job:{id}</c>).</summary>
    private sealed record Record(
        bool Exists, string? Payload, string? Cron, string? TimeZoneId,
        DateTime? NextExecution, DateTime? LastExecution, string? LastJobId, string? Error)
    {
        public static string Key(string id) => "recurring-job:" + id;

        public static Record Read(IStorageConnection connection, string id)
        {
            var hash = connection.GetAllEntriesFromHash(Key(id)) ?? [];
            return new Record(
                hash.Count > 0, Text("Job"), Text("Cron"), Text("TimeZoneId"),
                Time("NextExecution"), Time("LastExecution"), Text("LastJobId"), Text("Error"));

            string? Text(string field) => hash.GetValueOrDefault(field) is { Length: > 0 } text ? text : null;
            DateTime? Time(string field) => Text(field) is { } text ? JobHelper.DeserializeDateTime(text) : null;
        }

        /// <summary>When the run that is missing was due; null for a closed job that never ran.</summary>
        public DateTime? DueAt => NextExecution ?? LastExecution;

        public Condition ConditionAt(DateTime dueBefore) =>
            !Exists ? Condition.Fine
            : NextExecution is { } next ? next <= dueBefore ? Condition.Late : Condition.Fine
            : Error is null ? Condition.Fine : Condition.Closed;

        /// <summary>Same reading of the schedule as Hangfire: five fields, or six with seconds.</summary>
        public DateTime? NextAfter(DateTime now)
        {
            var fields = Cron!.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
            var schedule = CronExpression.Parse(Cron, fields == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard);
            return schedule.GetNextOccurrence(
                DateTime.SpecifyKind(now, DateTimeKind.Utc),
                TimeZoneId is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId));
        }
    }
}
