namespace Skinora.Shared.Notifications;

/// <summary>
/// T191 — whether a user gets notifications outside the platform. A seller without such a
/// channel is warned on the marketplace's panel (04 §7.15). Implemented by the
/// Notifications module, which other modules may not reference.
/// </summary>
public interface IExternalNotificationReach
{
    Task<bool> HasChannelAsync(Guid userId, CancellationToken cancellationToken);
}
