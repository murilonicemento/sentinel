using AlertOrchestrator.Application.Commands;
using AlertOrchestrator.Application.DTOs;
using AlertOrchestrator.Application.Events;
using AlertOrchestrator.Application.Interfaces.Messaging;
using AlertOrchestrator.Application.Interfaces.Observability;
using AlertOrchestrator.Application.Interfaces.Services;
using AlertOrchestrator.Application.Ports;
using AlertOrchestrator.Application.Services;
using AlertOrchestrator.Domain.Aggregates;
using AlertOrchestrator.Domain.Configuration;
using AlertOrchestrator.Domain.Enums;
using AlertOrchestrator.Domain.Interfaces.Repositories;
using AlertOrchestrator.Domain.ValueObjects;
using MediatR;
using Microsoft.Extensions.Logging;

namespace AlertOrchestrator.Application.Handlers;

public sealed class RiskUpdatedEventHandler : INotificationHandler<RiskUpdatedEvent>
{
    private readonly ICommandPublisher _commandPublisher;
    private readonly IAlertConfigurationPort _configurationPort;
    private readonly IEventPublisher _eventPublisher;
    private readonly IIdempotencyService _idempotencyService;
    private readonly ILogger<RiskUpdatedEventHandler> _logger;
    private readonly IAlertMetrics _metrics;
    private readonly IAlertWindowRepository _windowRepository;
    private readonly ITenantBillingGateway _tenantBillingGateway;
    private readonly TriggeredAlertReporter _triggeredAlertReporter;

    public RiskUpdatedEventHandler(
        IAlertWindowRepository windowRepository,
        IEventPublisher eventPublisher,
        ICommandPublisher commandPublisher,
        IIdempotencyService idempotencyService,
        IAlertConfigurationPort configurationPort,
        IAlertMetrics metrics,
        ILogger<RiskUpdatedEventHandler> logger,
        ITenantBillingGateway tenantBillingGateway,
        TriggeredAlertReporter triggeredAlertReporter)
    {
        _windowRepository = windowRepository;
        _eventPublisher = eventPublisher;
        _commandPublisher = commandPublisher;
        _idempotencyService = idempotencyService;
        _configurationPort = configurationPort;
        _metrics = metrics;
        _logger = logger;
        _tenantBillingGateway = tenantBillingGateway;
        _triggeredAlertReporter = triggeredAlertReporter;
    }

    public async Task Handle(RiskUpdatedEvent notification, CancellationToken cancellationToken)
    {
        var claim = await _idempotencyService.TryBeginAsync(notification.EventId, cancellationToken);
        if (claim == IdempotencyClaimResult.AlreadyProcessed)
        {
            _logger.LogInformation("Event {EventId} already processed, skipping", notification.EventId);
            return;
        }

        if (claim == IdempotencyClaimResult.InProgress)
            throw new MessageInProgressException(notification.EventId);

        try
        {
            if (!string.IsNullOrWhiteSpace(notification.TenantId))
            {
                var isTenantActive = await _tenantBillingGateway.ValidateTenantAsync(notification.TenantId, cancellationToken);
                if (!isTenantActive)
                {
                    _logger.LogWarning(
                        "Tenant {TenantId} is not active or not authorized. Skipping RiskUpdatedEvent {EventId}",
                        notification.TenantId, notification.EventId);
                    await _idempotencyService.CompleteAsync(notification.EventId, cancellationToken);
                    return;
                }
            }

            var config =
                await _configurationPort.GetConfigurationAsync(notification.RiskType, notification.TenantId,
                    cancellationToken);

            if (!ShouldEvaluate(config, notification.RiskScore))
            {
                // Information, not Debug: a discarded risk-updated is otherwise invisible in compose and production
                // (AO-15).
                _logger.LogInformation(
                    "Risk-updated {EventId} discarded: score {Score} below 80% of the {RiskType} threshold {Threshold} in {Region}",
                    notification.EventId, notification.RiskScore, notification.RiskType, config.Threshold,
                    notification.Region);
                await _idempotencyService.CompleteAsync(notification.EventId, cancellationToken);
                return;
            }

            var window = await _windowRepository.GetOpenWindowAsync(
                notification.Region,
                RiskType.FromString(notification.RiskType),
                notification.TenantId,
                cancellationToken);

            if (window is null)
            {
                window = AlertWindow.Open(
                    notification.Region,
                    RiskType.FromString(notification.RiskType),
                    notification.TenantId,
                    config.Threshold,
                    config.WindowDuration);

                // Messages are published before the save that commits them (transactional outbox, ADR-0014).
                foreach (var domainEvent in window.DomainEvents)
                    await _eventPublisher.PublishAsync(domainEvent, cancellationToken);
                window.ClearDomainEvents();

                await _windowRepository.AddAsync(window, cancellationToken);

                _logger.LogInformation(
                    "AlertWindowOpened: {WindowId} for {Region}/{RiskType} with threshold {Threshold}",
                    window.Id, notification.Region, notification.RiskType, config.Threshold);

                _metrics.AlertWindowOpened(notification.Region, notification.RiskType);
            }

            var signal = new Signal(
                MapSource(notification.Metadata.GetValueOrDefault("source", "SENSOR")),
                notification.Timestamp,
                notification.EventId,
                notification.RiskScore,
                RiskType.FromString(notification.RiskType),
                notification.Metadata);

            window.AddSignal(signal);
            _metrics.SignalAdded(notification.Region, notification.RiskType, signal.Source.ToString());

            _logger.LogDebug(
                "SignalAdded: Event {EventId} added to window {WindowId} from source {Source}",
                notification.EventId, window.Id, signal.Source);

            var quorumConfig = new QuorumConfiguration(
                config.MinimumQuorumSignals,
                config.RequiredDistinctSources,
                config.RequireSensor,
                config.RequireSatellite);

            if (window.TryTrigger(notification.RiskScore, quorumConfig))
            {
                // Every message of the trigger is published before the save that commits them (ADR-0014).
                foreach (var domainEvent in window.DomainEvents)
                    await _eventPublisher.PublishAsync(domainEvent, cancellationToken);
                window.ClearDomainEvents();

                var command = new TriggerAlertCommand(
                    window.Id,
                    window.Region,
                    window.RiskType.ToString(),
                    notification.RiskScore,
                    window.Signals.Count,
                    window.Signals.Select(s => s.Source.ToString()).ToList(),
                    DateTime.UtcNow,
                    window.CurrentEscalationLevel,
                    TenantId: window.TenantId);

                await _commandPublisher.PublishAsync(command, cancellationToken);
                await _triggeredAlertReporter.ReportAsync(window.TenantId, window.Id, window.Region,
                    notification.RiskScore, command.TriggeredAt, cancellationToken);

                await _windowRepository.UpdateAsync(window, cancellationToken);

                _metrics.AlertTriggered(notification.Region, notification.RiskType, window.Signals.Count);
                _logger.LogInformation(
                    "AlertTriggered: Window {WindowId} triggered with {SignalCount} signals. Score: {Score}, Region: {Region}, RiskType: {RiskType}",
                    window.Id, window.Signals.Count, notification.RiskScore, notification.Region,
                    notification.RiskType);
            }
            else
            {
                await _windowRepository.UpdateAsync(window, cancellationToken);

                var quorumMet = window.MeetsQuorum(quorumConfig);
                if (!quorumMet)
                    _metrics.QuorumFailed(
                        notification.Region,
                        notification.RiskType,
                        window.Signals.Count,
                        quorumConfig.MinimumSignals);

                _logger.LogDebug(
                    "WindowUpdated: {WindowId} signals: {SignalCount}, QuorumMet: {QuorumMet}, ShouldTrigger: {ShouldTrigger}",
                    window.Id, window.Signals.Count, quorumMet, window.ShouldTrigger(notification.RiskScore));
            }

            await _idempotencyService.CompleteAsync(notification.EventId, cancellationToken);
        }
        catch
        {
            // Lets a retry or another instance process the event; the consumer logs the failure.
            await _idempotencyService.AbandonAsync(notification.EventId, CancellationToken.None);
            throw;
        }
    }

    private static bool ShouldEvaluate(TriggerRuleConfiguration config, double riskScore)
    {
        return riskScore >= config.Threshold * 0.8;
    }

    private static SignalSource MapSource(string source)
    {
        return source.ToUpperInvariant() switch
        {
            "SENSOR" => SignalSource.Sensor,
            "SATELLITE" => SignalSource.Satellite,
            "ML" or "MACHINELEARNING" => SignalSource.MachineLearning,
            "API" or "EXTERNAL" => SignalSource.ExternalApi,
            _ => SignalSource.Sensor
        };
    }
}
