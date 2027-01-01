namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 — since when it is not known whether Steam is there (05 §12.8). A clock that stood for
/// a maintenance waits for the answer: Steam may be in an outage that a backend which has just
/// started has not found yet. It does not wait for ever: nobody may be watching Steam at all.
/// </summary>
/// <remarks>One for the process, in memory, like the probe's own state.</remarks>
public sealed class SteamSight
{
    /// <summary>The probe looks every minute and calls the third failure an outage: an answer comes well before.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private DateTime? _unknownSince;

    /// <returns>True while the answer is still worth waiting for.</returns>
    public bool IsAwaited(PlatformStops stops, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(stops);
        lock (_lock)
        {
            if (stops.SteamOutage is not null)
            {
                _unknownSince = null;
                return false;
            }
            _unknownSince ??= nowUtc;
            return nowUtc < _unknownSince + LongestWait;
        }
    }
}
