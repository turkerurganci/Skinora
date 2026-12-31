using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Selling;

namespace Skinora.Marketplace;

/// <summary>The "put on sale" page: MK6, MK7, MK8 and MK12 (07 §13.5).</summary>
internal static class SellingRegistration
{
    public static IServiceCollection AddMarketplaceSelling(this IServiceCollection services)
    {
        services.AddScoped<SellerEntry>();
        services.AddScoped<SellerItems>();
        services.AddScoped<ISellerConditions, SellerConditions>();
        services.AddScoped<IProductCatalog, ProductCatalog>();
        services.AddScoped<IListingPublisher, ListingPublisher>();
        services.AddScoped<ISellInventoryService, SellInventoryService>();
        services.AddScoped<IPriceHintService, PriceHintService>();
        // One for the process, like the list it divides.
        services.AddSingleton<PriceRequestShare>();
        return services;
    }
}
