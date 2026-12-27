using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Transactions.Tests.Integration.Lifecycle;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.Settlement;

/// <summary>
/// T129 / T172g — the 02 §4.5.1 end-of-window check, now decided from the
/// item's TRACE in the buyer's trade-offer partner inventory (contexts 16 and 2).
///
/// Getting it wrong is symmetric in cost: a false "verified" pays a seller who
/// can still reverse the trade (context 16) or already did; a false "reversed"
/// refunds a buyer who merely traded the skin on and fraud-flags an honest
/// seller. Each case gets its own named test. The pure rule is pinned in
/// <c>SettlementTraceDecisionTests</c>; these run it against the database.
/// </summary>
public class SettlementVerificationServiceTests : IntegrationTestBase
{
    static SettlementVerificationServiceTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        Skinora.Platform.Infrastructure.Persistence.PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private const string SellerSteamId = "76561198000000190";
    private const string BuyerSteamId = "76561198000000191";
    private const string ItemAssetId = "27348562891";
    private const string ItemClassId = "310776959";
    private const string ItemInstanceId = "188530139";
    private const string ValidWallet1 = "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567";
    private const string ValidWallet2 = "TabcDEFGHJKLMNPQRSTUVWXYZ234567Xyz";
    private const string BuyerToken = "BuyerTok1";
    private const string SellerToken = "SellerTok1";

    private static readonly string TraceKey = FakeSteamInventoryReader.DefaultTraceKeyFor(ItemAssetId);

    private User _seller = null!;
    private User _buyer = null!;
    private FakeTimeProvider _clock = null!;
    private FakeSteamInventoryReader _inventory = null!;
    private RecordingOutbox _outbox = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User
        {
            Id = Guid.NewGuid(),
            SteamId = SellerSteamId,
            SteamDisplayName = "Seller",
            WalletAddresses = { UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet1) },
        };
        _buyer = new User
        {
            Id = Guid.NewGuid(),
            SteamId = BuyerSteamId,
            SteamDisplayName = "Buyer",
        };
        context.Set<User>().AddRange(_seller, _buyer);
        await context.SaveChangesAsync();

        _clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
        _inventory = new FakeSteamInventoryReader();
        _outbox = new RecordingOutbox();
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    // ================= Questions answered without a read =================

    [Fact]
    public async Task NoTraceOnTheTransaction_IsUntraceable_WithoutAnyRead()
    {
        var transaction = await CreateDeliveredAsync(traceKey: null);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Untraceable, result.Verdict);
        Assert.Empty(_inventory.PartnerReads);
        Assert.Empty(_inventory.PublicTraceSearches);
    }

    [Fact]
    public async Task TraceAlreadyHeldAtBaseline_IsTraceAlreadyHeld_WithoutAnyRead()
    {
        // Kabul kriteri 4 — "still with the buyer" and "was always there" cannot
        // be told apart; even a perfect two-sighting picture must not pay.
        var transaction = await CreateDeliveredAsync(alreadyHeld: true);
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.TraceAlreadyHeld, result.Verdict);
        Assert.Empty(_inventory.PartnerReads);
    }

    [Fact]
    public async Task NoTraceBaseline_IsNoDeliveryReference()
    {
        var transaction = await CreateDeliveredAsync(baseline: false);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.NoDeliveryReference, result.Verdict);
        Assert.Empty(_inventory.PartnerReads);
    }

    // ================= Context 16 / 2 =================

    [Fact]
    public async Task StillTradeProtected_IsPending_AndRecordsTheRead()
    {
        var transaction = await CreateDeliveredAsync();
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context16: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Pending, result.Verdict);
        Assert.True(result.BuyerHoldsItem);
        Assert.Null(transaction.SettlementUnprotectedFirstSeenAt);
        var read = Assert.Single(_inventory.PartnerReads);
        Assert.Equal((BuyerSteamId, BuyerToken, TraceKey), read);

        await Context.SaveChangesAsync();
        var observation = await Context.Set<PartnerInventoryObservation>().AsNoTracking().SingleAsync();
        Assert.Equal(PartnerInventoryObservationPhase.Settlement, observation.Phase);
        Assert.Equal(1, observation.Context16MatchCount);
        Assert.Equal(0, observation.Context2MatchCount);
        Assert.Equal(Now, observation.ObservedAt);
    }

    [Fact]
    public async Task DayBoundary_StillInContext16AtTheWindowStart_DoesNotPay()
    {
        // PayoutEligibleAt = delivery + 7 d; Steam lifts protection at its own
        // day boundary (r, not yet measured). Until then: no verdict that pays.
        var transaction = await CreateDeliveredAsync(payoutEligibleAt: Now);
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context16: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Pending, result.Verdict);
    }

    [Fact]
    public async Task FirstContext2Sighting_IsPending_AndStampsTheSighting()
    {
        var transaction = await CreateDeliveredAsync();
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Pending, result.Verdict);
        Assert.Equal(Now, transaction.SettlementUnprotectedFirstSeenAt);
    }

    [Fact]
    public async Task SecondContext2Sighting_OneSecondShortOfTenMinutes_IsPending()
    {
        var firstSeen = Now.AddMinutes(-10).AddSeconds(1);
        var transaction = await CreateDeliveredAsync(unprotectedFirstSeenAt: firstSeen);
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Pending, result.Verdict);
        Assert.Equal(firstSeen, transaction.SettlementUnprotectedFirstSeenAt);
    }

    [Fact]
    public async Task SecondContext2Sighting_TenMinutesLater_IsVerified()
    {
        var transaction = await CreateDeliveredAsync(unprotectedFirstSeenAt: Now.AddMinutes(-10));
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Verified, result.Verdict);
        Assert.True(result.BuyerHoldsItem);
        // The seller's side is not read when the item is where it should be.
        Assert.Single(_inventory.PartnerReads);
        Assert.Empty(_inventory.PublicTraceSearches);
    }

    [Fact]
    public async Task SecondSightingGap_ComesFromTheSetting()
    {
        var transaction = await CreateDeliveredAsync(unprotectedFirstSeenAt: Now.AddMinutes(-90));
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);

        var result = await Verify(transaction, Settings() with { UnprotectedSecondSightingMinutes = 120 });

        Assert.Equal(SettlementVerdict.Pending, result.Verdict);
    }

    [Fact]
    public async Task BackInContext16AfterContext2_ResetsTheSighting()
    {
        var transaction = await CreateDeliveredAsync(unprotectedFirstSeenAt: Now.AddMinutes(-30));
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context16: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Pending, result.Verdict);
        Assert.Null(transaction.SettlementUnprotectedFirstSeenAt);
    }

    [Fact]
    public async Task StillInContext16PastTheOverdueThreshold_IsProtectionOverdue()
    {
        var transaction = await CreateDeliveredAsync(payoutEligibleAt: Now.AddHours(-49));
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context16: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.ProtectionOverdue, result.Verdict);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    public async Task TwinTraceAtTheBuyer_IsTraceAmbiguous(int c16, int c2)
    {
        // The anomaly has lasted longer than the second-sighting gap (B-1/B-4, T172r).
        var transaction = await CreateDeliveredAsync(
            unprotectedFirstSeenAt: Now.AddHours(-2), anomalySeenAt: Now.AddMinutes(-15));
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, c16, c2);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.TraceAmbiguous, result.Verdict);
    }

    [Fact]
    public async Task SameAssetInBothContextsOfOneRead_IsOneItem_TheFirstContext2Sighting()
    {
        // T172g validation round 1, B-1: protection ended between the read's
        // context-16 and context-2 requests. Not a twin, not an escalation.
        var transaction = await CreateDeliveredAsync();
        _inventory.SetPartnerTraceInBothContexts(BuyerSteamId, TraceKey, "54796879915");

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Pending, result.Verdict);
        Assert.Equal(Now, transaction.SettlementUnprotectedFirstSeenAt);
        Assert.Null(transaction.SettlementAnomalySeenAt);
        await Context.SaveChangesAsync();
        var observation = await Context.Set<PartnerInventoryObservation>().AsNoTracking().SingleAsync();
        Assert.Equal(0, observation.Context16MatchCount);
        Assert.Equal(1, observation.Context2MatchCount);
    }

    // ===== B-1 / B-4, T172r — an anomaly escalates only when it lasts the second-sighting gap =====

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstAnomalousRead_IsPending_WithoutASellerRead_StillThereTenMinutesLater_IsTheVerdict(bool twin)
    {
        var transaction = await CreateDeliveredAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN);
        if (twin) _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, 2, 0);
        // The item went back to the seller: a confirmed round reads a reversal.
        _inventory.SetPartnerTrace(SellerSteamId, TraceKey, context2: 1);

        var first = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Pending, first.Verdict);
        Assert.Null(first.BuyerHoldsItem);
        Assert.Equal(Now, transaction.SettlementAnomalySeenAt);
        Assert.Empty(_inventory.PublicTraceSearches);

        // The fast window repeats the read 20 seconds later: no second opinion yet.
        _clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(SettlementVerdict.Pending, (await Verify(transaction)).Verdict);
        Assert.Empty(_inventory.PublicTraceSearches);

        _clock.Advance(TimeSpan.FromSeconds(580));
        var second = await Verify(transaction);

        Assert.Equal(twin ? SettlementVerdict.TraceAmbiguous : SettlementVerdict.ReversalSignature, second.Verdict);
        Assert.Equal(Now.AddMinutes(-10), transaction.SettlementAnomalySeenAt);
    }

    [Fact]
    public async Task ACleanReadBetweenTwoAnomalies_StartsTheCountOver()
    {
        var transaction = await CreateDeliveredAsync();

        var first = await Verify(transaction);
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context16: 1);
        _clock.Advance(TimeSpan.FromMinutes(15));
        var clean = await Verify(transaction);
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey);
        _clock.Advance(TimeSpan.FromMinutes(15));
        var third = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Pending, first.Verdict);
        Assert.Equal(SettlementVerdict.Pending, clean.Verdict);
        Assert.Equal(SettlementVerdict.Pending, third.Verdict);
        Assert.Equal(Now, transaction.SettlementAnomalySeenAt);
    }

    [Fact]
    public async Task AnAnomalyBetweenTheTwoContext2Sightings_DoesNotPay_UntilTwoNewSightings()
    {
        // Payment is never brought forward: 2 → gone once → 2 ten minutes after
        // the first sighting is NOT verified; the item must be seen twice again.
        var transaction = await CreateDeliveredAsync();
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);
        var t0 = Now;

        var verdicts = new List<SettlementVerdict> { (await Verify(transaction)).Verdict };
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey);
        _clock.Advance(TimeSpan.FromMinutes(4));
        verdicts.Add((await Verify(transaction)).Verdict);
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);
        _clock.Advance(TimeSpan.FromMinutes(6));
        verdicts.Add((await Verify(transaction)).Verdict);
        Assert.Equal(t0.AddMinutes(10), transaction.SettlementUnprotectedFirstSeenAt);
        _clock.Advance(TimeSpan.FromMinutes(6));
        verdicts.Add((await Verify(transaction)).Verdict);
        _clock.Advance(TimeSpan.FromMinutes(4));
        verdicts.Add((await Verify(transaction)).Verdict);

        Assert.Equal(
            [
                SettlementVerdict.Pending, SettlementVerdict.Pending, SettlementVerdict.Pending,
                SettlementVerdict.Pending, SettlementVerdict.Verified,
            ],
            verdicts);
    }

    // ================= Unreadable =================

    [Fact]
    public async Task BuyerUnreadable_IsInconclusive_NotADeparture()
    {
        var transaction = await CreateDeliveredAsync(unprotectedFirstSeenAt: Now.AddHours(-2));
        _inventory.ForcePartnerOutcome(BuyerSteamId, PartnerTraceReadOutcome.Unreadable);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Inconclusive, result.Verdict);
        Assert.Null(result.BuyerHoldsItem);
        // No seller read: nothing says the item left.
        Assert.Empty(_inventory.PublicTraceSearches);
        // The sighting is neither completed nor reset by an unreadable round.
        Assert.Equal(Now.AddHours(-2), transaction.SettlementUnprotectedFirstSeenAt);
    }

    [Fact]
    public async Task BuyerTradeLinkInvalid_IsInconclusive_AndAsksTheBuyerForANewLink()
    {
        var transaction = await CreateDeliveredAsync();
        _inventory.ForcePartnerOutcome(BuyerSteamId, PartnerTraceReadOutcome.InvalidLink);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Inconclusive, result.Verdict);
        Assert.Equal(Now, transaction.BuyerTradeUrlInvalidSince);
        var evt = Assert.IsType<BuyerTradeUrlInvalidEvent>(Assert.Single(_outbox.Published));
        Assert.Equal(_buyer.Id, evt.BuyerId);
    }

    [Fact]
    public async Task WithoutATradeUrlParser_TheBuyerSideIsUnreadable_FailClosed()
    {
        var transaction = await CreateDeliveredAsync(unprotectedFirstSeenAt: Now.AddHours(-2));
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);

        var result = await new SettlementVerificationService(
                Context, _inventory, NullLogger<SettlementVerificationService>.Instance,
                tradeUrlParser: null, outbox: _outbox, settings: new FixedSettings(Settings()), clock: _clock)
            .VerifyAsync(transaction, CancellationToken.None);

        Assert.Equal(SettlementVerdict.Inconclusive, result.Verdict);
        Assert.Empty(_inventory.PartnerReads);
    }

    // ================= Not with the buyer: reversal or departure =================
    // Each case below is the CONFIRMING round: the anomaly was first seen longer
    // ago than the second-sighting gap (B-1/B-4, T172r).

    private DateTime PreviousRoundAnomalous => Now.AddMinutes(-15);

    [Fact]
    public async Task GoneFromBuyer_BackInSellersPublicInventory_DepartureObserved_IsReversalSignature()
    {
        var transaction = await CreateDeliveredAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN, anomalySeenAt: PreviousRoundAnomalous);
        // The item returned to the seller under a NEW asset id, same trace.
        _inventory.Register(SellerSteamId, Snapshot("88880000001") with
        {
            AssetProperties = [FakeSteamInventoryReader.CertificateProperty(
                CertificateWithTraceOf(ItemAssetId, "88880000001"))],
        });

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.ReversalSignature, result.Verdict);
        Assert.False(result.BuyerHoldsItem);
        Assert.True(result.SellerAssetReturned);
        Assert.Equal((SellerSteamId, TraceKey), Assert.Single(_inventory.PublicTraceSearches));
    }

    [Fact]
    public async Task GoneFromBuyer_InSellersContext16_ViaTheSellersTradeLink_IsReversalSignature()
    {
        // A reversed item may land trade-protected at the seller (not measured);
        // with a stored trade link the seller's partner inventory sees it.
        await SetSellerTradeUrlAsync();
        var transaction = await CreateDeliveredAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN, anomalySeenAt: PreviousRoundAnomalous);
        _inventory.SetPartnerTrace(SellerSteamId, TraceKey, context16: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.ReversalSignature, result.Verdict);
        Assert.Contains(_inventory.PartnerReads, r => r == (SellerSteamId, SellerToken, TraceKey));
        Assert.Empty(_inventory.PublicTraceSearches);
    }

    [Fact]
    public async Task GoneFromBuyer_BackWithSeller_DepartureSeenOnlyAsTheTraceAtTheBuyer_IsReversalSignature()
    {
        // Buyer-confirmed delivery (no SELLER_ASSET_GONE), but a polling round
        // saw the trace arrive at the buyer — the item demonstrably left.
        var transaction = await CreateDeliveredAsync(
            evidence: DeliveryEvidence.BUYER_CONFIRMED, buyerTraceFirstSeenAt: Now.AddDays(-7), anomalySeenAt: PreviousRoundAnomalous);
        _inventory.SetPartnerTrace(SellerSteamId, TraceKey, context2: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.ReversalSignature, result.Verdict);
    }

    [Fact]
    public async Task SellerHasTheTrace_ButItsDepartureWasNeverObserved_IsAmbiguous_NotAReversal()
    {
        // Buyer confirmed receipt; nothing ever saw the item leave the seller.
        var transaction = await CreateDeliveredAsync(evidence: DeliveryEvidence.BUYER_CONFIRMED, anomalySeenAt: PreviousRoundAnomalous);
        _inventory.SetPartnerTrace(SellerSteamId, TraceKey, context2: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.AmbiguousDeparture, result.Verdict);
        Assert.True(result.SellerAssetReturned);
    }

    [Fact]
    public async Task GoneFromBothSides_IsAmbiguousDeparture()
    {
        var transaction = await CreateDeliveredAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN, anomalySeenAt: PreviousRoundAnomalous);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.AmbiguousDeparture, result.Verdict);
        Assert.False(result.BuyerHoldsItem);
        Assert.False(result.SellerAssetReturned);
    }

    [Fact]
    public async Task GoneFromBuyer_SellerUnreadable_IsAmbiguous_WithTheSellerSideUnknown()
    {
        var transaction = await CreateDeliveredAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN, anomalySeenAt: PreviousRoundAnomalous);
        _inventory.ForcedVisibility = InventoryVisibility.Unavailable;

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.AmbiguousDeparture, result.Verdict);
        Assert.Null(result.SellerAssetReturned);
    }

    [Fact]
    public async Task GoneAfterAContext2Sighting_IsAmbiguousDeparture_WithoutASellerRead()
    {
        // Protection had ended: the buyer may have traded it onward.
        var transaction = await CreateDeliveredAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN,
            unprotectedFirstSeenAt: Now.AddMinutes(-30), anomalySeenAt: PreviousRoundAnomalous);
        _inventory.SetPartnerTrace(SellerSteamId, TraceKey, context2: 1);

        var result = await Verify(transaction);

        Assert.Equal(SettlementVerdict.AmbiguousDeparture, result.Verdict);
        Assert.Empty(_inventory.PublicTraceSearches);
        Assert.DoesNotContain(_inventory.PartnerReads, r => r.SteamId == SellerSteamId);
    }

    // ================= T172r — rounds before PayoutEligibleAt =================

    [Fact]
    public async Task APairCompletedBeforeEligible_IsKept_AndPaysAtEligible_EvenIfTheBuyerMovedTheItem()
    {
        // Possible only with a gap shorter than the ten-minute lead: the first
        // read comes ten minutes ahead, so the seeded gap completes at
        // PayoutEligibleAt at the earliest. An operator may set less.
        var settings = Settings() with { UnprotectedSecondSightingMinutes = 5 };
        var eligible = Now.AddMinutes(10);
        var transaction = await CreateDeliveredAsync(payoutEligibleAt: eligible);
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);

        Assert.Equal(SettlementVerdict.Pending, (await Verify(transaction, settings)).Verdict);
        Assert.Null(transaction.SettlementSightingsCompletedAt);

        _clock.Advance(TimeSpan.FromMinutes(5));
        var completed = await Verify(transaction, settings);
        Assert.Equal(SettlementVerdict.Pending, completed.Verdict);
        Assert.Equal(Now, transaction.SettlementSightingsCompletedAt);

        // Protection is over; the buyer trades the item on.
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey);
        _clock.Advance(TimeSpan.FromMinutes(5).Subtract(TimeSpan.FromTicks(1)));
        Assert.Equal(SettlementVerdict.Pending, (await Verify(transaction, settings)).Verdict);

        _clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(eligible, Now);
        var atEligible = await Verify(transaction, settings);

        Assert.Equal(SettlementVerdict.Verified, atEligible.Verdict);
        // Two reads made the pair; nothing was read after it.
        Assert.Equal(2, _inventory.PartnerReads.Count);
    }

    [Fact]
    public async Task AReversalSeenBeforeEligible_IsConcludedOnlyFromEligibleOn()
    {
        var eligible = Now.AddMinutes(1);
        var transaction = await CreateDeliveredAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN,
            payoutEligibleAt: eligible, anomalySeenAt: Now.AddMinutes(-20));
        _inventory.SetPartnerTrace(SellerSteamId, TraceKey, context2: 1);

        var early = await Verify(transaction);
        Assert.Equal(SettlementVerdict.Pending, early.Verdict);
        Assert.Empty(_inventory.PublicTraceSearches);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(SettlementVerdict.ReversalSignature, (await Verify(transaction)).Verdict);
    }

    // ================= Buyer-confirmed delivery takes the same road =================

    [Fact]
    public async Task BuyerConfirmedDelivery_IsSettledByTheSameTwoSightings()
    {
        // Kabul kriteri 6: the confirmation route reaches payment only through
        // this check — one context-2 sighting is not enough there either.
        var transaction = await CreateDeliveredAsync(evidence: DeliveryEvidence.BUYER_CONFIRMED);
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context2: 1);

        var first = await Verify(transaction);
        _clock.Advance(TimeSpan.FromMinutes(10));
        var second = await Verify(transaction);

        Assert.Equal(SettlementVerdict.Pending, first.Verdict);
        Assert.Equal(SettlementVerdict.Verified, second.Verdict);
    }

    // ================= Helpers =================

    private Task<SettlementVerificationResult> Verify(Transaction transaction, SettlementSettings? settings = null) =>
        new SettlementVerificationService(
                Context, _inventory, NullLogger<SettlementVerificationService>.Instance,
                new TradeUrlParser(), _outbox, new FixedSettings(settings ?? Settings()), _clock)
            .VerifyAsync(transaction, CancellationToken.None);

    private static SettlementSettings Settings() =>
        new(SettlementDays: 7, UnreadableEscalationHours: 48, ReversalAutoRefundEnabled: false);

    private async Task SetSellerTradeUrlAsync()
    {
        var seller = await Context.Set<User>().SingleAsync(u => u.Id == _seller.Id);
        seller.SteamTradeUrl = TradeUrl(SellerSteamId, SellerToken);
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
    }

    private static string TradeUrl(string steamId64, string token) =>
        $"https://steamcommunity.com/tradeoffer/new/?partner={ulong.Parse(steamId64) - 76561197960265728UL}&token={token}";

    /// <summary>A certificate for <paramref name="newAssetId"/> with the look of <paramref name="originalAssetId"/>.</summary>
    private static string CertificateWithTraceOf(string originalAssetId, string newAssetId)
    {
        var (seed, wear) = Skinora.Shared.Tests.TestSupport.ItemCertificateBuilder.LookOf(originalAssetId);
        return Skinora.Shared.Tests.TestSupport.ItemCertificateBuilder.ForAsset(newAssetId, seed, wear);
    }

    private static InventoryItemSnapshot Snapshot(string assetId) =>
        new(
            AssetId: assetId,
            ClassId: ItemClassId,
            InstanceId: ItemInstanceId,
            Name: "AK-47 | Redline",
            MarketHashName: "AK-47 | Redline (Field-Tested)",
            IconUrl: null,
            Exterior: "Field-Tested",
            Type: "Rifle",
            InspectLink: null,
            IsTradeable: true);

    private async Task<Transaction> CreateDeliveredAsync(
        string? traceKey = "<default>",
        bool baseline = true,
        bool alreadyHeld = false,
        DeliveryEvidence evidence = DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN,
        DateTime? payoutEligibleAt = null,
        DateTime? unprotectedFirstSeenAt = null,
        DateTime? buyerTraceFirstSeenAt = null,
        DateTime? anomalySeenAt = null)
    {
        var nowUtc = Now;
        var deliveredAt = nowUtc.AddDays(-7).AddHours(-1);
        var key = traceKey == "<default>" ? TraceKey : traceKey;
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = TransactionStatus.ITEM_DELIVERED,
            SellerId = _seller.Id,
            BuyerId = _buyer.Id,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = BuyerSteamId,
            BuyerRefundAddress = ValidWallet2,
            BuyerTradeUrl = TradeUrl(BuyerSteamId, BuyerToken),
            ItemAssetId = ItemAssetId,
            ItemClassId = ItemClassId,
            ItemInstanceId = ItemInstanceId,
            ItemName = "AK-47 | Redline",
            StablecoinType = StablecoinType.USDT,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            SellerPayoutAddress = ValidWallet1,
            PaymentTimeoutMinutes = 1440,
            AcceptedAt = deliveredAt.AddHours(-3),
            Network = BlockchainNetwork.TRON,
            SellerReadyConfirmedAt = deliveredAt.AddHours(-2),
            PaymentReceivedAt = deliveredAt.AddHours(-1),
            ItemDeliveredAt = deliveredAt,
            DeliveryVerifiedAt = deliveredAt,
            DeliveryEvidence = evidence,
            PayoutEligibleAt = payoutEligibleAt ?? deliveredAt.AddDays(7),
            ItemTraceKey = key,
            ItemTraceConfirmedAt = key is null ? null : deliveredAt.AddHours(-2),
            BuyerTraceBaselineAt = baseline ? deliveredAt.AddHours(-2) : null,
            BuyerTraceAlreadyHeldAt = alreadyHeld ? deliveredAt.AddHours(-2) : null,
            BuyerTraceFirstSeenAt = buyerTraceFirstSeenAt
                ?? (evidence.HasFlag(DeliveryEvidence.BUYER_TRACE_SEEN) ? deliveredAt : null),
            BuyerTraceFirstSeenContext = buyerTraceFirstSeenAt is not null
                || evidence.HasFlag(DeliveryEvidence.BUYER_TRACE_SEEN) ? 16 : null,
            SettlementUnprotectedFirstSeenAt = unprotectedFirstSeenAt,
            SettlementAnomalySeenAt = anomalySeenAt,
        };
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();
        return transaction;
    }

    private sealed class FixedSettings(SettlementSettings settings) : ISettlementSettingsProvider
    {
        public Task<SettlementSettings> GetAsync(CancellationToken cancellationToken) => Task.FromResult(settings);
    }

    private sealed class RecordingOutbox : IOutboxService
    {
        public List<IDomainEvent> Published { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }
}
