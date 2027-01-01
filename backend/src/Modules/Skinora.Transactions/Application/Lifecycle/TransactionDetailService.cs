using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Blockchain;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Calculations;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.Transactions.Application.Lifecycle;

/// <summary>
/// T46 — 07 §7.5 read-path implementation. Single round-trip with
/// <see cref="EntityFrameworkQueryableExtensions.AsNoTracking{TEntity}"/>;
/// resolves both party records via a separate batched lookup. Conditional
/// sections (payment, sellerPayout, refund, dispute, holdInfo, flagInfo,
/// cancelInfo, paymentEvents, invitedInfo) are surfaced when the entity
/// state allows it; downstream tasks (T47/T49/T51/T54/T58/T59/T70+) fill
/// the remaining branches.
/// </summary>
public sealed class TransactionDetailService : ITransactionDetailService
{
    // States where the buyer may still cancel — i.e. before their money moves.
    // The seller's cancel window is wider (it includes PAYMENT_RECEIVED), so it
    // is evaluated separately in BuildAvailableActions (02 §7).
    private static readonly TransactionStatus[] _activeStatesForBuyerCancel =
    [
        TransactionStatus.CREATED,
        TransactionStatus.ACCEPTED,
        TransactionStatus.SELLER_CONFIRMED,
    ];

    /// <summary>T229 — <c>cancelInfo.refundStatus</c> when the payment's refund has no row yet.</summary>
    public const string RefundNotOpened = "NOT_OPENED";

    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;
    private readonly ITransactionDisputeSummaryProvider _disputeSummaries;
    private readonly INetworkFeeQuoteService _networkFees;
    private readonly IStablecoinContractRegistry _contracts;

    public TransactionDetailService(
        AppDbContext db,
        TimeProvider clock,
        ITransactionDisputeSummaryProvider disputeSummaries,
        INetworkFeeQuoteService networkFees,
        IStablecoinContractRegistry contracts)
    {
        _db = db;
        _clock = clock;
        _disputeSummaries = disputeSummaries;
        _networkFees = networkFees;
        _contracts = contracts;
    }

    public async Task<TransactionDetailOutcome> GetAsync(
        Guid transactionId,
        Guid? callerId,
        string? callerSteamId,
        CancellationToken cancellationToken)
    {
        var transaction = await _db.Set<Transaction>()
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == transactionId && !t.IsDeleted, cancellationToken);

        if (transaction is null)
            return new TransactionDetailOutcome(
                TransactionDetailStatus.NotFound,
                Body: null,
                ErrorCode: TransactionErrorCodes.TransactionNotFound,
                ErrorMessage: "Transaction not found.");

        // Resolve role (seller / buyer / non-party).
        // Non-party authenticated callers receive 403 NOT_A_PARTY (07 §7.5
        // hatalar). Public (callerId == null) callers receive the trimmed
        // public shape regardless of party. The "target buyer before
        // acceptance" case (02 §6.1, 03 §3.2 step 1) — STEAM_ID method, the
        // invited Steam ID can view the detail prior to accepting — is
        // resolved by Steam-ID match when BuyerId is still null.
        string? role = null;
        if (callerId.HasValue)
        {
            if (callerId.Value == transaction.SellerId)
            {
                role = "seller";
            }
            else if (callerId.Value == transaction.BuyerId)
            {
                role = "buyer";
            }
            else if (transaction.BuyerId is null
                && transaction.BuyerIdentificationMethod == BuyerIdentificationMethod.STEAM_ID
                && !string.IsNullOrEmpty(callerSteamId)
                && string.Equals(callerSteamId, transaction.TargetBuyerSteamId, StringComparison.Ordinal))
            {
                role = "buyer";
            }
            else
            {
                return new TransactionDetailOutcome(
                    TransactionDetailStatus.NotAParty,
                    Body: null,
                    ErrorCode: TransactionErrorCodes.NotAParty,
                    ErrorMessage: "Caller is not a party to this transaction.");
            }
        }

        return await BuildResponseAsync(transaction, role, prospectiveBuyer: false, cancellationToken);
    }

    public async Task<TransactionDetailOutcome> GetByInviteTokenAsync(
        string inviteToken,
        Guid? callerId,
        string? callerSteamId,
        CancellationToken cancellationToken)
    {
        // Defensive: an empty token would translate to "InviteToken IS NULL"
        // and match STEAM_ID rows — short-circuit to NotFound instead.
        if (string.IsNullOrEmpty(inviteToken))
            return new TransactionDetailOutcome(
                TransactionDetailStatus.NotFound,
                Body: null,
                ErrorCode: TransactionErrorCodes.TransactionNotFound,
                ErrorMessage: "Invitation not found.");

        var transaction = await _db.Set<Transaction>()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                t => t.InviteToken == inviteToken && !t.IsDeleted,
                cancellationToken);

        if (transaction is null)
            return new TransactionDetailOutcome(
                TransactionDetailStatus.NotFound,
                Body: null,
                ErrorCode: TransactionErrorCodes.TransactionNotFound,
                ErrorMessage: "Invitation not found.");

        // Invite role resolution (differs from the id path). The token is the
        // access grant: an authenticated holder who is not yet a party is a
        // prospective buyer while the invite is still joinable (CREATED, no
        // buyer) — 02 §6.2 first-comer. Spent / already-accepted invites fall
        // back to the trimmed public shape for non-parties so the FE renders
        // an "unavailable" surface instead of a bare 403.
        string? role;
        var prospectiveBuyer = false;
        if (!callerId.HasValue)
        {
            role = null;
        }
        else if (callerId.Value == transaction.SellerId)
        {
            role = "seller";
        }
        else if (callerId.Value == transaction.BuyerId)
        {
            role = "buyer";
        }
        else if (transaction.Status == TransactionStatus.CREATED && transaction.BuyerId is null)
        {
            role = "buyer";
            prospectiveBuyer = true;
        }
        else
        {
            role = null;
        }

        return await BuildResponseAsync(transaction, role, prospectiveBuyer, cancellationToken);
    }

    private async Task<TransactionDetailOutcome> BuildResponseAsync(
        Transaction transaction,
        string? role,
        bool prospectiveBuyer,
        CancellationToken cancellationToken)
    {
        // Single batched party lookup. Buyer FK is nullable until the buyer
        // accepts; we still want their snapshot once they do.
        var partyIds = new List<Guid> { transaction.SellerId };
        if (transaction.BuyerId.HasValue) partyIds.Add(transaction.BuyerId.Value);
        var parties = await _db.Set<User>()
            .AsNoTracking()
            .Where(u => partyIds.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                u.SteamId,
                u.SteamDisplayName,
                u.SteamAvatarUrl,
                u.SuccessfulTransactionRate,
                u.CompletedTransactionCount,
            })
            .ToListAsync(cancellationToken);

        var sellerRow = parties.First(p => p.Id == transaction.SellerId);
        var buyerRow = transaction.BuyerId.HasValue
            ? parties.FirstOrDefault(p => p.Id == transaction.BuyerId.Value)
            : null;

        if (role is null)
        {
            return BuildPublicResponse(transaction, sellerRow.SteamDisplayName);
        }

        // Authenticated view — full surface, role-specific availableActions.
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var sellerParty = new TransactionPartyDto(
            SteamId: sellerRow.SteamId,
            DisplayName: sellerRow.SteamDisplayName,
            AvatarUrl: sellerRow.SteamAvatarUrl,
            ReputationScore: ComputeReputation(sellerRow.SuccessfulTransactionRate),
            CompletedTransactionCount: sellerRow.CompletedTransactionCount);

        TransactionPartyDto? buyerParty = null;
        if (buyerRow is not null
            && transaction.Status != TransactionStatus.CREATED
            && transaction.Status != TransactionStatus.FLAGGED)
        {
            buyerParty = new TransactionPartyDto(
                SteamId: buyerRow.SteamId,
                DisplayName: buyerRow.SteamDisplayName,
                AvatarUrl: buyerRow.SteamAvatarUrl,
                ReputationScore: ComputeReputation(buyerRow.SuccessfulTransactionRate),
                CompletedTransactionCount: buyerRow.CompletedTransactionCount);
        }

        var item = new TransactionItemDto(
            AssetId: transaction.ItemAssetId,
            Name: transaction.ItemName,
            Type: transaction.ItemType,
            ImageUrl: transaction.ItemIconUrl,
            Wear: transaction.ItemExterior);

        var warningPercent = await TimeoutWarningThreshold.ReadPercentAsync(_db, cancellationToken);
        var timeout = BuildTimeout(transaction, nowUtc, warningPercent);

        // 04 §7 — in PAYMENT_RECEIVED the seller must send the item directly to
        // the buyer, so the CTA opens the buyer's own trade URL. No lookup is
        // needed: the platform no longer creates trade offers, it just hands the
        // seller a ready link (02 §2.2 step 6). Shown to the seller only — the
        // buyer has no action to take on Steam.
        var tradeOfferUrl = transaction.Status == TransactionStatus.PAYMENT_RECEIVED && role == "seller"
            ? transaction.BuyerTradeUrl
            : null;

        InviteInfoDto? invite = null;
        if (role == "seller"
            && transaction.Status == TransactionStatus.CREATED
            && transaction.BuyerId is null)
        {
            // 02 §6.1: registered Steam buyers get the public path; only
            // OPEN_LINK transactions surface the opaque invite URL.
            var url = transaction.InviteToken is null
                ? $"/transactions/{transaction.Id:D}"
                : $"/invite/{transaction.InviteToken}";
            invite = new InviteInfoDto(
                InviteUrl: url,
                BuyerRegistered: false,
                BuyerNotified: false);
        }

        FlagInfoDto? flag = null;
        if (transaction.Status == TransactionStatus.FLAGGED)
        {
            flag = new FlagInfoDto(
                FlagType: "PRICE_DEVIATION",
                Message: "İşleminiz incelemeye alındı. Sonuç size bildirilecektir.");
        }

        var refundRow = await LoadPaymentRefundAsync(transaction, cancellationToken);

        CancelInfoDto? cancel = null;
        if (transaction.CancelledAt.HasValue && transaction.CancelledBy.HasValue)
        {
            // WP2c — recover the status the flow stopped at from the recorded
            // transition INTO the current terminal state. Ordered newest-first
            // and matched on NewStatus so a transaction that passed through more
            // than one terminal state (cancelled, then refunded) reports the
            // step it is actually showing, not the first one it ever reached.
            var statusAtCancellation = await _db.Set<TransactionHistory>()
                .AsNoTracking()
                .Where(h => h.TransactionId == transaction.Id
                            && h.NewStatus == transaction.Status
                            && h.PreviousStatus != null)
                .OrderByDescending(h => h.CreatedAt)
                .ThenByDescending(h => h.Id)
                .Select(h => h.PreviousStatus)
                .FirstOrDefaultAsync(cancellationToken);

            cancel = new CancelInfoDto(
                CancelledBy: transaction.CancelledBy.Value.ToString(),
                Reason: transaction.CancelReason ?? string.Empty,
                CancelledAt: transaction.CancelledAt.Value,
                PaymentRefunded: refundRow?.Status == BlockchainTransactionStatus.CONFIRMED,
                StatusAtCancellation: statusAtCancellation?.ToString(),
                RefundStatus: refundRow is not null
                    ? PaymentEventProjector.RefundStatusOf(refundRow.Status)
                    : transaction.PaymentReceivedAt.HasValue ? RefundNotOpened : null);
        }

        HoldInfoDto? hold = null;
        if (transaction.IsOnHold)
        {
            var prev = transaction.PreviousStatusBeforeHold.HasValue
                ? ((TransactionStatus)transaction.PreviousStatusBeforeHold.Value).ToString()
                : transaction.Status.ToString();
            hold = new HoldInfoDto(
                PreviousStatus: prev,
                FrozenAt: transaction.EmergencyHoldAt ?? transaction.TimeoutFrozenAt ?? nowUtc,
                Message: "İşleminiz güvenlik incelemesi nedeniyle donduruldu. Süreç admin tarafından yönetilmektedir.");
        }

        // Prospective buyers (token holder, not yet a party) only get
        // canAccept — cancel/dispute belong to actual parties. Accept itself
        // stays id-based (POST /transactions/:id/accept), where the
        // acceptance service enforces the 02 §6.2 first-comer guard.
        var actions = prospectiveBuyer
            ? new AvailableActionsDto(
                CanAccept: !transaction.IsOnHold,
                CanConfirmReady: null,
                CanConfirmReceipt: null,
                CanCancel: null,
                CanDispute: null,
                DisputableTypes: null,
                CanEscalate: null,
                RequiresLogin: null)
            : BuildAuthenticatedActions(transaction, role!, nowUtc);

        var payment = await BuildPaymentAsync(transaction, role, cancellationToken);
        var (acceptedNetworks, networkQuotes) = await BuildNetworkChoiceAsync(transaction, cancellationToken);
        var sellerPayout = await BuildSellerPayoutAsync(transaction, role, cancellationToken);
        var refund = BuildRefund(refundRow, role);
        var dispute = await BuildDisputeAsync(transaction, role, cancellationToken);

        var dto = new TransactionDetailDto(
            Id: transaction.Id,
            Status: ProjectStatus(transaction),
            UserRole: role,
            Item: item,
            Price: MoneyFormat.Display(transaction.Price),
            Stablecoin: transaction.StablecoinType,
            CommissionRate: transaction.CommissionRate,
            // T144 — payable fields are whole-cent, so this is the 2-decimal
            // form; a pre-T144 row is shown in full instead of being rounded
            // into an amount validation would not accept.
            CommissionAmount: MoneyFormat.Display(transaction.CommissionAmount),
            TotalAmount: MoneyFormat.Display(transaction.TotalAmount),
            Seller: sellerParty,
            Buyer: buyerParty,
            Timeout: timeout,
            Payment: payment,        // T123 — SELLER_CONFIRMED+ deposit address (07 §7.5)
            SellerPayout: sellerPayout, // WP1 — COMPLETED seller view (07 §7.5)
            Refund: refund,          // WP2 — buyer payment-refund view (07 §7.5)
            CancelInfo: cancel,
            FlagInfo: flag,
            HoldInfo: hold,
            Dispute: dispute,        // WP6b (T133a-DisputeBlockNulls) — 07 §7.5
            InviteInfo: invite,
            PaymentEvents: await ProducePaymentEventsArrayAsync(transaction, cancellationToken),
            DeliveredBuyerAssetId: transaction.DeliveredBuyerAssetId,
            SteamTradeOfferUrl: tradeOfferUrl,
            BuyerInventoryVisible: BuildBuyerInventoryVisible(transaction, role),
            AvailableActions: actions,
            CreatedAt: transaction.CreatedAt,
            UpdatedAt: transaction.UpdatedAt,
            Network: transaction.Network?.ToString(),
            // T149 (07 §1.3, §7.5) — from acceptance on, the line fixed then
            // (2 decimals; "0.00" on Ethereum and on rows accepted before T149).
            NetworkFeeAmount: transaction.Network is null
                ? null
                : MoneyFormat.Display(transaction.NetworkFeeAmount ?? 0m),
            AcceptedNetworks: acceptedNetworks,
            NetworkQuotes: networkQuotes,
            BuyerTradeUrlInvalidSince: BuildBuyerTradeUrlInvalidSince(transaction, role));

        return new TransactionDetailOutcome(
            TransactionDetailStatus.Found,
            Body: dto,
            ErrorCode: null,
            ErrorMessage: null);
    }

    private TransactionDetailOutcome BuildPublicResponse(
        Transaction transaction,
        string sellerDisplayName)
    {
        // 07 §7.5 public sample: id, status, userRole=null, minimal item,
        // price, stablecoin, seller (display name only), availableActions
        // with requiresLogin=true.
        var dto = new TransactionDetailDto(
            Id: transaction.Id,
            Status: ProjectStatus(transaction),
            UserRole: null,
            Item: new TransactionItemDto(
                AssetId: null,
                Name: transaction.ItemName,
                Type: null,
                ImageUrl: transaction.ItemIconUrl,
                Wear: null),
            Price: MoneyFormat.Display(transaction.Price),
            Stablecoin: transaction.StablecoinType,
            CommissionRate: null,
            CommissionAmount: null,
            TotalAmount: null,
            Seller: new TransactionPartyDto(
                SteamId: null,
                DisplayName: sellerDisplayName,
                AvatarUrl: null,
                ReputationScore: null,
                CompletedTransactionCount: null),
            Buyer: null,
            Timeout: null,
            Payment: null,
            SellerPayout: null,
            Refund: null,
            CancelInfo: null,
            FlagInfo: null,
            HoldInfo: null,
            Dispute: null,
            InviteInfo: null,
            PaymentEvents: null,
            DeliveredBuyerAssetId: null,
            SteamTradeOfferUrl: null,
            // Party-only (T135): a visitor who is not yet a party has no
            // delivery obligation to be told about, and the readability of a
            // stranger's Steam inventory is not theirs to learn.
            BuyerInventoryVisible: null,
            AvailableActions: new AvailableActionsDto(
                CanAccept: false,
                CanConfirmReady: null,
                CanConfirmReceipt: null,
                CanCancel: null,
                CanDispute: null,
                DisputableTypes: null,
                CanEscalate: null,
                RequiresLogin: true),
            CreatedAt: null,
            UpdatedAt: null);

        return new TransactionDetailOutcome(
            TransactionDetailStatus.Found,
            Body: dto,
            ErrorCode: null,
            ErrorMessage: null);
    }

    private async Task<IReadOnlyList<PaymentEventDto>?> ProducePaymentEventsArrayAsync(
        Transaction transaction,
        CancellationToken cancellationToken)
    {
        // 07 §7.5: paymentEvents available from SELLER_CONFIRMED+ — that is the
        // first state where a deposit address exists and money can arrive.
        // Before then an empty array would imply "we have data, none to show";
        // we return null so the field is suppressed entirely.
        if (transaction.Status == TransactionStatus.CREATED
            || transaction.Status == TransactionStatus.FLAGGED
            || transaction.Status == TransactionStatus.ACCEPTED)
            return null;

        // T172i K2 — until T172i this returned an empty array unconditionally,
        // so an underpaid, refunded buyer still read "send 104.90 USDT" with no
        // word about the 84.90 that arrived and the 82.90 that went back (UI
        // tour 2026-12-11, K2). The events now come from the ledger.
        var events = await PaymentEventProjector.LoadAsync(
            _db,
            [new PaymentEventProjector.TransactionFacts(
                transaction.Id, transaction.PaymentReceivedAt, transaction.CancelledAt)],
            cancellationToken,
            _contracts);
        return events[transaction.Id];
    }

    private static TransactionTimeoutDto? BuildTimeout(Transaction transaction, DateTime nowUtc, int warningPercent)
    {
        // 07 §7.5 timeout block — surfaced when an active deadline is in
        // play. Terminal states (COMPLETED, CANCELLED_*) hide the block.
        if (IsTerminal(transaction.Status)) return null;

        var (type, expiresAt) = transaction.Status switch
        {
            TransactionStatus.CREATED when transaction.AcceptDeadline.HasValue
                => ("accept", transaction.AcceptDeadline.Value),
            TransactionStatus.ACCEPTED when transaction.SellerConfirmDeadline.HasValue
                => ("seller_confirm", transaction.SellerConfirmDeadline.Value),
            TransactionStatus.SELLER_CONFIRMED when transaction.PaymentDeadline.HasValue
                => ("payment", transaction.PaymentDeadline.Value),
            TransactionStatus.PAYMENT_RECEIVED when transaction.DeliveryDeadline.HasValue
                => ("delivery", transaction.DeliveryDeadline.Value),

            // ITEM_DELIVERED carries the settlement countdown instead of a
            // timeout: nothing gets cancelled when it elapses, the payout
            // simply becomes eligible for its final check (02 §4.5.1).
            TransactionStatus.ITEM_DELIVERED when transaction.PayoutEligibleAt.HasValue
                => ("settlement", transaction.PayoutEligibleAt.Value),

            _ => (string.Empty, default(DateTime)),
        };

        if (string.IsNullOrEmpty(type)) return null;

        // T226 — the settlement window has no freeze (05 §4.4): a maintenance stamp
        // on a delivered transaction stored a remainder of 0 and says nothing about
        // it. Only an emergency hold shows here (07 §7.5), with the real time left.
        var isSettlement = transaction.Status == TransactionStatus.ITEM_DELIVERED;
        var frozen = transaction.TimeoutFrozenAt.HasValue && (!isSettlement || transaction.IsOnHold);
        var remaining = frozen && !isSettlement
            ? transaction.TimeoutRemainingSeconds ?? 0
            : Math.Max(0, (int)Math.Floor((expiresAt - nowUtc).TotalSeconds));

        return new TransactionTimeoutDto(
            Type: type,
            ExpiresAt: expiresAt,
            RemainingSeconds: remaining,
            WarningThresholdPercent: warningPercent,
            Frozen: frozen,
            FrozenReason: frozen ? transaction.TimeoutFreezeReason?.ToString() : null,
            FrozenAt: frozen ? transaction.TimeoutFrozenAt : null);
    }

    private static AvailableActionsDto BuildAuthenticatedActions(
        Transaction transaction,
        string role,
        DateTime nowUtc)
    {
        // EMERGENCY_HOLD freeze — every action becomes false (07 §7.5).
        if (transaction.IsOnHold)
        {
            return new AvailableActionsDto(
                CanAccept: false,
                CanConfirmReady: false,
                CanConfirmReceipt: false,
                CanCancel: false,
                CanDispute: false,
                DisputableTypes: Array.Empty<DisputeType>(),
                CanEscalate: false,
                RequiresLogin: null);
        }

        // 07 §7.5 / 03 §3.2 — canAccept = eligible buyer + still CREATED. role
        // is only ever "buyer" for an eligible viewer (the named BuyerId, or the
        // STEAM_ID-target pre-acceptance match — see role resolution above), so
        // it already encodes the "Steam ID eşleşiyor" gate. A registered STEAM_ID
        // buyer has BuyerId set at create time (TransactionCreationService);
        // gating on BuyerId-is-null wrongly disabled their Accept button even
        // though the accept endpoint (party guard) admits them. The IsOnHold
        // early-return above keeps held transactions at all-false.
        var canAccept = role == "buyer"
            && transaction.Status == TransactionStatus.CREATED;

        // 02 §7 — cancel rights are asymmetric once money is in escrow. The
        // buyer loses the right the moment they pay; the seller keeps it,
        // because they may still decide not to send. Closing the seller's route
        // would not protect the buyer — the seller would simply sit out the
        // deadline and the buyer would wait longer for the same refund.
        var canCancel = role switch
        {
            "buyer" => _activeStatesForBuyerCancel.Contains(transaction.Status)
                       && transaction.PaymentReceivedAt is null,
            "seller" => _activeStatesForBuyerCancel.Contains(transaction.Status)
                        || transaction.Status == TransactionStatus.PAYMENT_RECEIVED,
            _ => false,
        };

        // 03 §2.3 — the seller confirms readiness before the deposit address is
        // revealed to the buyer.
        var canConfirmReady = role == "seller"
            && transaction.Status == TransactionStatus.ACCEPTED;

        // 03 §3.5 — the buyer's own confirmation is sufficient delivery proof.
        var canConfirmReceipt = role == "buyer"
            && transaction.Status == TransactionStatus.PAYMENT_RECEIVED;

        // WP5 (T58-canDisputeEnvelopeBit) — per-type eligibility from the shared
        // matrix; CanDispute stays as the any-type convenience bit. The duplicate
        // -type guard (already-opened types) is enforced by the open endpoint.
        var disputableTypes = role == "buyer" && !transaction.HasActiveDispute
            ? DisputeEligibility.DisputableTypesFor(transaction.Status)
            : Array.Empty<DisputeType>();
        var canDispute = disputableTypes.Count > 0;

        // canEscalate only meaningful once a dispute exists and auto-check
        // completed; T58 is the producer of this signal — false until then.
        var canEscalate = false;

        return new AvailableActionsDto(
            CanAccept: canAccept,
            CanConfirmReady: canConfirmReady,
            CanConfirmReceipt: canConfirmReceipt,
            CanCancel: canCancel,
            CanDispute: canDispute,
            DisputableTypes: disputableTypes,
            CanEscalate: canEscalate,
            RequiresLogin: null);
    }

    /// <summary>
    /// 07 §7.1/§7.5 status projection. EMERGENCY_HOLD is not a
    /// <see cref="TransactionStatus"/> value — it is the overlay surfaced when
    /// <c>IsOnHold=true</c> sits on top of any active state (06 §2.20, 04 §7.3).
    /// Mirrors <c>TransactionListService.ProjectStatus</c> so the detail surface
    /// (hold banner + frozen action panel, keyed off status=="EMERGENCY_HOLD")
    /// fires per 04 §7.3. Applied on both the authenticated and public paths.
    /// </summary>
    private static string ProjectStatus(Transaction transaction) =>
        transaction.IsOnHold ? "EMERGENCY_HOLD" : transaction.Status.ToString();

    private static bool IsTerminal(TransactionStatus status) =>
        status == TransactionStatus.COMPLETED
        || status == TransactionStatus.CANCELLED_TIMEOUT
        || status == TransactionStatus.CANCELLED_SELLER
        || status == TransactionStatus.CANCELLED_BUYER
        || status == TransactionStatus.CANCELLED_ADMIN;

    /// <summary>
    /// T123 — the 07 §7.5 <c>payment</c> block: the deposit address the buyer
    /// pays into.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The gate is the seller's readiness confirmation (see
    /// <see cref="HasReachedPaymentWindow"/>), which is the whole point of
    /// 03 §2.3: the address is allocated at acceptance (the allocator runs there
    /// so it can be retried by <c>EnsurePaymentAddressJob</c>), but revealing
    /// it before the seller re-confirms would let a buyer pay into a stale
    /// listing whose item has since been sold. Allocation and disclosure are
    /// separate events, and only the second one is a product promise.
    /// </para>
    /// <para>
    /// The gate is keyed on the milestone stamp rather than on a status name.
    /// 07 §7.5 states the condition as "SELLER_CONFIRMED'dan itibaren" — the
    /// first state in which money may arrive — which is the same mapping
    /// <see cref="ProducePaymentEventsArrayAsync"/> applies to the sibling
    /// <c>paymentEvents</c> block.
    /// </para>
    /// <para>
    /// Party-only: <paramref name="role"/> is null for public/prospective
    /// viewers, and a deposit address handed to a stranger is an invitation to
    /// phish the buyer with it. <c>status</c>/<c>txHash</c>/<c>confirmedAt</c>
    /// are read off the BUYER_PAYMENT row (WP6b) and stay null until a
    /// transfer is actually seen — the three together mean "nothing has
    /// arrived", which is not the same as "0 received".
    /// </para>
    /// </remarks>
    /// <summary>
    /// WP6b (T133a-DisputeBlockNulls) — the 07 §7.5 <c>dispute</c> summary.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Contract-defined since T58 and hardcoded null until now, so a party
    /// with an open dispute got a detail response that denied it existed.
    /// </para>
    /// <para>
    /// Party-only, like the payment block: a dispute is a private matter
    /// between the two sides and an admin.
    /// </para>
    /// <para>
    /// <c>canSubmitTxHash</c> and <c>canEscalate</c> are DERIVED from the
    /// dispute's own state rather than re-run through the auto-checkers. They
    /// mirror the guards the endpoints actually enforce — <c>submit-txhash</c>
    /// requires a PAYMENT dispute still in <c>OPEN</c> (DisputeService stage
    /// 2+3), and <c>escalate</c> refuses <c>ESCALATED</c> and <c>CLOSED</c>.
    /// Re-running an auto-check from a read path would be both expensive and
    /// misleading: the checker is what a POST runs, and its answer belongs to
    /// that moment, not to every page load.
    /// </para>
    /// </remarks>
    /// <summary>
    /// WP6b (T133a-DisputeBlockNulls) — the 07 §7.5 <c>dispute</c> summary.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Contract-defined since T58 and hardcoded null until now, so a party
    /// with an open dispute got a detail response that denied it existed.
    /// </para>
    /// <para>
    /// Party-only, like the payment block: a dispute is a private matter
    /// between the two sides and an admin. The lookup goes through
    /// <see cref="ITransactionDisputeSummaryProvider"/> because the entity
    /// belongs to <c>Skinora.Disputes</c>, which already references this
    /// module — reaching the other way would close a project cycle.
    /// </para>
    /// </remarks>
    private async Task<DisputeSummaryDto?> BuildDisputeAsync(
        Transaction transaction,
        string? role,
        CancellationToken cancellationToken)
    {
        if (role is null) return null;
        return await _disputeSummaries.GetLatestAsync(transaction.Id, cancellationToken);
    }
    /// <summary>
    /// T147 (07 §1.3, §7.5) — before acceptance, the networks the listing
    /// accepts and what the buyer would pay on each. Party / prospective-buyer
    /// surfaces only (the public shape stays trimmed). Null once a network is
    /// chosen: from then on the top-level <c>network</c> field answers.
    /// </summary>
    private async Task<(IReadOnlyList<string>? Accepted, IReadOnlyList<NetworkQuoteDto>? Quotes)> BuildNetworkChoiceAsync(
        Transaction transaction,
        CancellationToken cancellationToken)
    {
        if (transaction.Network is not null) return (null, null);

        var networks = await _db.Set<TransactionNetworkOption>()
            .AsNoTracking()
            .Where(o => o.TransactionId == transaction.Id)
            .Select(o => o.Network)
            .ToListAsync(cancellationToken);
        if (networks.Count == 0) return (null, null);

        networks.Sort();
        // T149 (11 §F8 K8) — per network, the line the buyer would pay and the
        // total with it: TRON's network fee line from the same (cached)
        // estimate acceptance will fix it from, Ethereum's 0. Before acceptance
        // TotalAmount is price + commission.
        var quotes = new List<NetworkQuoteDto>(networks.Count);
        // T169 — a network whose own minimum the price misses is still listed
        // (the listing accepts it) but marked unavailable: acceptance refuses it.
        var minimums = await NetworkMinimumPrice.ReadAsync(_db, cancellationToken);
        foreach (var network in networks)
        {
            var fee = await _networkFees.GetBuyerNetworkFeeAsync(
                network, transaction.StablecoinType, cancellationToken);
            var below = NetworkMinimumPrice.IsBelow(transaction.Price, network, minimums, out var minimum);
            quotes.Add(new NetworkQuoteDto(
                network.ToString(),
                MoneyFormat.Display(fee.Amount),
                MoneyFormat.Display(transaction.TotalAmount + fee.Amount),
                UnavailableReason: below ? TransactionErrorCodes.NetworkMinAmountNotMet : null,
                MinAmount: below ? MoneyFormat.Display(minimum) : null));
        }
        return (networks.Select(n => n.ToString()).ToList(), quotes);
    }

    private async Task<TransactionPaymentDto?> BuildPaymentAsync(
        Transaction transaction,
        string? role,
        CancellationToken cancellationToken)
    {
        if (role is null || !HasReachedPaymentWindow(transaction))
            return null;

        // Soft-deleted rows are already excluded by the global query filter, so
        // no explicit IsDeleted predicate here (it would only duplicate itself
        // in the generated SQL).
        var address = await _db.Set<PaymentAddress>()
            .AsNoTracking()
            .Where(p => p.TransactionId == transaction.Id)
            .Select(p => new { p.Address, p.ExpectedAmount, p.ExpectedToken, p.Network })
            .FirstOrDefaultAsync(cancellationToken);

        // Allocation is asynchronous and retried by EnsurePaymentAddressJob, so
        // a missing row is a transient gap rather than an error state. Omitting
        // the block is the honest answer: an empty-string address would be
        // rendered as something payable.
        if (address is null) return null;

        // WP6b (T133a-PaymentDetailNulls) — 07 §7.5 promises status / txHash /
        // confirmedAt and all three were hardcoded null, so a buyer who had
        // already paid saw a payment block that looked like nothing had
        // arrived. They come from the BUYER_PAYMENT row.
        //
        // Newest first: a transaction can accumulate more than one incoming row
        // (the multi-payment and late-payment paths both write one), and the
        // block describes the payment the flow is currently standing on.
        var payment = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(b => b.TransactionId == transaction.Id
                        && b.Type == BlockchainTransactionType.BUYER_PAYMENT)
            .OrderByDescending(b => b.CreatedAt)
            .ThenByDescending(b => b.Id)
            .Select(b => new { b.Status, b.TxHash, b.ConfirmedAt })
            .FirstOrDefaultAsync(cancellationToken);

        return new TransactionPaymentDto(
            // Stored canonical (EVM lowercase); shown EIP-55 (06 §1.4).
            Address: BlockchainAddress.ToDisplay(address.Address)!,
            // T144 — the amount the buyer sends; validation compares the
            // received amount against this exact value (no tolerance).
            ExpectedAmount: MoneyFormat.Display(address.ExpectedAmount),
            Stablecoin: address.ExpectedToken,
            // T156 (07 §1.3, §7.5) — the machine value ("TRON" / "ETHEREUM"):
            // the label and the explorer link are built by the client. Read
            // from the deposit row itself — the network this address lives on
            // is the one the buyer must send on (the allocator never hands out
            // a deposit of another network, T147 decision xiii).
            Network: address.Network.ToString(),
            // Still null before anything arrives — the three fields together
            // mean "no transfer seen yet", which is different from "0 received".
            Status: payment?.Status.ToString(),
            TxHash: payment?.TxHash,
            ConfirmedAt: payment?.ConfirmedAt);
    }

    /// <summary>
    /// Has the payment window been opened for this transaction (03 §2.3 step 4)?
    /// </summary>
    /// <remarks>
    /// <para>
    /// Keyed on <c>SellerReadyConfirmedAt</c> rather than on a set of statuses,
    /// because the milestone stamp is the literal record of the gate 03 §2.3
    /// describes: the address becomes visible when — and only when — the seller
    /// has confirmed readiness.
    /// </para>
    /// <para>
    /// A status set would get the cancelled states wrong in both directions. The
    /// deposit address is allocated at acceptance, so a transaction that timed out
    /// while still CREATED already has one; listing CANCELLED_TIMEOUT would
    /// disclose an address whose window never opened. Dropping the cancelled
    /// states instead would hide it from a buyer whose late transfer needs
    /// matching against exactly that address (03 §5.4). The stamp handles both:
    /// 06 §3.5 keeps milestone fields cumulative across cancellation, so it
    /// survives a post-window cancel and stays NULL for a pre-window one.
    /// </para>
    /// </remarks>
    private static bool HasReachedPaymentWindow(Transaction transaction) =>
        transaction.SellerReadyConfirmedAt.HasValue;

    /// <summary>
    /// T172g (07 §7.6c) — the invalid-link stamp, for the buyer only and only
    /// where the buyer can act on it (the states the update endpoint accepts):
    /// the page shows the warning together with the form, and a warning without
    /// a working form would be a dead end.
    /// </summary>
    private static DateTime? BuildBuyerTradeUrlInvalidSince(Transaction transaction, string? role)
    {
        if (role != "buyer" || transaction.IsOnHold) return null;
        if (!BuyerTradeUrlUpdateService.IsUpdatableState(transaction.Status)) return null;
        return transaction.BuyerTradeUrlInvalidSince;
    }

    /// <summary>
    /// T135 — the 07 §7.5 <c>buyerInventoryVisible</c> flag: whether the
    /// 02 §9.2 inventory-evidence path is open for this transaction.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The stored signal is <c>BuyerBaselineCapturedAt</c>. 06 §3.5 makes its
    /// NULL-ness the carrier of the fact — <see cref="TransactionReadinessService"/>
    /// leaves all four baseline columns NULL when the read failed rather than
    /// writing zeros — so the projection is a null-check, not a second copy of
    /// the decision. Nothing else in the system writes that column, so the flag
    /// cannot drift away from the reality the evidence engine sees.
    /// </para>
    /// <para>
    /// Gated on <see cref="HasReachedPaymentWindow"/>, deliberately the SAME
    /// milestone stamp the sibling <c>payment</c> block uses and not a status
    /// name. Two consequences, both wanted: before the seller confirms the
    /// field is suppressed (the buyer's inventory has never been read — "not
    /// known yet" must not be reported as "visible"), and after a cancellation
    /// the answer stays put, because the read really did happen and a dispute
    /// or an admin may still need to know which evidence path existed.
    /// </para>
    /// <para>
    /// Party-only: <paramref name="role"/> is null for the public and
    /// prospective-buyer envelopes, which get no flag at all.
    /// </para>
    /// </remarks>
    private static bool? BuildBuyerInventoryVisible(Transaction transaction, string? role)
    {
        if (role is null || !HasReachedPaymentWindow(transaction)) return null;
        return transaction.BuyerBaselineCapturedAt.HasValue;
    }

    private async Task<SellerPayoutDto?> BuildSellerPayoutAsync(
        Transaction transaction,
        string? role,
        CancellationToken cancellationToken)
    {
        // 07 §7.5 — the seller payout breakdown is surfaced only in the
        // seller's view of a COMPLETED transaction.
        if (role != "seller" || transaction.Status != TransactionStatus.COMPLETED)
            return null;

        var payout = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(b => b.TransactionId == transaction.Id
                && b.Type == BlockchainTransactionType.SELLER_PAYOUT)
            .OrderByDescending(b => b.ConfirmedAt ?? b.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (payout is null) return null;

        var split = FinancialCalculator.ReconstructSellerPayoutSplit(
            transaction.Price, payout.Amount, payout.GasFee);

        return new SellerPayoutDto(
            GrossAmount: FormatMoney(split.GrossAmount),
            GasFee: FormatMoney(split.TotalGasFee),
            GasFeeFromCommission: FormatMoney(split.GasFeeFromCommission),
            GasFeeFromSeller: FormatMoney(split.GasFeeFromSeller),
            NetAmount: FormatMoney(split.NetAmount),
            WalletAddress: payout.ToAddress,
            TxHash: payout.TxHash ?? string.Empty,
            SentAt: payout.ConfirmedAt ?? payout.CreatedAt);
    }

    /// <summary>
    /// The newest refund of the accepted payment (<c>BUYER_REFUND</c>), or
    /// <c>null</c>. Both the <c>refund</c> block and <c>cancelInfo</c> speak from
    /// this one row (T229), so they cannot contradict each other.
    /// </summary>
    private Task<BlockchainTransaction?> LoadPaymentRefundAsync(
        Transaction transaction, CancellationToken cancellationToken) =>
        _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .Where(b => b.TransactionId == transaction.Id
                && b.Type == BlockchainTransactionType.BUYER_REFUND)
            .OrderByDescending(b => b.ConfirmedAt ?? b.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    private static RefundDto? BuildRefund(BlockchainTransaction? refund, string? role)
    {
        // WP2 / 07 §7.5 — the refund breakdown is surfaced in the buyer's view
        // once a payment refund (BUYER_REFUND) has been queued for a cancelled
        // transaction. Reconstructed from the row exactly as the admin detail
        // does (AdminTransactionQueryService.BuildRefundDetail): the gas
        // estimate was snapshotted onto GasFee, so originalAmount = Amount +
        // GasFee = the refund base the consumer used (02 §4.6, T149
        // FinancialCalculator.CalculateRefundableTotal): TotalAmount while the
        // deposit has not been swept (the TRON network fee line returned in
        // full), TotalAmount − NetworkFeeAmount once the sweep has run (the
        // line was spent on it; price and commission still in full). TxHash /
        // RefundedAt stay null until the dispatcher broadcasts and the
        // confirmation job finalises on chain.
        if (role != "buyer" || refund is null)
            return null;

        var gasFee = refund.GasFee ?? 0m;
        return new RefundDto(
            OriginalAmount: FormatMoney(refund.Amount + gasFee),
            GasFee: FormatMoney(gasFee),
            NetRefundAmount: FormatMoney(refund.Amount),
            RefundAddress: refund.ToAddress,
            TxHash: refund.TxHash,
            RefundedAt: refund.ConfirmedAt);
    }

    private static decimal? ComputeReputation(decimal? successRate)
    {
        // 06 §3.1 / T43 closure: composite score is
        // ROUND(SuccessfulTransactionRate × 5, 1, ToZero). Threshold gating
        // (account age + completed-tx count) is enforced by T43's read path
        // wherever the score is exposed publicly; for the detail endpoint we
        // fall back to null when no rate is denormalized yet, mirroring the
        // T33 user-profile contract (rate=null ⇒ reputationScore=null).
        if (!successRate.HasValue) return null;
        return Math.Round(successRate.Value * 5m, 1, MidpointRounding.ToZero);
    }

    // Informational, chain-measured amounts (gas fees, refund nets, payout
    // breakdown) — rounded to 2 decimals for display (07 §2.8). Amounts the
    // buyer must send use MoneyFormat.Display, which never rounds (T144).
    private static string FormatMoney(decimal value) =>
        value.ToString("0.00", CultureInfo.InvariantCulture);
}
