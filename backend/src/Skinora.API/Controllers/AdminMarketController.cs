using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.Auth.Configuration;

namespace Skinora.API.Controllers;

/// <summary>
/// T182 — the marketplace admin screen: summary, reviews, listings, orders and
/// capacity (07 §13.8, AD52–AD63).
/// </summary>
/// <remarks>
/// Empty until T192, T204 and T206 add their endpoints. Reading takes
/// <c>VIEW_MARKET</c>; an endpoint that decides names its own permission as well.
/// </remarks>
[ApiController]
[Route("api/v1/admin/market")]
[Authorize(Policy = AuthPolicies.PermissionPrefix + "VIEW_MARKET")]
public sealed class AdminMarketController : ControllerBase;
