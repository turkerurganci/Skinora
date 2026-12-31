using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Skinora.Marketplace.Application.Orders;
using Skinora.Marketplace.Application.SteamReads;
using Skinora.Shared.Enums;
using Skinora.Shared.Steam;
using Skinora.Shared.Tests.TestSupport;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Steam;
using Skinora.Users.Application.Settings;

namespace Skinora.API.Tests.Integration.Marketplace;

/// <summary>T190, T193 — Steam, the chain and Redis as the selling and buying endpoints see them, for tests through the whole host.</summary>
public sealed class SellingStandIns
{
    private readonly Mock<IMarketplaceSteamReads> _reads = new();

    /// <summary>Each seller's inventory; anybody else's cannot be read.</summary>
    public Dictionary<Guid, IReadOnlyList<InventoryItemSnapshot>> Items { get; } = [];

    /// <summary>Instead of <see cref="Items"/>.</summary>
    public MarketRead<SellerInventory>? Answer { get; set; }

    public int Reads => _reads.Invocations.Count;

    public void Register(IServiceCollection services)
    {
        _reads.Setup(r => r.ReadForSellingAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, bool _, CancellationToken _) => Answer ?? MarketRead<SellerInventory>.Of(
                Items.TryGetValue(id, out var items)
                    ? SellerInventory.Read(items, DateTime.UtcNow)
                    : SellerInventory.Unavailable));
        _reads.Setup(r => r.ReadForPurchaseAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, Guid id, CancellationToken _) => Answer is { Refusal: { } refusal }
                ? MarketRead<OrderReads>.Refused(refusal.Reason, refusal.RetryAfterSeconds)
                : MarketRead<OrderReads>.Of(new OrderReads(
                    SteamAccountLimitedProbeResult.Clear,
                    Answer?.Value ?? (Items.TryGetValue(id, out var items)
                        ? SellerInventory.Read(items, DateTime.UtcNow)
                        : SellerInventory.Unavailable))));
        services.Replace(ServiceDescriptor.Singleton(Mock.Of<ITradeHoldChecker>(h =>
            h.CheckAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())
                == Task.FromResult(new TradeHoldResult(true, true, null)))));
        services.Replace(ServiceDescriptor.Singleton(Mock.Of<IBlockchainNetworkAvailability>(n =>
            n.IsOpenForNewTransactions(BlockchainNetwork.ETHEREUM))));
        services.Replace(ServiceDescriptor.Singleton(Mock.Of<IBuyMemory>(m =>
            m.TryStartAsync(It.IsAny<RunningRequest>()) == Task.FromResult(true))));
        var memory = new Mock<IMarketplaceReadMemory>();
        memory.Setup(m => m.GetInventoryAsync(It.IsAny<Guid>())).ReturnsAsync((Guid id) =>
            Items.TryGetValue(id, out var items) ? new StoredInventory(DateTime.UtcNow, items, IsComplete: true) : null);
        services.Replace(ServiceDescriptor.Singleton(_reads.Object));
        services.Replace(ServiceDescriptor.Singleton(memory.Object));
        services.Replace(ServiceDescriptor.Singleton(Mock.Of<ISteamAccountLimitedProbe>(p =>
            p.ProbeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()) == Task.FromResult(SteamAccountLimitedProbeResult.Clear))));
    }

    public static InventoryItemSnapshot Item(string assetId)
    {
        var (seed, wear) = ItemCertificateBuilder.LookOf(assetId);
        return new InventoryItemSnapshot(
            assetId, "55660000001", "66770000001", "AK-47 | Redline", "AK-47 | Redline (Field-Tested)",
            "https://community.akamai.steamstatic.com/economy/image/abc", null, "Classified Rifle", null, IsTradeable: true)
        {
            AssetProperties =
            [
                new InventoryAssetProperty(
                    ItemCertificateDecoder.CertificatePropertyId, "Item Certificate", null, null,
                    ItemCertificateBuilder.ForAsset(assetId, seed, wear)),
            ],
        };
    }
}
