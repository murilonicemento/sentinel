using Reporting.IntegrationTests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.OpenApi.Testing;
using Xunit;

namespace Reporting.IntegrationTests.OpenApi;

/// <summary>
/// The OpenAPI document follows api-design.md (success status and examples on every v1 operation, old routes
/// deprecated) and matches docs/openapi/reporting.v1.json; an incompatible change fails here.
/// Regenerate the file with SENTINEL_UPDATE_OPENAPI=1 after an approved contract change.
/// </summary>
public sealed class OpenApiContractTests(ReportingApiFactory factory) : IClassFixture<ReportingApiFactory>
{
    [Fact]
    public async Task TheDocument_FollowsTheRulesAndMatchesTheVersionedContract()
    {
        // The factory runs in Development, which validates scopes, and the .NET 9 document provider resolves
        // IOptionsSnapshot from the root provider; the document itself does not depend on that check.
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.UseDefaultServiceProvider(options => options.ValidateScopes = false));
        var json = await OpenApiDocuments.GenerateAsync(host.Services.GetRequiredService<IServiceScopeFactory>());

        OpenApiContract.Verify(json, "reporting");
    }
}
