using Microsoft.EntityFrameworkCore;
using Skinora.Admin.Domain.Entities;
using Skinora.Auth.Configuration;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.Auth.Application.SteamAuthentication;

/// <summary>
/// EF Core-backed resolver that joins <see cref="User"/> → <see cref="AdminUserRole"/> →
/// <see cref="AdminRole"/> → <see cref="AdminRolePermission"/> in one query: it runs on
/// every admin request. Soft-deleted
/// rows are filtered automatically by the global query filters configured in
/// <c>AdminRoleConfiguration</c> / <c>AdminUserRoleConfiguration</c> /
/// <c>AdminRolePermissionConfiguration</c>.
/// </summary>
public sealed class AdminAuthorityResolver : IAdminAuthorityResolver
{
    private readonly AppDbContext _db;

    public AdminAuthorityResolver(AppDbContext db)
    {
        _db = db;
    }

    public async Task<AdminAuthority> ResolveAsync(
        Guid userId, CancellationToken cancellationToken)
    {
        // One row per permission; a role without any gives one row with null.
        var rows = await (
            from ur in _db.Set<AdminUserRole>().AsNoTracking()
            join u in _db.Set<User>() on ur.UserId equals u.Id
            join r in _db.Set<AdminRole>() on ur.AdminRoleId equals r.Id
            where ur.UserId == userId && !u.IsSuspended && !u.IsDeactivated
            from p in _db.Set<AdminRolePermission>().Where(p => p.AdminRoleId == r.Id).DefaultIfEmpty()
            select new { RoleId = r.Id, r.IsSuperAdmin, Permission = (string?)p!.Permission })
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            return AdminAuthority.None;
        }

        if (rows[0].IsSuperAdmin)
        {
            // PermissionAuthorizationHandler bypasses every requirement when
            // role = super_admin, so emitting individual permission claims is
            // unnecessary (and would inflate the JWT for no benefit).
            return new AdminAuthority(AuthRoles.SuperAdmin, []);
        }

        // An account has one role (assigning another replaces it); if the rows ever say otherwise,
        // the first one counts, not their sum.
        var permissions = rows
            .Where(r => r.RoleId == rows[0].RoleId)
            .Select(r => r.Permission)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToList();

        return new AdminAuthority(AuthRoles.Admin, permissions);
    }
}
