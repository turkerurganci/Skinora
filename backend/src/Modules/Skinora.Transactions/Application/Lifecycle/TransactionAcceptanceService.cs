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
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Calculations;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;
using Skinora.Users.Application.Account;
using Skinora.Users.Application.Settings;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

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
    public const string RefundCooldownKey = "wallet.refund_address_cooldown_hours";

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

    /// <summary>
    /// SteamID64 &#8594; SteamID32 offset. A trade URL's <c>partner</c> query
    /// value is the account's SteamID32, i.e. <c>SteamID64 - 76561197960265728</c>
    /// (the "individual" universe/type base). Used by the T119a ownership
    /// cross-check.
    /// </summary>
    private const ulong SteamId64ToId32Offset = 76561197960265728UL;

    private readonly AppDbContext _db;
    private readonly IWalletAddressValidator _addressValidator;
    private readonly IWalletSanctionsCheck _sanctions;
    private readonly IAccountFlagChecker _flagChecker;
    private readonly ITradeUrlParser _tradeUrlParser;
    private readonly ITradeHoldChecker _tradeHoldChecker;
    private readonly ISteamTradeEligibilityChecker _steamTradeEligibility;
    private readonly IOutboxService _outbox;
    private readonly IBlockchainNetworkAvailability _networks;
    private readonly IPaymentAddressAllocator _paymentAddressAllocator;
    private readonly INetworkFeeQuoteService _networkFees;
    private readonly ILogger<TransactionAcceptanceService> _logger;
    private readonly TimeProvider _clock;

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
        _addressValidator = addressValidator;
        _sanctions = sanctions;
        _flagChecker = flagChecker;
        _tradeUrlParser = tradeUrlParser;
        _tradeHoldChecker = tradeHoldChecker;
        _steamTradeEligibility = steamTradeEligibility;
        _outbox = outbox;
        _networks = networks;
        _paymentAddressAllocator = paymentAddressAllocator;
        _networkFees = networkFees;
        _clock = clock;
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

        // T105a: a suspended buyer cannot accept a transaction (incl. via open
        // link) — 02 §14.0 fund-flow restriction; treated as not-eligible at the guard.
        var buyer = await _db.Set<User>()
            .FirstOrDefaultAsync(
                u => u.Id == buyerId && !u.IsDeleted && !u.IsDeactivated && !u.IsSuspended,
                cancellationToken);
        if (buyer is null)
            return Failure(AcceptTransactionStatus.BuyerNotFound,
                TransactionErrorCodes.AccountFlagged,
                "Buyer not found.");

        // WP4a — account-flag accept gate. 02 §14.0 (line 320): an account
        // flag blocks the flagged user's own fund-flow actions, explicitly
        // including "işlem kabul etme". This promotes the create-path seller
        // gate (TransactionEligibilityService.cs:56 → TransactionCreationService)
        // to the buyer/accept side, where the flag was previously never
        // consulted. Buyer-only by design (owner decision): a flagged account's
        // *own* accept is blocked; an existing active tx whose counterparty was
        // later flagged still continues (02 §14.0). Fail-fast here — after the
        // buyer is resolved but before the wallet/sanctions/cooldown work and
        // before the BuyerId/BuyerRefundAddress mutations (Stage 6) — so a
        // flagged accept makes no DB write (Failure() emits nothing).
        if (await _flagChecker.HasActiveAccountFlagAsync(buyerId, cancellationToken))
            return Failure(AcceptTransactionStatus.AccountFlagged,
                TransactionErrorCodes.AccountFlagged,
                "Account is flagged and cannot accept transactions (02 §14.0).");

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
                NetworkDetails(network));

        // Fail closed: a network with no configured service (Ethereum until
        // T150) or in a health freeze takes no new transaction. Checked before
        // any write, so a refused acceptance leaves the listing open.
        if (!_networks.IsOpenForNewTransactions(network))
            return Failure(AcceptTransactionStatus.NetworkUnavailable,
                TransactionErrorCodes.NetworkUnavailable,
                $"The {network} network is not open for new transactions.",
                NetworkDetails(network));

        // T169 — the network's own minimum price (no TRON below 50 USDT). The
        // listing may predate the rule or a raised minimum, so creation's check
        // alone does not cover it; refused before any write.
        var networkMinimums = await NetworkMinimumPrice.ReadAsync(_db, cancellationToken);
        if (NetworkMinimumPrice.IsBelow(transaction.Price, network, networkMinimums, out var networkMinimum))
            return Failure(AcceptTransactionStatus.NetworkMinAmountNotMet,
                TransactionErrorCodes.NetworkMinAmountNotMet,
                $"Price {transaction.Price} is below the {network} minimum {networkMinimum}.",
                NetworkMinimumPrice.Details(network, networkMinimum));

        // ---------- Stage 4: refund wallet pipeline (02 §12.3) ----------
        // The refund address is validated and screened on the chosen network
        // with the per-network validator the profile write path uses (T146 —
        // TRON base58check with the real checksum, Ethereum EIP-55). It is the
        // single target of every refund on this transaction, rejected payments
        // included (11 §F8 K9), so an address of another network is refused
        // here rather than discovered at refund time.
        var refundValidation = _addressValidator.Validate(network, request.RefundWalletAddress);
        if (!refundValidation.IsUsable)
            return Failure(AcceptTransactionStatus.InvalidWallet,
                TransactionErrorCodes.InvalidWalletAddress,
                $"refundWalletAddress fails {network} address validation (02 §12.3).",
                InvalidWalletDetails(network, refundValidation.Reason));

        // T156 verification (owner decision, SECURITY): an all-lowercase or
        // all-uppercase Ethereum address carries no EIP-55 checksum, so a typo
        // would send every refund to a stranger. The server asks for the same
        // explicit confirmation the profile write path asks for (T146) and does
        // not trust the client UI to have shown it. TRON never reaches this
        // branch (its validator is always Valid or unusable), so the field is
        // ignored there. Still before any write — a refused acceptance leaves
        // the listing open and allocates no deposit.
        if (refundValidation.Status == WalletAddressValidationStatus.ValidWithoutChecksum
            && request.ConfirmLowercase != true)
            return Failure(AcceptTransactionStatus.InvalidWallet,
                TransactionErrorCodes.InvalidWalletAddress,
                "The Ethereum refund address has no EIP-55 checksum (all lowercase or all uppercase); confirm it with confirmLowercase: true.",
                InvalidWalletDetails(network, refundValidation.Reason));

        var sanctions = await _sanctions.EvaluateAsync(
            network, refundValidation.CanonicalAddress!, cancellationToken);
        if (sanctions.IsMatch)
            return Failure(AcceptTransactionStatus.SanctionsMatch,
                TransactionErrorCodes.SanctionsMatch,
                $"refundWalletAddress matched sanctions list '{sanctions.MatchedList}'.");

        // ---------- Stage 4b: trade URL (T119a — 07 §7.6 md.2) ----------
        // Reuses the U17 parser (Skinora.Users) rather than a second
        // implementation: one host/path/partner/token contract for the whole
        // platform. A null result covers missing, empty and malformed input —
        // 07 §7.6 defines a single code for all of them.
        var parsedTradeUrl = _tradeUrlParser.Parse(request.SteamTradeUrl);
        if (parsedTradeUrl is null)
            return Failure(AcceptTransactionStatus.InvalidTradeUrl,
                TransactionErrorCodes.InvalidTradeUrl,
                "steamTradeUrl is missing or not a valid Steam trade URL (07 §7.6).");

        // T119a ownership cross-check (owner decision 2026-08-10 — not in
        // 07 §7.6). In P2P this field is the ONLY thing that decides where the
        // item goes: the seller's delivery CTA is built straight from it
        // (08 §2.2). A buyer submitting a third party's trade URL would send
        // the seller's item to a stranger while the escrowed money still flows
        // to the seller, and the Stage 5b hold probe — keyed on the buyer's own
        // SteamID — would silently answer for the wrong pair. So the URL must
        // resolve to the caller's own account.
        if (!IsOwnedByBuyer(parsedTradeUrl.Partner, buyer.SteamId))
            return Failure(AcceptTransactionStatus.InvalidTradeUrl,
                TransactionErrorCodes.InvalidTradeUrl,
                "steamTradeUrl does not belong to the accepting buyer's Steam account.");

        // ---------- Stage 5: refund-address cooldown (02 §12.3) ----------
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var cooldownHours = await ReadRefundCooldownHoursAsync(cancellationToken);
        // T146 — the cooldown is per network (02 §12.3, 06 §1.4): only a
        // recent change of the buyer's refund address ON THIS NETWORK blocks
        // acceptance.
        var refundAddressChangedAt = await _db.Set<UserWalletAddress>()
            .AsNoTracking()
            .Where(w => w.UserId == buyerId
                        && w.Network == network
                        && w.Type == WalletAddressType.REFUND)
            .Select(w => w.ChangedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (IsRefundCooldownActive(refundAddressChangedAt, cooldownHours, nowUtc))
            return Failure(AcceptTransactionStatus.WalletCooldownActive,
                TransactionErrorCodes.WalletChangeCooldownActive,
                "Refund-address cooldown is active (02 §12.3).");

        // ---------- Stage 5b: Mobile Authenticator (T119a — 07 §7.6 md.3) ----
        // Live probe, not the persisted User.MobileAuthenticatorVerified flag:
        // 07 §7.6 prescribes GetTradeHoldDurations at accept time, the flag is
        // only refreshed on the U17/A7 paths (which this buyer may never have
        // run), and a buyer who switched the authenticator off after their last
        // refresh would pass a flag check. Deliberately the LAST gate: it is the
        // only network call in the pipeline and the sidecar queues Steam at
        // 1 req/s, so a request already doomed by a cheaper rule never spends a
        // Steam round-trip. The token comes from the body's URL (validated just
        // above), not the profile — the buyer may have no saved trade URL.
        var hold = await _tradeHoldChecker.CheckAsync(
            buyer.SteamId, parsedTradeUrl.Token, cancellationToken);
        if (!hold.Available)
            // Fail-closed (08 §2.2): MA state unknown means the trade could
            // still land in Steam's 15-day escrow, which is exactly what the
            // P2P pivot removes. Surfaced as its own retryable code instead of
            // MOBILE_AUTHENTICATOR_REQUIRED — the buyer's authenticator may be
            // perfectly fine and telling them to "enable MA" would send them
            // after a problem they cannot fix. Mirrors 07 §7.6a confirm-ready.
            return Failure(AcceptTransactionStatus.SteamUnavailable,
                TransactionErrorCodes.SteamUnavailable,
                "Steam could not be queried to verify the Mobile Authenticator (08 §2.2).");
        if (!hold.Active)
            return Failure(AcceptTransactionStatus.MobileAuthenticatorRequired,
                TransactionErrorCodes.MobileAuthenticatorRequired,
                "Buyer's Steam Mobile Authenticator is not active (02 §9.1).");

        // ---------- Stage 5c: Steam trade eligibility (08 §2.2a) -------------
        // The probe above answers "how long would a trade be held", NOT "may
        // this account trade". A limited account and an account inside Steam's
        // 15-day wait both report a 0-second hold, which is exactly how the
        // 2026-09-02 rehearsal reached escrowed payment on a buyer who could
        // never receive the item. Runs AFTER the hold check on purpose: this
        // one spends the Steam Community budget (10/min, shared with delivery
        // verification), the hold check spends the Web API budget (60/min).
        var eligibility = await _steamTradeEligibility.EvaluateAsync(buyer, cancellationToken);
        switch (eligibility.Status)
        {
            case SteamTradeEligibilityStatus.Limited:
                return Failure(AcceptTransactionStatus.SteamAccountLimited,
                    TransactionErrorCodes.SteamAccountLimited,
                    "Buyer's Steam account is limited and cannot trade (08 §2.2a).");
            case SteamTradeEligibilityStatus.TooNew:
                return Failure(AcceptTransactionStatus.SteamAccountTooNew,
                    TransactionErrorCodes.SteamAccountTooNew,
                    $"Buyer's Steam account is inside Steam's {SteamTradeEligibilityChecker.SteamTradeEligibilityWaitDays}-day trade wait ({eligibility.RemainingDays} day(s) left).");
            case SteamTradeEligibilityStatus.Unknown:
                // Same transient treatment as an unavailable hold probe: the
                // buyer's account may be perfectly fine and a permanent-looking
                // rejection would send them after a problem they do not have.
                return Failure(AcceptTransactionStatus.SteamUnavailable,
                    TransactionErrorCodes.SteamUnavailable,
                    "Steam could not be queried to verify trade eligibility (08 §2.2a).");
        }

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
        transaction.BuyerRefundAddress = refundValidation.CanonicalAddress!;
        // Store the normalized form, never the raw input: the seller's delivery
        // link is generated from this column (08 §2.2), so it must be a single
        // canonical https/lowercase-host shape with the tracking parameters a
        // pasted Steam URL often carries stripped off.
        transaction.BuyerTradeUrl = parsedTradeUrl.Normalized;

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

        // T230 (⚠ PARA) — accepted during an outage or a maintenance: the
        // seller gets the whole confirm window, not what was left of the listing.
        FrozenPhaseWindow.Renew(transaction, nowUtc);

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

        // ---------- Stage 7: the buyer once more, outbox publish (T62/T78–T80 consume), save ----------
        // T227 (⚠ PARA) — Steam was asked since the buyer was looked up, and the
        // account may have been closed or suspended meanwhile. It is read again
        // with its row held until the commit, so a closing either counts this
        // transaction or is seen here (AccountRowLock, 02 §19). The seller's
        // account cannot close while the listing is open.
        var published = false;
        bool buyerMayTrade;
        try
        {
            buyerMayTrade = await AccountRowLock.WhileHeldAsync(
                _db,
                [buyerId],
                async (accounts, ct) =>
                {
                    if (accounts.GetValueOrDefault(buyerId) is not { MayTrade: true }) return false;

                    // Once: a repeated attempt saves the message already staged.
                    if (!published)
                    {
                        await _outbox.PublishAsync(
                            new BuyerAcceptedEvent(
                                EventId: Guid.NewGuid(),
                                TransactionId: transaction.Id,
                                SellerId: transaction.SellerId,
                                BuyerId: buyerId,
                                ItemName: transaction.ItemName,
                                AcceptedAt: transaction.AcceptedAt!.Value,
                                OccurredAt: nowUtc),
                            ct);
                        published = true;
                    }

                    await _db.SaveChangesAsync(ct);
                    return true;
                },
                cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // WP12 (T46) — OPEN_LINK first-comer race. Two concurrent accepts
            // both pass the CREATED state guard (Stage 2), both mutate the row
            // in their own tracked context, and both reach SaveChanges. The
            // RowVersion optimistic-concurrency token (AppDbContext
            // OnModelCreating) lets exactly one win; the loser's UPDATE matches
            // zero rows → DbUpdateConcurrencyException. Surface it as the same
            // 409 ALREADY_ACCEPTED the sequential guard (Stage 2) returns, not
            // an unhandled 500. Re-read the persisted status with a fresh
            // no-tracking query (the tracked entity is stale).
            var persistedStatus = await _db.Set<Transaction>()
                .AsNoTracking()
                .Where(t => t.Id == transactionId)
                .Select(t => (TransactionStatus?)t.Status)
                .FirstOrDefaultAsync(cancellationToken);
            if (persistedStatus == TransactionStatus.ACCEPTED)
                return Failure(AcceptTransactionStatus.AlreadyAccepted,
                    TransactionErrorCodes.AlreadyAccepted,
                    "Transaction has already been accepted.");

            // T231 — cancelled, held or timed out meanwhile: the other side won.
            // A conflict on any other row is not this case and stays an error.
            if (!TransactionRowConflict.Is(ex)) throw;
            _db.ChangeTracker.Clear();
            return Failure(AcceptTransactionStatus.InvalidStateTransition,
                TransactionErrorCodes.TransactionChangedConcurrently,
                "The transaction changed while it was being accepted; reload the page.");
        }

        if (!buyerMayTrade)
        {
            // Nothing was saved; what is staged must not be saved later either.
            _db.ChangeTracker.Clear();
            return Failure(AcceptTransactionStatus.BuyerNotFound,
                TransactionErrorCodes.AccountFlagged,
                "Buyer not found.");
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

    private async Task<int?> ReadRefundCooldownHoursAsync(CancellationToken cancellationToken)
    {
        var raw = await _db.Set<SystemSetting>()
            .AsNoTracking()
            .Where(s => s.Key == RefundCooldownKey && s.IsConfigured)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
            return parsed;
        return null;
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

    /// <summary>
    /// T119a — does <paramref name="partner"/> (SteamID32, already digit-only
    /// per <see cref="ITradeUrlParser"/>) resolve to
    /// <paramref name="buyerSteamId64"/>? The subtraction runs on the SteamID64
    /// side (guarded against underflow) rather than adding the offset to the
    /// attacker-supplied partner — the parser allows up to 20 digits there, and
    /// an addition could wrap around <see cref="ulong"/> into a false match.
    /// </summary>
    internal static bool IsOwnedByBuyer(string partner, string buyerSteamId64)
    {
        if (!ulong.TryParse(partner, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var partnerId32))
            return false;
        if (!ulong.TryParse(buyerSteamId64, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var buyerId64))
            return false;
        if (buyerId64 < SteamId64ToId32Offset) return false;
        return buyerId64 - SteamId64ToId32Offset == partnerId32;
    }

    private static bool IsRefundCooldownActive(DateTime? refundAddressChangedAt, int? cooldownHours, DateTime nowUtc)
    {
        if (!cooldownHours.HasValue || !refundAddressChangedAt.HasValue) return false;
        return nowUtc - refundAddressChangedAt.Value < TimeSpan.FromHours(cooldownHours.Value);
    }

    private static AcceptTransactionOutcome Failure(
        AcceptTransactionStatus status, string errorCode, string message, object? details = null)
        => new(status, Body: null, ErrorCode: errorCode, ErrorMessage: message, ErrorDetails: details);

    /// <summary>07 §1.3 — network failures carry <c>details.network</c>.</summary>
    private static object NetworkDetails(BlockchainNetwork network) => new { network = network.ToString() };

    /// <summary>
    /// 400 <c>INVALID_WALLET_ADDRESS</c> details, the same shape as the profile
    /// wallet endpoints (07 §5.3): <c>requiresConfirmation</c> is set only for
    /// <c>CHECKSUM_CONFIRMATION_REQUIRED</c>.
    /// </summary>
    private static object InvalidWalletDetails(BlockchainNetwork network, string? reason) => new
    {
        network = network.ToString(),
        reason = reason ?? WalletAddressRejectionReasons.InvalidFormat,
        requiresConfirmation = reason == WalletAddressRejectionReasons.ChecksumConfirmationRequired,
    };
}
