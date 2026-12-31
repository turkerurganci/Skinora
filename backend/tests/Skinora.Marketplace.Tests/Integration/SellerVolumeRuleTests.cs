using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using static Skinora.Shared.Enums.TransactionChannel;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T192 (4) — "sold too much in 24 hours" (02 §24.4, 06 §9.10): what is counted, the exact edges, and what it writes.</summary>
public class SellerVolumeRuleTests : AdministrationTestBase
{
    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        await Common.MarketplaceSeed.SetAsync(context, "marketplace.high_volume_order_count", "3");
        await Common.MarketplaceSeed.SetAsync(context, "marketplace.high_volume_amount_usdt", "1000");
    }

    private async Task<bool> AskAsync()
    {
        await using var services = Administration();
        return await AskVolumeRuleAsync(services);
    }

    private Task<MarketplaceAccount> AccountAsync() => ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id);

    /// <summary>Over the count, not on it, whichever channel the sales came from.</summary>
    [Theory]
    [InlineData(3, 0, false)]
    [InlineData(4, 0, true)]
    [InlineData(0, 3, false)]
    [InlineData(0, 4, true)]
    [InlineData(2, 1, false)]
    [InlineData(2, 2, true)]
    public async Task Both_Channels_Count_Together(int p2p, int market, bool isStopped)
    {
        for (var i = 0; i < p2p; i++) await SaveSaleAsync(P2P, Now.AddHours(-1));
        for (var i = 0; i < market; i++) await SaveSaleAsync(MARKETPLACE, Now.AddHours(-1));

        Assert.Equal(isStopped, await AskAsync());
        Assert.Equal(isStopped ? 1 : 0, await CountAsync<MarketplaceReview>());
    }

    [Theory]
    [InlineData("1000", false)]
    [InlineData("1000.01", true)]
    public async Task Exactly_The_Amount_Is_Still_Allowed(string total, bool isStopped)
    {
        await SaveSaleAsync(P2P, Now.AddHours(-1), 400m);
        await SaveSaleAsync(MARKETPLACE, Now.AddHours(-1), decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture) - 400m);

        Assert.Equal(isStopped, await AskAsync());
    }

    [Theory]
    [InlineData(P2P)]
    [InlineData(MARKETPLACE)]
    public async Task The_Window_Is_The_Last_24_Hours_To_The_Second(TransactionChannel channel)
    {
        for (var i = 0; i < 3; i++) await SaveSaleAsync(channel, Now.AddHours(-1));
        var edge = await SaveSaleAsync(channel, Now.AddHours(-24).AddSeconds(-1));
        Assert.False(await AskAsync());

        await ChangeAsync(db => db.Set<Transaction>().Where(t => t.Id == edge.Id).ExecuteUpdateAsync(s => s
            .SetProperty(t => t.CreatedAt, Now.AddHours(-24)).SetProperty(t => t.PaymentReceivedAt, Now.AddHours(-24))));
        Assert.True(await AskAsync());
    }

    /// <summary>The window is the setting, not 24 hours.</summary>
    [Theory]
    [InlineData("36", 30, true)]
    [InlineData("36", 37, false)]
    [InlineData("12", 13, false)]
    public async Task The_Window_Is_As_Long_As_The_Setting_Says(string hours, int soldHoursAgo, bool isStopped)
    {
        await SetAsync("marketplace.high_volume_period_hours", hours);
        for (var i = 0; i < 4; i++) await SaveSaleAsync(P2P, Now.AddHours(-soldHoursAgo));

        Assert.Equal(isStopped, await AskAsync());
    }

    /// <summary>06 §9.10: P2P counts when it is opened, the marketplace only when it is paid.</summary>
    [Fact]
    public async Task What_Was_Not_Paid_Or_Is_Not_The_Sellers_Does_Not_Count()
    {
        for (var i = 0; i < 3; i++) await SaveSaleAsync(MARKETPLACE, Now.AddHours(-1));
        await SaveSaleAsync(MARKETPLACE, Now.AddHours(-1), paid: false);
        // Paid outside the window.
        await SaveSaleAsync(MARKETPLACE, Now.AddHours(-30), openedAt: Now.AddHours(-1));
        var others = await SaveSaleAsync(P2P, Now.AddHours(-1));
        await ChangeAsync(db => db.Set<Transaction>().Where(t => t.Id == others.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.SellerId, Buyer.Id)));
        var deleted = await SaveSaleAsync(P2P, Now.AddHours(-1));
        await ChangeAsync(db => db.Set<Transaction>().Where(t => t.Id == deleted.Id).ExecuteUpdateAsync(
            s => s.SetProperty(t => t.IsDeleted, true).SetProperty(t => t.DeletedAt, Now)));
        Assert.False(await AskAsync());

        await SaveSaleAsync(MARKETPLACE, Now.AddMinutes(-1), openedAt: Now.AddHours(-30));
        Assert.True(await AskAsync());
    }

    [Fact]
    public async Task An_Unpaid_P2P_Sale_Counts()
    {
        for (var i = 0; i < 4; i++) await SaveSaleAsync(P2P, Now.AddHours(-1), paid: false);
        Assert.True(await AskAsync());
    }

    /// <summary>The review, the hiding and both events are one write; the seller is not seen after it.</summary>
    [Fact]
    public async Task The_Seller_Goes_To_Review_And_Is_Hidden()
    {
        await ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE);
        var listing = Listing();
        listing.Networks.Add(new MarketplaceListingNetwork { ListingId = listing.Id, Network = BlockchainNetwork.ETHEREUM });
        await SaveAsync(listing);
        Assert.Equal(1, await VisibleAsync());
        await SaveSaleAsync(P2P, Now.AddHours(-2), 700m);
        await SaveSaleAsync(MARKETPLACE, Now.AddHours(-1), 300.5m);

        Assert.True(await AskAsync());

        var review = await ReadAsync<MarketplaceReview>(r => r.SellerId == Seller.Id);
        Assert.Equal(
            (null, MarketplaceReviewReason.HIGH_VOLUME, MarketplaceReviewStatus.PENDING, 2, 1000.5m),
            (review.ListingId, review.Reasons, review.Status, review.VolumeCountAtOpen, review.VolumeAmountAtOpen));
        Assert.Equal(review.Id, (await AccountAsync()).ActiveSellerReviewId);
        Assert.Equal(0, await VisibleAsync());
        Assert.Equal(MarketplaceListingStatus.ACTIVE, (await ReadListingAsync(listing.Id)).Status);

        var opened = Assert.Single(Published<MarketplaceReviewOpenedEvent>());
        Assert.Equal((review.Id, null, Seller.Id, null), (opened.ReviewId, opened.ListingId, opened.SellerId, opened.ItemName));
        var hidden = Assert.Single(Published<MarketplaceListingsHiddenEvent>());
        Assert.Equal((Seller.Id, MarketplaceListingsHiddenReason.SELLER_REVIEW), (hidden.SellerId, hidden.Reason));

        // The next purchase finds the review and opens no other.
        Assert.True(await AskAsync());
        Assert.Equal(1, await CountAsync<MarketplaceReview>());
        Assert.Single(Published<MarketplaceListingsHiddenEvent>());
    }

    /// <summary>05 §12.12: nothing was hidden, so the seller is told nothing; the review opens all the same.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Without_Anything_On_Sale_Only_The_Review_Is_Written(bool hasListing, bool isOpen)
    {
        if (hasListing) await SaveAsync(Listing());
        if (!isOpen) await SetAsync("marketplace.enabled", "false");
        for (var i = 0; i < 4; i++) await SaveSaleAsync(P2P, Now.AddHours(-1));

        Assert.True(await AskAsync());

        Assert.NotNull((await AccountAsync()).ActiveSellerReviewId);
        Assert.Single(Published<MarketplaceReviewOpenedEvent>());
        Assert.Empty(Published<MarketplaceListingsHiddenEvent>());
    }

    private async Task<int> VisibleAsync()
    {
        await using var services = Administration();
        await using var scope = services.CreateAsyncScope();
        var terms = await scope.ServiceProvider.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
        return await scope.ServiceProvider.GetRequiredService<IListingPublication>().PublishedListings(terms).CountAsync();
    }

    [Fact]
    public async Task When_An_Event_Cannot_Be_Written_Nothing_Is()
    {
        await SaveAsync(Listing());
        for (var i = 0; i < 4; i++) await SaveSaleAsync(P2P, Now.AddHours(-1));
        Outbox.Setup(o => o.PublishAsync(It.IsAny<MarketplaceListingsHiddenEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no event"));

        await Assert.ThrowsAsync<InvalidOperationException>(AskAsync);

        Assert.Equal(0, await CountAsync<MarketplaceReview>());
        Assert.Null((await AccountAsync()).ActiveSellerReviewId);
    }

    /// <summary>After an approval: not asked for the period, asked again from its last moment on.</summary>
    [Fact]
    public async Task The_Exemption_Ends_To_The_Second()
    {
        var review = await SaveSellerReviewAsync();
        await using var services = Administration();
        await DecideAsync(services, Admin, review.Id, "APPROVE");
        Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        for (var i = 0; i < 4; i++) await SaveSaleAsync(P2P, Now.AddHours(23));

        Assert.False(await AskVolumeRuleAsync(services));
        Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await AskVolumeRuleAsync(services));

        Assert.Equal(2, await CountAsync<MarketplaceReview>());
        Assert.NotEqual(review.Id, (await AccountAsync()).ActiveSellerReviewId);
    }

    [Fact]
    public async Task A_Rejected_Seller_Stays_Stopped_Without_A_New_Review()
    {
        await SaveSellerReviewAsync(MarketplaceReviewStatus.REJECTED);

        Assert.True(await AskAsync());
        Assert.Equal(1, await CountAsync<MarketplaceReview>());
    }

    [Fact]
    public async Task It_Runs_Only_In_The_Callers_Transaction()
    {
        await using var services = Administration();
        await Assert.ThrowsAsync<InvalidOperationException>(() => AskAsync<ISellerVolumeRule, bool>(
            services, r => r.StopSellerOverLimitAsync(Seller.Id, Now, default)));
    }

    // ---------------- at the same time ----------------

    /// <summary>A P2P sale is being written when a marketplace purchase asks: it is counted.</summary>
    [Fact]
    public async Task A_P2P_Sale_Arriving_At_The_Same_Time_Is_Counted()
    {
        await SetAsync("marketplace.high_volume_order_count", "1");
        // P2P is stamped with the real clock (AppDbContext).
        Clock.SetUtcNow(DateTimeOffset.UtcNow.AddMinutes(1));
        await SaveSaleAsync(MARKETPLACE, Clock.GetUtcNow().UtcDateTime.AddHours(-1));
        await using var plain = Administration();
        Task<bool>? asked = null;
        await using var stopped = Administration(new BeforeSql("INSERT INTO [Transactions]", () =>
        {
            asked = AskVolumeRuleAsync(plain);
            return GiveWayToAsync(asked);
        }, times: 1));

        await OpenP2PAsync(stopped);

        Assert.NotNull(asked);
        Assert.True(await asked);
        Assert.Equal(2, (await ReadAsync<MarketplaceReview>(r => r.SellerId == Seller.Id)).VolumeCountAtOpen);
    }

    [Fact]
    public async Task Two_Purchases_At_Once_Open_One_Review()
    {
        await SaveAsync(Listing());
        for (var i = 0; i < 4; i++) await SaveSaleAsync(P2P, Now.AddHours(-1));
        await using var plain = Administration();
        Task<bool>? rival = null;
        await using var stopped = Administration(new BeforeSql("INSERT INTO [MarketplaceReviews]", () =>
        {
            rival = AskVolumeRuleAsync(plain);
            return GiveWayToAsync(rival);
        }, times: 1));

        Assert.True(await AskVolumeRuleAsync(stopped));
        Assert.True(await rival!);

        Assert.Equal(1, await CountAsync<MarketplaceReview>());
        Assert.Single(Published<MarketplaceListingsHiddenEvent>());
    }
}
