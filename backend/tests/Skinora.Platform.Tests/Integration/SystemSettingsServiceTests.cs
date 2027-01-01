using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Tests.Common;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Platform.Tests.Integration;

/// <summary>
/// EF-backed integration tests for <see cref="SystemSettingsService"/> (T41,
/// 07 §9.8–§9.9). Uses the shared <see cref="IntegrationTestBase"/> SQL Server
/// fixture so the audit-log INSERT round-trips through the production
/// <c>AppDbContext.EnforceAppendOnly</c> guard.
/// </summary>
public class SystemSettingsServiceTests : IntegrationTestBase
{
    static SystemSettingsServiceTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private User _admin = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _admin = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198555000041",
            SteamDisplayName = "T41Admin",
        };
        context.Set<User>().Add(_admin);
        await context.SaveChangesAsync();
    }

    private readonly StubPlatformWalletAddressProvider _walletAddresses = new();

    private SystemSettingsService CreateService(AppDbContext? ctx = null)
    {
        var dbContext = ctx ?? Context;
        var auditLogger = new AuditLogger(dbContext, TimeProvider.System);
        return new SystemSettingsService(
            dbContext,
            TimeProvider.System,
            auditLogger,
            NoOpSettingChangePropagator.Instance,
            _walletAddresses);
    }

    /// <summary>
    /// The platform's own wallet addresses have no SystemSetting row any more
    /// (05 §3.3, owner decision 2026-09-16). They still appear in the list so
    /// an operator can see what the deployment points at — sourced from
    /// configuration and marked not editable.
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task ListAsync_Surfaces_Env_Sourced_Addresses_From_Configuration_As_ReadOnly()
    {
        _walletAddresses.HotWalletAddress = "TMmY2ARUpirKFwuW8HMGDuEkBWZZjK44jE";
        _walletAddresses.ColdWalletAddress = "TGpQ6KteKAbJDu7zZuoRnUvUTxvjKG4tv5";
        var service = CreateService();

        var response = await service.ListAsync(CancellationToken.None);

        var hot = Assert.Single(
            response.Settings, s => s.Key == SystemSettingsCatalog.HotWalletAddressKey);
        Assert.Equal("TMmY2ARUpirKFwuW8HMGDuEkBWZZjK44jE", hot.Value);
        Assert.False(hot.IsEditable);

        var cold = Assert.Single(
            response.Settings, s => s.Key == SystemSettingsCatalog.ColdWalletAddressKey);
        Assert.Equal("TGpQ6KteKAbJDu7zZuoRnUvUTxvjKG4tv5", cold.Value);
        Assert.False(cold.IsEditable);

        // T148 — Ethereum's pair is listed the same way: read-only, from its
        // own variables (unset in this host, so null — never TRON's value).
        foreach (var key in new[]
                 {
                     SystemSettingsCatalog.EthereumHotWalletAddressKey,
                     SystemSettingsCatalog.EthereumColdWalletAddressKey,
                 })
        {
            var eth = Assert.Single(response.Settings, s => s.Key == key);
            Assert.Null(eth.Value);
            Assert.False(eth.IsEditable);
        }

        // Every other row stays editable — the flag is not a blanket.
        var envSourced = new[]
        {
            SystemSettingsCatalog.HotWalletAddressKey,
            SystemSettingsCatalog.ColdWalletAddressKey,
            SystemSettingsCatalog.EthereumHotWalletAddressKey,
            SystemSettingsCatalog.EthereumColdWalletAddressKey,
        };
        Assert.All(
            response.Settings.Where(s => !envSourced.Contains(s.Key)),
            s => Assert.True(s.IsEditable));

        // No DB row backs either one.
        Assert.False(await Context.Set<SystemSetting>()
            .AnyAsync(s => s.Key == SystemSettingsCatalog.HotWalletAddressKey
                || s.Key == SystemSettingsCatalog.ColdWalletAddressKey));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ListAsync_Reports_Unset_Env_Sourced_Address_As_Null()
    {
        var service = CreateService();

        var response = await service.ListAsync(CancellationToken.None);

        var hot = Assert.Single(
            response.Settings, s => s.Key == SystemSettingsCatalog.HotWalletAddressKey);
        Assert.Null(hot.Value);
        Assert.False(hot.IsEditable);
    }

    /// <summary>
    /// The whole point of moving these two out of the settings table: a
    /// MANAGE_SETTINGS admin could otherwise point sweeps or consolidation at
    /// an address of their choosing (#312's defect family).
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_Refuses_Env_Sourced_Address_And_Writes_Nothing()
    {
        _walletAddresses.HotWalletAddress = "TMmY2ARUpirKFwuW8HMGDuEkBWZZjK44jE";
        var service = CreateService();

        var outcome = await service.UpdateAsync(
            SystemSettingsCatalog.HotWalletAddressKey,
            new UpdateSettingRequest("TGkh6US9LiJc1iovkYoAfTZpCGZtfM6nY5"),
            _admin.Id,
            ipAddress: null,
            CancellationToken.None);

        var readOnly = Assert.IsType<UpdateSettingOutcome.ReadOnly>(outcome);
        Assert.Equal(SystemSettingsCatalog.HotWalletAddressKey, readOnly.Key);

        // Nothing persisted, nothing audited, and the configured value stands.
        await using var readCtx = CreateContext();
        Assert.False(await readCtx.Set<SystemSetting>()
            .AnyAsync(s => s.Key == SystemSettingsCatalog.HotWalletAddressKey));
        Assert.False(await readCtx.Set<AuditLog>()
            .AnyAsync(a => a.EntityId == SystemSettingsCatalog.HotWalletAddressKey));

        var response = await service.ListAsync(CancellationToken.None);
        var hot = Assert.Single(
            response.Settings, s => s.Key == SystemSettingsCatalog.HotWalletAddressKey);
        Assert.Equal("TMmY2ARUpirKFwuW8HMGDuEkBWZZjK44jE", hot.Value);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task ListAsync_Returns_Catalog_Entries_Mapped_To_Seed_Values()
    {
        var service = CreateService();

        var response = await service.ListAsync(CancellationToken.None);

        Assert.Equal(SystemSettingsCatalog.All.Count, response.Settings.Count);

        var commission = Assert.Single(response.Settings, s => s.Key == "commission_rate");
        Assert.Equal("0.02", commission.Value);
        Assert.Equal("commission", commission.Category);
        Assert.Equal("number", commission.ValueType);
        Assert.False(string.IsNullOrEmpty(commission.Label));
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_Configured_Setting_Updates_Value_And_Writes_Audit()
    {
        var service = CreateService();

        var outcome = await service.UpdateAsync(
            "commission_rate",
            new UpdateSettingRequest("0.03"),
            _admin.Id,
            ipAddress: "10.0.0.1",
            CancellationToken.None);

        var success = Assert.IsType<UpdateSettingOutcome.Success>(outcome);
        Assert.Equal("0.03", success.Response.Value);

        await using var readCtx = CreateContext();
        var setting = await readCtx.Set<SystemSetting>()
            .FirstAsync(s => s.Key == "commission_rate");
        Assert.Equal("0.03", setting.Value);
        Assert.True(setting.IsConfigured);
        Assert.Equal(_admin.Id, setting.UpdatedByAdminId);

        var audit = await readCtx.Set<AuditLog>()
            .Where(a => a.EntityType == nameof(SystemSetting) && a.EntityId == "commission_rate")
            .OrderByDescending(a => a.Id)
            .FirstAsync();
        Assert.Equal(AuditAction.SYSTEM_SETTING_CHANGED, audit.Action);
        Assert.Equal(ActorType.ADMIN, audit.ActorType);
        Assert.Equal(_admin.Id, audit.ActorId);
        Assert.Equal("10.0.0.1", audit.IpAddress);
        Assert.Contains("0.02", audit.OldValue);
        Assert.Contains("0.03", audit.NewValue);
    }

    /// <summary>
    /// T172m (backlog <c>SettingAuditEntityIdTooShort</c>) — the two 51-character
    /// keys could not be saved from the admin panel: the audit row's EntityId
    /// was 50 characters and SQL Server refused the INSERT ("String or binary
    /// data would be truncated"; T172 rehearsal 491 — the fuel floor was then
    /// changed by SQL, without an audit row). This is the admin panel's own
    /// write path (PUT /admin/settings/:key → UpdateAsync) on SQL Server, which
    /// enforces the column length (the SQLite endpoint tests do not).
    /// </summary>
    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("blockchain.ethereum.fuel_wallet_eth_balance_minimum", "0.005")]
    [InlineData("blockchain.ethereum.deposit_refund_daily_limit_usdt", "120")]
    public async Task UpdateAsync_Key_Longer_Than_50_Saves_And_Writes_Audit(string key, string value)
    {
        Assert.True(key.Length > 50);
        var service = CreateService();

        var outcome = await service.UpdateAsync(
            key, new UpdateSettingRequest(value), _admin.Id, ipAddress: "10.0.0.2", CancellationToken.None);

        var success = Assert.IsType<UpdateSettingOutcome.Success>(outcome);
        Assert.Equal(value, success.Response.Value);

        await using var readCtx = CreateContext();
        var setting = await readCtx.Set<SystemSetting>().FirstAsync(s => s.Key == key);
        Assert.Equal(value, setting.Value);
        var audit = await readCtx.Set<AuditLog>()
            .Where(a => a.EntityType == nameof(SystemSetting) && a.EntityId == key)
            .SingleAsync();
        Assert.Equal(AuditAction.SYSTEM_SETTING_CHANGED, audit.Action);
        Assert.Equal(_admin.Id, audit.ActorId);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_Unconfigured_Setting_Hydrates_And_Marks_Configured()
    {
        var service = CreateService();

        var outcome = await service.UpdateAsync(
            "accept_timeout_minutes",
            new UpdateSettingRequest("60"),
            _admin.Id,
            ipAddress: null,
            CancellationToken.None);

        Assert.IsType<UpdateSettingOutcome.Success>(outcome);

        await using var readCtx = CreateContext();
        var setting = await readCtx.Set<SystemSetting>()
            .FirstAsync(s => s.Key == "accept_timeout_minutes");
        Assert.Equal("60", setting.Value);
        Assert.True(setting.IsConfigured);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_Unknown_Key_Returns_NotFound()
    {
        var service = CreateService();

        var outcome = await service.UpdateAsync(
            "made_up_setting",
            new UpdateSettingRequest("1"),
            _admin.Id,
            ipAddress: null,
            CancellationToken.None);

        Assert.IsType<UpdateSettingOutcome.NotFound>(outcome);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_BadType_Returns_ValidationFailed_And_No_Audit_Written()
    {
        var service = CreateService();

        var outcome = await service.UpdateAsync(
            "commission_rate",
            new UpdateSettingRequest("not-a-decimal"),
            _admin.Id,
            ipAddress: null,
            CancellationToken.None);

        var failed = Assert.IsType<UpdateSettingOutcome.ValidationFailed>(outcome);
        Assert.Contains("decimal", failed.Message);

        await using var readCtx = CreateContext();
        var auditCount = await readCtx.Set<AuditLog>()
            .CountAsync(a => a.EntityId == "commission_rate");
        Assert.Equal(0, auditCount);
        var commission = await readCtx.Set<SystemSetting>()
            .FirstAsync(s => s.Key == "commission_rate");
        Assert.Equal("0.02", commission.Value);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_OutOfRange_Ratio_Returns_ValidationFailed()
    {
        var service = CreateService();

        var outcome = await service.UpdateAsync(
            "commission_rate",
            new UpdateSettingRequest("1.5"),
            _admin.Id,
            ipAddress: null,
            CancellationToken.None);

        var failed = Assert.IsType<UpdateSettingOutcome.ValidationFailed>(outcome);
        Assert.Contains("commission_rate", failed.Message);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_CrossKey_Violation_Returns_ValidationFailed()
    {
        var service = CreateService();

        // Hydrate min + default first, then attempt to set max BELOW min.
        await service.UpdateAsync("payment_timeout_min_minutes",
            new UpdateSettingRequest("30"), _admin.Id, null, CancellationToken.None);
        await service.UpdateAsync("payment_timeout_default_minutes",
            new UpdateSettingRequest("45"), _admin.Id, null, CancellationToken.None);
        await service.UpdateAsync("payment_timeout_max_minutes",
            new UpdateSettingRequest("60"), _admin.Id, null, CancellationToken.None);

        // Now attempt to push min above max.
        var outcome = await service.UpdateAsync(
            "payment_timeout_min_minutes",
            new UpdateSettingRequest("90"),
            _admin.Id,
            ipAddress: null,
            CancellationToken.None);

        var failed = Assert.IsType<UpdateSettingOutcome.ValidationFailed>(outcome);
        Assert.Contains("payment_timeout_min_minutes", failed.Message);
    }

    // ---- WP14 — cron-schedule keys + settings-change propagation ----

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_Cron_Key_Invalid_Returns_ValidationFailed_And_Does_Not_Save()
    {
        var service = CreateService();

        var outcome = await service.UpdateAsync(
            "reconciliation.schedule_cron",
            new UpdateSettingRequest("not a cron"),
            _admin.Id,
            ipAddress: null,
            CancellationToken.None);

        var failed = Assert.IsType<UpdateSettingOutcome.ValidationFailed>(outcome);
        Assert.Contains("reconciliation.schedule_cron", failed.Message);

        await using var readCtx = CreateContext();
        var setting = await readCtx.Set<SystemSetting>()
            .FirstAsync(s => s.Key == "reconciliation.schedule_cron");
        Assert.Equal("0 3 * * *", setting.Value); // unchanged seed default
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_Cron_Key_Valid_Saves_And_Invokes_Propagator_With_New_Value()
    {
        var spy = new SpyPropagator();
        var service = new SystemSettingsService(
            Context, TimeProvider.System, new AuditLogger(Context, TimeProvider.System), spy, new StubPlatformWalletAddressProvider());

        var outcome = await service.UpdateAsync(
            "reconciliation.schedule_cron",
            new UpdateSettingRequest("0 4 * * *"),
            _admin.Id,
            ipAddress: null,
            CancellationToken.None);

        Assert.IsType<UpdateSettingOutcome.Success>(outcome);

        var call = Assert.Single(spy.Calls);
        Assert.Equal("reconciliation.schedule_cron", call.Key);
        Assert.Equal("0 4 * * *", call.Value);

        await using var readCtx = CreateContext();
        var setting = await readCtx.Set<SystemSetting>()
            .FirstAsync(s => s.Key == "reconciliation.schedule_cron");
        Assert.Equal("0 4 * * *", setting.Value);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_Invalid_Value_Does_Not_Invoke_Propagator()
    {
        // Propagation must run only after a committed write — a rejected value
        // never reaches the side-effect hook.
        var spy = new SpyPropagator();
        var service = new SystemSettingsService(
            Context, TimeProvider.System, new AuditLogger(Context, TimeProvider.System), spy, new StubPlatformWalletAddressProvider());

        await service.UpdateAsync(
            "commission_rate",
            new UpdateSettingRequest("not-a-decimal"),
            _admin.Id,
            ipAddress: null,
            CancellationToken.None);

        Assert.Empty(spy.Calls);
    }

    /// <summary>T229 — another admin saves the setting between this update's read and write.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task UpdateAsync_Beside_Another_Admins_Save_Reports_It_And_Writes_Nothing()
    {
        const string key = "platform.maintenance.message";
        await using var late = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(ConnectionString)
            .AddInterceptors(new BeforeFirstSave(() => CreateService().UpdateAsync(
                key, new UpdateSettingRequest("first"), _admin.Id, null, CancellationToken.None)))
            .Options);

        var outcome = await CreateService(late).UpdateAsync(
            key, new UpdateSettingRequest("second"), _admin.Id, null, CancellationToken.None);

        Assert.Equal(new UpdateSettingOutcome.ChangedConcurrently(key), outcome);
        await using var check = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options);
        Assert.Equal("first", (await check.Set<SystemSetting>().SingleAsync(s => s.Key == key)).Value);
        Assert.Equal(1, await check.Set<AuditLog>().CountAsync(a => a.EntityId == key));
    }

    private sealed class BeforeFirstSave(Func<Task> step) : SaveChangesInterceptor
    {
        private Func<Task>? _step = step;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _step, null) is { } once) await once();
            return result;
        }
    }

    private sealed class SpyPropagator : ISettingChangePropagator
    {
        public List<(string Key, string Value)> Calls { get; } = new();

        public Task PropagateAsync(string key, string value, CancellationToken cancellationToken)
        {
            Calls.Add((key, value));
            return Task.CompletedTask;
        }
    }
}
