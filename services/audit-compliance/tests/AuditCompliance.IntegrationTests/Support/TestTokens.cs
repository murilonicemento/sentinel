using System.Net.Http.Headers;
using Sentinel.Security.Testing;

namespace AuditCompliance.IntegrationTests.Support;

/// <summary>Tokens shaped like the identity provider's, signed by <see cref="TestIdentityProvider"/> (ADR-0020).</summary>
public static class TestTokens
{
    public static string Create(string subject, string[] roles, Guid[] tenants) =>
        TestIdentityProvider.UserToken(subject, roles, tenants.Select(tenant => tenant.ToString()));

    public static HttpClient Authorize(this HttpClient client, string token, Guid? tenantId)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (tenantId is not null) client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        return client;
    }
}
