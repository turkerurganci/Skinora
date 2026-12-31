using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Users.Domain.Entities;
using static Skinora.Shared.Enums.MarketplaceListingStatus;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T192 (1, 2) — a Steam price that comes after the listing went on sale (02 §24.2, 05 §12.8).</summary>
public class ListingPriceCheckTests : AdministrationTestBase
{
    private const string Second = "27348562892";

    private async Task RunAsync(ServiceProvider? services = null)
    {
        await using var own = services is null ? Administration() : null;
        await AskAsync<IListingPriceCheck, bool>(services ?? own!, async c =>
        {
            await c.RunAsync(default);
            return true;
        });
    }

    private Task<MarketplaceListing> SaveOnSaleAsync(Action<MarketplaceListing>? change = null, string asset = Asset)
    {
        var listing = Listing(asset);
        listing.PublishedAt = Now.AddHours(-1);
        change?.Invoke(listing);
        return SaveAsync(listing);
    }

    private Task<MarketplaceReview> ReviewOfAsync(Guid listingId) => ReadAsync<MarketplaceReview>(r => r.ListingId == listingId);

    /// <summary>Steam says 100: more than twice as much, or less than 40, is looked at. The threshold itself is not.</summary>
    [Theory]
    [InlineData("200", null)]
    [InlineData("200.01", MarketplaceReviewReason.PRICE_ABOVE)]
    [InlineData("40", null)]
    [InlineData("39.99", MarketplaceReviewReason.PRICE_BELOW)]
    [InlineData("100", null)]
    public async Task A_Late_Price_Beyond_A_Threshold_Sends_The_Listing_To_Review(string price, MarketplaceReviewReason? reason)
    {
        var amount = decimal.Parse(price, CultureInfo.InvariantCulture);
        await SetSteamPriceAsync(100m);
        var listing = await SaveOnSaleAsync(l => l.Price = amount);

        await RunAsync();
        await RunAsync();

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal(amount, after.Price);
        if (reason is null)
        {
            Assert.Equal((ACTIVE, amount, listing.ExpiresAt), (after.Status, after.PriceCheckedPrice, after.ExpiresAt));
            Assert.Equal(0, await CountAsync<MarketplaceReview>());
            return;
        }
        Assert.Equal((IN_REVIEW, null), (after.Status, after.ExpiresAt));
        var review = await ReviewOfAsync(listing.Id);
        Assert.Equal((reason.Value, amount, 100m), (review.Reasons, review.PriceAtOpen!.Value, review.SteamPriceAtOpen!.Value));
        var told = Assert.Single(Published<MarketplaceReviewOpenedEvent>());
        Assert.Equal((listing.Id, Redline, reason.Value), (told.ListingId!.Value, told.ItemName, told.Reasons));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(20, 49)] // older than 48 hours: no price to compare with
    public async Task Without_A_Usable_Price_Nothing_Is_Decided(int? steamPrice, int ageHours)
    {
        await SetSteamPriceAsync(steamPrice, TimeSpan.FromHours(ageHours));
        var listing = await SaveOnSaleAsync();

        await RunAsync();

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((ACTIVE, null), (after.Status, after.PriceCheckedPrice));
    }

    [Fact]
    public async Task A_Checked_Price_Is_Checked_Again_Only_After_It_Changes()
    {
        await SetSteamPriceAsync(20m);
        var listing = await SaveOnSaleAsync(l => l.PriceCheckedPrice = 50m);

        await RunAsync();
        Assert.Equal(ACTIVE, (await ReadListingAsync(listing.Id)).Status);

        await ChangeAsync(db => db.Set<MarketplaceListing>().ExecuteUpdateAsync(s => s.SetProperty(l => l.Price, 50.01m)));
        await RunAsync();
        Assert.Equal(IN_REVIEW, (await ReadListingAsync(listing.Id)).Status);
    }

    // ---------------- the listing is no longer what it was ----------------

    public static TheoryData<string, int> OtherStates
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (var state in new[] { "closed", "removed", "expired", "in review", "waits for its removal" })
            {
                data.Add(state, 20);
                data.Add(state, 50);
            }
            return data;
        }
    }

    /// <summary>None of these is touched, and no review opens for it.</summary>
    [Theory]
    [MemberData(nameof(OtherStates))]
    public async Task A_Listing_That_Is_Not_On_Sale_Is_Left_Alone(string state, int steamPrice)
    {
        // 20 would open a review, 50 would note the price as compared: neither is for this listing.
        await SetSteamPriceAsync(steamPrice);
        Guid id;
        switch (state)
        {
            case "closed": id = (await SaveClosedAsync(MarketplaceListingCloseReason.SOLD)).Id; break;
            case "removed": id = (await SaveClosedAsync(MarketplaceListingCloseReason.ADMIN_REMOVED)).Id; break;
            case "expired": id = (await SaveOverdueAsync()).Id; break;
            case "in review": id = (await SaveInReviewAsync()).Listing.Id; break;
            default:
                id = (await SaveReservedAsync()).Listing.Id;
                await using (var services = Administration()) await RemoveAsync(services, Admin, id);
                break;
        }
        var reviews = await CountAsync<MarketplaceReview>();
        var before = await ReadListingAsync(id);

        await RunAsync();

        var after = await ReadListingAsync(id);
        Assert.Equal(
            (before.Status, before.CloseReason, before.PendingCloseReason, before.PriceCheckedPrice, before.UpdatedAt),
            (after.Status, after.CloseReason, after.PendingCloseReason, after.PriceCheckedPrice, after.UpdatedAt));
        Assert.Equal(reviews, await CountAsync<MarketplaceReview>());
    }

    /// <summary>Its order goes on; the review waits for the end of it (05 §12.3.1).</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(50)]
    public async Task A_Reserved_Listing_Keeps_Its_Order(int steamPrice)
    {
        await SetSteamPriceAsync(steamPrice);
        var (listing, order) = await SaveReservedAsync();

        await RunAsync();
        await RunAsync();

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((RESERVED, order.Id, null), (after.Status, after.ActiveOrderId, after.PendingCloseReason));
        Assert.Equal(steamPrice == 20 ? null : 50m, after.PriceCheckedPrice);
        Assert.Equal(steamPrice == 20 ? 1 : 0, await CountAsync<MarketplaceReview>());
        if (steamPrice != 20) return;

        // A new Steam price that would pass does not answer for the admin.
        await SetSteamPriceAsync(50m);
        await RunAsync();
        Assert.Null((await ReadListingAsync(listing.Id)).PriceCheckedPrice);
        Assert.Equal(MarketplaceReviewStatus.PENDING, (await ReviewOfAsync(listing.Id)).Status);
    }

    /// <summary>Something happens between finding the listing and locking it: the answer is about what is there now.</summary>
    [Theory]
    [InlineData("removed", 20)]
    [InlineData("removed", 50)]
    [InlineData("expired", 20)]
    [InlineData("expired", 50)]
    [InlineData("cheaper", 20)]
    [InlineData("reserved", 20)]
    public async Task What_Changes_Before_The_Lock_Is_Seen(string change, int steamPrice)
    {
        await SetSteamPriceAsync(steamPrice);
        var listing = await SaveOnSaleAsync();
        await using var plain = Administration();
        await using var services = Administration(new BeforeSql("[LockedAt] = @", async () =>
        {
            switch (change)
            {
                case "removed":
                    await TransitionAsync(plain, l => l.RemoveBySellerAsync(Seller.Id, listing.Id, Now, default));
                    break;
                case "expired":
                    Clock.Advance(TimeSpan.FromDays(30));
                    await SetSteamPriceAsync(steamPrice, -TimeSpan.FromDays(30));
                    break;
                case "cheaper":
                    await TransitionAsync(plain, l => l.ChangePriceAsync(Seller.Id, listing.Id, 50m, 30m, null, Now, default));
                    break;
                default:
                    var order = await SaveAsync(Order(listing));
                    await TransitionAsync(plain, l => l.ReserveAsync(listing.Id, order.Id, 50m, Now, default));
                    break;
            }
        }, times: 1));

        await RunAsync(services);

        var after = await ReadListingAsync(listing.Id);
        switch (change)
        {
            case "removed":
                Assert.Equal((MarketplaceListingCloseReason.SELLER_REMOVED, null), (after.CloseReason, after.PriceCheckedPrice));
                Assert.Equal(0, await CountAsync<MarketplaceReview>());
                break;
            case "expired":
                Assert.Equal((ACTIVE, null), (after.Status, after.PriceCheckedPrice));
                Assert.Equal(0, await CountAsync<MarketplaceReview>());
                break;
            case "cheaper":
                // 30 passes; 50 would not have. The result is noted for 30, never for 50.
                Assert.Equal((ACTIVE, 30m, 30m), (after.Status, after.Price, after.PriceCheckedPrice));
                Assert.Equal(0, await CountAsync<MarketplaceReview>());
                break;
            default:
                Assert.Equal(RESERVED, after.Status);
                Assert.Equal(50m, (await ReviewOfAsync(listing.Id)).PriceAtOpen);
                break;
        }
    }

    /// <summary>The seller changes the price while the check of the old one is being written.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(50)]
    public async Task A_Result_For_The_Old_Price_Never_Meets_The_New_One(int steamPrice)
    {
        await SetSteamPriceAsync(steamPrice);
        var listing = await SaveOnSaleAsync();
        await using var plain = Administration();
        Task<bool>? changed = null;
        await using var services = Administration(new BeforeSql(
            steamPrice == 20 ? "[Status] = N'IN_REVIEW'" : "[PriceCheckedPrice] = @", () =>
            {
                changed = TransitionAsync(plain, l => l.ChangePriceAsync(Seller.Id, listing.Id, 50m, 45m, null, Now, default));
                return GiveWayToAsync(changed);
            }, times: 1));

        await RunAsync(services);

        // In review the price does not change; on sale the new price waits for its own check.
        Assert.Equal(steamPrice != 20, await changed!);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal(
            steamPrice == 20 ? (IN_REVIEW, 50m, null) : (ACTIVE, 45m, (decimal?)null),
            (after.Status, after.Price, after.PriceCheckedPrice));
    }

    // ---------------- errors ----------------

    /// <summary>One seller's listing fails: the others are checked, and it does not come first next time.</summary>
    [Fact]
    public async Task One_Listings_Error_Stops_Neither_The_Others_Nor_The_Run()
    {
        await SetSteamPriceAsync(20m);
        var broken = await SaveOnSaleAsync(l => l.PublishedAt = Now.AddHours(-5));
        User other = null!;
        await ChangeAsync(async db => other = await MarketplaceSeed.SellerAsync(db));
        var fine = await SaveOnSaleAsync(l => l.SellerId = other.Id, Second);
        var log = new CapturedLog();
        var fails = new BeforeSql("[LockedAt] = @", () => throw new InvalidOperationException($"secret {broken.Id}"), times: 1);
        await using var services = Selling(s => s.AddLogging(l => l.AddProvider(log)), fails);

        await RunAsync(services);

        Assert.Equal((ACTIVE, IN_REVIEW),
            ((await ReadListingAsync(broken.Id)).Status, (await ReadListingAsync(fine.Id)).Status));
        // O7 — the product and the kind of error, nothing of the listing or its seller.
        var line = Assert.Single(log.Lines);
        Assert.Contains(Product.Id.ToString(), line, StringComparison.Ordinal);
        foreach (var secret in new[] { broken.Id.ToString(), Seller.Id.ToString(), Seller.SteamId, Asset, "secret" })
            Assert.DoesNotContain(secret, line, StringComparison.OrdinalIgnoreCase);

        // Set aside for five minutes, then checked like any other.
        await RunAsync(services);
        Assert.Equal(ACTIVE, (await ReadListingAsync(broken.Id)).Status);
        Clock.Advance(ListingPriceCheckMemory.SetAsideFor);
        await RunAsync(services);
        Assert.Equal(IN_REVIEW, (await ReadListingAsync(broken.Id)).Status);
    }

    /// <summary>A seller whose row is held is set aside with all his listings; the others are checked in the same round.</summary>
    [Fact]
    public async Task A_Held_Seller_With_Many_Listings_Does_Not_Stop_The_Others()
    {
        await SetSteamPriceAsync(20m);
        var other = await SaveOtherAsync(l => l.PublishedAt = Now.AddHours(-1));
        var held = new List<Guid>();
        await ChangeAsync(db =>
        {
            // More than one round's worth, all older than the other seller's.
            for (var i = 0; i <= ListingPriceCheck.BatchSize; i++)
            {
                var listing = Listing($"27348570{i:D3}");
                listing.PublishedAt = Now.AddDays(-2).AddMinutes(i);
                held.Add(listing.Id);
                db.Add(listing);
            }
            return Task.CompletedTask;
        });
        var locks = 0;
        await using var services = Administration(
            new ShortWait(ShortWait.AccountLock),
            new BeforeSql(ShortWait.AccountLock, () =>
            {
                locks++;
                return Task.CompletedTask;
            }));
        await using (var holder = CreateContext())
        {
            await using var transaction = await holder.Database.BeginTransactionAsync();
            await holder.Set<MarketplaceAccount>().Where(a => a.UserId == Seller.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.LockedAt, Now));

            await RunAsync(services);

            Assert.Equal((IN_REVIEW, 2), ((await ReadListingAsync(other)).Status, locks));
        }

        // The seller, not one listing of his, is left alone for five minutes.
        await RunAsync(services);
        Assert.Equal((2, 0), (locks, await CountReviewsAsync(held)));
        Clock.Advance(ListingPriceCheckMemory.SetAsideFor);
        await RunAsync(services);
        await RunAsync(services);
        Assert.Equal(held.Count, await CountReviewsAsync(held));
    }

    /// <summary>What a round has no time for waits for the next one: the Steam prices are read in between.</summary>
    [Fact]
    public async Task A_Round_Ends_When_Its_Time_Is_Up()
    {
        await SetSteamPriceAsync(20m);
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++)
            ids.Add((await SaveOnSaleAsync(l => l.PublishedAt = Now.AddHours(i - 9), $"2734858000{i}")).Id);
        var step = ListingPriceCheck.RoundLimit / 2;
        await using var services = Administration(new BeforeSql(ShortWait.AccountLock, () =>
        {
            Clock.Advance(step);
            return Task.CompletedTask;
        }));

        await RunAsync(services);
        Assert.Equal([IN_REVIEW, IN_REVIEW, ACTIVE, ACTIVE], await StatesAsync(ids));

        await RunAsync(services);
        Assert.Equal([IN_REVIEW, IN_REVIEW, IN_REVIEW, IN_REVIEW], await StatesAsync(ids));
    }

    /// <summary>
    /// An error with the listing itself, after the seller's row was locked: his others wait
    /// for the next round only, and the listing alone is set aside.
    /// </summary>
    [Fact]
    public async Task An_Error_With_One_Listing_Does_Not_Set_Its_Seller_Aside()
    {
        await SetSteamPriceAsync(20m);
        var broken = await SaveOnSaleAsync(l => l.PublishedAt = Now.AddHours(-5));
        var next = await SaveOnSaleAsync(l => l.PublishedAt = Now.AddHours(-4), Second);
        await using var services = Administration(new BeforeSql(
            "[Status] = N'IN_REVIEW'", () => throw new InvalidOperationException("this listing"), times: 1));

        await RunAsync(services);
        Assert.Equal([ACTIVE, ACTIVE], await StatesAsync([broken.Id, next.Id]));

        await RunAsync(services);
        Assert.Equal([ACTIVE, IN_REVIEW], await StatesAsync([broken.Id, next.Id]));
        Clock.Advance(ListingPriceCheckMemory.SetAsideFor);
        await RunAsync(services);
        Assert.Equal([IN_REVIEW, IN_REVIEW], await StatesAsync([broken.Id, next.Id]));
    }

    /// <summary>Only failures in a row end the round: one that succeeds starts the count again.</summary>
    [Fact]
    public async Task A_Success_Between_Failures_Keeps_The_Round_Going()
    {
        await SetSteamPriceAsync(20m);
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
            ids.Add(await SaveOtherAsync(l => l.PublishedAt = Now.AddHours(i - 9), $"2734859000{i}"));
        var tried = 0;
        await using var services = Administration(new BeforeSql(ShortWait.AccountLock, () =>
            ++tried is 3 or 6 ? Task.CompletedTask : throw new InvalidOperationException("busy")));

        await RunAsync(services);

        Assert.Equal([ACTIVE, ACTIVE, IN_REVIEW, ACTIVE, ACTIVE, IN_REVIEW], await StatesAsync(ids));
    }

    /// <summary>A listing of a new seller.</summary>
    private async Task<Guid> SaveOtherAsync(Action<MarketplaceListing> change, string asset = Second)
    {
        User other = null!;
        await ChangeAsync(async db => other = await MarketplaceSeed.SellerAsync(db));
        return (await SaveOnSaleAsync(l =>
        {
            l.SellerId = other.Id;
            change(l);
        }, asset)).Id;
    }

    private async Task<List<MarketplaceListingStatus>> StatesAsync(List<Guid> ids)
    {
        var states = new List<MarketplaceListingStatus>();
        foreach (var id in ids) states.Add((await ReadListingAsync(id)).Status);
        return states;
    }

    private async Task<int> CountReviewsAsync(List<Guid> listingIds)
    {
        await using var db = CreateContext();
        return await db.Set<MarketplaceReview>().CountAsync(r => r.ListingId != null && listingIds.Contains(r.ListingId.Value));
    }

    [Fact]
    public async Task When_Everything_Fails_The_Round_Ends_Without_An_Error()
    {
        await SetSteamPriceAsync(20m);
        await ChangeAsync(async db =>
        {
            for (var i = 0; i < 5; i++)
            {
                var listing = Listing($"2734856300{i}");
                listing.SellerId = (await MarketplaceSeed.SellerAsync(db)).Id;
                db.Add(listing);
            }
        });
        var tried = 0;
        await using var services = Administration(new BeforeSql("[LockedAt] = @", () =>
        {
            tried++;
            throw new InvalidOperationException("the database is gone");
        }));

        await RunAsync(services);

        Assert.Equal(ListingPriceCheck.FailuresInARow, tried);
    }

    [Fact]
    public async Task A_List_That_Cannot_Be_Read_Is_No_Error_For_The_Job()
    {
        await using var services = Administration(
            new BeforeSql("FROM [MarketplaceListings]", () => throw new InvalidOperationException("gone")));

        await RunAsync(services);
    }

    private sealed class CapturedLog : ILoggerProvider, ILogger
    {
        public List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) =>
            categoryName.EndsWith(nameof(ListingPriceCheck), StringComparison.Ordinal)
                ? this : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
