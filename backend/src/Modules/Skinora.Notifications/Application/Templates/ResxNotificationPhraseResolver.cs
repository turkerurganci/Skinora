using System.Globalization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Resources;

namespace Skinora.Notifications.Application.Templates;

/// <summary>
/// T183 — <see cref="INotificationPhraseResolver"/> over the embedded
/// <c>MarketplaceNotificationPhrases.&lt;culture&gt;.resx</c> family.
/// </summary>
/// <remarks>
/// A missing key is logged as an error and left out of the text: unlike a template
/// key, a phrase key can name an internal reason and must not be shown to a user.
/// </remarks>
public sealed class ResxNotificationPhraseResolver : INotificationPhraseResolver
{
    private readonly IStringLocalizer<MarketplaceNotificationPhrases> _localizer;
    private readonly ILogger<ResxNotificationPhraseResolver> _logger;

    public ResxNotificationPhraseResolver(
        IStringLocalizer<MarketplaceNotificationPhrases> localizer,
        ILogger<ResxNotificationPhraseResolver> logger)
    {
        _localizer = localizer;
        _logger = logger;
    }

    public string Resolve(IReadOnlyList<NotificationPhrase> phrases, string locale)
    {
        var culture = NotificationTemplateText.ResolveCulture(locale);
        // Chinese puts no space between sentences.
        var separator = culture.TwoLetterISOLanguageName == "zh" ? string.Empty : " ";

        return string.Join(separator, phrases
            .Select(phrase => ResolveOne(phrase, culture))
            .Where(text => text.Length > 0));
    }

    private string ResolveOne(NotificationPhrase phrase, CultureInfo culture)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = culture;
        try
        {
            var localized = _localizer[phrase.Key];
            if (!localized.ResourceNotFound)
            {
                return phrase.Parameters is null
                    ? localized.Value
                    : NotificationTemplateText.ApplyParameters(localized.Value, phrase.Parameters);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        _logger.LogError(
            "Notification phrase key {Key} missing for culture {Culture}; the sentence is left out.",
            phrase.Key,
            culture.Name);

        return string.Empty;
    }
}
