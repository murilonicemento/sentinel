using Sentinel.Security.Testing;

namespace ChannelsService.IntegrationTests.Support;

/// <summary>Tokens shaped like the identity provider's, signed by <see cref="TestIdentityProvider"/> (ADR-0020).</summary>
public static class TestTokens
{
    /// <summary>Client id of the calling service in <see cref="Service"/> tokens.</summary>
    public const string ServiceName = "alert-orchestrator";

    public static string User(IEnumerable<string> roles, IEnumerable<string>? tenants = null) =>
        TestIdentityProvider.UserToken("user-1", roles, tenants);

    public static string Service(IEnumerable<string> roles) => TestIdentityProvider.ServiceToken(ServiceName, roles);
}
