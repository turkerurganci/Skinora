using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Platform.Application.Audit;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Persistence;

namespace Skinora.Marketplace.Application.Administration;

/// <summary>T192 — what an admin decides about a listing or a seller (AD55, AD56, AD57, AD59; 03 §13.17).</summary>
/// <remarks>
/// <para>
/// Each decision is one transaction under the seller's account lock (05 §12.5): the
/// state, the audit row, and the event that tells the seller, are written together or not
/// at all. What the admin was looking at is asked again under the lock, so of two admins
/// only one writes; the other gets the decision in force, or a 409 when he wanted another.
/// </para>
/// <para>
/// It works while the marketplace is closed (04 §8.13): work in hand can be finished.
/// The seller is never told who decided, and reads the note only when a listing was
/// rejected or removed.
/// </para>
/// </remarks>
public interface IMarketplaceDecisions
{
    Task<AdminAnswer<ListingReviewDecisionDto>> ApproveListingAsync(
        MarketAdmin admin, Guid reviewId, ApproveListingReviewRequest? request, CancellationToken cancellationToken);

    Task<AdminAnswer<ListingReviewDecisionDto>> RejectListingAsync(
        MarketAdmin admin, Guid reviewId, StaffNoteRequest? request, CancellationToken cancellationToken);

    Task<AdminAnswer<SellerReviewDecisionDto>> DecideSellerAsync(
        MarketAdmin admin, Guid reviewId, DecideSellerReviewRequest? request, CancellationToken cancellationToken);

    Task<AdminAnswer<RemovedListingDto>> RemoveListingAsync(
        MarketAdmin admin, Guid listingId, StaffNoteRequest? request, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IMarketplaceDecisions"/>
public sealed class MarketplaceDecisions : IMarketplaceDecisions
{
    public const int MinNoteLength = 10;

    /// <summary>The columns' length (06 §3.32, §3.35).</summary>
    public const int MaxNoteLength = 500;

    private readonly AppDbContext _db;
    private readonly IMarketplaceAccounts _accounts;
    private readonly IMarketplaceTermsProvider _terms;
    private readonly ISellerVolumeRule _volume;
    private readonly ListingTransitions _listings;
    private readonly IAuditLogger _audit;
    private readonly IOutboxService _outbox;
    private readonly TimeProvider _clock;

    public MarketplaceDecisions(
        AppDbContext db,
        IMarketplaceAccounts accounts,
        IMarketplaceTermsProvider terms,
        ISellerVolumeRule volume,
        ListingTransitions listings,
        IAuditLogger audit,
        IOutboxService outbox,
        TimeProvider clock)
    {
        _db = db;
        _accounts = accounts;
        _terms = terms;
        _volume = volume;
        _listings = listings;
        _audit = audit;
        _outbox = outbox;
        _clock = clock;
    }

    public async Task<AdminAnswer<ListingReviewDecisionDto>> ApproveListingAsync(
        MarketAdmin admin, Guid reviewId, ApproveListingReviewRequest? request, CancellationToken cancellationToken)
    {
        if (!MarketPrice.TryParse(request?.ExpectedPrice, out var expectedPrice)
            || !TryReadNote(request!.Note, isRequired: false, out var note))
            return AdminAnswer<ListingReviewDecisionDto>.Refused(MarketAdminCodes.ValidationError);

        return await OrBusyAsync(async () =>
        {
            var lifetimeDays = (await _terms.GetAsync(cancellationToken)).ListingLifetimeDays;
            return await DecideListingAsync(
                admin, reviewId, MarketplaceReviewStatus.APPROVED, note, expectedPrice,
                (listingId, now) => _listings.ApproveReviewAsync(
                    listingId, admin.Id, note, now.AddDays(lifetimeDays), now, cancellationToken),
                cancellationToken);
        });
    }

    public async Task<AdminAnswer<ListingReviewDecisionDto>> RejectListingAsync(
        MarketAdmin admin, Guid reviewId, StaffNoteRequest? request, CancellationToken cancellationToken)
    {
        if (!TryReadNote(request?.Note, isRequired: true, out var note))
            return AdminAnswer<ListingReviewDecisionDto>.Refused(MarketAdminCodes.ValidationError);

        return await OrBusyAsync(() => DecideListingAsync(
            admin, reviewId, MarketplaceReviewStatus.REJECTED, note, expectedPrice: null,
            (listingId, now) => _listings.RejectReviewAsync(listingId, admin.Id, note!, now, cancellationToken),
            cancellationToken));
    }

    private async Task<AdminAnswer<ListingReviewDecisionDto>> DecideListingAsync(
        MarketAdmin admin, Guid reviewId, MarketplaceReviewStatus decision, string? note, decimal? expectedPrice,
        Func<Guid, DateTime, Task<bool>> write, CancellationToken cancellationToken)
    {
        var sellerId = await _db.Set<MarketplaceReview>()
            .Where(r => r.Id == reviewId && r.ListingId != null)
            .Select(r => (Guid?)r.SellerId).SingleOrDefaultAsync(cancellationToken);
        if (sellerId is not { } seller)
            return AdminAnswer<ListingReviewDecisionDto>.Refused(MarketAdminCodes.ReviewNotFound);

        return await RunLockedAsync(seller, async now =>
        {
            var (review, listing, itemName) = await ReadAsync();
            // ⚠ PARA — an approval is for the price the admin saw, also when it is repeated:
            // the seller may have asked for another one since.
            var reviewedPrice = review.PriceAtOpen ?? listing.Price;
            var askedPrice = review.Status == MarketplaceReviewStatus.PENDING ? listing.Price : reviewedPrice;
            if (expectedPrice is { } expected && (expected != reviewedPrice || expected != askedPrice))
                return AdminAnswer<ListingReviewDecisionDto>.Refused(
                    MarketAdminCodes.ReviewPriceChanged,
                    new { price = MarketPrice.Format(expected != reviewedPrice ? reviewedPrice : askedPrice) });
            if (review.Status == decision) return AdminAnswer<ListingReviewDecisionDto>.Of(Describe(review, listing));
            if (review.Status != MarketplaceReviewStatus.PENDING || !await write(listing.Id, now))
                return NotPending<ListingReviewDecisionDto>(review.Status);

            var before = listing;
            (review, listing, _) = await ReadAsync();
            var approved = decision == MarketplaceReviewStatus.APPROVED;
            await RecordAsync(
                admin, seller,
                approved ? AuditAction.MARKETPLACE_LISTING_APPROVED : AuditAction.MARKETPLACE_LISTING_REJECTED,
                nameof(MarketplaceReview), reviewId,
                new { status = MarketplaceReviewStatus.PENDING.ToString(), listingStatus = before.Status.ToString() },
                new
                {
                    status = review.Status.ToString(),
                    listingId = listing.Id,
                    listingStatus = listing.Status.ToString(),
                    activeOrderId = listing.ActiveOrderId,
                    price = listing.Price,
                    steamPrice = review.SteamPriceAtOpen,
                    reasons = EnumName.Of(review.Reasons),
                    note,
                },
                approved ? MarketplaceReviewOutcome.LISTING_APPROVED : MarketplaceReviewOutcome.LISTING_REJECTED,
                itemName, noteForSeller: approved ? null : note, now, cancellationToken);
            return AdminAnswer<ListingReviewDecisionDto>.Of(Describe(review, listing));
        }, cancellationToken);

        async Task<(MarketplaceReview Review, MarketplaceListing Listing, string ItemName)> ReadAsync()
        {
            var row = await (
                from review in _db.Set<MarketplaceReview>().AsNoTracking()
                join listing in _db.Set<MarketplaceListing>().AsNoTracking() on review.ListingId equals listing.Id
                join product in _db.Set<MarketplaceProduct>() on listing.ProductId equals product.Id
                where review.Id == reviewId
                select new { Review = review, Listing = listing, product.MarketHashName }).SingleAsync(cancellationToken);
            return (row.Review, row.Listing, row.MarketHashName);
        }
    }

    public async Task<AdminAnswer<SellerReviewDecisionDto>> DecideSellerAsync(
        MarketAdmin admin, Guid reviewId, DecideSellerReviewRequest? request, CancellationToken cancellationToken)
    {
        MarketplaceReviewStatus? decision = request?.Decision switch
        {
            "APPROVE" => MarketplaceReviewStatus.APPROVED,
            "REJECT" => MarketplaceReviewStatus.REJECTED,
            _ => null,
        };
        if (decision is not { } wanted
            || !TryReadNote(request!.Note, isRequired: wanted == MarketplaceReviewStatus.REJECTED, out var note))
            return AdminAnswer<SellerReviewDecisionDto>.Refused(MarketAdminCodes.ValidationError);

        return await OrBusyAsync(() => DecideSellerAsync(admin, reviewId, wanted, note, cancellationToken));
    }

    private async Task<AdminAnswer<SellerReviewDecisionDto>> DecideSellerAsync(
        MarketAdmin admin, Guid reviewId, MarketplaceReviewStatus wanted, string? note, CancellationToken cancellationToken)
    {
        var sellerId = await _db.Set<MarketplaceReview>()
            .Where(r => r.Id == reviewId && r.ListingId == null)
            .Select(r => (Guid?)r.SellerId).SingleOrDefaultAsync(cancellationToken);
        if (sellerId is not { } seller)
            return AdminAnswer<SellerReviewDecisionDto>.Refused(MarketAdminCodes.ReviewNotFound);

        return await RunLockedAsync(seller, async now =>
        {
            var review = await ReadAsync();
            if (review.Status == wanted) return AdminAnswer<SellerReviewDecisionDto>.Of(Describe(review));
            // A rejection can still become an approval; an approval is final (03 §13.17).
            if (review.Status != MarketplaceReviewStatus.PENDING
                && !(review.Status == MarketplaceReviewStatus.REJECTED && wanted == MarketplaceReviewStatus.APPROVED))
                return NotPending<SellerReviewDecisionDto>(review.Status);

            if (wanted == MarketplaceReviewStatus.APPROVED)
            {
                var exemptUntil = now.AddHours((await _volume.ReadLimitsAsync(cancellationToken)).PeriodHours);
                await _db.Set<MarketplaceAccount>()
                    .Where(a => a.UserId == seller && a.ActiveSellerReviewId == reviewId)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(a => a.ActiveSellerReviewId, (Guid?)null)
                        .SetProperty(a => a.VolumeRuleExemptUntil, exemptUntil)
                        .SetProperty(a => a.UpdatedAt, now), cancellationToken);
            }
            await _db.Set<MarketplaceReview>()
                .Where(r => r.Id == reviewId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, wanted)
                    .SetProperty(r => r.DecidedAt, now)
                    .SetProperty(r => r.DecidedByAdminId, admin.Id)
                    .SetProperty(r => r.DecisionNote, note)
                    .SetProperty(r => r.UpdatedAt, now), cancellationToken);
            await RecordAsync(
                admin, seller, AuditAction.MARKETPLACE_SELLER_REVIEW_DECIDED, nameof(MarketplaceReview), reviewId,
                new { status = review.Status.ToString(), note = review.DecisionNote },
                new
                {
                    status = wanted.ToString(),
                    volumeCount = review.VolumeCountAtOpen,
                    volumeAmount = review.VolumeAmountAtOpen,
                    note,
                },
                wanted == MarketplaceReviewStatus.APPROVED
                    ? MarketplaceReviewOutcome.SELLER_APPROVED
                    : MarketplaceReviewOutcome.SELLER_REJECTED,
                itemName: null, noteForSeller: null, now, cancellationToken);
            return AdminAnswer<SellerReviewDecisionDto>.Of(Describe(await ReadAsync()));
        }, cancellationToken);

        Task<MarketplaceReview> ReadAsync() =>
            _db.Set<MarketplaceReview>().AsNoTracking().SingleAsync(r => r.Id == reviewId, cancellationToken);
    }

    public async Task<AdminAnswer<RemovedListingDto>> RemoveListingAsync(
        MarketAdmin admin, Guid listingId, StaffNoteRequest? request, CancellationToken cancellationToken)
    {
        if (!TryReadNote(request?.Note, isRequired: true, out var note))
            return AdminAnswer<RemovedListingDto>.Refused(MarketAdminCodes.ValidationError);

        return await OrBusyAsync(() => RemoveListingAsync(admin, listingId, note!, cancellationToken));
    }

    private async Task<AdminAnswer<RemovedListingDto>> RemoveListingAsync(
        MarketAdmin admin, Guid listingId, string note, CancellationToken cancellationToken)
    {
        var sellerId = await _db.Set<MarketplaceListing>()
            .Where(l => l.Id == listingId).Select(l => (Guid?)l.SellerId).SingleOrDefaultAsync(cancellationToken);
        if (sellerId is not { } seller)
            return AdminAnswer<RemovedListingDto>.Refused(MarketAdminCodes.ListingNotFound);

        return await RunLockedAsync(seller, async now =>
        {
            var before = await ReadAsync();
            if (IsRemoved(before)) return Answer(before);
            if (!await _listings.RemoveByAdminAsync(listingId, admin.Id, note, now, cancellationToken))
                return AdminAnswer<RemovedListingDto>.Refused(MarketAdminCodes.ListingAlreadyClosed);

            var after = await ReadAsync();
            var itemName = await _db.Set<MarketplaceProduct>()
                .Where(p => p.Id == after.ProductId).Select(p => p.MarketHashName).SingleAsync(cancellationToken);
            await RecordAsync(
                admin, seller, AuditAction.MARKETPLACE_LISTING_REMOVED, nameof(MarketplaceListing), listingId,
                new { status = before.Status.ToString() },
                new
                {
                    status = after.Status.ToString(),
                    activeOrderId = after.ActiveOrderId,
                    price = after.Price,
                    note,
                },
                MarketplaceReviewOutcome.LISTING_REMOVED, itemName, noteForSeller: note, now, cancellationToken);
            return Answer(after);
        }, cancellationToken);

        Task<MarketplaceListing> ReadAsync() =>
            _db.Set<MarketplaceListing>().AsNoTracking().SingleAsync(l => l.Id == listingId, cancellationToken);

        static bool IsRemoved(MarketplaceListing listing) =>
            (listing.CloseReason ?? listing.PendingCloseReason) == MarketplaceListingCloseReason.ADMIN_REMOVED;

        static AdminAnswer<RemovedListingDto> Answer(MarketplaceListing listing) =>
            AdminAnswer<RemovedListingDto>.Of(new RemovedListingDto(listing.Status.ToString(), listing.ActiveOrderId));
    }

    // ---------------- shared steps ----------------

    /// <summary>
    /// A row held for longer than a query waits is "busy", before the lock as well as at it
    /// (07 §13.8). Any other database error stays an error.
    /// </summary>
    private static async Task<AdminAnswer<T>> OrBusyAsync<T>(Func<Task<AdminAnswer<T>>> run) where T : class
    {
        try
        {
            return await run();
        }
        catch (Exception ex) when (SellerEntry.IsTimeout(ex))
        {
            return Busy<T>();
        }
    }

    private static AdminAnswer<T> Busy<T>() where T : class =>
        AdminAnswer<T>.Refused(MarketAdminCodes.Busy, retryAfterSeconds: SellerEntry.BusyRetrySeconds);

    /// <summary>One decision, alone with the seller; written only when it is not refused.</summary>
    /// <param name="decide">Gets the time after the wait for the lock.</param>
    private async Task<AdminAnswer<T>> RunLockedAsync<T>(
        Guid sellerId, Func<DateTime, Task<AdminAnswer<T>>> decide, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await DeadlockRetry.RunAsync(async ct =>
            {
                _db.ChangeTracker.Clear();
                await using var transaction = await _db.Database.BeginTransactionAsync(ct);
                await _accounts.LockAsync([sellerId], ct);
                var answer = await decide(_clock.GetUtcNow().UtcDateTime);
                if (answer.Refusal is null) await transaction.CommitAsync(ct);
                return answer;
            }, cancellationToken);
        }
        catch (Exception ex) when (DeadlockRetry.IsDeadlockVictim(ex))
        {
            return Busy<T>();
        }
    }

    /// <summary>The audit row and the seller's event, in the transaction of the decision.</summary>
    /// <param name="noteForSeller">Only a note written for the seller: never the one of an approval or a seller review.</param>
    private async Task RecordAsync(
        MarketAdmin admin, Guid sellerId, AuditAction action, string entityType, Guid entityId,
        object oldValue, object newValue, MarketplaceReviewOutcome outcome, string? itemName, string? noteForSeller,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        await _audit.LogAsync(new AuditLogEntry(
            UserId: sellerId,
            ActorId: admin.Id,
            ActorType: ActorType.ADMIN,
            Action: action,
            EntityType: entityType,
            EntityId: entityId.ToString(),
            OldValue: JsonSerializer.Serialize(oldValue),
            NewValue: JsonSerializer.Serialize(newValue),
            IpAddress: admin.IpAddress), cancellationToken);
        await _outbox.PublishAsync(
            new MarketplaceReviewResolvedEvent(Guid.NewGuid(), sellerId, outcome, itemName, noteForSeller, nowUtc),
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Trimmed. A note that may be left out is null when it is blank.</summary>
    private static bool TryReadNote(string? text, bool isRequired, out string? note)
    {
        note = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        return note is null ? !isRequired : note.Length <= MaxNoteLength && (!isRequired || note.Length >= MinNoteLength);
    }

    private static AdminAnswer<T> NotPending<T>(MarketplaceReviewStatus status) where T : class =>
        AdminAnswer<T>.Refused(MarketAdminCodes.ReviewNotPending, new { status = status.ToString() });

    private static ListingReviewDecisionDto Describe(MarketplaceReview review, MarketplaceListing listing) => new(
        review.Id, review.Status.ToString(), review.DecidedAt, review.DecidedByAdminId, review.DecisionNote,
        listing.Id, listing.Status.ToString(), listing.ActiveOrderId);

    private static SellerReviewDecisionDto Describe(MarketplaceReview review) => new(
        review.Id, review.Status.ToString(), review.DecidedAt, review.DecidedByAdminId, review.DecisionNote);
}
