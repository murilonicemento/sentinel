using Geospatial.Domain.Events;
using Geospatial.Domain.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Sentinel.Security.Testing;

namespace Geospatial.IntegrationTests.Support;

public sealed class GeospatialApiFactory : WebApplicationFactory<Program>
{
    /// <summary>The repository the API uses; records the tenant scope of each search.</summary>
    public InMemoryGeospatialEventRepository Events { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in TestIdentityProvider.Settings) builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services.UseTestIdentityProvider();
            services.RemoveAll<IHostedService>();
            services.RemoveAll<IGeospatialEventRepository>();
            services.AddSingleton<IGeospatialEventRepository>(Events);
        });
    }
}

public sealed class InMemoryGeospatialEventRepository : IGeospatialEventRepository
{
    private readonly List<IReadOnlyCollection<Guid>?> _scopes = [];

    /// <summary>Tenant scope of the last search: null means every event (service principals).</summary>
    public IReadOnlyCollection<Guid>? LastTenantScope
    {
        get
        {
            lock (_scopes) return _scopes.Count > 0 ? _scopes[^1] : throw new InvalidOperationException("No search.");
        }
    }

    public int Searches
    {
        get
        {
            lock (_scopes) return _scopes.Count;
        }
    }

    public Task IndexAsync(GeospatialOperationEvent evt, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<GeospatialEventPage> SearchByPointAsync(double lat, double lon, double radiusMeters,
        IReadOnlyCollection<Guid>? tenantIds, int skip, int take, CancellationToken cancellationToken = default) =>
        Task.FromResult(Page(tenantIds, skip, take));

    public Task<GeospatialEventPage> SearchByPolygonAsync(IReadOnlyList<(double Lat, double Lon)> polygon,
        IReadOnlyCollection<Guid>? tenantIds, int skip, int take, CancellationToken cancellationToken = default) =>
        Task.FromResult(Page(tenantIds, skip, take));

    // 25 events, newest first, so paging can be checked end to end.
    private GeospatialEventPage Page(IReadOnlyCollection<Guid>? tenantIds, int skip, int take)
    {
        lock (_scopes) _scopes.Add(tenantIds);
        var all = Enumerable.Range(0, 25)
            .Select(i => new GeospatialOperationEvent
            {
                CollectionId = Guid.NewGuid(),
                OperationType = "distance",
                Timestamp = DateTimeOffset.UnixEpoch.AddMinutes(25 - i)
            })
            .ToList();
        return new GeospatialEventPage(all.Skip(skip).Take(take).ToList(), all.Count);
    }
}
