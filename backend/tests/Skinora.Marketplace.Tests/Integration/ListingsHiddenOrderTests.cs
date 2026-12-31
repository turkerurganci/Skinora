using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Fraud.Domain.Entities;
using Skinora.Marketplace.Application.Accounts;
using Skinora.Marketplace.Application.Administration;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Shared.Steam;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T191 (7) — two things that hide a seller's listings, in every order (05 §12.12). Each
/// reason is told once while it lasts, whatever is behind it; when it has ended and starts
/// again, it is told again.
/// </summary>
public class ListingsHiddenOrderTests : SellerPanelTestBase
{
    private const string Flag = "flag";
    private const string Suspension = "suspension";
    private const string TradeLoss = "trade loss";
    private const string PrivateInventory = "private inventory";

    private const string VolumeReview = "seller review";

    private static readonly string[] All = [Flag, Suspension, TradeLoss, PrivateInventory, VolumeReview];

    /// <summary>What the outbox has not handed over yet.</summary>
    private readonly Queue<Func<HiddenByAccountConditionConsumer, Task>> _undelivered = new();
    private readonly Stack<Guid> _flags = new();

    [Fact]
    public async Task Each_Reason_Is_Told_Once_In_Every_Order()
    {
        await OnSaleAsync();
        // One sale over the limit of the volume rule.
        await SetAsync("marketplace.high_volume_order_count", "1");
        for (var i = 0; i < 2; i++) await SaveSaleAsync(TransactionStatus.COMPLETED);
        await ChangeAsync(db => db.Set<Transaction>().ExecuteUpdateAsync(s => s.SetProperty(t => t.PaymentReceivedAt, Now)));
        TradeProbe.Result = SteamAccountLimitedProbeResult.Limited;
        await using var services = Consumers();
        var wrong = new List<string>();

        foreach (var first in All)
            foreach (var second in All)
                // Only a flag can be there twice.
                if (first != second || first == Flag)
                    foreach (var isLate in new[] { false, true })
                        await CheckAsync(services, first, second, isLate, wrong);

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    private async Task CheckAsync(ServiceProvider services, string first, string second, bool isLate, List<string> wrong)
    {
        await ResetAsync();
        var expected = new List<MarketplaceListingsHiddenReason>();
        async Task ExpectAsync(string step)
        {
            var told = (await EventsAsync<MarketplaceListingsHiddenEvent>()).Select(e => e.Reason).Order().ToList();
            if (!told.SequenceEqual(expected.Order()))
                wrong.Add($"{first} + {second}, {(isLate ? "late" : "at once")}, {step}: [{string.Join(',', told)}] and not [{string.Join(',', expected.Order())}]");
        }

        await StartAsync(services, first);
        if (!isLate) await DeliverAllAsync(services);
        await StartAsync(services, second);
        await DeliverAllAsync(services);
        expected.AddRange(new[] { ReasonOf(first), ReasonOf(second) }.Distinct());
        await ExpectAsync("both");

        // The other one still hides them for the same reason, or for another.
        await EndAsync(second);
        await StartAsync(services, second);
        await DeliverAllAsync(services);
        if (ReasonOf(first) != ReasonOf(second)) expected.Add(ReasonOf(second));
        await ExpectAsync("second again");

        await EndAsync(second);
        await EndAsync(first);
        await StartAsync(services, second);
        await DeliverAllAsync(services);
        expected.Add(ReasonOf(second));
        await ExpectAsync("second again after both ended");
    }

    private static MarketplaceListingsHiddenReason ReasonOf(string cause) => cause switch
    {
        PrivateInventory => MarketplaceListingsHiddenReason.INVENTORY_PRIVATE,
        VolumeReview => MarketplaceListingsHiddenReason.SELLER_REVIEW,
        _ => MarketplaceListingsHiddenReason.ACCOUNT_CONDITION,
    };

    private async Task ResetAsync()
    {
        foreach (var cause in All) await EndAsync(cause);
        await ChangeAsync(async db =>
        {
            await db.Set<FraudFlag>().ExecuteDeleteAsync();
            await db.Set<OutboxMessage>().ExecuteDeleteAsync();
        });
        _flags.Clear();
    }

    private async Task DeliverAllAsync(ServiceProvider services)
    {
        while (_undelivered.TryDequeue(out var handle)) await DeliverAsync(services, handle);
    }

    private async Task StartAsync(ServiceProvider services, string cause)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var now = Clock.GetUtcNow().UtcDateTime;
        switch (cause)
        {
            case Flag:
                var flag = await FlagAsync(Seller.Id);
                _flags.Push(flag.Id);
                _undelivered.Enqueue(c => c.Handle(Flagged(flag.Id), default));
                break;
            case Suspension:
                await ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, now));
                _undelivered.Enqueue(c => c.Handle(Suspended(), default));
                break;
            case TradeLoss:
                // Never checked, so Steam is asked.
                await ChangeAccountAsync(a => a.TradeEligibilityCheckedAt = null);
                Assert.NotNull(await WithAsync<ISellerConditions, SellerBlocker?>(services, async conditions =>
                {
                    await using var scope = services.CreateAsyncScope();
                    var terms = await scope.ServiceProvider.GetRequiredService<IMarketplaceTermsProvider>().GetAsync(default);
                    return await conditions.CheckTradeAsync((await conditions.ReadAsync(Seller.Id, terms, default))!, default);
                }));
                break;
            case VolumeReview:
                // Two purchases one after the other; only the first opens the review.
                for (var i = 0; i < 2; i++) Assert.True(await AskVolumeRuleAsync(services, now));
                break;
            default:
                await RefreshAsync(services, Seller.Id, SellerInventory.Private(now));
                break;
        }
    }

    /// <summary>What "Buy" does with the rule: the lock, the question, the commit.</summary>
    private Task<bool> AskVolumeRuleAsync(ServiceProvider services, DateTime now) =>
        WithAsync<IServiceProvider, bool>(services, async scoped =>
        {
            var db = scoped.GetRequiredService<AppDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await scoped.GetRequiredService<IMarketplaceAccounts>().LockAsync([Seller.Id], default);
            var isStopped = await scoped.GetRequiredService<ISellerVolumeRule>().StopSellerOverLimitAsync(Seller.Id, now, default);
            await transaction.CommitAsync();
            return isStopped;
        });

    private async Task EndAsync(string cause)
    {
        switch (cause)
        {
            case Flag when _flags.TryPop(out var id):
                await ChangeAsync(db => db.Set<FraudFlag>().Where(f => f.Id == id).ExecuteUpdateAsync(s => s
                    .SetProperty(f => f.Status, ReviewStatus.REJECTED)
                    .SetProperty(f => f.ReviewedAt, Now).SetProperty(f => f.ReviewedByAdminId, Buyer.Id)));
                break;
            case Suspension:
                await ChangeSellerAsync(u => (u.IsSuspended, u.SuspendedAt) = (false, null));
                break;
            case TradeLoss:
                await ChangeAccountAsync(a => a.TradeEligibility = TradeEligibilitySnapshot.ELIGIBLE);
                break;
            case VolumeReview:
                await ChangeAccountAsync(a => a.ActiveSellerReviewId = null);
                await ChangeAsync(db => db.Set<MarketplaceReview>().ExecuteDeleteAsync());
                break;
            case PrivateInventory:
                await ChangeAccountAsync(a => (a.InventoryPrivateSince, a.InventoryPrivatePeriodId) = (null, null));
                break;
        }
    }
}
