using AlertOrchestrator.Domain.Aggregates;
using Sentinel.Auditing;

namespace AlertOrchestrator.Application.Auditing;

/// <summary>The <c>audit-events</c> alert-orchestrator sends (ADR-0019): the manual confirmation of an alert.</summary>
public static class AlertAuditEvents
{
    public const string Source = "alert-orchestrator";

    /// <summary>
    /// A window confirmed by a person or a service. A window is confirmed once, so the event id is the window's. The
    /// tenant is the window's when it is a UUID; otherwise the record is a platform one and keeps the value in the
    /// metadata.
    /// </summary>
    public static AuditEventEnvelope AlertConfirmed(AlertWindow window, AuditActor actor)
    {
        var confirmedAt = AuditEventEnvelope.Utc(window.ConfirmedAt
                                                 ?? throw new InvalidOperationException("The window is not confirmed."));
        var tenantId = AuditEventEnvelope.TenantOrNull(window.TenantId);
        return AuditEventEnvelope.Create(
            $"alert-confirmed:{window.Id:N}",
            "AlertConfirmed",
            Source,
            confirmedAt,
            tenantId,
            "alert.confirm",
            actor,
            new AuditResource("AlertWindow", window.Id.ToString()),
            beforeState: new { ConfirmedAt = (string?)null },
            afterState: new { ConfirmedAt = AuditEventEnvelope.Iso(confirmedAt) },
            metadata: new
            {
                window.Region,
                RiskType = window.RiskType.ToString(),
                EscalationLevel = (int)window.CurrentEscalationLevel,
                WindowTenantId = tenantId is null ? window.TenantId : null
            });
    }
}
