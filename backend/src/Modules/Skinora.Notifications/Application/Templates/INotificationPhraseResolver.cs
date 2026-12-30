namespace Skinora.Notifications.Application.Templates;

/// <summary>
/// T183 — turns <see cref="NotificationPhrase"/>s into text in the recipient's
/// language. Same fallback as the templates: English when the culture has no entry
/// (05 §7.3).
/// </summary>
public interface INotificationPhraseResolver
{
    /// <summary>Resolves the sentences in order and joins them into one paragraph.</summary>
    string Resolve(IReadOnlyList<NotificationPhrase> phrases, string locale);
}
