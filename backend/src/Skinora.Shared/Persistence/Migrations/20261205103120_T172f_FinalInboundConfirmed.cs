using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T172f (⚠ PARA) — data correction only, no schema change. Since T172f the
    /// webhook writes a late payment (<c>payment.late_detected</c>) and a wrong
    /// token (<c>payment.wrong_token</c>) at <c>CONFIRMED</c>: both services
    /// report them only for a transfer that is already final (TRON solidified,
    /// Ethereum finalized — 08 §3.4, §3.7.4) and no later event confirms them.
    /// Rows written before T172f stayed <c>DETECTED</c> forever, so the
    /// deposit reconciliation (CONFIRMED only) missed them. This moves exactly
    /// those rows to <c>CONFIRMED</c>:
    /// <list type="bullet">
    ///   <item><c>WRONG_TOKEN_INCOMING</c> still <c>DETECTED</c> — nothing ever
    ///   confirmed this type;</item>
    ///   <item><c>BUYER_PAYMENT</c> still <c>DETECTED</c> recorded at or after
    ///   its transaction's cancellation (<c>CreatedAt &gt;= CancelledAt</c>) —
    ///   the post-cancel monitor's late payment. A payment recorded BEFORE the
    ///   cancellation waited for a payment-confirmed that never came; whether
    ///   it is on chain is not known here, so it is left as it is (the
    ///   reconciliation then shows it, which is the right signal).</item>
    /// </list>
    /// <c>ConfirmedAt</c> = <c>CreatedAt</c> (the transfer was final when it was
    /// recorded); <c>ConfirmationCount</c> = 20 on TRON (the CONFIRMED CHECK —
    /// the same number the webhook now writes), unchanged on Ethereum. Rows
    /// with no hash or no deposit are not touched. Idempotent: a second run
    /// finds nothing.
    /// </summary>
    /// <remarks>
    /// Down is a no-op on purpose: after Up the corrected rows are no longer
    /// distinguishable from rows the webhook wrote CONFIRMED, and moving them
    /// back to DETECTED would only bring the false mismatch back.
    /// </remarks>
    public partial class T172f_FinalInboundConfirmed : Migration
    {
        /// <summary>
        /// The correction's WHERE clause. DEPLOY_RUNBOOK §P.4's preview query
        /// is a hand copy of it (no test ties the two) — change both together.
        /// </summary>
        internal const string SelectionSql = @"
FROM BlockchainTransactions bt
INNER JOIN Transactions t ON t.Id = bt.TransactionId
WHERE bt.Status = 'DETECTED'
  AND bt.TxHash IS NOT NULL
  AND bt.PaymentAddressId IS NOT NULL
  AND (bt.Type = 'WRONG_TOKEN_INCOMING'
       OR (bt.Type = 'BUYER_PAYMENT'
           AND t.CancelledAt IS NOT NULL
           AND bt.CreatedAt >= t.CancelledAt))";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
UPDATE bt
SET bt.Status = 'CONFIRMED',
    bt.ConfirmedAt = bt.CreatedAt,
    bt.ConfirmationCount = CASE
        WHEN bt.Network = 'TRON' AND bt.ConfirmationCount < 20 THEN 20
        ELSE bt.ConfirmationCount
    END" + SelectionSql + ";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Intentionally empty — see the class remarks.
        }
    }
}
