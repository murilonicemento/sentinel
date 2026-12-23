using Geospatial.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.OpenApi.Testing;
using Xunit;

namespace Geospatial.IntegrationTests.OpenApi;

/// <summary>
/// The OpenAPI document follows api-design.md (success status and examples on every v1 operation, old routes
/// deprecated) and matches docs/openapi/geospatial.v1.json; an incompatible change fails here.
/// Regenerate the file with SENTINEL_UPDATE_OPENAPI=1 after an approved contract change.
/// </summary>
// Shares the collection's host: the API's bootstrap Serilog logger can be frozen only once per process.
[Collection(GeospatialApiCollection.Name)]
public sealed class OpenApiContractTests(GeospatialApiFactory factory)
{
    [Fact]
    public async Task TheDocument_FollowsTheRulesAndMatchesTheVersionedContract()
    {
        var json = await OpenApiDocuments.GenerateAsync(factory.Services.GetRequiredService<IServiceScopeFactory>());

        OpenApiContract.Verify(json, "geospatial");
    }
}
