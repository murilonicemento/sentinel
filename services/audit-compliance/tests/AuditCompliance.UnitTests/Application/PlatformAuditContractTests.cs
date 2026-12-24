using AuditCompliance.Application.Ingestion;
using AuditCompliance.Application.Interfaces;
using AuditCompliance.Domain.Aggregates;
using AuditCompliance.Domain.Enums;
using AuditCompliance.Domain.Repositories;
using AuditCompliance.UnitTests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AuditCompliance.UnitTests.Application;

/// <summary>
/// The <c>audit-events</c> of ADR-0019, one sample per producer in the shape it sends (<c>Sentinel.Auditing</c>'s
/// envelope). <c>PlanCreated</c> is the one tenants-billing's <c>AuditEventContractTests</c> serializes; the others
/// carry generated ids and instants, so their producers' tests check the same fields.
/// </summary>
public class PlatformAuditContractTests
{
    private const string Platform = "";

    public static TheoryData<string, string, string, string, string, string> Samples => new()
    {
        {
            "PlanCreated", "tenants-billing", "plan.create", "Plan", Platform, """
            {"EventId":"plan-created:33333333333333333333333333333333","EventType":"PlanCreated","EventVersion":1,"SourceService":"tenants-billing","OccurredAt":"2026-03-10T11:59:00.0000000Z","TenantId":null,"CorrelationId":null,"CausationId":null,"Action":"plan.create","Actor":{"Type":"User","Id":"user-42"},"Resource":{"Type":"Plan","Id":"33333333-3333-3333-3333-333333333333"},"Metadata":null,"BeforeState":null,"AfterState":{"Name":"Municipal","MaxEventsPerMonth":2000,"MaxAlertsPerMonth":500,"MaxApiRequestsPerMonth":150,"MaxChannelsPerMonth":30,"SoftLimitPercentage":80,"HardLimitPercentage":100}}
            """
        },
        {
            "RiskCatalogChanged", "risk-catalog", "event-type.create", "EventType", Platform, """
            {"EventId":"event-type.create:4f1c2b7a9d3e4c5b8a6f0e1d2c3b4a59","EventType":"RiskCatalogChanged","EventVersion":1,"SourceService":"risk-catalog","OccurredAt":"2026-03-10T11:59:00.0000000Z","TenantId":null,"CorrelationId":"0af7651916cd43dd8448eb211c80319c","CausationId":null,"Action":"event-type.create","Actor":{"Type":"User","Id":"catalog-admin"},"Resource":{"Type":"EventType","Id":"5c0e8a3f-2b71-4d0c-9a5e-6f3b2d1c0e9a"},"Metadata":null,"BeforeState":null,"AfterState":{"Code":"FLOOD","Name":"Flood","Description":"River flood","IsActive":true}}
            """
        },
        {
            "RiskCatalogPublished", "risk-catalog", "catalog.publish", "CatalogVersion", Platform, """
            {"EventId":"catalog-published:3:639087407400000000","EventType":"RiskCatalogPublished","EventVersion":1,"SourceService":"risk-catalog","OccurredAt":"2026-03-10T11:59:00.0000000Z","TenantId":null,"CorrelationId":null,"CausationId":null,"Action":"catalog.publish","Actor":{"Type":"User","Id":"catalog-admin"},"Resource":{"Type":"CatalogVersion","Id":"3"},"Metadata":{"PublishedBy":"11111111-1111-1111-1111-111111111111"},"BeforeState":null,"AfterState":{"Version":3,"Notes":"Rainy season","Status":"Active"}}
            """
        },
        {
            "RiskModelUpdated", "risk-evaluation", "risk-model.update", "RiskModel", Platform, """
            {"EventId":"risk-model-updated:v2:639087407400000000","EventType":"RiskModelUpdated","EventVersion":1,"SourceService":"risk-evaluation","OccurredAt":"2026-03-10T11:59:00.0000000Z","TenantId":null,"CorrelationId":null,"CausationId":null,"Action":"risk-model.update","Actor":{"Type":"User","Id":"model-admin"},"Resource":{"Type":"RiskModel","Id":"v2"},"Metadata":null,"BeforeState":{"Version":"v1","Parameters":{"weight":0.4},"Formula":"a*b"},"AfterState":{"Version":"v2","Parameters":{"weight":0.5},"Formula":"a*b"}}
            """
        },
        {
            "DataSourceRegistered", "ingestion", "data-source.create", "DataSource", "11111111-1111-1111-1111-111111111111", """
            {"EventId":"data-source-registered:6a2d9c4e8b1f4e7a9c3d5b2a1f0e8d7c","EventType":"DataSourceRegistered","EventVersion":1,"SourceService":"ingestion","OccurredAt":"2026-03-10T11:59:00.0000000Z","TenantId":"11111111-1111-1111-1111-111111111111","CorrelationId":null,"CausationId":null,"Action":"data-source.create","Actor":{"Type":"User","Id":"user-7"},"Resource":{"Type":"DataSource","Id":"6a2d9c4e-8b1f-4e7a-9c3d-5b2a1f0e8d7c"},"Metadata":null,"BeforeState":null,"AfterState":{"Name":"Rain gauge","DataSourceType":"Sensor","MeasurementType":"Temperature","CollectionFrequency":"Hourly","EndpointHost":"provider.example","EventPermissions":[{"EventDomain":"Climatic","EventType":"Rainfall"}]}}
            """
        },
        {
            "AlertConfirmed", "alert-orchestrator", "alert.confirm", "AlertWindow", "11111111-1111-1111-1111-111111111111", """
            {"EventId":"alert-confirmed:7b3e0d5f9c2a4f8b0d4e6c3b2a1f9e8d","EventType":"AlertConfirmed","EventVersion":1,"SourceService":"alert-orchestrator","OccurredAt":"2026-03-10T11:59:00.0000000Z","TenantId":"11111111-1111-1111-1111-111111111111","CorrelationId":null,"CausationId":null,"Action":"alert.confirm","Actor":{"Type":"User","Id":"user-1"},"Resource":{"Type":"AlertWindow","Id":"7b3e0d5f-9c2a-4f8b-0d4e-6c3b2a1f9e8d"},"Metadata":{"Region":"region-1","RiskType":"Flood","EscalationLevel":1,"WindowTenantId":null},"BeforeState":{"ConfirmedAt":null},"AfterState":{"ConfirmedAt":"2026-03-10T11:59:00.0000000Z"}}
            """
        },
        {
            "DeadLetterReprocessed", "channels", "notification.reprocess", "Notification", "11111111-1111-1111-1111-111111111111", """
            {"EventId":"notification-reprocessed:evt-1:639087407400000000","EventType":"DeadLetterReprocessed","EventVersion":1,"SourceService":"channels","OccurredAt":"2026-03-10T11:59:00.0000000Z","TenantId":"11111111-1111-1111-1111-111111111111","CorrelationId":null,"CausationId":null,"Action":"notification.reprocess","Actor":{"Type":"User","Id":"operator-1"},"Resource":{"Type":"Notification","Id":"evt-1"},"Metadata":{"Topic":"notification-events","CorrelationId":null,"NotificationTenantId":null},"BeforeState":null,"AfterState":{"EventType":"FloodAlert","Priority":"High","Channels":["Sms"],"FallbackEnabled":true}}
            """
        },
        {
            "DeadLetterReprocessed", "reporting", "reporting-event.replay", "ReplayMessage", Platform, """
            {"EventId":"reporting-replay:reporting-events-replay:0:42","EventType":"DeadLetterReprocessed","EventVersion":1,"SourceService":"reporting","OccurredAt":"2026-03-10T11:59:00.0000000Z","TenantId":null,"CorrelationId":null,"CausationId":null,"Action":"reporting-event.replay","Actor":{"Type":"User","Id":"reporting-admin"},"Resource":{"Type":"ReplayMessage","Id":"reporting-events-replay:0:42"},"Metadata":{"SourceTopic":"reporting-events-dead-letter","RequestedBy":"operator"},"BeforeState":null,"AfterState":{"Topic":"reporting-events-replay","Partition":0,"Offset":42}}
            """
        }
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task EventFromAnotherService_IsPersistedWithItsTenantOrAsAPlatformRecord(string eventType,
        string source, string action, string resourceType, string tenant, string json)
    {
        AuditRecord? persisted = null;
        var repository = new Mock<IAuditRecordRepository>();
        repository.Setup(r => r.AppendAsync(It.IsAny<AuditRecord>(), It.IsAny<CancellationToken>()))
            .Callback<AuditRecord, CancellationToken>((record, _) => persisted = record)
            .ReturnsAsync(AppendResultEnum.Appended);
        var hasher = new Mock<IIntegrityHasher>();
        hasher.Setup(h => h.Compute(It.IsAny<AuditRecord>())).Returns("sha256:test");
        var handler = new IngestAuditEventHandler(repository.Object, hasher.Object, new Mock<IAuditMetrics>().Object,
            new FixedTimeProvider(TestData.Now), NullLogger<IngestAuditEventHandler>.Instance);

        var outcome = await handler.HandleAsync(new IncomingAuditMessage(json, "audit-events", 0, 1, null),
            CancellationToken.None);

        Assert.Equal(IngestionStatusEnum.Persisted, outcome.Status);
        Assert.NotNull(persisted);
        Assert.Equal(eventType, persisted!.EventType);
        Assert.Equal(source, persisted.SourceService);
        Assert.Equal(action, persisted.Action);
        Assert.Equal(resourceType, persisted.Resource!.Type);
        Assert.Equal(ActorTypeEnum.User, persisted.Actor!.Type);
        Assert.Equal(tenant == Platform ? null : Guid.Parse(tenant), persisted.TenantId);
    }
}
