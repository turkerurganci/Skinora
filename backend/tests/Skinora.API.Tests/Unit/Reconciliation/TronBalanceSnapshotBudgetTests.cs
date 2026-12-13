using Skinora.Shared.Blockchain;
using Skinora.Transactions.Application.PaymentAddresses;

namespace Skinora.API.Tests.Unit.Reconciliation;

/// <summary>
/// T172k — one TRON balance chunk must finish inside the budget its request
/// runs under. The TRON service reads an address with sequential TronGrid round
/// trips: the account (<c>GET /v1/accounts/{address}</c>) and, for a token the
/// account's TRC-20 list lacks, that token's <c>balanceOf</c>
/// (<c>triggerconstantcontract</c>; the tokens of one address in parallel —
/// <c>sidecar-blockchain/src/tron/TronGridClient.ts</c> <c>getAccountBalances</c>).
/// An unactivated deposit — every deposit until its sweep — has no list, so it
/// costs two round trips.
/// </summary>
/// <remarks>
/// Round-trip time measured on Nile 2026-12-13 from the development machine:
/// 0.70–0.83 s per call (account and balanceOf alike), 1.18 s for a
/// two-address request (one unactivated, one activated). The constant below
/// rounds up to 1 s. Before T172k TRON was one request for the whole round
/// (up to 98 deposits + hot + cold): already ≈ 80 s at one round trip per
/// address, past the budget — the chunk fixes that too.
/// The 21 s worst case leaves out 429 back-off (per call 0.25 + 0.5 + 1 s):
/// under sustained 429 a chunk runs past its budget, the chunk times out, the
/// round fails (fail closed) and <c>tron-quota-rejections</c> fires.
/// </remarks>
[Trait("Category", "Unit")]
public sealed class TronBalanceSnapshotBudgetTests
{
    /// <summary>One TronGrid round trip, rounded up from the 0.83 s measured maximum.</summary>
    private static readonly TimeSpan RoundTrip = TimeSpan.FromSeconds(1);

    /// <summary>Account read + one parallel batch of balanceOf reads (unactivated deposit).</summary>
    private const int RoundTripsPerUnactivatedAddress = 2;

    /// <summary>The solid block read once per request (<c>getnowblock</c>).</summary>
    private const int RoundTripsPerRequest = 1;

    [Fact]
    public void T172k_A_Tron_Balance_Chunk_Of_Unswept_Deposits_Fits_The_Chain_Read_Budget()
    {
        var chunk = BlockchainNetworkPolicy.Tron.BalanceSnapshotChunkSize;
        Assert.Equal(10, chunk);

        var worstCase = WorstCase(chunk!.Value);
        var chainReadBudget = new BlockchainSidecarOptions().ResolveChainReadTimeout();

        Assert.Equal(TimeSpan.FromSeconds(21), worstCase);
        Assert.Equal(TimeSpan.FromSeconds(30), chainReadBudget);
        Assert.True(worstCase < chainReadBudget,
            $"A {chunk}-address TRON chunk needs up to {worstCase.TotalSeconds:0.##} s; the chain-read budget is {chainReadBudget.TotalSeconds:0.##} s.");

        // Why a chunk at all: the pre-T172k single request (98 deposits + hot
        // + cold) does not fit, and 20 addresses would not either.
        Assert.True(WorstCase(100) > chainReadBudget);
        Assert.True(WorstCase(20) > chainReadBudget);
    }

    private static TimeSpan WorstCase(int addresses) =>
        RoundTrip * ((addresses * RoundTripsPerUnactivatedAddress) + RoundTripsPerRequest);
}
