using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Admin.Domain.Entities;
using Skinora.Auth.Configuration;
using Skinora.Shared.Persistence;

namespace Skinora.API.Tests.Common;

/// <summary>
/// T227 — the admin rows behind a test's hand-made token. An admin endpoint asks
/// the database who the caller is now, so a token alone opens nothing.
/// </summary>
public static class AdminRows
{
    /// <summary>
    /// Gives the user, in the database, the role and the permissions the token names.
    /// A user who already has a role keeps it: that role is the test's own subject.
    /// </summary>
    public static void Grant(
        IServiceProvider services, Guid userId, string role, IEnumerable<string>? permissions = null)
    {
        if (role == AuthRoles.User) return;
        using var scope = services.CreateScope();
        Grant(scope.ServiceProvider.GetRequiredService<AppDbContext>(), userId, role, permissions);
    }

    /// <summary>For a factory's reset: these rows point at the users it deletes.</summary>
    public static void Clear(AppDbContext db)
    {
        db.Set<AdminUserRole>().IgnoreQueryFilters().ExecuteDelete();
        db.Set<AdminRolePermission>().IgnoreQueryFilters().ExecuteDelete();
        db.Set<AdminRole>().IgnoreQueryFilters().ExecuteDelete();
    }

    /// <inheritdoc cref="Grant(IServiceProvider, Guid, string, IEnumerable{string}?)"/>
    public static void Grant(
        AppDbContext db, Guid userId, string role, IEnumerable<string>? permissions = null)
    {
        if (role == AuthRoles.User || db.Set<AdminUserRole>().Any(r => r.UserId == userId)) return;

        var adminRole = new AdminRole
        {
            Id = Guid.NewGuid(),
            Name = $"token {Guid.NewGuid():N}",
            IsSuperAdmin = role == AuthRoles.SuperAdmin,
        };
        db.Set<AdminRole>().Add(adminRole);
        db.Set<AdminRolePermission>().AddRange((permissions ?? []).Distinct().Select(p => new AdminRolePermission
        {
            Id = Guid.NewGuid(),
            AdminRoleId = adminRole.Id,
            Permission = p,
        }));
        db.Set<AdminUserRole>().Add(new AdminUserRole
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            AdminRoleId = adminRole.Id,
            AssignedAt = DateTime.UtcNow,
        });
        db.SaveChanges();
    }
}
