using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Selling;
using Skinora.Users.Application.Wallet;

namespace Skinora.Marketplace;

/// <summary>The "put on sale" page (07 §13.5) and the seller's panel (07 §13.6).</summary>
internal static class SellingRegistration
{
    public static IServiceCollection AddMarketplaceSelling(this IServiceCollection services)
    {
        services.AddScoped<SellerEntry>();
        services.AddScoped<SellerItems>();
        services.AddScoped<ISellerConditions, SellerConditions>();
        services.AddScoped<IProductCatalog, ProductCatalog>();
        services.AddScoped<ListingReviewCheck>();
        services.AddScoped<SellerLock>();
        services.AddScoped<SellerVisibility>();
        services.AddScoped<IListingPriceChanger, ListingPriceChanger>();
        services.AddScoped<IListingKeeper, ListingKeeper>();
        services.AddScoped<ISellerPanelService, SellerPanelService>();
        services.AddScoped<ISellerAvailability, SellerAvailability>();
        services.AddScoped<IPayoutAddressListingImpact, PayoutAddressListingImpact>();
        services.AddScoped<IListingPublisher, ListingPublisher>();
        services.AddScoped<ISellInventoryService, SellInventoryService>();
        services.AddScoped<IPriceHintService, PriceHintService>();
        // One for the process, like the list it divides.
        services.AddSingleton<PriceRequestShare>();
        return services;
    }
}
