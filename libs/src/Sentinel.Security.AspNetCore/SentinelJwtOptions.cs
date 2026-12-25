using System.ComponentModel.DataAnnotations;

namespace Sentinel.Security.AspNetCore;

/// <summary>
/// Where the access tokens come from (ADR-0020). Only public data: the keys are read from the identity provider's
/// JWKS through <see cref="MetadataAddress"/>, so no signing key is configured in the services.
/// </summary>
public sealed class SentinelJwtOptions
{
    public const string SectionName = "Jwt";

    /// <summary>Expected <c>iss</c>: the realm URL as the identity provider publishes it to clients.</summary>
    [Required] public string Issuer { get; set; } = string.Empty;

    [Required] public string Audience { get; set; } = string.Empty;

    /// <summary>
    /// OpenID Connect discovery document, read by the service. It may use an internal address (for example
    /// <c>http://keycloak:8080/...</c> in compose) while <see cref="Issuer"/> keeps the public one.
    /// </summary>
    [Required] public string MetadataAddress { get; set; } = string.Empty;

    /// <summary>Requires HTTPS for <see cref="MetadataAddress"/>. Only local environments turn it off.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;
}
