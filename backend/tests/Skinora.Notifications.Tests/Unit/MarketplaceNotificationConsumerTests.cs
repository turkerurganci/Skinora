using System.Globalization;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Notifications.Application.EventHandlers;
using Skinora.Notifications.Application.Inbox;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Notifications.Resources;
using Skinora.Notifications.Tests.TestSupport;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Interfaces;
using Skinora.Shared.Notifications;
using Sample = Skinora.Notifications.Tests.TestSupport.MarketplaceEventSamples.Sample;

namespace Skinora.Notifications.Tests.Unit;

/// <summary>
/// T183 — the marketplace consumers without a database: who gets what, the
/// buyer-facing filtering of 07 §13.7, and the rendered text in four languages.
/// </summary>
public class MarketplaceNotificationConsumerTests
{
    private static readonly Guid SellerId = Guid.NewGuid();
    private static readonly Guid BuyerId = Guid.NewGuid();
    private static readonly Guid Admin1 = Guid.NewGuid();
    private static readonly Guid Admin2 = Guid.NewGuid();
    private static readonly string[] Locales = ["en", "tr", "es", "zh"];

    private static IReadOnlyList<Sample> Samples() => MarketplaceEventSamples.All(SellerId, BuyerId);

    public static TheoryData<string> SampleNames()
    {
        var data = new TheoryData<string>();
        foreach (var sample in Samples()) data.Add(sample.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(SampleNames))]
    [Trait("Category", "Unit")]
    public async Task EachEvent_ReachesExactlyItsRecipients_WithItsType(string name)
    {
        var sample = Samples().Single(s => s.Name == name);
        var harness = new Harness();

        await harness.PublishAsync(sample.Event);

        var expected = new List<(Guid, NotificationType)>();
        if (sample.UserType is { } userType)
            expected.Add((sample.ToBuyer ? BuyerId : SellerId, userType));
        if (sample.AdminType is { } adminType)
            expected.AddRange([(Admin1, adminType), (Admin2, adminType)]);

        Assert.Equal(expected.Order(), harness.Requests.Select(r => (r.UserId, r.Type)).Order());
        Assert.All(harness.Requests, r => Assert.Null(r.TransactionId));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Samples_CoverEveryMarketplaceEventAndType()
    {
        var events = typeof(MarketplaceOrderCreatedEvent).Assembly.GetTypes()
            .Where(t => typeof(IDomainEvent).IsAssignableFrom(t) && t.Name.StartsWith("Marketplace", StringComparison.Ordinal))
            .ToHashSet();
        Assert.Equal(10, events.Count);
        Assert.Equal(events, Samples().Select(s => s.Event.GetType()).ToHashSet());

        var types = Enum.GetValues<NotificationType>().Where(t => t.ToString().Contains("MARKET_", StringComparison.Ordinal)).ToHashSet();
        Assert.Equal(15, types.Count);
        Assert.Equal(types, Samples().SelectMany(s => new[] { s.UserType, s.AdminType }).OfType<NotificationType>().ToHashSet());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task EveryPhraseKey_ExistsInFourLanguages_WithNoOrphans()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sample in Samples())
        {
            var harness = new Harness();
            await harness.PublishAsync(sample.Event);
            used.UnionWith(harness.Requests.SelectMany(r => r.Phrases.Values).SelectMany(p => p).Select(p => p.Key));
        }

        foreach (var locale in new[] { "", "tr", "es", "zh" })
            Assert.Equal(used.Order(StringComparer.Ordinal), PhraseKeys(locale).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("tr")]
    [InlineData("es")]
    [InlineData("zh")]
    [Trait("Category", "Unit")]
    public void MissingPhrase_IsLeftOut_AndItsKeyNeverReachesTheText(string locale)
    {
        const string missingKey = "OrderClosed_InternalReasonWithoutText";
        var known = new NotificationPhrase("OrderClosed_SellerRejected");

        var alone = ResolvePhrases(locale, known);
        var withMissing = ResolvePhrases(locale, new NotificationPhrase(missingKey), known);

        Assert.NotEmpty(alone);
        Assert.Equal(alone, withMissing);
        Assert.Empty(ResolvePhrases(locale, new NotificationPhrase(missingKey)));
    }

    [Theory]
    [InlineData("en", " ")]
    [InlineData("tr", " ")]
    [InlineData("es", " ")]
    [InlineData("zh", "")]
    [Trait("Category", "Unit")]
    public void Sentences_AreJoined_WithoutASpaceOnlyInChinese(string locale, string separator)
    {
        var first = new NotificationPhrase("OrderClosed_SellerRejected");
        var second = new NotificationPhrase("OrderClosed_SellerNoResponse");

        var joined = ResolvePhrases(locale, first, second);

        Assert.Equal(ResolvePhrases(locale, first) + separator + ResolvePhrases(locale, second), joined);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task RenderedText_HasNoOpenPlaceholder_AndFitsTheColumns_InFourLanguages()
    {
        // The longest values the order and review tables can hold (06 §9.3).
        // 06 §3.13: Title 256, Body 2000. A longer text would fail the whole
        // outbox batch's save, not only this notification.
        var samples = Samples().Concat(MarketplaceEventSamples.All(SellerId, BuyerId, new string('W', 200), new string('n', 500)));

        foreach (var sample in samples)
        {
            var harness = new Harness();
            await harness.PublishAsync(sample.Event);
            foreach (var request in harness.Requests)
            {
                foreach (var locale in Locales)
                {
                    var rendered = Render(request, locale);
                    var context = $"{sample.Name}/{locale}: {rendered.Title} — {rendered.Body}";
                    Assert.False(string.IsNullOrWhiteSpace(rendered.Title), context);
                    Assert.False(string.IsNullOrWhiteSpace(rendered.Body), context);
                    Assert.False(rendered.Title.Contains('{') || rendered.Body.Contains('{'), context);
                    Assert.True(rendered.Title.Length <= 256 && rendered.Body.Length <= 2000, context);
                    // Codes are for the consumer, not for the reader.
                    Assert.False(rendered.Body.Contains('_'), context);
                    foreach (var marker in MarketplaceEventSamples.Forbidden)
                        Assert.False(rendered.Title.Contains(marker) || rendered.Body.Contains(marker), context);
                }
            }
        }
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_NO_RESPONSE, "Satıcı süresinde cevap vermedi. Aynı eşya için sıradaki teklif: 41.50 USDT.")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_REJECTED, "Satıcı siparişi reddetti. Aynı eşya için sıradaki teklif: 41.50 USDT.")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_SIDE_BLOCK, "Satıcı bu satışı tamamlayamıyor. Aynı eşya için sıradaki teklif: 41.50 USDT.")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_INVENTORY_PRIVATE, "Satıcı bu satışı tamamlayamıyor. Aynı eşya için sıradaki teklif: 41.50 USDT.")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED, "Satıcı şu an satış yapamıyor. Aynı eşya için sıradaki teklif: 41.50 USDT.")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_SALES_BAN, "Satıcı şu an satış yapamıyor. Aynı eşya için sıradaki teklif: 41.50 USDT.")]
    [InlineData(MarketplaceOrderCloseReason.SELLER_UNDER_REVIEW, "Satıcı şu an satış yapamıyor. Aynı eşya için sıradaki teklif: 41.50 USDT.")]
    [InlineData(MarketplaceOrderCloseReason.STEAM_UNAVAILABLE, "Steam cevap vermediği için eşya denetlenemedi. Aynı eşya için sıradaki teklif: 41.50 USDT.")]
    [InlineData(MarketplaceOrderCloseReason.BUYER_SIDE_BLOCK, "Steam hesabın takas koşullarını sağlamıyor.")]
    [InlineData(MarketplaceOrderCloseReason.MARKETPLACE_CLOSED, "Pazar yeri geçici olarak kapatıldı.")]
    [InlineData(MarketplaceOrderCloseReason.ADMIN_CANCELLED, "Siparişi ekibimiz iptal etti. Ekibimizin notu: \"Fiyat <çok> yüksek & hatalı\".")]
    public async Task OrderClosed_BuyerReadsTheFilteredReason(MarketplaceOrderCloseReason reason, string expected)
    {
        var body = await ClosedBodyAsync($"closed-{reason}");

        Assert.Equal($"{MarketplaceEventSamples.ItemName}: {expected}", body);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task OrderClosed_AccountRestricted_DependsOnWhoIsRestricted()
    {
        var unavailable = await ClosedBodyAsync($"closed-{MarketplaceOrderCloseReason.SELLER_LIMIT_REACHED}");
        var own = $"{MarketplaceEventSamples.ItemName}: Hesabının durumu nedeniyle sipariş sürdürülemedi. Destek ekibine başvurabilirsin.";

        Assert.Equal(unavailable, await ClosedBodyAsync("closed-ACCOUNT_RESTRICTED-SELLER"));
        Assert.Equal(unavailable, await ClosedBodyAsync("closed-ACCOUNT_RESTRICTED-unset"));
        Assert.Equal(own, await ClosedBodyAsync("closed-ACCOUNT_RESTRICTED-BUYER"));
        Assert.Equal(own, await ClosedBodyAsync("closed-ACCOUNT_RESTRICTED-BOTH"));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task OrderClosed_WithoutNextOffer_SaysNothingAboutIt()
    {
        var harness = new Harness();
        await harness.PublishAsync(new MarketplaceOrderClosedEvent(
            Guid.NewGuid(), Guid.NewGuid(), BuyerId, "Item", MarketplaceOrderCloseReason.SELLER_REJECTED,
            null, null, null, null, DateTime.UtcNow));

        Assert.Equal("Item: Satıcı siparişi reddetti.", Render(harness.Requests.Single(), "tr").Body);
        Assert.Equal("Item：卖家拒绝了订单。", Render(harness.Requests.Single(), "zh").Body);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void EventsBeforeApproval_CannotCarryTheCounterparty()
    {
        // The seller's events do not name the buyer, the buyer's do not name the
        // seller. This is the contract the later tasks publish against.
        Assert.DoesNotContain(PropertyNames<MarketplaceOrderCreatedEvent>(), n => n.Contains("Buyer"));
        Assert.DoesNotContain(PropertyNames<MarketplaceOrderApprovalReminderEvent>(), n => n.Contains("Buyer"));
        Assert.DoesNotContain(PropertyNames<MarketplaceOrderClosedEvent>(), n => n.Contains("Seller"));

        static IEnumerable<string> PropertyNames<T>() => typeof(T).GetProperties().Select(p => p.Name);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ListingsHiddenReason_HasNoNetworkOrOwnActionValue()
    {
        // 02 §24.7 — a network reason cannot even be expressed. A new value here
        // is a decision: is the seller told about it?
        Assert.Equal(
            ["NO_RESPONSE", "INVENTORY_PRIVATE", "SALES_BAN", "SELLER_REVIEW", "ACCOUNT_CONDITION"],
            Enum.GetNames<MarketplaceListingsHiddenReason>());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ListingInReview_DormantAccount_DoesNotExplainTheRule()
    {
        var harness = new Harness();
        await harness.PublishAsync(Samples().Single(s => s.Name == "review-opened-dormant").Event);

        var seller = harness.Requests.Single(r => r.UserId == SellerId);
        Assert.Equal(
            $"{MarketplaceEventSamples.ItemName}: Ekibimiz bakacak, sonucu sana bildireceğiz.",
            Render(seller, "tr").Body);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task CapacityAlert_IsAMoneyAlarm_AndCarriesReasonWaitAndTransaction()
    {
        var harness = new Harness();
        await harness.PublishAsync(Samples().Single(s => s.Name == "capacity-wait-SHARE_FULL").Event);

        Assert.Equal(["notifications.market-capacity-alert-admin"], harness.MoneyAlarms);
        var rendered = Render(harness.Requests[0], "tr");
        Assert.Equal("Kapasite alarmı: ETHEREUM", rendered.Title);
        Assert.Equal(
            "Bir satıcı ödemesi çok uzun süredir bekliyor. Neden: pazar yerinin günlük payı dolu. "
            + $"İşlem: {MarketplaceEventSamples.TransactionId:D}.",
            rendered.Body);
    }

    public static TheoryData<NotificationType, string, bool> Targets() => new()
    {
        { NotificationType.MARKET_ORDER_RECEIVED, "market-order", true },
        { NotificationType.MARKET_ORDER_APPROVAL_REMINDER, "market-order", true },
        { NotificationType.MARKET_ORDER_APPROVED, "market-order", true },
        { NotificationType.MARKET_ORDER_CLOSED, "market-order", true },
        { NotificationType.MARKET_PAYOUT_QUEUED, "market-order", true },
        { NotificationType.MARKET_LISTING_EXPIRING, "market-listing", false },
        { NotificationType.MARKET_LISTING_IN_REVIEW, "market-listing", false },
        { NotificationType.MARKET_LISTING_APPROVED, "market-listing", false },
        { NotificationType.MARKET_LISTING_REJECTED, "market-listing", false },
        { NotificationType.MARKET_LISTING_REMOVED, "market-listing", false },
        { NotificationType.MARKET_LISTINGS_HIDDEN, "market-selling", false },
        { NotificationType.MARKET_SELLER_REVIEW_APPROVED, "market-selling", false },
        { NotificationType.MARKET_SELLER_REVIEW_REJECTED, "market-selling", false },
        { NotificationType.ADMIN_MARKET_REVIEW_PENDING, "market-admin", false },
        { NotificationType.ADMIN_MARKET_CAPACITY_ALERT, "market-admin", false },
    };

    [Theory]
    [MemberData(nameof(Targets))]
    [Trait("Category", "Unit")]
    public void Target_FollowsTheType(NotificationType type, string targetType, bool carriesOrderId)
    {
        var orderId = Guid.NewGuid();

        var target = NotificationTargetMapper.Resolve(type, Guid.NewGuid(), Guid.NewGuid(), orderId);

        Assert.Equal((targetType, carriesOrderId ? orderId : (Guid?)null), target);
        if (carriesOrderId)
            Assert.Equal((null, null), NotificationTargetMapper.Resolve(type, null));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ConsumedTwice_DispatchesOnce()
    {
        foreach (var sample in Samples())
        {
            var harness = new Harness();
            await harness.PublishAsync(sample.Event);
            var first = harness.Requests.Count;
            await harness.PublishAsync(sample.Event);

            Assert.Equal(first, harness.Requests.Count);
        }
    }

    private static async Task<string> ClosedBodyAsync(string sampleName)
    {
        var harness = new Harness();
        await harness.PublishAsync(Samples().Single(s => s.Name == sampleName).Event);
        return Render(harness.Requests.Single(), "tr").Body;
    }

    private static RenderedNotificationTemplate Render(NotificationRequest request, string locale)
    {
        using var provider = Localization();
        var phrases = new ResxNotificationPhraseResolver(
            provider.GetRequiredService<IStringLocalizer<MarketplaceNotificationPhrases>>(),
            NullLogger<ResxNotificationPhraseResolver>.Instance);
        var templates = new ResxNotificationTemplateResolver(
            provider.GetRequiredService<IStringLocalizer<NotificationTemplates>>(),
            NullLogger<ResxNotificationTemplateResolver>.Instance);

        var parameters = new Dictionary<string, string>(request.Parameters, StringComparer.Ordinal);
        foreach (var (placeholder, list) in request.Phrases)
            parameters[placeholder] = phrases.Resolve(list, locale);
        return templates.Resolve(request.Type, locale, parameters);
    }

    private static string ResolvePhrases(string locale, params NotificationPhrase[] phrases)
    {
        using var provider = Localization();
        return new ResxNotificationPhraseResolver(
            provider.GetRequiredService<IStringLocalizer<MarketplaceNotificationPhrases>>(),
            NullLogger<ResxNotificationPhraseResolver>.Instance).Resolve(phrases, locale);
    }

    private static IEnumerable<string> PhraseKeys(string locale)
    {
        using var provider = Localization();
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
        try
        {
            return provider.GetRequiredService<IStringLocalizer<MarketplaceNotificationPhrases>>()
                .GetAllStrings(includeParentCultures: false).Select(s => s.Name).ToList();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static ServiceProvider Localization()
    {
        var services = new ServiceCollection();
        services.AddLocalization();
        services.AddLogging();
        return services.BuildServiceProvider();
    }

    /// <summary>Every real marketplace consumer, found and wired the way MediatR finds them.</summary>
    private sealed class Harness : IAdminRecipientResolver, IAdminMoneyAlarmObserver
    {
        private readonly RecordingNotificationDispatcher _dispatcher = new();
        private readonly ServiceProvider _provider;

        public Harness()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<INotificationDispatcher>(_dispatcher);
            services.AddSingleton<Shared.Outbox.IProcessedEventStore, InMemoryProcessedEventStore>();
            services.AddSingleton<IAdminRecipientResolver>(this);
            services.AddSingleton<IAdminMoneyAlarmObserver>(this);
            services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(NotificationConsumerBase<>).Assembly));
            _provider = services.BuildServiceProvider();
        }

        public List<NotificationRequest> Requests => _dispatcher.Requests;
        public List<string> MoneyAlarms { get; } = [];

        public Task PublishAsync(IDomainEvent domainEvent) =>
            _provider.GetRequiredService<IPublisher>().Publish((object)domainEvent);

        public Task<IReadOnlyList<Guid>> GetAdminUserIdsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([Admin1, Admin2]);

        public void Raised(string kind) => MoneyAlarms.Add(kind);
    }
}
