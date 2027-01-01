using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Shared.Steam;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Users.Application.Settings;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>Makes the conditions shared with P2P with these two answers about the buyer's Steam account.</summary>
public delegate BuyerConditions BuyerConditionsFactory(
    ITradeHoldChecker tradeHold, ISteamTradeEligibilityChecker tradeEligibility);

/// <summary>
/// T193 — one purchase's questions to Steam. <see cref="BuyerConditions"/> decides, twice:
/// before the database transaction, when its last two steps really ask (the marketplace's
/// own reads, 05 §12.9), and under the lock, when they get the same answers again.
/// </summary>
/// <remarks>
/// The seller's inventory comes with the buyer's trade check, in one reservation. Because
/// that is the last condition, a buyer who fails a cheaper one costs no Steam read.
/// </remarks>
internal sealed class PurchaseSteamCheck
{
    private readonly IMarketplaceSteamReads _reads;
    private readonly ITradeHoldChecker _tradeHold;
    private readonly BuyerConditionsFactory _conditions;
    private readonly TimeProvider _clock;
    private readonly ILogger<SteamTradeEligibilityChecker> _logger;
    private readonly Guid _buyerId;
    private readonly Guid _sellerId;
    private string? _checkedToken;

    public PurchaseSteamCheck(
        IMarketplaceSteamReads reads, ITradeHoldChecker tradeHold, BuyerConditionsFactory conditions,
        TimeProvider clock, ILogger<SteamTradeEligibilityChecker> logger, Guid buyerId, Guid sellerId)
    {
        _reads = reads;
        _tradeHold = tradeHold;
        _conditions = conditions;
        _clock = clock;
        _logger = logger;
        _buyerId = buyerId;
        _sellerId = sellerId;
    }

    /// <summary>Set once Steam was reached for; its refusal explains an "unavailable".</summary>
    public MarketRead<OrderReads>? Read { get; private set; }

    /// <summary>
    /// Asks Steam, once: a look that is taken again after that gets the same answers.
    /// Outside a database transaction only.
    /// </summary>
    public BuyerConditions Asking() => Read is null
        ? _conditions(new AskingHold(this), Eligibility(new AskingTrade(this)))
        : Remembering();

    /// <summary>Asks nothing: what <see cref="Asking"/> was told, for the check under the lock.</summary>
    public BuyerConditions Remembering() => _conditions(new RememberedHold(this), Eligibility(new RememberedTrade(this)));

    // Adds the account's age, which is asked again each time.
    private SteamTradeEligibilityChecker Eligibility(ISteamAccountLimitedProbe probe) => new(probe, _clock, _logger);

    private sealed class AskingHold(PurchaseSteamCheck check) : ITradeHoldChecker
    {
        public async Task<TradeHoldResult> CheckAsync(
            string steamId64, string tradeOfferAccessToken, CancellationToken cancellationToken)
        {
            var hold = await check._tradeHold.CheckAsync(steamId64, tradeOfferAccessToken, cancellationToken);
            check._checkedToken = hold is { Available: true, Active: true } ? tradeOfferAccessToken : null;
            return hold;
        }
    }

    /// <summary>
    /// ⚠ PARA — the answer was about one trade link. The buyer has changed it meanwhile:
    /// the new one was not checked, so it is "not known" and no order is placed.
    /// </summary>
    private sealed class RememberedHold(PurchaseSteamCheck check) : ITradeHoldChecker
    {
        public Task<TradeHoldResult> CheckAsync(
            string steamId64, string tradeOfferAccessToken, CancellationToken cancellationToken)
        {
            var same = string.Equals(check._checkedToken, tradeOfferAccessToken, StringComparison.Ordinal);
            return Task.FromResult(new TradeHoldResult(Available: same, Active: same, SetupGuideUrl: null));
        }
    }

    private sealed class AskingTrade(PurchaseSteamCheck check) : ISteamAccountLimitedProbe
    {
        public async Task<SteamAccountLimitedProbeResult> ProbeAsync(
            string steamId64, CancellationToken cancellationToken)
        {
            // Should this end in an error, Steam may have been asked: "busy", and not a second read.
            check.Read = MarketRead<OrderReads>.Refused(MarketReadRefusalReason.Busy, SellerEntry.BusyRetrySeconds);
            check.Read = await check._reads.ReadForPurchaseAsync(check._buyerId, check._sellerId, cancellationToken);
            return check.Read.Refusal is null ? check.Read.Value.BuyerTrade : SteamAccountLimitedProbeResult.Unavailable;
        }
    }

    private sealed class RememberedTrade(PurchaseSteamCheck check) : ISteamAccountLimitedProbe
    {
        public Task<SteamAccountLimitedProbeResult> ProbeAsync(string steamId64, CancellationToken cancellationToken) =>
            Task.FromResult(check.Read is { Refusal: null } read
                ? read.Value.BuyerTrade
                : SteamAccountLimitedProbeResult.Unavailable);
    }
}
