using AlertOrchestrator.Application.Commands;
using AlertOrchestrator.Application.DTOs;
using AlertOrchestrator.Application.Handlers;
using AlertOrchestrator.Application.Interfaces.Messaging;
using AlertOrchestrator.Application.Interfaces.Observability;
using AlertOrchestrator.Domain.Aggregates;
using AlertOrchestrator.Domain.Configuration;
using AlertOrchestrator.Domain.Enums;
using AlertOrchestrator.Domain.Events;
using AlertOrchestrator.Domain.Interfaces.Repositories;
using AlertOrchestrator.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sentinel.Auditing;

namespace AlertOrchestrator.UnitTests.Handlers;

public class ConfirmAlertReceiptCommandHandlerTests
{
    private readonly Mock<IAlertWindowRepository> _repository = new();
    private readonly Mock<IEventPublisher> _publisher = new();
    private readonly Mock<IAlertMetrics> _metrics = new();
    private readonly List<AuditEventEnvelope> _audited = new();
    private readonly Mock<IAuditEventPublisher> _audit = new();
    private readonly Mock<ICurrentActor> _actor = new();

    public ConfirmAlertReceiptCommandHandlerTests()
    {
        _audit.Setup(a => a.PublishAsync(It.IsAny<AuditEventEnvelope>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEventEnvelope, CancellationToken>((e, _) => _audited.Add(e))
            .Returns(Task.CompletedTask);
        _actor.Setup(a => a.Get()).Returns(new AuditActor(AuditActor.UserType, "user-1"));
    }

    private ConfirmAlertReceiptCommandHandler CreateHandler() =>
        new(_repository.Object, _publisher.Object, _metrics.Object,
            NullLogger<ConfirmAlertReceiptCommandHandler>.Instance, _audit.Object, _actor.Object);

    private static AlertWindow OpenWindow(string? tenantId = "tenant-a") =>
        AlertWindow.Open("region-1", RiskType.Flood, tenantId, 100, TimeSpan.FromHours(1));

    private static AlertWindow TriggeredWindow(string? tenantId = "tenant-a")
    {
        var window = OpenWindow(tenantId);
        window.AddSignal(new Signal(SignalSource.Sensor, DateTime.UtcNow, Guid.NewGuid(), 150, RiskType.Flood,
            new Dictionary<string, string>()));
        window.TryTrigger(150, new QuorumConfiguration(MinimumSignals: 1));
        window.ClearDomainEvents();
        return window;
    }

    private void Returns(AlertWindow? window, Guid id) =>
        _repository.Setup(r => r.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(window);

    private static ConfirmAlertReceiptCommand Command(Guid id, AlertWindowAccessScope scope) =>
        new(id, "user-1", scope);

    [Fact]
    public async Task Handle_TriggeredWindowOfCallersTenant_ConfirmsPersistsAndPublishes()
    {
        var window = TriggeredWindow();
        Returns(window, window.Id);

        var outcome = await CreateHandler().Handle(
            Command(window.Id, AlertWindowAccessScope.ForTenants(["tenant-a"])), CancellationToken.None);

        Assert.Equal(ConfirmAlertReceiptOutcomeEnum.Confirmed, outcome);
        Assert.NotNull(window.ConfirmedAt);
        _repository.Verify(r => r.UpdateAsync(window, It.IsAny<CancellationToken>()), Times.Once);
        _publisher.Verify(p => p.PublishAsync<object>(It.Is<object>(e => e is AlertConfirmedEvent),
            It.IsAny<CancellationToken>()), Times.Once);
        _metrics.Verify(m => m.AlertConfirmed("region-1", It.IsAny<string>()), Times.Once);
        Assert.Empty(window.DomainEvents);
    }

    [Fact]
    public async Task Handle_Confirmation_IsAuditedWithTheWindowTenantAndTheCaller()
    {
        var tenantId = Guid.NewGuid().ToString();
        var window = TriggeredWindow(tenantId);
        Returns(window, window.Id);

        await CreateHandler().Handle(Command(window.Id, AlertWindowAccessScope.ForTenants([tenantId])),
            CancellationToken.None);

        var audit = Assert.Single(_audited);
        Assert.Equal("AlertConfirmed", audit.EventType);
        Assert.Equal("alert.confirm", audit.Action);
        Assert.Equal($"alert-confirmed:{window.Id:N}", audit.EventId);
        Assert.Equal(tenantId, audit.TenantId);
        Assert.Equal(new AuditActor("User", "user-1"), audit.Actor);
        Assert.Equal(new AuditResource("AlertWindow", window.Id.ToString()), audit.Resource);
        Assert.Equal(AuditEventEnvelope.Iso(window.ConfirmedAt!.Value), audit.OccurredAt);
    }

    [Fact]
    public async Task Handle_WindowWhoseTenantIsNotAUuid_IsAuditedAsAPlatformRecordKeepingTheValue()
    {
        var window = TriggeredWindow();
        Returns(window, window.Id);

        await CreateHandler().Handle(Command(window.Id, AlertWindowAccessScope.ForTenants(["tenant-a"])),
            CancellationToken.None);

        var audit = Assert.Single(_audited);
        Assert.Null(audit.TenantId);
        Assert.Contains("\"WindowTenantId\":\"tenant-a\"", MetadataJson(audit));
    }

    private static string MetadataJson(AuditEventEnvelope audit) =>
        System.Text.Json.JsonSerializer.Serialize(audit.Metadata);

    [Fact]
    public async Task Handle_MissingWindow_ReturnsNotFound()
    {
        var id = Guid.NewGuid();
        Returns(null, id);

        var outcome = await CreateHandler().Handle(Command(id, AlertWindowAccessScope.Platform), CancellationToken.None);

        Assert.Equal(ConfirmAlertReceiptOutcomeEnum.NotFound, outcome);
        _repository.Verify(r => r.UpdateAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WindowOfAnotherTenant_ReturnsNotFoundWithoutConfirming()
    {
        var window = TriggeredWindow("tenant-b");
        Returns(window, window.Id);

        var outcome = await CreateHandler().Handle(
            Command(window.Id, AlertWindowAccessScope.ForTenants(["tenant-a"])), CancellationToken.None);

        Assert.Equal(ConfirmAlertReceiptOutcomeEnum.NotFound, outcome);
        Assert.Null(window.ConfirmedAt);
        _repository.Verify(r => r.UpdateAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()), Times.Never);
        _publisher.Verify(p => p.PublishAsync<object>(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_PlatformScope_ConfirmsWindowOfAnyTenant()
    {
        var window = TriggeredWindow("tenant-b");
        Returns(window, window.Id);

        var outcome = await CreateHandler().Handle(Command(window.Id, AlertWindowAccessScope.Platform),
            CancellationToken.None);

        Assert.Equal(ConfirmAlertReceiptOutcomeEnum.Confirmed, outcome);
    }

    [Fact]
    public async Task Handle_OpenWindow_ReturnsNotTriggered()
    {
        var window = OpenWindow();
        window.ClearDomainEvents();
        Returns(window, window.Id);

        var outcome = await CreateHandler().Handle(
            Command(window.Id, AlertWindowAccessScope.ForTenants(["tenant-a"])), CancellationToken.None);

        Assert.Equal(ConfirmAlertReceiptOutcomeEnum.NotTriggered, outcome);
        _repository.Verify(r => r.UpdateAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_AlreadyConfirmed_ReturnsAlreadyConfirmedWithoutSideEffects()
    {
        var window = TriggeredWindow();
        window.ConfirmReceipt();
        window.ClearDomainEvents();
        Returns(window, window.Id);

        var outcome = await CreateHandler().Handle(
            Command(window.Id, AlertWindowAccessScope.ForTenants(["tenant-a"])), CancellationToken.None);

        Assert.Equal(ConfirmAlertReceiptOutcomeEnum.AlreadyConfirmed, outcome);
        _repository.Verify(r => r.UpdateAsync(It.IsAny<AlertWindow>(), It.IsAny<CancellationToken>()), Times.Never);
        _publisher.Verify(p => p.PublishAsync<object>(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(_audited);
    }
}
