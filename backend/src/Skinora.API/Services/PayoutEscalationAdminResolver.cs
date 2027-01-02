using Microsoft.EntityFrameworkCore;
using Skinora.Admin.Application.Notifications;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.PayoutIssues;

namespace Skinora.API.Services;

/// <summary>
/// Production <see cref="IPayoutEscalationAdminResolver"/> — picks the
/// earliest-assigned active admin (<see cref="ActiveAdmins"/>; T228: not a
/// suspended or closed account, who would never hear of it). Lives at
/// the API composition root because <c>Skinora.Transactions</c> cannot
/// reference <c>Skinora.Admin</c> (would be a project cycle peer to the
/// existing Disputes/Fraud convention).
/// </summary>
/// <remarks>
/// The "earliest-assigned" tiebreaker is intentionally simple — admins
/// rotate through escalations via T63's admin dashboard once it ships, and
/// per-issue load balancing is owned there, not here. Returning <c>null</c>
/// is allowed (e.g. a pristine deployment with no admin assignments yet);
/// the calling service surfaces the error explicitly rather than silently
/// dropping the escalation, and the operator gets
/// <see cref="IAdminRecipientResolver.NoActiveAdminAlarmKind"/>.
/// </remarks>
public sealed class PayoutEscalationAdminResolver : IPayoutEscalationAdminResolver
{
    private readonly AppDbContext _db;
    private readonly IAdminMoneyAlarmObserver _alarms;

    public PayoutEscalationAdminResolver(AppDbContext db, IAdminMoneyAlarmObserver alarms)
    {
        _db = db;
        _alarms = alarms;
    }

    public async Task<Guid?> ResolveAdminUserIdAsync(CancellationToken cancellationToken)
    {
        var admin = await ActiveAdmins.Assignments(_db)
            .OrderBy(r => r.AssignedAt)
            .Select(r => (Guid?)r.UserId)
            .FirstOrDefaultAsync(cancellationToken);

        if (admin is null) _alarms.Raised(IAdminRecipientResolver.NoActiveAdminAlarmKind);
        return admin;
    }
}
