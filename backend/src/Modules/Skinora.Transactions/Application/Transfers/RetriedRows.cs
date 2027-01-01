using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// T179 (⚠ PARA) — rows the retry tool opened again
/// (<see cref="OutboundRowRetry"/>, 07 §9.37).
/// </summary>
public static class RetriedRows
{
    /// <summary>
    /// The last hash of the row that reverted on chain before it was opened
    /// again; null when it never was, or was opened without a hash.
    /// </summary>
    public static Task<string?> LastRevertedHashAsync(
        AppDbContext db, Guid blockchainTransactionId, CancellationToken cancellationToken) =>
        db.Set<OutboundRowRetry>()
            .AsNoTracking()
            .Where(r => r.BlockchainTransactionId == blockchainTransactionId
                && r.Status == OutboundRowRetryStatus.APPROVED
                && r.PreviousTxHash != null)
            .OrderByDescending(r => r.DecidedAt)
            .Select(r => r.PreviousTxHash)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// What the send request names as replaced. Only the Ethereum service
    /// remembers row ids: asked again under a known id it answers with the old,
    /// reverted transaction and sends nothing. The TRON service has no memory
    /// and signs anew on its own.
    /// </summary>
    public static async Task<string?> ReplacedHashAsync(
        AppDbContext db, BlockchainTransaction row, CancellationToken cancellationToken) =>
        row.Network == BlockchainNetwork.ETHEREUM
            ? await LastRevertedHashAsync(db, row.Id, cancellationToken)
            : null;
}
