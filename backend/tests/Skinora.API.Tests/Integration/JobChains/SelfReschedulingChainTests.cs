using System.Collections.Concurrent;
using Hangfire;
using Hangfire.AspNetCore;
using Hangfire.Common;
using Hangfire.Logging;
using Hangfire.Server;
using Hangfire.States;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Skinora.API.BackgroundJobs.Chains;
using Skinora.API.Tests.Integration.NetworkDimension;
using Skinora.Platform.Application.Heartbeat;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Timeouts;

namespace Skinora.API.Tests.Integration.JobChains;

/// <summary>
/// T223 (⚠ PARA) — the outbox dispatcher, the deadline scanner and the heartbeat
/// keep themselves alive by scheduling their own next run. On Hangfire's real SQL
/// Server storage: what happens when that next run is lost, and how many chains
/// a database holds after restarts.
/// </summary>
public sealed class SelfReschedulingChainTests : IntegrationTestBase
{
    static SelfReschedulingChainTests() => NetworkDimensionTestSupport.RegisterAllModules();

    public static TheoryData<Type> Chains() =>
        [typeof(IOutboxDispatcher), typeof(IDeadlineScannerJob), typeof(IHeartbeatJob)];

    /// <summary>
    /// Hangfire keeps its log provider in a static. Another test's host leaves its own
    /// there, already disposed: this class then failed or passed by the order it ran in
    /// (CI run 52755700775).
    /// </summary>
    [Fact]
    public async Task AHost_Starts_AfterAnotherHostLeftItsDisposedLoggers()
    {
        var loggers = new LoggerFactory();
        LogProvider.SetCurrentLogProvider(new AspNetCoreLogProvider(loggers));
        loggers.Dispose();

        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync();

        await host.WaitForRunsAsync(typeof(IHeartbeatJob), more: 1);
    }

    // ---------------- a lost link ----------------

    [Theory]
    [MemberData(nameof(Chains))]
    public async Task AChainWhoseNextLinkFailed_RunsAgain_WithoutARestart(Type job)
    {
        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync();
        await host.WaitForRunsAsync(job, more: 2);

        await host.FailPendingLinksAsync(job);

        await host.WaitForRunsAsync(job, more: 2);
        await host.WaitForOneChainAsync(job);
    }

    /// <summary>
    /// The E2E failure of 2026-12-29: nothing is Failed, the next link waits as
    /// Scheduled, and Hangfire's delayed-job poll gives up on its lock every
    /// minute without a log line above Debug.
    /// </summary>
    [Theory]
    [MemberData(nameof(Chains))]
    public async Task AChainRuns_WhileADeadSessionHoldsTheDelayedJobSchedulersLock(Type job)
    {
        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync();
        await host.WaitForRunsAsync(job, more: 2);

        await using var deadSession = await host.HoldDelayedSchedulerLockAsync();
        // A link the poll had already handed over may still run.
        await Task.Delay(TimeSpan.FromSeconds(2));

        await host.WaitForRunsAsync(job, more: 3);
    }

    /// <summary>The dead session may hold the waiting link's own lock too; then only a new link helps.</summary>
    [Fact]
    public async Task AChainRuns_WhenTheWaitingLinkItselfIsLocked()
    {
        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync();
        await host.WaitForRunsAsync(typeof(IOutboxDispatcher), more: 2);

        await using var poll = await host.HoldDelayedSchedulerLockAsync();
        await Task.Delay(TimeSpan.FromSeconds(1));
        var link = Assert.Single(await host.JobIdsAsync(typeof(IOutboxDispatcher), ScheduledState.StateName));
        await using var linkLock = await host.HoldLockAsync($"HangFire:job:{link}:state-lock");

        await host.WaitForRunsAsync(typeof(IOutboxDispatcher), more: 2, TimeSpan.FromSeconds(90));
        Assert.Contains(JobChain.Outbox.Name, host.Observed.Revived);
    }

    /// <summary>No trace of the next link at all: <c>Schedule</c> threw, or the job is gone.</summary>
    [Theory]
    [MemberData(nameof(Chains))]
    public async Task AChainWithNoNextLink_IsGivenOne(Type job)
    {
        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync();
        await host.WaitForRunsAsync(job, more: 2);

        await host.DeletePendingLinksAsync(job);

        await host.WaitForRunsAsync(job, more: 2);
        Assert.Contains(JobChain.Of(job)!.Name, host.Observed.Revived);
        await host.WaitForOneChainAsync(job);
    }

    /// <summary>The start itself may fail to queue the first link.</summary>
    [Fact]
    public async Task ChainsNobodyStarted_AreStarted()
    {
        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync(withHooks: false);

        foreach (var chain in JobChain.All) await host.WaitForRunsAsync(chain.JobType, more: 2);
    }

    /// <summary>The filter's own lock must not become the next thing a dead session can stop a chain with.</summary>
    [Fact]
    public async Task AChainRuns_WhileADeadSessionHoldsItsClaimLock()
    {
        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync();
        await host.WaitForRunsAsync(typeof(IHeartbeatJob), more: 1);

        await using var deadSession = await host.HoldLockAsync("HangFire:" + JobChainFilter.ClaimLock(JobChain.Heartbeat));

        await host.WaitForRunsAsync(typeof(IHeartbeatJob), more: 3);
    }

    // ---------------- one chain ----------------

    [Theory]
    [MemberData(nameof(Chains))]
    public async Task RestartsDoNotMultiplyTheChain(Type job)
    {
        for (var restart = 0; restart < 3; restart++)
        {
            await using var host = new JobChainHost(ConnectionString);
            await host.StartAsync();
            await host.WaitForRunsAsync(job, more: 2);
        }

        await using var last = new JobChainHost(ConnectionString);
        await last.StartAsync();
        await last.WaitForRunsAsync(job, more: 4);

        await last.WaitForOneChainAsync(job);
    }

    [Fact]
    public async Task InstancesStartedTogether_ShareOneChain()
    {
        await using var first = new JobChainHost(ConnectionString);
        await using var second = new JobChainHost(ConnectionString);
        await using var third = new JobChainHost(ConnectionString);
        await first.StartAsync(withServer: false, withKeeper: false, withHooks: false); // installs nothing twice
        await Task.WhenAll(first.StartAsync(), second.StartAsync(), third.StartAsync());

        foreach (var chain in JobChain.All)
        {
            await first.WaitForRunsAsync(chain.JobType, more: 4);
            await first.WaitForOneChainAsync(chain.JobType);
        }
    }

    /// <summary>
    /// A link whose claim fails on a database error is repeated by Hangfire's
    /// automatic retry. By then another link has run its number: it ends there.
    /// </summary>
    [Fact]
    public async Task ALinkWhoseClaimFailedOnce_DoesNotBecomeASecondChain()
    {
        var fault = new FailOnce(typeof(IHeartbeatJob));
        await using var first = new JobChainHost(ConnectionString, extraFilters: new JobFilterCollection { fault });
        await using var second = new JobChainHost(ConnectionString);
        await second.StartAsync(withServer: false); // a second link of the same number
        await first.StartAsync();

        await first.WaitForRunsAsync(typeof(IHeartbeatJob), more: 4);

        Assert.True(fault.Failed);
        await first.WaitForOneChainAsync(typeof(IHeartbeatJob));
    }

    /// <summary>
    /// T231 — the failure message of the tests above names the links that are still
    /// alive first, even when more than 30 newer ones have ended since.
    /// </summary>
    [Fact]
    public async Task TheFailureMessage_StartsWithTheLiveLinks()
    {
        await using var host = new JobChainHost(ConnectionString);
        var fetched = host.Client.Enqueue<IHeartbeatJob>(j => j.TickAsync());
        using var connection = host.Storage.GetConnection();
        using var work = connection.FetchNextJob(["default"], CancellationToken.None);
        Assert.Equal(fetched, work.JobId);
        var queued = host.Client.Enqueue<IHeartbeatJob>(j => j.TickAsync());
        var scheduled = host.Client.Schedule<IHeartbeatJob>(j => j.TickAsync(), TimeSpan.FromDays(1));
        for (var i = 0; i < 31; i++)
            host.Client.Delete(host.Client.Schedule<IHeartbeatJob>(j => j.TickAsync(), TimeSpan.FromDays(1)));

        var lines = (await host.HistoryAsync(typeof(IHeartbeatJob))).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3 + 30, lines.Length);
        Assert.Matches($@"^  LIVE link {fetched}, .*Enqueued, queue: fetched \d\d:", lines[0]);
        Assert.Matches($"^  LIVE link {queued}, .*Enqueued, queue: not fetched: ", lines[1]);
        Assert.Matches($"^  LIVE link {scheduled}, .*Scheduled, queue: no row: ", lines[2]);
        Assert.All(lines[3..], l => Assert.Matches("^  link .*Deleted", l));
    }

    /// <summary>What the first start after this change finds: links without a number, one per earlier start.</summary>
    [Fact]
    public async Task LinksLeftByTheOldCode_EndInOneChain()
    {
        await using var host = new JobChainHost(ConnectionString);
        var oldClient = new BackgroundJobClient(host.Storage, new JobFilterCollection());
        for (var i = 0; i < 3; i++)
            oldClient.Schedule<IOutboxDispatcher>(j => j.ProcessAndRescheduleAsync(), TimeSpan.FromSeconds(1));
        await host.StartAsync();

        await host.WaitForRunsAsync(typeof(IOutboxDispatcher), more: 4);

        await host.WaitForOneChainAsync(typeof(IOutboxDispatcher));
    }

    [Fact]
    public async Task ARunLongerThanTheStopLimit_IsNotJoinedByASecondOne()
    {
        var scans = new SlowScanner.Log();
        await using var host = new JobChainHost(ConnectionString, configure: s =>
        {
            s.AddSingleton(scans);
            s.AddScoped<IDeadlineScannerJob, SlowScanner>();
        });
        await host.StartAsync();

        await JobChainHost.WaitUntilAsync(
            () => Task.FromResult(scans.Finished >= 3), TimeSpan.FromSeconds(90), "the slow scanner did not get through three runs");

        Assert.True(SlowScanner.FirstRun > JobChainHost.StoppedAfter * 1.5);
        Assert.Equal(1, scans.MostAtOnce);
        Assert.DoesNotContain(JobChain.DeadlineScanner.Name, host.Observed.Revived);
        await host.WaitForOneChainAsync(typeof(IDeadlineScannerJob));
    }

    /// <summary>
    /// O1 — a healthy chain is left alone. With the production limits: against the
    /// harness's 2 s, a busy test machine alone makes a link look late.
    /// </summary>
    [Fact]
    public async Task HealthyChains_AreNeitherRescuedNorRevived()
    {
        await using var host = new JobChainHost(
            ConnectionString, keeperOptions: new JobChainKeeperOptions { IntervalSeconds = 0.5 });
        await host.StartAsync();

        // Longer than ten runs need: one failed claim alone pauses the chain up to 44 s.
        await host.WaitForRunsAsync(typeof(IOutboxDispatcher), more: 10, TimeSpan.FromSeconds(180));

        Assert.Empty(host.Observed.Revived);
        Assert.Equal((0, 0), (host.Observed.Overdue, host.Observed.Failed));
    }

    // ---------------- the outbox after it comes back ----------------

    [Fact]
    public async Task ARevivedOutbox_DeliversTheBacklogInOrder_Once()
    {
        ChainOrderEventHandler.Received.Clear();
        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync(withKeeper: false);
        await host.WaitForRunsAsync(typeof(IOutboxDispatcher), more: 2);
        await host.FailPendingLinksAsync(typeof(IOutboxDispatcher));

        // More than two batches wait, written while nothing drains them.
        var written = new List<Guid>();
        for (var i = 0; i < 120; i++)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var id = Guid.NewGuid();
            await scope.ServiceProvider.GetRequiredService<IOutboxService>()
                .PublishAsync(new ChainOrderEvent(id, DateTime.UtcNow));
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync();
            written.Add(id);
        }
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Empty(ChainOrderEventHandler.Received);

        // The old link comes back AND a second instance starts its own.
        await using var second = new JobChainHost(ConnectionString);
        await second.StartAsync();
        await JobChainHost.WaitUntilAsync(
            () => Task.FromResult(ChainOrderEventHandler.Received.Count >= written.Count),
            TimeSpan.FromSeconds(90), "the backlog was not delivered");
        await host.WaitForRunsAsync(typeof(IOutboxDispatcher), more: 3);

        Assert.Equal(written, ChainOrderEventHandler.Received);
    }

    // ---------------- one-shot delayed jobs ----------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APaymentTimeoutAndItsWarning_RunOnce_WhenHangfireDoesNotQueueThem(bool givenUp)
    {
        var timeouts = new Mock<ITimeoutExecutor>();
        var warnings = new Mock<IWarningDispatcher>();
        await using var host = new JobChainHost(ConnectionString, configure: s =>
        {
            s.AddSingleton(timeouts.Object);
            s.AddSingleton(warnings.Object);
        });
        await host.StartAsync();
        await host.WaitForRunsAsync(typeof(IHeartbeatJob), more: 1);
        await using var deadSession = await host.HoldDelayedSchedulerLockAsync();

        var transactionId = Guid.NewGuid();
        await using var scope = host.Services.CreateAsyncScope();
        var scheduler = scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>();
        var delay = givenUp ? TimeSpan.FromHours(1) : TimeSpan.FromSeconds(1);
        var timeout = scheduler.Schedule<ITimeoutExecutor>(x => x.ExecutePaymentTimeoutAsync(transactionId), delay);
        var warning = scheduler.Schedule<IWarningDispatcher>(x => x.DispatchWarningAsync(transactionId), delay);
        if (givenUp)
        {
            Assert.True(host.GiveUpOn(timeout));
            Assert.True(host.GiveUpOn(warning));
        }

        foreach (var type in new[] { typeof(ITimeoutExecutor), typeof(IWarningDispatcher) })
        {
            await JobChainHost.WaitUntilAsync(
                async () => await host.FinishedRunsAsync(type) == 1, TimeSpan.FromSeconds(90), $"{type.Name} did not run");
        }
        await Task.Delay(TimeSpan.FromSeconds(3));
        timeouts.Verify(x => x.ExecutePaymentTimeoutAsync(transactionId), Times.Once);
        warnings.Verify(x => x.DispatchWarningAsync(transactionId), Times.Once);
    }

    /// <summary>A job that ran and failed has used its retries; a not yet due one waits.</summary>
    [Fact]
    public async Task AJobThatFailedInItsBody_AndOneThatIsNotDue_AreLeftAlone()
    {
        var log = new ThrowingJob.Log();
        await using var host = new JobChainHost(ConnectionString, configure: s => s.AddSingleton(log));
        await host.StartAsync();

        host.Client.Enqueue<ThrowingJob>(j => j.Run());
        var later = host.Client.Schedule<ThrowingJob>(j => j.Run(), TimeSpan.FromMinutes(5));
        await JobChainHost.WaitUntilAsync(
            async () => (await host.JobIdsAsync(typeof(ThrowingJob), FailedState.StateName)).Count == 1,
            TimeSpan.FromSeconds(90), "the job did not fail");
        await Task.Delay(TimeSpan.FromSeconds(4));

        Assert.Equal(1, log.Runs);
        Assert.Equal([later], await host.JobIdsAsync(typeof(ThrowingJob), ScheduledState.StateName));
    }

    /// <summary>The first link of a chain meets a database error before its body runs.</summary>
    private sealed class FailOnce(Type jobType) : IServerFilter
    {
        private int _met;

        public bool Failed => _met > 0;

        public void OnPerforming(PerformingContext context)
        {
            if (context.BackgroundJob.Job.Type == jobType && Interlocked.Exchange(ref _met, 1) == 0)
                throw new InvalidOperationException("the claim failed");
        }

        public void OnPerformed(PerformedContext context)
        {
        }
    }

    public sealed class ThrowingJob(ThrowingJob.Log log)
    {
        public sealed class Log
        {
            public int Runs;
        }

        [AutomaticRetry(Attempts = 0)]
        public void Run()
        {
            Interlocked.Increment(ref log.Runs);
            throw new InvalidOperationException("the body failed");
        }
    }

    private sealed class SlowScanner(IBackgroundJobScheduler scheduler, SlowScanner.Log log) : IDeadlineScannerJob
    {
        public static readonly TimeSpan FirstRun = TimeSpan.FromSeconds(12);

        public sealed class Log
        {
            private readonly object _sync = new();
            private int _running;

            public int Started { get; private set; }

            public int Finished { get; private set; }

            public int MostAtOnce { get; private set; }

            public int Begin()
            {
                lock (_sync)
                {
                    MostAtOnce = Math.Max(MostAtOnce, ++_running);
                    return ++Started;
                }
            }

            public void End()
            {
                lock (_sync)
                {
                    _running--;
                    Finished++;
                }
            }
        }

        public async Task ScanAndRescheduleAsync()
        {
            var run = log.Begin();
            if (run == 1) await Task.Delay(FirstRun);
            scheduler.Schedule<IDeadlineScannerJob>(j => j.ScanAndRescheduleAsync(), TimeSpan.FromSeconds(1));
            log.End();
        }
    }
}

public sealed record ChainOrderEvent(Guid EventId, DateTime OccurredAt) : IDomainEvent;

public sealed class ChainOrderEventHandler : INotificationHandler<ChainOrderEvent>
{
    public static ConcurrentQueue<Guid> Received { get; } = new();

    public Task Handle(ChainOrderEvent notification, CancellationToken cancellationToken)
    {
        Received.Enqueue(notification.EventId);
        return Task.CompletedTask;
    }
}
