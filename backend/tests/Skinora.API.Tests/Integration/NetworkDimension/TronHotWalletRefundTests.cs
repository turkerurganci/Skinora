using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.API.Outbox;
using Skinora.API.Services;
using Skinora.API.Tests.Common;
using Skinora.Disputes.Application.Admin;
using Skinora.Disputes.Application.Disputes;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Application.Admin;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Xunit.Abstractions;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T220 (⚠ PARA, 08 §3.3) — TRON'da depoziti süpürülmüş bir işlemin alıcı
/// iadesi sıcak cüzdandan çıkar. Gerçek itiraz, yönetici kararı, iade ve
/// gönderim servisleri; migration uygulanmış SQL Server.
/// </summary>
public class TronHotWalletRefundTests(ITestOutputHelper output) : SanctionedDestinationScenario
{
    private const BlockchainNetwork Tron = BlockchainNetwork.TRON;

    // ---------------- yeniden üretim ----------------

    [Fact]
    public async Task A_Buyer_Ruling_After_The_Sweep_Refunds_From_The_Hot_Wallet()
    {
        var tx = await SeedDeliveredAsync(Tron);

        var refund = await RuledRefundAsync(tx);
        await DispatchAsync();

        var sent = Assert.Single(Chain.Sent);
        Assert.Equal(refund.Id, sent.BlockchainTransactionId);
        Assert.True(sent.FromHotWallet, $"The refund was sent from {sent.DepositAddress}, a deposit the sweep emptied.");
        Assert.Equal(TronHot, (await ReloadRowAsync(refund.Id)).FromAddress);
    }

    // ---------------- süpürmenin durumuna göre kaynak ----------------

    /// <summary>
    /// Süpürme bitene kadar iade bekler: gönderilmez, deneme hakkı harcanmaz,
    /// imzacıya verildi damgası konmaz. Sonra süpürme nasıl bittiyse oradan çıkar.
    /// </summary>
    [Theory]
    [InlineData(BlockchainTransactionStatus.PENDING, false, BlockchainTransactionStatus.CONFIRMED)] // kuyrukta
    [InlineData(BlockchainTransactionStatus.DETECTED, true, BlockchainTransactionStatus.CONFIRMED)] // yayınlandı, kesin değil
    [InlineData(BlockchainTransactionStatus.DETECTED, true, BlockchainTransactionStatus.FAILED)]    // zincirde geri döndü
    [InlineData(BlockchainTransactionStatus.PENDING, false, BlockchainTransactionStatus.FAILED)]    // cevapsız denemelerle bitti
    public async Task A_Ruling_While_The_Sweep_Is_In_Flight_Waits_Then_Follows_The_Money(
        BlockchainTransactionStatus inFlight, bool broadcast, BlockchainTransactionStatus settled)
    {
        var tx = await SeedDeliveredAsync(Tron);
        // Süpürme satırı gönderim işine düşmesin: burada yalnız iade ölçülür.
        await SetSweepAsync(tx, inFlight, broadcast, nextAttemptAt: Start.UtcDateTime.AddDays(1));
        var refund = await RuledRefundAsync(tx);

        for (var tick = 0; tick < 6; tick++)
        {
            await DispatchAsync();
            Clock.Advance(TimeSpan.FromMinutes(2));
        }

        Assert.Empty(Chain.Sent);
        var waiting = await ReloadRowAsync(refund.Id);
        Assert.Equal(BlockchainTransactionStatus.PENDING, waiting.Status);
        Assert.Equal(0, waiting.RetryCount);
        Assert.Null(waiting.DispatchStartedAt);
        Assert.StartsWith("SWEEP_IN_FLIGHT", waiting.ErrorMessage);

        await SetSweepAsync(tx, settled, broadcast);
        await DispatchAsync();
        await DispatchAsync();

        var sent = Assert.Single(Chain.Sent);
        Assert.Equal(settled == BlockchainTransactionStatus.CONFIRMED, sent.FromHotWallet);
        Assert.Equal(refund.Amount, sent.Amount);
        var after = await ReloadRowAsync(refund.Id);
        Assert.Equal(BlockchainTransactionStatus.DETECTED, after.Status);
        Assert.Equal(sent.FromHotWallet ? TronHot : await DepositAsync(tx), after.FromAddress);
    }

    /// <summary>
    /// Süpürme FAILED ama aslında gitmiş: depozit boş, imzacı hiçbir şey
    /// imzalamaz. İade alarmla durur; sıcak cüzdan tahminle ödemez.
    /// </summary>
    [Fact]
    public async Task A_Failed_Sweep_That_Did_Leave_Never_Makes_The_Hot_Wallet_Pay_On_A_Guess()
    {
        var tx = await SeedDeliveredAsync(Tron);
        await SetSweepAsync(tx, BlockchainTransactionStatus.FAILED, broadcast: false);
        var refund = await RuledRefundAsync(tx);
        Chain.Answer = _ => new(TransferBroadcastStatus.TransientFailure, null,
            "DEPOSIT_TRANSFER_WOULD_REVERT", "the deposit holds nothing");

        await DispatchAsync();
        Clock.Advance(TimeSpan.FromMinutes(2));
        await DispatchAsync();
        Clock.Advance(TimeSpan.FromMinutes(2));
        await DispatchWithAlarmsAsync(new RecordingAlarms()); // deneme hakkı bitti
        await DispatchAsync();

        Assert.Equal(3, Chain.Sent.Count);
        Assert.All(Chain.Sent, s => Assert.False(s.FromHotWallet));
        var row = await ReloadRowAsync(refund.Id);
        Assert.Equal(BlockchainTransactionStatus.FAILED, row.Status);
        Assert.Null(row.DispatchStartedAt); // hiçbir şey imzalanmadı: §S.6 ile yeniden açılabilir
        Assert.Equal(1, await FailureAlarmsAsync());
    }

    /// <summary>
    /// Süpürmesi hiç kesinleşmeyen (zincirin düşürdüğü) işlemde iade sessizce
    /// bekleyemez: bir saat sonra para alarmı.
    /// </summary>
    [Fact]
    public async Task A_Refund_That_Waits_An_Hour_For_Its_Sweep_Raises_The_Money_Alarm()
    {
        var tx = await SeedDeliveredAsync(Tron);
        await SetSweepAsync(tx, BlockchainTransactionStatus.DETECTED, broadcast: true);
        var refund = await RuledRefundAsync(tx);
        // CreatedAt gerçek saatle damgalanır; sahne Clock ile ilerler.
        await using (var ctx = CreateContext())
        {
            await ctx.Set<BlockchainTransaction>().Where(b => b.Id == refund.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(b => b.CreatedAt, Clock.GetUtcNow().UtcDateTime));
        }
        var alarms = new RecordingAlarms();

        await DispatchWithAlarmsAsync(alarms);
        Clock.Advance(TimeSpan.FromMinutes(58));
        await DispatchWithAlarmsAsync(alarms);
        Assert.Empty(alarms.Kinds);

        Clock.Advance(TimeSpan.FromMinutes(3));
        await DispatchWithAlarmsAsync(alarms);
        Assert.Equal([OutgoingTransferDispatchJob.SweepWaitAlarmKind], alarms.Kinds);
        Assert.Empty(Chain.Sent);
    }

    // ---------------- yalnız alıcı iadesi, tutar aynı ----------------

    /// <summary>Fazla, eksik, geç ödeme ve yanlış token süpürülmez: hâlâ depozittedir.</summary>
    [Theory]
    [InlineData(BlockchainTransactionType.EXCESS_REFUND)]
    [InlineData(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND)]
    [InlineData(BlockchainTransactionType.LATE_PAYMENT_REFUND)]
    [InlineData(BlockchainTransactionType.WRONG_TOKEN_REFUND)]
    public async Task Every_Other_Refund_Stays_On_The_Deposit_After_The_Sweep(BlockchainTransactionType type)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedPinnedAsync(Tron, TransactionStatus.CANCELLED_ADMIN);
        await SeedRowAsync(tx, type);

        await DispatchAsync();

        var sent = Assert.Single(Chain.Sent);
        Assert.False(sent.FromHotWallet);
        Assert.Equal(await DepositAsync(tx), sent.DepositAddress);
    }

    /// <summary>Alıcının aldığı tutar ve kesinti, paranın nereden çıktığına bağlı değildir.</summary>
    [Fact]
    public async Task The_Refund_Amount_And_Deduction_Do_Not_Depend_On_The_Source()
    {
        var fromHot = await RuledRefundAsync(await SeedDeliveredAsync(Tron));
        var unswept = await SeedDeliveredAsync(Tron);
        await SetSweepAsync(unswept, BlockchainTransactionStatus.FAILED, broadcast: true);
        var fromDeposit = await RuledRefundAsync(unswept);

        await DispatchAsync();

        Assert.Equal((fromDeposit.Amount, fromDeposit.GasFee), (fromHot.Amount, fromHot.GasFee));
        Assert.Equal(fromHot.Amount, Chain.Sent.Single(s => s.FromHotWallet).Amount);
        Assert.Equal(fromDeposit.Amount, Chain.Sent.Single(s => !s.FromHotWallet).Amount);
    }

    // ---------------- sonucu bilinmeyen gönderim (T172t) ve günlük çıkış sınırı ----------------

    [Theory]
    [InlineData("TRANSPORT_FAILURE")]
    [InlineData("TRANSFER_BROADCAST_REJECTED")]
    [InlineData("INTERNAL_ERROR")]
    public async Task An_Unknown_Outcome_Is_Never_Sent_Again(string code)
    {
        var tx = await SeedDeliveredAsync(Tron);
        var refund = await RuledRefundAsync(tx);
        Chain.Answer = _ => new(TransferBroadcastStatus.TransientFailure, null, code, "no answer");

        for (var tick = 0; tick < 4; tick++)
        {
            await DispatchAsync();
            Clock.Advance(TimeSpan.FromMinutes(5));
        }

        Assert.True(Assert.Single(Chain.Sent).FromHotWallet);
        var row = await ReloadRowAsync(refund.Id);
        Assert.Equal(BlockchainTransactionStatus.FAILED, row.Status);
        Assert.NotNull(row.DispatchStartedAt);
        Assert.Equal(TronHot, row.FromAddress);
        Assert.Equal(1, await FailureAlarmsAsync());
    }

    /// <summary>Servis günlük çıkış sınırında reddederse para çıkmaz, satır alarmla durur, "gitmiş olabilir" sayılmaz.</summary>
    [Theory]
    [InlineData("DAILY_OUTFLOW_LIMIT_EXCEEDED")]
    [InlineData("TRANSFER_AMOUNT_ABOVE_LIMIT")]
    public async Task A_Refund_Above_The_Signers_Limit_Stops_With_An_Alarm_And_Is_Not_Marked_As_Sent(string code)
    {
        var tx = await SeedDeliveredAsync(Tron);
        var refund = await RuledRefundAsync(tx);
        Chain.Answer = _ => new(TransferBroadcastStatus.InvalidRequest, null, code, "above the limit");

        await DispatchAsync();
        await DispatchAsync();

        Assert.True(Assert.Single(Chain.Sent).FromHotWallet);
        var row = await ReloadRowAsync(refund.Id);
        Assert.Equal(BlockchainTransactionStatus.FAILED, row.Status);
        Assert.Null(row.DispatchStartedAt);
        Assert.Null(row.TxHash);
        Assert.Equal(1, await FailureAlarmsAsync());
    }

    /// <summary>Depozit iadelerinin 24 saatlik sınırı bu iadeyi saymaz; onu servisin çıkış sınırı sayar.</summary>
    [Fact]
    public async Task The_Deposit_Refund_Limit_Does_Not_Count_It()
    {
        var tx = await SeedDeliveredAsync(Tron);
        var refund = await RuledRefundAsync(tx);

        await DispatchAsync();

        Assert.True(Assert.Single(Chain.Sent).FromHotWallet);
        Assert.Null((await ReloadRowAsync(refund.Id)).DepositRefundCountedAt);
    }

    // ---------------- onay, bekletme, yaptırım, durdurma anahtarı ----------------

    [Fact]
    public async Task It_Needs_The_Admins_Approval()
    {
        var refund = await RuledRefundAsync(await SeedDeliveredAsync(Tron), approve: false);

        await DispatchAsync();
        Assert.Empty(Chain.Sent);
        await AssertUntouchedAsync(refund);

        Assert.Null((await ApproveAsync(refund.Id)).Error);
        await DispatchAsync();
        Assert.True(Assert.Single(Chain.Sent).FromHotWallet);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("sanction")]
    public async Task The_Stop_Switch_And_The_Sanctions_List_Hold_It(string stop)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedPinnedAsync(Tron, TransactionStatus.CANCELLED_ADMIN);
        var refund = await SeedRefundAsync(tx);
        var listing = Guid.Empty;
        if (stop == "pause") await SetSettingAsync(OutboundDispatchPause.PausedKey, "true");
        else listing = await ListAddressAsync(Tron, refund.ToAddress);

        await DispatchAsync();
        await DispatchAsync();
        Assert.Empty(Chain.Sent);
        await AssertUntouchedAsync(refund);

        if (stop == "pause") await SetSettingAsync(OutboundDispatchPause.PausedKey, "false");
        else await UnlistAddressAsync(listing);
        await DispatchAsync();
        Assert.True(Assert.Single(Chain.Sent).FromHotWallet);
    }

    [Fact]
    public async Task A_Hold_Keeps_It()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(Tron);
        var refund = await SeedRefundAsync(tx);
        Assert.Equal(ApplyEmergencyHoldStatus.Applied, (await HoldAsync(tx)).Status);

        await DispatchAsync();

        Assert.Empty(Chain.Sent);
        await AssertUntouchedAsync(refund);
        await ReleaseHoldAsync(tx);
        await DispatchAsync();
        Assert.True(Assert.Single(Chain.Sent).FromHotWallet);
    }

    // ---------------- ödeme ile iade, iki iade, iade ile süpürme ----------------

    /// <summary>Ödemesi giden (ya da gitmiş olabilecek) işlemin iadesi sıcak cüzdandan da çıkmaz.</summary>
    [Theory]
    [InlineData(TransferBroadcastStatus.Success)]
    [InlineData(TransferBroadcastStatus.TransientFailure)]
    public async Task After_A_Payout_That_Left_Or_May_Have_Left_The_Refund_Does_Not_Go(TransferBroadcastStatus payoutAnswer)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(Tron);
        var payout = await SeedPayoutAsync(tx);
        if (payoutAnswer != TransferBroadcastStatus.Success)
            Chain.Answer = _ => new(payoutAnswer, null, "TRANSPORT_FAILURE", "no answer");
        await DispatchAsync();
        Chain.Answer = null;

        await SeedRefundAsync(tx);
        await DispatchAsync();
        await DispatchAsync();

        Assert.Equal(payout.Id, Assert.Single(Chain.Sent).BlockchainTransactionId);
    }

    /// <summary>
    /// Ödeme gönderimi ile alıcı lehine karar aynı anda, 25 kez, süpürmesi bitmiş
    /// işlemde: sıcak cüzdandan ya ödeme çıkar ya iade, ikisi birden asla.
    /// </summary>
    [Fact]
    public async Task Payout_And_Hot_Wallet_Refund_At_The_Same_Moment_Only_One_Leaves()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        int paid = 0, refunded = 0;
        for (var round = 0; round < 25; round++)
        {
            var tx = await SeedDeliveredAsync(Tron);
            await SeedPayoutAsync(tx);
            using var start = new Barrier(2);
            var send = Task.Run(async () =>
            {
                start.SignalAndWait();
                await Task.Delay((round * 7) % 30);
                await DispatchAsync();
            });
            var ruling = Task.Run(async () =>
            {
                start.SignalAndWait();
                await using var ctx = CreateContext();
                var opened = await Disputes(ctx).OpenAsync(Buyer.Id, tx.Id,
                    new OpenDisputeRequest(DisputeType.WRONG_ITEM), CancellationToken.None);
                if (opened.ErrorCode is null) await RuleAsync(opened.Body!.Id, DisputeResolutionOutcome.BUYER_FAVOR);
            });
            await Task.WhenAll(send, ruling);
            if ((await ReloadAsync(tx)).Status == TransactionStatus.REFUNDED) await RunRefundConsumerAsync(tx);
            await Task.WhenAll(DispatchAsync(), DispatchAsync());

            var ids = await RowIdsAsync(tx);
            var left = Chain.Sent.Where(s => ids.Contains(s.BlockchainTransactionId)).ToList();
            Assert.True(left.Count == 1, $"round {round}: {left.Count} transfers left the hot wallet");
            if (left[0].Type == BlockchainTransactionType.SELLER_PAYOUT) paid++;
            else
            {
                Assert.True(left[0].FromHotWallet);
                refunded++;
            }
        }
        output.WriteLine($"payouts {paid}, refunds {refunded}");
    }

    /// <summary>Karar olayı iki kez, gönderim işi üç kopya: tek satır, tek transfer.</summary>
    [Fact]
    public async Task Two_Deliveries_Of_The_Ruling_And_Three_Dispatchers_Send_One_Refund()
    {
        for (var round = 0; round < 15; round++)
        {
            var before = Chain.Sent.Count;
            var tx = await SeedDeliveredAsync(Tron);
            var refund = await RuledRefundAsync(tx, approve: false);
            await RunRefundConsumerAsync(tx); // ikinci teslim
            Assert.Null((await ApproveAsync(refund.Id)).Error);

            await Task.WhenAll(DispatchAsync(), DispatchAsync(), DispatchAsync());

            Assert.Equal(before + 1, Chain.Sent.Count);
            Assert.True(Chain.Sent[^1].FromHotWallet);
        }
    }

    /// <summary>
    /// Süpürmenin kesinleşmesi iade gönderimiyle aynı anda yazılıyor. İade ya
    /// süpürmeyi bitmemiş görür ve bekler ya da bitmiş görür ve sıcak cüzdandan
    /// tek kez gider. Depozit hiç denenmez.
    /// </summary>
    [Fact]
    public async Task The_Sweep_Settling_While_The_Refund_Is_Sent_Never_Uses_The_Deposit()
    {
        for (var round = 0; round < 15; round++)
        {
            var before = Chain.Sent.Count;
            var tx = await SeedDeliveredAsync(Tron);
            await SetSweepAsync(tx, BlockchainTransactionStatus.DETECTED, broadcast: true);
            await RuledRefundAsync(tx);
            using var start = new Barrier(2);
            await Task.WhenAll(
                Task.Run(async () =>
                {
                    start.SignalAndWait();
                    await DispatchAsync();
                }),
                Task.Run(async () =>
                {
                    start.SignalAndWait();
                    await Task.Delay(round % 6);
                    await SetSweepAsync(tx, BlockchainTransactionStatus.CONFIRMED, broadcast: true);
                }));
            Clock.Advance(TimeSpan.FromMinutes(2));
            await DispatchAsync();
            await DispatchAsync();

            Assert.Equal(before + 1, Chain.Sent.Count);
            Assert.True(Chain.Sent[^1].FromHotWallet);
        }
    }

    // ---------------- yardımcılar ----------------

    /// <summary>İtiraz, alıcı lehine karar, iade satırı ve yönetici onayı.</summary>
    private async Task<BlockchainTransaction> RuledRefundAsync(Transaction tx, bool approve = true)
    {
        var disputeId = await OpenDisputeAsync(tx);
        Assert.Equal(AdminResolveDisputeStatus.Resolved,
            (await RuleAsync(disputeId, DisputeResolutionOutcome.BUYER_FAVOR)).Status);
        await RunRefundConsumerAsync(tx);
        var refund = (await FindRowAsync(tx, BlockchainTransactionType.BUYER_REFUND))!;
        if (approve) Assert.Null((await ApproveAsync(refund.Id)).Error);
        return refund;
    }

    private async Task SetSweepAsync(
        Transaction tx, BlockchainTransactionStatus status, bool broadcast, DateTime? nextAttemptAt = null)
    {
        await using var ctx = CreateContext();
        var sweep = await ctx.Set<BlockchainTransaction>()
            .SingleAsync(b => b.TransactionId == tx.Id && b.Type == BlockchainTransactionType.SWEEP);
        var confirmed = status == BlockchainTransactionStatus.CONFIRMED;
        sweep.Status = status;
        sweep.TxHash = broadcast || confirmed ? sweep.TxHash ?? Hash(Tron) : null;
        sweep.BlockNumber = confirmed ? 2 : null;
        sweep.ConfirmationCount = confirmed ? 20 : 0;
        sweep.ConfirmedAt = confirmed ? Start.UtcDateTime : null;
        sweep.NextAttemptAt = nextAttemptAt;
        await ctx.SaveChangesAsync();
    }

    private async Task<string> DepositAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<PaymentAddress>().Where(p => p.TransactionId == tx.Id).Select(p => p.Address).SingleAsync();
    }

    private async Task<List<Guid>> RowIdsAsync(Transaction tx)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().Where(b => b.TransactionId == tx.Id).Select(b => b.Id).ToListAsync();
    }

    private async Task<int> FailureAlarmsAsync()
    {
        await using var ctx = CreateContext();
        return await ctx.Set<OutboxMessage>().CountAsync(m => m.EventType.Contains(nameof(TransferDispatchFailedEvent)));
    }

    private async Task DispatchWithAlarmsAsync(IAdminMoneyAlarmObserver alarms)
    {
        await using var ctx = CreateContext();
        await new OutgoingTransferDispatchJob(
                ctx,
                new ActiveDisputeReader(ctx),
                new FakeBlockchainServiceRegistry().With(Tron, transfers: Chain),
                AlwaysHealthyBlockchainNetworks.Instance,
                new NoRetryPolicy(),
                new OutboxService(ctx),
                Contracts,
                new BlockchainNetworkSettingsProvider(ctx),
                NullOutboundQueueObserver.Instance,
                Wallets,
                NullDepositRefundLimitObserver.Instance,
                NullOutboundDispatchPauseObserver.Instance,
                Clock,
                NullLogger<OutgoingTransferDispatchJob>.Instance,
                alarms)
            .ExecuteAsync();
    }

    private sealed class NoRetryPolicy : ITransferRetryPolicy
    {
        public Task<int> GetMaxAttemptsAsync(CancellationToken cancellationToken) => Task.FromResult(1);

        public Task<TimeSpan?> GetRetryDelayAsync(int retryCount, CancellationToken cancellationToken) =>
            Task.FromResult<TimeSpan?>(null);
    }

    private sealed class RecordingAlarms : IAdminMoneyAlarmObserver
    {
        public List<string> Kinds { get; } = [];

        public void Raised(string kind) => Kinds.Add(kind);
    }
}
