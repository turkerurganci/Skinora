using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Hangfire.Server;
using Hangfire.States;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.BackgroundJobs;
using Skinora.API.BackgroundJobs.Chains;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;

namespace Skinora.API.Tests.Unit.BackgroundJobs;

/// <summary>
/// T223 (⚠ PARA) — the keeper survives its own errors, gives a silent chain one
/// link at a time, and the filter records where a run ended.
/// </summary>
[Trait("Category", "Unit")]
public sealed class JobChainKeeperTests : IDisposable
{
    private static readonly string[] AllSteps =
        ["delayed", "recurring", .. JobChain.All.Select(c => c.Name), "outbox"];

    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly InMemoryStorage _storage = new();
    private readonly SqliteConnection _database = new("DataSource=:memory:");
    private readonly ServiceProvider _services;

    public JobChainKeeperTests()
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

    public static TheoryData<string> Steps => new(AllSteps);

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AStepThatThrows_DoesNotStopTheOthers_NorTheNextPass(string broken)
    {
        var observer = new StepObserver { Broken = broken };
        var keeper = NewKeeper(observer);

        await keeper.RunOnceAsync(default);
        Assert.Equal(AllSteps, observer.Reached);

        observer.Reached.Clear();
        await keeper.RunOnceAsync(default);
        Assert.Equal(AllSteps, observer.Reached);
    }

    /// <summary>An exception that left the loop would stop the host, and with it every chain.</summary>
    [Fact]
    public async Task APassThatFailsOutright_IsFollowedByTheNextOne()
    {
        var passes = 0;
        var secondPass = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddTransient<JobChainKeeper>(_ =>
        {
            if (Interlocked.Increment(ref passes) == 2) secondPass.TrySetResult();
            throw new InvalidOperationException("the storage cannot be opened");
        });
        await using var provider = services.BuildServiceProvider();
        using var service = new JobChainKeeperService(
            provider,
            Options.Create(new JobChainKeeperOptions { IntervalSeconds = 0.1 }),
            NullLogger<JobChainKeeperService>.Instance);

        await service.StartAsync(default);
        // Without the catch the loop ends with the first pass, so a failure does not wait for the limit.
        var first = await Task.WhenAny(secondPass.Task, service.ExecuteTask!).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Same(secondPass.Task, first);
        await service.StopAsync(default);
    }

    /// <summary>
    /// The new link may wait for a free worker: the chain stays silent, but it is
    /// not given another link in every pass, only after another two minutes.
    /// </summary>
    [Fact]
    public async Task ASilentChain_IsGivenOneLink_PerStopLimit()
    {
        var observer = new StepObserver();
        var keeper = NewKeeper(observer);

        _clock.Advance(TimeSpan.FromSeconds(120));
        for (var pass = 0; pass < 12; pass++) // 120 s … 230 s
        {
            await keeper.RunOnceAsync(default);
            _clock.Advance(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(JobChain.All.Select(c => c.Name), observer.Revived);

        await keeper.RunOnceAsync(default); // 240 s
        Assert.Equal(2 * JobChain.All.Count, observer.Revived.Count);
    }

    /// <summary>
    /// The end is a sign of life of its own: a chain whose run took longer than the
    /// stop limit is measured from the end of that run, not from its beginning.
    /// </summary>
    [Fact]
    public void TheEndOfARun_IsRecorded()
    {
        var filter = new JobChainFilter();
        using var connection = _storage.GetConnection();
        var job = Job.FromExpression<IOutboxDispatcher>(j => j.ProcessAndRescheduleAsync());
        var id = new BackgroundJobClient(_storage).Create(job, new EnqueuedState());
        var context = new PerformContext(
            _storage, connection, new BackgroundJob(id, job, DateTime.UtcNow), new JobCancellationToken(false));

        filter.OnPerforming(new PerformingContext(context));
        Assert.Null(JobChainState.Read(connection, JobChain.Outbox).FinishedAt);

        filter.OnPerformed(new PerformedContext(context, null, false, null));

        var state = JobChainState.Read(connection, JobChain.Outbox);
        Assert.NotNull(state.FinishedAt);
        Assert.True(state.FinishedAt >= state.StartedAt);
    }

    private JobChainKeeper NewKeeper(IJobChainObserver observer)
    {
        var options = Options.Create(new JobChainKeeperOptions());
        return new JobChainKeeper(
            _storage,
            new DelayedJobRescuer(_storage, options, _clock, NullLogger<DelayedJobRescuer>.Instance),
            new RecurringJobRescuer(_storage, options, _clock, NullLogger<RecurringJobRescuer>.Instance),
            _services.GetRequiredService<IServiceScopeFactory>(),
            observer,
            options,
            _clock,
            NullLogger<JobChainKeeper>.Instance);
    }

    /// <summary>Records which steps were reached; the broken one throws there.</summary>
    private sealed class StepObserver : IJobChainObserver
    {
        public string? Broken { get; init; }

        public List<string> Reached { get; } = [];

        public List<string> Revived { get; } = [];

        public void ChainLastRun(string chain, DateTime at) => Reach(chain);

        public void ChainRevived(string chain) => Revived.Add(chain);

        public void DelayedJobs(DelayedJobRescueResult result) => Reach("delayed");

        public void RecurringScheduler(bool stalled) => Reach("recurring");

        public void RecurringJobs(RecurringJobRescueResult result)
        {
        }

        public void OutboxOldestPending(DateTime? writtenAt) => Reach("outbox");

        private void Reach(string step)
        {
            Reached.Add(step);
            if (step == Broken) throw new InvalidOperationException($"{step} failed");
        }
    }
}
