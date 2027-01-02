using System.Collections.Concurrent;
using System.Globalization;
using Hangfire;
using Hangfire.Client;
using Hangfire.Common;
using Hangfire.Storage;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.BackgroundJobs.Chains;
using Skinora.API.Tests.Integration.NetworkDimension;
using Skinora.Shared.Tests.Integration;

namespace Skinora.API.Tests.Integration.JobChains;

/// <summary>
/// T226 (⚠ PARA) — recurring jobs on Hangfire's real SQL Server storage: what
/// happens when a dead session holds the scheduler's lock, when Hangfire switches
/// a job off, and that a healthy schedule is left alone.
/// </summary>
/// <remarks>
/// Nothing here goes through <c>JobStorage.Current</c> or the static
/// <c>RecurringJob</c>: both belong to the whole test process. Every host has its
/// own storage object and the jobs are registered through it.
/// </remarks>
public sealed class RecurringJobRescueTests : IntegrationTestBase
{
    private const string Name = "t226-job";
    private const string SchedulerLock = "HangFire:recurring-jobs:lock";
    private const string JobLock = "HangFire:lock:recurring-job:" + Name;
    private const string EverySecond = "* * * * * *";
    private const string Daily = "0 3 * * *";

    /// <summary>The only occurrence is a 31st of February.</summary>
    private const string Never = "0 0 31 2 *";

    private readonly Runs _runs = new();
    private readonly List<JobChainHost> _hosts = [];

    static RecurringJobRescueTests() => NetworkDimensionTestSupport.RegisterAllModules();

    private JobChainHost NewHost(JobChainKeeperOptions? options = null, IJobFilterProvider? filters = null)
    {
        var host = new JobChainHost(ConnectionString, filters, s => s.AddSingleton(_runs), options);
        _hosts.Add(host);
        return host;
    }

    private static void Register(JobChainHost host, string cron, string name = Name) =>
        new RecurringJobManager(host.Storage).AddOrUpdate<CountedJob>(name, j => j.Run(name), cron);

    // ---------------- the scheduler is stuck ----------------

    /// <summary>The state the backlog row describes: measured with the lock held 150 s, 0 runs.</summary>
    [Fact]
    public async Task AJobRuns_WhileADeadSessionHoldsTheSchedulersLock()
    {
        await using var host = NewHost();
        await host.StartAsync(withHooks: false);
        Register(host, EverySecond);
        await WaitForRunsAsync(2);

        await using var deadSession = await host.HoldLockAsync(SchedulerLock);
        await Task.Delay(TimeSpan.FromSeconds(2)); // what the last poll handed out may still run

        await WaitForRunsAsync(3);
        Assert.True(host.Observed.RecurringQueued >= 3);
        Assert.True(host.Observed.RecurringStalled);
        Assert.Equal(1, _runs.MostAtOnce);
    }

    /// <summary>The same dead session may hold the lock of the job it was queuing when it died.</summary>
    [Fact]
    public async Task AJobRuns_WhenItsOwnLockIsHeldToo()
    {
        await using var host = NewHost();
        await using var scheduler = await host.HoldLockAsync(SchedulerLock);
        Register(host, Daily);
        await host.MakeLateAsync(Name, TimeSpan.FromMinutes(5));
        await using var jobLock = await host.HoldLockAsync(JobLock);

        await host.StartAsync(withHooks: false);

        await WaitForRunsAsync(1);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Equal(1, _runs.Count);
    }

    /// <summary>Hangfire itself waits a minute for that lock; a holder that is only slow is not overtaken.</summary>
    [Fact]
    public async Task AJobWhoseLockIsHeld_IsNotQueued_WhileItIsOnlyALittleLate()
    {
        await using var host = NewHost();
        Register(host, Daily);
        await host.MakeLateAsync(Name, TimeSpan.FromMinutes(1));
        await using var jobLock = await host.HoldLockAsync(JobLock);

        var result = NewRescuer(host).Run();

        Assert.Equal((1, 0), (result.Late, result.Queued));
        Assert.Empty(await host.JobIdsAsync(typeof(CountedJob), "Enqueued"));
    }

    [Fact]
    public async Task AJobThatIsStillRunning_IsNotJoinedByASecondRun()
    {
        _runs.Length = TimeSpan.FromSeconds(8);
        await using var host = NewHost();
        await using var scheduler = await host.HoldLockAsync(SchedulerLock);
        Register(host, EverySecond);
        await host.StartAsync(withHooks: false);

        await WaitForRunsAsync(3);

        Assert.Equal(1, _runs.MostAtOnce);
        Assert.True(host.Observed.RecurringStalled);
    }

    // ---------------- Hangfire switched the job off ----------------

    /// <summary>
    /// The real path: the scheduler fails to create the job six times in a row
    /// and takes it off the schedule, where it is not even late.
    /// </summary>
    [Fact]
    public async Task AJobHangfireSwitchedOff_RunsAgain_AndIsReported()
    {
        var fault = new FailCreation();
        await using var host = NewHost(filters: new JobFilterCollection { fault });
        await host.StartAsync(withKeeper: false, withHooks: false);
        Register(host, EverySecond);
        await WaitForRunsAsync(1);

        fault.On = true;
        await JobChainHost.WaitUntilAsync(
            async () => (await host.RecurringJobAsync(Name)) is { NextExecution: null, Error: not null },
            TimeSpan.FromSeconds(90), "Hangfire did not switch the job off");
        fault.On = false;
        var before = _runs.Count;
        await Task.Delay(TimeSpan.FromSeconds(4));
        Assert.Equal(before, _runs.Count); // Hangfire does not come back to it

        await using var keeper = NewHost();
        await keeper.StartAsync(withHooks: false);

        await WaitForRunsAsync(3); // the run the keeper queued, then the schedule again
        Assert.Contains(Name, keeper.Observed.RecurringClosed);
        Assert.Equal(1, keeper.Observed.RecurringReopened);
        var job = await host.RecurringJobAsync(Name);
        Assert.Null(job.Error);
        Assert.NotNull(job.NextExecution);
    }

    [Theory]
    [InlineData("never")]   // a schedule without an occurrence
    [InlineData("by hand")] // taken off the schedule, no error
    [InlineData("removed")]
    public async Task AJobClosedOnPurpose_StaysClosed(string how)
    {
        await using var host = NewHost();
        Register(host, how == "never" ? Never : Daily);
        if (how == "by hand") await host.CloseRecurringJobAsync(Name, error: null);
        if (how == "removed") new RecurringJobManager(host.Storage).RemoveIfExists(Name);
        await host.StartAsync(withHooks: false);

        await Task.Delay(TimeSpan.FromSeconds(6));

        Assert.Equal(0, _runs.Count);
        Assert.Empty(host.Observed.RecurringClosed);
        Assert.Null((await host.RecurringJobAsync(Name)).NextExecution);
    }

    /// <summary>An upgrade that drops a job leaves its record; nobody can run it and nobody is called for it.</summary>
    [Fact]
    public async Task AClosedJobWhoseCodeIsGone_IsLeftAlone_WithoutAnAlarm()
    {
        await using var host = NewHost();
        Register(host, Daily);
        await host.CloseRecurringJobAsync(Name, error: "System.IO.FileNotFoundException");
        await host.SetRecurringJobFieldAsync(
            Name, "Job", """{"t":"Skinora.Gone.OldJob, Skinora.Gone","m":"Execute"}""");

        var result = NewRescuer(host).Run();

        Assert.Empty(result.Closed);
        Assert.Equal(0, result.Reopened);
    }

    // ---------------- once ----------------

    /// <summary>Two backends, each with its own keeper, and the scheduler that wakes up in between.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALateJob_IsQueuedOnce_ByTwoKeepersAndTheScheduler(bool closed)
    {
        await using var first = NewHost();
        await using var second = NewHost();
        const int jobs = 12;
        for (var i = 0; i < jobs; i++)
        {
            Register(first, Daily, $"{Name}-{i}");
            if (closed) await first.CloseRecurringJobAsync($"{Name}-{i}", error: "the database went away");
            else await first.MakeLateAsync($"{Name}-{i}", TimeSpan.FromMinutes(5));
        }

        // The scheduler runs in the second host; no keeper loop, the passes are made here.
        var keepers = new[] { NewRescuer(first), NewRescuer(second), NewRescuer(first), NewRescuer(second) };
        using var start = new Barrier(keepers.Length + 1);
        var passes = keepers.Select(k => Task.Run(() =>
        {
            start.SignalAndWait();
            return k.Run();
        })).ToList();
        var scheduler = Task.Run(async () =>
        {
            start.SignalAndWait();
            await second.StartAsync(withKeeper: false, withHooks: false);
        });
        await Task.WhenAll([.. passes, scheduler]);

        await JobChainHost.WaitUntilAsync(
            () => Task.FromResult(_runs.Count >= jobs), TimeSpan.FromSeconds(90), "the jobs did not all run");
        await Task.Delay(TimeSpan.FromSeconds(3));
        for (var i = 0; i < jobs; i++) Assert.Equal(1, _runs.Of($"{Name}-{i}"));
    }

    /// <summary>The job's own lock is out of reach: the keepers still have one among themselves.</summary>
    [Fact]
    public async Task ALateJobWhoseLockIsDead_IsQueuedOnce_ByFourKeepers()
    {
        await using var host = NewHost();
        Register(host, Daily);
        await host.MakeLateAsync(Name, TimeSpan.FromMinutes(5));
        await using var jobLock = await host.HoldLockAsync(JobLock);

        var keepers = Enumerable.Range(0, 4).Select(_ => NewRescuer(host)).ToList();
        using var start = new Barrier(keepers.Count);
        var passes = await Task.WhenAll(keepers.Select(k => Task.Run(() =>
        {
            start.SignalAndWait();
            return k.Run();
        })));

        Assert.Equal(1, passes.Sum(p => p.Queued));
        Assert.Single(await host.JobIdsAsync(typeof(CountedJob), "Enqueued"));
    }

    /// <summary>
    /// The holder of the job's lock is a keeper that is alive and only slow: it has read the
    /// record and not written it yet. The second keeper does not go around it.
    /// </summary>
    [Fact]
    public async Task ALateJob_IsQueuedOnce_WhenTheKeeperHoldingItsLockIsSlow()
    {
        await using var slow = NewHost();
        await using var other = NewHost();
        new RecurringJobManager(slow.Storage).AddOrUpdate<SlowlyQueuedJob>(Name, j => j.Run(), Daily);
        await slow.MakeLateAsync(Name, TimeSpan.FromMinutes(5));
        using var gate = new QueueGate(slow.Storage);

        var slowPass = Task.Run(() => NewRescuer(slow).Run());
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30));
        var otherPass = await Task.Run(() => NewRescuer(other).Run());
        gate.Open();

        Assert.Equal(1, (await slowPass).Queued);
        Assert.Equal((1, 0), (otherPass.Late, otherPass.Queued));
        Assert.Single(await slow.JobIdsAsync(typeof(SlowlyQueuedJob), "Enqueued"));
        Assert.Equal(0, NewRescuer(other).Run().Late);
    }

    /// <summary>
    /// T229 — the keeper's own lock is left behind in a dead session. It is not gone
    /// around (that would queue the job twice beside a slow keeper), but the log names it.
    /// </summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(5, 1)]
    public async Task AKeeperLockNobodyReleases_IsNotGoneAround_ButIsLogged(int minutesLate, int warnings)
    {
        await using var host = NewHost();
        Register(host, Daily);
        await host.MakeLateAsync(Name, TimeSpan.FromMinutes(minutesLate));
        await using var deadSession = await host.HoldLockAsync("HangFire:" + RecurringJobRescuer.KeeperLock(Name));
        var log = new WarningLog();

        var pass = NewRescuer(host, log).Run();

        Assert.Equal((1, 0), (pass.Late, pass.Queued));
        Assert.Empty(await host.JobIdsAsync(typeof(CountedJob), "Enqueued"));
        Assert.Equal(warnings, log.Lines.Count(l => l.Contains(RecurringJobRescuer.KeeperLock(Name), StringComparison.Ordinal)));
    }

    /// <summary>
    /// T229 tur 1 bulgu 5 — a pass every ten seconds logged the same held lock about
    /// 8,600 times a day. It is logged at once, then once an hour; another job's lock,
    /// and one that was released and is held again, are logged at once again.
    /// </summary>
    [Fact]
    public async Task AKeeperLockThatStaysHeld_IsLoggedOnce_ThenHourly_AndAtOnceWhenItIsHeldAgain()
    {
        const string other = "t229-other";
        await using var host = NewHost();
        Register(host, Daily);
        Register(host, Daily, other);
        await host.MakeLateAsync(Name, TimeSpan.FromMinutes(5));
        var log = new WarningLog();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var rescuer = new RecurringJobRescuer(
            host.Storage, Options.Create(new JobChainKeeperOptions { RecurringJobGraceSeconds = 0 }), clock, log);
        int Lines(string job) => log.Lines.Count(l => l.Contains(RecurringJobRescuer.KeeperLock(job), StringComparison.Ordinal));
        void Passes(int count)
        {
            for (var i = 0; i < count; i++)
            {
                rescuer.Run();
                clock.Advance(TimeSpan.FromSeconds(10));
            }
        }

        var deadSession = await host.HoldLockAsync("HangFire:" + RecurringJobRescuer.KeeperLock(Name));
        Passes(4);
        Assert.Equal(1, Lines(Name));

        // A second lock is news of its own and does not repeat the first.
        await host.MakeLateAsync(other, TimeSpan.FromMinutes(5));
        await using var otherSession = await host.HoldLockAsync("HangFire:" + RecurringJobRescuer.KeeperLock(other));
        Passes(3);
        Assert.Equal((1, 1), (Lines(Name), Lines(other)));

        clock.Advance(RecurringJobRescuer.HeldLockReminder - TimeSpan.FromMinutes(2));
        Passes(1);
        Assert.Equal((1, 1), (Lines(Name), Lines(other)));
        clock.Advance(TimeSpan.FromMinutes(2));
        Passes(3);
        Assert.Equal((2, 2), (Lines(Name), Lines(other)));

        // Released: the job is queued. Late and held again: said at once.
        await deadSession.DisposeAsync();
        Assert.Equal(1, rescuer.Run().Queued);
        foreach (var id in await host.JobIdsAsync(typeof(CountedJob), "Enqueued")) host.Client.Delete(id);
        await host.MakeLateAsync(Name, TimeSpan.FromMinutes(5));
        await using var nextSession = await host.HoldLockAsync("HangFire:" + RecurringJobRescuer.KeeperLock(Name));
        Passes(2);
        Assert.Equal((3, 2), (Lines(Name), Lines(other)));

        // Another turn waits behind the lock: it changed hands between two passes.
        await host.MakeLateAsync(Name, TimeSpan.FromMinutes(20));
        Passes(2);
        Assert.Equal((4, 2), (Lines(Name), Lines(other)));
    }

    /// <summary>
    /// The holder is Hangfire's own live scheduler, stuck between reading the record and
    /// writing it. Up to the grace the keeper waits. Past it the scheduler cannot be told
    /// from a dead session and queues the same turn a second time: the limit 09 §13.4 names.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 2)]
    public async Task ALateJob_BesideALiveScheduler_ThatIsStuckWhileQueuingIt(int minutesLate, int copies)
    {
        await using var scheduler = NewHost();
        await using var keeper = NewHost();
        new RecurringJobManager(scheduler.Storage).AddOrUpdate<SlowlyQueuedJob>(Name, j => j.Run(), Daily);
        await scheduler.MakeLateAsync(Name, TimeSpan.FromMinutes(minutesLate));
        using var gate = new QueueGate(scheduler.Storage);

        await scheduler.StartAsync(withKeeper: false, withHooks: false);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(60));
        var pass = NewRescuer(keeper).Run();
        gate.Open();

        Assert.Equal((1, copies - 1), (pass.Late, pass.Queued));
        await JobChainHost.WaitUntilAsync(
            async () => await scheduler.FinishedRunsAsync(typeof(SlowlyQueuedJob)) >= copies,
            TimeSpan.FromSeconds(60), "the job did not run");
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Equal(copies, await scheduler.FinishedRunsAsync(typeof(SlowlyQueuedJob)));
        Assert.Equal(0, NewRescuer(keeper).Run().Late); // one turn, not a loop
    }

    // ---------------- normal running ----------------

    /// <summary>The production limits, a job every second and a start with work that came due meanwhile.</summary>
    [Fact]
    public async Task AHealthySchedule_IsNeverRescued()
    {
        await using var host = NewHost(new JobChainKeeperOptions { IntervalSeconds = 0.5 });
        Register(host, EverySecond);
        Register(host, Daily, "t226-missed");
        await host.MakeLateAsync("t226-missed", TimeSpan.FromHours(2));
        await host.StartAsync(withHooks: false);

        await WaitForRunsAsync(1);
        // Past the grace period, or the passes would have had nothing to judge.
        await Task.Delay(TimeSpan.FromSeconds(new JobChainKeeperOptions().RecurringJobGraceSeconds + 10));

        Assert.True(_runs.Count > 10);
        Assert.Equal(1, _runs.Of("t226-missed")); // Hangfire's own catch-up
        Assert.Equal(0, host.Observed.RecurringQueued);
        Assert.Empty(host.Observed.RecurringClosed);
        Assert.False(host.Observed.RecurringStalled);
    }

    /// <summary>After a start everything that came due is late at once; that is Hangfire's to hand out.</summary>
    [Fact]
    public async Task AfterAStart_HangfireGetsTheGracePeriodFirst()
    {
        await using var host = NewHost();
        Register(host, Daily);
        await host.MakeLateAsync(Name, TimeSpan.FromHours(2));

        var rescuer = new RecurringJobRescuer(
            host.Storage, Options.Create(new JobChainKeeperOptions()), TimeProvider.System, NullLogger<RecurringJobRescuer>.Instance);

        Assert.Equal(RecurringJobRescueResult.Nothing, rescuer.Run());
    }

    /// <summary>No grace period, so one pass can be made at once.</summary>
    private static RecurringJobRescuer NewRescuer(JobChainHost host, ILogger<RecurringJobRescuer>? log = null) =>
        new(host.Storage, Options.Create(new JobChainKeeperOptions { RecurringJobGraceSeconds = 0 }),
            TimeProvider.System, log ?? NullLogger<RecurringJobRescuer>.Instance);

    private sealed class WarningLog : ILogger<RecurringJobRescuer>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Lines.Add(formatter(state, exception));
        }
    }

    private Task WaitForRunsAsync(int more)
    {
        var target = _runs.Count + more;
        return JobChainHost.WaitUntilAsync(
            () => Task.FromResult(_runs.Count >= target), TimeSpan.FromSeconds(90), $"the job did not run {more} more time(s)",
            () => WhyAsync(target));
    }

    /// <summary>T231 — was the job not queued, or did no worker take it? All that the database and the keepers know.</summary>
    private async Task<string> WhyAsync(int target)
    {
        var keepers = _hosts.Select((h, i) =>
            $"\n  host {i + 1}: RecurringClosed [{string.Join(", ", h.Observed.RecurringClosed)}], "
            + $"RecurringReopened {h.Observed.RecurringReopened}, RecurringQueued {h.Observed.RecurringQueued}");
        var record = await ReadAsync("""
            SELECT CONCAT(h.Field, ' = ', h.Value) FROM [HangFire].[Hash] h WHERE h.[Key] = 'recurring-job:' + @name
                AND h.Field IN ('NextExecution', 'LastExecution', 'LastJobId', 'Error', 'RetryAttempt')
            UNION ALL
            SELECT CONCAT('score = ', CONVERT(varchar(40), s.Score, 3)) FROM [HangFire].[Set] s
                WHERE s.[Key] = 'recurring-jobs' AND s.Value = @name
            ORDER BY 1
            """);
        var servers = await ReadAsync(
            "SELECT CONCAT(Id, ', last heartbeat ', CONVERT(varchar(23), LastHeartbeat, 126)) FROM [HangFire].[Server]");
        var queue = await ReadAsync("""
            SELECT CONCAT('job ', JobId, ISNULL(' fetched ' + CONVERT(varchar(23), FetchedAt, 126), ' not fetched'))
            FROM [HangFire].[JobQueue] ORDER BY Id
            """);
        var jobs = await ReadAsync("""
            SELECT CONCAT('job ', j.Id, ': ', (SELECT STRING_AGG(CONCAT(CONVERT(varchar(12), s.CreatedAt, 114), ' ', s.Name,
                    ' ' + LEFT(s.Reason, 60), ' ' + LEFT(JSON_VALUE(s.Data, '$.ExceptionMessage'), 200)), ' > ')
                WITHIN GROUP (ORDER BY s.Id) FROM [HangFire].[State] s WHERE s.JobId = j.Id))
            FROM [HangFire].[Job] j WHERE j.InvocationData LIKE '%CountedJob%' ORDER BY j.Id
            """);
        return $"\n  now {DateTime.UtcNow:O}, {_runs.Count} run(s) ended, {target} expected{string.Concat(keepers)}"
            + $"\n  record of {Name}:{record}\n  servers:{servers}\n  queue:{queue}\n  jobs:{jobs}";
    }

    /// <summary>One line per row. Reads past locks: a deadlock here would hide the failure it explains.</summary>
    private async Task<string> ReadAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; " + sql;
        command.Parameters.AddWithValue("@name", Name);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = "";
        while (await reader.ReadAsync()) rows += $"\n    {reader.GetString(0)}";
        return rows.Length == 0 ? " none" : rows;
    }

    /// <summary>The scheduler of this host cannot create the job.</summary>
    private sealed class FailCreation : IClientFilter
    {
        public volatile bool On;

        public void OnCreating(CreatingContext context)
        {
            if (On && context.Job.Type == typeof(CountedJob))
                throw new InvalidOperationException("the database went away");
        }

        public void OnCreated(CreatedContext context)
        {
        }
    }

    public sealed class Runs
    {
        private readonly ConcurrentQueue<string> _names = new();
        private int _running;
        private int _mostAtOnce;

        public TimeSpan Length { get; set; } = TimeSpan.Zero;

        public int Count => _names.Count;

        public int MostAtOnce => _mostAtOnce;

        public int Of(string name) => _names.Count(n => n == name);

        public void Run(string name)
        {
            var now = Interlocked.Increment(ref _running);
            int seen;
            while ((seen = _mostAtOnce) < now) Interlocked.CompareExchange(ref _mostAtOnce, now, seen);
            Thread.Sleep(Length);
            Interlocked.Decrement(ref _running);
            _names.Enqueue(name);
        }
    }

    public sealed class SlowlyQueuedJob
    {
        [WaitAtTheGate]
        public void Run()
        {
        }
    }

    /// <summary>Stops whoever creates <see cref="SlowlyQueuedJob"/> through one storage object, until it is opened.</summary>
    private sealed class QueueGate : IDisposable
    {
        private static readonly ConcurrentDictionary<JobStorage, QueueGate> Gates = new();
        private readonly JobStorage _storage;
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _open = new();

        public QueueGate(JobStorage storage)
        {
            _storage = storage;
            Gates[storage] = this;
        }

        public Task Reached => _reached.Task;

        public void Open() => _open.Set();

        public static void Pass(JobStorage storage)
        {
            if (!Gates.TryGetValue(storage, out var gate)) return;
            gate._reached.TrySetResult();
            gate._open.Wait(TimeSpan.FromSeconds(60));
        }

        public void Dispose()
        {
            Gates.TryRemove(_storage, out _);
            _open.Set();
        }
    }

    private sealed class WaitAtTheGateAttribute : JobFilterAttribute, IClientFilter
    {
        public void OnCreating(CreatingContext context) => QueueGate.Pass(context.Storage);

        public void OnCreated(CreatedContext context)
        {
        }
    }

    public sealed class CountedJob(Runs runs)
    {
        public void Run(string name) => runs.Run(name);
    }
}

/// <summary>Hangfire's records of recurring jobs, as the tests need them.</summary>
internal static class RecurringJobRecords
{
    public static async Task<(DateTime? NextExecution, string? Error)> RecurringJobAsync(this JobChainHost host, string name)
    {
        await Task.Yield();
        using var connection = host.Storage.GetConnection();
        var hash = connection.GetAllEntriesFromHash($"recurring-job:{name}") ?? [];
        return (
            hash.GetValueOrDefault("NextExecution") is { Length: > 0 } next ? JobHelper.DeserializeDateTime(next) : null,
            hash.GetValueOrDefault("Error") is { Length: > 0 } error ? error : null);
    }

    /// <summary>The job was due <paramref name="by"/> ago and last ran a day before.</summary>
    public static Task MakeLateAsync(this JobChainHost host, string name, TimeSpan by) =>
        host.WriteAsync(name, JobHelper.ToTimestamp(DateTime.UtcNow - by), new Dictionary<string, string>
        {
            ["NextExecution"] = JobHelper.SerializeDateTime(DateTime.UtcNow - by),
            ["LastExecution"] = JobHelper.SerializeDateTime(DateTime.UtcNow - by - TimeSpan.FromDays(1)),
        });

    /// <summary>What Hangfire's <c>RecurringJobEntity.Disable</c> leaves; without an error, a job closed by hand.</summary>
    public static Task CloseRecurringJobAsync(this JobChainHost host, string name, string? error) =>
        host.WriteAsync(name, -1, new Dictionary<string, string>
        {
            ["NextExecution"] = string.Empty,
            ["Error"] = error ?? string.Empty,
            ["RetryAttempt"] = (error is null ? 0 : 5).ToString(CultureInfo.InvariantCulture),
        });

    public static Task SetRecurringJobFieldAsync(this JobChainHost host, string name, string field, string value) =>
        host.WriteAsync(name, score: null, new Dictionary<string, string> { [field] = value });

    private static async Task WriteAsync(
        this JobChainHost host, string name, double? score, Dictionary<string, string> fields)
    {
        await Task.Yield();
        using var connection = host.Storage.GetConnection();
        using var transaction = connection.CreateWriteTransaction();
        transaction.SetRangeInHash($"recurring-job:{name}", fields);
        if (score is { } at) transaction.AddToSet("recurring-jobs", name, at);
        transaction.Commit();
    }
}
