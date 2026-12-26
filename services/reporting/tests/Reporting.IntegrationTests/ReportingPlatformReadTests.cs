using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Reporting.IntegrationTests.Support;

namespace Reporting.IntegrationTests;

/// <summary><c>Platform.Read</c> reads the reports of any tenant and writes no event (ADR-0022).</summary>
public class ReportingPlatformReadTests : IClassFixture<ReportingApiFactory>
{
    private const string BasePath = "/api/v1/reporting";
    private const string PlatformRead = "Platform.Read";

    private readonly ReportingApiFactory _factory;

    public ReportingPlatformReadTests(ReportingApiFactory factory)
    {
        _factory = factory;
    }

    private static object Event(string tenant) => new
    {
        eventId = $"evt-{Guid.NewGuid():N}",
        eventType = "AlertTriggered",
        tenantId = tenant,
        region = "north",
        severity = "High",
        channel = "sms",
        riskScore = 0.8,
        status = "Success"
    };

    [Theory]
    [InlineData("summary")]
    [InlineData("analytics")]
    [InlineData("exports")]
    [InlineData("processing-status")]
    public async Task Reads_WithPlatformRead_ReachAnyTenant(string route)
    {
        var tenant = $"tenant-{Guid.NewGuid():N}";

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead], ["tenant-other"]))
            .GetAsync($"{BasePath}/tenants/{tenant}/{route}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task PostEvent_WithOnlyPlatformRead_Returns403()
    {
        var tenant = $"tenant-{Guid.NewGuid():N}";

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead]))
            .PostAsJsonAsync($"{BasePath}/events", Event(tenant));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PostEvent_WithPlatformReadAndWrite_IsDeniedOnAnotherTenant()
    {
        var tenant = $"tenant-{Guid.NewGuid():N}";

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead, "Reporting.Write"], ["tenant-other"]))
            .PostAsJsonAsync($"{BasePath}/events", Event(tenant));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("TENANT_ACCESS_DENIED", body.GetProperty("code").GetString());
    }
}
