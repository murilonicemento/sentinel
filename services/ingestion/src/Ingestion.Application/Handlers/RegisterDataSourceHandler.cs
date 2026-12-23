using System.Text.Json;
using Ingestion.Application.Auditing;
using Ingestion.Application.Commands;
using Ingestion.Application.Errors;
using Ingestion.Application.Interfaces.Repositories;
using Ingestion.Application.Interfaces.Services;
using Ingestion.Domain.AggregateRoots;
using Ingestion.Domain.Aggregates;
using Ingestion.Domain.Interfaces.Repositories;
using Ingestion.Domain.ValueObjects;
using Ingestion.Domain.Outbox;
using MediatR;
using Sentinel.Auditing;

namespace Ingestion.Application.Handlers;

public class RegisterDataSourceHandler : IRequestHandler<RegisterDataSourceCommand, (Guid dataSourceId, Guid tenantId)>
{
    private readonly ITenantRepository _tenantRepository;
    private readonly IDataSourceRepository _dataSourceRepository;
    private readonly IEventTypePermissionRepository _eventTypePermissionRepository;
    private readonly ITenantBillingGateway _tenantBillingGateway;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IOutboxRepository _outboxRepository;
    private readonly ICurrentActor _currentActor;
    private readonly TimeProvider _timeProvider;

    public RegisterDataSourceHandler(ITenantRepository tenantRepository, IDataSourceRepository dataSourceRepository,
        IEventTypePermissionRepository eventTypePermissionRepository, ITenantBillingGateway tenantBillingGateway,
        IUnitOfWork unitOfWork, IOutboxRepository outboxRepository, ICurrentActor currentActor,
        TimeProvider? timeProvider = null)
    {
        _outboxRepository = outboxRepository;
        _currentActor = currentActor;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _tenantRepository = tenantRepository;
        _dataSourceRepository = dataSourceRepository;
        _eventTypePermissionRepository = eventTypePermissionRepository;
        _tenantBillingGateway = tenantBillingGateway;
        _unitOfWork = unitOfWork;
    }

    public async Task<(Guid dataSourceId, Guid tenantId)> Handle(
        RegisterDataSourceCommand request,
        CancellationToken cancellationToken)
    {
        var tenantExists = await _tenantRepository.ExistsAsync(request.TenantId);

        if (!tenantExists)
            throw new IngestionReferenceNotFoundException(IngestionErrorCodes.TenantNotFound,
                $"Tenant {request.TenantId} not found.");

        var isTenantActive = await _tenantBillingGateway.ValidateTenantAsync(request.TenantId, cancellationToken);
        if (!isTenantActive)
            throw new IngestionRuleViolationException(IngestionErrorKind.Unprocessable, IngestionErrorCodes.TenantInactive,
                $"Tenant {request.TenantId} is not active or is not authorized in Tenants Billing.");

        var existing = await _dataSourceRepository.GetByNameAndTenantAsync(request.Name, request.TenantId);

        if (existing != null)
            throw new IngestionRuleViolationException(IngestionErrorKind.Conflict, IngestionErrorCodes.DataSourceAlreadyExists,
                $"DataSource '{request.Name}' already exists for this tenant.");

        var dataSourceId = Guid.NewGuid();
        var dataSource = new DataSource(
            dataSourceId,
            request.Name,
            request.Endpoint,
            DataSourceType.From(request.DataSourceType).Value,
            MeasurementType.From(request.MeasurementType).Value,
            CollectionFrequencyType.From(request.CollectionFrequency).Value,
            request.TenantId
        );
        var eventPermissions = request.EventPermissions
            .Select(eventTypePermission => new EventTypePermission
            {
                Id = Guid.NewGuid(),
                DataSourceId = dataSourceId,
                EventDomain = eventTypePermission.EventDomain,
                EventType = eventTypePermission.EventType
            }).ToList();

        var audit = IngestionAuditEvents.DataSourceRegistered(dataSource, eventPermissions, _timeProvider.GetUtcNow(),
            _currentActor.Get());

        // The data source, its event permissions and its audit event are written together, never one without the
        // others (transactional outbox, ADR-0014, ADR-0019).
        (Guid dataSourceId, Guid tenantId) registered = default;
        await _unitOfWork.ExecuteAsync(async _ =>
        {
            registered = await _dataSourceRepository.RegisterAsync(dataSource);
            if (!await _eventTypePermissionRepository.RegisterManyAsync(eventPermissions))
                throw new Exception("Unexpected exception occurred.");
            await _outboxRepository.RegisterAsync(new OutboxMessage(Guid.NewGuid(), dataSourceId,
                IngestionAuditEvents.Topic, SerializeAudit(audit)));
        }, cancellationToken);

        return registered;
    }

    // Same JSON as the Kafka publisher of Sentinel.Auditing (default options, PascalCase).
    private static string SerializeAudit(AuditEventEnvelope audit) => JsonSerializer.Serialize(audit);
}
