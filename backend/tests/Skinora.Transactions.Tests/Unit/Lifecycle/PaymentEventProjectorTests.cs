using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Lifecycle;
using static Skinora.Transactions.Application.Lifecycle.PaymentEventProjector;

namespace Skinora.Transactions.Tests.Unit.Lifecycle;

/// <summary>
/// T172i K2 — the pure half of <see cref="PaymentEventProjector"/>: which
/// ledger rows become which 07 §7.5 <c>paymentEvents</c> entries.
/// </summary>
public class PaymentEventProjectorTests
{
    private static readonly Guid TxId = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
    private const decimal Expected = 104.90m;

    private static TransactionFacts Waiting() => new(TxId, PaymentReceivedAt: null, CancelledAt: null);

    private static LedgerRow Incoming(
        decimal amount, int minute,
        BlockchainTransactionType type = BlockchainTransactionType.BUYER_PAYMENT,
        BlockchainTransactionStatus status = BlockchainTransactionStatus.CONFIRMED,
        string? hash = null)
        => new(Guid.NewGuid(), TxId, type, status, hash ?? $"in-{minute}", amount, GasFee: null,
            CreatedAt: T0.AddMinutes(minute), ConfirmedAt: status == BlockchainTransactionStatus.CONFIRMED ? T0.AddMinutes(minute) : null);

    private static LedgerRow Refund(
        BlockchainTransactionType type, decimal net, decimal fee, int minute,
        BlockchainTransactionStatus status = BlockchainTransactionStatus.CONFIRMED,
        string? hash = "refund-hash")
        => new(Guid.NewGuid(), TxId, type, status,
            status == BlockchainTransactionStatus.PENDING ? null : hash,
            net, fee, CreatedAt: T0.AddMinutes(minute),
            ConfirmedAt: status == BlockchainTransactionStatus.CONFIRMED ? T0.AddMinutes(minute + 5) : null);

    [Fact]
    public void Underpayment_With_Its_Refund_Is_One_IncorrectAmount_Event_With_Both_Sides()
    {
        // The UI-tour case: 84.90 arrived against 104.90, 82.90 went back
        // after the 2.00 refund fee.
        var events = Project(Waiting(), Expected,
        [
            Incoming(84.90m, minute: 0, hash: "0xin"),
            Refund(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 82.90m, 2.00m, minute: 0, hash: "0xout"),
        ]);

        var e = Assert.Single(events);
        Assert.Equal("INCORRECT_AMOUNT", e.Type);
        Assert.Equal("84.90", e.ReceivedAmount);
        Assert.Equal("104.90", e.ExpectedAmount);
        Assert.Equal("0xin", e.IncomingTxHash);
        Assert.Equal("82.90", e.RefundAmount);
        Assert.Equal("2.00", e.RefundFee);
        Assert.Equal("0xout", e.RefundTxHash);
        Assert.Equal("CONFIRMED", e.RefundStatus);
        Assert.NotNull(e.RefundedAt);
    }

    [Fact]
    public void A_Refund_Still_Waiting_To_Be_Sent_Is_Shown_As_Pending_Without_A_Hash()
    {
        var events = Project(Waiting(), Expected,
        [
            Incoming(84.90m, minute: 0),
            Refund(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 82.90m, 2.00m, minute: 0,
                status: BlockchainTransactionStatus.PENDING),
        ]);

        var e = Assert.Single(events);
        Assert.Equal("PENDING", e.RefundStatus);
        Assert.Null(e.RefundTxHash);
        Assert.Null(e.RefundedAt);
    }

    [Fact]
    public void A_Refund_Seen_On_Chain_But_Unconfirmed_Is_Reported_As_Pending_Not_Detected()
    {
        // T172i doğrulama tur 2 S4-3 — the UI tour measured a wrong-token
        // refund at DETECTED; 07 §7.5 lists only PENDING / CONFIRMED / FAILED.
        var events = Project(Waiting(), Expected,
        [
            Incoming(84.90m, minute: 0),
            Refund(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 82.90m, 2.00m, minute: 0,
                status: BlockchainTransactionStatus.DETECTED, hash: "0xseen"),
        ]);

        var e = Assert.Single(events);
        Assert.Equal("PENDING", e.RefundStatus);
        Assert.Equal("0xseen", e.RefundTxHash);
        Assert.Null(e.RefundedAt);
    }

    [Theory]
    [InlineData(BlockchainTransactionStatus.DETECTED, "PENDING")]
    [InlineData(BlockchainTransactionStatus.PENDING, "PENDING")]
    [InlineData(BlockchainTransactionStatus.CONFIRMED, "CONFIRMED")]
    [InlineData(BlockchainTransactionStatus.FAILED, "FAILED")]
    public void Every_Ledger_Status_Maps_Into_The_Documented_Set(
        BlockchainTransactionStatus status, string expected)
    {
        // 07 §7.5 — refundStatus ∈ { PENDING, CONFIRMED, FAILED }.
        Assert.Equal(expected, RefundStatusOf(status));
    }

    [Fact]
    public void Wrong_Token_Pairs_With_Its_Wrong_Token_Refund_Only()
    {
        var events = Project(Waiting(), Expected,
        [
            Incoming(104.90m, minute: 0, type: BlockchainTransactionType.WRONG_TOKEN_INCOMING),
            Refund(BlockchainTransactionType.WRONG_TOKEN_REFUND, 102.90m, 2.00m, minute: 0),
        ]);

        var e = Assert.Single(events);
        Assert.Equal("WRONG_TOKEN", e.Type);
        Assert.Equal("104.90", e.ReceivedAmount);
        Assert.Equal("102.90", e.RefundAmount);
    }

    [Fact]
    public void Overpayment_Is_The_Accepted_Payment_Plus_An_Excess_Event()
    {
        var facts = new TransactionFacts(TxId, PaymentReceivedAt: T0.AddMinutes(1), CancelledAt: null);
        var events = Project(facts, Expected,
        [
            Incoming(110.00m, minute: 1),
            // excess 5.10 − fee 2.00 = 3.10 net
            Refund(BlockchainTransactionType.EXCESS_REFUND, 3.10m, 2.00m, minute: 1),
        ]);

        var e = Assert.Single(events);
        Assert.Equal("EXCESS_AMOUNT", e.Type);
        Assert.Equal("110.00", e.ReceivedAmount);
        Assert.Equal("3.10", e.RefundAmount);
    }

    [Fact]
    public void An_Accepted_Overpayment_Whose_Excess_Could_Not_Be_Refunded_Is_Still_An_Excess_Event()
    {
        // T172i S3-3 (validation round 1 B5) — the excess stayed on the
        // platform (below the refund minimum, or no refund address): no refund
        // row exists, yet the buyer must hear that 5.10 more than asked was
        // received and is held. Nulling this branch went unnoticed before.
        var facts = new TransactionFacts(TxId, PaymentReceivedAt: T0.AddMinutes(1), CancelledAt: null);
        var events = Project(facts, Expected, [Incoming(110.00m, minute: 1, hash: "0xover")]);

        var e = Assert.Single(events);
        Assert.Equal("EXCESS_AMOUNT", e.Type);
        Assert.Equal("110.00", e.ReceivedAmount);
        Assert.Equal("104.90", e.ExpectedAmount);
        Assert.Equal("0xover", e.IncomingTxHash);
        Assert.Null(e.RefundStatus);
        Assert.Null(e.RefundAmount);
        Assert.Null(e.RefundTxHash);
    }

    // ---------- T172i S1-1: the event's own token ----------

    private const string UsdcContract = "TEkxiTehnzSmSe2XqrBj4w32RUN966rdz8";
    private const string UnknownContract = "TUnknownSpamTokenContract000000000";

    private static StablecoinType? KnownContracts(BlockchainNetwork network, string? contract) =>
        network == BlockchainNetwork.TRON && contract == UsdcContract ? StablecoinType.USDC : null;

    private static LedgerRow WrongTokenIn(decimal amount, int minute, string contract)
    {
        var row = Incoming(amount, minute, type: BlockchainTransactionType.WRONG_TOKEN_INCOMING);
        return row with { ActualTokenAddress = contract };
    }

    private static LedgerRow WrongTokenRefund(decimal net, decimal fee, int minute, string contract)
    {
        var row = Refund(BlockchainTransactionType.WRONG_TOKEN_REFUND, net, fee, minute);
        return row with { ActualTokenAddress = contract };
    }

    [Fact]
    public void A_Wrong_Token_Event_Names_The_Token_That_Arrived_Not_The_Transactions_Token()
    {
        // The row's Token column holds the EXPECTED USDT (06 §3.8); the money
        // that arrived — and is refunded — is USDC.
        var events = Project(Waiting(), Expected,
        [
            WrongTokenIn(104.90m, minute: 0, UsdcContract),
            WrongTokenRefund(102.90m, 2.00m, minute: 0, UsdcContract),
        ], KnownContracts);

        var e = Assert.Single(events);
        Assert.Equal("WRONG_TOKEN", e.Type);
        Assert.Equal("USDC", e.Token);
        Assert.Equal(UsdcContract, e.TokenContract);
    }

    [Fact]
    public void A_Wrong_Token_Outside_The_Allowlist_Has_No_Symbol_But_Keeps_Its_Contract()
    {
        var events = Project(Waiting(), Expected,
        [
            WrongTokenIn(104.90m, minute: 0, UnknownContract),
            WrongTokenRefund(102.90m, 2.00m, minute: 0, UnknownContract),
        ], KnownContracts);

        var e = Assert.Single(events);
        Assert.Null(e.Token);
        Assert.Equal(UnknownContract, e.TokenContract);
    }

    [Fact]
    public void A_Wrong_Token_Refund_Without_Its_Incoming_Row_Still_Names_The_Token()
    {
        var events = Project(Waiting(), Expected,
            [WrongTokenRefund(102.90m, 2.00m, minute: 0, UsdcContract)], KnownContracts);

        var e = Assert.Single(events);
        Assert.Equal("WRONG_TOKEN", e.Type);
        Assert.Null(e.ReceivedAmount);
        Assert.Equal("USDC", e.Token);
    }

    [Fact]
    public void Other_Events_Carry_The_Transactions_Own_Token()
    {
        var events = Project(Waiting(), Expected,
        [
            Incoming(84.90m, minute: 0) with { Token = StablecoinType.USDC },
            Refund(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 82.90m, 2.00m, minute: 0)
                with { Token = StablecoinType.USDC },
        ], KnownContracts);

        var e = Assert.Single(events);
        Assert.Equal("USDC", e.Token);
        Assert.Null(e.TokenContract);
    }

    [Fact]
    public void An_Exactly_Paid_Transaction_Has_No_Event()
    {
        var facts = new TransactionFacts(TxId, PaymentReceivedAt: T0.AddMinutes(1), CancelledAt: null);
        Assert.Empty(Project(facts, Expected, [Incoming(104.90m, minute: 1)]));
    }

    [Fact]
    public void Underpaid_Then_Paid_In_Full_Keeps_The_Underpayment_And_Adds_Nothing_For_The_Good_Payment()
    {
        var facts = new TransactionFacts(TxId, PaymentReceivedAt: T0.AddMinutes(10), CancelledAt: null);
        var events = Project(facts, Expected,
        [
            Incoming(84.90m, minute: 0),
            Refund(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 82.90m, 2.00m, minute: 0),
            Incoming(104.90m, minute: 10),
        ]);

        var e = Assert.Single(events);
        Assert.Equal("INCORRECT_AMOUNT", e.Type);
    }

    [Fact]
    public void A_Second_Transfer_After_The_Accepted_Payment_Is_An_Excess_Event_Refunded_Whole()
    {
        var facts = new TransactionFacts(TxId, PaymentReceivedAt: T0.AddMinutes(1), CancelledAt: null);
        var events = Project(facts, Expected,
        [
            Incoming(104.90m, minute: 1),
            Incoming(104.90m, minute: 20, hash: "0xsecond"),
            Refund(BlockchainTransactionType.EXCESS_REFUND, 102.90m, 2.00m, minute: 20),
        ]);

        var e = Assert.Single(events);
        Assert.Equal("EXCESS_AMOUNT", e.Type);
        Assert.Equal("0xsecond", e.IncomingTxHash);
        Assert.Equal("102.90", e.RefundAmount);
    }

    [Fact]
    public void A_Payment_After_Cancellation_Is_A_Late_Payment()
    {
        var facts = new TransactionFacts(TxId, PaymentReceivedAt: null, CancelledAt: T0.AddMinutes(5));
        var events = Project(facts, Expected,
        [
            Incoming(104.90m, minute: 30),
            Refund(BlockchainTransactionType.LATE_PAYMENT_REFUND, 102.90m, 2.00m, minute: 30),
        ]);

        var e = Assert.Single(events);
        Assert.Equal("LATE_PAYMENT", e.Type);
    }

    [Fact]
    public void An_Underpayment_Whose_Refund_Was_Blocked_Is_Still_An_Event_Without_A_Refund()
    {
        // Below the minimum-refund rule no refund row is written (admin alert);
        // the money waits on the deposit and the buyer must still be told.
        var events = Project(Waiting(), Expected, [Incoming(1.50m, minute: 0)]);

        var e = Assert.Single(events);
        Assert.Equal("INCORRECT_AMOUNT", e.Type);
        Assert.Equal("1.50", e.ReceivedAmount);
        Assert.Null(e.RefundStatus);
        Assert.Null(e.RefundAmount);
    }

    [Fact]
    public void A_Detected_But_Unconfirmed_Transfer_Is_Not_Judged_Yet()
    {
        var events = Project(Waiting(), Expected,
            [Incoming(84.90m, minute: 0, status: BlockchainTransactionStatus.DETECTED)]);

        Assert.Empty(events);
    }

    [Fact]
    public void A_Refund_Whose_Incoming_Row_Cannot_Be_Found_Is_Still_Shown()
    {
        var events = Project(Waiting(), Expected,
            [Refund(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 82.90m, 2.00m, minute: 0)]);

        var e = Assert.Single(events);
        Assert.Equal("INCORRECT_AMOUNT", e.Type);
        Assert.Null(e.ReceivedAmount);
        Assert.Equal("82.90", e.RefundAmount);
    }

    [Fact]
    public void Two_Underpayments_Pair_In_Order_And_Come_Back_Oldest_First()
    {
        var events = Project(Waiting(), Expected,
        [
            Incoming(50.00m, minute: 0, hash: "0xa"),
            Refund(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 48.00m, 2.00m, minute: 0, hash: "0xra"),
            Incoming(60.00m, minute: 10, hash: "0xb"),
            Refund(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 58.00m, 2.00m, minute: 10, hash: "0xrb"),
        ]);

        Assert.Equal(2, events.Count);
        Assert.Equal(("0xa", "0xra"), (events[0].IncomingTxHash, events[0].RefundTxHash));
        Assert.Equal(("0xb", "0xrb"), (events[1].IncomingTxHash, events[1].RefundTxHash));
    }

    [Fact]
    public void A_Refund_Pairs_By_Amount_Not_By_Order_When_An_Older_Payment_Had_No_Refund()
    {
        // 3.00 was below the minimum refund (no refund row, the money waits
        // for an admin); 40.00 was refunded. The refund must land on 40.00 —
        // pairing it with the older 3.00 would tell the buyer the wrong
        // transfer came back and hide the one that did not.
        var events = Project(Waiting(), Expected,
        [
            Incoming(3.00m, minute: 0, hash: "0xsmall"),
            Incoming(40.00m, minute: 10, hash: "0xbig"),
            Refund(BlockchainTransactionType.INCORRECT_AMOUNT_REFUND, 38.00m, 2.00m, minute: 10, hash: "0xrbig"),
        ]);

        Assert.Equal(2, events.Count);
        Assert.Equal("0xsmall", events[0].IncomingTxHash);
        Assert.Equal("INCORRECT_AMOUNT", events[0].Type);
        Assert.Null(events[0].RefundStatus);
        Assert.Equal(("0xbig", "0xrbig"), (events[1].IncomingTxHash, events[1].RefundTxHash));
    }
}
