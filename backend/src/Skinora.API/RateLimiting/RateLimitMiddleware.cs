using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Skinora.Auth.Configuration;
using Skinora.Shared.Models;

namespace Skinora.API.RateLimiting;

/// <summary>
/// Reads <see cref="RateLimitAttribute"/> from the matched endpoint, computes
/// a partition key (user ID for authenticated policies, client IP otherwise)
/// and consults <see cref="IRateLimiterStore"/>. On every limited response it
/// stamps the X-RateLimit-* headers (07 §2.9). When the limit is exceeded it
/// short-circuits with a 429 + Retry-After + the platform error envelope
/// (07 §2.4) instead of forwarding the request.
///
/// Pipeline placement: AFTER UseAuthentication (we need the user ID claim)
/// and BEFORE UseAuthorization (don't burn permission checks on blocked
/// requests).
/// </summary>
public sealed class RateLimitMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IRateLimiterStore _store;
    private readonly RateLimitOptions _options;
    private readonly SteamOpenIdSettings _steamOpenId;
    private readonly ILogger<RateLimitMiddleware> _logger;
    private readonly InMemoryRateLimiterStore _localStore = new();
    private long _storeRetryAtMs;

    /// <summary>Error code returned in the envelope when the limit is hit.</summary>
    public const string RateLimitErrorCode = "RATE_LIMIT_EXCEEDED";

    /// <summary>Policy names that key on the authenticated user ID.</summary>
    private static readonly HashSet<string> UserScopedPolicies = new(StringComparer.OrdinalIgnoreCase)
    {
        "user-read",
        "user-write",
        "steam-inventory",
        "admin-read",
        "admin-write",
        "market-read",
        "market-steam",
        "public-profile",
    };

    /// <summary>
    /// T189 — policies that count an IPv6 visitor by /64. One connection owns at
    /// least that many addresses, so counting single ones would be no limit.
    /// </summary>
    private static readonly HashSet<string> NetworkScopedPolicies = new(StringComparer.OrdinalIgnoreCase)
    {
        "market-read",
        "market-steam",
        "public-profile",
    };

    /// <summary>How long a store that failed is left alone, and how long it is waited for (<see cref="RateLimitAttribute.LocalFallback"/>).</summary>
    private static readonly TimeSpan StoreRetryDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StorePatience = TimeSpan.FromMilliseconds(500);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public RateLimitMiddleware(
        RequestDelegate next,
        IRateLimiterStore store,
        IOptions<RateLimitOptions> options,
        IOptions<SteamOpenIdSettings> steamOpenId,
        ILogger<RateLimitMiddleware> logger)
    {
        _next = next;
        _store = store;
        _options = options.Value;
        _steamOpenId = steamOpenId.Value;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_options.Enabled)
        {
            await _next(context);
            return;
        }

        var attribute = context.GetEndpoint()?.Metadata.GetMetadata<RateLimitAttribute>();
        if (attribute is null)
        {
            // Opt-in: endpoints without [RateLimit] are not throttled.
            await _next(context);
            return;
        }

        if (!_options.Policies.TryGetValue(attribute.PolicyName, out var policy))
        {
            // Misconfiguration is loud — fail fast so it surfaces in dev/CI.
            throw new InvalidOperationException(
                $"Rate-limit policy '{attribute.PolicyName}' is not defined in configuration.");
        }

        var partitionKey = ResolvePartitionKey(context, attribute.PolicyName);
        if (policy.UserLimit is { } userLimit && partitionKey.StartsWith(UserKeyPrefix, StringComparison.Ordinal))
            policy = new RateLimitPolicy { Limit = userLimit, WindowSeconds = policy.WindowSeconds };
        if (attribute.SilentOnReject)
        {
            await InvokeSilentlyAsync(context, attribute.PolicyName, policy, partitionKey);
            return;
        }

        var result = attribute.LocalFallback
            ? await CheckWithLocalFallbackAsync(attribute.PolicyName, policy, partitionKey, context.RequestAborted)
            : await _store.CheckAndIncrementAsync(
                attribute.PolicyName,
                policy,
                partitionKey,
                context.RequestAborted);

        WriteRateLimitHeaders(context, result);

        if (result.Allowed)
        {
            await _next(context);
            return;
        }

        await WriteRateLimitedResponseAsync(context, result, attribute);
    }

    /// <summary><see cref="RateLimitAttribute.LocalFallback"/> endpoints.</summary>
    private async Task<RateLimitResult> CheckWithLocalFallbackAsync(
        string policyName, RateLimitPolicy policy, string partitionKey, CancellationToken cancellationToken)
    {
        if (Environment.TickCount64 >= Interlocked.Read(ref _storeRetryAtMs))
        {
            try
            {
                return await _store.CheckAndIncrementAsync(policyName, policy, partitionKey, cancellationToken)
                    .WaitAsync(StorePatience, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Interlocked.Exchange(
                    ref _storeRetryAtMs, Environment.TickCount64 + (long)StoreRetryDelay.TotalMilliseconds);
                _logger.LogWarning(ex, "Rate-limit store unavailable; policy {Policy} is counted locally.", policyName);
            }
        }
        return await _localStore.CheckAndIncrementAsync(policyName, policy, partitionKey, cancellationToken);
    }

    /// <summary><see cref="RateLimitAttribute.SilentOnReject"/> endpoints.</summary>
    private async Task InvokeSilentlyAsync(
        HttpContext context, string policyName, RateLimitPolicy policy, string partitionKey)
    {
        bool allowed;
        try
        {
            allowed = (await _store.CheckAndIncrementAsync(
                policyName, policy, partitionKey, context.RequestAborted)).Allowed;
        }
        catch (Exception ex)
        {
            // Debug: with Redis down this would be one line per page view, and
            // the health probe already reports the outage.
            _logger.LogDebug(ex, "Rate-limit store unavailable for silent policy {Policy}.", policyName);
            allowed = false;
        }

        if (allowed)
        {
            await _next(context);
            return;
        }
        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary>
    /// User-scoped policies key on the JWT 'sub' claim — falls back to the
    /// client IP if the request is anonymous (defensive: lets the limiter still
    /// work if a user-scoped policy is misapplied to an anonymous endpoint).
    /// IP-scoped policies (auth, public) always key on the client IP. For
    /// <c>market-read</c> and <c>public-profile</c> the fallback is the normal case
    /// of a visitor who has not signed in (07 §13.1).
    /// </summary>
    private static string ResolvePartitionKey(HttpContext context, string policyName)
    {
        if (UserScopedPolicies.Contains(policyName))
        {
            var userId = context.User.FindFirst(AuthClaimTypes.UserId)?.Value;
            if (!string.IsNullOrEmpty(userId))
            {
                return UserKeyPrefix + userId;
            }
        }

        return NetworkScopedPolicies.Contains(policyName)
            ? $"ip:{GetClientNetwork(context)}"
            : $"ip:{GetClientIp(context)}";
    }

    private const string UserKeyPrefix = "user:";

    private static string GetClientNetwork(HttpContext context)
    {
        var ip = context.Connection.RemoteIpAddress;
        if (ip is { IsIPv4MappedToIPv6: true })
            ip = ip.MapToIPv4();
        return ip is { AddressFamily: AddressFamily.InterNetworkV6 }
            ? $"{new IPAddress([.. ip.GetAddressBytes()[..8], .. new byte[8]])}/64"
            : ip?.ToString() ?? "unknown";
    }

    private static string GetClientIp(HttpContext context)
    {
        // Connection.RemoteIpAddress is what UseForwardedHeaders rewrites
        // when the reverse proxy is configured (T11+). Until then this is the
        // direct socket peer.
        var ip = context.Connection.RemoteIpAddress?.ToString();
        return string.IsNullOrEmpty(ip) ? "unknown" : ip;
    }

    private static void WriteRateLimitHeaders(HttpContext context, RateLimitResult result)
    {
        context.Response.Headers["X-RateLimit-Limit"] = result.Limit.ToString();
        context.Response.Headers["X-RateLimit-Remaining"] = result.Remaining.ToString();
        context.Response.Headers["X-RateLimit-Reset"] = result.ResetAtUnixSeconds.ToString();
    }

    private async Task WriteRateLimitedResponseAsync(
        HttpContext context, RateLimitResult result, RateLimitAttribute attribute)
    {
        _logger.LogWarning(
            "Rate limit exceeded. Path: {Path} Limit: {Limit} RetryAfter: {RetryAfter}s TraceId: {TraceId}",
            context.Request.Path,
            result.Limit,
            result.RetryAfterSeconds,
            context.TraceIdentifier);

        // WP11 — brute-force UX (05 §6.3, 07 §4.2 A1). Browser-navigation auth
        // endpoints (GET /auth/steam) cannot show a 429 JSON envelope to the
        // user, so redirect to the frontend callback with the spec'd
        // temporarily_locked error and a retry timer instead.
        if (attribute.RedirectToSteamCallbackOnReject)
        {
            context.Response.Headers["Retry-After"] = result.RetryAfterSeconds.ToString();
            context.Response.Redirect(BuildLockedRedirectUrl(result.RetryAfterSeconds));
            return;
        }

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.ContentType = "application/json";
        context.Response.Headers["Retry-After"] = result.RetryAfterSeconds.ToString();

        var envelope = ApiResponse<object>.Fail(
            code: RateLimitErrorCode,
            message: "Rate limit exceeded. Please retry after the indicated period.",
            details: null,
            traceId: context.TraceIdentifier);

        await context.Response.WriteAsync(JsonSerializer.Serialize(envelope, JsonOptions));
    }

    /// <summary>
    /// Builds the frontend callback URL carrying the temporarily_locked brute-force
    /// signal (07 §4.2 A1). Mirrors <c>AuthController.BuildFrontendUrl</c> so the
    /// callback screen receives the same shape it already parses.
    /// </summary>
    private string BuildLockedRedirectUrl(int retryAfterSeconds)
    {
        var builder = new UriBuilder(_steamOpenId.FrontendCallbackUrl);
        var existing = string.IsNullOrEmpty(builder.Query)
            ? string.Empty
            : builder.Query.TrimStart('?') + "&";
        builder.Query = $"{existing}error=temporarily_locked&retryAfter={retryAfterSeconds}";
        return builder.Uri.ToString();
    }
}
