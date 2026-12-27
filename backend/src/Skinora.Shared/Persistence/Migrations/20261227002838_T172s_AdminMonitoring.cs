using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Skinora.Shared.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T172s_AdminMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CountryCode",
                table: "UserLoginLogs",
                type: "char(2)",
                unicode: false,
                fixedLength: true,
                maxLength: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LoginRejections",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Reason = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    SteamId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Detail = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    IpAddress = table.Column<string>(type: "nvarchar(45)", maxLength: 45, nullable: false),
                    CountryCode = table.Column<string>(type: "char(2)", unicode: false, fixedLength: true, maxLength: 2, nullable: true),
                    UserAgent = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LoginRejections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Visits",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClientVisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    VisitorKey = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ActiveSeconds = table.Column<int>(type: "int", nullable: false),
                    IsForeground = table.Column<bool>(type: "bit", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    EndReason = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    EntryRouteKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ReferrerHost = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    DeviceType = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Device = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    CountryCode = table.Column<string>(type: "char(2)", unicode: false, fixedLength: true, maxLength: 2, nullable: true),
                    Locale = table.Column<string>(type: "nvarchar(5)", maxLength: 5, nullable: false),
                    PageViewCount = table.Column<int>(type: "int", nullable: false),
                    ActionCount = table.Column<int>(type: "int", nullable: false),
                    ErrorCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Visits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "VisitEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    VisitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    RouteKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ActionKey = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    Detail = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    OccurredAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VisitEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VisitEvents_Visits_VisitId",
                        column: x => x.VisitId,
                        principalTable: "Visits",
                        principalColumn: "Id");
                });

            migrationBuilder.InsertData(
                table: "SystemSettings",
                columns: new[] { "Id", "Category", "CreatedAt", "DataType", "Description", "IsConfigured", "Key", "UpdatedAt", "UpdatedByAdminId", "Value" },
                values: new object[,]
                {
                    { new Guid("0aa51010-0000-0000-0000-000000000057"), "Retention", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Site ziyaretlerinin (Visit ve adımları VisitEvent) saklama süresi (gün, 06 §3.28, §6.1). Başlangıcı bu süreden eski ziyaretler gece işiyle adımlarıyla birlikte kalıcı silinir (T172s).", true, "retention.visit_days", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "180" },
                    { new Guid("0aa51010-0000-0000-0000-000000000058"), "Monitoring", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Bir UTC gününde kaydedilecek en çok ziyaret adımı (06 §3.29). Aşılınca o gün yeni adım yazılmaz ve bir kez uyarı loglanır; site etkilenmez (T172s).", true, "monitoring.visit_event_daily_cap", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "500000" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Users_CreatedAt",
                table: "Users",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_UserLoginLogs_CreatedAt",
                table: "UserLoginLogs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_TransactionHistory_CreatedAt",
                table: "TransactionHistory",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveries_UpdatedAt",
                table: "NotificationDeliveries",
                column: "UpdatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_FraudFlags_CreatedAt",
                table: "FraudFlags",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Disputes_CreatedAt",
                table: "Disputes",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_BlockchainTransactions_CreatedAt",
                table: "BlockchainTransactions",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_LoginRejections_CreatedAt",
                table: "LoginRejections",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_LoginRejections_SteamId",
                table: "LoginRejections",
                column: "SteamId",
                filter: "[SteamId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_VisitEvents_OccurredAt",
                table: "VisitEvents",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_VisitEvents_TransactionId",
                table: "VisitEvents",
                column: "TransactionId",
                filter: "[TransactionId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_VisitEvents_VisitId_OccurredAt",
                table: "VisitEvents",
                columns: new[] { "VisitId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Visits_StartedAt",
                table: "Visits",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Visits_UserId_StartedAt",
                table: "Visits",
                columns: new[] { "UserId", "StartedAt" },
                filter: "[UserId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UQ_Visits_ClientVisitId_UserId",
                table: "Visits",
                columns: new[] { "ClientVisitId", "UserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LoginRejections");

            migrationBuilder.DropTable(
                name: "VisitEvents");

            migrationBuilder.DropTable(
                name: "Visits");

            migrationBuilder.DropIndex(
                name: "IX_Users_CreatedAt",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_UserLoginLogs_CreatedAt",
                table: "UserLoginLogs");

            migrationBuilder.DropIndex(
                name: "IX_TransactionHistory_CreatedAt",
                table: "TransactionHistory");

            migrationBuilder.DropIndex(
                name: "IX_NotificationDeliveries_UpdatedAt",
                table: "NotificationDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_FraudFlags_CreatedAt",
                table: "FraudFlags");

            migrationBuilder.DropIndex(
                name: "IX_Disputes_CreatedAt",
                table: "Disputes");

            migrationBuilder.DropIndex(
                name: "IX_BlockchainTransactions_CreatedAt",
                table: "BlockchainTransactions");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000057"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000058"));

            migrationBuilder.DropColumn(
                name: "CountryCode",
                table: "UserLoginLogs");
        }
    }
}
