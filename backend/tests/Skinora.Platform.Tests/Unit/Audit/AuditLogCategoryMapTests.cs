using Skinora.Platform.Application.Audit;
using Skinora.Shared.Enums;

namespace Skinora.Platform.Tests.Unit.Audit;

/// <summary>
/// Pure-mapping coverage for <see cref="AuditLogCategoryMap"/> — every
/// <see cref="AuditAction"/> value must map to one of the three API
/// categories surfaced by 07 §9.19.
/// </summary>
public class AuditLogCategoryMapTests
{
    [Theory]
    [InlineData(AuditAction.WALLET_DEPOSIT, AuditLogCategoryMap.Categories.FundMovement)]
    [InlineData(AuditAction.WALLET_WITHDRAW, AuditLogCategoryMap.Categories.FundMovement)]
    [InlineData(AuditAction.WALLET_ESCROW_LOCK, AuditLogCategoryMap.Categories.FundMovement)]
    [InlineData(AuditAction.WALLET_ESCROW_RELEASE, AuditLogCategoryMap.Categories.FundMovement)]
    [InlineData(AuditAction.WALLET_REFUND, AuditLogCategoryMap.Categories.FundMovement)]
    [InlineData(AuditAction.DISPUTE_RESOLVED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.MANUAL_REFUND, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.REFUND_BLOCKED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.USER_BANNED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.USER_UNBANNED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.ROLE_CHANGED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.SYSTEM_SETTING_CHANGED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.WALLET_ADDRESS_CHANGED, AuditLogCategoryMap.Categories.SecurityEvent)]
    [InlineData(AuditAction.FRAUD_FLAG_CREATED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.FRAUD_FLAG_APPROVED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.FRAUD_FLAG_REJECTED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.FRAUD_FLAG_AUTO_HOLD, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.TRANSACTION_CANCELLED_ADMIN, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.EMERGENCY_HOLD_APPLIED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.EMERGENCY_HOLD_RELEASED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.COLD_WALLET_TRANSFER_INITIATED, AuditLogCategoryMap.Categories.FundMovement)]
    [InlineData(AuditAction.HOT_WALLET_THRESHOLD_BREACHED, AuditLogCategoryMap.Categories.SecurityEvent)]
    [InlineData(AuditAction.MAINTENANCE_MODE_CHANGED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.TIMEOUT_AUTO_EXTENDED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.PLATFORM_OUTAGE_DETECTED, AuditLogCategoryMap.Categories.SecurityEvent)]
    [InlineData(AuditAction.OUTBOUND_ROW_CLOSURE_PROPOSED, AuditLogCategoryMap.Categories.FundMovement)]
    [InlineData(AuditAction.OUTBOUND_ROW_CLOSURE_APPROVED, AuditLogCategoryMap.Categories.FundMovement)]
    [InlineData(AuditAction.OUTBOUND_ROW_CLOSURE_REJECTED, AuditLogCategoryMap.Categories.FundMovement)]
    [InlineData(AuditAction.OUTBOUND_ROW_CLOSURE_REFUSED, AuditLogCategoryMap.Categories.SecurityEvent)]
    [InlineData(AuditAction.MARKETPLACE_LISTING_APPROVED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.MARKETPLACE_LISTING_REJECTED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.MARKETPLACE_LISTING_REMOVED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.MARKETPLACE_SELLER_REVIEW_DECIDED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.MARKETPLACE_ORDER_CANCELLED_ADMIN, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.MARKETPLACE_PAYMENT_TIMING_DECIDED, AuditLogCategoryMap.Categories.AdminAction)]
    [InlineData(AuditAction.MARKETPLACE_NETWORK_GATE_CHANGED, AuditLogCategoryMap.Categories.SecurityEvent)]
    public void CategoryFor_Maps_06_2_19_Groups_To_API_Categories(
        AuditAction action, string expectedCategory)
    {
        Assert.Equal(expectedCategory, AuditLogCategoryMap.CategoryFor(action));
    }

    [Fact]
    public void Every_AuditAction_Has_A_Category()
    {
        // Guard — when 06 §2.19 grows the enum, this test fails until the map
        // is extended (no silent gaps).
        foreach (var action in Enum.GetValues<AuditAction>())
        {
            var category = AuditLogCategoryMap.CategoryFor(action);
            Assert.False(string.IsNullOrEmpty(category));
        }
    }

    [Fact]
    public void ActionsInCategory_FUND_MOVEMENT_Returns_Wallet_Actions_And_ColdWalletTransfer()
    {
        var actions = AuditLogCategoryMap.ActionsInCategory(
            AuditLogCategoryMap.Categories.FundMovement);

        // 5 wallet base + 1 T77 hot→cold consolidation + 3 T157 outbound-row
        // closure steps (proposed / approved / rejected) + 1 T169 outbound
        // transfer approval + 1 T169a deposit refund limit release
        // + 1 T172t payout closed for a refund + 3 T179 retry steps
        // (proposed / approved / rejected) + 1 T179 settled row = 16.
        Assert.Equal(16, actions.Count);
        Assert.Contains(AuditAction.OUTBOUND_ROW_SETTLED, actions);
        Assert.Contains(AuditAction.OUTBOUND_ROW_RETRY_PROPOSED, actions);
        Assert.Contains(AuditAction.OUTBOUND_ROW_RETRY_APPROVED, actions);
        Assert.Contains(AuditAction.OUTBOUND_ROW_RETRY_REJECTED, actions);
        Assert.Contains(AuditAction.SELLER_PAYOUT_CLOSED_FOR_REFUND, actions);
        Assert.Contains(AuditAction.OUTBOUND_TRANSFER_APPROVED, actions);
        Assert.Contains(AuditAction.DEPOSIT_REFUND_LIMIT_RELEASED, actions);
        Assert.Contains(AuditAction.OUTBOUND_ROW_CLOSURE_PROPOSED, actions);
        Assert.Contains(AuditAction.OUTBOUND_ROW_CLOSURE_APPROVED, actions);
        Assert.Contains(AuditAction.OUTBOUND_ROW_CLOSURE_REJECTED, actions);
        Assert.Contains(AuditAction.WALLET_DEPOSIT, actions);
        Assert.Contains(AuditAction.WALLET_WITHDRAW, actions);
        Assert.Contains(AuditAction.WALLET_ESCROW_LOCK, actions);
        Assert.Contains(AuditAction.WALLET_ESCROW_RELEASE, actions);
        Assert.Contains(AuditAction.WALLET_REFUND, actions);
        Assert.Contains(AuditAction.COLD_WALLET_TRANSFER_INITIATED, actions);
    }

    [Fact]
    public void ActionsInCategory_ADMIN_ACTION_Returns_TwentyThree_Admin_Actions()
    {
        var actions = AuditLogCategoryMap.ActionsInCategory(
            AuditLogCategoryMap.Categories.AdminAction);

        // 7 pre-T54 + 4 fraud-flag (T54) + 3 admin tx lifecycle (T59)
        // + 1 maintenance toggle (WP7) + 1 restart-recovery auto-extension (WP16)
        // + 1 settlement clearance (T129 fix round, AD32)
        // + 6 marketplace decisions (T182) = 23.
        // The bot recovery triage action (T103b-2) left with T132 — the
        // platform runs no Steam bots, so no admin triages a recovery item.
        Assert.Equal(23, actions.Count);
        Assert.Contains(AuditAction.SYSTEM_SETTING_CHANGED, actions);
        Assert.Contains(AuditAction.REFUND_BLOCKED, actions);
        Assert.Contains(AuditAction.FRAUD_FLAG_CREATED, actions);
        Assert.Contains(AuditAction.FRAUD_FLAG_APPROVED, actions);
        Assert.Contains(AuditAction.FRAUD_FLAG_REJECTED, actions);
        Assert.Contains(AuditAction.FRAUD_FLAG_AUTO_HOLD, actions);
        Assert.Contains(AuditAction.TRANSACTION_CANCELLED_ADMIN, actions);
        Assert.Contains(AuditAction.EMERGENCY_HOLD_APPLIED, actions);
        Assert.Contains(AuditAction.EMERGENCY_HOLD_RELEASED, actions);
        Assert.Contains(AuditAction.MAINTENANCE_MODE_CHANGED, actions);
        Assert.Contains(AuditAction.TIMEOUT_AUTO_EXTENDED, actions);
        Assert.Contains(AuditAction.SETTLEMENT_CLEARED_ADMIN, actions);
    }

    [Fact]
    public void ActionsInCategory_SECURITY_EVENT_Returns_Wallet_Address_Changed_Reconciliation_HotWalletBreach_And_Sanctions()
    {
        var actions = AuditLogCategoryMap.ActionsInCategory(
            AuditLogCategoryMap.Categories.SecurityEvent);

        // Ordering mirrors the dictionary insertion order in
        // AuditLogCategoryMap: WALLET_ADDRESS_CHANGED (initial) →
        // RECONCILIATION_MISMATCH (T76) →
        // HOT_WALLET_THRESHOLD_BREACHED (T77) →
        // SANCTIONS_LIST_ADDRESS_ADDED / SANCTIONS_LIST_ADDRESS_REMOVED (T82) →
        // PLATFORM_OUTAGE_DETECTED (WP16, inserted last).
        Assert.Equal(
            new[]
            {
                AuditAction.WALLET_ADDRESS_CHANGED,
                AuditAction.RECONCILIATION_MISMATCH,
                AuditAction.HOT_WALLET_THRESHOLD_BREACHED,
                AuditAction.SANCTIONS_LIST_ADDRESS_ADDED,
                AuditAction.SANCTIONS_LIST_ADDRESS_REMOVED,
                AuditAction.PLATFORM_OUTAGE_DETECTED,
                AuditAction.OUTBOUND_ROW_CLOSURE_REFUSED, // T157
                AuditAction.MARKETPLACE_NETWORK_GATE_CHANGED, // T182
                AuditAction.OUTBOUND_ROW_RETRY_REFUSED, // T179, inserted last
            },
            actions);
    }

    [Fact]
    public void ActionsInCategory_Unknown_Category_Returns_Empty()
    {
        Assert.Empty(AuditLogCategoryMap.ActionsInCategory("BOGUS_CATEGORY"));
        Assert.Empty(AuditLogCategoryMap.ActionsInCategory(""));
    }

    [Theory]
    [InlineData("FUND_MOVEMENT", true)]
    [InlineData("ADMIN_ACTION", true)]
    [InlineData("SECURITY_EVENT", true)]
    [InlineData("fund_movement", false)] // case sensitive
    [InlineData("RANDOM", false)]
    [InlineData(null, false)]
    public void IsValidCategory_Honors_07_9_19_Enum(string? input, bool expected)
    {
        Assert.Equal(expected, AuditLogCategoryMap.IsValidCategory(input));
    }
}
