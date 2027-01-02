using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.API.Services.Reconciliation;
using Skinora.API.Tests.Common;
using Skinora.Platform.Application.Wallets;
using Skinora.Platform.Domain.Entities;
using Skinora.Realtime.Application;
using Skinora.Shared.Blockchain;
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
/// T229 (⚠ PARA görünürlüğü, backlog StackStartReconciliationBeforePaymentServices)
/// — the blockchain services start after the backend, so the round Hangfire
/// makes up for at start always found them closed and raised
/// <c>reconciliation-network-failed</c> until 03:00 the next day. The round waits
/// for a service that is not open yet; an open service's error is reported as
/// before. The real HTTP client runs over a scripted connection, because "not
/// open yet" is decided there.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ReconciliationServiceReadinessTests : IDisposable
{
    private const string TronWallet = "TXhotWalletFakeFakeFakeFakeFake1234";
    private const string EthereumWallet = "0x1111111111111111111111111111111111111111";

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly PassingClock _clock = new();
    private readonly DateTimeOffset _start;
    private readonly List<(BlockchainNetwork Network, bool Succeeded, TimeSpan After)> _reports = [];
    private readonly Mock<IReconciliationRunObserver> _runs = new();
    private readonly Mock<IOutboxService> _outbox = new();
    private readonly FakeBlockchainServiceRegistry _services = new();
    private readonly StubPlatformWalletAddressProvider _wallets = new();

    public ReconciliationServiceReadinessTests()
    {
        _start = _clock.GetUtcNow();
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _runs.Setup(r => r.BeginRun()).Returns(Mock.Of<IDisposable>());
        _runs.Setup(r => r.Report(It.IsAny<BlockchainNetwork>(), It.IsAny<bool>()))
            .Callback((BlockchainNetwork network, bool succeeded) =>
                _reports.Add((network, succeeded, _clock.GetUtcNow() - _start)));
        _wallets.Pairs[BlockchainNetwork.TRON] = new PlatformWalletAddresses(BlockchainNetwork.TRON, TronWallet, null);
        _wallets.Pairs[BlockchainNetwork.ETHEREUM] = new PlatformWalletAddresses(BlockchainNetwork.ETHEREUM, EthereumWallet, null);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    // ─── not open yet: the round waits ──────────────────────────────────

    public static TheoryData<BlockchainNetwork, string> NotOpenYet() => new()
    {
        { BlockchainNetwork.TRON, nameof(Refused) },
        { BlockchainNetwork.TRON, nameof(NoSuchHost) },
        { BlockchainNetwork.ETHEREUM, nameof(Refused) },
        { BlockchainNetwork.ETHEREUM, nameof(FirstBlockNotRead) },
    };

    [Theory]
    [MemberData(nameof(NotOpenYet))]
    public async Task A_Service_That_Opens_Four_Minutes_Later_Does_Not_Fail_The_Round(
        BlockchainNetwork network, string answer)
    {
        var service = Serve(network, after => after < TimeSpan.FromMinutes(4) ? Answer(answer) : Balances(network, "0"));

        var outcome = await RunAsync();

        var report = Assert.Single(_reports);
        Assert.Equal((network, true), (report.Network, report.Succeeded));
        Assert.Equal(TimeSpan.FromMinutes(4), report.After);
        Assert.True(outcome.HotWalletChecked);
        Assert.True(service.Calls > 1);
        _runs.Verify(r => r.BeginRun(), Times.Once);
    }

    [Fact]
    public async Task A_Network_Whose_Service_Is_Open_Does_Not_Wait_For_The_Other()
    {
        // TRON comes first in the round, so it is the one that is closed.
        Serve(BlockchainNetwork.TRON, after => after < TimeSpan.FromMinutes(8) ? Refused() : Balances(BlockchainNetwork.TRON, "0"));
        Serve(BlockchainNetwork.ETHEREUM, _ => Balances(BlockchainNetwork.ETHEREUM, "0"));

        await RunAsync();

        Assert.Equal((BlockchainNetwork.ETHEREUM, true, TimeSpan.Zero), _reports[0]);
        Assert.Equal((BlockchainNetwork.TRON, true), (_reports[1].Network, _reports[1].Succeeded));
        Assert.Equal(2, _reports.Count);
    }

    [Fact]
    public async Task A_Service_That_Never_Opens_Raises_Todays_Alarm_After_Ten_Minutes()
    {
        Serve(BlockchainNetwork.TRON, _ => Refused());
        Serve(BlockchainNetwork.ETHEREUM, _ => Balances(BlockchainNetwork.ETHEREUM, "0"));

        var outcome = await RunAsync();

        var failed = Assert.Single(_reports, r => !r.Succeeded);
        Assert.Equal(BlockchainNetwork.TRON, failed.Network);
        // Ten minutes, then the chunk's own two retries 30 s apart.
        Assert.Equal(TimeSpan.FromMinutes(11), failed.After);
        Assert.Single(_reports, r => r is { Network: BlockchainNetwork.ETHEREUM, Succeeded: true });
        Assert.Equal(0, outcome.MismatchCount);
    }

    [Fact]
    public async Task What_The_Round_Finds_After_Waiting_Is_Recorded_Once()
    {
        Serve(BlockchainNetwork.TRON, after => after < TimeSpan.FromMinutes(2) ? Refused() : Balances(BlockchainNetwork.TRON, "5000000"));

        var outcome = await RunAsync();

        Assert.Equal(1, outcome.MismatchCount);
        Assert.Equal(1, await _db.Set<AuditLog>().CountAsync());
        _runs.Verify(r => r.ReportMismatches(BlockchainNetwork.TRON, ReconciliationScope.HotWallet, 1), Times.Once);
        _outbox.Verify(
            o => o.PublishAsync(It.IsAny<ReconciliationMismatchAdminAlertEvent>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Nothing_Is_Reported_While_The_Round_Waits_Or_When_It_Is_Cancelled()
    {
        // The last stored result (T226) stays published until there is a new one.
        using var stop = new CancellationTokenSource();
        Serve(BlockchainNetwork.TRON, after =>
        {
            if (after >= TimeSpan.FromMinutes(5)) stop.Cancel();
            return Refused();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sut().RunAsync(stop.Token));

        Assert.Empty(_reports);
        _runs.Verify(
            r => r.ReportMismatches(It.IsAny<BlockchainNetwork>(), It.IsAny<ReconciliationScope>(), It.IsAny<int>()),
            Times.Never);
    }

    // ─── an open service's error is not held back ───────────────────────

    [Theory]
    [InlineData(BlockchainNetwork.TRON, nameof(SnapshotFailed))]
    [InlineData(BlockchainNetwork.TRON, nameof(ServerError))]
    [InlineData(BlockchainNetwork.TRON, nameof(BadRequest))]
    [InlineData(BlockchainNetwork.TRON, nameof(TimedOut))]
    [InlineData(BlockchainNetwork.TRON, nameof(CutShort))]
    [InlineData(BlockchainNetwork.ETHEREUM, nameof(StaleBlock))]
    [InlineData(BlockchainNetwork.ETHEREUM, nameof(SnapshotFailed))]
    public async Task An_Open_Services_Error_Is_Reported_As_Before(BlockchainNetwork network, string answer)
    {
        var service = Serve(network, _ => Answer(answer));

        await RunAsync();

        var report = Assert.Single(_reports);
        Assert.Equal((network, false), (report.Network, report.Succeeded));
        Assert.Equal(3, service.Calls);
        Assert.Equal(TimeSpan.FromMinutes(1), report.After);
    }

    [Fact]
    public async Task A_Service_That_Opens_And_Then_Fails_Is_Not_Waited_For_Again()
    {
        Serve(
            BlockchainNetwork.TRON, after => after < TimeSpan.FromMinutes(2) ? Refused() : SnapshotFailed());

        await RunAsync();

        var report = Assert.Single(_reports);
        Assert.False(report.Succeeded);
        // Two minutes closed, then the chunk's two retries 30 s apart.
        Assert.Equal(TimeSpan.FromMinutes(3), report.After);
    }

    /// <summary>
    /// 05 §3.3 — only the round's first request may find the service "not open yet".
    /// One that goes away after it has answered is an error: waiting would start the
    /// round over and read every address again.
    /// </summary>
    [Fact]
    public async Task A_Service_That_Goes_Away_In_The_Middle_Of_A_Round_Is_Not_Waited_For()
    {
        // Ten deposits fill the first request, the wallet makes the second.
        await SeedDepositsAsync(BlockchainNetworkPolicy.For(BlockchainNetwork.TRON).BalanceSnapshotChunkSize!.Value);
        ScriptedConnection service = null!;
        service = Serve(
            BlockchainNetwork.TRON, _ => service.Calls == 1 ? Balances(BlockchainNetwork.TRON, "0") : Refused());

        await RunAsync();

        var report = Assert.Single(_reports);
        Assert.Equal((BlockchainNetwork.TRON, false), (report.Network, report.Succeeded));
        Assert.Equal(4, service.Calls); // the first request, then the second with its two retries 30 s apart
        Assert.Equal(TimeSpan.FromMinutes(1), report.After);
    }

    private async Task SeedDepositsAsync(int count)
    {
        // Only the addresses matter here, not the transactions they belong to.
        await _db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
        for (var i = 0; i < count; i++)
        {
            _db.Add(new PaymentAddress
            {
                Id = Guid.NewGuid(),
                TransactionId = Guid.NewGuid(),
                Network = BlockchainNetwork.TRON,
                Address = $"TXdepositFakeFakeFakeFakeFakeFa{i:000}",
                HdWalletIndex = i,
                ExpectedAmount = 10m,
                ExpectedToken = StablecoinType.USDT,
                MonitoringStatus = MonitoringStatus.ACTIVE,
            });
        }
        await _db.SaveChangesAsync();
    }

    [Fact]
    public void The_Production_Policy_Is_The_Documented_One()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), ReconciliationReadinessPolicy.Production.MaxWait);
        Assert.Equal(TimeSpan.FromSeconds(15), ReconciliationReadinessPolicy.Production.Interval);
    }

    // ─── helpers ────────────────────────────────────────────────────────

    private ReconciliationService Sut() => new(
        _db, _services, Mock.Of<INotificationRealtimePublisher>(), _wallets, _runs.Object, _outbox.Object,
        StablecoinContractRegistry.FromOptions(new StablecoinContractOptions(), new StablecoinContractOptions()),
        _clock, NullLogger<ReconciliationService>.Instance,
        ReconciliationChunkRetryPolicy.Production, ReconciliationReadinessPolicy.Production);

    private Task<ReconciliationOutcome> RunAsync() => Sut().RunAsync(CancellationToken.None);

    private ScriptedConnection Serve(BlockchainNetwork network, Func<TimeSpan, HttpResponseMessage> answer)
    {
        var connection = new ScriptedConnection(() => answer(_clock.GetUtcNow() - _start));
        var http = new HttpClient(connection) { BaseAddress = new Uri("http://service.test/") };
        _services.With(network, sidecar: new HttpBlockchainSidecarClient(
            network, http, http, new BlockchainSidecarOptions(), NullLogger<HttpBlockchainSidecarClient>.Instance));
        return connection;
    }

    private static HttpResponseMessage Answer(string name) => name switch
    {
        nameof(Refused) => Refused(),
        nameof(NoSuchHost) => NoSuchHost(),
        nameof(FirstBlockNotRead) => FirstBlockNotRead(),
        nameof(StaleBlock) => StaleBlock(),
        nameof(SnapshotFailed) => SnapshotFailed(),
        nameof(ServerError) => ServerError(),
        nameof(BadRequest) => BadRequest(),
        nameof(TimedOut) => TimedOut(),
        nameof(CutShort) => CutShort(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    private static HttpResponseMessage Refused() =>
        throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused");

    private static HttpResponseMessage NoSuchHost() =>
        throw new HttpRequestException(HttpRequestError.NameResolutionError, "Name or service not known");

    private static HttpResponseMessage CutShort() =>
        throw new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely");

    private static HttpResponseMessage TimedOut() => throw new TaskCanceledException("HttpClient.Timeout");

    // sidecar-ethereum/src/api/balancesHandler.ts
    private static HttpResponseMessage FirstBlockNotRead() => Error(HttpStatusCode.BadGateway, "FINALIZED_UNKNOWN");

    private static HttpResponseMessage StaleBlock() => Error(HttpStatusCode.BadGateway, "FINALIZED_STALE");

    private static HttpResponseMessage SnapshotFailed() => Error(HttpStatusCode.BadGateway, "BALANCE_SNAPSHOT_FAILED");

    private static HttpResponseMessage BadRequest() => Error(HttpStatusCode.BadRequest, "INVALID_BALANCES_REQUEST");

    private static HttpResponseMessage ServerError() =>
        new(HttpStatusCode.InternalServerError) { Content = new StringContent("<html>", Encoding.UTF8, "text/html") };

    private static HttpResponseMessage Error(HttpStatusCode status, string code) =>
        new(status) { Content = new StringContent($$"""{"error":"{{code}}","message":"m"}""", Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Balances(BlockchainNetwork network, string usdt)
    {
        var wallet = network == BlockchainNetwork.TRON ? TronWallet : EthereumWallet;
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                $$$"""{"blockNumber":1000,"balances":[{"address":"{{{wallet}}}","tokens":{"USDT":"{{{usdt}}}","USDC":"0"}}]}""",
                Encoding.UTF8, "application/json"),
        };
    }

    /// <summary>A wait takes no real time: the clock stands at its end at once.</summary>
    private sealed class PassingClock : TimeProvider
    {
        private DateTimeOffset _now = new(2027, 1, 1, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _now += dueTime;
            return System.CreateTimer(callback, state, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    private sealed class ScriptedConnection(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            try
            {
                return Task.FromResult(answer());
            }
            catch (Exception ex)
            {
                return Task.FromException<HttpResponseMessage>(ex);
            }
        }
    }
}
