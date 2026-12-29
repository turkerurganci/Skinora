using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Account;
using Skinora.Users.Application.Wallet;

namespace Skinora.Marketplace.Application.Orders;

/// <inheritdoc />
public sealed class AwaitingOrders : IAwaitingMarketplaceOrders
{
    private readonly AppDbContext _db;

    public AwaitingOrders(AppDbContext db) => _db = db;

    public Task<bool> AnyAsync(Guid userId, CancellationToken cancellationToken) =>
        Awaiting().AnyAsync(o => o.SellerId == userId || o.BuyerId == userId, cancellationToken);

    public Task<int> CountUsingAddressAsync(
        Guid userId, WalletRole role, string address, CancellationToken cancellationToken) => role switch
        {
            WalletRole.Seller => Awaiting().CountAsync(
                o => o.SellerId == userId && o.SellerPayoutAddress == address, cancellationToken),
            WalletRole.Buyer => Awaiting().CountAsync(
                o => o.BuyerId == userId && o.BuyerRefundAddress == address, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
        };

    private IQueryable<MarketplaceOrder> Awaiting() =>
        _db.Set<MarketplaceOrder>().Where(o => o.Status == MarketplaceOrderStatus.AWAITING_SELLER);
}
