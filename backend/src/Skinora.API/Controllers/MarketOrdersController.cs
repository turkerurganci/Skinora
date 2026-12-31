using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.API.RateLimiting;
using Skinora.Auth.Configuration;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Application.Selling;
using Skinora.Shared.Models;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.API.Controllers;

/// <summary>
/// T182 — the marketplace's order endpoints for the two parties (07 §13,
/// MK5, MK15, MK19–MK24).
/// </summary>
/// <remarks>MK5 and MK19 are here (T193); T194–T196 add the others.</remarks>
[ApiController]
[Route("api/v1/market")]
[Authorize(Policy = AuthPolicies.Authenticated)]
public sealed class MarketOrdersController : ControllerBase
{
    /// <summary>MK5 — <c>GET /market/listings/:listingId/checkout</c>.</summary>
    [HttpGet("listings/{listingId:guid}/checkout")]
    [RateLimit("user-read")]
    public Task<IActionResult> GetCheckout(
        [FromServices] ICheckoutService checkout, Guid listingId, CancellationToken cancellationToken) =>
        AnswerAsync(buyerId => checkout.GetAsync(buyerId, listingId, cancellationToken), answer => Ok(answer.Value));

    /// <summary>MK19 — <c>POST /market/orders</c>: 201 for a new order, 200 when this request has placed it before.</summary>
    [HttpPost("orders")]
    [RateLimit("market-steam")]
    public Task<IActionResult> PlaceOrder(
        [FromServices] IOrderPlacer orders, [FromBody] PlaceOrderRequest? request, CancellationToken cancellationToken) =>
        AnswerAsync(
            buyerId => orders.PlaceAsync(buyerId, request, cancellationToken),
            answer => answer.IsNew
                ? Created($"/api/v1/market/orders/{answer.Value!.OrderId}", answer.Value)
                : Ok(answer.Value));

    /// <summary>The buyer's own answers: nothing in between may keep them.</summary>
    private async Task<IActionResult> AnswerAsync<T>(
        Func<Guid, Task<OrderAnswer<T>>> run, Func<OrderAnswer<T>, IActionResult> succeeded) where T : class
    {
        Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(User.FindFirstValue(AuthClaimTypes.UserId), out var buyerId)) return Unauthorized();

        var answer = await run(buyerId);
        if (answer.AccountGone) return Unauthorized();
        if (answer.Refusal is not { } refusal) return succeeded(answer);

        var (status, message) = Describe(refusal.Code);
        var details = refusal.Details;
        if (refusal.RetryAfterSeconds > 0)
        {
            Response.Headers.RetryAfter = refusal.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            details ??= new { retryAfterSeconds = refusal.RetryAfterSeconds };
        }
        return StatusCode(
            status, ApiResponse<object>.Fail(refusal.Code, message, details, HttpContext.TraceIdentifier));
    }

    /// <summary>07 §13.1, §13.7; a code T6 also has keeps its status there.</summary>
    private static (int Status, string Message) Describe(string code) => code switch
    {
        TransactionErrorCodes.ValidationError => (StatusCodes.Status400BadRequest, "The request is not valid."),
        SellingCodes.Closed => (StatusCodes.Status503ServiceUnavailable, "The marketplace is closed."),
        SellingCodes.Busy => (StatusCodes.Status503ServiceUnavailable, "The marketplace is busy. Try again shortly."),
        TransactionErrorCodes.SteamUnavailable =>
            (StatusCodes.Status503ServiceUnavailable, "The account could not be checked with Steam."),
        SellingCodes.ReadLimit => (StatusCodes.Status429TooManyRequests, "Too many Steam reads. Try again later."),
        OrderCodes.AttemptLimit => (StatusCodes.Status429TooManyRequests, "Too many failed attempts. Try again later."),

        OrderCodes.ListingNotFound => (StatusCodes.Status404NotFound, "There is no such listing."),
        OrderCodes.ListingNotAvailable => (StatusCodes.Status409Conflict, "This offer is no longer for sale."),
        OrderCodes.ListingTaken => (StatusCodes.Status409Conflict, "Somebody else has just taken this item."),
        OrderCodes.TotalChanged => (StatusCodes.Status409Conflict, "The total has changed."),
        OrderCodes.RequestIdReused => (StatusCodes.Status409Conflict, "The request id was used for something else."),
        OrderCodes.RequestInProgress => (StatusCodes.Status409Conflict, "The same request is still running."),
        OrderCodes.OwnListing => (StatusCodes.Status422UnprocessableEntity, "This is your own listing."),
        SellingCodes.NetworkNotSellable =>
            (StatusCodes.Status422UnprocessableEntity, "The listing cannot be bought on this network now."),

        TransactionErrorCodes.AccountSuspended => (StatusCodes.Status403Forbidden, "The account is suspended."),
        OrderCodes.BuyerBanned => (StatusCodes.Status403Forbidden, "Buying on the marketplace is not allowed for now."),
        OrderCodes.OpenOrderLimit => (StatusCodes.Status422UnprocessableEntity, "Too many orders are open."),
        OrderCodes.PendingWithSeller =>
            (StatusCodes.Status422UnprocessableEntity, "An order already waits for this seller."),
        OrderCodes.TradeUrlMissing => (StatusCodes.Status422UnprocessableEntity, "A Steam trade link is missing."),
        OrderCodes.RefundAddressMissing =>
            (StatusCodes.Status422UnprocessableEntity, "A refund address on this network is missing."),
        TransactionErrorCodes.NetworkMinAmountNotMet =>
            (StatusCodes.Status422UnprocessableEntity, "The price is below the network's minimum."),
        TransactionErrorCodes.InvalidWalletAddress =>
            (StatusCodes.Status400BadRequest, "The refund address is not valid."),
        TransactionErrorCodes.WalletChangeCooldownActive =>
            (StatusCodes.Status403Forbidden, "The refund address was changed recently."),
        TransactionErrorCodes.SanctionsMatch => (StatusCodes.Status403Forbidden, "The refund address cannot be used."),
        TransactionErrorCodes.AccountFlagged => (StatusCodes.Status403Forbidden, "The account is under review."),
        TransactionErrorCodes.MobileAuthenticatorRequired =>
            (StatusCodes.Status403Forbidden, "The Steam mobile authenticator is not active."),
        TransactionErrorCodes.SteamAccountLimited => (StatusCodes.Status403Forbidden, "The Steam account cannot trade."),
        TransactionErrorCodes.SteamAccountTooNew =>
            (StatusCodes.Status403Forbidden, "The Steam account is too new to trade."),
        _ => throw new InvalidOperationException($"No HTTP answer for {code}."),
    };
}
