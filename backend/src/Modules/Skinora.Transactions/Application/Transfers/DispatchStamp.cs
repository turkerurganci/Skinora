using Microsoft.EntityFrameworkCore;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// T179 (⚠ PARA, doğrulama tur 2, bulgu 1) — what is committed about an
/// outbound row before its money may leave: that it was handed over
/// (<see cref="BlockchainTransaction.DispatchStartedAt"/>) and from which
/// account (<see cref="BlockchainTransaction.FromAddress"/>), in one update.
/// </summary>
/// <remarks>
/// The stamp alone was not enough. The sender was only written with the answer,
/// so a process that died in between left the sender of an earlier attempt on
/// the row; once the network's hot wallet had changed, "it did not leave" was
/// then proven for an account the row never left from, and it was paid twice.
/// A stamp that is cleared (the answer proves nothing was signed) leaves the
/// sender: it is the account that was asked, and the next stamp writes its own.
/// </remarks>
internal static class DispatchStamp
{
    /// <summary>Stamps the rows of <paramref name="row"/> that carry no stamp yet; true when it was one.</summary>
    /// <param name="sender">The account the service will send from; empty = not configured, null = leave the column.</param>
    public static async Task<bool> TrySetAsync(
        IQueryable<BlockchainTransaction> row, DateTime now, string? sender, CancellationToken cancellationToken)
    {
        var unstamped = row.Where(b => b.DispatchStartedAt == null);
        return 1 == (sender is null
            ? await unstamped.ExecuteUpdateAsync(
                u => u.SetProperty(b => b.DispatchStartedAt, now), cancellationToken)
            : await unstamped.ExecuteUpdateAsync(
                u => u.SetProperty(b => b.DispatchStartedAt, now).SetProperty(b => b.FromAddress, sender),
                cancellationToken));
    }
}
