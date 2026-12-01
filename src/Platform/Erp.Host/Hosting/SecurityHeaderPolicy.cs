using Microsoft.AspNetCore.Http;

namespace Erp.Host.Hosting;

public static class SecurityHeaderPolicy
{
    private const string NonceKey = "CspNonce";

    public static void Apply(IHeaderDictionary headers, HttpContext? context = null)
    {
        var nonce = context?.Items.TryGetValue(NonceKey, out var value) == true && value is string n ? n : null;
        var nonceAttr = nonce != null ? $"'nonce-{nonce}'" : "'unsafe-inline'";

        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";

        // CSP with nonce support for scripts and styles
        // For Blazor Server, we need 'unsafe-inline' for styles as a fallback when nonce is not available
        // Scripts use nonce for inline scripts (Blazor uses inline scripts for component rendering)
        headers["Content-Security-Policy"] = nonce != null
            ? $"default-src 'self'; base-uri 'self'; frame-ancestors 'none'; form-action 'self'; object-src 'none'; img-src 'self' data:; font-src 'self'; style-src 'self' {nonceAttr}; script-src 'self' {nonceAttr}; connect-src 'self' ws: wss:;"
            : "default-src 'self'; base-uri 'self'; frame-ancestors 'none'; form-action 'self'; object-src 'none'; img-src 'self' data:; font-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; connect-src 'self' ws: wss:;";
    }

    public static bool IsSafeCorrelationId(string value) =>
        value.Length is > 0 and <= 64 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');
}
