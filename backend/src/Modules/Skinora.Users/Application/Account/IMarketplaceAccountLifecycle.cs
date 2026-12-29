namespace Skinora.Users.Application.Account;

/// <summary>
/// T184 (05 §12.2 row 10) — the marketplace's part in closing an account.
/// Implemented by <c>Skinora.Marketplace</c>; optional, falls back to
/// <see cref="NoMarketplaceAccountLifecycle"/>.
/// </summary>
public interface IMarketplaceAccountLifecycle
{
    /// <summary>
    /// Makes sure the user has a row to lock. Called BEFORE the caller opens its
    /// transaction: it works on a connection of its own, which would otherwise
    /// wait for the caller's locks until the command times out.
    /// </summary>
    Task EnsureAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// The first thing in the caller's transaction: holds the user's row until it
    /// ends, so no order of theirs can be placed or approved in between.
    /// </summary>
    Task LockAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>The last thing in a deletion's transaction: applies 06 §9.11. Needs the lock.</summary>
    Task EraseAsync(Guid userId, DateTime nowUtc, CancellationToken cancellationToken);
}

/// <summary>Does nothing: the marketplace is not wired in.</summary>
public sealed class NoMarketplaceAccountLifecycle : IMarketplaceAccountLifecycle
{
    public static readonly NoMarketplaceAccountLifecycle Instance = new();

    private NoMarketplaceAccountLifecycle() { }

    public Task EnsureAsync(Guid userId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task LockAsync(Guid userId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task EraseAsync(Guid userId, DateTime nowUtc, CancellationToken cancellationToken) => Task.CompletedTask;
}
