using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Blockchain;
using Skinora.Shared.Enums;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Webhooks;

/// <summary>
/// Default <see cref="IBlockchainWebhookHandler"/>. Each method owns a single
/// <see cref="AppDbContext"/> transaction so the BlockchainTransaction row
/// and the T72 amount validation side effects (state-machine flip, refund
/// intent row, outbox events) share the same SaveChanges
/// (mirrors <see cref="Skinora.Steam.Application.Webhooks.SteamWebhookHandler"/>).
///
/// <para>
/// Idempotency is enforced by the <c>UQ_BlockchainTransactions_Network_TxHash_EventIndex</c>
/// unique index (06 §3.8, §1.4; WP10 — 08 §3.4). Duplicate webhook deliveries
/// surface as <see cref="BlockchainWebhookResult.Idempotent"/> after a per-event
/// (Network, TxHash, EventIndex) row-existence lookup, which keeps the happy
/// path free of unique-violation exceptions. The network is the deposit
/// address's (<c>PaymentAddress.Network</c>, T145) — every row recorded here
/// inherits it (11 §F8 K3 same-network rule).
/// </para>
///
/// <para>
/// T72 wires <see cref="IAmountValidationService"/> into
/// <see cref="HandlePaymentConfirmedAsync"/> and
/// <see cref="HandleWrongTokenIncomingAsync"/>; T73 picks up the refund-intent
/// rows queued at <c>Status=PENDING</c> and performs the TRC-20 broadcast.
/// </para>
///
/// <para>
/// T176 (⚠ PARA) — a buyer payment is first recorded as <c>CONFIRMED</c> and
/// committed, then decided by <see cref="IPaymentOutcomeProcessor"/> in a
/// database transaction of its own. A crash between the two leaves a confirmed
/// row without a result; the service's retry of the webhook, the periodic scan,
/// a hold release, a timeout or a cancel decides it.
/// </para>
///
/// <para>
/// T181 (05 §12.2 row 15) — the block time the service reports is stored on
/// every incoming row (<c>BlockTime</c>). No P2P decision reads it.
/// </para>
///
/// <para>
/// T220 (⚠ PARA, 08 §3.4) — a TRON report says whether its event index is a
/// guess; <see cref="IncomingTransferRecorder"/> then decides which row it is.
/// Without that (Ethereum, an older TRON service) the index alone decides.
/// </para>
/// </summary>
public sealed class BlockchainWebhookHandler : IBlockchainWebhookHandler
{
    private readonly AppDbContext _db;
    private readonly IAmountValidationService _amountValidation;
    private readonly TimeProvider _clock;
    private readonly ILogger<BlockchainWebhookHandler> _logger;
    private readonly IPaymentOutcomeProcessor _paymentOutcomes;
    private readonly IncomingTransferRecorder _recorder;

    public BlockchainWebhookHandler(
        AppDbContext db,
        IAmountValidationService amountValidation,
        TimeProvider clock,
        ILogger<BlockchainWebhookHandler> logger,
        IAdminMoneyAlarmObserver? moneyAlarms = null)
    {
        _db = db;
        _amountValidation = amountValidation;
        // Same scope, same context: the step must see what this handler saved.
        _paymentOutcomes = new PaymentOutcomeProcessor(db, amountValidation, logger);
        _recorder = new IncomingTransferRecorder(db, moneyAlarms ?? NullAdminMoneyAlarmObserver.Instance, logger);
        _clock = clock;
        _logger = logger;
    }

    public async Task<BlockchainWebhookResult> HandlePaymentDetectedAsync(
        BlockchainWebhookEnvelope<PaymentDetectedData> envelope,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var data = envelope.Data;
        if (data is null || string.IsNullOrWhiteSpace(data.TxHash))
        {
            _logger.LogWarning(
                "PaymentDetected payload missing required fields. correlationId={CorrelationId}",
                correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (!TryReadTransfer(
                "PaymentDetected",
                new ReportedTransfer(
                    data.Amount, data.TxHash, data.EventIndex, data.FromAddress, data.ToAddress,
                    data.ContractAddress, StoresTokenAddress: false),
                correlationId, out var amount))
        {
            return BlockchainWebhookResult.Invalid;
        }

        if (!TryParseToken(data.TokenSymbol, out var token))
        {
            _logger.LogWarning(
                "PaymentDetected rejected — token={Token} unparseable. correlationId={CorrelationId}",
                data.TokenSymbol, correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (await RejectOnNetworkAsync(envelope, data.PaymentAddressId, "PaymentDetected", correlationId, cancellationToken) is { } rejected)
        {
            return rejected;
        }

        var hasIndexEvidence = HasIndexEvidence(envelope);
        if (!hasIndexEvidence && await ExistsByEventAsync(data.PaymentAddressId, data.TxHash, data.EventIndex, cancellationToken))
        {
            _logger.LogInformation(
                "PaymentDetected for {TxHash} already recorded — idempotent ack. correlationId={CorrelationId}",
                data.TxHash, correlationId);
            return BlockchainWebhookResult.Idempotent;
        }

        var paymentAddress = await LoadPaymentAddressAsync(data.PaymentAddressId, cancellationToken);
        if (paymentAddress is null)
        {
            _logger.LogWarning(
                "PaymentDetected references unknown PaymentAddress {PaymentAddressId} — dropping. correlationId={CorrelationId}",
                data.PaymentAddressId, correlationId);
            return BlockchainWebhookResult.Unknown;
        }

        var entity = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = paymentAddress.TransactionId,
            PaymentAddressId = paymentAddress.Id,
            Network = paymentAddress.Network,
            Type = BlockchainTransactionType.BUYER_PAYMENT,
            TxHash = data.TxHash,
            EventIndex = data.EventIndex,
            FromAddress = data.FromAddress,
            ToAddress = data.ToAddress,
            Amount = amount,
            Token = token,
            ActualTokenAddress = null,
            Status = BlockchainTransactionStatus.DETECTED,
            BlockNumber = null,
            BlockTime = ReadBlockTime(data.BlockTimestampMs, data.TxHash, correlationId),
            ConfirmationCount = 0,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
        };

        _db.Set<BlockchainTransaction>().Add(entity);
        if (await SaveIncomingAsync(entity, data, hasIndexEvidence, correlationId, cancellationToken) is { } notNew)
            return notNew;

        _logger.LogInformation(
            "PaymentDetected recorded: txHash={TxHash} amount={Amount} {Token} transactionId={TransactionId} correlationId={CorrelationId}",
            data.TxHash, amount, token, paymentAddress.TransactionId, correlationId);
        return BlockchainWebhookResult.Applied;
    }

    public async Task<BlockchainWebhookResult> HandlePaymentConfirmedAsync(
        BlockchainWebhookEnvelope<PaymentConfirmedData> envelope,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var data = envelope.Data;
        if (data is null || string.IsNullOrWhiteSpace(data.TxHash))
        {
            _logger.LogWarning(
                "PaymentConfirmed payload missing required fields. correlationId={CorrelationId}",
                correlationId);
            return BlockchainWebhookResult.Invalid;
        }
        if (data.ConfirmationCount < 0 || data.BlockNumber <= 0)
        {
            _logger.LogWarning(
                "PaymentConfirmed rejected — invalid finality values blockNumber={BlockNumber} confirmations={Confirmations}. correlationId={CorrelationId}",
                data.BlockNumber, data.ConfirmationCount, correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (await RejectOnNetworkAsync(envelope, data.PaymentAddressId, "PaymentConfirmed", correlationId, cancellationToken) is { } rejected)
        {
            return rejected;
        }

        // T220 (⚠ PARA) — finality is the transaction's: a guessed row that had
        // to leave index 0 (IncomingTransferRecorder) is confirmed with it. The
        // service knows that transfer as index 0 and sends no other event for it.
        await ConfirmParkedAsync(data, correlationId, cancellationToken);

        // WP10 (08 §3.4) — match on (TxHash, EventIndex). A transaction with
        // multiple Transfer events to the deposit address has one DETECTED row
        // per event; confirming the wrong row would mis-validate the amount.
        var existing = await EventRows(data.PaymentAddressId, data.TxHash, data.EventIndex)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing is null)
        {
            // Race condition or replay where PaymentDetected was never seen —
            // accept and create the row directly at CONFIRMED. PaymentAddress
            // must exist; otherwise treat as Unknown.
            var paymentAddress = await LoadPaymentAddressAsync(data.PaymentAddressId, cancellationToken);
            if (paymentAddress is null)
            {
                _logger.LogWarning(
                    "PaymentConfirmed references unknown PaymentAddress {PaymentAddressId} and has no prior DETECTED row — dropping. correlationId={CorrelationId}",
                    data.PaymentAddressId, correlationId);
                return BlockchainWebhookResult.Unknown;
            }

            // Without a prior DETECTED row we lack Amount/From/To from the
            // sidecar — those came in the PaymentDetected envelope only.
            // Per 06 §3.8 CHECK constraints the row needs them populated, so
            // we refuse rather than write a partial record. Sidecar will not
            // retry PaymentConfirmed without first emitting PaymentDetected
            // (MonitorRegistry contract).
            _logger.LogWarning(
                "PaymentConfirmed for {TxHash} arrived without prior DETECTED row — dropping. correlationId={CorrelationId}",
                data.TxHash, correlationId);
            return BlockchainWebhookResult.Unknown;
        }

        if (existing.Status == BlockchainTransactionStatus.CONFIRMED)
        {
            await DecideIfUndecidedAsync(existing, correlationId, cancellationToken);
            _logger.LogInformation(
                "PaymentConfirmed for {TxHash} already CONFIRMED — idempotent ack. correlationId={CorrelationId}",
                data.TxHash, correlationId);
            return BlockchainWebhookResult.Idempotent;
        }

        MarkConfirmed(existing, data);

        // T176 — the fact first, the decision after it: the refund fee estimate
        // is a network call and must not be asked while anything is locked.
        await _db.SaveChangesAsync(cancellationToken);
        await _paymentOutcomes.ProcessTransactionAsync(existing.TransactionId, correlationId, cancellationToken);

        _logger.LogInformation(
            "PaymentConfirmed applied: txHash={TxHash} block={Block} confirmations={Confirmations} transactionId={TransactionId} correlationId={CorrelationId}",
            data.TxHash, data.BlockNumber, existing.ConfirmationCount, existing.TransactionId, correlationId);
        return BlockchainWebhookResult.Applied;
    }

    private void MarkConfirmed(BlockchainTransaction row, PaymentConfirmedData data)
    {
        row.Status = BlockchainTransactionStatus.CONFIRMED;
        row.BlockNumber = data.BlockNumber;
        // T148 — the network's policy, not a TRON constant: TRON never stores
        // fewer than its 20 blocks on a CONFIRMED row (the CHECK requires it),
        // Ethereum stores what its service reported.
        row.ConfirmationCount = BlockchainNetworkPolicy.For(row.Network)
            .RecordedConfirmationCount(data.ConfirmationCount);
        row.ConfirmedAt = _clock.GetUtcNow().UtcDateTime;
    }

    private async Task ConfirmParkedAsync(
        PaymentConfirmedData data, string correlationId, CancellationToken cancellationToken)
    {
        var parked = await _db.Set<BlockchainTransaction>()
            .Where(b => b.PaymentAddressId == data.PaymentAddressId
                && b.TxHash == data.TxHash
                && b.EventIndex >= IncomingTransferRecorder.FirstParkedIndex
                && b.Type == BlockchainTransactionType.BUYER_PAYMENT
                && b.Status == BlockchainTransactionStatus.DETECTED)
            .ToListAsync(cancellationToken);
        if (parked.Count == 0) return;

        foreach (var row in parked) MarkConfirmed(row, data);
        await _db.SaveChangesAsync(cancellationToken);
        await _paymentOutcomes.ProcessTransactionAsync(parked[0].TransactionId, correlationId, cancellationToken);
    }

    public async Task<BlockchainWebhookResult> HandleWrongTokenIncomingAsync(
        BlockchainWebhookEnvelope<WrongTokenIncomingData> envelope,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var data = envelope.Data;
        if (data is null
            || string.IsNullOrWhiteSpace(data.TxHash)
            || string.IsNullOrWhiteSpace(data.ActualContractAddress))
        {
            _logger.LogWarning(
                "WrongTokenIncoming payload missing required fields. correlationId={CorrelationId}",
                correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (!TryReadTransfer(
                "WrongTokenIncoming",
                new ReportedTransfer(
                    data.Amount, data.TxHash, data.EventIndex, data.FromAddress, data.ToAddress,
                    data.ActualContractAddress, StoresTokenAddress: true),
                correlationId, out var amount))
        {
            return BlockchainWebhookResult.Invalid;
        }

        if (!TryParseToken(data.ActualTokenSymbol, out var actualToken))
        {
            _logger.LogWarning(
                "WrongTokenIncoming rejected — token={Token} unparseable. correlationId={CorrelationId}",
                data.ActualTokenSymbol, correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (await RejectOnNetworkAsync(envelope, data.PaymentAddressId, "WrongTokenIncoming", correlationId, cancellationToken) is { } rejected)
        {
            return rejected;
        }

        var hasIndexEvidence = HasIndexEvidence(envelope);
        if (!hasIndexEvidence && await ExistsByEventAsync(data.PaymentAddressId, data.TxHash, data.EventIndex, cancellationToken))
        {
            _logger.LogInformation(
                "WrongTokenIncoming for {TxHash} already recorded — idempotent ack. correlationId={CorrelationId}",
                data.TxHash, correlationId);
            return BlockchainWebhookResult.Idempotent;
        }

        var paymentAddress = await LoadPaymentAddressAsync(data.PaymentAddressId, cancellationToken);
        if (paymentAddress is null)
        {
            _logger.LogWarning(
                "WrongTokenIncoming references unknown PaymentAddress {PaymentAddressId} — dropping. correlationId={CorrelationId}",
                data.PaymentAddressId, correlationId);
            return BlockchainWebhookResult.Unknown;
        }

        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var entity = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = paymentAddress.TransactionId,
            PaymentAddressId = paymentAddress.Id,
            Network = paymentAddress.Network,
            Type = BlockchainTransactionType.WRONG_TOKEN_INCOMING,
            TxHash = data.TxHash,
            EventIndex = data.EventIndex,
            FromAddress = data.FromAddress,
            ToAddress = data.ToAddress,
            Amount = amount,
            // Token carries the *expected* stablecoin per 06 §3.8 note:
            // ActualTokenAddress is the discriminator for the unexpected one.
            Token = paymentAddress.ExpectedToken,
            ActualTokenAddress = data.ActualContractAddress,
            BlockNumber = null,
            BlockTime = ReadBlockTime(data.BlockTimestampMs, data.TxHash, correlationId),
            CreatedAt = nowUtc,
        };
        // T172f (⚠ PARA) — recorded final, see MarkReportedFinal.
        MarkReportedFinal(entity, nowUtc);

        // A transfer that has a row already gets no second refund, and its fee is not asked.
        if (hasIndexEvidence && !await _recorder.WouldInsertAsync(entity, data, cancellationToken))
            return await RecordAsync(entity, data, mayInsert: false, correlationId, cancellationToken);

        _db.Set<BlockchainTransaction>().Add(entity);

        // T72 — wrong-token validation: classify against refund threshold and
        // either queue a WRONG_TOKEN_REFUND PENDING row or raise the admin
        // alert. Shares the SaveChangesAsync below with the incoming row write.
        var validationOutcome = await _amountValidation.ValidateWrongTokenIncomingAsync(
            entity,
            correlationId,
            cancellationToken);

        if (await SaveIncomingAsync(entity, data, hasIndexEvidence, correlationId, cancellationToken) is { } notNew)
            return notNew;

        _logger.LogWarning(
            "WrongTokenIncoming recorded: txHash={TxHash} actual={ActualToken} expected={ExpectedToken} transactionId={TransactionId} outcome={Outcome} correlationId={CorrelationId}",
            data.TxHash, actualToken, paymentAddress.ExpectedToken, paymentAddress.TransactionId, validationOutcome, correlationId);
        return BlockchainWebhookResult.Applied;
    }

    public async Task<BlockchainWebhookResult> HandleSpamTokenIncomingAsync(
        BlockchainWebhookEnvelope<SpamTokenIncomingData> envelope,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var data = envelope.Data;
        if (data is null
            || string.IsNullOrWhiteSpace(data.TxHash)
            || string.IsNullOrWhiteSpace(data.ActualContractAddress))
        {
            _logger.LogWarning(
                "SpamTokenIncoming payload missing required fields. correlationId={CorrelationId}",
                correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (!TryReadTransfer(
                "SpamTokenIncoming",
                new ReportedTransfer(
                    data.Amount, data.TxHash, data.EventIndex, data.FromAddress, data.ToAddress,
                    data.ActualContractAddress, StoresTokenAddress: true),
                correlationId, out var amount))
        {
            return BlockchainWebhookResult.Invalid;
        }

        if (await RejectOnNetworkAsync(envelope, data.PaymentAddressId, "SpamTokenIncoming", correlationId, cancellationToken) is { } rejected)
        {
            return rejected;
        }

        var hasIndexEvidence = HasIndexEvidence(envelope);
        if (!hasIndexEvidence && await ExistsByEventAsync(data.PaymentAddressId, data.TxHash, data.EventIndex, cancellationToken))
        {
            _logger.LogInformation(
                "SpamTokenIncoming for {TxHash} already recorded — idempotent ack. correlationId={CorrelationId}",
                data.TxHash, correlationId);
            return BlockchainWebhookResult.Idempotent;
        }

        var paymentAddress = await LoadPaymentAddressAsync(data.PaymentAddressId, cancellationToken);
        if (paymentAddress is null)
        {
            _logger.LogWarning(
                "SpamTokenIncoming references unknown PaymentAddress {PaymentAddressId} — dropping. correlationId={CorrelationId}",
                data.PaymentAddressId, correlationId);
            return BlockchainWebhookResult.Unknown;
        }

        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var entity = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = paymentAddress.TransactionId,
            PaymentAddressId = paymentAddress.Id,
            Network = paymentAddress.Network,
            Type = BlockchainTransactionType.SPAM_TOKEN_INCOMING,
            TxHash = data.TxHash,
            EventIndex = data.EventIndex,
            FromAddress = data.FromAddress,
            ToAddress = data.ToAddress,
            Amount = amount,
            Token = paymentAddress.ExpectedToken,
            ActualTokenAddress = data.ActualContractAddress,
            // 06 §3.8 — spam tokens land at terminal CONFIRMED so the row is
            // immutable audit. The sidecar never runs finality on them
            // (08 §3.4); the network's policy supplies the count the CONFIRMED
            // CHECK accepts — 20 on TRON, nothing reported on Ethereum (T148).
            Status = BlockchainTransactionStatus.CONFIRMED,
            BlockNumber = null,
            BlockTime = ReadBlockTime(data.BlockTimestampMs, data.TxHash, correlationId),
            ConfirmationCount = BlockchainNetworkPolicy.For(paymentAddress.Network)
                .RecordedConfirmationCount(null),
            ConfirmedAt = nowUtc,
            CreatedAt = nowUtc,
        };

        _db.Set<BlockchainTransaction>().Add(entity);
        if (await SaveIncomingAsync(entity, data, hasIndexEvidence, correlationId, cancellationToken) is { } notNew)
            return notNew;

        _logger.LogWarning(
            "SpamTokenIncoming recorded (terminal, no refund): txHash={TxHash} contract={Contract} transactionId={TransactionId} correlationId={CorrelationId}",
            data.TxHash, data.ActualContractAddress, paymentAddress.TransactionId, correlationId);
        return BlockchainWebhookResult.Applied;
    }

    public async Task<BlockchainWebhookResult> HandleLatePaymentDetectedAsync(
        BlockchainWebhookEnvelope<LatePaymentDetectedData> envelope,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var data = envelope.Data;
        if (data is null || string.IsNullOrWhiteSpace(data.TxHash))
        {
            _logger.LogWarning(
                "LatePaymentDetected payload missing required fields. correlationId={CorrelationId}",
                correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (!TryReadTransfer(
                "LatePaymentDetected",
                new ReportedTransfer(
                    data.Amount, data.TxHash, data.EventIndex, data.FromAddress, data.ToAddress,
                    data.ContractAddress, StoresTokenAddress: false),
                correlationId, out var amount))
        {
            return BlockchainWebhookResult.Invalid;
        }

        if (!TryParseToken(data.TokenSymbol, out var token))
        {
            _logger.LogWarning(
                "LatePaymentDetected rejected — token={Token} unparseable. correlationId={CorrelationId}",
                data.TokenSymbol, correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (await RejectOnNetworkAsync(envelope, data.PaymentAddressId, "LatePaymentDetected", correlationId, cancellationToken) is { } rejected)
        {
            return rejected;
        }

        var hasIndexEvidence = HasIndexEvidence(envelope);
        if (!hasIndexEvidence)
        {
            var recorded = await EventRows(data.PaymentAddressId, data.TxHash, data.EventIndex)
                .FirstOrDefaultAsync(cancellationToken);
            if (recorded is not null)
                return await ReportedLateAgainAsync(recorded, data, correlationId, cancellationToken);
        }

        var paymentAddress = await LoadPaymentAddressAsync(data.PaymentAddressId, cancellationToken);
        if (paymentAddress is null)
        {
            _logger.LogWarning(
                "LatePaymentDetected references unknown PaymentAddress {PaymentAddressId} — dropping. correlationId={CorrelationId}",
                data.PaymentAddressId, correlationId);
            return BlockchainWebhookResult.Unknown;
        }

        // Defensive — sidecar should only have an active post-cancel monitor for
        // POST_CANCEL_* state. ACTIVE monitor late-detect would be a sidecar bug;
        // accept and log so the row is not lost, but raise the inconsistency.
        if (paymentAddress.MonitoringStatus is MonitoringStatus.ACTIVE or MonitoringStatus.STOPPED)
        {
            _logger.LogWarning(
                "LatePaymentDetected for PaymentAddress {PaymentAddressId} arrived in {State} state — sidecar/backend drift. correlationId={CorrelationId}",
                paymentAddress.Id, paymentAddress.MonitoringStatus, correlationId);
        }

        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var entity = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = paymentAddress.TransactionId,
            PaymentAddressId = paymentAddress.Id,
            Network = paymentAddress.Network,
            Type = BlockchainTransactionType.BUYER_PAYMENT,
            TxHash = data.TxHash,
            EventIndex = data.EventIndex,
            FromAddress = data.FromAddress,
            ToAddress = data.ToAddress,
            Amount = amount,
            Token = token,
            ActualTokenAddress = null,
            BlockNumber = null,
            BlockTime = ReadBlockTime(data.BlockTimestampMs, data.TxHash, correlationId),
            CreatedAt = nowUtc,
        };
        // T172f (⚠ PARA) — a late payment is never followed by a
        // payment-confirmed event (the post-cancel monitors send none). It is
        // recorded final here, see MarkReportedFinal.
        MarkReportedFinal(entity, nowUtc);

        _db.Set<BlockchainTransaction>().Add(entity);

        // T176 — then the same step as every other payment: a cancelled
        // transaction queues LATE_PAYMENT_REFUND (or one admin alarm).
        if (hasIndexEvidence)
        {
            var record = await _recorder.RecordAsync(entity, data, mayInsert: true, correlationId, cancellationToken);
            if (record.Result == IncomingRecordResult.Deferred) return BlockchainWebhookResult.Deferred;
            if (record.Result == IncomingRecordResult.Existing)
            {
                var recorded = await _db.Set<BlockchainTransaction>()
                    .SingleAsync(b => b.Id == record.RowId, cancellationToken);
                return await ReportedLateAgainAsync(recorded, data, correlationId, cancellationToken);
            }
        }
        else
        {
            await _db.SaveChangesAsync(cancellationToken);
            await _recorder.WarnIfPossiblyTwiceAsync(entity, correlationId, cancellationToken);
        }
        await _paymentOutcomes.ProcessTransactionAsync(entity.TransactionId, correlationId, cancellationToken);

        _logger.LogInformation(
            "LatePaymentDetected recorded: txHash={TxHash} amount={Amount} {Token} transactionId={TransactionId} monitorState={MonitorState} correlationId={CorrelationId}",
            data.TxHash, amount, token, entity.TransactionId, data.MonitorState, correlationId);
        return BlockchainWebhookResult.Applied;
    }

    private async Task<BlockchainWebhookResult> ReportedLateAgainAsync(
        BlockchainTransaction recorded, LatePaymentDetectedData data, string correlationId,
        CancellationToken cancellationToken)
    {
        if (recorded is { Type: BlockchainTransactionType.BUYER_PAYMENT, Status: BlockchainTransactionStatus.DETECTED })
        {
            // T176 (⚠ PARA) — seen before the cancellation, final after it. The
            // active monitor is gone, so no payment-confirmed will follow: this
            // report is the row's confirmation.
            MarkReportedFinal(recorded, _clock.GetUtcNow().UtcDateTime);
            recorded.BlockTime ??= ReadBlockTime(data.BlockTimestampMs, data.TxHash, correlationId);
            await _db.SaveChangesAsync(cancellationToken);
            await _paymentOutcomes.ProcessTransactionAsync(recorded.TransactionId, correlationId, cancellationToken);
            _logger.LogInformation(
                "LatePaymentDetected confirmed the DETECTED row of {TxHash}. transactionId={TransactionId} correlationId={CorrelationId}",
                data.TxHash, recorded.TransactionId, correlationId);
            return BlockchainWebhookResult.Applied;
        }

        await DecideIfUndecidedAsync(recorded, correlationId, cancellationToken);
        _logger.LogInformation(
            "LatePaymentDetected for {TxHash} already recorded — idempotent ack. correlationId={CorrelationId}",
            data.TxHash, correlationId);
        return BlockchainWebhookResult.Idempotent;
    }

    public async Task<BlockchainWebhookResult> HandlePostCancelMonitorStateChangedAsync(
        BlockchainWebhookEnvelope<PostCancelMonitorStateChangedData> envelope,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var data = envelope.Data;
        if (data is null
            || data.PaymentAddressId == Guid.Empty
            || string.IsNullOrWhiteSpace(data.NewState))
        {
            _logger.LogWarning(
                "PostCancelMonitorStateChanged payload missing required fields. correlationId={CorrelationId}",
                correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (!TryParseMonitoringStatus(data.NewState, out var newState))
        {
            _logger.LogWarning(
                "PostCancelMonitorStateChanged rejected — unknown newState={NewState}. correlationId={CorrelationId}",
                data.NewState, correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        if (await RejectOnNetworkAsync(envelope, data.PaymentAddressId, "PostCancelMonitorStateChanged", correlationId, cancellationToken) is { } rejected)
        {
            return rejected;
        }

        var paymentAddress = await LoadPaymentAddressAsync(data.PaymentAddressId, cancellationToken);
        if (paymentAddress is null)
        {
            _logger.LogWarning(
                "PostCancelMonitorStateChanged references unknown PaymentAddress {PaymentAddressId} — dropping. correlationId={CorrelationId}",
                data.PaymentAddressId, correlationId);
            return BlockchainWebhookResult.Unknown;
        }

        if (paymentAddress.MonitoringStatus == newState)
        {
            _logger.LogInformation(
                "PostCancelMonitorStateChanged for PaymentAddress {PaymentAddressId} already at {State} — idempotent ack. correlationId={CorrelationId}",
                paymentAddress.Id, newState, correlationId);
            return BlockchainWebhookResult.Idempotent;
        }

        DateTime? newExpiresAt = null;
        if (!string.IsNullOrWhiteSpace(data.NewStateExpiresAt))
        {
            if (!TryParseUtc(data.NewStateExpiresAt, out var parsed))
            {
                _logger.LogWarning(
                    "PostCancelMonitorStateChanged rejected — unparsable newStateExpiresAt={Value}. correlationId={CorrelationId}",
                    data.NewStateExpiresAt, correlationId);
                return BlockchainWebhookResult.Invalid;
            }
            newExpiresAt = parsed;
        }

        var previousStatus = paymentAddress.MonitoringStatus;
        paymentAddress.MonitoringStatus = newState;
        paymentAddress.MonitoringExpiresAt = newState == MonitoringStatus.STOPPED ? null : newExpiresAt;

        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "PostCancelMonitorStateChanged applied: paymentAddressId={PaymentAddressId} {Previous} → {New} expiresAt={ExpiresAt} correlationId={CorrelationId}",
            paymentAddress.Id, previousStatus, newState, paymentAddress.MonitoringExpiresAt, correlationId);
        return BlockchainWebhookResult.Applied;
    }

    /// <summary>Whether the report says how sure its event index is (T220).</summary>
    private static bool HasIndexEvidence<TData>(BlockchainWebhookEnvelope<TData> envelope)
        where TData : IncomingTransferData =>
        TryParseNetwork(envelope.Network, out var network) && IncomingTransferRecorder.Applies(network, envelope.Data);

    /// <summary>
    /// Saves a new incoming row, already added to the context, with whatever
    /// belongs to it. Null: saved. Otherwise nothing of it was, and this is the answer.
    /// </summary>
    private async Task<BlockchainWebhookResult?> SaveIncomingAsync(
        BlockchainTransaction entity, IncomingTransferData data, bool hasIndexEvidence, string correlationId,
        CancellationToken cancellationToken)
    {
        if (hasIndexEvidence)
        {
            var result = await RecordAsync(entity, data, mayInsert: true, correlationId, cancellationToken);
            return result == BlockchainWebhookResult.Applied ? null : result;
        }

        await _db.SaveChangesAsync(cancellationToken);
        await _recorder.WarnIfPossiblyTwiceAsync(entity, correlationId, cancellationToken);
        return null;
    }

    private async Task<BlockchainWebhookResult> RecordAsync(
        BlockchainTransaction entity, IncomingTransferData data, bool mayInsert, string correlationId,
        CancellationToken cancellationToken)
    {
        var record = await _recorder.RecordAsync(entity, data, mayInsert, correlationId, cancellationToken);
        switch (record.Result)
        {
            case IncomingRecordResult.Inserted:
                return BlockchainWebhookResult.Applied;
            case IncomingRecordResult.Deferred:
                return BlockchainWebhookResult.Deferred;
            default:
                _logger.LogInformation(
                    "{Type} for {TxHash} already recorded as row {RowId} — idempotent ack. correlationId={CorrelationId}",
                    entity.Type, entity.TxHash, record.RowId, correlationId);
                return BlockchainWebhookResult.Idempotent;
        }
    }

    /// <summary>T176 — a replayed report of a confirmed payment that has no result yet decides it.</summary>
    private async Task DecideIfUndecidedAsync(
        BlockchainTransaction row, string correlationId, CancellationToken cancellationToken)
    {
        if (row is { Type: BlockchainTransactionType.BUYER_PAYMENT, PaymentOutcome: null })
            await _paymentOutcomes.ProcessTransactionAsync(row.TransactionId, correlationId, cancellationToken);
    }

    /// <summary>
    /// T172f (⚠ PARA) — an inbound row that no later event will confirm is
    /// written at <c>CONFIRMED</c> when it is recorded: the late payment
    /// (<c>payment.late_detected</c>) and the wrong token
    /// (<c>payment.wrong_token</c>). Both services report these only for a
    /// transfer that is already final — TRON reads the account's
    /// <c>only_confirmed=true</c> TRC-20 list and resolves the event index on
    /// the solidity node (solidified blocks, irreversible; 08 §3.4), Ethereum
    /// reads <c>finalized</c> blocks only (K5, 08 §3.7.4) — and the platform
    /// already acts on them as final: the refund is queued from the deposit in
    /// the same unit of work. Until T172f they stayed <c>DETECTED</c> forever,
    /// so the deposit ledger (CONFIRMED only, 05 §3.3) missed money that was
    /// on chain and every refunded late payment raised a nightly false
    /// mismatch. Same rule as the spam row: the network's policy supplies the
    /// count the CONFIRMED CHECK accepts (20 on TRON — the transfer is
    /// solidified; what was reported on Ethereum).
    /// </summary>
    private static void MarkReportedFinal(BlockchainTransaction row, DateTime nowUtc)
    {
        row.Status = BlockchainTransactionStatus.CONFIRMED;
        row.ConfirmationCount = BlockchainNetworkPolicy.For(row.Network)
            .RecordedConfirmationCount(null);
        row.ConfirmedAt = nowUtc;
    }

    /// <summary>
    /// T148 (05 §3.3a "Webhook yükü", 11 §F8 "Ethereum akış ayrıntıları") —
    /// every webhook names its network, and it must be the referenced deposit's
    /// network. A missing or unknown value is <see cref="BlockchainWebhookResult.Invalid"/>;
    /// a known value that differs from <c>PaymentAddress.Network</c> is
    /// <see cref="BlockchainWebhookResult.NetworkMismatch"/>. Either way nothing
    /// is written. An unknown deposit falls through: the caller reports
    /// <see cref="BlockchainWebhookResult.Unknown"/> as before.
    /// </summary>
    private async Task<BlockchainWebhookResult?> RejectOnNetworkAsync<TData>(
        BlockchainWebhookEnvelope<TData> envelope,
        Guid paymentAddressId,
        string eventName,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!TryParseNetwork(envelope.Network, out var network))
        {
            _logger.LogWarning(
                "{Event} rejected — network '{Network}' is missing or unknown. correlationId={CorrelationId}",
                eventName, envelope.Network, correlationId);
            return BlockchainWebhookResult.Invalid;
        }

        var addressNetwork = await _db.Set<PaymentAddress>()
            .IgnoreQueryFilters()
            .Where(p => p.Id == paymentAddressId)
            .Select(p => (BlockchainNetwork?)p.Network)
            .FirstOrDefaultAsync(cancellationToken);

        if (addressNetwork is { } stored && stored != network)
        {
            _logger.LogError(
                "{Event} REJECTED — webhook network {WebhookNetwork} does not match PaymentAddress {PaymentAddressId} network {AddressNetwork}. Nothing recorded. correlationId={CorrelationId}",
                eventName, network, paymentAddressId, stored, correlationId);
            return BlockchainWebhookResult.NetworkMismatch;
        }

        return null;
    }

    /// <summary>
    /// Strict wire parse of a network name: the exact enum name only — no
    /// numeric value (<c>"1"</c>), no other letter case.
    /// </summary>
    public static bool TryParseNetwork(string? value, out BlockchainNetwork network)
    {
        network = default;
        if (string.IsNullOrEmpty(value)) return false;
        foreach (var candidate in Enum.GetValues<BlockchainNetwork>())
        {
            if (string.Equals(candidate.ToString(), value, StringComparison.Ordinal))
            {
                network = candidate;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// No payment of the platform is older. A value below it is not a block
    /// time: a missing field, 0, or seconds sent as milliseconds (January 1970).
    /// </summary>
    private static readonly DateTimeOffset EarliestBlockTime = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// T181 (⚠ PARA) — the reported block time, or NULL when it cannot be one.
    /// NULL means "not known": the marketplace then asks an admin, whereas a
    /// wrong old date would count a late payment as in time (05 §12.7). A bad
    /// value never rejects the webhook, the payment itself is still recorded.
    /// </summary>
    private DateTime? ReadBlockTime(long? blockTimestampMs, string txHash, string correlationId)
    {
        if (blockTimestampMs is { } ms
            && ms >= EarliestBlockTime.ToUnixTimeMilliseconds()
            && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        }

        _logger.LogWarning(
            "Webhook for {TxHash} carries no usable block time ({BlockTimestampMs}); recorded without one. correlationId={CorrelationId}",
            txHash, blockTimestampMs, correlationId);
        return null;
    }

    private static bool TryParseMonitoringStatus(string value, out MonitoringStatus status)
        => Enum.TryParse(value, ignoreCase: false, out status);

    private static bool TryParseUtc(string value, out DateTime result)
        => DateTime.TryParse(
            value,
            CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
            out result);

    private Task<PaymentAddress?> LoadPaymentAddressAsync(Guid id, CancellationToken cancellationToken)
        => _db.Set<PaymentAddress>().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    // WP10 (08 §3.4) — idempotency is keyed on (TxHash, EventIndex) so a
    // transaction carrying several Transfer events to the deposit address is
    // recorded once per event. The common single-transfer payment uses
    // EventIndex 0 and behaves exactly as the former TxHash-only check.
    // T145 (06 §1.4) — the key also carries the network, taken from the
    // deposit address the event is reported against (soft-deleted rows
    // included, like the row the event would have been written under). An
    // unknown PaymentAddressId yields no network and therefore no match; the
    // caller then reports Unknown when it loads the address.
    private Task<bool> ExistsByEventAsync(
        Guid paymentAddressId, string txHash, int eventIndex, CancellationToken cancellationToken)
        => EventRows(paymentAddressId, txHash, eventIndex).AnyAsync(cancellationToken);

    private IQueryable<BlockchainTransaction> EventRows(
        Guid paymentAddressId, string txHash, int eventIndex)
    {
        var network = _db.Set<PaymentAddress>()
            .IgnoreQueryFilters()
            .Where(p => p.Id == paymentAddressId)
            .Select(p => p.Network);

        return _db.Set<BlockchainTransaction>()
            .Where(b => b.TxHash == txHash
                        && b.EventIndex == eventIndex
                        && network.Contains(b.Network));
    }

    /// <summary>
    /// ⚠ PARA (08 §3.4) — the one place every incoming transfer is checked
    /// against what the ledger row can hold (<see cref="IncomingTransferLimits"/>),
    /// before anything is read or written. The refused report leaves no row, so
    /// the log line carries what the chain said, uncut.
    /// </summary>
    private bool TryReadTransfer(
        string eventName, ReportedTransfer transfer, string correlationId, out decimal amount)
    {
        if (IncomingTransferLimits.TryRead(_db.Model, transfer, out amount, out var reason)) return true;

        _logger.LogWarning(
            "{Event} NOT RECORDED — {Reason}. amount={RawAmount} token={TokenAddress} txHash={TxHash} eventIndex={EventIndex} from={FromAddress} to={ToAddress}. correlationId={CorrelationId}",
            eventName, reason, transfer.Amount, transfer.TokenAddress, transfer.TxHash, transfer.EventIndex,
            transfer.FromAddress, transfer.ToAddress, correlationId);
        return false;
    }

    private static bool TryParseToken(string symbol, out StablecoinType token)
        => Enum.TryParse(symbol, ignoreCase: false, out token);
}
