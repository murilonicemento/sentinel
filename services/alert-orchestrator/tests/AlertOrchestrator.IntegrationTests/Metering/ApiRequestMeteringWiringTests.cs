using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using AlertOrchestrator.Infrastructure.Metering;
using AlertOrchestrator.IntegrationTests.Support;

namespace AlertOrchestrator.IntegrationTests.Metering;

/// <summary>API requests reach tenant-usage-events through the real pipeline (ADR-0016).</summary>
public class ApiRequestMeteringWiringTests : IClassFixture<AlertOrchestratorApiFactory>
{
    private readonly AlertOrchestratorApiFactory _factory;

    public ApiRequestMeteringWiringTests(AlertOrchestratorApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ASuccessfulRequest_IsPublishedAsApiRequestUsage()
    {
        var tenant = Guid.NewGuid();

        var response = await _factory.CreateClientWithToken(TestTokens.User(["AlertOrchestrator.Read"], [tenant.ToString()]))
            .GetAsync("/api/v1/alert-orchestrator/alert-windows?region=north");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await ChargedAsync(_factory.Services, _factory.UsageSink, tenant));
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
