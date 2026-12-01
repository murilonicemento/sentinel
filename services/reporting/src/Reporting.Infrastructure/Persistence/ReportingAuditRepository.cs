using Npgsql;
using Reporting.Domain.Entities;
using Reporting.Domain.Interfaces;

namespace Reporting.Infrastructure.Persistence;

/// <summary>
/// Records how each message was processed, in <c>reporting_event_audits</c> (schema in
/// <c>platform/init-db/postgres/2-schema.sql</c>). The record is diagnostic: the consumer does not let a failure here
/// stop the processing (REP-10).
/// </summary>
public sealed class ReportingAuditRepository : IReportingAuditRepository
{
    private readonly NpgsqlDataSource _dataSource;

    public ReportingAuditRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task SaveAsync(ReportingEventProcessingAudit audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audit);

        await using var command = _dataSource.CreateCommand("""
            INSERT INTO reporting_event_audits
                (event_id, source_topic, message_partition, message_offset, status, attempt_count, error_message, processed_at)
            VALUES (@eventId, @sourceTopic, @partition, @offset, @status, @attemptCount, @errorMessage, @processedAt)
            """);
        command.Parameters.AddWithValue("eventId", audit.EventId);
        command.Parameters.AddWithValue("sourceTopic", audit.SourceTopic);
        command.Parameters.AddWithValue("partition", audit.Partition);
        command.Parameters.AddWithValue("offset", audit.Offset);
        command.Parameters.AddWithValue("status", audit.Status);
        command.Parameters.AddWithValue("attemptCount", audit.AttemptCount);
        command.Parameters.AddWithValue("errorMessage", (object?)audit.ErrorMessage ?? DBNull.Value);
        command.Parameters.AddWithValue("processedAt", PostgresTime.AsUtc(audit.ProcessedAt));

        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
