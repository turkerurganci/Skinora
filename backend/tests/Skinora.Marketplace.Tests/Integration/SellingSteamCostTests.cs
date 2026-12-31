using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Infrastructure.SteamReads;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Steam;
using StackExchange.Redis;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T190 — how many times Steam is asked by the page that puts items on sale, with the
/// real reads, client and Redis protocol; only the Steam service is a stand-in.
/// </summary>
public class SellingSteamCostTests(RedisServer redis) : SellingTestBase, IClassFixture<RedisServer>
{
    private readonly FakeSteamService _steam = new();

    private ServiceProvider Wire()
    {
        _steam.Inventory = () => Task.FromResult(Answer());
        return Selling(s =>
        {
            s.AddSingleton<IConnectionMultiplexer>(redis.Connection);
            s.Replace(ServiceDescriptor.Singleton<IMarketplaceReadMemory>(sp => new RedisMarketplaceReadMemory(
                sp.GetRequiredService<IConnectionMultiplexer>(), Clock, NullLogger<RedisMarketplaceReadMemory>.Instance)
            {
                Patience = RedisServer.Patience,
            }));
            s.AddScoped<IReservedSteamReads>(_ => _steam.Client());
            s.Replace(ServiceDescriptor.Scoped<IMarketplaceSteamReads, MarketplaceSteamReads>());
        });
    }

    /// <summary><see cref="SellingTestBase.Steam"/>'s items, as the service writes them.</summary>
    private HttpResponseMessage Answer() => FakeSteamService.Response(200, new JsonObject
    {
        ["visibility"] = "PUBLIC",
        ["items"] = new JsonArray([.. Steam.Items.Select(i => new JsonObject
        {
            ["assetId"] = i.AssetId,
            ["classId"] = i.ClassId,
            ["name"] = i.Name,
            ["marketHashName"] = i.MarketHashName,
            ["type"] = i.Type,
            ["tradable"] = i.IsTradeable,
            ["assetProperties"] = new JsonArray([.. i.AssetProperties.Select(p => new JsonObject
            {
                ["propertyId"] = p.PropertyId,
                ["name"] = p.Name,
                ["stringValue"] = p.StringValue,
            })]),
        })]),
        ["totalCount"] = Steam.Items.Count,
        ["tradeableCount"] = Steam.Items.Count,
        ["complete"] = true,
    }.ToJsonString());

    private async Task<string?> LookAsync(ServiceProvider services, bool refresh = false)
    {
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ISellInventoryService>()
            .GetAsync(Seller.Id, refresh, default)).Refusal?.Code;
    }

    [Fact]
    public async Task One_Read_Serves_The_Page_The_Prices_And_The_Publishing()
    {
        Steam.Items = Enumerable.Range(1, 40).Select(i => Item($"{i}")).ToList();
        await using var services = Wire();

        Assert.Null(await LookAsync(services));
        await using (var scope = services.CreateAsyncScope())
            Assert.Equal(2, (await scope.ServiceProvider.GetRequiredService<IPriceHintService>()
                .GetAsync(Seller.Id, new PriceHintsRequest(["1", "2"], null), default)).Value!.Items.Count);
        Assert.All((await PublishAsync(services, Steam.Items.Take(30).Select(i => ((string?)i.AssetId, (string?)"50")).ToArray()))
            .Value!.Results, r => Assert.Equal("PUBLISHED", r.Outcome));
        await PublishOneAsync(services, asset: "31");

        Assert.Equal((1, 1), (_steam.InventoryReads, TradeProbe.Asked));

        // After five minutes the next one reads once more, and the trade answer still holds.
        Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await PublishOneAsync(services, asset: "32");
        Assert.Equal((2, 1), (_steam.InventoryReads, TradeProbe.Asked));

        // The third read of the ten minutes, then the person's share is used up (07 §13.1).
        Assert.Null(await LookAsync(services, refresh: true));
        Assert.Equal("RATE_LIMIT_EXCEEDED", await LookAsync(services, refresh: true));
        Assert.Equal(3, _steam.InventoryReads);
        Assert.Equal("PUBLISHED", (await PublishOneAsync(services, asset: "33")).Outcome);
        Assert.Equal(3, _steam.InventoryReads);
    }

    /// <summary>The read closes the listings whose item is gone (05 §12.9); the page then shows the free place.</summary>
    [Fact]
    public async Task What_The_Read_Closed_Is_Not_On_The_Page()
    {
        var gone = await SaveAsync(Listing("999"));
        await using var services = Wire();

        await using var scope = services.CreateAsyncScope();
        var page = (await scope.ServiceProvider.GetRequiredService<ISellInventoryService>()
            .GetAsync(Seller.Id, refresh: false, default)).Value!;

        Assert.Equal(100, page.RemainingListingSlots);
        Assert.Equal(MarketplaceListingCloseReason.ITEM_NOT_FOUND, (await ReadListingAsync(gone.Id)).CloseReason);
        // It can be opened again only when the item is back.
        Assert.Equal("ITEM_NOT_IN_INVENTORY", (await ReopenOneAsync(services, gone.Id)).Reason);
        Assert.Equal(1, _steam.InventoryReads);
    }

    [Fact]
    public async Task Without_A_Place_In_The_Queue_Nothing_Is_Published()
    {
        _steam.Refusal = FakeSteamService.Busy(17);
        await using var services = Wire();

        var answer = await PublishAsync(services, (Asset, "50"));

        Assert.Equal(("MARKET_BUSY", 17), (answer.Refusal?.Code, answer.RetryAfterSeconds));
        Assert.Equal(0, _steam.InventoryReads);
        Assert.Equal(0, await CountAsync<MarketplaceListing>());
    }
}
