-- T229 - DEPLOY_RUNBOOK V.1 "Zincirde olmayan toplama". MONEY.
-- Closes ONE TRON sweep row that was broadcast (DETECTED) but never reached the
-- chain. Sends nothing. Afterwards the waiting buyer refund leaves the deposit,
-- or, when there is no refund, the sweep is sent again with the two-person
-- tool (S.6), which searches the chain once more by itself.
--
-- A TRON transaction expires at most 24 hours after it was signed. A hash that
-- is not on the chain 24 hours after somebody saw the row can never arrive.
--
-- 1. Copy this file, fill in the block below, change nothing else.
-- 2. Run with @apply = 0: every check runs, both states are shown, nothing is written.
-- 3. The second person looks at the same evidence, then @apply = 1.
--
--   sqlq -d Skinora -i /dev/stdin < settle-sweep-<row id>.sql
--
-- "Msg 51xxx" = refused, nothing was written. Letters without accents, times in
-- UTC as 'yyyy-mm-ddThh:mm:ss'.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

-- ============================ FILL IN ============================
DECLARE @apply bit = 0;
DECLARE @rowId uniqueidentifier = NULL;
DECLARE @seenTxHash nvarchar(100) = NULL;              -- the hash the row showed at the first look
DECLARE @firstSeenAt datetime2 = NULL;                 -- when the row was first seen with this hash
DECLARE @evidenceReadAt datetime2 = NULL;              -- when the chain was searched again
DECLARE @tronSolidBlockAt datetime2 = NULL;            -- solidBlockTimestampMs of that search
DECLARE @preparedBy uniqueidentifier = NULL;
DECLARE @approvedBy uniqueidentifier = NULL;
DECLARE @evidence nvarchar(1000) = NULL;               -- where it was looked up, what was found
-- ========================== END FILL IN ==========================

DECLARE @now datetime2 = SYSUTCDATETIME();

IF @preparedBy IS NULL OR @approvedBy IS NULL OR @preparedBy = @approvedBy
   OR (SELECT COUNT(*) FROM dbo.Users WHERE Id IN (@preparedBy, @approvedBy)) <> 2
    THROW 51004, 'Refused: two different people are needed; both ids must exist in Users.', 1;
IF LEN(ISNULL(@evidence, N'')) < 20
    THROW 51005, 'Refused: @evidence must say where it was looked up and what was found (20 characters or more).', 1;
IF @firstSeenAt IS NULL OR @evidenceReadAt IS NULL OR @evidenceReadAt > @now
   OR @evidenceReadAt < DATEADD(HOUR, 24, @firstSeenAt)
    THROW 51060, 'Refused: search the chain again at least 24 hours after the row was first seen with this hash.', 1;
IF @tronSolidBlockAt IS NULL OR @tronSolidBlockAt < DATEADD(HOUR, 24, @firstSeenAt) OR @tronSolidBlockAt > @evidenceReadAt
    THROW 51061, 'Refused: the last final block of the search must also be 24 hours after the first look.', 1;

BEGIN TRANSACTION;

-- The transaction first: the order every service uses.
UPDATE t SET t.UpdatedAt = t.UpdatedAt
FROM dbo.Transactions t
WHERE t.Id = (SELECT TransactionId FROM dbo.BlockchainTransactions WHERE Id = @rowId);

DECLARE @createdAt datetime2, @transactionId uniqueidentifier, @before nvarchar(max);

SELECT @createdAt = b.CreatedAt, @transactionId = b.TransactionId,
       @before = (SELECT b.Status AS status, b.TxHash AS txHash, b.DispatchStartedAt AS dispatchStartedAt,
                         b.FromAddress AS fromAddress, b.RetryCount AS retryCount, b.ErrorMessage AS errorMessage
                  FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES)
FROM dbo.BlockchainTransactions b WITH (UPDLOCK, HOLDLOCK)
WHERE b.Id = @rowId
  AND b.Network = N'TRON'
  AND b.Type = N'SWEEP'
  AND b.Status = N'DETECTED'
  AND b.TxHash = @seenTxHash;

IF @transactionId IS NULL
    THROW 51062, 'Refused: not a TRON sweep that still waits (DETECTED) with this hash. Look at the row again.', 1;
IF @firstSeenAt < @createdAt
    THROW 51063, 'Refused: @firstSeenAt is before the row was created.', 1;

UPDATE dbo.BlockchainTransactions
SET Status            = N'FAILED',
    TxHash            = NULL,
    DispatchStartedAt = NULL,
    NextAttemptAt     = NULL,
    ErrorMessage      = LEFT(CONCAT(N'SWEEP_NEVER_ON_CHAIN: DEPLOY_RUNBOOK V.1, hash ', @seenTxHash), 500)
WHERE Id = @rowId
  AND Status = N'DETECTED'
  AND TxHash = @seenTxHash;
IF @@ROWCOUNT <> 1
    THROW 51050, 'Refused: the row changed while this ran.', 1;

INSERT INTO dbo.AuditLogs (UserId, ActorId, ActorType, [Action], EntityType, EntityId, OldValue, NewValue, IpAddress, CreatedAt)
VALUES (NULL, @approvedBy, N'ADMIN', N'OUTBOUND_ROW_SETTLED', N'BlockchainTransaction', LOWER(CONVERT(nvarchar(36), @rowId)),
        @before,
        (SELECT 'NOT_SENT' AS result, @transactionId AS transactionId, N'TRON' AS network, N'SWEEP' AS type,
                @seenTxHash AS droppedTxHash, @preparedBy AS preparedByAdminId, @approvedBy AS approvedByAdminId,
                @evidence AS evidence, @firstSeenAt AS firstSeenAt, @evidenceReadAt AS evidenceReadAt,
                @tronSolidBlockAt AS tronSolidBlockAt
         FOR JSON PATH, WITHOUT_ARRAY_WRAPPER),
        NULL, @now);

SELECT 'BEFORE' AS Moment, CAST(@before AS nvarchar(4000)) AS RowState;
SELECT 'AFTER' AS Moment, CAST((
    SELECT Status AS status, TxHash AS txHash, DispatchStartedAt AS dispatchStartedAt,
           FromAddress AS fromAddress, RetryCount AS retryCount, ErrorMessage AS errorMessage
    FROM dbo.BlockchainTransactions WHERE Id = @rowId
    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES) AS nvarchar(4000)) AS RowState;

IF @apply = 1
BEGIN
    COMMIT TRANSACTION;
    SELECT 'WRITTEN' AS Outcome;
END
ELSE
BEGIN
    ROLLBACK TRANSACTION;
    SELECT 'PREVIEW ONLY - nothing was written' AS Outcome;
END
