using Microsoft.Extensions.Configuration;
using Prometheus;
using Skinora.Transactions.Application.Webhooks;

namespace Skinora.API.Configuration;

/// <summary>
/// T172d — start-time half of the backend lock on the trial Steam simulation
/// (<c>SteamSidecar:AllowSimulated</c>; the per-answer half is
/// <see cref="Skinora.Steam.Application.Inventory.SteamSimulatedAnswer"/>).
/// </summary>
/// <remarks>
/// <para>
/// The backend cannot ask a chain which network it is on. The one honest
/// answer it has is the token contract it arms the payment monitor with: when
/// that is the mainnet contract, the money is real. So with the setting on,
/// the start is refused (<see cref="OnMainnet"/>) when
/// </para>
/// <list type="bullet">
///   <item>TRON USDT (<c>StablecoinContracts:Usdt</c>) is empty — which the
///     backend resolves to the mainnet contract — or a mainnet contract;</item>
///   <item>TRON USDC is set to a mainnet contract (empty is allowed: Nile
///     carries USDT only, DEPLOY_RUNBOOK §B — the strict reading of the plan
///     would refuse every trial start);</item>
///   <item>Ethereum is open (<c>EthereumSidecar:BaseUrl</c> set) and its USDT is
///     empty or a mainnet contract, or its USDC is a mainnet contract.</item>
/// </list>
/// <para>
/// A value that is not a boolean stops the start too
/// (<see cref="InvalidSetting"/>): "tru" must not silently mean off on the trial
/// or on in production. Same posture as <c>SharedSecretFiles</c> /
/// <c>CREDENTIAL_IN_ENV</c>: the problem list carries keys and reasons, never a
/// value.
/// </para>
/// </remarks>
public static class SteamSimulationGuard
{
    public const string SettingKey = "SteamSidecar:AllowSimulated";
    public const string OnMainnet = "STEAM_SIMULATION_ON_MAINNET";
    public const string InvalidSetting = "STEAM_SIMULATION_SETTING_INVALID";
    public const string ActiveEvent = "STEAM_SIMULATION_ACTIVE";

    private static readonly string[] TronMainnet =
        [KnownStablecoinContracts.Usdt, KnownStablecoinContracts.Usdc];

    private static readonly string[] EthereumMainnet =
        [KnownStablecoinContracts.EthereumUsdt, KnownStablecoinContracts.EthereumUsdc];

    /// <summary><c>skinora_backend_steam_simulated</c> — 1 while the setting is on (dashboard).</summary>
    public static readonly Gauge SimulatedGauge = Metrics.CreateGauge(
        "skinora_backend_steam_simulated",
        "1 while SteamSidecar:AllowSimulated is on — the backend reads the trial Steam simulation (T172d)");

    /// <summary>Reads and checks the setting; throws <see cref="SteamSimulationConfigurationException"/>.</summary>
    public static SteamSimulationReport Evaluate(IConfiguration configuration)
    {
        var raw = configuration[SettingKey];
        bool enabled;
        if (string.IsNullOrWhiteSpace(raw))
        {
            enabled = false;
        }
        else if (!bool.TryParse(raw.Trim(), out enabled))
        {
            throw new SteamSimulationConfigurationException(
                InvalidSetting,
                [$"{SettingKey} must be true or false"]);
        }

        var ethereumOpen = !string.IsNullOrWhiteSpace(configuration["EthereumSidecar:BaseUrl"]);
        if (!enabled) return new SteamSimulationReport(false, ethereumOpen);

        var problems = new List<string>();
        CheckNetwork(problems, "TRON", "StablecoinContracts",
            configuration["StablecoinContracts:Usdt"], configuration["StablecoinContracts:Usdc"],
            TronMainnet, StringComparison.Ordinal);
        if (ethereumOpen)
        {
            CheckNetwork(problems, "ETHEREUM", "EthereumStablecoinContracts",
                configuration["EthereumStablecoinContracts:Usdt"], configuration["EthereumStablecoinContracts:Usdc"],
                EthereumMainnet, StringComparison.OrdinalIgnoreCase);
        }

        if (problems.Count > 0) throw new SteamSimulationConfigurationException(OnMainnet, problems);
        return new SteamSimulationReport(true, ethereumOpen);
    }

    private static void CheckNetwork(
        List<string> problems,
        string network,
        string section,
        string? usdt,
        string? usdc,
        string[] mainnet,
        StringComparison comparison)
    {
        bool IsMainnet(string value) => mainnet.Any(m => string.Equals(m, value, comparison));

        var usdtValue = usdt?.Trim() ?? string.Empty;
        if (usdtValue.Length == 0)
            problems.Add($"{network}: {section}:Usdt is empty — the backend then uses the mainnet contract");
        else if (IsMainnet(usdtValue))
            problems.Add($"{network}: {section}:Usdt is a mainnet contract");

        var usdcValue = usdc?.Trim() ?? string.Empty;
        if (usdcValue.Length > 0 && IsMainnet(usdcValue))
            problems.Add($"{network}: {section}:Usdc is a mainnet contract");
    }

    /// <summary>
    /// After the host is built: the gauge (0 or 1) and, while the simulation is
    /// on, one warning on every start — the line the runbook's switch check greps.
    /// </summary>
    public static void ReportStartup(SteamSimulationReport report, Microsoft.Extensions.Logging.ILogger logger)
    {
        SimulatedGauge.Set(report.Enabled ? 1 : 0);
        if (!report.Enabled) return;
        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(
            logger,
            "{Event}: SteamSidecar:AllowSimulated is on — Steam reads come from the trial Steam simulation "
            + "(token contracts are not mainnet; Ethereum open: {EthereumOpen}). Never on mainnet (DEPLOY_RUNBOOK §K.9).",
            ActiveEvent, report.EthereumOpen);
    }
}

/// <summary>What the guard found; logged at startup.</summary>
public sealed record SteamSimulationReport(bool Enabled, bool EthereumOpen);

/// <summary>The start is refused; the message lists every problem (keys and reasons — no value).</summary>
public sealed class SteamSimulationConfigurationException : InvalidOperationException
{
    public SteamSimulationConfigurationException(string code, IReadOnlyList<string> problems)
        : base($"{code}: the backend refused to start — " + string.Join("; ", problems))
    {
        Code = code;
        Problems = problems;
    }

    public string Code { get; }

    public IReadOnlyList<string> Problems { get; }
}
