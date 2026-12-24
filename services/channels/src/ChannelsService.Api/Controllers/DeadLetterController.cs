using ChannelsService.Api.Security;
using ChannelsService.Application.Services;
using ChannelsService.Domain.Entities;
using ChannelsService.Domain.Events;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sentinel.Http;

namespace ChannelsService.Api.Controllers;

[ApiController]
[DeprecatedRoute("/" + ChannelsV1Controller.BasePath + "/dead-letters/reprocess")]
[Route("api/dlq")]
public class DeadLetterController : ControllerBase
{
    private readonly DeadLetterReprocessor _reprocessor;
    private readonly TenantAccessEvaluator _tenantAccess;

    public DeadLetterController(DeadLetterReprocessor reprocessor, TenantAccessEvaluator tenantAccess)
    {
        _reprocessor = reprocessor;
        _tenantAccess = tenantAccess;
    }

    [HttpPost("reprocess")]
    [Authorize(Policy = ChannelsServicePolicies.Write)]
    public async Task<IActionResult> Reprocess(NotificationEvent notification, CancellationToken cancellationToken)
    {
        if (!_tenantAccess.CanAccessTenant(User, notification.TenantId)) return Forbid();

        await _reprocessor.ReprocessAsync(notification, cancellationToken);
        return Ok(new { success = true, eventId = notification.EventId });
    }
}
