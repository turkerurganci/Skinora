namespace Skinora.Shared.SteamMarket;

/// <summary>
/// T188 (08 §11.9) — the marketplace's way into the shared Steam Market limit
/// (20 a minute): it takes only what P2P leaves. P2P itself keeps waiting in
/// <see cref="ISteamMarketRateLimiter.AcquireAsync"/>.
/// </summary>
public interface ISteamMarketSpareCapacity
{
    /// <summary>
    /// Takes one request out of the shared window without waiting. False while the
    /// window is full, the limiter is paused, or a P2P request is waiting.
    /// </summary>
    bool TryAcquireSpare();
}
