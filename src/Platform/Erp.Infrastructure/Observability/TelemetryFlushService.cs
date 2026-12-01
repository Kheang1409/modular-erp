using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Erp.Infrastructure.Observability;

/// <summary>
/// Hosted service that ensures telemetry is flushed on application shutdown.
/// Implements graceful shutdown with configurable timeout.
/// </summary>
public sealed class TelemetryFlushService : IHostedService
{
    private readonly ILogger<TelemetryFlushService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly TelemetryFlushOptions _options;

    public TelemetryFlushService(
        ILogger<TelemetryFlushService> logger,
        TimeProvider timeProvider,
        IConfiguration configuration)
    {
        _logger = logger;
        _timeProvider = timeProvider;
        _options = configuration.GetSection("OpenTelemetry:Flush").Get<TelemetryFlushOptions>()
            ?? new TelemetryFlushOptions();
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var timeout = _options.Timeout;
        var deadline = _timeProvider.GetUtcNow() + timeout;

        TelemetryFlushLog.FlushStarting(_logger, timeout);

        try
        {
            // Flush tracer provider - use the default provider
            var tracerProvider = TracerProvider.Default;
            if (tracerProvider is not null)
            {
                await FlushWithTimeout(tracerProvider, deadline, cancellationToken);
            }

            // Flush meter provider - use reflection to access the default provider
            var meterProviderType = typeof(MeterProvider);
            var defaultProperty = meterProviderType.GetProperty("Default", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (defaultProperty is not null)
            {
                var meterProvider = defaultProperty.GetValue(null) as MeterProvider;
                if (meterProvider is not null)
                {
                    await FlushWithTimeout(meterProvider, deadline, cancellationToken);
                }
            }

            TelemetryFlushLog.FlushCompleted(_logger);
        }
        catch (OperationCanceledException)
        {
            TelemetryFlushLog.FlushCancelled(_logger);
        }
        catch (Exception ex)
        {
            TelemetryFlushLog.FlushError(_logger, ex);
        }
    }

    private static async Task FlushWithTimeout(BaseProvider provider, DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        var remaining = deadline - TimeProvider.System.GetUtcNow();
        if (remaining > TimeSpan.Zero)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(remaining);
            var forceFlushMethod = provider.GetType().GetMethod("ForceFlush", [typeof(CancellationToken)]);
            if (forceFlushMethod is not null)
            {
                await (Task)forceFlushMethod.Invoke(provider, [cts.Token])!;
            }
        }
    }
}

/// <summary>
/// Configuration options for telemetry flush behavior.
/// </summary>
public sealed class TelemetryFlushOptions
{
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
}

internal static partial class TelemetryFlushLog
{
    [LoggerMessage(3400, LogLevel.Information, "Flushing OpenTelemetry data before shutdown (timeout: {Timeout})...")]
    public static partial void FlushStarting(ILogger logger, TimeSpan timeout);

    [LoggerMessage(3401, LogLevel.Information, "OpenTelemetry flush completed successfully")]
    public static partial void FlushCompleted(ILogger logger);

    [LoggerMessage(3402, LogLevel.Warning, "OpenTelemetry flush was cancelled due to shutdown timeout")]
    public static partial void FlushCancelled(ILogger logger);

    [LoggerMessage(3403, LogLevel.Error, "Error flushing OpenTelemetry data during shutdown")]
    public static partial void FlushError(ILogger logger, Exception exception);
}