using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Transactions.Tests.Integration.Lifecycle;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.Settlement;

/// <summary>
/// T172g validation round 2, S1 — the ceiling on waiting, run through the real
/// <see cref="SettlementVerificationJob"/> and <see cref="SettlementVerificationService"/>
/// on SQL Server with a fake clock, at the production read cadence: every 20
/// seconds in the fast window (T172r), then every
/// <c>settlement.trace_read_interval_minutes</c>.
/// </summary>
/// <remarks>
/// Without the ceiling, anomalous and clean reads alternating (2, twin, 2, …)
/// kept a transaction waiting forever: neither the two-sighting count nor the
/// anomaly ever lasted the second-sighting gap, and the Pending arm tells
/// nobody. The ceiling turns any wait past
/// <c>PayoutEligibleAt + settlement.protection_overdue_hours</c> into a single
/// <c>SETTLEMENT_PROTECTION_OVERDUE</c> escalation; it never moves money.
/// </remarks>
public class SettlementOverdueCeilingTests : IntegrationTestBase
{
    static SettlementOverdueCeilingTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        Skinora.Platform.Infrastructure.Persistence.PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private const string SellerSteamId = "76561198000000720";
    private const string BuyerSteamId = "76561198000000721";
    private const string ItemAssetId = "27348562872";
    private const string SellerWallet = "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567";
    private const string BuyerWallet = "TabcDEFGHJKLMNPQRSTUVWXYZ234567Xyz";
    private const ulong SteamId64ToId32Offset = 76561197960265728UL;
    private const int OverdueHours = 48;

    private static readonly string TraceKey = FakeSteamInventoryReader.DefaultTraceKeyFor(ItemAssetId);
    private static readonly DateTime DeliveredAt = new(2026, 12, 1, 12, 0, 30, DateTimeKind.Utc);
    private static readonly DateTime EligibleAt = DeliveredAt.AddDays(7);

    private User _seller = null!;
    private User _buyer = null!;
    private FakeTimeProvider _clock = null!;
    private readonly FakeSteamInventoryReader _world = new();
    private readonly RecordingOutbox _outbox = new();

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User
        {
            Id = Guid.NewGuid(),
            SteamId = SellerSteamId,
            SteamDisplayName = "Seller",
            WalletAddresses = { UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, SellerWallet) },
        };
        _buyer = new User { Id = Guid.NewGuid(), SteamId = BuyerSteamId, SteamDisplayName = "Buyer" };
        context.Set<User>().AddRange(_seller, _buyer);
        await context.SaveChangesAsync();
        // Before the fast window opens, so the early reads are part of every run.
        _clock = new FakeTimeProvider(new DateTimeOffset(EligibleAt.AddMinutes(-15)));
    }

    /// <summary>
    /// The S1 shape: 2, twin, 2, twin … one per settlement read. (Two clean reads
    /// in a row are 15 minutes apart past the fast window — since T172r that is
    /// a completed pair.)
    /// </summary>
    private void SetAlternating(int readIndex)
    {
        if (readIndex % 2 == 1)
            _world.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 2);
        else
            _world.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);
    }

    [Fact]
    public async Task AlternatingAnomalyAndCleanReads_EscalateOnceAfter48Hours_NoPayout()
    {
        var id = await SeedDeliveredAsync();

        // Up to just after the first read past the ceiling (escalated rows are
        // then re-read hourly — see the one-off test).
        var run = await RunAsync(id, EligibleAt.AddHours(OverdueHours).AddMinutes(30), SetAlternating);

        var row = await ReloadAsync(id);
        Assert.Null(row.SettlementVerifiedAt);
        Assert.Equal(SettlementReviewReasons.ProtectionOverdue, row.SettlementEscalationReason);
        // Not before the ceiling; at the first read after it (reads are 15 min apart).
        Assert.InRange(row.SettlementEscalatedAt!.Value,
            EligibleAt.AddHours(OverdueHours).AddTicks(1), EligibleAt.AddHours(OverdueHours).AddMinutes(20));
        Assert.All(run.EscalatedAtByTick.Where(e => e.Now <= EligibleAt.AddHours(OverdueHours)),
            e => Assert.Null(e.EscalatedAt));
        var events = _outbox.Published.OfType<SettlementReviewRequiredEvent>().ToList();
        var escalation = Assert.Single(events);
        Assert.Equal(SettlementReviewReasons.ProtectionOverdue, escalation.Reason);
        Assert.Contains("hâlâ doğrulanmadı", escalation.Detail);
        // Payment-wise nothing moved: no SELLER_PAYOUT is possible without SettlementVerifiedAt.
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, row.Status);
    }

    [Fact]
    public async Task TheEscalationIsOneOff_LaterRoundsReadAgain_ButNobodyIsToldTwice()
    {
        // 2 / gone / 2 / gone …: never verified at any read cadence, so the row
        // stays escalated and keeps being re-read (hourly) past the ceiling.
        var id = await SeedDeliveredAsync();

        var run = await RunAsync(id, EligibleAt.AddHours(OverdueHours + 26), readIndex =>
            _world.SetPartnerTrace(BuyerSteamId, TraceKey, context2: readIndex % 2 == 0 ? 1 : 0));

        var row = await ReloadAsync(id);
        var firstEscalation = run.EscalatedAtByTick.First(e => e.EscalatedAt is not null).EscalatedAt;
        Assert.InRange(firstEscalation!.Value,
            EligibleAt.AddHours(OverdueHours).AddTicks(1), EligibleAt.AddHours(OverdueHours).AddMinutes(20));
        Assert.Equal(firstEscalation, row.SettlementEscalatedAt);
        Assert.Equal(SettlementReviewReasons.ProtectionOverdue, row.SettlementEscalationReason);
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        var readsAfter = await CountReadsAsync(id, after: firstEscalation.Value);
        Assert.InRange(readsAfter, 20, 30);
        Assert.Null(row.SettlementVerifiedAt);
    }

    [Fact]
    public async Task AfterTheEscalation_TwoCleanSightingsStillVerify_AsInTheContext16Case()
    {
        // The ceiling only tells a human; it is not sticky (strength 0, like the
        // context-16 overdue it generalises): when the item then shows up in
        // context 2 on two reads a gap apart with no anomaly between, the
        // round advances on its own (DEPLOY_RUNBOOK §I.6) — the payout still
        // goes through the outbound approval gate.
        var id = await SeedDeliveredAsync();
        var settlesAt = EligibleAt.AddHours(OverdueHours + 3);

        await RunAsync(id, EligibleAt.AddHours(OverdueHours + 8), readIndex =>
        {
            if (_clock.GetUtcNow().UtcDateTime < settlesAt)
                _world.SetPartnerTrace(BuyerSteamId, TraceKey, context2: readIndex % 2 == 0 ? 1 : 0);
            else
                _world.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);
        });

        var row = await ReloadAsync(id);
        Assert.NotNull(row.SettlementEscalatedAt);
        Assert.NotNull(row.SettlementVerifiedAt);
        // An escalated row is read hourly.
        Assert.True(row.SettlementVerifiedAt >= settlesAt.AddMinutes(60));
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    [Theory]
    // Already over when the first read comes at E − 10 min: paid at E, not before.
    [InlineData(-30, 30, 30)]
    // Ends inside the fast window: ten minutes later, give or take a read.
    [InlineData(-5, 10, 11)]
    [InlineData(0, 10, 11)]
    // First sighting just before the two-hour cap: the window waits for its pair.
    [InlineData(119, 10, 11)]
    // Past the window: two reads on the ordinary interval.
    [InlineData(24 * 60, 10, 40)]
    public async Task NormalPath_ProtectionEnds_TwoSightings_NotCaughtByTheCeiling(
        int liftsAfterEligibleMinutes, int verifiedFromMinutes, int verifiedToMinutes)
    {
        var id = await SeedDeliveredAsync();
        var liftsAt = EligibleAt.AddMinutes(liftsAfterEligibleMinutes);

        await RunAsync(id, EligibleAt.AddHours(OverdueHours + 2), _ =>
        {
            if (_clock.GetUtcNow().UtcDateTime < liftsAt)
                _world.SetPartnerTrace(BuyerSteamId, TraceKey, context16: 1);
            else
                _world.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);
        });

        var row = await ReloadAsync(id);
        Assert.NotNull(row.SettlementVerifiedAt);
        Assert.InRange(row.SettlementVerifiedAt!.Value,
            liftsAt.AddMinutes(verifiedFromMinutes), liftsAt.AddMinutes(verifiedToMinutes));
        Assert.True(row.SettlementVerifiedAt >= EligibleAt);
        Assert.Null(row.SettlementEscalatedAt);
        Assert.Empty(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    [Fact]
    public async Task ThePairCompletedEarly_SurvivesTheBuyerMovingTheItem_PaidAtEligible()
    {
        // The gap is set below the ten-minute lead, so the pair completes at
        // E − 5 min. The buyer trades the item on at E − 4 min.
        await Context.ConfigureSettingAsync(SettlementSettingsProvider.UnprotectedSecondSightingMinutesKey, "5");
        var id = await SeedDeliveredAsync();

        await RunAsync(id, EligibleAt.AddMinutes(30), _ =>
            _world.SetPartnerTrace(BuyerSteamId, TraceKey,
                context2: _clock.GetUtcNow().UtcDateTime < EligibleAt.AddMinutes(-4) ? 1 : 0));

        var row = await ReloadAsync(id);
        Assert.Equal(EligibleAt.AddMinutes(-10), row.SettlementUnprotectedFirstSeenAt);
        Assert.Equal(EligibleAt.AddMinutes(-5), row.SettlementSightingsCompletedAt);
        Assert.Equal(EligibleAt, row.SettlementVerifiedAt);
        Assert.Null(row.SettlementEscalatedAt);
        Assert.Empty(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        // Nothing was read once the pair was in.
        Assert.Equal(0, await CountReadsAsync(id, after: EligibleAt.AddMinutes(-5)));
    }

    [Fact]
    public async Task AnItemGoneBeforeEligible_ReachesTheAdmin_OnlyAtEligible()
    {
        // Gone from the buyer in every read from E − 10 min on: ten minutes of
        // anomaly are up at E, the first moment anything may be concluded.
        var id = await SeedDeliveredAsync();

        await RunAsync(id, EligibleAt.AddMinutes(5), _ => _world.SetPartnerTrace(BuyerSteamId, TraceKey));

        var row = await ReloadAsync(id);
        Assert.Equal(EligibleAt.AddMinutes(-10), row.SettlementAnomalySeenAt);
        Assert.Equal(EligibleAt, row.SettlementEscalatedAt);
        Assert.Equal(SettlementReviewReasons.AmbiguousDeparture, row.SettlementEscalationReason);
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        Assert.Null(row.SettlementVerifiedAt);
    }

    // ---------------- harness ----------------

    private sealed record Run(List<(DateTime Now, DateTime? EscalatedAt)> EscalatedAtByTick);

    /// <summary>
    /// Tick the real job until <paramref name="end"/> or the row is verified:
    /// every 20 seconds while the fast window can be open, every 5 minutes after
    /// it (the ticks in between would find nothing due).
    /// </summary>
    private async Task<Run> RunAsync(Guid id, DateTime end, Action<int> setWorldBeforeRead)
    {
        var ticks = new List<(DateTime, DateTime?)>();
        while (_clock.GetUtcNow().UtcDateTime <= end)
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            setWorldBeforeRead(await CountReadsAsync(id, after: null));

            await using (var ctx = CreateContext())
            {
                await BuildSettlement(ctx).ExecuteAsync();
            }

            var row = await ReloadAsync(id);
            ticks.Add((now, row.SettlementEscalatedAt));
            if (row.SettlementVerifiedAt is not null) break;
            _clock.Advance(now < EligibleAt.AddMinutes(135) ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes(5));
        }
        return new Run(ticks);
    }

    private SettlementVerificationJob BuildSettlement(AppDbContext ctx) => new(
        ctx,
        new SettlementVerificationService(
            ctx, _world, NullLogger<SettlementVerificationService>.Instance,
            new TradeUrlParser(), _outbox, new SettlementSettingsProvider(ctx), _clock),
        new SettlementSettingsProvider(ctx),
        new NoFlags(),
        new NoReputation(),
        _outbox,
        _clock,
        NullLogger<SettlementVerificationJob>.Instance);

    private async Task<int> CountReadsAsync(Guid id, DateTime? after)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<PartnerInventoryObservation>().AsNoTracking()
            .CountAsync(o => o.TransactionId == id && o.Phase == "SETTLEMENT"
                && (after == null || o.ObservedAt > after));
    }

    private async Task<Transaction> ReloadAsync(Guid id)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id);
    }

    private async Task<Guid> SeedDeliveredAsync()
    {
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = TransactionStatus.ITEM_DELIVERED,
            SellerId = _seller.Id,
            BuyerId = _buyer.Id,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = BuyerSteamId,
            BuyerRefundAddress = BuyerWallet,
            BuyerTradeUrl = "https://steamcommunity.com/tradeoffer/new/"
                + $"?partner={ulong.Parse(BuyerSteamId) - SteamId64ToId32Offset}&token=AbCdEfGh",
            ItemAssetId = ItemAssetId,
            ItemClassId = "310776959",
            ItemInstanceId = "188530139",
            ItemName = "Tec-9 | Groundwater",
            StablecoinType = StablecoinType.USDT,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            SellerPayoutAddress = SellerWallet,
            PaymentTimeoutMinutes = 1440,
            AcceptedAt = DeliveredAt.AddHours(-3),
            Network = BlockchainNetwork.TRON,
            SellerReadyConfirmedAt = DeliveredAt.AddHours(-2),
            PaymentReceivedAt = DeliveredAt.AddHours(-1),
            ItemDeliveredAt = DeliveredAt,
            DeliveryVerifiedAt = DeliveredAt,
            DeliveryEvidence = DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN,
            PayoutEligibleAt = EligibleAt,
            ItemTraceKey = TraceKey,
            ItemTraceConfirmedAt = DeliveredAt.AddHours(-2),
            BuyerTraceBaselineAt = DeliveredAt.AddHours(-2),
            BuyerTraceFirstSeenAt = DeliveredAt,
            BuyerTraceFirstSeenContext = 16,
        };
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
        return transaction.Id;
    }

    // ---------------- fakes ----------------

    private sealed class RecordingOutbox : IOutboxService
    {
        public List<IDomainEvent> Published { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class NoFlags : ITransactionFraudFlagWriter
    {
        public Task StagePreCreateFlagAsync(Guid userId, Guid transactionId, FraudFlagType type, string details, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Unexpected pre-create flag.");
        public Task StageAccountFlagAsync(Guid userId, FraudFlagType type, string details, CancellationToken cancellationToken)
            => throw new InvalidOperationException($"Unexpected account flag {type}.");
    }

    private sealed class NoReputation : ITransactionReputationRefresher
    {
        public Task RefreshAsync(Guid sellerId, Guid? buyerId, bool evaluateCooldown, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task EvaluateNonDeliveryAsync(Guid transactionId, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
