using System.Text.Json;
using Elasticsearch.Net;
using Geospatial.Domain.Events;
using Geospatial.Domain.Repositories;
using Geospatial.Infrastructure.Elasticsearch;
using Microsoft.Extensions.Logging;
using Nest;
using GeoLocation = Geospatial.Domain.Events.GeoLocation;

namespace Geospatial.Infrastructure.Persistence.Repositories;

/// <summary>
/// Events in the index named by <c>Elasticsearch:DefaultIndex</c>. The index is created on first use with the mapping
/// of <see cref="GeospatialEventDocument"/>: a document written before that would make Elasticsearch infer the mapping,
/// without the geo_point the searches need nor the tenant keyword they filter on.
/// </summary>
public class ElasticsearchGeospatialEventRepository : IGeospatialEventRepository
{
    private readonly IElasticClient _client;
    private readonly ILogger<ElasticsearchGeospatialEventRepository> _logger;
    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private volatile bool _indexReady;

    public ElasticsearchGeospatialEventRepository(
        IElasticClient client,
        ILogger<ElasticsearchGeospatialEventRepository> logger)
    {
        _client = client;
        _logger = logger;
    }

    private string IndexName => _client.Infer.IndexName<GeospatialEventDocument>();

    public async Task IndexAsync(GeospatialOperationEvent evt, CancellationToken cancellationToken = default)
    {
        await EnsureIndexAsync(cancellationToken);
        var doc = MapToDocument(evt);
        var response = await _client.IndexAsync(
            doc,
            i => i.Index(IndexName).Id(evt.SourceEventId ?? evt.CollectionId),
            cancellationToken);

        if (!response.IsValid)
        {
            ThrowIfUnavailable(response);
            _logger.LogError(response.OriginalException, "Elasticsearch rejected geospatial event {EventId} with {Status}",
                evt.CollectionId, response.ApiCall?.HttpStatusCode);
            throw new InvalidOperationException(
                $"Elasticsearch rejected the document with status {response.ApiCall?.HttpStatusCode}.");
        }
    }

    public Task<GeospatialEventPage> SearchByPointAsync(double lat, double lon, double radiusMeters,
        IReadOnlyCollection<Guid>? tenantIds, int skip, int take, CancellationToken cancellationToken = default) =>
        SearchAsync(q => q.GeoDistance(g => g
            .Field(f => f.MainPoint)
            .Location(new Nest.GeoLocation(lat, lon))
            .Distance(radiusMeters, DistanceUnit.Meters)), tenantIds, skip, take, cancellationToken);

    public Task<GeospatialEventPage> SearchByPolygonAsync(IReadOnlyList<(double Lat, double Lon)> polygon,
        IReadOnlyCollection<Guid>? tenantIds, int skip, int take, CancellationToken cancellationToken = default)
    {
        var coordinates = polygon.Select(p => new GeoCoordinate(p.Lat, p.Lon)).ToArray();
        return SearchAsync(q => q.GeoPolygon(g => g.Field(f => f.MainPoint).Points(coordinates)), tenantIds, skip,
            take, cancellationToken);
    }

    private async Task<GeospatialEventPage> SearchAsync(
        Func<QueryContainerDescriptor<GeospatialEventDocument>, QueryContainer> geometry,
        IReadOnlyCollection<Guid>? tenantIds, int skip, int take, CancellationToken cancellationToken)
    {
        // An empty scope can match nothing; a terms query with no values would match nothing too, but would still run.
        if (tenantIds is { Count: 0 }) return new GeospatialEventPage([], 0);

        await EnsureIndexAsync(cancellationToken);
        var response = await _client.SearchAsync<GeospatialEventDocument>(s => s
                .Index(IndexName)
                .From(skip)
                .Size(take)
                .TrackTotalHits()
                .Sort(sort => sort.Descending(f => f.Timestamp).Ascending(f => f.EventId))
                .Query(q => q.Bool(b => b.Filter(
                    geometry,
                    f => tenantIds is null
                        ? new MatchAllQuery()
                        : f.Terms(t => t.Field(d => d.TenantId).Terms(tenantIds))))),
            cancellationToken);

        if (!response.IsValid)
        {
            _logger.LogError(response.OriginalException, "Geospatial event search failed");
            throw new InvalidOperationException("Elasticsearch search failed.", response.OriginalException);
        }

        return new GeospatialEventPage(MapFromDocuments(response.Documents), response.Total);
    }

    private async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        if (_indexReady) return;
        await _indexLock.WaitAsync(cancellationToken);
        try
        {
            if (_indexReady) return;
            var name = IndexName;
            var exists = await _client.Indices.ExistsAsync(name, ct: cancellationToken);
            if (exists.ApiCall?.HttpStatusCode is not (200 or 404)) ThrowIfUnavailable(exists, force: true);

            if (exists.Exists)
            {
                await VerifyMappingAsync(name, cancellationToken);
            }
            else
            {
                var created = await _client.Indices.CreateAsync(name,
                    c => c.Map<GeospatialEventDocument>(m => m.AutoMap()), cancellationToken);
                // Another instance may have created it in between.
                if (!created.IsValid && created.ServerError?.Error?.Type != "resource_already_exists_exception")
                {
                    ThrowIfUnavailable(created);
                    throw new InvalidOperationException($"Could not create the index {name}.",
                        created.OriginalException);
                }

                _logger.LogInformation("Created the index {Index} with the geospatial event mapping", name);
            }

            _indexReady = true;
        }
        finally
        {
            _indexLock.Release();
        }
    }

    private async Task VerifyMappingAsync(string name, CancellationToken cancellationToken)
    {
        var mapping = await _client.Indices.GetMappingAsync<GeospatialEventDocument>(m => m.Index(name),
            cancellationToken);
        if (!mapping.IsValid) ThrowIfUnavailable(mapping, force: true);

        var properties = mapping.GetMappingFor(name)?.Properties;
        var mainPoint = properties?.TryGetValue("mainPoint", out var point) == true ? point : null;
        var tenant = properties?.TryGetValue("tenantId", out var tenantProperty) == true ? tenantProperty : null;
        if (mainPoint is not IGeoPointProperty || tenant is not IKeywordProperty)
            throw new GeospatialIndexMappingException(name);
    }

    private static void ThrowIfUnavailable(IResponse response, bool force = false)
    {
        var status = response.ApiCall?.HttpStatusCode;
        // No status means the cluster could not be reached; 5xx and 429 may succeed on retry.
        if (force || status is null or >= 500 or 429)
            throw new ElasticsearchUnavailableException(status, response.OriginalException);
    }

    private static GeospatialEventDocument MapToDocument(GeospatialOperationEvent evt)
    {
        Nest.GeoLocation? geoLocation = evt.MainPoint != null
            ? new Nest.GeoLocation(evt.MainPoint.Lat, evt.MainPoint.Lon)
            : null;

        return new GeospatialEventDocument
        {
            EventId = evt.CollectionId,
            TenantId = evt.TenantId,
            OperationType = evt.OperationType,
            Payload = evt.Payload != null ? JsonSerializer.Serialize(evt.Payload) : null,
            Result = evt.Result != null ? JsonSerializer.Serialize(evt.Result) : null,
            Timestamp = evt.Timestamp,
            MainPoint = geoLocation
        };
    }

    private static IReadOnlyList<GeospatialOperationEvent> MapFromDocuments(IReadOnlyCollection<GeospatialEventDocument> docs)
    {
        return docs.Select(d => new GeospatialOperationEvent
        {
            CollectionId = d.EventId,
            TenantId = d.TenantId,
            OperationType = d.OperationType,
            Payload = !string.IsNullOrEmpty(d.Payload) ? JsonSerializer.Deserialize<object>(d.Payload) : null,
            Result = !string.IsNullOrEmpty(d.Result) ? JsonSerializer.Deserialize<object>(d.Result) : null,
            Timestamp = d.Timestamp,
            MainPoint = d.MainPoint != null
                ? new GeoLocation { Lat = d.MainPoint.Latitude, Lon = d.MainPoint.Longitude }
                : null
        }).ToList();
    }
}

/// <summary>
/// The configured index exists with another mapping. Retried like an unavailable cluster, so the consumer pauses
/// instead of sending every event to the dead-letter topic while the configuration is wrong.
/// </summary>
public sealed class GeospatialIndexMappingException(string index)
    : Exception($"The index {index} exists without the geospatial event mapping (mainPoint geo_point, tenantId " +
                "keyword). Delete it or point Elasticsearch:DefaultIndex at a new index.");

public sealed class ElasticsearchUnavailableException(int? status, Exception? innerException)
    : Exception($"Elasticsearch is unavailable (status {status?.ToString() ?? "none"}).", innerException);
