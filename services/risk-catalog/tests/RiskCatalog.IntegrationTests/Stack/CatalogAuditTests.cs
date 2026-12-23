using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Confluent.Kafka;

namespace RiskCatalog.IntegrationTests.Stack;

/// <summary>Each change of the catalog reaches audit-compliance's topic as a platform record (ADR-0019).</summary>
[Collection(RiskCatalogStackCollection.Name)]
public class CatalogAuditTests(RiskCatalogStackFactory stack)
{
    [Fact]
    public async Task CreatingAnEventType_PublishesRiskCatalogChangedWithoutTenant()
    {
        var code = $"AUD{Guid.NewGuid():N}"[..20];
        using var consumer = new ConsumerBuilder<Ignore, string>(new ConsumerConfig
        {
            BootstrapServers = stack.KafkaBootstrapServers,
            GroupId = $"risk-catalog-audit-tests-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe("audit-events");

        var response = await stack.ClientFor("RiskCatalog.Write").PostAsJsonAsync("/api/v1/risk-catalog/event-types",
            new { code, name = "Flood", description = "River flood", isActive = true });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        JsonElement? audited = null;
        var deadline = Stopwatch.StartNew();
        while (audited is null && deadline.Elapsed < TimeSpan.FromSeconds(30))
        {
            var result = ConsumeOrSkip(consumer);
            if (result?.Message is null) continue;
            var payload = JsonDocument.Parse(result.Message.Value).RootElement;
            if (payload.GetProperty("AfterState").TryGetProperty("Code", out var created) &&
                created.GetString() == code)
                audited = payload;
        }

        Assert.NotNull(audited);
        Assert.Equal("RiskCatalogChanged", audited.Value.GetProperty("EventType").GetString());
        Assert.Equal("event-type.create", audited.Value.GetProperty("Action").GetString());
        Assert.Equal("risk-catalog", audited.Value.GetProperty("SourceService").GetString());
        Assert.Equal(JsonValueKind.Null, audited.Value.GetProperty("TenantId").ValueKind);
        Assert.Equal("User", audited.Value.GetProperty("Actor").GetProperty("Type").GetString());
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
