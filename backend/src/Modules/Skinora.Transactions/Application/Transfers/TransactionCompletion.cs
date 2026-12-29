using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Exceptions;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.History;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// ITEM_DELIVERED → COMPLETED, for a transaction whose seller payout is final on
/// chain (03 §2.4 step 6). The one place that writes this transition; it queues
/// and sends nothing.
/// </summary>
internal static class TransactionCompletion
{
    /// <summary>
    /// Fires <c>Complete</c> and commits the status with its history row. The
    /// caller loaded <paramref name="transaction"/> tracked, not on hold and
    /// ITEM_DELIVERED, and refreshes the reputation afterwards.
    /// </summary>
    /// <returns>False when the state machine refuses (no settlement clearance, reversed delivery).</returns>
    /// <exception cref="DbUpdateConcurrencyException">
    /// Another writer moved the row first. The entries of this attempt are taken
    /// out of the context: the outbox dispatcher shares it, and a stale row left
    /// behind would fail the save of its whole batch.
    /// </exception>
    public static async Task<bool> CompleteAsync(
        AppDbContext db, Transaction transaction, ILogger logger, CancellationToken cancellationToken)
    {
        // 09 §9.2 — caller-side state machine without an expected RowVersion:
        // the row was loaded fresh in this scope and EF Core's optimistic
        // concurrency token still guards the SaveChanges below.
        var machine = new TransactionStateMachine(transaction);
        if (!machine.CanFire(TransactionTrigger.Complete))
        {
            logger.LogWarning(
                "PayoutCompleted: transaction {TransactionId} state {State} does not permit Complete — skipping.",
                transaction.Id, transaction.Status);
            return false;
        }

        var previousStatus = transaction.Status;
        try
        {
            machine.Fire(TransactionTrigger.Complete);
        }
        catch (DomainException ex)
        {
            logger.LogWarning(ex,
                "PayoutCompleted: Complete fire rejected for transaction {TransactionId} state {State}.",
                transaction.Id, transaction.Status);
            return false;
        }

        // WP15 — audit-trail row (06 §3.6) for the SYSTEM-driven completion.
        var history = TransactionHistoryRecorder.Record(
            db, transaction, previousStatus, TransactionTrigger.Complete,
            ActorType.SYSTEM, SeedConstants.SystemUserId,
            transaction.CompletedAt ?? DateTime.UtcNow);

        // Flush COMPLETED + history first; the reputation aggregator reads
        // Transaction rows AsNoTracking so it must observe the committed status.
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(history).State = EntityState.Detached;
            db.Entry(transaction).State = EntityState.Detached;
            throw;
        }

        return true;
    }
}
