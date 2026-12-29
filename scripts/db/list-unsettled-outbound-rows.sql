-- T179 - DEPLOY_RUNBOOK S.1. Read-only: outbound rows somebody has to look at on
-- the chain before anything is sent again or refunded. One JSON line per row.
--
--   UNKNOWN_OUTCOME     the money may have left; settle it with
--                       settle-outbound-row.sql (or the closure tool, S.4)
--   TRON_FAILED_HASH    the row's own hash reverted. A row from before T172t, and
--                       every sweep, may have been sent by an earlier attempt:
--                       search the chain before a buyer-favour ruling (S.7)
--
-- SearchSinceMs is where the TRON search of S.3 starts: one hour before the row,
-- as the retry tool does, for clocks that disagree. A row a restore wrote anew
-- may repeat an older payment, so there it is an hour before the transaction.
--
-- sqlq -d Skinora -i /dev/stdin < scripts/db/list-unsettled-outbound-rows.sql
SET NOCOUNT ON;

SELECT CAST((
    SELECT x.Kind, b.Id, b.TransactionId, b.Network, b.Type, b.Status, b.Amount, b.Token, b.ActualTokenAddress,
           b.FromAddress, p.Address AS DepositAddress, b.ToAddress, b.TxHash, b.RetryCount,
           CONVERT(varchar(33), b.CreatedAt, 126) AS CreatedAt,
           CONVERT(varchar(33), b.DispatchStartedAt, 126) AS DispatchStartedAt,
           DATEDIFF_BIG(MILLISECOND, '1970-01-01', DATEADD(HOUR, -1, s.FirstPossible)) AS SearchSinceMs,
           b.ErrorMessage
    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES) AS nvarchar(4000)) AS UnsettledRow
FROM dbo.BlockchainTransactions b
JOIN dbo.Transactions t ON t.Id = b.TransactionId
CROSS APPLY (SELECT MIN(v.At) AS FirstPossible FROM (VALUES (b.DispatchStartedAt), (b.CreatedAt),
    (CASE WHEN b.ErrorMessage LIKE '%POST[_]RESTORE[_]DUPLICATE%' THEN t.CreatedAt END)) v(At)) s
LEFT JOIN dbo.PaymentAddresses p ON p.TransactionId = b.TransactionId
CROSS APPLY (SELECT CASE
    WHEN b.TxHash IS NULL AND b.DispatchStartedAt IS NOT NULL
         AND b.Status IN ('PENDING', 'FAILED') THEN 'UNKNOWN_OUTCOME'
    WHEN b.TxHash IS NULL AND b.Status = 'FAILED'
         AND b.ErrorMessage LIKE 'POST[_]RESTORE[_]DUPLICATE%' THEN 'UNKNOWN_OUTCOME'
    WHEN b.Network = 'TRON' AND b.Status = 'FAILED' AND b.TxHash IS NOT NULL THEN 'TRON_FAILED_HASH'
    END AS Kind) x
WHERE x.Kind IS NOT NULL
  AND b.Type IN ('SELLER_PAYOUT', 'BUYER_REFUND', 'EXCESS_REFUND', 'WRONG_TOKEN_REFUND',
                 'INCORRECT_AMOUNT_REFUND', 'LATE_PAYMENT_REFUND', 'SWEEP', 'REFUND_FEE_SWEEP')
ORDER BY x.Kind DESC, b.CreatedAt;
