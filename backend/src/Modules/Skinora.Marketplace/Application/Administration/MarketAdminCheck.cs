using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Administration;

/// <summary>
/// T192 (⚠ GÜVENLİK) — whether the signed-in admin may still act. The permission is in
/// the token, and a suspension neither ends the session nor stops its renewal.
/// </summary>
public interface IMarketAdminCheck
{
    /// <returns>False when suspended; null when the account is closed or deleted.</returns>
    Task<bool?> MayActAsync(Guid adminId, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMarketAdminCheck"/>
public sealed class MarketAdminCheck : IMarketAdminCheck
{
    private readonly AppDbContext _db;

    public MarketAdminCheck(AppDbContext db) => _db = db;

    // A deleted user is left out by the global filter.
    public Task<bool?> MayActAsync(Guid adminId, CancellationToken cancellationToken) =>
        _db.Set<User>()
            .Where(u => u.Id == adminId && !u.IsDeactivated)
            .Select(u => (bool?)!u.IsSuspended)
            .SingleOrDefaultAsync(cancellationToken);
}
