using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Hangfire.States;
using Hangfire.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Skinora.API.BackgroundJobs.Chains;

namespace Skinora.API.Tests.Unit.BackgroundJobs;

/// <summary>
/// T223 (⚠ PARA) — how far back a job Hangfire gave up on is still run, and that a
/// job somebody else took is left to them. The rescue itself is tested on SQL
/// Server (<c>SelfReschedulingChainTests</c>).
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
        GiveUpOn(storage, id);

        var rescuer = NewRescuer(storage, minutesLater);

        Assert.Equal(expectedFailed, rescuer.Run().Failed);
        using var read = storage.GetConnection();
        Assert.Equal(expectedState, read.GetStateData(id).Name);
    }

    /// <summary>
    /// Hangfire's scheduler or another instance may take a job between the listing
    /// and the move. Queueing it again would run it twice, so a job is moved only
    /// from the state it was listed in.
    /// </summary>
    [Theory]
    [InlineData(false, "Enqueued")]
    [InlineData(false, "Succeeded")]
    [InlineData(true, "Enqueued")]
    [InlineData(true, "Succeeded")]
    public void AJobTakenAfterItWasListed_IsNotQueuedAgain(bool givenUp, string takenTo)
    {
        using var storage = new InMemoryStorage();
        var id = new BackgroundJobClient(storage).Create(
            Job.FromExpression(() => Console.WriteLine()),
            new ScheduledState(givenUp ? TimeSpan.FromDays(1) : TimeSpan.FromSeconds(1)));
        if (givenUp) GiveUpOn(storage, id);

        // The first connection lists, the second one moves: the job is taken in between.
        var raced = new InterceptedStorage(storage, beforeConnection: 2, () =>
        {
            Change(storage, id, new EnqueuedState());
            if (takenTo == SucceededState.StateName) Change(storage, id, new SucceededState(null, 0, 0));
        });

        var result = NewRescuer(raced, minutesLater: 5).Run();

        Assert.True(raced.Intercepted, "the rescuer did not list the job, so nothing was raced");
        Assert.Equal(new DelayedJobRescueResult(0, 0), result);
        using var read = storage.GetConnection();
        Assert.Equal(takenTo, read.GetStateData(id).Name);
        Assert.Single(storage.GetMonitoringApi().JobDetails(id).History, h => h.StateName == EnqueuedState.StateName);
    }

    private static DelayedJobRescuer NewRescuer(JobStorage storage, int minutesLater) => new(
        storage,
        Options.Create(new JobChainKeeperOptions()),
        new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(minutesLater)),
        NullLogger<DelayedJobRescuer>.Instance);

    private static void GiveUpOn(JobStorage storage, string id) =>
        Change(storage, id, new FailedState(new InvalidOperationException("x"))
        {
            Reason = DelayedJobRescuer.GivenUpReason + " due to an exception after 5 retry attempts",
        });

    private static void Change(JobStorage storage, string id, IState state)
    {
        using var connection = storage.GetConnection();
        // No filters, as in Hangfire: the retry filter would schedule the job again.
        Assert.NotNull(new BackgroundJobStateChanger(new JobFilterCollection()).ChangeState(
            new StateChangeContext(storage, connection, id, state)));
    }

    /// <summary>Runs an action just before the n-th connection is handed out.</summary>
    private sealed class InterceptedStorage(JobStorage inner, int beforeConnection, Action action) : JobStorage
    {
        private int _connections;

        public bool Intercepted { get; private set; }

        public override IStorageConnection GetConnection()
        {
            if (++_connections == beforeConnection)
            {
                Intercepted = true;
                action();
            }
            return inner.GetConnection();
        }

        public override IMonitoringApi GetMonitoringApi() => inner.GetMonitoringApi();

        public override bool HasFeature(string featureId) => inner.HasFeature(featureId);
    }
}
