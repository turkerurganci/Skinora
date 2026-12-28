using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Blockchain;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// T177 (⚠ PARA, ⚠ GÜVENLİK; 05 §12.6) — money never leaves to an address on
/// the active sanctions list (06 §3.25). The list may grow after a row was
/// queued, and a finished transaction cannot be frozen, so the row's own
/// recipient is looked up again right before it is handed to the signer.
/// </summary>
/// <remarks>
/// <para>
/// A matching row is not sent: it stays <c>PENDING</c>, spends no retry, and an
/// approval (AD41) or limit release (AD42) does not override it. Nothing is
/// stored on the row, so removing the address from the list (AD24) is enough
/// for the next run to send it. There is no way to redirect it to another
/// address, on purpose.
/// </para>
/// <para>
/// Read twice: for the batch and the lists
/// (<see cref="PayoutRefundExclusivity.ReadBlockedRowsAsync"/>), and under the
/// transaction's lock just before the stamp
/// (<see cref="PayoutRefundExclusivity.ClaimAsync"/>,
/// <see cref="PayoutRefundExclusivity.ClaimOtherRefundAsync"/>).
/// </para>
/// </remarks>
public static class SanctionedDestinations
{
    /// <summary>Every type that pays a user: the payout and all refunds. Sweeps stay inside the platform.</summary>
    public static readonly BlockchainTransactionType[] Types =
        [BlockchainTransactionType.SELLER_PAYOUT, .. DepositRefundDailyLimit.RefundTypes];

    /// <summary>The addresses of one lookup that are on the active list, per network.</summary>
    public sealed class Listed
    {
        private readonly HashSet<(BlockchainNetwork Network, string Address)> _entries;

        internal Listed(IEnumerable<(BlockchainNetwork Network, string Address)> entries) =>
            _entries = [.. entries.Select(e => (e.Network, BlockchainAddress.Canonicalize(e.Address)))];

        /// <summary>Same network, same canonical address, letter for letter (06 §1.4).</summary>
        public bool Contains(BlockchainNetwork network, string? address) =>
            address is not null && _entries.Contains((network, BlockchainAddress.Canonicalize(address)));
    }

    /// <summary>
    /// Which of <paramref name="addresses"/> are listed. SQL only narrows (its
    /// collation ignores letter case, a TRON address does not); the decision is
    /// <see cref="Listed.Contains"/>.
    /// </summary>
    public static async Task<Listed> FindListedAsync(
        AppDbContext db, IEnumerable<string> addresses, CancellationToken cancellationToken)
    {
        var wanted = addresses.Select(BlockchainAddress.Canonicalize).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0) return new Listed([]);

        var rows = await db.Set<SanctionedAddress>()
            .AsNoTracking()
            .Where(s => s.IsActive && wanted.Contains(s.Address))
            .Select(s => new { s.Network, s.Address })
            .ToListAsync(cancellationToken);
        return new Listed(rows.Select(r => (r.Network, r.Address)));
    }

    /// <summary>
    /// Whether the row's stored recipient is listed right now. The caller holds
    /// the transaction's lock.
    /// </summary>
    public static async Task<bool> IsRowListedAsync(
        AppDbContext db, Guid rowId, CancellationToken cancellationToken)
    {
        var row = await db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.Id == rowId)
            .Select(b => new { b.Network, b.ToAddress })
            .SingleAsync(cancellationToken);
        return (await FindListedAsync(db, [row.ToAddress], cancellationToken)).Contains(row.Network, row.ToAddress);
    }
}
