using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Steam;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T190 (2, 9) — the seller's inventory (MK6), the price guide (MK7), and why a listing is hidden.</summary>
public class SellPageTests : SellingTestBase
{
    private async Task<SellingAnswer<SellInventoryDto>> InventoryAsync(
        ServiceProvider services, bool refresh = false, Guid? sellerId = null)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISellInventoryService>()
            .GetAsync(sellerId ?? Seller.Id, refresh, default);
    }

    private async Task<SellingAnswer<PriceHintsDto>> HintsAsync(
        ServiceProvider services, PriceHintsRequest? request, Guid? sellerId = null)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPriceHintService>()
            .GetAsync(sellerId ?? Seller.Id, request, default);
    }

    private static PriceHintsRequest For(params string?[] assetIds) => new(assetIds, null);

    private static PriceHintsRequest For(params Guid[] listingIds) => new(null, listingIds);

    // ---------------- MK6 ----------------

    [Fact]
    public async Task The_Inventory_Says_What_Can_Be_Sold_And_Why_Not()
    {
        const string knife = "★ Karambit | Doppler (Factory New)";
        Steam.Items =
        [
            Item("1"), Item("2", knife), Item("3", tradeable: false), Item("4", traced: false),
            Item("5"), Item("6"), Item("7", "Fracture Case", traced: false),
        ];
        var listed = await SaveAsync(Listing("5"));
        await SaveAsync(MarketplaceSeed.Sale(Seller.Id, TransactionStatus.CREATED, TransactionChannel.P2P, "6", Buyer.Id));
        // Somebody else's rows with the same numbers say nothing about this seller.
        var others = Listing("1");
        others.SellerId = Buyer.Id;
        await SaveAsync(others);
        await using var services = Selling();

        var page = (await InventoryAsync(services)).Value!;

        Assert.Equal(
        [
            ("1", null, null), ("2", null, null), ("3", "TRADE_LOCKED", null), ("4", "NOT_TRACEABLE", null),
            ("5", "ALREADY_LISTED", (Guid?)listed.Id), ("6", "IN_PRIVATE_SALE", null), ("7", "NOT_TRACEABLE", null),
        ], page.Items.Select(i => (i.AssetId, i.UnsellableReason, i.ListingId)));
        var (first, second, last) = (page.Items[0], page.Items[1], page.Items[6]);
        var look = SellableItem.Of(Item("1")).Listed!;
        Assert.Equal(
            ("ak-47-redline-field-tested", "AK-47 | Redline", "FIELD_TESTED", "https://icons.test/ak", look.Wear, look.PaintSeed),
            (first.ItemSlug, first.Name, first.Exterior, first.ImageUrl, first.Wear, first.PaintSeed));
        // Nobody has sold it here yet, and looking at it does not open its page.
        Assert.Equal((null, "★ Karambit | Doppler", "FACTORY_NEW"), (second.ItemSlug, second.Name, second.Exterior));
        Assert.Equal(("Fracture Case", null, null), (last.Name, last.Exterior, last.Wear));
        Assert.Equal(1, await CountAsync<MarketplaceProduct>());

        Assert.Empty(page.Blockers);
        Assert.Equal(99, page.RemainingListingSlots);
        Assert.Equal([false], Steam.Reads);
        await InventoryAsync(services, refresh: true);
        Assert.Equal([false, true], Steam.Reads);
    }

    [Fact]
    public async Task Each_Network_Says_What_The_Seller_Has_There()
    {
        await SetAsync("marketplace.tron.enabled", "true");
        await SetAsync("marketplace.tron.order_cap", "5");
        await SetAsync("blockchain.tron.min_transaction_amount_usdt", "50");
        await SetAsync("wallet.payout_address_cooldown_hours", "24");
        await ChangeAsync(db => db.Set<UserWalletAddress>()
            .Where(a => a.UserId == Seller.Id && a.Network == BlockchainNetwork.ETHEREUM)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ChangedAt, Now.AddHours(-1))));
        await ChangeAsync(db => db.Set<UserWalletAddress>()
            .Where(a => a.UserId == Seller.Id && a.Network == BlockchainNetwork.TRON).ExecuteDeleteAsync());
        await ChangeAsync(db => db.Set<MarketplaceNetworkState>().Where(n => n.Network == BlockchainNetwork.TRON)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.QueueClosedAt, Now)));
        await using var services = Selling();

        var page = (await InventoryAsync(services)).Value!;

        Assert.Equal(
        [
            new SellNetworkDto("TRON", false, null, null, 24, "50.00"),
            new SellNetworkDto("ETHEREUM", true, SellerPayout, Now.AddHours(23), null, "10.00"),
        ], page.Networks.OrderByDescending(n => n.Network));
        Assert.Equal(["PAYOUT_ADDRESS_COOLDOWN_ACTIVE"], page.Blockers.Select(b => b.Code));
    }

    /// <summary>All of them at once, and the items next to them: the seller sees everything there is to put right.</summary>
    [Fact]
    public async Task Every_Blocker_Is_Named()
    {
        await SetAsync("marketplace.listing_limit", "1");
        await SaveAsync(Listing("5"));
        await ChangeSellerAsync(u => u.MobileAuthenticatorVerified = false);
        await ChangeAccountAsync(a => a.SalesBannedUntil = Now.AddDays(1));
        await ChangeAsync(db => db.Set<UserWalletAddress>().Where(a => a.UserId == Seller.Id).ExecuteDeleteAsync());
        await ChangeAsync(db => db.Set<MarketplaceNetworkState>().ExecuteUpdateAsync(s => s.SetProperty(n => n.OrderCapClosedAt, Now)));
        TradeProbe.Result = SteamAccountLimitedProbeResult.Limited;
        await using var services = Selling();

        var page = (await InventoryAsync(services)).Value!;

        Assert.Equal(
            ["LISTING_LIMIT_REACHED", "MARKET_CONGESTED", "MARKET_SALES_BANNED", "MOBILE_AUTHENTICATOR_REQUIRED",
                "SELLER_WALLET_ADDRESS_MISSING", "STEAM_ACCOUNT_LIMITED"],
            page.Blockers.Select(b => b.Code).Order());
        Assert.Contains("{\"limit\":1,\"current\":1}", JsonSerializer.Serialize(page.Blockers.Select(b => b.Details)), StringComparison.Ordinal);
        Assert.Equal(0, page.RemainingListingSlots);
        Assert.Single(page.Items);
    }

    [Fact]
    public async Task Without_The_Inventory_There_Is_No_Page()
    {
        await using var services = Selling();
        foreach (var (read, code) in new[]
        {
            (MarketRead<SellerInventory>.Of(SellerInventory.Private(Now)), "INVENTORY_PRIVATE"),
            (MarketRead<SellerInventory>.Of(SellerInventory.NoInventory(Now)), "INVENTORY_NOT_FOUND"),
            (MarketRead<SellerInventory>.Of(SellerInventory.Unavailable), "STEAM_UNAVAILABLE"),
            (MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Busy, 5), "MARKET_BUSY"),
        })
        {
            Steam.Answer = read;
            Assert.Equal(code, (await InventoryAsync(services)).Refusal?.Code);
        }
    }

    // ---------------- MK7 ----------------

    [Fact]
    public async Task Hints_Are_For_The_Sellers_Own_Items_Only()
    {
        await SetSteamPriceAsync(61.2m);
        await ChangeAsync(db => MakeSellerAsync(db, Buyer));
        await ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE);
        await ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE, Buyer.Id);
        // The seller's own cheaper one and a hidden one of the other seller do not count.
        var own = await SaveOnSaleAsync("1", 20m, Seller.Id);
        var others = await SaveOnSaleAsync("2", 55m, Buyer.Id);
        await SaveOnSaleAsync("3", 60m, Buyer.Id);
        await SaveOnSaleAsync("4", 30m, Buyer.Id, l => l.ExpiresAt = Now);
        await using var services = Selling();

        // "2" is on sale by somebody else: its number is not public, and nothing says it is known.
        var byItem = (await HintsAsync(services, For(Asset, "2", "999", Asset, "x"))).Value!;
        var byListing = (await HintsAsync(services, For(others.Id, own.Id, Guid.NewGuid()))).Value!;

        Assert.Equal([new PriceHintDto(Asset, null, "55.00", "61.20", "READY")], byItem.Items);
        Assert.Equal([new PriceHintDto(null, own.Id, "55.00", "61.20", "READY")], byListing.Items);
        Assert.Empty(PricesAskedFor);
        Assert.Empty(Steam.Reads);
        Assert.Equal(0, TradeProbe.Asked);

        // Without a stored read nothing is known about any item, and Steam is not asked for it.
        Steam.Stored = false;
        Assert.Empty((await HintsAsync(services, For(Asset))).Value!.Items);
        Assert.Empty(Steam.Reads);
    }

    /// <summary>When Steam's price is there, on its way, or not coming (08 §11.9).</summary>
    [Theory]
    [InlineData(50.0, 47.0, 47.0, "READY", true)] // still used, but asked for again
    [InlineData(50.0, 23.0, 23.0, "READY", false)]
    [InlineData(50.0, 49.0, 49.0, "PENDING", true)]
    [InlineData(null, null, null, "PENDING", true)]
    [InlineData(null, null, 0.5, "UNAVAILABLE", false)] // tried half an hour ago: Steam has none
    [InlineData(null, null, 0.001, "PENDING", true)] // tried 4 seconds ago: maybe on its way
    [InlineData(null, null, 1.0, "PENDING", true)]
    public async Task The_Steam_Price_Is_Ready_Pending_Or_Unavailable(
        double? price, double? fetchedHours, double? attemptedHours, string status, bool asked)
    {
        await ChangeAsync(db => db.Set<MarketplaceProduct>().ExecuteUpdateAsync(s => s
            .SetProperty(p => p.SteamPrice, (decimal?)price)
            .SetProperty(p => p.SteamPriceFetchedAt, fetchedHours == null ? null : Now.AddHours(-fetchedHours.Value))
            .SetProperty(p => p.SteamPriceAttemptedAt, attemptedHours == null ? null : Now.AddHours(-attemptedHours.Value))));
        await using var services = Selling();

        var hint = Assert.Single((await HintsAsync(services, For(Asset))).Value!.Items);

        Assert.Equal((status, status == "READY" ? "50.00" : null), (hint.SteamPriceStatus, hint.SteamPrice));
        Assert.Equal(asked ? [Product.Id] : [], PricesAskedFor);
    }

    [Fact]
    public async Task While_Steam_Prices_Are_Off_None_Is_Awaited()
    {
        await SetAsync("marketplace.steam_price_enabled", "false");
        Steam.Items = [Item(Asset), Item("2", "M4A4 | Howl (Factory New)")];
        await using var services = Selling();

        var hints = (await HintsAsync(services, For(Asset, "2"))).Value!;

        Assert.All(hints.Items, h => Assert.Equal((null, "UNAVAILABLE"), (h.SteamPrice, h.SteamPriceStatus)));
        Assert.Empty(PricesAskedFor);
        Assert.Equal(1, await CountAsync<MarketplaceProduct>());
    }

    /// <summary>
    /// The list of viewed products is one for all sellers. Two big inventories take two
    /// shares of it, not all of it, and a product row is opened only for what is asked.
    /// </summary>
    [Fact]
    public async Task A_Big_Inventory_Takes_Its_Share_Of_The_Price_Queue_And_No_More()
    {
        Steam.Items = Enumerable.Range(1, 60).Select(i => Item($"{i}", $"Skin {i} | Test (Field-Tested)"))
            .Append(Item("100", tradeable: false, name: "Skin 100 | Test (Field-Tested)")).ToList();
        await using var services = Selling();

        var page = await HintsAsync(services, For([.. Enumerable.Range(1, 60).Select(i => $"{i}"), "100"]));
        await HintsAsync(services, For([.. Enumerable.Range(21, 40).Select(i => $"{i}")]));

        Assert.Equal(20, PricesAskedFor.Distinct().Count());
        Assert.Equal(21, await CountAsync<MarketplaceProduct>());
        Assert.All(page.Value!.Items.Take(60), h => Assert.Equal("PENDING", h.SteamPriceStatus));
        // An item that cannot be sold opens no page for its product.
        Assert.Equal("UNAVAILABLE", page.Value.Items[^1].SteamPriceStatus);
        await using (var db = CreateContext())
        {
            var asked = await db.Set<MarketplaceProduct>().Where(p => PricesAskedFor.Contains(p.Id)).Select(p => p.MarketHashName).ToListAsync();
            // What stands first on the page.
            Assert.Equal(Enumerable.Range(1, 20).Select(i => $"Skin {i} | Test (Field-Tested)").Order(), asked.Order());
        }

        Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await HintsAsync(services, For([.. Enumerable.Range(21, 40).Select(i => $"{i}")]));
        Assert.Equal(40, PricesAskedFor.Distinct().Count());
    }

    [Fact]
    public async Task A_Hint_Request_Names_Items_Or_Listings_And_At_Most_A_Hundred()
    {
        await using var services = Selling();
        PriceHintsRequest?[] requests =
        [
            null, new(null, null), new([], null), new(null, []), new([Asset], [Guid.NewGuid()]),
            For([.. Enumerable.Range(1, 101).Select(i => $"{i}")]),
            For([.. Enumerable.Range(1, 101).Select(_ => Guid.NewGuid())]),
        ];
        foreach (var request in requests)
            Assert.Equal("VALIDATION_ERROR", (await HintsAsync(services, request)).Refusal?.Code);
    }

    // ---------------- both ----------------

    [Fact]
    public async Task Closed_Suspended_Or_Gone_Nothing_Is_Shown_Or_Asked()
    {
        await using var services = Selling();
        async Task AssertRefusedAsync(string? code, bool gone = false)
        {
            var (inventory, hints) = (await InventoryAsync(services), await HintsAsync(services, For(Asset)));
            Assert.Equal((code, gone), (inventory.Refusal?.Code, inventory.AccountGone));
            Assert.Equal((code, gone), (hints.Refusal?.Code, hints.AccountGone));
            Assert.Null(inventory.Value);
            Assert.Null(hints.Value);
        }

        await SetAsync("marketplace.enabled", "false");
        await AssertRefusedAsync("MARKETPLACE_CLOSED");
        await SetAsync("marketplace.enabled", "true");
        await ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, Now));
        await AssertRefusedAsync("ACCOUNT_SUSPENDED");
        await ChangeSellerAsync(u => (u.IsDeactivated, u.DeactivatedAt) = (true, Now));
        await AssertRefusedAsync(null, gone: true);

        Assert.Empty(Steam.Reads);
        Assert.Empty(PricesAskedFor);
        Assert.Equal(0, TradeProbe.Asked);
    }

    /// <summary>A list that may be short is shown, and the page can say that something may be missing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Page_Knows_Whether_The_List_Is_Complete(bool isComplete)
    {
        (Steam.Items, Steam.IsComplete) = ([Item(Asset)], isComplete);
        await using var services = Selling();

        var page = (await InventoryAsync(services)).Value!;

        Assert.Equal(isComplete, page.InventoryComplete);
        Assert.Equal(Asset, Assert.Single(page.Items).AssetId);
    }

    /// <summary>
    /// Somebody holds the seller's row longer than a query waits: all four answer "busy,
    /// try again", as they do for a deadlock, and nothing was done.
    /// </summary>
    [Fact]
    public async Task An_Account_Row_Held_Too_Long_Is_Busy()
    {
        var closed = await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED);
        // Only the read of the held row is hurried, and only while it is held.
        await using var services = Selling(null, new ShortWait("[MarketplaceAccounts]"));
        await using var unhurried = Selling();
        await using (var holder = CreateContext())
        {
            await using var transaction = await holder.Database.BeginTransactionAsync();
            await holder.Set<MarketplaceAccount>().Where(a => a.UserId == Seller.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.LockedAt, Now));

            var inventory = await InventoryAsync(services);
            var hints = await HintsAsync(services, For(closed.Id));
            var publish = await PublishAsync(services, (Asset, "50"));
            var reopen = await ReopenAsync(services, closed.Id);

            Assert.Equal(("MARKET_BUSY", 5), (inventory.Refusal?.Code, inventory.RetryAfterSeconds));
            Assert.Equal(("MARKET_BUSY", 5), (hints.Refusal?.Code, hints.RetryAfterSeconds));
            Assert.Equal(("MARKET_BUSY", 5), (publish.Refusal?.Code, publish.RetryAfterSeconds));
            Assert.Equal(("MARKET_BUSY", 5), (reopen.Refusal?.Code, reopen.RetryAfterSeconds));
        }

        Assert.Empty(Steam.Reads);
        Assert.Equal(0, TradeProbe.Asked);
        Assert.Equal(MarketplaceListingStatus.CLOSED, Assert.Single(await ListingsAsync()).Status);
        Assert.NotNull((await HintsAsync(unhurried, For(closed.Id))).Value);
    }

    /// <summary>Only a wait that ran out is "busy"; any other database error stays an error.</summary>
    [Fact]
    public async Task Another_Database_Error_Is_Not_Called_Busy()
    {
        await using var services = Selling(null, new BeforeSql("[MarketplaceAccounts]", async () =>
        {
            await using var db = CreateContext();
            await db.Database.ExecuteSqlRawAsync("SELECT 1 / 0");
        }));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => InventoryAsync(services));

        Assert.Equal(8134, Assert.IsType<SqlException>(error.GetBaseException()).Number);
    }

    // ---------------- why a listing is hidden ----------------

    /// <summary>
    /// Two places know the publication rule: the query that decides and the list of
    /// reasons that explains. One change at a time, they must agree.
    /// </summary>
    [Fact]
    public async Task A_Listing_Is_Hidden_Exactly_When_There_Is_A_Reason()
    {
        await SetAsync("marketplace.tron.enabled", "true");
        await SetAsync("marketplace.tron.order_cap", "5");
        await SetAsync("wallet.payout_address_cooldown_hours", "24");
        await SetAsync("marketplace.seller_undelivered_limit", "2");
        await ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE);
        var listing = await SaveOnSaleAsync(Asset, 50m, Seller.Id);
        var review = await SaveAsync(MarketplaceSeed.SellerReview(Seller.Id));
        await using var services = Selling();

        Task Address(DateTime changedAt) => ChangeAsync(db => db.Set<UserWalletAddress>()
            .Where(a => a.UserId == Seller.Id && a.Network == BlockchainNetwork.ETHEREUM)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ChangedAt, changedAt)));
        Task Queue(DateTime? closedAt) => ChangeAsync(db => db.Set<MarketplaceNetworkState>()
            .Where(n => n.Network == BlockchainNetwork.ETHEREUM)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.QueueClosedAt, closedAt)));
        Task Accept(BlockchainNetwork network) => ChangeAsync(db => db.Set<MarketplaceListingNetwork>()
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Network, network)));

        (string? Reason, Func<Task> Do, Func<Task> Undo)[] cases =
        [
            (null, () => Task.CompletedTask, () => Task.CompletedTask),
            ("MARKETPLACE_CLOSED", () => SetAsync("marketplace.enabled", "false"), () => SetAsync("marketplace.enabled", "true")),
            ("NO_RESPONSE", () => ChangeAccountAsync(a => a.NoResponseSince = Now), () => ChangeAccountAsync(a => a.NoResponseSince = null)),
            ("INVENTORY_PRIVATE", () => ChangeAccountAsync(a => a.InventoryPrivateSince = Now), () => ChangeAccountAsync(a => a.InventoryPrivateSince = null)),
            ("NOT_SELLING", () => ChangeAccountAsync(a => a.IsSelling = false), () => ChangeAccountAsync(a => a.IsSelling = true)),
            ("SALES_BAN", () => ChangeAccountAsync(a => a.SalesBannedUntil = Now.AddMinutes(1)), () => ChangeAccountAsync(a => a.SalesBannedUntil = Now)),
            (null, () => Task.CompletedTask, () => ChangeAccountAsync(a => a.SalesBannedUntil = null)),
            ("SELLER_REVIEW", () => ChangeAccountAsync(a => a.ActiveSellerReviewId = review.Id), () => ChangeAccountAsync(a => a.ActiveSellerReviewId = null)),
            ("ACCOUNT_CONDITION", () => ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.NOT_ELIGIBLE), () => ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.UNKNOWN)),
            ("ACCOUNT_CONDITION", () => Task.CompletedTask, () => ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE)),
            ("ACCOUNT_CONDITION", () => ChangeSellerAsync(u => u.MobileAuthenticatorVerified = false), () => ChangeSellerAsync(u => u.MobileAuthenticatorVerified = true)),
            ("ACCOUNT_CONDITION", () => ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, Now)), () => ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (false, null))),
            ("PAYOUT_ADDRESS_COOLDOWN", () => Address(Now.AddHours(-23)), () => Address(Now.AddHours(-24))),
            (null, () => Task.CompletedTask, () => Task.CompletedTask), // exactly over
            ("CONGESTED", () => Queue(Now), () => Queue(null)),
            ("NO_SELLABLE_NETWORK", () => SetAsync("marketplace.ethereum.enabled", "false"), () => SetAsync("marketplace.ethereum.enabled", "true")),
            (null, () => Accept(BlockchainNetwork.TRON), () => Task.CompletedTask),
            ("NO_SELLABLE_NETWORK", () => SetAsync("blockchain.tron.min_transaction_amount_usdt", "50.01"), () => SetAsync("blockchain.tron.min_transaction_amount_usdt", "50")),
            (null, () => SaveAsync(MarketplaceSeed.Sale(Seller.Id, TransactionStatus.SELLER_CONFIRMED, TransactionChannel.MARKETPLACE)), () => Task.CompletedTask),
            ("ORDER_LIMIT", () => SaveAsync(MarketplaceSeed.Sale(Seller.Id, TransactionStatus.PAYMENT_RECEIVED, TransactionChannel.MARKETPLACE)), () => Task.CompletedTask),
        ];

        for (var i = 0; i < cases.Length; i++)
        {
            var (reason, change, undo) = cases[i];
            await change();
            await using var scope = services.CreateAsyncScope();
            var terms = await scope.ServiceProvider.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
            var conditions = scope.ServiceProvider.GetRequiredService<ISellerConditions>();
            var reasons = HiddenReasons.Of(
                (await conditions.ReadAsync(Seller.Id, terms, default))!, await conditions.ReadAddressesAsync(Seller.Id, default),
                50m, (await ListingsAsync()).Single().Networks.Select(n => n.Network).ToList(), terms);
            var isVisible = await scope.ServiceProvider.GetRequiredService<IListingPublication>()
                .PublishedListings(terms).AnyAsync(l => l.Listing.Id == listing.Id);

            Assert.True((reason is null ? [] : new[] { reason }).SequenceEqual(reasons), $"case {i} {reason}: {string.Join(',', reasons)}");
            Assert.True(isVisible == (reason is null), $"case {i} {reason}: visible {isVisible}");
            await undo();
        }
    }

    private Task<MarketplaceListing> SaveOnSaleAsync(
        string asset, decimal price, Guid sellerId, Action<MarketplaceListing>? change = null)
    {
        var listing = Listing(asset);
        (listing.Price, listing.SellerId) = (price, sellerId);
        listing.Networks.Add(new MarketplaceListingNetwork { ListingId = listing.Id, Network = BlockchainNetwork.ETHEREUM });
        change?.Invoke(listing);
        return SaveAsync(listing);
    }
}
