using System.Globalization;

namespace Skinora.Notifications.Application.Templates;

/// <summary>Culture lookup and placeholder substitution shared by the template and phrase resolvers.</summary>
internal static class NotificationTemplateText
{
    /// <summary>Unknown or empty locale → invariant, i.e. the neutral (English) resource.</summary>
    public static CultureInfo ResolveCulture(string locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
            return CultureInfo.InvariantCulture;

        try
        {
            return CultureInfo.GetCultureInfo(locale);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    public static string ApplyParameters(string template, IReadOnlyDictionary<string, string> parameters)
    {
        var rendered = template;
        foreach (var pair in parameters)
        {
            rendered = rendered.Replace("{" + pair.Key + "}", pair.Value, StringComparison.Ordinal);
        }

        return rendered;
    }
}
