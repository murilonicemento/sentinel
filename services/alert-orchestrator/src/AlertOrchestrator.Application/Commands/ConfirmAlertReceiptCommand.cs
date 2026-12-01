using AlertOrchestrator.Application.DTOs;
using MediatR;

namespace AlertOrchestrator.Application.Commands;

/// <summary>
/// Confirms that a triggered alert was received. <paramref name="Scope"/> limits the windows the caller may confirm;
/// a window outside it is reported as not found so its existence is not disclosed.
/// </summary>
public sealed record ConfirmAlertReceiptCommand(
    Guid AlertWindowId,
    string ConfirmedBy,
    AlertWindowAccessScope Scope
) : IRequest<ConfirmAlertReceiptOutcomeEnum>;
