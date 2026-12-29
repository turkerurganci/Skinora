using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.Users.Application.Account;

/// <summary>
/// Executes deactivate (<c>POST /users/me/deactivate</c>) and delete
/// (<c>DELETE /users/me</c>) per 07 §5.17, 02 §19, 06 §6.2. Cross-module
/// side effects (transactions, notifications, refresh tokens) are fanned
/// out through port interfaces so this service only holds <c>User</c>
/// mutations directly.
/// </summary>
public sealed class AccountLifecycleService : IAccountLifecycleService
{
    /// <summary>
    /// 07 §5.17 U14 confirmation phrase — Turkish uppercase "SİL" with the
    /// dotted-I. Exact, case-sensitive match; any other value returns
    /// <c>VALIDATION_ERROR</c>.
    /// </summary>
    internal const string DeleteConfirmationPhrase = "SİL";

    private const string DeactivateMessage =
        "Hesabınız deaktif edildi. Tekrar giriş yaparak aktif edebilirsiniz.";
    private const string DeleteMessage =
        "Hesabınız silindi. Kişisel verileriniz temizlendi.";

    private readonly AppDbContext _db;
    private readonly IUserActiveTransactionChecker _activeTransactions;
    private readonly INotificationAccountAnonymizer _notificationAnonymizer;
    private readonly IAuthAccountAnonymizer _authAnonymizer;
    private readonly IVisitAccountAnonymizer _visitAnonymizer;
    private readonly TimeProvider _clock;
    private readonly IMarketplaceAccountLifecycle _marketplace;

    public AccountLifecycleService(
        AppDbContext db,
        IUserActiveTransactionChecker activeTransactions,
        INotificationAccountAnonymizer notificationAnonymizer,
        IAuthAccountAnonymizer authAnonymizer,
        IVisitAccountAnonymizer visitAnonymizer,
        TimeProvider clock,
        IMarketplaceAccountLifecycle? marketplace = null)
    {
        _db = db;
        _activeTransactions = activeTransactions;
        _notificationAnonymizer = notificationAnonymizer;
        _authAnonymizer = authAnonymizer;
        _visitAnonymizer = visitAnonymizer;
        _clock = clock;
        _marketplace = marketplace ?? NoMarketplaceAccountLifecycle.Instance;
    }

    public async Task<AccountDeactivateOutcome> DeactivateAsync(
        Guid userId, CancellationToken cancellationToken)
    {
        if (!await LiveUser(userId).AnyAsync(cancellationToken))
            return new AccountDeactivateOutcome.UserNotFound();

        if (await _activeTransactions.HasActiveTransactionsAsync(userId, cancellationToken))
            return new AccountDeactivateOutcome.HasActiveTransactions();

        await _marketplace.EnsureAsync(userId, cancellationToken);
        // T184 — listings are not touched: a deactivated seller's are hidden by
        // the publish condition and come back with the account (06 §9.11).
        var outcome = await RunLockedAsync<AccountDeactivateOutcome>(userId, async (locked, now, ct) =>
        {
            if (locked is null) return new AccountDeactivateOutcome.UserNotFound();
            if (await _activeTransactions.HasActiveTransactionsAsync(userId, ct))
                return new AccountDeactivateOutcome.HasActiveTransactions();

            locked.IsDeactivated = true;
            locked.DeactivatedAt = now;
            await _db.SaveChangesAsync(ct);
            return new AccountDeactivateOutcome.Success(now);
        }, cancellationToken);
        if (outcome is not AccountDeactivateOutcome.Success) return outcome;

        // Session termination (02 §19, 07 §5.17 U13). Refresh token rows are
        // revoked but not soft-deleted — the user can log back in and the row
        // history remains observable for audit.
        await _authAnonymizer.RevokeAllSessionsAsync(userId, cancellationToken);

        return outcome;
    }

    public async Task<AccountDeleteOutcome> DeleteAsync(
        Guid userId, string? confirmation, CancellationToken cancellationToken)
    {
        if (!string.Equals(confirmation, DeleteConfirmationPhrase, StringComparison.Ordinal))
            return new AccountDeleteOutcome.ConfirmationInvalid();

        if (!await LiveUser(userId).AnyAsync(cancellationToken))
            return new AccountDeleteOutcome.UserNotFound();

        if (await _activeTransactions.HasActiveTransactionsAsync(userId, cancellationToken))
            return new AccountDeleteOutcome.HasActiveTransactions();

        await _marketplace.EnsureAsync(userId, cancellationToken);
        return await RunLockedAsync<AccountDeleteOutcome>(userId, async (locked, now, ct) =>
        {
            if (locked is null) return new AccountDeleteOutcome.UserNotFound();
            if (await _activeTransactions.HasActiveTransactionsAsync(userId, ct))
                return new AccountDeleteOutcome.HasActiveTransactions();
            return await AnonymizeAsync(locked, now, ct);
        }, cancellationToken);
    }

    /// <summary>
    /// T184 (05 §12.5) — runs <paramref name="step"/> in a transaction that first
    /// locks the user's marketplace row, then reads the account again: the checks
    /// made before the lock only answer a hopeless request early, the ones that
    /// count are made under it. Otherwise an order placed in between would be left
    /// with a closed account. Repeated from the start when it is a deadlock victim.
    /// </summary>
    private Task<TOutcome> RunLockedAsync<TOutcome>(
        Guid userId,
        Func<User?, DateTime, CancellationToken, Task<TOutcome>> step,
        CancellationToken cancellationToken)
        => DeadlockRetry.RunAsync(async ct =>
        {
            await using var dbTx = await _db.Database.BeginTransactionAsync(ct);
            await _marketplace.LockAsync(userId, ct);
            var outcome = await step(
                await LiveUser(userId).FirstOrDefaultAsync(ct), _clock.GetUtcNow().UtcDateTime, ct);
            await dbTx.CommitAsync(ct);
            return outcome;
        }, cancellationToken, beforeRetry: _db.ChangeTracker.Clear);

    private async Task<AccountDeleteOutcome> AnonymizeAsync(
        User user, DateTime now, CancellationToken cancellationToken)
    {
        var userId = user.Id;

        // WP12 (T36) — account deletion fans PII anonymization across three
        // SaveChanges round-trips (User, then notification preferences/
        // deliveries, then auth refresh tokens). All three services share the
        // same scoped AppDbContext, so the one explicit DB transaction around
        // them (RunLockedAsync) makes the whole 06 §6.2 anonymization atomic: a
        // failure between steps can no longer leave the User anonymized while
        // notification ExternalIds or refresh-token DeviceInfo/IpAddress still
        // carry PII. No retry execution strategy is configured on AppDbContext,
        // so BeginTransactionAsync is used directly (same pattern as
        // TransactionCancellationService). Cache eviction inside the auth
        // anonymizer is not transactional, but a rolled-back delete only forces
        // a benign DB re-read of a token that is, in fact, still valid.

        // 06 §6.2 — anonymize User fields that carry PII. Transaction /
        // TransactionHistory / AuditLog / UserLoginLog rows are untouched
        // (kept as anonymous audit trail).
        var steamId = user.SteamId;
        AnonymizeUserInPlace(user, now);

        // 06 §6.2 (T146) — the saved payout/refund addresses are personal data
        // and live in their own per-network rows (06 §1.4); they are removed,
        // not masked. Transactions keep their own address snapshots, and the
        // append-only WalletAddressHistory keeps the audit trail.
        var walletRows = await _db.Set<UserWalletAddress>()
            .Where(w => w.UserId == userId)
            .ToListAsync(cancellationToken);
        _db.Set<UserWalletAddress>().RemoveRange(walletRows);

        // Persist User anonymization first — the NotificationDelivery masking
        // below reads Channel + current TargetExternalId, so a single-round
        // SaveChanges is sufficient and keeps the operation simple.
        await _db.SaveChangesAsync(cancellationToken);

        // T172s (06 §6.2) — refused sign-ins name the Steam id themselves, also
        // on rows written before the account existed. The rows stay as security
        // evidence; what ties them to the person goes.
        await _db.Set<LoginRejection>()
            .Where(r => r.UserId == userId || r.SteamId == steamId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.UserId, (Guid?)null)
                .SetProperty(r => r.SteamId, (string?)null),
                cancellationToken);
        await _visitAnonymizer.AnonymizeAsync(userId, cancellationToken);

        await _notificationAnonymizer.AnonymizeAsync(userId, cancellationToken);
        await _authAnonymizer.AnonymizeSessionsAsync(userId, cancellationToken);

        // T184 — last: open listings close and the marketplace's personal fields
        // are emptied (06 §9.11).
        await _marketplace.EraseAsync(userId, now, cancellationToken);

        return new AccountDeleteOutcome.Success(now);
    }

    private IQueryable<User> LiveUser(Guid userId)
        => _db.Set<User>().Where(u => u.Id == userId && !u.IsDeactivated);

    private static void AnonymizeUserInPlace(User user, DateTime now)
    {
        // SteamId: UNIQUE + NOT NULL must survive — use "ANON_" + 15 hex so
        // the combined length stays inside the 20-char column. Collision
        // probability across 15 hex chars (~60 bits) is negligible; a DB
        // unique-constraint violation on insert would still surface to the
        // caller as a transient error rather than silent corruption.
        user.SteamId = $"ANON_{Guid.NewGuid():N}"[..20];
        user.SteamDisplayName = "Deleted User";
        user.SteamAvatarUrl = null;

        user.Email = null;
        user.EmailVerifiedAt = null;

        // Steam trade URL triple carries Steam identity — clear together.
        user.SteamTradeUrl = null;
        user.SteamTradePartner = null;
        user.SteamTradeAccessToken = null;

        user.IsDeleted = true;
        user.DeletedAt = now;
    }
}
