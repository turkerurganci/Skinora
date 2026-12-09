using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.History;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;

namespace Skinora.Transactions.Application.Lifecycle;

/// <summary>
/// T172g — 07 §7.6c implementation. The buyer saves a new trade link on a
/// transaction whose stored one Steam rejected; the invalid-link stamps are
/// cleared and a history row is written in the same unit of work.
/// </summary>
public sealed class BuyerTradeUrlUpdateService : IBuyerTradeUrlUpdateService
{
    /// <summary>
    /// History trigger label. Not a <see cref="TransactionTrigger"/>: the
    /// status does not change, so — like the genesis row and
    /// <c>AdminClearSettlement</c> — the row carries an explicit label with
    /// <c>PreviousStatus = NewStatus</c>.
    /// </summary>
    public const string HistoryTrigger = "BuyerTradeUrlUpdate";

    /// <summary>
    /// The states in which the stored link is still used: the seller's delivery
    /// link (PAYMENT_RECEIVED) and the partner-inventory reads (confirm-ready,
    /// delivery rounds, settlement — the latter running in ITEM_DELIVERED).
    /// Before ACCEPTED there is no buyer link; after ITEM_DELIVERED nothing
    /// reads it any more.
    /// </summary>
    private static readonly HashSet<TransactionStatus> UpdatableStates =
    [
        TransactionStatus.ACCEPTED,
        TransactionStatus.SELLER_CONFIRMED,
        TransactionStatus.PAYMENT_RECEIVED,
        TransactionStatus.ITEM_DELIVERED,
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly AppDbContext _db;
    private readonly ITradeUrlParser _tradeUrlParser;
    private readonly ITradeHoldChecker _tradeHoldChecker;
    private readonly ILogger<BuyerTradeUrlUpdateService> _logger;
    private readonly TimeProvider _clock;

    public BuyerTradeUrlUpdateService(
        AppDbContext db,
        ITradeUrlParser tradeUrlParser,
        ITradeHoldChecker tradeHoldChecker,
        ILogger<BuyerTradeUrlUpdateService> logger,
        TimeProvider clock)
    {
        _db = db;
        _tradeUrlParser = tradeUrlParser;
        _tradeHoldChecker = tradeHoldChecker;
        _logger = logger;
        _clock = clock;
    }

    public static bool IsUpdatableState(TransactionStatus status) => UpdatableStates.Contains(status);

    public async Task<UpdateBuyerTradeUrlOutcome> UpdateAsync(
        Guid buyerId,
        Guid transactionId,
        UpdateBuyerTradeUrlRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // ---------- Stage 1: load ----------
        var transaction = await _db.Set<Transaction>()
            .FirstOrDefaultAsync(t => t.Id == transactionId && !t.IsDeleted, cancellationToken);
        if (transaction is null)
            return Failure(UpdateBuyerTradeUrlStatus.NotFound,
                TransactionErrorCodes.TransactionNotFound,
                "Transaction not found.");

        // ---------- Stage 2: party guard (buyer only) ----------
        // Ahead of the state guard so a stranger learns nothing about the state.
        // The seller is refused too: the link decides where the item goes.
        if (transaction.BuyerId != buyerId)
            return Failure(UpdateBuyerTradeUrlStatus.NotAParty,
                TransactionErrorCodes.NotAParty,
                "Only the buyer can change the buyer's trade link (07 §7.6c).");

        // ---------- Stage 3: state + hold guard ----------
        if (!IsUpdatableState(transaction.Status))
            return Failure(UpdateBuyerTradeUrlStatus.InvalidStateTransition,
                TransactionErrorCodes.InvalidStateTransition,
                $"The buyer's trade link cannot be changed in state {transaction.Status} (07 §7.6c).");
        if (transaction.IsOnHold)
            return Failure(UpdateBuyerTradeUrlStatus.InvalidStateTransition,
                TransactionStateMachine.OnHoldErrorCode,
                "Transaction is under emergency hold (05 §4.5).");

        // ---------- Stage 4: format (07 §7.6 md.2 — same parser) ----------
        var parsed = _tradeUrlParser.Parse(request.TradeUrl);
        if (parsed is null)
            return Failure(UpdateBuyerTradeUrlStatus.InvalidTradeUrlFormat,
                TransactionErrorCodes.InvalidTradeUrl,
                "tradeUrl is missing or not a valid Steam trade URL (07 §7.6c).");

        // ---------- Stage 5: ownership (07 §7.6 md.2 — same rule) ----------
        // The link decides where the seller's item goes; a third party's link
        // would send it to a stranger while the money still flows to the seller.
        var buyerSteamId = await _db.Set<User>()
            .AsNoTracking()
            .Where(u => u.Id == buyerId)
            .Select(u => u.SteamId)
            .FirstOrDefaultAsync(cancellationToken);
        if (buyerSteamId is null
            || !TransactionAcceptanceService.IsOwnedByBuyer(parsed.Partner, buyerSteamId))
            return Failure(UpdateBuyerTradeUrlStatus.TradeUrlNotOwned,
                TransactionErrorCodes.InvalidTradeUrl,
                "tradeUrl does not belong to the buyer's Steam account.");

        // ---------- Stage 6: Mobile Authenticator (07 §7.6 md.3 — same probe) ----------
        // The token comes from the new link. Fail-closed like acceptance: an
        // unanswered probe is a retryable 503, not a claim about the buyer's MA.
        var hold = await _tradeHoldChecker.CheckAsync(buyerSteamId, parsed.Token, cancellationToken);
        if (!hold.Available)
            return Failure(UpdateBuyerTradeUrlStatus.SteamUnavailable,
                TransactionErrorCodes.SteamUnavailable,
                "Steam could not be queried to verify the Mobile Authenticator (08 §2.2).");
        if (!hold.Active)
            return Failure(UpdateBuyerTradeUrlStatus.MobileAuthenticatorRequired,
                TransactionErrorCodes.MobileAuthenticatorRequired,
                "Buyer's Steam Mobile Authenticator is not active (02 §9.1).");

        // ---------- Stage 7: write ----------
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var previousInvalidSince = transaction.BuyerTradeUrlInvalidSince;
        transaction.BuyerTradeUrl = parsed.Normalized;
        transaction.BuyerTradeUrlInvalidSince = null;
        transaction.BuyerTradeUrlInvalidNotifiedAt = null;

        // History row (06 §3.6). The link itself is not copied into the row:
        // its token grants access to the buyer's trade-offer inventory.
        TransactionHistoryRecorder.Record(
            _db, transaction, transaction.Status, HistoryTrigger,
            ActorType.USER, buyerId, nowUtc,
            additionalData: JsonSerializer.Serialize(new
            {
                PreviousLinkInvalidSince = previousInvalidSince,
            }, JsonOptions));

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // RowVersion: a background round (delivery / settlement) or another
            // request saved the row since it was read. Nothing was written; the
            // buyer retries against the fresh state.
            return Failure(UpdateBuyerTradeUrlStatus.InvalidStateTransition,
                TransactionStateMachine.RowVersionMismatchErrorCode,
                "The transaction changed while the trade link was being saved; try again.");
        }

        _logger.LogInformation(
            "Transaction {TransactionId}: buyer {BuyerId} saved a new trade link in {Status} "
            + "(link had been invalid since {InvalidSince})",
            transaction.Id, buyerId, transaction.Status, previousInvalidSince);

        return new UpdateBuyerTradeUrlOutcome(
            UpdateBuyerTradeUrlStatus.Updated,
            new UpdateBuyerTradeUrlResponse(
                Status: transaction.Status,
                TradeUrl: parsed.Normalized,
                UpdatedAt: nowUtc),
            ErrorCode: null,
            ErrorMessage: null);
    }

    private static UpdateBuyerTradeUrlOutcome Failure(
        UpdateBuyerTradeUrlStatus status, string errorCode, string message)
        => new(status, Body: null, ErrorCode: errorCode, ErrorMessage: message);
}
