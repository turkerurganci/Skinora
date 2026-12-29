using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T182 — every CHECK and unique index of 06 §9.6 refuses what it should. The
/// rows are changed with SQL so that nothing but the database can refuse them;
/// the NULL cases prove that a condition never slips through as UNKNOWN.
/// </summary>
public class MarketplaceSchemaTests : IntegrationTestBase
{
    private const string Now = "SYSUTCDATETIME()";
    private const string Id = "NEWID()";
    private const string Admin = "(SELECT Id FROM Users WHERE SteamId = '76561198000001823')";

    private User _seller = null!;
    private User _buyer = null!;
    private User _admin = null!;
    private MarketplaceProduct _product = null!;
    private int _number;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User { Id = Guid.NewGuid(), SteamId = "76561198000001821", SteamDisplayName = "Seller" };
        _buyer = new User { Id = Guid.NewGuid(), SteamId = "76561198000001822", SteamDisplayName = "Buyer" };
        _admin = new User { Id = Guid.NewGuid(), SteamId = "76561198000001823", SteamDisplayName = "Admin" };
        _product = Product("AK-47 | Redline (Field-Tested)", "ak-47-redline-field-tested");
        context.AddRange(_seller, _buyer, _admin, _product);
        await context.SaveChangesAsync();
    }

    // ---------------- CHECK: listing ----------------

    [Theory]
    [InlineData("Status = 'CLOSED', CloseReason = 'SOLD', ClosedAt = " + Now, null)]
    [InlineData("Status = 'CLOSED', CloseReason = 'SOLD'", "CK_MarketplaceListings_Closed")]
    [InlineData("Status = 'CLOSED', ClosedAt = " + Now, "CK_MarketplaceListings_Closed")]
    [InlineData("Status = 'CLOSED'", "CK_MarketplaceListings_Closed")]
    [InlineData("CloseReason = 'SOLD', ClosedAt = " + Now, "CK_MarketplaceListings_Closed")]
    [InlineData("CloseReason = 'SOLD'", "CK_MarketplaceListings_Closed")]
    [InlineData("ClosedAt = " + Now, "CK_MarketplaceListings_Closed")]
    [InlineData("Status = 'RESERVED', ActiveOrderId = " + Id, null)]
    [InlineData("Status = 'RESERVED'", "CK_MarketplaceListings_Reserved")]
    [InlineData("ActiveOrderId = " + Id, "CK_MarketplaceListings_Reserved")]
    [InlineData("Status = 'IN_REVIEW', ExpiresAt = NULL", null)]
    [InlineData("ExpiresAt = NULL", "CK_MarketplaceListings_ExpiresAt")]
    [InlineData("Status = 'RESERVED', ActiveOrderId = " + Id + ", ExpiresAt = NULL", "CK_MarketplaceListings_ExpiresAt")]
    [InlineData("Price = 0.000001", null)]
    [InlineData("Price = 0", "CK_MarketplaceListings_Price")]
    [InlineData("Price = -1", "CK_MarketplaceListings_Price")]
    [InlineData("WearValue = 0", null)]
    [InlineData("WearValue = 1", null)]
    [InlineData("WearValue = -0.000000001", "CK_MarketplaceListings_WearValue")]
    [InlineData("WearValue = 1.000000001", "CK_MarketplaceListings_WearValue")]
    [InlineData("Status = 'CLOSED', CloseReason = 'ADMIN_REMOVED', ClosedAt = " + Now + ", ClosedByAdminId = " + Admin + ", CloseNote = 'x'", null)]
    [InlineData("Status = 'CLOSED', CloseReason = 'ADMIN_REMOVED', ClosedAt = " + Now + ", CloseNote = 'x'", "CK_MarketplaceListings_AdminClose")]
    [InlineData("Status = 'CLOSED', CloseReason = 'ADMIN_REMOVED', ClosedAt = " + Now + ", ClosedByAdminId = " + Admin, "CK_MarketplaceListings_AdminClose")]
    [InlineData("Status = 'CLOSED', CloseReason = 'REVIEW_REJECTED', ClosedAt = " + Now + ", CloseNote = 'x'", "CK_MarketplaceListings_AdminClose")]
    [InlineData("Status = 'CLOSED', CloseReason = 'REVIEW_REJECTED', ClosedAt = " + Now + ", ClosedByAdminId = " + Admin, "CK_MarketplaceListings_AdminClose")]
    public async Task Listing_Checks(string set, string? refusedBy)
    {
        var listing = await SaveAsync(Listing());
        await AssertUpdateAsync("MarketplaceListings", listing.Id, set, refusedBy);
    }

    // ---------------- CHECK: order ----------------

    private const string Close = "Status = 'CLOSED', ClosedAt = " + Now + ", CloseReason = ";

    [Theory]
    [InlineData(Close + "'BUYER_WITHDREW'", null)]
    [InlineData("Status = 'CLOSED', CloseReason = 'BUYER_WITHDREW'", "CK_MarketplaceOrders_Closed")]
    [InlineData("Status = 'CLOSED', ClosedAt = " + Now, "CK_MarketplaceOrders_Closed")]
    [InlineData("CloseReason = 'BUYER_WITHDREW'", "CK_MarketplaceOrders_Closed")]
    [InlineData("ClosedAt = " + Now, "CK_MarketplaceOrders_Closed")]
    [InlineData("CloseReason = 'BUYER_WITHDREW', ClosedAt = " + Now, "CK_MarketplaceOrders_Closed")]
    [InlineData("Status = 'CONVERTED', ConvertedAt = " + Now, null)]
    [InlineData("Status = 'CONVERTED'", "CK_MarketplaceOrders_Converted")]
    [InlineData("ConvertedAt = " + Now, "CK_MarketplaceOrders_Converted")]
    [InlineData("SellerPayoutAddress = NULL", "CK_MarketplaceOrders_AwaitingSeller")]
    [InlineData("BuyerRefundAddress = NULL", "CK_MarketplaceOrders_AwaitingSeller")]
    [InlineData("BuyerTradeUrl = NULL", "CK_MarketplaceOrders_AwaitingSeller")]
    [InlineData(Close + "'BUYER_WITHDREW', SellerPayoutAddress = NULL, BuyerRefundAddress = NULL, BuyerTradeUrl = NULL", null)]
    [InlineData(Close + "'ACCOUNT_RESTRICTED', RestrictedParty = 'BOTH'", null)]
    [InlineData(Close + "'ACCOUNT_RESTRICTED'", "CK_MarketplaceOrders_RestrictedParty")]
    [InlineData(Close + "'BUYER_WITHDREW', RestrictedParty = 'BUYER'", "CK_MarketplaceOrders_RestrictedParty")]
    [InlineData("RestrictedParty = 'BUYER'", "CK_MarketplaceOrders_RestrictedParty")]
    [InlineData("BuyerId = SellerId", "CK_MarketplaceOrders_Parties")]
    [InlineData("Price = 0.000001, TotalAmount = 0.000001 + CommissionAmount + NetworkFeeAmount", null)]
    [InlineData("Price = 0, TotalAmount = CommissionAmount + NetworkFeeAmount", "CK_MarketplaceOrders_Price")]
    [InlineData("Price = -1, TotalAmount = -1 + CommissionAmount + NetworkFeeAmount", "CK_MarketplaceOrders_Price")]
    [InlineData("CommissionAmount = 0, TotalAmount = Price + NetworkFeeAmount", null)]
    [InlineData("CommissionAmount = -0.000001, TotalAmount = Price - 0.000001 + NetworkFeeAmount", "CK_MarketplaceOrders_CommissionAmount")]
    [InlineData("TotalAmount = TotalAmount + 0.000001", "CK_MarketplaceOrders_TotalAmount")]
    [InlineData("TotalAmount = TotalAmount - 0.000001", "CK_MarketplaceOrders_TotalAmount")]
    [InlineData("TimeoutFrozenAt = " + Now + ", TimeoutFreezeReason = 'MAINTENANCE', TimeoutRemainingSeconds = 60", null)]
    [InlineData("TimeoutFreezeReason = 'MAINTENANCE', TimeoutRemainingSeconds = 60", "CK_MarketplaceOrders_Freeze")]
    [InlineData("TimeoutFrozenAt = " + Now + ", TimeoutRemainingSeconds = 60", "CK_MarketplaceOrders_Freeze")]
    [InlineData("TimeoutFrozenAt = " + Now + ", TimeoutFreezeReason = 'MAINTENANCE'", "CK_MarketplaceOrders_Freeze")]
    [InlineData("TimeoutFrozenAt = " + Now, "CK_MarketplaceOrders_Freeze")]
    [InlineData("TimeoutFreezeReason = 'MAINTENANCE'", "CK_MarketplaceOrders_Freeze")]
    [InlineData("TimeoutRemainingSeconds = 60", "CK_MarketplaceOrders_Freeze")]
    [InlineData(Close + "'SELLER_SIDE_BLOCK', CloseDetail = 'X'", null)]
    [InlineData(Close + "'SELLER_INVENTORY_PRIVATE', CloseDetail = 'X'", null)]
    [InlineData(Close + "'BUYER_SIDE_BLOCK', CloseDetail = 'X'", null)]
    [InlineData(Close + "'SELLER_SIDE_BLOCK'", "CK_MarketplaceOrders_CloseDetail")]
    [InlineData(Close + "'SELLER_INVENTORY_PRIVATE'", "CK_MarketplaceOrders_CloseDetail")]
    [InlineData(Close + "'BUYER_SIDE_BLOCK'", "CK_MarketplaceOrders_CloseDetail")]
    [InlineData(Close + "'SELLER_REJECTED', CloseDetail = 'X'", "CK_MarketplaceOrders_CloseDetail")]
    [InlineData("CloseDetail = 'X'", "CK_MarketplaceOrders_CloseDetail")]
    [InlineData(Close + "'ADMIN_CANCELLED', CloseNote = 'x'", null)]
    [InlineData(Close + "'ADMIN_CANCELLED'", "CK_MarketplaceOrders_CloseNote")]
    [InlineData(Close + "'SELLER_REJECTED', CloseNote = 'x'", "CK_MarketplaceOrders_CloseNote")]
    [InlineData("CloseNote = 'x'", "CK_MarketplaceOrders_CloseNote")]
    public async Task Order_Checks(string set, string? refusedBy)
    {
        var order = await SaveAsync(Order(await SaveAsync(Listing())));
        await AssertUpdateAsync("MarketplaceOrders", order.Id, set, refusedBy);
    }

    // ---------------- CHECK: review ----------------

    [Theory]
    [InlineData("Reasons = 0", "CK_MarketplaceReviews_Reasons")]
    [InlineData("Reasons = -1", "CK_MarketplaceReviews_Reasons")]
    [InlineData("Status = 'WITHDRAWN'", null)]
    [InlineData("Status = 'APPROVED', DecidedAt = " + Now + ", DecidedByAdminId = " + Admin, null)]
    [InlineData("Status = 'APPROVED'", "CK_MarketplaceReviews_Decided")]
    [InlineData("Status = 'APPROVED', DecidedAt = " + Now, "CK_MarketplaceReviews_Decided")]
    [InlineData("Status = 'APPROVED', DecidedByAdminId = " + Admin, "CK_MarketplaceReviews_Decided")]
    [InlineData("Status = 'REJECTED', DecisionNote = 'x', DecidedAt = " + Now, "CK_MarketplaceReviews_Decided")]
    [InlineData("Status = 'REJECTED', DecisionNote = 'x', DecidedByAdminId = " + Admin, "CK_MarketplaceReviews_Decided")]
    [InlineData("Status = 'REJECTED', DecisionNote = 'x', DecidedAt = " + Now + ", DecidedByAdminId = " + Admin, null)]
    [InlineData("Status = 'REJECTED', DecidedAt = " + Now + ", DecidedByAdminId = " + Admin, "CK_MarketplaceReviews_DecisionNote")]
    public async Task Review_Checks(string set, string? refusedBy)
    {
        var review = await SaveAsync(Review(null));
        await AssertUpdateAsync("MarketplaceReviews", review.Id, set, refusedBy);
    }

    /// <summary>A CHECK added later without a test above fails here.</summary>
    [Fact]
    public async Task Every_Check_Is_Tested()
    {
        var tested = new[] { nameof(Listing_Checks), nameof(Order_Checks), nameof(Review_Checks) }
            .SelectMany(m => GetType().GetMethod(m)!.GetCustomAttributes(typeof(InlineDataAttribute), false))
            .Select(a => (string?)((InlineDataAttribute)a).GetData(null!).Single()[1])
            .OfType<string>().Distinct().Order(StringComparer.Ordinal);
        var existing = await Context.Database.SqlQueryRaw<string>(
            "SELECT [name] AS [Value] FROM sys.check_constraints WHERE [name] LIKE 'CK[_]Marketplace%'").ToListAsync();

        Assert.Equal(20, existing.Count);
        Assert.Equal(existing.Order(StringComparer.Ordinal), tested);
    }

    // ---------------- unique indexes ----------------

    [Fact]
    public async Task One_Open_Listing_Per_Item()
    {
        await SaveAsync(Closed(Listing("1")));
        var open = await SaveAsync(Listing("1"));
        await SaveAsync(Closed(Listing("1")));
        await SaveAsync(Listing("2"));

        foreach (var status in Enum.GetValues<MarketplaceListingStatus>().Where(s => s != MarketplaceListingStatus.CLOSED))
        {
            var second = Listing("1");
            second.Status = status;
            second.ActiveOrderId = status == MarketplaceListingStatus.RESERVED ? Guid.NewGuid() : null;
            await AssertDuplicateAsync(second, "UQ_MarketplaceListings_SellerId_ItemAssetId_Open");
        }
        Assert.NotEqual(Guid.Empty, open.Id);
    }

    [Fact]
    public async Task One_Awaiting_Order_Per_Listing_And_Per_Item()
    {
        var listing = await SaveAsync(Closed(Listing("1")));
        var again = await SaveAsync(Listing("1"));
        await SaveAsync(Closed(Order(listing)));
        await SaveAsync(Order(listing));
        await SaveAsync(Closed(Order(listing)));

        var sameListing = Order(listing);
        sameListing.ItemAssetId = "other";
        await AssertDuplicateAsync(sameListing, "UQ_MarketplaceOrders_ListingId_Awaiting");
        await AssertDuplicateAsync(Order(again), "UQ_MarketplaceOrders_SellerId_ItemAssetId_Awaiting");
    }

    [Fact]
    public async Task The_Same_Request_And_The_Same_Number_Open_One_Order()
    {
        var first = await SaveAsync(Order(await SaveAsync(Listing("1"))));
        var other = await SaveAsync(Listing("2"));

        var sameRequest = Order(other);
        sameRequest.ClientRequestId = first.ClientRequestId;
        await AssertDuplicateAsync(sameRequest, "UQ_MarketplaceOrders_BuyerId_ClientRequestId");

        var sameNumber = Order(other);
        sameNumber.Number = first.Number;
        await AssertDuplicateAsync(sameNumber, "UQ_MarketplaceOrders_Number");
    }

    [Fact]
    public async Task One_Pending_Review_Per_Listing_And_Per_Seller()
    {
        var listing = await SaveAsync(Listing("1"));
        var other = await SaveAsync(Listing("2"));
        await SaveAsync(Withdrawn(Review(listing.Id)));
        await SaveAsync(Review(listing.Id));
        await SaveAsync(Review(other.Id));
        await SaveAsync(Withdrawn(Review(null)));
        await SaveAsync(Review(null));

        await AssertDuplicateAsync(Review(listing.Id), "UQ_MarketplaceReviews_ListingId_Pending");
        await AssertDuplicateAsync(Review(null), "UQ_MarketplaceReviews_SellerId_Pending");
    }

    [Fact]
    public async Task One_Fault_Per_Order_And_Per_Period()
    {
        var orders = new List<MarketplaceOrder>();
        for (var i = 0; i < 4; i++)
            orders.Add(await SaveAsync(Closed(Order(await SaveAsync(Listing(i.ToString()))))));
        var period = Guid.NewGuid();
        await SaveAsync(Fault(orders[0], period));
        await SaveAsync(Fault(orders[1], null));
        await SaveAsync(Fault(orders[2], null));

        await AssertDuplicateAsync(Fault(orders[0], null), "UQ_MarketplaceSellerFaults_OrderId");
        await AssertDuplicateAsync(Fault(orders[3], period), "UQ_MarketplaceSellerFaults_SellerId_PeriodId");
    }

    [Fact]
    public async Task Product_Name_Slug_And_Public_Id_Are_Unique()
    {
        await AssertDuplicateAsync(Product(_product.MarketHashName, "x"), "UQ_MarketplaceProducts_MarketHashName");
        await AssertDuplicateAsync(Product("x", _product.Slug), "UQ_MarketplaceProducts_Slug");

        var account = await SaveAsync(new MarketplaceAccount { UserId = _seller.Id });
        await AssertDuplicateAsync(
            new MarketplaceAccount { UserId = _buyer.Id, PublicId = account.PublicId }, "UQ_MarketplaceAccounts_PublicId");
    }

    /// <summary>The unique indexes of 06 §9.6; one added later has to be tested above and listed here.</summary>
    [Fact]
    public async Task Every_Unique_Index_Is_Tested()
    {
        var existing = await Context.Database.SqlQueryRaw<string>(
            "SELECT [name] AS [Value] FROM sys.indexes WHERE is_unique = 1 AND is_primary_key = 0 " +
            "AND OBJECT_NAME(object_id) LIKE 'Marketplace%'").ToListAsync();
        Assert.Equal(
            [
                "UQ_MarketplaceAccounts_PublicId",
                "UQ_MarketplaceListings_SellerId_ItemAssetId_Open",
                "UQ_MarketplaceOrders_BuyerId_ClientRequestId",
                "UQ_MarketplaceOrders_ListingId_Awaiting",
                "UQ_MarketplaceOrders_Number",
                "UQ_MarketplaceOrders_SellerId_ItemAssetId_Awaiting",
                "UQ_MarketplaceProducts_MarketHashName",
                "UQ_MarketplaceProducts_Slug",
                "UQ_MarketplaceReviews_ListingId_Pending",
                "UQ_MarketplaceReviews_SellerId_Pending",
                "UQ_MarketplaceSellerFaults_OrderId",
                "UQ_MarketplaceSellerFaults_SellerId_PeriodId",
            ],
            existing.Order(StringComparer.Ordinal));
    }

    // ---------------- mapping ----------------

    [Fact]
    public async Task A_Listing_Keeps_Its_Values()
    {
        var listing = Listing();
        listing.WearValue = 0.123456789m;
        listing.ApprovedReasons = MarketplaceReviewReason.PRICE_ABOVE | MarketplaceReviewReason.DORMANT_ACCOUNT;
        listing.Networks.Add(new MarketplaceListingNetwork { Network = BlockchainNetwork.TRON });
        listing.Networks.Add(new MarketplaceListingNetwork { Network = BlockchainNetwork.ETHEREUM });
        await SaveAsync(listing);

        await using var ctx = CreateContext();
        var read = await ctx.Set<MarketplaceListing>().Include(l => l.Networks).SingleAsync(l => l.Id == listing.Id);
        Assert.Equal((0.123456789m, listing.ApprovedReasons), (read.WearValue, read.ApprovedReasons));
        Assert.Equal(2, read.Networks.Count);
        Assert.Equal(5, Assert.Single(await ctx.Database.SqlQueryRaw<int>(
            "SELECT ApprovedReasons AS [Value] FROM MarketplaceListings").ToListAsync()));
    }

    [Fact]
    public async Task An_Account_Can_Be_Saved_Not_Selling_And_Defaults_To_Selling()
    {
        await SaveAsync(new MarketplaceAccount { UserId = _seller.Id, IsSelling = false });
        await SaveAsync(new MarketplaceAccount { UserId = _buyer.Id });

        await using var ctx = CreateContext();
        var accounts = await ctx.Set<MarketplaceAccount>().ToDictionaryAsync(a => a.UserId);
        Assert.False(accounts[_seller.Id].IsSelling);
        Assert.True(accounts[_buyer.Id].IsSelling);
        Assert.Equal(TradeEligibilitySnapshot.UNKNOWN, accounts[_buyer.Id].TradeEligibility);
        Assert.NotEqual(default, accounts[_buyer.Id].CreatedAt);
    }

    [Fact]
    public async Task Each_Network_Has_Its_State_Row()
    {
        var states = await Context.Set<MarketplaceNetworkState>().Select(s => s.Network).ToListAsync();
        Assert.Equal(Enum.GetValues<BlockchainNetwork>().Order(), states.Order());
    }

    [Fact]
    public async Task A_Fault_Cannot_Be_Changed()
    {
        var fault = await SaveAsync(Fault(await SaveAsync(Closed(Order(await SaveAsync(Listing())))), null));
        await using var ctx = CreateContext();
        (await ctx.Set<MarketplaceSellerFault>().SingleAsync(f => f.Id == fault.Id)).OccurredAt = DateTime.UtcNow;
        await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
    }

    // ---------------- helpers ----------------

    private static MarketplaceProduct Product(string name, string slug) => new()
    {
        Id = Guid.NewGuid(),
        MarketHashName = name,
        Slug = slug,
        Category = MarketplaceProductCategory.RIFLE,
    };

    private MarketplaceListing Listing(string asset = "1") => new()
    {
        SellerId = _seller.Id,
        ProductId = _product.Id,
        Status = MarketplaceListingStatus.ACTIVE,
        Price = 50m,
        ExpiresAt = DateTime.UtcNow.AddDays(30),
        ItemAssetId = asset,
        ItemClassId = "2",
        ItemCertificate = "00",
        ItemTraceKey = "trace",
        WearValue = 0.2m,
    };

    private static MarketplaceListing Closed(MarketplaceListing listing)
    {
        (listing.Status, listing.CloseReason, listing.ClosedAt) =
            (MarketplaceListingStatus.CLOSED, MarketplaceListingCloseReason.SELLER_REMOVED, DateTime.UtcNow);
        return listing;
    }

    private MarketplaceOrder Order(MarketplaceListing listing) => new()
    {
        Number = ++_number,
        ListingId = listing.Id,
        SellerId = _seller.Id,
        BuyerId = _buyer.Id,
        ItemAssetId = listing.ItemAssetId,
        ClientRequestId = Guid.NewGuid(),
        Status = MarketplaceOrderStatus.AWAITING_SELLER,
        Price = 50m,
        CommissionRate = 0.02m,
        CommissionAmount = 1m,
        NetworkFeeAmount = 0.5m,
        TotalAmount = 51.5m,
        Network = BlockchainNetwork.ETHEREUM,
        SellerPayoutAddress = "0x1111111111111111111111111111111111111111",
        BuyerRefundAddress = "0x2222222222222222222222222222222222222222",
        BuyerTradeUrl = "https://steamcommunity.com/tradeoffer/new/?partner=1&token=x",
        PaymentTimeoutMinutes = 60,
        PaymentGraceMinutes = 25,
        DeliveryTimeoutMinutes = 720,
        ApprovalDeadline = DateTime.UtcNow.AddMinutes(30),
    };

    private static MarketplaceOrder Closed(MarketplaceOrder order)
    {
        (order.Status, order.CloseReason, order.ClosedAt) =
            (MarketplaceOrderStatus.CLOSED, MarketplaceOrderCloseReason.BUYER_WITHDREW, DateTime.UtcNow);
        return order;
    }

    private MarketplaceReview Review(Guid? listingId) => new()
    {
        Id = Guid.NewGuid(),
        SellerId = _seller.Id,
        ListingId = listingId,
        Reasons = MarketplaceReviewReason.PRICE_ABOVE,
        Status = MarketplaceReviewStatus.PENDING,
    };

    private static MarketplaceReview Withdrawn(MarketplaceReview review)
    {
        review.Status = MarketplaceReviewStatus.WITHDRAWN;
        return review;
    }

    private MarketplaceSellerFault Fault(MarketplaceOrder order, Guid? period) => new()
    {
        Id = Guid.NewGuid(),
        SellerId = _seller.Id,
        BuyerId = _buyer.Id,
        OrderId = order.Id,
        Kind = MarketplaceSellerFaultKind.NO_RESPONSE,
        PeriodId = period,
        OccurredAt = DateTime.UtcNow,
    };

    private async Task<T> SaveAsync<T>(T entity) where T : class
    {
        await using var ctx = CreateContext();
        ctx.Add(entity);
        await ctx.SaveChangesAsync();
        return entity;
    }

    private async Task AssertDuplicateAsync<T>(T entity, string index) where T : class
    {
        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(entity));
        Assert.Contains(index, refused.InnerException!.Message, StringComparison.Ordinal);
    }

    private async Task AssertUpdateAsync(string table, Guid id, string set, string? refusedBy)
    {
#pragma warning disable EF1002 // Fixed test text.
        Task<int> Update() => Context.Database.ExecuteSqlRawAsync($"UPDATE [{table}] SET {set} WHERE Id = '{id}'");
#pragma warning restore EF1002
        if (refusedBy is null)
        {
            Assert.Equal(1, await Update());
            return;
        }
        var refused = await Assert.ThrowsAsync<SqlException>(Update);
        Assert.Contains($"\"{refusedBy}\"", refused.Message, StringComparison.Ordinal);
    }
}
