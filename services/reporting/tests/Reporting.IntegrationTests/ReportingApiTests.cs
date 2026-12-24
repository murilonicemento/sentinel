using System.Net;
using Microsoft.AspNetCore.Hosting;
using System.Net.Http.Json;
using Reporting.Domain.Entities;

using Reporting.IntegrationTests.Support;

namespace Reporting.IntegrationTests;

public class ReportingApiTests : IClassFixture<ReportingApiFactory>
{
    private readonly ReportingApiFactory _factory;

    public ReportingApiTests(ReportingApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetSummary_ReturnsOk()
    {
        using var client = _factory.CreateReaderClient("tenant-a");

        var response = await client.GetAsync("/api/v1/reporting/tenants/tenant-a/summary");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task PostEvent_AcceptsPayload()
    {
        using var client = _factory.CreateWriterClient("tenant-b");
        var payload = new ReportingEvent("evt-3", "AlertTriggered", "tenant-b", "south", "Medium", "push", 0.65, "Success");

        var response = await client.PostAsJsonAsync("/api/v1/reporting/events", payload);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    [Fact]
    public async Task GetSummary_WithoutToken_Returns401()
    {
        using var client = _factory.CreateClientWithToken(null);

        var response = await client.GetAsync("/api/v1/reporting/tenants/tenant-a/summary");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetSummary_OfAnotherTenant_Returns403()
    {
        using var client = _factory.CreateReaderClient("tenant-b");

        var response = await client.GetAsync("/api/v1/reporting/tenants/tenant-a/summary");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Export_OfAnotherTenant_Returns403()
    {
        using var client = _factory.CreateReaderClient("tenant-b");

        var response = await client.GetAsync("/api/v1/reporting/tenants/tenant-a/exports?format=json");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PostEvent_ForAnotherTenant_Returns403()
    {
        using var client = _factory.CreateWriterClient("tenant-a");
        var payload = new ReportingEvent("evt-4", "AlertTriggered", "tenant-b", "south", "Medium", "push", 0.65, "Success");

        var response = await client.PostAsJsonAsync("/api/v1/reporting/events", payload);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PostEvent_WithReadOnlyRole_Returns403()
    {
        using var client = _factory.CreateReaderClient("tenant-b");
        var payload = new ReportingEvent("evt-5", "AlertTriggered", "tenant-b", "south", "Medium", "push", 0.65, "Success");

        var response = await client.PostAsJsonAsync("/api/v1/reporting/events", payload);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Replay_WithoutAdminRole_Returns403()
    {
        using var client = _factory.CreateWriterClient("tenant-a");

        var response = await client.PostAsJsonAsync("/api/v1/reporting/events/replay",
            new { sourceTopic = "reporting-events-dead-letter", payload = "{}" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PrometheusMetrics_AreAnonymous()
    {
        using var client = _factory.CreateClientWithToken(null);

        var response = await client.GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Health_IsAnonymous()
    {
        using var client = _factory.CreateClientWithToken(null);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }

    [Theory]
    [InlineData("/health/ready")]
    [InlineData("/health")]
    public async Task DependencyHealth_WithPostgresUpAndDerivedStoresDown_IsDegradedButReady(string path)
    {
        using var client = _factory.CreateClientWithToken(null);

        var response = await client.GetAsync(path);

        // PostgreSQL runs in this test; Elasticsearch and Redis do not, and they are derived stores (ADR-0013).
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Readiness_WithPostgresDown_Returns503()
    {
        using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("ConnectionStrings:Reporting",
            "Host=127.0.0.1;Port=1;Database=reporting;Username=postgres;Timeout=1"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
