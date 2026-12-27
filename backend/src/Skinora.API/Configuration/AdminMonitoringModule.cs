using Skinora.API.Monitoring;
using Skinora.API.Services.AdminMonitoring;
using Skinora.API.Services.Reconciliation;
using Skinora.API.Services.Telemetry;
using Skinora.Shared.Enums;

namespace Skinora.API.Configuration;

/// <summary>
/// DI registration of the admin monitoring screens (07 §9.36) and of the
/// site-visit log that feeds them (07 §10.4) — T172s.
/// </summary>
public static class AdminMonitoringModule
{
    public static IServiceCollection AddAdminMonitoringModule(this IServiceCollection services)
    {
        services.AddSingleton<IVisitTelemetryStore, RedisVisitTelemetryStore>();
        services.AddScoped<IVisitRecorder, VisitRecorder>();

        // The observer the reconciliation round reports to also remembers the
        // last round. Tests may replace the observer with one that does not.
        services.AddSingleton<IReconciliationRunHistory>(sp =>
            sp.GetService<IReconciliationRunObserver>() as IReconciliationRunHistory ?? new NoHistory());

        services.AddScoped<IMonitoringOverviewService, MonitoringOverviewService>();
        services.AddScoped<IMonitoringActivityService, MonitoringActivityService>();
        services.AddScoped<IMonitoringLoginsService, MonitoringLoginsService>();
        services.AddScoped<IMonitoringVisitsService, MonitoringVisitsService>();
        services.AddScoped<IMonitoringStatusService, MonitoringStatusService>();
        services.AddScoped<IMonitoringExportService, MonitoringExportService>();
        return services;
    }

    private sealed class NoHistory : IReconciliationRunHistory
    {
        public ReconciliationRunSnapshot? LastRun(BlockchainNetwork network) => null;
    }
}
