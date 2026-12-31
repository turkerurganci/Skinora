using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Skinora.Marketplace.Tests.Common;

/// <summary>
/// Gives only the commands whose text contains <paramref name="text"/> one second: the ones
/// that wait for a row somebody holds. Every other command keeps its own time, so a loaded
/// machine cannot fail the test somewhere else. Also compiled into Skinora.API.Tests.
/// </summary>
public sealed class ShortWait(string text) : DbCommandInterceptor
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
        if (command.CommandText.Contains(text, StringComparison.Ordinal)) command.CommandTimeout = 1;
    }
}
