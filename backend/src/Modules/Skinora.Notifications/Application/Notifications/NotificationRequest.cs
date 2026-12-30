using Skinora.Notifications.Application.Templates;
using Skinora.Shared.Enums;

namespace Skinora.Notifications.Application.Notifications;

/// <summary>
/// Input contract for <see cref="INotificationDispatcher.DispatchAsync"/> —
/// describes a single notification fan-out request that originates from a
/// MediatR domain event handler.
/// </summary>
/// <remarks>
/// The dispatcher resolves the user's locale from <see cref="Skinora.Users.Domain.Entities.User.PreferredLanguage"/>,
/// renders the template via <see cref="Templates.INotificationTemplateResolver"/>,
/// writes the platform-in-app <see cref="Domain.Entities.Notification"/> row,
/// then fans out to enabled external channels per
/// <see cref="Domain.Entities.UserNotificationPreference"/> (05 §7.2–§7.4).
/// </remarks>
public sealed class NotificationRequest
{
    public required Guid UserId { get; init; }

    public required NotificationType Type { get; init; }

    public Guid? TransactionId { get; init; }

    /// <summary>
    /// WP8 — the <c>FraudFlag</c> id an <c>ADMIN_FLAG_ALERT</c> notification
    /// links to (07 §8.1 flag target). Persisted onto
    /// <see cref="Domain.Entities.Notification.FlagId"/> and surfaced as the
    /// <c>("flag", FlagId)</c> inbox target. NULL for every other type.
    /// </summary>
    public Guid? FlagId { get; init; }

    /// <summary>
    /// T183 — the marketplace order the notification links to (07 §13.9 N1,
    /// <c>market-order</c>). Separate from <see cref="TransactionId"/>: before the
    /// seller approves there is no transaction. NULL for every other type.
    /// </summary>
    public Guid? MarketplaceOrderId { get; init; }

    /// <summary>
    /// Template parameter map used by <see cref="Templates.INotificationTemplateResolver"/>
    /// to substitute <c>{Placeholder}</c> tokens in the resource string.
    /// Keys match the placeholder name without the braces; values are
    /// stringified verbatim. Missing keys yield literal placeholder text
    /// (no exception) so partially-filled templates remain safe (05 §7.3).
    /// </summary>
    public IReadOnlyDictionary<string, string> Parameters { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// T183 — placeholders whose value is text in the recipient's language: the
    /// placeholder name → the sentences that fill it, in order. Resolved by the
    /// dispatcher, which knows the language. Empty for every P2P notification.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<NotificationPhrase>> Phrases { get; init; } =
        new Dictionary<string, IReadOnlyList<NotificationPhrase>>(StringComparer.Ordinal);

    /// <summary>
    /// T172n — external channels this notification must NOT be delivered on,
    /// even when the recipient has them connected and enabled. The in-app row
    /// and the realtime push are not affected (the platform channel is always
    /// on, 05 §7.4). Used where another path already carries the same event to
    /// that channel — e.g. a Grafana money alarm for a network outage — so the
    /// operator is not told twice. Empty (the default) = every enabled channel.
    /// </summary>
    public IReadOnlyCollection<NotificationChannel> SuppressedChannels { get; init; } =
        Array.Empty<NotificationChannel>();
}
