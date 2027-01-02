using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.PaymentMonitoring;
using Skinora.Transactions.Application.PostCancel;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Transactions.Tests.Helpers;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.PostCancel;

/// <summary>
/// T178 — backlog <c>PostCancelRearmOnlyOnBackendStart</c>: ağ servisi tek başına
/// yeniden başlarsa (belleği boşalır) iptal sonrası adresler, backend yeniden
/// başlatılmadan bir dakikalık iş turunda yeniden izlenir.
/// </summary>
public class PostCancelRearmTests : IntegrationTestBase
{
    static PostCancelRearmTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        Skinora.Platform.Infrastructure.Persistence.PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(Now));
    private readonly FakeMonitorService _tron = new();
    private readonly FakeMonitorService _ethereum = new();
    private User _seller = null!;
    private int _seq = 7000;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User { Id = Guid.NewGuid(), SteamId = "76561198000001781", SteamDisplayName = "T178 Seller" };
        context.Set<User>().Add(_seller);
        await context.SaveChangesAsync();
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Service_That_Restarted_Alone_Watches_The_Cancelled_Deposit_Again_Within_A_Minute(
        BlockchainNetwork network)
    {
        var deposit = await SeedCancelledAsync(network, cancelledAgo: TimeSpan.FromDays(3));
        var service = Service(network);
        await RunMinuteAsync();
        service.Restart();
        Assert.Empty(service.PostCancel);

        await RunMinuteAsync();

        Assert.Contains(deposit.Address, service.PostCancel.Keys);
    }

    [Fact]
    public async Task An_Address_Is_Registered_With_Its_Original_Cancel_Moment_And_Start_Block()
    {
        var deposit = await SeedCancelledAsync(BlockchainNetwork.ETHEREUM, cancelledAgo: TimeSpan.FromDays(3));

        await RunMinuteAsync();

        var request = Assert.Single(_ethereum.PostCancel).Value;
        Assert.Equal(Now.AddDays(-3), request.CancelledAt);
        Assert.Equal("POST_CANCEL_7D", request.InitialState);
        Assert.Equal(Now.AddDays(4), request.InitialStateExpiresAt);
        Assert.Equal(deposit.MonitorFromBlock, request.WatchFromBlock);
        Assert.Equal(deposit.Id, request.PaymentAddressId);
        Assert.Equal(deposit.TransactionId, request.TransactionId);
        Assert.Equal(
            Contracts().ResolveContractAddress(BlockchainNetwork.ETHEREUM, StablecoinType.USDT),
            request.ExpectedContract);
        Assert.Empty(_tron.PostCancel);
    }

    [Fact]
    public async Task An_Address_That_Is_Still_Watched_Costs_Two_Local_Calls_And_Changes_Nothing()
    {
        var deposit = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromHours(2));
        await RunMinuteAsync();
        var registered = _tron.PostCancel[deposit.Address];
        _tron.Calls.Clear();

        await RunMinuteAsync();

        Assert.Equal(["stop", "post-cancel-start"], _tron.Calls);
        Assert.Same(registered, _tron.PostCancel[deposit.Address]);
        var row = await ReloadAsync(deposit);
        Assert.Equal(MonitoringStatus.POST_CANCEL_24H, row.MonitoringStatus);
        Assert.Equal(deposit.MonitoringExpiresAt, row.MonitoringExpiresAt);
    }

    [Fact]
    public async Task An_Address_Whose_Active_Monitor_Is_Still_Running_Leaves_That_Registry()
    {
        var deposit = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromMinutes(1));
        _tron.Active[deposit.Address] = null!;

        await RunMinuteAsync();

        Assert.Empty(_tron.Active);
        Assert.Contains(deposit.Address, _tron.PostCancel.Keys);
    }

    [Fact]
    public async Task A_Service_Down_Past_The_End_Of_A_State_Gets_The_Address_Back()
    {
        // Servis 24. saatte kapalıydı ve geçişi bildirmedi: satır üçüncü günde
        // hâlâ 24 saatlik hâlin (geçmiş) bitişini taşıyor.
        var deposit = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromHours(2));
        _clock.Advance(TimeSpan.FromDays(2));

        await RunMinuteAsync();

        var request = _tron.PostCancel[deposit.Address];
        Assert.Equal(Now.AddHours(-2), request.CancelledAt);
        Assert.Equal("POST_CANCEL_24H", request.InitialState);
    }

    /// <summary>
    /// T229 — DEPLOY_RUNBOOK §V.2: the SQL file the owner runs for an address that
    /// was closed while money was on it. Run as it is, on the migrated schema; the
    /// minute job then watches the address again.
    /// </summary>
    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task The_Runbook_Script_Puts_A_Closed_Address_Back_Under_Watch(BlockchainNetwork network)
    {
        _clock.SetUtcNow(DateTimeOffset.UtcNow); // the script reads the server clock
        var deposit = await SeedCancelledAsync(network, cancelledAgo: TimeSpan.FromDays(31));
        await RunMinuteAsync();
        Assert.Equal(MonitoringStatus.STOPPED, (await ReloadAsync(deposit)).MonitoringStatus);

        Assert.Equal("PREVIEW ONLY - nothing was written", await ReopenAsync(deposit.Id, deposit.Address, apply: false));
        Assert.Equal(MonitoringStatus.STOPPED, (await ReloadAsync(deposit)).MonitoringStatus);
        Assert.Equal("WRITTEN", await ReopenAsync(deposit.Id, deposit.Address, apply: true));
        await RunMinuteAsync();

        var request = Service(network).PostCancel[deposit.Address];
        Assert.Equal("POST_CANCEL_30D", request.InitialState);
        Assert.Equal(deposit.MonitorFromBlock, request.WatchFromBlock);
        Assert.InRange(
            request.InitialStateExpiresAt!.Value - _clock.GetUtcNow().UtcDateTime,
            TimeSpan.FromDays(2.9), TimeSpan.FromDays(3.1));

        // Three days later the ordinary rule closes it again.
        _clock.Advance(TimeSpan.FromDays(3.2));
        await RunMinuteAsync();
        Assert.Equal(MonitoringStatus.STOPPED, (await ReloadAsync(deposit)).MonitoringStatus);
    }

    [Fact]
    public async Task The_Runbook_Script_Refuses_Every_Address_It_Was_Not_Written_For()
    {
        _clock.SetUtcNow(DateTimeOffset.UtcNow);
        var open = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromDays(3));
        var closed = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromDays(31));
        await RunMinuteAsync();

        await ReopenRefusedAsync(open.Id, open.Address);      // still watched
        await ReopenRefusedAsync(closed.Id, open.Address);    // another address
        await ReopenRefusedAsync(closed.Id, null);

        // T231 — closed, but its 30 days are not over: not the case the script is for.
        var early = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromDays(29));
        await using (var ctx = CreateContext())
        {
            await ctx.Set<PaymentAddress>().Where(p => p.Id == early.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.MonitoringStatus, MonitoringStatus.STOPPED));
        }
        await ReopenRefusedAsync(early.Id, early.Address);
        Assert.Equal(MonitoringStatus.STOPPED, (await ReloadAsync(early)).MonitoringStatus);

        // A sale that went through is closed for good; its deposit was swept.
        await using (var ctx = CreateContext())
        {
            await ctx.Set<Transaction>().Where(t => t.Id == closed.TransactionId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, TransactionStatus.COMPLETED));
        }
        await ReopenRefusedAsync(closed.Id, closed.Address);
        Assert.Equal(MonitoringStatus.STOPPED, (await ReloadAsync(closed)).MonitoringStatus);
    }

    private async Task ReopenRefusedAsync(Guid id, string? address)
    {
        var refused = await Assert.ThrowsAsync<SqlException>(() => ReopenAsync(id, address, apply: true));
        Assert.Equal(51070, refused.Number);
    }

    /// <summary>Fills in the block as the runbook says and returns the script's last line.</summary>
    private async Task<string> ReopenAsync(Guid id, string? address, bool apply)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "scripts", "db"))) dir = dir.Parent;
        var sql = await File.ReadAllTextAsync(Path.Combine(dir!.FullName, "scripts", "db", "reopen-post-cancel-watch.sql"));
        foreach (var (name, value) in new[]
                 {
                     ("apply", apply ? "1" : "0"),
                     ("paymentAddressId", $"'{id}'"),
                     ("address", address is null ? "NULL" : $"'{address}'"),
                 })
        {
            var line = new Regex($@"^(DECLARE @{name} [^=\r\n]+= )[^;\r\n]+;", RegexOptions.Multiline);
            Assert.Single(line.Matches(sql));
            sql = line.Replace(sql, m => m.Groups[1].Value + value + ";");
        }

        await using var ctx = CreateContext();
        await ctx.Database.OpenConnectionAsync();
        await using var command = new SqlCommand(sql, (SqlConnection)ctx.Database.GetDbConnection());
        await using var reader = await command.ExecuteReaderAsync();
        var last = string.Empty;
        do
        {
            while (await reader.ReadAsync()) last = reader.GetString(0);
        } while (await reader.NextResultAsync());
        return last;
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task An_Address_Whose_Thirty_Days_Are_Over_Is_Not_Registered_Again_And_Is_Closed(
        BlockchainNetwork network)
    {
        var deposit = await SeedCancelledAsync(network, cancelledAgo: TimeSpan.FromDays(30));
        var service = Service(network);

        await RunMinuteAsync();
        // Servisin kendi STOPPED bildirimi önce beklenir.
        Assert.Empty(service.Calls);
        Assert.Equal(MonitoringStatus.POST_CANCEL_30D, (await ReloadAsync(deposit)).MonitoringStatus);

        _clock.Advance(EnsurePostCancelMonitorJob.CloseGrace);
        await RunMinuteAsync();

        Assert.Empty(service.PostCancel);
        Assert.Equal(["post-cancel-stop"], service.Calls);
        var row = await ReloadAsync(deposit);
        Assert.Equal(MonitoringStatus.STOPPED, row.MonitoringStatus);
        Assert.Null(row.MonitoringExpiresAt);

        service.Calls.Clear();
        await RunMinuteAsync();
        Assert.Empty(service.Calls);
    }

    [Fact]
    public async Task A_Close_The_Service_Did_Not_Acknowledge_Is_Not_Stamped()
    {
        var deposit = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromDays(31));
        _tron.Answer = BlockchainSidecarStatus.Unavailable;

        await RunMinuteAsync();
        Assert.Equal(MonitoringStatus.POST_CANCEL_30D, (await ReloadAsync(deposit)).MonitoringStatus);

        _tron.Answer = BlockchainSidecarStatus.Success;
        await RunMinuteAsync();
        Assert.Equal(MonitoringStatus.STOPPED, (await ReloadAsync(deposit)).MonitoringStatus);
    }

    [Fact]
    public async Task A_Network_That_Does_Not_Answer_Costs_One_Call_And_Does_Not_Hold_Back_The_Other()
    {
        for (var i = 0; i < 3; i++)
        {
            await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromHours(3));
        }
        var ethereum = await SeedCancelledAsync(BlockchainNetwork.ETHEREUM, cancelledAgo: TimeSpan.FromDays(8));
        _tron.Answer = BlockchainSidecarStatus.Unavailable;

        await RunMinuteAsync();

        Assert.Equal(["stop"], _tron.Calls);
        Assert.Contains(ethereum.Address, _ethereum.PostCancel.Keys);
    }

    [Fact]
    public async Task An_Address_The_Service_Refuses_Does_Not_Hold_Back_The_Others()
    {
        var older = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromDays(3));
        var refused = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromHours(3));
        _tron.Refused = refused.Address;

        await RunMinuteAsync();

        Assert.Equal([older.Address], _tron.PostCancel.Keys);
    }

    [Fact]
    public async Task Addresses_That_Are_Not_In_A_Post_Cancel_State_Are_Not_Touched()
    {
        var stopped = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromDays(3));
        var deleted = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromDays(3));
        await using (var ctx = CreateContext())
        {
            await ctx.Set<PaymentAddress>().Where(p => p.Id == stopped.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.MonitoringStatus, MonitoringStatus.STOPPED));
            await ctx.Set<PaymentAddress>().Where(p => p.Id == deleted.Id)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(p => p.IsDeleted, true)
                    .SetProperty(p => p.DeletedAt, Now));
        }

        await RunMinuteAsync();

        Assert.Empty(_tron.Calls);
    }

    [Fact]
    public async Task The_Startup_Replay_Skips_A_Window_That_Is_Over()
    {
        await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromDays(31));
        var open = await SeedCancelledAsync(BlockchainNetwork.TRON, cancelledAgo: TimeSpan.FromDays(29));
        await using var ctx = CreateContext();
        await using var provider = new ServiceCollection()
            .AddSingleton(ctx)
            .AddSingleton<IBlockchainServiceRegistry>(Registry())
            .AddSingleton<IStablecoinContractRegistry>(Contracts())
            .BuildServiceProvider();

        await new PostCancelMonitorRecoveryHook(
                provider.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<PostCancelMonitorRecoveryHook>.Instance, _clock)
            .StartAsync(CancellationToken.None);

        Assert.Equal([open.Address], _tron.PostCancel.Keys);
    }

    // ─── Helpers ────────────────────────────────────────────────────────

    private async Task<PaymentAddress> ReloadAsync(PaymentAddress address)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<PaymentAddress>().AsNoTracking().SingleAsync(p => p.Id == address.Id);
    }

    private FakeMonitorService Service(BlockchainNetwork network) =>
        network == BlockchainNetwork.TRON ? _tron : _ethereum;

    private FakeBlockchainServiceRegistry Registry() =>
        new FakeBlockchainServiceRegistry()
            .With(BlockchainNetwork.TRON, sidecar: _tron)
            .With(BlockchainNetwork.ETHEREUM, sidecar: _ethereum);

    private static StablecoinContractRegistry Contracts() =>
        StablecoinContractRegistry.FromOptions(new StablecoinContractOptions());

    /// <summary>Dakikada bir koşan izleme işleri.</summary>
    private async Task RunMinuteAsync()
    {
        await using var ctx = CreateContext();
        await new EnsurePaymentMonitorJob(ctx, Registry(), Contracts(), NullLogger<EnsurePaymentMonitorJob>.Instance)
            .ExecuteAsync();
        await new EnsurePostCancelMonitorJob(
                ctx, Registry(), Contracts(), _clock, NullLogger<EnsurePostCancelMonitorJob>.Instance)
            .ExecuteAsync();
    }

    private async Task<PaymentAddress> SeedCancelledAsync(BlockchainNetwork network, TimeSpan cancelledAgo)
    {
        var cancelledAt = _clock.GetUtcNow().UtcDateTime - cancelledAgo;
        var (state, window) = cancelledAgo < TimeSpan.FromHours(24)
            ? (MonitoringStatus.POST_CANCEL_24H, TimeSpan.FromHours(24))
            : cancelledAgo < TimeSpan.FromDays(7)
                ? (MonitoringStatus.POST_CANCEL_7D, TimeSpan.FromDays(7))
                : (MonitoringStatus.POST_CANCEL_30D, TimeSpan.FromDays(30));
        var seq = ++_seq;
        await using var ctx = CreateContext();
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            CreatedAt = cancelledAt.AddHours(-1),
            SellerId = _seller.Id,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = "76561198000001782",
            Status = TransactionStatus.CANCELLED_TIMEOUT,
            CancelledBy = CancelledByType.TIMEOUT,
            CancelReason = "T178 test",
            CancelledAt = cancelledAt,
            ItemAssetId = $"asset-{seq}",
            ItemClassId = "cls",
            ItemName = "AK-47 | Redline",
            StablecoinType = StablecoinType.USDT,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            SellerPayoutAddress = "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567",
            PaymentTimeoutMinutes = 1440,
            Network = network,
        };
        ctx.Set<Transaction>().Add(transaction);
        var address = new PaymentAddress
        {
            Id = Guid.NewGuid(),
            TransactionId = transaction.Id,
            Network = network,
            Address = network == BlockchainNetwork.TRON
                ? $"TDepositT178{seq:D22}"
                : "0x" + seq.ToString("x", CultureInfo.InvariantCulture).PadLeft(40, 'a'),
            HdWalletIndex = seq,
            ExpectedAmount = transaction.TotalAmount,
            ExpectedToken = StablecoinType.USDT,
            MonitoringStatus = state,
            MonitoringExpiresAt = cancelledAt + window,
            MonitorFromBlock = network == BlockchainNetwork.ETHEREUM ? 26_214_908L : null,
            CreatedAt = cancelledAt.AddHours(-1),
        };
        ctx.Set<PaymentAddress>().Add(address);
        await ctx.SaveChangesAsync();
        return address;
    }

    /// <summary>Kayıtlarını yalnız bellekte tutan ağ servisi (iki gerçek servis de böyledir).</summary>
    private sealed class FakeMonitorService : IBlockchainSidecarClient
    {
        public Dictionary<string, PaymentMonitorStartRequest> Active { get; } = [];
        public Dictionary<string, PostCancelMonitorStartRequest> PostCancel { get; } = [];

        /// <summary>Gelen çağrılar, sırayla.</summary>
        public List<string> Calls { get; } = [];

        public BlockchainSidecarStatus Answer { get; set; } = BlockchainSidecarStatus.Success;

        /// <summary>Kaydı <c>InvalidRequest</c> ile reddedilen adres.</summary>
        public string? Refused { get; set; }

        private Task<BlockchainSidecarStatus> Reply(string call, string address, Action apply)
        {
            Calls.Add(call);
            if (Answer != BlockchainSidecarStatus.Success) return Task.FromResult(Answer);
            if (call == "post-cancel-start" && address == Refused)
            {
                return Task.FromResult(BlockchainSidecarStatus.InvalidRequest);
            }
            apply();
            return Task.FromResult(BlockchainSidecarStatus.Success);
        }

        public void Restart()
        {
            Active.Clear();
            PostCancel.Clear();
        }

        public Task<BlockchainSidecarStatus> StartMonitoringAsync(
            PaymentMonitorStartRequest request, CancellationToken cancellationToken) =>
            Reply("start", request.Address, () => Active.TryAdd(request.Address, request));

        public Task<BlockchainSidecarStatus> StopMonitoringAsync(string address, CancellationToken cancellationToken) =>
            Reply("stop", address, () => Active.Remove(address));

        public Task<BlockchainSidecarStatus> StartPostCancelMonitoringAsync(
            PostCancelMonitorStartRequest request, CancellationToken cancellationToken) =>
            Reply("post-cancel-start", request.Address, () => PostCancel.TryAdd(request.Address, request));

        public Task<BlockchainSidecarStatus> StopPostCancelMonitoringAsync(
            string address, CancellationToken cancellationToken) =>
            Reply("post-cancel-stop", address, () => PostCancel.Remove(address));

        public Task<BlockchainSidecarDeriveResult> DeriveAddressAsync(
            int index, Guid transactionId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BlockchainSidecarBalancesResult> GetWalletBalancesAsync(
            IReadOnlyList<string> addresses, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BlockchainSidecarTransferResult> SendHotToColdTransferAsync(
            HotToColdTransferRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
