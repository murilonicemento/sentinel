using System.Net.Http.Headers;
using AlertOrchestrator.Application.Interfaces.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Sentinel.Auditing;
using Sentinel.Metering;
using AlertOrchestrator.IntegrationTests.Metering;
using Sentinel.Security.Testing;

namespace AlertOrchestrator.IntegrationTests.Support;

public sealed class AlertOrchestratorApiFactory : WebApplicationFactory<Program>
{
    public RecordingUsageSink UsageSink { get; } = new();

    public RecordingEventPublisher Events { get; } = new();

    public RecordingAuditPublisher Audit { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:UsePostgreSql", "false");
        builder.UseSetting("Cache:UseRedis", "false");
        foreach (var (key, value) in TestIdentityProvider.Settings) builder.UseSetting(key, value);
        builder.UseSetting("ServiceToken:TokenEndpoint", "https://idp.sentinel.test/realms/sentinel/protocol/openid-connect/token");
        builder.UseSetting("ServiceToken:ClientId", "alert-orchestrator");
        builder.UseSetting("ServiceToken:ClientSecret", "integration-tests-client-secret");

        builder.ConfigureTestServices(services =>
        {
            services.UseTestIdentityProvider();
            services.RemoveAll<IApiRequestUsageSink>();
            services.AddSingleton<IApiRequestUsageSink>(UsageSink);
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IEventPublisher>();
            services.AddSingleton<IEventPublisher>(Events);
            services.RemoveAll<IAuditEventPublisher>();
            services.AddSingleton<IAuditEventPublisher>(Audit);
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
