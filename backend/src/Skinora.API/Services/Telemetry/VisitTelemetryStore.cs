using System.Globalization;
using System.Security.Cryptography;
using StackExchange.Redis;

namespace Skinora.API.Services.Telemetry;

/// <summary>
/// The short-lived state the visit log keeps outside the database (T172s,
/// 06 §8.11): the day's random salt and the day's event counter. Throws when
/// the store is unreachable — the recorder then writes nothing.
/// </summary>
public interface IVisitTelemetryStore
{
    /// <summary>The salt of a UTC day, created on first use. Never logged, never persisted elsewhere.</summary>
    Task<string> GetOrCreateDailySaltAsync(DateOnly day);

    /// <summary>
    /// Adds to the day's event counter and returns the new total. With a
    /// <paramref name="source"/> (a salted hash, never an address) the counter is that source's own.
    /// </summary>
    Task<long> AddDailyEventsAsync(DateOnly day, int count, string? source = null);
}

/// <inheritdoc cref="IVisitTelemetryStore"/>
public sealed class RedisVisitTelemetryStore : IVisitTelemetryStore
{
    private static readonly TimeSpan KeyLifetime = TimeSpan.FromHours(48);
    private const string Prefix = "skinora:visits";

    // Resolved per call: connecting happens on first resolution and fails while
    // Redis is down, which must not break building the telemetry endpoint.
    private readonly IServiceProvider _services;

    public RedisVisitTelemetryStore(IServiceProvider services)
    {
        _services = services;
    }

    public async Task<string> GetOrCreateDailySaltAsync(DateOnly day)
    {
        var db = Database();
        var key = $"{Prefix}:salt:{Stamp(day)}";

        var existing = await db.StringGetAsync(key);
        if (existing.HasValue) return existing.ToString();

        // SET NX: of two first visitors only one creates the salt; both then
        // read the same value back.
        var candidate = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await db.StringSetAsync(key, candidate, KeyLifetime, When.NotExists);
        var stored = await db.StringGetAsync(key);
        return stored.HasValue
            ? stored.ToString()
            : throw new InvalidOperationException("The daily visitor salt could not be stored.");
    }

    public async Task<long> AddDailyEventsAsync(DateOnly day, int count, string? source = null)
    {
        var db = Database();
        var key = $"{Prefix}:events:{Stamp(day)}{(source is null ? "" : ":" + source)}";
        var total = await db.StringIncrementAsync(key, count);
        if (total == count) await db.KeyExpireAsync(key, KeyLifetime);
        return total;
    }

    private IDatabase Database() => _services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();

    private static string Stamp(DateOnly day) => day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
}
