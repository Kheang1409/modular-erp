using Erp.Abstractions.Security;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;

namespace Erp.Host.Hosting;

/// <summary>
/// Middleware that generates a cryptographically secure nonce for Content-Security-Policy
/// and stores it in HttpContext.Items for use by Blazor components and security headers.
/// </summary>
public sealed class CspNonceMiddleware
{
    private readonly RequestDelegate _next;
    private const string NonceKey = "CspNonce";
    private const int NonceByteLength = 32;

    public CspNonceMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Generate a secure random nonce for this request
        var nonceBytes = RandomNumberGenerator.GetBytes(NonceByteLength);
        var nonce = Convert.ToBase64String(nonceBytes);

        // Store in HttpContext.Items for access by other middleware and components
        context.Items[NonceKey] = nonce;

        // Also store in a feature for strongly-typed access
        context.Features.Set(new CspNonceFeature(nonce));

        await _next(context);
    }

    /// <summary>
    /// Gets the CSP nonce for the current request, or generates one if not present.
    /// </summary>
    public static string GetNonce(HttpContext context)
    {
        if (context.Items.TryGetValue(NonceKey, out var value) && value is string nonce)
        {
            return nonce;
        }

        // Fallback: generate if not present (should not happen in normal flow)
        var nonceBytes = RandomNumberGenerator.GetBytes(NonceByteLength);
        nonce = Convert.ToBase64String(nonceBytes);
        context.Items[NonceKey] = nonce;
        return nonce;
    }
}

/// <summary>
/// Extension methods for easy access to CSP nonce.
/// </summary>
public static class CspNonceExtensions
{
    public static string GetCspNonce(this HttpContext context) => CspNonceMiddleware.GetNonce(context);

    public static string GetCspNonce(this IHttpContextAccessor accessor) =>
        accessor.HttpContext?.GetCspNonce() ?? string.Empty;
}