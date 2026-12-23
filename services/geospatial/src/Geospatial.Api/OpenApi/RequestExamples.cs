using Geospatial.Application.DTOs;
using Sentinel.Http;

namespace Geospatial.Api.OpenApi;

// Hand-written request examples for the OpenAPI document (api-design.md); the other bodies are generated
// from their schema by Sentinel.Http.OpenApiExamples.

public sealed class ContainsPointExample : IOpenApiExampleProvider
{
    public object GetExample() => new ContainsPointRequestDTO
    {
        Point = new PointDTO { Latitude = -23.55, Longitude = -46.63 },
        Area = Polygons.Square(-23.60, -46.70, -23.50, -46.60)
    };
}

public sealed class WithinRadiusExample : IOpenApiExampleProvider
{
    public object GetExample() => new WithinRadiusRequestDTO
    {
        Center = new PointDTO { Latitude = -23.55, Longitude = -46.63 },
        Point = new PointDTO { Latitude = -23.56, Longitude = -46.65 },
        Radius = new RadiusDTO { Value = 5, Unit = "Kilometers" }
    };
}

public sealed class IntersectsExample : IOpenApiExampleProvider
{
    public object GetExample() => new IntersectsRequestDTO
    {
        PolygonA = Polygons.Square(-23.60, -46.70, -23.50, -46.60),
        PolygonB = Polygons.Square(-23.55, -46.65, -23.45, -46.55)
    };
}

internal static class Polygons
{
    public static PolygonDTO Square(double south, double west, double north, double east) => new()
    {
        Coordinates =
        [
            new PointDTO { Latitude = south, Longitude = west },
            new PointDTO { Latitude = south, Longitude = east },
            new PointDTO { Latitude = north, Longitude = east },
            new PointDTO { Latitude = north, Longitude = west },
            new PointDTO { Latitude = south, Longitude = west }
        ]
    };
}
