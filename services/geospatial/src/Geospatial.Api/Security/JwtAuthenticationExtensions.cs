using Sentinel.Security.AspNetCore;

namespace Geospatial.Api.Security;

public static class JwtAuthenticationExtensions
{
    /// <summary>
    /// Validates the identity provider's tokens through <c>Sentinel.Security.AspNetCore</c> (ADR-0020) and adds this
    /// service's role policies.
    /// </summary>
    public static IServiceCollection AddGeospatialAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSentinelAuthentication(configuration)
            .AddPolicy(GeospatialPolicies.Read, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(GeospatialRoles.Admin, GeospatialRoles.Read))
            .AddPolicy(GeospatialPolicies.SearchEvents, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(GeospatialRoles.Admin, GeospatialRoles.Read, SentinelPlatformRoles.Read))
            .AddPolicy(GeospatialPolicies.Write, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(GeospatialRoles.Admin, GeospatialRoles.Write));

        return services;
    }
}
