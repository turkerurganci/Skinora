using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.Tests.Common;
using Skinora.API.Services.Reconciliation;
using Skinora.Payments.Domain.Entities;
using Skinora.Platform.Application.Wallets;
using Skinora.Platform.Domain.Entities;
using Skinora.Realtime.Application;
using Skinora.Realtime.Application.Contracts;
using Skinora.Shared.Blockchain;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Reconciliation;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Unit.Reconciliation;

/// <summary>
/// Unit coverage for <see cref="ReconciliationService"/> (T76 — 05 §3.3).
/// Drives the three scopes (deposit / hot / cold) against a SQLite in-memory
/// AppDbContext + stub sidecar + stub realtime publisher.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ReconciliationServiceTests : IDisposable
{
    private const string HotWalletAddress = "THotWalletFixtureAddress";
    private const string ColdWalletAddress = "TColdWalletFixtureAddress";

    /// <summary>Mainnet allowlists on both networks (T172f — chain token of a contract row).</summary>
    private static readonly IStablecoinContractRegistry Contracts =
        StablecoinContractRegistry.FromOptions(new StablecoinContractOptions(), new StablecoinContractOptions());

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly StubBalancesSidecarClient _sidecar = new();
    private readonly RecordingPublisher _publisher = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly StubPlatformWalletAddressProvider _walletAddresses = new();
    private readonly RecordingRunObserver _runs = new();
    private readonly RecordingOutbox _outbox = new();
    private readonly ReconciliationService _sut;
    private int _syntheticSweepSeq;

    // (Network, HdWalletIndex) is unique: a counter, never the clock.
    private const int FirstDepositHdIndex = 1_000;
    private int _depositSeq;

    public ReconciliationServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _clock.SetUtcNow(new DateTimeOffset(2026, 5, 17, 3, 0, 0, TimeSpan.Zero));

        _sut = new ReconciliationService(
            _db,
            FakeBlockchainServiceRegistry.ForTron(sidecar: _sidecar),
            _publisher,
            _walletAddresses,
            _runs,
            _outbox,
            Contracts,
            _clock,
            NullLogger<ReconciliationService>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    // ─── Skip & no-op paths ─────────────────────────────────────────────

    [Fact]
    public async Task RunAsync_NoActiveDepositsAndNoWalletsConfigured_NoOpAndReturnsZeroOutcome()
    {
        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.DepositAddressesChecked);
        Assert.False(outcome.HotWalletChecked);
        Assert.False(outcome.ColdWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
        Assert.Empty(_sidecar.Calls);
        Assert.Empty(_publisher.Mismatches);
        Assert.Empty(await LoadAuditLogsAsync());
    }

    [Fact]
    public async Task RunAsync_HotWalletUnconfigured_SkipsHotScopeWithoutFailing()
    {
        await ConfigureColdWalletAsync();
        await SeedColdWalletInflowAsync(StablecoinType.USDT, 100m);
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [ColdWalletAddress] = SnapshotForUsdt("100000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.False(outcome.HotWalletChecked);
        Assert.True(outcome.ColdWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task RunAsync_SidecarUnavailable_AbortsRunWithoutAudit()
    {
        await ConfigureHotWalletAsync();
        _sidecar.QueueUnavailable();

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
        Assert.False(outcome.HotWalletChecked);
        Assert.Empty(_publisher.Mismatches);
        Assert.Empty(await LoadAuditLogsAsync());
    }

    // ─── Deposit address scope ──────────────────────────────────────────

    [Fact]
    public async Task RunAsync_DepositAddress_BalanceMatchesLedger_NoMismatchRecorded()
    {
        var deposit = await SeedDepositAddressAsync("TDepositFixture-1");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 50m);

        _sidecar.QueueSnapshot(blockNumber: 100, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("50000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(1, outcome.DepositAddressesChecked);
        Assert.Equal(0, outcome.MismatchCount);
        Assert.Empty(_publisher.Mismatches);
        Assert.Empty(await LoadAuditLogsAsync());
    }

    [Fact]
    public async Task RunAsync_EvmDepositAddress_SnapshotInChecksumCase_IsMatched()
    {
        // T145 (06 §1.4) — the deposit is stored lowercase by the canonical
        // converter while the balance snapshot echoes the EIP-55 form. Same
        // address: the ledger must still be compared, not reported missing.
        const string checksummed = "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed";
        var deposit = await SeedDepositAddressAsync(checksummed);
        await SeedConfirmedDepositInflowAsync(deposit.Id, checksummed,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 50m);

        _sidecar.QueueSnapshot(blockNumber: 100, addressTokens: new()
        {
            [checksummed] = SnapshotForUsdt("50000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(1, outcome.DepositAddressesChecked);
        Assert.Equal(0, outcome.MismatchCount);
        Assert.Empty(await LoadAuditLogsAsync());
    }

    [Fact]
    public async Task RunAsync_DepositAddress_ShortfallRaisesMismatchAndPushesAdmin()
    {
        var deposit = await SeedDepositAddressAsync("TDepositFixture-2");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 100m);

        // On-chain reports only 99.5 USDT — half-USDT short.
        _sidecar.QueueSnapshot(blockNumber: 200, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("99500000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(1, outcome.MismatchCount);
        var push = Assert.Single(_publisher.Mismatches);
        Assert.Equal(ReconciliationScope.DepositAddress.ToString(), push.Scope);
        Assert.Equal(deposit.Address, push.Address);
        Assert.Equal(StablecoinType.USDT.ToString(), push.Token);
        Assert.Equal(100m, push.Expected);
        Assert.Equal(99.5m, push.Actual);
        Assert.Equal(-0.5m, push.Delta);
        Assert.Equal(200L, push.BlockNumber);

        var audit = Assert.Single(await LoadAuditLogsAsync());
        Assert.Equal(AuditAction.RECONCILIATION_MISMATCH, audit.Action);
        Assert.Equal("DepositAddress", audit.EntityType);
        Assert.Equal(deposit.Address, audit.EntityId);
        var payload = JsonSerializer.Deserialize<JsonElement>(audit.NewValue!);
        Assert.Equal("USDT", payload.GetProperty("token").GetString());
        Assert.Equal(100m, decimal.Parse(
            payload.GetProperty("expected").GetString()!, CultureInfo.InvariantCulture));
        Assert.Equal(99.5m, decimal.Parse(
            payload.GetProperty("actual").GetString()!, CultureInfo.InvariantCulture));
        Assert.Equal(SeedConstants.SystemUserId, audit.ActorId);
        Assert.Equal(ActorType.SYSTEM, audit.ActorType);
    }

    [Fact]
    public async Task RunAsync_DepositAddress_InFlightDetectedExcludedFromExpected()
    {
        var deposit = await SeedDepositAddressAsync("TDepositFixture-3");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 50m);
        // PENDING inflow row that has not finalized — must NOT count toward expected.
        await SeedBlockchainTransactionAsync(
            type: BlockchainTransactionType.BUYER_PAYMENT,
            token: StablecoinType.USDT,
            amount: 25m,
            status: BlockchainTransactionStatus.PENDING,
            toAddress: deposit.Address,
            paymentAddressId: deposit.Id);

        // On-chain reports 50 USDT (the CONFIRMED row), pending row is not yet
        // visible / not relevant for the reconciliation comparison.
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("50000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task RunAsync_DepositAddress_SweptToHotWallet_BalanceCollapsesToZero()
    {
        var deposit = await SeedDepositAddressAsync("TDepositFixture-4");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 100m);
        await SeedBlockchainTransactionAsync(
            fromAddress: deposit.Address, paymentAddressId: deposit.Id,
            type: BlockchainTransactionType.SWEEP, token: StablecoinType.USDT,
            amount: 100m, status: BlockchainTransactionStatus.CONFIRMED,
            toAddress: HotWalletAddress);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("0"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task T160c_A_Refund_Fee_Collection_Is_A_Deposit_Outflow_And_A_Hot_Wallet_Inflow()
    {
        await ConfigureHotWalletAsync();
        var deposit = await SeedDepositAddressAsync("TDepositFixture-T160c");
        // 0.83 USDT withheld from a refund stayed on the deposit; the collection moves it.
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 0.83m);
        await SeedBlockchainTransactionAsync(
            fromAddress: deposit.Address, paymentAddressId: deposit.Id,
            type: BlockchainTransactionType.REFUND_FEE_SWEEP, token: StablecoinType.USDT,
            amount: 0.83m, status: BlockchainTransactionStatus.CONFIRMED,
            toAddress: HotWalletAddress);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("0"),
            [HotWalletAddress] = SnapshotForUsdt("830000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.True(outcome.HotWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
    }

    // ─── Hot wallet scope ───────────────────────────────────────────────

    [Fact]
    public async Task RunAsync_HotWallet_AccountsForSweepInflowMinusPayoutAndColdTransfer()
    {
        await ConfigureHotWalletAsync();

        // Inflow: 200 USDT swept in.
        await SeedBlockchainTransactionAsync(
            toAddress: HotWalletAddress, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDT, amount: 200m,
            status: BlockchainTransactionStatus.CONFIRMED);
        // Outflow on-chain: 50 USDT seller payout.
        await SeedBlockchainTransactionAsync(
            fromAddress: HotWalletAddress, toAddress: "TSellerExternal",
            type: BlockchainTransactionType.SELLER_PAYOUT,
            token: StablecoinType.USDT, amount: 50m,
            status: BlockchainTransactionStatus.CONFIRMED);
        // Outflow off-chain: 100 USDT hot→cold transfer (admin-initiated).
        await SeedColdWalletTransferAsync(StablecoinType.USDT, 100m,
            from: HotWalletAddress, to: ColdWalletAddress);

        // Expected = 200 - 50 - 100 = 50 USDT.
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [HotWalletAddress] = SnapshotForUsdt("50000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.True(outcome.HotWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task RunAsync_HotWallet_OnChainSurplusRaisesMismatch()
    {
        await ConfigureHotWalletAsync();
        await SeedBlockchainTransactionAsync(
            toAddress: HotWalletAddress, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDC, amount: 100m,
            status: BlockchainTransactionStatus.CONFIRMED);

        // On-chain shows 150 USDC — 50 USDC unexplained inbound.
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [HotWalletAddress] = SnapshotForUsdc("150000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(1, outcome.MismatchCount);
        var push = Assert.Single(_publisher.Mismatches);
        Assert.Equal("HotWallet", push.Scope);
        Assert.Equal(HotWalletAddress, push.Address);
        Assert.Equal("USDC", push.Token);
        Assert.Equal(100m, push.Expected);
        Assert.Equal(150m, push.Actual);
        Assert.Equal(50m, push.Delta);
    }

    // ─── T172c — a payout's sender (⚠ PARA) ─────────────────────────────
    // Before T172c nothing wrote a payout's FromAddress, so every confirmed
    // payout was left out of the hot wallet's expected balance: the first
    // reconciliation round after a payout reported a false mismatch.

    [Fact]
    public async Task T172c_A_Payout_Without_A_Sender_Is_Still_Hot_Wallet_Outflow()
    {
        await ConfigureHotWalletAsync();
        await SeedBlockchainTransactionAsync(
            toAddress: HotWalletAddress, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDT, amount: 200m,
            status: BlockchainTransactionStatus.CONFIRMED);
        // Queued before T172c: the row never recorded where it left from.
        await SeedBlockchainTransactionAsync(
            fromAddress: "", toAddress: "TSellerExternal",
            type: BlockchainTransactionType.SELLER_PAYOUT,
            token: StablecoinType.USDT, amount: 50m,
            status: BlockchainTransactionStatus.CONFIRMED);
        // And one the dispatcher wrote (T172c): both count, once each.
        await SeedBlockchainTransactionAsync(
            fromAddress: HotWalletAddress, toAddress: "TSellerExternal",
            type: BlockchainTransactionType.SELLER_PAYOUT,
            token: StablecoinType.USDT, amount: 30m,
            status: BlockchainTransactionStatus.CONFIRMED);

        // On chain: 200 − 50 − 30 = 120 USDT.
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [HotWalletAddress] = SnapshotForUsdt("120000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.True(outcome.HotWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
        Assert.Empty(_publisher.Mismatches);
    }

    [Fact]
    public async Task T172c_Only_A_Confirmed_Payout_Falls_Back_To_The_Hot_Wallet_Not_Other_Rows_Without_A_Sender()
    {
        await ConfigureHotWalletAsync();
        await SeedBlockchainTransactionAsync(
            toAddress: HotWalletAddress, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDT, amount: 100m,
            status: BlockchainTransactionStatus.CONFIRMED);
        // Not final: never counted (05 §3.3 — only CONFIRMED rows count).
        foreach (var status in new[]
                 {
                     BlockchainTransactionStatus.PENDING,
                     BlockchainTransactionStatus.DETECTED,
                     BlockchainTransactionStatus.FAILED,
                 })
        {
            await SeedBlockchainTransactionAsync(
                fromAddress: "", toAddress: "TSellerExternal",
                type: BlockchainTransactionType.SELLER_PAYOUT,
                token: StablecoinType.USDT, amount: 10m, status: status);
        }
        // A refund always records its sender (deposit or hot wallet) before it
        // is signed; one without a sender is not guessed to be the hot wallet's.
        await SeedBlockchainTransactionAsync(
            fromAddress: "", toAddress: "TBuyerExternal",
            type: BlockchainTransactionType.BUYER_REFUND,
            token: StablecoinType.USDT, amount: 5m,
            status: BlockchainTransactionStatus.CONFIRMED);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [HotWalletAddress] = SnapshotForUsdt("100000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task T172c_Each_Network_Counts_Only_Its_Own_Payouts_Without_A_Sender()
    {
        const string ethHot = "0x7171717171717171717171717171717171717171";
        var eth = new StubBalancesSidecarClient();
        var sut = new ReconciliationService(
            _db,
            FakeBlockchainServiceRegistry.ForTron(sidecar: _sidecar)
                .With(BlockchainNetwork.ETHEREUM, sidecar: eth),
            _publisher,
            _walletAddresses,
            _runs,
            _outbox,
            Contracts,
            _clock,
            NullLogger<ReconciliationService>.Instance);
        await ConfigureHotWalletAsync();
        _walletAddresses.Pairs[BlockchainNetwork.ETHEREUM] =
            new PlatformWalletAddresses(BlockchainNetwork.ETHEREUM, ethHot, null);

        // TRON: 200 in, a 50 payout without a sender → 150.
        await SeedBlockchainTransactionAsync(
            toAddress: HotWalletAddress, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDT, amount: 200m,
            status: BlockchainTransactionStatus.CONFIRMED);
        await SeedBlockchainTransactionAsync(
            fromAddress: "", toAddress: "TSellerExternal",
            type: BlockchainTransactionType.SELLER_PAYOUT,
            token: StablecoinType.USDT, amount: 50m,
            status: BlockchainTransactionStatus.CONFIRMED);
        // Ethereum: 300 in, a 70 payout without a sender and a 30 one with it → 200.
        await SeedBlockchainTransactionAsync(
            toAddress: ethHot, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDT, amount: 300m,
            status: BlockchainTransactionStatus.CONFIRMED,
            network: BlockchainNetwork.ETHEREUM);
        await SeedBlockchainTransactionAsync(
            fromAddress: "", toAddress: "0x7272727272727272727272727272727272727272",
            type: BlockchainTransactionType.SELLER_PAYOUT,
            token: StablecoinType.USDT, amount: 70m,
            status: BlockchainTransactionStatus.CONFIRMED,
            network: BlockchainNetwork.ETHEREUM);
        await SeedBlockchainTransactionAsync(
            fromAddress: ethHot, toAddress: "0x7272727272727272727272727272727272727272",
            type: BlockchainTransactionType.SELLER_PAYOUT,
            token: StablecoinType.USDT, amount: 30m,
            status: BlockchainTransactionStatus.CONFIRMED,
            network: BlockchainNetwork.ETHEREUM);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [HotWalletAddress] = SnapshotForUsdt("150000000"),
        });
        eth.QueueSnapshot(blockNumber: 2, addressTokens: new()
        {
            [ethHot] = SnapshotForUsdt("200000000"),
        });

        var outcome = await sut.RunAsync(CancellationToken.None);

        Assert.True(outcome.HotWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
        Assert.Empty(_publisher.Mismatches);
        Assert.Contains((BlockchainNetwork.TRON, ReconciliationScope.HotWallet, 0), _runs.Mismatches);
        Assert.Contains((BlockchainNetwork.ETHEREUM, ReconciliationScope.HotWallet, 0), _runs.Mismatches);
    }

    // ─── Cold wallet scope ──────────────────────────────────────────────

    [Fact]
    public async Task RunAsync_ColdWallet_SumsColdWalletTransferLedger()
    {
        await ConfigureColdWalletAsync();
        await SeedColdWalletInflowAsync(StablecoinType.USDT, 80m);
        await SeedColdWalletInflowAsync(StablecoinType.USDC, 20m);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [ColdWalletAddress] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TRX"] = "0",
                ["USDT"] = "80000000",
                ["USDC"] = "20000000",
            },
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.True(outcome.ColdWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
    }

    // ─── Multi-token & combined scopes ──────────────────────────────────

    [Fact]
    public async Task RunAsync_MultiToken_OnlyMismatchingTokenRaised()
    {
        await ConfigureHotWalletAsync();
        await SeedBlockchainTransactionAsync(
            toAddress: HotWalletAddress, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDT, amount: 100m,
            status: BlockchainTransactionStatus.CONFIRMED);
        await SeedBlockchainTransactionAsync(
            toAddress: HotWalletAddress, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDC, amount: 50m,
            status: BlockchainTransactionStatus.CONFIRMED);

        // USDT matches (100), USDC short (40 on chain vs 50 expected).
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [HotWalletAddress] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["USDT"] = "100000000",
                ["USDC"] = "40000000",
                ["TRX"] = "0",
            },
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(1, outcome.MismatchCount);
        var push = Assert.Single(_publisher.Mismatches);
        Assert.Equal("USDC", push.Token);
        Assert.Equal(-10m, push.Delta);
    }

    // ─── T172f — the deposit ledger counts what left the deposit (⚠ PARA) ─

    private const string TronUsdc = "TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8";
    private const string NativeEthLogEmitter = "0xfffffffffffffffffffffffffffffffffffffffe";
    private const string SpamContract = "TSpamTokenContractFixture00000001";

    [Theory]
    [InlineData(BlockchainTransactionType.BUYER_REFUND)]
    [InlineData(BlockchainTransactionType.EXCESS_REFUND)]
    [InlineData(BlockchainTransactionType.LATE_PAYMENT_REFUND)]
    [InlineData(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND)]
    public async Task T172f_A_Refund_Sent_From_The_Deposit_Is_A_Deposit_Outflow(BlockchainTransactionType type)
    {
        var deposit = await SeedDepositAddressAsync("TDepositT172fRefund");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 50m);
        // Outbound CHECK: PaymentAddressId NULL — only the sender ties it to the deposit.
        await SeedBlockchainTransactionAsync(type, StablecoinType.USDT, 30m,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: deposit.Address, toAddress: "TBuyerRefundAddress",
            transactionId: deposit.TransactionId);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("20000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
        Assert.Empty(await LoadAuditLogsAsync());
    }

    [Theory]
    [InlineData(BlockchainTransactionType.SWEEP, true)]
    [InlineData(BlockchainTransactionType.SWEEP, false)]
    [InlineData(BlockchainTransactionType.REFUND_FEE_SWEEP, true)]
    [InlineData(BlockchainTransactionType.REFUND_FEE_SWEEP, false)]
    public async Task T172f_A_Deposit_To_Hot_Transfer_Counts_Once_With_Or_Without_Its_Sender(
        BlockchainTransactionType type, bool senderWritten)
    {
        var deposit = await SeedDepositAddressAsync("TDepositT172fSweep");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 50m);
        // Matched by PaymentAddressId AND by sender: still one outflow, not two.
        await SeedBlockchainTransactionAsync(type, StablecoinType.USDT, 30m,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: senderWritten ? deposit.Address : "", toAddress: HotWalletAddress,
            paymentAddressId: deposit.Id);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("20000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task T172f_A_Refund_After_The_Sweep_Leaves_The_Hot_Wallet_Not_The_Deposit()
    {
        var deposit = await SeedDepositAddressAsync("TDepositT172fAfterSweep");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 100m);
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.SWEEP, StablecoinType.USDT, 100m,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: deposit.Address, toAddress: HotWalletAddress, paymentAddressId: deposit.Id);
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.BUYER_REFUND, StablecoinType.USDT, 99m,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: HotWalletAddress, toAddress: "TBuyerRefundAddress",
            transactionId: deposit.TransactionId);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("0"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
    }

    [Theory]
    [InlineData(BlockchainTransactionStatus.PENDING)]
    [InlineData(BlockchainTransactionStatus.DETECTED)]
    [InlineData(BlockchainTransactionStatus.FAILED)]
    public async Task T172f_A_Refund_That_Is_Not_Confirmed_Is_Not_Yet_An_Outflow(BlockchainTransactionStatus status)
    {
        var deposit = await SeedDepositAddressAsync("TDepositT172fOpenRefund");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 50m);
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.BUYER_REFUND, StablecoinType.USDT, 49m,
            status, fromAddress: deposit.Address, toAddress: "TBuyerRefundAddress",
            transactionId: deposit.TransactionId);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("50000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task T172f_Trial_TJ5ca_Underpayment_Refund_Then_Payment_Cancel_Refund_And_Fee_Collection_Balances()
    {
        // T172 provası, TRON TJ5ca…: until T172f the ledger expected 70.98 here.
        var deposit = await SeedDepositAddressAsync("TJ5caT172fTrialDepositFixture0001");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 20.00m);
        await SeedRefundAsync(deposit, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 19.23m);
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 51.86m);
        await SeedRefundAsync(deposit, BlockchainTransactionType.BUYER_REFUND, 51.75m);
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.REFUND_FEE_SWEEP, StablecoinType.USDT, 0.88m,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: deposit.Address, toAddress: HotWalletAddress, paymentAddressId: deposit.Id);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("0"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
        Assert.Empty(await LoadAuditLogsAsync());
    }

    [Theory]
    [InlineData(BlockchainTransactionStatus.CONFIRMED, 0)]
    [InlineData(BlockchainTransactionStatus.DETECTED, 1)]
    public async Task T172f_Trial_TASUAP_Late_Payment_Refund_And_Fee_Collection_Balances_Once_The_Payment_Is_Confirmed(
        BlockchainTransactionStatus latePaymentStatus, int expectedMismatches)
    {
        // T172 provası, TRON TASUAP…: the late payment's row stayed DETECTED and the
        // ledger expected −0.84. T172f records it CONFIRMED (webhook + migration);
        // a row still DETECTED keeps the mismatch — the correction is needed.
        var deposit = await SeedDepositAddressAsync("TASUAPT172fTrialDepositFixture001");
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 62.05m,
            latePaymentStatus, toAddress: deposit.Address, paymentAddressId: deposit.Id);
        await SeedRefundAsync(deposit, BlockchainTransactionType.LATE_PAYMENT_REFUND, 61.21m);
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.REFUND_FEE_SWEEP, StablecoinType.USDT, 0.84m,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: deposit.Address, toAddress: HotWalletAddress, paymentAddressId: deposit.Id);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("0"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(expectedMismatches, outcome.MismatchCount);
    }

    [Fact]
    public async Task T172f_Trial_Ethereum_Deposits_Balance_With_Mixed_Case_Senders_And_Native_Eth_Log_Rows()
    {
        // T172 provası, Sepolia: 0x525b… (late payment) and 0x6621… (underpayment
        // + payment + cancel). The refunds' sender is written in another letter
        // case than the deposit; five native-ETH transfer logs (emitter 0xff…fe)
        // were recorded as spam with Token = USDT — until T172f they were added to
        // the USDT expectation (15.180062 instead of 0).
        var eth = new StubBalancesSidecarClient();
        var sut = EthereumSut(eth);
        const string lateChecksummed = "0x525bAbCdEf0123456789aBcDeF0123456789AbCd";
        const string cancelChecksummed = "0x6621aBcDeF0123456789AbCdEf0123456789aBcD";
        await SeedEthereumDepositAsync(lateChecksummed);
        await SeedEthereumDepositAsync(cancelChecksummed);
        var late = await _db.Set<PaymentAddress>().AsNoTracking()
            .SingleAsync(p => p.Address == lateChecksummed);
        var cancel = await _db.Set<PaymentAddress>().AsNoTracking()
            .SingleAsync(p => p.Address == cancelChecksummed);

        // 0x525b…: late payment 10.20 → refund 9.78 → fee collection 0.42.
        await SeedEthereumInflowAsync(late, BlockchainTransactionType.BUYER_PAYMENT, 10.20m);
        await SeedEthereumOutflowAsync(late, BlockchainTransactionType.LATE_PAYMENT_REFUND, 9.78m,
            sender: lateChecksummed.ToUpperInvariant().Replace("0X", "0x"));
        await SeedEthereumOutflowAsync(late, BlockchainTransactionType.REFUND_FEE_SWEEP, 0.42m,
            sender: lateChecksummed);
        await SeedEthereumSpamAsync(late, NativeEthLogEmitter, 0.000020m);
        await SeedEthereumSpamAsync(late, NativeEthLogEmitter, 0.000004m);

        // 0x6621…: 5.00 + 10.20 in → 4.99 + 10.19 refunded → 0.02 collected.
        await SeedEthereumInflowAsync(cancel, BlockchainTransactionType.BUYER_PAYMENT, 5.00m);
        await SeedEthereumInflowAsync(cancel, BlockchainTransactionType.BUYER_PAYMENT, 10.20m);
        await SeedEthereumOutflowAsync(cancel, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 4.99m,
            sender: cancelChecksummed);
        await SeedEthereumOutflowAsync(cancel, BlockchainTransactionType.BUYER_REFUND, 10.19m,
            sender: cancelChecksummed.ToLowerInvariant());
        await SeedEthereumOutflowAsync(cancel, BlockchainTransactionType.REFUND_FEE_SWEEP, 0.02m,
            sender: cancelChecksummed);
        await SeedEthereumSpamAsync(cancel, NativeEthLogEmitter, 0.000031m);
        await SeedEthereumSpamAsync(cancel, NativeEthLogEmitter, 0.000006m);
        await SeedEthereumSpamAsync(cancel, NativeEthLogEmitter, 0.000005m);

        eth.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [lateChecksummed] = SnapshotForUsdt("0"),
            [cancelChecksummed] = SnapshotForUsdt("0"),
        });

        var outcome = await sut.RunAsync(CancellationToken.None);

        Assert.Equal(2, outcome.DepositAddressesChecked);
        Assert.Equal(0, outcome.MismatchCount);
        Assert.Empty(await LoadAuditLogsAsync());
    }

    [Fact]
    public async Task T172f_A_Spam_Token_Row_Is_Not_Part_Of_The_Stablecoin_Expectation()
    {
        var deposit = await SeedDepositAddressAsync("TDepositT172fSpam");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 51m);
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.SPAM_TOKEN_INCOMING, StablecoinType.USDT, 1000m,
            BlockchainTransactionStatus.CONFIRMED,
            toAddress: deposit.Address, paymentAddressId: deposit.Id, actualTokenAddress: SpamContract);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("51000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task T172f_A_Wrong_Token_And_Its_Refund_Count_Toward_The_Token_That_Moved()
    {
        // USDC on a USDT deposit: Token holds the EXPECTED USDT (06 §3.8), the
        // chain moved USDC. 7 in, 6.50 refunded, 0.50 (the refund fee) still there.
        var deposit = await SeedDepositAddressAsync("TDepositT172fWrongToken");
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.WRONG_TOKEN_INCOMING, StablecoinType.USDT, 7m,
            BlockchainTransactionStatus.CONFIRMED,
            toAddress: deposit.Address, paymentAddressId: deposit.Id, actualTokenAddress: TronUsdc);
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.WRONG_TOKEN_REFUND, StablecoinType.USDT, 6.5m,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: deposit.Address, toAddress: "TBuyerRefundAddress",
            actualTokenAddress: TronUsdc, transactionId: deposit.TransactionId);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdc("500000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task T172f_A_Wrong_Token_Refund_After_The_Sweep_Draws_The_Hot_Wallets_Usdc()
    {
        await ConfigureHotWalletAsync();
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.SWEEP, StablecoinType.USDT, 100m,
            BlockchainTransactionStatus.CONFIRMED, toAddress: HotWalletAddress);
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.SWEEP, StablecoinType.USDC, 10m,
            BlockchainTransactionStatus.CONFIRMED, toAddress: HotWalletAddress);
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.WRONG_TOKEN_REFUND, StablecoinType.USDT, 4m,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: HotWalletAddress, toAddress: "TBuyerRefundAddress", actualTokenAddress: TronUsdc);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [HotWalletAddress] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["USDT"] = "100000000",
                ["USDC"] = "6000000",
                ["TRX"] = "0",
            },
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.True(outcome.HotWalletChecked);
        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task T172f_A_Row_Of_Another_Network_With_The_Same_Sender_Is_Not_This_Deposits()
    {
        var deposit = await SeedDepositAddressAsync("TDepositT172fSameString");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 50m);
        // Same sender text, other network: not an outflow of this TRON deposit.
        await SeedBlockchainTransactionAsync(BlockchainTransactionType.BUYER_REFUND, StablecoinType.USDT, 50m,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: deposit.Address, toAddress: "0x7373737373737373737373737373737373737373",
            network: BlockchainNetwork.ETHEREUM);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("50000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task T172f_A_Shortfall_After_A_Refund_Is_Still_Reported()
    {
        // The fix must not hide a real difference: 50 in, 30 refunded, chain 19.
        var deposit = await SeedDepositAddressAsync("TDepositT172fShortfall");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 50m);
        await SeedRefundAsync(deposit, BlockchainTransactionType.BUYER_REFUND, 30m);

        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [deposit.Address] = SnapshotForUsdt("19000000"),
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(1, outcome.MismatchCount);
        var push = Assert.Single(_publisher.Mismatches);
        Assert.Equal(20m, push.Expected);
        Assert.Equal(19m, push.Actual);
    }

    private Task SeedRefundAsync(PaymentAddress deposit, BlockchainTransactionType type, decimal amount) =>
        SeedBlockchainTransactionAsync(type, StablecoinType.USDT, amount,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: deposit.Address, toAddress: "TBuyerRefundAddress",
            transactionId: deposit.TransactionId);

    private Task SeedEthereumInflowAsync(PaymentAddress deposit, BlockchainTransactionType type, decimal amount) =>
        SeedBlockchainTransactionAsync(type, StablecoinType.USDT, amount,
            BlockchainTransactionStatus.CONFIRMED,
            toAddress: deposit.Address, paymentAddressId: deposit.Id,
            network: BlockchainNetwork.ETHEREUM);

    private Task SeedEthereumOutflowAsync(
        PaymentAddress deposit, BlockchainTransactionType type, decimal amount, string sender)
    {
        var toHot = type is BlockchainTransactionType.SWEEP or BlockchainTransactionType.REFUND_FEE_SWEEP;
        return SeedBlockchainTransactionAsync(type, StablecoinType.USDT, amount,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: sender,
            toAddress: toHot ? "0x7171717171717171717171717171717171717171" : "0x7272727272727272727272727272727272727272",
            paymentAddressId: toHot ? deposit.Id : null,
            network: BlockchainNetwork.ETHEREUM,
            transactionId: toHot ? null : deposit.TransactionId);
    }

    private Task SeedEthereumSpamAsync(PaymentAddress deposit, string contract, decimal amount) =>
        SeedBlockchainTransactionAsync(BlockchainTransactionType.SPAM_TOKEN_INCOMING, StablecoinType.USDT, amount,
            BlockchainTransactionStatus.CONFIRMED,
            fromAddress: "0x7474747474747474747474747474747474747474", toAddress: deposit.Address,
            paymentAddressId: deposit.Id, network: BlockchainNetwork.ETHEREUM,
            actualTokenAddress: contract);

    // ─── Seeding helpers ────────────────────────────────────────────────

    private static IReadOnlyDictionary<string, string> SnapshotForUsdt(string raw) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["USDT"] = raw,
            ["USDC"] = "0",
            ["TRX"] = "0",
        };

    private static IReadOnlyDictionary<string, string> SnapshotForUsdc(string raw) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["USDT"] = "0",
            ["USDC"] = raw,
            ["TRX"] = "0",
        };

    private async Task<PaymentAddress> SeedDepositAddressAsync(string address)
    {
        // PaymentAddress requires a parent Transaction row (FK). The
        // reconciliation queries IgnoreQueryFilters and only project Id +
        // Address so we keep the parent minimally populated to satisfy
        // SQLite constraints. The wider transaction-lifecycle tests cover
        // the full graph; here we only need a unique key.
        var txId = Guid.NewGuid();
        await SeedParentTransactionAsync(txId);

        var pa = new PaymentAddress
        {
            Id = Guid.NewGuid(),
            TransactionId = txId,
            Address = address,
            HdWalletIndex = FirstDepositHdIndex + _depositSeq++,
            ExpectedAmount = 0m,
            ExpectedToken = StablecoinType.USDT,
            MonitoringStatus = MonitoringStatus.ACTIVE,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
            UpdatedAt = _clock.GetUtcNow().UtcDateTime,
            RowVersion = new byte[8],
        };
        _db.Set<PaymentAddress>().Add(pa);
        await _db.SaveChangesAsync();
        return pa;
    }

    private async Task<Guid> SeedSyntheticStoppedDepositAsync()
    {
        // A STOPPED deposit + its own parent transaction (PaymentAddress has a
        // 1:1 unique TransactionId). STOPPED keeps it out of the deposit
        // reconciliation scan; it exists only to anchor a hot-scope SWEEP row
        // to a valid PaymentAddressId (WP3 CK_..._Type_Sweep).
        var seq = ++_syntheticSweepSeq;
        var txId = Guid.NewGuid();
        await SeedParentTransactionAsync(txId);

        var paId = Guid.NewGuid();
        _db.Set<PaymentAddress>().Add(new PaymentAddress
        {
            Id = paId,
            TransactionId = txId,
            Address = $"TSyntheticSweepDeposit-{seq}",
            HdWalletIndex = 900_000 + seq,
            ExpectedAmount = 0m,
            ExpectedToken = StablecoinType.USDT,
            MonitoringStatus = MonitoringStatus.STOPPED,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
            UpdatedAt = _clock.GetUtcNow().UtcDateTime,
            RowVersion = new byte[8],
        });
        await _db.SaveChangesAsync();
        return paId;
    }

    private async Task SeedParentTransactionAsync(Guid txId)
    {
        // Minimal Transaction row to satisfy PaymentAddress FK. The reconciliation
        // service never reads Transaction fields, only its own
        // BlockchainTransaction + PaymentAddress projections, so default values
        // are sufficient.
        var tx = new Transaction
        {
            Id = txId,
            SellerId = SeedConstants.SystemUserId,
            BuyerId = SeedConstants.SystemUserId,
            Status = TransactionStatus.CREATED,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            StablecoinType = StablecoinType.USDT,
            BuyerIdentificationMethod = BuyerIdentificationMethod.OPEN_LINK,
            InviteToken = $"INV{txId.ToString("N")[..8].ToUpperInvariant()}",
            // Distinct per row: every fixture shares SeedConstants.SystemUserId
            // as the seller, and UQ_Transactions_SellerId_ItemAssetId_Active
            // allows only one open transaction per (seller, item).
            ItemAssetId = txId.ToString("N")[..12],
            SellerPayoutAddress = "TSellerPayoutFixture",
            PaymentTimeoutMinutes = 60,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
            UpdatedAt = _clock.GetUtcNow().UtcDateTime,
            RowVersion = new byte[8],
        };
        _db.Set<Transaction>().Add(tx);
        await _db.SaveChangesAsync();
    }

    private async Task SeedConfirmedDepositInflowAsync(
        Guid paymentAddressId, string depositAddress,
        BlockchainTransactionType type, StablecoinType token, decimal amount)
    {
        // T172f — the webhook writes an inbound row on its deposit's network
        // (T148 RejectOnNetworkAsync); the deposit ledger reads that network only.
        var network = await _db.Set<PaymentAddress>().AsNoTracking()
            .Where(pa => pa.Id == paymentAddressId)
            .Select(pa => pa.Network)
            .FirstAsync();
        await SeedBlockchainTransactionAsync(
            toAddress: depositAddress, paymentAddressId: paymentAddressId,
            type: type, token: token, amount: amount,
            status: BlockchainTransactionStatus.CONFIRMED, network: network);
    }

    private async Task SeedBlockchainTransactionAsync(
        BlockchainTransactionType type,
        StablecoinType token,
        decimal amount,
        BlockchainTransactionStatus status,
        string toAddress = "",
        string fromAddress = "",
        Guid? paymentAddressId = null,
        BlockchainNetwork network = BlockchainNetwork.TRON,
        string? actualTokenAddress = null,
        Guid? transactionId = null)
    {
        // WP3 — CK_BlockchainTransactions_Type_Sweep requires every SWEEP row to
        // carry a deposit PaymentAddressId. Hot-wallet-scope fixtures that don't
        // model a specific deposit get a synthetic STOPPED deposit: it satisfies
        // the constraint while staying out of the deposit reconciliation scan
        // (which excludes MonitoringStatus.STOPPED), so the hot-scope assertions
        // are unaffected.
        if (type == BlockchainTransactionType.SWEEP && paymentAddressId is null)
        {
            paymentAddressId = await SeedSyntheticStoppedDepositAsync();
        }

        // A transaction has at most one SELLER_PAYOUT row (filtered unique
        // index): each payout fixture gets its own parent (T172c tests seed several).
        Guid? payoutParent = null;
        if (type == BlockchainTransactionType.SELLER_PAYOUT && paymentAddressId is null)
        {
            payoutParent = Guid.NewGuid();
            await SeedParentTransactionAsync(payoutParent.Value);
        }

        var txId = transactionId is { } explicitParent
            ? explicitParent
            : payoutParent is { } parent
            ? parent
            : paymentAddressId is null
            ? await EnsureFloatingParentTransactionAsync()
            : await _db.Set<PaymentAddress>().AsNoTracking()
                .Where(pa => pa.Id == paymentAddressId)
                .Select(pa => pa.TransactionId)
                .FirstAsync();

        // CK_BlockchainTransactions_Status_* require ConfirmationCount /
        // ConfirmedAt to line up with Status (06 §3.8).
        var (confirmationCount, confirmedAt) = status switch
        {
            BlockchainTransactionStatus.CONFIRMED => (20, _clock.GetUtcNow().UtcDateTime),
            BlockchainTransactionStatus.PENDING => (5, (DateTime?)null),
            BlockchainTransactionStatus.DETECTED => (0, (DateTime?)null),
            BlockchainTransactionStatus.FAILED => (0, (DateTime?)null),
            _ => (0, (DateTime?)null),
        };

        var row = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = txId,
            PaymentAddressId = paymentAddressId,
            Type = type,
            Token = token,
            ActualTokenAddress = actualTokenAddress,
            Amount = amount,
            // T160c — CK_..._Type_RefundFeeSweep: every unit a collection moves is a recovered fee.
            RefundFeeRecovered = type == BlockchainTransactionType.REFUND_FEE_SWEEP ? amount : null,
            Network = network,
            Status = status,
            FromAddress = fromAddress,
            ToAddress = toAddress,
            TxHash = $"tx-{Guid.NewGuid():N}",
            ConfirmationCount = confirmationCount,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
            ConfirmedAt = confirmedAt,
        };
        _db.Set<BlockchainTransaction>().Add(row);
        await _db.SaveChangesAsync();
    }

    private async Task<Guid> EnsureFloatingParentTransactionAsync()
    {
        // BlockchainTransaction.TransactionId is non-nullable; for hot/cold
        // wallet rows that don't correspond to a deposit, reuse a single
        // synthetic transaction so foreign keys remain satisfied without
        // bloating the test fixture.
        var existing = await _db.Set<Transaction>().AsNoTracking()
            .Where(t => t.InviteToken == "RECON-FLT")
            .Select(t => (Guid?)t.Id)
            .FirstOrDefaultAsync();
        if (existing.HasValue) return existing.Value;

        var txId = Guid.NewGuid();
        var tx = new Transaction
        {
            Id = txId,
            SellerId = SeedConstants.SystemUserId,
            BuyerId = SeedConstants.SystemUserId,
            Status = TransactionStatus.CREATED,
            Price = 0m,
            CommissionRate = 0m,
            CommissionAmount = 0m,
            TotalAmount = 0m,
            StablecoinType = StablecoinType.USDT,
            BuyerIdentificationMethod = BuyerIdentificationMethod.OPEN_LINK,
            InviteToken = "RECON-FLT",
            ItemAssetId = "RECON-FLT-AST",
            SellerPayoutAddress = "TSellerPayoutFloating",
            PaymentTimeoutMinutes = 60,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
            UpdatedAt = _clock.GetUtcNow().UtcDateTime,
            RowVersion = new byte[8],
        };
        _db.Set<Transaction>().Add(tx);
        await _db.SaveChangesAsync();
        return txId;
    }

    private Task SeedColdWalletInflowAsync(StablecoinType token, decimal amount) =>
        SeedColdWalletTransferAsync(token, amount, from: HotWalletAddress, to: ColdWalletAddress);

    private async Task SeedColdWalletTransferAsync(
        StablecoinType token, decimal amount, string from, string to)
    {
        var row = new ColdWalletTransfer
        {
            Amount = amount,
            Token = token,
            FromAddress = from,
            ToAddress = to,
            TxHash = $"cw-{Guid.NewGuid():N}",
            InitiatedByAdminId = SeedConstants.SystemUserId,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };
        _db.Set<ColdWalletTransfer>().Add(row);
        await _db.SaveChangesAsync();
    }

    /// <summary>
    /// Both scopes are keyed on deployment configuration now, not
    /// admin-editable SystemSetting rows (05 §3.3, owner decision 2026-09-16).
    /// </summary>
    private Task ConfigureHotWalletAsync()
    {
        _walletAddresses.HotWalletAddress = HotWalletAddress;
        return Task.CompletedTask;
    }

    private Task ConfigureColdWalletAsync()
    {
        _walletAddresses.ColdWalletAddress = ColdWalletAddress;
        return Task.CompletedTask;
    }


    private async Task<List<AuditLog>> LoadAuditLogsAsync() =>
        await _db.Set<AuditLog>().AsNoTracking()
            .Where(a => a.Action == AuditAction.RECONCILIATION_MISMATCH)
            .ToListAsync();

    // ─── Stubs ──────────────────────────────────────────────────────────

    // ─── T165 — a mismatch leaves the panel (metric + admin event) ──────

    [Fact]
    public async Task T165_Mismatch_IsReportedPerScope_AndRaisesOneAdminEvent()
    {
        // Doğrulama bulgu 1 (⚠ PARA): the mismatch reached only the panel.
        await ConfigureHotWalletAsync();
        await SeedBlockchainTransactionAsync(
            toAddress: HotWalletAddress, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDC, amount: 100m,
            status: BlockchainTransactionStatus.CONFIRMED);
        var deposit = await SeedDepositAddressAsync("TDepositFixture-T165");
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 100m);
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [HotWalletAddress] = SnapshotForUsdc("150000000"), // 50 USDC unexplained
            [deposit.Address] = SnapshotForUsdt("100000000"),  // balanced
        });

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(1, outcome.MismatchCount);
        Assert.Equal(
            new[]
            {
                (BlockchainNetwork.TRON, ReconciliationScope.DepositAddress, 0),
                (BlockchainNetwork.TRON, ReconciliationScope.HotWallet, 1),
            },
            _runs.Mismatches);
        var alert = Assert.IsType<ReconciliationMismatchAdminAlertEvent>(Assert.Single(_outbox.Published));
        Assert.Equal("TRON", alert.Network);
        Assert.Equal(1, alert.MismatchCount);
        Assert.Equal(0, alert.DepositAddressMismatches);
        Assert.Equal(1, alert.HotWalletMismatches);
        Assert.Equal(0, alert.ColdWalletMismatches);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, alert.OccurredAt);
        Assert.NotEqual(Guid.Empty, alert.EventId);
    }

    [Fact]
    public async Task T165_BalancedRound_ReportsZeroForEveryComparedScope_SoTheAlarmResolves_AndRaisesNoEvent()
    {
        await ConfigureHotWalletAsync();
        await ConfigureColdWalletAsync();
        // 80 USDT swept in, then moved hot → cold: hot 0, cold 80.
        await SeedBlockchainTransactionAsync(
            toAddress: HotWalletAddress, type: BlockchainTransactionType.SWEEP,
            token: StablecoinType.USDT, amount: 80m,
            status: BlockchainTransactionStatus.CONFIRMED);
        await SeedColdWalletInflowAsync(StablecoinType.USDT, 80m);
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [HotWalletAddress] = SnapshotForUsdt("0"),
            [ColdWalletAddress] = SnapshotForUsdt("80000000"),
        });

        await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(
            new[]
            {
                (BlockchainNetwork.TRON, ReconciliationScope.DepositAddress, 0),
                (BlockchainNetwork.TRON, ReconciliationScope.HotWallet, 0),
                (BlockchainNetwork.TRON, ReconciliationScope.ColdWallet, 0),
            },
            _runs.Mismatches);
        Assert.Empty(_outbox.Published);
    }

    [Fact]
    public async Task T165_ScopeNotCompared_ReportsNothing_SoAnUncheckedWalletNeverReadsBalanced()
    {
        // Cold wallet only: the hot scope is not compared this round and must
        // keep its last value (no 0 that would resolve an open alarm).
        await ConfigureColdWalletAsync();
        await SeedColdWalletInflowAsync(StablecoinType.USDT, 80m);
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [ColdWalletAddress] = SnapshotForUsdt("70000000"), // 10 USDT short
        });

        await _sut.RunAsync(CancellationToken.None);

        Assert.DoesNotContain(_runs.Mismatches, m => m.Scope == ReconciliationScope.HotWallet);
        Assert.Contains((BlockchainNetwork.TRON, ReconciliationScope.ColdWallet, 1), _runs.Mismatches);
        var alert = Assert.IsType<ReconciliationMismatchAdminAlertEvent>(Assert.Single(_outbox.Published));
        Assert.Equal(1, alert.ColdWalletMismatches);
    }

    [Fact]
    public async Task T165_AbortedRound_ReportsNoMismatchCount_AndNoEvent()
    {
        // The books were not checked: the last mismatch value stays (the
        // reconciliation-network-failed alarm covers the failed round).
        await ConfigureHotWalletAsync();
        _sidecar.QueueUnavailable();

        await _sut.RunAsync(CancellationToken.None);

        Assert.Empty(_runs.Mismatches);
        Assert.Empty(_outbox.Published);
    }

    [Fact]
    public async Task T165_DepositAddressMissingFromSnapshot_DepositScopeNotReported_SoAnOpenAlarmIsNotResolved()
    {
        // T165 kapanış (yeniden doğrulama Y2, ⚠ PARA): the missing address was
        // skipped and the scope reported 0 — a mismatch still standing there
        // read "resolved". The scope was not compared in full: report nothing.
        var balanced = await SeedDepositAddressAsync("TDepositFixture-Y2-balanced");
        await SeedConfirmedDepositInflowAsync(balanced.Id, balanced.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 100m);
        var missing = await SeedDepositAddressAsync("TDepositFixture-Y2-missing");
        await SeedConfirmedDepositInflowAsync(missing.Id, missing.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 40m);
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [balanced.Address] = SnapshotForUsdt("100000000"),
        });

        await _sut.RunAsync(CancellationToken.None);

        Assert.DoesNotContain(_runs.Mismatches, m => m.Scope == ReconciliationScope.DepositAddress);
        Assert.Empty(_outbox.Published);
    }

    [Fact]
    public async Task T165_DepositAddressMissingFromSnapshot_MismatchFoundElsewhere_IsStillReported()
    {
        // A positive count can only keep the alarm firing: still reported.
        var short1 = await SeedDepositAddressAsync("TDepositFixture-Y2-short");
        await SeedConfirmedDepositInflowAsync(short1.Id, short1.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 100m);
        var missing = await SeedDepositAddressAsync("TDepositFixture-Y2-missing2");
        await SeedConfirmedDepositInflowAsync(missing.Id, missing.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 40m);
        _sidecar.QueueSnapshot(blockNumber: 1, addressTokens: new()
        {
            [short1.Address] = SnapshotForUsdt("90000000"), // 10 USDT short
        });

        await _sut.RunAsync(CancellationToken.None);

        Assert.Equal((BlockchainNetwork.TRON, ReconciliationScope.DepositAddress, 1), Assert.Single(_runs.Mismatches));
        var alert = Assert.IsType<ReconciliationMismatchAdminAlertEvent>(Assert.Single(_outbox.Published));
        Assert.Equal(1, alert.DepositAddressMismatches);
    }

    [Fact]
    public async Task T165_EthereumMismatch_CarriesItsNetwork()
    {
        var eth = new EchoBalancesSidecar(); // every address answers 0
        var sut = EthereumSut(eth);
        await SeedEthereumDepositAsync(EthAddress(1));
        var deposit = await _db.Set<PaymentAddress>().SingleAsync();
        await SeedConfirmedDepositInflowAsync(deposit.Id, deposit.Address,
            BlockchainTransactionType.BUYER_PAYMENT, StablecoinType.USDT, 5m);

        await sut.RunAsync(CancellationToken.None);

        Assert.Equal((BlockchainNetwork.ETHEREUM, ReconciliationScope.DepositAddress, 1), Assert.Single(_runs.Mismatches));
        var alert = Assert.IsType<ReconciliationMismatchAdminAlertEvent>(Assert.Single(_outbox.Published));
        Assert.Equal("ETHEREUM", alert.Network);
        Assert.Equal(1, alert.DepositAddressMismatches);
    }

    // ─── T158 (i) — Ethereum balance chunks + failed-round signal ───────

    [Fact]
    public async Task T158_Ethereum_BalanceSnapshot_IsReadInChunksOfTen_AndEveryAddressIsChecked()
    {
        // 10 since the T158 doğrulaması (bulgu (i)) — the arithmetic is in
        // EthereumBalanceSnapshotBudgetTests.
        var eth = new EchoBalancesSidecar();
        var sut = EthereumSut(eth);
        for (var i = 0; i < 45; i++) await SeedEthereumDepositAsync(EthAddress(i));

        var outcome = await sut.RunAsync(CancellationToken.None);

        Assert.Equal(45, outcome.DepositAddressesChecked);
        Assert.Equal(new[] { 10, 10, 10, 10, 5 }, eth.Calls.Select(c => c.Count).ToArray());
        Assert.Equal(45, eth.Calls.SelectMany(c => c).Distinct().Count());
        Assert.All(eth.Calls, c => Assert.True(c.Count <= BlockchainNetworkPolicy.Ethereum.BalanceSnapshotChunkSize));
        Assert.Equal(1_000L, outcome.BlockNumber); // the lowest chunk's block
        Assert.Equal((BlockchainNetwork.ETHEREUM, true), Assert.Single(_runs.Reports));
    }

    [Fact]
    public async Task T158_Ethereum_OneFailedChunk_FailsTheRound_NoPartialCheck_AndIsReportedForTheAlarm()
    {
        var eth = new EchoBalancesSidecar { FailOnCall = 2 };
        var sut = EthereumSut(eth);
        for (var i = 0; i < 45; i++) await SeedEthereumDepositAsync(EthAddress(i));

        var outcome = await sut.RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.DepositAddressesChecked);
        Assert.Equal(2, eth.Calls.Count); // stopped at the failed chunk
        Assert.Empty(await LoadAuditLogsAsync());
        Assert.Equal((BlockchainNetwork.ETHEREUM, false), Assert.Single(_runs.Reports));
    }

    [Fact]
    public async Task T172k_Tron_AnAbortedChunk_FailsTheRound_AndIsReportedFailed()
    {
        // T158 sent TRON as one request; since T172k it is chunked like
        // Ethereum (an unswept deposit costs two TronGrid round trips —
        // TronBalanceSnapshotBudgetTests). The first chunk failing stops the round.
        for (var i = 0; i < 45; i++) await SeedDepositAddressAsync($"TDeposit{i:D30}");
        _sidecar.QueueUnavailable();

        var outcome = await _sut.RunAsync(CancellationToken.None);

        Assert.Equal(10, Assert.Single(_sidecar.Calls).Count);
        Assert.Equal(0, outcome.DepositAddressesChecked);
        Assert.Equal((BlockchainNetwork.TRON, false), Assert.Single(_runs.Reports));
    }

    [Fact]
    public async Task T172k_Tron_BalanceSnapshot_IsReadInChunksOfTen_AndEveryAddressIsChecked()
    {
        var tron = new EchoBalancesSidecar();
        var sut = TronSut(tron);
        for (var i = 0; i < 45; i++) await SeedDepositAddressAsync($"TDeposit{i:D30}");

        var outcome = await sut.RunAsync(CancellationToken.None);

        Assert.Equal(45, outcome.DepositAddressesChecked);
        Assert.Equal(new[] { 10, 10, 10, 10, 5 }, tron.Calls.Select(c => c.Count).ToArray());
        Assert.Equal(45, tron.Calls.SelectMany(c => c).Distinct().Count());
        Assert.Equal((BlockchainNetwork.TRON, true), Assert.Single(_runs.Reports));
    }

    private ReconciliationService EthereumSut(IBlockchainSidecarClient eth) =>
        new(
            _db,
            new FakeBlockchainServiceRegistry().With(BlockchainNetwork.ETHEREUM, sidecar: eth),
            _publisher,
            _walletAddresses,
            _runs,
            _outbox,
            Contracts,
            _clock,
            NullLogger<ReconciliationService>.Instance);

    private ReconciliationService TronSut(IBlockchainSidecarClient tron) =>
        new(
            _db,
            FakeBlockchainServiceRegistry.ForTron(sidecar: tron),
            _publisher,
            _walletAddresses,
            _runs,
            _outbox,
            Contracts,
            _clock,
            NullLogger<ReconciliationService>.Instance);

    private static string EthAddress(int i) => "0x" + i.ToString("x").PadLeft(40, 'e');

    private async Task SeedEthereumDepositAsync(string address)
    {
        var pa = await SeedDepositAddressAsync(address);
        pa.Network = BlockchainNetwork.ETHEREUM;
        await _db.SaveChangesAsync();
    }

    private sealed class RecordingRunObserver : IReconciliationRunObserver
    {
        public List<(BlockchainNetwork Network, bool Succeeded)> Reports { get; } = new();

        public List<(BlockchainNetwork Network, ReconciliationScope Scope, int Mismatches)> Mismatches { get; } = new();

        public void Report(BlockchainNetwork network, bool succeeded) => Reports.Add((network, succeeded));

        public void ReportMismatches(BlockchainNetwork network, ReconciliationScope scope, int mismatches) =>
            Mismatches.Add((network, scope, mismatches));
    }

    private sealed class RecordingOutbox : IOutboxService
    {
        public List<IDomainEvent> Published { get; } = new();

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    /// <summary>Answers every asked address with zero balances; the n-th call (1-based) fails when set.</summary>
    private sealed class EchoBalancesSidecar : IBlockchainSidecarClient
    {
        public List<IReadOnlyList<string>> Calls { get; } = new();
        public int? FailOnCall { get; set; }

        public Task<BlockchainSidecarDeriveResult> DeriveAddressAsync(
            int index, Guid transactionId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<BlockchainSidecarStatus> StartMonitoringAsync(
            PaymentMonitorStartRequest request, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<BlockchainSidecarStatus> StopMonitoringAsync(
            string address, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<BlockchainSidecarStatus> StartPostCancelMonitoringAsync(
            PostCancelMonitorStartRequest request, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<BlockchainSidecarStatus> StopPostCancelMonitoringAsync(
            string address, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<BlockchainSidecarTransferResult> SendHotToColdTransferAsync(
            HotToColdTransferRequest request, CancellationToken cancellationToken) => throw new NotImplementedException();

        public Task<BlockchainSidecarBalancesResult> GetWalletBalancesAsync(
            IReadOnlyList<string> addresses, CancellationToken cancellationToken)
        {
            Calls.Add(addresses.ToList());
            if (FailOnCall == Calls.Count) return Task.FromResult(BlockchainSidecarBalancesResult.Unavailable);
            var rows = addresses
                .Select(a => new BlockchainSidecarAddressBalances(a, new Dictionary<string, string>
                {
                    ["USDT"] = "0",
                    ["USDC"] = "0",
                    ["ETH"] = "0",
                }))
                .ToList();
            return Task.FromResult(new BlockchainSidecarBalancesResult(
                BlockchainSidecarStatus.Success, 1_000L + Calls.Count - 1, rows));
        }
    }

    private sealed class StubBalancesSidecarClient : IBlockchainSidecarClient
    {
        public Queue<BlockchainSidecarBalancesResult> Responses { get; } = new();
        public List<IReadOnlyList<string>> Calls { get; } = new();

        public Task<BlockchainSidecarDeriveResult> DeriveAddressAsync(
            int index, Guid transactionId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<BlockchainSidecarStatus> StartMonitoringAsync(
            PaymentMonitorStartRequest request, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<BlockchainSidecarStatus> StopMonitoringAsync(
            string address, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<BlockchainSidecarStatus> StartPostCancelMonitoringAsync(
            PostCancelMonitorStartRequest request, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<BlockchainSidecarStatus> StopPostCancelMonitoringAsync(
            string address, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<BlockchainSidecarBalancesResult> GetWalletBalancesAsync(
            IReadOnlyList<string> addresses, CancellationToken cancellationToken)
        {
            Calls.Add(addresses);
            return Task.FromResult(Responses.Count > 0
                ? Responses.Dequeue()
                : BlockchainSidecarBalancesResult.Unavailable);
        }

        public Task<BlockchainSidecarTransferResult> SendHotToColdTransferAsync(
            HotToColdTransferRequest request, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public void QueueSnapshot(
            long blockNumber,
            Dictionary<string, IReadOnlyDictionary<string, string>> addressTokens)
        {
            var rows = addressTokens
                .Select(kv => new BlockchainSidecarAddressBalances(kv.Key, kv.Value))
                .ToList();
            Responses.Enqueue(new BlockchainSidecarBalancesResult(
                BlockchainSidecarStatus.Success, blockNumber, rows));
        }

        public void QueueUnavailable() =>
            Responses.Enqueue(BlockchainSidecarBalancesResult.Unavailable);
    }

    private sealed class RecordingPublisher : INotificationRealtimePublisher
    {
        public List<NotificationRealtimePayloads.AdminReconciliationMismatch> Mismatches { get; } = new();

        public Task PublishNewNotificationAsync(
            Guid userId,
            NotificationRealtimePayloads.NewNotification payload,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PublishUnreadCountChangedAsync(
            Guid userId,
            NotificationRealtimePayloads.UnreadCountChanged payload,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PublishTelegramConnectedAsync(
            Guid userId,
            NotificationRealtimePayloads.TelegramConnected payload,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PublishDiscordConnectedAsync(
            Guid userId,
            NotificationRealtimePayloads.DiscordConnected payload,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PublishMaintenanceStatusChangedAsync(
            NotificationRealtimePayloads.MaintenanceStatusChanged payload,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PublishAdminReconciliationMismatchAsync(
            NotificationRealtimePayloads.AdminReconciliationMismatch payload,
            CancellationToken cancellationToken)
        {
            Mismatches.Add(payload);
            return Task.CompletedTask;
        }

        public Task PublishAdminHotWalletThresholdBreachedAsync(
            NotificationRealtimePayloads.AdminHotWalletThresholdBreached payload,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
