using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Orders;
using StackExchange.Redis;

namespace Skinora.Marketplace.Infrastructure.Orders;

/// <inheritdoc cref="IBuyMemory"/>
public sealed class RedisBuyMemory : IBuyMemory
{
    /// <summary>02 §24.6: the hour the attempts are counted in, and the hour of waiting.</summary>
    public static readonly TimeSpan AttemptWindow = TimeSpan.FromHours(1);

    /// <summary>
    /// So that a mark that was not taken off does not stay (05 §12.9). Longer than a request
    /// usually lives; one that waits for Steam and for locks can outlive it. Its copy is then
    /// let in, and the database keeps the two to one order.
    /// </summary>
    public static readonly TimeSpan RequestLifetime = TimeSpan.FromSeconds(60);

    // KEYS[1] attempts by time. ARGV: type, now, window, limit.
    // Counting stops when the limit is reached, so the newest attempt is the one
    // that reached it. Returns the milliseconds until the hour after it is over.
    private const string BlockedScript = PatientRedis.DropOtherTypes + @"
        if redis.call('ZCARD', KEYS[1]) < tonumber(ARGV[4]) then return 0 end
        local newest = redis.call('ZRANGE', KEYS[1], -1, -1, 'WITHSCORES')
        return math.max(0, tonumber(newest[2]) + tonumber(ARGV[3]) - tonumber(ARGV[2]))
    ";

    // KEYS[1] attempts by time. ARGV: type, now, window, limit, unique name.
    // An attempt running beside the one that reached the limit: the hour gets no longer.
    private const string RecordScript = PatientRedis.DropOtherTypes + @"
        local now, window = tonumber(ARGV[2]), tonumber(ARGV[3])
        local newest = redis.call('ZRANGE', KEYS[1], -1, -1, 'WITHSCORES')
        if newest[2] and redis.call('ZCARD', KEYS[1]) >= tonumber(ARGV[4])
            and tonumber(newest[2]) + window > now then return 0 end
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', now - window)
        redis.call('ZADD', KEYS[1], now, ARGV[5])
        redis.call('PEXPIRE', KEYS[1], window)
        return 1
    ";

    // KEYS[1] the mark. ARGV: the mark of the request that ends.
    private const string FinishScript = @"
        if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end
        return 0
    ";

    /// <summary>A slow Redis must not hold up a purchase. Changed only by tests.</summary>
    public TimeSpan Patience { get; init; } = PatientRedis.DefaultPatience;

    private readonly IConnectionMultiplexer _connection;
    private readonly ILogger<RedisBuyMemory> _logger;
    private readonly TimeProvider _clock;

    public RedisBuyMemory(IConnectionMultiplexer redis, TimeProvider clock, ILogger<RedisBuyMemory> logger)
    {
        _connection = redis;
        _clock = clock;
        _logger = logger;
    }

    private PatientRedis Redis => new(_connection, Patience, _logger);

    public async Task<int> BlockedForSecondsAsync(Guid buyerId, int limit)
    {
        var left = await Redis.RunAsync(BlockedScript, [AttemptsKey(buyerId)], ["zset", Now, Window, limit]);
        return left is null ? 0 : (int)Math.Ceiling((long)left / 1000d);
    }

    public Task RecordFailedAttemptAsync(Guid buyerId, int limit) => Redis.RunAsync(
        RecordScript, [AttemptsKey(buyerId)], ["zset", Now, Window, limit, Guid.NewGuid().ToString("N")]);

    public async Task<bool> TryStartAsync(RunningRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Null = not known. A boolean would read as "still running" while Redis is off.
        var started = await Redis.TryAsync<bool?>(async db => await db.StringSetAsync(
            RequestKey(request), request.Mark.ToString("N"), RequestLifetime, When.NotExists));
        return started ?? true;
    }

    public Task FinishAsync(RunningRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Redis.RunAsync(FinishScript, [RequestKey(request)], [request.Mark.ToString("N")]);
    }

    private static RedisKey AttemptsKey(Guid buyerId) => $"skinora:market:failed-buy:{buyerId}";

    private static RedisKey RequestKey(RunningRequest request) =>
        $"skinora:market:order-request:{request.BuyerId}:{request.ClientRequestId}";

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    private static long Window => (long)AttemptWindow.TotalMilliseconds;
}
