using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Hangfire.Storage;
using Microsoft.Extensions.DependencyInjection;
using Skinora.API.BackgroundJobs;
using Skinora.Shared.BackgroundJobs;

namespace Skinora.API.Tests.Unit.BackgroundJobs;

/// <summary>
/// T231 (⚠ PARA) — what <see cref="IBackgroundJobScheduler.AddOrUpdateRecurring{T}"/>
/// writes. The payout, refund and delivery jobs go through it: in a queue no worker
/// reads, or on another clock, they would stop or run at the wrong hour without an error.
/// </summary>
public sealed class RecurringJobRegistrationTests
{
    [Fact]
    public void ARecurringJob_GoesToTheDefaultQueue_OnUtc()
    {
        using var storage = new InMemoryStorage();
        var filters = new JobFilterCollection();
        using var services = new ServiceCollection()
            .AddSingleton<IBackgroundJobClient>(new BackgroundJobClient(storage, filters))
            .AddSingleton<IRecurringJobManager>(new RecurringJobManager(storage, filters))
            .AddSingleton<IBackgroundJobScheduler, HangfireBackgroundJobScheduler>()
            .BuildServiceProvider();

        services.GetRequiredService<IBackgroundJobScheduler>()
            .AddOrUpdateRecurring<SampleJob>("sample", job => job.Run(), "0 3 * * *");

        using var connection = storage.GetConnection();
        var record = Assert.Single(connection.GetRecurringJobs());
        Assert.Equal("sample", record.Id);
        Assert.Equal("UTC", record.TimeZoneId);
        Assert.Equal(3, record.NextExecution!.Value.Hour);

        // The record can name a queue in two places, its own field and the stored job,
        // and the state of a run repeats only the first. So: where does a run land?
        services.GetRequiredService<IRecurringJobManager>().Trigger("sample");
        var queue = Assert.Single(storage.GetMonitoringApi().Queues());
        Assert.Equal("default", queue.Name);
        Assert.Equal(1, queue.Length);
    }

    public sealed class SampleJob
    {
        public void Run()
        {
        }
    }
}
