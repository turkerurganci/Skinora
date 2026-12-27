using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Unit.Settlement;

/// <summary>
/// T172g — the settlement settings over the seeded rows. The three trace
/// settings fall back to their defaults on 0, a negative, garbage or an
/// unconfigured row — never to "one sighting is enough" or "read every tick";
/// the settlement window keeps its 7-day floor.
/// </summary>
public sealed class SettlementSettingsProviderTests : IDisposable
{
    static SettlementSettingsProviderTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;

    public SettlementSettingsProviderTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task The_Seeded_Rows_Give_The_Defaults()
    {
        var settings = await new SettlementSettingsProvider(_db).GetAsync(CancellationToken.None);

        Assert.Equal(7, settings.SettlementDays);
        // T172r — 60 → 10 (owner decision, 2026-12-27).
        Assert.Equal(10, settings.UnprotectedSecondSightingMinutes);
        Assert.Equal(15, settings.TraceReadIntervalMinutes);
        Assert.Equal(48, settings.ProtectionOverdueHours);
    }

    [Theory]
    [InlineData(SettlementSettingsProvider.UnprotectedSecondSightingMinutesKey, 10)]
    [InlineData(SettlementSettingsProvider.TraceReadIntervalMinutesKey, 15)]
    [InlineData(SettlementSettingsProvider.ProtectionOverdueHoursKey, 48)]
    public async Task Zero_Negative_Garbage_And_Unconfigured_Fall_Back_To_The_Default(string key, int fallback)
    {
        foreach (var raw in new[] { "0", "-5", "abc", "", "1.5" })
        {
            await SetAsync(key, raw);
            Assert.Equal(fallback, Read(await new SettlementSettingsProvider(_db).GetAsync(CancellationToken.None), key));
        }

        await SetAsync(key, "90", configured: false);
        Assert.Equal(fallback, Read(await new SettlementSettingsProvider(_db).GetAsync(CancellationToken.None), key));
    }

    [Theory]
    [InlineData(SettlementSettingsProvider.UnprotectedSecondSightingMinutesKey)]
    [InlineData(SettlementSettingsProvider.TraceReadIntervalMinutesKey)]
    [InlineData(SettlementSettingsProvider.ProtectionOverdueHoursKey)]
    public async Task A_Positive_Value_Is_Taken(string key)
    {
        await SetAsync(key, "90");

        Assert.Equal(90, Read(await new SettlementSettingsProvider(_db).GetAsync(CancellationToken.None), key));
    }

    [Theory]
    [InlineData("6", 7)]
    [InlineData("0", 7)]
    [InlineData("7", 7)]
    [InlineData("8", 8)]
    [InlineData("10", 10)]
    public async Task The_Settlement_Window_Keeps_Its_Seven_Day_Floor(string raw, int expected)
    {
        await SetAsync(SettlementSettingsProvider.SettlementDaysKey, raw);

        Assert.Equal(expected, (await new SettlementSettingsProvider(_db).GetAsync(CancellationToken.None)).SettlementDays);
    }

    private static int Read(SettlementSettings settings, string key) => key switch
    {
        SettlementSettingsProvider.UnprotectedSecondSightingMinutesKey => settings.UnprotectedSecondSightingMinutes,
        SettlementSettingsProvider.TraceReadIntervalMinutesKey => settings.TraceReadIntervalMinutes,
        SettlementSettingsProvider.ProtectionOverdueHoursKey => settings.ProtectionOverdueHours,
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    private async Task SetAsync(string key, string value, bool configured = true)
    {
        var row = await _db.Set<SystemSetting>().SingleAsync(s => s.Key == key);
        row.Value = value;
        row.IsConfigured = configured;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }
}
