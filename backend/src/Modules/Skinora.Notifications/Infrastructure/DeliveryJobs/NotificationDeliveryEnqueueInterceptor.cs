using System.Data.Common;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;

namespace Skinora.Notifications.Infrastructure.DeliveryJobs;

/// <summary>
/// T172e — enqueues one <see cref="NotificationDeliveryJob"/> per new
/// <see cref="DeliveryStatus.PENDING"/> <see cref="NotificationDelivery"/> row
/// only <b>after the row is committed</b> (05 §7.6, 09 §13.3).
/// </summary>
/// <remarks>
/// <para>
/// Before T172e the dispatcher enqueued the job while the row was only tracked
/// in the outbox batch's unit of work. A Hangfire worker could pick the job up
/// before the batch committed, find no row and drop it ("not found — job
/// skipped"): in the T172 rehearsal part of the user notifications and admin
/// e-mails stayed <c>PENDING</c> with <c>AttemptCount = 0</c> for good.
/// </para>
/// <para>
/// Flow per <see cref="DbContext"/>: <c>SavingChanges</c> captures the ids of
/// the added PENDING delivery rows; <c>SavedChanges</c> enqueues them when no
/// explicit transaction is open (the save's own transaction has committed), or
/// parks them until <c>TransactionCommitted</c> when one is. A failed /
/// cancelled save or a rolled-back transaction discards them — nothing is sent
/// for a write that did not commit. Anything this path still misses (a commit
/// outside EF's view, a scheduler error) is picked up by
/// <see cref="NotificationDeliverySweepJob"/>.
/// </para>
/// <para>
/// Registered as a singleton (state is kept per context in a
/// <see cref="ConditionalWeakTable{TKey,TValue}"/>); the scoped
/// <see cref="IBackgroundJobScheduler"/> is resolved from a fresh scope per flush.
/// </para>
/// </remarks>
public sealed class NotificationDeliveryEnqueueInterceptor : SaveChangesInterceptor, IDbTransactionInterceptor
{
    private sealed class PendingIds
    {
        public readonly List<Guid> Saving = new();
        public readonly List<Guid> AwaitingCommit = new();
    }

    private readonly ConditionalWeakTable<DbContext, PendingIds> _pending = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<NotificationDeliveryEnqueueInterceptor> _logger;

    public NotificationDeliveryEnqueueInterceptor(
        IServiceScopeFactory scopeFactory,
        ILogger<NotificationDeliveryEnqueueInterceptor> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    // --- SaveChanges ---

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData, InterceptionResult<int> result)
    {
        Capture(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Capture(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        AfterSave(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        AfterSave(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) =>
        DiscardSaving(eventData.Context);

    public override Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        DiscardSaving(eventData.Context);
        return Task.CompletedTask;
    }

    public override void SaveChangesCanceled(DbContextEventData eventData) =>
        DiscardSaving(eventData.Context);

    public override Task SaveChangesCanceledAsync(
        DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        DiscardSaving(eventData.Context);
        return Task.CompletedTask;
    }

    // --- Explicit transactions ---

    // Bir işlem Commit/Rollback olmadan dispose edilirse EF "rolled back"
    // olayını bildirmez; bekleyen kimlikler bağlamda kalır. Yeni işlem
    // başlarken bunlar atılır — geri alınmış bir yazının işi, aynı bağlamın
    // sonraki commit'inde kuyruğa girmesin.
    public DbTransaction TransactionStarted(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        DiscardAwaitingCommit(eventData.Context);
        return result;
    }

    public ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        DiscardAwaitingCommit(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        FlushAwaitingCommit(eventData.Context);

    public Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        FlushAwaitingCommit(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        DiscardAwaitingCommit(eventData.Context);

    public Task TransactionRolledBackAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        DiscardAwaitingCommit(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData)
    {
        if (eventData.Action == "Commit")
            DiscardAwaitingCommit(eventData.Context);
    }

    public Task TransactionFailedAsync(
        DbTransaction transaction,
        TransactionErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TransactionFailed(transaction, eventData);
        return Task.CompletedTask;
    }

    // --- Internals ---

    private void Capture(DbContext? context)
    {
        if (context is null)
            return;

        var ids = context.ChangeTracker.Entries<NotificationDelivery>()
            .Where(e => e.State == EntityState.Added && e.Entity.Status == DeliveryStatus.PENDING)
            .Select(e => e.Entity.Id)
            .ToList();

        if (ids.Count == 0)
            return;

        var state = _pending.GetOrCreateValue(context);
        lock (state)
        {
            state.Saving.Clear();
            state.Saving.AddRange(ids);
        }
    }

    private void AfterSave(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var state))
            return;

        List<Guid> committed;
        lock (state)
        {
            if (state.Saving.Count == 0)
                return;

            if (context.Database.CurrentTransaction is not null)
            {
                // Explicit transaction: the rows are written but not committed
                // yet — wait for TransactionCommitted.
                state.AwaitingCommit.AddRange(state.Saving);
                state.Saving.Clear();
                return;
            }

            committed = state.Saving.ToList();
            state.Saving.Clear();
        }

        Enqueue(committed);
    }

    private void FlushAwaitingCommit(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var state))
            return;

        List<Guid> committed;
        lock (state)
        {
            committed = state.AwaitingCommit.ToList();
            state.AwaitingCommit.Clear();
        }

        Enqueue(committed);
    }

    private void DiscardSaving(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var state))
            return;

        lock (state)
        {
            state.Saving.Clear();
        }
    }

    private void DiscardAwaitingCommit(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var state))
            return;

        int discarded;
        lock (state)
        {
            discarded = state.AwaitingCommit.Count;
            state.AwaitingCommit.Clear();
        }

        if (discarded > 0)
        {
            _logger.LogInformation(
                "{Count} notification delivery job(s) not enqueued — the producer transaction did not commit.",
                discarded);
        }
    }

    private void Enqueue(IReadOnlyCollection<Guid> deliveryIds)
    {
        if (deliveryIds.Count == 0)
            return;

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var scheduler = scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>();

            foreach (var deliveryId in deliveryIds)
            {
                Expression<Action<NotificationDeliveryJob>> call =
                    job => job.Execute(deliveryId, null!);

                scheduler.Enqueue(call);
            }
        }
        catch (Exception ex)
        {
            // The rows are committed; a scheduler failure must not surface as a
            // failed save (the caller would retry and duplicate them). The
            // sweeper re-queues PENDING rows that were never attempted.
            _logger.LogWarning(
                ex,
                "Could not enqueue {Count} notification delivery job(s) after commit — the delivery sweeper will re-queue them.",
                deliveryIds.Count);
        }
    }
}
