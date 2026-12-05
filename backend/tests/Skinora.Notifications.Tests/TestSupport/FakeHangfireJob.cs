using Hangfire;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.Storage;
using Moq;
using Skinora.Notifications.Infrastructure.DeliveryJobs;

namespace Skinora.Notifications.Tests.TestSupport;

/// <summary>
/// T172e doğrulama tur 2 S4-3 — one Hangfire background job as
/// <see cref="NotificationDeliveryJob.Execute"/> sees it: a
/// <see cref="PerformContext"/> whose job parameters live in a per-job store
/// that survives retries and re-runs, like Hangfire's storage. The test moves
/// <c>RetryCount</c> forward the way Hangfire's <c>AutomaticRetry</c> filter
/// does; a re-run after a restart keeps it.
/// </summary>
public sealed class FakeHangfireJob
{
    private readonly Dictionary<string, string?> _parameters = new(StringComparer.Ordinal);
    private readonly string _jobId = Guid.NewGuid().ToString("N");

    /// <summary>Raw (serialized) value of a job parameter, or null when never set.</summary>
    public string? Parameter(string name) =>
        _parameters.TryGetValue(name, out var value) ? value : null;

    /// <summary>What Hangfire's retry filter does before the next attempt.</summary>
    public void CountRetry()
    {
        var current = int.TryParse(Parameter("RetryCount"), out var retries) ? retries : 0;
        _parameters["RetryCount"] = SerializationHelper.Serialize(current + 1);
    }

    public PerformContext CreateContext(Guid deliveryId, CancellationToken shutdownToken = default)
    {
        var connection = new Mock<IStorageConnection>();
        connection
            .Setup(c => c.GetJobParameter(_jobId, It.IsAny<string>()))
            .Returns((string _, string name) => Parameter(name));
        connection
            .Setup(c => c.SetJobParameter(_jobId, It.IsAny<string>(), It.IsAny<string>()))
            .Callback((string _, string name, string value) => _parameters[name] = value);

        var job = Job.FromExpression<NotificationDeliveryJob>(j => j.Execute(deliveryId, null));
        var backgroundJob = new BackgroundJob(_jobId, job, DateTime.UtcNow);

        return new PerformContext(
            new Mock<JobStorage>().Object,
            connection.Object,
            backgroundJob,
            Mock.Of<IJobCancellationToken>(t => t.ShutdownToken == shutdownToken));
    }
}
