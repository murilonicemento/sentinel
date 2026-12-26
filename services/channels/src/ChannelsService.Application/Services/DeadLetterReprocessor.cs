using ChannelsService.Application.Interfaces;
using ChannelsService.Domain.Events;
using Sentinel.Auditing;

namespace ChannelsService.Application.Services;

/// <summary>
/// Sends an undelivered notification back to <c>notification-events</c> and records who asked for it
/// (<c>DeadLetterReprocessed</c>, ADR-0019).
/// </summary>
/// <remarks>
/// channels has no outbox: the audit event follows the republication, and a failure to publish it fails the request
/// with the notification already republished (the record is then missing; ADR-0019 lists this loss). The message
/// body and recipients are not recorded.
/// </remarks>
public sealed class DeadLetterReprocessor(INotificationPublisher notificationPublisher,
    IAuditEventPublisher auditPublisher, ICurrentActor currentActor, TimeProvider? timeProvider = null)
{
    public const string AuditSource = "channels";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task ReprocessAsync(NotificationEvent notification, CancellationToken cancellationToken)
    {
        await notificationPublisher.PublishAsync(notification, cancellationToken);

        var occurredAt = _timeProvider.GetUtcNow();
        var tenantId = AuditEventEnvelope.TenantOrNull(notification.TenantId);
        await auditPublisher.PublishAsync(AuditEventEnvelope.Create(
            $"notification-reprocessed:{notification.EventId}:{AuditEventEnvelope.Ticks(occurredAt)}",
            "DeadLetterReprocessed",
            AuditSource,
            occurredAt,
            tenantId,
            "notification.reprocess",
            currentActor.Get(),
            new AuditResource("Notification", notification.EventId),
            afterState: new
            {
                notification.EventType,
                Priority = notification.PriorityEnum.ToString(),
                Channels = notification.Channels.Select(channel => channel.ToString()).ToList(),
                notification.FallbackEnabled
            },
            metadata: new
            {
                Topic = "notification-events",
                CorrelationId = string.IsNullOrEmpty(notification.CorrelationId) ? null : notification.CorrelationId,
                NotificationTenantId = tenantId is null ? notification.TenantId : null
            }), cancellationToken);
    }
}
