using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Exceptions;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.History;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Domain.Calculations;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;
using Skinora.Users.Application.Settings;
using Skinora.Users.Application.Wallet;

namespace Skinora.Transactions.Application.Lifecycle;

/// <summary>
/// T46 — 07 §7.6, 03 §3.2 implementation. All side effects (entity update,
/// outbox publish) land inside a single
/// <see cref="DbContext.SaveChangesAsync"/> so the
/// <c>CREATED → ACCEPTED</c> transition is atomic with the
/// <c>BuyerAcceptedEvent</c> emission.
/// </summary>
/// <remarks>
/// T147 — acceptance is where the transaction gets its network (11 §F8 K3):
/// the buyer picks one of the listing's <see cref="TransactionNetworkOption"/>
/// rows, the refund address is validated on that network, the seller's payout
/// snapshot is copied from the chosen row, and the deposit address is derived
/// on that network right after the commit.
/// </remarks>
public sealed class TransactionAcceptanceService : ITransactionAcceptanceService
{
    /// <summary>SystemSetting key for the buyer refund-address cooldown (02 §12.3).</summary>
    public const string RefundCooldownKey = BuyerConditions.RefundCooldownKey;

    /// <summary>
    /// T123 — SystemSetting key for the seller's readiness-confirmation window
    /// (03 §2.3, §4.2). Renamed from <c>trade_offer_seller_timeout_minutes</c>
    /// in this task; this is its first production reader.
    /// </summary>
    public const string SellerConfirmTimeoutKey = "seller_confirm_timeout_minutes";

    /// <summary>
    /// Documented default for <see cref="SellerConfirmTimeoutKey"/> when the
    /// SystemSetting row is unconfigured (02 §16.2). Mirrors
    /// <c>TransactionCreationService.DefaultAcceptTimeoutMinutes</c>: the
    /// settings bootstrap fails fast at startup on a missing row, so this is a
    /// defensive fallback only. It must never be zero — that would arm a
    /// deadline in the past and time the transaction out the instant it is
    /// accepted.
    /// </summary>
    public const int DefaultSellerConfirmTimeoutMinutes = 60;

    private readonly AppDbContext _db;
    private readonly BuyerConditions _buyerConditions;
    private readonly IOutboxService _outbox;
    private readonly IPaymentAddressAllocator _paymentAddressAllocator;
    private readonly INetworkFeeQuoteService _networkFees;
    private readonly ILogger<TransactionAcceptanceService> _logger;

    public TransactionAcceptanceService(
        AppDbContext db,
        IWalletAddressValidator addressValidator,
        IWalletSanctionsCheck sanctions,
        IAccountFlagChecker flagChecker,
        ITradeUrlParser tradeUrlParser,
        ITradeHoldChecker tradeHoldChecker,
        ISteamTradeEligibilityChecker steamTradeEligibility,
        IOutboxService outbox,
        IBlockchainNetworkAvailability networks,
        IPaymentAddressAllocator paymentAddressAllocator,
        INetworkFeeQuoteService networkFees,
        TimeProvider clock,
        ILogger<TransactionAcceptanceService>? logger = null)
    {
        _db = db;
        _buyerConditions = new BuyerConditions(
            db, addressValidator, sanctions, flagChecker, tradeUrlParser,
            tradeHoldChecker, steamTradeEligibility, networks, clock);
        _outbox = outbox;
        _paymentAddressAllocator = paymentAddressAllocator;
        _networkFees = networkFees;
        _logger = logger ?? NullLogger<TransactionAcceptanceService>.Instance;
    }

    public async Task<AcceptTransactionOutcome> AcceptAsync(
        Guid buyerId,
        Guid transactionId,
        AcceptTransactionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.RefundWalletAddress))
            return Failure(AcceptTransactionStatus.ValidationFailed,
                TransactionErrorCodes.RefundAddressRequired,
                "refundWalletAddress is required (07 §7.6).");

        // T147 — the network the buyer pays on (07 §1.3). Omitted reads as
        // TRON (⚠) so the pre-F8 client keeps accepting exactly as before.
        var network = TransactionNetworks.Default;
        if (request.Network is not null && !TransactionNetworks.TryParse(request.Network, out network))
            return Failure(AcceptTransactionStatus.ValidationFailed,
                TransactionErrorCodes.ValidationError,
                $"network must be one of: {string.Join(", ", Enum.GetNames<BlockchainNetwork>())}.");

        // ---------- Stage 1: load transaction + buyer ----------
        var transaction = await _db.Set<Transaction>()
            .FirstOrDefaultAsync(t => t.Id == transactionId && !t.IsDeleted, cancellationToken);
        if (transaction is null)
            return Failure(AcceptTransactionStatus.NotFound,
                TransactionErrorCodes.TransactionNotFound,
                "Transaction not found.");

        // The buyer's own account (T184 — BuyerConditions, shared with the
        // marketplace): not deleted, deactivated, suspended or flagged.
        // Fail-fast here, before any mutation, so a refused accept makes no
        // DB write.
        var account = await _buyerConditions.CheckAccountAsync(buyerId, cancellationToken);
        if (account.Failure is { } accountFailure) return Failure(accountFailure);
        var buyer = account.Buyer!;

        // ---------- Stage 2: state guard (CREATED only) ----------
        if (transaction.Status == TransactionStatus.ACCEPTED)
            return Failure(AcceptTransactionStatus.AlreadyAccepted,
                TransactionErrorCodes.AlreadyAccepted,
                "Transaction has already been accepted.");
        if (transaction.Status != TransactionStatus.CREATED)
            return Failure(AcceptTransactionStatus.InvalidStateTransition,
                TransactionErrorCodes.InvalidStateTransition,
                $"Cannot accept transaction in state {transaction.Status} (05 §4.2).");

        // ---------- Stage 3: party guard (Yöntem 1 / Yöntem 2 — 02 §6) ----------
        // T172i K1 — the seller can never be the buyer, on EITHER identification
        // path. Until T172i this lived only in the OPEN_LINK branch, so a
        // STEAM_ID listing that targeted the seller's own Steam ID passed the
        // match below and was accepted with SellerId = BuyerId (UI tour
        // 2026-12-11, K1). Creation now refuses such a listing too; this check
        // stays independent of it so a listing created before that gate (or by
        // any other writer) still cannot be accepted by its seller.
        if (transaction.SellerId == buyerId)
            return Failure(AcceptTransactionStatus.NotAParty,
                TransactionErrorCodes.NotAParty,
                "Seller cannot accept their own listing (02 §6).");

        if (transaction.BuyerIdentificationMethod == BuyerIdentificationMethod.STEAM_ID)
        {
            // 02 §6.1: only the explicitly invited Steam ID can accept.
            // 03 §3.2: mismatch surfaces as STEAM_ID_MISMATCH (07 §7.6).
            if (!string.Equals(buyer.SteamId, transaction.TargetBuyerSteamId,
                    StringComparison.Ordinal))
                return Failure(AcceptTransactionStatus.SteamIdMismatch,
                    TransactionErrorCodes.SteamIdMismatch,
                    "Caller's Steam ID does not match the invited buyer.");
        }
        // OPEN_LINK — 02 §6.2: first-comer wins (the seller is excluded above).
        // Single-use semantics are enforced by the CREATED state guard above
        // (subsequent calls hit ALREADY_ACCEPTED or INVALID_STATE).

        // ---------- Stage 3b: network choice (11 §F8 K3, 07 §1.3) ----------
        // The chosen network must be one the listing accepts; its row carries
        // the seller's payout address on that network, fixed at creation
        // (02 §12.3 snapshot). A listing with no row for it — including a
        // pre-T147 row the migration did not reach — is not accepted: there
        // would be no payout address to pay the seller on.
        var option = await _db.Set<TransactionNetworkOption>()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                o => o.TransactionId == transaction.Id && o.Network == network,
                cancellationToken);
        if (option is null)
            return Failure(AcceptTransactionStatus.NetworkNotAccepted,
                TransactionErrorCodes.NetworkNotAccepted,
                $"The listing does not accept the {network} network.",
                BuyerConditions.NetworkDetails(network));

        // ---------- Stages 4–5c: the buyer's conditions (T184) ---------------
        // The network, the refund address, the trade link, the cooldown and the
        // two Steam checks, in that order — BuyerConditions owns the rules and
        // the marketplace calls the same class. It reads; it writes nothing, so
        // a refused acceptance leaves the listing open.
        var conditions = await _buyerConditions.CheckAsync(
            buyer,
            new BuyerConditionsRequest(
                network, transaction.Price, request.RefundWalletAddress,
                request.ConfirmLowercase, request.SteamTradeUrl),
            cancellationToken);
        if (conditions.Failure is { } failure) return Failure(failure);
        var nowUtc = conditions.CheckedAtUtc;

        // ---------- Stage 5d: network fee line (T149 — 11 §F8 K8) -----------
        // TRON: the buyer pays the deposit → hot wallet sweep as a separate
        // line, priced now from the network service's sweep estimate (the same
        // cached estimate the detail view quoted) and rounded UP to the cent;
        // the per-network fallback when the estimate is unavailable — never a
        // wait. Ethereum: 0. Read after every rule that can refuse the request,
        // so a doomed acceptance spends no estimate; it writes nothing.
        var networkFee = await _networkFees.GetBuyerNetworkFeeAsync(
            network, transaction.StablecoinType, cancellationToken);

        // ---------- Stage 6: state transition + snapshot ----------
        // 06 §3.5 invariants: BuyerId + BuyerRefundAddress + BuyerTradeUrl must
        // be set BEFORE the state-machine guard fires (HasFieldsForAccepted).
        transaction.BuyerId = buyerId;
        // 06 §1.4 — the network is fixed at acceptance and never changes
        // afterwards; payout, refunds and the deposit all resolve it from
        // here. The seller's payout snapshot is the chosen network's row
        // (T147); CK_Transactions_Network_Accepted refuses an accepted row
        // without either.
        transaction.Network = network;
        transaction.SellerPayoutAddress = option.SellerPayoutAddress;
        // K9 (11 §F8): this snapshot is the target of every refund on the
        // transaction's network, rejected payments included
        // (AmountValidationService). Stored in canonical form.
        transaction.BuyerRefundAddress = conditions.RefundAddress!;
        // Store the normalized form, never the raw input: the seller's delivery
        // link is generated from this column (08 §2.2), so it must be a single
        // canonical https/lowercase-host shape with the tracking parameters a
        // pasted Steam URL often carries stripped off.
        transaction.BuyerTradeUrl = conditions.TradeUrl!.Normalized;

        // T149 — the line is fixed here, once, and never corrected afterwards
        // (08 §3.1a): no extra charge if the sweep costs more, no refund of
        // the difference if it costs less. The total the buyer sends — and
        // the deposit's ExpectedAmount, derived from it right after the
        // commit — carries it (06 §8.3).
        transaction.NetworkFeeAmount = networkFee.Amount;
        transaction.TotalAmount = FinancialCalculator.IsWholeCents(transaction.CommissionAmount)
            ? FinancialCalculator.CalculateTotal(
                transaction.Price, transaction.CommissionAmount, networkFee.Amount)
            // A listing created before T144 carries a 6-decimal commission
            // (06 §8.3 "Mevcut veri"); its creation total is kept as it was and
            // the line added, rather than refusing the acceptance with a 500.
            : transaction.Price + transaction.CommissionAmount + networkFee.Amount;

        // A listing created before T147 already carries a TRON deposit, derived
        // at creation with the creation-time total as its ExpectedAmount (T147
        // moved the derivation to acceptance; 08 §3.4 "Refund politikası"
        // istisnası). Amount validation matches against that column, so it must
        // carry the line too — otherwise the buyer would be asked for the new
        // total and the payment judged an overpayment of exactly the line. The
        // deposit is shown only from SELLER_CONFIRMED on and the sidecar's
        // monitor does not carry the amount, so nothing has used the old value.
        var preT147Deposit = await _db.Set<PaymentAddress>()
            .FirstOrDefaultAsync(p => p.TransactionId == transaction.Id, cancellationToken);
        if (preT147Deposit is not null && preT147Deposit.ExpectedAmount != transaction.TotalAmount)
            preT147Deposit.ExpectedAmount = transaction.TotalAmount;

        // T123 — arm the seller's readiness window (03 §2.3 step 8 → §4.2).
        // Nothing wrote this column before: AcceptDeadline is armed at create
        // and DeliveryDeadline is armed in T124, but the ACCEPTED phase in
        // between had readers (DeadlineScannerJob:106, TimeoutFreezeService,
        // CountdownSyncBroadcaster, the detail/list timeout blocks) and no
        // writer at all. A NULL here is not a benign gap — it is the ONLY time
        // bound on a seller who accepts and then goes quiet, so without it the
        // buyer waits forever with no cancellation path but their own.
        // Deliberately stamped from the same `nowUtc` the history row uses, so
        // the audit trail and the deadline cannot disagree.
        var sellerConfirmMinutes = await ReadSellerConfirmTimeoutMinutesAsync(cancellationToken)
            ?? DefaultSellerConfirmTimeoutMinutes;
        transaction.SellerConfirmDeadline = nowUtc + TimeSpan.FromMinutes(sellerConfirmMinutes);

        var previousStatus = transaction.Status;
        var machine = new TransactionStateMachine(transaction, transaction.RowVersion);
        try
        {
            machine.Fire(TransactionTrigger.BuyerAccept);
        }
        catch (DomainException ex)
        {
            return Failure(AcceptTransactionStatus.InvalidStateTransition,
                ex.ErrorCode,
                ex.Message);
        }

        // WP15 — audit-trail row (06 §3.6). The buyer is the actor (USER).
        TransactionHistoryRecorder.Record(
            _db, transaction, previousStatus, TransactionTrigger.BuyerAccept,
            ActorType.USER, buyerId, nowUtc);

        // WP12 (T90 K4) — the accept-time refund address is a PER-TRANSACTION
        // snapshot only. 02 §12.2 ("işlem bazlı adres") + 04 §7.3 ("yalnızca bu
        // işlem için geçerli adres değişikliği, profil adresi etkilenmez") +
        // 02 §12.3 snapshot prensibi: entering a different address while
        // accepting must NOT mutate the buyer's profile default
        // (the buyer's UserWalletAddress REFUND row) and must NOT start the profile-level
        // refund-address cooldown. The Stage-5 cooldown gate above still READS
        // the profile cooldown — an in-progress *profile* address change (T34
        // wallet flow) still blocks acceptance per 02 §12.3 — but acceptance
        // itself only fixes transaction.BuyerRefundAddress (Stage 6). The prior
        // T46 implementation wrote the profile refund address + its change time
        // here, which contradicted the snapshot principle and could lock the
        // buyer out of accepting other open invites within the cooldown window.

        // ---------- Stage 7: outbox publish (T62/T78–T80 consume) ----------
        await _outbox.PublishAsync(
            new BuyerAcceptedEvent(
                EventId: Guid.NewGuid(),
                TransactionId: transaction.Id,
                SellerId: transaction.SellerId,
                BuyerId: buyerId,
                ItemName: transaction.ItemName,
                AcceptedAt: transaction.AcceptedAt!.Value,
                OccurredAt: nowUtc),
            cancellationToken);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // WP12 (T46) — OPEN_LINK first-comer race. Two concurrent accepts
            // both pass the CREATED state guard (Stage 2), both mutate the row
            // in their own tracked context, and both reach SaveChanges. The
            // RowVersion optimistic-concurrency token (AppDbContext
            // OnModelCreating) lets exactly one win; the loser's UPDATE matches
            // zero rows → DbUpdateConcurrencyException. Surface it as the same
            // 409 ALREADY_ACCEPTED the sequential guard (Stage 2) returns, not
            // an unhandled 500. Re-read the persisted status with a fresh
            // no-tracking query (the tracked entity is stale) and only swallow
            // when the row really did reach ACCEPTED — any other state is
            // unexpected and re-throws unchanged.
            var persistedStatus = await _db.Set<Transaction>()
                .AsNoTracking()
                .Where(t => t.Id == transactionId)
                .Select(t => (TransactionStatus?)t.Status)
                .FirstOrDefaultAsync(cancellationToken);
            if (persistedStatus == TransactionStatus.ACCEPTED)
                return Failure(AcceptTransactionStatus.AlreadyAccepted,
                    TransactionErrorCodes.AlreadyAccepted,
                    "Transaction has already been accepted.");
            throw;
        }

        // ---------- Stage 8: deposit address on the chosen network (T147) ----
        // Until T147 the deposit was derived at creation; the network is only
        // known now (06 §1.4, 08 §3.0 "Depozit adresi"). Best effort and after
        // the commit, like the creation-time call it replaces: the allocator
        // needs the committed network, a lost sidecar round-trip is recovered
        // by EnsurePaymentAddressJob, and the address is only shown from
        // SELLER_CONFIRMED on — a failure here must not turn a committed
        // acceptance into an error.
        await TryAllocatePaymentAddressAsync(transaction.Id, cancellationToken);

        return new AcceptTransactionOutcome(
            AcceptTransactionStatus.Accepted,
            new AcceptTransactionResponse(
                Status: transaction.Status,
                AcceptedAt: transaction.AcceptedAt!.Value,
                Network: network.ToString(),
                TotalAmount: MoneyFormat.Display(transaction.TotalAmount),
                NetworkFeeAmount: MoneyFormat.Display(networkFee.Amount)),
            ErrorCode: null,
            ErrorMessage: null);
    }

    private async Task TryAllocatePaymentAddressAsync(
        Guid transactionId, CancellationToken cancellationToken)
    {
        try
        {
            var allocation = await _paymentAddressAllocator.AllocateAsync(
                transactionId, cancellationToken);
            if (allocation.Status is not PaymentAddressAllocationStatus.Created
                and not PaymentAddressAllocationStatus.AlreadyExisted)
            {
                _logger.LogWarning(
                    "Inline payment-address allocation skipped for accepted transaction {TransactionId}: {Status} — {Message}. EnsurePaymentAddressJob will retry.",
                    transactionId, allocation.Status, allocation.ErrorMessage);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Inline payment-address allocation threw for accepted transaction {TransactionId}. EnsurePaymentAddressJob will retry.",
                transactionId);
        }
    }

    /// <summary>
    /// T123 — read <see cref="SellerConfirmTimeoutKey"/>. Returns <c>null</c>
    /// for an unconfigured, blank, unparsable or non-positive value so the
    /// caller falls back to the documented default: a zero or negative window
    /// would arm the deadline in the past and cancel the transaction on the
    /// next scanner pass, punishing the seller for an admin's typo.
    /// </summary>
    private async Task<int?> ReadSellerConfirmTimeoutMinutesAsync(CancellationToken cancellationToken)
    {
        var raw = await _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => s.Key == SellerConfirmTimeoutKey && s.IsConfigured)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(raw)) return null;
        return int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0
            ? parsed
            : null;
    }

    private static AcceptTransactionOutcome Failure(
        AcceptTransactionStatus status, string errorCode, string message, object? details = null)
        => new(status, Body: null, ErrorCode: errorCode, ErrorMessage: message, ErrorDetails: details);

    private static AcceptTransactionOutcome Failure(BuyerConditionFailure failure)
        => Failure(failure.Status, failure.ErrorCode, failure.Message, failure.Details);
}
