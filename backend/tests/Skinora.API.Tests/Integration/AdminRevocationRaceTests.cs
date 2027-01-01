using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Admin.Domain.Entities;
using Skinora.API.Tests.Common;
using Skinora.Auth.Configuration;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T227 (⚠ PARA ⚠ GÜVENLİK) — an admin approves a payout in the same moment the
/// authority is taken from them. Real SQL Server and the whole request, from the token
/// to the row. What is committed first counts: an approval asked afterwards is refused
/// and leaves no trace on the money.
/// </summary>
public sealed class AdminRevocationRaceTests : IntegrationTestBase
{
    static AdminRevocationRaceTests() => RegisterAllModules();

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly AdminRbacEndpointTests.Factory _base = new();
    private User _admin = null!;
    private User _seller = null!;

    public enum Taken
    {
        AccountSuspended,
        Role,
        Permission,
    }

    protected override async Task SeedAsync(AppDbContext context)
    {
        _admin = Person("76561198000002271");
        _seller = Person("76561198000002272");
        context.Set<User>().AddRange(_admin, _seller);
        await context.SaveChangesAsync();
        AdminRows.Grant(context, _admin.Id, AuthRoles.Admin, ["MANAGE_SETTINGS"]);
    }

    [Theory]
    [InlineData(Taken.AccountSuspended)]
    [InlineData(Taken.Role)]
    [InlineData(Taken.Permission)]
    public async Task An_Approval_Asked_While_The_Authority_Is_Being_Taken_Is_Refused(Taken taken)
    {
        var payout = await SeedPayoutAsync();
        await using var host = Host();
        using var client = Client(host);

        await using var context = CreateContext();
        await using var revocation = await context.Database.BeginTransactionAsync();
        await TakeAsync(context, taken);
        var approval = ApproveAsync(client, payout);
        await AssertWaitsAsync(approval);
        await revocation.CommitAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await approval.WaitAsync(Limit));
        await AssertApprovedAsync(payout, by: null);
    }

    [Theory]
    [InlineData(Taken.AccountSuspended)]
    [InlineData(Taken.Role)]
    [InlineData(Taken.Permission)]
    public async Task An_Approval_Given_First_Stands_And_The_Next_One_Is_Refused(Taken taken)
    {
        var first = await SeedPayoutAsync();
        var second = await SeedPayoutAsync();
        await using var host = Host();
        using var client = Client(host);

        Assert.Equal(HttpStatusCode.OK, await ApproveAsync(client, first));
        await using (var context = CreateContext()) await TakeAsync(context, taken);

        Assert.Equal(HttpStatusCode.Forbidden, await ApproveAsync(client, second));
        await AssertApprovedAsync(first, by: _admin.Id);
        await AssertApprovedAsync(second, by: null);
    }

    // ------------------------ helpers ------------------------

    private static User Person(string steamId) => new()
    {
        Id = Guid.NewGuid(),
        SteamId = steamId,
        SteamDisplayName = "T227 " + steamId[^3..],
        TosAcceptedVersion = "1.0",
        TosAcceptedAt = DateTime.UtcNow,
        AgeConfirmedAt = DateTime.UtcNow,
    };

    /// <summary>The application itself, on this test's SQL Server database.</summary>
    private WebApplicationFactory<Program> Host() => _base.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            foreach (var ef in services.Where(d =>
                d.ServiceType == typeof(AppDbContext)
                || d.ServiceType.Namespace?.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) == true).ToList())
                services.Remove(ef);
            services.AddDbContext<AppDbContext>(options => options.UseSqlServer(ConnectionString));
        }));

    private HttpClient Client(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AdminAuthorityAtRequestTests.Token(_admin, AuthRoles.Admin, "MANAGE_SETTINGS"));
        return client;
    }

    private static async Task<HttpStatusCode> ApproveAsync(HttpClient client, Guid row)
    {
        using var response = await client.PostAsJsonAsync($"/api/v1/admin/wallets/outbound-approvals/{row}/approve", new { });
        return response.StatusCode;
    }

    private async Task TakeAsync(AppDbContext context, Taken taken)
    {
        var now = DateTime.UtcNow;
        Assert.Equal(1, taken switch
        {
            Taken.AccountSuspended => await context.Set<User>().Where(u => u.Id == _admin.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.IsSuspended, true)),
            Taken.Role => await context.Set<AdminUserRole>().Where(r => r.UserId == _admin.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.DeletedAt, now)),
            _ => await context.Set<AdminRolePermission>().Where(p => p.Permission == "MANAGE_SETTINGS")
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.DeletedAt, now)),
        });
    }

    private async Task<Guid> SeedPayoutAsync()
    {
        await using var context = CreateContext();
        var transaction = NewTransaction(_seller.Id, network: BlockchainNetwork.TRON);
        context.Set<Transaction>().Add(transaction);
        var payout = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transaction.Id,
            Network = BlockchainNetwork.TRON,
            Type = BlockchainTransactionType.SELLER_PAYOUT,
            FromAddress = string.Empty,
            ToAddress = SellerWallet,
            Amount = 50m,
            Token = StablecoinType.USDT,
            Status = BlockchainTransactionStatus.PENDING,
            CreatedAt = DateTime.UtcNow,
        };
        context.Set<BlockchainTransaction>().Add(payout);
        await context.SaveChangesAsync();
        return payout.Id;
    }

    private async Task AssertApprovedAsync(Guid row, Guid? by)
    {
        await using var context = CreateContext();
        var payout = await context.Set<BlockchainTransaction>().AsNoTracking().SingleAsync(b => b.Id == row);
        Assert.Equal(by, payout.ApprovedByAdminId);
        Assert.Equal(by is not null, payout.ApprovedAt is not null);
        var id = row.ToString("D");
        Assert.Equal(by is null ? 0 : 1, await context.Set<AuditLog>().CountAsync(
            a => a.Action == AuditAction.OUTBOUND_TRANSFER_APPROVED && a.EntityId == id));
    }

    /// <summary>Waits until SQL Server itself reports the request blocked by the revocation.</summary>
    private async Task AssertWaitsAsync(Task request)
    {
        await using var context = CreateContext();
        var until = DateTime.UtcNow + Limit;
        while (DateTime.UtcNow < until)
        {
            Assert.False(request.IsCompleted, "answered without waiting for the revocation");
            if (await context.Database.SqlQueryRaw<int>(
                "SELECT COUNT(*) AS Value FROM sys.dm_tran_locks WHERE request_status IN ('WAIT', 'CONVERT') AND resource_database_id = DB_ID()")
                .SingleAsync() > 0) return;
            await Task.Delay(50);
        }

        Assert.Fail("neither answered nor waited");
    }
}
