using RiskCatalog.Application.DTO;
using Sentinel.Http;

namespace RiskCatalog.Api.OpenApi;

// Hand-written request examples for the OpenAPI document (api-design.md); the other bodies are generated
// from their schema by Sentinel.Http.OpenApiExamples.

public sealed class CreateEventTypeExample : IOpenApiExampleProvider
{
    public object GetExample() => new CreateEventTypeDTO
    {
        Code = "FLOOD",
        Name = "Flood",
        Description = "River or urban flooding caused by heavy rain.",
        IsActive = true
    };
}

public sealed class RiskMatrixExample : IOpenApiExampleProvider
{
    public object GetExample() => new RiskMatrixDTO { EventTypeCode = "FLOOD", SeverityLevel = "High", RiskLevel = "Critical", Version = 1 };
}

public sealed class RegionalRiskParameterExample : IOpenApiExampleProvider
{
    public object GetExample() => new CreateRegionalRiskParameterDTO
    {
        RegionCode = "SP-CAPITAL",
        AdjustmentFactor = 1.2,
        Description = "Sao Paulo capital, dense urban drainage.",
        CenterLatitude = -23.55,
        CenterLongitude = -46.63,
        CoverageRadiusKm = 30
    };
}
