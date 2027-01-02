using Skinora.Transactions.Tests.Helpers;
using Skinora.Transactions.Application.Networks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Unit.Webhooks;

/// <summary>
/// Unit coverage for <see cref="AmountValidationService"/> (T72 — 02 §4.4,
/// 08 §3.4). Exercises every classification branch against a SQLite
/// in-memory DbContext, with stubbed gas-fee settings / outbox so the
/// assertions can focus on the orchestration contract (state-machine fire,
/// refund-intent persistence, outbox event shape).
/// </summary>
[Trait("Category", "Unit")]
public sealed class AmountValidationServiceTests : IDisposable
{
    static AmountValidationServiceTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
    }

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly StubGasFeeSettingsProvider _settings;
    private readonly StubChargedGasFeeResolver _gasFee;
    private readonly StubRefundBlockedAlertService _alerts;
    private readonly CapturingOutboxService _outbox;
    private readonly RecordingTimeoutScheduling _timeoutScheduling;
    private readonly FakeTimeProvider _clock;
    private readonly AmountValidationService _sut;

    public AmountValidationServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new AppDbContext(options);
        _db.Database.EnsureCreated();

        _settings = new StubGasFeeSettingsProvider
        {
            Settings = new GasFeeSettings(
                ProtectionRatio: 0.10m,
                MinRefundThresholdRatio: 2m,
                RefundGasFeeEstimateUsdt: 2m,
                PayoutGasFeeEstimateUsdt: 0.50m, MaxChargedGasFeeUsdt: 10m),
        };
        _alerts = new StubRefundBlockedAlertService();
        _outbox = new CapturingOutboxService();
        _timeoutScheduling = new RecordingTimeoutScheduling();
        _clock = new FakeTimeProvider();
        _clock.SetUtcNow(new DateTimeOffset(2026, 5, 16, 12, 0, 0, TimeSpan.Zero));

        _gasFee = new StubChargedGasFeeResolver { RefundFee = 2m };
        var decisionService = GasFeeSettingsBackedNetworkSettings.NewRefundDecisionService(_settings);

        _sut = new AmountValidationService(
            _db,
            _gasFee,
            decisionService,
            _alerts,
            _outbox,
            _timeoutScheduling,
            _clock,
            StablecoinContractRegistry.FromOptions(new StablecoinContractOptions()),
            NullLogger<AmountValidationService>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    // WP16 — records CancelTimeoutJobsAsync so tests can assert the payment-timeout
    // job is cancelled when (and only when) the payment confirmation advances the
    // state machine to PAYMENT_RECEIVED. T124 adds the mirror-image record for
    // ArmDeliveryDeadlineAsync.
    //
    // The stub deliberately does NOT write a deadline onto the entity: a double
    // that reproduces production arithmetic would let this class "prove" AC2
    // against itself. The arithmetic is asserted in TimeoutSchedulingServiceTests
    // and end-to-end (real service, real SystemSetting) in
    // BlockchainWebhookEndpointTests; what belongs here is only whether the
    // ConfirmPayment path calls it.
    private sealed class RecordingTimeoutScheduling : ITimeoutSchedulingService
    {
        public List<Guid> Cancelled { get; } = [];
        public List<Guid> DeliveryArmed { get; } = [];

        public Task<TimeoutJobIds> SchedulePaymentTimeoutAsync(Guid transactionId, CancellationToken cancellationToken)
            => Task.FromResult(new TimeoutJobIds("p", "w"));

        public Task CancelTimeoutJobsAsync(Guid transactionId, CancellationToken cancellationToken)
        {
            Cancelled.Add(transactionId);
            return Task.CompletedTask;
        }

        // T231 — the two-step form belongs to the user's cancellation.
        public Task<string[]> DetachTimeoutJobsAsync(Guid transactionId, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public void DeleteTimeoutJob(string jobId) => throw new NotSupportedException();

        public Task<TimeoutJobIds> ReschedulePaymentTimeoutAsync(
            Guid transactionId, TimeSpan remaining, DateTime newPaymentDeadlineUtc, CancellationToken cancellationToken)
            => Task.FromResult(new TimeoutJobIds("p", "w"));

        public Task<DateTime> ArmDeliveryDeadlineAsync(Guid transactionId, CancellationToken cancellationToken)
        {
            DeliveryArmed.Add(transactionId);
            return Task.FromResult(new DateTime(2026, 5, 17, 12, 0, 0, DateTimeKind.Utc));
        }
    }

    // ─── Correct amount ─────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmedPayment_ExactAmount_FiresConfirmPayment_PublishesPaymentReceivedEvent()
    {
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 100m);

        var outcome = await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-1", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.AcceptedExact, outcome);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, fixture.Transaction.Status);
        Assert.NotNull(fixture.Transaction.PaymentReceivedAt);
        Assert.Single(_outbox.Events.OfType<PaymentReceivedEvent>());
        // WP16 — payment arrived → the per-tx payment-timeout job is cancelled.
        Assert.Contains(fixture.Transaction.Id, _timeoutScheduling.Cancelled);
        // T124 — and the seller's delivery window opens in the same unit of work.
        Assert.Contains(fixture.Transaction.Id, _timeoutScheduling.DeliveryArmed);
        Assert.Empty(_outbox.Events.OfType<BuyerPaymentInsufficientEvent>());
        Assert.Empty(_outbox.Events.OfType<BuyerPaymentExcessRefundedEvent>());
        // No refund row written when amount is exact.
        var refundRows = await _db.Set<BlockchainTransaction>()
            .Where(b => b.Type != BlockchainTransactionType.BUYER_PAYMENT)
            .CountAsync();
        Assert.Equal(0, refundRows);
    }

    // ─── DELIVERY_EXPECTED producer (T140) ──────────────────────────────

    [Fact]
    public async Task ConfirmedPayment_PublishesStatusChangedEvent_SoTheSellerIsToldToDeliver()
    {
        // T140 — HappyPathMilestoneNotificationConsumer raises the seller's
        // DELIVERY_EXPECTED notification ("the money is in escrow, send the
        // item directly to the buyer", 03 §3.5 step 2) off
        // TransactionStatusChangedEvent, and this is its only producer. In P2P
        // that notification is the ONLY prompt for the one action the flow
        // waits on — the platform is not a party to the trade. Without it the
        // delivery clock armed two lines earlier runs out against a seller who
        // was never asked, and 06 §3.1 records the fault as theirs.
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 100m);

        await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-t140-1", default);
        await _db.SaveChangesAsync();

        var evt = Assert.Single(_outbox.Events.OfType<TransactionStatusChangedEvent>());
        Assert.Equal(fixture.Transaction.Id, evt.TransactionId);
        // Carried verbatim from around the Fire(), so the realtime relay that
        // now owns this transition's StatusChanged push needs no DB lookup.
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, evt.FromStatus);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, evt.ToStatus);
    }

    [Fact]
    public async Task ConfirmedPayment_PublishesBothEvents_BeforeTheCallerSaves()
    {
        // WP4 (T140-TestClaimsExceedMeasurement) — renamed from
        // ...InTheCallersUnitOfWork, which claimed more than this test can see.
        // The injected CapturingOutboxService only appends to a list; it models
        // no change tracker and no rollback, so atomicity itself is not what is
        // being measured here.
        //
        // What IS measured is the observable half, and it is the half that can
        // regress: both events are published BEFORE the caller's SaveChanges.
        // Atomicity then follows structurally from 09 §13.3 —
        // IOutboxService.PublishAsync only adds the row to the change tracker,
        // so a publish that happens before the save shares the save's
        // transaction. A confirmation that rolls back therefore cannot leave a
        // "send the item" notification behind for a payment that never landed.
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 100m);

        await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-t140-2", default);

        Assert.Equal(2, _outbox.Events.Count);
        Assert.Contains(_outbox.Events, e => e is PaymentReceivedEvent);
        Assert.Contains(_outbox.Events, e => e is TransactionStatusChangedEvent);

        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task ConfirmedPayment_Overpayment_AlsoPublishesStatusChanged()
    {
        // Overpayment advances the state machine, so the seller owes the item
        // exactly as in the exact-amount case — the excess refund rides a
        // separate leg. Pinned because a producer wired only into the "clean"
        // branch would punish this seller the same silent way: delivery clock
        // armed, no prompt sent.
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 110m);

        await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-t140-3", default);
        await _db.SaveChangesAsync();

        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, fixture.Transaction.Status);
        var evt = Assert.Single(_outbox.Events.OfType<TransactionStatusChangedEvent>());
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, evt.ToStatus);
    }

    // ─── Underpayment ───────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmedPayment_Underpayment_ResolvesGasFeeForDepositToRefundAddressTransfer()
    {
        // Prova-GasFeeChargedIsFixedGuess: the resolver must be asked about
        // the ACTUAL refund transfer — deposit address → the buyer's refund
        // address (K9, T147), for the received amount — so the runtime
        // estimate prices the right broadcast.
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 50m);

        await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-gf1", default);

        var call = Assert.Single(_gasFee.RefundCalls);
        Assert.Equal(fixture.PaymentAddress.Address, call.From);
        Assert.Equal(BuyerRefundAddress, call.To);
        Assert.Equal(50m, call.Amount);
        // A buyer payment refunds the token it arrived in, which is the
        // expected one — the wrong-token family is the only place they differ.
        Assert.Equal(StablecoinType.USDT, call.Token);
    }

    [Fact]
    public async Task ConfirmedPayment_ExactMatch_NeverProbesTheGasFeeResolver()
    {
        // The happy path queues no refund; paying for a runtime estimate
        // probe (sidecar + chain + price feed) on every clean payment would
        // put an external dependency in the hot path for nothing.
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 100m);

        await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-gf2", default);

        Assert.Empty(_gasFee.RefundCalls);
    }

    [Fact]
    public async Task ConfirmedPayment_Underpayment_AboveThreshold_QueuesIncorrectAmountRefund()
    {
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 50m);

        var outcome = await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-u1", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.Underpaid, outcome);
        // State machine MUST NOT advance — timeout continues per 02 §4.4.
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, fixture.Transaction.Status);
        // WP16 — the payment-timeout job stays armed (no advance → no cancel).
        Assert.DoesNotContain(fixture.Transaction.Id, _timeoutScheduling.Cancelled);
        // T124 — no advance means no delivery window: the seller has been asked
        // for nothing yet, so a deadline here would count time against them.
        Assert.Empty(_timeoutScheduling.DeliveryArmed);
        // T140 — and no delivery prompt either. The two must move together: a
        // seller told to send the item on an underpayment would be handing over
        // an asset against money that is on its way back to the buyer.
        Assert.Empty(_outbox.Events.OfType<TransactionStatusChangedEvent>());
        var refund = await _db.Set<BlockchainTransaction>()
            .SingleAsync(b => b.Type == BlockchainTransactionType.INCORRECT_AMOUNT_REFUND);
        Assert.Equal(BlockchainTransactionStatus.PENDING, refund.Status);
        // K9 (T147) — the buyer's refund address, never the sender.
        Assert.Equal(BuyerRefundAddress, refund.ToAddress);
        Assert.NotEqual(fixture.BlockchainTransaction.FromAddress, refund.ToAddress);
        // T159a — received 50 minus the refund's own gas (2).
        Assert.Equal(48m, refund.Amount);
        Assert.Equal(2m, refund.GasFee);
        Assert.Null(refund.PaymentAddressId);

        var domainEvent = Assert.Single(_outbox.Events.OfType<BuyerPaymentInsufficientEvent>());
        Assert.Equal(fixture.Transaction.Id, domainEvent.TransactionId);
        Assert.Equal(fixture.Transaction.BuyerId, domainEvent.BuyerId);
        Assert.Equal(refund.Id, domainEvent.RefundTransactionId);
        Assert.Equal(100m, domainEvent.ExpectedAmount);
        Assert.Equal(50m, domainEvent.ReceivedAmount);
        Assert.Equal(fixture.BlockchainTransaction.FromAddress, domainEvent.SourceAddress);
        Assert.Equal(BuyerRefundAddress, domainEvent.RefundAddress);
        Assert.Equal(48m, domainEvent.RefundAmount);
        Assert.Equal(2m, domainEvent.GasFee);
        Assert.Empty(_alerts.Raised);
    }

    [Fact]
    public async Task ConfirmedPayment_Underpayment_BelowThreshold_RaisesAdminAlertAndSkipsRefund()
    {
        // received - gasFee = 3 - 2 = 1 ; threshold = gasFee × 2 = 4 ⇒ block.
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 3m);

        var outcome = await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-u2", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.Underpaid, outcome);
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, fixture.Transaction.Status);
        var refundCount = await _db.Set<BlockchainTransaction>()
            .CountAsync(b => b.Type == BlockchainTransactionType.INCORRECT_AMOUNT_REFUND);
        Assert.Equal(0, refundCount);
        Assert.Empty(_outbox.Events.OfType<BuyerPaymentInsufficientEvent>());
        var alert = Assert.Single(_alerts.Raised);
        Assert.Equal(fixture.Transaction.Id, alert.TransactionId);
        Assert.Equal(RefundBlockedReason.BelowMinimumThreshold, alert.Decision.Reason);
    }

    // ─── Overpayment ────────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmedPayment_Overpayment_AdvancesStateAndQueuesExcessRefund()
    {
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 110m);

        var outcome = await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-o1", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.AcceptedWithExcessRefund, outcome);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, fixture.Transaction.Status);
        // T124 — overpayment advances the state, so it must open the delivery
        // window too: the seller owes the item exactly as in the exact-amount
        // case, and the excess is refunded on a separate leg.
        Assert.Contains(fixture.Transaction.Id, _timeoutScheduling.DeliveryArmed);
        var refund = await _db.Set<BlockchainTransaction>()
            .SingleAsync(b => b.Type == BlockchainTransactionType.EXCESS_REFUND);
        // T159a — the excess (10) minus the refund's own gas (2).
        Assert.Equal(8m, refund.Amount);
        Assert.Equal(2m, refund.GasFee);
        Assert.Equal(BlockchainTransactionStatus.PENDING, refund.Status);
        // K9 (T147) — the excess goes to the buyer's refund address.
        Assert.Equal(BuyerRefundAddress, refund.ToAddress);
        Assert.NotEqual(fixture.BlockchainTransaction.FromAddress, refund.ToAddress);

        Assert.Single(_outbox.Events.OfType<PaymentReceivedEvent>());
        var domainEvent = Assert.Single(_outbox.Events.OfType<BuyerPaymentExcessRefundedEvent>());
        Assert.False(domainEvent.IsMultiPayment);
        Assert.Equal(BuyerRefundAddress, domainEvent.RefundAddress);
        Assert.Equal(10m, domainEvent.ExcessAmount);
        Assert.Equal(100m, domainEvent.ExpectedAmount);
        Assert.Equal(110m, domainEvent.ReceivedAmount);
        Assert.Equal(8m, domainEvent.RefundAmount);
        Assert.Equal(2m, domainEvent.GasFee);
        Assert.Empty(_alerts.Raised);
    }

    [Fact]
    public async Task ConfirmedPayment_Overpayment_ExcessBelowThreshold_AdvancesStateButRaisesAlertOnly()
    {
        // received - expected = 0.5; net = 0.5 - 2 = -1.5 ⇒ NegativeAmount block.
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 100.5m);

        var outcome = await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-o2", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.AcceptedWithExcessRefund, outcome);
        // State machine still advances — the platform has the expected amount.
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, fixture.Transaction.Status);
        var refundCount = await _db.Set<BlockchainTransaction>()
            .CountAsync(b => b.Type == BlockchainTransactionType.EXCESS_REFUND);
        Assert.Equal(0, refundCount);
        Assert.Single(_outbox.Events.OfType<PaymentReceivedEvent>());
        Assert.Empty(_outbox.Events.OfType<BuyerPaymentExcessRefundedEvent>());
        var alert = Assert.Single(_alerts.Raised);
        Assert.Equal(RefundBlockedReason.NegativeAmount, alert.Decision.Reason);
    }

    // ─── Multi-payment ──────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmedPayment_MultiPayment_PostEscrowState_RefundsEntireAmount()
    {
        // Seed the transaction past the payment phase (PAYMENT_RECEIVED) — a stray
        // confirmation after the buyer has already paid in full is the
        // multi-payment scenario in 02 §4.4.
        var fixture = await SeedAsync(
            expectedAmount: 100m,
            receivedAmount: 100m,
            initialStatus: TransactionStatus.PAYMENT_RECEIVED);

        var outcome = await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-m1", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.MultiPaymentRefunded, outcome);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, fixture.Transaction.Status); // unchanged
        // T124 — a stray second payment must not re-arm (i.e. extend) the
        // delivery window the first one opened.
        Assert.Empty(_timeoutScheduling.DeliveryArmed);
        var refund = await _db.Set<BlockchainTransaction>()
            .SingleAsync(b => b.Type == BlockchainTransactionType.EXCESS_REFUND);
        // T159a — the whole received transfer (100) minus the refund's own gas (2).
        Assert.Equal(98m, refund.Amount);
        Assert.Equal(2m, refund.GasFee);
        // K9 (T147) — an extra transfer is refunded to the buyer's refund address.
        Assert.Equal(BuyerRefundAddress, refund.ToAddress);
        Assert.NotEqual(fixture.BlockchainTransaction.FromAddress, refund.ToAddress);
        var domainEvent = Assert.Single(_outbox.Events.OfType<BuyerPaymentExcessRefundedEvent>());
        Assert.True(domainEvent.IsMultiPayment);
        Assert.Equal(BuyerRefundAddress, domainEvent.RefundAddress);
        Assert.Equal(100m, domainEvent.ExcessAmount);
        Assert.Empty(_outbox.Events.OfType<PaymentReceivedEvent>());
        // WP4 (T140-MultiPaymentLeakPin) — the same pin the underpayment and
        // guard-rejected arms already carry. The multi-payment arm never calls
        // AdvanceStateMachineAsync, so no status event is published today; this
        // asserts it stays that way. A delivery prompt here would tell the
        // seller to hand over the item for money already on its way back.
        Assert.Empty(_outbox.Events.OfType<TransactionStatusChangedEvent>());
    }

    // ─── Wrong-token ────────────────────────────────────────────────────

    [Fact]
    public async Task WrongTokenIncoming_AboveThreshold_QueuesWrongTokenRefund()
    {
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 0m); // BUYER_PAYMENT not used here
        var wrongTokenRow = await SeedWrongTokenIncomingAsync(
            fixture,
            amount: 50m,
            actualContract: KnownStablecoinContractsForTest.Usdc);

        var outcome = await _sut.ValidateWrongTokenIncomingAsync(wrongTokenRow, "corr-w1", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.WrongTokenRefundQueued, outcome);
        var refund = await _db.Set<BlockchainTransaction>()
            .SingleAsync(b => b.Type == BlockchainTransactionType.WRONG_TOKEN_REFUND);
        // T159a — the received wrong token (50) minus the refund's own gas (2).
        Assert.Equal(48m, refund.Amount);
        Assert.Equal(2m, refund.GasFee);
        Assert.Equal(BlockchainTransactionStatus.PENDING, refund.Status);
        // K9 (T147) — the wrong token goes back to the buyer's refund address.
        Assert.Equal(BuyerRefundAddress, refund.ToAddress);
        Assert.NotEqual(wrongTokenRow.FromAddress, refund.ToAddress);
        Assert.Equal(KnownStablecoinContractsForTest.Usdc, refund.ActualTokenAddress);
        // 06 §3.8 token semantiği — refund row carries the *expected* stablecoin.
        Assert.Equal(StablecoinType.USDT, refund.Token);

        var domainEvent = Assert.Single(_outbox.Events.OfType<WrongTokenRefundRequestedEvent>());
        Assert.Equal(StablecoinType.USDT, domainEvent.ExpectedStablecoin);
        Assert.Equal(StablecoinType.USDC, domainEvent.ActualStablecoin);
        Assert.Equal(refund.Id, domainEvent.RefundTransactionId);
        Assert.Equal(BuyerRefundAddress, domainEvent.RefundAddress);
        Assert.Empty(_alerts.Raised);
    }

    [Fact]
    public async Task WrongTokenIncoming_BelowThreshold_RaisesAdminAlertOnly()
    {
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 0m);
        var wrongTokenRow = await SeedWrongTokenIncomingAsync(
            fixture,
            amount: 3m,
            actualContract: KnownStablecoinContractsForTest.Usdc);

        var outcome = await _sut.ValidateWrongTokenIncomingAsync(wrongTokenRow, "corr-w2", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.WrongTokenAdminAlert, outcome);
        var refundCount = await _db.Set<BlockchainTransaction>()
            .CountAsync(b => b.Type == BlockchainTransactionType.WRONG_TOKEN_REFUND);
        Assert.Equal(0, refundCount);
        Assert.Empty(_outbox.Events.OfType<WrongTokenRefundRequestedEvent>());
        Assert.Single(_alerts.Raised);
    }

    [Fact]
    public async Task WrongTokenIncoming_EstimatesGasFee_WithTheTokenThatWillBeBroadcast()
    {
        // WrongTokenRefundFeeEstimatesExpectedToken: the dispatcher broadcasts
        // this refund in the token that LANDED (USDC, resolved from
        // ActualTokenAddress), so the estimate must price a USDC transfer. It
        // used to price a USDT transfer out of an address holding no USDT —
        // measured call and broadcast call were two different transfers.
        var fixture = await SeedAsync(expectedAmount: 100m, receivedAmount: 0m);
        var wrongTokenRow = await SeedWrongTokenIncomingAsync(
            fixture,
            amount: 50m,
            actualContract: KnownStablecoinContractsForTest.Usdc);

        await _sut.ValidateWrongTokenIncomingAsync(wrongTokenRow, "corr-w3", default);

        var call = Assert.Single(_gasFee.RefundCalls);
        Assert.Equal(StablecoinType.USDC, call.Token);
        Assert.Equal(fixture.PaymentAddress.Address, call.From);
        Assert.Equal(BuyerRefundAddress, call.To);
        Assert.Equal(50m, call.Amount);
    }

    [Theory]
    [InlineData(StablecoinType.USDT)]
    [InlineData(StablecoinType.USDC)]
    public async Task WrongTokenIncoming_UnresolvableContract_EstimatesWithTheExpectedToken(
        StablecoinType expectedToken)
    {
        // Reachable only when the backend and sidecar allowlists diverge. The
        // dispatcher then fails the refund terminally without broadcasting, so
        // there is no real transfer to price; the expected token keeps the
        // pre-round charge rather than inventing a symbol for an unknown
        // contract.
        //
        // Both stablecoins run because one alone cannot tell "the expected
        // token" from a hard-coded constant: with only a USDT expectation a
        // `?? StablecoinType.USDT` fallback — the very default this method
        // gives the event's ActualStablecoin — passed green.
        var fixture = await SeedAsync(
            expectedAmount: 100m,
            receivedAmount: 0m,
            expectedToken: expectedToken);
        var wrongTokenRow = await SeedWrongTokenIncomingAsync(
            fixture,
            amount: 50m,
            actualContract: "TUnknownContract00000000000000000000");

        await _sut.ValidateWrongTokenIncomingAsync(wrongTokenRow, "corr-w4", default);

        var call = Assert.Single(_gasFee.RefundCalls);
        Assert.Equal(expectedToken, call.Token);
    }

    // ─── Late payment after cancellation (K9, T147) ────────────────────

    [Fact]
    public async Task LatePayment_AfterCancel_QueuesLatePaymentRefund_ToTheBuyersRefundAddress()
    {
        // 02 §4.4 "Timeout sonrası gecikmeli ödeme": the transaction is already
        // cancelled; the post-cancel monitor reports a transfer. K9 — it goes
        // back to the refund address fixed at acceptance, not to the sender.
        var fixture = await SeedAsync(
            expectedAmount: 100m,
            receivedAmount: 100m,
            initialStatus: TransactionStatus.CANCELLED_TIMEOUT);

        var outcome = await _sut.ValidateLatePaymentDetectedAsync(fixture.BlockchainTransaction, "corr-l1", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.LatePaymentRefundQueued, outcome);
        var refund = await _db.Set<BlockchainTransaction>()
            .SingleAsync(b => b.Type == BlockchainTransactionType.LATE_PAYMENT_REFUND);
        // T159a — the late transfer (100) minus the refund's own gas (2).
        Assert.Equal(98m, refund.Amount);
        Assert.Equal(2m, refund.GasFee);
        Assert.Equal(BuyerRefundAddress, refund.ToAddress);
        Assert.NotEqual(fixture.BlockchainTransaction.FromAddress, refund.ToAddress);
        var call = Assert.Single(_gasFee.RefundCalls);
        Assert.Equal(BuyerRefundAddress, call.To);
        var domainEvent = Assert.Single(_outbox.Events.OfType<LatePaymentRefundRequestedEvent>());
        Assert.Equal(fixture.BlockchainTransaction.FromAddress, domainEvent.SourceAddress);
        Assert.Equal(BuyerRefundAddress, domainEvent.RefundAddress);
        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, fixture.Transaction.Status);
    }

    // ─── No refund address: fail closed (K9, T147) ─────────────────────

    public static TheoryData<string> RejectionKinds => new()
    {
        "underpayment", "overpayment", "multi-payment", "wrong-token", "late-payment",
    };

    [Theory]
    [MemberData(nameof(RejectionKinds))]
    public async Task Rejected_Payment_Without_A_Refund_Address_Is_Not_Sent_To_The_Sender_Admin_Is_Alerted(string kind)
    {
        // Unreachable in the normal flow (the deposit is only shown after
        // acceptance fixed the address). If it happens anyway the refund must
        // NOT fall back to the incoming FromAddress — that is the rule K9
        // removed — and the money must not vanish silently either.
        var (received, status) = kind switch
        {
            "underpayment" => (50m, TransactionStatus.SELLER_CONFIRMED),
            "overpayment" => (110m, TransactionStatus.SELLER_CONFIRMED),
            "multi-payment" => (100m, TransactionStatus.PAYMENT_RECEIVED),
            "late-payment" => (100m, TransactionStatus.CANCELLED_TIMEOUT),
            _ => (0m, TransactionStatus.SELLER_CONFIRMED),
        };
        var fixture = await SeedAsync(
            expectedAmount: 100m, receivedAmount: received, initialStatus: status, buyerRefundAddress: null);

        var outcome = kind switch
        {
            "wrong-token" => await _sut.ValidateWrongTokenIncomingAsync(
                await SeedWrongTokenIncomingAsync(fixture, 50m, KnownStablecoinContractsForTest.Usdc), "corr-x", default),
            "late-payment" => await _sut.ValidateLatePaymentDetectedAsync(fixture.BlockchainTransaction, "corr-x", default),
            _ => await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-x", default),
        };
        await _db.SaveChangesAsync();

        Assert.False(await _db.Set<BlockchainTransaction>().AnyAsync(b =>
            b.Type == BlockchainTransactionType.INCORRECT_AMOUNT_REFUND
            || b.Type == BlockchainTransactionType.EXCESS_REFUND
            || b.Type == BlockchainTransactionType.WRONG_TOKEN_REFUND
            || b.Type == BlockchainTransactionType.LATE_PAYMENT_REFUND));
        Assert.Empty(_gasFee.RefundCalls);
        var alert = Assert.Single(_alerts.Raised);
        Assert.Equal(fixture.Transaction.Id, alert.TransactionId);
        Assert.Equal(RefundBlockedReason.RefundAddressMissing, alert.Decision.Reason);
        if (kind == "overpayment")
        {
            // The expected amount arrived — the payment itself still counts.
            Assert.Equal(AmountValidationOutcome.AcceptedWithExcessRefund, outcome);
            Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, fixture.Transaction.Status);
            Assert.Equal(10m, alert.Decision.TotalPaid);
        }
        else
        {
            Assert.Equal(AmountValidationOutcome.RefundAddressMissing, outcome);
        }
    }

    // ─── T159a — rejected-payment refunds are sent net of their own gas ─

    // Owner decision 2026-10-20 (⚠ PARA; 02 §4.7, 05 §3.3, 08 §3.4): on BOTH
    // networks every rejected-payment refund — underpayment, the excess of an
    // overpayment, a multi-payment transfer, a wrong token, a late payment —
    // carries the refunded base minus the refund's own network fee, with the
    // fee snapshotted on GasFee (the BUYER_REFUND shape). The minimum-refund
    // rule is unchanged: net < gas × ratio (or negative) → no row, admin alert.
    // Fees mirror the e2e stack's: TRON 2.00, Ethereum 0.05 USDT.

    public static TheoryData<string, BlockchainNetwork> RejectionKindsByNetwork()
    {
        var data = new TheoryData<string, BlockchainNetwork>();
        foreach (var network in new[] { BlockchainNetwork.TRON, BlockchainNetwork.ETHEREUM })
        {
            foreach (var kind in new[] { "underpayment", "overpayment", "multi-payment", "wrong-token", "late-payment" })
                data.Add(kind, network);
        }
        return data;
    }

    private static decimal RefundFeeOn(BlockchainNetwork network) =>
        network == BlockchainNetwork.ETHEREUM ? 0.05m : 2m;

    [Theory]
    [MemberData(nameof(RejectionKindsByNetwork))]
    public async Task T159a_Rejected_Payment_Refund_Is_Sent_Net_Of_Its_Own_Gas(string kind, BlockchainNetwork network)
    {
        var fee = RefundFeeOn(network);
        _gasFee.RefundFee = fee;

        var fixture = await RunRejectionAsync(kind, network, refundedBase: 50m);

        var refund = await SingleRefundRowAsync(kind);
        Assert.Equal(50m - fee, refund.Amount);   // what the buyer receives
        Assert.Equal(fee, refund.GasFee);          // the deducted estimate, snapshotted
        Assert.Equal(50m, refund.Amount + refund.GasFee!.Value); // 07 §7.5 reconstruction
        Assert.Equal(network, refund.Network);
        Assert.Equal(RefundAddressOn(network), refund.ToAddress);
        Assert.Equal(BlockchainTransactionStatus.PENDING, refund.Status);
        // The deducted fee is the estimate of THIS network's transfer.
        Assert.Equal([network], _gasFee.Networks);
        var (eventRefund, eventGas) = RefundFieldsOfEvent(kind);
        Assert.Equal(50m - fee, eventRefund);
        Assert.Equal(fee, eventGas);
        Assert.Empty(_alerts.Raised);
        Assert.Equal(fixture.Transaction.Id, refund.TransactionId);
    }

    [Theory]
    [MemberData(nameof(RejectionKindsByNetwork))]
    public async Task T159a_Rejected_Payment_Refund_Exactly_At_The_Minimum_Is_Sent(string kind, BlockchainNetwork network)
    {
        // base = 3 × gas → net = 2 × gas = the threshold (gas × ratio 2): the
        // rule is "net < threshold blocks", so this one is still sent.
        var fee = RefundFeeOn(network);
        _gasFee.RefundFee = fee;

        await RunRejectionAsync(kind, network, refundedBase: 3m * fee);

        var refund = await SingleRefundRowAsync(kind);
        Assert.Equal(2m * fee, refund.Amount);
        Assert.Equal(fee, refund.GasFee);
        Assert.Empty(_alerts.Raised);
    }

    [Theory]
    [MemberData(nameof(RejectionKindsByNetwork))]
    public async Task T159a_Rejected_Payment_Refund_Below_The_Minimum_Is_Not_Sent_Admin_Is_Alerted(
        string kind, BlockchainNetwork network)
    {
        // One cent under the boundary: net = 2 × gas − 0.01 < threshold.
        var fee = RefundFeeOn(network);
        _gasFee.RefundFee = fee;
        var refundedBase = 3m * fee - 0.01m;

        await RunRejectionAsync(kind, network, refundedBase);

        Assert.False(await AnyRejectedRefundRowAsync());
        var alert = Assert.Single(_alerts.Raised);
        Assert.Equal(RefundBlockedReason.BelowMinimumThreshold, alert.Decision.Reason);
        Assert.Equal(refundedBase - fee, alert.Decision.NetRefund);
        Assert.Equal(fee, alert.Decision.GasFee);
        Assert.Equal(2m * fee, alert.Decision.Threshold);
    }

    [Theory]
    [MemberData(nameof(RejectionKindsByNetwork))]
    public async Task T159a_Rejected_Payment_Whose_Gas_Exceeds_The_Amount_Is_Not_Sent_Admin_Is_Alerted(
        string kind, BlockchainNetwork network)
    {
        // The fee swallows the whole amount (net negative): nothing is sent.
        var fee = RefundFeeOn(network);
        _gasFee.RefundFee = fee;

        await RunRejectionAsync(kind, network, refundedBase: fee / 2m);

        Assert.False(await AnyRejectedRefundRowAsync());
        var alert = Assert.Single(_alerts.Raised);
        Assert.Equal(RefundBlockedReason.NegativeAmount, alert.Decision.Reason);
        Assert.Equal(-fee / 2m, alert.Decision.NetRefund);
    }

    /// <summary>
    /// Drives one rejection <paramref name="kind"/> on <paramref name="network"/>
    /// so that the refunded base (the received transfer, or the excess for an
    /// overpayment) equals <paramref name="refundedBase"/>.
    /// </summary>
    private async Task<Fixture> RunRejectionAsync(string kind, BlockchainNetwork network, decimal refundedBase)
    {
        var refundTo = RefundAddressOn(network);
        var (received, status) = kind switch
        {
            "underpayment" => (refundedBase, TransactionStatus.SELLER_CONFIRMED),
            "overpayment" => (100m + refundedBase, TransactionStatus.SELLER_CONFIRMED),
            "multi-payment" => (refundedBase, TransactionStatus.PAYMENT_RECEIVED),
            "late-payment" => (refundedBase, TransactionStatus.CANCELLED_TIMEOUT),
            "wrong-token" => (0m, TransactionStatus.SELLER_CONFIRMED),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        var fixture = await SeedAsync(
            expectedAmount: 100m, receivedAmount: received, initialStatus: status,
            buyerRefundAddress: refundTo, network: network);

        _ = kind switch
        {
            "wrong-token" => await _sut.ValidateWrongTokenIncomingAsync(
                await SeedWrongTokenIncomingAsync(
                    fixture,
                    refundedBase,
                    network == BlockchainNetwork.ETHEREUM
                        ? KnownStablecoinContracts.EthereumUsdc
                        : KnownStablecoinContractsForTest.Usdc),
                "corr-t159a", default),
            "late-payment" => await _sut.ValidateLatePaymentDetectedAsync(fixture.BlockchainTransaction, "corr-t159a", default),
            _ => await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-t159a", default),
        };
        await _db.SaveChangesAsync();
        return fixture;
    }

    private static string RefundAddressOn(BlockchainNetwork network) =>
        network == BlockchainNetwork.ETHEREUM ? EthereumBuyerRefundAddress : BuyerRefundAddress;

    private static BlockchainTransactionType RefundTypeOf(string kind) => kind switch
    {
        "underpayment" => BlockchainTransactionType.INCORRECT_AMOUNT_REFUND,
        "overpayment" or "multi-payment" => BlockchainTransactionType.EXCESS_REFUND,
        "wrong-token" => BlockchainTransactionType.WRONG_TOKEN_REFUND,
        "late-payment" => BlockchainTransactionType.LATE_PAYMENT_REFUND,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private Task<BlockchainTransaction> SingleRefundRowAsync(string kind)
    {
        var type = RefundTypeOf(kind);
        return _db.Set<BlockchainTransaction>().AsNoTracking().SingleAsync(b => b.Type == type);
    }

    private Task<bool> AnyRejectedRefundRowAsync() =>
        _db.Set<BlockchainTransaction>().AnyAsync(b =>
            b.Type == BlockchainTransactionType.INCORRECT_AMOUNT_REFUND
            || b.Type == BlockchainTransactionType.EXCESS_REFUND
            || b.Type == BlockchainTransactionType.WRONG_TOKEN_REFUND
            || b.Type == BlockchainTransactionType.LATE_PAYMENT_REFUND);

    private (decimal? RefundAmount, decimal? GasFee) RefundFieldsOfEvent(string kind) => kind switch
    {
        "underpayment" => Pick(Assert.Single(_outbox.Events.OfType<BuyerPaymentInsufficientEvent>())),
        "overpayment" or "multi-payment" => Pick(Assert.Single(_outbox.Events.OfType<BuyerPaymentExcessRefundedEvent>())),
        "wrong-token" => Pick(Assert.Single(_outbox.Events.OfType<WrongTokenRefundRequestedEvent>())),
        "late-payment" => Pick(Assert.Single(_outbox.Events.OfType<LatePaymentRefundRequestedEvent>())),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static (decimal?, decimal?) Pick(BuyerPaymentInsufficientEvent e) => (e.RefundAmount, e.GasFee);
    private static (decimal?, decimal?) Pick(BuyerPaymentExcessRefundedEvent e) => (e.RefundAmount, e.GasFee);
    private static (decimal?, decimal?) Pick(WrongTokenRefundRequestedEvent e) => (e.RefundAmount, e.GasFee);
    private static (decimal?, decimal?) Pick(LatePaymentRefundRequestedEvent e) => (e.RefundAmount, e.GasFee);

    // ─── State machine refused ──────────────────────────────────────────

    [Fact]
    public async Task ConfirmedPayment_OnEmergencyHold_DoesNotAdvanceOrRefund()
    {
        var fixture = await SeedAsync(
            expectedAmount: 100m,
            receivedAmount: 100m,
            isOnHold: true);

        var outcome = await _sut.ValidateConfirmedBuyerPaymentAsync(fixture.BlockchainTransaction, "corr-h1", default);
        await _db.SaveChangesAsync();

        Assert.Equal(AmountValidationOutcome.StateMachineRejected, outcome);
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, fixture.Transaction.Status);
        Assert.Empty(_outbox.Events.OfType<PaymentReceivedEvent>());
        // T124 — a held transaction never entered PAYMENT_RECEIVED, so no
        // delivery clock may start ticking against the seller (05 §4.5).
        Assert.Empty(_timeoutScheduling.DeliveryArmed);
        // T140 — the guard-rejected path returns before either publish, so a
        // fire that never happened raises no DELIVERY_EXPECTED. The hold exists
        // precisely to stop the flow; prompting the seller to send the item
        // would defeat it, and this is the branch that AC1's "a reverted
        // payment confirmation must not produce a notification" names.
        Assert.Empty(_outbox.Events.OfType<TransactionStatusChangedEvent>());
        var refundCount = await _db.Set<BlockchainTransaction>()
            .CountAsync(b => b.Type != BlockchainTransactionType.BUYER_PAYMENT);
        Assert.Equal(0, refundCount);
    }

    // ─── Helpers ────────────────────────────────────────────────────────

    private async Task<Fixture> SeedAsync(
        decimal expectedAmount,
        decimal receivedAmount,
        TransactionStatus initialStatus = TransactionStatus.SELLER_CONFIRMED,
        bool isOnHold = false,
        StablecoinType expectedToken = StablecoinType.USDT,
        string? buyerRefundAddress = BuyerRefundAddress,
        BlockchainNetwork network = BlockchainNetwork.TRON)
    {
        var ethereum = network == BlockchainNetwork.ETHEREUM;
        var seller = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000000401",
            SteamDisplayName = "Seller",
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };
        var buyer = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000000402",
            SteamDisplayName = "Buyer",
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };
        var admin = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000000403",
            SteamDisplayName = "Admin",
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };
        _db.Set<User>().AddRange(seller, buyer, admin);
        var sellerId = seller.Id;
        var buyerId = buyer.Id;

        var tx = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = initialStatus,
            SellerId = sellerId,
            BuyerId = buyerId,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = "76561198000000301",
            Network = ethereum ? BlockchainNetwork.ETHEREUM : null,
            BuyerRefundAddress = buyerRefundAddress,
            ItemAssetId = "asset-1",
            ItemClassId = "cls",
            ItemName = "AK-47 | Redline",
            StablecoinType = expectedToken,
            Price = expectedAmount - 2m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = expectedAmount,
            SellerPayoutAddress = ethereum ? EthereumSellerPayoutAddress : "TSellerPayout00000000000000000000000",
            IsOnHold = isOnHold,
        };

        if (initialStatus == TransactionStatus.CANCELLED_TIMEOUT)
        {
            // CK_Transactions_Cancel (06 §3.5).
            tx.CancelledBy = CancelledByType.TIMEOUT;
            tx.CancelReason = "payment timeout (test)";
            tx.CancelledAt = _clock.GetUtcNow().UtcDateTime;
        }

        if (isOnHold)
        {
            // CK_Transactions_FreezeHold_Reverse: IsOnHold=1 requires
            // TimeoutFrozenAt + TimeoutFreezeReason=EMERGENCY_HOLD (06 §3.5).
            tx.EmergencyHoldAt = _clock.GetUtcNow().UtcDateTime;
            tx.EmergencyHoldReason = "test hold";
            tx.EmergencyHoldByAdminId = admin.Id;
            tx.PreviousStatusBeforeHold = (int)initialStatus;
            tx.TimeoutFrozenAt = _clock.GetUtcNow().UtcDateTime;
            tx.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD;
            tx.TimeoutRemainingSeconds = 600;
        }

        var paymentAddress = new PaymentAddress
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            Network = network,
            Address = ethereum
                ? "0x" + Guid.NewGuid().ToString("N") + "00000000"
                : "TDeposit" + Guid.NewGuid().ToString("N").Substring(0, 26),
            HdWalletIndex = 1,
            ExpectedAmount = expectedAmount,
            ExpectedToken = expectedToken,
            MonitoringStatus = MonitoringStatus.ACTIVE,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };

        var blockchainTx = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            Network = network,
            PaymentAddressId = paymentAddress.Id,
            Type = BlockchainTransactionType.BUYER_PAYMENT,
            TxHash = "0xTest" + Guid.NewGuid().ToString("N"),
            FromAddress = ethereum ? EthereumBuyerSource : "TBuyerSource0000000000000000000000000",
            ToAddress = paymentAddress.Address,
            Amount = receivedAmount,
            Token = expectedToken,
            Status = BlockchainTransactionStatus.CONFIRMED,
            BlockNumber = 1_500_000L,
            ConfirmationCount = 20,
            ConfirmedAt = _clock.GetUtcNow().UtcDateTime,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };

        _db.Set<Transaction>().Add(tx);
        _db.Set<PaymentAddress>().Add(paymentAddress);
        _db.Set<BlockchainTransaction>().Add(blockchainTx);
        await _db.SaveChangesAsync();

        return new Fixture(tx, paymentAddress, blockchainTx);
    }

    private async Task<BlockchainTransaction> SeedWrongTokenIncomingAsync(
        Fixture fixture,
        decimal amount,
        string actualContract)
    {
        var row = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = fixture.Transaction.Id,
            Network = fixture.PaymentAddress.Network,
            PaymentAddressId = fixture.PaymentAddress.Id,
            Type = BlockchainTransactionType.WRONG_TOKEN_INCOMING,
            TxHash = "0xWrong" + Guid.NewGuid().ToString("N"),
            FromAddress = fixture.PaymentAddress.Network == BlockchainNetwork.ETHEREUM
                ? EthereumBuyerSource
                : "TBuyerSource0000000000000000000000000",
            ToAddress = fixture.PaymentAddress.Address,
            Amount = amount,
            Token = fixture.PaymentAddress.ExpectedToken, // expected per 06 §3.8 token semantiği
            ActualTokenAddress = actualContract,
            Status = BlockchainTransactionStatus.DETECTED,
            BlockNumber = null,
            ConfirmationCount = 0,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };
        _db.Set<BlockchainTransaction>().Add(row);
        await _db.SaveChangesAsync();
        return row;
    }

    // K9 (T147) — the buyer's refund address on the transaction, deliberately
    // different from the incoming transfer's FromAddress ("TBuyerSource…").
    private const string BuyerRefundAddress = "TBuyerRefund000000000000000000000000";

    // T159a — Ethereum-shaped counterparts (canonical lowercase, 06 §1.4).
    private const string EthereumBuyerRefundAddress = "0x1111111111111111111111111111111111111111";
    private const string EthereumBuyerSource = "0x2222222222222222222222222222222222222222";
    private const string EthereumSellerPayoutAddress = "0x3333333333333333333333333333333333333333";

    private sealed record Fixture(
        Transaction Transaction,
        PaymentAddress PaymentAddress,
        BlockchainTransaction BlockchainTransaction);

    private sealed class StubGasFeeSettingsProvider : IGasFeeSettingsProvider
    {
        public GasFeeSettings Settings { get; init; } =
            new(ProtectionRatio: 0.10m, MinRefundThresholdRatio: 2m, RefundGasFeeEstimateUsdt: 2m, PayoutGasFeeEstimateUsdt: 0.50m, MaxChargedGasFeeUsdt: 10m);

        public Task<GasFeeSettings> GetAsync(CancellationToken cancellationToken)
            => Task.FromResult(Settings);
    }

    private sealed class StubChargedGasFeeResolver : IChargedGasFeeResolver
    {
        public decimal RefundFee { get; set; } = 2m;
        public GasFeeSource Source { get; set; } = GasFeeSource.RuntimeEstimate;
        public List<BlockchainNetwork> Networks { get; } = [];
        public List<(string? From, string To, decimal Amount, StablecoinType Token)> RefundCalls { get; } = [];

        public Task<ResolvedGasFee> ResolveRefundFeeAsync(
            BlockchainNetwork network, string? fromDepositAddress, string toAddress, decimal amount,
            StablecoinType token, CancellationToken cancellationToken)
        {
            Networks.Add(network);
            RefundCalls.Add((fromDepositAddress, toAddress, amount, token));
            return Task.FromResult(new ResolvedGasFee(RefundFee, Source));
        }

        public Task<ResolvedGasFee> ResolveHotWalletRefundFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ResolvedGasFee(RefundFee, Source));

        public Task<ResolvedGasFee> ResolvePayoutFeeAsync(
            BlockchainNetwork network, string toAddress, decimal amount, StablecoinType token,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ResolvedGasFee(0.50m, Source));
    }

    private sealed class StubRefundBlockedAlertService : IRefundBlockedAlertService
    {
        public List<(Guid TransactionId, RefundDecision Decision)> Raised { get; } = new();

        public Task RaiseAsync(Guid transactionId, RefundDecision decision, CancellationToken cancellationToken)
        {
            Raised.Add((transactionId, decision));
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingOutboxService : IOutboxService
    {
        public List<IDomainEvent> Events { get; } = new();

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// MVP allowlist mirrored from <c>KnownStablecoinContracts</c>
    /// (internal to Skinora.Transactions). Tests use the same address values
    /// without taking the InternalsVisibleTo dependency.
    /// </summary>
    private static class KnownStablecoinContractsForTest
    {
        public const string Usdt = "TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t";
        public const string Usdc = "TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8";
    }
}
