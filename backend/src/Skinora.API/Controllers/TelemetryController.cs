using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.API.RateLimiting;
using Skinora.API.Services.Telemetry;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Configuration;

namespace Skinora.API.Controllers;

/// <summary>
/// P4 — <c>POST /telemetry/events</c> (07 §10.4, T172s): the browser reports
/// what happened during a visit.
/// </summary>
/// <remarks>
/// Always 204, whatever was accepted: the answer must not tell a caller which
/// keys exist, whether a cap was hit or whether anything was stored. A valid
/// bearer token links the visit to its account; an expired or missing one makes
/// the batch anonymous and never causes a 401.
/// </remarks>
[ApiController]
[Route("api/v1/telemetry")]
[AllowAnonymous]
public sealed class TelemetryController : ControllerBase
{
    private readonly IVisitRecorder _recorder;
    private readonly ILoginCountryLookup _country;

    public TelemetryController(IVisitRecorder recorder, ILoginCountryLookup country)
    {
        _recorder = recorder;
        _country = country;
    }

    [HttpPost("events")]
    [RateLimit("telemetry", SilentOnReject = true)]
    public async Task<IActionResult> RecordEvents(CancellationToken cancellationToken)
    {
        // Read by hand: [FromBody] would answer a malformed body with 400 and
        // an unexpected content type with 415.
        var body = await ReadBodyAsync(cancellationToken);
        if (body is not null && VisitEventBatch.TryParse(body.Value) is { } batch)
        {
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
            var caller = new VisitCaller(
                UserId: Guid.TryParse(User.FindFirstValue(AuthClaimTypes.UserId), out var userId) ? userId : null,
                IpAddress: ip,
                UserAgent: Request.Headers.UserAgent.ToString(),
                CountryCode: _country.Resolve(ip),
                OwnHost: Request.Host.Host);
            await _recorder.RecordAsync(batch, caller, cancellationToken);
        }
        return NoContent();
    }

    /// <summary>The body, or null when it is larger than allowed or breaks off.</summary>
    private async Task<ReadOnlyMemory<byte>?> ReadBodyAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[VisitEventBatch.MaxBodyBytes + 1];
        var length = 0;
        try
        {
            int read;
            while (length < buffer.Length
                && (read = await Request.Body.ReadAsync(buffer.AsMemory(length), cancellationToken)) > 0)
            {
                length += read;
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            return null;
        }
        return length is 0 or > VisitEventBatch.MaxBodyBytes ? null : buffer.AsMemory(0, length);
    }
}
