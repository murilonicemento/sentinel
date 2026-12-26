using Ingestion.Domain.AggregateRoots;
using Ingestion.Domain.Aggregates;
using Sentinel.Auditing;

namespace Ingestion.Application.Auditing;

/// <summary>The <c>audit-events</c> ingestion sends (ADR-0019): the registration of a data source.</summary>
public static class IngestionAuditEvents
{
    public const string Source = "ingestion";

    /// <summary>The topic audit-compliance consumes. Like the other outbox topics, the row holds it (ADR-0014).</summary>
    public const string Topic = "audit-events";

    /// <summary>
    /// A new data source of a tenant, with its event permissions. Only the endpoint's host is recorded: the path and
    /// query of a provider URL may carry a key.
    /// </summary>
    public static AuditEventEnvelope DataSourceRegistered(DataSource dataSource,
        IEnumerable<EventTypePermission> permissions, DateTimeOffset registeredAt, AuditActor actor) =>
        AuditEventEnvelope.Create(
            $"data-source-registered:{dataSource.Id:N}",
            "DataSourceRegistered",
            Source,
            registeredAt,
            dataSource.TenantId.ToString(),
            "data-source.create",
            actor,
            new AuditResource("DataSource", dataSource.Id.ToString()),
            afterState: new
            {
                dataSource.Name,
                dataSource.DataSourceType,
                dataSource.MeasurementType,
                dataSource.CollectionFrequency,
                EndpointHost = Uri.TryCreate(dataSource.Endpoint, UriKind.Absolute, out var endpoint)
                    ? endpoint.Host
                    : null,
                EventPermissions = permissions
                    .Select(permission => new { permission.EventDomain, permission.EventType })
                    .ToList()
            });
}
