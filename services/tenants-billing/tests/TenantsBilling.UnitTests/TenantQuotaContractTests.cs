using System.Text.Json;
using TenantsBilling.Application.DTOs;
using TenantsBilling.Domain.Aggregates;
using TenantsBilling.Domain.Enums;

namespace TenantsBilling.UnitTests;

/// <summary>
/// The <c>data</c> of <c>GET /api/v1/tenants-billing/tenants/{id}/quota</c>, which ingestion reads before accepting a
/// collection. The same sample is parsed by ingestion's <c>TenantQuotaGatewayTests</c>.
/// </summary>
public class TenantQuotaContractTests
{
    private const string Sample = """
        {"tenantId":"6f1c0f3e-2b7a-4f0e-9d43-1a2b3c4d5e6f","period":"2026-12","status":"HardLimit","events":{"used":100,"limit":100,"percentage":100,"status":"HardLimit"},"alerts":{"used":8,"limit":10,"percentage":80,"status":"SoftLimit"},"apiRequests":{"used":0,"limit":100,"percentage":0,"status":"WithinLimit"},"channels":{"used":0,"limit":5,"percentage":0,"status":"WithinLimit"}}
        """;

    [Fact]
    public void Quota_IsSerializedAsTheSampleIngestionReads()
    {
        var tenantId = Guid.Parse("6f1c0f3e-2b7a-4f0e-9d43-1a2b3c4d5e6f");
        var plan = new Plan(Guid.NewGuid(), "Pro", 100, 10, 100, 5);
        var usage = TenantUsage.Start(tenantId, "2026-12");
        usage.Record(100, 8, 0, 0, plan, DateTime.UtcNow);

        var json = JsonSerializer.Serialize(TenantQuotaDTO.From(tenantId, usage.QuotaOf(plan)),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal(TenantQuotaStatus.HardLimit, usage.QuotaStatus);
        Assert.Equal(Sample.Trim(), json);
    }
}
