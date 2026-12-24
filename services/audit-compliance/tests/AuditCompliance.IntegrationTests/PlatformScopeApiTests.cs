using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AuditCompliance.Application.Exports;
using AuditCompliance.Domain.Aggregates;
using AuditCompliance.Domain.Catalog;
using AuditCompliance.Domain.Enums;
using AuditCompliance.Domain.ValueObjects;
using AuditCompliance.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using static AuditCompliance.IntegrationTests.AuditRecordsApiTests;

namespace AuditCompliance.IntegrationTests;

/// <summary>
/// <c>X-Tenant-Id: platform</c> (ADR-0019): records of actions that belong to no tenant, readable and exportable only
/// by <c>Audit.Admin</c>, and never visible in a tenant's scope.
/// </summary>
public class PlatformScopeApiTests : IClassFixture<AuditComplianceApiFactory>
{
    private const string RecordsPath = "/api/v1/audit-compliance/records";
    private const string ExportsPath = "/api/v1/audit-compliance/exports";
    private static readonly DateTimeOffset BaseTime = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly AuditComplianceApiFactory _factory;

    public PlatformScopeApiTests(AuditComplianceApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Search_InPlatformScopeAsAdmin_ReturnsOnlyRecordsWithoutTenant()
    {
        var source = UniqueSource();
        var tenantId = Guid.NewGuid();
        await _factory.SeedAsync(PlatformRecord(source, BaseTime));
        await _factory.SeedAsync(PlatformRecord(source, BaseTime.AddMinutes(1)));
        await _factory.SeedAsync(TenantRecord(source, tenantId, BaseTime));

        var response = await PlatformClient(["Audit.Admin"]).GetAsync(SearchUrl(source));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await ReadJsonAsync(response)).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.All(items, item => Assert.False(item.TryGetProperty("tenantId", out var tenant) &&
                                               tenant.ValueKind != System.Text.Json.JsonValueKind.Null));
    }

    [Fact]
    public async Task Search_InPlatformScopeWithReadRoleOnly_Returns403()
    {
        var response = await PlatformClient(["Audit.Read"]).GetAsync(SearchUrl(UniqueSource()));

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "PLATFORM_ACCESS_DENIED");
    }

    [Fact]
    public async Task Export_InPlatformScopeWithExportRoleOnly_Returns403()
    {
        var response = await PlatformClient(["Audit.Export"]).PostAsJsonAsync(ExportsPath,
            new { format = "csv", from = "2026-05-01T00:00:00Z", to = "2026-05-02T00:00:00Z" });

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "PLATFORM_ACCESS_DENIED");
    }

    [Fact]
    public async Task TenantScope_NeverReturnsPlatformRecords()
    {
        var source = UniqueSource();
        var tenantId = Guid.NewGuid();
        var platformRecord = await _factory.SeedAsync(PlatformRecord(source, BaseTime));
        var client = _factory.CreateClient()
            .Authorize(TestTokens.Create("admin-1", ["Audit.Admin"], [tenantId]), tenantId);

        var search = await client.GetAsync(SearchUrl(source));
        var detail = await client.GetAsync($"{RecordsPath}/{platformRecord.Id}");

        Assert.Empty((await ReadJsonAsync(search)).GetProperty("data").GetProperty("items").EnumerateArray());
        await AssertProblemAsync(detail, HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
    }

    [Fact]
    public async Task GetById_InPlatformScope_ReturnsThePlatformRecordButNotATenantOne()
    {
        var source = UniqueSource();
        var platformRecord = await _factory.SeedAsync(PlatformRecord(source, BaseTime));
        var tenantRecord = await _factory.SeedAsync(TenantRecord(source, Guid.NewGuid(), BaseTime));
        var client = PlatformClient(["Audit.Admin"]);

        var found = await client.GetAsync($"{RecordsPath}/{platformRecord.Id}");
        var hidden = await client.GetAsync($"{RecordsPath}/{tenantRecord.Id}");

        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
    }

    [Fact]
    public async Task Export_InPlatformScope_ContainsOnlyPlatformRecordsAndIsHiddenFromTenants()
    {
        var source = UniqueSource();
        var tenantId = Guid.NewGuid();
        await _factory.SeedAsync(PlatformRecord(source, BaseTime));
        await _factory.SeedAsync(TenantRecord(source, tenantId, BaseTime));
        var client = PlatformClient(["Audit.Admin"]);

        var response = await client.PostAsJsonAsync(ExportsPath, new
        {
            format = "csv",
            from = "2026-05-01T00:00:00Z",
            to = "2026-05-02T00:00:00Z",
            sourceService = source
        });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var exportId = (await ReadJsonAsync(response)).GetProperty("data").GetProperty("id").GetGuid();
        await ProcessPendingExportsAsync();

        var download = await client.GetAsync($"{ExportsPath}/{exportId}/download");
        var lines = (await download.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.DoesNotContain(tenantId.ToString(), lines[1]);

        var tenantClient = _factory.CreateClient()
            .Authorize(TestTokens.Create("admin-1", ["Audit.Admin"], [tenantId]), tenantId);
        await AssertProblemAsync(await tenantClient.GetAsync($"{ExportsPath}/{exportId}"),
            HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
    }

    private HttpClient PlatformClient(string[] roles)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TestTokens.Create("platform-admin", roles, []));
        client.DefaultRequestHeaders.Add("X-Tenant-Id", "platform");
        return client;
    }

    private async Task ProcessPendingExportsAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<ProcessAuditExportsHandler>();
        while (await handler.ProcessNextAsync(CancellationToken.None))
        {
        }
    }

    private static string UniqueSource() => "risk-catalog-" + Guid.NewGuid().ToString("N")[..8];

    private static string SearchUrl(string source) =>
        $"{RecordsPath}?from=2026-05-01T00:00:00Z&to=2026-05-02T00:00:00Z&sourceService={source}";

    private static AuditRecord PlatformRecord(string source, DateTimeOffset occurredAt) =>
        Record(source, null, occurredAt);

    private static AuditRecord TenantRecord(string source, Guid tenantId, DateTimeOffset occurredAt) =>
        Record(source, tenantId, occurredAt);

    private static AuditRecord Record(string source, Guid? tenantId, DateTimeOffset occurredAt) => AuditRecord.Create(
        Guid.NewGuid().ToString(),
        AuditEventCatalog.RiskCatalogChanged,
        1,
        source,
        occurredAt,
        occurredAt.AddSeconds(5),
        tenantId,
        "event-type.create",
        Actor.Create(ActorTypeEnum.User, "catalog-admin"),
        "corr-" + Guid.NewGuid().ToString("N")[..8],
        resource: ResourceReference.Create("EventType", Guid.NewGuid().ToString()),
        metadata: AuditPayload.FromJson("""{"code":"FLOOD"}"""));
}
