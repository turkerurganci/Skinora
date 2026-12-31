using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.API.RateLimiting;
using Skinora.API.Services;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Configuration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Shared.Models;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.API.Controllers;

/// <summary>
/// T182 — the marketplace's list, product, seller and selling endpoints (07 §13,
/// MK1–MK14, MK17, MK18).
/// </summary>
/// <remarks>
/// The four public reads (MK1–MK4, T189) opt out one by one with
/// <c>[AllowAnonymous]</c>. Each of them goes through <see cref="ReadAsync"/>:
/// open? → country allowed? → stored answer? → database, in that order.
/// </remarks>
[ApiController]
[Route("api/v1/market")]
[Authorize(Policy = AuthPolicies.Authenticated)]
public sealed class MarketListingsController : ControllerBase
{
    public const string ErrorClosed = "MARKETPLACE_CLOSED";
    public const string ErrorCountry = "GEO_BLOCKED";
    private const string ReadLimit = "market-read";
    private const string SteamLimit = "market-steam";

    /// <summary>MK1 — <c>GET /market/status</c>. The one read that also answers while closed.</summary>
    [HttpGet("status")]
    [AllowAnonymous]
    [RateLimit(ReadLimit, LocalFallback = true)]
    public Task<IActionResult> GetStatus(
        [FromServices] IMarketplaceBrowseService browse, CancellationToken cancellationToken) =>
        ReadAsync(
            "status", new { },
            _ => browse.GetStatusAsync(cancellationToken)!,
            closed: () => Ok(new ClosedMarketStatusDto()),
            notFound: null, cancellationToken);

    /// <summary>MK2 — <c>GET /market/products</c>.</summary>
    [HttpGet("products")]
    [AllowAnonymous]
    [RateLimit(ReadLimit, LocalFallback = true)]
    public async Task<IActionResult> ListProducts(
        [FromServices] IMarketplaceBrowseService browse,
        [FromQuery] ProductListRequest request,
        CancellationToken cancellationToken)
    {
        // Parsed first, answered last: a closed marketplace and a blocked country
        // say so whatever was asked.
        var valid = ProductListQuery.TryParse(request, out var query, out var error);
        return await ReadAsync<MarketProductListDto>(
            "products", query,
            valid ? async _ => await browse.ListProductsAsync(query, cancellationToken) : null,
            Closed, () => Refuse(StatusCodes.Status400BadRequest, "VALIDATION_ERROR", error), cancellationToken);
    }

    /// <summary>MK3 — <c>GET /market/products/:itemSlug</c>.</summary>
    [HttpGet("products/{itemSlug}")]
    [AllowAnonymous]
    [RateLimit(ReadLimit, LocalFallback = true)]
    public Task<IActionResult> GetProduct(
        [FromServices] IMarketplaceBrowseService browse,
        string itemSlug,
        [FromQuery] string? sortBy, [FromQuery] string? page, [FromQuery] string? pageSize,
        CancellationToken cancellationToken)
    {
        var query = ProductOffersQuery.Parse(sortBy, page, pageSize);
        return ReadAsync(
            "product", new { itemSlug, query },
            viewerId => browse.GetProductAsync(itemSlug, query, viewerId, cancellationToken),
            Closed, () => Refuse(StatusCodes.Status404NotFound, "PRODUCT_NOT_FOUND", "Product not found."),
            cancellationToken);
    }

    /// <summary>MK4 — <c>GET /market/sellers/:sellerId</c>.</summary>
    [HttpGet("sellers/{sellerId}")]
    [AllowAnonymous]
    [RateLimit(ReadLimit, LocalFallback = true)]
    public Task<IActionResult> GetSeller(
        [FromServices] IMarketplaceBrowseService browse,
        string sellerId,
        [FromQuery] string? page, [FromQuery] string? pageSize,
        CancellationToken cancellationToken)
    {
        var paging = MarketPaging.Parse(page, pageSize);
        // Text that is not an id gets the same answer as an unknown id.
        var known = Guid.TryParseExact(sellerId, "D", out var publicId);
        return ReadAsync<MarketSellerPageDto>(
            "seller", new { publicId, paging },
            known ? viewerId => browse.GetSellerAsync(publicId, paging, viewerId, cancellationToken) : null,
            Closed, () => Refuse(StatusCodes.Status404NotFound, "SELLER_NOT_FOUND", "Seller not found."),
            cancellationToken);
    }

    /// <summary>MK6 — <c>GET /market/sell/inventory</c>. Only the caller's own; nobody else can be named.</summary>
    [HttpGet("sell/inventory")]
    [RateLimit(SteamLimit)]
    public Task<IActionResult> GetSellInventory(
        [FromServices] ISellInventoryService inventory, [FromQuery] bool refresh, CancellationToken cancellationToken) =>
        SellAsync(sellerId => inventory.GetAsync(sellerId, refresh, cancellationToken));

    /// <summary>MK7 — <c>POST /market/sell/price-hints</c>.</summary>
    [HttpPost("sell/price-hints")]
    [RateLimit("user-read")]
    public Task<IActionResult> GetPriceHints(
        [FromServices] IPriceHintService hints, [FromBody] PriceHintsRequest request, CancellationToken cancellationToken) =>
        SellAsync(sellerId => hints.GetAsync(sellerId, request, cancellationToken));

    /// <summary>MK8 — <c>POST /market/listings</c>.</summary>
    [HttpPost("listings")]
    [RateLimit(SteamLimit)]
    public Task<IActionResult> Publish(
        [FromServices] IListingPublisher publisher, [FromBody] PublishRequest request, CancellationToken cancellationToken) =>
        SellAsync(sellerId => publisher.PublishAsync(sellerId, request, cancellationToken));

    /// <summary>MK12 — <c>POST /market/listings/reopen</c>.</summary>
    [HttpPost("listings/reopen")]
    [RateLimit(SteamLimit)]
    public Task<IActionResult> Reopen(
        [FromServices] IListingPublisher publisher, [FromBody] ReopenRequest request, CancellationToken cancellationToken) =>
        SellAsync(sellerId => publisher.ReopenAsync(sellerId, request, cancellationToken));

    /// <summary>MK9 — <c>PUT /market/listings/prices</c>.</summary>
    [HttpPut("listings/prices")]
    [RateLimit("user-write")]
    public Task<IActionResult> ChangePrices(
        [FromServices] IListingPriceChanger prices, [FromBody] ChangePricesRequest request,
        CancellationToken cancellationToken) =>
        SellAsync(sellerId => prices.ChangeAsync(sellerId, request, cancellationToken));

    /// <summary>MK10 — <c>POST /market/listings/extend</c>.</summary>
    [HttpPost("listings/extend")]
    [RateLimit("user-write")]
    public Task<IActionResult> Extend(
        [FromServices] IListingKeeper listings, [FromBody] ExtendRequest request, CancellationToken cancellationToken) =>
        SellAsync(sellerId => listings.ExtendAsync(sellerId, request, cancellationToken));

    /// <summary>MK11 — <c>DELETE /market/listings/:listingId</c>. Also while the marketplace is closed.</summary>
    [HttpDelete("listings/{listingId}")]
    [RateLimit("user-write")]
    public Task<IActionResult> Remove(
        [FromServices] IListingKeeper listings, string listingId, CancellationToken cancellationToken) =>
        SellAsync(sellerId => listings.RemoveAsync(
            sellerId, Guid.TryParseExact(listingId, "D", out var id) ? id : null, cancellationToken));

    /// <summary>MK13 — <c>GET /market/selling</c>. Also while closed, and to a suspended seller.</summary>
    [HttpGet("selling")]
    [RateLimit("user-read")]
    public Task<IActionResult> GetSelling(
        [FromServices] ISellerPanelService panel, CancellationToken cancellationToken) =>
        SellAsync(sellerId => panel.GetOverviewAsync(sellerId, cancellationToken));

    /// <summary>MK14 — <c>GET /market/selling/listings</c>. Also while closed, and to a suspended seller.</summary>
    [HttpGet("selling/listings")]
    [RateLimit("user-read")]
    public Task<IActionResult> ListOwn(
        [FromServices] ISellerPanelService panel,
        [FromQuery] string? state, [FromQuery] string? assetIds, [FromQuery] string? page, [FromQuery] string? pageSize,
        CancellationToken cancellationToken) =>
        SellAsync(sellerId => panel.ListAsync(
            sellerId, new SellerListingsRequest(state, assetIds, page, pageSize), cancellationToken));

    /// <summary>MK17 — <c>PUT /market/selling/availability</c>.</summary>
    [HttpPut("selling/availability")]
    [RateLimit("user-write")]
    public Task<IActionResult> SetAvailability(
        [FromServices] ISellerAvailability availability, [FromBody] AvailabilityRequest request,
        CancellationToken cancellationToken) =>
        SellAsync(sellerId => availability.SetAsync(sellerId, request, cancellationToken));

    /// <summary>MK18 — <c>POST /market/selling/reopen</c>.</summary>
    [HttpPost("selling/reopen")]
    [RateLimit(SteamLimit)]
    public Task<IActionResult> ReopenSelling(
        [FromServices] ISellerAvailability availability, CancellationToken cancellationToken) =>
        SellAsync(sellerId => availability.ReopenAsync(sellerId, cancellationToken));

    /// <summary>The seller's own answers: they hold item numbers and Steam prices, so nothing may keep them.</summary>
    private async Task<IActionResult> SellAsync<T>(Func<Guid, Task<SellingAnswer<T>>> run) where T : class
    {
        Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(User.FindFirstValue(AuthClaimTypes.UserId), out var sellerId)) return Unauthorized();

        var answer = await run(sellerId);
        if (answer.AccountGone) return Unauthorized();
        if (answer.Refusal is not { } refusal) return Ok(answer.Value);

        var (status, message) = Describe(refusal.Code);
        var details = refusal.Details;
        if (answer.RetryAfterSeconds > 0)
        {
            Response.Headers.RetryAfter = answer.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            details ??= new { retryAfterSeconds = answer.RetryAfterSeconds };
        }
        return StatusCode(
            status, ApiResponse<object>.Fail(refusal.Code, message, details, HttpContext.TraceIdentifier));
    }

    /// <summary>07 §13.1, §13.5, §13.6; a code T2 also has keeps its status there.</summary>
    private static (int Status, string Message) Describe(string code) => code switch
    {
        TransactionErrorCodes.ValidationError => (StatusCodes.Status400BadRequest, "The request is not valid."),
        SellingCodes.Closed => (StatusCodes.Status503ServiceUnavailable, "The marketplace is closed."),
        SellingCodes.Busy => (StatusCodes.Status503ServiceUnavailable, "The marketplace is busy. Try again shortly."),
        SellingCodes.Congested =>
            (StatusCodes.Status503ServiceUnavailable, "The marketplace is not taking new sales right now."),
        TransactionErrorCodes.SteamUnavailable => (StatusCodes.Status503ServiceUnavailable, "Steam could not be reached."),
        SellingCodes.ReadLimit => (StatusCodes.Status429TooManyRequests, "Too many Steam reads. Try again later."),
        TransactionErrorCodes.InventoryNotFound =>
            (StatusCodes.Status404NotFound, "This Steam account has no CS2 inventory."),
        SellingCodes.ListingNotFound => (StatusCodes.Status404NotFound, "Listing not found."),
        SellingCodes.ListingHasOrder => (StatusCodes.Status409Conflict, "The listing has an order."),
        TransactionErrorCodes.AccountSuspended => (StatusCodes.Status403Forbidden, "The account is suspended."),
        SellingCodes.SalesBanned => (StatusCodes.Status403Forbidden, "Selling on the marketplace is not allowed for now."),
        SellingCodes.UnderReview => (StatusCodes.Status403Forbidden, "The seller is under review."),
        SellingCodes.ReviewRejected => (StatusCodes.Status403Forbidden, "The seller review was not approved."),
        TransactionErrorCodes.SanctionsMatch => (StatusCodes.Status403Forbidden, "The payout address cannot be used."),
        TransactionErrorCodes.SteamAccountLimited => (StatusCodes.Status403Forbidden, "The Steam account cannot trade."),
        TransactionErrorCodes.SteamAccountTooNew =>
            (StatusCodes.Status403Forbidden, "The Steam account is too new to trade."),
        SellingCodes.NetworkNotSellable =>
            (StatusCodes.Status422UnprocessableEntity, "The network is not open on the marketplace."),
        SellingCodes.ListingLimitReached => (StatusCodes.Status422UnprocessableEntity, "The listing limit is reached."),
        TransactionErrorCodes.SellerWalletAddressMissing =>
            (StatusCodes.Status422UnprocessableEntity, "A payout address is missing."),
        TransactionErrorCodes.PayoutAddressCooldownActive =>
            (StatusCodes.Status422UnprocessableEntity, "The payout address was changed recently."),
        TransactionErrorCodes.InventoryPrivate =>
            (StatusCodes.Status422UnprocessableEntity, "The Steam inventory is private."),
        TransactionErrorCodes.MobileAuthenticatorRequired =>
            (StatusCodes.Status422UnprocessableEntity, "The Steam mobile authenticator is not active."),
        TransactionErrorCodes.AccountFlagged => (StatusCodes.Status422UnprocessableEntity, "The account is under review."),
        _ => throw new InvalidOperationException($"No HTTP answer for {code}."),
    };

    /// <summary>The one road to the public answers (⚠ GÜVENLİK: the order is the rule).</summary>
    /// <param name="read">Gets the signed-in viewer's id, if any. Null = the request itself is not answerable.</param>
    /// <param name="notFound">The answer when there is nothing to read.</param>
    private async Task<IActionResult> ReadAsync<T>(
        string endpoint, object query, Func<Guid?, Task<T?>>? read,
        Func<IActionResult> closed, Func<IActionResult>? notFound, CancellationToken cancellationToken)
        where T : class
    {
        // Neither a browser nor a proxy may keep an answer that depends on who asks and from where.
        Response.Headers.CacheControl = "no-store";
        var services = HttpContext.RequestServices;

        // From the database every time, also in front of the stored answers (05 §12.13).
        if (!await services.GetRequiredService<IMarketplaceTermsProvider>().IsOpenAsync(cancellationToken))
            return closed();

        Guid? viewerId = Guid.TryParse(User.FindFirstValue(AuthClaimTypes.UserId), out var id) ? id : null;
        // A signed-in user passed the same check at sign-in (03 §11a.1).
        if (viewerId is null && await IsCountryBlockedAsync(services, cancellationToken))
            return Refuse(StatusCodes.Status403Forbidden, ErrorCountry, "The marketplace is not available in your country.");

        if (read is null)
            return notFound!();
        var answer = viewerId is null
            ? await services.GetRequiredService<IMarketResponseCache>()
                .GetOrCreateAsync(endpoint, query, () => read(null))
            : await read(viewerId);
        return answer is null ? notFound!() : Ok(answer);
    }

    private async Task<bool> IsCountryBlockedAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        (await services.GetRequiredService<IGeoBlockCheck>()
            .EvaluateAsync(HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken)).IsBlocked;

    private IActionResult Closed() =>
        Refuse(StatusCodes.Status503ServiceUnavailable, ErrorClosed, "The marketplace is closed.");

    private ObjectResult Refuse(int status, string code, string message) =>
        StatusCode(status, ApiResponse<object>.Fail(code, message, traceId: HttpContext.TraceIdentifier));
}
