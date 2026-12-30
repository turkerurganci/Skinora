using Skinora.Shared.SteamMarket;

namespace Skinora.Marketplace.Application.Pricing;

/// <summary>
/// T188 (08 §11.9) — decides whether a marketplace price request may leave now: not
/// while Steam blocks us, and only in the room P2P leaves in the shared limit. The
/// marketplace's own rate is counted in the database (<see cref="MarketplacePriceCheckJob"/>).
/// </summary>
/// <remarks>
/// It is also the limiter of the marketplace's client, which reports a 429 here
/// instead of to the shared limiter: a marketplace block never makes a P2P request
/// wait. The block lives in memory; after a restart one request finds it again.
/// </remarks>
public sealed class SteamPriceGate : ISteamMarketRateLimiter
{
    public static readonly TimeSpan FirstBlock = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan LongestBlock = TimeSpan.FromMinutes(60);

    private readonly ISteamMarketSpareCapacity _shared;
    private readonly TimeProvider _clock;
    private readonly object _lock = new();

    private TimeSpan _nextBlock = FirstBlock;
    private DateTimeOffset _blockedUntil = DateTimeOffset.MinValue;

    public SteamPriceGate(ISteamMarketSpareCapacity shared, TimeProvider clock)
    {
        _shared = shared;
        _clock = clock;
    }

    /// <summary>Takes the right to send one request; false = not now.</summary>
    public bool TryEnter()
    {
        lock (_lock)
        {
            if (_clock.GetUtcNow() < _blockedUntil) return false;
        }
        return _shared.TryAcquireSpare();
    }

    /// <summary>Steam answered: the next block starts from the shortest again.</summary>
    public void Answered()
    {
        lock (_lock) _nextBlock = FirstBlock;
    }

    /// <summary>The job entered through <see cref="TryEnter"/> before it called the client.</summary>
    Task ISteamMarketRateLimiter.AcquireAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>A 429. Steam's own wait counts when it is the longer one, up to the same ceiling.</summary>
    public void RegisterRetryAfter(TimeSpan retryAfter)
    {
        lock (_lock)
        {
            var block = retryAfter > _nextBlock ? retryAfter : _nextBlock;
            _blockedUntil = _clock.GetUtcNow() + (block < LongestBlock ? block : LongestBlock);
            var doubled = _nextBlock * 2;
            _nextBlock = doubled < LongestBlock ? doubled : LongestBlock;
        }
    }
}
