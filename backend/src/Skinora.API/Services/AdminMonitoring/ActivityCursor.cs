using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace Skinora.API.Services.AdminMonitoring;

/// <summary>
/// Position in the activity feed: the last item already shown (T172s). The feed
/// is ordered by time (newest first), then type, then id (highest first); all
/// three are part of the position, so events of the same instant are neither
/// skipped nor repeated.
/// </summary>
public sealed record ActivityCursor(DateTime At, ActivityType Type, string Id)
{
    public string Encode() => Base64Url.EncodeToString(Encoding.ASCII.GetBytes(
        string.Create(CultureInfo.InvariantCulture, $"{At.Ticks}|{Type}|{Id}")));

    /// <summary>Null when the text is not a position this feed produced.</summary>
    public static ActivityCursor? TryDecode(string raw)
    {
        if (raw.Length > 200 || !Base64Url.IsValid(raw)) return null;
        var parts = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(raw)).Split('|');
        if (parts.Length != 3
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTime.MaxValue.Ticks
            || !Enum.GetNames<ActivityType>().Contains(parts[1], StringComparer.Ordinal))
        {
            return null;
        }

        var type = Enum.Parse<ActivityType>(parts[1]);
        var isValidId = HasNumericId(type)
            ? long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out _)
            : Guid.TryParseExact(parts[2], "D", out _);
        return isValidId ? new ActivityCursor(new DateTime(ticks, DateTimeKind.Utc), type, parts[2]) : null;
    }

    /// <summary>Types whose source table has a bigint key; the others use a GUID.</summary>
    public static bool HasNumericId(ActivityType type) => type
        is ActivityType.LOGIN
        or ActivityType.LOGIN_REJECTED
        or ActivityType.TRANSACTION_STATUS
        or ActivityType.ADMIN_ACTION;
}
