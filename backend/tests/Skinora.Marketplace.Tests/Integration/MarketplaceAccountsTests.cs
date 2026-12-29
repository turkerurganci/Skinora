using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Account;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T182 (05 §12.5, O2) — opening a user's marketplace row, with and without a race.</summary>
public class MarketplaceAccountsTests : IntegrationTestBase
{
    private User _user = null!;
    private User _other = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _user = new User { Id = Guid.NewGuid(), SteamId = "76561198000001831", SteamDisplayName = "User" };
        _other = new User { Id = Guid.NewGuid(), SteamId = "76561198000001832", SteamDisplayName = "Other" };
        context.AddRange(_user, _other);
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Two_First_Requests_At_Once_Open_One_Row()
    {
        await using var services = Services();
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => EnsureAsync(services)));

        Assert.Equal(1, await CountAsync());
    }

    /// <summary>The same race, forced: the row appears between the look and the insert.</summary>
    [Fact]
    public async Task Losing_The_Race_Is_Not_An_Error()
    {
        var winner = new MarketplaceAccount { UserId = _user.Id };
        var race = new BeforeFirstSave(() => SaveAsync(winner));
        await using var services = Services(race);

        await EnsureAsync(services);

        Assert.True(race.Ran);
        await using var ctx = CreateContext();
        Assert.Equal(winner.PublicId, (await ctx.Set<MarketplaceAccount>().SingleAsync()).PublicId);
    }

    /// <summary>A collision on the public id is not a lost race: hiding it would leave the user without a row.</summary>
    [Fact]
    public async Task Another_Unique_Violation_Is_Not_Swallowed()
    {
        var taken = await SaveAsync(new MarketplaceAccount { UserId = _other.Id });
        await using var services = Services(new BeforeFirstSave(ctx =>
        {
            ctx.ChangeTracker.Entries<MarketplaceAccount>().Single().Entity.PublicId = taken.PublicId;
            return Task.CompletedTask;
        }));

        await Assert.ThrowsAsync<DbUpdateException>(() => EnsureAsync(services));
    }

    [Fact]
    public async Task A_Missing_Row_Counts_The_Users_Own_Completed_Sales()
    {
        await SaveAsync(Sale(_user.Id, TransactionStatus.COMPLETED));
        await SaveAsync(Sale(_user.Id, TransactionStatus.COMPLETED));
        await SaveAsync(Sale(_user.Id, TransactionStatus.CANCELLED_SELLER));
        await SaveAsync(Sale(_other.Id, TransactionStatus.COMPLETED));
        await using var services = Services();

        await EnsureAsync(services);

        await using var ctx = CreateContext();
        Assert.Equal(2, (await ctx.Set<MarketplaceAccount>().SingleAsync()).CompletedSaleCount);
    }

    [Fact]
    public async Task An_Existing_Row_Is_Left_Alone()
    {
        var existing = await SaveAsync(new MarketplaceAccount { UserId = _user.Id, IsSelling = false, CompletedSaleCount = 9 });
        await using var services = Services();

        await EnsureAsync(services);

        await using var ctx = CreateContext();
        var row = await ctx.Set<MarketplaceAccount>().SingleAsync();
        Assert.Equal((existing.PublicId, false, 9), (row.PublicId, row.IsSelling, row.CompletedSaleCount));
    }

    /// <summary>The caller's own unsaved work is neither saved nor lost.</summary>
    [Fact]
    public async Task The_Callers_Pending_Changes_Are_Untouched()
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        var user = await db.Set<User>().SingleAsync(u => u.Id == _user.Id);
        user.SteamDisplayName = "Changed";

        await scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>().EnsureAsync(_user.Id, default);

        Assert.Equal(EntityState.Modified, db.Entry(user).State);
        Assert.Equal(1, await db.Set<MarketplaceAccount>().CountAsync(a => a.UserId == _user.Id));
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await using var ctx = CreateContext();
        Assert.Equal("Changed", (await ctx.Set<User>().SingleAsync(u => u.Id == _user.Id)).SteamDisplayName);
    }

    [Fact]
    public async Task A_New_Users_Row_Waits_For_The_Callers_Save()
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        scope.ServiceProvider.GetRequiredService<IMarketplaceAccountProvisioner>().StageForNewUser(_user.Id);

        Assert.Equal(0, await CountAsync());
        await db.SaveChangesAsync();
        Assert.Equal(1, await CountAsync());
    }

    // ---------------- helpers ----------------

    private ServiceProvider Services(IInterceptor? interceptor = null)
    {
        var services = new ServiceCollection();
        services.AddMarketplaceModule();
        services.AddDbContext<AppDbContext>(o =>
        {
            o.UseSqlServer(ConnectionString);
            if (interceptor is not null)
                o.AddInterceptors(interceptor);
        });
        return services.BuildServiceProvider(validateScopes: true);
    }

    private async Task EnsureAsync(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>().EnsureAsync(_user.Id, default);
    }

    private async Task<int> CountAsync()
    {
        await using var ctx = CreateContext();
        return await ctx.Set<MarketplaceAccount>().CountAsync(a => a.UserId == _user.Id);
    }

    private async Task<T> SaveAsync<T>(T entity) where T : class
    {
        await using var ctx = CreateContext();
        ctx.Add(entity);
        await ctx.SaveChangesAsync();
        return entity;
    }

    private static Transaction Sale(Guid sellerId, TransactionStatus status)
    {
        var now = DateTime.UtcNow;
        return new Transaction
        {
            Id = Guid.NewGuid(),
            Status = status,
            SellerId = sellerId,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = "76561198000001839",
            ItemAssetId = "1",
            ItemClassId = "2",
            ItemName = "AK-47 | Redline",
            StablecoinType = StablecoinType.USDT,
            Price = 50m,
            CommissionRate = 0.02m,
            CommissionAmount = 1m,
            TotalAmount = 51m,
            SellerPayoutAddress = "TXqH2JBkDgGWyCFg4GZzg8eUjG5JMZ7hPL",
            PaymentTimeoutMinutes = 60,
            CompletedAt = status == TransactionStatus.COMPLETED ? now : null,
            CancelledAt = status == TransactionStatus.COMPLETED ? null : now,
            CancelledBy = status == TransactionStatus.COMPLETED ? null : CancelledByType.SELLER,
            CancelReason = status == TransactionStatus.COMPLETED ? null : "test",
        };
    }

    private sealed class BeforeFirstSave(Func<DbContext, Task> action) : SaveChangesInterceptor
    {
        public BeforeFirstSave(Func<Task> action) : this(_ => action()) { }

        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Ran)
            {
                Ran = true;
                await action(eventData.Context!);
            }
            return result;
        }
    }
}
