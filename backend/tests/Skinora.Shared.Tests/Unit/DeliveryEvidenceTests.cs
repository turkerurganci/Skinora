using Skinora.Shared.Enums;

namespace Skinora.Shared.Tests.Unit;

/// <summary>
/// 02 §9.2 / 06 §2.24 — the delivery evidence rules. Both branches move real
/// money (a false positive pays a seller who never delivered; a false negative
/// refunds a buyer who did receive the item), so every combination of the three
/// bits is pinned rather than only the interesting ones.
/// </summary>
public class DeliveryEvidenceTests
{
    private const DeliveryEvidence Buyer = DeliveryEvidence.BUYER_CONFIRMED;
    private const DeliveryEvidence Delta = DeliveryEvidence.INVENTORY_DELTA;
    private const DeliveryEvidence Gone = DeliveryEvidence.SELLER_ASSET_GONE;

    // deliver ⟸ BUYER_CONFIRMED
    // deliver ⟸ SELLER_ASSET_GONE AND INVENTORY_DELTA
    [Theory]
    [InlineData(DeliveryEvidence.NONE, false)]
    [InlineData(Buyer, true)]
    [InlineData(Delta, false)]                  // buyer may have got the skin elsewhere
    [InlineData(Gone, false)]                   // seller may have sent it to a third party
    [InlineData(Delta | Gone, true)]
    [InlineData(Buyer | Delta, true)]
    [InlineData(Buyer | Gone, true)]
    [InlineData(Buyer | Delta | Gone, true)]
    public void IsSufficientForDelivery_MatchesEvidenceMatrix(DeliveryEvidence evidence, bool expected)
    {
        Assert.Equal(expected, evidence.IsSufficientForDelivery());
    }

    // The misdelivery signature is exactly SELLER_ASSET_GONE without
    // INVENTORY_DELTA: the item left the seller and never arrived. It must be
    // escalated, never cancelled silently (02 §10.1).
    [Theory]
    [InlineData(DeliveryEvidence.NONE, false)]
    [InlineData(Buyer, false)]
    [InlineData(Delta, false)]
    [InlineData(Gone, true)]
    [InlineData(Delta | Gone, false)]
    [InlineData(Buyer | Gone, true)]
    [InlineData(Buyer | Delta | Gone, false)]
    public void IsMisdeliverySignature_MatchesEvidenceMatrix(DeliveryEvidence evidence, bool expected)
    {
        Assert.Equal(expected, evidence.IsMisdeliverySignature());
    }

    [Fact]
    public void InventoryDelta_AloneIsNeverSufficient_EvenCombinedWithNothingElse()
    {
        // Guards the single most expensive mistake available here: paying a
        // seller because the buyer happened to acquire the same skin elsewhere.
        Assert.False(Delta.IsSufficientForDelivery());
    }

    // ================= T172g — BUYER_TRACE_SEEN =================
    // All 16 combinations of the four bits, pinned for each of the three rules:
    //   sufficient   ⟸ BUYER_CONFIRMED ∨ (SELLER_ASSET_GONE ∧ (INVENTORY_DELTA ∨ BUYER_TRACE_SEEN))
    //   trace proof  ⟸ SELLER_ASSET_GONE ∧ BUYER_TRACE_SEEN
    //   misdelivery  ⟸ SELLER_ASSET_GONE ∧ ¬INVENTORY_DELTA ∧ ¬BUYER_TRACE_SEEN

    private const DeliveryEvidence Trace = DeliveryEvidence.BUYER_TRACE_SEEN;

    public static TheoryData<DeliveryEvidence> AllCombinations()
    {
        var data = new TheoryData<DeliveryEvidence>();
        for (var bits = 0; bits < 16; bits++) data.Add((DeliveryEvidence)bits);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllCombinations))]
    public void IsSufficientForDelivery_FullMatrix_WithTrace(DeliveryEvidence evidence)
    {
        var expected = evidence.HasFlag(Buyer)
            || (evidence.HasFlag(Gone) && (evidence.HasFlag(Delta) || evidence.HasFlag(Trace)));
        Assert.Equal(expected, evidence.IsSufficientForDelivery());
    }

    [Theory]
    [MemberData(nameof(AllCombinations))]
    public void IsTraceProof_FullMatrix(DeliveryEvidence evidence)
    {
        var expected = evidence.HasFlag(Gone) && evidence.HasFlag(Trace);
        Assert.Equal(expected, evidence.IsTraceProof());
    }

    [Theory]
    [MemberData(nameof(AllCombinations))]
    public void IsMisdeliverySignature_FullMatrix_WithTrace(DeliveryEvidence evidence)
    {
        var expected = evidence.HasFlag(Gone) && !evidence.HasFlag(Delta) && !evidence.HasFlag(Trace);
        Assert.Equal(expected, evidence.IsMisdeliverySignature());
    }

    [Fact]
    public void Trace_AloneIsNeverSufficient()
    {
        // The buyer may hold a twin acquired elsewhere; the seller half stays mandatory.
        Assert.False(Trace.IsSufficientForDelivery());
        Assert.False((Trace | Delta).IsSufficientForDelivery());
    }

    [Fact]
    public void Trace_WithSellerGone_IsSufficient_AndIsNotAMisdelivery()
    {
        // S18: the item reached the buyer's trade-protected context — the
        // public count did not rise, but this is a delivery, not a misdelivery.
        Assert.True((Gone | Trace).IsSufficientForDelivery());
        Assert.True((Gone | Trace).IsTraceProof());
        Assert.False((Gone | Trace).IsMisdeliverySignature());
    }

    [Fact]
    public void BuyerTraceSeen_HasTheValue8()
    {
        // Persisted as an int flag in Transactions.DeliveryEvidence (06 §2.24).
        Assert.Equal(8, (int)Trace);
    }
}
