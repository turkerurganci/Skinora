using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Outbox;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// T191 — tells a seller that all of the listings have just been hidden (03 §13.15,
/// 05 §12.12). Whoever writes the reason calls this in the same transaction, once per
/// change; the listings themselves need no write.
/// </summary>
public sealed class ListingsHiddenNotices
{
    private readonly AppDbContext _db;
    private readonly IOutboxService _outbox;

    public ListingsHiddenNotices(AppDbContext db, IOutboxService outbox)
    {
        _db = db;
        _outbox = outbox;
    }

    /// <summary>
    /// Adds the event; the caller saves it with its own change. Silent while the
    /// marketplace is closed, and for a seller with nothing on sale: nothing was hidden.
    /// </summary>
    /// <param name="hiddenUntil">The end of a sales ban; otherwise null.</param>
    public async Task AnnounceAsync(
        Guid sellerId, MarketplaceListingsHiddenReason reason, DateTime? hiddenUntil, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        if (!await IsOpenAsync(cancellationToken)
            || !await _db.Set<MarketplaceListing>().AnyAsync(
                l => l.SellerId == sellerId && l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt > nowUtc,
                cancellationToken))
            return;
        await _outbox.PublishAsync(
            new MarketplaceListingsHiddenEvent(Guid.NewGuid(), sellerId, reason, hiddenUntil, nowUtc), cancellationToken);
    }

    // The one switch, without the settings IMarketplaceTermsProvider needs for the rest: the
    // Steam reads call this too.
    private async Task<bool> IsOpenAsync(CancellationToken cancellationToken)
    {
        var stored = await _db.Set<SystemSetting>().AsNoTracking()
            .Where(s => s.Key == MarketplaceSettings.EnabledKey && s.IsConfigured)
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        return MarketplaceSettings.ReadFlag(stored, MarketplaceSettings.EnabledKey);
    }
}

/// <summary>
/// T191 — the notices of <see cref="MarketplaceListingsHiddenReason.ACCOUNT_CONDITION"/>. A
/// flag, a suspension and the loss of the right to trade are one reason to the seller, so
/// only the one that began first speaks; the others hide nothing new (05 §12.12).
/// </summary>
/// <remarks>
/// Each asks the same question of what is in force at that moment, so it does not matter
/// that a flag's or a suspension's event comes later than the next one began: of those in
/// force exactly one is the first.
/// </remarks>
public sealed class AccountConditionNotices
{
    private readonly AppDbContext _db;
    private readonly IFlaggedAccountsQuery _flaggedAccounts;
    private readonly ListingsHiddenNotices _notices;

    public AccountConditionNotices(
        AppDbContext db, IFlaggedAccountsQuery flaggedAccounts, ListingsHiddenNotices notices)
    {
        _db = db;
        _flaggedAccounts = flaggedAccounts;
        _notices = notices;
    }

    public Task AnnounceSuspensionAsync(Guid sellerId, DateTime nowUtc, CancellationToken cancellationToken) =>
        AnnounceAsync(sellerId, new Condition(Kind.Suspension), nowUtc, cancellationToken);

    public Task AnnounceFlagAsync(Guid sellerId, Guid flagId, DateTime nowUtc, CancellationToken cancellationToken) =>
        AnnounceAsync(sellerId, new Condition(Kind.Flag, flagId), nowUtc, cancellationToken);

    /// <summary>In the transaction that has just written the loss.</summary>
    public Task AnnounceTradeLossAsync(Guid sellerId, DateTime nowUtc, CancellationToken cancellationToken) =>
        AnnounceAsync(sellerId, new Condition(Kind.TradeLoss), nowUtc, cancellationToken);

    /// <summary>Silent too when the condition has ended by now: nothing is hidden by it any more.</summary>
    private async Task AnnounceAsync(
        Guid sellerId, Condition condition, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (await ReadFirstAsync(sellerId, cancellationToken) == condition)
            await _notices.AnnounceAsync(
                sellerId, MarketplaceListingsHiddenReason.ACCOUNT_CONDITION, null, nowUtc, cancellationToken);
    }

    private async Task<Condition?> ReadFirstAsync(Guid sellerId, CancellationToken cancellationToken)
    {
        var inForce = new List<(DateTime Since, Condition Condition)>();
        var user = await _db.Set<User>().AsNoTracking()
            .Where(u => u.Id == sellerId && u.IsSuspended)
            .Select(u => new { u.SuspendedAt }).SingleOrDefaultAsync(cancellationToken);
        if (user is not null) inForce.Add((user.SuspendedAt ?? DateTime.MinValue, new Condition(Kind.Suspension)));

        var flag = await _flaggedAccounts.ActiveFlags().Where(f => f.UserId == sellerId)
            .OrderBy(f => f.CreatedAt).ThenBy(f => f.Id).FirstOrDefaultAsync(cancellationToken);
        if (flag is not null) inForce.Add((flag.CreatedAt, new Condition(Kind.Flag, flag.Id)));

        // The time of the last check: when the right was lost is not kept. A later check only
        // moves the loss behind a condition that began in between; the loss was told then,
        // and that condition speaks as well only if its event was still on its way.
        var trade = await _db.Set<MarketplaceAccount>().AsNoTracking()
            .Where(a => a.UserId == sellerId && a.TradeEligibility == TradeEligibilitySnapshot.NOT_ELIGIBLE)
            .Select(a => new { a.TradeEligibilityCheckedAt }).SingleOrDefaultAsync(cancellationToken);
        if (trade is not null) inForce.Add((trade.TradeEligibilityCheckedAt ?? DateTime.MinValue, new Condition(Kind.TradeLoss)));

        return inForce.Count == 0 ? null : inForce.OrderBy(c => c.Since).ThenBy(c => c.Condition.Kind).First().Condition;
    }

    private enum Kind
    {
        Suspension,
        Flag,
        TradeLoss,
    }

    private sealed record Condition(Kind Kind, Guid? FlagId = null);
}

/// <summary>
/// T191 — a suspension and an account flag are written by modules that do not know the
/// marketplace; their events are turned into the seller's notice here.
/// </summary>
/// <remarks>
/// The outbox dispatcher saves what is added. An error stays here: the same event also
/// carries P2P's own notification, which must not wait for the marketplace (O1).
/// </remarks>
public sealed class HiddenByAccountConditionConsumer
    : INotificationHandler<AccountSuspendedEvent>, INotificationHandler<FraudFlagCreatedEvent>
{
    public const string ConsumerName = "marketplace.listings-hidden-by-account";

    private readonly AccountConditionNotices _notices;
    private readonly IProcessedEventStore _processed;
    private readonly TimeProvider _clock;
    private readonly ILogger<HiddenByAccountConditionConsumer> _logger;

    public HiddenByAccountConditionConsumer(
        AccountConditionNotices notices, IProcessedEventStore processed, TimeProvider clock,
        ILogger<HiddenByAccountConditionConsumer> logger)
    {
        _notices = notices;
        _processed = processed;
        _clock = clock;
        _logger = logger;
    }

    public Task Handle(AccountSuspendedEvent notification, CancellationToken cancellationToken) =>
        HandleAsync(
            notification.EventId,
            now => _notices.AnnounceSuspensionAsync(notification.UserId, now, cancellationToken),
            cancellationToken);

    public Task Handle(FraudFlagCreatedEvent notification, CancellationToken cancellationToken) =>
        notification.Scope != FraudFlagScope.ACCOUNT_LEVEL
            ? Task.CompletedTask
            : HandleAsync(
                notification.EventId,
                now => _notices.AnnounceFlagAsync(notification.UserId, notification.FraudFlagId, now, cancellationToken),
                cancellationToken);

    private async Task HandleAsync(Guid eventId, Func<DateTime, Task> announce, CancellationToken cancellationToken)
    {
        try
        {
            if (await _processed.ExistsAsync(eventId, ConsumerName, cancellationToken)) return;
            await announce(_clock.GetUtcNow().UtcDateTime);
            await _processed.MarkAsProcessedAsync(eventId, ConsumerName, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                "The hidden listings notice for event {EventId} could not be made: {ErrorType}.", eventId, ex.GetType().Name);
        }
    }
}
