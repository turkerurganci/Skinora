using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;

namespace Skinora.Admin.Application.Notifications;

/// <summary>
/// Default <see cref="IAdminRecipientResolver"/> (WP8) — returns every admin
/// whose role counts right now (<see cref="ActiveAdmins"/>), the broadcast
/// audience for admin-targeted in-app notifications.
/// </summary>
/// <remarks>
/// <para>
/// A suspended or closed account gets nothing (T228). <c>Distinct</c> collapses
/// the N:M fan-out (a user with several roles is notified once).
/// </para>
/// <para>
/// When nobody is left the notification has no reader, so the operator hears of it
/// on the money-alarm path, which needs no admin account
/// (<see cref="IAdminRecipientResolver.NoActiveAdminAlarmKind"/>). It is not thrown
/// back to the outbox: the event's later consumers, the parties' own notifications
/// among them, would wait for an admin too.
/// </para>
/// </remarks>
public sealed class AdminRecipientResolver : IAdminRecipientResolver
{
    private readonly AppDbContext _db;
    private readonly IAdminMoneyAlarmObserver? _alarms;

    public AdminRecipientResolver(AppDbContext db, IAdminMoneyAlarmObserver? alarms = null)
    {
        _db = db;
        _alarms = alarms;
    }

    public async Task<IReadOnlyList<Guid>> GetAdminUserIdsAsync(CancellationToken cancellationToken)
    {
        var admins = await ActiveAdmins.Assignments(_db)
            .Select(r => r.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);

        if (admins.Count == 0) _alarms?.Raised(IAdminRecipientResolver.NoActiveAdminAlarmKind);
        return admins;
    }
}
