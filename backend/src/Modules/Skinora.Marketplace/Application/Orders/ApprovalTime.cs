using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Application.Orders;

/// <summary>
/// T194 — when the seller's time to answer is over (02 §24.4, 05 §12.3.2), in one place:
/// for the job, and for a refusal or a withdrawal that comes before the job's next run.
/// </summary>
public static class ApprovalTime
{
    /// <summary>
    /// 05 §12.3.2 — how long an approval that began in time may keep an order open past its
    /// end: it reads Steam for seconds. The conversion does not start later than this.
    /// </summary>
    public static readonly TimeSpan LongestAttempt = TimeSpan.FromMinutes(2);

    /// <returns>Null while the seller may still answer, and while the clock is stopped.</returns>
    public static OrderClosing? ClosingOf(MarketplaceOrder order, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.TimeoutFrozenAt is not null || order.ApprovalDeadline > nowUtc) return null;
        if (order.ApprovalStartedAt is { } started && started < order.ApprovalDeadline
            && nowUtc < started + LongestAttempt)
            return null;
        // A seller who tried and could not is not one who did not answer.
        return OrderClosing.Because((order.ApprovalFirstAttemptedAt ?? order.ApprovalStartedAt) is null
            ? MarketplaceOrderCloseReason.SELLER_NO_RESPONSE
            : MarketplaceOrderCloseReason.STEAM_UNAVAILABLE);
    }

    /// <summary>
    /// Half of the time is gone. The time an order got is not stored: a freeze moves its end,
    /// so the time from its beginning to its end may read too long, never the setting.
    /// </summary>
    public static bool IsHalfGone(DateTime createdAt, DateTime approvalDeadline, int settingMinutes, DateTime nowUtc)
    {
        var given = approvalDeadline - createdAt;
        var setting = TimeSpan.FromMinutes(settingMinutes);
        return approvalDeadline - nowUtc <= (given < setting ? given : setting) / 2;
    }
}
