using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Moq;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Auth.Authorization;
using Skinora.Auth.Configuration;

namespace Skinora.Auth.Tests.Unit;

/// <summary>
/// Backlog <c>AdminUsersDirectoryPermissionMismatch</c> — the any-of extension
/// to the dynamic <c>Permission:</c> policy, and the guard rails around it.
/// </summary>
/// <remarks>
/// Widening an authorization primitive is the kind of change that is easy to
/// get subtly wrong in the permissive direction, so the tests that matter most
/// here are the negative ones: a policy that names two keys must still refuse
/// someone holding neither, must not become an all-of check, and a malformed
/// suffix must not degrade into "authenticated is enough".
/// </remarks>
[Trait("Category", "Unit")]
public class PermissionPolicyTests
{
    private static PermissionPolicyProvider Provider() =>
        new(Options.Create(new AuthorizationOptions()));

    private static readonly Guid UserId = Guid.NewGuid();

    /// <summary>A caller whose token and database rows say the same.</summary>
    private static (ClaimsPrincipal Token, AdminAuthority Now) User(string role, params string[] permissions) =>
        (Token(role, permissions), new AdminAuthority(role, permissions));

    private static ClaimsPrincipal Token(string role, params string[] permissions)
    {
        var claims = new List<Claim> { new(AuthClaimTypes.UserId, UserId.ToString()), new(AuthClaimTypes.Role, role) };
        claims.AddRange(permissions.Select(p => new Claim(AuthClaimTypes.Permission, p)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private static Mock<IAdminAuthorityResolver> Database(AdminAuthority now)
    {
        var resolver = new Mock<IAdminAuthorityResolver>();
        resolver.Setup(r => r.ResolveAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync(now);
        return resolver;
    }

    private static async Task<bool> SucceedsAsync(
        IAuthorizationRequirement requirement, (ClaimsPrincipal Token, AdminAuthority Now) caller)
    {
        var context = new AuthorizationHandlerContext([requirement], caller.Token, resource: null);
        await new PermissionAuthorizationHandler(new CurrentAdminAuthority(Database(caller.Now).Object)).HandleAsync(context);
        return context.HasSucceeded;
    }

    // ---------- policy name parsing ----------

    [Fact]
    public async Task SingleKeyPolicy_YieldsOnePermission()
    {
        var policy = await Provider().GetPolicyAsync(
            AuthPolicies.PermissionPrefix + "VIEW_USERS");

        var requirement = Assert.IsType<PermissionRequirement>(
            Assert.Single(policy!.Requirements.OfType<PermissionRequirement>()));
        Assert.Equal(["VIEW_USERS"], requirement.Permissions);
    }

    [Fact]
    public async Task CommaSeparatedPolicy_YieldsEveryPermission()
    {
        var policy = await Provider().GetPolicyAsync(
            AuthPolicies.PermissionPrefix + "VIEW_USERS,MANAGE_ROLES");

        var requirement = Assert.Single(
            policy!.Requirements.OfType<PermissionRequirement>());
        Assert.Equal(["VIEW_USERS", "MANAGE_ROLES"], requirement.Permissions);
    }

    [Fact]
    public async Task WhitespaceAndStrayCommas_AreIgnored()
    {
        var policy = await Provider().GetPolicyAsync(
            AuthPolicies.PermissionPrefix + " VIEW_USERS , , MANAGE_ROLES ");

        var requirement = Assert.Single(
            policy!.Requirements.OfType<PermissionRequirement>());
        Assert.Equal(["VIEW_USERS", "MANAGE_ROLES"], requirement.Permissions);
    }

    [Fact]
    public async Task EmptySuffix_DoesNotProduceAnEmptyRequirement()
    {
        // The failure mode worth naming: a requirement with no keys would be
        // satisfied by anyone, turning a typo into an open endpoint. The
        // provider must fall through instead — an unregistered policy name
        // throws at authorization time, which fails closed.
        var policy = await Provider().GetPolicyAsync(AuthPolicies.PermissionPrefix + ",,");

        Assert.Null(policy);
    }

    [Fact]
    public void EmptyRequirement_CannotBeConstructed()
    {
        Assert.Throws<ArgumentException>(() => new PermissionRequirement(Array.Empty<string>()));
    }

    // ---------- handler semantics ----------

    [Fact]
    public async Task AnyOneOfTheKeys_Satisfies()
    {
        var requirement = new PermissionRequirement(["VIEW_USERS", "MANAGE_ROLES"]);

        Assert.True(await SucceedsAsync(requirement, User(AuthRoles.Admin, "VIEW_USERS")));
        Assert.True(await SucceedsAsync(requirement, User(AuthRoles.Admin, "MANAGE_ROLES")));
    }

    [Fact]
    public async Task HoldingNeitherKey_IsRefused()
    {
        var requirement = new PermissionRequirement(["VIEW_USERS", "MANAGE_ROLES"]);

        Assert.False(await SucceedsAsync(requirement, User(AuthRoles.Admin, "VIEW_FLAGS")));
        Assert.False(await SucceedsAsync(requirement, User(AuthRoles.Admin)));
    }

    [Fact]
    public async Task SingleKeyRequirement_IsUnchanged()
    {
        // The widening must not leak into the ~30 endpoints that name one key.
        var requirement = new PermissionRequirement("MANAGE_ROLES");

        Assert.True(await SucceedsAsync(requirement, User(AuthRoles.Admin, "MANAGE_ROLES")));
        Assert.False(await SucceedsAsync(requirement, User(AuthRoles.Admin, "VIEW_USERS")));
    }

    [Fact]
    public async Task SuperAdmin_StillBypasses()
    {
        var requirement = new PermissionRequirement(["VIEW_USERS", "MANAGE_ROLES"]);

        Assert.True(await SucceedsAsync(requirement, User(AuthRoles.SuperAdmin)));
    }

    // ---------- T227: the database decides, the token only says who is asking ----------

    [Theory]
    [InlineData(AuthRoles.Admin)]
    [InlineData(AuthRoles.SuperAdmin)]
    public async Task ATokenIssuedBeforeTheAuthorityWasLost_OpensNothing(string role)
    {
        var former = (Token(role, "MANAGE_ROLES"), AdminAuthority.None);

        Assert.False(await SucceedsAsync(new PermissionRequirement("MANAGE_ROLES"), former));
        Assert.False(await SucceedsAsync(new AdminRoleRequirement(SuperAdminOnly: false), former));
        Assert.False(await SucceedsAsync(new AdminRoleRequirement(SuperAdminOnly: true), former));
    }

    [Fact]
    public async Task APermissionOfTheTokenThatTheRoleNoLongerHas_IsNotHeld()
    {
        var caller = (Token(AuthRoles.SuperAdmin, "MANAGE_ROLES"), new AdminAuthority(AuthRoles.Admin, ["VIEW_USERS"]));

        Assert.False(await SucceedsAsync(new PermissionRequirement("MANAGE_ROLES"), caller));
        Assert.True(await SucceedsAsync(new PermissionRequirement("VIEW_USERS"), caller));
        Assert.True(await SucceedsAsync(new AdminRoleRequirement(SuperAdminOnly: false), caller));
        Assert.False(await SucceedsAsync(new AdminRoleRequirement(SuperAdminOnly: true), caller));
    }

    [Theory]
    [InlineData(AuthRoles.User)]
    [InlineData("something-else")]
    [InlineData(null)]
    public async Task ATokenThatDoesNotCallItsHolderAnAdmin_IsRefusedWithoutAsking(string? role)
    {
        var database = Database(new AdminAuthority(AuthRoles.SuperAdmin, []));
        var claims = new List<Claim> { new(AuthClaimTypes.UserId, UserId.ToString()) };
        if (role is not null) claims.Add(new Claim(AuthClaimTypes.Role, role));
        var sut = new CurrentAdminAuthority(database.Object);

        Assert.False((await sut.GetAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "test")))).IsAdmin);
        Assert.False((await sut.GetAsync(null)).IsAdmin);
        database.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SeveralGatesOfOneRequest_AskOnce()
    {
        var database = Database(new AdminAuthority(AuthRoles.Admin, ["VIEW_USERS"]));
        var context = new AuthorizationHandlerContext(
            [new PermissionRequirement("VIEW_USERS"), new AdminRoleRequirement(SuperAdminOnly: false)],
            Token(AuthRoles.Admin), resource: null);

        await new PermissionAuthorizationHandler(new CurrentAdminAuthority(database.Object)).HandleAsync(context);

        Assert.True(context.HasSucceeded);
        database.Verify(r => r.ResolveAsync(UserId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AnUnreadableDatabase_IsNotAnAnswer()
    {
        var database = new Mock<IAdminAuthorityResolver>();
        database.Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("down"));
        var context = new AuthorizationHandlerContext(
            [new PermissionRequirement("VIEW_USERS")], Token(AuthRoles.SuperAdmin), resource: null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PermissionAuthorizationHandler(new CurrentAdminAuthority(database.Object)).HandleAsync(context));
        Assert.False(context.HasSucceeded);
    }
}
