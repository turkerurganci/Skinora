using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Notifications;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T191 (2, 5, 8) — the seller's overview (MK13), own listings (MK14) and U3's count.</summary>
public class SellerPanelTests : SellerPanelTestBase
{
    private static readonly string[] SellerWide =
    [
        "MARKETPLACE_CLOSED", "NO_RESPONSE", "INVENTORY_PRIVATE", "NOT_SELLING", "ORDER_LIMIT", "SALES_BAN",
        "SELLER_REVIEW", "ACCOUNT_CONDITION",
    ];

    /// <summary>
    /// Criterion 2 and 5: every reason of 07 §13.6 is made alone, seen in both answers, and
    /// taken away again; the publication rule agrees each time, and no job runs.
    /// </summary>
    [Fact]
    public async Task Every_Reason_Shows_Alone_And_Ends_By_Itself()
    {
        var listing = await OnSaleAsync();
        var review = await SaveAsync(MarketplaceSeed.SellerReview(Seller.Id));
        await SetAsync("marketplace.seller_undelivered_limit", "1");
        await using var services = Panel();
        Task Address(DateTime changedAt) => ChangeAsync(db => db.Set<UserWalletAddress>()
            .Where(a => a.UserId == Seller.Id && a.Network == BlockchainNetwork.ETHEREUM)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ChangedAt, changedAt)));
        Task Queue(DateTime? closedAt) => ChangeAsync(db => db.Set<MarketplaceNetworkState>()
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.QueueClosedAt, closedAt)));

        (string Reason, string? Condition, Func<Task> Do, Func<Task> Undo)[] cases =
        [
            ("MARKETPLACE_CLOSED", null, () => SetAsync("marketplace.enabled", "false"), () => SetAsync("marketplace.enabled", "true")),
            ("NO_RESPONSE", null, () => ChangeAccountAsync(a => a.NoResponseSince = Now), () => ChangeAccountAsync(a => a.NoResponseSince = null)),
            ("INVENTORY_PRIVATE", null, () => ChangeAccountAsync(a => a.InventoryPrivateSince = Now), () => ChangeAccountAsync(a => a.InventoryPrivateSince = null)),
            ("NOT_SELLING", null, () => ChangeAccountAsync(a => a.IsSelling = false), () => ChangeAccountAsync(a => a.IsSelling = true)),
            ("ORDER_LIMIT", null, () => SaveSaleAsync(TransactionStatus.SELLER_CONFIRMED), () => ChangeAsync(db => db.Set<Transaction>().ExecuteDeleteAsync())),
            ("SALES_BAN", null, () => ChangeAccountAsync(a => a.SalesBannedUntil = Now.AddHours(1)), () => { Clock.Advance(TimeSpan.FromHours(1)); return Task.CompletedTask; }),
            ("SELLER_REVIEW", null, () => ChangeAccountAsync(a => a.ActiveSellerReviewId = review.Id), () => ChangeAccountAsync(a => a.ActiveSellerReviewId = null)),
            ("ACCOUNT_CONDITION", "STEAM_ACCOUNT_LIMITED", () => ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.NOT_ELIGIBLE), () => Task.CompletedTask),
            ("ACCOUNT_CONDITION", "STEAM_ACCOUNT_TOO_NEW", () => ChangeSellerAsync(u => u.SteamAccountCreatedAt = Now.AddDays(-1)), () => ChangeSellerAsync(u => u.SteamAccountCreatedAt = Now.AddYears(-5))),
            ("ACCOUNT_CONDITION", "STEAM_UNAVAILABLE", () => ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.UNKNOWN), () => ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE)),
            ("ACCOUNT_CONDITION", "MOBILE_AUTHENTICATOR_REQUIRED", () => ChangeSellerAsync(u => u.MobileAuthenticatorVerified = false), () => ChangeSellerAsync(u => u.MobileAuthenticatorVerified = true)),
            ("ACCOUNT_CONDITION", "ACCOUNT_SUSPENDED", () => ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, Now)), () => ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (false, null))),
            ("ACCOUNT_CONDITION", "ACCOUNT_FLAGGED", () => FlagAsync(Seller.Id), () => ChangeAsync(db => db.Set<Skinora.Fraud.Domain.Entities.FraudFlag>().ExecuteDeleteAsync())),
            ("PAYOUT_ADDRESS_COOLDOWN", null, () => Address(Now.AddHours(-10)), () => { Clock.Advance(TimeSpan.FromHours(14)); return Task.CompletedTask; }),
            ("CONGESTED", null, () => Queue(Now), () => Queue(null)),
            ("NO_SELLABLE_NETWORK", null, () => SetAsync("marketplace.ethereum.enabled", "false"), () => SetAsync("marketplace.ethereum.enabled", "true")),
        ];
        // Nothing of the list in 07 §13.6 is missing here; SELLER_REVIEW_REJECTED is below.
        Assert.Equal(
            SellerWide.Concat(["PAYOUT_ADDRESS_COOLDOWN", "CONGESTED", "NO_SELLABLE_NETWORK"]).Order(),
            cases.Select(c => c.Reason).Distinct().Order());

        async Task CheckAsync(string? reason, string? condition, string step)
        {
            var row = Assert.Single(Value(await ListAsync(services)).Items);
            var overview = Value(await OverviewAsync(services));
            Assert.True((reason is null ? [] : new[] { reason }).SequenceEqual(row.HiddenReasons),
                $"{step}: {string.Join(',', row.HiddenReasons)}");
            Assert.Equal((await VisibleAsync(services)).Count == 1, reason is null);
            Assert.Equal(reason is null ? "50.00" : "0.00", overview.ListedValue);
            var isWide = reason is not null && (SellerWide.Contains(reason) || reason == "CONGESTED");
            Assert.Equal(isWide ? [reason!] : [], overview.HiddenReasons.Select(r => r.Code));
            if (!isWide) return;
            var wide = overview.HiddenReasons[0];
            Assert.Equal(condition is null ? [] : [condition], wide.Conditions);
            Assert.Equal(reason is "NO_RESPONSE" or "INVENTORY_PRIVATE", wide.CanReopen);
            Assert.Equal(reason == "SALES_BAN" ? Now.AddHours(1) : null, wide.Until);
            Assert.Equal(reason == "ORDER_LIMIT" ? 1 : null, wide.Count);
        }

        await CheckAsync(null, null, "start");
        foreach (var (reason, condition, change, undo) in cases)
        {
            await change();
            await CheckAsync(reason, condition, $"{reason} {condition}");
            Assert.Equal(listing.Id, Assert.Single(Value(await ListAsync(services, "HIDDEN")).Items).ListingId);
            Assert.Empty(Value(await ListAsync(services, "ON_SALE")).Items);
            await undo();
        }
        await CheckAsync(null, null, "end");
        Assert.Empty(Steam.Reads);
    }

    [Fact]
    public async Task Several_Reasons_Come_Together()
    {
        await OnSaleAsync();
        var review = await SaveAsync(MarketplaceSeed.SellerReview(Seller.Id));
        await ChangeAsync(db => db.Set<MarketplaceReview>().ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Status, MarketplaceReviewStatus.REJECTED).SetProperty(r => r.DecidedAt, Now)
            .SetProperty(r => r.DecidedByAdminId, Buyer.Id).SetProperty(r => r.DecisionNote, "no")));
        await ChangeAccountAsync(a =>
        {
            (a.NoResponseSince, a.InventoryPrivateSince, a.IsSelling) = (Now, Now, false);
            (a.SalesBannedUntil, a.ActiveSellerReviewId) = (Now.AddHours(1), review.Id);
        });
        await ChangeSellerAsync(u => (u.MobileAuthenticatorVerified, u.IsSuspended, u.SuspendedAt) = (false, true, Now));
        await SetAsync("marketplace.ethereum.enabled", "false");
        await using var services = Panel();

        string[] wide = ["NO_RESPONSE", "INVENTORY_PRIVATE", "NOT_SELLING", "SALES_BAN", "SELLER_REVIEW_REJECTED", "ACCOUNT_CONDITION"];
        var overview = Value(await OverviewAsync(services));
        Assert.Equal(wide, overview.HiddenReasons.Select(r => r.Code));
        Assert.Equal(["ACCOUNT_SUSPENDED", "MOBILE_AUTHENTICATOR_REQUIRED"], overview.HiddenReasons[^1].Conditions);
        Assert.Equal(wide.Append("NO_SELLABLE_NETWORK"), Assert.Single(Value(await ListAsync(services)).Items).HiddenReasons);
    }

    /// <summary>One listing on a network without room is that listing's matter; the panel says it when it is all of them.</summary>
    [Fact]
    public async Task Congestion_Is_The_Sellers_Only_When_It_Hides_Everything()
    {
        await OnSaleAsync("101");
        var onTron = await OnSaleAsync("102", change: l =>
        {
            l.Networks.Clear();
            l.Networks.Add(new MarketplaceListingNetwork { ListingId = l.Id, Network = BlockchainNetwork.TRON });
        });
        await ChangeAsync(db => db.Set<UserWalletAddress>().Where(a => a.UserId == Seller.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ChangedAt, Now.AddDays(-30))));
        await SetAsync("marketplace.tron.order_cap", "10");
        await SetAsync("marketplace.tron.enabled", "true");
        await ChangeAsync(db => db.Set<MarketplaceNetworkState>().Where(n => n.Network == BlockchainNetwork.ETHEREUM)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.QueueClosedAt, Now)));
        await using var services = Panel();

        Assert.Equal([onTron.Id], await VisibleAsync(services));
        Assert.Empty(Value(await OverviewAsync(services)).HiddenReasons);
        await RemoveAsync(services, onTron.Id);
        Assert.Equal("CONGESTED", Assert.Single(Value(await OverviewAsync(services)).HiddenReasons).Code);
    }

    [Fact]
    public async Task The_Overview_Counts_What_The_Seller_Has()
    {
        await MakeBuyerASellerAsync();
        await OnSaleAsync("101", 40m);
        await OnSaleAsync("102", 60.50m);
        await InReviewAsync("103");
        await OnSaleAsync("104", change: l => l.ExpiresAt = Now);
        await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED, "105");
        await OnSaleAsync("201", 500m, Buyer.Id);
        var (_, late) = await SaveReservedAsync(asset: "106");
        var (_, early) = await SaveReservedAsync(asset: "107");
        var (_, frozen) = await SaveReservedAsync(asset: "108");
        await ChangeAsync(async db =>
        {
            (await db.Set<MarketplaceOrder>().SingleAsync(o => o.Id == early.Id)).ApprovalDeadline = Now.AddMinutes(5);
            var stopped = await db.Set<MarketplaceOrder>().SingleAsync(o => o.Id == frozen.Id);
            (stopped.ApprovalDeadline, stopped.TimeoutFrozenAt, stopped.TimeoutFreezeReason, stopped.TimeoutRemainingSeconds) =
                (Now.AddMinutes(-60), Now.AddMinutes(-90), TimeoutFreezeReason.MAINTENANCE, 900);
        });
        await SaveSaleAsync(TransactionStatus.ITEM_DELIVERED, price: 310m);
        await SaveSaleAsync(TransactionStatus.ITEM_DELIVERED, price: 12.25m);
        await SaveSaleAsync(TransactionStatus.ITEM_DELIVERED, TransactionChannel.P2P, price: 1000m);
        await SaveSaleAsync(TransactionStatus.COMPLETED, price: 2000m);
        await SaveSaleAsync(TransactionStatus.PAYMENT_RECEIVED, price: 70m, sellerId: Buyer.Id, buyerId: Seller.Id);
        await ChangeAccountAsync(a => (a.ApprovalSampleCount, a.AverageApprovalSeconds) = (3, 540));
        await ChangeSellerAsync(u => (u.CompletedTransactionCount, u.SuccessfulTransactionRate) = (24, 0.98m));
        await using var services = Panel(s => s.Replace(ServiceDescriptor.Singleton(Mock.Of<IExternalNotificationReach>(r =>
            r.HasChannelAsync(Seller.Id, It.IsAny<CancellationToken>()) == Task.FromResult(true)))));

        var overview = Value(await OverviewAsync(services));

        Assert.Equal(
            [
                new(early.Id, $"SK-{early.Number}", "AK-47 | Redline", 300),
                new(frozen.Id, $"SK-{frozen.Number}", "AK-47 | Redline", 900),
                new(late.Id, $"SK-{late.Number}", "AK-47 | Redline", 1800),
            ],
            overview.PendingOrders);
        Assert.Equal(("100.50", "322.25"), (overview.ListedValue, overview.AwaitingSettlementTotal));
        Assert.Equal((540, 4.9m, true, true),
            (overview.AverageApprovalSeconds, overview.ReputationScore, overview.HasExternalNotificationChannel, overview.IsSelling));
        // Two on sale, one in review, three reserved (those have no network row here).
        Assert.Equal((6, 3 + 2 + 1), (overview.ListingCount, overview.OpenOrderCount));
        Assert.Equal([new NetworkListingCountDto("ETHEREUM", 3)], overview.ListingCountByNetwork);
    }

    /// <summary>07 §13.6 — delivered and settled is on its way to be paid (MK16), no longer waiting to become final.</summary>
    [Fact]
    public async Task Only_A_Sale_Not_Settled_Yet_Is_Waiting_For_It()
    {
        await SaveSaleAsync(TransactionStatus.ITEM_DELIVERED, price: 310m);
        await SaveSaleAsync(TransactionStatus.ITEM_DELIVERED, price: 120m, settledAt: Now.AddHours(-1));
        await SaveSaleAsync(TransactionStatus.COMPLETED, price: 70m, settledAt: Now.AddDays(-1));
        await using var services = Panel();

        Assert.Equal("310.00", Value(await OverviewAsync(services)).AwaitingSettlementTotal);
    }

    /// <summary>Both sides of the orders and of the sales, each while it runs (04 §7.15).</summary>
    [Fact]
    public async Task Open_Orders_Are_Those_Bought_Too()
    {
        await MakeBuyerASellerAsync();
        var bought = await OnSaleAsync("201", sellerId: Buyer.Id);
        var order = Order(bought);
        (order.SellerId, order.BuyerId) = (Buyer.Id, Seller.Id);
        await SaveAsync(order);
        await using var services = Panel();

        var overview = Value(await OverviewAsync(services));

        Assert.Equal(1, overview.OpenOrderCount);
        // It waits for somebody else's answer.
        Assert.Empty(overview.PendingOrders);
    }

    /// <summary>Never sold here: nothing is wrong, and nothing is asked of him.</summary>
    [Fact]
    public async Task A_User_Without_Listings_Has_An_Empty_Panel()
    {
        await ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.UNKNOWN);
        await using var services = Panel();

        var overview = Value(await OverviewAsync(services));

        Assert.Empty(overview.HiddenReasons);
        Assert.Empty(overview.PendingOrders);
        Assert.Equal((0, 0, "0.00"), (overview.ListingCount, overview.OpenOrderCount, overview.ListedValue));
        Assert.Empty(Value(await ListAsync(services)).Items);
    }

    // ---------------- MK14 ----------------

    [Fact]
    public async Task Each_Listing_Is_In_One_List_With_Its_Own_Story()
    {
        await MakeBuyerASellerAsync();
        await OnSaleAsync("201", 51m, Buyer.Id);
        var onSale = await OnSaleAsync("101");
        var (reserved, order) = await SaveReservedAsync(asset: "102");
        var hidden = await OnSaleAsync("103", 52m, change: l => l.Networks.Clear());
        var inReview = await InReviewAsync("104");
        var overdue = await OnSaleAsync("105", change: l => l.ExpiresAt = Now);
        var expired = await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED, "106");
        var rejected = await SaveClosedAsync(MarketplaceListingCloseReason.REVIEW_REJECTED, "107");
        var replaced = await SaveClosedAsync(MarketplaceListingCloseReason.SELLER_REMOVED, "101");
        await using var services = Panel();

        async Task<Dictionary<Guid, SellerListingDto>> InAsync(string? state) =>
            Value(await ListAsync(services, state)).Items.ToDictionary(l => l.ListingId);
        var all = await InAsync(null);
        var lists = new[] { await InAsync("ON_SALE"), await InAsync("HIDDEN"), await InAsync("IN_REVIEW"), await InAsync("CLOSED") };
        Assert.Equal([onSale.Id, reserved.Id], lists[0].Keys.Order(Comparer<Guid>.Create((a, _) => a == onSale.Id ? -1 : 1)));
        Assert.Equal([hidden.Id], lists[1].Keys);
        Assert.Equal([inReview.Id], lists[2].Keys);
        Assert.Equal(new HashSet<Guid> { overdue.Id, expired.Id, rejected.Id, replaced.Id }, lists[3].Keys.ToHashSet());
        Assert.Equal(all.Count, lists.Sum(l => l.Count));

        var row = all[onSale.Id];
        Assert.Equal(("101", "AK-47 | Redline", "FIELD_TESTED", 0.2m, "ACTIVE", true), (
            row.AssetId, row.Name, row.Exterior, row.Wear, row.Status, row.IsCheapest));
        Assert.Equal(("50.00", "51.00", onSale.ExpiresAt), (row.Price, row.CheapestOtherPrice, row.ExpiresAt));
        Assert.Equal(["ETHEREUM"], row.Networks);
        Assert.Equal(("RESERVED", order.Id), (all[reserved.Id].Status, all[reserved.Id].ActiveOrderId));
        // Hidden, so it is nobody's cheapest offer; nor is a dearer one.
        Assert.False(all[hidden.Id].IsCheapest);
        Assert.Equal(["NO_SELLABLE_NETWORK"], all[hidden.Id].HiddenReasons);
        // The job has not come by; it is over all the same.
        Assert.Equal(("CLOSED", "EXPIRED", true), Closed(all[overdue.Id]));
        Assert.Equal(("CLOSED", "EXPIRED", true), Closed(all[expired.Id]));
        Assert.Equal(("CLOSED", "REVIEW_REJECTED", false), Closed(all[rejected.Id]));
        Assert.Equal("note", all[rejected.Id].CloseNote);
        // Its item is on sale again in another listing.
        Assert.Equal(("CLOSED", "SELLER_REMOVED", false), Closed(all[replaced.Id]));
        Assert.DoesNotContain(all.Values, l => l.AssetId == "201");

        await SetAsync("marketplace.enabled", "false");
        Assert.All((await InAsync(null)).Values, l => Assert.Equal((null, null), (l.IsCheapest, l.CheapestOtherPrice)));

        static (string, string?, bool) Closed(SellerListingDto l) => (l.Status, l.CloseReason, l.CanReopen);
    }

    /// <summary>07 §13.6 — "can be opened again" says what MK12 would.</summary>
    [Fact]
    public async Task What_Is_Being_Sold_Privately_Cannot_Be_Opened_Again()
    {
        var listing = await SaveClosedAsync(MarketplaceListingCloseReason.MOVED_TO_PRIVATE_SALE);
        await SaveSaleAsync(TransactionStatus.CREATED, TransactionChannel.P2P, Asset);
        await using var services = Panel();

        async Task<bool> CanReopenAsync() => Assert.Single(Value(await ListAsync(services)).Items).CanReopen;
        Assert.False(await CanReopenAsync());
        Assert.Equal("ITEM_IN_PRIVATE_SALE", (await ReopenOneAsync(services, listing.Id)).Reason);

        await ChangeAsync(db => db.Set<Transaction>().ExecuteDeleteAsync());
        await SaveSaleAsync(TransactionStatus.CANCELLED_BUYER, TransactionChannel.P2P, Asset);
        Assert.True(await CanReopenAsync());
        Assert.Equal("PUBLISHED", (await ReopenOneAsync(services, listing.Id)).Outcome);
    }

    [Fact]
    public async Task A_Dearer_Offer_Is_Not_The_Cheapest()
    {
        await MakeBuyerASellerAsync();
        await OnSaleAsync("201", 49.99m, Buyer.Id);
        await OnSaleAsync();
        await using var services = Panel();

        Assert.False(Assert.Single(Value(await ListAsync(services)).Items).IsCheapest);
    }

    /// <summary>07 §13.5 "Sonuç gelmezse": which of these items did go on sale?</summary>
    [Fact]
    public async Task Items_Are_Looked_Up_Among_The_Sellers_Own()
    {
        await MakeBuyerASellerAsync();
        var own = await OnSaleAsync("101");
        await OnSaleAsync("102");
        await OnSaleAsync("201", sellerId: Buyer.Id);
        await using var services = Panel();

        Assert.Equal(own.Id, Assert.Single(Value(await ListAsync(services, assetIds: "101,201,999")).Items).ListingId);
        Assert.Empty(Value(await ListAsync(services, "CLOSED", "101")).Items);
    }

    [Fact]
    public async Task Pages_Do_Not_Overlap()
    {
        foreach (var asset in new[] { "101", "102", "103" }) await OnSaleAsync(asset);
        await using var services = Panel();

        var pages = new[] { "1", "2" };
        var seen = new List<Guid>();
        foreach (var page in pages)
        {
            var answer = Value(await ListAsync(services, page: page, pageSize: "2"));
            Assert.Equal((3, 2), (answer.TotalCount, answer.PageSize));
            seen.AddRange(answer.Items.Select(i => i.ListingId));
        }
        Assert.Equal(3, seen.Distinct().Count());
        Assert.Equal(3, seen.Count);
    }

    [Theory]
    [InlineData("SOLD", null)]
    [InlineData("1", null)]
    [InlineData(null, "12a")]
    [InlineData(null, "1,,2")]
    public async Task An_Unknown_Filter_Is_Refused(string? state, string? assetIds)
    {
        await using var services = Panel();

        Assert.Equal("VALIDATION_ERROR", (await ListAsync(services, state, assetIds)).Refusal?.Code);
        Assert.Equal("VALIDATION_ERROR", (await ListAsync(
            services, assetIds: string.Join(',', Enumerable.Range(1, 101)))).Refusal?.Code);
    }

    // ---------------- U3 ----------------

    [Fact]
    public async Task A_New_Payout_Address_Counts_The_Listings_It_Holds_Back()
    {
        await using var services = Panel();
        Task<int?> CountAsync(BlockchainNetwork network = BlockchainNetwork.ETHEREUM) =>
            WithAsync<IPayoutAddressListingImpact, int?>(services, s => s.CountAsync(Seller.Id, network, default));
        Task ChangedAsync(DateTime at) => ChangeAsync(db => db.Set<UserWalletAddress>()
            .Where(a => a.UserId == Seller.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ChangedAt, at)));
        await ChangedAsync(Now);

        await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED, "100");
        await OnSaleAsync("104", change: l => l.ExpiresAt = Now);
        Assert.Null(await CountAsync());

        await OnSaleAsync("101");
        await InReviewAsync("102");
        await OnSaleAsync("103", change: l => l.Networks.Clear());
        Assert.Equal(2, await CountAsync());
        // Not open on the marketplace: it held nothing back.
        Assert.Equal(0, await CountAsync(BlockchainNetwork.TRON));

        await ChangedAsync(Now.AddDays(-2));
        Assert.Equal(0, await CountAsync());

        await ChangedAsync(Now);
        await SetAsync("marketplace.enabled", "false");
        Assert.Null(await CountAsync());
    }

    /// <summary>O1 — somebody holds the listings: the answer about the address does not wait for them.</summary>
    [Fact]
    public async Task A_Count_That_Takes_Too_Long_Is_Left_Out()
    {
        await OnSaleAsync();
        await using var services = Panel();
        Task<int?> CountAsync(CancellationToken cancellationToken = default) =>
            WithAsync<IPayoutAddressListingImpact, int?>(
                services, s => s.CountAsync(Seller.Id, BlockchainNetwork.ETHEREUM, cancellationToken));
        await using (var other = CreateContext())
        {
            await using var held = await other.Database.BeginTransactionAsync();
            await other.Set<MarketplaceListing>().ExecuteUpdateAsync(s => s.SetProperty(l => l.Price, 51m));
            var watch = System.Diagnostics.Stopwatch.StartNew();

            Assert.Null(await CountAsync());

            Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(15));
            // The request itself is over: that is not the count's to swallow.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CountAsync(new CancellationToken(canceled: true)));
        }
        Assert.Equal(0, await CountAsync());
    }

    /// <summary>O1 — the address is saved; the marketplace may not turn that into an error.</summary>
    [Fact]
    public async Task A_Fault_While_Counting_Is_Not_The_Address_Pages()
    {
        await OnSaleAsync();
        await using var services = Panel(null, new BeforeSql("[MarketplaceListings]", () => throw new InvalidOperationException()));

        Assert.Null(await WithAsync<IPayoutAddressListingImpact, int?>(
            services, s => s.CountAsync(Seller.Id, BlockchainNetwork.ETHEREUM, default)));
    }
}
