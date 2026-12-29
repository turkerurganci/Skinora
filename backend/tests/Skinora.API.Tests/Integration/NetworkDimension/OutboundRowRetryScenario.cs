using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.API.Outbox;
using Skinora.API.Services.WalletClosures;
using Skinora.API.Tests.Common;
using Skinora.Disputes.Application.Disputes;
using Skinora.Platform.Application.Wallets;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T179 — ortak sahne: T172t'nin gerçek itiraz, karar, iade ve gönderim
/// servisleri, yanına yeniden gönderme aracı ve sorulduğunda cevap veren küçük
/// bir zincir. Ethereum tarafı satır kimliğini hatırlar (gerçek servis gibi):
/// bilinen kimlik eski işlemle cevaplanır, yalnız "geri dönenin yerine" istenirse
/// yeni işlem imzalanır.
/// </summary>
public abstract class OutboundRowRetryScenario : SanctionedDestinationScenario
{
    protected const string Reason = "Kontrat o an duruyordu; bugün açık, satır yeniden gönderilebilir.";

    protected new readonly FakeChain Chain;
    protected User SecondAdmin = null!;

    protected OutboundRowRetryScenario() => Chain = new FakeChain(Clock);

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        SecondAdmin = new User { Id = Guid.NewGuid(), SteamId = "76561198000001791", SteamDisplayName = "T179 Admin 2" };
        context.Set<User>().Add(SecondAdmin);
        await context.SaveChangesAsync();
    }

    protected static string HotWallet(BlockchainNetwork network) =>
        network == BlockchainNetwork.TRON ? TronHot : EvmChecksummed;

    protected FakeBlockchainServiceRegistry Registry(IBlockchainTransferClient? chain = null) =>
        new FakeBlockchainServiceRegistry()
            .With(BlockchainNetwork.TRON, transfers: chain ?? Chain)
            .With(BlockchainNetwork.ETHEREUM, transfers: chain ?? Chain);

    protected OutboundRowRetryService Tool(AppDbContext ctx, IBlockchainTransferClient? chain = null) =>
        new(ctx, Registry(chain), Wallets, Contracts, new ActiveDisputeReader(ctx), Clock,
            NullLogger<OutboundRowRetryService>.Instance);

    protected OutboundRowClosureService ClosureTool(AppDbContext ctx) =>
        new(ctx, Registry(), Wallets, Contracts, Clock, NullLogger<OutboundRowClosureService>.Instance);

    protected async Task<RetryResult> ProposeAsync(Guid rowId, Guid? adminId = null)
    {
        await using var ctx = CreateContext();
        var result = await Tool(ctx).ProposeAsync(adminId ?? Admin.Id, rowId, Reason, "10.0.0.7", CancellationToken.None);
        // AppDbContext stamps CreatedAt from the wall clock; the scene runs on Clock.
        if (result.Value is { } retry)
        {
            await ctx.Set<OutboundRowRetry>().Where(r => r.Id == retry.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.CreatedAt, Clock.GetUtcNow().UtcDateTime));
        }
        return result;
    }

    protected async Task<RetryResult> ApproveRetryAsync(Guid retryId, Guid? adminId = null)
    {
        await using var ctx = CreateContext();
        return await Tool(ctx).ApproveAsync(adminId ?? SecondAdmin.Id, retryId, "10.0.0.8", CancellationToken.None);
    }

    /// <summary>Request, the TRON waiting time, approval.</summary>
    protected async Task ReopenAsync(Guid rowId)
    {
        var proposed = await ProposeAsync(rowId);
        Assert.Null(proposed.Error);
        Clock.Advance(TimeSpan.FromMinutes(12));
        var approved = await ApproveRetryAsync(proposed.Value!.Id);
        Assert.True(approved.Error is null, $"{approved.Error}: {approved.Message}");
    }

    protected new async Task DispatchAsync()
    {
        await using var ctx = CreateContext();
        await Dispatcher(ctx, Chain).ExecuteAsync();
    }

    protected async Task ConfirmAsync()
    {
        await using var ctx = CreateContext();
        await new OutgoingTransferConfirmationJob(
                ctx, Registry(), AlwaysHealthyBlockchainNetworks.Instance, new OutboxService(ctx), Contracts,
                Wallets, Clock, NullLogger<OutgoingTransferConfirmationJob>.Instance)
            .ExecuteAsync();
    }

    /// <summary>
    /// A payout the real dispatcher sent and the chain reverted: FAILED with its
    /// hash, stamped, and — on Ethereum — in the service's journal.
    /// </summary>
    protected async Task<(Transaction Tx, BlockchainTransaction Payout)> SeedRevertedPayoutAsync(
        BlockchainNetwork network)
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(network);
        var payout = await SeedPayoutAsync(tx);
        await SendAndRevertAsync();
        payout = await ReloadRowAsync(payout.Id);
        Assert.Equal(BlockchainTransactionStatus.FAILED, payout.Status);
        Assert.NotNull(payout.TxHash);
        Clock.Advance(TimeSpan.FromMinutes(20));
        return (tx, payout);
    }

    protected async Task SendAndRevertAsync()
    {
        Chain.NextResult = "REVERT";
        await DispatchAsync();
        Chain.NextResult = "SUCCESS";
        await ConfirmAsync();
    }

    protected async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var ctx = CreateContext();
        return await read(ctx);
    }

    protected Task<List<JsonElement>> AuditValuesAsync(AuditAction action) => ReadAsync(async ctx =>
        (await ctx.Set<AuditLog>().AsNoTracking().Where(a => a.Action == action).OrderBy(a => a.Id)
            .Select(a => a.NewValue).ToListAsync())
        .Select(v => JsonSerializer.Deserialize<JsonElement>(v!)).ToList());

    /// <summary>A refused step: this error, its code in the audit log once more than before, the row untouched.</summary>
    protected async Task AssertRefusedAsync(
        RetryError expected, BlockchainTransaction row, Func<Task<RetryResult>> step, bool audited = true,
        string label = "")
    {
        var before = Snapshot(await ReloadRowAsync(row.Id));
        var audits = (await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_REFUSED)).Count;

        var result = await step();

        Assert.True(result.Error == expected, $"{label} expected {expected}, got {result.Error}: {result.Message}");
        Assert.Equal(before, Snapshot(await ReloadRowAsync(row.Id)));
        var after = await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_REFUSED);
        Assert.Equal(audits + (audited ? 1 : 0), after.Count);
        if (audited) Assert.Equal(RetryErrorCodes.Of(expected), after[^1].GetProperty("code").GetString());
    }

    private static string Snapshot(BlockchainTransaction b) => string.Join('|',
        b.Status, b.TxHash, b.DispatchStartedAt?.Ticks, b.RetryCount, b.ConfirmationCount, b.BlockNumber, b.ErrorMessage,
        b.NextAttemptAt?.Ticks, b.ApprovedAt?.Ticks);

    /// <summary>The process ended while the service was sending.</summary>
    protected sealed class BackendDiedException() : Exception("the backend died");

    /// <summary>The documented change of a hot wallet: the backend and the service both use the new one.</summary>
    protected void ChangeHotWallet(BlockchainNetwork network, string address)
    {
        Chain.ServiceWallets[network] = address;
        ChangeBackendWallet(network, address);
    }

    protected void ChangeBackendWallet(BlockchainNetwork network, string? address)
    {
        if (network == BlockchainNetwork.TRON) Wallets.HotWalletAddress = address;
        else Wallets.Pairs[network] = new PlatformWalletAddresses(network, address, null);
    }

    /// <summary>One transfer on the fake chain.</summary>
    protected sealed record ChainTransfer(
        string Hash, BlockchainNetwork Network, string From, string To, decimal Amount, StablecoinType Token,
        string Result, DateTime At, bool Final = true);

    /// <summary>
    /// A chain that remembers, behind the interface the backend uses. Answers the
    /// status, verify, search and journal reads from the same list of transfers.
    /// </summary>
    protected sealed class FakeChain(TimeProvider clock) : IBlockchainTransferClient
    {
        private readonly object _gate = new();
        private readonly List<TransferBroadcastRequest> _requests = [];
        private readonly List<ChainTransfer> _transfers = [];
        private readonly Dictionary<Guid, List<string>> _journal = [];

        /// <summary>What a newly signed transaction ends as.</summary>
        public string NextResult { get; set; } = "SUCCESS";

        /// <summary>The hot wallet the service signs with, once it is no longer the first one.</summary>
        public Dictionary<BlockchainNetwork, string> ServiceWallets { get; } = [];

        /// <summary>What happens to the answer of a send that reached the chain: nothing, "died" or "lost".</summary>
        public string? Cut { get; set; }

        /// <summary>Every request the dispatcher made.</summary>
        public IReadOnlyList<TransferBroadcastRequest> Requests
        {
            get { lock (_gate) return _requests.ToList(); }
        }

        /// <summary>Every transaction that is on the chain.</summary>
        public IReadOnlyList<ChainTransfer> Transfers
        {
            get { lock (_gate) return _transfers.ToList(); }
        }

        public IEnumerable<ChainTransfer> Succeeded => Transfers.Where(t => t.Result == "SUCCESS");

        // What a test may put between the backend and the chain.
        public TransferBroadcastResult? BroadcastRefusal { get; set; }
        public Func<string, TransferStatusResult?>? StatusOverride { get; set; }
        public TransferVerifyOutcome? VerifyOverride { get; set; }
        public bool SearchUnavailable { get; set; }
        public DateTime? CompleteUntil { get; set; }
        /// <summary>Accounts whose list ends earlier than the others'.</summary>
        public Dictionary<string, DateTime> CompleteUntilOf { get; } = [];
        public SigningRecordResult? JournalOverride { get; set; }
        public bool JournalUnavailable { get; set; }
        public Func<Task>? DuringRead { get; set; }
        public List<TransferSearchRequest> Searches { get; } = [];

        public ChainTransfer Put(
            BlockchainNetwork network, string from, string to, decimal amount,
            StablecoinType token = StablecoinType.USDT, string result = "SUCCESS", DateTime? at = null)
        {
            var transfer = new ChainTransfer(
                Hash(network), network, from, to, amount, token, result, at ?? clock.GetUtcNow().UtcDateTime);
            lock (_gate) _transfers.Add(transfer);
            return transfer;
        }

        /// <summary>The signing record of a row as the Ethereum service would have kept it.</summary>
        public void Journal(Guid rowId, params string[] hashes)
        {
            lock (_gate) _journal[rowId] = [.. hashes];
        }

        public async Task<TransferBroadcastResult> BroadcastAsync(
            TransferBroadcastRequest request, CancellationToken cancellationToken)
        {
            await Task.Yield();
            lock (_gate)
            {
                _requests.Add(request);
                if (BroadcastRefusal is { } refusal) return refusal;
                var network = request.ToAddress.StartsWith("0x", StringComparison.Ordinal)
                    ? BlockchainNetwork.ETHEREUM
                    : BlockchainNetwork.TRON;
                if (network == BlockchainNetwork.ETHEREUM
                    && _journal.TryGetValue(request.BlockchainTransactionId, out var signed)
                    && signed[^1] != request.ReplacesRevertedTxHash)
                {
                    return new TransferBroadcastResult(TransferBroadcastStatus.Success, signed[^1], null, null);
                }
                var signer = request.DepositAddress ?? ServiceWallets.GetValueOrDefault(network, HotWallet(network));
                if (request.ExpectedFromAddress is { } expected
                    && !string.Equals(expected, signer, StringComparison.OrdinalIgnoreCase))
                {
                    return new TransferBroadcastResult(
                        TransferBroadcastStatus.Deferred, null, "HOT_WALLET_MISMATCH", "nothing signed");
                }
                var hash = Hash(network);
                _transfers.Add(new ChainTransfer(
                    hash, network, signer, request.ToAddress, request.Amount,
                    request.Token, NextResult, clock.GetUtcNow().UtcDateTime));
                if (network == BlockchainNetwork.ETHEREUM)
                {
                    if (!_journal.ContainsKey(request.BlockchainTransactionId)) _journal[request.BlockchainTransactionId] = [];
                    _journal[request.BlockchainTransactionId].Add(hash);
                }
                if (Cut == "died") throw new BackendDiedException();
                if (Cut == "lost")
                    return new TransferBroadcastResult(TransferBroadcastStatus.TransientFailure, null, "TRANSPORT_FAILURE", "no answer");
                return new TransferBroadcastResult(TransferBroadcastStatus.Success, hash, null, null);
            }
        }

        public Task<TransferStatusResult> GetStatusAsync(string txHash, CancellationToken cancellationToken) =>
            GetStatusAsync(txHash, null, cancellationToken);

        public async Task<TransferStatusResult> GetStatusAsync(
            string txHash, TransferStatusExpectation? expected, CancellationToken cancellationToken)
        {
            if (DuringRead is not null) await DuringRead();
            if (StatusOverride?.Invoke(txHash) is { } answer) return answer;
            var found = Transfers.SingleOrDefault(t => t.Hash == txHash);
            if (found is null) return new(TransferStatusOutcome.Rejected, null, null, null, "TRANSFER_NOT_FOUND");
            if (!found.Final) return new(TransferStatusOutcome.Pending, null, null, null, null);
            return found.Result == "SUCCESS"
                ? new(TransferStatusOutcome.Confirmed, 100, 25, "SUCCESS", null, TxHash: txHash)
                : new(TransferStatusOutcome.Failed, 100, 25, found.Result, null, TxHash: txHash);
        }

        public Task<TransferVerifyResult> VerifyTransferAsync(
            TransferVerifyRequest request, CancellationToken cancellationToken)
        {
            if (VerifyOverride is { } forced) return Task.FromResult(new TransferVerifyResult(forced, 100));
            var found = Transfers.SingleOrDefault(t => t.Hash == request.TxHash);
            var outcome = found is null ? TransferVerifyOutcome.NotFound
                : found.Result != "SUCCESS" ? TransferVerifyOutcome.Reverted
                : Matches(found, request.Token, request.From!, request.To, request.Amount) ? TransferVerifyOutcome.Match
                : TransferVerifyOutcome.NoMatchingTransfer;
            return Task.FromResult(new TransferVerifyResult(outcome, 100));
        }

        public Task<TransferSearchResult?> SearchTransfersAsync(
            TransferSearchRequest request, CancellationToken cancellationToken)
        {
            Searches.Add(request);
            if (SearchUnavailable) return Task.FromResult<TransferSearchResult?>(null);
            var hashes = Succeeded
                .Where(t => t.Network == BlockchainNetwork.TRON && t.At >= request.Since
                    && Matches(t, request.Token, request.From, request.To, request.Amount))
                .Select(t => t.Hash)
                .ToList();
            return Task.FromResult<TransferSearchResult?>(new TransferSearchResult(
                hashes, CompleteUntilOf.TryGetValue(request.From, out var ends)
                    ? ends
                    : CompleteUntil ?? clock.GetUtcNow().UtcDateTime.AddMinutes(-1)));
        }

        public Task<SigningRecordResult?> ReadSigningRecordAsync(
            Guid blockchainTransactionId, string fromAddress, CancellationToken cancellationToken)
        {
            if (JournalUnavailable) return Task.FromResult<SigningRecordResult?>(null);
            if (JournalOverride is not null) return Task.FromResult<SigningRecordResult?>(JournalOverride);
            lock (_gate)
            {
                SigningRecord? record = null;
                if (_journal.TryGetValue(blockchainTransactionId, out var hashes))
                {
                    var last = _transfers.SingleOrDefault(t => t.Hash == hashes[^1]);
                    record = new SigningRecord([hashes[^1]], false, last is { Final: true } && last.Result != "SUCCESS");
                }
                return Task.FromResult<SigningRecordResult?>(new SigningRecordResult(record, 5, 5, 5, 0));
            }
        }

        private static bool Matches(ChainTransfer t, StablecoinType token, string from, string to, decimal amount) =>
            t.Token == token && t.Amount == amount
            && string.Equals(t.From, from, StringComparison.OrdinalIgnoreCase)
            && string.Equals(t.To, to, StringComparison.OrdinalIgnoreCase);
    }
}
