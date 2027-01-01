using System.Data.Common;
using System.Reflection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Skinora.Marketplace.Tests.Common;

/// <summary>Fails one command as SQL Server does with a deadlock's victim.</summary>
/// <param name="andAllAfter">Also every command after it, so that no retry helps.</param>
public sealed class VictimAt(int number, bool andAllAfter = false) : DbCommandInterceptor
{
    private int _seen;

    public bool WasReached => _seen >= number;

    private void Count()
    {
        var seen = Interlocked.Increment(ref _seen);
        if (seen == number || (andAllAfter && seen > number)) throw Error();
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Count();
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Count();
        return ValueTask.FromResult(result);
    }

    /// <summary>The driver's error has no public constructor.</summary>
    public static SqlException Error()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var constructor = typeof(SqlError).GetConstructors(hidden).OrderBy(c => c.GetParameters().Length).First();
        var arguments = constructor.GetParameters().Select((p, i) =>
            i == 0 ? 1205
            : p.ParameterType == typeof(string) ? "deadlock victim"
            : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType)
            : null).ToArray();
        var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        typeof(SqlErrorCollection).GetMethod("Add", hidden)!.Invoke(errors, [constructor.Invoke(arguments)]);
        return (SqlException)typeof(SqlException).GetMethods(hidden)
            .First(m => m.Name == "CreateException" && m.GetParameters().Length == 2)
            .Invoke(null, [errors, "15.0"])!;
    }
}
