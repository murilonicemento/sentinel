using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Geospatial.IntegrationTests.Support;
using Xunit;

namespace Geospatial.IntegrationTests;

/// <summary>
/// The event searches return only the tenants the token is authorized for: a user token its <c>tenant_id</c> claims,
/// a service token or a user with <c>Platform.Read</c> every event (platform level, ADR-0020 and ADR-0022).
/// </summary>
[Collection(GeospatialApiCollection.Name)]
public sealed class GeospatialTenantScopeTests
{
    private const string Radius = "/api/v1/geospatial/events/search-by-radius";
    private const string Polygon = "/api/v1/geospatial/events/search-by-polygon";
    private static readonly Guid TenantA = Guid.Parse("8f14e45f-ceea-4672-9d2f-8c0f4f1c3a01");
    private static readonly Guid TenantB = Guid.Parse("8f14e45f-ceea-4672-9d2f-8c0f4f1c3a02");
    private readonly GeospatialApiFactory _factory;

    public GeospatialTenantScopeTests(GeospatialApiFactory factory) => _factory = factory;

    private static object RadiusBody(Guid? tenantId = null) =>
        new { center = new { latitude = -23.5, longitude = -46.6 }, radiusMeters = 1000, tenantId };

    private static object PolygonBody(Guid? tenantId = null) => new
    {
        polygon = new[]
        {
            new { latitude = -23.0, longitude = -46.0 }, new { latitude = -23.0, longitude = -47.0 },
            new { latitude = -24.0, longitude = -47.0 }
        },
        tenantId
    };

    private HttpClient Client(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static string User(params Guid[] tenants) => TestTokens.User(["Geospatial.Read"], tenants);

    [Fact]
    public async Task AUserWithoutATenant_SearchesEveryTenantInItsToken()
    {
        var response = await Client(User(TenantA, TenantB)).PostAsJsonAsync(Radius, RadiusBody());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new HashSet<Guid> { TenantA, TenantB }, _factory.Events.LastTenantScope!.ToHashSet());
    }

    [Fact]
    public async Task AUser_SearchesTheRequestedTenantWhenItsTokenHasIt()
    {
        var response = await Client(User(TenantA, TenantB)).PostAsJsonAsync(Polygon, PolygonBody(TenantB));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([TenantB], _factory.Events.LastTenantScope!);
    }

    [Theory]
    [InlineData(Radius)]
    [InlineData(Polygon)]
    public async Task AUser_IsDeniedAnotherTenant_WithoutSearching(string path)
    {
        var searches = _factory.Events.Searches;

        var response = await Client(User(TenantA))
            .PostAsJsonAsync(path, path == Radius ? RadiusBody(TenantB) : PolygonBody(TenantB));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("TENANT_ACCESS_DENIED", problem.GetProperty("code").GetString());
        Assert.Equal(searches, _factory.Events.Searches);
    }

    [Fact]
    public async Task AUserWithNoTenant_IsDenied()
    {
        var response = await Client(User()).PostAsJsonAsync(Radius, RadiusBody());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AServiceToken_SearchesEveryEvent_OrTheRequestedTenant()
    {
        var service = Client(TestTokens.Service(["Geospatial.Read"]));

        Assert.Equal(HttpStatusCode.OK, (await service.PostAsJsonAsync(Radius, RadiusBody())).StatusCode);
        Assert.Null(_factory.Events.LastTenantScope);

        Assert.Equal(HttpStatusCode.OK, (await service.PostAsJsonAsync(Radius, RadiusBody(TenantA))).StatusCode);
        Assert.Equal([TenantA], _factory.Events.LastTenantScope!);
    }

    [Theory]
    [InlineData(Radius)]
    [InlineData(Polygon)]
    public async Task APlatformReader_SearchesEveryEvent_OrTheRequestedTenant(string path)
    {
        var reader = Client(TestTokens.User(["Platform.Read"], []));

        var all = await reader.PostAsJsonAsync(path, path == Radius ? RadiusBody() : PolygonBody());
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Null(_factory.Events.LastTenantScope);

        var one = await reader.PostAsJsonAsync(path, path == Radius ? RadiusBody(TenantB) : PolygonBody(TenantB));
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.Equal([TenantB], _factory.Events.LastTenantScope!);
    }

    [Theory]
    [InlineData("contains-point")]
    [InlineData("within-radius")]
    [InlineData("intersects")]
    [InlineData("distance")]
    [InlineData("evaluate-batch")]
    public async Task APlatformReader_IsDeniedTheOperations_BecauseTheyIndex(string operation)
    {
        var response = await Client(TestTokens.User(["Platform.Read"], [TenantA]))
            .PostAsJsonAsync($"/api/v1/geospatial/operations/{operation}", new { });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
