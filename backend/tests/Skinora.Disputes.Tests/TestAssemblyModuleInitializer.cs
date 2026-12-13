using System.Runtime.CompilerServices;
using Skinora.Disputes.Infrastructure.Persistence;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Steam.Infrastructure.Persistence;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Disputes.Tests;

// EF Core modeli AppDbContext tipine göre process-statik olarak cache'ler. Test sınıfları
// Program.cs çalıştırmadan AppDbContext kurar ve her sınıf kendi static ctor'ında FARKLI
// bir modül alt kümesi kaydeder; ilk açılan bağlam modeli eksik kümeyle cache'ler ve
// sonraki sınıflar "Cannot create a DbSet for '...' because this type is not included in
// the model for the context" ile kırılır (sıralamaya bağlı flaky).
// CI run 49026938898 (main b99f6701) ve 49035288613 (T172j dalı): Disputes entegrasyon
// testlerinden 7'si 'SystemSetting' DbSet hatasıyla düştü. DisputeServiceTests Platform
// kaydediyor, DisputeEntityTests / MisdeliveryDisputeEscalatorTests kaydetmiyordu.
// ModuleInitializer assembly yüklenirken, hiçbir test sınıfı örneklenmeden önce çalışır;
// model her zaman tam kümeyle kurulur. Per-class static ctor'lar idempotent olduğundan
// dokunulmadı. Mirrors Skinora.Fraud.Tests.TestAssemblyModuleInitializer.
internal static class TestAssemblyModuleInitializer
{
    [ModuleInitializer]
    internal static void RegisterAllModules()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        SteamModuleDbRegistration.RegisterSteamModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
        DisputesModuleDbRegistration.RegisterDisputesModule();
    }
}
