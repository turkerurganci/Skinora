using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.API.Outbox;
using Skinora.Fraud.Application.Account;
using Skinora.Fraud.Application.Flags;
using Skinora.Fraud.Domain.Entities;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Application.UserSuspension;
using Skinora.Platform.Domain.Entities;
using Skinora.Platform.Infrastructure.Reputation;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.PostCancel;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T231 (⚠ PARA) — a party cancels while somebody else touches the same transaction: the
/// cancellation is a deadlock victim, the other party cancels too, or the payment arrives.
/// Everything behind the cancellation is real (outbox, reputation, cooldown, non-delivery
/// sanction, deposit watch, payment webhook, SQL Server); the two sides meet at named
/// points, not by timing.
/// </summary>
public sealed class CancellationRaceTests : PaymentOutcomeScenario
{
    private const string PaymentJob = "payment-job";
    private const string WarningJob = "warning-job";
    private const string Reason = "Eşyayı göndermekten vazgeçtim";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly RecordingJobs _jobs = new();

    /// <summary>How many times the cancellation got as far as its first save.</summary>
    private int _attempts;

    // ------------------------ deadlock victim ------------------------

    /// <summary>
    /// Nobody changed the transaction, so the second attempt cancels it. Event, refund request,
    /// history row, reputation, cooldown, flag and suspension: each exactly once.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Deadlock_Victim_Is_Cancelled_On_The_Second_Attempt_And_Nothing_Happens_Twice(bool snapshot)
    {
        await SetSnapshotReadsAsync(snapshot);
        await ConfigureAsync("cancel_limit_count", "1");
        await ConfigureAsync("cancel_limit_period_hours", "24");
        await ConfigureAsync("cancel_cooldown_hours", "24");
        await ConfigureAsync("non_delivery_flag_count", "1");
        await ConfigureAsync("non_delivery_suspend_count", "2");
        // The seller backed out of a paid transaction once before.
        var earlier = await SeedPaidAsync();
        Assert.Equal(CancelTransactionStatus.Cancelled, (await CancelAsync(Seller, earlier)).Status);
        Assert.Equal(1, await CountFlagsAsync());
        _attempts = 0;
        var tx = await SeedPaidAsync();

        var outcome = await CancelAsVictimAsync(Seller, tx, deadlocks: 1);

        Assert.Equal(2, _attempts);
        Assert.Equal(CancelTransactionStatus.Cancelled, outcome.Status);
        Assert.True(outcome.Body!.PaymentRefunded);
        Assert.Equal(TransactionStatus.CANCELLED_SELLER, (await TransactionAsync(tx)).Status);
        Assert.Equal(1, await CountHistoryAsync(tx, TransactionStatus.CANCELLED_SELLER));
        Assert.Single(await EventsAsync<TransactionCancelledEvent>(tx));
        Assert.Single(await EventsAsync<PostCancelMonitorStartRequestedEvent>(tx));
        Assert.Single(await EventsAsync<PaymentRefundToBuyerRequestedEvent>(tx));
        await DeliverRefundRequestsAsync(tx);
        Assert.Equal(BlockchainTransactionType.BUYER_REFUND, Assert.Single(await RefundsAsync(tx)).Type);

        // The second non-delivery in the window: one suspension, and the earlier flag still stands alone.
        Assert.Equal(1, await CountAuditAsync(AuditAction.USER_BANNED));
        Assert.Equal(1, await CountFlagsAsync());
        await using var ctx = CreateContext();
        var seller = await ctx.Set<User>().AsNoTracking().SingleAsync(u => u.Id == Seller.Id);
        Assert.True(seller.IsSuspended);
        Assert.Equal(0m, seller.SuccessfulTransactionRate);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime.AddHours(24), seller.CooldownExpiresAt);
    }

    /// <summary>
    /// The payment is accepted between the two attempts. Neither party's cancellation goes
    /// through on the old picture: the buyer can no longer cancel, and the seller, who may,
    /// decides again. The seller's new cancellation asks for the refund once.
    /// </summary>
    [Theory]
    [InlineData(CancelledByType.BUYER, false)]
    [InlineData(CancelledByType.BUYER, true)]
    [InlineData(CancelledByType.SELLER, false)]
    [InlineData(CancelledByType.SELLER, true)]
    public async Task A_Payment_Between_Two_Attempts_Stops_The_Cancellation(CancelledByType by, bool snapshot)
    {
        await SetSnapshotReadsAsync(snapshot);
        var deposit = await SeedAwaitingPaymentAsync(customise: WithJobs);
        var tx = deposit.TransactionId;
        var caller = by == CancelledByType.BUYER ? Buyer : Seller;

        var outcome = await CancelAsVictimAsync(
            caller, tx, deadlocks: 1, betweenAttempts: () => PayAsync(deposit, Expected));

        AssertChanged(outcome);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(tx)).Status);
        await AssertNothingOfACancellationAsync(tx);
        Assert.Empty(await RefundsAsync(tx));

        var again = await CancelAsync(caller, tx);

        if (by == CancelledByType.BUYER)
        {
            Assert.Equal(TransactionErrorCodes.PaymentAlreadySent, again.ErrorCode);
            await AssertNothingOfACancellationAsync(tx);
            return;
        }

        Assert.Equal(CancelTransactionStatus.Cancelled, again.Status);
        Assert.Single(await EventsAsync<PaymentRefundToBuyerRequestedEvent>(tx));
        await DeliverRefundRequestsAsync(tx);
        Assert.Equal(50.5m, Assert.Single(await RefundsAsync(tx)).Amount);
    }

    /// <summary>The second attempt asks every question again, not only the one about the status.</summary>
    [Theory]
    [InlineData("suspended", TransactionErrorCodes.AccountSuspended)]
    [InlineData("held", TransactionStateMachine.OnHoldErrorCode)]
    public async Task The_Second_Attempt_Checks_The_Caller_And_The_Hold_Again(string meanwhile, string expected)
    {
        var tx = (await SeedAwaitingPaymentAsync(customise: WithJobs)).TransactionId;

        var outcome = await CancelAsVictimAsync(Seller, tx, deadlocks: 1, betweenAttempts: async () =>
        {
            if (meanwhile == "held")
            {
                await HoldAsync(tx);
                return;
            }

            await using var ctx = CreateContext();
            await ctx.Set<User>().Where(u => u.Id == Seller.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.IsSuspended, true));
        });

        Assert.Equal(expected, outcome.ErrorCode);
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, (await TransactionAsync(tx)).Status);
        await AssertNothingOfACancellationAsync(tx);
        Assert.Empty(_jobs.Deleted);
    }

    /// <summary>Three deadlocks in a row: the database's own error comes out and nothing is written.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Cancellation_That_Keeps_Losing_Gives_Up_And_Leaves_Nothing(bool snapshot)
    {
        await SetSnapshotReadsAsync(snapshot);
        var tx = (await SeedAwaitingPaymentAsync(customise: WithJobs)).TransactionId;

        var error = await Assert.ThrowsAnyAsync<Exception>(
            () => CancelAsVictimAsync(Seller, tx, deadlocks: DeadlockRetry.MaxRetries + 1));

        Assert.True(DeadlockRetry.IsDeadlockVictim(error), error.ToString());
        Assert.Equal(DeadlockRetry.MaxRetries + 1, _attempts);
        await AssertNothingOfACancellationAsync(tx);
        await AssertPaymentWindowStandsAsync(tx);
    }

    // ------------------------ both parties at once ------------------------

    /// <summary>
    /// N1 — both parties cancel a transaction whose deposit address is open. The address is
    /// saved before the transaction, so it is the address that reports the conflict; the loser
    /// is still told that the transaction changed.
    /// </summary>
    [Theory]
    [InlineData(CancelledByType.SELLER)]
    [InlineData(CancelledByType.BUYER)]
    public async Task Both_Parties_Cancel_With_An_Open_Deposit_And_The_Loser_Is_Told_It_Changed(CancelledByType loser)
    {
        var tx = (await SeedAwaitingPaymentAsync(customise: WithJobs)).TransactionId;
        var (losing, winning) = loser == CancelledByType.SELLER ? (Seller, Buyer) : (Buyer, Seller);

        var lost = await CancelAsync(losing, tx, beforeSave: async () =>
            Assert.Equal(CancelTransactionStatus.Cancelled, (await CancelAsync(winning, tx)).Status));

        AssertChanged(lost);
        var won = loser == CancelledByType.SELLER ? TransactionStatus.CANCELLED_BUYER : TransactionStatus.CANCELLED_SELLER;
        Assert.Equal(won, (await TransactionAsync(tx)).Status);
        Assert.Equal(1, await CountHistoryAsync(tx, won));
        Assert.Single(await EventsAsync<TransactionCancelledEvent>(tx));
        Assert.Single(await EventsAsync<PostCancelMonitorStartRequestedEvent>(tx));
        Assert.Equal([PaymentJob, WarningJob], _jobs.Deleted); // the winner's, once
    }

    /// <summary>Only the deposit address moved: that is another conflict, and it is not dressed up as this one.</summary>
    [Fact]
    public async Task A_Conflict_On_The_Deposit_Alone_Stays_An_Error()
    {
        var deposit = await SeedAwaitingPaymentAsync(customise: WithJobs);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => CancelAsync(Seller, deposit.TransactionId, beforeSave: async () =>
        {
            await using var ctx = CreateContext();
            await ctx.Set<PaymentAddress>().Where(p => p.Id == deposit.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.MonitorFromBlock, 7L));
        }));

        await AssertNothingOfACancellationAsync(deposit.TransactionId);
        await AssertPaymentWindowStandsAsync(deposit.TransactionId);
    }

    // ------------------------ the scheduler's jobs (N2) ------------------------

    [Fact]
    public async Task A_Cancellation_That_Loses_Leaves_The_Payment_Jobs_Where_They_Are()
    {
        var tx = (await SeedAwaitingPaymentAsync(customise: WithJobs)).TransactionId;

        var lost = await CancelAsync(Seller, tx, beforeSave: async () =>
        {
            await using var ctx = CreateContext();
            await ctx.Set<Transaction>().Where(t => t.Id == tx)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.UpdatedAt, t => t.UpdatedAt));
        });

        AssertChanged(lost);
        await AssertPaymentWindowStandsAsync(tx);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_Payment_Jobs_Are_Deleted_After_The_Cancellation_Is_Committed(bool snapshot)
    {
        await SetSnapshotReadsAsync(snapshot);
        var tx = (await SeedAwaitingPaymentAsync(customise: WithJobs)).TransactionId;
        var seen = new List<TransactionStatus>();
        // Another connection: it sees the cancellation only once that is committed.
        _jobs.OnDelete = _ =>
        {
            using var ctx = CreateContext();
            ctx.Database.SetCommandTimeout(5);
            seen.Add(ctx.Set<Transaction>().AsNoTracking().Single(t => t.Id == tx).Status);
        };

        Assert.Equal(CancelTransactionStatus.Cancelled, (await CancelAsync(Seller, tx)).Status);

        Assert.Equal([PaymentJob, WarningJob], _jobs.Deleted);
        Assert.Equal([TransactionStatus.CANCELLED_SELLER, TransactionStatus.CANCELLED_SELLER], seen);
        var row = await TransactionAsync(tx);
        Assert.Equal((null, null), (row.PaymentTimeoutJobId, row.TimeoutWarningJobId));
    }

    /// <summary>
    /// The scheduler refuses both deletions. The cancellation stands and is answered as such;
    /// the jobs left behind run at their time, and so does the 30-second scan: all three find
    /// the transaction cancelled and do nothing.
    /// </summary>
    [Fact]
    public async Task Jobs_That_Could_Not_Be_Deleted_Do_Nothing_To_The_Cancelled_Transaction()
    {
        var tx = (await SeedAwaitingPaymentAsync(customise: WithJobs)).TransactionId;
        _jobs.OnDelete = _ => throw new InvalidOperationException("the job storage is away");

        Assert.Equal(CancelTransactionStatus.Cancelled, (await CancelAsync(Seller, tx)).Status);

        Assert.Equal([PaymentJob, WarningJob], _jobs.Deleted); // the second is tried although the first failed
        var cancelled = await TransactionAsync(tx);
        var messages = await CountMessagesAsync();
        await RunWarningAsync(tx);
        Clock.Advance(TimeSpan.FromHours(2)); // past the payment deadline
        await RunPaymentTimeoutAsync(tx);
        await ScanAsync();

        Assert.Equal(TransactionStatus.CANCELLED_SELLER, cancelled.Status);
        Assert.Equal(cancelled.RowVersion, (await TransactionAsync(tx)).RowVersion);
        Assert.Equal(messages, await CountMessagesAsync());
        Assert.Equal(0, await CountHistoryAsync(tx, TransactionStatus.CANCELLED_TIMEOUT));
    }

    /// <summary>
    /// The reason the order matters: the cancellation lost, and the payment job that stayed
    /// ends the payment window on time.
    /// </summary>
    [Fact]
    public async Task The_Payment_Job_Left_By_A_Lost_Cancellation_Still_Ends_The_Window()
    {
        var tx = (await SeedAwaitingPaymentAsync(customise: WithJobs)).TransactionId;
        AssertChanged(await CancelAsync(Buyer, tx, beforeSave: async () =>
        {
            await using var ctx = CreateContext();
            await ctx.Set<Transaction>().Where(t => t.Id == tx)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.UpdatedAt, t => t.UpdatedAt));
        }));
        await AssertPaymentWindowStandsAsync(tx);

        await RunWarningAsync(tx);
        Assert.Single(await EventsAsync<TimeoutWarningEvent>(tx));
        Clock.Advance(TimeSpan.FromHours(2));
        await RunPaymentTimeoutAsync(tx);

        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, (await TransactionAsync(tx)).Status);
    }

    // ------------------------ the two sides ------------------------

    private async Task<CancelTransactionOutcome> CancelAsync(User caller, Guid tx, Func<Task>? beforeSave = null)
    {
        await using var ctx = CreateContext();
        return await Cancellation(ctx, beforeSave: beforeSave)
            .CancelAsync(caller.Id, tx, new CancelTransactionRequest(Reason), CancellationToken.None);
    }

    /// <summary>
    /// The cancellation has saved the transaction and is about to write its caller's reputation.
    /// A rival holds that <c>Users</c> row and now wants the transaction: SQL Server ends the
    /// cancellation, every time, with and without row versions. The rival leaves no change behind.
    /// </summary>
    private async Task<CancelTransactionOutcome> CancelAsVictimAsync(
        User caller, Guid tx, int deadlocks, Func<Task>? betweenAttempts = null)
    {
        var saved = Enumerable.Range(0, deadlocks).Select(_ => new Gate()).ToList();
        var beforeRetry = new BeforeRetry(betweenAttempts);
        var cancellation = Task.Run(async () =>
        {
            await using var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(ConnectionString).AddInterceptors(beforeRetry).Options);
            return await Cancellation(ctx, afterSave: attempt => attempt <= deadlocks ? saved[attempt - 1].PassAsync() : Task.CompletedTask)
                .CancelAsync(caller.Id, tx, new CancelTransactionRequest(Reason), CancellationToken.None);
        });

        foreach (var gate in saved)
        {
            await gate.ReachedAsync(cancellation);
            await using var rival = CreateContext();
            await using var held = await rival.Database.BeginTransactionAsync();
            await rival.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY HIGH");
            await rival.Set<User>().Where(u => u.Id == caller.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, x => x.UpdatedAt));
            gate.Open();
            await AssertWaitsAsync(cancellation);
            await rival.Set<Transaction>().Where(t => t.Id == tx)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.UpdatedAt, t => t.UpdatedAt)).WaitAsync(Limit);
            await held.RollbackAsync();
        }

        var outcome = await cancellation.WaitAsync(Limit);
        Assert.Equal(deadlocks, beforeRetry.Retries);
        return outcome;
    }

    private TransactionCancellationService Cancellation(
        AppDbContext ctx, Func<Task>? beforeSave = null, Func<int, Task>? afterSave = null)
    {
        var outbox = new StoppingOutbox(new OutboxService(ctx), beforeSave);
        var audit = new AuditLogger(ctx, Clock);
        var scheduling = new TimeoutSchedulingService(ctx, _jobs, Clock);
        var flags = new FraudFlagService(
            ctx, audit, outbox, new TransactionLimitsProvider(ctx),
            new TimeoutFreezeService(ctx, _jobs, scheduling, Clock), Clock, NullLogger<FraudFlagService>.Instance);
        return new TransactionCancellationService(
            ctx, outbox, scheduling,
            new StoppingReputation(new ReputationAggregator(ctx), () =>
            {
                _attempts++;
                return afterSave?.Invoke(_attempts) ?? Task.CompletedTask;
            }, ctx),
            new CancelCooldownEvaluator(ctx, new CancelCooldownThresholdsProvider(ctx), Clock),
            new NonDeliveryAbuseEvaluator(
                ctx, new NonDeliveryAbuseThresholdsProvider(ctx), new AccountFlagChecker(ctx),
                new TransactionFraudFlagWriter(flags), new UserSuspensionWriter(audit, outbox),
                Clock, NullLogger<NonDeliveryAbuseEvaluator>.Instance),
            new PostCancelMonitorStarter(ctx, outbox, Contracts, NullLogger<PostCancelMonitorStarter>.Instance),
            Clock);
    }

    private async Task RunWarningAsync(Guid tx)
    {
        await using var ctx = CreateContext();
        await new WarningDispatcher(ctx, new OutboxService(ctx), Clock, NullLogger<WarningDispatcher>.Instance)
            .DispatchWarningAsync(tx);
    }

    private static void WithJobs(Transaction transaction)
    {
        transaction.PaymentTimeoutJobId = PaymentJob;
        transaction.TimeoutWarningJobId = WarningJob;
    }

    /// <summary>A transaction whose payment the real webhook has accepted.</summary>
    private async Task<Guid> SeedPaidAsync()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await PayAsync(deposit, Expected);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
        return deposit.TransactionId;
    }

    // ------------------------ what is left ------------------------

    private static void AssertChanged(CancelTransactionOutcome outcome) => Assert.Equal(
        (CancelTransactionStatus.InvalidStateTransition, "TRANSACTION_CHANGED_CONCURRENTLY"),
        (outcome.Status, outcome.ErrorCode)); // 409

    private async Task AssertNothingOfACancellationAsync(Guid tx)
    {
        Assert.Empty(await EventsAsync<TransactionCancelledEvent>(tx));
        Assert.Empty(await EventsAsync<PostCancelMonitorStartRequestedEvent>(tx));
        Assert.Empty(await EventsAsync<PaymentRefundToBuyerRequestedEvent>(tx));
        await using var ctx = CreateContext();
        Assert.Null((await ctx.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == tx)).CancelledAt);
        Assert.False(await ctx.Set<TransactionHistory>().AnyAsync(h =>
            h.TransactionId == tx
            && (h.NewStatus == TransactionStatus.CANCELLED_SELLER || h.NewStatus == TransactionStatus.CANCELLED_BUYER)));
        Assert.Equal(
            MonitoringStatus.ACTIVE,
            (await ctx.Set<PaymentAddress>().AsNoTracking().SingleAsync(p => p.TransactionId == tx)).MonitoringStatus);
        Assert.All(
            await ctx.Set<User>().AsNoTracking().Where(u => u.Id == Seller.Id || u.Id == Buyer.Id).ToListAsync(),
            u => Assert.Equal((null, null), (u.SuccessfulTransactionRate, u.CooldownExpiresAt)));
    }

    private async Task AssertPaymentWindowStandsAsync(Guid tx)
    {
        Assert.Empty(_jobs.Deleted);
        var row = await TransactionAsync(tx);
        Assert.Equal(
            (TransactionStatus.SELLER_CONFIRMED, PaymentJob, WarningJob),
            (row.Status, row.PaymentTimeoutJobId, row.TimeoutWarningJobId));
    }

    private async Task<int> CountHistoryAsync(Guid tx, TransactionStatus to)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<TransactionHistory>().CountAsync(h => h.TransactionId == tx && h.NewStatus == to);
    }

    private async Task<int> CountMessagesAsync()
    {
        await using var ctx = CreateContext();
        return await ctx.OutboxMessages.CountAsync();
    }

    private async Task<int> CountFlagsAsync()
    {
        await using var ctx = CreateContext();
        return await ctx.Set<FraudFlag>().CountAsync(f => f.UserId == Seller.Id);
    }

    private async Task ConfigureAsync(string key, string value)
    {
        await using var ctx = CreateContext();
        Assert.Equal(1, await ctx.Set<SystemSetting>().Where(s => s.Key == key)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Value, value).SetProperty(s => s.IsConfigured, true)));
    }

    private async Task SetSnapshotReadsAsync(bool on)
    {
        await using var ctx = CreateContext();
        await ctx.Database.ExecuteSqlRawAsync(on
            ? "DECLARE @sql nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(DB_NAME()) + N' SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE'; EXEC (@sql)"
            : "DECLARE @sql nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(DB_NAME()) + N' SET READ_COMMITTED_SNAPSHOT OFF WITH ROLLBACK IMMEDIATE'; EXEC (@sql)");
    }

    // ------------------------ stopping points ------------------------

    /// <summary>Waits until SQL Server itself reports a blocked request, so "it waits" is not a guess about speed.</summary>
    private async Task AssertWaitsAsync(Task task)
    {
        await using var ctx = CreateContext();
        var until = DateTime.UtcNow + Limit;
        while (DateTime.UtcNow < until)
        {
            Assert.False(task.IsCompleted, "finished without waiting for the other side");
            var waiting = await ctx.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.dm_tran_locks WHERE request_status IN ('WAIT', 'CONVERT') AND resource_database_id = DB_ID()")
                .SingleAsync();
            if (waiting > 0) return;
            await Task.Delay(50);
        }

        Assert.Fail("neither finished nor waited");
    }

    private sealed class Gate
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _open.TrySetResult();

        public Task PassAsync()
        {
            _reached.TrySetResult();
            return _open.Task.WaitAsync(Limit);
        }

        public async Task ReachedAsync(Task runner)
        {
            var first = await Task.WhenAny(_reached.Task, runner).WaitAsync(Limit);
            if (first == runner) await runner;
            Assert.True(_reached.Task.IsCompleted, "finished without passing the stopping point");
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> between two attempts of a cancellation: before the first
    /// query outside a database transaction that follows one. Only a deadlock victim gets there.
    /// </summary>
    private sealed class BeforeRetry(Func<Task>? action) : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private bool _due;

        public int Retries { get; private set; }

        public ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            _due = true;
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (_due && command.Transaction is null)
            {
                _due = false;
                Retries++;
                if (action is not null) await action();
            }

            return result;
        }
    }

    /// <summary>The real aggregator; <paramref name="atFirst"/> runs once per attempt, after the transaction is saved.</summary>
    private sealed class StoppingReputation(IReputationAggregator inner, Func<Task> atFirst, AppDbContext ctx) : IReputationAggregator
    {
        private Guid? _seenIn;

        public async Task<ReputationSnapshot> RecomputeAsync(Guid userId, CancellationToken cancellationToken)
        {
            var attempt = ctx.Database.CurrentTransaction!.TransactionId;
            if (_seenIn != attempt)
            {
                _seenIn = attempt;
                await atFirst();
            }

            return await inner.RecomputeAsync(userId, cancellationToken);
        }
    }

    /// <summary>
    /// The real outbox; <paramref name="beforeSave"/> runs once at the deposit watch's message, the
    /// last thing prepared: the transaction and the deposit are read, and nothing is saved yet.
    /// </summary>
    private sealed class StoppingOutbox(IOutboxService inner, Func<Task>? beforeSave) : IOutboxService
    {
        private Func<Task>? _beforeSave = beforeSave;

        public async Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            if (domainEvent is PostCancelMonitorStartRequestedEvent
                && Interlocked.Exchange(ref _beforeSave, null) is { } action)
            {
                await action();
            }

            await inner.PublishAsync(domainEvent, cancellationToken);
        }
    }

    private sealed class RecordingJobs : IBackgroundJobScheduler
    {
        public List<string> Deleted { get; } = [];

        public Action<string>? OnDelete { get; set; }

        public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay) => Guid.NewGuid().ToString("N");

        public string Enqueue<T>(Expression<Action<T>> methodCall) => Guid.NewGuid().ToString("N");

        public bool Delete(string jobId)
        {
            Deleted.Add(jobId);
            OnDelete?.Invoke(jobId);
            return true;
        }

        public void AddOrUpdateRecurring<T>(string jobId, Expression<Action<T>> methodCall, string cronExpression)
        {
        }
    }
}
