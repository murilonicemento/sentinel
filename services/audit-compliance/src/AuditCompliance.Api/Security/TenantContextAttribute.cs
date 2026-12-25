using AuditCompliance.Api.Errors;
using Sentinel.Metering;
using Microsoft.AspNetCore.Mvc.Filters;
using Sentinel.Security.AspNetCore;

namespace AuditCompliance.Api.Security;

/// <summary>
/// Resolve o tenant da requisição a partir do cabeçalho <c>X-Tenant-Id</c> e o valida contra as
/// claims <c>tenant_id</c> da identidade autenticada. O valor informado pelo cliente nunca é aceito
/// sem essa validação. O valor <c>platform</c> seleciona os registros de ações que não pertencem a
/// nenhum tenant (catálogo de risco, modelo de risco, planos; ADR-0019) e exige o papel
/// <c>Audit.Admin</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class TenantContextAttribute : Attribute, IAsyncActionFilter
{
    public const string HeaderName = "X-Tenant-Id";
    public const string PlatformScope = "platform";
    private const string ItemKey = "AuditCompliance.TenantId";
    private const string PlatformItemKey = "AuditCompliance.PlatformScope";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var httpContext = context.HttpContext;

        if (!httpContext.Request.Headers.TryGetValue(HeaderName, out var values) || values.Count != 1 ||
            string.IsNullOrWhiteSpace(values[0]))
        {
            context.Result = ApiProblems.Create(httpContext, StatusCodes.Status400BadRequest, "TENANT_CONTEXT_REQUIRED",
                $"The {HeaderName} header is required.");
            return;
        }

        if (string.Equals(values[0], PlatformScope, StringComparison.OrdinalIgnoreCase))
        {
            if (!httpContext.User.IsInRole(AuditRoles.Admin))
            {
                context.Result = ApiProblems.Create(httpContext, StatusCodes.Status403Forbidden,
                    "PLATFORM_ACCESS_DENIED", $"Only {AuditRoles.Admin} can read the platform scope.");
                return;
            }

            // Platform records belong to no tenant, so the request is not metered (ADR-0016).
            httpContext.Items[PlatformItemKey] = true;
            await next();
            return;
        }

        if (!Guid.TryParse(values[0], out var tenantId) || tenantId == Guid.Empty)
        {
            context.Result = ApiProblems.Create(httpContext, StatusCodes.Status400BadRequest, "INVALID_TENANT_CONTEXT",
                $"The {HeaderName} header must be a valid UUID or '{PlatformScope}'.");
            return;
        }

        var isMember = httpContext.User.FindAll(SentinelClaims.TenantId)
            .Any(claim => Guid.TryParse(claim.Value, out var memberTenant) && memberTenant == tenantId);

        if (!isMember)
        {
            context.Result = ApiProblems.Create(httpContext, StatusCodes.Status403Forbidden, "TENANT_ACCESS_DENIED",
                "The authenticated identity is not authorized for the requested tenant.");
            return;
        }

        httpContext.Items[ItemKey] = tenantId;
        ApiRequestAttribution.Mark(httpContext, tenantId);
        await next();
    }

    /// <summary>The validated tenant, or <c>null</c> for the platform scope.</summary>
    public static Guid? GetTenantId(HttpContext httpContext)
    {
        if (httpContext.Items.ContainsKey(PlatformItemKey)) return null;

        return httpContext.Items[ItemKey] as Guid? ??
               throw new InvalidOperationException("Tenant context was not resolved for this request.");
    }
}
