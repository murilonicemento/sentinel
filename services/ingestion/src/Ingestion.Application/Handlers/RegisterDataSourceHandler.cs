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
        // A tenant ingestion has not seen yet is read from tenants-billing, which owns tenants, and copied to the local
        // table together with its first data source (ING-24).
        var tenantToRegister = await _tenantRepository.ExistsAsync(request.TenantId)
            ? null
            : await FindTenantToRegisterAsync(request.TenantId, cancellationToken);

        if (tenantToRegister is null)
        {
            var isTenantActive = await _tenantBillingGateway.ValidateTenantAsync(request.TenantId, cancellationToken);
            if (!isTenantActive)
                throw TenantInactive(request.TenantId);
        }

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
            // A row deactivated locally keeps the tenant out even when tenants-billing has it active.
            if (tenantToRegister is not null && !await _tenantRepository.EnsureRegisteredAsync(tenantToRegister))
                throw TenantInactive(request.TenantId);
            registered = await _dataSourceRepository.RegisterAsync(dataSource);
            if (!await _eventTypePermissionRepository.RegisterManyAsync(eventPermissions))
                throw new Exception("Unexpected exception occurred.");
            await _outboxRepository.RegisterAsync(new OutboxMessage(Guid.NewGuid(), dataSourceId,
                IngestionAuditEvents.Topic, SerializeAudit(audit)));
        }, cancellationToken);

        return registered;
    }

    private async Task<Tenant> FindTenantToRegisterAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var lookup = await _tenantBillingGateway.FindTenantAsync(tenantId, cancellationToken);
        return lookup.Status switch
        {
            TenantLookupStatus.NotFound => throw new IngestionReferenceNotFoundException(
                IngestionErrorCodes.TenantNotFound, $"Tenant {tenantId} not found."),
            TenantLookupStatus.Found when lookup.IsActive => new Tenant
            {
                Id = tenantId,
                Name = lookup.Name!,
                IsActive = true,
                CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
            },
            // Inactive, or tenants-billing could not answer: fail closed, as for a tenant already known.
            _ => throw TenantInactive(tenantId)
        };
    }

    private static IngestionRuleViolationException TenantInactive(Guid tenantId) =>
        new(IngestionErrorKind.Unprocessable, IngestionErrorCodes.TenantInactive,
            $"Tenant {tenantId} is not active or is not authorized in Tenants Billing.");

    // Same JSON as the Kafka publisher of Sentinel.Auditing (default options, PascalCase).
    private static string SerializeAudit(AuditEventEnvelope audit) => JsonSerializer.Serialize(audit);
}
