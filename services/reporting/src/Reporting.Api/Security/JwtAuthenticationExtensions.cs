using Sentinel.Security.AspNetCore;

namespace Reporting.Api.Security;

public static class JwtAuthenticationExtensions
{
    /// <summary>
    /// Validates the identity provider's tokens through <c>Sentinel.Security.AspNetCore</c> (ADR-0020) and adds this
    /// service's role policies.
    /// </summary>
    public static IServiceCollection AddReportingAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSentinelAuthentication(configuration)
            .AddPolicy(ReportingPolicies.Read, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(ReportingRoles.Admin, ReportingRoles.Read, SentinelPlatformRoles.Read))
            .AddPolicy(ReportingPolicies.Write, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(ReportingRoles.Admin, ReportingRoles.Write));

        services.AddSingleton<TenantAccessEvaluator>();

        return services;
    }
}
