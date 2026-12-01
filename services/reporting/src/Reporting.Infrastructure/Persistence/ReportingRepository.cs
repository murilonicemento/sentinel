using System.Text.Json;
using Elastic.Clients.Elasticsearch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Reporting.Domain.Entities;
using Reporting.Domain.Interfaces;
using StackExchange.Redis;

namespace Reporting.Infrastructure.Persistence;

/// <summary>
/// Reporting events (ADR-0013): PostgreSQL is the source of truth; the <c>reporting-events</c> Elasticsearch index and
/// the Redis cache are derived from it. A failure in PostgreSQL fails the operation; a failure in a derived store is
/// logged and does not, because the event is already stored and the index can be rebuilt from PostgreSQL.
/// </summary>
public sealed class ReportingRepository : IReportingRepository
{
    private static readonly TimeSpan TenantListTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan EventTtl = TimeSpan.FromMinutes(10);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly PostgreSqlReportingRepository _store;
    private readonly ElasticsearchClient _elasticClient;
    private readonly IDatabase _cache;
    private readonly string _indexName;
    private readonly ILogger<ReportingRepository> _logger;

    public ReportingRepository(
        PostgreSqlReportingRepository store,
        ElasticsearchClient elasticClient,
        IDatabase cache,
        IConfiguration configuration,
        ILogger<ReportingRepository> logger)
    {
        _store = store;
        _elasticClient = elasticClient;
        _cache = cache;
        _indexName = configuration["Elasticsearch:IndexName"] ?? "reporting-events";
        _logger = logger;
    }

    public async Task ProcessEventAsync(ReportingEvent reportingEvent, CancellationToken cancellationToken = default)
    {
        await _store.ProcessEventAsync(reportingEvent, cancellationToken);

        try
        {
            var response = await _elasticClient.IndexAsync(reportingEvent,
                i => i.Index(_indexName).Id(reportingEvent.EventId), cancellationToken);
            if (!response.IsValidResponse)
                _logger.LogWarning("Reporting event {EventId} stored but not indexed in {Index}: {Reason}",
                    reportingEvent.EventId, _indexName, response.ElasticsearchServerError?.Error?.Reason ?? "no response");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Reporting event {EventId} stored but not indexed in {Index}",
                reportingEvent.EventId, _indexName);
        }

        try
        {
            await _cache.StringSetAsync(EventKey(reportingEvent.TenantId, reportingEvent.EventId),
                JsonSerializer.Serialize(reportingEvent, JsonOptions), EventTtl);
            // The tenant's list no longer matches the store; the next read rebuilds it.
            await _cache.KeyDeleteAsync(TenantKey(reportingEvent.TenantId));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Reporting cache not updated for event {EventId}", reportingEvent.EventId);
        }
    }

    public async Task<IReadOnlyCollection<ReportingEvent>> GetEventsForTenantAsync(string tenantId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            return Array.Empty<ReportingEvent>();

        var cacheKey = TenantKey(tenantId);
        try
        {
            var cached = await _cache.StringGetAsync(cacheKey);
            if (cached.HasValue)
                return JsonSerializer.Deserialize<List<ReportingEvent>>(cached.ToString(), JsonOptions) ?? [];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Reporting cache not read for tenant list; reading PostgreSQL");
        }

        var events = await _store.GetEventsForTenantAsync(tenantId, cancellationToken);

        try
        {
            await _cache.StringSetAsync(cacheKey, JsonSerializer.Serialize(events, JsonOptions), TenantListTtl);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Reporting cache not updated for tenant list");
        }

        return events;
    }

    private static string TenantKey(string tenantId) => $"reporting:events:{tenantId}";

    private static string EventKey(string tenantId, string eventId) => $"reporting:event:{tenantId}:{eventId}";
}
