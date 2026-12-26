using AuditCompliance.Application.DTOs;
using Sentinel.Http;

namespace AuditCompliance.Api.OpenApi;

// Hand-written request examples for the OpenAPI document (api-design.md); the other bodies are generated
// from their schema by Sentinel.Http.OpenApiExamples.

public sealed class AuditExportExample : IOpenApiExampleProvider
{
    public object GetExample() => new AuditExportRequestDTO
    {
        Format = "csv",
        From = "2026-01-01T00:00:00Z",
        To = "2026-01-31T23:59:59Z",
        EventType = "TenantUpdated",
        SourceService = "tenants-billing"
    };
}
