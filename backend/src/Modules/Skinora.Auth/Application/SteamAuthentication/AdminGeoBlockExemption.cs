using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skinora.Admin.Domain.Entities;
using Skinora.Platform.Application.Audit;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.Auth.Application.SteamAuthentication;

/// <summary>
/// T227 (⚠ GÜVENLİK, 02 §21.1) — the one way around the country block: an admin has to reach
/// the panel even when the platform is closed to the country they are in.
/// </summary>
public interface IAdminGeoBlockExemption
{
    /// <summary>
    /// True when the account is open, not suspended and holds an admin role now. Ask only with
    /// an id Steam has vouched for.
    /// </summary>
    Task<bool> AppliesToAsync(string verifiedSteamId64, CancellationToken cancellationToken);

    /// <summary>
    /// Stages the audit row. The caller's save of the new session writes it, so there is no
    /// session without the row.
    /// </summary>
    Task StageRecordAsync(User admin, string countryCode, string? ipAddress, CancellationToken cancellationToken);

    /// <summary>
    /// True when a session of somebody who was given an admin role, and is not an admin now, is
    /// being renewed from a blocked country: they could not sign in from there any more. A
    /// person who never was an admin is not asked about, as before T227.
    /// </summary>
    Task<bool> HasLapsedAsync(Guid userId, string? ipAddress, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IAdminGeoBlockExemption"/>
public sealed class AdminGeoBlockExemption(
    AppDbContext db,
    IAdminAuthorityResolver authority,
    IGeoBlockCheck geoBlock,
    IAuditLogger auditLogger) : IAdminGeoBlockExemption
{
    public async Task<bool> AppliesToAsync(string verifiedSteamId64, CancellationToken cancellationToken)
    {
        var userId = await db.Set<User>().AsNoTracking()
            .Where(u => u.SteamId == verifiedSteamId64)
            .Select(u => (Guid?)u.Id)
            .SingleOrDefaultAsync(cancellationToken);

        return userId is { } id && (await authority.ResolveAsync(id, cancellationToken)).IsAdmin;
    }

    public Task StageRecordAsync(
        User admin, string countryCode, string? ipAddress, CancellationToken cancellationToken) =>
        auditLogger.LogAsync(new AuditLogEntry(
            UserId: admin.Id,
            ActorId: admin.Id,
            ActorType: ActorType.ADMIN,
            Action: AuditAction.ADMIN_LOGIN_GEO_EXEMPTED,
            EntityType: nameof(User),
            EntityId: admin.Id.ToString(),
            OldValue: null,
            NewValue: JsonSerializer.Serialize(new { countryCode }),
            IpAddress: ipAddress), cancellationToken);

    public async Task<bool> HasLapsedAsync(Guid userId, string? ipAddress, CancellationToken cancellationToken)
    {
        // Roles taken away stay as deleted rows.
        var everAnAdmin = await db.Set<AdminUserRole>().IgnoreQueryFilters()
            .AnyAsync(r => r.UserId == userId, cancellationToken);

        return everAnAdmin
            && !(await authority.ResolveAsync(userId, cancellationToken)).IsAdmin
            && (await geoBlock.EvaluateAsync(ipAddress, cancellationToken)).IsBlocked;
    }
}
