using ChannelsService.Application.DTOs;
using ChannelsService.Application.Interfaces;
using ChannelsService.Application.Services;
using ChannelsService.Domain.Entities;
using Xunit;

namespace ChannelsService.UnitTests;

/// <summary>
/// Tenant scoping of the delivery-attempt query. The HTTP tenant checks of the v1 routes are covered by
/// <c>ChannelsAuthorizationTests</c> in the integration tests.
/// </summary>
public sealed class TenantAuthorizationTests
{
    [Fact]
    public async Task DeliveryAttemptQuery_ReturnsOnlyAttemptsOfScopedTenants()
    {
        var repository = new StubDeliveryRepository(
            new DeliveryAttempt { EventId = "evt-1", TenantId = "tenant-a" },
            new DeliveryAttempt { EventId = "evt-1", TenantId = "tenant-b" });
        var service = new DeliveryAttemptQueryService(repository);

        var tenantScoped = await service.GetByEventAsync("evt-1", TenantAccessScope.ForTenants(["tenant-a"]),
            CancellationToken.None);
        var platform = await service.GetByEventAsync("evt-1", TenantAccessScope.Platform, CancellationToken.None);

        Assert.Equal("tenant-a", Assert.Single(tenantScoped).TenantId);
        Assert.Equal(2, platform.Count);
    }

    private sealed class StubDeliveryRepository(params DeliveryAttempt[] attempts) : IDeliveryRepository
    {
        public Task AddAsync(DeliveryAttempt attempt) => Task.CompletedTask;

        public Task<IReadOnlyList<DeliveryAttempt>> GetByEventAsync(string eventId) =>
            Task.FromResult<IReadOnlyList<DeliveryAttempt>>(attempts.Where(a => a.EventId == eventId).ToList());
    }
}
