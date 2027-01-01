using Hangfire;
using Hangfire.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.API.Monitoring;
using Skinora.API.Tests.Integration.NetworkDimension;
using Skinora.Shared.Tests.Integration;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>
/// T226 (⚠ PARA) — the stored results on Hangfire's real SQL Server storage: a new
/// process reads what the previous one wrote, a later result replaces it, and
/// Hangfire's own clean-up never removes it.
/// </summary>
public sealed class LastResultStoreTests : IntegrationTestBase
{
    private const string Check = "reconciliation";

    static LastResultStoreTests() => NetworkDimensionTestSupport.RegisterAllModules();

    [Fact]
    public async Task ALaterProcess_ReadsTheLastResult()
    {
        NewProcess().Save(Check, new Dictionary<string, string> { ["TRON:HotWallet"] = "2", ["TRON:DepositAddress"] = "1" });
        NewProcess().Save(Check, new Dictionary<string, string> { ["TRON:HotWallet"] = "0", ["ETHEREUM:ColdWallet"] = "" });

        var stored = NewProcess().Load(Check);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["TRON:HotWallet"] = "0",
                ["TRON:DepositAddress"] = "1",
                ["ETHEREUM:ColdWallet"] = "",
            },
            stored);
        Assert.Empty(NewProcess().Load("another-check"));

        // No expiry: the clean-up of expired records leaves it alone.
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var query = connection.CreateCommand();
        query.CommandText = "SELECT COUNT(*) FROM HangFire.Hash WHERE [Key] LIKE 'skinora:last-result:%' AND ExpireAt IS NOT NULL";
        Assert.Equal(0, await query.ExecuteScalarAsync());
    }

    private HangfireLastResultStore NewProcess() => new(
        new ServiceCollection()
            .AddSingleton<JobStorage>(new SqlServerStorage(ConnectionString, new SqlServerStorageOptions { SchemaName = "HangFire" }))
            .BuildServiceProvider(),
        NullLogger<HangfireLastResultStore>.Instance);
}
