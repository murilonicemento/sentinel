using Sentinel.Auditing;
using TenantsBilling.Domain.Aggregates;
using TenantsBilling.Domain.Enums;

namespace TenantsBilling.Application.Auditing;

/// <summary>
/// The <c>audit-events</c> tenants-billing sends (ADR-0011, ADR-0019): the creation of a tenant
/// (<c>TenantCreated</c>), each change of its status (<c>TenantUpdated</c>) and the creation of a plan
/// (<c>PlanCreated</c>, a platform action with no tenant).
/// </summary>
public static class TenantAuditEvents
{
    public const string Source = "tenants-billing";

    /// <summary>The actor outside a request (consumers, workers).</summary>
    public static readonly AuditActor SystemActor = AuditActor.System(Source);

    public static AuditEventEnvelope TenantCreated(Tenant tenant, AuditActor actor) => AuditEventEnvelope.Create(
        $"tenant-created:{tenant.Id:N}",
        "TenantCreated",
        Source,
        AuditEventEnvelope.Utc(tenant.CreatedAt),
        tenant.Id.ToString(),
        "tenant.create",
        actor,
        new AuditResource("Tenant", tenant.Id.ToString()),
        afterState: new
        {
            tenant.Name,
            tenant.PlanId,
            Status = tenant.Status.ToString(),
            tenant.Region,
            tenant.TimeZone
        });

    /// <summary>A status change. Each change has its own id: the tenant and the instant it was updated.</summary>
    public static AuditEventEnvelope TenantStatusChanged(Tenant tenant, TenantStatus previousStatus, AuditActor actor)
    {
        var updatedAt = AuditEventEnvelope.Utc(tenant.UpdatedAt);
        return AuditEventEnvelope.Create(
            $"tenant-status:{tenant.Id:N}:{AuditEventEnvelope.Ticks(updatedAt)}",
            "TenantUpdated",
            Source,
            updatedAt,
            tenant.Id.ToString(),
            "tenant.status.change",
            actor,
            new AuditResource("Tenant", tenant.Id.ToString()),
            beforeState: new { Status = previousStatus.ToString() },
            afterState: new { Status = tenant.Status.ToString() });
    }

    /// <summary>A new plan, with its limits. Plans belong to no tenant, so the event is a platform record.</summary>
    public static AuditEventEnvelope PlanCreated(Plan plan, DateTimeOffset createdAt, AuditActor actor) =>
        AuditEventEnvelope.Create(
            $"plan-created:{plan.Id:N}",
            "PlanCreated",
            Source,
            createdAt,
            null,
            "plan.create",
            actor,
            new AuditResource("Plan", plan.Id.ToString()),
            afterState: new
            {
                plan.Name,
                plan.MaxEventsPerMonth,
                plan.MaxAlertsPerMonth,
                plan.MaxApiRequestsPerMonth,
                plan.MaxChannelsPerMonth,
                plan.SoftLimitPercentage,
                plan.HardLimitPercentage
            });
}
