using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Ingestion.IntegrationTests.Stack;

/// <summary>Data-source registration (<c>/api/v1/ingestion/data-sources</c>) end to end on PostgreSQL.</summary>
[Collection(IngestionStackCollection.Name)]
public class DataSourceApiTests(IngestionStackFactory stack)
{
    private const string Route = "/api/v1/ingestion/data-sources";

    private static object DataSource(Guid tenantId, string name, string type = "Sensor") => new
    {
        tenantId,
        name,
        endpoint = "http://sensors.example.com/rain",
        dataSourceType = type,
        measurementType = "Rainfall",
        collectionFrequency = "Hourly",
        eventPermissions = new[] { new { eventDomain = "Climatic", eventType = "Rainfall" } }
    };

    [Fact]
    public async Task Register_PersistsTheDataSourceWithItsPermissions()
    {
        var name = $"rain-{Guid.NewGuid():N}";

        var response = await stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA)
            .PostAsJsonAsync(Route, DataSource(IngestionStackFactory.TenantA, name));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("data").GetProperty("dataSourceId").GetGuid();
        Assert.Equal(name, await stack.ScalarAsync<string>("SELECT name FROM data_source WHERE id = @p", id));
        Assert.Equal(1L, await stack.ScalarAsync<long>(
            "SELECT count(*) FROM event_type_permission WHERE data_source_id = @p", id));
    }

    [Theory]
    [InlineData("", "Sensor")]
    [InlineData("rain", "InvalidType")]
    public async Task Register_WithInvalidFields_Returns400AndWritesNothing(string name, string type)
    {
        var before = await stack.ScalarAsync<long>("SELECT count(*) FROM data_source");

        var response = await stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA)
            .PostAsJsonAsync(Route, DataSource(IngestionStackFactory.TenantA, name, type));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await stack.ScalarAsync<long>("SELECT count(*) FROM data_source"));
    }

    [Fact]
    public async Task Register_WithoutToken_Returns401()
    {
        var response = await stack.CreateClient()
            .PostAsJsonAsync(Route, DataSource(IngestionStackFactory.TenantA, "rain"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Register_ForATenantOutsideTheToken_Returns403AndWritesNothing()
    {
        var name = $"rain-{Guid.NewGuid():N}";

        var response = await stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA)
            .PostAsJsonAsync(Route, DataSource(IngestionStackFactory.TenantB, name));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await stack.ScalarAsync<long>("SELECT count(*) FROM data_source WHERE name = @p", name));
    }

    /// <summary>Regression: one Postgres connection was shared by every request and failed under concurrency.</summary>
    [Fact]
    public async Task ConcurrentRegistrations_AllSucceed()
    {
        var client = stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA);

        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
            client.PostAsJsonAsync(Route, DataSource(IngestionStackFactory.TenantA, $"rain-{Guid.NewGuid():N}"))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
    }

    [Fact]
    public async Task Register_ForATenantOnlyTenantsBillingKnows_CopiesTheTenantWithTheDataSource()
    {
        var tenantId = Guid.NewGuid();
        stack.BillingTenants[tenantId] = "Defesa Civil RJ";
        var client = stack.ClientFor("Ingestion.Write", tenantId);

        // Concurrent first registrations of the same tenant: one inserts the tenant, the others find it (ING-24).
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            client.PostAsJsonAsync(Route, DataSource(tenantId, $"rain-{i}-{Guid.NewGuid():N}"))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Equal("Defesa Civil RJ", await stack.ScalarAsync<string>(
            "SELECT name FROM tenant WHERE id = @p AND is_active", tenantId));
        Assert.Equal(6L, await stack.ScalarAsync<long>("SELECT count(*) FROM data_source WHERE tenant_id = @p",
            tenantId));
    }

    [Fact]
    public async Task Register_ForATenantUnknownToTenantsBilling_Returns422AndWritesNothing()
    {
        var tenantId = Guid.NewGuid();

        var response = await stack.ClientFor("Ingestion.Write", tenantId)
            .PostAsJsonAsync(Route, DataSource(tenantId, "rain"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("TENANT_NOT_FOUND",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(0L, await stack.ScalarAsync<long>("SELECT count(*) FROM tenant WHERE id = @p", tenantId));
    }

    [Fact]
    public async Task Register_ForATenantDeactivatedLocally_Returns422AndWritesNothing()
    {
        var tenantId = Guid.NewGuid();
        stack.BillingTenants[tenantId] = "Deactivated here";
        await stack.ScalarAsync<int?>(
            "INSERT INTO tenant (id, name, is_active) VALUES (@p, 'Deactivated here', false)", tenantId);

        var response = await stack.ClientFor("Ingestion.Write", tenantId)
            .PostAsJsonAsync(Route, DataSource(tenantId, "rain"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("TENANT_INACTIVE",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(0L, await stack.ScalarAsync<long>("SELECT count(*) FROM data_source WHERE tenant_id = @p",
            tenantId));
    }
}
