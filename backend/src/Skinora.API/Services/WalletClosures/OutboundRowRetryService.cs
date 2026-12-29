using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Platform.Application.Wallets;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Services.WalletClosures;

/// <summary>
/// The two-person tool that opens a <c>FAILED</c> outbound row again, once the
/// chain has shown that it never moved money (T179 — 07 §9.37, 06 §3.8c;
/// DEPLOY_RUNBOOK §S). ⚠ PARA.
/// </summary>
/// <remarks>
/// <para>
/// <b>If this tool is wrong, the money leaves twice.</b> So the records are read
/// first (<see cref="RefusedByRecordsAsync"/>), then the chain and the signing
/// journal (<see cref="OutboundRetryEvidenceReader"/>), at the request and again
/// at the approval; anything unread, partial or contradictory refuses.
/// </para>
/// <para>
/// <b>It sends nothing.</b> The approval makes the row <c>PENDING</c> without its
/// hash and stamps; the dispatcher then treats it like any other row —
/// payout/refund exclusivity (T172t), sanctions (T177), the payout approval, the
/// daily refund limit. A hold, a dispute or a sanctioned recipient is therefore
/// not a reason to refuse here: the row waits.
/// </para>
/// <para>
/// <b>The races.</b> The approval takes the transaction's lock
/// (<see cref="PayoutRefundExclusivity.LockTransactionAsync"/>), reads the row
/// and the records again under it and opens the row with a compare-and-set. A
/// buyer-favour ruling that saved first is seen (<c>REFUND_STARTED</c>); one
/// that saves later closes the reopened payout like any unsent one. Of two
/// approvals the second finds another row, and its request's <c>RowVersion</c>
/// has moved.
/// </para>
/// </remarks>
public sealed class OutboundRowRetryService : IOutboundRowRetryService
{
    public const int MinReasonLength = 20;
    public const int MaxReasonLength = 2000;
    public const int MaxNoteLength = 2000;

    private const int ListLimit = 200;

    private readonly AppDbContext _db;
    private readonly IPlatformWalletAddressProvider _walletAddresses;
    private readonly IStablecoinContractRegistry _contracts;
    private readonly IActiveDisputeReader _disputes;
    private readonly OutboundRetryEvidenceReader _evidence;
    private readonly TimeProvider _clock;
    private readonly ILogger<OutboundRowRetryService> _logger;

    public OutboundRowRetryService(
        AppDbContext db,
        IBlockchainServiceRegistry services,
        IPlatformWalletAddressProvider walletAddresses,
        IStablecoinContractRegistry contracts,
        IActiveDisputeReader disputes,
        TimeProvider clock,
        ILogger<OutboundRowRetryService> logger)
    {
        _db = db;
        _walletAddresses = walletAddresses;
        _contracts = contracts;
        _disputes = disputes;
        _evidence = new OutboundRetryEvidenceReader(db, services, walletAddresses);
        _clock = clock;
        _logger = logger;
    }

    // ---------------------------------------------------------------- reads

    public async Task<IReadOnlyList<RetryCandidateDto>> ListCandidatesAsync(
        BlockchainNetwork? network, CancellationToken cancellationToken)
    {
        var query = _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.Status == BlockchainTransactionStatus.FAILED
                && OutboundRowTransferResolver.OutboundTypes.Contains(b.Type))
            .Where(PayoutRefundExclusivity.IsNotSupersededPayout);
        if (network.HasValue) query = query.Where(b => b.Network == network.Value);
        var rows = await query.OrderByDescending(b => b.CreatedAt).Take(ListLimit).ToListAsync(cancellationToken);
        var ids = rows.Select(b => b.Id).ToList();
        var open = await _db.Set<OutboundRowRetry>()
            .AsNoTracking()
            .Where(r => r.Status == OutboundRowRetryStatus.PROPOSED && ids.Contains(r.BlockchainTransactionId))
            .Select(r => r.BlockchainTransactionId)
            .ToListAsync(cancellationToken);

        var candidates = new List<RetryCandidateDto>(rows.Count);
        foreach (var row in rows)
        {
            var (_, _, refusal) = await ResolveAsync(row, cancellationToken);
            candidates.Add(new RetryCandidateDto(
                row.Id, row.TransactionId, row.Network, row.Type, row.Token,
                OutboundTransferExpectation.ChainToken(row, _contracts), row.Amount,
                row.FromAddress, row.ToAddress, row.TxHash, row.ErrorMessage, row.CreatedAt,
                refusal is null ? null : RetryErrorCodes.Of(refusal.Error),
                open.Contains(row.Id)));
        }
        return candidates;
    }

    public async Task<IReadOnlyList<RetryDto>> ListAsync(
        OutboundRowRetryStatus? status, BlockchainNetwork? network, CancellationToken cancellationToken)
    {
        var query = _db.Set<OutboundRowRetry>().AsNoTracking();
        if (status.HasValue) query = query.Where(r => r.Status == status.Value);
        if (network.HasValue) query = query.Where(r => r.Network == network.Value);
        return await ProjectAsync(query, cancellationToken);
    }

    private async Task<List<RetryDto>> ProjectAsync(
        IQueryable<OutboundRowRetry> query, CancellationToken cancellationToken)
    {
        var rows = await (
            from r in query
            join b in _db.Set<BlockchainTransaction>().IgnoreQueryFilters().AsNoTracking()
                on r.BlockchainTransactionId equals b.Id
            join p in _db.Set<User>().IgnoreQueryFilters().AsNoTracking() on r.ProposedByAdminId equals p.Id
            join d in _db.Set<User>().IgnoreQueryFilters().AsNoTracking() on r.DecidedByAdminId equals d.Id into ds
            from d in ds.DefaultIfEmpty()
            orderby r.CreatedAt descending
            select new
            {
                Retry = r,
                Row = b,
                ProposedByName = p.SteamDisplayName,
                DecidedByName = d == null ? null : d.SteamDisplayName,
            })
            .Take(ListLimit)
            .ToListAsync(cancellationToken);
        return rows
            .Select(x => new RetryDto(
                x.Retry.Id, x.Retry.Status, x.Retry.Network, x.Row.Id, x.Row.TransactionId, x.Row.Type, x.Row.Token,
                OutboundTransferExpectation.ChainToken(x.Row, _contracts), x.Row.Amount,
                x.Row.FromAddress, x.Row.ToAddress, x.Row.Status, x.Retry.PreviousTxHash, x.Retry.Reason,
                JsonSerializer.Deserialize<JsonElement>(x.Retry.ProposalEvidence),
                x.Retry.DecisionEvidence is null
                    ? null
                    : JsonSerializer.Deserialize<JsonElement>(x.Retry.DecisionEvidence),
                x.Retry.ProposedByAdminId, x.ProposedByName, x.Retry.CreatedAt,
                x.Retry.DecidedByAdminId, x.DecidedByName, x.Retry.DecidedAt, x.Retry.DecisionNote))
            .ToList();
    }

    // -------------------------------------------------------------- propose

    public async Task<RetryResult> ProposeAsync(
        Guid adminId, Guid blockchainTransactionId, string? reason,
        string? ipAddress, CancellationToken cancellationToken)
    {
        var cleanReason = reason?.Trim() ?? string.Empty;
        if (cleanReason.Length < MinReasonLength || cleanReason.Length > MaxReasonLength)
        {
            return RetryResult.Fail(RetryError.Validation,
                $"reason is required ({MinReasonLength}-{MaxReasonLength} characters): say why the send failed and what changed since.");
        }
        var row = await LoadRowAsync(blockchainTransactionId, cancellationToken);
        if (row is null) return RetryResult.Fail(RetryError.RowNotFound, "Outbound row not found.");
        if (await _db.Set<OutboundRowRetry>().AnyAsync(
                r => r.BlockchainTransactionId == row.Id && r.Status == OutboundRowRetryStatus.PROPOSED,
                cancellationToken))
        {
            return RetryResult.Fail(RetryError.RetryAlreadyProposed, "This row already has an open request.");
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        // Nothing can have left later than the row's own stamps say.
        var settledSince = row.DispatchStartedAt is { } stamp && stamp > row.CreatedAt ? stamp : row.CreatedAt;
        var (evidence, refusal) = await ProveAsync(row, settledSince, now, cancellationToken);
        if (refusal is not null)
        {
            return await RefuseAsync(
                adminId, nameof(BlockchainTransaction), row, refusal, null, now, ipAddress, cancellationToken);
        }

        var retry = new OutboundRowRetry
        {
            Id = Guid.NewGuid(),
            BlockchainTransactionId = row.Id,
            Network = row.Network,
            PreviousTxHash = row.TxHash,
            RowFingerprint = Fingerprint(row),
            Reason = cleanReason,
            ProposalEvidence = evidence!,
            Status = OutboundRowRetryStatus.PROPOSED,
            ProposedByAdminId = adminId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        _db.Set<OutboundRowRetry>().Add(retry);
        AddAudit(adminId, AuditAction.OUTBOUND_ROW_RETRY_PROPOSED, nameof(OutboundRowRetry), retry.Id, now, ipAddress,
            Envelope(row, retry, evidence!));

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            _logger.LogWarning(ex, "Retry request for row {Row} could not be saved.", row.Id);
            return RetryResult.Fail(RetryError.Conflict,
                "Another request for this row was recorded at the same moment.");
        }

        _logger.LogWarning(
            "OUTBOUND ROW RETRY PROPOSED — retry {Retry} row {Row} ({Type}, {Network}) by admin {Admin}.",
            retry.Id, row.Id, row.Type, row.Network, adminId);
        return RetryResult.Ok(await ReadAsync(retry.Id, cancellationToken));
    }

    // -------------------------------------------------------------- approve

    public async Task<RetryResult> ApproveAsync(
        Guid adminId, Guid retryId, string? ipAddress, CancellationToken cancellationToken)
    {
        var retry = await _db.Set<OutboundRowRetry>().FirstOrDefaultAsync(r => r.Id == retryId, cancellationToken);
        if (retry is null) return RetryResult.Fail(RetryError.RetryNotFound, "Request not found.");
        if (retry.Status != OutboundRowRetryStatus.PROPOSED)
            return RetryResult.Fail(RetryError.RetryNotOpen, "The request is already decided.");

        var now = _clock.GetUtcNow().UtcDateTime;
        var row = await LoadRowAsync(retry.BlockchainTransactionId, cancellationToken);
        if (row is null) return RetryResult.Fail(RetryError.RowNotFound, "Outbound row not found.");

        Task<RetryResult> Refuse(RetryRefusal why) => RefuseAsync(
            adminId, nameof(OutboundRowRetry), row, why, retry, now, ipAddress, cancellationToken);

        if (retry.ProposedByAdminId == adminId)
        {
            return await Refuse(new RetryRefusal(RetryError.SelfApproval,
                "The admin who made the request cannot approve it; a different admin must."));
        }
        if (Fingerprint(row) != retry.RowFingerprint) return await Refuse(RowChanged);

        // The row was FAILED when it was read for the request and is the same
        // row now, so no attempt can be younger than the request.
        var (evidence, refusal) = await ProveAsync(row, retry.CreatedAt, now, cancellationToken);
        if (refusal is not null) return await Refuse(refusal);

        try
        {
            await using (var dbTx = await _db.Database.BeginTransactionAsync(cancellationToken))
            {
                refusal = await OpenRowAsync(retry, row, cancellationToken);
                if (refusal is null)
                {
                    retry.Status = OutboundRowRetryStatus.APPROVED;
                    retry.DecidedByAdminId = adminId;
                    retry.DecidedAt = now;
                    retry.DecisionEvidence = evidence;
                    retry.UpdatedAt = now;
                    AddAudit(adminId, AuditAction.OUTBOUND_ROW_RETRY_APPROVED, nameof(OutboundRowRetry), retry.Id,
                        now, ipAddress, Envelope(row, retry, evidence!));
                    await _db.SaveChangesAsync(cancellationToken);
                    await dbTx.CommitAsync(cancellationToken);
                }
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or DbException)
        {
            // The database transaction is gone with everything in it.
            _logger.LogWarning(ex, "Retry {Retry} approval could not be saved.", retry.Id);
            return RetryResult.Fail(RetryError.Conflict,
                "The row or the request was changed at the same moment. Look at the list before trying again.");
        }
        if (refusal is not null) return await Refuse(refusal);

        _logger.LogWarning(
            "OUTBOUND ROW RETRY APPROVED — retry {Retry} row {Row} ({Type}, {Network}) is PENDING again; it was {Hash}. Proposed by {Proposer}, approved by {Approver}.",
            retry.Id, row.Id, row.Type, row.Network, row.TxHash ?? "without a hash", retry.ProposedByAdminId, adminId);
        return RetryResult.Ok(await ReadAsync(retry.Id, cancellationToken));
    }

    /// <summary>
    /// Under the transaction's lock: the row and the records once more, then the
    /// row back to the queue. The caller commits, or drops the transaction when
    /// this refuses.
    /// </summary>
    private async Task<RetryRefusal?> OpenRowAsync(
        OutboundRowRetry retry, BlockchainTransaction row, CancellationToken cancellationToken)
    {
        await PayoutRefundExclusivity.LockTransactionAsync(_db, row.TransactionId, cancellationToken);
        var current = await LoadRowAsync(row.Id, cancellationToken);
        if (current is null || Fingerprint(current) != retry.RowFingerprint) return RowChanged;
        if (await RefusedByRecordsAsync(current, cancellationToken) is { } refusal) return refusal;

        // Everything the last attempt left on the row goes, so the dispatcher
        // starts over: the payout is approved again and the refund weighed
        // again. What was there is in the audit row. The sender goes too: the
        // next attempt leaves the hot wallet of its own day, and writes it with
        // its stamp (DispatchStamp). A sweep keeps it, as its queue job wrote
        // it: it is the deposit whose fees the row collects and never changes.
        var sender = row.Type is BlockchainTransactionType.SWEEP or BlockchainTransactionType.REFUND_FEE_SWEEP
            ? row.FromAddress
            : string.Empty;
        var note = $"Opened again by retry {retry.Id} (T179).";
        var opened = await _db.Set<BlockchainTransaction>()
            .IgnoreQueryFilters()
            .Where(b => b.Id == row.Id
                && b.Status == BlockchainTransactionStatus.FAILED
                && b.TxHash == row.TxHash
                && b.DispatchStartedAt == row.DispatchStartedAt
                && b.ErrorMessage == row.ErrorMessage)
            .ExecuteUpdateAsync(s => s
                .SetProperty(b => b.Status, BlockchainTransactionStatus.PENDING)
                .SetProperty(b => b.TxHash, (string?)null)
                .SetProperty(b => b.FromAddress, sender)
                .SetProperty(b => b.BlockNumber, (long?)null)
                .SetProperty(b => b.ConfirmedAt, (DateTime?)null)
                .SetProperty(b => b.DispatchStartedAt, (DateTime?)null)
                .SetProperty(b => b.NextAttemptAt, (DateTime?)null)
                .SetProperty(b => b.RetryCount, 0)
                .SetProperty(b => b.ConfirmationCount, 0)
                .SetProperty(b => b.ApprovedAt, (DateTime?)null)
                .SetProperty(b => b.ApprovedByAdminId, (Guid?)null)
                .SetProperty(b => b.DepositRefundCountedAt, (DateTime?)null)
                .SetProperty(b => b.DepositRefundLimitHeldAt, (DateTime?)null)
                .SetProperty(b => b.DepositRefundLimitReleasedAt, (DateTime?)null)
                .SetProperty(b => b.DepositRefundLimitReleasedByAdminId, (Guid?)null)
                .SetProperty(b => b.ErrorMessage, note),
                cancellationToken);
        return opened == 1 ? null : RowChanged;
    }

    // --------------------------------------------------------------- reject

    public async Task<RetryResult> RejectAsync(
        Guid adminId, Guid retryId, string? note, string? ipAddress, CancellationToken cancellationToken)
    {
        var retry = await _db.Set<OutboundRowRetry>().FirstOrDefaultAsync(r => r.Id == retryId, cancellationToken);
        if (retry is null) return RetryResult.Fail(RetryError.RetryNotFound, "Request not found.");
        if (retry.Status != OutboundRowRetryStatus.PROPOSED)
            return RetryResult.Fail(RetryError.RetryNotOpen, "The request is already decided.");

        var cleanNote = note?.Trim();
        if (string.IsNullOrEmpty(cleanNote) || cleanNote.Length > MaxNoteLength)
            return RetryResult.Fail(RetryError.Validation, $"note is required (1-{MaxNoteLength} characters).");

        var now = _clock.GetUtcNow().UtcDateTime;
        retry.Status = OutboundRowRetryStatus.REJECTED;
        retry.DecidedByAdminId = adminId;
        retry.DecidedAt = now;
        retry.DecisionNote = cleanNote;
        retry.UpdatedAt = now;
        AddAudit(adminId, AuditAction.OUTBOUND_ROW_RETRY_REJECTED, nameof(OutboundRowRetry), retry.Id, now, ipAddress,
            JsonSerializer.Serialize(new
            {
                blockchainTransactionId = retry.BlockchainTransactionId,
                proposedByAdminId = retry.ProposedByAdminId,
                note = cleanNote,
            }));

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return RetryResult.Fail(RetryError.Conflict,
                "The request was changed at the same moment; nothing was changed.");
        }
        return RetryResult.Ok(await ReadAsync(retry.Id, cancellationToken));
    }

    // ---------------------------------------------------------------- rules

    private static readonly RetryRefusal RowChanged = new(RetryError.RowChanged,
        "The row is not the one the request was made for (it was changed since). Reject the request and look at the row again.");

    /// <summary>The records, then the chain. Null refusal = the evidence is set.</summary>
    private async Task<(string? Evidence, RetryRefusal? Refusal)> ProveAsync(
        BlockchainTransaction row, DateTime settledSince, DateTime now, CancellationToken cancellationToken)
    {
        var (expected, chainToken, refusal) = await ResolveAsync(row, cancellationToken);
        if (refusal is not null) return (null, refusal);
        return await _evidence.ReadAsync(row, expected!, chainToken!.Value, settledSince, now, cancellationToken);
    }

    /// <summary>What the row moves on chain, unless the records already refuse it.</summary>
    private async Task<(TransferStatusExpectation? Expected, StablecoinType? ChainToken, RetryRefusal? Refusal)>
        ResolveAsync(BlockchainTransaction row, CancellationToken cancellationToken)
    {
        if (await RefusedByRecordsAsync(row, cancellationToken) is { } refusal) return (null, null, refusal);

        var expected = await OutboundRowTransferResolver.ExpectationAsync(
            _db, _contracts, _walletAddresses, row, cancellationToken);
        var chainToken = OutboundTransferExpectation.ChainToken(row, _contracts);
        if (expected is null || chainToken is null
            || await SenderIsAGuessAsync(row, expected.FromAddress, cancellationToken))
        {
            return (null, null, new RetryRefusal(RetryError.RowTransferUnresolved,
                "The token or the sending account of this row cannot be resolved, so the chain cannot be searched for it."));
        }
        return (expected, chainToken, null);
    }

    /// <summary>
    /// The row does not record its sender, today's hot wallet was assumed, and
    /// the network has used another one: the evidence would be read for an
    /// account the row may never have left from, and would always look clean.
    /// </summary>
    private async Task<bool> SenderIsAGuessAsync(
        BlockchainTransaction row, string sender, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(row.FromAddress)) return false;
        var hot = _walletAddresses.For(row.Network).HotWalletAddress;
        if (!string.Equals(sender, hot, StringComparison.OrdinalIgnoreCase)) return false;

        var known = await OutboundRowTransferResolver.KnownHotWalletsAsync(
            _db, _walletAddresses, row.Network, cancellationToken);
        return known.Any(address => !string.Equals(address, hot, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// What the platform's own records say against sending the row again; null =
    /// nothing. Read from the database every time, also under the lock.
    /// </summary>
    private async Task<RetryRefusal?> RefusedByRecordsAsync(
        BlockchainTransaction row, CancellationToken cancellationToken)
    {
        if (!OutboundRowTransferResolver.OutboundTypes.Contains(row.Type))
        {
            return new RetryRefusal(RetryError.RowNotOutbound,
                "Only an outbound row (payout, refund or sweep) can be sent again.");
        }
        if (row.Status != BlockchainTransactionStatus.FAILED)
            return new RetryRefusal(RetryError.RowNotFailed, "Only a FAILED row can be sent again.");

        var self = _db.Set<BlockchainTransaction>().AsNoTracking().IgnoreQueryFilters().Where(b => b.Id == row.Id);
        if (!await self.Where(PayoutRefundExclusivity.IsNotSupersededPayout).AnyAsync(cancellationToken))
        {
            return new RetryRefusal(RetryError.PayoutSuperseded,
                "This payout did not fail: it was closed because the transaction went the refund way.");
        }
        if (await self.Where(PayoutRefundExclusivity.MayHaveLeft).AnyAsync(cancellationToken))
        {
            return new RetryRefusal(RetryError.RowMayHaveLeft,
                "It is not known whether this row left. Settle it with the chain first (DEPLOY_RUNBOOK §S).");
        }
        if (await _db.Set<OutboundRowClosure>().AsNoTracking().AnyAsync(
                c => c.BlockchainTransactionId == row.Id && c.Status != OutboundRowClosureStatus.REJECTED,
                cancellationToken))
        {
            return new RetryRefusal(RetryError.ClosureAlreadyProposed,
                "The row has a live closure that says it was already sent (07 §9.32).");
        }

        var state = await PayoutRefundExclusivity.ReadAsync(_db, _disputes, row.TransactionId, cancellationToken);
        return row.Type switch
        {
            BlockchainTransactionType.SELLER_PAYOUT when state.OnRefundPath => new RetryRefusal(RetryError.RefundStarted,
                "The transaction went the refund way; the seller is no longer paid."),
            BlockchainTransactionType.BUYER_REFUND when state.PayoutMayHaveLeft => new RetryRefusal(
                RetryError.PayoutMayHaveLeft,
                "The seller's payout left or may have left; the buyer cannot be refunded as well."),
            BlockchainTransactionType.SWEEP when state.OnRefundPath => new RetryRefusal(RetryError.RowNoLongerDue,
                "The transaction went the refund way; its deposit pays the refund and must not be swept."),
            BlockchainTransactionType.SWEEP or BlockchainTransactionType.REFUND_FEE_SWEEP
                when !await FeesAreStillThereAsync(row, cancellationToken) => new RetryRefusal(RetryError.RowNoLongerDue,
                "The withheld refund fees this row carries were already collected by another row."),
            _ => null,
        };
    }

    /// <summary>The withheld fees the row would carry are still on the deposit, and no other row is carrying them.</summary>
    private async Task<bool> FeesAreStillThereAsync(BlockchainTransaction row, CancellationToken cancellationToken)
    {
        if (row.RefundFeeRecovered is not > 0m) return true;
        var rows = await RefundFeeLedger.LoadAsync(_db, row.TransactionId, cancellationToken);
        if (row.Type == BlockchainTransactionType.REFUND_FEE_SWEEP
            && rows.Any(b => b.Type == row.Type
                && b.Status is BlockchainTransactionStatus.PENDING or BlockchainTransactionStatus.DETECTED))
        {
            return false;
        }
        var uncollected = RefundFeeLedger.Uncollected(
            rows, row.FromAddress, b => OutboundTransferExpectation.ChainToken(b, _contracts));
        return uncollected.GetValueOrDefault(row.Token) >= row.RefundFeeRecovered.Value;
    }

    // -------------------------------------------------------------- helpers

    private Task<BlockchainTransaction?> LoadRowAsync(Guid id, CancellationToken cancellationToken) =>
        _db.Set<BlockchainTransaction>().AsNoTracking().IgnoreQueryFilters()
            .FirstOrDefaultAsync(b => b.Id == id, cancellationToken);

    /// <summary>SHA-256 of everything about the row that decides whether and what is sent.</summary>
    private static string Fingerprint(BlockchainTransaction row)
    {
        var text = string.Join('\n', new[]
        {
            row.Id.ToString("D"), row.Network.ToString(), row.Type.ToString(), row.Status.ToString(),
            row.TxHash, row.FromAddress, row.ToAddress,
            row.Amount.ToString("0.######", CultureInfo.InvariantCulture),
            row.Token.ToString(), row.ActualTokenAddress,
            row.DispatchStartedAt?.Ticks.ToString(CultureInfo.InvariantCulture),
            row.RetryCount.ToString(CultureInfo.InvariantCulture),
            row.ConfirmationCount.ToString(CultureInfo.InvariantCulture),
            row.BlockNumber?.ToString(CultureInfo.InvariantCulture),
            row.ErrorMessage,
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>
    /// Answers with the refusal and writes it to the audit log, except when the
    /// chain service simply did not answer: that says nothing about the row.
    /// </summary>
    private async Task<RetryResult> RefuseAsync(
        Guid adminId, string entityType, BlockchainTransaction row, RetryRefusal refusal, OutboundRowRetry? retry,
        DateTime now, string? ipAddress, CancellationToken cancellationToken)
    {
        if (refusal.Error != RetryError.ChainUnavailable)
        {
            var code = RetryErrorCodes.Of(refusal.Error);
            AddAudit(adminId, AuditAction.OUTBOUND_ROW_RETRY_REFUSED, entityType, retry?.Id ?? row.Id, now, ipAddress,
                JsonSerializer.Serialize(new
                {
                    code,
                    detail = refusal.Detail,
                    blockchainTransactionId = row.Id,
                    transactionId = row.TransactionId,
                    network = row.Network.ToString(),
                    type = row.Type.ToString(),
                    txHash = row.TxHash,
                    proposedByAdminId = retry?.ProposedByAdminId,
                }));
            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogWarning(
                "OUTBOUND ROW RETRY REFUSED — row {Row} admin {Admin} code {Code}.", row.Id, adminId, code);
        }
        return RetryResult.Fail(refusal.Error, refusal.Message);
    }

    private void AddAudit(
        Guid adminId, AuditAction action, string entityType, Guid entityId, DateTime now, string? ipAddress,
        string newValue) =>
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = null,
            ActorId = adminId,
            ActorType = ActorType.ADMIN,
            Action = action,
            EntityType = entityType,
            EntityId = entityId.ToString("D"),
            OldValue = null,
            NewValue = newValue,
            IpAddress = ipAddress,
            CreatedAt = now,
        });

    /// <summary>
    /// The row as it was before the approval clears it: after that, this is the
    /// only place that still has the old attempt's stamps, approval and cost.
    /// </summary>
    private string Envelope(BlockchainTransaction row, OutboundRowRetry retry, string evidence) =>
        JsonSerializer.Serialize(new
        {
            blockchainTransactionId = row.Id,
            transactionId = row.TransactionId,
            network = row.Network.ToString(),
            type = row.Type.ToString(),
            token = row.Token.ToString(),
            chainToken = OutboundTransferExpectation.ChainToken(row, _contracts)?.ToString(),
            amount = row.Amount.ToString("0.######", CultureInfo.InvariantCulture),
            fromAddress = row.FromAddress,
            toAddress = row.ToAddress,
            reason = retry.Reason,
            proposedByAdminId = retry.ProposedByAdminId,
            before = new
            {
                txHash = row.TxHash,
                blockNumber = row.BlockNumber,
                errorMessage = row.ErrorMessage,
                dispatchStartedAt = row.DispatchStartedAt,
                retryCount = row.RetryCount,
                confirmationCount = row.ConfirmationCount,
                approvedAt = row.ApprovedAt,
                approvedByAdminId = row.ApprovedByAdminId,
                depositRefundCountedAt = row.DepositRefundCountedAt,
                depositRefundLimitReleasedAt = row.DepositRefundLimitReleasedAt,
                depositRefundLimitReleasedByAdminId = row.DepositRefundLimitReleasedByAdminId,
                realizedFeeSun = row.RealizedFeeSun,
                realizedFeeWei = row.RealizedFeeWei,
                platformNetworkCost = row.PlatformNetworkCost,
                platformNetworkCostUsdt = row.PlatformNetworkCostUsdt,
            },
            evidence = JsonSerializer.Deserialize<JsonElement>(evidence),
        });

    private async Task<RetryDto> ReadAsync(Guid retryId, CancellationToken cancellationToken) =>
        (await ProjectAsync(
            _db.Set<OutboundRowRetry>().AsNoTracking().Where(r => r.Id == retryId),
            cancellationToken)).Single();
}
