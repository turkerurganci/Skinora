using Microsoft.Extensions.DependencyInjection;

namespace Skinora.Marketplace;

/// <summary>
/// Services of the marketplace's orders. Each area registers in its own file
/// so that tasks running in parallel do not edit the same one (11 §F10 T182 (8)).
/// </summary>
internal static class OrdersRegistration
{
    public static IServiceCollection AddMarketplaceOrders(this IServiceCollection services) => services;
}
