using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Skinora.Shared.Tests.Integration;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.Settlement;

/// <summary>
/// T172r — migration rehearsal for <c>T172r_SettlementFastPoll</c> on real SQL
/// Server: the second-sighting gap moves 60 → 10 ONLY while the row still holds
/// the old seed (an operator-set value is kept, the T169a / T172g rule), Down
/// moves it back under the same rule, and the new column comes and goes.
/// </summary>
public class SettlementFastPollMigrationRehearsalTests : IntegrationTestBase
{
    private const string Suffix = "_T172r_SettlementFastPoll";
    private const string GapKey = "settlement.unprotected_second_sighting_minutes";

    protected override bool UseMigrations => true;

    static SettlementFastPollMigrationRehearsalTests() => RegisterAllModules();

    [Fact]
    public async Task Down_MovesTenBackToSixty_AndUp_MovesTheOldSeedToTen()
    {
        Assert.Equal("10|1", await GapAsync());
        Assert.Equal(1, await ColumnCountAsync());

        await MigrateToAsync(MigrationBefore());
        Assert.Equal("60|1", await GapAsync());
        Assert.Equal(0, await ColumnCountAsync());

        await MigrateToAsync(null);
        Assert.Equal("10|1", await GapAsync());
        Assert.Equal(1, await ColumnCountAsync());
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("30", true)]
    [InlineData("120", true)]
    [InlineData("60", false)]
    public async Task Up_KeepsAnOperatorSetOrUnconfiguredValue(string value, bool isConfigured)
    {
        await MigrateToAsync(MigrationBefore());
        await SetGapAsync(value, isConfigured);

        await MigrateToAsync(null);

        Assert.Equal($"{value}|{(isConfigured ? 1 : 0)}", await GapAsync());
    }

    [Fact]
    public async Task Down_KeepsAValueThatIsNotTheNewSeed()
    {
        await SetGapAsync("30", isConfigured: true);

        await MigrateToAsync(MigrationBefore());

        Assert.Equal("30|1", await GapAsync());
    }

    private string MigrationBefore()
    {
        var all = Context.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith(Suffix, StringComparison.Ordinal));
        Assert.True(index > 0, "T172r migration not found in the assembly.");
        return all[index - 1];
    }

    private async Task MigrateToAsync(string? target)
    {
        await using var ctx = CreateContext();
        await ctx.GetService<IMigrator>().MigrateAsync(target);
    }

    private async Task<string> GapAsync()
    {
        await using var ctx = CreateContext();
        return Assert.Single(await ctx.Database.SqlQueryRaw<string>(
            $"SELECT CONCAT([Value], '|', IsConfigured) AS Value FROM SystemSettings WHERE [Key] = N'{GapKey}'")
            .ToListAsync());
    }

    private async Task<int> ColumnCountAsync()
    {
        await using var ctx = CreateContext();
        return Assert.Single(await ctx.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS Value FROM sys.columns WHERE object_id = OBJECT_ID(N'Transactions') "
            + "AND name = N'SettlementSightingsCompletedAt'").ToListAsync());
    }

    private async Task SetGapAsync(string value, bool isConfigured)
    {
        await using var ctx = CreateContext();
        Assert.Equal(1, await ctx.Database.ExecuteSqlRawAsync(
            $"UPDATE SystemSettings SET [Value] = N'{value}', IsConfigured = {(isConfigured ? 1 : 0)} "
            + $"WHERE [Key] = N'{GapKey}'"));
    }
}
