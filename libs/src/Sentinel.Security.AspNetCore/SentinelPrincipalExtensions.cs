using System.Security.Claims;

namespace Sentinel.Security.AspNetCore;

public static class SentinelPrincipalExtensions
{
    /// <summary>
    /// A token of a service client (client credentials): it acts at platform level and carries no tenant (ADR-0002 §5,
    /// ADR-0020).
    /// </summary>
    public static bool IsServicePrincipal(this ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true &&
        user.HasClaim(SentinelClaims.PrincipalType, SentinelClaims.ServicePrincipal);

    /// <summary>
    /// A user with <see cref="SentinelPlatformRoles.Read"/>: reads every tenant and writes none through it
    /// (ADR-0022). Service tokens never have it, because the role is dropped from them at validation.
    /// </summary>
    public static bool HasPlatformRead(this ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true &&
        !user.IsServicePrincipal() &&
        user.HasClaim(SentinelClaims.Role, SentinelPlatformRoles.Read);

    public static IReadOnlyList<string> TenantIds(this ClaimsPrincipal user) =>
        user.FindAll(SentinelClaims.TenantId).Select(claim => claim.Value).ToList();
}
