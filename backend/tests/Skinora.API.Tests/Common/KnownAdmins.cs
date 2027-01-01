using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Configuration;

namespace Skinora.API.Tests.Common;

/// <summary>
/// T227 — who is an admin, for the hosts that run without a database. The real
/// question (<see cref="AdminAuthorityResolver"/>) is tested with one.
/// </summary>
public sealed class KnownAdmins : IAdminAuthorityResolver
{
    public static readonly Guid Admin = new("a0000000-0000-0000-0000-000000000001");
    public static readonly Guid SuperAdmin = new("a0000000-0000-0000-0000-000000000003");

    /// <summary>Was an admin when the token was issued.</summary>
    public static readonly Guid FormerAdmin = new("a0000000-0000-0000-0000-000000000004");

    public static void Use(IServiceCollection services)
    {
        services.RemoveAll<IAdminAuthorityResolver>();
        services.AddSingleton<IAdminAuthorityResolver, KnownAdmins>();
    }

    public Task<AdminAuthority> ResolveAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(
        userId == Admin ? new AdminAuthority(AuthRoles.Admin, [])
        : userId == SuperAdmin ? new AdminAuthority(AuthRoles.SuperAdmin, [])
        : AdminAuthority.None);
}
