using System.Text.Json;
using System.Text.Json.Serialization;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Transactions.Tests.Unit.Lifecycle;

/// <summary>
/// T172g — 07 §7.6c contract pieces that need no database: the updatable-state
/// set and the request / response JSON shape. Pipeline tests live in
/// Integration/Lifecycle/BuyerTradeUrlUpdateServiceTests.
/// </summary>
public class BuyerTradeUrlUpdateUnitTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    [Theory]
    [InlineData(TransactionStatus.ACCEPTED, true)]
    [InlineData(TransactionStatus.SELLER_CONFIRMED, true)]
    [InlineData(TransactionStatus.PAYMENT_RECEIVED, true)]
    [InlineData(TransactionStatus.ITEM_DELIVERED, true)]
    [InlineData(TransactionStatus.CREATED, false)]
    [InlineData(TransactionStatus.FLAGGED, false)]
    [InlineData(TransactionStatus.COMPLETED, false)]
    [InlineData(TransactionStatus.CANCELLED_TIMEOUT, false)]
    [InlineData(TransactionStatus.CANCELLED_SELLER, false)]
    [InlineData(TransactionStatus.CANCELLED_BUYER, false)]
    [InlineData(TransactionStatus.CANCELLED_ADMIN, false)]
    public void Only_The_States_That_Still_Use_The_Link_Are_Updatable(TransactionStatus status, bool expected)
    {
        Assert.Equal(expected, BuyerTradeUrlUpdateService.IsUpdatableState(status));
    }

    [Fact]
    public void Request_Reads_The_TradeUrl_Key()
    {
        var request = JsonSerializer.Deserialize<UpdateBuyerTradeUrlRequest>(
            "{\"tradeUrl\":\"https://steamcommunity.com/tradeoffer/new/?partner=1&token=a\"}", JsonOptions);

        Assert.Equal("https://steamcommunity.com/tradeoffer/new/?partner=1&token=a", request!.TradeUrl);
    }

    [Fact]
    public void Response_Serializes_Status_As_String()
    {
        var json = JsonSerializer.Serialize(
            new UpdateBuyerTradeUrlResponse(
                TransactionStatus.PAYMENT_RECEIVED,
                "https://steamcommunity.com/tradeoffer/new/?partner=1&token=a",
                new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc)),
            JsonOptions);

        Assert.Contains("\"status\":\"PAYMENT_RECEIVED\"", json);
        Assert.Contains("\"tradeUrl\":", json);
        Assert.Contains("\"updatedAt\":\"2026-12-09T12:00:00Z\"", json);
    }

    [Fact]
    public void Detail_Omits_BuyerTradeUrlInvalidSince_When_Null()
    {
        // WhenWritingNull — the field is present only while the link is invalid.
        var property = typeof(TransactionDetailDto).GetProperty(nameof(TransactionDetailDto.BuyerTradeUrlInvalidSince))!;
        var ignore = (JsonIgnoreAttribute?)Attribute.GetCustomAttribute(property, typeof(JsonIgnoreAttribute));
        Assert.Equal(JsonIgnoreCondition.WhenWritingNull, ignore!.Condition);
    }
}
