using Microsoft.EntityFrameworkCore;
using Skinora.Admin.Domain.Entities;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.Admin.Application.Notifications;

/// <summary>
/// T228 — the role assignments that count right now. The same test as the one a
/// request passes (T227, <c>AdminAuthorityResolver</c>): the account is open and
/// not suspended, and neither the assignment nor the role is deleted. Who may not
/// open the panel is not told what happens in it either.
/// </summary>
public static class ActiveAdmins
{
    public static IQueryable<AdminUserRole> Assignments(AppDbContext db) =>
        from assignment in db.Set<AdminUserRole>().AsNoTracking()
        join user in db.Set<User>() on assignment.UserId equals user.Id
        join role in db.Set<AdminRole>() on assignment.AdminRoleId equals role.Id
        where !user.IsSuspended && !user.IsDeactivated
        select assignment;
}
