using Microsoft.EntityFrameworkCore;
using Skinora.Disputes.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Disputes.Application.Disputes;

/// <summary>
/// T172t (⚠ PARA) — the only writer of <see cref="Transaction.HasActiveDispute"/>.
/// Every path that opens, escalates, closes or rules on a dispute calls
/// <see cref="RecomputeAsync"/> before its save.
/// </summary>
/// <remarks>
/// <para>
/// The flag is computed from the transaction's dispute rows, never toggled from
/// its previous value, and the transaction row is written even when the value
/// does not change. The write moves <c>RowVersion</c>, so of two dispute
/// writers that read the same transaction only the first can save; the second
/// gets <see cref="DbUpdateConcurrencyException"/>.
/// </para>
/// <para>
/// Before, a dispute opened while the flag was already on did not write the
/// transaction. An admin ruling on the other dispute in the same moment turned
/// the flag off for good and the payout left with a dispute open; two rulings
/// in the same moment left it on for good (doğrulama turu 1, Bulgu 1).
/// </para>
/// </remarks>
public static class ActiveDisputeFlag
{
    /// <summary>OPEN and ESCALATED wait for a decision; every other status is resolved (06 §3.11).</summary>
    public static bool IsActive(DisputeStatus status) =>
        status is DisputeStatus.OPEN or DisputeStatus.ESCALATED;

    /// <summary>
    /// Sets the flag from the dispute rows as they will be after the caller's
    /// save: the caller's tracked rows as changed, the others from the database.
    /// <paramref name="transaction"/> must be tracked and loaded before this
    /// call; what commits after that load makes the save fail.
    /// </summary>
    public static async Task RecomputeAsync(
        AppDbContext db, Transaction transaction, CancellationToken cancellationToken)
    {
        var tracked = db.Set<Dispute>().Local
            .Where(d => d.TransactionId == transaction.Id)
            .ToList();
        var trackedIds = tracked.Select(d => d.Id).ToList();

        transaction.HasActiveDispute = tracked.Any(d => !d.IsDeleted && IsActive(d.Status))
            || await db.Set<Dispute>().AnyAsync(
                d => d.TransactionId == transaction.Id
                    && !trackedIds.Contains(d.Id)
                    && (d.Status == DisputeStatus.OPEN || d.Status == DisputeStatus.ESCALATED),
                cancellationToken);
        db.Entry(transaction).Property(t => t.HasActiveDispute).IsModified = true;
    }
}
