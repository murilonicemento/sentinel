using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Reporting.Infrastructure.Metering;
using Reporting.IntegrationTests.Metering;

namespace Reporting.IntegrationTests.Support;

/// <summary>
/// The reporting API on a real PostgreSQL (the authoritative store, ADR-0013). Elasticsearch, Redis and Kafka are not
/// running: the index and the cache are derived and their failures do not fail a request.
/// </summary>
public sealed class ReportingApiFactory : WebApplicationFactory<Reporting.Api.Program>, IAsyncLifetime
{
    public RecordingUsageSink UsageSink { get; } = new();

    private readonly ReportingDatabase _database = new();

    public ReportingDatabase Database => _database;

    public Task InitializeAsync() => _database.InitializeAsync();

    Task IAsyncLifetime.DisposeAsync() => _database.DisposeAsync();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Reporting", _database.ConnectionString);
        builder.UseSetting("Jwt:Issuer", TestTokens.Issuer);
        builder.UseSetting("Jwt:Audience", TestTokens.Audience);
        builder.UseSetting("Jwt:SigningKey", TestTokens.SigningKey);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IApiRequestUsageSink>();
            services.AddSingleton<IApiRequestUsageSink>(UsageSink);
        });
    }

    public HttpClient CreateClientWithToken(string? token)
    {
        var client = CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public HttpClient CreateReaderClient(params string[] tenants) =>
        CreateClientWithToken(TestTokens.User(["Reporting.Read"], tenants));

    public HttpClient CreateWriterClient(params string[] tenants) =>
        CreateClientWithToken(TestTokens.User(["Reporting.Write"], tenants));
}
