using Hangfire;
using Hangfire.AspNetCore;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.SqlServer;
using Hangfire.States;
using MediatR;
using Medallion.Threading;
using Medallion.Threading.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using Skinora.API.BackgroundJobs;
using Skinora.API.BackgroundJobs.Chains;
using Skinora.API.BackgroundJobs.Timeouts;
using Skinora.API.Outbox;
using Skinora.Platform.Application.Heartbeat;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Delivery;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.PostCancel;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Timeouts;

namespace Skinora.API.Tests.Integration.JobChains;

/// <summary>
/// T223 — one backend instance as far as the self-rescheduling jobs are
/// concerned: the three real jobs and their real startup hooks on Hangfire's SQL
/// Server storage. The storage objects are its own (not <c>JobStorage.Current</c>),
/// so several instances can run on one database.
/// </summary>
public sealed class JobChainHost : IAsyncDisposable
{
    /// <summary>SQL Server error 1205.</summary>
    private const int DeadlockVictim = 1205;

    private readonly string _database;
    private readonly ServiceProvider _services;
    private readonly SqlServerStorage _storage;
    private readonly IJobFilterProvider _filters;
    private readonly List<IHostedService> _hooks = [];
    private BackgroundJobServer? _server;

    public JobChainHost(
        string database,
        IJobFilterProvider? extraFilters = null,
        Action<IServiceCollection>? configure = null,
        JobChainKeeperOptions? keeperOptions = null)
    {
        // AddHangfireModule does this in the real host.
        HangfireModule.InstallJobFilters(GlobalJobFilters.Filters, new HangfireOptions().DefaultRetryAttempts);
        _database = database;
        _storage = new SqlServerStorage(database, new SqlServerStorageOptions
        {
            SchemaName = "HangFire",
            PrepareSchemaIfNecessary = true,
            CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
            SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
            QueuePollInterval = TimeSpan.FromMilliseconds(200),
            UseRecommendedIsolationLevel = true,
            DisableGlobalLocks = true,
        });
        _filters = extraFilters is null
            ? JobFilterProviders.Providers
            : new JobFilterProviderCollection([.. JobFilterProviders.Providers, extraFilters]);
        Client = new BackgroundJobClient(_storage, _filters);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<AppDbContext>(o => o.UseSqlServer(database));
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(OutboxTests).Assembly));
        services.AddSingleton<IDistributedLockProvider>(new SqlDistributedSynchronizationProvider(database));
        services.AddSingleton<JobStorage>(_storage);
        services.AddSingleton<IBackgroundJobClient>(Client);
        services.AddSingleton<IRecurringJobManager>(new RecurringJobManager(_storage, _filters));
        services.AddScoped<IBackgroundJobScheduler, HangfireBackgroundJobScheduler>();

        services.AddSingleton(Options.Create(new OutboxOptions { PollingIntervalSeconds = 1 }));
        services.AddSingleton(Options.Create(new HeartbeatOptions { IntervalSeconds = 1 }));
        services.AddSingleton(Options.Create(new TimeoutSchedulingOptions { DeadlineScannerIntervalSeconds = 1, RecoveryRetrySeconds = 1 }));

        services.AddScoped<IOutboxService, OutboxService>();
        services.AddScoped<IOutboxAdminAlertSink, SpyOutboxAdminAlertSink>();
        services.AddScoped<IOutboxDispatcher, OutboxDispatcher>();
        services.AddScoped<IHeartbeatJob, HeartbeatJob>();
        services.AddScoped<IDeadlineScannerJob, DeadlineScannerJob>();
        services.AddSingleton(Mock.Of<ITimeoutSideEffectPublisher>());
        services.AddSingleton(Mock.Of<IPostCancelMonitorStarter>());
        services.AddSingleton(Mock.Of<ITransactionReputationRefresher>());
        services.AddSingleton(Mock.Of<IDeliveryTimeoutRound>());
        services.AddSingleton(Mock.Of<IWarningDispatcher>());
        services.AddSingleton(Mock.Of<ISteamTradeEligibilityChecker>());
        var recovery = new Mock<IRestartRecoveryService>();
        recovery.Setup(r => r.RunAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RestartRecoveryResult(TimeSpan.Zero, false, 0, 0));
        services.AddSingleton(recovery.Object);
        services.AddSingleton<RestartRecoveryGate>();
        services.AddSingleton<OutboxStartupHook>();
        services.AddSingleton<TimeoutSchedulerStartupHook>();
        services.AddSingleton(Options.Create(keeperOptions ?? new JobChainKeeperOptions
        {
            IntervalSeconds = 0.5,
            DelayedJobGraceSeconds = 2,
            RecurringJobGraceSeconds = 2,
            ChainStoppedAfterSeconds = StoppedAfter.TotalSeconds,
        }));
        services.AddSingleton<IJobChainObserver>(Observed);
        services.AddSingleton<DelayedJobRescuer>();
        services.AddSingleton<RecurringJobRescuer>();
        services.AddSingleton<JobChainKeeper>();
        services.AddSingleton<JobChainKeeperService>();
        configure?.Invoke(services);
        _services = services.BuildServiceProvider();
    }

    /// <summary>The real default is 2 minutes, for chains that run every 5–30 s instead of every second.</summary>
    public static readonly TimeSpan StoppedAfter = TimeSpan.FromSeconds(6);

    public RecordingJobChainObserver Observed { get; } = new();

    public BackgroundJobClient Client { get; }

    public IServiceProvider Services => _services;

    public JobStorage Storage => _storage;

    /// <summary>What a backend start does, in Program.cs order: hooks, server, keeper.</summary>
    public async Task StartAsync(bool withServer = true, bool withKeeper = true, bool withHooks = true)
    {
        if (withHooks)
        {
            _hooks.Add(_services.GetRequiredService<OutboxStartupHook>());
            _hooks.Add(_services.GetRequiredService<TimeoutSchedulerStartupHook>());
        }
        foreach (var hook in _hooks) await hook.StartAsync(CancellationToken.None);
        if (!withServer) return;
        _server = new BackgroundJobServer(
            new BackgroundJobServerOptions
            {
                WorkerCount = 5,
                SchedulePollingInterval = TimeSpan.FromMilliseconds(500),
                Activator = new AspNetCoreJobActivator(_services.GetRequiredService<IServiceScopeFactory>()),
                FilterProvider = _filters,
            },
            _storage);
        if (!withKeeper) return;
        var keeper = _services.GetRequiredService<JobChainKeeperService>();
        _hooks.Add(keeper);
        await keeper.StartAsync(CancellationToken.None);
    }

    /// <summary>
    /// What Hangfire's <c>DelayedJobScheduler</c> does to a delayed job after five
    /// failed attempts (1.8.18, <c>EnqueueBackgroundJob</c>): Scheduled → Failed,
    /// past the retry filter. Returns when no link of the chain is left.
    /// </summary>
    public Task FailPendingLinksAsync(Type jobType) => EndPendingLinksAsync(jobType, GiveUpOn);

    public Task DeletePendingLinksAsync(Type jobType) => EndPendingLinksAsync(jobType, id => Client.Delete(id));

    public bool GiveUpOn(string jobId)
    {
        using var connection = _storage.GetConnection();
        var failed = new FailedState(
            new InvalidOperationException("Connection must be open before acquiring a distributed lock."))
        {
            Reason = "Failed to change state to the 'Enqueued' one due to an exception after 5 retry attempts",
        };
        // No filters, as in Hangfire: the retry filter would schedule the job again.
        return new BackgroundJobStateChanger(new JobFilterCollection()).ChangeState(
            new StateChangeContext(_storage, connection, jobId, failed, ScheduledState.StateName)) is FailedState;
    }

    private Task EndPendingLinksAsync(Type jobType, Func<string, bool> end) =>
        WaitUntilAsync(async () =>
        {
            var ended = false;
            foreach (var id in await JobIdsAsync(jobType, ScheduledState.StateName)) ended |= end(id);
            return ended && await LiveLinksAsync(jobType) == 0;
        }, TimeSpan.FromSeconds(90), "the pending link could not be ended");

    /// <summary>
    /// The lock Hangfire's <c>DelayedJobScheduler</c> takes for every poll, held
    /// by a session nobody will close: what a broken connection leaves behind when
    /// the database has not noticed it yet. Released by disposing the result.
    /// </summary>
    public Task<SqlConnection> HoldDelayedSchedulerLockAsync() => HoldLockAsync("HangFire:locks:schedulepoller");

    public async Task<SqlConnection> HoldLockAsync(string resource)
    {
        var holder = new SqlConnection(
            new SqlConnectionStringBuilder(_database) { Pooling = false }.ConnectionString);
        await holder.OpenAsync();
        await using var command = holder.CreateCommand();
        command.CommandText = "sp_getapplock";
        command.CommandType = System.Data.CommandType.StoredProcedure;
        command.Parameters.AddWithValue("@Resource", resource);
        command.Parameters.AddWithValue("@DbPrincipal", "public");
        command.Parameters.AddWithValue("@LockMode", "Exclusive");
        command.Parameters.AddWithValue("@LockOwner", "Session");
        command.Parameters.AddWithValue("@LockTimeout", 10_000);
        var result = command.Parameters.Add("@Result", System.Data.SqlDbType.Int);
        result.Direction = System.Data.ParameterDirection.ReturnValue;
        await command.ExecuteNonQueryAsync();
        Assert.True((int)result.Value >= 0, $"{resource} could not be taken ({result.Value})");
        return holder;
    }

    /// <summary>Links that will still run: waiting, queued or running.</summary>
    public async Task<int> LiveLinksAsync(Type jobType) =>
        (await JobIdsAsync(jobType, ScheduledState.StateName, EnqueuedState.StateName, ProcessingState.StateName)).Count;

    /// <summary>
    /// Number of chains: the fewest live links seen over two seconds. A chain
    /// shows two links while a run has scheduled its successor but not ended, and
    /// never shows none.
    /// </summary>
    public async Task<int> ChainCountAsync(Type jobType)
    {
        var fewest = int.MaxValue;
        for (var i = 0; i < 20; i++)
        {
            fewest = Math.Min(fewest, await LiveLinksAsync(jobType));
            await Task.Delay(100);
        }
        return fewest;
    }

    /// <summary>
    /// The database ends with one chain. Waited for, not read once: a link whose
    /// claim failed on a transient database error is Scheduled again by Hangfire's
    /// automatic retry (first one after 15–44 s) and counts as a second chain until
    /// it runs, is refused and ends. Chains that really multiplied never get there.
    /// </summary>
    public Task WaitForOneChainAsync(Type jobType) =>
        WaitUntilAsync(
            async () => await ChainCountAsync(jobType) == 1,
            TimeSpan.FromSeconds(120),
            $"{jobType.Name} did not settle on one chain",
            () => HistoryAsync(jobType));

    /// <summary>
    /// The newest links of a chain with every state they went through, for a failure
    /// message. Links that are still live are listed however old they are: one that a
    /// worker fetched and lost waits behind hundreds of finished ones.
    /// </summary>
    public async Task<string> HistoryAsync(Type jobType)
    {
        const string sql = """
            SELECT j.Id,
                (SELECT p.Value FROM [HangFire].[JobParameter] p WHERE p.JobId = j.Id AND p.Name = @generation),
                (SELECT STRING_AGG(CONCAT(CONVERT(varchar(12), s.CreatedAt, 114), ' ', s.Name, ' ' + LEFT(s.Reason, 60),
                        CASE WHEN s.Name = 'Failed' THEN ' ' + LEFT(JSON_VALUE(s.Data, '$.ExceptionMessage'), 200) END), ' > ')
                    WITHIN GROUP (ORDER BY s.Id) FROM [HangFire].[State] s WHERE s.JobId = j.Id),
                (SELECT ' (fetched ' + CONVERT(varchar(12), MAX(q.FetchedAt), 114) + ')'
                    FROM [HangFire].[JobQueue] q WHERE q.JobId = j.Id)
            FROM [HangFire].[Job] j
            WHERE j.InvocationData LIKE @type AND (j.StateName IN ('Scheduled', 'Enqueued', 'Processing')
                OR j.Id IN (SELECT TOP 30 n.Id FROM [HangFire].[Job] n WHERE n.InvocationData LIKE @type ORDER BY n.Id DESC))
            ORDER BY j.Id DESC
            """;
        var links = await ReadAsync(
            sql,
            [("@generation", JobChainFilter.GenerationParameter), ("@type", $"%{jobType.FullName}%")],
            reader => $"\n  link {reader[0]}, generation {reader[1]}: {reader[2]}{reader[3]}");
        return string.Concat(links);
    }

    /// <summary>Links whose body ran to the end.</summary>
    public async Task<int> FinishedRunsAsync(Type jobType) =>
        (await JobIdsAsync(jobType, SucceededState.StateName)).Count;

    public Task<List<string>> JobIdsAsync(Type jobType, params string[] states) =>
        ReadAsync(
            "SELECT Id FROM [HangFire].[Job] WHERE InvocationData LIKE @type "
            + $"AND StateName IN ({string.Join(",", states.Select((_, i) => "@s" + i))}) ORDER BY Id",
            [("@type", $"%{jobType.FullName}%"), .. states.Select((state, i) => ("@s" + i, state))],
            reader => reader.GetInt64(0).ToString());

    /// <summary>
    /// Reads Hangfire's tables while the servers write them. The reads scan, so they
    /// can deadlock with a running job: the reader offers itself as the victim and
    /// reads again. Otherwise the test itself fails, or fails the job it watches.
    /// </summary>
    private async Task<List<string>> ReadAsync(
        string sql, (string Name, string Value)[] parameters, Func<SqlDataReader, string> row)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = new SqlConnection(_database);
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "SET DEADLOCK_PRIORITY LOW; " + sql;
                foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
                var rows = new List<string>();
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync()) rows.Add(row(reader));
                return rows;
            }
            catch (SqlException ex) when (attempt < 20 && ex.Number == DeadlockVictim)
            {
                await Task.Delay(50);
            }
        }
    }

    public async Task WaitForRunsAsync(Type jobType, int more, TimeSpan? timeout = null)
    {
        var target = await FinishedRunsAsync(jobType) + more;
        await WaitUntilAsync(
            async () => await FinishedRunsAsync(jobType) >= target,
            timeout ?? TimeSpan.FromSeconds(90),
            $"{jobType.Name} did not run {more} more time(s)",
            () => HistoryAsync(jobType));
    }

    /// <summary>
    /// Fails with <paramref name="failure"/> whatever happens to <paramref name="details"/>:
    /// the database it reads may be the very thing that broke (T231).
    /// </summary>
    public static async Task WaitUntilAsync(
        Func<Task<bool>> condition, TimeSpan timeout, string failure, Func<Task<string>>? details = null)
    {
        var until = DateTime.UtcNow + timeout;
        while (!await condition())
        {
            if (DateTime.UtcNow > until)
                Assert.Fail(failure + $" within {timeout.TotalSeconds:0} s" + await ReadDetailsAsync(details));
            await Task.Delay(100);
        }
    }

    private static async Task<string> ReadDetailsAsync(Func<Task<string>>? details)
    {
        if (details is null) return "";
        try
        {
            return await details();
        }
        catch (Exception ex)
        {
            return $"\n  ayrıntı okunamadı: {ex.GetType().Name}: {ex.Message}";
        }
    }

    public async ValueTask DisposeAsync()
    {
        // The tests stop hosts mid-run, as a deployment does.
        foreach (var hook in Enumerable.Reverse(_hooks)) await hook.StopAsync(CancellationToken.None);
        _server?.Dispose();
        await _services.DisposeAsync();
    }
}
