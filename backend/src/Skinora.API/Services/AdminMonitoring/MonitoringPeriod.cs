using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Skinora.API.Services.AdminMonitoring;

public enum MonitoringBucket
{
    HOUR,
    DAY,
}

/// <summary>
/// The time range of a monitoring request (07 §9.36, T172s): half-open
/// <c>[From, To)</c> in UTC. <see cref="TzOffsetMinutes"/> is minutes AHEAD of
/// UTC (Turkey = 180) and only decides where a day begins.
/// </summary>
public sealed record MonitoringPeriod(DateTime From, DateTime To, int TzOffsetMinutes)
{
    public static readonly TimeSpan DefaultLength = TimeSpan.FromHours(24);
    public static readonly TimeSpan MaxLength = TimeSpan.FromDays(366);
    public static readonly TimeSpan HourlyUpTo = TimeSpan.FromHours(48);
    public const int MaxTzOffsetMinutes = 840;

    public MonitoringBucket Bucket => To - From <= HourlyUpTo ? MonitoringBucket.HOUR : MonitoringBucket.DAY;

    /// <summary>The range of equal length right before this one.</summary>
    public MonitoringPeriod Previous => this with { From = From - (To - From), To = From };

    /// <summary>Parses the query; null with a message when it is not usable.</summary>
    public static MonitoringPeriod? TryCreate(
        string? from, string? to, int? tzOffset, DateTime now, out string? error)
    {
        error = null;
        if (!TryParseUtc(from, out var fromUtc) || !TryParseUtc(to, out var toUtc))
        {
            error = "from and to must be ISO 8601 UTC timestamps.";
            return null;
        }
        if (tzOffset is < -MaxTzOffsetMinutes or > MaxTzOffsetMinutes)
        {
            error = $"tzOffset must be between -{MaxTzOffsetMinutes} and {MaxTzOffsetMinutes} minutes.";
            return null;
        }

        var end = toUtc ?? now;
        if (fromUtc is null && end - DateTime.MinValue < DefaultLength)
        {
            error = "to is out of range.";
            return null;
        }
        var start = fromUtc ?? end - DefaultLength;
        if (start >= end)
        {
            error = "from must be earlier than to.";
            return null;
        }
        if (end - start > MaxLength)
        {
            error = $"The range may not exceed {MaxLength.TotalDays:0} days.";
            return null;
        }
        // The previous period and the day shift must stay inside DateTime.
        if (start.Year < 1900 || end.Year > 9000)
        {
            error = "from and to are out of range.";
            return null;
        }
        return new MonitoringPeriod(start, end, tzOffset ?? 0);
    }

    /// <summary>First bucket's start on the grouping clock (UTC hour, or local midnight).</summary>
    private DateTime Anchor => Bucket == MonitoringBucket.HOUR
        ? From.Date.AddHours(From.Hour)
        : From.AddMinutes(TzOffsetMinutes).Date;

    /// <summary>
    /// UTC start of every bucket, empty ones included. The first may begin
    /// before <see cref="From"/>; only rows inside the range are counted in it.
    /// </summary>
    public IReadOnlyList<DateTime> BucketStarts()
    {
        var starts = new List<DateTime>();
        var step = Bucket == MonitoringBucket.HOUR ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1);
        var first = Bucket == MonitoringBucket.HOUR ? Anchor : Anchor.AddMinutes(-TzOffsetMinutes);
        for (var at = DateTime.SpecifyKind(first, DateTimeKind.Utc); at < To; at += step) starts.Add(at);
        return starts;
    }

    /// <summary>Rows per bucket index, grouped in the database.</summary>
    public async Task<IReadOnlyDictionary<int, int>> CountByBucketAsync(
        IQueryable<DateTime> times, CancellationToken cancellationToken)
    {
        var rows = await BucketRows(times.Select(t => new TimedKey { At = t }))
            .GroupBy(r => r.Bucket)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Key, r => r.Count);
    }

    /// <summary>
    /// Attaches the bucket index. DATEDIFF counts crossed boundaries, so against
    /// an anchor that sits on a boundary it is the floor the buckets need.
    /// </summary>
    public IQueryable<BucketRow> BucketRows(IQueryable<TimedKey> rows)
    {
        var anchor = Anchor;
        var offset = TzOffsetMinutes;
        return Bucket == MonitoringBucket.HOUR
            ? rows.Select(r => new BucketRow
            {
                Bucket = EF.Functions.DateDiffHour(anchor, r.At),
                Key = r.Key,
                Amount = r.Amount,
            })
            : rows.Select(r => new BucketRow
            {
                Bucket = EF.Functions.DateDiffDay(anchor, r.At.AddMinutes(offset)),
                Key = r.Key,
                Amount = r.Amount,
            });
    }

    private static bool TryParseUtc(string? raw, out DateTime? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        if (!DateTimeOffset.TryParse(
                raw, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return false;
        }
        value = parsed.UtcDateTime;
        return true;
    }
}

/// <summary>One row to be counted per bucket: when, and optionally whom or how much.</summary>
public sealed class TimedKey
{
    public DateTime At { get; set; }
    public string? Key { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>A <see cref="TimedKey"/> with its bucket index.</summary>
public sealed class BucketRow
{
    public int Bucket { get; set; }
    public string? Key { get; set; }
    public decimal Amount { get; set; }
}
