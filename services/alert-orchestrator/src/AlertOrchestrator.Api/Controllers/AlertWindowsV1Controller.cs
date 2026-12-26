using AlertOrchestrator.Api.Contracts;
using AlertOrchestrator.Api.Security;
using AlertOrchestrator.Application.Commands;
using AlertOrchestrator.Application.DTOs;
using AlertOrchestrator.Application.Interfaces.Services;
using Microsoft.AspNetCore.Authorization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Http;
using Sentinel.Security.AspNetCore;

namespace AlertOrchestrator.Api.Controllers;

[ApiController]
[Route(BasePath)]
public class AlertWindowsV1Controller : ControllerBase
{
    public const string BasePath = "api/v1/alert-orchestrator/alert-windows";

    private readonly IAlertWindowQueryService _queryService;
    private readonly ISender _sender;
    private readonly TenantAccessEvaluator _tenantAccess;

    public AlertWindowsV1Controller(IAlertWindowQueryService queryService, TenantAccessEvaluator tenantAccess,
        ISender sender)
    {
        _queryService = queryService;
        _tenantAccess = tenantAccess;
        _sender = sender;
    }

    /// <summary>Returns an alert window of one of the caller's tenants.</summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = AlertOrchestratorPolicies.Read)]
    [ProducesResponseType<ResponseBaseDTO<AlertWindowDTO>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var window = await _queryService.GetByIdAsync(id, ReadScope(), cancellationToken);

        return window is null ? NotFoundProblem() : Ok(Envelope(window));
    }

    /// <summary>
    /// Lists alert windows filtered by region and/or status (at least one is required), newest first and then by
    /// id. Only windows of the caller's tenants are returned.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = AlertOrchestratorPolicies.Read)]
    [ProducesResponseType<ResponseBaseDTO<PagedResultDTO<AlertWindowDTO>>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public async Task<IActionResult> Search(
        [FromQuery] string? region,
        [FromQuery] string? status,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        if (!Pagination.TryResolve(page, pageSize, out var resolvedPage, out var resolvedPageSize, out var errors))
            return new ProblemResult(ApiProblems.Create(HttpContext, StatusCodes.Status400BadRequest,
                ApiProblems.ValidationError, "One or more fields are invalid.", errors));

        var result = await _queryService.SearchAsync(region, status, ReadScope(), resolvedPage, resolvedPageSize,
            cancellationToken);
        return Ok(Envelope(result));
    }

    /// <summary>
    /// Confirms that a triggered alert of one of the caller's tenants was received, which stops its escalation.
    /// Confirming again returns the window with the first confirmation unchanged.
    /// </summary>
    [HttpPost("{id:guid}/confirmations")]
    [Authorize(Policy = AlertOrchestratorPolicies.Write)]
    [ProducesResponseType<ResponseBaseDTO<AlertWindowDTO>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken cancellationToken)
    {
        var scope = AccessScope();
        var confirmedBy = User.FindFirst(SentinelClaims.Subject)?.Value ?? "unknown";
        var outcome = await _sender.Send(new ConfirmAlertReceiptCommand(id, confirmedBy, scope), cancellationToken);

        switch (outcome)
        {
            case ConfirmAlertReceiptOutcomeEnum.NotFound:
                return NotFoundProblem();
            case ConfirmAlertReceiptOutcomeEnum.NotTriggered:
                return new ProblemResult(ApiProblems.Create(HttpContext, StatusCodes.Status409Conflict,
                    "ALERT_WINDOW_NOT_TRIGGERED", "Only a triggered alert window can be confirmed."));
        }

        var window = await _queryService.GetByIdAsync(id, scope, cancellationToken);
        return window is null ? NotFoundProblem() : Ok(Envelope(window));
    }

    private ProblemResult NotFoundProblem() =>
        new(ApiProblems.Create(HttpContext, StatusCodes.Status404NotFound, "ALERT_WINDOW_NOT_FOUND",
            "Alert window not found."));

    // The scope of a write: Platform.Read never widens it (ADR-0022).
    private AlertWindowAccessScope AccessScope() =>
        _tenantAccess.IsServicePrincipal(User)
            ? AlertWindowAccessScope.Platform
            : AlertWindowAccessScope.ForTenants(_tenantAccess.TenantIds(User));

    // The scope of a read: a service or a user with Platform.Read sees every window, those without a tenant included.
    private AlertWindowAccessScope ReadScope() =>
        _tenantAccess.ReadsAllTenants(User)
            ? AlertWindowAccessScope.Platform
            : AlertWindowAccessScope.ForTenants(_tenantAccess.TenantIds(User));

    private static ResponseBaseDTO<T> Envelope<T>(T data) =>
        new() { StatusCode = StatusCodes.Status200OK, Success = true, Data = data };
}
