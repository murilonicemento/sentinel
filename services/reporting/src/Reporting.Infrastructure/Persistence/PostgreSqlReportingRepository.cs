using Npgsql;
using Reporting.Domain.Entities;
using Reporting.Domain.Interfaces;

namespace Reporting.Infrastructure.Persistence;

/// <summary>
/// The authoritative store of reporting events (ADR-0013). The table comes from the <c>reporting</c> section of
/// <c>platform/init-db/postgres/2-schema.sql</c>; failures are not caught here, so the consumer retries or
/// dead-letters the message (ADR-0003).
/// </summary>
public sealed class PostgreSqlReportingRepository : IReportingRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public PostgreSqlReportingRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task ProcessEventAsync(ReportingEvent reportingEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reportingEvent);
        if (string.IsNullOrWhiteSpace(reportingEvent.TenantId))
            throw new ArgumentException("A tenant identifier is required.", nameof(reportingEvent));

        // The event id is deterministic per source event, so a redelivered event is stored once.
        await using var command = _dataSource.CreateCommand("""
            INSERT INTO reporting_events (event_id, event_type, tenant_id, region, severity, channel, risk_score, status, timestamp)
            VALUES (@eventId, @eventType, @tenantId, @region, @severity, @channel, @riskScore, @status, @timestamp)
            ON CONFLICT (event_id) DO NOTHING
            """);
        command.Parameters.AddWithValue("eventId", reportingEvent.EventId);
        command.Parameters.AddWithValue("eventType", reportingEvent.EventType);
        command.Parameters.AddWithValue("tenantId", reportingEvent.TenantId);
        command.Parameters.AddWithValue("region", reportingEvent.Region);
        command.Parameters.AddWithValue("severity", reportingEvent.Severity);
        command.Parameters.AddWithValue("channel", reportingEvent.Channel);
        command.Parameters.AddWithValue("riskScore", reportingEvent.RiskScore);
        command.Parameters.AddWithValue("status", reportingEvent.Status);
        command.Parameters.AddWithValue("timestamp", PostgresTime.AsUtc(reportingEvent.Timestamp));

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<ReportingEvent>> GetEventsForTenantAsync(string tenantId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            return Array.Empty<ReportingEvent>();

        await using var command = _dataSource.CreateCommand("""
            SELECT event_id, event_type, tenant_id, region, severity, channel, risk_score, status, timestamp
            FROM reporting_events
            WHERE tenant_id = @tenantId
            ORDER BY timestamp, event_id
            """);
        command.Parameters.AddWithValue("tenantId", tenantId);

        var events = new List<ReportingEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            events.Add(new ReportingEvent(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetDouble(6),
                reader.GetString(7),
                DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc)));
        }

        return events;
    }
}
