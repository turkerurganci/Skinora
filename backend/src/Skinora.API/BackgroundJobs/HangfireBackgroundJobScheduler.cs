using System;
using System.Linq.Expressions;
using Hangfire;
using Skinora.Shared.BackgroundJobs;

namespace Skinora.API.BackgroundJobs;

/// <summary>
/// Hangfire-backed implementation of <see cref="IBackgroundJobScheduler"/>.
/// </summary>
/// <remarks>
/// Wraps the <see cref="IBackgroundJobClient"/> and <see cref="IRecurringJobManager"/>
/// services so that consumers in other modules do not need a direct dependency on
/// <c>Hangfire.Core</c>. Job scheduling happens against the configured SQL Server
/// storage and is durable across application restarts (05 §2.5, 09 §13.1). The static
/// <see cref="RecurringJob"/> is not used: it keeps the storage of the first host of
/// the process for good, even after that host has closed.
/// </remarks>
public sealed class HangfireBackgroundJobScheduler : IBackgroundJobScheduler
{
    private readonly IBackgroundJobClient _client;
    private readonly IRecurringJobManager _recurringJobs;

    public HangfireBackgroundJobScheduler(IBackgroundJobClient client, IRecurringJobManager recurringJobs)
    {
        _client = client;
        _recurringJobs = recurringJobs;
    }

    public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay)
        => _client.Schedule(methodCall, delay);

    public string Enqueue<T>(Expression<Action<T>> methodCall)
        => _client.Enqueue(methodCall);

    public bool Delete(string jobId)
        => _client.Delete(jobId);

    public void AddOrUpdateRecurring<T>(
        string jobId, Expression<Action<T>> methodCall, string cronExpression)
        => _recurringJobs.AddOrUpdate(jobId, methodCall, cronExpression);
}
