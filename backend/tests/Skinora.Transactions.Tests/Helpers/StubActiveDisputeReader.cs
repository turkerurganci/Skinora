using Skinora.Transactions.Application.Transfers;

namespace Skinora.Transactions.Tests.Helpers;

/// <summary>T172t — the dispute rows live in a module this project does not reference; the test names them.</summary>
public sealed class StubActiveDisputeReader : IActiveDisputeReader
{
    public HashSet<Guid> Disputed { get; } = [];

    public Task<IReadOnlySet<Guid>> FindDisputedAsync(
        IReadOnlyCollection<Guid> transactionIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(transactionIds.Where(Disputed.Contains).ToHashSet());
}
