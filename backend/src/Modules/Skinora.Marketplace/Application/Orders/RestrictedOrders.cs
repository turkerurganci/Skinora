using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 (⚠ GÜVENLİK) — an order does not wait for a party whose account is flagged or
/// suspended, nor for an address on the sanctions list (02 §24.4, 05 §12.6).
/// </summary>
public interface IRestrictedOrders
{
    /// <summary>Closes the waiting orders this user is a party to.</summary>
    Task CloseForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Whose address it is, the seller's payout or the buyer's refund address, in an order that
    /// was waiting when the address was listed: one that still waits, or has closed since, for
    /// whatever reason. An order that has become a transaction is not among them.
    /// </summary>
    /// <param name="address">In its stored form; compared letter for letter.</param>
    /// <param name="listedAt">
    /// Since when the address is on the list. An order that closed more than a minute before says nothing.
    /// </param>
    Task<IReadOnlyCollection<Guid>> FindAddressOwnersAsync(
        BlockchainNetwork network, string address, DateTime listedAt, CancellationToken cancellationToken);

    /// <summary>Closes the waiting orders with this address, which is on the list by now.</summary>
    Task CloseForAddressAsync(BlockchainNetwork network, string address, CancellationToken cancellationToken);

    /// <summary>All of them: makes up for an event that was lost or came too early.</summary>
    Task CloseAllAsync(CancellationToken cancellationToken);
}

/// <inheritdoc cref="IRestrictedOrders"/>
/// <remarks>
/// Every order is asked again under the lock whether somebody <em>is</em> restricted and
/// who; a flag that has been lifted meanwhile closes nothing. One order that fails does not
/// stop the others; then the call fails at the end.
/// </remarks>
public sealed class RestrictedOrders : IRestrictedOrders
{
    /// <summary>
    /// A closing is stamped when it begins and seen when it has ended: an address listed in
    /// between would find the order neither waiting nor closed since.
    /// </summary>
    private const int LongestClosingMinutes = 1;

    private readonly AppDbContext _db;
    private readonly OrderCloser _closer;
    private readonly IFlaggedAccountsQuery _flaggedAccounts;
    private readonly IWalletSanctionsCheck _sanctions;
    private readonly ILogger<RestrictedOrders> _logger;

    public RestrictedOrders(
        AppDbContext db, OrderCloser closer, IFlaggedAccountsQuery flaggedAccounts, IWalletSanctionsCheck sanctions,
        ILogger<RestrictedOrders> logger)
    {
        _db = db;
        _closer = closer;
        _flaggedAccounts = flaggedAccounts;
        _sanctions = sanctions;
        _logger = logger;
    }

    public async Task CloseForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        await CloseAsync(
            await ReadAsync(
                Waiting().Where(o => o.SellerId == userId || o.BuyerId == userId).OrderBy(o => o.Id).Select(o => o.Id),
                cancellationToken),
            cancellationToken);

    /// <remarks>
    /// ⚠ GÜVENLİK — the order of the two reads matters: an order that closes between them has
    /// been seen waiting or is seen closed. The other way round it could be missed.
    /// </remarks>
    public async Task<IReadOnlyCollection<Guid>> FindAddressOwnersAsync(
        BlockchainNetwork network, string address, DateTime listedAt, CancellationToken cancellationToken)
    {
        var waiting = await ReadAsync(WithAddress(Waiting(), network, address), cancellationToken);
        var closedSince = await ReadAsync(
            WithAddress(
                _db.Set<MarketplaceOrder>().AsNoTracking()
                    .Where(o => o.Status == MarketplaceOrderStatus.CLOSED
                        && o.ClosedAt!.Value.AddMinutes(LongestClosingMinutes) >= listedAt),
                network, address),
            cancellationToken);

        var owners = new HashSet<Guid>();
        foreach (var order in waiting.Concat(closedSince))
        {
            if (string.Equals(order.SellerPayoutAddress, address, StringComparison.Ordinal)) owners.Add(order.SellerId);
            if (string.Equals(order.BuyerRefundAddress, address, StringComparison.Ordinal)) owners.Add(order.BuyerId);
        }
        return owners;
    }

    public async Task CloseForAddressAsync(
        BlockchainNetwork network, string address, CancellationToken cancellationToken) =>
        await CloseAsync(
            (await ReadAsync(WithAddress(Waiting(), network, address), cancellationToken)).Select(o => o.Id).ToList(),
            cancellationToken);

    public async Task CloseAllAsync(CancellationToken cancellationToken)
    {
        var flagged = _flaggedAccounts.FlaggedUserIds();
        var listed = _db.Set<SanctionedAddress>().Where(s => s.IsActive);
        await CloseAsync(
            await ReadAsync(Waiting()
                .Where(o => flagged.Contains(o.SellerId) || flagged.Contains(o.BuyerId)
                    || _db.Set<User>().Any(u => (u.Id == o.SellerId || u.Id == o.BuyerId) && u.IsSuspended)
                    || listed.Any(s => s.Network == o.Network
                        && (s.Address == o.SellerPayoutAddress || s.Address == o.BuyerRefundAddress)))
                .OrderBy(o => o.Id).Select(o => o.Id), cancellationToken),
            cancellationToken);
    }

    private async Task CloseAsync(IReadOnlyList<Guid> orderIds, CancellationToken cancellationToken)
    {
        var failed = 0;
        foreach (var id in orderIds)
        {
            try
            {
                await _closer.CloseAsync(
                    id,
                    async (order, _, token) => await FindPartyAsync(order, token) is { } party
                        ? OrderClosing.Restricted(party)
                        : null,
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                _db.ChangeTracker.Clear();
                // Only the type: a database message can repeat an address.
                _logger.LogError(
                    "Order {OrderId} of a restricted account could not be closed: {ErrorType}.", id, ex.GetType().Name);
            }
        }
        if (failed > 0)
            throw new InvalidOperationException(
                $"{failed} of {orderIds.Count} waiting orders of a restricted account could not be closed.");
    }

    private async Task<MarketplaceRestrictedParty?> FindPartyAsync(
        MarketplaceOrder order, CancellationToken cancellationToken)
    {
        var flagged = _flaggedAccounts.FlaggedUserIds();
        var restricted = await _db.Set<User>().AsNoTracking()
            .Where(u => (u.Id == order.SellerId || u.Id == order.BuyerId)
                && (u.IsSuspended || flagged.Contains(u.Id)))
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);
        var seller = restricted.Contains(order.SellerId)
            || await IsListedAsync(order.Network, order.SellerPayoutAddress, cancellationToken);
        var buyer = restricted.Contains(order.BuyerId)
            || await IsListedAsync(order.Network, order.BuyerRefundAddress, cancellationToken);
        return (seller, buyer) switch
        {
            (true, true) => MarketplaceRestrictedParty.BOTH,
            (true, false) => MarketplaceRestrictedParty.SELLER,
            (false, true) => MarketplaceRestrictedParty.BUYER,
            _ => null,
        };
    }

    private async Task<bool> IsListedAsync(
        BlockchainNetwork network, string? address, CancellationToken cancellationToken) =>
        address is not null && (await _sanctions.EvaluateAsync(network, address, cancellationToken)).IsMatch;

    /// <summary>Candidates: the database ignores letter case, a TRON address does not. Whoever asks compares again.</summary>
    private static IQueryable<PinnedOrder> WithAddress(
        IQueryable<MarketplaceOrder> orders, BlockchainNetwork network, string address) =>
        orders
            .Where(o => o.Network == network && (o.SellerPayoutAddress == address || o.BuyerRefundAddress == address))
            .OrderBy(o => o.Id)
            .Select(o => new PinnedOrder(o.Id, o.SellerId, o.SellerPayoutAddress, o.BuyerId, o.BuyerRefundAddress));

    /// <summary>A plain read can be the deadlock's victim too (05 §12.5).</summary>
    private Task<List<T>> ReadAsync<T>(IQueryable<T> query, CancellationToken cancellationToken) =>
        DeadlockRetry.RunAsync(query.ToListAsync, cancellationToken, _db.ChangeTracker.Clear);

    private IQueryable<MarketplaceOrder> Waiting() =>
        _db.Set<MarketplaceOrder>().AsNoTracking().Where(o => o.Status == MarketplaceOrderStatus.AWAITING_SELLER);

    private sealed record PinnedOrder(
        Guid Id, Guid SellerId, string? SellerPayoutAddress, Guid BuyerId, string? BuyerRefundAddress);
}
