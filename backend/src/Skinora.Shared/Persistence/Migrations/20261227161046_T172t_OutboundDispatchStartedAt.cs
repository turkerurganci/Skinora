using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T172t (⚠ PARA) — <c>BlockchainTransactions.DispatchStartedAt</c>: when a
    /// payout or refund was handed to the signing service.
    /// </summary>
    /// <remarks>
    /// Rows that already had a failed attempt with an unknown outcome
    /// (<c>RetryCount</c> &gt; 0, no hash) get the stamp too: whether they are on
    /// chain is not known, so they must keep ruling a refund out. On TRON every
    /// refund type gets it, because such a row is not sent again; there a queued
    /// refund with <c>DepositRefundCountedAt</c> counts as tried too, even with
    /// <c>RetryCount</c> 0: that column is committed right before the send, so a
    /// crash leaves it behind. Sweeps are never stamped. A PAYOUT (and an Ethereum
    /// refund) whose only send was cut off by a crash looks untouched and cannot be
    /// found here — deploy with <c>outbound.dispatch_paused</c> on and look at the
    /// rows DEPLOY_RUNBOOK §K.10 lists.
    /// EXEC keeps the statement valid in an idempotent script, where the column
    /// does not exist yet when the batch is compiled.
    /// </remarks>
    public partial class T172t_OutboundDispatchStartedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DispatchStartedAt",
                table: "BlockchainTransactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.Sql(
                "EXEC(N'UPDATE [BlockchainTransactions] SET [DispatchStartedAt] = [CreatedAt] " +
                "WHERE [TxHash] IS NULL AND [Status] IN (''PENDING'', ''FAILED'') AND (" +
                "([Type] IN (''SELLER_PAYOUT'', ''BUYER_REFUND'') AND [RetryCount] > 0) " +
                "OR ([Network] = ''TRON'' AND [Type] IN (''BUYER_REFUND'', ''EXCESS_REFUND'', ''WRONG_TOKEN_REFUND'', " +
                "''INCORRECT_AMOUNT_REFUND'', ''LATE_PAYMENT_REFUND'') " +
                "AND ([RetryCount] > 0 OR ([Status] = ''PENDING'' AND [DepositRefundCountedAt] IS NOT NULL))))');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DispatchStartedAt",
                table: "BlockchainTransactions");
        }
    }
}
