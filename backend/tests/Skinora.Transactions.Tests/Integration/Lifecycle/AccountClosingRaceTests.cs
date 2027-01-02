using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Skinora.Platform.Application.UserSuspension;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Platform.Infrastructure.Reputation;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Account;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Pricing;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Transactions.Tests.Helpers;
using Skinora.Users.Application.Account;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Application.Settings;
using Skinora.Users.Application.Wallet;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.Lifecycle;

/// <summary>
/// T227 (⚠ PARA, backlog <c>AccountClosingRacesWithPrivateSale</c>) — an account is
/// closed in the same moment it opens or accepts a transaction. Whichever is
/// committed first wins and the other one sees it: no open transaction is left with
/// a closed account. Real SQL Server; the two sides run in their own connections and
/// are stopped at a named point, not by timing.
/// </summary>
public sealed class AccountClosingRaceTests : IntegrationTestBase
{
    static AccountClosingRaceTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private const string SellerWallet = "THfUtCxb8h8unh2SMVPjokNfNuVAZT16Ja";
    private const string BuyerWallet = "TMwDwmmHe5vTFDEiGNWF8RGxic9b8a2sdY";
    private const string AssetId = "27348562891";
    private const ulong SteamId64ToId32Offset = 76561197960265728UL;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly User _seller = Person("76561198000000160", SellerWallet);
    private readonly User _buyer = Person("76561198000000161", null);
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSteamInventoryReader _inventory = new();
    private readonly RecordingOutbox _outbox = new();
    private string? _onlyConnection;

    private static User Person(string steamId, string? payout)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            SteamId = steamId,
            SteamDisplayName = "Person " + steamId[^3..],
            MobileAuthenticatorVerified = true,
        };
        if (payout is not null)
            user.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, payout));
        return user;
    }

    protected override async Task SeedAsync(AppDbContext context)
    {
        context.Set<User>().AddRange(_seller, _buyer);
        await context.SaveChangesAsync();
        foreach (var (key, value) in new[]
        {
            (TransactionLimitsProvider.MaxConcurrentKey, "5"),
            (TransactionLimitsProvider.PaymentTimeoutMinKey, "360"),
            (TransactionLimitsProvider.PaymentTimeoutMaxKey, "4320"),
            (TransactionLimitsProvider.PaymentTimeoutDefaultKey, "1440"),
            (TransactionLimitsProvider.AcceptTimeoutKey, "60"),
            (TransactionLimitsProvider.MinAmountKey, "10"),
            (TransactionLimitsProvider.MaxAmountKey, "50000"),
            (TransactionLimitsProvider.CommissionRateKey, "0.02"),
            (TransactionLimitsProvider.OpenLinkEnabledKey, "true"),
        })
            await context.ConfigureSettingAsync(key, value);

        _inventory.Register(_seller.SteamId, new InventoryItemSnapshot(
            AssetId, "abc-class", "abc-instance", "AK-47 | Redline", "AK-47 | Redline (Field-Tested)",
            "https://example/icon.png", "Field-Tested", "Rifle", InspectLink: null, IsTradeable: true));
    }

    public enum Closing
    {
        Delete,
        Deactivate,
    }

    /// <summary>How the account about to be closed gets a transaction.</summary>
    public enum Side
    {
        SellerOpens,
        BuyerAccepts,
    }

    public static TheoryData<Side, Closing> Sequences()
    {
        var data = new TheoryData<Side, Closing>();
        foreach (var side in Enum.GetValues<Side>())
            foreach (var closing in Enum.GetValues<Closing>())
                data.Add(side, closing);
        return data;
    }

    /// <summary>…and with row versions on (READ_COMMITTED_SNAPSHOT), where a plain read waits for nobody.</summary>
    public static TheoryData<Side, Closing, bool> Overlaps()
    {
        var data = new TheoryData<Side, Closing, bool>();
        foreach (var side in Enum.GetValues<Side>())
            foreach (var closing in Enum.GetValues<Closing>())
                foreach (var snapshot in new[] { false, true })
                    data.Add(side, closing, snapshot);
        return data;
    }

    // ------------------------ one finishes inside the other ------------------------

    [Theory]
    [MemberData(nameof(Sequences))]
    public async Task The_Account_Is_Closed_While_Steam_Is_Asked_And_No_Transaction_Is_Opened(Side side, Closing closing)
    {
        var listing = await SeedListingAsync(side);
        var steam = new Gate();

        var trade = TradeAsync(side, listing, atSteam: steam);
        await steam.ReachedAsync(trade);
        Assert.Equal("closed", await CloseAsync(side, closing));
        steam.Open();

        Assert.Equal("refused", await trade.WaitAsync(Limit));
        await AssertNothingLeftWithAClosedAccountAsync(side);
        Assert.Empty(_outbox.Published);
        Assert.True(await IsClosedAsync(side, closing));
    }

    [Theory]
    [MemberData(nameof(Sequences))]
    public async Task A_Transaction_Is_Opened_After_The_Closing_Looked_And_The_Account_Stays(Side side, Closing closing)
    {
        var listing = await SeedListingAsync(side);
        var looked = new Gate();

        var close = CloseAsync(side, closing, afterFirstLook: looked);
        await looked.ReachedAsync(close);
        Assert.Equal("done", await TradeAsync(side, listing));
        looked.Open();

        Assert.Equal("has active transactions", await close.WaitAsync(Limit));
        Assert.False(await IsClosedAsync(side, closing));
        Assert.Equal(1, await ActiveAsync(side));
    }

    // ------------------------ both inside their save ------------------------

    [Theory]
    [MemberData(nameof(Overlaps))]
    public async Task A_Closing_Waits_For_A_Transaction_Being_Saved_And_Then_Refuses(Side side, Closing closing, bool snapshot)
    {
        await SetSnapshotReadsAsync(snapshot);
        var listing = await SeedListingAsync(side);
        var beforeCommit = new Gate();

        var trade = TradeAsync(side, listing, beforeCommit: beforeCommit);
        await beforeCommit.ReachedAsync(trade);
        var close = CloseAsync(side, closing);
        await AssertWaitsAsync(close);
        beforeCommit.Open();

        Assert.Equal("done", await trade.WaitAsync(Limit));
        Assert.Equal("has active transactions", await close.WaitAsync(Limit));
        Assert.False(await IsClosedAsync(side, closing));
        Assert.Equal(1, await ActiveAsync(side));
    }

    [Theory]
    [MemberData(nameof(Overlaps))]
    public async Task A_Transaction_Waits_For_A_Closing_Being_Saved_And_Is_Then_Refused(Side side, Closing closing, bool snapshot)
    {
        await SetSnapshotReadsAsync(snapshot);
        var listing = await SeedListingAsync(side);
        var beforeCommit = new Gate();
        var steam = new Gate();

        // The transaction has passed its first look at the account.
        var trade = TradeAsync(side, listing, atSteam: steam);
        await steam.ReachedAsync(trade);
        var close = CloseAsync(side, closing, beforeCommit: beforeCommit);
        await beforeCommit.ReachedAsync(close);
        steam.Open();
        await AssertWaitsAsync(trade);
        beforeCommit.Open();

        Assert.Equal("closed", await close.WaitAsync(Limit));
        Assert.Equal("refused", await trade.WaitAsync(Limit));
        await AssertNothingLeftWithAClosedAccountAsync(side);
        Assert.Empty(_outbox.Published);
    }

    // ------------------------ the invited buyer's account ------------------------

    [Theory]
    [InlineData(Closing.Delete)]
    [InlineData(Closing.Deactivate)]
    public async Task An_Invited_Buyer_Who_Closes_Meanwhile_Is_Invited_Like_Someone_Without_An_Account(Closing closing)
    {
        var steam = new Gate();
        var trade = TradeAsync(Side.SellerOpens, listing: null, atSteam: steam, invite: _buyer.SteamId);
        await steam.ReachedAsync(trade);
        Assert.Equal("closed", await CloseAsync(Side.BuyerAccepts, closing));
        steam.Open();

        Assert.Equal("done", await trade.WaitAsync(Limit));
        await using var context = CreateContext();
        var opened = await context.Set<Transaction>().AsNoTracking().SingleAsync();
        Assert.Null(opened.BuyerId);
        Assert.Equal(_buyer.SteamId, opened.TargetBuyerSteamId);
        Assert.Null(Assert.IsType<TransactionCreatedEvent>(Assert.Single(_outbox.Published)).BuyerId);
    }

    [Fact]
    public async Task An_Invited_Buyer_With_An_Open_Account_Is_Still_Linked_And_Told()
    {
        Assert.Equal("done", await TradeAsync(Side.SellerOpens, listing: null, invite: _buyer.SteamId));

        await using var context = CreateContext();
        Assert.Equal(_buyer.Id, (await context.Set<Transaction>().AsNoTracking().SingleAsync()).BuyerId);
        Assert.Equal(_buyer.Id, Assert.IsType<TransactionCreatedEvent>(Assert.Single(_outbox.Published)).BuyerId);
    }

    // ------------------------ suspension under the same look ------------------------

    [Theory]
    [InlineData(Side.SellerOpens)]
    [InlineData(Side.BuyerAccepts)]
    public async Task An_Account_Suspended_While_Steam_Is_Asked_Gets_No_New_Transaction(Side side)
    {
        var listing = await SeedListingAsync(side);
        var steam = new Gate();
        var trade = TradeAsync(side, listing, atSteam: steam);
        await steam.ReachedAsync(trade);
        await using (var context = CreateContext())
            await context.Set<User>().Where(u => u.Id == Account(side).Id)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.IsSuspended, true));
        steam.Open();

        Assert.Equal("refused", await trade.WaitAsync(Limit));
        Assert.Equal(0, await ActiveAsync(side));
    }

    // ------------------------ deadlock ------------------------

    /// <summary>
    /// Another writer holds the listing and wants the buyer's row, as an update of
    /// both would. SQL Server ends the acceptance; it runs again and Steam is not asked twice.
    /// </summary>
    [Fact]
    public async Task An_Acceptance_Chosen_As_The_Deadlock_Victim_Is_Saved_Again()
    {
        var listing = await SeedListingAsync(Side.BuyerAccepts);
        await using var other = CreateContext();
        await using var held = await other.Database.BeginTransactionAsync();
        await other.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY HIGH");
        // Steam is asked after the acceptance has read the listing.
        var steam = new Gate();
        var asked = 0;
        var trade = TradeAsync(Side.BuyerAccepts, listing, atSteam: steam, onSteam: () => asked++);
        await steam.ReachedAsync(trade);
        // HOLDLOCK without a change: the listing's version stays what the acceptance read.
        await other.Database.ExecuteSqlRawAsync(
            "DECLARE @id uniqueidentifier; SELECT @id = Id FROM Transactions WITH (UPDLOCK, HOLDLOCK) WHERE Id = {0}", listing!.Value);
        steam.Open();
        await AssertWaitsAsync(trade);

        await other.Set<User>().Where(u => u.Id == _buyer.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.SteamDisplayName, "renamed")).WaitAsync(Limit);
        await held.CommitAsync();

        Assert.Equal("done", await trade.WaitAsync(Limit));
        Assert.Equal(1, asked);
        Assert.Single(_outbox.Published);
        Assert.Equal(1, await ActiveAsync(Side.BuyerAccepts));
    }

    /// <summary>
    /// The same for an opening: another writer has the listings and wants the seller's
    /// row. The opening runs again, and the message it had staged is not staged twice.
    /// </summary>
    [Fact]
    public async Task An_Opening_Chosen_As_The_Deadlock_Victim_Is_Saved_Again()
    {
        await using var other = CreateContext();
        await using var held = await other.Database.BeginTransactionAsync();
        await other.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY HIGH");
        // The message is staged while the seller's row is held and before the insert.
        var publishing = new Gate();
        _outbox.OnPublish = publishing.PassAsync;
        var asked = 0;
        var trade = TradeAsync(Side.SellerOpens, listing: null, onSteam: () => asked++);
        await publishing.ReachedAsync(trade);
        await other.Database.ExecuteSqlRawAsync("DECLARE @n int; SELECT @n = COUNT(*) FROM Transactions WITH (TABLOCKX, HOLDLOCK)");
        publishing.Open();
        await AssertWaitsAsync(trade);

        await other.Set<User>().Where(u => u.Id == _seller.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.SteamDisplayName, "renamed")).WaitAsync(Limit);
        await held.CommitAsync();

        Assert.Equal("done", await trade.WaitAsync(Limit));
        Assert.Equal(1, asked);
        Assert.Single(_outbox.Published);
        Assert.Equal(1, await ActiveAsync(Side.SellerOpens));
    }

    // ------------------------ the connection afterwards ------------------------

    /// <summary>
    /// The row is held by a stricter isolation level, and SQL Server keeps that level on a
    /// connection that returns to the pool. The next query on it must not inherit it.
    /// </summary>
    [Theory]
    [InlineData(Side.SellerOpens)]
    [InlineData(Side.BuyerAccepts)]
    public async Task The_Connection_Goes_Back_To_The_Pool_With_The_Usual_Isolation(Side side)
    {
        _onlyConnection = $"{ConnectionString};Max Pool Size=1;Application Name=T227-{side}";
        Assert.Equal("done", await TradeAsync(side, await SeedListingAsync(side)));

        await using var next = ContextStoppingAt(null);
        const string level = "SELECT CAST(transaction_isolation_level AS int) AS Value FROM sys.dm_exec_sessions WHERE session_id = @@SPID";
        const int readCommitted = 2;
        Assert.Equal(readCommitted, await next.Database.SqlQueryRaw<int>(level).SingleAsync());
        await using var transaction = await next.Database.BeginTransactionAsync();
        Assert.Equal(readCommitted, await next.Database.SqlQueryRaw<int>(level).SingleAsync());
    }

    // ------------------------ T228: only the accounts that were asked for ------------------------

    /// <summary>
    /// T228 (T227 validation, S4-1) — a small <c>Users</c> table was scanned instead of
    /// searched, and every row read stayed locked until the commit: nobody's account could be
    /// updated while a transaction was being saved.
    /// </summary>
    [Theory]
    [InlineData(Side.SellerOpens, 11)]
    [InlineData(Side.SellerOpens, 200)]
    [InlineData(Side.BuyerAccepts, 11)]
    [InlineData(Side.BuyerAccepts, 200)]
    public async Task An_Account_Outside_The_Transaction_Does_Not_Wait(Side side, int others)
    {
        await using var other = CreateContext();
        var strangers = Enumerable.Range(0, others)
            .Select(i => Person($"765611980001{i:D5}", null)).ToList();
        other.Set<User>().AddRange(strangers);
        await other.SaveChangesAsync();
        var listing = await SeedListingAsync(side);
        var beforeCommit = new Gate();

        // Two accounts when the seller opens: their own and the invited buyer's.
        var trade = TradeAsync(side, listing, beforeCommit: beforeCommit,
            invite: side == Side.SellerOpens ? _buyer.SteamId : null);
        await beforeCommit.ReachedAsync(trade);
        await other.Database.OpenConnectionAsync();
        await other.Database.ExecuteSqlRawAsync("SET LOCK_TIMEOUT 2000");
        var ids = strangers.Select(s => s.Id).ToList();
        var updated = await other.Set<User>().Where(u => ids.Contains(u.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.SteamDisplayName, "renamed"));
        beforeCommit.Open();

        Assert.Equal(others, updated);
        Assert.Equal("done", await trade.WaitAsync(Limit));
    }

    /// <summary>
    /// T228 (S4-1) — the seller withdraws the listing in the moment a buyer accepts it. The
    /// withdrawal holds the listing and then writes the seller's reputation; the acceptance
    /// holds the buyer's account and waits for the listing. They meet on the listing only, so
    /// the withdrawal goes through and nothing is a deadlock victim.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Seller_Withdraws_While_The_Buyer_Accepts_And_Nobody_Is_A_Deadlock_Victim(bool snapshot)
    {
        await SetSnapshotReadsAsync(snapshot);
        var listing = await SeedListingAsync(Side.BuyerAccepts);
        var steam = new Gate();
        var accept = TradeAsync(Side.BuyerAccepts, listing, atSteam: steam);
        await steam.ReachedAsync(accept);

        var listingHeld = new Gate();
        var withdraw = WithdrawAsync(listing!.Value, listingHeld);
        await listingHeld.ReachedAsync(withdraw);
        steam.Open();
        await AssertWaitsAsync(accept);
        listingHeld.Open();

        Assert.Equal(CancelTransactionStatus.Cancelled, (await withdraw.WaitAsync(Limit)).Status);
        // The listing changed under the acceptance, and it is no longer there to accept: refused, not an error (T231).
        Assert.Equal(nameof(AcceptTransactionStatus.InvalidStateTransition), await accept.WaitAsync(Limit));
        Assert.Equal(0, await ActiveAsync(Side.BuyerAccepts));
        await using var context = CreateContext();
        Assert.Equal(TransactionStatus.CANCELLED_SELLER, (await context.Set<Transaction>().AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>
    /// T231 (⚠ PARA) — the same meeting with the real non-delivery evaluator. It reads the
    /// transaction's history, and where a plain read waits for locks that is the row the
    /// acceptance has just written while it waits for the listing: a deadlock. The withdrawal is
    /// the victim; it looks again, finds the listing accepted and says so instead of failing.
    /// With row versions nobody waits for a read and the withdrawal wins, as above.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Withdrawal_That_Loses_A_Deadlock_To_The_Acceptance_Is_Told_It_Was_Accepted(bool snapshot)
    {
        await SetSnapshotReadsAsync(snapshot);
        var listing = await SeedListingAsync(Side.BuyerAccepts);
        var steam = new Gate();
        var accept = TradeAsync(Side.BuyerAccepts, listing, atSteam: steam);
        await steam.ReachedAsync(accept);

        var listingHeld = new Gate();
        var retries = new RetryCounter();
        var withdraw = WithdrawAsync(listing!.Value, listingHeld, retries);
        await listingHeld.ReachedAsync(withdraw);
        steam.Open();
        await AssertWaitsAsync(accept);
        listingHeld.Open();

        var withdrawn = await withdraw.WaitAsync(Limit);
        var accepted = await accept.WaitAsync(Limit);
        await using var context = CreateContext();
        var left = await context.Set<Transaction>().AsNoTracking().SingleAsync();
        var history = Assert.Single(await context.Set<TransactionHistory>().AsNoTracking().ToListAsync());
        Assert.Equal(left.Status, history.NewStatus);
        if (snapshot)
        {
            Assert.Equal((0, CancelTransactionStatus.Cancelled), (retries.Count, withdrawn.Status));
            Assert.Equal(nameof(AcceptTransactionStatus.InvalidStateTransition), accepted);
            Assert.Equal(TransactionStatus.CANCELLED_SELLER, left.Status);
            return;
        }

        Assert.Equal((1, "TRANSACTION_CHANGED_CONCURRENTLY"), (retries.Count, withdrawn.ErrorCode));
        Assert.Equal(CancelTransactionStatus.InvalidStateTransition, withdrawn.Status);
        Assert.Equal("done", accepted);
        Assert.Equal((TransactionStatus.ACCEPTED, _buyer.Id, null), (left.Status, left.BuyerId, left.CancelledAt));
        Assert.Null((await context.Set<User>().AsNoTracking().SingleAsync(u => u.Id == _seller.Id)).SuccessfulTransactionRate);
    }

    /// <summary>
    /// T228 (S4-5) — the opening is a deadlock victim, and before it runs again the invited
    /// buyer closes their account. The message saved with the transaction names nobody, as the
    /// transaction does.
    /// </summary>
    [Fact]
    public async Task An_Invited_Buyer_Who_Closes_Between_Two_Attempts_Is_Not_Named_In_The_Message()
    {
        await using var other = CreateContext();
        await using var held = await other.Database.BeginTransactionAsync();
        await other.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY HIGH");
        var publishing = new Gate();
        _outbox.OnPublish = publishing.PassAsync;
        _outbox.StagesRows = true;
        var trade = TradeAsync(Side.SellerOpens, listing: null, invite: _buyer.SteamId);
        await publishing.ReachedAsync(trade);
        await other.Database.ExecuteSqlRawAsync("DECLARE @n int; SELECT @n = COUNT(*) FROM Transactions WITH (TABLOCKX, HOLDLOCK)");
        publishing.Open();
        await AssertWaitsAsync(trade);

        // The seller's row ends the opening; the buyer's is then free to be closed in the same step.
        await other.Set<User>().Where(u => u.Id == _seller.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.SteamDisplayName, "renamed")).WaitAsync(Limit);
        await other.Set<User>().Where(u => u.Id == _buyer.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.IsDeactivated, true)).WaitAsync(Limit);
        await held.CommitAsync();

        Assert.Equal("done", await trade.WaitAsync(Limit));
        await using var context = CreateContext();
        Assert.Null((await context.Set<Transaction>().AsNoTracking().SingleAsync()).BuyerId);
        var saved = Assert.Single(await context.OutboxMessages.AsNoTracking().ToListAsync());
        Assert.Null(JsonSerializer.Deserialize<TransactionCreatedEvent>(saved.Payload)!.BuyerId);
    }

    /// <summary>The seller's own cancel, stopped after the listing is written and before the reputation is.</summary>
    /// <param name="listing">The listing.</param>
    /// <param name="listingHeld">Where it stops.</param>
    /// <param name="sanctioned">Given: the non-delivery evaluator is the real one, and the new beginnings are counted here.</param>
    private Task<CancelTransactionOutcome> WithdrawAsync(Guid listing, Gate listingHeld, RetryCounter? sanctioned = null)
        => Task.Run(async () =>
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString);
            if (sanctioned is not null) options.AddInterceptors(sanctioned);
            await using var context = new AppDbContext(options.Options);
            var nonDelivery = sanctioned is null
                ? Mock.Of<INonDeliveryAbuseEvaluator>()
                : new NonDeliveryAbuseEvaluator(
                    context, new NonDeliveryAbuseThresholdsProvider(context), Flags(), Mock.Of<ITransactionFraudFlagWriter>(),
                    Mock.Of<IUserSuspensionWriter>(), _clock, NullLogger<NonDeliveryAbuseEvaluator>.Instance);
            var reputation = new Mock<IReputationAggregator>();
            reputation.Setup(r => r.RecomputeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns(async (Guid user, CancellationToken ct) =>
                {
                    await listingHeld.PassAsync();
                    // If there is a deadlock, this side is the one that is ended.
                    await context.Database.ExecuteSqlRawAsync("SET DEADLOCK_PRIORITY LOW", ct);
                    return await new ReputationAggregator(context).RecomputeAsync(user, ct);
                });
            return await new TransactionCancellationService(
                context, new RecordingOutbox(), Mock.Of<ITimeoutSchedulingService>(), reputation.Object,
                Mock.Of<IUserCancelCooldownEvaluator>(), nonDelivery,
                new NoOpPostCancelMonitorStarter(), _clock)
                .CancelAsync(_seller.Id, listing, new CancelTransactionRequest("Fiyatı değiştireceğim"), CancellationToken.None);
        });

    // ------------------------ the two sides ------------------------

    private User Account(Side side) => side == Side.SellerOpens ? _seller : _buyer;

    private Task<string> TradeAsync(
        Side side, Guid? listing, Gate? atSteam = null, Gate? beforeCommit = null, string? invite = null, Action? onSteam = null)
        => Task.Run(async () =>
        {
            async Task Steam()
            {
                onSteam?.Invoke();
                if (atSteam is not null) await atSteam.PassAsync();
            }

            await using var context = ContextStoppingAt(beforeCommit);
            _outbox.Staging = context;
            if (side == Side.BuyerAccepts)
            {
                var hold = new Mock<ITradeHoldChecker>();
                hold.Setup(h => h.CheckAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .Returns(async () =>
                    {
                        await Steam();
                        return new TradeHoldResult(true, true, null);
                    });
                var accepted = await new TransactionAcceptanceService(
                    context, new WalletAddressValidator(), new NoMatchWalletSanctionsCheck(), Flags(), new TradeUrlParser(),
                    hold.Object, new FakeSteamTradeEligibilityChecker(), _outbox, TestNetworkAvailability.TronOnly(),
                    new RecordingPaymentAddressAllocator(), new StubNetworkFeeQuotes(), _clock)
                    .AcceptAsync(_buyer.Id, listing!.Value, new AcceptTransactionRequest(BuyerWallet, TradeUrl(_buyer)), CancellationToken.None);
                return accepted.Status switch
                {
                    AcceptTransactionStatus.Accepted => "done",
                    AcceptTransactionStatus.BuyerNotFound => "refused",
                    var other => other.ToString(),
                };
            }

            _inventory.OnItemRead = Steam;
            var limits = new TransactionLimitsProvider(context);
            var created = await new TransactionCreationService(
                context,
                new TransactionEligibilityService(context, limits, Flags(), new FakeSteamTradeEligibilityChecker(), _clock),
                limits, _inventory, new FraudPreCheckService(context, Mock.Of<IMarketPriceProvider>()),
                Mock.Of<ITransactionFraudFlagWriter>(), new WalletAddressValidator(), new NoMatchWalletSanctionsCheck(),
                new InvitationCodeGenerator(), _outbox, new NullSteamInventoryCacheInvalidator(),
                TestNetworkAvailability.TronOnly(), NullLogger<TransactionCreationService>.Instance, _clock)
                .CreateAsync(_seller.Id, new CreateTransactionRequest(
                    AssetId, StablecoinType.USDT, "100.00", 24,
                    invite is null ? BuyerIdentificationMethod.OPEN_LINK : BuyerIdentificationMethod.STEAM_ID, invite),
                    CancellationToken.None);
            return created.Status switch
            {
                CreateTransactionStatus.Created => "done",
                CreateTransactionStatus.SellerNotFound => "refused",
                var other => other.ToString(),
            };
        });

    private Task<string> CloseAsync(Side side, Closing closing, Gate? afterFirstLook = null, Gate? beforeCommit = null)
        => Task.Run(async () =>
        {
            await using var context = ContextStoppingAt(beforeCommit);
            var service = new AccountLifecycleService(
                context,
                new StoppingChecker(new UserActiveTransactionChecker(context), afterFirstLook),
                Mock.Of<INotificationAccountAnonymizer>(), Mock.Of<IAuthAccountAnonymizer>(), Mock.Of<IVisitAccountAnonymizer>(), _clock);
            if (closing == Closing.Delete)
            {
                return await service.DeleteAsync(Account(side).Id, "SİL", CancellationToken.None) switch
                {
                    AccountDeleteOutcome.Success => "closed",
                    AccountDeleteOutcome.HasActiveTransactions => "has active transactions",
                    var other => other.ToString()!,
                };
            }

            return await service.DeactivateAsync(Account(side).Id, CancellationToken.None) switch
            {
                AccountDeactivateOutcome.Success => "closed",
                AccountDeactivateOutcome.HasActiveTransactions => "has active transactions",
                var other => other.ToString()!,
            };
        });

    private static IAccountFlagChecker Flags() => Mock.Of<IAccountFlagChecker>();

    private static string TradeUrl(User user) =>
        $"https://steamcommunity.com/tradeoffer/new/?partner={ulong.Parse(user.SteamId) - SteamId64ToId32Offset}&token=AbCdEfGh";

    /// <summary>An open-link listing of the seller for the buyer to accept; none when the seller opens.</summary>
    private async Task<Guid?> SeedListingAsync(Side side)
    {
        if (side == Side.SellerOpens) return null;
        var now = _clock.GetUtcNow().UtcDateTime;
        var listing = new Transaction
        {
            Id = Guid.NewGuid(),
            Status = TransactionStatus.CREATED,
            SellerId = _seller.Id,
            BuyerIdentificationMethod = BuyerIdentificationMethod.OPEN_LINK,
            InviteToken = "T227-invite",
            ItemAssetId = AssetId,
            ItemClassId = "abc-class",
            ItemName = "AK-47 | Redline",
            StablecoinType = StablecoinType.USDT,
            Price = 100m,
            CommissionRate = 0.02m,
            CommissionAmount = 2m,
            TotalAmount = 102m,
            NetworkOptions =
            [
                new TransactionNetworkOption
                {
                    Id = Guid.NewGuid(), Network = BlockchainNetwork.TRON, SellerPayoutAddress = SellerWallet, CreatedAt = now,
                },
            ],
            PaymentTimeoutMinutes = 1440,
            AcceptDeadline = now.AddHours(1),
        };
        await using var context = CreateContext();
        context.Set<Transaction>().Add(listing);
        await context.SaveChangesAsync();
        return listing.Id;
    }

    // ------------------------ what is left ------------------------

    private async Task<int> ActiveAsync(Side side)
    {
        await using var context = CreateContext();
        var id = Account(side).Id;
        return await context.Set<Transaction>().CountAsync(t =>
            (side == Side.SellerOpens ? t.SellerId == id : t.BuyerId == id)
            && !TransactionStatusSets.Terminal.Contains(t.Status));
    }

    private async Task AssertNothingLeftWithAClosedAccountAsync(Side side)
    {
        Assert.Equal(0, await ActiveAsync(side));
        await using var context = CreateContext();
        // The listing nobody accepted is untouched; the one nobody opened left nothing behind.
        Assert.Equal(
            side == Side.BuyerAccepts ? [TransactionStatus.CREATED] : [],
            await context.Set<Transaction>().Select(t => t.Status).ToListAsync());
        Assert.Equal(0, await context.Set<TransactionHistory>().CountAsync());
    }

    private async Task<bool> IsClosedAsync(Side side, Closing closing)
    {
        await using var context = CreateContext();
        var user = await context.Set<User>().IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == Account(side).Id);
        return closing == Closing.Delete ? user.IsDeleted : user.IsDeactivated;
    }

    // ------------------------ stopping points ------------------------

    /// <summary>Waits until SQL Server itself reports a blocked request, so "it waits" is not a guess about speed.</summary>
    private async Task AssertWaitsAsync(Task task)
    {
        await using var context = CreateContext();
        var until = DateTime.UtcNow + Limit;
        while (DateTime.UtcNow < until)
        {
            Assert.False(task.IsCompleted, "finished without waiting for the other side");
            var waiting = await context.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sys.dm_tran_locks WHERE request_status IN ('WAIT', 'CONVERT') AND resource_database_id = DB_ID()")
                .SingleAsync();
            if (waiting > 0) return;
            await Task.Delay(50);
        }

        Assert.Fail("neither finished nor waited");
    }

    private async Task SetSnapshotReadsAsync(bool on)
    {
        await using var context = CreateContext();
        await context.Database.ExecuteSqlRawAsync(on
            ? "DECLARE @sql nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(DB_NAME()) + N' SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE'; EXEC (@sql)"
            : "DECLARE @sql nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(DB_NAME()) + N' SET READ_COMMITTED_SNAPSHOT OFF WITH ROLLBACK IMMEDIATE'; EXEC (@sql)");
    }

    private AppDbContext ContextStoppingAt(Gate? beforeCommit)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(_onlyConnection ?? ConnectionString);
        if (beforeCommit is not null) options.AddInterceptors(new StopBeforeCommit(beforeCommit));
        return new AppDbContext(options.Options);
    }

    private sealed class Gate
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _open.TrySetResult();

        public Task PassAsync()
        {
            _reached.TrySetResult();
            return _open.Task.WaitAsync(Limit);
        }

        public async Task ReachedAsync(Task runner)
        {
            var first = await Task.WhenAny(_reached.Task, runner).WaitAsync(Limit);
            if (first == runner) await runner;
            Assert.True(_reached.Task.IsCompleted, "finished without passing the stopping point");
        }
    }

    private sealed class StopBeforeCommit(Gate gate) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            await gate.PassAsync();
            return result;
        }
    }

    /// <summary>
    /// How often a cancellation began again: a query outside a database transaction after one
    /// was started. Only a deadlock victim does that.
    /// </summary>
    private sealed class RetryCounter : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private bool _due;

        public int Count { get; private set; }

        public ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            _due = true;
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (_due && command.Transaction is null)
            {
                _due = false;
                Count++;
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class StoppingChecker(IUserActiveTransactionChecker inner, Gate? afterFirstLook) : IUserActiveTransactionChecker
    {
        private bool _looked;

        public async Task<bool> HasActiveTransactionsAsync(Guid userId, CancellationToken cancellationToken)
        {
            var active = await inner.HasActiveTransactionsAsync(userId, cancellationToken);
            if (_looked || afterFirstLook is null) return active;
            _looked = true;
            await afterFirstLook.PassAsync();
            return active;
        }
    }

    private sealed class RecordingOutbox : IOutboxService
    {
        public List<IDomainEvent> Published { get; } = [];
        public Func<Task>? OnPublish { get; set; }

        /// <summary>Also adds the row to <see cref="Staging"/>, as the real outbox does.</summary>
        public bool StagesRows { get; set; }
        public AppDbContext? Staging { get; set; }

        public Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(domainEvent);
            if (StagesRows)
            {
                Staging!.OutboxMessages.Add(new OutboxMessage
                {
                    Id = domainEvent.EventId,
                    EventType = domainEvent.GetType().FullName!,
                    Payload = JsonSerializer.Serialize(domainEvent, domainEvent.GetType()),
                    CreatedAt = DateTime.UtcNow,
                });
            }

            return OnPublish?.Invoke() ?? Task.CompletedTask;
        }
    }
}
