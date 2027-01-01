namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 — whether the clock of the waiting orders has to stand still now (02 §3.3). The
/// stops themselves come through <c>IWaitingOrderTimeouts</c>; this is what
/// <see cref="IOrderDeadlines"/> compares them with, because a stop can be missed: an order
/// placed during it, a restart in the middle of a Steam outage. The API host answers.
/// </summary>
public interface IPlatformStops
{
    Task<PlatformStops> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Null = not known; then nothing is stopped or started. For how long: <see cref="SteamSight"/>.</summary>
public sealed record PlatformStops(bool? Maintenance, bool? SteamOutage)
{
    public static readonly PlatformStops Unknown = new(null, null);
}

/// <summary>For hosts that watch nothing.</summary>
internal sealed class UnknownPlatformStops : IPlatformStops
{
    public Task<PlatformStops> ReadAsync(CancellationToken cancellationToken) =>
        Task.FromResult(PlatformStops.Unknown);
}
