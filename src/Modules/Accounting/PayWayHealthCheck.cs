using Erp.Abstractions.Context;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Erp.Modules.Accounting;

/// <summary>
/// Health check for PayWay payment integration.
/// Marked as 'degraded' tag - failure doesn't make the application unhealthy.
/// </summary>
public sealed class PayWayHealthCheck : IHealthCheck
{
    private readonly IPayWayService _payWayService;
    private readonly IOptions<PayWayOptions> _options;
    private readonly ILogger<PayWayHealthCheck> _logger;

    public PayWayHealthCheck(
        IPayWayService payWayService,
        IOptions<PayWayOptions> options,
        ILogger<PayWayHealthCheck> logger)
    {
        _payWayService = payWayService;
        _options = options;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // If PayWay is not configured, return degraded (not unhealthy)
        if (string.IsNullOrWhiteSpace(_options.Value.MerchantId) ||
            string.IsNullOrWhiteSpace(_options.Value.ApiKey) ||
            string.IsNullOrWhiteSpace(_options.Value.PublicBaseUrl))
        {
            return HealthCheckResult.Degraded("PayWay not configured");
        }

        try
        {
            // Validate that the configured URLs are reachable
            var checkoutUrl = _options.Value.CheckoutUrl;
            var checkUrl = _options.Value.CheckTransactionUrl;

            using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };

            // Quick HEAD request to check connectivity
            var checkoutResponse = await httpClient.SendAsync(
                new HttpRequestMessage(HttpMethod.Head, checkoutUrl), cancellationToken);
            var checkResponse = await httpClient.SendAsync(
                new HttpRequestMessage(HttpMethod.Head, checkUrl), cancellationToken);

            if (checkoutResponse.IsSuccessStatusCode || checkoutResponse.StatusCode == System.Net.HttpStatusCode.MethodNotAllowed)
            {
                return HealthCheckResult.Healthy("PayWay endpoints are reachable");
            }

            PayWayHealthLog.CheckoutEndpointDegraded(_logger, checkoutResponse.StatusCode);
            return HealthCheckResult.Degraded($"PayWay checkout endpoint returned {checkoutResponse.StatusCode}");
        }
        catch (OperationCanceledException)
        {
            PayWayHealthLog.CheckTimedOut(_logger);
            return HealthCheckResult.Degraded("PayWay health check timed out");
        }
        catch (Exception ex)
        {
            PayWayHealthLog.CheckFailed(_logger, ex);
            return HealthCheckResult.Degraded($"PayWay unavailable: {ex.Message}");
        }
    }
}

internal static partial class PayWayHealthLog
{
    [LoggerMessage(3500, LogLevel.Warning, "PayWay checkout endpoint returned {StatusCode}")]
    public static partial void CheckoutEndpointDegraded(ILogger logger, System.Net.HttpStatusCode statusCode);

    [LoggerMessage(3501, LogLevel.Warning, "PayWay health check timed out")]
    public static partial void CheckTimedOut(ILogger logger);

    [LoggerMessage(3502, LogLevel.Warning, "PayWay health check failed")]
    public static partial void CheckFailed(ILogger logger, Exception exception);
}