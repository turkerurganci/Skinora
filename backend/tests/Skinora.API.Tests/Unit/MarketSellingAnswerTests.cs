using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Skinora.API.Controllers;
using Skinora.Auth.Configuration;
using Skinora.Marketplace.Application.Selling;
using Skinora.Shared.Models;

namespace Skinora.API.Tests.Unit;

/// <summary>T190 — every reason that stops a selling request has its status from 07 §13.1 and §13.5.</summary>
[Trait("Category", "Unit")]
public sealed class MarketSellingAnswerTests
{
    [Theory]
    [InlineData("VALIDATION_ERROR", 400)]
    [InlineData("MARKETPLACE_CLOSED", 503)]
    [InlineData("MARKET_BUSY", 503)]
    [InlineData("MARKET_CONGESTED", 503)]
    [InlineData("STEAM_UNAVAILABLE", 503)]
    [InlineData("RATE_LIMIT_EXCEEDED", 429)]
    [InlineData("INVENTORY_NOT_FOUND", 404)]
    [InlineData("INVENTORY_PRIVATE", 422)]
    [InlineData("ACCOUNT_SUSPENDED", 403)]
    [InlineData("MARKET_SALES_BANNED", 403)]
    [InlineData("SELLER_UNDER_REVIEW", 403)]
    [InlineData("SELLER_REVIEW_REJECTED", 403)]
    [InlineData("LISTING_LIMIT_REACHED", 422)]
    [InlineData("SELLER_WALLET_ADDRESS_MISSING", 422)]
    [InlineData("PAYOUT_ADDRESS_COOLDOWN_ACTIVE", 422)]
    [InlineData("NETWORK_NOT_SELLABLE", 422)]
    [InlineData("MOBILE_AUTHENTICATOR_REQUIRED", 422)]
    [InlineData("ACCOUNT_FLAGGED", 422)]
    [InlineData("STEAM_ACCOUNT_LIMITED", 403)]
    [InlineData("STEAM_ACCOUNT_TOO_NEW", 403)]
    [InlineData("SANCTIONS_MATCH", 403)]
    [InlineData("LISTING_NOT_FOUND", 404)]
    [InlineData("LISTING_HAS_ORDER", 409)]
    public async Task A_Refusal_Has_Its_Documented_Status(string code, int status)
    {
        var publisher = new Mock<IListingPublisher>();
        publisher.Setup(p => p.PublishAsync(It.IsAny<Guid>(), It.IsAny<PublishRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SellingAnswer<PublishResultDto>.Refused(code));
        var controller = new MarketListingsController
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

        var result = Assert.IsType<ObjectResult>(
            await controller.Publish(publisher.Object, new PublishRequest(null, null), default));

        Assert.Equal(status, result.StatusCode);
        Assert.Equal(code, Assert.IsType<ApiResponse<object>>(result.Value).Error!.Code);
    }
}
