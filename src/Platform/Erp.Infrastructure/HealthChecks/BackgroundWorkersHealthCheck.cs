using Erp.Infrastructure.Jobs;
using Erp.Infrastructure.Events;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace Erp.Infrastructure.HealthChecks;

/// <summary>
/// Health check for background workers (job worker and outbox worker).
/// Verifies that the workers are running and not stuck.
/// </summary>
public sealed class BackgroundWorkersHealthCheck : IHealthCheck
{
    private readonly PostgresBackgroundJobWorker _jobWorker;
    private readonly PostgresOutboxWorker _outboxWorker;
    private readonly ILogger<BackgroundWorkersHealthCheck> _logger;

    public BackgroundWorkersHealthCheck(
        PostgresBackgroundJobWorker jobWorker,
        PostgresOutboxWorker outboxWorker,
        ILogger<BackgroundWorkersHealthCheck> logger)
    {
        _jobWorker = jobWorker;
        _outboxWorker = outboxWorker;
        _logger = logger;
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            // Check if workers are enabled and running
            var jobWorkerEnabled = _jobWorker.IsEnabled();
            var outboxWorkerEnabled = _outboxWorker.IsEnabled();

            var issues = new List<string>();

            if (jobWorkerEnabled && _jobWorker.IsStuck())
            {
                issues.Add("Background job worker appears stuck");
            }

            if (outboxWorkerEnabled && _outboxWorker.IsStuck())
            {
                issues.Add("Outbox worker appears stuck");
            }

            if (issues.Count > 0)
            {
                return Task.FromResult(HealthCheckResult.Degraded(string.Join("; ", issues)));
            }

            return Task.FromResult(HealthCheckResult.Healthy("Background workers are running"));
        }
        catch (Exception ex)
        {
            BackgroundWorkersLog.HealthCheckFailed(_logger, ex);
            return Task.FromResult(HealthCheckResult.Unhealthy("Background workers health check error", ex));
        }
    }
}

internal static partial class BackgroundWorkersLog
{
    [LoggerMessage(3200, LogLevel.Error, "Background workers health check failed")]
    public static partial void HealthCheckFailed(ILogger logger, Exception exception);
}