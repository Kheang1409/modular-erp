using Erp.Abstractions.Security;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;

namespace Erp.Web.Security;

/// <summary>
/// Provides the CSP nonce for the current request to Blazor components.
/// This enables components to add the nonce attribute to inline scripts and styles.
/// </summary>
public sealed class CspNonceProvider
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private string? _cachedNonce;

    public CspNonceProvider(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>
    /// Gets the CSP nonce for the current request.
    /// Returns empty string if not available (e.g., during prerendering or outside HTTP context).
    /// </summary>
    public string GetNonce()
    {
        if (_cachedNonce != null)
            return _cachedNonce;

        var context = _httpContextAccessor.HttpContext;
        if (context == null)
            return string.Empty;

        // Try to get from feature first (strongly typed)
        var feature = context.Features.Get<CspNonceFeature>();
        if (feature != null)
        {
            _cachedNonce = feature.Nonce;
            return _cachedNonce;
        }

        // Fallback to Items
        if (context.Items.TryGetValue("CspNonce", out var value) && value is string nonce)
        {
            _cachedNonce = nonce;
            return _cachedNonce;
        }

        return string.Empty;
    }

    /// <summary>
    /// Gets the nonce attribute string for use in HTML elements (e.g., nonce="abc123").
    /// Returns empty string if no nonce is available.
    /// </summary>
    public string GetNonceAttribute()
    {
        var nonce = GetNonce();
        return string.IsNullOrEmpty(nonce) ? string.Empty : $"nonce=\"{nonce}\"";
    }
}