using System.Net;
using System.Text;

namespace Skinora.Marketplace.Tests.Common;

/// <summary>
/// T188 — stands in for steamcommunity.com under the marketplace's real price client.
/// Nothing in the tests reaches Steam. Also compiled into Skinora.API.Tests.
/// </summary>
public sealed class ScriptedSteam : HttpMessageHandler
{
    private readonly List<string> _asked = [];

    /// <summary>What Steam answers for an item name; the default is a normal price.</summary>
    public Func<string, HttpResponseMessage> Answer { get; set; } = _ => Price("$13.10");

    /// <summary>The item names asked for, in order.</summary>
    public IReadOnlyList<string> Asked
    {
        get { lock (_asked) return [.. _asked]; }
    }

    public Uri? LastAddress { get; private set; }

    public void Forget()
    {
        lock (_asked) _asked.Clear();
    }

    public static HttpResponseMessage Price(string median) =>
        Body($$"""{"success":true,"lowest_price":"$12.50","volume":"1,234","median_price":"{{median}}"}""");

    public static HttpResponseMessage Body(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Blocked(int? retryAfterSeconds = null)
    {
        var response = Body("null", HttpStatusCode.TooManyRequests);
        if (retryAfterSeconds is { } seconds)
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
        return response;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastAddress = request.RequestUri!;
        var name = Uri.UnescapeDataString(request.RequestUri!.Query.Split("market_hash_name=")[1]);
        lock (_asked) _asked.Add(name);
        return Task.FromResult(Answer(name));
    }
}
