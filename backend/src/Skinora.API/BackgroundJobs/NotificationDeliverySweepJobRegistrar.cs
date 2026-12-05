using Skinora.Notifications.Infrastructure.DeliveryJobs;
using Skinora.Shared.BackgroundJobs;

namespace Skinora.API.BackgroundJobs;

/// <summary>
/// T172e — registers <see cref="NotificationDeliverySweepJob"/> as a recurring
/// Hangfire job at startup (every 2 minutes, 05 §7.6). Same pattern as
/// <c>RefreshTokenCleanupJobRegistrar</c>: the hosted service is a singleton,
/// so the scoped scheduler is resolved through an
/// <see cref="IServiceScopeFactory"/>.
/// </summary>
public sealed class NotificationDeliverySweepJobRegistrar : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NotificationDeliverySweepJobRegistrar> _logger;

    public NotificationDeliverySweepJobRegistrar(
        IServiceScopeFactory scopeFactory,
        ILogger<NotificationDeliverySweepJobRegistrar> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var scheduler = scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>();

            scheduler.AddOrUpdateRecurring<NotificationDeliverySweepJob>(
                NotificationDeliverySweepJob.RecurringJobId,
                job => job.Execute(),
                NotificationDeliverySweepJob.DefaultCron);

            _logger.LogInformation(
                "NotificationDeliverySweepJob registered with cron '{Cron}'.",
                NotificationDeliverySweepJob.DefaultCron);
        }
        catch (Exception ex)
        {
            // Startup must not fail on it; without the sweeper a lost delivery
            // job is not re-queued, so the failure is a warning, not debug.
            _logger.LogWarning(ex,
                "NotificationDeliverySweepJobRegistrar failed to register the recurring job.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
