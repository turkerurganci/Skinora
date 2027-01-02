using Hangfire;
using Skinora.API.Tests.Integration.NetworkDimension;
using Skinora.Platform.Application.Heartbeat;
using Skinora.Shared.Tests.Integration;

namespace Skinora.API.Tests.Integration.JobChains;

/// <summary>The failure message of the chain tests names the link that kept them from passing.</summary>
public sealed class JobChainHistoryTests : IntegrationTestBase
{
    static JobChainHistoryTests() => NetworkDimensionTestSupport.RegisterAllModules();

    /// <summary>CI run 53200630229: link two was live, but older than the 30 listed ones.</summary>
    [Fact]
    public async Task ALiveLink_IsListed_HoweverManyFinishedLinksFollowIt()
    {
        await using var host = new JobChainHost(ConnectionString);
        var live = host.Client.Enqueue<IHeartbeatJob>(j => j.TickAsync());
        for (var i = 0; i < 31; i++) host.Client.Delete(host.Client.Enqueue<IHeartbeatJob>(j => j.TickAsync()));

        var history = await host.HistoryAsync(typeof(IHeartbeatJob));

        Assert.Contains($"link {live},", history);
        Assert.Equal(31, history.Split("\n  link ").Length - 1);
    }
}
