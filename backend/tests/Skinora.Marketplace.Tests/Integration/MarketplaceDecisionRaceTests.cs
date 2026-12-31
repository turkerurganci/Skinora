using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Pricing;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using static Skinora.Shared.Enums.MarketplaceListingStatus;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T192 (8, O2) — two decisions at once, forced and over a real SQL Server: the first is
/// stopped right before it writes, and the other gets the time to overtake it.
/// </summary>
public class MarketplaceDecisionRaceTests : AdministrationTestBase
{
    private ServiceProvider _plain = null!;

    /// <summary>The rival's answer, asked while <paramref name="first"/> stands before its first write.</summary>
    /// <param name="text">The statement <paramref name="first"/> is stopped at.</param>
    private async Task<(TFirst First, TRival Rival)> RaceAsync<TFirst, TRival>(
        string text, Func<ServiceProvider, Task<TFirst>> first, Func<ServiceProvider, Task<TRival>> rival)
    {
        _plain ??= Administration();
        Task<TRival>? started = null;
        await using var stopped = Administration(new BeforeSql(text, () =>
        {
            started = rival(_plain);
            return GiveWayToAsync(started);
        }, times: 1));
        var answer = await first(stopped);
        Assert.NotNull(started); // the statement was met
        return (answer, await started);
    }

    private const string ClosesListing = "[Status] = N'CLOSED'";
    private const string WritesReview = "[DecidedByAdminId] = @";

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Two_Admins_On_One_Listing_Review_Write_One_Decision(bool firstApproves, bool rivalApproves)
    {
        var (listing, review) = await SaveInReviewAsync();

        var (first, rival) = await RaceAsync(
            WritesReview,
            s => firstApproves ? ApproveAsync(s, Admin, review.Id) : RejectAsync(s, Admin, review.Id),
            s => rivalApproves ? ApproveAsync(s, OtherAdmin, review.Id) : RejectAsync(s, OtherAdmin, review.Id));

        Assert.Equal(Admin.Id, first.Value!.DecidedByAdminId);
        if (firstApproves == rivalApproves) Assert.Equal(first.Value, rival.Value);
        else Assert.Equal(MarketAdminCodes.ReviewNotPending, rival.Refusal);
        Assert.Equal(firstApproves ? ACTIVE : CLOSED, (await ReadListingAsync(listing.Id)).Status);
        await AssertDecidedOnceAsync(
            firstApproves ? AuditAction.MARKETPLACE_LISTING_APPROVED : AuditAction.MARKETPLACE_LISTING_REJECTED,
            firstApproves ? MarketplaceReviewOutcome.LISTING_APPROVED : MarketplaceReviewOutcome.LISTING_REJECTED);
    }

    [Theory]
    [InlineData("APPROVE", "APPROVE")]
    [InlineData("APPROVE", "REJECT")]
    [InlineData("REJECT", "REJECT")]
    public async Task Two_Admins_On_One_Seller_Review_Write_One_Decision(string decision, string rivals)
    {
        var review = await SaveSellerReviewAsync();

        var (first, rival) = await RaceAsync(
            WritesReview,
            s => DecideAsync(s, Admin, review.Id, decision),
            s => DecideAsync(s, OtherAdmin, review.Id, rivals));

        Assert.Equal(Admin.Id, first.Value!.DecidedByAdminId);
        if (decision == rivals) Assert.Equal(first.Value, rival.Value);
        else Assert.Equal(MarketAdminCodes.ReviewNotPending, rival.Refusal);
        await AssertDecidedOnceAsync(
            AuditAction.MARKETPLACE_SELLER_REVIEW_DECIDED,
            decision == "APPROVE" ? MarketplaceReviewOutcome.SELLER_APPROVED : MarketplaceReviewOutcome.SELLER_REJECTED);
    }

    /// <summary>The seller takes the listing down while the admin decides.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Decision_Comes_Before_The_Sellers_Removal(bool approve)
    {
        var (listing, review) = await SaveInReviewAsync();

        var (decided, removed) = await RaceAsync(
            WritesReview,
            s => approve ? ApproveAsync(s, Admin, review.Id) : RejectAsync(s, Admin, review.Id),
            s => TransitionAsync(s, l => l.RemoveBySellerAsync(Seller.Id, listing.Id, Now, default)));

        Assert.NotNull(decided.Value);
        Assert.Equal(approve, removed); // an approved listing can still be taken down, a rejected one is closed
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal(
            approve ? MarketplaceListingCloseReason.SELLER_REMOVED : MarketplaceListingCloseReason.REVIEW_REJECTED,
            after.CloseReason);
        Assert.Single(await AuditAsync());
        Assert.Single(Published<MarketplaceReviewResolvedEvent>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Sellers_Removal_Comes_Before_A_Decision(bool approve)
    {
        var (listing, review) = await SaveInReviewAsync();

        var (removed, decided) = await RaceAsync(
            ClosesListing,
            s => TransitionAsync(s, l => l.RemoveBySellerAsync(Seller.Id, listing.Id, Now, default)),
            s => approve ? ApproveAsync(s, Admin, review.Id) : RejectAsync(s, Admin, review.Id));

        Assert.True(removed);
        Assert.Equal(MarketAdminCodes.ReviewNotPending, decided.Refusal);
        Assert.Equal(MarketplaceListingCloseReason.SELLER_REMOVED, (await ReadListingAsync(listing.Id)).CloseReason);
        Assert.Empty(await AuditAsync());
        Assert.Empty(Published<MarketplaceReviewResolvedEvent>());
    }

    [Fact]
    public async Task Two_Admins_Remove_One_Listing_Once()
    {
        var listing = await SaveAsync(Listing());

        var (first, rival) = await RaceAsync(
            ClosesListing,
            s => RemoveAsync(s, Admin, listing.Id),
            s => RemoveAsync(s, OtherAdmin, listing.Id, "another reason"));

        Assert.Equal(first.Value, rival.Value);
        Assert.Equal(Note, (await ReadListingAsync(listing.Id)).CloseNote);
        await AssertDecidedOnceAsync(AuditAction.MARKETPLACE_LISTING_REMOVED, MarketplaceReviewOutcome.LISTING_REMOVED);
    }

    /// <summary>The price job finds the listing on sale; an admin removes it before the job writes, or after.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_Price_Check_And_A_Removal_Leave_One_Result(bool checkFirst)
    {
        await SetSteamPriceAsync(20m);
        var listing = await SaveAsync(Listing());

        if (checkFirst)
        {
            var (_, removed) = await RaceAsync("[Status] = N'IN_REVIEW'", CheckPricesAsync, s => RemoveAsync(s, Admin, listing.Id));
            Assert.Equal("CLOSED", removed.Value!.Status);
            // The review the check opened went with the listing.
            Assert.Equal(MarketplaceReviewStatus.WITHDRAWN, (await ReadAsync<MarketplaceReview>(r => r.ListingId == listing.Id)).Status);
        }
        else
        {
            await RaceAsync(ClosesListing, s => RemoveAsync(s, Admin, listing.Id), CheckPricesAsync);
            Assert.Equal(0, await CountAsync<MarketplaceReview>());
            Assert.Empty(Published<MarketplaceReviewOpenedEvent>());
        }

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((CLOSED, MarketplaceListingCloseReason.ADMIN_REMOVED), (after.Status, after.CloseReason));
        Assert.Single(await AuditAsync());
    }

    /// <summary>An approval while the price job looks at the same listing: no second review of the approved price.</summary>
    [Fact]
    public async Task An_Approval_And_The_Price_Check_Do_Not_Ask_Twice()
    {
        await SetSteamPriceAsync(20m);
        var (listing, review) = await SaveInReviewAsync();

        var (approved, _) = await RaceAsync(WritesReview, s => ApproveAsync(s, Admin, review.Id), CheckPricesAsync);
        await CheckPricesAsync(_plain);

        Assert.NotNull(approved.Value);
        Assert.Equal(ACTIVE, (await ReadListingAsync(listing.Id)).Status);
        Assert.Equal(1, await CountAsync<MarketplaceReview>());
    }

    /// <summary>The seller is approved while a new purchase asks the volume rule, and the other way round.</summary>
    [Fact]
    public async Task An_Approval_Comes_Before_A_New_Purchase_And_Its_Exemption_Counts()
    {
        await SetAsync("marketplace.high_volume_order_count", "1");
        for (var i = 0; i < 2; i++) await SaveSaleAsync(TransactionChannel.MARKETPLACE, Now.AddHours(-1));
        var review = await SaveSellerReviewAsync();

        var (approved, stopped) = await RaceAsync(
            WritesReview, s => DecideAsync(s, Admin, review.Id, "APPROVE"), AskVolumeRuleAsync);

        Assert.NotNull(approved.Value);
        Assert.False(stopped);
        Assert.Equal(1, await CountAsync<MarketplaceReview>());
        Assert.Null((await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).ActiveSellerReviewId);
    }

    private static Task<bool> CheckPricesAsync(ServiceProvider services) =>
        AskAsync<IListingPriceCheck, bool>(services, async c =>
        {
            await c.RunAsync(default);
            return true;
        });
}
