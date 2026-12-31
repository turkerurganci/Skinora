using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T193 (2, 3 — ⚠ PARA): the shown total is the written one to the cent, a buyer never
/// orders at another, and nothing on the order moves when a setting or a profile does.
/// </summary>
public class OrderTermsTests : BuyingTestBase
{
    // ---------------- criterion 2: every field of the order ----------------

    /// <summary>What the order is not fixed to: it has no value yet.</summary>
    private static readonly string[] Empty =
    [
        nameof(MarketplaceOrder.CloseReason), nameof(MarketplaceOrder.CloseDetail), nameof(MarketplaceOrder.CloseNote),
        nameof(MarketplaceOrder.RestrictedParty), nameof(MarketplaceOrder.ApprovalReminderSentAt),
        nameof(MarketplaceOrder.ApprovalStartedAt), nameof(MarketplaceOrder.ApprovalFirstAttemptedAt),
        nameof(MarketplaceOrder.ApprovalAttempts), nameof(MarketplaceOrder.TimeoutFrozenAt),
        nameof(MarketplaceOrder.TimeoutFreezeReason), nameof(MarketplaceOrder.TimeoutRemainingSeconds),
        nameof(MarketplaceOrder.ConvertedAt), nameof(MarketplaceOrder.ClosedAt),
        nameof(MarketplaceOrder.ClosedByAdminId), nameof(MarketplaceOrder.PayoutQueuedAt),
    ];

    /// <summary>Written by the database, not by "Buy".</summary>
    private static readonly string[] Technical =
    [
        nameof(MarketplaceOrder.Id), nameof(MarketplaceOrder.Number), nameof(MarketplaceOrder.CreatedAt),
        nameof(MarketplaceOrder.UpdatedAt), nameof(MarketplaceOrder.RowVersion),
    ];

    [Fact]
    public async Task Every_Field_Is_Fixed_And_Stays_When_Everything_Behind_It_Changes()
    {
        await AddTronAsync(price: 60.03m);
        await SetAsync("commission_rate", "0.0333");
        await SetAsync("marketplace.approval_timeout_minutes", "31");
        await SetAsync("marketplace.payment_timeout_minutes", "61");
        await SetAsync("marketplace.delivery_timeout_minutes", "721");
        await SetAsync("marketplace.tron.payment_grace_minutes", "6");
        await using var services = Buying();
        var request = Purchase("60.03", "63.39", "TRON");

        Placed(await BuyAsync(services, request));

        var order = await AssertOneOrderAsync();
        // Literals, field by field. 60.03 × 0.0333 = 1.998999: truncated, not rounded.
        var expected = new Dictionary<string, object?>
        {
            [nameof(order.ListingId)] = Offer.Id,
            [nameof(order.SellerId)] = Seller.Id,
            [nameof(order.BuyerId)] = Buyer.Id,
            [nameof(order.ItemAssetId)] = Asset,
            [nameof(order.ClientRequestId)] = request.ClientRequestId,
            [nameof(order.Status)] = MarketplaceOrderStatus.AWAITING_SELLER,
            [nameof(order.Price)] = 60.03m,
            [nameof(order.CommissionRate)] = 0.0333m,
            [nameof(order.CommissionAmount)] = 1.99m,
            [nameof(order.NetworkFeeAmount)] = 1.37m,
            [nameof(order.TotalAmount)] = 63.39m,
            [nameof(order.Network)] = BlockchainNetwork.TRON,
            [nameof(order.SellerPayoutAddress)] = TronPayout,
            [nameof(order.BuyerRefundAddress)] = TronRefund,
            [nameof(order.BuyerTradeUrl)] = BuyerTradeUrl,
            [nameof(order.PaymentTimeoutMinutes)] = 61,
            [nameof(order.PaymentGraceMinutes)] = 6,
            [nameof(order.DeliveryTimeoutMinutes)] = 721,
            [nameof(order.ApprovalDeadline)] = Now.AddMinutes(31),
        };
        foreach (var name in Empty) expected.Add(name, null);
        var fields = Fields();
        // A field added to the order must be decided here: fixed, empty at first, or technical.
        Assert.Equal(fields.Select(f => f.Name).Except(Technical).Order(), expected.Keys.Order());
        Assert.All(fields.Where(f => expected.ContainsKey(f.Name)),
            f => Assert.Equal((f.Name, expected[f.Name]), (f.Name, f.GetValue(order))));

        // Everything it was made from changes.
        NetworkFees.Tron = 9.99m;
        await SetAsync("commission_rate", "0.10");
        foreach (var key in new[]
                 {
                     "marketplace.approval_timeout_minutes", "marketplace.payment_timeout_minutes",
                     "marketplace.delivery_timeout_minutes", "marketplace.tron.payment_grace_minutes",
                 })
            await SetAsync(key, "99");
        await ChangeAsync(db => db.Set<UserWalletAddress>().Where(w => w.Network == BlockchainNetwork.TRON)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.Address, "TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t")));
        await ChangeBuyerAsync(u => u.SteamTradeUrl = BuyerTradeUrl.Replace("AbCd1234", "Other567"));

        var again = await BuyAsync(services, request);

        Assert.False(again.IsNew);
        Assert.Equal(("63.39", 61, 721), (again.Value!.TotalAmount, again.Value.PaymentTimeoutMinutes, again.Value.DeliveryTimeoutMinutes));
        var after = Assert.Single(await OrdersAsync());
        Assert.All(fields, f => Assert.Equal(f.GetValue(order), f.GetValue(after)));
    }

    private static List<PropertyInfo> Fields() =>
        [.. typeof(MarketplaceOrder).GetProperties(BindingFlags.Public | BindingFlags.Instance)];

    /// <summary>The trade link is stored in the form every other part of the system reads.</summary>
    [Fact]
    public async Task A_Trade_Link_With_Extras_Is_Stored_In_Its_Plain_Form()
    {
        await ChangeBuyerAsync(u => u.SteamTradeUrl =
            "https://STEAMCOMMUNITY.com/tradeoffer/new/?token=AbCd1234&partner=39736114&x=1");
        await using var services = Buying();

        Placed(await BuyAsync(services));

        Assert.Equal(BuyerTradeUrl, (await AssertOneOrderAsync()).BuyerTradeUrl);
    }

    // ---------------- criterion 3: the total ----------------

    /// <summary>The page, the comparison and the row, at the edges of price, rate and fee.</summary>
    [Fact]
    public async Task What_The_Page_Shows_Is_What_Is_Compared_And_Written()
    {
        await AddTronAsync();
        await SetAsync("blockchain.tron.min_transaction_amount_usdt", "10");
        await using var services = Buying();
        (string Price, string Rate, string Fee, string Commission, string Total)[] cases =
        [
            ("10.00", "0.02", "0", "0.20", "10.20"),            // the smallest price
            ("10.01", "0.02", "1.37", "0.20", "11.58"),         // one cent more: 0.2002
            ("49.99", "0.02", "0", "0.99", "50.98"),            // 0.9998 is not a whole cent
            ("33.33", "0.02", "0.01", "0.66", "34.00"),
            ("2900.00", "0.02", "30", "58.00", "2988.00"),      // the greatest
            ("2899.99", "0.02", "0", "57.99", "2957.98"),
            ("10.00", "0", "0", "0.20", "10.20"),               // not a rate the setting takes: the default, as in P2P
            ("10.49", "0.0999", "0", "1.04", "11.53"),          // 1.047951
            ("10.00", "0.0009", "0", "0.00", "10.00"),          // less than a cent
        ];
        foreach (var (price, rate, fee, commission, total) in cases)
        {
            await SetAsync("commission_rate", rate);
            await ChangeOfferAsync(l => l.Price = Money(price));
            NetworkFees.Tron = Money(fee);

            var page = (await CheckoutAsync(services)).Value!;
            var quote = page.NetworkQuotes.Single(q => q.Network == "TRON");
            Assert.Equal((price, commission, rate == "0" ? 0.02m : Money(rate), Money(fee), total),
                (page.Price, page.CommissionAmount, page.CommissionRate, Money(quote.NetworkFeeAmount), quote.TotalAmount));

            foreach (var (wrongPrice, wrongTotal) in new[]
                     {
                         (price, Cent(total, 1)), (price, Cent(total, -1)), (Cent(price, 1), total), (Cent(price, -1), total),
                     })
            {
                var refused = await BuyAsync(services, Purchase(wrongPrice, wrongTotal, "TRON"));
                Assert.Equal("ORDER_TOTAL_CHANGED", refused.Refusal?.Code);
                AssertTotals(Details(refused)!, price, commission, Money(fee), total);
            }

            var view = Placed(await BuyAsync(services, Purchase(page.Price, quote.TotalAmount, "TRON")));
            Assert.Equal((price, commission, total), (view.Price, view.CommissionAmount, view.TotalAmount));
            var order = Assert.Single(await OrdersAsync());
            Assert.Equal((Money(price), Money(commission), Money(fee), Money(total)),
                (order.Price, order.CommissionAmount, order.NetworkFeeAmount, order.TotalAmount));
            await ReleaseAsync();
        }
        Assert.Equal(0, BuyMemory.TakeFailed());
    }

    /// <summary>No order, and the answer has all the buyer needs to agree to the new total.</summary>
    [Theory]
    [InlineData("price", "70.00", "1.40", "1.37", "72.77")]
    [InlineData("commission", "50.00", "2.50", "1.37", "53.87")]
    [InlineData("network fee", "50.00", "1.00", "2.00", "53.00")]
    public async Task When_Something_Changed_The_New_Total_Comes_Back(
        string what, string price, string commission, string fee, string total)
    {
        await AddTronAsync();
        await using var services = Buying();
        var shown = (await CheckoutAsync(services)).Value!.NetworkQuotes.Single(q => q.Network == "TRON").TotalAmount;
        if (what == "price") await ChangeOfferAsync(l => l.Price = 70m);
        if (what == "commission") await SetAsync("commission_rate", "0.05");
        if (what == "network fee") NetworkFees.Tron = 2m;

        var refused = await BuyAsync(services, Purchase(total: shown, network: "TRON"));

        Assert.Equal("ORDER_TOTAL_CHANGED", refused.Refusal?.Code);
        AssertTotals(Details(refused)!, price, commission, Money(fee), total);
        Assert.Equal((0, 0), (await CountAsync<MarketplaceOrder>(), Steam.Purchases.Count));
        Placed(await BuyAsync(services, Purchase(price, total, "TRON")));
    }

    /// <summary>1 and 1.00 are the same amount; the row does not care how it was written.</summary>
    [Fact]
    public async Task An_Amount_May_Be_Written_Without_Its_Zeros()
    {
        await using var services = Buying();

        Assert.Equal("51.00", Placed(await BuyAsync(services, Purchase("50", "51.0"))).TotalAmount);
    }

    /// <summary>⚠ PARA — a fee that no payment could match, or that would pay the buyer, opens no order.</summary>
    [Theory]
    [InlineData("-0.01")]
    [InlineData("1.001")]
    public async Task A_Broken_Network_Fee_Opens_No_Order(string fee)
    {
        await AddTronAsync();
        NetworkFees.Tron = Money(fee);
        await using var services = Buying();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => BuyAsync(services, Purchase(total: "51.00", network: "TRON")));

        Assert.Equal((0, 0), (await CountAsync<MarketplaceOrder>(), BuyMemory.Running));
    }

    private static void AssertTotals(JsonNode details, string price, string commission, decimal fee, string total)
    {
        Assert.Equal(["price", "commissionRate", "commissionAmount", "networkFeeAmount", "totalAmount"],
            details.AsObject().Select(p => p.Key));
        Assert.Equal((price, commission, fee, total), (
            (string?)details["price"], (string?)details["commissionAmount"],
            Money((string)details["networkFeeAmount"]!), (string?)details["totalAmount"]));
    }

    private static decimal Money(string amount) => decimal.Parse(amount, CultureInfo.InvariantCulture);

    private static string Cent(string amount, int cents) =>
        (Money(amount) + cents * 0.01m).ToString("0.00", CultureInfo.InvariantCulture);

    private async Task ReleaseAsync()
    {
        await ChangeOfferAsync(l => (l.Status, l.ActiveOrderId) = (MarketplaceListingStatus.ACTIVE, null));
        await ChangeAsync(db => db.Set<MarketplaceOrder>().ExecuteDeleteAsync());
    }
}
