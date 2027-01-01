using Microsoft.EntityFrameworkCore;
using Skinora.Fraud.Domain.Entities;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Shared.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T193 (⚠ PARA) — "Buy" (03 §13.5): what lets an order through, what stops it, and that
/// both are asked again under the lock. The limits are in <see cref="BuyerLimitTests"/>.
/// </summary>
public class OrderPlacerTests : BuyingTestBase
{
    [Fact]
    public async Task An_Order_Reserves_The_Listing_And_Tells_The_Seller()
    {
        await using var services = Buying();

        var view = Placed(await BuyAsync(services));

        var order = await AssertOneOrderAsync();
        Assert.Equal((order.Id, MarketplaceOrderStatus.AWAITING_SELLER), (view.OrderId, order.Status));
        Assert.Equal(("BUYER", "AWAITING_SELLER", $"SK-{order.Number}"), (view.Role, view.Stage, view.Number));
        Assert.Equal((1800, false, false), (view.RemainingSeconds, view.IsFrozen, view.IsExtended));
        Assert.Equal(("50.00", "1.00", "0.00", "51.00", "ETHEREUM"),
            (view.Price, view.CommissionAmount, view.NetworkFeeAmount, view.TotalAmount, view.Network));
        Assert.Equal(["WITHDRAW"], view.Actions);
        Assert.Equal("ORDER_CREATED", Assert.Single(view.Log).Code);
        Assert.Equal((5, null), (view.RemainingWithdrawals, view.SellerReceives));
        Assert.Equal(("ak-47-redline-field-tested", 412), (view.Item.ItemSlug, view.Item.PaintSeed));
        Assert.InRange(order.Number, 10_000, 99_999_999);

        // Not a word about the buyer: the seller learns who it is by approving.
        var told = Assert.Single(Published<MarketplaceOrderCreatedEvent>());
        Assert.Equal((order.Id, Seller.Id, Redline, 30, Now),
            (told.OrderId, told.SellerId, told.ItemName, told.ApprovalTimeoutMinutes, told.OccurredAt));
        Assert.Equal([(Buyer.Id, Seller.Id)], Steam.Purchases);
        Assert.Equal((0, 0), (BuyMemory.TakeFailed(), BuyMemory.Running));
    }

    // ---------------- each condition of 03 §13.5 step 5 ----------------

    /// <param name="Code">Null = the order is let through all the same.</param>
    /// <param name="IsCounted">A failed attempt of the hour (02 §24.6).</param>
    /// <param name="AsksSteam">How far the request came.</param>
    /// <param name="AtTheLock">False when it cannot come up after the first look: Steam itself says it.</param>
    private sealed record Condition(
        string Name, string Code, Func<Task> Break, Func<Task> Mend, bool IsCounted = false, bool AsksSteam = false,
        bool AtTheLock = true, string? CodeAtTheLock = null);

    private IEnumerable<Condition> Conditions()
    {
        const string notAvailable = "LISTING_NOT_AVAILABLE";

        // --- The marketplace ---
        yield return new("marketplace closed", "MARKETPLACE_CLOSED",
            () => SetAsync("marketplace.enabled", "false"), () => SetAsync("marketplace.enabled", "true"));
        yield return new("queue limit", notAvailable, Network(s => s.QueueClosedAt = Now), Network(s => s.QueueClosedAt = null));
        yield return new("order cap", notAvailable, Network(s => s.OrderCapClosedAt = Now), Network(s => s.OrderCapClosedAt = null));

        // --- The listing ---
        yield return new("closed", notAvailable,
            Listing(l => (l.Status, l.CloseReason, l.ClosedAt) = (MarketplaceListingStatus.CLOSED, MarketplaceListingCloseReason.SELLER_REMOVED, Now)),
            Listing(l => (l.Status, l.CloseReason, l.ClosedAt) = (MarketplaceListingStatus.ACTIVE, null, null)));
        yield return new("in review", notAvailable,
            Listing(l => (l.Status, l.ExpiresAt) = (MarketplaceListingStatus.IN_REVIEW, null)),
            Listing(l => (l.Status, l.ExpiresAt) = (MarketplaceListingStatus.ACTIVE, Now.AddDays(30))));
        yield return new("time is up", notAvailable, Listing(l => l.ExpiresAt = Now), Listing(l => l.ExpiresAt = Now.AddDays(30)));
        yield return new("reserved by somebody", "LISTING_TAKEN",
            () => ReserveForAsync(Admin.Id), () => ReleaseAsync());
        yield return new("in a private sale", notAvailable,
            () => SaveAsync(MarketplaceSeed.Sale(Seller.Id, TransactionStatus.CREATED, TransactionChannel.P2P, Asset)),
            () => ChangeAsync(db => db.Set<Transaction>().ExecuteDeleteAsync()));

        // --- The seller ---
        yield return new("not selling", notAvailable, Account(a => a.IsSelling = false), Account(a => a.IsSelling = true));
        yield return new("sales ban", notAvailable, Account(a => a.SalesBannedUntil = Now.AddHours(1)), Account(a => a.SalesBannedUntil = Now));
        yield return new("seller review", notAvailable,
            () => SaveSellerReviewAsync(), Account(a => a.ActiveSellerReviewId = null));
        yield return new("seller cannot trade", notAvailable,
            Account(a => a.TradeEligibility = TradeEligibilitySnapshot.NOT_ELIGIBLE), Account(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE));
        yield return new("seller without authenticator", notAvailable,
            () => ChangeSellerAsync(u => u.MobileAuthenticatorVerified = false), () => ChangeSellerAsync(u => u.MobileAuthenticatorVerified = true));
        yield return new("seller suspended", notAvailable,
            () => ChangeSellerAsync(u => u.IsSuspended = true), () => ChangeSellerAsync(u => u.IsSuspended = false));
        yield return new("seller paused the account", notAvailable,
            () => ChangeSellerAsync(u => u.IsDeactivated = true), () => ChangeSellerAsync(u => u.IsDeactivated = false));
        yield return new("seller flagged", notAvailable, () => SaveAsync(Flag(Seller.Id)), Unflag);
        yield return new("seller's order limit", notAvailable,
            () => SaveSalesInHandAsync(5), () => ChangeAsync(db => db.Set<Transaction>().ExecuteDeleteAsync()));
        yield return new("payout address waits", notAvailable,
            Address(Seller, w => w.ChangedAt = Now.AddHours(-24).AddSeconds(1)), Address(Seller, w => w.ChangedAt = Now.AddHours(-24)));
        yield return new("payout address on the sanctions list", notAvailable, Sanction(SellerPayout), Sanction(null));

        // --- The total ---
        yield return new("another price", "ORDER_TOTAL_CHANGED", Listing(l => l.Price = 50.01m), Listing(l => l.Price = 50m));
        yield return new("another commission", "ORDER_TOTAL_CHANGED",
            () => SetAsync("commission_rate", "0.03"), () => SetAsync("commission_rate", "0.02"));

        // --- The buyer ---
        yield return new("suspended", "ACCOUNT_SUSPENDED",
            () => ChangeBuyerAsync(u => u.IsSuspended = true), () => ChangeBuyerAsync(u => u.IsSuspended = false));
        yield return new("flagged", "ACCOUNT_FLAGGED", () => SaveAsync(Flag(Buyer.Id)), Unflag, IsCounted: true);
        yield return new("no trade link", "BUYER_TRADE_URL_MISSING",
            () => ChangeBuyerAsync(u => u.SteamTradeUrl = null), () => ChangeBuyerAsync(u => u.SteamTradeUrl = BuyerTradeUrl), IsCounted: true);
        yield return new("somebody else's trade link", "BUYER_TRADE_URL_MISSING",
            () => ChangeBuyerAsync(u => u.SteamTradeUrl = TradeUrl), () => ChangeBuyerAsync(u => u.SteamTradeUrl = BuyerTradeUrl), IsCounted: true);
        yield return new("no refund address on the network", "BUYER_REFUND_ADDRESS_MISSING",
            Address(Buyer, w => w.Network = BlockchainNetwork.TRON), Address(Buyer, w => w.Network = BlockchainNetwork.ETHEREUM), IsCounted: true);
        yield return new("refund address of another network", "INVALID_WALLET_ADDRESS",
            Address(Buyer, w => w.Address = TronRefund), Address(Buyer, w => w.Address = BuyerRefund), IsCounted: true);
        yield return new("refund address waits", "WALLET_CHANGE_COOLDOWN_ACTIVE",
            Address(Buyer, w => w.ChangedAt = Now.AddHours(-24).AddSeconds(1)), Address(Buyer, w => w.ChangedAt = Now.AddHours(-24)), IsCounted: true);
        yield return new("refund address on the sanctions list", "SANCTIONS_MATCH", Sanction(BuyerRefund), Sanction(null), IsCounted: true);
        yield return new("Steam account too new", "STEAM_ACCOUNT_TOO_NEW",
            () => ChangeBuyerAsync(u => u.SteamAccountCreatedAt = Now.AddDays(-15).AddMinutes(1)),
            () => ChangeBuyerAsync(u => u.SteamAccountCreatedAt = Now.AddDays(-15)), IsCounted: true);
        yield return new("no authenticator", "MOBILE_AUTHENTICATOR_REQUIRED",
            Hold(new(true, false, null)), Hold(new(true, true, null)), IsCounted: true, AtTheLock: false);
        yield return new("cannot trade", "STEAM_ACCOUNT_LIMITED",
            Trade(SteamAccountLimitedProbeResult.Limited), Trade(SteamAccountLimitedProbeResult.Clear),
            IsCounted: true, AsksSteam: true, AtTheLock: false);

        // --- Not known: criterion 4, not the buyer's doing ---
        yield return new("authenticator not known", "STEAM_UNAVAILABLE",
            Hold(new(false, false, null)), Hold(new(true, true, null)), AtTheLock: false);
        yield return new("trade restriction not known", "STEAM_UNAVAILABLE",
            Trade(SteamAccountLimitedProbeResult.Unavailable), Trade(SteamAccountLimitedProbeResult.Clear),
            AsksSteam: true, AtTheLock: false);
        yield return new("no place for the reads", "MARKET_BUSY",
            Inventory(MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Busy, 17)), Inventory(null), AsksSteam: true, AtTheLock: false);
        yield return new("too many reads", "RATE_LIMIT_EXCEEDED",
            Inventory(MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.LimitReached, 17)), Inventory(null), AsksSteam: true, AtTheLock: false);
        yield return new("closed before the read", "MARKETPLACE_CLOSED",
            Inventory(MarketRead<SellerInventory>.Refused(MarketReadRefusalReason.Closed)), Inventory(null), AsksSteam: true, AtTheLock: false);

        // --- The item, by a definite answer ---
        yield return new("item gone", notAvailable, Items("999"), Items(Asset), AsksSteam: true, AtTheLock: false);
        yield return new("inventory private", notAvailable,
            Inventory(MarketRead<SellerInventory>.Of(SellerInventory.Private(Now))), Inventory(null), AsksSteam: true, AtTheLock: false);
        yield return new("no inventory at all", notAvailable,
            Inventory(MarketRead<SellerInventory>.Of(SellerInventory.NoInventory(Now))), Inventory(null), AsksSteam: true, AtTheLock: false);
    }

    /// <summary>
    /// Criterion 1. Mending puts each value on the very edge that is still allowed, and the
    /// order that ends the test needs all of them.
    /// </summary>
    [Fact]
    public async Task Each_Condition_Refuses_The_Order_And_Lets_It_Through_When_Mended()
    {
        await using var services = Buying();
        var wrong = new List<string>();
        foreach (var condition in Conditions())
        {
            await condition.Break();
            Steam.Purchases.Clear();
            var answer = await BuyAsync(services);
            var got = (answer.Refusal?.Code, BuyMemory.TakeFailed() == 1, Steam.Purchases.Count == 1);
            if (got != (condition.Code, condition.IsCounted, condition.AsksSteam)) wrong.Add($"{condition.Name}: {got}");
            await condition.Mend();
            if (await CountOwnOrdersAsync() != 0) wrong.Add($"{condition.Name}: an order was written");
        }
        Assert.Empty(wrong);
        Assert.Empty(Published<MarketplaceOrderCreatedEvent>());

        Placed(await BuyAsync(services));
        await AssertOneOrderAsync();
    }

    /// <summary>The same, when it comes up after the first look: seconds pass while Steam is read.</summary>
    [Fact]
    public async Task Each_Condition_Is_Asked_Again_Under_The_Lock()
    {
        await using var services = Buying();
        var wrong = new List<string>();
        foreach (var condition in Conditions().Where(c => c.AtTheLock))
        {
            Steam.Meanwhile = condition.Break;
            var answer = await BuyAsync(services);
            Steam.Meanwhile = null;
            var got = (answer.Refusal?.Code, BuyMemory.TakeFailed() == 1);
            if (got != (condition.CodeAtTheLock ?? condition.Code, condition.IsCounted)) wrong.Add($"{condition.Name}: {got}");
            await condition.Mend();
            if (await CountOwnOrdersAsync() != 0) wrong.Add($"{condition.Name}: an order was written");
        }
        Assert.Empty(wrong);
        Assert.Empty(Published<MarketplaceOrderCreatedEvent>());

        Placed(await BuyAsync(services));
        await AssertOneOrderAsync();
    }

    // ---------------- what does not stop it ----------------

    /// <summary>Criterion 4: the seller's approval reads it again, and no money has been asked for.</summary>
    [Theory]
    [InlineData("unavailable")]
    [InlineData("blocked")]
    [InlineData("incomplete")]
    public async Task An_Inventory_That_Was_Not_Read_Does_Not_Stop_The_Order(string what)
    {
        Steam.Answer = MarketRead<SellerInventory>.Of(what switch
        {
            "unavailable" => SellerInventory.Unavailable,
            "blocked" => SellerInventory.Blocked(60),
            _ => SellerInventory.Read([Item("999")], Now, isComplete: false),
        });
        await using var services = Buying();

        Placed(await BuyAsync(services));

        await AssertOneOrderAsync();
    }

    /// <summary>⚠ PARA — the check was about the old link; the new one could belong to an account that holds trades.</summary>
    [Fact]
    public async Task A_Trade_Link_Changed_After_The_Check_Is_Not_Used()
    {
        Steam.Meanwhile = () => ChangeBuyerAsync(u => u.SteamTradeUrl = BuyerTradeUrl.Replace("AbCd1234", "Other567"));
        await using var services = Buying();

        Assert.Equal("STEAM_UNAVAILABLE", (await BuyAsync(services)).Refusal?.Code);
        Assert.Equal((0, 0), (await CountAsync<MarketplaceOrder>(), BuyMemory.TakeFailed()));
    }

    // ---------------- the entry ----------------

    /// <summary>Criterion 10 and O5: nothing is asked, nothing is written, not even the account row.</summary>
    [Theory]
    [InlineData("marketplace.enabled", "MARKETPLACE_CLOSED")]
    [InlineData(null, "ACCOUNT_SUSPENDED")]
    public async Task Behind_A_Closed_Door_Nothing_Happens(string? setting, string code)
    {
        await ChangeAsync(db => db.Set<MarketplaceAccount>().Where(a => a.UserId == Buyer.Id).ExecuteDeleteAsync());
        if (setting is not null) await SetAsync(setting, "false");
        else await ChangeBuyerAsync(u => u.IsSuspended = true);
        await using var services = Buying();

        Assert.Equal(code, (await BuyAsync(services)).Refusal?.Code);
        Assert.Equal(code, (await BuyAsync(services, new PlaceOrderRequest(null, null, null, null, null))).Refusal?.Code);
        Assert.Equal(code, (await CheckoutAsync(services)).Refusal?.Code);

        Assert.Equal((0, 0, 0), (Steam.Purchases.Count, TradeHold.Asked, NetworkFees.Asked));
        Assert.Equal((0, 0), (await CountAsync<MarketplaceOrder>(), BuyMemory.TakeFailed()));
        if (setting is not null) Assert.Equal(1, await CountAsync<MarketplaceAccount>());
    }

    [Fact]
    public async Task An_Account_Without_A_Marketplace_Row_Gets_One_And_Buys()
    {
        await ChangeAsync(db => db.Set<MarketplaceAccount>().Where(a => a.UserId == Buyer.Id).ExecuteDeleteAsync());
        await using var services = Buying();

        Placed(await BuyAsync(services));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Closed_Account_Is_Gone(bool deleted)
    {
        await ChangeBuyerAsync(u => (u.IsDeleted, u.DeletedAt, u.IsDeactivated) = (deleted, deleted ? Now : null, !deleted));
        await using var services = Buying();

        Assert.True((await BuyAsync(services)).AccountGone);
        Assert.True((await CheckoutAsync(services)).AccountGone);
    }

    [Fact]
    public async Task Own_And_Unknown_Listings_Cannot_Be_Bought()
    {
        await using var services = Buying();

        Assert.Equal("OWN_LISTING", (await BuyAsync(services, Seller.Id)).Refusal?.Code);
        Assert.Equal("LISTING_NOT_FOUND", (await BuyAsync(services, Purchase(listingId: Guid.NewGuid()))).Refusal?.Code);
        Assert.Equal((0, 0), (Steam.Purchases.Count, BuyMemory.TakeFailed()));
    }

    public static TheoryData<string?, string?, string?> Unreadable => new()
    {
        { null, "51.00", "ETHEREUM" },
        { "50.00", null, "ETHEREUM" },
        { "", "51.00", "ETHEREUM" },
        { "50.001", "51.00", "ETHEREUM" },
        { "50.00", "51.000000000000000000000000000001", "ETHEREUM" },
        { "50,00", "51.00", "ETHEREUM" },
        { "5e1", "51.00", "ETHEREUM" },
        { "-50.00", "51.00", "ETHEREUM" },
        { " 50.00", "51.00", "ETHEREUM" },
        { "50.00", "99999999999999999999999999999999999999", "ETHEREUM" },
        { "NaN", "51.00", "ETHEREUM" },
        { "50.00", "51.00", null },
        { "50.00", "51.00", "ethereum" },
        { "50.00", "51.00", "0" },
        { "50.00", "51.00", "BITCOIN" },
    };

    [Theory]
    [InlineData("no id")]
    [InlineData("empty id")]
    [InlineData("no listing")]
    [InlineData("no body")]
    [InlineData("amounts")]
    public async Task A_Request_That_Cannot_Be_Read_Is_Not_Valid(string what)
    {
        var good = Purchase();
        IReadOnlyList<PlaceOrderRequest?> requests = what switch
        {
            "no id" => [good with { ClientRequestId = null }],
            "empty id" => [good with { ClientRequestId = Guid.Empty }],
            "no listing" => [good with { ListingId = null }],
            "no body" => [null],
            _ => Unreadable.Select(row => (PlaceOrderRequest?)(good with
            {
                ExpectedPrice = (string?)row[0],
                ExpectedTotal = (string?)row[1],
                Network = (string?)row[2],
            })).ToList(),
        };
        await using var services = Buying();

        foreach (var request in requests)
            Assert.Equal((request, "VALIDATION_ERROR"), (request, (await BuyAsync(services, request)).Refusal?.Code));
        Assert.Equal((0, 0, 0), (Steam.Purchases.Count, NetworkFees.Asked, BuyMemory.TakeFailed()));
    }

    // ---------------- networks ----------------

    [Fact]
    public async Task On_Tron_The_Fee_And_The_Tron_Addresses_Are_Fixed()
    {
        await AddTronAsync();
        await using var services = Buying();

        Placed(await BuyAsync(services, Purchase(total: "52.37", network: "TRON")));

        var order = await AssertOneOrderAsync();
        Assert.Equal((1.37m, 52.37m, 5), (order.NetworkFeeAmount, order.TotalAmount, order.PaymentGraceMinutes));
        Assert.Equal((TronPayout, TronRefund), (order.SellerPayoutAddress, order.BuyerRefundAddress));
        // A second question to the chain's service would run inside the database transaction.
        Assert.Equal(1, NetworkFees.Asked);
    }

    /// <summary>⚠ PARA — both parties have an address on each network; the chosen one's are written.</summary>
    [Fact]
    public async Task On_Ethereum_The_Tron_Addresses_Are_Not_Used()
    {
        await AddTronAsync();
        await using var services = Buying();

        Placed(await BuyAsync(services));

        var order = await AssertOneOrderAsync();
        Assert.Equal((BlockchainNetwork.ETHEREUM, 25), (order.Network, order.PaymentGraceMinutes));
        Assert.Equal((SellerPayout, BuyerRefund), (order.SellerPayoutAddress, order.BuyerRefundAddress));
    }

    /// <summary>Both are missing: the trade link is asked for first, as in 07 §13.7.</summary>
    [Fact]
    public async Task A_Buyer_Without_Anything_Is_Asked_For_The_Trade_Link_First()
    {
        await ChangeBuyerAsync(u => u.SteamTradeUrl = null);
        await Address(Buyer, w => w.Network = BlockchainNetwork.TRON)();
        await using var services = Buying();

        Assert.Equal("BUYER_TRADE_URL_MISSING", (await BuyAsync(services)).Refusal?.Code);
    }

    /// <summary>
    /// ⚠ PARA — the payout address is changed after the network was found open: the
    /// new address still waits, so no order may carry it.
    /// </summary>
    [Fact]
    public async Task A_Payout_Address_Changed_During_The_Check_Is_Not_Used()
    {
        await using var services = Buying();
        NetworkFees.Meanwhile = Address(Seller, w => w.ChangedAt = Now);

        var answer = await BuyAsync(services);

        Assert.Equal(("LISTING_NOT_AVAILABLE", 0), (answer.Refusal?.Code, Steam.Purchases.Count));
        Assert.Equal(0, await CountOwnOrdersAsync());
    }

    /// <summary>Criterion 7 with a second network: the other one stays, and the answer names it.</summary>
    [Theory]
    [InlineData("queue")]
    [InlineData("cap")]
    [InlineData("down")]
    [InlineData("switched off")]
    [InlineData("price")]
    [InlineData("payout address")]
    public async Task A_Network_That_Cannot_Be_Used_Is_Refused_And_The_Rest_Is_Named(string what)
    {
        await AddTronAsync(price: what == "price" ? 49.99m : 50m);
        await (what switch
        {
            "queue" => Network(s => s.QueueClosedAt = Now, BlockchainNetwork.TRON)(),
            "cap" => Network(s => s.OrderCapClosedAt = Now, BlockchainNetwork.TRON)(),
            "switched off" => SetAsync("marketplace.tron.enabled", "false"),
            "payout address" => ChangeAsync(db => db.Set<UserWalletAddress>()
                .Where(w => w.UserId == Seller.Id && w.Network == BlockchainNetwork.TRON).ExecuteDeleteAsync()),
            _ => Task.CompletedTask,
        });
        if (what == "down") Networks.Down = BlockchainNetwork.TRON;
        await using var services = Buying();

        var refused = await BuyAsync(services, Purchase(total: "52.37", network: "TRON"));

        Assert.Equal("NETWORK_NOT_SELLABLE", refused.Refusal?.Code);
        Assert.Equal("""{"network":"TRON","sellableNetworks":["ETHEREUM"]}""", Details(refused)!.ToJsonString());
        Assert.Equal((0, 0, 0), (Steam.Purchases.Count, NetworkFees.Asked, BuyMemory.TakeFailed()));
        var (price, total) = what == "price" ? ("49.99", "50.98") : ("50.00", "51.00");
        Placed(await BuyAsync(services, Purchase(price, total)));
    }

    // ---------------- the seller sold too much (criterion 6) ----------------

    [Fact]
    public async Task Over_The_Volume_The_Seller_Goes_To_Review_And_The_Buyer_Only_Hears_It_Is_Gone()
    {
        await SetAsync("marketplace.high_volume_order_count", "2");
        for (var i = 0; i < 3; i++) await SaveSaleAsync(TransactionChannel.P2P, Now.AddHours(-1));
        await using var services = Buying();

        var answer = await BuyAsync(services);

        Assert.Equal("LISTING_NOT_AVAILABLE", answer.Refusal?.Code);
        Assert.Equal("""{"nextOffer":null}""", Details(answer)!.ToJsonString());
        Assert.Equal((0, 0), (await CountAsync<MarketplaceOrder>(), BuyMemory.TakeFailed()));
        // Written although there is no order.
        var review = await ReadAsync<MarketplaceReview>(r => r.SellerId == Seller.Id);
        Assert.Equal((MarketplaceReviewReason.HIGH_VOLUME, (Guid?)null, 3), (review.Reasons, review.ListingId, review.VolumeCountAtOpen));
        Assert.Equal(review.Id, (await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).ActiveSellerReviewId);
        Assert.Single(Published<MarketplaceReviewOpenedEvent>());
        Assert.Empty(Published<MarketplaceOrderCreatedEvent>());
        // The next one is refused before Steam is asked.
        Steam.Purchases.Clear();
        Assert.Equal("LISTING_NOT_AVAILABLE", (await BuyAsync(services)).Refusal?.Code);
        Assert.Empty(Steam.Purchases);
    }

    /// <summary>A buyer who may not buy cannot send a seller to review.</summary>
    [Fact]
    public async Task A_Refused_Buyer_Does_Not_Start_The_Volume_Rule()
    {
        await SetAsync("marketplace.high_volume_order_count", "2");
        for (var i = 0; i < 3; i++) await SaveSaleAsync(TransactionChannel.P2P, Now.AddHours(-1));
        Steam.Meanwhile = () => ChangeBuyerAsync(u => u.SteamTradeUrl = null);
        await using var services = Buying();

        Assert.Equal("BUYER_TRADE_URL_MISSING", (await BuyAsync(services)).Refusal?.Code);
        Assert.Equal(0, await CountAsync<MarketplaceReview>());
    }

    // ---------------- helpers ----------------

    private Func<Task> Listing(Action<MarketplaceListing> change) => () => ChangeOfferAsync(change);

    private Func<Task> Account(Action<MarketplaceAccount> change) => () => ChangeAccountAsync(change);

    private Func<Task> Network(Action<MarketplaceNetworkState> change, BlockchainNetwork network = BlockchainNetwork.ETHEREUM) =>
        () => ChangeAsync(async db => change(await db.Set<MarketplaceNetworkState>().SingleAsync(s => s.Network == network)));

    /// <summary>The seller's Ethereum payout address, or the buyer's only refund address.</summary>
    private Func<Task> Address(User user, Action<UserWalletAddress> change) => () => ChangeAsync(async db =>
        change(await db.Set<UserWalletAddress>().SingleAsync(w => w.UserId == user.Id
            && (w.Type == WalletAddressType.REFUND || w.Network == BlockchainNetwork.ETHEREUM))));

    private Func<Task> Sanction(string? address) => () =>
    {
        Sanctions.Address = address;
        return Task.CompletedTask;
    };

    private Func<Task> Hold(TradeHoldResult result) => () =>
    {
        TradeHold.Result = result;
        return Task.CompletedTask;
    };

    private Func<Task> Trade(SteamAccountLimitedProbeResult result) => () =>
    {
        Steam.BuyerTrade = result;
        return Task.CompletedTask;
    };

    private new Func<Task> Inventory(MarketRead<SellerInventory>? answer) => () =>
    {
        Steam.Answer = answer;
        return Task.CompletedTask;
    };

    private Func<Task> Items(string asset) => () =>
    {
        Steam.Items = [Item(asset)];
        return Task.CompletedTask;
    };

    private Task Unflag() => ChangeAsync(db => db.Set<FraudFlag>().IgnoreQueryFilters().ExecuteDeleteAsync());

    private async Task SaveSalesInHandAsync(int count)
    {
        for (var i = 0; i < count; i++)
            await SaveAsync(MarketplaceSeed.Sale(Seller.Id, TransactionStatus.SELLER_CONFIRMED, TransactionChannel.MARKETPLACE));
    }

    private async Task ReserveForAsync(Guid buyerId)
    {
        var order = Order(Offer);
        order.BuyerId = buyerId;
        await SaveAsync(order);
        await ChangeOfferAsync(l => (l.Status, l.ActiveOrderId) = (MarketplaceListingStatus.RESERVED, order.Id));
    }

    private async Task ReleaseAsync()
    {
        await ChangeOfferAsync(l => (l.Status, l.ActiveOrderId) = (MarketplaceListingStatus.ACTIVE, null));
        await ChangeAsync(db => db.Set<MarketplaceOrder>().ExecuteDeleteAsync());
    }

    private async Task<int> CountOwnOrdersAsync()
    {
        await using var db = CreateContext();
        return await db.Set<MarketplaceOrder>().CountAsync(o => o.BuyerId == Buyer.Id);
    }
}
