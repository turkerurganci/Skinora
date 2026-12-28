using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Application.Networks;

namespace Skinora.API.Services.OutboundApprovals;

/// <summary>
/// AD40 / AD41 — the admin approval of outbound payouts and refunds while the
/// launch gate <c>outbound.auto_send_enabled</c> is closed (T169 — 07 §9.35;
/// <see cref="OutboundApprovalGate"/>). ⚠ PARA.
/// </summary>
public interface IOutboundApprovalService
{
    /// <summary>AD40 — the gate's state and the rows waiting for an approval (oldest first).</summary>
    Task<OutboundApprovalQueueDto> ListPendingAsync(CancellationToken cancellationToken);

    /// <summary>AD41 — approve one row for sending.</summary>
    Task<ApprovalResult> ApproveAsync(
        Guid adminId, Guid blockchainTransactionId, string? ipAddress, CancellationToken cancellationToken);

    /// <summary>
    /// T169a AD42 — let one refund held by its network's deposit refund daily
    /// limit go past the limit (08 §3.3c).
    /// </summary>
    Task<LimitReleaseResult> ReleaseDailyLimitAsync(
        Guid adminId, Guid blockchainTransactionId, string? ipAddress, CancellationToken cancellationToken);
}

/// <summary>AD40 response.</summary>
/// <param name="AutoSendEnabled">The gate's state: true = rows are sent without approval.</param>
/// <param name="Rows">
/// Rows waiting for an approval (oldest first). T177 — also a row that waits
/// because its recipient is on the sanctions list, approved or not.
/// </param>
/// <param name="DepositRefundLimits">T169a — every network's deposit refund daily limit: the limit, the last 24 hours' total.</param>
/// <param name="LimitHeldRows">T169a — refunds the deposit refund daily limit holds right now (oldest hold first); AD42 releases one.</param>
public sealed record OutboundApprovalQueueDto(
    bool AutoSendEnabled,
    IReadOnlyList<OutboundApprovalRowDto> Rows,
    IReadOnlyList<DepositRefundLimitDto> DepositRefundLimits,
    IReadOnlyList<DepositRefundHeldRowDto> LimitHeldRows);

/// <summary>T169a — one network's deposit refund daily limit (08 §3.3c).</summary>
/// <param name="LimitUsdt"><c>blockchain.*.deposit_refund_daily_limit_usdt</c>.</param>
/// <param name="UsedLast24hUsdt">What the network's refunds sent from deposits in the last 24 hours.</param>
public sealed record DepositRefundLimitDto(
    BlockchainNetwork Network,
    decimal LimitUsdt,
    decimal UsedLast24hUsdt);

/// <summary>T169a — a refund the deposit refund daily limit holds.</summary>
/// <param name="HeldAt">The first time the limit held it.</param>
/// <param name="ApprovedAt">The T169 approval, when it was given (the limit is weighed only after it).</param>
/// <param name="BlockReason">
/// T177 — <c>DESTINATION_SANCTIONED</c> when the recipient is on the sanctions
/// list: AD42 refuses the row. Null otherwise.
/// </param>
public sealed record DepositRefundHeldRowDto(
    Guid BlockchainTransactionId,
    Guid TransactionId,
    BlockchainNetwork Network,
    BlockchainTransactionType Type,
    StablecoinType? ChainToken,
    decimal Amount,
    decimal? GasFee,
    string ToAddress,
    DateTime HeldAt,
    DateTime? ApprovedAt,
    DateTime CreatedAt,
    OutboundBlockReason? BlockReason = null);

/// <summary>T169a AD42 response.</summary>
public sealed record DepositRefundLimitReleaseDto(
    Guid BlockchainTransactionId,
    BlockchainNetwork Network,
    BlockchainTransactionType Type,
    decimal Amount,
    string ToAddress,
    decimal LimitUsdt,
    decimal UsedLast24hUsdt,
    DateTime ReleasedAt,
    Guid ReleasedByAdminId);

public enum LimitReleaseError
{
    RowNotFound,
    RowNotHeld,
    AlreadyReleased,

    /// <summary>T177 — the recipient is on the sanctions list; a release would send nothing.</summary>
    DestinationSanctioned,
}

public sealed record LimitReleaseResult(DepositRefundLimitReleaseDto? Value, LimitReleaseError? Error, string? Message)
{
    public static LimitReleaseResult Ok(DepositRefundLimitReleaseDto value) => new(value, null, null);
    public static LimitReleaseResult Fail(LimitReleaseError error, string message) => new(null, error, message);
}

/// <summary>One outbound row waiting for an approval.</summary>
/// <param name="Token">The stablecoin the transaction expected (06 §3.8 <c>Token</c>).</param>
/// <param name="ChainToken">The stablecoin the row moves on chain (a wrong-token refund: the one that arrived); null when unresolvable.</param>
/// <param name="GasFee">The network fee already deducted from the amount (refunds) or charged to the seller (payout); null when none.</param>
/// <param name="BlockReason">T172t — why the row would not be sent even when approved (<see cref="PayoutRefundExclusivity"/>); null when nothing blocks it.</param>
public sealed record OutboundApprovalRowDto(
    Guid BlockchainTransactionId,
    Guid TransactionId,
    BlockchainNetwork Network,
    BlockchainTransactionType Type,
    StablecoinType Token,
    StablecoinType? ChainToken,
    decimal Amount,
    decimal? GasFee,
    string ToAddress,
    int RetryCount,
    DateTime CreatedAt,
    OutboundBlockReason? BlockReason = null);

/// <summary>AD41 response: who approved what, when.</summary>
public sealed record OutboundApprovalDto(
    Guid BlockchainTransactionId,
    BlockchainNetwork Network,
    BlockchainTransactionType Type,
    decimal Amount,
    string ToAddress,
    DateTime ApprovedAt,
    Guid ApprovedByAdminId);

public enum ApprovalError
{
    RowNotFound,
    RowNotApprovable,
    RowNotOpen,
    AlreadyApproved,

    /// <summary>T172t — the transaction's state forbids the transfer (<see cref="ApprovalResult.BlockReason"/>).</summary>
    TransactionBlocked,
}

public sealed record ApprovalResult(
    OutboundApprovalDto? Value, ApprovalError? Error, string? Message, OutboundBlockReason? BlockReason = null)
{
    public static ApprovalResult Blocked(OutboundBlockReason reason) =>
        new(null, ApprovalError.TransactionBlocked, reason switch
        {
            OutboundBlockReason.TRANSACTION_ON_HOLD =>
                "The transaction is under emergency hold; release the hold first.",
            OutboundBlockReason.ACTIVE_DISPUTE =>
                "The transaction has an active dispute; resolve the dispute first.",
            OutboundBlockReason.REFUND_STARTED =>
                "The transaction went the refund way; this payout will never be sent.",
            OutboundBlockReason.DESTINATION_SANCTIONED =>
                "The recipient address is on the sanctions list; nothing is sent to it while it is listed.",
            _ => "The seller's payout was sent or may have been sent; this refund cannot be sent as well.",
        }, reason);

    public static ApprovalResult Ok(OutboundApprovalDto value) => new(value, null, null);
    public static ApprovalResult Fail(ApprovalError error, string message) => new(null, error, message);
}

/// <summary>
/// Default <see cref="IOutboundApprovalService"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>What approval does.</b> It stamps <c>ApprovedAt</c> /
/// <c>ApprovedByAdminId</c> on the row and writes an
/// <c>OUTBOUND_TRANSFER_APPROVED</c> audit row in the same save. Nothing is
/// sent here: the next dispatcher tick picks the row up and sends it exactly as
/// it would have without the gate (same id, same amount, same recipient, the
/// signer's own caps). The amount and the recipient were fixed when the row
/// was created and are not changed by anyone afterwards, so what the admin
/// sees is what leaves.
/// </para>
/// <para>
/// <b>Rules.</b> Only a payout or refund row (<see cref="OutboundApprovalGate.ApprovalTypes"/>
/// — never a sweep), only while it is <c>PENDING</c> with no hash, only once.
/// One admin is enough (yönetici kararı, T169: the platform has a single admin
/// today — 2026-10-21 karar sayfası madde 20); every approval is audited with
/// the row's network, type, amount and recipient. An approval given while the
/// gate is open is still recorded — it does nothing until the gate closes.
/// </para>
/// </remarks>
public sealed class OutboundApprovalService : IOutboundApprovalService
{
    private readonly AppDbContext _db;
    private readonly IActiveDisputeReader _disputes;
    private readonly IStablecoinContractRegistry _contracts;
    private readonly IBlockchainNetworkSettingsProvider _networkSettings;
    private readonly TimeProvider _clock;
    private readonly ILogger<OutboundApprovalService> _logger;

    public OutboundApprovalService(
        AppDbContext db,
        IActiveDisputeReader disputes,
        IStablecoinContractRegistry contracts,
        IBlockchainNetworkSettingsProvider networkSettings,
        TimeProvider clock,
        ILogger<OutboundApprovalService> logger)
    {
        _db = db;
        _disputes = disputes;
        _contracts = contracts;
        _networkSettings = networkSettings;
        _clock = clock;
        _logger = logger;
    }

    public async Task<OutboundApprovalQueueDto> ListPendingAsync(CancellationToken cancellationToken)
    {
        var autoSend = await OutboundApprovalGate.IsAutoSendEnabledAsync(_db, cancellationToken);

        var open = _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.Status == BlockchainTransactionStatus.PENDING
                && b.TxHash == null
                && OutboundApprovalGate.ApprovalTypes.Contains(b.Type));

        // T177 — the rows whose recipient is on the sanctions list: shown even
        // when approved, and outside the 200-row cap of the approval queue.
        var recipients = await open
            .Select(b => new { b.Id, b.Network, b.ToAddress })
            .ToListAsync(cancellationToken);
        var listed = await SanctionedDestinations.FindListedAsync(
            _db, recipients.Select(r => r.ToAddress), cancellationToken);
        var sanctionedIds = recipients
            .Where(r => listed.Contains(r.Network, r.ToAddress))
            .Select(r => r.Id)
            .ToList();
        var waitingIds = await open
            .Where(b => b.ApprovedAt == null)
            .OrderBy(b => b.CreatedAt)
            .Take(200)
            .Select(b => b.Id)
            .ToListAsync(cancellationToken);
        var shownIds = waitingIds.Union(sanctionedIds).ToList();

        var rows = await open
            .Where(b => shownIds.Contains(b.Id))
            .OrderBy(b => b.CreatedAt)
            .Select(b => new
            {
                b.Id,
                b.TransactionId,
                b.Network,
                b.Type,
                b.Token,
                b.ActualTokenAddress,
                b.Amount,
                b.GasFee,
                b.ToAddress,
                b.RetryCount,
                b.CreatedAt,
            })
            .ToListAsync(cancellationToken);

        // T172t — the rows an approval would not send, and why.
        var states = await PayoutRefundExclusivity.ReadManyAsync(
            _db, _disputes, rows.Select(r => r.TransactionId).Distinct().ToList(), cancellationToken);

        // T169a — the deposit refund daily limit: every network's numbers and
        // the refunds it holds (AD42 releases one).
        var now = _clock.GetUtcNow().UtcDateTime;
        var limits = new List<DepositRefundLimitDto>();
        foreach (var network in Enum.GetValues<BlockchainNetwork>())
        {
            var settings = await _networkSettings.GetAsync(network, cancellationToken);
            var used = await DepositRefundDailyLimit.UsedAsync(_db, network, now, excludingId: null, cancellationToken);
            limits.Add(new DepositRefundLimitDto(network, settings.DepositRefundDailyLimitUsdt, used));
        }

        var held = await _db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(DepositRefundDailyLimit.IsHeld)
            .OrderBy(b => b.DepositRefundLimitHeldAt)
            .Take(200)
            .Select(b => new
            {
                b.Id,
                b.TransactionId,
                b.Network,
                b.Type,
                b.Token,
                b.ActualTokenAddress,
                b.Amount,
                b.GasFee,
                b.ToAddress,
                HeldAt = b.DepositRefundLimitHeldAt!.Value,
                b.ApprovedAt,
                b.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var heldListed = await SanctionedDestinations.FindListedAsync(
            _db, held.Select(r => r.ToAddress), cancellationToken);

        return new OutboundApprovalQueueDto(
            autoSend,
            rows.Select(r => new OutboundApprovalRowDto(
                    r.Id, r.TransactionId, r.Network, r.Type, r.Token,
                    OutboundTransferExpectation.ChainToken(r.Network, r.Type, r.Token, r.ActualTokenAddress, _contracts),
                    r.Amount, r.GasFee, r.ToAddress, r.RetryCount, r.CreatedAt,
                    states[r.TransactionId].BlockFor(r.Type, listed.Contains(r.Network, r.ToAddress))))
                .ToList(),
            limits,
            held.Select(r => new DepositRefundHeldRowDto(
                    r.Id, r.TransactionId, r.Network, r.Type,
                    OutboundTransferExpectation.ChainToken(r.Network, r.Type, r.Token, r.ActualTokenAddress, _contracts),
                    r.Amount, r.GasFee, r.ToAddress, r.HeldAt, r.ApprovedAt, r.CreatedAt,
                    heldListed.Contains(r.Network, r.ToAddress) ? OutboundBlockReason.DESTINATION_SANCTIONED : null))
                .ToList());
    }

    /// <summary>
    /// T169a AD42 — the admin decision the owner's rule allows ("ertesi gün ya
    /// da admin kararıyla devam eder"): one held refund may go past its
    /// network's deposit refund daily limit. Stamps the release and an audited
    /// <c>DEPOSIT_REFUND_LIMIT_RELEASED</c> row in one save and makes the row
    /// due now; nothing is sent here — the dispatcher's next tick sends it (the
    /// approval gate still applies) and counts it toward the window.
    /// </summary>
    public async Task<LimitReleaseResult> ReleaseDailyLimitAsync(
        Guid adminId, Guid blockchainTransactionId, string? ipAddress, CancellationToken cancellationToken)
    {
        var row = await _db.Set<BlockchainTransaction>()
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(b => b.Id == blockchainTransactionId, cancellationToken);
        if (row is null)
            return LimitReleaseResult.Fail(LimitReleaseError.RowNotFound, "No such blockchain transaction row.");
        if (row.DepositRefundLimitReleasedAt is not null)
            return LimitReleaseResult.Fail(LimitReleaseError.AlreadyReleased, "The row is already released.");
        var heldNow = row.Status == BlockchainTransactionStatus.PENDING
            && row.TxHash is null
            && row.DepositRefundLimitHeldAt is not null
            && row.DepositRefundCountedAt is null;
        if (!heldNow)
            return LimitReleaseResult.Fail(LimitReleaseError.RowNotHeld,
                $"The row is {row.Status} and not held by the deposit refund daily limit — only a held PENDING refund can be released.");

        // T177 — says it now instead of recording a release that sends nothing
        // (AD41 does the same). The dispatcher looks again before the send.
        var listed = await SanctionedDestinations.FindListedAsync(_db, [row.ToAddress], cancellationToken);
        if (listed.Contains(row.Network, row.ToAddress))
            return LimitReleaseResult.Fail(LimitReleaseError.DestinationSanctioned,
                "The recipient address is on the sanctions list; nothing is sent to it while it is listed.");

        var now = _clock.GetUtcNow().UtcDateTime;
        var limit = (await _networkSettings.GetAsync(row.Network, cancellationToken)).DepositRefundDailyLimitUsdt;
        var used = await DepositRefundDailyLimit.UsedAsync(_db, row.Network, now, excludingId: row.Id, cancellationToken);

        row.DepositRefundLimitReleasedAt = now;
        row.DepositRefundLimitReleasedByAdminId = adminId;
        row.NextAttemptAt = null;

        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = null,
            ActorId = adminId,
            ActorType = ActorType.ADMIN,
            Action = AuditAction.DEPOSIT_REFUND_LIMIT_RELEASED,
            EntityType = nameof(BlockchainTransaction),
            EntityId = row.Id.ToString("D"),
            OldValue = null,
            NewValue = JsonSerializer.Serialize(new
            {
                blockchainTransactionId = row.Id,
                transactionId = row.TransactionId,
                network = row.Network.ToString(),
                type = row.Type.ToString(),
                token = row.Token.ToString(),
                amount = row.Amount.ToString("0.######", CultureInfo.InvariantCulture),
                toAddress = row.ToAddress,
                limitUsdt = limit.ToString("0.######", CultureInfo.InvariantCulture),
                usedLast24hUsdt = used.ToString("0.######", CultureInfo.InvariantCulture),
                heldAt = row.DepositRefundLimitHeldAt,
            }),
            IpAddress = ipAddress,
            CreatedAt = now,
        });

        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogWarning(
            "DEPOSIT REFUND LIMIT RELEASED — row {Row} ({Type}, {Network}) {Amount} → {To} by admin {Admin} ({Used} of {Limit} USDT already sent from deposits in the last 24 h); the dispatcher sends it on its next tick.",
            row.Id, row.Type, row.Network, row.Amount, row.ToAddress, adminId, used, limit);

        return LimitReleaseResult.Ok(new DepositRefundLimitReleaseDto(
            row.Id, row.Network, row.Type, row.Amount, row.ToAddress, limit, used, now, adminId));
    }

    public async Task<ApprovalResult> ApproveAsync(
        Guid adminId, Guid blockchainTransactionId, string? ipAddress, CancellationToken cancellationToken)
    {
        var row = await _db.Set<BlockchainTransaction>()
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(b => b.Id == blockchainTransactionId, cancellationToken);
        if (row is null)
            return ApprovalResult.Fail(ApprovalError.RowNotFound, "No such blockchain transaction row.");
        if (!OutboundApprovalGate.RequiresApproval(row.Type))
            return ApprovalResult.Fail(ApprovalError.RowNotApprovable,
                $"A {row.Type} row is not a payout or refund; it never waits for an approval.");
        if (row.ApprovedAt is not null)
            return ApprovalResult.Fail(ApprovalError.AlreadyApproved,
                "The row is already approved.");
        if (row.Status != BlockchainTransactionStatus.PENDING || row.TxHash is not null)
            return ApprovalResult.Fail(ApprovalError.RowNotOpen,
                $"The row is {row.Status}{(row.TxHash is null ? string.Empty : " with a hash")} — only a PENDING row without a hash can be approved.");

        // T172t — says it now instead of recording an approval that sends
        // nothing. The dispatcher asks again before the send, so an approval
        // given earlier does not get past a later hold or dispute either.
        var state = await PayoutRefundExclusivity.ReadAsync(_db, _disputes, row.TransactionId, cancellationToken);
        // T177 — the same for a recipient on the sanctions list.
        var listed = await SanctionedDestinations.FindListedAsync(_db, [row.ToAddress], cancellationToken);
        if (state.BlockFor(row.Type, listed.Contains(row.Network, row.ToAddress)) is { } block)
            return ApprovalResult.Blocked(block);

        var now = _clock.GetUtcNow().UtcDateTime;
        row.ApprovedAt = now;
        row.ApprovedByAdminId = adminId;

        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = null,
            ActorId = adminId,
            ActorType = ActorType.ADMIN,
            Action = AuditAction.OUTBOUND_TRANSFER_APPROVED,
            EntityType = nameof(BlockchainTransaction),
            EntityId = row.Id.ToString("D"),
            OldValue = null,
            NewValue = JsonSerializer.Serialize(new
            {
                blockchainTransactionId = row.Id,
                transactionId = row.TransactionId,
                network = row.Network.ToString(),
                type = row.Type.ToString(),
                token = row.Token.ToString(),
                amount = row.Amount.ToString("0.######", CultureInfo.InvariantCulture),
                gasFee = row.GasFee?.ToString("0.######", CultureInfo.InvariantCulture),
                toAddress = row.ToAddress,
                retryCount = row.RetryCount,
            }),
            IpAddress = ipAddress,
            CreatedAt = now,
        });

        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogWarning(
            "OUTBOUND TRANSFER APPROVED — row {Row} ({Type}, {Network}) {Amount} → {To} by admin {Admin}; the dispatcher sends it on its next tick.",
            row.Id, row.Type, row.Network, row.Amount, row.ToAddress, adminId);

        return ApprovalResult.Ok(new OutboundApprovalDto(
            row.Id, row.Network, row.Type, row.Amount, row.ToAddress, now, adminId));
    }
}
