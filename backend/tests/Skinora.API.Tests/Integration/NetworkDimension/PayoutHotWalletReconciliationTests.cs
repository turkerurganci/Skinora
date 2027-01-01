using Microsoft.EntityFrameworkCore;
using Skinora.Disputes.Application.Disputes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.Outbox;
using Skinora.API.Services.Reconciliation;
using Skinora.API.Tests.Common;
using Skinora.Platform.Application.Wallets;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Reconciliation;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T172c (⚠ PARA) — a confirmed seller payout is the hot wallet's outflow in
/// the reconciliation, on the migrated SQL Server schema, on both networks:
/// the real dispatcher records the payout's sender (the network's hot wallet,
/// canonical), and a payout queued before T172c — whose sender was never
/// written — still counts, on its own network only. Before T172c every
/// confirmed payout was missing from the hot wallet's expected balance and the
/// first round after it reported a false mismatch.
/// </summary>
public class PayoutHotWalletReconciliationTests : IntegrationTestBase
{
    protected override bool UseMigrations => true;

    static PayoutHotWalletReconciliationTests() => RegisterAllModules();

    private const string TronHot = "TJCnKsPa7y5okkXvQAidZBzqx3QyQ6sxMW";
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Start);
    private readonly SucceedingTransfers _tron = new("tron");
    private readonly SucceedingTransfers _ethereum = new("0xeth");
    private readonly StubPlatformWalletAddressProvider _wallets = new();
    private User _seller = null!;
    private int _seq;

    private static readonly IStablecoinContractRegistry Contracts =
        StablecoinContractRegistry.FromOptions(new StablecoinContractOptions());

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User { Id = Guid.NewGuid(), SteamId = "76561198000001721", SteamDisplayName = "T172c Seller" };
        context.Set<User>().Add(_seller);
        await context.SaveChangesAsync();
        // The approval gate is not under test here (T169 tests own it).
        await context.Set<SystemSetting>().Where(s => s.Key == OutboundApprovalGate.AutoSendKey)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Value, "true"));

        _wallets.HotWalletAddress = TronHot;
        // Configured in checksum case, as an operator may write it (06 §1.4).
        _wallets.Pairs[BlockchainNetwork.ETHEREUM] =
            new PlatformWalletAddresses(BlockchainNetwork.ETHEREUM, EvmChecksummed, null);
    }

    [Fact]
    public async Task Dispatched_And_Older_Payouts_Are_Each_Networks_Hot_Wallet_Outflow_No_Mismatch()
    {
        // Into each hot wallet: TRON 200, Ethereum 300.
        await SeedConfirmedSweepAsync(BlockchainNetwork.TRON, TronHot, 200m);
        await SeedConfirmedSweepAsync(BlockchainNetwork.ETHEREUM, EvmLower, 300m);
        // Queued before T172c, already confirmed: no sender recorded.
        await SeedPayoutAsync(BlockchainNetwork.TRON, 50m, confirmed: true);
        await SeedPayoutAsync(BlockchainNetwork.ETHEREUM, 70m, confirmed: true);
        // Queued now, sent by the real dispatcher.
        var tronPayout = await SeedPayoutAsync(BlockchainNetwork.TRON, 30m, confirmed: false);
        var ethPayout = await SeedPayoutAsync(BlockchainNetwork.ETHEREUM, 40m, confirmed: false);

        await using (var ctx = CreateContext())
        {
            await Dispatcher(ctx).ExecuteAsync();
        }

        Assert.Single(_tron.Broadcasts);
        Assert.Single(_ethereum.Broadcasts);
        Assert.Equal(TronHot, (await ReloadAsync(tronPayout)).FromAddress);
        Assert.Equal(EvmLower, (await ReloadAsync(ethPayout)).FromAddress);

        // The confirmation job's outcome, without its chain read.
        await ConfirmAsync(tronPayout);
        await ConfirmAsync(ethPayout);

        // On chain: TRON 200 − 50 − 30 = 120, Ethereum 300 − 70 − 40 = 190.
        var tronBalances = new BalancesSidecar(TronHot, 120m);
        var ethBalances = new BalancesSidecar(EvmChecksummed, 190m);
        ReconciliationOutcome outcome;
        await using (var ctx = CreateContext())
        {
            outcome = await Reconciler(ctx, tronBalances, ethBalances).RunAsync(CancellationToken.None);
        }

        Assert.True(outcome.HotWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
        await using var read = CreateContext();
        Assert.False(await read.Set<AuditLog>().AnyAsync(a => a.Action == AuditAction.RECONCILIATION_MISMATCH));
    }

    /// <summary>T220 — a TRON buyer refund after the sweep is the hot wallet's outflow, from the real dispatcher.</summary>
    [Fact]
    public async Task A_Tron_Buyer_Refund_After_The_Sweep_Is_Hot_Wallet_Outflow_No_Mismatch()
    {
        await SeedConfirmedSweepAsync(BlockchainNetwork.TRON, TronHot, 200m);
        var refund = await SeedSweptRefundAsync(30m);

        await using (var ctx = CreateContext())
        {
            await Dispatcher(ctx).ExecuteAsync();
        }
        Assert.True(Assert.Single(_tron.Broadcasts).FromHotWallet);
        await ConfirmAsync(refund);

        // On chain: 200 swept in, 30 refunded. The refund's own deposit holds nothing.
        foreach (var (balance, mismatches) in new[] { (170m, 0), (200m, 1) })
        {
            await using var ctx = CreateContext();
            var outcome = await Reconciler(
                ctx, new BalancesSidecar(TronHot, balance), new BalancesSidecar(EvmChecksummed, 0m)).RunAsync(CancellationToken.None);
            Assert.Equal(mismatches, outcome.MismatchCount);
        }
    }

    [Fact]
    public async Task An_Older_Payout_Without_A_Sender_Never_Counts_On_The_Other_Network()
    {
        await SeedConfirmedSweepAsync(BlockchainNetwork.TRON, TronHot, 200m);
        await SeedConfirmedSweepAsync(BlockchainNetwork.ETHEREUM, EvmLower, 300m);
        await SeedPayoutAsync(BlockchainNetwork.TRON, 50m, confirmed: true);

        // TRON paid 50 out; Ethereum paid nothing.
        var tronBalances = new BalancesSidecar(TronHot, 150m);
        var ethBalances = new BalancesSidecar(EvmChecksummed, 300m);
        ReconciliationOutcome outcome;
        await using (var ctx = CreateContext())
        {
            outcome = await Reconciler(ctx, tronBalances, ethBalances).RunAsync(CancellationToken.None);
        }

        Assert.Equal(0, outcome.MismatchCount);
    }

    /// <summary>T179: the sender is written before the answer; until the row is confirmed it is no outflow.</summary>
    [Fact]
    public async Task A_Payout_Whose_Outcome_Is_Unknown_Is_No_Outflow_Although_It_Names_Its_Sender()
    {
        await SeedConfirmedSweepAsync(BlockchainNetwork.TRON, TronHot, 200m);
        await SeedConfirmedSweepAsync(BlockchainNetwork.ETHEREUM, EvmLower, 300m);
        foreach (var (network, sender) in new[] { (BlockchainNetwork.TRON, TronHot), (BlockchainNetwork.ETHEREUM, EvmLower) })
        {
            var cut = await SeedPayoutAsync(network, 50m, confirmed: false);
            await using var ctx = CreateContext();
            await ctx.Set<BlockchainTransaction>().Where(b => b.Id == cut).ExecuteUpdateAsync(u => u
                .SetProperty(b => b.DispatchStartedAt, Start.UtcDateTime).SetProperty(b => b.FromAddress, sender));
        }

        await using var read = CreateContext();
        var outcome = await Reconciler(read, new BalancesSidecar(TronHot, 200m), new BalancesSidecar(EvmChecksummed, 300m))
            .RunAsync(CancellationToken.None);

        Assert.True(outcome.HotWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
    }

    private OutgoingTransferDispatchJob Dispatcher(AppDbContext ctx) =>
        new(
            ctx,
            new ActiveDisputeReader(ctx),
            new FakeBlockchainServiceRegistry()
                .With(BlockchainNetwork.TRON, transfers: _tron)
                .With(BlockchainNetwork.ETHEREUM, transfers: _ethereum),
            AlwaysHealthyBlockchainNetworks.Instance,
            new OneMinuteRetryPolicy(),
            new OutboxService(ctx),
            Contracts,
            new BlockchainNetworkSettingsProvider(ctx),
            NullOutboundQueueObserver.Instance,
            _wallets,
            NullDepositRefundLimitObserver.Instance,
            NullOutboundDispatchPauseObserver.Instance,
            _clock,
            NullLogger<OutgoingTransferDispatchJob>.Instance);

    private ReconciliationService Reconciler(
        AppDbContext ctx, IBlockchainSidecarClient tron, IBlockchainSidecarClient ethereum) =>
        new(
            ctx,
            new FakeBlockchainServiceRegistry()
                .With(BlockchainNetwork.TRON, sidecar: tron)
                .With(BlockchainNetwork.ETHEREUM, sidecar: ethereum),
            new AdminMaintenanceEndpointTests.CapturingRealtimePublisher(),
            _wallets,
            NullReconciliationRunObserver.Instance,
            new OutboxService(ctx),
            Contracts,
            _clock,
            NullLogger<ReconciliationService>.Instance);

    private async Task SeedConfirmedSweepAsync(BlockchainNetwork network, string hotWallet, decimal amount)
    {
        await using var ctx = CreateContext();
        var seq = ++_seq;
        var tx = NewTransaction(_seller.Id, network: network);
        ctx.Set<Transaction>().Add(tx);
        await ctx.SaveChangesAsync();
        var deposit = NewPaymentAddress(tx.Id, network,
            network == BlockchainNetwork.TRON
                ? $"TDepositT172c{seq:D21}"
                : "0x" + seq.ToString("x").PadLeft(40, 'd'),
            seq);
        // Swept and closed: out of the deposit scope, so only the hot wallet is compared.
        deposit.MonitoringStatus = MonitoringStatus.STOPPED;
        ctx.Set<PaymentAddress>().Add(deposit);
        await ctx.SaveChangesAsync();
        ctx.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            PaymentAddressId = deposit.Id,
            Network = network,
            Type = BlockchainTransactionType.SWEEP,
            TxHash = Hash(network),
            FromAddress = deposit.Address,
            ToAddress = hotWallet,
            Amount = amount,
            Token = StablecoinType.USDT,
            Status = BlockchainTransactionStatus.CONFIRMED,
            ConfirmationCount = 20,
            BlockNumber = 1,
            ConfirmedAt = Start.UtcDateTime,
            CreatedAt = Start.UtcDateTime,
        });
        await ctx.SaveChangesAsync();
    }

    /// <summary>A payout row as <c>SellerPayoutQueueJob</c> writes it (no sender).</summary>
    private async Task<Guid> SeedPayoutAsync(BlockchainNetwork network, decimal amount, bool confirmed)
    {
        await using var ctx = CreateContext();
        var seq = ++_seq;
        var tx = NewTransaction(_seller.Id, network: network);
        ctx.Set<Transaction>().Add(tx);
        await ctx.SaveChangesAsync();
        var row = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            PaymentAddressId = null,
            Network = network,
            Type = BlockchainTransactionType.SELLER_PAYOUT,
            TxHash = confirmed ? Hash(network) : null,
            FromAddress = string.Empty,
            ToAddress = network == BlockchainNetwork.TRON ? SellerWallet : EvmLower2,
            Amount = amount,
            Token = StablecoinType.USDT,
            Status = confirmed ? BlockchainTransactionStatus.CONFIRMED : BlockchainTransactionStatus.PENDING,
            ConfirmationCount = confirmed ? 20 : 0,
            BlockNumber = confirmed ? 1 : null,
            ConfirmedAt = confirmed ? Start.UtcDateTime : null,
            CreatedAt = Start.UtcDateTime.AddSeconds(seq),
        };
        ctx.Set<BlockchainTransaction>().Add(row);
        await ctx.SaveChangesAsync();
        return row.Id;
    }

    /// <summary>A buyer refund queued on the transaction of the sweep seeded last.</summary>
    private async Task<Guid> SeedSweptRefundAsync(decimal amount)
    {
        await using var ctx = CreateContext();
        var transactionId = await ctx.Set<BlockchainTransaction>()
            .Where(b => b.Type == BlockchainTransactionType.SWEEP && b.Network == BlockchainNetwork.TRON)
            .Select(b => b.TransactionId).SingleAsync();
        var row = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            Network = BlockchainNetwork.TRON,
            Type = BlockchainTransactionType.BUYER_REFUND,
            FromAddress = string.Empty,
            ToAddress = SellerWallet,
            Amount = amount,
            GasFee = 0.5m,
            Token = StablecoinType.USDT,
            Status = BlockchainTransactionStatus.PENDING,
            CreatedAt = Start.UtcDateTime.AddSeconds(++_seq),
        };
        ctx.Set<BlockchainTransaction>().Add(row);
        await ctx.SaveChangesAsync();
        return row.Id;
    }

    private async Task ConfirmAsync(Guid id)
    {
        await using var ctx = CreateContext();
        var updated = await ctx.Set<BlockchainTransaction>().IgnoreQueryFilters()
            .Where(b => b.Id == id && b.Status == BlockchainTransactionStatus.DETECTED)
            .ExecuteUpdateAsync(u => u
                .SetProperty(b => b.Status, BlockchainTransactionStatus.CONFIRMED)
                .SetProperty(b => b.ConfirmationCount, 20)
                .SetProperty(b => b.BlockNumber, 2L)
                .SetProperty(b => b.ConfirmedAt, Start.UtcDateTime));
        Assert.Equal(1, updated);
    }

    private async Task<BlockchainTransaction> ReloadAsync(Guid id)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().AsNoTracking().IgnoreQueryFilters().SingleAsync(b => b.Id == id);
    }

    private static string Hash(BlockchainNetwork network) =>
        network == BlockchainNetwork.TRON
            ? Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")
            : "0x" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    private sealed class OneMinuteRetryPolicy : ITransferRetryPolicy
    {
        public Task<int> GetMaxAttemptsAsync(CancellationToken cancellationToken) => Task.FromResult(4);

        public Task<TimeSpan?> GetRetryDelayAsync(int retryCount, CancellationToken cancellationToken) =>
            Task.FromResult<TimeSpan?>(TimeSpan.FromMinutes(1));
    }

    private sealed class SucceedingTransfers(string hashPrefix) : IBlockchainTransferClient
    {
        public List<TransferBroadcastRequest> Broadcasts { get; } = [];

        public Task<TransferBroadcastResult> BroadcastAsync(
            TransferBroadcastRequest request, CancellationToken cancellationToken)
        {
            Broadcasts.Add(request);
            return Task.FromResult(new TransferBroadcastResult(
                TransferBroadcastStatus.Success, hashPrefix + Guid.NewGuid().ToString("N"), null, null));
        }

        public Task<TransferStatusResult> GetStatusAsync(string txHash, CancellationToken cancellationToken) =>
            Task.FromResult(new TransferStatusResult(TransferStatusOutcome.Pending, null, null, null, null));

        public Task<TransferStatusResult> GetStatusAsync(
            string txHash, TransferStatusExpectation? expected, CancellationToken cancellationToken) =>
            GetStatusAsync(txHash, cancellationToken);
    }

    /// <summary>The hot wallet holds <c>usdt</c>; every other asked address holds nothing.</summary>
    private sealed class BalancesSidecar(string hotWallet, decimal usdt) : IBlockchainSidecarClient
    {
        public Task<BlockchainSidecarBalancesResult> GetWalletBalancesAsync(
            IReadOnlyList<string> addresses, CancellationToken cancellationToken)
        {
            var rows = addresses
                .Select(a => new BlockchainSidecarAddressBalances(a, new Dictionary<string, string>
                {
                    ["USDT"] = string.Equals(a, hotWallet, StringComparison.OrdinalIgnoreCase)
                        ? ((long)(usdt * 1_000_000m)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : "0",
                    ["USDC"] = "0",
                }))
                .ToList();
            return Task.FromResult(new BlockchainSidecarBalancesResult(BlockchainSidecarStatus.Success, 100L, rows));
        }

        public Task<BlockchainSidecarDeriveResult> DeriveAddressAsync(int index, Guid transactionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<BlockchainSidecarStatus> StartMonitoringAsync(PaymentMonitorStartRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<BlockchainSidecarStatus> StopMonitoringAsync(string address, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<BlockchainSidecarStatus> StartPostCancelMonitoringAsync(PostCancelMonitorStartRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<BlockchainSidecarStatus> StopPostCancelMonitoringAsync(string address, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<BlockchainSidecarTransferResult> SendHotToColdTransferAsync(HotToColdTransferRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
