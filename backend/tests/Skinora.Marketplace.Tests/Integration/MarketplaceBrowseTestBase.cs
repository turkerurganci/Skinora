using Microsoft.EntityFrameworkCore;
using Skinora.Fraud.Application.Account;
using Skinora.Marketplace.Application.Listings;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Application.GasFee;
using Skinora.Transactions.Application.Lifecycle;
using Skinora.Transactions.Application.Networks;
using Skinora.Transactions.Application.Settlement;
using Skinora.Users.Application.Reputation;
using Skinora.Platform.Infrastructure.Reputation;

namespace Skinora.Marketplace.Tests.Integration;

/// <summary>T189 — the browse services over a real SQL Server; only the network services are stand-ins.</summary>
public abstract class MarketplaceBrowseTestBase : IntegrationTestBase
{
    /// <summary>What the buyer pays on TRON on top; Ethereum has no line.</summary>
    protected const decimal TronFee = 3.25m;

    protected FakeNetworks Networks { get; } = new();
    protected RecordingObserver Observer { get; } = new();

    protected static MarketplaceTermsProvider Terms(AppDbContext db) => new(
        db, new TransactionLimitsProvider(db), new SettlementSettingsProvider(db), new ReputationThresholdsProvider(db),
        TimeProvider.System);

    protected static ListingPublication Publication(AppDbContext db) => new(db, new FlaggedAccountsQuery(db));

    protected MarketplaceBrowseService Browse(AppDbContext db) => new(
        db, Terms(db), Publication(db), Networks, Networks,
        new ReputationScoreCalculator(new ReputationThresholdsProvider(db)), Observer, TimeProvider.System);

    protected async Task ChangeAsync(Func<AppDbContext, Task> change)
    {
        await using var db = CreateContext();
        await change(db);
        await db.SaveChangesAsync();
    }

    protected async Task<T> ReadAsync<T>(Func<MarketplaceBrowseService, Task<T>> read)
    {
        await using var db = CreateContext();
        return await read(Browse(db));
    }

    protected async Task<List<Guid>> PublishedAsync()
    {
        await using var db = CreateContext();
        var terms = await Terms(db).GetAsync(default);
        return await Publication(db).PublishedListings(terms).Select(p => p.Listing.Id).ToListAsync();
    }

    protected sealed class FakeNetworks : INetworkFeeQuoteService, IBlockchainNetworkAvailability
    {
        public HashSet<BlockchainNetwork> Down { get; } = [];

        public Task<NetworkFeeQuote> GetBuyerNetworkFeeAsync(
            BlockchainNetwork network, StablecoinType token, CancellationToken cancellationToken) =>
            Task.FromResult(network == BlockchainNetwork.TRON
                ? new NetworkFeeQuote(network, TronFee, NetworkFeeSource.RuntimeEstimate)
                : new NetworkFeeQuote(network, 0m, NetworkFeeSource.NotCharged));

        public IReadOnlyList<BlockchainNetwork> OpenForNewTransactions() =>
            Enum.GetValues<BlockchainNetwork>().Where(IsOpenForNewTransactions).ToList();

        public bool IsOpenForNewTransactions(BlockchainNetwork network) => !Down.Contains(network);
    }

    protected sealed class RecordingObserver : IMarketplaceListQueryObserver
    {
        public List<(string Endpoint, TimeSpan Duration)> Seen { get; } = [];

        public void Observed(string endpoint, TimeSpan duration) => Seen.Add((endpoint, duration));
    }
}
