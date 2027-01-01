using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Admin.Domain.Entities;
using Skinora.API.Tests.Common;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Configuration;
using Skinora.Auth.Domain.Entities;
using Skinora.Fraud.Domain.Entities;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T227 (⚠ GÜVENLİK, 02 §21.1) — the platform may be closed to the country its own admins
/// live in. An admin Steam has identified gets in from there; for everybody else, people who
/// used to be an admin included, nothing changes, and the answer does not tell them apart.
/// </summary>
public sealed class AdminGeoBlockExemptionTests : IClassFixture<AuthSteamEndpointTests.Factory>
{
    private const string SteamId = "76561198999999077";
    private const string Blocked = "TR";
    private const string Open = "DE";
    private const string TrustedProxyPeer = "10.20.30.40";
    private const string NameBefore = "Name before";

    private readonly AuthSteamEndpointTests.Factory _factory;

    public AdminGeoBlockExemptionTests(AuthSteamEndpointTests.Factory factory)
    {
        _factory = factory;
        _factory.ResetFakes();
        _factory.ValidatorFake.SteamIdToReturn = SteamId;
        _factory.ProfileFake.SummaryToReturn = new SteamPlayerSummary(SteamId, "Name after", null, null);
        WithDb(db =>
        {
            db.Set<LoginRejection>().ExecuteDelete();
            return AddSetting(db, "auth.banned_countries", $"IR,{Blocked}");
        }).GetAwaiter().GetResult();
    }

    public enum Person { Admin, SuperAdmin, FormerAdmin, SuspendedAdmin, ClosedAdmin, DeletedAdmin, Ordinary, NeverRegistered }

    // ---------- signing in ----------

    [Theory]
    [InlineData(Person.Admin, AuthRoles.Admin)]
    [InlineData(Person.SuperAdmin, AuthRoles.SuperAdmin)]
    public async Task AnAdmin_SignsInFromABlockedCountry_AndItIsRecorded(Person person, string role)
    {
        var userId = await SeedAsync(person);

        var response = await SignInAsync(Blocked);

        Assert.Contains("status=success", response.Headers.Location!.ToString());
        var refreshed = await RefreshAsync(CookieOf(response)!, Blocked);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal(role, await RoleInAsync(refreshed));

        await WithDb(async db =>
        {
            var audit = Assert.Single(await ExemptionsAsync(db));
            Assert.Equal(userId, audit.ActorId);
            Assert.Equal(userId, audit.UserId);
            Assert.Equal(ActorType.ADMIN, audit.ActorType);
            Assert.Equal("User", audit.EntityType);
            Assert.Equal(userId.ToString(), audit.EntityId);
            Assert.Equal(Blocked, JsonDocument.Parse(audit.NewValue!).RootElement.GetProperty("countryCode").GetString());
            Assert.Empty(await db.Set<LoginRejection>().ToListAsync());
            Assert.Single(await db.Set<UserLoginLog>().ToListAsync());
            Assert.Equal("Name after", (await db.Set<User>().SingleAsync()).SteamDisplayName);
        });
    }

    [Theory]
    [InlineData(Person.FormerAdmin)]
    [InlineData(Person.SuspendedAdmin)]
    [InlineData(Person.ClosedAdmin)]
    [InlineData(Person.DeletedAdmin)]
    [InlineData(Person.Ordinary)]
    [InlineData(Person.NeverRegistered)]
    public async Task EverybodyElse_IsRefusedExactlyAsBefore(Person person)
    {
        var userId = await SeedAsync(person);

        var response = await SignInAsync(Blocked);

        // Word for word what an unknown visitor is told: no session, nothing else to read.
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(
            "https://localhost:3000/auth/callback?error=geo_blocked", response.Headers.Location!.ToString());
        Assert.Null(CookieOf(response));

        await WithDb(async db =>
        {
            var rejection = Assert.Single(await db.Set<LoginRejection>().ToListAsync());
            Assert.Equal(LoginRejectionReason.GEO_BLOCKED, rejection.Reason);
            Assert.Equal(SteamId, rejection.SteamId);
            Assert.Equal(userId, rejection.UserId);
            Assert.Equal(Blocked, rejection.Detail);

            Assert.Empty(await db.Set<AuditLog>().ToListAsync());
            Assert.Empty(await db.Set<RefreshToken>().ToListAsync());
            Assert.Empty(await db.Set<UserLoginLog>().ToListAsync());
            var users = await db.Set<User>().IgnoreQueryFilters().ToListAsync();
            Assert.Equal(userId is null ? 0 : 1, users.Count);
            Assert.All(users, u => Assert.Equal(NameBefore, u.SteamDisplayName));
        });
    }

    [Fact]
    public async Task ClaimingAnAdminsSteamId_IsNotEnough()
    {
        await SeedAsync(Person.SuperAdmin);
        _factory.ValidatorFake.IsValid = false;

        var response = await SignInAsync(Blocked);

        Assert.Contains("error=auth_failed", response.Headers.Location!.ToString());
        Assert.Null(CookieOf(response));
        await WithDb(async db => Assert.Empty(await db.Set<AuditLog>().ToListAsync()));
    }

    [Theory]
    [InlineData(Open)]
    [InlineData(null)]
    public async Task AnAdminTheBlockDoesNotConcern_LeavesNoExemptionRecord(string? country)
    {
        await SeedAsync(Person.Admin);

        var response = await SignInAsync(country);

        Assert.Contains("status=success", response.Headers.Location!.ToString());
        await WithDb(async db => Assert.Empty(await ExemptionsAsync(db)));
    }

    // ---------- the other login checks stay ----------

    [Fact]
    public async Task ASanctionedAdmin_IsStillRefused()
    {
        var userId = await SeedAsync(Person.Admin);
        const string address = "TN3W4H6rK2ce4vX9YnFQHwKENnHjoxb3m9";
        await WithDb(async db =>
        {
            // The flag a match raises is recorded in the platform's name; the reset removed that row.
            db.Set<User>().Add(new User
            {
                Id = SeedConstants.SystemUserId,
                SteamId = "00000000000000001",
                SteamDisplayName = "System",
            });
            db.Set<UserWalletAddress>().Add(new UserWalletAddress
            {
                Id = Guid.NewGuid(),
                UserId = userId!.Value,
                Network = BlockchainNetwork.TRON,
                Type = WalletAddressType.PAYOUT,
                Address = address,
                ChangedAt = DateTime.UtcNow,
            });
            db.Set<SanctionedAddress>().Add(new SanctionedAddress
            {
                Id = Guid.NewGuid(),
                Network = BlockchainNetwork.TRON,
                Address = address,
                Source = "OFAC",
                IsActive = true,
            });
            await db.SaveChangesAsync();
        });

        try
        {
            var response = await SignInAsync(Blocked);

            Assert.Contains("error=sanctions_match", response.Headers.Location!.ToString());
            Assert.Null(CookieOf(response));
            await WithDb(async db => Assert.Empty(await ExemptionsAsync(db)));
        }
        finally
        {
            await WithDb(async db =>
            {
                await db.Set<FraudFlag>().IgnoreQueryFilters().ExecuteDeleteAsync();
                await db.Set<SanctionedAddress>().IgnoreQueryFilters().ExecuteDeleteAsync();
                await db.Set<UserWalletAddress>().IgnoreQueryFilters().ExecuteDeleteAsync();
            });
        }
    }

    [Fact]
    public async Task AnAdminWhoseSteamAccountIsTooYoung_IsStillRefused()
    {
        await SeedAsync(Person.Admin);
        await WithDb(db => AddSetting(db, "auth.min_steam_account_age_days", "30"));
        _factory.ProfileFake.SummaryToReturn =
            new SteamPlayerSummary(SteamId, "Name after", null, DateTime.UtcNow.AddDays(-5));

        var response = await SignInAsync(Blocked);

        Assert.Contains("error=age_blocked", response.Headers.Location!.ToString());
        Assert.Null(CookieOf(response));
        await WithDb(async db => Assert.Empty(await ExemptionsAsync(db)));
    }

    // ---------- the session the exception opened ----------

    [Theory]
    [InlineData(Person.FormerAdmin)]
    [InlineData(Person.SuspendedAdmin)]
    public async Task OnceTheAuthorityIsGone_TheSessionEndsInABlockedCountry(Person becomes)
    {
        var userId = await SeedAsync(Person.Admin);
        var cookie = CookieOf(await SignInAsync(Blocked))!;
        await WithDb(db => TurnIntoAsync(db, userId!.Value, becomes));

        var refreshed = await RefreshAsync(cookie, Blocked);

        Assert.Equal(HttpStatusCode.Unauthorized, refreshed.StatusCode);
        Assert.Contains("REFRESH_TOKEN_INVALID", await refreshed.Content.ReadAsStringAsync());
        await WithDb(async db =>
            Assert.All(await db.Set<RefreshToken>().ToListAsync(), t => Assert.True(t.IsRevoked)));

        // The cookie is dead for good, not only while the visitor is in that country.
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(cookie, Open)).StatusCode);
    }

    [Theory]
    [InlineData(Person.FormerAdmin, Open)]    // where anybody may sign in, a former admin is an ordinary user
    [InlineData(Person.Ordinary, Blocked)]    // never an admin: the refresh does not look at the country, as before
    [InlineData(Person.Ordinary, Open)]
    public async Task AnyOtherSession_RefreshesAsBefore(Person person, string country)
    {
        await SeedAsync(person);
        var cookie = CookieOf(await SignInAsync(Open))!;

        var refreshed = await RefreshAsync(cookie, country);

        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal(AuthRoles.User, await RoleInAsync(refreshed));
    }

    // ---------- helpers ----------

    private async Task<Guid?> SeedAsync(Person person)
    {
        if (person == Person.NeverRegistered) return null;
        var user = new User { Id = Guid.NewGuid(), SteamId = SteamId, SteamDisplayName = NameBefore };
        await WithDb(async db =>
        {
            db.Set<User>().Add(user);
            await db.SaveChangesAsync();
            if (person == Person.Ordinary) return;
            AdminRows.Grant(
                db, user.Id, person == Person.SuperAdmin ? AuthRoles.SuperAdmin : AuthRoles.Admin, ["VIEW_USERS"]);
            await TurnIntoAsync(db, user.Id, person);
        });
        return user.Id;
    }

    private static async Task TurnIntoAsync(AppDbContext db, Guid userId, Person person)
    {
        var user = await db.Set<User>().SingleAsync(u => u.Id == userId);
        switch (person)
        {
            case Person.FormerAdmin:
                var role = await db.Set<AdminUserRole>().SingleAsync(r => r.UserId == userId);
                role.IsDeleted = true;
                role.DeletedAt = DateTime.UtcNow;
                break;
            case Person.SuspendedAdmin: user.IsSuspended = true; break;
            case Person.ClosedAdmin: user.IsDeactivated = true; break;
            case Person.DeletedAdmin:
                user.IsDeleted = true;
                user.DeletedAt = DateTime.UtcNow;
                break;
        }

        await db.SaveChangesAsync();
    }

    private Task<HttpResponseMessage> SignInAsync(string? country)
    {
        var claimed = Uri.EscapeDataString($"https://steamcommunity.com/openid/id/{SteamId}");
        return SendAsync(new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/auth/steam/callback?openid.mode=id_res&openid.claimed_id={claimed}&openid.sig=x"), country);
    }

    private Task<HttpResponseMessage> RefreshAsync(string cookie, string country)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        request.Headers.Add("Cookie", $"refreshToken={cookie}");
        return SendAsync(request, country);
    }

    private Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string? country)
    {
        request.Headers.Add(AuthSteamEndpointTests.Factory.TestSocketPeerHeader, TrustedProxyPeer);
        if (country is not null) request.Headers.Add("X-Country-Code", country);
        return _factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false }).SendAsync(request);
    }

    private static string? CookieOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Where(v => v.StartsWith("refreshToken=", StringComparison.Ordinal))
                .Select(v => v.Split(';')[0]["refreshToken=".Length..]).FirstOrDefault(v => v.Length > 0)
            : null;

    private static async Task<string> RoleInAsync(HttpResponseMessage refreshed)
    {
        var body = JsonDocument.Parse(await refreshed.Content.ReadAsStringAsync()).RootElement;
        var token = body.GetProperty("data").GetProperty("accessToken").GetString();
        return new JwtSecurityTokenHandler().ReadJwtToken(token).Claims
            .Single(c => c.Type == AuthClaimTypes.Role).Value;
    }

    private static async Task<List<AuditLog>> ExemptionsAsync(AppDbContext db) =>
        await db.Set<AuditLog>().Where(a => a.Action == AuditAction.ADMIN_LOGIN_GEO_EXEMPTED).ToListAsync();

    private static async Task AddSetting(AppDbContext db, string key, string value)
    {
        db.Set<SystemSetting>().Add(new SystemSetting
        {
            Id = Guid.NewGuid(),
            Key = key,
            Value = value,
            IsConfigured = true,
            DataType = "string",
            Category = "AccessControl",
            Description = "test",
        });
        await db.SaveChangesAsync();
    }

    private async Task WithDb(Func<AppDbContext, Task> work)
    {
        using var scope = _factory.Services.CreateScope();
        await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}
