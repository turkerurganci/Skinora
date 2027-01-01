using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Infrastructure.Orders;
using Skinora.Transactions.Application.Account;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Timeouts;
using StackExchange.Redis;

namespace Skinora.Marketplace;

/// <summary>
/// Services of the marketplace's orders. Each area registers in its own file
/// so that tasks running in parallel do not edit the same one (11 §F10 T182 (8)).
/// </summary>
internal static class OrdersRegistration
{
    public static IServiceCollection AddMarketplaceOrders(this IServiceCollection services)
    {
        services.AddScoped<IAwaitingMarketplaceOrders, AwaitingOrders>();

        // By factory, like the read memory: the connection is resolved on first use.
        services.AddSingleton<IBuyMemory>(sp => new RedisBuyMemory(
            sp.GetRequiredService<IConnectionMultiplexer>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<RedisBuyMemory>>()));
        // The host's own services, except the two that ask Steam (05 §12.9).
        services.AddScoped<BuyerConditionsFactory>(sp => (tradeHold, tradeEligibility) =>
            ActivatorUtilities.CreateInstance<BuyerConditions>(sp, tradeHold, tradeEligibility));
        services.AddScoped<BuyerStandingReader>();
        services.AddScoped<BuyerEntry>();
        services.AddScoped<NextOfferFinder>();
        services.AddScoped<OrderViews>();
        services.AddScoped<ICheckoutService, CheckoutService>();
        services.AddScoped<IOrderPlacer, OrderPlacer>();

        // How an order ends before the approval (T194).
        services.TryAddScoped<IPlatformStops, UnknownPlatformStops>();
        services.AddScoped<SellerFaults>();
        services.AddScoped<OrderClosings>();
        services.AddScoped<OrderCloser>();
        services.AddScoped<IOrderStops, OrderStops>();
        services.AddScoped<IRestrictedOrders, RestrictedOrders>();
        services.AddSingleton<OwedOrderTime>();
        services.AddSingleton<SteamSight>();
        services.AddScoped<IWaitingOrderTimeouts, WaitingOrderTimeouts>();
        services.AddScoped<IOrderDeadlines, OrderDeadlines>();
        services.AddScoped<IMarketplaceOrderDeadlineJob, MarketplaceOrderDeadlineJob>();
        return services;
    }
}
