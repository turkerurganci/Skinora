-- T229 - DEPLOY_RUNBOOK V.2 "30. gunun sonu kesintiye denk geldiyse". MONEY.
-- Puts ONE cancelled deposit address, closed (STOPPED) while money was on it,
-- back under watch for three more days. Sends nothing: within a minute the
-- network service watches the address again, finds the transfer, and the
-- ordinary late-payment refund starts.
--
-- 1. Copy this file, fill in the block below, change nothing else.
-- 2. Run with @apply = 0: every check runs, both states are shown, nothing is written.
-- 3. Compare the address with the explorer, then @apply = 1.
--
--   sqlq -d Skinora -i /dev/stdin < reopen-<address id>.sql
--
-- "Msg 51xxx" = refused, nothing was written.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;

-- ============================ FILL IN ============================
DECLARE @apply bit = 0;
DECLARE @paymentAddressId uniqueidentifier = NULL;
DECLARE @address nvarchar(100) = NULL;                 -- as the explorer showed it, with money on it
-- ========================== END FILL IN ==========================

BEGIN TRANSACTION;

DECLARE @found uniqueidentifier;
SELECT @found = p.Id
FROM dbo.PaymentAddresses p WITH (UPDLOCK, HOLDLOCK)
JOIN dbo.Transactions t ON t.Id = p.TransactionId
WHERE p.Id = @paymentAddressId
  AND LOWER(p.Address) = LOWER(LTRIM(RTRIM(@address)))
  AND p.IsDeleted = 0
  AND p.MonitoringStatus = N'STOPPED'
  AND t.Status LIKE N'CANCELLED[_]%'
  AND t.CancelledAt < DATEADD(DAY, -30, SYSUTCDATETIME());

IF @found IS NULL
    THROW 51070, 'Refused: not a closed (STOPPED) deposit address of a transaction cancelled more than 30 days ago, or the address does not match.', 1;

SELECT 'BEFORE' AS Moment, MonitoringStatus, MonitoringExpiresAt FROM dbo.PaymentAddresses WHERE Id = @paymentAddressId;

UPDATE dbo.PaymentAddresses
SET MonitoringStatus    = N'POST_CANCEL_30D',
    MonitoringExpiresAt = DATEADD(DAY, 3, SYSUTCDATETIME()),
    UpdatedAt           = SYSUTCDATETIME()
WHERE Id = @paymentAddressId
  AND MonitoringStatus = N'STOPPED';
IF @@ROWCOUNT <> 1
    THROW 51050, 'Refused: the row changed while this ran.', 1;

SELECT 'AFTER' AS Moment, MonitoringStatus, MonitoringExpiresAt FROM dbo.PaymentAddresses WHERE Id = @paymentAddressId;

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
