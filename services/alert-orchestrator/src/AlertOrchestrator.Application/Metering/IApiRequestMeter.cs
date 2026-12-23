namespace AlertOrchestrator.Application.Metering;

/// <summary>Counts API requests per tenant for the plan's <c>ApiRequests</c> quota (ADR-0016).</summary>
public interface IApiRequestMeter
{
    void Count(Guid tenantId);
}
