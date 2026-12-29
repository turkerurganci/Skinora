using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.Auth.Configuration;

namespace Skinora.API.Controllers;

/// <summary>
/// T182 (⚠ PARA) — the admin's decisions on marketplace payments (07 §13.8, AD64, AD65).
/// </summary>
/// <remarks>
/// Empty until T200 and T202 add their endpoints. Separate from
/// <see cref="AdminMarketController"/>: these two take <c>MANAGE_SETTINGS</c> and
/// <c>CANCEL_TRANSACTIONS</c>, not <c>VIEW_MARKET</c>. Each endpoint must name its
/// permission.
/// </remarks>
[ApiController]
[Route("api/v1/admin/market")]
[Authorize(Policy = AuthPolicies.AdminAccess)]
public sealed class AdminMarketPaymentsController : ControllerBase;
