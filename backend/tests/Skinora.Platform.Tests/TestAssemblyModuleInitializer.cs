using System.Runtime.CompilerServices;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Platform.Tests;

// EF Core modeli AppDbContext tipine göre process-statik olarak cache'ler. Test sınıfları
// Program.cs çalıştırmadan AppDbContext kurar ve her sınıf kendi static ctor'ında FARKLI
// bir modül alt kümesi kaydeder; ilk açılan bağlam modeli eksik kümeyle cache'ler ve
// sonraki sınıflar "Cannot create a DbSet for '...' because this type is not included in
// the model for the context" ile kırılır (sıralamaya bağlı flaky).
// Platform sınıfları {Platform} ve {Users+Platform} kümelerini karışık kaydediyordu.
// ModuleInitializer assembly yüklenirken, hiçbir test sınıfı örneklenmeden önce çalışır;
// model her zaman tam kümeyle kurulur. Per-class static ctor'lar idempotent olduğundan
// dokunulmadı. Mirrors Skinora.Fraud.Tests.TestAssemblyModuleInitializer.
internal static class TestAssemblyModuleInitializer
{
    [ModuleInitializer]
    internal static void RegisterAllModules()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
    }
}
