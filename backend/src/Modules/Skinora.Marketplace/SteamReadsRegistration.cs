using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Infrastructure.SteamReads;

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
        services.AddSingleton<IMarketplaceReadMemory, RedisMarketplaceReadMemory>();
        services.AddScoped<SellerInventoryRefresh>();
        services.AddScoped<IMarketplaceSteamReads, MarketplaceSteamReads>();
        return services;
    }
}
