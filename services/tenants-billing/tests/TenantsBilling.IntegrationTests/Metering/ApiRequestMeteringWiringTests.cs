using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using TenantsBilling.Infrastructure.Metering;
using TenantsBilling.IntegrationTests.Support;

namespace TenantsBilling.IntegrationTests.Metering;

/// <summary>API requests reach tenant-usage-events through the real pipeline (ADR-0016).</summary>
public class ApiRequestMeteringWiringTests : IClassFixture<TenantsBillingApiFactory>
{
    private readonly TenantsBillingApiFactory _factory;

    public ApiRequestMeteringWiringTests(TenantsBillingApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ASuccessfulRequest_IsPublishedAsApiRequestUsage()
    {
        var tenant = Guid.NewGuid();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokens.User(["TenantsBilling.Read"], [tenant]));

        var response = await client.GetAsync("/api/v1/tenants-billing/tenants");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await ChargedAsync(_factory.Services, _factory.UsageSink, tenant));
    }

    [Fact]
    public async Task AServiceTokenRequest_IsNotCharged()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokens.Service(["TenantsBilling.Read"]));
        var before = _factory.UsageSink.Published.Count;

        var response = await client.GetAsync("/api/v1/tenants-billing/tenants");
        await _factory.Services.GetRequiredService<ApiRequestMeter>().FlushAsync(CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(before, _factory.UsageSink.Published.Count);
    }

    /// <summary>Flushes the meter until the tenant's requests show up (the count runs after the response is sent).</summary>
    private static async Task<long> ChargedAsync(IServiceProvider services, RecordingUsageSink sink, Guid tenant)
    {
        var meter = services.GetRequiredService<ApiRequestMeter>();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            await meter.FlushAsync(CancellationToken.None);
            var charged = sink.Published.Where(u => u.TenantId == tenant).Sum(u => u.ApiRequests);
            if (charged > 0 || DateTime.UtcNow > deadline) return charged;
            await Task.Delay(50);
        }
    }
}
