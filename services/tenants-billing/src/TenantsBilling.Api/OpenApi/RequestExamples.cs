using TenantsBilling.Api.Endpoints;
using Sentinel.Http;

namespace TenantsBilling.Api.OpenApi;

// Hand-written request examples for the OpenAPI document (api-design.md); the other bodies are generated
// from their schema by Sentinel.Http.OpenApiExamples.

public sealed class CreateTenantExample : IOpenApiExampleProvider
{
    public object GetExample() => new CreateTenantRequest("Defesa Civil SP", Guid.Parse("3fa85f64-5717-4562-b3fc-2c963f66afa6"), "SP-CAPITAL",
        "America/Sao_Paulo");
}

public sealed class ChangeTenantStatusExample : IOpenApiExampleProvider
{
    public object GetExample() => new ChangeTenantStatusRequest("Suspended");
}

public sealed class CreatePlanExample : IOpenApiExampleProvider
{
    public object GetExample() => new CreatePlanRequest("Municipal", MaxEventsPerMonth: 100_000, MaxAlertsPerMonth: 500,
        MaxApiRequestsPerMonth: 200_000, MaxChannelsPerMonth: 20_000, SoftLimitPercentage: 80, HardLimitPercentage: 100);
}
