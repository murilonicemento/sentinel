using Sentinel.Auditing;

namespace RiskCatalog.Application.Auditing;

/// <summary>
/// Sends the catalog's <c>audit-events</c> (ADR-0019): each change of event types, severities, criteria, matrices, IDF
/// curves and regional parameters (<c>RiskCatalogChanged</c>) and each publication (<c>RiskCatalogPublished</c>).
/// </summary>
/// <remarks>
/// The catalog belongs to no tenant, so these are platform records. risk-catalog has no outbox: the event is published
/// after the change is saved, and a failure to publish fails the request with the change already saved (the record is
/// then missing; ADR-0019 lists this loss).
/// </remarks>
public sealed class CatalogAuditor(IAuditEventPublisher publisher, ICurrentActor currentActor,
    TimeProvider? timeProvider = null)
{
    public const string Source = "risk-catalog";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public Task ChangedAsync(string action, string resourceType, string resourceId, object? beforeState,
        object afterState, CancellationToken cancellationToken)
    {
        var occurredAt = _timeProvider.GetUtcNow();
        return publisher.PublishAsync(AuditEventEnvelope.Create(
            $"{action}:{Guid.NewGuid():N}",
            "RiskCatalogChanged",
            Source,
            occurredAt,
            null,
            action,
            currentActor.Get(),
            new AuditResource(resourceType, resourceId),
            beforeState,
            afterState), cancellationToken);
    }

    /// <summary>A published version. <paramref name="publishedOnBehalfOf"/> is the tenant the token carried.</summary>
    public Task PublishedAsync(int version, string? notes, Guid publishedOnBehalfOf, DateTimeOffset publishedAt,
        CancellationToken cancellationToken) =>
        publisher.PublishAsync(AuditEventEnvelope.Create(
            $"catalog-published:{version}:{AuditEventEnvelope.Ticks(publishedAt)}",
            "RiskCatalogPublished",
            Source,
            publishedAt,
            null,
            "catalog.publish",
            currentActor.Get(),
            new AuditResource("CatalogVersion", version.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            afterState: new { Version = version, Notes = notes, Status = "Active" },
            metadata: new { PublishedBy = publishedOnBehalfOf }), cancellationToken);

    /// <summary>The entity's id, or its natural key while the store has not assigned one.</summary>
    public static string ResourceId(Guid id, string naturalKey) => id != Guid.Empty ? id.ToString() : naturalKey;
}
