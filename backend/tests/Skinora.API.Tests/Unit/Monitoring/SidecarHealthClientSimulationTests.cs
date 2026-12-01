using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Skinora.API.Monitoring;
using Skinora.Steam.Application.Inventory;
using Skinora.Transactions.Application.PaymentAddresses;

namespace Skinora.API.Tests.Unit.Monitoring;

/// <summary>
/// T172d T12 (health half) — the trial Steam simulation marks its <c>/health</c>
/// with <c>X-Skinora-Steam-Simulated</c>. The Steam component counts it healthy
/// only while <c>SteamSidecar:AllowSimulated</c> is on; a blockchain address
/// answering as the simulation is unhealthy whatever the setting.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SidecarHealthClientSimulationTests
{
    private sealed class Handler(bool simulated, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (simulated) response.Headers.TryAddWithoutValidation(SteamSimulatedAnswer.HeaderName, "1");
            return Task.FromResult(response);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static SidecarHealthClient Client(HttpMessageHandler handler, bool allow)
    {
        var services = new ServiceCollection();
        services.Configure<BlockchainSidecarOptions>(o => o.BaseUrl = "http://tron:5200");
        var provider = services.BuildServiceProvider();
        return new SidecarHealthClient(
            new Factory(handler),
            Options.Create(new SteamSidecarOptions { BaseUrl = "http://skinora-steam-fake:5100", AllowSimulated = allow }),
            provider.GetRequiredService<IOptionsMonitor<BlockchainSidecarOptions>>(),
            NullLogger<SidecarHealthClient>.Instance);
    }

    private const string FakeHealth = """{"status":"ok","service":"skinora-steam-fake","simulated":true}""";

    [Fact]
    public async Task Steam_Simulation_Is_Unhealthy_When_Not_Allowed()
    {
        Assert.False(await Client(new Handler(true, FakeHealth), allow: false)
            .IsHealthyAsync(PlatformComponents.Steam, CancellationToken.None));
    }

    [Fact]
    public async Task Steam_Simulation_Is_Healthy_When_Allowed()
    {
        Assert.True(await Client(new Handler(true, FakeHealth), allow: true)
            .IsHealthyAsync(PlatformComponents.Steam, CancellationToken.None));
    }

    [Fact]
    public async Task Real_Steam_Service_Is_Healthy_Either_Way()
    {
        const string real = """{"status":"healthy"}""";
        Assert.True(await Client(new Handler(false, real), allow: false)
            .IsHealthyAsync(PlatformComponents.Steam, CancellationToken.None));
        Assert.True(await Client(new Handler(false, real), allow: true)
            .IsHealthyAsync(PlatformComponents.Steam, CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Blockchain_Address_Answering_As_The_Simulation_Is_Unhealthy(bool allow)
    {
        Assert.False(await Client(new Handler(true, """{"status":"ok","network":"TRON"}"""), allow)
            .IsHealthyAsync(PlatformComponents.BlockchainTron, CancellationToken.None));
    }
}
