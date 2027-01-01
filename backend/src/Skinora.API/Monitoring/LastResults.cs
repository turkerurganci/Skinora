using Hangfire;
using Skinora.API.Services.HotWallet;
using Skinora.API.Services.Reconciliation;
using Skinora.Platform.Application.Wallets;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Networks;

namespace Skinora.API.Monitoring;

/// <summary>
/// T226 (⚠ PARA) — the last result of a money check, kept across a restart. The
/// ledger round runs once a day: while its result lived in memory only, a
/// restart removed the series and an open mismatch alarm "resolved" by itself.
/// </summary>
public interface ILastResultStore
{
    /// <summary>Merges the fields into what is stored. Never throws: the check itself must not fail over it.</summary>
    void Save(string check, IReadOnlyDictionary<string, string> fields);

    /// <summary>Everything stored for the check; empty when there is nothing. Throws when the storage cannot be read.</summary>
    IReadOnlyDictionary<string, string> Load(string check);
}

/// <summary>
/// Kept in Hangfire's own storage (a hash per check), like the state of the job
/// chains: the same database as the ledger, and no table of its own.
/// </summary>
public sealed class HangfireLastResultStore(
    IServiceProvider services, ILogger<HangfireLastResultStore> logger) : ILastResultStore
{
    public void Save(string check, IReadOnlyDictionary<string, string> fields)
    {
        try
        {
            using var connection = Storage().GetConnection();
            connection.SetRangeInHash(Key(check), fields);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex, "The last result of {Check} could not be stored; a restart before the next one loses its alarm.", check);
        }
    }

    public IReadOnlyDictionary<string, string> Load(string check)
    {
        using var connection = Storage().GetConnection();
        return connection.GetAllEntriesFromHash(Key(check)) ?? [];
    }

    // Resolved on use: the observers exist in hosts without Hangfire's storage too.
    private JobStorage Storage() => services.GetRequiredService<JobStorage>();

    private static string Key(string check) => "skinora:last-result:" + check;
}

/// <summary>A metrics observer that publishes its stored last result at start.</summary>
public interface ILastResultPublisher
{
    /// <summary>
    /// Publishes what is stored, except a series reported since the start. Nothing
    /// stored = no series: unknown is never published as healthy.
    /// </summary>
    /// <param name="watched">
    /// The network's wallet addresses; null for a network that is not configured.
    /// A result nobody will renew must not hold its alarm up for ever.
    /// </param>
    void RestoreLastResult(Func<BlockchainNetwork, PlatformWalletAddresses?> watched);
}

/// <summary>
/// Publishes the stored results once at start, before the first scrape; tries
/// again when the database does not answer.
/// </summary>
public sealed class LastResultRestorer(
    IServiceScopeFactory scopes,
    IReconciliationRunObserver reconciliation,
    IHotWalletThresholdObserver hotWallet,
    ILogger<LastResultRestorer> logger) : BackgroundService
{
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    private readonly List<ILastResultPublisher> _waiting =
        new object[] { reconciliation, hotWallet }.OfType<ILastResultPublisher>().ToList();

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        RestoreWaiting();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (_waiting.Count > 0)
        {
            await Task.Delay(RetryDelay, stoppingToken);
            RestoreWaiting();
        }
    }

    private void RestoreWaiting()
    {
        try
        {
            using var scope = scopes.CreateScope();
            var networks = scope.ServiceProvider.GetRequiredService<IBlockchainServiceRegistry>().ConfiguredNetworks;
            var wallets = scope.ServiceProvider.GetRequiredService<IPlatformWalletAddressProvider>();
            foreach (var publisher in _waiting.ToList())
            {
                publisher.RestoreLastResult(network => networks.Contains(network) ? wallets.For(network) : null);
                _waiting.Remove(publisher);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex, "The last results of the money checks could not be read; they are published when the database answers.");
        }
    }
}
