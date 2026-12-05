using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Notifications.Application.Channels;
using Skinora.Notifications.Infrastructure.DeliveryJobs;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Persistence;

namespace Skinora.Notifications.Tests.TestSupport;

/// <summary>
/// T172e — builds an <see cref="AppDbContext"/> carrying the production
/// <see cref="NotificationDeliveryEnqueueInterceptor"/>, wired to a
/// <see cref="FakeBackgroundJobScheduler"/>, and reads the delivery ids back out
/// of the captured <c>job =&gt; job.Execute(deliveryId, null)</c> expressions.
/// </summary>
public static class DeliveryEnqueueTestSupport
{
    public static NotificationDeliveryEnqueueInterceptor CreateInterceptor(FakeBackgroundJobScheduler scheduler)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IBackgroundJobScheduler>(scheduler);
        var provider = services.BuildServiceProvider();

        return new NotificationDeliveryEnqueueInterceptor(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<NotificationDeliveryEnqueueInterceptor>.Instance);
    }

    public static AppDbContext CreateContext(string connectionString, FakeBackgroundJobScheduler scheduler) =>
        CreateContext(connectionString, CreateInterceptor(scheduler));

    public static AppDbContext CreateContext(
        string connectionString, NotificationDeliveryEnqueueInterceptor interceptor)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString)
            .AddInterceptors(interceptor)
            .Options;

        return new AppDbContext(options);
    }

    /// <summary>Delivery ids of the <see cref="NotificationDeliveryJob"/> calls in <paramref name="calls"/>.</summary>
    public static List<Guid> DeliveryIds(IEnumerable<LambdaExpression> calls) =>
        calls
            .Select(c => (MethodCallExpression)c.Body)
            .Where(m => m.Method.DeclaringType == typeof(NotificationDeliveryJob)
                        && m.Method.Name == nameof(NotificationDeliveryJob.Execute))
            .Select(m => (Guid)Expression.Lambda(m.Arguments[0]).Compile().DynamicInvoke()!)
            .ToList();
}

/// <summary>Counting <see cref="INotificationDeliveryObserver"/>.</summary>
public sealed class SpyNotificationDeliveryObserver : INotificationDeliveryObserver
{
    private int _requeued;
    private int _expired;
    private int _rowMissing;
    private int _interrupted;

    public int RequeuedCount => _requeued;
    public int ExpiredCount => _expired;
    public int InterruptedCount => _interrupted;
    public int RowMissingCount => _rowMissing;

    public void Requeued(int count) => Interlocked.Add(ref _requeued, count);

    public void Expired(int count) => Interlocked.Add(ref _expired, count);

    public void Interrupted(int count) => Interlocked.Add(ref _interrupted, count);

    public void RowMissing() => Interlocked.Increment(ref _rowMissing);
}
