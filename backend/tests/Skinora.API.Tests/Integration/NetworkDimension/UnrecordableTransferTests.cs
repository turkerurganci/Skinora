using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Skinora.API.RateLimiting;
using Skinora.API.Tests.Common;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// ⚠ PARA — deftere sığmayan gelen transfer bildirimi (08 §3.4, §11.4). İmzalı
/// istek gerçek HTTP ucundan geçer, şema gerçek SQL Server'dadır: 5xx alan
/// zincir servisi aynı bildirimi sonsuza dek yineler ve arkasındaki ödemeler
/// bekler, bu yüzden yinelemenin düzeltemeyeceği hiçbir bildirim 5xx almaz.
/// </summary>
public class UnrecordableTransferTests : PaymentOutcomeScenario, IDisposable
{
    /// <summary>İki servisin imza anahtarı; her koşuda yeniden üretilir.</summary>
    private static readonly Dictionary<BlockchainNetwork, string> SigningKeys = new()
    {
        [BlockchainNetwork.TRON] = Guid.NewGuid().ToString("N"),
        [BlockchainNetwork.ETHEREUM] = Guid.NewGuid().ToString("N"),
    };

    private const string Payment = "payment-detected";
    private const string WrongToken = "wrong-token";
    private const string Spam = "spam-token";
    private const string Late = "late-payment-detected";
    private const string Confirmed = "payment-confirmed";

    /// <summary>`decimal(18,6)` sütununun alabildiği en büyük tutar.</summary>
    private const string LargestAmount = "999999999999.999999";

    /// <summary>
    /// Dört gelen yol, iki ağ. Her testin veritabanı ayrı kurulur (saniyeler), bu yüzden
    /// yollar test içinde dolaşılır; hata metni ağı ve yolu söyler.
    /// </summary>
    private static readonly (BlockchainNetwork Network, string Path)[] AllPaths =
    [
        .. from network in new[] { BlockchainNetwork.TRON, BlockchainNetwork.ETHEREUM }
           from path in new[] { Payment, WrongToken, Spam, Late }
           select (network, path),
    ];

    private readonly RecordingLogger _log = new();
    private WebApplicationFactory<Program>? _host;

    public void Dispose() => _host?.Dispose();

    // ---------------- yeniden üretim ----------------

    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Spam_Amount_The_Column_Cannot_Hold_Is_Answered_200_Invalid(BlockchainNetwork network)
    {
        var deposit = await SeedAwaitingPaymentAsync(network);

        var answer = await SendAsync(deposit, Spam, amount: "1000000000000.000000000000000000");

        Assert.Equal((HttpStatusCode.OK, "Invalid"), (answer.Status, answer.Result));
        Assert.Empty(await RowsAsync(deposit));
    }

    // ---------------- tutar ----------------

    [Fact]
    public async Task An_Amount_Above_The_Column_Leaves_No_Row_And_One_Full_Log_Line()
    {
        string[] tooLarge =
        [
            "1000000000000.000000",
            // Yuvarlanınca sığmaz: sütuna 1.000.000.000.000 olarak yazılırdı.
            "999999999999.9999995",
            "1" + new string('0', 30),
            // uint256'nın en büyüğü; decimal türüne de sığmaz.
            "115792089237316195423570985008687907853269984665640564039457584007913129639935",
        ];

        foreach (var (network, path) in AllPaths)
        {
            var deposit = await SeedForAsync(network, path);
            foreach (var amount in tooLarge)
            {
                var answer = await SendAsync(deposit, path, amount);

                Expect(HttpStatusCode.OK, "Invalid", answer);
                var line = Assert.Single(_log.Lines, l => l.Text.Contains(answer.TxHash, StringComparison.Ordinal));
                Assert.Equal(LogLevel.Warning, line.Level);
                Assert.Contains($"amount={amount} ", line.Text, StringComparison.Ordinal);
                Assert.Contains($"token={ReportedContract(network, path)} ", line.Text, StringComparison.Ordinal);
            }

            Assert.Empty(await RowsAsync(deposit));
            Assert.Empty(await RefundsAsync(deposit.TransactionId));
        }
    }

    [Fact]
    public async Task A_Negative_Amount_Is_Answered_200_Invalid_And_Leaves_No_Row()
    {
        foreach (var (network, path) in AllPaths)
        {
            var deposit = await SeedForAsync(network, path);

            Expect(HttpStatusCode.OK, "Invalid", await SendAsync(deposit, path, "-0.000001"));

            Assert.Empty(await RowsAsync(deposit));
        }
    }

    [Fact]
    public async Task The_Largest_Amount_The_Column_Holds_Is_Recorded_Exactly()
    {
        foreach (var (network, path) in AllPaths)
        {
            var deposit = await SeedForAsync(network, path);

            var answer = await SendAsync(deposit, path, LargestAmount);

            Expect(HttpStatusCode.OK, "Applied", answer);
            Assert.Equal(999_999_999_999.999999m, Assert.Single(await IncomingAsync(deposit)).Amount);

            // Karar adımı da bu tutarla çalışır: iadesi (varsa) ücret düşülerek yazılır.
            if (path == Payment)
            {
                Expect(HttpStatusCode.OK, "Applied",
                    await SendAsync(deposit, Confirmed, LargestAmount, answer.TxHash));
            }
            if (path is WrongToken or Late)
            {
                Assert.Equal(
                    999_999_999_999.499999m, Assert.Single(await RefundsAsync(deposit.TransactionId)).Amount);
            }
        }
    }

    /// <summary>18 basamaklı token eskisi gibi 6 basamağa yuvarlanır; bu, sığmama değildir.</summary>
    [Fact]
    public async Task More_Decimals_Than_The_Column_Are_Rounded_As_Before()
    {
        (string Reported, string Recorded)[] cases =
        [
            ("0.123456499999999999", "0.123456"),
            ("0.123456500000000000", "0.123457"),
            ("0.000000000000000001", "0.000000"),
            ("999999999999.9999994", LargestAmount),
            // 255 basamaklı çöp token (kontratın söyleyebileceği en büyük sayı, 08 §3.4).
            ("0." + new string('0', 233) + "1234567890123456789012", "0.000000"),
        ];

        foreach (var (reported, recorded) in cases)
        {
            var deposit = await SeedAwaitingPaymentAsync(BlockchainNetwork.ETHEREUM);
            Expect(HttpStatusCode.OK, "Applied", await SendAsync(deposit, Spam, reported));
            Assert.Equal(recorded, Wire(Assert.Single(await RowsAsync(deposit)).Amount));
        }
    }

    [Fact]
    public async Task A_Zero_Amount_Is_Never_A_Server_Error()
    {
        foreach (var (network, path) in AllPaths)
        {
            var deposit = await SeedForAsync(network, path);

            var answer = await SendAsync(deposit, path, "0.000000");

            Expect(HttpStatusCode.OK, "Applied", answer);
            Assert.Equal(0m, Assert.Single(await IncomingAsync(deposit)).Amount);
            if (path == Payment)
            {
                Expect(HttpStatusCode.OK, "Applied",
                    await SendAsync(deposit, Confirmed, "0.000000", answer.TxHash));
            }
            Assert.Empty(await RefundsAsync(deposit.TransactionId));
        }
    }

    // ---------------- öteki alanlar ----------------

    [Fact]
    public async Task A_Text_Longer_Than_Its_Column_Is_Answered_200_Invalid()
    {
        foreach (var (network, path) in AllPaths)
        {
            var deposit = await SeedForAsync(network, path);
            var storesContract = path is WrongToken or Spam;

            Expect(HttpStatusCode.OK, "Applied", await SendAsync(
                deposit, path, "1.000000", txHash: Text(100), from: Text(50), to: Text(50), contract: Text(50)));

            Expect(HttpStatusCode.OK, "Invalid", await SendAsync(deposit, path, "1.000000", txHash: Text(101)));
            Expect(HttpStatusCode.OK, "Invalid", await SendAsync(deposit, path, "1.000000", from: Text(51)));
            Expect(HttpStatusCode.OK, "Invalid", await SendAsync(deposit, path, "1.000000", to: Text(51)));

            // Beklenen token'ın kontratı satıra yazılmaz, uzunluğu da engel değildir.
            Expect(HttpStatusCode.OK, storesContract ? "Invalid" : "Applied",
                await SendAsync(deposit, path, "1.000000", contract: Text(51)));

            Assert.Equal(storesContract ? 1 : 2, (await IncomingAsync(deposit)).Count);
        }
    }

    [Fact]
    public async Task An_Event_Index_Outside_The_Column_Is_Never_A_Server_Error()
    {
        foreach (var (network, path) in AllPaths)
        {
            var deposit = await SeedForAsync(network, path);

            Expect(HttpStatusCode.OK, "Invalid", await SendAsync(deposit, path, "1.000000", eventIndex: -1));
            Expect(HttpStatusCode.OK, "Applied", await SendAsync(deposit, path, "1.000000", eventIndex: int.MaxValue));
            // Sayı alana sığmaz: istek okunamaz, servis 4xx'i yinelemez.
            Expect(HttpStatusCode.BadRequest, null,
                await SendAsync(deposit, path, "1.000000", eventIndex: int.MaxValue + 1L));

            Assert.Equal(int.MaxValue, Assert.Single(await IncomingAsync(deposit)).EventIndex);
        }
    }

    [Fact]
    public async Task A_Missing_Value_Is_Never_A_Server_Error()
    {
        foreach (var (network, path) in AllPaths)
        {
            var deposit = await SeedForAsync(network, path);
            var unread = path is WrongToken or Spam ? "contractAddress" : "actualContractAddress";
            foreach (var field in new[] { "txHash", "fromAddress", "toAddress", "contractAddress", "actualContractAddress", "amount" })
            {
                var answer = await SendAsync(deposit, path, "1.000000", customise: data => data[field] = null);
                // Ucun okumadığı alan sonucu değiştirmez.
                if (field == unread) Expect(HttpStatusCode.OK, "Applied", answer);
                else Expect(HttpStatusCode.BadRequest, null, answer);
            }
        }
    }

    /// <summary>Tekil dizin de 5xx üretmez: aynı olay ikinci kez ya da başka türde gelirse satır yazılmaz.</summary>
    [Fact]
    public async Task The_Same_Event_Reported_Again_Is_Idempotent_Whatever_The_Path()
    {
        foreach (var network in new[] { BlockchainNetwork.TRON, BlockchainNetwork.ETHEREUM })
        {
            var deposit = await SeedAwaitingPaymentAsync(network);
            var first = await SendAsync(deposit, Spam, "1.000000");

            foreach (var path in new[] { Spam, WrongToken, Payment, Late })
            {
                Expect(HttpStatusCode.OK, "Idempotent", await SendAsync(deposit, path, "1.000000", first.TxHash));
            }

            Assert.Single(await RowsAsync(deposit));
        }
    }

    // ---------------- beklenen token ----------------

    /// <summary>
    /// Beklenen token'ın sığmayan tutarı: görüldü bildirimi <c>Invalid</c>, ardından gelen
    /// kesinleşme <c>Unknown</c> alır. Sipariş yerinde kalır; aynı adrese gelen gerçek ödeme işlenir.
    /// </summary>
    [Theory]
    [InlineData(BlockchainNetwork.TRON)]
    [InlineData(BlockchainNetwork.ETHEREUM)]
    public async Task A_Refused_Payment_Is_Not_Confirmed_And_The_Real_One_Still_Is(BlockchainNetwork network)
    {
        var deposit = await SeedAwaitingPaymentAsync(network);

        var refused = await SendAsync(deposit, Payment, "1000000000000.000000");
        Expect(HttpStatusCode.OK, "Invalid", refused);
        Expect(HttpStatusCode.OK, "Unknown",
            await SendAsync(deposit, Confirmed, "1000000000000.000000", refused.TxHash));
        Assert.Empty(await RowsAsync(deposit));
        Assert.Equal(TransactionStatus.SELLER_CONFIRMED, (await TransactionAsync(deposit.TransactionId)).Status);

        var paid = await SendAsync(deposit, Payment, Wire(Expected));
        Expect(HttpStatusCode.OK, "Applied", await SendAsync(deposit, Confirmed, Wire(Expected), paid.TxHash));
        Assert.Equal(TransactionStatus.PAYMENT_RECEIVED, (await TransactionAsync(deposit.TransactionId)).Status);
    }

    // ---------------- helpers ----------------

    private static string Text(int length) =>
        (Guid.NewGuid().ToString("N") + new string('x', length))[..length];

    /// <summary>Geç ödeme iptalden sonra gelir; öteki üçü ödeme beklenirken.</summary>
    private async Task<PaymentAddress> SeedForAsync(BlockchainNetwork network, string path)
    {
        var deposit = await SeedAwaitingPaymentAsync(network);
        if (path == Late) await CancelByAdminAsync(deposit.TransactionId);
        return deposit;
    }

    private static string ReportedContract(BlockchainNetwork network, string path) =>
        path is Payment or Late
            ? Contracts.ResolveContractAddress(network, StablecoinType.USDT)
            : TokenContract(network, path);

    private async Task<IReadOnlyList<BlockchainTransaction>> IncomingAsync(PaymentAddress deposit) =>
        [.. (await RowsAsync(deposit)).Where(b => b.Type
            is BlockchainTransactionType.BUYER_PAYMENT
            or BlockchainTransactionType.WRONG_TOKEN_INCOMING
            or BlockchainTransactionType.SPAM_TOKEN_INCOMING)];

    private sealed record Answer(string Sent, HttpStatusCode Status, string? Result, string TxHash);

    private static void Expect(HttpStatusCode status, string? result, Answer answer) =>
        Assert.Equal($"{answer.Sent}: {status} {result}", $"{answer.Sent}: {answer.Status} {answer.Result}");

    private async Task<Answer> SendAsync(
        PaymentAddress deposit, string path, string amount,
        string? txHash = null, long eventIndex = 0, string? from = null, string? to = null, string? contract = null,
        Action<Dictionary<string, object?>>? customise = null)
    {
        var hash = txHash ?? Hash(deposit.Network);
        // Tek gövde bütün uçları karşılar; her uç kendi alanlarını okur.
        var data = new Dictionary<string, object?>
        {
            ["paymentAddressId"] = deposit.Id,
            ["transactionId"] = deposit.TransactionId,
            ["txHash"] = hash,
            ["eventIndex"] = eventIndex,
            ["fromAddress"] = from ?? Sender(deposit),
            ["toAddress"] = to ?? deposit.Address,
            ["contractAddress"] = contract ?? Contracts.ResolveContractAddress(deposit.Network, StablecoinType.USDT),
            ["tokenSymbol"] = "USDT",
            ["expectedContractAddress"] = Contracts.ResolveContractAddress(deposit.Network, StablecoinType.USDT),
            ["actualContractAddress"] = contract ?? TokenContract(deposit.Network, path),
            ["actualTokenSymbol"] = "USDC",
            ["amount"] = amount,
            ["blockTimestampMs"] = Start.ToUnixTimeMilliseconds(),
            ["detectedAt"] = "2026-12-30T12:00:00.000Z",
            ["monitorState"] = nameof(MonitoringStatus.POST_CANCEL_24H),
            ["blockNumber"] = 100,
            ["confirmationCount"] = 20,
            ["confirmedAt"] = "2026-12-30T12:01:00.000Z",
        };
        customise?.Invoke(data);
        var body = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["event"] = path,
            ["network"] = deposit.Network.ToString(),
            ["timestamp"] = "2026-12-30T12:00:00.000Z",
            ["data"] = data,
        });
        return await PostAsync(deposit.Network, path, body, hash);
    }

    private async Task<Answer> PostAsync(BlockchainNetwork network, string path, string body, string hash)
    {
        using var client = (_host ??= CreateHost()).CreateClient();
        var timestamp = DateTime.UtcNow.ToString("O");
        var nonce = Guid.NewGuid().ToString("N");
        var key = Encoding.UTF8.GetBytes(SigningKeys[network]);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/webhooks/blockchain/{path}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Signature", Convert.ToHexString(
            HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{timestamp}{nonce}{body}"))).ToLowerInvariant());
        request.Headers.Add("X-Timestamp", timestamp);
        request.Headers.Add("X-Nonce", nonce);

        using var response = await client.SendAsync(request);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var result = json.RootElement.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("result", out var value) ? value.GetString() : null;
        return new Answer($"{network} {path}", response.StatusCode, result, hash);
    }

    /// <summary>Çöpte listede olmayan bir kontrat, yanlış token'da USDC.</summary>
    private static string TokenContract(BlockchainNetwork network, string path) =>
        path == Spam
            ? network == BlockchainNetwork.TRON ? "TSpam111111111111111111111111111111" : "0x" + new string('5', 40)
            : Contracts.ResolveContractAddress(network, StablecoinType.USDC);

    private async Task<IReadOnlyList<BlockchainTransaction>> RowsAsync(PaymentAddress deposit)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().AsNoTracking()
            .Where(b => b.PaymentAddressId == deposit.Id)
            .OrderBy(b => b.CreatedAt)
            .ToListAsync();
    }

    private WebApplicationFactory<Program> CreateHost() => new HangfireBypassFactory().WithWebHostBuilder(builder =>
    {
        builder.UseSetting(ConfigurationPath.Combine("ConnectionStrings", "DefaultConnection"), ConnectionString);
        builder.UseSetting("Redis:ConnectionString", "localhost:1,abortConnect=false");
        builder.UseSetting("Webhook:BlockchainSharedSecret", SigningKeys[BlockchainNetwork.TRON]);
        builder.UseSetting("Webhook:EthereumSharedSecret", SigningKeys[BlockchainNetwork.ETHEREUM]);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IRateLimiterStore>();
            services.AddSingleton<IRateLimiterStore>(new InMemoryRateLimiterStore());
            // Sabit 0,5 USDT ücret: hiçbir zincir servisine istek gitmez.
            services.RemoveAll<IChargedGasFeeResolver>();
            services.AddSingleton<IChargedGasFeeResolver>(Fees);
            services.AddSingleton<ILogger<BlockchainWebhookHandler>>(_log);
            // Hangfire'ın bellek içi deposu test sunucuları arasında ortaktır; başka bir
            // sunucu kapanınca o da kapanır ve iş kuyruğa alınırken 500 oluşur.
            services.RemoveAll<IBackgroundJobScheduler>();
            services.AddSingleton<IBackgroundJobScheduler, NoopBackgroundJobScheduler>();
        });
    });

    private sealed class NoopBackgroundJobScheduler : IBackgroundJobScheduler
    {
        public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay)
            => Guid.NewGuid().ToString("N");
        public string Enqueue<T>(Expression<Action<T>> methodCall)
            => Guid.NewGuid().ToString("N");
        public bool Delete(string jobId) => true;
        public void AddOrUpdateRecurring<T>(
            string jobId, Expression<Action<T>> methodCall, string cronExpression)
        { }
    }

    private sealed class RecordingLogger : ILogger<BlockchainWebhookHandler>
    {
        public ConcurrentQueue<(LogLevel Level, string Text)> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue((logLevel, formatter(state, exception)));
    }
}
