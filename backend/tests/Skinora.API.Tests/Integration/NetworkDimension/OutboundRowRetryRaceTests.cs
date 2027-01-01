using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.API.Services.WalletClosures;
using Skinora.Disputes.Application.Admin;
using Skinora.Disputes.Application.Disputes;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Xunit.Abstractions;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T179 ölçüt 6 (O2, ⚠ PARA) — aynı andaki iki yazar, gerçek SQL Server'da iki
/// ayrı veritabanı işlemiyle. Hiçbir sıralamada iki gönderim ya da ödeme + iade
/// birlikte oluşmaz.
/// </summary>
public sealed class OutboundRowRetryRaceTests(ITestOutputHelper output) : OutboundRowRetryScenario
{
    /// <summary>Both approvals have read the evidence before either writes.</summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task Two_Approvals_At_The_Same_Moment_Open_The_Row_Once(BlockchainNetwork network)
    {
        for (var round = 0; round < 8; round++)
        {
            var (_, payout) = await SeedRevertedPayoutAsync(network);
            var retry = (await ProposeAsync(payout.Id)).Value!;
            Clock.Advance(TimeSpan.FromMinutes(12));

            using var bothHaveRead = new Barrier(2);
            Chain.DuringRead = () =>
            {
                bothHaveRead.SignalAndWait(TimeSpan.FromSeconds(20));
                return Task.CompletedTask;
            };
            var results = await Task.WhenAll(
                Task.Run(() => ApproveRetryAsync(retry.Id)), Task.Run(() => ApproveRetryAsync(retry.Id)));
            Chain.DuringRead = null;

            Assert.Single(results, r => r.Error is null);
            Assert.Contains(results.Single(r => r.Error is not null).Error!.Value,
                new[] { RetryError.RowChanged, RetryError.Conflict, RetryError.RetryNotOpen });
            Assert.Equal(round + 1, (await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_APPROVED)).Count);
            await DispatchAsync();
            await DispatchAsync();
            Assert.Single(Chain.Succeeded, t => t.To == payout.ToAddress && t.At == Clock.GetUtcNow().UtcDateTime);
            await ConfirmAsync();
            Clock.Advance(TimeSpan.FromMinutes(1));
        }
    }

    /// <summary>
    /// The first approval is through and the row was already sent again and
    /// failed again, looking exactly as before, when the second one writes. Only
    /// the request itself still says that it was used.
    /// </summary>
    [Fact]
    public async Task A_Request_Is_Used_Once_Even_If_The_Row_Looks_The_Same_Again()
    {
        var (_, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        var retry = (await ProposeAsync(payout.Id)).Value!;

        await using var late = CreateContext();
        var second = Tool(late, new HookedChain(Chain, async () =>
        {
            Assert.Null((await ApproveRetryAsync(retry.Id)).Error);
            await using var ctx = CreateContext();
            await ctx.Set<BlockchainTransaction>().Where(b => b.Id == payout.Id).ExecuteUpdateAsync(u => u
                .SetProperty(b => b.Status, BlockchainTransactionStatus.FAILED)
                .SetProperty(b => b.TxHash, payout.TxHash)
                .SetProperty(b => b.FromAddress, payout.FromAddress)
                .SetProperty(b => b.DispatchStartedAt, payout.DispatchStartedAt)
                .SetProperty(b => b.BlockNumber, payout.BlockNumber)
                .SetProperty(b => b.ConfirmationCount, payout.ConfirmationCount)
                .SetProperty(b => b.ErrorMessage, payout.ErrorMessage));
        }));

        var result = await second.ApproveAsync(SecondAdmin.Id, retry.Id, null, CancellationToken.None);

        Assert.Equal(RetryError.Conflict, result.Error);
        Assert.Equal(BlockchainTransactionStatus.FAILED, (await ReloadRowAsync(payout.Id)).Status);
        Assert.Single(await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_APPROVED));
    }

    /// <summary>
    /// A ruling for the buyer is written but not committed when the approval
    /// reaches the transaction: the approval must wait for it and then see it.
    /// </summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task An_Approval_Waits_For_An_Uncommitted_Ruling_And_Then_Refuses(BlockchainNetwork network)
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(network);
        var retry = (await ProposeAsync(payout.Id)).Value!;
        Clock.Advance(TimeSpan.FromMinutes(12));

        await using var ruling = CreateContext();
        await using var dbTx = await ruling.Database.BeginTransactionAsync();

        // The approval has read the records; the ruling is written while it reads the chain.
        var written = new TaskCompletionSource();
        await using var ctx = CreateContext();
        var tool = Tool(ctx, new HookedChain(Chain, async () =>
        {
            await ruling.Set<Transaction>().Where(t => t.Id == tx.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.DeliveryReversedAt, Clock.GetUtcNow().UtcDateTime));
            written.SetResult();
        }));
        var approval = Task.Run(() => tool.ApproveAsync(SecondAdmin.Id, retry.Id, null, CancellationToken.None));
        await written.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.NotSame(approval, await Task.WhenAny(approval, Task.Delay(TimeSpan.FromSeconds(2))));
        await dbTx.CommitAsync();

        Assert.Equal(RetryError.RefundStarted, (await approval).Error);
        Assert.Equal(BlockchainTransactionStatus.FAILED, (await ReloadRowAsync(payout.Id)).Status);
    }

    /// <summary>
    /// The ruling read everything before the approval and saves after it: its
    /// save closes the reopened payout or fails; it never leaves both open.
    /// </summary>
    [Fact]
    public async Task A_Ruling_That_Lands_Between_The_Evidence_And_The_Write_Is_Seen()
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        var dispute = await OpenDisputeAsync(tx);
        var retry = (await ProposeAsync(payout.Id)).Value!;

        await using var ctx = CreateContext();
        var tool = Tool(ctx, new HookedChain(Chain, async () =>
            Assert.Equal(AdminResolveDisputeStatus.Resolved,
                (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status)));
        var result = await tool.ApproveAsync(SecondAdmin.Id, retry.Id, null, CancellationToken.None);

        Assert.Equal(RetryError.RefundStarted, result.Error);
        await RunRefundConsumerAsync(tx);
        await DispatchAsync();
        await DispatchAsync();
        Assert.Equal(tx.BuyerRefundAddress, Assert.Single(Chain.Succeeded).To, ignoreCase: true);
    }

    /// <summary>
    /// The approval has read "no refund" and is about to write the row. Only the
    /// transaction's lock keeps a ruling from being saved in between, which would
    /// leave the payout open next to a refund.
    /// </summary>
    [Fact]
    public async Task No_Ruling_Can_Be_Saved_Between_The_Approvals_Last_Reading_And_Its_Write()
    {
        var (tx, payout) = await SeedRevertedPayoutAsync(BlockchainNetwork.ETHEREUM);
        var dispute = await OpenDisputeAsync(tx);
        var retry = (await ProposeAsync(payout.Id)).Value!;

        Task<AdminResolveDisputeOutcome>? ruling = null;
        var ruledBeforeTheWrite = false;
        await using var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(ConnectionString)
            .AddInterceptors(new BeforeRowUpdate(async () =>
            {
                ruling = Task.Run(() => RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR));
                ruledBeforeTheWrite = ruling == await Task.WhenAny(ruling, Task.Delay(TimeSpan.FromSeconds(4)));
            }))
            .Options);
        var result = await Tool(ctx).ApproveAsync(SecondAdmin.Id, retry.Id, null, CancellationToken.None);

        Assert.NotNull(ruling);
        Assert.False(ruledBeforeTheWrite, "a ruling was saved between the approval's last reading and its write");
        Assert.Null(result.Error);
        if ((await ruling).Status != AdminResolveDisputeStatus.Resolved)
        {
            Assert.Equal(AdminResolveDisputeStatus.Resolved,
                (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        }
        await RunRefundConsumerAsync(tx);
        await DispatchAsync();
        await DispatchAsync();
        Assert.Equal(tx.BuyerRefundAddress, Assert.Single(Chain.Succeeded).To, ignoreCase: true);
    }

    /// <summary>The real thing, many times over: whoever wins, one transfer leaves, and to one side.</summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task Approval_And_Buyer_Ruling_At_The_Same_Moment(BlockchainNetwork network)
    {
        await SetSettingAsync(network == BlockchainNetwork.TRON
            ? "blockchain.tron.deposit_refund_daily_limit_usdt"
            : "blockchain.ethereum.deposit_refund_daily_limit_usdt", "100000");
        var outcomes = new ConcurrentDictionary<string, int>();
        for (var round = 0; round < 15; round++)
        {
            var (tx, payout) = await SeedRevertedPayoutAsync(network);
            var dispute = await OpenDisputeAsync(tx);
            var retry = (await ProposeAsync(payout.Id)).Value!;
            Clock.Advance(TimeSpan.FromMinutes(12));
            var sentBefore = Chain.Succeeded.Count();

            using var start = new Barrier(2);
            var delay = round % 5 * 4;
            var approving = Task.Run(async () =>
            {
                start.SignalAndWait();
                return await ApproveRetryAsync(retry.Id);
            });
            var ruling = Task.Run(async () =>
            {
                start.SignalAndWait();
                await Task.Delay(delay);
                return await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR);
            });
            var approved = await approving;
            var ruled = await ruling;
            outcomes.AddOrUpdate($"retry {approved.Error?.ToString() ?? "opened"} / ruling {ruled.Status}", 1, (_, n) => n + 1);

            // A ruling that lost the save is made again, as the admin would.
            if (ruled.Status != AdminResolveDisputeStatus.Resolved)
            {
                Assert.Equal(AdminResolveDisputeStatus.Resolved,
                    (await RuleAsync(dispute, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
            }
            await RunRefundConsumerAsync(tx);
            await DispatchAsync();
            await DispatchAsync();

            var sent = Chain.Succeeded.Skip(sentBefore).ToList();
            Assert.Equal(tx.BuyerRefundAddress, Assert.Single(sent).To, ignoreCase: true);
            var after = await ReloadRowAsync(payout.Id);
            Assert.Equal(BlockchainTransactionStatus.FAILED, after.Status);
            await ConfirmAsync();
            Clock.Advance(TimeSpan.FromMinutes(1));
        }
        foreach (var (outcome, count) in outcomes) output.WriteLine($"{network}: {outcome}: {count}");
    }

    /// <summary>Runs one step right before the context first writes a transfer row.</summary>
    private sealed class BeforeRowUpdate(Func<Task> once) : DbCommandInterceptor
    {
        private Func<Task>? _once = once;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE", StringComparison.Ordinal)
                && command.CommandText.Contains("[BlockchainTransactions]", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _once, null) is { } step)
            {
                await step();
            }
            return result;
        }
    }

    /// <summary>The scene's chain, with one step run inside the first status read.</summary>
    private sealed class HookedChain(IBlockchainTransferClient inner, Func<Task> once) : IBlockchainTransferClient
    {
        private Func<Task>? _once = once;

        public Task<TransferBroadcastResult> BroadcastAsync(
            TransferBroadcastRequest request, CancellationToken cancellationToken) =>
            inner.BroadcastAsync(request, cancellationToken);

        public Task<TransferStatusResult> GetStatusAsync(string txHash, CancellationToken cancellationToken) =>
            GetStatusAsync(txHash, null, cancellationToken);

        public async Task<TransferStatusResult> GetStatusAsync(
            string txHash, TransferStatusExpectation? expected, CancellationToken cancellationToken)
        {
            var answer = await inner.GetStatusAsync(txHash, expected, cancellationToken);
            if (Interlocked.Exchange(ref _once, null) is { } step) await step();
            return answer;
        }

        public Task<TransferVerifyResult> VerifyTransferAsync(
            TransferVerifyRequest request, CancellationToken cancellationToken) =>
            inner.VerifyTransferAsync(request, cancellationToken);

        public Task<TransferSearchResult?> SearchTransfersAsync(
            TransferSearchRequest request, CancellationToken cancellationToken) =>
            inner.SearchTransfersAsync(request, cancellationToken);

        public Task<SigningRecordResult?> ReadSigningRecordAsync(
            Guid blockchainTransactionId, string fromAddress, CancellationToken cancellationToken) =>
            inner.ReadSigningRecordAsync(blockchainTransactionId, fromAddress, cancellationToken);
    }
}
