using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.Metering;
using TenantsBilling.IntegrationTests.Support;

namespace TenantsBilling.IntegrationTests;

/// <summary><c>Platform.Read</c> reads every tenant, writes none and is not charged (ADR-0022).</summary>
public class TenantsBillingPlatformReadTests : IClassFixture<TenantsBillingApiFactory>
{
    private const string PlatformRead = "Platform.Read";
    private const string AdminRole = "TenantsBilling.Admin";
    private const string WriteRole = "TenantsBilling.Write";

    private readonly TenantsBillingApiFactory _factory;

    public TenantsBillingPlatformReadTests(TenantsBillingApiFactory factory)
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
        var planResponse = await admin.PostAsJsonAsync("/api/v1/tenants-billing/plans",
            new { name = $"plan-{Guid.NewGuid():N}", maxEventsPerMonth = 100, maxAlertsPerMonth = 10, maxApiRequestsPerMonth = 100, maxChannelsPerMonth = 5 });
        planResponse.EnsureSuccessStatusCode();
        var planId = (await planResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetGuid();

        var tenantResponse = await admin.PostAsJsonAsync("/api/v1/tenants-billing/tenants",
            new { name = $"tenant-{Guid.NewGuid():N}", planId });
        tenantResponse.EnsureSuccessStatusCode();
        return (await tenantResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetGuid();
    }

    private static async Task<HashSet<Guid>> ListAllTenantIdsAsync(HttpClient client)
    {
        var ids = new HashSet<Guid>();
        for (var page = 1; ; page++)
        {
            var response = await client.GetAsync($"/api/v1/tenants-billing/tenants?page={page}&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var data = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            foreach (var item in data.GetProperty("items").EnumerateArray()) ids.Add(item.GetProperty("id").GetGuid());
            if (page >= data.GetProperty("totalPages").GetInt32()) return ids;
        }
    }

    [Fact]
    public async Task ListTenants_WithPlatformRead_IncludesTenantsOutsideTheToken()
    {
        var tenant = await CreateTenantAsync();

        var ids = await ListAllTenantIdsAsync(ClientWith(TestTokens.User([PlatformRead])));

        Assert.Contains(tenant, ids);
    }

    [Fact]
    public async Task ListTenants_WithOnlyTheServiceReadRole_StaysLimitedToTheTokensTenants()
    {
        var tenant = await CreateTenantAsync();

        var ids = await ListAllTenantIdsAsync(ClientWith(TestTokens.User(["TenantsBilling.Read"], [Guid.NewGuid()])));

        Assert.DoesNotContain(tenant, ids);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/quota")]
    public async Task GetTenant_WithPlatformRead_ReadsAnyTenant(string suffix)
    {
        var tenant = await CreateTenantAsync();

        var response = await ClientWith(TestTokens.User([PlatformRead]))
            .GetAsync($"/api/v1/tenants-billing/tenants/{tenant}{suffix}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Writes_WithOnlyPlatformRead_Return403()
    {
        var tenant = await CreateTenantAsync();
        var client = ClientWith(TestTokens.User([PlatformRead]));

        var create = await client.PostAsJsonAsync("/api/v1/tenants-billing/tenants",
            new { name = $"tenant-{Guid.NewGuid():N}", planId = Guid.NewGuid() });
        var status = await client.PatchAsJsonAsync($"/api/v1/tenants-billing/tenants/{tenant}/status",
            new { status = "Suspended" });
        var usage = await client.PostAsJsonAsync($"/api/v1/tenants-billing/tenants/{tenant}/usage",
            new { eventsConsumed = 1 });

        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, status.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, usage.StatusCode);
    }

    [Fact]
    public async Task RegisterUsage_WithPlatformReadAndWrite_IsDeniedOnAnotherTenant()
    {
        var tenant = await CreateTenantAsync();

        var response = await ClientWith(TestTokens.User([PlatformRead, WriteRole], [Guid.NewGuid()]))
            .PostAsJsonAsync($"/api/v1/tenants-billing/tenants/{tenant}/usage", new { eventsConsumed = 1 });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("TENANT_ACCESS_DENIED", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ARequestWithPlatformRead_IsNotCharged_EvenToTheTokensOnlyTenant()
    {
        var ownTenant = Guid.NewGuid();

        var response = await ClientWith(TestTokens.User([PlatformRead], [ownTenant]))
            .GetAsync("/api/v1/tenants-billing/tenants");
        await _factory.Services.GetRequiredService<ApiRequestMeter>().FlushAsync(CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(_factory.UsageSink.Published, usage => usage.TenantId == ownTenant);
    }
}
