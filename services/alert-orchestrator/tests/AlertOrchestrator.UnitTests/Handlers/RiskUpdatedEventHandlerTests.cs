using Microsoft.Extensions.Logging.Abstractions;
using AlertOrchestrator.Application.Services;
using AlertOrchestrator.Application.Commands;
using AlertOrchestrator.Application.DTOs;
using AlertOrchestrator.Application.Events;
using AlertOrchestrator.Application.Handlers;
using AlertOrchestrator.Application.Interfaces.Messaging;
using AlertOrchestrator.Application.Interfaces.Observability;
using AlertOrchestrator.Application.Interfaces.Services;
using AlertOrchestrator.Application.Ports;
using AlertOrchestrator.Domain.Aggregates;
using AlertOrchestrator.Domain.Configuration;
using AlertOrchestrator.Domain.Events;
using AlertOrchestrator.Domain.Interfaces.Repositories;
using AlertOrchestrator.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Moq;

namespace AlertOrchestrator.UnitTests.Handlers;

public class RiskUpdatedEventHandlerTests
{
    private readonly Mock<IAlertWindowRepository> _windowRepository = new();
    private readonly Mock<IEventPublisher> _eventPublisher = new();
    private readonly Mock<ICommandPublisher> _commandPublisher = new();
    private readonly Mock<IIdempotencyService> _idempotencyService = new();
    private readonly Mock<IAlertConfigurationPort> _configurationPort = new();
    private readonly Mock<IAlertMetrics> _metrics = new();
    private readonly Mock<ILogger<RiskUpdatedEventHandler>> _logger = new();
    private readonly Mock<ITenantBillingGateway> _tenantBillingGateway = new();
    private readonly Mock<ITenantUsagePublisher> _usagePublisher = new();
    private readonly Mock<IReportingEventPublisher> _reportingPublisher = new();

    public RiskUpdatedEventHandlerTests()
    {
        // Default tenant billing gateway to return true (active tenant)
        _tenantBillingGateway
            .Setup(x => x.ValidateTenantAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    private RiskUpdatedEventHandler CreateHandler() => new(
        _windowRepository.Object,
        _eventPublisher.Object,
        _commandPublisher.Object,
        _idempotencyService.Object,
        _configurationPort.Object,
        _metrics.Object,
        _logger.Object,
        _tenantBillingGateway.Object,
        new TriggeredAlertReporter(_usagePublisher.Object, _reportingPublisher.Object,
            NullLogger<TriggeredAlertReporter>.Instance));

    [Fact]
    public async Task Handle_WhenRiskScoreBelowThreshold_ShouldOpenWindowWithoutTriggeringAlert()
    {
        var notification = new RiskUpdatedEvent(
            Guid.NewGuid(),
            "region-1",
            "flood",
            50,
            "tenant-1",
            DateTime.UtcNow,
            new Dictionary<string, string>());

        _idempotencyService
            .Setup(x => x.TryBeginAsync(notification.EventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdempotencyClaimResult.Acquired);

        _configurationPort
            .Setup(x => x.GetConfigurationAsync(notification.RiskType, notification.TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TriggerRuleConfiguration(
                100,
                TimeSpan.FromMinutes(30),
                1,
                1,
                RequireSensor: false,
                RequireSatellite: false));

        _windowRepository
            .Setup(x => x.GetOpenWindowAsync(notification.Region, It.IsAny<RiskType>(), notification.TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AlertWindow?)null);

        _windowRepository
            .Setup(x => x.AddAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _windowRepository
            .Setup(x => x.UpdateAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler = CreateHandler();
        await handler.Handle(notification, CancellationToken.None);

        _windowRepository.Verify(x => x.AddAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()), Times.Never);
        _windowRepository.Verify(x => x.UpdateAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()), Times.Never);
        _eventPublisher.Verify(x => x.PublishAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
        _commandPublisher.Verify(x => x.PublishAsync(It.IsAny<TriggerAlertCommand>(), It.IsAny<CancellationToken>()), Times.Never);
        _idempotencyService.Verify(x => x.CompleteAsync(notification.EventId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenRiskScoreAboveThreshold_ShouldTriggerAlertAndPublishCommand()
    {
        await TriggerAsync("tenant-1");

        _commandPublisher.Verify(x => x.PublishAsync(
            It.Is<TriggerAlertCommand>(c => c.TenantId == "tenant-1" && c.Region == "region-1"),
            It.IsAny<CancellationToken>()), Times.Once);
        // "tenant-1" is not a tenant id, so there is no tenant to bill; reporting only needs the tenant.
        _usagePublisher.Verify(x => x.PublishAsync(It.IsAny<TenantUsageEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _reportingPublisher.Verify(x => x.PublishAsync(
            It.Is<ReportingEventEnvelope>(e => e.TenantId == "tenant-1" && e.EventType == "AlertTriggered"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenAlertTriggers_SendsAlertTriggeredToReporting()
    {
        var reported = new List<ReportingEventEnvelope>();
        _reportingPublisher.Setup(x => x.PublishAsync(It.IsAny<ReportingEventEnvelope>(), It.IsAny<CancellationToken>()))
            .Callback<ReportingEventEnvelope, CancellationToken>((e, _) => reported.Add(e))
            .Returns(Task.CompletedTask);
        TriggerAlertCommand? command = null;
        _commandPublisher.Setup(x => x.PublishAsync(It.IsAny<TriggerAlertCommand>(), It.IsAny<CancellationToken>()))
            .Callback<TriggerAlertCommand, CancellationToken>((c, _) => command = c)
            .Returns(Task.CompletedTask);

        await TriggerAsync("tenant-1", setupCommandPublisher: false);

        var reportingEvent = Assert.Single(reported);
        Assert.Equal(new ReportingEventEnvelope($"alert-triggered:{command!.AlertWindowId:N}", "AlertTriggered",
            "tenant-1", "region-1", "HIGH", "none", command.RiskScore, "SUCCESS", command.TriggeredAt,
            "alert-orchestrator"), reportingEvent);
    }

    [Fact]
    public async Task Handle_WhenAlertTriggers_ReportsOneAlertOfUsageForTheWindowsTenant()
    {
        var tenantId = Guid.NewGuid();
        var usages = new List<TenantUsageEvent>();
        _usagePublisher.Setup(x => x.PublishAsync(It.IsAny<TenantUsageEvent>(), It.IsAny<CancellationToken>()))
            .Callback<TenantUsageEvent, CancellationToken>((usage, _) => usages.Add(usage))
            .Returns(Task.CompletedTask);
        Guid? windowId = null;
        _commandPublisher.Setup(x => x.PublishAsync(It.IsAny<TriggerAlertCommand>(), It.IsAny<CancellationToken>()))
            .Callback<TriggerAlertCommand, CancellationToken>((command, _) => windowId = command.AlertWindowId)
            .Returns(Task.CompletedTask);

        await TriggerAsync(tenantId.ToString(), setupCommandPublisher: false);

        var usage = Assert.Single(usages);
        Assert.Equal(TenantUsageEvent.ForTriggeredAlert(tenantId.ToString(), windowId!.Value), usage);
        Assert.Equal(new TenantUsageEvent(tenantId, 0, 1, 0, 0, usage.EventId), usage);
    }

    private async Task TriggerAsync(string tenantId, bool setupCommandPublisher = true)
    {
        var notification = new RiskUpdatedEvent(
            Guid.NewGuid(),
            "region-1",
            "flood",
            150,
            tenantId,
            DateTime.UtcNow,
            new Dictionary<string, string>());

        _idempotencyService
            .Setup(x => x.TryBeginAsync(notification.EventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdempotencyClaimResult.Acquired);

        _configurationPort
            .Setup(x => x.GetConfigurationAsync(notification.RiskType, notification.TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TriggerRuleConfiguration(
                100,
                TimeSpan.FromMinutes(30),
                1,
                1,
                RequireSensor: false,
                RequireSatellite: false));

        _windowRepository
            .Setup(x => x.GetOpenWindowAsync(notification.Region, It.IsAny<RiskType>(), notification.TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AlertWindow?)null);

        _windowRepository
            .Setup(x => x.AddAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _windowRepository
            .Setup(x => x.UpdateAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _eventPublisher
            .Setup(x => x.PublishAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        if (setupCommandPublisher)
            _commandPublisher
                .Setup(x => x.PublishAsync(It.IsAny<TriggerAlertCommand>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

        var handler = CreateHandler();
        await handler.Handle(notification, CancellationToken.None);

        _windowRepository.Verify(x => x.AddAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()), Times.Once);
        _windowRepository.Verify(x => x.UpdateAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()), Times.Once);
        _eventPublisher.Verify(x => x.PublishAsync(It.Is<object>(o => o is AlertTriggeredEvent), It.IsAny<CancellationToken>()), Times.Once);
        _idempotencyService.Verify(x => x.CompleteAsync(notification.EventId, It.IsAny<CancellationToken>()), Times.Once);
    }

    private static RiskUpdatedEvent Event() =>
        new(Guid.NewGuid(), "region-1", "flood", 90, "tenant-1", DateTime.UtcNow, new Dictionary<string, string>());

    [Fact]
    public async Task Handle_WhenEventAlreadyProcessed_SkipsWithoutTouchingWindows()
    {
        var notification = Event();
        _idempotencyService
            .Setup(x => x.TryBeginAsync(notification.EventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdempotencyClaimResult.AlreadyProcessed);

        await CreateHandler().Handle(notification, CancellationToken.None);

        _windowRepository.VerifyNoOtherCalls();
        _idempotencyService.Verify(x => x.CompleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenAnotherConsumerHoldsTheClaim_ThrowsSoTheMessageIsRetried()
    {
        var notification = Event();
        _idempotencyService
            .Setup(x => x.TryBeginAsync(notification.EventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdempotencyClaimResult.InProgress);

        await Assert.ThrowsAsync<MessageInProgressException>(
            () => CreateHandler().Handle(notification, CancellationToken.None));

        _windowRepository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_WhenProcessingFails_AbandonsTheClaimAndRethrows()
    {
        var notification = Event();
        _idempotencyService
            .Setup(x => x.TryBeginAsync(notification.EventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdempotencyClaimResult.Acquired);
        _configurationPort
            .Setup(x => x.GetConfigurationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("configuration store timeout"));

        await Assert.ThrowsAsync<TimeoutException>(() => CreateHandler().Handle(notification, CancellationToken.None));

        _idempotencyService.Verify(x => x.AbandonAsync(notification.EventId, It.IsAny<CancellationToken>()), Times.Once);
        _idempotencyService.Verify(x => x.CompleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// With the transactional outbox, publishing only stages a message: it is committed by the next save of the window.
    /// Every message of a trigger must therefore be published before the window is saved, or it would be left out of
    /// the transaction.
    /// </summary>
    [Fact]
    public async Task Handle_WhenAlertTriggers_PublishesEveryMessageBeforeSavingTheWindow()
    {
        var tenantId = Guid.NewGuid().ToString();
        var notification = new RiskUpdatedEvent(Guid.NewGuid(), "region-1", "flood", 150, tenantId, DateTime.UtcNow,
            new Dictionary<string, string>());
        var calls = new List<string>();

        _idempotencyService
            .Setup(x => x.TryBeginAsync(notification.EventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdempotencyClaimResult.Acquired);
        _configurationPort
            .Setup(x => x.GetConfigurationAsync(notification.RiskType, notification.TenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TriggerRuleConfiguration(100, TimeSpan.FromMinutes(30), 1, 1, RequireSensor: false,
                RequireSatellite: false));
        _windowRepository
            .Setup(x => x.GetOpenWindowAsync(notification.Region, It.IsAny<RiskType>(), notification.TenantId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((AlertWindow?)null);
        _windowRepository.Setup(x => x.AddAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("add")).Returns(Task.CompletedTask);
        _windowRepository.Setup(x => x.UpdateAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("update")).Returns(Task.CompletedTask);
        _eventPublisher.Setup(x => x.PublishAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((e, _) => calls.Add(e.GetType().Name)).Returns(Task.CompletedTask);
        _commandPublisher.Setup(x => x.PublishAsync(It.IsAny<TriggerAlertCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("command")).Returns(Task.CompletedTask);
        _usagePublisher.Setup(x => x.PublishAsync(It.IsAny<TenantUsageEvent>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("usage")).Returns(Task.CompletedTask);
        _reportingPublisher.Setup(x => x.PublishAsync(It.IsAny<ReportingEventEnvelope>(), It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("reporting")).Returns(Task.CompletedTask);

        await CreateHandler().Handle(notification, CancellationToken.None);

        Assert.True(calls.IndexOf(nameof(AlertWindowOpenedEvent)) < calls.IndexOf("add"), string.Join(", ", calls));
        var save = calls.LastIndexOf("update");
        Assert.All(new[] { nameof(AlertTriggeredEvent), "command", "usage", "reporting" },
            message => Assert.InRange(calls.IndexOf(message), 0, save - 1));
        Assert.Equal("update", calls[^1]);
    }
}
