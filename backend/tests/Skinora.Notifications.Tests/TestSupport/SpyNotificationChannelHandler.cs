using Skinora.Notifications.Application.Channels;
using Skinora.Notifications.Application.Templates;
using Skinora.Shared.Enums;

namespace Skinora.Notifications.Tests.TestSupport;

/// <summary>
/// Spy implementation of <see cref="INotificationChannelHandler"/> that
/// records every send and optionally throws to simulate transient failures.
/// </summary>
public sealed class SpyNotificationChannelHandler : INotificationChannelHandler
{
    public SpyNotificationChannelHandler(NotificationChannel channel)
    {
        Channel = channel;
    }

    public NotificationChannel Channel { get; }

    public List<(string Target, RenderedNotificationTemplate Rendered)> Sends { get; } = new();

    public Func<Exception?>? ExceptionFactory { get; set; }

    /// <summary>
    /// T172e tur 2 S4-2 — awaited after the send is recorded and before it
    /// returns: holds a job mid-send (claimed, outcome not yet saved) so a test
    /// can run the sweeper against an in-flight row.
    /// </summary>
    public Func<Task>? InFlight { get; set; }

    public async Task SendAsync(
        string targetExternalId,
        RenderedNotificationTemplate rendered,
        CancellationToken cancellationToken)
    {
        lock (Sends)
        {
            Sends.Add((targetExternalId, rendered));
        }

        if (InFlight is not null)
            await InFlight();

        var ex = ExceptionFactory?.Invoke();
        if (ex is not null)
            throw ex;
    }
}
