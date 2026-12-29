using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T181 (06 §9.12 step 2) — the block time of an incoming payment and the two
    /// marketplace fields that go with it. Existing rows keep NULL: their block
    /// time was never stored and is not guessed.
    /// </summary>
    /// <remarks>
    /// Down refuses under the same condition as <see cref="T181_MarketplaceChannel"/>:
    /// rolling back this step alone never reaches the check of that one, and would
    /// drop the block times and the admin decisions of marketplace payments.
    /// </remarks>
    public partial class T181_PaymentBlockTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "BlockTime",
                table: "BlockchainTransactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaymentTimingDecision",
                table: "BlockchainTransactions",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RefundEvaluatedAt",
                table: "BlockchainTransactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_BlockchainTransactions_RefundEvaluatedAt_Blocked",
                table: "BlockchainTransactions",
                column: "RefundEvaluatedAt",
                filter: "[PaymentOutcome] = 'REFUND_BLOCKED'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BlockchainTransactions_PaymentTimingDecision",
                table: "BlockchainTransactions",
                sql: "(PaymentTimingDecision IS NULL) OR (Type = 'BUYER_PAYMENT' AND BlockTime IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BlockchainTransactions_RefundEvaluatedAt",
                table: "BlockchainTransactions",
                sql: "(RefundEvaluatedAt IS NULL) OR (PaymentOutcome IS NOT NULL AND PaymentOutcome IN ('REFUND_BLOCKED', 'REFUND_QUEUED'))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(T181_MarketplaceChannel.RefuseDownSql);

            migrationBuilder.DropIndex(
                name: "IX_BlockchainTransactions_RefundEvaluatedAt_Blocked",
                table: "BlockchainTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BlockchainTransactions_PaymentTimingDecision",
                table: "BlockchainTransactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BlockchainTransactions_RefundEvaluatedAt",
                table: "BlockchainTransactions");

            migrationBuilder.DropColumn(
                name: "BlockTime",
                table: "BlockchainTransactions");

            migrationBuilder.DropColumn(
                name: "PaymentTimingDecision",
                table: "BlockchainTransactions");

            migrationBuilder.DropColumn(
                name: "RefundEvaluatedAt",
                table: "BlockchainTransactions");
        }
    }
}
