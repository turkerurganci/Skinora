using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Skinora.Marketplace.Tests.Common;

/// <summary>
/// Gives only the commands whose text contains <paramref name="text"/> one second: the ones
/// that wait for a row somebody holds. Every other command keeps its own time, so a loaded
/// machine cannot fail the test somewhere else. Also compiled into Skinora.API.Tests.
/// </summary>
/// <param name="heldRow">
/// When given: only commands that name this row's id as well, and none while it is null. For a
/// row that is held only from some moment on.
/// </param>
public sealed class ShortWait(string text, Func<Guid?>? heldRow = null) : DbCommandInterceptor
{
    /// <summary>The statement that locks a seller's account row.</summary>
    public const string AccountLock = "[LockedAt] = @";

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Shorten(command);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Shorten(command);
        return ValueTask.FromResult(result);
    }

    private void Shorten(DbCommand command)
    {
        if (!command.CommandText.Contains(text, StringComparison.Ordinal)) return;
        if (heldRow is not null && !(heldRow() is { } held
            && command.Parameters.Cast<DbParameter>().Any(p => p.Value is Guid id && id == held)))
            return;
        command.CommandTimeout = 1;
    }
}
