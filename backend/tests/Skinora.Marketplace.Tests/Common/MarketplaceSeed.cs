using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Common;

/// <summary>
/// T189 — marketplace rows for tests. No endpoint opens a listing yet (T190), so
/// they are written into the tables. Also compiled into Skinora.API.Tests.
/// </summary>
public static class MarketplaceSeed
{
    public const string SteamIdPrefix = "7656119800189";
    public const string EthereumAddress = "0x52908400098527886E0F7030069857D2E4169EE7";
    public const string TronAddress = "TXqH2JBkDgGWyCFg4GZzg8eUjG5JMZ7hPL";

    /// <summary>Of <see cref="BuyerAsync"/>: looked for in answers and logs.</summary>
    public const string BuyerRefundAddress = "0x8617e340b3d01fa5f11f306f4090fd50e238070d";
    public const string BuyerToken = "BuyTok3n";

    private static int _number;

    private static int Next() => Interlocked.Increment(ref _number);

    /// <summary>Past the settings page on purpose: T207 opens the marketplace there.</summary>
    public static async Task SetAsync(AppDbContext db, string key, string? value) =>
        Assert.Equal(1, await db.Set<SystemSetting>().Where(s => s.Key == key).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Value, value).SetProperty(x => x.IsConfigured, value != null)));

    public static Task OpenAsync(AppDbContext db, bool open = true) =>
        SetAsync(db, "marketplace.enabled", open ? "true" : "false");

    /// <summary>A seller who passes every condition of 02 §24.2 and has an old, usable Ethereum address.</summary>
    public static async Task<User> SellerAsync(
        AppDbContext db, string name = "Ali", Action<User>? user = null, Action<MarketplaceAccount>? account = null)
    {
        var number = Next();
        var seller = new User
        {
            Id = Guid.NewGuid(),
            SteamId = $"{SteamIdPrefix}{number:D4}",
            SteamDisplayName = name,
            SteamAvatarUrl = $"https://avatars.steamstatic.com/{number:x40}_full.jpg",
            MobileAuthenticatorVerified = true,
            TosAcceptedVersion = "1.0",
            TosAcceptedAt = DateTime.UtcNow,
            AgeConfirmedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow.AddDays(-400),
            SteamAccountCreatedAt = DateTime.UtcNow.AddYears(-5),
        };
        user?.Invoke(seller);
        var row = new MarketplaceAccount { UserId = seller.Id, TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE };
        account?.Invoke(row);

        var createdAt = seller.CreatedAt;
        db.AddRange(seller, row, Address(seller.Id, BlockchainNetwork.ETHEREUM, EthereumAddress));
        await db.SaveChangesAsync();
        // Saving stamped CreatedAt with the clock.
        seller.CreatedAt = createdAt;
        await db.SaveChangesAsync();
        return seller;
    }

    /// <summary>A user who passes every condition of 02 §24.6: the seller above, with a trade link of its own and a refund address.</summary>
    public static async Task<User> BuyerAsync(AppDbContext db, string name = "Buyer")
    {
        var buyer = await SellerAsync(db, name, u => u.SteamTradeUrl =
            $"https://steamcommunity.com/tradeoffer/new/?partner={ulong.Parse(u.SteamId) - 76561197960265728UL}&token={BuyerToken}");
        var refund = UserWalletAddress.For(
            BlockchainNetwork.ETHEREUM, WalletAddressType.REFUND, BuyerRefundAddress, DateTime.UtcNow.AddDays(-30));
        refund.UserId = buyer.Id;
        db.Add(refund);
        await db.SaveChangesAsync();
        return buyer;
    }

    public static UserWalletAddress Address(
        Guid userId, BlockchainNetwork network, string address, DateTime? changedAt = null)
    {
        var row = UserWalletAddress.For(
            network, WalletAddressType.PAYOUT, address, changedAt ?? DateTime.UtcNow.AddDays(-30));
        row.UserId = userId;
        return row;
    }

    public static MarketplaceProduct Product(
        string name = "AK-47 | Redline (Field-Tested)", Action<MarketplaceProduct>? change = null)
    {
        var product = new MarketplaceProduct
        {
            Id = Guid.NewGuid(),
            MarketHashName = name,
            Slug = name.ToLowerInvariant().Replace(" | ", "-").Replace(" (", "-").Replace(")", "").Replace(' ', '-'),
            Category = MarketplaceProductCategory.RIFLE,
            Weapon = "AK-47",
            Exterior = MarketplaceItemExterior.FIELD_TESTED,
            Rarity = "Classified",
            IconUrl = "https://community.akamai.steamstatic.com/economy/image/abc",
            SteamPrice = 98765.43m,
        };
        change?.Invoke(product);
        return product;
    }

    public static MarketplaceListing Listing(
        User seller, MarketplaceProduct product, decimal price = 50m, Action<MarketplaceListing>? change = null)
    {
        var number = Next();
        var listing = new MarketplaceListing
        {
            SellerId = seller.Id,
            ProductId = product.Id,
            Status = MarketplaceListingStatus.ACTIVE,
            Price = price,
            PublishedAt = DateTime.UtcNow.AddDays(-1),
            ExpiresAt = DateTime.UtcNow.AddDays(29),
            ItemAssetId = $"4455{number:D7}",
            ItemClassId = $"5566{number:D7}",
            ItemInstanceId = $"6677{number:D7}",
            ItemCertificate = $"C0DEC0DE{number:X8}",
            ItemTraceKey = $"trace-{number:D7}",
            WearValue = 0.2214m,
            PaintSeed = 412,
        };
        listing.Networks.Add(new MarketplaceListingNetwork { ListingId = listing.Id, Network = BlockchainNetwork.ETHEREUM });
        change?.Invoke(listing);
        return listing;
    }

    /// <summary>A review of the seller, not of a listing.</summary>
    public static MarketplaceReview SellerReview(Guid sellerId) => new()
    {
        Id = Guid.NewGuid(),
        SellerId = sellerId,
        Reasons = MarketplaceReviewReason.HIGH_VOLUME,
        Status = MarketplaceReviewStatus.PENDING,
    };

    /// <summary>A sale of <paramref name="sellerId"/>'s, in <paramref name="status"/>.</summary>
    public static Transaction Sale(
        Guid sellerId, TransactionStatus status, TransactionChannel channel, string? assetId = null, Guid? buyerId = null)
    {
        var now = DateTime.UtcNow;
        var cancelled = status is TransactionStatus.CANCELLED_SELLER or TransactionStatus.CANCELLED_BUYER
            or TransactionStatus.CANCELLED_TIMEOUT or TransactionStatus.CANCELLED_ADMIN or TransactionStatus.REFUNDED;
        return new Transaction
        {
            Id = Guid.NewGuid(),
            Status = status,
            Channel = channel,
            SellerId = sellerId,
            BuyerId = buyerId,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = "76561198001899999",
            ItemAssetId = assetId ?? $"9{Next():D9}",
            ItemClassId = "2",
            ItemName = "AK-47 | Redline",
            StablecoinType = StablecoinType.USDT,
            Price = 50m,
            CommissionRate = 0.02m,
            CommissionAmount = 1m,
            TotalAmount = 51m,
            SellerPayoutAddress = EthereumAddress,
            PaymentTimeoutMinutes = 60,
            PaymentGraceEndsAt = channel == TransactionChannel.MARKETPLACE ? now.AddHours(1) : null,
            DeliveryTimeoutMinutes = channel == TransactionChannel.MARKETPLACE ? 720 : null,
            CompletedAt = status == TransactionStatus.COMPLETED ? now : null,
            CancelledAt = cancelled ? now : null,
            CancelledBy = cancelled ? CancelledByType.SELLER : null,
            CancelReason = cancelled ? "test" : null,
        };
    }

    public static MarketplaceOrder Order(MarketplaceListing listing, Guid buyerId) => new()
    {
        Number = Next(),
        ListingId = listing.Id,
        SellerId = listing.SellerId,
        BuyerId = buyerId,
        ItemAssetId = listing.ItemAssetId,
        ClientRequestId = Guid.NewGuid(),
        Status = MarketplaceOrderStatus.AWAITING_SELLER,
        Price = 50m,
        CommissionRate = 0.02m,
        CommissionAmount = 1m,
        TotalAmount = 51m,
        Network = BlockchainNetwork.ETHEREUM,
        SellerPayoutAddress = EthereumAddress,
        BuyerRefundAddress = EthereumAddress,
        BuyerTradeUrl = "https://steamcommunity.com/tradeoffer/new/?partner=1&token=x",
        PaymentTimeoutMinutes = 60,
        PaymentGraceMinutes = 25,
        DeliveryTimeoutMinutes = 720,
        ApprovalDeadline = DateTime.UtcNow.AddMinutes(30),
    };
}
