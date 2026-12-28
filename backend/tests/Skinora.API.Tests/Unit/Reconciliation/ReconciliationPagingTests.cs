using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.Services.Reconciliation;
using Skinora.API.Tests.Common;
using Skinora.API.Tests.Integration;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Domain.Seed;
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
/// T180 (⚠ PARA) — the daily ledger reconciliation reads <b>every</b> watched
/// deposit address (05 §12.10, 08 §11.8), not only the 98 oldest ones.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ReconciliationPagingTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 3, 0, 0, TimeSpan.Zero);

    private static readonly IStablecoinContractRegistry Contracts =
        StablecoinContractRegistry.FromOptions(new StablecoinContractOptions(), new StablecoinContractOptions());

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly AppDbContext _db;
    private readonly FakeTimeProvider _clock = new(Start);
    private readonly StubPlatformWalletAddressProvider _wallets = new();
    private readonly RecordingObserver _runs = new();
    private readonly RecordingOutbox _outbox = new();
    private readonly AdminMaintenanceEndpointTests.CapturingRealtimePublisher _realtime = new();

    public ReconciliationPagingTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        _db = new AppDbContext(_options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM, 99)]
    [InlineData(BlockchainNetwork.ETHEREUM, 175)]
    [InlineData(BlockchainNetwork.ETHEREUM, 250)]
    [InlineData(BlockchainNetwork.TRON, 250)]
    public async Task A_Deviation_After_The_98th_Address_Is_Found_Among_250(BlockchainNetwork network, int position)
    {
        // Position = 1-based place in both the creation and the Id order.
        await SeedDepositsAsync(network, 250);
        var chain = new ScriptedSidecar();
        chain.Raw[AddressOf(network, position)] = "5000000";

        var outcome = await Sut(network, chain).RunAsync(CancellationToken.None);

        Assert.Equal(1, outcome.MismatchCount);
        Assert.Equal(250, outcome.DepositAddressesChecked);
        var audit = Assert.Single(await AuditsAsync());
        Assert.Contains(AddressOf(network, position), audit.NewValue, StringComparison.Ordinal);
        // Every address read exactly once.
        Assert.Equal(250, chain.Calls.Sum(c => c.Count));
        Assert.Equal(250, chain.Calls.SelectMany(c => c).Distinct().Count());
    }

    // ─── helpers ────────────────────────────────────────────────────────

    private ReconciliationService Sut(BlockchainNetwork network, IBlockchainSidecarClient sidecar) =>
        Sut(new FakeBlockchainServiceRegistry().With(network, sidecar: sidecar));

    private ReconciliationService Sut(IBlockchainServiceRegistry services) =>
        new(
            _db,
            services,
            _realtime,
            _wallets,
            _runs,
            _outbox,
            Contracts,
            _clock,
            NullLogger<ReconciliationService>.Instance);

    private Task<List<AuditLog>> AuditsAsync() =>
        _db.Set<AuditLog>().AsNoTracking()
            .Where(a => a.Action == AuditAction.RECONCILIATION_MISMATCH)
            .ToListAsync();

    private static string AddressOf(BlockchainNetwork network, int i) =>
        network == BlockchainNetwork.TRON
            ? "TDeposit" + i.ToString("D25", CultureInfo.InvariantCulture)
            : "0xde" + i.ToString("x38", CultureInfo.InvariantCulture);

    /// <summary>Deposits 1…count, created in that order, with Ids in that order too (SQLite compares the text form).</summary>
    private async Task SeedDepositsAsync(BlockchainNetwork network, int count)
    {
        for (var i = 1; i <= count; i++) AddDeposit(_db, network, IdOf(network, i), AddressOf(network, i), i);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private static Guid IdOf(BlockchainNetwork network, int i) =>
        new(i * 16, (short)network, 0, new byte[8]);

    private static void AddDeposit(
        AppDbContext db, BlockchainNetwork network, Guid id, string address, int index)
    {
        var txId = Guid.NewGuid();
        var createdAt = Start.UtcDateTime.AddDays(-1).AddSeconds(index);
        db.Set<Transaction>().Add(new Transaction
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
            InviteToken = $"INV{txId:N}"[..20],
            ItemAssetId = txId.ToString("N")[..12],
            SellerPayoutAddress = "TSellerPayoutFixture",
            PaymentTimeoutMinutes = 60,
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
            RowVersion = new byte[8],
        });
        db.Set<PaymentAddress>().Add(new PaymentAddress
        {
            Id = id,
            TransactionId = txId,
            Network = network,
            Address = address,
            HdWalletIndex = ((int)network * 100_000) + index,
            ExpectedAmount = 0m,
            ExpectedToken = StablecoinType.USDT,
            MonitoringStatus = MonitoringStatus.ACTIVE,
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
            RowVersion = new byte[8],
        });
    }

    private sealed class RecordingObserver : IReconciliationRunObserver
    {
        public List<(BlockchainNetwork Network, bool Succeeded)> Reports { get; } = [];

        public List<(BlockchainNetwork Network, ReconciliationScope Scope, int Mismatches)> Mismatches { get; } = [];

        public void Report(BlockchainNetwork network, bool succeeded) => Reports.Add((network, succeeded));

        public void ReportMismatches(BlockchainNetwork network, ReconciliationScope scope, int mismatches) =>
            Mismatches.Add((network, scope, mismatches));
    }

    private sealed class RecordingOutbox : IOutboxService
    {
        public List<IDomainEvent> Published { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Answers every asked address with zero balances unless <see cref="Raw"/>
    /// says otherwise; <see cref="OnCall"/> (1-based call number) runs first and
    /// may fail the call.
    /// </summary>
    private sealed class ScriptedSidecar : IBlockchainSidecarClient
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        /// <summary>Raw USDT balance per address; absent = 0.</summary>
        public Dictionary<string, string> Raw { get; } = [];

        public Func<int, IReadOnlyList<string>, Task<bool>>? OnCall { get; set; }

        public async Task<BlockchainSidecarBalancesResult> GetWalletBalancesAsync(
            IReadOnlyList<string> addresses, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(addresses.ToList());
            if (OnCall is { } hook && !await hook(Calls.Count, addresses))
            {
                return BlockchainSidecarBalancesResult.Unavailable;
            }
            var rows = addresses
                .Select(a => new BlockchainSidecarAddressBalances(a, new Dictionary<string, string>
                {
                    ["USDT"] = Raw.GetValueOrDefault(a, "0"),
                    ["USDC"] = "0",
                }))
                .ToList();
            return new BlockchainSidecarBalancesResult(BlockchainSidecarStatus.Success, 1_000L + Calls.Count - 1, rows);
        }

        public Task<BlockchainSidecarDeriveResult> DeriveAddressAsync(
            int index, Guid transactionId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BlockchainSidecarStatus> StartMonitoringAsync(
            PaymentMonitorStartRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BlockchainSidecarStatus> StopMonitoringAsync(
            string address, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BlockchainSidecarStatus> StartPostCancelMonitoringAsync(
            PostCancelMonitorStartRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BlockchainSidecarStatus> StopPostCancelMonitoringAsync(
            string address, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BlockchainSidecarTransferResult> SendHotToColdTransferAsync(
            HotToColdTransferRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
