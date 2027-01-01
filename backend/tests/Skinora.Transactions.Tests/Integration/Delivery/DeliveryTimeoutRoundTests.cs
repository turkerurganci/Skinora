using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Domain;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Delivery;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Tests.Helpers;
using Skinora.Transactions.Application.Settlement;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Transactions.Tests.Integration.Lifecycle;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.Delivery;

/// <summary>
/// T127 — <see cref="DeliveryTimeoutRound"/>, the 05 §4.4 verification round the
/// delivery timeout must run before it may cancel.
/// </summary>
/// <remarks>
/// <para>
/// Every test here is a decision about somebody's money, and the two directions
/// are not symmetric: a wrong cancellation refunds the buyer and records a
/// failure against a seller who may well have delivered, while a wrong hold only
/// delays. The suite is organised around that asymmetry — first what may
/// deliver, then what may NOT cancel, then the cost of repeating a round that
/// already concluded.
/// </para>
/// </remarks>
public class DeliveryTimeoutRoundTests : IntegrationTestBase
{
    static DeliveryTimeoutRoundTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        Skinora.Platform.Infrastructure.Persistence.PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private const string SellerSteamId = "76561198000000090";
    private const string BuyerSteamId = "76561198000000091";
    private const string AdminSteamId = "76561198000000092";
    private const string ItemAssetId = "27348562891";
    private const string ItemClassId = "310776959";
    private const string ItemInstanceId = "188530139";
    private const string ValidWallet1 = "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567";
    private const string ValidWallet2 = "TabcDEFGHJKLMNPQRSTUVWXYZ234567Xyz";
    private const ulong SteamId64ToId32Offset = 76561197960265728UL;

    private static readonly string BuyerTradeUrl =
        "https://steamcommunity.com/tradeoffer/new/"
        + $"?partner={ulong.Parse(BuyerSteamId) - SteamId64ToId32Offset}&token=AbCdEfGh";

    private User _seller = null!;
    private User _buyer = null!;
    private User _admin = null!;
    private FakeTimeProvider _clock = null!;
    private FakeSteamInventoryReader _inventory = null!;
    private RecordingOutboxService _outbox = null!;
    private ISteamTradeEligibilityChecker _steamEligibility = null!;
    private RecordingEscalator _escalator = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User
        {
            Id = Guid.NewGuid(),
            SteamId = SellerSteamId,
            SteamDisplayName = "Seller",
            WalletAddresses = { UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet1) },
        };
        _buyer = new User { Id = Guid.NewGuid(), SteamId = BuyerSteamId, SteamDisplayName = "Buyer" };
        _admin = new User { Id = Guid.NewGuid(), SteamId = AdminSteamId, SteamDisplayName = "Admin" };
        context.Set<User>().AddRange(_seller, _buyer, _admin);
        await context.SaveChangesAsync();

        _clock = new FakeTimeProvider(new DateTimeOffset(2026, 8, 15, 12, 0, 0, TimeSpan.Zero));
        _inventory = new FakeSteamInventoryReader();
        _outbox = new RecordingOutboxService();
        _steamEligibility = new FakeSteamTradeEligibilityChecker();
        _escalator = new RecordingEscalator();
    }

    // ================= What may deliver =================

    /// <summary>
    /// The arm the round exists for (05 §4.4): the deadline passed, but the
    /// evidence says the item arrived, so the transaction advances instead of
    /// being cancelled.
    /// </summary>
    [Fact]
    public async Task Complete_Evidence_Delivers_Instead_Of_Cancelling()
    {
        await OpenLaunchGateAsync();
        var transaction = await CreateOverdueAsync();
        RegisterBuyerCopies("99887766");   // seller's asset unregistered ⇒ gone

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Delivered, decision);
        // The round writes onto the caller's unit of work and never saves — the
        // scanner does, once per batch. Every persistence assertion below is
        // therefore also an assertion that the round left the right things
        // tracked.
        await Context.SaveChangesAsync();

        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, persisted.Status);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.DeliveryVerifiedAt);
        Assert.Equal(
            DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.INVENTORY_DELTA,
            persisted.DeliveryEvidence);
        // 06 §3.5 — this route is not the buyer's own word, so the column that
        // records that specific fact stays NULL.
        Assert.Null(persisted.BuyerConfirmedReceiptAt);
        // 06 §8.4 — exactly one asset appeared since the baseline, so it can be
        // named without guessing.
        Assert.Equal("99887766", persisted.DeliveredBuyerAssetId);

        // T129 — the settlement window opens on this route too (02 §4.5.1). A
        // delivery the platform inferred is no more final than one the buyer
        // confirmed: either way Steam lets the seller reverse it for 7 days.
        Assert.Equal(
            _clock.GetUtcNow().UtcDateTime.AddDays(SettlementSettingsProvider.DefaultSettlementDays),
            persisted.PayoutEligibleAt);

        // The audit trail the reputation map reads: SYSTEM actor, because this
        // conclusion is the platform's inference and not a user action.
        var history = await Context.Set<TransactionHistory>().AsNoTracking()
            .SingleAsync(h => h.TransactionId == transaction.Id);
        Assert.Equal(nameof(TransactionTrigger.DeliverItem), history.Trigger);
        Assert.Equal(ActorType.SYSTEM, history.ActorType);
        Assert.Equal(SeedConstants.SystemUserId, history.ActorId);

        // DEPLOY_RUNBOOK §H.3 reads the deliveries the open gate released too.
        var capture = await Context.Set<DeliveryEvidenceCapture>().AsNoTracking()
            .SingleAsync(c => c.TransactionId == transaction.Id);
        Assert.Equal(nameof(DeliveryVerdict.Delivered), capture.Verdict);
        Assert.False(capture.AutoReleaseGated);

        var evt = Assert.Single(_outbox.Published.OfType<TransactionStatusChangedEvent>());
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, evt.FromStatus);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, evt.ToStatus);
    }

    /// <summary>
    /// The transition may be refused for a reason the round cannot see (an
    /// emergency hold freezes every trigger, 05 §4.5). What must not survive is
    /// the stamp: this round shares its unit of work with the rest of the scan,
    /// so a leftover <c>DeliveryVerifiedAt</c> would be committed by somebody
    /// else's cancellation — and that field is the one holding the launch gate
    /// shut (DEPLOY_RUNBOOK §H).
    /// </summary>
    [Fact]
    public async Task Refused_Transition_Rolls_The_Delivery_Stamp_Back()
    {
        await OpenLaunchGateAsync();
        var transaction = await CreateOverdueAsync(onHold: true);
        RegisterBuyerCopies("99887766");

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        await Context.SaveChangesAsync();

        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, persisted.Status);
        Assert.Null(persisted.DeliveryVerifiedAt);
        Assert.Null(persisted.DeliveredBuyerAssetId);
        Assert.Empty(_outbox.Published);
    }

    // ================= What may not cancel =================

    /// <summary>
    /// The launch gate (DEPLOY_RUNBOOK §H.2). Evidence complete, gate closed:
    /// the round neither delivers nor cancels. Cancelling would be the plainly
    /// wrong direction — the evidence says the item reached the buyer — and
    /// delivering would release money on an inference no human has read.
    /// </summary>
    [Fact]
    public async Task Gated_Round_Neither_Delivers_Nor_Cancels_And_Leaves_The_Guard_Shut()
    {
        var transaction = await CreateOverdueAsync();   // gate closed (seed default)
        RegisterBuyerCopies("99887766");

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        await Context.SaveChangesAsync();

        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, persisted.Status);
        Assert.Null(persisted.CancelledAt);
        // The evidence IS persisted — only the timestamp waits (T125 F3).
        Assert.Equal(
            DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.INVENTORY_DELTA,
            persisted.DeliveryEvidence);
        Assert.Null(persisted.DeliveryVerifiedAt);

        // The reviewer's material (DEPLOY_RUNBOOK §H.3 queries exactly this).
        var capture = await Context.Set<DeliveryEvidenceCapture>().AsNoTracking()
            .SingleAsync(c => c.TransactionId == transaction.Id);
        Assert.Equal(nameof(DeliveryVerdict.InventoryEvidencePendingReview), capture.Verdict);
        Assert.True(capture.AutoReleaseGated);
    }

    /// <summary>
    /// 02 §9.2 / §10.1 — "işlem sessizce iptal edilmez, otomatik olarak
    /// dispute'a yükseltilir". The item left the seller and did not arrive: that
    /// is a finding about a seller, and where the item went is an admin's
    /// question rather than a timeout's.
    /// </summary>
    [Fact]
    public async Task Misdelivery_Signature_Escalates_Instead_Of_Cancelling()
    {
        var transaction = await CreateOverdueAsync();
        // Seller's asset unregistered (gone) and the buyer holds nothing new.

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        Assert.Equal([transaction.Id], _escalator.Escalations);
        await Context.SaveChangesAsync();

        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, persisted.Status);
        Assert.Null(persisted.CancelledAt);
        Assert.Equal(DeliveryEvidence.SELLER_ASSET_GONE, persisted.DeliveryEvidence);
        Assert.True(persisted.HasActiveDispute);

        var capture = await Context.Set<DeliveryEvidenceCapture>().AsNoTracking()
            .SingleAsync(c => c.TransactionId == transaction.Id);
        Assert.Equal(nameof(DeliveryVerdict.MisdeliverySignature), capture.Verdict);
    }

    /// <summary>
    /// <b>The money-safety centre of the K4 rule.</b> The seller's asset is gone
    /// and the buyer's inventory cannot be read, so nothing can be concluded —
    /// but something clearly left the seller. Cancelling here would refund a
    /// buyer who is very likely holding the item.
    /// </summary>
    /// <remarks>
    /// This is <see cref="DeliveryVerdict.Inconclusive"/>, not the misdelivery
    /// signature: 02 §10.1 demands both sides be READ before the platform
    /// accuses a seller, and a private buyer inventory is not a reading.
    /// </remarks>
    [Fact]
    public async Task Asset_Gone_With_An_Unreadable_Buyer_Side_Is_Held_Not_Cancelled()
    {
        var transaction = await CreateOverdueAsync();
        _inventory.ForcedBaselineVisibility = InventoryVisibility.Private;

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        Assert.Empty(_escalator.Escalations);
        await Context.SaveChangesAsync();

        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, persisted.Status);
        Assert.Null(persisted.CancelledAt);
    }

    /// <summary>
    /// 08 §2.3 — an unreachable Steam is absence of information, never a
    /// negative finding. A Steam outage is meant to be absorbed by freezing the
    /// phase, not by cancelling into it.
    /// </summary>
    [Fact]
    public async Task Unreadable_Seller_Side_Is_Held_Not_Cancelled()
    {
        var transaction = await CreateOverdueAsync();
        _inventory.ForcedVisibility = InventoryVisibility.Unavailable;
        _inventory.ForcedBaselineVisibility = InventoryVisibility.Unavailable;

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        await Context.SaveChangesAsync();

        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, persisted.Status);
        Assert.Equal(DeliveryEvidence.NONE, persisted.DeliveryEvidence);
        // A round that saw nothing is not evidence about anything.
        Assert.Empty(await Context.Set<DeliveryEvidenceCapture>().AsNoTracking().ToListAsync());
    }

    // ================= What may cancel =================

    /// <summary>
    /// 03 §4.4 — the seller simply did not send. Both sides read, nothing moved,
    /// so the timeout proceeds and the caller runs the cancellation path.
    /// </summary>
    [Fact]
    public async Task Item_Still_With_The_Seller_Authorises_The_Cancellation()
    {
        var transaction = await CreateOverdueAsync();
        RegisterSellerStillHoldsItem();

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Cancel, decision);
        // The round itself never cancels — it authorises. The shared timeout
        // path owns the transition, the refund event and the reputation refresh.
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, transaction.Status);
        Assert.Empty(_outbox.Published);
    }

    /// <summary>
    /// The other half of the K4 rule: the buyer's inventory being private does
    /// NOT block a cancellation when the item is demonstrably still with the
    /// seller. 02 §9.2 accepts a private buyer inventory and warns them their
    /// own confirmation is then the only route — refusing to cancel here would
    /// lock their money up with no exit but an admin.
    /// </summary>
    [Fact]
    public async Task Private_Buyer_Inventory_Does_Not_Block_A_Provable_Non_Delivery()
    {
        var transaction = await CreateOverdueAsync();
        RegisterSellerStillHoldsItem();
        _inventory.ForcedBaselineVisibility = InventoryVisibility.Private;

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Cancel, decision);
    }

    // ================= Repeating a concluded round =================

    /// <summary>
    /// A held transaction stays overdue forever, so the scanner reaches it on
    /// every pass. Re-deriving a conclusion already on record must not cost two
    /// rate-limited Steam reads each time (08 §2.2).
    /// </summary>
    [Fact]
    public async Task Second_Round_On_A_Gated_Delivery_Spends_No_Steam_Read()
    {
        var transaction = await CreateOverdueAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.INVENTORY_DELTA);

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        Assert.Empty(_inventory.ItemReadFreshness);
        Assert.Empty(_inventory.BaselineReadFreshness);
        // Nor a second capture row for an observation that never happened.
        await Context.SaveChangesAsync();
        Assert.Empty(await Context.Set<DeliveryEvidenceCapture>().AsNoTracking().ToListAsync());
    }

    /// <summary>
    /// And the reason that saving is safe rather than a trap: opening the gate
    /// still releases the transactions it was holding. The short-circuit skips
    /// the READ, not the decision — the gate is re-read every round.
    /// </summary>
    [Fact]
    public async Task Opening_The_Gate_Delivers_A_Held_Transaction_Without_Reading_Steam()
    {
        await OpenLaunchGateAsync();
        var transaction = await CreateOverdueAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.INVENTORY_DELTA);

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Delivered, decision);
        Assert.Empty(_inventory.ItemReadFreshness);
        Assert.Empty(_inventory.BaselineReadFreshness);
        await Context.SaveChangesAsync();

        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, persisted.Status);
    }

    /// <summary>
    /// The escalation is re-asserted rather than assumed. It is idempotent and
    /// costs one indexed read, and that is what makes a partially committed
    /// escalation self-healing: a pass that recorded the signature but lost its
    /// dispute raises one here instead of skipping past a finding nobody was
    /// ever told about.
    /// </summary>
    /// <remarks>
    /// The fixture is a recorded CAPTURE, not evidence flags — that is the
    /// distinction finding B1 turned on. Its twin,
    /// <see cref="Second_Round_On_An_Unread_Buyer_Side_Still_Does_Not_Escalate"/>,
    /// carries identical flags and must NOT reach this path.
    /// </remarks>
    [Fact]
    public async Task Second_Round_On_A_Misdelivery_Re_Asserts_The_Escalation_Without_Reading_Steam()
    {
        var transaction = await CreateOverdueAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE);
        await RecordCaptureAsync(transaction.Id, DeliveryVerdict.MisdeliverySignature);

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        Assert.Equal([transaction.Id], _escalator.Escalations);
        Assert.Empty(_inventory.ItemReadFreshness);
        Assert.Empty(_inventory.BaselineReadFreshness);
    }

    /// <summary>
    /// <b>T131 (T127 finding G3) — an admin ruling is the exit from the hold.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// Before this, the arm above was the only answer a misdelivery ever got:
    /// the row stayed PAYMENT_RECEIVED and overdue forever, so the buyer's money
    /// sat in escrow with no automatic exit while every scan re-derived the same
    /// held verdict. The hold exists because 02 §9.2 forbids cancelling a
    /// misdelivery <em>silently</em> — and once an admin has read the case and
    /// ruled, the cancellation is no longer silent.
    /// </para>
    /// <para>
    /// Still no Steam read: the release is a consequence of the ruling, not of a
    /// fresh look at the inventories.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task An_Admin_Ruling_Releases_The_Misdelivery_Hold_To_Cancellation()
    {
        var transaction = await CreateOverdueAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE);
        await RecordCaptureAsync(transaction.Id, DeliveryVerdict.MisdeliverySignature);
        _escalator.Outcome = MisdeliveryEscalationOutcome.AlreadyRuledByAdmin;

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Cancel, decision);
        Assert.Empty(_inventory.ItemReadFreshness);
        Assert.Empty(_inventory.BaselineReadFreshness);

        // T131 validation finding B1 — the release marks itself, because the
        // row it produces (PAYMENT_RECEIVED → CANCELLED_TIMEOUT) is the one
        // 06 §3.1 charges to the seller. Without the mark the reputation
        // aggregator and the cancel-cooldown evaluator both penalise the seller
        // whose ruling opened this very gate (03 §6.4).
        await Context.SaveChangesAsync();
        Assert.Equal(
            _clock.GetUtcNow().UtcDateTime,
            (await ReloadAsync(transaction.Id)).TimeoutReleasedByAdminRulingAt);
    }

    /// <summary>
    /// Only the release marks the row (T131 finding B1) — an ordinary,
    /// evidence-proven delivery timeout stays the seller's.
    /// </summary>
    /// <remarks>
    /// The negative half of the test above. The stamp is what removes a row from
    /// both responsibility maps, so a producer that set it on the wrong arm
    /// would silently erase the strongest negative signal 02 §13 defines —
    /// non-delivery — and nothing downstream would notice.
    /// </remarks>
    [Fact]
    public async Task An_Ordinary_Delivery_Timeout_Is_Not_Marked_As_Admin_Released()
    {
        // Same fixture as Item_Still_With_The_Seller_Authorises_The_Cancellation:
        // the platform read the seller's inventory and the item is still in it.
        var transaction = await CreateOverdueAsync();
        RegisterSellerStillHoldsItem();

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Cancel, decision);
        await Context.SaveChangesAsync();
        Assert.Null((await ReloadAsync(transaction.Id)).TimeoutReleasedByAdminRulingAt);
    }

    /// <summary>
    /// <b>08 §2.2a — a delivery timeout the BUYER's account made impossible is
    /// stamped, so neither responsibility map charges it to the seller.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// The 2026-09-02 rehearsal in one fixture: the item is demonstrably still
    /// with the seller, which is normally the whole proof of non-delivery — but
    /// the buyer's Steam account is limited, so no trade could have reached them
    /// and nothing the seller did or failed to do changed the outcome. The
    /// cancellation still proceeds and the buyer is still refunded; what the
    /// stamp removes is the fault, not the exit.
    /// </para>
    /// <para>
    /// Pinned here rather than only at the consumers because the producer is the
    /// half nothing else can observe: a column that is never written and a
    /// consumer that correctly skips a column nobody writes look identical from
    /// every test downstream.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(SteamTradeEligibilityStatus.Limited)]
    [InlineData(SteamTradeEligibilityStatus.TooNew)]
    public async Task Delivery_Timeout_Blocked_By_The_Buyers_Account_Is_Stamped(
        SteamTradeEligibilityStatus buyerStatus)
    {
        var transaction = await CreateOverdueAsync();
        RegisterSellerStillHoldsItem();
        _steamEligibility = buyerStatus == SteamTradeEligibilityStatus.Limited
            ? FakeSteamTradeEligibilityChecker.Limited()
            : FakeSteamTradeEligibilityChecker.TooNew(4);

        var decision = await Run(transaction);

        // The cancellation is NOT withheld — the money must still leave escrow.
        Assert.Equal(DeliveryTimeoutDecision.Cancel, decision);
        await Context.SaveChangesAsync();
        Assert.Equal(
            _clock.GetUtcNow().UtcDateTime,
            (await ReloadAsync(transaction.Id)).TimeoutBlockedByCounterpartyAt);
    }

    /// <summary>
    /// <b>08 §2.2a — an unreadable Steam answer leaves the stamp unset.</b>
    /// </summary>
    /// <remarks>
    /// The negative half, and the one that matters more: "Steam could not be
    /// asked" is not evidence that the buyer blocked anything. Clearing fault
    /// from silence would let any Steam Community outage erase real
    /// non-delivery from every seller's record — the strongest negative signal
    /// 02 §13 defines, deleted by an outage nobody at fault caused.
    /// </remarks>
    [Theory]
    [InlineData(SteamTradeEligibilityStatus.Unknown)]
    [InlineData(SteamTradeEligibilityStatus.Eligible)]
    public async Task Delivery_Timeout_Is_Not_Stamped_Without_A_Positive_Finding(
        SteamTradeEligibilityStatus buyerStatus)
    {
        var transaction = await CreateOverdueAsync();
        RegisterSellerStillHoldsItem();
        _steamEligibility = buyerStatus == SteamTradeEligibilityStatus.Unknown
            ? FakeSteamTradeEligibilityChecker.Unknown()
            : new FakeSteamTradeEligibilityChecker();

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Cancel, decision);
        await Context.SaveChangesAsync();
        Assert.Null((await ReloadAsync(transaction.Id)).TimeoutBlockedByCounterpartyAt);
    }

    /// <summary>
    /// <b>T131 finding N2 — a ruling the escalator reports as made WITHOUT the
    /// signature keeps the hold.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// The round's own share of N2 is small and exact: it must treat
    /// <see cref="MisdeliveryEscalationOutcome.ReEscalatedAfterRuling"/> like
    /// every other non-release answer. Which rulings qualify is the escalator's
    /// call — it is the side that can see the dispute — and is pinned in
    /// <c>MisdeliveryDisputeEscalatorTests</c>.
    /// </para>
    /// <para>
    /// The row must also stay unmarked: it was not released, so nothing may
    /// later read it as a cancellation an admin authorised.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_Ruling_Made_Without_The_Signature_Does_Not_Release_The_Hold()
    {
        var transaction = await CreateOverdueAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE);
        await RecordCaptureAsync(transaction.Id, DeliveryVerdict.MisdeliverySignature);
        _escalator.Outcome = MisdeliveryEscalationOutcome.ReEscalatedAfterRuling;

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        await Context.SaveChangesAsync();
        Assert.Null((await ReloadAsync(transaction.Id)).TimeoutReleasedByAdminRulingAt);
    }

    /// <summary>
    /// The round sources the escalator's N2 input correctly: the EARLIEST
    /// recorded signature on a re-entry, and its own clock on the round that
    /// establishes one (T131 finding N2).
    /// </summary>
    /// <remarks>
    /// The escalator compares this value against the dispute's
    /// <c>ResolvedAt</c>, so a round that passed "now" on a re-entry would turn
    /// every ruling into one made "before the signature" and re-escalate cases
    /// an admin had already decided with the evidence in hand — while a round
    /// that passed the LATEST capture would do the same the moment a second
    /// round re-recorded the finding.
    /// </remarks>
    [Fact]
    public async Task The_Escalator_Is_Told_When_The_Signature_Was_First_Observed()
    {
        var transaction = await CreateOverdueAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE);
        var firstObservedAt = _clock.GetUtcNow().UtcDateTime.AddHours(-3);
        await RecordCaptureAsync(
            transaction.Id, DeliveryVerdict.MisdeliverySignature, observedAt: firstObservedAt);
        // A later round re-recorded the same finding. The first one is still the
        // moment the case reached the admin queue.
        await RecordCaptureAsync(
            transaction.Id, DeliveryVerdict.MisdeliverySignature,
            observedAt: _clock.GetUtcNow().UtcDateTime.AddHours(-1));

        await Run(transaction);

        Assert.Equal(firstObservedAt, Assert.Single(_escalator.SignatureTimes));
    }

    /// <summary>
    /// The twin of the test above, and the reason the release keys on
    /// <see cref="MisdeliveryEscalationOutcome.AlreadyRuledByAdmin"/> rather than
    /// on "the dispute is no longer active": CLOSED is the system's own
    /// auto-resolution (06 §2.10), so nobody looked and a cancellation here
    /// would still be the silent one 02 §9.2 forbids.
    /// </summary>
    [Fact]
    public async Task A_System_Closed_Dispute_Does_Not_Release_The_Hold()
    {
        var transaction = await CreateOverdueAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE);
        await RecordCaptureAsync(transaction.Id, DeliveryVerdict.MisdeliverySignature);
        _escalator.Outcome = MisdeliveryEscalationOutcome.AlreadyResolved;

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
    }

    /// <summary>
    /// <b>T131 finding N2 — the FIRST round that establishes a signature never
    /// releases on an existing ruling.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// A dispute can already be settled when the signature is first derived: the
    /// buyer opened one, an admin ruled, and only afterwards did the seller's
    /// asset leave. Both arms of the round answer the escalator, and an earlier
    /// version read its answer the same way on both — which made this case
    /// cancel the transaction and refund the buyer on a ruling whose author had
    /// never seen the signature, quietly reversing a seller-favour decision and
    /// leaving a seller whose item was already gone with neither the item nor
    /// the money.
    /// </para>
    /// <para>
    /// The fix is in what the round TELLS the escalator, not in how it reads the
    /// answer: on this arm the signature is being established right now, so
    /// "now" is passed as its first observation and every existing ruling
    /// necessarily predates it. The escalator answers
    /// <see cref="MisdeliveryEscalationOutcome.ReEscalatedAfterRuling"/> — it
    /// puts the case back in the admin queue — and the round keeps holding.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task A_First_Round_Signature_Does_Not_Release_On_A_Ruling_That_Predates_It()
    {
        // Same fixture as Misdelivery_Signature_Escalates_Instead_Of_Cancelling:
        // the seller's asset is gone and the buyer holds nothing new.
        var transaction = await CreateOverdueAsync();
        _escalator.Outcome = MisdeliveryEscalationOutcome.ReEscalatedAfterRuling;

        var decision = await Run(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        Assert.Equal([transaction.Id], _escalator.Escalations);
        await Context.SaveChangesAsync();
        Assert.Null((await ReloadAsync(transaction.Id)).TimeoutReleasedByAdminRulingAt);

        // The signature is established by THIS round, so the escalator is told
        // "now" — which is what makes any existing ruling predate it.
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, Assert.Single(_escalator.SignatureTimes));
    }

    /// <summary>
    /// <b>Finding B1 — the round must not apply on pass two the conclusion the
    /// engine refused on pass one.</b>
    /// </summary>
    /// <remarks>
    /// <para>
    /// The seller's asset is gone and the buyer's inventory is private. The
    /// engine verdicts <see cref="DeliveryVerdict.Inconclusive"/> — 02 §10.1
    /// wants both sides READ before the platform accuses a seller — and the
    /// round holds. But the observation is persisted, and
    /// <c>SELLER_ASSET_GONE</c> without <c>INVENTORY_DELTA</c> is precisely what
    /// <c>IsMisdeliverySignature()</c> tests, so a re-entry gate reading the
    /// flags would fire on the very next pass and open a dispute against a
    /// seller who may well have delivered — 30 seconds after the round that
    /// deliberately declined to.
    /// </para>
    /// <para>
    /// Both passes run the full engine here. That is the point: nothing was
    /// concluded, so nothing may be short-circuited.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task Second_Round_On_An_Unread_Buyer_Side_Still_Does_Not_Escalate()
    {
        var transaction = await CreateOverdueAsync();
        _inventory.ForcedBaselineVisibility = InventoryVisibility.Private;

        Assert.Equal(DeliveryTimeoutDecision.Held, await Run(transaction));
        await Context.SaveChangesAsync();

        // The flags the old gate read are on record — the fixture is real.
        var afterFirstRound = await ReloadAsync(transaction.Id);
        Assert.True(afterFirstRound.DeliveryEvidence.IsMisdeliverySignature());
        Assert.Empty(await Context.Set<DeliveryEvidenceCapture>().AsNoTracking().ToListAsync());

        _clock.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(DeliveryTimeoutDecision.Held, await Run(transaction));
        await Context.SaveChangesAsync();

        Assert.Empty(_escalator.Escalations);
        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, persisted.Status);
        Assert.False(persisted.HasActiveDispute);
        Assert.Null(persisted.CancelledAt);
    }

    /// <summary>
    /// The scanner's fairness window (finding B2) is ordered by this stamp, so
    /// every round must write it — including the arms that conclude nothing,
    /// which are exactly the rows that would otherwise never yield their slot.
    /// </summary>
    [Fact]
    public async Task Every_Round_Stamps_When_The_Row_Was_Last_Examined()
    {
        var transaction = await CreateOverdueAsync();
        _inventory.ForcedVisibility = InventoryVisibility.Unavailable;
        _inventory.ForcedBaselineVisibility = InventoryVisibility.Unavailable;

        var firstRoundAt = _clock.GetUtcNow().UtcDateTime;
        Assert.Equal(DeliveryTimeoutDecision.Held, await Run(transaction));
        await Context.SaveChangesAsync();
        Assert.Equal(firstRoundAt, (await ReloadAsync(transaction.Id)).DeliveryRoundAt);

        _clock.Advance(TimeSpan.FromMinutes(20));
        var secondRoundAt = _clock.GetUtcNow().UtcDateTime;

        Assert.Equal(DeliveryTimeoutDecision.Held, await Run(transaction));
        await Context.SaveChangesAsync();
        Assert.Equal(secondRoundAt, (await ReloadAsync(transaction.Id)).DeliveryRoundAt);
    }

    /// <summary>
    /// And the short-circuits stamp too — a row an admin already owns is the
    /// most persistent occupant of the window, so it is the one that must
    /// hand its slot back.
    /// </summary>
    [Fact]
    public async Task A_Short_Circuited_Round_Stamps_The_Examination_Too()
    {
        var transaction = await CreateOverdueAsync(
            evidence: DeliveryEvidence.SELLER_ASSET_GONE);
        await RecordCaptureAsync(transaction.Id, DeliveryVerdict.MisdeliverySignature);

        Assert.Equal(DeliveryTimeoutDecision.Held, await Run(transaction));
        await Context.SaveChangesAsync();

        Assert.Equal(
            _clock.GetUtcNow().UtcDateTime,
            (await ReloadAsync(transaction.Id)).DeliveryRoundAt);
    }

    /// <summary>
    /// 02 §10.1 requires the dispute path to re-run the rules "taze olarak", and
    /// the same reasoning binds harder here: this round decides whether money
    /// moves, and the sidecar's 120-second cache can still show an item the
    /// seller traded away two minutes ago.
    /// </summary>
    [Fact]
    public async Task Round_Reads_Steam_Fresh()
    {
        var transaction = await CreateOverdueAsync();
        RegisterSellerStillHoldsItem();

        await Run(transaction);

        Assert.Equal([InventoryReadFreshness.Fresh], _inventory.ItemReadFreshness);
        Assert.Equal([InventoryReadFreshness.Fresh], _inventory.BaselineReadFreshness);
    }

    // ================= T172g — the trace route at the deadline (kabul kriteri 5) =================

    private static readonly string TraceKey = FakeSteamInventoryReader.DefaultTraceKeyFor(ItemAssetId);

    private async Task<DeliveryTimeoutDecision> RunTrace(Transaction transaction)
    {
        var tracked = await Context.Set<Transaction>().FirstAsync(t => t.Id == transaction.Id);
        return await BuildSut(withTrace: true).RunAsync(tracked, CancellationToken.None);
    }

    private async Task<Transaction> CreateOverdueTraceAsync(int deadlinePassedMinutes = 1)
    {
        var transaction = await CreateOverdueAsync();
        var row = await Context.Set<Transaction>().FirstAsync(t => t.Id == transaction.Id);
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        row.ItemTraceKey = TraceKey;
        row.ItemTraceConfirmedAt = nowUtc.AddHours(-3);
        row.BuyerTraceBaselineAt = nowUtc.AddHours(-3);
        row.DeliveryDeadline = nowUtc.AddMinutes(-deadlinePassedMinutes);
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
        return row;
    }

    [Fact]
    public async Task Trace_S18_Trade_Protected_At_The_Buyer_Delivers_Instead_Of_Escalating()
    {
        // S18 (2026-12-05): gone from the seller, invisible in the buyer's
        // PUBLIC inventory, in context 16. Before T172g this was a misdelivery
        // signature → dispute → refund. Gate closed (seed default).
        var transaction = await CreateOverdueTraceAsync();
        _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context16: 1);

        var decision = await RunTrace(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Delivered, decision);
        Assert.Empty(_escalator.Escalations);
        await Context.SaveChangesAsync();
        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(TransactionStatus.ITEM_DELIVERED, persisted.Status);
        Assert.Equal(DeliveryEvidence.SELLER_ASSET_GONE | DeliveryEvidence.BUYER_TRACE_SEEN, persisted.DeliveryEvidence);
        // The settlement window opens: the frequent trace reading starts there.
        Assert.Equal(
            _clock.GetUtcNow().UtcDateTime.AddDays(SettlementSettingsProvider.DefaultSettlementDays),
            persisted.PayoutEligibleAt);
        Assert.Null(persisted.SettlementVerifiedAt);
    }

    [Fact]
    public async Task Trace_Item_Still_With_The_Seller_Authorises_The_Cancellation()
    {
        var transaction = await CreateOverdueTraceAsync();
        RegisterSellerStillHoldsItem();

        var decision = await RunTrace(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Cancel, decision);
        Assert.Empty(_escalator.Escalations);
    }

    [Fact]
    public async Task Trace_Gone_From_The_Seller_And_Absent_At_The_Buyer_Escalates()
    {
        // Both sides READ, the trace is nowhere at the buyer — the misdelivery path.
        var transaction = await CreateOverdueTraceAsync();

        var decision = await RunTrace(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        Assert.Equal([transaction.Id], _escalator.Escalations);
    }

    [Fact]
    public async Task Trace_Buyer_Unreadable_Is_Held_And_Does_Not_Alert_Before_The_Threshold()
    {
        var transaction = await CreateOverdueTraceAsync(deadlinePassedMinutes: 47 * 60);
        _inventory.ForcePartnerOutcome(BuyerSteamId, PartnerTraceReadOutcome.Unreadable);

        var decision = await RunTrace(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        Assert.Empty(_escalator.Escalations);
        Assert.Empty(_outbox.Published);
        await Context.SaveChangesAsync();
        Assert.Null((await ReloadAsync(transaction.Id)).DeliveryUnreadableAlertedAt);
    }

    [Fact]
    public async Task Trace_Buyer_Unreadable_Past_The_Threshold_Alerts_Admins_Once_And_Moves_No_Money()
    {
        // Plan K5: settlement.unreadable_escalation_hours (48) after the deadline.
        var transaction = await CreateOverdueTraceAsync(deadlinePassedMinutes: 48 * 60);
        _inventory.ForcePartnerOutcome(BuyerSteamId, PartnerTraceReadOutcome.Unreadable);

        var decision = await RunTrace(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        var alert = Assert.IsType<SettlementReviewRequiredEvent>(Assert.Single(_outbox.Published));
        Assert.Equal(SettlementReviewReasons.DeliveryBuyerUnreadable, alert.Reason);
        Assert.Equal(transaction.Id, alert.TransactionId);
        await Context.SaveChangesAsync();
        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.DeliveryUnreadableAlertedAt);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, persisted.Status);
        Assert.Null(persisted.CancelledAt);
        // Not a settlement escalation: the column stays for settlement findings.
        Assert.Null(persisted.SettlementEscalationReason);

        // Next round: still unreadable, no second alert.
        _clock.Advance(TimeSpan.FromMinutes(15));
        await RunTrace(persisted);
        Assert.Single(_outbox.Published);
    }

    [Fact]
    public async Task Trace_Buyer_Unreadable_With_The_Seller_Still_Holding_Does_Not_Alert()
    {
        // The alert is for "item left, nobody can see where" — not for a seller
        // who never sent (that row is cancellable on its own).
        var transaction = await CreateOverdueTraceAsync(deadlinePassedMinutes: 72 * 60);
        RegisterSellerStillHoldsItem();
        _inventory.ForcePartnerOutcome(BuyerSteamId, PartnerTraceReadOutcome.Unreadable);

        var decision = await RunTrace(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Cancel, decision);
        Assert.Empty(_outbox.Published);
    }

    [Fact]
    public async Task Trace_Buyer_Unreadable_Alert_Threshold_Comes_From_The_Setting()
    {
        await Context.ConfigureSettingAsync(SettlementSettingsProvider.UnreadableEscalationHoursKey, "6");
        var transaction = await CreateOverdueTraceAsync(deadlinePassedMinutes: 6 * 60);
        _inventory.ForcePartnerOutcome(BuyerSteamId, PartnerTraceReadOutcome.Unreadable);

        await RunTrace(transaction);

        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    // ================= T228 — the seller side stays unreadable =================

    private const string SellerUnreadableReason = "DELIVERY_SELLER_UNREADABLE";

    private void MakeSeller(string state)
    {
        _inventory.ForcedNoInventory = state == "NoInventory";
        _inventory.ForcedIncomplete = state == "Incomplete";
        _inventory.ForcedVisibility = state switch
        {
            "Private" => InventoryVisibility.Private,
            "Unavailable" => InventoryVisibility.Unavailable,
            _ => null,
        };
    }

    private async Task UpdateAsync(Transaction transaction, Action<Transaction> change)
    {
        change(await Context.Set<Transaction>().FirstAsync(t => t.Id == transaction.Id));
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
    }

    [Theory]
    [InlineData("Unavailable")]
    [InlineData("Private")]
    [InlineData("NoInventory")]
    [InlineData("Incomplete")]
    public async Task Seller_Unreadable_Past_The_Threshold_Alerts_Admins_Once_And_Moves_No_Money(string state)
    {
        var transaction = await CreateOverdueTraceAsync(deadlinePassedMinutes: 48 * 60);
        MakeSeller(state);

        var decision = await RunTrace(transaction);

        Assert.Equal(DeliveryTimeoutDecision.Held, decision);
        var alert = Assert.IsType<SettlementReviewRequiredEvent>(Assert.Single(_outbox.Published));
        Assert.Equal(SellerUnreadableReason, alert.Reason);
        Assert.Equal(transaction.Id, alert.TransactionId);
        await Context.SaveChangesAsync();
        var persisted = await ReloadAsync(transaction.Id);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, persisted.DeliveryUnreadableAlertedAt);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, persisted.Status);
        Assert.Null(persisted.CancelledAt);
        Assert.Null(persisted.DeliveryVerifiedAt);
        Assert.Null(persisted.PayoutEligibleAt);
        Assert.Null(persisted.SettlementEscalationReason);
        Assert.Empty(_escalator.Escalations);

        // Days later, still unreadable: nobody is told twice.
        _clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(DeliveryTimeoutDecision.Held, await RunTrace(persisted));
        Assert.Single(_outbox.Published);
    }

    [Fact]
    public async Task Seller_Unreadable_Before_The_Threshold_Does_Not_Alert()
    {
        var transaction = await CreateOverdueTraceAsync(deadlinePassedMinutes: 48 * 60 - 1);
        MakeSeller("Unavailable");

        Assert.Equal(DeliveryTimeoutDecision.Held, await RunTrace(transaction));

        Assert.Empty(_outbox.Published);
    }

    [Theory]
    [InlineData(false, DeliveryTimeoutDecision.Cancel)]
    [InlineData(true, DeliveryTimeoutDecision.Delivered)]
    public async Task Seller_Readable_Again_After_The_Alert_Follows_The_Ordinary_Course(
        bool itemReachedTheBuyer, DeliveryTimeoutDecision expected)
    {
        var transaction = await CreateOverdueTraceAsync(deadlinePassedMinutes: 72 * 60);
        if (itemReachedTheBuyer) _inventory.SetPartnerTrace(BuyerSteamId, TraceKey, context16: 1);
        else RegisterSellerStillHoldsItem();
        MakeSeller("Unavailable");

        // Even with the item seen at the buyer: the rule needs the seller's half too.
        Assert.Equal(DeliveryTimeoutDecision.Held, await RunTrace(transaction));
        await Context.SaveChangesAsync();
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());

        MakeSeller("Readable");
        Assert.Equal(expected, await RunTrace(transaction));
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    /// <summary>
    /// A Steam outage freezes the delivery clock, and the release restarts the
    /// overdue clock, so the outage itself never becomes one alert per
    /// transaction. Frozen rows do not reach this round at all
    /// (<c>DeadlineScannerJobTests.Scanner_Skips_Overdue_When_Frozen</c>).
    /// </summary>
    [Theory]
    [InlineData(60)]
    [InlineData(47 * 60)]
    public async Task A_Steam_Outage_Does_Not_Count_Towards_The_Seller_Alert(int overdueMinutesBefore)
    {
        var transaction = await CreateOverdueTraceAsync(overdueMinutesBefore);
        MakeSeller("Unavailable");
        var scheduler = new Timeouts.CapturingJobScheduler();
        var freeze = new Skinora.Transactions.Application.Timeouts.TimeoutFreezeService(
            Context, scheduler,
            new Skinora.Transactions.Application.Timeouts.TimeoutSchedulingService(Context, scheduler, _clock),
            _clock);

        Assert.Equal(1, await freeze.FreezeManyAsync(TimeoutFreezeReason.STEAM_OUTAGE, CancellationToken.None));
        _clock.Advance(TimeSpan.FromDays(4));
        Assert.Equal(1, await freeze.ResumeManyAsync(TimeoutFreezeReason.STEAM_OUTAGE, CancellationToken.None));
        Context.ChangeTracker.Clear();

        await RunTrace(transaction);
        _clock.Advance(TimeSpan.FromHours(47));
        await RunTrace(transaction);
        Assert.Empty(_outbox.Published);

        // 48 h of running clock after the outage the alert is due.
        _clock.Advance(TimeSpan.FromHours(1));
        await RunTrace(transaction);
        Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
    }

    /// <summary>
    /// The seller's half was recorded by an earlier round. If the buyer side is
    /// read and empty, the seller side blocks the verdict; if the buyer side is
    /// unreadable, its read alone would settle it.
    /// </summary>
    [Theory]
    [InlineData(PartnerTraceReadOutcome.Read, SellerUnreadableReason)]
    [InlineData(PartnerTraceReadOutcome.Unreadable, SettlementReviewReasons.DeliveryBuyerUnreadable)]
    public async Task Gone_Seen_Earlier_The_Alert_Names_The_Side_That_Blocks_The_Verdict(
        PartnerTraceReadOutcome buyerRead, string expectedReason)
    {
        var transaction = await CreateOverdueTraceAsync(deadlinePassedMinutes: 72 * 60);
        await UpdateAsync(transaction, t => t.DeliveryEvidence = DeliveryEvidence.SELLER_ASSET_GONE);
        MakeSeller("Unavailable");
        if (buyerRead != PartnerTraceReadOutcome.Read) _inventory.ForcePartnerOutcome(BuyerSteamId, buyerRead);

        Assert.Equal(DeliveryTimeoutDecision.Held, await RunTrace(transaction));

        var alert = Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        Assert.Equal(expectedReason, alert.Reason);
    }

    [Fact]
    public async Task Seller_Unreadable_On_The_Class_Count_Route_Alerts_Too()
    {
        var transaction = await CreateOverdueAsync();
        await UpdateAsync(transaction, t => t.DeliveryDeadline = _clock.GetUtcNow().UtcDateTime.AddHours(-48));
        MakeSeller("Unavailable");

        Assert.Equal(DeliveryTimeoutDecision.Held, await Run(transaction));

        var alert = Assert.Single(_outbox.Published.OfType<SettlementReviewRequiredEvent>());
        Assert.Equal(SellerUnreadableReason, alert.Reason);
    }

    // ================= Helpers =================

    private async Task<DeliveryTimeoutDecision> Run(Transaction transaction)
    {
        var tracked = await Context.Set<Transaction>().FirstAsync(t => t.Id == transaction.Id);
        return await BuildSut().RunAsync(tracked, CancellationToken.None);
    }


    private DeliveryTimeoutRound BuildSut(bool withTrace = false) =>
        new(Context,
            // The real engine: this round's entire safety argument is about how
            // it reacts to each verdict, so a stubbed engine would test nothing.
            // T172g — with the trade-url parser the trace route can read the
            // buyer's partner inventory.
            new DeliveryVerificationService(
                Context, _inventory, NullLogger<DeliveryVerificationService>.Instance, _clock,
                withTrace ? new Skinora.Users.Application.Settings.TradeUrlParser() : null,
                withTrace ? _outbox : null),
            _escalator,
            // T129 — the real provider (documented defaults when the settings
            // rows are absent), so the round opens a settlement window exactly
            // as production does.
            new SettlementSettingsProvider(Context),
            _outbox,
            _steamEligibility,
            NullLogger<DeliveryTimeoutRound>.Instance,
            _clock);

    private Task OpenLaunchGateAsync() =>
        Context.ConfigureSettingAsync(DeliveryVerificationService.AutoReleaseSettingKey, "true");

    private void RegisterSellerStillHoldsItem() =>
        _inventory.Register(SellerSteamId, NewSnapshot(ItemAssetId));

    private void RegisterBuyerCopies(params string[] assetIds)
    {
        foreach (var assetId in assetIds)
            _inventory.Register(BuyerSteamId, NewSnapshot(assetId));
    }

    private static InventoryItemSnapshot NewSnapshot(string assetId) =>
        new(AssetId: assetId,
            ClassId: ItemClassId,
            InstanceId: ItemInstanceId,
            Name: "AK-47 | Redline",
            MarketHashName: "AK-47 | Redline (Field-Tested)",
            IconUrl: null,
            Exterior: "Field-Tested",
            Type: "Rifle",
            InspectLink: null,
            IsTradeable: true);

    private async Task<Transaction> ReloadAsync(Guid transactionId)
    {
        Context.ChangeTracker.Clear();
        return await Context.Set<Transaction>().FirstAsync(t => t.Id == transactionId);
    }

    /// <summary>
    /// Seed the record of a conclusion an earlier round reached — the row the
    /// re-entry gate reads (06 §3.5a).
    /// </summary>
    private async Task RecordCaptureAsync(
        Guid transactionId, DeliveryVerdict verdict, DateTime? observedAt = null)
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        Context.Set<DeliveryEvidenceCapture>().Add(new DeliveryEvidenceCapture
        {
            TransactionId = transactionId,
            ObservedAt = observedAt ?? nowUtc,
            Verdict = verdict.ToString(),
            Evidence = DeliveryEvidence.SELLER_ASSET_GONE,
            AutoReleaseGated = false,
            Payload = "{}",
            CreatedAt = nowUtc,
        });
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
    }

    /// <summary>
    /// A transaction whose delivery window has already elapsed — the state the
    /// scanner hands this round.
    /// </summary>
    private async Task<Transaction> CreateOverdueAsync(
        DeliveryEvidence evidence = DeliveryEvidence.NONE,
        bool onHold = false)
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = TransactionStatus.PAYMENT_RECEIVED,
            SellerId = _seller.Id,
            BuyerId = _buyer.Id,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = BuyerSteamId,
            BuyerRefundAddress = ValidWallet2,
            BuyerTradeUrl = BuyerTradeUrl,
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
            AcceptedAt = nowUtc.AddHours(-4),
            Network = Skinora.Shared.Enums.BlockchainNetwork.TRON,
            SellerReadyConfirmedAt = nowUtc.AddHours(-3),
            PaymentReceivedAt = nowUtc.AddHours(-2),
            DeliveryDeadline = nowUtc.AddMinutes(-1),
            DeliveryEvidence = evidence,
            // The baseline is present throughout so the inventory path is
            // genuinely open and each test exercises its own rule rather than a
            // missing snapshot (06 §3.5).
            BuyerBaselineClassCount = 0,
            BuyerBaselineAssetIds = JsonSerializer.Serialize(Array.Empty<string>()),
            BuyerBaselineCapturedAt = nowUtc.AddHours(-3),
            // CK_Transactions_Hold + CK_Transactions_FreezeHold_Reverse.
            IsOnHold = onHold,
            EmergencyHoldAt = onHold ? nowUtc.AddMinutes(-5) : null,
            EmergencyHoldReason = onHold ? "Test emergency hold" : null,
            EmergencyHoldByAdminId = onHold ? _admin.Id : null,
            TimeoutFrozenAt = onHold ? nowUtc.AddMinutes(-5) : null,
            TimeoutFreezeReason = onHold ? TimeoutFreezeReason.EMERGENCY_HOLD : null,
            TimeoutRemainingSeconds = onHold ? 3600 : null,
        };
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
        return transaction;
    }

    /// <summary>
    /// Records the port calls. What the real adapter WRITES is
    /// <c>MisdeliveryDisputeEscalatorTests</c> in the Disputes suite — the
    /// module direction (Disputes → Transactions) keeps it out of reach here,
    /// which is exactly why the escalation is a port.
    /// </summary>
    private sealed class RecordingEscalator : IDeliveryMisdeliveryEscalator
    {
        public List<Guid> Escalations { get; } = [];

        /// <summary>
        /// What the adapter answers. T131 made this decisive rather than
        /// diagnostic: <c>AlreadyRuledByAdmin</c> is what releases the round's
        /// hold, so the round's behaviour has to be exercised against each
        /// answer the real adapter can give.
        /// </summary>
        public MisdeliveryEscalationOutcome Outcome { get; set; } =
            MisdeliveryEscalationOutcome.Opened;

        /// <summary>
        /// The signature times the round passed in, in call order. T131 finding
        /// N2 turned this argument into the adapter's whole decision input, so
        /// the round's duty is to source it correctly: the recorded capture's
        /// observation on a re-entry, "now" on the round that establishes it.
        /// </summary>
        public List<DateTime> SignatureTimes { get; } = [];

        public Task<MisdeliveryEscalationOutcome> EscalateAsync(
            Transaction transaction,
            DateTime occurredAtUtc,
            DateTime signatureFirstObservedAtUtc,
            CancellationToken cancellationToken)
        {
            Escalations.Add(transaction.Id);
            SignatureTimes.Add(signatureFirstObservedAtUtc);
            transaction.HasActiveDispute = true;
            return Task.FromResult(Outcome);
        }
    }

    private sealed class RecordingOutboxService : IOutboxService
    {
        public List<IDomainEvent> Published { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            return Task.CompletedTask;
        }
    }
}
