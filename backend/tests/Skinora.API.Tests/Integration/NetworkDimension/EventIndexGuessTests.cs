using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Shared.Enums;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T220 (⚠ PARA, 08 §3.4) — TRON servisinin index tahmini bellekle birlikte
/// kaybolunca da bir transfer tek satırdır, aynı işlemdeki iki gerçek transfer
/// iki satırdır. Bildirimler <c>sidecar-blockchain/contracts/webhook-sequences</c>
/// altındadır: servis testi onları gerçek izleyicilerle üretir, bu sınıf aynı
/// dosyaları migration uygulanmış SQL Server'da işler.
/// </summary>
public class EventIndexGuessTests : PaymentOutcomeScenario
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private const string OtherBuyer = "TUoHaVjx7n5xz8LwPRDckgFrDWhMhuSuJM";
    private const string Detected = "payment-detected";
    private const string Late = "late-payment-detected";
    private const string WrongToken = "wrong-token";
    private const string Spam = "spam-token";

    // IncomingTransferRecorder ile aynı değerler: alarm adı kurulum rehberinde yazılıdır.
    private const string UnresolvedAlarmKind = "incoming-transfer-index-unresolved";
    private const int FirstParkedIndex = 1_000_000_000;

    private readonly RecordingAlarms _alarms = new();

    // ---------------- yeniden üretim ----------------

    [Theory]
    [InlineData("service-restart")]
    [InlineData("cancel-handover")]
    [InlineData("lost-answer")]
    [InlineData("two-equal-transfers")]
    [InlineData("two-equal-transfers-guessed")]
    public async Task The_Services_Reports_Leave_One_Row_Per_Transfer(string name)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var sequence = Load(name);

        foreach (var report in sequence["reports"]!.AsArray())
            await ReplayAsync(deposit, report!);

        Assert.Equal((int)sequence["expectedRows"]!, (await RowsAsync(deposit)).Count);
    }

    // ---------------- ikinci iade yok (kriter 8) ----------------

    /// <summary>
    /// Ödeme tahminle yazıldı, kesinleşti ve kabul edildi. Servis yeniden
    /// başlayınca gerçek index gelir: satır düzelir, ikinci ödeme (ve onun
    /// fazla ödeme iadesi) doğmaz. İşaretsiz satır, T220'den önce yazılmış
    /// satırın ta kendisidir: satırda tahmin olduğunu söyleyen bir alan yoktur.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_Accepted_Guess_Is_Corrected_And_Never_Refunded_As_A_Second_Payment(bool guessWasMarked)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, guessWasMarked ? Guess : Unmarked);
        Assert.Equal(BlockchainWebhookResult.Applied, await ConfirmIndexAsync(deposit, tx, 0));
        var before = Assert.Single(await RowsAsync(deposit));

        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, Detected, tx, 2, Real(2)));
        Assert.Equal(BlockchainWebhookResult.Idempotent, await ConfirmIndexAsync(deposit, tx, 2));
        await ScanAsync();

        var row = Assert.Single(await RowsAsync(deposit));
        Assert.Equal((before.Id, 2), (row.Id, row.EventIndex));
        Assert.Equal(PaymentOutcome.ACCEPTED, row.PaymentOutcome);
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
        Assert.Empty(_alarms.Kinds);
    }

    /// <summary>İptalden önce tahminle görülen ödeme, iptalden sonra gerçek indexle gelir: tek geç ödeme iadesi.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Guess_Before_The_Cancellation_Is_Refunded_Once_As_A_Late_Payment(bool guessWasMarked)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, guessWasMarked ? Guess : Unmarked);
        await CancelByAdminAsync(deposit.TransactionId);

        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, Late, tx, 2, Real(2)));
        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, Late, tx, 2, Real(2)));

        var row = Assert.Single(await RowsAsync(deposit));
        Assert.Equal((2, BlockchainTransactionStatus.CONFIRMED), (row.EventIndex, row.Status));
        var refund = Assert.Single(await RefundsAsync(deposit.TransactionId));
        Assert.Equal((BlockchainTransactionType.LATE_PAYMENT_REFUND, row.Id), (refund.Type, refund.RefundSourcePaymentId));
    }

    [Fact]
    public async Task A_Guessed_Wrong_Token_Is_Refunded_Once()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, WrongToken, tx, 0, Guess));
        var fees = Fees.Calls;

        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, WrongToken, tx, 3, Real(3)));

        Assert.Equal(3, Assert.Single(await RowsAsync(deposit)).EventIndex);
        Assert.Equal(BlockchainTransactionType.WRONG_TOKEN_REFUND, Assert.Single(await RefundsAsync(deposit.TransactionId)).Type);
        Assert.Equal(fees, Fees.Calls); // kayıtlı transfer için ücret sorulmaz
    }

    /// <summary>
    /// T220'den önce iki kez yazılmış transfer: hangisinin fazla olduğu ancak
    /// zincirdeki sayıdan bellidir. İkisi de durur, para alarmı çalar.
    /// </summary>
    [Fact]
    public async Task A_Transfer_Already_Written_Twice_Stays_Visible_And_Raises_The_Alarm()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, Unmarked);
        await ReportAsync(deposit, Detected, tx, 2, Unmarked);
        _alarms.Kinds.Clear();

        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, Detected, tx, 2, Real(2)));

        Assert.Equal(2, (await RowsAsync(deposit)).Count);
        Assert.Equal([UnresolvedAlarmKind], _alarms.Kinds);
    }

    /// <summary>
    /// Zincirde bu tutarda tek transfer var ve satırı var: göndereni ne
    /// yazarsa yazsın tahmin satırı odur, ikinci satır (ve iade) doğmaz.
    /// </summary>
    [Fact]
    public async Task The_Only_Transfer_On_Chain_Is_The_Guessed_Row_Whatever_Its_Sender()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, Guess, from: OtherBuyer);

        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, Detected, tx, 2, Real(2)));

        Assert.Equal(2, Assert.Single(await RowsAsync(deposit)).EventIndex);
        Assert.Empty(_alarms.Kinds);
    }

    /// <summary>
    /// Zincirdeki kadar satır var ama ikisinin de yeri tahmin: her bildirim,
    /// göndereni kendisininki olan satırı taşır. Bildirimler bu hâli kendi
    /// başına üretmez (bir işlemde en çok bir eş tahmin olur); kurulum elle.
    /// </summary>
    [Theory]
    [InlineData(TronAddress, OtherBuyer)]
    [InlineData(OtherBuyer, TronAddress)]
    public async Task Of_Two_Guessed_Rows_The_One_With_The_Reports_Sender_Is_Moved(string atZero, string parked)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, Unmarked, from: atZero);
        await ReportAsync(deposit, Detected, tx, FirstParkedIndex, Unmarked, from: parked);

        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, Detected, tx, 2, Real(2, 5)));

        var rows = await RowsAsync(deposit);
        Assert.Equal(2, rows.Count);
        Assert.Equal(TronAddress, Assert.Single(rows, r => r.EventIndex == 2).FromAddress);
    }

    // ---------------- iki gerçek transfer iki satır (kriter 7) ----------------

    /// <summary>
    /// Aynı token, tutar ve gönderenli iki transfer (2 ve 5). İlki tahminle
    /// yazıldı; bellek nerede kaybolursa kaybolsun, bildirimler hangi sırayla
    /// gelirse gelsin iki satır, 2 ve 5.
    /// </summary>
    [Theory]
    [InlineData("G 2 5")]
    [InlineData("G 5 2")]
    [InlineData("G 5 2 5")]
    [InlineData("G 2 2 5 5")]
    [InlineData("G G 5 5 2")]
    [InlineData("2 5")]
    [InlineData("5 2 2 5")]
    public async Task Two_Equal_Transfers_Stay_Two_Rows_In_Any_Order(string order)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);

        foreach (var step in order.Split(' '))
            await ReportAsync(deposit, Detected, tx, step == "G" ? 0 : int.Parse(step), step == "G" ? Guess : Real(2, 5));

        Assert.Equal([2, 5], (await RowsAsync(deposit)).Select(r => r.EventIndex!.Value).Order());
        Assert.Empty(_alarms.Kinds);
    }

    /// <summary>
    /// Servis ilk transferi (2) tahminle bildirdiğini bilir ve onu bir daha
    /// bildirmez; yalnız ikincisini (5) bildirir. O bildirim ilkinin satırına
    /// yazılsaydı ikinci ödeme servis yeniden başlayana kadar görünmezdi.
    /// </summary>
    [Fact]
    public async Task The_Second_Equal_Transfer_Gets_A_Row_While_The_First_Is_Still_A_Guess()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, Guess);

        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, Detected, tx, 5, Real(2, 5)));

        Assert.Equal([0, 5], (await RowsAsync(deposit)).Select(r => r.EventIndex!.Value).Order());
    }

    /// <summary>Gönderenleri farklı, tutarı aynı iki transfer: her satır kendi göndereninde kalır.</summary>
    [Fact]
    public async Task Two_Equal_Amounts_From_Two_Senders_Keep_Their_Senders()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, Guess, from: OtherBuyer); // gerçekte 5

        await ReportAsync(deposit, Detected, tx, 2, Real(2, 5));
        await ReportAsync(deposit, Detected, tx, 5, Real(2, 5), from: OtherBuyer);

        Assert.Equal(
            [(2, TronAddress), (5, OtherBuyer)],
            (await RowsAsync(deposit)).Select(r => (r.EventIndex!.Value, r.FromAddress)).Order());
    }

    /// <summary>Tutarı farklı iki transfer: tahmin yalnız kendi tutarının indexine taşınır.</summary>
    [Fact]
    public async Task A_Guess_Is_Never_Taken_For_A_Transfer_Of_Another_Amount()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, Guess, amount: 20m);

        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, Detected, tx, 1, Real(1), amount: 31m));
        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, Detected, tx, 4, Real(4), amount: 20m));

        Assert.Equal([(1, 31m), (4, 20m)], (await RowsAsync(deposit)).Select(r => (r.EventIndex!.Value, r.Amount)).Order());
    }

    // ---------------- şüphede kayıt düşmez ----------------

    /// <summary>
    /// Transfer gerçek indexiyle kayıtlıyken servis yeniden başladı ve düğüm
    /// geride: tahmin aynı transfer de olabilir ikinci bir transfer de. Satır
    /// yazılmaz, "yok" da denmez: servis tekrar bildirir.
    /// </summary>
    [Fact]
    public async Task A_Guess_That_May_Be_A_Recorded_Transfer_Is_Held_Not_Dropped()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 2, Real(2, 5));

        Assert.Equal(BlockchainWebhookResult.Deferred, await ReportAsync(deposit, Detected, tx, 0, Guess));
        Assert.Single(await RowsAsync(deposit));
        Assert.Equal([UnresolvedAlarmKind], _alarms.Kinds);

        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, Detected, tx, 5, Real(2, 5)));
        Assert.Equal(2, (await RowsAsync(deposit)).Count);
    }

    /// <summary>Sıfırıncı yer başka bir transferin: tahmin onun yerine yazılamaz ama düşmez de.</summary>
    [Theory]
    [InlineData(Detected)]
    [InlineData(Late)]
    [InlineData(WrongToken)]
    [InlineData(Spam)]
    public async Task A_Guess_That_Finds_Index_Zero_Taken_Is_Held(string path)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, Real(0), amount: 7m);

        Assert.Equal(BlockchainWebhookResult.Deferred, await ReportAsync(deposit, path, tx, 0, Guess));

        Assert.Equal(7m, Assert.Single(await RowsAsync(deposit)).Amount);
        Assert.Empty(await RefundsAsync(deposit.TransactionId));
        Assert.Equal(path == Spam ? 0 : 1, _alarms.Kinds.Count); // çöp token para alarmı çalmaz
    }

    /// <summary>
    /// Gerçek indexi 0 olan transfer, yerinde başka bir transferin tahminini
    /// bulur: tahmin kenara çekilir, ikisi de kayıtlıdır, ikisi de kesinleşir;
    /// sonra tahmin gerçek yerine taşınır.
    /// </summary>
    [Fact]
    public async Task A_Real_Index_Zero_Moves_Another_Transfers_Guess_Aside()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, Detected, tx, 0, Guess, amount: 20m);

        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, Detected, tx, 0, Real(0), amount: 31m));
        var parked = (await RowsAsync(deposit)).Single(r => r.Amount == 20m);
        Assert.Equal(FirstParkedIndex, parked.EventIndex);

        // Servis tahmini "0" diye bilir: tek kesinleşme bildirimi ikisini de kapsar.
        await ConfirmIndexAsync(deposit, tx, 0);
        Assert.All(await RowsAsync(deposit), r =>
        {
            Assert.Equal((BlockchainTransactionStatus.CONFIRMED, 20), (r.Status, r.ConfirmationCount));
            Assert.NotNull(r.PaymentOutcome);
        });

        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, Detected, tx, 3, Real(3), amount: 20m));
        Assert.Equal([(0, 31m), (3, 20m)], (await RowsAsync(deposit)).Select(r => (r.EventIndex!.Value, r.Amount)).Order());
    }

    /// <summary>Tek işlem iki ayrı alıcının depozitine öder: tahminler birbirinin yerine geçmez.</summary>
    [Fact]
    public async Task One_Transaction_Paying_Two_Deposits_Keeps_Both()
    {
        var first = await SeedAwaitingPaymentAsync();
        var second = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(first, Detected, tx, 0, Guess); // gerçekte 1

        Assert.Equal(BlockchainWebhookResult.Deferred, await ReportAsync(second, Detected, tx, 0, Guess));
        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(second, Detected, tx, 0, Real(0)));
        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(first, Detected, tx, 1, Real(1)));

        Assert.Equal(1, Assert.Single(await RowsAsync(first)).EventIndex);
        Assert.Equal(0, Assert.Single(await RowsAsync(second)).EventIndex);
    }

    // ---------------- çöp token ----------------

    /// <summary>Kontratı her seferinde başka ondalık söyleyen çöp token satır çoğaltmaz, alarm çalmaz.</summary>
    [Fact]
    public async Task A_Junk_Token_That_Changes_Its_Decimals_Adds_No_Rows()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        foreach (var amount in new[] { 1_000m, 10m, 0.0000004m })
            await ReportAsync(deposit, Spam, tx, 0, Real(0), amount);

        Assert.Equal(1_000m, Assert.Single(await RowsAsync(deposit)).Amount);
        Assert.Empty(_alarms.Kinds);
    }

    // ---------------- kurulum sırası ve öteki ağ ----------------

    /// <summary>Eski servis + yeni backend: bugünkü davranış, artı alarm. Tek transferde alarm yok.</summary>
    [Fact]
    public async Task An_Older_Service_Is_Recorded_By_Index_Alone_And_A_Possible_Double_Raises_The_Alarm()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, Detected, tx, 0, Unmarked));
        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, Detected, tx, 0, Unmarked));
        Assert.Empty(_alarms.Kinds);

        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, Detected, tx, 2, Unmarked));

        Assert.Equal(2, (await RowsAsync(deposit)).Count);
        Assert.Equal([UnresolvedAlarmKind], _alarms.Kinds);
    }

    /// <summary>Ethereum'un index'i logun kendisinden gelir; alanlar orada bir şey değiştirmez.</summary>
    [Fact]
    public async Task Ethereum_Is_Recorded_By_Index_Alone()
    {
        var deposit = await SeedAwaitingPaymentAsync(BlockchainNetwork.ETHEREUM);
        var tx = Hash(BlockchainNetwork.ETHEREUM);

        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, Detected, tx, 0, Guess));
        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, Detected, tx, 2, Real(2)));
        Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, Detected, tx, 2, Unmarked));

        Assert.Equal([0, 2], (await RowsAsync(deposit)).Select(r => r.EventIndex!.Value));
        Assert.Empty(_alarms.Kinds);
    }

    // ---------------- yarış ----------------

    /// <summary>
    /// Kilitsiz ön bakış "ayırt edilemiyor" dedi, iade satırı hazırlanmadı;
    /// kilide gelene kadar öteki transferin tahmini yerine taşındı ve karar
    /// "yeni satır" oldu. Yazılacak bir şey hazır değildir: "yazıldı" denmez,
    /// servis tekrar bildirir ve transfer o zaman iadesiyle yazılır.
    /// </summary>
    [Fact]
    public async Task A_Report_Prepared_As_Not_New_Is_Never_Answered_As_Recorded()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var tx = Hash(BlockchainNetwork.TRON);
        await ReportAsync(deposit, WrongToken, tx, 0, Guess, amount: 20m); // gerçekte 3

        var between = BlockchainWebhookResult.Deferred;
        await using var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(ConnectionString)
            .AddInterceptors(new BeforeDepositLock(async () =>
                between = await ReportAsync(deposit, WrongToken, tx, 3, Real(3), amount: 20m)))
            .Options);
        var result = await ReportAsync(deposit, WrongToken, tx, 0, Guess, amount: 31m, context: ctx);

        Assert.Equal(BlockchainWebhookResult.Idempotent, between); // öteki bildirim gerçekten araya girdi
        Assert.Equal(BlockchainWebhookResult.Deferred, result);
        Assert.Equal((3, 20m), Assert.Single((await RowsAsync(deposit)).Select(r => (r.EventIndex!.Value, r.Amount))));

        Assert.Equal(BlockchainWebhookResult.Applied, await ReportAsync(deposit, WrongToken, tx, 1, Real(1), amount: 31m));
        Assert.Equal([(1, 31m), (3, 20m)], (await RowsAsync(deposit)).Select(r => (r.EventIndex!.Value, r.Amount)).Order());
        Assert.Equal(2, (await RefundsAsync(deposit.TransactionId)).Count);
    }

    /// <summary>Tahmin ve gerçek bildirim aynı anda, 40 kez: tek satır.</summary>
    [Theory]
    [InlineData(Detected)]
    [InlineData(WrongToken)]
    public async Task A_Guess_And_The_Real_Index_At_The_Same_Moment_Leave_One_Row(string path)
    {
        for (var round = 0; round < 40; round++)
        {
            var deposit = await SeedAwaitingPaymentAsync();
            var tx = Hash(BlockchainNetwork.TRON);

            var results = await TogetherAsync(
                () => ReportAsync(deposit, path, tx, 0, Guess),
                () => ReportAsync(deposit, path, tx, 2, Real(2)));

            // Gerçek bildirim önce yazıldıysa tahmin bekletilir; servis onu gerçek indexle tekrar bildirir.
            Assert.Contains(BlockchainWebhookResult.Applied, results);
            Assert.Equal(BlockchainWebhookResult.Idempotent, await ReportAsync(deposit, path, tx, 2, Real(2)));
            Assert.Equal(2, Assert.Single(await RowsAsync(deposit)).EventIndex);
            Assert.Equal(path == WrongToken ? 1 : 0, (await RefundsAsync(deposit.TransactionId)).Count);
        }
    }

    /// <summary>İki eş transferin ikisi de, tahminle birlikte, aynı anda bildirilir: iki satır.</summary>
    [Fact]
    public async Task Two_Equal_Transfers_At_The_Same_Moment_Leave_Two_Rows()
    {
        for (var round = 0; round < 25; round++)
        {
            var deposit = await SeedAwaitingPaymentAsync();
            var tx = Hash(BlockchainNetwork.TRON);
            await ReportAsync(deposit, Detected, tx, 0, Guess);

            await TogetherAsync(
                () => ReportAsync(deposit, Detected, tx, 2, Real(2, 5)),
                () => ReportAsync(deposit, Detected, tx, 5, Real(2, 5)),
                () => ReportAsync(deposit, Detected, tx, 2, Real(2, 5)));

            Assert.Equal([2, 5], (await RowsAsync(deposit)).Select(r => r.EventIndex!.Value).Order());
        }
    }

    // ---------------- yardımcılar ----------------

    private static JsonObject Guess => new() { ["eventIndexGuessed"] = true };

    private static JsonObject Unmarked => [];

    /// <summary>Gerçek index ve işlemdeki bütün eş transferlerin yerleri; tutar gönderimde yazılır.</summary>
    private static JsonObject Real(params int[] indexes) => new()
    {
        ["transactionTransfers"] = new JsonArray(
            [.. indexes.Select(i => (JsonNode)new JsonObject { ["eventIndex"] = i })]),
    };

    private async Task<BlockchainWebhookResult> ReportAsync(
        PaymentAddress deposit, string path, string txHash, int index, JsonObject evidence,
        decimal amount = Expected, string from = TronAddress, AppDbContext? context = null)
    {
        var wire = amount.ToString("0.000000#", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var transfer in evidence["transactionTransfers"]?.AsArray() ?? []) transfer!["amount"] = wire;
        var data = new JsonObject
        {
            ["paymentAddressId"] = deposit.Id,
            ["transactionId"] = deposit.TransactionId,
            ["txHash"] = txHash,
            ["eventIndex"] = index,
            ["fromAddress"] = from,
            ["toAddress"] = deposit.Address,
            ["tokenSymbol"] = "USDT",
            ["actualTokenSymbol"] = "USDC",
            ["actualContractAddress"] = path == Spam
                ? "TSpamToken1234567890123456789012345"
                : Contracts.ResolveContractAddress(deposit.Network, StablecoinType.USDC),
            ["amount"] = wire,
            ["blockTimestampMs"] = Start.ToUnixTimeMilliseconds(),
            ["monitorState"] = nameof(MonitoringStatus.POST_CANCEL_24H),
        };
        foreach (var (name, value) in evidence.ToList()) data[name] = value?.DeepClone();
        return await SendAsync(deposit, path, data, context);
    }

    private async Task<BlockchainWebhookResult> ConfirmIndexAsync(PaymentAddress deposit, string txHash, int index)
    {
        await using var ctx = CreateContext();
        return await AlarmedWebhooks(ctx).HandlePaymentConfirmedAsync(
            Envelope(deposit, new PaymentConfirmedData
            {
                PaymentAddressId = deposit.Id,
                TransactionId = deposit.TransactionId,
                TxHash = txHash,
                EventIndex = index,
                BlockNumber = 100,
                ConfirmationCount = 20,
            }), "t220", CancellationToken.None);
    }

    private static async Task<BlockchainWebhookResult[]> TogetherAsync(params Func<Task<BlockchainWebhookResult>>[] reports)
    {
        using var start = new Barrier(reports.Length);
        return await Task.WhenAll(reports.Select(report => Task.Run(async () =>
        {
            start.SignalAndWait();
            return await report();
        })));
    }

    private BlockchainWebhookHandler AlarmedWebhooks(AppDbContext ctx) =>
        new(ctx, Validation(ctx), Clock, NullLogger<BlockchainWebhookHandler>.Instance, _alarms);

    private sealed class RecordingAlarms : IAdminMoneyAlarmObserver
    {
        public List<string> Kinds { get; } = [];

        public void Raised(string kind)
        {
            lock (Kinds) Kinds.Add(kind);
        }
    }

    /// <summary>Bildirim depozitin kilidini almadan hemen önce, bir kez, verilen adımı koşar.</summary>
    private sealed class BeforeDepositLock(Func<Task> once) : DbCommandInterceptor
    {
        private Func<Task>? _once = once;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE", StringComparison.Ordinal)
                && command.CommandText.Contains("[PaymentAddresses]", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _once, null) is { } step)
            {
                await step();
            }
            return result;
        }
    }

    private static JsonNode Load(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml"))) dir = dir.Parent;
        return JsonNode.Parse(File.ReadAllText(Path.Combine(
            dir!.FullName, "sidecar-blockchain", "contracts", "webhook-sequences", $"{name}.json")))!;
    }

    /// <summary>Dosyadaki bildirimi bu testin adresine çevirip denetleyicinin bağladığı gibi bağlar.</summary>
    private async Task<BlockchainWebhookResult> ReplayAsync(PaymentAddress deposit, JsonNode report)
    {
        var data = report["data"]!.DeepClone().AsObject();
        data["paymentAddressId"] = deposit.Id;
        data["transactionId"] = deposit.TransactionId;
        data["toAddress"] = deposit.Address;
        return await SendAsync(deposit, (string)report["path"]!, data);
    }

    private async Task<BlockchainWebhookResult> SendAsync(
        PaymentAddress deposit, string path, JsonObject data, AppDbContext? context = null)
    {
        await using var own = context is null ? CreateContext() : null;
        var handler = AlarmedWebhooks(context ?? own!);
        var result = path switch
        {
            "payment-detected" => await handler.HandlePaymentDetectedAsync(
                Envelope(deposit, Bind<PaymentDetectedData>(data)), "t220", CancellationToken.None),
            "late-payment-detected" => await handler.HandleLatePaymentDetectedAsync(
                Envelope(deposit, Bind<LatePaymentDetectedData>(data)), "t220", CancellationToken.None),
            WrongToken => await handler.HandleWrongTokenIncomingAsync(
                Envelope(deposit, Bind<WrongTokenIncomingData>(data)), "t220", CancellationToken.None),
            Spam => await handler.HandleSpamTokenIncomingAsync(
                Envelope(deposit, Bind<SpamTokenIncomingData>(data)), "t220", CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(path), path, null),
        };
        Clock.Advance(TimeSpan.FromSeconds(1));
        return result;
    }

    private static T Bind<T>(JsonObject data) => data.Deserialize<T>(WebJson)!;

    private async Task<IReadOnlyList<BlockchainTransaction>> RowsAsync(PaymentAddress deposit)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().AsNoTracking()
            .Where(b => b.PaymentAddressId == deposit.Id)
            .OrderBy(b => b.CreatedAt)
            .ToListAsync();
    }
}
