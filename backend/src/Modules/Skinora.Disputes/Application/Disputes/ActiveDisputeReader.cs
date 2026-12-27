using Microsoft.EntityFrameworkCore;
using Skinora.Disputes.Domain.Entities;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;

namespace Skinora.Disputes.Application.Disputes;

/// <summary>T172t (⚠ PARA) — adapter for <see cref="IActiveDisputeReader"/>.</summary>
/// <remarks>
/// <para>
/// <b>NOLOCK on purpose.</b> The dispatcher asks while it holds the
/// transaction's row. A dispute writer saves its <c>Disputes</c> row first and
/// then needs that same transaction row, so waiting for the dispute row here
/// would deadlock the two. The uncommitted row is read instead, and that is
/// safe in both directions: an uncommitted OPEN stops the payout (it is asked
/// again on the next run), and an uncommitted close is still covered by
/// <c>HasActiveDispute</c>, which the same writer has not cleared yet.
/// </para>
/// <para>
/// Filtered by status in memory: the seek stays on <c>TransactionId</c>, which
/// never changes, so an unlocked read cannot miss a row whose status is being
/// moved inside the filtered status index.
/// </para>
/// </remarks>
public sealed class ActiveDisputeReader(AppDbContext db) : IActiveDisputeReader
{
    public async Task<IReadOnlySet<Guid>> FindDisputedAsync(
        IReadOnlyCollection<Guid> transactionIds, CancellationToken cancellationToken)
    {
        if (transactionIds.Count == 0) return new HashSet<Guid>();

        var disputes = await db.Set<Dispute>()
            .FromSqlRaw("SELECT * FROM [Disputes] WITH (NOLOCK)")
            .AsNoTracking()
            .Where(d => transactionIds.Contains(d.TransactionId))
            .Select(d => new { d.TransactionId, d.Status })
            .ToListAsync(cancellationToken);

        return disputes
            .Where(d => ActiveDisputeFlag.IsActive(d.Status))
            .Select(d => d.TransactionId)
            .ToHashSet();
    }
}
