using System.Runtime.CompilerServices;
using Skinora.Fraud.Infrastructure.Persistence;
using Skinora.Marketplace.Infrastructure.Persistence;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Marketplace.Tests;

/// <summary>EF caches the model per process: register every module before the first context (see Skinora.Fraud.Tests).</summary>
internal static class TestAssemblyModuleInitializer
{
    [ModuleInitializer]
    internal static void RegisterAllModules()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
        FraudModuleDbRegistration.RegisterFraudModule();
        MarketplaceModuleDbRegistration.RegisterMarketplaceModule();
    }
}
