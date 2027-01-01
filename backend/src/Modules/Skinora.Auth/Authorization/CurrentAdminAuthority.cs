using System.Security.Claims;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Configuration;

namespace Skinora.Auth.Authorization;

/// <summary>
/// T227 (⚠ GÜVENLİK) — what the caller may do as an admin <b>now</b>. The one place
/// every admin gate asks: the endpoint policies, the job dashboard and the live
/// channels.
/// </summary>
/// <remarks>
/// A token is valid for minutes after it is issued, and its claims say who the holder
/// was then. Suspended, closed or stripped of the role meanwhile, they would go on
/// acting as an admin — approving money among other things — until it expires.
/// </remarks>
public interface ICurrentAdminAuthority
{
    /// <summary>
    /// The caller's authority from the database. Someone whose token does not call them
    /// an admin is not one, and costs no query; a new admin signs in again, as before.
    /// </summary>
    /// <remarks>An unreadable database throws: the request is not served.</remarks>
    Task<AdminAuthority> GetAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken = default);
}

/// <summary>Scoped: one request asks the database once, however many gates it passes.</summary>
public sealed class CurrentAdminAuthority(IAdminAuthorityResolver resolver) : ICurrentAdminAuthority
{
    private (Guid UserId, AdminAuthority Authority)? _read;

    public async Task<AdminAuthority> GetAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken = default)
    {
        // Read directly, not through IsInRole: independent of the bearer pipeline's claim mapping.
        if (principal?.FindFirstValue(AuthClaimTypes.Role) is not (AuthRoles.Admin or AuthRoles.SuperAdmin)
            || !Guid.TryParse(principal.FindFirstValue(AuthClaimTypes.UserId), out var userId))
        {
            return AdminAuthority.None;
        }

        if (_read is { } read && read.UserId == userId) return read.Authority;

        var authority = await resolver.ResolveAsync(userId, cancellationToken);
        _read = (userId, authority);
        return authority;
    }
}
