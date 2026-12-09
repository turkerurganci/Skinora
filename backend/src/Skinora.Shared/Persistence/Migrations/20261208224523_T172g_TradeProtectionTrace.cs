using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Skinora.Shared.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T172g_TradeProtectionTrace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "BuyerTraceAlreadyHeldAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BuyerTraceBaselineAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BuyerTraceFirstSeenAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BuyerTraceFirstSeenContext",
                table: "Transactions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BuyerTradeUrlInvalidNotifiedAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BuyerTradeUrlInvalidSince",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeliveryUnreadableAlertedAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ItemCertificate",
                table: "Transactions",
                type: "nvarchar(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ItemTraceConfirmedAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ItemTraceKey",
                table: "Transactions",
                type: "nvarchar(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SettlementAnomalySeenAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SettlementUnprotectedFirstSeenAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PartnerInventoryObservations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Phase = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ObservedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Context16MatchCount = table.Column<int>(type: "int", nullable: true),
                    Context2MatchCount = table.Column<int>(type: "int", nullable: true),
                    MatchedAssetId = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    TraceKey = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    Detail = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartnerInventoryObservations", x => x.Id);
                    table.CheckConstraint("CK_PartnerInventoryObservations_Outcome", "Outcome IN ('READ', 'INVALID_LINK', 'UNREADABLE')");
                    table.CheckConstraint("CK_PartnerInventoryObservations_Phase", "Phase IN ('BASELINE', 'DELIVERY', 'SETTLEMENT', 'SETTLEMENT_SELLER')");
                    table.ForeignKey(
                        name: "FK_PartnerInventoryObservations_Transactions_TransactionId",
                        column: x => x.TransactionId,
                        principalTable: "Transactions",
                        principalColumn: "Id");
                });

            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000003d"),
                column: "Description",
                value: "Mutabakat penceresi (gün) — teslimat doğrulandıktan sonra eşyanın izinin sık okunmaya başlandığı an (02 §4.5.1, T172g). `PayoutEligibleAt = teslim anı + bu değer`; bu andan itibaren alıcının teklif listesi okunur ve eşya korumasız bağlamda (2) iki ayrı okumada görülünce ödeme kuyruğa girebilir (ödeme onay kapısı ayrıca). Steam'in 7 günlük takas korumasını kapsamalıdır — 7'nin altına ayarlanamaz (02 §16.2).");

            // T172g: Value moves ONLY while the row holds the OLD seed;
            // an operator-set value is KEPT (T169_OwnerDecisions rule).
            SetIfStillDefault(migrationBuilder, "payout_settlement_days", "7", "8");

            migrationBuilder.InsertData(
                table: "SystemSettings",
                columns: new[] { "Id", "Category", "CreatedAt", "DataType", "Description", "IsConfigured", "Key", "UpdatedAt", "UpdatedByAdminId", "Value" },
                values: new object[,]
                {
                    { new Guid("0aa51010-0000-0000-0000-000000000054"), "Settlement", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Mutabakatta eşyanın izi alıcının korumasız bağlamında (2) iki AYRI okumada görülmeli; iki görüş arasındaki en kısa süre (dakika, T172g). Tek bayat/aykırı okumaya ve sınırdan hemen önce başlatılmış bir geri almanın görünüme gecikmeli yansımasına karşı. Büyütülebilir; 0 ya da geçersiz değer varsayılana (60) düşer — asla 'tek görüş yeter'e değil.", true, "settlement.unprotected_second_sighting_minutes", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "60" },
                    { new Guid("0aa51010-0000-0000-0000-000000000055"), "Settlement", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Mutabakat penceresindeki bir işlemin alıcının teklif listesinin kaç dakikada bir yeniden okunacağı (T172g). Her okuma platform hesabının hız sınırlı kuyruğundan (08 §2.6) iki istek harcar.", true, "settlement.trace_read_interval_minutes", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "15" },
                    { new Guid("0aa51010-0000-0000-0000-000000000056"), "Settlement", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "int", "Mutabakat PayoutEligibleAt'ten bu kadar saat sonra hâlâ doğrulanmadıysa admin'e bir kez eskale edilir (SETTLEMENT_PROTECTION_OVERDUE, T172g) — nedeni ne olursa olsun: eşya hâlâ korumalı bağlamda (16), iki görüş tamamlanmadı ya da anormal ve temiz okumalar dönüşümlü. Ödeme parkta kalır; okunamama eşiği ayrıdır.", true, "settlement.protection_overdue_hours", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "48" }
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Transactions_TraceAlreadyHeld_Baseline",
                table: "Transactions",
                sql: "BuyerTraceAlreadyHeldAt IS NULL OR BuyerTraceBaselineAt IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Transactions_TraceConfirmed_Key",
                table: "Transactions",
                sql: "ItemTraceConfirmedAt IS NULL OR ItemTraceKey IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Transactions_TraceFirstSeenContext",
                table: "Transactions",
                sql: "BuyerTraceFirstSeenContext IS NULL OR BuyerTraceFirstSeenContext IN (2, 16)");

            migrationBuilder.CreateIndex(
                name: "IX_PartnerInventoryObservations_TransactionId_ObservedAt",
                table: "PartnerInventoryObservations",
                columns: new[] { "TransactionId", "ObservedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PartnerInventoryObservations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Transactions_TraceAlreadyHeld_Baseline",
                table: "Transactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Transactions_TraceConfirmed_Key",
                table: "Transactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Transactions_TraceFirstSeenContext",
                table: "Transactions");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000054"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000055"));

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000056"));

            migrationBuilder.DropColumn(
                name: "BuyerTraceAlreadyHeldAt",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "BuyerTraceBaselineAt",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "BuyerTraceFirstSeenAt",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "BuyerTraceFirstSeenContext",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "BuyerTradeUrlInvalidNotifiedAt",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "BuyerTradeUrlInvalidSince",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "DeliveryUnreadableAlertedAt",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "ItemCertificate",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "ItemTraceConfirmedAt",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "ItemTraceKey",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "SettlementAnomalySeenAt",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "SettlementUnprotectedFirstSeenAt",
                table: "Transactions");

            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-00000000003d"),
                column: "Description",
                value: "Mutabakat süresi (gün) — teslimat doğrulandıktan sonra satıcı ödemesinin bekletileceği süre (02 §4.5.1). `PayoutEligibleAt = ItemDeliveredAt + bu değer` olarak ITEM_DELIVERED girişinde hesaplanır; süre dolmadan ne satıcı payout'u ne de depozit sweep'i kuyruğa girer. Steam'in 7 günlük trade geri alma penceresini kapsamalıdır — 7'nin altına ayarlanamaz (02 §16.2).");

            // T172g: Value moves ONLY while the row holds the OLD seed;
            // an operator-set value is KEPT (T169_OwnerDecisions rule).
            SetIfStillDefault(migrationBuilder, "payout_settlement_days", "8", "7");
        }

        /// <summary>Move <paramref name="key"/> to <paramref name="newValue"/> only while it still holds <paramref name="oldValue"/>.</summary>
        private static void SetIfStillDefault(
            MigrationBuilder migrationBuilder, string key, string newValue, string oldValue)
        {
            migrationBuilder.Sql(
                $"UPDATE [SystemSettings] SET [Value] = N'{newValue}', [UpdatedAt] = SYSUTCDATETIME() " +
                $"WHERE [Key] = N'{key}' AND [IsConfigured] = 1 AND [Value] = N'{oldValue}';");
        }
    }
}
