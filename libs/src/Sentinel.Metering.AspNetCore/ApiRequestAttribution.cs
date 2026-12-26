using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Sentinel.Security.AspNetCore;

namespace Sentinel.Metering;

/// <summary>
/// Which tenant an API request is charged to (ADR-0016). The tenant checks mark each tenant they authorize for a user
/// token; a request that authorized two different tenants is not charged. A request that marked none is charged to the
/// identity's only tenant, if it has exactly one: whatever it read or wrote belongs to that tenant. Service tokens carry
/// no tenant and are never charged, and neither are requests of a user with <c>Platform.Read</c>, whatever tenants it read
/// (ADR-0022).
/// </summary>
public static class ApiRequestAttribution
{
    private const string ItemKey = "Sentinel.ApiRequestTenant";
    private static readonly object Ambiguous = new();

    public static void Mark(HttpContext? httpContext, Guid tenantId)
    {
        if (httpContext is null || tenantId == Guid.Empty) return;
        if (!httpContext.Items.TryGetValue(ItemKey, out var current))
            httpContext.Items[ItemKey] = tenantId;
        else if (current is Guid marked && marked != tenantId)
            httpContext.Items[ItemKey] = Ambiguous;
    }

    public static Guid? Resolve(HttpContext httpContext)
    {
        if (httpContext.User.HasPlatformRead()) return null;

        if (httpContext.Items.TryGetValue(ItemKey, out var marked))
            return marked as Guid?;

        var tenants = httpContext.User.FindAll("tenant_id")
            .Select(claim => Guid.TryParse(claim.Value, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Take(2)
            .ToList();
        return tenants.Count == 1 ? tenants[0] : null;
    }
}
