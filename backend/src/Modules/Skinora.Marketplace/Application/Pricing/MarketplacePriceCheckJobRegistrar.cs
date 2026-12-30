using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Skinora.Shared.BackgroundJobs;

namespace Skinora.Marketplace.Application.Pricing;

/// <summary>
/// Registers <see cref="MarketplacePriceCheckJob"/> as a recurring job at startup.
/// A failure is logged, never fatal: P2P must start without the marketplace's prices.
/// </summary>
public sealed class MarketplacePriceCheckJobRegistrar : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MarketplacePriceCheckJobRegistrar> _logger;

    public MarketplacePriceCheckJobRegistrar(
        IServiceScopeFactory scopeFactory, ILogger<MarketplacePriceCheckJobRegistrar> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>()
                .AddOrUpdateRecurring<MarketplacePriceCheckJob>(
                    MarketplacePriceCheckJob.RecurringJobId, job => job.Execute(), MarketplacePriceCheckJob.Cron);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The marketplace price job could not be registered.");
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
