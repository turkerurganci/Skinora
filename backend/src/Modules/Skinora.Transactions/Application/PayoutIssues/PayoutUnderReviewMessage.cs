using Skinora.Shared.Domain;

namespace Skinora.Transactions.Application.PayoutIssues;

/// <summary>
/// T172t (⚠ PARA) — what a seller who reports a missing payout reads when the
/// outcome of the send is unknown: the money may have left, so the text says
/// neither "failed" nor "sent". In the four supported languages; English when
/// the language is unknown.
/// </summary>
public static class PayoutUnderReviewMessage
{
    private static readonly IReadOnlyDictionary<string, string> Texts =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["en"] = "Your payout is under review — our team is checking its result.",
            ["tr"] = "Ödemeniz inceleniyor — ekibimiz sonucunu kontrol ediyor.",
            ["es"] = "Tu pago está en revisión: nuestro equipo está comprobando el resultado.",
            ["zh"] = "您的付款正在审核中，我们的团队正在核实结果。",
        };

    public static string For(string? language) => Texts[SupportedLanguages.NormalizeOrDefault(language)];
}
