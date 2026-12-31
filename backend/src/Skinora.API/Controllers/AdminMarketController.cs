using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.API.RateLimiting;
using Skinora.Auth.Configuration;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Shared.Models;

namespace Skinora.API.Controllers;

/// <summary>
/// T182 — the marketplace admin screen: summary, reviews, listings, orders and
/// capacity (07 §13.8, AD52–AD63). T192 brought the reviews and the listings.
/// </summary>
/// <remarks>
/// T204 and T206 add the rest. Reading takes <c>VIEW_MARKET</c>; an endpoint that
/// decides names its own permission as well. All of it works while the marketplace is
/// closed (04 §8.13). A suspended admin is refused: his token still carries the permission.
/// </remarks>
[ApiController]
[Route("api/v1/admin/market")]
[Authorize(Policy = AuthPolicies.PermissionPrefix + "VIEW_MARKET")]
public sealed class AdminMarketController : ControllerBase
{
    private const string PolicyManageMarket = AuthPolicies.PermissionPrefix + "MANAGE_MARKET";

    /// <summary>AD53 — <c>GET /admin/market/listing-reviews</c>.</summary>
    [HttpGet("listing-reviews")]
    [RateLimit("admin-read")]
    public Task<IActionResult> ListingReviews(
        [FromServices] IMarketplaceAdminQueries queries, [FromQuery] string? status,
        [FromQuery] string? page, [FromQuery] string? pageSize, CancellationToken cancellationToken) =>
        ReadAsync(
            () => queries.ListListingReviewsAsync(status, MarketPaging.Parse(page, pageSize), cancellationToken),
            cancellationToken);

    /// <summary>AD54 — <c>GET /admin/market/seller-reviews</c>.</summary>
    [HttpGet("seller-reviews")]
    [RateLimit("admin-read")]
    public Task<IActionResult> SellerReviews(
        [FromServices] IMarketplaceAdminQueries queries, [FromQuery] string? status,
        [FromQuery] string? page, [FromQuery] string? pageSize, CancellationToken cancellationToken) =>
        ReadAsync(
            () => queries.ListSellerReviewsAsync(status, MarketPaging.Parse(page, pageSize), cancellationToken),
            cancellationToken);

    /// <summary>AD55 — <c>POST /admin/market/listing-reviews/:reviewId/approve</c>. ⚠ PARA.</summary>
    [HttpPost("listing-reviews/{reviewId:guid}/approve")]
    [Authorize(Policy = PolicyManageMarket)]
    [RateLimit("admin-write")]
    public Task<IActionResult> ApproveListing(
        [FromServices] IMarketplaceDecisions decisions, Guid reviewId,
        [FromBody] ApproveListingReviewRequest? request, CancellationToken cancellationToken) =>
        DecideAsync(admin => decisions.ApproveListingAsync(admin, reviewId, request, cancellationToken), cancellationToken);

    /// <summary>AD56 — <c>POST /admin/market/listing-reviews/:reviewId/reject</c>.</summary>
    [HttpPost("listing-reviews/{reviewId:guid}/reject")]
    [Authorize(Policy = PolicyManageMarket)]
    [RateLimit("admin-write")]
    public Task<IActionResult> RejectListing(
        [FromServices] IMarketplaceDecisions decisions, Guid reviewId,
        [FromBody] StaffNoteRequest? request, CancellationToken cancellationToken) =>
        DecideAsync(admin => decisions.RejectListingAsync(admin, reviewId, request, cancellationToken), cancellationToken);

    /// <summary>AD57 — <c>POST /admin/market/seller-reviews/:reviewId/decide</c>.</summary>
    [HttpPost("seller-reviews/{reviewId:guid}/decide")]
    [Authorize(Policy = PolicyManageMarket)]
    [RateLimit("admin-write")]
    public Task<IActionResult> DecideSeller(
        [FromServices] IMarketplaceDecisions decisions, Guid reviewId,
        [FromBody] DecideSellerReviewRequest? request, CancellationToken cancellationToken) =>
        DecideAsync(admin => decisions.DecideSellerAsync(admin, reviewId, request, cancellationToken), cancellationToken);

    /// <summary>AD58 — <c>GET /admin/market/listings</c>.</summary>
    [HttpGet("listings")]
    [RateLimit("admin-read")]
    public Task<IActionResult> Listings(
        [FromServices] IMarketplaceAdminQueries queries, [FromQuery] AdminListingsRequest request,
        CancellationToken cancellationToken) =>
        ReadAsync(() => queries.ListListingsAsync(request, cancellationToken), cancellationToken);

    /// <summary>AD59 — <c>POST /admin/market/listings/:listingId/remove</c>.</summary>
    [HttpPost("listings/{listingId:guid}/remove")]
    [Authorize(Policy = PolicyManageMarket)]
    [RateLimit("admin-write")]
    public Task<IActionResult> RemoveListing(
        [FromServices] IMarketplaceDecisions decisions, Guid listingId,
        [FromBody] StaffNoteRequest? request, CancellationToken cancellationToken) =>
        DecideAsync(admin => decisions.RemoveListingAsync(admin, listingId, request, cancellationToken), cancellationToken);

    // ---------------- one road for all ----------------

    /// <param name="read">Null = the request cannot be answered.</param>
    private Task<IActionResult> ReadAsync<T>(Func<Task<T?>> read, CancellationToken cancellationToken) where T : class =>
        AsAdminAsync(
            async _ => await read() is { } answer ? Ok(answer) : Refuse(MarketAdminCodes.ValidationError), cancellationToken);

    private Task<IActionResult> DecideAsync<T>(
        Func<MarketAdmin, Task<AdminAnswer<T>>> decide, CancellationToken cancellationToken) where T : class =>
        AsAdminAsync(async admin =>
        {
            var answer = await decide(admin);
            if (answer.Refusal is not { } code) return Ok(answer.Value);
            var details = answer.Details;
            if (answer.RetryAfterSeconds > 0)
            {
                Response.Headers.RetryAfter = answer.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                details ??= new { retryAfterSeconds = answer.RetryAfterSeconds };
            }
            return Refuse(code, details);
        }, cancellationToken);

    /// <summary>These answers hold SteamIDs and reasons, so nothing may keep them.</summary>
    private async Task<IActionResult> AsAdminAsync(
        Func<MarketAdmin, Task<IActionResult>> run, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(User.FindFirstValue(AuthClaimTypes.UserId), out var adminId)) return Unauthorized();
        return await HttpContext.RequestServices.GetRequiredService<IMarketAdminCheck>()
                .MayActAsync(adminId, cancellationToken) switch
        {
            null => Unauthorized(),
            false => Refuse(MarketAdminCodes.AccountSuspended),
            true => await run(new MarketAdmin(adminId, HttpContext.Connection.RemoteIpAddress?.ToString())),
        };
    }

    private ObjectResult Refuse(string code, object? details = null)
    {
        var (status, message) = code switch
        {
            MarketAdminCodes.ValidationError => (StatusCodes.Status400BadRequest, "The request is not valid."),
            MarketAdminCodes.AccountSuspended => (StatusCodes.Status403Forbidden, "The account is suspended."),
            MarketAdminCodes.ReviewNotFound => (StatusCodes.Status404NotFound, "There is no such review."),
            MarketAdminCodes.ListingNotFound => (StatusCodes.Status404NotFound, "There is no such listing."),
            MarketAdminCodes.ReviewNotPending => (StatusCodes.Status409Conflict, "The review is not waiting any more."),
            MarketAdminCodes.ReviewPriceChanged =>
                (StatusCodes.Status409Conflict, "The listing has another price than the one expected."),
            MarketAdminCodes.ListingAlreadyClosed => (StatusCodes.Status409Conflict, "The listing is closed already."),
            MarketAdminCodes.Busy =>
                (StatusCodes.Status503ServiceUnavailable, "The marketplace is busy. Try again shortly."),
            _ => throw new InvalidOperationException($"No HTTP answer for {code}."),
        };
        return StatusCode(status, ApiResponse<object>.Fail(code, message, details, HttpContext.TraceIdentifier));
    }
}
