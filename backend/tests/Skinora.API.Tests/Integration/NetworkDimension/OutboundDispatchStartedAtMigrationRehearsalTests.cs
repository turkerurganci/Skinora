using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T172t (⚠ PARA) — migration rehearsal for <c>T172t_OutboundDispatchStartedAt</c>
/// on real SQL Server: a payout or refund that was tried and has no hash gets the
/// stamp (its outcome is unknown), an untried or a known one does not.
/// </summary>
public class OutboundDispatchStartedAtMigrationRehearsalTests : PayoutRefundScenario
{
    [Fact]
    public async Task Up_Stamps_Only_Tried_Payouts_And_Refunds_Without_A_Hash()
    {
        var expected = new Dictionary<Guid, bool>();
        async Task AddAsync(bool stamped, bool refund, Action<BlockchainTransaction> set)
        {
            var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
            var row = refund ? await SeedRefundAsync(tx, set) : await SeedPayoutAsync(tx, set);
            expected[row.Id] = stamped;
        }

        await AddAsync(true, false, r => r.RetryCount = 1);
        await AddAsync(true, true, r => r.RetryCount = 2);
        await AddAsync(true, false, r => { r.RetryCount = 4; r.Status = BlockchainTransactionStatus.FAILED; });
        await AddAsync(false, false, _ => { });
        await AddAsync(false, false, r => r.Status = BlockchainTransactionStatus.FAILED);
        await AddAsync(false, false, r =>
        {
            r.RetryCount = 1;
            r.Status = BlockchainTransactionStatus.DETECTED;
            r.TxHash = Hash(BlockchainNetwork.ETHEREUM);
        });
        await AddAsync(false, true, r => { r.Type = BlockchainTransactionType.EXCESS_REFUND; r.RetryCount = 1; });

        await using var ctx = CreateContext();
        var all = ctx.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith("_T172t_OutboundDispatchStartedAt", StringComparison.Ordinal));
        Assert.True(index > 0, "T172t migration not found in the assembly.");
        await ctx.GetService<IMigrator>().MigrateAsync(all[index - 1]);
        await ctx.GetService<IMigrator>().MigrateAsync();

        var rows = await ctx.Set<BlockchainTransaction>().AsNoTracking()
            .Where(b => expected.Keys.Contains(b.Id)).ToListAsync();
        Assert.Equal(expected.Count, rows.Count);
        Assert.All(rows, r => Assert.Equal(expected[r.Id] ? r.CreatedAt : null, r.DispatchStartedAt));

        var mayHaveLeft = await ctx.Set<BlockchainTransaction>().Where(PayoutRefundExclusivity.MayHaveLeft)
            .Where(b => expected.Keys.Contains(b.Id)).CountAsync();
        Assert.Equal(4, mayHaveLeft); // the three stamped ones and the DETECTED one
    }
}
