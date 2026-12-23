using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Ingestion.Infrastructure.Write.Metering;
using Ingestion.IntegrationTests.Stack;
using Xunit;

namespace Ingestion.IntegrationTests.Metering;

/// <summary>API requests reach tenant-usage-events through the real pipeline (ADR-0016).</summary>
[Collection(IngestionStackCollection.Name)]
public class ApiRequestMeteringWiringTests
{
    private readonly IngestionStackFactory _stack;

    public ApiRequestMeteringWiringTests(IngestionStackFactory stack)
    {
        _stack = stack;
    }

    [Fact]
    public async Task ASuccessfulRequest_IsPublishedAsApiRequestUsage()
    {
        var tenant = Guid.NewGuid();

        var response = await _stack.ClientFor("Ingestion.Read", tenant).GetAsync("/api/v1/ingestion/detected-events");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await ChargedAsync(_stack.Services, _stack.UsageSink, tenant));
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
