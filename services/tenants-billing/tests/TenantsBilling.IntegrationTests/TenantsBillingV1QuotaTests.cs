using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using TenantsBilling.IntegrationTests.Support;

namespace TenantsBilling.IntegrationTests;

/// <summary><c>GET /api/v1/tenants-billing/tenants/{tenantId}/quota</c>, read by ingestion before each collection.</summary>
public class TenantsBillingV1QuotaTests : IClassFixture<TenantsBillingApiFactory>
{
    private const string BasePath = "/api/v1/tenants-billing";
    private const string AdminRole = "TenantsBilling.Admin";
    private const string ReadRole = "TenantsBilling.Read";
    private const string WriteRole = "TenantsBilling.Write";

    private readonly TenantsBillingApiFactory _factory;

    public TenantsBillingV1QuotaTests(TenantsBillingApiFactory factory)
    {
        _factory = factory;
    }

    private HttpClient ClientWith(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<Guid> CreateTenantAsync()
    {
        var admin = ClientWith(TestTokens.User([AdminRole]));
        var plan = await admin.PostAsJsonAsync($"{BasePath}/plans", new
        {
            name = $"plan-{Guid.NewGuid():N}",
            maxEventsPerMonth = 100,
            maxAlertsPerMonth = 10,
            maxApiRequestsPerMonth = 100,
            maxChannelsPerMonth = 5
        });
        var planId = (await plan.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetGuid();
        var tenant = await admin.PostAsJsonAsync($"{BasePath}/tenants",
            new { name = $"tenant-{Guid.NewGuid():N}", planId });
        Assert.Equal(HttpStatusCode.Created, tenant.StatusCode);
        return (await tenant.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Quota_ReportsEachResourceOfTheCurrentPeriod()
    {
        var tenantId = await CreateTenantAsync();
        var usage = await ClientWith(TestTokens.User([WriteRole], [tenantId])).PostAsJsonAsync(
            $"{BasePath}/tenants/{tenantId}/usage",
            new { eventsConsumed = 100, alertsTriggered = 8, apiRequests = 0, channelUsage = 0 });
        Assert.Equal(HttpStatusCode.OK, usage.StatusCode);

        var response = await ClientWith(TestTokens.Service([ReadRole])).GetAsync($"{BasePath}/tenants/{tenantId}/quota");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.Equal(tenantId, data.GetProperty("tenantId").GetGuid());
        Assert.Matches(@"^\d{4}-\d{2}$", data.GetProperty("period").GetString());
        Assert.Equal("HardLimit", data.GetProperty("status").GetString());
        var events = data.GetProperty("events");
        Assert.Equal(100, events.GetProperty("used").GetInt64());
        Assert.Equal(100, events.GetProperty("limit").GetInt32());
        Assert.Equal(100, events.GetProperty("percentage").GetDouble());
        Assert.Equal("HardLimit", events.GetProperty("status").GetString());
        Assert.Equal("SoftLimit", data.GetProperty("alerts").GetProperty("status").GetString());
        Assert.Equal("WithinLimit", data.GetProperty("apiRequests").GetProperty("status").GetString());
        Assert.Equal("WithinLimit", data.GetProperty("channels").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Quota_OfATenantWithoutUsage_IsWithinLimit()
    {
        var tenantId = await CreateTenantAsync();

        var data = (await ClientWith(TestTokens.User([ReadRole], [tenantId]))
            .GetFromJsonAsync<JsonElement>($"{BasePath}/tenants/{tenantId}/quota")).GetProperty("data");

        Assert.Equal("WithinLimit", data.GetProperty("status").GetString());
        Assert.Equal(0, data.GetProperty("events").GetProperty("used").GetInt64());
    }

    [Fact]
    public async Task Quota_OfAnotherTenant_IsForbidden()
    {
        var tenantId = await CreateTenantAsync();

        var response = await ClientWith(TestTokens.User([ReadRole], [Guid.NewGuid()]))
            .GetAsync($"{BasePath}/tenants/{tenantId}/quota");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("TENANT_ACCESS_DENIED",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Quota_OfAnUnknownTenant_IsNotFound()
    {
        var response = await ClientWith(TestTokens.Service([ReadRole]))
            .GetAsync($"{BasePath}/tenants/{Guid.NewGuid()}/quota");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("TENANT_NOT_FOUND",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Quota_WithoutTheReadRole_IsForbidden()
    {
        var tenantId = await CreateTenantAsync();

        var response = await ClientWith(TestTokens.User([WriteRole], [tenantId]))
            .GetAsync($"{BasePath}/tenants/{tenantId}/quota");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
