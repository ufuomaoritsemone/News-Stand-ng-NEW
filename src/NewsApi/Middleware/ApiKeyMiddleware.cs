using System.Security.Cryptography;
using System.Text;

namespace NewsApi.Middleware;

/// <summary>
/// Fix #7: Validates X-Api-Key header for write/admin endpoints using a Default-Deny policy.
/// Read endpoints (GET, HEAD, OPTIONS) and explicit public mobile client telemetry endpoints
/// remain accessible without an API key.
/// </summary>
public class ApiKeyMiddleware
{
    private const string ApiKeyHeaderName = "X-Api-Key";
    private readonly RequestDelegate _next;
    private readonly ILogger<ApiKeyMiddleware> _logger;

    public ApiKeyMiddleware(RequestDelegate next, ILogger<ApiKeyMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, IConfiguration config, IHostEnvironment env)
    {
        var method = context.Request.Method;
        var rawPath = context.Request.Path.Value ?? string.Empty;
        var path = rawPath.Length > 1 ? rawPath.TrimEnd('/') : rawPath;

        // Non-API paths (e.g. swagger, health checks, static root) bypass API key validation
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        // Whitelisted public client endpoints for mobile app telemetry & feedback
        if (IsPublicClientEndpoint(path, method))
        {
            await _next(context);
            return;
        }

        // Safe public read GET / HEAD / OPTIONS endpoints that do NOT expose sensitive administrative data
        if ((HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
            && !IsSensitiveAdminEndpoint(path))
        {
            await _next(context);
            return;
        }

        var configuredKey = config["ApiKey"]
            ?? config["API_KEY"]
            ?? Environment.GetEnvironmentVariable("API_KEY");

        // Hardening Step 3: Fail-closed in Staging / Production if ApiKey is missing
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            if (env.IsProduction() || env.IsStaging())
            {
                _logger.LogCritical("Authentication failure: ApiKey is not configured on this server in {Env} mode.", env.EnvironmentName);
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(
                    """{"error":{"code":"SERVICE_UNAVAILABLE","message":"API authentication is not configured for this server."}}""");
                return;
            }

            // In local development only, permit open pass-through with warning
            await _next(context);
            return;
        }

        bool isValid = false;
        if (context.Request.Headers.TryGetValue(ApiKeyHeaderName, out var providedKey) &&
            !string.IsNullOrEmpty(providedKey))
        {
            var providedBytes = Encoding.UTF8.GetBytes(providedKey.ToString());
            var configuredBytes = Encoding.UTF8.GetBytes(configuredKey);
            isValid = CryptographicOperations.FixedTimeEquals(providedBytes, configuredBytes);
        }

        if (!isValid)
        {
            _logger.LogWarning("Unauthorized {Method} request to {Path} from {IP}. Invalid or missing API key.",
                method, path, context.Connection.RemoteIpAddress);

            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                """{"error":{"code":"UNAUTHORIZED","message":"A valid X-Api-Key header is required."}}""");
            return;
        }

        await _next(context);
    }

    /// <summary>
    /// Identifies sensitive administrative inspection endpoints that require authentication
    /// even when invoked via GET (e.g. user feedback dumps, raw telemetry events, aggregate metrics).
    /// </summary>
    private static bool IsSensitiveAdminEndpoint(string path)
    {
        if (path.Equals("/api/v1/feedback", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/health/details", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/v1/health/details", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/v1/comments/flagged", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/v1/categorizer/corrections", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/v1/categorizer/model", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (path.StartsWith("/api/v1/analytics/summary", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/v1/analytics/events", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/v1/settings", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/v1/recap/admin", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/v1/seo/search-analytics", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/v1/seo/crawl-diagnostics", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/seo/search-analytics", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/api/seo/crawl-diagnostics", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Identifies unauthenticated write endpoints required by mobile client apps
    /// for telemetry, interaction analytics, and user feedback submission.
    /// </summary>
    private static bool IsPublicClientEndpoint(string path, string method)
    {
        // Public contact info (WhatsApp number & admin email configuration)
        if (HttpMethods.IsGet(method) && path.Equals("/api/v1/feedback/contact-info", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Public mobile client user feedback submission (POST only)
        if (HttpMethods.IsPost(method) && path.Equals("/api/v1/feedback", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Public mobile client event telemetry ingest (POST only)
        if (HttpMethods.IsPost(method) && path.Equals("/api/v1/analytics", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Mobile impression, click tracking, and on-demand AI Executive Briefing generation
        if (HttpMethods.IsPost(method) &&
            path.StartsWith("/api/v1/articles/", StringComparison.OrdinalIgnoreCase) &&
            (path.EndsWith("/track-impression", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith("/track-click", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith("/ai-summary", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Public story discussion commenting, voting, and reporting (POST only)
        if (HttpMethods.IsPost(method) &&
            (path.StartsWith("/api/v1/articles/", StringComparison.OrdinalIgnoreCase) && path.EndsWith("/comments", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith("/api/v1/comments/", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Public reader authentication and verification endpoints (Google OAuth & Email OTP)
        if (path.StartsWith("/api/v1/auth", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }
}

