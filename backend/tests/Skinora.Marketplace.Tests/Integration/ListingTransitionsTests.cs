using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using static Skinora.Shared.Enums.MarketplaceListingCloseReason;
using static Skinora.Shared.Enums.MarketplaceListingStatus;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T190 (1) — every row of the 05 §12.3.1 table, and what it refuses.</summary>
public class ListingTransitionsTests : SellingTestBase
{
    private const string Note = "The price is not realistic.";
    private static readonly DateTime NewEnd = Now.AddDays(30);
    private static readonly ListedItem TheItem = SellableItem.Of(Item(Asset)).Listed!;

    private ServiceProvider _services = null!;
    private Guid AdminId => Buyer.Id;

    private static ListingReviewRequest AskReview(decimal price = 50m) =>
        new(MarketplaceReviewReason.PRICE_ABOVE, price, 10m, Redline);

    /// <summary>One change, the way a caller makes it: in a transaction that holds the account lock.</summary>
    private async Task<T> RunAsync<T>(Func<ListingTransitions, Task<T>> change)
    {
        _services ??= Selling();
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await scope.ServiceProvider.GetRequiredService<IMarketplaceAccounts>().LockAsync([Seller.Id], default);
        var result = await change(scope.ServiceProvider.GetRequiredService<ListingTransitions>());
        await transaction.CommitAsync();
        return result;
    }

    private Task<bool> ReopenAsync(Guid listingId, ListingReviewRequest? review = null, Guid? sellerId = null, ListedItem? item = null) =>
        RunAsync(l => l.ReopenAsync(sellerId ?? Seller.Id, listingId, item ?? TheItem, 50m, review, NewEnd, Now, default));

    private Task<MarketplaceListing> SaveListingAsync(MarketplaceListingStatus status, Action<MarketplaceListing>? change = null)
    {
        var listing = Listing(status: status);
        if (status == RESERVED) listing.ActiveOrderId = Guid.NewGuid();
        change?.Invoke(listing);
        return SaveAsync(listing);
    }

    private async Task<MarketplaceReview> SaveReviewAsync(Guid listingId, Action<MarketplaceReview>? change = null)
    {
        var review = Review(listingId);
        review.PriceAtOpen = 50m;
        change?.Invoke(review);
        return await SaveAsync(review);
    }

    private Task<MarketplaceReview> ReadReviewAsync(Guid listingId) =>
        ReadAsync<MarketplaceReview>(r => r.ListingId == listingId);

    private static object StateOf(MarketplaceListing l) =>
        (l.Status, l.Price, l.ExpiresAt, l.CloseReason, l.PendingCloseReason, l.ActiveOrderId);

    private async Task AssertUnchangedAsync(MarketplaceListing before) =>
        Assert.Equal(StateOf(before), StateOf(await ReadListingAsync(before.Id)));

    // ---------------- → ACTIVE, → IN_REVIEW ----------------

    [Fact]
    public async Task A_New_Listing_Goes_On_Sale_Or_To_Review()
    {
        var onSale = Listing(status: CLOSED);
        await RunAsync(async l => { await l.PublishAsync(onSale, null, NewEnd, Now, default); return 0; });
        var waiting = Listing("27348562892", CLOSED);
        await RunAsync(async l => { await l.PublishAsync(waiting, AskReview(), NewEnd, Now, default); return 0; });

        var first = await ReadListingAsync(onSale.Id);
        Assert.Equal((ACTIVE, Now, NewEnd), (first.Status, first.PublishedAt, first.ExpiresAt));
        var second = await ReadListingAsync(waiting.Id);
        // 06 §9.6 — the database does not keep this one: no end while it waits.
        Assert.Equal((IN_REVIEW, null, null), (second.Status, second.PublishedAt, second.ExpiresAt));
        var review = await ReadReviewAsync(waiting.Id);
        Assert.Equal(
            (MarketplaceReviewStatus.PENDING, MarketplaceReviewReason.PRICE_ABOVE, 50m, 10m, Seller.Id),
            (review.Status, review.Reasons, review.PriceAtOpen, review.SteamPriceAtOpen, review.SellerId));
        Outbox.Verify(o => o.PublishAsync(
            It.Is<MarketplaceReviewOpenedEvent>(e => e.ReviewId == review.Id && e.ListingId == waiting.Id
                && e.SellerId == Seller.Id && e.ItemName == Redline && e.Reasons == MarketplaceReviewReason.PRICE_ABOVE),
            It.IsAny<CancellationToken>()), Times.Once);
        Outbox.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(EXPIRED)]
    [InlineData(SELLER_REMOVED)]
    [InlineData(MOVED_TO_PRIVATE_SALE)]
    [InlineData(ITEM_NOT_FOUND)]
    [InlineData(ITEM_NOT_ELIGIBLE)]
    [InlineData(SELLER_REJECTED_ORDER)]
    [InlineData(SELLER_DID_NOT_DELIVER)]
    public async Task A_Closed_Listing_Opens_Again_With_A_New_Life(MarketplaceListingCloseReason reason)
    {
        var listing = await SaveClosedAsync(reason);

        Assert.True(await ReopenAsync(listing.Id));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((ACTIVE, null, null, null), (after.Status, after.CloseReason, after.ClosedAt, after.ExpiryNoticeSentAt));
        Assert.Equal((Now, NewEnd, 50m, 50m), (after.PublishedAt, after.ExpiresAt, after.Price, after.PriceCheckedPrice));
        Assert.Equal(
            (TheItem.Certificate, TheItem.ClassId, TheItem.TraceKey),
            (after.ItemCertificate, after.ItemClassId, after.ItemTraceKey));
    }

    [Fact]
    public async Task A_Listing_Opened_Again_With_A_Review_Reason_Waits_Without_An_End()
    {
        var listing = await SaveClosedAsync(EXPIRED);

        Assert.True(await ReopenAsync(listing.Id, AskReview()));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((IN_REVIEW, null, listing.PublishedAt), (after.Status, after.ExpiresAt, after.PublishedAt));
        Assert.Equal(MarketplaceReviewStatus.PENDING, (await ReadReviewAsync(listing.Id)).Status);
    }

    [Theory]
    [InlineData(SOLD)]
    [InlineData(REVIEW_REJECTED)]
    [InlineData(ADMIN_REMOVED)]
    [InlineData(ACCOUNT_DELETED)]
    public async Task A_Listing_Closed_For_Good_Stays_Closed(MarketplaceListingCloseReason reason)
    {
        var listing = await SaveClosedAsync(reason);

        Assert.False(await ReopenAsync(listing.Id));

        await AssertUnchangedAsync(listing);
    }

    [Fact]
    public async Task Only_The_Sellers_Own_Closed_Listing_Of_That_Item_Opens_Again()
    {
        var open = await SaveListingAsync(ACTIVE);
        Assert.False(await ReopenAsync(open.Id));
        var closed = await SaveClosedAsync(EXPIRED, "27348562892");
        var itsItem = SellableItem.Of(Item(closed.ItemAssetId)).Listed!;
        Assert.False(await ReopenAsync(closed.Id, sellerId: Buyer.Id, item: itsItem));
        Assert.False(await ReopenAsync(closed.Id, review: AskReview(), item: TheItem));

        await AssertUnchangedAsync(open);
        await AssertUnchangedAsync(closed);
        Assert.Equal(0, await CountAsync<MarketplaceReview>());
        // With the right seller and item the same call opens it.
        Assert.True(await ReopenAsync(closed.Id, item: itsItem));
    }

    // ---------------- ACTIVE → ACTIVE ----------------

    [Fact]
    public async Task A_Price_Change_Keeps_The_End_And_An_Extension_Keeps_The_Price()
    {
        var listing = await SaveListingAsync(ACTIVE, l => (l.ExpiresAt, l.ExpiryNoticeSentAt) = (Now.AddDays(2), Now));

        Assert.True(await RunAsync(l => l.ChangePriceAsync(Seller.Id, listing.Id, 50m, 45m, 45m, Now, default)));
        var changed = await ReadListingAsync(listing.Id);
        Assert.Equal((ACTIVE, 45m, 45m, Now.AddDays(2)), (changed.Status, changed.Price, changed.PriceCheckedPrice, changed.ExpiresAt));

        Assert.True(await RunAsync(l => l.ExtendAsync(Seller.Id, listing.Id, NewEnd, Now, default)));
        var extended = await ReadListingAsync(listing.Id);
        Assert.Equal((ACTIVE, 45m, NewEnd, null), (extended.Status, extended.Price, extended.ExpiresAt, extended.ExpiryNoticeSentAt));
    }

    [Theory]
    [InlineData(IN_REVIEW)]
    [InlineData(RESERVED)]
    [InlineData(CLOSED)]
    [InlineData(ACTIVE)] // its time has run out
    public async Task Only_A_Listing_On_Sale_Changes_Price_Or_End_Or_Is_Reserved(MarketplaceListingStatus status)
    {
        var listing = await SaveListingAsync(status, l =>
        {
            if (status == CLOSED) (l.CloseReason, l.ClosedAt) = (EXPIRED, Now);
            if (status == ACTIVE) l.ExpiresAt = Now;
        });

        Assert.False(await RunAsync(l => l.ChangePriceAsync(Seller.Id, listing.Id, 50m, 45m, null, Now, default)));
        Assert.False(await RunAsync(l => l.ExtendAsync(Seller.Id, listing.Id, NewEnd, Now, default)));
        Assert.False(await RunAsync(l => l.ReserveAsync(listing.Id, Guid.NewGuid(), 50m, Now, default)));

        await AssertUnchangedAsync(listing);
    }

    [Fact]
    public async Task A_Price_Nobody_Looked_At_Or_Another_Seller_Changes_Nothing()
    {
        var listing = await SaveListingAsync(ACTIVE);

        Assert.False(await RunAsync(l => l.ChangePriceAsync(Seller.Id, listing.Id, 49.99m, 45m, null, Now, default)));
        Assert.False(await RunAsync(l => l.ChangePriceAsync(Buyer.Id, listing.Id, 50m, 45m, null, Now, default)));
        Assert.False(await RunAsync(l => l.ExtendAsync(Buyer.Id, listing.Id, NewEnd, Now, default)));

        await AssertUnchangedAsync(listing);
    }

    // ---------------- review ----------------

    [Fact]
    public async Task A_Listing_On_Sale_Goes_To_Review_At_The_New_Price()
    {
        var listing = await SaveListingAsync(ACTIVE);

        Assert.True(await RunAsync(l => l.SendToReviewAsync(listing.Id, 50m, AskReview(200m), Now, default)));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((IN_REVIEW, 200m, null), (after.Status, after.Price, after.ExpiresAt));
        Assert.Equal(200m, (await ReadReviewAsync(listing.Id)).PriceAtOpen);
        // One review at a time.
        Assert.False(await RunAsync(l => l.SendToReviewAsync(listing.Id, 200m, AskReview(200m), Now, default)));
        Assert.Equal(1, await CountAsync<MarketplaceReview>());
    }

    [Fact]
    public async Task A_Listing_With_An_Order_Only_Gets_The_Review()
    {
        var (listing, _) = await SaveReservedAsync();
        var before = await ReadListingAsync(listing.Id);

        // Another price than the order's cannot be put on it.
        Assert.False(await RunAsync(l => l.SendToReviewAsync(listing.Id, 50m, AskReview(200m), Now, default)));
        Assert.True(await RunAsync(l => l.SendToReviewAsync(listing.Id, 50m, AskReview(), Now, default)));

        await AssertUnchangedAsync(before);
        Assert.Equal(MarketplaceReviewStatus.PENDING, (await ReadReviewAsync(listing.Id)).Status);
    }

    [Fact]
    public async Task A_Closed_Or_Changed_Listing_Goes_To_No_Review()
    {
        var closed = await SaveClosedAsync(EXPIRED);
        var open = await SaveAsync(Listing("27348562892"));

        Assert.False(await RunAsync(l => l.SendToReviewAsync(closed.Id, 50m, AskReview(), Now, default)));
        Assert.False(await RunAsync(l => l.SendToReviewAsync(open.Id, 49m, AskReview(), Now, default)));

        Assert.Equal(0, await CountAsync<MarketplaceReview>());
        await AssertUnchangedAsync(open);
    }

    [Fact]
    public async Task An_Approval_Puts_It_On_Sale_And_Is_Remembered()
    {
        var listing = await SaveListingAsync(IN_REVIEW);
        await SaveReviewAsync(listing.Id);

        Assert.True(await RunAsync(l => l.ApproveReviewAsync(listing.Id, AdminId, null, NewEnd, Now, default)));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((ACTIVE, Now, NewEnd), (after.Status, after.PublishedAt, after.ExpiresAt));
        Assert.Equal(
            (50m, MarketplaceReviewReason.PRICE_ABOVE, 50m),
            (after.ApprovedPriceCeiling, after.ApprovedReasons, after.PriceCheckedPrice));
        var review = await ReadReviewAsync(listing.Id);
        Assert.Equal((MarketplaceReviewStatus.APPROVED, AdminId, Now), (review.Status, review.DecidedByAdminId, review.DecidedAt));
        // The other admin came later.
        Assert.False(await RunAsync(l => l.ApproveReviewAsync(listing.Id, AdminId, null, NewEnd.AddDays(1), Now, default)));
        Assert.False(await RunAsync(l => l.RejectReviewAsync(listing.Id, AdminId, Note, Now, default)));
        Assert.Equal((ACTIVE, NewEnd), ((await ReadListingAsync(listing.Id)).Status, (await ReadListingAsync(listing.Id)).ExpiresAt));
    }

    [Theory]
    [InlineData(40, MarketplaceReviewReason.PRICE_ABOVE)] // approved for less: says nothing about 50
    [InlineData(60, MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.DORMANT_ACCOUNT)]
    public async Task An_Earlier_Approval_Counts_Only_Up_To_Its_Price(int earlierCeiling, MarketplaceReviewReason expected)
    {
        var listing = await SaveListingAsync(IN_REVIEW, l =>
            (l.ApprovedPriceCeiling, l.ApprovedReasons) = (earlierCeiling, MarketplaceReviewReason.DORMANT_ACCOUNT));
        await SaveReviewAsync(listing.Id);

        Assert.True(await RunAsync(l => l.ApproveReviewAsync(listing.Id, AdminId, null, NewEnd, Now, default)));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((expected, 50m), (after.ApprovedReasons, after.ApprovedPriceCeiling));
    }

    [Fact]
    public async Task An_Approval_That_Was_Not_About_The_Price_Leaves_The_Price_Check_Open()
    {
        var listing = await SaveListingAsync(IN_REVIEW);
        await SaveReviewAsync(listing.Id, r => r.Reasons = MarketplaceReviewReason.PREVIOUSLY_REMOVED);

        Assert.True(await RunAsync(l => l.ApproveReviewAsync(listing.Id, AdminId, null, NewEnd, Now, default)));

        Assert.Null((await ReadListingAsync(listing.Id)).PriceCheckedPrice);
    }

    [Fact]
    public async Task A_Rejection_Closes_It_For_Good()
    {
        var listing = await SaveListingAsync(IN_REVIEW);
        await SaveReviewAsync(listing.Id);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            RunAsync(l => l.RejectReviewAsync(listing.Id, AdminId, " ", Now, default)));
        Assert.True(await RunAsync(l => l.RejectReviewAsync(listing.Id, AdminId, Note, Now, default)));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((CLOSED, REVIEW_REJECTED, AdminId, Note), (after.Status, after.CloseReason, after.ClosedByAdminId, after.CloseNote));
        var review = await ReadReviewAsync(listing.Id);
        Assert.Equal((MarketplaceReviewStatus.REJECTED, Note), (review.Status, review.DecisionNote));
        Assert.False(await RunAsync(l => l.ApproveReviewAsync(listing.Id, AdminId, null, NewEnd, Now, default)));
        Assert.False(await ReopenAsync(listing.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Decision_During_An_Order_Waits_For_Its_End(bool approve)
    {
        var (listing, order) = await SaveReservedAsync(MarketplaceOrderStatus.CLOSED);
        await SaveReviewAsync(listing.Id);

        Assert.True(await RunAsync(l => approve
            ? l.ApproveReviewAsync(listing.Id, AdminId, null, NewEnd, Now, default)
            : l.RejectReviewAsync(listing.Id, AdminId, Note, Now, default)));

        var during = await ReadListingAsync(listing.Id);
        Assert.Equal((RESERVED, order.Id, listing.ExpiresAt), (during.Status, during.ActiveOrderId, during.ExpiresAt));
        Assert.Equal((approve ? 50m : null, approve ? null : REVIEW_REJECTED),
            (during.ApprovedPriceCeiling, during.PendingCloseReason));

        Assert.Equal(approve ? ACTIVE : CLOSED,
            await RunAsync(l => l.ReturnFromOrderAsync(listing.Id, order.Id, Now, default)));
        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((approve ? null : REVIEW_REJECTED, approve ? null : Note, null),
            (after.CloseReason, after.CloseNote, after.PendingCloseReason));
    }

    // ---------------- order ----------------

    [Fact]
    public async Task An_Order_Takes_It_Once_And_Only_At_The_Price_The_Buyer_Saw()
    {
        var listing = await SaveListingAsync(ACTIVE);
        var orderId = Guid.NewGuid();

        Assert.False(await RunAsync(l => l.ReserveAsync(listing.Id, orderId, 49.99m, Now, default)));
        await AssertUnchangedAsync(listing);
        Assert.True(await RunAsync(l => l.ReserveAsync(listing.Id, orderId, 50m, Now, default)));
        Assert.False(await RunAsync(l => l.ReserveAsync(listing.Id, Guid.NewGuid(), 50m, Now, default)));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((RESERVED, orderId), (after.Status, after.ActiveOrderId));
    }

    /// <summary>What happened meanwhile, the first that applies wins.</summary>
    [Theory]
    [InlineData(false, false, false, false, ACTIVE, null)]
    [InlineData(false, false, false, true, IN_REVIEW, null)]
    [InlineData(false, false, true, true, CLOSED, EXPIRED)]
    [InlineData(false, true, true, true, CLOSED, MOVED_TO_PRIVATE_SALE)]
    [InlineData(true, true, true, true, CLOSED, ADMIN_REMOVED)]
    public async Task After_The_Order_It_Returns_To_What_Is_True_Now(
        bool removed, bool inPrivateSale, bool expired, bool reviewWaits,
        MarketplaceListingStatus status, MarketplaceListingCloseReason? reason)
    {
        var (listing, order) = await SaveReservedAsync(MarketplaceOrderStatus.CLOSED);
        if (reviewWaits) await SaveReviewAsync(listing.Id);
        if (removed) Assert.True(await RunAsync(l => l.RemoveByAdminAsync(listing.Id, AdminId, Note, Now, default)));
        if (inPrivateSale) await SaveSaleAsync(TransactionStatus.CREATED);
        if (expired) await ChangeAsync(db => db.Set<MarketplaceListing>().ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, Now)));

        Assert.Equal(status, await RunAsync(l => l.ReturnFromOrderAsync(listing.Id, order.Id, Now, default)));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((status, reason, null), (after.Status, after.CloseReason, after.ActiveOrderId));
        Assert.Equal(status == IN_REVIEW, after.ExpiresAt is null);
        if (reviewWaits)
            Assert.Equal(status == IN_REVIEW ? MarketplaceReviewStatus.PENDING : MarketplaceReviewStatus.WITHDRAWN,
                (await ReadReviewAsync(listing.Id)).Status);
        if (removed) Assert.Equal((AdminId, Note), (after.ClosedByAdminId, after.CloseNote));
    }

    [Fact]
    public async Task Another_Order_Or_One_Still_Running_Returns_Nothing()
    {
        var (listing, order) = await SaveReservedAsync(MarketplaceOrderStatus.CONVERTED);
        await SaveSaleAsync(TransactionStatus.SELLER_CONFIRMED, order.Id);
        var before = await ReadListingAsync(listing.Id);

        Assert.Null(await RunAsync(l => l.ReturnFromOrderAsync(listing.Id, Guid.NewGuid(), Now, default)));
        Assert.False(await RunAsync(l => l.CloseWithOrderAsync(listing.Id, Guid.NewGuid(), SOLD, Now, default)));
        Assert.Null(await RunAsync(l => l.ReturnFromOrderAsync(listing.Id, order.Id, Now, default)));

        await AssertUnchangedAsync(before);
    }

    [Theory]
    [InlineData(SOLD, false, SOLD)]
    [InlineData(SOLD, true, SOLD)]
    [InlineData(SELLER_DID_NOT_DELIVER, false, SELLER_DID_NOT_DELIVER)]
    [InlineData(SELLER_DID_NOT_DELIVER, true, ADMIN_REMOVED)]
    public async Task An_Order_That_Keeps_The_Item_Closes_It(
        MarketplaceListingCloseReason reason, bool removed, MarketplaceListingCloseReason written)
    {
        var (listing, order) = await SaveReservedAsync(MarketplaceOrderStatus.CONVERTED);
        await SaveReviewAsync(listing.Id);
        if (removed) Assert.True(await RunAsync(l => l.RemoveByAdminAsync(listing.Id, AdminId, Note, Now, default)));

        Assert.True(await RunAsync(l => l.CloseWithOrderAsync(listing.Id, order.Id, reason, Now, default)));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((CLOSED, written, null), (after.Status, after.CloseReason, after.PendingCloseReason));
        Assert.Equal(MarketplaceReviewStatus.WITHDRAWN, (await ReadReviewAsync(listing.Id)).Status);
        // A delivery taken back later.
        Assert.Equal(written == SOLD, await RunAsync(l => l.RevertSoldAsync(listing.Id, Now, default)));
        Assert.Equal(written == SOLD ? SELLER_DID_NOT_DELIVER : written, (await ReadListingAsync(listing.Id)).CloseReason);
    }

    // ---------------- closing ----------------

    [Theory]
    [InlineData(ACTIVE)]
    [InlineData(IN_REVIEW)]
    public async Task Everybody_Who_May_Close_An_Open_Listing_Does(MarketplaceListingStatus status)
    {
        (MarketplaceListingCloseReason, Func<ListingTransitions, Guid, Task<bool>>)[] ways =
        [
            (SELLER_REMOVED, (l, id) => l.RemoveBySellerAsync(Seller.Id, id, Now, default)),
            (ADMIN_REMOVED, (l, id) => l.RemoveByAdminAsync(id, AdminId, Note, Now, default)),
            (ITEM_NOT_FOUND, (l, id) => l.CloseUnsellableAsync(id, ITEM_NOT_FOUND, Now, default)),
            (ITEM_NOT_ELIGIBLE, (l, id) => l.CloseUnsellableAsync(id, ITEM_NOT_ELIGIBLE, Now, default)),
            (MOVED_TO_PRIVATE_SALE, async (l, id) => await l.MoveToPrivateSaleAsync(Seller.Id, Asset, Now, default) == id),
        ];
        foreach (var (reason, close) in ways)
        {
            var listing = await SaveListingAsync(status);
            if (status == IN_REVIEW) await SaveReviewAsync(listing.Id);

            Assert.True(await RunAsync(l => close(l, listing.Id)), reason.ToString());

            var after = await ReadListingAsync(listing.Id);
            Assert.Equal((CLOSED, reason, Now), (after.Status, after.CloseReason, after.ClosedAt));
            if (status == IN_REVIEW)
                Assert.Equal(MarketplaceReviewStatus.WITHDRAWN, (await ReadReviewAsync(listing.Id)).Status);
            // Closed once.
            Assert.False(await RunAsync(l => close(l, listing.Id)), reason.ToString());
        }
    }

    [Fact]
    public async Task Nobody_But_An_Admin_Touches_A_Listing_With_An_Order()
    {
        var (listing, order) = await SaveReservedAsync();

        Assert.False(await RunAsync(l => l.RemoveBySellerAsync(Seller.Id, listing.Id, Now, default)));
        Assert.False(await RunAsync(l => l.CloseUnsellableAsync(listing.Id, ITEM_NOT_FOUND, Now, default)));
        Assert.False(await RunAsync(l => l.ExpireAsync(listing.Id, NewEnd.AddDays(1), default)));
        Assert.Null(await RunAsync(l => l.MoveToPrivateSaleAsync(Seller.Id, Asset, Now, default)));
        Assert.True(await RunAsync(l => l.RemoveByAdminAsync(listing.Id, AdminId, Note, Now, default)));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((RESERVED, order.Id, ADMIN_REMOVED), (after.Status, after.ActiveOrderId, after.PendingCloseReason));
    }

    /// <summary>T192: the removal is the last word, so the review ends with it and none opens after it.</summary>
    [Fact]
    public async Task An_Admins_Removal_Is_Not_Replaced_By_A_Rejected_Review()
    {
        var (listing, _) = await SaveReservedAsync();
        await SaveReviewAsync(listing.Id);

        Assert.True(await RunAsync(l => l.RemoveByAdminAsync(listing.Id, AdminId, Note, Now, default)));
        Assert.False(await RunAsync(l => l.RejectReviewAsync(listing.Id, AdminId, "other", Now, default)));
        Assert.False(await RunAsync(l => l.ApproveReviewAsync(listing.Id, AdminId, null, NewEnd, Now, default)));
        Assert.False(await RunAsync(l => l.SendToReviewAsync(listing.Id, 50m, AskReview(), Now, default)));

        var after = await ReadListingAsync(listing.Id);
        Assert.Equal((ADMIN_REMOVED, Note), (after.PendingCloseReason, after.CloseNote));
        Assert.Equal(MarketplaceReviewStatus.WITHDRAWN, (await ReadReviewAsync(listing.Id)).Status);
    }

    /// <summary>06 §9.6: "high volume" is never a listing's reason, and there is always one.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData((int)MarketplaceReviewReason.HIGH_VOLUME)]
    [InlineData((int)(MarketplaceReviewReason.HIGH_VOLUME | MarketplaceReviewReason.PRICE_ABOVE))]
    [InlineData(1 << 20)]
    public async Task Only_A_Listings_Own_Reasons_Open_Its_Review(int reasons)
    {
        var listing = await SaveListingAsync(ACTIVE);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => RunAsync(l => l.SendToReviewAsync(
            listing.Id, 50m, new ListingReviewRequest((MarketplaceReviewReason)reasons, 50m, 10m, Redline), Now, default)));

        await AssertUnchangedAsync(listing);
        Assert.Equal(0, await CountAsync<MarketplaceReview>());
    }

    [Fact]
    public async Task A_Listing_Ends_By_Time_Only_When_Its_Time_Has_Run_Out()
    {
        var listing = await SaveListingAsync(ACTIVE, l => l.ExpiresAt = Now.AddSeconds(1));
        var waiting = await SaveAsync(Listing("27348562892", IN_REVIEW));

        Assert.False(await RunAsync(l => l.ExpireAsync(listing.Id, Now, default)));
        Assert.False(await RunAsync(l => l.ExpireAsync(waiting.Id, NewEnd, default)));
        Assert.True(await RunAsync(l => l.ExpireAsync(listing.Id, Now.AddSeconds(1), default)));

        Assert.Equal(EXPIRED, (await ReadListingAsync(listing.Id)).CloseReason);
    }

    [Fact]
    public async Task Another_Seller_Removes_Nothing_And_A_Removal_Needs_A_Reason()
    {
        var listing = await SaveListingAsync(ACTIVE);

        Assert.False(await RunAsync(l => l.RemoveBySellerAsync(Buyer.Id, listing.Id, Now, default)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RunAsync(l => l.RemoveByAdminAsync(listing.Id, AdminId, "", Now, default)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            RunAsync(l => l.CloseUnsellableAsync(listing.Id, SOLD, Now, default)));

        await AssertUnchangedAsync(listing);
    }

    /// <summary>
    /// Every public transition but the one closing that needs no transaction (05 §12.3.1).
    /// Read from the class: a new one fails below until it has its case there.
    /// </summary>
    public static TheoryData<string> NeedingATransaction => new(typeof(ListingTransitions)
        .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
        .Select(m => m.Name).Where(name => name != nameof(ListingTransitions.ExpireAsync)).Distinct());

    [Theory]
    [MemberData(nameof(NeedingATransaction))]
    public async Task Without_The_Callers_Transaction_Nothing_Changes(string transition)
    {
        // Each on a listing it would change, so that only the missing transaction can stop it.
        MarketplaceListing? listing = null;
        Func<ListingTransitions, Task> change;
        var later = NewEnd.AddDays(1);
        switch (transition)
        {
            case nameof(ListingTransitions.PublishAsync):
                change = l => l.PublishAsync(Listing(), null, NewEnd, Now, default);
                break;
            case nameof(ListingTransitions.ReopenAsync):
                listing = await SaveClosedAsync(EXPIRED);
                change = l => l.ReopenAsync(Seller.Id, listing.Id, TheItem, 50m, null, NewEnd, Now, default);
                break;
            case nameof(ListingTransitions.ChangePriceAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.ChangePriceAsync(Seller.Id, listing.Id, 50m, 45m, 45m, Now, default);
                break;
            case nameof(ListingTransitions.ExtendAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.ExtendAsync(Seller.Id, listing.Id, later, Now, default);
                break;
            case nameof(ListingTransitions.SendToReviewAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.SendToReviewAsync(listing.Id, 50m, AskReview(), Now, default);
                break;
            case nameof(ListingTransitions.ApproveReviewAsync):
                listing = await SaveListingAsync(IN_REVIEW);
                await SaveReviewAsync(listing.Id);
                change = l => l.ApproveReviewAsync(listing.Id, AdminId, null, NewEnd, Now, default);
                break;
            case nameof(ListingTransitions.RejectReviewAsync):
                listing = await SaveListingAsync(IN_REVIEW);
                await SaveReviewAsync(listing.Id);
                change = l => l.RejectReviewAsync(listing.Id, AdminId, Note, Now, default);
                break;
            case nameof(ListingTransitions.ReserveAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.ReserveAsync(listing.Id, Guid.NewGuid(), 50m, Now, default);
                break;
            case nameof(ListingTransitions.ReturnFromOrderAsync):
                var (returning, ended) = await SaveReservedAsync(MarketplaceOrderStatus.CLOSED);
                listing = returning;
                change = l => l.ReturnFromOrderAsync(returning.Id, ended.Id, Now, default);
                break;
            case nameof(ListingTransitions.CloseWithOrderAsync):
                var (sold, delivered) = await SaveReservedAsync(MarketplaceOrderStatus.CONVERTED);
                listing = sold;
                change = l => l.CloseWithOrderAsync(sold.Id, delivered.Id, SOLD, Now, default);
                break;
            case nameof(ListingTransitions.RevertSoldAsync):
                listing = await SaveClosedAsync(SOLD);
                change = l => l.RevertSoldAsync(listing.Id, Now, default);
                break;
            case nameof(ListingTransitions.RemoveBySellerAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.RemoveBySellerAsync(Seller.Id, listing.Id, Now, default);
                break;
            case nameof(ListingTransitions.CloseUnsellableAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.CloseUnsellableAsync(listing.Id, ITEM_NOT_FOUND, Now, default);
                break;
            case nameof(ListingTransitions.RemoveByAdminAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.RemoveByAdminAsync(listing.Id, AdminId, Note, Now, default);
                break;
            case nameof(ListingTransitions.MoveToPrivateSaleAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.MoveToPrivateSaleAsync(Seller.Id, Asset, Now, default);
                break;
            case nameof(ListingTransitions.CloseMissingItemsAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.CloseMissingItemsAsync(Seller.Id, new HashSet<string>(), Now, default);
                break;
            case nameof(ListingTransitions.CloseForDeletedAccountAsync):
                listing = await SaveListingAsync(ACTIVE);
                change = l => l.CloseForDeletedAccountAsync(Seller.Id, Now, default);
                break;
            default:
                throw new InvalidOperationException($"{transition} is new: give it a case here.");
        }
        var before = listing is null ? null : StateOf(await ReadListingAsync(listing.Id));
        var reviews = await CountAsync<MarketplaceReview>();

        await using (var services = Selling())
        await using (var scope = services.CreateAsyncScope())
        {
            var transitions = scope.ServiceProvider.GetRequiredService<ListingTransitions>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => change(transitions));
        }

        Assert.Equal(before, await StateNowAsync());
        Assert.Equal(reviews, await CountAsync<MarketplaceReview>());
        // The same call inside one does change it.
        await RunAsync(async l => { await change(l); return 0; });
        Assert.NotEqual(before, await StateNowAsync());

        async Task<object?> StateNowAsync() =>
            (await ListingsAsync()).SingleOrDefault() is { } only ? StateOf(only) : null;
    }

    /// <summary>
    /// The status has one writer (05 §12.3.1): no other source file assigns it, and none
    /// but the table's own mapping and its migration names the table in SQL.
    /// </summary>
    [Fact]
    public void No_Other_Class_Writes_The_Status()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "Modules", "Skinora.Marketplace")))
            folder = folder.Parent;
        Assert.NotNull(folder);

        var sources = Directory
            .EnumerateFiles(Path.Combine(folder.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            // Generated descriptions of the whole model.
            .Where(f => !f.EndsWith(".Designer.cs", StringComparison.Ordinal)
                && !f.EndsWith("ModelSnapshot.cs", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .ToList();
        List<string> FilesWith(string pattern) =>
            sources.Where(s => Regex.IsMatch(s.Text, pattern)).Select(s => s.Name).Order(StringComparer.Ordinal).ToList();

        // Assigned, set in an object initializer, or given to SetProperty. Comparing is not writing.
        Assert.Equal(
            ["ListingTransitions.cs"],
            FilesWith(@"\bStatus\s*(=(?![=>])|,)\s*[^;\n]*\bMarketplaceListingStatus\.\w+"));
        Assert.Equal(
            ["20261229003338_T182_MarketplaceCore.cs", "MarketplaceListingConfiguration.cs"],
            FilesWith(@"\bMarketplaceListings\b"));
    }

    private Task SaveSaleAsync(TransactionStatus status, Guid? id = null)
    {
        var sale = MarketplaceSeed.Sale(Seller.Id, status, TransactionChannel.P2P, Asset, Buyer.Id);
        if (id is { } given) sale.Id = given;
        return SaveAsync(sale);
    }
}
