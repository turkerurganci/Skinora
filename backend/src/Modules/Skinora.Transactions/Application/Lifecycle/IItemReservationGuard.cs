namespace Skinora.Transactions.Application.Lifecycle;

/// <summary>What the marketplace holds on the item a P2P transaction is about to take.</summary>
/// <param name="BlockingOrderId">An order waiting for the seller: the P2P transaction must not open.</param>
/// <param name="ClosedListingId">A listing that was closed to make room, in the caller's transaction.</param>
public sealed record ItemReservation(Guid? BlockingOrderId, Guid? ClosedListingId)
{
    /// <summary>The marketplace has no claim on the item.</summary>
    public static readonly ItemReservation Free = new(null, null);
}

/// <summary>
/// T184 (05 §12.5) — one item cannot be sold on two channels at once. Opening a
/// P2P transaction asks this port for the item right before its final save.
/// Implemented by <c>Skinora.Marketplace</c>; no module references that one, so
/// the caller takes the port as an optional constructor parameter and falls back
/// to <see cref="NoItemReservationGuard"/>.
/// </summary>
public interface IItemReservationGuard
{
    /// <summary>
    /// Makes sure there is a row to lock. Called BEFORE the caller opens its
    /// transaction: it works on a connection of its own, which would otherwise
    /// wait for the caller's locks until the command times out — SQL Server does
    /// not see that wait as a deadlock.
    /// </summary>
    Task PrepareAsync(Guid sellerId, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the seller's row until the caller's open transaction ends, then
    /// answers for the item under that lock. An open listing is closed as part of
    /// the same transaction; a listing whose order has just ended is left alone.
    /// </summary>
    Task<ItemReservation> ReserveForPrivateSaleAsync(
        Guid sellerId, string itemAssetId, CancellationToken cancellationToken);
}

/// <summary>The marketplace is not wired in: every item is free.</summary>
public sealed class NoItemReservationGuard : IItemReservationGuard
{
    public static readonly NoItemReservationGuard Instance = new();

    private NoItemReservationGuard() { }

    public Task PrepareAsync(Guid sellerId, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<ItemReservation> ReserveForPrivateSaleAsync(
        Guid sellerId, string itemAssetId, CancellationToken cancellationToken) =>
        Task.FromResult(ItemReservation.Free);
}
