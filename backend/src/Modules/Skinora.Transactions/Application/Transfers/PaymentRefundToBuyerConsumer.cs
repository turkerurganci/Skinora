using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Blockchain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Domain.Calculations;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>
/// WP2 refund leg — MediatR notification handler that consumes
/// <see cref="PaymentRefundToBuyerRequestedEvent"/> (published by the terminal
/// unwind paths: delivery timeout, admin-cancel AD19,
/// emergency-hold-release-cancel AD19c, buyer-favour dispute resolution AD29,
/// and settlement reversal per 02 §4.5.1) and queues a PENDING
/// <c>BUYER_REFUND</c> <see cref="BlockchainTransaction"/> row. The existing
/// <see cref="OutgoingTransferDispatchJob"/> broadcasts the row and
/// <see cref="OutgoingTransferConfirmationJob"/> drives it to CONFIRMED; no
/// transaction-state transition is needed because the transaction is already in
/// a terminal state at publish time — <c>CANCELLED_*</c> on the cancel paths,
/// <c>REFUNDED</c> on the dispute-resolution and settlement-reversal paths — and
/// the confirmation job announces only SELLER_PAYOUT.
/// </summary>
/// <remarks>
/// <para>
/// Refund amount (02 §4.6 / §4.7): the buyer receives <c>Price + Commission −
/// gas fee</c>, i.e. <c>TotalAmount − refundGasFeeEstimate</c> — the buyer
/// bears the on-chain gas, the platform's cost is zero. T149: on TRON
/// <c>TotalAmount</c> also carries the network fee line, returned in full
/// unless the deposit has already been swept
/// (<c>FinancialCalculator.CalculateRefundableTotal</c>). The gas estimate is
/// snapshotted onto <see cref="BlockchainTransaction.GasFee"/> so the 07 §7.5
/// refund breakdown is reconstructable from stored data (originalAmount =
/// Amount + GasFee). When <see cref="IRefundDecisionService"/> blocks the
/// refund (negative net, or below the dust threshold) no row is queued and a
/// <see cref="RefundBlockedAdminAlertEvent"/> is raised instead — identical to
/// the webhook refund paths in <c>AmountValidationService</c>.
/// </para>
/// <para>
/// Idempotency is layered (WP1 F1 money-safety pattern), because the outbox is
/// at-least-once and <see cref="BlockchainTransaction"/> carries no concurrency
/// token: (1) an <c>AnyAsync</c> existence guard short-circuits redelivery;
/// (2) the filtered unique index
/// <c>UQ_BlockchainTransactions_BuyerRefund_TransactionId</c> rejects a
/// concurrent second insert at the database; (3) a
/// <c>catch(DbUpdateException)</c> detaches the rejected row and re-queries —
/// swallowing as an idempotent no-op when the row now exists, re-throwing any
/// unrelated failure unchanged. At most one BUYER_REFUND row per transaction is
/// legitimate: every publish site is a terminal transition and a transaction is
/// unwound exactly once.
/// </para>
/// <para>
/// <b>A refusal is final for its event (⚠ PARA, 05 §5.1).</b> The three branches
/// that raise the "refund blocked" alarm leave no refund row to find, so they
/// write this consumer's <c>ProcessedEvents</c> mark in the same save as the
/// alarm (<see cref="SaveRefusalAsync"/>). Without it a redelivery — another
/// consumer of the event failed — would alarm again, or, the reason gone
/// meanwhile, open the refund an admin has just been told to settle by hand. A
/// new event of the same transaction is decided afresh.
/// </para>
/// <para>
/// <b>The buyer hears of an opened refund only (T227, ⚠ PARA).</b> The request
/// event may be refused, so the buyer's notification listens to
/// <see cref="PaymentRefundOpenedEvent"/>, published here in the save that
/// writes the refund row: one row, one event; no row, no event.
/// </para>
/// </remarks>
public sealed class PaymentRefundToBuyerConsumer
    : INotificationHandler<PaymentRefundToBuyerRequestedEvent>
{
    /// <summary>This consumer's name in <c>ProcessedEvents</c>; written for a refusal only.</summary>
    public const string ConsumerName = "transactions.payment-refund-to-buyer";

    private readonly AppDbContext _db;
    private readonly IChargedGasFeeResolver _chargedGasFee;
    private readonly IRefundDecisionService _refundDecision;
    private readonly IRefundBlockedAlertService _refundBlockedAlert;
    private readonly IOutboxService _outbox;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaymentRefundToBuyerConsumer> _logger;

    public PaymentRefundToBuyerConsumer(
        AppDbContext db,
        IChargedGasFeeResolver chargedGasFee,
        IRefundDecisionService refundDecision,
        IRefundBlockedAlertService refundBlockedAlert,
        IOutboxService outbox,
        TimeProvider clock,
        ILogger<PaymentRefundToBuyerConsumer> logger)
    {
        _db = db;
        _chargedGasFee = chargedGasFee;
        _refundDecision = refundDecision;
        _refundBlockedAlert = refundBlockedAlert;
        _outbox = outbox;
        _clock = clock;
        _logger = logger;
    }

    public Task Handle(
        PaymentRefundToBuyerRequestedEvent notification, CancellationToken cancellationToken) =>
        // P2P refunds the transaction's total with or without an accepted payment
        // row (05 §12.7). T181 adds the channel; a marketplace order passes true.
        HandleAsync(notification, requiresAcceptedPayment: false, cancellationToken);

    /// <summary>
    /// T176 (⚠ PARA) — <paramref name="requiresAcceptedPayment"/>: the channel's
    /// rule for a transaction with no <c>ACCEPTED</c> payment row, i.e. with no
    /// record that its money arrived. P2P (false) refunds as before; the
    /// marketplace (true) opens no refund. Either way
    /// <c>RefundWithoutAcceptedPaymentAdminNotificationConsumer</c>, the other
    /// consumer of the same event, raises the money alarm.
    /// </summary>
    public async Task HandleAsync(
        PaymentRefundToBuyerRequestedEvent notification,
        bool requiresAcceptedPayment,
        CancellationToken cancellationToken)
    {
        var alreadyRefused = await _db.ProcessedEvents
            .AsNoTracking()
            .AnyAsync(
                p => p.EventId == notification.EventId && p.ConsumerName == ConsumerName,
                cancellationToken);
        if (alreadyRefused)
        {
            _logger.LogInformation(
                "BuyerRefund: event {EventId} of transaction {TransactionId} was already refused and the admins alerted — skipped.",
                notification.EventId, notification.TransactionId);
            return;
        }

        var transaction = await _db.Set<Transaction>()
            .FirstOrDefaultAsync(t => t.Id == notification.TransactionId, cancellationToken);
        if (transaction is null)
        {
            _logger.LogWarning(
                "BuyerRefund: transaction {TransactionId} not found — cannot queue refund.",
                notification.TransactionId);
            return;
        }

        // Idempotency layer 1 — never queue a second BUYER_REFUND for the same
        // transaction. A redelivered event finds the row and no-ops.
        var alreadyQueued = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .AnyAsync(
                b => b.TransactionId == transaction.Id
                    && b.Type == BlockchainTransactionType.BUYER_REFUND,
                cancellationToken);
        if (alreadyQueued)
        {
            _logger.LogInformation(
                "BuyerRefund: transaction {TransactionId} already has a BUYER_REFUND row — idempotent skip.",
                transaction.Id);
            return;
        }

        // T172t (⚠ PARA) — never next to a payout that left or may have left.
        // The buyer-favour ruling already refuses that case; this is the second
        // layer for every other source of the event. The dispatcher checks once
        // more, under the transaction's lock, before the refund is sent.
        if ((await PayoutRefundExclusivity.ReadPayoutAsync(_db, transaction.Id, cancellationToken)).MayHaveLeft)
        {
            await _refundBlockedAlert.RaiseAsync(
                transaction.Id,
                new RefundDecision(
                    RefundOutcome.Block, NetRefund: 0m, Threshold: 0m, GasFee: 0m,
                    TotalPaid: transaction.TotalAmount, RefundBlockedReason.PayoutMayHaveLeft),
                cancellationToken);
            await SaveRefusalAsync(notification, cancellationToken);
            _logger.LogError(
                "BuyerRefund NOT queued — transaction {TransactionId}: the seller payout left or may have left; admins alerted.",
                transaction.Id);
            return;
        }

        // T176 (⚠ PARA) — an older refund that could not be tied to its payment:
        // what already went back is not known, so an operator decides.
        if (await RefundSources.HasUnknownSourceAsync(_db, transaction.Id, cancellationToken))
        {
            await _refundBlockedAlert.RaiseAsync(
                transaction.Id, RefundSources.UnknownSource(transaction.TotalAmount), cancellationToken);
            await SaveRefusalAsync(notification, cancellationToken);
            _logger.LogError(
                "BuyerRefund NOT queued — transaction {TransactionId} has an older refund whose payment is not known; admins alerted.",
                transaction.Id);
            return;
        }

        var acceptedPaymentId = await RefundSources.FindAcceptedPaymentAsync(
            _db, transaction.Id, cancellationToken);
        if (acceptedPaymentId is null && requiresAcceptedPayment)
        {
            // No mark here (⚠ PARA): nothing is written and nobody has been told
            // yet — the alarm is the event's last consumer's, which looks for the
            // payment itself. Marked, a payment accepted between two attempts
            // would get neither a refund nor an alarm.
            _logger.LogError(
                "BuyerRefund NOT queued — transaction {TransactionId} has no accepted payment row.",
                transaction.Id);
            return;
        }

        // Runtime pre-send estimate of the actual refund transfer (deposit →
        // buyer); the static refund setting only as fallback
        // (Prova-GasFeeChargedIsFixedGuess — owner decision 2026-09-02). The
        // deposit address is the refund's sender (RefundService broadcasts
        // deposit-sourced); without a PaymentAddress row there is no sender to
        // price and the resolver charges its refund fallback instead — a
        // hot-wallet estimate would price another account's resources.
        var deposit = await _db.Set<PaymentAddress>()
            .AsNoTracking()
            .Where(p => p.TransactionId == transaction.Id)
            .Select(p => new { p.Address, p.Network })
            .FirstOrDefaultAsync(cancellationToken);
        var depositAddress = deposit?.Address;

        // T148 — same-network rule (11 §F8 K3): the refund leaves on the
        // network the money arrived on. The deposit's network is that fact;
        // without a deposit row the transaction's own network (chosen at
        // acceptance, T147 — set on every accepted row by
        // CK_Transactions_Network_Accepted) stands in; the TRON fallback is
        // only a defensive read for rows that predate F8 (06 §1.4).
        var network = deposit?.Network ?? transaction.Network ?? BlockchainNetwork.TRON;

        // T149 (11 §F8 K8, 02 §4.6, 08 §3.1a) — what the refund returns before
        // its own gas: the whole TotalAmount (price + commission + the TRON
        // network fee line) while the deposit has not been swept — the line
        // paid for a sweep that never happened; once the sweep has run
        // (broadcast or confirmed) the line was spent on it and is not
        // returned (öneriyle kaydedildi — ⚠ PARA). Price and commission are
        // returned in full either way.
        var sweepHasRun = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .AnyAsync(
                b => b.TransactionId == transaction.Id
                    && b.Type == BlockchainTransactionType.SWEEP
                    && (b.Status == BlockchainTransactionStatus.CONFIRMED
                        || b.Status == BlockchainTransactionStatus.DETECTED
                        || (b.Status == BlockchainTransactionStatus.PENDING && b.TxHash != null)),
                cancellationToken);
        var refundable = FinancialCalculator.CalculateRefundableTotal(
            transaction.TotalAmount, transaction.NetworkFeeAmount, sweepHasRun);

        // T158 (f) — after the sweep (or while it is in flight) an Ethereum
        // refund leaves the hot wallet, so that is the sender priced; the
        // dispatcher asks RefundSourceResolver the same question when it sends.
        // T220 (⚠ PARA) — a TRON refund leaves the hot wallet then too, but its
        // fee, and so the buyer's amount, is still asked for the deposit
        // (PricesSweptRefundFromHotWallet).
        //
        // ⚠ PARA — the one case the two answers differ (T158 doğrulaması,
        // yönetici kararı): a refund queued while the sweep is in flight
        // (WaitForSweep) is priced HERE with the hot-wallet fee, and the row
        // waits. If that sweep then FAILS, the dispatcher sends from the
        // deposit instead — a fuel-sponsored send that costs more than the
        // hot-wallet one. The buyer still receives exactly this row's Amount;
        // the gas difference is absorbed by the platform (the fuel wallet pays
        // it). Deliberately not re-priced at dispatch: the dispatcher runs on
        // every attempt, so a re-price there would also rewrite the amount of
        // a row the service may already have signed (T152: one request id, one
        // signed transaction — a timed-out send stays PENDING), a money-amount
        // mutation on a possibly-attempted row. It happens only when a sweep
        // fails — a platform-side failure, rare — and the platform bears what
        // its own failure costs.
        var source = await RefundSourceResolver.ResolveAsync(
            _db, network, BlockchainTransactionType.BUYER_REFUND, transaction.Id, cancellationToken);
        var pricedFromDeposit = source == RefundSource.Deposit
            || !BlockchainNetworkPolicy.For(network).PricesSweptRefundFromHotWallet;
        var resolvedGasFee = pricedFromDeposit
            ? await _chargedGasFee.ResolveRefundFeeAsync(
                network,
                depositAddress,
                notification.BuyerRefundAddress,
                refundable,
                transaction.StablecoinType,
                cancellationToken)
            : await _chargedGasFee.ResolveHotWalletRefundFeeAsync(
                network,
                notification.BuyerRefundAddress,
                refundable,
                transaction.StablecoinType,
                cancellationToken);
        var gasFee = resolvedGasFee.FeeUsdt;

        // 02 §4.6 — buyer receives Price + Commission (+ the network fee line
        // before the sweep) − gas fee. ResolveBuyerRefundAsync applies the
        // negative / dust-threshold guard with the network's own multiplier
        // (09 §14.4, T149); a blocked decision raises an admin alert and queues
        // no row, mirroring the webhook refund paths (AmountValidationService).
        var decision = await _refundDecision.ResolveBuyerRefundAsync(
            network, refundable, gasFee, cancellationToken);
        if (decision.Outcome == RefundOutcome.Block)
        {
            // RaiseAsync only Adds the audit + outbox rows to the shared context
            // (mirrors OutboxService — caller commits), so own the SaveChanges.
            await _refundBlockedAlert.RaiseAsync(transaction.Id, decision, cancellationToken);
            await SaveRefusalAsync(notification, cancellationToken);
            _logger.LogWarning(
                "BuyerRefund blocked — transaction {TransactionId} refundable={Refundable} (total {TotalPaid}, network fee {NetworkFee}, swept {Swept}) gasFee={GasFee} reason={Reason}; admin alerted, no row queued.",
                transaction.Id, refundable, transaction.TotalAmount, transaction.NetworkFeeAmount, sweepHasRun, gasFee, decision.Reason);
            return;
        }

        var refundRow = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transaction.Id,
            Network = network,
            PaymentAddressId = null,           // CK_..._Type_Outbound: NULL for BUYER_REFUND.
            Type = BlockchainTransactionType.BUYER_REFUND,
            RefundSourcePaymentId = acceptedPaymentId,
            TxHash = null,
            FromAddress = string.Empty,        // Deposit or hot wallet, set at dispatch (OutgoingTransferDispatchJob).
            ToAddress = notification.BuyerRefundAddress,
            Amount = decision.NetRefund,       // Net (refundable − gasFee), 02 §4.6 / T149.
            Token = transaction.StablecoinType,
            ActualTokenAddress = null,         // CK_..._Type_Outbound: NULL for BUYER_REFUND.
            GasFee = gasFee,                   // Snapshot the estimate (07 §7.5 reconstruction).
            Status = BlockchainTransactionStatus.PENDING,
            BlockNumber = null,
            ConfirmationCount = 0,
            RetryCount = 0,
            NextAttemptAt = null,              // Eligible for dispatch immediately.
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };

        _db.Set<BlockchainTransaction>().Add(refundRow);

        // T227 — in the row's own save: the buyer is told once, and only when
        // there is a refund to tell about.
        var opened = new PaymentRefundOpenedEvent(
            Guid.NewGuid(),
            transaction.Id,
            notification.BuyerId,
            refundRow.ToAddress,
            refundRow.CreatedAt);
        await _outbox.PublishAsync(opened, cancellationToken);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Money-safety backstop (WP1 F1). A concurrent redelivery slipped
            // past the AnyAsync guard and inserted the BUYER_REFUND row first;
            // the filtered unique index rejected this one. Detach the rejected
            // row so the scope's DbContext stays clean, then confirm a
            // BUYER_REFUND row now exists before swallowing — any unrelated
            // failure re-throws unchanged. The opened event goes with its row:
            // left behind, the scope's next save would tell the buyer twice.
            _db.Entry(refundRow).State = EntityState.Detached;
            foreach (var staged in _db.ChangeTracker.Entries<OutboxMessage>()
                .Where(e => e.State == EntityState.Added && e.Entity.Id == opened.EventId)
                .ToList())
            {
                staged.State = EntityState.Detached;
            }

            var nowQueued = await _db.Set<BlockchainTransaction>()
                .AsNoTracking()
                .AnyAsync(
                    b => b.TransactionId == transaction.Id
                        && b.Type == BlockchainTransactionType.BUYER_REFUND,
                    cancellationToken);
            if (!nowQueued) throw;

            _logger.LogWarning(
                "BuyerRefund: concurrent insert race for transaction {TransactionId} — refund already queued by another delivery; skipping (idempotent).",
                transaction.Id);
            return;
        }

        _logger.LogInformation(
            "BuyerRefund queued — transaction {TransactionId} refund row {RowId} amount {Amount} {Token} (gasFee {GasFee}).",
            transaction.Id, refundRow.Id, decision.NetRefund, transaction.StablecoinType, gasFee);
    }

    /// <summary>
    /// Saves the alarm just raised and the mark that keeps it the only one, in one
    /// commit: both or neither. Of two dispatchers the second is rejected by
    /// <c>UX_ProcessedEvents_EventId_ConsumerName</c>, its alarm with it.
    /// </summary>
    /// <remarks>
    /// Written to the context directly rather than through
    /// <c>IProcessedEventStore</c>: the mark cannot be left out by a missing
    /// registration or a stand-in.
    /// </remarks>
    private async Task SaveRefusalAsync(
        PaymentRefundToBuyerRequestedEvent notification, CancellationToken cancellationToken)
    {
        _db.ProcessedEvents.Add(new ProcessedEvent
        {
            Id = Guid.NewGuid(),
            EventId = notification.EventId,
            ConsumerName = ConsumerName,
            ProcessedAt = _clock.GetUtcNow().UtcDateTime,
        });
        await _db.SaveChangesAsync(cancellationToken);
    }
}
