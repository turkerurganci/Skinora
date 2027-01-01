using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Domain;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Application.Transfers;

/// <summary>Why a payout or refund row may not leave right now (07 §9.35 <c>blockReason</c>).</summary>
public enum OutboundBlockReason
{
    /// <summary>The transaction is under emergency hold. Temporary.</summary>
    TRANSACTION_ON_HOLD,

    /// <summary>Payout only: the transaction has an open or escalated dispute. Temporary.</summary>
    ACTIVE_DISPUTE,

    /// <summary>Payout only: the transaction went the refund way. Permanent — the row is closed.</summary>
    REFUND_STARTED,

    /// <summary>Buyer refund only: the seller's payout left, or it is unknown whether it did.</summary>
    PAYOUT_MAY_HAVE_LEFT,

    /// <summary>
    /// Payout and every refund: the recipient is on the active sanctions list
    /// (<see cref="SanctionedDestinations"/>). Lasts until the address is taken
    /// off the list.
    /// </summary>
    DESTINATION_SANCTIONED,
}

/// <summary>
/// T172t (⚠ PARA) — one transaction's money leaves once: to the seller or back
/// to the buyer, never both, and not while the transaction is frozen or
/// disputed. The single definition of that rule, read by the dispatcher (right
/// before every send), the admin approval (AD40/AD41), the buyer-favour ruling
/// (AD29) and the refund consumer.
/// </summary>
/// <remarks>
/// <para>
/// <b>Before.</b> <see cref="SellerPayoutQueueJob"/> checked the hold and the
/// dispute only when it wrote the payout row. A row waiting for an approval,
/// the fee cap or a retry could stay queued for days, and a dispute or hold
/// opened meanwhile did not stop it; a buyer-favour ruling then queued a refund
/// next to it and both could be sent (after the sweep both from the hot wallet).
/// </para>
/// <para>
/// <b>The race.</b> <see cref="ClaimAsync"/> takes the parent
/// <c>Transactions</c> row's exclusive lock with an UPDATE (the same way
/// <see cref="DepositRefundDailyLimit.LockAsync"/> takes its lock), re-reads
/// the state under it, stamps <see cref="BlockchainTransaction.DispatchStartedAt"/>
/// and commits — all before the request reaches the signer. A dispute, hold or
/// ruling that committed first is seen and nothing is sent. One that was only
/// loaded before the claim fails its own save, because the UPDATE moved the
/// row's <c>RowVersion</c>. One that starts after the claim sees the stamp.
/// Lock order everywhere: Transactions, then BlockchainTransactions.
/// </para>
/// <para>
/// <b>Disputes are read twice.</b> <c>Transaction.HasActiveDispute</c> and,
/// next to it, the open dispute rows (<see cref="IActiveDisputeReader"/>, read
/// without a lock): one of them is enough to hold the payout back.
/// </para>
/// <para>
/// <b>What is not covered on purpose.</b> Refunds other than
/// <c>BUYER_REFUND</c> (excess, wrong token, late or incorrect amount) return
/// money that is not the escrowed total, and sweeps stay inside the platform. A
/// dispute does not stop a buyer refund: the transaction is already terminal
/// and the refund is what the buyer asks for.
/// </para>
/// <para>
/// <b>Sanctioned recipient (T177).</b> Checked for every one of those types,
/// under the same lock and just before the stamp: <see cref="ClaimAsync"/> for
/// the payout and the buyer refund, <see cref="ClaimOtherRefundAsync"/> for the
/// other refunds.
/// </para>
/// </remarks>
public static class PayoutRefundExclusivity
{
    /// <summary>
    /// The <c>ErrorMessage</c> code of a payout closed because its transaction
    /// went the refund way. The row is <c>FAILED</c> like any row that will
    /// never leave; the code tells it apart from a transfer that failed.
    /// </summary>
    public const string SupersededPayoutCode = "REFUND_SUPERSEDED_PAYOUT";

    /// <summary>
    /// The note an operator puts on a row re-created by a restore (DEPLOY_RUNBOOK
    /// §N.8): the transfer may be on chain although the row does not know its hash.
    /// </summary>
    private const string PostRestoreDuplicateMarker = "POST_RESTORE_DUPLICATE";

    /// <summary>Statuses that end the transaction without paying the seller.</summary>
    private static readonly TransactionStatus[] RefundPathStatuses = TransactionStatusSets.Cancelled;

    /// <summary>
    /// The transfer is on chain, or was handed to the signer without a definite
    /// "not signed" answer. A <c>FAILED</c> row with a hash was reverted on
    /// chain: its money did not leave.
    /// </summary>
    public static readonly Expression<Func<BlockchainTransaction, bool>> MayHaveLeft = b =>
        b.Status == BlockchainTransactionStatus.DETECTED
        || b.Status == BlockchainTransactionStatus.CONFIRMED
        || (b.Status == BlockchainTransactionStatus.PENDING
            && (b.TxHash != null || b.DispatchStartedAt != null))
        || (b.Status == BlockchainTransactionStatus.FAILED
            && b.TxHash == null
            && (b.DispatchStartedAt != null
                || (b.ErrorMessage != null && b.ErrorMessage.StartsWith(PostRestoreDuplicateMarker))));

    /// <summary>A row that was never handed to the signer and still could be.</summary>
    public static readonly Expression<Func<BlockchainTransaction, bool>> IsUnsent = b =>
        b.Status == BlockchainTransactionStatus.PENDING
        && b.TxHash == null
        && b.DispatchStartedAt == null;

    /// <summary>False only for a payout closed for a refund: <c>FAILED</c>, but not a transfer that failed.</summary>
    public static readonly Expression<Func<BlockchainTransaction, bool>> IsNotSupersededPayout = b =>
        b.Type != BlockchainTransactionType.SELLER_PAYOUT
        || b.Status != BlockchainTransactionStatus.FAILED
        || b.ErrorMessage == null
        || !b.ErrorMessage.StartsWith(SupersededPayoutCode);

    /// <summary>The rule applies to the seller's payout and the buyer's refund of the escrowed total.</summary>
    public static bool Applies(BlockchainTransactionType type) =>
        type is BlockchainTransactionType.SELLER_PAYOUT or BlockchainTransactionType.BUYER_REFUND;

    /// <summary>The facts the rule reads about one transaction.</summary>
    public sealed record State(
        bool IsOnHold,
        bool HasActiveDispute,
        bool OnRefundPath,
        bool PayoutMayHaveLeft,
        bool HasUnsentPayout)
    {
        /// <summary>Why a row of <paramref name="type"/> may not leave; null = it may.</summary>
        /// <param name="type">The row's type.</param>
        /// <param name="destinationSanctioned">
        /// The row's recipient is on the list. Named before a hold or dispute,
        /// because it outlasts them; after the two reasons that settle the row
        /// itself (it is closed, or a person has to look at the chain first).
        /// </param>
        public OutboundBlockReason? BlockFor(BlockchainTransactionType type, bool destinationSanctioned) => type switch
        {
            BlockchainTransactionType.SELLER_PAYOUT =>
                OnRefundPath ? OutboundBlockReason.REFUND_STARTED
                : destinationSanctioned ? OutboundBlockReason.DESTINATION_SANCTIONED
                : IsOnHold ? OutboundBlockReason.TRANSACTION_ON_HOLD
                : HasActiveDispute ? OutboundBlockReason.ACTIVE_DISPUTE
                : null,
            BlockchainTransactionType.BUYER_REFUND =>
                PayoutMayHaveLeft ? OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT
                : destinationSanctioned ? OutboundBlockReason.DESTINATION_SANCTIONED
                : IsOnHold ? OutboundBlockReason.TRANSACTION_ON_HOLD
                : null,
            _ => destinationSanctioned && SanctionedDestinations.Types.Contains(type)
                ? OutboundBlockReason.DESTINATION_SANCTIONED
                : null,
        };
    }

    /// <summary>The seller's payout of one transaction, for the refund side.</summary>
    public sealed record PayoutState(bool MayHaveLeft, bool IsUnsent);

    public static async Task<PayoutState> ReadPayoutAsync(
        AppDbContext db, Guid transactionId, CancellationToken cancellationToken)
    {
        var payouts = db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.TransactionId == transactionId && b.Type == BlockchainTransactionType.SELLER_PAYOUT);
        return new PayoutState(
            await payouts.Where(MayHaveLeft).AnyAsync(cancellationToken),
            await payouts.Where(IsUnsent).AnyAsync(cancellationToken));
    }

    public static async Task<State> ReadAsync(
        AppDbContext db, IActiveDisputeReader disputes, Guid transactionId, CancellationToken cancellationToken) =>
        (await ReadManyAsync(db, disputes, [transactionId], cancellationToken)).GetValueOrDefault(transactionId)
        ?? throw new InvalidOperationException($"Transaction {transactionId} does not exist.");

    /// <summary>The state of several transactions, always read from the database.</summary>
    public static async Task<IReadOnlyDictionary<Guid, State>> ReadManyAsync(
        AppDbContext db, IActiveDisputeReader disputes, IReadOnlyCollection<Guid> transactionIds,
        CancellationToken cancellationToken)
    {
        if (transactionIds.Count == 0) return new Dictionary<Guid, State>();

        var transactions = await db.Set<Transaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(t => transactionIds.Contains(t.Id))
            .Select(t => new { t.Id, t.IsOnHold, t.HasActiveDispute, t.Status, t.DeliveryReversedAt })
            .ToListAsync(cancellationToken);
        var disputed = await disputes.FindDisputedAsync(transactionIds, cancellationToken);

        var rows = db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => transactionIds.Contains(b.TransactionId));
        var refunded = await rows
            .Where(b => b.Type == BlockchainTransactionType.BUYER_REFUND)
            .Select(b => b.TransactionId)
            .ToListAsync(cancellationToken);
        var payouts = rows.Where(b => b.Type == BlockchainTransactionType.SELLER_PAYOUT);
        var left = await payouts.Where(MayHaveLeft).Select(b => b.TransactionId).ToListAsync(cancellationToken);
        var unsent = await payouts.Where(IsUnsent).Select(b => b.TransactionId).ToListAsync(cancellationToken);

        return transactions.ToDictionary(
            t => t.Id,
            t => new State(
                t.IsOnHold,
                t.HasActiveDispute || disputed.Contains(t.Id),
                RefundPathStatuses.Contains(t.Status) || t.DeliveryReversedAt is not null || refunded.Contains(t.Id),
                left.Contains(t.Id),
                unsent.Contains(t.Id)));
    }

    /// <summary>The outcome of <see cref="ClaimAsync"/>.</summary>
    /// <param name="Granted">True: the row may be handed to the signer now.</param>
    /// <param name="FirstAttempt">This claim set the stamp, so a definite "not signed" answer may clear it.</param>
    /// <param name="Block">Why not, when it is the rule that refused; null when the row itself was no longer open.</param>
    /// <param name="PayoutClosed">An unsent payout was closed for good by this claim.</param>
    /// <param name="Sender">
    /// Granted: the account stored with the stamp. On a later attempt it is the
    /// first one's, whatever is configured today; empty = none was recorded.
    /// </param>
    public sealed record Claim(
        bool Granted, bool FirstAttempt, OutboundBlockReason? Block, bool PayoutClosed, string? Sender = null);

    /// <summary>
    /// The last check before a payout or buyer refund is handed to the signer.
    /// Granted: <see cref="BlockchainTransaction.DispatchStartedAt"/> is
    /// committed, together with the sender (<see cref="DispatchStamp"/>).
    /// Refused: the row is as it was (PENDING, no retry spent), except
    /// that an unsent payout of a refunded transaction is closed.
    /// </summary>
    /// <param name="sender">The account the service is about to send from; whoever sends must name it.</param>
    public static async Task<Claim> ClaimAsync(
        AppDbContext db, IActiveDisputeReader disputes, Guid rowId, Guid transactionId,
        BlockchainTransactionType type, DateTime now, CancellationToken cancellationToken, string? sender = null)
    {
        await using var dbTx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockTransactionAsync(db, transactionId, cancellationToken);

        var state = await ReadAsync(db, disputes, transactionId, cancellationToken);
        var sanctioned = await SanctionedDestinations.IsRowListedAsync(db, rowId, cancellationToken);
        var block = state.BlockFor(type, sanctioned);
        if (block == OutboundBlockReason.REFUND_STARTED)
        {
            var closed = await CloseUnsentPayoutAsync(db, transactionId, null, now, cancellationToken);
            await dbTx.CommitAsync(cancellationToken);
            return new Claim(false, false, block, closed);
        }
        if (block is not null)
        {
            await dbTx.RollbackAsync(cancellationToken);
            return new Claim(false, false, block, false);
        }

        var payoutClosed = false;
        if (type == BlockchainTransactionType.BUYER_REFUND && state.HasUnsentPayout)
        {
            payoutClosed = await CloseUnsentPayoutAsync(db, transactionId, null, now, cancellationToken);
            // The closure tool may bind a hash to the payout without the
            // transaction's lock; then there was nothing left to close.
            if (!payoutClosed)
            {
                await dbTx.RollbackAsync(cancellationToken);
                return new Claim(false, false, OutboundBlockReason.PAYOUT_MAY_HAVE_LEFT, false);
            }
        }

        var row = db.Set<BlockchainTransaction>()
            .IgnoreQueryFilters()
            .Where(b => b.Id == rowId
                && b.Status == BlockchainTransactionStatus.PENDING
                && b.TxHash == null);
        var first = await DispatchStamp.TrySetAsync(row, now, sender, cancellationToken);
        var stored = first
            ? sender
            : await row.Select(b => b.FromAddress).SingleOrDefaultAsync(cancellationToken);
        if (!first && stored is null)
        {
            await dbTx.RollbackAsync(cancellationToken);
            return new Claim(false, false, null, false);
        }

        await dbTx.CommitAsync(cancellationToken);
        return new Claim(true, first, null, payoutClosed, stored);
    }

    /// <summary>
    /// T177 — the last check before a refund other than <c>BUYER_REFUND</c> is
    /// handed to the signer: the recipient against the sanctions list, under the
    /// same lock as <see cref="ClaimAsync"/>. Refused: nothing is written here.
    /// The daily limit weighed the refund before this call, so its stamp
    /// (<see cref="BlockchainTransaction.DepositRefundCountedAt"/>) stays: a
    /// refund refused here takes room in the network's limit for up to 24 hours,
    /// although nothing was sent.
    /// </summary>
    /// <param name="singleAttempt">
    /// The network sends the row at most once without a definite answer
    /// (<see cref="SingleAttemptSends"/>): the row is stamped here. Granted
    /// without <see cref="Claim.FirstAttempt"/> then means it was handed over
    /// before and must not be sent again. Other networks leave the row unstamped.
    /// </param>
    public static async Task<Claim> ClaimOtherRefundAsync(
        AppDbContext db, Guid rowId, Guid transactionId, bool singleAttempt, DateTime now,
        CancellationToken cancellationToken, string? sender = null)
    {
        await using var dbTx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockTransactionAsync(db, transactionId, cancellationToken);

        if (await SanctionedDestinations.IsRowListedAsync(db, rowId, cancellationToken))
        {
            await dbTx.RollbackAsync(cancellationToken);
            return new Claim(false, false, OutboundBlockReason.DESTINATION_SANCTIONED, false);
        }

        var first = singleAttempt
            && await SingleAttemptSends.TryStampAsync(db, rowId, now, cancellationToken, sender);
        await dbTx.CommitAsync(cancellationToken);
        return new Claim(true, first, null, false, sender);
    }

    /// <summary>
    /// Closes the transaction's payout if it was never handed to the signer, and
    /// writes the audit row. The caller holds the transaction's lock (or saved
    /// the transaction in the same database transaction) and commits.
    /// </summary>
    /// <returns>True when a payout was closed.</returns>
    public static async Task<bool> CloseUnsentPayoutAsync(
        AppDbContext db, Guid transactionId, Guid? adminId, DateTime now, CancellationToken cancellationToken)
    {
        var unsent = db.Set<BlockchainTransaction>()
            .IgnoreQueryFilters()
            .Where(b => b.TransactionId == transactionId && b.Type == BlockchainTransactionType.SELLER_PAYOUT)
            .Where(IsUnsent);
        var payout = await unsent.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (payout is null) return false;

        const string note = SupersededPayoutCode
            + ": closed before it was sent — the transaction went the refund way (T172t).";
        var updated = await unsent
            .Where(b => b.Id == payout.Id)
            .ExecuteUpdateAsync(u => u
                .SetProperty(b => b.Status, BlockchainTransactionStatus.FAILED)
                .SetProperty(b => b.NextAttemptAt, (DateTime?)null)
                .SetProperty(b => b.ErrorMessage, note), cancellationToken);
        if (updated != 1) return false;

        var audit = new AuditLog
        {
            UserId = null,
            ActorId = adminId ?? SeedConstants.SystemUserId,
            ActorType = adminId is null ? ActorType.SYSTEM : ActorType.ADMIN,
            Action = AuditAction.SELLER_PAYOUT_CLOSED_FOR_REFUND,
            EntityType = nameof(BlockchainTransaction),
            EntityId = payout.Id.ToString("D"),
            OldValue = null,
            NewValue = JsonSerializer.Serialize(new
            {
                blockchainTransactionId = payout.Id,
                transactionId,
                network = payout.Network.ToString(),
                type = payout.Type.ToString(),
                token = payout.Token.ToString(),
                amount = payout.Amount.ToString("0.######", CultureInfo.InvariantCulture),
                toAddress = payout.ToAddress,
                approvedAt = payout.ApprovedAt,
            }),
            IpAddress = null,
            CreatedAt = now,
        };
        db.Set<AuditLog>().Add(audit);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>A PENDING payout or refund that may not leave right now.</summary>
    /// <param name="DestinationSanctioned">
    /// The recipient is on the sanctions list, whichever <paramref name="Reason"/> is named.
    /// </param>
    public sealed record BlockedRow(
        Guid Id, Guid TransactionId, BlockchainTransactionType Type, OutboundBlockReason Reason,
        BlockchainNetwork Network, DateTime CreatedAt, bool DestinationSanctioned);

    /// <summary>
    /// Every queued payout and refund that is blocked, for lists and
    /// batches: a blocked row takes no batch slot, raises no "waiting for
    /// approval" and no stalled-queue alarm. The decision before a send is
    /// <see cref="ClaimAsync"/> / <see cref="ClaimOtherRefundAsync"/>, under the lock.
    /// </summary>
    /// <remarks>
    /// Read one table at a time on purpose: a query joining the two tables takes
    /// its shared locks in the opposite order to a ruling and deadlocks with it.
    /// </remarks>
    public static async Task<IReadOnlyList<BlockedRow>> ReadBlockedRowsAsync(
        AppDbContext db, IActiveDisputeReader disputes, CancellationToken cancellationToken)
    {
        var queued = await db.Set<BlockchainTransaction>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(b => b.Status == BlockchainTransactionStatus.PENDING
                && SanctionedDestinations.Types.Contains(b.Type))
            .Select(b => new { b.Id, b.TransactionId, b.Type, b.Network, b.ToAddress, b.CreatedAt })
            .ToListAsync(cancellationToken);
        var listed = await SanctionedDestinations.FindListedAsync(
            db, queued.Select(b => b.ToAddress), cancellationToken);
        var states = await ReadManyAsync(
            db, disputes, queued.Select(b => b.TransactionId).Distinct().ToList(), cancellationToken);

        var blocked = new List<BlockedRow>();
        foreach (var row in queued)
        {
            var sanctioned = listed.Contains(row.Network, row.ToAddress);
            if (states[row.TransactionId].BlockFor(row.Type, sanctioned) is { } reason)
                blocked.Add(new BlockedRow(
                    row.Id, row.TransactionId, row.Type, reason, row.Network, row.CreatedAt, sanctioned));
        }
        return blocked;
    }

    /// <summary>
    /// Closes the payout of a transaction that went the refund way without
    /// closing it itself (e.g. a payout queued in the same moment as a ruling),
    /// after checking again under the transaction's lock.
    /// </summary>
    /// <returns>True when a payout was closed; false also when it may have left.</returns>
    public static async Task<bool> CloseSupersededPayoutAsync(
        AppDbContext db, IActiveDisputeReader disputes, Guid transactionId, DateTime now,
        CancellationToken cancellationToken)
    {
        await using var dbTx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockTransactionAsync(db, transactionId, cancellationToken);
        var state = await ReadAsync(db, disputes, transactionId, cancellationToken);
        var closed = state.OnRefundPath
            && await CloseUnsentPayoutAsync(db, transactionId, null, now, cancellationToken);
        await dbTx.CommitAsync(cancellationToken);
        return closed;
    }

    /// <summary>
    /// Exclusive lock on the transaction's row until the caller's database
    /// transaction ends. Writing the row (unchanged) also moves its
    /// <c>RowVersion</c>: a writer that read it earlier cannot save over the claim.
    /// The retry tool (T179) takes the same lock before it opens a failed row.
    /// </summary>
    public static async Task LockTransactionAsync(
        AppDbContext db, Guid transactionId, CancellationToken cancellationToken)
    {
        var updated = await db.Set<Transaction>()
            .IgnoreQueryFilters()
            .Where(t => t.Id == transactionId)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.UpdatedAt, t => t.UpdatedAt), cancellationToken);
        if (updated != 1)
            throw new InvalidOperationException($"Transaction {transactionId} could not be locked; nothing is sent.");
    }
}
