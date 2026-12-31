namespace Skinora.Marketplace.Application.SteamReads;

/// <summary>T186 — how each operation's Steam reads ended (05 §12.12). The API host publishes it as a metric.</summary>
public interface IMarketplaceSteamReadObserver
{
    /// <param name="operation"><c>publish</c>, <c>buy</c>, <c>approve</c> or <c>scan</c>.</param>
    /// <param name="result">One of a fixed set of words; never anything from the request.</param>
    void Observed(string operation, string result);
}

/// <summary>For hosts without metrics.</summary>
internal sealed class NoMarketplaceSteamReadObserver : IMarketplaceSteamReadObserver
{
    public void Observed(string operation, string result)
    {
    }
}
