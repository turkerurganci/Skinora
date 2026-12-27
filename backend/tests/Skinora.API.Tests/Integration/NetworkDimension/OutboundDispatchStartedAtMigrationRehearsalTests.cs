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
/// stamp (its outcome is unknown), an untried or a known one does not. Refunds
/// other than the buyer refund get it on TRON only, sweeps never.
/// </summary>
public class OutboundDispatchStartedAtMigrationRehearsalTests : PayoutRefundScenario
{
    [Fact]
    public async Task Up_Stamps_Only_Tried_Payouts_And_Refunds_Without_A_Hash()
    {
        var expected = new Dictionary<Guid, bool>();
        async Task AddAsync(bool stamped, bool refund, Action<BlockchainTransaction> set,
            BlockchainNetwork network = BlockchainNetwork.ETHEREUM)
        {
            var tx = await SeedDeliveredAsync(network);
            var row = refund
                ? await SeedRefundAsync(tx, r =>
                {
                    set(r);
                    if (r.Type == BlockchainTransactionType.WRONG_TOKEN_REFUND)
                        r.ActualTokenAddress = "TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8";
                })
                : await SeedPayoutAsync(tx, set);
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
        await AddAsync(false, true, r => r.DepositRefundCountedAt = Start.UtcDateTime);

        // TRON: every refund type, tried (RetryCount) or cut off by a crash (counted just before the send).
        foreach (var type in DepositRefundDailyLimit.RefundTypes)
        {
            await AddAsync(true, true, r => { r.Type = type; r.RetryCount = 1; }, BlockchainNetwork.TRON);
            await AddAsync(true, true, r => { r.Type = type; r.DepositRefundCountedAt = Start.UtcDateTime; }, BlockchainNetwork.TRON);
            await AddAsync(true, true, r =>
            {
                r.Type = type;
                r.RetryCount = 4;
                r.Status = BlockchainTransactionStatus.FAILED;
            }, BlockchainNetwork.TRON);
            // Never tried; held by the limit (not counted); refused outright; on chain.
            await AddAsync(false, true, r => r.Type = type, BlockchainNetwork.TRON);
            await AddAsync(false, true, r => { r.Type = type; r.DepositRefundLimitHeldAt = Start.UtcDateTime; }, BlockchainNetwork.TRON);
            await AddAsync(false, true, r =>
            {
                r.Type = type;
                r.DepositRefundCountedAt = Start.UtcDateTime;
                r.Status = BlockchainTransactionStatus.FAILED;
            }, BlockchainNetwork.TRON);
            await AddAsync(false, true, r =>
            {
                r.Type = type;
                r.RetryCount = 1;
                r.Status = BlockchainTransactionStatus.DETECTED;
                r.TxHash = Hash(BlockchainNetwork.TRON);
            }, BlockchainNetwork.TRON);
        }
        await AddAsync(false, false, _ => { }, BlockchainNetwork.TRON);

        // A tried sweep, hash-less like a refund.
        await using (var seed = CreateContext())
        {
            var swept = await SeedDeliveredAsync(BlockchainNetwork.TRON);
            await seed.Set<BlockchainTransaction>()
                .Where(b => b.TransactionId == swept.Id && b.Type == BlockchainTransactionType.SWEEP)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(b => b.Status, BlockchainTransactionStatus.PENDING)
                    .SetProperty(b => b.TxHash, (string?)null)
                    .SetProperty(b => b.ConfirmedAt, (DateTime?)null)
                    .SetProperty(b => b.ConfirmationCount, 0)
                    .SetProperty(b => b.RetryCount, 1));
            expected[await seed.Set<BlockchainTransaction>()
                .Where(b => b.TransactionId == swept.Id && b.Type == BlockchainTransactionType.SWEEP)
                .Select(b => b.Id).SingleAsync()] = false;
        }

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

        // Every stamped row and every DETECTED one, nothing else.
        var mayHaveLeft = await ctx.Set<BlockchainTransaction>().Where(PayoutRefundExclusivity.MayHaveLeft)
            .Where(b => expected.Keys.Contains(b.Id)).Select(b => b.Id).ToListAsync();
        Assert.Equal(
            rows.Where(r => expected[r.Id] || r.Status == BlockchainTransactionStatus.DETECTED).Select(r => r.Id).Order(),
            mayHaveLeft.Order());

        // The stamped TRON rows are not sent again after the install.
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        await DispatchAsync();
        Assert.DoesNotContain(Chain.Sent, s => expected[s.BlockchainTransactionId]
            && rows.Single(r => r.Id == s.BlockchainTransactionId).Network == BlockchainNetwork.TRON);
    }
}
