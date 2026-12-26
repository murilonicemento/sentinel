using System.Security.Claims;
using Sentinel.Metering;
using Sentinel.Security.AspNetCore;

namespace AlertOrchestrator.Api.Security;

/// <summary>
/// Decides whether an authenticated principal may act on a tenant. User tokens must carry the tenant in their
/// <c>tenant_id</c> claims; service tokens (client credentials, ADR-0020) act at platform level and carry no tenant.
/// A user with <c>Platform.Read</c> reads every tenant, but only through <see cref="CanReadTenant(ClaimsPrincipal, Guid)"/>
/// and <see cref="ReadsAllTenants"/>, never through <c>CanAccessTenant</c>, which guards writes (ADR-0022).
/// </summary>
public sealed class TenantAccessEvaluator
{
    private readonly IHttpContextAccessor? _httpContextAccessor;

    /// <param name="httpContextAccessor">
    /// When present, each tenant authorized for a user token is marked on the request, so the API request is charged to
    /// it (<see cref="ApiRequestAttribution"/>, ADR-0016).
    /// </param>
    public TenantAccessEvaluator(IHttpContextAccessor? httpContextAccessor = null)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public bool IsServicePrincipal(ClaimsPrincipal user) => user.IsServicePrincipal();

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

    /// <summary>Whether a read may see this tenant: a member, a service, or a user with <c>Platform.Read</c>.</summary>
    public bool CanReadTenant(ClaimsPrincipal user, Guid tenantId)
    {
        if (CanAccessTenant(user, tenantId)) return true;
        if (!user.HasPlatformRead()) return false;

        PlatformReadAccess.Record(_httpContextAccessor?.HttpContext, tenantId.ToString());
        return true;
    }

    /// <inheritdoc cref="CanReadTenant(ClaimsPrincipal, Guid)"/>
    public bool CanReadTenant(ClaimsPrincipal user, string? tenantId)
    {
        if (CanAccessTenant(user, tenantId)) return true;
        if (string.IsNullOrWhiteSpace(tenantId) || !user.HasPlatformRead()) return false;

        PlatformReadAccess.Record(_httpContextAccessor?.HttpContext, tenantId);
        return true;
    }

    /// <summary>
    /// Whether a read covers every tenant instead of the token's: a service, or a user with <c>Platform.Read</c>.
    /// Only for reads; writes keep the scope of <see cref="IsServicePrincipal"/>.
    /// </summary>
    public bool ReadsAllTenants(ClaimsPrincipal user)
    {
        if (IsServicePrincipal(user)) return true;
        if (!user.HasPlatformRead()) return false;

        PlatformReadAccess.Record(_httpContextAccessor?.HttpContext, null);
        return true;
    }

    public IReadOnlyList<string> TenantIds(ClaimsPrincipal user) =>
        user.FindAll(SentinelClaims.TenantId).Select(claim => claim.Value).ToList();
}
