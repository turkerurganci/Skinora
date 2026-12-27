using System;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Hangfire.Server;
using Hangfire.States;
using Hangfire.Storage;
using Microsoft.Extensions.Configuration;
using Skinora.API.BackgroundJobs;
using Skinora.Transactions.Application.Settlement;

namespace Skinora.API.Tests.Unit.BackgroundJobs;

/// <summary>
/// T172r — a ten-second recurring job on the real Hangfire server: the schedule
/// is accepted, the server looks often enough, and a tick that finds a run in
/// progress ends without holding a worker.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ShortPeriodJobTests
{
    [Fact]
    public void TheServerLooksForDueJobs_AtLeastTwicePerSettlementTick()
    {
        var shipped = new ConfigurationBuilder()
            .AddJsonFile(System.IO.Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false)
            .Build()
            .GetSection(HangfireOptions.SectionName)
            .Get<HangfireOptions>()!;

        foreach (var options in new[] { new HangfireOptions(), shipped })
        {
            var server = new BackgroundJobServerOptions();
            HangfireModule.ConfigureServer(server, options);

            // Hangfire's own default (15 s) would skip every other tick.
            Assert.Equal(TimeSpan.FromSeconds(5), server.SchedulePollingInterval);
            Assert.True(server.SchedulePollingInterval * 2 <= SettlementReadSchedule.Tick);
        }
    }

    [Fact]
    public void TheSettlementCron_IsAccepted_AndFallsDueWithinOneTick()
    {
        using var storage = new InMemoryStorage();
        var before = DateTime.UtcNow;

        new RecurringJobManager(storage).AddOrUpdate<BlockingJob>(
            "settlement-cron", job => job.Run(), SettlementVerificationJob.Cron);

        using var connection = storage.GetConnection();
        var job = Assert.Single(connection.GetRecurringJobs());
        Assert.NotNull(job.NextExecution);
        Assert.InRange(job.NextExecution.Value, before.AddSeconds(-1), before.AddSeconds(11));
        Assert.Equal(0, job.NextExecution.Value.Second % 10);
    }

    [Fact]
    public async Task ATickThatFindsARunInProgress_EndsAtOnce_AndTheNextOneRuns()
    {
        using var storage = new InMemoryStorage();
        var client = new BackgroundJobClient(storage);
        using var server = new BackgroundJobServer(
            ServerOptions(workers: 3),
            storage);

        BlockingJob.Reset();
        var first = client.Enqueue<BlockingJob>(job => job.Run());
        Assert.True(BlockingJob.Entered.Wait(TimeSpan.FromSeconds(30)));

        // While the first run is inside the body, two more ticks come and go.
        var second = client.Enqueue<BlockingJob>(job => job.Run());
        var third = client.Enqueue<BlockingJob>(job => job.Run());
        Assert.Equal(DeletedState.StateName, await FinalStateAsync(storage, second));
        Assert.Equal(DeletedState.StateName, await FinalStateAsync(storage, third));
        Assert.Equal(1, BlockingJob.Runs);
        Assert.Equal(1, storage.GetMonitoringApi().ProcessingCount());

        BlockingJob.Release.Set();
        Assert.Equal(SucceededState.StateName, await FinalStateAsync(storage, first));

        // The lock went with the run.
        var fourth = client.Enqueue<BlockingJob>(job => job.Run());
        Assert.Equal(SucceededState.StateName, await FinalStateAsync(storage, fourth));
        Assert.Equal(2, BlockingJob.Runs);
        Assert.Equal(0, storage.GetMonitoringApi().FailedCount());
    }

    [Fact]
    public async Task ARunThatThrows_ReleasesTheLock_AndIsNotRetried()
    {
        using var storage = new InMemoryStorage();
        var client = new BackgroundJobClient(storage);
        using var server = new BackgroundJobServer(
            ServerOptions(workers: 1),
            storage);

        ThrowingJob.Runs = 0;
        var first = client.Enqueue<ThrowingJob>(job => job.Run());
        Assert.Equal(DeletedState.StateName, await FinalStateAsync(storage, first));
        var second = client.Enqueue<ThrowingJob>(job => job.Run());
        Assert.Equal(DeletedState.StateName, await FinalStateAsync(storage, second));

        Assert.Equal(2, ThrowingJob.Runs);
        Assert.Equal(0, storage.GetMonitoringApi().ScheduledCount());
    }

    /// <summary>
    /// The in-memory storage drops a lock when the worker closes its connection,
    /// so the server tests above cannot tell whether the filter released it. On
    /// SQL Server a lock left behind stays with the pooled connection and would
    /// stop settlement; here the connection stays open while the lock is taken again.
    /// </summary>
    [Fact]
    public void TheFilterReleasesTheLockItself_WhileItsConnectionIsStillOpen()
    {
        using var storage = new InMemoryStorage();
        using var running = storage.GetConnection();
        using var other = storage.GetConnection();
        var filter = new SkipWhenRunningAttribute("test:release");

        var run = NewContext(storage, running);
        var performing = new PerformingContext(run);
        filter.OnPerforming(performing);
        Assert.False(performing.Canceled);

        var overlapping = new PerformingContext(NewContext(storage, other));
        filter.OnPerforming(overlapping);
        Assert.True(overlapping.Canceled);

        filter.OnPerformed(new PerformedContext(run, null, false, null));

        var next = new PerformingContext(NewContext(storage, other));
        filter.OnPerforming(next);
        Assert.False(next.Canceled);
    }

    private static PerformContext NewContext(JobStorage storage, IStorageConnection connection) =>
        new(storage, connection,
            new BackgroundJob(Guid.NewGuid().ToString(), Job.FromExpression<BlockingJob>(job => job.Run()), DateTime.UtcNow),
            new JobCancellationToken(false));

    // Its own activator: AddHangfire in the web-host tests of this assembly
    // replaces the process-wide JobActivator.Current with one bound to a host
    // that may be disposed by the time a job here is created.
    private static BackgroundJobServerOptions ServerOptions(int workers) => new()
    {
        WorkerCount = workers,
        SchedulePollingInterval = TimeSpan.FromSeconds(1),
        Activator = new JobActivator(),
    };

    private static async Task<string?> FinalStateAsync(JobStorage storage, string jobId)
    {
        using var connection = storage.GetConnection();
        for (var i = 0; i < 300; i++)
        {
            var state = connection.GetStateData(jobId)?.Name;
            if (state == DeletedState.StateName || state == SucceededState.StateName || state == FailedState.StateName)
                return state;
            await Task.Delay(100);
        }
        return "no final state in 30 s";
    }

    public sealed class BlockingJob
    {
        private static int _runs;

        public static ManualResetEventSlim Entered { get; } = new(false);
        public static ManualResetEventSlim Release { get; } = new(false);
        public static int Runs => _runs;

        public static void Reset()
        {
            _runs = 0;
            Entered.Reset();
            Release.Reset();
        }

        [SkipWhenRunning("test:blocking")]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
        public void Run()
        {
            Interlocked.Increment(ref _runs);
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(60));
        }
    }

    public sealed class ThrowingJob
    {
        public static int Runs;

        [SkipWhenRunning("test:throwing")]
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
        public void Run()
        {
            Interlocked.Increment(ref Runs);
            throw new InvalidOperationException("the round failed");
        }
    }
}
