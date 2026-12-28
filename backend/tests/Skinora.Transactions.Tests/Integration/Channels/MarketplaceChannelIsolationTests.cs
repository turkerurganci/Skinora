using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Skinora.Platform.Application.Audit;
using Skinora.Platform.Application.UserSuspension;
using Skinora.Platform.Infrastructure.Persistence;
using Skinora.Shared.Enums;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Reputation;
using Skinora.Transactions.Application.Timeouts;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Transactions.Tests.Helpers;
using Skinora.Transactions.Tests.Integration.Lifecycle;
using Skinora.Transactions.Tests.Integration.Timeouts;
using Skinora.Users.Application.Profiles;
using Skinora.Users.Application.Reputation;
using Skinora.Users.Domain.Entities;
using Skinora.Users.Infrastructure.Persistence;

namespace Skinora.Transactions.Tests.Integration.Channels;

/// <summary>
/// T181 (⚠ PARA) — 05 §12.2 satır 4–8: kişinin <c>MARKETPLACE</c> işlemi P2P
/// sayısını, yasağını ve S05 listesini değiştirmez. Her sınıf iki kanalla
/// koşulur: P2P satırı sayılır, pazar yeri satırı sayılmaz — aynı satır, yalnız
/// kanalı farklı. Puan, başarı oranı, teslim etmeme yaptırımı ve aynı çift
/// kuralı ise iki kanalı birlikte sayar (02 §24.1).
/// </summary>
public class MarketplaceChannelIsolationTests : IntegrationTestBase
{
    static MarketplaceChannelIsolationTests()
    {
        UsersModuleDbRegistration.RegisterUsersModule();
        TransactionsModuleDbRegistration.RegisterTransactionsModule();
        PlatformModuleDbRegistration.RegisterPlatformModule();
    }

    private static readonly CancelCooldownThresholds Cooldown = new(LimitCount: 1, WindowHours: 24, CooldownHours: 12);

    // Kayıt zamanlarını AppDbContext gerçek saatle damgalar; saat ona yakın tutulur.
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private User _seller = null!;
    private User _buyer = null!;

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    protected override async Task SeedAsync(AppDbContext context)
    {
        _seller = NewUser("76561198000001811", "Seller");
        _buyer = NewUser("76561198000001812", "Buyer");
        context.Set<User>().AddRange(_seller, _buyer);
        await context.SaveChangesAsync();
    }

    // ---------------- satır 4: eşzamanlı işlem ve yeni hesap sınırı ----------------

    [Theory]
    [InlineData(TransactionChannel.P2P, 1, false)]
    [InlineData(TransactionChannel.MARKETPLACE, 0, true)]
    public async Task Row4_Concurrent_Limit_Counts_P2P_Only(TransactionChannel channel, int expected, bool eligible)
    {
        await Context.ConfigureSettingAsync(TransactionLimitsProvider.MaxConcurrentKey, "1");
        await Context.ConfigureSettingAsync(TransactionLimitsProvider.NewAccountLimitKey, "50");
        await InsertAsync(channel, TransactionStatus.PAYMENT_RECEIVED);

        var dto = await Eligibility().GetAsync(_seller.Id, CancellationToken.None);

        Assert.Equal(expected, dto.ConcurrentLimit.Current);
        Assert.Equal(eligible, dto.Eligible);
    }

    [Theory]
    [InlineData(TransactionChannel.P2P, 1, false)]
    [InlineData(TransactionChannel.MARKETPLACE, 0, true)]
    public async Task Row4_New_Account_Limit_Counts_P2P_Only(TransactionChannel channel, int expected, bool eligible)
    {
        await Context.ConfigureSettingAsync(TransactionLimitsProvider.MaxConcurrentKey, "50");
        await Context.ConfigureSettingAsync(TransactionLimitsProvider.NewAccountLimitKey, "1");
        await Context.ConfigureSettingAsync(TransactionLimitsProvider.NewAccountPeriodKey, "30");
        await InsertAsync(channel, TransactionStatus.COMPLETED);

        var dto = await Eligibility().GetAsync(_seller.Id, CancellationToken.None);

        Assert.True(dto.NewAccountLimit!.IsNewAccount);
        Assert.Equal(expected, dto.NewAccountLimit.Current);
        Assert.Equal(eligible, dto.Eligible);
    }

    // ---------------- satır 5: iptal sınırı ve yasağı ----------------

    [Theory]
    [InlineData(TransactionChannel.P2P, 2, true)]
    [InlineData(TransactionChannel.MARKETPLACE, 1, false)]
    public async Task Row5_Cancel_Count_Is_P2P_Only(TransactionChannel channel, int expected, bool banned)
    {
        await InsertAsync(TransactionChannel.P2P, TransactionStatus.CANCELLED_SELLER);
        await InsertAsync(channel, TransactionStatus.CANCELLED_SELLER);

        var result = await CooldownEvaluator().EvaluateAsync(_seller.Id, CancellationToken.None);
        await Context.SaveChangesAsync();

        Assert.Equal(expected, result.ResponsibleCancelCount);
        Assert.Equal(banned, (await ReloadAsync(_seller)).CooldownExpiresAt is not null);
    }

    /// <summary>Kriter 4 — sınırı zaten aşmış kişinin yasağı, pazar yeri iptaliyle ileri atılmaz.</summary>
    [Theory]
    [InlineData(TransactionChannel.P2P, true)]
    [InlineData(TransactionChannel.MARKETPLACE, false)]
    public async Task Row5_User_Cancel_Moves_The_Ban_Of_A_User_Over_The_Limit_Only_In_P2P(
        TransactionChannel channel, bool moves)
    {
        var ban = await PutOverTheLimitAsync(_buyer, TransactionStatus.CANCELLED_BUYER);
        var transaction = await InsertAsync(channel, TransactionStatus.SELLER_CONFIRMED);

        var outcome = await new TransactionCancellationService(
                Context, new CapturingOutboxService(), Mock.Of<ITimeoutSchedulingService>(),
                new ReputationAggregator(Context), CooldownEvaluator(), Mock.Of<INonDeliveryAbuseEvaluator>(),
                new NoOpPostCancelMonitorStarter(), _clock)
            .CancelAsync(_buyer.Id, transaction.Id, new CancelTransactionRequest("Vazgeçtim, almayacağım."),
                CancellationToken.None);

        Assert.Equal(CancelTransactionStatus.Cancelled, outcome.Status);
        await AssertBanAsync(_buyer, ban, moves);
    }

    [Theory]
    [InlineData(TransactionChannel.P2P, true)]
    [InlineData(TransactionChannel.MARKETPLACE, false)]
    public async Task Row5_Payment_Timeout_Moves_The_Ban_Only_In_P2P(TransactionChannel channel, bool moves)
    {
        var ban = await PutOverTheLimitAsync(_buyer, TransactionStatus.CANCELLED_BUYER);
        var transaction = await InsertAsync(
            channel, TransactionStatus.SELLER_CONFIRMED, t => t.PaymentDeadline = Now.AddMinutes(-1));

        await new TimeoutExecutor(
                Context, _clock, TimeoutTestFixtures.NoOpSideEffects(), TimeoutTestFixtures.NoOpPostCancelMonitor(),
                Refresher(), NullLogger<TimeoutExecutor>.Instance)
            .ExecutePaymentTimeoutAsync(transaction.Id);

        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, await StatusAsync(transaction));
        await AssertBanAsync(_buyer, ban, moves);
    }

    [Theory]
    [InlineData(TransactionChannel.P2P, true)]
    [InlineData(TransactionChannel.MARKETPLACE, false)]
    public async Task Row5_Deadline_Scanner_Moves_The_Ban_Only_In_P2P(TransactionChannel channel, bool moves)
    {
        var ban = await PutOverTheLimitAsync(_seller, TransactionStatus.CANCELLED_SELLER);
        var transaction = await InsertAsync(
            channel, TransactionStatus.ACCEPTED, t => t.SellerConfirmDeadline = Now.AddMinutes(-1));

        await new DeadlineScannerJob(
                Context, new CapturingJobScheduler(), _clock, TimeoutTestFixtures.NoOpSideEffects(),
                TimeoutTestFixtures.NoOpPostCancelMonitor(), Refresher(), TimeoutTestFixtures.NoOpDeliveryRound(),
                TimeoutTestFixtures.NoOpWarnings(), new FakeSteamTradeEligibilityChecker(),
                TimeoutTestFixtures.Options(), NullLogger<DeadlineScannerJob>.Instance)
            .ScanAndRescheduleAsync();

        Assert.Equal(TransactionStatus.CANCELLED_TIMEOUT, await StatusAsync(transaction));
        await AssertBanAsync(_seller, ban, moves);
    }

    // ---------------- satır 6: yüksek hacim ve uyuyan hesap ----------------

    [Theory]
    [InlineData(TransactionChannel.P2P, true)]
    [InlineData(TransactionChannel.MARKETPLACE, false)]
    public async Task Row6_High_Volume_Counts_P2P_Only(TransactionChannel channel, bool flagged)
    {
        await Context.ConfigureSettingAsync(FraudPreCheckService.HighVolumePeriodHoursKey, "24");
        await Context.ConfigureSettingAsync(FraudPreCheckService.HighVolumeCountThresholdKey, "1");
        await Context.ConfigureSettingAsync(FraudPreCheckService.HighVolumeAmountThresholdKey, "100");
        await InsertAsync(channel, TransactionStatus.PAYMENT_RECEIVED);
        await InsertAsync(channel, TransactionStatus.COMPLETED);

        var outcome = await PreCheckAsync();

        Assert.Equal(flagged ? FraudFlagType.HIGH_VOLUME : null, outcome.FlagType);
    }

    [Theory]
    [InlineData(TransactionChannel.P2P, false)]
    [InlineData(TransactionChannel.MARKETPLACE, true)]
    public async Task Row6_A_Marketplace_Sale_Does_Not_Wake_A_Dormant_Account(TransactionChannel channel, bool flagged)
    {
        await Context.ConfigureSettingAsync(FraudPreCheckService.HighVolumeCountThresholdKey, "0");
        await Context.ConfigureSettingAsync(FraudPreCheckService.HighVolumeAmountThresholdKey, "0");
        await Context.ConfigureSettingAsync(FraudPreCheckService.DormantMinAgeDaysKey, "0");
        await Context.ConfigureSettingAsync(FraudPreCheckService.DormantValueThresholdKey, "10");
        await InsertAsync(channel, TransactionStatus.COMPLETED);
        await new ReputationAggregator(Context).RecomputeAsync(_seller.Id, CancellationToken.None);
        await Context.SaveChangesAsync();

        var outcome = await PreCheckAsync();

        Assert.Equal(flagged ? FraudFlagType.ABNORMAL_BEHAVIOR : null, outcome.FlagType);
    }

    // ---------------- satır 7: P2P'nin tamamlanan sayısı ----------------

    [Fact]
    public async Task Row7_P2P_Count_Leaves_Marketplace_Out_While_The_Total_Keeps_Both()
    {
        await InsertAsync(TransactionChannel.P2P, TransactionStatus.COMPLETED);
        await InsertAsync(TransactionChannel.MARKETPLACE, TransactionStatus.COMPLETED);
        await InsertAsync(TransactionChannel.MARKETPLACE, TransactionStatus.COMPLETED);

        foreach (var user in new[] { _seller, _buyer })
        {
            await new ReputationAggregator(Context).RecomputeAsync(user.Id, CancellationToken.None);
            await Context.SaveChangesAsync();

            var persisted = await ReloadAsync(user);
            Assert.Equal((1, 3), (persisted.P2PCompletedTransactionCount, persisted.CompletedTransactionCount));
            // 07 §13.9 — S05'in gösterdiği sayı toplamdan bunu düşer.
            Assert.Equal(2, await new MarketplaceCompletedTransactionCounter(Context)
                .CountAsync(user.Id, CancellationToken.None));
        }
    }

    /// <summary>07 §13.9 — S05 kendi sayısını gösterir; puan iki kanalın toplamından hesaplanır.</summary>
    [Fact]
    public async Task Own_Stats_Show_The_P2P_Count_And_Score_The_Total()
    {
        await InsertAsync(TransactionChannel.P2P, TransactionStatus.COMPLETED);
        await InsertAsync(TransactionChannel.MARKETPLACE, TransactionStatus.COMPLETED);
        await InsertAsync(TransactionChannel.MARKETPLACE, TransactionStatus.PAYMENT_RECEIVED);
        await new ReputationAggregator(Context).RecomputeAsync(_seller.Id, CancellationToken.None);
        await Context.SaveChangesAsync();
        var score = new Mock<IReputationScoreCalculator>();

        var stats = await new UserProfileService(
                Context, _clock, score.Object, new MarketplaceCompletedTransactionCounter(Context))
            .GetOwnStatsAsync(_seller.Id, CancellationToken.None);

        Assert.Equal(1, stats!.CompletedTransactionCount);
        score.Verify(s => s.ComputeAsync(
            2, It.IsAny<decimal?>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()));
    }

    // ---------------- satır 8: S05 listesi ----------------

    [Fact]
    public async Task Row8_The_List_Shows_P2P_Only_On_Every_Tab_For_Both_Parties()
    {
        foreach (var (tab, status) in new[]
        {
            (TransactionListTab.Active, TransactionStatus.PAYMENT_RECEIVED),
            (TransactionListTab.Completed, TransactionStatus.COMPLETED),
            (TransactionListTab.Cancelled, TransactionStatus.CANCELLED_SELLER),
        })
        {
            var p2p = await InsertAsync(TransactionChannel.P2P, status);
            await InsertAsync(TransactionChannel.MARKETPLACE, status);

            foreach (var user in new[] { _seller, _buyer })
            {
                var page = await new TransactionListService(Context, _clock)
                    .ListAsync(user.Id, new TransactionListQuery(tab, Page: 1, PageSize: 20), CancellationToken.None);
                Assert.Equal(p2p.Id, Assert.Single(page.Items).Id);
                Assert.Equal(1, page.TotalCount);
            }
        }
    }

    // ---------------- iki kanalın birlikte sayıldığı yerler (kriter 5) ----------------

    [Fact]
    public async Task Both_Channels_Success_Rate_And_Score_Input()
    {
        // Aynı çift kuralı karışmasın: her satırın alıcısı ayrı.
        await InsertAsync(TransactionChannel.P2P, TransactionStatus.COMPLETED);
        await InsertAsync(TransactionChannel.MARKETPLACE, TransactionStatus.COMPLETED, await NewPairAsync());
        await InsertAsync(TransactionChannel.P2P, TransactionStatus.CANCELLED_SELLER, await NewPairAsync());
        await InsertAsync(TransactionChannel.MARKETPLACE, TransactionStatus.CANCELLED_SELLER, await NewPairAsync());
        await InsertAsync(TransactionChannel.MARKETPLACE, TransactionStatus.CANCELLED_SELLER, await NewPairAsync());

        await new ReputationAggregator(Context).RecomputeAsync(_seller.Id, CancellationToken.None);
        await Context.SaveChangesAsync();

        // 2 başarı / 5 sonuç; yalnız P2P sayılsa 0,5 olurdu.
        var seller = await ReloadAsync(_seller);
        Assert.Equal((2, 0.4m), (seller.CompletedTransactionCount, seller.SuccessfulTransactionRate));
    }

    /// <summary>
    /// Aynı çift, 30 gün içinde, iki ayrı kanal: ikincisi orana girmez. İki sıra
    /// da denenir; tek sırada yalnız bir kanalı sayan kod da 1,0 verirdi.
    /// </summary>
    [Theory]
    [InlineData(TransactionChannel.P2P, TransactionChannel.MARKETPLACE)]
    [InlineData(TransactionChannel.MARKETPLACE, TransactionChannel.P2P)]
    public async Task Both_Channels_Same_Pair_Rule(TransactionChannel first, TransactionChannel second)
    {
        await InsertAsync(first, TransactionStatus.COMPLETED, createdDaysAgo: 20);
        await InsertAsync(second, TransactionStatus.CANCELLED_SELLER, createdDaysAgo: 10);

        var snapshot = await new ReputationAggregator(Context).RecomputeAsync(_seller.Id, CancellationToken.None);

        Assert.Equal(1m, snapshot.SuccessfulTransactionRate);
    }

    [Fact]
    public async Task Both_Channels_Non_Delivery_Sanction()
    {
        await InsertNonDeliveryAsync(TransactionChannel.P2P);
        await InsertNonDeliveryAsync(TransactionChannel.MARKETPLACE);
        var third = await InsertNonDeliveryAsync(TransactionChannel.MARKETPLACE);

        var outcome = await new NonDeliveryAbuseEvaluator(
                Context,
                Mock.Of<INonDeliveryAbuseThresholdsProvider>(p =>
                    p.GetAsync(It.IsAny<CancellationToken>())
                    == Task.FromResult(new NonDeliveryAbuseThresholds(30, 2, 3))),
                Mock.Of<IAccountFlagChecker>(), Mock.Of<ITransactionFraudFlagWriter>(),
                new UserSuspensionWriter(Mock.Of<IAuditLogger>(), Mock.Of<IOutboxService>()),
                _clock, NullLogger<NonDeliveryAbuseEvaluator>.Instance)
            .EvaluateAsync(third.Id, CancellationToken.None);

        Assert.Equal((NonDeliveryAbuseAction.Suspended, 3), (outcome.Action, outcome.EventCount));
    }

    // ---------------- helpers ----------------

    private static User NewUser(string steamId, string name) => new()
    {
        Id = Guid.NewGuid(),
        SteamId = steamId,
        SteamDisplayName = name,
        MobileAuthenticatorVerified = true,
        WalletAddresses =
        {
            UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, TimeoutTestFixtures.ValidWallet),
        },
    };

    private async Task<Action<Transaction>> NewPairAsync()
    {
        var buyer = await TimeoutTestFixtures.AddBuyerAsync(Context);
        return t => t.BuyerId = buyer.Id;
    }

    private TransactionEligibilityService Eligibility() =>
        new(Context, new TransactionLimitsProvider(Context), Mock.Of<IAccountFlagChecker>(),
            new FakeSteamTradeEligibilityChecker(), _clock);

    private CancelCooldownEvaluator CooldownEvaluator() =>
        new(Context,
            Mock.Of<ICancelCooldownThresholdsProvider>(p =>
                p.GetAsync(It.IsAny<CancellationToken>()) == Task.FromResult(Cooldown)),
            _clock);

    private TransactionReputationRefresher Refresher() =>
        new(new ReputationAggregator(Context), CooldownEvaluator(), Mock.Of<INonDeliveryAbuseEvaluator>());

    private Task<FraudPreCheckOutcome> PreCheckAsync() =>
        new FraudPreCheckService(Context, new FakeMarketPriceProvider())
            .EvaluateAsync(_seller.Id, "AK-47 | Redline", StablecoinType.USDT, 500m, Now, CancellationToken.None);

    /// <summary>İki P2P iptali (sınır 1) ve ondan doğan yasak; dönen değer yasağın bitişi.</summary>
    private async Task<DateTime> PutOverTheLimitAsync(User user, TransactionStatus cancelled)
    {
        await InsertAsync(TransactionChannel.P2P, cancelled);
        await InsertAsync(TransactionChannel.P2P, cancelled);
        await CooldownEvaluator().EvaluateAsync(user.Id, CancellationToken.None);
        await Context.SaveChangesAsync();
        var ban = (await ReloadAsync(user)).CooldownExpiresAt;
        Assert.NotNull(ban);
        _clock.Advance(TimeSpan.FromHours(1));
        return ban.Value;
    }

    private async Task AssertBanAsync(User user, DateTime before, bool moves)
    {
        var after = (await ReloadAsync(user)).CooldownExpiresAt;
        Assert.Equal(moves ? before.AddHours(1) : before, after);
    }

    private async Task<User> ReloadAsync(User user) =>
        await Context.Set<User>().AsNoTracking().SingleAsync(u => u.Id == user.Id);

    private async Task<TransactionStatus> StatusAsync(Transaction transaction) =>
        await Context.Set<Transaction>().Where(t => t.Id == transaction.Id).Select(t => t.Status).SingleAsync();

    private async Task<Transaction> InsertNonDeliveryAsync(TransactionChannel channel)
    {
        var transaction = await InsertAsync(channel, TransactionStatus.CANCELLED_SELLER);
        Context.Set<TransactionHistory>().Add(new TransactionHistory
        {
            TransactionId = transaction.Id,
            PreviousStatus = TransactionStatus.PAYMENT_RECEIVED,
            NewStatus = TransactionStatus.CANCELLED_SELLER,
            Trigger = "test",
            ActorType = ActorType.SYSTEM,
            ActorId = Skinora.Shared.Domain.Seed.SeedConstants.SystemUserId,
            CreatedAt = Now,
        });
        await Context.SaveChangesAsync();
        return transaction;
    }

    /// <summary>İki kanalın satırı aynıdır; pazar yerininki yalnız kendi zorunlu alanlarını taşır.</summary>
    private async Task<Transaction> InsertAsync(
        TransactionChannel channel, TransactionStatus status, Action<Transaction>? customise = null, int createdDaysAgo = 0)
    {
        var tx = TimeoutTestFixtures.NewTransaction(
            _seller.Id, status, Now, buyerId: _buyer.Id, buyerRefundAddress: TimeoutTestFixtures.ValidWallet);
        tx.Channel = channel;
        tx.Network = BlockchainNetwork.TRON;
        tx.AcceptedAt = Now.AddHours(-1);
        if (channel == TransactionChannel.MARKETPLACE)
        {
            tx.PaymentGraceEndsAt = Now.AddHours(1);
            tx.DeliveryTimeoutMinutes = 720;
        }
        // Aynı çift kuralı satırları bitiş zamanına göre sıralar; o da geriye alınır.
        var finishedAt = Now.AddDays(-createdDaysAgo);
        if (status == TransactionStatus.COMPLETED)
        {
            tx.CompletedAt = finishedAt;
        }
        if (status is TransactionStatus.CANCELLED_SELLER or TransactionStatus.CANCELLED_BUYER)
        {
            tx.CancelledAt = finishedAt;
            tx.CancelReason = "test iptali";
            tx.CancelledBy = status == TransactionStatus.CANCELLED_SELLER ? CancelledByType.SELLER : CancelledByType.BUYER;
        }
        customise?.Invoke(tx);
        Context.Set<Transaction>().Add(tx);
        await Context.SaveChangesAsync();
        if (createdDaysAgo > 0)
        {
            tx.CreatedAt = DateTime.UtcNow.AddDays(-createdDaysAgo);
            await Context.SaveChangesAsync();
        }
        return tx;
    }
}
