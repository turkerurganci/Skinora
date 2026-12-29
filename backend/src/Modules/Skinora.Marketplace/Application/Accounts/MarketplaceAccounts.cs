using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Transactions.Infrastructure.Persistence;
using Skinora.Users.Application.Account;

namespace Skinora.Marketplace.Application.Accounts;

/// <inheritdoc cref="IMarketplaceAccounts"/>
public sealed class MarketplaceAccounts : IMarketplaceAccounts, IMarketplaceAccountProvisioner
{
    private readonly AppDbContext _db;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _clock;

    public MarketplaceAccounts(AppDbContext db, IServiceScopeFactory scopes, TimeProvider? clock = null)
    {
        _db = db;
        _scopes = scopes;
        _clock = clock ?? TimeProvider.System;
    }

    public void StageForNewUser(Guid userId) =>
        _db.Set<MarketplaceAccount>().Add(new MarketplaceAccount { UserId = userId });

    public async Task LockAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The marketplace account lock needs an open transaction to live in.");

        var nowUtc = _clock.GetUtcNow().UtcDateTime;
        foreach (var userId in userIds.Distinct().Order())
        {
            var updated = await _db.Set<MarketplaceAccount>()
                .Where(a => a.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.LockedAt, nowUtc), cancellationToken);
            if (updated != 1)
                throw new InvalidOperationException(
                    $"MarketplaceAccounts has no row for user {userId}; the item cannot be reserved safely.");
        }
    }

    public async Task EnsureAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (await db.Set<MarketplaceAccount>().AnyAsync(a => a.UserId == userId, cancellationToken))
            return;

        // The user may have sold before the row existed; same count as the migration's.
        var completedSales = await db.Set<Transaction>()
            .CountAsync(t => t.SellerId == userId && t.Status == TransactionStatus.COMPLETED, cancellationToken);

        db.Set<MarketplaceAccount>().Add(
            new MarketplaceAccount { UserId = userId, CompletedSaleCount = completedSales });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbConstraintViolations.IsUnique(ex))
        {
            // A concurrent request opened it first. A collision on the random
            // PublicId looks the same; then the row is still missing: rethrow.
            if (!await db.Set<MarketplaceAccount>().AnyAsync(a => a.UserId == userId, cancellationToken))
                throw;
        }
    }
}
