using System.Text.Json;
using Skinora.API.Outbox;
using Skinora.API.Services;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T172l — the admin transaction screens carry the settlement re-check (02
/// §4.5.1) so an escalated case is found and decided without SQL: AD7 shows
/// when and why the check handed the row over (AD7) and who closed it, offers the
/// AD32 button only where AD32 would accept, and AD6 lists what still waits.
/// </summary>
public class AdminTransactionSettlementTests : IntegrationTestBase
{
    protected override bool UseMigrations => true;

    static AdminTransactionSettlementTests() => RegisterAllModules();

    private static readonly DateTime Now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
    private const string FirstDetail = "item left the buyer (context 2 seen, now absent); not with the seller";

    private User _seller = null!;
    private User _admin = null!;
    private Transaction _listing = null!;
    private Transaction _open = null!;
    private Transaction _held = null!;
    private Transaction _raised = null!;
    private Transaction _pruned = null!;
    private Transaction _cleared = null!;
    private Transaction _plainDelivered = null!;
    private Transaction _completedEscalated = null!;
    private Transaction _refundedEscalated = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User { Id = Guid.NewGuid(), SteamId = "76561198000017201", SteamDisplayName = "T172l Seller" };
        _admin = new User { Id = Guid.NewGuid(), SteamId = "76561198000017299", SteamDisplayName = "T172l Admin" };
        context.Set<User>().AddRange(_seller, _admin);

        _listing = NewTransaction(_seller.Id);
        _open = Delivered(escalated: SettlementReviewReasons.AmbiguousDeparture);
        _held = Delivered(escalated: SettlementReviewReasons.Unreadable);
        _held.IsOnHold = true;
        _held.EmergencyHoldAt = Now;
        _held.EmergencyHoldReason = "T172l hold";
        _held.EmergencyHoldByAdminId = _admin.Id;
        _held.PreviousStatusBeforeHold = (int)TransactionStatus.ITEM_DELIVERED;
        _held.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD;
        _held.TimeoutFrozenAt = Now;
        _held.TimeoutRemainingSeconds = 600;
        _raised = Delivered(escalated: SettlementReviewReasons.AmbiguousDeparture);
        _pruned = Delivered(escalated: SettlementReviewReasons.NoDeliveryReference);
        _cleared = Delivered(escalated: SettlementReviewReasons.AmbiguousDeparture);
        _cleared.SettlementVerifiedAt = Now.AddMinutes(-5);
        _cleared.SettlementClearedByAdminId = _admin.Id;
        _plainDelivered = Delivered(escalated: null);
        _completedEscalated = Delivered(escalated: SettlementReviewReasons.Unreadable);
        _completedEscalated.Status = TransactionStatus.COMPLETED;
        _completedEscalated.SettlementVerifiedAt = Now.AddHours(-1);
        _completedEscalated.CompletedAt = Now.AddMinutes(-30);
        // A buyer-favour ruling (AD29) refunds without writing DeliveryReversedAt:
        // escalated, never verified, never "reversed" — yet nothing awaits the admin.
        _refundedEscalated = Delivered(escalated: SettlementReviewReasons.AmbiguousDeparture);
        _refundedEscalated.Status = TransactionStatus.REFUNDED;
        _refundedEscalated.CancelledBy = CancelledByType.ADMIN;
        _refundedEscalated.CancelReason = "T172l dispute ruled for the buyer";
        _refundedEscalated.CancelledAt = Now.AddMinutes(-20);

        context.Set<Transaction>().AddRange(
            _listing, _open, _held, _raised, _pruned, _cleared, _plainDelivered, _completedEscalated,
            _refundedEscalated);

        // The escalation detail lives only on the outbox event.
        context.Set<OutboxMessage>().AddRange(
            Escalation(_open.Id, SettlementReviewReasons.AmbiguousDeparture, FirstDetail, Now.AddHours(-3)),
            // A later delivery-phase alert on the same event type must not be
            // read as the settlement detail.
            Escalation(_open.Id, SettlementReviewReasons.DeliveryBuyerUnreadable, "delivery alert", Now.AddHours(-1)),
            Escalation(_open.Id, SettlementReviewReasons.DeliverySellerUnreadable, "seller alert", Now.AddMinutes(-30)),
            // The code was raised later (no second event): the detail belongs to the first finding.
            Escalation(_raised.Id, SettlementReviewReasons.Unreadable, "inventory unreadable for 48 h", Now.AddHours(-4)),
            Escalation(_held.Id, SettlementReviewReasons.Unreadable, "held row detail", Now.AddHours(-4)),
            Escalation(_cleared.Id, SettlementReviewReasons.AmbiguousDeparture, "cleared row detail", Now.AddHours(-4)));
        await context.SaveChangesAsync();
    }

    private Transaction Delivered(string? escalated)
    {
        var tx = NewTransaction(_seller.Id, TransactionStatus.ITEM_DELIVERED, BlockchainNetwork.TRON);
        tx.ItemDeliveredAt = Now.AddDays(-8);
        tx.PayoutEligibleAt = Now.AddDays(-1);
        if (escalated is not null)
        {
            tx.SettlementEscalatedAt = Now.AddHours(-3);
            tx.SettlementEscalationReason = escalated;
        }
        return tx;
    }

    private static OutboxMessage Escalation(Guid txId, string reason, string detail, DateTime at) => new()
    {
        Id = Guid.NewGuid(),
        EventType = OutboxEventTypeName.For(typeof(SettlementReviewRequiredEvent)),
        Payload = JsonSerializer.Serialize(
            new SettlementReviewRequiredEvent(Guid.NewGuid(), txId, Guid.NewGuid(), null, reason, detail, at),
            OutboxService.PayloadSerializerOptions),
        Status = OutboxMessageStatus.PROCESSED,
        CreatedAt = at,
        ProcessedAt = at,
    };

    private async Task<AdminTransactionDetailDto> Detail(Transaction tx)
    {
        await using var ctx = CreateContext();
        return (await new AdminTransactionQueryService(ctx).GetDetailAsync(tx.Id, CancellationToken.None))!;
    }

    [Fact]
    public async Task Detail_BeforeTheSettlementWindow_HasNoSettlementSection_AndNoButton()
    {
        var detail = await Detail(_listing);

        Assert.Null(detail.Settlement);
        Assert.False(detail.AdminActions.CanClearSettlement);
    }

    [Fact]
    public async Task Detail_OpenEscalation_CarriesTimesCodeAndRecordedDetail_AndOffersTheButton()
    {
        var detail = await Detail(_open);
        var s = detail.Settlement!;

        Assert.Equal(_open.PayoutEligibleAt, s.PayoutEligibleAt);
        Assert.Equal(_open.SettlementEscalatedAt, s.EscalatedAt);
        Assert.Equal(SettlementReviewReasons.AmbiguousDeparture, s.EscalationReason);
        Assert.Equal(FirstDetail, s.EscalationDetail);
        Assert.Equal(SettlementReviewReasons.AmbiguousDeparture, s.EscalationDetailReason);
        Assert.Null(s.VerifiedAt);
        Assert.Null(s.ClearedByAdmin);
        Assert.True(s.AwaitingAdmin);
        Assert.True(detail.AdminActions.CanClearSettlement);
    }

    [Fact]
    public async Task Detail_RaisedCode_KeepsTheDetailOfTheFirstFinding_AndSaysSo()
    {
        var s = (await Detail(_raised)).Settlement!;

        Assert.Equal(SettlementReviewReasons.AmbiguousDeparture, s.EscalationReason);
        Assert.Equal("inventory unreadable for 48 h", s.EscalationDetail);
        Assert.Equal(SettlementReviewReasons.Unreadable, s.EscalationDetailReason);
    }

    [Fact]
    public async Task Detail_EventGoneToRetention_ShowsTheCodeWithoutADetail()
    {
        var s = (await Detail(_pruned)).Settlement!;

        Assert.Equal(SettlementReviewReasons.NoDeliveryReference, s.EscalationReason);
        Assert.Null(s.EscalationDetail);
        Assert.Null(s.EscalationDetailReason);
        Assert.True(s.AwaitingAdmin);
    }

    [Fact]
    public async Task Detail_HeldEscalation_StillAwaitsAdmin_ButOffersNoButton()
    {
        var detail = await Detail(_held);

        Assert.True(detail.Settlement!.AwaitingAdmin);
        Assert.False(detail.AdminActions.CanClearSettlement);
    }

    [Fact]
    public async Task Detail_ClosedByAnAdmin_NamesTheAdmin_AndOffersNoButton()
    {
        var detail = await Detail(_cleared);
        var s = detail.Settlement!;

        Assert.Equal(_cleared.SettlementVerifiedAt, s.VerifiedAt);
        Assert.NotNull(s.ClearedByAdmin);
        Assert.Equal(_admin.Id, s.ClearedByAdmin!.Id);
        Assert.Equal("T172l Admin", s.ClearedByAdmin.DisplayName);
        Assert.Equal(_admin.SteamId, s.ClearedByAdmin.SteamId);
        Assert.False(s.AwaitingAdmin);
        Assert.False(detail.AdminActions.CanClearSettlement);
    }

    [Fact]
    public async Task Detail_NeverEscalated_ShowsTheWindow_WithoutAnEscalation()
    {
        var detail = await Detail(_plainDelivered);
        var s = detail.Settlement!;

        Assert.Equal(_plainDelivered.PayoutEligibleAt, s.PayoutEligibleAt);
        Assert.Null(s.EscalatedAt);
        Assert.Null(s.EscalationReason);
        Assert.Null(s.EscalationDetail);
        Assert.False(s.AwaitingAdmin);
        Assert.False(detail.AdminActions.CanClearSettlement);
    }

    [Fact]
    public async Task List_SettlementReviewFilter_ReturnsExactlyTheRowsTheBadgeMarks()
    {
        await using var ctx = CreateContext();
        var service = new AdminTransactionQueryService(ctx);

        var all = await service.ListAsync(Query(null), CancellationToken.None);
        var badged = all.Items.Where(i => i.SettlementAwaitingAdmin).Select(i => i.Id).ToHashSet();

        var filtered = await service.ListAsync(
            Query(AdminTransactionStatusGroup.SETTLEMENT_REVIEW), CancellationToken.None);

        var expected = new HashSet<Guid> { _open.Id, _held.Id, _raised.Id, _pruned.Id };
        Assert.Equal(expected, badged);
        Assert.Equal(expected, filtered.Items.Select(i => i.Id).ToHashSet());
        Assert.Equal(expected.Count, filtered.TotalCount);
    }

    [Fact]
    public async Task ListForUser_CarriesTheBadge()
    {
        await using var ctx = CreateContext();
        var page = await new AdminTransactionQueryService(ctx)
            .ListForUserAsync(_seller.SteamId, 1, 50, CancellationToken.None);

        Assert.True(page!.Items.Single(i => i.Id == _open.Id).SettlementAwaitingAdmin);
        Assert.False(page.Items.Single(i => i.Id == _cleared.Id).SettlementAwaitingAdmin);
    }

    private static AdminTransactionListQuery Query(AdminTransactionStatusGroup? group) =>
        new(null, group, null, null, null, null, null, null, null, null, 1, 100);
}
