using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.Auth.Configuration;

namespace Skinora.API.Controllers;

/// <summary>
/// T182 — the marketplace's list, product, seller and selling endpoints (07 §13,
/// MK1–MK14, MK17, MK18).
/// </summary>
/// <remarks>
/// Empty until T189–T191 add their endpoints. The four public reads (MK1–MK4)
/// opt out one by one with <c>[AllowAnonymous]</c>.
/// </remarks>
[ApiController]
[Route("api/v1/market")]
[Authorize(Policy = AuthPolicies.Authenticated)]
public sealed class MarketListingsController : ControllerBase;
