using TenantsBilling.Application.Auditing;
using TenantsBilling.Application.Errors;
using TenantsBilling.Application.Persistence;
using TenantsBilling.Domain.Aggregates;
using TenantsBilling.Domain.Enums;
using TenantsBilling.Domain.Events;
using TenantsBilling.Domain.Repositories;
using TenantsBilling.Domain.Services;
using Sentinel.Auditing;

namespace TenantsBilling.Application.Services;

public sealed record CreateTenantCommand(string Name, Guid PlanId, string? Region = null, string? TimeZone = null);

public sealed class TenantManagementService
{
    private readonly ITenantRepository _tenantRepository;
    private readonly IPlanRepository _planRepository;
    private readonly ITenantEventPublisher _eventPublisher;
    private readonly ITenantUsageRepository _usageRepository;
    private readonly TimeProvider _timeProvider;
    private readonly IAuditEventPublisher _auditPublisher;
    private readonly ICurrentActor _currentActor;
    private readonly IUnitOfWork _unitOfWork;

    public TenantManagementService(ITenantRepository tenantRepository, IPlanRepository planRepository,
        ITenantEventPublisher eventPublisher, ITenantUsageRepository usageRepository,
        IAuditEventPublisher auditPublisher, ICurrentActor currentActor, IUnitOfWork unitOfWork,
        TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _auditPublisher = auditPublisher;
        _currentActor = currentActor;
        _tenantRepository = tenantRepository;
        _planRepository = planRepository;
        _eventPublisher = eventPublisher;
        _usageRepository = usageRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<Tenant> CreateTenantAsync(CreateTenantCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Name))
            throw new ArgumentException("Tenant name is required.", nameof(command));

        if (command.PlanId == Guid.Empty)
            throw new ArgumentException("Plan id is required.", nameof(command));

        var existingTenant = await _tenantRepository.GetByNameAsync(command.Name, cancellationToken);
        if (existingTenant is not null)
            throw new TenantsBillingException(TenantsBillingErrorKind.Conflict, TenantsBillingErrorCodes.TenantAlreadyExists,
                $"Tenant '{command.Name}' already exists.");

        var plan = await _planRepository.GetByIdAsync(command.PlanId, cancellationToken);
        if (plan is null)
            throw new TenantsBillingException(TenantsBillingErrorKind.Unprocessable, TenantsBillingErrorCodes.PlanNotFound,
                "Plan not found.");

        var tenant = Tenant.Create(command.Name, command.PlanId, command.Region, command.TimeZone);
        // The tenant and its messages commit together (transactional outbox, ADR-0014).
        return await _unitOfWork.ExecuteAsync(async ct =>
        {
            await _tenantRepository.AddAsync(tenant, ct);
            await _eventPublisher.PublishAsync("TenantCreated",
                new { tenant.Id, tenant.Name, tenant.PlanId, tenant.Region, tenant.TimeZone }, ct);
            await _auditPublisher.PublishAsync(TenantAuditEvents.TenantCreated(tenant, _currentActor.Get()), ct);
            return tenant;
        }, cancellationToken);
    }

    public Task<TenantQuotaStatus> RegisterUsageAsync(Guid tenantId, int eventsConsumed, int alertsTriggered, int apiRequests, int channelUsage, CancellationToken cancellationToken = default)
        => RegisterUsageAsync(tenantId, eventsConsumed, alertsTriggered, apiRequests, channelUsage, sourceEventId: null,
            cancellationToken);

    /// <summary>
    /// Adds the usage to the tenant's current billing period (calendar month in the tenant's time zone) and returns the
    /// period's quota status against the plan limits.
    /// </summary>
    /// <param name="sourceEventId">
    /// Identifies the usage event (its EventId, or topic/partition/offset). An event already recorded is not counted
    /// again; the id is also copied to the quota events. Null for direct API calls, which are not deduplicated.
    /// </param>
    public async Task<TenantQuotaStatus> RegisterUsageAsync(Guid tenantId, int eventsConsumed, int alertsTriggered,
        int apiRequests, int channelUsage, string? sourceEventId, CancellationToken cancellationToken = default)
    {
        var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken)
            ?? throw new TenantsBillingException(TenantsBillingErrorKind.NotFound, TenantsBillingErrorCodes.TenantNotFound,
                "Tenant not found.");

        if (tenant.IsBlocked)
            return TenantQuotaStatus.HardLimit;

        var plan = await _planRepository.GetByIdAsync(tenant.PlanId, cancellationToken)
            ?? throw new TenantsBillingException(TenantsBillingErrorKind.Unprocessable, TenantsBillingErrorCodes.PlanNotFound,
                "Plan not found.");

        var now = _timeProvider.GetUtcNow();
        var period = BillingPeriod.For(now, tenant.TimeZone);
        var usage = await _usageRepository.GetAsync(tenant.Id, period, cancellationToken)
                    ?? TenantUsage.Start(tenant.Id, period);

        if (sourceEventId is not null && await _usageRepository.IsRecordedAsync(sourceEventId, cancellationToken))
            return usage.QuotaStatus;

        var result = usage.Record(eventsConsumed, alertsTriggered, apiRequests, channelUsage, plan, now.UtcDateTime);
        try
        {
            // The usage and its quota event commit together (transactional outbox, ADR-0014).
            return await _unitOfWork.ExecuteAsync(async ct =>
            {
                await _usageRepository.SaveAsync(usage, sourceEventId, ct);
                await PublishQuotaEventAsync(tenant, usage, result, eventsConsumed, alertsTriggered, apiRequests,
                    channelUsage, sourceEventId, ct);
                return result.Status;
            }, cancellationToken);
        }
        catch (DuplicateUsageEventException)
        {
            // Another consumer recorded the same event first; its totals are the ones that count.
            return result.Status;
        }
    }

    /// <summary>Quota events are published once per period and level, when the status escalates.</summary>
    private async Task PublishQuotaEventAsync(Tenant tenant, TenantUsage usage, UsageRecordResult result,
        int eventsConsumed, int alertsTriggered, int apiRequests, int channelUsage, string? sourceEventId,
        CancellationToken cancellationToken)
    {
        if (result.Escalated)
        {
            var eventType = result.Status == TenantQuotaStatus.HardLimit
                ? "TenantQuotaHardLimitReached"
                : "TenantQuotaSoftLimitReached";
            await _eventPublisher.PublishAsync(eventType, new
            {
                tenant.Id,
                eventsConsumed,
                alertsTriggered,
                apiRequests,
                channelUsage,
                SourceEventId = sourceEventId,
                usage.Period,
                Usage = new { usage.EventsConsumed, usage.AlertsTriggered, usage.ApiRequests, usage.ChannelUsage },
                UsagePercentage = Math.Round(result.UsagePercentage, 2)
            }, cancellationToken);
        }
    }

    public Task<Tenant?> GetTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => _tenantRepository.GetByIdAsync(tenantId, cancellationToken);

    /// <summary>
    /// Consumption of each resource in the tenant's current billing period against its plan, or null when the tenant
    /// does not exist. A period with no usage yet is within limit. ingestion refuses new collections while
    /// <see cref="TenantQuota.Events"/> is at the hard limit.
    /// </summary>
    public async Task<TenantQuota?> GetQuotaAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
        if (tenant is null) return null;

        var plan = await _planRepository.GetByIdAsync(tenant.PlanId, cancellationToken)
            ?? throw new TenantsBillingException(TenantsBillingErrorKind.Unprocessable, TenantsBillingErrorCodes.PlanNotFound,
                "Plan not found.");

        var period = BillingPeriod.For(_timeProvider.GetUtcNow(), tenant.TimeZone);
        var usage = await _usageRepository.GetAsync(tenant.Id, period, cancellationToken)
                    ?? TenantUsage.Start(tenant.Id, period);
        return usage.QuotaOf(plan);
    }

    public Task<PagedList<Tenant>> ListTenantsAsync(IReadOnlyCollection<Guid>? tenantIds, TenantStatus? status, int page,
        int pageSize, CancellationToken cancellationToken = default)
        => _tenantRepository.ListAsync(tenantIds, status, page, pageSize, cancellationToken);

    /// <summary>
    /// Suspends, activates or cancels a tenant (see <see cref="Tenant.CanChangeStatusTo"/>) and publishes
    /// <c>TenantSuspended</c>, <c>TenantReactivated</c> or <c>TenantCanceled</c>, plus the <c>TenantUpdated</c> audit
    /// event with the acting identity and the status before and after. Asking for the current status
    /// changes nothing and publishes nothing, so a retried request is harmless. A status changed by someone else
    /// between the read and the write is a conflict, never overwritten.
    /// </summary>
    public async Task<Tenant> ChangeStatusAsync(Guid tenantId, TenantStatus target,
        CancellationToken cancellationToken = default)
    {
        var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken)
            ?? throw new TenantsBillingException(TenantsBillingErrorKind.NotFound, TenantsBillingErrorCodes.TenantNotFound,
                "Tenant not found.");

        if (!tenant.CanChangeStatusTo(target))
            throw new TenantsBillingException(TenantsBillingErrorKind.Conflict,
                TenantsBillingErrorCodes.TenantStatusTransitionNotAllowed,
                $"A {tenant.Status} tenant cannot become {target}.");

        var current = tenant.Status;
        if (!tenant.ChangeStatus(target)) return tenant;

        var eventType = target switch
        {
            TenantStatus.Suspended => "TenantSuspended",
            TenantStatus.Canceled => "TenantCanceled",
            _ => "TenantReactivated"
        };

        // The status and its messages commit together; a conflict rolls both back (ADR-0014).
        return await _unitOfWork.ExecuteAsync(async ct =>
        {
            if (!await _tenantRepository.UpdateStatusAsync(tenant, current, ct))
                throw new TenantsBillingException(TenantsBillingErrorKind.Conflict,
                    TenantsBillingErrorCodes.TenantStatusConflict,
                    "The tenant's status was changed by another request. Read it again and retry.");

            await _eventPublisher.PublishAsync(eventType, new { tenant.Id, tenant.Name, tenant.Status }, ct);
            await _auditPublisher.PublishAsync(
                TenantAuditEvents.TenantStatusChanged(tenant, current, _currentActor.Get()), ct);
            return tenant;
        }, cancellationToken);
    }
}
