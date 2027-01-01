using Serilog;

namespace Skinora.API.Logging;

/// <summary>
/// What the host's logger is made of (T08, 09 §18.5): sinks, levels and labels from
/// <c>appsettings.json</c>, secrets masked. In one place, so that a test that reads the log of
/// its own server reads what the real one would have written.
/// </summary>
public static class HostLogging
{
    public static LoggerConfiguration Configure(LoggerConfiguration logger, IConfiguration configuration) =>
        logger.ReadFrom.Configuration(configuration)
            .Enrich.FromLogContext()
            .Enrich.With<SecretMaskingEnricher>();
}
