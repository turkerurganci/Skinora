using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.Auth.Configuration;

namespace Skinora.API.Controllers;

/// <summary>
/// T182 — the seller's marketplace payments (07 §13, MK16).
/// </summary>
/// <remarks>
/// Empty until T204 adds its endpoint.
/// </remarks>
[ApiController]
[Route("api/v1/market")]
[Authorize(Policy = AuthPolicies.Authenticated)]
public sealed class MarketPaymentsController : ControllerBase;
