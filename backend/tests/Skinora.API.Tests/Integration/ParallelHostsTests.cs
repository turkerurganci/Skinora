using System.Reflection;
using Hangfire;
using Hangfire.Logging;
using Hangfire.Storage;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.API.Tests.Common;
using Skinora.API.Tests.Integration.JobChains;
using Skinora.API.Tests.Integration.NetworkDimension;
using Skinora.Platform.Application.Heartbeat;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Tests.Integration;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// The servers of the test process run side by side. None of them may use, replace or
/// dispose what another one works with: Hangfire keeps its storage, its log provider and
/// its recurring job manager in statics (CI runs 53132307666 and 53137372601).
/// </summary>
public sealed class ParallelHostsTests
{
    [Fact]
    public void RecurringJobs_GoToTheirOwnHost_AfterAnotherHostHasClosed()
    {
        using (var closed = new HangfireBypassFactory()) AddRecurring(closed, "of-the-closed-host");
        using var host = new HangfireBypassFactory();

        AddRecurring(host, "of-the-open-host");

        using var connection = host.Services.GetRequiredService<JobStorage>().GetConnection();
        var jobs = connection.GetRecurringJobs().Select(j => j.Id).ToList();
        Assert.Contains("of-the-open-host", jobs);
        Assert.DoesNotContain("of-the-closed-host", jobs);
    }

    [Fact]
    public async Task HostsOpenedTogether_EachHaveTheirOwnStorage()
    {
        for (var round = 0; round < 10; round++)
        {
            var hosts = Enumerable.Range(0, 4).Select(_ => new HangfireBypassFactory()).ToList();
            try
            {
                using var together = new Barrier(hosts.Count);
                var storages = await Task.WhenAll(hosts.Select(host => Task.Factory.StartNew(() =>
                {
                    together.SignalAndWait();
                    return host.Services.GetRequiredService<JobStorage>();
                }, TaskCreationOptions.LongRunning)));

                Assert.Equal(hosts.Count, storages.Distinct(ReferenceEqualityComparer.Instance).Count());
            }
            finally
            {
                foreach (var host in hosts) await host.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// The rule behind the other tests: opening and closing a server leaves Hangfire's
    /// statics as they were, so the order of the servers cannot matter.
    /// </summary>
    [Fact]
    public void AHost_LeavesHangfiresStaticsAlone()
    {
        var before = Statics();

        using (var host = new HangfireBypassFactory())
        {
            _ = host.Services.GetRequiredService<IBackgroundJobClient>();
            _ = host.Services.GetRequiredService<JobActivator>();
            Assert.Equal(before, Statics());
        }

        Assert.Equal(before, Statics());
    }

    private static void AddRecurring(HangfireBypassFactory host, string id)
    {
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>()
            .AddOrUpdateRecurring<IHeartbeatJob>(id, j => j.TickAsync(), Cron.Daily());
    }

    private static (object? Storage, object? Activator, object? LogProvider) Statics() => (
        Static(typeof(JobStorage), "_current"),
        Static(typeof(JobActivator), "_current"),
        Static(typeof(LogProvider), "_currentLogProvider"));

    private static object? Static(Type type, string field) =>
        (type.GetField(field, BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{type.Name}.{field} is gone; find where Hangfire keeps it now."))
        .GetValue(null);
}

/// <summary>The same for a Hangfire server at work on SQL Server storage.</summary>
public sealed class RunningJobsBesideOtherHostsTests : IntegrationTestBase
{
    static RunningJobsBesideOtherHostsTests() => NetworkDimensionTestSupport.RegisterAllModules();

    /// <summary>
    /// Hangfire marks a job as fetched, then asks its log provider for a logger. When that
    /// throws, the job stays fetched for five minutes and nobody runs it: this is how all
    /// chains of a healthy host stopped (CI run 53132307666).
    /// </summary>
    [Fact]
    public async Task JobsKeepRunning_WhenAnotherHostClosesWithItsLoggers()
    {
        await using var host = new JobChainHost(ConnectionString);
        await host.StartAsync(withKeeper: false);
        await host.WaitForRunsAsync(typeof(IHeartbeatJob), more: 1);

        OpenAndCloseAHostWithItsOwnLoggers();

        await host.WaitForRunsAsync(typeof(IHeartbeatJob), more: 4, TimeSpan.FromSeconds(60));
    }

    /// <summary>What <c>SharedSecretFilesHostTests</c> does to read the startup lines.</summary>
    internal static void OpenAndCloseAHostWithItsOwnLoggers()
    {
        using var factory = new HangfireBypassFactory();
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddSingleton<ILoggerFactory>(_ => LoggerFactory.Create(l => l.ClearProviders()))));
        using var client = host.CreateClient();
    }
}
