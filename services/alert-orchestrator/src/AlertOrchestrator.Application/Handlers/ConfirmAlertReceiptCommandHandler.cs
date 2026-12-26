using AlertOrchestrator.Application.Auditing;
using AlertOrchestrator.Application.Commands;
using AlertOrchestrator.Application.Interfaces.Messaging;
using AlertOrchestrator.Application.Interfaces.Observability;
using AlertOrchestrator.Domain.Interfaces.Repositories;
using MediatR;
using Microsoft.Extensions.Logging;
using Sentinel.Auditing;

namespace AlertOrchestrator.Application.Handlers;

public sealed class ConfirmAlertReceiptCommandHandler
    : IRequestHandler<ConfirmAlertReceiptCommand, ConfirmAlertReceiptOutcomeEnum>
{
    private readonly IAuditEventPublisher _auditPublisher;
    private readonly ICurrentActor _currentActor;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILogger<ConfirmAlertReceiptCommandHandler> _logger;
    private readonly IAlertMetrics _metrics;
    private readonly IAlertWindowRepository _windowRepository;

    public ConfirmAlertReceiptCommandHandler(
        IAlertWindowRepository windowRepository,
        IEventPublisher eventPublisher,
        IAlertMetrics metrics,
        ILogger<ConfirmAlertReceiptCommandHandler> logger,
        IAuditEventPublisher auditPublisher,
        ICurrentActor currentActor)
    {
        _auditPublisher = auditPublisher;
        _currentActor = currentActor;
        _windowRepository = windowRepository;
        _eventPublisher = eventPublisher;
        _metrics = metrics;
        _logger = logger;
    }

    public async Task<ConfirmAlertReceiptOutcomeEnum> Handle(ConfirmAlertReceiptCommand request,
        CancellationToken cancellationToken)
    {
        var window = await _windowRepository.GetByIdAsync(request.AlertWindowId, cancellationToken);
        if (window is null || !request.Scope.Allows(window.TenantId))
            return ConfirmAlertReceiptOutcomeEnum.NotFound;

        if (window.ConfirmedAt.HasValue)
            return ConfirmAlertReceiptOutcomeEnum.AlreadyConfirmed;

        if (!window.ConfirmReceipt())
            return ConfirmAlertReceiptOutcomeEnum.NotTriggered;

        // Published before the save that commits it (transactional outbox, ADR-0014); the audit event too (ADR-0019).
        foreach (var domainEvent in window.DomainEvents)
            await _eventPublisher.PublishAsync(domainEvent, cancellationToken);
        window.ClearDomainEvents();
        await _auditPublisher.PublishAsync(AlertAuditEvents.AlertConfirmed(window, _currentActor.Get()),
            cancellationToken);

        await _windowRepository.UpdateAsync(window, cancellationToken);

        _metrics.AlertConfirmed(window.Region, window.RiskType.ToString());

        _logger.LogInformation(
            "AlertConfirmed: Window {WindowId} confirmed by {ConfirmedBy}. Region: {Region}, RiskType: {RiskType}",
            window.Id, request.ConfirmedBy, window.Region, window.RiskType);

        return ConfirmAlertReceiptOutcomeEnum.Confirmed;
    }
}
