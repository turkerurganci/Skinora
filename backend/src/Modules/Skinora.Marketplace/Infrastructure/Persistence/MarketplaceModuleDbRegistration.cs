using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Infrastructure.Persistence;

public static class MarketplaceModuleDbRegistration
{
    public static void RegisterMarketplaceModule()
    {
        AppDbContext.RegisterModuleAssembly(typeof(MarketplaceModuleDbRegistration).Assembly);
    }
}
