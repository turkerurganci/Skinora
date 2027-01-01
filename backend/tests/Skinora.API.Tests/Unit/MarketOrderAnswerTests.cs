using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Skinora.API.Controllers;
using Skinora.Auth.Configuration;
using Skinora.Marketplace.Application.Orders;
using Skinora.Shared.Models;

namespace Skinora.API.Tests.Unit;

/// <summary>T193 — every reason that stops an order has its status from 07 §13.1 and §13.7; what T6 also has keeps T6's.</summary>
[Trait("Category", "Unit")]
public sealed class MarketOrderAnswerTests
{
    [Theory]
    [InlineData("VALIDATION_ERROR", 400)]
    [InlineData("MARKETPLACE_CLOSED", 503)]
    [InlineData("MARKET_BUSY", 503)]
    [InlineData("STEAM_UNAVAILABLE", 503)]
    [InlineData("RATE_LIMIT_EXCEEDED", 429)]
    [InlineData("BUY_ATTEMPT_LIMIT_REACHED", 429)]
    [InlineData("LISTING_NOT_FOUND", 404)]
    [InlineData("LISTING_NOT_AVAILABLE", 409)]
    [InlineData("LISTING_TAKEN", 409)]
    [InlineData("ORDER_TOTAL_CHANGED", 409)]
    [InlineData("REQUEST_ID_REUSED", 409)]
    [InlineData("ORDER_REQUEST_IN_PROGRESS", 409)]
    [InlineData("OWN_LISTING", 422)]
    [InlineData("NETWORK_NOT_SELLABLE", 422)]
    [InlineData("OPEN_ORDER_LIMIT_REACHED", 422)]
    [InlineData("ORDER_PENDING_WITH_SELLER", 422)]
    [InlineData("BUYER_TRADE_URL_MISSING", 422)]
    [InlineData("BUYER_REFUND_ADDRESS_MISSING", 422)]
    [InlineData("NETWORK_MIN_AMOUNT_NOT_MET", 422)]
    [InlineData("INVALID_WALLET_ADDRESS", 400)]
    [InlineData("ACCOUNT_SUSPENDED", 403)]
    [InlineData("BUYER_MARKET_BANNED", 403)]
    [InlineData("WALLET_CHANGE_COOLDOWN_ACTIVE", 403)]
    [InlineData("SANCTIONS_MATCH", 403)]
    [InlineData("ACCOUNT_FLAGGED", 403)]
    [InlineData("MOBILE_AUTHENTICATOR_REQUIRED", 403)]
    [InlineData("STEAM_ACCOUNT_LIMITED", 403)]
    [InlineData("STEAM_ACCOUNT_TOO_NEW", 403)]
    public async Task A_Refusal_Has_Its_Documented_Status(string code, int status)
    {
        var orders = new Mock<IOrderPlacer>();
        orders.Setup(p => p.PlaceAsync(It.IsAny<Guid>(), It.IsAny<PlaceOrderRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(OrderAnswer<MarketOrderDto>.Refused(new OrderRefusal(code, RetryAfterSeconds: 7)));
        var controller = new MarketOrdersController
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(AuthClaimTypes.UserId, Guid.NewGuid().ToString())], "test")),
                },
            },
        };

        var result = Assert.IsType<ObjectResult>(await controller.PlaceOrder(orders.Object, null, default));

        Assert.Equal(status, result.StatusCode);
        Assert.Equal(code, Assert.IsType<ApiResponse<object>>(result.Value).Error!.Code);
        Assert.Equal("7", controller.Response.Headers.RetryAfter);
    }
}
