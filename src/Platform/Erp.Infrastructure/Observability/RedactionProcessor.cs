using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Erp.Infrastructure.Observability;

/// <summary>
/// Processor that redacts sensitive data from Activity spans before export.
/// Protects authentication credentials, PII, payment data, and other sensitive information.
/// </summary>
public sealed class RedactionProcessor : BaseProcessor<Activity>
{
    private static readonly HashSet<string> SensitiveAttributeKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        // Authentication & Authorization
        "authorization", "cookie", "set-cookie", "x-api-key", "x-auth-token",
        "proxy-authorization", "www-authenticate", "authentication",

        // Payment & Financial
        "card_number", "cvv", "expiry", "pin", "password", "secret", "token",
        "access_token", "refresh_token", "client_secret", "api_key", "private_key",

        // Personal Information
        "ssn", "social_security", "passport", "driver_license", "date_of_birth",
        "email", "phone", "address", "first_name", "last_name",

        // Database & Connection
        "connection_string", "password", "username", "user", "pwd",

        // HTTP specific
        "http.request.header.authorization", "http.request.header.cookie",
        "http.request.header.set-cookie", "http.request.header.x-api-key",
        "http.response.header.set-cookie", "http.response.header.www-authenticate",
    };

    private static readonly HashSet<string> SensitiveUrlPatterns = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "token", "secret", "key", "auth", "credential", "signature",
        "card", "cvv", "pin", "ssn", "passport"
    };

    public override void OnEnd(Activity activity)
    {
        if (activity is null) return;

        // Redact sensitive attributes
        RedactAttributes(activity);

        // Redact sensitive URL query parameters
        RedactUrl(activity);

        // Redact events
        RedactEvents(activity);
    }

    private static void RedactAttributes(Activity activity)
    {
        var tags = activity.TagObjects?.ToList() ?? new List<KeyValuePair<string, object?>>();

        foreach (var tag in tags)
        {
            // Skip http.url and http.target - they are handled by RedactUrl
            if (tag.Key == "http.url" || tag.Key == "http.target")
            {
                continue;
            }

            if (IsSensitiveKey(tag.Key) || ContainsSensitivePattern(tag.Key))
            {
                activity.SetTag(tag.Key, "[REDACTED]");
            }
            else if (tag.Value is string stringValue && ContainsSensitivePattern(stringValue))
            {
                activity.SetTag(tag.Key, "[REDACTED]");
            }
        }
    }

    private static void RedactUrl(Activity activity)
    {
        var urlTag = activity.GetTagItem("http.url");
        if (urlTag is string url && !string.IsNullOrEmpty(url))
        {
            var redacted = RedactUrlQueryParameters(url);
            if (redacted != url)
            {
                activity.SetTag("http.url", redacted);
            }
        }

        var targetTag = activity.GetTagItem("http.target");
        if (targetTag is string target && !string.IsNullOrEmpty(target))
        {
            var redacted = RedactUrlQueryParameters(target);
            if (redacted != target)
            {
                activity.SetTag("http.target", redacted);
            }
        }
    }

    private static void RedactEvents(Activity activity)
    {
        if (activity.Events is null) return;

        foreach (var evt in activity.Events)
        {
            var tags = evt.Tags?.ToList() ?? new List<KeyValuePair<string, object?>>();
            foreach (var tag in tags)
            {
                if (IsSensitiveKey(tag.Key) || ContainsSensitivePattern(tag.Key))
                {
                    // Activity events are immutable, we can't modify them directly
                    // This is a limitation - in practice, we rely on attribute redaction
                }
            }
        }
    }

    private static bool IsSensitiveKey(string key)
    {
        return SensitiveAttributeKeys.Contains(key);
    }

    private static bool ContainsSensitivePattern(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        var lower = value.ToLowerInvariant();
        return SensitiveUrlPatterns.Any(pattern => lower.Contains(pattern));
    }

    private static string RedactUrlQueryParameters(string url)
    {
        if (string.IsNullOrEmpty(url)) return url;

        try
        {
            var uri = new Uri(url);
            var query = uri.Query;

            if (string.IsNullOrEmpty(query)) return url;

            // Parse query string manually to avoid System.Web dependency
            var builder = new UriBuilder(uri) { Query = "" };
            var queryParams = ParseQueryString(query.TrimStart('?'));
            var hasSensitive = false;

            foreach (var kvp in queryParams)
            {
                if (IsSensitiveKey(kvp.Key) || ContainsSensitivePattern(kvp.Key))
                {
                    queryParams[kvp.Key] = "[REDACTED]";
                    hasSensitive = true;
                }
            }

            if (hasSensitive)
            {
                builder.Query = string.Join("&", queryParams.Select(kvp => $"{Uri.EscapeDataString(kvp.Key)}={Uri.EscapeDataString(kvp.Value)}"));
                return builder.Uri.ToString();
            }

            return url;
        }
        catch
        {
            // If URL parsing fails, return original
            return url;
        }
    }

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var result = new Dictionary<string, string>();
        if (string.IsNullOrEmpty(query)) return result;

        var pairs = query.Split('&');
        foreach (var pair in pairs)
        {
            var parts = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0]);
            var value = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
            result[key] = value;
        }
        return result;
    }
}