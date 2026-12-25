using Geospatial.Domain.Events;

namespace Geospatial.Domain.Repositories;

public interface IGeospatialEventRepository
{
    public Task IndexAsync(GeospatialOperationEvent evt, CancellationToken cancellationToken = default);

    /// <summary>Pages events within the radius, newest first, limited to <paramref name="tenantIds"/>.</summary>
    /// <param name="tenantIds">
    /// Tenants whose events may be returned; null returns every event, including platform records (service
    /// principals only).
    /// </param>
    public Task<GeospatialEventPage> SearchByPointAsync(double lat, double lon, double radiusMeters,
        IReadOnlyCollection<Guid>? tenantIds, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>Pages events inside the polygon, newest first, limited to <paramref name="tenantIds"/>.</summary>
    /// <param name="tenantIds">
    /// Tenants whose events may be returned; null returns every event, including platform records (service
    /// principals only).
    /// </param>
    public Task<GeospatialEventPage> SearchByPolygonAsync(IReadOnlyList<(double Lat, double Lon)> polygon,
        IReadOnlyCollection<Guid>? tenantIds, int skip, int take, CancellationToken cancellationToken = default);
}

public sealed record GeospatialEventPage(IReadOnlyList<GeospatialOperationEvent> Items, long TotalItems);
