using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Skinora.Shared.Enums;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T172f (⚠ PARA) — rehearsal of the data correction
/// <c>T172f_FinalInboundConfirmed</c> on real SQL Server: rows the webhook
/// wrote before T172f and that no event would ever confirm (the late payment,
/// the wrong token) move to CONFIRMED with the CHECKs satisfied; everything
/// else — a payment recorded before the cancellation, an in-flight payment of
/// an open transaction, an in-flight refund, a row without a hash — is left as
/// it is. Mirrors the trial database: the TRON and the Ethereum late payment
/// of T172 provası (2026-12-04/05).
/// </summary>
public class FinalInboundConfirmedMigrationRehearsalTests : IntegrationTestBase
{
    private const string T172fSuffix = "_T172f_FinalInboundConfirmed";

    protected override bool UseMigrations => true;

    static FinalInboundConfirmedMigrationRehearsalTests() => RegisterAllModules();

    private static readonly DateTime CancelledAt = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);

    private string MigrationBeforeT172f()
    {
        var all = Context.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith(T172fSuffix, StringComparison.Ordinal));
        Assert.True(index > 0, "T172f migration not found in the assembly.");
        return all[index - 1];
    }

    private async Task MigrateToAsync(string? target)
    {
        await using var ctx = CreateContext();
        await ctx.GetService<IMigrator>().MigrateAsync(target);
    }

    private async Task<string> RowStateAsync(Guid id)
    {
        await using var ctx = CreateContext();
        // Only these columns: the row is also read below the level of later
        // migrations that add a column (T172t DispatchStartedAt).
        var row = await ctx.Set<BlockchainTransaction>().AsNoTracking().Where(b => b.Id == id)
            .Select(b => new { b.Status, b.ConfirmationCount, b.ConfirmedAt }).SingleAsync();
        var confirmedAt = row.ConfirmedAt is { } at ? at.ToString("O") : "-";
        return $"{row.Status}|{row.ConfirmationCount}|{confirmedAt}";
    }

    private sealed record Seeded(
        Guid TronLate, DateTime TronLateCreatedAt,
        Guid EthLate, DateTime EthLateCreatedAt,
        Guid BeforeCancel, Guid OpenTransaction, Guid WrongToken, DateTime WrongTokenCreatedAt,
        Guid InFlightRefund, Guid NoHash);

    /// <summary>
    /// Seeds through the CURRENT model, so it runs on the full schema: a later
    /// migration that adds a Transactions column (T172g) would otherwise break the
    /// insert below the T172f level. The rows then go down with the schema to just
    /// before T172f (its Down and every later Down leave these rows' data alone)
    /// and the correction runs on them on the way up.
    /// </summary>
    private async Task<Seeded> SeedBeforeT172fAsync()
    {
        var seeded = await SeedAsync();
        await MigrateToAsync(MigrationBeforeT172f());
        return seeded;
    }

    private async Task<Seeded> SeedAsync()
    {
        await using var ctx = CreateContext();
        var seller = new User { Id = Guid.NewGuid(), SteamId = "76561198000017201", SteamDisplayName = "T172f rehearsal" };
        ctx.Set<User>().Add(seller);

        Transaction Cancelled(BlockchainNetwork network)
        {
            var tx = NewTransaction(seller.Id, network: network);
            tx.Status = TransactionStatus.CANCELLED_ADMIN;
            tx.CancelledBy = CancelledByType.ADMIN;
            tx.CancelReason = "T172f rehearsal";
            tx.CancelledAt = CancelledAt;
            tx.AcceptDeadline = null;
            return tx;
        }

        var tronCancelled = Cancelled(BlockchainNetwork.TRON);
        var ethCancelled = Cancelled(BlockchainNetwork.ETHEREUM);
        var tronEarly = Cancelled(BlockchainNetwork.TRON);
        var tronOpen = NewTransaction(seller.Id, network: BlockchainNetwork.TRON);
        var tronWrong = NewTransaction(seller.Id, network: BlockchainNetwork.TRON);
        ctx.Set<Transaction>().AddRange(tronCancelled, ethCancelled, tronEarly, tronOpen, tronWrong);
        await ctx.SaveChangesAsync();

        var paTronLate = NewPaymentAddress(tronCancelled.Id, BlockchainNetwork.TRON, "TT172fLateDeposit0000000000000001", 72001);
        var paEthLate = NewPaymentAddress(ethCancelled.Id, BlockchainNetwork.ETHEREUM, "0x525b000000000000000000000000000000000001", 72002);
        var paEarly = NewPaymentAddress(tronEarly.Id, BlockchainNetwork.TRON, "TT172fEarlyDeposit000000000000001", 72003);
        var paOpen = NewPaymentAddress(tronOpen.Id, BlockchainNetwork.TRON, "TT172fOpenDeposit0000000000000001", 72004);
        var paWrong = NewPaymentAddress(tronWrong.Id, BlockchainNetwork.TRON, "TT172fWrongDeposit000000000000001", 72005);
        paTronLate.MonitoringStatus = MonitoringStatus.POST_CANCEL_24H;
        paTronLate.MonitoringExpiresAt = CancelledAt.AddDays(1);
        paEthLate.MonitoringStatus = MonitoringStatus.POST_CANCEL_24H;
        paEthLate.MonitoringExpiresAt = CancelledAt.AddDays(1);
        ctx.Set<PaymentAddress>().AddRange(paTronLate, paEthLate, paEarly, paOpen, paWrong);
        await ctx.SaveChangesAsync();

        var tronLateAt = CancelledAt.AddHours(2);
        var tronLate = NewInbound(tronCancelled.Id, paTronLate.Id, BlockchainNetwork.TRON, new string('1', 64));
        tronLate.Amount = 62.05m;
        tronLate.CreatedAt = tronLateAt;

        var ethLateAt = CancelledAt.AddHours(3);
        var ethLate = NewInbound(ethCancelled.Id, paEthLate.Id, BlockchainNetwork.ETHEREUM, "0x" + new string('2', 64));
        ethLate.Amount = 10.20m;
        ethLate.CreatedAt = ethLateAt;

        // Recorded before the cancellation: waited for a confirmation that never came.
        var beforeCancel = NewInbound(tronEarly.Id, paEarly.Id, BlockchainNetwork.TRON, new string('3', 64));
        beforeCancel.CreatedAt = CancelledAt.AddMinutes(-5);

        // An open transaction's payment between detection and its 20 blocks.
        var open = NewInbound(tronOpen.Id, paOpen.Id, BlockchainNetwork.TRON, new string('4', 64));

        var wrongAt = CancelledAt.AddHours(4);
        var wrong = NewInbound(tronWrong.Id, paWrong.Id, BlockchainNetwork.TRON, new string('5', 64));
        wrong.Type = BlockchainTransactionType.WRONG_TOKEN_INCOMING;
        wrong.ActualTokenAddress = "TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8";
        wrong.CreatedAt = wrongAt;

        // A refund on its way (broadcast, not final) — outbound, never touched.
        var refund = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = tronCancelled.Id,
            Network = BlockchainNetwork.TRON,
            Type = BlockchainTransactionType.LATE_PAYMENT_REFUND,
            TxHash = new string('6', 64),
            FromAddress = paTronLate.Address,
            ToAddress = SellerWallet,
            Amount = 61.21m,
            Token = StablecoinType.USDT,
            Status = BlockchainTransactionStatus.DETECTED,
            CreatedAt = CancelledAt.AddHours(2).AddMinutes(1),
        };

        // A second late row without a hash (cannot be a reported transfer).
        var noHash = NewInbound(tronCancelled.Id, paTronLate.Id, BlockchainNetwork.TRON, txHash: null, eventIndex: null);
        noHash.CreatedAt = CancelledAt.AddHours(5);

        ctx.Set<BlockchainTransaction>().AddRange(tronLate, ethLate, beforeCancel, open, wrong, refund, noHash);
        await ctx.SaveChangesAsync();

        return new Seeded(tronLate.Id, tronLateAt, ethLate.Id, ethLateAt,
            beforeCancel.Id, open.Id, wrong.Id, wrongAt, refund.Id, noHash.Id);
    }

    [Fact]
    public async Task RollingForward_ConfirmsOnlyTheFinalInboundRows_AndSatisfiesTheChecks()
    {
        var s = await SeedBeforeT172fAsync();

        await MigrateToAsync(null);

        // Late payments: CONFIRMED at the moment they were recorded; TRON at its 20-block floor.
        Assert.Equal($"CONFIRMED|20|{s.TronLateCreatedAt:O}", await RowStateAsync(s.TronLate));
        Assert.Equal($"CONFIRMED|0|{s.EthLateCreatedAt:O}", await RowStateAsync(s.EthLate));
        Assert.Equal($"CONFIRMED|20|{s.WrongTokenCreatedAt:O}", await RowStateAsync(s.WrongToken));

        // Untouched.
        Assert.Equal("DETECTED|0|-", await RowStateAsync(s.BeforeCancel));
        Assert.Equal("DETECTED|0|-", await RowStateAsync(s.OpenTransaction));
        Assert.Equal("DETECTED|0|-", await RowStateAsync(s.InFlightRefund));
        Assert.Equal("DETECTED|0|-", await RowStateAsync(s.NoHash));
    }

    [Fact]
    public async Task RunningTheCorrectionAgain_ChangesNothing_AndDownKeepsTheCorrectedRows()
    {
        var s = await SeedBeforeT172fAsync();
        await MigrateToAsync(null);
        var afterFirst = await RowStateAsync(s.TronLate);

        // Down is a no-op (the corrected rows stay CONFIRMED); Up again finds nothing new.
        await MigrateToAsync(MigrationBeforeT172f());
        Assert.Equal(afterFirst, await RowStateAsync(s.TronLate));
        await MigrateToAsync(null);

        Assert.Equal(afterFirst, await RowStateAsync(s.TronLate));
        Assert.Equal("DETECTED|0|-", await RowStateAsync(s.BeforeCancel));
    }
}
