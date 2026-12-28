using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.Services.Reconciliation;
using Skinora.API.Tests.Common;
using Skinora.Platform.Application.Wallets;
using Skinora.Platform.Domain.Entities;
using Skinora.Realtime.Application;
using Skinora.Realtime.Application.Contracts;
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
    private readonly RecordingRealtime _realtime = new();
    private readonly RecordingLogger _log = new();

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
        Assert.Equal(AddressOf(network, position), audit.EntityId);
        // Every address read exactly once.
        Assert.Equal(250, chain.Calls.Sum(c => c.Count));
        Assert.Equal(250, chain.Calls.SelectMany(c => c).Distinct().Count());
    }

    [Theory]
    [InlineData(97)]
    [InlineData(98)]
    [InlineData(99)]
    [InlineData(196)]
    [InlineData(197)]
    public async Task Every_Address_Is_Read_Exactly_Once_Around_The_Page_Borders(int count)
    {
        await SeedDepositsAsync(BlockchainNetwork.ETHEREUM, count);
        var chain = new ScriptedSidecar();

        var outcome = await Sut(BlockchainNetwork.ETHEREUM, chain).RunAsync(CancellationToken.None);

        Assert.Equal(count, outcome.DepositAddressesChecked);
        Assert.Equal(
            Enumerable.Range(1, count).Select(i => AddressOf(BlockchainNetwork.ETHEREUM, i)),
            chain.Calls.SelectMany(c => c));
        // Requests stay full across the page border: only the last one is short.
        Assert.All(chain.Calls.SkipLast(1), c => Assert.Equal(10, c.Count));
    }

    [Fact]
    public async Task The_Wallets_Are_Read_After_The_Last_Page_Even_When_They_Fall_Into_Different_Requests()
    {
        const string hot = "0x1111111111111111111111111111111111111111";
        const string cold = "0x2222222222222222222222222222222222222222";
        _wallets.Pairs[BlockchainNetwork.ETHEREUM] = new PlatformWalletAddresses(BlockchainNetwork.ETHEREUM, hot, cold);
        await SeedDepositsAsync(BlockchainNetwork.ETHEREUM, 109);
        var chain = new ScriptedSidecar();
        chain.Raw[hot] = "1000000";
        chain.Raw[cold] = "2000000";

        var outcome = await Sut(BlockchainNetwork.ETHEREUM, chain).RunAsync(CancellationToken.None);

        Assert.True(outcome.HotWalletChecked);
        Assert.True(outcome.ColdWalletChecked);
        Assert.Equal(2, outcome.MismatchCount);
        Assert.Equal(hot, chain.Calls[^2][^1]);
        Assert.Equal([cold], chain.Calls[^1]);
        Assert.Equal(
            [
                (BlockchainNetwork.ETHEREUM, ReconciliationScope.DepositAddress, 0),
                (BlockchainNetwork.ETHEREUM, ReconciliationScope.HotWallet, 1),
                (BlockchainNetwork.ETHEREUM, ReconciliationScope.ColdWallet, 1),
            ],
            _runs.Mismatches);
    }

    // ─── the set of addresses changes during the round ──────────────────

    [Fact]
    public async Task A_Deposit_Created_During_The_Round_Neither_Shifts_The_Pages_Nor_Raises_A_Mismatch()
    {
        const BlockchainNetwork network = BlockchainNetwork.ETHEREUM;
        await SeedDepositsAsync(network, 250);
        var behind = "0xaa" + new string('0', 38);
        var ahead = "0xbb" + new string('0', 38);
        var chain = new ScriptedSidecar
        {
            OnCall = async (call, _) =>
            {
                if (call != 12) return true; // the second page is being read
                await using var other = new AppDbContext(_options);
                AddDeposit(other, network, new Guid(8, (short)network, 0, new byte[8]), behind, 900);
                AddDeposit(other, network, new Guid((240 * 16) + 8, (short)network, 0, new byte[8]), ahead, 901);
                await other.SaveChangesAsync();
                return true;
            },
        };

        var first = await Sut(network, chain).RunAsync(CancellationToken.None);

        var read = chain.Calls.SelectMany(c => c).ToList();
        Assert.Equal(251, first.DepositAddressesChecked);
        Assert.Equal(0, first.MismatchCount);
        Assert.Equal(read.Count, read.Distinct().Count());
        Assert.Contains(ahead, read);
        Assert.DoesNotContain(behind, read); // its Id sorts before the cursor: the next daily round reads it
        Assert.Empty(await AuditsAsync());

        chain.OnCall = null;
        chain.Calls.Clear();
        var second = await Sut(network, chain).RunAsync(CancellationToken.None);
        Assert.Equal(252, second.DepositAddressesChecked);
        Assert.Contains(behind, chain.Calls.SelectMany(c => c));
    }

    [Fact]
    public async Task Deposits_Stopped_During_The_Round_Do_Not_Make_Others_Be_Skipped()
    {
        // With an offset ("skip 98") stopping 10 read deposits would skip 10 unread ones.
        const BlockchainNetwork network = BlockchainNetwork.ETHEREUM;
        await SeedDepositsAsync(network, 250);
        var chain = new ScriptedSidecar
        {
            OnCall = async (call, _) =>
            {
                if (call != 9) return true; // page 1 is still being read
                await using var other = new AppDbContext(_options);
                for (var i = 1; i <= 10; i++)
                {
                    var id = IdOf(network, i);
                    var row = await other.Set<PaymentAddress>().SingleAsync(pa => pa.Id == id);
                    row.MonitoringStatus = MonitoringStatus.STOPPED;
                }
                await other.SaveChangesAsync();
                return true;
            },
        };

        await Sut(network, chain).RunAsync(CancellationToken.None);

        Assert.Equal(250, chain.Calls.SelectMany(c => c).Distinct().Count());
    }

    [Fact]
    public async Task Each_Chunk_Is_Compared_With_The_Ledger_Of_The_Moment_It_Was_Read()
    {
        // A payment confirmed after its deposit's balance was read is not a
        // shortfall: comparing every balance with the ledger at the end of a
        // long round would report one (08 §11.8).
        const BlockchainNetwork network = BlockchainNetwork.ETHEREUM;
        await SeedDepositsAsync(network, 120);
        var chain = new ScriptedSidecar
        {
            OnCall = async (call, _) =>
            {
                if (call == 11) await AddConfirmedInflowAsync(network, 1, 25m);
                return true;
            },
        };

        var outcome = await Sut(network, chain).RunAsync(CancellationToken.None);

        Assert.Equal(0, outcome.MismatchCount);
        Assert.Empty(await AuditsAsync());
    }

    // ─── a round that was not read to the end has no result ─────────────

    [Fact]
    public async Task A_Network_That_Drops_Mid_Round_Reports_Nothing_While_The_Other_One_Completes()
    {
        await SeedDepositsAsync(BlockchainNetwork.TRON, 150);
        await SeedDepositsAsync(BlockchainNetwork.ETHEREUM, 150);
        var tron = new ScriptedSidecar { OnCall = (call, _) => Task.FromResult(call < 12) };
        tron.Raw[AddressOf(BlockchainNetwork.TRON, 3)] = "7000000"; // a real deviation, read in chunk 1
        var ethereum = new ScriptedSidecar();
        ethereum.Raw[AddressOf(BlockchainNetwork.ETHEREUM, 140)] = "9000000";
        var services = new FakeBlockchainServiceRegistry()
            .With(BlockchainNetwork.TRON, sidecar: tron)
            .With(BlockchainNetwork.ETHEREUM, sidecar: ethereum);

        var outcome = await Sut(services).RunAsync(CancellationToken.None);

        Assert.Equal(150, outcome.DepositAddressesChecked);
        Assert.Equal(1, outcome.MismatchCount);
        Assert.Contains((BlockchainNetwork.TRON, false), _runs.Reports);
        Assert.Contains((BlockchainNetwork.ETHEREUM, true), _runs.Reports);
        Assert.Equal(2, _runs.Reports.Count);
        Assert.DoesNotContain(_runs.Mismatches, m => m.Network == BlockchainNetwork.TRON);
        Assert.Equal(AddressOf(BlockchainNetwork.ETHEREUM, 140), Assert.Single(await AuditsAsync()).EntityId);
        var alert = Assert.IsType<ReconciliationMismatchAdminAlertEvent>(Assert.Single(_outbox.Published));
        Assert.Equal(nameof(BlockchainNetwork.ETHEREUM), alert.Network);
        Assert.Single(_realtime.ReconciliationMismatches);
    }

    [Theory]
    [InlineData(false, 2)] // the balances client throws on the cancelled token
    [InlineData(true, 2)]  // …or, as the HTTP client does, answers "unavailable"
    [InlineData(true, 0)]  // …and on its last allowed read: a shutdown is not a failed network
    public async Task A_Round_Cancelled_Half_Way_Records_Nothing(bool answeredUnavailable, int readsLeft)
    {
        var policy = readsLeft == 0 ? ReconciliationChunkRetryPolicy.None : ReconciliationChunkRetryPolicy.Production;
        const BlockchainNetwork network = BlockchainNetwork.ETHEREUM;
        await SeedDepositsAsync(network, 150);
        using var cts = new CancellationTokenSource();
        var chain = new ScriptedSidecar
        {
            OnCall = async (call, _) =>
            {
                if (call < 12) return true;
                await cts.CancelAsync();
                if (answeredUnavailable) return false;
                throw new OperationCanceledException(cts.Token);
            },
        };
        chain.Raw[AddressOf(network, 3)] = "7000000";

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Sut(network, chain, policy).RunAsync(cts.Token));

        await AssertNothingRecordedAsync();
        Assert.Empty(_runs.Reports);
        Assert.Equal((1, 1), (_runs.Begun, _runs.Ended));
    }

    [Fact]
    public async Task A_Round_That_Breaks_Half_Way_Records_Nothing()
    {
        const BlockchainNetwork network = BlockchainNetwork.ETHEREUM;
        await SeedDepositsAsync(network, 150);
        var chain = new ScriptedSidecar
        {
            OnCall = (call, _) => call < 12
                ? Task.FromResult(true)
                : throw new InvalidOperationException("ledger connection lost"),
        };
        chain.Raw[AddressOf(network, 3)] = "7000000";

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Sut(network, chain).RunAsync(CancellationToken.None));

        await AssertNothingRecordedAsync();
        Assert.Equal((1, 1), (_runs.Begun, _runs.Ended));
    }

    // ─── failed chunk: at most two more reads, 30 s apart (08 §11.8) ────

    [Fact]
    public async Task A_Failed_Chunk_Is_Read_Again_After_30_Seconds_And_The_Round_Completes()
    {
        const BlockchainNetwork network = BlockchainNetwork.ETHEREUM;
        await SeedDepositsAsync(network, 25);
        var chain = new ScriptedSidecar { OnCall = (call, _) => Task.FromResult(call is not (2 or 3)) };
        chain.Raw[AddressOf(network, 24)] = "5000000";

        var round = Sut(network, chain, ReconciliationChunkRetryPolicy.Production).RunAsync(CancellationToken.None);

        await WaitForCallsAsync(chain, 2);
        _clock.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(100);
        Assert.Equal(2, chain.Calls.Count);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await WaitForCallsAsync(chain, 3);
        await Task.Delay(100);
        Assert.Equal(3, chain.Calls.Count);
        _clock.Advance(TimeSpan.FromSeconds(30));
        var outcome = await round.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(25, outcome.DepositAddressesChecked);
        Assert.Equal(1, outcome.MismatchCount);
        // The same ten addresses were asked again; no other chunk was repeated.
        Assert.Equal(chain.Calls[1], chain.Calls[2]);
        Assert.Equal(chain.Calls[1], chain.Calls[3]);
        Assert.Equal(new[] { 10, 10, 10, 10, 5 }, chain.Calls.Select(c => c.Count).ToArray());
        Assert.Equal((network, true), Assert.Single(_runs.Reports));
    }

    [Fact]
    public async Task A_Chunk_That_Fails_Three_Times_Ends_The_Networks_Round_Without_A_Result()
    {
        const BlockchainNetwork network = BlockchainNetwork.ETHEREUM;
        await SeedDepositsAsync(network, 25);
        var chain = new ScriptedSidecar { OnCall = (call, _) => Task.FromResult(call == 1) };
        chain.Raw[AddressOf(network, 3)] = "5000000"; // read, but the round never completes

        var round = Sut(network, chain, ReconciliationChunkRetryPolicy.Production).RunAsync(CancellationToken.None);
        await WaitForCallsAsync(chain, 2);
        await AdvanceUntilAsync(() => chain.Calls.Count == 3);
        await AdvanceUntilAsync(() => round.IsCompleted);
        var outcome = await round;

        Assert.Equal(4, chain.Calls.Count); // chunk 1, then chunk 2 three times; chunk 3 never
        Assert.Equal(0, outcome.DepositAddressesChecked);
        Assert.Equal(0, outcome.MismatchCount);
        Assert.Equal((network, false), Assert.Single(_runs.Reports));
        await AssertNothingRecordedAsync();
        // …but the mismatch it had found leaves a trace in the log.
        var line = Assert.Single(_log.Errors);
        Assert.Contains("after 10 deposit address(es)", line);
        Assert.Contains("1 mismatch(es) found before that were not recorded", line);
    }

    [Fact]
    public void The_Production_Policy_Is_The_Documented_One()
    {
        Assert.Equal(2, ReconciliationChunkRetryPolicy.Production.MaxRetries);
        Assert.Equal(TimeSpan.FromSeconds(30), ReconciliationChunkRetryPolicy.Production.Delay);
    }

    // ─── it only reads (criterion 9) ────────────────────────────────────

    [Fact]
    public async Task The_Round_Changes_No_Transaction_Deposit_Or_Transfer_And_Asks_Only_For_Balances()
    {
        const BlockchainNetwork network = BlockchainNetwork.ETHEREUM;
        await SeedDepositsAsync(network, 120);
        await AddConfirmedInflowAsync(network, 1, 25m);
        var chain = new ScriptedSidecar();
        chain.Raw[AddressOf(network, 110)] = "5000000";
        var services = new FakeBlockchainServiceRegistry().With(network, sidecar: chain);
        var before = await MoneyRowsAsync();
        var eventsBefore = _outbox.Published.Count;

        var outcome = await Sut(services).RunAsync(CancellationToken.None);

        Assert.Equal(2, outcome.MismatchCount); // the missing 25 and the surplus 5
        Assert.Equal(before, await MoneyRowsAsync());
        // ScriptedSidecar throws on everything but GetWalletBalancesAsync; the
        // transfer client and the fee estimator were never even resolved.
        Assert.All(services.Requests, r => Assert.Equal("Sidecar", r.Kind));
        Assert.All(_outbox.Published.Skip(eventsBefore), e => Assert.IsType<ReconciliationMismatchAdminAlertEvent>(e));
    }

    // ─── helpers ────────────────────────────────────────────────────────

    private async Task AssertNothingRecordedAsync()
    {
        Assert.Empty(_runs.Mismatches);
        Assert.Empty(await AuditsAsync());
        Assert.Empty(_outbox.Published);
        Assert.Empty(_realtime.ReconciliationMismatches);
    }

    private async Task<string> MoneyRowsAsync()
    {
        await using var read = new AppDbContext(_options);
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            Transactions = await read.Set<Transaction>().AsNoTracking().OrderBy(t => t.Id)
                .Select(t => new { t.Id, t.Status, t.UpdatedAt, t.IsOnHold }).ToListAsync(),
            Deposits = await read.Set<PaymentAddress>().AsNoTracking().OrderBy(p => p.Id)
                .Select(p => new { p.Id, p.MonitoringStatus, p.UpdatedAt }).ToListAsync(),
            Rows = await read.Set<BlockchainTransaction>().AsNoTracking().OrderBy(b => b.Id)
                .Select(b => new { b.Id, b.Status, b.Amount, b.TxHash }).ToListAsync(),
        });
    }

    private static async Task WaitForCallsAsync(ScriptedSidecar chain, int count)
    {
        for (var i = 0; i < 1_000 && chain.Calls.Count < count; i++) await Task.Delay(10);
        Assert.Equal(count, chain.Calls.Count);
        await Task.Delay(50); // let the round reach its wait
    }

    private async Task AdvanceUntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 1_000 && !done(); i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5);
        }
        Assert.True(done());
    }

    private async Task AddConfirmedInflowAsync(BlockchainNetwork network, int deposit, decimal amount)
    {
        await using var other = new AppDbContext(_options);
        var id = IdOf(network, deposit);
        var address = await other.Set<PaymentAddress>().AsNoTracking().SingleAsync(pa => pa.Id == id);
        other.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = address.TransactionId,
            PaymentAddressId = id,
            Type = BlockchainTransactionType.BUYER_PAYMENT,
            Token = StablecoinType.USDT,
            Amount = amount,
            Network = network,
            Status = BlockchainTransactionStatus.CONFIRMED,
            FromAddress = "0x3333333333333333333333333333333333333333",
            ToAddress = address.Address,
            TxHash = $"tx-{Guid.NewGuid():N}",
            ConfirmationCount = 64,
            CreatedAt = Start.UtcDateTime,
            ConfirmedAt = Start.UtcDateTime,
        });
        await other.SaveChangesAsync();
    }

    private ReconciliationService Sut(
        BlockchainNetwork network, IBlockchainSidecarClient sidecar, ReconciliationChunkRetryPolicy? retry = null) =>
        Sut(new FakeBlockchainServiceRegistry().With(network, sidecar: sidecar), retry);

    private ReconciliationService Sut(
        IBlockchainServiceRegistry services, ReconciliationChunkRetryPolicy? retry = null) =>
        new(
            _db,
            services,
            _realtime,
            _wallets,
            _runs,
            _outbox,
            Contracts,
            _clock,
            _log,
            retry);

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

    private sealed class RecordingLogger : ILogger<ReconciliationService>
    {
        public List<string> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) Errors.Add(formatter(state, exception));
        }
    }

    private sealed class RecordingObserver : IReconciliationRunObserver
    {
        public List<(BlockchainNetwork Network, bool Succeeded)> Reports { get; } = [];

        public List<(BlockchainNetwork Network, ReconciliationScope Scope, int Mismatches)> Mismatches { get; } = [];

        public void Report(BlockchainNetwork network, bool succeeded) => Reports.Add((network, succeeded));

        public void ReportMismatches(BlockchainNetwork network, ReconciliationScope scope, int mismatches) =>
            Mismatches.Add((network, scope, mismatches));

        public int Begun { get; private set; }

        public int Ended { get; private set; }

        public IDisposable BeginRun()
        {
            Begun++;
            return new Run(this);
        }

        private sealed class Run(RecordingObserver owner) : IDisposable
        {
            public void Dispose() => owner.Ended++;
        }
    }

    private sealed class RecordingRealtime : INotificationRealtimePublisher
    {
        public List<NotificationRealtimePayloads.AdminReconciliationMismatch> ReconciliationMismatches { get; } = [];

        public Task PublishAdminReconciliationMismatchAsync(
            NotificationRealtimePayloads.AdminReconciliationMismatch payload, CancellationToken cancellationToken)
        {
            ReconciliationMismatches.Add(payload);
            return Task.CompletedTask;
        }

        public Task PublishNewNotificationAsync(
            Guid userId, NotificationRealtimePayloads.NewNotification payload, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task PublishUnreadCountChangedAsync(
            Guid userId, NotificationRealtimePayloads.UnreadCountChanged payload, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task PublishTelegramConnectedAsync(
            Guid userId, NotificationRealtimePayloads.TelegramConnected payload, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task PublishDiscordConnectedAsync(
            Guid userId, NotificationRealtimePayloads.DiscordConnected payload, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task PublishMaintenanceStatusChangedAsync(
            NotificationRealtimePayloads.MaintenanceStatusChanged payload, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task PublishAdminHotWalletThresholdBreachedAsync(
            NotificationRealtimePayloads.AdminHotWalletThresholdBreached payload, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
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
