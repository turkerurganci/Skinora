using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Skinora.Fraud.Application.Flags;
using Skinora.Fraud.Domain.Entities;
using Skinora.Shared.Domain.Seed;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Sanctions;
using Skinora.Users.Application.Account;
using Skinora.Users.Domain.Entities;

namespace Skinora.Fraud.Application.Sanctions;

/// <inheritdoc cref="ISanctionsViolationHandler"/>
public sealed class SanctionsViolationHandler : ISanctionsViolationHandler
{
    /// <summary>How often a save that lost a race on a transaction row is done over.</summary>
    private const int MaxAttempts = 5;

    /// <summary>SQL Server's error number for the victim of a deadlock.</summary>
    private const int DeadlockVictim = 1205;

    private readonly IFraudFlagService _flags;
    private readonly AppDbContext _db;
    private readonly IMarketplaceAccountLifecycle _marketplace;

    public SanctionsViolationHandler(
        IFraudFlagService flags, AppDbContext db, IMarketplaceAccountLifecycle? marketplace = null)
    {
        _flags = flags;
        _db = db;
        _marketplace = marketplace ?? NoMarketplaceAccountLifecycle.Instance;
    }

    public Task RecordWalletAttemptAsync(
        Guid userId,
        string attemptedAddress,
        string matchedList,
        CancellationToken cancellationToken)
    {
        var details = JsonSerializer.Serialize(new
        {
            source = "wallet_attempt",
            attemptedAddress,
            matchedList,
        });
        var reason = $"Sanctions match on wallet attempt ({matchedList})";
        return FlagAndFreezeAsync(userId, details, reason, cancellationToken);
    }

    public async Task RecordLoginAttemptAsync(
        string steamId64,
        string matchedList,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(steamId64))
            return;

        var userId = await _db.Set<User>()
            .IgnoreQueryFilters()
            .Where(u => u.SteamId == steamId64)
            .Select(u => u.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (userId == Guid.Empty)
            return;

        var details = JsonSerializer.Serialize(new
        {
            source = "login",
            steamId64,
            matchedList,
        });
        var reason = $"Sanctions match on login ({matchedList})";
        await FlagAndFreezeAsync(userId, details, reason, cancellationToken);
    }

    public Task RecordRetroactiveMatchAsync(
        Guid userId,
        string matchedAddress,
        string matchedList,
        CancellationToken cancellationToken)
    {
        var details = JsonSerializer.Serialize(new
        {
            source = "admin_retroactive",
            matchedAddress,
            matchedList,
        });
        var reason = $"Sanctions match on admin retroactive scan ({matchedList})";
        return FlagAndFreezeAsync(userId, details, reason, cancellationToken);
    }

    /// <summary>
    /// The flag and the holds are one save. It fails as a whole when one of the
    /// transactions changed since it was read (every send moves its
    /// <c>RowVersion</c>, T172t), or when the send and the holds of several
    /// transactions deadlock. It is done over from fresh data: the user must not
    /// stay unflagged because one of their payouts left in that moment.
    /// </summary>
    /// <remarks>
    /// T194 (05 §12.4) — the user's marketplace row is locked before the
    /// transactions are looked up. An order that becomes a transaction holds the
    /// same row: either it is done first and the transaction is found and frozen,
    /// or it comes second and finds the flag. The lock has to be the first of the
    /// database transaction, so this opens its own and is not called inside one.
    /// </remarks>
    private async Task FlagAndFreezeAsync(
        Guid userId,
        string details,
        string emergencyHoldReason,
        CancellationToken cancellationToken)
    {
        if (_db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("A sanctions match is recorded outside any open database transaction.");

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _marketplace.EnsureAsync(userId, cancellationToken);
                await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
                await _marketplace.LockAsync(userId, cancellationToken);
                await StageAsync(userId, details, emergencyHoldReason, cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            catch (Exception ex) when (attempt < MaxAttempts && LostARace(ex))
            {
                _db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>EF wraps a deadlock more than once (save, then execution strategy), so the whole chain is read.</summary>
    private static bool LostARace(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is DbUpdateConcurrencyException or SqlException { Number: DeadlockVictim }) return true;
        }
        return false;
    }

    private async Task StageAsync(
        Guid userId,
        string details,
        string emergencyHoldReason,
        CancellationToken cancellationToken)
    {
        // Idempotency: a user with a PENDING account-level SANCTIONS_MATCH flag
        // gets no second flag — admin still has the original open for review.
        var openFlagId = await _db.Set<FraudFlag>()
            .AsNoTracking()
            .Where(f => f.UserId == userId
                && f.Type == FraudFlagType.SANCTIONS_MATCH
                && f.Scope == FraudFlagScope.ACCOUNT_LEVEL
                && f.Status == ReviewStatus.PENDING
                && !f.IsDeleted)
            .Select(f => (Guid?)f.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (openFlagId is { } flagId)
        {
            // T177 (05 §12.6) — the flag says nothing about transactions that
            // appeared after it: whatever is active and not on hold is frozen now.
            await _flags.StageActiveTransactionHoldsAsync(
                userId, flagId, SeedConstants.SystemUserId, ActorType.SYSTEM,
                emergencyHoldReason, cancellationToken);
            return;
        }

        await _flags.StageAccountFlagAsync(
            userId: userId,
            type: FraudFlagType.SANCTIONS_MATCH,
            details: details,
            actorId: SeedConstants.SystemUserId,
            actorType: ActorType.SYSTEM,
            cascadeEmergencyHold: true,
            emergencyHoldReason: emergencyHoldReason,
            cancellationToken: cancellationToken);
    }
}
