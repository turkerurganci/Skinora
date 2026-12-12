using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Notifications.Application.EventHandlers;
using Skinora.Notifications.Application.Notifications;
using Skinora.Notifications.Application.Templates;
using Skinora.Notifications.Resources;
using Skinora.Notifications.Tests.TestSupport;
using Skinora.Shared.Domain;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;

namespace Skinora.Notifications.Tests.Unit;

/// <summary>
/// T172i doğrulama tur 3 S4-1 — "84.90 USDT aldık ama beklenen 104.90 USDT
/// idi…" did not say which transaction it was about; a buyer with several open
/// transactions could not tell. Each consumer whose event does not carry the
/// item name now asks <see cref="ITransactionItemNameSource"/> for it (keyed by
/// the event's transaction) and passes it as <c>ItemName</c>, and the rendered
/// body shows it in all four locales. Dropping the parameter from a consumer or
/// the placeholder from a template fails here.
/// </summary>
[Trait("Category", "Unit")]
public class TransactionNotificationItemNameTests
{
    private const string Item = "Glock-18 | Fade";

    public static TheoryData<string> Locales() => ["en", "tr", "es", "zh"];

    [Theory]
    [MemberData(nameof(Locales))]
    public async Task Insufficient_Payment_Names_The_Item(string locale)
    {
        var txId = Guid.NewGuid();
        var (requests, source) = await HandleAsync(
            (d, s, i) => new BuyerPaymentInsufficientNotificationConsumer(
                d, s, i, NullLogger<BuyerPaymentInsufficientNotificationConsumer>.Instance),
            new BuyerPaymentInsufficientEvent(
                EventId: Guid.NewGuid(), TransactionId: txId, BuyerId: Guid.NewGuid(),
                RefundTransactionId: Guid.NewGuid(), ExpectedAmount: 104.90m, ReceivedAmount: 84.90m,
                Stablecoin: StablecoinType.USDT, SourceAddress: "TSource", TxHash: "0xu",
                OccurredAt: DateTime.UtcNow, RefundAddress: "TRefund",
                RefundAmount: 83.80m, GasFee: 1.10m));

        AssertNamesTheItem(requests, source, txId, locale);
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public async Task Wrong_Token_Refund_Names_The_Item(string locale)
    {
        var txId = Guid.NewGuid();
        var (requests, source) = await HandleAsync(
            (d, s, i) => new WrongTokenRefundRequestedNotificationConsumer(
                d, s, i, NullLogger<WrongTokenRefundRequestedNotificationConsumer>.Instance),
            new WrongTokenRefundRequestedEvent(
                EventId: Guid.NewGuid(), TransactionId: txId, BuyerId: Guid.NewGuid(),
                RefundTransactionId: Guid.NewGuid(), ExpectedStablecoin: StablecoinType.USDT,
                ActualStablecoin: StablecoinType.USDC, ActualContractAddress: "TUsdc",
                ReceivedAmount: 50m, SourceAddress: "TSource", TxHash: "0xw",
                OccurredAt: DateTime.UtcNow, RefundAddress: "TRefund",
                RefundAmount: 48m, GasFee: 2m));

        AssertNamesTheItem(requests, source, txId, locale);
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public async Task Overpayment_Refund_Names_The_Item(string locale)
    {
        var txId = Guid.NewGuid();
        var (requests, source) = await HandleAsync(
            (d, s, i) => new BuyerPaymentExcessRefundedNotificationConsumer(
                d, s, i, NullLogger<BuyerPaymentExcessRefundedNotificationConsumer>.Instance),
            new BuyerPaymentExcessRefundedEvent(
                EventId: Guid.NewGuid(), TransactionId: txId, BuyerId: Guid.NewGuid(),
                RefundTransactionId: Guid.NewGuid(), ExpectedAmount: 100m, ReceivedAmount: 110m,
                ExcessAmount: 10m, Stablecoin: StablecoinType.USDT, SourceAddress: "TSource",
                TxHash: "0xo", IsMultiPayment: false, OccurredAt: DateTime.UtcNow,
                RefundAddress: "TRefund", RefundAmount: 9.95m, GasFee: 0.05m));

        AssertNamesTheItem(requests, source, txId, locale);
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public async Task Late_Payment_Refund_Names_The_Item(string locale)
    {
        var txId = Guid.NewGuid();
        var (requests, source) = await HandleAsync(
            (d, s, i) => new LatePaymentRefundRequestedNotificationConsumer(
                d, s, i, NullLogger<LatePaymentRefundRequestedNotificationConsumer>.Instance),
            new LatePaymentRefundRequestedEvent(
                EventId: Guid.NewGuid(), TransactionId: txId, BuyerId: Guid.NewGuid(),
                RefundTransactionId: Guid.NewGuid(), ReceivedAmount: 100m,
                Stablecoin: StablecoinType.USDT, SourceAddress: "TSource", TxHash: "0xl",
                MonitorState: MonitoringStatus.POST_CANCEL_24H, OccurredAt: DateTime.UtcNow,
                RefundAddress: "TRefund", RefundAmount: 98m, GasFee: 2m));

        AssertNamesTheItem(requests, source, txId, locale);
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public async Task Payout_Issue_Resolved_Names_The_Item(string locale)
    {
        var txId = Guid.NewGuid();
        var (requests, source) = await HandleAsync(
            (d, s, i) => new PayoutIssueResolvedNotificationConsumer(
                d, s, i, NullLogger<PayoutIssueResolvedNotificationConsumer>.Instance),
            new SellerPayoutIssueResolvedEvent(
                EventId: Guid.NewGuid(), IssueId: Guid.NewGuid(), TransactionId: txId,
                SellerId: Guid.NewGuid(), PayoutTxHash: "0xpayout", ResolvedByAdminId: null,
                OccurredAt: DateTime.UtcNow));

        AssertNamesTheItem(requests, source, txId, locale);
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public async Task Dispute_Auto_Resolved_Names_The_Item(string locale)
    {
        var txId = Guid.NewGuid();
        var (requests, source) = await HandleAsync(
            (d, s, i) => new DisputeAutoResolvedNotificationConsumer(
                d, s, i, NullLogger<DisputeAutoResolvedNotificationConsumer>.Instance),
            new DisputeAutoResolvedEvent(
                EventId: Guid.NewGuid(), DisputeId: Guid.NewGuid(), TransactionId: txId,
                Type: DisputeType.PAYMENT, BuyerId: Guid.NewGuid(),
                Outcome: "Ödemeniz doğrulandı", OccurredAt: DateTime.UtcNow));

        AssertNamesTheItem(requests, source, txId, locale);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task Dispute_Escalated_Names_The_Item_For_Every_Recipient(bool autoEscalated, int recipients)
    {
        var txId = Guid.NewGuid();
        var (requests, source) = await HandleAsync(
            (d, s, i) => new DisputeEscalatedNotificationConsumer(
                d, s, i, NullLogger<DisputeEscalatedNotificationConsumer>.Instance),
            new DisputeEscalatedEvent(
                EventId: Guid.NewGuid(), DisputeId: Guid.NewGuid(), TransactionId: txId,
                Type: DisputeType.WRONG_ITEM, SellerId: Guid.NewGuid(), BuyerId: Guid.NewGuid(),
                AutoEscalated: autoEscalated, Detail: null, OccurredAt: DateTime.UtcNow));

        Assert.Equal(recipients, requests.Count);
        AssertNamesTheItem(requests, source, txId, "tr");
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public async Task Dispute_Resolved_Names_The_Item_For_Both_Parties(string locale)
    {
        var txId = Guid.NewGuid();
        var (requests, source) = await HandleAsync(
            (d, s, i) => new DisputeResolvedNotificationConsumer(
                d, s, i, NullLogger<DisputeResolvedNotificationConsumer>.Instance),
            new DisputeResolvedEvent(
                EventId: Guid.NewGuid(), DisputeId: Guid.NewGuid(), TransactionId: txId,
                Type: DisputeType.PAYMENT, SellerId: Guid.NewGuid(), BuyerId: Guid.NewGuid(),
                Outcome: DisputeResolutionOutcome.BUYER_FAVOR, BuyerRefunded: true,
                OccurredAt: DateTime.UtcNow));

        Assert.Equal(2, requests.Count);
        AssertNamesTheItem(requests, source, txId, locale);
    }

    [Theory]
    [MemberData(nameof(Locales))]
    public void Timeout_Warning_Body_Names_The_Item(string locale)
    {
        // TimeoutWarningEvent already carried ItemName; only the template
        // ignored it.
        var rendered = Render(NotificationType.TIMEOUT_WARNING, locale, new Dictionary<string, string>
        {
            ["ItemName"] = Item,
            ["RemainingMinutes"] = "15",
        });

        Assert.Contains(Item, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("{", rendered, StringComparison.Ordinal);
    }

    private static async Task<(IReadOnlyList<NotificationRequest> Requests, FixedTransactionItemNameSource Source)>
        HandleAsync<TEvent>(
            Func<INotificationDispatcher, InMemoryProcessedEventStore, ITransactionItemNameSource, NotificationConsumerBase<TEvent>> create,
            TEvent domainEvent)
        where TEvent : IDomainEvent
    {
        var dispatcher = new RecordingNotificationDispatcher();
        var source = new FixedTransactionItemNameSource(Item);
        var consumer = create(dispatcher, new InMemoryProcessedEventStore(), source);

        await consumer.Handle(domainEvent, CancellationToken.None);
        return (dispatcher.Requests.ToList(), source);
    }

    private static void AssertNamesTheItem(
        IReadOnlyList<NotificationRequest> requests,
        FixedTransactionItemNameSource source,
        Guid transactionId,
        string locale)
    {
        Assert.NotEmpty(requests);
        // The name is looked up for this event's transaction, not some other.
        Assert.All(source.RequestedTransactionIds, id => Assert.Equal(transactionId, id));
        Assert.NotEmpty(source.RequestedTransactionIds);

        foreach (var request in requests)
        {
            Assert.Equal(Item, request.Parameters["ItemName"]);

            var rendered = Render(request.Type, locale, request.Parameters);
            Assert.Contains(Item, rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("{", rendered, StringComparison.Ordinal);
        }
    }

    private static string Render(
        NotificationType type, string locale, IReadOnlyDictionary<string, string> parameters)
    {
        var services = new ServiceCollection();
        services.AddLocalization();
        services.AddLogging();
        using var provider = services.BuildServiceProvider();
        var resolver = new ResxNotificationTemplateResolver(
            provider.GetRequiredService<IStringLocalizer<NotificationTemplates>>(),
            NullLogger<ResxNotificationTemplateResolver>.Instance);

        return resolver.Resolve(type, locale, parameters).Body;
    }
}
