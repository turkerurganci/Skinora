using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.Auth.Configuration;

namespace Skinora.API.Controllers;

/// <summary>
/// T182 — the marketplace's order endpoints for the two parties (07 §13,
/// MK5, MK15, MK19–MK24).
/// </summary>
/// <remarks>
/// Empty until T193–T196 add their endpoints.
/// </remarks>
[ApiController]
[Route("api/v1/market")]
[Authorize(Policy = AuthPolicies.Authenticated)]
public sealed class MarketOrdersController : ControllerBase;
