using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Skinora.Shared.Tests.Integration;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.Settlement;

/// <summary>
/// T172g — migration rehearsal for <c>T172g_TradeProtectionTrace</c> on real SQL
/// Server: <c>payout_settlement_days</c> moves 8 → 7 ONLY while the row still holds
/// the old seed (an operator-set value is kept, T169_OwnerDecisions rule); Down moves
/// it back 7 → 8 under the same rule; the three new settlement settings ship
/// configured with their defaults.
/// </summary>
public class TradeProtectionTraceMigrationRehearsalTests : IntegrationTestBase
{
    private const string T172gSuffix = "_T172g_TradeProtectionTrace";
    private const string PayoutDaysKey = "payout_settlement_days";

    protected override bool UseMigrations => true;

    static TradeProtectionTraceMigrationRehearsalTests() => RegisterAllModules();

    private string MigrationBeforeT172g()
    {
        var all = Context.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith(T172gSuffix, StringComparison.Ordinal));
        Assert.True(index > 0, "T172g migration not found in the assembly.");
        return all[index - 1];
    }

    private async Task MigrateToAsync(string? target)
    {
        await using var ctx = CreateContext();
        await ctx.GetService<IMigrator>().MigrateAsync(target);
    }

    private async Task<List<string?>> QueryAsync(string sql)
    {
        await using var ctx = CreateContext();
        return await ctx.Database.SqlQueryRaw<string?>(sql).ToListAsync();
    }

    private async Task<string?> PayoutDaysAsync()
        => Assert.Single(await QueryAsync(
            $"SELECT [Value] AS Value FROM SystemSettings WHERE [Key] = N'{PayoutDaysKey}'"));

    private async Task SetPayoutDaysAsync(string value, bool isConfigured = true)
    {
        await using var ctx = CreateContext();
        var affected = await ctx.Database.ExecuteSqlRawAsync(
            $"UPDATE SystemSettings SET [Value] = N'{value}', IsConfigured = {(isConfigured ? 1 : 0)} " +
            $"WHERE [Key] = N'{PayoutDaysKey}'");
        Assert.Equal(1, affected);
    }

    [Fact]
    public async Task CleanDatabase_PayoutDaysIsSeven_AndTheNewSettingsShipConfigured()
    {
        Assert.Equal("7", await PayoutDaysAsync());

        var rows = await QueryAsync(@"
            SELECT CONCAT([Key], '=', [Value], '|', IsConfigured) AS Value FROM SystemSettings
            WHERE [Key] IN (N'settlement.unprotected_second_sighting_minutes',
                            N'settlement.trace_read_interval_minutes',
                            N'settlement.protection_overdue_hours')
            ORDER BY [Key]");
        Assert.Equal(
            new[]
            {
                "settlement.protection_overdue_hours=48|1",
                "settlement.trace_read_interval_minutes=15|1",
                "settlement.unprotected_second_sighting_minutes=60|1",
            },
            rows);
    }

    [Fact]
    public async Task Down_MovesSevenBackToEight_AndUp_MovesTheOldSeedToSeven()
    {
        await MigrateToAsync(MigrationBeforeT172g());
        Assert.Equal("8", await PayoutDaysAsync());

        await MigrateToAsync(null);
        Assert.Equal("7", await PayoutDaysAsync());
    }

    [Theory]
    [InlineData("10")]
    [InlineData("9")]
    [InlineData("14")]
    public async Task Up_KeepsAnOperatorSetValue(string operatorValue)
    {
        await MigrateToAsync(MigrationBeforeT172g());
        await SetPayoutDaysAsync(operatorValue);

        await MigrateToAsync(null);

        Assert.Equal(operatorValue, await PayoutDaysAsync());
    }

    [Fact]
    public async Task Up_DoesNotTouchAnUnconfiguredRow_EvenAtTheOldSeedValue()
    {
        await MigrateToAsync(MigrationBeforeT172g());
        await SetPayoutDaysAsync("8", isConfigured: false);

        await MigrateToAsync(null);

        Assert.Equal("8|0", Assert.Single(await QueryAsync(
            $"SELECT CONCAT([Value], '|', IsConfigured) AS Value FROM SystemSettings WHERE [Key] = N'{PayoutDaysKey}'")));
    }

    [Theory]
    [InlineData("10")]
    [InlineData("8")]
    public async Task Down_KeepsAValueThatIsNotTheNewSeed(string operatorValue)
    {
        await SetPayoutDaysAsync(operatorValue);

        await MigrateToAsync(MigrationBeforeT172g());

        Assert.Equal(operatorValue, await PayoutDaysAsync());
        Assert.Empty(await QueryAsync(
            "SELECT [Key] AS Value FROM SystemSettings WHERE [Key] IN (N'settlement.unprotected_second_sighting_minutes', N'settlement.trace_read_interval_minutes', N'settlement.protection_overdue_hours')"));
    }
}
