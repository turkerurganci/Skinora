using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Users.Application.Account;

namespace Skinora.Marketplace;

/// <summary>The marketplace row every user has (06 §3.30).</summary>
internal static class AccountsRegistration
{
    public static IServiceCollection AddMarketplaceAccounts(this IServiceCollection services)
    {
        services.AddScoped<MarketplaceAccounts>();
        services.AddScoped<IMarketplaceAccounts>(sp => sp.GetRequiredService<MarketplaceAccounts>());
        services.AddScoped<IMarketplaceAccountProvisioner>(sp => sp.GetRequiredService<MarketplaceAccounts>());
        services.AddScoped<IMarketplaceAccountLifecycle, MarketplaceAccountLifecycle>();
        return services;
    }
}
