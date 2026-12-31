using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using static Skinora.Shared.Enums.MarketplaceListingStatus;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T192 (2, 3, 5, 6, 7) — AD55, AD56, AD57 and AD59: what each decision writes, repeats and refuses.</summary>
public class MarketplaceDecisionsTests : AdministrationTestBase
{
    // ---------------- listing reviews ----------------

    [Fact]
    public async Task An_Approval_Puts_The_Listing_On_Sale_And_Is_Written_Down_Once()
    {
        var (listing, review) = await SaveInReviewAsync();
        await using var services = Administration();

        var answer = await ApproveAsync(services, Admin, review.Id, "50.00", "  Looked at the stickers.  ");

        Assert.Equal(
            new ListingReviewDecisionDto(
                review.Id, "APPROVED", Now, Admin.Id, "Looked at the stickers.", listing.Id, "ACTIVE", null),
            answer.Value);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((ACTIVE, Now, Now.AddDays(30)), (after.Status, after.PublishedAt, after.ExpiresAt));
        Assert.Equal((50m, MarketplaceReviewReason.PRICE_ABOVE), (after.ApprovedPriceCeiling, after.ApprovedReasons));

        var row = Assert.Single(await AuditAsync());
        Assert.Equal(
            (AuditAction.MARKETPLACE_LISTING_APPROVED, Admin.Id, ActorType.ADMIN, Seller.Id, "MarketplaceReview", review.Id.ToString(), "203.0.113.7"),
            (row.Action, row.ActorId, row.ActorType, row.UserId, row.EntityType, row.EntityId, row.IpAddress));
        var written = JsonDocument.Parse(row.NewValue!).RootElement;
        Assert.Equal(50m, written.GetProperty("price").GetDecimal());
        Assert.Equal(20m, written.GetProperty("steamPrice").GetDecimal());
        Assert.Equal("PRICE_ABOVE", written.GetProperty("reasons")[0].GetString());
        Assert.Equal("Looked at the stickers.", written.GetProperty("note").GetString());

        // The seller hears the result; the note of an approval is for the admins.
        var told = Assert.Single(Published<MarketplaceReviewResolvedEvent>());
        Assert.Equal(
            (Seller.Id, MarketplaceReviewOutcome.LISTING_APPROVED, Redline, null, Now),
            (told.SellerId, told.Outcome, told.ItemName, told.Note, told.OccurredAt));
    }

    [Fact]
    public async Task A_Rejection_Closes_The_Listing_And_The_Seller_Reads_Why()
    {
        var (listing, review) = await SaveInReviewAsync();
        await using var services = Administration();

        var answer = await RejectAsync(services, Admin, review.Id);

        Assert.Equal(("REJECTED", "CLOSED", null, Note),
            (answer.Value!.Status, answer.Value.ListingStatus, answer.Value.ActiveOrderId, answer.Value.Note));
        Assert.Equal(MarketplaceListingCloseReason.REVIEW_REJECTED, (await ReadListingAsync(listing.Id)).CloseReason);
        await AssertDecidedOnceAsync(AuditAction.MARKETPLACE_LISTING_REJECTED, MarketplaceReviewOutcome.LISTING_REJECTED);
        Assert.Equal(Note, Published<MarketplaceReviewResolvedEvent>()[0].Note);
        // Nothing about who decided goes out.
        Assert.DoesNotContain(Admin.Id.ToString(), JsonSerializer.Serialize(Published<MarketplaceReviewResolvedEvent>()[0]));
    }

    /// <summary>Criterion 3: the three RESERVED rows of 05 §12.3.1, through the endpoints' service.</summary>
    [Theory]
    [InlineData("approve", null, ACTIVE)]
    [InlineData("reject", MarketplaceListingCloseReason.REVIEW_REJECTED, CLOSED)]
    [InlineData("remove", MarketplaceListingCloseReason.ADMIN_REMOVED, CLOSED)]
    public async Task During_An_Order_The_Order_Goes_On(
        string decision, MarketplaceListingCloseReason? waiting, MarketplaceListingStatus afterwards)
    {
        var (listing, order) = await SaveReservedAsync();
        var review = await SaveReviewAsync(listing.Id);
        var orderBefore = JsonSerializer.Serialize(await ReadAsync<MarketplaceOrder>(o => o.Id == order.Id));
        await using var services = Administration();

        if (decision == "remove")
        {
            Assert.Equal(new RemovedListingDto("RESERVED", order.Id), (await RemoveAsync(services, Admin, listing.Id)).Value);
            // Nothing is left to decide, so no later approval can tell the seller otherwise.
            Assert.Equal(MarketplaceReviewStatus.WITHDRAWN, (await ReadAsync<MarketplaceReview>(r => r.Id == review.Id)).Status);
            Assert.Equal(MarketAdminCodes.ReviewNotPending, (await ApproveAsync(services, Admin, review.Id)).Refusal);
        }
        else
        {
            var answer = decision == "approve"
                ? await ApproveAsync(services, Admin, review.Id)
                : await RejectAsync(services, Admin, review.Id);
            Assert.Equal(("RESERVED", (Guid?)order.Id), (answer.Value!.ListingStatus, answer.Value.ActiveOrderId));
        }

        var during = await ReadListingAsync(listing.Id);
        Assert.Equal((RESERVED, order.Id, waiting), (during.Status, during.ActiveOrderId, during.PendingCloseReason));
        Assert.Equal(orderBefore, JsonSerializer.Serialize(await ReadAsync<MarketplaceOrder>(o => o.Id == order.Id)));
        Assert.Single(await AuditAsync());
        Assert.Single(Published<MarketplaceReviewResolvedEvent>());

        await TransitionAsync(services, async l =>
            await l.ReturnFromOrderAsync(listing.Id, order.Id, Now, default) == afterwards);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((afterwards, waiting, null), (after.Status, after.CloseReason, after.PendingCloseReason));
    }

    [Theory]
    [InlineData("49.99")]
    [InlineData("50.01")]
    public async Task An_Approval_Is_For_The_Price_The_Admin_Saw(string price)
    {
        var (listing, review) = await SaveInReviewAsync();
        await using var services = Administration();

        var refused = await ApproveAsync(services, Admin, review.Id, price);

        Assert.Equal(MarketAdminCodes.ReviewPriceChanged, refused.Refusal);
        Assert.Contains("50.00", JsonSerializer.Serialize(refused.Details), StringComparison.Ordinal);
        Assert.Equal(IN_REVIEW, (await ReadListingAsync(listing.Id)).Status);
        Assert.Empty(await AuditAsync());
        Assert.Empty(Published<MarketplaceReviewResolvedEvent>());

        // Also when it has been approved since: "approved at 49.99" would be untrue.
        Assert.NotNull((await ApproveAsync(services, Admin, review.Id)).Value);
        Assert.Equal(MarketAdminCodes.ReviewPriceChanged, (await ApproveAsync(services, Admin, review.Id, price)).Refusal);
    }

    /// <summary>The refusal names the price it compared with: the reviewed one, not the one asked since.</summary>
    [Fact]
    public async Task A_Repeated_Approval_Is_Told_The_Reviewed_Price()
    {
        var (listing, review) = await SaveInReviewAsync();
        await using var services = Administration();
        await ApproveAsync(services, Admin, review.Id);
        Assert.True(await TransitionAsync(services, l =>
            l.ChangePriceAsync(Seller.Id, listing.Id, 50m, 40m, null, Now, default)));

        var refused = await ApproveAsync(services, Admin, review.Id, "40.00");

        Assert.Equal(MarketAdminCodes.ReviewPriceChanged, refused.Refusal);
        Assert.Equal("""{"price":"50.00"}""", JsonSerializer.Serialize(refused.Details));
    }

    /// <summary>07 §13.8: the same decision again is 200 with the first one, another is 409.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Repeated_Decision_Is_The_First_One_And_The_Opposite_Is_Refused(bool approve)
    {
        var (_, review) = await SaveInReviewAsync();
        await using var services = Administration();
        var first = approve ? await ApproveAsync(services, Admin, review.Id) : await RejectAsync(services, Admin, review.Id);
        Clock.Advance(TimeSpan.FromMinutes(5));

        var again = approve
            ? await ApproveAsync(services, OtherAdmin, review.Id, note: "a later note")
            : await RejectAsync(services, OtherAdmin, review.Id, "another reason");
        var opposite = approve
            ? await RejectAsync(services, OtherAdmin, review.Id)
            : await ApproveAsync(services, OtherAdmin, review.Id);

        Assert.Equal(first.Value, again.Value);
        Assert.Equal(MarketAdminCodes.ReviewNotPending, opposite.Refusal);
        Assert.Single(await AuditAsync());
        Assert.Single(Published<MarketplaceReviewResolvedEvent>());
    }

    [Fact]
    public async Task A_Review_The_Seller_Ended_Cannot_Be_Decided()
    {
        var (listing, review) = await SaveInReviewAsync();
        await using var services = Administration();
        Assert.True(await TransitionAsync(services, l => l.RemoveBySellerAsync(Seller.Id, listing.Id, Now, default)));

        Assert.Equal(MarketAdminCodes.ReviewNotPending, (await ApproveAsync(services, Admin, review.Id)).Refusal);
        Assert.Equal(MarketAdminCodes.ReviewNotPending, (await RejectAsync(services, Admin, review.Id)).Refusal);

        Assert.Equal(MarketplaceListingCloseReason.SELLER_REMOVED, (await ReadListingAsync(listing.Id)).CloseReason);
        Assert.Empty(await AuditAsync());
    }

    /// <summary>One kind of review is not found at the other's endpoint.</summary>
    [Fact]
    public async Task An_Unknown_Review_Or_Listing_Is_Not_Found()
    {
        var (_, ofListing) = await SaveInReviewAsync();
        var ofSeller = await SaveSellerReviewAsync();
        await using var services = Administration();

        foreach (var id in new[] { Guid.NewGuid(), ofSeller.Id })
        {
            Assert.Equal(MarketAdminCodes.ReviewNotFound, (await ApproveAsync(services, Admin, id)).Refusal);
            Assert.Equal(MarketAdminCodes.ReviewNotFound, (await RejectAsync(services, Admin, id)).Refusal);
        }
        foreach (var id in new[] { Guid.NewGuid(), ofListing.Id })
            Assert.Equal(MarketAdminCodes.ReviewNotFound, (await DecideAsync(services, Admin, id, "APPROVE")).Refusal);
        Assert.Equal(MarketAdminCodes.ListingNotFound, (await RemoveAsync(services, Admin, Guid.NewGuid())).Refusal);
    }

    // ---------------- the note and the other fields ----------------

    public static TheoryData<string?, bool> Notes => new()
    {
        { null, false },
        { "", false },
        { "            ", false },
        { "\t\r\n \u00a0 \t\r\n ", false },
        { "123456789", false },
        { "  123456789  ", false },
        { "1234567890", true },
        { new string('a', 500), true },
        { "  " + new string('a', 500) + "  ", true },
        { new string('a', 501), false },
    };

    /// <summary>Criterion 6: a mandatory reason, the same way at the three endpoints that need one.</summary>
    [Theory]
    [MemberData(nameof(Notes))]
    public async Task A_Mandatory_Reason_Has_10_To_500_Characters(string? note, bool isAccepted)
    {
        var (listing, review) = await SaveInReviewAsync();
        var other = await SaveAsync(Listing("27348562892"));
        var ofSeller = await SaveSellerReviewAsync();
        await using var services = Administration();
        var expected = isAccepted ? null : MarketAdminCodes.ValidationError;

        Assert.Equal(expected, (await RejectAsync(services, Admin, review.Id, note)).Refusal);
        Assert.Equal(expected, (await RemoveAsync(services, Admin, other.Id, note)).Refusal);
        Assert.Equal(expected, (await DecideAsync(services, Admin, ofSeller.Id, "REJECT", note)).Refusal);

        Assert.Equal(isAccepted ? 3 : 0, (await AuditAsync()).Count);
        if (isAccepted) Assert.Equal(note!.Trim(), (await ReadListingAsync(listing.Id)).CloseNote);
        else Assert.Equal(IN_REVIEW, (await ReadListingAsync(listing.Id)).Status);
    }

    [Fact]
    public async Task The_Note_Of_An_Approval_May_Be_Left_Out_But_Not_Be_Too_Long()
    {
        var (_, review) = await SaveInReviewAsync();
        var ofSeller = await SaveSellerReviewAsync();
        await using var services = Administration();

        Assert.Equal(MarketAdminCodes.ValidationError,
            (await ApproveAsync(services, Admin, review.Id, note: new string('a', 501))).Refusal);
        Assert.Equal(MarketAdminCodes.ValidationError,
            (await DecideAsync(services, Admin, ofSeller.Id, "APPROVE", new string('a', 501))).Refusal);

        Assert.Null((await ApproveAsync(services, Admin, review.Id, note: "   ")).Value!.Note);
        Assert.Null((await DecideAsync(services, Admin, ofSeller.Id, "APPROVE", null)).Value!.Note);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("50,00")]
    [InlineData("50.001")]
    [InlineData("-50")]
    [InlineData("5e1")]
    public async Task An_Expected_Price_That_Is_Not_Written_As_Documented_Is_Refused(string? price)
    {
        var (_, review) = await SaveInReviewAsync();
        await using var services = Administration();

        Assert.Equal(MarketAdminCodes.ValidationError, (await ApproveAsync(services, Admin, review.Id, price)).Refusal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("approve")]
    [InlineData("APPROVED")]
    [InlineData("0")]
    public async Task A_Seller_Decision_Has_Two_Words(string? decision)
    {
        var review = await SaveSellerReviewAsync();
        await using var services = Administration();

        Assert.Equal(MarketAdminCodes.ValidationError, (await DecideAsync(services, Admin, review.Id, decision)).Refusal);
        Assert.Equal(MarketAdminCodes.ValidationError, (await AskAsync<IMarketplaceDecisions, AdminAnswer<SellerReviewDecisionDto>>(
            services, d => d.DecideSellerAsync(Admin, review.Id, null, default))).Refusal);
    }

    // ---------------- seller reviews ----------------

    [Fact]
    public async Task An_Approved_Seller_Is_Seen_Again_And_Left_Alone_For_The_Period()
    {
        await SetAsync("marketplace.high_volume_period_hours", "36");
        var review = await SaveSellerReviewAsync();
        await using var services = Administration();

        var answer = await DecideAsync(services, Admin, review.Id, "APPROVE", "Known trader.");

        Assert.Equal(new SellerReviewDecisionDto(review.Id, "APPROVED", Now, Admin.Id, "Known trader."), answer.Value);
        var account = await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id);
        Assert.Equal((null, Now.AddHours(36)), (account.ActiveSellerReviewId, account.VolumeRuleExemptUntil));
        await AssertDecidedOnceAsync(
            AuditAction.MARKETPLACE_SELLER_REVIEW_DECIDED, MarketplaceReviewOutcome.SELLER_APPROVED);
        var row = (await AuditAsync())[0];
        Assert.Equal((Seller.Id, review.Id.ToString()), (row.UserId, row.EntityId));
        Assert.Contains("1071", row.NewValue, StringComparison.Ordinal);
        Assert.Null(Published<MarketplaceReviewResolvedEvent>()[0].Note);
    }

    /// <summary>Criterion 5: REJECTED → APPROVED later, APPROVED never back.</summary>
    [Fact]
    public async Task A_Rejected_Seller_Stays_Hidden_Until_A_Later_Approval_Which_Is_Final()
    {
        var review = await SaveSellerReviewAsync();
        await using var services = Administration();

        Assert.Equal("REJECTED", (await DecideAsync(services, Admin, review.Id, "REJECT")).Value!.Status);
        var hidden = await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id);
        Assert.Equal((review.Id, null), (hidden.ActiveSellerReviewId, hidden.VolumeRuleExemptUntil));
        // The reason is the admins' own.
        var rejected = Assert.Single(Published<MarketplaceReviewResolvedEvent>());
        Assert.Equal((MarketplaceReviewOutcome.SELLER_REJECTED, null), (rejected.Outcome, rejected.Note));
        Assert.Equal(Admin.Id, (await DecideAsync(services, OtherAdmin, review.Id, "REJECT", "another reason")).Value!.DecidedByAdminId);
        Assert.Single(await AuditAsync());

        Clock.Advance(TimeSpan.FromDays(3));
        var approved = await DecideAsync(services, OtherAdmin, review.Id, "APPROVE", null);
        Assert.Equal(("APPROVED", OtherAdmin.Id, null), (approved.Value!.Status, approved.Value.DecidedByAdminId, approved.Value.Note));
        var account = await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id);
        Assert.Equal((null, Now.AddDays(4)), (account.ActiveSellerReviewId, account.VolumeRuleExemptUntil));

        Assert.Equal(MarketAdminCodes.ReviewNotPending, (await DecideAsync(services, Admin, review.Id, "REJECT")).Refusal);
        var rows = await AuditAsync();
        Assert.Equal(2, rows.Count);
        // What the approval overwrote is still in the log.
        Assert.Contains(Note, rows[1].OldValue, StringComparison.Ordinal);
        Assert.Equal(2, Published<MarketplaceReviewResolvedEvent>().Count);
    }

    // ---------------- removal ----------------

    [Fact]
    public async Task A_Removal_Closes_The_Listing_And_Its_First_Reason_Stays()
    {
        var (listing, review) = await SaveInReviewAsync();
        await using var services = Administration();

        Assert.Equal(new RemovedListingDto("CLOSED", null), (await RemoveAsync(services, Admin, listing.Id)).Value);
        Assert.Equal(new RemovedListingDto("CLOSED", null),
            (await RemoveAsync(services, OtherAdmin, listing.Id, "another reason")).Value);

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((MarketplaceListingCloseReason.ADMIN_REMOVED, Admin.Id, Note), (after.CloseReason, after.ClosedByAdminId, after.CloseNote));
        Assert.Equal(MarketplaceReviewStatus.WITHDRAWN, (await ReadAsync<MarketplaceReview>(r => r.Id == review.Id)).Status);
        await AssertDecidedOnceAsync(AuditAction.MARKETPLACE_LISTING_REMOVED, MarketplaceReviewOutcome.LISTING_REMOVED);
        var row = (await AuditAsync())[0];
        Assert.Equal(("MarketplaceListing", listing.Id.ToString()), (row.EntityType, row.EntityId));
        Assert.Equal((Redline, Note), (Published<MarketplaceReviewResolvedEvent>()[0].ItemName, Published<MarketplaceReviewResolvedEvent>()[0].Note));
    }

    [Fact]
    public async Task A_Second_Removal_During_An_Order_Keeps_The_First_Reason()
    {
        var (listing, order) = await SaveReservedAsync();
        await using var services = Administration();

        await RemoveAsync(services, Admin, listing.Id);
        Assert.Equal(new RemovedListingDto("RESERVED", order.Id),
            (await RemoveAsync(services, OtherAdmin, listing.Id, "another reason")).Value);

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((Admin.Id, Note), (after.ClosedByAdminId, after.CloseNote));
        Assert.Single(await AuditAsync());
    }

    [Theory]
    [InlineData(MarketplaceListingCloseReason.SOLD)]
    [InlineData(MarketplaceListingCloseReason.REVIEW_REJECTED)]
    [InlineData(MarketplaceListingCloseReason.EXPIRED)]
    public async Task A_Listing_Closed_For_Another_Reason_Is_Not_Removed(MarketplaceListingCloseReason reason)
    {
        var listing = await SaveClosedAsync(reason);
        await using var services = Administration();

        Assert.Equal(MarketAdminCodes.ListingAlreadyClosed, (await RemoveAsync(services, Admin, listing.Id)).Refusal);
        Assert.Equal(reason, (await ReadListingAsync(listing.Id)).CloseReason);
        Assert.Empty(await AuditAsync());
    }

    // ---------------- around it ----------------

    /// <summary>04 §8.13: what is waiting can be finished while the marketplace is closed.</summary>
    [Fact]
    public async Task Decisions_Work_While_The_Marketplace_Is_Closed()
    {
        var (_, review) = await SaveInReviewAsync();
        await SetAsync("marketplace.enabled", "false");
        await using var services = Administration();

        Assert.Equal("ACTIVE", (await ApproveAsync(services, Admin, review.Id)).Value!.ListingStatus);
    }

    /// <summary>Criterion 7: the decision, its audit row and its event stand or fall together.</summary>
    [Theory]
    [InlineData("audit")]
    [InlineData("event")]
    public async Task Without_Its_Audit_Row_Or_Event_There_Is_No_Decision(string missing)
    {
        var (listing, review) = await SaveInReviewAsync();
        var ofSeller = await SaveSellerReviewAsync();
        var onSale = await SaveAsync(Listing("27348562892"));
        if (missing == "event")
            Outbox.Setup(o => o.PublishAsync(It.IsAny<MarketplaceReviewResolvedEvent>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("no event"));
        await using var services = Selling(s =>
        {
            if (missing == "audit")
            {
                var broken = new Mock<IAuditLogger>();
                broken.Setup(a => a.LogAsync(It.IsAny<AuditLogEntry>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new InvalidOperationException("no audit"));
                s.AddSingleton(broken.Object);
            }
            else
            {
                s.AddScoped<IAuditLogger, AuditLogger>();
            }
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => ApproveAsync(services, Admin, review.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RejectAsync(services, Admin, review.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RemoveAsync(services, Admin, onSale.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DecideAsync(services, Admin, ofSeller.Id, "APPROVE"));

        Assert.Equal((IN_REVIEW, ACTIVE), ((await ReadListingAsync(listing.Id)).Status, (await ReadListingAsync(onSale.Id)).Status));
        Assert.Equal(MarketplaceReviewStatus.PENDING, (await ReadAsync<MarketplaceReview>(r => r.Id == review.Id)).Status);
        Assert.Equal(ofSeller.Id, (await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).ActiveSellerReviewId);
        Assert.Empty(await AuditAsync());
    }

    [Fact]
    public async Task A_Seller_Whose_Row_Is_Held_Too_Long_Is_Busy()
    {
        var (_, review) = await SaveInReviewAsync();
        await using var services = Administration(new ShortWait(ShortWait.AccountLock));
        await using var holder = CreateContext();
        await using var held = await holder.Database.BeginTransactionAsync();
        await holder.Set<MarketplaceAccount>().Where(a => a.UserId == Seller.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LockedAt, Now));

        var answer = await RejectAsync(services, Admin, review.Id);

        Assert.Equal((MarketAdminCodes.Busy, 5), (answer.Refusal, answer.RetryAfterSeconds));
    }

    /// <summary>Every read that comes before the lock may meet a held row too.</summary>
    [Theory]
    [InlineData("approve", "[SystemSettings]")]
    [InlineData("approve", "[MarketplaceReviews]")]
    [InlineData("reject", "[MarketplaceReviews]")]
    [InlineData("decide", "[MarketplaceReviews]")]
    [InlineData("remove", "[MarketplaceListings]")]
    public async Task A_Row_Held_Too_Long_Before_The_Lock_Is_Busy(string decision, string table)
    {
        var (listing, review) = await SaveInReviewAsync();
        var ofSeller = await SaveSellerReviewAsync();
        await using var services = Administration(new ShortWait(table));
        await using (var holder = CreateContext())
        {
            await using var held = await holder.Database.BeginTransactionAsync();
            await (table switch
            {
                "[SystemSettings]" => holder.Set<SystemSetting>().ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, Now)),
                "[MarketplaceReviews]" => holder.Set<MarketplaceReview>().ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, Now)),
                _ => holder.Set<MarketplaceListing>().ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, Now)),
            });

            var answer = decision switch
            {
                "approve" => Of(await ApproveAsync(services, Admin, review.Id)),
                "reject" => Of(await RejectAsync(services, Admin, review.Id)),
                "decide" => Of(await DecideAsync(services, Admin, ofSeller.Id, "APPROVE")),
                _ => Of(await RemoveAsync(services, Admin, listing.Id)),
            };
            Assert.Equal((MarketAdminCodes.Busy, 5), answer);
        }

        Assert.Equal(IN_REVIEW, (await ReadListingAsync(listing.Id)).Status);
        Assert.Empty(await AuditAsync());

        static (string?, int) Of<T>(AdminAnswer<T> answer) where T : class => (answer.Refusal, answer.RetryAfterSeconds);
    }

    /// <summary>Only a wait that ran out is "busy"; any other database error stays an error.</summary>
    [Fact]
    public async Task Another_Database_Error_Before_The_Lock_Is_Not_Called_Busy()
    {
        var (_, review) = await SaveInReviewAsync();
        await using var services = Administration(new BeforeSql("[MarketplaceReviews]", async () =>
        {
            await using var db = CreateContext();
            await db.Database.ExecuteSqlRawAsync("SELECT 1 / 0");
        }));

        var error = await Assert.ThrowsAnyAsync<Exception>(() => RejectAsync(services, Admin, review.Id));

        Assert.Equal(8134, Assert.IsType<SqlException>(error.GetBaseException()).Number);
    }

    /// <summary>The time of a decision is the one after the wait for the seller's row.</summary>
    [Fact]
    public async Task A_Decision_Is_Stamped_After_The_Wait()
    {
        var (listing, review) = await SaveInReviewAsync();
        var waited = Now.AddMinutes(5);
        await using var services = Administration(new BeforeSql(ShortWait.AccountLock, () =>
        {
            Clock.Advance(TimeSpan.FromMinutes(5));
            return Task.CompletedTask;
        }, times: 1));

        Assert.Equal(waited, (await ApproveAsync(services, Admin, review.Id)).Value!.DecidedAt);
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((waited, waited.AddDays(30)), (after.PublishedAt, after.ExpiresAt));
    }

    /// <summary>06 §9.11: a deleted account leaves no review to decide on.</summary>
    [Fact]
    public async Task Deleting_The_Account_Withdraws_The_Sellers_Own_Review()
    {
        var review = await SaveSellerReviewAsync();
        await using var services = Administration();

        Assert.IsType<Users.Application.Account.AccountDeleteOutcome.Success>(await DeleteAccountAsync(services, Seller.Id));

        Assert.Empty((await AskAsync<IMarketplaceAdminQueries, MarketPageDto<AdminSellerReviewDto>?>(
            services, q => q.ListSellerReviewsAsync(null, MarketPaging.Parse(null, null), default)))!.Items);
        foreach (var decision in new[] { "APPROVE", "REJECT" })
            Assert.Equal(MarketAdminCodes.ReviewNotPending, (await DecideAsync(services, Admin, review.Id, decision)).Refusal);
        Assert.Equal(MarketplaceReviewStatus.WITHDRAWN, (await ReadAsync<MarketplaceReview>(r => r.Id == review.Id)).Status);
        Assert.Null((await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).ActiveSellerReviewId);
        Assert.Empty(await AuditAsync());
        Assert.Empty(Published<MarketplaceReviewResolvedEvent>());
    }

    [Fact]
    public async Task Deleting_The_Account_Keeps_A_Decided_Review()
    {
        var review = await SaveSellerReviewAsync(MarketplaceReviewStatus.REJECTED);
        await using var services = Administration();

        await DeleteAccountAsync(services, Seller.Id);

        var after = await ReadAsync<MarketplaceReview>(r => r.Id == review.Id);
        Assert.Equal((MarketplaceReviewStatus.REJECTED, Note), (after.Status, after.DecisionNote));
        Assert.Equal(review.Id, (await ReadAsync<MarketplaceAccount>(a => a.UserId == Seller.Id)).ActiveSellerReviewId);
    }

    /// <summary>Criterion 2, from the decision to the next sale of the same listing.</summary>
    [Theory]
    [InlineData(50, "ACTIVE")]
    [InlineData(45, "ACTIVE")]
    [InlineData(51, "IN_REVIEW")]
    [InlineData(4, "IN_REVIEW")] // too cheap is asked again, also below an approved price
    public async Task An_Approved_Price_Is_Not_Asked_Again_At_Or_Below_It(int price, string expected)
    {
        await SetSteamPriceAsync(20m);
        var (listing, review) = await SaveInReviewAsync();
        await using var services = Administration();
        await ApproveAsync(services, Admin, review.Id);
        await ChangeAsync(db => db.Set<MarketplaceListing>().Where(l => l.Id == listing.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Price, (decimal)price)));

        await AskAsync<Marketplace.Application.Pricing.IListingPriceCheck, bool>(services, async c =>
        {
            await c.RunAsync(default);
            return true;
        });

        Assert.Equal(expected, (await ReadListingAsync(listing.Id)).Status.ToString());
    }
}
