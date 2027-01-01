using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Skinora.Marketplace.Application.Selling;
using Skinora.Marketplace.Domain.Entities;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Enums;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>
/// T193 (05 §12.5) — a purchase, or a P2P sale being opened, holds the rows a seller's
/// request reads, so any command of that request may be the one SQL Server gives up. Each
/// command of each request in turn, before, under and after the lock.
/// </summary>
public class SellerVictimTests : SellerPanelTestBase
{
    private const string NewItem = "27348562899";
    private const string NewProduct = "AWP | Asiimov (Field-Tested)";

    public static TheoryData<string> Requests =>
    [
        "overview", "listings", "price", "price preview", "price cheapest", "extend", "extend all", "remove",
        "switch", "reopen selling", "inventory", "item hints", "listing hints", "publish", "reopen",
    ];

    /// <summary>The state every run starts from: one listing on sale, one closed, a trade answer that is too old.</summary>
    private async Task<(Guid OnSale, Guid Closed)> StartAsync()
    {
        await ChangeAsync(async db =>
        {
            await db.Set<MarketplaceListingNetwork>().ExecuteDeleteAsync();
            await db.Set<MarketplaceListing>().ExecuteDeleteAsync();
            await db.Set<MarketplaceProduct>().Where(p => p.Id != Product.Id).ExecuteDeleteAsync();
        });
        await ChangeAccountAsync(a =>
        {
            (a.TradeEligibility, a.TradeEligibilityCheckedAt) = (TradeEligibilitySnapshot.ELIGIBLE, Now.AddHours(-25));
            (a.InventoryPrivateSince, a.InventoryPrivatePeriodId, a.InventoryReadAt) = (Now.AddHours(-1), Guid.NewGuid(), null);
            (a.NoResponseSince, a.NoResponsePeriodId) = (Now.AddHours(-1), Guid.NewGuid());
        });
        Steam.Items = [Item(Asset), Item(Second), Item(NewItem, NewProduct, type: "Covert Sniper Rifle")];
        Steam.Reads.Clear();
        return ((await OnSaleAsync()).Id, (await SaveClosedAsync(MarketplaceListingCloseReason.EXPIRED, Second)).Id);
    }

    private sealed record Heard(bool HasValue, string? Code, int RetryAfterSeconds);

    private async Task<Heard> AskAsync(string request, ServiceProvider services, Guid onSale, Guid closed)
    {
        static Heard Of<T>(SellingAnswer<T> answer) where T : class =>
            new(answer.Value is not null, answer.Refusal?.Code, answer.RetryAfterSeconds);
        ChangePricesRequest Worked(string mode, decimal? percent) =>
            new(true, mode, percent, [new ChangePriceItem(onSale, null, "50.00")], false);

        return request switch
        {
            "overview" => Of(await OverviewAsync(services)),
            "listings" => Of(await ListAsync(services)),
            "price" => Of(await ChangePricesAsync(services, SetPrice(onSale, "51.00"))),
            "price preview" => Of(await ChangePricesAsync(services, Worked("PERCENT", 10m))),
            "price cheapest" => Of(await ChangePricesAsync(services, Worked("MATCH_CHEAPEST", null))),
            "extend" => Of(await ExtendAsync(services, new ExtendRequest(null, [onSale]))),
            "extend all" => Of(await ExtendAsync(services, new ExtendRequest(true, null))),
            "remove" => Of(await RemoveAsync(services, onSale)),
            "switch" => Of(await SwitchAsync(services, false)),
            "reopen selling" => Of(await ReopenSellingAsync(services)),
            "inventory" => Of(await WithAsync<ISellInventoryService, SellingAnswer<SellInventoryDto>>(
                services, s => s.GetAsync(Seller.Id, false, default))),
            "item hints" => Of(await HintsAsync(new PriceHintsRequest([NewItem, Asset], null))),
            "listing hints" => Of(await HintsAsync(new PriceHintsRequest(null, [onSale]))),
            "publish" => Of(await PublishAsync(services, (NewItem, "50.00"))),
            "reopen" => Of(await ReopenAsync(services, closed)),
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };

        Task<SellingAnswer<PriceHintsDto>> HintsAsync(PriceHintsRequest hints) =>
            WithAsync<IPriceHintService, SellingAnswer<PriceHintsDto>>(
                services, s => s.GetAsync(Seller.Id, hints, default));
    }

    /// <summary>Once: the seller notices nothing, and Steam is not asked a second time.</summary>
    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Whichever_Command_Is_The_Victim_The_Seller_Gets_The_Answer(string request)
    {
        var steamReads = -1;
        var command = 1;
        for (var reached = true; reached; command++)
        {
            var (onSale, closed) = await StartAsync();
            var (victim, asked) = (new VictimAt(command), TradeProbe.Asked);
            await using var services = Panel(null, victim);

            var heard = await AskAsync(request, services, onSale, closed);

            Assert.True(heard.HasValue, $"command {command}: {heard.Code}");
            if (steamReads < 0) steamReads = Steam.Reads.Count;
            Assert.Equal(steamReads, Steam.Reads.Count);
            Assert.InRange(TradeProbe.Asked - asked, 0, 1);
            reached = victim.WasReached;
        }
        Assert.InRange(steamReads, 0, 1);
        Assert.InRange(command, 8, 80);
    }

    /// <summary>Every time from there on: "busy, try again" (05 §12.5), never an error, and nothing was written.</summary>
    [Theory]
    [MemberData(nameof(Requests))]
    public async Task When_No_Retry_Helps_The_Seller_Hears_Busy(string request)
    {
        for (var command = 1; ; command++)
        {
            var (onSale, closed) = await StartAsync();
            var (victim, asked) = (new VictimAt(command, andAllAfter: true), TradeProbe.Asked);
            await using var services = Panel(null, victim);

            var heard = await AskAsync(request, services, onSale, closed);

            Assert.InRange(Steam.Reads.Count, 0, 1);
            Assert.InRange(TradeProbe.Asked - asked, 0, 1);
            if (!victim.WasReached)
            {
                Assert.True(heard.HasValue, heard.Code);
                break;
            }
            Assert.Equal((command, new Heard(false, "MARKET_BUSY", 5)), (command, heard));
            var (listing, other) = (await ReadListingAsync(onSale), await ReadListingAsync(closed));
            Assert.Equal((MarketplaceListingStatus.ACTIVE, 50m, Now.AddDays(25)), (listing.Status, listing.Price, listing.ExpiresAt));
            Assert.Equal((MarketplaceListingStatus.CLOSED, 2), (other.Status, await CountAsync<MarketplaceListing>()));
        }
    }
}
