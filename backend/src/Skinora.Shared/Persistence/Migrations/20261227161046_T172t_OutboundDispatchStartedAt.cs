using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T172t (⚠ PARA) — <c>BlockchainTransactions.DispatchStartedAt</c>: when a
    /// payout or buyer refund was first handed to the signing service.
    /// </summary>
    /// <remarks>
    /// Rows that already had a failed attempt with an unknown outcome
    /// (<c>RetryCount</c> &gt; 0, no hash) get the stamp too: whether they are on
    /// chain is not known, so they must keep ruling a refund out. A row whose
    /// last send was cut off by a crash looks untouched and cannot be found
    /// here — deploy with <c>outbound.dispatch_paused</c> on (DEPLOY_RUNBOOK).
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
                "WHERE [Type] IN (''SELLER_PAYOUT'', ''BUYER_REFUND'') AND [TxHash] IS NULL " +
                "AND [Status] IN (''PENDING'', ''FAILED'') AND [RetryCount] > 0');");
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
