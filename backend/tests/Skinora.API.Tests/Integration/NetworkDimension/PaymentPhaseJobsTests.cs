using System.Data.Common;
using System.Linq.Expressions;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.API.Outbox;
using Skinora.API.Tests.Integration.JobChains;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T232 (⚠ PARA) — the two jobs of the payment phase (timeout and warning) end with it, and the
/// seller's delivery warning goes out once, at its own time. The jobs are real: written by the
/// real scheduling service into Hangfire's SQL Server storage and run by a real Hangfire server.
/// Delays count in real time and never come due here; a test runs a job that is still waiting.
/// </summary>
public sealed class PaymentPhaseJobsTests : PaymentOutcomeScenario
{
    private const int DeliveryMinutes = 1440;

    /// <summary>0.75 (the seeded ratio) of the delivery window.</summary>
    private static readonly TimeSpan DeliveryWarningDue = TimeSpan.FromMinutes(1080);

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private JobChainHost _host = null!;
    private HookedJobs _jobs = null!;

    protected override IWarningDispatcher Warnings(AppDbContext ctx) =>
        new WarningDispatcher(ctx, new OutboxService(ctx), Clock, NullLogger<WarningDispatcher>.Instance);

    // ------------------------ the payment is accepted ------------------------

    /// <summary>Exact, too much, and the full amount after one that was too small; reported by the webhook or found by the scan.</summary>
    [Theory]
    [InlineData("exact", false)]
    [InlineData("exact", true)]
    [InlineData("over", false)]
    [InlineData("over", true)]
    [InlineData("afterUnderpayment", false)]
    [InlineData("afterUnderpayment", true)]
    public async Task An_Accepted_Payment_Deletes_Both_Jobs_And_The_Seller_Is_Warned_Once_On_Time(string amount, bool foundByScan)
    {
        await using var host = await StartJobsAsync();
        var (deposit, timeout, warning) = await SeedWithJobsAsync();
        if (amount == "afterUnderpayment")
        {
            await PayAsync(deposit, 20m);
            Assert.Equal(["Scheduled", "Scheduled"], States(timeout, warning)); // still waiting for the payment
        }

        await AcceptAsync(deposit, amount == "over" ? 60m : Expected, foundByScan);

        Assert.Equal(["Deleted", "Deleted"], States(timeout, warning));
        var paid = await TransactionAsync(deposit.TransactionId);
        Assert.Equal((null, null, null), (paid.PaymentTimeoutJobId, paid.TimeoutWarningJobId, paid.TimeoutWarningSentAt));
        await AssertOnlyTheDueDeliveryWarningAsync(deposit.TransactionId);
    }

    /// <summary>
    /// The second barrier: the job is still there after the payment because the scheduler refused
    /// to delete it, or because no row ever knew it (the commit that would have named it failed).
    /// Both leftovers end quietly and the due warning still goes.
    /// </summary>
    [Theory]
    [InlineData("deletionRefused")]
    [InlineData("unknownToTheRow")]
    public async Task A_Job_That_Outlives_The_Payment_Ends_Quietly_And_The_Due_Warning_Still_Goes(string leftBy)
    {
        await using var host = await StartJobsAsync();
        var (deposit, timeout, warning) = await SeedWithJobsAsync();
        if (leftBy == "unknownToTheRow")
        {
            var id = deposit.TransactionId;
            warning = _jobs.Schedule<IWarningDispatcher>(x => x.DispatchWarningAsync(id), TimeSpan.FromHours(1));
            timeout = _jobs.Schedule<ITimeoutExecutor>(x => x.ExecutePaymentTimeoutAsync(id), TimeSpan.FromHours(1));
        }
        else
        {
            _jobs.OnDelete = _ => throw new InvalidOperationException("the job storage is away");
        }

        var payment = await AcceptAsync(deposit, Expected, foundByScan: false);

        Assert.Equal(["Scheduled", "Scheduled"], States(timeout, warning));
        var paid = await TransactionAsync(deposit.TransactionId);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, paid.Status);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime.AddMinutes(DeliveryMinutes), paid.DeliveryDeadline!.Value, TimeSpan.FromSeconds(5));
        Assert.Equal((PaymentOutcome.ACCEPTED, 0), ((await ReloadRowAsync(payment)).PaymentOutcome!.Value, (await ReloadRowAsync(payment)).RetryCount));
        Assert.Single(await EventsAsync<PaymentReceivedEvent>(deposit.TransactionId));
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
        if (leftBy == "deletionRefused") Assert.Equal(2, _jobs.Deletions.Count); // the second is tried although the first failed

        Clock.Advance(TimeSpan.FromMinutes(40));
        await RunAsync<IWarningDispatcher>(warning);
        Assert.Empty(await EventsAsync<TimeoutWarningEvent>(deposit.TransactionId));
        Assert.Null((await TransactionAsync(deposit.TransactionId)).TimeoutWarningSentAt);
        Clock.Advance(TimeSpan.FromHours(1)); // past the payment deadline
        await RunAsync<ITimeoutExecutor>(timeout);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);

        await AssertOnlyTheDueDeliveryWarningAsync(deposit.TransactionId);
    }

    /// <summary>
    /// The payment is decided but not written: the save fails, or the commit does. The jobs still
    /// guard the payment window. The scan accepts the payment later; only then are they deleted.
    /// </summary>
    [Theory]
    [InlineData("save")]
    [InlineData("commit")]
    public async Task A_Payment_That_Could_Not_Be_Written_Leaves_Both_Jobs_Until_It_Is(string failsAt)
    {
        await using var host = await StartJobsAsync();
        var (deposit, timeout, warning) = await SeedWithJobsAsync();
        var payment = await SeedUndecidedAsync(deposit, Expected);

        await using (var ctx = ContextWith(new WriteHook(failsAt, () => throw new IOException("the connection is gone"))))
            await Assert.ThrowsAnyAsync<Exception>(() => Step(ctx).ProcessTransactionAsync(deposit.TransactionId, "t232", CancellationToken.None));

        Assert.Equal(["Scheduled", "Scheduled"], States(timeout, warning));
        Assert.Empty(_jobs.Deletions);
        await AssertWindowStandsAsync(deposit.TransactionId, timeout, warning);
        Assert.Null(await OutcomeAsync(payment));

        await ScanAsync();

        Assert.Equal(PaymentOutcome.ACCEPTED, await OutcomeAsync(payment));
        Assert.Equal(["Deleted", "Deleted"], States(timeout, warning));
    }

    /// <summary>
    /// The step is a deadlock's victim on its first attempt and accepts the payment on the second,
    /// in the same run. The jobs are deleted once, after the attempt that was written.
    /// </summary>
    [Fact]
    public async Task A_Repeated_Attempt_Deletes_The_Jobs_Once_After_The_One_That_Was_Written()
    {
        await using var host = await StartJobsAsync();
        var (deposit, timeout, warning) = await SeedWithJobsAsync();
        var payment = await SeedUndecidedAsync(deposit, Expected);
        var seen = WatchStatusAtDeletion(deposit.TransactionId);
        Task rival = Task.CompletedTask;
        // The step holds the transaction's row and is about to write the payment's. The rival
        // holds that one and, once the step waits for it, asks for the transaction.
        var hook = new WriteHook("save", async () =>
        {
            var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rival = Task.Run(async () =>
            {
                await using var other = CreateContext();
                await using var dbTx = await other.Database.BeginTransactionAsync();
                await other.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY HIGH");
                await other.Set<BlockchainTransaction>().Where(b => b.Id == payment)
                    .ExecuteUpdateAsync(u => u.SetProperty(b => b.RetryCount, b => b.RetryCount));
                held.SetResult();
                await WaitUntilBlockedAsync();
                await other.Set<Transaction>().Where(t => t.Id == deposit.TransactionId)
                    .ExecuteUpdateAsync(u => u.SetProperty(t => t.UpdatedAt, t => t.UpdatedAt));
                await dbTx.RollbackAsync();
            });
            await held.Task.WaitAsync(Limit);
        });

        PaymentOutcomeRun run;
        await using (var ctx = ContextWith(hook))
            run = await Step(ctx).ProcessTransactionAsync(deposit.TransactionId, "t232", CancellationToken.None).WaitAsync(Limit);
        await rival.WaitAsync(Limit);

        Assert.Equal(new PaymentOutcomeRun(1, 0), run);
        Assert.Equal(2, hook.Saves); // the lost one and the written one
        Assert.Equal([timeout, warning], _jobs.Deletions);
        Assert.Equal([TransactionStatus.PAYMENT_RECEIVED, TransactionStatus.PAYMENT_RECEIVED], seen);
        Assert.Equal(1, await CountHistoryAsync(deposit.TransactionId, TransactionStatus.PAYMENT_RECEIVED));
    }

    /// <summary>Another connection sees the payment before the first job is deleted.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_Jobs_Are_Deleted_After_The_Payment_Is_Committed(bool foundByScan)
    {
        await using var host = await StartJobsAsync();
        var (deposit, timeout, warning) = await SeedWithJobsAsync();
        var seen = WatchStatusAtDeletion(deposit.TransactionId);

        await AcceptAsync(deposit, Expected, foundByScan);

        Assert.Equal([timeout, warning], _jobs.Deletions);
        Assert.Equal([TransactionStatus.PAYMENT_RECEIVED, TransactionStatus.PAYMENT_RECEIVED], seen);
    }

    /// <summary>The payment phase keeps its own warning: the job reaches the buyer, and the seller's comes later, on its own.</summary>
    [Fact]
    public async Task The_Payment_Warning_Goes_To_The_Buyer_And_Does_Not_Use_Up_The_Sellers()
    {
        await using var host = await StartJobsAsync();
        var (deposit, timeout, warning) = await SeedWithJobsAsync();
        Assert.Equal(45, Delay(warning).TotalMinutes, 0.1); // 0.75 of an hour
        Clock.Advance(TimeSpan.FromMinutes(45));

        await RunAsync<IWarningDispatcher>(warning);

        var toBuyer = Assert.Single(await EventsAsync<TimeoutWarningEvent>(deposit.TransactionId));
        Assert.Equal((Buyer.Id, 15), (toBuyer.RecipientUserId, toBuyer.RemainingMinutes));
        Assert.NotNull((await TransactionAsync(deposit.TransactionId)).TimeoutWarningSentAt);

        await AcceptAsync(deposit, Expected, foundByScan: false);

        Assert.Equal("Deleted", Assert.Single(States(timeout)));
        Assert.Null((await TransactionAsync(deposit.TransactionId)).TimeoutWarningSentAt);
        await AssertOnlyTheDueDeliveryWarningAsync(deposit.TransactionId, earlierWarnings: 1);
    }

    /// <summary>
    /// What a job waiting in the storage since before T232 says, letter for letter. The name of the
    /// interface, the method and its one argument are a contract with those rows.
    /// </summary>
    [Fact]
    public async Task A_Warning_Job_Written_Before_This_Version_Still_Runs()
    {
        await using var host = await StartJobsAsync();
        var (deposit, _, warning) = await SeedWithJobsAsync();
        await using (var ctx = CreateContext())
        {
            Assert.Equal(1, await ctx.Database.ExecuteSqlRawAsync(
                "UPDATE [HangFire].[Job] SET InvocationData = {0}, Arguments = {1} WHERE Id = {2}",
                """{"t":"Skinora.Transactions.Application.Timeouts.IWarningDispatcher, Skinora.Transactions","m":"DispatchWarningAsync","p":["System.Guid, mscorlib"]}""",
                $"""["\"{deposit.TransactionId:D}\""]""",
                long.Parse(warning)));
        }

        await RunAsync<IWarningDispatcher>(warning);

        Assert.Equal(Buyer.Id, Assert.Single(await EventsAsync<TimeoutWarningEvent>(deposit.TransactionId)).RecipientUserId);
    }

    // ------------------------ an admin cancels ------------------------

    /// <summary>Directly, and out of a hold whose row still names two jobs.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_Admin_Cancel_Deletes_Both_Jobs_After_It_Is_Committed(bool outOfHold)
    {
        await using var host = await StartJobsAsync();
        var (tx, timeout, warning) = await SeedForAdminAsync(outOfHold);
        var seen = WatchStatusAtDeletion(tx);

        Assert.Equal("done", await AdminEndsAsync(CreateContext(), tx, outOfHold));

        Assert.Equal([timeout, warning], _jobs.Deletions);
        Assert.Equal([TransactionStatus.CANCELLED_ADMIN, TransactionStatus.CANCELLED_ADMIN], seen);
        Assert.Equal(["Deleted", "Deleted"], States(timeout, warning));
        var row = await TransactionAsync(tx);
        Assert.Equal((null, null), (row.PaymentTimeoutJobId, row.TimeoutWarningJobId));
    }

    /// <summary>Somebody else writes the transaction first: the cancel is refused and the jobs go on guarding the window.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_Admin_Cancel_That_Loses_Leaves_Both_Jobs(bool outOfHold)
    {
        await using var host = await StartJobsAsync();
        var (tx, timeout, warning) = await SeedForAdminAsync(outOfHold);
        var hook = new WriteHook("save", async () =>
        {
            await using var other = CreateContext();
            await other.Set<Transaction>().Where(t => t.Id == tx)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.UpdatedAt, t => t.UpdatedAt));
        });

        Assert.Equal("TRANSACTION_CHANGED_CONCURRENTLY", await AdminEndsAsync(ContextWith(hook), tx, outOfHold));

        Assert.Empty(_jobs.Deletions);
        Assert.Equal(["Scheduled", "Scheduled"], States(timeout, warning));
        await AssertWindowStandsAsync(tx, timeout, warning);
        Assert.Empty(await EventsAsync<TransactionCancelledEvent>(tx));
    }

    /// <summary>The scheduler refuses both deletions: the cancel stands, and the jobs left behind find it and do nothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Jobs_That_Outlive_An_Admin_Cancel_Do_Nothing(bool outOfHold)
    {
        await using var host = await StartJobsAsync();
        var (tx, timeout, warning) = await SeedForAdminAsync(outOfHold);
        _jobs.OnDelete = _ => throw new InvalidOperationException("the job storage is away");

        Assert.Equal("done", await AdminEndsAsync(CreateContext(), tx, outOfHold));

        Assert.Equal([timeout, warning], _jobs.Deletions);
        var cancelled = await TransactionAsync(tx);
        Clock.Advance(TimeSpan.FromMinutes(40));
        await RunAsync<IWarningDispatcher>(warning);
        Clock.Advance(TimeSpan.FromHours(1));
        await RunAsync<ITimeoutExecutor>(timeout);
        Assert.Equal(TransactionStatus.CANCELLED_ADMIN, cancelled.Status);
        Assert.Equal(cancelled.RowVersion, (await TransactionAsync(tx)).RowVersion);
        Assert.Empty(await EventsAsync<TimeoutWarningEvent>(tx));
        Assert.Single(await EventsAsync<TransactionCancelledEvent>(tx));
    }

    // ------------------------ the stage ------------------------

    /// <summary>A Hangfire server on the test's database that runs the real timeout and the real warning.</summary>
    private async Task<JobChainHost> StartJobsAsync()
    {
        _host = new JobChainHost(ConnectionString, configure: s =>
        {
            s.AddScoped<ITimeoutExecutor>(sp => Timeouts(sp.GetRequiredService<AppDbContext>()));
            s.AddScoped(sp => Warnings(sp.GetRequiredService<AppDbContext>()));
        });
        await _host.StartAsync(withKeeper: false, withHooks: false);
        _jobs = new HookedJobs(_host.Services.GetRequiredService<IBackgroundJobScheduler>());
        Jobs = _jobs;
        await using var ctx = CreateContext();
        Assert.Equal(1, await ctx.Set<SystemSetting>().Where(s => s.Key == TimeoutSchedulingService.DeliveryTimeoutKey)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Value, $"{DeliveryMinutes}").SetProperty(s => s.IsConfigured, true)));
        return _host;
    }

    /// <summary>One hour to pay, with the two jobs the seller's confirmation schedules.</summary>
    private async Task<(PaymentAddress Deposit, string Timeout, string Warning)> SeedWithJobsAsync()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        await using var ctx = CreateContext();
        var ids = await Scheduling(ctx).SchedulePaymentTimeoutAsync(deposit.TransactionId, CancellationToken.None);
        await ctx.SaveChangesAsync();
        return (deposit, ids.PaymentTimeoutJobId, ids.TimeoutWarningJobId!);
    }

    private async Task<(Guid Tx, string Timeout, string Warning)> SeedForAdminAsync(bool outOfHold)
    {
        var (deposit, timeout, warning) = await SeedWithJobsAsync();
        var tx = deposit.TransactionId;
        if (!outOfHold) return (tx, timeout, warning);

        // The hold deletes the window's jobs itself; the cancel must cope with a row that names some.
        await HoldAsync(tx);
        Assert.Equal(["Deleted", "Deleted"], States(timeout, warning));
        timeout = _jobs.Schedule<ITimeoutExecutor>(x => x.ExecutePaymentTimeoutAsync(tx), TimeSpan.FromHours(1));
        warning = _jobs.Schedule<IWarningDispatcher>(x => x.DispatchWarningAsync(tx), TimeSpan.FromHours(1));
        await using var ctx = CreateContext();
        await ctx.Set<Transaction>().Where(t => t.Id == tx).ExecuteUpdateAsync(u => u
            .SetProperty(t => t.PaymentTimeoutJobId, timeout).SetProperty(t => t.TimeoutWarningJobId, warning));
        _jobs.Deletions.Clear();
        return (tx, timeout, warning);
    }

    /// <summary>The webhook reports the payment, or the webhook's step never ran and the periodic scan finds it.</summary>
    private async Task<Guid> AcceptAsync(PaymentAddress deposit, decimal amount, bool foundByScan)
    {
        Guid payment;
        if (foundByScan)
        {
            payment = await SeedUndecidedAsync(deposit, amount);
            await ScanAsync();
        }
        else
        {
            payment = await PayAsync(deposit, amount);
        }

        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
        // The state machine stamps the payment with the real clock; the window is measured on the test's.
        await using var ctx = CreateContext();
        await ctx.Set<Transaction>().Where(t => t.Id == deposit.TransactionId)
            .ExecuteUpdateAsync(u => u.SetProperty(
                t => t.PaymentReceivedAt, t => t.DeliveryDeadline!.Value.AddMinutes(-DeliveryMinutes)));
        return payment;
    }

    /// <summary>The admin's cancel, or the release of the hold with CANCEL; "done" or the refusal's code.</summary>
    private async Task<string?> AdminEndsAsync(AppDbContext context, Guid tx, bool outOfHold)
    {
        await using var ctx = context;
        if (!outOfHold)
        {
            var cancel = await Admins(ctx).CancelAsync(
                Admin.Id, tx, new AdminCancelTransactionRequest("Yönetici iptali denemesi."), null, CancellationToken.None);
            return cancel.Status == AdminCancelTransactionStatus.Cancelled ? "done" : cancel.ErrorCode;
        }

        var release = await Admins(ctx).ReleaseEmergencyHoldAsync(
            Admin.Id, tx, new ReleaseEmergencyHoldRequest(EmergencyHoldReleaseAction.CANCEL, "İnceleme bitti."), null, CancellationToken.None);
        return release.Status == ReleaseEmergencyHoldStatus.Released ? "done" : release.ErrorCode;
    }

    /// <summary>
    /// Nothing until 0.75 of the delivery window has passed, then one warning to the seller, and no
    /// second one however often the scan runs.
    /// </summary>
    private async Task AssertOnlyTheDueDeliveryWarningAsync(Guid tx, int earlierWarnings = 0)
    {
        var opened = (await TransactionAsync(tx)).PaymentReceivedAt!.Value;
        await ScanAsync();
        AdvanceTo(opened + DeliveryWarningDue - TimeSpan.FromMinutes(1));
        await ScanAsync();
        Assert.Equal(earlierWarnings, (await EventsAsync<TimeoutWarningEvent>(tx)).Count);

        AdvanceTo(opened + DeliveryWarningDue);
        await ScanAsync();
        await ScanAsync();
        AdvanceTo(opened.AddMinutes(DeliveryMinutes - 1));
        await ScanAsync();

        var warnings = await EventsAsync<TimeoutWarningEvent>(tx);
        Assert.Equal(earlierWarnings + 1, warnings.Count);
        Assert.Equal((Seller.Id, 360), (warnings[^1].RecipientUserId, warnings[^1].RemainingMinutes));
    }

    private void AdvanceTo(DateTime utc)
    {
        Clock.SetUtcNow(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)));
    }

    private async Task AssertWindowStandsAsync(Guid tx, string timeout, string warning)
    {
        var row = await TransactionAsync(tx);
        Assert.Equal(
            (TransactionStatus.SELLER_CONFIRMED, timeout, warning),
            (row.Status, row.PaymentTimeoutJobId, row.TimeoutWarningJobId));
    }

    private async Task<int> CountHistoryAsync(Guid tx, TransactionStatus to)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<TransactionHistory>().CountAsync(h => h.TransactionId == tx && h.NewStatus == to);
    }

    // ------------------------ the jobs ------------------------

    private string?[] States(params string[] jobIds)
    {
        using var connection = _host.Storage.GetConnection();
        return [.. jobIds.Select(id => connection.GetStateData(id)?.Name)];
    }

    private TimeSpan Delay(string jobId)
    {
        using var connection = _host.Storage.GetConnection();
        var data = connection.GetStateData(jobId).Data;
        return Hangfire.Common.JobHelper.DeserializeDateTime(data["EnqueueAt"])
            - Hangfire.Common.JobHelper.DeserializeDateTime(data["ScheduledAt"]);
    }

    /// <summary>Its time has come: the waiting job goes to the server, which must finish it without an error.</summary>
    private async Task RunAsync<T>(string jobId)
    {
        Assert.True(_host.Client.ChangeState(jobId, new EnqueuedState(), ScheduledState.StateName), $"{typeof(T).Name} was not waiting");
        await JobChainHost.WaitUntilAsync(
            () => Task.FromResult(States(jobId)[0] is "Succeeded" or "Failed"), Limit, $"{typeof(T).Name} did not end");
        Assert.Equal("Succeeded", Assert.Single(States(jobId)));
    }

    /// <summary>The status another connection reads at each deletion; waiting for a lock counts as not committed.</summary>
    private List<TransactionStatus> WatchStatusAtDeletion(Guid tx)
    {
        var seen = new List<TransactionStatus>();
        _jobs.OnDelete = _ =>
        {
            using var ctx = CreateContext();
            ctx.Database.SetCommandTimeout(5);
            seen.Add(ctx.Set<Transaction>().AsNoTracking().Single(t => t.Id == tx).Status);
        };
        return seen;
    }

    private async Task WaitUntilBlockedAsync()
    {
        await using var ctx = CreateContext();
        await JobChainHost.WaitUntilAsync(
            async () => await ctx.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.dm_tran_locks WHERE request_status IN ('WAIT', 'CONVERT') AND resource_database_id = DB_ID()")
                .SingleAsync() > 0,
            Limit, "the step did not wait for the payment's row");
    }

    private AppDbContext ContextWith(IInterceptor interceptor) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).AddInterceptors(interceptor).Options);

    /// <summary>
    /// Runs <paramref name="action"/> once: before the first save that writes a transaction, or
    /// before that save's database transaction commits.
    /// </summary>
    private sealed class WriteHook(string at, Func<Task> action) : SaveChangesInterceptor, IDbTransactionInterceptor
    {
        private bool _done;

        /// <summary>Saves that were to write a transaction.</summary>
        public int Saves { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Modified))
            {
                Saves++;
                if (at == "save") await ActAsync();
            }

            return result;
        }

        public async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (at == "commit" && Saves > 0) await ActAsync();
            return result;
        }

        private async Task ActAsync()
        {
            if (_done) return;
            _done = true;
            await action();
        }
    }

    /// <summary>The real scheduler; a test can look on, or refuse, before a job is deleted.</summary>
    private sealed class HookedJobs(IBackgroundJobScheduler inner) : IBackgroundJobScheduler
    {
        public List<string> Deletions { get; } = [];

        public Action<string>? OnDelete { get; set; }

        public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay) => inner.Schedule(methodCall, delay);

        public string Enqueue<T>(Expression<Action<T>> methodCall) => inner.Enqueue(methodCall);

        public bool Delete(string jobId)
        {
            Deletions.Add(jobId);
            OnDelete?.Invoke(jobId);
            return inner.Delete(jobId);
        }

        public void AddOrUpdateRecurring<T>(string jobId, Expression<Action<T>> methodCall, string cronExpression) =>
            inner.AddOrUpdateRecurring(jobId, methodCall, cronExpression);
    }
}
