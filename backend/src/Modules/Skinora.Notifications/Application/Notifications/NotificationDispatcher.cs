using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Inbox;
using Skinora.Notifications.Application.Templates;
using Skinora.Notifications.Domain.Entities;
using Skinora.Notifications.Infrastructure.DeliveryJobs;
using Skinora.Realtime.Application;
using Skinora.Realtime.Application.Contracts;
using Skinora.Shared.Enums;
using Skinora.Shared.Notifications;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.Notifications.Application.Notifications;

/// <summary>
/// Default <see cref="INotificationDispatcher"/> implementing the fan-out
/// pipeline described in 05 §7.1.
/// </summary>
/// <remarks>
/// <para>
/// Steps performed in order:
/// </para>
/// <list type="number">
///   <item>Resolve the user's <see cref="User.PreferredLanguage"/> (defaults
///         to <c>en</c> when missing).</item>
///   <item>Render the <see cref="NotificationType"/> template via
///         <see cref="INotificationTemplateResolver"/>.</item>
///   <item>Add the platform-in-app <see cref="Notification"/> row (always
///         on, 05 §7.4).</item>
///   <item>For every enabled <see cref="UserNotificationPreference"/> with
///         a non-empty <see cref="UserNotificationPreference.ExternalId"/>,
///         add a <see cref="NotificationDelivery"/> row in
///         <see cref="DeliveryStatus.PENDING"/>.</item>
/// </list>
/// <para>
/// The dispatcher does NOT call <c>SaveChangesAsync</c> — the surrounding
/// MediatR notification handler runs inside the
/// <see cref="Skinora.Shared.Outbox"/> dispatcher's batch
/// <c>SaveChangesAsync</c>, so all writes commit atomically with the
/// originating <c>OutboxMessage</c> status update (05 §5.1, 09 §9.3).
/// </para>
/// <para>
/// T172e — the dispatcher no longer enqueues the delivery jobs. Enqueueing
/// here happened before the commit, and a worker that ran first found no row
/// and dropped the job. <see cref="NotificationDeliveryEnqueueInterceptor"/>
/// enqueues one <see cref="NotificationDeliveryJob"/> per PENDING row after
/// the commit (nothing when the save fails or rolls back), and
/// <see cref="NotificationDeliverySweepJob"/> re-queues any row that still
/// never got a job (05 §7.6).
/// </para>
/// </remarks>
public sealed class NotificationDispatcher : INotificationDispatcher
{
    private const string DefaultLocale = "en";

    private readonly AppDbContext _dbContext;
    private readonly INotificationTemplateResolver _templateResolver;
    private readonly INotificationRealtimePublisher _realtimePublisher;
    private readonly INotificationChannelAvailability _channels;
    private readonly ILogger<NotificationDispatcher> _logger;
    private readonly INotificationPhraseResolver? _phraseResolver;

    public NotificationDispatcher(
        AppDbContext dbContext,
        INotificationTemplateResolver templateResolver,
        INotificationRealtimePublisher realtimePublisher,
        INotificationChannelAvailability channels,
        ILogger<NotificationDispatcher> logger,
        INotificationPhraseResolver? phraseResolver = null)
    {
        _dbContext = dbContext;
        _templateResolver = templateResolver;
        _realtimePublisher = realtimePublisher;
        _channels = channels;
        _logger = logger;
        _phraseResolver = phraseResolver;
    }

    public async Task DispatchAsync(NotificationRequest request, CancellationToken cancellationToken)
    {
        var locale = await ResolveLocaleAsync(request.UserId, cancellationToken);
        var rendered = _templateResolver.Resolve(request.Type, locale, ResolveParameters(request, locale));

        var notification = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = request.UserId,
            TransactionId = request.TransactionId,
            FlagId = request.FlagId,
            MarketplaceOrderId = request.MarketplaceOrderId,
            Type = request.Type,
            Title = rendered.Title,
            Body = rendered.Body,
            IsRead = false,
        };

        _dbContext.Set<Notification>().Add(notification);

        // T62 — push the new row + the bumped unread count on /hubs/notifications
        // (07 §11.2 RT2). Best-effort fire-and-forget; the SignalR adapter logs
        // and swallows transport errors so an outbox-driven dispatch never
        // surfaces a redelivery signal because no client was listening. The
        // count is computed pre-commit (existing unread + 1) so a roll-back of
        // the surrounding transaction yields a transient over-count that the
        // frontend repairs on its next inbox fetch / reconnect (T96).
        var existingUnread = await _dbContext.Set<Notification>()
            .AsNoTracking()
            .CountAsync(n => n.UserId == request.UserId && !n.IsRead, cancellationToken);

        var (targetType, targetId) = NotificationTargetMapper.Resolve(
            request.Type, request.TransactionId, request.FlagId, request.MarketplaceOrderId);

        await _realtimePublisher.PublishNewNotificationAsync(
            request.UserId,
            new NotificationRealtimePayloads.NewNotification(
                Id: notification.Id,
                Type: notification.Type.ToString(),
                Message: notification.Title,
                TargetType: targetType,
                TargetId: targetId,
                CreatedAt: DateTime.UtcNow),
            cancellationToken);

        await _realtimePublisher.PublishUnreadCountChangedAsync(
            request.UserId,
            new NotificationRealtimePayloads.UnreadCountChanged(existingUnread + 1),
            cancellationToken);

        var enabledPreferences = await _dbContext.Set<UserNotificationPreference>()
            .Where(p => p.UserId == request.UserId
                        && p.IsEnabled
                        && p.ExternalId != null
                        && p.ExternalId != string.Empty)
            .ToListAsync(cancellationToken);

        // T165 — a channel switched off (Provider = disabled, production
        // Discord) or Misconfigured (real provider, incomplete secrets) gets no
        // delivery row: nothing could send it, and a row would only burn its
        // retry budget into a FAILED + admin alert for every notification. The
        // preference itself is kept — the channel resumes when it is live again.
        var skipped = enabledPreferences.RemoveAll(p => !_channels.IsAvailable(p.Channel));
        if (skipped > 0)
        {
            _logger.LogDebug(
                "Notification {Type} for {UserId}: {Skipped} enabled channel(s) skipped — channel unavailable in this deployment.",
                request.Type,
                request.UserId,
                skipped);
        }

        // T172n — channels the caller excluded for this notification (another
        // path already delivers the same event there). No delivery row, so no
        // send and no retry; the in-app row above is written regardless.
        if (request.SuppressedChannels.Count > 0)
        {
            var suppressed = enabledPreferences.RemoveAll(p => request.SuppressedChannels.Contains(p.Channel));
            if (suppressed > 0)
            {
                _logger.LogInformation(
                    "Notification {Type} for {UserId}: {Suppressed} enabled channel(s) suppressed by the caller ({Channels}).",
                    request.Type,
                    request.UserId,
                    suppressed,
                    string.Join(",", request.SuppressedChannels));
            }
        }

        foreach (var preference in enabledPreferences)
        {
            var delivery = new NotificationDelivery
            {
                Id = Guid.NewGuid(),
                NotificationId = notification.Id,
                Channel = preference.Channel,
                TargetExternalId = preference.ExternalId!,
                Status = DeliveryStatus.PENDING,
                AttemptCount = 0,
            };

            // T172e — no enqueue here: the job is enqueued after the caller's
            // commit (NotificationDeliveryEnqueueInterceptor).
            _dbContext.Set<NotificationDelivery>().Add(delivery);
        }

        _logger.LogInformation(
            "Notification dispatched — UserId={UserId} Type={Type} Locale={Locale} Channels={ChannelCount}",
            request.UserId,
            request.Type,
            locale,
            enabledPreferences.Count);
    }

    // T183 — sentences in the recipient's language become ordinary parameters.
    private IReadOnlyDictionary<string, string> ResolveParameters(NotificationRequest request, string locale)
    {
        if (request.Phrases.Count == 0)
            return request.Parameters;

        if (_phraseResolver is null)
        {
            throw new InvalidOperationException(
                $"Notification {request.Type} carries phrases but no {nameof(INotificationPhraseResolver)} is registered.");
        }

        var merged = new Dictionary<string, string>(request.Parameters, StringComparer.Ordinal);
        foreach (var (placeholder, phrases) in request.Phrases)
        {
            merged[placeholder] = _phraseResolver.Resolve(phrases, locale);
        }

        return merged;
    }

    private async Task<string> ResolveLocaleAsync(Guid userId, CancellationToken cancellationToken)
    {
        var locale = await _dbContext.Set<User>()
            .Where(u => u.Id == userId)
            .Select(u => u.PreferredLanguage)
            .FirstOrDefaultAsync(cancellationToken);

        return string.IsNullOrWhiteSpace(locale) ? DefaultLocale : locale;
    }
}
