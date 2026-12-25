using Geospatial.Application.UseCases;
using Geospatial.Domain.Events;
using Geospatial.Domain.Repositories;
using Moq;

namespace Geospatial.UnitTests.UseCases;

public class SearchGeospatialEventsUseCaseTests
{
    private static readonly IReadOnlyCollection<Guid> Tenants = [Guid.NewGuid()];
    private readonly Mock<IGeospatialEventRepository> _mockRepository = new();
    private readonly SearchGeospatialEventsUseCase _sut;

    public SearchGeospatialEventsUseCaseTests()
    {
        _sut = new SearchGeospatialEventsUseCase(_mockRepository.Object);
    }

    [Fact]
    public async Task SearchByRadiusAsync_PassesTheTenantScopeAndPage()
    {
        var tenantId = Tenants.Single();
        _mockRepository
            .Setup(r => r.SearchByPointAsync(-23.55, -46.63, 1000, Tenants, 20, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeospatialEventPage([new() { OperationType = "sensor-event-detected", TenantId = tenantId }],
                21));

        var result = await _sut.SearchByRadiusAsync(-23.55, -46.63, 1000, Tenants, page: 3, pageSize: 10);

        Assert.Equal(tenantId, Assert.Single(result.Items).TenantId);
        Assert.Equal((21L, 3), (result.TotalItems, result.TotalPages));
    }

    [Fact]
    public async Task SearchByPolygonAsync_ForwardsPolygonPointsInOrderAndTheTenantScope()
    {
        IReadOnlyList<(double Latitude, double Longitude)> polygon = [(-24, -47), (-24, -46), (-23, -46)];
        IReadOnlyList<(double Lat, double Lon)>? forwarded = null;
        _mockRepository
            .Setup(r => r.SearchByPolygonAsync(It.IsAny<IReadOnlyList<(double Lat, double Lon)>>(), Tenants, 0, 10,
                It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<(double Lat, double Lon)>, IReadOnlyCollection<Guid>?, int, int, CancellationToken>(
                (p, _, _, _, _) => forwarded = p)
            .ReturnsAsync(new GeospatialEventPage([], 0));

        var result = await _sut.SearchByPolygonAsync(polygon, Tenants, page: 1, pageSize: 10);

        Assert.Empty(result.Items);
        Assert.Equal(polygon.Select(p => (p.Latitude, p.Longitude)), forwarded!.Select(p => (p.Lat, p.Lon)));
    }
}
