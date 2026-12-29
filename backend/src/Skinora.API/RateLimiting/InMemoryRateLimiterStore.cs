using System.Collections.Concurrent;

namespace Skinora.API.RateLimiting;

/// <summary>
/// In-memory rate-limit store for tests and local development without Redis.
/// Implements the same fixed-window semantics as <see cref="RedisRateLimiterStore"/>:
/// the first request in a window seeds the expiry, subsequent requests within
/// the window share the original reset time.
///
/// Thread-safe via a per-key lock so concurrent requests cannot race past the
/// limit. Not suitable for multi-instance deployments — use the Redis store
/// in production.
/// </summary>
public sealed class InMemoryRateLimiterStore : IRateLimiterStore
{
    /// <summary>T189 — above this many keys the finished windows are dropped, at most once a second.</summary>
    public const int PruneAbove = 10_000;

    private readonly ConcurrentDictionary<string, Counter> _counters = new();
    private long _nextPruneTicks;
    private readonly Func<DateTimeOffset> _now;

    public InMemoryRateLimiterStore() : this(() => DateTimeOffset.UtcNow) { }

    /// <summary>Test seam: lets specs control the clock.</summary>
    public InMemoryRateLimiterStore(Func<DateTimeOffset> nowProvider)
    {
        _now = nowProvider;
    }

    public Task<RateLimitResult> CheckAndIncrementAsync(
        string policyName,
        RateLimitPolicy policy,
        string partitionKey,
        CancellationToken cancellationToken)
    {
        var key = $"{policyName}:{partitionKey}";
        var now = _now();

        Prune(now);
        var counter = _counters.GetOrAdd(key, _ => new Counter());

        long count;
        DateTimeOffset windowEnd;

        lock (counter)
        {
            // Window expired → start a new one
            if (counter.WindowEndUtc <= now)
            {
                counter.Count = 0;
                counter.WindowEndUtc = now.AddSeconds(policy.WindowSeconds);
            }

            counter.Count++;
            count = counter.Count;
            windowEnd = counter.WindowEndUtc;
        }

        var ttlSeconds = Math.Max(0, (int)Math.Ceiling((windowEnd - now).TotalSeconds));
        var allowed = count <= policy.Limit;
        var remaining = (int)Math.Max(0, policy.Limit - count);

        return Task.FromResult(new RateLimitResult(
            Allowed: allowed,
            Limit: policy.Limit,
            Remaining: remaining,
            ResetAtUnixSeconds: windowEnd.ToUnixTimeSeconds(),
            RetryAfterSeconds: allowed ? 0 : ttlSeconds));
    }

    /// <summary>
    /// Since T189 this store also stands in for an unreachable Redis; without this
    /// every address seen meanwhile would stay in memory. A counter dropped while
    /// another request starts its next window costs that request's count, no more.
    /// </summary>
    private void Prune(DateTimeOffset now)
    {
        var due = Interlocked.Read(ref _nextPruneTicks);
        if (now.UtcTicks < due || _counters.Count <= PruneAbove ||
            Interlocked.CompareExchange(ref _nextPruneTicks, now.AddSeconds(1).UtcTicks, due) != due)
            return;
        foreach (var (key, counter) in _counters)
        {
            if (counter.WindowEndUtc <= now)
                _counters.TryRemove(key, out _);
        }
    }

    /// <summary>Test helper: how many counters are held.</summary>
    public int KeyCount => _counters.Count;

    /// <summary>Test helper: clear all counters between specs.</summary>
    public void Reset() => _counters.Clear();

    private sealed class Counter
    {
        public long Count;
        public DateTimeOffset WindowEndUtc;
    }
}
