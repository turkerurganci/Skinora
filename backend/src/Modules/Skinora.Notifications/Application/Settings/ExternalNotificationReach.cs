using Microsoft.EntityFrameworkCore;
using Skinora.Notifications.Domain.Entities;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;

namespace Skinora.Notifications.Application.Settings;

/// <summary>T191 — asks what <c>NotificationDispatcher</c> asks before it opens a delivery.</summary>
public sealed class ExternalNotificationReach : IExternalNotificationReach
{
    private readonly AppDbContext _db;
    private readonly INotificationChannelAvailability _channels;

    public ExternalNotificationReach(AppDbContext db, INotificationChannelAvailability channels)
    {
        _db = db;
        _channels = channels;
    }

    public async Task<bool> HasChannelAsync(Guid userId, CancellationToken cancellationToken) =>
        (await _db.Set<UserNotificationPreference>()
            .Where(p => p.UserId == userId && p.IsEnabled && p.ExternalId != null && p.ExternalId != string.Empty)
            .Select(p => p.Channel)
            .ToListAsync(cancellationToken))
        .Any(_channels.IsAvailable);
}
