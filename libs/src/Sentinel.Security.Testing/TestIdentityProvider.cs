using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Sentinel.Security.Testing;

/// <summary>
/// Stands in for the identity provider in tests (ADR-0020): issues RS256 tokens shaped like the realm's (<c>sub</c>,
/// <c>role</c>, <c>tenant_id</c>, <c>azp</c>, <c>sentinel_principal</c>) with a key generated per test run, and makes
/// the API validate them without fetching the discovery document.
/// </summary>
public static class TestIdentityProvider
{
    // The claim names of Sentinel.Security.AspNetCore.SentinelClaims, repeated here: a .Testing lib may not reference
    // an .AspNetCore one (ADR-0017), and a test that disagrees with the lib fails anyway.
    private const string Subject = "sub";
    private const string Role = "role";
    private const string TenantId = "tenant_id";
    private const string AuthorizedParty = "azp";
    private const string PrincipalType = "sentinel_principal";

    public const string Issuer = "https://idp.sentinel.test/realms/sentinel";
    public const string Audience = "sentinel";
    public const string MetadataAddress = Issuer + "/.well-known/openid-configuration";

    private static readonly RsaSecurityKey SigningKey = new(RSA.Create(2048)) { KeyId = "sentinel-test" };
    private static readonly SigningCredentials Credentials = new(SigningKey, SecurityAlgorithms.RsaSha256);
    private static readonly JsonWebTokenHandler TokenHandler = new();

    /// <summary>The <c>Jwt:*</c> settings an API needs to start; merge them into the test configuration.</summary>
    public static IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>
    {
        ["Jwt:Issuer"] = Issuer,
        ["Jwt:Audience"] = Audience,
        ["Jwt:MetadataAddress"] = MetadataAddress
    };

    /// <summary>Validates tokens with the test key instead of the identity provider's JWKS.</summary>
    public static IServiceCollection UseTestIdentityProvider(this IServiceCollection services)
    {
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
            configuration.SigningKeys.Add(SigningKey);
            options.Configuration = configuration;
            options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
        });
        return services;
    }

    public static string UserToken(string subject, IEnumerable<string> roles, IEnumerable<string>? tenants = null,
        TimeSpan? lifetime = null) =>
        Create(new Dictionary<string, object>
        {
            [Subject] = subject,
            [AuthorizedParty] = "sentinel-cli",
            [Role] = roles.ToArray(),
            [TenantId] = (tenants ?? []).ToArray()
        }, lifetime);

    /// <summary>A service client's token, as client credentials returns it: no tenant, the client id in azp.</summary>
    public static string ServiceToken(string clientId, IEnumerable<string> roles, TimeSpan? lifetime = null) =>
        Create(new Dictionary<string, object>
        {
            [Subject] = Guid.NewGuid().ToString(),
            [AuthorizedParty] = clientId,
            [PrincipalType] = "service",
            [Role] = roles.ToArray()
        }, lifetime);

    /// <summary>A token signed with another key, for negative tests.</summary>
    public static string TokenWithUnknownKey(string subject, IEnumerable<string> roles)
    {
        var otherKey = new RsaSecurityKey(RSA.Create(2048)) { KeyId = "unknown" };
        return TokenHandler.CreateToken(Descriptor(new Dictionary<string, object>
        {
            [Subject] = subject,
            [Role] = roles.ToArray()
        }, null, new SigningCredentials(otherKey, SecurityAlgorithms.RsaSha256)));
    }

    /// <summary>A token signed with the test key from another issuer, for negative tests.</summary>
    public static string TokenFromAnotherIssuer(string subject, IEnumerable<string> roles)
    {
        var descriptor = Descriptor(new Dictionary<string, object>
        {
            [Subject] = subject,
            [Role] = roles.ToArray()
        }, null, Credentials);
        descriptor.Issuer = "https://another-idp.test/realms/sentinel";
        return TokenHandler.CreateToken(descriptor);
    }

    /// <summary>A token with exactly these claims, signed with the test key, for tests of a specific claim shape.</summary>
    public static string Create(Dictionary<string, object> claims, TimeSpan? lifetime = null) =>
        TokenHandler.CreateToken(Descriptor(claims, lifetime, Credentials));

    private static SecurityTokenDescriptor Descriptor(Dictionary<string, object> claims, TimeSpan? lifetime,
        SigningCredentials credentials)
    {
        var now = DateTime.UtcNow;
        var expires = now + (lifetime ?? TimeSpan.FromMinutes(5));
        return new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            IssuedAt = lifetime is { } l && l < TimeSpan.Zero ? expires.AddMinutes(-5) : now,
            NotBefore = lifetime is { } m && m < TimeSpan.Zero ? expires.AddMinutes(-5) : now,
            Expires = expires,
            Claims = claims,
            SigningCredentials = credentials
        };
    }
}
