using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Steam;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;

namespace Skinora.Transactions.Application.Lifecycle;

/// <param name="TransactionId">Named in log lines only; a marketplace order passes its own id, which its transaction inherits.</param>
/// <param name="ItemTraceKey">The trace the item was put on sale with.</param>
/// <param name="BuyerTradeUrl">The link fixed when the buyer entered.</param>
public sealed record HandoverConditionsRequest(
    Guid TransactionId,
    Guid SellerId,
    Guid? BuyerId,
    string ItemAssetId,
    string ItemClassId,
    string? ItemInstanceId,
    string? ItemTraceKey,
    string? BuyerTradeUrl);

/// <summary>The first condition that does not hold, ready to be answered with.</summary>
public sealed record HandoverConditionFailure(ConfirmReadyStatus Status, string ErrorCode, string Message);

/// <param name="PartnerTrace">
/// The buyer's trade-offer inventory. Also set when <paramref name="Failure"/>
/// is <see cref="ConfirmReadyStatus.BuyerTradeUrlInvalid"/>: the caller records
/// that read and tells the buyer.
/// </param>
/// <param name="TraceReadAtUtc">When <paramref name="PartnerTrace"/> was asked for.</param>
/// <param name="ClassBaseline">May be unreadable; that alone refuses nothing (02 §9.2).</param>
public sealed record HandoverConditionsResult(
    HandoverConditionFailure? Failure,
    PartnerTraceReadResult? PartnerTrace,
    DateTime TraceReadAtUtc,
    InventoryClassBaselineResult? ClassBaseline);

/// <summary>
/// T184 (05 §12.2 row 3) — what must hold before the buyer is told to pay: the
/// seller still has the very item, and the buyer can receive it. One place for
/// both channels: P2P confirm-ready (07 §7.6a) and the marketplace seller's
/// approval call this class, so the rule has no second copy.
/// </summary>
/// <remarks>
/// Reads only; the caller writes. The order is part of the contract — a request
/// that is already refused makes no further Steam call
/// (<c>LifecycleConditionOrderTests</c> pins it).
/// </remarks>
public sealed class HandoverConditions
{
    private readonly AppDbContext _db;
    private readonly ISteamInventoryReader _inventory;
    private readonly ITradeUrlParser _tradeUrlParser;
    private readonly ITradeHoldChecker _tradeHoldChecker;
    private readonly ISteamTradeEligibilityChecker _steamTradeEligibility;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;

    public HandoverConditions(
        AppDbContext db,
        ISteamInventoryReader inventory,
        ITradeUrlParser tradeUrlParser,
        ITradeHoldChecker tradeHoldChecker,
        ISteamTradeEligibilityChecker steamTradeEligibility,
        ILogger logger,
        TimeProvider clock)
    {
        _db = db;
        _inventory = inventory;
        _tradeUrlParser = tradeUrlParser;
        _tradeHoldChecker = tradeHoldChecker;
        _steamTradeEligibility = steamTradeEligibility;
        _logger = logger;
        _clock = clock;
    }

    public async Task<HandoverConditionsResult> CheckAsync(
        HandoverConditionsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var seller = await _db.Set<User>()
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == request.SellerId, cancellationToken);
        if (seller is null || string.IsNullOrWhiteSpace(seller.SteamId))
            return Failure(ConfirmReadyStatus.SteamUnavailable,
                TransactionErrorCodes.SteamUnavailable,
                "The seller's Steam account could not be resolved.");

        // ---------- Stage 4: item still sendable (03 §2.3 step 3 md.1) -------
        // Read FRESH: the sidecar's 120-second cache entry may well be the one
        // this very seller warmed while browsing, and it would happily report
        // an item they traded away ninety seconds ago. This read is the gate
        // that decides whether the buyer is told to send money, so it must ask
        // Steam (08 §2.3 refresh).
        var lookup = await _inventory.GetItemAsync(
            seller.SteamId, request.ItemAssetId,
            InventoryReadFreshness.Fresh, cancellationToken);

        // P2P-InventoryUnauthorizedMapping — the account has no CS2 inventory
        // (Steam 401): absence of information like Unavailable, but permanent,
        // so the seller is told the reason instead of being sent to retry.
        if (lookup.InventoryMissing)
            return Failure(ConfirmReadyStatus.InventoryNotFound,
                TransactionErrorCodes.InventoryNotFound,
                "The seller's Steam account has no CS2 inventory, so the item could not be verified (Steam 401).");

        switch (lookup.Visibility)
        {
            // T121 — the three read outcomes are not interchangeable. Only a
            // Public read licenses "the item is gone"; the other two are
            // absence of information and get their own codes, so a seller whose
            // item is sitting untouched is never sent to look for it.
            case InventoryVisibility.Private:
                return Failure(ConfirmReadyStatus.InventoryPrivate,
                    TransactionErrorCodes.InventoryPrivate,
                    "The seller's Steam inventory is private, so the item could not be verified (08 §2.3).");
            case InventoryVisibility.Unavailable:
                return Failure(ConfirmReadyStatus.SteamUnavailable,
                    TransactionErrorCodes.SteamUnavailable,
                    "The seller's Steam inventory could not be read (08 §2.3).");
        }

        if (lookup.Item is null)
            return Failure(ConfirmReadyStatus.ItemNoLongerAvailable,
                TransactionErrorCodes.ItemNoLongerAvailable,
                "The item is no longer in the seller's Steam inventory (07 §7.6a).");
        if (!lookup.Item.IsTradeable)
            // Same code as "gone" by 07 §7.6a's own definition — from the
            // buyer's side an untradeable item is exactly as undeliverable as a
            // missing one, and 02 §9 rules out trade-locked items entirely.
            return Failure(ConfirmReadyStatus.ItemNoLongerAvailable,
                TransactionErrorCodes.ItemNoLongerAvailable,
                "The item is no longer tradeable (07 §7.6a).");

        // ---------- Stage 4b: the item's trace (T172g, 02 §9.2) ----------
        // Owner decision S2 (2026-12-08): an untraceable listing — one created
        // before T172g, or an item type without a certificate — does not reach
        // payment. Delivery under Steam's Trade Protection could only be
        // settled by an admin with no better evidence than the platform.
        if (request.ItemTraceKey is null)
            return Failure(ConfirmReadyStatus.ItemNotTraceable,
                TransactionErrorCodes.ItemNotTraceable,
                "This item cannot be tracked through Steam's trade protection (02 §9.2).");

        // The fresh read must show the SAME trace. A different one means the
        // item itself changed since listing (a sticker scraped or applied) and
        // the buyer accepted something else (plan K7: refuse). A certificate
        // that is missing or untrustworthy on this read proves nothing either
        // way — retryable, like any other unreadable answer.
        var readyTrace = InventoryItemTrace.Of(lookup.Item);
        if (readyTrace.Status != Skinora.Shared.Steam.ItemTraceStatus.Traced)
        {
            _logger.LogWarning(
                "Transaction {TransactionId}: confirm-ready read of asset {AssetId} carried no usable "
                + "certificate ({Status}, {Failure}) — treated as unreadable",
                request.TransactionId, lookup.Item.AssetId, readyTrace.Status, readyTrace.Failure);
            return Failure(ConfirmReadyStatus.SteamUnavailable,
                TransactionErrorCodes.SteamUnavailable,
                "The item's certificate could not be read from Steam; try again shortly (08 §2.3).");
        }
        if (!string.Equals(readyTrace.Key, request.ItemTraceKey, StringComparison.Ordinal))
            return Failure(ConfirmReadyStatus.ItemNoLongerAvailable,
                TransactionErrorCodes.ItemNoLongerAvailable,
                "The item has changed since it was listed (07 §7.6a).");

        // ---------- Stage 5: buyer's Mobile Authenticator (md.2) ----------
        var buyer = await _db.Set<User>()
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == request.BuyerId, cancellationToken);
        if (buyer is null || string.IsNullOrWhiteSpace(buyer.SteamId))
            return Failure(ConfirmReadyStatus.SteamUnavailable,
                TransactionErrorCodes.SteamUnavailable,
                "The buyer's Steam account could not be resolved.");

        // The access token comes from the trade URL fixed at accept time
        // (07 §7.6 wrote the normalized form), which is also the address the
        // seller will actually send to — so the probe answers for the same pair
        // the delivery will use. A URL that no longer parses is treated as an
        // unavailable probe, never as "MA is off": the buyer would be blamed
        // for a stored-value defect they cannot see or fix.
        var parsedTradeUrl = _tradeUrlParser.Parse(request.BuyerTradeUrl);
        if (parsedTradeUrl is null)
        {
            _logger.LogError(
                "Transaction {TransactionId} carries an unparsable BuyerTradeUrl — "
                + "the trade-hold probe cannot run (06 §3.5)", request.TransactionId);
            return Failure(ConfirmReadyStatus.SteamUnavailable,
                TransactionErrorCodes.SteamUnavailable,
                "The buyer's stored trade URL could not be read (08 §2.2).");
        }

        var hold = await _tradeHoldChecker.CheckAsync(
            buyer.SteamId, parsedTradeUrl.Token, cancellationToken);
        if (!hold.Available)
            // Fail-closed (08 §2.2). Same reasoning as the accept endpoint:
            // an unknown MA state could still drop the trade into Steam's
            // 15-day escrow, and reporting it as BUYER_MOBILE_AUTHENTICATOR_
            // INACTIVE would send the seller to chase a buyer whose
            // authenticator may be perfectly fine.
            return Failure(ConfirmReadyStatus.SteamUnavailable,
                TransactionErrorCodes.SteamUnavailable,
                "Steam could not be queried to verify the buyer's Mobile Authenticator (08 §2.2).");
        if (!hold.Active)
            return Failure(ConfirmReadyStatus.BuyerMobileAuthenticatorInactive,
                TransactionErrorCodes.BuyerMobileAuthenticatorInactive,
                "The buyer's Steam Mobile Authenticator is not active (02 §9.1).");

        // ---------- Stage 5b: buyer's Steam trade eligibility (08 §2.2a) ------
        // This is the gate the 2026-09-02 rehearsal needed and did not have.
        // The probe above cannot see it: a limited buyer, and a buyer inside
        // Steam's 15-day wait, both report a 0-second hold. Without this check
        // the seller is told to go ahead, the buyer pays, and the item turns
        // out to be undeliverable AFTER the money is escrowed on-chain.
        var eligibility = await _steamTradeEligibility.EvaluateAsync(buyer, cancellationToken);
        switch (eligibility.Status)
        {
            case SteamTradeEligibilityStatus.Limited:
                return Failure(ConfirmReadyStatus.BuyerSteamAccountLimited,
                    TransactionErrorCodes.BuyerSteamAccountLimited,
                    "The buyer's Steam account is limited and cannot trade (08 §2.2a).");
            case SteamTradeEligibilityStatus.TooNew:
                return Failure(ConfirmReadyStatus.BuyerSteamAccountTooNew,
                    TransactionErrorCodes.BuyerSteamAccountTooNew,
                    $"The buyer's Steam account is inside Steam's {SteamTradeEligibilityChecker.SteamTradeEligibilityWaitDays}-day trade wait ({eligibility.RemainingDays} day(s) left).");
            case SteamTradeEligibilityStatus.Unknown:
                return Failure(ConfirmReadyStatus.SteamUnavailable,
                    TransactionErrorCodes.SteamUnavailable,
                    "Steam could not be queried to verify the buyer's trade eligibility (08 §2.2a).");
        }

        // ---------- Stage 5c: trace baseline (T172g — BLOCKING) ----------
        // The buyer's trade-offer partner inventory, both contexts, read
        // through the platform's own Steam session. Unlike the class baseline
        // below this one blocks: under Trade Protection it is the only
        // delivery evidence the platform can read, and nobody's money is bound
        // yet (plan K4). If the trace is ALREADY with the buyer, automatic
        // delivery and settlement are closed for this transaction (kabul
        // kriteri 4) — it proceeds, and an admin decides at the end.
        var traceNow = _clock.GetUtcNow().UtcDateTime;
        var traceBaseline = await _inventory.ReadPartnerTraceAsync(
            buyer.SteamId, parsedTradeUrl.Token, request.ItemTraceKey, cancellationToken);
        switch (traceBaseline.Outcome)
        {
            case PartnerTraceReadOutcome.InvalidLink:
                // The read travels with the refusal: the caller records it and
                // stamps the link, so the buyer is told and the reminder throttled.
                return Failure(ConfirmReadyStatus.BuyerTradeUrlInvalid,
                    TransactionErrorCodes.BuyerTradeUrlInvalid,
                    "Steam rejected the buyer's trade link; the buyer has been asked for the new one (07 §7.6c).")
                    with
                { PartnerTrace = traceBaseline, TraceReadAtUtc = traceNow };
            case PartnerTraceReadOutcome.Unreadable:
                return Failure(ConfirmReadyStatus.SteamUnavailable,
                    TransactionErrorCodes.SteamUnavailable,
                    "The buyer's trade offer inventory could not be read (08 §2.4.1).");
        }

        // ---------- Stage 6: delivery baseline (md.3 — NON-blocking) --------
        // 03 §2.3 step 3 is explicit that an unreadable buyer inventory does not
        // stop the transaction: it closes the inventory-evidence path and leaves
        // buyer confirmation as the only route (02 §9.2). Blocking here would
        // punish both parties for the buyer's privacy setting.
        //
        // Fresh for a different reason than Stage 4: a cached snapshot is OLDER
        // than now, so any item the buyer acquired in that window is missing
        // from the baseline — and would later surface as a count delta, i.e. as
        // evidence of a delivery that never happened.
        var baseline = await _inventory.CaptureClassBaselineAsync(
            buyer.SteamId, request.ItemClassId, request.ItemInstanceId,
            InventoryReadFreshness.Fresh, cancellationToken);

        return new HandoverConditionsResult(Failure: null, traceBaseline, traceNow, baseline);
    }

    private static HandoverConditionsResult Failure(
        ConfirmReadyStatus status, string errorCode, string message)
        => new(new HandoverConditionFailure(status, errorCode, message), null, default, null);
}
