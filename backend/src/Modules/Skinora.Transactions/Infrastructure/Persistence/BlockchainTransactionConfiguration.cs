using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skinora.Shared.Persistence.Converters;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Infrastructure.Persistence;

/// <summary>
/// EF Core configuration for BlockchainTransaction entity — 06 §3.8, §4.1, §5.1, §5.2.
/// Includes type-dependent and status-dependent CHECK constraints.
/// </summary>
public class BlockchainTransactionConfiguration : IEntityTypeConfiguration<BlockchainTransaction>
{
    public void Configure(EntityTypeBuilder<BlockchainTransaction> builder)
    {
        builder.ToTable("BlockchainTransactions", t =>
        {
            // ===== Type-dependent CHECK constraints (06 §3.8) =====

            // BUYER_PAYMENT: PaymentAddressId NOT NULL, ActualTokenAddress NULL
            t.HasCheckConstraint("CK_BlockchainTransactions_Type_BuyerPayment",
                "(Type <> 'BUYER_PAYMENT') " +
                "OR (PaymentAddressId IS NOT NULL AND ActualTokenAddress IS NULL)");

            // WRONG_TOKEN_INCOMING: ActualTokenAddress NOT NULL, PaymentAddressId NOT NULL
            t.HasCheckConstraint("CK_BlockchainTransactions_Type_WrongTokenIncoming",
                "(Type <> 'WRONG_TOKEN_INCOMING') " +
                "OR (ActualTokenAddress IS NOT NULL AND PaymentAddressId IS NOT NULL)");

            // WRONG_TOKEN_REFUND: ActualTokenAddress NOT NULL, PaymentAddressId NULL
            t.HasCheckConstraint("CK_BlockchainTransactions_Type_WrongTokenRefund",
                "(Type <> 'WRONG_TOKEN_REFUND') " +
                "OR (ActualTokenAddress IS NOT NULL AND PaymentAddressId IS NULL)");

            // SPAM_TOKEN_INCOMING: ActualTokenAddress NOT NULL, PaymentAddressId NOT NULL
            t.HasCheckConstraint("CK_BlockchainTransactions_Type_SpamTokenIncoming",
                "(Type <> 'SPAM_TOKEN_INCOMING') " +
                "OR (ActualTokenAddress IS NOT NULL AND PaymentAddressId IS NOT NULL)");

            // Outbound transfers: PaymentAddressId NULL, ActualTokenAddress NULL
            // (SELLER_PAYOUT, BUYER_REFUND, EXCESS_REFUND, LATE_PAYMENT_REFUND, INCORRECT_AMOUNT_REFUND)
            t.HasCheckConstraint("CK_BlockchainTransactions_Type_Outbound",
                "(Type NOT IN ('SELLER_PAYOUT', 'BUYER_REFUND', 'EXCESS_REFUND', 'LATE_PAYMENT_REFUND', 'INCORRECT_AMOUNT_REFUND')) " +
                "OR (PaymentAddressId IS NULL AND ActualTokenAddress IS NULL)");

            // SWEEP (WP3): deposit → hot wallet, so it is anchored to the source
            // deposit PaymentAddress (PaymentAddressId NOT NULL) and is a
            // canonical-stablecoin transfer (ActualTokenAddress NULL). SWEEP is
            // intentionally NOT in the Outbound constraint above — that mandates
            // PaymentAddressId IS NULL, the opposite invariant. This positive
            // invariant mirrors BUYER_PAYMENT's shape and keeps the reconciliation
            // deposit-outflow attribution (which keys on PaymentAddressId) exact.
            t.HasCheckConstraint("CK_BlockchainTransactions_Type_Sweep",
                "(Type <> 'SWEEP') " +
                "OR (PaymentAddressId IS NOT NULL AND ActualTokenAddress IS NULL)");

            // REFUND_FEE_SWEEP (T160c): the same deposit → hot wallet shape as
            // SWEEP (deposit-anchored, the token it moves in Token, no wrong-
            // token contract), and every unit it moves is a collected refund
            // fee — so RefundFeeRecovered equals Amount.
            t.HasCheckConstraint("CK_BlockchainTransactions_Type_RefundFeeSweep",
                "(Type <> 'REFUND_FEE_SWEEP') " +
                "OR (PaymentAddressId IS NOT NULL AND ActualTokenAddress IS NULL " +
                "AND RefundFeeRecovered IS NOT NULL AND RefundFeeRecovered = Amount)");

            // RefundFeeRecovered (T160c) lives only on the two deposit → hot
            // wallet types and is positive (SweepQueueJob writes NULL, not 0,
            // when nothing is folded in).
            t.HasCheckConstraint("CK_BlockchainTransactions_RefundFeeRecovered",
                "(RefundFeeRecovered IS NULL) " +
                "OR (Type IN ('SWEEP', 'REFUND_FEE_SWEEP') AND RefundFeeRecovered > 0)");

            // ===== Status-dependent CHECK constraints (06 §3.8) =====

            // CONFIRMED: ConfirmedAt NOT NULL on every network; the 20-block
            // count is TRON's finality rule only (06 §1.4, T145). Ethereum
            // counts as confirmed when its block is `finalized` (11 §F8 K5,
            // 08 §3.7.4) — a chain fact the database cannot see, enforced by
            // the Ethereum service (T148/T151), not by a block count here.
            t.HasCheckConstraint("CK_BlockchainTransactions_Status_Confirmed",
                "(Status <> 'CONFIRMED') " +
                "OR (ConfirmedAt IS NOT NULL AND (Network <> 'TRON' OR ConfirmationCount >= 20))");

            // DETECTED: ConfirmationCount = 0
            t.HasCheckConstraint("CK_BlockchainTransactions_Status_Detected",
                "(Status <> 'DETECTED') " +
                "OR (ConfirmationCount = 0)");

            // FAILED: ConfirmedAt NULL
            t.HasCheckConstraint("CK_BlockchainTransactions_Status_Failed",
                "(Status <> 'FAILED') " +
                "OR (ConfirmedAt IS NULL)");

            // PENDING: ConfirmationCount < 20 on TRON (06 §1.4, T145). An
            // Ethereum row legitimately stays PENDING past 20 blocks while it
            // waits for `finalized` (~64–96 blocks), so the bound is TRON-only.
            t.HasCheckConstraint("CK_BlockchainTransactions_Status_Pending",
                "(Status <> 'PENDING') " +
                "OR (Network <> 'TRON' OR ConfirmationCount < 20)");

            // EventIndex (WP10 — 08 §3.4): NULL for outbound rows, otherwise a
            // non-negative on-chain log index for inbound monitored transfers.
            t.HasCheckConstraint("CK_BlockchainTransactions_EventIndex",
                "([EventIndex] IS NULL) OR ([EventIndex] >= 0)");

            // T176 (06 §3.8) — a result belongs to a confirmed buyer payment, a
            // source payment to a refund.
            t.HasCheckConstraint("CK_BlockchainTransactions_PaymentOutcome",
                "(PaymentOutcome IS NULL) " +
                "OR (Type = 'BUYER_PAYMENT' AND Status = 'CONFIRMED')");
            t.HasCheckConstraint("CK_BlockchainTransactions_RefundSourcePaymentId",
                "(RefundSourcePaymentId IS NULL) " +
                "OR (Type IN ('BUYER_REFUND', 'EXCESS_REFUND', 'WRONG_TOKEN_REFUND', 'LATE_PAYMENT_REFUND', 'INCORRECT_AMOUNT_REFUND'))");

            // T181 (06 §3.8) — an admin decides only on a payment without a
            // block time; only a payment below the refund minimum is weighed
            // again. The IS NOT NULL is needed: a CHECK passes on UNKNOWN.
            t.HasCheckConstraint("CK_BlockchainTransactions_PaymentTimingDecision",
                "(PaymentTimingDecision IS NULL) " +
                "OR (Type = 'BUYER_PAYMENT' AND BlockTime IS NULL)");
            t.HasCheckConstraint("CK_BlockchainTransactions_RefundEvaluatedAt",
                "(RefundEvaluatedAt IS NULL) " +
                "OR (PaymentOutcome IS NOT NULL AND PaymentOutcome IN ('REFUND_BLOCKED', 'REFUND_QUEUED'))");
        });

        // --- Primary key ---
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();

        // --- Fields ---
        builder.Property(b => b.TransactionId)
            .IsRequired();

        // T176 — bounded: part of the refund source index (06 §5.1).
        builder.Property(b => b.Type)
            .IsRequired()
            .HasMaxLength(40);

        // 06 §1.4 (T145) — network of the transfer; NOT NULL, existing rows
        // were backfilled to TRON by the migration.
        builder.Property(b => b.Network)
            .IsRequired()
            .HasMaxLength(20);

        // On-chain identifiers are stored in the canonical form (06 §1.4):
        // EVM 0x-hex lowercase, TRON values unchanged.
        builder.Property(b => b.TxHash)
            .HasMaxLength(100)
            .HasConversion(CanonicalChainIdentifierConverter.Instance);

        // WP10 (08 §3.4) — on-chain event index; nullable for outbound rows.
        builder.Property(b => b.EventIndex);

        builder.Property(b => b.FromAddress)
            .IsRequired()
            .HasMaxLength(50)
            .HasConversion(CanonicalChainIdentifierConverter.Instance);

        builder.Property(b => b.ToAddress)
            .IsRequired()
            .HasMaxLength(50)
            .HasConversion(CanonicalChainIdentifierConverter.Instance);

        builder.Property(b => b.Amount)
            .IsRequired()
            .HasPrecision(18, 6);

        builder.Property(b => b.Token)
            .IsRequired();

        builder.Property(b => b.ActualTokenAddress)
            .HasMaxLength(50)
            .HasConversion(CanonicalChainIdentifierConverter.Instance);

        builder.Property(b => b.GasFee)
            .HasPrecision(18, 6);

        // Realized on-chain cost, filled at confirmation. Nullable and
        // deliberately unconstrained: 0 is a real, common answer (delegated
        // energy, or a contract that pays for its callers) and must not be
        // confused with "not measured", which is NULL.
        builder.Property(b => b.RealizedFeeSun);
        builder.Property(b => b.EnergyUsageTotal);
        builder.Property(b => b.OriginEnergyUsage);

        // T154 — Ethereum's realized fee in wei: an integer column, never a
        // float. 0 is a real answer here too, NULL is "not measured".
        builder.Property(b => b.RealizedFeeWei)
            .HasPrecision(38, 0);

        // T160c — refund fees this deposit → hot wallet transfer carries.
        builder.Property(b => b.RefundFeeRecovered)
            .HasPrecision(18, 6);

        // T160c düzeltme turu — what the platform spent for the transfer
        // (native smallest unit, exact integer) and its USDT value at the
        // confirmation price. NULL = not measured; 0 is a real answer.
        builder.Property(b => b.PlatformNetworkCost)
            .HasPrecision(38, 0);
        builder.Property(b => b.PlatformNetworkCostUsdt)
            .HasPrecision(18, 6);

        builder.Property(b => b.Status)
            .IsRequired();

        builder.Property(b => b.ConfirmationCount)
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(b => b.RetryCount)
            .IsRequired()
            .HasDefaultValue(0);

        // NextAttemptAt — T73 retry scheduling. NULL = eligible immediately;
        // dispatcher sets it to `now + retryInterval` after a transient failure.
        builder.Property(b => b.NextAttemptAt);

        builder.Property(b => b.ErrorMessage)
            .HasMaxLength(500);

        // T172t — set before the row is handed to the signer (06 §3.8).
        builder.Property(b => b.DispatchStartedAt);

        // T169 — admin approval of an outbound payout/refund (07 §9.35). Both
        // NULL until an admin approves; the dispatcher reads ApprovedAt while
        // outbound.auto_send_enabled is false. No FK: the approver is also on
        // the OUTBOUND_TRANSFER_APPROVED audit row.
        builder.Property(b => b.ApprovedAt);
        builder.Property(b => b.ApprovedByAdminId);

        // T169a — the deposit refund daily limit (08 §3.3c). All NULL until the
        // dispatcher counts / holds the row, or an admin releases it (AD42).
        // No FK on the admin, as for ApprovedByAdminId (audit row carries it).
        builder.Property(b => b.DepositRefundCountedAt);
        builder.Property(b => b.DepositRefundLimitHeldAt);
        builder.Property(b => b.DepositRefundLimitReleasedAt);
        builder.Property(b => b.DepositRefundLimitReleasedByAdminId);

        // T176 — the payment's lasting result (06 §2.32).
        builder.Property(b => b.PaymentOutcome)
            .HasMaxLength(20);

        // T181 — the payment's block time and what depends on it (06 §3.8).
        builder.Property(b => b.BlockTime);
        builder.Property(b => b.PaymentTimingDecision)
            .HasMaxLength(10);
        builder.Property(b => b.RefundEvaluatedAt);

        builder.Property(b => b.CreatedAt)
            .IsRequired();

        // --- Relationships (06 §4.1) ---
        // T176 — refund → the incoming row it returns (self reference).
        builder.HasOne<BlockchainTransaction>()
            .WithMany()
            .HasForeignKey(b => b.RefundSourcePaymentId)
            .OnDelete(DeleteBehavior.NoAction);

        // BlockchainTransaction → Transaction (N:1)
        builder.HasOne(b => b.Transaction)
            .WithMany(t => t.BlockchainTransactions)
            .HasForeignKey(b => b.TransactionId);

        // BlockchainTransaction → PaymentAddress (N:1, optional)
        // Configured in PaymentAddressConfiguration via HasMany

        // --- Unique constraints (06 §5.1) ---
        // WP10 (08 §3.4) — per-event uniqueness so a single transaction
        // carrying several Transfer events to the deposit address is recorded
        // once per event rather than collapsed to one row. Filtered on
        // [TxHash] IS NOT NULL (NULL before broadcast). Outbound rows have
        // EventIndex NULL but each broadcast yields a distinct TxHash, so
        // (distinctTxHash, NULL) pairs never collide; inbound rows carry a
        // real >= 0 index. T145 (06 §1.4) leads the key with Network: a hash
        // is only unique within the chain that produced it.
        builder.HasIndex(b => new { b.Network, b.TxHash, b.EventIndex })
            .IsUnique()
            .HasFilter("[TxHash] IS NOT NULL")
            .HasDatabaseName("UQ_BlockchainTransactions_Network_TxHash_EventIndex");

        // WP1 F1 (S2 money-safety) — at most one SELLER_PAYOUT row per
        // transaction. Database-level backstop behind SellerPayoutQueueJob's
        // [DisableConcurrentExecution] lock: two overlapping producer ticks
        // cannot queue duplicate payouts → no double-pay. Refund / other
        // outbound types are intentionally unconstrained (a transaction may
        // legitimately accumulate several refund rows). Named overload so this
        // coexists with the non-unique IX_BlockchainTransactions_TransactionId.
        builder.HasIndex(b => b.TransactionId, "UQ_BlockchainTransactions_SellerPayout_TransactionId")
            .IsUnique()
            .HasFilter("[Type] = 'SELLER_PAYOUT'");

        // WP2 F1-parity (S2 money-safety) — at most one BUYER_REFUND row per
        // transaction. Database-level backstop behind PaymentRefundToBuyerConsumer's
        // AnyAsync + catch(DbUpdateException) guards: an at-least-once outbox
        // redelivery that slips past the existence check cannot queue a duplicate
        // refund → no double-refund. Legitimate because all three publish sites
        // (delivery timeout, admin-cancel, emergency-hold-release-cancel) are
        // terminal transitions and a transaction is cancelled exactly once. The
        // OTHER outbound refund types stay unconstrained (a transaction may
        // legitimately accumulate several refund rows of different types). Named
        // overload so it coexists with IX_BlockchainTransactions_TransactionId.
        builder.HasIndex(b => b.TransactionId, "UQ_BlockchainTransactions_BuyerRefund_TransactionId")
            .IsUnique()
            .HasFilter("[Type] = 'BUYER_REFUND'");

        // WP3 (S2 money-safety) — at most one SWEEP row per transaction.
        // Database-level backstop behind SweepQueueJob's [DisableConcurrentExecution]
        // lock + AnyAsync guard: two overlapping producer ticks cannot queue
        // duplicate sweeps → no double-sweep of the same deposit (which would
        // double-credit the hot wallet in reconciliation). A transaction sweeps
        // exactly one deposit (its 1:1 PaymentAddress). Named overload so it
        // coexists with the non-unique IX_BlockchainTransactions_TransactionId.
        builder.HasIndex(b => b.TransactionId, "UQ_BlockchainTransactions_Sweep_TransactionId")
            .IsUnique()
            .HasFilter("[Type] = 'SWEEP'");

        // T160c (S2 money-safety) — at most one REFUND_FEE_SWEEP in flight per
        // transaction (the job moves one token at a time and waits for nothing
        // to be in flight on the deposit). RefundFeeSweepQueueJob computes what
        // is still owed from the ledger and counts every non-FAILED collection
        // row, so a second row can only appear if two producer ticks
        // interleave; this filtered index is the database-level backstop
        // behind its [DisableConcurrentExecution] lock. Several rows over time
        // stay legal (a late payment refunded after a collection leaves a new
        // fee; a USDC fee goes after the USDT one is final).
        builder.HasIndex(b => b.TransactionId, "UQ_BlockchainTransactions_RefundFeeSweep_InFlight")
            .IsUnique()
            .HasFilter("[Type] = 'REFUND_FEE_SWEEP' AND [Status] IN ('PENDING', 'DETECTED')");

        // T176 (S2 money-safety) — one refund of a type per incoming row: the
        // database stops a second refund of the same payment.
        builder.HasIndex(b => new { b.RefundSourcePaymentId, b.Type })
            .IsUnique()
            .HasFilter("[RefundSourcePaymentId] IS NOT NULL")
            .HasDatabaseName("UQ_BlockchainTransactions_RefundSourcePaymentId_Type");

        // --- Performance indexes (06 §5.2) ---
        // T176 — the periodic scan for confirmed payments without a result.
        builder.HasIndex(b => b.CreatedAt, "IX_BlockchainTransactions_UndecidedPayment")
            .IncludeProperties(b => b.TransactionId)
            .HasFilter("[Type] = 'BUYER_PAYMENT' AND [Status] = 'CONFIRMED' AND [PaymentOutcome] IS NULL");

        // T181 — the daily weighing of payments below the refund minimum (05 §12.7).
        builder.HasIndex(b => b.RefundEvaluatedAt)
            .HasFilter("[PaymentOutcome] = 'REFUND_BLOCKED'")
            .HasDatabaseName("IX_BlockchainTransactions_RefundEvaluatedAt_Blocked");

        builder.HasIndex(b => b.TransactionId)
            .HasDatabaseName("IX_BlockchainTransactions_TransactionId");

        builder.HasIndex(b => b.Status)
            .HasFilter("[Status] = 'PENDING'")
            .HasDatabaseName("IX_BlockchainTransactions_Status_Pending");

        // T73 dispatcher hot path — composite covers the "Status=PENDING AND
        // (NextAttemptAt IS NULL OR NextAttemptAt <= @now)" lookup that runs
        // every minute. ORDER BY CreatedAt keeps the dispatcher fair (oldest
        // refund first) on backlogs.
        builder.HasIndex(b => new { b.Status, b.NextAttemptAt, b.CreatedAt })
            .HasFilter("[Status] = 'PENDING'")
            .HasDatabaseName("IX_BlockchainTransactions_DispatchScan");

        builder.HasIndex(b => b.FromAddress)
            .HasDatabaseName("IX_BlockchainTransactions_FromAddress");

        // T172s — the monitoring screens read by time range (06 §5.2).
        builder.HasIndex(b => b.CreatedAt)
            .HasDatabaseName("IX_BlockchainTransactions_CreatedAt");
    }
}
