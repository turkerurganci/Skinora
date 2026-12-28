using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.PaymentMonitoring;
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

    // ─── Helpers ────────────────────────────────────────────────────────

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

        public void Restart()
        {
            Active.Clear();
            PostCancel.Clear();
        }

        public Task<BlockchainSidecarStatus> StartMonitoringAsync(
            PaymentMonitorStartRequest request, CancellationToken cancellationToken)
        {
            Active.TryAdd(request.Address, request);
            return Task.FromResult(BlockchainSidecarStatus.Success);
        }

        public Task<BlockchainSidecarStatus> StopMonitoringAsync(string address, CancellationToken cancellationToken)
        {
            Active.Remove(address);
            return Task.FromResult(BlockchainSidecarStatus.Success);
        }

        public Task<BlockchainSidecarStatus> StartPostCancelMonitoringAsync(
            PostCancelMonitorStartRequest request, CancellationToken cancellationToken)
        {
            PostCancel.TryAdd(request.Address, request);
            return Task.FromResult(BlockchainSidecarStatus.Success);
        }

        public Task<BlockchainSidecarStatus> StopPostCancelMonitoringAsync(
            string address, CancellationToken cancellationToken)
        {
            PostCancel.Remove(address);
            return Task.FromResult(BlockchainSidecarStatus.Success);
        }

        public Task<BlockchainSidecarDeriveResult> DeriveAddressAsync(
            int index, Guid transactionId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BlockchainSidecarBalancesResult> GetWalletBalancesAsync(
            IReadOnlyList<string> addresses, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<BlockchainSidecarTransferResult> SendHotToColdTransferAsync(
            HotToColdTransferRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
