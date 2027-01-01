using Microsoft.AspNetCore.Authorization;

namespace Skinora.Auth.Authorization;

/// <summary>
/// Requires any admin role, or the super admin role. Decided by
/// <see cref="PermissionAuthorizationHandler"/>.
/// </summary>
public sealed record AdminRoleRequirement(bool SuperAdminOnly) : IAuthorizationRequirement;
