namespace Skinora.Notifications.Application.Templates;

/// <summary>
/// T183 — a sentence that depends on the recipient's language. The consumer does
/// not know the language, so it names the sentence and the dispatcher resolves it
/// together with the template.
/// </summary>
/// <param name="Key">Key in the <c>MarketplaceNotificationPhrases</c> resource family.</param>
/// <param name="Parameters">Values for the <c>{Placeholder}</c> tokens inside the sentence.</param>
public sealed record NotificationPhrase(
    string Key,
    IReadOnlyDictionary<string, string>? Parameters = null);
