using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skinora.Fraud.Domain.Entities;
using Skinora.Shared.Enums;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Application.Lifecycle;

namespace Skinora.Fraud.Application.Account;

/// <inheritdoc cref="IFlaggedAccountsQuery"/>
public sealed class FlaggedAccountsQuery : IFlaggedAccountsQuery
{
    /// <summary>What an active account flag is; <see cref="AccountFlagChecker"/> uses the same expression.</summary>
    internal static readonly Expression<Func<FraudFlag, bool>> IsActiveAccountFlag =
        f => f.Scope == FraudFlagScope.ACCOUNT_LEVEL
             && f.Status != ReviewStatus.REJECTED
             && !f.IsDeleted;

    private readonly AppDbContext _db;

    public FlaggedAccountsQuery(AppDbContext db)
    {
        _db = db;
    }

    public IQueryable<Guid> FlaggedUserIds() =>
        _db.Set<FraudFlag>().AsNoTracking().Where(IsActiveAccountFlag).Select(f => f.UserId);

    public IQueryable<ActiveAccountFlag> ActiveFlags() =>
        _db.Set<FraudFlag>().AsNoTracking().Where(IsActiveAccountFlag)
            .Select(f => new ActiveAccountFlag { Id = f.Id, UserId = f.UserId, CreatedAt = f.CreatedAt });
}
