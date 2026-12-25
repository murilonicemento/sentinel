using Ingestion.Api;
using System.Net.Http.Headers;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Moq;
using Sentinel.Metering;
using Ingestion.IntegrationTests.Metering;
using Sentinel.Security.Testing;

namespace Ingestion.IntegrationTests.V1;

/// <summary>Hosts the API with a mocked mediator, so the HTTP contract is tested without containers.</summary>
public sealed class IngestionV1ApiFactory : WebApplicationFactory<Program>
{
    public RecordingUsageSink UsageSink { get; } = new();

    public Mock<IMediator> Mediator { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in TestIdentityProvider.Settings) builder.UseSetting(key, value);
        builder.UseSetting("ServiceToken:TokenEndpoint", "https://idp.sentinel.test/realms/sentinel/protocol/openid-connect/token");
        builder.UseSetting("ServiceToken:ClientId", "ingestion");
        builder.UseSetting("ServiceToken:ClientSecret", "integration-tests-client-secret");
        // The MinIO client is built while services are registered; it is never called because the mediator is mocked.
        builder.UseSetting("MinIO:AccessKey", "integration-tests-access-key");
        builder.UseSetting("MinIO:SecretKey", "integration-tests-secret-key");

        builder.ConfigureTestServices(services =>
        {
            services.UseTestIdentityProvider();
            services.RemoveAll<IApiRequestUsageSink>();
            services.AddSingleton<IApiRequestUsageSink>(UsageSink);
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IMediator>();
            services.AddSingleton(Mediator.Object);
        });
    }

    public HttpClient CreateClientWithToken(string? token)
    {
        var client = CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
