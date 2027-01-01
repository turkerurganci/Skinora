using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T229 (⚠ PARA) — DEPLOY_RUNBOOK §V.1: yayınlanmış ama zincire hiç girmemiş TRON
/// toplaması. Sahibin çalıştıracağı SQL dosyası olduğu gibi, gerçek SQL Server'da
/// koşulur; ardından bekleyen iade ya da yeniden gönderme aracı aynı satırla denenir.
/// </summary>
public sealed class DroppedSweepProcedureTests : OutboundRowRetryScenario
{
    private const string Evidence = "Tronscan: hash yok; depozitten cikan gonderim yok, bakiye yerinde.";
    private static readonly string DroppedHash = new('d', 64);

    // The script compares with the server clock.
    public DroppedSweepProcedureTests() => Clock.SetUtcNow(DateTimeOffset.UtcNow);

    private DateTime Now => Clock.GetUtcNow().UtcDateTime;

    [Fact]
    public async Task The_Waiting_Refund_Leaves_The_Deposit_Once_The_Dropped_Sweep_Is_Settled()
    {
        var (tx, sweep) = await SeedDroppedSweepAsync(TransactionStatus.CANCELLED_ADMIN);
        var refund = await SeedRowAsync(tx, BlockchainTransactionType.BUYER_REFUND);
        await DispatchAsync();
        Assert.Empty(Chain.Succeeded); // waits for the sweep

        await SettleAsync(sweep, Fill(sweep));
        await PatchAsync(refund.Id, r => r.NextAttemptAt = null);
        await DispatchAsync();
        await DispatchAsync();

        var paid = Assert.Single(Chain.Succeeded);
        Assert.Equal((await DepositAsync(tx), refund.ToAddress), (paid.From, paid.To));
    }

    [Fact]
    public async Task Without_A_Refund_The_Retry_Tool_Accepts_The_Settled_Sweep()
    {
        var (_, sweep) = await SeedDroppedSweepAsync(TransactionStatus.ITEM_DELIVERED);

        await SettleAsync(sweep, Fill(sweep));
        await DispatchAsync();
        Assert.Empty(Chain.Succeeded); // FAILED: nothing leaves on its own

        await ReopenAsync(sweep.Id);
        await DispatchAsync();
        await DispatchAsync();
        var sent = Assert.Single(Chain.Succeeded);
        Assert.Equal(HotWallet(BlockchainNetwork.TRON), sent.To);
    }

    [Fact]
    public async Task Too_Early_Or_Without_Evidence_Nothing_Is_Written()
    {
        var (_, sweep) = await SeedDroppedSweepAsync(TransactionStatus.ITEM_DELIVERED);
        var fill = Fill(sweep);

        await RefusedAsync(51060, sweep, new(fill) { ["firstSeenAt"] = Now.AddHours(-23) });
        await RefusedAsync(51060, sweep, new(fill) { ["firstSeenAt"] = null });
        await RefusedAsync(51060, sweep, new(fill) { ["evidenceReadAt"] = Now.AddHours(1) });
        await RefusedAsync(51061, sweep, new(fill) { ["tronSolidBlockAt"] = Now.AddHours(-25) });
        await RefusedAsync(51061, sweep, new(fill) { ["tronSolidBlockAt"] = null });
        await RefusedAsync(51063, sweep, new(fill) { ["firstSeenAt"] = Now.AddDays(-9) });
        await RefusedAsync(51004, sweep, new(fill) { ["approvedBy"] = Admin.Id });
        await RefusedAsync(51005, sweep, new(fill) { ["evidence"] = "yok" });
    }

    [Fact]
    public async Task Only_The_Waiting_Tron_Sweep_With_The_Hash_That_Was_Seen()
    {
        var (_, sweep) = await SeedDroppedSweepAsync(TransactionStatus.ITEM_DELIVERED);
        var fill = Fill(sweep);
        await RefusedAsync(51062, sweep, new(fill) { ["seenTxHash"] = new string('e', 64) });
        await RefusedAsync(51062, sweep, new(fill) { ["seenTxHash"] = null });

        await PatchAsync(sweep.Id, r => r.Status = BlockchainTransactionStatus.FAILED);
        await RefusedAsync(51062, await ReloadRowAsync(sweep.Id), fill);

        // Time proves nothing on Ethereum.
        var ethereum = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        await SetDetectedAsync(ethereum);
        var other = await SweepOfAsync(ethereum);
        await PatchAsync(other.Id, r => r.CreatedAt = Now.AddDays(-3));
        other = await ReloadRowAsync(other.Id);
        await RefusedAsync(51062, other, Fill(other));
    }

    /// <summary>
    /// T231 — a payout or a refund in the very same state (TRON, DETECTED, hash seen)
    /// is not a sweep: written off as "never sent", it could be paid a second time.
    /// </summary>
    [Theory]
    [InlineData(BlockchainTransactionType.SELLER_PAYOUT, TransactionStatus.ITEM_DELIVERED)]
    [InlineData(BlockchainTransactionType.BUYER_REFUND, TransactionStatus.CANCELLED_ADMIN)]
    [InlineData(BlockchainTransactionType.LATE_PAYMENT_REFUND, TransactionStatus.CANCELLED_ADMIN)]
    public async Task A_Payment_To_A_User_Is_Never_Settled_As_A_Sweep(
        BlockchainTransactionType type, TransactionStatus status)
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, status);
        var row = await SeedRowAsync(tx, type);
        await PatchAsync(row.Id, r =>
        {
            r.Status = BlockchainTransactionStatus.DETECTED;
            r.TxHash = DroppedHash;
            r.CreatedAt = Now.AddDays(-3);
        });
        row = await ReloadRowAsync(row.Id);

        await RefusedAsync(51062, row, Fill(row));
    }

    // -----------------------------------------------------------------

    private async Task<(Transaction Tx, BlockchainTransaction Sweep)> SeedDroppedSweepAsync(TransactionStatus status)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, status);
        var deposit = await DepositAsync(tx);
        await SetDetectedAsync(tx);
        var sweep = await SweepOfAsync(tx);
        await PatchAsync(sweep.Id, r =>
        {
            r.TxHash = DroppedHash;
            r.FromAddress = deposit;
            r.ToAddress = HotWallet(BlockchainNetwork.TRON);
            r.CreatedAt = Now.AddDays(-3);
        });
        return (tx, await ReloadRowAsync(sweep.Id));
    }

    private Task<BlockchainTransaction> SweepOfAsync(Transaction tx) => ReadAsync(ctx =>
        ctx.Set<BlockchainTransaction>().AsNoTracking()
            .SingleAsync(b => b.TransactionId == tx.Id && b.Type == BlockchainTransactionType.SWEEP));

    private Task<string> DepositAsync(Transaction tx) => ReadAsync(ctx => ctx.Set<PaymentAddress>()
        .Where(p => p.TransactionId == tx.Id).Select(p => p.Address).SingleAsync());

    /// <summary>The seeded sweep is confirmed; here it was only broadcast.</summary>
    private async Task SetDetectedAsync(Transaction tx) => await PatchAsync((await SweepOfAsync(tx)).Id, r =>
    {
        r.Status = BlockchainTransactionStatus.DETECTED;
        r.ConfirmedAt = null;
        r.ConfirmationCount = 0;
    });

    private Task PatchAsync(Guid rowId, Action<BlockchainTransaction> change) => ReadAsync(async ctx =>
    {
        change(await ctx.Set<BlockchainTransaction>().SingleAsync(b => b.Id == rowId));
        return await ctx.SaveChangesAsync();
    });

    /// <summary>First seen two days ago, searched again five minutes ago.</summary>
    private Dictionary<string, object?> Fill(BlockchainTransaction row) => new()
    {
        ["rowId"] = row.Id,
        ["seenTxHash"] = row.TxHash,
        ["firstSeenAt"] = Now.AddDays(-2),
        ["evidenceReadAt"] = Now.AddMinutes(-5),
        ["tronSolidBlockAt"] = Now.AddMinutes(-6),
        ["preparedBy"] = Admin.Id,
        ["approvedBy"] = SecondAdmin.Id,
        ["evidence"] = Evidence,
    };

    /// <summary>Preview first (it must leave no trace), then for real.</summary>
    private async Task SettleAsync(BlockchainTransaction row, Dictionary<string, object?> fill)
    {
        var before = await StateAsync(row.Id);
        Assert.Equal("PREVIEW ONLY - nothing was written", await RunAsync(fill, apply: false));
        Assert.Equal(before, await StateAsync(row.Id));

        Assert.Equal("WRITTEN", await RunAsync(fill, apply: true));
        var settled = await ReloadRowAsync(row.Id);
        Assert.Equal((BlockchainTransactionStatus.FAILED, null), (settled.Status, settled.TxHash));
        Assert.Equal($"SWEEP_NEVER_ON_CHAIN: DEPLOY_RUNBOOK V.1, hash {DroppedHash}", settled.ErrorMessage);

        // Through the entity: the row the script wrote must be readable by the application.
        var log = await ReadAsync(ctx => ctx.Set<AuditLog>().AsNoTracking()
            .SingleAsync(a => a.Action == AuditAction.OUTBOUND_ROW_SETTLED));
        Assert.Equal(SecondAdmin.Id, log.ActorId);
        Assert.Equal(DroppedHash, JsonDocument.Parse(log.OldValue!).RootElement.GetProperty("txHash").GetString());
        Assert.Equal(Evidence, JsonDocument.Parse(log.NewValue!).RootElement.GetProperty("evidence").GetString());
    }

    private async Task RefusedAsync(int number, BlockchainTransaction row, Dictionary<string, object?> fill)
    {
        var before = await StateAsync(row.Id);
        var refused = await Record.ExceptionAsync(() => RunAsync(fill, apply: true));
        Assert.True(refused is SqlException { Number: var n } && n == number, $"expected {number}, got: {refused}");
        Assert.Equal(before, await StateAsync(row.Id));
    }

    private async Task<string> StateAsync(Guid rowId)
    {
        var row = await ReloadRowAsync(rowId);
        var audits = await ReadAsync(ctx => ctx.Set<AuditLog>()
            .CountAsync(a => a.Action == AuditAction.OUTBOUND_ROW_SETTLED));
        return $"{row.Status}|{row.TxHash}|{row.ErrorMessage}|{row.NextAttemptAt:O}|{audits}";
    }

    /// <summary>Fills in the block as the runbook says and returns the script's last line.</summary>
    private async Task<string> RunAsync(Dictionary<string, object?> fill, bool apply)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "scripts", "db"))) dir = dir.Parent;
        var sql = await File.ReadAllTextAsync(Path.Combine(dir!.FullName, "scripts", "db", "settle-dropped-sweep.sql"));
        foreach (var (name, value) in new Dictionary<string, object?>(fill) { ["apply"] = apply })
        {
            var line = new Regex($@"^(DECLARE @{name} [^=\r\n]+= )[^;\r\n]+;", RegexOptions.Multiline);
            Assert.Single(line.Matches(sql));
            sql = line.Replace(sql, m => m.Groups[1].Value + Literal(value) + ";");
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

    private static string Literal(object? value) => value switch
    {
        null => "NULL",
        bool b => b ? "1" : "0",
        DateTime d => $"'{d.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture)}'",
        _ => $"'{value}'",
    };
}
