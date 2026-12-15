using Microsoft.Extensions.Logging;
using Skinora.Notifications.Application.Notifications;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Outbox;

namespace Skinora.Notifications.Application.EventHandlers;

/// <summary>
/// WP16 — translates a <see cref="PlatformOutageAlertEvent"/> (health probe —
/// 05 §4.4, 02 §3.3) into an
/// <see cref="NotificationType.ADMIN_PLATFORM_OUTAGE"/> in-app notification for
/// every admin. A Steam / blockchain sidecar crossed the outage threshold (or
/// recovered), so a durable admin-inbox record sits beside the transient
/// realtime banner and the <c>PLATFORM_OUTAGE_DETECTED</c> audit row. The probe
/// has already frozen the affected timeouts by the time this arrives (backlog
/// WP1/T50, 02 §3.3); the admin can still apply a manual maintenance freeze (WP7).
/// </summary>
/// <remarks>
/// T172n (owner's decision 2026-12-14: "Sunucununki kapansın") — for a
/// component whose outage Grafana already announces, the Telegram and e-mail
/// copies are not sent: the money alarm <c>blockchain-service-degraded</c>
/// (T170) fires on <c>skinora_backend_blockchain_service_degraded{network}</c>,
/// the probe's own outage state, so every DEGRADED / RECOVERED of a blockchain
/// component reached the operator twice. Known limit (owner accepted,
/// DEPLOY_RUNBOOK §P.4): an outage lasting ~one probe interval can fall between
/// two of Grafana's one-minute evaluations and is then announced only in the
/// panel and the audit log (estimate ~5%). The in-app row, the realtime push,
/// the outbox event and the audit row are unchanged. STEAM keeps every channel:
/// no Grafana rule reads its probe state (<c>steam-sidecar-down</c> covers only
/// an unreachable service, not a Steam Web API / Community outage).
/// </remarks>
public sealed class PlatformOutageAdminNotificationConsumer
    : AdminBroadcastNotificationConsumerBase<PlatformOutageAlertEvent>
{
    /// <summary>
    /// T172n — health components whose DEGRADED / RECOVERED transition the
    /// Grafana money alarm <c>blockchain-service-degraded</c> already sends to
    /// the operator's Telegram and e-mail. Values match
    /// <c>Skinora.API.Monitoring.PlatformComponents</c> (pinned by
    /// <c>NotificationAlertingProvisioningTests.SilencedOutageComponents_*</c>).
    /// </summary>
    public static readonly IReadOnlySet<string> ComponentsAlertedByGrafana =
        new HashSet<string>(StringComparer.Ordinal) { "BLOCKCHAIN_TRON", "BLOCKCHAIN_ETHEREUM" };

    /// <summary>
    /// T172n — the channels Grafana's money-alarm contact point uses (Telegram +
    /// e-mail); for <see cref="ComponentsAlertedByGrafana"/> they are not
    /// delivered by the backend.
    /// </summary>
    public static readonly IReadOnlyList<NotificationChannel> ChannelsCoveredByGrafana =
        new[] { NotificationChannel.TELEGRAM, NotificationChannel.EMAIL };

    public PlatformOutageAdminNotificationConsumer(
        INotificationDispatcher dispatcher,
        IProcessedEventStore processedEventStore,
        IAdminRecipientResolver adminRecipients,
        ILogger<PlatformOutageAdminNotificationConsumer> logger)
        : base(dispatcher, processedEventStore, adminRecipients, logger)
    {
    }

    protected override string ConsumerName => "notifications.platform-outage-admin";

    protected override AdminNotificationTemplate BuildAdminTemplate(PlatformOutageAlertEvent domainEvent)
        => new(
            Type: NotificationType.ADMIN_PLATFORM_OUTAGE,
            Parameters: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Component"] = domainEvent.Component,
                ["Status"] = domainEvent.Status,
            },
            SuppressedChannels: ComponentsAlertedByGrafana.Contains(domainEvent.Component)
                ? ChannelsCoveredByGrafana
                : null);
}
