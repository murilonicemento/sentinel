using Ingestion.IntegrationTests.V1;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.OpenApi.Testing;
using Xunit;

namespace Ingestion.IntegrationTests.OpenApi;

/// <summary>
/// The OpenAPI document follows api-design.md (success status and examples on every v1 operation, old routes
/// deprecated) and matches docs/openapi/ingestion.v1.json; an incompatible change fails here.
/// Regenerate the file with SENTINEL_UPDATE_OPENAPI=1 after an approved contract change.
/// </summary>
public sealed class OpenApiContractTests(IngestionV1ApiFactory factory) : IClassFixture<IngestionV1ApiFactory>
{
    [Fact]
    public async Task TheDocument_FollowsTheRulesAndMatchesTheVersionedContract()
    {
        var json = await OpenApiDocuments.GenerateAsync(factory.Services.GetRequiredService<IServiceScopeFactory>());

        OpenApiContract.Verify(json, "ingestion");
    }
}
