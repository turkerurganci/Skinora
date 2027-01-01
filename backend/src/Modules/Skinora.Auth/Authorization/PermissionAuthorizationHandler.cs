using Microsoft.AspNetCore.Authorization;
using Skinora.Auth.Application.SteamAuthentication;

namespace Skinora.Auth.Authorization;

/// <summary>
/// Handles <see cref="PermissionRequirement"/> and <see cref="AdminRoleRequirement"/>,
/// i.e. every admin policy, with the authority the caller holds in the database at the
/// moment of the request (T227, <see cref="ICurrentAdminAuthority"/>).
/// Super admins automatically satisfy all of them.
/// </summary>
/// <remarks>
/// A requirement that names several permissions is satisfied by holding
/// <b>any</b> one of them (<see cref="PermissionRequirement.Permissions"/>).
/// </remarks>
public sealed class PermissionAuthorizationHandler(ICurrentAdminAuthority current) : IAuthorizationHandler
{
    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        foreach (var requirement in context.PendingRequirements.ToList())
        {
            if (requirement is not (PermissionRequirement or AdminRoleRequirement)) continue;

            var authority = await current.GetAsync(context.User);
            if (IsMet(requirement, authority)) context.Succeed(requirement);
        }
    }

    private static bool IsMet(IAuthorizationRequirement requirement, AdminAuthority authority) => requirement switch
    {
        PermissionRequirement permission => authority.HoldsAny(permission.Permissions),
        AdminRoleRequirement role => role.SuperAdminOnly ? authority.IsSuperAdmin : authority.IsAdmin,
        _ => false,
    };
}
