using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Hangfire.States;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.BackgroundJobs.Chains;

namespace Skinora.API.Tests.Unit.BackgroundJobs;

/// <summary>
/// T223 — how far back a job Hangfire gave up on is still run. The rescue itself
/// is tested on SQL Server (<c>SelfReschedulingChainTests</c>).
/// </summary>
[Trait("Category", "Unit")]
public sealed class DelayedJobRescuerTests
{
    [Theory]
    [InlineData(55, 1, "Enqueued")]
    [InlineData(65, 0, "Failed")] // an old message is not sent after an upgrade
    public void AGivenUpJob_IsQueuedWithinTheHour_AndLeftAloneAfterIt(
        int minutesLater, int expectedFailed, string expectedState)
    {
        using var storage = new InMemoryStorage();
        var id = new BackgroundJobClient(storage).Create(
            Job.FromExpression(() => Console.WriteLine()), new ScheduledState(TimeSpan.FromDays(1)));
        using (var connection = storage.GetConnection())
        {
            // No filters, as in Hangfire: the retry filter would schedule the job again.
            new BackgroundJobStateChanger(new JobFilterCollection()).ChangeState(new StateChangeContext(
                storage, connection, id,
                new FailedState(new InvalidOperationException("x"))
                {
                    Reason = DelayedJobRescuer.GivenUpReason + " due to an exception after 5 retry attempts",
                },
                ScheduledState.StateName));
        }

        var rescuer = new DelayedJobRescuer(
            storage,
            Options.Create(new JobChainKeeperOptions()),
            new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(minutesLater)),
            NullLogger<DelayedJobRescuer>.Instance);

        Assert.Equal(expectedFailed, rescuer.Run().Failed);
        using var read = storage.GetConnection();
        Assert.Equal(expectedState, read.GetStateData(id).Name);
    }
}
