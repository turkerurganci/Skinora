using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Skinora.API.Monitoring;
using Skinora.API.Tests.Common;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.PaymentMonitoring;
using Skinora.Transactions.Application.PostCancel;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Transfers;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T178 (⚠ PARA) — tamamlama adımı tutma servisinin kurucusunda isteğe bağlıdır;
/// kayıt unutulursa dondurma kaldırma sessizce adımsız çalışır. Gerçek konağın
/// kurduğu nesneler ölçülür.
/// </summary>
public class HeldPayoutCompositionTests : IClassFixture<HangfireBypassFactory>
{
    private readonly IServiceProvider _services;

    public HeldPayoutCompositionTests(HangfireBypassFactory factory)
    {
        _services = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                var descriptor = services.SingleOrDefault(
                    d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
                if (descriptor != null) services.Remove(descriptor);
                services.AddDbContext<AppDbContext>(options => options.UseSqlite("DataSource=:memory:"));
            });
        }).Services;
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void Host_Gives_The_Completion_Step_To_The_Hold_Release()
    {
        using var scope = _services.CreateScope();
        var admins = scope.ServiceProvider.GetRequiredService<IAdminTransactionService>();

        var field = Assert.Single(
            admins.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic),
            f => f.FieldType == typeof(IPaidTransactionCompleter));
        Assert.IsType<PaidTransactionCompleter>(field.GetValue(admins));
    }

    /// <summary>T230 (⚠ PARA) — kayıt unutulursa bekletme kalkınca süre, süren kesintide yürür.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public void Host_Gives_The_Live_Freeze_Sources_To_The_Hold_Release()
    {
        using var scope = _services.CreateScope();
        var admins = scope.ServiceProvider.GetRequiredService<IAdminTransactionService>();

        var field = Assert.Single(
            admins.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic),
            f => f.FieldType == typeof(ITimeoutFreezeSourceReader));
        Assert.IsType<FrozenTimeoutReconciler>(field.GetValue(admins));
    }

    [Theory]
    [InlineData(typeof(PaidTransactionCompleter), typeof(OutgoingTransferJobsRegistrar))]
    [InlineData(typeof(EnsurePostCancelMonitorJob), typeof(EnsurePaymentMonitorJobRegistrar))]
    [Trait("Category", "Integration")]
    public void Host_Can_Build_The_Two_Minute_Jobs_And_Has_Their_Registrars(Type job, Type registrar)
    {
        using var scope = _services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService(job));
        Assert.Contains(scope.ServiceProvider.GetServices<IHostedService>(), s => s.GetType() == registrar);
    }
}
