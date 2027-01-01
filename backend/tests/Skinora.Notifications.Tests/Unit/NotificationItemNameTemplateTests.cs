using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Notifications.Application.Templates;
using Skinora.Notifications.Resources;
using Skinora.Shared.Enums;

namespace Skinora.Notifications.Tests.Unit;

/// <summary>
/// T172i doğrulama tur 2 S4-2 — a user with several open transactions tells
/// inbox rows apart by the item. These bodies used to say only "your
/// transaction" (or a raw GUID); each now renders the item name in all four
/// locales, and none renders the transaction id or an unfilled placeholder.
/// The producers' <c>ItemName</c> parameter is asserted in
/// <c>Integration/HappyPathNotificationConsumerTests</c>.
/// </summary>
[Trait("Category", "Unit")]
public class NotificationItemNameTemplateTests
{
    private const string Item = "AK-47 | Redline";
    private const string TxId = "0f8fad5b-d9cb-469f-a165-70867728950e";

    public static TheoryData<NotificationType, string> Cases()
    {
        var data = new TheoryData<NotificationType, string>();
        NotificationType[] types =
        [
            NotificationType.BUYER_ACCEPTED,
            NotificationType.PAYMENT_WINDOW_OPEN,
            NotificationType.PAYMENT_RECEIVED,
            NotificationType.PAYMENT_REFUNDED,
            NotificationType.FLAG_RESOLVED,
            // T172i doğrulama tur 3 S4-1 — the rest of the user-facing
            // transaction notifications.
            NotificationType.DELIVERY_EXPECTED,
            NotificationType.SELLER_PAYMENT_SENT,
            NotificationType.TIMEOUT_WARNING,
            NotificationType.LATE_PAYMENT_REFUNDED,
            NotificationType.DISPUTE_RESULT,
            NotificationType.INSUFFICIENT_PAYMENT,
            NotificationType.OVERPAYMENT_REFUNDED,
            NotificationType.WRONG_TOKEN_REFUND,
            NotificationType.PAYOUT_ISSUE_RESOLVED,
        ];
        foreach (var type in types)
        {
            foreach (var locale in new[] { "en", "tr", "es", "zh" })
            {
                data.Add(type, locale);
            }
        }

        return data;
    }

    /// <summary>
    /// T229 — the notice is sent when the refund row is opened, before any money
    /// moved: the title must say what the body says ("is being refunded"), not
    /// that the refund is done.
    /// </summary>
    [Theory]
    [InlineData("en", "is being refunded")]
    [InlineData("tr", "iade ediliyor")]
    [InlineData("es", "se está reembolsando")]
    [InlineData("zh", "正在退")]
    public void Payment_Refund_Title_And_Body_Both_Say_The_Refund_Is_On_Its_Way(string locale, string onItsWay)
    {
        var rendered = Resolver().Resolve(NotificationType.PAYMENT_REFUNDED, locale, new Dictionary<string, string>
        {
            ["ItemName"] = Item,
            ["RefundAddress"] = "TRefundAddr000000000000000000000000",
        });

        Assert.Contains(onItsWay, rendered.Title, StringComparison.Ordinal);
        Assert.Contains(onItsWay, rendered.Body, StringComparison.Ordinal);
    }

    private static ResxNotificationTemplateResolver Resolver()
    {
        var services = new ServiceCollection();
        services.AddLocalization();
        services.AddLogging();
        return new ResxNotificationTemplateResolver(
            services.BuildServiceProvider().GetRequiredService<IStringLocalizer<NotificationTemplates>>(),
            NullLogger<ResxNotificationTemplateResolver>.Instance);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Body_Names_The_Item_Not_The_Transaction_Id(NotificationType type, string locale)
    {
        var resolver = Resolver();

        // The union of what the producers pass (TransactionId included, as
        // PAYMENT_REFUNDED and FLAG_RESOLVED still carry it).
        var rendered = resolver.Resolve(type, locale, new Dictionary<string, string>
        {
            ["ItemName"] = Item,
            ["TransactionId"] = TxId,
            ["BuyerName"] = "BuyerTester",
            ["Amount"] = "102.00",
            ["PaymentAddress"] = "TPaymentAddr0000000000000000000001",
            ["RefundAddress"] = "TRefundAddr000000000000000000000000",
            ["Outcome"] = "APPROVED",
            ["RemainingMinutes"] = "15",
            ["GasFee"] = "1.10",
            ["Stablecoin"] = "USDT",
            ["ExpectedAmount"] = "104.90",
            ["ReceivedAmount"] = "84.90",
            ["RefundAmount"] = "83.80",
            ["ExcessAmount"] = "5.00",
            ["ExpectedStablecoin"] = "USDT",
            ["ActualStablecoin"] = "USDC",
        });

        Assert.Contains(Item, rendered.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(TxId, rendered.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("{", rendered.Body, StringComparison.Ordinal);
    }
}
