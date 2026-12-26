using System.Security.Claims;
using Sentinel.Security.AspNetCore;

namespace RiskCatalog.Api.Security;

public static class PublisherTenantResolver
{
    public static bool TryGetTenantId(ClaimsPrincipal user, out Guid tenantId)
    {
        foreach (var claim in user.FindAll(SentinelClaims.TenantId))
        {
            if (Guid.TryParse(claim.Value, out tenantId) && tenantId != Guid.Empty)
                return true;
        }

        tenantId = Guid.Empty;
        return false;
    }
}
