using System.Runtime.CompilerServices;
using Hangfire;
using Hangfire.AspNetCore;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Admin.Infrastructure.Persistence;
using Skinora.Auth.Infrastructure.Persistence;
using Skinora.Disputes.Infrastructure.Persistence;
using Skinora.Fraud.Infrastructure.Persistence;
using Skinora.Notifications.Infrastructure.Persistence;
using Skinora.Payments.Infrastructure.Persistence;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Steam.Infrastructure.Persistence;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.API.Tests;

// EF Core'un `IModelSource` implementasyonu AppDbContext tipini anahtar alarak
// model'i statik olarak cache'ler. IntegrationTestBase türevi test sınıfları
// (ör. OutboxTests) Program.cs'yi çalıştırmadan doğrudan AppDbContext kurar;
// eğer bu sınıf, Skinora.API çalıştıran WebApplicationFactory tabanlı bir test
// sınıfından (AuthSteamEndpointTests, AuthenticationTests) önce bir DbContext
// açarsa, modül kayıtları henüz yapılmamış olduğu için modeli eksik entity
// kümesiyle cache'ler. Sonraki WebApplicationFactory test'leri cache'lenmiş
// modeli devralır ve "Cannot create a DbSet for 'RefreshToken'..." gibi hatalar
// atar. Sıralama flaky olduğu için koşullara göre rastgele kırılma olur.
//
// ModuleInitializer assembly yüklendiğinde — yani herhangi bir test sınıfı
// instantiate edilmeden önce — çalışır, böylece tüm modül assembly'leri
// AppDbContext ilk model build'inden önce _moduleAssemblies listesine girer.
internal static class TestAssemblyModuleInitializer
{
    [ModuleInitializer]
    internal static void RegisterAllModules()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        AuthModuleDbRegistration.RegisterAuthModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        SteamModuleDbRegistration.RegisterSteamModule();
        DisputesModuleDbRegistration.RegisterDisputesModule();
        FraudModuleDbRegistration.RegisterFraudModule();
        NotificationsModuleDbRegistration.RegisterNotificationsModule();
        AdminModuleDbRegistration.RegisterAdminModule();
        PaymentsModuleDbRegistration.RegisterPaymentsModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    // Hangfire keeps these in statics, one for the whole process. The serializer
    // settings are those of HangfireModule. The log provider is asked for a logger in
    // the middle of Hangfire's work: a server's own one throws there once that server
    // has closed, and a job that was just fetched is lost for five minutes. This one
    // outlives every server; no test host may replace it (ParallelHostsTests).
    [ModuleInitializer]
    internal static void SetHangfiresStaticsOnce() =>
        GlobalConfiguration.Configuration
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UseLogProvider(new AspNetCoreLogProvider(NullLoggerFactory.Instance));

    // T223 — the job chain keeper of a test host would read the outbox every 10 s
    // over the single SQLite connection the endpoint tests share with it, and would
    // write the process-wide series JobChainAlarmTests reads. Its first pass comes
    // after one interval, so a day means never. The keeper has its own tests
    // (Integration/JobChains), which do not start Program.cs.
    [ModuleInitializer]
    internal static void KeepTheJobChainKeeperOfTestHostsIdle() =>
        Environment.SetEnvironmentVariable("JobChainKeeper__IntervalSeconds", "86400");

    // T226 — the restart recovery of an endpoint test's host fails at the start (its
    // tables come later) and is repeated every 10 s. The repeat writes over the single
    // SQLite connection the host shares with the test's own request, which then ends in
    // "SqliteConnection does not support nested transactions" and a 500. A day means
    // never; the repeat has its own tests (RestartRecoveryRetryTests, JobChainHost).
    [ModuleInitializer]
    internal static void KeepTheRecoveryOfTestHostsFromRepeating() =>
        Environment.SetEnvironmentVariable("Timeouts__RecoveryRetrySeconds", "86400");
}
