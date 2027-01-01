using Hangfire;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Skinora.API.BackgroundJobs.Chains;
using Skinora.API.BackgroundJobs.Timeouts;
using Skinora.API.Monitoring;
using Skinora.API.Tests.Common;

namespace Skinora.API.Tests.Integration.JobChains;

/// <summary>T223 (⚠ PARA) — the real host runs the keeper and the filter.</summary>
[Trait("Category", "Integration")]
public sealed class JobChainCompositionTests
{
    [Fact]
    public void Host_RegistersTheFilterAndTheKeeper_AfterTheRecoveryHook()
    {
        using var factory = new Factory();
        var services = factory.Services;

        Assert.Single(GlobalJobFilters.Filters, f => f.Instance is JobChainFilter);
        Assert.IsType<PrometheusJobChainObserver>(services.GetRequiredService<IJobChainObserver>());
        Assert.NotNull(services.GetRequiredService<JobChainKeeper>());
        Assert.Equal(20, services.GetRequiredService<IOptions<JobChainKeeperOptions>>().Value.DelayedJobGraceSeconds);
        Assert.Equal(30, services.GetRequiredService<IOptions<JobChainKeeperOptions>>().Value.RecurringJobGraceSeconds);
        Assert.Equal(120, services.GetRequiredService<IOptions<JobChainKeeperOptions>>().Value.ChainStoppedAfterSeconds);

        // The keeper queues overdue jobs: they must not run before the recovery
        // hook has extended the deadlines of an outage.
        var recovery = factory.HostedInProgram.IndexOf(typeof(TimeoutSchedulerStartupHook));
        var keeper = factory.HostedInProgram.IndexOf(typeof(JobChainKeeperService));
        Assert.True(recovery >= 0 && keeper > recovery, $"recovery hook {recovery}, keeper {keeper}");
    }

    private sealed class Factory : HangfireBypassFactory
    {
        /// <summary>Hosted services in Program.cs order, before the test host drops some.</summary>
        public List<Type?> HostedInProgram { get; } = [];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureServices(services => HostedInProgram.AddRange(
                services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType)));
            base.ConfigureWebHost(builder);
        }
    }
}
