using Microsoft.EntityFrameworkCore;
using Moq;
using Skinora.Admin.Domain.Entities;
using Skinora.API.Services;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T228 (T227 validation) — a seller's payout problem is given to the earliest admin
/// who can still act on it, not to a suspended or closed account.
/// </summary>
public sealed class PayoutEscalationAdminResolverTests : IntegrationTestBase
{
    static PayoutEscalationAdminResolverTests() => RegisterAllModules();

    private readonly User _first = new() { Id = Guid.NewGuid(), SteamId = "76561198000228001", SteamDisplayName = "First" };
    private readonly User _second = new() { Id = Guid.NewGuid(), SteamId = "76561198000228002", SteamDisplayName = "Second" };
    private readonly Mock<IAdminMoneyAlarmObserver> _alarms = new();

    protected override async Task SeedAsync(AppDbContext context)
    {
        var role = new AdminRole { Id = Guid.NewGuid(), Name = "T228" };
        context.AddRange(_first, _second, role);
        await context.SaveChangesAsync();
        context.AddRange(Assigned(_first, 1), Assigned(_second, 2));
        await context.SaveChangesAsync();

        AdminUserRole Assigned(User user, int day) => new()
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            AdminRoleId = role.Id,
            AssignedAt = new DateTime(2026, 5, day, 0, 0, 0, DateTimeKind.Utc),
        };
    }

    [Fact]
    public async Task The_Earliest_Assigned_Admin_Gets_It()
    {
        Assert.Equal(_first.Id, await ResolveAsync());
        _alarms.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Suspended_Or_Closed_Admin_Is_Passed_Over(bool suspended)
    {
        await Context.Set<User>().Where(u => u.Id == _first.Id).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.IsSuspended, suspended)
            .SetProperty(x => x.IsDeactivated, !suspended));

        Assert.Equal(_second.Id, await ResolveAsync());
        _alarms.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task When_No_Active_Admin_Is_Left_The_Operator_Hears_Of_It()
    {
        await Context.Set<User>().Where(u => u.Id == _first.Id || u.Id == _second.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.IsSuspended, true));

        Assert.Null(await ResolveAsync());
        _alarms.Verify(a => a.Raised("admin.no-active-recipient"), Times.Once);
    }

    private async Task<Guid?> ResolveAsync()
    {
        await using var context = CreateContext();
        return await new PayoutEscalationAdminResolver(context, _alarms.Object).ResolveAdminUserIdAsync(CancellationToken.None);
    }
}
