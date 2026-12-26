using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Elasticsearch.Net;
using Geospatial.Domain.Events;
using Geospatial.Infrastructure.Elasticsearch;
using Geospatial.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Nest;
using Xunit;
using GeoLocation = Geospatial.Domain.Events.GeoLocation;

namespace Geospatial.IntegrationTests.Persistence;

/// <summary>
/// The repository against the Elasticsearch version of the compose stack: it creates the index with the geo_point
/// and tenant mapping, and each search returns only the tenants in its scope.
/// </summary>
public sealed class ElasticsearchGeospatialEventRepositoryTests : IAsyncLifetime
{
    private static readonly Guid TenantA = Guid.NewGuid();
    private static readonly Guid TenantB = Guid.NewGuid();

    private readonly IContainer _elasticsearch = new ContainerBuilder("elasticsearch:8.17.4")
        .WithEnvironment("discovery.type", "single-node")
        .WithEnvironment("xpack.security.enabled", "false")
        .WithEnvironment("ES_JAVA_OPTS", "-Xms512m -Xmx512m")
        .WithPortBinding(9200, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(9200).ForPath("/")))
        .Build();

    public Task InitializeAsync() => _elasticsearch.StartAsync();

    public Task DisposeAsync() => _elasticsearch.DisposeAsync().AsTask();

    private IElasticClient Client(string index) =>
        new ElasticClient(new ConnectionSettings(
                new Uri($"http://{_elasticsearch.Hostname}:{_elasticsearch.GetMappedPublicPort(9200)}"))
            .DefaultMappingFor<GeospatialEventDocument>(m => m.IndexName(index)));

    private static GeospatialOperationEvent Event(Guid? tenantId, double lat, double lon) => new()
    {
        CollectionId = Guid.NewGuid(),
        SourceEventId = Guid.NewGuid(),
        TenantId = tenantId,
        OperationType = "sensor-event-detected",
        Timestamp = DateTimeOffset.UtcNow,
        MainPoint = new GeoLocation { Lat = lat, Lon = lon }
    };

    [Fact]
    public async Task Searches_ReturnOnlyTheTenantsInTheirScope()
    {
        var client = Client("geospatial-events-test");
        var repository = new ElasticsearchGeospatialEventRepository(client,
            NullLogger<ElasticsearchGeospatialEventRepository>.Instance);
        await repository.IndexAsync(Event(TenantA, -23.55, -46.63));
        await repository.IndexAsync(Event(TenantB, -23.56, -46.64));
        await repository.IndexAsync(Event(null, -23.55, -46.65));
        await repository.IndexAsync(Event(TenantA, -22.90, -43.17)); // Rio de Janeiro, outside the radius
        await client.Indices.RefreshAsync("geospatial-events-test");

        var tenantA = await repository.SearchByPointAsync(-23.55, -46.63, 10_000, [TenantA], 0, 10);
        var both = await repository.SearchByPointAsync(-23.55, -46.63, 10_000, [TenantA, TenantB], 0, 10);
        var platform = await repository.SearchByPointAsync(-23.55, -46.63, 10_000, null, 0, 10);
        var none = await repository.SearchByPointAsync(-23.55, -46.63, 10_000, [], 0, 10);
        var polygon = await repository.SearchByPolygonAsync([(-23.0, -46.0), (-23.0, -47.0), (-24.0, -47.0), (-24.0, -46.0)],
            [TenantB], 0, 10);

        Assert.Equal([TenantA], tenantA.Items.Select(e => e.TenantId));
        Assert.Equal(2, both.TotalItems);
        Assert.Equal(3, platform.TotalItems);
        Assert.Contains(platform.Items, e => e.TenantId is null);
        Assert.Empty(none.Items);
        Assert.Equal([TenantB], polygon.Items.Select(e => e.TenantId));
    }

    [Fact]
    public async Task AnIndexWithAnInferredMapping_IsRefusedInsteadOfUsed()
    {
        const string index = "geospatial-events-dynamic";
        var client = Client(index);
        // What the old index got from Elasticsearch: mainPoint as floats, no tenant keyword.
        await client.LowLevel.IndexAsync<StringResponse>(index, PostData.String("""{"mainPoint":{"lat":1.0,"lon":2.0}}"""));
        var repository = new ElasticsearchGeospatialEventRepository(client,
            NullLogger<ElasticsearchGeospatialEventRepository>.Instance);

        await Assert.ThrowsAsync<GeospatialIndexMappingException>(() =>
            repository.IndexAsync(Event(TenantA, -23.55, -46.63)));
    }
}
