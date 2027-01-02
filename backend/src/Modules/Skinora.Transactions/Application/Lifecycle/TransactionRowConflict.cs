using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Lifecycle;

/// <summary>
/// T231 — did a save fail only because somebody else changed the transaction row?
/// A conflict on any other row has another cause and must stay visible as an error.
/// </summary>
internal static class TransactionRowConflict
{
    public static bool Is(DbUpdateConcurrencyException error) =>
        error.Entries.Count > 0 && error.Entries.All(e => e.Entity is Transaction);

    /// <summary>
    /// The same question for a save that writes other rows before the transaction's, where one
    /// of them may be the row that reports the conflict: is the transaction still the version
    /// that was read? Asked after the rollback.
    /// </summary>
    public static async Task<bool> HasMovedAsync(
        AppDbContext db, Guid transactionId, byte[] readVersion, CancellationToken cancellationToken)
    {
        var version = await db.Set<Transaction>()
            .AsNoTracking()
            .Where(t => t.Id == transactionId)
            .Select(t => t.RowVersion)
            .FirstOrDefaultAsync(cancellationToken);
        return version is null || !version.AsSpan().SequenceEqual(readVersion);
    }
}
