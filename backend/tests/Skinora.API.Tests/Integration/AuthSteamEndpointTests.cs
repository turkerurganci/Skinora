using System.Net;
using System.Security.Cryptography;
using System.Text;
using Medallion.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using System.Linq.Expressions;
using Skinora.API.Outbox;
using Skinora.API.RateLimiting;
using Skinora.API.Startup;
using Skinora.API.Tests.Common;
using Skinora.Auth.Application.Session;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration;

public class AuthSteamEndpointTests : IClassFixture<AuthSteamEndpointTests.Factory>
{
    private const string SteamId = "76561198999999001";
    private const string ClaimedId = "https://steamcommunity.com/openid/id/" + SteamId;

    private readonly Factory _factory;

    public AuthSteamEndpointTests(Factory factory)
    {
        _factory = factory;
        _factory.ResetFakes();
    }

    [Fact]
    public async Task GetSteam_RedirectsToSteamOpenIdLogin()
    {
        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });

        var response = await client.GetAsync("/api/v1/auth/steam?returnUrl=/transactions/abc");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("https://steamcommunity.com/openid/login?",
            response.Headers.Location?.ToString());
        Assert.Contains("openid.mode=checkid_setup", response.Headers.Location!.Query);
        _ = body;
    }

    [Fact]
    public async Task GetSteam_InvalidReturnUrl_IsNotReflectedInRedirect()
    {
        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });

        var response = await client.GetAsync("/api/v1/auth/steam?returnUrl=https://evil.com/attack");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("https://steamcommunity.com/openid/login?",
            response.Headers.Location?.ToString());
        // The state cookie should carry the sanitized default, not the attacker URL.
        var cookie = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(v => v.StartsWith("skinora_oid_rt="))
            : null;
        Assert.NotNull(cookie);
        Assert.Contains("skinora_oid_rt=%2Fdashboard", cookie);
        Assert.DoesNotContain("evil.com", cookie);
    }

    [Fact]
    public async Task Callback_ValidAssertion_NewUser_CreatesUserAndSetsRefreshCookie()
    {
        _factory.ValidatorFake.SteamIdToReturn = SteamId;
        _factory.ValidatorFake.IsValid = true;

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var response = await SendCallbackAsync(client);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.ToString();
        Assert.StartsWith("https://localhost:3000/auth/callback", location);
        Assert.Contains("status=new_user", location);

        var refreshCookie = response.Headers.GetValues("Set-Cookie")
            .FirstOrDefault(v => v.StartsWith("refreshToken="));
        Assert.NotNull(refreshCookie);
        Assert.Contains("httponly", refreshCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/v1/auth", refreshCookie, StringComparison.OrdinalIgnoreCase);

        var cookieValue = refreshCookie!
            .Split(';')[0]
            .Substring("refreshToken=".Length);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Set<User>().FirstOrDefaultAsync(u => u.SteamId == SteamId);
        Assert.NotNull(user);
        var storedToken = await db.Set<RefreshToken>()
            .Where(t => t.UserId == user!.Id)
            .Select(t => t.Token)
            .SingleAsync();
        Assert.NotEqual(cookieValue, storedToken);
        var expectedHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(cookieValue)));
        Assert.Equal(expectedHash, storedToken);
        Assert.Single(db.Set<UserLoginLog>().Where(l => l.UserId == user!.Id));
    }

    [Fact]
    public async Task Callback_ValidAssertion_ExistingUser_UpdatesDisplayNameAndReturnsSuccess()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Set<User>().Add(new User
            {
                Id = Guid.NewGuid(),
                SteamId = SteamId,
                SteamDisplayName = "OldName",
            });
            await db.SaveChangesAsync();
        }

        _factory.ValidatorFake.SteamIdToReturn = SteamId;
        _factory.ValidatorFake.IsValid = true;
        _factory.ProfileFake.SummaryToReturn =
            new SteamPlayerSummary(SteamId, "NewName", "https://cdn.steam/avatar.jpg", null);

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var response = await SendCallbackAsync(client);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("status=success", response.Headers.Location!.ToString());

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await verifyDb.Set<User>().SingleAsync(u => u.SteamId == SteamId);
        Assert.Equal("NewName", user.SteamDisplayName);
        Assert.Equal("https://cdn.steam/avatar.jpg", user.SteamAvatarUrl);
    }

    [Fact]
    public async Task Callback_InvalidAssertion_RedirectsWithAuthFailedAndDoesNotPersistUser()
    {
        _factory.ValidatorFake.IsValid = false;

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var response = await SendCallbackAsync(client);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("error=auth_failed", response.Headers.Location!.ToString());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Set<User>().AnyAsync());
        Assert.False(await db.Set<RefreshToken>().AnyAsync());
    }

    [Fact]
    public async Task Callback_GeoBlockedCountry_RedirectsWithGeoBlocked()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Set<Skinora.Platform.Domain.Entities.SystemSetting>().Add(
                new Skinora.Platform.Domain.Entities.SystemSetting
                {
                    Id = Guid.NewGuid(),
                    Key = "auth.banned_countries",
                    Value = "IR",
                    IsConfigured = true,
                    DataType = "string",
                    Category = "AccessControl",
                    Description = "test",
                });
            await db.SaveChangesAsync();
        }

        _factory.ValidatorFake.SteamIdToReturn = SteamId;
        _factory.ValidatorFake.IsValid = true;

        // T166 — the country header counts only when the request arrives from
        // our reverse proxy (socket peer inside ReverseProxy:KnownNetworks,
        // 10.0.0.0/8 in this factory).
        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var request = new HttpRequestMessage(HttpMethod.Get, BuildCallbackUrl());
        request.Headers.Add(Factory.TestSocketPeerHeader, TrustedProxyPeer);
        request.Headers.Add("X-Country-Code", "IR");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("error=geo_blocked", response.Headers.Location!.ToString());

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await verifyDb.Set<User>().AnyAsync(u => u.SteamId == SteamId));
    }

    [Theory]
    [InlineData("203.0.113.7")] // a client reaching the backend directly
    [InlineData(null)]          // no socket peer at all
    public async Task Callback_CountryHeaderFromUntrustedPeer_IsIgnored(string? peer)
    {
        // T166 — the bypass this closes: before the trust check a client in a
        // banned country could not be told apart from one claiming to be in
        // it. Here the banned list contains the header's OWN value, so the
        // only way the login is NOT geo-blocked is that the header was
        // ignored — the strongest form of the assertion (a forged allowed
        // country would pass either way).
        await SeedBannedCountriesAsync("IR");

        _factory.ValidatorFake.SteamIdToReturn = SteamId;
        _factory.ValidatorFake.IsValid = true;

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var request = new HttpRequestMessage(HttpMethod.Get, BuildCallbackUrl());
        if (peer is not null) request.Headers.Add(Factory.TestSocketPeerHeader, peer);
        request.Headers.Add("X-Country-Code", "IR");
        // Forging the forwarding chain does not help either: trust is decided
        // by the socket peer, never by these headers.
        request.Headers.Add("X-Forwarded-For", TrustedProxyPeer);
        request.Headers.Add("CF-IPCountry", "IR");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.DoesNotContain("error=geo_blocked", response.Headers.Location!.ToString());
    }

    // T162 — behind the Cloudflare tunnel TLS ends at Cloudflare and nginx
    // forwards X-Forwarded-Proto: https (taken from the connector only). The
    // backend must see the request as https from our proxy and ONLY from it.
    // The scheme is made observable through UseHttpsRedirection: with an
    // https port configured, a request the backend sees as http is answered
    // 307 → https, one it sees as https reaches the controller (302 → Steam).
    [Theory]
    [InlineData(TrustedProxyPeer, "https", HttpStatusCode.Redirect)]             // tunnel → nginx → backend
    [InlineData(TrustedProxyPeer, null, HttpStatusCode.TemporaryRedirect)]       // proxy without the header: http
    [InlineData("203.0.113.7", "https", HttpStatusCode.TemporaryRedirect)]       // a forged header from outside
    public async Task ForwardedProto_IsBelievedOnlyFromTheTrustedProxy(
        string peer, string? forwardedProto, HttpStatusCode expected)
    {
        using var httpsFactory = _factory.WithWebHostBuilder(b => b.UseSetting("https_port", "443"));
        var client = httpsFactory.CreateClient(new() { AllowAutoRedirect = false });
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/steam?returnUrl=/dashboard");
        request.Headers.Add(Factory.TestSocketPeerHeader, peer);
        request.Headers.Add("X-Forwarded-For", "198.51.100.23");
        if (forwardedProto is not null) request.Headers.Add("X-Forwarded-Proto", forwardedProto);

        var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        var location = response.Headers.Location!.ToString();
        if (expected == HttpStatusCode.Redirect)
        {
            Assert.StartsWith("https://steamcommunity.com/openid/login?", location);
            var cookie = response.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith("skinora_oid_rt="));
            Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.StartsWith("https://", location);
            Assert.DoesNotContain("steamcommunity.com", location);
        }
    }

    private const string TrustedProxyPeer = "10.0.0.5";

    private async Task SeedBannedCountriesAsync(string value)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Set<Skinora.Platform.Domain.Entities.SystemSetting>().Add(
            new Skinora.Platform.Domain.Entities.SystemSetting
            {
                Id = Guid.NewGuid(),
                Key = "auth.banned_countries",
                Value = value,
                IsConfigured = true,
                DataType = "string",
                Category = "AccessControl",
                Description = "test",
            });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Callback_FreshSteamAccount_AgeBlocked_RedirectsWithAgeBlocked()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Set<Skinora.Platform.Domain.Entities.SystemSetting>().Add(
                new Skinora.Platform.Domain.Entities.SystemSetting
                {
                    Id = Guid.NewGuid(),
                    Key = "auth.min_steam_account_age_days",
                    Value = "30",
                    IsConfigured = true,
                    DataType = "int",
                    Category = "AccessControl",
                    Description = "test",
                });
            await db.SaveChangesAsync();
        }

        _factory.ValidatorFake.SteamIdToReturn = SteamId;
        _factory.ValidatorFake.IsValid = true;
        _factory.ProfileFake.SummaryToReturn = new SteamPlayerSummary(
            SteamId, "FreshUser", null, DateTime.UtcNow.AddDays(-5));

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var response = await SendCallbackAsync(client);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("error=age_blocked", response.Headers.Location!.ToString());

        // The two numbers are the point of this redirect, not decoration:
        // /auth/age-gate is ALSO where a user lands after declining the 18+
        // checkbox, so without them the page cannot tell the callers apart and
        // showed "you must be 18" to an adult whose Steam account was merely
        // new (backlog AgeGateMessageDescribesWrongRule). Account is 5 days old,
        // threshold seeded above is 30.
        Assert.Contains("accountAgeDays=5", response.Headers.Location!.ToString());
        Assert.Contains("requiredDays=30", response.Headers.Location!.ToString());

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await verifyDb.Set<User>().AnyAsync(u => u.SteamId == SteamId));
    }

    [Fact]
    public async Task Callback_DeactivatedUser_RedirectsWithAccountBannedAndDoesNotIssueCookie()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Set<User>().Add(new User
            {
                Id = Guid.NewGuid(),
                SteamId = SteamId,
                SteamDisplayName = "Banned",
                IsDeactivated = true,
                DeactivatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        _factory.ValidatorFake.SteamIdToReturn = SteamId;
        _factory.ValidatorFake.IsValid = true;

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var response = await SendCallbackAsync(client);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("error=account_banned", response.Headers.Location!.ToString());

        var hasRefreshCookie = response.Headers.TryGetValues("Set-Cookie", out var cookies)
            && cookies.Any(c => c.StartsWith("refreshToken="));
        Assert.False(hasRefreshCookie);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await verifyDb.Set<RefreshToken>().AnyAsync());
    }

    [Fact]
    public async Task Callback_VpnSignalDetected_StillSucceedsAndPersistsFlag()
    {
        // T83 — supportive signal only, never blocks the login. The flag
        // lands on UserLoginLog.HasVpnSignal for future fraud rules.
        _factory.VpnDetectorFake.NextResult = true;
        _factory.ValidatorFake.SteamIdToReturn = SteamId;
        _factory.ValidatorFake.IsValid = true;

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var response = await SendCallbackAsync(client);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("status=new_user", response.Headers.Location!.ToString());

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await verifyDb.Set<User>().SingleAsync(u => u.SteamId == SteamId);
        var loginLog = await verifyDb.Set<UserLoginLog>().SingleAsync(l => l.UserId == user.Id);
        Assert.True(loginLog.HasVpnSignal);
    }

    [Fact]
    public async Task Callback_NoVpnSignal_RecordsHasVpnSignalFalse()
    {
        _factory.VpnDetectorFake.NextResult = false;
        _factory.ValidatorFake.SteamIdToReturn = SteamId;
        _factory.ValidatorFake.IsValid = true;

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var response = await SendCallbackAsync(client);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("status=new_user", response.Headers.Location!.ToString());

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await verifyDb.Set<User>().SingleAsync(u => u.SteamId == SteamId);
        var loginLog = await verifyDb.Set<UserLoginLog>().SingleAsync(l => l.UserId == user.Id);
        Assert.False(loginLog.HasVpnSignal);
    }

    private static Task<HttpResponseMessage> SendCallbackAsync(HttpClient client)
    {
        return client.GetAsync(BuildCallbackUrl());
    }

    /// <summary>
    /// F4 — A1'de bırakılan return-URL cookie'siyle callback çağırır. Kayıt
    /// anındaki arayüz dili bu yoldan türetiliyor ("/tr/dashboard" → "tr").
    /// </summary>
    private static Task<HttpResponseMessage> SendCallbackWithReturnUrlAsync(
        HttpClient client, string returnUrl)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, BuildCallbackUrl());
        request.Headers.Add("Cookie", $"skinora_oid_rt={Uri.EscapeDataString(returnUrl)}");
        return client.SendAsync(request);
    }

    private static string BuildCallbackUrl()
    {
        var qs = "openid.mode=id_res" +
                 $"&openid.claimed_id={Uri.EscapeDataString(ClaimedId)}" +
                 $"&openid.identity={Uri.EscapeDataString(ClaimedId)}" +
                 "&openid.assoc_handle=1234567890" +
                 "&openid.sig=abcdef";
        return $"/api/v1/auth/steam/callback?{qs}";
    }

    public sealed class FakeSteamOpenIdValidator : ISteamOpenIdValidator
    {
        public bool IsValid { get; set; } = true;
        public string SteamIdToReturn { get; set; } = "76561198000000000";

        public Task<SteamOpenIdValidationResult> ValidateAsync(
            IReadOnlyDictionary<string, string> callbackParameters,
            CancellationToken cancellationToken)
            => Task.FromResult(IsValid
                ? SteamOpenIdValidationResult.Success(SteamIdToReturn)
                : SteamOpenIdValidationResult.Failure("fake-failure"));

        public Task<SteamOpenIdValidationResult> ValidateAsync(
            IReadOnlyDictionary<string, string> callbackParameters,
            string expectedReturnTo,
            CancellationToken cancellationToken)
            => ValidateAsync(callbackParameters, cancellationToken);
    }

    public sealed class FakeSteamProfileClient : ISteamProfileClient
    {
        public SteamPlayerSummary? SummaryToReturn { get; set; }

        public Task<SteamPlayerSummary?> GetPlayerSummaryAsync(
            string steamId64, CancellationToken cancellationToken)
            => Task.FromResult(SummaryToReturn);
    }

    public sealed class FakeVpnProxyDetector : IVpnProxyDetector
    {
        public bool NextResult { get; set; }

        public Task<bool> IsVpnOrProxyAsync(string? ipAddress, CancellationToken cancellationToken)
            => Task.FromResult(NextResult);
    }

    private sealed class SocketPeerFromHeaderStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(Factory.TestSocketPeerHeader, out var peer)
                    && System.Net.IPAddress.TryParse(peer.ToString(), out var ip))
                {
                    context.Connection.RemoteIpAddress = ip;
                }
                return nextMiddleware();
            });
            next(app);
        };
    }

    private sealed class NoopBackgroundJobScheduler : IBackgroundJobScheduler
    {
        public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay)
            => Guid.NewGuid().ToString("N");
        public string Enqueue<T>(Expression<Action<T>> methodCall)
            => Guid.NewGuid().ToString("N");
        public bool Delete(string jobId) => true;
        public void AddOrUpdateRecurring<T>(
            string jobId, Expression<Action<T>> methodCall, string cronExpression)
        { }
    }

    public sealed class Factory : WebApplicationFactory<Program>
    {
        /// <summary>
        /// T166 test seam: TestServer has no socket, so a startup filter sets
        /// <c>Connection.RemoteIpAddress</c> from this header BEFORE the app
        /// pipeline runs — i.e. it plays the role of the TCP peer.
        /// </summary>
        public const string TestSocketPeerHeader = "X-Test-Socket-Peer";

        private readonly SqliteConnection _connection;

        public FakeSteamOpenIdValidator ValidatorFake { get; } = new();
        public FakeSteamProfileClient ProfileFake { get; } = new();
        public FakeVpnProxyDetector VpnDetectorFake { get; } = new();

        public Factory()
        {
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
        }

        public void ResetFakes()
        {
            ValidatorFake.IsValid = true;
            ValidatorFake.SteamIdToReturn = "76561198000000000";
            ProfileFake.SummaryToReturn = null;
            VpnDetectorFake.NextResult = false;

            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Set<RefreshToken>().RemoveRange(db.Set<RefreshToken>());
            db.Set<UserLoginLog>().RemoveRange(db.Set<UserLoginLog>());
            AdminRows.Clear(db);
            db.Set<AuditLog>().ExecuteDelete();
            db.Set<User>().RemoveRange(db.Set<User>().IgnoreQueryFilters());
            db.Set<Skinora.Platform.Domain.Entities.SystemSetting>().RemoveRange(
                db.Set<Skinora.Platform.Domain.Entities.SystemSetting>());
            db.SaveChanges();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Give HangfireModule a well-formed but never contacted connection
            // string so host build does not try to open the real SQL Server.
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Server=(local);Database=SkinoraTest;Integrated Security=true;TrustServerCertificate=true");

            // Disable the Hangfire dashboard middleware — without any
            // Hangfire services registered (see scrub below), the mount
            // would otherwise throw at UseHangfireModule().
            builder.UseSetting("Hangfire:DashboardEnabled", "false");

            // Bu sınıf Steam OpenID akışını test ediyor, rate limit'i değil —
            // limitler RateLimitTests'te kendi başına kapsanıyor. Kapatılmasının
            // sebebi keyfi değil, ÖLÇÜLDÜ: /auth/steam/callback sınıf düzeyinde
            // "auth" kovasında (10/60sn, IP bazlı) ve testler tek bir istemci
            // IP'si paylaşıyor. Sınıf on isteğin dibindeydi; F4 üç test ekleyince
            // sonraki testler 429 aldı ve "Expected: Found, Actual: TooManyRequests"
            // diye kırıldı. Yani sınıf, yeni test eklenemez hâldeydi ve bu gizli
            // bir tuzaktı — kapatmak semptomu değil tuzağı kaldırıyor.
            builder.UseSetting("RateLimit:Enabled", "false");

            // T166 — the reverse proxy lives in 10.0.0.0/8 for this host; the
            // country header is believed only from a socket peer in it.
            builder.UseSetting("ReverseProxy:KnownNetworks:0", "10.0.0.0/8");

            builder.UseSetting("Jwt:Secret", "integration-jwt-secret-key-minimum-32-characters!!");
            builder.UseSetting("Jwt:Issuer", "skinora");
            builder.UseSetting("Jwt:Audience", "skinora-client");
            builder.UseSetting("Jwt:AccessTokenExpiryMinutes", "15");
            builder.UseSetting("Jwt:RefreshTokenExpiryDays", "7");
            builder.UseSetting("Jwt:PreviousSecret", "");

            builder.UseSetting("SteamOpenId:Realm", "https://skinora.test");
            builder.UseSetting("SteamOpenId:ReturnToUrl",
                "https://skinora.test/api/v1/auth/steam/callback");
            builder.UseSetting("SteamOpenId:FrontendCallbackUrl",
                "https://localhost:3000/auth/callback");
            builder.UseSetting("SteamOpenId:DefaultReturnPath", "/dashboard");
            builder.UseSetting("SteamOpenId:WebApiKey", "");

            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter, SocketPeerFromHeaderStartupFilter>();

                // --- EF Core — strip SqlServer stack and re-add SQLite ---
                var efDescriptors = services
                    .Where(d =>
                        d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                        d.ServiceType == typeof(DbContextOptions) ||
                        d.ServiceType == typeof(AppDbContext) ||
                        (d.ServiceType.IsGenericType &&
                         d.ServiceType.Name.StartsWith("IDbContextOptionsConfiguration")) ||
                        (d.ServiceType.Namespace?.StartsWith("Microsoft.EntityFrameworkCore",
                            StringComparison.Ordinal) ?? false))
                    .ToList();
                foreach (var d in efDescriptors) services.Remove(d);

                services.AddDbContext<AppDbContext>(options =>
                    options.UseSqlite(_connection));

                // --- Hangfire scrub (keeps JobStorage.Current intact for
                // sibling test classes that DO need Hangfire — we skip the
                // InMemory re-registration HangfireBypassFactory performs
                // precisely to avoid the ObjectDisposedException that
                // otherwise spreads to HangfireTests when this factory is
                // torn down before theirs is built) ---
                var hangfireDescriptors = services
                    .Where(d =>
                        (d.ServiceType.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false) ||
                        (d.ImplementationType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false) ||
                        (d.ImplementationFactory?.Method.DeclaringType?.Assembly.GetName().Name?
                            .StartsWith("Hangfire", StringComparison.Ordinal) ?? false))
                    .ToList();
                foreach (var d in hangfireDescriptors) services.Remove(d);

                // --- Startup hooks that reach for real infra ---
                var startupHookDescriptors = services
                    .Where(d =>
                        d.ImplementationType == typeof(OutboxStartupHook) ||
                        d.ImplementationType == typeof(SettingsBootstrapHook))
                    .ToList();
                foreach (var d in startupHookDescriptors) services.Remove(d);

                // --- IBackgroundJobScheduler (depends on Hangfire) → no-op ---
                services.RemoveAll<IBackgroundJobScheduler>();
                services.AddSingleton<IBackgroundJobScheduler, NoopBackgroundJobScheduler>();

                // --- Medallion distributed lock (SQL-backed) ---
                services.RemoveAll<IDistributedLockProvider>();
                services.AddSingleton<IDistributedLockProvider, InMemoryDistributedLockProvider>();

                // --- Health checks (SQL Server + Redis) ---
                var healthCheckDescriptors = services
                    .Where(d => d.ServiceType.FullName?.Contains("HealthCheck",
                        StringComparison.Ordinal) == true)
                    .ToList();
                foreach (var d in healthCheckDescriptors) services.Remove(d);
                services.AddHealthChecks();

                // --- Rate limiter (Redis) → InMemory ---
                services.RemoveAll<IRateLimiterStore>();
                services.AddSingleton<IRateLimiterStore, InMemoryRateLimiterStore>();

                // --- Refresh token cache (Redis) → none ---
                services.RemoveAll<IRefreshTokenCache>();
                services.AddSingleton<IRefreshTokenCache, NullRefreshTokenCache>();

                // --- Steam fakes ---
                services.RemoveAll<ISteamOpenIdValidator>();
                services.RemoveAll<ISteamProfileClient>();
                services.AddSingleton<ISteamOpenIdValidator>(ValidatorFake);
                services.AddSingleton<ISteamProfileClient>(ProfileFake);

                // --- T83 VPN detector fake (production wires NoOp or Tor) ---
                services.RemoveAll<IVpnProxyDetector>();
                services.AddSingleton<IVpnProxyDetector>(VpnDetectorFake);
            });
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = base.CreateHost(builder);
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.EnsureCreated();
            return host;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _connection.Dispose();
            }
        }
    }
    #region F4 — kayıt anında arayüz dili (UITour-SignupLanguageHardcodedEn)

    [Fact]
    public async Task Callback_NewUser_StoresTheLocaleTheySignedUpIn()
    {
        const string steamId = "76561100000000041";
        // Bu alan yalnız bir tercih kutusu değil, GİDEN HER MESAJIN dili:
        // bildirimler, itiraz yazışmaları, teslimat süresi uyarıları. Önceki
        // hâl burada sabit "en" yazıyordu ve Türkçe arayüzde kayıt olan satıcı
        // teslimat uyarısını İngilizce alıyordu.
        _factory.ValidatorFake.SteamIdToReturn = steamId;
        _factory.ValidatorFake.IsValid = true;

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        await SendCallbackWithReturnUrlAsync(client, "/tr/dashboard");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Set<User>().SingleAsync(u => u.SteamId == steamId);
        Assert.Equal("tr", user.PreferredLanguage);
    }

    [Fact]
    public async Task Callback_NewUser_UnsupportedLocale_FallsBackToDefault()
    {
        const string steamId = "76561100000000042";
        _factory.ValidatorFake.SteamIdToReturn = steamId;
        _factory.ValidatorFake.IsValid = true;

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        await SendCallbackWithReturnUrlAsync(client, "/de/dashboard");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Set<User>().SingleAsync(u => u.SteamId == steamId);
        Assert.Equal("en", user.PreferredLanguage);
    }

    [Fact]
    public async Task Callback_ExistingUser_DoesNotOverwriteTheirLanguageChoice()
    {
        const string steamId = "76561100000000043";
        // ASIL İDDİA BU: kullanıcı Ayarlar'dan bilinçli olarak bir dil seçmiş
        // olabilir. Girişte arayüz dilini yazmak, o seçimi her oturum açışta
        // sessizce ezerdi — dil yalnız KAYIT anında saklanır.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Set<User>().Add(new User
            {
                Id = Guid.NewGuid(),
                SteamId = steamId,
                SteamDisplayName = "Existing",
                PreferredLanguage = "es",
            });
            await db.SaveChangesAsync();
        }

        _factory.ValidatorFake.SteamIdToReturn = steamId;
        _factory.ValidatorFake.IsValid = true;

        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        await SendCallbackWithReturnUrlAsync(client, "/tr/dashboard");

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await verifyDb.Set<User>().SingleAsync(u => u.SteamId == steamId);
        Assert.Equal("es", user.PreferredLanguage);
    }

    #endregion
}

