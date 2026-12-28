using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Skinora.API.Outbox;
using Skinora.API.Services.AdminSanctions;
using Skinora.Fraud.Application.Flags;
using Skinora.Fraud.Application.Sanctions;
using Skinora.Fraud.Domain.Entities;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Sanctions;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T177 — yaptırım listesi sahnesi: <see cref="PayoutRefundScenario"/> ile aynı
/// işlem ve gönderim servisleri, artı gerçek AD23/AD24 servisi ve gerçek
/// ihlal işleyicisi (hesap işareti + dondurma).
/// </summary>
public abstract class SanctionedDestinationScenario : PayoutRefundScenario
{
    /// <summary>The address the row of <paramref name="type"/> pays, valid for AD23 on its network.</summary>
    protected static string Destination(BlockchainNetwork network, BlockchainTransactionType type) =>
        (network, type == BlockchainTransactionType.SELLER_PAYOUT) switch
        {
            (BlockchainNetwork.TRON, true) => TronAddress,
            (BlockchainNetwork.TRON, false) => TronBuyer,
            (_, true) => EvmLower2,
            (_, false) => EvmBuyer,
        };

    /// <summary>A delivered (or cancelled) transaction whose pinned addresses AD23 accepts.</summary>
    protected async Task<Transaction> SeedPinnedAsync(
        BlockchainNetwork network, TransactionStatus status = TransactionStatus.ITEM_DELIVERED)
    {
        var tx = await SeedDeliveredAsync(network, status);
        tx.SellerPayoutAddress = Destination(network, BlockchainTransactionType.SELLER_PAYOUT);
        await using var ctx = CreateContext();
        await ctx.Set<Transaction>().Where(t => t.Id == tx.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.SellerPayoutAddress, tx.SellerPayoutAddress));
        return tx;
    }

    /// <summary>A queued row of any outbound type that pays its party's pinned address.</summary>
    protected Task<BlockchainTransaction> SeedRowAsync(
        Transaction tx, BlockchainTransactionType type, Action<BlockchainTransaction>? customise = null) =>
        type == BlockchainTransactionType.SELLER_PAYOUT
            ? SeedPayoutAsync(tx, customise)
            : SeedRefundAsync(tx, r =>
            {
                r.Type = type;
                r.Amount = 10m;
                if (type == BlockchainTransactionType.WRONG_TOKEN_REFUND)
                    r.ActualTokenAddress = Contracts.ResolveContractAddress(tx.Network!.Value, StablecoinType.USDC);
                customise?.Invoke(r);
            });

    protected FraudFlagService Flags(AppDbContext ctx)
    {
        var scheduling = Mock.Of<ITimeoutSchedulingService>();
        return new FraudFlagService(
            ctx, new AuditLogger(ctx, Clock), new OutboxService(ctx), new TransactionLimitsProvider(ctx),
            new TimeoutFreezeService(ctx, Mock.Of<IBackgroundJobScheduler>(), scheduling, Clock),
            Clock, NullLogger<FraudFlagService>.Instance);
    }

    protected SanctionsViolationHandler Violations(AppDbContext ctx) => new(Flags(ctx), ctx);

    protected AdminSanctionsService Sanctions(
        AppDbContext ctx, ISanctionsViolationHandler? violations = null,
        ILogger<AdminSanctionsService>? logger = null) =>
        new(ctx, new AuditLogger(ctx, Clock), new WalletAddressValidator(), violations ?? Violations(ctx), Clock,
            logger ?? NullLogger<AdminSanctionsService>.Instance);

    /// <summary>AD23.</summary>
    protected async Task<Guid> ListAddressAsync(BlockchainNetwork network, string address)
    {
        await using var ctx = CreateContext();
        var outcome = await Sanctions(ctx).AddAsync(
            Admin.Id, new AddSanctionedAddressRequest(address, network.ToString(), "MANUAL", "T177 test"),
            "10.0.0.7", CancellationToken.None);
        Assert.Equal(AddSanctionedAddressStatus.Added, outcome.Status);
        return outcome.Body!.Id;
    }

    /// <summary>AD24.</summary>
    protected async Task UnlistAddressAsync(Guid id)
    {
        await using var ctx = CreateContext();
        var outcome = await Sanctions(ctx).DeactivateAsync(Admin.Id, id, "10.0.0.7", CancellationToken.None);
        Assert.Equal(DeactivateSanctionedAddressStatus.Deactivated, outcome.Status);
    }

    /// <summary>Only the list row, as if it was written the moment before the scan started.</summary>
    protected async Task InsertListingAsync(BlockchainNetwork network, string address)
    {
        await using var ctx = CreateContext();
        ctx.Set<SanctionedAddress>().Add(NewListing(network, address));
        await ctx.SaveChangesAsync();
    }

    protected SanctionedAddress NewListing(BlockchainNetwork network, string address) => new()
    {
        Id = Guid.NewGuid(),
        Address = address,
        Network = network,
        Source = SanctionedAddressSources.Manual,
        ListedAt = Start.UtcDateTime,
        AddedByAdminId = Admin.Id,
        IsActive = true,
        CreatedAt = Start.UtcDateTime,
        UpdatedAt = Start.UtcDateTime,
    };

    protected async Task SetProfileAddressAsync(
        User user, WalletAddressType type, BlockchainNetwork network, string address)
    {
        await using var ctx = CreateContext();
        var row = UserWalletAddress.For(network, type, address);
        row.UserId = user.Id;
        ctx.Set<UserWalletAddress>().Add(row);
        await ctx.SaveChangesAsync();
    }

    /// <summary>PENDING, no retry spent, no hash, never handed to the signer, due at once.</summary>
    protected async Task AssertUntouchedAsync(BlockchainTransaction row)
    {
        var now = await ReloadRowAsync(row.Id);
        Assert.Equal(BlockchainTransactionStatus.PENDING, now.Status);
        Assert.Equal(0, now.RetryCount);
        Assert.Null(now.TxHash);
        Assert.Null(now.NextAttemptAt);
        Assert.Null(now.ErrorMessage);
        Assert.Null(now.DispatchStartedAt);
    }

    protected async Task<List<FraudFlag>> SanctionsFlagsAsync(User user)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<FraudFlag>().AsNoTracking()
            .Where(f => f.UserId == user.Id && f.Type == FraudFlagType.SANCTIONS_MATCH)
            .ToListAsync();
    }
}
