using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T182 (06 §9.12 step 3) — the marketplace's tables and settings, a
    /// marketplace row for every existing user, and the order link on
    /// notifications.
    /// </summary>
    public partial class T182_MarketplaceCore : Migration
    {
        /// <summary>
        /// Every user gets a row, deleted and system ones too: the row is a lock
        /// (05 §12.5). NEWID() is random; the sale count is the user's completed
        /// transactions as the seller. EXEC keeps the statement valid in an
        /// idempotent script, where the table does not exist yet when the batch is
        /// compiled.
        /// </summary>
        internal const string BackfillSql =
            "EXEC(N'INSERT INTO [MarketplaceAccounts] ([UserId], [PublicId], [CompletedSaleCount], [CreatedAt], [UpdatedAt]) " +
            "SELECT u.[Id], NEWID(), (SELECT COUNT(*) FROM [Transactions] t " +
            "WHERE t.[SellerId] = u.[Id] AND t.[Status] = N''COMPLETED'' AND t.[IsDeleted] = 0), " +
            "SYSUTCDATETIME(), SYSUTCDATETIME() FROM [Users] u');";

        /// <summary>
        /// Listings, orders, reviews and faults cannot be rebuilt, so Down refuses
        /// while any exist (06 §9.12 "Geri alma"). Accounts and products can: Up
        /// writes the former again, the price job the latter.
        /// </summary>
        internal const string RefuseDownSql =
            "IF EXISTS (SELECT 1 FROM [MarketplaceListings]) OR EXISTS (SELECT 1 FROM [MarketplaceOrders]) " +
            "OR EXISTS (SELECT 1 FROM [MarketplaceReviews]) OR EXISTS (SELECT 1 FROM [MarketplaceSellerFaults]) " +
            "OR EXISTS (SELECT 1 FROM [Notifications] WHERE [MarketplaceOrderId] IS NOT NULL) " +
            "THROW 50182, 'T182 Down refused: marketplace records exist; the older schema cannot hold them.', 1;";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "MarketplaceOrderId",
                table: "Notifications",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MarketplaceNetworkStates",
                columns: table => new
                {
                    Network = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    LockedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    QueueClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    OrderCapClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    EvaluatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PayoutWaitReason = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceNetworkStates", x => x.Network);
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceProducts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MarketHashName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Slug = table.Column<string>(type: "nvarchar(220)", maxLength: 220, nullable: false),
                    Category = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Weapon = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Exterior = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    IsStatTrak = table.Column<bool>(type: "bit", nullable: false),
                    IsSouvenir = table.Column<bool>(type: "bit", nullable: false),
                    Rarity = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    IconUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SteamPrice = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    SteamPriceFetchedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SteamPriceAttemptedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceProducts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceListings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SellerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CloseReason = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    PendingCloseReason = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ClosedByAdminId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CloseNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Price = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    PublishedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ExpiryNoticeSentAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ActiveOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ItemAssetId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ItemClassId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ItemInstanceId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    ItemCertificate = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    ItemTraceKey = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    WearValue = table.Column<decimal>(type: "decimal(10,9)", precision: 10, scale: 9, nullable: false),
                    PaintSeed = table.Column<int>(type: "int", nullable: false),
                    PhaseName = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    Stickers = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    PriceCheckedPrice = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    ApprovedPriceCeiling = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    ApprovedReasons = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceListings", x => x.Id);
                    table.CheckConstraint("CK_MarketplaceListings_AdminClose", "[CloseReason] IS NULL OR [CloseReason] NOT IN ('ADMIN_REMOVED', 'REVIEW_REJECTED') OR ([ClosedByAdminId] IS NOT NULL AND [CloseNote] IS NOT NULL)");
                    table.CheckConstraint("CK_MarketplaceListings_Closed", "([Status] = 'CLOSED' AND [CloseReason] IS NOT NULL AND [ClosedAt] IS NOT NULL) OR ([Status] <> 'CLOSED' AND [CloseReason] IS NULL AND [ClosedAt] IS NULL)");
                    table.CheckConstraint("CK_MarketplaceListings_ExpiresAt", "[Status] NOT IN ('ACTIVE', 'RESERVED') OR [ExpiresAt] IS NOT NULL");
                    table.CheckConstraint("CK_MarketplaceListings_Price", "[Price] > 0");
                    table.CheckConstraint("CK_MarketplaceListings_Reserved", "([Status] = 'RESERVED' AND [ActiveOrderId] IS NOT NULL) OR ([Status] <> 'RESERVED' AND [ActiveOrderId] IS NULL)");
                    table.CheckConstraint("CK_MarketplaceListings_WearValue", "[WearValue] >= 0 AND [WearValue] <= 1");
                    table.ForeignKey(
                        name: "FK_MarketplaceListings_MarketplaceProducts_ProductId",
                        column: x => x.ProductId,
                        principalTable: "MarketplaceProducts",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceListings_Users_ClosedByAdminId",
                        column: x => x.ClosedByAdminId,
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceListings_Users_SellerId",
                        column: x => x.SellerId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceListingNetworks",
                columns: table => new
                {
                    ListingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Network = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceListingNetworks", x => new { x.ListingId, x.Network });
                    table.ForeignKey(
                        name: "FK_MarketplaceListingNetworks_MarketplaceListings_ListingId",
                        column: x => x.ListingId,
                        principalTable: "MarketplaceListings",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceOrders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    ListingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SellerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BuyerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemAssetId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ClientRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CloseReason = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    CloseDetail = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    CloseNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RestrictedParty = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    Price = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    CommissionRate = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: false),
                    CommissionAmount = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    NetworkFeeAmount = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false),
                    Network = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SellerPayoutAddress = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    BuyerRefundAddress = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    BuyerTradeUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    PaymentTimeoutMinutes = table.Column<int>(type: "int", nullable: false),
                    PaymentGraceMinutes = table.Column<int>(type: "int", nullable: false),
                    DeliveryTimeoutMinutes = table.Column<int>(type: "int", nullable: false),
                    ApprovalDeadline = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ApprovalReminderSentAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ApprovalStartedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ApprovalFirstAttemptedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ApprovalAttempts = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    TimeoutFrozenAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TimeoutFreezeReason = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    TimeoutRemainingSeconds = table.Column<int>(type: "int", nullable: true),
                    ConvertedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ClosedByAdminId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PayoutQueuedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceOrders", x => x.Id);
                    table.CheckConstraint("CK_MarketplaceOrders_AwaitingSeller", "[Status] <> 'AWAITING_SELLER' OR ([SellerPayoutAddress] IS NOT NULL AND [BuyerRefundAddress] IS NOT NULL AND [BuyerTradeUrl] IS NOT NULL)");
                    table.CheckConstraint("CK_MarketplaceOrders_Closed", "([Status] = 'CLOSED' AND [CloseReason] IS NOT NULL AND [ClosedAt] IS NOT NULL) OR ([Status] <> 'CLOSED' AND [CloseReason] IS NULL AND [ClosedAt] IS NULL)");
                    table.CheckConstraint("CK_MarketplaceOrders_CloseDetail", "([CloseDetail] IS NOT NULL AND [CloseReason] IS NOT NULL AND [CloseReason] IN ('SELLER_SIDE_BLOCK', 'SELLER_INVENTORY_PRIVATE', 'BUYER_SIDE_BLOCK')) OR ([CloseDetail] IS NULL AND ([CloseReason] IS NULL OR [CloseReason] NOT IN ('SELLER_SIDE_BLOCK', 'SELLER_INVENTORY_PRIVATE', 'BUYER_SIDE_BLOCK')))");
                    table.CheckConstraint("CK_MarketplaceOrders_CloseNote", "([CloseNote] IS NOT NULL AND [CloseReason] IS NOT NULL AND [CloseReason] = 'ADMIN_CANCELLED') OR ([CloseNote] IS NULL AND ([CloseReason] IS NULL OR [CloseReason] <> 'ADMIN_CANCELLED'))");
                    table.CheckConstraint("CK_MarketplaceOrders_CommissionAmount", "[CommissionAmount] >= 0");
                    table.CheckConstraint("CK_MarketplaceOrders_Converted", "([Status] = 'CONVERTED' AND [ConvertedAt] IS NOT NULL) OR ([Status] <> 'CONVERTED' AND [ConvertedAt] IS NULL)");
                    table.CheckConstraint("CK_MarketplaceOrders_Freeze", "([TimeoutFrozenAt] IS NULL AND [TimeoutFreezeReason] IS NULL AND [TimeoutRemainingSeconds] IS NULL) OR ([TimeoutFrozenAt] IS NOT NULL AND [TimeoutFreezeReason] IS NOT NULL AND [TimeoutRemainingSeconds] IS NOT NULL)");
                    table.CheckConstraint("CK_MarketplaceOrders_Parties", "[SellerId] <> [BuyerId]");
                    table.CheckConstraint("CK_MarketplaceOrders_Price", "[Price] > 0");
                    table.CheckConstraint("CK_MarketplaceOrders_RestrictedParty", "([RestrictedParty] IS NOT NULL AND [CloseReason] IS NOT NULL AND [CloseReason] = 'ACCOUNT_RESTRICTED') OR ([RestrictedParty] IS NULL AND ([CloseReason] IS NULL OR [CloseReason] <> 'ACCOUNT_RESTRICTED'))");
                    table.CheckConstraint("CK_MarketplaceOrders_TotalAmount", "[TotalAmount] = [Price] + [CommissionAmount] + [NetworkFeeAmount]");
                    table.ForeignKey(
                        name: "FK_MarketplaceOrders_MarketplaceListings_ListingId",
                        column: x => x.ListingId,
                        principalTable: "MarketplaceListings",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceOrders_Users_BuyerId",
                        column: x => x.BuyerId,
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceOrders_Users_ClosedByAdminId",
                        column: x => x.ClosedByAdminId,
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceOrders_Users_SellerId",
                        column: x => x.SellerId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SellerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ListingId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Reasons = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    PriceAtOpen = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    SteamPriceAtOpen = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    VolumeCountAtOpen = table.Column<int>(type: "int", nullable: true),
                    VolumeAmountAtOpen = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DecidedByAdminId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceReviews", x => x.Id);
                    table.CheckConstraint("CK_MarketplaceReviews_Decided", "[Status] NOT IN ('APPROVED', 'REJECTED') OR ([DecidedAt] IS NOT NULL AND [DecidedByAdminId] IS NOT NULL)");
                    table.CheckConstraint("CK_MarketplaceReviews_DecisionNote", "[Status] <> 'REJECTED' OR [DecisionNote] IS NOT NULL");
                    table.CheckConstraint("CK_MarketplaceReviews_Reasons", "[Reasons] > 0");
                    table.ForeignKey(
                        name: "FK_MarketplaceReviews_MarketplaceListings_ListingId",
                        column: x => x.ListingId,
                        principalTable: "MarketplaceListings",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceReviews_Users_DecidedByAdminId",
                        column: x => x.DecidedByAdminId,
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceReviews_Users_SellerId",
                        column: x => x.SellerId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceSellerFaults",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SellerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BuyerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OccurredAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceSellerFaults", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MarketplaceSellerFaults_MarketplaceOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "MarketplaceOrders",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceSellerFaults_Users_BuyerId",
                        column: x => x.BuyerId,
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceSellerFaults_Users_SellerId",
                        column: x => x.SellerId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "MarketplaceAccounts",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PublicId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LockedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsSelling = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    NoResponseSince = table.Column<DateTime>(type: "datetime2", nullable: true),
                    NoResponsePeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    InventoryPrivateSince = table.Column<DateTime>(type: "datetime2", nullable: true),
                    InventoryPrivatePeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SalesBannedUntil = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SalesFaultsCountedFrom = table.Column<DateTime>(type: "datetime2", nullable: true),
                    BuyerBannedUntil = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ActiveSellerReviewId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    VolumeRuleExemptUntil = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TradeEligibility = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, defaultValue: "UNKNOWN"),
                    TradeEligibilityCheckedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    InventoryReadAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ApprovalSampleCount = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    AverageApprovalSeconds = table.Column<int>(type: "int", nullable: true),
                    DeliverySampleCount = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    DeliveryRate = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: true),
                    CompletedSaleCount = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketplaceAccounts", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_MarketplaceAccounts_MarketplaceReviews_ActiveSellerReviewId",
                        column: x => x.ActiveSellerReviewId,
                        principalTable: "MarketplaceReviews",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_MarketplaceAccounts_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.Sql(BackfillSql);

            migrationBuilder.InsertData(
                table: "MarketplaceNetworkStates",
                columns: new[] { "Network", "EvaluatedAt", "LockedAt", "OrderCapClosedAt", "PayoutWaitReason", "QueueClosedAt" },
                values: new object[,]
                {
                    { "ETHEREUM", null, null, null, null, null },
                    { "TRON", null, null, null, null, null }
                });

            migrationBuilder.InsertData(
                table: "SystemSettings",
                columns: new[] { "Id", "Category", "CreatedAt", "DataType", "Description", "IsConfigured", "Key", "UpdatedAt", "UpdatedByAdminId", "Value" },
                values: new object[,]
                {
                    { new Guid("0aa51010-0000-0000-0000-000000000059"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "bool", "Pazar yerinin tek açma/kapama ayarı (05 §12.13). Kapalıyken liste, yeni ilan ve yeni sipariş yoktur; onaylanmış siparişler ve özel satış sürer. T207'ye kadar açılamaz.", true, "marketplace.enabled", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "false" },
                    { new Guid("0aa51010-0000-0000-0000-00000000005a"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "bool", "Pazar yerinde Ethereum ile ilan ve sipariş kabul edilsin mi.", true, "marketplace.ethereum.enabled", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "true" },
                    { new Guid("0aa51010-0000-0000-0000-00000000005b"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "bool", "Pazar yerinde TRON ile ilan ve sipariş kabul edilsin mi. Açmak için marketplace.tron.order_cap 0'dan büyük olmalı; elle doğrulanan ön koşullar 05 §12.13'tedir.", true, "marketplace.tron.enabled", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "false" },
                    { new Guid("0aa51010-0000-0000-0000-00000000005c"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Satıcının gelen siparişi onaylaması için tanınan süre.", true, "marketplace.approval_timeout_minutes", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "30" },
                    { new Guid("0aa51010-0000-0000-0000-00000000005d"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Satıcı onayından sonra alıcının ödeme süresi. Siparişte sabitlenir.", true, "marketplace.payment_timeout_minutes", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "60" },
                    { new Guid("0aa51010-0000-0000-0000-00000000005e"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Ödemeden sonra satıcının eşyayı gönderme süresi. Siparişte sabitlenir.", true, "marketplace.delivery_timeout_minutes", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "720" },
                    { new Guid("0aa51010-0000-0000-0000-00000000005f"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Ödeme süresi dolduktan sonra, süresinde yapılmış bir Ethereum ödemesinin kesinleşmesinin beklendiği süre (05 §12.7).", true, "marketplace.ethereum.payment_grace_minutes", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "25" },
                    { new Guid("0aa51010-0000-0000-0000-000000000060"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Ödeme süresi dolduktan sonra, süresinde yapılmış bir TRON ödemesinin kesinleşmesinin beklendiği süre (05 §12.7).", true, "marketplace.tron.payment_grace_minutes", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "5" },
                    { new Guid("0aa51010-0000-0000-0000-000000000061"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "İlanın yayında kaldığı süre.", true, "marketplace.listing_lifetime_days", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "30" },
                    { new Guid("0aa51010-0000-0000-0000-000000000062"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "İlanın bitişinden kaç gün önce satıcıya haber verileceği. İlan ömründen kısa olmalı.", true, "marketplace.listing_expiry_notice_days", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "3" },
                    { new Guid("0aa51010-0000-0000-0000-000000000063"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Bir satıcının aynı anda açık tutabileceği ilan sayısı.", true, "marketplace.listing_limit", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "100" },
                    { new Guid("0aa51010-0000-0000-0000-000000000064"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Yeni hesabın aynı anda açık tutabileceği ilan sayısı. Olağan sınırı aşamaz.", true, "marketplace.listing_limit_new_account", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "10" },
                    { new Guid("0aa51010-0000-0000-0000-000000000065"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Satıcının onaylayıp henüz teslim etmediği sipariş sayısının sınırı.", true, "marketplace.seller_undelivered_limit", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "5" },
                    { new Guid("0aa51010-0000-0000-0000-000000000066"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Yeni hesapta satıcının açık sipariş sınırı. Olağan sınırı aşamaz.", true, "marketplace.seller_undelivered_limit_new_account", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "3" },
                    { new Guid("0aa51010-0000-0000-0000-000000000067"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Alıcının onay ya da ödeme bekleyen sipariş sayısının sınırı.", true, "marketplace.buyer_open_order_limit", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "3" },
                    { new Guid("0aa51010-0000-0000-0000-000000000068"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Yeni hesapta alıcının açık sipariş sınırı. Olağan sınırı aşamaz.", true, "marketplace.buyer_open_order_limit_new_account", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "3" },
                    { new Guid("0aa51010-0000-0000-0000-000000000069"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Bir alıcının aynı satıcıda onay bekleyen sipariş sayısının sınırı.", true, "marketplace.buyer_pending_per_seller_limit", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "1" },
                    { new Guid("0aa51010-0000-0000-0000-00000000006a"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Yeni hesapta aynı satıcıda bekleyen sipariş sınırı. Olağan sınırı aşamaz.", true, "marketplace.buyer_pending_per_seller_limit_new_account", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "1" },
                    { new Guid("0aa51010-0000-0000-0000-00000000006b"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Alıcının vazgeçmesiyle ya da alıcı kaynaklı engelle onaydan önce kapanan siparişlerin 24 saatlik sınırı.", true, "marketplace.buyer_preapproval_close_limit", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "5" },
                    { new Guid("0aa51010-0000-0000-0000-00000000006c"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Yeni hesapta onaydan önce kapanan siparişlerin 24 saatlik sınırı. Olağan sınırı aşamaz.", true, "marketplace.buyer_preapproval_close_limit_new_account", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "3" },
                    { new Guid("0aa51010-0000-0000-0000-00000000006d"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Onaylandığı hâlde ödenmeden biten siparişlerin 24 saatlik sınırı.", true, "marketplace.buyer_unpaid_limit", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "3" },
                    { new Guid("0aa51010-0000-0000-0000-00000000006e"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Yeni hesapta ödenmeden biten siparişlerin 24 saatlik sınırı. Olağan sınırı aşamaz.", true, "marketplace.buyer_unpaid_limit_new_account", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "2" },
                    { new Guid("0aa51010-0000-0000-0000-00000000006f"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Denetimden geçemeyen \"Satın al\" denemelerinin saatlik sınırı.", true, "marketplace.failed_buy_attempt_limit", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "10" },
                    { new Guid("0aa51010-0000-0000-0000-000000000070"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Yeni hesapta geçemeyen \"Satın al\" denemelerinin saatlik sınırı. Olağan sınırı aşamaz.", true, "marketplace.failed_buy_attempt_limit_new_account", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "10" },
                    { new Guid("0aa51010-0000-0000-0000-000000000071"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Satış yasağı için olayların sayıldığı süre.", true, "marketplace.seller_ban_window_days", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "7" },
                    { new Guid("0aa51010-0000-0000-0000-000000000072"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Pencere içinde kaç olayda satış yasağı verileceği.", true, "marketplace.seller_ban_event_count", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "3" },
                    { new Guid("0aa51010-0000-0000-0000-000000000073"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Satış yasağı için olayların en az kaç farklı alıcıdan gelmesi gerektiği. Olay sayısını aşamaz.", true, "marketplace.seller_ban_distinct_buyers", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "3" },
                    { new Guid("0aa51010-0000-0000-0000-000000000074"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Satış yasağının süresi.", true, "marketplace.seller_ban_hours", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "24" },
                    { new Guid("0aa51010-0000-0000-0000-000000000075"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Pazar yerinde satın alma yasağının süresi. Özel satışı etkilemez.", true, "marketplace.buyer_ban_hours", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "24" },
                    { new Guid("0aa51010-0000-0000-0000-000000000076"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "bool", "Pazar yerinin Steam fiyat istemcisi çalışsın mı. Pazar yeri açıkken kapatılamaz.", true, "marketplace.steam_price_enabled", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "false" },
                    { new Guid("0aa51010-0000-0000-0000-000000000077"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "decimal", "İlan fiyatı Steam fiyatını bu orandan fazla aşarsa ilan incelemeye düşer (1.00 = %100 üstü).", true, "marketplace.price_above_ratio", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "1.00" },
                    { new Guid("0aa51010-0000-0000-0000-000000000078"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "decimal", "İlan fiyatı Steam fiyatının bu orandan fazla altındaysa ilan incelemeye düşer.", true, "marketplace.price_below_ratio", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "0.60" },
                    { new Guid("0aa51010-0000-0000-0000-000000000079"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Dönem içinde satıcıyı incelemeye düşüren sipariş sayısı.", true, "marketplace.high_volume_order_count", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "20" },
                    { new Guid("0aa51010-0000-0000-0000-00000000007a"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "decimal", "Dönem içinde satıcıyı incelemeye düşüren toplam tutar.", true, "marketplace.high_volume_amount_usdt", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "10000" },
                    { new Guid("0aa51010-0000-0000-0000-00000000007b"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Yüksek hacmin sayıldığı dönem; onaydan sonraki muafiyet de bu kadardır.", true, "marketplace.high_volume_period_hours", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "24" },
                    { new Guid("0aa51010-0000-0000-0000-00000000007c"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "decimal", "Ağın ortak günlük tavanından pazar yeri ödemelerine ayrılan oran. Sonuç kuruşa aşağı yuvarlanır.", true, "marketplace.payout_share_ratio", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "0.666667" },
                    { new Guid("0aa51010-0000-0000-0000-00000000007d"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "decimal", "Günlük iade tavanından pazar yeri iadelerine ayrılan oran.", true, "marketplace.refund_share_ratio", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "0.50" },
                    { new Guid("0aa51010-0000-0000-0000-00000000007e"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "decimal", "Bir ağda ödenmiş ama gitmemiş toplamın o ağı yeni siparişe kapatan sınırı. Elle girilen sabittir.", true, "marketplace.payout_queue_close_usdt", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "60000" },
                    { new Guid("0aa51010-0000-0000-0000-00000000007f"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "decimal", "Kapanan ağın yeniden açılacağı toplam: kapanma sınırının bu oranı.", true, "marketplace.payout_queue_reopen_ratio", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "0.90" },
                    { new Guid("0aa51010-0000-0000-0000-000000000080"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Sırada bu süreden uzun bekleyen ödeme için yöneticiye alarm gider.", true, "marketplace.payout_wait_alarm_hours", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "72" },
                    { new Guid("0aa51010-0000-0000-0000-000000000081"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "TRON'da aynı anda sürebilecek pazar yeri siparişi. 0 = TRON'da sipariş yok; TRON açıkken 0 yapılamaz.", true, "marketplace.tron.order_cap", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "0" },
                    { new Guid("0aa51010-0000-0000-0000-000000000082"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Pazar yerinin dakikadaki Steam envanter okuması. Biri satıcı onayına ayrılır; 4'ün altında yeni alıcının takas denetimi bir dakikaya sığmaz (08 §11.2).", true, "marketplace.steam_inventory_reads_per_minute", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "4" },
                    { new Guid("0aa51010-0000-0000-0000-000000000083"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Saatte arka planda envanteri okunan satıcı sayısı. 0 = kapalı (08 §11.2).", true, "marketplace.background_inventory_reads_per_hour", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "12" },
                    { new Guid("0aa51010-0000-0000-0000-000000000084"), "Marketplace", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "İşleme dönüşmeyen siparişlerin, kapanmış ilanların ve satıcı olaylarının saklama süresi (06 §9.11).", true, "retention.marketplace_days", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "365" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceAccounts_ActiveSellerReviewId",
                table: "MarketplaceAccounts",
                column: "ActiveSellerReviewId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceAccounts_InventoryReadAt",
                table: "MarketplaceAccounts",
                column: "InventoryReadAt");

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceAccounts_PublicId",
                table: "MarketplaceAccounts",
                column: "PublicId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceListings_ClosedByAdminId",
                table: "MarketplaceListings",
                column: "ClosedByAdminId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceListings_ExpiresAt_Active",
                table: "MarketplaceListings",
                column: "ExpiresAt",
                filter: "[Status] = 'ACTIVE'");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceListings_ProductId_Price_Active",
                table: "MarketplaceListings",
                columns: new[] { "ProductId", "Price" },
                filter: "[Status] = 'ACTIVE'");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceListings_SellerId_CloseReason_AdminRemoved",
                table: "MarketplaceListings",
                columns: new[] { "SellerId", "CloseReason" },
                filter: "[CloseReason] = 'ADMIN_REMOVED'");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceListings_SellerId_Status",
                table: "MarketplaceListings",
                columns: new[] { "SellerId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceListings_SellerId_ItemAssetId_Open",
                table: "MarketplaceListings",
                columns: new[] { "SellerId", "ItemAssetId" },
                unique: true,
                filter: "[Status] <> 'CLOSED'");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceOrders_ApprovalDeadline_Awaiting",
                table: "MarketplaceOrders",
                column: "ApprovalDeadline",
                filter: "[Status] = 'AWAITING_SELLER'");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceOrders_BuyerId_ClosedAt",
                table: "MarketplaceOrders",
                columns: new[] { "BuyerId", "ClosedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceOrders_ClosedByAdminId",
                table: "MarketplaceOrders",
                column: "ClosedByAdminId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceOrders_PayoutQueuedAt",
                table: "MarketplaceOrders",
                column: "PayoutQueuedAt",
                filter: "[PayoutQueuedAt] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceOrders_SellerId_CreatedAt",
                table: "MarketplaceOrders",
                columns: new[] { "SellerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceOrders_BuyerId_ClientRequestId",
                table: "MarketplaceOrders",
                columns: new[] { "BuyerId", "ClientRequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceOrders_ListingId_Awaiting",
                table: "MarketplaceOrders",
                column: "ListingId",
                unique: true,
                filter: "[Status] = 'AWAITING_SELLER'");

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceOrders_Number",
                table: "MarketplaceOrders",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceOrders_SellerId_ItemAssetId_Awaiting",
                table: "MarketplaceOrders",
                columns: new[] { "SellerId", "ItemAssetId" },
                unique: true,
                filter: "[Status] = 'AWAITING_SELLER'");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceProducts_Category_Weapon",
                table: "MarketplaceProducts",
                columns: new[] { "Category", "Weapon" });

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceProducts_MarketHashName",
                table: "MarketplaceProducts",
                column: "MarketHashName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceProducts_Slug",
                table: "MarketplaceProducts",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceReviews_DecidedByAdminId",
                table: "MarketplaceReviews",
                column: "DecidedByAdminId");

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceReviews_ListingId_Pending",
                table: "MarketplaceReviews",
                column: "ListingId",
                unique: true,
                filter: "[Status] = 'PENDING' AND [ListingId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceReviews_SellerId_Pending",
                table: "MarketplaceReviews",
                column: "SellerId",
                unique: true,
                filter: "[Status] = 'PENDING' AND [ListingId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceSellerFaults_BuyerId",
                table: "MarketplaceSellerFaults",
                column: "BuyerId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketplaceSellerFaults_SellerId_OccurredAt",
                table: "MarketplaceSellerFaults",
                columns: new[] { "SellerId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceSellerFaults_OrderId",
                table: "MarketplaceSellerFaults",
                column: "OrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UQ_MarketplaceSellerFaults_SellerId_PeriodId",
                table: "MarketplaceSellerFaults",
                columns: new[] { "SellerId", "PeriodId" },
                unique: true,
                filter: "[PeriodId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RefuseDownSql);

            migrationBuilder.DropTable(
                name: "MarketplaceAccounts");

            migrationBuilder.DropTable(
                name: "MarketplaceListingNetworks");

            migrationBuilder.DropTable(
                name: "MarketplaceNetworkStates");

            migrationBuilder.DropTable(
                name: "MarketplaceSellerFaults");

            migrationBuilder.DropTable(
                name: "MarketplaceReviews");

            migrationBuilder.DropTable(
                name: "MarketplaceOrders");

            migrationBuilder.DropTable(
                name: "MarketplaceListings");

            migrationBuilder.DropTable(
                name: "MarketplaceProducts");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000059"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000005a"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000005b"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000005c"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000005d"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000005e"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000005f"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000060"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000061"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000062"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000063"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000064"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000065"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000066"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000067"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000068"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000069"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000006a"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000006b"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000006c"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000006d"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000006e"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000006f"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000070"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000071"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000072"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000073"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000074"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000075"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000076"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000077"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000078"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000079"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000007a"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000007b"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000007c"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000007d"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000007e"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000007f"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000080"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000081"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000082"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000083"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000084"));

            migrationBuilder.DropColumn(
                name: "MarketplaceOrderId",
                table: "Notifications");
        }
    }
}
