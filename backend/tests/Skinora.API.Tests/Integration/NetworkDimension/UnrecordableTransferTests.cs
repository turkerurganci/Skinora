using System.Collections.Concurrent;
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

    // ---------------- helpers ----------------

    private sealed record Answer(HttpStatusCode Status, string? Result, string TxHash);

    private async Task<Answer> SendAsync(
        PaymentAddress deposit, string path, string amount,
        string? txHash = null, long eventIndex = 0, string? from = null, string? to = null, string? contract = null)
    {
        var hash = txHash ?? Hash(deposit.Network);
        // Tek gövde dört ucu da karşılar; her uç kendi alanlarını okur.
        var body = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["event"] = path,
            ["network"] = deposit.Network.ToString(),
            ["timestamp"] = "2026-12-30T12:00:00.000Z",
            ["data"] = new Dictionary<string, object?>
            {
                ["paymentAddressId"] = deposit.Id,
                ["transactionId"] = deposit.TransactionId,
                ["txHash"] = hash,
                ["eventIndex"] = eventIndex,
                ["fromAddress"] = from ?? Sender(deposit),
                ["toAddress"] = to ?? deposit.Address,
                ["contractAddress"] = Contracts.ResolveContractAddress(deposit.Network, StablecoinType.USDT),
                ["tokenSymbol"] = "USDT",
                ["expectedContractAddress"] = Contracts.ResolveContractAddress(deposit.Network, StablecoinType.USDT),
                ["actualContractAddress"] = contract ?? TokenContract(deposit.Network, path),
                ["actualTokenSymbol"] = "USDC",
                ["amount"] = amount,
                ["blockTimestampMs"] = Start.ToUnixTimeMilliseconds(),
                ["detectedAt"] = "2026-12-30T12:00:00.000Z",
                ["monitorState"] = nameof(MonitoringStatus.POST_CANCEL_24H),
            },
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
        return new Answer(response.StatusCode, result, hash);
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
        });
    });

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
