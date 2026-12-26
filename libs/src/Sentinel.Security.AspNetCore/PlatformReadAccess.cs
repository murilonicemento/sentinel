using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Sentinel.Security.AspNetCore;

/// <summary>
/// Logs each read that only <see cref="SentinelPlatformRoles.Read"/> authorized (ADR-0022 §4): who read, which tenant
/// (none for a listing of every tenant) and which route. The trace id is on every log event already (ADR-0004).
/// </summary>
public static class PlatformReadAccess
{
    private const string LoggerCategory = "Sentinel.Security.PlatformRead";

    private static readonly Action<ILogger, string?, string, string, string, Exception?> LogRead =
        LoggerMessage.Define<string?, string, string, string>(LogLevel.Information, new EventId(1, "PlatformRead"),
            "Platform read by {Subject} of tenant {TenantId} on {Method} {Path}");

    /// <param name="httpContext">The request; nothing is logged without one.</param>
    /// <param name="tenantId">The tenant read, or <c>null</c> when the read covers every tenant.</param>
    public static void Record(HttpContext? httpContext, string? tenantId)
    {
        if (httpContext?.RequestServices.GetService<ILoggerFactory>() is not { } loggerFactory) return;

        LogRead(loggerFactory.CreateLogger(LoggerCategory), httpContext.User.FindFirst(SentinelClaims.Subject)?.Value,
            tenantId ?? "*", httpContext.Request.Method, httpContext.Request.Path.Value ?? string.Empty, null);
    }
}
