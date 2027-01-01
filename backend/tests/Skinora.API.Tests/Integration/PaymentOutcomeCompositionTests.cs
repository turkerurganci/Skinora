using System.Reflection;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.API.Tests.Common;
using Skinora.Notifications.Application.EventHandlers;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Webhooks;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T176 (⚠ PARA) — ödeme adımı üç çağıranın kurucusunda isteğe bağlıdır (eski
/// testler değişmesin diye). Kayıt unutulursa hepsi sessizce adımsız çalışır ve
/// tutulurken gelen ödeme yine kaybolur; burada gerçek konağın kurduğu nesneler
/// ölçülür.
/// </summary>
public class PaymentOutcomeCompositionTests : IClassFixture<HangfireBypassFactory>
{
    private readonly IServiceProvider _services;

    public PaymentOutcomeCompositionTests(HangfireBypassFactory factory)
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

    [Theory]
    [InlineData(typeof(IAdminTransactionService))]
    [InlineData(typeof(ITimeoutExecutor))]
    [InlineData(typeof(IDeadlineScannerJob))]
    [Trait("Category", "Integration")]
    public void Host_Gives_The_Payment_Step_To_Every_Caller(Type service)
    {
        using var scope = _services.CreateScope();
        var instance = scope.ServiceProvider.GetRequiredService(service);

        var field = Assert.Single(
            instance.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic),
            f => f.FieldType == typeof(IPaymentOutcomeProcessor));
        Assert.IsType<PaymentOutcomeProcessor>(field.GetValue(instance));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void Host_Raises_The_Money_Alarm_Of_A_Refund_Without_An_Accepted_Payment()
    {
        using var scope = _services.CreateScope();
        var consumer = Assert.Single(
            scope.ServiceProvider.GetServices<INotificationHandler<PaymentRefundToBuyerRequestedEvent>>()
                .OfType<RefundWithoutAcceptedPaymentAdminNotificationConsumer>());
        Assert.True(consumer.IsMoneyAlarm);
    }
}
