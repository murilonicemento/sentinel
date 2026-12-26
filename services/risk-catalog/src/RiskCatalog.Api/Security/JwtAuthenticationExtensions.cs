using Sentinel.Security.AspNetCore;

namespace RiskCatalog.Api.Security;

public static class JwtAuthenticationExtensions
{
    /// <summary>
    /// Validates the identity provider's tokens through <c>Sentinel.Security.AspNetCore</c> (ADR-0020) and adds this
    /// service's role policies.
    /// </summary>
    public static IServiceCollection AddRiskCatalogAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSentinelAuthentication(configuration)
            .AddPolicy(RiskCatalogPolicies.Read, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(RiskCatalogRoles.Admin, RiskCatalogRoles.Read, SentinelPlatformRoles.Read))
            .AddPolicy(RiskCatalogPolicies.Write, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(RiskCatalogRoles.Admin, RiskCatalogRoles.Write));

        return services;
    }
}
