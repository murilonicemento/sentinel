using Sentinel.Security.AspNetCore;

namespace AlertOrchestrator.Api.Security;

public static class JwtAuthenticationExtensions
{
    /// <summary>
    /// Validates the identity provider's tokens through <c>Sentinel.Security.AspNetCore</c> (ADR-0020) and adds this
    /// service's role policies.
    /// </summary>
    public static IServiceCollection AddAlertOrchestratorAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSentinelAuthentication(configuration)
            .AddPolicy(AlertOrchestratorPolicies.Read, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(AlertOrchestratorRoles.Admin, AlertOrchestratorRoles.Read, SentinelPlatformRoles.Read))
            .AddPolicy(AlertOrchestratorPolicies.Write, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(AlertOrchestratorRoles.Admin, AlertOrchestratorRoles.Write));

        services.AddSingleton<TenantAccessEvaluator>();

        return services;
    }
}
