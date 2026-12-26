using Reporting.Application.Interfaces;
using Reporting.Application.Models;
using Sentinel.Auditing;

namespace Reporting.Application.Services;

/// <summary>
/// Republishes a failed message to <c>reporting-events-replay</c> and records who asked for it
/// (<c>DeadLetterReprocessed</c>, ADR-0019).
/// </summary>
/// <remarks>
/// A replay is a platform action (only <c>Reporting.Admin</c> may request it), so the record has no tenant. The actor
/// comes from the token; <c>requestedBy</c> is what the client declared and goes in the metadata. reporting has no
/// outbox: the audit event follows the republication, and a failure to publish it fails the request with the message
/// already republished (ADR-0019 lists this loss). The payload is not recorded.
/// </remarks>
public sealed class ReportingReplayService
{
    public const string AuditSource = "reporting";
    private const string DefaultRequester = "admin";

    private readonly IReportingReplayPublisher _replayPublisher;
    private readonly IAuditEventPublisher _auditPublisher;
    private readonly ICurrentActor _currentActor;
    private readonly TimeProvider _timeProvider;

    public ReportingReplayService(IReportingReplayPublisher replayPublisher, IAuditEventPublisher auditPublisher,
        ICurrentActor currentActor, TimeProvider? timeProvider = null)
    {
        _replayPublisher = replayPublisher;
        _auditPublisher = auditPublisher;
        _currentActor = currentActor;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ReplayPublishResult> RequestReplayAsync(
        string sourceTopic,
        string payload,
        string? requestedBy,
        CancellationToken cancellationToken = default)
    {
        var requester = string.IsNullOrWhiteSpace(requestedBy) ? DefaultRequester : requestedBy;

        var result = await _replayPublisher.PublishAsync(sourceTopic, payload, requester, cancellationToken);

        var replayed = $"{result.Topic}:{result.Partition}:{result.Offset}";
        await _auditPublisher.PublishAsync(AuditEventEnvelope.Create(
            $"reporting-replay:{replayed}",
            "DeadLetterReprocessed",
            AuditSource,
            _timeProvider.GetUtcNow(),
            null,
            "reporting-event.replay",
            _currentActor.Get(),
            new AuditResource("ReplayMessage", replayed),
            afterState: new { result.Topic, result.Partition, result.Offset },
            metadata: new { result.SourceTopic, RequestedBy = result.RequestedBy }), cancellationToken);

        return result;
    }
}
