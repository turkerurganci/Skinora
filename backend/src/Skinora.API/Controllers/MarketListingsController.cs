using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.API.RateLimiting;
using Skinora.API.Services;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Configuration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Shared.Models;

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
