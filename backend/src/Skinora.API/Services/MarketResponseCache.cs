using System.Security.Cryptography;
using System.Text.Json;
using StackExchange.Redis;

namespace Skinora.API.Services;

/// <summary>
/// T189 — keeps the answers of MK1–MK4 for 15 seconds (05 §12.11). Only for
/// visitors who have not signed in: a signed-in answer has <c>isOwn</c> in it,
/// so it is neither stored here nor taken from here. The caller checks first
/// that the marketplace is open and the visitor's country is allowed; a stored
/// answer must not get past either.
/// </summary>
public interface IMarketResponseCache
{
    /// <param name="endpoint">Fixed name of the endpoint.</param>
    /// <param name="query">The checked request; equal requests share an answer.</param>
    /// <param name="create">Reads the answer from the database. Null (not found) is not stored.</param>
    Task<T?> GetOrCreateAsync<T>(string endpoint, object query, Func<Task<T?>> create) where T : class;
}

/// <inheritdoc cref="IMarketResponseCache"/>
/// <remarks>Never the reason a request fails: without Redis every answer comes from the database.</remarks>
public sealed class RedisMarketResponseCache : IMarketResponseCache
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(15);

    /// <summary>A slow Redis must not cost more than the query it saves.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Raise when a field of an MK1–MK4 answer is added, removed or changes its
    /// meaning: an answer stored by the previous build is then not looked at.
    /// </summary>
    private const int AnswerVersion = 1;

    /// <summary>A stored answer that lacks a field, or has null where none may be, is refused.</summary>
    private static readonly JsonSerializerOptions ReadOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<RedisMarketResponseCache> _logger;

    public RedisMarketResponseCache(IConnectionMultiplexer redis, ILogger<RedisMarketResponseCache> logger)
    {
        _redis = redis;
        _logger = logger;
    }

    public async Task<T?> GetOrCreateAsync<T>(string endpoint, object query, Func<Task<T?>> create) where T : class
    {
        // Without this check a command waits in the client's queue until it times out.
        if (!_redis.IsConnected)
            return await create();

        var key = Key(endpoint, query);
        if (await ReadAsync<T>(key) is { } stored)
            return stored;

        var answer = await create();
        if (answer is not null)
            Write(key, answer);
        return answer;
    }

    /// <summary>A hash: the search text goes into no key, and no key can be made to look like another.</summary>
    private static string Key(string endpoint, object query) =>
        $"skinora:market:v{AnswerVersion}:{endpoint}:" +
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(query, query.GetType())));

    private void Write<T>(string key, T answer)
    {
        try
        {
            _redis.GetDatabase().StringSet(
                key, JsonSerializer.SerializeToUtf8Bytes(answer, JsonSerializerOptions.Web), Lifetime,
                flags: CommandFlags.FireAndForget);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            // The connection was lost while the answer was being read.
            _logger.LogDebug(ex, "Market response cache unavailable; the answer was not stored.");
        }
    }

    private async Task<T?> ReadAsync<T>(string key) where T : class
    {
        try
        {
            var value = await _redis.GetDatabase().StringGetAsync(key).WaitAsync(Patience);
            return value.IsNullOrEmpty ? null : JsonSerializer.Deserialize<T>((byte[])value!, ReadOptions);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or JsonException)
        {
            _logger.LogDebug(ex, "Market response cache unavailable; reading from the database.");
            return null;
        }
    }
}
