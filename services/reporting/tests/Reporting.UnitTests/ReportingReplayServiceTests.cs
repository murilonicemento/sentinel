using Reporting.Application.Interfaces;
using Reporting.Application.Models;
using Reporting.Application.Services;
using Sentinel.Auditing;

namespace Reporting.UnitTests;

public class ReportingReplayServiceTests
{
    private readonly RecordingAuditPublisher _audit = new();

    [Fact]
    public async Task RequestReplay_IsAuditedAsAPlatformRecordOfTheTokenSubject()
    {
        var sut = new ReportingReplayService(new RecordingReplayPublisher(), _audit, new FixedActor());

        await sut.RequestReplayAsync("reporting-events-dead-letter", "{\"tenantId\":\"secret\"}", "declared-name");

        var audit = Assert.Single(_audit.Published);
        Assert.Equal("DeadLetterReprocessed", audit.EventType);
        Assert.Equal("reporting-event.replay", audit.Action);
        Assert.Null(audit.TenantId);
        Assert.Equal(new AuditActor("User", "reporting-admin"), audit.Actor);
        Assert.Equal(new AuditResource("ReplayMessage", "reporting-events-replay:0:42"), audit.Resource);
        Assert.Contains("declared-name", System.Text.Json.JsonSerializer.Serialize(audit.Metadata));
        Assert.DoesNotContain("secret", System.Text.Json.JsonSerializer.Serialize(audit));
    }

    private sealed class RecordingAuditPublisher : IAuditEventPublisher
    {
        public List<AuditEventEnvelope> Published { get; } = [];

        public Task PublishAsync(AuditEventEnvelope auditEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(auditEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedActor : ICurrentActor
    {
        public AuditActor Get() => new(AuditActor.UserType, "reporting-admin");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RequestReplay_WithoutRequester_PublishesAsAdmin(string? requestedBy)
    {
        var publisher = new RecordingReplayPublisher();
        var sut = new ReportingReplayService(publisher, _audit, new FixedActor());

        var result = await sut.RequestReplayAsync("reporting-events-dead-letter", "{}", requestedBy);

        Assert.Equal("admin", publisher.LastRequestedBy);
        Assert.Equal("admin", result.RequestedBy);
    }

    [Fact]
    public async Task RequestReplay_WithRequester_ForwardsTopicPayloadAndRequester()
    {
        var publisher = new RecordingReplayPublisher();
        var sut = new ReportingReplayService(publisher, _audit, new FixedActor());

        var result = await sut.RequestReplayAsync("reporting-events-dead-letter", "{\"eventId\":\"1\"}", "operator");

        Assert.Equal("reporting-events-dead-letter", publisher.LastSourceTopic);
        Assert.Equal("{\"eventId\":\"1\"}", publisher.LastPayload);
        Assert.Equal("operator", result.RequestedBy);
    }

    private sealed class RecordingReplayPublisher : IReportingReplayPublisher
    {
        public string? LastSourceTopic { get; private set; }
        public string? LastPayload { get; private set; }
        public string? LastRequestedBy { get; private set; }

        public Task<ReplayPublishResult> PublishAsync(
            string sourceTopic,
            string payload,
            string requestedBy,
            CancellationToken cancellationToken = default)
        {
            LastSourceTopic = sourceTopic;
            LastPayload = payload;
            LastRequestedBy = requestedBy;

            return Task.FromResult(new ReplayPublishResult("reporting-events-replay", 0, 42, sourceTopic, requestedBy));
        }
    }
}
