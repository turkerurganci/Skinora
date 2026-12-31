using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T190 (8, O2) — the races of publishing itself, forced and over a real SQL Server.
/// Those against P2P and against closing an account are in <see cref="TwoChannelRaceTests"/>.
/// </summary>
public class PublishRaceTests : SellingTestBase
{
    private const string Second = "27348562892";

    /// <summary>
    /// Publishes with <paramref name="first"/>, stopped between its checks and its write
    /// until <paramref name="rival"/> had the time to finish.
    /// </summary>
    private async Task<PublishRowDto> PublishAgainstAsync(Func<Task> rival, string text = "INSERT INTO [MarketplaceListings]")
    {
        await using var services = Selling(null, new BeforeSql(text, () => GiveWayToAsync(rival()), times: 1));
        return await PublishOneAsync(services);
    }

    /// <summary>
    /// Two requests of one seller. The second has passed its first look, which found
    /// nothing in the way, when the first comes to write.
    /// </summary>
    private async Task<(PublishRowDto First, PublishRowDto Second)> PublishBothAsync(string secondAsset, string secondPrice)
    {
        await using var plain = Selling();
        var (second, letGo) = await StartPublishingAsync(plain, secondAsset, secondPrice);
        var first = await PublishAgainstAsync(() =>
        {
            letGo.TrySetResult();
            return second;
        });
        return (first, Row(await second));
    }

    /// <summary>Criterion 7 and 8: the same request twice at the same moment, also with another price.</summary>
    [Fact]
    public async Task One_Item_In_Two_Requests_Is_Listed_Once()
    {
        var (row, refused) = await PublishBothAsync(Asset, "70.00");

        Assert.Equal("PUBLISHED", row.Outcome);
        Assert.Equal(("ITEM_ALREADY_LISTED", row.ListingId), (refused.Reason, refused.ListingId));
        Assert.Equal(50m, Assert.Single(await ListingsAsync()).Price);
    }

    [Fact]
    public async Task Many_Copies_Of_One_Request_List_Each_Item_Once()
    {
        Steam.Items = [Item(Asset), Item(Second)];
        await using var services = Selling();

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => i % 2 == 0
            ? PublishAsync(services, (Asset, "50"), (Second, "60"))
            : PublishAsync(services, (Second, "60"), (Asset, "50"))));

        var rows = answers.SelectMany(a => a.Value!.Results).ToList();
        Assert.Equal(2, rows.Count(r => r.Outcome == "PUBLISHED"));
        Assert.Equal(10, rows.Count(r => r.Reason == "ITEM_ALREADY_LISTED"));
        Assert.Equal([Asset, Second], (await ListingsAsync()).Select(l => l.ItemAssetId).Order());
    }

    [Fact]
    public async Task Two_Requests_Do_Not_Pass_The_Listing_Limit_Together()
    {
        await SetAsync("marketplace.listing_limit", "1");
        Steam.Items = [Item(Asset), Item(Second)];

        var (row, refused) = await PublishBothAsync(Second, "60.00");

        Assert.Equal("PUBLISHED", row.Outcome);
        Assert.Equal("LISTING_LIMIT_REACHED", refused.Reason);
        Assert.Single(await ListingsAsync());
    }

    /// <summary>Two sellers sell a product nobody has sold yet, each stopped before opening its row.</summary>
    [Fact]
    public async Task Two_Sellers_Open_One_Product_And_Both_Sell()
    {
        const string name = "M4A1-S | Printstream (Minimal Wear)";
        await ChangeAsync(db => MakeSellerAsync(db, Buyer));
        Steam.Items = [Item(Asset, name), Item(Second, name)];
        var both = new CountdownEvent(2);
        var ready = new BeforeSql("INSERT INTO [MarketplaceProducts]", async () =>
        {
            both.Signal();
            for (var i = 0; i < 100 && !both.IsSet; i++) await Task.Delay(50);
        }, times: 2);
        await using var services = Selling(null, ready);

        var answers = await Task.WhenAll(
            PublishAsync(services, Request((Asset, "300")), Seller.Id),
            PublishAsync(services, Request((Second, "310")), Buyer.Id));

        Assert.True(both.IsSet);
        Assert.All(answers, a => Assert.Equal("PUBLISHED", Assert.Single(a.Value!.Results).Outcome));
        var product = await ReadAsync<MarketplaceProduct>(p => p.MarketHashName == name);
        Assert.Equal("m4a1-s-printstream-minimal-wear", product.Slug);
        Assert.All(await ListingsAsync(), l => Assert.Equal(product.Id, l.ProductId));
    }

    /// <summary>
    /// The marketplace closes, or an admin suspends the seller, after the last check: the
    /// listing is written, and nobody sees it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_Is_Published_While_The_Door_Closes_Is_Not_Visible(bool closeMarketplace)
    {
        var row = await PublishAgainstAsync(() => closeMarketplace
            ? SetAsync("marketplace.enabled", "false")
            : ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, Now)));

        Assert.Equal("PUBLISHED", row.Outcome);
        Assert.Equal(0, await CountVisibleAsync());
        await using var services = Selling();
        Assert.Equal(
            closeMarketplace ? "MARKETPLACE_CLOSED" : "ACCOUNT_SUSPENDED",
            (await PublishAsync(services, (Asset, "50"))).Refusal?.Code);
    }

    // ---------------- reopening against the end by time ----------------

    /// <summary>
    /// The job has chosen the listing and comes to close it: before the reopening, or
    /// while that has written and not committed. It holds no account lock.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Reopened_Listing_Is_Not_Closed_By_The_Job_That_Was_Late(bool jobFirst)
    {
        var listing = await SaveOverdueAsync();
        await using var plain = Selling();
        Task<bool>? job = null;
        Task ExpireAsync()
        {
            job = Task.Run(async () =>
            {
                await using var scope = plain.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<ListingTransitions>().ExpireAsync(listing.Id, Now, default);
            });
            return GiveWayToAsync(job);
        }
        await using var services = jobFirst
            ? Selling(null, new BeforeSql("SET [m].[LockedAt]", ExpireAsync, times: 1))
            : Selling(null, new BeforeCommit(ExpireAsync));

        var row = await ReopenOneAsync(services, listing.Id);

        Assert.Equal("PUBLISHED", row.Outcome);
        Assert.Equal(jobFirst, await job!);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((MarketplaceListingStatus.ACTIVE, Now.AddDays(30)), (after.Status, after.ExpiresAt));
    }

    [Fact]
    public async Task Two_Requests_Open_One_Listing_Again_Once()
    {
        var listing = await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED);
        await using var services = Selling();

        var rows = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ReopenOneAsync(services, listing.Id)));

        Assert.Single(rows, r => r.Outcome == "PUBLISHED");
        Assert.Equal(4, rows.Count(r => r.Reason == "ITEM_ALREADY_LISTED"));
        Assert.Single(await ListingsAsync());
    }

    private async Task<int> CountVisibleAsync()
    {
        await using var services = Selling();
        await using var scope = services.CreateAsyncScope();
        var terms = await scope.ServiceProvider.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
        return await scope.ServiceProvider.GetRequiredService<IListingPublication>().PublishedListings(terms).CountAsync();
    }

    private sealed class BeforeCommit(Func<Task> action) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}
