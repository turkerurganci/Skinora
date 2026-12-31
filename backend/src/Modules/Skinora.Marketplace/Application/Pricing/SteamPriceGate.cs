using Skinora.Shared.SteamMarket;

namespace Skinora.Marketplace.Application.Pricing;

/// <summary>
/// T188 (08 §11.9) — decides whether a marketplace price request may leave now: not
/// while Steam blocks us, and only in the room P2P leaves in the shared limit. The
/// marketplace's own rate is counted in the database (<see cref="MarketplacePriceCheckJob"/>).
/// It also keeps the job's short memory of failures.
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

    /// <summary>
    /// After this many failures in a row, across runs, only viewed products are asked
    /// for until <see cref="Rest"/> is over: while Steam is down every request sends
    /// one more product to the back of the queue.
    /// </summary>
    public const int FailuresUntilRest = 3;
    public static readonly TimeSpan Rest = TimeSpan.FromMinutes(1);

    /// <summary>After this many blocks one request ignores the classes of the queue: <see cref="LongestUntriedFirst"/>.</summary>
    public const int BlocksUntilLongestUntried = 2;

    private readonly ISteamMarketSpareCapacity _shared;
    private readonly TimeProvider _clock;
    private readonly object _lock = new();

    private TimeSpan _nextBlock = FirstBlock;
    private DateTimeOffset _blockedUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _restsUntil = DateTimeOffset.MinValue;
    private int _failures;
    private int _blocks;
    private readonly HashSet<Guid> _turnGivenBack = [];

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

    /// <summary>Steam answered for this product: the next block starts from the shortest again.</summary>
    public void Answered(Guid productId)
    {
        lock (_lock)
        {
            _nextBlock = FirstBlock;
            _turnGivenBack.Remove(productId);
            _failures = 0;
        }
    }

    public DateTimeOffset BlockedUntil
    {
        get { lock (_lock) return _blockedUntil; }
    }

    /// <summary>
    /// A 429 came at this product. True = it gets its turn back; false at its second
    /// 429 without an answer of its own in between. Answers for other products do not
    /// count: a seller who browses would make every refusal the first one.
    /// </summary>
    public bool GivesTurnBack(Guid productId)
    {
        lock (_lock)
        {
            if (_turnGivenBack.Remove(productId)) return false;
            _turnGivenBack.Add(productId);
            return true;
        }
    }

    /// <summary>Products that met a 429, got their turn back and had no answer since.</summary>
    public List<Guid> TurnGivenBack
    {
        get { lock (_lock) return [.. _turnGivenBack]; }
    }

    /// <summary>
    /// True after every second block until <see cref="LongestUntriedAsked"/>: the next
    /// request goes to the product tried longest ago, whatever its class. However many
    /// names Steam refuses, and however often a seller looks at them, the others move on.
    /// </summary>
    public bool LongestUntriedFirst
    {
        get { lock (_lock) return _blocks >= BlocksUntilLongestUntried; }
    }

    /// <summary>That request was sent and did not meet a 429.</summary>
    public void LongestUntriedAsked()
    {
        lock (_lock) _blocks = 0;
    }

    /// <summary>Steam gave no usable answer.</summary>
    public void Failed()
    {
        lock (_lock)
        {
            if (++_failures < FailuresUntilRest) return;
            _failures = 0;
            _restsUntil = _clock.GetUtcNow() + Rest;
        }
    }

    public bool IsResting
    {
        get { lock (_lock) return _clock.GetUtcNow() < _restsUntil; }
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
            _blocks++;
        }
    }
}
