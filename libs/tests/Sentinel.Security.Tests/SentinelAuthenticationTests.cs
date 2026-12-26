using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Sentinel.Security.AspNetCore;
using Sentinel.Security.Testing;
using Xunit;

namespace Sentinel.Security.Tests;

/// <summary>Token validation shared by every Api (ADR-0020).</summary>
public sealed class SentinelAuthenticationTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(TestIdentityProvider.Settings);
        builder.Services.AddSentinelAuthentication(builder.Configuration);
        builder.Services.UseTestIdentityProvider();

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapGet("/whoami", (ClaimsPrincipal user) => Results.Ok(new
        {
            name = user.Identity!.Name,
            service = user.IsServicePrincipal(),
            platformRead = user.HasPlatformRead(),
            roles = user.FindAll(SentinelClaims.Role).Select(c => c.Value).ToArray(),
            tenants = user.TenantIds()
        }));
        _app.MapGet("/anonymous", () => "ok").AllowAnonymous();

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private Task<HttpResponseMessage> GetAsync(string path, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client.SendAsync(request);
    }

    [Fact]
    public async Task UserToken_IsAcceptedWithItsRolesAndTenants()
    {
        var response = await GetAsync("/whoami",
            TestIdentityProvider.UserToken("user-1", ["Ingestion.Read"], ["tenant-a", "tenant-b"]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"name\":\"user-1\"", body);
        Assert.Contains("\"service\":false", body);
        Assert.Contains("\"tenants\":[\"tenant-a\",\"tenant-b\"]", body);
    }

    [Fact]
    public async Task ServiceToken_IsNamedByItsClientAndLosesAdminRoles()
    {
        var response = await GetAsync("/whoami",
            TestIdentityProvider.ServiceToken("ingestion", ["TenantsBilling.Read", "TenantsBilling.Admin"]));

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"name\":\"ingestion\"", body);
        Assert.Contains("\"service\":true", body);
        Assert.Contains("\"roles\":[\"TenantsBilling.Read\"]", body);
    }

    [Fact]
    public async Task UserToken_WithPlatformRead_HasPlatformRead()
    {
        var response = await GetAsync("/whoami",
            TestIdentityProvider.UserToken("operator-1", [SentinelPlatformRoles.Read]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"platformRead\":true", body);
        Assert.Contains("\"tenants\":[]", body);
    }

    [Fact]
    public async Task UserToken_WithoutPlatformRead_DoesNotHavePlatformRead()
    {
        var response = await GetAsync("/whoami",
            TestIdentityProvider.UserToken("user-1", ["Ingestion.Read"], ["tenant-a"]));

        Assert.Contains("\"platformRead\":false", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ServiceToken_LosesPlatformRead()
    {
        var response = await GetAsync("/whoami",
            TestIdentityProvider.ServiceToken("ingestion", ["TenantsBilling.Read", SentinelPlatformRoles.Read]));

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"platformRead\":false", body);
        Assert.Contains("\"roles\":[\"TenantsBilling.Read\"]", body);
    }

    [Fact]
    public async Task MissingToken_Returns401_ButAnonymousEndpointsStayOpen()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/whoami", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/anonymous", null)).StatusCode);
    }

    [Fact]
    public async Task TokenSignedWithAnotherKey_Returns401()
    {
        var response = await GetAsync("/whoami", TestIdentityProvider.TokenWithUnknownKey("user-1", ["Ingestion.Read"]));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ExpiredToken_Returns401()
    {
        var response = await GetAsync("/whoami",
            TestIdentityProvider.UserToken("user-1", ["Ingestion.Read"], lifetime: TimeSpan.FromMinutes(-5)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>The HS256 tokens of ADR-0002 are no longer accepted, even with the right issuer and audience.</summary>
    [Fact]
    public async Task SymmetricToken_Returns401()
    {
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = TestIdentityProvider.Issuer,
            Audience = TestIdentityProvider.Audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = "user-1", ["role"] = "Ingestion.Admin" },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes("an-old-hs256-signing-key-with-32-chars!")),
                SecurityAlgorithms.HmacSha256)
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/whoami", token)).StatusCode);
    }

    [Theory]
    [InlineData("Jwt:Issuer", "")]
    [InlineData("Jwt:Audience", "")]
    [InlineData("Jwt:MetadataAddress", "not-a-url")]
    public void InvalidSettings_FailStartupWithTheKeyName(string key, string value)
    {
        var settings = new Dictionary<string, string?>(TestIdentityProvider.Settings) { [key] = value };
        var services = new ServiceCollection();
        services.AddSentinelAuthentication(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        using var provider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IOptions<SentinelJwtOptions>>().Value);
        Assert.Contains(key.Split(':')[1], exception.Message);
    }
}
