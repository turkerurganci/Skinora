using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T176 (⚠ PARA) — <c>BlockchainTransactions.PaymentOutcome</c> (the lasting
    /// result of a confirmed buyer payment) and <c>RefundSourcePaymentId</c> (the
    /// incoming row a refund returns), filled for the rows that already exist.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The payment step takes every confirmed payment WITHOUT a result, so a
    /// payment that was settled before this migration must get one here: left
    /// empty it would be refunded a second time.
    /// </para>
    /// <para>
    /// <b>Refund → payment.</b> The refund's base (<c>Amount</c> +
    /// <c>GasFee</c>) equals what the old code refunded of that payment, and the
    /// payment was confirmed before the refund was written and in the phase that
    /// refund type belongs to. A link is made only when exactly one payment is
    /// left for the refund and no other refund is in the same position for that
    /// payment; each link can rule a payment out for another refund, so the
    /// search repeats until nothing changes. What is still open is NOT guessed: it stays NULL,
    /// is reported, and the code opens no refund on that transaction.
    /// </para>
    /// <para>
    /// <b>Payment → result.</b> <c>ACCEPTED</c>: the last full payment confirmed
    /// up to <c>PaymentReceivedAt</c> (the webhook wrote both in one step).
    /// <c>REFUND_QUEUED</c>: a refund of its whole amount is linked. Left NULL
    /// and reported: a full payment that was confirmed while the transaction was
    /// still waiting for one and did not advance it — only an admin hold did
    /// that, and it was never processed. Everything else was weighed by the old
    /// code, which raised its alarm instead of a refund: <c>REFUND_BLOCKED</c>.
    /// </para>
    /// <para>
    /// <b>The report</b> is one audit row per transaction (<c>REFUND_BLOCKED</c>,
    /// reason <c>T176_MIGRATION_REVIEW</c>), visible in the admin audit log;
    /// DEPLOY_RUNBOOK §K.10 has the query. Audit rows are append-only, so Down
    /// leaves them and a second Up does not repeat them.
    /// </para>
    /// <para>
    /// The working tables are indexed temp tables, not table variables: with the
    /// latter the matching grew with the square of the row count. Their text
    /// columns take the database's collation, as table variables do.
    /// </para>
    /// <para>
    /// <c>Type</c> becomes <c>nvarchar(40)</c> because it is part of the new
    /// unique index. SQL Server refuses to alter a column that a CHECK or a
    /// filtered index reads, so those are dropped and put back unchanged. EXEC
    /// keeps the data statement valid in an idempotent script, where the new
    /// columns do not exist yet when the batch is compiled.
    /// </para>
    /// </remarks>
    public partial class T176_PaymentOutcome : Migration
    {
        private const string Table = "BlockchainTransactions";

        /// <summary>The CHECK constraints that read <c>Type</c>, exactly as the earlier migrations left them.</summary>
        private static readonly (string Name, string Sql)[] TypeChecks =
        {
            ("CK_BlockchainTransactions_Type_BuyerPayment",
                "(Type <> 'BUYER_PAYMENT') OR (PaymentAddressId IS NOT NULL AND ActualTokenAddress IS NULL)"),
            ("CK_BlockchainTransactions_Type_WrongTokenIncoming",
                "(Type <> 'WRONG_TOKEN_INCOMING') OR (ActualTokenAddress IS NOT NULL AND PaymentAddressId IS NOT NULL)"),
            ("CK_BlockchainTransactions_Type_WrongTokenRefund",
                "(Type <> 'WRONG_TOKEN_REFUND') OR (ActualTokenAddress IS NOT NULL AND PaymentAddressId IS NULL)"),
            ("CK_BlockchainTransactions_Type_SpamTokenIncoming",
                "(Type <> 'SPAM_TOKEN_INCOMING') OR (ActualTokenAddress IS NOT NULL AND PaymentAddressId IS NOT NULL)"),
            ("CK_BlockchainTransactions_Type_Outbound",
                "(Type NOT IN ('SELLER_PAYOUT', 'BUYER_REFUND', 'EXCESS_REFUND', 'LATE_PAYMENT_REFUND', 'INCORRECT_AMOUNT_REFUND')) OR (PaymentAddressId IS NULL AND ActualTokenAddress IS NULL)"),
            ("CK_BlockchainTransactions_Type_Sweep",
                "(Type <> 'SWEEP') OR (PaymentAddressId IS NOT NULL AND ActualTokenAddress IS NULL)"),
            ("CK_BlockchainTransactions_Type_RefundFeeSweep",
                "(Type <> 'REFUND_FEE_SWEEP') OR (PaymentAddressId IS NOT NULL AND ActualTokenAddress IS NULL AND RefundFeeRecovered IS NOT NULL AND RefundFeeRecovered = Amount)"),
            ("CK_BlockchainTransactions_RefundFeeRecovered",
                "(RefundFeeRecovered IS NULL) OR (Type IN ('SWEEP', 'REFUND_FEE_SWEEP') AND RefundFeeRecovered > 0)"),
        };

        /// <summary>The filtered unique indexes that read <c>Type</c>, exactly as the earlier migrations left them.</summary>
        private static readonly (string Name, string Filter)[] TypeIndexes =
        {
            ("UQ_BlockchainTransactions_SellerPayout_TransactionId", "[Type] = 'SELLER_PAYOUT'"),
            ("UQ_BlockchainTransactions_BuyerRefund_TransactionId", "[Type] = 'BUYER_REFUND'"),
            ("UQ_BlockchainTransactions_Sweep_TransactionId", "[Type] = 'SWEEP'"),
            ("UQ_BlockchainTransactions_RefundFeeSweep_InFlight",
                "[Type] = 'REFUND_FEE_SWEEP' AND [Status] IN ('PENDING', 'DETECTED')"),
        };

        /// <summary>
        /// The data part. <c>Closed</c>: the payment was confirmed after the
        /// transaction had its payment or had ended, so the old code always
        /// refunded or blocked it. <c>Late</c>: after the end.
        /// </summary>
        internal const string BackfillSql = @"
SET NOCOUNT ON;

CREATE TABLE #pay (
    Id uniqueidentifier NOT NULL, TransactionId uniqueidentifier NOT NULL, IsWrongToken bit NOT NULL,
    TokenAddress nvarchar(50) COLLATE DATABASE_DEFAULT NULL, Amount decimal(18, 6) NOT NULL, Expected decimal(18, 6) NOT NULL,
    ConfirmedAt datetime2 NOT NULL, PaymentReceivedAt datetime2 NULL,
    Closed bit NOT NULL, Late bit NOT NULL, Accepted bit NOT NULL, FullyRefunded bit NOT NULL,
    PRIMARY KEY CLUSTERED (TransactionId, Id), UNIQUE (Id));

INSERT INTO #pay
SELECT b.Id, b.TransactionId, CASE WHEN b.Type = 'BUYER_PAYMENT' THEN 0 ELSE 1 END,
    b.ActualTokenAddress, b.Amount, p.ExpectedAmount, b.ConfirmedAt, t.PaymentReceivedAt,
    CASE WHEN b.ConfirmedAt > t.PaymentReceivedAt OR b.ConfirmedAt >= t.CancelledAt THEN 1 ELSE 0 END,
    CASE WHEN b.ConfirmedAt >= t.CancelledAt THEN 1 ELSE 0 END,
    0, 0
FROM BlockchainTransactions b
INNER JOIN Transactions t ON t.Id = b.TransactionId
INNER JOIN PaymentAddresses p ON p.Id = b.PaymentAddressId
WHERE b.Type IN ('BUYER_PAYMENT', 'WRONG_TOKEN_INCOMING') AND b.Status = 'CONFIRMED';

WITH ranked AS (
    SELECT Accepted, ROW_NUMBER() OVER (PARTITION BY TransactionId ORDER BY ConfirmedAt DESC, Id) AS rn
    FROM #pay
    WHERE IsWrongToken = 0 AND Amount >= Expected AND ConfirmedAt <= PaymentReceivedAt)
UPDATE ranked SET Accepted = 1 WHERE rn = 1;

CREATE TABLE #refund (
    Id uniqueidentifier NOT NULL, TransactionId uniqueidentifier NOT NULL,
    Type nvarchar(40) COLLATE DATABASE_DEFAULT NOT NULL,
    TokenAddress nvarchar(50) COLLATE DATABASE_DEFAULT NULL, Base decimal(19, 6) NOT NULL, CreatedAt datetime2 NOT NULL,
    PaymentId uniqueidentifier NULL,
    PRIMARY KEY CLUSTERED (TransactionId, Id), UNIQUE (Id));
CREATE INDEX IX_refund_PaymentId ON #refund (PaymentId);

INSERT INTO #refund
SELECT b.Id, b.TransactionId, b.Type, b.ActualTokenAddress, b.Amount + ISNULL(b.GasFee, 0), b.CreatedAt, NULL
FROM BlockchainTransactions b
WHERE b.Type IN ('EXCESS_REFUND', 'INCORRECT_AMOUNT_REFUND', 'LATE_PAYMENT_REFUND', 'WRONG_TOKEN_REFUND');

DECLARE @linked int = 1;
WHILE @linked > 0
BEGIN
    WITH candidate AS (
        SELECT r.Id AS RefundId, p.Id AS PaymentId,
            COUNT(*) OVER (PARTITION BY r.Id) AS PaymentsOfRefund
        FROM #refund r
        INNER JOIN #pay p ON p.TransactionId = r.TransactionId AND p.ConfirmedAt <= r.CreatedAt
        WHERE r.PaymentId IS NULL
          AND NOT EXISTS (SELECT 1 FROM #refund taken WHERE taken.PaymentId = p.Id)
          AND (
            (r.Type = 'WRONG_TOKEN_REFUND' AND p.IsWrongToken = 1
                AND p.TokenAddress = r.TokenAddress AND ABS(p.Amount - r.Base) <= 0.000001)
            OR (r.Type = 'INCORRECT_AMOUNT_REFUND' AND p.IsWrongToken = 0 AND p.Closed = 0
                AND p.Amount < p.Expected AND ABS(p.Amount - r.Base) <= 0.000001)
            OR (r.Type = 'LATE_PAYMENT_REFUND' AND p.IsWrongToken = 0 AND p.Late = 1
                AND ABS(p.Amount - r.Base) <= 0.000001)
            OR (r.Type = 'EXCESS_REFUND' AND p.IsWrongToken = 0 AND p.Closed = 1
                AND ABS(p.Amount - r.Base) <= 0.000001)
            OR (r.Type = 'EXCESS_REFUND' AND p.IsWrongToken = 0 AND p.Closed = 0
                AND p.Amount > p.Expected AND ABS(p.Amount - p.Expected - r.Base) <= 0.000001))),
    forced AS (
        SELECT RefundId, PaymentId, COUNT(*) OVER (PARTITION BY PaymentId) AS RefundsOfPayment
        FROM candidate
        WHERE PaymentsOfRefund = 1)
    UPDATE r SET PaymentId = f.PaymentId
    FROM #refund r
    INNER JOIN forced f ON f.RefundId = r.Id
    WHERE f.RefundsOfPayment = 1;
    SET @linked = @@ROWCOUNT;
END;

UPDATE p SET FullyRefunded = 1
FROM #pay p
INNER JOIN #refund r ON r.PaymentId = p.Id AND ABS(p.Amount - r.Base) <= 0.000001;

UPDATE b SET RefundSourcePaymentId = r.PaymentId
FROM BlockchainTransactions b
INNER JOIN #refund r ON r.Id = b.Id
WHERE r.PaymentId IS NOT NULL;

UPDATE b SET RefundSourcePaymentId = p.Id
FROM BlockchainTransactions b
INNER JOIN #pay p ON p.TransactionId = b.TransactionId AND p.Accepted = 1
WHERE b.Type = 'BUYER_REFUND';

UPDATE b SET PaymentOutcome = CASE
        WHEN p.Accepted = 1 THEN 'ACCEPTED'
        WHEN p.FullyRefunded = 1 THEN 'REFUND_QUEUED'
        ELSE 'REFUND_BLOCKED' END
FROM BlockchainTransactions b
INNER JOIN #pay p ON p.Id = b.Id
WHERE p.IsWrongToken = 0
  AND (p.Accepted = 1 OR p.FullyRefunded = 1 OR p.Closed = 1 OR p.Amount < p.Expected);

WITH review AS (
    SELECT b.TransactionId, b.Id, CASE WHEN b.Type = 'BUYER_PAYMENT' THEN 1 ELSE 0 END AS IsPayment
    FROM BlockchainTransactions b
    WHERE (b.Type = 'BUYER_PAYMENT' AND b.Status = 'CONFIRMED' AND b.PaymentOutcome IS NULL)
       OR (b.RefundSourcePaymentId IS NULL AND b.Type IN ('BUYER_REFUND', 'EXCESS_REFUND',
            'INCORRECT_AMOUNT_REFUND', 'LATE_PAYMENT_REFUND', 'WRONG_TOKEN_REFUND')))
INSERT INTO AuditLogs (UserId, ActorId, ActorType, Action, EntityType, EntityId, OldValue, NewValue, IpAddress, CreatedAt)
SELECT NULL, '00000000-0000-0000-0000-000000000001', 'SYSTEM', 'REFUND_BLOCKED', 'Transaction',
    LOWER(CONVERT(nvarchar(36), v.TransactionId)), NULL,
    N'{""reason"":""T176_MIGRATION_REVIEW"",""unprocessedPayments"":""'
        + ISNULL(STRING_AGG(CASE WHEN v.IsPayment = 1 THEN LOWER(CONVERT(nvarchar(max), v.Id)) END, N','), N'')
        + N'"",""refundsWithoutKnownPayment"":""'
        + ISNULL(STRING_AGG(CASE WHEN v.IsPayment = 0 THEN LOWER(CONVERT(nvarchar(max), v.Id)) END, N','), N'')
        + N'""}',
    NULL, SYSUTCDATETIME()
FROM review v
WHERE NOT EXISTS (
    SELECT 1 FROM AuditLogs a
    WHERE a.EntityType = 'Transaction'
      AND a.EntityId = LOWER(CONVERT(nvarchar(36), v.TransactionId))
      AND a.NewValue LIKE N'%T176_MIGRATION_REVIEW%')
GROUP BY v.TransactionId;

DROP TABLE #refund;
DROP TABLE #pay;
";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            DropTypeDependents(migrationBuilder);
            migrationBuilder.AlterColumn<string>(
                name: "Type",
                table: Table,
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");
            CreateTypeDependents(migrationBuilder);

            migrationBuilder.AddColumn<string>(
                name: "PaymentOutcome",
                table: Table,
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RefundSourcePaymentId",
                table: Table,
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.Sql("EXEC(N'" + BackfillSql.Replace("'", "''") + "');");

            migrationBuilder.CreateIndex(
                name: "IX_BlockchainTransactions_UndecidedPayment",
                table: Table,
                column: "CreatedAt",
                filter: "[Type] = 'BUYER_PAYMENT' AND [Status] = 'CONFIRMED' AND [PaymentOutcome] IS NULL")
                .Annotation("SqlServer:Include", new[] { "TransactionId" });

            migrationBuilder.CreateIndex(
                name: "UQ_BlockchainTransactions_RefundSourcePaymentId_Type",
                table: Table,
                columns: new[] { "RefundSourcePaymentId", "Type" },
                unique: true,
                filter: "[RefundSourcePaymentId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BlockchainTransactions_PaymentOutcome",
                table: Table,
                sql: "(PaymentOutcome IS NULL) OR (Type = 'BUYER_PAYMENT' AND Status = 'CONFIRMED')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BlockchainTransactions_RefundSourcePaymentId",
                table: Table,
                sql: "(RefundSourcePaymentId IS NULL) OR (Type IN ('BUYER_REFUND', 'EXCESS_REFUND', 'WRONG_TOKEN_REFUND', 'LATE_PAYMENT_REFUND', 'INCORRECT_AMOUNT_REFUND'))");

            migrationBuilder.AddForeignKey(
                name: "FK_BlockchainTransactions_BlockchainTransactions_RefundSourcePaymentId",
                table: Table,
                column: "RefundSourcePaymentId",
                principalTable: Table,
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_BlockchainTransactions_BlockchainTransactions_RefundSourcePaymentId",
                table: Table);

            migrationBuilder.DropIndex(
                name: "IX_BlockchainTransactions_UndecidedPayment",
                table: Table);

            migrationBuilder.DropIndex(
                name: "UQ_BlockchainTransactions_RefundSourcePaymentId_Type",
                table: Table);

            migrationBuilder.DropCheckConstraint(
                name: "CK_BlockchainTransactions_PaymentOutcome",
                table: Table);

            migrationBuilder.DropCheckConstraint(
                name: "CK_BlockchainTransactions_RefundSourcePaymentId",
                table: Table);

            migrationBuilder.DropColumn(
                name: "PaymentOutcome",
                table: Table);

            migrationBuilder.DropColumn(
                name: "RefundSourcePaymentId",
                table: Table);

            DropTypeDependents(migrationBuilder);
            migrationBuilder.AlterColumn<string>(
                name: "Type",
                table: Table,
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(40)",
                oldMaxLength: 40);
            CreateTypeDependents(migrationBuilder);
        }

        private static void DropTypeDependents(MigrationBuilder migrationBuilder)
        {
            foreach (var (name, _) in TypeChecks)
                migrationBuilder.DropCheckConstraint(name: name, table: Table);
            foreach (var (name, _) in TypeIndexes)
                migrationBuilder.DropIndex(name: name, table: Table);
        }

        private static void CreateTypeDependents(MigrationBuilder migrationBuilder)
        {
            foreach (var (name, sql) in TypeChecks)
                migrationBuilder.AddCheckConstraint(name: name, table: Table, sql: sql);
            foreach (var (name, filter) in TypeIndexes)
                migrationBuilder.CreateIndex(name: name, table: Table, column: "TransactionId", unique: true, filter: filter);
        }
    }
}
