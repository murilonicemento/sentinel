using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using ApiGateway.IntegrationTests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.Security.Testing;

namespace ApiGateway.IntegrationTests;

/// <summary>
/// The gateway routes only requests with a valid identity-provider token (ADR-0020). Roles and tenants are not checked
/// here: the token goes on to the service, which decides.
/// </summary>
public sealed class GatewayAuthenticationTests : IAsyncLifetime
{
    // The first route of ocelot.json: GET /gateway/audit-compliance/records -> /api/v1/audit-compliance/records.
    private const string RoutedPath = "/gateway/audit-compliance/records";

    private WebApplication _downstream = null!;
    private readonly ConcurrentQueue<string?> _forwardedAuthorization = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _downstream = builder.Build();
        _downstream.MapGet("/api/v1/audit-compliance/records", (HttpRequest request) =>
        {
            _forwardedAuthorization.Enqueue(request.Headers.Authorization.ToString());
            return Results.Ok();
        });
        await _downstream.StartAsync();
    }

    public async Task DisposeAsync() => await _downstream.DisposeAsync();

    private WebApplicationFactory<Program> Gateway()
    {
        var address = new Uri(_downstream.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single());
        return GatewayFactory.Create(new Dictionary<string, string?>
        {
            ["Routes:0:DownstreamHostAndPorts:0:Host"] = address.Host,
            ["Routes:0:DownstreamHostAndPorts:0:Port"] = address.Port.ToString()
        });
    }

    private static async Task<HttpResponseMessage> GetAsync(WebApplicationFactory<Program> gateway, string? token)
    {
        using var client = gateway.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, RoutedPath);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task ValidUserToken_IsRoutedWithTheTokenToTheService()
    {
        await using var gateway = Gateway();
        var token = TestIdentityProvider.UserToken("user-1", ["Audit.Read"], ["tenant-a"]);

        var response = await GetAsync(gateway, token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal($"Bearer {token}", Assert.Single(_forwardedAuthorization));
    }

    [Fact]
    public async Task ValidServiceToken_IsRouted()
    {
        await using var gateway = Gateway();

        var response = await GetAsync(gateway, TestIdentityProvider.ServiceToken("ingestion", ["TenantsBilling.Read"]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TokenWithoutRolesOfTheService_IsStillRouted_BecauseTheServiceChecksRoles()
    {
        await using var gateway = Gateway();

        var response = await GetAsync(gateway, TestIdentityProvider.UserToken("user-1", []));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public static TheoryData<string, string?> RejectedTokens() => new()
    {
        { "no token", null },
        { "unknown key", TestIdentityProvider.TokenWithUnknownKey("user-1", ["Audit.Read"]) },
        { "another issuer", TestIdentityProvider.TokenFromAnotherIssuer("user-1", ["Audit.Read"]) },
        { "expired", TestIdentityProvider.UserToken("user-1", ["Audit.Read"], lifetime: TimeSpan.FromMinutes(-5)) },
        { "not a JWT", "not-a-token" }
    };

    [Theory]
    [MemberData(nameof(RejectedTokens))]
    public async Task InvalidOrMissingToken_Gets401AndNeverReachesTheService(string _, string? token)
    {
        await using var gateway = Gateway();

        var response = await GetAsync(gateway, token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, header => header.Scheme == "Bearer");
        Assert.Empty(_forwardedAuthorization);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/metrics")]
    public async Task OperationalEndpoints_NeedNoToken(string path)
    {
        await using var gateway = Gateway();
        using var client = gateway.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public void InvalidIdentityProviderSettings_FailAtStartupWithTheKeyName()
    {
        using var gateway = GatewayFactory.Create(new Dictionary<string, string?> { ["Jwt:MetadataAddress"] = "not-a-url" });

        var error = Assert.ThrowsAny<Exception>(() => gateway.CreateClient());
        Assert.Contains("Jwt:MetadataAddress", error.ToString());
    }
}
