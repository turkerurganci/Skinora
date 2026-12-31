using System.Diagnostics.CodeAnalysis;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Application.Settings;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Settlement;
using Skinora.Users.Domain.Entities;

namespace Skinora.Marketplace.Application.Listings;

/// <summary>
/// T191 (05 §12.8) — closes the listings whose time has run out, and tells each seller
/// once about the ones that are about to end (02 §24.2 "Ömür").
/// </summary>
/// <remarks>
/// <para>
/// The list does not wait for this job: a listing past its end is not on sale
/// (<see cref="IListingPublication"/>). A listing with an order is not touched; the order
/// decides when it ends (<see cref="ListingTransitions.ReturnFromOrderAsync"/>).
/// </para>
/// <para>
/// Running twice, also at the same moment, changes nothing: closing asks for the end again
/// in the same statement, and a notice belongs to the one that wrote the stamp. Stamp and
/// event are one transaction, so a run that dies sends either both or neither.
/// </para>
/// </remarks>
public sealed class MarketplaceListingLifetimeJob
{
    public const string RecurringJobId = "marketplace-listing-lifetime";
    public const string Cron = "0 * * * *";
    public const string ConcurrencyLockResource = "skinora:marketplace-listing-lifetime";

    public const string NoticeDaysKey = "marketplace.listing_expiry_notice_days";

    /// <summary>Rows chosen at a time.</summary>
    public const int BatchSize = 200;

    /// <summary>After this many errors in a row the run ends; the next one goes on.</summary>
    public const int MaxFailuresInARow = 5;

    private readonly AppDbContext _db;
    private readonly IMarketplaceAccounts _accounts;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly ListingTransitions _listings;
    private readonly IOutboxService _outbox;
    private readonly TimeProvider _clock;
    private readonly ILogger<MarketplaceListingLifetimeJob> _logger;

    public MarketplaceListingLifetimeJob(
        AppDbContext db,
        IMarketplaceAccounts accounts,
        IMarketplaceTermsProvider terms,
        ListingTransitions listings,
        IOutboxService outbox,
        TimeProvider clock,
        ILogger<MarketplaceListingLifetimeJob> logger)
    {
        _db = db;
        _accounts = accounts;
        _terms = terms;
        _listings = listings;
        _outbox = outbox;
        _clock = clock;
        _logger = logger;
    }

    // The next tick is the retry.
    [SkipWhenRunning(ConcurrencyLockResource)]
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Delete)]
    public void Execute() => ExecuteAsync().GetAwaiter().GetResult();

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        // Closing also goes on while the marketplace is closed: a listing's end does not
        // move with it. Nobody is told to extend what cannot be extended then; the
        // listings still get their notice when it opens again.
        await ExpireAsync(cancellationToken);
        if (await _terms.IsOpenAsync(cancellationToken))
            await NotifyAsync(cancellationToken);
    }

    private async Task ExpireAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await EachAsync(
            after => _db.Set<MarketplaceListing>()
                .Where(l => l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt <= now && l.Id > after)
                .OrderBy(l => l.Id).Select(l => l.Id),
            (id, token) => _listings.ExpireAsync(id, now, token),
            "closed", cancellationToken);
    }

    private async Task NotifyAsync(CancellationToken cancellationToken)
    {
        var days = await ReadNoticeDaysAsync(cancellationToken);
        var now = _clock.GetUtcNow().UtcDateTime;
        var until = now.AddDays(days);
        await EachAsync(
            after => _db.Set<MarketplaceListing>()
                .Where(l => l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt > now && l.ExpiresAt <= until
                    && l.ExpiryNoticeSentAt == null && l.SellerId > after)
                .Select(l => l.SellerId).Distinct().OrderBy(id => id),
            (id, token) => DeadlockRetry.RunAsync(
                ct => NotifySellerAsync(id, days, now, until, ct), token, _db.ChangeTracker.Clear),
            "announced", cancellationToken);
    }

    private async Task<bool> NotifySellerAsync(
        Guid sellerId, int days, DateTime now, DateTime until, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        await _accounts.LockAsync([sellerId], cancellationToken);
        // Only somebody who can still extend them; the filter leaves out a deleted account.
        if (!await _db.Set<User>().AnyAsync(
                u => u.Id == sellerId && !u.IsDeactivated && !u.IsSuspended, cancellationToken))
            return false;

        // Under the lock an extended listing is outside the window, and a second run finds
        // the stamp.
        var ending = _db.Set<MarketplaceListing>().Where(l => l.SellerId == sellerId
            && l.Status == MarketplaceListingStatus.ACTIVE && l.ExpiresAt > now && l.ExpiresAt <= until);
        var stamped = await ending.Where(l => l.ExpiryNoticeSentAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiryNoticeSentAt, now), cancellationToken);
        if (stamped == 0) return false;

        await _outbox.PublishAsync(
            new MarketplaceListingExpiringEvent(
                Guid.NewGuid(), sellerId, await ending.CountAsync(cancellationToken), days, now),
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Every id the query finds, in id order and in batches. One that fails is left for the
    /// next run and does not stop the others.
    /// </summary>
    private async Task EachAsync(
        Func<Guid, IQueryable<Guid>> query, Func<Guid, CancellationToken, Task<bool>> handle, string what,
        CancellationToken cancellationToken)
    {
        var (done, failures, last) = (0, 0, Guid.Empty);
        while (true)
        {
            var batch = await query(last).Take(BatchSize).ToListAsync(cancellationToken);
            foreach (var id in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (await handle(id, cancellationToken)) done++;
                    failures = 0;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _db.ChangeTracker.Clear();
                    // Only the type: a database message can repeat the item's number.
                    _logger.LogError(
                        "Marketplace listing lifetime: {Id} could not be {What}: {ErrorType}.", id, what, ex.GetType().Name);
                    if (++failures == MaxFailuresInARow) return;
                }
            }
            if (batch.Count < BatchSize) break;
            last = batch[^1];
        }
        if (done > 0) _logger.LogInformation("Marketplace listing lifetime: {Count} {What}.", done, what);
    }

    private async Task<int> ReadNoticeDaysAsync(CancellationToken cancellationToken)
    {
        var stored = await _db.Set<SystemSetting>().AsNoTracking()
            .Where(s => s.Key == NoticeDaysKey && s.IsConfigured)
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
        return MarketplaceSettings.ReadInt(stored, NoticeDaysKey);
    }
}

/// <summary>Registers the job at startup. A failure is logged, never fatal: P2P must start without it.</summary>
public sealed class MarketplaceListingLifetimeJobRegistrar : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MarketplaceListingLifetimeJobRegistrar> _logger;

    public MarketplaceListingLifetimeJobRegistrar(
        IServiceScopeFactory scopeFactory, ILogger<MarketplaceListingLifetimeJobRegistrar> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    [SuppressMessage("Design", "CA1031", Justification = "The host must start.")]
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IBackgroundJobScheduler>()
                .AddOrUpdateRecurring<MarketplaceListingLifetimeJob>(
                    MarketplaceListingLifetimeJob.RecurringJobId, job => job.Execute(), MarketplaceListingLifetimeJob.Cron);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The marketplace listing lifetime job could not be registered.");
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
