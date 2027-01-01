using System.Data.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Skinora.Admin.Domain.Entities;
using Skinora.API.RateLimiting;
using Skinora.API.Tests.Common;
using Skinora.Auth.Configuration;
using Skinora.Realtime.Application;
using Skinora.Realtime.Application.Contracts;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T227 (⚠ GÜVENLİK, backlog <c>SuspendedAdminKeepsAdminEndpoints</c>,
/// <c>RevokedAdminActsUntilTokenExpires</c>) — an admin endpoint asks the database, at
/// the moment of the request, whether the caller is an admin: a token issued before the
/// admin was suspended or lost the role opens nothing.
/// </summary>
public sealed class AdminAuthorityAtRequestTests : IClassFixture<AdminRbacEndpointTests.Factory>, IDisposable
{
    private const string TestSecret = "admin-rbac-test-secret-key-minimum-32-chars!!";
    private const string Roles = "/api/v1/admin/roles";

    private readonly CommandWatcher _commands = new();
    private readonly AdminRbacEndpointTests.Factory _rows;
    private readonly WebApplicationFactory<Program> _factory;

    public AdminAuthorityAtRequestTests(AdminRbacEndpointTests.Factory factory)
    {
        _rows = factory;
        _rows.Reset();
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(_commands));
            services.RemoveAll<IRateLimiterStore>();
            services.AddSingleton<IRateLimiterStore, Unlimited>();
        }));
    }

    public void Dispose()
    {
        // The shared factory's reset deletes the users, and this row points at one.
        using (var scope = _rows.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .Set<Skinora.Transactions.Domain.Entities.Transaction>().ExecuteDelete();
        _factory.Dispose();
    }

    /// <summary>What can happen to an admin while the token in their hand is still valid.</summary>
    public enum Loss
    {
        Suspended,
        Deactivated,
        AccountDeleted,
        RoleTaken,
        RoleDeleted,
        PermissionTaken,
    }

    public static TheoryData<Loss, string> Losses()
    {
        var data = new TheoryData<Loss, string>();
        foreach (var loss in Enum.GetValues<Loss>())
        {
            data.Add(loss, AuthRoles.Admin);
            // A super admin holds no single permissions.
            if (loss != Loss.PermissionTaken) data.Add(loss, AuthRoles.SuperAdmin);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Losses))]
    public async Task The_Next_Request_Of_An_Admin_Who_Lost_Authority_Is_Refused(Loss loss, string role)
    {
        var (admin, client) = await AdminAsync(role, "MANAGE_ROLES", "VIEW_USERS");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Roles)).StatusCode);

        await LoseAsync(admin, loss);

        await AssertRefusedAsync(await client.GetAsync(Roles));
        await AssertRefusedAsync(await client.PostAsJsonAsync(Roles, new { name = "late", permissions = new[] { "MANAGE_ROLES" } }));
        Assert.False(await AnyAsync<AdminRole>(r => r.Name == "late"));
    }

    [Fact]
    public async Task An_Admin_Whose_Suspension_Is_Lifted_Is_Let_In_With_The_Same_Token()
    {
        var (admin, client) = await AdminAsync(AuthRoles.Admin, "MANAGE_ROLES");
        await LoseAsync(admin, Loss.Suspended);
        await AssertRefusedAsync(await client.GetAsync(Roles));

        await ChangeAsync<User>(u => u.Id == admin.Id, u => u.IsSuspended = false);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Roles)).StatusCode);
    }

    [Fact]
    public async Task A_Super_Admin_Moved_To_A_Smaller_Role_Keeps_Only_That_Roles_Permissions()
    {
        var (admin, client) = await AdminAsync(AuthRoles.SuperAdmin);
        await LoseAsync(admin, Loss.RoleTaken);
        Grant(admin.Id, AuthRoles.Admin, "VIEW_AUDIT_LOG");

        await AssertRefusedAsync(await client.GetAsync(Roles));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/admin/audit-logs")).StatusCode);
    }

    /// <summary>
    /// The list comes from the running application, so a new admin endpoint is checked
    /// without being added here.
    /// </summary>
    [Fact]
    public async Task Every_Admin_Endpoint_Refuses_A_Suspended_Super_Admin()
    {
        var (admin, client) = await AdminAsync(AuthRoles.SuperAdmin);
        await LoseAsync(admin, Loss.Suspended);
        var endpoints = AdminEndpoints();
        Assert.True(endpoints.Count > 50, $"only {endpoints.Count} admin endpoints found");

        var open = new List<string>();
        foreach (var (method, url) in endpoints)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            if (method != "GET") request.Content = JsonContent.Create(new { });
            using var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.Forbidden) open.Add($"{method} {url} → {(int)response.StatusCode}");
        }

        Assert.Empty(open);
    }

    /// <summary>No admin route is left outside the policies the test above lists.</summary>
    [Fact]
    public void Every_Route_Under_Admin_Has_An_Admin_Policy()
    {
        var guarded = AdminEndpoints().Select(e => e.Url).ToHashSet();
        var all = Endpoints().Where(e => e.Url.StartsWith("/api/v1/admin", StringComparison.Ordinal)).Select(e => e.Url);

        Assert.Empty(all.Except(guarded));
    }

    // ------------------------ the price of asking ------------------------

    [Fact]
    public async Task An_Admin_Request_Asks_Once_And_A_Users_Request_Not_At_All()
    {
        var (_, client) = await AdminAsync(AuthRoles.Admin, "VIEW_USERS", "MANAGE_SETTINGS");
        _commands.Seen.Clear();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/admin/settings")).StatusCode);
        Assert.Single(_commands.Seen, IsAuthorityRead);

        var user = await _rows.CreateUserAsync();
        var users = Client(user, AuthRoles.User);
        _commands.Seen.Clear();
        await AssertRefusedAsync(await users.GetAsync(Roles));
        Assert.Equal(HttpStatusCode.OK, (await users.GetAsync("/api/v1/users/me")).StatusCode);
        Assert.DoesNotContain(_commands.Seen, IsAuthorityRead);
    }

    [Fact]
    public async Task When_The_Database_Cannot_Be_Read_The_Request_Is_Not_Served()
    {
        var (_, client) = await AdminAsync(AuthRoles.SuperAdmin);
        _commands.Broken = IsAuthorityRead;

        var response = await client.PostAsJsonAsync(Roles, new { name = "blind", permissions = new[] { "MANAGE_ROLES" } });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("INTERNAL_ERROR", await CodeAsync(response));
        _commands.Broken = null;
        Assert.False(await AnyAsync<AdminRole>(r => r.Name == "blind"));
    }

    // ------------------------ live channels ------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Suspended_Admin_Joins_No_Transaction_Room(bool suspended)
    {
        var (admin, _) = await AdminAsync(AuthRoles.Admin);
        var transaction = await SeedTransactionAsync();
        if (suspended) await LoseAsync(admin, Loss.Suspended);

        await using var connection = await ConnectAsync("hubs/transactions", admin);
        var join = () => connection.InvokeAsync("JoinTransaction", transaction);

        if (suspended) Assert.Contains("TRANSACTION_FORBIDDEN", (await Assert.ThrowsAsync<HubException>(join)).Message);
        else await join();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Suspended_Admin_Receives_No_Admin_Pushes(bool suspended)
    {
        var (admin, _) = await AdminAsync(AuthRoles.Admin);
        if (suspended) await LoseAsync(admin, Loss.Suspended);
        await using var connection = await ConnectAsync("hubs/notifications", admin);
        var received = new List<string>();
        var last = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<JsonElement>("AdminHotWalletThresholdBreached", _ => received.Add("admin"));
        // Sent to everyone, after the admin push: when it arrives, the other one has arrived or never will.
        connection.On<JsonElement>("MaintenanceStatusChanged", _ => last.TrySetResult());

        using var scope = _factory.Services.CreateScope();
        var publisher = scope.ServiceProvider.GetRequiredService<INotificationRealtimePublisher>();
        await PublishAdminThenEveryoneAsync(publisher);
        await last.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(suspended ? [] : ["admin"], received);
    }

    // ------------------------ helpers ------------------------

    private static bool IsAuthorityRead(string command) =>
        command.Contains("FROM \"AdminUserRoles\"", StringComparison.Ordinal);

    private async Task<(User Admin, HttpClient Client)> AdminAsync(string role, params string[] permissions)
    {
        var admin = await _rows.CreateUserAsync();
        Grant(admin.Id, role, permissions);
        return (admin, Client(admin, role, permissions));
    }

    private void Grant(Guid userId, string role, params string[] permissions) =>
        AdminRows.Grant(_rows.Services, userId, role, permissions);

    private HttpClient Client(User user, string role, params string[] permissions)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(user, role, permissions));
        return client;
    }

    internal static string Token(User user, string role, params string[] permissions)
    {
        var handler = new JwtSecurityTokenHandler();
        return handler.WriteToken(handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "skinora",
            Audience = "skinora-client",
            Subject = new ClaimsIdentity(
            [
                new(AuthClaimTypes.UserId, user.Id.ToString()),
                new(AuthClaimTypes.SteamId, user.SteamId),
                new(AuthClaimTypes.Role, role),
                .. permissions.Select(p => new Claim(AuthClaimTypes.Permission, p)),
            ]),
            Expires = DateTime.UtcNow.AddMinutes(15),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSecret)), SecurityAlgorithms.HmacSha256),
        }));
    }

    private async Task LoseAsync(User admin, Loss loss)
    {
        switch (loss)
        {
            case Loss.Suspended:
                await ChangeAsync<User>(u => u.Id == admin.Id, u => u.IsSuspended = true);
                break;
            case Loss.Deactivated:
                await ChangeAsync<User>(u => u.Id == admin.Id, u => u.IsDeactivated = true);
                break;
            case Loss.AccountDeleted:
                await ChangeAsync<User>(u => u.Id == admin.Id, u => (u.IsDeleted, u.DeletedAt) = (true, DateTime.UtcNow));
                break;
            case Loss.RoleTaken:
                await ChangeAsync<AdminUserRole>(r => r.UserId == admin.Id, r => (r.IsDeleted, r.DeletedAt) = (true, DateTime.UtcNow));
                break;
            case Loss.RoleDeleted:
                await ChangeAsync<AdminRole>(_ => true, r => (r.IsDeleted, r.DeletedAt) = (true, DateTime.UtcNow));
                break;
            default:
                await ChangeAsync<AdminRolePermission>(p => p.Permission == "MANAGE_ROLES",
                    p => (p.IsDeleted, p.DeletedAt) = (true, DateTime.UtcNow));
                break;
        }
    }

    private async Task ChangeAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> which, Action<T> change) where T : class
    {
        using var scope = _rows.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        change(await db.Set<T>().SingleAsync(which));
        await db.SaveChangesAsync();
    }

    private async Task<bool> AnyAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> which) where T : class
    {
        using var scope = _rows.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<T>().AnyAsync(which);
    }

    private async Task<Guid> SeedTransactionAsync()
    {
        var seller = await _rows.CreateUserAsync();
        var transaction = NetworkDimension.NetworkDimensionTestSupport.NewTransaction(seller.Id);
        using var scope = _rows.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Set<Skinora.Transactions.Domain.Entities.Transaction>().Add(transaction);
        await db.SaveChangesAsync();
        return transaction.Id;
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("INSUFFICIENT_PERMISSION", await CodeAsync(response));
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement
            .GetProperty("error").GetProperty("code").GetString();

    private async Task<HubConnection> ConnectAsync(string hub, User user)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_factory.Server.BaseAddress, hub), options =>
            {
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(Token(user, AuthRoles.Admin));
            })
            .Build();
        await connection.StartAsync();
        // StartAsync returns at the handshake; the server joins the groups after it. It answers a call
        // only once that is done, so the refusal of an unknown method says the joining is over.
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("NoSuchMethod"));
        return connection;
    }

    private static async Task PublishAdminThenEveryoneAsync(INotificationRealtimePublisher publisher)
    {
        await publisher.PublishAdminHotWalletThresholdBreachedAsync(
            new NotificationRealtimePayloads.AdminHotWalletThresholdBreached(
                "USDT", "BELOW", 100m, 1m, null, DateTime.UtcNow, "TRON"), CancellationToken.None);
        await publisher.PublishMaintenanceStatusChangedAsync(
            new NotificationRealtimePayloads.MaintenanceStatusChanged(true, null, null, null), CancellationToken.None);
    }

    private List<(string Method, string Url, IReadOnlyList<string> Policies)> Endpoints() =>
        _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => (
                    method,
                    "/" + Regex.Replace(e.RoutePattern.RawText!.TrimStart('/'), @"\{[^}]+\}", Guid.Empty.ToString("D")),
                    (IReadOnlyList<string>)e.Metadata.GetOrderedMetadata<IAuthorizeData>()
                        .Select(a => a.Policy).OfType<string>().ToList())))
            .ToList();

    private List<(string Method, string Url)> AdminEndpoints() =>
        Endpoints()
            .Where(e => e.Policies.Any(p =>
                p is AuthPolicies.AdminAccess or AuthPolicies.SuperAdmin
                || p.StartsWith(AuthPolicies.PermissionPrefix, StringComparison.Ordinal)))
            .Select(e => (e.Method, e.Url))
            .ToList();

    private sealed class Unlimited : IRateLimiterStore
    {
        public Task<RateLimitResult> CheckAndIncrementAsync(
            string policyName, RateLimitPolicy policy, string partitionKey, CancellationToken cancellationToken) =>
            new InMemoryRateLimiterStore().CheckAndIncrementAsync(policyName, policy, partitionKey, cancellationToken);
    }

    /// <summary>Records every command, and fails those the test names.</summary>
    private sealed class CommandWatcher : DbCommandInterceptor
    {
        public List<string> Seen { get; } = [];
        public Func<string, bool>? Broken { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            lock (Seen) Seen.Add(command.CommandText);
            return Broken?.Invoke(command.CommandText) == true
                ? throw new InvalidOperationException("the database does not answer")
                : ValueTask.FromResult(result);
        }
    }
}
