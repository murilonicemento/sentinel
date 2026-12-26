using Sentinel.Auditing;
using TenantsBilling.Application.Auditing;
using TenantsBilling.Application.Persistence;
using TenantsBilling.Domain.Aggregates;
using TenantsBilling.Domain.Events;
using TenantsBilling.Domain.Repositories;

namespace TenantsBilling.Application.Services;

public sealed record CreatePlanCommand(
    string Name,
    int MaxEventsPerMonth,
    int MaxAlertsPerMonth,
    int MaxApiRequestsPerMonth,
    int MaxChannelsPerMonth,
    int SoftLimitPercentage = 80,
    int HardLimitPercentage = 100);

public sealed class PlanManagementService
{
    private readonly IPlanRepository _planRepository;
    private readonly ITenantEventPublisher _eventPublisher;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditEventPublisher _auditPublisher;
    private readonly ICurrentActor _currentActor;
    private readonly TimeProvider _timeProvider;

    public PlanManagementService(IPlanRepository planRepository, ITenantEventPublisher eventPublisher,
        IUnitOfWork unitOfWork, IAuditEventPublisher auditPublisher, ICurrentActor currentActor,
        TimeProvider? timeProvider = null)
    {
        _unitOfWork = unitOfWork;
        _planRepository = planRepository;
        _eventPublisher = eventPublisher;
        _auditPublisher = auditPublisher;
        _currentActor = currentActor;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<PagedList<Plan>> ListPlansAsync(int page, int pageSize, CancellationToken cancellationToken = default)
        => _planRepository.ListAsync(page, pageSize, cancellationToken);

    public async Task<Plan> CreatePlanAsync(CreatePlanCommand command, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command.Name))
            throw new ArgumentException("Plan name is required.", nameof(command));

        var plan = new Plan(
            Guid.NewGuid(),
            command.Name,
            command.MaxEventsPerMonth,
            command.MaxAlertsPerMonth,
            command.MaxApiRequestsPerMonth,
            command.MaxChannelsPerMonth,
            command.SoftLimitPercentage,
            command.HardLimitPercentage);

        var createdAt = _timeProvider.GetUtcNow();
        // The plan, its messages and its audit event commit together (transactional outbox, ADR-0014, ADR-0019).
        return await _unitOfWork.ExecuteAsync(async ct =>
        {
            await _planRepository.AddAsync(plan, ct);
            await _auditPublisher.PublishAsync(TenantAuditEvents.PlanCreated(plan, createdAt, _currentActor.Get()), ct);
            await _eventPublisher.PublishAsync("PlanCreated", new { plan.Id, plan.Name, plan.MaxEventsPerMonth }, ct);
            await _eventPublisher.PublishAsync("PlanPolicyUpdated",
                new { plan.Id, plan.SoftLimitPercentage, plan.HardLimitPercentage }, ct);
            return plan;
        }, cancellationToken);
    }
}
