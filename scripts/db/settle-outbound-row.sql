-- T179 - DEPLOY_RUNBOOK S.5 (05 12.10 "Belirsiz gonderimin cozumu"). MONEY.
-- Writes what the chain proved about ONE outbound row whose outcome was unknown.
-- It decides nothing: two people read the evidence first, this records it.
--
-- 1. Copy this file, fill in the block below, change nothing else.
-- 2. Run it with @apply = 0: every check runs, both states are shown, nothing is written.
-- 3. The second person compares the output with the evidence, then @apply = 1.
--
--   sqlq -d Skinora -i /dev/stdin < settle-<row id>.sql
--
-- "Msg 51xxx" = refused, nothing was written. Letters without accents, times in
-- UTC as 'yyyy-mm-ddThh:mm:ss', unknown/empty = NULL.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

-- ============================ FILL IN ============================
DECLARE @apply bit = 0;
DECLARE @result varchar(20) = NULL;                    -- 'SENT' | 'REVERTED' | 'NOT_SENT'
DECLARE @rowId uniqueidentifier = NULL;
-- the row exactly as list-unsettled-outbound-rows.sql showed it
DECLARE @seenStatus nvarchar(20) = NULL;               -- 'PENDING' | 'FAILED'
DECLARE @seenTxHash nvarchar(100) = NULL;
DECLARE @seenDispatchStartedAt datetime2 = NULL;
DECLARE @sender nvarchar(100) = NULL;                  -- always: the account whose transfers / journal were read
DECLARE @panelHotWallet nvarchar(100) = NULL;          -- only if FromAddress is empty and @sender is a hot wallet: the network's address in the admin panel now
-- SENT, REVERTED: the transaction found on the chain
DECLARE @txHash nvarchar(100) = NULL;
DECLARE @identicalRowsCounted bit = 0;                 -- 1 only after D 7.4 "N ozdes satir"
-- REVERTED, NOT_SENT: the waiting that makes "it did not leave" true (S.3)
DECLARE @serviceRestartedAt datetime2 = NULL;          -- after the pause, before the reading
DECLARE @evidenceReadAt datetime2 = NULL;
DECLARE @tronSolidBlockAt datetime2 = NULL;            -- TRON: solidBlockTimestampMs of the search
DECLARE @ethereumRecord varchar(20) = NULL;            -- Ethereum NOT_SENT: 'NONE' | 'NONCE_TAKEN'
DECLARE @journalNextNonce int = NULL;                  -- Ethereum REVERTED and NOT_SENT: the four numbers of S.3
DECLARE @latestNonce int = NULL;
DECLARE @pendingNonce int = NULL;
DECLARE @missingNonces int = NULL;
-- the two people (Users.Id) and what they saw
DECLARE @preparedBy uniqueidentifier = NULL;
DECLARE @approvedBy uniqueidentifier = NULL;
DECLARE @evidence nvarchar(1000) = NULL;               -- where it was looked up, what was found
-- ========================== END FILL IN ==========================

DECLARE @now datetime2 = SYSUTCDATETIME();
DECLARE @pausedAt datetime2 =
    (SELECT UpdatedAt FROM dbo.SystemSettings WHERE [Key] = 'outbound.dispatch_paused' AND Value = 'true');

IF @result IS NULL OR @result NOT IN ('SENT', 'REVERTED', 'NOT_SENT')
    THROW 51001, 'Refused: @result must be SENT, REVERTED or NOT_SENT.', 1;
IF @pausedAt IS NULL
    THROW 51002, 'Refused: outbound.dispatch_paused is not true. Pause sending first (S.2).', 1;
IF @now < DATEADD(SECOND, 300, @pausedAt)
    THROW 51003, 'Refused: sending was paused less than 300 seconds ago; a request may still be running (S.2).', 1;
IF @preparedBy IS NULL OR @approvedBy IS NULL OR @preparedBy = @approvedBy
   OR (SELECT COUNT(*) FROM dbo.Users WHERE Id IN (@preparedBy, @approvedBy)) <> 2
    THROW 51004, 'Refused: two different people are needed; both ids must exist in Users.', 1;
IF LEN(ISNULL(@evidence, N'')) < 20
    THROW 51005, 'Refused: @evidence must say where it was looked up and what was found (20 characters or more).', 1;

BEGIN TRANSACTION;

-- The transaction's row first, then its transfers: the order every service uses.
UPDATE t SET t.UpdatedAt = t.UpdatedAt
FROM dbo.Transactions t
WHERE t.Id = (SELECT TransactionId FROM dbo.BlockchainTransactions WHERE Id = @rowId);

DECLARE @network nvarchar(20), @type nvarchar(50), @from nvarchar(100), @to nvarchar(100), @amount decimal(18, 6),
        @error nvarchar(500), @createdAt datetime2, @transactionId uniqueidentifier, @before nvarchar(max);

SELECT @network = b.Network, @type = b.Type, @from = NULLIF(b.FromAddress, N''), @to = b.ToAddress,
       @amount = b.Amount, @error = ISNULL(b.ErrorMessage, N''), @createdAt = b.CreatedAt,
       @transactionId = b.TransactionId,
       @before = (SELECT b.Status AS status, b.TxHash AS txHash, b.DispatchStartedAt AS dispatchStartedAt,
                         b.FromAddress AS fromAddress, b.RetryCount AS retryCount, b.ErrorMessage AS errorMessage
                  FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES)
FROM dbo.BlockchainTransactions b WITH (UPDLOCK, HOLDLOCK)
WHERE b.Id = @rowId
  AND b.Status = @seenStatus
  AND ((b.TxHash IS NULL AND @seenTxHash IS NULL) OR b.TxHash = @seenTxHash)
  AND ((b.DispatchStartedAt IS NULL AND @seenDispatchStartedAt IS NULL) OR b.DispatchStartedAt = @seenDispatchStartedAt);

IF @network IS NULL
    THROW 51010, 'Refused: the row is not (or no longer) as described. List it again (S.1).', 1;
IF @type NOT IN (N'SELLER_PAYOUT', N'BUYER_REFUND', N'EXCESS_REFUND', N'WRONG_TOKEN_REFUND',
                 N'INCORRECT_AMOUNT_REFUND', N'LATE_PAYMENT_REFUND', N'SWEEP', N'REFUND_FEE_SWEEP')
    THROW 51011, 'Refused: not an outbound row.', 1;
IF @seenStatus NOT IN (N'PENDING', N'FAILED')
    THROW 51012, 'Refused: only a PENDING or FAILED row can be settled.', 1;
IF @error LIKE N'REFUND[_]SUPERSEDED[_]PAYOUT%'
    THROW 51013, 'Refused: this payout was closed before it was ever sent; there is nothing to settle.', 1;

DECLARE @uncertain bit = CASE WHEN @seenTxHash IS NULL AND (@seenDispatchStartedAt IS NOT NULL
    OR @error LIKE N'POST[_]RESTORE[_]DUPLICATE%') THEN 1 ELSE 0 END;

IF @result = 'SENT'
BEGIN
    IF @seenStatus = N'PENDING' OR @error LIKE N'POST[_]RESTORE[_]DUPLICATE%'
        THROW 51020, 'Refused: bind this row with the closure tool in the admin panel (AD33-AD37), not with SQL (S.4).', 1;
END
ELSE
BEGIN
    IF @uncertain = 0
        THROW 51021, 'Refused: the outcome of this row is not unknown; nothing to settle.', 1;

    -- "It did not leave" is only true after every attempt has had its time.
    IF @serviceRestartedAt IS NULL OR @serviceRestartedAt < DATEADD(SECOND, 300, @pausedAt)
        THROW 51030, 'Refused: restart the network service after the 300-second wait and give the time (S.3).', 1;
    IF @evidenceReadAt IS NULL OR @evidenceReadAt <= @serviceRestartedAt OR @evidenceReadAt > @now
        THROW 51031, 'Refused: the evidence must be read after the service was restarted (S.3).', 1;
    IF @network = N'TRON'
    BEGIN
        IF @evidenceReadAt < DATEADD(MINUTE, 10, @serviceRestartedAt)
            THROW 51032, 'Refused: read the chain at least 10 minutes after the restart (S.3).', 1;
        IF @tronSolidBlockAt IS NULL OR @tronSolidBlockAt <= DATEADD(SECOND, 60, @serviceRestartedAt)
           OR @tronSolidBlockAt > @evidenceReadAt
            THROW 51033, 'Refused: the last final block must be more than 60 seconds after the restart (S.3).', 1;
    END
    ELSE
    BEGIN
        IF @result = 'NOT_SENT' AND (@ethereumRecord IS NULL OR @ethereumRecord NOT IN ('NONE', 'NONCE_TAKEN'))
            THROW 51034, 'Refused: time proves nothing on Ethereum; say what the signing journal holds (S.3).', 1;
        -- A nonce the journal cannot explain may be this row's own signature. A
        -- journal from an old backup shows the row's earlier, reverted one, so
        -- REVERTED needs the same proof as "never signed". Only the nonce another
        -- transaction took from the row is unexplained by nature: that one, no more.
        IF @journalNextNonce IS NULL OR @latestNonce IS NULL OR @pendingNonce IS NULL OR @missingNonces IS NULL
           OR (@result = 'NOT_SENT' AND @ethereumRecord = 'NONCE_TAKEN' AND @missingNonces <> 1)
           OR ((@result = 'REVERTED' OR @ethereumRecord = 'NONE')
               AND (@latestNonce > @journalNextNonce OR @pendingNonce > @journalNextNonce OR @missingNonces <> 0))
            THROW 51035, 'Refused: the journal does not account for every nonce of the account; finish D step 7 first.', 1;
    END
END

-- The account the row really leaves from. Evidence read for another account
-- always looks clean, so it is compared for every result. The dispatcher commits
-- it together with DispatchStartedAt. Empty: stamped before T179, or sent while
-- the backend had no hot wallet address; then the rule the dispatcher uses
-- (deposit or hot wallet).
IF @from IS NULL
BEGIN
    DECLARE @sweep nvarchar(20) =
        (SELECT Status FROM dbo.BlockchainTransactions WHERE TransactionId = @transactionId AND Type = N'SWEEP');
    DECLARE @fromHot bit = CASE WHEN @type = N'SELLER_PAYOUT'
        OR (@network = N'ETHEREUM' AND @type = N'BUYER_REFUND' AND @sweep = N'CONFIRMED') THEN 1 ELSE 0 END;
    IF @fromHot = 1
    BEGIN
        -- The hot wallet is configuration, not a table: known only while every
        -- payout and sweep of the network names the same one, and today's
        -- setting does too (a wallet just changed may have no record yet).
        SELECT @from = CASE WHEN COUNT(DISTINCT LOWER(h.Address)) = 1 THEN MIN(h.Address) END
        FROM (SELECT CASE WHEN Type = N'SELLER_PAYOUT' THEN FromAddress ELSE ToAddress END AS Address
              FROM dbo.BlockchainTransactions
              WHERE Network = @network AND Type IN (N'SELLER_PAYOUT', N'SWEEP', N'REFUND_FEE_SWEEP')) h
        WHERE h.Address <> N'';
        IF @panelHotWallet IS NULL OR LOWER(LTRIM(RTRIM(@panelHotWallet))) <> LOWER(@from)
            SET @from = NULL;
    END
    ELSE IF NOT (@network = N'ETHEREUM' AND @type = N'BUYER_REFUND' AND ISNULL(@sweep, N'') IN (N'PENDING', N'DETECTED'))
        SELECT @from = Address FROM dbo.PaymentAddresses WHERE TransactionId = @transactionId AND Network = @network;
    IF @from IS NULL
        THROW 51045, 'Refused: the records do not say which account this row leaves from; ask the project owner (S.1).', 1;
END
IF @sender IS NULL OR LOWER(LTRIM(RTRIM(@sender))) <> LOWER(@from)
    THROW 51043, 'Refused: @sender must be the row''s own sender: the account the evidence was read for (S.1).', 1;

IF @result = 'NOT_SENT'
BEGIN
    IF @txHash IS NOT NULL
        THROW 51040, 'Refused: NOT_SENT takes no hash.', 1;
END
ELSE
BEGIN
    SET @txHash = LOWER(LTRIM(RTRIM(@txHash)));
    IF @txHash IS NULL
       OR (@network = N'TRON' AND (LEN(@txHash) <> 64 OR @txHash LIKE N'%[^0-9a-f]%'))
       OR (@network = N'ETHEREUM' AND (LEN(@txHash) <> 66 OR LEFT(@txHash, 2) <> N'0x'
                                       OR SUBSTRING(@txHash, 3, 64) LIKE N'%[^0-9a-f]%'))
        THROW 51041, 'Refused: @txHash is not a transaction id (TRON: 64 hex digits; Ethereum: 0x and 64).', 1;
    IF EXISTS (SELECT 1 FROM dbo.BlockchainTransactions WHERE Network = @network AND TxHash = @txHash)
       OR EXISTS (SELECT 1 FROM dbo.OutboundRowClosures
                  WHERE Network = @network AND TxHash = @txHash AND Status <> 'REJECTED')
       OR EXISTS (SELECT 1 FROM dbo.ColdWalletTransfers WHERE Network = @network AND TxHash = @txHash)
        THROW 51042, 'Refused: this hash already belongs to a record.', 1;
END

-- Another open or unsettled row it could equally have paid (D 7.4 "Benzer acik satir").
IF @result = 'SENT' AND @identicalRowsCounted = 0 AND EXISTS (
    SELECT 1 FROM dbo.BlockchainTransactions o
    WHERE o.Id <> @rowId AND o.Network = @network AND o.ToAddress = @to AND o.Amount = @amount
      AND o.Type IN ('SELLER_PAYOUT', 'BUYER_REFUND', 'EXCESS_REFUND', 'WRONG_TOKEN_REFUND',
                     'INCORRECT_AMOUNT_REFUND', 'LATE_PAYMENT_REFUND', 'SWEEP', 'REFUND_FEE_SWEEP')
      AND (o.Status IN ('PENDING', 'DETECTED')
           OR (o.Status = 'FAILED' AND o.TxHash IS NULL AND (o.DispatchStartedAt IS NOT NULL
               OR o.ErrorMessage LIKE 'POST[_]RESTORE[_]DUPLICATE%'))))
    THROW 51044, 'Refused: another open row has the same recipient and amount; follow D step 7.4 first.', 1;

DECLARE @note nvarchar(500) = LEFT(CONCAT(N'SETTLED_', @result, N': DEPLOY_RUNBOOK R, ',
    CONVERT(varchar(19), @now, 126), N'Z. Was: ', @error), 500);

UPDATE dbo.BlockchainTransactions
SET Status            = CASE WHEN @result = 'SENT' THEN N'DETECTED' ELSE N'FAILED' END,
    TxHash            = @txHash,                       -- NOT_SENT: NULL
    DispatchStartedAt = CASE WHEN @result = 'NOT_SENT' THEN NULL ELSE DispatchStartedAt END,
    ConfirmationCount = CASE WHEN @result = 'SENT' THEN 0 ELSE ConfirmationCount END,
    BlockNumber       = CASE WHEN @result = 'SENT' THEN NULL ELSE BlockNumber END,
    FromAddress       = CASE WHEN @result = 'SENT' AND FromAddress = N'' THEN @from ELSE FromAddress END,
    NextAttemptAt     = NULL,
    ErrorMessage      = @note
WHERE Id = @rowId
  AND Status = @seenStatus
  AND ((TxHash IS NULL AND @seenTxHash IS NULL) OR TxHash = @seenTxHash)
  AND ((DispatchStartedAt IS NULL AND @seenDispatchStartedAt IS NULL) OR DispatchStartedAt = @seenDispatchStartedAt);
IF @@ROWCOUNT <> 1
    THROW 51050, 'Refused: the row changed while this ran.', 1;

INSERT INTO dbo.AuditLogs (UserId, ActorId, ActorType, [Action], EntityType, EntityId, OldValue, NewValue, IpAddress, CreatedAt)
VALUES (NULL, @approvedBy, N'ADMIN', N'OUTBOUND_ROW_SETTLED', N'BlockchainTransaction', LOWER(CONVERT(nvarchar(36), @rowId)),
        @before,
        (SELECT @result AS result, @transactionId AS transactionId, @network AS network, @type AS type,
                @to AS toAddress, @amount AS amount, @txHash AS txHash, @sender AS sender,
                @preparedBy AS preparedByAdminId, @approvedBy AS approvedByAdminId, @evidence AS evidence,
                @pausedAt AS pausedAt, @serviceRestartedAt AS serviceRestartedAt, @evidenceReadAt AS evidenceReadAt,
                @tronSolidBlockAt AS tronSolidBlockAt, @ethereumRecord AS ethereumRecord,
                @journalNextNonce AS journalNextNonce, @latestNonce AS latestNonce, @pendingNonce AS pendingNonce,
                @missingNonces AS missingNonces, @identicalRowsCounted AS identicalRowsCounted
         FOR JSON PATH, WITHOUT_ARRAY_WRAPPER),
        NULL, @now);

SELECT 'BEFORE' AS Moment, CAST(@before AS nvarchar(4000)) AS RowState;   -- sqlcmd cuts nvarchar(max) at 256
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
