using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Fraud.Domain.Entities;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Users.Domain.Entities;
using static Skinora.Shared.Enums.MarketplaceOrderCloseReason;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T194 (6) — a flag, a suspension and a listed address close the waiting orders of 02 §24.4,
/// and each party reads only what concerns itself.
/// </summary>
public class RestrictedOrdersTests : ClosingTestBase
{
    private const string OtherPayout = "0x3333333333333333333333333333333333333333";

    private Task SuspendAsync(Guid userId, bool isSuspended = true) =>
        ChangeAsync(db => db.Set<User>().Where(u => u.Id == userId).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.IsSuspended, isSuspended)
            .SetProperty(u => u.SuspendedAt, isSuspended ? Now : null)));

    private Task ListAsync(string address, BlockchainNetwork network = BlockchainNetwork.ETHEREUM, bool isActive = true) =>
        SaveAsync(new SanctionedAddress
        {
            Id = Guid.NewGuid(),
            Address = address,
            Network = network,
            Source = "MANUAL",
            ListedAt = Now,
            IsActive = isActive,
        });

    private AccountSuspendedEvent Suspended(Guid userId) => new(Guid.NewGuid(), userId, "reason", null, Now);

    private static FraudFlagCreatedEvent Flagged(Guid userId, FraudFlagScope scope = FraudFlagScope.ACCOUNT_LEVEL) =>
        new(Guid.NewGuid(), Guid.NewGuid(), userId, null, scope, FraudFlagType.MULTI_ACCOUNT, false, Now);

    private ServiceProvider Consumers(params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) =>
        Closing(s => s.AddScoped<RestrictedAccountOrderConsumer>(), interceptors);

    private static Task DeliverAsync(ServiceProvider services, Func<RestrictedAccountOrderConsumer, Task> handle) =>
        WithAsync<RestrictedAccountOrderConsumer, bool>(services, async consumer =>
        {
            await handle(consumer);
            return true;
        });

    private static Task RunAsync(ServiceProvider services, Func<IRestrictedOrders, Task> run) =>
        WithAsync<IRestrictedOrders, bool>(services, async orders =>
        {
            await run(orders);
            return true;
        });

    // ---------------- the account ----------------

    [Theory]
    [InlineData(true, true, MarketplaceRestrictedParty.SELLER)]
    [InlineData(true, false, MarketplaceRestrictedParty.SELLER)]
    [InlineData(false, true, MarketplaceRestrictedParty.BUYER)]
    [InlineData(false, false, MarketplaceRestrictedParty.BUYER)]
    public async Task A_Restricted_Account_Closes_Its_Waiting_Orders(
        bool isSeller, bool bySuspension, MarketplaceRestrictedParty party)
    {
        await using var services = Consumers();
        var restricted = isSeller ? Seller.Id : Buyer.Id;
        var first = await WaitAsync();
        var second = await WaitAsync(isSeller ? (await SaveBuyerAsync(1)).Id : null, isSeller ? null : (await SaveSellerAsync(1)).Id);
        var others = await WaitAsync((await SaveBuyerAsync(2)).Id, (await SaveSellerAsync(2)).Id);
        if (bySuspension) await SuspendAsync(restricted);
        else await SaveAsync(Flag(restricted));

        await DeliverAsync(services, c => bySuspension
            ? c.Handle(Suspended(restricted), default) : c.Handle(Flagged(restricted), default));

        foreach (var order in new[] { first, second })
            Assert.Equal(party, (await AssertClosedOnceAsync(order.Id, ACCOUNT_RESTRICTED)).RestrictedParty);
        await AssertUntouchedAsync(others);
        // Nobody is counted, and the listing is on sale again (hidden while the seller is restricted).
        Assert.Empty(await FaultsAsync());
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(first.ListingId)).Status);
        await SuspendAsync(restricted, isSuspended: false);
        Assert.Equal(5, (await StandingAsync(services, Buyer.Id)).RemainingWithdrawals);

        // The same event again changes nothing.
        await DeliverAsync(services, c => c.Handle(Suspended(restricted), default));
        await AssertClosedOnceAsync(first.Id, ACCOUNT_RESTRICTED);
    }

    [Fact]
    public async Task Both_Restricted_Is_Written_As_Both()
    {
        await using var services = Consumers();
        var order = await WaitAsync();
        await SuspendAsync(Seller.Id);
        await SaveAsync(Flag(Buyer.Id));

        await DeliverAsync(services, c => c.Handle(Suspended(Seller.Id), default));

        Assert.Equal(MarketplaceRestrictedParty.BOTH, (await ReadOrderAsync(order.Id)).RestrictedParty);
        Assert.Null(Assert.Single(await ClosedEventsAsync()).NextOfferPrice);
    }

    /// <summary>The event is only a hint: what is true under the lock decides.</summary>
    [Fact]
    public async Task What_Is_No_Longer_True_Closes_Nothing()
    {
        await using var services = Consumers();
        var order = await WaitAsync();

        // Lifted before the event arrived, and a flag of a transaction, not of the account.
        await DeliverAsync(services, c => c.Handle(Suspended(Seller.Id), default));
        await SaveAsync(Flag(Buyer.Id));
        await DeliverAsync(services, c => c.Handle(Flagged(Buyer.Id, FraudFlagScope.TRANSACTION_PRE_CREATE), default));

        await AssertUntouchedAsync(order);
    }

    /// <summary>
    /// The event's own work must not fail with the marketplace (O1); what is left is closed by
    /// the 30-second job, whoever's order it is.
    /// </summary>
    [Fact]
    public async Task An_Error_Stays_Here_And_The_Job_Makes_Up_For_It()
    {
        var orders = new List<MarketplaceOrder> { await WaitAsync(), await WaitAsync((await SaveBuyerAsync(1)).Id) };
        await SuspendAsync(Seller.Id);
        var left = 1;
        await using (var failing = Consumers(new BeforeCommit(() =>
                         Interlocked.Decrement(ref left) == 0 ? throw new TimeoutException() : Task.CompletedTask)))
            await DeliverAsync(failing, c => c.Handle(Suspended(Seller.Id), default));
        // The one that failed did not take the other one with it.
        Assert.Single(await ClosedEventsAsync());

        await using var services = Closing();
        await RunDeadlinesAsync(services);
        foreach (var order in orders) await AssertClosedOnceAsync(order.Id, ACCOUNT_RESTRICTED);
    }

    /// <summary>
    /// An event consumer that MediatR does not find is silent. The list the host scans is held by
    /// <c>OutboxModule</c>; that this assembly is on it is tested in the API project.
    /// </summary>
    [Theory]
    [InlineData(typeof(INotificationHandler<AccountSuspendedEvent>), typeof(RestrictedAccountOrderConsumer))]
    [InlineData(typeof(INotificationHandler<FraudFlagCreatedEvent>), typeof(RestrictedAccountOrderConsumer))]
    [InlineData(typeof(INotificationHandler<MarketplaceOrderClosedEvent>), typeof(OrderClosingMeter))]
    public void The_Events_Are_Listened_To(Type handler, Type consumer) =>
        Assert.True(consumer is { IsPublic: true, IsAbstract: false } && consumer.IsAssignableTo(handler));

    // ---------------- the address ----------------

    /// <summary>02 §24.4: the two addresses that were fixed with the order, not the ones in the profile now.</summary>
    [Theory]
    [InlineData(SellerPayout, MarketplaceRestrictedParty.SELLER)]
    [InlineData(BuyerRefund, MarketplaceRestrictedParty.BUYER)]
    public async Task A_Listed_Address_Closes_The_Orders_That_Hold_It(string address, MarketplaceRestrictedParty party)
    {
        await using var services = Closing();
        await ChangeAsync(db => db.Set<UserWalletAddress>().ExecuteDeleteAsync());
        var order = await WaitAsync();
        var elsewhere = await WaitAsync(
            (await SaveBuyerAsync(1)).Id, (await SaveSellerAsync(1)).Id,
            change: o => (o.SellerPayoutAddress, o.BuyerRefundAddress) = (OtherPayout, OtherPayout[..^1] + "4"));
        await RunAsync(services, o => o.CloseForAddressAsync(BlockchainNetwork.ETHEREUM, address, default));
        // Not on the list yet: a caller cannot close by a guess.
        await AssertUntouchedAsync(order);
        await ListAsync(address);

        Assert.Equal(
            [party == MarketplaceRestrictedParty.SELLER ? Seller.Id : Buyer.Id],
            await WithAsync<IRestrictedOrders, IReadOnlyCollection<Guid>>(
                services, o => o.FindAddressOwnersAsync(BlockchainNetwork.ETHEREUM, address, Now, default)));
        await RunAsync(services, o => o.CloseForAddressAsync(BlockchainNetwork.ETHEREUM, address, default));

        Assert.Equal(party, (await AssertClosedOnceAsync(order.Id, ACCOUNT_RESTRICTED)).RestrictedParty);
        await AssertUntouchedAsync(elsewhere);
    }

    /// <summary>07 §9.24 — the caller must learn that an order is left, and one that fails does not keep the others open.</summary>
    [Fact]
    public async Task An_Order_That_Cannot_Be_Closed_Is_Reported_And_The_Others_Are_Closed()
    {
        var orders = new List<MarketplaceOrder> { await WaitAsync(), await WaitAsync((await SaveBuyerAsync(1)).Id) };
        await ListAsync(SellerPayout);
        var left = 1;
        await using (var failing = Closing(null, new BeforeCommit(() =>
                         Interlocked.Decrement(ref left) == 0 ? throw new TimeoutException() : Task.CompletedTask)))
            await RunAsync(failing, o => Assert.ThrowsAsync<InvalidOperationException>(() =>
                o.CloseForAddressAsync(BlockchainNetwork.ETHEREUM, SellerPayout, default)));
        Assert.Single(await ClosedEventsAsync());

        await using var services = Closing();
        await RunAsync(services, o => o.CloseForAddressAsync(BlockchainNetwork.ETHEREUM, SellerPayout, default));
        foreach (var order in orders) await AssertClosedOnceAsync(order.Id, ACCOUNT_RESTRICTED);
    }

    /// <summary>The same letters on the other network are another address; so is a TRON address in other letters.</summary>
    [Theory]
    [InlineData(BlockchainNetwork.TRON, TronPayout, true)]
    [InlineData(BlockchainNetwork.TRON, TronRefund, true)]
    [InlineData(BlockchainNetwork.ETHEREUM, TronPayout, false)]
    [InlineData(BlockchainNetwork.TRON, "TXLAQ63XG1NAzckPwKHvzw7CSEmLMEqcdj", false)]
    [InlineData(BlockchainNetwork.TRON, "TSUJ7JoASMqs36TxFnpK9zsHs7wi1ji2vE", false)]
    public async Task An_Address_Is_Of_One_Network_And_Letter_For_Letter(
        BlockchainNetwork network, string address, bool isClosed)
    {
        await using var services = Closing();
        var order = await WaitAsync(change: o => (o.Network, o.SellerPayoutAddress, o.BuyerRefundAddress) =
            (BlockchainNetwork.TRON, TronPayout, TronRefund));
        await ListAsync(address, network);
        Task<IReadOnlyCollection<Guid>> OwnersAsync() => WithAsync<IRestrictedOrders, IReadOnlyCollection<Guid>>(
            services, o => o.FindAddressOwnersAsync(network, address, Now, default));
        Assert.Equal(isClosed ? 1 : 0, (await OwnersAsync()).Count);

        await RunAsync(services, o => o.CloseForAddressAsync(network, address, default));
        await RunDeadlinesAsync(services);
        // The same answer once nothing waits any more.
        if (!isClosed) await CloseAsync(services, order.Id, BUYER_WITHDREW);
        Assert.Equal(isClosed ? 1 : 0, (await OwnersAsync()).Count);

        await AssertClosedOnceAsync(order.Id, isClosed ? ACCOUNT_RESTRICTED : BUYER_WITHDREW);
    }

    /// <summary>
    /// ⚠ GÜVENLİK — an order that closed after the address was listed, still names its owner,
    /// whatever it closed for. A closing is stamped when it begins, so one that closed up to a
    /// minute before counts too; an older one does not.
    /// </summary>
    [Theory]
    [InlineData(SellerPayout, 0, ACCOUNT_RESTRICTED, true)]
    [InlineData(BuyerRefund, 0, ACCOUNT_RESTRICTED, true)]
    [InlineData(SellerPayout, 90, SELLER_NO_RESPONSE, true)]
    [InlineData(BuyerRefund, 90, BUYER_WITHDREW, true)]
    [InlineData(SellerPayout, -1, SELLER_SALES_BAN, true)]
    [InlineData(BuyerRefund, -60, BUYER_WITHDREW, true)]
    [InlineData(SellerPayout, -61, ACCOUNT_RESTRICTED, false)]
    [InlineData(BuyerRefund, -61, BUYER_WITHDREW, false)]
    public async Task The_Owner_Is_Found_Behind_An_Order_That_Closed_Since(
        string address, int secondsAfterTheListing, MarketplaceOrderCloseReason reason, bool isFound)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await CloseAsync(services, order.Id, reason == ACCOUNT_RESTRICTED
            ? OrderClosing.Restricted(MarketplaceRestrictedParty.SELLER) : OrderClosing.Because(reason));

        var owners = await WithAsync<IRestrictedOrders, IReadOnlyCollection<Guid>>(services, o =>
            o.FindAddressOwnersAsync(BlockchainNetwork.ETHEREUM, address, Now.AddSeconds(-secondsAfterTheListing), default));

        Assert.Equal(isFound ? [address == SellerPayout ? Seller.Id : Buyer.Id] : [], owners);
    }

    /// <summary>The job closes the order between the two reads: it is seen on one side or the other.</summary>
    [Fact]
    public async Task An_Order_That_Closes_During_The_Search_Is_Not_Missed()
    {
        await using var plain = Closing();
        var order = await WaitAsync();
        await ListAsync(SellerPayout);
        var reads = 0;
        await using var services = Closing(null, new BeforeSql("[SellerPayoutAddress] =", async () =>
        {
            if (++reads == 2) await RunDeadlinesAsync(plain);
        }));

        Assert.Equal([Seller.Id], await WithAsync<IRestrictedOrders, IReadOnlyCollection<Guid>>(
            services, o => o.FindAddressOwnersAsync(BlockchainNetwork.ETHEREUM, SellerPayout, Now, default)));
        Assert.Equal(2, reads);
        await AssertClosedOnceAsync(order.Id, ACCOUNT_RESTRICTED);
    }

    /// <summary>The scan after the listing was lost, or the order came after it: the job finds it by itself.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Job_Closes_An_Order_With_A_Listed_Address(bool isActive)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await ListAsync(BuyerRefund, isActive: isActive);

        await RunDeadlinesAsync(services);

        if (isActive) await AssertClosedOnceAsync(order.Id, ACCOUNT_RESTRICTED);
        else await AssertUntouchedAsync(order);
    }

    // ---------------- who reads what ----------------

    /// <summary>02 §24.4: the other party is not told of a flag, a suspension or a sanction, nor of what blocked it.</summary>
    [Theory]
    [InlineData(MarketplaceRestrictedParty.SELLER, "SELLER_UNAVAILABLE", "OWN_ACCOUNT_RESTRICTED")]
    [InlineData(MarketplaceRestrictedParty.BUYER, "OWN_ACCOUNT_RESTRICTED", "BUYER_CANNOT_COMPLETE")]
    [InlineData(MarketplaceRestrictedParty.BOTH, "OWN_ACCOUNT_RESTRICTED", "OWN_ACCOUNT_RESTRICTED")]
    public async Task Each_Party_Reads_Only_Of_Itself(MarketplaceRestrictedParty party, string toBuyer, string toSeller)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await CloseAsync(services, order.Id, OrderClosing.Restricted(party));

        Assert.Equal((new OrderClosingDto(toBuyer, null, null), new OrderClosingDto(toSeller, null, null)), await ViewsAsync(services, order.Id));
    }

    public static TheoryData<string, string, string?, string, string?> Blocks() => new()
    {
        { "seller", "SELLER_CANNOT_COMPLETE", null, "SELLER_SIDE_BLOCK", "MOBILE_AUTHENTICATOR_REQUIRED" },
        { "private", "SELLER_CANNOT_COMPLETE", null, "SELLER_SIDE_BLOCK", "INVENTORY_PRIVATE" },
        { "buyer", "BUYER_SIDE_BLOCK", "STEAM_ACCOUNT_LIMITED", "BUYER_CANNOT_COMPLETE", null },
        { "limit", "SELLER_UNAVAILABLE", null, "SELLER_UNAVAILABLE", "ORDER_LIMIT" },
        { "ban", "SELLER_UNAVAILABLE", null, "SELLER_UNAVAILABLE", "SALES_BAN" },
        { "review", "SELLER_UNAVAILABLE", null, "SELLER_UNAVAILABLE", "SELLER_REVIEW" },
        { "no answer", "SELLER_NO_RESPONSE", null, "SELLER_NO_RESPONSE", null },
        { "steam", "STEAM_UNAVAILABLE", null, "STEAM_UNAVAILABLE", null },
        { "closed", "MARKETPLACE_CLOSED", null, "MARKETPLACE_CLOSED", null },
    };

    [Theory]
    [MemberData(nameof(Blocks))]
    public async Task A_Detail_Goes_Only_To_Its_Owner(
        string what, string toBuyer, string? buyerDetail, string toSeller, string? sellerDetail)
    {
        await using var services = Closing();
        var order = await WaitAsync();
        await CloseAsync(services, order.Id, what switch
        {
            "seller" => OrderClosing.BlockedBySeller("MOBILE_AUTHENTICATOR_REQUIRED"),
            "private" => OrderClosing.BlockedBySeller("INVENTORY_PRIVATE"),
            "buyer" => OrderClosing.BlockedByBuyer("STEAM_ACCOUNT_LIMITED"),
            "limit" => OrderClosing.Because(SELLER_LIMIT_REACHED),
            "ban" => OrderClosing.Because(SELLER_SALES_BAN),
            "review" => OrderClosing.Because(SELLER_UNDER_REVIEW),
            "no answer" => OrderClosing.Because(SELLER_NO_RESPONSE),
            "steam" => OrderClosing.Because(STEAM_UNAVAILABLE),
            _ => OrderClosing.Because(MARKETPLACE_CLOSED),
        });

        Assert.Equal(
            (new OrderClosingDto(toBuyer, buyerDetail, null), new OrderClosingDto(toSeller, sellerDetail, null)),
            await ViewsAsync(services, order.Id));
        // The event travels to the buyer's notice.
        Assert.Equal(buyerDetail, Assert.Single(await ClosedEventsAsync()).BuyerBlockDetail);
    }

    private static Task<(OrderClosingDto?, OrderClosingDto?)> ViewsAsync(ServiceProvider services, Guid orderId) =>
        WithAsync<OrderViews, (OrderClosingDto?, OrderClosingDto?)>(services, async views =>
            ((await views.ForBuyerAsync(orderId, default)).Closing, (await views.ForSellerAsync(orderId, default)).Closing));
}
