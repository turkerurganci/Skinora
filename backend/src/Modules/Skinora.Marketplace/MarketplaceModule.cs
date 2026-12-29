using Microsoft.Extensions.DependencyInjection;

namespace Skinora.Marketplace;

/// <summary>
/// DI wiring of the marketplace (05 §12). Only lists the areas; a service is
/// registered in its area's own file.
/// </summary>
public static class MarketplaceModule
{
    public static IServiceCollection AddMarketplaceModule(this IServiceCollection services) => services
        .AddMarketplaceAccounts()
        .AddMarketplaceListings()
        .AddMarketplaceOrders()
        .AddMarketplacePayments()
        .AddMarketplaceAdministration();
}
