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

    /// <summary>
    /// T184 — takes the lock both channels meet at: an UPDATE of each user's row,
    /// held until the caller's open transaction ends. The rows are taken smallest
    /// <c>UserId</c> first, so two requests over the same two users cannot wait for
    /// each other. First in the lock order of 05 §12.5: nothing else is written
    /// before it.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No open transaction, or a user without a row (<see cref="EnsureAsync"/> was
    /// not called): the caller would go on without the protection.
    /// </exception>
    Task LockAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}
