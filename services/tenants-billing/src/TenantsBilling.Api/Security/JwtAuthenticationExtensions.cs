using Sentinel.Security.AspNetCore;

namespace TenantsBilling.Api.Security;

public static class JwtAuthenticationExtensions
{
    /// <summary>
    /// Validates the identity provider's tokens through <c>Sentinel.Security.AspNetCore</c> (ADR-0020) and adds this
    /// service's role policies.
    /// </summary>
    public static IServiceCollection AddTenantsBillingAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSentinelAuthentication(configuration)
            .AddPolicy(TenantsBillingPolicies.Read, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(TenantsBillingRoles.Admin, TenantsBillingRoles.Read, SentinelPlatformRoles.Read))
            .AddPolicy(TenantsBillingPolicies.Write, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(TenantsBillingRoles.Admin, TenantsBillingRoles.Write))
            .AddPolicy(TenantsBillingPolicies.Admin, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(TenantsBillingRoles.Admin));

        services.AddSingleton<TenantAccessEvaluator>();

        return services;
    }
}
