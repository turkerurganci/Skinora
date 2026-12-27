using Skinora.Platform.Application.Visits;
using Skinora.Shared.Enums;

namespace Skinora.API.Services.AdminMonitoring;

// Response bodies of /admin/monitoring/* — 07 §9.36 (T172s).

public sealed record PeriodDto(DateTime From, DateTime To);

public sealed record MonitoringUserDto(string SteamId, string DisplayName);

// ---------- overview ----------

public enum KpiUnit
{
    COUNT,
    USDT,
    PERCENT,
    MINUTES,
}

/// <param name="Value">Null when the measure is undefined for the range (nothing to divide by, no sample).</param>
public sealed record KpiDto(string Key, string? Value, string? PreviousValue, KpiUnit Unit);

public sealed record OverviewSeriesPointDto(
    DateTime BucketStart,
    int Visits,
    int Visitors,
    int Logins,
    int RejectedLogins,
    int NewUsers,
    int TransactionsCreated,
    int TransactionsCompleted,
    int TransactionsCancelled,
    string CompletedVolume);

public sealed record AcquisitionDto(
    int Visitors, int Logins, int UsersLoggedIn, int NewUsers, int UsersCreatedTransaction);

public sealed record FunnelStageDto(TransactionStatus Stage, int Reached, int Lost, int InProgress);

public sealed record StageDurationDto(
    TransactionStatus From, TransactionStatus To, int SampleSize, double? MedianMinutes, double? P90Minutes);

public sealed record StatusCountDto(TransactionStatus Status, int Count);

/// <param name="Stage">Status before the closing transition; null when the history does not say.</param>
public sealed record CancellationDto(TransactionStatus Status, TransactionStatus? Stage, int Count);

public sealed record NetworkVolumeDto(BlockchainNetwork Network, int CompletedCount, string CompletedVolume);

public sealed record OverviewResponse(
    PeriodDto Period,
    PeriodDto PreviousPeriod,
    MonitoringBucket Bucket,
    DateTime GeneratedAt,
    IReadOnlyList<KpiDto> Kpis,
    IReadOnlyList<OverviewSeriesPointDto> Series,
    AcquisitionDto Acquisition,
    IReadOnlyList<FunnelStageDto> TransactionFunnel,
    IReadOnlyList<StageDurationDto> StageDurations,
    IReadOnlyList<StatusCountDto> StatusDistribution,
    IReadOnlyList<CancellationDto> Cancellations,
    IReadOnlyList<NetworkVolumeDto> Networks);

// ---------- activity ----------

/// <summary>
/// Event types of the activity feed. The declaration order is also the tie
/// break between events of the same instant, so it is part of the cursor.
/// </summary>
public enum ActivityType
{
    LOGIN,
    LOGIN_REJECTED,
    USER_REGISTERED,
    TRANSACTION_STATUS,
    PAYMENT_MOVEMENT,
    DISPUTE_OPENED,
    DISPUTE_RESOLVED,
    FLAG_CREATED,
    FLAG_REVIEWED,
    ADMIN_ACTION,
    NOTIFICATION_FAILED,
    VISIT_STARTED,
}

public enum ActivitySeverity
{
    INFO,
    SUCCESS,
    WARNING,
    CRITICAL,
}

public sealed record ActivityItemDto(
    string Id,
    DateTime OccurredAt,
    ActivityType Type,
    ActivitySeverity Severity,
    MonitoringUserDto? User,
    ActorType? ActorType,
    Guid? TransactionId,
    string? TransactionItemName,
    IReadOnlyDictionary<string, string?> Data);

public sealed record ActivityResponse(IReadOnlyList<ActivityItemDto> Items, string? NextCursor);

// ---------- logins ----------

public enum LoginOutcome
{
    SUCCESS,
    REJECTED,
}

/// <param name="IsVpn">Null on refused logins: the VPN signal is only read after a login succeeds.</param>
public sealed record LoginItemDto(
    string Id,
    DateTime OccurredAt,
    LoginOutcome Outcome,
    LoginRejectionReason? Reason,
    string? Detail,
    MonitoringUserDto? User,
    string? SteamId,
    string IpAddress,
    string? CountryCode,
    string? Device,
    string? UserAgent,
    bool? IsVpn);

public sealed record ReasonCountDto(LoginRejectionReason Reason, int Count);

public sealed record CountryCountDto(string? CountryCode, int Count);

public sealed record RejectedIpDto(string IpAddress, int Count, DateTime LastAt);

public sealed record LoginSummaryDto(
    int Success,
    int Rejected,
    int DistinctUsers,
    int DistinctIps,
    int Vpn,
    IReadOnlyList<ReasonCountDto> ByReason,
    IReadOnlyList<CountryCountDto> ByCountry,
    IReadOnlyList<RejectedIpDto> TopRejectedIps);

public sealed record LoginsResponse(
    IReadOnlyList<LoginItemDto> Items, int TotalCount, int Page, int PageSize, LoginSummaryDto Summary);

// ---------- visits ----------

public sealed record VisitSeriesPointDto(DateTime BucketStart, int Views, int Visitors);

public sealed record PageCountDto(string RouteKey, int Views, int Visitors);

public sealed record ReferrerCountDto(string? Host, int Views);

public sealed record DeviceCountDto(VisitDeviceType DeviceType, int Views);

public sealed record CountryViewsDto(string? CountryCode, int Views);

public sealed record LocaleCountDto(string Locale, int Views);

public sealed record ActionCountDto(string ActionKey, int Count);

public sealed record ErrorCountDto(string? Detail, int Count);

public sealed record ExitPageDto(string RouteKey, int Visits);

public sealed record VisitsResponse(
    int TotalViews,
    int DailyVisitors,
    int AuthenticatedViews,
    int TotalVisits,
    int KnownVisits,
    int? AverageDurationSeconds,
    int? AverageActiveSeconds,
    IReadOnlyList<VisitSeriesPointDto> Series,
    IReadOnlyList<PageCountDto> TopPages,
    IReadOnlyList<ReferrerCountDto> Referrers,
    IReadOnlyList<DeviceCountDto> Devices,
    IReadOnlyList<CountryViewsDto> Countries,
    IReadOnlyList<LocaleCountDto> Locales,
    IReadOnlyList<ActionCountDto> TopActions,
    IReadOnlyList<ErrorCountDto> TopErrors,
    IReadOnlyList<ExitPageDto> ExitPages);

public enum VisitIdentityFilter
{
    ALL,
    KNOWN,
    ANONYMOUS,
}

public record VisitSessionDto(
    Guid Id,
    MonitoringUserDto? User,
    DateTime StartedAt,
    DateTime LastSeenAt,
    int DurationSeconds,
    int ActiveSeconds,
    DateTime? EndedAt,
    VisitEndReason? EndReason,
    VisitPresence Presence,
    string EntryRouteKey,
    string ExitRouteKey,
    string? ReferrerHost,
    string? Device,
    VisitDeviceType DeviceType,
    string? CountryCode,
    string Locale,
    int PageViews,
    int Actions,
    int Errors,
    int? VisitNumber);

public enum TimelineSource
{
    SITE,
    SYSTEM,
}

public sealed record VisitTimelineItemDto(
    DateTime OccurredAt,
    TimelineSource Source,
    VisitEventKind? Kind,
    string? RouteKey,
    Guid? TransactionId,
    string? TransactionItemName,
    string? ActionKey,
    string? Detail,
    int? DurationSeconds,
    ActivityItemDto? Activity);

public sealed record VisitSessionDetailDto : VisitSessionDto
{
    public VisitSessionDetailDto(VisitSessionDto session, IReadOnlyList<VisitTimelineItemDto> timeline)
        : base(session)
    {
        Timeline = timeline;
    }

    public IReadOnlyList<VisitTimelineItemDto> Timeline { get; }
}

// ---------- attention ----------

public enum AttentionSeverity
{
    WARNING,
    CRITICAL,
}

public sealed record AttentionSampleDto(Guid? TransactionId, string Label, DateTime? At);

public sealed record AttentionItemDto(
    string Key,
    AttentionSeverity Severity,
    int Count,
    DateTime? OldestAt,
    IReadOnlyList<AttentionSampleDto> Samples);

public sealed record AttentionResponse(DateTime GeneratedAt, IReadOnlyList<AttentionItemDto> Items);

// ---------- system ----------

public enum ComponentStatus
{
    UP,
    DOWN,
    UNKNOWN,
}

/// <param name="Note"><c>OUTAGE</c> (declared, timeouts frozen), <c>PROBE_FAILED</c> (last probe failed, not yet an outage) or null.</param>
public sealed record SystemComponentDto(
    string Key, ComponentStatus Status, DateTime? LastCheckedAt, string? Note);

public sealed record OutboundStatusDto(
    BlockchainNetwork Network, int Pending, int AwaitingApproval, int Failed, DateTime? OldestPendingAt);

public sealed record NotificationChannelStatusDto(
    NotificationChannel Channel, int Sent, int Failed, int Pending);

public sealed record ReconciliationStatusDto(
    BlockchainNetwork Network, DateTime? LastRunAt, bool? LastRunOk, int? MismatchCount);

public sealed record DatabaseStatusDto(long UsedBytes, long? LimitBytes, DateTime? LastFullBackupAt);

public sealed record HeartbeatStatusDto(DateTime LastAt);

public sealed record SystemResponse(
    DateTime GeneratedAt,
    IReadOnlyList<SystemComponentDto> Components,
    IReadOnlyList<OutboundStatusDto> Outbound,
    IReadOnlyList<NotificationChannelStatusDto> Notifications,
    IReadOnlyList<ReconciliationStatusDto> Reconciliation,
    DatabaseStatusDto? Database,
    HeartbeatStatusDto? Heartbeat);
