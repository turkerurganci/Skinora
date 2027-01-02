using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Skinora.API.Monitoring;
using Skinora.API.Outbox;
using Skinora.API.Services;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Delivery;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.PostCancel;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>
/// T230 (⚠ PARA) — bir kaynak sürdükçe kapsamındaki süre durur: sonradan giren
/// işlem de donar, yöneticinin bakımı kapatması süren kesintiyi çözmez, acil
/// bekletme kalan süreyi kısaltmaz (02 §3.3, 05 §4.4).
/// </summary>
public partial class FrozenTimeoutReleaseTests
{
    private static int RemainingSeconds => (int)Remaining.TotalSeconds;

    // ==================== Kesinti sürerken aşamaya giren işlem ====================

    [Theory]
    [InlineData(PlatformComponents.Steam)]
    [InlineData(PlatformComponents.BlockchainTron)]
    [InlineData(PlatformComponents.BlockchainEthereum)]
    public async Task Row_Entering_A_Frozen_Phase_During_An_Outage_Is_Frozen_By_The_Next_Probe(string component)
    {
        await EnterOutageAsync(component);
        var transaction = await AddTransactionForAsync(component);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await ProbeAsync();

        // Giriş anına geri gidilmez: yoklamaya kadar geçen bir dakika gider.
        var row = await ReadAsync(transaction);
        Assert.Equal(NowUtc, row.TimeoutFrozenAt);
        Assert.Equal(RemainingSeconds - 60, row.TimeoutRemainingSeconds);
        Assert.Null(row.PaymentTimeoutJobId);

        _clock.Advance(TimeSpan.FromHours(3));
        _health.Set(component, true);
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining - TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData("PLATFORM_MAINTENANCE", PlatformComponents.Steam, TimeoutFreezeReason.MAINTENANCE)]
    [InlineData("PLATFORM_MAINTENANCE", PlatformComponents.BlockchainEthereum, TimeoutFreezeReason.MAINTENANCE)]
    [InlineData("STEAM_OUTAGE", PlatformComponents.Steam, TimeoutFreezeReason.STEAM_OUTAGE)]
    [InlineData("BLOCKCHAIN_DEGRADATION", PlatformComponents.BlockchainTron, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION)]
    public async Task Row_Entering_A_Frozen_Phase_During_Maintenance_Is_Frozen_By_The_Next_Probe(
        string type, string component, TimeoutFreezeReason reason)
    {
        await OpenMaintenanceAsync(type);
        var transaction = await AddTransactionForAsync(component);

        await ProbeAsync();
        var row = await ReadAsync(transaction);
        Assert.Equal(reason, row.TimeoutFreezeReason);
        Assert.Equal(RemainingSeconds, row.TimeoutRemainingSeconds);

        _clock.Advance(TimeSpan.FromHours(3));
        await CloseMaintenanceAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    [Fact]
    public async Task A_Source_Never_Freezes_A_Phase_Or_A_Network_Outside_Its_Scope()
    {
        await EnterOutageAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.BlockchainEthereum);
        var tronPayment = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        var ethereumPayment = await AddTransactionForAsync(PlatformComponents.BlockchainEthereum);
        await ProbeAsync();
        Assert.Null((await ReadAsync(tronPayment)).TimeoutFrozenAt);
        Assert.Equal(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, (await ReadAsync(ethereumPayment)).TimeoutFreezeReason);

        _health.Set(PlatformComponents.Steam, true);
        await ProbeAsync();
        var delivery = await AddDeliveryAsync(BlockchainNetwork.ETHEREUM);
        await ProbeAsync();
        Assert.Null((await ReadAsync(delivery)).TimeoutFrozenAt);
    }

    [Fact]
    public async Task Emergency_Hold_And_Finished_Rows_Are_Not_Frozen_By_A_Running_Source()
    {
        await EnterOutageAsync(PlatformComponents.Steam);
        await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");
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
        var cancelled = await AddTransactionForAsync(PlatformComponents.Steam, t =>
        {
            t.Status = TransactionStatus.CANCELLED_TIMEOUT;
            t.CancelledBy = CancelledByType.TIMEOUT;
            t.CancelReason = "test";
            t.CancelledAt = NowUtc;
        });
        var heldBefore = await ReadAsync(held);
        var cancelledBefore = await ReadAsync(cancelled);

        await ProbeAsync();
        await ProbeAsync();

        Assert.Equal(heldBefore.RowVersion, (await ReadAsync(held)).RowVersion);
        Assert.Equal(cancelledBefore.RowVersion, (await ReadAsync(cancelled)).RowVersion);
    }

    [Fact]
    public async Task Frozen_Row_Without_A_Network_Is_Released()
    {
        // Kabulden önce ağ yoktur (06 §1.4).
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam, t => t.Network = null);
        await EnterOutageAsync(PlatformComponents.Steam);
        Assert.NotNull((await ReadAsync(transaction)).TimeoutFrozenAt);

        RestartBackend();
        _health.Set(PlatformComponents.Steam, true);
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    /// <summary>T226 — ağı boş ödeme satırı TRON sayılır (06 §1.4); öteki ağın kesintisi ona dokunmaz.</summary>
    [Fact]
    public async Task A_Payment_Row_Without_A_Network_Counts_As_Tron()
    {
        await EnterOutageAsync(PlatformComponents.BlockchainEthereum);
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron, t => t.Network = null);
        await ProbeAsync();
        Assert.Null((await ReadAsync(transaction)).TimeoutFrozenAt);

        _health.Set(PlatformComponents.BlockchainEthereum, true);
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        var late = await AddTransactionForAsync(PlatformComponents.BlockchainTron, t => t.Network = null);
        await ProbeAsync();
        Assert.Equal(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, (await ReadAsync(late)).TimeoutFreezeReason);

        RestartBackend();
        _health.Set(PlatformComponents.BlockchainTron, true);
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
        await AssertRunningAsync(late, NowUtc + Remaining);
    }

    [Fact]
    public async Task Repeated_Probes_Freeze_Once_Without_Alerts_Audits_Or_Writes()
    {
        await EnterOutageAsync(PlatformComponents.Steam);
        await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await ProbeAsync();
        var frozen = await ReadAsync(transaction);
        Assert.NotNull(frozen.TimeoutFrozenAt);
        var alerts = _outbox.Alerts.Count;
        var audits = (await AuditsAsync(_ => true)).Count;

        var counter = new CommandCounter();
        for (var i = 0; i < 5; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            await ProbeAsync(interceptor: counter);
        }

        Assert.Equal(frozen.RowVersion, (await ReadAsync(transaction)).RowVersion);
        Assert.Equal(alerts, _outbox.Alerts.Count);
        Assert.Equal(audits, (await AuditsAsync(_ => true)).Count);
        // Süren kaynak varken yoklama başına bir ek okuma.
        Assert.Equal(10, counter.Commands.Count);
        Assert.DoesNotContain(counter.Commands, c => c.Contains("UPDATE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Payment_Job_Stops_With_The_Late_Freeze_And_Is_Scheduled_Once_On_Release()
    {
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await ProbeAsync();
        Assert.Equal(["initial-payment-job"], _scheduler.Deleted);
        Assert.Equal(0, _scheduler.PaymentSchedules);

        _health.Set(PlatformComponents.BlockchainTron, true);
        for (var i = 0; i < 3; i++) await ProbeAsync();
        Assert.Equal(1, _scheduler.PaymentSchedules);
        Assert.Equal(Remaining, _scheduler.LastPaymentDelay);
    }

    // ==================== Yönetici bakımı kapatınca ====================

    [Theory]
    [InlineData("STEAM_OUTAGE", PlatformComponents.Steam, TimeoutFreezeReason.STEAM_OUTAGE)]
    [InlineData("PLATFORM_MAINTENANCE", PlatformComponents.Steam, TimeoutFreezeReason.STEAM_OUTAGE)]
    [InlineData("BLOCKCHAIN_DEGRADATION", PlatformComponents.BlockchainTron, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION)]
    [InlineData("BLOCKCHAIN_DEGRADATION", PlatformComponents.BlockchainEthereum, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION)]
    [InlineData("PLATFORM_MAINTENANCE", PlatformComponents.BlockchainEthereum, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION)]
    public async Task Closing_Maintenance_Leaves_The_Rows_Of_A_Running_Outage_Frozen(
        string type, string component, TimeoutFreezeReason outageReason)
    {
        var transaction = await AddTransactionForAsync(component);
        await OpenMaintenanceAsync(type);
        var frozenAt = (await ReadAsync(transaction)).TimeoutFrozenAt;
        await EnterOutageAsync(component);

        _clock.Advance(TimeSpan.FromMinutes(30));
        await CloseMaintenanceAsync();

        // Yoklama beklenmeden: satır hiç çözülmedi.
        var row = await ReadAsync(transaction);
        Assert.Equal(outageReason, row.TimeoutFreezeReason);
        Assert.Equal(frozenAt, row.TimeoutFrozenAt);
        Assert.Equal(RemainingSeconds, row.TimeoutRemainingSeconds);
        Assert.Equal(0, _scheduler.PaymentSchedules);

        _health.Set(component, true);
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    [Theory]
    [InlineData("BLOCKCHAIN_DEGRADATION")]
    [InlineData("PLATFORM_MAINTENANCE")]
    public async Task Closing_Maintenance_Releases_What_The_Running_Outage_Does_Not_Cover(string type)
    {
        var tron = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        var ethereum = await AddTransactionForAsync(PlatformComponents.BlockchainEthereum);
        await OpenMaintenanceAsync(type);
        await EnterOutageAsync(PlatformComponents.BlockchainEthereum);

        await CloseMaintenanceAsync();

        await AssertRunningAsync(tron, NowUtc + Remaining);
        Assert.NotNull((await ReadAsync(ethereum)).TimeoutFrozenAt);
        // Yöneticiye yalnız gerçekten çözülen işlem sayılır.
        var audit = (await AuditsAsync(a => a.Action == AuditAction.MAINTENANCE_MODE_CHANGED))[^1];
        Assert.Contains("\"affectedTransactions\":1", audit.NewValue);
    }

    /// <summary>
    /// T226 — backend kesintinin ortasında yeniden başladı: eşik dolmadı ama son
    /// yoklama başarısız. Kapatma süreyi yürütmez; kararı sonraki yoklama verir.
    /// </summary>
    [Theory]
    [InlineData("STEAM_OUTAGE", PlatformComponents.Steam, TimeoutFreezeReason.STEAM_OUTAGE)]
    [InlineData("PLATFORM_MAINTENANCE", PlatformComponents.Steam, TimeoutFreezeReason.STEAM_OUTAGE)]
    [InlineData("BLOCKCHAIN_DEGRADATION", PlatformComponents.BlockchainTron, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION)]
    [InlineData("PLATFORM_MAINTENANCE", PlatformComponents.BlockchainEthereum, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION)]
    public async Task Closing_Maintenance_After_A_Failed_Probe_Leaves_Its_Rows_Frozen(
        string type, string component, TimeoutFreezeReason outageReason)
    {
        var transaction = await AddTransactionForAsync(component);
        await OpenMaintenanceAsync(type);
        await EnterOutageAsync(component);
        RestartBackend();
        await ProbeAsync();
        Assert.False(_state.IsInOutage(component));

        await CloseMaintenanceAsync();

        var row = await ReadAsync(transaction);
        Assert.Equal(outageReason, row.TimeoutFreezeReason);
        Assert.Equal(RemainingSeconds, row.TimeoutRemainingSeconds);

        _health.Set(component, true);
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    /// <summary>T226 — ödeme ya da yoklama satırı tam o anda yazdı: kapatma hata vermez, bir kez yinelenir.</summary>
    [Fact]
    public async Task Closing_Maintenance_That_Loses_A_Write_Race_Is_Repeated_Once()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await OpenMaintenanceAsync("STEAM_OUTAGE");

        await CloseMaintenanceAsync(new BeforeTransactionSave(() => TouchAsync(transaction), times: 1));

        await AssertRunningAsync(transaction, NowUtc + Remaining);
        var closes = await AuditsAsync(a => a.Action == AuditAction.MAINTENANCE_MODE_CHANGED && a.EntityId == "NONE");
        Assert.Contains("\"affectedTransactions\":1", Assert.Single(closes).NewValue);
    }

    [Fact]
    public async Task Closing_Maintenance_That_Keeps_Losing_Changes_Nothing()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await OpenMaintenanceAsync("STEAM_OUTAGE");

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            CloseMaintenanceAsync(new BeforeTransactionSave(() => TouchAsync(transaction), times: 2)));

        Assert.NotNull((await ReadAsync(transaction)).TimeoutFrozenAt);
        Assert.Equal("true", await SettingAsync("platform.maintenance.active"));
    }

    /// <summary>Başka bir yöneticinin o anda açtığı bakım yinelemeyle kapatılmaz.</summary>
    [Fact]
    public async Task Closing_Maintenance_Does_Not_Override_Another_Admins_Change()
    {
        await OpenMaintenanceAsync("STEAM_OUTAGE");

        Assert.Equal(
            MaintenanceOperationStatus.SettingsChanged,
            await CloseMaintenanceAsync(new BeforeFirstSave(() => OpenMaintenanceAsync("PLATFORM_MAINTENANCE"))));

        Assert.Equal("true", await SettingAsync("platform.maintenance.active"));
        Assert.Equal("PLATFORM_MAINTENANCE", await SettingAsync("platform.maintenance.type"));
    }

    /// <summary>
    /// T226 — kapatmanın (ya da tür değişiminin) iki denemesi arasında başka bir yönetici
    /// ayarı kaydeder: yineleme onu ezmez, çakışma döner.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task A_Repeated_Maintenance_Change_Does_Not_Override_The_Admin_In_Between(
        bool closing, bool snapshotReads)
    {
        await SetSnapshotReadsAsync(snapshotReads);
        var steam = await AddTransactionForAsync(PlatformComponents.Steam);
        var payment = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await OpenMaintenanceAsync("STEAM_OUTAGE");

        if (closing)
        {
            var race = new LostRaceThenOtherAdmin(
                () => TouchAsync(steam), () => OpenMaintenanceAsync("PLATFORM_MAINTENANCE"));
            Assert.Equal(MaintenanceOperationStatus.SettingsChanged, await CloseMaintenanceAsync(race));

            Assert.True(race.OtherAdminSaved);
            Assert.Equal("true", await SettingAsync("platform.maintenance.active"));
            Assert.Equal("PLATFORM_MAINTENANCE", await SettingAsync("platform.maintenance.type"));
            Assert.NotNull((await ReadAsync(steam)).TimeoutFrozenAt);
            Assert.NotNull((await ReadAsync(payment)).TimeoutFrozenAt);
        }
        else
        {
            var race = new LostRaceThenOtherAdmin(() => TouchAsync(payment), () => CloseMaintenanceAsync());
            Assert.Equal(
                MaintenanceOperationStatus.SettingsChanged, await OpenMaintenanceAsync("PLATFORM_MAINTENANCE", race));

            Assert.True(race.OtherAdminSaved);
            Assert.Equal("false", await SettingAsync("platform.maintenance.active"));
            Assert.Equal("NONE", await SettingAsync("platform.maintenance.type"));
            await AssertRunningAsync(steam, NowUtc + Remaining);
            await AssertRunningAsync(payment, NowUtc + Remaining);
        }
    }

    /// <summary>T226 — sıra sabitlenmeden: kaydı kabul edilen yöneticinin bakımı hiçbir turda kaybolmaz.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Maintenance_Saved_Beside_A_Repeated_Close_Is_Never_Lost(bool snapshotReads)
    {
        await SetSnapshotReadsAsync(snapshotReads);
        for (var round = 0; round < 10; round++)
        {
            await OpenMaintenanceAsync("STEAM_OUTAGE");
            var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
            await ProbeAsync(); // dondurur

            var opening = Task.FromResult(MaintenanceOperationStatus.Ok);
            var closed = await CloseMaintenanceAsync(new BeforeTransactionSave(async () =>
            {
                await TouchAsync(transaction);
                // Ayar satırları kapatmanın elinde: öteki yönetici bekler, geri alınınca yarışır.
                opening = Task.Run(() => OpenMaintenanceAsync("PLATFORM_MAINTENANCE"));
                await Task.Delay(50);
            }, times: 1));
            var opened = await opening;

            // T229 — kaybeden yönetici sunucu hatası değil, nedenini görür.
            MaintenanceOperationStatus[] answers = [closed, opened];
            Assert.Contains(MaintenanceOperationStatus.Ok, answers);
            Assert.All(answers, a => Assert.True(a is MaintenanceOperationStatus.Ok or MaintenanceOperationStatus.SettingsChanged, $"{a}"));
            if (opened == MaintenanceOperationStatus.Ok)
            {
                Assert.Equal("true", await SettingAsync("platform.maintenance.active"));
                Assert.Equal("PLATFORM_MAINTENANCE", await SettingAsync("platform.maintenance.type"));
            }
            else
            {
                Assert.Equal("false", await SettingAsync("platform.maintenance.active"));
            }
        }
    }

    // ==================== Açılıştan sonra henüz yoklanmamış bileşen ====================

    /// <summary>
    /// T226 — backend yeni açıldı, hiç yoklama yapılmadı: kesintinin sürüp sürmediği
    /// bilinmez. Kapatma süreyi yürütmez, ilk yoklama karar verir.
    /// </summary>
    [Theory]
    [InlineData("STEAM_OUTAGE", PlatformComponents.Steam, TimeoutFreezeReason.STEAM_OUTAGE)]
    [InlineData("PLATFORM_MAINTENANCE", PlatformComponents.Steam, TimeoutFreezeReason.STEAM_OUTAGE)]
    [InlineData("BLOCKCHAIN_DEGRADATION", PlatformComponents.BlockchainTron, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION)]
    [InlineData("PLATFORM_MAINTENANCE", PlatformComponents.BlockchainEthereum, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION)]
    public async Task Closing_Maintenance_Before_The_First_Probe_Waits_For_Its_Answer(
        string type, string component, TimeoutFreezeReason outageReason)
    {
        _isProbed = _health.IsConfigured;
        var transaction = await AddTransactionForAsync(component);
        await OpenMaintenanceAsync(type);
        _health.Set(component, false);

        await CloseMaintenanceAsync();
        var row = await ReadAsync(transaction);
        Assert.Equal(outageReason, row.TimeoutFreezeReason);
        Assert.Equal(RemainingSeconds, row.TimeoutRemainingSeconds);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await ProbeAsync(); // kesinti sürüyormuş
        Assert.NotNull((await ReadAsync(transaction)).TimeoutFrozenAt);

        _clock.Advance(TimeSpan.FromMinutes(1));
        _health.Set(component, true);
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    [Theory]
    [InlineData(PlatformComponents.Steam)]
    [InlineData(PlatformComponents.BlockchainTron)]
    public async Task Hold_Released_Before_The_First_Probe_Runs_After_A_Healthy_Answer(string component)
    {
        _isProbed = _health.IsConfigured;
        var transaction = await AddTransactionForAsync(component);
        await HoldAsync(transaction);

        await ReleaseHoldAsync(transaction);
        Assert.Equal(RemainingSeconds, (await ReadAsync(transaction)).TimeoutRemainingSeconds);

        _clock.Advance(TimeSpan.FromMinutes(1));
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    /// <summary>T226 — servisi olmayan ağ hiç cevap vermez; onun işlemi beklemeden yürür.</summary>
    [Theory]
    [InlineData("PLATFORM_MAINTENANCE")]
    [InlineData("BLOCKCHAIN_DEGRADATION")]
    public async Task A_Component_That_Is_Never_Probed_Does_Not_Keep_A_Row_Frozen(string type)
    {
        _isProbed = _health.IsConfigured;
        _health.Set(PlatformComponents.BlockchainEthereum, null);
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainEthereum);
        await OpenMaintenanceAsync(type);

        await CloseMaintenanceAsync();

        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    // ==================== Açılıştaki telafi beklerken çözme ====================

    /// <summary>
    /// T226 — telafi hata verip beklerken bekletme kalkmaz: kalksaydı telafi, saklı süreyle
    /// kurulan sona kesintiyi bir kez daha eklerdi (ölçüm: 45 dk yerine 2 sa 45 dk).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Hold_Is_Not_Released_While_A_Recovery_Is_Pending(bool heldBeforeTheOutage)
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        if (heldBeforeTheOutage) await HoldAsync(transaction);
        await GoDownAsync(heldBeforeTheOutage ? TimeSpan.FromHours(2) : TimeSpan.FromMinutes(20));
        if (!heldBeforeTheOutage) await HoldAsync(transaction); // koymak engellenmez
        _clock.Advance(TimeSpan.FromMinutes(1));
        var before = await ReadAsync(transaction);
        var audits = (await AuditsAsync(_ => true)).Count;

        var refused = await TryReleaseHoldAsync(transaction, EmergencyHoldReleaseAction.RESUME);

        Assert.Equal(ReleaseEmergencyHoldStatus.RecoveryPending, refused.Status);
        Assert.Equal("RESTART_RECOVERY_PENDING", refused.ErrorCode);
        Assert.Equal(before.RowVersion, (await ReadAsync(transaction)).RowVersion);
        Assert.Equal(audits, (await AuditsAsync(_ => true)).Count);

        await FinishRecoveryAsync();
        await ReleaseHoldAsync(transaction);
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Maintenance_Is_Not_Closed_While_A_Recovery_Is_Pending(bool openedBeforeTheOutage)
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        if (openedBeforeTheOutage) await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");
        await GoDownAsync(openedBeforeTheOutage ? TimeSpan.FromHours(2) : TimeSpan.FromMinutes(20));
        if (!openedBeforeTheOutage) await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");
        _clock.Advance(TimeSpan.FromMinutes(1));
        var before = await ReadAsync(transaction);
        var audits = (await AuditsAsync(_ => true)).Count;

        MaintenanceOperationOutcome? refused = null;
        await WithMaintenanceServiceAsync(async s => refused = await s.ResumeAsync(_user.Id, null, CancellationToken.None));

        Assert.Equal(MaintenanceOperationStatus.RecoveryPending, refused!.Status);
        Assert.Equal(before.RowVersion, (await ReadAsync(transaction)).RowVersion);
        Assert.Equal("true", await SettingAsync("platform.maintenance.active"));
        Assert.Equal(audits, (await AuditsAsync(_ => true)).Count);

        await FinishRecoveryAsync();
        await CloseMaintenanceAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    /// <summary>T226 — işlemi bitiren yollar dondurmayı da bitirir ama süre kurmaz; telafi onlara dokunmaz.</summary>
    [Theory]
    [InlineData("release and cancel")]
    [InlineData("cancel")]
    [InlineData("refund")]
    public async Task A_Frozen_Row_That_Ends_While_A_Recovery_Is_Pending_Gets_No_Time(string how)
    {
        var transaction = await AddDeliveryAsync(BlockchainNetwork.TRON);
        if (how == "release and cancel") await HoldAsync(transaction);
        else await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");
        await GoDownAsync(TimeSpan.FromHours(2));

        switch (how)
        {
            case "release and cancel":
                var released = await TryReleaseHoldAsync(transaction, EmergencyHoldReleaseAction.CANCEL);
                Assert.Equal(ReleaseEmergencyHoldStatus.Released, released.Status);
                break;
            case "cancel":
                await using (var db = OpenContext())
                {
                    var outcome = await BuildAdmin(db).CancelAsync(
                        _user.Id, transaction, new AdminCancelTransactionRequest("İnceleme bitti, iptal"), null, CancellationToken.None);
                    Assert.Equal(AdminCancelTransactionStatus.Cancelled, outcome.Status);
                }
                break;
            default:
                await using (var db = OpenContext())
                {
                    var row = await db.Set<Transaction>().SingleAsync(t => t.Id == transaction);
                    new TransactionStateMachine(row).Fire(
                        TransactionTrigger.AdminResolveRefund, new CancellationContext("İtiraz alıcı lehine"));
                    await db.SaveChangesAsync();
                }
                break;
        }

        var ended = await ReadAsync(transaction);
        Assert.Null(ended.TimeoutFrozenAt);
        Assert.Equal(0, await FinishRecoveryAsync());
        Assert.Equal(ended.RowVersion, (await ReadAsync(transaction)).RowVersion);
    }

    /// <summary>T226 — ödeme onayı ağ kesintisinin dondurmasını bitirir; yeni süre kesintiyi almaz.</summary>
    [Fact]
    public async Task A_Payment_That_Ends_The_Freeze_While_A_Recovery_Is_Pending_Opens_Only_Its_Own_Window()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron, t =>
        {
            t.BuyerTradeUrl = "https://steamcommunity.com/tradeoffer/new/?partner=1&token=AbCdEfGh";
            t.SellerReadyConfirmedAt = NowUtc;
        });
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        await GoDownAsync(TimeSpan.FromHours(2));

        DateTime deadline;
        await using (var db = OpenContext())
        {
            var scheduling = new TimeoutSchedulingService(db, _scheduler, _clock);
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == transaction);
            new TransactionStateMachine(row).Fire(TransactionTrigger.ConfirmPayment);
            row.PaymentReceivedAt = NowUtc; // durum makinesi gerçek saati yazar
            deadline = await scheduling.ArmDeliveryDeadlineAsync(transaction, CancellationToken.None);
            await db.SaveChangesAsync();
        }
        Assert.Null((await ReadAsync(transaction)).TimeoutFrozenAt);

        var waited = TimeSpan.FromMinutes(3);
        _clock.Advance(waited);
        await FinishRecoveryAsync();
        Assert.Equal(deadline + waited, (await ReadAsync(transaction)).DeliveryDeadline);
    }

    // ==================== Çözme ile bakım açılışının yarışı ====================

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Maintenance_Committed_After_The_Release_Still_Freezes_The_Row(bool snapshotReads)
    {
        // Yönetici ayarı yazar ve donmuş satırı atlar; onayı, çözmenin onayından
        // sonraya kalır. Yeniden okuma o onayı beklemelidir.
        await SetSnapshotReadsAsync(snapshotReads);
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.Steam);
        RestartBackend();
        _health.Set(PlatformComponents.Steam, true);

        var adminReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opening = Task.CompletedTask;
        await ProbeAsync(
            interceptor: new AroundCommit(after: () =>
            {
                released.TrySetResult();
                return Task.CompletedTask;
            }),
            beforeRelease: async () =>
            {
                opening = Task.Run(() => OpenMaintenanceAsync("STEAM_OUTAGE", new AroundCommit(before: async () =>
                {
                    adminReady.TrySetResult();
                    await released.Task.WaitAsync(TimeSpan.FromSeconds(20));
                    await Task.Delay(TimeSpan.FromMilliseconds(700));
                })));
                await adminReady.Task.WaitAsync(TimeSpan.FromSeconds(20));
            });
        await opening;

        Assert.True(released.Task.IsCompletedSuccessfully);
        var row = await ReadAsync(transaction);
        Assert.Equal(TimeoutFreezeReason.STEAM_OUTAGE, row.TimeoutFreezeReason);
        Assert.Equal(RemainingSeconds, row.TimeoutRemainingSeconds);
    }

    /// <summary>
    /// T226 — bakım açık kalır, yalnız türü değişir: <c>active</c> satırı yazılmaz.
    /// Yeniden okuma onaylanmamış tür değişimini de beklemelidir.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Maintenance_Type_Changed_During_The_Release_Still_Freezes_The_Row(bool snapshotReads)
    {
        await SetSnapshotReadsAsync(snapshotReads);
        await OpenMaintenanceAsync("STEAM_OUTAGE");
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        _health.Set(PlatformComponents.BlockchainTron, true);

        var adminReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changing = Task.CompletedTask;
        await ProbeAsync(
            interceptor: new AroundCommit(after: () =>
            {
                released.TrySetResult();
                return Task.CompletedTask;
            }),
            beforeRelease: async () =>
            {
                changing = Task.Run(() => OpenMaintenanceAsync("BLOCKCHAIN_DEGRADATION", new AroundCommit(before: async () =>
                {
                    adminReady.TrySetResult();
                    await released.Task.WaitAsync(TimeSpan.FromSeconds(20));
                    await Task.Delay(TimeSpan.FromMilliseconds(700));
                })));
                await adminReady.Task.WaitAsync(TimeSpan.FromSeconds(20));
            });
        await changing;

        var row = await ReadAsync(transaction);
        Assert.Equal(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, row.TimeoutFreezeReason);
        Assert.Equal(RemainingSeconds, row.TimeoutRemainingSeconds);
    }

    [Fact]
    public async Task A_Failed_Refreeze_After_The_Release_Is_Retried()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.Steam);
        RestartBackend();
        _health.Set(PlatformComponents.Steam, true);

        var fault = new FailOnce(IsFreezeQuery);
        await ProbeAsync(interceptor: fault, beforeRelease: () => OpenMaintenanceAsync("STEAM_OUTAGE"));
        Assert.True(fault.Fired);
        Assert.Null((await ReadAsync(transaction)).TimeoutFrozenAt);

        await ProbeAsync();
        var row = await ReadAsync(transaction);
        Assert.Equal(TimeoutFreezeReason.STEAM_OUTAGE, row.TimeoutFreezeReason);
        Assert.Equal(RemainingSeconds, row.TimeoutRemainingSeconds);
    }

    // ==================== Dondurma ile başka bir yazının yarışı ====================

    [Fact]
    public async Task A_Freeze_That_Loses_The_Write_Race_Still_Alerts_Once_And_Is_Retried()
    {
        var cancelled = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        var other = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        _health.Set(PlatformComponents.BlockchainTron, false);
        for (var i = 0; i < Threshold - 1; i++) await ProbeAsync();

        // Dondurma satırları okuduktan sonra, yazmadan önce biri iptal edilir.
        await ProbeAsync(interceptor: new BeforeFirstSave(() => CancelAsync(cancelled)));
        Assert.Null((await ReadAsync(other)).TimeoutFrozenAt);
        Assert.Equal("DEGRADED", Assert.Single(_outbox.Alerts).Status);
        Assert.Contains("\"timeoutsAffected\":null", Assert.Single(await OutageAuditsAsync()).NewValue);
        Assert.True(_state.IsInOutage(PlatformComponents.BlockchainTron));

        await ProbeAsync();
        await ProbeAsync();
        Assert.Equal(RemainingSeconds, (await ReadAsync(other)).TimeoutRemainingSeconds);
        Assert.Single(_outbox.Alerts);
        var row = await ReadAsync(cancelled);
        Assert.Equal(TransactionStatus.CANCELLED_BUYER, row.Status);
        Assert.Null(row.TimeoutFrozenAt);
    }

    [Fact]
    public async Task One_Failed_Late_Freeze_Does_Not_Stop_The_Next_Source()
    {
        await EnterOutageAsync(PlatformComponents.Steam);
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        var delivery = await AddDeliveryAsync(BlockchainNetwork.TRON);
        var payment = await AddTransactionForAsync(PlatformComponents.BlockchainTron);

        // Steam'in dondurması yarışı kaybeder; yarım kaydı ağın dondurmasına karışmamalı.
        await ProbeAsync(interceptor: new BeforeFirstSave(() => CancelAsync(delivery)));
        Assert.Null((await ReadAsync(delivery)).TimeoutFrozenAt);
        Assert.Equal(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, (await ReadAsync(payment)).TimeoutFreezeReason);
    }

    [Fact]
    public async Task Timeout_That_Wins_Against_The_Freeze_Is_Not_Undone()
    {
        await EnterOutageAsync(PlatformComponents.Steam);
        var delivery = await AddDeliveryAsync(BlockchainNetwork.TRON);
        _clock.Advance(Remaining + TimeSpan.FromSeconds(1));

        var raced = false;
        await ProbeAsync(interceptor: new BeforeFirstSave(async () =>
        {
            raced = true;
            await ScanDeliveriesAsync();
        }));
        Assert.True(raced);
        await ProbeAsync();

        var row = await ReadAsync(delivery);
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, row.Status);
        Assert.Null(row.TimeoutFrozenAt);
        Assert.Equal(1, await RefundRequestsAsync());

        _health.Set(PlatformComponents.Steam, true);
        await ProbeAsync();
        await ScanDeliveriesAsync();
        Assert.Equal(row.RowVersion, (await ReadAsync(delivery)).RowVersion);
        Assert.Equal(1, await RefundRequestsAsync());
    }

    [Fact]
    public async Task Freeze_That_Wins_Against_The_Timeout_Refunds_Nothing_Until_The_Outage_Ends()
    {
        await EnterOutageAsync(PlatformComponents.Steam);
        var delivery = await AddDeliveryAsync(BlockchainNetwork.TRON);
        _clock.Advance(Remaining + TimeSpan.FromSeconds(1));

        // Tarayıcı süresi dolmuş satırı okudu; yazmadan önce yoklama dondurur.
        await ScanDeliveriesAsync(beforeDecision: () => ProbeAsync());

        var row = await ReadAsync(delivery);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, row.Status);
        Assert.Equal(TimeoutFreezeReason.STEAM_OUTAGE, row.TimeoutFreezeReason);
        Assert.Equal(0, row.TimeoutRemainingSeconds);
        Assert.Equal(0, await RefundRequestsAsync());
        await ScanDeliveriesAsync();
        Assert.Equal(0, await RefundRequestsAsync());

        _health.Set(PlatformComponents.Steam, true);
        await ProbeAsync();
        _clock.Advance(TimeSpan.FromSeconds(1));
        await ScanDeliveriesAsync();
        await ScanDeliveriesAsync();
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, (await ReadAsync(delivery)).Status);
        Assert.Equal(1, await RefundRequestsAsync());
    }

    // ==================== Donmuşken ödeme onayı ====================

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Payment_Confirmed_While_Frozen_Opens_The_Whole_Delivery_Window(bool inMaintenance)
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron, t =>
        {
            t.PaymentDeadline = NowUtc + TimeSpan.FromMinutes(3);
            t.BuyerTradeUrl = "https://steamcommunity.com/tradeoffer/new/?partner=1&token=AbCdEfGh";
            t.SellerReadyConfirmedAt = NowUtc;
        });
        if (inMaintenance) await OpenMaintenanceAsync("PLATFORM_MAINTENANCE");
        else await EnterOutageAsync(PlatformComponents.BlockchainTron);
        Assert.Equal(180, (await ReadAsync(transaction)).TimeoutRemainingSeconds);

        // AmountValidationService'in sırası: geçiş, işlerin iptali, teslim süresi.
        _clock.Advance(TimeSpan.FromMinutes(10));
        DateTime deadline;
        await using (var db = OpenContext())
        {
            var scheduling = new TimeoutSchedulingService(db, _scheduler, _clock);
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == transaction);
            new TransactionStateMachine(row).Fire(TransactionTrigger.ConfirmPayment);
            await scheduling.CancelTimeoutJobsAsync(transaction, CancellationToken.None);
            deadline = await scheduling.ArmDeliveryDeadlineAsync(transaction, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        var window = deadline - NowUtc;
        var confirmed = await ReadAsync(transaction);
        if (inMaintenance)
        {
            Assert.Equal((int)window.TotalSeconds, confirmed.TimeoutRemainingSeconds);
            _clock.Advance(TimeSpan.FromHours(5));
            await CloseMaintenanceAsync();
            Assert.Equal(NowUtc + window, (await ReadAsync(transaction)).DeliveryDeadline);
        }
        else
        {
            // Ağ kesintisi teslim süresini durdurmaz: yoklama beklenmeden yürür.
            Assert.Null(confirmed.TimeoutFrozenAt);
            Assert.Equal(deadline, confirmed.DeliveryDeadline);
            await ProbeAsync();
            Assert.Null((await ReadAsync(transaction)).TimeoutFrozenAt);
        }
    }

    // ==================== Kesintide acil bekletme ====================

    [Theory]
    [InlineData(PlatformComponents.BlockchainTron, TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION)]
    [InlineData(PlatformComponents.Steam, TimeoutFreezeReason.STEAM_OUTAGE)]
    public async Task Hold_During_An_Outage_Keeps_The_Remainder_And_Returns_To_The_Outage(
        string component, TimeoutFreezeReason reason)
    {
        var transaction = component == PlatformComponents.Steam
            ? await AddDeliveryAsync(BlockchainNetwork.TRON)
            : await AddTransactionForAsync(component);
        await EnterOutageAsync(component);
        var frozenAt = (await ReadAsync(transaction)).TimeoutFrozenAt;

        _clock.Advance(TimeSpan.FromMinutes(30));
        await HoldAsync(transaction);
        var held = await ReadAsync(transaction);
        Assert.Equal(TimeoutFreezeReason.EMERGENCY_HOLD, held.TimeoutFreezeReason);
        Assert.Equal(RemainingSeconds, held.TimeoutRemainingSeconds);

        _clock.Advance(TimeSpan.FromMinutes(30));
        await ProbeAsync();
        await ReleaseHoldAsync(transaction);
        var row = await ReadAsync(transaction);
        Assert.False(row.IsOnHold);
        Assert.Equal(reason, row.TimeoutFreezeReason);
        Assert.Equal(frozenAt, row.TimeoutFrozenAt);
        Assert.Equal(RemainingSeconds, row.TimeoutRemainingSeconds);
        Assert.Equal(0, _scheduler.PaymentSchedules);

        _health.Set(component, true);
        await ProbeAsync();
        row = await ReadAsync(transaction);
        Assert.Null(row.TimeoutFrozenAt);
        Assert.Equal(NowUtc + Remaining, component == PlatformComponents.Steam ? row.DeliveryDeadline : row.PaymentDeadline);
    }

    [Fact]
    public async Task Hold_Released_After_The_Outage_Runs_With_The_Stored_Remainder()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        _clock.Advance(TimeSpan.FromMinutes(30));
        await HoldAsync(transaction);
        _health.Set(PlatformComponents.BlockchainTron, true);
        await ProbeAsync();
        Assert.True((await ReadAsync(transaction)).IsOnHold);

        _clock.Advance(TimeSpan.FromMinutes(30));
        await ReleaseHoldAsync(transaction);
        await AssertRunningAsync(transaction, NowUtc + Remaining);
        Assert.Equal(1, _scheduler.PaymentSchedules);
    }

    [Fact]
    public async Task Hold_Released_During_The_Other_Networks_Outage_Runs_At_Once()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await EnterOutageAsync(PlatformComponents.BlockchainEthereum);
        await HoldAsync(transaction);

        _clock.Advance(TimeSpan.FromMinutes(30));
        await ReleaseHoldAsync(transaction);
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    /// <summary>T226 — bekletme, eşik dolmadan ama son yoklama başarısızken kalkarsa süre donuk kalır.</summary>
    [Fact]
    public async Task Hold_Released_After_A_Failed_Probe_Returns_To_The_Outage()
    {
        var transaction = await AddTransactionForAsync(PlatformComponents.BlockchainTron);
        await EnterOutageAsync(PlatformComponents.BlockchainTron);
        await HoldAsync(transaction);
        RestartBackend();
        await ProbeAsync();

        await ReleaseHoldAsync(transaction);
        var row = await ReadAsync(transaction);
        Assert.Equal(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION, row.TimeoutFreezeReason);
        Assert.Equal(RemainingSeconds, row.TimeoutRemainingSeconds);

        _health.Set(PlatformComponents.BlockchainTron, true);
        await ProbeAsync();
        await AssertRunningAsync(transaction, NowUtc + Remaining);
    }

    // ==================== Kurulum ====================

    /// <summary>Satıra başka bir iş yazar: <c>RowVersion</c> değişir.</summary>
    private async Task TouchAsync(Guid id)
    {
        await using var db = OpenContext();
        var row = await db.Set<Transaction>().SingleAsync(t => t.Id == id);
        row.ItemName += " ";
        await db.SaveChangesAsync();
    }

    private async Task<string?> SettingAsync(string key)
    {
        await using var db = OpenContext();
        return await db.Set<SystemSetting>().Where(s => s.Key == key).Select(s => s.Value).SingleAsync();
    }

    /// <summary>Ödemesi alınmış, teslimine 45 dakika kalmış bir işlem.</summary>
    private Task<Guid> AddDeliveryAsync(BlockchainNetwork network) =>
        AddTransactionForAsync(PlatformComponents.Steam, t =>
        {
            t.Status = TransactionStatus.PAYMENT_RECEIVED;
            t.Network = network;
            t.SellerConfirmDeadline = null;
            t.PaymentReceivedAt = NowUtc;
            t.DeliveryDeadline = NowUtc + Remaining;
        });

    private async Task CancelAsync(Guid id)
    {
        await using var db = OpenContext();
        var row = await db.Set<Transaction>().SingleAsync(t => t.Id == id);
        row.Status = TransactionStatus.CANCELLED_BUYER;
        row.CancelledBy = CancelledByType.BUYER;
        row.CancelReason = "test";
        row.CancelledAt = NowUtc;
        await db.SaveChangesAsync();
    }

    /// <summary>Gerçek süre tarayıcısı; teslim turu hep "iptal" der.</summary>
    private async Task ScanDeliveriesAsync(Func<Task>? beforeDecision = null)
    {
        await using var db = OpenContext();
        var round = new Mock<IDeliveryTimeoutRound>();
        round.Setup(r => r.RunAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                if (beforeDecision is not null) await beforeDecision();
                return DeliveryTimeoutDecision.Cancel;
            });
        await new DeadlineScannerJob(
            db, _scheduler, _clock,
            new TimeoutSideEffectPublisher(new OutboxService(db), _clock, NullLogger<TimeoutSideEffectPublisher>.Instance),
            Mock.Of<IPostCancelMonitorStarter>(), Mock.Of<ITransactionReputationRefresher>(), round.Object,
            Mock.Of<IWarningDispatcher>(), Mock.Of<ISteamTradeEligibilityChecker>(),
            Options.Create(new TimeoutSchedulingOptions()),
            NullLogger<DeadlineScannerJob>.Instance).ScanAndRescheduleAsync();
    }

    private async Task<int> RefundRequestsAsync()
    {
        await using var db = OpenContext();
        return await db.Set<OutboxMessage>().CountAsync(m => m.EventType.Contains("PaymentRefundToBuyerRequestedEvent"));
    }

    private async Task HoldAsync(Guid id)
    {
        await using var db = OpenContext();
        var outcome = await BuildAdmin(db).ApplyEmergencyHoldAsync(
            _user.Id, id, new ApplyEmergencyHoldRequest("İnceleme gerekiyor"), null, CancellationToken.None);
        Assert.Equal(ApplyEmergencyHoldStatus.Applied, outcome.Status);
    }

    private async Task ReleaseHoldAsync(Guid id)
    {
        await using var db = OpenContext();
        var outcome = await BuildAdmin(db).ReleaseEmergencyHoldAsync(
            _user.Id, id, new ReleaseEmergencyHoldRequest(EmergencyHoldReleaseAction.RESUME, "İnceleme bitti"),
            null, CancellationToken.None);
        Assert.Equal(ReleaseEmergencyHoldStatus.Released, outcome.Status);
    }

    private async Task<ReleaseEmergencyHoldOutcome> TryReleaseHoldAsync(Guid id, EmergencyHoldReleaseAction action)
    {
        await using var db = OpenContext();
        return await BuildAdmin(db).ReleaseEmergencyHoldAsync(
            _user.Id, id, new ReleaseEmergencyHoldRequest(action, "İnceleme bitti"), null, CancellationToken.None);
    }

    /// <summary>Backend bu kadar kapalı kalır; açılıştaki ilk telafi denemesi hata vermiştir.</summary>
    private async Task GoDownAsync(TimeSpan downtime)
    {
        await StampHeartbeatAsync();
        _clock.Advance(downtime);
        RestartBackend();
        _recovery.IsPending = true;
    }

    private async Task<int> FinishRecoveryAsync()
    {
        var extended = await RunRestartRecoveryAsync();
        _recovery.IsPending = false;
        return extended;
    }

    private AdminTransactionService BuildAdmin(AppDbContext db) =>
        new(db, Mock.Of<IOutboxService>(), new AuditLogger(db, _clock),
            new TimeoutSchedulingService(db, _scheduler, _clock), BuildFreeze(db),
            Mock.Of<IPostCancelMonitorStarter>(), _clock, freezeSources: BuildReconciler(db), recovery: _recovery);

    /// <summary>Veritabanının <c>READ_COMMITTED_SNAPSHOT</c> ayarı; EF'in kendi yarattığı veritabanında açıktır.</summary>
    private async Task SetSnapshotReadsAsync(bool enabled)
    {
        var unpooled = new SqlConnectionStringBuilder(ConnectionString) { Pooling = false };
        await using var connection = new SqlConnection(unpooled.ConnectionString);
        SqlConnection.ClearPool(new SqlConnection(ConnectionString));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT {(enabled ? "ON" : "OFF")} WITH ROLLBACK IMMEDIATE; "
            + "SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID();";
        Assert.Equal(enabled, (bool)(await command.ExecuteScalarAsync())!);
    }

    // ==================== Taklitler ====================

    /// <summary>Context'in ilk yazısından hemen önce verilen adımı bir kez koşar.</summary>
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

    /// <summary>İşlem satırı yazan ilk <paramref name="times"/> kayıttan hemen önce verilen adımı koşar.</summary>
    private sealed class BeforeTransactionSave(Func<Task> step, int times) : SaveChangesInterceptor
    {
        private int _left = times;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_left > 0 && eventData.Context!.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Modified))
            {
                _left--;
                await step();
            }
            return result;
        }
    }

    /// <summary>
    /// İlk deneme işlem satırında yarışı kaybeder; ikinci deneme veritabanı işlemini
    /// açmadan hemen önce öteki yönetici kaydeder.
    /// </summary>
    private sealed class LostRaceThenOtherAdmin(Func<Task> loseRace, Func<Task> otherAdmin)
        : ISaveChangesInterceptor, IDbTransactionInterceptor
    {
        private int _transactions;
        private bool _lost;

        public bool OtherAdminSaved { get; private set; }

        public async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_lost && eventData.Context!.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Modified))
            {
                _lost = true;
                await loseRace();
            }
            return result;
        }

        public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            if (++_transactions == 2)
            {
                await otherAdmin();
                OtherAdminSaved = true;
            }
            return result;
        }
    }

    /// <summary>Veritabanı işleminin onayından hemen önce ya da sonra verilen adımı koşar.</summary>
    private sealed class AroundCommit(Func<Task>? before = null, Func<Task>? after = null) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (before is not null) await before();
            return result;
        }

        public override async Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (after is not null) await after();
        }
    }
}
