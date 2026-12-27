using Microsoft.EntityFrameworkCore;
using Skinora.Platform.Domain.Entities;
using Skinora.Shared.Persistence;
using Skinora.Users.Application.Account;

namespace Skinora.Platform.Application.Visits;

/// <inheritdoc cref="IVisitAccountAnonymizer"/>
/// <remarks>
/// The browser's own visit id is replaced along with <c>UserId</c>. It has to
/// be: (ClientVisitId, UserId) is unique, so two deleted accounts that shared a
/// browser would collide on (id, NULL) and block the second deletion. It also
/// means the still-open browser tab cannot keep writing into the old visit.
/// </remarks>
public sealed class VisitAccountAnonymizer : IVisitAccountAnonymizer
{
    private readonly AppDbContext _db;

    public VisitAccountAnonymizer(AppDbContext db)
    {
        _db = db;
    }

    public Task<int> AnonymizeAsync(Guid userId, CancellationToken cancellationToken) =>
        _db.Set<Visit>()
            .Where(v => v.UserId == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(v => v.UserId, (Guid?)null)
                .SetProperty(v => v.ClientVisitId, v => v.Id),
                cancellationToken);
}
