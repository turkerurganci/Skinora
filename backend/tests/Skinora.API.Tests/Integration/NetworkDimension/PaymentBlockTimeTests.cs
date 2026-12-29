using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T181 (⚠ PARA) — ödemenin blok zamanı (05 §12.2 satır 15, §12.7): iki ağın
/// webhook'undan yazılır, zaman olamayacak değer NULL kalır, P2P'nin ödeme
/// kararı ona bakmaz.
/// </summary>
public class PaymentBlockTimeTests : PaymentOutcomeScenario
{
    private static readonly DateTime Block = new(2026, 12, 27, 11, 59, 57, DateTimeKind.Utc);
    private static readonly long BlockMs = new DateTimeOffset(Block).ToUnixTimeMilliseconds();

    // ---------------- yazma (kriter 8) ----------------

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task Every_Incoming_Row_Keeps_The_Reported_Block_Time(BlockchainNetwork network)
    {
        var deposit = await SeedAwaitingPaymentAsync(network);
        var detected = await ReportAsync(deposit, Expected, BlockMs);
        var wrongToken = await ReportWrongTokenAsync(deposit, BlockMs);
        var spam = await ReportSpamAsync(deposit, BlockMs);
        var cancelled = await SeedAwaitingPaymentAsync(network);
        await CancelByAdminAsync(cancelled.TransactionId);
        var late = await ReportLateWithTimeAsync(cancelled, Expected, BlockMs);

        foreach (var hash in new[] { detected, wrongToken, spam, late })
        {
            Assert.Equal(Block, (await RowAsync(hash)).BlockTime);
        }
    }

    [Theory]
    [InlineData("\"blockTimestampMs\": 0")]
    [InlineData("\"blockTimestampMs\": -1")]
    [InlineData("\"blockTimestampMs\": -9223372036854775808")]
    [InlineData("\"blockTimestampMs\": null")]
    [InlineData("\"other\": 1")]
    // Saniye gönderilmiş: Ocak 1970 görünür.
    [InlineData("\"blockTimestampMs\": 1798372797")]
    // DateTime'a sığmayan değer webhook'u düşürmez.
    [InlineData("\"blockTimestampMs\": 9223372036854775807")]
    public async Task A_Value_That_Cannot_Be_A_Block_Time_Leaves_The_Field_Empty_And_The_Payment_Is_Recorded(string field)
    {
        foreach (var network in new[] { BlockchainNetwork.TRON, BlockchainNetwork.ETHEREUM })
        {
            var deposit = await SeedAwaitingPaymentAsync(network);
            var hash = Hash(network);
            var json =
                $$"""
                {"event":"payment.detected","network":"{{network}}","data":{
                 "paymentAddressId":"{{deposit.Id}}","transactionId":"{{deposit.TransactionId}}","txHash":"{{hash}}",
                 "eventIndex":0,"fromAddress":"{{Sender(deposit)}}","toAddress":"{{deposit.Address}}",
                 "tokenSymbol":"USDT","amount":"{{Wire(Expected)}}", {{field}}
                 }
                }
                """;
            await using (var ctx = CreateContext())
            {
                var envelope = JsonSerializer.Deserialize<BlockchainWebhookEnvelope<PaymentDetectedData>>(
                    json, JsonSerializerOptions.Web)!;
                Assert.Equal(BlockchainWebhookResult.Applied,
                    await Webhooks(ctx).HandlePaymentDetectedAsync(envelope, "t181", CancellationToken.None));
            }

            Assert.Null((await RowAsync(hash)).BlockTime);
            await ConfirmAsync(deposit, hash);
            Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
        }

        await using var check = CreateContext();
        Assert.False(await check.Set<BlockchainTransaction>()
            .AnyAsync(b => b.BlockTime < new DateTime(2020, 1, 1)));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(null)]
    public async Task Wrong_Token_Spam_And_Late_Rows_Stay_Empty_Too(long? reported)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var wrongToken = await ReportWrongTokenAsync(deposit, reported);
        var spam = await ReportSpamAsync(deposit, reported);
        await CancelByAdminAsync(deposit.TransactionId);
        var late = await ReportLateWithTimeAsync(deposit, Expected, reported);

        foreach (var hash in new[] { wrongToken, spam, late })
        {
            Assert.Null((await RowAsync(hash)).BlockTime);
        }
    }

    [Fact]
    public async Task A_Late_Report_Fills_An_Empty_Block_Time_And_Never_Replaces_A_Known_One()
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var empty = await ReportAsync(deposit, Expected, null);
        var known = await ReportAsync(deposit, Expected, BlockMs);
        await CancelByAdminAsync(deposit.TransactionId);

        await ReportLateWithTimeAsync(deposit, Expected, BlockMs + 60_000, empty);
        await ReportLateWithTimeAsync(deposit, Expected, BlockMs + 60_000, known);

        Assert.Equal(Block.AddMinutes(1), (await RowAsync(empty)).BlockTime);
        Assert.Equal(Block, (await RowAsync(known)).BlockTime);
    }

    // ---------------- P2P kararı blok zamanına bakmaz (kriter 9) ----------------

    /// <summary>
    /// Aynı sahne, blok zamanı boş, sınırdan önce, sınırdan ve ek süreden sonra
    /// ve ödemelerin sırasını ters çevirecek biçimde dolu: sonuç hep aynıdır.
    /// Beklenen değer sabit yazılıdır, yalnız birbirine eşitlik değil.
    /// </summary>
    [Theory]
    [InlineData("exact", "PAYMENT_RECEIVED|ACCEPTED|")]
    [InlineData("excess", "PAYMENT_RECEIVED|ACCEPTED|EXCESS_REFUND 8.5")]
    [InlineData("excess below threshold", "PAYMENT_RECEIVED|ACCEPTED|")]
    [InlineData("partial", "SELLER_CONFIRMED|REFUND_QUEUED|INCORRECT_AMOUNT_REFUND 19.5")]
    [InlineData("partial below threshold", "SELLER_CONFIRMED|REFUND_BLOCKED|")]
    [InlineData("partial then exact", "PAYMENT_RECEIVED|REFUND_QUEUED,ACCEPTED|INCORRECT_AMOUNT_REFUND 19.5")]
    [InlineData("exact twice", "PAYMENT_RECEIVED|ACCEPTED,REFUND_QUEUED|EXCESS_REFUND 50.5")]
    [InlineData("exact then dust", "PAYMENT_RECEIVED|ACCEPTED,REFUND_BLOCKED|")]
    [InlineData("two in a hold", "PAYMENT_RECEIVED|ACCEPTED,REFUND_QUEUED|EXCESS_REFUND 50.5")]
    [InlineData("confirmed after the deadline", "PAYMENT_RECEIVED|ACCEPTED|")]
    [InlineData("confirmed after the timeout", "CANCELLED_TIMEOUT|REFUND_QUEUED|LATE_PAYMENT_REFUND 50.5")]
    [InlineData("late report", "CANCELLED_ADMIN|REFUND_QUEUED|LATE_PAYMENT_REFUND 50.5")]
    [InlineData("late report below threshold", "CANCELLED_ADMIN|REFUND_BLOCKED|")]
    [InlineData("accepted then cancelled", "CANCELLED_ADMIN|ACCEPTED|BUYER_REFUND 50.5")]
    public async Task P2P_Decision_Is_The_Same_Whatever_The_Block_Time(string scene, string expected)
    {
        var deadline = new DateTimeOffset(Start.UtcDateTime.AddHours(1), TimeSpan.Zero);
        var variants = new (string Name, Func<int, long?> TimeOf)[]
        {
            ("boş", _ => null),
            ("sınırdan önce", i => deadline.AddMinutes(-30 + i).ToUnixTimeMilliseconds()),
            ("sınırdan sonra", i => deadline.AddDays(2).AddMinutes(i).ToUnixTimeMilliseconds()),
            ("sırası ters", i => deadline.AddMinutes(-10 * (i + 1)).ToUnixTimeMilliseconds()),
            ("yalnız ilki dolu", i => i == 0 ? BlockMs : null),
        };
        foreach (var (name, timeOf) in variants)
        {
            var result = await PlayAsync(scene, timeOf);
            Assert.True(expected == result, $"{name}: beklenen {expected}, çıkan {result}");
        }
    }

    private async Task<string> PlayAsync(string scene, Func<int, long?> timeOf)
    {
        var deposit = await SeedAwaitingPaymentAsync(
            customise: t => t.PaymentDeadline = Clock.GetUtcNow().UtcDateTime.AddHours(1));
        var id = deposit.TransactionId;
        var hashes = new List<string>();

        async Task Detect(decimal amount) => hashes.Add(await ReportAsync(deposit, amount, timeOf(hashes.Count)));
        async Task Pay(decimal amount)
        {
            await Detect(amount);
            await ConfirmAsync(deposit, hashes[^1]);
        }
        async Task Late(decimal amount) =>
            hashes.Add(await ReportLateWithTimeAsync(deposit, amount, timeOf(hashes.Count)));

        switch (scene)
        {
            case "exact": await Pay(Expected); break;
            case "excess": await Pay(60m); break;
            case "excess below threshold": await Pay(Expected + BelowThreshold); break;
            case "partial": await Pay(20m); break;
            case "partial below threshold": await Pay(BelowThreshold); break;
            case "partial then exact": await Pay(20m); await Pay(Expected); break;
            case "exact twice": await Pay(Expected); await Pay(Expected); break;
            case "exact then dust": await Pay(Expected); await Pay(BelowThreshold); break;
            case "two in a hold":
                await HoldAsync(id);
                await Pay(Expected);
                await Pay(Expected);
                await ReleaseAsync(id);
                break;
            case "confirmed after the deadline":
                await Detect(Expected);
                Clock.Advance(TimeSpan.FromHours(3));
                await ConfirmAsync(deposit, hashes[0]);
                break;
            case "confirmed after the timeout":
                await Detect(Expected);
                Clock.Advance(TimeSpan.FromHours(3));
                await RunPaymentTimeoutAsync(id);
                await ConfirmAsync(deposit, hashes[0]);
                break;
            case "late report": await CancelByAdminAsync(id); await Late(Expected); break;
            case "late report below threshold": await CancelByAdminAsync(id); await Late(BelowThreshold); break;
            case "accepted then cancelled":
                await Pay(Expected);
                await CancelByAdminAsync(id);
                await DeliverRefundRequestsAsync(id);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scene), scene, null);
        }
        await ScanAsync();

        var outcomes = new List<string>();
        for (var i = 0; i < hashes.Count; i++)
        {
            var row = await RowAsync(hashes[i]);
            // Alan gerçekten yazıldı; yoksa eşitlik hiçbir şey göstermezdi.
            Assert.Equal(timeOf(i), row.BlockTime is { } t ? new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeMilliseconds() : null);
            // Kriter 10 — pazar yerinin iki alanı P2P satırında hep boş (05 §12.7).
            Assert.Null(row.RefundEvaluatedAt);
            Assert.Null(row.PaymentTimingDecision);
            outcomes.Add(row.PaymentOutcome?.ToString() ?? "-");
        }
        var refunds = (await RefundsAsync(id)).Select(r =>
            $"{r.Type} {r.Amount.ToString("0.######", CultureInfo.InvariantCulture)}");
        return $"{(await TransactionAsync(id)).Status}|{string.Join(",", outcomes)}|{string.Join(",", refunds)}";
    }

    // ---------------- satır 29: iadenin kanalı ----------------

    /// <summary>Kabul edilmiş ödeme satırı yoksa P2P iade eder, pazar yeri siparişi iade açmaz.</summary>
    [Theory]
    [InlineData(TransactionChannel.P2P, 1)]
    [InlineData(TransactionChannel.MARKETPLACE, 0)]
    public async Task The_Refund_Consumer_Reads_The_Channel(TransactionChannel channel, int refunds)
    {
        var deposit = await SeedAwaitingPaymentAsync(
            status: TransactionStatus.PAYMENT_RECEIVED,
            customise: t =>
            {
                t.PaymentReceivedAt = Start.UtcDateTime;
                t.Channel = channel;
                if (channel == TransactionChannel.MARKETPLACE)
                {
                    t.PaymentGraceEndsAt = Start.UtcDateTime.AddMinutes(10);
                    t.DeliveryTimeoutMinutes = 720;
                }
            });
        await CancelByAdminAsync(deposit.TransactionId);
        Assert.Single(await EventsAsync<PaymentRefundToBuyerRequestedEvent>(deposit.TransactionId));

        await DeliverRefundRequestsAsync(deposit.TransactionId);

        Assert.Equal(refunds, (await RefundsAsync(deposit.TransactionId)).Count);
    }

    // ---------------- helpers ----------------

    private async Task<BlockchainTransaction> RowAsync(string hash)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().AsNoTracking().SingleAsync(b => b.TxHash == hash);
    }

    private async Task<string> SendAsync(
        PaymentAddress deposit, string? hash,
        Func<BlockchainWebhookHandler, string, Task<BlockchainWebhookResult>> send)
    {
        hash ??= Hash(deposit.Network);
        await using var ctx = CreateContext();
        await send(Webhooks(ctx), hash);
        Clock.Advance(TimeSpan.FromSeconds(1));
        return hash;
    }

    private Task<string> ReportAsync(PaymentAddress deposit, decimal amount, long? blockMs) =>
        SendAsync(deposit, null, (handler, hash) => handler.HandlePaymentDetectedAsync(
            Envelope(deposit, new PaymentDetectedData
            {
                PaymentAddressId = deposit.Id,
                TransactionId = deposit.TransactionId,
                TxHash = hash,
                FromAddress = Sender(deposit),
                ToAddress = deposit.Address,
                TokenSymbol = "USDT",
                Amount = Wire(amount),
                BlockTimestampMs = blockMs,
            }), "t181", CancellationToken.None));

    private Task<string> ReportLateWithTimeAsync(
        PaymentAddress deposit, decimal amount, long? blockMs, string? existing = null) =>
        SendAsync(deposit, existing, (handler, hash) => handler.HandleLatePaymentDetectedAsync(
            Envelope(deposit, new LatePaymentDetectedData
            {
                PaymentAddressId = deposit.Id,
                TransactionId = deposit.TransactionId,
                TxHash = hash,
                FromAddress = Sender(deposit),
                ToAddress = deposit.Address,
                TokenSymbol = "USDT",
                Amount = Wire(amount),
                MonitorState = nameof(MonitoringStatus.POST_CANCEL_24H),
                BlockTimestampMs = blockMs,
            }), "t181", CancellationToken.None));

    private Task<string> ReportWrongTokenAsync(PaymentAddress deposit, long? blockMs) =>
        SendAsync(deposit, null, (handler, hash) => handler.HandleWrongTokenIncomingAsync(
            Envelope(deposit, new WrongTokenIncomingData
            {
                PaymentAddressId = deposit.Id,
                TransactionId = deposit.TransactionId,
                TxHash = hash,
                FromAddress = Sender(deposit),
                ToAddress = deposit.Address,
                ExpectedContractAddress = Usdt(deposit.Network),
                ActualContractAddress = Usdc(deposit.Network),
                ActualTokenSymbol = "USDC",
                Amount = Wire(20m),
                BlockTimestampMs = blockMs,
            }), "t181", CancellationToken.None));

    private Task<string> ReportSpamAsync(PaymentAddress deposit, long? blockMs) =>
        SendAsync(deposit, null, (handler, hash) => handler.HandleSpamTokenIncomingAsync(
            Envelope(deposit, new SpamTokenIncomingData
            {
                PaymentAddressId = deposit.Id,
                TransactionId = deposit.TransactionId,
                TxHash = hash,
                FromAddress = Sender(deposit),
                ToAddress = deposit.Address,
                ExpectedContractAddress = Usdt(deposit.Network),
                ActualContractAddress = deposit.Network == BlockchainNetwork.TRON ? SellerWallet : EvmLower2,
                Amount = Wire(20m),
                BlockTimestampMs = blockMs,
            }), "t181", CancellationToken.None));

    private static string Usdt(BlockchainNetwork network) =>
        Contracts.ResolveContractAddress(network, StablecoinType.USDT);

    private static string Usdc(BlockchainNetwork network) =>
        Contracts.ResolveContractAddress(network, StablecoinType.USDC);
}
