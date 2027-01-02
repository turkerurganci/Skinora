using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Skinora.Shared.Domain;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Exceptions;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.History;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;

namespace Skinora.Transactions.Application.Webhooks;

/// <inheritdoc cref="IAmountValidationService"/>
public sealed class AmountValidationService : IAmountValidationService
{
    private readonly AppDbContext _db;
    private readonly IChargedGasFeeResolver _chargedGasFee;
    private readonly IRefundDecisionService _refundDecision;
    private readonly IRefundBlockedAlertService _refundBlockedAlert;
    private readonly IOutboxService _outbox;
    private readonly ITimeoutSchedulingService _timeoutScheduling;
    private readonly TimeProvider _clock;
    private readonly IStablecoinContractRegistry _contracts;
    private readonly ILogger<AmountValidationService> _logger;

    public AmountValidationService(
        AppDbContext db,
        IChargedGasFeeResolver chargedGasFee,
        IRefundDecisionService refundDecision,
        IRefundBlockedAlertService refundBlockedAlert,
        IOutboxService outbox,
        ITimeoutSchedulingService timeoutScheduling,
        TimeProvider clock,
        IStablecoinContractRegistry contracts,
        ILogger<AmountValidationService> logger)
    {
        _db = db;
        _chargedGasFee = chargedGasFee;
        _refundDecision = refundDecision;
        _refundBlockedAlert = refundBlockedAlert;
        _outbox = outbox;
        _timeoutScheduling = timeoutScheduling;
        _clock = clock;
        _contracts = contracts;
        _logger = logger;
    }

    /// <summary>
    /// How a branch gets the refund's network fee (T176): estimated on the spot,
    /// or taken before the transaction row was locked and only used here.
    /// </summary>
    private readonly record struct RefundFeeSource(bool EstimateNow, decimal? Prepared)
    {
        public static readonly RefundFeeSource Live = new(true, null);
    }

    public async Task<decimal?> QuoteRefundFeeAsync(
        BlockchainTransaction payment, bool onlyIfRefundExpected, CancellationToken cancellationToken)
    {
        var paymentAddress = await _db.Set<PaymentAddress>().AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == payment.PaymentAddressId, cancellationToken);
        var transaction = await _db.Set<Transaction>().AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == payment.TransactionId, cancellationToken);
        if (paymentAddress is null || string.IsNullOrWhiteSpace(transaction?.BuyerRefundAddress)) return null;

        // The happy path queues no refund and must not pay for an estimate.
        if (onlyIfRefundExpected
            && transaction.Status == TransactionStatus.SELLER_CONFIRMED
            && payment.Amount == paymentAddress.ExpectedAmount)
        {
            return null;
        }

        return await ResolveRefundGasFeeAsync(
            paymentAddress, transaction.BuyerRefundAddress, payment, paymentAddress.ExpectedToken, cancellationToken);
    }

    public async Task<PaymentDecision> DecidePaymentAsync(
        BlockchainTransaction payment,
        decimal? preparedRefundFee,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (await IsUnrecordedAcceptedPaymentAsync(payment, cancellationToken))
        {
            payment.PaymentOutcome = PaymentOutcome.ACCEPTED;
            _logger.LogWarning(
                "Payment {PaymentId} txHash={TxHash} is the one transaction {TransactionId} was paid with; its missing result is written, no money moves. correlationId={CorrelationId}",
                payment.Id, payment.TxHash, payment.TransactionId, correlationId);
            return new PaymentDecision(AmountValidationOutcome.AcceptedExact, []);
        }

        // 05 §12.7 "Karar sırası", 02 §4.4 — a transaction that already ended,
        // COMPLETED included, returns the payment as late, whatever event reported it.
        var status = await _db.Set<Transaction>()
            .Where(t => t.Id == payment.TransactionId)
            .Select(t => (TransactionStatus?)t.Status)
            .FirstOrDefaultAsync(cancellationToken);
        var fee = new RefundFeeSource(EstimateNow: false, preparedRefundFee);
        var endedJobs = new List<string>(2);
        var outcome = status is { } known && TransactionStatusSets.Terminal.Contains(known)
            ? await ValidateLatePaymentAsync(payment, fee, correlationId, cancellationToken)
            : await ValidateConfirmedPaymentAsync(payment, fee, endedJobs, correlationId, cancellationToken);
        return new PaymentDecision(outcome, endedJobs);
    }

    public void DeleteEndedJobs(Guid transactionId, IReadOnlyList<string> jobIds) =>
        _timeoutScheduling.DeleteEndedJobs(transactionId, jobIds, _logger);

    /// <summary>
    /// T176 — true when the transaction was paid with this very row but nothing
    /// says so: it has its payment, no <c>ACCEPTED</c> row, and this is the last
    /// full payment that was final by then (the rule the migration uses). The
    /// step writes both together, so only a backend from before T176 that ran
    /// after the migration leaves this. Without the check the payment would look
    /// like a second one and be refunded while the trade goes on.
    /// </summary>
    private async Task<bool> IsUnrecordedAcceptedPaymentAsync(
        BlockchainTransaction payment, CancellationToken cancellationToken)
    {
        var paidAt = await _db.Set<Transaction>()
            .Where(t => t.Id == payment.TransactionId)
            .Select(t => t.PaymentReceivedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (paidAt is null) return false;
        var address = await LoadPaymentAddressAsync(payment.PaymentAddressId, cancellationToken);
        if (address is null) return false;

        var payments = _db.Set<BlockchainTransaction>().AsNoTracking()
            .Where(b => b.TransactionId == payment.TransactionId
                && b.Type == BlockchainTransactionType.BUYER_PAYMENT
                && b.Status == BlockchainTransactionStatus.CONFIRMED);
        if (await payments.AnyAsync(b => b.PaymentOutcome == PaymentOutcome.ACCEPTED, cancellationToken))
            return false;

        var paidWith = await payments
            .Where(b => b.ConfirmedAt <= paidAt && b.Amount >= address.ExpectedAmount)
            .OrderByDescending(b => b.ConfirmedAt).ThenBy(b => b.Id)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return paidWith == payment.Id;
    }

    public Task RaiseUndecidedPaymentAlertAsync(BlockchainTransaction payment, CancellationToken cancellationToken) =>
        _refundBlockedAlert.RaiseAsync(
            payment.TransactionId,
            new RefundDecision(
                RefundOutcome.Block, NetRefund: 0m, Threshold: 0m, GasFee: 0m,
                TotalPaid: payment.Amount, RefundBlockedReason.PaymentUndecided),
            cancellationToken);

    public Task<AmountValidationOutcome> ValidateConfirmedBuyerPaymentAsync(
        BlockchainTransaction confirmedPayment,
        string correlationId,
        CancellationToken cancellationToken) =>
        ValidateConfirmedPaymentAsync(confirmedPayment, RefundFeeSource.Live, [], correlationId, cancellationToken);

    /// <param name="endedJobs">Receives the jobs of the payment window when the payment is accepted.</param>
    private async Task<AmountValidationOutcome> ValidateConfirmedPaymentAsync(
        BlockchainTransaction confirmedPayment,
        RefundFeeSource fee,
        List<string> endedJobs,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (confirmedPayment.Type != BlockchainTransactionType.BUYER_PAYMENT)
        {
            throw new InvalidOperationException(
                $"AmountValidationService.ValidateConfirmedBuyerPaymentAsync expects BUYER_PAYMENT; got {confirmedPayment.Type}.");
        }

        var paymentAddress = await LoadPaymentAddressAsync(confirmedPayment.PaymentAddressId, cancellationToken);
        if (paymentAddress is null)
        {
            _logger.LogWarning(
                "Amount validation skipped — payment address {PaymentAddressId} missing for BlockchainTransaction {Id}. correlationId={CorrelationId}",
                confirmedPayment.PaymentAddressId, confirmedPayment.Id, correlationId);
            return AmountValidationOutcome.MissingNavigation;
        }

        var transaction = await _db.Set<Transaction>()
            .FirstOrDefaultAsync(t => t.Id == confirmedPayment.TransactionId, cancellationToken);
        if (transaction is null)
        {
            _logger.LogWarning(
                "Amount validation skipped — transaction {TransactionId} missing for BlockchainTransaction {Id}. correlationId={CorrelationId}",
                confirmedPayment.TransactionId, confirmedPayment.Id, correlationId);
            return AmountValidationOutcome.MissingNavigation;
        }

        if (IsHeld(transaction, confirmedPayment, correlationId))
            return AmountValidationOutcome.StateMachineRejected;

        var expected = paymentAddress.ExpectedAmount;
        var received = confirmedPayment.Amount;

        // 02 §4.4 + 08 §3.4 tutar doğrulama tablosu — strict equality (no tolerance, 06 §8.3).
        // Branch order: multi-payment is detected by Transaction.Status (state already past
        // SELLER_CONFIRMED) regardless of equality, so it must precede the exact/over/under split.
        // The gas fee is resolved inside each refund branch, not up front — the
        // exact-match happy path queues no refund and must not pay for a
        // runtime estimate probe (Prova-GasFeeChargedIsFixedGuess), and the
        // estimate needs the refund target, which the branch resolves (K9).
        if (transaction.Status != TransactionStatus.SELLER_CONFIRMED)
        {
            return await HandleMultiPaymentAsync(
                confirmedPayment,
                paymentAddress,
                transaction,
                fee,
                correlationId,
                cancellationToken);
        }

        // SELLER_CONFIRMED — the standard payment window. A refused transition
        // leaves the row without a result, so it is tried again (T176).
        if (received == expected)
        {
            if (!await AdvanceStateMachineAsync(transaction, confirmedPayment, endedJobs, correlationId, cancellationToken))
                return AmountValidationOutcome.StateMachineRejected;
            confirmedPayment.PaymentOutcome = PaymentOutcome.ACCEPTED;
            return AmountValidationOutcome.AcceptedExact;
        }

        if (received > expected)
        {
            return await HandleOverpaymentAsync(
                confirmedPayment,
                paymentAddress,
                transaction,
                fee,
                endedJobs,
                correlationId,
                cancellationToken);
        }

        return await HandleUnderpaymentAsync(
            confirmedPayment,
            paymentAddress,
            transaction,
            fee,
            correlationId,
            cancellationToken);
    }

    public async Task<AmountValidationOutcome> ValidateWrongTokenIncomingAsync(
        BlockchainTransaction wrongTokenIncoming,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (wrongTokenIncoming.Type != BlockchainTransactionType.WRONG_TOKEN_INCOMING)
        {
            throw new InvalidOperationException(
                $"AmountValidationService.ValidateWrongTokenIncomingAsync expects WRONG_TOKEN_INCOMING; got {wrongTokenIncoming.Type}.");
        }

        var paymentAddress = await LoadPaymentAddressAsync(wrongTokenIncoming.PaymentAddressId, cancellationToken);
        if (paymentAddress is null)
        {
            _logger.LogWarning(
                "Wrong-token validation skipped — payment address {PaymentAddressId} missing. correlationId={CorrelationId}",
                wrongTokenIncoming.PaymentAddressId, correlationId);
            return AmountValidationOutcome.MissingNavigation;
        }

        var transaction = await _db.Set<Transaction>()
            .FirstOrDefaultAsync(t => t.Id == wrongTokenIncoming.TransactionId, cancellationToken);
        if (transaction is null || transaction.BuyerId is null)
        {
            _logger.LogWarning(
                "Wrong-token validation skipped — transaction {TransactionId} or buyer missing. correlationId={CorrelationId}",
                wrongTokenIncoming.TransactionId, correlationId);
            return AmountValidationOutcome.MissingNavigation;
        }

        // Price the transfer the dispatcher will actually broadcast. For this
        // family it sends the token that LANDED on the deposit address, resolved
        // from ActualTokenAddress with the same options — not the expected one.
        // An unresolvable contract is reachable only if the backend and sidecar
        // allowlists diverge; the dispatcher then fails the refund terminally
        // without broadcasting, so there is no real transfer to price and the
        // expected token keeps this path's pre-round charge.
        var resolvedActualToken = ResolveStablecoinByContract(
            paymentAddress.Network, wrongTokenIncoming.ActualTokenAddress);
        var received = wrongTokenIncoming.Amount;

        var refundTo = await RequireRefundTargetAsync(transaction, wrongTokenIncoming, received, correlationId, cancellationToken);
        if (refundTo is null) return AmountValidationOutcome.RefundAddressMissing;

        var gasFee = await ResolveRefundGasFeeAsync(
            paymentAddress,
            refundTo,
            wrongTokenIncoming,
            resolvedActualToken ?? paymentAddress.ExpectedToken,
            cancellationToken);

        var decision = await _refundDecision.ResolveBuyerRefundAsync(paymentAddress.Network, received, gasFee, cancellationToken);
        if (decision.Outcome == RefundOutcome.Block)
        {
            await _refundBlockedAlert.RaiseAsync(transaction.Id, decision, cancellationToken);
            _logger.LogWarning(
                "Wrong-token refund blocked — txHash={TxHash} received={Received} reason={Reason} correlationId={CorrelationId}",
                wrongTokenIncoming.TxHash, received, decision.Reason, correlationId);
            return AmountValidationOutcome.WrongTokenAdminAlert;
        }

        var actualToken = resolvedActualToken
            ?? StablecoinType.USDT; // Defensive fallback — sidecar already filtered allowlist.

        var refundRow = QueueRefundIntent(
            transaction.Id,
            paymentAddress.Network,
            BlockchainTransactionType.WRONG_TOKEN_REFUND,
            refundTo,
            decision,
            // 06 §3.8 token semantiği — Token = expected for wrong-token rows;
            // ActualTokenAddress carries the wrong contract.
            paymentAddress.ExpectedToken,
            wrongTokenIncoming.Id,
            actualTokenAddress: wrongTokenIncoming.ActualTokenAddress);

        await _outbox.PublishAsync(
            new WrongTokenRefundRequestedEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                BuyerId: transaction.BuyerId.Value,
                RefundTransactionId: refundRow.Id,
                ExpectedStablecoin: paymentAddress.ExpectedToken,
                ActualStablecoin: actualToken,
                ActualContractAddress: wrongTokenIncoming.ActualTokenAddress ?? string.Empty,
                ReceivedAmount: received,
                SourceAddress: wrongTokenIncoming.FromAddress,
                TxHash: wrongTokenIncoming.TxHash ?? string.Empty,
                OccurredAt: _clock.GetUtcNow().UtcDateTime,
                RefundAddress: refundTo,
                RefundAmount: decision.NetRefund,
                GasFee: decision.GasFee),
            cancellationToken);

        _logger.LogInformation(
            "Wrong-token refund queued — txHash={TxHash} received={Received} net={Net} gasFee={GasFee} actual={Actual} expected={Expected} refundId={RefundId} correlationId={CorrelationId}",
            wrongTokenIncoming.TxHash, received, decision.NetRefund, decision.GasFee, actualToken, paymentAddress.ExpectedToken, refundRow.Id, correlationId);
        return AmountValidationOutcome.WrongTokenRefundQueued;
    }

    public Task<AmountValidationOutcome> ValidateLatePaymentDetectedAsync(
        BlockchainTransaction latePayment,
        string correlationId,
        CancellationToken cancellationToken) =>
        ValidateLatePaymentAsync(latePayment, RefundFeeSource.Live, correlationId, cancellationToken);

    private async Task<AmountValidationOutcome> ValidateLatePaymentAsync(
        BlockchainTransaction latePayment,
        RefundFeeSource fee,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (latePayment.Type != BlockchainTransactionType.BUYER_PAYMENT)
        {
            throw new InvalidOperationException(
                $"AmountValidationService.ValidateLatePaymentDetectedAsync expects BUYER_PAYMENT; got {latePayment.Type}.");
        }

        var paymentAddress = await LoadPaymentAddressAsync(latePayment.PaymentAddressId, cancellationToken);
        if (paymentAddress is null)
        {
            _logger.LogWarning(
                "Late-payment validation skipped — payment address {PaymentAddressId} missing for BlockchainTransaction {Id}. correlationId={CorrelationId}",
                latePayment.PaymentAddressId, latePayment.Id, correlationId);
            return AmountValidationOutcome.MissingNavigation;
        }

        var transaction = await _db.Set<Transaction>()
            .FirstOrDefaultAsync(t => t.Id == latePayment.TransactionId, cancellationToken);
        if (transaction is null || transaction.BuyerId is null)
        {
            _logger.LogWarning(
                "Late-payment validation skipped — transaction {TransactionId} or buyer missing. correlationId={CorrelationId}",
                latePayment.TransactionId, correlationId);
            return AmountValidationOutcome.MissingNavigation;
        }

        if (IsHeld(transaction, latePayment, correlationId))
            return AmountValidationOutcome.StateMachineRejected;

        var earlier = await ReadEarlierRefundsAsync(latePayment, cancellationToken);
        if (await SettleFromEarlierRefundsAsync(latePayment, earlier, correlationId, cancellationToken))
        {
            return latePayment.PaymentOutcome == PaymentOutcome.REFUND_BLOCKED
                ? AmountValidationOutcome.LatePaymentAdminAlert
                : AmountValidationOutcome.LatePaymentRefundQueued;
        }

        var received = earlier.Unrefunded;

        var refundTo = await RequireRefundTargetAsync(transaction, latePayment, received, correlationId, cancellationToken);
        if (refundTo is null) return AmountValidationOutcome.RefundAddressMissing;

        if (await ResolveFeeAsync(fee, paymentAddress, refundTo, latePayment, cancellationToken) is not { } gasFee)
            return AmountValidationOutcome.RefundFeeRequired;

        // 02 §4.4 / 08 §3.4 — refund decision is the same minimum-threshold
        // rule used for underpayment / wrong-token: net < 2× gas blocks the
        // refund. The post-cancel transaction never advances; this purely
        // queues a refund intent for T73 dispatch.
        var decision = await _refundDecision.ResolveBuyerRefundAsync(paymentAddress.Network, received, gasFee, cancellationToken);
        if (decision.Outcome == RefundOutcome.Block)
        {
            await _refundBlockedAlert.RaiseAsync(transaction.Id, decision, cancellationToken);
            latePayment.PaymentOutcome = PaymentOutcome.REFUND_BLOCKED;
            _logger.LogWarning(
                "Late-payment refund blocked — txHash={TxHash} received={Received} reason={Reason} correlationId={CorrelationId}",
                latePayment.TxHash, received, decision.Reason, correlationId);
            return AmountValidationOutcome.LatePaymentAdminAlert;
        }

        var refundRow = QueueRefundIntent(
            transaction.Id,
            paymentAddress.Network,
            BlockchainTransactionType.LATE_PAYMENT_REFUND,
            refundTo,
            decision,
            paymentAddress.ExpectedToken,
            latePayment.Id);
        latePayment.PaymentOutcome = PaymentOutcome.REFUND_QUEUED;

        await _outbox.PublishAsync(
            new LatePaymentRefundRequestedEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                BuyerId: transaction.BuyerId.Value,
                RefundTransactionId: refundRow.Id,
                ReceivedAmount: received,
                Stablecoin: paymentAddress.ExpectedToken,
                SourceAddress: latePayment.FromAddress,
                TxHash: latePayment.TxHash ?? string.Empty,
                MonitorState: paymentAddress.MonitoringStatus,
                OccurredAt: _clock.GetUtcNow().UtcDateTime,
                RefundAddress: refundTo,
                RefundAmount: decision.NetRefund,
                GasFee: decision.GasFee),
            cancellationToken);

        _logger.LogInformation(
            "Late-payment refund queued — txHash={TxHash} received={Received} net={Net} gasFee={GasFee} monitorState={State} refundId={RefundId} correlationId={CorrelationId}",
            latePayment.TxHash, received, decision.NetRefund, decision.GasFee, paymentAddress.MonitoringStatus, refundRow.Id, correlationId);
        return AmountValidationOutcome.LatePaymentRefundQueued;
    }

    private async Task<AmountValidationOutcome> HandleUnderpaymentAsync(
        BlockchainTransaction confirmedPayment,
        PaymentAddress paymentAddress,
        Transaction transaction,
        RefundFeeSource fee,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var earlier = await ReadEarlierRefundsAsync(confirmedPayment, cancellationToken);
        if (await SettleFromEarlierRefundsAsync(confirmedPayment, earlier, correlationId, cancellationToken))
            return AmountValidationOutcome.Underpaid;

        var received = confirmedPayment.Amount;
        var expected = paymentAddress.ExpectedAmount;

        var refundTo = await RequireRefundTargetAsync(transaction, confirmedPayment, received, correlationId, cancellationToken);
        if (refundTo is null) return AmountValidationOutcome.RefundAddressMissing;

        if (await ResolveFeeAsync(fee, paymentAddress, refundTo, confirmedPayment, cancellationToken) is not { } gasFee)
            return AmountValidationOutcome.RefundFeeRequired;

        var decision = await _refundDecision.ResolveBuyerRefundAsync(paymentAddress.Network, received, gasFee, cancellationToken);
        if (decision.Outcome == RefundOutcome.Block)
        {
            await _refundBlockedAlert.RaiseAsync(transaction.Id, decision, cancellationToken);
            confirmedPayment.PaymentOutcome = PaymentOutcome.REFUND_BLOCKED;
            _logger.LogWarning(
                "Underpayment refund blocked — txHash={TxHash} expected={Expected} received={Received} reason={Reason} correlationId={CorrelationId}",
                confirmedPayment.TxHash, expected, received, decision.Reason, correlationId);
            return AmountValidationOutcome.Underpaid;
        }

        if (transaction.BuyerId is null)
        {
            _logger.LogWarning(
                "Underpayment refund skipped — transaction {TransactionId} has no buyer (impossible at this state). correlationId={CorrelationId}",
                transaction.Id, correlationId);
            return AmountValidationOutcome.MissingNavigation;
        }

        var refundRow = QueueRefundIntent(
            transaction.Id,
            paymentAddress.Network,
            BlockchainTransactionType.INCORRECT_AMOUNT_REFUND,
            refundTo,
            decision,
            paymentAddress.ExpectedToken,
            confirmedPayment.Id);
        confirmedPayment.PaymentOutcome = PaymentOutcome.REFUND_QUEUED;

        await _outbox.PublishAsync(
            new BuyerPaymentInsufficientEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                BuyerId: transaction.BuyerId.Value,
                RefundTransactionId: refundRow.Id,
                ExpectedAmount: expected,
                ReceivedAmount: received,
                Stablecoin: paymentAddress.ExpectedToken,
                SourceAddress: confirmedPayment.FromAddress,
                TxHash: confirmedPayment.TxHash ?? string.Empty,
                OccurredAt: _clock.GetUtcNow().UtcDateTime,
                RefundAddress: refundTo,
                RefundAmount: decision.NetRefund,
                GasFee: decision.GasFee),
            cancellationToken);

        _logger.LogInformation(
            "Underpayment refund queued — txHash={TxHash} expected={Expected} received={Received} net={Net} gasFee={GasFee} refundId={RefundId} correlationId={CorrelationId}",
            confirmedPayment.TxHash, expected, received, decision.NetRefund, decision.GasFee, refundRow.Id, correlationId);
        return AmountValidationOutcome.Underpaid;
    }

    private async Task<AmountValidationOutcome> HandleOverpaymentAsync(
        BlockchainTransaction confirmedPayment,
        PaymentAddress paymentAddress,
        Transaction transaction,
        RefundFeeSource fee,
        List<string> endedJobs,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var received = confirmedPayment.Amount;
        var expected = paymentAddress.ExpectedAmount;
        var excess = received - expected;

        // T176 — the excess of a payment that arrived during a hold was refunded
        // on the spot before this task; it is not refunded again.
        var earlier = await ReadEarlierRefundsAsync(confirmedPayment, cancellationToken);
        var excessAlreadyRefunded = earlier.Types.Contains(BlockchainTransactionType.EXCESS_REFUND);
        var refundsExcess = !excessAlreadyRefunded && !earlier.HasUnlinked;

        // Asked before the transition: a missing estimate must leave nothing behind.
        decimal? excessFee = null;
        if (refundsExcess && !string.IsNullOrWhiteSpace(transaction.BuyerRefundAddress))
        {
            excessFee = await ResolveFeeAsync(
                fee, paymentAddress, transaction.BuyerRefundAddress, confirmedPayment, cancellationToken);
            if (excessFee is null) return AmountValidationOutcome.RefundFeeRequired;
        }

        // Advance the state machine BEFORE deciding refund — the platform has the
        // expected amount so the buyer has paid in full from the contract's view.
        // Refused: nothing is refunded either and the row stays undecided (T176).
        if (!await AdvanceStateMachineAsync(transaction, confirmedPayment, endedJobs, correlationId, cancellationToken))
            return AmountValidationOutcome.StateMachineRejected;
        confirmedPayment.PaymentOutcome = PaymentOutcome.ACCEPTED;

        if (excessAlreadyRefunded) return AmountValidationOutcome.AcceptedWithExcessRefund;
        if (!refundsExcess)
        {
            await RaiseRefundSourceUnknownAsync(confirmedPayment, excess, correlationId, cancellationToken);
            return AmountValidationOutcome.AcceptedWithExcessRefund;
        }

        var refundTo = await RequireRefundTargetAsync(transaction, confirmedPayment, excess, correlationId, cancellationToken);
        if (refundTo is null) return AmountValidationOutcome.AcceptedWithExcessRefund;
        // RequireRefundTargetAsync just established the address the fee was asked for.
        var gasFee = excessFee!.Value;

        var decision = await _refundDecision.ResolveOverpaymentRefundAsync(paymentAddress.Network, expected, received, gasFee, cancellationToken);
        if (decision.Outcome == RefundOutcome.Block)
        {
            await _refundBlockedAlert.RaiseAsync(transaction.Id, decision, cancellationToken);
            _logger.LogWarning(
                "Overpayment refund blocked — txHash={TxHash} expected={Expected} received={Received} reason={Reason} correlationId={CorrelationId}",
                confirmedPayment.TxHash, expected, received, decision.Reason, correlationId);
            return AmountValidationOutcome.AcceptedWithExcessRefund;
        }

        if (transaction.BuyerId is null)
        {
            _logger.LogWarning(
                "Overpayment refund skipped — transaction {TransactionId} has no buyer. correlationId={CorrelationId}",
                transaction.Id, correlationId);
            return AmountValidationOutcome.AcceptedWithExcessRefund;
        }

        var refundRow = QueueRefundIntent(
            transaction.Id,
            paymentAddress.Network,
            BlockchainTransactionType.EXCESS_REFUND,
            refundTo,
            decision,
            paymentAddress.ExpectedToken,
            confirmedPayment.Id);

        await _outbox.PublishAsync(
            new BuyerPaymentExcessRefundedEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                BuyerId: transaction.BuyerId.Value,
                RefundTransactionId: refundRow.Id,
                ExpectedAmount: expected,
                ReceivedAmount: received,
                ExcessAmount: excess,
                Stablecoin: paymentAddress.ExpectedToken,
                SourceAddress: confirmedPayment.FromAddress,
                TxHash: confirmedPayment.TxHash ?? string.Empty,
                IsMultiPayment: false,
                OccurredAt: _clock.GetUtcNow().UtcDateTime,
                RefundAddress: refundTo,
                RefundAmount: decision.NetRefund,
                GasFee: decision.GasFee),
            cancellationToken);

        _logger.LogInformation(
            "Overpayment refund queued — txHash={TxHash} expected={Expected} received={Received} excess={Excess} net={Net} gasFee={GasFee} refundId={RefundId} correlationId={CorrelationId}",
            confirmedPayment.TxHash, expected, received, excess, decision.NetRefund, decision.GasFee, refundRow.Id, correlationId);
        return AmountValidationOutcome.AcceptedWithExcessRefund;
    }

    private async Task<AmountValidationOutcome> HandleMultiPaymentAsync(
        BlockchainTransaction confirmedPayment,
        PaymentAddress paymentAddress,
        Transaction transaction,
        RefundFeeSource fee,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var earlier = await ReadEarlierRefundsAsync(confirmedPayment, cancellationToken);
        if (await SettleFromEarlierRefundsAsync(confirmedPayment, earlier, correlationId, cancellationToken))
            return AmountValidationOutcome.MultiPaymentRefunded;
        // Its excess already went back as an EXCESS_REFUND and one payment has at
        // most one refund of a type; the rest goes back as a late payment.
        if (earlier.Types.Contains(BlockchainTransactionType.EXCESS_REFUND))
            return await ValidateLatePaymentAsync(confirmedPayment, fee, correlationId, cancellationToken);

        var received = confirmedPayment.Amount;

        var refundTo = await RequireRefundTargetAsync(transaction, confirmedPayment, received, correlationId, cancellationToken);
        if (refundTo is null) return AmountValidationOutcome.RefundAddressMissing;

        if (await ResolveFeeAsync(fee, paymentAddress, refundTo, confirmedPayment, cancellationToken) is not { } gasFee)
            return AmountValidationOutcome.RefundFeeRequired;

        // 02 §4.4 — payments arriving after the transaction left SELLER_CONFIRMED
        // are refunded whole minus the refund's own network fee (T159a, owner
        // decision 2026-10-20 — the state machine never advances; multi-payment
        // is otherwise identical to underpayment from the refund-decision view).
        var decision = await _refundDecision.ResolveBuyerRefundAsync(paymentAddress.Network, received, gasFee, cancellationToken);
        if (decision.Outcome == RefundOutcome.Block)
        {
            await _refundBlockedAlert.RaiseAsync(transaction.Id, decision, cancellationToken);
            confirmedPayment.PaymentOutcome = PaymentOutcome.REFUND_BLOCKED;
            _logger.LogWarning(
                "Multi-payment refund blocked — txHash={TxHash} received={Received} state={State} reason={Reason} correlationId={CorrelationId}",
                confirmedPayment.TxHash, received, transaction.Status, decision.Reason, correlationId);
            return AmountValidationOutcome.MultiPaymentRefunded;
        }

        if (transaction.BuyerId is null)
        {
            _logger.LogWarning(
                "Multi-payment refund skipped — transaction {TransactionId} has no buyer. correlationId={CorrelationId}",
                transaction.Id, correlationId);
            return AmountValidationOutcome.MissingNavigation;
        }

        var refundRow = QueueRefundIntent(
            transaction.Id,
            paymentAddress.Network,
            BlockchainTransactionType.EXCESS_REFUND,
            refundTo,
            decision,
            paymentAddress.ExpectedToken,
            confirmedPayment.Id);

        confirmedPayment.PaymentOutcome = PaymentOutcome.REFUND_QUEUED;

        await _outbox.PublishAsync(
            new BuyerPaymentExcessRefundedEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                BuyerId: transaction.BuyerId.Value,
                RefundTransactionId: refundRow.Id,
                ExpectedAmount: paymentAddress.ExpectedAmount,
                ReceivedAmount: received,
                ExcessAmount: received,
                Stablecoin: paymentAddress.ExpectedToken,
                SourceAddress: confirmedPayment.FromAddress,
                TxHash: confirmedPayment.TxHash ?? string.Empty,
                IsMultiPayment: true,
                OccurredAt: _clock.GetUtcNow().UtcDateTime,
                RefundAddress: refundTo,
                RefundAmount: decision.NetRefund,
                GasFee: decision.GasFee),
            cancellationToken);

        _logger.LogInformation(
            "Multi-payment refund queued — txHash={TxHash} received={Received} net={Net} gasFee={GasFee} state={State} refundId={RefundId} correlationId={CorrelationId}",
            confirmedPayment.TxHash, received, decision.NetRefund, decision.GasFee, transaction.Status, refundRow.Id, correlationId);
        return AmountValidationOutcome.MultiPaymentRefunded;
    }

    /// <summary>
    /// T176 — no buyer payment is accepted or refunded while an admin holds the
    /// transaction (05 §12.7); the row keeps no result and is decided when the
    /// hold ends. A wrong token is not the transaction's payment and does not
    /// come through here.
    /// </summary>
    private bool IsHeld(Transaction transaction, BlockchainTransaction payment, string correlationId)
    {
        if (!transaction.IsOnHold) return false;
        _logger.LogWarning(
            "Payment {PaymentId} txHash={TxHash} not decided — transaction {TransactionId} ({Status}) is on hold. correlationId={CorrelationId}",
            payment.Id, payment.TxHash, transaction.Id, transaction.Status, correlationId);
        return true;
    }

    /// <summary>The buyer-payment refunds this transaction already has, seen from one payment.</summary>
    /// <param name="Types">Refund types already opened for this payment.</param>
    /// <param name="Unrefunded">What of this payment was not refunded yet (refund base = <c>Amount</c> + <c>GasFee</c>).</param>
    /// <param name="HasUnlinked">
    /// The transaction has a refund whose payment is not known (a row from
    /// before T176 the migration could not tie to one payment).
    /// </param>
    private sealed record EarlierRefunds(
        IReadOnlySet<BlockchainTransactionType> Types, decimal Unrefunded, bool HasUnlinked);

    private async Task<EarlierRefunds> ReadEarlierRefundsAsync(
        BlockchainTransaction payment, CancellationToken cancellationToken)
    {
        var refunds = await _db.Set<BlockchainTransaction>().AsNoTracking()
            .Where(b => b.TransactionId == payment.TransactionId)
            .Where(RefundSources.IsBuyerPaymentRefund)
            .Select(b => new { b.Type, b.Amount, b.GasFee, b.RefundSourcePaymentId })
            .ToListAsync(cancellationToken);
        var own = refunds.Where(r => r.RefundSourcePaymentId == payment.Id).ToList();
        return new EarlierRefunds(
            own.Select(r => r.Type).ToHashSet(),
            payment.Amount - own.Sum(r => r.Amount + (r.GasFee ?? 0m)),
            refunds.Any(r => r.RefundSourcePaymentId is null));
    }

    /// <summary>
    /// Closes the payment without opening a refund when it is already refunded,
    /// or when an older refund of the transaction may be its refund. True: decided.
    /// </summary>
    private async Task<bool> SettleFromEarlierRefundsAsync(
        BlockchainTransaction payment, EarlierRefunds earlier, string correlationId, CancellationToken cancellationToken)
    {
        if (earlier.Types.Count > 0 && earlier.Unrefunded <= 0m)
        {
            payment.PaymentOutcome = PaymentOutcome.REFUND_QUEUED;
            return true;
        }

        if (!earlier.HasUnlinked) return false;

        await RaiseRefundSourceUnknownAsync(payment, earlier.Unrefunded, correlationId, cancellationToken);
        payment.PaymentOutcome = PaymentOutcome.REFUND_BLOCKED;
        return true;
    }

    private async Task RaiseRefundSourceUnknownAsync(
        BlockchainTransaction payment, decimal amount, string correlationId, CancellationToken cancellationToken)
    {
        _logger.LogError(
            "Refund of payment {PaymentId} amount={Amount} not queued — transaction {TransactionId} has an older refund whose payment is not known; admin alerted. correlationId={CorrelationId}",
            payment.Id, amount, payment.TransactionId, correlationId);
        await _refundBlockedAlert.RaiseAsync(
            payment.TransactionId, RefundSources.UnknownSource(amount), cancellationToken);
    }

    /// <summary>The refund's network fee, or null when it had to be prepared before the lock and was not.</summary>
    private async Task<decimal?> ResolveFeeAsync(
        RefundFeeSource fee,
        PaymentAddress paymentAddress,
        string refundAddress,
        BlockchainTransaction incoming,
        CancellationToken cancellationToken) =>
        fee.EstimateNow
            ? await ResolveRefundGasFeeAsync(
                paymentAddress, refundAddress, incoming, paymentAddress.ExpectedToken, cancellationToken)
            : fee.Prepared;

    private async Task<bool> AdvanceStateMachineAsync(
        Transaction transaction,
        BlockchainTransaction confirmedPayment,
        List<string> endedJobs,
        string correlationId,
        CancellationToken cancellationToken)
    {
        // 09 §9.2 — caller-side state machine: instantiate without expected
        // RowVersion (single-write contract; the outer handler owns the unit
        // of work and EF Core's optimistic concurrency token still kicks in at
        // SaveChanges time).
        var machine = new TransactionStateMachine(transaction);

        if (!machine.CanFire(TransactionTrigger.ConfirmPayment))
        {
            _logger.LogWarning(
                "ConfirmPayment fire skipped — transaction {TransactionId} state {State} (onHold={OnHold}) does not permit the trigger. correlationId={CorrelationId}",
                transaction.Id, transaction.Status, transaction.IsOnHold, correlationId);
            return false;
        }

        // WP16, T232 (⚠ PARA) — the payment window ends, and so do its timeout and
        // warning jobs. Their ids are taken before the trigger: leaving
        // SELLER_CONFIRMED clears the warning job's id, and that job then stayed and
        // warned the seller hours too early, in place of the warning that was due.
        // Only the ids are taken here. The jobs are deleted by whoever commits this
        // payment, after the commit (PaymentOutcomeProcessor): a payment that is not
        // written leaves its window guarded.
        var jobIds = await _timeoutScheduling.DetachTimeoutJobsAsync(transaction.Id, cancellationToken);

        var previousStatus = transaction.Status;
        try
        {
            machine.Fire(TransactionTrigger.ConfirmPayment);
        }
        catch (DomainException ex)
        {
            _logger.LogWarning(ex,
                "ConfirmPayment fire rejected — transaction {TransactionId} state {State}. correlationId={CorrelationId}",
                transaction.Id, transaction.Status, correlationId);
            return false;
        }

        endedJobs.AddRange(jobIds);

        // WP15 — audit-trail row (06 §3.6). Payment confirmation is a SYSTEM
        // transition (driven by the on-chain finality webhook).
        TransactionHistoryRecorder.Record(
            _db, transaction, previousStatus, TransactionTrigger.ConfirmPayment,
            ActorType.SYSTEM, SeedConstants.SystemUserId, _clock.GetUtcNow().UtcDateTime);

        // T124 — the seller's delivery window opens here and nowhere else
        // (02 §3.1 "adım 6–7"): PAYMENT_RECEIVED is the only state that can
        // precede a delivery, and this is its only entry point. Until now the
        // column had readers on every side (scanner, freeze/resume, restart
        // recovery, the detail/list countdown blocks) and no writer at all, so
        // the phase that carries the whole non-delivery risk had no time bound.
        // Armed inside the same unit of work as the transition: a rollback that
        // discards PAYMENT_RECEIVED must not leave a delivery deadline behind.
        var deliveryDeadline = await _timeoutScheduling.ArmDeliveryDeadlineAsync(
            transaction.Id, cancellationToken);

        // PaymentReceivedEvent — T44 K2 wiring: the seller's PAYMENT_RECEIVED
        // inbox notification and the PaymentConfirmed realtime push consume
        // this event; the surrounding SaveChanges commits both the state
        // transition and the outbox row in a single transaction. The push goes
        // to the transaction group, not to one party — SignalRTransaction-
        // RealtimePublisher sends by TransactionId, so whoever joined the room
        // receives it.
        await _outbox.PublishAsync(
            new PaymentReceivedEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                Amount: confirmedPayment.Amount,
                Stablecoin: confirmedPayment.Token,
                TxHash: confirmedPayment.TxHash ?? string.Empty,
                OccurredAt: _clock.GetUtcNow().UtcDateTime,
                Network: confirmedPayment.Network,
                ConfirmationCount: confirmedPayment.ConfirmationCount),
            cancellationToken);

        // T140 — the generic status-changed event. This is the producer
        // HappyPathMilestoneNotificationConsumer's PAYMENT_RECEIVED leg has
        // been waiting for since v3.0: it raises the seller's
        // DELIVERY_EXPECTED notification (03 §3.5 step 2, "the money is in
        // escrow, send the item directly to the buyer"), and it feeds the WP9
        // realtime relay for this transition.
        //
        // Until T140 no such producer existed, so the consumer leg was
        // unreachable dead code and the seller was never told to deliver —
        // while ArmDeliveryDeadlineAsync above started counting down against
        // them, ending in a 03 §4.4 cancellation with the fault recorded
        // against the seller (06 §3.1). In P2P this notification is the ONLY
        // prompt for the one action the flow waits on; the platform is not a
        // party to the trade and nothing else nudges the seller.
        //
        // The two events are complementary, not duplicates: PaymentReceived
        // carries the money facts (amount/token/txHash) and this one carries
        // the status pair verbatim. Their consumers are disjoint — see the
        // remarks on TransactionStatusChangedEvent for the push ownership.
        //
        // Published here rather than after the caller's SaveChanges so a
        // confirmation that rolls back cannot leave a notification behind
        // (09 §13.3); IOutboxService only adds the row to the change tracker,
        // so the transition and both outbox rows land in one transaction.
        // Both early returns above (guard-rejected and DomainException) exit
        // before this point, so a fire that never happened publishes nothing.
        await _outbox.PublishAsync(
            new TransactionStatusChangedEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                FromStatus: previousStatus,
                ToStatus: transaction.Status,
                OccurredAt: _clock.GetUtcNow().UtcDateTime),
            cancellationToken);

        _logger.LogInformation(
            "ConfirmPayment fired — transaction {TransactionId} → PAYMENT_RECEIVED, txHash={TxHash} deliveryDeadline={DeliveryDeadline} correlationId={CorrelationId}",
            transaction.Id, confirmedPayment.TxHash, deliveryDeadline, correlationId);
        return true;
    }

    private BlockchainTransaction QueueRefundIntent(
        Guid transactionId,
        BlockchainNetwork network,
        BlockchainTransactionType type,
        string refundAddress,
        RefundDecision decision,
        StablecoinType token,
        Guid sourcePaymentId,
        string? actualTokenAddress = null)
    {
        // T159a — owner decision 2026-10-20 (⚠ PARA; 02 §4.7, 05 §3.3, 08 §3.4):
        // every rejected-payment refund — underpayment, the excess of an
        // overpayment, a multi-payment transfer, a wrong token, a late payment
        // — is sent NET of its own network fee, on both networks. The row
        // carries exactly what the buyer receives (decision.NetRefund =
        // refunded base − gas) and snapshots the deducted fee on GasFee, the
        // same shape as BUYER_REFUND (PaymentRefundToBuyerConsumer), so the
        // 07 §7.5 / admin breakdown reconstructs originalAmount = Amount +
        // GasFee. The fee is the per-network runtime estimate of this very
        // transfer (deposit → refund address, the token that will be
        // broadcast; ChargedGasFeeResolver: TRON T149 / Ethereum T154+T159a,
        // fallback setting when unavailable). The caller has already applied
        // the minimum-refund rule to the same decision: a net below
        // gas × min_refund_threshold_ratio (or negative) never reaches here —
        // no row, admin alert, the money waits on the deposit. Before T159a
        // these rows were written gross and no layer deducted anything (the
        // sidecars broadcast the backend's amount verbatim), so the platform
        // paid every rejected payment's refund gas.
        if (decision.Outcome != RefundOutcome.Refund)
        {
            throw new InvalidOperationException(
                $"QueueRefundIntent called with a blocked refund decision ({decision.Reason}).");
        }

        // 06 §3.8 type-dependent CHECK constraints — outbound transfers
        // (BUYER_REFUND / EXCESS_REFUND / WRONG_TOKEN_REFUND / INCORRECT_AMOUNT_REFUND /
        // LATE_PAYMENT_REFUND) MUST carry PaymentAddressId NULL.
        //
        // The destination is the buyer's refund address on the transaction's
        // network, fixed at acceptance (11 §F8 K9, 08 §3.4 "Refund politikası")
        // — never the incoming row's FromAddress. K9 reversed T110-K1 ("a
        // rejected payment returns to where it came from"): most buyers will
        // pay straight from a Turkish exchange, whose sending address is a
        // shared hot wallet where a returned refund is lost or needs a support
        // ticket. The refund address is one the buyer entered, that passed the
        // network's format and sanctions checks and the 02 §12.3 change
        // protection. The incoming FromAddress stays on the incoming row and in
        // the events' SourceAddress, as evidence only.
        var refund = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            // Same-network rule (11 §F8 K3, T148): the refund leaves on the
            // network the money arrived on — the deposit's network.
            Network = network,
            PaymentAddressId = null,
            Type = type,
            TxHash = null,
            FromAddress = string.Empty, // Deposit address set at dispatch (OutgoingTransferDispatchJob).
            ToAddress = refundAddress,
            Amount = decision.NetRefund,       // Net: refunded base − gas (T159a).
            Token = token,
            ActualTokenAddress = actualTokenAddress,
            // T176 — the incoming row this refund returns; one refund of a type
            // per incoming row (unique index).
            RefundSourcePaymentId = sourcePaymentId,
            GasFee = decision.GasFee,          // Snapshot of the deducted estimate (07 §7.5 reconstruction).
            Status = BlockchainTransactionStatus.PENDING,
            BlockNumber = null,
            ConfirmationCount = 0,
            RetryCount = 0,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };

        _db.Set<BlockchainTransaction>().Add(refund);
        return refund;
    }

    // Every refund this service queues is broadcast FROM the deposit address
    // TO the buyer's refund address (K9), so those two ends plus the received
    // amount describe the exact transfer the estimate must price. The token is the third half of that description and the caller
    // passes it explicitly: it must be the token the dispatcher will BROADCAST,
    // which is not the expected stablecoin for the wrong-token family
    // (OutgoingTransferDispatchJob resolves ActualTokenAddress). An earlier
    // revision hard-wired the expected token here as "close enough"; it was
    // not — the estimate simulated a transfer of a token the deposit address
    // does not hold, and the two contracts differ in both energy use and
    // consume_user_resource_percent (who pays). A resolver fallback yields the
    // static refund setting, i.e. the pre-round charge.
    private async Task<decimal> ResolveRefundGasFeeAsync(
        PaymentAddress paymentAddress,
        string refundAddress,
        BlockchainTransaction incoming,
        StablecoinType broadcastToken,
        CancellationToken cancellationToken) =>
        (await _chargedGasFee.ResolveRefundFeeAsync(
            paymentAddress.Network,
            paymentAddress.Address,
            refundAddress,
            incoming.Amount,
            broadcastToken,
            cancellationToken)).FeeUsdt;

    /// <summary>
    /// K9 (11 §F8) — the single refund target of a rejected payment: the
    /// buyer's refund address fixed at acceptance on the transaction's network.
    /// </summary>
    /// <remarks>
    /// A deposit address is only shown from SELLER_CONFIRMED on, i.e. after
    /// acceptance fixed the address (06 §3.5 status matrix), so a missing one
    /// is unreachable in the normal flow. It is not filled in from the incoming
    /// <c>FromAddress</c> — that is exactly the fallback K9 removed. Fail
    /// closed instead: no refund row, an admin alert through the same
    /// REFUND_BLOCKED channel as a sub-threshold refund, and the money stays
    /// on the deposit for a manual decision.
    /// </remarks>
    private async Task<string?> RequireRefundTargetAsync(
        Transaction transaction,
        BlockchainTransaction incoming,
        decimal amount,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(transaction.BuyerRefundAddress))
            return transaction.BuyerRefundAddress;

        _logger.LogError(
            "Refund of {Type} txHash={TxHash} amount={Amount} not queued — transaction {TransactionId} ({Status}) has no buyer refund address; admin alerted (K9). correlationId={CorrelationId}",
            incoming.Type, incoming.TxHash, amount, transaction.Id, transaction.Status, correlationId);

        // An accepted payment stays accepted; only its excess cannot go back.
        if (incoming.Type == BlockchainTransactionType.BUYER_PAYMENT)
            incoming.PaymentOutcome ??= PaymentOutcome.REFUND_BLOCKED;

        await _refundBlockedAlert.RaiseAsync(
            transaction.Id,
            new RefundDecision(
                RefundOutcome.Block,
                NetRefund: 0m,
                Threshold: 0m,
                GasFee: 0m,
                TotalPaid: amount,
                Reason: RefundBlockedReason.RefundAddressMissing),
            cancellationToken);
        return null;
    }

    private Task<PaymentAddress?> LoadPaymentAddressAsync(Guid? id, CancellationToken cancellationToken) =>
        id is null
            ? Task.FromResult<PaymentAddress?>(null)
            // Find: the row the payment step already loaded is used as is, so nothing
            // is read from PaymentAddresses under the transaction row's lock.
            : _db.Set<PaymentAddress>().FindAsync([id.Value], cancellationToken).AsTask();

    // Allowlist resolution mirrors the sidecar's classifyToken (T71 — 08 §3.4),
    // including the network the deployment actually watches: resolving against
    // the mainnet constants on a testnet made every real deposit look like an
    // unknown token. See StablecoinContractOptions.
    private StablecoinType? ResolveStablecoinByContract(BlockchainNetwork network, string? contractAddress) =>
        _contracts.ResolveByContract(network, contractAddress);
}

/// <summary>
/// <b>Mainnet</b> TRC-20 stablecoin contract addresses (08 §3.3) — the
/// defaults behind
/// <see cref="Skinora.Transactions.Application.PaymentAddresses.StablecoinContractOptions"/>.
/// </summary>
/// <remarks>
/// <para>
/// Resolve contracts through <c>StablecoinContractOptions</c>, not through
/// these constants: a deployment pointed at a testnet overrides them, and
/// reading them directly reintroduces the mainnet/testnet split that routed
/// real deposits to auto-refund. They remain public because they are the
/// mainnet source of truth and the fallback the options class applies when no
/// address is configured.
/// </para>
/// <para>
/// If the sidecar config diverges from the resolved address the validator path
/// degrades safely — unknown contract addresses resolve to <c>null</c> and are
/// treated as spam rather than crashing, and the row's
/// <c>ActualTokenAddress</c> already carries the raw contract for downstream
/// investigation.
/// </para>
/// </remarks>
public static class KnownStablecoinContracts
{
    public const string Usdt = "TR7NHqjeKQxGTCi8q8ZY4pL8otSzgjLj6t";
    public const string Usdc = "TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8";

    /// <summary>
    /// Resolve the canonical TRC-20 contract address for a backend
    /// stablecoin enum value (T75 dispatcher uses this to satisfy the
    /// sidecar's <c>expectedContract</c> field). Sidecar's own allowlist
    /// is the source of truth; this is a backend mirror for cases where
    /// the sidecar is not in the call chain.
    /// </summary>
    public static string ResolveContractAddress(StablecoinType token) => token switch
    {
        StablecoinType.USDT => Usdt,
        StablecoinType.USDC => Usdc,
        _ => throw new ArgumentOutOfRangeException(nameof(token), token, "Unsupported stablecoin."),
    };

    /// <summary>
    /// Ethereum mainnet USDT (Tether, 6 decimals — 08 §3.7.1), canonical
    /// lowercase form (06 §1.4).
    /// </summary>
    public const string EthereumUsdt = "0xdac17f958d2ee523a2206206994597c13d831ec7";

    /// <summary>
    /// Ethereum mainnet USDC (Circle, 6 decimals) — the only other token on the
    /// Ethereum wrong-token refund allowlist (08 §3.7.4), canonical lowercase.
    /// </summary>
    public const string EthereumUsdc = "0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb48";

    /// <summary>
    /// Mainnet contract of <paramref name="token"/> on <paramref name="network"/>
    /// (T148). TRON's answer is <see cref="ResolveContractAddress(StablecoinType)"/>.
    /// </summary>
    public static string ResolveContractAddress(BlockchainNetwork network, StablecoinType token) =>
        (network, token) switch
        {
            (BlockchainNetwork.TRON, _) => ResolveContractAddress(token),
            (BlockchainNetwork.ETHEREUM, StablecoinType.USDT) => EthereumUsdt,
            (BlockchainNetwork.ETHEREUM, StablecoinType.USDC) => EthereumUsdc,
            _ => throw new ArgumentOutOfRangeException(
                nameof(token), token, $"Unsupported stablecoin on {network}."),
        };
}
