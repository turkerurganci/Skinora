namespace Skinora.Marketplace.Application.Listings;

/// <summary>T189 — how long the list queries take (05 §12.12). The API host publishes it as a metric.</summary>
public interface IMarketplaceListQueryObserver
{
    /// <param name="endpoint"><c>products</c>, <c>product</c> or <c>seller</c>; never anything from the request.</param>
    void Observed(string endpoint, TimeSpan duration);
}

/// <summary>For hosts without metrics.</summary>
internal sealed class NoMarketplaceListQueryObserver : IMarketplaceListQueryObserver
{
    public void Observed(string endpoint, TimeSpan duration)
    {
    }
}
