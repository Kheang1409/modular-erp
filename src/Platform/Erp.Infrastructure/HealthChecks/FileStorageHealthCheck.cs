using Erp.Abstractions.Files;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace Erp.Infrastructure.HealthChecks;

/// <summary>
/// Health check for file storage (Local or S3).
/// </summary>
public sealed class FileStorageHealthCheck : IHealthCheck
{
    private readonly IFileStorage _storage;
    private readonly ILogger<FileStorageHealthCheck> _logger;

    public FileStorageHealthCheck(IFileStorage storage, ILogger<FileStorageHealthCheck> logger)
    {
        _storage = storage;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            // Test storage accessibility with a small probe operation
            var testKey = $"health-check/{Guid.NewGuid():N}.probe";
            using var testStream = new MemoryStream([1, 2, 3, 4, 5]);
            await _storage.WriteAsync(testKey, testStream, "application/octet-stream", cancellationToken);
            await _storage.DeleteAsync(testKey, cancellationToken);

            return HealthCheckResult.Healthy("File storage is accessible");
        }
        catch (Exception ex)
        {
            FileStorageLog.HealthCheckFailed(_logger, ex);
            return HealthCheckResult.Unhealthy("File storage is unavailable", ex);
        }
    }
}

internal static partial class FileStorageLog
{
    [LoggerMessage(3210, LogLevel.Error, "File storage health check failed")]
    public static partial void HealthCheckFailed(ILogger logger, Exception exception);
}