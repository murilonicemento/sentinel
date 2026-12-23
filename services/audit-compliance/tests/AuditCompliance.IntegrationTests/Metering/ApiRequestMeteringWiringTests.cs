using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using AuditCompliance.Infrastructure.Metering;
using AuditCompliance.IntegrationTests.Support;

namespace AuditCompliance.IntegrationTests.Metering;

/// <summary>API requests reach tenant-usage-events through the real pipeline (ADR-0016).</summary>
public class ApiRequestMeteringWiringTests : IClassFixture<AuditComplianceApiFactory>
{
    private readonly AuditComplianceApiFactory _factory;

    public ApiRequestMeteringWiringTests(AuditComplianceApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ARequestOfAMultiTenantIdentity_IsChargedToTheTenantOfItsHeader()
    {
        var tenant = Guid.NewGuid();
        var other = Guid.NewGuid();
        var client = _factory.CreateClient()
            .Authorize(TestTokens.Create("auditor", ["Audit.Read"], [tenant, other]), tenant);

        var response = await client.GetAsync(
            "/api/v1/audit-compliance/records?from=2026-02-01T00:00:00Z&to=2026-02-02T00:00:00Z");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await ChargedAsync(_factory.Services, _factory.UsageSink, tenant));
        Assert.DoesNotContain(_factory.UsageSink.Published, u => u.TenantId == other);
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
