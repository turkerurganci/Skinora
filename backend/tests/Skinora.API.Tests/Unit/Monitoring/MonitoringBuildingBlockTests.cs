using System.Text;
using Skinora.API.Services.AdminMonitoring;
using Skinora.API.Services.Telemetry;
using Skinora.Shared.Enums;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>T172s — the pure parts behind /admin/monitoring (07 §9.36).</summary>
[Trait("Category", "Unit")]
public class MonitoringBuildingBlockTests
{
    private static readonly DateTime Now = new(2026, 12, 27, 14, 30, 0, DateTimeKind.Utc);

    // ---------- period ----------

    [Fact]
    public void Period_DefaultsToTheLast24Hours()
    {
        var period = MonitoringPeriod.TryCreate(null, null, null, Now, out var error)!;

        Assert.Null(error);
        Assert.Equal((Now.AddHours(-24), Now, 0), (period.From, period.To, period.TzOffsetMinutes));
        Assert.Equal((Now.AddHours(-48), Now.AddHours(-24)), (period.Previous.From, period.Previous.To));
    }

    [Theory]
    [InlineData("yesterday", null, null)]
    [InlineData(null, "13/13/2026", null)]
    [InlineData("2026-12-27T10:00:00Z", "2026-12-27T10:00:00Z", null)]
    [InlineData("2026-12-27T11:00:00Z", "2026-12-27T10:00:00Z", null)]
    [InlineData("2025-12-26T00:00:00Z", "2026-12-27T00:00:01Z", null)] // 366 days and a second
    [InlineData(null, null, 841)]
    [InlineData(null, null, -841)]
    [InlineData(null, "0001-01-01T00:00:00Z", null)]
    [InlineData("0001-01-01T00:00:00Z", "0001-03-01T00:00:00Z", null)]
    [InlineData("9999-12-01T00:00:00Z", "9999-12-31T00:00:00Z", null)]
    public void Period_RefusesUnusableInput(string? from, string? to, int? tzOffset)
    {
        Assert.Null(MonitoringPeriod.TryCreate(from, to, tzOffset, Now, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("2025-12-26T00:00:00Z", "2026-12-27T00:00:00Z", 840)] // exactly 366 days
    [InlineData("2026-12-27T13:00:00+03:00", "2026-12-27T14:00:00", -840)]
    public void Period_AcceptsTheLimits(string from, string to, int tzOffset)
    {
        var period = MonitoringPeriod.TryCreate(from, to, tzOffset, Now, out _)!;
        Assert.Equal(DateTimeKind.Utc, period.From.Kind);
    }

    [Fact]
    public void Buckets_AreHoursUpTo48Hours_ThenLocalDays()
    {
        var hourly = new MonitoringPeriod(Now.AddHours(-48), Now, 180);
        Assert.Equal(MonitoringBucket.HOUR, hourly.Bucket);
        var hours = hourly.BucketStarts();
        Assert.Equal(49, hours.Count); // 14:30 → 14:30 touches 49 clock hours
        Assert.Equal(new DateTime(2026, 12, 25, 14, 0, 0, DateTimeKind.Utc), hours[0]);

        var daily = new MonitoringPeriod(Now.AddHours(-49), Now, 180);
        Assert.Equal(MonitoringBucket.DAY, daily.Bucket);
        // A day in Turkey begins at 21:00 UTC the evening before.
        Assert.Equal(
            [Utc(24, 21), Utc(25, 21), Utc(26, 21)],
            daily.BucketStarts());

        static DateTime Utc(int day, int hour) => new(2026, 12, day, hour, 0, 0, DateTimeKind.Utc);
    }

    // ---------- numbers ----------

    [Fact]
    public void Percentile_InterpolatesLikeSqlPercentileCont()
    {
        Assert.Null(MonitoringFormat.Percentile([], 0.5));
        Assert.Equal(7, MonitoringFormat.Percentile([7], 0.9));
        Assert.Equal(2.5, MonitoringFormat.Percentile([1, 2, 3, 4], 0.5));
        Assert.Equal(3.7, MonitoringFormat.Percentile([1, 2, 3, 4], 0.9)!.Value, 6);
    }

    [Fact]
    public void Money_HasNoTrailingZerosAndNoGrouping() =>
        Assert.Equal("12345.6", MonitoringFormat.Money(12345.600000m));

    // ---------- cursor ----------

    [Fact]
    public void Cursor_RoundTrips()
    {
        var numeric = new ActivityCursor(Now.AddTicks(7), ActivityType.LOGIN, "42");
        var guid = new ActivityCursor(Now, ActivityType.VISIT_STARTED, Guid.NewGuid().ToString("D"));

        Assert.Equal(numeric, ActivityCursor.TryDecode(numeric.Encode()));
        Assert.Equal(guid, ActivityCursor.TryDecode(guid.Encode()));
    }

    [Theory]
    [InlineData("%%%")]
    [InlineData("abc")]
    [InlineData("1|LOGIN")]
    [InlineData("1|NOPE|1")]
    [InlineData("1|1|1")]
    [InlineData("-1|LOGIN|1")]
    [InlineData("9223372036854775807|LOGIN|1")]
    [InlineData("1|LOGIN|6f0c2f0e-9df5-4a53-8a0f-0d6a1f8f3f10")]
    [InlineData("1|VISIT_STARTED|1")]
    public void Cursor_RefusesForeignText(string text)
    {
        var encoded = System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
        Assert.Null(ActivityCursor.TryDecode(encoded));
        Assert.Null(ActivityCursor.TryDecode(text));
    }

    // ---------- CSV ----------

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+90", "'+90")]
    [InlineData("-5", "'-5")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tx", "'\tx")]
    [InlineData("\r=1", "\"'\r=1\"")]
    [InlineData("=HYPERLINK(\"http://x\",\"a\")", "\"'=HYPERLINK(\"\"http://x\"\",\"\"a\"\")\"")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("line\nbreak", "\"line\nbreak\"")]
    [InlineData("AK-47 | Kızıl Çizgi", "AK-47 | Kızıl Çizgi")]
    [InlineData(null, "")]
    public void Csv_NeutralisesFormulas_AndQuotes(string? cell, string expected)
    {
        var bytes = new CsvBuilder().Row(cell, "z").ToBytes();

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Equal($"{expected},z\r\n", Encoding.UTF8.GetString(bytes[3..]));
    }

    // ---------- error text ----------

    [Theory]
    [InlineData("Invalid `to` field: ali@example.com", "ali@example.com")]
    [InlineData("Invalid `to` field: Ali@Example.com and other@x.org", "ali@example.com")]
    [InlineData("chat 5551234 not found", "5551234")]
    public void NotificationError_LosesTheRecipient(string error, string target)
    {
        var text = MonitoringActivityService.WithoutTarget(error, target)!;

        Assert.DoesNotContain("@", text);
        Assert.DoesNotContain("5551234", text);
    }

    // ---------- user agent ----------

    private const string ChromeWindows =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    [Theory]
    [InlineData(ChromeWindows, "Chrome · Windows", VisitDeviceType.DESKTOP)]
    [InlineData(ChromeWindows + " Edg/131.0.0.0", "Edge · Windows", VisitDeviceType.DESKTOP)]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1", "Safari · iOS", VisitDeviceType.MOBILE)]
    [InlineData("Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36", "Chrome · Android", VisitDeviceType.MOBILE)]
    [InlineData("Mozilla/5.0 (Linux; Android 14; SM-X710) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36", "Chrome · Android", VisitDeviceType.TABLET)]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0", "Firefox · Linux", VisitDeviceType.DESKTOP)]
    [InlineData("something else", null, VisitDeviceType.DESKTOP)]
    public void UserAgent_IsNamed(string userAgent, string? device, VisitDeviceType type)
    {
        Assert.Equal(device, UserAgentDescriber.Describe(userAgent));
        Assert.Equal(type, UserAgentDescriber.DeviceTypeOf(userAgent));
        Assert.False(UserAgentDescriber.IsBot(userAgent));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)")]
    [InlineData("curl/8.4.0")]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) HeadlessChrome/131.0.0.0 Safari/537.36")]
    public void Robots_AreRecognised(string? userAgent) => Assert.True(UserAgentDescriber.IsBot(userAgent));
}
