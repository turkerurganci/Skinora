namespace Skinora.Marketplace.Application.Accounts;

/// <summary>T182 — the <c>MarketplaceAccount</c> row every user has (06 §3.30).</summary>
public interface IMarketplaceAccounts
{
    /// <summary>
    /// Opens the user's row if it is missing: a user who signed up while the
    /// previous version was still running has none (06 §9.12). Safe when two
    /// requests do it at once (05 §12.5).
    /// </summary>
    /// <remarks>
    /// Writes and commits on a connection of its own, so the caller's pending
    /// changes and transaction are untouched. Call it before writing to
    /// <c>Users</c> in that transaction (the lock order of 05 §12.5): the new row's
    /// foreign key check would wait for the caller's own lock.
    /// </remarks>
    Task EnsureAsync(Guid userId, CancellationToken cancellationToken);
}
