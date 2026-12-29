using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Listings;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Marketplace;

/// <summary>
/// Services of the marketplace's listings. Each area registers in its own file
/// so that tasks running in parallel do not edit the same one (11 §F10 T182 (8)).
/// </summary>
internal static class ListingsRegistration
{
    public static IServiceCollection AddMarketplaceListings(this IServiceCollection services)
    {
        services.AddScoped<ListingTransitions>();
        services.AddScoped<IItemReservationGuard, ItemReservationGuard>();
        return services;
    }
}
