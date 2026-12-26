using Geospatial.Application.DTOs;

namespace Geospatial.Application.Interfaces.UseCases;

/// <summary>
/// Searches recorded events. <c>tenantIds</c> is the tenant scope the caller was authorized for; null (service
/// principals only) returns every event, including platform records.
/// </summary>
public interface ISearchGeospatialEventsUseCase
{
    Task<PagedResultDTO<GeospatialEventDTO>> SearchByRadiusAsync(double latitude, double longitude,
        double radiusMeters, IReadOnlyCollection<Guid>? tenantIds, int page, int pageSize,
        CancellationToken cancellationToken = default);

    Task<PagedResultDTO<GeospatialEventDTO>> SearchByPolygonAsync(
        IReadOnlyList<(double Latitude, double Longitude)> polygon, IReadOnlyCollection<Guid>? tenantIds, int page,
        int pageSize, CancellationToken cancellationToken = default);
}
