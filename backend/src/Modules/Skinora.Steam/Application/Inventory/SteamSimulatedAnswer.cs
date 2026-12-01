using Microsoft.Extensions.Logging;

namespace Skinora.Steam.Application.Inventory;

/// <summary>
/// T172d — the backend half of the trial Steam simulation lock (lock 3 of 3).
/// The simulation (<c>sidecar-fake</c>, entry point <c>trialSteam</c>) marks
/// every answer with <see cref="HeaderName"/>. Every client that reads the Steam
/// service — inventory (+ cache drop), trade-hold, limited account and the
/// health probe — asks <see cref="MustRefuse"/> right after the response
/// arrives, BEFORE it interprets the status code or the body.
/// </summary>
/// <remarks>
/// <para>
/// With <see cref="SteamSidecarOptions.AllowSimulated"/> off (the default and
/// every deployment but the trial overlay) a marked answer is refused: the
/// caller returns Unavailable — the fail-closed answer every consumer already
/// handles (no delivery verdict, no settlement, Steam outage freeze) — and a
/// critical log line names the call. Presence of the header counts, whatever
/// its value: a value check would be one more way to read a simulated answer as
/// a real one.
/// </para>
/// <para>
/// The refusal is the safe direction: a real Steam service never sends the
/// header, so a refused simulated answer can only park money, never release it.
/// </para>
/// </remarks>
public static class SteamSimulatedAnswer
{
    /// <summary>The marker the simulation puts on every response.</summary>
    public const string HeaderName = "X-Skinora-Steam-Simulated";

    /// <summary>Event name of the critical log line written on a refusal.</summary>
    public const string RefusedEvent = "STEAM_SIMULATED_ANSWER_REFUSED";

    /// <summary>Whether the response carries the simulation marker (response or content headers).</summary>
    public static bool IsSimulated(HttpResponseMessage response) =>
        response.Headers.Contains(HeaderName)
        || (response.Content is not null && response.Content.Headers.Contains(HeaderName));

    /// <summary>
    /// <c>true</c> when the response is simulated and simulation is not allowed —
    /// the caller must then answer Unavailable. Logs the refusal critically.
    /// </summary>
    public static bool MustRefuse(
        HttpResponseMessage response,
        SteamSidecarOptions options,
        ILogger logger,
        string call,
        string? steamId)
    {
        if (!IsSimulated(response)) return false;
        if (options.AllowSimulated) return false;

        logger.LogCritical(
            "{Event}: the Steam service answered {Call} for {SteamId} with {Header} while "
            + "SteamSidecar:AllowSimulated is off — the answer is treated as Unavailable. "
            + "A Steam simulation is wired in outside the trial overlay (DEPLOY_RUNBOOK §K.9).",
            RefusedEvent, call, steamId ?? "-", HeaderName);
        return true;
    }
}
