using Ingestion.Application.Commands;
using Ingestion.Application.DTO;
using Sentinel.Http;

namespace Ingestion.Api.OpenApi;

// Hand-written request examples for the OpenAPI document (api-design.md); the other bodies are generated
// from their schema by Sentinel.Http.OpenApiExamples.

public sealed class RegisterDataSourceExample : IOpenApiExampleProvider
{
    public object GetExample() => new RegisterDataSourceCommand
    {
        TenantId = Guid.Parse("3fa85f64-5717-4562-b3fc-2c963f66afa6"),
        Name = "Rain gauge - Tiete river",
        DataSourceType = "Sensor",
        MeasurementType = "Rainfall",
        Endpoint = "https://sensors.example.com/rain-gauge-01",
        CollectionFrequency = "Hourly",
        EventPermissions = [new EventTypePermissionDTO { EventDomain = "Climatic", EventType = "Rainfall" }]
    };
}

public sealed class RegisterSensorCollectionExample : IOpenApiExampleProvider
{
    public object GetExample() => new RegisterSensorCollectionCommand
    {
        DatasourceId = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"),
        TenantId = Guid.Parse("3fa85f64-5717-4562-b3fc-2c963f66afa6"),
        CollectedAt = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc),
        Payload = "{\"station\":\"rain-gauge-01\"}",
        SampleSensors =
            [
                new SampleSensorDTO
                {
                    SensorValue = 42.5,
                    Unit = "mm",
                    Latitude = -23.52,
                    Longitude = -46.63,
                    RecordedAt = new DateTime(2026, 1, 15, 11, 55, 0, DateTimeKind.Utc)
                }
            ]
    };
}
