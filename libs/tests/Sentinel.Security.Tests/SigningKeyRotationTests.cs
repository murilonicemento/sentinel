using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Sentinel.Security.AspNetCore;
using Xunit;

namespace Sentinel.Security.Tests;

/// <summary>
/// The identity provider changes its signing keys (a recreated Keycloak, a key rotation): the API reads the new keys
/// from the JWKS while validating the first token signed with them, instead of refusing it.
/// </summary>
public sealed class SigningKeyRotationTests : IAsyncLifetime
{
    private const string Issuer = "https://idp.rotation.test/realms/sentinel";
    private readonly RotatingIdentityProvider _idp = new(Issuer);
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = Issuer,
            ["Jwt:Audience"] = "sentinel",
            ["Jwt:MetadataAddress"] = Issuer + "/.well-known/openid-configuration"
        });
        builder.Services.AddSentinelAuthentication(builder.Configuration);
        // Only the transport is replaced: the configuration manager is the one the API uses in production.
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme,
            options => options.BackchannelHttpHandler = _idp);

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapGet("/whoami", () => "ok");
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<HttpStatusCode> CallAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/whoami");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task FirstTokenSignedWithANewKey_IsAccepted()
    {
        Assert.Equal(HttpStatusCode.OK, await CallAsync(_idp.Token()));

        _idp.Rotate();

        Assert.Equal(HttpStatusCode.OK, await CallAsync(_idp.Token()));
        Assert.Equal(2, _idp.JwksRequests);
    }

    /// <summary>
    /// A key the identity provider no longer publishes stops validating tokens at once, without IdentityModel's
    /// "last known good" configuration accepting them for up to an hour.
    /// </summary>
    [Fact]
    public async Task TokenSignedWithAKeyTheProviderDropped_IsRefused()
    {
        var previous = _idp.Token();
        Assert.Equal(HttpStatusCode.OK, await CallAsync(previous));

        _idp.Rotate();
        Assert.Equal(HttpStatusCode.OK, await CallAsync(_idp.Token()));

        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(previous));
    }

    [Fact]
    public async Task TokensWithKeysTheProviderDoesNotPublish_AreRefusedWithOneJwksReread()
    {
        Assert.Equal(HttpStatusCode.OK, await CallAsync(_idp.Token()));

        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(_idp.TokenWithUnpublishedKey()));
        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(_idp.TokenWithUnpublishedKey()));
        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(_idp.TokenWithUnpublishedKey()));

        Assert.Equal(2, _idp.JwksRequests);
    }

    private sealed class RotatingIdentityProvider(string issuer) : HttpMessageHandler
    {
        private static readonly JsonWebTokenHandler Handler = new();
        private RsaSecurityKey _key = NewKey();
        private int _jwksRequests;

        public int JwksRequests => Volatile.Read(ref _jwksRequests);

        public void Rotate() => _key = NewKey();

        public string Token() => Sign(_key);

        public string TokenWithUnpublishedKey() => Sign(NewKey());

        private static RsaSecurityKey NewKey() => new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString("N") };

        private string Sign(SecurityKey key) => Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = "sentinel",
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = "user-1" },
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
        });

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            string body;
            if (path.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
            {
                body = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["issuer"] = issuer,
                    ["jwks_uri"] = issuer + "/protocol/openid-connect/certs"
                });
            }
            else if (path.EndsWith("/certs", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _jwksRequests);
                var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(_key);
                body = JsonSerializer.Serialize(new
                {
                    keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = jwk.Kid, n = jwk.N, e = jwk.E } }
                });
            }
            else
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}

public sealed class BlockingKeyRefreshSwitchTests
{
    /// <summary>
    /// IdentityModel reads UpdateConfigAsBlocking once, when its first token handler or configuration manager is
    /// created, and keeps the value. A JsonWebTokenHandler created before AddSentinelAuthentication (as
    /// TestIdentityProvider's static one) used to fix it at false for the process, and the first token after a rotation
    /// was refused whenever another test class started first. In a class of its own, with no setup, so nothing sets the
    /// switch before the handler below is created. The switch now comes from runtimeconfig.json
    /// (Directory.Build.props), so it holds whatever runs first. Reads IdentityModel's internal value on purpose: it is
    /// the one the configuration manager uses.
    /// </summary>
    [Fact]
    public void BlockingKeyRefresh_HoldsForTheWholeProcess()
    {
        _ = new JsonWebTokenHandler();
        var switches = typeof(SecurityKey).Assembly.GetType("Microsoft.IdentityModel.Tokens.AppContextSwitches");
        var blocking = switches?.GetProperty("UpdateConfigAsBlocking",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic);

        Assert.NotNull(blocking);
        Assert.Equal(true, blocking.GetValue(null));
    }
}
