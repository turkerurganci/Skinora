using System.Text;
using System.Text.Json;
using Skinora.API.Services.Telemetry;
using Skinora.Shared.Enums;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>T172s — what a browser may put into the visit log (07 §10.4).</summary>
[Trait("Category", "Unit")]
public class VisitEventBatchTests
{
    private static readonly string VisitId = Guid.NewGuid().ToString();

    private static VisitEventBatch? Parse(object body) =>
        VisitEventBatch.TryParse(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body)));

    private static VisitEventBatch? ParseEvents(params object[] events) =>
        Parse(new { visitId = VisitId, locale = "tr", events });

    private static VisitSign? ParseOne(object e) => Assert.IsType<VisitEventBatch>(ParseEvents(e)).Signs.SingleOrDefault();

    [Fact]
    public void ValidBatch_IsRead()
    {
        var transactionId = Guid.NewGuid();
        var batch = Parse(new
        {
            visitId = VisitId,
            locale = "tr",
            referrerHost = "WWW.Google.com",
            events = new object[]
            {
                new { kind = "PAGE_VIEW", routeKey = "/transactions/[id]", transactionId, ageMs = 1500 },
                new { kind = "HEARTBEAT" },
            },
        });

        Assert.NotNull(batch);
        Assert.Equal(Guid.Parse(VisitId), batch.ClientVisitId);
        Assert.Equal("www.google.com", batch.ReferrerHost);
        Assert.Equal(new VisitSign(VisitEventKind.PAGE_VIEW, "/transactions/[id]", transactionId, null, null, 1500), batch.Signs[0]);
        Assert.Null(batch.Signs[1].Kind);
    }

    public static TheoryData<string, object> BadEvents => new()
    {
        { "unknown route", new { kind = "PAGE_VIEW", routeKey = "/nope" } },
        { "admin route", new { kind = "PAGE_VIEW", routeKey = "/admin/monitoring" } },
        { "dev route", new { kind = "PAGE_VIEW", routeKey = "/dev" } },
        { "real id instead of the template", new { kind = "PAGE_VIEW", routeKey = "/transactions/4f1c" } },
        { "no route", new { kind = "PAGE_VIEW" } },
        { "unknown action", new { kind = "ACTION", routeKey = "/", actionKey = "NOPE" } },
        { "action without key", new { kind = "ACTION", routeKey = "/" } },
        { "typed text in detail", new { kind = "ERROR", routeKey = "/", detail = "my address is T123" } },
        { "e-mail in detail", new { kind = "ERROR", routeKey = "/", detail = "A@B.COM" } },
        { "trailing newline in detail", new { kind = "ERROR", routeKey = "/", detail = "TIMEOUT\n" } },
        { "too long detail", new { kind = "ERROR", routeKey = "/", detail = new string('A', 101) } },
        { "unknown kind", new { kind = "TYPED", routeKey = "/" } },
        { "number as kind", new { kind = "0", routeKey = "/" } },
        { "wrong type", "text" },
    };

    [Theory]
    [MemberData(nameof(BadEvents))]
    public void BadEvent_IsDroppedAlone(string _, object bad)
    {
        var batch = ParseEvents(bad, new { kind = "PAGE_VIEW", routeKey = "/" });

        Assert.Equal("/", Assert.Single(batch!.Signs).RouteKey);
    }

    [Theory]
    [InlineData("not-a-guid", "tr")]
    [InlineData("00000000-0000-0000-0000-000000000000", "tr")]
    [InlineData(null, "de")]
    [InlineData(null, "")]
    public void BadEnvelope_IsRefused(string? visitId, string locale) =>
        Assert.Null(Parse(new { visitId = visitId ?? VisitId, locale, events = Array.Empty<object>() }));

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    public void BadJson_IsRefused(string body) => Assert.Null(VisitEventBatch.TryParse(Encoding.UTF8.GetBytes(body)));

    [Theory]
    [InlineData("https://google.com")]
    [InlineData("google.com/search?q=secret")]
    [InlineData("google.com:443")]
    [InlineData("192.168.1.1")]
    [InlineData("localhost")]
    public void Referrer_IsOnlyEverABareHost(string referrerHost) =>
        Assert.Null(Parse(new { visitId = VisitId, locale = "tr", referrerHost, events = Array.Empty<object>() })!.ReferrerHost);

    [Fact]
    public void Age_IsClamped_AndEventCountIsCapped()
    {
        Assert.Equal(60_000, ParseOne(new { kind = "PAGE_VIEW", routeKey = "/", ageMs = 9_000_000 })!.AgeMs);
        Assert.Equal(0, ParseOne(new { kind = "PAGE_VIEW", routeKey = "/", ageMs = -5 })!.AgeMs);

        var many = Enumerable.Repeat<object>(new { kind = "PAGE_VIEW", routeKey = "/" }, 60).ToArray();
        Assert.Equal(VisitEventBatch.MaxEvents, ParseEvents(many)!.Signs.Count);
    }

    [Fact]
    public void ActionKey_IsKeptOnlyOnActions()
    {
        var key = TelemetryCatalog.ActionKeys.First();
        Assert.Equal(key, ParseOne(new { kind = "ACTION", routeKey = "/", actionKey = key })!.ActionKey);
        Assert.Null(ParseOne(new { kind = "PAGE_VIEW", routeKey = "/", actionKey = "typed text" })!.ActionKey);
    }
}
