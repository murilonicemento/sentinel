using RiskEvaluation.Application.DTOs;
using RiskEvaluation.Domain.ValueObjects;
using Sentinel.Http;

namespace RiskEvaluation.Api.OpenApi;

// Hand-written request examples for the OpenAPI document (api-design.md); the other bodies are generated
// from their schema by Sentinel.Http.OpenApiExamples.

public sealed class EvaluateRiskExample : IOpenApiExampleProvider
{
    public object GetExample() => new EvaluateRiskRequest
    {
        Latitude = -23,
        Longitude = -46,
        Timestamp = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc),
        Metrics = new RiskMetrics
        {
            TemperatureAnomaly = 2.5,
            HumidityAnomaly = 15,
            WindGust = 60,
            Rainfall = 85,
            PressureChange = -6
        }
    };
}

public sealed class UpdateRiskModelExample : IOpenApiExampleProvider
{
    public object GetExample() => new UpdateRiskModelRequest
    {
        Version = "2026.1",
        Parameters = new Dictionary<string, double> { ["rainfallWeight"] = 0.4, ["windWeight"] = 0.2 },
        Formula = "rainfall * rainfallWeight + windGust * windWeight"
    };
}
