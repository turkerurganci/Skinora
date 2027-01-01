using System.Linq.Expressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Skinora.Marketplace.Application.Orders;
using Skinora.Shared.BackgroundJobs;
using Skinora.Transactions.Application.Timeouts;

namespace Skinora.Marketplace.Tests.Unit;

/// <summary>T194 (05 §12.8, 09 §13.4) — the job plans its next run whatever happens in this one.</summary>
public class MarketplaceOrderDeadlineJobTests
{
    private readonly Mock<IOrderDeadlines> _deadlines = new();
    private readonly Mock<IBackgroundJobScheduler> _scheduler = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_Next_Run_Is_Planned_Once_Also_After_A_Failure(bool fails)
    {
        if (fails)
            _deadlines.Setup(d => d.RunAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidDataException());

        await Job().RunAndRescheduleAsync();

        _deadlines.Verify(d => d.RunAsync(It.IsAny<CancellationToken>()), Times.Once);
        VerifyPlanned(Times.Once());
    }

    /// <summary>The chain's keeper starts it again (T223); an error here would only make Hangfire run it twice.</summary>
    [Fact]
    public async Task A_Run_That_Cannot_Plan_The_Next_One_Does_Not_Fail()
    {
        _scheduler.Setup(s => s.Schedule(
                It.IsAny<Expression<Action<IMarketplaceOrderDeadlineJob>>>(), It.IsAny<TimeSpan>()))
            .Throws(new InvalidDataException());

        await Job().RunAndRescheduleAsync();

        VerifyPlanned(Times.Once());
    }

    private void VerifyPlanned(Times times) => _scheduler.Verify(
        s => s.Schedule(It.IsAny<Expression<Action<IMarketplaceOrderDeadlineJob>>>(), TimeSpan.FromSeconds(45)), times);

    private MarketplaceOrderDeadlineJob Job() => new(
        _deadlines.Object, _scheduler.Object,
        Options.Create(new TimeoutSchedulingOptions { DeadlineScannerIntervalSeconds = 45 }),
        NullLogger<MarketplaceOrderDeadlineJob>.Instance);
}
