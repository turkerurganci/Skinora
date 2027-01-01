using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.AspNetCore;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Formatting.Compact;
using Skinora.API.Logging;

namespace Skinora.API.Tests.Common;

/// <summary>
/// Every line one test server logs, and no line of another one.
/// </summary>
/// <remarks>
/// <c>UseSerilog</c> keeps the host's logger in the static <see cref="Log.Logger"/>. All servers
/// of the test process share it: a server that starts puts its own there, one that closes puts
/// a silent one there, and the lines of a server that is still running are gone with it. This
/// gives the server a logger of its own, made like the real one (<see cref="HostLogging"/>),
/// which nobody else can replace.
/// </remarks>
public sealed class HostLog : ILogEventSink
{
    private readonly CompactJsonFormatter _formatter = new();
    private readonly ConcurrentQueue<string> _lines = new();

    public IReadOnlyList<string> Lines => [.. _lines];

    public string Text => string.Join('\n', _lines);

    public void Emit(LogEvent logEvent)
    {
        using var line = new StringWriter();
        _formatter.Format(logEvent, line);
        _lines.Enqueue(line.ToString().TrimEnd());
    }

    /// <summary>Call it after the host's own registrations: the last one counts.</summary>
    public void AttachTo(IServiceCollection services)
    {
        services.AddSingleton(provider => new OwnLogger(HostLogging
            .Configure(new LoggerConfiguration(), provider.GetRequiredService<IConfiguration>())
            .WriteTo.Sink(this)
            .CreateLogger()));
        services.AddSingleton<ILoggerFactory>(provider =>
            new SerilogLoggerFactory(provider.GetRequiredService<OwnLogger>().Logger));
        // The request lines go to the static logger unless they are told otherwise.
        services.AddOptions<RequestLoggingOptions>()
            .Configure<OwnLogger>((options, own) => options.Logger = own.Logger);
    }

    private sealed record OwnLogger(Logger Logger) : IDisposable
    {
        public void Dispose() => Logger.Dispose();
    }
}
