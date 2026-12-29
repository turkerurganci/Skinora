using Skinora.API.Tests.Integration.NetworkDimension;
using Skinora.Platform.Application.Heartbeat;
using Skinora.Shared.Outbox;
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

    [Theory]
    [MemberData(nameof(Chains))]
    public async Task AChainWhoseNextLinkFailed_RunsAgain_WithoutARestart(Type job)
    {
        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync();
        await host.WaitForRunsAsync(job, more: 2);

        await host.FailPendingLinksAsync(job);

        await host.WaitForRunsAsync(job, more: 2);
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

        Assert.Equal(1, await last.LiveLinksAsync(job));
    }
}
