using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Skinora.Auth.Application.SteamAuthentication;

/// <summary>
/// Country of the current request for the login records (T172s) — the
/// geo-block's resolver, with one extra promise: it never throws, because a
/// missing country must not fail a login.
/// </summary>
public interface ILoginCountryLookup
{
    /// <summary>Upper-case ISO-3166-1 alpha-2 code, or null when unknown.</summary>
    string? Resolve(string? ipAddress);
}

/// <inheritdoc cref="ILoginCountryLookup"/>
public sealed class LoginCountryLookup : ILoginCountryLookup
{
    private readonly ICountryResolver _resolver;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<LoginCountryLookup> _logger;

    public LoginCountryLookup(
        ICountryResolver resolver,
        IHttpContextAccessor httpContextAccessor,
        ILogger<LoginCountryLookup> logger)
    {
        _resolver = resolver;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
    }

    public string? Resolve(string? ipAddress)
    {
        try
        {
            var code = _resolver.ResolveCountry(_httpContextAccessor.HttpContext, ipAddress);
            return code is { Length: 2 } ? code.ToUpperInvariant() : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Country lookup failed; the record is written without a country.");
            return null;
        }
    }
}
