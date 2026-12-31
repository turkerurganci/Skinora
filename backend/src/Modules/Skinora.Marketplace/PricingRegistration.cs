using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Shared.SteamMarket;

namespace Skinora.Marketplace;

/// <summary>
/// Services of the marketplace's Steam prices. Each area registers in its own file
/// so that tasks running in parallel do not edit the same one (11 §F10 T182 (8)).
/// </summary>
public static class PricingRegistration
{
    /// <summary>
    /// Name of the marketplace's own <see cref="ISteamMarketPriceClient"/>. The unnamed
    /// one is P2P's and stays as <c>STEAM_MARKET_PROVIDER</c> sets it (08 §11.9).
    /// </summary>
    public const string SteamClientName = "marketplace";

    /// <summary>
    /// Without a language header Steam answers this client 429 at the first request
    /// (measured 2026-12-30; 08 §11.9). The same value as the Steam service and the
    /// measuring tool (<c>steamRequestHeaders.ts</c>); do not change it, or add a
    /// browser name, without a new measurement. P2P's client is not touched.
    /// </summary>
    public const string AcceptLanguage = "en-US";

    internal static IServiceCollection AddMarketplacePricing(this IServiceCollection services)
    {
        services.AddHttpClient(SteamClientName, client =>
            client.DefaultRequestHeaders.Add("Accept-Language", AcceptLanguage));
        // Only the job uses it: the switches and the rate are checked there.
        services.AddKeyedTransient<ISteamMarketPriceClient>(SteamClientName, (sp, _) =>
        {
            var configured = sp.GetRequiredService<IOptions<SteamMarketSettings>>().Value;
            return new SteamMarketPriceClient(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(SteamClientName),
                sp.GetRequiredService<SteamPriceGate>(),
                // App and currency stay at their defaults, CS2 and USD: the price is
                // compared with USDT.
                Options.Create(new SteamMarketSettings
                {
                    BaseUrl = configured.BaseUrl,
                    TimeoutSeconds = configured.TimeoutSeconds,
                }),
                sp.GetRequiredService<ILogger<SteamMarketPriceClient>>(),
                strictUsd: true);
        });
        services.AddSingleton<SteamPriceGate>();
        services.AddSingleton<ViewedProducts>();
        services.AddScoped<ISteamPriceRequests, SteamPriceRequests>();
        services.AddScoped<SteamPriceTurns>();
        services.AddSingleton<ListingPriceCheckMemory>();
        services.AddScoped<IListingPriceCheck, ListingPriceCheck>();
        services.AddScoped<MarketplacePriceCheckJob>();
        services.AddHostedService<MarketplacePriceCheckJobRegistrar>();
        return services;
    }
}
