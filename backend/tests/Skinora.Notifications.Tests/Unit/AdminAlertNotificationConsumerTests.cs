using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Notifications.Application.EventHandlers;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Tests.Unit;

/// <summary>
/// WP8 — unit coverage for the admin-alert notification consumers: the
/// broadcast fan-out to every admin (FLAG_ALERT / ESCALATION / PAYMENT_FAILURE
/// / STEAM_BOT_ISSUE), the single-admin payout-issue escalation, the
/// no-admins no-op and the inherited consumer-idempotency contract.
/// </summary>
public class AdminAlertNotificationConsumerTests
{
    private static readonly Guid Admin1 = Guid.NewGuid();
    private static readonly Guid Admin2 = Guid.NewGuid();

    [Fact]
    [Trait("Category", "Unit")]
    public async Task FraudFlagCreated_FansOutAdminFlagAlert_ToEveryAdmin_WithFlagId()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new FraudFlagCreatedAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            NullLogger<FraudFlagCreatedAdminNotificationConsumer>.Instance);

        var flagId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        var domainEvent = new FraudFlagCreatedEvent(
            EventId: Guid.NewGuid(),
            FraudFlagId: flagId,
            UserId: Guid.NewGuid(),
            TransactionId: transactionId,
            Scope: FraudFlagScope.TRANSACTION_PRE_CREATE,
            Type: FraudFlagType.PRICE_DEVIATION,
            EmergencyHoldAppliedToActiveTransactions: false,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.Contains(dispatcher.Requests, r => r.UserId == Admin1);
        Assert.Contains(dispatcher.Requests, r => r.UserId == Admin2);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_FLAG_ALERT, r.Type);
            Assert.Equal(flagId, r.FlagId);
            Assert.Equal(transactionId, r.TransactionId);
            Assert.Equal(transactionId.ToString("D"), r.Parameters["TransactionId"]);
            Assert.Equal("PRICE_DEVIATION", r.Parameters["Reason"]);
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task FraudFlagCreated_AccountLevel_HasFlagId_ButNoTransactionTarget()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new FraudFlagCreatedAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            NullLogger<FraudFlagCreatedAdminNotificationConsumer>.Instance);

        var domainEvent = new FraudFlagCreatedEvent(
            EventId: Guid.NewGuid(),
            FraudFlagId: Guid.NewGuid(),
            UserId: Guid.NewGuid(),
            TransactionId: null,
            Scope: FraudFlagScope.ACCOUNT_LEVEL,
            Type: FraudFlagType.MULTI_ACCOUNT,
            EmergencyHoldAppliedToActiveTransactions: true,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Null(r.TransactionId);
            Assert.NotNull(r.FlagId);
            Assert.Equal("(account-level)", r.Parameters["TransactionId"]);
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task DisputeEscalated_FansOutAdminEscalation_ToEveryAdmin()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new DisputeEscalatedAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            NullLogger<DisputeEscalatedAdminNotificationConsumer>.Instance);

        var transactionId = Guid.NewGuid();
        var domainEvent = new DisputeEscalatedEvent(
            EventId: Guid.NewGuid(),
            DisputeId: Guid.NewGuid(),
            TransactionId: transactionId,
            Type: DisputeType.WRONG_ITEM,
            SellerId: Guid.NewGuid(),
            BuyerId: Guid.NewGuid(),
            AutoEscalated: true,
            Detail: null,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_ESCALATION, r.Type);
            Assert.Equal(transactionId, r.TransactionId);
        });
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(SettlementReviewReasons.DeliverySellerUnreadable, NotificationTemplateKeys.EscalationSellerUnreadable)]
    [InlineData(SettlementReviewReasons.DeliveryBuyerUnreadable, null)]
    [InlineData(SettlementReviewReasons.Unreadable, null)]
    public async Task SettlementReview_OnlyAnUnreadableSellerHasItsOwnText(string reason, string? templateKey)
    {
        var dispatcher = new RecordingDispatcher();
        var alarms = new RecordingMoneyAlarms();
        var sut = new SettlementReviewAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(), alarms,
            NullLogger<SettlementReviewAdminNotificationConsumer>.Instance);

        await sut.Handle(
            new SettlementReviewRequiredEvent(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), reason, "detail", DateTime.UtcNow),
            CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_ESCALATION, r.Type);
            Assert.Equal(templateKey, r.TemplateKey);
        });
        Assert.Single(alarms.Kinds);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SellerPayoutDeferred_FansOutPaymentFailure_WithDeferredErrorCode()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new SellerPayoutDeferredAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            new RecordingMoneyAlarms(),
            NullLogger<SellerPayoutDeferredAdminNotificationConsumer>.Instance);

        var transactionId = Guid.NewGuid();
        var domainEvent = new SellerPayoutDeferredEvent(
            EventId: Guid.NewGuid(),
            TransactionId: transactionId,
            SellerId: Guid.NewGuid(),
            Price: 1m,
            CommissionAmount: 0.02m,
            GasFeeEstimate: 3m,
            ComputedPayout: -1.998m,
            DeferralCount: 3,
            NextAttemptAt: DateTime.UtcNow.AddHours(12),
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.Contains(dispatcher.Requests, r => r.UserId == Admin1);
        Assert.Contains(dispatcher.Requests, r => r.UserId == Admin2);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_PAYMENT_FAILURE, r.Type);
            Assert.Equal(transactionId, r.TransactionId);
            Assert.Equal(transactionId.ToString("D"), r.Parameters["TransactionId"]);
            Assert.Equal("SELLER_PAYOUT_DEFERRED", r.Parameters["ErrorCode"]);
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task T169a_DepositRefundLimitHeld_FansOutPaymentFailure_WithLimitErrorCode()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new DepositRefundLimitHeldAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            NullLogger<DepositRefundLimitHeldAdminNotificationConsumer>.Instance);

        var transactionId = Guid.NewGuid();
        var domainEvent = new DepositRefundLimitHeldEvent(
            EventId: Guid.NewGuid(),
            BlockchainTransactionId: Guid.NewGuid(),
            TransactionId: transactionId,
            Network: BlockchainNetwork.ETHEREUM,
            Type: BlockchainTransactionType.BUYER_REFUND,
            Amount: 64.5m,
            UsedLast24hUsdt: 71.25m,
            LimitUsdt: 100m,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.Contains(dispatcher.Requests, r => r.UserId == Admin1);
        Assert.Contains(dispatcher.Requests, r => r.UserId == Admin2);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_PAYMENT_FAILURE, r.Type);
            Assert.Equal(transactionId, r.TransactionId);
            Assert.Equal("DEPOSIT_REFUND_DAILY_LIMIT:ETHEREUM:BUYER_REFUND", r.Parameters["ErrorCode"]);
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task RefundBlocked_FansOutPaymentFailure_WithReasonErrorCode()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new RefundBlockedAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            new RecordingMoneyAlarms(),
            NullLogger<RefundBlockedAdminNotificationConsumer>.Instance);

        var transactionId = Guid.NewGuid();
        var domainEvent = new RefundBlockedAdminAlertEvent(
            EventId: Guid.NewGuid(),
            TransactionId: transactionId,
            Reason: RefundBlockedReason.BelowMinimumThreshold,
            TotalPaid: 1.5m,
            GasFee: 2.0m,
            NetRefund: -0.5m,
            MinimumThreshold: 1.0m,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_PAYMENT_FAILURE, r.Type);
            Assert.Equal(transactionId, r.TransactionId);
            Assert.Contains("REFUND_BLOCKED", r.Parameters["ErrorCode"]);
            Assert.Contains("BelowMinimumThreshold", r.Parameters["ErrorCode"]);
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task TransferDispatchFailed_FansOutPaymentFailure_WithTypeAndErrorCode()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new TransferDispatchFailedAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            new RecordingMoneyAlarms(),
            NullLogger<TransferDispatchFailedAdminNotificationConsumer>.Instance);

        var transactionId = Guid.NewGuid();
        var domainEvent = new TransferDispatchFailedEvent(
            EventId: Guid.NewGuid(),
            BlockchainTransactionId: Guid.NewGuid(),
            TransactionId: transactionId,
            Type: BlockchainTransactionType.SELLER_PAYOUT,
            Token: StablecoinType.USDT,
            Amount: 97.0m,
            ToAddress: "TKnEzG4qX5n6ZRSeller7B9C2D3E4F5G6H7",
            LastErrorCode: "TRANSFER_BROADCAST_REJECTED",
            LastErrorMessage: "node rejected",
            RetryCount: 3,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_PAYMENT_FAILURE, r.Type);
            Assert.Equal(transactionId, r.TransactionId);
            Assert.Contains("SELLER_PAYOUT", r.Parameters["ErrorCode"]);
            Assert.Contains("TRANSFER_BROADCAST_REJECTED", r.Parameters["ErrorCode"]);
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task TransferDispatchFailed_NullLastErrorCode_FallsBackToDefaultCode()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new TransferDispatchFailedAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            new RecordingMoneyAlarms(),
            NullLogger<TransferDispatchFailedAdminNotificationConsumer>.Instance);

        var transactionId = Guid.NewGuid();
        var domainEvent = new TransferDispatchFailedEvent(
            EventId: Guid.NewGuid(),
            BlockchainTransactionId: Guid.NewGuid(),
            TransactionId: transactionId,
            Type: BlockchainTransactionType.BUYER_REFUND,
            Token: StablecoinType.USDC,
            Amount: 50.0m,
            ToAddress: "TKnEzG4qX5n6ZRBuyer7B9C2D3E4F5G6H7",
            // Sidecar gave no error code on the final attempt — the consumer must
            // substitute the TRANSFER_DISPATCH_FAILED sentinel rather than emit
            // "BUYER_REFUND:" with a dangling separator.
            LastErrorCode: null,
            LastErrorMessage: null,
            RetryCount: 3,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_PAYMENT_FAILURE, r.Type);
            Assert.Equal(transactionId, r.TransactionId);
            Assert.Equal("BUYER_REFUND:TRANSFER_DISPATCH_FAILED", r.Parameters["ErrorCode"]);
        });
    }

    /// <summary>
    /// T172t (⚠ PARA) — the event's own field decides, not the error code: the
    /// same code reads "failed" when it is false and "look at the chain" when true.
    /// </summary>
    [Theory]
    [InlineData(true, NotificationType.ADMIN_PAYMENT_OUTCOME_UNKNOWN)]
    [InlineData(false, NotificationType.ADMIN_PAYMENT_FAILURE)]
    [Trait("Category", "Unit")]
    public async Task TransferDispatchFailed_OutcomeUnknown_HasItsOwnNotification(
        bool outcomeUnknown, NotificationType expected)
    {
        var dispatcher = new RecordingDispatcher();
        var alarms = new RecordingMoneyAlarms();
        var sut = new TransferDispatchFailedAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(), alarms,
            NullLogger<TransferDispatchFailedAdminNotificationConsumer>.Instance);

        var transactionId = Guid.NewGuid();
        await sut.Handle(new TransferDispatchFailedEvent(
            EventId: Guid.NewGuid(),
            BlockchainTransactionId: Guid.NewGuid(),
            TransactionId: transactionId,
            Type: BlockchainTransactionType.SELLER_PAYOUT,
            Token: StablecoinType.USDT,
            Amount: 97.0m,
            ToAddress: "TKnEzG4qX5n6ZRSeller7B9C2D3E4F5G6H7",
            LastErrorCode: "TRANSPORT_FAILURE",
            LastErrorMessage: "timeout",
            RetryCount: 0,
            OccurredAt: DateTime.UtcNow,
            OutcomeUnknown: outcomeUnknown), CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(expected, r.Type);
            Assert.Equal(transactionId, r.TransactionId);
            Assert.Equal(transactionId.ToString("D"), r.Parameters["TransactionId"]);
            Assert.Equal("SELLER_PAYOUT:TRANSPORT_FAILURE", r.Parameters["ErrorCode"]);
        });
        Assert.Equal(["notifications.transfer-dispatch-failed-admin"], alarms.Kinds);
    }

    // v3.0 — BotSessionFailed_FansOutSteamBotIssue_WithBotAndIssue removed with
    // the bot custody layer: the platform runs no Steam bots, so there is no
    // BotSessionFailedEvent and no ADMIN_STEAM_BOT_ISSUE notification (02 §15).

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SellerPayoutIssueEscalated_NotifiesAssignedAdminOnly()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new SellerPayoutIssueEscalatedNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(),
            NullLogger<SellerPayoutIssueEscalatedNotificationConsumer>.Instance);

        var assignedAdmin = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        var domainEvent = new SellerPayoutIssueEscalatedEvent(
            EventId: Guid.NewGuid(),
            IssueId: Guid.NewGuid(),
            TransactionId: transactionId,
            SellerId: Guid.NewGuid(),
            EscalatedToAdminId: assignedAdmin,
            VerificationMessage: "auto-verify could not confirm",
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        var request = Assert.Single(dispatcher.Requests);
        Assert.Equal(assignedAdmin, request.UserId);
        Assert.Equal(NotificationType.ADMIN_PAYMENT_FAILURE, request.Type);
        Assert.Equal(transactionId, request.TransactionId);
        Assert.Equal("PAYOUT_ESCALATED", request.Parameters["ErrorCode"]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BroadcastConsumer_WithNoAdmins_IsNoOp()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new RefundBlockedAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(),
            new StubAdminRecipientResolver(),
            new RecordingMoneyAlarms(),
            NullLogger<RefundBlockedAdminNotificationConsumer>.Instance);

        var domainEvent = new RefundBlockedAdminAlertEvent(
            EventId: Guid.NewGuid(),
            TransactionId: Guid.NewGuid(),
            Reason: RefundBlockedReason.NegativeAmount,
            TotalPaid: 0.1m,
            GasFee: 2.0m,
            NetRefund: -1.9m,
            MinimumThreshold: 1.0m,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.Empty(dispatcher.Requests);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BroadcastConsumer_Idempotent_OnReplay()
    {
        var dispatcher = new RecordingDispatcher();
        var processed = new InMemoryProcessedEventStore();
        var sut = new FraudFlagCreatedAdminNotificationConsumer(
            dispatcher, processed, TwoAdmins(),
            NullLogger<FraudFlagCreatedAdminNotificationConsumer>.Instance);

        var domainEvent = new FraudFlagCreatedEvent(
            EventId: Guid.NewGuid(),
            FraudFlagId: Guid.NewGuid(),
            UserId: Guid.NewGuid(),
            TransactionId: Guid.NewGuid(),
            Scope: FraudFlagScope.TRANSACTION_PRE_CREATE,
            Type: FraudFlagType.HIGH_VOLUME,
            EmergencyHoldAppliedToActiveTransactions: false,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);
        Assert.Equal(2, dispatcher.Requests.Count);

        await sut.Handle(domainEvent, CancellationToken.None);
        Assert.Equal(2, dispatcher.Requests.Count);
    }

    // ---- T172n — platform outage: no Telegram / e-mail copy of a Grafana alarm ----

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("BLOCKCHAIN_TRON", "DEGRADED")]
    [InlineData("BLOCKCHAIN_TRON", "RECOVERED")]
    [InlineData("BLOCKCHAIN_ETHEREUM", "DEGRADED")]
    [InlineData("BLOCKCHAIN_ETHEREUM", "RECOVERED")]
    public async Task PlatformOutage_NetworkComponent_SuppressesTelegramAndEmail_ForEveryAdmin(
        string component, string status)
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new PlatformOutageAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            NullLogger<PlatformOutageAdminNotificationConsumer>.Instance);

        await sut.Handle(
            new PlatformOutageAlertEvent(Guid.NewGuid(), component, status, 3, DateTime.UtcNow),
            CancellationToken.None);

        // Still one in-app notification per admin (the dispatcher writes it);
        // only the two external channels Grafana's money alarm uses are dropped.
        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_PLATFORM_OUTAGE, r.Type);
            Assert.Equal(component, r.Parameters["Component"]);
            Assert.Equal(status, r.Parameters["Status"]);
            Assert.Equal(
                new HashSet<NotificationChannel> { NotificationChannel.TELEGRAM, NotificationChannel.EMAIL },
                r.SuppressedChannels.ToHashSet());
        });
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("STEAM", "DEGRADED")]
    [InlineData("STEAM", "RECOVERED")]
    // A component the probe may add later: not silenced until a Grafana rule covers it.
    [InlineData("SOMETHING_NEW", "DEGRADED")]
    public async Task PlatformOutage_ComponentWithoutGrafanaRule_KeepsEveryChannel(
        string component, string status)
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new PlatformOutageAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            NullLogger<PlatformOutageAdminNotificationConsumer>.Instance);

        await sut.Handle(
            new PlatformOutageAlertEvent(Guid.NewGuid(), component, status, 3, DateTime.UtcNow),
            CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_PLATFORM_OUTAGE, r.Type);
            Assert.Empty(r.SuppressedChannels);
        });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task OtherAdminAlerts_SuppressNoChannel()
    {
        var dispatcher = new RecordingDispatcher();
        var sut = new FraudFlagCreatedAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            NullLogger<FraudFlagCreatedAdminNotificationConsumer>.Instance);

        await sut.Handle(
            new FraudFlagCreatedEvent(
                EventId: Guid.NewGuid(),
                FraudFlagId: Guid.NewGuid(),
                UserId: Guid.NewGuid(),
                TransactionId: null,
                Scope: FraudFlagScope.ACCOUNT_LEVEL,
                Type: FraudFlagType.HIGH_VOLUME,
                EmergencyHoldAppliedToActiveTransactions: false,
                OccurredAt: DateTime.UtcNow),
            CancellationToken.None);

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.All(dispatcher.Requests, r => Assert.Empty(r.SuppressedChannels));
    }

    // ---- T165 — money-alarm category ("para alarmı") ----

    [Fact]
    [Trait("Category", "Unit")]
    public async Task MoneyAlarm_IsRaised_EvenWhenNoAdminExists()
    {
        // The Grafana path (operator Telegram chat / e-mail) must not depend on an
        // admin account or a connected channel: the alarm is reported before the
        // recipients are resolved, and the empty-recipient no-op stays a no-op.
        var alarms = new RecordingMoneyAlarms();
        var sut = new RefundBlockedAdminNotificationConsumer(
            new RecordingDispatcher(), new InMemoryProcessedEventStore(),
            new StubAdminRecipientResolver(), alarms,
            NullLogger<RefundBlockedAdminNotificationConsumer>.Instance);

        await sut.Handle(new RefundBlockedAdminAlertEvent(
            EventId: Guid.NewGuid(),
            TransactionId: Guid.NewGuid(),
            Reason: RefundBlockedReason.NegativeAmount,
            TotalPaid: 0.1m,
            GasFee: 2.0m,
            NetRefund: -1.9m,
            MinimumThreshold: 1.0m,
            OccurredAt: DateTime.UtcNow), CancellationToken.None);

        Assert.Equal(["notifications.refund-blocked-admin"], alarms.Kinds);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task MoneyAlarm_IsRaisedOncePerEvent_NotPerAdmin_AndNotOnReplay()
    {
        var alarms = new RecordingMoneyAlarms();
        var sut = new TransferDispatchFailedAdminNotificationConsumer(
            new RecordingDispatcher(), new InMemoryProcessedEventStore(), TwoAdmins(), alarms,
            NullLogger<TransferDispatchFailedAdminNotificationConsumer>.Instance);

        var domainEvent = new TransferDispatchFailedEvent(
            EventId: Guid.NewGuid(),
            BlockchainTransactionId: Guid.NewGuid(),
            TransactionId: Guid.NewGuid(),
            Type: BlockchainTransactionType.SWEEP,
            Token: StablecoinType.USDT,
            Amount: 10m,
            ToAddress: "TKnEzG4qX5n6ZRHot7B9C2D3E4F5G6H7",
            LastErrorCode: "X",
            LastErrorMessage: null,
            RetryCount: 3,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);
        await sut.Handle(domainEvent, CancellationToken.None);

        Assert.Equal(["notifications.transfer-dispatch-failed-admin"], alarms.Kinds);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ReconciliationMismatch_FansOutToEveryAdmin_WithNetworkAndCount()
    {
        // T165 düzeltme turu (doğrulama bulgu 1, ⚠ PARA): the daily ledger
        // reconciliation mismatch reached only an open admin panel.
        var dispatcher = new RecordingDispatcher();
        var sut = new ReconciliationMismatchAdminNotificationConsumer(
            dispatcher, new InMemoryProcessedEventStore(), TwoAdmins(),
            NullLogger<ReconciliationMismatchAdminNotificationConsumer>.Instance);

        var domainEvent = new ReconciliationMismatchAdminAlertEvent(
            EventId: Guid.NewGuid(),
            Network: "ETHEREUM",
            MismatchCount: 3,
            DepositAddressMismatches: 2,
            HotWalletMismatches: 1,
            ColdWalletMismatches: 0,
            OccurredAt: DateTime.UtcNow);

        await sut.Handle(domainEvent, CancellationToken.None);
        await sut.Handle(domainEvent, CancellationToken.None); // redelivery: idempotent

        Assert.Equal(2, dispatcher.Requests.Count);
        Assert.Contains(dispatcher.Requests, r => r.UserId == Admin1);
        Assert.Contains(dispatcher.Requests, r => r.UserId == Admin2);
        Assert.All(dispatcher.Requests, r =>
        {
            Assert.Equal(NotificationType.ADMIN_RECONCILIATION_MISMATCH, r.Type);
            Assert.Null(r.TransactionId);
            Assert.Equal("ETHEREUM", r.Parameters["Network"]);
            Assert.Equal("3", r.Parameters["MismatchCount"]);
        });
        Assert.False(sut.IsMoneyAlarm);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void MoneyAlarmCategory_IsExactlyTheMoneyConsumers()
    {
        // Every admin-broadcast consumer is classified on purpose: a new one
        // fails this test until it is placed in or out of the money category.
        var money = new[]
        {
            typeof(TransferDispatchFailedAdminNotificationConsumer),
            typeof(RefundBlockedAdminNotificationConsumer),
            typeof(SellerPayoutDeferredAdminNotificationConsumer),
            typeof(SettlementReviewAdminNotificationConsumer),
            typeof(RefundWithoutAcceptedPaymentAdminNotificationConsumer),
        };
        var notMoney = new[]
        {
            typeof(FraudFlagCreatedAdminNotificationConsumer),
            typeof(DisputeEscalatedAdminNotificationConsumer),
            typeof(PlatformOutageAdminNotificationConsumer),
            // T165 — a money matter, but the operator path is its own metric +
            // reconciliation-mismatch rule (with "resolved"); the money-alarm
            // observer here would announce it twice.
            typeof(ReconciliationMismatchAdminNotificationConsumer),
            // T169a (classified when main was merged into T165) — a money matter
            // with its own gauge + deposit-refund-daily-limit-held money rule
            // (with "resolved"); the money-alarm observer would announce it twice.
            typeof(DepositRefundLimitHeldAdminNotificationConsumer),
        };

        var all = typeof(AdminBroadcastNotificationConsumerBase<>).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && IsAdminBroadcast(t))
            .ToHashSet();
        Assert.Equal(all, money.Concat(notMoney).ToHashSet());

        foreach (var type in money)
            Assert.Contains(type.GetConstructors().Single().GetParameters(),
                p => p.ParameterType == typeof(IAdminMoneyAlarmObserver));
        foreach (var type in notMoney)
            Assert.DoesNotContain(type.GetConstructors().Single().GetParameters(),
                p => p.ParameterType == typeof(IAdminMoneyAlarmObserver));

        static bool IsAdminBroadcast(Type t)
        {
            for (var b = t.BaseType; b is not null; b = b.BaseType)
                if (b.IsGenericType && b.GetGenericTypeDefinition() == typeof(AdminBroadcastNotificationConsumerBase<>))
                    return true;
            return false;
        }
    }

    private sealed class RecordingMoneyAlarms : IAdminMoneyAlarmObserver
    {
        public List<string> Kinds { get; } = [];

        public void Raised(string kind) => Kinds.Add(kind);
    }

    private static StubAdminRecipientResolver TwoAdmins() => new(Admin1, Admin2);

    private sealed class StubAdminRecipientResolver : IAdminRecipientResolver
    {
        private readonly IReadOnlyList<Guid> _adminUserIds;

        public StubAdminRecipientResolver(params Guid[] adminUserIds) => _adminUserIds = adminUserIds;

        public Task<IReadOnlyList<Guid>> GetAdminUserIdsAsync(CancellationToken cancellationToken)
            => Task.FromResult(_adminUserIds);
    }

    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        public List<NotificationRequest> Requests { get; } = [];

        public Task DispatchAsync(NotificationRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryProcessedEventStore : IProcessedEventStore
    {
        private readonly HashSet<(Guid eventId, string consumer)> _entries = new();

        public Task<bool> ExistsAsync(
            Guid eventId, string consumerName,
            CancellationToken cancellationToken = default)
            => Task.FromResult(_entries.Contains((eventId, consumerName)));

        public Task MarkAsProcessedAsync(
            Guid eventId, string consumerName,
            CancellationToken cancellationToken = default)
        {
            _entries.Add((eventId, consumerName));
            return Task.CompletedTask;
        }
    }
}
