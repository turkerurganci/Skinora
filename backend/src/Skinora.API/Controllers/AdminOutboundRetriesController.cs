using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.API.RateLimiting;
using Skinora.API.Services.WalletClosures;
using Skinora.Auth.Configuration;
using Skinora.Shared.Enums;
using Skinora.Shared.Models;

namespace Skinora.API.Controllers;

/// <summary>
/// AD66–AD70 — the two-person tool that opens a failed outbound row again
/// (T179, 07 §9.37). ⚠ PARA. Same permission as the closure tool (AD33–AD37);
/// the two admins are told apart by the authenticated id, never by the body.
/// </summary>
[ApiController]
[Route("api/v1/admin/wallets/outbound-retries")]
public sealed class AdminOutboundRetriesController : ControllerBase
{
    private const string PolicyManageSettings = AuthPolicies.PermissionPrefix + "MANAGE_SETTINGS";

    private readonly IOutboundRowRetryService _service;

    public AdminOutboundRetriesController(IOutboundRowRetryService service)
    {
        _service = service;
    }

    /// <summary>AD66 — <c>GET /admin/wallets/outbound-retries/candidates</c>.</summary>
    [HttpGet("candidates")]
    [Authorize(Policy = PolicyManageSettings)]
    [RateLimit("admin-read")]
    public async Task<IActionResult> Candidates(
        [FromQuery] BlockchainNetwork? network, CancellationToken cancellationToken) =>
        Ok(await _service.ListCandidatesAsync(network, cancellationToken));

    /// <summary>AD67 — <c>GET /admin/wallets/outbound-retries</c>.</summary>
    [HttpGet("")]
    [Authorize(Policy = PolicyManageSettings)]
    [RateLimit("admin-read")]
    public async Task<IActionResult> List(
        [FromQuery] OutboundRowRetryStatus? status,
        [FromQuery] BlockchainNetwork? network,
        CancellationToken cancellationToken) =>
        Ok(await _service.ListAsync(status, network, cancellationToken));

    /// <summary>AD68 — <c>POST /admin/wallets/outbound-retries</c> (request).</summary>
    [HttpPost("")]
    [Authorize(Policy = PolicyManageSettings)]
    [RateLimit("admin-write")]
    public async Task<IActionResult> Propose(
        [FromBody] ProposeOutboundRetryRequest? request, CancellationToken cancellationToken)
    {
        if (!TryGetAdminId(out var adminId)) return Unauthorized();
        if (request is null) return Map(RetryResult.Fail(RetryError.Validation, "Request body is required."));

        return Map(await _service.ProposeAsync(
            adminId, request.BlockchainTransactionId, request.Reason, ClientIp, cancellationToken));
    }

    /// <summary>AD69 — <c>POST /admin/wallets/outbound-retries/:id/approve</c> (a different admin; no body).</summary>
    [HttpPost("{id:guid}/approve")]
    [Authorize(Policy = PolicyManageSettings)]
    [RateLimit("admin-write")]
    public async Task<IActionResult> Approve(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetAdminId(out var adminId)) return Unauthorized();
        return Map(await _service.ApproveAsync(adminId, id, ClientIp, cancellationToken));
    }

    /// <summary>AD70 — <c>POST /admin/wallets/outbound-retries/:id/reject</c> (also withdraws one's own request).</summary>
    [HttpPost("{id:guid}/reject")]
    [Authorize(Policy = PolicyManageSettings)]
    [RateLimit("admin-write")]
    public async Task<IActionResult> Reject(
        Guid id, [FromBody] RejectOutboundRetryRequest? request, CancellationToken cancellationToken)
    {
        if (!TryGetAdminId(out var adminId)) return Unauthorized();
        return Map(await _service.RejectAsync(adminId, id, request?.Note, ClientIp, cancellationToken));
    }

    private string? ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString();

    private IActionResult Map(RetryResult result)
    {
        if (result.Error is not { } error) return Ok(result.Value);

        var status = error switch
        {
            RetryError.Validation => StatusCodes.Status400BadRequest,
            RetryError.SelfApproval => StatusCodes.Status403Forbidden,
            RetryError.RowNotFound or RetryError.RetryNotFound => StatusCodes.Status404NotFound,
            RetryError.RowNotOutbound or RetryError.RowTransferUnresolved or RetryError.HashSucceeded
                or RetryError.HashNotFound or RetryError.HashNotReverted => StatusCodes.Status422UnprocessableEntity,
            RetryError.ChainUnavailable => StatusCodes.Status502BadGateway,
            _ => StatusCodes.Status409Conflict,
        };
        var code = RetryErrorCodes.Of(error);
        return StatusCode(status, ApiResponse<object>.Fail(
            code, result.Message ?? code, traceId: HttpContext.TraceIdentifier));
    }

    private bool TryGetAdminId(out Guid adminId) =>
        Guid.TryParse(User.FindFirstValue(AuthClaimTypes.UserId), out adminId);
}

public sealed record ProposeOutboundRetryRequest(Guid BlockchainTransactionId, string? Reason);

public sealed record RejectOutboundRetryRequest(string? Note);
