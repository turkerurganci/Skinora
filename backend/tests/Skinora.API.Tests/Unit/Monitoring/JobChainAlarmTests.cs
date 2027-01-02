using System.Globalization;
using System.Text.RegularExpressions;
using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Hangfire.States;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.BackgroundJobs;
using Skinora.API.BackgroundJobs.Chains;
using Skinora.API.Monitoring;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>
/// T223 (⚠ PARA) — the three job alarms fire. The real keeper runs against a
/// Hangfire storage without a processing server (nothing it queues ever runs, the
/// failure the alarms are for) and publishes the real Prometheus series; the rule
/// is computed by hand over them with the threshold read from rules.yml.
/// </summary>
/// <remarks>
/// The series are process-wide. Nothing else in this assembly writes them: the
/// test hosts' keeper never reaches its first pass (<c>TestAssemblyModuleInitializer</c>).
/// </remarks>
[Trait("Category", "Unit")]
public sealed class JobChainAlarmTests : IDisposable
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly InMemoryStorage _storage = new();
    private readonly SqliteConnection _database = new("DataSource=:memory:");
    private readonly ServiceProvider _services;

    public JobChainAlarmTests()
    {
        _database.Open();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_database));
        services.AddSingleton<IBackgroundJobClient>(new BackgroundJobClient(_storage));
        services.AddSingleton<IRecurringJobManager>(new RecurringJobManager(_storage));
        services.AddScoped<IBackgroundJobScheduler, HangfireBackgroundJobScheduler>();
        _services = services.BuildServiceProvider();
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    public void Dispose()
    {
        _services.Dispose();
        _database.Dispose();
        _storage.Dispose();
    }

    public static TheoryData<string> Chains => new(JobChain.All.Select(c => c.Name));

    [Theory]
    [MemberData(nameof(Chains))]
    public async Task ChainStopped_FiresWhenAChainStaysSilent_AndClearsWhenItRuns(string name)
    {
        var chain = JobChain.All.Single(c => c.Name == name);
        var keeper = NewKeeper();
        Ran(chain);
        await keeper.RunOnceAsync(default);
        Assert.False(ChainAlarm(name));

        // The keeper restarts it after 2 min; no server runs what it queued.
        for (var i = 0; i < 30; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(10));
            await keeper.RunOnceAsync(default);
        }
        Assert.False(ChainAlarm(name)); // exactly 5 min
        _clock.Advance(TimeSpan.FromSeconds(10));
        await keeper.RunOnceAsync(default);
        Assert.True(ChainAlarm(name));

        Ran(chain);
        await keeper.RunOnceAsync(default);
        Assert.False(ChainAlarm(name));
    }

    /// <summary>A time is published, not an age: nobody has to write the series for the alarm.</summary>
    [Fact]
    public async Task ChainStopped_FiresWhenTheKeeperItselfStops()
    {
        Ran(JobChain.Outbox);
        await NewKeeper().RunOnceAsync(default);

        _clock.Advance(TimeSpan.FromSeconds(301));

        Assert.True(ChainAlarm(JobChain.Outbox.Name));
    }

    /// <summary>A chain that never ran is measured from the start of the process.</summary>
    [Fact]
    public async Task ChainStopped_FiresForAChainThatNeverRan()
    {
        var keeper = NewKeeper();
        _clock.Advance(TimeSpan.FromSeconds(301));
        await keeper.RunOnceAsync(default);
        Assert.True(ChainAlarm(JobChain.Heartbeat.Name));
    }

    [Fact]
    public async Task OutboxNotDraining_FiresOnTheOldestPendingRow_NotOnFailedOrProcessedOnes()
    {
        var keeper = NewKeeper();
        await AddRowAsync(OutboxMessageStatus.FAILED, age: TimeSpan.FromHours(1));
        await AddRowAsync(OutboxMessageStatus.PROCESSED, age: TimeSpan.FromHours(1));
        await keeper.RunOnceAsync(default);
        Assert.Equal(0, PrometheusJobChainObserver.OldestPending.Value);
        Assert.False(OutboxAlarm());

        var oldest = await AddRowAsync(OutboxMessageStatus.PENDING, age: TimeSpan.FromMinutes(5));
        await AddRowAsync(OutboxMessageStatus.PENDING, age: TimeSpan.Zero);
        await keeper.RunOnceAsync(default);
        Assert.False(OutboxAlarm()); // exactly 5 min
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(OutboxAlarm());

        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<OutboxMessage>()
            .Where(m => m.Id == oldest).ExecuteDeleteAsync();
        await keeper.RunOnceAsync(default);
        Assert.False(OutboxAlarm());
    }

    [Fact]
    public async Task SchedulerStalled_FiresWhileDelayedJobsAreLeftUnqueued()
    {
        var keeper = NewKeeper();
        await keeper.RunOnceAsync(default);
        Assert.False(SchedulerAlarm("delayed"));

        // Written with the storage's own clock, read with the keeper's.
        new BackgroundJobClient(_storage).Create(
            Job.FromExpression(() => Console.WriteLine()), new ScheduledState(TimeSpan.FromSeconds(5)));
        _clock.Advance(TimeSpan.FromSeconds(60));
        await keeper.RunOnceAsync(default);
        Assert.True(SchedulerAlarm("delayed"));

        await keeper.RunOnceAsync(default); // it was queued, nothing is late any more
        Assert.False(SchedulerAlarm("delayed"));
    }

    [Fact]
    public async Task SchedulerStalled_FiresWhileARecurringJobIsLeftUnqueued()
    {
        var keeper = NewKeeper();
        new RecurringJobManager(_storage).AddOrUpdate("minute", () => Console.WriteLine(), "* * * * *");
        await keeper.RunOnceAsync(default);
        Assert.False(SchedulerAlarm("recurring"));

        _clock.Advance(TimeSpan.FromMinutes(4)); // no server hands it out
        await keeper.RunOnceAsync(default);
        Assert.True(SchedulerAlarm("recurring"));

        // T226 — the keeper queued it, so the next passes find nothing late; the
        // series still holds for a minute, or Prometheus could scrape past it.
        _clock.Advance(TimeSpan.FromSeconds(10));
        await keeper.RunOnceAsync(default);
        Assert.True(SchedulerAlarm("recurring"));

        new RecurringJobManager(_storage).RemoveIfExists("minute");
        _clock.Advance(JobChainKeeper.RecurringStallHeld);
        await keeper.RunOnceAsync(default);
        Assert.False(SchedulerAlarm("recurring"));
    }

    /// <summary>
    /// T226 — the keeper hands the jobs out itself, so a job that runs every minute
    /// is late for a moment only. The rule's two-minute window still bridges the gaps.
    /// </summary>
    [Fact]
    public async Task SchedulerStalled_StaysUp_WhileTheKeeperDoesTheSchedulersWork()
    {
        var keeper = NewKeeper();
        new RecurringJobManager(_storage).AddOrUpdate("minute", () => Console.WriteLine(), "* * * * *");
        _clock.Advance(TimeSpan.FromSeconds(100));

        var lastUp = Now;
        for (var pass = 0; pass < 60; pass++)
        {
            await keeper.RunOnceAsync(default);
            if (SchedulerAlarm("recurring")) lastUp = Now;
            Assert.True(Now - lastUp < 120, $"pass {pass}: the series was 0 for {Now - lastUp} s");
            _clock.Advance(TimeSpan.FromSeconds(10));
        }
    }

    /// <summary>T226 — a job Hangfire switched off raises its own alarm, and it ends after the job is open again.</summary>
    [Fact]
    public async Task RecurringJobClosed_FiresForAJobHangfireSwitchedOff()
    {
        var name = $"closed-{Guid.NewGuid():N}";
        var keeper = NewKeeper();
        // Its turn is half a day away whenever the test runs: with a fixed hour a run just
        // before it met a late turn as well.
        var turn = _clock.GetUtcNow().AddHours(12);
        new RecurringJobManager(_storage).AddOrUpdate(name, () => Console.WriteLine(), $"{turn.Minute} {turn.Hour} * * *");
        _clock.Advance(TimeSpan.FromMinutes(1));
        await keeper.RunOnceAsync(default);
        Assert.False(ClosedAlarm(name));

        SwitchOff(name, error: "System.Exception: the database went away");
        await keeper.RunOnceAsync(default);
        Assert.True(ClosedAlarm(name));

        _clock.Advance(TimeSpan.FromMinutes(14));
        await keeper.RunOnceAsync(default);
        Assert.True(ClosedAlarm(name));
        _clock.Advance(TimeSpan.FromMinutes(1));
        await keeper.RunOnceAsync(default);
        Assert.False(ClosedAlarm(name));
    }

    [Theory]
    [InlineData("job-chain-stopped", "1m",
        "max by (chain) (time() - skinora_backend_job_chain_last_run_timestamp_seconds) or vector(0) and on() (")]
    [InlineData("outbox-not-draining", "1m",
        "max(time() - (skinora_backend_outbox_oldest_pending_timestamp_seconds > 0)) or vector(0) and on() (")]
    [InlineData("job-scheduler-stalled", "5m",
        "max by (scheduler) (max_over_time(skinora_backend_job_scheduler_stalled[2m])) > 0 or (")]
    [InlineData("recurring-job-closed", "0s",
        "(time() - max by (recurring_job) (skinora_backend_recurring_job_closed_last_seconds)) or vector(1e12) and on() (")]
    [InlineData("restart-recovery-pending", "5m",
        "max(last_over_time(skinora_backend_restart_recovery_pending[10m])) or vector(0) and on() (")]
    public void Rule_ReadsThePublishedSeries_AsACriticalMoneyAlarm(string uid, string pending, string expression)
    {
        string[] published =
        [
            PrometheusJobChainObserver.LastRun.Name,
            PrometheusJobChainObserver.OldestPending.Name,
            PrometheusJobChainObserver.SchedulerStalled.Name,
            PrometheusJobChainObserver.RecurringClosed.Name,
            Skinora.API.BackgroundJobs.Timeouts.TimeoutSchedulerStartupHook.Pending.Name,
        ];
        Assert.Contains(published, name => expression.Contains(name, StringComparison.Ordinal));
        var block = RuleBlock(uid);
        // T229 — when the healthy value counts: NotificationAlertingProvisioningTests.
        Assert.Contains($"expr: {expression}", block);
        Assert.Contains($"\n        for: {pending}\n", block);
        Assert.Matches(@"severity: critical\s+category: money", block);
    }

    private JobChainKeeper NewKeeper()
    {
        var options = Options.Create(new JobChainKeeperOptions());
        return new JobChainKeeper(
            _storage,
            new DelayedJobRescuer(_storage, options, _clock, NullLogger<DelayedJobRescuer>.Instance),
            new RecurringJobRescuer(_storage, options, _clock, NullLogger<RecurringJobRescuer>.Instance),
            _services.GetRequiredService<IServiceScopeFactory>(),
            new PrometheusJobChainObserver(_clock),
            options,
            _clock,
            NullLogger<JobChainKeeper>.Instance);
    }

    private void Ran(JobChain chain)
    {
        using var connection = _storage.GetConnection();
        JobChainState.WriteStarted(connection, chain, "1", 1, _clock.GetUtcNow().UtcDateTime);
    }

    private async Task<Guid> AddRowAsync(OutboxMessageStatus status, TimeSpan age)
    {
        await using var scope = _services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventType = "Test",
            Payload = "{}",
            Status = status,
            CreatedAt = _clock.GetUtcNow().UtcDateTime - age,
            ProcessedAt = status == OutboxMessageStatus.PROCESSED ? _clock.GetUtcNow().UtcDateTime : null,
            ErrorMessage = status == OutboxMessageStatus.FAILED ? "x" : null,
        };
        context.Add(row);
        await context.SaveChangesAsync();
        return row.Id;
    }

    private double Now => _clock.GetUtcNow().ToUnixTimeSeconds();

    private bool ChainAlarm(string chain) =>
        Now - PrometheusJobChainObserver.LastRun.WithLabels(chain).Value > Threshold("job-chain-stopped");

    private bool OutboxAlarm() =>
        PrometheusJobChainObserver.OldestPending.Value is > 0 and var written
        && Now - written > Threshold("outbox-not-draining");

    private static bool SchedulerAlarm(string scheduler) =>
        PrometheusJobChainObserver.SchedulerStalled.WithLabels(scheduler).Value > Threshold("job-scheduler-stalled");

    private bool ClosedAlarm(string job) =>
        PrometheusJobChainObserver.RecurringClosed.GetAllLabelValues().Any(l => l[0] == job)
        && Now - PrometheusJobChainObserver.RecurringClosed.WithLabels(job).Value < Threshold("recurring-job-closed");

    /// <summary>What Hangfire's RecurringJobEntity.Disable leaves behind.</summary>
    private void SwitchOff(string job, string error)
    {
        using var connection = _storage.GetConnection();
        using var transaction = connection.CreateWriteTransaction();
        transaction.SetRangeInHash($"recurring-job:{job}", new Dictionary<string, string>
        {
            ["NextExecution"] = string.Empty,
            ["Error"] = error,
            ["RetryAttempt"] = "5",
        });
        transaction.AddToSet("recurring-jobs", job, -1);
        transaction.Commit();
    }

    private static double Threshold(string uid) =>
        double.Parse(
            Regex.Match(RuleBlock(uid), @"type: [gl]t\s+params: \[([0-9.]+)\]").Groups[1].Value,
            CultureInfo.InvariantCulture);

    private static string RuleBlock(string uid)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
        {
            dir = dir.Parent;
        }
        if (dir is null) throw new InvalidOperationException("Repository root (docker-compose.yml) not found.");

        var text = File.ReadAllText(Path.Combine(
            dir.FullName, "infra", "grafana", "provisioning", "alerting", "rules.yml")).ReplaceLineEndings("\n");
        var start = text.IndexOf($"- uid: {uid}\n", StringComparison.Ordinal);
        Assert.True(start >= 0, $"rules.yml has no {uid} rule");
        var next = text.IndexOf("\n      - uid: ", start, StringComparison.Ordinal);
        return next < 0 ? text[start..] : text[start..next];
    }
}
