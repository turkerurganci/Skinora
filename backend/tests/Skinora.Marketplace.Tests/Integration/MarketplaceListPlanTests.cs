using System.Diagnostics;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using Xunit.Abstractions;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T189 (7) — the list over 10,000 listings: how long it takes (written to the
/// test output, copied into the report) and that a name search does not read the
/// whole listing table (05 §12.11).
/// </summary>
public class MarketplaceListPlanTests(ITestOutputHelper output) : MarketplaceBrowseTestBase
{
    private const int Sellers = 500;
    private const int Products = 1500;
    private const int Listings = 10_000;
    // Slow to save (a wide row); the report was measured with 10,000 and showed the same plan.
    private const int Transactions = 2_000;

    protected override async Task SeedAsync(AppDbContext context)
    {
        await MarketplaceSeed.OpenAsync(context);
        context.ChangeTracker.AutoDetectChangesEnabled = false;

        var random = new Random(189);
        var sellers = new List<User>();
        for (var i = 0; i < Sellers; i++)
        {
            var seller = new User
            {
                Id = Guid.NewGuid(),
                SteamId = $"7656119811{i:D7}",
                SteamDisplayName = $"Seller {i}",
                MobileAuthenticatorVerified = i % 20 != 0,
                CompletedTransactionCount = i % 60,
                SuccessfulTransactionRate = i % 4 == 0 ? null : 0.9m + i % 10 / 100m,
            };
            sellers.Add(seller);
            context.AddRange(
                seller,
                new MarketplaceAccount
                {
                    UserId = seller.Id,
                    TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE,
                    IsSelling = i % 10 != 0,
                    ApprovalSampleCount = i % 8,
                    AverageApprovalSeconds = i % 8 < 3 ? null : 60 * (i % 40),
                },
                MarketplaceSeed.Address(seller.Id, BlockchainNetwork.ETHEREUM, MarketplaceSeed.EthereumAddress));
        }

        string[] weapons = ["AK-47", "AWP", "M4A1-S", "Glock-18", "Karambit"];
        string[] exteriors = ["Factory New", "Minimal Wear", "Field-Tested", "Well-Worn", "Battle-Scarred"];
        var products = new List<MarketplaceProduct>();
        for (var i = 0; i < Products; i++)
        {
            var weapon = weapons[i % weapons.Length];
            products.Add(MarketplaceSeed.Product($"{weapon} | Skin{i / 25:D3} ({exteriors[i / 5 % 5]})", p =>
                (p.Slug, p.Weapon, p.Category, p.Exterior) = ($"p-{i}", weapon,
                    (MarketplaceProductCategory)(i % weapons.Length), (MarketplaceItemExterior)(i / 5 % 5))));
        }
        context.AddRange(products);
        await context.SaveChangesAsync();

        await SaveInPartsAsync(Listings, _ => MarketplaceSeed.Listing(
            sellers[random.Next(Sellers)], products[random.Next(Products)], random.Next(1000, 290000) / 100m,
            l => l.WearValue = random.Next(0, 10000) / 10000m));
        await SaveInPartsAsync(Transactions, i => MarketplaceSeed.Sale(
            sellers[random.Next(Sellers)].Id,
            i % 20 == 0 ? TransactionStatus.SELLER_CONFIRMED : TransactionStatus.COMPLETED,
            i % 2 == 0 ? TransactionChannel.MARKETPLACE : TransactionChannel.P2P));

        async Task SaveInPartsAsync(int count, Func<int, object> create)
        {
            foreach (var part in Enumerable.Range(0, count).Chunk(500))
            {
                context.ChangeTracker.Clear();
                context.AddRange(part.Select(create));
                await context.SaveChangesAsync();
            }
        }

        // Saving stamped every CreatedAt with the clock; one seller in ten stays a new account.
        await context.Set<User>().Where(u => u.CompletedTransactionCount % 10 != 0)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.CreatedAt, DateTime.UtcNow.AddDays(-400)));
        foreach (var table in new[] { "MarketplaceListings", "MarketplaceListingNetworks", "MarketplaceProducts", "MarketplaceAccounts", "Users", "Transactions", "UserWalletAddresses" })
#pragma warning disable EF1002 // Fixed table names.
            await context.Database.ExecuteSqlRawAsync($"UPDATE STATISTICS [{table}] WITH FULLSCAN");
#pragma warning restore EF1002
    }

    [Fact]
    public async Task Ten_Thousand_Listings()
    {
        await MeasureAsync("no filter", b => ListAsync(b, new()));
        await MeasureAsync("no filter, newest first", b => ListAsync(b, new() { SortBy = "publishedAt", SortOrder = "desc" }));
        await MeasureAsync("no filter, page 50", b => ListAsync(b, new() { Page = "50" }));
        await MeasureAsync("all filters", b => ListAsync(b, new()
        {
            Category = "RIFLE",
            Exterior = "FIELD_TESTED,MINIMAL_WEAR",
            PriceMax = "2000",
            WearMax = "0.9",
            MinReputation = "4.5",
            MaxApprovalMinutes = "30",
            Network = "ETHEREUM",
        }));
        await MeasureAsync("search, no match", b => ListAsync(b, new() { Q = "nothing" }));
        await MeasureAsync("search, weapon (300 products)", b => ListAsync(b, new() { Q = "AK-47" }));
        await MeasureAsync("product page", b => b.GetProductAsync("p-7", new(OfferSort.Price, new(1, 20)), null, default)!);

        var publicId = await Context.Set<MarketplaceAccount>().Where(a => a.IsSelling).Select(a => a.PublicId).FirstAsync();
        await MeasureAsync("seller page", b => b.GetSellerAsync(publicId, new(1, 20), null, default)!);

        // Last, so that its plans are the newest: one skin of one weapon.
        var found = await MeasureAsync("search, one skin", b => ListAsync(b, new() { Q = "AK-47 Skin031" }));
        Assert.Equal(5, found!.TotalCount);

        var plans = await PlansAsync(2);
        foreach (var plan in plans)
        {
            var reads = Reads(plan);
            output.WriteLine(string.Join(Environment.NewLine, reads.Select(r => $"  {r.Operator} {r.Table}.{r.Index}")) + Environment.NewLine);
            Assert.Contains(reads, r => r.Table == "MarketplaceProducts");
            Assert.Contains(reads, r => r.Table == "MarketplaceListings");
            Assert.DoesNotContain(reads, r => r.Table == "MarketplaceListings" && r.Operator.Contains("Scan", StringComparison.Ordinal));
        }
    }


    private static async Task<MarketProductListDto> ListAsync(MarketplaceBrowseService browse, ProductListRequest request)
    {
        Assert.True(ProductListQuery.TryParse(request, out var query, out _));
        return await browse.ListProductsAsync(query, default);
    }

    /// <summary>The first run includes compiling the query; the other nine give the middle and the longest.</summary>
    private async Task<T> MeasureAsync<T>(string name, Func<MarketplaceBrowseService, Task<T>> read)
    {
        var times = new List<double>();
        T result = default!;
        for (var i = 0; i < 10; i++)
        {
            var watch = Stopwatch.StartNew();
            result = await ReadAsync(read);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        var warm = times.Skip(1).Order().ToList();
        output.WriteLine($"{name}: first {times[0]:F0} ms, median {warm[4]:F0} ms, longest {warm[^1]:F0} ms");
        return result;
    }

    /// <summary>The newest cached plans of this database's grouped queries.</summary>
    private async Task<List<XDocument>> PlansAsync(int count)
    {
        // The plan cache is shared with every other database of the server.
        Context.Database.SetCommandTimeout(120);
        var plans = await Context.Database.SqlQueryRaw<string>(
            $"""
            SELECT TOP ({count}) CAST(plan_.query_plan AS nvarchar(max)) AS [Value]
            FROM (SELECT TOP (200) * FROM sys.dm_exec_query_stats
                  WHERE last_execution_time > DATEADD(minute, -1, GETDATE())
                  ORDER BY last_execution_time DESC) stats
            CROSS APPLY sys.dm_exec_sql_text(stats.sql_handle) text_
            CROSS APPLY sys.dm_exec_query_plan(stats.plan_handle) plan_
            CROSS APPLY sys.dm_exec_plan_attributes(stats.plan_handle) attribute_
            WHERE attribute_.attribute = 'dbid' AND attribute_.value = DB_ID()
              AND text_.text LIKE '%MarketplaceListings%GROUP BY%' AND text_.text NOT LIKE '%dm_exec%'
            ORDER BY stats.last_execution_time DESC
            """).ToListAsync();
        Assert.Equal(count, plans.Count);
        return plans.Select(p => XDocument.Parse(p)).ToList();
    }

    private static List<(string Operator, string Table, string Index)> Reads(XDocument plan)
    {
        XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
        return plan.Descendants(ns + "RelOp")
            .Select(op => (Op: op, Object: op.Elements().SelectMany(e => e.Elements(ns + "Object")).FirstOrDefault()))
            .Where(x => x.Object is not null)
            .Select(x => (
                (string)x.Op.Attribute("PhysicalOp")! + (x.Op.Elements().Any(e => (string?)e.Attribute("Lookup") == "true") ? " (lookup)" : ""),
                ((string?)x.Object!.Attribute("Table") ?? "").Trim('[', ']'),
                ((string?)x.Object.Attribute("Index") ?? "").Trim('[', ']')))
            .ToList();
    }
}
