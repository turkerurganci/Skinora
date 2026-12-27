using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skinora.API.RateLimiting;
using Skinora.API.Services.AdminMonitoring;
using Skinora.Auth.Configuration;
using Skinora.Shared.Enums;
using Skinora.Shared.Models;

namespace Skinora.API.Controllers;

/// <summary>
/// The admin monitoring screens (S23, 07 §9.36, T172s). Read-only: nothing here
/// changes a transaction, a payment or an account.
/// </summary>
/// <remarks>
/// Query values are parsed by hand so that every bad value gets the same
/// <c>400 VALIDATION_ERROR</c> envelope with a message naming the field.
/// </remarks>
[ApiController]
[Route("api/v1/admin/monitoring")]
[Authorize(Policy = AuthPolicies.PermissionPrefix + "VIEW_MONITORING")]
public sealed partial class AdminMonitoringController : ControllerBase
{
    public const string ErrorValidation = "VALIDATION_ERROR";
    public const string TruncatedHeader = "X-Export-Truncated";
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;
    private const int MaxSearchLength = 100;

    /// <summary>Keeps <c>(page - 1) * pageSize</c> inside an int.</summary>
    private const int MaxPage = 1_000_000;

    private readonly TimeProvider _clock;

    public AdminMonitoringController(TimeProvider clock)
    {
        _clock = clock;
    }

    /// <summary>AD43 — <c>GET /admin/monitoring/overview</c>.</summary>
    [HttpGet("overview")]
    [RateLimit("admin-read")]
    public async Task<IActionResult> Overview(
        [FromServices] IMonitoringOverviewService service,
        [FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? tzOffset,
        CancellationToken cancellationToken) =>
        TryPeriod(from, to, tzOffset, out var period, out var error)
            ? Ok(await service.GetAsync(period, cancellationToken))
            : Invalid(error);

    /// <summary>AD44 — <c>GET /admin/monitoring/activity</c>.</summary>
    [HttpGet("activity")]
    [RateLimit("admin-read")]
    public async Task<IActionResult> Activity(
        [FromServices] IMonitoringActivityService service,
        [FromQuery] string? types, [FromQuery] string? steamId, [FromQuery] string? transactionId,
        [FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? cursor, [FromQuery] string? pageSize,
        CancellationToken cancellationToken)
    {
        if (!TryPeriod(from, to, null, out var period, out var error)) return Invalid(error);

        var parsedTypes = new List<ActivityType>();
        foreach (var raw in (types ?? string.Empty).Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryEnum<ActivityType>(raw, out var type) || type is null) return Invalid("types has an unknown value.");
            parsedTypes.Add(type.Value);
        }
        if (!TryGuid(transactionId, out var parsedTransactionId)) return Invalid("transactionId must be a GUID.");

        ActivityCursor? parsedCursor = null;
        if (!string.IsNullOrEmpty(cursor) && (parsedCursor = ActivityCursor.TryDecode(cursor)) is null)
            return Invalid("cursor is not valid.");
        if (!TryPageSize(pageSize, MonitoringActivityService.DefaultPageSize, out var size))
            return Invalid("pageSize must be a positive number.");

        return Ok(await service.ListAsync(
            new ActivityQuery(period, parsedTypes, Text(steamId), parsedTransactionId, parsedCursor, size),
            cancellationToken));
    }

    /// <summary>AD45 — <c>GET /admin/monitoring/logins</c>.</summary>
    [HttpGet("logins")]
    [RateLimit("admin-read")]
    public async Task<IActionResult> Logins(
        [FromServices] IMonitoringLoginsService service,
        [FromQuery] string? outcome, [FromQuery] string? reason, [FromQuery] string? search,
        [FromQuery] string? countryCode, [FromQuery] string? from, [FromQuery] string? to,
        [FromQuery] string? page, [FromQuery] string? pageSize,
        CancellationToken cancellationToken)
    {
        if (!TryPeriod(from, to, null, out var period, out var error)) return Invalid(error);
        if (!TryEnum<LoginOutcome>(outcome, out var parsedOutcome)) return Invalid("outcome has an unknown value.");
        if (!TryEnum<LoginRejectionReason>(reason, out var parsedReason)) return Invalid("reason has an unknown value.");
        if (!TryPage(page, pageSize, out var pageNumber, out var size)) return Invalid(PageError);

        var country = Text(countryCode)?.ToUpperInvariant();
        if (country is not null && !CountryPattern().IsMatch(country))
            return Invalid("countryCode must be two letters.");
        var text = Text(search);
        if (text is { Length: > MaxSearchLength })
            return Invalid($"search may not exceed {MaxSearchLength} characters.");

        return Ok(await service.ListAsync(
            new LoginsQuery(period, parsedOutcome, parsedReason, text, country, pageNumber, size), cancellationToken));
    }

    /// <summary>AD46 — <c>GET /admin/monitoring/visits</c>.</summary>
    [HttpGet("visits")]
    [RateLimit("admin-read")]
    public async Task<IActionResult> Visits(
        [FromServices] IMonitoringVisitsService service,
        [FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? tzOffset,
        CancellationToken cancellationToken) =>
        TryPeriod(from, to, tzOffset, out var period, out var error)
            ? Ok(await service.SummaryAsync(period, cancellationToken))
            : Invalid(error);

    /// <summary>AD47 — <c>GET /admin/monitoring/visits/sessions</c>.</summary>
    [HttpGet("visits/sessions")]
    [RateLimit("admin-read")]
    public async Task<IActionResult> VisitSessions(
        [FromServices] IMonitoringVisitsService service,
        [FromQuery] string? steamId, [FromQuery] string? identity, [FromQuery] string? transactionId,
        [FromQuery] string? hasErrors, [FromQuery] string? from, [FromQuery] string? to,
        [FromQuery] string? page, [FromQuery] string? pageSize,
        CancellationToken cancellationToken)
    {
        if (!TryPeriod(from, to, null, out var period, out var error)) return Invalid(error);
        if (!TryEnum<VisitIdentityFilter>(identity, out var parsedIdentity))
            return Invalid("identity has an unknown value.");
        if (!TryGuid(transactionId, out var parsedTransactionId)) return Invalid("transactionId must be a GUID.");
        bool? parsedHasErrors = null;
        if (Text(hasErrors) is { } rawHasErrors)
        {
            if (!bool.TryParse(rawHasErrors, out var flag)) return Invalid("hasErrors must be true or false.");
            parsedHasErrors = flag;
        }
        if (!TryPage(page, pageSize, out var pageNumber, out var size)) return Invalid(PageError);

        return Ok(await service.ListSessionsAsync(
            new VisitSessionsQuery(
                period, Text(steamId), parsedIdentity ?? VisitIdentityFilter.ALL, parsedTransactionId,
                parsedHasErrors, pageNumber, size),
            cancellationToken));
    }

    /// <summary>AD48 — <c>GET /admin/monitoring/visits/sessions/:id</c>.</summary>
    [HttpGet("visits/sessions/{id:guid}")]
    [RateLimit("admin-read")]
    public async Task<IActionResult> VisitSession(
        Guid id, [FromServices] IMonitoringVisitsService service, CancellationToken cancellationToken) =>
        await service.GetSessionAsync(id, cancellationToken) is { } session
            ? Ok(session)
            : NotFound(ApiResponse<object>.Fail("NOT_FOUND", "Visit not found.", traceId: HttpContext.TraceIdentifier));

    /// <summary>AD49 — <c>GET /admin/monitoring/attention</c>.</summary>
    [HttpGet("attention")]
    [RateLimit("admin-read")]
    public async Task<IActionResult> Attention(
        [FromServices] IMonitoringStatusService service, CancellationToken cancellationToken) =>
        Ok(await service.AttentionAsync(cancellationToken));

    /// <summary>AD50 — <c>GET /admin/monitoring/system</c>.</summary>
    [HttpGet("system")]
    [RateLimit("admin-read")]
    public async Task<IActionResult> SystemStatus(
        [FromServices] IMonitoringStatusService service, CancellationToken cancellationToken) =>
        Ok(await service.SystemAsync(cancellationToken));

    /// <summary>AD51 — <c>GET /admin/monitoring/export</c>.</summary>
    [HttpGet("export")]
    [RateLimit("admin-read")]
    public async Task<IActionResult> Export(
        [FromServices] IMonitoringExportService service,
        [FromServices] ILogger<AdminMonitoringController> logger,
        [FromQuery] string? dataset, [FromQuery] string? from, [FromQuery] string? to,
        CancellationToken cancellationToken)
    {
        if (!TryPeriod(from, to, null, out var period, out var error)) return Invalid(error);
        if (!TryEnum<MonitoringDataset>(dataset, out var parsed) || parsed is not { } set)
            return Invalid("dataset must be ACTIVITY, LOGINS, TRANSACTIONS or VISITS.");

        var export = await service.ExportAsync(set, period, cancellationToken);
        logger.LogInformation(
            "Monitoring export: admin {AdminId} downloaded {Dataset} from {From:o} to {To:o} ({RowCount} rows, truncated {Truncated}).",
            User.FindFirstValue(AuthClaimTypes.UserId), set, period.From, period.To, export.RowCount, export.Truncated);

        if (export.Truncated) Response.Headers[TruncatedHeader] = "true";
        return File(
            export.Content, "text/csv; charset=utf-8",
            $"skinora-{set.ToString().ToLowerInvariant()}-{period.From:yyyyMMdd}-{period.To:yyyyMMdd}.csv");
    }

    // ---------- parsing ----------

    private const string PageError = "page and pageSize must be positive numbers.";

    private bool TryPeriod(
        string? from, string? to, string? tzOffset, out MonitoringPeriod period, out string error)
    {
        period = null!;
        int? offset = null;
        if (Text(tzOffset) is { } rawOffset)
        {
            if (!int.TryParse(rawOffset, System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsedOffset))
            {
                error = "tzOffset must be a whole number of minutes.";
                return false;
            }
            offset = parsedOffset;
        }

        var parsed = MonitoringPeriod.TryCreate(from, to, offset, _clock.GetUtcNow().UtcDateTime, out var message);
        error = message ?? string.Empty;
        if (parsed is null) return false;
        period = parsed;
        return true;
    }

    private static bool TryPage(string? page, string? pageSize, out int pageNumber, out int size)
    {
        size = 0;
        pageNumber = 1;
        if (Text(page) is { } raw && (!TryPositive(raw, out pageNumber) || pageNumber > MaxPage)) return false;
        return TryPageSize(pageSize, DefaultPageSize, out size);
    }

    /// <summary>A size above the maximum is lowered to it, like the other admin lists.</summary>
    private static bool TryPageSize(string? raw, int fallback, out int size)
    {
        size = fallback;
        if (Text(raw) is not { } text) return true;
        if (!TryPositive(text, out size)) return false;
        size = Math.Min(size, MaxPageSize);
        return true;
    }

    private static bool TryPositive(string raw, out int value) =>
        int.TryParse(raw, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out value) && value > 0;

    /// <summary>Exact names only; <c>Enum.TryParse</c> alone would also accept numbers and lists.</summary>
    private static bool TryEnum<TEnum>(string? raw, out TEnum? value) where TEnum : struct, Enum
    {
        value = null;
        if (Text(raw) is not { } text) return true;
        if (!Enum.GetNames<TEnum>().Contains(text, StringComparer.Ordinal)) return false;
        value = Enum.Parse<TEnum>(text);
        return true;
    }

    private static bool TryGuid(string? raw, out Guid? value)
    {
        value = null;
        if (Text(raw) is not { } text) return true;
        if (!Guid.TryParse(text, out var parsed)) return false;
        value = parsed;
        return true;
    }

    private static string? Text(string? raw) => string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    private BadRequestObjectResult Invalid(string message) =>
        BadRequest(ApiResponse<object>.Fail(ErrorValidation, message, traceId: HttpContext.TraceIdentifier));

    [GeneratedRegex(@"\A[A-Z]{2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CountryPattern();
}
