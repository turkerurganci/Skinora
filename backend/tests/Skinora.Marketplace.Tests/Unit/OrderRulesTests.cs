using System.Globalization;
using System.Reflection;
using Skinora.Marketplace.Application.Orders;
using Skinora.Transactions.Domain.Calculations;

namespace Skinora.Marketplace.Tests.Unit;

/// <summary>T193 — the total (⚠ PARA) and which answers count as a failed attempt.</summary>
[Trait("Category", "Unit")]
public class OrderRulesTests
{
    /// <summary>06 §8.3, written out; and the same as P2P's own calculation.</summary>
    [Theory]
    [InlineData("50.00", "0.02", "0", "1.00", "51.00")]
    [InlineData("50.00", "0", "0", "0.00", "50.00")]
    [InlineData("0.01", "0.02", "0", "0.00", "0.01")]
    [InlineData("49.99", "0.02", "1.37", "0.99", "52.35")]
    [InlineData("0.99", "0.999", "0.01", "0.98", "1.98")]
    [InlineData("2900", "0.1234", "0.01", "357.86", "3257.87")]
    [InlineData("999999999999.99", "0.02", "0", "19999999999.99", "1019999999999.98")]
    public void The_Commission_Is_Cut_To_The_Cent_And_The_Total_Is_The_Sum(
        string price, string rate, string fee, string commission, string total)
    {
        var quote = OrderQuote.Of(Money(price), Money(rate), Money(fee));

        Assert.Equal((Money(price), Money(rate), Money(commission), Money(fee), Money(total)),
            (quote.Price, quote.CommissionRate, quote.CommissionAmount, quote.NetworkFeeAmount, quote.TotalAmount));
        Assert.Equal(FinancialCalculator.CalculateCommission(Money(price), Money(rate)), quote.CommissionAmount);
        Assert.True(FinancialCalculator.IsWholeCents(quote.TotalAmount));
    }

    [Theory]
    [InlineData("-0.01", "0.02", "0")]
    [InlineData("50.001", "0.02", "0")]
    [InlineData("50.00", "-0.02", "0")]
    [InlineData("50.00", "0.02", "-0.01")]
    [InlineData("50.00", "0.02", "0.001")]
    public void An_Amount_Nobody_Could_Pay_Is_No_Quote(string price, string rate, string fee) =>
        Assert.ThrowsAny<ArgumentException>(() => OrderQuote.Of(Money(price), Money(rate), Money(fee)));

    /// <summary>02 §24.6: only the buyer's own account or address. Every code is named here.</summary>
    [Fact]
    public void Only_The_Buyers_Own_Shortcomings_Count_As_Attempts()
    {
        string[] counted =
        [
            "BUYER_TRADE_URL_MISSING", "BUYER_REFUND_ADDRESS_MISSING", "MOBILE_AUTHENTICATOR_REQUIRED", "ACCOUNT_FLAGGED",
            "STEAM_ACCOUNT_LIMITED", "STEAM_ACCOUNT_TOO_NEW", "WALLET_CHANGE_COOLDOWN_ACTIVE", "SANCTIONS_MATCH",
            "INVALID_WALLET_ADDRESS", "NETWORK_MIN_AMOUNT_NOT_MET",
        ];
        string[] notCounted =
        [
            "MARKET_BUSY", "MARKETPLACE_CLOSED", "ACCOUNT_SUSPENDED", "STEAM_UNAVAILABLE", "RATE_LIMIT_EXCEEDED",
            "VALIDATION_ERROR", "NETWORK_NOT_SELLABLE", "ORDER_TOTAL_CHANGED", "LISTING_TAKEN", "LISTING_NOT_AVAILABLE",
            "LISTING_NOT_FOUND", "OWN_LISTING", "BUYER_MARKET_BANNED", "OPEN_ORDER_LIMIT_REACHED",
            "ORDER_PENDING_WITH_SELLER", "BUY_ATTEMPT_LIMIT_REACHED", "REQUEST_ID_REUSED", "ORDER_REQUEST_IN_PROGRESS",
            // T194 — a refusal or a withdrawal of an order is no purchase.
            "ORDER_NOT_FOUND", "ORDER_NOT_OPEN", "NOT_ORDER_SELLER", "NOT_ORDER_BUYER",
        ];

        Assert.All(counted, code => Assert.True(OrderCodes.IsFailedAttempt(code), code));
        Assert.All(notCounted, code => Assert.False(OrderCodes.IsFailedAttempt(code), code));
        var own = typeof(OrderCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);
        Assert.Empty(own.Except([.. counted, .. notCounted]));
        Assert.Equal(["LISTING_NOT_AVAILABLE", "LISTING_TAKEN"],
            counted.Concat(notCounted).Where(OrderCodes.HasNextOffer).Order());
    }

    private static decimal Money(string amount) => decimal.Parse(amount, CultureInfo.InvariantCulture);
}
