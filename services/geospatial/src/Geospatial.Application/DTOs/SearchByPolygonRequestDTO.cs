namespace Geospatial.Application.DTOs;

public class SearchByPolygonRequestDTO
{
    public List<PointDTO> Polygon { get; set; } = [];

    /// <summary>
    /// Optional tenant to search. Without it, a user token searches every tenant in its <c>tenant_id</c> claims and a
    /// service token searches every event.
    /// </summary>
    public Guid? TenantId { get; set; }
}