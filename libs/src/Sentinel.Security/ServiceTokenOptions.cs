namespace Sentinel.Security;

/// <summary>
/// Client this service uses to get its own access token from the identity provider (client credentials, ADR-0020).
/// The secret must come from User Secrets, environment variables or a vault.
/// </summary>
public sealed class ServiceTokenOptions
{
    public const string SectionName = "ServiceToken";

    /// <summary>Token endpoint of the realm, for example <c>http://keycloak:8080/realms/sentinel/protocol/openid-connect/token</c>.</summary>
    public string TokenEndpoint { get; set; } = string.Empty;

    public string ClientId { get; set; } = string.Empty;

    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Timeout of each token request, in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 10;
}
