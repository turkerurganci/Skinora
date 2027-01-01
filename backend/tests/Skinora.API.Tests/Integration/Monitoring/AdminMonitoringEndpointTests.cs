using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Medallion.Threading;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Skinora.API.BackgroundJobs;
using Skinora.API.Outbox;
using Skinora.API.RateLimiting;
using Skinora.API.Services.Telemetry;
using Skinora.API.Startup;
using Skinora.API.Tests.Common;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Configuration;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Monitoring;

/// <summary>
/// T172s — the HTTP side of AD43–AD51 (07 §9.36) and P4 (07 §10.4): who may
/// call, which query values are refused, and what the answers look like.
/// </summary>
[Trait("Category", "Integration")]
public class AdminMonitoringEndpointTests : MonitoringTestBase
{
    private const string TestSecret = "admin-monitoring-test-secret-key-minimum-32-chars!!";
    private const string Base = "/api/v1/admin/monitoring";
    private const string TelemetryRoute = "/api/v1/telemetry/events";

    public static readonly string[] Routes =
    [
        "/overview", "/activity", "/logins", "/visits", "/visits/sessions",
        "/visits/sessions/11111111-1111-1111-1111-111111111111", "/attention", "/system", "/export?dataset=LOGINS",
    ];

    // ---------- who may call ----------

    [Fact]
    public async Task EveryScreen_NeedsItsPermission()
    {
        await using var factory = new Factory(ConnectionString);
        using var client = factory.CreateClient();
        var user = await UserAsync("User");
        var supporter = await AdminAsync("Supporter", "VIEW_USERS");
        var watcher = await AdminAsync("Watcher", "VIEW_MONITORING");

        foreach (var route in Routes)
        {
            using var anonymous = await client.GetAsync(Base + route);
            Assert.True(anonymous.StatusCode == HttpStatusCode.Unauthorized, $"{route}: {anonymous.StatusCode}");

            using var plain = await GetAsync(client, route, Token(user, AuthRoles.User));
            Assert.True(plain.StatusCode == HttpStatusCode.Forbidden, $"{route}: {plain.StatusCode}");

            using var other = await GetAsync(client, route, Token(supporter, AuthRoles.Admin, "VIEW_USERS"));
            Assert.True(other.StatusCode == HttpStatusCode.Forbidden, $"{route}: {other.StatusCode}");

            // Empty database: every list answers, only the single visit is not there.
            using var allowed = await GetAsync(client, route, Token(watcher, AuthRoles.Admin, "VIEW_MONITORING"));
            var expected = route.Contains("1111") ? HttpStatusCode.NotFound : HttpStatusCode.OK;
            Assert.True(allowed.StatusCode == expected, $"{route}: {allowed.StatusCode}");
        }
    }

    // ---------- query values ----------

    [Fact]
    public async Task BadQueryValues_AreRefused_WithOneErrorCode()
    {
        await using var factory = new Factory(ConnectionString);
        using var client = factory.CreateClient();
        var token = Token(await AdminAsync("Admin", "VIEW_MONITORING"), AuthRoles.Admin, "VIEW_MONITORING");

        string[] refused =
        [
            "/overview?from=yesterday", "/overview?from=2026-12-02T00:00:00Z&to=2026-12-02T00:00:00Z",
            "/overview?from=2025-01-01T00:00:00Z&to=2026-01-02T00:00:01Z",
            "/overview?tzOffset=841", "/overview?tzOffset=-841", "/overview?tzOffset=1.5",
            "/activity?types=LOGIN,NOPE", "/activity?types=1", "/activity?transactionId=12", "/activity?cursor=abc",
            "/activity?pageSize=0", "/activity?pageSize=-5",
            "/logins?outcome=success", "/logins?reason=9", "/logins?countryCode=TUR", "/logins?page=0",
            "/logins?page=1000001", "/logins?search=" + new string('a', 101),
            "/visits?tzOffset=x", "/visits/sessions?identity=GUEST", "/visits/sessions?hasErrors=1",
            "/visits/sessions?transactionId=x", "/visits/sessions?pageSize=ten",
            "/export", "/export?dataset=USERS", "/export?dataset=LOGINS&to=never",
        ];
        foreach (var route in refused)
        {
            using var response = await GetAsync(client, route, token);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{route}: {response.StatusCode}");
            var body = await JsonAsync(response);
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Equal("VALIDATION_ERROR", body.GetProperty("error").GetProperty("code").GetString());
        }

        string[] accepted =
        [
            "/overview?from=2025-01-01T00:00:00Z&to=2026-01-02T00:00:00Z", // exactly 366 days
            "/overview?tzOffset=840", "/overview?tzOffset=-840", "/activity?types=LOGIN,%20VISIT_STARTED",
            "/logins?countryCode=tr&page=1000000", "/logins?search=" + new string('a', 100),
            "/visits/sessions?hasErrors=true&identity=ANONYMOUS",
        ];
        foreach (var route in accepted)
        {
            using var response = await GetAsync(client, route, token);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{route}: {response.StatusCode}");
        }

        using var lowered = await GetAsync(client, "/logins?pageSize=5000", token);
        Assert.Equal(100, (await JsonAsync(lowered)).GetProperty("data").GetProperty("pageSize").GetInt32());
    }

    // ---------- answers ----------

    [Fact]
    public async Task Answers_AreEnveloped_CamelCase_WithEnumNames()
    {
        await using var factory = new Factory(ConnectionString);
        using var client = factory.CreateClient();
        var user = await AdminAsync("Admin", "VIEW_MONITORING");
        var token = Token(user, AuthRoles.Admin, "VIEW_MONITORING");
        await AddAsync(new LoginRejection
        {
            Reason = LoginRejectionReason.GEO_BLOCKED,
            SteamId = user.SteamId,
            UserId = user.Id,
            Detail = "IR",
            IpAddress = "203.0.113.1",
            CountryCode = "IR",
            CreatedAt = DateTime.UtcNow.AddMinutes(-1),
        });

        using var logins = await GetAsync(client, "/logins", token);
        var data = (await JsonAsync(logins)).GetProperty("data");
        var row = data.GetProperty("items")[0];
        Assert.Equal("REJECTED", row.GetProperty("outcome").GetString());
        Assert.Equal("GEO_BLOCKED", row.GetProperty("reason").GetString());
        Assert.Equal("IR", row.GetProperty("countryCode").GetString());
        Assert.EndsWith("Z", row.GetProperty("occurredAt").GetString());

        using var overview = await GetAsync(client, "/overview", token);
        var kpis = (await JsonAsync(overview)).GetProperty("data").GetProperty("kpis");
        Assert.Contains(kpis.EnumerateArray(), k => k.GetProperty("key").GetString() == "COMPLETED_VOLUME");

        using var missing = await GetAsync(client, "/visits/sessions/" + Guid.NewGuid(), token);
        Assert.Equal("NOT_FOUND",
            (await JsonAsync(missing)).GetProperty("error").GetProperty("code").GetString());

        using var export = await GetAsync(
            client, "/export?dataset=LOGINS&from=2026-01-01T00:00:00Z&to=2026-12-31T00:00:00Z", token);
        Assert.Equal("text/csv", export.Content.Headers.ContentType!.MediaType);
        Assert.Equal("skinora-logins-20260101-20261231.csv", export.Content.Headers.ContentDisposition!.FileName);
        Assert.False(export.Headers.Contains("X-Export-Truncated"));
        Assert.Equal([0xEF, 0xBB, 0xBF], (await export.Content.ReadAsByteArrayAsync())[..3]);
    }

    // ---------- telemetry ----------

    [Fact]
    public async Task Telemetry_StoresTheVisit_OfWhoeverTheTokenProves()
    {
        await using var factory = new Factory(ConnectionString);
        using var client = factory.CreateClient();
        var user = await UserAsync("Ali");

        await ExpectSilentAsync(client, Batch(Guid.NewGuid()));
        Assert.Null(Assert.Single(await VisitsAsync()).UserId);

        // An expired token is an anonymous visitor, not a 401.
        await ExpectSilentAsync(client, Batch(Guid.NewGuid()), Token(user, AuthRoles.User, expired: true));
        Assert.Equal(2, (await VisitsAsync()).Count);
        Assert.All(await VisitsAsync(), v => Assert.Null(v.UserId));

        await ExpectSilentAsync(client, Batch(Guid.NewGuid()), "not-a-token");
        Assert.Equal(3, (await VisitsAsync()).Count);

        await ExpectSilentAsync(client, Batch(Guid.NewGuid()), Token(user, AuthRoles.User));
        Assert.Equal(user.Id, Assert.Single(await VisitsAsync(), v => v.UserId is not null).UserId);
    }

    [Fact]
    public async Task Telemetry_AnswersTheSame_WhenItKeepsNothing()
    {
        await using var factory = new Factory(ConnectionString);
        using var client = factory.CreateClient();

        await ExpectSilentAsync(client, "");
        await ExpectSilentAsync(client, "{not json");
        await ExpectSilentAsync(client, "[]");
        await ExpectSilentAsync(client, Batch(Guid.NewGuid(), padding: 40_000));
        Assert.Empty(await VisitsAsync());

        // sendBeacon posts text/plain; the content type decides nothing.
        await ExpectSilentAsync(client, Batch(Guid.NewGuid()), contentType: "text/plain");
        Assert.Single(await VisitsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Telemetry_WithRedisDown_AnswersTheSame_AndKeepsNothing(bool limiterDown)
    {
        await using var factory = new Factory(ConnectionString)
        {
            LimiterDown = limiterDown,
            VisitStoreDown = !limiterDown,
        };
        using var client = factory.CreateClient();

        await ExpectSilentAsync(client, Batch(Guid.NewGuid()));

        Assert.Empty(await VisitsAsync());
    }

    [Fact]
    public async Task Telemetry_OverTheLimit_IsDroppedWithoutSayingSo()
    {
        await using var factory = new Factory(ConnectionString) { TelemetryLimit = 2 };
        using var client = factory.CreateClient();

        for (var i = 0; i < 5; i++) await ExpectSilentAsync(client, Batch(Guid.NewGuid()));

        Assert.Equal(2, (await VisitsAsync()).Count);
    }

    // ---------- login records ----------

    [Fact]
    public async Task RefusedLogin_IsStored_WithTheAccountItsSteamIdBelongsTo()
    {
        await using var factory = new Factory(ConnectionString);
        var user = await UserAsync("Ali");
        var country = new Mock<ILoginCountryLookup>();
        country.Setup(c => c.Resolve("203.0.113.9")).Returns("DE");
        var recorder = new LoginRejectionRecorder(
            factory.Services.GetRequiredService<IServiceScopeFactory>(), country.Object, Clock,
            NullLogger<LoginRejectionRecorder>.Instance);

        await recorder.RecordAsync(new(
            LoginRejectionReason.AGE_BLOCKED, user.SteamId, null, new string('d', 5000), "203.0.113.9",
            new string('u', 5000)));
        await recorder.RecordAsync(new(LoginRejectionReason.AUTH_FAILED, null, null, "INVALID", null, null));

        await using var db = CreateContext();
        var rows = await db.Set<LoginRejection>().AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(
            (LoginRejectionReason.AGE_BLOCKED, user.SteamId, (Guid?)user.Id, "DE", Now),
            (rows[0].Reason, rows[0].SteamId, rows[0].UserId, rows[0].CountryCode, rows[0].CreatedAt));
        Assert.True(rows[0].Detail!.Length < 5000 && rows[0].UserAgent!.Length < 5000);
        Assert.Equal((null, null, "unknown"), (rows[1].SteamId, rows[1].UserId, rows[1].IpAddress));
    }

    [Fact]
    public async Task RefusedLogin_ThatCannotBeStored_IsSwallowed()
    {
        var scopes = new Mock<IServiceScopeFactory>();
        scopes.Setup(s => s.CreateScope()).Throws(new InvalidOperationException("no database"));
        var recorder = new LoginRejectionRecorder(
            scopes.Object, Mock.Of<ILoginCountryLookup>(), Clock, NullLogger<LoginRejectionRecorder>.Instance);

        await recorder.RecordAsync(new(LoginRejectionReason.AUTH_FAILED, null, null, null, null, null));

        scopes.Verify(s => s.CreateScope(), Times.Once);
    }

    [Fact]
    public async Task SuccessfulLogin_CarriesTheCountry()
    {
        var user = await UserAsync("Ali");
        var country = new Mock<ILoginCountryLookup>();
        country.Setup(c => c.Resolve("203.0.113.9")).Returns("DE");

        await using (var db = CreateContext())
            await new LoginAuditService(db, country.Object).RecordLoginAsync(user.Id, "203.0.113.9", "ua", false, default);

        await using var check = CreateContext();
        Assert.Equal("DE", Assert.Single(await check.Set<UserLoginLog>().AsNoTracking().ToListAsync()).CountryCode);
    }

    // ---------- helpers ----------

    private async Task<User> AdminAsync(string name, string permission)
    {
        var admin = await UserAsync(name);
        await using var db = CreateContext();
        AdminRows.Grant(db, admin.Id, AuthRoles.Admin, [permission]);
        return admin;
    }

    private static string Batch(Guid visit, int padding = 0) => JsonSerializer.Serialize(new
    {
        visitId = visit,
        locale = "tr",
        padding = new string('x', padding),
        events = new[] { new { kind = "PAGE_VIEW", routeKey = "/", ageMs = 0 } },
    });

    private static async Task ExpectSilentAsync(
        HttpClient client, string body, string? token = null, string contentType = "application/json")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TelemetryRoute)
        {
            Content = new StringContent(body, Encoding.UTF8, contentType),
        };
        request.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.DoesNotContain(response.Headers, h => h.Key.Contains("RateLimit", StringComparison.OrdinalIgnoreCase)
            || h.Key.Equals("Retry-After", StringComparison.OrdinalIgnoreCase)
            || h.Key.Equals("WWW-Authenticate", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<List<Visit>> VisitsAsync()
    {
        await using var db = CreateContext();
        return await db.Set<Visit>().AsNoTracking().ToListAsync();
    }

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string route, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Base + route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static string Token(User user, string role, string? permission = null, bool expired = false)
    {
        var claims = new List<Claim>
        {
            new(AuthClaimTypes.UserId, user.Id.ToString()),
            new(AuthClaimTypes.SteamId, user.SteamId),
            new(AuthClaimTypes.Role, role),
        };
        if (permission is not null) claims.Add(new Claim(AuthClaimTypes.Permission, permission));

        var now = DateTime.UtcNow.AddHours(expired ? -2 : 0);
        var handler = new JwtSecurityTokenHandler();
        return handler.WriteToken(handler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            NotBefore = now.AddMinutes(-1),
            IssuedAt = now.AddMinutes(-1),
            Expires = now.AddMinutes(15),
            Issuer = "skinora",
            Audience = "skinora-client",
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSecret)), SecurityAlgorithms.HmacSha256),
        }));
    }

    private sealed class BrokenLimiter : IRateLimiterStore
    {
        public Task<RateLimitResult> CheckAndIncrementAsync(
            string policyName, RateLimitPolicy policy, string partitionKey, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("redis is down");
    }

    private sealed class MemoryVisitStore(bool down) : IVisitTelemetryStore
    {
        private long _events;

        public Task<string> GetOrCreateDailySaltAsync(DateOnly day) =>
            down ? throw new InvalidOperationException("redis is down") : Task.FromResult("salt" + day.DayNumber);

        public Task<long> AddDailyEventsAsync(DateOnly day, int count, string? source = null) =>
            down ? throw new InvalidOperationException("redis is down") : Task.FromResult(Interlocked.Add(ref _events, count));
    }

    /// <summary>The real host on this test's own SQL Server database, without Hangfire and Redis.</summary>
    private sealed class Factory(string connectionString) : WebApplicationFactory<Program>
    {
        public bool LimiterDown { get; init; }
        public bool VisitStoreDown { get; init; }
        public int? TelemetryLimit { get; init; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting(ConfigurationPath.Combine("ConnectionStrings", "DefaultConnection"), connectionString);
            builder.UseSetting("Hangfire:DashboardEnabled", "false");
            builder.UseSetting("Jwt:Secret", TestSecret);
            builder.UseSetting("Jwt:Issuer", "skinora");
            builder.UseSetting("Jwt:Audience", "skinora-client");
            builder.UseSetting("Jwt:AccessTokenExpiryMinutes", "15");
            builder.UseSetting("Jwt:RefreshTokenExpiryDays", "7");
            builder.UseSetting("Jwt:PreviousSecret", "");
            builder.UseSetting("SteamOpenId:Realm", "https://skinora.test");
            builder.UseSetting("SteamOpenId:ReturnToUrl", "https://skinora.test/api/v1/auth/steam/callback");
            builder.UseSetting("SteamOpenId:FrontendCallbackUrl", "https://localhost:3000/auth/callback");
            builder.UseSetting("SteamOpenId:DefaultReturnPath", "/dashboard");
            builder.UseSetting("SteamOpenId:WebApiKey", "");
            if (TelemetryLimit is { } limit)
                builder.UseSetting("RateLimit:Policies:telemetry:Limit", limit.ToString());

            builder.ConfigureServices(services =>
            {
                var unwanted = services
                    .Where(d =>
                        (d.ServiceType.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false) ||
                        (d.ImplementationType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false) ||
                        (d.ImplementationFactory?.Method.DeclaringType?.Assembly.GetName().Name?
                            .StartsWith("Hangfire", StringComparison.Ordinal) ?? false) ||
                        d.ImplementationType == typeof(OutboxStartupHook) ||
                        d.ImplementationType == typeof(SettingsBootstrapHook) ||
                        d.ServiceType.FullName?.Contains("HealthCheck", StringComparison.Ordinal) == true)
                    .ToList();
                foreach (var d in unwanted) services.Remove(d);
                services.AddHealthChecks();

                services.RemoveAll<IBackgroundJobScheduler>();
                services.AddSingleton(Mock.Of<IBackgroundJobScheduler>());
                services.RemoveAll<IDistributedLockProvider>();
                services.AddSingleton<IDistributedLockProvider, InMemoryDistributedLockProvider>();
                services.RemoveAll<StackExchange.Redis.IConnectionMultiplexer>();
                services.AddSingleton(Mock.Of<StackExchange.Redis.IConnectionMultiplexer>(m => m.IsConnected));

                services.RemoveAll<IRateLimiterStore>();
                if (LimiterDown) services.AddSingleton<IRateLimiterStore, BrokenLimiter>();
                else services.AddSingleton<IRateLimiterStore, InMemoryRateLimiterStore>();
                services.RemoveAll<IVisitTelemetryStore>();
                services.AddSingleton<IVisitTelemetryStore>(new MemoryVisitStore(VisitStoreDown));
            });
        }
    }
}
