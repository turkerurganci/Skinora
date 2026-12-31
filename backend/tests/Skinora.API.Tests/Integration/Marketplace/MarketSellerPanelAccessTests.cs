using System.Linq.Expressions;
using System.Net;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Skinora.Auth.Application.ReAuthentication;
using Skinora.Marketplace.Application.Listings;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.BackgroundJobs;
using Skinora.Shared.Enums;
using Skinora.Shared.Events;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>
/// T191 (8, 10) — who may use MK9–MK11, MK13, MK14, MK17 and MK18, the HTTP form of their
/// refusals (07 §13.1, §13.6), and what U3 says (07 §13.9).
/// </summary>
public class MarketSellerPanelAccessTests : MarketReadTestBase
{
    private const string NewAddress = "0x5aAeb6053F3E94C9b9A09f33669435E7Ef1BeAed";

    private readonly SellingStandIns _steam = new();
    private readonly Mock<IBackgroundJobScheduler> _scheduler = new();
    private User _seller = null!;
    private MarketplaceListing _listing = null!;

    /// <summary>Name, served while closed ("Kapalı pazar yeri"), served to a suspended seller ("Askıdaki oturum"); 07 §13.1.</summary>
    public static TheoryData<string, bool, bool> Seven => new()
    {
        { "prices", false, false },
        { "extend", false, false },
        { "remove", true, false },
        { "overview", true, true },
        { "own listings", true, true },
        { "availability", false, false },
        { "reopen selling", false, false },
    };

    protected override void Configure(IServiceCollection services)
    {
        _steam.Register(services);
        services.RemoveAll<IReAuthTokenValidator>();
        services.AddSingleton<IReAuthTokenValidator>(new AnyToken());
        services.RemoveAll<IBackgroundJobScheduler>();
        services.AddSingleton(_scheduler.Object);
    }

    /// <summary>Tokens live in Redis, which these tests do not have: the header is the user's id.</summary>
    private sealed class AnyToken : IReAuthTokenValidator
    {
        public Task<ReAuthTokenPayload?> ValidateAsync(string? tokenHeaderValue, CancellationToken cancellationToken) =>
            Task.FromResult(Guid.TryParse(tokenHeaderValue, out var userId) ? new ReAuthTokenPayload(userId, "") : null);
    }

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        // Hidden for a reason only the seller lifts, so MK18 would ask Steam.
        _seller = await MarketplaceSeed.SellerAsync(context, account: a =>
        {
            (a.InventoryPrivateSince, a.InventoryPrivatePeriodId) = (DateTime.UtcNow.AddHours(-1), Guid.NewGuid());
            (a.NoResponseSince, a.NoResponsePeriodId) = (DateTime.UtcNow.AddHours(-1), Guid.NewGuid());
        });
        var product = MarketplaceSeed.Product();
        _listing = MarketplaceSeed.Listing(_seller, product);
        context.AddRange(product, _listing);
        await context.SaveChangesAsync();
        _steam.Items[_seller.Id] = [SellingStandIns.Item(_listing.ItemAssetId)];
    }

    private Task<Answer> AskAsync(string endpoint, Guid? userId) => endpoint switch
    {
        "prices" => SendAsync(HttpMethod.Put, "market/listings/prices", new
        {
            preview = false,
            mode = "SET",
            items = new[] { new { listingId = _listing.Id, price = "60.00", expectedPrice = "50.00" } },
        }, userId),
        "extend" => SendAsync(HttpMethod.Post, "market/listings/extend", new { all = true }, userId),
        "remove" => SendAsync(HttpMethod.Delete, $"market/listings/{_listing.Id}", null, userId),
        "overview" => GetAsync("market/selling", userId: userId),
        "own listings" => GetAsync("market/selling/listings", userId: userId),
        "availability" => SendAsync(HttpMethod.Put, "market/selling/availability", new { isSelling = false }, userId),
        _ => SendAsync(HttpMethod.Post, "market/selling/reopen", null, userId),
    };

    private Task ChangeUserAsync(Action<User> change) =>
        ChangeAsync(async db => change(await db.Set<User>().SingleAsync(u => u.Id == _seller.Id)));

    /// <summary>Everything the seven endpoints could have changed.</summary>
    private async Task<string> StateAsync()
    {
        await using var db = CreateContext();
        var listing = await db.Set<MarketplaceListing>().AsNoTracking().SingleAsync();
        var account = await db.Set<MarketplaceAccount>().AsNoTracking().SingleAsync(a => a.UserId == _seller.Id);
        return JsonSerializer.Serialize(new
        {
            listing.Status,
            listing.Price,
            listing.ExpiresAt,
            account.IsSelling,
            account.NoResponseSince,
            account.InventoryPrivateSince,
        });
    }

    /// <summary>Criterion 10, for each endpoint; O5: a refusal writes nothing and Steam is not asked.</summary>
    [Theory]
    [MemberData(nameof(Seven))]
    public async Task Each_Endpoint_Is_Served_To_Whom_It_Should_Be(string endpoint, bool whileClosed, bool whileSuspended)
    {
        var before = await StateAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(endpoint, null)).Status);

        await ChangeUserAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, DateTime.UtcNow));
        var suspended = await AskAsync(endpoint, _seller.Id);
        if (whileSuspended)
            Assert.Equal(HttpStatusCode.OK, suspended.Status);
        else
            Assert.Equal((HttpStatusCode.Forbidden, "ACCOUNT_SUSPENDED"), (suspended.Status, suspended.ErrorCode));

        await ChangeUserAsync(u =>
        {
            (u.IsSuspended, u.SuspendedAt) = (false, null);
            (u.IsDeactivated, u.DeactivatedAt) = (true, DateTime.UtcNow);
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(endpoint, _seller.Id)).Status);
        Assert.Equal(before, await StateAsync());

        await ChangeUserAsync(u => (u.IsDeactivated, u.DeactivatedAt) = (false, null));
        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, open: false));
        var closed = await AskAsync(endpoint, _seller.Id);
        if (whileClosed)
        {
            Assert.Equal(HttpStatusCode.OK, closed.Status);
        }
        else
        {
            Assert.Equal((HttpStatusCode.ServiceUnavailable, "MARKETPLACE_CLOSED"), (closed.Status, closed.ErrorCode));
            Assert.Equal(before, await StateAsync());
        }
        Assert.Equal(0, _steam.Reads);

        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db));
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(endpoint, _seller.Id)).Status);
        Assert.All([suspended, closed], a => Assert.Contains("no-store", a.Headers["Cache-Control"], StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Listing_With_An_Order_Is_409_With_The_Order()
    {
        var orderId = Guid.NewGuid();
        await ChangeAsync(db => db.Set<MarketplaceListing>().ExecuteUpdateAsync(s => s
            .SetProperty(l => l.Status, MarketplaceListingStatus.RESERVED).SetProperty(l => l.ActiveOrderId, orderId)));

        var answer = await AskAsync("remove", _seller.Id);

        Assert.Equal((HttpStatusCode.Conflict, "LISTING_HAS_ORDER"), (answer.Status, answer.ErrorCode));
        Assert.Equal(orderId, JsonDocument.Parse(answer.Body).RootElement
            .GetProperty("error").GetProperty("details").GetProperty("orderId").GetGuid());
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000001")]
    [InlineData("not-an-id")]
    public async Task An_Unknown_Listing_Is_404(string id)
    {
        var answer = await SendAsync(HttpMethod.Delete, $"market/listings/{id}", null, _seller.Id);

        Assert.Equal((HttpStatusCode.NotFound, "LISTING_NOT_FOUND"), (answer.Status, answer.ErrorCode));
    }

    [Fact]
    public async Task Still_Private_Is_422_And_Stays_Hidden()
    {
        _steam.Answer = MarketRead<SellerInventory>.Of(SellerInventory.Private(DateTime.UtcNow));
        var before = await StateAsync();

        var answer = await AskAsync("reopen selling", _seller.Id);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "INVENTORY_PRIVATE"), (answer.Status, answer.ErrorCode));
        Assert.Equal(before, await StateAsync());
    }

    // ---------------- U3 ----------------

    private Task<Answer> SaveAddressAsync(string role) => SendAsync(
        HttpMethod.Put, $"users/me/wallet/{role}", new { walletAddress = NewAddress, network = "ETHEREUM" },
        _seller.Id, _seller.Id.ToString());

    [Fact]
    public async Task A_New_Payout_Address_Names_The_Listings_It_Holds_Back()
    {
        var seller = await SaveAddressAsync("seller");

        Assert.Equal(HttpStatusCode.OK, seller.Status);
        Assert.Equal(1, seller.Data.GetProperty("marketListingsAffected").GetInt32());
        // The refund address sells nothing.
        Assert.False((await SaveAddressAsync("refund")).Data.TryGetProperty("marketListingsAffected", out _));
    }

    /// <summary>Criterion 8, O1 — byte for byte P2P's answer: nobody's listing, or no marketplace at all.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_Listings_The_Answer_Is_What_It_Was(bool isOpen)
    {
        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, isOpen));
        // Open: a user without a listing. Closed: the seller, whose listings nobody sees.
        if (isOpen)
            await ChangeAsync(async db =>
            {
                await db.Set<MarketplaceListingNetwork>().ExecuteDeleteAsync();
                await db.Set<MarketplaceListing>().ExecuteDeleteAsync();
            });

        var answer = await SaveAddressAsync("seller");

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        var updatedAt = answer.Data.GetProperty("updatedAt").GetRawText();
        Assert.Equal(
            $$"""{"walletAddress":"{{NewAddress}}","network":"ETHEREUM","updatedAt":{{updatedAt}},"activeTransactionsUsingOldAddress":0,"checksumVerified":true}""",
            answer.Data.GetRawText());
    }

    // ---------------- the host ----------------

    /// <summary>The job and both consumers are really there: without the scan nobody would hear the events.</summary>
    [Fact]
    public void The_Host_Runs_The_Job_And_Listens()
    {
        using var scope = Services.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<MarketplaceListingLifetimeJob>());
        // Starting the host put it on the clock, once, every hour (05 §12.8).
        _scheduler.Verify(s => s.AddOrUpdateRecurring(
            "marketplace-listing-lifetime", It.IsAny<Expression<Action<MarketplaceListingLifetimeJob>>>(), "0 * * * *"), Times.Once);
        Assert.Contains(scope.ServiceProvider.GetServices<INotificationHandler<AccountSuspendedEvent>>(),
            h => h is HiddenByAccountConditionConsumer);
        Assert.Contains(scope.ServiceProvider.GetServices<INotificationHandler<FraudFlagCreatedEvent>>(),
            h => h is HiddenByAccountConditionConsumer);
    }

    /// <summary>A suspension by an admin reaches the seller as a message about the listings, through the real outbox.</summary>
    [Fact]
    public async Task A_Suspension_Becomes_The_Sellers_Message()
    {
        await ChangeUserAsync(u => (u.IsSuspended, u.SuspendedAt) = (true, DateTime.UtcNow));
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(
            new AccountSuspendedEvent(Guid.NewGuid(), _seller.Id, "reason", null, DateTime.UtcNow));
        await db.SaveChangesAsync();

        await using var fresh = CreateContext();
        var message = Assert.Single(
            await fresh.OutboxMessages.AsNoTracking().Where(m => m.EventType.Contains("MarketplaceListingsHidden")).ToListAsync());
        Assert.Contains(_seller.Id.ToString(), message.Payload, StringComparison.OrdinalIgnoreCase);
    }
}
