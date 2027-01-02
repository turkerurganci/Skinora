using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T180 (⚠ PARA) — the paged address reading on the migrated SQL Server schema.
/// SQL Server orders a <c>uniqueidentifier</c> by its last bytes first, unlike
/// both .NET and SQLite (the unit tests): the cursor must be compared by the
/// same rule that sorts the page, or addresses would be skipped or read twice.
/// Hence random Ids and an exact comparison of the whole set.
/// </summary>
public class ReconciliationAllAddressesTests : IntegrationTestBase
{
    protected override bool UseMigrations => true;

    static ReconciliationAllAddressesTests() => RegisterAllModules();

    private static readonly DateTimeOffset Start = new(2026, 12, 28, 3, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Start);
    private User _seller = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User { Id = Guid.NewGuid(), SteamId = "76561198000001800", SteamDisplayName = "T180 Seller" };
        context.Set<User>().Add(_seller);
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Every_One_Of_250_Random_Ids_Is_Read_Once_And_A_Deviation_On_The_Last_Page_Is_Found()
    {
        var addresses = await SeedAsync(250);
        string onLastPage;
        await using (var ctx = CreateContext())
        {
            // The page order is the database's own.
            onLastPage = await ctx.Set<PaymentAddress>().AsNoTracking()
                .OrderBy(pa => pa.Id).Select(pa => pa.Address).Skip(240).FirstAsync();
        }
        var chain = new CountingSidecar { Deviating = onLastPage };

        var outcome = await RunAsync(chain);

        Assert.Equal(250, outcome.DepositAddressesChecked);
        Assert.Equal(addresses.OrderBy(a => a), chain.Asked.OrderBy(a => a));
        Assert.Equal(1, outcome.MismatchCount);
        await using var read = CreateContext();
        var audit = await read.Set<AuditLog>().SingleAsync(a => a.Action == AuditAction.RECONCILIATION_MISMATCH);
        Assert.Equal(onLastPage, audit.EntityId);
    }

    [Fact]
    public async Task Deposits_Created_During_The_Round_Leave_Every_Earlier_One_Read_Once_And_Raise_Nothing()
    {
        var addresses = await SeedAsync(200);
        var chain = new CountingSidecar();
        chain.OnCall = async call =>
        {
            if (call == 11) await SeedAsync(20, offset: 500); // random Ids: some behind, some ahead of the cursor
        };

        var outcome = await RunAsync(chain);

        Assert.Equal(chain.Asked.Count, chain.Asked.Distinct().Count());
        Assert.Empty(addresses.Except(chain.Asked));
        Assert.Equal(0, outcome.MismatchCount);
        await using var read = CreateContext();
        Assert.False(await read.Set<AuditLog>().AnyAsync(a => a.Action == AuditAction.RECONCILIATION_MISMATCH));
    }

    private async Task<ReconciliationOutcome> RunAsync(CountingSidecar chain)
    {
        await using var ctx = CreateContext();
        var reconciler = new ReconciliationService(
            ctx,
            new FakeBlockchainServiceRegistry().With(BlockchainNetwork.ETHEREUM, sidecar: chain),
            new AdminMaintenanceEndpointTests.CapturingRealtimePublisher(),
            new StubPlatformWalletAddressProvider(),
            NullReconciliationRunObserver.Instance,
            new OutboxService(ctx),
            StablecoinContractRegistry.FromOptions(new StablecoinContractOptions()),
            _clock,
            NullLogger<ReconciliationService>.Instance);
        return await reconciler.RunAsync(CancellationToken.None);
    }

    private async Task<List<string>> SeedAsync(int count, int offset = 0)
    {
        await using var ctx = CreateContext();
        var addresses = new List<string>(count);
        for (var i = 1; i <= count; i++)
        {
            var tx = NewTransaction(_seller.Id, network: BlockchainNetwork.ETHEREUM);
            tx.Status = TransactionStatus.CANCELLED_ADMIN;
            tx.CancelledBy = CancelledByType.ADMIN;
            tx.CancelReason = "T180";
            tx.CancelledAt = Start.UtcDateTime.AddDays(-1);
            tx.AcceptDeadline = null;
            ctx.Set<Transaction>().Add(tx);
            var address = "0xde" + (offset + i).ToString("x38");
            var deposit = NewPaymentAddress(tx.Id, BlockchainNetwork.ETHEREUM, address, 80_000 + offset + i);
            deposit.MonitoringStatus = MonitoringStatus.POST_CANCEL_24H;
            deposit.MonitoringExpiresAt = Start.UtcDateTime.AddHours(12);
            ctx.Set<PaymentAddress>().Add(deposit);
            addresses.Add(address);
        }
        await ctx.SaveChangesAsync();
        return addresses;
    }

    private sealed class CountingSidecar : IBlockchainSidecarClient
    {
        private int _calls;

        public List<string> Asked { get; } = [];

        public string? Deviating { get; init; }

        public Func<int, Task>? OnCall { get; set; }

        public async Task<BlockchainSidecarBalancesResult> GetWalletBalancesAsync(
            IReadOnlyList<string> addresses, CancellationToken cancellationToken)
        {
            if (OnCall is { } hook) await hook(++_calls);
            Asked.AddRange(addresses);
            return new BlockchainSidecarBalancesResult(
                BlockchainSidecarStatus.Success,
                1_000,
                addresses
                    .Select(a => new BlockchainSidecarAddressBalances(a, new Dictionary<string, string>
                    {
                        ["USDT"] = a == Deviating ? "5000000" : "0",
                        ["USDC"] = "0",
                    }))
                    .ToList());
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

/// <summary>
/// T180 — the real host hands the reconciliation the documented chunk retry
/// (08 §11.8). The constructor's own default is "none", so a missing
/// registration would silently drop the retry.
/// </summary>
public class ReconciliationChunkRetryCompositionTests : IClassFixture<HangfireBypassFactory>
{
    private readonly IServiceProvider _services;

    public ReconciliationChunkRetryCompositionTests(HangfireBypassFactory factory)
    {
        _services = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                var descriptor = services.SingleOrDefault(
                    d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
                if (descriptor != null) services.Remove(descriptor);
                services.AddDbContext<AppDbContext>(options => options.UseSqlite("DataSource=:memory:"));
            });
        }).Services;
    }

    [Fact]
    [Trait("Category", "Integration")]
    public void Host_Reads_A_Failed_Chunk_Again()
    {
        using var scope = _services.CreateScope();
        var service = Assert.IsType<ReconciliationService>(
            scope.ServiceProvider.GetRequiredService<IReconciliationService>());
        Assert.Equal(ReconciliationChunkRetryPolicy.Production, service.ChunkRetry);
    }

    /// <summary>T229 — likewise the wait for a service that is not open yet.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public void Host_Waits_For_A_Service_That_Is_Not_Open_Yet()
    {
        using var scope = _services.CreateScope();
        var service = Assert.IsType<ReconciliationService>(
            scope.ServiceProvider.GetRequiredService<IReconciliationService>());
        Assert.Equal(ReconciliationReadinessPolicy.Production, service.Readiness);
    }
}
