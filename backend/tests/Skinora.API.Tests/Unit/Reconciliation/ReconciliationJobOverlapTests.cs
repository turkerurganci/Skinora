using Hangfire;
using Hangfire.InMemory;
using Hangfire.States;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.API.Services.Reconciliation;
using Skinora.Transactions.Application.Reconciliation;

namespace Skinora.API.Tests.Unit.Reconciliation;

/// <summary>
/// T229 — a round may now wait ten minutes for a service, so the daily round or
/// the keeper's copy (T226) can come due while it does. On the real Hangfire
/// server the second one ends at once: the round in progress covers it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ReconciliationJobOverlapTests
{
    [Fact]
    public async Task A_Round_That_Comes_Due_While_One_Is_Running_Does_Not_Run()
    {
        using var storage = new InMemoryStorage();
        var service = new BlockingService();
        var client = new BackgroundJobClient(storage);
        using var server = new BackgroundJobServer(
            new BackgroundJobServerOptions
            {
                WorkerCount = 3,
                SchedulePollingInterval = TimeSpan.FromMilliseconds(100),
                Activator = new JobActivatorFor(service),
            },
            storage);

        try
        {
            var first = client.Enqueue<ReconciliationJob>(job => job.Execute());
            Assert.True(service.Entered.Wait(TimeSpan.FromSeconds(30)));

            var second = client.Enqueue<ReconciliationJob>(job => job.Execute());
            Assert.Equal(DeletedState.StateName, await FinalStateAsync(storage, second));
            Assert.Equal(1, service.Runs);

            service.Release.Set();
            Assert.Equal(SucceededState.StateName, await FinalStateAsync(storage, first));

            var next = client.Enqueue<ReconciliationJob>(job => job.Execute());
            Assert.Equal(SucceededState.StateName, await FinalStateAsync(storage, next));
            Assert.Equal(2, service.Runs);
        }
        finally
        {
            service.Release.Set();
        }
    }

    private static async Task<string> FinalStateAsync(JobStorage storage, string jobId)
    {
        for (var i = 0; i < 150; i++)
        {
            using var connection = storage.GetConnection();
            var state = connection.GetStateData(jobId)?.Name;
            if (state == SucceededState.StateName || state == DeletedState.StateName || state == FailedState.StateName)
                return state;
            await Task.Delay(100);
        }
        return "still running";
    }

    private sealed class JobActivatorFor(IReconciliationService service) : JobActivator
    {
        public override object ActivateJob(Type jobType) =>
            new ReconciliationJob(service, NullLogger<ReconciliationJob>.Instance);
    }

    private sealed class BlockingService : IReconciliationService
    {
        private int _runs;

        public ManualResetEventSlim Entered { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);
        public int Runs => _runs;

        public Task<ReconciliationOutcome> RunAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _runs);
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(60), cancellationToken);
            return Task.FromResult(new ReconciliationOutcome(0, false, false, 0, null));
        }
    }
}
