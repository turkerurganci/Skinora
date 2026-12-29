using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Moq;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Auth.Application.SteamAuthentication;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Notifications.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T182 — <c>T182_MarketplaceCore</c> geçişinin dolu veritabanında provası
/// (06 §9.12 adım 3) ve yeni kullanıcının pazar yeri satırı (05 §12.2 satır 28).
/// </summary>
public class MarketplaceCoreMigrationRehearsalTests : PaymentOutcomeScenario
{
    private static readonly string[] _tables =
        ["Users", "Transactions", "BlockchainTransactions", "Notifications", "SystemSettings"];

    private static readonly string[] _marketplaceTables =
    [
        "MarketplaceAccounts", "MarketplaceListingNetworks", "MarketplaceListings", "MarketplaceNetworkStates",
        "MarketplaceOrders", "MarketplaceProducts", "MarketplaceReviews", "MarketplaceSellerFaults",
    ];

    [Fact]
    public async Task Up_Down_Up_Keeps_Every_Row_And_Opens_A_Row_For_Every_User()
    {
        // Satıcı: 3 tamamlanan satış, 1 süren, 1 silinmiş; Alıcı: 3 alım, 1 satış.
        for (var i = 0; i < 3; i++)
            await SeedAwaitingPaymentAsync(status: TransactionStatus.COMPLETED, customise: Complete);
        await PayAsync(await SeedAwaitingPaymentAsync(), Expected);
        await SeedAwaitingPaymentAsync(status: TransactionStatus.COMPLETED, customise: t =>
        {
            Complete(t);
            t.IsDeleted = true;
            t.DeletedAt = Start.UtcDateTime;
        });
        await SeedAwaitingPaymentAsync(status: TransactionStatus.COMPLETED, customise: t =>
        {
            Complete(t);
            (t.SellerId, t.BuyerId, t.TargetBuyerSteamId) = (Buyer.Id, Seller.Id, Seller.SteamId);
        });
        var deleted = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "ANON_182",
            SteamDisplayName = "Deleted User",
            IsDeleted = true,
            DeletedAt = Start.UtcDateTime,
        };
        await SaveAsync(deleted);
        await SaveAsync(NewNotification(null));

        await MigrateAsync(BeforeT182());
        var columns = await ColumnsAsync();
        Assert.DoesNotContain("MarketplaceOrderId", columns["Notifications"]);
        var before = await SnapshotAsync(columns);
        Assert.Empty(await MarketplaceTablesAsync());

        for (var round = 0; round < 2; round++)
        {
            await MigrateAsync(null);
            Assert.Equal(before, await SnapshotAsync(columns));
            Assert.Equal(_marketplaceTables, await MarketplaceTablesAsync());
            await AssertAccountsAsync(deleted.Id);

            await MigrateAsync(BeforeT182());
            Assert.Empty(await MarketplaceTablesAsync());
            Assert.Equal(columns.SelectMany(c => c.Value), (await ColumnsAsync()).SelectMany(c => c.Value));
            Assert.Equal(before, await SnapshotAsync(columns));
        }
        await MigrateAsync(null);
        await AssertAccountsAsync(deleted.Id);
    }

    /// <summary>
    /// Öteki şema testleri tabloları EF modelinden kurar. Bu test geçişin kurduğu
    /// veritabanını modelin kurduğuyla karşılaştırır: geçiş dosyasında eksik kalan
    /// ya da değişen CHECK ve indeks burada görünür.
    /// </summary>
    [Fact]
    public async Task The_Migration_Builds_The_Same_Checks_And_Indexes_As_The_Model()
    {
        var migrated = await RulesAsync(ConnectionString);

        var modelDatabase = new SqlConnectionStringBuilder(ConnectionString);
        modelDatabase.InitialCatalog += "_M";
        await using var model = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(modelDatabase.ConnectionString).Options);
        try
        {
            await model.Database.EnsureCreatedAsync();
            var expected = await RulesAsync(modelDatabase.ConnectionString);

            Assert.Equal(20, expected.Count(r => r.StartsWith("CHECK ", StringComparison.Ordinal)));
            Assert.Equal(12, expected.Count(r => r.StartsWith("UNIQUE ", StringComparison.Ordinal)));
            Assert.Equal(expected, migrated);
        }
        finally
        {
            await model.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>Yeniden kurulamayan her kayıt türü tek başına geri almayı durdurur.</summary>
    [Theory]
    [InlineData("listing")]
    [InlineData("order")]
    [InlineData("review")]
    [InlineData("fault")]
    [InlineData("notification")]
    public async Task Down_Stops_And_Drops_Nothing_When_Marketplace_Records_Exist(string kind)
    {
        await SeedMarketplaceAsync(kind);
        await using var check = CreateContext();

        var refused = await Assert.ThrowsAsync<SqlException>(() => MigrateAsync(BeforeT182()));

        Assert.Equal(50182, refused.Number);
        Assert.Empty(await check.Database.GetPendingMigrationsAsync());
        Assert.Equal(_marketplaceTables, await MarketplaceTablesAsync());
    }

    [Fact]
    public async Task A_New_User_And_The_Marketplace_Row_Are_One_Save()
    {
        var saves = new SaveCounter();
        await using var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(ConnectionString).AddInterceptors(saves).Options);
        var service = new UserProvisioningService(
            ctx, new MarketplaceAccounts(ctx, Mock.Of<IServiceScopeFactory>()));

        var created = await service.UpsertFromSteamLoginAsync("76561198000001829", null, "tr", default);
        await service.UpsertFromSteamLoginAsync("76561198000001829", null, "tr", default);

        Assert.Equal(1, saves.Count);
        await using var read = CreateContext();
        var account = await read.Set<MarketplaceAccount>().SingleAsync(a => a.UserId == created.User.Id);
        Assert.NotEqual(created.User.Id, account.PublicId);
        Assert.Equal(0, account.CompletedSaleCount);
    }

    /// <summary>Port bağlanmadan (mevcut testlerdeki kurucu) kullanıcı bugünkü gibi açılır.</summary>
    [Fact]
    public async Task Without_The_Port_Only_The_User_Is_Written()
    {
        await using var ctx = CreateContext();
        var created = await new UserProvisioningService(ctx)
            .UpsertFromSteamLoginAsync("76561198000001829", null, "tr", default);

        Assert.True(created.IsNewUser);
        Assert.False(await ctx.Set<MarketplaceAccount>().AnyAsync(a => a.UserId == created.User.Id));
    }

    // ---------------- helpers ----------------

    private static void Complete(Transaction transaction)
    {
        transaction.PaymentReceivedAt = Start.UtcDateTime;
        transaction.ItemDeliveredAt = Start.UtcDateTime;
        transaction.CompletedAt = Start.UtcDateTime;
    }

    private Notification NewNotification(Guid? orderId) => new()
    {
        Id = Guid.NewGuid(),
        UserId = Seller.Id,
        Type = NotificationType.TRANSACTION_COMPLETED,
        Title = "t",
        Body = "b",
        MarketplaceOrderId = orderId,
    };

    /// <summary>İstenen türden bir satır ve onun zorunlu kıldıkları; başka türden satır bırakmaz.</summary>
    private async Task SeedMarketplaceAsync(string kind)
    {
        if (kind == "notification")
        {
            await SaveAsync(NewNotification(Guid.NewGuid()));
            return;
        }
        if (kind == "review")
        {
            await SaveAsync(new MarketplaceReview
            {
                Id = Guid.NewGuid(),
                SellerId = Seller.Id,
                Reasons = MarketplaceReviewReason.HIGH_VOLUME,
                Status = MarketplaceReviewStatus.PENDING,
            });
            return;
        }

        var product = new MarketplaceProduct { Id = Guid.NewGuid(), MarketHashName = "x", Slug = "x" };
        await SaveAsync(product);
        var listing = new MarketplaceListing
        {
            SellerId = Seller.Id,
            ProductId = product.Id,
            Status = MarketplaceListingStatus.IN_REVIEW,
            Price = 1m,
            ItemAssetId = "1",
            ItemClassId = "2",
            ItemCertificate = "00",
            ItemTraceKey = "t",
        };
        await SaveAsync(listing);
        if (kind == "listing") return;

        var order = new MarketplaceOrder
        {
            Number = 1,
            ListingId = listing.Id,
            SellerId = Seller.Id,
            BuyerId = Buyer.Id,
            ItemAssetId = "1",
            ClientRequestId = Guid.NewGuid(),
            Status = MarketplaceOrderStatus.CLOSED,
            CloseReason = MarketplaceOrderCloseReason.SELLER_REJECTED,
            ClosedAt = Start.UtcDateTime,
            Price = 1m,
            TotalAmount = 1m,
            ApprovalDeadline = Start.UtcDateTime,
        };
        await SaveAsync(order);
        if (kind == "fault")
        {
            await SaveAsync(new MarketplaceSellerFault
            {
                Id = Guid.NewGuid(),
                SellerId = Seller.Id,
                BuyerId = Buyer.Id,
                OrderId = order.Id,
                Kind = MarketplaceSellerFaultKind.ORDER_REJECTED,
                OccurredAt = Start.UtcDateTime,
            });
        }
        // Yalnız aranan tür kalsın: denetimin her dalı ayrı sınansın.
        await using var ctx = CreateContext();
        await ctx.Database.ExecuteSqlRawAsync(
            "ALTER TABLE MarketplaceSellerFaults NOCHECK CONSTRAINT ALL; ALTER TABLE MarketplaceOrders NOCHECK CONSTRAINT ALL; " +
            "ALTER TABLE MarketplaceReviews NOCHECK CONSTRAINT ALL; DELETE FROM MarketplaceListings");
        if (kind == "fault")
            await ctx.Database.ExecuteSqlRawAsync("DELETE FROM MarketplaceOrders");
    }

    private async Task AssertAccountsAsync(Guid deletedUserId)
    {
        await using var ctx = CreateContext();
        var users = await ctx.Set<User>().IgnoreQueryFilters().Select(u => u.Id).ToListAsync();
        var accounts = await ctx.Set<MarketplaceAccount>().ToDictionaryAsync(a => a.UserId);

        Assert.Equal(users.Order(), accounts.Keys.Order());
        Assert.Contains(deletedUserId, accounts.Keys);
        Assert.Equal(3, accounts[Seller.Id].CompletedSaleCount);
        Assert.Equal(1, accounts[Buyer.Id].CompletedSaleCount);
        Assert.Equal(0, accounts[Admin.Id].CompletedSaleCount);
        Assert.Equal(users.Count, accounts.Values.Select(a => a.PublicId).Distinct().Count());
        Assert.All(accounts.Values, a =>
        {
            Assert.NotEqual(a.UserId, a.PublicId);
            // NEWID() rastgeledir (sürüm 4); NEWSEQUENTIALID() olsaydı sürüm tutmazdı.
            Assert.Equal('4', a.PublicId.ToString()[14]);
            Assert.True(a.IsSelling);
            Assert.Equal(TradeEligibilitySnapshot.UNKNOWN, a.TradeEligibility);
        });
        Assert.Equal(2, await ctx.Set<MarketplaceNetworkState>().CountAsync());
    }

    /// <summary>
    /// Pazar yeri tablolarının CHECK metinleri ve birincil anahtar dışındaki indeksleri
    /// (kolon sırası, tekillik, süzgeç), SQL Server'ın sakladığı biçimde.
    /// </summary>
    private static async Task<List<string>> RulesAsync(string connectionString)
    {
        await using var ctx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(connectionString).Options);
        var rules = await ctx.Database.SqlQueryRaw<string>(
            """
            SELECT CONCAT('CHECK ', OBJECT_NAME(c.parent_object_id), '.', c.[name], ': ', c.[definition],
                CASE WHEN c.is_disabled = 1 OR c.is_not_trusted = 1 THEN ' (not enforced)' END) AS [Value]
            FROM sys.check_constraints c
            WHERE OBJECT_NAME(c.parent_object_id) LIKE 'Marketplace%'
            UNION ALL
            SELECT CONCAT(CASE WHEN i.is_unique = 1 THEN 'UNIQUE ' ELSE 'INDEX ' END,
                OBJECT_NAME(i.object_id), '.', i.[name], ': (',
                (SELECT STRING_AGG(CONCAT(COL_NAME(k.object_id, k.column_id),
                        CASE WHEN k.is_descending_key = 1 THEN ' DESC' END,
                        CASE WHEN k.is_included_column = 1 THEN ' INCLUDED' END), ', ')
                    WITHIN GROUP (ORDER BY k.index_column_id)
                 FROM sys.index_columns k WHERE k.object_id = i.object_id AND k.index_id = i.index_id),
                ') ', i.filter_definition, CASE WHEN i.is_disabled = 1 THEN ' (disabled)' END) AS [Value]
            FROM sys.indexes i
            WHERE i.is_primary_key = 0 AND i.[type] > 0 AND OBJECT_NAME(i.object_id) LIKE 'Marketplace%'
            """).ToListAsync();
        return [.. rules.Order(StringComparer.Ordinal)];
    }

    private Task<List<string>> MarketplaceTablesAsync() =>
        ListAsync("SELECT [name] AS [Value] FROM sys.tables WHERE [name] LIKE 'Marketplace%'");

    private async Task SaveAsync(object entity)
    {
        await using var ctx = CreateContext();
        ctx.Add(entity);
        await ctx.SaveChangesAsync();
    }

    private string BeforeT182()
    {
        using var ctx = CreateContext();
        var all = ctx.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith("_T182_MarketplaceCore", StringComparison.Ordinal));
        Assert.True(index > 0, "T182 migration not found in the assembly.");
        return all[index - 1];
    }

    private async Task MigrateAsync(string? target)
    {
        await using var ctx = CreateContext();
        await ctx.GetService<IMigrator>().MigrateAsync(target);
    }

    private async Task<List<string>> ListAsync(string sql)
    {
        await using var ctx = CreateContext();
        return [.. (await ctx.Database.SqlQueryRaw<string>(sql).ToListAsync()).Order(StringComparer.Ordinal)];
    }

    private async Task<Dictionary<string, List<string>>> ColumnsAsync()
    {
        var columns = new Dictionary<string, List<string>>();
        foreach (var table in _tables)
        {
            columns[table] = await ListAsync(
                $"SELECT [name] AS [Value] FROM sys.columns WHERE object_id = OBJECT_ID('{table}') AND [name] <> 'RowVersion'");
        }
        return columns;
    }

    /// <summary>Verilen kolonların bütün satırlardaki değerleri; T182'nin kendi ayarları hariç.</summary>
    private async Task<List<string>> SnapshotAsync(Dictionary<string, List<string>> columns)
    {
        var snapshot = new List<string>();
        foreach (var (table, names) in columns)
        {
            var list = string.Join(", ", names.Select(n => $"[{n}]"));
            var filter = table == "SystemSettings" ? "WHERE [Category] <> 'Marketplace'" : "";
            snapshot.AddRange(await ListAsync(
                $"SELECT (SELECT {list} FROM [{table}] {filter} ORDER BY [Id] FOR JSON PATH, INCLUDE_NULL_VALUES) AS [Value]"));
        }
        Assert.All(snapshot, s => Assert.StartsWith("[{", s, StringComparison.Ordinal));
        return snapshot;
    }

    private sealed class SaveCounter : SaveChangesInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
