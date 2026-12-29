using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Skinora.Auth.Configuration;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// T184 — the item lock through the real host: the marketplace module's ports
/// really are what the P2P services receive (without them both answers below
/// would be the untouched P2P ones), and the two new fields reach the wire
/// (07 §7.2, §5.17). Each test starts its own host and database.
/// </summary>
public class TwoChannelEndpointTests : IAsyncLifetime
{
    private const string AssetId = "27348562891";
    private const string PayoutAddress = "TYfZrbLzzdvQ22b6W2J8VynzaBqu1SJm3h";

    // The factory's own test values.
    private const string JwtSecret = "tx-lifecycle-test-secret-key-32chars!!!";
    private const string JwtIssuer = "skinora";
    private const string JwtAudience = "skinora-client";

    private readonly TransactionLifecycleEndpointTests.Factory _factory = new();
    private User _seller = null!;
    private User _buyer = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _factory.Reset();
        _seller = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(
                UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, PayoutAddress));
        });
        _buyer = await _factory.CreateUserAsync();
        _factory.SeedInventoryItem(_seller.SteamId, AssetId, "AK-47 | Redline");
        _client = Authenticated(_seller);
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task An_Order_Waiting_For_The_Seller_Blocks_Opening_Deactivating_And_Deleting()
    {
        var orderId = await SeedAsync(withOrder: true);

        var create = await _client.PostAsJsonAsync("/api/v1/transactions", CreateBody());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, create.StatusCode);
        var error = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error");
        Assert.Equal("ITEM_HAS_MARKET_ORDER", error.GetProperty("code").GetString());
        Assert.Equal(orderId, error.GetProperty("details").GetProperty("orderId").GetGuid());

        var deactivate = await _client.PostAsync("/api/v1/users/me/deactivate", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, deactivate.StatusCode);
        Assert.Equal("HAS_ACTIVE_TRANSACTIONS", await CodeOfAsync(deactivate));

        var delete = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/v1/users/me")
        {
            Content = JsonContent.Create(new { confirmation = "SİL" }),
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, delete.StatusCode);
        Assert.Equal("HAS_ACTIVE_TRANSACTIONS", await CodeOfAsync(delete));

        Assert.Equal(0, await CountTransactionsAsync());
    }

    [Fact]
    public async Task Opening_Closes_The_Listing_And_Names_It_In_The_Answer()
    {
        var listingId = await SeedAsync(withOrder: false);

        var create = await _client.PostAsJsonAsync("/api/v1/transactions", CreateBody());

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var data = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.Equal(listingId, data.GetProperty("closedListingId").GetGuid());

        await using var scope = _factory.Services.CreateAsyncScope();
        var listing = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .Set<MarketplaceListing>().AsNoTracking().SingleAsync();
        Assert.Equal(MarketplaceListingStatus.CLOSED, listing.Status);
        Assert.Equal(MarketplaceListingCloseReason.MOVED_TO_PRIVATE_SALE, listing.CloseReason);
    }

    [Fact]
    public async Task Without_A_Listing_The_Answer_Has_No_New_Field()
    {
        var create = await _client.PostAsJsonAsync("/api/v1/transactions", CreateBody());

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var data = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.False(data.TryGetProperty("closedListingId", out _));
        Assert.Equal(1, await CountTransactionsAsync());
    }

    /// <returns>The order's id, or the listing's when there is no order.</returns>
    private async Task<Guid> SeedAsync(bool withOrder)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;

        var product = new MarketplaceProduct
        {
            Id = Guid.NewGuid(),
            MarketHashName = "AK-47 | Redline (Field-Tested)",
            Slug = "ak-47-redline-field-tested",
            Category = MarketplaceProductCategory.RIFLE,
        };
        var listing = new MarketplaceListing
        {
            SellerId = _seller.Id,
            ProductId = product.Id,
            Status = MarketplaceListingStatus.ACTIVE,
            Price = 50m,
            ExpiresAt = now.AddDays(30),
            ItemAssetId = AssetId,
            ItemClassId = "2",
            ItemCertificate = "00",
            ItemTraceKey = "trace",
            WearValue = 0.2m,
        };
        db.AddRange(product, listing);
        await db.SaveChangesAsync();
        if (!withOrder) return listing.Id;

        var order = new MarketplaceOrder
        {
            Number = 1,
            ListingId = listing.Id,
            SellerId = _seller.Id,
            BuyerId = _buyer.Id,
            ItemAssetId = AssetId,
            ClientRequestId = Guid.NewGuid(),
            Status = MarketplaceOrderStatus.AWAITING_SELLER,
            Price = 50m,
            CommissionRate = 0.02m,
            CommissionAmount = 1m,
            NetworkFeeAmount = 0.5m,
            TotalAmount = 51.5m,
            Network = BlockchainNetwork.TRON,
            SellerPayoutAddress = PayoutAddress,
            BuyerRefundAddress = PayoutAddress,
            BuyerTradeUrl = "https://steamcommunity.com/tradeoffer/new/?partner=1&token=x",
            PaymentTimeoutMinutes = 60,
            PaymentGraceMinutes = 25,
            DeliveryTimeoutMinutes = 720,
            ApprovalDeadline = now.AddMinutes(30),
        };
        db.Add(order);
        await db.SaveChangesAsync();
        await db.Set<MarketplaceListing>().ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Status, MarketplaceListingStatus.RESERVED)
            .SetProperty(l => l.ActiveOrderId, order.Id));
        return order.Id;
    }

    private async Task<int> CountTransactionsAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<Transaction>().CountAsync();
    }

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("error").GetProperty("code").GetString();

    private static object CreateBody() => new
    {
        itemAssetId = AssetId,
        stablecoin = "USDT",
        price = "100.00",
        paymentTimeoutHours = 24,
        buyerIdentificationMethod = "STEAM_ID",
        buyerSteamId = "76561198000000999",
    };

    private HttpClient Authenticated(User user)
    {
        var handler = new JwtSecurityTokenHandler();
        var token = handler.WriteToken(handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = JwtIssuer,
            Audience = JwtAudience,
            Subject = new ClaimsIdentity(
            [
                new Claim(AuthClaimTypes.UserId, user.Id.ToString()),
                new Claim(AuthClaimTypes.SteamId, user.SteamId),
                new Claim(AuthClaimTypes.Role, AuthRoles.User),
            ]),
            Expires = DateTime.UtcNow.AddMinutes(15),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256),
        }));
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
