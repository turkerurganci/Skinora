using Hangfire;
using Hangfire.States;
using Hangfire.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;

namespace Skinora.API.BackgroundJobs.Chains;

/// <summary>
/// T223 — timing of the job chain keeper; config section <c>JobChainKeeper</c>,
/// restart-bound.
/// </summary>
public sealed class JobChainKeeperOptions
{
    public const string SectionName = "JobChainKeeper";

    /// <summary>Time between two passes.</summary>
    public double IntervalSeconds { get; set; } = 10;

    /// <summary>
    /// How late a delayed job may be before the keeper queues it; Hangfire's own
    /// poll runs every 5 s.
    /// </summary>
    public double DelayedJobGraceSeconds { get; set; } = 20;

    /// <summary>
    /// T226 — how late a recurring job may be before the keeper queues it, and how
    /// long after a start Hangfire is given to hand out what came due meanwhile.
    /// </summary>
    public double RecurringJobGraceSeconds { get; set; } = 30;

    /// <summary>
    /// Silence after which a chain is given a new link. The slowest chain runs
    /// every 30 s; a link that was only late is ended by <see cref="JobChainFilter"/>.
    /// </summary>
    public double ChainStoppedAfterSeconds { get; set; } = 120;
}

/// <summary>What the keeper found and did; published for the alarms.</summary>
public interface IJobChainObserver
{
    void ChainLastRun(string chain, DateTime at);

    void ChainRevived(string chain);

    void DelayedJobs(DelayedJobRescueResult result);

    void RecurringScheduler(bool stalled);

    void RecurringJobs(RecurringJobRescueResult result);

    /// <param name="writtenAt">When the oldest waiting outbox row was written; null when none waits.</param>
    void OutboxOldestPending(DateTime? writtenAt);
}

/// <summary>
/// T223 / T226 (⚠ PARA) — one pass of the keeper: queues the delayed and the
/// recurring jobs Hangfire left behind, reopens the recurring ones it switched
/// off, restarts a chain that has stopped, and reports what the alarms read
/// (<see cref="IJobChainObserver"/>). Run by <see cref="JobChainKeeperService"/>.
/// </summary>
public sealed class JobChainKeeper
{
    /// <summary>
    /// How long a run in progress is trusted. A scanner round may spend minutes on
    /// Steam reads, and a second one beside it is not wanted; but a run whose
    /// process died also reads Processing until Hangfire repeats it (5 min).
    /// </summary>
    public static readonly TimeSpan LongestRun = TimeSpan.FromMinutes(15);

    /// <summary>
    /// How long the recurring scheduler is reported stalled after the last late job.
    /// The keeper queues a late job at once, so most passes of a long stall find
    /// none; without this the series would flicker past Prometheus' scrapes.
    /// </summary>
    public static readonly TimeSpan RecurringStallHeld = TimeSpan.FromMinutes(1);

    private readonly JobStorage _storage;
    private readonly DelayedJobRescuer _rescuer;
    private readonly RecurringJobRescuer _recurring;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IJobChainObserver _observer;
    private readonly TimeSpan _stoppedAfter;
    private readonly TimeProvider _clock;
    private readonly ILogger<JobChainKeeper> _logger;

    // What a chain that has never run is measured from, and when each chain was
    // last given a link (a link waiting for a free worker is not given another).
    private readonly DateTime _since;
    private readonly Dictionary<string, DateTime> _revivedAt = [];
    private DateTime? _recurringLateAt;

    public JobChainKeeper(
        JobStorage storage,
        DelayedJobRescuer rescuer,
        RecurringJobRescuer recurring,
        IServiceScopeFactory scopeFactory,
        IJobChainObserver observer,
        IOptions<JobChainKeeperOptions> options,
        TimeProvider clock,
        ILogger<JobChainKeeper> logger)
    {
        _storage = storage;
        _rescuer = rescuer;
        _recurring = recurring;
        _scopeFactory = scopeFactory;
        _observer = observer;
        _stoppedAfter = TimeSpan.FromSeconds(options.Value.ChainStoppedAfterSeconds);
        _clock = clock;
        _logger = logger;
        _since = clock.GetUtcNow().UtcDateTime;
    }

    /// <summary>Every step runs whatever happened to the others.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        Step("delayed jobs", () => _observer.DelayedJobs(_rescuer.Run()));
        Step("recurring jobs", RescueRecurringJobs);
        foreach (var chain in JobChain.All) Step(chain.Name, () => Keep(chain));
        try
        {
            _observer.OutboxOldestPending(await OldestPendingAsync(cancellationToken));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Job chain keeper: the outbox could not be read; the next pass tries again.");
        }
    }

    private void Step(string name, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job chain keeper: step '{Step}' failed; the next pass tries again.", name);
        }
    }

    private void Keep(JobChain chain)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        using var connection = _storage.GetConnection();
        var state = JobChainState.Read(connection, chain);
        var lastRun = state.LastRunAt ?? _since;
        _observer.ChainLastRun(chain.Name, lastRun);

        var lastSign = _revivedAt.TryGetValue(chain.Name, out var revived) && revived > lastRun ? revived : lastRun;
        if (now - lastSign < _stoppedAfter) return;
        if (state.StartedAt is { } started && now - started < LongestRun
            && connection.GetStateData(state.JobId!)?.Name == ProcessingState.StateName) return;

        using var scope = _scopeFactory.CreateScope();
        var jobId = chain.Enqueue(scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>());
        _revivedAt[chain.Name] = now;
        _observer.ChainRevived(chain.Name);
        _logger.LogError(
            "Job chain {Chain} had not run since {LastRun:O}; a new link was queued (Hangfire job {JobId}).",
            chain.Name, lastRun, jobId);
    }

    private void RescueRecurringJobs()
    {
        var result = _recurring.Run();
        var now = _clock.GetUtcNow().UtcDateTime;
        if (result.Late > 0) _recurringLateAt = now;
        _observer.RecurringScheduler(stalled: now - _recurringLateAt < RecurringStallHeld);
        _observer.RecurringJobs(result);
    }

    private async Task<DateTime?> OldestPendingAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .Set<OutboxMessage>()
            .Where(m => m.Status == OutboxMessageStatus.PENDING)
            .MinAsync(m => (DateTime?)m.CreatedAt, cancellationToken);
    }
}

/// <summary>
/// T223 — runs <see cref="JobChainKeeper"/> every
/// <see cref="JobChainKeeperOptions.IntervalSeconds"/>.
/// </summary>
/// <remarks>
/// A hosted loop and not a Hangfire job, on purpose. A recurring job is handed out
/// by a poll that needs a database-wide lock and is switched off after repeated
/// errors: the keeper would stop together with what it keeps. The loop needs no
/// lock, opens its own connections in every pass and queues links directly.
/// Several instances may run it: the filter lets one of the links they queue run.
/// </remarks>
public sealed class JobChainKeeperService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly TimeSpan _interval;
    private readonly ILogger<JobChainKeeperService> _logger;

    public JobChainKeeperService(
        IServiceProvider services, IOptions<JobChainKeeperOptions> options, ILogger<JobChainKeeperService> logger)
    {
        _services = services;
        // PeriodicTimer refuses zero, and that exception would stop the host.
        _interval = TimeSpan.FromSeconds(Math.Max(options.Value.IntervalSeconds, 0.1));
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        while (await WaitAsync(timer, stoppingToken))
        {
            try
            {
                // Resolved here: a storage that cannot be opened yet costs a pass, not the start.
                await _services.GetRequiredService<JobChainKeeper>().RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // An exception that left the loop would stop the host (BackgroundService default).
                _logger.LogError(ex, "Job chain keeper pass failed; the next one runs in {Interval}.", _interval);
            }
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken token)
    {
        try
        {
            return await timer.WaitForNextTickAsync(token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
