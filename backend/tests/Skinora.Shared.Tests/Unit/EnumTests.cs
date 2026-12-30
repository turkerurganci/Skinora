using Skinora.Shared.Enums;

namespace Skinora.Shared.Tests.Unit;

public class EnumTests
{
    // ── DeliveryEvidence (4, [Flags]) — 06 §2.24 ────────────────────

    [Fact]
    public void DeliveryEvidence_ShouldHave5Values()
    {
        var values = Enum.GetValues<DeliveryEvidence>();
        Assert.Equal(5, values.Length);
    }

    [Theory]
    [InlineData(nameof(DeliveryEvidence.NONE), 0)]
    [InlineData(nameof(DeliveryEvidence.BUYER_CONFIRMED), 1)]
    [InlineData(nameof(DeliveryEvidence.INVENTORY_DELTA), 2)]
    [InlineData(nameof(DeliveryEvidence.SELLER_ASSET_GONE), 4)]
    [InlineData(nameof(DeliveryEvidence.BUYER_TRACE_SEEN), 8)]
    public void DeliveryEvidence_ShouldPinBitValue(string valueName, int expectedBit)
    {
        // The bits are persisted as an int (TransactionConfiguration uses
        // HasConversion<int>()), so renumbering them would silently change what
        // every stored row means. Pin them.
        Assert.Equal(expectedBit, (int)Enum.Parse<DeliveryEvidence>(valueName));
    }

    [Fact]
    public void DeliveryEvidence_ShouldBeFlags()
    {
        Assert.NotNull(typeof(DeliveryEvidence).GetCustomAttributes(typeof(FlagsAttribute), false).SingleOrDefault());
    }

    // ── T172s — monitoring enums are stored by name ─────────────────

    [Fact]
    public void MonitoringEnums_ShouldPinNames()
    {
        // Persisted as strings (06 §2.28–§2.31): renaming one orphans its rows.
        Assert.Equal(
            ["AUTH_FAILED", "GEO_BLOCKED", "SANCTIONS_MATCH", "AGE_BLOCKED", "ACCOUNT_BANNED"],
            Enum.GetNames<LoginRejectionReason>());
        Assert.Equal(["DESKTOP", "MOBILE", "TABLET"], Enum.GetNames<VisitDeviceType>());
        Assert.Equal(
            ["PAGE_VIEW", "ACTION", "ERROR", "HIDDEN", "VISIBLE", "LEFT", "RETURNED"],
            Enum.GetNames<VisitEventKind>());
        Assert.Equal(["CLOSED", "LOGGED_OUT", "IDLE", "LOST", "ADMIN"], Enum.GetNames<VisitEndReason>());
    }

    // ── TransactionStatus (12) ──────────────────────────────────────

    [Fact]
    public void TransactionStatus_ShouldHave12Values()
    {
        // 12 after the v3.0 P2P pivot: TRADE_OFFER_SENT_TO_SELLER became
        // SELLER_CONFIRMED, and ITEM_ESCROWED / TRADE_OFFER_SENT_TO_BUYER were
        // removed — the platform neither escrows items nor sends trade offers
        // (02 §2.1).
        var values = Enum.GetValues<TransactionStatus>();
        Assert.Equal(12, values.Length);
    }

    [Theory]
    [InlineData(nameof(TransactionStatus.CREATED))]
    [InlineData(nameof(TransactionStatus.ACCEPTED))]
    [InlineData(nameof(TransactionStatus.SELLER_CONFIRMED))]
    [InlineData(nameof(TransactionStatus.PAYMENT_RECEIVED))]
    [InlineData(nameof(TransactionStatus.ITEM_DELIVERED))]
    [InlineData(nameof(TransactionStatus.COMPLETED))]
    [InlineData(nameof(TransactionStatus.CANCELLED_TIMEOUT))]
    [InlineData(nameof(TransactionStatus.CANCELLED_SELLER))]
    [InlineData(nameof(TransactionStatus.CANCELLED_BUYER))]
    [InlineData(nameof(TransactionStatus.CANCELLED_ADMIN))]
    [InlineData(nameof(TransactionStatus.FLAGGED))]
    [InlineData(nameof(TransactionStatus.REFUNDED))]
    public void TransactionStatus_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(TransactionStatus), Enum.Parse<TransactionStatus>(valueName)));
    }

    // ── BlockchainNetwork (2) — 06 §2.25, T145 ─────────────────────

    [Fact]
    public void BlockchainNetwork_ShouldHave2Values()
    {
        var values = Enum.GetValues<BlockchainNetwork>();
        Assert.Equal(2, values.Length);
    }

    [Theory]
    [InlineData(nameof(BlockchainNetwork.TRON))]
    [InlineData(nameof(BlockchainNetwork.ETHEREUM))]
    public void BlockchainNetwork_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(BlockchainNetwork), Enum.Parse<BlockchainNetwork>(valueName)));
    }

    [Fact]
    public void BlockchainNetwork_Tron_IsTheClrDefault()
    {
        // Rows created by code that does not set a network yet must land on
        // TRON, the only network before F8 — reordering the enum would silently
        // move every such row to another chain.
        Assert.Equal(BlockchainNetwork.TRON, default(BlockchainNetwork));
    }

    // ── WalletAddressType (2) — 06 §2.26, T146 ─────────────────────

    [Fact]
    public void WalletAddressType_ShouldHave2Values()
    {
        var values = Enum.GetValues<WalletAddressType>();
        Assert.Equal(2, values.Length);
    }

    [Theory]
    [InlineData(nameof(WalletAddressType.PAYOUT))]
    [InlineData(nameof(WalletAddressType.REFUND))]
    public void WalletAddressType_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(WalletAddressType), Enum.Parse<WalletAddressType>(valueName)));
    }

    // ── StablecoinType (2) ──────────────────────────────────────────

    [Fact]
    public void StablecoinType_ShouldHave2Values()
    {
        var values = Enum.GetValues<StablecoinType>();
        Assert.Equal(2, values.Length);
    }

    [Theory]
    [InlineData(nameof(StablecoinType.USDT))]
    [InlineData(nameof(StablecoinType.USDC))]
    public void StablecoinType_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(StablecoinType), Enum.Parse<StablecoinType>(valueName)));
    }

    // ── BuyerIdentificationMethod (2) ───────────────────────────────

    [Fact]
    public void BuyerIdentificationMethod_ShouldHave2Values()
    {
        var values = Enum.GetValues<BuyerIdentificationMethod>();
        Assert.Equal(2, values.Length);
    }

    [Theory]
    [InlineData(nameof(BuyerIdentificationMethod.STEAM_ID))]
    [InlineData(nameof(BuyerIdentificationMethod.OPEN_LINK))]
    public void BuyerIdentificationMethod_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(BuyerIdentificationMethod), Enum.Parse<BuyerIdentificationMethod>(valueName)));
    }

    // ── CancelledByType (4) ─────────────────────────────────────────

    [Fact]
    public void CancelledByType_ShouldHave4Values()
    {
        var values = Enum.GetValues<CancelledByType>();
        Assert.Equal(4, values.Length);
    }

    [Theory]
    [InlineData(nameof(CancelledByType.TIMEOUT))]
    [InlineData(nameof(CancelledByType.SELLER))]
    [InlineData(nameof(CancelledByType.BUYER))]
    [InlineData(nameof(CancelledByType.ADMIN))]
    public void CancelledByType_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(CancelledByType), Enum.Parse<CancelledByType>(valueName)));
    }

    // ── BlockchainTransactionType (11) ──────────────────────────────

    [Fact]
    public void BlockchainTransactionType_ShouldHave11Values()
    {
        var values = Enum.GetValues<BlockchainTransactionType>();
        Assert.Equal(11, values.Length);
    }

    [Theory]
    [InlineData(nameof(BlockchainTransactionType.BUYER_PAYMENT))]
    [InlineData(nameof(BlockchainTransactionType.SELLER_PAYOUT))]
    [InlineData(nameof(BlockchainTransactionType.BUYER_REFUND))]
    [InlineData(nameof(BlockchainTransactionType.EXCESS_REFUND))]
    [InlineData(nameof(BlockchainTransactionType.WRONG_TOKEN_INCOMING))]
    [InlineData(nameof(BlockchainTransactionType.WRONG_TOKEN_REFUND))]
    [InlineData(nameof(BlockchainTransactionType.SPAM_TOKEN_INCOMING))]
    [InlineData(nameof(BlockchainTransactionType.LATE_PAYMENT_REFUND))]
    [InlineData(nameof(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND))]
    [InlineData(nameof(BlockchainTransactionType.SWEEP))]
    [InlineData(nameof(BlockchainTransactionType.REFUND_FEE_SWEEP))]
    public void BlockchainTransactionType_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(BlockchainTransactionType), Enum.Parse<BlockchainTransactionType>(valueName)));
    }

    // ── BlockchainTransactionStatus (4) ─────────────────────────────

    [Fact]
    public void BlockchainTransactionStatus_ShouldHave4Values()
    {
        var values = Enum.GetValues<BlockchainTransactionStatus>();
        Assert.Equal(4, values.Length);
    }

    [Theory]
    [InlineData(nameof(BlockchainTransactionStatus.DETECTED))]
    [InlineData(nameof(BlockchainTransactionStatus.PENDING))]
    [InlineData(nameof(BlockchainTransactionStatus.CONFIRMED))]
    [InlineData(nameof(BlockchainTransactionStatus.FAILED))]
    public void BlockchainTransactionStatus_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(BlockchainTransactionStatus), Enum.Parse<BlockchainTransactionStatus>(valueName)));
    }

    // ── DisputeType (3) ─────────────────────────────────────────────

    [Fact]
    public void DisputeType_ShouldHave3Values()
    {
        var values = Enum.GetValues<DisputeType>();
        Assert.Equal(3, values.Length);
    }

    [Theory]
    [InlineData(nameof(DisputeType.PAYMENT))]
    [InlineData(nameof(DisputeType.DELIVERY))]
    [InlineData(nameof(DisputeType.WRONG_ITEM))]
    public void DisputeType_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(DisputeType), Enum.Parse<DisputeType>(valueName)));
    }

    // ── DisputeStatus (5) ───────────────────────────────────────────

    [Fact]
    public void DisputeStatus_ShouldHave5Values()
    {
        // 5 after WP5 added RESOLVED_FOR_SELLER / RESOLVED_FOR_BUYER
        // (admin dispute resolution terminals).
        var values = Enum.GetValues<DisputeStatus>();
        Assert.Equal(5, values.Length);
    }

    [Theory]
    [InlineData(nameof(DisputeStatus.OPEN))]
    [InlineData(nameof(DisputeStatus.ESCALATED))]
    [InlineData(nameof(DisputeStatus.CLOSED))]
    [InlineData(nameof(DisputeStatus.RESOLVED_FOR_SELLER))]
    [InlineData(nameof(DisputeStatus.RESOLVED_FOR_BUYER))]
    public void DisputeStatus_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(DisputeStatus), Enum.Parse<DisputeStatus>(valueName)));
    }

    // ── DisputeResolutionOutcome (2) ────────────────────────────────

    [Fact]
    public void DisputeResolutionOutcome_ShouldHave2Values()
    {
        var values = Enum.GetValues<DisputeResolutionOutcome>();
        Assert.Equal(2, values.Length);
    }

    [Theory]
    [InlineData(nameof(DisputeResolutionOutcome.SELLER_FAVOR))]
    [InlineData(nameof(DisputeResolutionOutcome.BUYER_FAVOR))]
    public void DisputeResolutionOutcome_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(DisputeResolutionOutcome), Enum.Parse<DisputeResolutionOutcome>(valueName)));
    }

    // ── FraudFlagType (4) ───────────────────────────────────────────

    [Fact]
    public void FraudFlagType_ShouldHave6Values()
    {
        // 5 after T82 added SANCTIONS_MATCH (02 §21.1, 06 §2.11);
        // 6 after T129 added DELIVERY_REVERSED — the settlement re-check
        // catching a reversed trade (02 §4.5.1, §14.2). It is a type of its own
        // rather than an ABNORMAL_BEHAVIOR row precisely because §14.2 counts
        // the repeat, and a count needs something to count.
        var values = Enum.GetValues<FraudFlagType>();
        Assert.Equal(6, values.Length);
    }

    [Theory]
    [InlineData(nameof(FraudFlagType.PRICE_DEVIATION))]
    [InlineData(nameof(FraudFlagType.HIGH_VOLUME))]
    [InlineData(nameof(FraudFlagType.ABNORMAL_BEHAVIOR))]
    [InlineData(nameof(FraudFlagType.MULTI_ACCOUNT))]
    [InlineData(nameof(FraudFlagType.SANCTIONS_MATCH))]
    [InlineData(nameof(FraudFlagType.DELIVERY_REVERSED))]
    public void FraudFlagType_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(FraudFlagType), Enum.Parse<FraudFlagType>(valueName)));
    }

    // ── ReviewStatus (3) ────────────────────────────────────────────

    [Fact]
    public void ReviewStatus_ShouldHave3Values()
    {
        var values = Enum.GetValues<ReviewStatus>();
        Assert.Equal(3, values.Length);
    }

    [Theory]
    [InlineData(nameof(ReviewStatus.PENDING))]
    [InlineData(nameof(ReviewStatus.APPROVED))]
    [InlineData(nameof(ReviewStatus.REJECTED))]
    public void ReviewStatus_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(ReviewStatus), Enum.Parse<ReviewStatus>(valueName)));
    }

    // ── NotificationType (30) ───────────────────────────────────────

    [Fact]
    public void NotificationType_ShouldHave30Values()
    {
        // 26 after the v3.0 P2P pivot: ITEM_ESCROWED became PAYMENT_WINDOW_OPEN
        // and TRADE_OFFER_SENT_TO_BUYER became DELIVERY_EXPECTED (which also
        // flipped recipient — it now addresses the seller); ITEM_RETURNED and
        // ADMIN_STEAM_BOT_ISSUE were removed outright.
        // 27 with PAYOUT_ISSUE_RESOLVED (backlog F7Gate-EventsWithoutConsumer):
        // the seller's reported payout problem being closed is its own fact and
        // could not reuse SELLER_PAYMENT_SENT, which promises an amount.
        // 28 with DELIVERY_DETECTED (P2P-DeliveryPollingJob): the poll saw the
        // item arrive while the launch gate is closed, and the buyer is asked
        // to confirm — no existing type tells the buyer that.
        // 29 with ADMIN_RECONCILIATION_MISMATCH (T165): the daily ledger
        // reconciliation mismatch reaches the admins' inbox and channels, not
        // only an open admin panel; no admin type fits a per-network event.
        // 30 with BUYER_TRADE_URL_INVALID (T172g): Steam rejected the buyer's
        // stored trade link and the buyer is asked to save a new one — no
        // existing type asks the buyer to act on their trade link.
        // 31 with ADMIN_PAYMENT_OUTCOME_UNKNOWN (T172t): the money may have left,
        // so the admin must not read "failed" and send it again.
        // 46 with the marketplace's fifteen (T183, 06 §9.8).
        var values = Enum.GetValues<NotificationType>();
        Assert.Equal(46, values.Length);
    }

    [Theory]
    [InlineData(nameof(NotificationType.TRANSACTION_INVITE))]
    [InlineData(nameof(NotificationType.BUYER_ACCEPTED))]
    [InlineData(nameof(NotificationType.PAYMENT_WINDOW_OPEN))]
    [InlineData(nameof(NotificationType.PAYMENT_RECEIVED))]
    [InlineData(nameof(NotificationType.DELIVERY_EXPECTED))]
    [InlineData(nameof(NotificationType.TRANSACTION_COMPLETED))]
    [InlineData(nameof(NotificationType.SELLER_PAYMENT_SENT))]
    [InlineData(nameof(NotificationType.TIMEOUT_WARNING))]
    [InlineData(nameof(NotificationType.TRANSACTION_CANCELLED))]
    [InlineData(nameof(NotificationType.TRANSACTION_FLAGGED))]
    [InlineData(nameof(NotificationType.PAYMENT_INCORRECT))]
    [InlineData(nameof(NotificationType.LATE_PAYMENT_REFUNDED))]
    [InlineData(nameof(NotificationType.PAYMENT_REFUNDED))]
    [InlineData(nameof(NotificationType.DISPUTE_RESULT))]
    [InlineData(nameof(NotificationType.FLAG_RESOLVED))]
    [InlineData(nameof(NotificationType.ADMIN_FLAG_ALERT))]
    [InlineData(nameof(NotificationType.ADMIN_ESCALATION))]
    [InlineData(nameof(NotificationType.ADMIN_PAYMENT_FAILURE))]
    [InlineData(nameof(NotificationType.EMERGENCY_HOLD_APPLIED))]
    [InlineData(nameof(NotificationType.EMERGENCY_HOLD_RELEASED))]
    [InlineData(nameof(NotificationType.INSUFFICIENT_PAYMENT))]
    [InlineData(nameof(NotificationType.OVERPAYMENT_REFUNDED))]
    [InlineData(nameof(NotificationType.WRONG_TOKEN_REFUND))]
    [InlineData(nameof(NotificationType.ACCOUNT_SUSPENDED))]
    [InlineData(nameof(NotificationType.ACCOUNT_UNSUSPENDED))]
    [InlineData(nameof(NotificationType.ADMIN_PLATFORM_OUTAGE))]
    [InlineData(nameof(NotificationType.PAYOUT_ISSUE_RESOLVED))]
    [InlineData(nameof(NotificationType.ADMIN_RECONCILIATION_MISMATCH))]
    [InlineData(nameof(NotificationType.DELIVERY_DETECTED))]
    [InlineData(nameof(NotificationType.BUYER_TRADE_URL_INVALID))]
    [InlineData(nameof(NotificationType.ADMIN_PAYMENT_OUTCOME_UNKNOWN))]
    public void NotificationType_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(NotificationType), Enum.Parse<NotificationType>(valueName)));
    }

    [Fact]
    public void NotificationType_Marketplace_Values_Follow_In_The_Documented_Order()
    {
        // T183 — stored as an int, so the position is part of the contract (06 §9.8).
        Assert.Equal(30, (int)NotificationType.ADMIN_PAYMENT_OUTCOME_UNKNOWN);
        Assert.Equal(
            [
                "MARKET_ORDER_RECEIVED", "MARKET_ORDER_APPROVAL_REMINDER", "MARKET_LISTINGS_HIDDEN",
                "MARKET_LISTING_EXPIRING", "MARKET_LISTING_IN_REVIEW", "MARKET_LISTING_APPROVED",
                "MARKET_LISTING_REJECTED", "MARKET_LISTING_REMOVED", "MARKET_SELLER_REVIEW_APPROVED",
                "MARKET_SELLER_REVIEW_REJECTED", "MARKET_PAYOUT_QUEUED", "MARKET_ORDER_APPROVED",
                "MARKET_ORDER_CLOSED", "ADMIN_MARKET_REVIEW_PENDING", "ADMIN_MARKET_CAPACITY_ALERT",
            ],
            Enum.GetNames<NotificationType>().Skip(31));
    }

    // ── NotificationChannel (3) ─────────────────────────────────────

    [Fact]
    public void NotificationChannel_ShouldHave3Values()
    {
        var values = Enum.GetValues<NotificationChannel>();
        Assert.Equal(3, values.Length);
    }

    [Theory]
    [InlineData(nameof(NotificationChannel.EMAIL))]
    [InlineData(nameof(NotificationChannel.TELEGRAM))]
    [InlineData(nameof(NotificationChannel.DISCORD))]
    public void NotificationChannel_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(NotificationChannel), Enum.Parse<NotificationChannel>(valueName)));
    }

    // ── MonitoringStatus (5) ────────────────────────────────────────

    [Fact]
    public void MonitoringStatus_ShouldHave5Values()
    {
        var values = Enum.GetValues<MonitoringStatus>();
        Assert.Equal(5, values.Length);
    }

    [Theory]
    [InlineData(nameof(MonitoringStatus.ACTIVE))]
    [InlineData(nameof(MonitoringStatus.POST_CANCEL_24H))]
    [InlineData(nameof(MonitoringStatus.POST_CANCEL_7D))]
    [InlineData(nameof(MonitoringStatus.POST_CANCEL_30D))]
    [InlineData(nameof(MonitoringStatus.STOPPED))]
    public void MonitoringStatus_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(MonitoringStatus), Enum.Parse<MonitoringStatus>(valueName)));
    }

    // ── OutboxMessageStatus (4) ─────────────────────────────────────

    [Fact]
    public void OutboxMessageStatus_ShouldHave4Values()
    {
        var values = Enum.GetValues<OutboxMessageStatus>();
        Assert.Equal(4, values.Length);
    }

    [Theory]
    [InlineData(nameof(OutboxMessageStatus.PENDING))]
    [InlineData(nameof(OutboxMessageStatus.PROCESSED))]
    [InlineData(nameof(OutboxMessageStatus.DEFERRED))]
    [InlineData(nameof(OutboxMessageStatus.FAILED))]
    public void OutboxMessageStatus_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(OutboxMessageStatus), Enum.Parse<OutboxMessageStatus>(valueName)));
    }

    // ── ActorType (3) ───────────────────────────────────────────────

    [Fact]
    public void ActorType_ShouldHave3Values()
    {
        var values = Enum.GetValues<ActorType>();
        Assert.Equal(3, values.Length);
    }

    [Theory]
    [InlineData(nameof(ActorType.USER))]
    [InlineData(nameof(ActorType.SYSTEM))]
    [InlineData(nameof(ActorType.ADMIN))]
    public void ActorType_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(ActorType), Enum.Parse<ActorType>(valueName)));
    }

    // ── AuditAction (43) ────────────────────────────────────────────

    [Fact]
    public void AuditAction_ShouldHave48Values()
    {
        // 43 after T182 added the seven MARKETPLACE_* actions (06 §2.19, §9.9).
        // 48 after T179 added OUTBOUND_ROW_RETRY_PROPOSED / _APPROVED /
        // _REJECTED / _REFUSED (a failed outbound row sent again, 07 §9.37) and
        // OUTBOUND_ROW_SETTLED (an unknown outcome settled, DEPLOY_RUNBOOK §S).
        // 36 after T172t added SELLER_PAYOUT_CLOSED_FOR_REFUND (an unsent payout
        // closed because its transaction went the refund way, 06 §2.19).
        // 35 after T169a added DEPOSIT_REFUND_LIMIT_RELEASED (an admin lets a
        // refund held by the deposit refund daily limit go, 07 §9.35 AD42).
        // 34 after T169 added OUTBOUND_TRANSFER_APPROVED (admin approval of a
        // payout/refund while outbound.auto_send_enabled is false, 07 §9.35).
        // 33 after T157 added OUTBOUND_ROW_CLOSURE_PROPOSED / _APPROVED /
        // _REJECTED / _REFUSED (the two-person outbound-row closure tool,
        // 07 §9.32) — each with its row in 06 §2.19.
        // 28 after T103b-2 added BOT_RECOVERY_ITEM_CREATED / BOT_RECOVERY_UPDATED;
        // 29 after WP7 added MAINTENANCE_MODE_CHANGED;
        // 30 after WP8 added BOT_SESSION_FAILED;
        // 32 after WP16 added TIMEOUT_AUTO_EXTENDED / PLATFORM_OUTAGE_DETECTED;
        // 33 after T129's fix round added SETTLEMENT_CLEARED_ADMIN (AD32);
        // 29 after T132 removed the four bot-custody actions
        // (BOT_STATUS_CHANGED / BOT_SESSION_FAILED / BOT_RECOVERY_ITEM_CREATED /
        // BOT_RECOVERY_UPDATED) — the platform runs no Steam bots, so nothing
        // writes them (02 §15). 06 §2.19 never listed those four, so the removal
        // closed the stale half of that drift.
        //
        // Full parity with 06 §2.19 since T133a: that table lists all 29 values
        // and is no longer a subset. The twelve rows it was missing (the four
        // FRAUD_FLAG_*, RECONCILIATION_MISMATCH, COLD_WALLET_TRANSFER_INITIATED,
        // HOT_WALLET_THRESHOLD_BREACHED, SANCTIONS_LIST_ADDRESS_ADDED/REMOVED,
        // MAINTENANCE_MODE_CHANGED, TIMEOUT_AUTO_EXTENDED and
        // PLATFORM_OUTAGE_DETECTED) accrued across T54/T76/T77/T82/WP7/WP16 and
        // were written there in that round. Adding a value here means adding its
        // row there — and never the reverse: do NOT delete enum values to
        // "align", every one of them has a writer.
        var values = Enum.GetValues<AuditAction>();
        Assert.Equal(48, values.Length);
    }

    [Theory]
    [InlineData(nameof(AuditAction.SELLER_PAYOUT_CLOSED_FOR_REFUND))]
    [InlineData(nameof(AuditAction.MARKETPLACE_LISTING_APPROVED))]
    [InlineData(nameof(AuditAction.MARKETPLACE_LISTING_REJECTED))]
    [InlineData(nameof(AuditAction.MARKETPLACE_LISTING_REMOVED))]
    [InlineData(nameof(AuditAction.MARKETPLACE_SELLER_REVIEW_DECIDED))]
    [InlineData(nameof(AuditAction.MARKETPLACE_ORDER_CANCELLED_ADMIN))]
    [InlineData(nameof(AuditAction.MARKETPLACE_PAYMENT_TIMING_DECIDED))]
    [InlineData(nameof(AuditAction.MARKETPLACE_NETWORK_GATE_CHANGED))]
    [InlineData(nameof(AuditAction.OUTBOUND_ROW_RETRY_PROPOSED))]
    [InlineData(nameof(AuditAction.OUTBOUND_ROW_RETRY_APPROVED))]
    [InlineData(nameof(AuditAction.OUTBOUND_ROW_RETRY_REJECTED))]
    [InlineData(nameof(AuditAction.OUTBOUND_ROW_RETRY_REFUSED))]
    [InlineData(nameof(AuditAction.OUTBOUND_ROW_SETTLED))]
    [InlineData(nameof(AuditAction.WALLET_DEPOSIT))]
    [InlineData(nameof(AuditAction.WALLET_WITHDRAW))]
    [InlineData(nameof(AuditAction.WALLET_ESCROW_LOCK))]
    [InlineData(nameof(AuditAction.WALLET_ESCROW_RELEASE))]
    [InlineData(nameof(AuditAction.WALLET_REFUND))]
    [InlineData(nameof(AuditAction.DISPUTE_RESOLVED))]
    [InlineData(nameof(AuditAction.MANUAL_REFUND))]
    [InlineData(nameof(AuditAction.REFUND_BLOCKED))]
    [InlineData(nameof(AuditAction.USER_BANNED))]
    [InlineData(nameof(AuditAction.USER_UNBANNED))]
    [InlineData(nameof(AuditAction.ROLE_CHANGED))]
    [InlineData(nameof(AuditAction.SYSTEM_SETTING_CHANGED))]
    [InlineData(nameof(AuditAction.WALLET_ADDRESS_CHANGED))]
    [InlineData(nameof(AuditAction.FRAUD_FLAG_CREATED))]
    [InlineData(nameof(AuditAction.FRAUD_FLAG_APPROVED))]
    [InlineData(nameof(AuditAction.FRAUD_FLAG_REJECTED))]
    [InlineData(nameof(AuditAction.FRAUD_FLAG_AUTO_HOLD))]
    [InlineData(nameof(AuditAction.TRANSACTION_CANCELLED_ADMIN))]
    [InlineData(nameof(AuditAction.EMERGENCY_HOLD_APPLIED))]
    [InlineData(nameof(AuditAction.EMERGENCY_HOLD_RELEASED))]
    [InlineData(nameof(AuditAction.RECONCILIATION_MISMATCH))]
    [InlineData(nameof(AuditAction.COLD_WALLET_TRANSFER_INITIATED))]
    [InlineData(nameof(AuditAction.HOT_WALLET_THRESHOLD_BREACHED))]
    [InlineData(nameof(AuditAction.SANCTIONS_LIST_ADDRESS_ADDED))]
    [InlineData(nameof(AuditAction.SANCTIONS_LIST_ADDRESS_REMOVED))]
    [InlineData(nameof(AuditAction.MAINTENANCE_MODE_CHANGED))]
    [InlineData(nameof(AuditAction.TIMEOUT_AUTO_EXTENDED))]
    [InlineData(nameof(AuditAction.PLATFORM_OUTAGE_DETECTED))]
    [InlineData(nameof(AuditAction.SETTLEMENT_CLEARED_ADMIN))]
    [InlineData(nameof(AuditAction.OUTBOUND_ROW_CLOSURE_PROPOSED))]
    [InlineData(nameof(AuditAction.OUTBOUND_ROW_CLOSURE_APPROVED))]
    [InlineData(nameof(AuditAction.OUTBOUND_ROW_CLOSURE_REJECTED))]
    [InlineData(nameof(AuditAction.OUTBOUND_ROW_CLOSURE_REFUSED))]
    public void AuditAction_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(AuditAction), Enum.Parse<AuditAction>(valueName)));
    }

    // ── OutboundRowClosureStatus (3) — 06 §3.8c, T157 ───────────────

    [Fact]
    public void OutboundRowClosureStatus_ShouldHave3Values()
    {
        Assert.Equal(3, Enum.GetValues<OutboundRowClosureStatus>().Length);
    }

    [Theory]
    [InlineData(nameof(OutboundRowClosureStatus.PROPOSED))]
    [InlineData(nameof(OutboundRowClosureStatus.APPROVED))]
    [InlineData(nameof(OutboundRowClosureStatus.REJECTED))]
    public void OutboundRowClosureStatus_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(OutboundRowClosureStatus), Enum.Parse<OutboundRowClosureStatus>(valueName)));
    }

    // ── OutboundRowRetryStatus (3) — 06 §2.46, T179 ─────────────────

    [Fact]
    public void OutboundRowRetryStatus_ShouldHave3Values()
    {
        Assert.Equal(
            ["PROPOSED", "APPROVED", "REJECTED"],
            Enum.GetNames<OutboundRowRetryStatus>());
    }

    // ── TimeoutFreezeReason (4) ─────────────────────────────────────

    [Fact]
    public void TimeoutFreezeReason_ShouldHave4Values()
    {
        var values = Enum.GetValues<TimeoutFreezeReason>();
        Assert.Equal(4, values.Length);
    }

    [Theory]
    [InlineData(nameof(TimeoutFreezeReason.MAINTENANCE))]
    [InlineData(nameof(TimeoutFreezeReason.STEAM_OUTAGE))]
    [InlineData(nameof(TimeoutFreezeReason.BLOCKCHAIN_DEGRADATION))]
    [InlineData(nameof(TimeoutFreezeReason.EMERGENCY_HOLD))]
    public void TimeoutFreezeReason_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(TimeoutFreezeReason), Enum.Parse<TimeoutFreezeReason>(valueName)));
    }

    // ── FraudFlagScope (2) ──────────────────────────────────────────

    [Fact]
    public void FraudFlagScope_ShouldHave2Values()
    {
        var values = Enum.GetValues<FraudFlagScope>();
        Assert.Equal(2, values.Length);
    }

    [Theory]
    [InlineData(nameof(FraudFlagScope.ACCOUNT_LEVEL))]
    [InlineData(nameof(FraudFlagScope.TRANSACTION_PRE_CREATE))]
    public void FraudFlagScope_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(FraudFlagScope), Enum.Parse<FraudFlagScope>(valueName)));
    }

    // ── PayoutIssueStatus (5) ───────────────────────────────────────

    [Fact]
    public void PayoutIssueStatus_ShouldHave5Values()
    {
        var values = Enum.GetValues<PayoutIssueStatus>();
        Assert.Equal(5, values.Length);
    }

    [Theory]
    [InlineData(nameof(PayoutIssueStatus.REPORTED))]
    [InlineData(nameof(PayoutIssueStatus.VERIFYING))]
    [InlineData(nameof(PayoutIssueStatus.RETRY_SCHEDULED))]
    [InlineData(nameof(PayoutIssueStatus.ESCALATED))]
    [InlineData(nameof(PayoutIssueStatus.RESOLVED))]
    public void PayoutIssueStatus_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(PayoutIssueStatus), Enum.Parse<PayoutIssueStatus>(valueName)));
    }

    // ── DeliveryStatus (4) — T78 added DEFERRED ─────────────────────

    [Fact]
    public void DeliveryStatus_ShouldHave4Values()
    {
        var values = Enum.GetValues<DeliveryStatus>();
        Assert.Equal(4, values.Length);
    }

    [Theory]
    [InlineData(nameof(DeliveryStatus.PENDING))]
    [InlineData(nameof(DeliveryStatus.SENT))]
    [InlineData(nameof(DeliveryStatus.DEFERRED))]
    [InlineData(nameof(DeliveryStatus.FAILED))]
    public void DeliveryStatus_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(DeliveryStatus), Enum.Parse<DeliveryStatus>(valueName)));
    }

    // ── TransactionTrigger (14) — 05 §4.2 transition table triggers ───

    [Fact]
    public void TransactionTrigger_ShouldHave14Values()
    {
        // 14 after the v3.0 P2P pivot: SellerConfirmReady and DeliveryReversed
        // added; SendTradeOfferToSeller / EscrowItem / SendTradeOfferToBuyer /
        // BuyerDecline removed with the bot custody layer.
        var values = Enum.GetValues<TransactionTrigger>();
        Assert.Equal(14, values.Length);
    }

    [Theory]
    [InlineData(nameof(TransactionTrigger.BuyerAccept))]
    [InlineData(nameof(TransactionTrigger.SellerConfirmReady))]
    [InlineData(nameof(TransactionTrigger.ConfirmPayment))]
    [InlineData(nameof(TransactionTrigger.DeliverItem))]
    [InlineData(nameof(TransactionTrigger.Complete))]
    [InlineData(nameof(TransactionTrigger.DeliveryReversed))]
    [InlineData(nameof(TransactionTrigger.Timeout))]
    [InlineData(nameof(TransactionTrigger.SellerCancel))]
    [InlineData(nameof(TransactionTrigger.BuyerCancel))]
    [InlineData(nameof(TransactionTrigger.AdminCancel))]
    [InlineData(nameof(TransactionTrigger.SellerDecline))]
    [InlineData(nameof(TransactionTrigger.AdminApprove))]
    [InlineData(nameof(TransactionTrigger.AdminReject))]
    public void TransactionTrigger_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(TransactionTrigger), Enum.Parse<TransactionTrigger>(valueName)));
    }

    [Fact]
    public void EmergencyHoldReleaseAction_ShouldHave2Values()
    {
        var values = Enum.GetValues<EmergencyHoldReleaseAction>();
        Assert.Equal(2, values.Length);
    }

    [Theory]
    [InlineData(nameof(EmergencyHoldReleaseAction.RESUME))]
    [InlineData(nameof(EmergencyHoldReleaseAction.CANCEL))]
    public void EmergencyHoldReleaseAction_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(EmergencyHoldReleaseAction), Enum.Parse<EmergencyHoldReleaseAction>(valueName)));
    }

    [Theory]
    [InlineData(nameof(PaymentOutcome.ACCEPTED))]
    [InlineData(nameof(PaymentOutcome.REFUND_QUEUED))]
    [InlineData(nameof(PaymentOutcome.REFUND_BLOCKED))]
    [InlineData(nameof(PaymentOutcome.AWAITING_DECISION))]
    public void PaymentOutcome_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(PaymentOutcome), Enum.Parse<PaymentOutcome>(valueName)));
        Assert.Equal(4, Enum.GetValues<PaymentOutcome>().Length);
    }

    // ── TransactionChannel (2) · PaymentTimingDecision (2) — T181 ───

    [Theory]
    [InlineData(nameof(TransactionChannel.P2P))]
    [InlineData(nameof(TransactionChannel.MARKETPLACE))]
    public void TransactionChannel_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(TransactionChannel), Enum.Parse<TransactionChannel>(valueName)));
        Assert.Equal(2, Enum.GetValues<TransactionChannel>().Length);
        // A transaction whose creator sets no channel is P2P.
        Assert.Equal(TransactionChannel.P2P, default);
    }

    [Theory]
    [InlineData(nameof(PaymentTimingDecision.IN_TIME))]
    [InlineData(nameof(PaymentTimingDecision.REFUND))]
    public void PaymentTimingDecision_ShouldContainExpectedValue(string valueName)
    {
        Assert.True(Enum.IsDefined(typeof(PaymentTimingDecision), Enum.Parse<PaymentTimingDecision>(valueName)));
        Assert.Equal(2, Enum.GetValues<PaymentTimingDecision>().Length);
    }

    // ── The marketplace's enums (11) — T182, 06 §2.35–§2.45 ─────────

    [Theory]
    [InlineData(typeof(MarketplaceListingStatus), "IN_REVIEW,ACTIVE,RESERVED,CLOSED")]
    [InlineData(typeof(MarketplaceListingCloseReason),
        "SOLD,EXPIRED,REVIEW_REJECTED,ADMIN_REMOVED,SELLER_REMOVED,ITEM_NOT_FOUND,ITEM_NOT_ELIGIBLE," +
        "ACCOUNT_CONDITION,SELLER_REJECTED_ORDER,SELLER_CANCELLED_ORDER,SELLER_DID_NOT_DELIVER," +
        "ORDER_CANCELLED_BY_ADMIN,MOVED_TO_PRIVATE_SALE,ACCOUNT_DELETED")]
    [InlineData(typeof(MarketplaceOrderStatus), "AWAITING_SELLER,CONVERTED,CLOSED")]
    [InlineData(typeof(MarketplaceOrderCloseReason),
        "SELLER_NO_RESPONSE,SELLER_REJECTED,SELLER_SIDE_BLOCK,SELLER_INVENTORY_PRIVATE,BUYER_SIDE_BLOCK," +
        "BUYER_WITHDREW,ACCOUNT_RESTRICTED,STEAM_UNAVAILABLE,SELLER_LIMIT_REACHED,SELLER_SALES_BAN," +
        "SELLER_UNDER_REVIEW,MARKETPLACE_CLOSED,ADMIN_CANCELLED")]
    [InlineData(typeof(MarketplaceReviewReason), "PRICE_ABOVE,PRICE_BELOW,DORMANT_ACCOUNT,PREVIOUSLY_REMOVED,HIGH_VOLUME")]
    [InlineData(typeof(MarketplaceReviewStatus), "PENDING,APPROVED,REJECTED,WITHDRAWN")]
    [InlineData(typeof(MarketplaceSellerFaultKind),
        "ORDER_REJECTED,SELLER_SIDE_BLOCK,INVENTORY_PRIVATE,CANCELLED_BEFORE_PAYMENT,NO_RESPONSE")]
    [InlineData(typeof(TradeEligibilitySnapshot), "UNKNOWN,ELIGIBLE,NOT_ELIGIBLE")]
    [InlineData(typeof(MarketplaceProductCategory), "RIFLE,SNIPER_RIFLE,PISTOL,SMG,HEAVY,KNIFE,GLOVES,OTHER")]
    [InlineData(typeof(MarketplaceItemExterior), "FACTORY_NEW,MINIMAL_WEAR,FIELD_TESTED,WELL_WORN,BATTLE_SCARRED")]
    [InlineData(typeof(MarketplaceRestrictedParty), "SELLER,BUYER,BOTH")]
    // T183 — travel as ints in outbox payloads, so the order is fixed too.
    [InlineData(typeof(MarketplaceListingsHiddenReason), "NO_RESPONSE,INVENTORY_PRIVATE,SALES_BAN,SELLER_REVIEW,ACCOUNT_CONDITION")]
    [InlineData(typeof(MarketplaceReviewOutcome), "LISTING_APPROVED,LISTING_REJECTED,LISTING_REMOVED,SELLER_APPROVED,SELLER_REJECTED")]
    [InlineData(typeof(MarketplaceCapacityAlertReason),
        "PAYOUT_WAITING_TOO_LONG,REFUND_WAITING_TOO_LONG,NETWORK_CLOSED_BY_QUEUE,QUEUE_NOT_ADVANCING," +
        "SALE_ABOVE_DAILY_LIMIT_POSSIBLE,APPROVAL_BACKLOG,FINALITY_WAIT_EXTENDED,PAYMENT_TIME_UNKNOWN,PAYMENT_NOT_CONFIRMED")]
    [InlineData(typeof(MarketplacePayoutWaitReason),
        "SHARE_FULL,SHARED_CAP_FULL,P2P_PENDING,P2P_AWAITING_APPROVAL,HELD_BY_STUCK_ROWS,SIGNER_UNAVAILABLE")]
    public void Marketplace_Enum_Has_Exactly_The_Documented_Values(Type type, string values)
    {
        Assert.Equal(values.Split(','), Enum.GetNames(type));
    }

    [Fact]
    public void MarketplaceReviewReason_Values_Are_The_Documented_Bits()
    {
        Assert.Equal([1, 2, 4, 8, 16], Enum.GetValues<MarketplaceReviewReason>().Select(r => (int)r));
    }

    // ── Cross-cutting ───────────────────────────────────────────────

    [Fact]
    public void AllEnums_ShouldExistInSharedNamespace()
    {
        var enumTypes = typeof(TransactionStatus).Assembly
            .GetTypes()
            .Where(t => t.IsEnum && t.Namespace == "Skinora.Shared.Enums")
            .ToList();

        // 25 after the v3.0 P2P pivot removed 5 bot/trade enums (TradeOfferDirection,
        // TradeOfferStatus, PlatformSteamBotStatus, BotRecoveryStatus, ItemRefundTrigger)
        // and added DeliveryEvidence; 26 since T145 added BlockchainNetwork (06 §2.25);
        // 27 since T146 added WalletAddressType (06 §2.26);
        // 28 since T157 added OutboundRowClosureStatus (06 §2.27);
        // 32 since T172s added LoginRejectionReason, VisitDeviceType, VisitEventKind
        // and VisitEndReason (06 §2.28–§2.31);
        // 33 since T176 added PaymentOutcome (06 §2.32);
        // 35 since T181 added TransactionChannel and PaymentTimingDecision (06 §2.33–§2.34);
        // 46 since T182 added the marketplace's eleven (06 §2.35–§2.45);
        // 47 since T179 added OutboundRowRetryStatus (06 §2.46);
        // 51 since T183 added the marketplace events' four (06 §2.47–§2.50).
        Assert.Equal(51, enumTypes.Count);
    }
}
