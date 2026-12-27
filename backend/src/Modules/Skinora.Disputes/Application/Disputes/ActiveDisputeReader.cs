using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Skinora.Disputes.Domain.Entities;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;

namespace Skinora.Disputes.Application.Disputes;

/// <summary>T172t (⚠ PARA) — adapter for <see cref="IActiveDisputeReader"/>.</summary>
/// <remarks>
/// <para>
/// <b>READ UNCOMMITTED on purpose.</b> The dispatcher asks while it holds the
/// transaction's row. A dispute writer saves its <c>Disputes</c> row first and
/// then needs that same transaction row, so waiting for the dispute row here
/// would lock the two against each other. The uncommitted row is read instead,
/// and that is safe in both directions: an uncommitted OPEN stops the payout
/// (it is asked again on the next run), and an uncommitted close is still
/// covered by <c>HasActiveDispute</c>, which the same writer has not cleared yet.
/// </para>
/// <para>
/// <b>A connection pool of its own.</b> The caller's database transaction
/// already has an isolation level, so the read needs a second connection. SQL
/// Server keeps the isolation level on a connection that goes back to the pool;
/// from the shared pool the next, unrelated query would silently read
/// uncommitted data. The different application name gives this reader a separate
/// pool that nothing else draws from. It also means a caller holding a
/// connection never waits here for another one from the same pool.
/// </para>
/// <para>
/// Filtered by status in memory, so the query does not depend on the filtered
/// status index, inside which a row moves while its status changes. That makes a
/// missed row unlikely, not impossible: SQL Server picks the plan, and an
/// unlocked scan may in theory skip a row. The barrier is
/// <c>HasActiveDispute</c>, read under the transaction's lock; this read is the
/// second layer.
/// </para>
/// </remarks>
public sealed class ActiveDisputeReader(AppDbContext db) : IActiveDisputeReader
{
    /// <summary>Names the reader's connections, and so its pool.</summary>
    public const string PoolName = "Skinora.ActiveDisputeReader";

    public async Task<IReadOnlySet<Guid>> FindDisputedAsync(
        IReadOnlyCollection<Guid> transactionIds, CancellationToken cancellationToken)
    {
        if (transactionIds.Count == 0) return new HashSet<Guid>();

        await using var reader = CreateReaderContext();
        await using var dbTx = await reader.Database.BeginTransactionAsync(
            IsolationLevel.ReadUncommitted, cancellationToken);
        var disputes = await reader.Set<Dispute>()
            .AsNoTracking()
            .Where(d => transactionIds.Contains(d.TransactionId))
            .Select(d => new { d.TransactionId, d.Status })
            .ToListAsync(cancellationToken);

        return disputes
            .Where(d => ActiveDisputeFlag.IsActive(d.Status))
            .Select(d => d.TransactionId)
            .ToHashSet();
    }

    /// <summary>The caller's options (timeout, logging), on the reader's own pool.</summary>
    private AppDbContext CreateReaderContext()
    {
        var connection = new SqlConnectionStringBuilder(db.Database.GetConnectionString())
        {
            ApplicationName = PoolName,
        };
        var callerOptions = (DbContextOptions<AppDbContext>)db.GetService<IDbContextOptions>();
        return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(callerOptions)
            .UseSqlServer(connection.ConnectionString)
            .Options);
    }
}
