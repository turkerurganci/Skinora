using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.PaymentAddresses;
using Skinora.Transactions.Application.Transfers;

namespace Skinora.Transactions.Tests.Unit.Transfers;

/// <summary>
/// Unit coverage for <see cref="HttpBlockchainTransferClient"/> (T73, WP3).
/// Drives every routing branch (payout → /payout, refund family → /refund,
/// SWEEP → /sweep) and the response surface via a stub
/// <see cref="HttpMessageHandler"/>.
/// </summary>
public class HttpBlockchainTransferClientTests
{
    private const string SidecarBaseUrl = "http://blockchain-sidecar.test/";

    [Fact]
    public async Task Payout_Routes_To_PayoutEndpoint_AndReturnsSuccessTxHash()
    {
        HttpRequestMessage? observed = null;
        var handler = new RecordingHandler(async (req, _) =>
        {
            observed = req;
            await Task.CompletedTask;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { txHash = "tx-payout-1" }),
            };
        });
        var sut = BuildClient(handler);

        var request = new TransferBroadcastRequest(
            BlockchainTransactionId: Guid.NewGuid(),
            Type: BlockchainTransactionType.SELLER_PAYOUT,
            Token: StablecoinType.USDT,
            Amount: 100.5m,
            ToAddress: "TSeller000000000000000000000000000000",
            DepositIndex: null,
            DepositAddress: null);

        var result = await sut.BroadcastAsync(request, CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.Success, result.Status);
        Assert.Equal("tx-payout-1", result.TxHash);
        Assert.NotNull(observed);
        Assert.EndsWith("/api/transfer/payout", observed!.RequestUri!.ToString());
    }

    [Fact]
    public async Task Refund_Routes_To_RefundEndpoint_WithDepositPayload()
    {
        string? capturedBody = null;
        var handler = new RecordingHandler(async (req, _) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { txHash = "tx-refund-1" }),
            };
        });
        var sut = BuildClient(handler);

        var request = new TransferBroadcastRequest(
            BlockchainTransactionId: Guid.NewGuid(),
            Type: BlockchainTransactionType.BUYER_REFUND,
            Token: StablecoinType.USDC,
            Amount: 50m,
            ToAddress: "TBuyerSource000000000000000000000000",
            DepositIndex: 7,
            DepositAddress: "TDeposit000000000000000000000000000000");

        var result = await sut.BroadcastAsync(request, CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.Success, result.Status);
        Assert.Equal("tx-refund-1", result.TxHash);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"depositIndex\":7", capturedBody);
        Assert.Contains("TDeposit000000000000000000000000000000", capturedBody);
        Assert.Contains("\"token\":\"USDC\"", capturedBody);
    }

    [Fact]
    public async Task Sweep_Routes_To_SweepEndpoint_WithDepositSourceAndHotDestination()
    {
        // WP3 — SWEEP must hit the dedicated /api/transfer/sweep endpoint with a
        // SweepBody (toHotWalletAddress + deposit index/address), NOT the refund
        // path. The row's ToAddress carries the hot-wallet destination.
        HttpRequestMessage? observed = null;
        string? capturedBody = null;
        var handler = new RecordingHandler(async (req, _) =>
        {
            observed = req;
            capturedBody = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { txHash = "tx-sweep-1" }),
            };
        });
        var sut = BuildClient(handler);

        var request = new TransferBroadcastRequest(
            BlockchainTransactionId: Guid.NewGuid(),
            Type: BlockchainTransactionType.SWEEP,
            Token: StablecoinType.USDT,
            Amount: 102m,
            ToAddress: "THotWallet000000000000000000000000000",
            DepositIndex: 7,
            DepositAddress: "TDeposit000000000000000000000000000000");

        var result = await sut.BroadcastAsync(request, CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.Success, result.Status);
        Assert.Equal("tx-sweep-1", result.TxHash);
        Assert.NotNull(observed);
        Assert.EndsWith("/api/transfer/sweep", observed!.RequestUri!.ToString());
        Assert.NotNull(capturedBody);
        Assert.Contains("\"toHotWalletAddress\":\"THotWallet000000000000000000000000000\"", capturedBody);
        Assert.Contains("\"depositIndex\":7", capturedBody);
        Assert.Contains("TDeposit000000000000000000000000000000", capturedBody);
        Assert.DoesNotContain("toBuyerAddress", capturedBody);
    }

    [Fact]
    public async Task T160c_RefundFeeSweep_Uses_The_Sweep_Endpoint_And_Carries_Its_Token()
    {
        string? path = null;
        string? body = null;
        var handler = new RecordingHandler(async (req, _) =>
        {
            path = req.RequestUri!.AbsolutePath;
            body = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { txHash = "tx-fee-sweep-1" }),
            };
        });
        var sut = BuildClient(handler);

        var result = await sut.BroadcastAsync(new TransferBroadcastRequest(
            BlockchainTransactionId: Guid.NewGuid(),
            Type: BlockchainTransactionType.REFUND_FEE_SWEEP,
            Token: StablecoinType.USDC,
            Amount: 0.37m,
            ToAddress: "THotWallet000000000000000000000000000",
            DepositIndex: 9,
            DepositAddress: "TDeposit000000000000000000000000000000"), CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.Success, result.Status);
        Assert.Equal("/api/transfer/sweep", path);
        Assert.Contains("\"toHotWalletAddress\":\"THotWallet000000000000000000000000000\"", body);
        Assert.Contains("\"depositIndex\":9", body);
        Assert.Contains("\"amount\":\"0.37\"", body);
        Assert.Contains("\"token\":\"USDC\"", body);
        Assert.DoesNotContain("refundType", body);
    }

    [Fact]
    public async Task Sweep_Throws_When_DepositIndex_Missing()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { txHash = "tx" }),
            }));
        var sut = BuildClient(handler);

        var request = new TransferBroadcastRequest(
            BlockchainTransactionId: Guid.NewGuid(),
            Type: BlockchainTransactionType.SWEEP,
            Token: StablecoinType.USDT,
            Amount: 102m,
            ToAddress: "THotWallet000000000000000000000000000",
            DepositIndex: null,
            DepositAddress: "TDeposit000000000000000000000000000000");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.BroadcastAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task Refund_Throws_When_DepositIndex_Missing()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { txHash = "tx" }),
            }));
        var sut = BuildClient(handler);

        var request = new TransferBroadcastRequest(
            BlockchainTransactionId: Guid.NewGuid(),
            Type: BlockchainTransactionType.EXCESS_REFUND,
            Token: StablecoinType.USDT,
            Amount: 10m,
            ToAddress: "TBuyerSource000000000000000000000000",
            DepositIndex: null,
            DepositAddress: "TDeposit000000000000000000000000000000");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.BroadcastAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task BadRequest_ReturnsInvalidRequest_WithErrorCode()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new
                {
                    error = "INVALID_TRANSFER_AMOUNT",
                    message = "amount has too many decimals",
                    retryable = false,
                }),
            }));
        var sut = BuildClient(handler);

        var result = await sut.BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(),
                BlockchainTransactionType.SELLER_PAYOUT,
                StablecoinType.USDT,
                10m,
                "TSeller00",
                null,
                null),
            CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.InvalidRequest, result.Status);
        Assert.Equal("INVALID_TRANSFER_AMOUNT", result.ErrorCode);
        Assert.Null(result.TxHash);
    }

    [Fact]
    public async Task BadGateway_ReturnsTransientFailure()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = JsonContent.Create(new
                {
                    error = "TRANSFER_BROADCAST_REJECTED",
                    message = "SIGERROR",
                    retryable = true,
                }),
            }));
        var sut = BuildClient(handler);

        var result = await sut.BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(),
                BlockchainTransactionType.SELLER_PAYOUT,
                StablecoinType.USDT,
                10m,
                "TSeller00",
                null,
                null),
            CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.TransientFailure, result.Status);
        Assert.Equal("TRANSFER_BROADCAST_REJECTED", result.ErrorCode);
    }

    [Fact]
    public async Task NetworkException_ReturnsTransientFailure()
    {
        var handler = new RecordingHandler((_, _) =>
            throw new HttpRequestException("connection reset"));
        var sut = BuildClient(handler);

        var result = await sut.BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(),
                BlockchainTransactionType.SELLER_PAYOUT,
                StablecoinType.USDT,
                10m,
                "TSeller",
                null,
                null),
            CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.TransientFailure, result.Status);
        Assert.Equal("TRANSPORT_FAILURE", result.ErrorCode);
    }

    // ---- T172t (⚠ PARA) — only a connection that was never opened proves nothing was signed ----

    private static readonly TransferBroadcastRequest AnyPayout = new(
        Guid.NewGuid(), BlockchainTransactionType.SELLER_PAYOUT, StablecoinType.USDT, 10m, "TSeller", null, null);

    /// <summary>The real .NET socket stack against a loopback port; <paramref name="answer"/> null = nobody listens.</summary>
    private static async Task<TransferBroadcastResult> BroadcastOverRealSocketAsync(
        Func<TcpClient, Task>? answer, int timeoutSeconds = 30)
    {
        // Under load a short client timeout can end before the request is written. Such an
        // attempt is not the case under test, so it is repeated with more time.
        while (true)
        {
            var (result, requestArrived) = await AttemptOverRealSocketAsync(answer, timeoutSeconds);
            if (answer is null || requestArrived) return result;
            Assert.True(timeoutSeconds < 30, "The request never arrived.");
            timeoutSeconds *= 4;
        }
    }

    private static async Task<(TransferBroadcastResult Result, bool RequestArrived)> AttemptOverRealSocketAsync(
        Func<TcpClient, Task>? answer, int timeoutSeconds)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var clientDone = new CancellationTokenSource();
        var served = Task.FromResult(false);
        if (answer is null)
        {
            listener.Stop();
        }
        else
        {
            served = Task.Run(async () =>
            {
                TcpClient peer;
                try
                {
                    peer = await listener.AcceptTcpClientAsync(clientDone.Token);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                using (peer)
                {
                    // The request has arrived before the peer misbehaves.
                    if (await ReadOrZeroAsync(peer, clientDone.Token) == 0) return false;
                    await answer(peer);
                    return true;
                }
            });
        }
        TransferBroadcastResult result;
        using (var http = new HttpClient(new SocketsHttpHandler())
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds),
        })
        {
            var sut = new HttpBlockchainTransferClient(
                BlockchainNetwork.TRON, http, new BlockchainSidecarOptions { BaseUrl = http.BaseAddress.ToString() },
                NullLogger<HttpBlockchainTransferClient>.Instance);
            result = await sut.BroadcastAsync(AnyPayout, CancellationToken.None);
        }
        await clientDone.CancelAsync();
        return (result, await served);
    }

    /// <summary>0 = the client is gone.</summary>
    private static async Task<int> ReadOrZeroAsync(TcpClient peer, CancellationToken cancellationToken = default)
    {
        try
        {
            return await peer.GetStream().ReadAsync(new byte[8192], cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            return 0;
        }
    }

    [Fact]
    public async Task T172t_A_Refused_Connection_Proves_The_Service_Was_Not_Reached()
    {
        var result = await BroadcastOverRealSocketAsync(answer: null);

        Assert.Equal(TransferBroadcastStatus.TransientFailure, result.Status);
        Assert.Equal(HttpBlockchainTransferClient.TransportFailureCode, result.ErrorCode);
        Assert.True(result.ServiceNotReached);
        Assert.True(SingleAttemptSends.ProvesNothingWasSigned(result));
    }

    public enum LostAnswer { Closed, Reset, HalfAnHttpAnswer, TimedOut }

    [Theory]
    [InlineData(LostAnswer.Closed)]
    [InlineData(LostAnswer.Reset)]
    [InlineData(LostAnswer.HalfAnHttpAnswer)]
    [InlineData(LostAnswer.TimedOut)]
    public async Task T172t_An_Answer_Lost_After_The_Request_Arrived_Proves_Nothing(LostAnswer how)
    {
        var result = await BroadcastOverRealSocketAsync(
            async peer =>
            {
                switch (how)
                {
                    case LostAnswer.Reset:
                        peer.Client.LingerState = new LingerOption(true, 0);
                        break;
                    case LostAnswer.HalfAnHttpAnswer:
                        await peer.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Len"u8.ToArray());
                        break;
                    case LostAnswer.TimedOut:
                        // Never answers: only the client's own timeout can end the request.
                        while (await ReadOrZeroAsync(peer) > 0) { }
                        break;
                }
            },
            timeoutSeconds: how == LostAnswer.TimedOut ? 1 : 30);

        Assert.Equal(TransferBroadcastStatus.TransientFailure, result.Status);
        Assert.Equal(HttpBlockchainTransferClient.TransportFailureCode, result.ErrorCode);
        Assert.False(result.ServiceNotReached);
        Assert.False(SingleAttemptSends.ProvesNothingWasSigned(result));
    }

    [Fact]
    public async Task T172t_Only_The_Two_Connect_Errors_Count_As_Not_Reached()
    {
        foreach (var error in Enum.GetValues<HttpRequestError>())
        {
            var result = await BuildClient(new RecordingHandler((_, _) =>
                    throw new HttpRequestException(error, "lost")))
                .BroadcastAsync(AnyPayout, CancellationToken.None);
            Assert.Equal(
                (error, error is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError),
                (error, result.ServiceNotReached));
        }
    }

    [Fact]
    public async Task EmptyBody_OnHttp200_TreatedAsTransientFailure()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
            }));
        var sut = BuildClient(handler);

        var result = await sut.BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(),
                BlockchainTransactionType.SELLER_PAYOUT,
                StablecoinType.USDT,
                10m,
                "TSeller",
                null,
                null),
            CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.TransientFailure, result.Status);
        Assert.Equal("EMPTY_BODY", result.ErrorCode);
    }

    [Fact]
    public async Task GetStatus_Confirmed_When_Confirmations_GE_20_AndSuccess()
    {
        var handler = new RecordingHandler((req, _) =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.EndsWith("/api/transfer/status/tx-hash-001", req.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "tx-hash-001",
                    blockNumber = 1_500_100L,
                    contractRet = "SUCCESS",
                    confirmations = 25,
                }),
            });
        });
        var sut = BuildClient(handler);

        var result = await sut.GetStatusAsync("tx-hash-001", CancellationToken.None);

        Assert.Equal(TransferStatusOutcome.Confirmed, result.Outcome);
        Assert.Equal(1_500_100L, result.BlockNumber);
        Assert.Equal(25, result.Confirmations);
    }

    [Fact]
    public async Task GetStatus_Failed_When_Confirmations_GE_20_AndContractReverted()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "tx-hash-rev",
                    blockNumber = 1_500_100L,
                    contractRet = "REVERT",
                    confirmations = 22,
                }),
            }));
        var sut = BuildClient(handler);

        var result = await sut.GetStatusAsync("tx-hash-rev", CancellationToken.None);

        Assert.Equal(TransferStatusOutcome.Failed, result.Outcome);
        Assert.Equal("REVERT", result.ContractRet);
    }

    // -------------------- T148 — finality is the network's policy --------------------

    [Theory]
    // Ethereum (11 §F8 K5): only an explicit `finalized` counts — a block count
    // far past TRON's 20 does not.
    [InlineData(BlockchainNetwork.ETHEREUM, 120, false, TransferStatusOutcome.Pending)]
    [InlineData(BlockchainNetwork.ETHEREUM, 120, null, TransferStatusOutcome.Pending)]
    [InlineData(BlockchainNetwork.ETHEREUM, 3, true, TransferStatusOutcome.Confirmed)]
    // TRON counts blocks and ignores a `finalized` flag either way.
    [InlineData(BlockchainNetwork.TRON, 20, false, TransferStatusOutcome.Confirmed)]
    [InlineData(BlockchainNetwork.TRON, 19, true, TransferStatusOutcome.Pending)]
    public async Task GetStatus_Applies_The_Networks_Finality_Rule(
        BlockchainNetwork network, int confirmations, bool? finalized, TransferStatusOutcome expected)
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "tx-policy",
                    blockNumber = 1_000L,
                    contractRet = "SUCCESS",
                    confirmations,
                    finalized,
                    realizedFeeSun = 6_400_000L,
                    energyUsageTotal = 64_285L,
                    originEnergyUsage = 0L,
                }),
            }));
        var sut = BuildClient(handler, network: network);

        var result = await sut.GetStatusAsync("tx-policy", CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task GetStatus_Drops_Tron_Resource_Fields_On_Ethereum()
    {
        // SUN and Energy are TRON's receipt vocabulary; an Ethereum answer that
        // happened to carry them must not be recorded as such (T148).
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "0xhash",
                    blockNumber = 1_000L,
                    contractRet = "SUCCESS",
                    confirmations = 64,
                    finalized = true,
                    realizedFeeSun = 6_400_000L,
                    energyUsageTotal = 64_285L,
                    originEnergyUsage = 0L,
                }),
            }));

        var eth = await BuildClient(handler, network: BlockchainNetwork.ETHEREUM)
            .GetStatusAsync("0xhash", CancellationToken.None);
        var tron = await BuildClient(handler, network: BlockchainNetwork.TRON)
            .GetStatusAsync("0xhash", CancellationToken.None);

        Assert.Equal(TransferStatusOutcome.Confirmed, eth.Outcome);
        Assert.Null(eth.RealizedFeeSun);
        Assert.Null(eth.EnergyUsageTotal);
        Assert.Null(eth.OriginEnergyUsage);
        Assert.Equal(6_400_000L, tron.RealizedFeeSun);
        Assert.Equal(64_285L, tron.EnergyUsageTotal);
    }

    // -------------------- T154 — realizedFeeWei --------------------

    [Theory]
    [InlineData("\"9007282507774707\"", "9007282507774707")] // > 2^53: exact
    [InlineData("\"0\"", "0")]
    [InlineData("\"9999999999999999999999999999\"", "9999999999999999999999999999")] // 28 digits
    [InlineData("9007282507774707", null)]   // a JSON number — refused, not rounded
    [InlineData("\"0x1fffffffffffff\"", null)] // hex — refused
    [InlineData("\"-1\"", null)]
    [InlineData("\"1.5\"", null)]
    [InlineData("\"007\"", null)]
    [InlineData("\"99999999999999999999999999999\"", null)] // 29 digits
    [InlineData("null", null)]
    public async Task GetStatus_Ethereum_Reads_RealizedFeeWei_From_A_Decimal_String_Only(
        string rawJson, string? expected)
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"txHash\":\"0xhash\",\"blockNumber\":1000,\"contractRet\":\"SUCCESS\",\"finalized\":true,\"realizedFeeWei\":"
                    + rawJson + "}",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            }));

        var eth = await BuildClient(handler, network: BlockchainNetwork.ETHEREUM)
            .GetStatusAsync("0xhash", CancellationToken.None);

        // A bad fee value never makes a final transfer unreadable.
        Assert.Equal(TransferStatusOutcome.Confirmed, eth.Outcome);
        Assert.Equal(
            expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            eth.RealizedFeeWei);
    }

    [Theory]
    // T152 düzeltme turu 2 (M31) — a final Ethereum receipt with status 1 but
    // without the Transfer event the send asked for is not a payment: the
    // service reports NO_TRANSFER_LOG and the row must become FAILED, never
    // CONFIRMED (no PayoutCompletedEvent).
    [InlineData("NO_TRANSFER_LOG", TransferStatusOutcome.Failed)]
    [InlineData("REVERT", TransferStatusOutcome.Failed)]
    [InlineData("SUCCESS", TransferStatusOutcome.Confirmed)]
    public async Task GetStatus_Ethereum_Only_SUCCESS_Is_Confirmed(
        string contractRet, TransferStatusOutcome expected)
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "0xhash",
                    blockNumber = 1_000L,
                    contractRet,
                    confirmations = 13,
                    finalized = true,
                    realizedFeeWei = "1",
                }),
            }));

        var eth = await BuildClient(handler, network: BlockchainNetwork.ETHEREUM)
            .GetStatusAsync("0xhash", CancellationToken.None);

        Assert.Equal(expected, eth.Outcome);
        Assert.Equal(contractRet, eth.ContractRet);
    }

    // -------------------- T160c düzeltme turu — platform spend + price --------------------

    [Theory]
    [InlineData("\"373566002534490\"", "\"2444.861904\"", "373566002534490", "2444.861904")]
    [InlineData("\"0\"", "\"0.5\"", "0", "0.5")]
    [InlineData("373566002534490", "2444.861904", null, null)] // JSON numbers — refused
    [InlineData("\"-1\"", "\"-2444.86\"", null, null)]
    [InlineData("\"1.5\"", "\"0\"", null, null)]
    [InlineData("\"7\"", "\"1.1234567\"", "7", null)]         // a 7th decimal is not this contract's price
    [InlineData("null", "null", null, null)]
    public async Task GetStatus_Ethereum_Reads_The_Platform_Spend_And_The_Price_Or_Records_Nothing(
        string spendJson, string priceJson, string? spend, string? price)
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"txHash\":\"0xhash\",\"blockNumber\":1000,\"contractRet\":\"SUCCESS\",\"finalized\":true,"
                    + "\"realizedFeeWei\":\"152417000000000\",\"platformSpendWei\":" + spendJson
                    + ",\"nativePriceUsdt\":" + priceJson + "}",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            }));

        var eth = await BuildClient(handler, network: BlockchainNetwork.ETHEREUM)
            .GetStatusAsync("0xhash", CancellationToken.None);

        // Measurement only: a bad value never makes a final transfer unreadable.
        Assert.Equal(TransferStatusOutcome.Confirmed, eth.Outcome);
        Assert.Equal(152_417_000_000_000m, eth.RealizedFeeWei);
        Assert.Equal(spend is null ? null : decimal.Parse(spend, System.Globalization.CultureInfo.InvariantCulture), eth.PlatformSpendWei);
        Assert.Equal(price is null ? null : decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), eth.NativePriceUsdt);
    }

    [Fact]
    public async Task GetStatus_Tron_Reads_The_Price_But_Never_A_Wei_Spend()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"txHash\":\"abc\",\"blockNumber\":1000,\"contractRet\":\"SUCCESS\",\"confirmations\":25,"
                    + "\"realizedFeeSun\":0,\"platformSpendWei\":\"5\",\"nativePriceUsdt\":\"0.331300\"}",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            }));

        var tron = await BuildClient(handler, network: BlockchainNetwork.TRON)
            .GetStatusAsync("abc", CancellationToken.None);

        Assert.Equal(TransferStatusOutcome.Confirmed, tron.Outcome);
        Assert.Null(tron.PlatformSpendWei);
        Assert.Equal(0.3313m, tron.NativePriceUsdt);
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON, "8438350", 8_438_350L)]
    [InlineData(BlockchainNetwork.TRON, "0", 0L)]
    [InlineData(BlockchainNetwork.TRON, "\"8438350\"", null)] // a string — not recorded
    [InlineData(BlockchainNetwork.TRON, "-1", null)]
    [InlineData(BlockchainNetwork.TRON, "1.5", null)]
    [InlineData(BlockchainNetwork.ETHEREUM, "8438350", null)]  // only TRON reports it with the broadcast
    public async Task Broadcast_Reads_Platform_Spend_Sun_Without_Ever_Failing_A_Sent_Transfer(
        BlockchainNetwork network, string spendJson, long? expected)
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"txHash\":\"tx-sweep-9\",\"delegationMode\":\"burn\",\"platformSpendSun\":" + spendJson + "}",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            }));

        var result = await BuildClient(handler, network: network).BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(), BlockchainTransactionType.SWEEP, StablecoinType.USDT, 10m,
                "THot", 7, "TDeposit"),
            CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.Success, result.Status);
        Assert.Equal("tx-sweep-9", result.TxHash);
        Assert.Equal(expected, result.PlatformSpendSun);
    }

    [Fact]
    public async Task GetStatus_Tron_Ignores_RealizedFeeWei()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "abc",
                    blockNumber = 1_000L,
                    contractRet = "SUCCESS",
                    confirmations = 25,
                    realizedFeeWei = "123",
                }),
            }));

        var tron = await BuildClient(handler, network: BlockchainNetwork.TRON)
            .GetStatusAsync("abc", CancellationToken.None);

        Assert.Equal(TransferStatusOutcome.Confirmed, tron.Outcome);
        Assert.Null(tron.RealizedFeeWei);
    }

    [Theory]
    [InlineData(BlockchainNetwork.TRON, "TRON")]
    [InlineData(BlockchainNetwork.ETHEREUM, "ETHEREUM")]
    public async Task Broadcast_Body_Names_The_Clients_Network(BlockchainNetwork network, string wire)
    {
        string? body = null;
        var handler = new RecordingHandler(async (req, _) =>
        {
            body = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { txHash = "tx" }),
            };
        });

        await BuildClient(handler, network: network).BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(), BlockchainTransactionType.SELLER_PAYOUT, StablecoinType.USDT,
                1m, "TSeller000000000000000000000000000000", null, null),
            CancellationToken.None);

        Assert.Contains($"\"network\":\"{wire}\"", body);
    }

    [Fact]
    public async Task GetStatus_Pending_When_Confirmations_LT_20()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "tx-pending",
                    blockNumber = (long?)null,
                    contractRet = (string?)null,
                    confirmations = 5,
                }),
            }));
        var sut = BuildClient(handler);

        var result = await sut.GetStatusAsync("tx-pending", CancellationToken.None);

        Assert.Equal(TransferStatusOutcome.Pending, result.Outcome);
    }

    [Fact]
    public async Task GetStatus_KeepsTheChainReadBudget_OnAClientSizedForBroadcasts()
    {
        // The named client's timeout is the broadcast budget (300 s — it waits
        // for blocks). A status read must still give up on its own, shorter
        // budget: TimeoutSeconds 1 → 3 s. Without that, the handler below
        // answers after 20 s and the stuck read looks like a confirmation.
        var handler = new RecordingHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "tx-slow",
                    blockNumber = 1L,
                    contractRet = "SUCCESS",
                    confirmations = 25,
                }),
            };
        });
        var sut = BuildClient(handler, timeoutSeconds: 1);

        var result = await sut.GetStatusAsync("tx-slow", CancellationToken.None);

        Assert.Equal(TransferStatusOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task GetStatus_Unavailable_On_Non200()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var sut = BuildClient(handler);

        var result = await sut.GetStatusAsync("tx-anything", CancellationToken.None);

        Assert.Equal(TransferStatusOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task InternalKey_Header_IsSet_OnBroadcast_AndStatus()
    {
        var headers = new List<string?>();
        var handler = new RecordingHandler((req, _) =>
        {
            headers.Add(req.Headers.TryGetValues("X-Internal-Key", out var values)
                ? string.Join(",", values)
                : null);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "tx-key",
                    blockNumber = 1L,
                    contractRet = "SUCCESS",
                    confirmations = 20,
                }),
            });
        });
        var sut = BuildClient(handler, internalKey: "super-secret-shared");

        await sut.BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(),
                BlockchainTransactionType.SELLER_PAYOUT,
                StablecoinType.USDT,
                1m,
                "TX",
                null,
                null),
            CancellationToken.None);
        await sut.GetStatusAsync("tx-key", CancellationToken.None);

        Assert.Equal(2, headers.Count);
        Assert.All(headers, h => Assert.Equal("super-secret-shared", h));
    }

    // -------------------- T152 — Ethereum sends: cap, refund type, deferral, row-specific 4xx --------------------

    [Theory]
    [InlineData(BlockchainTransactionType.SELLER_PAYOUT, "api/transfer/payout")]
    [InlineData(BlockchainTransactionType.SWEEP, "api/transfer/sweep")]
    [InlineData(BlockchainTransactionType.REFUND_FEE_SWEEP, "api/transfer/sweep")]
    [InlineData(BlockchainTransactionType.BUYER_REFUND, "api/transfer/refund")]
    public async Task Fee_Cap_Travels_In_The_Body_When_Set_And_Is_Omitted_Otherwise(
        BlockchainTransactionType type, string path)
    {
        var bodies = new List<string>();
        var handler = new RecordingHandler(async (req, _) =>
        {
            Assert.EndsWith(path, req.RequestUri!.ToString());
            bodies.Add(await req.Content!.ReadAsStringAsync());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { txHash = "0xa" }) };
        });
        var sut = BuildClient(handler, network: BlockchainNetwork.ETHEREUM);
        TransferBroadcastRequest Request(decimal? cap) => new(
            Guid.NewGuid(), type, StablecoinType.USDT, 10m, "0x1111111111111111111111111111111111111111",
            type == BlockchainTransactionType.SELLER_PAYOUT ? null : 3,
            type == BlockchainTransactionType.SELLER_PAYOUT ? null : "0x2222222222222222222222222222222222222222",
            cap);

        await sut.BroadcastAsync(Request(0.5m), CancellationToken.None);
        await sut.BroadcastAsync(Request(null), CancellationToken.None);

        Assert.Contains("\"feeCapUsd\":\"0.5\"", bodies[0]);
        Assert.DoesNotContain("feeCapUsd", bodies[1]);
    }

    [Fact]
    public async Task Refund_Body_Names_Its_Refund_Type()
    {
        string? body = null;
        var handler = new RecordingHandler(async (req, _) =>
        {
            body = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { txHash = "0xa" }) };
        });

        await BuildClient(handler, network: BlockchainNetwork.ETHEREUM).BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(), BlockchainTransactionType.WRONG_TOKEN_REFUND, StablecoinType.USDC, 7m,
                "0x1111111111111111111111111111111111111111", 3, "0x2222222222222222222222222222222222222222"),
            CancellationToken.None);

        Assert.Contains("\"refundType\":\"WRONG_TOKEN_REFUND\"", body);
    }

    [Fact]
    public async Task A_Deferred_Answer_Is_Deferred_Not_A_Transient_Failure()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = JsonContent.Create(new
                {
                    error = "FEE_ABOVE_CAP",
                    message = "above cap",
                    deferred = true,
                    retryable = true,
                    waitingSince = "2026-10-18T09:00:00.000Z",
                }),
            }));

        var result = await BuildClient(handler, network: BlockchainNetwork.ETHEREUM).BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(), BlockchainTransactionType.SELLER_PAYOUT, StablecoinType.USDT, 1m,
                "0x1111111111111111111111111111111111111111", null, null, 0.5m),
            CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.Deferred, result.Status);
        Assert.Equal("FEE_ABOVE_CAP", result.ErrorCode);
        Assert.Contains("2026-10-18T09:00:00", result.ErrorMessage);
    }

    [Fact]
    public async Task A_503_Without_The_Deferred_Flag_Stays_A_Transient_Failure()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = JsonContent.Create(new { error = "NOT_IMPLEMENTED", retryable = true }),
            }));

        var result = await BuildClient(handler, network: BlockchainNetwork.ETHEREUM).BroadcastAsync(
            new TransferBroadcastRequest(
                Guid.NewGuid(), BlockchainTransactionType.SELLER_PAYOUT, StablecoinType.USDT, 1m,
                "0x1111111111111111111111111111111111111111", null, null),
            CancellationToken.None);

        Assert.Equal(TransferBroadcastStatus.TransientFailure, result.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, TransferStatusOutcome.Rejected)]
    [InlineData(HttpStatusCode.NotFound, TransferStatusOutcome.Rejected)]
    [InlineData(HttpStatusCode.Conflict, TransferStatusOutcome.Rejected)]
    [InlineData(HttpStatusCode.Unauthorized, TransferStatusOutcome.Unavailable)]
    [InlineData(HttpStatusCode.Forbidden, TransferStatusOutcome.Unavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, TransferStatusOutcome.Unavailable)]
    [InlineData(HttpStatusCode.BadGateway, TransferStatusOutcome.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, TransferStatusOutcome.Unavailable)]
    public async Task GetStatus_A_Row_Specific_4xx_Is_Rejected_The_Rest_Unavailable(
        HttpStatusCode code, TransferStatusOutcome expected)
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(code)));

        var result = await BuildClient(handler, network: BlockchainNetwork.ETHEREUM)
            .GetStatusAsync("0xabc", CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task GetStatus_Passes_On_The_Hash_The_Service_Reports()
    {
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    txHash = "0xreplacement",
                    blockNumber = 10L,
                    contractRet = "SUCCESS",
                    confirmations = 2,
                    finalized = true,
                }),
            }));

        var result = await BuildClient(handler, network: BlockchainNetwork.ETHEREUM)
            .GetStatusAsync("0xoriginal", CancellationToken.None);

        Assert.Equal(TransferStatusOutcome.Confirmed, result.Outcome);
        Assert.Equal("0xreplacement", result.TxHash);
    }

    private static HttpBlockchainTransferClient BuildClient(
        HttpMessageHandler handler, string internalKey = "", int timeoutSeconds = 5,
        BlockchainNetwork network = BlockchainNetwork.TRON)
    {
        var sidecarOptions = new BlockchainSidecarOptions
        {
            BaseUrl = SidecarBaseUrl,
            InternalKey = internalKey,
            TimeoutSeconds = timeoutSeconds,
        };
        // Wired as TransactionsModule wires it: the client timeout is the
        // broadcast budget.
        var http = new HttpClient(handler)
        {
            BaseAddress = new Uri(SidecarBaseUrl),
            Timeout = sidecarOptions.ResolveTransferTimeout(),
        };
        return new HttpBlockchainTransferClient(
            network, http, sidecarOptions, NullLogger<HttpBlockchainTransferClient>.Instance);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
    }
}
