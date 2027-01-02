using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Transactions.Tests.Helpers;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.Lifecycle;

/// <summary>
/// Integration coverage for <see cref="TransactionDetailService"/>
/// (T46 — 07 §7.5). Verifies the public-vs-authenticated contract split,
/// role-based payload (seller / buyer / non-party 403), state-blocked
/// section nullability, EMERGENCY_HOLD action freeze, and timeout
/// remainingSeconds.
/// </summary>
public class TransactionDetailServiceTests : IntegrationTestBase
{
    static TransactionDetailServiceTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        Skinora.Platform.Infrastructure.Persistence.PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private const string ValidWallet = "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567";
    private const string SellerSteamId = "76561198000000090";
    private const string BuyerSteamId = "76561198000000091";

    private User _seller = null!;
    private User _buyer = null!;
    private FakeTimeProvider _clock = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User
        {
            Id = Guid.NewGuid(),
            SteamId = SellerSteamId,
            SteamDisplayName = "SellerPlayer",
            SteamAvatarUrl = "https://steamcdn.example/seller.jpg",
            WalletAddresses = { UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet) },
            MobileAuthenticatorVerified = true,
            CompletedTransactionCount = 24,
            SuccessfulTransactionRate = 0.96m,
        };
        _buyer = new User
        {
            Id = Guid.NewGuid(),
            SteamId = BuyerSteamId,
            SteamDisplayName = "BuyerPlayer",
            SteamAvatarUrl = "https://steamcdn.example/buyer.jpg",
            MobileAuthenticatorVerified = true,
            CompletedTransactionCount = 8,
            SuccessfulTransactionRate = 0.84m,
        };
        context.Set<User>().AddRange(_seller, _buyer);
        await context.SaveChangesAsync();

        _clock = new FakeTimeProvider(new DateTimeOffset(2026, 5, 2, 12, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Returns_Public_Variant_When_Caller_Is_Anonymous()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.CREATED);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, callerId: null, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.NotNull(outcome.Body);
        Assert.Null(outcome.Body.UserRole);
        Assert.Equal("100.00", outcome.Body.Price);
        // Public variant suppresses commission, total, full party data, and
        // gives availableActions{ canAccept=false, requiresLogin=true }.
        Assert.Null(outcome.Body.CommissionRate);
        Assert.Null(outcome.Body.CommissionAmount);
        Assert.Null(outcome.Body.TotalAmount);
        Assert.Null(outcome.Body.Buyer);
        Assert.Null(outcome.Body.Timeout);
        Assert.False(outcome.Body.AvailableActions.CanAccept);
        Assert.True(outcome.Body.AvailableActions.RequiresLogin!.Value);
        Assert.Null(outcome.Body.AvailableActions.CanCancel);
        // Seller exposed: display name only.
        Assert.Equal("SellerPlayer", outcome.Body.Seller.DisplayName);
        Assert.Null(outcome.Body.Seller.SteamId);
    }

    [Fact]
    public async Task Returns_Buyer_View_When_Caller_Is_Buyer_Of_Created_Transaction()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.CREATED, buyerId: _buyer.Id);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, _buyer.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.Equal("buyer", outcome.Body!.UserRole);
        // Buyer block only fills from ACCEPTED onwards (07 §7.5 conditional table).
        Assert.Null(outcome.Body.Buyer);
        // Authenticated commission/total surface filled in.
        Assert.Equal("2.00", outcome.Body.CommissionAmount);
        Assert.Equal("102.00", outcome.Body.TotalAmount);
        // Seller reputation ROUND(0.96 × 5, 1, ToZero) = 4.8.
        Assert.Equal(4.8m, outcome.Body.Seller.ReputationScore);
        Assert.Equal(24, outcome.Body.Seller.CompletedTransactionCount);
        // WP20 — canAccept = buyer + CREATED (07 §7.5 / 03 §3.2:195). A
        // registered STEAM_ID buyer has BuyerId set at create time yet must
        // still be able to accept; role=="buyer" already proves eligibility.
        Assert.True(outcome.Body.AvailableActions.CanAccept);  // BuyerId set, still acceptable
        Assert.True(outcome.Body.AvailableActions.CanCancel!.Value);
        // requiresLogin field suppressed for authenticated callers.
        Assert.Null(outcome.Body.AvailableActions.RequiresLogin);
    }

    [Fact]
    public async Task Target_Buyer_Can_View_Created_Transaction_Before_Accepting()
    {
        // 03 §3.2 step 1: the named Steam buyer must be able to read the
        // detail page before deciding to accept. BuyerId is still null at
        // that point; role resolution falls through to Steam ID match.
        var transaction = await CreateTransactionAsync(TransactionStatus.CREATED);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, _buyer.Id, _buyer.SteamId, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.Equal("buyer", outcome.Body!.UserRole);
        Assert.True(outcome.Body.AvailableActions.CanAccept);
    }

    [Fact]
    public async Task Returns_Seller_View_With_Invite_Info_For_Open_Link()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.CREATED,
            method: BuyerIdentificationMethod.OPEN_LINK);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, _seller.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.Equal("seller", outcome.Body!.UserRole);
        Assert.NotNull(outcome.Body.InviteInfo);
        Assert.StartsWith("/invite/", outcome.Body.InviteInfo.InviteUrl);
        Assert.False(outcome.Body.InviteInfo.BuyerRegistered);
    }

    [Fact]
    public async Task Returns_Buyer_Block_Once_Transaction_Is_Accepted()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.ACCEPTED,
            buyerId: _buyer.Id);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, _seller.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.NotNull(outcome.Body!.Buyer);
        Assert.Equal("BuyerPlayer", outcome.Body.Buyer.DisplayName);
        Assert.Equal(BuyerSteamId, outcome.Body.Buyer.SteamId);
        // Seller view after accept: canAccept=false (buyer is set + status not CREATED).
        Assert.False(outcome.Body.AvailableActions.CanAccept);
    }

    [Fact]
    public async Task Returns_403_For_Non_Party_Authenticated_Caller()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.CREATED);
        var stranger = new User
        {
            Id = Guid.NewGuid(),
            SteamId = "76561198000099999",
            SteamDisplayName = "Stranger",
        };
        Context.Set<User>().Add(stranger);
        await Context.SaveChangesAsync();

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, stranger.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.NotAParty, outcome.Status);
        Assert.Equal(TransactionErrorCodes.NotAParty, outcome.ErrorCode);
    }

    [Fact]
    public async Task Returns_404_For_Unknown_Transaction()
    {
        var sut = BuildSut();
        var outcome = await sut.GetAsync(Guid.NewGuid(), _buyer.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.NotFound, outcome.Status);
        Assert.Equal(TransactionErrorCodes.TransactionNotFound, outcome.ErrorCode);
    }

    [Fact]
    public async Task Surfaces_Active_Accept_Timeout_With_Remaining_Seconds()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.CREATED);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, _seller.Id, callerSteamId: null, CancellationToken.None);

        Assert.NotNull(outcome.Body!.Timeout);
        Assert.Equal("accept", outcome.Body.Timeout.Type);
        Assert.True(outcome.Body.Timeout.RemainingSeconds > 0);
        Assert.False(outcome.Body.Timeout.Frozen);
    }

    /// <summary>
    /// T226 — the settlement window keeps running through a maintenance; the seller
    /// must not read "frozen, 0 seconds left".
    /// </summary>
    [Fact]
    public async Task Settlement_Countdown_Ignores_A_Maintenance_Freeze()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.ITEM_DELIVERED, buyerId: _buyer.Id);
        await FreezeDeliveredAsync(transaction, TimeoutFreezeReason.MAINTENANCE);

        var outcome = await BuildSut().GetAsync(transaction.Id, _seller.Id, callerSteamId: null, CancellationToken.None);

        var timeout = outcome.Body!.Timeout!;
        Assert.Equal("settlement", timeout.Type);
        Assert.False(timeout.Frozen);
        Assert.Null(timeout.FrozenReason);
        Assert.Null(timeout.FrozenAt);
        Assert.Equal((int)TimeSpan.FromDays(6).TotalSeconds, timeout.RemainingSeconds);
    }

    /// <summary>07 §7.5 — a hold does show, with the time the window really has left.</summary>
    [Fact]
    public async Task Settlement_Countdown_Shows_An_Emergency_Hold_With_The_Real_Remainder()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.ITEM_DELIVERED, buyerId: _buyer.Id);
        transaction.IsOnHold = true;
        transaction.EmergencyHoldAt = _clock.GetUtcNow().UtcDateTime;
        transaction.EmergencyHoldReason = "Manual review";
        transaction.EmergencyHoldByAdminId = _seller.Id;
        transaction.PreviousStatusBeforeHold = (int)TransactionStatus.ITEM_DELIVERED;
        await FreezeDeliveredAsync(transaction, TimeoutFreezeReason.EMERGENCY_HOLD);

        var outcome = await BuildSut().GetAsync(transaction.Id, _seller.Id, callerSteamId: null, CancellationToken.None);

        var timeout = outcome.Body!.Timeout!;
        Assert.True(timeout.Frozen);
        Assert.Equal("EMERGENCY_HOLD", timeout.FrozenReason);
        Assert.Equal((int)TimeSpan.FromDays(6).TotalSeconds, timeout.RemainingSeconds);
    }

    /// <summary>What <c>TimeoutFreezeService</c> writes on a row without a deadline: a remainder of 0.</summary>
    private async Task FreezeDeliveredAsync(Transaction transaction, TimeoutFreezeReason reason)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        transaction.PayoutEligibleAt = now.AddDays(6);
        transaction.TimeoutFrozenAt = now;
        transaction.TimeoutFreezeReason = reason;
        transaction.TimeoutRemainingSeconds = 0;
        Context.Set<Transaction>().Update(transaction);
        await Context.SaveChangesAsync();
    }

    [Fact]
    public async Task Emergency_Hold_Forces_All_Actions_False()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.ACCEPTED, buyerId: _buyer.Id);
        // 06 §3.5 invariant set:
        //   IsOnHold=1 ↔ EmergencyHold{At,Reason,ByAdminId} NOT NULL
        //   IsOnHold=1 ↔ TimeoutFrozenAt + Reason='EMERGENCY_HOLD' + RemainingSeconds NOT NULL
        transaction.IsOnHold = true;
        transaction.EmergencyHoldAt = _clock.GetUtcNow().UtcDateTime;
        transaction.EmergencyHoldReason = "Sanctions match";
        // FK_Transactions_Users_EmergencyHoldByAdminId — must point at a real
        // user row. Reuse the seller as the audit-time admin stub.
        transaction.EmergencyHoldByAdminId = _seller.Id;
        transaction.PreviousStatusBeforeHold = (int)TransactionStatus.ACCEPTED;
        transaction.TimeoutFrozenAt = transaction.EmergencyHoldAt;
        transaction.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD;
        transaction.TimeoutRemainingSeconds = 0;
        Context.Set<Transaction>().Update(transaction);
        await Context.SaveChangesAsync();

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, _buyer.Id, callerSteamId: null, CancellationToken.None);

        Assert.False(outcome.Body!.AvailableActions.CanAccept);
        Assert.False(outcome.Body.AvailableActions.CanCancel!.Value);
        Assert.False(outcome.Body.AvailableActions.CanDispute!.Value);
        Assert.False(outcome.Body.AvailableActions.CanEscalate!.Value);
        Assert.NotNull(outcome.Body.HoldInfo);
        // T172i doğrulama tur 2 S4-1 — the admin's hold reason never reaches a
        // party (03 §8.8, 04 §7.3): not in holdInfo, not anywhere in the body.
        var json = System.Text.Json.JsonSerializer.Serialize(outcome.Body);
        Assert.DoesNotContain("Sanctions match", json, StringComparison.Ordinal);
        // WP20 — status is the EMERGENCY_HOLD overlay (07 §7.1/§7.5), not the
        // raw underlying ACCEPTED state, so the FE hold banner + frozen panel
        // (keyed off status=="EMERGENCY_HOLD") fire on the detail surface.
        Assert.Equal("EMERGENCY_HOLD", outcome.Body.Status);
    }

    [Fact]
    public async Task Registered_Steam_Id_Buyer_Can_Accept_Created_Transaction()
    {
        // WP20 (canAccept fix) — a registered STEAM_ID target buyer has BuyerId
        // resolved + set at create time (TransactionCreationService), so the
        // pre-fix `&& BuyerId is null` clause wrongly disabled their Accept
        // button even though the accept endpoint admits them. canAccept must be
        // true: buyer + CREATED (07 §7.5 / 03 §3.2:195).
        var transaction = await CreateTransactionAsync(TransactionStatus.CREATED, buyerId: _buyer.Id);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, _buyer.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.Equal("buyer", outcome.Body!.UserRole);
        Assert.True(outcome.Body.AvailableActions.CanAccept);
        // CREATED is the raw status here (not on hold) — no EMERGENCY_HOLD overlay.
        Assert.Equal("CREATED", outcome.Body.Status);
    }

    [Fact]
    public async Task Held_Created_Transaction_Freezes_Accept_And_Projects_Emergency_Hold()
    {
        // WP20 — even with the widened canAccept (buyer + CREATED), the IsOnHold
        // early-return keeps a held CREATED transaction at all-false, and the
        // status projects to the EMERGENCY_HOLD overlay (CHANGE B) so the FE
        // surfaces the frozen panel instead of the (now defensive-only) Accept
        // form. 06 §3.5 hold invariant set mirrors the ACCEPTED hold test.
        var transaction = await CreateTransactionAsync(TransactionStatus.CREATED, buyerId: _buyer.Id);
        transaction.IsOnHold = true;
        transaction.EmergencyHoldAt = _clock.GetUtcNow().UtcDateTime;
        transaction.EmergencyHoldReason = "Manual review";
        transaction.EmergencyHoldByAdminId = _seller.Id;
        transaction.PreviousStatusBeforeHold = (int)TransactionStatus.CREATED;
        transaction.TimeoutFrozenAt = transaction.EmergencyHoldAt;
        transaction.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD;
        transaction.TimeoutRemainingSeconds = 0;
        Context.Set<Transaction>().Update(transaction);
        await Context.SaveChangesAsync();

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, _buyer.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal("EMERGENCY_HOLD", outcome.Body!.Status);
        Assert.False(outcome.Body.AvailableActions.CanAccept);
        Assert.NotNull(outcome.Body.HoldInfo);
    }

    [Fact]
    public async Task Flagged_State_Surfaces_Flag_Info()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.FLAGGED);
        transaction.AcceptDeadline = null;       // 06 §3.5 FLAGGED invariant
        Context.Set<Transaction>().Update(transaction);
        await Context.SaveChangesAsync();

        var sut = BuildSut();
        var outcome = await sut.GetAsync(transaction.Id, _seller.Id, callerSteamId: null, CancellationToken.None);

        Assert.NotNull(outcome.Body!.FlagInfo);
        Assert.Equal("PRICE_DEVIATION", outcome.Body.FlagInfo.FlagType);
        Assert.Null(outcome.Body.Timeout); // FLAGGED has no active deadline
    }

    // ---- GET /transactions/by-invite/:token (07 §7.5a, F-INVITE-01) ----

    [Fact]
    public async Task GetByInvite_Unauthenticated_Returns_Public_Variant()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.CREATED,
            method: BuyerIdentificationMethod.OPEN_LINK,
            inviteToken: "inv-unauth-token");

        var sut = BuildSut();
        var outcome = await sut.GetByInviteTokenAsync(
            "inv-unauth-token", callerId: null, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.NotNull(outcome.Body);
        Assert.Equal(transaction.Id, outcome.Body.Id);
        Assert.Null(outcome.Body.UserRole);
        Assert.Equal("100.00", outcome.Body.Price);
        // Trimmed public shape — no commission/total/timeout, requiresLogin.
        Assert.Null(outcome.Body.CommissionAmount);
        Assert.Null(outcome.Body.TotalAmount);
        Assert.Null(outcome.Body.Timeout);
        Assert.False(outcome.Body.AvailableActions.CanAccept);
        Assert.True(outcome.Body.AvailableActions.RequiresLogin!.Value);
        Assert.Equal("SellerPlayer", outcome.Body.Seller.DisplayName);
        Assert.Null(outcome.Body.Seller.SteamId);
    }

    [Fact]
    public async Task GetByInvite_Authenticated_Stranger_Is_Prospective_Buyer()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.CREATED,
            method: BuyerIdentificationMethod.OPEN_LINK,
            inviteToken: "inv-prospect-token");
        var prospectiveBuyerId = Guid.NewGuid(); // token holder, not yet a party

        var sut = BuildSut();
        var outcome = await sut.GetByInviteTokenAsync(
            "inv-prospect-token", prospectiveBuyerId, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.Equal(transaction.Id, outcome.Body!.Id);
        Assert.Equal("buyer", outcome.Body.UserRole);
        // Prospective buyer sees the full acceptance surface...
        Assert.Equal("2.00", outcome.Body.CommissionAmount);
        Assert.Equal("102.00", outcome.Body.TotalAmount);
        Assert.Equal(4.8m, outcome.Body.Seller.ReputationScore);
        Assert.True(outcome.Body.AvailableActions.CanAccept);
        // ...but cancel/dispute belong to actual parties only.
        Assert.Null(outcome.Body.AvailableActions.CanCancel);
        Assert.Null(outcome.Body.AvailableActions.CanDispute);
        Assert.Null(outcome.Body.AvailableActions.RequiresLogin);
        // Not yet a party → no buyer block, no seller-only invite link.
        Assert.Null(outcome.Body.Buyer);
        Assert.Null(outcome.Body.InviteInfo);
    }

    [Fact]
    public async Task GetByInvite_Seller_Sees_Seller_View_With_Invite_Link()
    {
        await CreateTransactionAsync(
            TransactionStatus.CREATED,
            method: BuyerIdentificationMethod.OPEN_LINK,
            inviteToken: "inv-seller-token");

        var sut = BuildSut();
        var outcome = await sut.GetByInviteTokenAsync(
            "inv-seller-token", _seller.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.Equal("seller", outcome.Body!.UserRole);
        Assert.NotNull(outcome.Body.InviteInfo);
        Assert.StartsWith("/invite/", outcome.Body.InviteInfo.InviteUrl);
        // Seller cannot accept their own listing.
        Assert.False(outcome.Body.AvailableActions.CanAccept);
    }

    [Fact]
    public async Task GetByInvite_Unknown_Token_Returns_404()
    {
        var sut = BuildSut();
        var outcome = await sut.GetByInviteTokenAsync(
            "no-such-token", callerId: null, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.NotFound, outcome.Status);
        Assert.Equal(TransactionErrorCodes.TransactionNotFound, outcome.ErrorCode);
    }

    [Fact]
    public async Task GetByInvite_Empty_Token_Returns_404_Without_Matching_SteamId_Rows()
    {
        // A blank token must NOT translate to "InviteToken IS NULL" and match
        // STEAM_ID transactions — defensive guard in the service.
        await CreateTransactionAsync(TransactionStatus.CREATED); // STEAM_ID, InviteToken null

        var sut = BuildSut();
        var outcome = await sut.GetByInviteTokenAsync(
            string.Empty, callerId: null, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.NotFound, outcome.Status);
    }

    [Fact]
    public async Task GetByInvite_Spent_Invite_NonParty_Falls_Back_To_Public_Shape()
    {
        // Already accepted (BuyerId set, status ACCEPTED). A non-party token
        // holder gets the trimmed public shape (FE renders "unavailable"),
        // while the buyer who accepted still gets their buyer view.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.ACCEPTED,
            buyerId: _buyer.Id,
            method: BuyerIdentificationMethod.OPEN_LINK,
            inviteToken: "inv-spent-token");

        var sut = BuildSut();

        var stranger = await sut.GetByInviteTokenAsync(
            "inv-spent-token", Guid.NewGuid(), callerSteamId: null, CancellationToken.None);
        Assert.Equal(TransactionDetailStatus.Found, stranger.Status);
        Assert.Null(stranger.Body!.UserRole); // public/unavailable shape
        Assert.False(stranger.Body.AvailableActions.CanAccept);

        var buyer = await sut.GetByInviteTokenAsync(
            "inv-spent-token", _buyer.Id, callerSteamId: null, CancellationToken.None);
        Assert.Equal(TransactionDetailStatus.Found, buyer.Status);
        Assert.Equal("buyer", buyer.Body!.UserRole);
        Assert.Equal(transaction.Id, buyer.Body.Id);
    }

    [Fact]
    public async Task Completed_SellerView_Surfaces_PayoutBreakdown()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.COMPLETED, buyerId: _buyer.Id);
        await AddConfirmedPayoutAsync(transaction.Id, netAmount: 99.70m, gasSnapshot: 0.50m);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(
            transaction.Id, callerId: _seller.Id, callerSteamId: SellerSteamId, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        var payout = outcome.Body!.SellerPayout;
        Assert.NotNull(payout);
        Assert.Equal("100.00", payout!.GrossAmount);
        Assert.Equal("99.70", payout.NetAmount);
        Assert.Equal("0.30", payout.GasFeeFromSeller);
        Assert.Equal("0.20", payout.GasFeeFromCommission);
        Assert.Equal("0.50", payout.GasFee);
        Assert.Equal(ValidWallet, payout.WalletAddress);
        Assert.Equal("0xPayoutConfirmed", payout.TxHash);
    }

    [Fact]
    public async Task Completed_BuyerView_Omits_PayoutBreakdown()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.COMPLETED, buyerId: _buyer.Id);
        await AddConfirmedPayoutAsync(transaction.Id, netAmount: 99.70m, gasSnapshot: 0.50m);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(
            transaction.Id, callerId: _buyer.Id, callerSteamId: BuyerSteamId, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.Null(outcome.Body!.SellerPayout);
    }

    [Fact]
    public async Task Cancelled_BuyerView_Surfaces_RefundBreakdown()
    {
        // WP2 — the buyer's view of a cancelled, payment-refunded transaction
        // reconstructs the 07 §7.5 refund breakdown from the BUYER_REFUND row:
        // originalAmount = net (100) + gas snapshot (2) = 102 = TotalAmount.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.CANCELLED_ADMIN, buyerId: _buyer.Id);
        await AddConfirmedRefundAsync(transaction.Id, netAmount: 100m, gasSnapshot: 2m);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(
            transaction.Id, callerId: _buyer.Id, callerSteamId: BuyerSteamId, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        var refund = outcome.Body!.Refund;
        Assert.NotNull(refund);
        Assert.Equal("102.00", refund!.OriginalAmount);
        Assert.Equal("2.00", refund.GasFee);
        Assert.Equal("100.00", refund.NetRefundAmount);
        Assert.Equal(ValidWallet, refund.RefundAddress);
        Assert.Equal("0xRefundConfirmed", refund.TxHash);
    }

    [Fact]
    public async Task Cancelled_SellerView_Omits_RefundBreakdown()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.CANCELLED_ADMIN, buyerId: _buyer.Id);
        await AddConfirmedRefundAsync(transaction.Id, netAmount: 100m, gasSnapshot: 2m);

        var sut = BuildSut();
        var outcome = await sut.GetAsync(
            transaction.Id, callerId: _seller.Id, callerSteamId: SellerSteamId, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.Null(outcome.Body!.Refund);
    }

    // ---------- T229: cancelInfo speaks for the refund row, not for the payment ----------

    [Theory]
    [InlineData(null, false, "NOT_OPENED")]
    [InlineData(BlockchainTransactionStatus.PENDING, false, "PENDING")]
    [InlineData(BlockchainTransactionStatus.DETECTED, false, "PENDING")]
    [InlineData(BlockchainTransactionStatus.FAILED, false, "FAILED")]
    [InlineData(BlockchainTransactionStatus.CONFIRMED, true, "CONFIRMED")]
    public async Task CancelInfo_PaymentRefunded_Only_Once_The_Refund_Is_Final_On_Chain(
        BlockchainTransactionStatus? refund, bool refunded, string refundStatus)
    {
        var transaction = await CreatePaidAndCancelledAsync(refund);

        foreach (var (id, steamId) in new[] { (_buyer.Id, BuyerSteamId), (_seller.Id, SellerSteamId) })
        {
            var outcome = await BuildSut().GetAsync(transaction.Id, id, steamId, CancellationToken.None);
            Assert.Equal(refunded, outcome.Body!.CancelInfo!.PaymentRefunded);
            Assert.Equal(refundStatus, outcome.Body!.CancelInfo!.RefundStatus);
        }
    }

    /// <summary>
    /// T231 — money that arrived late or in the wrong amount is refunded by its own row.
    /// That row, newer and final, says nothing about the refund of the accepted payment.
    /// </summary>
    [Theory]
    [InlineData(null, "NOT_OPENED")]
    [InlineData(BlockchainTransactionStatus.FAILED, "FAILED")]
    public async Task CancelInfo_Ignores_The_Refunds_Of_Other_Payments(
        BlockchainTransactionStatus? refund, string refundStatus)
    {
        var transaction = await CreatePaidAndCancelledAsync(refund);
        await AddConfirmedRefundAsync(
            transaction.Id, netAmount: 40m, gasSnapshot: 1m, BlockchainTransactionType.LATE_PAYMENT_REFUND, minutesLater: 1);
        await AddConfirmedRefundAsync(
            transaction.Id, netAmount: 30m, gasSnapshot: 1m, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, minutesLater: 2);

        var body = (await BuildSut().GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None)).Body!;

        Assert.Equal(refundStatus, body.CancelInfo!.RefundStatus);
        Assert.False(body.CancelInfo!.PaymentRefunded);
        Assert.Equal(refund is null ? null : "100.00", body.Refund?.NetRefundAmount);
    }

    [Fact]
    public async Task CancelInfo_Says_Nothing_About_A_Refund_When_No_Payment_Was_Accepted()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.CANCELLED_SELLER, buyerId: _buyer.Id);

        var outcome = await BuildSut().GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.False(outcome.Body!.CancelInfo!.PaymentRefunded);
        Assert.Null(outcome.Body!.CancelInfo!.RefundStatus);
        Assert.DoesNotContain(
            "refundStatus",
            System.Text.Json.JsonSerializer.Serialize(
                outcome.Body!.CancelInfo, System.Text.Json.JsonSerializerOptions.Web));
    }

    private async Task<Transaction> CreatePaidAndCancelledAsync(BlockchainTransactionStatus? refund)
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.CANCELLED_SELLER, buyerId: _buyer.Id);
        await Context.Set<Transaction>().Where(t => t.Id == transaction.Id).ExecuteUpdateAsync(
            u => u.SetProperty(t => t.PaymentReceivedAt, _clock.GetUtcNow().UtcDateTime.AddHours(-1)));
        if (refund is null) return transaction;

        await AddConfirmedRefundAsync(transaction.Id, netAmount: 100m, gasSnapshot: 2m);
        if (refund == BlockchainTransactionStatus.CONFIRMED) return transaction;
        await Context.Set<BlockchainTransaction>()
            .Where(b => b.TransactionId == transaction.Id && b.Type == BlockchainTransactionType.BUYER_REFUND)
            .ExecuteUpdateAsync(u => u
                .SetProperty(b => b.Status, refund.Value)
                .SetProperty(b => b.ConfirmedAt, (DateTime?)null)
                .SetProperty(b => b.BlockNumber, (long?)null)
                .SetProperty(b => b.ConfirmationCount, 0)
                .SetProperty(b => b.TxHash, b => refund == BlockchainTransactionStatus.DETECTED ? b.TxHash : null));
        return transaction;
    }

    private async Task AddConfirmedRefundAsync(
        Guid transactionId,
        decimal netAmount,
        decimal gasSnapshot,
        BlockchainTransactionType type = BlockchainTransactionType.BUYER_REFUND,
        int minutesLater = 0)
    {
        var at = _clock.GetUtcNow().UtcDateTime.AddMinutes(minutesLater);
        Context.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            Type = type,
            TxHash = type == BlockchainTransactionType.BUYER_REFUND ? "0xRefundConfirmed" : $"0x{type}",
            FromAddress = "THotWallet0000000000000000000000000",
            ToAddress = ValidWallet,
            Amount = netAmount,
            Token = StablecoinType.USDT,
            GasFee = gasSnapshot,
            Status = BlockchainTransactionStatus.CONFIRMED,
            BlockNumber = 1_500_000L,
            ConfirmationCount = 20,
            RetryCount = 0,
            CreatedAt = at,
            ConfirmedAt = at,
        });
        await Context.SaveChangesAsync();
    }

    /// <summary>
    /// WP6b — seeds an incoming BUYER_PAYMENT row so the payment block has
    /// something to report. `minutesAgo` orders the rows: the block describes
    /// the newest one.
    /// </summary>
    private async Task SeedBuyerPaymentAsync(
        Guid transactionId,
        BlockchainTransactionStatus status,
        string txHash,
        int minutesAgo)
    {
        var now = _clock.GetUtcNow().UtcDateTime.AddMinutes(minutesAgo);
        var address = await Context.Set<PaymentAddress>()
            .AsNoTracking()
            .FirstAsync(a => a.TransactionId == transactionId);

        Context.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            // 06 §3.8 — incoming rows carry the deposit address.
            PaymentAddressId = address.Id,
            Type = BlockchainTransactionType.BUYER_PAYMENT,
            TxHash = txHash,
            FromAddress = ValidWallet,
            ToAddress = PaymentDepositAddress,
            Amount = 102m,
            Token = StablecoinType.USDT,
            Status = status,
            BlockNumber = 1_400_000L,
            ConfirmationCount = status == BlockchainTransactionStatus.CONFIRMED ? 20 : 0,
            RetryCount = 0,
            CreatedAt = now,
            ConfirmedAt = status == BlockchainTransactionStatus.CONFIRMED ? now : null,
        });
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
    }
    private static bool IsCancelledStatus(TransactionStatus status) =>
        status is TransactionStatus.CANCELLED_TIMEOUT
            or TransactionStatus.CANCELLED_SELLER
            or TransactionStatus.CANCELLED_BUYER
            or TransactionStatus.CANCELLED_ADMIN;

    private async Task AddConfirmedPayoutAsync(Guid transactionId, decimal netAmount, decimal gasSnapshot)
    {
        Context.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            Type = BlockchainTransactionType.SELLER_PAYOUT,
            TxHash = "0xPayoutConfirmed",
            FromAddress = "THotWallet0000000000000000000000000",
            ToAddress = ValidWallet,
            Amount = netAmount,
            Token = StablecoinType.USDT,
            GasFee = gasSnapshot,
            Status = BlockchainTransactionStatus.CONFIRMED,
            BlockNumber = 1_500_000L,
            ConfirmationCount = 20,
            RetryCount = 0,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
            ConfirmedAt = _clock.GetUtcNow().UtcDateTime,
        });
        await Context.SaveChangesAsync();
    }

    // ---------- T123: payment block disclosure (07 §7.5, 03 §2.3) ----------

    [Theory]
    [InlineData(TransactionStatus.CREATED)]
    [InlineData(TransactionStatus.ACCEPTED)]
    public async Task Payment_Block_Is_Hidden_Before_The_Seller_Confirms_Readiness(
        TransactionStatus status)
    {
        // 03 §2.3: the address is allocated at creation but must not be shown
        // until the seller re-confirms the item is still sendable — otherwise
        // the buyer pays into a stale listing.
        var transaction = await CreateTransactionAsync(status, buyerId: _buyer.Id);
        await AddPaymentAddressAsync(transaction.Id);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.Null(outcome.Body!.Payment);
    }

    [Fact]
    public async Task Payment_Block_Is_Disclosed_Once_The_Seller_Has_Confirmed_Readiness()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(transaction.Id);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        var payment = outcome.Body!.Payment;
        Assert.NotNull(payment);
        Assert.Equal(PaymentDepositAddress, payment!.Address);
        Assert.Equal("102.00", payment.ExpectedAmount);
        Assert.Equal(StablecoinType.USDT, payment.Stablecoin);
        // T156 — machine value, not a display label (07 §1.3).
        Assert.Equal("TRON", payment.Network);
        // T124+ fill these once payments land; 07 §7.5 scopes txHash to
        // PAYMENT_RECEIVED onwards.
        Assert.Null(payment.TxHash);
    }

    [Theory]
    // T144 — a whole-cent payable is shown in its 2-decimal form.
    [InlineData("10.76", "10.76")]
    [InlineData("10.760000", "10.76")]
    [InlineData("10.50", "10.50")]
    // A pre-T144 row (6-digit commission) is shown in full: the old "0.00"
    // display turned 10.761 into "10.76", an amount validation rejects.
    [InlineData("10.761", "10.761")]
    public async Task Payment_ExpectedAmount_Is_Shown_Exactly_As_Validation_Expects(
        string stored, string shown)
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED, buyerId: _buyer.Id, sellerConfirmed: true);
        var expected = decimal.Parse(stored, System.Globalization.CultureInfo.InvariantCulture);
        await AddPaymentAddressAsync(transaction.Id, expected);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        var payment = outcome.Body!.Payment;
        Assert.NotNull(payment);
        Assert.Equal(shown, payment!.ExpectedAmount);
        Assert.Equal(expected, decimal.Parse(payment.ExpectedAmount, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Payment_Block_Survives_A_Cancellation_That_Happened_After_The_Window_Opened()
    {
        // 03 §5.4 — a late/lost transfer has to be matched against the address
        // it was sent to, so hiding it on cancellation would strand the buyer.
        // 06 §3.5 keeps milestone stamps cumulative across CANCELLED_*.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.CANCELLED_TIMEOUT, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(transaction.Id);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.NotNull(outcome.Body!.Payment);
    }

    [Fact]
    public async Task Payment_Block_Stays_Hidden_On_A_Cancellation_From_Before_The_Window()
    {
        // The address was allocated at creation, so a status-set gate would
        // leak it here even though the window never opened.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.CANCELLED_TIMEOUT, buyerId: _buyer.Id);
        await AddPaymentAddressAsync(transaction.Id);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.Null(outcome.Body!.Payment);
    }

    [Fact]
    public async Task Payment_Block_Is_Never_Shown_To_A_Public_Viewer()
    {
        // A deposit address handed to a stranger is an invitation to phish the
        // buyer with it.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(transaction.Id);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, callerId: null, callerSteamId: null, CancellationToken.None);

        Assert.Null(outcome.Body!.Payment);
    }

    [Fact]
    public async Task Payment_Block_Is_Omitted_When_Allocation_Has_Not_Landed_Yet()
    {
        // Allocation is retried by EnsurePaymentAddressJob, so a missing row is
        // a transient gap. Omitting the block beats emitting an empty address
        // the UI would render as payable.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED, buyerId: _buyer.Id, sellerConfirmed: true);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.Null(outcome.Body!.Payment);
    }

    // ─── T156: payment.network is the machine value (07 §1.3, §7.5) ───

    [Fact]
    public async Task Payment_Network_Is_The_Machine_Value_Of_The_Deposit_Network()
    {
        // The client builds the label and the explorer link from this value
        // (T156); a display string here would label an Ethereum deposit with
        // whatever the client fell back to.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(
            transaction.Id,
            network: Skinora.Shared.Enums.BlockchainNetwork.ETHEREUM,
            address: "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed");

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        var payment = outcome.Body!.Payment!;
        Assert.Equal("ETHEREUM", payment.Network);
        // Stored canonical (lowercase), shown EIP-55 (06 §1.4).
        Assert.Equal("0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed", payment.Address);
    }

    // ─── T149: network fee quotes and the fixed line (07 §7.5, 11 §F8 K8) ───

    [Fact]
    public async Task Before_Acceptance_Each_Network_Is_Quoted_With_Its_Fee_Line()
    {
        _networkFees.With(Skinora.Shared.Enums.BlockchainNetwork.TRON, 2.90m);
        var transaction = await CreateTransactionAsync(TransactionStatus.CREATED, buyerId: _buyer.Id);
        foreach (var (network, address) in new[]
                 {
                     (Skinora.Shared.Enums.BlockchainNetwork.TRON, ValidWallet),
                     (Skinora.Shared.Enums.BlockchainNetwork.ETHEREUM, "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed"),
                 })
        {
            Context.Set<TransactionNetworkOption>().Add(new TransactionNetworkOption
            {
                Id = Guid.NewGuid(),
                TransactionId = transaction.Id,
                Network = network,
                SellerPayoutAddress = address,
                CreatedAt = _clock.GetUtcNow().UtcDateTime,
            });
        }
        await Context.SaveChangesAsync();

        var outcome = await BuildSut().GetAsync(transaction.Id, _buyer.Id, callerSteamId: null, CancellationToken.None);

        var quotes = outcome.Body!.NetworkQuotes!;
        Assert.Equal(
            [new NetworkQuoteDto("TRON", "2.90", "104.90"), new NetworkQuoteDto("ETHEREUM", "0.00", "102.00")],
            quotes);
        // The listing's own total stays price + commission until a network is chosen.
        Assert.Equal("102.00", outcome.Body.TotalAmount);
        Assert.Null(outcome.Body.NetworkFeeAmount);
    }

    [Fact]
    public async Task T169_Below_The_Tron_Minimum_The_Tron_Quote_Is_Marked_Unavailable()
    {
        _networkFees.With(Skinora.Shared.Enums.BlockchainNetwork.TRON, 2.90m);
        var transaction = await CreateTransactionAsync(TransactionStatus.CREATED, buyerId: _buyer.Id);
        await Context.Set<Transaction>().Where(t => t.Id == transaction.Id).ExecuteUpdateAsync(u => u
            .SetProperty(t => t.Price, 20m)
            .SetProperty(t => t.CommissionAmount, 0.40m)
            .SetProperty(t => t.TotalAmount, 20.40m));
        foreach (var (network, address) in new[]
                 {
                     (Skinora.Shared.Enums.BlockchainNetwork.TRON, ValidWallet),
                     (Skinora.Shared.Enums.BlockchainNetwork.ETHEREUM, "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed"),
                 })
        {
            Context.Set<TransactionNetworkOption>().Add(new TransactionNetworkOption
            {
                Id = Guid.NewGuid(),
                TransactionId = transaction.Id,
                Network = network,
                SellerPayoutAddress = address,
                CreatedAt = _clock.GetUtcNow().UtcDateTime,
            });
        }
        await Context.SaveChangesAsync();

        var outcome = await BuildSut().GetAsync(transaction.Id, _buyer.Id, callerSteamId: null, CancellationToken.None);

        // The seeded TRON minimum (50) — the listing still accepts TRON, but
        // acceptance would refuse it, so the form shows it disabled.
        Assert.Equal(
            [
                new NetworkQuoteDto("TRON", "2.90", "23.30", "NETWORK_MIN_AMOUNT_NOT_MET", "50.00"),
                new NetworkQuoteDto("ETHEREUM", "0.00", "20.40"),
            ],
            outcome.Body!.NetworkQuotes!);
    }

    [Fact]
    public async Task After_Acceptance_The_Fixed_Line_Is_Returned_And_No_Quote_Is_Asked()
    {
        _networkFees.With(Skinora.Shared.Enums.BlockchainNetwork.TRON, 9.99m); // must not be read
        var transaction = await CreateTransactionAsync(TransactionStatus.ACCEPTED, buyerId: _buyer.Id);
        var tracked = await Context.Set<Transaction>().SingleAsync(t => t.Id == transaction.Id);
        tracked.NetworkFeeAmount = 2.90m;
        tracked.TotalAmount = 104.90m;
        await Context.SaveChangesAsync();

        var outcome = await BuildSut().GetAsync(transaction.Id, _buyer.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal("2.90", outcome.Body!.NetworkFeeAmount);
        Assert.Equal("104.90", outcome.Body.TotalAmount);
        Assert.Null(outcome.Body.NetworkQuotes);
        Assert.Empty(_networkFees.Requests);
    }

    [Fact]
    public async Task After_Acceptance_Before_T149_The_Line_Reads_Zero()
    {
        // A row accepted before T149 that the backfill did not reach (NULL).
        var transaction = await CreateTransactionAsync(TransactionStatus.ACCEPTED, buyerId: _buyer.Id);

        var outcome = await BuildSut().GetAsync(transaction.Id, _buyer.Id, callerSteamId: null, CancellationToken.None);

        Assert.Equal("0.00", outcome.Body!.NetworkFeeAmount);
        Assert.Equal("102.00", outcome.Body.TotalAmount);
    }

    private const string PaymentDepositAddress = "TPaymentAddr1234567890abcdef1234";

    private async Task AddPaymentAddressAsync(
        Guid transactionId,
        decimal expectedAmount = 102m,
        Skinora.Shared.Enums.BlockchainNetwork network = Skinora.Shared.Enums.BlockchainNetwork.TRON,
        string address = PaymentDepositAddress)
    {
        Context.Set<PaymentAddress>().Add(new PaymentAddress
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            Network = network,
            Address = address,
            HdWalletIndex = 1,
            ExpectedAmount = expectedAmount,
            ExpectedToken = StablecoinType.USDT,
            MonitoringStatus = MonitoringStatus.ACTIVE,
        });
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
    }

    private async Task<Transaction> CreateTransactionAsync(
        TransactionStatus status,
        Guid? buyerId = null,
        BuyerIdentificationMethod method = BuyerIdentificationMethod.STEAM_ID,
        string? inviteToken = null,
        string? buyerTradeUrl = null,
        bool sellerConfirmed = false,
        bool baselineCaptured = false)
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = status,
            SellerId = _seller.Id,
            BuyerId = buyerId,
            BuyerIdentificationMethod = method,
            TargetBuyerSteamId = method == BuyerIdentificationMethod.STEAM_ID ? BuyerSteamId : null,
            InviteToken = method == BuyerIdentificationMethod.OPEN_LINK
                ? (inviteToken ?? "T46-detail-test")
                : null,
            ItemAssetId = Guid.NewGuid().ToString("N")[..12],
            ItemClassId = "abc-class",
            ItemName = "AK-47 | Redline",
            ItemType = "Rifle",
            ItemExterior = "Field-Tested",
            ItemIconUrl = "https://steamcdn.example/item.png",
            StablecoinType = StablecoinType.USDT,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            SellerPayoutAddress = ValidWallet,
            BuyerRefundAddress = buyerId.HasValue ? ValidWallet : null,
            BuyerTradeUrl = buyerTradeUrl,
            PaymentTimeoutMinutes = 1440,
            AcceptDeadline = status == TransactionStatus.CREATED ? nowUtc.AddHours(1) : null,
            AcceptedAt = status == TransactionStatus.ACCEPTED ? nowUtc.AddMinutes(-5) : null,
            Network = status == TransactionStatus.ACCEPTED ? Skinora.Shared.Enums.BlockchainNetwork.TRON : null,
            // T123 — the payment-block gate reads this stamp (03 §2.3 step 4).
            SellerReadyConfirmedAt = sellerConfirmed ? nowUtc.AddMinutes(-3) : null,
            // T135 — the buyerInventoryVisible projection reads this column's
            // NULL-ness (06 §3.5). Left NULL when the readiness read failed.
            BuyerBaselineCapturedAt = baselineCaptured ? nowUtc.AddMinutes(-3) : null,
            BuyerBaselineClassCount = baselineCaptured ? 0 : null,
            // CK_Transactions_Cancel — CANCELLED_* requires these three.
            CancelledBy = IsCancelledStatus(status) ? CancelledByType.ADMIN : null,
            CancelReason = IsCancelledStatus(status) ? "admin cancel (test)" : null,
            CancelledAt = IsCancelledStatus(status) ? nowUtc.AddMinutes(-2) : null,
        };
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();
        return transaction;
    }

    private readonly StubDisputeSummaries _disputeSummaries = new();

    // T149 — 0 on every network unless a test sets a line.
    private readonly StubNetworkFeeQuotes _networkFees = new();

    private TransactionDetailService BuildSut() => new(Context, _clock, _disputeSummaries, _networkFees,
        Skinora.Transactions.Application.Networks.StablecoinContractRegistry.FromOptions(
            new Skinora.Transactions.Application.PaymentAddresses.StablecoinContractOptions()));

    /// <summary>
    /// WP6b — the dispute block reaches the detail service through a port
    /// implemented in Skinora.Disputes, so this suite (which cannot reference
    /// that module either) supplies it directly. The provider's own
    /// derivation of canSubmitTxHash / canEscalate is covered where it lives.
    /// </summary>
    private sealed class StubDisputeSummaries : ITransactionDisputeSummaryProvider
    {
        public DisputeSummaryDto? Summary { get; set; }
        public List<Guid> Queried { get; } = [];

        public Task<DisputeSummaryDto?> GetLatestAsync(Guid transactionId, CancellationToken ct)
        {
            Queried.Add(transactionId);
            return Task.FromResult(Summary);
        }
    }

    // v3.0 — the platform creates no trade offers, so there is no offer to look
    // up. In PAYMENT_RECEIVED the seller's CTA is the buyer's own trade URL,
    // read straight off the transaction (04 §7, 02 §2.2 step 6).

    [Fact]
    public async Task SteamTradeOfferUrl_Surfaces_BuyerTradeUrl_To_Seller_In_PaymentReceived()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.PAYMENT_RECEIVED,
            buyerId: _buyer.Id,
            buyerTradeUrl: "https://steamcommunity.com/tradeoffer/new/?partner=9988&token=xyz");

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        Assert.Equal(
            "https://steamcommunity.com/tradeoffer/new/?partner=9988&token=xyz",
            outcome.Body!.SteamTradeOfferUrl);
    }

    [Fact]
    public async Task SteamTradeOfferUrl_Hidden_From_Buyer_In_PaymentReceived()
    {
        // The buyer has nothing to do on Steam in this state; surfacing their
        // own trade URL back to them would be noise at best.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.PAYMENT_RECEIVED,
            buyerId: _buyer.Id,
            buyerTradeUrl: "https://steamcommunity.com/tradeoffer/new/?partner=7766&token=abc");

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.Null(outcome.Body!.SteamTradeOfferUrl);
    }

    [Fact]
    public async Task SteamTradeOfferUrl_Null_For_State_Without_A_Pending_Delivery()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.ACCEPTED,
            buyerId: _buyer.Id,
            buyerTradeUrl: "https://steamcommunity.com/tradeoffer/new/?partner=1&token=t");

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.Null(outcome.Body!.SteamTradeOfferUrl);
    }

    // ---------- T135: buyerInventoryVisible (07 §7.5, 03 §2.3 step 3) ----------
    //
    // The flag tells both parties whether the 02 §9.2 inventory-evidence path
    // is open. It is a projection of BuyerBaselineCapturedAt's NULL-ness, gated
    // on the SAME milestone stamp as the sibling `payment` block, so the four
    // cases below mirror the T123 payment-block cases deliberately.

    [Theory]
    [InlineData(TransactionStatus.CREATED)]
    [InlineData(TransactionStatus.ACCEPTED)]
    public async Task BuyerInventoryVisible_Is_Unknown_Before_The_Seller_Confirms_Readiness(
        TransactionStatus status)
    {
        // "Not read yet" must not be reported as "visible": the baseline read
        // happens inside confirm-ready, so before that stamp there is no answer
        // and the field is suppressed entirely (07 §7.5).
        var transaction = await CreateTransactionAsync(status, buyerId: _buyer.Id);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.Null(outcome.Body!.BuyerInventoryVisible);
    }

    [Fact]
    public async Task BuyerInventoryVisible_Is_True_When_The_Baseline_Was_Captured()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED,
            buyerId: _buyer.Id,
            sellerConfirmed: true,
            baselineCaptured: true);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.True(outcome.Body!.BuyerInventoryVisible);
    }

    [Fact]
    public async Task BuyerInventoryVisible_Is_False_When_The_Baseline_Read_Failed()
    {
        // 06 §3.5: a NULL BuyerBaselineCapturedAt IS the signal that the
        // evidence path is closed — the seller confirmed, the read did not land.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED,
            buyerId: _buyer.Id,
            sellerConfirmed: true,
            baselineCaptured: false);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.False(outcome.Body!.BuyerInventoryVisible);
    }

    [Fact]
    public async Task BuyerInventoryVisible_Reaches_The_Buyer_Too()
    {
        // 03 §3.5 — the obligation created by a false flag ("only your own
        // 'Teslim Aldım' can prove delivery") is the BUYER's, and the buyer
        // never sees the §7.6a confirm-ready reply the seller got it from.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.PAYMENT_RECEIVED,
            buyerId: _buyer.Id,
            sellerConfirmed: true,
            baselineCaptured: false);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.False(outcome.Body!.BuyerInventoryVisible);
    }

    [Fact]
    public async Task BuyerInventoryVisible_Survives_A_Cancellation_That_Happened_After_The_Read()
    {
        // Same rule as the payment block: the read really did happen, and a
        // dispute or an admin may still need to know which evidence path
        // existed. A status-set gate would erase that.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.CANCELLED_TIMEOUT,
            buyerId: _buyer.Id,
            sellerConfirmed: true,
            baselineCaptured: true);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.True(outcome.Body!.BuyerInventoryVisible);
    }

    [Fact]
    public async Task BuyerInventoryVisible_Is_Never_Shown_To_A_Public_Viewer()
    {
        // A visitor who is not a party carries no delivery obligation, and the
        // readability of a stranger's Steam inventory is not theirs to learn.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED,
            buyerId: _buyer.Id,
            sellerConfirmed: true,
            baselineCaptured: true);

        var outcome = await BuildSut().GetAsync(
            transaction.Id, callerId: null, callerSteamId: null, CancellationToken.None);

        Assert.Null(outcome.Body!.BuyerInventoryVisible);
    }

    [Fact]
    public async Task BuyerInventoryVisible_Is_Hidden_From_A_Stranger_Holding_A_Spent_Invite()
    {
        // The reachable stranger case, and the one with real stakes: the invite
        // path hands a non-party authenticated caller `role = null` once the
        // invite is spent (GetByInviteTokenAsync's final else). Unlike a
        // prospective buyer — only possible while the transaction is still
        // CREATED, so its baseline has never been read — a spent invite can point
        // at a transaction that passed the readiness milestone long ago. This is
        // therefore the one path where a stranger holding a stale link could
        // otherwise learn whether the buyer's Steam inventory is readable.
        //
        // What protects it is BuildResponseAsync's `if (role is null) return
        // BuildPublicResponse(...)`, not the `role is null` clause inside
        // BuildBuyerInventoryVisible — a mutation probe showed that clause is
        // unreachable defence-in-depth, kept only to mirror its two siblings
        // (BuildPaymentAsync, BuildSellerPayoutAsync). The assertion below is
        // about the OUTCOME, which is what the caller actually gets.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED,
            buyerId: _buyer.Id,
            method: BuyerIdentificationMethod.OPEN_LINK,
            inviteToken: "inv-spent-token",
            sellerConfirmed: true,
            baselineCaptured: true);

        var stranger = Guid.NewGuid();
        var outcome = await BuildSut().GetByInviteTokenAsync(
            "inv-spent-token", stranger, callerSteamId: null, CancellationToken.None);

        Assert.Equal(TransactionDetailStatus.Found, outcome.Status);
        // Guard rails for the setup itself: if either of these drifts the test
        // would stop exercising the intended path while still passing.
        Assert.Null(outcome.Body!.UserRole);
        Assert.Null(outcome.Body.BuyerInventoryVisible);
    }

    // ---------- WP2c: cancelInfo.statusAtCancellation ----------

    [Fact]
    public async Task CancelInfo_StatusAtCancellation_Comes_From_The_Recorded_Transition()
    {
        // No new column: the status the flow stopped at is recovered from the
        // TransactionHistory row that moved it into the terminal state.
        var transaction = await CreateTransactionAsync(TransactionStatus.CANCELLED_ADMIN);
        await SeedHistoryAsync(
            transaction.Id, TransactionStatus.PAYMENT_RECEIVED, TransactionStatus.CANCELLED_ADMIN, -2);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.Equal(
            nameof(TransactionStatus.PAYMENT_RECEIVED),
            outcome.Body!.CancelInfo!.StatusAtCancellation);
    }

    [Fact]
    public async Task CancelInfo_StatusAtCancellation_Is_Null_Without_A_History_Row()
    {
        // Pre-history records must not break — the client falls back to its old
        // rendering when the field is absent.
        var transaction = await CreateTransactionAsync(TransactionStatus.CANCELLED_ADMIN);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.NotNull(outcome.Body!.CancelInfo);
        Assert.Null(outcome.Body.CancelInfo!.StatusAtCancellation);
    }

    [Fact]
    public async Task CancelInfo_StatusAtCancellation_Ignores_Transitions_Into_Other_States()
    {
        // Only the transition INTO the current status counts. A flow that went
        // CREATED -> ACCEPTED -> PAYMENT_RECEIVED -> CANCELLED_ADMIN must report
        // PAYMENT_RECEIVED, not the first hop it ever made.
        var transaction = await CreateTransactionAsync(TransactionStatus.CANCELLED_ADMIN);
        await SeedHistoryAsync(transaction.Id, TransactionStatus.CREATED, TransactionStatus.ACCEPTED, -10);
        await SeedHistoryAsync(
            transaction.Id, TransactionStatus.ACCEPTED, TransactionStatus.PAYMENT_RECEIVED, -6);
        await SeedHistoryAsync(
            transaction.Id, TransactionStatus.PAYMENT_RECEIVED, TransactionStatus.CANCELLED_ADMIN, -2);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.Equal(
            nameof(TransactionStatus.PAYMENT_RECEIVED),
            outcome.Body!.CancelInfo!.StatusAtCancellation);
    }

    [Fact]
    public async Task CancelInfo_StatusAtCancellation_Takes_The_Newest_Entry_Into_The_Status()
    {
        // A transaction can re-enter the same terminal status (re-cancel after an
        // admin unwind). The newest transition is the one being displayed.
        var transaction = await CreateTransactionAsync(TransactionStatus.CANCELLED_ADMIN);
        await SeedHistoryAsync(
            transaction.Id, TransactionStatus.CREATED, TransactionStatus.CANCELLED_ADMIN, -20);
        await SeedHistoryAsync(
            transaction.Id, TransactionStatus.ITEM_DELIVERED, TransactionStatus.CANCELLED_ADMIN, -1);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.Equal(
            nameof(TransactionStatus.ITEM_DELIVERED),
            outcome.Body!.CancelInfo!.StatusAtCancellation);
    }

    private async Task SeedHistoryAsync(
        Guid transactionId,
        TransactionStatus? previous,
        TransactionStatus next,
        int minutesAgo)
    {
        Context.Set<TransactionHistory>().Add(new TransactionHistory
        {
            TransactionId = transactionId,
            PreviousStatus = previous,
            NewStatus = next,
            Trigger = "test",
            // FK_TransactionHistory_Users_ActorId — the row must point at a real user.
            ActorType = ActorType.SYSTEM,
            ActorId = _seller.Id,
            CreatedAt = _clock.GetUtcNow().UtcDateTime.AddMinutes(minutesAgo),
        });
        await Context.SaveChangesAsync();
    }

    // ---------- T172g: buyerTradeUrlInvalidSince (07 §7.5, §7.6c) ----------

    [Fact]
    public async Task BuyerTradeUrlInvalidSince_Is_Surfaced_To_The_Buyer()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, buyerId: _buyer.Id);
        var since = _clock.GetUtcNow().UtcDateTime.AddMinutes(-20);
        transaction.BuyerTradeUrlInvalidSince = since;
        await Context.SaveChangesAsync();

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.Equal(since, outcome.Body!.BuyerTradeUrlInvalidSince);
    }

    [Fact]
    public async Task BuyerTradeUrlInvalidSince_Is_Not_Shown_To_The_Seller()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, buyerId: _buyer.Id);
        transaction.BuyerTradeUrlInvalidSince = _clock.GetUtcNow().UtcDateTime.AddMinutes(-20);
        await Context.SaveChangesAsync();

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        Assert.Null(outcome.Body!.BuyerTradeUrlInvalidSince);
    }

    [Fact]
    public async Task BuyerTradeUrlInvalidSince_Is_Suppressed_Where_The_Link_Cannot_Be_Changed()
    {
        // A warning without a working form would be a dead end for the buyer.
        var transaction = await CreateTransactionAsync(TransactionStatus.CANCELLED_ADMIN, buyerId: _buyer.Id);
        transaction.BuyerTradeUrlInvalidSince = _clock.GetUtcNow().UtcDateTime.AddMinutes(-20);
        await Context.SaveChangesAsync();

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.Null(outcome.Body!.BuyerTradeUrlInvalidSince);
    }

    // ---------- WP6b: dispute block (T133a-DisputeBlockNulls) ----------

    [Fact]
    public async Task Dispute_Block_Is_Surfaced_To_A_Party()
    {
        // Contract-defined since T58 and hardcoded null until WP6b, so a party
        // with an open dispute got a response that denied it existed.
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, buyerId: _buyer.Id);
        _disputeSummaries.Summary = new DisputeSummaryDto(
            Id: Guid.NewGuid(),
            Type: "PAYMENT",
            Status: "OPEN",
            AutoCheckResult: "no matching transfer",
            CanSubmitTxHash: true,
            CanEscalate: true,
            CreatedAt: _clock.GetUtcNow().UtcDateTime);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.Equal("PAYMENT", outcome.Body!.Dispute!.Type);
        Assert.Equal("OPEN", outcome.Body.Dispute!.Status);
        Assert.True(outcome.Body.Dispute.CanSubmitTxHash);
        Assert.Contains(transaction.Id, _disputeSummaries.Queried);
    }

    [Fact]
    public async Task Dispute_Block_Is_Null_When_There_Is_No_Dispute()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, buyerId: _buyer.Id);
        _disputeSummaries.Summary = null;

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.Null(outcome.Body!.Dispute);
    }

    [Fact]
    public async Task Dispute_Block_Is_Not_Queried_For_A_Public_Viewer()
    {
        // A dispute is private to the two parties and an admin — the public
        // shape must not even ask for it.
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, buyerId: _buyer.Id);
        _disputeSummaries.Summary = new DisputeSummaryDto(
            Guid.NewGuid(), "PAYMENT", "OPEN", null, false, false,
            _clock.GetUtcNow().UtcDateTime);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, callerId: null, callerSteamId: null, CancellationToken.None);

        Assert.Null(outcome.Body!.Dispute);
        Assert.Empty(_disputeSummaries.Queried);
    }

    // ---------- WP6b: payment status / txHash / confirmedAt ----------

    [Fact]
    public async Task Payment_Block_Reports_The_Buyer_Payment_Row()
    {
        // 07 §7.5 promised these three and all were hardcoded null, so a buyer
        // who had already paid saw a block that looked like nothing arrived.
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(transaction.Id);
        await SeedBuyerPaymentAsync(
            transaction.Id, BlockchainTransactionStatus.CONFIRMED, "0xabc", minutesAgo: -5);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        var payment = outcome.Body!.Payment!;
        Assert.Equal("CONFIRMED", payment.Status);
        Assert.Equal("0xabc", payment.TxHash);
        Assert.NotNull(payment.ConfirmedAt);
    }

    [Fact]
    public async Task Payment_Block_Leaves_The_Three_Null_Before_Any_Transfer()
    {
        // "Nothing has arrived" is not the same as "0 received" — the absence
        // of all three is what says the former.
        var transaction = await CreateTransactionAsync(TransactionStatus.SELLER_CONFIRMED, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(transaction.Id);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        var payment = outcome.Body!.Payment!;
        Assert.Null(payment.Status);
        Assert.Null(payment.TxHash);
        Assert.Null(payment.ConfirmedAt);
        // The address half still renders — that is what the buyer pays to.
        Assert.False(string.IsNullOrEmpty(payment.Address));
    }

    [Fact]
    public async Task Payment_Block_Describes_The_Newest_Incoming_Row()
    {
        // Multi-payment and late-payment both write another BUYER_PAYMENT row;
        // the block describes the one the flow is standing on.
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(transaction.Id);
        await SeedBuyerPaymentAsync(
            transaction.Id, BlockchainTransactionStatus.CONFIRMED, "0xold", minutesAgo: -30);
        await SeedBuyerPaymentAsync(
            transaction.Id, BlockchainTransactionStatus.DETECTED, "0xnew", minutesAgo: -1);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.Equal("0xnew", outcome.Body!.Payment!.TxHash);
        Assert.Equal("DETECTED", outcome.Body.Payment!.Status);
    }

    // ---------- T172i K2: paymentEvents from the ledger ----------

    [Fact]
    public async Task PaymentEvents_Report_An_Underpayment_And_Its_Refund()
    {
        // The UI-tour case (K2): 84.90 arrived against 104.90, the amount
        // validation queued an INCORRECT_AMOUNT_REFUND of 82.90 net (2.00 fee)
        // in the same unit of work, and the refund confirmed on chain. Before
        // T172i the array was always empty and the page kept saying "send
        // 104.90" as if nothing had happened.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(transaction.Id, expectedAmount: 104.90m);
        var at = _clock.GetUtcNow().UtcDateTime.AddMinutes(-10);
        await AddIncomingAsync(transaction.Id, BlockchainTransactionType.BUYER_PAYMENT, 84.90m, "0xunder", at);
        await AddRefundAsync(transaction.Id, BlockchainTransactionType.INCORRECT_AMOUNT_REFUND,
            net: 82.90m, fee: 2.00m, at, BlockchainTransactionStatus.CONFIRMED, "0xback");

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        var e = Assert.Single(outcome.Body!.PaymentEvents!);
        Assert.Equal("INCORRECT_AMOUNT", e.Type);
        Assert.Equal("84.90", e.ReceivedAmount);
        Assert.Equal("104.90", e.ExpectedAmount);
        Assert.Equal("0xunder", e.IncomingTxHash);
        Assert.Equal("82.90", e.RefundAmount);
        Assert.Equal("2.00", e.RefundFee);
        Assert.Equal("0xback", e.RefundTxHash);
        Assert.Equal("CONFIRMED", e.RefundStatus);
        Assert.Equal("USDT", e.Token);
        Assert.Null(e.TokenContract);
    }

    [Fact]
    public async Task PaymentEvents_Report_A_Wrong_Token_With_A_Pending_Refund_To_The_Seller_Too()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.SELLER_CONFIRMED, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(transaction.Id, expectedAmount: 104.90m);
        var at = _clock.GetUtcNow().UtcDateTime.AddMinutes(-3);
        await AddIncomingAsync(transaction.Id, BlockchainTransactionType.WRONG_TOKEN_INCOMING, 104.90m, "0xusdc", at);
        await AddRefundAsync(transaction.Id, BlockchainTransactionType.WRONG_TOKEN_REFUND,
            net: 102.90m, fee: 2.00m, at, BlockchainTransactionStatus.PENDING, txHash: null);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _seller.Id, SellerSteamId, CancellationToken.None);

        var e = Assert.Single(outcome.Body!.PaymentEvents!);
        Assert.Equal("WRONG_TOKEN", e.Type);
        Assert.Equal("PENDING", e.RefundStatus);
        Assert.Null(e.RefundTxHash);
        // T172i S1-1 — the token that arrived (the row's ActualTokenAddress is
        // the TRON mainnet USDC contract), not the transaction's USDT.
        Assert.Equal("USDC", e.Token);
        Assert.Equal("TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8", e.TokenContract);
    }

    [Fact]
    public async Task PaymentEvents_Ignore_The_Cancellation_Refund_Of_An_Accepted_Payment()
    {
        // BUYER_REFUND is the cancellation refund (the `refund` block), not a
        // rejected payment: an exactly paid, then cancelled transaction has no
        // payment event.
        var transaction = await CreateTransactionAsync(
            TransactionStatus.CANCELLED_ADMIN, buyerId: _buyer.Id, sellerConfirmed: true);
        await AddPaymentAddressAsync(transaction.Id);
        await SeedBuyerPaymentAsync(transaction.Id, BlockchainTransactionStatus.CONFIRMED, "0xpaid", minutesAgo: -30);
        await AddConfirmedRefundAsync(transaction.Id, netAmount: 100m, gasSnapshot: 2m);

        var outcome = await BuildSut()
            .GetAsync(transaction.Id, _buyer.Id, BuyerSteamId, CancellationToken.None);

        Assert.NotNull(outcome.Body!.PaymentEvents);
        Assert.Empty(outcome.Body.PaymentEvents!);
    }

    private async Task AddIncomingAsync(
        Guid transactionId, BlockchainTransactionType type, decimal amount, string txHash, DateTime at)
    {
        var address = await Context.Set<PaymentAddress>().AsNoTracking()
            .FirstAsync(a => a.TransactionId == transactionId);
        Context.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            PaymentAddressId = address.Id,
            Type = type,
            TxHash = txHash,
            FromAddress = ValidWallet,
            ToAddress = PaymentDepositAddress,
            Amount = amount,
            Token = StablecoinType.USDT,
            ActualTokenAddress = type == BlockchainTransactionType.WRONG_TOKEN_INCOMING
                ? "TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8"
                : null,
            Status = BlockchainTransactionStatus.CONFIRMED,
            BlockNumber = 1_400_000L,
            ConfirmationCount = 20,
            RetryCount = 0,
            CreatedAt = at,
            ConfirmedAt = at,
        });
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
    }

    private async Task AddRefundAsync(
        Guid transactionId, BlockchainTransactionType type, decimal net, decimal fee, DateTime at,
        BlockchainTransactionStatus status, string? txHash)
    {
        var confirmed = status == BlockchainTransactionStatus.CONFIRMED;
        Context.Set<BlockchainTransaction>().Add(new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = transactionId,
            Type = type,
            TxHash = txHash,
            FromAddress = confirmed ? PaymentDepositAddress : string.Empty,
            ToAddress = ValidWallet,
            Amount = net,
            Token = StablecoinType.USDT,
            ActualTokenAddress = type == BlockchainTransactionType.WRONG_TOKEN_REFUND
                ? "TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8"
                : null,
            GasFee = fee,
            Status = status,
            BlockNumber = confirmed ? 1_400_100L : null,
            ConfirmationCount = confirmed ? 20 : 0,
            RetryCount = 0,
            CreatedAt = at,
            ConfirmedAt = confirmed ? at.AddMinutes(2) : null,
        });
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
    }
}
