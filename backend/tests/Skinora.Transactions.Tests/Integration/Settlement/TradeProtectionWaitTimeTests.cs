using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.Platform.Application.Wallets;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Delivery;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Transactions.Tests.Helpers;
using Skinora.Transactions.Tests.Integration.Lifecycle;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Skinora.Transactions.Tests.Integration.Settlement;

/// <summary>
/// T172g acceptance criterion 6 — the seller's wait, measured on real SQL Server
/// with the real jobs and a fake clock. Steam's world is modelled minute by
/// minute: the seller's item leaves at the trade, sits in the buyer's protected
/// context (16) for Steam's 7 days and then appears in the unprotected context
/// (2). Each job runs on its own production cadence (delivery poll and the
/// transfer jobs every minute, settlement every 10 seconds) and the time of every
/// step is written to the test output.
/// </summary>
/// <remarks>
/// Not measured here (stated in the output too): Steam's day-boundary margin
/// <c>r</c> after the 7 days (modelled as 0 — the protection lifts exactly 7
/// days after the trade), the real sweep confirmation time (the sweep is
/// confirmed in the tick that queues it) and, with the launch gate closed, the
/// admin's approval time.
/// </remarks>
public class TradeProtectionWaitTimeTests : IntegrationTestBase
{
    static TradeProtectionWaitTimeTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        Skinora.Platform.Infrastructure.Persistence.PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private const string SellerSteamId = "76561198000000710";
    private const string BuyerSteamId = "76561198000000711";
    private const string ItemAssetId = "27348562871";
    private const string SellerWallet = "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567";
    private const string BuyerWallet = "TabcDEFGHJKLMNPQRSTUVWXYZ234567Xyz";
    private const string DepositAddress = "TDepositT172gWait0000000000000000";
    private const string HotWallet = "TXqH2JBkDgGWyCFg4GZzg8eUjG5JMZ7hPL";
    private const ulong SteamId64ToId32Offset = 76561197960265728UL;

    private static readonly string BuyerTradeUrl =
        "https://steamcommunity.com/tradeoffer/new/"
        + $"?partner={ulong.Parse(BuyerSteamId) - SteamId64ToId32Offset}&token=AbCdEfGh";

    private static readonly string TraceKey = FakeSteamInventoryReader.DefaultTraceKeyFor(ItemAssetId);

    // The poll looked at the row at 12:00:00 (seller still holding); the trade
    // is accepted 30 s later — the poll's worst case is a trade just after a look.
    private static readonly DateTime LastPollBeforeTrade = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime TradeAt = LastPollBeforeTrade.AddSeconds(30);

    /// <summary>Steam's day-boundary margin after the 7 days — NOT measured, modelled as 0.</summary>
    private static readonly TimeSpan DayBoundaryMargin = TimeSpan.Zero;
    private static readonly DateTime ProtectionLiftsAt = TradeAt.AddDays(7) + DayBoundaryMargin;

    private readonly ITestOutputHelper _output;
    private User _seller = null!;
    private User _buyer = null!;
    private FakeTimeProvider _clock = null!;
    private readonly RecordingOutbox _outbox = new();
    private readonly RecordingTransfers _transfers = new();

    public TradeProtectionWaitTimeTests(ITestOutputHelper output) => _output = output;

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
        _clock = new FakeTimeProvider(new DateTimeOffset(LastPollBeforeTrade));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Seller_Wait_From_Trade_To_Payout(bool autoSendEnabled)
    {
        await Context.ConfigureSettingAsync(OutboundApprovalGate.AutoSendKey, autoSendEnabled ? "true" : "false");
        var id = await SeedPaidTransactionAsync();

        DateTime? sweepQueuedAt = null, sweepConfirmedAt = null, payoutRowAt = null, broadcastAt = null;
        var settlementReads = new List<(DateTime At, string Context)>();
        var end = TradeAt.AddDays(9);

        // First tick is the minute after the pre-trade look.
        _clock.SetUtcNow(new DateTimeOffset(LastPollBeforeTrade.AddMinutes(1)));
        while (_clock.GetUtcNow().UtcDateTime < end)
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            var world = WorldAt(now);

            await using (var ctx = CreateContext())
            {
                await BuildPoll(ctx, world).ExecuteAsync();
            }

            await using (var ctx = CreateContext())
            {
                await new SweepQueueJob(ctx, new OneHotWallet(), _clock, NullLogger<SweepQueueJob>.Instance)
                    .ExecuteAsync();
                var sweep = await ctx.Set<BlockchainTransaction>()
                    .FirstOrDefaultAsync(b => b.TransactionId == id && b.Type == BlockchainTransactionType.SWEEP);
                if (sweep is not null && sweepQueuedAt is null)
                {
                    sweepQueuedAt = sweep.CreatedAt;
                    // NOT MEASURED: the real sweep (activation, Energy, blocks).
                    // Confirmed in the same tick, so the payout's own wait shows.
                    sweep.TxHash = "sweep" + Guid.NewGuid().ToString("N");
                    sweep.Status = BlockchainTransactionStatus.CONFIRMED;
                    sweep.BlockNumber = 1_000_100L;
                    sweep.ConfirmationCount = 20;
                    sweep.ConfirmedAt = now;
                    await ctx.SaveChangesAsync();
                    sweepConfirmedAt = now;
                }
            }

            await using (var ctx = CreateContext())
            {
                await BuildPayoutQueue(ctx).ExecuteAsync();
                var payout = await ctx.Set<BlockchainTransaction>().AsNoTracking()
                    .FirstOrDefaultAsync(b => b.TransactionId == id && b.Type == BlockchainTransactionType.SELLER_PAYOUT);
                if (payout is not null) payoutRowAt ??= payout.CreatedAt;
            }

            await using (var ctx = CreateContext())
            {
                await BuildDispatch(ctx).ExecuteAsync();
                if (broadcastAt is null && _transfers.Broadcasts.Count > 0) broadcastAt = now;
            }

            // Stop once the outcome is in: sent, or an hour of an unapproved row.
            if (broadcastAt is not null) break;
            if (payoutRowAt is { } queued && now >= queued.AddHours(1)) break;

            // The settlement ticks of this minute (SettlementVerificationJob.Cron
            // = "*/10 * * * * *"); the clock only runs forward, so they come last.
            var row = await ReloadAsync(id);
            for (var second = 0; second < 60 && row.PayoutEligibleAt is not null && row.SettlementVerifiedAt is null; second += 10)
            {
                var tickAt = now.AddSeconds(second);
                _clock.SetUtcNow(new DateTimeOffset(tickAt));
                await using var ctx = CreateContext();
                await BuildSettlement(ctx, WorldAt(tickAt)).ExecuteAsync();
                row = await ReloadAsync(id);
                if (row.SettlementCheckedAt == tickAt)
                    settlementReads.Add((tickAt, tickAt < ProtectionLiftsAt ? "16" : "2"));
            }

            // Nothing can move while the delivered row waits for its fast window.
            var next = now.AddMinutes(1);
            if (row.Status == TransactionStatus.ITEM_DELIVERED
                && row.SettlementVerifiedAt is null
                && row.PayoutEligibleAt is { } eligible
                && next < eligible.AddMinutes(-12))
            {
                next = new DateTime(eligible.Year, eligible.Month, eligible.Day, eligible.Hour, eligible.Minute, 0, DateTimeKind.Utc)
                    .AddMinutes(-12);
            }
            _clock.SetUtcNow(new DateTimeOffset(next));
        }

        var final = await ReloadAsync(id);
        var deliveredAt = final.DeliveryVerifiedAt!.Value;
        var eligibleAt = final.PayoutEligibleAt!.Value;
        var firstSighting = final.SettlementUnprotectedFirstSeenAt!.Value;
        var verifiedAt = final.SettlementVerifiedAt!.Value;

        var lines = new List<string>
        {
            $"Wait-time measurement — outbound.auto_send_enabled = {autoSendEnabled.ToString().ToLowerInvariant()}",
            $"trade accepted at Steam          {TradeAt:yyyy-MM-dd HH:mm:ss}",
            $"protection lifts (7 d + r, r=0)  {ProtectionLiftsAt:yyyy-MM-dd HH:mm:ss}",
            Row("1 trade -> delivery verified (poll)", TradeAt, deliveredAt),
            Row("2 delivery -> PayoutEligibleAt (setting)", deliveredAt, eligibleAt),
            Row("3 eligible -> first context-2 sighting", eligibleAt, firstSighting),
            Row("4 first -> second sighting = verified", firstSighting, verifiedAt),
            Row("5 verified -> sweep queued", verifiedAt, sweepQueuedAt!.Value),
            Row("6 sweep queued -> confirmed (FAKED, not measured)", sweepQueuedAt.Value, sweepConfirmedAt!.Value),
            Row("7 sweep confirmed -> SELLER_PAYOUT row", sweepConfirmedAt.Value, payoutRowAt!.Value),
            broadcastAt is { } sent
                ? Row("8 payout row -> broadcast", payoutRowAt.Value, sent)
                : "8 payout row -> broadcast                       not sent after 1 h: waits for admin approval (AD41, human time, not measured)",
            Row("TOTAL trade -> SELLER_PAYOUT row", TradeAt, payoutRowAt.Value),
            broadcastAt is { } sent2
                ? Row("TOTAL trade -> broadcast", TradeAt, sent2)
                : "TOTAL trade -> broadcast                        + admin approval time (not measured)",
            "settlement reads: " + string.Join(", ", settlementReads.GroupBy(r => r.Context)
                .Select(g => $"{g.Count()} in ctx {g.Key} ({g.Min(r => r.At):MM-dd HH:mm:ss} .. {g.Max(r => r.At):HH:mm:ss})")),
            "NOT measured: Steam day-boundary margin r (modelled 0), real sweep time (faked 0), admin approval time (gate closed).",
        };
        foreach (var line in lines) _output.WriteLine(line);

        // The measured shape — a regression in any component moves these.
        Assert.Equal(DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN, final.DeliveryEvidence);
        Assert.Equal(16, final.BuyerTraceFirstSeenContext);
        Assert.InRange(deliveredAt - TradeAt, TimeSpan.Zero, TimeSpan.FromSeconds(DeliveryPollingOptionsRecheck + 60));
        Assert.Equal(TimeSpan.FromDays(7), eligibleAt - deliveredAt);
        Assert.InRange(firstSighting - ProtectionLiftsAt, TimeSpan.Zero, TimeSpan.FromSeconds(20));
        Assert.InRange(verifiedAt - firstSighting, TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(620));
        Assert.True(verifiedAt >= eligibleAt);
        // Within one minute each: production runs these jobs every minute in no fixed order.
        Assert.InRange(sweepQueuedAt.Value - verifiedAt, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        Assert.InRange(payoutRowAt.Value - sweepConfirmedAt.Value, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        Assert.InRange(payoutRowAt.Value - TradeAt, TimeSpan.FromDays(7), TimeSpan.FromDays(7) + TimeSpan.FromMinutes(13));
        // Every 20 s from ten minutes before eligible until the pair is in. The poll
        // found the trade 9.5 min late here, so protection ends early in the window.
        Assert.InRange(settlementReads[0].At - eligibleAt, TimeSpan.FromMinutes(-10), TimeSpan.FromSeconds(-590));
        Assert.All(settlementReads.Zip(settlementReads.Skip(1)),
            pair => Assert.Equal(TimeSpan.FromSeconds(20), pair.Second.At - pair.First.At));
        Assert.InRange(settlementReads.Count, 32, 34);
        if (autoSendEnabled)
        {
            Assert.InRange(broadcastAt!.Value - payoutRowAt.Value, TimeSpan.Zero, TimeSpan.FromMinutes(1));
            Assert.Equal(final.Id, (await ReloadPayoutAsync(id)).TransactionId);
        }
        else
        {
            Assert.Null(broadcastAt);
            Assert.Empty(_transfers.Broadcasts);
            Assert.Equal(BlockchainTransactionStatus.PENDING, (await ReloadPayoutAsync(id)).Status);
        }
    }

    private static int DeliveryPollingOptionsRecheck => new DeliveryPollingOptions().RecheckSeconds;

    private static string Row(string label, DateTime from, DateTime to)
    {
        var span = (to - from).Duration();
        var text = (to < from ? "-" : "") + (span.TotalDays >= 1
            ? $"{(int)span.TotalDays} d {span.Hours:00} h {span.Minutes:00} min {span.Seconds:00} s"
            : $"{(int)span.TotalHours:00} h {span.Minutes:00} min {span.Seconds:00} s");
        return $"{label,-48}{text}   ({from:MM-dd HH:mm:ss} -> {to:MM-dd HH:mm:ss})";
    }

    /// <summary>Steam's state at <paramref name="now"/>: the seller holds the item until the trade, then it is the buyer's — protected for 7 days.</summary>
    private static FakeSteamInventoryReader WorldAt(DateTime now)
    {
        var world = new FakeSteamInventoryReader();
        if (now < TradeAt)
        {
            world.Register(SellerSteamId, new InventoryItemSnapshot(
                AssetId: ItemAssetId, ClassId: "310776959", InstanceId: "188530139",
                Name: "Tec-9 | Groundwater", MarketHashName: "Tec-9 | Groundwater (Factory New)",
                IconUrl: null, Exterior: "Factory New", Type: "Pistol", InspectLink: null, IsTradeable: true));
        }
        else if (now < ProtectionLiftsAt)
        {
            world.SetPartnerTrace(BuyerSteamId, TraceKey, context16: 1);
        }
        else
        {
            world.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);
        }
        return world;
    }

    private async Task<Guid> SeedPaidTransactionAsync()
    {
        var paidAt = LastPollBeforeTrade.AddHours(-1);
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = TransactionStatus.PAYMENT_RECEIVED,
            SellerId = _seller.Id,
            BuyerId = _buyer.Id,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = BuyerSteamId,
            BuyerRefundAddress = BuyerWallet,
            BuyerTradeUrl = BuyerTradeUrl,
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
            AcceptedAt = paidAt.AddHours(-2),
            Network = BlockchainNetwork.TRON,
            SellerReadyConfirmedAt = paidAt.AddHours(-1),
            PaymentReceivedAt = paidAt,
            DeliveryDeadline = LastPollBeforeTrade.AddHours(6),
            DeliveryEvidence = DeliveryEvidence.NONE,
            DeliveryPolledAt = LastPollBeforeTrade,
            ItemTraceKey = TraceKey,
            ItemTraceConfirmedAt = paidAt.AddHours(-1),
            BuyerTraceBaselineAt = paidAt.AddHours(-1),
        };
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();

        var deposit = new PaymentAddress
        {
            Id = Guid.NewGuid(),
            TransactionId = transaction.Id,
            Network = BlockchainNetwork.TRON,
            Address = DepositAddress,
            HdWalletIndex = 7100,
            ExpectedAmount = 102m,
            ExpectedToken = StablecoinType.USDT,
            MonitoringStatus = MonitoringStatus.STOPPED,

        };
        Context.Set<PaymentAddress>().Add(deposit);
        await Context.SaveChangesAsync();

        Context.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transaction.Id,
            PaymentAddressId = deposit.Id,
            Network = BlockchainNetwork.TRON,
            Type = BlockchainTransactionType.BUYER_PAYMENT,
            TxHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            EventIndex = 0,
            FromAddress = BuyerWallet,
            ToAddress = DepositAddress,
            Amount = 102m,
            Token = StablecoinType.USDT,
            Status = BlockchainTransactionStatus.CONFIRMED,
            BlockNumber = 1_000_000L,
            ConfirmationCount = 20,
            ConfirmedAt = paidAt,
            CreatedAt = paidAt,
        });
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
        return transaction.Id;
    }

    private async Task<Transaction> ReloadAsync(Guid id)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id);
    }

    private async Task<BlockchainTransaction> ReloadPayoutAsync(Guid id)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().AsNoTracking()
            .SingleAsync(b => b.TransactionId == id && b.Type == BlockchainTransactionType.SELLER_PAYOUT);
    }

    // ---------------- the real jobs ----------------

    private DeliveryPollingJob BuildPoll(AppDbContext ctx, FakeSteamInventoryReader world) => new(
        ctx,
        world,
        new DeliveryVerificationService(
            ctx, world, NullLogger<DeliveryVerificationService>.Instance, _clock, new TradeUrlParser(), _outbox),
        new SettlementSettingsProvider(ctx),
        _outbox,
        Options.Create(new DeliveryPollingOptions()),
        NullLogger<DeliveryPollingJob>.Instance,
        _clock);

    private SettlementVerificationJob BuildSettlement(AppDbContext ctx, FakeSteamInventoryReader world) => new(
        ctx,
        new SettlementVerificationService(
            ctx, world, NullLogger<SettlementVerificationService>.Instance,
            new TradeUrlParser(), _outbox, new SettlementSettingsProvider(ctx), _clock),
        new SettlementSettingsProvider(ctx),
        new NoFlags(),
        new NoReputation(),
        _outbox,
        _clock,
        NullLogger<SettlementVerificationJob>.Instance);

    private SellerPayoutQueueJob BuildPayoutQueue(AppDbContext ctx) => new(
        ctx,
        GasFeeSettingsBackedNetworkSettings.NewRefundDecisionService(new FixedGasFeeSettings()),
        new FixedGasFee(),
        _outbox,
        _clock,
        NullLogger<SellerPayoutQueueJob>.Instance);

    private OutgoingTransferDispatchJob BuildDispatch(AppDbContext ctx) => new(
        ctx,
        new StubActiveDisputeReader(),
        new FakeBlockchainServiceRegistry().With(BlockchainNetwork.TRON, transfers: _transfers),
        AlwaysHealthyBlockchainNetworks.Instance,
        new OneMinuteRetryPolicy(),
        _outbox,
        StablecoinContractRegistry.FromOptions(new StablecoinContractOptions()),
        new BlockchainNetworkSettingsProvider(ctx),
        NullOutboundQueueObserver.Instance,
        new OneHotWallet(),
        NullDepositRefundLimitObserver.Instance,
        NullOutboundDispatchPauseObserver.Instance,
        _clock,
        NullLogger<OutgoingTransferDispatchJob>.Instance);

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

    private sealed class OneHotWallet : IPlatformWalletAddressProvider
    {
        public string? HotWalletAddress => HotWallet;
        public string? ColdWalletAddress => null;
        public PlatformWalletAddresses For(BlockchainNetwork network) => new(network, HotWallet, null);
    }

    private sealed class FixedGasFee : IChargedGasFeeResolver
    {
        public Task<ResolvedGasFee> ResolveRefundFeeAsync(
            BlockchainNetwork network, string? fromDepositAddress, string toAddress, decimal amount,
            StablecoinType token, CancellationToken cancellationToken)
            => Task.FromResult(new ResolvedGasFee(0.50m, GasFeeSource.RuntimeEstimate));

        public Task<ResolvedGasFee> ResolveHotWalletRefundFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken)
            => Task.FromResult(new ResolvedGasFee(0.50m, GasFeeSource.RuntimeEstimate));

        public Task<ResolvedGasFee> ResolvePayoutFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken)
            => Task.FromResult(new ResolvedGasFee(0.50m, GasFeeSource.RuntimeEstimate));
    }

    private sealed class FixedGasFeeSettings : IGasFeeSettingsProvider
    {
        public Task<GasFeeSettings> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new GasFeeSettings(
                ProtectionRatio: 0.10m,
                MinRefundThresholdRatio: 2m,
                RefundGasFeeEstimateUsdt: 0.50m,
                PayoutGasFeeEstimateUsdt: 0.50m,
                MaxChargedGasFeeUsdt: 10m));
    }

    private sealed class OneMinuteRetryPolicy : ITransferRetryPolicy
    {
        public Task<int> GetMaxAttemptsAsync(CancellationToken cancellationToken) => Task.FromResult(4);

        public Task<TimeSpan?> GetRetryDelayAsync(int retryCount, CancellationToken cancellationToken) =>
            Task.FromResult<TimeSpan?>(TimeSpan.FromMinutes(1));
    }

    private sealed class RecordingTransfers : IBlockchainTransferClient
    {
        public List<TransferBroadcastRequest> Broadcasts { get; } = [];

        public Task<TransferBroadcastResult> BroadcastAsync(
            TransferBroadcastRequest request, CancellationToken cancellationToken)
        {
            Broadcasts.Add(request);
            return Task.FromResult(new TransferBroadcastResult(
                TransferBroadcastStatus.Success, "tron-sent-" + Broadcasts.Count, null, null));
        }

        public Task<TransferStatusResult> GetStatusAsync(string txHash, CancellationToken cancellationToken) =>
            Task.FromResult(new TransferStatusResult(TransferStatusOutcome.Pending, null, null, null, null));

        public Task<TransferStatusResult> GetStatusAsync(
            string txHash, TransferStatusExpectation? expected, CancellationToken cancellationToken) =>
            GetStatusAsync(txHash, cancellationToken);

        public Task<TransferVerifyResult> VerifyTransferAsync(
            TransferVerifyRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new TransferVerifyResult(TransferVerifyOutcome.Match, 1));
    }
}
