using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Skinora.API.Configuration;
using Skinora.Transactions.Application.Webhooks;

namespace Skinora.API.Tests.Unit.Configuration;

/// <summary>
/// T172d T14 — <c>SteamSidecar:AllowSimulated</c> cannot start a backend whose
/// token contracts are the mainnet ones (<c>STEAM_SIMULATION_ON_MAINNET</c>);
/// on test-network contracts it starts, logs <c>STEAM_SIMULATION_ACTIVE</c>
/// and sets <c>skinora_backend_steam_simulated</c> to 1. Off (the default) it
/// changes nothing (T15).
/// </summary>
/// <remarks>⚠ PARA — the one start-time answer to "is this money real".</remarks>
[Trait("Category", "Unit")]
public sealed class SteamSimulationGuardTests
{
    private const string NileUsdt = "TXYZopYRdj2D9XRtbG411XZZ3kM5VkAeBf";
    private const string SepoliaUsdt = "0x7169d38820dfd117c3fa1f22a697dba58d90ba06";

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static Dictionary<string, string?> Trial(params (string Key, string? Value)[] over)
    {
        var values = new Dictionary<string, string?>
        {
            ["SteamSidecar:AllowSimulated"] = "true",
            ["StablecoinContracts:Usdt"] = NileUsdt,
            ["StablecoinContracts:Usdc"] = "",
            ["EthereumSidecar:BaseUrl"] = "",
        };
        foreach (var (key, value) in over) values[key] = value;
        return values;
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("false")]
    [InlineData("False")]
    public void Off_Starts_Whatever_The_Contracts(string? value)
    {
        // Mainnet defaults (empty contracts) — the production shape — start with the setting off.
        var report = SteamSimulationGuard.Evaluate(Config(new()
        {
            ["SteamSidecar:AllowSimulated"] = value,
            ["StablecoinContracts:Usdt"] = "",
        }));

        Assert.False(report.Enabled);
    }

    [Fact]
    public void On_With_Test_Network_Contracts_Starts()
    {
        Assert.True(SteamSimulationGuard.Evaluate(Config(Trial())).Enabled);

        var withEthereum = SteamSimulationGuard.Evaluate(Config(Trial(
            ("EthereumSidecar:BaseUrl", "http://skinora-ethereum-sidecar:5300"),
            ("EthereumStablecoinContracts:Usdt", SepoliaUsdt))));
        Assert.True(withEthereum.Enabled);
        Assert.True(withEthereum.EthereumOpen);
    }

    public static TheoryData<string, string?> MainnetShapes => new()
    {
        { "StablecoinContracts:Usdt", "" },
        { "StablecoinContracts:Usdt", null },
        { "StablecoinContracts:Usdt", KnownStablecoinContracts.Usdt },
        { "StablecoinContracts:Usdt", KnownStablecoinContracts.Usdc },
        { "StablecoinContracts:Usdc", KnownStablecoinContracts.Usdc },
    };

    [Theory]
    [MemberData(nameof(MainnetShapes))]
    public void On_With_A_Tron_Mainnet_Contract_Refuses_To_Start(string key, string? value)
    {
        var ex = Assert.Throws<SteamSimulationConfigurationException>(
            () => SteamSimulationGuard.Evaluate(Config(Trial((key, value)))));

        Assert.Equal(SteamSimulationGuard.OnMainnet, ex.Code);
        Assert.Contains(SteamSimulationGuard.OnMainnet, ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(KnownStablecoinContracts.EthereumUsdt)]
    [InlineData("0xdAC17F958D2ee523a2206206994597C13D831ec7")] // EIP-55 case of mainnet USDT
    public void On_With_Ethereum_Open_On_A_Mainnet_Contract_Refuses_To_Start(string usdt)
    {
        var ex = Assert.Throws<SteamSimulationConfigurationException>(
            () => SteamSimulationGuard.Evaluate(Config(Trial(
                ("EthereumSidecar:BaseUrl", "http://skinora-ethereum-sidecar:5300"),
                ("EthereumStablecoinContracts:Usdt", usdt)))));

        Assert.Equal(SteamSimulationGuard.OnMainnet, ex.Code);
    }

    [Fact]
    public void On_With_Ethereum_Closed_Ignores_The_Ethereum_Contracts()
    {
        // Ethereum closed (no BaseUrl): its empty = mainnet contracts carry no money.
        Assert.True(SteamSimulationGuard.Evaluate(Config(Trial(
            ("EthereumStablecoinContracts:Usdt", "")))).Enabled);
    }

    [Theory]
    [InlineData("tru")]
    [InlineData("1")]
    [InlineData("yes")]
    public void A_Non_Boolean_Setting_Refuses_To_Start(string value)
    {
        var ex = Assert.Throws<SteamSimulationConfigurationException>(
            () => SteamSimulationGuard.Evaluate(Config(Trial(("SteamSidecar:AllowSimulated", value)))));

        Assert.Equal(SteamSimulationGuard.InvalidSetting, ex.Code);
    }

    [Fact]
    public void Startup_Report_Sets_The_Gauge_And_Logs_Active_Only_While_On()
    {
        var on = new RecordingLogger();
        SteamSimulationGuard.ReportStartup(new SteamSimulationReport(true, false), on);
        Assert.Equal(1, SteamSimulationGuard.SimulatedGauge.Value);
        Assert.Contains(on.Entries, e =>
            e.Level == LogLevel.Warning && e.Message.Contains(SteamSimulationGuard.ActiveEvent));

        var off = new RecordingLogger();
        SteamSimulationGuard.ReportStartup(new SteamSimulationReport(false, false), off);
        Assert.Equal(0, SteamSimulationGuard.SimulatedGauge.Value);
        Assert.Empty(off.Entries);
    }
}
