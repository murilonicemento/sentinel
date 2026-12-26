using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ingestion.Application.DTO;
using Ingestion.Application.Queries;
using Moq;
using Xunit;

namespace Ingestion.IntegrationTests.V1;

/// <summary><c>Platform.Read</c> reads the detected events of every tenant and writes nothing (ADR-0022).</summary>
public class IngestionV1PlatformReadTests : IClassFixture<IngestionV1ApiFactory>
{
    private const string BasePath = "/api/v1/ingestion";
    private const string PlatformRead = "Platform.Read";

    private readonly IngestionV1ApiFactory _factory;

    public IngestionV1PlatformReadTests(IngestionV1ApiFactory factory)
    {
        _factory = factory;
    }

    private static object Collection(Guid tenantId) => new
    {
        datasourceId = Guid.NewGuid(),
        tenantId,
        collectedAt = DateTime.UtcNow.AddMinutes(-1),
        payload = "{\"value\":1}",
        sampleSensors = new[]
        {
            new { sensorValue = 10.0, unit = "mm", latitude = -23.5, longitude = -46.6, recordedAt = DateTime.UtcNow.AddMinutes(-2) }
        }
    };

    [Fact]
    public async Task GetDetectedEvents_WithPlatformRead_QueriesEveryTenant()
    {
        GetDetectedEventsPageQuery? sent = null;
        _factory.Mediator
            .Setup(m => m.Send(It.IsAny<GetDetectedEventsPageQuery>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((query, _) => sent = (GetDetectedEventsPageQuery)query)
            .ReturnsAsync(PagedResultDTO<DetectedEventDTO>.Create([], 1, 10, 0));

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead], [Guid.NewGuid()]))
            .GetAsync($"{BasePath}/detected-events");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(sent);
        Assert.True(sent.Scope.AllTenants);
    }

    [Fact]
    public async Task GetStatistics_WithPlatformRead_QueriesEveryTenant()
    {
        GetDetectedEventStatisticsQuery? sent = null;
        _factory.Mediator
            .Setup(m => m.Send(It.IsAny<GetDetectedEventStatisticsQuery>(), It.IsAny<CancellationToken>()))
            .Callback<object, CancellationToken>((query, _) => sent = (GetDetectedEventStatisticsQuery)query)
            .ReturnsAsync(new DetectedEventStatisticsDTO { TotalByType = new Dictionary<string, int>() });

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead]))
            .GetAsync($"{BasePath}/detected-events/statistics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(sent);
        Assert.True(sent.Scope.AllTenants);
    }

    [Theory]
    [InlineData("sensor-collections")]
    [InlineData("climatic-collections")]
    [InlineData("disaster-collections")]
    public async Task Collections_WithOnlyPlatformRead_Return403(string route)
    {
        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead]))
            .PostAsJsonAsync($"{BasePath}/{route}", Collection(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Collection_WithPlatformReadAndWrite_IsDeniedOnAnotherTenant()
    {
        var response = await _factory.CreateClientWithToken(
                TestTokens.User([PlatformRead, "Ingestion.Write"], [Guid.NewGuid()]))
            .PostAsJsonAsync($"{BasePath}/climatic-collections", Collection(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("TENANT_ACCESS_DENIED", body.GetProperty("code").GetString());
    }
}
