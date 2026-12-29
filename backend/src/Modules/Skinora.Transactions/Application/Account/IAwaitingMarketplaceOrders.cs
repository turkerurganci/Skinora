using Skinora.Users.Application.Wallet;

namespace Skinora.Transactions.Application.Account;

/// <summary>
/// T184 (05 §12.2 row 9) — marketplace orders still waiting for the seller. They
/// have no <c>Transaction</c> yet, so the counts over transactions miss them.
/// Implemented by <c>Skinora.Marketplace</c>; optional, falls back to
/// <see cref="NoAwaitingMarketplaceOrders"/>.
/// </summary>
public interface IAwaitingMarketplaceOrders
{
    /// <summary>Does the user have one, as buyer or seller?</summary>
    Task<bool> AnyAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>How many were placed with this address of the user (payout as seller, refund as buyer)?</summary>
    Task<int> CountUsingAddressAsync(
        Guid userId, WalletRole role, string address, CancellationToken cancellationToken);
}

/// <summary>The marketplace is not wired in: there are no orders.</summary>
public sealed class NoAwaitingMarketplaceOrders : IAwaitingMarketplaceOrders
{
    public static readonly NoAwaitingMarketplaceOrders Instance = new();

    private NoAwaitingMarketplaceOrders() { }

    public Task<bool> AnyAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task<int> CountUsingAddressAsync(
        Guid userId, WalletRole role, string address, CancellationToken cancellationToken) => Task.FromResult(0);
}
