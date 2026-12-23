using System.Security.Claims;
using Microsoft.Extensions.Options;
using AlertOrchestrator.Api.Metering;

namespace AlertOrchestrator.Api.Security;

/// <summary>
/// Decides whether an authenticated principal may act on a tenant. User tokens must carry the tenant in their
/// <c>tenant_id</c> claims; tokens issued by a trusted service act at platform level and carry no tenant.
/// </summary>
public sealed class TenantAccessEvaluator
{
    private readonly string _userIssuer;
    private readonly IHttpContextAccessor? _httpContextAccessor;

    /// <param name="httpContextAccessor">
    /// When present, each tenant authorized for a user token is marked on the request, so the API request is charged to
    /// it (<see cref="ApiRequestAttribution"/>, ADR-0016).
    /// </param>
    public TenantAccessEvaluator(IOptions<JwtOptions> jwtOptions, IHttpContextAccessor? httpContextAccessor = null)
    {
        _userIssuer = jwtOptions.Value.Issuer;
        _httpContextAccessor = httpContextAccessor;
    }

    public bool IsServicePrincipal(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true &&
        user.FindFirst(SentinelClaims.Issuer)?.Value is { } issuer &&
        issuer != _userIssuer;

    public bool CanAccessTenant(ClaimsPrincipal user, Guid tenantId)
    {
        if (IsServicePrincipal(user)) return true;
        if (!user.FindAll(SentinelClaims.TenantId).Any(claim => Guid.TryParse(claim.Value, out var id) && id == tenantId))
            return false;

        ApiRequestAttribution.Mark(_httpContextAccessor?.HttpContext, tenantId);
        return true;
    }

    public bool CanAccessTenant(ClaimsPrincipal user, string? tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId)) return false;
        if (IsServicePrincipal(user)) return true;
        if (!user.FindAll(SentinelClaims.TenantId).Any(claim =>
                string.Equals(claim.Value, tenantId, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (Guid.TryParse(tenantId, out var id)) ApiRequestAttribution.Mark(_httpContextAccessor?.HttpContext, id);
        return true;
    }

    public IReadOnlyList<string> TenantIds(ClaimsPrincipal user) =>
        user.FindAll(SentinelClaims.TenantId).Select(claim => claim.Value).ToList();
}
