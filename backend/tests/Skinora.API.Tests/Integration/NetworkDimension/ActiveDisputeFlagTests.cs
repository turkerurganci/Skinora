using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Moq;
using Skinora.API.Outbox;
using Skinora.API.Services;
using Skinora.API.Services.OutboundApprovals;
using Skinora.Disputes.Application.Admin;
using Skinora.Disputes.Application.AutoCheckers;
using Skinora.Disputes.Application.Disputes;
using Skinora.Disputes.Domain.Entities;
using Skinora.Platform.Application.Audit;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T172t doğrulama turu 1, Bulgu 1 (⚠ PARA) — <see cref="Transaction.HasActiveDispute"/>
/// eşzamanlı itiraz yazımlarından sonra itiraz satırlarıyla çelişmemeli: bayrak
/// yanlış <c>false</c> kalırsa ödeme açık itiraza rağmen gider, yanlış
/// <c>true</c> kalırsa hiç gitmez. İkinci katman: bayrak yanlış olsa da açık
/// itiraz satırı ödemeyi durdurur. Gerçek itiraz, karar, onay ve gönderim servisleri.
/// </summary>
/// <remarks>
/// İlk iki test yeniden üretimin (commit 8fa6ee51) ters çevrilmiş hâlidir:
/// düzeltmeden önce ödeme açık itirazla gidiyor, öteki sırada süresiz bekliyordu.
/// </remarks>
public sealed class ActiveDisputeFlagTests : PayoutRefundScenario
{
    /// <summary>
    /// T172t doğrulama turu 2, Bulgu 2 — alıcı karardan sonra aynı itirazı
    /// yeniden yükseltip satıcının ödemesini her seferinde bekletebiliyordu.
    /// </summary>
    [Theory]
    [InlineData(DisputeResolutionOutcome.SELLER_FAVOR, DisputeStatus.RESOLVED_FOR_SELLER)]
    [InlineData(DisputeResolutionOutcome.BUYER_FAVOR, DisputeStatus.RESOLVED_FOR_BUYER)]
    public async Task A_Ruled_Dispute_Cannot_Be_Escalated_Again(DisputeResolutionOutcome ruling, DisputeStatus ruled)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        var payout = await SeedPayoutAsync(tx);
        var disputeId = await SeedEscalatedDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved, (await RuleAsync(disputeId, ruling)).Status);

        await using (var ctx = CreateContext())
        {
            var outcome = await Disputes(ctx).EscalateAsync(Buyer.Id, tx.Id, disputeId,
                new EscalateDisputeRequest("Karara katılmıyorum, yeniden bakılsın."), CancellationToken.None);
            Assert.Equal(EscalateDisputeStatus.DisputeClosed, outcome.Status);
            Assert.Equal(DisputeErrorCodes.DisputeClosed, outcome.ErrorCode);
        }

        await using (var ctx = CreateContext())
        {
            var dispute = await ctx.Set<Dispute>().AsNoTracking().SingleAsync(d => d.Id == disputeId);
            Assert.Equal(ruled, dispute.Status);
            Assert.Null(dispute.UserDescription);
        }
        Assert.False((await ReloadAsync(tx)).HasActiveDispute);

        // The queued payout leaves on the next run after a seller ruling; after a buyer ruling it stays closed.
        await DispatchAsync();
        if (ruling == DisputeResolutionOutcome.SELLER_FAVOR)
            Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
        else
            Assert.Empty(Chain.Sent);
    }

    // =================================================================
    // The reproduction, turned round
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task A_Dispute_Opened_While_Another_Is_Ruled_On_Does_Not_Leave_The_Flag_Off(BlockchainNetwork network)
    {
        var tx = await SeedDeliveredAsync(network, TransactionStatus.PAYMENT_RECEIVED);
        var first = await SeedEscalatedDisputeAsync(tx, type: DisputeType.DELIVERY);

        // The buyer's second dispute reads Steam; the admin rules on the first meanwhile.
        await using (var ctx = CreateContext())
        {
            var outcome = await Disputes(ctx, duringAutoCheck: async () => Assert.Equal(
                    AdminResolveDisputeStatus.Resolved,
                    (await RuleAsync(first, DisputeResolutionOutcome.SELLER_FAVOR)).Status))
                .OpenAsync(Buyer.Id, tx.Id, new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None);
            Assert.Equal(OpenDisputeStatus.ConcurrentModification, outcome.Status);
            Assert.Equal(DisputeErrorCodes.TransactionChangedConcurrently, outcome.ErrorCode);
        }
        await AssertFlagMatchesRowsAsync(tx, active: 0);

        // The buyer tries again; the delivered transaction's payout waits for the ruling.
        await OpenWrongItemAsync(tx);
        await AssertFlagMatchesRowsAsync(tx, active: 1);
        await MarkDeliveredAsync(tx);
        var payout = await SeedPayoutAsync(tx);
        Assert.Equal(OutboundBlockReason.ACTIVE_DISPUTE, (await ApproveAsync(payout.Id)).BlockReason);
        await DispatchAsync();
        Assert.Empty(Chain.Sent);
    }

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task Two_Seller_Rulings_At_The_Same_Moment_Do_Not_Leave_The_Flag_On(BlockchainNetwork network)
    {
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        var delivery = await SeedEscalatedDisputeAsync(tx, type: DisputeType.DELIVERY);
        var wrongItem = await SeedEscalatedDisputeAsync(tx);

        var outcome = await RuleWhileAsync(delivery,
            async () => await RuleAsync(wrongItem, DisputeResolutionOutcome.SELLER_FAVOR));
        Assert.Equal(AdminResolveDisputeStatus.ConcurrentModification, outcome.Status);
        Assert.Equal(DisputeErrorCodes.TransactionChangedConcurrently, outcome.ErrorCode);
        await AssertFlagMatchesRowsAsync(tx, active: 1);

        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(delivery, DisputeResolutionOutcome.SELLER_FAVOR)).Status);
        await AssertFlagMatchesRowsAsync(tx, active: 0);
        Assert.Null((await ApproveAsync(payout.Id)).Error);
        await DispatchAsync();
        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
    }

    // =================================================================
    // Every other pair of dispute writers
    // =================================================================

    [Fact]
    public async Task A_Ruling_That_Did_Not_See_A_New_Dispute_Is_Refused()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var delivery = await SeedEscalatedDisputeAsync(tx, type: DisputeType.DELIVERY);

        var outcome = await RuleWhileAsync(delivery, () => OpenWrongItemAsync(tx));

        Assert.Equal(AdminResolveDisputeStatus.ConcurrentModification, outcome.Status);
        await AssertFlagMatchesRowsAsync(tx, active: 2);
    }

    [Fact]
    public async Task An_Escalation_Racing_A_Ruling_Is_Refused_And_Can_Be_Repeated()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.PAYMENT_RECEIVED);
        var delivery = await SeedEscalatedDisputeAsync(tx, type: DisputeType.DELIVERY);
        var payment = await SeedOpenPaymentDisputeAsync(tx);
        var request = new EscalateDisputeRequest("Ödemem görünmüyor, lütfen bakın.");
        var outbox = new Mock<IOutboxService>();
        outbox.Setup(o => o.PublishAsync(It.IsAny<IDomainEvent>(), It.IsAny<CancellationToken>()))
            .Returns(async () => await RuleAsync(delivery, DisputeResolutionOutcome.SELLER_FAVOR));

        await using (var ctx = CreateContext())
        {
            var outcome = await new DisputeService(
                    ctx, outbox.Object, Mock.Of<IPaymentDisputeAutoChecker>(), Mock.Of<IDeliveryDisputeAutoChecker>(),
                    Mock.Of<IWrongItemDisputeAutoChecker>(), Clock)
                .EscalateAsync(Buyer.Id, tx.Id, payment, request, CancellationToken.None);
            Assert.Equal(EscalateDisputeStatus.ConcurrentModification, outcome.Status);
            Assert.Equal(DisputeErrorCodes.TransactionChangedConcurrently, outcome.ErrorCode);
        }
        await AssertFlagMatchesRowsAsync(tx, active: 1);

        await using (var ctx = CreateContext())
        {
            Assert.Equal(EscalateDisputeStatus.Escalated,
                (await Disputes(ctx).EscalateAsync(Buyer.Id, tx.Id, payment, request, CancellationToken.None)).Status);
        }
        await AssertFlagMatchesRowsAsync(tx, active: 1);
    }

    /// <summary>The automatic closing (a matching payment hash) of one dispute against the ruling on the other.</summary>
    [Fact]
    public async Task An_Automatic_Closing_Racing_A_Ruling_Is_Refused_And_Can_Be_Repeated()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON, TransactionStatus.PAYMENT_RECEIVED);
        var delivery = await SeedEscalatedDisputeAsync(tx, type: DisputeType.DELIVERY);
        var payment = await SeedOpenPaymentDisputeAsync(tx);
        var request = new SubmitTxHashRequest(Hash(BlockchainNetwork.TRON));

        // The ruling lands after the closing computed the flag.
        var racing = await CloseByHashAsync(async () => await RuleAsync(delivery, DisputeResolutionOutcome.SELLER_FAVOR));
        Assert.Equal(SubmitTxHashStatus.ConcurrentModification, racing.Status);
        Assert.Equal(DisputeErrorCodes.TransactionChangedConcurrently, racing.ErrorCode);
        await AssertFlagMatchesRowsAsync(tx, active: 1);

        Assert.Equal(SubmitTxHashStatus.Processed, (await CloseByHashAsync(() => Task.CompletedTask)).Status);
        await AssertFlagMatchesRowsAsync(tx, active: 0);

        async Task<SubmitTxHashOutcome> CloseByHashAsync(Func<Task> beforeSave)
        {
            await using var ctx = CreateContext();
            var checker = new Mock<IPaymentDisputeAutoChecker>();
            checker.Setup(c => c.CheckWithTxHashAsync(It.IsAny<Transaction>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AutoCheckResult(true, false, "payment.verified", false, false));
            var outbox = new Mock<IOutboxService>();
            outbox.Setup(o => o.PublishAsync(It.IsAny<IDomainEvent>(), It.IsAny<CancellationToken>())).Returns(beforeSave);
            return await new DisputeService(
                    ctx, outbox.Object, checker.Object, Mock.Of<IDeliveryDisputeAutoChecker>(),
                    Mock.Of<IWrongItemDisputeAutoChecker>(), Clock)
                .SubmitTxHashAsync(Buyer.Id, tx.Id, payment, request, CancellationToken.None);
        }
    }

    /// <summary>Real concurrency, many times over: whoever wins, the flag says what the rows say.</summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM, true)]
    [InlineData(BlockchainNetwork.TRON, true)]
    [InlineData(BlockchainNetwork.ETHEREUM, false)]
    [InlineData(BlockchainNetwork.TRON, false)]
    public async Task Two_Dispute_Writers_At_The_Same_Moment_Leave_The_Flag_Right(BlockchainNetwork network, bool twoRulings)
    {
        for (var round = 0; round < 15; round++)
        {
            var tx = await SeedDeliveredAsync(network);
            var delivery = await SeedEscalatedDisputeAsync(tx, type: DisputeType.DELIVERY);
            var wrongItem = twoRulings ? await SeedEscalatedDisputeAsync(tx) : Guid.Empty;
            using var start = new Barrier(2);

            await Task.WhenAll(
                Task.Run(async () =>
                {
                    start.SignalAndWait();
                    await RuleAsync(delivery, DisputeResolutionOutcome.SELLER_FAVOR);
                }),
                Task.Run(async () =>
                {
                    start.SignalAndWait();
                    if (twoRulings)
                    {
                        await RuleAsync(wrongItem, DisputeResolutionOutcome.SELLER_FAVOR);
                        return;
                    }
                    await using var ctx = CreateContext();
                    await Disputes(ctx).OpenAsync(
                        Buyer.Id, tx.Id, new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None);
                }));

            await AssertFlagMatchesRowsAsync(tx);
        }
    }

    // =================================================================
    // Second layer: the dispute row itself
    // =================================================================

    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task An_Open_Dispute_Row_Stops_The_Payout_Even_If_The_Flag_Is_Off(BlockchainNetwork network)
    {
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        Assert.Null((await ApproveAsync(payout.Id)).Error); // onay itirazdan önce verilmiş
        var other = await SeedDeliveredAsync(network);
        var otherPayout = await SeedPayoutAsync(other);
        var disputeId = await SeedEscalatedDisputeAsync(tx, flag: false);
        await SeedEscalatedDisputeAsync(other, flag: false);
        Assert.False((await ReloadAsync(tx)).HasActiveDispute);

        await DispatchAsync();
        Assert.Empty(Chain.Sent);

        // The claim refuses on its own, without the candidate query.
        await using (var ctx = CreateContext())
        {
            var claim = await PayoutRefundExclusivity.ClaimAsync(
                ctx, new ActiveDisputeReader(ctx), payout.Id, tx.Id, BlockchainTransactionType.SELLER_PAYOUT,
                Start.UtcDateTime, CancellationToken.None);
            Assert.False(claim.Granted);
            Assert.Equal(OutboundBlockReason.ACTIVE_DISPUTE, claim.Block);
        }
        Assert.Null((await ReloadRowAsync(payout.Id)).DispatchStartedAt);

        // The approval and its list say so.
        Assert.Equal(OutboundBlockReason.ACTIVE_DISPUTE, (await ApproveAsync(otherPayout.Id)).BlockReason);
        await using (var ctx = CreateContext())
        {
            var listed = Assert.Single((await Approvals(ctx).ListPendingAsync(CancellationToken.None)).Rows);
            Assert.Equal((otherPayout.Id, OutboundBlockReason.ACTIVE_DISPUTE), (listed.BlockchainTransactionId, listed.BlockReason));
        }

        // The ruling still ends the wait.
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.SELLER_FAVOR)).Status);
        await DispatchAsync();
        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
    }

    /// <summary>
    /// A dispute writer saves the dispute row first and needs the transaction
    /// row next. The claim holds the transaction row, so it must not wait for
    /// the dispute row: that would be a deadlock.
    /// </summary>
    [Fact]
    public async Task The_Claim_Does_Not_Wait_For_A_Dispute_Row_That_Is_Being_Written()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx);
        var disputeId = await SeedEscalatedDisputeAsync(tx, flag: false);

        await using var writer = CreateContext();
        await using var dbTx = await writer.Database.BeginTransactionAsync();
        await writer.Set<Dispute>().Where(d => d.Id == disputeId)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.AdminNote, "yazılıyor"));

        var claim = Task.Run(async () =>
        {
            await using var ctx = CreateContext();
            return await PayoutRefundExclusivity.ClaimAsync(
                ctx, new ActiveDisputeReader(ctx), payout.Id, tx.Id, BlockchainTransactionType.SELLER_PAYOUT,
                Start.UtcDateTime, CancellationToken.None);
        });
        var finished = await Task.WhenAny(claim, Task.Delay(TimeSpan.FromSeconds(10)));
        await dbTx.RollbackAsync(); // lets a waiting claim end before the assertion

        Assert.Same(claim, finished);
        Assert.Equal(OutboundBlockReason.ACTIVE_DISPUTE, (await claim).Block);
    }

    /// <summary>A dispute that is inserted but not committed holds the payout; undone, it no longer does.</summary>
    [Theory]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    [InlineData(BlockchainNetwork.TRON)]
    public async Task An_Uncommitted_New_Dispute_Holds_The_Payout_Until_It_Is_Rolled_Back(BlockchainNetwork network)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);

        await using var writer = CreateContext();
        await using var dbTx = await writer.Database.BeginTransactionAsync();
        writer.Set<Dispute>().Add(new Dispute
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            OpenedByUserId = Buyer.Id,
            Type = DisputeType.WRONG_ITEM,
            Status = DisputeStatus.OPEN,
            CreatedAt = Start.UtcDateTime,
            UpdatedAt = Start.UtcDateTime,
        });
        await writer.SaveChangesAsync();

        var asked = Task.Run(async () =>
        {
            await DispatchAsync();
            await using var ctx = CreateContext();
            return await PayoutRefundExclusivity.ClaimAsync(
                ctx, new ActiveDisputeReader(ctx), payout.Id, tx.Id, BlockchainTransactionType.SELLER_PAYOUT,
                Start.UtcDateTime, CancellationToken.None);
        });
        var finished = await Task.WhenAny(asked, Task.Delay(TimeSpan.FromSeconds(10)));
        // A caller that wrote the dispute itself sees it too, before its commit.
        var seenByWriter = finished == asked
            ? await new ActiveDisputeReader(writer).FindDisputedAsync([tx.Id], CancellationToken.None)
            : new HashSet<Guid>();
        await dbTx.RollbackAsync(); // lets a waiting claim end before the assertion

        Assert.Same(asked, finished);
        Assert.Equal(OutboundBlockReason.ACTIVE_DISPUTE, (await asked).Block);
        Assert.Equal([tx.Id], seenByWriter);
        Assert.Empty(Chain.Sent);

        await DispatchAsync();
        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
    }

    /// <summary>
    /// <see cref="DisputeService"/> wrote its dispute row, then waits for the
    /// transaction row held by the claim; the claim still gets its answer.
    /// </summary>
    [Fact]
    public async Task A_Dispute_Writer_Waiting_For_The_Claim_Does_Not_Lock_It_Up()
    {
        var tx = await SeedDeliveredAsync(BlockchainNetwork.ETHEREUM);
        var payout = await SeedPayoutAsync(tx);
        var writerReadTransaction = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var claimHoldsTransaction = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var opening = Task.Run(async () =>
        {
            await using var ctx = CreateContext();
            return await Disputes(ctx, duringAutoCheck: async () =>
                {
                    writerReadTransaction.SetResult();
                    await claimHoldsTransaction.Task;
                })
                .OpenAsync(Buyer.Id, tx.Id, new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None);
        });
        await writerReadTransaction.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await using var claimCtx = CreateContext();
        var reader = new HookedDisputeReader(new ActiveDisputeReader(claimCtx), async () =>
        {
            claimHoldsTransaction.SetResult();
            await WaitForBlockedSessionAsync();
        });
        var claim = await PayoutRefundExclusivity.ClaimAsync(
                claimCtx, reader, payout.Id, tx.Id, BlockchainTransactionType.SELLER_PAYOUT,
                Start.UtcDateTime, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(OutboundBlockReason.ACTIVE_DISPUTE, claim.Block);
        Assert.Equal(OpenDisputeStatus.Opened, (await opening.WaitAsync(TimeSpan.FromSeconds(30))).Status);
        await AssertFlagMatchesRowsAsync(tx, active: 1);
        Assert.Null((await ReloadRowAsync(payout.Id)).DispatchStartedAt);
    }

    /// <summary>
    /// SQL Server keeps the isolation level on a pooled connection. With a pool
    /// of one, the caller's next query is certain to reuse what the reader gave back.
    /// </summary>
    [Fact]
    public async Task Reading_Disputes_Leaves_The_Callers_Connections_Read_Committed()
    {
        const int readCommitted = 2; // sys.dm_exec_sessions.transaction_isolation_level
        var tx = await SeedDeliveredAsync(BlockchainNetwork.TRON);
        await SeedEscalatedDisputeAsync(tx);
        var onePooledConnection = new SqlConnectionStringBuilder(ConnectionString) { MaxPoolSize = 1, ConnectTimeout = 5 };
        await using var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(onePooledConnection.ConnectionString).Options);
        var reader = new ActiveDisputeReader(ctx);

        Assert.Equal([tx.Id], await reader.FindDisputedAsync([tx.Id], CancellationToken.None));
        Assert.Equal(readCommitted, await ReadIsolationLevelAsync(ctx));

        // The caller holds its only connection: the reader must not need it.
        await using (var dbTx = await ctx.Database.BeginTransactionAsync())
        {
            Assert.Equal([tx.Id], await reader.FindDisputedAsync([tx.Id], CancellationToken.None));
            Assert.Equal(readCommitted, await ReadIsolationLevelAsync(ctx));
        }
        Assert.Equal(readCommitted, await ReadIsolationLevelAsync(ctx));
    }

    // ---------------- steps ----------------

    private static Task<int> ReadIsolationLevelAsync(AppDbContext ctx) =>
        ctx.Database.SqlQueryRaw<int>(
            "SELECT CAST(transaction_isolation_level AS int) AS [Value] FROM sys.dm_exec_sessions WHERE session_id = @@SPID")
            .SingleAsync();

    /// <summary>Returns once a session of this test's database waits for another one's lock.</summary>
    private async Task WaitForBlockedSessionAsync()
    {
        await using var ctx = CreateContext();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var blocked = await ctx.Database.SqlQueryRaw<int>(
                "SELECT COUNT(*) AS [Value] FROM sys.dm_exec_requests WHERE blocking_session_id <> 0 AND database_id = DB_ID()")
                .SingleAsync();
            if (blocked > 0) return;
            await Task.Delay(50);
        }
        Assert.Fail("The dispute writer never waited for the transaction row.");
    }

    /// <summary>Runs <paramref name="beforeRead"/> when the claim, already holding the transaction row, asks for disputes.</summary>
    private sealed class HookedDisputeReader(IActiveDisputeReader inner, Func<Task> beforeRead) : IActiveDisputeReader
    {
        public async Task<IReadOnlySet<Guid>> FindDisputedAsync(
            IReadOnlyCollection<Guid> transactionIds, CancellationToken cancellationToken)
        {
            await beforeRead();
            return await inner.FindDisputedAsync(transactionIds, cancellationToken);
        }
    }

    /// <summary>A seller-favour ruling with <paramref name="meanwhile"/> running after its reads and before its save.</summary>
    private async Task<AdminResolveDisputeOutcome> RuleWhileAsync(Guid disputeId, Func<Task> meanwhile)
    {
        await using var ctx = CreateContext();
        var outbox = new Mock<IOutboxService>();
        outbox.Setup(o => o.PublishAsync(It.IsAny<IDomainEvent>(), It.IsAny<CancellationToken>())).Returns(meanwhile);
        return await new AdminDisputeService(ctx, outbox.Object, new AuditLogger(ctx, Clock), Clock).ResolveAsync(
            Admin.Id, disputeId,
            new AdminResolveDisputeRequest(DisputeResolutionOutcome.SELLER_FAVOR, "Yönetici notu.", null),
            null, CancellationToken.None);
    }

    private async Task OpenWrongItemAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        var outcome = await Disputes(ctx).OpenAsync(
            Buyer.Id, tx.Id, new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None);
        Assert.Equal(OpenDisputeStatus.Opened, outcome.Status);
    }

    private async Task<Guid> SeedOpenPaymentDisputeAsync(Transaction tx)
    {
        var id = await SeedEscalatedDisputeAsync(tx, type: DisputeType.PAYMENT);
        await using var ctx = CreateContext();
        await ctx.Set<Dispute>().Where(d => d.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, DisputeStatus.OPEN));
        return id;
    }

    private async Task MarkDeliveredAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        await ctx.Set<Transaction>().Where(t => t.Id == tx.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, TransactionStatus.ITEM_DELIVERED));
    }

    private async Task AssertFlagMatchesRowsAsync(Transaction tx, int? active = null)
    {
        await using var ctx = CreateContext();
        var rows = await ctx.Set<Dispute>().CountAsync(d => d.TransactionId == tx.Id
            && (d.Status == DisputeStatus.OPEN || d.Status == DisputeStatus.ESCALATED));
        if (active is { } expected) Assert.Equal(expected, rows);
        Assert.Equal(rows > 0, (await ReloadAsync(tx)).HasActiveDispute);
    }
}
