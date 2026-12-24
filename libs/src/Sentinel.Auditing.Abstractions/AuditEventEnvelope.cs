using System.Diagnostics;
using System.Globalization;

namespace Sentinel.Auditing;

/// <summary>Who performed an audited action: <c>User</c>, <c>Service</c> or <c>System</c>, and its id.</summary>
public sealed record AuditActor(string Type, string Id)
{
    public const string UserType = "User";
    public const string ServiceType = "Service";
    public const string SystemType = "System";

    /// <summary>The service itself, for actions outside a request (consumers, workers).</summary>
    public static AuditActor System(string serviceName) => new(SystemType, serviceName);
}

/// <summary>The resource an audited action changed.</summary>
public sealed record AuditResource(string Type, string Id);

/// <summary>
/// Payload of <c>audit-events</c> (v1), consumed by audit-compliance (ADR-0001, ADR-0011, ADR-0019). Each service
/// builds its events with <see cref="Create"/>; the event types and actions it may send are listed in ADR-0019 and
/// in audit-compliance's catalog.
/// </summary>
/// <remarks>
/// <see cref="TenantId"/> is a UUID or <c>null</c>: <c>null</c> marks a platform action (risk catalog, risk model,
/// plans), visible only in audit-compliance's platform scope. Serialized with the default (PascalCase) options, as
/// tenants-billing has always sent it.
/// </remarks>
public sealed record AuditEventEnvelope(
    string EventId,
    string EventType,
    int EventVersion,
    string SourceService,
    string OccurredAt,
    string? TenantId,
    string? CorrelationId,
    string? CausationId,
    string Action,
    AuditActor Actor,
    AuditResource Resource,
    object? Metadata,
    object? BeforeState,
    object? AfterState)
{
    /// <summary>
    /// A v1 event. <paramref name="occurredAt"/> is written in UTC with an explicit <c>Z</c>; a value without a kind
    /// (read back from a database) is taken as UTC. The correlation id is the current trace id.
    /// </summary>
    public static AuditEventEnvelope Create(
        string eventId,
        string eventType,
        string sourceService,
        DateTimeOffset occurredAt,
        string? tenantId,
        string action,
        AuditActor actor,
        AuditResource resource,
        object? beforeState = null,
        object? afterState = null,
        object? metadata = null,
        string? causationId = null) => new(
        eventId,
        eventType,
        1,
        sourceService,
        Iso(occurredAt),
        tenantId,
        Activity.Current?.TraceId.ToString(),
        causationId,
        action,
        actor,
        resource,
        metadata,
        beforeState,
        afterState);

    /// <summary>The instant, in UTC with seven fractional digits and a <c>Z</c>, as audit-compliance expects.</summary>
    public static string Iso(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary><paramref name="value"/> as UTC; a value without a kind (read from a database) is taken as UTC.</summary>
    public static DateTimeOffset Utc(DateTime value) => new(value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    });

    /// <summary>
    /// The tenant id audit-compliance accepts: a non-empty UUID, or <c>null</c>. Services that keep the tenant as text
    /// pass it here; a value that is not a UUID becomes <c>null</c> and should go in the metadata.
    /// </summary>
    public static string? TenantOrNull(string? tenantId) =>
        Guid.TryParse(tenantId, out var parsed) && parsed != Guid.Empty ? parsed.ToString() : null;

    /// <summary>Ticks of an instant, for event ids that must differ for each change of the same resource.</summary>
    public static string Ticks(DateTimeOffset value) => value.UtcTicks.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Sends audited actions to audit-compliance (<c>audit-events</c>).</summary>
public interface IAuditEventPublisher
{
    Task PublishAsync(AuditEventEnvelope auditEvent, CancellationToken cancellationToken = default);
}

/// <summary>The identity performing the current operation, taken from the validated token.</summary>
public interface ICurrentActor
{
    AuditActor Get();
}
