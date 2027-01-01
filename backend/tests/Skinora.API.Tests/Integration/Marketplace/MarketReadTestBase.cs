using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Skinora.API.RateLimiting;
using Skinora.API.Tests.Common;
using Skinora.Auth.Configuration;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using StackExchange.Redis;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>
/// T189 — MK1–MK4 through the whole host over a real SQL Server (the list sorts
/// by price, which SQLite cannot). The host stands behind a trusted proxy, as in
/// production: the visitor's address comes from <c>X-Forwarded-For</c> and the
/// country from <c>X-Country-Code</c>, both only from that proxy.
/// </summary>
public abstract class MarketReadTestBase : IntegrationTestBase, IDisposable
{
    protected const string Proxy = "10.9.0.1";
    protected const string Visitor = "203.0.113.5";
    protected const string Banned = "KP";
    private const string PeerHeader = "X-Test-Socket-Peer";
    private const string JwtSecret = "market-read-test-secret-minimum-32-characters!!";

    protected static readonly string[] Endpoints = ["status", "products", "products/{slug}", "sellers/{seller}"];

    private WebApplicationFactory<Program>? _host;

    protected FakeRedis Redis { get; } = new();

    /// <summary>Replaces the working in-memory limiter store when a test needs a broken one.</summary>
    protected IRateLimiterStore LimiterStore { get; set; } = new InMemoryRateLimiterStore();

    /// <summary>What this test's server, and no other one, has logged.</summary>
    protected HostLog HostLog { get; } = new();

    /// <summary>
    /// Counts like the working one, but its window never ends: a minute that runs out while a
    /// test uses up a limit would let the request through that has to be refused.
    /// </summary>
    protected static IRateLimiterStore LimiterWithoutEnd()
    {
        var start = DateTimeOffset.UtcNow;
        return new InMemoryRateLimiterStore(() => start);
    }

    /// <summary>Not empty: the next requests come from an admin whose role has these permissions (07 §9.11).</summary>
    protected string[] Permissions { get; set; } = [];

    protected IServiceProvider Services => (_host ??= CreateHost()).Services;

    public void Dispose() => _host?.Dispose();

    protected override async Task SeedAsync(AppDbContext context)
    {
        await MarketplaceSeed.OpenAsync(context);
        await MarketplaceSeed.SetAsync(context, "auth.banned_countries", Banned);
    }

    protected async Task ChangeAsync(Func<AppDbContext, Task> change)
    {
        await using var db = CreateContext();
        await change(db);
        await db.SaveChangesAsync();
    }

    /// <summary>One request, as the proxy passes it on.</summary>
    protected Task<Answer> GetAsync(
        string path, string address = Visitor, string? country = null, Guid? userId = null, string peer = Proxy) =>
        SendAsync(HttpMethod.Get, path, null, address, country, userId, peer);

    protected Task<Answer> PostAsync(string path, object body, Guid? userId) =>
        SendAsync(HttpMethod.Post, path, JsonContent.Create(body), Visitor, null, userId, Proxy);

    protected Task<Answer> SendAsync(
        HttpMethod method, string path, object? body, Guid? userId, string? reAuthToken = null) =>
        SendAsync(method, path, body is null ? null : JsonContent.Create(body), Visitor, null, userId, Proxy, reAuthToken);

    /// <summary>What this test puts in the place of the host's own services.</summary>
    protected virtual void Configure(IServiceCollection services)
    {
    }

    private async Task<Answer> SendAsync(
        HttpMethod method, string path, HttpContent? body, string address, string? country, Guid? userId, string peer,
        string? reAuthToken = null)
    {
        using var client = (_host ??= CreateHost()).CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var request = new HttpRequestMessage(method, "/api/v1/" + path) { Content = body };
        request.Headers.Add(PeerHeader, peer);
        request.Headers.Add("X-Forwarded-For", address);
        if (country is not null)
            request.Headers.Add("X-Country-Code", country);
        if (reAuthToken is not null)
            request.Headers.Add("X-ReAuth-Token", reAuthToken);
        if (userId is { } id)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(id));

        using var response = await client.SendAsync(request);
        return new Answer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(),
            response.Headers.Concat(response.Content.Headers).ToDictionary(
                h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase));
    }

    protected sealed record Answer(HttpStatusCode Status, string Body, IReadOnlyDictionary<string, string> Headers)
    {
        public JsonElement Data => JsonDocument.Parse(Body).RootElement.GetProperty("data");

        public string? ErrorCode => JsonDocument.Parse(Body).RootElement.GetProperty("error") is
        { ValueKind: JsonValueKind.Object } error
            ? error.GetProperty("code").GetString()
            : null;

        /// <summary>Everything a visitor can read, headers too.</summary>
        public string All => string.Join('\n', Headers.Select(h => $"{h.Key}: {h.Value}")) + "\n\n" + Body;
    }

    private WebApplicationFactory<Program> CreateHost() => new HangfireBypassFactory().WithWebHostBuilder(builder =>
    {
        builder.UseSetting(ConfigurationPath.Combine("ConnectionStrings", "DefaultConnection"), ConnectionString);
        builder.UseSetting("Redis:ConnectionString", "localhost:1,abortConnect=false");
        builder.UseSetting("ReverseProxy:KnownProxies:0", Proxy);
        builder.UseSetting("Jwt:Secret", JwtSecret);
        builder.UseSetting("Jwt:Issuer", "skinora");
        builder.UseSetting("Jwt:Audience", "skinora-client");

        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter, SocketPeerStartupFilter>();
            services.RemoveAll<IRateLimiterStore>();
            services.AddSingleton(LimiterStore);
            services.RemoveAll<IConnectionMultiplexer>();
            services.AddSingleton(Redis.Connection);
            HostLog.AttachTo(services);
            Configure(services);
        });
    });

    private string Token(Guid userId)
    {
        var handler = new JwtSecurityTokenHandler();
        return handler.WriteToken(handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "skinora",
            Audience = "skinora-client",
            Subject = new ClaimsIdentity(
            [
                new Claim(AuthClaimTypes.UserId, userId.ToString()),
                new Claim(AuthClaimTypes.SteamId, "76561198999999999"),
                new Claim(AuthClaimTypes.Role, Permissions.Length == 0 ? AuthRoles.User : AuthRoles.Admin),
                .. Permissions.Select(p => new Claim(AuthClaimTypes.Permission, p)),
            ]),
            Expires = DateTime.UtcNow.AddMinutes(15),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256),
        }));
    }

    /// <summary>The test server has no socket; this header says who is at the other end of it.</summary>
    private sealed class SocketPeerStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers[PeerHeader].ToString());
                context.Request.Headers.Remove(PeerHeader);
                return following();
            });
            next(app);
        };
    }

    /// <summary>The few Redis calls the answer cache makes, with what it stored and for how long.</summary>
    protected sealed class FakeRedis
    {
        private readonly ConcurrentDictionary<string, (byte[] Value, TimeSpan? Lifetime)> _stored = new();

        public FakeRedis()
        {
            var database = new Mock<IDatabase>();
            database
                .Setup(d => d.StringGetAsync(It.IsAny<RedisKey>(), It.IsAny<CommandFlags>()))
                .Returns((RedisKey key, CommandFlags _) =>
                {
                    Reads++;
                    if (Broken) throw new RedisConnectionException(ConnectionFailureType.SocketFailure, "gone");
                    if (Silent) return new TaskCompletionSource<RedisValue>().Task;
                    return Task.FromResult(
                        _stored.TryGetValue(key.ToString(), out var found) ? (RedisValue)found.Value : RedisValue.Null);
                });
            database
                .Setup(d => d.StringSet(
                    It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(), It.IsAny<bool>(),
                    It.IsAny<When>(), It.IsAny<CommandFlags>()))
                .Returns((RedisKey key, RedisValue value, TimeSpan? lifetime, bool _, When _, CommandFlags _) =>
                {
                    if (Broken) throw new RedisConnectionException(ConnectionFailureType.SocketFailure, "gone");
                    _stored[key.ToString()] = ((byte[])value!, lifetime);
                    return true;
                });
            var connection = new Mock<IConnectionMultiplexer>();
            connection.SetupGet(c => c.IsConnected).Returns(() => Connected);
            connection.Setup(c => c.GetDatabase(It.IsAny<int>(), It.IsAny<object?>())).Returns(database.Object);
            Connection = connection.Object;
        }

        public IConnectionMultiplexer Connection { get; }
        public bool Connected { get; set; } = true;

        /// <summary>Says it is connected, then fails.</summary>
        public bool Broken { get; set; }

        /// <summary>Says it is connected, then never answers a read.</summary>
        public bool Silent { get; set; }
        public int Reads { get; private set; }
        public IReadOnlyDictionary<string, (byte[] Value, TimeSpan? Lifetime)> Stored => _stored;

        public void Expire() => _stored.Clear();

        /// <summary>Puts something else in the place of every stored answer.</summary>
        public void Overwrite(Func<string, string> change)
        {
            foreach (var (key, (value, lifetime)) in _stored)
                _stored[key] = (Encoding.UTF8.GetBytes(change(Encoding.UTF8.GetString(value))), lifetime);
        }
    }
}
