using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Infrastructure.SteamReads;
using StackExchange.Redis;

namespace Skinora.Marketplace;

/// <summary>
/// The marketplace's Steam reads (05 §12.9). The host brings
/// <c>IConnectionMultiplexer</c> and <c>IReservedSteamReads</c>.
/// </summary>
internal static class SteamReadsRegistration
{
    public static IServiceCollection AddMarketplaceSteamReads(this IServiceCollection services)
    {
        services.TryAddSingleton<IMarketplaceSteamReadObserver, NoMarketplaceSteamReadObserver>();
        // By factory: the connection is resolved on first use, so a host without
        // one still opens (the host checks constructor registrations when it does).
        services.AddSingleton<IMarketplaceReadMemory>(sp => new RedisMarketplaceReadMemory(
            sp.GetRequiredService<IConnectionMultiplexer>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<RedisMarketplaceReadMemory>>()));
        services.AddScoped<SellerInventoryRefresh>();
        services.AddScoped<IMarketplaceSteamReads, MarketplaceSteamReads>();
        return services;
    }
}
