using AlertOrchestrator.Application.Metering;

namespace AlertOrchestrator.Api.Metering;

/// <summary>
/// Counts each authenticated request to <c>/api/v1</c> that succeeds (status below 400) for the tenant it is charged to
/// (<see cref="ApiRequestAttribution"/>). Refused, invalid and failed requests are not counted (ADR-0016).
/// </summary>
public sealed class ApiRequestMeteringMiddleware
{
    private readonly RequestDelegate _next;

    public ApiRequestMeteringMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext httpContext, IApiRequestMeter meter)
    {
        await _next(httpContext);

        if (!httpContext.Request.Path.StartsWithSegments("/api/v1") ||
            httpContext.User.Identity?.IsAuthenticated != true ||
            httpContext.Response.StatusCode >= StatusCodes.Status400BadRequest)
            return;

        if (ApiRequestAttribution.Resolve(httpContext) is { } tenantId) meter.Count(tenantId);
    }
}
