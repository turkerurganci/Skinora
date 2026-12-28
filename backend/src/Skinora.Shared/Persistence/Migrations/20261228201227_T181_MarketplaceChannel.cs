using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T181 (06 §9.12 step 1) — the sales channel of a transaction with the
    /// marketplace's own fields, and the P2P part of the completed count.
    /// </summary>
    /// <remarks>
    /// Every existing transaction is P2P (the column's default). Until this
    /// migration all transactions were P2P, so the new count starts as a copy of
    /// the old one. EXEC keeps that statement valid in an idempotent script,
    /// where the column does not exist yet when the batch is compiled.
    /// </remarks>
    public partial class T181_MarketplaceChannel : Migration
    {
        /// <summary>
        /// Turning an order into a P2P row would change its deadlines and P2P's
        /// counts, so Down refuses instead (06 §9.12 "Geri alma").
        /// </summary>
        internal const string RefuseDownSql =
            "IF EXISTS (SELECT 1 FROM [Transactions] WHERE [Channel] <> N'P2P') " +
            "THROW 50181, 'T181 Down refused: marketplace transactions exist; the older schema cannot hold them.', 1;";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "P2PCompletedTransactionCount",
                table: "Users",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Channel",
                table: "Transactions",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "P2P");

            migrationBuilder.AddColumn<int>(
                name: "DeliveryTimeoutMinutes",
                table: "Transactions",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PaymentGraceEndsAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PayoutReleasedAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.Sql(
                "EXEC(N'UPDATE [Users] SET [P2PCompletedTransactionCount] = [CompletedTransactionCount] " +
                "WHERE [CompletedTransactionCount] <> 0');");

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_SellerId_Status_Marketplace",
                table: "Transactions",
                columns: new[] { "SellerId", "Status" },
                filter: "[Channel] = 'MARKETPLACE'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Transactions_Channel",
                table: "Transactions",
                sql: "(Channel = 'P2P' AND PaymentGraceEndsAt IS NULL AND DeliveryTimeoutMinutes IS NULL AND PayoutReleasedAt IS NULL) OR (Channel = 'MARKETPLACE' AND PaymentGraceEndsAt IS NOT NULL AND DeliveryTimeoutMinutes IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RefuseDownSql);

            migrationBuilder.DropIndex(
                name: "IX_Transactions_SellerId_Status_Marketplace",
                table: "Transactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Transactions_Channel",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "P2PCompletedTransactionCount",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Channel",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "DeliveryTimeoutMinutes",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "PaymentGraceEndsAt",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "PayoutReleasedAt",
                table: "Transactions");
        }
    }
}
