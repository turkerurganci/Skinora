using Microsoft.EntityFrameworkCore;
using Skinora.Notifications.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T227 (backlog <c>RefundNoticeSentWhenRefundNotOpened</c>) — "your payment is
/// being refunded" goes out when the refund row is opened, once; a refund that was
/// only requested, or refused, says nothing to the buyer.
/// </summary>
public sealed partial class OutboxHalfWrittenRowsTests
{
    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task The_Buyer_Hears_Of_A_Refused_Refund_Only_When_It_Is_Opened(Refusal refusal)
    {
        await using var host = NewHost();
        var refused = await SeedRefusedRefundAsync(host, refusal);
        await host.PublishAsync(refused);
        await host.PollAsync();
        await host.PollAsync();

        Assert.Equal((0, 0), (await RefundRowsAsync(refused), await RefundNoticesAsync(refused)));
        Assert.DoesNotContain(_otherUser.Email!, host.Emails);

        await RemoveReasonAsync(host, refused, refusal);
        await host.PublishAsync(refused with { EventId = Guid.NewGuid() });
        await host.PollAsync();
        await host.PollAsync();

        Assert.Equal((1, 1), (await RefundRowsAsync(refused), await RefundNoticesAsync(refused)));
        Assert.Single(host.Emails, _otherUser.Email!);
    }

    [Fact]
    public async Task A_Second_Request_For_An_Opened_Refund_Does_Not_Tell_The_Buyer_Again()
    {
        await using var host = NewHost();
        var refund = await SeedRefundAsync(accepted: true);
        await host.PublishAsync(refund);
        await host.PollAsync();
        await host.PublishAsync(refund with { EventId = Guid.NewGuid() });
        await host.PollAsync();
        await host.PollAsync();

        Assert.Equal((1, 1), (await RefundRowsAsync(refund), await RefundNoticesAsync(refund)));
    }

    [Fact]
    public async Task A_Failing_Notification_Of_An_Opened_Refund_Is_Repeated_Without_A_Second_Refund()
    {
        await using var host = NewHost();
        var refund = await SeedRefundAsync(accepted: true);
        await host.PublishAsync(refund);
        host.Faults.Fail(PreferenceQuery, nth: 1, _otherUser.Id);

        await host.PollAsync();
        await host.PollAsync();
        Assert.Equal((1, 0), (await RefundRowsAsync(refund), await RefundNoticesAsync(refund)));

        await PollAgainAsync(host);
        Assert.Equal((1, 1), (await RefundRowsAsync(refund), await RefundNoticesAsync(refund)));
        Assert.Single(host.Emails, _otherUser.Email!);
    }

    [Fact]
    public async Task A_Refund_Row_That_Could_Not_Be_Saved_Tells_The_Buyer_Nothing()
    {
        await using var host = NewHost();
        var refund = await SeedRefundAsync(accepted: true);
        await host.PublishAsync(refund);
        host.Faults.Fail(@"(INSERT INTO|MERGE) \[BlockchainTransactions\]", nth: 1);

        await host.PollAsync();
        await AssertFailedOnceAsync(refund);
        await host.PollAsync();
        Assert.Equal((0, 0), (await RefundRowsAsync(refund), await RefundNoticesAsync(refund)));

        await PollAgainAsync(host);
        Assert.Equal((1, 1), (await RefundRowsAsync(refund), await RefundNoticesAsync(refund)));
    }

    /// <summary>Two backends decide the same request at once: one refund row, and one notice for it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_Dispatchers_Deciding_The_Same_Refund_Tell_The_Buyer_Once(bool oneRefuses)
    {
        await using var first = NewHost();
        await using var second = NewHost();
        var refund = await SeedRefundAsync(accepted: true);
        second.Refunds.Refuses = oneRefuses;
        await first.PublishAsync(refund);
        var meeting = new Barrier(2);
        first.Refunds.OnDecide = second.Refunds.OnDecide = () =>
            Task.Run(() => Assert.True(meeting.SignalAndWait(TimeSpan.FromSeconds(30)), "the two dispatchers did not meet"));

        await Task.WhenAll(first.PollAsync(), second.PollAsync());
        first.Refunds.OnDecide = second.Refunds.OnDecide = null;
        await PollAgainAsync(first);

        Assert.Equal((1, 1), (await RefundRowsAsync(refund), await RefundNoticesAsync(refund)));
        Assert.Single(first.Emails.Concat(second.Emails), _otherUser.Email!);
    }

    private async Task<int> RefundNoticesAsync(PaymentRefundToBuyerRequestedEvent refund)
    {
        await using var context = CreateContext();
        return await context.Set<Notification>().CountAsync(
            n => n.TransactionId == refund.TransactionId
                && n.UserId == refund.BuyerId
                && n.Type == NotificationType.PAYMENT_REFUNDED);
    }
}
