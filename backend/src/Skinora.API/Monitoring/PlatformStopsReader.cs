using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Orders;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Persistence;

namespace Skinora.API.Monitoring;

/// <summary>
/// T194 — the two stops that also stop a marketplace order's clock: the maintenance an
/// admin has switched on (07 §9.31), and a Steam outage, switched on or found by the
/// health probe.
/// </summary>
/// <remarks>
/// The probe's state is in memory. Until the first probe after a start nothing is known
/// about Steam, and a probe that fails before the threshold says neither.
/// </remarks>
public sealed class PlatformStopsReader : IPlatformStops
{
    private const string ActiveKey = "platform.maintenance.active";
    private const string TypeKey = "platform.maintenance.type";

    private readonly AppDbContext _db;
    private readonly PlatformHealthMonitorState _health;

    public PlatformStopsReader(AppDbContext db, PlatformHealthMonitorState health)
    {
        _db = db;
        _health = health;
    }

    public async Task<PlatformStops> ReadAsync(CancellationToken cancellationToken)
    {
        var settings = await _db.Set<SystemSetting>().AsNoTracking()
            .Where(s => s.Key == ActiveKey || s.Key == TypeKey)
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        var type = string.Equals(settings.GetValueOrDefault(ActiveKey), "true", StringComparison.OrdinalIgnoreCase)
            ? settings.GetValueOrDefault(TypeKey)
            : null;
        bool? steam = type == "STEAM_OUTAGE" || _health.IsInOutage(PlatformComponents.Steam) ? true
            : _health.LastProbeHealthy(PlatformComponents.Steam) == true ? false
            : null;
        return new PlatformStops(type == "PLATFORM_MAINTENANCE", steam);
    }
}
