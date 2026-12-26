using Sentinel.Security.AspNetCore;

namespace RiskEvaluation.Api.Security;

public static class JwtAuthenticationExtensions
{
    /// <summary>
    /// Validates the identity provider's tokens through <c>Sentinel.Security.AspNetCore</c> (ADR-0020) and adds this
    /// service's role policies.
    /// </summary>
    public static IServiceCollection AddRiskEvaluationAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSentinelAuthentication(configuration)
            .AddPolicy(RiskEvaluationPolicies.Read, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(RiskEvaluationRoles.Admin, RiskEvaluationRoles.Read, SentinelPlatformRoles.Read))
            .AddPolicy(RiskEvaluationPolicies.Write, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(RiskEvaluationRoles.Admin, RiskEvaluationRoles.Write));

        return services;
    }
}
