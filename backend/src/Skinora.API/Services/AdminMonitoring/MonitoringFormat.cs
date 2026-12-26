using System.Globalization;

namespace Skinora.API.Services.AdminMonitoring;

/// <summary>Number formats of the monitoring responses — invariant, no grouping (07 §9.36).</summary>
public static class MonitoringFormat
{
    /// <summary>Stablecoin amounts: up to six decimals, like the other admin endpoints.</summary>
    public static string Money(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    public static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Percentages and minutes: one decimal; null stays null.</summary>
    public static string? Rounded(double? value) =>
        value is { } v ? Math.Round(v, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture) : null;

    /// <summary>
    /// Percentile of an ascending list with linear interpolation (the same
    /// definition as SQL's PERCENTILE_CONT); null for an empty list.
    /// </summary>
    public static double? Percentile(IReadOnlyList<double> ascending, double fraction)
    {
        if (ascending.Count == 0) return null;
        var position = (ascending.Count - 1) * fraction;
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        return ascending[lower] + (ascending[upper] - ascending[lower]) * (position - lower);
    }
}
