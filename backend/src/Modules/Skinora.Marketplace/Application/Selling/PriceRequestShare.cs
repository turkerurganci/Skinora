using Skinora.Marketplace.Application.Pricing;

namespace Skinora.Marketplace.Application.Selling;

/// <summary>
/// T190 — how much of the list of viewed products (<see cref="ViewedProducts"/>) one
/// seller may use. All sellers share it: two big inventories would fill it, and
/// everybody else's prices would wait for their normal turn.
/// </summary>
/// <remarks>In memory, like the list it protects.</remarks>
public sealed class PriceRequestShare
{
    /// <summary>
    /// Ten sellers fit at once. One is served for two minutes at the rate Steam is asked
    /// (<see cref="SteamPriceRules.RequestsPerMinute"/>); a look counts for five.
    /// </summary>
    public const int PerSeller = ViewedProducts.Capacity / 10;

    private readonly TimeProvider _clock;
    private readonly Dictionary<Guid, Dictionary<string, DateTimeOffset>> _taken = [];

    public PriceRequestShare(TimeProvider clock) => _clock = clock;

    /// <summary>
    /// The first of <paramref name="products"/> that fit. One the seller already has a
    /// place for keeps it, and its time starts again, as it does on the list itself.
    /// </summary>
    public IReadOnlySet<string> Take(Guid sellerId, IReadOnlyList<string> products)
    {
        var now = _clock.GetUtcNow();
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_taken)
        {
            foreach (var (seller, places) in _taken)
            {
                foreach (var (product, takenAt) in places)
                {
                    if (now - takenAt > ViewedProducts.ViewLasts) places.Remove(product);
                }
                if (places.Count == 0) _taken.Remove(seller);
            }

            if (!_taken.TryGetValue(sellerId, out var own))
                own = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
            foreach (var product in products)
            {
                if (!own.ContainsKey(product) && own.Count >= PerSeller) continue;
                own[product] = now;
                allowed.Add(product);
            }
            if (own.Count > 0) _taken[sellerId] = own;
        }
        return allowed;
    }
}
