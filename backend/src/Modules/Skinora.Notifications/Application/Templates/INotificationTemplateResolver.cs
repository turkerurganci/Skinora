using Skinora.Shared.Enums;

namespace Skinora.Notifications.Application.Templates;

/// <summary>
/// Resolves a <see cref="NotificationType"/> + locale + parameter map into a
/// rendered <see cref="RenderedNotificationTemplate"/>. Locale fallback is
/// English when the requested culture has no resource entry (05 §7.3).
/// </summary>
public interface INotificationTemplateResolver
{
    /// <param name="templateKey">
    /// One of <see cref="NotificationTemplateKeys"/> when the event needs its own
    /// text under an existing type; <c>null</c> = the type's own template.
    /// </param>
    RenderedNotificationTemplate Resolve(
        NotificationType type,
        string locale,
        IReadOnlyDictionary<string, string> parameters,
        string? templateKey = null);
}

/// <summary>
/// T228 — texts that are not a <see cref="NotificationType"/> of their own: the
/// notification keeps its type (stored as an integer), only the wording differs.
/// Every key has a <c>_Title</c> and a <c>_Body</c> in all four languages
/// (<c>NotificationTemplateParityTests</c>).
/// </summary>
public static class NotificationTemplateKeys
{
    public const string EscalationSellerUnreadable = "ADMIN_ESCALATION_DELIVERY_SELLER_UNREADABLE";

    public static IReadOnlyList<string> All { get; } = [EscalationSellerUnreadable];
}
