using Microsoft.Extensions.DependencyInjection;
using Skinora.API.Monitoring;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Marketplace.Tests.Common;
using Skinora.Shared.Persistence;
using Skinora.Users.Domain.Entities;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>T186 — the marketplace's Steam reads as the real host builds them, metric included (05 §12.12).</summary>
public class MarketSteamReadsHostTests : MarketReadTestBase
{
    private User _seller = null!;

    protected override async Task SeedAsync(AppDbContext context)
    {
        await base.SeedAsync(context);
        _seller = await MarketplaceSeed.SellerAsync(context);
    }

    /// <summary>This host has no Steam service and no Redis: the read runs, knows nothing and is counted.</summary>
    [Fact]
    public async Task The_Host_Builds_The_Reads_And_Publishes_Their_Results()
    {
        double Count(string operation, string result) =>
            PrometheusMarketplaceSteamReadObserver.Results.WithLabels(operation, result).Value;
        var before = (Count("publish", "unavailable"), Count("buy", "closed"));
        await using var scope = Services.CreateAsyncScope();
        var reads = scope.ServiceProvider.GetRequiredService<IMarketplaceSteamReads>();

        var read = await reads.ReadForSellingAsync(_seller.Id, fresh: false, default);
        await ChangeAsync(db => MarketplaceSeed.OpenAsync(db, open: false));
        var closed = await reads.ReadForPurchaseAsync(Guid.NewGuid(), _seller.Id, default);

        Assert.Equal(SellerInventoryStatus.Unavailable, read.Value.Status);
        Assert.Equal(MarketReadRefusalReason.Closed, closed.Refusal!.Reason);
        Assert.Equal((before.Item1 + 1, before.Item2 + 1), (Count("publish", "unavailable"), Count("buy", "closed")));
    }
}
