using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Sentinel.Security.Testing;

namespace ApiGateway.IntegrationTests.Support;

/// <summary>The gateway with the test identity provider (ADR-0020) and optional extra settings.</summary>
public static class GatewayFactory
{
    public static WebApplicationFactory<Program> Create(IReadOnlyDictionary<string, string?>? settings = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in TestIdentityProvider.Settings) builder.UseSetting(key, value);
            // Added after Program's ocelot.json, so these settings win over it (for example a route's downstream).
            if (settings is not null)
                builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
            builder.ConfigureTestServices(services => services.UseTestIdentityProvider());
        });
}
