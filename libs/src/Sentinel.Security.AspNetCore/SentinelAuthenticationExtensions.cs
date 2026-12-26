using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Sentinel.Security.AspNetCore;

public static class SentinelAuthenticationExtensions
{
    private const string UpdateConfigAsBlockingSwitch = "Switch.Microsoft.IdentityModel.UpdateConfigAsBlocking";

    /// <summary>
    /// Validates the identity provider's access tokens (ADR-0020): RS256 only, with the keys of the JWKS, the issuer,
    /// the audience and the lifetime; claims are kept as issued (<c>sub</c>, <c>role</c>, <c>tenant_id</c>). Every
    /// endpoint requires an authenticated identity unless it allows anonymous access. The service adds its own role
    /// policies to the returned builder.
    /// </summary>
    public static AuthorizationBuilder AddSentinelAuthentication(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<SentinelJwtOptions>()
            .Bind(configuration.GetSection(SentinelJwtOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(options => Uri.TryCreate(options.MetadataAddress, UriKind.Absolute, out _),
                "Jwt:MetadataAddress must be an absolute URL.")
            .ValidateOnStart();

        // When a token names a signing key the API does not know (the identity provider changed its keys), IdentityModel
        // rereads the JWKS and validates again; by default the reread runs in the background and the token is checked
        // against the old keys, so the first request after a key change was refused with 401. Blocking makes that
        // request wait for the new keys. Rereads stay limited to one per RefreshInterval (5 min), so tokens with keys
        // the provider never published do not reach it on every request. IdentityModel reads the switch once, when its
        // first token handler or configuration manager is created, so the hosts of this repository get it from
        // runtimeconfig.json (Directory.Build.props); setting it here covers a host without that file, as long as
        // nothing created one of them before.
        AppContext.SetSwitch(UpdateConfigAsBlockingSwitch, true);
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<SentinelJwtOptions>>((options, jwtOptions) =>
            {
                var jwt = jwtOptions.Value;
                options.MetadataAddress = jwt.MetadataAddress;
                options.RequireHttpsMetadata = jwt.RequireHttpsMetadata;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    NameClaimType = SentinelClaims.Subject,
                    RoleClaimType = SentinelClaims.Role,
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        if (context.Principal is { } principal && principal.IsServicePrincipal())
                            NormalizeServicePrincipal(principal);
                        return Task.CompletedTask;
                    }
                };
            });

        // The JWKS is the only source of signing keys: a key the identity provider stopped publishing (a recreated
        // Keycloak, a key removed after a leak) stops validating tokens at once. IdentityModel's "last known good"
        // configuration would accept tokens signed with the previous keys for up to an hour. Registered after
        // AddJwtBearer, so it runs once the configuration manager exists.
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            if (options.ConfigurationManager is BaseConfigurationManager manager)
                manager.UseLastKnownGoodConfiguration = false;
        });

        return services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    }

    // A service token names the calling service in azp (its client id); sub is the id of its service account, which
    // means nothing in audit records, so the client id takes its place. Admin roles are never granted to a service
    // (ADR-0002 §4), nor Platform.Read, which is a person's role (ADR-0022): one assigned by mistake in the identity
    // provider is dropped here.
    private static void NormalizeServicePrincipal(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity identity) return;

        if (identity.FindFirst(SentinelClaims.AuthorizedParty)?.Value is { Length: > 0 } clientId)
        {
            foreach (var subject in identity.FindAll(SentinelClaims.Subject).ToList()) identity.RemoveClaim(subject);
            identity.AddClaim(new Claim(SentinelClaims.Subject, clientId));
        }

        foreach (var role in identity.FindAll(SentinelClaims.Role).ToList())
        {
            if (role.Value.EndsWith(".Admin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(role.Value, SentinelPlatformRoles.Read, StringComparison.OrdinalIgnoreCase))
                identity.RemoveClaim(role);
        }
    }
}
