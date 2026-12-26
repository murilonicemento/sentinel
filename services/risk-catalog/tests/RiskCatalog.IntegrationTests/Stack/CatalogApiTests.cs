using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Confluent.Kafka;

namespace RiskCatalog.IntegrationTests.Stack;

/// <summary>
/// The v1 catalog routes end to end on the real stack: what is created is read back from Postgres, and a
/// publication reaches Kafka. Missing data answers 404, conflicts 409 and unknown versions 422 (RC-02).
/// </summary>
[Collection(RiskCatalogStackCollection.Name)]
public class CatalogApiTests(RiskCatalogStackFactory stack)
{
    private const string Read = "RiskCatalog.Read";
    private const string Write = "RiskCatalog.Write";

    private static string NewCode() => $"EVT{Guid.NewGuid():N}"[..20];
    private static int NewVersion() => Random.Shared.Next(1_000, int.MaxValue);

    private const string Base = "/api/v1/risk-catalog";

    private async Task CreateEventTypeAsync(string code) =>
        Assert.Equal(HttpStatusCode.Created, (await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/event-types",
            new { code, name = "Flood", description = "River flood", isActive = true })).StatusCode);

    /// <summary>Severities are global: 409 means another test already created this level.</summary>
    private async Task EnsureSeverityAsync(string level)
    {
        var response = await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/severities",
            new { level, description = $"{level} severity" });
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict });
    }

    [Fact]
    public async Task EventType_CreatedIsReadBackByCode()
    {
        var code = NewCode();

        await CreateEventTypeAsync(code);

        var byCode = await stack.ClientFor(Read).GetFromJsonAsync<JsonElement>($"{Base}/event-types/{code}");
        Assert.Equal("Flood", byCode.GetProperty("data").GetProperty("name").GetString());
    }

    [Fact]
    public async Task EventType_Duplicated_Returns409AndKeepsOneRow()
    {
        var code = NewCode();
        await CreateEventTypeAsync(code);

        var response = await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/event-types",
            new { code, name = "Flood", description = "River flood", isActive = true });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1L, await stack.CountAsync("SELECT count(*) FROM event_type WHERE code = @p", code));
    }

    [Fact]
    public async Task EventType_WithMissingFields_Returns400AndWritesNothing()
    {
        var code = NewCode();

        var response = await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/event-types", new { code, name = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0L, await stack.CountAsync("SELECT count(*) FROM event_type WHERE code = @p", code));
    }

    [Fact]
    public async Task UnknownEventType_Returns404()
    {
        var response = await stack.ClientFor(Read).GetAsync($"{Base}/event-types/{NewCode()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task SeverityCriterion_CreatedIsReadBackForItsVersion()
    {
        var code = NewCode();
        var version = NewVersion();
        await CreateEventTypeAsync(code);
        await EnsureSeverityAsync("High");

        var created = await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/severity-criteria", new
        {
            eventTypeCode = code,
            severityLevel = "High",
            minValue = 50.0,
            maxValue = 80.0,
            unit = "mm",
            version
        });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var criteria = await stack.ClientFor(Read).GetFromJsonAsync<JsonElement>(
            $"{Base}/event-types/{code}/severity-criteria?version={version}");
        var criterion = Assert.Single(criteria.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal(50.0, criterion.GetProperty("minValue").GetDouble());
    }

    [Fact]
    public async Task RiskMatrix_CreatedIsReadBack()
    {
        var code = NewCode();
        var version = NewVersion();
        await CreateEventTypeAsync(code);
        await EnsureSeverityAsync("Extreme");

        var created = await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/risk-matrices",
            new { eventTypeCode = code, severityLevel = "Extreme", riskLevel = "Critical", version });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var matrix = await stack.ClientFor(Read).GetFromJsonAsync<JsonElement>(
            $"{Base}/risk-matrices?eventTypeCode={code}&severityLevel=Extreme&version={version}");
        Assert.Equal("Critical", matrix.GetProperty("data").GetProperty("riskLevel").GetString());
    }

    [Fact]
    public async Task IdfCurve_CreatedIsReadBack()
    {
        var code = NewCode();
        await CreateEventTypeAsync(code);

        var created = await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/idf-curves", new
        {
            eventTypeCode = code,
            durationMinutes = 60,
            intensity = 42.5,
            returnPeriodYears = 10,
            version = NewVersion()
        });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var curves = await stack.ClientFor(Read).GetFromJsonAsync<JsonElement>(
            $"{Base}/idf-curves?eventTypeCode={code}&returnPeriodYears=10");
        Assert.Equal(42.5, curves.GetProperty("data").GetProperty("intensity").GetDouble());
    }

    [Fact]
    public async Task RegionalParameters_CreatedArePersisted()
    {
        var description = $"Região {Guid.NewGuid():N}";

        var created = await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/regional-risk-parameters", new
        {
            regionCode = $"region-{Guid.NewGuid():N}",
            adjustmentFactor = 1.5,
            description,
            centerLatitude = -23.55,
            centerLongitude = -46.63,
            coverageRadiusKm = 50.0
        });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(1L, await stack.CountAsync(
            "SELECT count(*) FROM regional_parameter WHERE description = @p", description));
    }

    [Fact]
    public async Task Publish_MarksTheVersionAndAnnouncesItOnKafka()
    {
        var code = NewCode();
        var version = NewVersion();
        await CreateEventTypeAsync(code);
        await EnsureSeverityAsync("Moderate");
        (await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/risk-matrices",
            new { eventTypeCode = code, severityLevel = "Moderate", riskLevel = "Medium", version }))
            .EnsureSuccessStatusCode();
        using var consumer = new ConsumerBuilder<Ignore, string>(new ConsumerConfig
        {
            BootstrapServers = stack.KafkaBootstrapServers,
            GroupId = $"risk-catalog-tests-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe("risk-catalog-published");

        var response = await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/catalog-publications",
            new { version, notes = "Integration test" });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        JsonElement? announced = null;
        var deadline = Stopwatch.StartNew();
        while (announced is null && deadline.Elapsed < TimeSpan.FromSeconds(30))
        {
            var result = ConsumeOrSkip(consumer);
            if (result?.Message is null) continue;
            var payload = JsonDocument.Parse(result.Message.Value).RootElement;
            if (payload.GetProperty("version").GetInt32() == version) announced = payload;
        }

        Assert.NotNull(announced);
        Assert.Equal(RiskCatalogStackFactory.PublisherTenant, announced.Value.GetProperty("publishedBy").GetGuid());
    }

    [Fact]
    public async Task Publish_OfAnUnknownVersion_Returns422()
    {
        var response = await stack.ClientFor(Write).PostAsJsonAsync($"{Base}/catalog-publications",
            new { version = NewVersion(), notes = "nothing to publish" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/risk-catalog/event-types")]
    [InlineData("/api/v1/risk-catalog/catalog-publications")]
    public async Task Writes_WithoutToken_Return401(string path)
    {
        var response = await stack.CreateClient().PostAsJsonAsync(path, new { });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Writes_WithAReadOnlyToken_Return403AndWriteNothing()
    {
        var code = NewCode();

        var response = await stack.ClientFor(Read).PostAsJsonAsync($"{Base}/event-types",
            new { code, name = "Flood", description = "River flood", isActive = true });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await stack.CountAsync("SELECT count(*) FROM event_type WHERE code = @p", code));
    }

    /// <summary>
    /// The topic is created by the first message published to it; until then the consumer reports it as unknown.
    /// </summary>
    private static ConsumeResult<Ignore, string>? ConsumeOrSkip(IConsumer<Ignore, string> consumer)
    {
        try
        {
            return consumer.Consume(TimeSpan.FromSeconds(1));
        }
        catch (ConsumeException exception) when (exception.Error.Code == ErrorCode.UnknownTopicOrPart)
        {
            return null;
        }
    }
}
