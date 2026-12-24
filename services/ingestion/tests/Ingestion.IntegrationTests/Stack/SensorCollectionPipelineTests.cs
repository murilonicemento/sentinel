using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Ingestion.Domain.Interfaces.Repositories;
using Ingestion.Infrastructure.Write.Persistence.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Ingestion.IntegrationTests.Stack;

/// <summary>A sensor collection from the HTTP request to Kafka: stores, transactional outbox and relay.</summary>
[Collection(IngestionStackCollection.Name)]
public class SensorCollectionPipelineTests(IngestionStackFactory stack)
{
    private static readonly TimeSpan RelayTimeout = TimeSpan.FromSeconds(60);

    private async Task<Guid> CreateRainDataSourceAsync()
    {
        var response = await stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA).PostAsJsonAsync(
            "/api/v1/ingestion/data-sources", new
            {
                tenantId = IngestionStackFactory.TenantA,
                name = $"rain-{Guid.NewGuid():N}",
                endpoint = "http://sensors.example.com/rain",
                dataSourceType = "Sensor",
                measurementType = "Rainfall",
                collectionFrequency = "Hourly",
                eventPermissions = new[] { new { eventDomain = "Climatic", eventType = "Rainfall" } }
            });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data")
            .GetProperty("dataSourceId").GetGuid();
    }

    private static object Collection(Guid dataSourceId, DateTime collectedAt) => new
    {
        datasourceId = dataSourceId,
        tenantId = IngestionStackFactory.TenantA,
        collectedAt,
        payload = "{\"station\":\"A-1\",\"rain\":60}",
        sampleSensors = new[]
        {
            new { sensorValue = 60.0, unit = "mm", latitude = -23.55, longitude = -46.63, recordedAt = collectedAt },
            new { sensorValue = 75.0, unit = "mm", latitude = -22.90, longitude = -43.20, recordedAt = collectedAt }
        }
    };

    private static DateTime CollectedAt() =>
        DateTime.SpecifyKind(DateTime.UtcNow.AddMinutes(-5).AddTicks(-(DateTime.UtcNow.Ticks % TimeSpan.TicksPerSecond)),
            DateTimeKind.Utc);

    [Fact]
    public async Task Collection_CommitsCollectionSamplesAndOutboxTogether()
    {
        var dataSourceId = await CreateRainDataSourceAsync();

        var response = await stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA)
            .PostAsJsonAsync("/api/v1/ingestion/sensor-collections", Collection(dataSourceId, CollectedAt()));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var collectionId = await stack.ScalarAsync<Guid>(
            "SELECT id FROM data_collection WHERE data_source_id = @p", dataSourceId);
        Assert.Equal(2L, await stack.ScalarAsync<long>(
            "SELECT count(*) FROM sensor_sample WHERE data_collection_id = @p", collectionId));
        Assert.Equal(2L, await stack.ScalarAsync<long>(
            "SELECT count(*) FROM outbox WHERE aggregate_id = @p AND outbox_type = 'climatic-event-detected'",
            collectionId));
        Assert.Equal(1L, await stack.ScalarAsync<long>(
            "SELECT count(*) FROM outbox WHERE aggregate_id = @p AND outbox_type = 'tenant-usage-events'",
            collectionId));
        Assert.NotNull(await stack.ScalarAsync<string>(
            "SELECT trace_parent FROM outbox WHERE aggregate_id = @p LIMIT 1", collectionId));
    }

    [Fact]
    public async Task Collection_WhenTheEventQuotaIsExhausted_Returns429AndStoresNothing()
    {
        var dataSourceId = await CreateRainDataSourceAsync();
        stack.ExhaustedEventQuotas[IngestionStackFactory.TenantA] = true;
        try
        {
            var response = await stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA)
                .PostAsJsonAsync("/api/v1/ingestion/sensor-collections", Collection(dataSourceId, CollectedAt()));

            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("QUOTA_EXCEEDED",
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.Equal(0L, await stack.ScalarAsync<long>(
                "SELECT count(*) FROM data_collection WHERE data_source_id = @p", dataSourceId));
        }
        finally
        {
            stack.ExhaustedEventQuotas.TryRemove(IngestionStackFactory.TenantA, out _);
        }
    }

    [Fact]
    public async Task RepeatedCollection_DoesNotDuplicateRows()
    {
        var dataSourceId = await CreateRainDataSourceAsync();
        var collectedAt = CollectedAt();
        var client = stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA);

        (await client.PostAsJsonAsync("/api/v1/ingestion/sensor-collections", Collection(dataSourceId, collectedAt)))
            .EnsureSuccessStatusCode();
        await client.PostAsJsonAsync("/api/v1/ingestion/sensor-collections", Collection(dataSourceId, collectedAt));

        Assert.Equal(1L, await stack.ScalarAsync<long>(
            "SELECT count(*) FROM data_collection WHERE data_source_id = @p", dataSourceId));
        Assert.Equal(3L, await stack.ScalarAsync<long>(
            "SELECT count(*) FROM outbox o JOIN data_collection c ON c.id = o.aggregate_id WHERE c.data_source_id = @p",
            dataSourceId));
    }

    /// <summary>ING-23: the data source carries only its latest collections, however long its history is.</summary>
    [Fact]
    public async Task DataSource_LoadsOnlyTheMostRecentCollections()
    {
        var dataSourceId = await CreateRainDataSourceAsync();
        var client = stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA);
        var now = CollectedAt();
        // Whole seconds, so the comparison does not depend on Postgres' microsecond precision.
        var latest = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        foreach (var hoursAgo in new[] { 8, 6, 4, 2, 0 })
            (await client.PostAsJsonAsync("/api/v1/ingestion/sensor-collections",
                Collection(dataSourceId, latest.AddHours(-hoursAgo)))).EnsureSuccessStatusCode();

        await using var scope = stack.Services.CreateAsyncScope();
        var dataSource = scope.ServiceProvider.GetRequiredService<IDataSourceRepository>()
            .GetByIdAndTenantId(dataSourceId, IngestionStackFactory.TenantA);

        Assert.Equal(5L, await stack.ScalarAsync<long>(
            "SELECT count(*) FROM data_collection WHERE data_source_id = @p", dataSourceId));
        Assert.Equal([latest, latest.AddHours(-2)],
            dataSource!.DataCollections.Select(c => c.CollectedAt.ToUniversalTime()));
        Assert.Equal(DataSourceRepository.RecentCollectionsLimit, dataSource.DataCollections.Count());
    }

    [Fact]
    public async Task Relay_PublishesEachEventOnceInTheRequestTraceAndMarksItProcessed()
    {
        var dataSourceId = await CreateRainDataSourceAsync();
        using var consumer = new ConsumerBuilder<Ignore, string>(new ConsumerConfig
        {
            BootstrapServers = stack.KafkaBootstrapServers,
            GroupId = $"ingestion-tests-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe("climatic-event-detected");

        (await stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA)
                .PostAsJsonAsync("/api/v1/ingestion/sensor-collections", Collection(dataSourceId, CollectedAt())))
            .EnsureSuccessStatusCode();
        var collectionId = await stack.ScalarAsync<Guid>(
            "SELECT id FROM data_collection WHERE data_source_id = @p", dataSourceId);
        var traceParent = await stack.ScalarAsync<string>(
            "SELECT trace_parent FROM outbox WHERE aggregate_id = @p LIMIT 1", collectionId);

        var received = new List<ConsumeResult<Ignore, string>>();
        var deadline = Stopwatch.StartNew();
        while (received.Count < 2 && deadline.Elapsed < RelayTimeout)
        {
            var result = consumer.Consume(TimeSpan.FromSeconds(1));
            if (result?.Message is not null &&
                JsonDocument.Parse(result.Message.Value).RootElement.GetProperty("CollectionId").GetGuid() ==
                collectionId)
                received.Add(result);
        }

        Assert.Equal(2, received.Count);
        Assert.All(received, message => Assert.Equal(IngestionStackFactory.TenantA,
            JsonDocument.Parse(message.Message.Value).RootElement.GetProperty("TenantId").GetGuid()));
        var traceId = ActivityContext.Parse(traceParent!, null).TraceId;
        Assert.All(received, message =>
        {
            Assert.True(message.Message.Headers.TryGetLastBytes("traceparent", out var header));
            Assert.Equal(traceId, ActivityContext.Parse(Encoding.UTF8.GetString(header), null).TraceId);
        });
        // The relay marks the rows after publishing, so the flag may land a moment after the messages.
        long pending;
        while ((pending = await stack.ScalarAsync<long>(
                   "SELECT count(*) FROM outbox WHERE aggregate_id = @p AND NOT processed", collectionId)) > 0 &&
               deadline.Elapsed < RelayTimeout)
            await Task.Delay(TimeSpan.FromMilliseconds(200));
        Assert.Equal(0L, pending);

        // A later relay pass must not publish the processed rows again.
        await Task.Delay(TimeSpan.FromSeconds(3));
        var again = consumer.Consume(TimeSpan.FromSeconds(2));
        Assert.True(again?.Message is null ||
                    JsonDocument.Parse(again.Message.Value).RootElement.GetProperty("CollectionId").GetGuid() !=
                    collectionId);
    }

    /// <summary>X-24: the relay publishes the collection's usage to tenants-billing in its own contract.</summary>
    [Fact]
    public async Task Relay_PublishesTheCollectionsUsageToTenantsBilling()
    {
        var dataSourceId = await CreateRainDataSourceAsync();
        using var consumer = new ConsumerBuilder<Ignore, string>(new ConsumerConfig
        {
            BootstrapServers = stack.KafkaBootstrapServers,
            GroupId = $"ingestion-usage-tests-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe("tenant-usage-events");

        (await stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA)
                .PostAsJsonAsync("/api/v1/ingestion/sensor-collections", Collection(dataSourceId, CollectedAt())))
            .EnsureSuccessStatusCode();
        var collectionId = await stack.ScalarAsync<Guid>(
            "SELECT id FROM data_collection WHERE data_source_id = @p", dataSourceId);
        var usageId = await stack.ScalarAsync<Guid>(
            "SELECT id FROM outbox WHERE aggregate_id = @p AND outbox_type = 'tenant-usage-events'", collectionId);

        JsonElement? usage = null;
        var deadline = Stopwatch.StartNew();
        while (usage is null && deadline.Elapsed < RelayTimeout)
        {
            var result = consumer.Consume(TimeSpan.FromSeconds(1));
            if (result?.Message is null) continue;
            var root = JsonDocument.Parse(result.Message.Value).RootElement;
            if (root.GetProperty("EventId").GetGuid() == usageId) usage = root;
        }

        Assert.NotNull(usage);
        Assert.Equal(IngestionStackFactory.TenantA, usage.Value.GetProperty("TenantId").GetGuid());
        Assert.Equal(2, usage.Value.GetProperty("EventsConsumed").GetInt32());
        Assert.Equal(0, usage.Value.GetProperty("AlertsTriggered").GetInt32());
        Assert.Equal(0, usage.Value.GetProperty("ApiRequests").GetInt32());
        Assert.Equal(0, usage.Value.GetProperty("ChannelUsage").GetInt32());
    }

    [Fact]
    public async Task ProjectedEvents_AreVisibleOnlyToTheirTenant()
    {
        var dataSourceId = await CreateRainDataSourceAsync();
        (await stack.ClientFor("Ingestion.Write", IngestionStackFactory.TenantA)
                .PostAsJsonAsync("/api/v1/ingestion/sensor-collections", Collection(dataSourceId, CollectedAt())))
            .EnsureSuccessStatusCode();
        var collectionId = await stack.ScalarAsync<Guid>(
            "SELECT id FROM data_collection WHERE data_source_id = @p", dataSourceId);

        async Task<int> VisibleTo(Guid tenant)
        {
            var body = await stack.ClientFor("Ingestion.Read", tenant)
                .GetFromJsonAsync<JsonElement>("/api/v1/ingestion/detected-events?pageSize=50");
            return body.GetProperty("data").GetProperty("items").EnumerateArray()
                .Count(item => item.GetProperty("collectionId").GetGuid() == collectionId);
        }

        Assert.Equal(2, await VisibleTo(IngestionStackFactory.TenantA));
        Assert.Equal(0, await VisibleTo(IngestionStackFactory.TenantB));
    }
}
