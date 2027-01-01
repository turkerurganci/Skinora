using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skinora.Payments.Domain.Entities;
using Skinora.Platform.Application.Wallets;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Services.WalletClosures;

/// <summary>Why the tool says no, and — for the evidence checks — what it saw.</summary>
internal sealed record RetryRefusal(RetryError Error, string Message, string? Detail = null);

/// <summary>
/// T179 (⚠ PARA) — reads, outside the platform's own records, the proof that a
/// <c>FAILED</c> row never moved money (07 §9.37). Read at the request and again
/// at the approval. Everything that is not a clear proof is a refusal: an
/// unanswered read, a partial answer, two answers that disagree.
/// </summary>
/// <remarks>
/// <para>
/// <b>The hash alone is not enough.</b> A row keeps one hash, but before T172t a
/// TRON row could be signed more than once: the first attempt left, its answer
/// was lost, the second one reverted. The service has no memory, so only the
/// chain can tell — hence the search for a transfer no record owns, on every
/// TRON row, whatever stamps it carries.
/// </para>
/// <para>
/// <b>Ethereum needs no search.</b> Its service signs one nonce per row id and
/// keeps the signature; what the journal holds for the row, and whether the
/// journal accounts for every nonce the account used, answers the same question.
/// Both are asked of every row: a journal that came back from an old backup
/// shows the signature before the last one, and that it reverted says nothing
/// about the one that is missing (doğrulama tur 1, bulgu 1).
/// </para>
/// </remarks>
internal sealed class OutboundRetryEvidenceReader
{
    /// <summary>
    /// Time the chain must be final past the row's last possible attempt.
    /// A TRON transaction expires 60 s after signing; the rest is margin for the
    /// clocks and a lagging node (DEPLOY_RUNBOOK §S uses the same 10 minutes).
    /// </summary>
    public static readonly TimeSpan SettleMargin = TimeSpan.FromMinutes(10);

    /// <summary>The search starts this much before the row, for clocks that disagree.</summary>
    public static readonly TimeSpan SearchMargin = TimeSpan.FromHours(1);

    /// <summary>
    /// Receipt results that mean the call was undone as a whole. Everything else
    /// (<c>UNKNOWN</c>, <c>DEFAULT</c>, the Ethereum service's
    /// <c>NO_TRANSFER_LOG</c>, a missing value) proves nothing.
    /// </summary>
    private static readonly IReadOnlySet<string> TronReverted = new HashSet<string>(StringComparer.Ordinal)
    {
        "REVERT", "BAD_JUMP_DESTINATION", "OUT_OF_MEMORY", "PRECOMPILED_CONTRACT", "STACK_TOO_SMALL",
        "STACK_TOO_LARGE", "ILLEGAL_OPERATION", "STACK_OVERFLOW", "OUT_OF_ENERGY", "OUT_OF_TIME",
        "JVM_STACK_OVER_FLOW", "TRANSFER_FAILED", "INVALID_CODE",
    };

    private static readonly IReadOnlySet<string> EthereumReverted =
        new HashSet<string>(StringComparer.Ordinal) { "REVERT" };

    /// <summary>Hashes written into the evidence; the column holds 4,000 characters.</summary>
    private const int MaxListedHashes = 10;

    private readonly AppDbContext _db;
    private readonly IBlockchainServiceRegistry _services;
    private readonly IPlatformWalletAddressProvider _walletAddresses;

    public OutboundRetryEvidenceReader(
        AppDbContext db, IBlockchainServiceRegistry services, IPlatformWalletAddressProvider walletAddresses)
    {
        _db = db;
        _services = services;
        _walletAddresses = walletAddresses;
    }

    /// <param name="row">The row, as just read.</param>
    /// <param name="expected">What the row moves on chain.</param>
    /// <param name="chainToken">The token of that transfer.</param>
    /// <param name="settledSince">
    /// The row could not have been sent after this moment: at the request its own
    /// stamps, at the approval the request itself (the row was FAILED then and
    /// has not changed since).
    /// </param>
    /// <returns>The evidence as JSON, or the refusal.</returns>
    public async Task<(string? Evidence, RetryRefusal? Refusal)> ReadAsync(
        BlockchainTransaction row,
        TransferStatusExpectation expected,
        StablecoinType chainToken,
        DateTime settledSince,
        DateTime now,
        CancellationToken cancellationToken)
    {
        object? hash = null;
        if (row.TxHash is not null)
        {
            var (evidence, refusal) = await ReadHashAsync(row, row.TxHash, expected, chainToken, cancellationToken);
            if (refusal is not null) return (null, refusal);
            hash = evidence;
        }

        object? search = null;
        object? journal = null;
        switch (row.Network)
        {
            case BlockchainNetwork.TRON:
                {
                    var (evidence, refusal) = await SearchAsync(row, expected, chainToken, settledSince, cancellationToken);
                    if (refusal is not null) return (null, refusal);
                    search = evidence;
                    break;
                }
            case BlockchainNetwork.ETHEREUM:
                {
                    var (evidence, refusal) = await ReadJournalAsync(row, expected, cancellationToken);
                    if (refusal is not null) return (null, refusal);
                    journal = evidence;
                    break;
                }
            default:
                return (null, Unavailable(row.Network));
        }

        return (JsonSerializer.Serialize(new { readAt = now, hash, search, journal }), null);
    }

    // ------------------------------------------------------- the row's own hash

    private async Task<(object? Evidence, RetryRefusal? Refusal)> ReadHashAsync(
        BlockchainTransaction row, string txHash, TransferStatusExpectation expected, StablecoinType chainToken,
        CancellationToken cancellationToken)
    {
        var transfers = _services.Transfers(row.Network);
        var status = await transfers.GetStatusAsync(txHash, expected, cancellationToken);
        switch (status.Outcome)
        {
            case TransferStatusOutcome.Failed:
                break;
            case TransferStatusOutcome.Confirmed:
                return (null, Succeeded(txHash));
            case TransferStatusOutcome.Pending:
                return (null, new RetryRefusal(RetryError.HashNotFinal,
                    "The chain does not show the row's transaction as finalized yet. Try again later.", txHash));
            case TransferStatusOutcome.Rejected:
                return (null, NotFound(row.Network, txHash));
            case TransferStatusOutcome.Unverified:
                return (null, NotReverted(txHash, "the receipt does not match the row"));
            default:
                return (null, Unavailable(row.Network));
        }

        var reverted = row.Network == BlockchainNetwork.TRON ? TronReverted : EthereumReverted;
        if (status.ContractRet is null || !reverted.Contains(status.ContractRet))
            return (null, NotReverted(txHash, status.ContractRet ?? "no result"));
        if (status.TxHash is not null && !string.Equals(status.TxHash, txHash, StringComparison.OrdinalIgnoreCase))
            return (null, NotReverted(txHash, $"the service answered about {status.TxHash}"));

        // A second, separate read that looks at the transaction itself.
        var verify = await transfers.VerifyTransferAsync(
            new TransferVerifyRequest(txHash, chainToken, expected.FromAddress, row.ToAddress, row.Amount),
            cancellationToken);
        return verify.Outcome switch
        {
            TransferVerifyOutcome.Reverted => (new
            {
                txHash,
                result = status.ContractRet,
                blockNumber = status.BlockNumber ?? verify.BlockNumber,
                verified = "REVERTED",
            }, null),
            TransferVerifyOutcome.Match => (null, Succeeded(txHash)),
            TransferVerifyOutcome.NoMatchingTransfer => (null, NotReverted(txHash, "the transaction succeeded")),
            TransferVerifyOutcome.NotFound => (null, NotFound(row.Network, txHash)),
            _ => (null, Unavailable(row.Network)),
        };
    }

    // ------------------------------------------ TRON: a transfer nobody owns

    private async Task<(object? Evidence, RetryRefusal? Refusal)> SearchAsync(
        BlockchainTransaction row, TransferStatusExpectation expected, StablecoinType chainToken,
        DateTime settledSince, CancellationToken cancellationToken)
    {
        var firstAttempt = row.DispatchStartedAt is { } stamp && stamp < row.CreatedAt ? stamp : row.CreatedAt;
        if (row.ErrorMessage?.Contains(OutboundRowClosureService.PostRestoreDuplicateMarker, StringComparison.Ordinal) == true)
        {
            // A restore wrote this row anew, after the payment it repeats: that
            // one can be as old as the transaction itself.
            var opened = await _db.Set<Transaction>()
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(t => t.Id == row.TransactionId)
                .Select(t => t.CreatedAt)
                .SingleAsync(cancellationToken);
            if (opened < firstAttempt) firstAttempt = opened;
        }
        var since = firstAttempt - SearchMargin;
        // The row names the account of its last attempt. Before T172t it may have
        // been signed earlier, from the hot wallet the network had then.
        var senders = new List<string> { expected.FromAddress };
        if (row.Type == BlockchainTransactionType.SELLER_PAYOUT)
        {
            senders.AddRange((await OutboundRowTransferResolver.KnownHotWalletsAsync(
                    _db, _walletAddresses, row.Network, cancellationToken))
                .Where(a => a != expected.FromAddress));
        }
        else if (row.Type == BlockchainTransactionType.BUYER_REFUND)
        {
            senders.AddRange((await OtherRefundSendersAsync(row, cancellationToken))
                .Where(a => a != expected.FromAddress));
        }
        var hashes = new List<string>();
        var completeUntil = DateTime.MaxValue;
        foreach (var sender in senders)
        {
            var found = await _services.Transfers(row.Network).SearchTransfersAsync(
                new TransferSearchRequest(chainToken, sender, row.ToAddress, row.Amount, since), cancellationToken);
            if (found is null) return (null, Unavailable(row.Network));
            hashes.AddRange(found.TxHashes);
            if (found.CompleteUntil < completeUntil) completeUntil = found.CompleteUntil;
        }

        var owned = await OwnedHashesAsync(row, hashes, cancellationToken);
        var unmatched = hashes.Where(h => !owned.Contains(h)).ToList();
        if (unmatched.Count > 0)
        {
            var list = string.Join(", ", unmatched.Take(MaxListedHashes));
            return (null, new RetryRefusal(RetryError.UnmatchedTransferFound,
                $"The chain has {unmatched.Count} successful transfer(s) of this amount from the row's sender (or another hot wallet of the network) to its recipient that no record owns: {list}. The row may already be paid (DEPLOY_RUNBOOK §S).",
                list));
        }

        // Said last: a transfer that was found is the more important answer.
        if (completeUntil < settledSince + SettleMargin)
        {
            return (null, new RetryRefusal(RetryError.EvidenceTooEarly,
                $"The chain is final up to {Utc(completeUntil)}; a send could still land. Try again after {Utc(settledSince + SettleMargin)} (plus a minute for the chain).",
                Utc(completeUntil)));
        }

        return (new
        {
            token = chainToken.ToString(),
            from = expected.FromAddress,
            alsoFrom = senders.Skip(1),
            to = row.ToAddress,
            amount = row.Amount.ToString("0.######", CultureInfo.InvariantCulture),
            since,
            completeUntil,
            ownedTransfers = hashes.Count,
            ownedHashes = hashes.Take(MaxListedHashes),
        }, null);
    }

    /// <summary>
    /// T220 — a buyer refund leaves the deposit or, once it was swept, the hot
    /// wallet. When the sweep was settled between two attempts the row names
    /// only the last account, so the chain is asked about every one of them.
    /// </summary>
    private async Task<IReadOnlyList<string>> OtherRefundSendersAsync(
        BlockchainTransaction row, CancellationToken cancellationToken)
    {
        var hasSweep = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .AnyAsync(b => b.TransactionId == row.TransactionId
                && b.Type == BlockchainTransactionType.SWEEP, cancellationToken);
        if (!hasSweep) return [];

        var senders = (await OutboundRowTransferResolver.KnownHotWalletsAsync(
            _db, _walletAddresses, row.Network, cancellationToken)).ToList();
        if (await OutboundRowTransferResolver.DepositOfAsync(_db, row, cancellationToken) is { } deposit)
            senders.Add(deposit);
        return senders;
    }

    /// <summary>
    /// The hashes another record accounts for: an outbound row that is sent or
    /// being confirmed, or a transfer to the cold wallet. A FAILED row does not
    /// own a transfer that succeeded, and neither does this row.
    /// </summary>
    private async Task<IReadOnlySet<string>> OwnedHashesAsync(
        BlockchainTransaction row, IReadOnlyList<string> hashes, CancellationToken cancellationToken)
    {
        if (hashes.Count == 0) return new HashSet<string>();
        var rows = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.Id != row.Id
                && b.Network == row.Network
                && b.TxHash != null && hashes.Contains(b.TxHash)
                && OutboundRowTransferResolver.OutboundTypes.Contains(b.Type)
                && b.Status != BlockchainTransactionStatus.FAILED)
            .Select(b => b.TxHash!)
            .ToListAsync(cancellationToken);
        var cold = await _db.Set<ColdWalletTransfer>()
            .AsNoTracking()
            .Where(c => c.Network == row.Network && hashes.Contains(c.TxHash))
            .Select(c => c.TxHash)
            .ToListAsync(cancellationToken);
        return rows.Concat(cold).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // ------------------------------------------- Ethereum: the signing journal

    private async Task<(object? Evidence, RetryRefusal? Refusal)> ReadJournalAsync(
        BlockchainTransaction row, TransferStatusExpectation expected, CancellationToken cancellationToken)
    {
        var journal = await _services.Transfers(row.Network)
            .ReadSigningRecordAsync(row.Id, expected.FromAddress, cancellationToken);
        if (journal is null) return (null, Unavailable(row.Network));

        // The only signature the row may have: its own hash, or the one an
        // earlier retry already replaced and that was never followed by another.
        var known = row.TxHash
            ?? await RetriedRows.LastRevertedHashAsync(_db, row.Id, cancellationToken);
        if (journal.Record is { } record)
        {
            if (known is null || !record.Hashes.Contains(known, StringComparer.OrdinalIgnoreCase))
            {
                return (null, Conflict(
                    $"The Ethereum service has signed a transaction for this row that the row does not know ({record.Hashes[^1]}). The row may already be paid (DEPLOY_RUNBOOK §S).",
                    record.Hashes[^1]));
            }
            if (record.NonceConflict)
            {
                return (null, Conflict(
                    "Another transaction took the nonce the service signed for this row; what happened to the row is not settled (DEPLOY_RUNBOOK §S).",
                    known));
            }
            if (!record.FinalAndReverted)
            {
                return (null, Conflict(
                    "The Ethereum service's journal does not show the row's transaction as finalized and reverted yet.",
                    known));
            }
        }
        else if (known is not null)
        {
            // The service signed it once; a journal without it was lost.
            return (null, Conflict(
                "The Ethereum service's journal does not hold the row's own transaction, so it may lack a later one too (DEPLOY_RUNBOOK §D step 7).",
                known));
        }

        if (!journal.JournalIsComplete)
        {
            // With or without a record: a nonce nobody can explain may be this
            // row's own signature, lost with the journal that held it.
            return (null, Conflict(
                $"The signing journal does not account for everything the sending account did (journal next {journal.JournalNextNonce}, chain {journal.LatestNonce}/{journal.PendingNonce}, missing {journal.MissingNonces}); it cannot prove that no other transaction paid the row (DEPLOY_RUNBOOK §S).",
                $"journalNext={journal.JournalNextNonce} latest={journal.LatestNonce} pending={journal.PendingNonce} missing={journal.MissingNonces}"));
        }

        return (new
        {
            sender = expected.FromAddress,
            signedHashes = journal.Record?.Hashes.TakeLast(MaxListedHashes),
            finalAndReverted = journal.Record?.FinalAndReverted,
            journalNextNonce = journal.JournalNextNonce,
            latestNonce = journal.LatestNonce,
            pendingNonce = journal.PendingNonce,
            missingNonces = journal.MissingNonces,
        }, null);
    }

    // ------------------------------------------------------------------ texts

    private static string Utc(DateTime value) => value.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

    private static RetryRefusal Succeeded(string txHash) => new(RetryError.HashSucceeded,
        "The row's transaction succeeded on chain: the money left. The row must not be sent again (DEPLOY_RUNBOOK §S).", txHash);

    private static RetryRefusal NotReverted(string txHash, string why) => new(RetryError.HashNotReverted,
        $"The chain does not clearly show the row's transaction as reverted ({why}).", txHash);

    private static RetryRefusal NotFound(BlockchainNetwork network, string txHash) => new(RetryError.HashNotFound,
        $"The {network} service does not know the row's hash; whether it left is not settled (DEPLOY_RUNBOOK §S).", txHash);

    private static RetryRefusal Conflict(string message, string detail) =>
        new(RetryError.SignerRecordConflict, message, detail);

    private static RetryRefusal Unavailable(BlockchainNetwork network) => new(RetryError.ChainUnavailable,
        $"The {network} service could not answer completely; nothing was changed. Try again when it is reachable.");
}
