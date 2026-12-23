using Reporting.Api.Controllers;
using Sentinel.Http;

namespace Reporting.Api.OpenApi;

// Hand-written request examples for the OpenAPI document (api-design.md); the other bodies are generated
// from their schema by Sentinel.Http.OpenApiExamples.

public sealed class ReportingEventExample : IOpenApiExampleProvider
{
    public object GetExample() => new ReportingEventRequest
    {
        EventId = "alert:3fa85f64-5717-4562-b3fc-2c963f66afa6:1",
        EventType = "AlertTriggered",
        TenantId = "tenant-a",
        Region = "SP-CAPITAL",
        Severity = "High",
        Channel = "none",
        RiskScore = 0.82,
        Status = "Triggered",
        Timestamp = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc)
    };
}
