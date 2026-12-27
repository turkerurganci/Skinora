using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;

namespace Skinora.Transactions.Application.Settlement;

/// <summary>
/// T129 / T172g — default <see cref="ISettlementVerificationService"/>. Answers
/// 03 §2.4 step 2 ("ödeme yapılmadan hemen önce: item hâlâ alıcıda mı ve artık
/// geri alınamaz mı?") from the item's TRACE in the buyer's trade-offer partner
/// inventory.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the trace and not the public inventory (T172g).</b> Steam's Trade
/// Protection (July 2025) keeps a received item out of the public inventory
/// for 7 days, in a "Trade-protected Items" context (16) only the owner — and,
/// as measured on 2026-12-08, any session reading the partner inventory — can
/// see. The T129 routes (the buyer's asset id, else a class count) read the
/// public inventory: during protection they saw nothing (S18 escalated as
/// <c>SETTLEMENT_AMBIGUOUS_DEPARTURE</c> on 2026-12-05), and afterwards a copy
/// of the same skin could pass for the delivered one. The trace names the item
/// itself, and the context it sits in says whether the trade can still be
/// reversed. The decision rule is <see cref="SettlementTraceDecision"/>.
/// </para>
/// <para>
/// <b>Why the seller's side is read at all</b> (T129, unchanged in spirit): when
/// the item is not with the buyer, a reversal (item back with the SELLER) and
/// an onward sale must be told apart before anyone is refunded or flagged. The
/// seller's side is read only then, and a reversal is claimed only when the
/// departure from the seller was observed (delivery round) or the trace was
/// seen at the buyer — otherwise the seller may simply never have sent THIS
/// item, and the case is ambiguous.
/// </para>
/// <para>
/// <b>What this service never does.</b> It never converts an unreadable
/// inventory into a finding (08 §2.3) and never returns a verdict that moves
/// money on partial information. It mutates exactly three decision columns,
/// <c>SettlementUnprotectedFirstSeenAt</c>, <c>SettlementAnomalySeenAt</c>
/// (an anomaly escalates only when it lasts —
/// <see cref="SettlementTraceDecision.ConfirmAnomaly"/>) and
/// <c>SettlementSightingsCompletedAt</c> (T172r), and appends observation rows;
/// the job saves.
/// </para>
/// <para>
/// <b>Before <c>PayoutEligibleAt</c> (T172r).</b> The job may ask up to ten
/// minutes early. Such a round answers <c>Pending</c> or <c>Inconclusive</c>
/// and nothing else; what it learned is kept in the three columns.
/// </para>
/// </remarks>
public sealed class SettlementVerificationService : ISettlementVerificationService
{
    private readonly AppDbContext _db;
    private readonly ISteamInventoryReader _inventory;
    private readonly ILogger<SettlementVerificationService> _logger;
    private readonly ITradeUrlParser? _tradeUrlParser;
    private readonly IOutboxService? _outbox;
    private readonly ISettlementSettingsProvider? _settings;
    private readonly TimeProvider _clock;

    public SettlementVerificationService(
        AppDbContext db,
        ISteamInventoryReader inventory,
        ILogger<SettlementVerificationService> logger,
        // T172g — optional so constructions in tests stay short. Without a
        // parser the buyer's partner inventory reads as unreadable
        // (fail-closed); without settings the seeded defaults apply.
        ITradeUrlParser? tradeUrlParser = null,
        IOutboxService? outbox = null,
        ISettlementSettingsProvider? settings = null,
        TimeProvider? clock = null)
    {
        _db = db;
        _inventory = inventory;
        _logger = logger;
        _tradeUrlParser = tradeUrlParser;
        _outbox = outbox;
        _settings = settings;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<SettlementVerificationResult> VerifyAsync(
        Transaction transaction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        // ---- Questions that need no read (asked first, they never change) ----
        if (transaction.ItemTraceKey is not { } traceKey)
            return Result(SettlementVerdict.Untraceable,
                "İşlemde eşya izi yok (T172g öncesi ilan ya da sertifikasız eşya) — takas korumasında "
                + "teslimin sürdüğü doğrulanamaz; karar admin'de (sahip kararı S2).");

        if (transaction.BuyerTraceAlreadyHeldAt is not null)
            return Result(SettlementVerdict.TraceAlreadyHeld,
                "Eşyanın izi hazır-onayındaki tabanda alıcıda zaten vardı — 'hâlâ alıcıda' ile "
                + "'hep oradaydı' ayırt edilemez; otomatik mutabakat kapalı (kabul kriteri 4).");

        if (transaction.BuyerTraceBaselineAt is null)
            return Result(SettlementVerdict.NoDeliveryReference,
                "Alıcının teklif listesi tabanı hiç alınmadı — iz karşılaştırmasının referansı yok (06 §3.5).");

        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var payoutEligibleAt = transaction.PayoutEligibleAt ?? nowUtc;

        // T172r — both sightings came in before PayoutEligibleAt. That already
        // proved the trade can no longer be reversed; the buyer is free to move
        // the item since, so another read could only turn a proven delivery into
        // an ambiguous departure.
        if (transaction.SettlementSightingsCompletedAt is { } completedAt)
        {
            var completedDetail =
                $"Eşya alıcının açık bağlamında (2) iki ayrı okumada görüldü ({transaction.SettlementUnprotectedFirstSeenAt:O} "
                + $"ve {completedAt:O}) — koruma ödeme zamanından önce bitti, yeniden okunmadı.";
            return nowUtc < payoutEligibleAt
                ? Result(SettlementVerdict.Pending, completedDetail, buyerHolds: true)
                : Result(SettlementVerdict.Verified, completedDetail, buyerHolds: true);
        }

        var settings = _settings is null
            ? new SettlementSettings(
                SettlementSettingsProvider.DefaultSettlementDays,
                SettlementSettingsProvider.DefaultUnreadableEscalationHours,
                ReversalAutoRefundEnabled: false)
            : await _settings.GetAsync(cancellationToken);

        // ---------- Buyer side ----------
        var buyerSteamId = transaction.BuyerId is { } buyerId
            ? await ResolveSteamIdAsync(buyerId, cancellationToken)
            : null;
        var buyerToken = _tradeUrlParser?.Parse(transaction.BuyerTradeUrl)?.Token;

        PartnerTraceReadResult buyerRead;
        if (buyerSteamId is null || string.IsNullOrEmpty(buyerToken))
        {
            _logger.LogWarning(
                "Transaction {TransactionId}: the buyer's Steam id or trade token could not be resolved — "
                + "settlement reads as unreadable (08 §2.4.1)", transaction.Id);
            buyerRead = PartnerTraceReadResult.Unreadable("NO_BUYER_TOKEN");
        }
        else
        {
            buyerRead = await _inventory.ReadPartnerTraceAsync(buyerSteamId, buyerToken, traceKey, cancellationToken);
        }

        PartnerTraceRecording.RecordObservation(
            _db, transaction, PartnerInventoryObservationPhase.Settlement, buyerRead, traceKey, nowUtc);

        if (buyerRead.Outcome == PartnerTraceReadOutcome.InvalidLink && _outbox is not null)
            await PartnerTraceRecording.MarkBuyerTradeUrlInvalidAsync(_outbox, transaction, nowUtc, cancellationToken);

        var rawStep = SettlementTraceDecision.Decide(
            unprotectedFirstSeenAt: transaction.SettlementUnprotectedFirstSeenAt,
            read: buyerRead,
            nowUtc: nowUtc,
            secondSightingMinutes: settings.UnprotectedSecondSightingMinutes);

        // B-1 / B-4 — an anomaly escalates only when it is still there a
        // second-sighting gap later, with no clean read between.
        var anomalyIsNew = transaction.SettlementAnomalySeenAt is null;
        var gate = SettlementTraceDecision.ConfirmAnomaly(
            rawStep, transaction.SettlementAnomalySeenAt, nowUtc, settings.UnprotectedSecondSightingMinutes);
        transaction.SettlementAnomalySeenAt = gate.AnomalySeenAt;

        // T172r — an early read records, it never concludes.
        var heldStep = SettlementTraceDecision.HoldUntilEligible(gate.Step, payoutEligibleAt, nowUtc);

        // Validation round 2, S1 — no wait outlives the overdue ceiling,
        // whatever it waits for (16, the second sighting, an unconfirmed anomaly).
        var step = SettlementTraceDecision.CapOverdue(
            heldStep,
            payoutEligibleAt: payoutEligibleAt,
            nowUtc: nowUtc,
            protectionOverdueHours: settings.ProtectionOverdueHours);

        if (gate.Step.Kind == SettlementTraceStepKind.WaitProtectedAgain)
        {
            _logger.LogWarning(
                "Transaction {TransactionId}: the item is back in the buyer's trade-protected context (16) "
                + "after a context-2 sighting at {FirstSeen} — sighting reset", transaction.Id,
                transaction.SettlementUnprotectedFirstSeenAt);
        }
        transaction.SettlementUnprotectedFirstSeenAt = step.UnprotectedFirstSeenAt;

        switch (step.Kind)
        {
            case SettlementTraceStepKind.Verified:
                return new SettlementVerificationResult(
                    Verdict: SettlementVerdict.Verified,
                    BuyerHoldsItem: true,
                    SellerAssetReturned: null,
                    BuyerVisibility: InventoryVisibility.Public,
                    SellerVisibility: null,
                    ObservedClassCount: null,
                    ExpectedClassCount: null,
                    Detail: step.Detail);

            case SettlementTraceStepKind.VerifiedBeforeEligible:
                transaction.SettlementSightingsCompletedAt = nowUtc;
                return Result(SettlementVerdict.Pending, step.Detail, buyerHolds: true);

            case SettlementTraceStepKind.WaitProtected:
            case SettlementTraceStepKind.WaitProtectedAgain:
            case SettlementTraceStepKind.WaitFirstUnprotected:
            case SettlementTraceStepKind.WaitSecondSighting:
                return Result(SettlementVerdict.Pending, step.Detail, buyerHolds: true);

            case SettlementTraceStepKind.AnomalyUnconfirmed:
                // Once per run of anomalous reads: the fast window repeats this
                // every 20 seconds until the run is confirmed or broken.
                if (anomalyIsNew)
                {
                    _logger.LogWarning(
                        "Transaction {TransactionId}: settlement read an anomaly ({RawKind}) for the first time — "
                        + "escalated only if it is still there {Minutes} min later; the payout stays parked",
                        transaction.Id, rawStep.Kind, settings.UnprotectedSecondSightingMinutes);
                }
                return Result(SettlementVerdict.Pending, step.Detail);

            case SettlementTraceStepKind.ProtectionOverdue:
                return Result(SettlementVerdict.ProtectionOverdue, step.Detail, buyerHolds: true);

            case SettlementTraceStepKind.TwinTrace:
                return Result(SettlementVerdict.TraceAmbiguous, step.Detail);

            case SettlementTraceStepKind.LeftAfterUnprotected:
                return new SettlementVerificationResult(
                    Verdict: SettlementVerdict.AmbiguousDeparture,
                    BuyerHoldsItem: false,
                    SellerAssetReturned: null,
                    BuyerVisibility: InventoryVisibility.Public,
                    SellerVisibility: null,
                    ObservedClassCount: null,
                    ExpectedClassCount: null,
                    Detail: step.Detail + " Geri alma mı, alıcının devri mi ayırt edilemedi; insan incelemesi gerekiyor.");

            case SettlementTraceStepKind.NotWithBuyer:
                return await DecideDepartureAsync(transaction, traceKey, step.Detail, nowUtc, cancellationToken);

            case SettlementTraceStepKind.Unreadable:
            default:
                return new SettlementVerificationResult(
                    Verdict: SettlementVerdict.Inconclusive,
                    BuyerHoldsItem: null,
                    SellerAssetReturned: null,
                    BuyerVisibility: buyerRead.Outcome == PartnerTraceReadOutcome.InvalidLink
                        ? InventoryVisibility.Private
                        : InventoryVisibility.Unavailable,
                    SellerVisibility: null,
                    ObservedClassCount: null,
                    ExpectedClassCount: null,
                    Detail: step.Detail);
        }
    }

    /// <summary>
    /// The item is with the buyer in neither context. Reversal (back with the
    /// seller) or onward departure? Read the seller's side.
    /// </summary>
    /// <remarks>
    /// The seller is read through their partner inventory when they have a
    /// stored trade link — that sees contexts 16 and 2, and a reversed item may
    /// well land trade-protected (not measured) — else through the anonymous
    /// public inventory. A reversal is claimed only when the item demonstrably
    /// left the seller earlier: the delivery round saw it go
    /// (<c>SELLER_ASSET_GONE</c>) or a round saw its trace at the buyer.
    /// Otherwise an honest seller still holding a listed item they never sent
    /// (a buyer-confirmed delivery of something else) would be called a
    /// reverser — the T129 finding N1 shape.
    /// </remarks>
    private async Task<SettlementVerificationResult> DecideDepartureAsync(
        Transaction transaction,
        string traceKey,
        string buyerDetail,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var sellerSteamId = await ResolveSteamIdAsync(transaction.SellerId, cancellationToken);
        PartnerTraceReadResult sellerRead;
        if (sellerSteamId is null)
        {
            sellerRead = PartnerTraceReadResult.Unreadable("NO_SELLER_STEAM_ID");
        }
        else
        {
            var sellerTradeUrl = await _db.Set<User>()
                .AsNoTracking()
                .Where(u => u.Id == transaction.SellerId)
                .Select(u => u.SteamTradeUrl)
                .FirstOrDefaultAsync(cancellationToken);
            var sellerToken = _tradeUrlParser?.Parse(sellerTradeUrl)?.Token;
            sellerRead = string.IsNullOrEmpty(sellerToken)
                ? await _inventory.FindTraceInPublicInventoryAsync(sellerSteamId, traceKey, cancellationToken)
                : await _inventory.ReadPartnerTraceAsync(sellerSteamId, sellerToken, traceKey, cancellationToken);
        }

        PartnerTraceRecording.RecordObservation(
            _db, transaction, PartnerInventoryObservationPhase.SettlementSeller, sellerRead, traceKey, nowUtc);

        var departureObserved = transaction.DeliveryEvidence.HasFlag(DeliveryEvidence.SELLER_ASSET_GONE)
            || transaction.BuyerTraceFirstSeenAt is not null;
        var sellerKnown = sellerRead.Outcome == PartnerTraceReadOutcome.Read;
        bool? sellerHolds = sellerKnown ? sellerRead.TotalMatches > 0 : null;

        if (sellerHolds is true && departureObserved)
        {
            _logger.LogWarning(
                "Transaction {TransactionId}: settlement found the item's trace gone from the buyer and back "
                + "with the seller ({C16} in context 16, {C2} in context 2) — trade reversal signature (02 §4.5.1)",
                transaction.Id, sellerRead.Context16Matches.Count, sellerRead.Context2Matches.Count);

            return new SettlementVerificationResult(
                Verdict: SettlementVerdict.ReversalSignature,
                BuyerHoldsItem: false,
                SellerAssetReturned: true,
                BuyerVisibility: InventoryVisibility.Public,
                SellerVisibility: InventoryVisibility.Public,
                ObservedClassCount: null,
                ExpectedClassCount: null,
                Detail: $"{buyerDetail} Eşyanın izi satıcıda (bağlam 16: {sellerRead.Context16Matches.Count}, "
                    + $"bağlam 2: {sellerRead.Context2Matches.Count}) — trade geri alma imzası.");
        }

        var sellerDetail = sellerHolds switch
        {
            true => "Eşyanın izi satıcıda görünüyor, ancak satıcıdan AYRILDIĞI hiç gözlenmedi — "
                + "'geri dönüş' kanıtlanamıyor",
            false => "Eşyanın izi satıcıda da yok",
            null => $"Satıcı tarafı okunamadı ({sellerRead.Detail ?? sellerRead.Outcome.ToString()})",
        };

        return new SettlementVerificationResult(
            Verdict: SettlementVerdict.AmbiguousDeparture,
            BuyerHoldsItem: false,
            SellerAssetReturned: sellerHolds,
            BuyerVisibility: InventoryVisibility.Public,
            SellerVisibility: sellerKnown ? InventoryVisibility.Public : InventoryVisibility.Unavailable,
            ObservedClassCount: null,
            ExpectedClassCount: null,
            Detail: $"{buyerDetail} {sellerDetail} — geri alma mı, alıcının devri mi ayırt edilemedi; "
                + "insan incelemesi gerekiyor.");
    }

    private static SettlementVerificationResult Result(
        SettlementVerdict verdict, string detail, bool? buyerHolds = null) =>
        new(
            Verdict: verdict,
            BuyerHoldsItem: buyerHolds,
            SellerAssetReturned: null,
            BuyerVisibility: null,
            SellerVisibility: null,
            ObservedClassCount: null,
            ExpectedClassCount: null,
            Detail: detail);

    private async Task<string?> ResolveSteamIdAsync(Guid userId, CancellationToken cancellationToken)
    {
        var steamId = await _db.Set<User>()
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.SteamId)
            .FirstOrDefaultAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(steamId)) return steamId;

        // Mirrors DeliveryVerificationService: an unresolvable Steam account is
        // absence of information, exactly like an unreachable sidecar — never
        // evidence that an item is missing.
        _logger.LogWarning(
            "Settlement verification could not resolve a Steam ID for user {UserId} — "
            + "that side reads as unavailable (08 §2.3)", userId);
        return null;
    }
}
