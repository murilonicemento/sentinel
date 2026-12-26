using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Sentinel.Auditing;

/// <summary>
/// The actor of an audited action: the <c>sub</c> of the validated token, as <c>Service</c> for a trusted service's
/// token and <c>User</c> otherwise. Outside a request, or without a subject, the actor is the service itself. The
/// actor never comes from the request body (ADR-0011).
/// </summary>
public sealed class HttpCurrentActor(
    IHttpContextAccessor httpContextAccessor,
    string serviceName,
    Func<ClaimsPrincipal, bool> isServicePrincipal) : ICurrentActor
{
    public const string SubjectClaim = "sub";

    public AuditActor Get()
    {
        var user = httpContextAccessor.HttpContext?.User;
        var subject = user?.FindFirst(SubjectClaim)?.Value ?? user?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (user?.Identity?.IsAuthenticated != true || string.IsNullOrWhiteSpace(subject))
            return AuditActor.System(serviceName);

        return new AuditActor(isServicePrincipal(user) ? AuditActor.ServiceType : AuditActor.UserType, subject);
    }
}

public static class HttpCurrentActorExtensions
{
    /// <summary>
    /// Registers <see cref="ICurrentActor"/> from the request's validated identity.
    /// <paramref name="isServicePrincipal"/> is the service's own rule (its <c>TenantAccessEvaluator</c>), resolved
    /// from the request's services.
    /// </summary>
    public static IServiceCollection AddHttpCurrentActor(this IServiceCollection services, string serviceName,
        Func<IServiceProvider, ClaimsPrincipal, bool> isServicePrincipal)
    {
        services.AddHttpContextAccessor();
        services.TryAddScoped<ICurrentActor>(provider => new HttpCurrentActor(
            provider.GetRequiredService<IHttpContextAccessor>(), serviceName,
            user => isServicePrincipal(provider, user)));
        return services;
    }
}
