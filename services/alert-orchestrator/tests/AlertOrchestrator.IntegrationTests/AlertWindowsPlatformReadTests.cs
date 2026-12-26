using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AlertOrchestrator.Domain.Aggregates;
using AlertOrchestrator.Domain.Interfaces.Repositories;
using AlertOrchestrator.Domain.ValueObjects;
using AlertOrchestrator.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace AlertOrchestrator.IntegrationTests;

/// <summary><c>Platform.Read</c> reads the windows of every tenant and confirms none (ADR-0022).</summary>
public class AlertWindowsPlatformReadTests : IClassFixture<AlertOrchestratorApiFactory>
{
    private const string PlatformRead = "Platform.Read";
    private const string WriteRole = "AlertOrchestrator.Write";

    private readonly AlertOrchestratorApiFactory _factory;

    public AlertWindowsPlatformReadTests(AlertOrchestratorApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<(AlertWindow TenantA, AlertWindow TenantB, AlertWindow Platform)> SeedRegionAsync(string region)
    {
        var tenantA = AlertWindow.Open(region, RiskType.Flood, "tenant-a", 0.7, TimeSpan.FromHours(1));
        var tenantB = AlertWindow.Open(region, RiskType.Flood, "tenant-b", 0.7, TimeSpan.FromHours(1));
        var platform = AlertWindow.Open(region, RiskType.Flood, null, 0.7, TimeSpan.FromHours(1));

        using var scope = _factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IAlertWindowRepository>();
        await repository.AddAsync(tenantA);
        await repository.AddAsync(tenantB);
        await repository.AddAsync(platform);

        return (tenantA, tenantB, platform);
    }

    [Fact]
    public async Task Search_WithPlatformRead_ReturnsTheWindowsOfEveryTenant()
    {
        var region = $"region-{Guid.NewGuid():N}";
        var (tenantA, tenantB, platform) = await SeedRegionAsync(region);

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead]))
            .GetAsync($"/api/v1/alert-orchestrator/alert-windows?region={region}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var ids = body.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(window => window.GetProperty("id").GetGuid()).ToHashSet();
        Assert.Equal(new HashSet<Guid> { tenantA.Id, tenantB.Id, platform.Id }, ids);
    }

    [Fact]
    public async Task GetById_WithPlatformRead_ReturnsAWindowOfAnyTenant()
    {
        var (_, tenantB, _) = await SeedRegionAsync($"region-{Guid.NewGuid():N}");

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead], ["tenant-a"]))
            .GetAsync($"/api/v1/alert-orchestrator/alert-windows/{tenantB.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Confirm_WithOnlyPlatformRead_Returns403()
    {
        var (_, tenantB, _) = await SeedRegionAsync($"region-{Guid.NewGuid():N}");

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead]))
            .PostAsync($"/api/v1/alert-orchestrator/alert-windows/{tenantB.Id}/confirmations", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Confirm_WithPlatformReadAndWrite_StaysLimitedToTheTokensTenants()
    {
        var (_, tenantB, _) = await SeedRegionAsync($"region-{Guid.NewGuid():N}");

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead, WriteRole], ["tenant-a"]))
            .PostAsync($"/api/v1/alert-orchestrator/alert-windows/{tenantB.Id}/confirmations", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
