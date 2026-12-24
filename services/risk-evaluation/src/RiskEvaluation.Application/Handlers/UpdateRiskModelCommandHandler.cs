using MediatR;
using Microsoft.Extensions.Logging;
using RiskEvaluation.Application.Commands;
using RiskEvaluation.Application.DTOs;
using RiskEvaluation.Domain.Entities;
using RiskEvaluation.Domain.Repositories;
using Sentinel.Auditing;

namespace RiskEvaluation.Application.Handlers;

public class UpdateRiskModelCommandHandler : IRequestHandler<UpdateRiskModelCommand, UpdateRiskModelResponse>
{
    private readonly IRiskModelRepository _riskModelRepository;
    private readonly ILogger<UpdateRiskModelCommandHandler> _logger;
    private readonly IAuditEventPublisher _auditPublisher;
    private readonly ICurrentActor _currentActor;
    private readonly TimeProvider _timeProvider;

    public const string AuditSource = "risk-evaluation";

    public UpdateRiskModelCommandHandler(
        IRiskModelRepository riskModelRepository,
        ILogger<UpdateRiskModelCommandHandler> logger,
        IAuditEventPublisher auditPublisher,
        ICurrentActor currentActor,
        TimeProvider? timeProvider = null)
    {
        _riskModelRepository = riskModelRepository;
        _logger = logger;
        _auditPublisher = auditPublisher;
        _currentActor = currentActor;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<UpdateRiskModelResponse> Handle(UpdateRiskModelCommand request, CancellationToken cancellationToken)
    {
        if (request == null)
        {
            return new UpdateRiskModelResponse
            {
                Success = false,
                Version = string.Empty,
                Message = "Request cannot be null"
            };
        }

        if (string.IsNullOrWhiteSpace(request.Version))
        {
            return new UpdateRiskModelResponse
            {
                Success = false,
                Version = request.Version,
                Message = "Version is required"
            };
        }

        if (string.IsNullOrWhiteSpace(request.Formula))
        {
            return new UpdateRiskModelResponse
            {
                Success = false,
                Version = request.Version,
                Message = "Formula is required"
            };
        }

        try
        {
            var riskModel = new RiskModel(
                request.Version,
                request.Parameters,
                request.Formula);

            var previous = await _riskModelRepository.GetLatestAsync(cancellationToken);
            await _riskModelRepository.SaveAsync(riskModel, cancellationToken);

            // risk-evaluation has no outbox: the audit event follows the save, and a failure to publish fails the
            // request with the model already saved (ADR-0019).
            await _auditPublisher.PublishAsync(ModelUpdated(previous, riskModel), cancellationToken);

            _logger.LogInformation("Risk model updated to version {Version}", riskModel.Version);

            return new UpdateRiskModelResponse
            {
                Success = true,
                Version = riskModel.Version,
                Message = $"Risk model updated to version {riskModel.Version}"
            };
        }
        catch (ArgumentException ex)
        {
            _logger.LogError(ex, "Failed to update risk model. Version: {Version}", request.Version);

            return new UpdateRiskModelResponse
            {
                Success = false,
                Version = request.Version,
                Message = $"Failed to update risk model: {ex.Message}"
            };
        }
    }

    /// <summary>The model is the platform's, so the record has no tenant (ADR-0019).</summary>
    private AuditEventEnvelope ModelUpdated(RiskModel? previous, RiskModel current)
    {
        var occurredAt = _timeProvider.GetUtcNow();
        return AuditEventEnvelope.Create(
            $"risk-model-updated:{current.Version}:{AuditEventEnvelope.Ticks(occurredAt)}",
            "RiskModelUpdated",
            AuditSource,
            occurredAt,
            null,
            "risk-model.update",
            _currentActor.Get(),
            new AuditResource("RiskModel", current.Version),
            beforeState: previous is null ? null : Snapshot(previous),
            afterState: Snapshot(current));
    }

    private static object Snapshot(RiskModel model) => new { model.Version, model.Parameters, model.Formula };
}
