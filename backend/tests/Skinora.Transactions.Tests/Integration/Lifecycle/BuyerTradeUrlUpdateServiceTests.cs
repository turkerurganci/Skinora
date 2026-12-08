using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Domain.StateMachine;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.Lifecycle;

/// <summary>
/// T172g — <see cref="BuyerTradeUrlUpdateService"/> (07 §7.6c, kabul kriteri 7):
/// ownership, state, format, success and the clearing of the invalid-link stamps.
/// </summary>
public class BuyerTradeUrlUpdateServiceTests : IntegrationTestBase
{
    static BuyerTradeUrlUpdateServiceTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        Skinora.Platform.Infrastructure.Persistence.PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private const string ValidWallet1 = "TXyzABCDEFGHJKLMNPQRSTUVWXYZ234567";
    private const string ValidWallet2 = "TabcDEFGHJKLMNPQRSTUVWXYZ234567Xyz";
    private const string SellerSteamId = "76561198000000190";
    private const string BuyerSteamId = "76561198000000191";
    private const string StrangerSteamId = "76561198000000192";
    private const ulong SteamId64ToId32Offset = 76561197960265728UL;

    private static string TradeUrlFor(string steamId64, string token) =>
        $"https://steamcommunity.com/tradeoffer/new/?partner={ulong.Parse(steamId64) - SteamId64ToId32Offset}&token={token}";

    private static readonly string OldTradeUrl = TradeUrlFor(BuyerSteamId, "OldTok01");

    private User _seller = null!;
    private User _buyer = null!;
    private User _stranger = null!;
    private FakeTimeProvider _clock = null!;
    private StubTradeHoldChecker _tradeHold = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = new User { Id = Guid.NewGuid(), SteamId = SellerSteamId, SteamDisplayName = "Seller" };
        _buyer = new User { Id = Guid.NewGuid(), SteamId = BuyerSteamId, SteamDisplayName = "Buyer" };
        _stranger = new User { Id = Guid.NewGuid(), SteamId = StrangerSteamId, SteamDisplayName = "Stranger" };
        context.Set<User>().AddRange(_seller, _buyer, _stranger);
        await context.SaveChangesAsync();

        _clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        _tradeHold = new StubTradeHoldChecker();
    }

    // ---------- Success ----------

    [Theory]
    [InlineData(TransactionStatus.ACCEPTED)]
    [InlineData(TransactionStatus.SELLER_CONFIRMED)]
    [InlineData(TransactionStatus.PAYMENT_RECEIVED)]
    [InlineData(TransactionStatus.ITEM_DELIVERED)]
    public async Task Buyer_Saves_A_New_Link_And_The_Invalid_Stamps_Are_Cleared(TransactionStatus status)
    {
        var transaction = await CreateTransactionAsync(status, invalidLink: true);
        var nowUtc = _clock.GetUtcNow().UtcDateTime;

        // Pasted with a tracking parameter: the stored form must be the normalized one.
        var outcome = await BuildSut().UpdateAsync(
            _buyer.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(BuyerSteamId, "NewTok02") + "&utm_source=x"),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.Updated, outcome.Status);
        Assert.Equal(status, outcome.Body!.Status);
        Assert.Equal(TradeUrlFor(BuyerSteamId, "NewTok02"), outcome.Body.TradeUrl);
        Assert.Equal(nowUtc, outcome.Body.UpdatedAt);

        var persisted = await Context.Set<Transaction>().AsNoTracking()
            .SingleAsync(t => t.Id == transaction.Id);
        Assert.Equal(TradeUrlFor(BuyerSteamId, "NewTok02"), persisted.BuyerTradeUrl);
        Assert.Null(persisted.BuyerTradeUrlInvalidSince);
        Assert.Null(persisted.BuyerTradeUrlInvalidNotifiedAt);
        Assert.Equal(status, persisted.Status);

        // The MA probe ran with the NEW link's token, for the buyer's own account.
        Assert.Equal(BuyerSteamId, _tradeHold.LastSteamId);
        Assert.Equal("NewTok02", _tradeHold.LastAccessToken);
    }

    [Fact]
    public async Task Success_Writes_A_Status_Preserving_History_Row_Without_The_Link()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, invalidLink: true);

        await BuildSut().UpdateAsync(
            _buyer.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(BuyerSteamId, "NewTok02")),
            CancellationToken.None);

        var row = await Context.Set<TransactionHistory>().AsNoTracking()
            .SingleAsync(h => h.TransactionId == transaction.Id);
        Assert.Equal(BuyerTradeUrlUpdateService.HistoryTrigger, row.Trigger);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, row.PreviousStatus);
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, row.NewStatus);
        Assert.Equal(ActorType.USER, row.ActorType);
        Assert.Equal(_buyer.Id, row.ActorId);
        // The token grants access to the buyer's trade-offer inventory; it must
        // not be copied into the append-only audit trail.
        Assert.DoesNotContain("NewTok02", row.AdditionalData);
        Assert.DoesNotContain("OldTok01", row.AdditionalData);
        using var doc = JsonDocument.Parse(row.AdditionalData!);
        Assert.Equal(JsonValueKind.String, doc.RootElement.GetProperty("previousLinkInvalidSince").ValueKind);
    }

    [Fact]
    public async Task A_Link_That_Was_Never_Invalid_Can_Still_Be_Replaced()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.ACCEPTED, invalidLink: false);

        var outcome = await BuildSut().UpdateAsync(
            _buyer.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(BuyerSteamId, "NewTok02")),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.Updated, outcome.Status);
    }

    // ---------- Ownership ----------

    [Fact]
    public async Task Seller_Is_Refused_With_NotAParty()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, invalidLink: true);

        var outcome = await BuildSut().UpdateAsync(
            _seller.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(SellerSteamId, "NewTok02")),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.NotAParty, outcome.Status);
        Assert.Equal(TransactionErrorCodes.NotAParty, outcome.ErrorCode);
        await AssertUnchangedAsync(transaction.Id);
    }

    [Fact]
    public async Task Stranger_Is_Refused_With_NotAParty()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.ACCEPTED, invalidLink: true);

        var outcome = await BuildSut().UpdateAsync(
            _stranger.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(StrangerSteamId, "NewTok02")),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.NotAParty, outcome.Status);
        await AssertUnchangedAsync(transaction.Id);
    }

    [Fact]
    public async Task Unknown_Transaction_Is_NotFound()
    {
        var outcome = await BuildSut().UpdateAsync(
            _buyer.Id, Guid.NewGuid(),
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(BuyerSteamId, "NewTok02")),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.NotFound, outcome.Status);
        Assert.Equal(TransactionErrorCodes.TransactionNotFound, outcome.ErrorCode);
    }

    [Fact]
    public async Task A_Link_Of_Another_Steam_Account_Is_Refused_With_422_Code()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.PAYMENT_RECEIVED, invalidLink: true);

        var outcome = await BuildSut().UpdateAsync(
            _buyer.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(StrangerSteamId, "NewTok02")),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.TradeUrlNotOwned, outcome.Status);
        Assert.Equal(TransactionErrorCodes.InvalidTradeUrl, outcome.ErrorCode);
        Assert.Equal(0, _tradeHold.CallCount);
        await AssertUnchangedAsync(transaction.Id);
    }

    // ---------- State ----------

    [Theory]
    [InlineData(TransactionStatus.CREATED)]
    [InlineData(TransactionStatus.COMPLETED)]
    [InlineData(TransactionStatus.CANCELLED_BUYER)]
    public async Task Outside_Accepted_To_ItemDelivered_Is_Refused(TransactionStatus status)
    {
        var transaction = await CreateTransactionAsync(status, invalidLink: true);

        var outcome = await BuildSut().UpdateAsync(
            _buyer.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(BuyerSteamId, "NewTok02")),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.InvalidStateTransition, outcome.Status);
        Assert.Equal(TransactionErrorCodes.InvalidStateTransition, outcome.ErrorCode);
        await AssertUnchangedAsync(transaction.Id);
    }

    [Fact]
    public async Task Emergency_Hold_Is_Refused()
    {
        var transaction = await CreateTransactionAsync(
            TransactionStatus.PAYMENT_RECEIVED, invalidLink: true, onHold: true);

        var outcome = await BuildSut().UpdateAsync(
            _buyer.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(BuyerSteamId, "NewTok02")),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.InvalidStateTransition, outcome.Status);
        Assert.Equal(TransactionStateMachine.OnHoldErrorCode, outcome.ErrorCode);
        await AssertUnchangedAsync(transaction.Id);
    }

    // ---------- Format ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("https://evil.example.com/tradeoffer/new/?partner=40000463&token=AbCdEfGh")]
    [InlineData("https://steamcommunity.com/tradeoffer/new/?partner=40000463")]
    public async Task Malformed_Link_Is_Refused_With_InvalidTradeUrl(string? tradeUrl)
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.ACCEPTED, invalidLink: true);

        var outcome = await BuildSut().UpdateAsync(
            _buyer.Id, transaction.Id, new UpdateBuyerTradeUrlRequest(tradeUrl), CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.InvalidTradeUrlFormat, outcome.Status);
        Assert.Equal(TransactionErrorCodes.InvalidTradeUrl, outcome.ErrorCode);
        await AssertUnchangedAsync(transaction.Id);
    }

    // ---------- Mobile Authenticator probe (07 §7.6 md.3) ----------

    [Fact]
    public async Task Inactive_Mobile_Authenticator_Is_Refused()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.ACCEPTED, invalidLink: true);
        _tradeHold.Result = new TradeHoldResult(Available: true, Active: false, SetupGuideUrl: null);

        var outcome = await BuildSut().UpdateAsync(
            _buyer.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(BuyerSteamId, "NewTok02")),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.MobileAuthenticatorRequired, outcome.Status);
        Assert.Equal(TransactionErrorCodes.MobileAuthenticatorRequired, outcome.ErrorCode);
        await AssertUnchangedAsync(transaction.Id);
    }

    [Fact]
    public async Task Unanswered_Probe_Fails_Closed_With_SteamUnavailable()
    {
        var transaction = await CreateTransactionAsync(TransactionStatus.ACCEPTED, invalidLink: true);
        _tradeHold.Result = new TradeHoldResult(Available: false, Active: false, SetupGuideUrl: null);

        var outcome = await BuildSut().UpdateAsync(
            _buyer.Id, transaction.Id,
            new UpdateBuyerTradeUrlRequest(TradeUrlFor(BuyerSteamId, "NewTok02")),
            CancellationToken.None);

        Assert.Equal(UpdateBuyerTradeUrlStatus.SteamUnavailable, outcome.Status);
        Assert.Equal(TransactionErrorCodes.SteamUnavailable, outcome.ErrorCode);
        await AssertUnchangedAsync(transaction.Id);
    }

    // ---------- Helpers ----------

    private async Task AssertUnchangedAsync(Guid transactionId)
    {
        var persisted = await Context.Set<Transaction>().AsNoTracking()
            .SingleAsync(t => t.Id == transactionId);
        Assert.Equal(OldTradeUrl, persisted.BuyerTradeUrl);
        Assert.NotNull(persisted.BuyerTradeUrlInvalidSince);
        Assert.False(await Context.Set<TransactionHistory>().AsNoTracking()
            .AnyAsync(h => h.TransactionId == transactionId));
    }

    private async Task<Transaction> CreateTransactionAsync(
        TransactionStatus status, bool invalidLink, bool onHold = false)
    {
        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        var accepted = status != TransactionStatus.CREATED;
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = status,
            SellerId = _seller.Id,
            BuyerId = _buyer.Id,
            BuyerIdentificationMethod = BuyerIdentificationMethod.STEAM_ID,
            TargetBuyerSteamId = BuyerSteamId,
            BuyerRefundAddress = ValidWallet2,
            BuyerTradeUrl = OldTradeUrl,
            ItemAssetId = "27348562891",
            ItemClassId = "310776959",
            ItemInstanceId = "188530139",
            ItemName = "Tec-9 | Fuel Injector",
            StablecoinType = StablecoinType.USDT,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            SellerPayoutAddress = ValidWallet1,
            PaymentTimeoutMinutes = 1440,
            AcceptedAt = accepted ? nowUtc.AddHours(-2) : null,
            Network = accepted ? BlockchainNetwork.TRON : null,
            SellerConfirmDeadline = status == TransactionStatus.ACCEPTED ? nowUtc.AddHours(1) : null,
            AcceptDeadline = accepted ? null : nowUtc.AddHours(1),
            SellerReadyConfirmedAt =
                status is TransactionStatus.SELLER_CONFIRMED or TransactionStatus.PAYMENT_RECEIVED
                    or TransactionStatus.ITEM_DELIVERED or TransactionStatus.COMPLETED
                    ? nowUtc.AddMinutes(-90)
                    : null,
            BuyerTradeUrlInvalidSince = invalidLink ? nowUtc.AddMinutes(-30) : null,
            BuyerTradeUrlInvalidNotifiedAt = invalidLink ? nowUtc.AddMinutes(-30) : null,
        };
        if (status == TransactionStatus.CANCELLED_BUYER)
        {
            // CK_Transactions_Cancel — CANCELLED_* requires these three.
            transaction.CancelledBy = CancelledByType.BUYER;
            transaction.CancelReason = "buyer cancel (test)";
            transaction.CancelledAt = nowUtc.AddMinutes(-2);
        }
        if (onHold)
        {
            transaction.IsOnHold = true;
            transaction.EmergencyHoldAt = nowUtc;
            transaction.EmergencyHoldReason = "Sanctions match";
            // FK to Users — the seller stands in for the admin.
            transaction.EmergencyHoldByAdminId = _seller.Id;
            transaction.PreviousStatusBeforeHold = (int)status;
            // CK_Transactions_FreezeHold_Reverse — a hold freezes the timeout.
            transaction.TimeoutFreezeReason = TimeoutFreezeReason.EMERGENCY_HOLD;
            transaction.TimeoutFrozenAt = nowUtc;
            transaction.TimeoutRemainingSeconds = 600;
        }
        Context.Set<Transaction>().Add(transaction);
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
        return transaction;
    }

    private BuyerTradeUrlUpdateService BuildSut() =>
        new(
            Context,
            // The real parser: the endpoint must accept exactly what acceptance does.
            new TradeUrlParser(),
            _tradeHold,
            NullLogger<BuyerTradeUrlUpdateService>.Instance,
            _clock);

    private sealed class StubTradeHoldChecker : ITradeHoldChecker
    {
        public TradeHoldResult Result { get; set; } = new(Available: true, Active: true, SetupGuideUrl: null);
        public int CallCount { get; private set; }
        public string? LastSteamId { get; private set; }
        public string? LastAccessToken { get; private set; }

        public Task<TradeHoldResult> CheckAsync(
            string steamId64, string tradeOfferAccessToken, CancellationToken cancellationToken)
        {
            CallCount++;
            LastSteamId = steamId64;
            LastAccessToken = tradeOfferAccessToken;
            return Task.FromResult(Result);
        }
    }
}
