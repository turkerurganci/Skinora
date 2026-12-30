using System.Text.Json;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.SteamReads;
using StackExchange.Redis;

namespace Skinora.Marketplace.Infrastructure.SteamReads;

/// <inheritdoc cref="IMarketplaceReadMemory"/>
/// <remarks>
/// Keys carry the user's id, never the SteamID. Counting and adding run as one
/// script each, so requests at the same moment cannot pass a limit together or
/// lose each other's samples. A key that holds something else is dropped.
/// </remarks>
public sealed class RedisMarketplaceReadMemory : IMarketplaceReadMemory
{
    /// <summary>07 §13.1: per person, in <see cref="LimitWindow"/>; <see cref="SellingLimit"/> is a part of it.</summary>
    public const int ReadLimit = 6;
    public const int SellingLimit = 3;
    public static readonly TimeSpan LimitWindow = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan SampleLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan RestrictedLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ClearLifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan InventoryLifetime = TimeSpan.FromMinutes(5);

    /// <summary>A slow Redis must not cost more than the read it saves. Changed only by tests.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Raise when <see cref="StoredInventory"/> or an item in it changes.</summary>
    private const int InventoryVersion = 1;

    private const string Restricted = "RESTRICTED";
    private const string Clear = "CLEAR";

    private const string DropOtherTypes = @"
        for i, key in ipairs(KEYS) do
            local kind = redis.call('TYPE', key).ok
            if kind ~= 'none' and kind ~= ARGV[i] then redis.call('DEL', key) end
        end
    ";

    // KEYS[1] entries by start time. ARGV: type, now, window, count, limit,
    // selling limit, 's' or 'b' (selling or not), unique part of the names.
    // Counts as many as there is room for. Returns that number and, when it is
    // less than asked, the milliseconds until there is room for one more.
    private const string StartReadsScript = DropOtherTypes + @"
        local now, window, count = tonumber(ARGV[2]), tonumber(ARGV[3]), tonumber(ARGV[4])
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', now - window)
        local entries = redis.call('ZRANGE', KEYS[1], 0, -1, 'WITHSCORES')
        local all, selling = {}, {}
        for i = 1, #entries, 2 do
            local at = tonumber(entries[i + 1])
            all[#all + 1] = at
            if string.sub(entries[i], 1, 1) == 's' then selling[#selling + 1] = at end
        end
        local limits = { { all, tonumber(ARGV[5]) } }
        if ARGV[7] == 's' then limits[2] = { selling, tonumber(ARGV[6]) } end
        local room, wait = count, 0
        for _, l in ipairs(limits) do room = math.max(0, math.min(room, l[2] - #l[1])) end
        if room < count then
            for _, l in ipairs(limits) do
                local over = #l[1] + room + 1 - l[2]
                if over > 0 then wait = math.max(wait, (l[1][over] or now) + window - now) end
            end
        end
        for i = 1, room do
            redis.call('ZADD', KEYS[1], now, ARGV[7] .. ':' .. ARGV[8] .. ':' .. i)
        end
        if room > 0 then redis.call('PEXPIRE', KEYS[1], window) end
        return { room, math.ceil(wait) }
    ";

    // KEYS[1] samples by time, KEYS[2] result. ARGV: types, now, lifetime.
    private const string ReadTradeScript = DropOtherTypes + @"
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', tonumber(ARGV[3]) - tonumber(ARGV[4]))
        return { redis.call('GET', KEYS[2]) or '', redis.call('ZCARD', KEYS[1]) }
    ";

    // KEYS[1] samples by time. ARGV: type, now, lifetime, count, unique part of the names.
    private const string AddSamplesScript = DropOtherTypes + @"
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', tonumber(ARGV[2]) - tonumber(ARGV[3]))
        for i = 1, tonumber(ARGV[4]) do
            redis.call('ZADD', KEYS[1], ARGV[2], ARGV[5] .. ':' .. i)
        end
        redis.call('PEXPIRE', KEYS[1], ARGV[3])
        return redis.call('ZCARD', KEYS[1])
    ";

    // KEYS[1] samples, KEYS[2] result. ARGV: types, the result, its lifetime.
    // A restriction found meanwhile is newer than the samples behind "clear".
    private const string RememberResultScript = DropOtherTypes + @"
        redis.call('DEL', KEYS[1])
        if ARGV[3] == '" + Clear + @"' and redis.call('GET', KEYS[2]) == '" + Restricted + @"' then return 0 end
        redis.call('SET', KEYS[2], ARGV[3], 'PX', ARGV[4])
        return 1
    ";

    // KEYS[1] the last read and when it was made. ARGV: type, that time, its
    // lifetime, the read ('' when there was no list to keep).
    // Reads are applied to the listings in order but stored after that, so an
    // older one may come here last.
    private const string StoreInventoryScript = DropOtherTypes + @"
        local stored = tonumber(redis.call('HGET', KEYS[1], 'at') or '') or 0
        if stored > tonumber(ARGV[2]) then return 0 end
        redis.call('HSET', KEYS[1], 'at', ARGV[2], 'read', ARGV[4])
        redis.call('PEXPIRE', KEYS[1], ARGV[3])
        return 1
    ";

    /// <summary>A stored read that lacks a field, or has null where none may be, is refused.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly IConnectionMultiplexer _redis;
    private readonly TimeProvider _clock;
    private readonly ILogger<RedisMarketplaceReadMemory> _logger;

    public RedisMarketplaceReadMemory(
        IConnectionMultiplexer redis, TimeProvider clock, ILogger<RedisMarketplaceReadMemory> logger)
    {
        _redis = redis;
        _clock = clock;
        _logger = logger;
    }

    public async Task<ReadAllowance> TryStartReadsAsync(Guid userId, int reads, bool selling)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(reads, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(reads, selling ? SellingLimit : ReadLimit);

        var kind = selling ? "s" : "b";
        var name = Guid.NewGuid().ToString("N");
        var answer = await RunAsync(StartReadsScript, [ReadsKey(userId)],
            ["zset", Now, Milliseconds(LimitWindow), reads, ReadLimit, SellingLimit, kind, name]);
        if (answer is null) return ReadAllowance.Uncounted;

        var counted = (int)answer[0];
        return new ReadAllowance(
            counted > 0, (int)Math.Ceiling((long)answer[1] / 1000d), userId,
            [.. Enumerable.Range(1, counted).Select(i => $"{kind}:{name}:{i}")]);
    }

    public async Task ReturnReadsAsync(ReadAllowance allowance, Range entries)
    {
        ArgumentNullException.ThrowIfNull(allowance);
        var names = allowance.Entries.Take(entries).Select(e => (RedisValue)e).ToArray();
        if (names.Length == 0) return;
        await TryAsync(db => db.SortedSetRemoveAsync(ReadsKey(allowance.UserId), names));
    }

    public async Task<BuyerTradeMemory> GetBuyerTradeAsync(Guid buyerId)
    {
        var answer = await RunAsync(ReadTradeScript, [SamplesKey(buyerId), ResultKey(buyerId)],
            ["zset", "string", Now, Milliseconds(SampleLifetime)]);
        if (answer is null) return BuyerTradeMemory.Nothing;

        var result = (string?)answer[0];
        // An unknown word is no result; the next check writes over it.
        return new BuyerTradeMemory(result == Restricted, result == Clear, (int)answer[1]);
    }

    public async Task<int?> AddCleanSamplesAsync(Guid buyerId, int samples)
    {
        var total = await RunAsync(AddSamplesScript, [SamplesKey(buyerId)],
            ["zset", Now, Milliseconds(SampleLifetime), samples, Guid.NewGuid().ToString("N")]);
        return total is null ? null : (int)total;
    }

    public Task RememberClearAsync(Guid buyerId) => RememberAsync(buyerId, Clear, ClearLifetime);

    public Task RememberRestrictedAsync(Guid buyerId) => RememberAsync(buyerId, Restricted, RestrictedLifetime);

    public async Task<StoredInventory?> GetInventoryAsync(Guid sellerId)
    {
        var value = await TryAsync(db => db.HashGetAsync(InventoryKey(sellerId), "read"));
        if (value.IsNullOrEmpty) return null;
        try
        {
            var stored = JsonSerializer.Deserialize<StoredInventory>((byte[])value!, Json);
            var now = _clock.GetUtcNow().UtcDateTime;
            // The age is checked here too: the key may have been written without its lifetime.
            return stored is not null && stored.ReadAt <= now && now - stored.ReadAt <= InventoryLifetime
                && stored.Items.All(i => !string.IsNullOrEmpty(i?.AssetId))
                    ? stored
                    : null;
        }
        catch (JsonException)
        {
            // Without the exception: its text may quote the value.
            _logger.LogDebug("The stored marketplace inventory could not be read; Steam is asked.");
            return null;
        }
    }

    public Task StoreInventoryAsync(Guid sellerId, StoredInventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        return KeepInventoryAsync(
            sellerId, inventory.ReadAt, JsonSerializer.SerializeToUtf8Bytes(inventory, Json));
    }

    public Task ForgetInventoryAsync(Guid sellerId, DateTime readAt) =>
        KeepInventoryAsync(sellerId, readAt, RedisValue.EmptyString);

    private Task KeepInventoryAsync(Guid sellerId, DateTime readAt, RedisValue read)
    {
        var left = InventoryLifetime - (_clock.GetUtcNow().UtcDateTime - readAt);
        // Microseconds: the scripts' numbers hold no finer time exactly.
        var at = (readAt - DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerMicrosecond;
        return left <= TimeSpan.Zero
            ? Task.CompletedTask
            : RunAsync(StoreInventoryScript, [InventoryKey(sellerId)], ["hash", at, Milliseconds(left), read]);
    }

    private static RedisKey ReadsKey(Guid userId) => $"skinora:market:steam-reads:{userId}";
    private static RedisKey SamplesKey(Guid userId) => $"skinora:market:trade-samples:{userId}";
    private static RedisKey ResultKey(Guid userId) => $"skinora:market:trade-result:{userId}";
    private static RedisKey InventoryKey(Guid userId) => $"skinora:market:seller-inventory:v{InventoryVersion}:{userId}";

    private long Now => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    private static long Milliseconds(TimeSpan time) => (long)time.TotalMilliseconds;

    private Task RememberAsync(Guid buyerId, string result, TimeSpan lifetime) =>
        RunAsync(RememberResultScript, [SamplesKey(buyerId), ResultKey(buyerId)],
            ["zset", "string", result, Milliseconds(lifetime)]);

    private Task<RedisResult?> RunAsync(string script, RedisKey[] keys, RedisValue[] values) =>
        TryAsync<RedisResult?>(async db => await db.ScriptEvaluateAsync(script, keys, values));

    /// <summary>Runs a command; the default value when Redis is off, slow or refuses.</summary>
    private async Task<T?> TryAsync<T>(Func<IDatabase, Task<T>> command)
    {
        // Without this check a command waits in the client's queue until it times out.
        if (!_redis.IsConnected) return default;
        try
        {
            return await command(_redis.GetDatabase()).WaitAsync(Patience);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger.LogDebug("The marketplace's read memory did not answer ({Error}).", ex.GetType().Name);
            return default;
        }
    }
}
