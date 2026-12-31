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

    private readonly AppDbContext _db;
    private readonly IFlaggedAccountsQuery _flaggedAccounts;
    private readonly ListingsHiddenNotices _notices;
    private readonly IProcessedEventStore _processed;
    private readonly TimeProvider _clock;
    private readonly ILogger<HiddenByAccountConditionConsumer> _logger;

    public HiddenByAccountConditionConsumer(
        AppDbContext db, IFlaggedAccountsQuery flaggedAccounts, ListingsHiddenNotices notices,
        IProcessedEventStore processed, TimeProvider clock, ILogger<HiddenByAccountConditionConsumer> logger)
    {
        _db = db;
        _flaggedAccounts = flaggedAccounts;
        _notices = notices;
        _processed = processed;
        _clock = clock;
        _logger = logger;
    }

    // Lifted before the event was delivered: nothing is hidden any more.
    public Task Handle(AccountSuspendedEvent notification, CancellationToken cancellationToken) =>
        HandleAsync(
            notification.EventId, notification.UserId,
            () => _db.Set<User>().AnyAsync(u => u.Id == notification.UserId && u.IsSuspended, cancellationToken),
            cancellationToken);

    // A second flag, or one on a suspended account, hides nothing new.
    public Task Handle(FraudFlagCreatedEvent notification, CancellationToken cancellationToken) =>
        notification.Scope != FraudFlagScope.ACCOUNT_LEVEL
            ? Task.CompletedTask
            : HandleAsync(
                notification.EventId, notification.UserId,
                async () => await _flaggedAccounts.FlaggedUserIds().CountAsync(id => id == notification.UserId, cancellationToken) == 1
                    && !await _db.Set<User>().AnyAsync(u => u.Id == notification.UserId && u.IsSuspended, cancellationToken),
                cancellationToken);

    private async Task HandleAsync(
        Guid eventId, Guid userId, Func<Task<bool>> isNewlyHidden, CancellationToken cancellationToken)
    {
        try
        {
            if (await _processed.ExistsAsync(eventId, ConsumerName, cancellationToken)) return;
            if (await isNewlyHidden())
                await _notices.AnnounceAsync(
                    userId, MarketplaceListingsHiddenReason.ACCOUNT_CONDITION, null, _clock.GetUtcNow().UtcDateTime,
                    cancellationToken);
            await _processed.MarkAsProcessedAsync(eventId, ConsumerName, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                "The hidden listings notice for event {EventId} could not be made: {ErrorType}.", eventId, ex.GetType().Name);
        }
    }
}
