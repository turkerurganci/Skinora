using System.IdentityModel.Tokens.Jwt;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Medallion.Threading;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Skinora.API.Outbox;
using Skinora.API.RateLimiting;
using Skinora.API.Startup;
using Skinora.API.Tests.Common;
using Skinora.Auth.Application.Session;
using Skinora.Auth.Configuration;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Steam;
using Skinora.Shared.Persistence.Outbox;
using Skinora.Transactions.Application.Steam;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Application.Settings;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration;

/// <summary>
/// HTTP-level smoke coverage for the T83a list endpoint (07 §7.1) and the
/// T45/T46/T51/T60 lifecycle endpoints (07 §7.2–§7.7, §7.11): wiring, auth
/// gate, rate-limit policy, response envelope. Deeper service logic is
/// verified by <c>Skinora.Transactions.Tests/{Unit,Integration}/Lifecycle/*</c>.
/// </summary>
public class TransactionLifecycleEndpointTests : IClassFixture<TransactionLifecycleEndpointTests.Factory>
{
    private const string TestSecret = "tx-lifecycle-test-secret-key-32chars!!!";
    private const string TestIssuer = "skinora";
    private const string TestAudience = "skinora-client";
    private const string SteamId = "76561198777999001";
    // A real base58check TRON address (T146 — the validators check the
    // checksum); tronweb 5.3.5 fromHex.
    private const string ValidWallet = "TYfZrbLzzdvQ22b6W2J8VynzaBqu1SJm3h";

    /// <summary>T119a — SteamID64 → SteamID32 offset (07 §7.6 ownership check).</summary>
    private const ulong SteamId64ToId32Offset = 76561197960265728UL;

    /// <summary>
    /// T119a — a well-formed trade URL whose <c>partner</c> resolves to
    /// <paramref name="steamId64"/>. The accept endpoint rejects any URL that
    /// belongs to somebody else, so every accept test needs the caller's own.
    /// </summary>
    private static string TradeUrlFor(string steamId64)
        => $"https://steamcommunity.com/tradeoffer/new/?partner={ulong.Parse(steamId64) - SteamId64ToId32Offset}&token=AbCdEfGh";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Factory _factory;

    public TransactionLifecycleEndpointTests(Factory factory)
    {
        _factory = factory;
        _factory.Reset();
    }

    [Fact]
    public async Task Eligibility_Unauthenticated_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/transactions/eligibility");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------- T83a: GET /transactions (07 §7.1) ----------

    [Fact]
    public async Task List_Unauthenticated_Returns_401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/transactions");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task List_Authenticated_Returns_PagedResult_Envelope()
    {
        var user = await _factory.CreateUserAsync();
        var client = BuildAuthenticatedClient(user.Id, user.SteamId);

        var response = await client.GetAsync("/api/v1/transactions?tab=active");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.True(data.TryGetProperty("items", out _));
        Assert.True(data.TryGetProperty("totalCount", out _));
        Assert.Equal(1, data.GetProperty("page").GetInt32());
        Assert.Equal(20, data.GetProperty("pageSize").GetInt32());
    }

    [Fact]
    public async Task List_Default_Tab_Is_Active_When_Query_Param_Omitted()
    {
        var seller = await _factory.CreateUserAsync();
        await _factory.SeedTransactionAsync(seller.Id,
            status: Skinora.Shared.Enums.TransactionStatus.CREATED);
        await _factory.SeedTransactionAsync(seller.Id,
            status: Skinora.Shared.Enums.TransactionStatus.COMPLETED);

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.GetAsync("/api/v1/transactions");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal(1, data.GetProperty("totalCount").GetInt32());
        var item = data.GetProperty("items")[0];
        Assert.Equal("CREATED", item.GetProperty("status").GetString());
        Assert.Equal("seller", item.GetProperty("userRole").GetString());
    }

    [Fact]
    public async Task List_Cancelled_Tab_Returns_Only_Cancelled_Rows()
    {
        var seller = await _factory.CreateUserAsync();
        await _factory.SeedTransactionAsync(seller.Id,
            status: Skinora.Shared.Enums.TransactionStatus.CANCELLED_SELLER);
        await _factory.SeedTransactionAsync(seller.Id,
            status: Skinora.Shared.Enums.TransactionStatus.CREATED);

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.GetAsync("/api/v1/transactions?tab=cancelled");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal(1, data.GetProperty("totalCount").GetInt32());
        Assert.Equal("CANCELLED_SELLER",
            data.GetProperty("items")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task List_Excludes_Other_Users_Transactions()
    {
        var caller = await _factory.CreateUserAsync();
        var someoneElse = await _factory.CreateUserAsync();
        await _factory.SeedTransactionAsync(someoneElse.Id,
            status: Skinora.Shared.Enums.TransactionStatus.CREATED);

        var client = BuildAuthenticatedClient(caller.Id, caller.SteamId);
        var response = await client.GetAsync("/api/v1/transactions?tab=active");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(0, body.GetProperty("data").GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Eligibility_Authenticated_ReturnsDto()
    {
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        var client = BuildAuthenticatedClient(user.Id, user.SteamId);

        var response = await client.GetAsync("/api/v1/transactions/eligibility");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.True(data.GetProperty("eligible").GetBoolean());
        Assert.True(data.GetProperty("mobileAuthenticatorActive").GetBoolean());
    }

    [Fact]
    public async Task Params_Authenticated_ReturnsDto()
    {
        var user = await _factory.CreateUserAsync();
        var client = BuildAuthenticatedClient(user.Id, user.SteamId);

        var response = await client.GetAsync("/api/v1/transactions/params");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.True(data.TryGetProperty("minPrice", out _));
        Assert.True(data.TryGetProperty("maxPrice", out _));
        Assert.True(data.TryGetProperty("commissionRate", out _));
        Assert.True(data.TryGetProperty("paymentTimeout", out _));
        Assert.True(data.TryGetProperty("supportedStablecoins", out _));
    }

    [Fact]
    public async Task Create_Happy_Path_Returns_201_And_Persists_Transaction()
    {
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var request = new
        {
            itemAssetId = "27348562891",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
        };

        var response = await client.PostAsJsonAsync("/api/v1/transactions", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal("CREATED", data.GetProperty("status").GetString());

        // Verify the OutboxMessage row was written in the same SaveChanges
        // (T45 acceptance criterion: TransactionCreatedEvent emitted via outbox).
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Single(db.Set<OutboxMessage>().AsNoTracking().ToList());
    }

    /// <summary>
    /// T144 — through the real create + detail endpoints: price 50.55 at the
    /// default 2% shows a 2-decimal total, and that text is the persisted
    /// payable exactly (before T144: shown "51.56", persisted 51.561). T169
    /// moved the price from 10.55 above TRON's own 50 USDT minimum.
    /// </summary>
    [Fact]
    public async Task Create_Then_Detail_Shows_The_Persisted_Two_Decimal_Total()
    {
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var create = await client.PostAsJsonAsync("/api/v1/transactions", new
        {
            itemAssetId = "27348562891",
            stablecoin = "USDT",
            price = "50.55",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var id = (await create.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data").GetProperty("id").GetString();

        var detail = await client.GetAsync($"/api/v1/transactions/{id}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var data = (await detail.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data");
        Assert.Equal("1.01", data.GetProperty("commissionAmount").GetString());
        Assert.Equal("51.56", data.GetProperty("totalAmount").GetString());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var persisted = db.Set<Transaction>().AsNoTracking().Single(t => t.Id == Guid.Parse(id!));
        Assert.Equal(51.56m, persisted.TotalAmount);
        Assert.Equal(persisted.TotalAmount, decimal.Parse(
            data.GetProperty("totalAmount").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The wire-level half of the payout-address fix, and the ONLY test that can
    /// catch its regression. `System.Text.Json` silently drops unknown members,
    /// so an old client that still sends `sellerWalletAddress` gets a 201 either
    /// way — every existing create test would stay green even if the service
    /// went back to reading the body. This one plants a DIFFERENT address in the
    /// body and asserts the persisted column still holds the PROFILE address.
    /// </summary>
    [Fact]
    public async Task Create_Ignores_SellerWalletAddress_In_Request_Body()
    {
        const string attackerAddress = "TKKWZwkqeuq1bFCexN3TQmoycTxUUYjGYt";
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562893", "AWP | Asiimov");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var response = await client.PostAsJsonAsync("/api/v1/transactions", new
        {
            itemAssetId = "27348562893",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
            sellerWalletAddress = attackerAddress,
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var id = body.GetProperty("data").GetProperty("id").GetGuid();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // T147 — before acceptance the payout snapshot lives in the listing's
        // TRON option row; the column is filled from it at acceptance.
        var option = db.Set<TransactionNetworkOption>().AsNoTracking().Single(o => o.TransactionId == id);
        Assert.Equal(BlockchainNetwork.TRON, option.Network);
        Assert.Equal(ValidWallet, option.SellerPayoutAddress);
        Assert.NotEqual(attackerAddress, option.SellerPayoutAddress);
    }

    // ---------- T147: network choice on the wire (07 §1.3) ----------

    [Fact]
    public async Task Create_With_A_Network_That_Has_No_Service_Returns_503_NETWORK_UNAVAILABLE_With_Details()
    {
        // Ethereum has no configured service until T150 — fail closed.
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
            u.WalletAddresses.Add(UserWalletAddress.For(
                BlockchainNetwork.ETHEREUM, WalletAddressType.PAYOUT, "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed"));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562894", "AK-47 | Redline");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var response = await client.PostAsJsonAsync("/api/v1/transactions", new
        {
            itemAssetId = "27348562894",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
            acceptedNetworks = new[] { "TRON", "ETHEREUM" },
        });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("error");
        Assert.Equal("NETWORK_UNAVAILABLE", error.GetProperty("code").GetString());
        Assert.Equal("ETHEREUM", error.GetProperty("details").GetProperty("network").GetString());
    }

    [Fact]
    public async Task Create_With_An_Unknown_Network_Returns_400_VALIDATION_ERROR()
    {
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var response = await client.PostAsJsonAsync("/api/v1/transactions", new
        {
            itemAssetId = "27348562895",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
            acceptedNetworks = new[] { "BSC" },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("error");
        Assert.Equal("VALIDATION_ERROR", error.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Create_Missing_Payout_Address_Names_The_Network_In_Details()
    {
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            // Only an Ethereum payout address — the default (TRON) listing has none.
            u.WalletAddresses.Add(UserWalletAddress.For(
                BlockchainNetwork.ETHEREUM, WalletAddressType.PAYOUT, "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed"));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562896", "AK-47 | Redline");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var response = await client.PostAsJsonAsync("/api/v1/transactions", new
        {
            itemAssetId = "27348562896",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("error");
        Assert.Equal("SELLER_WALLET_ADDRESS_MISSING", error.GetProperty("code").GetString());
        Assert.Equal("TRON", error.GetProperty("details").GetProperty("network").GetString());
    }

    [Fact]
    public async Task Detail_Before_Acceptance_Lists_The_Accepted_Networks_And_Quotes_After_Acceptance_The_Network()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId);
        var buyerClient = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);

        var before = (await (await buyerClient.GetAsync($"/api/v1/transactions/{transactionId:D}"))
            .Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data");
        Assert.Equal(["TRON"], before.GetProperty("acceptedNetworks").EnumerateArray().Select(e => e.GetString()));
        var quote = Assert.Single(before.GetProperty("networkQuotes").EnumerateArray().ToList());
        Assert.Equal("TRON", quote.GetProperty("network").GetString());
        // T149 — TRON's network fee line, shown before the buyer picks.
        Assert.Equal("2.90", quote.GetProperty("networkFeeAmount").GetString());
        Assert.Equal("104.90", quote.GetProperty("totalAmount").GetString());
        // The listing's own total is still price + commission until acceptance.
        Assert.Equal("102.00", before.GetProperty("totalAmount").GetString());
        Assert.False(before.TryGetProperty("network", out _));
        Assert.False(before.TryGetProperty("networkFeeAmount", out _));

        var accept = await buyerClient.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/accept",
            new { refundWalletAddress = ValidWallet, steamTradeUrl = TradeUrlFor(buyer.SteamId), network = "TRON" });
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        var acceptData = (await accept.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data");
        Assert.Equal("TRON", acceptData.GetProperty("network").GetString());
        // The line shown is the line fixed (same cached estimate).
        Assert.Equal("2.90", acceptData.GetProperty("networkFeeAmount").GetString());
        Assert.Equal("104.90", acceptData.GetProperty("totalAmount").GetString());

        var after = (await (await buyerClient.GetAsync($"/api/v1/transactions/{transactionId:D}"))
            .Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data");
        Assert.Equal("TRON", after.GetProperty("network").GetString());
        Assert.Equal("2.90", after.GetProperty("networkFeeAmount").GetString());
        Assert.Equal("104.90", after.GetProperty("totalAmount").GetString());
        Assert.False(after.TryGetProperty("acceptedNetworks", out _));
        Assert.False(after.TryGetProperty("networkQuotes", out _));
    }

    [Fact]
    public async Task Accept_On_A_Network_The_Listing_Does_Not_Accept_Returns_422_NETWORK_NOT_ACCEPTED()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId);

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/accept",
            new
            {
                refundWalletAddress = "0xfB6916095ca1df60bB79Ce92cE3Ea74c37c5d359",
                steamTradeUrl = TradeUrlFor(buyer.SteamId),
                network = "ETHEREUM",
            });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("error");
        Assert.Equal("NETWORK_NOT_ACCEPTED", error.GetProperty("code").GetString());
        Assert.Equal("ETHEREUM", error.GetProperty("details").GetProperty("network").GetString());
    }

    [Fact]
    public async Task Accept_On_An_Accepted_Network_Without_A_Service_Returns_503_NETWORK_UNAVAILABLE()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId,
            networks: [BlockchainNetwork.TRON, BlockchainNetwork.ETHEREUM]);

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/accept",
            new
            {
                refundWalletAddress = "0xfB6916095ca1df60bB79Ce92cE3Ea74c37c5d359",
                steamTradeUrl = TradeUrlFor(buyer.SteamId),
                network = "ETHEREUM",
            });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("error");
        Assert.Equal("NETWORK_UNAVAILABLE", error.GetProperty("code").GetString());
        Assert.Equal("ETHEREUM", error.GetProperty("details").GetProperty("network").GetString());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var persisted = db.Set<Transaction>().AsNoTracking().Single(t => t.Id == transactionId);
        Assert.Equal(Skinora.Shared.Enums.TransactionStatus.CREATED, persisted.Status);
        Assert.Null(persisted.Network);
    }

    /// <summary>
    /// With the body field gone, a seller with no profile payout address can no
    /// longer reach a listing at all. This reason was always produced by
    /// `TransactionEligibilityService`, but the wizard filtered it out and let
    /// the seller fill four steps before hitting a 422 dead end
    /// (`Prova-InlineSellerWalletUnreachable`); now it is the gate, up front.
    /// </summary>
    [Fact]
    public async Task Create_Returns_422_SELLER_WALLET_ADDRESS_MISSING_When_Profile_Has_No_Address()
    {
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            // No saved payout address on any network (T146).
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562894", "Glock-18 | Fade");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var response = await client.PostAsJsonAsync("/api/v1/transactions", new
        {
            itemAssetId = "27348562894",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("SELLER_WALLET_ADDRESS_MISSING",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Create_Returns_422_INVENTORY_NOT_FOUND_When_Seller_Has_No_Cs2_Inventory()
    {
        // P2P-InventoryUnauthorizedMapping — same code the listing endpoint
        // answers for Steam's 401 (07 §6.1), so the seller sees one vocabulary.
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");
        _factory.InventoryMissingOverride = true;

        try
        {
            var client = BuildAuthenticatedClient(user.Id, user.SteamId);
            var response = await client.PostAsJsonAsync("/api/v1/transactions", CreateRequestBody());

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("INVENTORY_NOT_FOUND",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.InventoryMissingOverride = false;
        }
    }

    [Fact]
    public async Task Create_Returns_503_INVENTORY_INCOMPLETE_When_Steam_Leaves_Items_Out_Of_The_Sellers_List()
    {
        // T228 — no sale is opened; the seller reads the reason, not an outage.
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");
        _factory.InventoryIncompleteOverride = true;

        try
        {
            var client = BuildAuthenticatedClient(user.Id, user.SteamId);
            var response = await client.PostAsJsonAsync("/api/v1/transactions", CreateRequestBody());

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("INVENTORY_INCOMPLETE",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.InventoryIncompleteOverride = false;
        }
    }

    [Fact]
    public async Task Create_Returns_422_INVENTORY_PRIVATE_When_Seller_Profile_Hidden()
    {
        // T121 — 07 §6.1's inventory vocabulary, reused on the create path. The
        // item IS seeded: the response must be decided by visibility, not by
        // the asset lookup.
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");
        _factory.InventoryVisibilityOverride = InventoryVisibility.Private;

        try
        {
            var client = BuildAuthenticatedClient(user.Id, user.SteamId);
            var response = await client.PostAsJsonAsync("/api/v1/transactions", CreateRequestBody());

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("INVENTORY_PRIVATE",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.InventoryVisibilityOverride = null;
        }
    }

    [Fact]
    public async Task Create_Returns_503_STEAM_UNAVAILABLE_When_Inventory_Unreadable()
    {
        // T121 — a Steam outage is undecided and retryable, so it must not be
        // reported as 422 ITEM_NOT_IN_INVENTORY (08 §2.3).
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");
        _factory.InventoryVisibilityOverride = InventoryVisibility.Unavailable;

        try
        {
            var client = BuildAuthenticatedClient(user.Id, user.SteamId);
            var response = await client.PostAsJsonAsync("/api/v1/transactions", CreateRequestBody());

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("STEAM_UNAVAILABLE",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.InventoryVisibilityOverride = null;
        }
    }

    [Fact]
    public async Task Create_Returns_422_ITEM_NOT_IN_INVENTORY_When_Inventory_Readable_But_Asset_Absent()
    {
        // The third leg of the same fork: the inventory WAS read, so "not
        // there" is a finding the seller can act on. Kept next to the two
        // tests above so the three responses stay visibly distinct.
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var response = await client.PostAsJsonAsync("/api/v1/transactions", CreateRequestBody());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("ITEM_NOT_IN_INVENTORY",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Create_Returns_422_ITEM_ALREADY_LISTED_On_Second_Create_For_Same_Asset()
    {
        // T128 — 02 §2.3 over the wire. The first create succeeds and the
        // second one, identical, must come back as a business rejection the
        // seller can read rather than the 500 the bare unique index produced.
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");
        await _factory.ConfigureSettingAsync("max_concurrent_transactions", "5");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);

        var first = await client.PostAsJsonAsync("/api/v1/transactions", CreateRequestBody());
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await client.PostAsJsonAsync("/api/v1/transactions", CreateRequestBody());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
        var body = await second.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("ITEM_ALREADY_LISTED",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task First_Payout_Address_Saved_Through_The_Profile_Does_Not_Block_Listing()
    {
        // T172i Orta 16 — measured end to end: a new seller saves their very
        // first payout address through U3 and lists straight away. 02 §12.3
        // puts the cooldown after an address CHANGE; a first-ever address is
        // not one. Before T172i the first save stamped ChangedAt = now and the
        // seller met 422 PAYOUT_ADDRESS_COOLDOWN_ACTIVE for 24 hours.
        var user = await _factory.CreateUserAsync(u => u.MobileAuthenticatorVerified = true);
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");
        await _factory.ConfigureSettingAsync("max_concurrent_transactions", "5");
        await _factory.ConfigureSettingAsync("wallet.payout_address_cooldown_hours", "24");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var save = await client.PutAsJsonAsync("/api/v1/users/me/wallet/seller", new { walletAddress = ValidWallet });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        var response = await client.PostAsJsonAsync("/api/v1/transactions", CreateRequestBody());

        Assert.True(response.StatusCode == HttpStatusCode.Created,
            $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task Create_Targeting_The_Sellers_Own_Steam_Id_Returns_422_SELF_TRADE_NOT_ALLOWED()
    {
        // T172i K1 over the wire — the create half of the self-trade hole.
        // The fixture's generated Steam IDs are 19 digits (prefix + suffix),
        // which the create endpoint refuses as a format error before the
        // self-trade gate; this seller gets a real 17-digit SteamID64.
        var user = await _factory.CreateUserAsync(u =>
        {
            u.SteamId = "76561198777990172";
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");
        await _factory.ConfigureSettingAsync("max_concurrent_transactions", "5");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var response = await client.PostAsJsonAsync("/api/v1/transactions", new
        {
            itemAssetId = "27348562891",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = user.SteamId,
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("SELF_TRADE_NOT_ALLOWED",
            body.GetProperty("error").GetProperty("code").GetString());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().Any(t => t.SellerId == user.Id));
    }

    [Theory]
    // T172i S3-1 — the seller's own ID with non-ASCII decimal digits: full
    // width (U+FF10–FF19) and Arabic-Indic (U+0660–0669). Validation round 1
    // measured 201 for both.
    [InlineData("76561198777990173", "76561１９８７７７９９０１７３")]
    [InlineData("76561198777990174", "76561١٩٨٧٧٧٩٩٠١٧٤")]
    public async Task Create_With_A_Steam_Id_In_Non_Ascii_Digits_Returns_400_And_Writes_Nothing(
        string sellerSteamId, string buyerSteamId)
    {
        var user = await _factory.CreateUserAsync(u =>
        {
            u.SteamId = sellerSteamId;
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");
        await _factory.ConfigureSettingAsync("max_concurrent_transactions", "5");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var response = await client.PostAsJsonAsync("/api/v1/transactions", new
        {
            itemAssetId = "27348562891",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId,
        });

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest,
            $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().Any(t => t.SellerId == user.Id));
    }

    private static object CreateRequestBody() => new
    {
        itemAssetId = "27348562891",
        stablecoin = "USDT",
        price = "100.00",
        paymentTimeoutHours = 24,
        buyerIdentificationMethod = "STEAM_ID",
        buyerSteamId = "76561198000000999",
    };

    [Fact]
    public async Task Create_Below_Minimum_Price_Returns_422()
    {
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562891", "AK-47 | Redline");

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var request = new
        {
            itemAssetId = "27348562891",
            stablecoin = "USDT",
            price = "1.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
        };

        // Force the configured minimum to be larger than the request price.
        await _factory.ConfigureSettingAsync("min_transaction_amount", "10");

        var response = await client.PostAsJsonAsync("/api/v1/transactions", request);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("PRICE_OUT_OF_RANGE",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Detail_Anonymous_Returns_Public_Variant()
    {
        var seller = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(seller.Id);

        var client = _factory.CreateClient();
        var response = await client.GetAsync($"/api/v1/transactions/{transactionId:D}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        // Public variant contract: userRole absent (suppressed via WhenWritingNull),
        // commission/total absent, availableActions has requiresLogin=true.
        Assert.False(data.TryGetProperty("commissionAmount", out _));
        Assert.False(data.TryGetProperty("totalAmount", out _));
        var actions = data.GetProperty("availableActions");
        Assert.False(actions.GetProperty("canAccept").GetBoolean());
        Assert.True(actions.GetProperty("requiresLogin").GetBoolean());
    }

    [Fact]
    public async Task Detail_Authenticated_Buyer_Returns_Full_Variant()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        // Steam ID match → service resolves the target buyer as
        // role="buyer" even before BuyerId is set (03 §3.2 step 1).
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId);

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.GetAsync($"/api/v1/transactions/{transactionId:D}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal("buyer", data.GetProperty("userRole").GetString());
        Assert.Equal("102.00", data.GetProperty("totalAmount").GetString());
    }

    [Fact]
    public async Task Detail_Non_Party_Returns_403()
    {
        var seller = await _factory.CreateUserAsync();
        var stranger = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(seller.Id);

        var client = BuildAuthenticatedClient(stranger.Id, stranger.SteamId);
        var response = await client.GetAsync($"/api/v1/transactions/{transactionId:D}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("NOT_A_PARTY",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Detail_Not_Found_Returns_404()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync($"/api/v1/transactions/{Guid.NewGuid():D}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("TRANSACTION_NOT_FOUND",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Accept_Unauthenticated_Returns_401()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{Guid.NewGuid():D}/accept",
            new { refundWalletAddress = ValidWallet, steamTradeUrl = TradeUrlFor(SteamId) });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Accept_Happy_Path_Transitions_To_Accepted_And_Emits_Outbox()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId);

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/accept",
            new { refundWalletAddress = ValidWallet, steamTradeUrl = TradeUrlFor(buyer.SteamId) });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal("ACCEPTED", data.GetProperty("status").GetString());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Single(db.Set<OutboxMessage>().AsNoTracking().ToList());

        // T119a — the mandatory v3.0 field reaches the row through the HTTP
        // layer, in its normalized form (06 §3.5).
        var persisted = db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().Single(t => t.Id == transactionId);
        Assert.Equal(TradeUrlFor(buyer.SteamId), persisted.BuyerTradeUrl);
    }

    [Fact]
    public async Task Accept_Steam_Id_Mismatch_Returns_403()
    {
        var seller = await _factory.CreateUserAsync();
        var stranger = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: "76561198000099999");

        var client = BuildAuthenticatedClient(stranger.Id, stranger.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/accept",
            new { refundWalletAddress = ValidWallet, steamTradeUrl = TradeUrlFor(stranger.SteamId) });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("STEAM_ID_MISMATCH",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Accept_By_The_Seller_Of_A_Listing_Targeting_Their_Own_Steam_Id_Returns_403_NOT_A_PARTY()
    {
        // T172i K1 over the wire — the UI tour reproduced exactly this: a
        // STEAM_ID listing aimed at the seller, accepted by the seller (200).
        var seller = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: seller.SteamId);

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/accept",
            new { refundWalletAddress = ValidWallet, steamTradeUrl = TradeUrlFor(seller.SteamId) });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("NOT_A_PARTY",
            body.GetProperty("error").GetProperty("code").GetString());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var persisted = db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().Single(t => t.Id == transactionId);
        Assert.Null(persisted.BuyerId);
        Assert.Equal(TransactionStatus.CREATED, persisted.Status);
    }

    [Fact]
    public async Task Accept_Invalid_Wallet_Returns_400()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId);

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/accept",
            new { refundWalletAddress = "NOT_A_TRC20_ADDRESS", steamTradeUrl = TradeUrlFor(buyer.SteamId) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("INVALID_WALLET_ADDRESS",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    // ---------- T119a: accept v3.0 fields (07 §7.6) ----------

    [Fact]
    public async Task Accept_Invalid_Trade_Url_Returns_400()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId);

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/accept",
            new { refundWalletAddress = ValidWallet, steamTradeUrl = "steamcommunity.com/tradeoffer/new/?partner=1" });

        // 400 — 07 §7.6 pins this code at 400 even though the U17 profile-save
        // path answers 422 for the same code (documented divergence).
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("INVALID_TRADE_URL",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Accept_Without_Mobile_Authenticator_Returns_403()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId);

        _factory.TradeHold.Active = false;
        try
        {
            var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
            var response = await client.PostAsJsonAsync(
                $"/api/v1/transactions/{transactionId:D}/accept",
                new { refundWalletAddress = ValidWallet, steamTradeUrl = TradeUrlFor(buyer.SteamId) });

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("MOBILE_AUTHENTICATOR_REQUIRED",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.TradeHold.Active = true;
        }
    }

    [Fact]
    public async Task Accept_When_Steam_Unreachable_Returns_503()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId);

        _factory.TradeHold.Available = false;
        try
        {
            var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
            var response = await client.PostAsJsonAsync(
                $"/api/v1/transactions/{transactionId:D}/accept",
                new { refundWalletAddress = ValidWallet, steamTradeUrl = TradeUrlFor(buyer.SteamId) });

            // Fail-closed (08 §2.2) and retryable — not a 403 telling the buyer
            // to fix an authenticator that may be perfectly fine.
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("STEAM_UNAVAILABLE",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.TradeHold.Available = true;
        }
    }

    // ---------- T123: POST /transactions/:id/confirm-ready (07 §7.6a) ----------

    [Fact]
    public async Task ConfirmReady_Unauthenticated_Returns_401()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsync(
            $"/api/v1/transactions/{Guid.NewGuid():D}/confirm-ready", content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ConfirmReady_Happy_Path_Returns_200_With_The_Payment_Window()
    {
        var (seller, transactionId, client) = await SetUpConfirmReadyAsync();

        var response = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        Assert.Equal("SELLER_CONFIRMED", data.GetProperty("status").GetString());
        Assert.True(data.TryGetProperty("sellerReadyConfirmedAt", out _));
        Assert.True(data.TryGetProperty("paymentDeadline", out _));
        // Always emitted, not only when false: the seller is being told which
        // 02 §9.2 evidence paths this transaction will have.
        Assert.True(data.GetProperty("buyerInventoryVisible").GetBoolean());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var persisted = db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().Single(t => t.Id == transactionId);
        Assert.Equal(Skinora.Shared.Enums.TransactionStatus.SELLER_CONFIRMED, persisted.Status);
        Assert.NotNull(persisted.SellerReadyConfirmedAt);
        Assert.NotNull(persisted.PaymentDeadline);
        Assert.NotEmpty(db.Set<OutboxMessage>().AsNoTracking().ToList());
        _ = seller;
    }

    [Fact]
    public async Task ConfirmReady_Buyer_Calling_Returns_403_NotAParty()
    {
        var buyer = await _factory.CreateUserAsync();
        var seller = await _factory.CreateUserAsync();
        const string assetId = "27348562891";
        _factory.SeedInventoryItem(seller.SteamId, assetId, "AK-47 | Redline");
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.ACCEPTED,
            buyerId: buyer.Id, itemAssetId: assetId,
            buyerTradeUrl: TradeUrlFor(buyer.SteamId));

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("NOT_A_PARTY", body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task ConfirmReady_Item_Gone_Returns_409_ItemNoLongerAvailable()
    {
        // The seller's inventory is readable and the asset is not in it — the
        // one branch that licenses a positive "it is gone" verdict (08 §2.3).
        var (_, transactionId, client) = await SetUpConfirmReadyAsync(registerItem: false);

        var response = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("ITEM_NO_LONGER_AVAILABLE",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    // ---------- T172g: the item trace on create / confirm-ready ----------

    [Fact]
    public async Task Create_Untraceable_Item_Returns_422_ItemNotTraceable()
    {
        // Owner decision S2: an item without a usable Item Certificate (case,
        // sticker, agent…) cannot be listed — delivery under Trade Protection
        // could not be verified for it.
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = true;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });
        _factory.SeedInventoryItem(user.SteamId, "27348562897", "Recoil Case", untraceable: true);

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var response = await client.PostAsJsonAsync("/api/v1/transactions", new
        {
            itemAssetId = "27348562897",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("ITEM_NOT_TRACEABLE", body.GetProperty("error").GetProperty("code").GetString());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().AnyAsync(t => t.ItemAssetId == "27348562897"));
    }

    [Fact]
    public async Task ConfirmReady_Happy_Path_Records_The_Trace_Baseline()
    {
        var (_, transactionId, client) = await SetUpConfirmReadyAsync();

        var response = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().SingleAsync(t => t.Id == transactionId);
        Assert.NotNull(row.BuyerTraceBaselineAt);
        Assert.NotNull(row.ItemTraceConfirmedAt);
        Assert.Null(row.BuyerTraceAlreadyHeldAt);
        var observation = await db.Set<PartnerInventoryObservation>()
            .AsNoTracking().SingleAsync(o => o.TransactionId == transactionId);
        Assert.Equal(PartnerInventoryObservationPhase.Baseline, observation.Phase);
        Assert.Equal("READ", observation.Outcome);
    }

    [Fact]
    public async Task ConfirmReady_Buyer_Trade_Link_Invalid_Returns_422_And_Stamps_The_Row()
    {
        var (_, transactionId, client) = await SetUpConfirmReadyAsync();
        _factory.PartnerOutcome = PartnerTraceReadOutcome.InvalidLink;
        try
        {
            var response = await client.PostAsync(
                $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("BUYER_TRADE_URL_INVALID", body.GetProperty("error").GetProperty("code").GetString());

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
                .AsNoTracking().SingleAsync(t => t.Id == transactionId);
            Assert.Equal(Skinora.Shared.Enums.TransactionStatus.ACCEPTED, row.Status);
            Assert.NotNull(row.BuyerTradeUrlInvalidSince);
            Assert.Null(row.BuyerTraceBaselineAt);
        }
        finally
        {
            _factory.PartnerOutcome = PartnerTraceReadOutcome.Read;
        }
    }

    [Fact]
    public async Task ConfirmReady_Buyer_Partner_Inventory_Unreadable_Returns_503()
    {
        // Plan K4: before payment nobody's money is bound — refuse and retry.
        var (_, transactionId, client) = await SetUpConfirmReadyAsync();
        _factory.PartnerOutcome = PartnerTraceReadOutcome.Unreadable;
        try
        {
            var response = await client.PostAsync(
                $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("STEAM_UNAVAILABLE", body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.PartnerOutcome = PartnerTraceReadOutcome.Read;
        }
    }

    [Fact]
    public async Task ConfirmReady_Seller_Inventory_Private_Returns_422_InventoryPrivate()
    {
        // 422, not the 409 above: a hidden profile is absence of information.
        // Same code/status the create path already uses for the same read
        // (07 §7.2, T121), so the seller sees one dictionary across the flow.
        var (_, transactionId, client) = await SetUpConfirmReadyAsync();
        _factory.InventoryVisibilityOverride = InventoryVisibility.Private;
        try
        {
            var response = await client.PostAsync(
                $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("INVENTORY_PRIVATE",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.InventoryVisibilityOverride = null;
        }
    }

    [Fact]
    public async Task ConfirmReady_Seller_Without_A_Cs2_Inventory_Returns_422_InventoryNotFound()
    {
        // P2P-InventoryUnauthorizedMapping — 422 like INVENTORY_PRIVATE: the
        // platform could not look, it did not find the item gone (not 409), and
        // the condition is permanent (not 503).
        var (_, transactionId, client) = await SetUpConfirmReadyAsync();
        _factory.InventoryMissingOverride = true;
        try
        {
            var response = await client.PostAsync(
                $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("INVENTORY_NOT_FOUND",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.InventoryMissingOverride = false;
        }
    }

    [Fact]
    public async Task ConfirmReady_Incomplete_Seller_List_Returns_503_InventoryIncomplete()
    {
        var (_, transactionId, client) = await SetUpConfirmReadyAsync();
        _factory.InventoryIncompleteOverride = true;
        try
        {
            var response = await client.PostAsync(
                $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("INVENTORY_INCOMPLETE",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.InventoryIncompleteOverride = false;
        }
    }

    [Fact]
    public async Task ConfirmReady_Steam_Unreachable_Returns_503()
    {
        var (_, transactionId, client) = await SetUpConfirmReadyAsync();
        _factory.InventoryVisibilityOverride = InventoryVisibility.Unavailable;
        try
        {
            var response = await client.PostAsync(
                $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("STEAM_UNAVAILABLE",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.InventoryVisibilityOverride = null;
        }
    }

    [Fact]
    public async Task ConfirmReady_Buyer_MA_Inactive_Returns_403_With_The_Buyer_Specific_Code()
    {
        var (_, transactionId, client) = await SetUpConfirmReadyAsync();
        _factory.TradeHold.Active = false;
        try
        {
            var response = await client.PostAsync(
                $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("BUYER_MOBILE_AUTHENTICATOR_INACTIVE",
                body.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            _factory.TradeHold.Active = true;
        }
    }

    [Fact]
    public async Task ConfirmReady_Unreadable_Buyer_Inventory_Still_Returns_200()
    {
        // 03 §2.3 md.3 — the transaction advances; only the inventory-evidence
        // path closes. Blocking would punish both parties for the buyer's
        // privacy setting.
        var (_, transactionId, client) = await SetUpConfirmReadyAsync();
        _factory.BaselineVisibilityOverride = InventoryVisibility.Private;
        try
        {
            var response = await client.PostAsync(
                $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
                .GetProperty("data");
            Assert.False(data.GetProperty("buyerInventoryVisible").GetBoolean());
        }
        finally
        {
            _factory.BaselineVisibilityOverride = null;
        }
    }

    [Fact]
    public async Task ConfirmReady_Wrong_State_Returns_409()
    {
        var seller = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(seller.Id);

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("INVALID_STATE_TRANSITION",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task ConfirmReady_Unknown_Transaction_Returns_404()
    {
        var seller = await _factory.CreateUserAsync();
        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);

        var response = await client.PostAsync(
            $"/api/v1/transactions/{Guid.NewGuid():D}/confirm-ready", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Payment_Address_Is_Only_Disclosed_After_ConfirmReady()
    {
        // AC4 end-to-end over HTTP: the deposit address exists from creation
        // (allocator runs there) but 03 §2.3 says the buyer must not see it
        // until the seller re-confirms the item is still sendable.
        var (_, transactionId, sellerClient) = await SetUpConfirmReadyAsync();
        var buyerId = await BuyerIdOfAsync(transactionId);
        var buyer = await UserByIdAsync(buyerId);
        await SeedPaymentAddressAsync(transactionId);

        var buyerClient = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var before = (await (await buyerClient.GetAsync($"/api/v1/transactions/{transactionId:D}"))
            .Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data");
        Assert.False(before.TryGetProperty("payment", out _));

        await sellerClient.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-ready", content: null);

        var after = (await (await buyerClient.GetAsync($"/api/v1/transactions/{transactionId:D}"))
            .Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data");
        var payment = after.GetProperty("payment");
        Assert.Equal("TPaymentAddr1234567890abcdef1234", payment.GetProperty("address").GetString());
        // T156 — machine value; the label is the client's (07 §1.3).
        Assert.Equal("TRON", payment.GetProperty("network").GetString());
    }

    private async Task<(User Seller, Guid TransactionId, HttpClient Client)> SetUpConfirmReadyAsync(
        bool registerItem = true)
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        const string assetId = "27348562891";
        if (registerItem)
            _factory.SeedInventoryItem(seller.SteamId, assetId, "AK-47 | Redline");

        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id,
            targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.ACCEPTED,
            buyerId: buyer.Id,
            itemAssetId: assetId,
            buyerTradeUrl: TradeUrlFor(buyer.SteamId));

        return (seller, transactionId, BuildAuthenticatedClient(seller.Id, seller.SteamId));
    }

    private async Task<Guid> BuyerIdOfAsync(Guid transactionId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().SingleAsync(t => t.Id == transactionId)).BuyerId!.Value;
    }

    private async Task<User> UserByIdAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Set<User>().AsNoTracking().SingleAsync(u => u.Id == userId);
    }

    private async Task SeedPaymentAddressAsync(Guid transactionId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Set<Skinora.Transactions.Domain.Entities.PaymentAddress>().Add(
            new Skinora.Transactions.Domain.Entities.PaymentAddress
            {
                Id = Guid.NewGuid(),
                TransactionId = transactionId,
                Address = "TPaymentAddr1234567890abcdef1234",
                HdWalletIndex = 7,
                ExpectedAmount = 102m,
                ExpectedToken = Skinora.Shared.Enums.StablecoinType.USDT,
                MonitoringStatus = Skinora.Shared.Enums.MonitoringStatus.ACTIVE,
            });
        await db.SaveChangesAsync();
    }

    // ---------- T126: POST /transactions/:id/confirm-receipt (07 §7.6b) ----------

    [Fact]
    public async Task ConfirmReceipt_Unauthenticated_Returns_401()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsync(
            $"/api/v1/transactions/{Guid.NewGuid():D}/confirm-receipt", content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ConfirmReceipt_Happy_Path_Returns_200_With_ItemDelivered()
    {
        var (buyer, transactionId, client) = await SetUpConfirmReceiptAsync();

        var response = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-receipt", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        Assert.Equal("ITEM_DELIVERED", data.GetProperty("status").GetString());
        Assert.True(data.TryGetProperty("deliveryVerifiedAt", out _));
        // 07 §7.6b — the buyer's own confirmation is the whole evidence set here.
        Assert.Equal(
            new[] { "BUYER_CONFIRMED" },
            data.GetProperty("evidence").EnumerateArray().Select(e => e.GetString()).ToArray());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var persisted = db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().Single(t => t.Id == transactionId);
        Assert.Equal(Skinora.Shared.Enums.TransactionStatus.ITEM_DELIVERED, persisted.Status);
        Assert.NotNull(persisted.DeliveryVerifiedAt);
        Assert.Equal(Skinora.Shared.Enums.DeliveryEvidence.BUYER_CONFIRMED, persisted.DeliveryEvidence);
        // The realtime relay's producer (03 §3.5 step 9); ITEM_DELIVERED has no
        // inbox notification type of its own.
        Assert.NotEmpty(db.Set<OutboxMessage>().AsNoTracking().ToList());
        _ = buyer;
    }

    [Fact]
    public async Task ConfirmReceipt_Repeat_Is_Idempotent_And_Returns_200()
    {
        var (_, transactionId, client) = await SetUpConfirmReceiptAsync();

        var first = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-receipt", content: null);
        var second = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-receipt", content: null);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var firstData = (await first.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        var secondData = (await second.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        // Same answer, not a fresh one: the repeat must not re-stamp.
        Assert.Equal(
            firstData.GetProperty("deliveryVerifiedAt").GetString(),
            secondData.GetProperty("deliveryVerifiedAt").GetString());
    }

    [Fact]
    public async Task ConfirmReceipt_Seller_Calling_Returns_403_NotAParty()
    {
        var buyer = await _factory.CreateUserAsync();
        var seller = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED,
            buyerId: buyer.Id,
            buyerTradeUrl: TradeUrlFor(buyer.SteamId));

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-receipt", content: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("NOT_A_PARTY", body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task ConfirmReceipt_Before_Payment_Returns_409()
    {
        var buyer = await _factory.CreateUserAsync();
        var seller = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.SELLER_CONFIRMED,
            buyerId: buyer.Id,
            buyerTradeUrl: TradeUrlFor(buyer.SteamId));

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PostAsync(
            $"/api/v1/transactions/{transactionId:D}/confirm-receipt", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("INVALID_STATE_TRANSITION",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task ConfirmReceipt_Unknown_Transaction_Returns_404()
    {
        var buyer = await _factory.CreateUserAsync();

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PostAsync(
            $"/api/v1/transactions/{Guid.NewGuid():D}/confirm-receipt", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("TRANSACTION_NOT_FOUND",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    private async Task<(User Buyer, Guid TransactionId, HttpClient Client)> SetUpConfirmReceiptAsync()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id,
            targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED,
            buyerId: buyer.Id,
            buyerTradeUrl: TradeUrlFor(buyer.SteamId));

        return (buyer, transactionId, BuildAuthenticatedClient(buyer.Id, buyer.SteamId));
    }

    // ---------- T172g: PUT /transactions/:id/buyer-trade-url (07 §7.6c) ----------

    private static string TradeUrlWithToken(string steamId64, string token)
        => $"https://steamcommunity.com/tradeoffer/new/?partner={ulong.Parse(steamId64) - SteamId64ToId32Offset}&token={token}";

    [Fact]
    public async Task BuyerTradeUrl_Unauthenticated_Returns_401()
    {
        var client = _factory.CreateClient();
        var response = await client.PutAsJsonAsync(
            $"/api/v1/transactions/{Guid.NewGuid():D}/buyer-trade-url",
            new { tradeUrl = TradeUrlFor(SteamId) });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task BuyerTradeUrl_Happy_Path_Returns_200_And_Clears_The_Invalid_Stamp()
    {
        var (buyer, transactionId, client) = await SetUpBuyerTradeUrlAsync();

        var response = await client.PutAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/buyer-trade-url",
            new { tradeUrl = TradeUrlWithToken(buyer.SteamId, "NewTok02") });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        Assert.Equal("PAYMENT_RECEIVED", data.GetProperty("status").GetString());
        Assert.Equal(TradeUrlWithToken(buyer.SteamId, "NewTok02"), data.GetProperty("tradeUrl").GetString());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var persisted = db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
            .AsNoTracking().Single(t => t.Id == transactionId);
        Assert.Equal(TradeUrlWithToken(buyer.SteamId, "NewTok02"), persisted.BuyerTradeUrl);
        Assert.Null(persisted.BuyerTradeUrlInvalidSince);
        Assert.Null(persisted.BuyerTradeUrlInvalidNotifiedAt);
    }

    [Fact]
    public async Task BuyerTradeUrl_Seller_Calling_Returns_403_NotAParty()
    {
        var buyer = await _factory.CreateUserAsync();
        var seller = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED,
            buyerId: buyer.Id,
            buyerTradeUrl: TradeUrlFor(buyer.SteamId));

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.PutAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/buyer-trade-url",
            new { tradeUrl = TradeUrlFor(seller.SteamId) });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("NOT_A_PARTY", body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task BuyerTradeUrl_Completed_Transaction_Returns_409()
    {
        var buyer = await _factory.CreateUserAsync();
        var seller = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id, targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.COMPLETED,
            buyerId: buyer.Id,
            buyerTradeUrl: TradeUrlFor(buyer.SteamId));

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PutAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/buyer-trade-url",
            new { tradeUrl = TradeUrlWithToken(buyer.SteamId, "NewTok02") });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("INVALID_STATE_TRANSITION",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task BuyerTradeUrl_Malformed_Link_Returns_400_InvalidTradeUrl()
    {
        var (_, transactionId, client) = await SetUpBuyerTradeUrlAsync();

        var response = await client.PutAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/buyer-trade-url",
            new { tradeUrl = "https://example.com/not-a-trade-link" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("INVALID_TRADE_URL", body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task BuyerTradeUrl_Link_Of_Another_Account_Returns_422_InvalidTradeUrl()
    {
        var (_, transactionId, client) = await SetUpBuyerTradeUrlAsync();

        var response = await client.PutAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/buyer-trade-url",
            new { tradeUrl = TradeUrlWithToken("76561198000000555", "NewTok02") });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("INVALID_TRADE_URL", body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Detail_Shows_BuyerTradeUrlInvalidSince_To_The_Buyer()
    {
        var (_, transactionId, client) = await SetUpBuyerTradeUrlAsync();

        var response = await client.GetAsync($"/api/v1/transactions/{transactionId:D}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("data");
        Assert.True(data.TryGetProperty("buyerTradeUrlInvalidSince", out _));
    }

    private async Task<(User Buyer, Guid TransactionId, HttpClient Client)> SetUpBuyerTradeUrlAsync()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id,
            targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED,
            buyerId: buyer.Id,
            buyerTradeUrl: TradeUrlFor(buyer.SteamId));

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var transaction = db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
                .Single(t => t.Id == transactionId);
            transaction.BuyerTradeUrlInvalidSince = DateTime.UtcNow.AddMinutes(-30);
            transaction.BuyerTradeUrlInvalidNotifiedAt = DateTime.UtcNow.AddMinutes(-30);
            await db.SaveChangesAsync();
        }

        return (buyer, transactionId, BuildAuthenticatedClient(buyer.Id, buyer.SteamId));
    }

    // ---------- T51: POST /transactions/:id/cancel (07 §7.7) ----------

    [Fact]
    public async Task Cancel_Unauthenticated_Returns_401()
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{Guid.NewGuid():D}/cancel",
            new { reason = "Yeterince uzun bir iptal sebebi" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Cancel_Happy_Path_Returns_200_And_Persists_CancelledSeller()
    {
        var seller = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(seller.Id);

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/cancel",
            new { reason = "Bu işlemi sonlandırmak istiyorum" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal("CANCELLED_SELLER", data.GetProperty("status").GetString());
        Assert.False(data.GetProperty("paymentRefunded").GetBoolean());
        // v3.0 — itemReturned was dropped from the response: the platform never
        // holds the item, so a cancellation can only move money (07 §7.7, 02 §9).
        Assert.False(data.TryGetProperty("itemReturned", out _));

        // Outbox row written in the same SaveChanges (TransactionCancelledEvent).
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.NotEmpty(db.Set<OutboxMessage>().AsNoTracking().ToList());
    }

    [Fact]
    public async Task Cancel_Non_Party_Returns_403()
    {
        var seller = await _factory.CreateUserAsync();
        var stranger = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(seller.Id);

        var client = BuildAuthenticatedClient(stranger.Id, stranger.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/cancel",
            new { reason = "Bu işlem benim değil ama deniyorum" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("NOT_A_PARTY",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Cancel_Reason_Too_Short_Returns_400_Validation()
    {
        var seller = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(seller.Id);

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/cancel",
            new { reason = "kısa" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("CANCEL_REASON_REQUIRED",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Cancel_Post_Payment_By_Buyer_Returns_422_PaymentAlreadySent()
    {
        // 07 §7.7 (v3.0) — post-payment cancel is asymmetric: 422 is the BUYER's
        // answer. The seller may still back out (covered below).
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id,
            targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED,
            buyerId: buyer.Id);

        var client = BuildAuthenticatedClient(buyer.Id, buyer.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/cancel",
            new { reason = "Ödeme sonrası iptal denemesi" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("PAYMENT_ALREADY_SENT",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Cancel_Post_Payment_By_Seller_Returns_200_And_Refunds_Buyer()
    {
        var seller = await _factory.CreateUserAsync();
        var buyer = await _factory.CreateUserAsync();
        var transactionId = await _factory.SeedTransactionAsync(
            seller.Id,
            targetBuyerSteamId: buyer.SteamId,
            status: Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED,
            buyerId: buyer.Id);

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{transactionId:D}/cancel",
            new { reason = "Item göndermekten vazgeçtim" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var data = body.GetProperty("data");
        Assert.Equal("CANCELLED_SELLER", data.GetProperty("status").GetString());
        Assert.True(data.GetProperty("paymentRefunded").GetBoolean());
    }

    [Fact]
    public async Task Cancel_Not_Found_Returns_404()
    {
        var seller = await _factory.CreateUserAsync();

        var client = BuildAuthenticatedClient(seller.Id, seller.SteamId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/transactions/{Guid.NewGuid():D}/cancel",
            new { reason = "Geçersiz transaction id testi" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("TRANSACTION_NOT_FOUND",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Create_Eligibility_Fail_Returns_422()
    {
        // No MA → eligibility fails with MOBILE_AUTHENTICATOR_REQUIRED.
        var user = await _factory.CreateUserAsync(u =>
        {
            u.MobileAuthenticatorVerified = false;
            u.WalletAddresses.Add(UserWalletAddress.For(BlockchainNetwork.TRON, WalletAddressType.PAYOUT, ValidWallet));
        });

        var client = BuildAuthenticatedClient(user.Id, user.SteamId);
        var request = new
        {
            itemAssetId = "27348562891",
            stablecoin = "USDT",
            price = "100.00",
            paymentTimeoutHours = 24,
            buyerIdentificationMethod = "STEAM_ID",
            buyerSteamId = "76561198000000999",
        };

        var response = await client.PostAsJsonAsync("/api/v1/transactions", request);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("MOBILE_AUTHENTICATOR_REQUIRED",
            body.GetProperty("error").GetProperty("code").GetString());
    }

    // ---------- helpers ----------

    private HttpClient BuildAuthenticatedClient(Guid userId, string steamId)
    {
        var token = IssueAccessToken(userId, steamId);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static string IssueAccessToken(Guid userId, string steamId)
    {
        var handler = new JwtSecurityTokenHandler();
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSecret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = TestIssuer,
            Audience = TestAudience,
            Subject = new ClaimsIdentity(new[]
            {
                new Claim(AuthClaimTypes.UserId, userId.ToString()),
                new Claim(AuthClaimTypes.SteamId, steamId),
                new Claim(AuthClaimTypes.Role, AuthRoles.User),
            }),
            Expires = DateTime.UtcNow.AddMinutes(15),
            SigningCredentials = creds,
        };
        return handler.WriteToken(handler.CreateToken(descriptor));
    }

    private sealed class NoopBackgroundJobScheduler : IBackgroundJobScheduler
    {
        public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay)
            => Guid.NewGuid().ToString("N");
        public string Enqueue<T>(Expression<Action<T>> methodCall)
            => Guid.NewGuid().ToString("N");
        public bool Delete(string jobId) => true;
        public void AddOrUpdateRecurring<T>(
            string jobId, Expression<Action<T>> methodCall, string cronExpression)
        { }
    }

    /// <summary>
    /// In-process replacement for <see cref="ISteamInventoryReader"/>. Tests
    /// register tradeable items via <see cref="Register"/>; an unregistered
    /// asset reads as "inventory readable, asset absent" so the controller
    /// maps to <c>ITEM_NOT_IN_INVENTORY</c>. T121 — set
    /// <see cref="ForcedVisibility"/> to exercise the two non-readable
    /// outcomes (08 §2.3), which map to different responses.
    /// </summary>
    private sealed class FakeSteamInventoryReader : ISteamInventoryReader
    {
        private readonly Dictionary<(string steamId, string assetId), InventoryItemSnapshot> _items = [];

        public InventoryVisibility? ForcedVisibility { get; set; }

        /// <summary>
        /// P2P-InventoryUnauthorizedMapping — the item read answers Steam's 401
        /// (<see cref="InventoryLookupResult.NoInventory"/>).
        /// </summary>
        public bool ForcedNoInventory { get; set; }

        /// <summary>T228 — the item read answers <see cref="InventoryLookupResult.Incomplete"/>.</summary>
        public bool ForcedIncomplete { get; set; }

        /// <summary>
        /// T172g — the item carries a synthetic Item Certificate (itemid = asset
        /// id) unless <paramref name="untraceable"/>, so listing and
        /// confirm-ready find the trace they require (owner decision S2).
        /// </summary>
        public void Register(string steamId, string assetId, string name, bool untraceable = false)
            => _items[(steamId, assetId)] = new InventoryItemSnapshot(
                AssetId: assetId,
                ClassId: "test-class",
                InstanceId: "test-instance",
                Name: name,
                MarketHashName: name,
                IconUrl: null,
                Exterior: null,
                Type: null,
                InspectLink: null,
                IsTradeable: true)
            {
                AssetProperties = untraceable
                    ? []
                    : [new InventoryAssetProperty(
                        ItemCertificateDecoder.CertificatePropertyId, "Item Certificate", null, null,
                        Skinora.Shared.Tests.TestSupport.ItemCertificateBuilder.ForAsset(assetId))],
            };

        /// <summary>
        /// T172g — the buyer's partner-inventory read at confirm-ready. Default:
        /// read, trace absent (a clean baseline).
        /// </summary>
        public PartnerTraceReadOutcome PartnerOutcome { get; set; } = PartnerTraceReadOutcome.Read;

        /// <summary>T172g — copies of the trace already in the buyer's context 16 at baseline.</summary>
        public int PartnerContext16Matches { get; set; }

        public Task<PartnerTraceReadResult> ReadPartnerTraceAsync(
            string steamId64, string tradeToken, string traceKey, CancellationToken cancellationToken)
            => Task.FromResult(PartnerOutcome switch
            {
                PartnerTraceReadOutcome.InvalidLink => PartnerTraceReadResult.InvalidLink("TRADE_LINK_INVALID"),
                PartnerTraceReadOutcome.Unreadable => PartnerTraceReadResult.Unreadable("STEAM_UNAVAILABLE"),
                _ => PartnerTraceReadResult.Read(
                    [.. Enumerable.Range(0, PartnerContext16Matches).Select(i => $"16{i}")], []),
            });

        /// <summary>
        /// T123 — forces the buyer-baseline capture to a non-readable outcome
        /// independently of <see cref="ForcedVisibility"/>: the seller's
        /// inventory and the buyer's are different people's profiles, and
        /// 03 §2.3 requires an unreadable BUYER inventory to be non-blocking.
        /// </summary>
        public InventoryVisibility? ForcedBaselineVisibility { get; set; }

        /// <summary>T123 — freshness of each item read, in order (07 §7.6a).</summary>
        public List<InventoryReadFreshness> ItemReadFreshness { get; } = [];

        public Task<InventoryLookupResult> GetItemAsync(
            string steamId64, string itemAssetId,
            InventoryReadFreshness freshness, CancellationToken cancellationToken)
        {
            ItemReadFreshness.Add(freshness);

            if (ForcedNoInventory)
                return Task.FromResult(InventoryLookupResult.NoInventory);
            if (ForcedIncomplete)
                return Task.FromResult(InventoryLookupResult.Incomplete);
            if (ForcedVisibility is InventoryVisibility.Private)
                return Task.FromResult(InventoryLookupResult.Private);
            if (ForcedVisibility is InventoryVisibility.Unavailable)
                return Task.FromResult(InventoryLookupResult.Unavailable);

            return Task.FromResult(_items.TryGetValue((steamId64, itemAssetId), out var item)
                ? InventoryLookupResult.Found(item)
                : InventoryLookupResult.NotFound);
        }

        public Task<InventoryClassBaselineResult> CaptureClassBaselineAsync(
            string steamId64, string classId, string? instanceId,
            InventoryReadFreshness freshness, CancellationToken cancellationToken)
        {
            if (ForcedBaselineVisibility is InventoryVisibility.Private)
                return Task.FromResult(InventoryClassBaselineResult.Private);
            if (ForcedBaselineVisibility is InventoryVisibility.Unavailable)
                return Task.FromResult(InventoryClassBaselineResult.Unavailable);

            var assets = _items
                .Where(kv => kv.Key.steamId == steamId64
                    && string.Equals(kv.Value.ClassId, classId, StringComparison.Ordinal)
                    && (instanceId is null
                        || string.Equals(kv.Value.InstanceId, instanceId, StringComparison.Ordinal)))
                .Select(kv => new InventoryClassAsset(kv.Value.AssetId, kv.Value.AssetProperties))
                .OrderBy(a => a.AssetId, StringComparer.Ordinal)
                .ToList();

            var inventoryClassIds = _items
                .Where(kv => kv.Key.steamId == steamId64)
                .Select(kv => kv.Value.ClassId)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            return Task.FromResult(
                InventoryClassBaselineResult.Captured(assets, inventoryClassIds));
        }

        /// <summary>T130 — inventory-wide projection of the same registry.</summary>
        public Task<InventoryFingerprintResult> CaptureInventoryFingerprintAsync(
            string steamId64,
            InventoryReadFreshness freshness,
            CancellationToken cancellationToken)
        {
            if (ForcedBaselineVisibility is InventoryVisibility.Private)
                return Task.FromResult(InventoryFingerprintResult.Private);
            if (ForcedBaselineVisibility is InventoryVisibility.Unavailable)
                return Task.FromResult(InventoryFingerprintResult.Unavailable);

            var assets = _items
                .Where(kv => kv.Key.steamId == steamId64)
                .Select(kv => new InventoryFingerprintEntry(
                    kv.Value.AssetId, kv.Value.ClassId, kv.Value.InstanceId, kv.Value.Name))
                .OrderBy(a => a.AssetId, StringComparer.Ordinal)
                .ToList();

            return Task.FromResult(InventoryFingerprintResult.Captured(assets));
        }
    }

    public sealed class Factory : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection _connection;
        private readonly FakeSteamInventoryReader _inventory = new();
        private int _userSuffix;

        /// <summary>
        /// T119a — buyer Mobile Authenticator probe (07 §7.6 md.3). Defaults to
        /// "Steam reachable, MA active"; individual tests flip it and reset it in
        /// a finally block. Reuses the U17 endpoint tests' stub — one shape for
        /// the whole <see cref="ITradeHoldChecker"/> seam.
        /// </summary>
        public AccountSettingsEndpointTests.ConfigurableTradeHoldStub TradeHold { get; } = new();

        /// <summary>
        /// 08 §2.2a — buyer/seller limited-account probe. Defaults to "reachable,
        /// not limited"; tests flip it and reset it in a finally block. Without
        /// this swap the registered HttpSteamAccountLimitedClient would reach for
        /// a sidecar this host never configures, fail closed, and turn every
        /// create/accept/confirm-ready into a 403 or 503.
        /// </summary>
        public AccountSettingsEndpointTests.ConfigurableAccountLimitedStub AccountLimited { get; } = new();

        public Factory()
        {
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
        }

        public void SeedInventoryItem(string steamId, string assetId, string name, bool untraceable = false)
            => _inventory.Register(steamId, assetId, name, untraceable);

        /// <summary>T172g — the buyer's partner-inventory outcome at confirm-ready (tests reset it in finally).</summary>
        public PartnerTraceReadOutcome PartnerOutcome
        {
            get => _inventory.PartnerOutcome;
            set => _inventory.PartnerOutcome = value;
        }

        /// <summary>
        /// T121 — forces the seller's inventory read to a non-readable 08 §2.3
        /// outcome. Defaults to <c>null</c> (readable); tests that flip it reset
        /// it in a finally block, matching the <see cref="TradeHold"/> stub's
        /// convention.
        /// </summary>
        public InventoryVisibility? InventoryVisibilityOverride
        {
            get => _inventory.ForcedVisibility;
            set => _inventory.ForcedVisibility = value;
        }

        /// <summary>
        /// P2P-InventoryUnauthorizedMapping — makes the seller's item read answer
        /// Steam's 401. Tests that flip it reset it in a finally block.
        /// </summary>
        public bool InventoryMissingOverride
        {
            get => _inventory.ForcedNoInventory;
            set => _inventory.ForcedNoInventory = value;
        }

        /// <summary>T228 — Steam's list for the seller comes back incomplete; reset in a finally block.</summary>
        public bool InventoryIncompleteOverride
        {
            get => _inventory.ForcedIncomplete;
            set => _inventory.ForcedIncomplete = value;
        }

        /// <summary>
        /// T123 — forces the BUYER-baseline capture to a non-readable outcome,
        /// separately from <see cref="InventoryVisibilityOverride"/>: they are
        /// two different people's profiles, and 03 §2.3 requires an unreadable
        /// buyer inventory to be non-blocking.
        /// </summary>
        public InventoryVisibility? BaselineVisibilityOverride
        {
            get => _inventory.ForcedBaselineVisibility;
            set => _inventory.ForcedBaselineVisibility = value;
        }

        public async Task ConfigureSettingAsync(string key, string value)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var existing = db.Set<Skinora.Platform.Domain.Entities.SystemSetting>()
                .FirstOrDefault(s => s.Key == key);
            if (existing is null)
            {
                db.Set<Skinora.Platform.Domain.Entities.SystemSetting>().Add(
                    new Skinora.Platform.Domain.Entities.SystemSetting
                    {
                        Id = Guid.NewGuid(),
                        Key = key,
                        Value = value,
                        IsConfigured = true,
                        DataType = "string",
                        Category = "Test",
                    });
            }
            else
            {
                existing.Value = value;
                existing.IsConfigured = true;
            }
            await db.SaveChangesAsync();
        }

        public async Task<Guid> SeedTransactionAsync(
            Guid sellerId,
            string? targetBuyerSteamId = null,
            Skinora.Shared.Enums.TransactionStatus status = Skinora.Shared.Enums.TransactionStatus.CREATED,
            Guid? buyerId = null,
            // T123 — confirm-ready re-reads the listed asset, so a test that
            // drives it has to pin the id it registered in the fake inventory.
            string? itemAssetId = null,
            string? buyerTradeUrl = null,
            // T147 — the networks the listing accepts (one option row each).
            BlockchainNetwork[]? networks = null)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var nowUtc = DateTime.UtcNow;
            var isCancelled =
                status is Skinora.Shared.Enums.TransactionStatus.CANCELLED_TIMEOUT
                    or Skinora.Shared.Enums.TransactionStatus.CANCELLED_SELLER
                    or Skinora.Shared.Enums.TransactionStatus.CANCELLED_BUYER
                    or Skinora.Shared.Enums.TransactionStatus.CANCELLED_ADMIN;
            var transaction = new Skinora.Transactions.Domain.Entities.Transaction
            {
                Id = Guid.NewGuid(),
                Status = status,
                SellerId = sellerId,
                BuyerIdentificationMethod = Skinora.Shared.Enums.BuyerIdentificationMethod.STEAM_ID,
                // CK_Transactions_BuyerMethod_SteamId: STEAM_ID method requires
                // TargetBuyerSteamId NOT NULL. Tests that don't care about a
                // specific buyer pass an arbitrary non-matching ID.
                TargetBuyerSteamId = targetBuyerSteamId ?? "76561198999999999",
                BuyerId = buyerId,
                // Required from BuyerAccept onwards (06 §3.5) and read by the
                // refund path when a post-payment cancel unwinds the escrow.
                BuyerRefundAddress = buyerId is null ? null : ValidWallet,
                // T119a — same 06 §3.5 bracket: NOT NULL once a buyer exists.
                BuyerTradeUrl = buyerId is null ? null : (buyerTradeUrl ?? TradeUrlFor(SteamId)),
                // 06 §3.5 — NOT NULL from ACCEPTED onwards. Restricted to the
                // post-accept forward states so the CREATED/FLAGGED fixtures
                // keep their existing shape.
                AcceptedAt = status is Skinora.Shared.Enums.TransactionStatus.ACCEPTED
                    or Skinora.Shared.Enums.TransactionStatus.SELLER_CONFIRMED
                    or Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED
                    or Skinora.Shared.Enums.TransactionStatus.ITEM_DELIVERED
                    or Skinora.Shared.Enums.TransactionStatus.COMPLETED
                    ? nowUtc.AddMinutes(-5)
                    : null,
                // T147 — CK_Transactions_Network_Accepted: an accepted row has
                // its network.
                Network = status is Skinora.Shared.Enums.TransactionStatus.ACCEPTED
                    or Skinora.Shared.Enums.TransactionStatus.SELLER_CONFIRMED
                    or Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED
                    or Skinora.Shared.Enums.TransactionStatus.ITEM_DELIVERED
                    or Skinora.Shared.Enums.TransactionStatus.COMPLETED
                    ? Skinora.Shared.Enums.BlockchainNetwork.TRON
                    : null,
                SellerConfirmDeadline = status == Skinora.Shared.Enums.TransactionStatus.ACCEPTED
                    ? nowUtc.AddHours(1)
                    : null,
                PaymentReceivedAt =
                    status is Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED
                        or Skinora.Shared.Enums.TransactionStatus.ITEM_DELIVERED
                        or Skinora.Shared.Enums.TransactionStatus.COMPLETED
                        ? DateTime.UtcNow.AddMinutes(-5)
                        : null,
                ItemAssetId = itemAssetId ?? Guid.NewGuid().ToString("N")[..12],
                // T172g — a listing records the trace of the asset it listed
                // (the same synthetic certificate SeedInventoryItem registers);
                // confirm-ready refuses a row without one (owner decision S2).
                ItemTraceKey = itemAssetId is not null && ulong.TryParse(itemAssetId, out _)
                    ? Skinora.Shared.Tests.TestSupport.ItemCertificateBuilder.TraceKeyFor()
                    : null,
                ItemClassId = "abc-class",
                ItemName = "AK-47 | Redline",
                StablecoinType = Skinora.Shared.Enums.StablecoinType.USDT,
                Price = 100m,
                CommissionRate = 0.02m,
                CommissionAmount = 2m,
                TotalAmount = 102m,
                SellerPayoutAddress = ValidWallet,
                // T147 — every listing has its accepted networks; acceptance
                // reads the chosen one's payout snapshot from here.
                NetworkOptions = (networks ?? [BlockchainNetwork.TRON])
                    .Select(n => new TransactionNetworkOption
                    {
                        Id = Guid.NewGuid(),
                        Network = n,
                        SellerPayoutAddress = n == BlockchainNetwork.TRON
                            ? ValidWallet
                            : "0x5aaeb6053f3e94c9b9a09f33669435e7ef1beaed",
                        CreatedAt = nowUtc,
                    })
                    .ToList(),
                PaymentTimeoutMinutes = 1440,
                AcceptDeadline = status == Skinora.Shared.Enums.TransactionStatus.CREATED
                    ? nowUtc.AddHours(1)
                    : null,
                // CK_Transactions_Cancel — CANCELLED_* requires the trio
                // {CancelledBy, CancelReason, CancelledAt} NOT NULL.
                CancelledAt = isCancelled ? nowUtc.AddMinutes(-1) : null,
                CancelledBy = isCancelled ? Skinora.Shared.Enums.CancelledByType.BUYER : null,
                CancelReason = isCancelled ? "Test iptal sebebi (>=10 char)" : null,
                CompletedAt = status == Skinora.Shared.Enums.TransactionStatus.COMPLETED
                    ? nowUtc.AddMinutes(-1)
                    : null,
                // T126 — 06 §3.5 brackets SellerReadyConfirmedAt exactly like
                // AcceptedAt one state later, and the DeliverItem guard reads it
                // through HasFieldsForSellerConfirmed(). A PAYMENT_RECEIVED
                // fixture without it could never deliver.
                SellerReadyConfirmedAt = status is Skinora.Shared.Enums.TransactionStatus.SELLER_CONFIRMED
                    or Skinora.Shared.Enums.TransactionStatus.PAYMENT_RECEIVED
                    or Skinora.Shared.Enums.TransactionStatus.ITEM_DELIVERED
                    or Skinora.Shared.Enums.TransactionStatus.COMPLETED
                    ? nowUtc.AddMinutes(-4)
                    : null,
                // The trail a delivered transaction necessarily carries: the
                // DeliverItem guard requires DeliveryVerifiedAt and its OnEntry
                // stamps ItemDeliveredAt.
                DeliveryVerifiedAt = status is Skinora.Shared.Enums.TransactionStatus.ITEM_DELIVERED
                    or Skinora.Shared.Enums.TransactionStatus.COMPLETED
                    ? nowUtc.AddMinutes(-2)
                    : null,
                ItemDeliveredAt = status is Skinora.Shared.Enums.TransactionStatus.ITEM_DELIVERED
                    or Skinora.Shared.Enums.TransactionStatus.COMPLETED
                    ? nowUtc.AddMinutes(-2)
                    : null,
            };
            db.Set<Skinora.Transactions.Domain.Entities.Transaction>().Add(transaction);
            await db.SaveChangesAsync();
            return transaction.Id;
        }

        public async Task<User> CreateUserAsync(Action<User>? customize = null)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var suffix = Interlocked.Increment(ref _userSuffix);
            var user = new User
            {
                Id = Guid.NewGuid(),
                // T166 — TosAcceptanceGateFilter rejects an account without both
                // stamps; endpoint tests act as an account that has accepted.
                TosAcceptedVersion = "1.0",
                TosAcceptedAt = DateTime.UtcNow,
                AgeConfirmedAt = DateTime.UtcNow,
                // T172i — 19 digits for every suffix up to 999999: the old
                // `{SteamId}{suffix:D2}` grew to 20 digits at the 100th user of
                // the class and overflowed `ulong` in TradeUrlFor.
                SteamId = $"{SteamId[..^4]}{suffix:D6}",
                SteamDisplayName = "Tester",
                PreferredLanguage = "en",
                CreatedAt = DateTime.UtcNow.AddDays(-200),
                // 08 §2.2a — the column production fills from the Steam login
                // (`GetPlayerSummaries.timecreated`). These users are inserted
                // straight into the database, so that path never runs; leaving
                // it null makes every gate answer "trade eligibility unknown"
                // and fail closed, which turns the whole class into 503s for a
                // reason none of these cases is about. Far past Steam's 15-day
                // wait on purpose — the threshold itself is pinned in unit
                // tests, and no endpoint case here should measure it by accident.
                SteamAccountCreatedAt = DateTime.UtcNow.AddDays(-400),
            };
            customize?.Invoke(user);
            db.Set<User>().Add(user);
            await db.SaveChangesAsync();
            return user;
        }

        public void Reset()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // WP15 — TransactionHistory (IAppendOnly; FK→Transaction/User = NO
            // ACTION, 06 §3.6) must be cleared before its parents. ExecuteDelete
            // bypasses the EnforceAppendOnly guard the ChangeTracker path enforces.
            db.Set<Skinora.Transactions.Domain.Entities.TransactionHistory>().ExecuteDelete();
            // T123 — same class of dependency, same reason: PaymentAddress FKs
            // to Transaction with NO ACTION, so a leftover row makes the next
            // Reset() fail on "FOREIGN KEY constraint failed" and takes the
            // whole class down with it. IgnoreQueryFilters + ExecuteDelete
            // because the entity is ISoftDeletable: RemoveRange would only
            // stamp IsDeleted and the row would still hold the FK.
            db.Set<Skinora.Transactions.Domain.Entities.PaymentAddress>()
                .IgnoreQueryFilters().ExecuteDelete();
            // T147 — option rows FK to Transaction (NO ACTION) and are
            // append-only, so they go through ExecuteDelete too.
            db.Set<TransactionNetworkOption>().ExecuteDelete();
            // T172g — partner-inventory observations FK to Transaction and
            // are append-only: the confirm-ready baseline writes one, and a
            // leftover row fails the next Reset() for the whole class.
            db.Set<PartnerInventoryObservation>().ExecuteDelete();
            db.Set<OutboxMessage>().RemoveRange(db.Set<OutboxMessage>());
            db.Set<Skinora.Transactions.Domain.Entities.Transaction>()
                .RemoveRange(db.Set<Skinora.Transactions.Domain.Entities.Transaction>());
            var seedIds = new[] { Skinora.Shared.Domain.Seed.SeedConstants.SystemUserId };
            // T146 — saved addresses reference Users (FK); remove them first.
            db.Set<UserWalletAddress>().RemoveRange(db.Set<UserWalletAddress>());
            db.Set<User>().RemoveRange(db.Set<User>().Where(u => !seedIds.Contains(u.Id)));
            db.Set<Skinora.Platform.Domain.Entities.SystemSetting>()
                .RemoveRange(db.Set<Skinora.Platform.Domain.Entities.SystemSetting>());
            db.SaveChanges();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Server=(local);Database=SkinoraTest;Integrated Security=true;TrustServerCertificate=true");
            builder.UseSetting("Hangfire:DashboardEnabled", "false");

            builder.UseSetting("Jwt:Secret", TestSecret);
            builder.UseSetting("Jwt:Issuer", TestIssuer);
            builder.UseSetting("Jwt:Audience", TestAudience);
            builder.UseSetting("Jwt:AccessTokenExpiryMinutes", "15");
            builder.UseSetting("Jwt:RefreshTokenExpiryDays", "7");
            builder.UseSetting("Jwt:PreviousSecret", "");

            builder.UseSetting("SteamOpenId:Realm", "https://skinora.test");
            builder.UseSetting("SteamOpenId:ReturnToUrl",
                "https://skinora.test/api/v1/auth/steam/callback");
            builder.UseSetting("SteamOpenId:FrontendCallbackUrl",
                "https://localhost:3000/auth/callback");
            builder.UseSetting("SteamOpenId:DefaultReturnPath", "/dashboard");
            builder.UseSetting("SteamOpenId:WebApiKey", "");

            builder.ConfigureServices(services =>
            {
                var efDescriptors = services
                    .Where(d =>
                        d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                        d.ServiceType == typeof(DbContextOptions) ||
                        d.ServiceType == typeof(AppDbContext) ||
                        (d.ServiceType.IsGenericType &&
                         d.ServiceType.Name.StartsWith("IDbContextOptionsConfiguration")) ||
                        (d.ServiceType.Namespace?.StartsWith("Microsoft.EntityFrameworkCore",
                            StringComparison.Ordinal) ?? false))
                    .ToList();
                foreach (var d in efDescriptors) services.Remove(d);

                services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));

                var hangfireDescriptors = services
                    .Where(d =>
                        (d.ServiceType.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false) ||
                        (d.ImplementationType?.Namespace?.StartsWith("Hangfire", StringComparison.Ordinal) ?? false) ||
                        (d.ImplementationFactory?.Method.DeclaringType?.Assembly.GetName().Name?
                            .StartsWith("Hangfire", StringComparison.Ordinal) ?? false))
                    .ToList();
                foreach (var d in hangfireDescriptors) services.Remove(d);

                var startupHookDescriptors = services
                    .Where(d =>
                        d.ImplementationType == typeof(OutboxStartupHook) ||
                        d.ImplementationType == typeof(SettingsBootstrapHook))
                    .ToList();
                foreach (var d in startupHookDescriptors) services.Remove(d);

                services.RemoveAll<IBackgroundJobScheduler>();
                services.AddSingleton<IBackgroundJobScheduler, NoopBackgroundJobScheduler>();

                services.RemoveAll<IDistributedLockProvider>();
                services.AddSingleton<IDistributedLockProvider, InMemoryDistributedLockProvider>();

                var healthCheckDescriptors = services
                    .Where(d => d.ServiceType.FullName?.Contains("HealthCheck",
                        StringComparison.Ordinal) == true)
                    .ToList();
                foreach (var d in healthCheckDescriptors) services.Remove(d);
                services.AddHealthChecks();

                services.RemoveAll<IRateLimiterStore>();
                services.AddSingleton<IRateLimiterStore, InMemoryRateLimiterStore>();

                services.RemoveAll<IRefreshTokenCache>();
                services.AddSingleton<IRefreshTokenCache, NullRefreshTokenCache>();

                // T45 — replace the Steam inventory stub with the in-test fake
                // so the seller's items are predictable from test code.
                services.RemoveAll<ISteamInventoryReader>();
                services.AddSingleton<ISteamInventoryReader>(_inventory);

                // T119a — the accept endpoint now probes the buyer's Mobile
                // Authenticator live (07 §7.6). Without this swap the registered
                // HttpSteamTradeHoldClient would try to reach a sidecar this host
                // never configures, fail closed, and turn every accept into a 503.
                services.RemoveAll<ITradeHoldChecker>();
                services.AddSingleton<ITradeHoldChecker>(TradeHold);

                // 08 §2.2a — same reasoning one condition over: the gates now
                // also ask whether the account may trade at all.
                services.RemoveAll<ISteamAccountLimitedProbe>();
                services.AddSingleton<ISteamAccountLimitedProbe>(AccountLimited);

                // T149 — the real quote service and the real seeded settings,
                // but TRON's sweep estimate from a fixed stand-in instead of a
                // sidecar this host never runs: 8,441,349 SUN at TRX 0.34 →
                // CEIL₂(2.870059 × 1.007) = 2.90 (02 §5 example).
                services.RemoveAll<Skinora.Transactions.Application.GasFee.INetworkFeeQuoteService>();
                services.AddScoped<Skinora.Transactions.Application.GasFee.INetworkFeeQuoteService>(sp =>
                    new Skinora.Transactions.Application.GasFee.NetworkFeeQuoteService(
                        new FakeBlockchainServiceRegistry().With(
                            BlockchainNetwork.TRON, gasFee: new FixedSweepEstimator()),
                        sp.GetRequiredService<Skinora.Transactions.Application.Networks.IBlockchainNetworkSettingsProvider>(),
                        sp.GetRequiredService<Skinora.Transactions.Application.GasFee.SweepCostEstimateCache>(),
                        Microsoft.Extensions.Logging.Abstractions.NullLogger<
                            Skinora.Transactions.Application.GasFee.NetworkFeeQuoteService>.Instance));
            });
        }

        /// <summary>T149 — TRON's sweep cost as the sidecar would quote it today.</summary>
        private sealed class FixedSweepEstimator : Skinora.Transactions.Application.GasFee.IGasFeeEstimator
        {
            public Task<decimal?> EstimateFeeUsdtAsync(
                Skinora.Transactions.Application.GasFee.GasFeeEstimateRequest request,
                CancellationToken cancellationToken) => Task.FromResult<decimal?>(null);

            public Task<Skinora.Transactions.Application.GasFee.SweepCostEstimate?> EstimateSweepCostAsync(
                StablecoinType token, CancellationToken cancellationToken) =>
                Task.FromResult<Skinora.Transactions.Application.GasFee.SweepCostEstimate?>(
                    new(8_441_349, 0.34m));
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = base.CreateHost(builder);
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.EnsureCreated();
            return host;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) _connection.Dispose();
        }
    }
}
