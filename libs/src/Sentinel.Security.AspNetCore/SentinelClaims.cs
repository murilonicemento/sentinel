namespace Sentinel.Security.AspNetCore;

/// <summary>Claims of the access tokens issued by the platform's identity provider (ADR-0020).</summary>
public static class SentinelClaims
{
    public const string Subject = "sub";
    public const string Role = "role";

    /// <summary>Multi-valued claim with the tenants the user belongs to. Service tokens carry none.</summary>
    public const string TenantId = "tenant_id";

    /// <summary>Client that requested the token; for a service token, the calling service.</summary>
    public const string AuthorizedParty = "azp";

    /// <summary>Set to <see cref="ServicePrincipal"/> only in tokens of the service clients (client credentials).</summary>
    public const string PrincipalType = "sentinel_principal";

    public const string ServicePrincipal = "service";
}
