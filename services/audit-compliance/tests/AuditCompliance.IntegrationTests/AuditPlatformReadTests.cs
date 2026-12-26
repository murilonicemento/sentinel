using System.Net;
using System.Net.Http.Json;
using AuditCompliance.IntegrationTests.Support;
using static AuditCompliance.IntegrationTests.AuditRecordsApiTests;

namespace AuditCompliance.IntegrationTests;

/// <summary>
/// <c>Platform.Read</c> reads the records of any tenant and of the platform scope; the exports, behind the same
/// tenant context, stay limited to the token's tenants and to <c>Audit.Admin</c> (ADR-0022).
/// </summary>
public class AuditPlatformReadTests : IClassFixture<AuditComplianceApiFactory>
{
    private const string PlatformRead = "Platform.Read";
    private const string RecordsPath = "/api/v1/audit-compliance/records";
    private const string ExportsPath = "/api/v1/audit-compliance/exports";
    private static readonly DateTimeOffset BaseTime = new(2026, 2, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly AuditComplianceApiFactory _factory;

    public AuditPlatformReadTests(AuditComplianceApiFactory factory)
    {
        _factory = factory;
    }

    private HttpClient Client(string[] roles, Guid[] tenants, string tenantHeader)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestTokens.Create("platform-reader", roles, tenants));
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantHeader);
        return client;
    }

    private static string SearchUrl() => $"{RecordsPath}?from=2026-02-01T00:00:00Z&to=2026-02-02T00:00:00Z";

    private static object ExportBody() => new { format = "csv", from = "2026-02-01T00:00:00Z", to = "2026-02-02T00:00:00Z" };

    [Fact]
    public async Task Records_WithPlatformRead_ReadsATenantOutsideTheToken()
    {
        var tenantId = Guid.NewGuid();
        var record = await _factory.SeedAsync(NewRecord(tenantId, BaseTime));
        var client = Client([PlatformRead], [], tenantId.ToString());

        var search = await client.GetAsync(SearchUrl());
        var detail = await client.GetAsync($"{RecordsPath}/{record.Id}");

        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        var items = (await ReadJsonAsync(search)).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(record.Id, Assert.Single(items).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
    }

    [Fact]
    public async Task Records_WithPlatformRead_ReadsThePlatformScope()
    {
        var response = await Client([PlatformRead], [], "platform").GetAsync(SearchUrl());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Export_WithPlatformReadAndExport_IsDeniedOnATenantOutsideTheToken()
    {
        var response = await Client([PlatformRead, "Audit.Export"], [Guid.NewGuid()], Guid.NewGuid().ToString())
            .PostAsJsonAsync(ExportsPath, ExportBody());

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "TENANT_ACCESS_DENIED");
    }

    [Fact]
    public async Task Export_WithPlatformReadAndExport_IsDeniedOnThePlatformScope()
    {
        var response = await Client([PlatformRead, "Audit.Export"], [], "platform")
            .PostAsJsonAsync(ExportsPath, ExportBody());

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "PLATFORM_ACCESS_DENIED");
    }

    [Fact]
    public async Task Export_WithOnlyPlatformRead_Returns403()
    {
        var tenantId = Guid.NewGuid();

        var response = await Client([PlatformRead], [tenantId], tenantId.ToString())
            .PostAsJsonAsync(ExportsPath, ExportBody());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
