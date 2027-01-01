using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Skinora.Marketplace.Infrastructure;

/// <summary>
/// Redis as the marketplace uses it (06 §9.7): something it can do without. A command that
/// fails or takes too long gives the default value, and the caller goes on as if nothing
/// were known.
/// </summary>
internal sealed class PatientRedis(IConnectionMultiplexer redis, TimeSpan patience, ILogger logger)
{
    /// <summary>A slow Redis must not cost more than what it saves.</summary>
    public static readonly TimeSpan DefaultPatience = TimeSpan.FromMilliseconds(250);

    /// <summary>Start of a script: ARGV begins with the type of each key; a key that holds another one is dropped.</summary>
    public const string DropOtherTypes = @"
        for i, key in ipairs(KEYS) do
            local kind = redis.call('TYPE', key).ok
            if kind ~= 'none' and kind ~= ARGV[i] then redis.call('DEL', key) end
        end
    ";

    public Task<RedisResult?> RunAsync(string script, RedisKey[] keys, RedisValue[] values) =>
        TryAsync<RedisResult?>(async db => await db.ScriptEvaluateAsync(script, keys, values));

    public async Task<T?> TryAsync<T>(Func<IDatabase, Task<T>> command)
    {
        // Without this check a command waits in the client's queue until it times out.
        if (!redis.IsConnected) return default;
        try
        {
            return await command(redis.GetDatabase()).WaitAsync(patience);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogDebug("The marketplace's memory did not answer ({Error}).", ex.GetType().Name);
            return default;
        }
    }
}
