using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Skinora.API.Outbox;
using Skinora.API.Services;
using Skinora.API.Services.OutboundApprovals;
using Skinora.API.Tests.Common;
using Skinora.Disputes.Application.Admin;
using Skinora.Disputes.Application.AutoCheckers;
using Skinora.Disputes.Application.Disputes;
using Skinora.Disputes.Domain.Entities;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Application.Wallets;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.PostCancel;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T172t — ortak sahne: teslimi doğrulanmış, sweep'i onaylanmış ve ödeme satırı
/// yazılmış bir işlem; gerçek itiraz, yönetici kararı, iade ve gönderim
/// servisleriyle, migration uygulanmış SQL Server şemasında. Zincir yerine
/// kayıt tutan bir istemci durur (hiçbir ağa istek gitmez).
/// </summary>
public abstract class PayoutRefundScenario : IntegrationTestBase
{
    protected const string TronHot = "TJCnKsPa7y5okkXvQAidZBzqx3QyQ6sxMW";
    protected const string TronBuyer = "TJRabPrwbZy45sbavfcjinPJC18kjpRTv8";
    protected const string EvmBuyer = "0x1111111111111111111111111111111111111111";
    protected const string OverrideReason = "Steam Support kaydı takasın geri alındığını gösteriyor.";

    protected override bool UseMigrations => true;

    static PayoutRefundScenario() => RegisterAllModules();

    protected static readonly DateTimeOffset Start = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    protected readonly FakeTimeProvider Clock = new(Start);
    protected readonly RecordingChain Chain = new();
    protected User Seller = null!;
    protected User Buyer = null!;
    protected User Admin = null!;
    protected readonly StubPlatformWalletAddressProvider Wallets = new();
    private int _seq;

    protected static readonly IStablecoinContractRegistry Contracts =
        StablecoinContractRegistry.FromOptions(new StablecoinContractOptions());

    protected override async Task SeedAsync(AppDbContext context)
    {
        Seller = new User { Id = Guid.NewGuid(), SteamId = "76561198000001721", SteamDisplayName = "T172t Seller" };
        Buyer = new User { Id = Guid.NewGuid(), SteamId = "76561198000001722", SteamDisplayName = "T172t Buyer" };
        Admin = new User { Id = Guid.NewGuid(), SteamId = "76561198000001723", SteamDisplayName = "T172t Admin" };
        context.Set<User>().AddRange(Seller, Buyer, Admin);
        await context.SaveChangesAsync();

        Wallets.HotWalletAddress = TronHot;
        Wallets.Pairs[BlockchainNetwork.ETHEREUM] =
            new PlatformWalletAddresses(BlockchainNetwork.ETHEREUM, EvmChecksummed, null);
    }

    /// <summary>ITEM_DELIVERED + settlement verified + payment and sweep CONFIRMED.</summary>
    protected async Task<Transaction> SeedDeliveredAsync(
        BlockchainNetwork network, TransactionStatus status = TransactionStatus.ITEM_DELIVERED, bool swept = true)
    {
        await using var ctx = CreateContext();
        var now = Start.UtcDateTime;
        var seq = ++_seq;
        var tx = NewTransaction(Seller.Id, status, network);
        tx.BuyerId = Buyer.Id;
        tx.TargetBuyerSteamId = Buyer.SteamId;
        tx.BuyerRefundAddress = network == BlockchainNetwork.TRON ? TronBuyer : EvmBuyer;
        tx.SellerPayoutAddress = network == BlockchainNetwork.TRON ? SellerWallet : EvmLower2;
        tx.AcceptedAt = now.AddDays(-9);
        tx.PaymentReceivedAt = now.AddDays(-9);
        tx.ItemDeliveredAt = now.AddDays(-8);
        tx.DeliveryVerifiedAt = now.AddDays(-8);
        tx.PayoutEligibleAt = now.AddHours(-1);
        tx.SettlementVerifiedAt = now.AddHours(-1);
        if (TransactionStatusSets.Cancelled.Contains(status))
        {
            tx.CancelledBy = CancelledByType.ADMIN;
            tx.CancelReason = "T172t test";
            tx.CancelledAt = now;
        }
        ctx.Set<Transaction>().Add(tx);
        await ctx.SaveChangesAsync();

        var deposit = NewPaymentAddress(tx.Id, network, DepositAddress(network, seq), seq);
        ctx.Set<PaymentAddress>().Add(deposit);
        await ctx.SaveChangesAsync();

        var payment = NewInbound(tx.Id, deposit.Id, network, Hash(network));
        payment.Status = BlockchainTransactionStatus.CONFIRMED;
        payment.ConfirmationCount = 20;
        payment.BlockNumber = 1;
        payment.ConfirmedAt = now.AddDays(-9);
        payment.ToAddress = deposit.Address;
        ctx.Set<BlockchainTransaction>().Add(payment);
        if (swept) ctx.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            PaymentAddressId = deposit.Id,
            Network = network,
            Type = BlockchainTransactionType.SWEEP,
            TxHash = Hash(network),
            FromAddress = deposit.Address,
            ToAddress = network == BlockchainNetwork.TRON ? TronHot : EvmLower,
            Amount = 51m,
            Token = StablecoinType.USDT,
            Status = BlockchainTransactionStatus.CONFIRMED,
            ConfirmationCount = 20,
            BlockNumber = 2,
            ConfirmedAt = now,
            CreatedAt = now,
        });
        await ctx.SaveChangesAsync();
        return tx;
    }

    /// <summary>The payout as <c>SellerPayoutQueueJob</c> writes it: PENDING, no sender, not approved.</summary>
    protected Task<BlockchainTransaction> SeedPayoutAsync(
        Transaction tx, Action<BlockchainTransaction>? customise = null) =>
        SeedOutboundAsync(tx, BlockchainTransactionType.SELLER_PAYOUT, tx.SellerPayoutAddress!, 49.5m, customise);

    protected Task<BlockchainTransaction> SeedRefundAsync(
        Transaction tx, Action<BlockchainTransaction>? customise = null) =>
        SeedOutboundAsync(tx, BlockchainTransactionType.BUYER_REFUND, tx.BuyerRefundAddress!, 50.5m, customise);

    private async Task<BlockchainTransaction> SeedOutboundAsync(
        Transaction tx, BlockchainTransactionType type, string to, decimal amount,
        Action<BlockchainTransaction>? customise)
    {
        await using var ctx = CreateContext();
        var row = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            Network = tx.Network!.Value,
            Type = type,
            FromAddress = string.Empty,
            ToAddress = to,
            Amount = amount,
            Token = StablecoinType.USDT,
            GasFee = 0.5m,
            Status = BlockchainTransactionStatus.PENDING,
            CreatedAt = Start.UtcDateTime.AddSeconds(++_seq),
        };
        customise?.Invoke(row);
        ctx.Set<BlockchainTransaction>().Add(row);
        await ctx.SaveChangesAsync();
        return row;
    }

    // ---------------- the real services ----------------

    protected DisputeService Disputes(AppDbContext ctx, Func<Task>? duringAutoCheck = null)
    {
        var checker = new EscalatingChecker(duringAutoCheck);
        return new DisputeService(ctx, new OutboxService(ctx), checker, checker, checker, Clock);
    }

    protected AdminDisputeService Rulings(AppDbContext ctx) =>
        new(ctx, new OutboxService(ctx), new AuditLogger(ctx, Clock), Clock);

    protected AdminTransactionService Holds(AppDbContext ctx)
    {
        var scheduling = Mock.Of<ITimeoutSchedulingService>();
        return new AdminTransactionService(
            ctx, new OutboxService(ctx), new AuditLogger(ctx, Clock), scheduling,
            new TimeoutFreezeService(ctx, Mock.Of<IBackgroundJobScheduler>(), scheduling, Clock),
            Mock.Of<IPostCancelMonitorStarter>(), Clock);
    }

    protected OutboundApprovalService Approvals(AppDbContext ctx) =>
        new(ctx, new ActiveDisputeReader(ctx), Contracts, new BlockchainNetworkSettingsProvider(ctx), Clock, NullLogger<OutboundApprovalService>.Instance);

    protected OutgoingTransferDispatchJob Dispatcher(
        AppDbContext ctx, IBlockchainTransferClient? chain = null, IOutboundQueueObserver? queue = null) =>
        new(
            ctx,
            new ActiveDisputeReader(ctx),
            new FakeBlockchainServiceRegistry()
                .With(BlockchainNetwork.TRON, transfers: chain ?? Chain)
                .With(BlockchainNetwork.ETHEREUM, transfers: chain ?? Chain),
            AlwaysHealthyBlockchainNetworks.Instance,
            new OneMinuteRetryPolicy(),
            new OutboxService(ctx),
            Contracts,
            new BlockchainNetworkSettingsProvider(ctx),
            queue ?? NullOutboundQueueObserver.Instance,
            Wallets,
            NullDepositRefundLimitObserver.Instance,
            NullOutboundDispatchPauseObserver.Instance,
            Clock,
            NullLogger<OutgoingTransferDispatchJob>.Instance,
            MoneyAlarms);

    /// <summary>Kinds of the money alarms the dispatcher raised.</summary>
    protected RecordingMoneyAlarms MoneyAlarms { get; } = new();

    protected sealed class RecordingMoneyAlarms : IAdminMoneyAlarmObserver
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Kinds { get; } = new();

        public void Raised(string kind) => Kinds.Enqueue(kind);
    }

    protected PaymentRefundToBuyerConsumer RefundConsumer(AppDbContext ctx) =>
        new(
            ctx,
            new FixedGasFee(),
            new RefundDecisionService(new GasFeeSettingsProvider(ctx), new BlockchainNetworkSettingsProvider(ctx)),
            new RefundBlockedAlertService(new AuditLogger(ctx, Clock), new OutboxService(ctx), Clock),
            new OutboxService(ctx),
            Clock,
            NullLogger<PaymentRefundToBuyerConsumer>.Instance);

    // ---------------- one-line steps ----------------

    protected async Task DispatchAsync()
    {
        await using var ctx = CreateContext();
        await Dispatcher(ctx).ExecuteAsync();
    }

    /// <summary>The chain reverts every broadcast hash and the real confirmation job reads it.</summary>
    protected async Task RevertBroadcastsOnChainAsync()
    {
        Chain.Status = new TransferStatusResult(TransferStatusOutcome.Failed, 100, 20, "REVERT", null);
        await using var ctx = CreateContext();
        await new OutgoingTransferConfirmationJob(
                ctx,
                new FakeBlockchainServiceRegistry()
                    .With(BlockchainNetwork.TRON, transfers: Chain)
                    .With(BlockchainNetwork.ETHEREUM, transfers: Chain),
                AlwaysHealthyBlockchainNetworks.Instance, new OutboxService(ctx), Contracts, Wallets,
                Clock, NullLogger<OutgoingTransferConfirmationJob>.Instance)
            .ExecuteAsync();
    }

    protected async Task<Guid> OpenDisputeAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        var outcome = await Disputes(ctx).OpenAsync(
            Buyer.Id, tx.Id, new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None);
        Assert.Equal(OpenDisputeStatus.Opened, outcome.Status);
        return await ctx.Set<Dispute>().Where(d => d.TransactionId == tx.Id).Select(d => d.Id).SingleAsync();
    }

    protected async Task<ApplyEmergencyHoldOutcome> HoldAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        return await Holds(ctx).ApplyEmergencyHoldAsync(
            Admin.Id, tx.Id, new ApplyEmergencyHoldRequest("İnceleme için donduruldu."), null, CancellationToken.None);
    }

    protected async Task ReleaseHoldAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        var outcome = await Holds(ctx).ReleaseEmergencyHoldAsync(
            Admin.Id, tx.Id, new ReleaseEmergencyHoldRequest(EmergencyHoldReleaseAction.RESUME, "Devam."),
            null, CancellationToken.None);
        Assert.Equal(ReleaseEmergencyHoldStatus.Released, outcome.Status);
    }

    /// <summary>An ESCALATED dispute row; <paramref name="flag"/> false leaves <c>HasActiveDispute</c> wrongly off.</summary>
    protected async Task<Guid> SeedEscalatedDisputeAsync(
        Transaction tx, bool flag = true, DisputeType type = DisputeType.WRONG_ITEM)
    {
        await using var ctx = CreateContext();
        var dispute = new Dispute
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            OpenedByUserId = Buyer.Id,
            Type = type,
            Status = DisputeStatus.ESCALATED,
            CreatedAt = Start.UtcDateTime,
            UpdatedAt = Start.UtcDateTime,
        };
        ctx.Set<Dispute>().Add(dispute);
        await ctx.SaveChangesAsync();
        if (flag)
        {
            await ctx.Set<Transaction>().Where(t => t.Id == tx.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.HasActiveDispute, true));
        }
        return dispute.Id;
    }

    protected async Task<int> CountAuditAsync(AuditAction action)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<AuditLog>().CountAsync(a => a.Action == action);
    }

    protected async Task<AdminResolveDisputeOutcome> RuleAsync(Guid disputeId, DisputeResolutionOutcome outcome)
    {
        await using var ctx = CreateContext();
        return await Rulings(ctx).ResolveAsync(
            Admin.Id, disputeId,
            new AdminResolveDisputeRequest(outcome, "Yönetici notu.", OverrideReason),
            "10.0.0.7", CancellationToken.None);
    }

    protected async Task<ApprovalResult> ApproveAsync(Guid rowId)
    {
        await using var ctx = CreateContext();
        return await Approvals(ctx).ApproveAsync(Admin.Id, rowId, "10.0.0.7", CancellationToken.None);
    }

    /// <summary>Delivers the ruling's refund event to the real consumer, as the outbox would.</summary>
    protected async Task RunRefundConsumerAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        await RefundConsumer(ctx).Handle(
            new PaymentRefundToBuyerRequestedEvent(
                Guid.NewGuid(), tx.Id, Buyer.Id, tx.BuyerRefundAddress!, Clock.GetUtcNow().UtcDateTime),
            CancellationToken.None);
    }

    protected async Task<BlockchainTransaction> ReloadRowAsync(Guid id)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().AsNoTracking().SingleAsync(b => b.Id == id);
    }

    protected async Task<Transaction> ReloadAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == tx.Id);
    }

    protected async Task<BlockchainTransaction?> FindRowAsync(Transaction tx, BlockchainTransactionType type)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().AsNoTracking()
            .SingleOrDefaultAsync(b => b.TransactionId == tx.Id && b.Type == type);
    }

    protected async Task SetSettingAsync(string key, string value)
    {
        await using var ctx = CreateContext();
        Assert.Equal(1, await ctx.Set<SystemSetting>().Where(s => s.Key == key)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Value, value)));
    }

    protected static string Hash(BlockchainNetwork network) =>
        (network == BlockchainNetwork.TRON ? string.Empty : "0x")
        + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    private static string DepositAddress(BlockchainNetwork network, int seq) =>
        network == BlockchainNetwork.TRON
            ? $"TDepositT172t{seq:D21}"
            : "0x" + seq.ToString("x").PadLeft(40, 'd');

    /// <summary>Every open dispute lands ESCALATED, so an admin can rule on it.</summary>
    private sealed class EscalatingChecker(Func<Task>? during)
        : IPaymentDisputeAutoChecker, IDeliveryDisputeAutoChecker, IWrongItemDisputeAutoChecker
    {
        public async Task<AutoCheckResult> CheckAsync(Transaction transaction, CancellationToken cancellationToken)
        {
            if (during is not null) await during();
            return new AutoCheckResult(false, true, "wrong_item.mismatch", false, false);
        }

        public Task<AutoCheckResult> CheckWithTxHashAsync(
            Transaction transaction, string txHash, CancellationToken cancellationToken) =>
            CheckAsync(transaction, cancellationToken);
    }

    private sealed class OneMinuteRetryPolicy : ITransferRetryPolicy
    {
        public Task<int> GetMaxAttemptsAsync(CancellationToken cancellationToken) => Task.FromResult(4);

        public Task<TimeSpan?> GetRetryDelayAsync(int retryCount, CancellationToken cancellationToken) =>
            Task.FromResult<TimeSpan?>(TimeSpan.FromMinutes(1));
    }

    private sealed class FixedGasFee : IChargedGasFeeResolver
    {
        private static Task<ResolvedGasFee> Fee() =>
            Task.FromResult(new ResolvedGasFee(0.5m, GasFeeSource.RuntimeEstimate));

        public Task<ResolvedGasFee> ResolveRefundFeeAsync(
            BlockchainNetwork network, string? fromDepositAddress, string toAddress, decimal amount,
            StablecoinType token, CancellationToken cancellationToken) => Fee();

        public Task<ResolvedGasFee> ResolveHotWalletRefundFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken) => Fee();

        public Task<ResolvedGasFee> ResolvePayoutFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken) => Fee();
    }

    /// <summary>Records every transfer handed to the signer; answers what the test says (default: sent).</summary>
    protected sealed class RecordingChain : IBlockchainTransferClient
    {
        private readonly object _gate = new();
        private readonly List<TransferBroadcastRequest> _sent = [];

        public IReadOnlyList<TransferBroadcastRequest> Sent
        {
            get { lock (_gate) return _sent.ToList(); }
        }

        /// <summary>Runs after the request reached the signer, before the answer comes back.</summary>
        public Func<TransferBroadcastRequest, Task>? OnBroadcast { get; set; }

        public Func<TransferBroadcastRequest, TransferBroadcastResult>? Answer { get; set; }

        public async Task<TransferBroadcastResult> BroadcastAsync(
            TransferBroadcastRequest request, CancellationToken cancellationToken)
        {
            lock (_gate) _sent.Add(request);
            if (OnBroadcast is not null) await OnBroadcast(request);
            return Answer?.Invoke(request) ?? new TransferBroadcastResult(
                TransferBroadcastStatus.Success,
                "0x" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), null, null);
        }

        /// <summary>What the chain says about every hash (default: not final yet).</summary>
        public TransferStatusResult Status { get; set; } = new(TransferStatusOutcome.Pending, null, null, null, null);

        public Task<TransferStatusResult> GetStatusAsync(string txHash, CancellationToken cancellationToken) =>
            Task.FromResult(Status);

        public Task<TransferStatusResult> GetStatusAsync(
            string txHash, TransferStatusExpectation? expected, CancellationToken cancellationToken) =>
            GetStatusAsync(txHash, cancellationToken);
    }
}
