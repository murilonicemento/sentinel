using Sentinel.Security.AspNetCore;

namespace ChannelsService.Api.Security;

public static class JwtAuthenticationExtensions
{
    /// <summary>
    /// Validates the identity provider's tokens through <c>Sentinel.Security.AspNetCore</c> (ADR-0020) and adds this
    /// service's role policies.
    /// </summary>
    public static IServiceCollection AddChannelsServiceAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSentinelAuthentication(configuration)
            .AddPolicy(ChannelsServicePolicies.Read, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(ChannelsServiceRoles.Admin, ChannelsServiceRoles.Read, SentinelPlatformRoles.Read))
            .AddPolicy(ChannelsServicePolicies.Write, policy => policy
                .RequireClaim(SentinelClaims.Subject)
                .RequireRole(ChannelsServiceRoles.Admin, ChannelsServiceRoles.Write));

        services.AddSingleton<TenantAccessEvaluator>();

        return services;
    }
}
