using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Services.AdminMonitoring;

/// <summary>
/// Names behind ids for the monitoring screens (T172s). Query filters are off:
/// a deleted account or transaction still has a past, and its row must not
/// vanish from it (account deletion has already replaced the personal fields).
/// </summary>
public static class MonitoringLookups
{
    /// <summary>
    /// Ids per lookup query. SQL Server is sent the list as one JSON parameter,
    /// but a bounded list keeps the plan and the round trip small.
    /// </summary>
    private const int ChunkSize = 1000;

    public static async Task<Guid?> FindUserIdAsync(
        AppDbContext db, string steamId, CancellationToken cancellationToken)
    {
        var rows = await db.Set<User>().AsNoTracking().IgnoreQueryFilters()
            .Where(u => u.SteamId == steamId)
            .Select(u => u.Id)
            .Take(1)
            .ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : rows[0];
    }

    public static async Task<IReadOnlyDictionary<Guid, MonitoringUserDto>> UsersAsync(
        AppDbContext db, IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, MonitoringUserDto>();
        foreach (var chunk in ids.OfType<Guid>().Distinct().Chunk(ChunkSize))
        {
            var rows = await db.Set<User>().AsNoTracking().IgnoreQueryFilters()
                .Where(u => chunk.Contains(u.Id))
                .Select(u => new { u.Id, u.SteamId, u.SteamDisplayName })
                .ToListAsync(cancellationToken);
            foreach (var row in rows) result[row.Id] = new MonitoringUserDto(row.SteamId, row.SteamDisplayName);
        }
        return result;
    }

    public static async Task<IReadOnlyDictionary<Guid, string>> ItemNamesAsync(
        AppDbContext db, IEnumerable<Guid?> transactionIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, string>();
        foreach (var chunk in transactionIds.OfType<Guid>().Distinct().Chunk(ChunkSize))
        {
            var rows = await db.Set<Transaction>().AsNoTracking().IgnoreQueryFilters()
                .Where(t => chunk.Contains(t.Id))
                .Select(t => new { t.Id, t.ItemName })
                .ToListAsync(cancellationToken);
            foreach (var row in rows) result[row.Id] = row.ItemName;
        }
        return result;
    }

    public static T? Find<T>(this IReadOnlyDictionary<Guid, T> lookup, Guid? id) where T : class =>
        id is { } key && lookup.TryGetValue(key, out var value) ? value : null;
}
