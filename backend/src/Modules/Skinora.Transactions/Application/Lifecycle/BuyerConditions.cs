using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Users.Application.Settings;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;

namespace Skinora.Transactions.Application.Lifecycle;

/// <param name="Network">The network the buyer pays, and is refunded, on.</param>
/// <param name="Price">The item's price in USDT, for the network's own minimum.</param>
public sealed record BuyerConditionsRequest(
    BlockchainNetwork Network,
    decimal Price,
    string? RefundAddress,
    bool? ConfirmLowercase,
    string? TradeUrl);

/// <summary>The first condition the buyer does not meet, ready to be answered with.</summary>
public sealed record BuyerConditionFailure(
    AcceptTransactionStatus Status, string ErrorCode, string Message, object? Details = null);

/// <param name="Buyer">The live account; set exactly when <paramref name="Failure"/> is not.</param>
public sealed record BuyerAccountResult(BuyerConditionFailure? Failure, User? Buyer);

/// <param name="RefundAddress">Canonical form; what the transaction must store.</param>
/// <param name="TradeUrl">Parsed and owned by the buyer; store its normalized form.</param>
/// <param name="CheckedAtUtc">
/// The instant the cooldown was judged at. The caller stamps its rows with it,
/// so the decision and the record of it cannot disagree.
/// </param>
public sealed record BuyerConditionsResult(
    BuyerConditionFailure? Failure,
    string? RefundAddress,
    TradeUrlComponents? TradeUrl,
    DateTime CheckedAtUtc);

/// <summary>
/// T184 (05 §12.2 row 3) — the conditions a buyer must meet to enter an escrow,
/// in one place for both channels: P2P acceptance (07 §7.6) and the
/// marketplace's "Buy" call this class, so the rule has no second copy.
/// </summary>
/// <remarks>
/// Reads only; the caller writes. The order is part of the contract — cheap
/// rules first, the two Steam calls last, so a request that is already refused
/// spends no Steam budget (<c>LifecycleConditionOrderTests</c> pins it).
/// </remarks>
public sealed class BuyerConditions
{
    /// <summary>SystemSetting key for the buyer refund-address cooldown (02 §12.3).</summary>
    public const string RefundCooldownKey = "wallet.refund_address_cooldown_hours";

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
    private readonly IBlockchainNetworkAvailability _networks;
    private readonly TimeProvider _clock;

    public BuyerConditions(
        AppDbContext db,
        IWalletAddressValidator addressValidator,
        IWalletSanctionsCheck sanctions,
        IAccountFlagChecker flagChecker,
        ITradeUrlParser tradeUrlParser,
        ITradeHoldChecker tradeHoldChecker,
        ISteamTradeEligibilityChecker steamTradeEligibility,
        IBlockchainNetworkAvailability networks,
        TimeProvider clock)
    {
        _db = db;
        _addressValidator = addressValidator;
        _sanctions = sanctions;
        _flagChecker = flagChecker;
        _tradeUrlParser = tradeUrlParser;
        _tradeHoldChecker = tradeHoldChecker;
        _steamTradeEligibility = steamTradeEligibility;
        _networks = networks;
        _clock = clock;
    }

    /// <summary>The buyer's own account: live, not suspended, not flagged.</summary>
    public async Task<BuyerAccountResult> CheckAccountAsync(Guid buyerId, CancellationToken cancellationToken)
    {
        // T105a: a suspended buyer cannot accept a transaction (incl. via open
        // link) — 02 §14.0 fund-flow restriction; treated as not-eligible at the guard.
        var buyer = await _db.Set<User>()
            .FirstOrDefaultAsync(
                u => u.Id == buyerId && !u.IsDeleted && !u.IsDeactivated && !u.IsSuspended,
                cancellationToken);
        if (buyer is null)
            return AccountFailure(AcceptTransactionStatus.BuyerNotFound,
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
            return AccountFailure(AcceptTransactionStatus.AccountFlagged,
                TransactionErrorCodes.AccountFlagged,
                "Account is flagged and cannot accept transactions (02 §14.0).");

        return new BuyerAccountResult(Failure: null, buyer);
    }

    /// <summary>Everything else the buyer brings: network, refund address, trade link, Steam account.</summary>
    /// <param name="buyer">The account <see cref="CheckAccountAsync"/> returned.</param>
    public async Task<BuyerConditionsResult> CheckAsync(
        User buyer, BuyerConditionsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        ArgumentNullException.ThrowIfNull(request);
        var network = request.Network;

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
        if (NetworkMinimumPrice.IsBelow(request.Price, network, networkMinimums, out var networkMinimum))
            return Failure(AcceptTransactionStatus.NetworkMinAmountNotMet,
                TransactionErrorCodes.NetworkMinAmountNotMet,
                $"Price {request.Price} is below the {network} minimum {networkMinimum}.",
                NetworkMinimumPrice.Details(network, networkMinimum));

        // ---------- Stage 4: refund wallet pipeline (02 §12.3) ----------
        // The refund address is validated and screened on the chosen network
        // with the per-network validator the profile write path uses (T146 —
        // TRON base58check with the real checksum, Ethereum EIP-55). It is the
        // single target of every refund on this transaction, rejected payments
        // included (11 §F8 K9), so an address of another network is refused
        // here rather than discovered at refund time.
        var refundValidation = _addressValidator.Validate(network, request.RefundAddress);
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
        var parsedTradeUrl = _tradeUrlParser.Parse(request.TradeUrl);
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
        if (!IsOwnedBy(parsedTradeUrl.Partner, buyer.SteamId))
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
            .Where(w => w.UserId == buyer.Id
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

        return new BuyerConditionsResult(
            Failure: null, refundValidation.CanonicalAddress!, parsedTradeUrl, nowUtc);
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
    /// T119a — does <paramref name="partner"/> (SteamID32, already digit-only
    /// per <see cref="ITradeUrlParser"/>) resolve to
    /// <paramref name="buyerSteamId64"/>? The subtraction runs on the SteamID64
    /// side (guarded against underflow) rather than adding the offset to the
    /// attacker-supplied partner — the parser allows up to 20 digits there, and
    /// an addition could wrap around <see cref="ulong"/> into a false match.
    /// </summary>
    internal static bool IsOwnedBy(string partner, string buyerSteamId64)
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

    private static BuyerAccountResult AccountFailure(
        AcceptTransactionStatus status, string errorCode, string message)
        => new(new BuyerConditionFailure(status, errorCode, message), Buyer: null);

    private static BuyerConditionsResult Failure(
        AcceptTransactionStatus status, string errorCode, string message, object? details = null)
        => new(new BuyerConditionFailure(status, errorCode, message, details), null, null, default);

    /// <summary>07 §1.3 — network failures carry <c>details.network</c>.</summary>
    internal static object NetworkDetails(BlockchainNetwork network) => new { network = network.ToString() };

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
