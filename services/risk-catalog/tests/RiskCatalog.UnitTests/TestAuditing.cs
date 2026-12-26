using RiskCatalog.Application.Auditing;
using Sentinel.Auditing;

namespace RiskCatalog.UnitTests;

internal sealed class RecordingAuditPublisher : IAuditEventPublisher
{
    public List<AuditEventEnvelope> Published { get; } = new();

    public Task PublishAsync(AuditEventEnvelope auditEvent, CancellationToken cancellationToken = default)
    {
        Published.Add(auditEvent);
        return Task.CompletedTask;
    }
}

internal sealed class FixedActor : ICurrentActor
{
    public AuditActor Get() => new(AuditActor.UserType, "catalog-admin");
}

internal static class TestAuditing
{
    public static CatalogAuditor Auditor(RecordingAuditPublisher publisher) => new(publisher, new FixedActor());
}
