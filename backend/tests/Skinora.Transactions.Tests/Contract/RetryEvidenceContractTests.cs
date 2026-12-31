using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Transfers;

namespace Skinora.Transactions.Tests.Contract;

/// <summary>
/// T179 (⚠ PARA) — yeniden gönderme aracının iki servise sorduğu okumalar ve
/// "geri dönenin yerine" alanı, servislerin kendi işleyici testlerinin
/// kullandığı örnek dosyalara karşı. Eksik, çelişkili ya da okunamayan cevap
/// "yok" değil "cevap yok" sayılır (null): araç onunla satır açmaz.
/// </summary>
public sealed class RetryEvidenceContractTests
{
    private const string EvmFrom = "0xdac17f958d2ee523a2206206994597c13d831ec7";
    private const string EvmTo = "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed";
    private const string EvmHash = "0xcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcd";
    private static readonly Guid RowId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    // ---- TRON: POST /api/transfer/search ----

    [Fact]
    public async Task Search_SendsTheBodyTheTronServiceAccepts_AndItsAnswerIsRead()
    {
        var expected = Load("sidecar-blockchain", "transfer-search", "request.json");
        var answer = Load("sidecar-blockchain", "transfer-search", "response.json");
        var (client, sent) = Client(BlockchainNetwork.TRON, HttpStatusCode.OK, answer.ToJsonString());

        var result = await client.SearchTransfersAsync(
            new TransferSearchRequest(
                StablecoinType.USDT,
                expected["from"]!.GetValue<string>(),
                expected["to"]!.GetValue<string>(),
                decimal.Parse(expected["amount"]!.GetValue<string>(), CultureInfo.InvariantCulture),
                DateTimeOffset.FromUnixTimeMilliseconds(expected["sinceMs"]!.GetValue<long>()).UtcDateTime),
            CancellationToken.None);

        AssertSent(sent, "/api/transfer/search", expected);
        Assert.Equal([answer["matches"]![0]!["txHash"]!.GetValue<string>()], result!.TxHashes);
        Assert.Equal(
            DateTimeOffset.FromUnixTimeMilliseconds(answer["solidBlockTimestampMs"]!.GetValue<long>()).UtcDateTime,
            result.CompleteUntil);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "{\"matches\":[]}")]
    [InlineData(HttpStatusCode.OK, "{\"matches\":[],\"solidBlockTimestampMs\":0}")]
    [InlineData(HttpStatusCode.OK, "{\"solidBlockTimestampMs\":1798707600000}")]
    [InlineData(HttpStatusCode.OK, "{\"matches\":null,\"solidBlockTimestampMs\":1798707600000}")]
    [InlineData(HttpStatusCode.OK, "{\"matches\":[null],\"solidBlockTimestampMs\":1798707600000}")]
    [InlineData(HttpStatusCode.OK, "{\"matches\":[{}],\"solidBlockTimestampMs\":1798707600000}")]
    [InlineData(HttpStatusCode.OK, "{\"error\":\"TRONGRID_RATE_LIMITED\"}")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, "")]
    [InlineData(HttpStatusCode.BadGateway, "{\"matches\":[],\"solidBlockTimestampMs\":1798707600000}")]
    [InlineData(HttpStatusCode.NotFound, "")]
    public async Task Search_AnythingButACompleteAnswer_IsNoAnswer(HttpStatusCode status, string body)
    {
        var (client, _) = Client(BlockchainNetwork.TRON, status, body);

        Assert.Null(await client.SearchTransfersAsync(SearchRequest, CancellationToken.None));
    }

    [Fact]
    public async Task Search_AnEmptyListWithABlockTime_IsAnAnswer()
    {
        var (client, _) = Client(
            BlockchainNetwork.TRON, HttpStatusCode.OK, "{\"matches\":[],\"solidBlockTimestampMs\":1798707600000}");

        Assert.Empty((await client.SearchTransfersAsync(SearchRequest, CancellationToken.None))!.TxHashes);
    }

    // ---- Ethereum: POST /api/transfer/signing-record ----

    [Fact]
    public async Task SigningRecord_SendsTheBodyTheEthereumServiceAccepts_AndItsAnswerIsRead()
    {
        var expected = Load("sidecar-ethereum", "signing-record", "request.json");
        var answer = Load("sidecar-ethereum", "signing-record", "response.json");
        var (client, sent) = Client(BlockchainNetwork.ETHEREUM, HttpStatusCode.OK, answer.ToJsonString());

        var result = await client.ReadSigningRecordAsync(RowId, EvmFrom, CancellationToken.None);

        AssertSent(sent, "/api/transfer/signing-record", expected);
        Assert.Equal([EvmHash], result!.Record!.Hashes);
        Assert.False(result.Record.NonceConflict);
        Assert.True(result.Record.FinalAndReverted);
        Assert.True(result.JournalIsComplete);
    }

    private const string Sender =
        "\"sender\":{\"address\":\"" + EvmFrom + "\",\"journalNext\":7,\"latestNonce\":7,\"pendingNonce\":7,\"missingNonces\":0}";

    [Theory]
    [InlineData("{" + Sender + "}")] // no "record" at all is not "never signed"
    [InlineData("{\"record\":null}")]
    [InlineData("{\"record\":null,\"sender\":null}")]
    [InlineData("{\"record\":null,\"sender\":{\"address\":\"" + EvmFrom + "\",\"journalNext\":7,\"latestNonce\":7,\"pendingNonce\":7}}")]
    [InlineData("{\"record\":null,\"sender\":{\"address\":\"" + EvmTo + "\",\"journalNext\":7,\"latestNonce\":7,\"pendingNonce\":7,\"missingNonces\":0}}")]
    [InlineData("{\"record\":{}," + Sender + "}")]
    [InlineData("{\"record\":7," + Sender + "}")]
    [InlineData("{\"record\":{\"hashes\":[],\"nonceConflict\":false}," + Sender + "}")]
    [InlineData("{\"record\":{\"hashes\":[null],\"nonceConflict\":false}," + Sender + "}")]
    [InlineData("{\"record\":{\"hashes\":[\"" + EvmHash + "\"]}," + Sender + "}")]
    [InlineData("not json")]
    [InlineData("")]
    public async Task SigningRecord_AnIncompleteAnswer_IsNoAnswer(string body)
    {
        var (client, _) = Client(BlockchainNetwork.ETHEREUM, HttpStatusCode.OK, body);

        Assert.Null(await client.ReadSigningRecordAsync(RowId, EvmFrom, CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task SigningRecord_AnErrorStatus_IsNoAnswer(HttpStatusCode status)
    {
        var (client, _) = Client(BlockchainNetwork.ETHEREUM, status, "{\"record\":null," + Sender + "}");

        Assert.Null(await client.ReadSigningRecordAsync(RowId, EvmFrom, CancellationToken.None));
    }

    [Theory]
    [InlineData("null", false)]
    [InlineData("{\"txHash\":\"" + EvmHash + "\",\"status\":1,\"final\":true}", false)]
    [InlineData("{\"txHash\":\"" + EvmHash + "\",\"status\":0,\"final\":false}", false)]
    [InlineData("{\"txHash\":\"" + EvmHash + "\",\"final\":true}", false)]
    [InlineData("{\"txHash\":\"" + EvmHash + "\",\"status\":0,\"final\":true}", true)]
    public async Task SigningRecord_OnlyAFinalStatusZeroIsReverted(string mined, bool reverted)
    {
        var (client, _) = Client(BlockchainNetwork.ETHEREUM, HttpStatusCode.OK,
            "{\"record\":{\"hashes\":[\"" + EvmHash + "\"],\"nonceConflict\":false,\"mined\":" + mined + "}," + Sender + "}");

        var result = await client.ReadSigningRecordAsync(RowId, EvmFrom, CancellationToken.None);

        Assert.Equal(reverted, result!.Record!.FinalAndReverted);
    }

    [Theory]
    [InlineData(7, 7, 7, 0, true)]
    [InlineData(8, 7, 7, 0, true)]
    [InlineData(7, 8, 8, 0, false)]
    [InlineData(7, 7, 8, 0, false)]
    [InlineData(7, 7, 7, 1, false)]
    public void TheJournalIsComplete_OnlyWhenItAccountsForEveryNonce(
        int journalNext, int latest, int pending, int missing, bool complete) =>
        Assert.Equal(complete, new SigningRecordResult(null, journalNext, latest, pending, missing).JournalIsComplete);

    // ---- each network answers only its own question ----

    [Fact]
    public async Task TheOtherNetworksRead_IsNeverSent()
    {
        var (tron, tronSent) = Client(BlockchainNetwork.TRON, HttpStatusCode.OK, "{\"record\":null," + Sender + "}");
        var (ethereum, ethereumSent) = Client(
            BlockchainNetwork.ETHEREUM, HttpStatusCode.OK, "{\"matches\":[],\"solidBlockTimestampMs\":1798707600000}");

        Assert.Null(await tron.ReadSigningRecordAsync(RowId, EvmFrom, CancellationToken.None));
        Assert.Null(await ethereum.SearchTransfersAsync(SearchRequest, CancellationToken.None));

        Assert.Empty(tronSent);
        Assert.Empty(ethereumSent);
    }

    [Fact]
    public async Task ATransportFailure_IsNoAnswer()
    {
        var tron = Client(BlockchainNetwork.TRON, () => throw new HttpRequestException("refused"));
        var ethereum = Client(BlockchainNetwork.ETHEREUM, () => throw new HttpRequestException("refused"));

        Assert.Null(await tron.SearchTransfersAsync(SearchRequest, CancellationToken.None));
        Assert.Null(await ethereum.ReadSigningRecordAsync(RowId, EvmFrom, CancellationToken.None));
    }

    // ---- replacesRevertedTxHash on the four sends ----

    [Fact]
    public async Task AReplacementPayout_IsTheBodyTheEthereumServiceAccepts()
    {
        var expected = Load("sidecar-ethereum", "transfer-payout", "replacement.request.json");
        var (client, sent) = Client(BlockchainNetwork.ETHEREUM, HttpStatusCode.OK, "{\"txHash\":\"0xa\"}");

        await client.BroadcastAsync(
            new TransferBroadcastRequest(
                RowId, BlockchainTransactionType.SELLER_PAYOUT, StablecoinType.USDT, 98.2m, EvmTo, null, null, 0.5m,
                ReplacesRevertedTxHash: EvmHash, ExpectedFromAddress: EvmFrom),
            CancellationToken.None);

        AssertSent(sent, "/api/transfer/payout", expected);
    }

    // ---- expectedFromAddress on the sends of a hot wallet ----

    [Fact]
    public async Task ATronPayout_NamesItsSender()
    {
        var expected = Load("sidecar-blockchain", "transfer-payout", "request.json");
        var (client, sent) = Client(BlockchainNetwork.TRON, HttpStatusCode.OK, "{\"txHash\":\"a\"}");

        await client.BroadcastAsync(
            new TransferBroadcastRequest(
                RowId, BlockchainTransactionType.SELLER_PAYOUT, StablecoinType.USDT, 98.2m,
                "TNPeeaaFB7K9cmo4uQpcU32zGK8G1NYqeL", null, null,
                ExpectedFromAddress: "TLa2f6VPqDgRE67v1736s7bJ8Ray5wYjU7"),
            CancellationToken.None);

        AssertSent(sent, "/api/transfer/payout", expected);
    }

    /// <summary>
    /// T220 (⚠ PARA) — TRON's service signs a refund after the sweep on the path
    /// whose 24-hour outflow cap covers every transfer from the hot wallet.
    /// </summary>
    [Fact]
    public async Task ATronRefundFromTheHotWallet_GoesThroughTheCappedPath()
    {
        var expected = Load("sidecar-blockchain", "transfer-payout", "hot-wallet-refund.request.json");
        var (client, sent) = Client(BlockchainNetwork.TRON, HttpStatusCode.OK, "{\"txHash\":\"a\"}");

        var result = await client.BroadcastAsync(
            new TransferBroadcastRequest(
                RowId, BlockchainTransactionType.BUYER_REFUND, StablecoinType.USDT, 50.5m,
                "TNPeeaaFB7K9cmo4uQpcU32zGK8G1NYqeL", null, null,
                FromHotWallet: true, ExpectedFromAddress: "TLa2f6VPqDgRE67v1736s7bJ8Ray5wYjU7"),
            CancellationToken.None);

        AssertSent(sent, "/api/transfer/payout", expected);
        Assert.Equal((TransferBroadcastStatus.Success, "a"), (result.Status, result.TxHash));
    }

    /// <summary>The cap's answer proves nothing was signed: the row is refused, not "may have left".</summary>
    [Fact]
    public async Task ATronRefundAboveTheDailyOutflowCap_IsRefused_AndProvesNothingWasSigned()
    {
        var (client, _) = Client(BlockchainNetwork.TRON, HttpStatusCode.BadRequest,
            "{\"error\":\"DAILY_OUTFLOW_LIMIT_EXCEEDED\",\"message\":\"above the limit\",\"retryable\":false}");

        var result = await client.BroadcastAsync(
            new TransferBroadcastRequest(
                RowId, BlockchainTransactionType.BUYER_REFUND, StablecoinType.USDT, 50.5m,
                "TNPeeaaFB7K9cmo4uQpcU32zGK8G1NYqeL", null, null, FromHotWallet: true),
            CancellationToken.None);

        Assert.Equal((TransferBroadcastStatus.InvalidRequest, "DAILY_OUTFLOW_LIMIT_EXCEEDED"), (result.Status, result.ErrorCode));
        Assert.True(SingleAttemptSends.ProvesNothingWasSigned(result));
    }

    [Theory]
    [InlineData(BlockchainTransactionType.SELLER_PAYOUT, false)]
    [InlineData(BlockchainTransactionType.BUYER_REFUND, true)]
    public async Task AHotWalletSend_NamesItsSender_AndOmitsItWhenUnknown(BlockchainTransactionType type, bool fromHotWallet)
    {
        foreach (var from in new[] { EvmFrom, null })
        {
            var (client, sent) = Client(BlockchainNetwork.ETHEREUM, HttpStatusCode.OK, "{\"txHash\":\"0xa\"}");

            await client.BroadcastAsync(
                new TransferBroadcastRequest(
                    RowId, type, StablecoinType.USDT, 10m, EvmTo, null, null,
                    FromHotWallet: fromHotWallet, ExpectedFromAddress: from),
                CancellationToken.None);

            var body = JsonNode.Parse(Assert.Single(sent).Body)!.AsObject();
            Assert.Equal(from is not null, body.ContainsKey("expectedFromAddress"));
            Assert.Equal(from, body["expectedFromAddress"]?.GetValue<string>());
        }
    }

    [Theory]
    [InlineData(BlockchainTransactionType.SELLER_PAYOUT, false)]
    [InlineData(BlockchainTransactionType.BUYER_REFUND, false)]
    [InlineData(BlockchainTransactionType.BUYER_REFUND, true)]
    [InlineData(BlockchainTransactionType.SWEEP, false)]
    [InlineData(BlockchainTransactionType.REFUND_FEE_SWEEP, false)]
    public async Task EverySend_CarriesTheReplacedHash_AndOmitsItOtherwise(BlockchainTransactionType type, bool fromHotWallet)
    {
        foreach (var hash in new[] { EvmHash, null })
        {
            var (client, sent) = Client(BlockchainNetwork.ETHEREUM, HttpStatusCode.OK, "{\"txHash\":\"0xa\"}");
            var deposit = type != BlockchainTransactionType.SELLER_PAYOUT && !fromHotWallet;

            await client.BroadcastAsync(
                new TransferBroadcastRequest(
                    RowId, type, StablecoinType.USDT, 10m, EvmTo, deposit ? 3 : null, deposit ? EvmFrom : null,
                    FromHotWallet: fromHotWallet, ReplacesRevertedTxHash: hash),
                CancellationToken.None);

            var body = JsonNode.Parse(Assert.Single(sent).Body)!.AsObject();
            Assert.Equal(hash is not null, body.ContainsKey("replacesRevertedTxHash"));
            Assert.Equal(hash, body["replacesRevertedTxHash"]?.GetValue<string>());
        }
    }

    // ---- helpers ----

    private static readonly TransferSearchRequest SearchRequest = new(
        StablecoinType.USDT, "TFrom", "TTo", 1m, new DateTime(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc));

    private static void AssertSent(List<(string Path, string Body)> sent, string path, JsonNode expected)
    {
        var (sentPath, body) = Assert.Single(sent);
        Assert.Equal(path, sentPath);
        Assert.True(
            JsonNode.DeepEquals(expected, JsonNode.Parse(body)),
            "The backend no longer sends the body the service's handler test accepts."
            + Environment.NewLine + "  expected: " + expected.ToJsonString()
            + Environment.NewLine + "  sent:     " + body);
    }

    private static (HttpBlockchainTransferClient Client, List<(string Path, string Body)> Sent) Client(
        BlockchainNetwork network, HttpStatusCode status, string answer)
    {
        var sent = new List<(string, string)>();
        return (Build(network, async (request, ct) =>
        {
            sent.Add((request.RequestUri!.AbsolutePath, await request.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(answer, Encoding.UTF8, "application/json"),
            };
        }), sent);
    }

    private static HttpBlockchainTransferClient Client(BlockchainNetwork network, Func<HttpResponseMessage> answer) =>
        Build(network, (_, _) => Task.FromResult(answer()));

    private static HttpBlockchainTransferClient Build(
        BlockchainNetwork network, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) =>
        new(
            network,
            new HttpClient(new Handler(answer)) { BaseAddress = new Uri("http://sidecar.test/") },
            new BlockchainSidecarOptions { BaseUrl = "http://sidecar.test/" },
            NullLogger<HttpBlockchainTransferClient>.Instance);

    private static JsonNode Load(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "sidecar-ethereum"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return JsonNode.Parse(File.ReadAllText(Path.Combine([dir!.FullName, path[0], "contracts", .. path[1..]])))!;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => answer(request, cancellationToken);
    }
}
