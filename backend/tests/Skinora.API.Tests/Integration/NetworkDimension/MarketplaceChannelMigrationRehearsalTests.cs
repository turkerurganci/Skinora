using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T181 (⚠ PARA) — <c>T181_MarketplaceChannel</c> ve <c>T181_PaymentBlockTime</c>
/// geçişlerinin dolu veritabanında provası (06 §9.12 adım 1–2) ve getirdikleri
/// CHECK kısıtları.
/// </summary>
public class MarketplaceChannelMigrationRehearsalTests : PaymentOutcomeScenario
{
    private static readonly string[] _tables = ["Users", "Transactions", "BlockchainTransactions"];

    // ---------------- geçiş provası (kriter 1, 2, 7, 10) ----------------

    [Fact]
    public async Task Up_Down_Up_Keeps_Every_Row_And_Fills_Only_The_P2P_Count()
    {
        // İki tarafın sayısı ayrı; üçüncü kişinin (Admin) hiç işlemi yok.
        await SetCompletedAsync(Seller.Id, 24);
        await SetCompletedAsync(Buyer.Id, 3);
        var open = await SeedAwaitingPaymentAsync();
        var blocked = await PayAsync(open, BelowThreshold);
        var accepted = await PayAsync(await SeedAwaitingPaymentAsync(BlockchainNetwork.ETHEREUM), Expected);
        var cancelled = await SeedAwaitingPaymentAsync();
        await CancelByAdminAsync(cancelled.TransactionId);
        await PayAsync(cancelled, 60m);
        await using (var ctx = CreateContext())
        {
            ctx.Set<Transaction>().AddRange(
                Enum.GetValues<TransactionStatus>()
                    .Where(s => s is TransactionStatus.CREATED or TransactionStatus.FLAGGED)
                    .Select(s => NewTransaction(Seller.Id, s)));
            await ctx.SaveChangesAsync();
        }

        await MigrateAsync(BeforeT181());
        var columns = await ColumnsAsync();
        Assert.DoesNotContain("Channel", columns["Transactions"]);
        Assert.DoesNotContain("BlockTime", columns["BlockchainTransactions"]);
        var before = await SnapshotAsync(columns);

        for (var round = 0; round < 2; round++)
        {
            await MigrateAsync(null);
            Assert.Equal(before, await SnapshotAsync(columns));
            await AssertBackfillAsync([blocked, accepted]);

            await MigrateAsync(BeforeT181());
            Assert.Equal(columns.Values.Select(c => c.Count), (await ColumnsAsync()).Values.Select(c => c.Count));
            Assert.Equal(before, await SnapshotAsync(columns));
        }
        await MigrateAsync(null);
        await AssertBackfillAsync([blocked, accepted]);
        Assert.Equal(
            [
                "CK_BlockchainTransactions_PaymentTimingDecision",
                "CK_BlockchainTransactions_RefundEvaluatedAt",
                "CK_Transactions_Channel",
                "IX_BlockchainTransactions_RefundEvaluatedAt_Blocked",
                "IX_Transactions_SellerId_Status_Marketplace",
            ],
            await ListAsync(
                """
                SELECT [name] AS [Value] FROM sys.check_constraints WHERE is_not_trusted = 0 AND [name] IN
                  ('CK_Transactions_Channel', 'CK_BlockchainTransactions_PaymentTimingDecision',
                   'CK_BlockchainTransactions_RefundEvaluatedAt')
                UNION SELECT [name] FROM sys.indexes WHERE [name] IN
                  ('IX_BlockchainTransactions_RefundEvaluatedAt_Blocked', 'IX_Transactions_SellerId_Status_Marketplace')
                """));
    }

    // ---------------- geri alma (kriter 6) ----------------

    [Theory]
    [InlineData(null)]
    [InlineData("_T181_MarketplaceChannel")]
    public async Task Down_Stops_And_Drops_Nothing_When_A_Marketplace_Transaction_Exists(string? target)
    {
        var deposit = await SeedAwaitingPaymentAsync(customise: AsMarketplace);
        await using (var ctx = CreateContext())
        {
            var payment = NewInbound(deposit.TransactionId, deposit.Id, deposit.Network, Hash(deposit.Network));
            payment.BlockTime = Start.UtcDateTime;
            ctx.Set<BlockchainTransaction>().Add(payment);
            await ctx.SaveChangesAsync();
        }
        var columns = await ColumnsAsync();
        var before = await SnapshotAsync(columns);
        await using var check = CreateContext();
        var to = target is null
            ? BeforeT181()
            : check.Database.GetMigrations().Single(m => m.EndsWith(target, StringComparison.Ordinal));

        var refused = await Assert.ThrowsAsync<SqlException>(() => MigrateAsync(to));

        Assert.Equal(50181, refused.Number);
        Assert.Empty(await check.Database.GetPendingMigrationsAsync());
        Assert.Equal(before, await SnapshotAsync(columns));
    }

    /// <summary>
    /// İkinci geçişin geri alması zaten yapılmışken (araya pazar yeri satırı
    /// girdiyse) birincisi de kendi başına durur.
    /// </summary>
    [Fact]
    public async Task The_First_Migrations_Own_Down_Stops_Too()
    {
        await using var ctx = CreateContext();
        var channel = ctx.Database.GetMigrations()
            .Single(m => m.EndsWith("_T181_MarketplaceChannel", StringComparison.Ordinal));
        await MigrateAsync(channel);
        var deposit = await SeedAwaitingPaymentAsync(customise: AsMarketplace);

        var refused = await Assert.ThrowsAsync<SqlException>(() => MigrateAsync(BeforeT181()));

        Assert.Equal(50181, refused.Number);
        Assert.Equal(TransactionChannel.MARKETPLACE, (await TransactionAsync(deposit.TransactionId)).Channel);
    }

    // ---------------- CHECK kısıtları ----------------

    [Theory]
    [InlineData("Channel = 'P2P'", true)]
    [InlineData("Channel = 'MARKETPLACE', PaymentGraceEndsAt = SYSUTCDATETIME(), DeliveryTimeoutMinutes = 720", true)]
    [InlineData("Channel = 'MARKETPLACE', PaymentGraceEndsAt = SYSUTCDATETIME(), DeliveryTimeoutMinutes = 720, PayoutReleasedAt = SYSUTCDATETIME()", true)]
    [InlineData("Channel = 'MARKETPLACE', DeliveryTimeoutMinutes = 720", false)]
    [InlineData("Channel = 'MARKETPLACE', PaymentGraceEndsAt = SYSUTCDATETIME()", false)]
    [InlineData("PaymentGraceEndsAt = SYSUTCDATETIME()", false)]
    [InlineData("DeliveryTimeoutMinutes = 720", false)]
    [InlineData("PayoutReleasedAt = SYSUTCDATETIME()", false)]
    [InlineData("Channel = 'SHOP'", false)]
    public async Task Channel_Check(string set, bool allowed)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await AssertUpdateAsync("Transactions", deposit.TransactionId, set, allowed, "CK_Transactions_Channel");
    }

    [Theory]
    [InlineData("PaymentTimingDecision = 'REFUND'", true)]
    [InlineData("PaymentTimingDecision = 'IN_TIME'", true)]
    [InlineData("PaymentTimingDecision = 'IN_TIME', BlockTime = SYSUTCDATETIME()", false)]
    [InlineData("PaymentTimingDecision = 'IN_TIME', Type = 'WRONG_TOKEN_INCOMING', ActualTokenAddress = 'x'", false)]
    public async Task Timing_Decision_Check(string set, bool allowed)
    {
        var payment = await SeedUndecidedAsync(await SeedAwaitingPaymentAsync(), Expected);
        await AssertUpdateAsync(
            "BlockchainTransactions", payment, set, allowed, "CK_BlockchainTransactions_PaymentTimingDecision");
    }

    [Theory]
    [InlineData("REFUND_BLOCKED", true)]
    [InlineData("REFUND_QUEUED", true)]
    [InlineData("ACCEPTED", false)]
    [InlineData("AWAITING_DECISION", false)]
    // NULL sonuç CHECK'i UNKNOWN'a düşürüp geçirmemeli.
    [InlineData(null, false)]
    public async Task Refund_Evaluated_Check(string? outcome, bool allowed)
    {
        var payment = await SeedUndecidedAsync(await SeedAwaitingPaymentAsync(), Expected);
        var value = outcome is null ? "NULL" : $"'{outcome}'";
        await AssertUpdateAsync(
            "BlockchainTransactions", payment, $"PaymentOutcome = {value}, RefundEvaluatedAt = SYSUTCDATETIME()",
            allowed, "CK_BlockchainTransactions_RefundEvaluatedAt");
    }

    // ---------------- helpers ----------------

    private static void AsMarketplace(Transaction transaction)
    {
        transaction.Channel = TransactionChannel.MARKETPLACE;
        transaction.PaymentGraceEndsAt = Start.UtcDateTime.AddHours(1).AddMinutes(10);
        transaction.DeliveryTimeoutMinutes = 720;
    }

    private async Task AssertUpdateAsync(string table, Guid id, string set, bool allowed, string constraint)
    {
        await using var ctx = CreateContext();
#pragma warning disable EF1002 // Sabit test metni.
        Task<int> Update() => ctx.Database.ExecuteSqlRawAsync($"UPDATE [{table}] SET {set} WHERE Id = '{id}'");
#pragma warning restore EF1002
        if (allowed)
        {
            Assert.Equal(1, await Update());
            return;
        }
        var refused = await Assert.ThrowsAsync<SqlException>(Update);
        Assert.Contains(constraint, refused.Message, StringComparison.Ordinal);
    }

    private string BeforeT181()
    {
        using var ctx = CreateContext();
        var all = ctx.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith("_T181_MarketplaceChannel", StringComparison.Ordinal));
        Assert.True(index > 0, "T181 migration not found in the assembly.");
        return all[index - 1];
    }

    private async Task MigrateAsync(string? target)
    {
        await using var ctx = CreateContext();
        await ctx.GetService<IMigrator>().MigrateAsync(target);
    }

    private async Task SetCompletedAsync(Guid userId, int count)
    {
        await using var ctx = CreateContext();
        await ctx.Set<User>().Where(u => u.Id == userId)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.CompletedTransactionCount, count));
    }

    private async Task AssertBackfillAsync(Guid[] payments)
    {
        await using var ctx = CreateContext();
        var users = await ctx.Set<User>().AsNoTracking().ToDictionaryAsync(u => u.Id);
        Assert.Equal((24, 24), Counts(users[Seller.Id]));
        Assert.Equal((3, 3), Counts(users[Buyer.Id]));
        Assert.All(users.Values, u => Assert.Equal(u.CompletedTransactionCount, u.P2PCompletedTransactionCount));

        var transactions = await ctx.Set<Transaction>().AsNoTracking().ToListAsync();
        Assert.Equal(5, transactions.Count);
        Assert.All(transactions, t => Assert.Equal(
            (TransactionChannel.P2P, (DateTime?)null, (int?)null, (DateTime?)null),
            (t.Channel, t.PaymentGraceEndsAt, t.DeliveryTimeoutMinutes, t.PayoutReleasedAt)));

        var rows = await ctx.Set<BlockchainTransaction>().AsNoTracking().ToListAsync();
        Assert.All(payments, id => Assert.Contains(rows, r => r.Id == id));
        Assert.All(rows, r => Assert.Equal(
            ((DateTime?)null, (PaymentTimingDecision?)null, (DateTime?)null),
            (r.BlockTime, r.PaymentTimingDecision, r.RefundEvaluatedAt)));

        static (int, int) Counts(User user) => (user.CompletedTransactionCount, user.P2PCompletedTransactionCount);
    }

    private async Task<List<string>> ListAsync(string sql)
    {
        await using var ctx = CreateContext();
        return [.. (await ctx.Database.SqlQueryRaw<string>(sql).ToListAsync()).Order(StringComparer.Ordinal)];
    }

    /// <summary>Tablonun o anki kolonları; <c>rowversion</c> hariç (güncellenen satırda değişmesi beklenir).</summary>
    private async Task<Dictionary<string, List<string>>> ColumnsAsync()
    {
        var columns = new Dictionary<string, List<string>>();
        foreach (var table in _tables)
        {
            columns[table] = await ListAsync(
                $"SELECT [name] AS [Value] FROM sys.columns WHERE object_id = OBJECT_ID('{table}') AND [name] <> 'RowVersion'");
        }
        return columns;
    }

    /// <summary>Verilen kolonların bütün satırlardaki değerleri, tablo başına tek metin.</summary>
    private async Task<List<string>> SnapshotAsync(Dictionary<string, List<string>> columns)
    {
        var snapshot = new List<string>();
        foreach (var (table, names) in columns)
        {
            var list = string.Join(", ", names.Select(n => $"[{n}]"));
            snapshot.AddRange(await ListAsync(
                $"SELECT (SELECT {list} FROM [{table}] ORDER BY [Id] FOR JSON PATH, INCLUDE_NULL_VALUES) AS [Value]"));
        }
        Assert.All(snapshot, s => Assert.StartsWith("[{", s, StringComparison.Ordinal));
        return snapshot;
    }
}
