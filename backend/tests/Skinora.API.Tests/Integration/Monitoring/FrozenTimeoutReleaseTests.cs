using System.Data.Common;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.BackgroundJobs.Timeouts;
using Skinora.API.Monitoring;
using Skinora.API.Services;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Realtime.Application;
using Skinora.Realtime.Application.Contracts;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>
/// T225 (⚠ PARA) — donmuş süre, onu donduran hiçbir kaynak kalmayınca
/// kendiliğinden yürür (02 §3.3, 05 §4.4). Gerçek dondurma servisi, gerçek
/// bakım servisi ve gerçek SQL Server; yalnız sağlık cevapları, saat ve
/// Hangfire taklit. Her yoklama üretimdeki gibi kendi context'iyle koşar;
/// "yeniden başlatma" bellekteki durumun sıfırlanmasıdır.
/// </summary>
public partial class FrozenTimeoutReleaseTests : IntegrationTestBase
{
    static FrozenTimeoutReleaseTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private const int Threshold = 3;
    private const string Wallet = "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567";
    private static readonly TimeSpan Remaining = TimeSpan.FromMinutes(45);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeHealth _health = new();
    private readonly RecordingOutbox _outbox = new();
    private readonly FakeScheduler _scheduler = new();
    private PlatformHealthMonitorState _state = new();
    private User _user = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _user = new User { Id = Guid.NewGuid(), SteamId = "76561198900000225", SteamDisplayName = "User" };
        context.Set<User>().Add(_user);
        await context.SaveChangesAsync();
    }

    // ==================== Yol 1 — kesinti sürerken yeniden başlatma ====================

    [Theory]
    [InlineData(PlatformComponents.Steam)]
    [InlineData(PlatformComponents.BlockchainTron)]
    [InlineData(PlatformComponents.BlockchainEthereum)]
    public async Task Restart_During_An_Outage_Releases_On_The_First_Healthy_Probe(string component)
    {
        var transaction = await AddTransactionForAsync(component);
        await EnterOutageAsync(component);
        Assert.NotNull((await ReadAsync(transaction)).TimeoutFrozenAt);

        RestartBackend();
        _health.Set(component, true);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await ProbeAsync();

        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    // ==================== Yol 2 — çözme / dondurma hatası ====================

    [Fact]
    public async Task Failed_Release_Query_Is_Retried_On_The_Next_Probe()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.Steam);

        _health.Set(PlatformComponents.Steam, true);
        var fault = new FailOnce(IsReleaseQuery);
        await ProbeAsync(interceptor: fault);
        Assert.True(fault.Fired);
        Assert.NotNull((await ReadAsync(transaction)).TimeoutFrozenAt);
        // Uyarı yine gider ve çözmenin yapılamadığını söyler.
        Assert.Equal("RECOVERED", _outbox.Alerts[^1].Status);
        Assert.Contains("\"timeoutsAffected\":null", (await OutageAuditsAsync())[^1].NewValue);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    [Fact]
    public async Task Failed_Job_Scheduling_During_Release_Is_Retried_And_Leaves_No_Half_Release()
    {
        var first = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        var second = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        var frozenDeadline = (await ReadAsync(first)).PaymentDeadline;

        _health.Set(PlatformComponents.BlockchainTron, true);
        _scheduler.FailOnCall = 2;
        await ProbeAsync();

        // Yarım çözme yok: ikisi de bütünüyle donmuş kalır.
        foreach (var transaction in new[] { first, second })
        {
            var row = await ReadAsync(transaction);
            Assert.NotNull(row.TimeoutFrozenAt);
            Assert.Equal(frozenDeadline, row.PaymentDeadline);
            Assert.Null(row.PaymentTimeoutJobId);
        }

        _clock.Advance(TimeSpan.FromMinutes(1));
        await ProbeAsync();
        await AssertRunningAsync(first, NowUtc + Remaining);
        await AssertRunningAsync(second, NowUtc + Remaining);
    }

    [Fact]
    public async Task Failed_Freeze_Is_Retried_While_The_Outage_Lasts()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        _health.Set(PlatformComponents.Steam, false);
        await ProbeAsync();
        await ProbeAsync();
        var fault = new FailOnce(IsFreezeQuery);
        await ProbeAsync(interceptor: fault);
        Assert.True(fault.Fired);
        Assert.Null((await ReadAsync(transaction)).TimeoutFrozenAt);

        await ProbeAsync();
        Assert.Equal(TimeoutFreezeReason.STEAM_OUTAGE, (await ReadAsync(transaction)).TimeoutFreezeReason);
        // Yineleme ikinci bir uyarı üretmez.
        Assert.Single(_outbox.Alerts);

        // Başarıdan sonra yineleme durur.
        var counter = new CommandCounter();
        await ProbeAsync(interceptor: counter);
        Assert.DoesNotContain(counter.Commands, IsFreezeQuery);
    }

    [Fact]
    public async Task Lost_Degraded_Alert_Followed_By_Recovery_Does_Not_Leave_Clocks_Stopped()
    {
        // Dondurma yazıldı, uyarı yazılamadı: geçiş geri alınır. Sonraki
        // yoklama sağlamsa "düzeldi" geçişi hiç oluşmaz.
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        _health.Set(PlatformComponents.Steam, false);
        await ProbeAsync();
        await ProbeAsync();
        var fault = new FailOnce(sql => sql.Contains("INSERT INTO [AuditLogs]", StringComparison.Ordinal));
        await ProbeAsync(interceptor: fault);
        Assert.True(fault.Fired);
        Assert.NotNull((await ReadAsync(transaction)).TimeoutFrozenAt);
        Assert.False(_state.IsInOutage(PlatformComponents.Steam));

        _health.Set(PlatformComponents.Steam, true);
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    // ==================== Yol 3 — bakım türü değişimi ====================

    [Theory]
    [InlineData("PLANNED_MAINTENANCE")]
    [InlineData("BLOCKCHAIN_DEGRADATION")]
    public async Task Maintenance_Type_Change_Releases_What_The_New_Type_Does_Not_Cover(string newType)
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");
        Assert.Equal(TimeoutFreezeReason.MAINTENANCE, (await ReadAsync(transaction)).TimeoutFreezeReason);

        await OpenMaintenanceAsync(newType);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await ProbeAsync();

        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    [Fact]
    public async Task Maintenance_Type_Change_From_Steam_Outage_Releases_Steam_Rows()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await OpenMaintenanceAsync("STEAM_OUTAGE");
        await OpenMaintenanceAsync("BLOCKCHAIN_DEGRADATION");
        await ProbeAsync();

        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    [Fact]
    public async Task Maintenance_Type_Change_Keeps_Rows_The_New_Type_Covers_Frozen_With_Their_Remainder()
    {
        var steamBound = await AddTransactionForAsync(PlatformComponents.Steam);
        var payment = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");
        var frozenAt = (await ReadAsync(steamBound)).TimeoutFrozenAt;

        _clock.Advance(TimeSpan.FromMinutes(10));
        await OpenMaintenanceAsync("STEAM_OUTAGE");
        await ProbeAsync();

        // Yeni tür ödeme adımını kapsamaz → yürür; Steam aşaması yeni nedenle donmuş kalır.
        await AssertRunningAsync(payment, NowUtc + Remaining);
        var row = await ReadAsync(steamBound);
        Assert.Equal(TimeoutFreezeReason.STEAM_OUTAGE, row.TimeoutFreezeReason);
        Assert.Equal(frozenAt, row.TimeoutFrozenAt);
        Assert.Equal((int)Remaining.TotalSeconds, row.TimeoutRemainingSeconds);

        await CloseMaintenanceAsync();
        await AssertRunningAsync(steamBound, NowUtc + Remaining);
    }

    // ==================== Bozulmaması gerekenler ====================

    [Theory]
    [InlineData("STEAM_OUTAGE", PlatformComponents.Steam)]
    [InlineData("BLOCKCHAIN_DEGRADATION", PlatformComponents.BlockchainTron)]
    [InlineData("BLOCKCHAIN_DEGRADATION", PlatformComponents.BlockchainEthereum)]
    [InlineData("PLATFORM_MAINTENANCE", PlatformComponents.Steam)]
    public async Task Open_Maintenance_Holds_Its_Rows_While_The_Component_Is_Healthy(string type, string component)
    {
        var transaction = await AddTransactionForAsync(component);
        await OpenMaintenanceAsync(type);

        await ProbeAsync();
        RestartBackend();
        await ProbeAsync();
        Assert.NotNull((await ReadAsync(transaction)).TimeoutFrozenAt);

        // Gerçek bir kesinti gelip geçse de bakım sürüyor.
        await EnterOutageAsync(component);
        _health.Set(component, true);
        await ProbeAsync();
        Assert.Equal("RECOVERED", _outbox.Alerts[^1].Status);
        await ProbeAsync();

        var row = await ReadAsync(transaction);
        Assert.NotNull(row.TimeoutFrozenAt);
        Assert.Equal((int)Remaining.TotalSeconds, row.TimeoutRemainingSeconds);
        Assert.Empty(await ReleaseAuditsAsync());
    }

    [Fact]
    public async Task Outage_Ending_Inside_Platform_Maintenance_Hands_The_Row_To_The_Maintenance()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.Steam);
        await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");

        _health.Set(PlatformComponents.Steam, true);
        await ProbeAsync();

        var row = await ReadAsync(transaction);
        Assert.NotNull(row.TimeoutFrozenAt);
        Assert.Equal(TimeoutFreezeReason.MAINTENANCE, row.TimeoutFreezeReason);

        _clock.Advance(TimeSpan.FromMinutes(5));
        await CloseMaintenanceAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    [Fact]
    public async Task Maintenance_Ending_By_Type_Change_Leaves_Rows_Of_A_Running_Outage_Frozen()
    {
        var steamBound = await AddTransactionForAsync(PlatformComponents.Steam);
        var tron = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        var ethereum = await AddTransactionForAsync(PlatformComponents.BlockchainEthereum);
        await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");
        await EnterOutageAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.BlockchainEthereum);

        await OpenMaintenanceAsync("PLANNED_MAINTENANCE");
        await ProbeAsync();

        Assert.Equal(TimeoutFreezeReason.STEAM_OUTAGE, (await ReadAsync(steamBound)).TimeoutFreezeReason);
        Assert.Equal(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, (await ReadAsync(ethereum)).TimeoutFreezeReason);
        await AssertRunningAsync(tron, NowUtc + Remaining);
    }

    [Theory]
    [InlineData("STEAM_OUTAGE")]
    [InlineData("PLATFORM_MAINTENANCE")]
    public async Task Maintenance_Opened_During_The_Release_Still_Freezes_The_Row(string type)
    {
        // Yönetici bakımı, yoklama ayarı okuduktan sonra ve satırı çözmeden
        // önce açar: yöneticinin toplu dondurması satırı "zaten donmuş" görüp atlar.
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.Steam);
        RestartBackend();
        _health.Set(PlatformComponents.Steam, true);

        var opened = false;
        await ProbeAsync(beforeRelease: async () =>
        {
            opened = true;
            await OpenMaintenanceAsync(type);
        });

        Assert.True(opened);
        var row = await ReadAsync(transaction);
        Assert.NotNull(row.TimeoutFrozenAt);
        Assert.Equal((int)Remaining.TotalSeconds, row.TimeoutRemainingSeconds);
    }

    [Fact]
    public async Task Emergency_Hold_Is_Never_Touched()
    {
        var held = await AddTransactionForAsync(PlatformComponents.Steam, t =>
        {
            t.IsOnHold = true;
            t.EmergencyHoldAt = NowUtc;
            t.EmergencyHoldReason = "test";
            t.EmergencyHoldByAdminId = _user.Id;
            t.TimeoutFrozenAt = NowUtc;
            t.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD;
            t.TimeoutRemainingSeconds = 1234;
        });
        var released = await AddTransactionForAsync(PlatformComponents.Steam);
        var before = await ReadAsync(held);

        await EnterOutageAsync(PlatformComponents.Steam);
        RestartBackend();
        _health.Set(PlatformComponents.Steam, true);
        await ProbeAsync();
        await ProbeAsync();

        await AssertRunningAsync(released, NowUtc + Remaining);
        Assert.Equal(before.RowVersion, (await ReadAsync(held)).RowVersion);
    }

    [Fact]
    public async Task Unconfigured_Component_Does_Not_Count_As_Healthy()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainEthereum);
        await EnterOutageAsync(PlatformComponents.BlockchainEthereum);
        RestartBackend();
        _health.Set(PlatformComponents.BlockchainEthereum, null);

        await ProbeAsync();
        await ProbeAsync();

        Assert.NotNull((await ReadAsync(transaction)).TimeoutFrozenAt);
    }

    [Fact]
    public async Task A_Failed_Probe_Below_The_Threshold_Neither_Ends_Nor_Starts_An_Outage()
    {
        var frozen = await AddTransactionForAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.Steam);
        RestartBackend();
        var running = await AddTransactionForAsync(PlatformComponents.Steam);

        // Yeniden başlatmadan sonra eşiğin altında: bellekte "kesinti" yok, sağlam cevap da yok.
        await ProbeAsync();
        Assert.False(_state.IsInOutage(PlatformComponents.Steam));
        Assert.NotNull((await ReadAsync(frozen)).TimeoutFrozenAt);
        Assert.Null((await ReadAsync(running)).TimeoutFrozenAt);
    }

    [Theory]
    [InlineData(PlatformComponents.BlockchainTron, PlatformComponents.BlockchainEthereum)]
    [InlineData(PlatformComponents.BlockchainEthereum, PlatformComponents.BlockchainTron)]
    public async Task One_Network_Recovering_Does_Not_Release_The_Other(string recovering, string stillDown)
    {
        var recovered = await AddTransactionForAsync(recovering);
        var waiting = await AddTransactionForAsync(stillDown);
        _health.Set(recovering, false);
        await EnterOutageAsync(stillDown);

        RestartBackend();
        _health.Set(recovering, true);
        await ProbeAsync();
        await ProbeAsync();

        await AssertRunningAsync(recovered, NowUtc + Remaining);
        Assert.NotNull((await ReadAsync(waiting)).TimeoutFrozenAt);
    }

    [Fact]
    public async Task Release_After_A_Long_Restart_Gives_The_Frozen_Remainder_Once()
    {
        var frozen = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        var running = await AddTransactionForAsync(PlatformComponents.Steam);
        var runningDeadline = (await ReadAsync(running)).SellerConfirmDeadline!.Value;
        await StampHeartbeatAsync();

        // Backend 20 dakika kapalı kalır; açılışta önce kurtarma, sonra yoklama koşar.
        var downtime = TimeSpan.FromMinutes(20);
        _clock.Advance(downtime);
        RestartBackend();
        Assert.Equal(1, await RunRestartRecoveryAsync());
        _clock.Advance(TimeSpan.FromMinutes(1));
        _health.Set(PlatformComponents.BlockchainTron, true);
        await ProbeAsync();

        var releasedDeadline = NowUtc + Remaining;
        await AssertRunningAsync(frozen, releasedDeadline);
        Assert.Equal(Remaining, _scheduler.LastPaymentDelay);

        // Sonraki yoklamalar ve kısa bir yeniden başlatma süreyi yeniden uzatmaz.
        for (var i = 0; i < 3; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(10));
            await ProbeAsync();
        }
        await StampHeartbeatAsync();
        RestartBackend();
        await RunRestartRecoveryAsync();
        await ProbeAsync();

        await AssertRunningAsync(frozen, releasedDeadline);
        Assert.Equal(runningDeadline + downtime, (await ReadAsync(running)).SellerConfirmDeadline);
    }

    /// <summary>
    /// T226 — açılıştaki telafi hata verip beklerken yoklama ne çözer ne dondurur:
    /// çözseydi telafi, saklı süreyle kurulan sona kesintiyi bir kez daha eklerdi.
    /// </summary>
    [Fact]
    public async Task Release_Waits_For_A_Recovery_That_Failed_And_The_Outage_Is_Given_Back_Once()
    {
        var frozen = await AddTransactionForAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.Steam);
        await StampHeartbeatAsync();
        _clock.Advance(TimeSpan.FromMinutes(20));
        RestartBackend();
        _health.Set(PlatformComponents.Steam, true);

        _recovery.IsPending = true;
        await ProbeAsync();
        Assert.NotNull((await ReadAsync(frozen)).TimeoutFrozenAt);

        Assert.Equal(0, await RunRestartRecoveryAsync());
        _recovery.IsPending = false;
        await ProbeAsync();
        await AssertRunningAsync(frozen, NowUtc + Remaining);
    }

    [Fact]
    public async Task Two_Probes_At_Once_Release_Once()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        RestartBackend();
        _health.Set(PlatformComponents.BlockchainTron, true);

        // İkisi de donmuş satırı okuduktan sonra yazmaya başlar.
        var meeting = new MeetAfter(IsReleaseQuery, parties: 2);
        await Task.WhenAll(
            Task.Run(() => ProbeAsync(interceptor: meeting)),
            Task.Run(() => ProbeAsync(interceptor: meeting)));

        Assert.True(meeting.Met);
        await AssertRunningAsync(transaction, NowUtc + Remaining);
        Assert.Single(await ReleaseAuditsAsync());

        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
        Assert.Single(await ReleaseAuditsAsync());
    }

    [Fact]
    public async Task Release_Writes_One_Audit_Row_And_No_Admin_Alert()
    {
        await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        var alerts = _outbox.Alerts.Count;
        RestartBackend();
        _health.Set(PlatformComponents.BlockchainTron, true);

        for (var i = 0; i < 4; i++) await ProbeAsync();

        Assert.Equal(alerts, _outbox.Alerts.Count);
        var audit = Assert.Single(await ReleaseAuditsAsync());
        Assert.Equal(ActorType.SYSTEM, audit.ActorType);
        Assert.Equal("BLOCKCHAIN_DEGRADATION:TRON", audit.EntityId);
        using var envelope = JsonDocument.Parse(audit.NewValue!);
        Assert.Equal(2, envelope.RootElement.GetProperty("releasedCount").GetInt32());
    }

    [Fact]
    public async Task Release_That_Cannot_Be_Audited_Is_Rolled_Back_And_Retried()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.Steam);
        RestartBackend();
        _health.Set(PlatformComponents.Steam, true);

        var fault = new FailOnce(sql => sql.Contains("INSERT INTO [AuditLogs]", StringComparison.Ordinal));
        await ProbeAsync(interceptor: fault);
        Assert.True(fault.Fired);
        Assert.NotNull((await ReadAsync(transaction)).TimeoutFrozenAt);

        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
        Assert.Single(await ReleaseAuditsAsync());
    }

    [Fact]
    public async Task Recovery_Edge_Is_Recorded_Once_In_The_Outage_Audit()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.Steam);
        _health.Set(PlatformComponents.Steam, true);
        await ProbeAsync();

        await AssertRunningAsync(transaction, NowUtc + Remaining);
        Assert.Contains("\"timeoutsAffected\":1", (await OutageAuditsAsync())[^1].NewValue);
        Assert.Empty(await ReleaseAuditsAsync());
    }

    [Fact]
    public async Task Probe_Without_Frozen_Rows_Costs_One_Query()
    {
        await AddTransactionForAsync(PlatformComponents.Steam);
        await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await ProbeAsync();

        var counter = new CommandCounter();
        await ProbeAsync(interceptor: counter);

        Assert.Single(counter.Commands);
        Assert.Empty(await ReleaseAuditsAsync());
        Assert.Empty(_outbox.Alerts);
    }

    // ==================== Kurulum ====================

    private DateTime NowUtc => _clock.GetUtcNow().UtcDateTime;

    private void RestartBackend() => _state = new PlatformHealthMonitorState();

    private async Task EnterOutageAsync(string component)
    {
        _health.Set(component, false);
        for (var i = 0; i < Threshold; i++) await ProbeAsync();
        Assert.True(_state.IsInOutage(component));
    }

    private readonly RestartRecoveryGate _recovery = new();

    private async Task ProbeAsync(IInterceptor? interceptor = null, Func<Task>? beforeRelease = null)
    {
        await using var db = OpenContext(interceptor);
        ITimeoutFreezeService freeze = BuildFreeze(db);
        if (beforeRelease is not null) freeze = new BeforeRelease(freeze, beforeRelease);
        await new PlatformHealthProbeJob(
            _health, _state, _outbox, new AuditLogger(db, _clock), freeze, db, _clock,
            Options.Create(new HealthProbeOptions { FailureThreshold = Threshold }),
            NullLogger<PlatformHealthProbeJob>.Instance, _recovery).ProbeAsync();
    }

    private TimeoutFreezeService BuildFreeze(AppDbContext db) =>
        new(db, _scheduler, new TimeoutSchedulingService(db, _scheduler, _clock), _clock);

    private FrozenTimeoutReconciler BuildReconciler(AppDbContext db) =>
        new(db, BuildFreeze(db), new AuditLogger(db, _clock), _state, NullLogger.Instance, isProbed: _isProbed);

    /// <summary>T226 — hangi bileşen için yoklama cevabı beklenir; üretimde yapılandırılmış olanlar.</summary>
    private Func<string, bool> _isProbed = _ => false;

    private AppDbContext OpenContext(IInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString);
        if (interceptor is not null) options.AddInterceptors(interceptor);
        return new AppDbContext(options.Options);
    }

    private async Task<MaintenanceOperationStatus> OpenMaintenanceAsync(string type, IInterceptor? interceptor = null)
    {
        var status = MaintenanceOperationStatus.Ok;
        await WithMaintenanceServiceAsync(async s => status = (await s.FreezeAsync(
            _user.Id, new MaintenanceFreezeRequest(type, null, null), null, CancellationToken.None)).Status, interceptor);
        return status;
    }

    private async Task<MaintenanceOperationStatus> CloseMaintenanceAsync(IInterceptor? interceptor = null)
    {
        var status = MaintenanceOperationStatus.Ok;
        await WithMaintenanceServiceAsync(
            async s => status = (await s.ResumeAsync(_user.Id, null, CancellationToken.None)).Status, interceptor);
        return status;
    }

    private async Task WithMaintenanceServiceAsync(
        Func<AdminMaintenanceService, Task> action, IInterceptor? interceptor = null)
    {
        await using var db = OpenContext(interceptor);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        await action(new AdminMaintenanceService(
            db, BuildFreeze(db), BuildReconciler(db), new AuditLogger(db, _clock), cache, new AdminMaintenanceEndpointTests.CapturingRealtimePublisher(), new NoPublicState(), _recovery));
    }

    private async Task<int> RunRestartRecoveryAsync()
    {
        await using var db = OpenContext();
        var recovery = new RestartRecoveryService(
            db, new TimeoutSchedulingService(db, _scheduler, _clock), new AuditLogger(db, _clock), _clock,
            Options.Create(new TimeoutSchedulingOptions { RecoveryThresholdSeconds = 60 }),
            NullLogger<RestartRecoveryService>.Instance);
        return (await recovery.RunAsync(CancellationToken.None)).ExtendedTransactionCount;
    }

    private async Task StampHeartbeatAsync()
    {
        await using var db = OpenContext();
        var heartbeat = await db.Set<SystemHeartbeat>().SingleAsync(h => h.Id == SeedConstants.SystemHeartbeatId);
        heartbeat.LastHeartbeat = NowUtc;
        await db.SaveChangesAsync();
    }

    /// <summary>Bileşenin dondurduğu aşamada, 45 dakikası kalmış bir işlem.</summary>
    private async Task<Guid> AddTransactionForAsync(string component, Action<Transaction>? adjust = null)
    {
        var isPayment = PlatformComponents.TryGetNetwork(component, out var network);
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = isPayment ? TransactionStatus.SELLER_CONFIRMED : TransactionStatus.ACCEPTED,
            Network = isPayment ? network : BlockchainNetwork.TRON,
            SellerId = _user.Id,
            BuyerId = _user.Id,
            BuyerRefundAddress = Wallet,
            SellerPayoutAddress = Wallet,
            BuyerIdentificationMethod = BuyerIdentificationMethod.OPEN_LINK,
            InviteToken = "tok-" + Guid.NewGuid().ToString("N")[..12],
            ItemAssetId = Guid.NewGuid().ToString("N")[..16],
            ItemClassId = "class",
            ItemName = "AK-47 | Redline",
            StablecoinType = StablecoinType.USDT,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            PaymentTimeoutMinutes = 1440,
            SellerConfirmDeadline = isPayment ? null : NowUtc + Remaining,
            PaymentDeadline = isPayment ? NowUtc + Remaining : null,
            PaymentTimeoutJobId = isPayment ? "initial-payment-job" : null,
        };
        adjust?.Invoke(transaction);
        await using var db = OpenContext();
        db.Set<Transaction>().Add(transaction);
        await db.SaveChangesAsync();
        return transaction.Id;
    }

    private async Task<Transaction> ReadAsync(Guid id)
    {
        await using var db = OpenContext();
        return await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id);
    }

    private async Task AssertRunningAsync(Guid id, DateTime deadline)
    {
        var row = await ReadAsync(id);
        Assert.Null(row.TimeoutFrozenAt);
        Assert.Null(row.TimeoutFreezeReason);
        Assert.Null(row.TimeoutRemainingSeconds);
        if (row.Status == TransactionStatus.SELLER_CONFIRMED)
        {
            Assert.Equal(deadline, row.PaymentDeadline);
            // Süreyi bitirecek iş yeniden kurulmuş olmalı.
            Assert.NotNull(row.PaymentTimeoutJobId);
        }
        else
        {
            Assert.Equal(deadline, row.SellerConfirmDeadline);
        }
    }

    private async Task<List<AuditLog>> OutageAuditsAsync() =>
        await AuditsAsync(a => a.Action == AuditAction.PLATFORM_OUTAGE_DETECTED);

    private async Task<List<AuditLog>> ReleaseAuditsAsync() =>
        await AuditsAsync(a => a.Action == AuditAction.TIMEOUT_AUTO_EXTENDED && a.EntityType == "TimeoutFreeze");

    private async Task<List<AuditLog>> AuditsAsync(Expression<Func<AuditLog, bool>> filter)
    {
        await using var db = OpenContext();
        return await db.Set<AuditLog>().AsNoTracking().Where(filter).OrderBy(a => a.Id).ToListAsync();
    }

    // Toplu çözme / dondurma, işlem satırlarını bütün kolonlarıyla okur.
    private static bool IsReleaseQuery(string sql) =>
        sql.Contains("[ItemAssetId]", StringComparison.Ordinal)
        && sql.Contains("[TimeoutFrozenAt] IS NOT NULL", StringComparison.Ordinal);

    private static bool IsFreezeQuery(string sql) =>
        sql.Contains("[ItemAssetId]", StringComparison.Ordinal)
        && sql.Contains("[TimeoutFrozenAt] IS NULL", StringComparison.Ordinal);

    // ==================== Taklitler ====================

    private sealed class FakeHealth : ISidecarHealthClient
    {
        private readonly Dictionary<string, bool?> _answers =
            PlatformComponents.All.ToDictionary(c => c, _ => (bool?)true);

        public void Set(string component, bool? healthy) => _answers[component] = healthy;

        public Task<bool?> IsHealthyAsync(string component, CancellationToken cancellationToken)
            => Task.FromResult(_answers[component]);

        public bool IsConfigured(string component) => _answers[component] is not null;
    }

    private sealed class RecordingOutbox : IOutboxService
    {
        public List<PlatformOutageAlertEvent> Alerts { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            lock (Alerts) Alerts.Add(Assert.IsType<PlatformOutageAlertEvent>(domainEvent));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeScheduler : IBackgroundJobScheduler
    {
        private int _calls;
        private int? _failOnCall;

        /// <summary>Bundan sonraki n'inci planlama bir kez hata verir (Hangfire deposuna ulaşılamadı).</summary>
        public int? FailOnCall
        {
            set { _calls = 0; _failOnCall = value; }
        }

        public TimeSpan? LastPaymentDelay { get; private set; }

        public int PaymentSchedules { get; private set; }

        public List<string> Deleted { get; } = [];

        public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay)
        {
            if (++_calls == _failOnCall) throw new InvalidOperationException("Simulated scheduler failure.");
            if (typeof(T) == typeof(ITimeoutExecutor))
            {
                LastPaymentDelay = delay;
                PaymentSchedules++;
            }
            return Guid.NewGuid().ToString("N");
        }

        public string Enqueue<T>(Expression<Action<T>> methodCall) => Guid.NewGuid().ToString("N");

        public bool Delete(string jobId)
        {
            Deleted.Add(jobId);
            return true;
        }

        public void AddOrUpdateRecurring<T>(string jobId, Expression<Action<T>> methodCall, string cronExpression) { }
    }

    /// <summary>İlk toplu çözmeden hemen önce verilen adımı bir kez koşar.</summary>
    private sealed class BeforeRelease(ITimeoutFreezeService inner, Func<Task> step) : ITimeoutFreezeService
    {
        private Func<Task>? _step = step;

        private async Task StepAsync()
        {
            if (Interlocked.Exchange(ref _step, null) is { } once) await once();
        }

        public async Task<int> ResumeManyAsync(TimeoutFreezeReason reason, CancellationToken cancellationToken)
        {
            await StepAsync();
            return await inner.ResumeManyAsync(reason, cancellationToken);
        }

        public async Task<int> ResumeManyAsync(
            TimeoutFreezeReason reason, BlockchainNetwork network, CancellationToken cancellationToken)
        {
            await StepAsync();
            return await inner.ResumeManyAsync(reason, network, cancellationToken);
        }

        public Task<int> FreezeManyAsync(TimeoutFreezeReason reason, CancellationToken cancellationToken)
            => inner.FreezeManyAsync(reason, cancellationToken);

        public Task<int> FreezeManyAsync(
            TimeoutFreezeReason reason, BlockchainNetwork network, CancellationToken cancellationToken)
            => inner.FreezeManyAsync(reason, network, cancellationToken);

        public Task FreezeAsync(
            Transaction transaction, TimeoutFreezeReason reason, CancellationToken cancellationToken)
            => inner.FreezeAsync(transaction, reason, cancellationToken);

        public Task ResumeAsync(Transaction transaction, CancellationToken cancellationToken)
            => inner.ResumeAsync(transaction, cancellationToken);
    }

    /// <summary>Eşleşen ilk sorgu veritabanı hatası gibi düşer.</summary>
    private sealed class FailOnce(Func<string, bool> matches) : DbCommandInterceptor
    {
        private int _fired;

        public bool Fired => _fired == 1;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (matches(command.CommandText) && Interlocked.Exchange(ref _fired, 1) == 0)
                throw new TimeoutException("Simulated database failure.");
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Eşleşen sorguyu okuyan taraflar birbirini bekler.</summary>
    private sealed class MeetAfter(Func<string, bool> matches, int parties) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public bool Met => _all.Task.IsCompletedSuccessfully;

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (matches(command.CommandText))
            {
                if (Interlocked.Increment(ref _arrived) == parties) _all.TrySetResult();
                await Task.WhenAny(_all.Task, Task.Delay(TimeSpan.FromSeconds(20), cancellationToken));
            }
            return result;
        }
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class NoPublicState : IPlatformPublicService
    {
        public Task<PlatformStatsResponse> GetStatsAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<PlatformMaintenanceResponse> GetMaintenanceAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public PlatformPayoutSourcesResponse GetPayoutSources() => throw new NotSupportedException();
    }
}
