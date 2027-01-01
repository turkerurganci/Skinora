using System.Linq.Expressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.API.BackgroundJobs.Timeouts;
using Skinora.Marketplace.Application.Orders;
using Skinora.Platform.Application.Heartbeat;
using Skinora.Shared.BackgroundJobs;
using Skinora.Transactions.Application.Timeouts;

namespace Skinora.API.Tests.Unit.Startup;

/// <summary>
/// T194 — the start of the backend primes each chain once, after the recovery pass. The
/// chains' keeper would start a forgotten one too, but only minutes later (T223).
/// </summary>
public class TimeoutSchedulerStartupHookTests
{
    [Fact]
    public async Task Every_Chain_Is_Primed_Once_After_The_Recovery()
    {
        var calls = new List<string>();
        var recovery = new Mock<IRestartRecoveryService>();
        recovery.Setup(r => r.RunAsync(It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("recovery"))
            .ReturnsAsync(new RestartRecoveryResult(TimeSpan.Zero, false, 0, 0));
        var scheduler = new Mock<IBackgroundJobScheduler>();
        Expect<IHeartbeatJob>();
        Expect<IDeadlineScannerJob>();
        Expect<IMarketplaceOrderDeadlineJob>();
        await using var services = new ServiceCollection()
            .AddSingleton(recovery.Object).AddSingleton(scheduler.Object).BuildServiceProvider();

        await new TimeoutSchedulerStartupHook(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TimeoutSchedulerStartupHook>.Instance).StartAsync(default);

        Assert.Equal(
            ["recovery", nameof(IHeartbeatJob), nameof(IDeadlineScannerJob), nameof(IMarketplaceOrderDeadlineJob)], calls);

        void Expect<TJob>() => scheduler.Setup(s => s.Enqueue(It.IsAny<Expression<Action<TJob>>>()))
            .Callback(() => calls.Add(typeof(TJob).Name)).Returns("1");
    }
}
