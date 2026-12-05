using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.Outbox;
using Skinora.API.Services.Reconciliation;
using Skinora.API.Tests.Common;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Reconciliation;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T172f (⚠ PARA) — the deposit reconciliation on the migrated SQL Server
/// schema counts every refund that left the deposit (matched by its sender,
/// <c>FromAddress</c>, on the deposit's network — a refund carries no
/// <c>PaymentAddressId</c>), the late payment the webhook now writes
/// CONFIRMED, and leaves the spam rows (the Ethereum native-ETH transfer log
/// of emitter <c>0xff…fe</c> included) out of the USDT expectation. The four
/// deposits replay the trial database of T172 provası (2026-12-04/05) row by
/// row; each of them read a false mismatch before T172f.
/// </summary>
public class DepositRefundReconciliationTests : IntegrationTestBase
{
    protected override bool UseMigrations => true;

    static DepositRefundReconciliationTests() => RegisterAllModules();

    private const string NativeEthLogEmitter = "0xfffffffffffffffffffffffffffffffffffffffe";
    private const string TronSpamContract = "TSpamTokenContractT172f00000000001";
    private const string TronHot = "TJCnKsPa7y5okkXvQAidZBzqx3QyQ6sxMW";
    private const string EthHot = "0x1111111111111111111111111111111111111111";

    // Deposits in the shape of the trial ones; the Ethereum ones are written in
    // checksum-like mixed case — stored and compared lowercase (06 §1.4).
    private const string TronUnderpaid = "TJ5caT172fUnderpaidDeposit0000001";
    private const string TronLate = "TASUAPT172fLatePaymentDeposit0001";
    private const string EthLateMixed = "0x525bAbCdEf0123456789aBcDeF0123456789AbCd";
    private const string EthUnderpaidMixed = "0x6621aBcDeF0123456789AbCdEf0123456789aBcD";

    private static readonly DateTimeOffset Start = new(2026, 12, 5, 3, 0, 0, TimeSpan.Zero);

    private static readonly IStablecoinContractRegistry Contracts =
        StablecoinContractRegistry.FromOptions(new StablecoinContractOptions());

    private readonly FakeTimeProvider _clock = new(Start);
    private readonly StubPlatformWalletAddressProvider _wallets = new();
    private User _seller = null!;
    private int _seq;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User { Id = Guid.NewGuid(), SteamId = "76561198000001726", SteamDisplayName = "T172f Seller" };
        context.Set<User>().Add(_seller);
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Trial_Deposits_With_Refunds_Late_Payments_And_Spam_Rows_Balance_On_Both_Networks()
    {
        await SeedTrialDepositsAsync(refundSender: null);

        var outcome = await RunAsync();

        Assert.Equal(0, outcome.MismatchCount);
        await using var read = CreateContext();
        Assert.False(await read.Set<AuditLog>().AnyAsync(a => a.Action == AuditAction.RECONCILIATION_MISMATCH));
        // The late payments are CONFIRMED and nothing of these deposits waits.
        Assert.False(await read.Set<BlockchainTransaction>().AnyAsync(b =>
            b.Status == BlockchainTransactionStatus.PENDING || b.Status == BlockchainTransactionStatus.DETECTED));
    }

    [Fact]
    public async Task Control_Refunds_Not_Sent_From_The_Deposit_Are_Not_Its_Outflow_And_The_Mismatch_Shows()
    {
        // Same rows, but every refund's sender is the network's hot wallet (a
        // refund after the sweep): they did not leave the deposit, so its
        // expectation keeps them and the zero balance is a mismatch on all four.
        await SeedTrialDepositsAsync(refundSender: network =>
            network == BlockchainNetwork.TRON ? TronHot : EthHot);

        var outcome = await RunAsync();

        Assert.Equal(4, outcome.MismatchCount);
    }

    private async Task<ReconciliationOutcome> RunAsync()
    {
        await using var ctx = CreateContext();
        var reconciler = new ReconciliationService(
            ctx,
            new FakeBlockchainServiceRegistry()
                .With(BlockchainNetwork.TRON, sidecar: new ZeroBalancesSidecar())
                .With(BlockchainNetwork.ETHEREUM, sidecar: new ZeroBalancesSidecar()),
            new AdminMaintenanceEndpointTests.CapturingRealtimePublisher(),
            _wallets,
            NullReconciliationRunObserver.Instance,
            new OutboxService(ctx),
            Contracts,
            _clock,
            NullLogger<ReconciliationService>.Instance);
        return await reconciler.RunAsync(CancellationToken.None);
    }

    /// <summary>
    /// Trial rows (Amount, type) per deposit; chain balance of every deposit is 0.
    /// <paramref name="refundSender"/> null = the refund left the deposit (the trial).
    /// </summary>
    private async Task SeedTrialDepositsAsync(Func<BlockchainNetwork, string>? refundSender)
    {
        // TRON TJ5ca… — underpayment + refund, correct payment, admin cancel + refund, fee collection.
        var tj5 = await SeedDepositAsync(BlockchainNetwork.TRON, TronUnderpaid);
        await InboundAsync(tj5, BlockchainTransactionType.BUYER_PAYMENT, 20.00m);
        await OutboundAsync(tj5, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 19.23m, refundSender);
        await InboundAsync(tj5, BlockchainTransactionType.BUYER_PAYMENT, 51.86m);
        await OutboundAsync(tj5, BlockchainTransactionType.BUYER_REFUND, 51.75m, refundSender);
        await OutboundAsync(tj5, BlockchainTransactionType.REFUND_FEE_SWEEP, 0.88m, refundSender: null);

        // TRON TASUAP… — late payment after the cancel (recorded CONFIRMED since T172f), refund, fee collection.
        var tas = await SeedDepositAsync(BlockchainNetwork.TRON, TronLate);
        await InboundAsync(tas, BlockchainTransactionType.BUYER_PAYMENT, 62.05m);
        await OutboundAsync(tas, BlockchainTransactionType.LATE_PAYMENT_REFUND, 61.21m, refundSender);
        await OutboundAsync(tas, BlockchainTransactionType.REFUND_FEE_SWEEP, 0.84m, refundSender: null);
        await InboundAsync(tas, BlockchainTransactionType.SPAM_TOKEN_INCOMING, 1_000m, contract: TronSpamContract);

        // ETH 0x525b… — late payment, refund, fee collection; two fuel sends logged by 0xff…fe.
        var e525 = await SeedDepositAsync(BlockchainNetwork.ETHEREUM, EthLateMixed);
        await InboundAsync(e525, BlockchainTransactionType.BUYER_PAYMENT, 10.20m);
        await OutboundAsync(e525, BlockchainTransactionType.LATE_PAYMENT_REFUND, 9.78m, refundSender);
        await OutboundAsync(e525, BlockchainTransactionType.REFUND_FEE_SWEEP, 0.42m, refundSender: null);
        await InboundAsync(e525, BlockchainTransactionType.SPAM_TOKEN_INCOMING, 0.000012m, contract: NativeEthLogEmitter);
        await InboundAsync(e525, BlockchainTransactionType.SPAM_TOKEN_INCOMING, 0.000014m, contract: NativeEthLogEmitter);

        // ETH 0x6621… — underpayment + refund, correct payment, cancel + refund, fee collection; fuel logs.
        var e662 = await SeedDepositAsync(BlockchainNetwork.ETHEREUM, EthUnderpaidMixed);
        await InboundAsync(e662, BlockchainTransactionType.BUYER_PAYMENT, 5.00m);
        await InboundAsync(e662, BlockchainTransactionType.BUYER_PAYMENT, 10.20m);
        await OutboundAsync(e662, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 4.99m, refundSender);
        await OutboundAsync(e662, BlockchainTransactionType.BUYER_REFUND, 10.19m, refundSender);
        await OutboundAsync(e662, BlockchainTransactionType.REFUND_FEE_SWEEP, 0.02m, refundSender: null);
        await InboundAsync(e662, BlockchainTransactionType.SPAM_TOKEN_INCOMING, 0.000020m, contract: NativeEthLogEmitter);
        await InboundAsync(e662, BlockchainTransactionType.SPAM_TOKEN_INCOMING, 0.000020m, contract: NativeEthLogEmitter);
    }

    private async Task<PaymentAddress> SeedDepositAsync(BlockchainNetwork network, string address)
    {
        await using var ctx = CreateContext();
        var tx = NewTransaction(_seller.Id, network: network);
        tx.Status = TransactionStatus.CANCELLED_ADMIN;
        tx.CancelledBy = CancelledByType.ADMIN;
        tx.CancelReason = "T172f";
        tx.CancelledAt = Start.UtcDateTime.AddDays(-1);
        tx.AcceptDeadline = null;
        ctx.Set<Transaction>().Add(tx);
        await ctx.SaveChangesAsync();
        var deposit = NewPaymentAddress(tx.Id, network, address, 73_000 + ++_seq);
        deposit.MonitoringStatus = MonitoringStatus.POST_CANCEL_24H;
        deposit.MonitoringExpiresAt = Start.UtcDateTime.AddHours(12);
        ctx.Set<PaymentAddress>().Add(deposit);
        await ctx.SaveChangesAsync();
        return deposit;
    }

    private async Task InboundAsync(
        PaymentAddress deposit, BlockchainTransactionType type, decimal amount, string? contract = null)
    {
        await using var ctx = CreateContext();
        ctx.Set<BlockchainTransaction>().Add(Confirmed(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = deposit.TransactionId,
            PaymentAddressId = deposit.Id,
            Network = deposit.Network,
            Type = type,
            TxHash = Hash(deposit.Network),
            EventIndex = 0,
            FromAddress = deposit.Network == BlockchainNetwork.TRON ? TronAddress : EvmChecksummed2,
            ToAddress = deposit.Address,
            Amount = amount,
            Token = StablecoinType.USDT,
            ActualTokenAddress = contract,
        }));
        await ctx.SaveChangesAsync();
    }

    private async Task OutboundAsync(
        PaymentAddress deposit, BlockchainTransactionType type, decimal amount,
        Func<BlockchainNetwork, string>? refundSender)
    {
        var feeSweep = type == BlockchainTransactionType.REFUND_FEE_SWEEP;
        await using var ctx = CreateContext();
        ctx.Set<BlockchainTransaction>().Add(Confirmed(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = deposit.TransactionId,
            // CK_..._Type_RefundFeeSweep anchors the collection; CK_..._Type_Outbound forbids it on a refund.
            PaymentAddressId = feeSweep ? deposit.Id : null,
            Network = deposit.Network,
            Type = type,
            TxHash = Hash(deposit.Network),
            // The dispatcher's sender as the trial recorded it (the deposit; ETH mixed case on purpose).
            FromAddress = refundSender?.Invoke(deposit.Network) ?? MixedCase(deposit.Address),
            ToAddress = feeSweep
                ? (deposit.Network == BlockchainNetwork.TRON ? TronHot : EthHot)
                : (deposit.Network == BlockchainNetwork.TRON ? TronAddress : EvmChecksummed2),
            Amount = amount,
            Token = StablecoinType.USDT,
            RefundFeeRecovered = feeSweep ? amount : null,
        }));
        await ctx.SaveChangesAsync();
    }

    private static string MixedCase(string address) =>
        address.StartsWith("0x", StringComparison.Ordinal)
            ? "0x" + string.Concat(address[2..].Select((c, i) => i % 2 == 0 ? char.ToUpperInvariant(c) : c))
            : address;

    private BlockchainTransaction Confirmed(BlockchainTransaction row)
    {
        row.Status = BlockchainTransactionStatus.CONFIRMED;
        row.ConfirmationCount = row.Network == BlockchainNetwork.TRON ? 20 : 70;
        row.BlockNumber = 1;
        row.ConfirmedAt = Start.UtcDateTime.AddHours(-2);
        row.CreatedAt = Start.UtcDateTime.AddHours(-2).AddSeconds(++_seq);
        return row;
    }

    private static string Hash(BlockchainNetwork network) =>
        network == BlockchainNetwork.TRON
            ? Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")
            : "0x" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    /// <summary>Every asked address holds nothing (the trial deposits were all emptied).</summary>
    private sealed class ZeroBalancesSidecar : IBlockchainSidecarClient
    {
        public Task<BlockchainSidecarBalancesResult> GetWalletBalancesAsync(
            IReadOnlyList<string> addresses, CancellationToken cancellationToken)
        {
            var rows = addresses
                .Select(a => new BlockchainSidecarAddressBalances(a, new Dictionary<string, string>
                {
                    ["USDT"] = "0",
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
