namespace Skinora.API.RateLimiting;

/// <summary>
/// Marks a controller or action with the rate-limit policy that applies to
/// it. The middleware reads this attribute from the matched endpoint's
/// metadata and looks the policy up in <see cref="RateLimitOptions.Policies"/>.
///
/// Endpoints without the attribute are not rate-limited (opt-in model — see
/// T07 design notes).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class RateLimitAttribute : Attribute
{
    public RateLimitAttribute(string policyName)
    {
        PolicyName = policyName;
    }

    /// <summary>Policy name as defined in appsettings (e.g. "auth", "user-read").</summary>
    public string PolicyName { get; }

    /// <summary>
    /// WP11 — when true, a rate-limit rejection on this endpoint is surfaced as
    /// a 302 redirect to the frontend Steam callback with
    /// <c>?error=temporarily_locked&amp;retryAfter=N</c> instead of a 429 JSON
    /// envelope (05 §6.3 abuse throttling, 07 §4.2 A1). Set this only on
    /// browser-navigation auth endpoints (e.g. <c>GET /auth/steam</c>) where the
    /// caller is a full-page navigation, not a fetch that can read JSON.
    /// </summary>
    public bool RedirectToSteamCallbackOnReject { get; init; }

    /// <summary>
    /// T172s — when true, a rejected request and an unreachable limiter store
    /// are both answered with the endpoint's own 204, without rate-limit
    /// headers and without running the endpoint. For fire-and-forget telemetry
    /// whose contract is "always 204" (07 §10.4): the caller must neither learn
    /// what was dropped nor see an error when Redis is down.
    /// </summary>
    public bool SilentOnReject { get; init; }

    /// <summary>
    /// T189 — when true, an unreachable limiter store does not fail the request:
    /// this process counts by itself until the store is back. For the public
    /// marketplace reads, which must work without Redis (05 §12.11) and must not
    /// become unlimited because of it.
    /// </summary>
    public bool LocalFallback { get; init; }
}
