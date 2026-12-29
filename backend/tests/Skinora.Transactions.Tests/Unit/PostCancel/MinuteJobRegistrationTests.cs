using System.Linq.Expressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.Shared.BackgroundJobs;
using Skinora.Transactions.Application.PaymentMonitoring;
using Skinora.Transactions.Application.PostCancel;
using Skinora.Transactions.Application.Transfers;

namespace Skinora.Transactions.Tests.Unit.PostCancel;

/// <summary>
/// T178 — iki yeni dakikalık iş gerçekten zamanlanıyor: zamanlanmazsa takılan
/// işlem ve düşen iptal sonrası izleme sessizce öyle kalır.
/// </summary>
public class MinuteJobRegistrationTests
{
    private const string EveryMinute = "* * * * *";

    [Fact]
    public async Task Post_Cancel_Rearm_Runs_At_The_Period_Of_The_Active_Rearm()
    {
        var scheduler = await StartAsync(scopes =>
            new EnsurePaymentMonitorJobRegistrar(scopes, NullLogger<EnsurePaymentMonitorJobRegistrar>.Instance));

        VerifyScheduled<EnsurePaymentMonitorJob>(scheduler, "ensure-payment-monitor");
        VerifyScheduled<EnsurePostCancelMonitorJob>(scheduler, "ensure-post-cancel-monitor");
    }

    [Fact]
    public async Task Paid_Transaction_Completion_Runs_Every_Minute()
    {
        var scheduler = await StartAsync(scopes =>
            new OutgoingTransferJobsRegistrar(scopes, NullLogger<OutgoingTransferJobsRegistrar>.Instance));

        VerifyScheduled<PaidTransactionCompleter>(scheduler, "paid-transaction-completion");
    }

    private static async Task<Mock<IBackgroundJobScheduler>> StartAsync(
        Func<IServiceScopeFactory, IHostedService> registrar)
    {
        var scheduler = new Mock<IBackgroundJobScheduler>();
        await using var provider = new ServiceCollection()
            .AddSingleton(scheduler.Object)
            .BuildServiceProvider();
        await registrar(provider.GetRequiredService<IServiceScopeFactory>()).StartAsync(CancellationToken.None);
        return scheduler;
    }

    private static void VerifyScheduled<TJob>(Mock<IBackgroundJobScheduler> scheduler, string jobId) =>
        scheduler.Verify(
            s => s.AddOrUpdateRecurring(jobId, It.IsAny<Expression<Action<TJob>>>(), EveryMinute), Times.Once);
}
