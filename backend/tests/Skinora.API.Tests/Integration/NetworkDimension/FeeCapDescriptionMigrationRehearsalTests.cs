using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Tests.Integration;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T229 — migration rehearsal for <c>T229_FeeCapDescription</c> on real SQL
/// Server (Up, Down, Up): only the text of the Ethereum fee cap changes. The
/// cap an admin set stays as it is, and no other setting is touched.
/// </summary>
public class FeeCapDescriptionMigrationRehearsalTests : IntegrationTestBase
{
    private const string FeeCapKey = "blockchain.ethereum.fee_cap_usd_per_transfer";

    protected override bool UseMigrations => true;

    static FeeCapDescriptionMigrationRehearsalTests() => RegisterAllModules();

    private async Task MigrateToAsync(string? target)
    {
        await using var ctx = CreateContext();
        await ctx.GetService<IMigrator>().MigrateAsync(target);
    }

    private async Task<List<SystemSetting>> ReadSettingsAsync()
    {
        await using var ctx = CreateContext();
        return await ctx.Set<SystemSetting>().AsNoTracking().OrderBy(s => s.Key).ToListAsync();
    }

    [Fact]
    public async Task Up_Down_Up_Changes_Only_The_Description_And_Keeps_The_Value_An_Admin_Set()
    {
        var all = Context.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith("_T229_FeeCapDescription", StringComparison.Ordinal));
        Assert.True(index > 0, "T229 migration not found in the assembly.");

        await using (var ctx = CreateContext())
        {
            await ctx.Set<SystemSetting>().Where(s => s.Key == FeeCapKey)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Value, "0.75"));
        }

        var current = await ReadSettingsAsync();
        await MigrateToAsync(all[index - 1]);
        var before = await ReadSettingsAsync();
        await MigrateToAsync(all[index]);
        var after = await ReadSettingsAsync();

        var oldText = before.Single(s => s.Key == FeeCapKey).Description!;
        var newText = after.Single(s => s.Key == FeeCapKey).Description!;
        Assert.Contains("iade beklemez", oldText);
        Assert.DoesNotContain("iade beklemez", newText);
        Assert.Contains("sweep, payout, iade ve soğuk aktarım gönderilmez, bekler", newText);
        Assert.Equal(newText, current.Single(s => s.Key == FeeCapKey).Description);

        Assert.Equal("0.75", before.Single(s => s.Key == FeeCapKey).Value);
        Assert.Equal("0.75", after.Single(s => s.Key == FeeCapKey).Value);

        static IEnumerable<(string, string?, bool, string?)> Others(IEnumerable<SystemSetting> rows) =>
            rows.Where(s => s.Key != FeeCapKey).Select(s => (s.Key, s.Value, s.IsConfigured, s.Description));
        Assert.Equal(Others(before), Others(after));
    }
}
