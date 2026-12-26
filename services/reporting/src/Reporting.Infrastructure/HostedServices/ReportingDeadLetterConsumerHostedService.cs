using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Reporting.Infrastructure.Messaging;
using Sentinel.Messaging;
using Sentinel.Messaging.Reliability;

namespace Reporting.Infrastructure.HostedServices;

public sealed class ReportingDeadLetterConsumerHostedService : BackgroundService
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<ReportingDeadLetterConsumerHostedService> _logger;

    public ReportingDeadLetterConsumerHostedService(
        IConfiguration configuration,
        ILogger<ReportingDeadLetterConsumerHostedService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Consume() blocks; without yielding first, the loop would run synchronously inside StartAsync and block host startup.
        await Task.Yield();

        var bootstrapServers = _configuration["Kafka:BootstrapServers"];
        if (string.IsNullOrWhiteSpace(bootstrapServers))
        {
            _logger.LogWarning("Kafka bootstrap servers are not configured. Dead-letter consumer will not start.");
            return;
        }

        var deadLetterTopic = _configuration["Kafka:DeadLetterTopic"] ?? "reporting-events-dead-letter";
        var replayTopic = _configuration["Kafka:ReplayTopic"] ?? "reporting-events-replay";
        var groupId = _configuration["Kafka:DeadLetterConsumerGroupId"] ?? "reporting-service-dlq-group";

        using var consumer = new ConsumerBuilder<Ignore, string>(new ConsumerConfig
        {
            BootstrapServers = bootstrapServers,
            GroupId = groupId,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
            AllowAutoCreateTopics = true,
            EnablePartitionEof = true,
            TopicMetadataRefreshIntervalMs = ReliableConsumerLoop.TopicMetadataRefreshIntervalMs
        }.WithSentinelSecurity())
        .SetErrorHandler((_, error) => _logger.LogError("Kafka DLQ consumer error: {Reason}", error.Reason))
        .Build();

        consumer.Subscribe(deadLetterTopic);
        _logger.LogInformation("Reporting DLQ consumer subscribed to topic {Topic}. Replay topic configured as {ReplayTopic}", deadLetterTopic, replayTopic);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ConsumeResult<Ignore, string>? consumeResult = null;
                try
                {
                    consumeResult = consumer.Consume(stoppingToken);
                    if (consumeResult?.Message?.Value is null)
                    {
                        continue;
                    }

                    var deadLetter = ParseDeadLetterEnvelope(consumeResult.Message.Value);
                    if (deadLetter is null)
                    {
                        _logger.LogWarning("Skipping malformed dead-letter payload from topic {Topic}", deadLetterTopic);
                        consumer.Commit(consumeResult);
                        continue;
                    }

                    if (!ShouldReplay(deadLetter, replayTopic))
                    {
                        _logger.LogWarning(
                            "Dead-letter payload from {SourceTopic} was classified as terminal. Reason: {Reason}, attempts: {Attempts}",
                            deadLetter.SourceTopic,
                            deadLetter.Reason,
                            deadLetter.Attempts);
                        consumer.Commit(consumeResult);
                        continue;
                    }

                    var replayPayload = ReportingKafkaConsumerHostedService.BuildReprocessingMessage(
                        deadLetter.OriginalPayload,
                        deadLetter.SourceTopic,
                        "dlq-consumer");

                    await PublishReplayAsync(replayTopic, replayPayload, deadLetter.SourceTopic, stoppingToken);
                    _logger.LogInformation("Scheduled replay for dead-letter payload from {SourceTopic} to {ReplayTopic}", deadLetter.SourceTopic, replayTopic);
                    consumer.Commit(consumeResult);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "Error processing dead-letter message");
                    // Not committing is not enough: the next commit would move past this message. Read it again
                    // after a pause instead.
                    if (consumeResult is not null)
                    {
                        consumer.Seek(consumeResult.TopicPartitionOffset);
                        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    }
                }
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    public static DeadLetterEnvelope? ParseDeadLetterEnvelope(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;

            return new DeadLetterEnvelope(
                GetString(root, "sourceTopic"),
                GetString(root, "reason"),
                GetInt(root, "attempts"),
                GetInt(root, "partition"),
                GetLong(root, "offset"),
                GetString(root, "originalPayload"),
                GetBoolean(root, "replayRequested"),
                GetString(root, "replayRequestedBy"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a dead letter goes back to the replay topic. A message that already failed on the replay topic is
    /// terminal, so a payload that keeps failing is not replayed forever; it can still be replayed by hand
    /// (<c>POST /api/v1/reporting/events/replay</c>).
    /// </summary>
    public static bool ShouldReplay(DeadLetterEnvelope? deadLetter, string? replayTopic = null)
    {
        if (deadLetter is null)
        {
            return false;
        }

        if (replayTopic is not null && string.Equals(deadLetter.SourceTopic, replayTopic, StringComparison.Ordinal))
        {
            return false;
        }

        if (deadLetter.ReplayRequested)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(deadLetter.OriginalPayload))
        {
            return false;
        }

        if (string.Equals(deadLetter.Reason, "Invalid payload structure", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return deadLetter.Attempts > 0 && deadLetter.Reason.Contains("failed after retries", StringComparison.OrdinalIgnoreCase)
            || deadLetter.Reason.Contains("retry", StringComparison.OrdinalIgnoreCase);
    }

    private async Task PublishReplayAsync(string replayTopic, string replayPayload, string sourceTopic, CancellationToken cancellationToken)
    {
        var producerConfig = new ProducerConfig
        {
            BootstrapServers = _configuration["Kafka:BootstrapServers"],
            EnableIdempotence = true,
            Acks = Acks.All,
            MessageSendMaxRetries = 3,
            RetryBackoffMs = 1000
        }.WithSentinelSecurity();

        using var producer = new ProducerBuilder<Null, string>(producerConfig).BuildRecoverable();
        var message = new Message<Null, string>
        {
            Value = replayPayload,
            Headers = new Headers
            {
                { "source-topic", Encoding.UTF8.GetBytes(sourceTopic) },
                { "replay-requested-at", Encoding.UTF8.GetBytes(DateTime.UtcNow.ToString("o")) },
                { "replay-requested-by", Encoding.UTF8.GetBytes("dlq-consumer") }
            }
        };
        using var activity = KafkaTracing.StartPublish(replayTopic, message.Headers);
        var result = await producer.ProduceAsync(replayTopic, message, cancellationToken);

        _logger.LogInformation("Published replay payload to topic {ReplayTopic} at partition {Partition} offset {Offset}", replayTopic, result.Partition.Value, result.Offset.Value);
    }

    private static string GetString(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var property)
            ? property.GetString() ?? string.Empty
            : string.Empty;
    }

    private static int GetInt(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var property)
            ? property.TryGetInt32(out var value) ? value : 0
            : 0;
    }

    private static long GetLong(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var property)
            ? property.TryGetInt64(out var value) ? value : 0
            : 0;
    }

    private static bool GetBoolean(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.True;
    }

    public sealed record DeadLetterEnvelope(
        string SourceTopic,
        string Reason,
        int Attempts,
        int Partition,
        long Offset,
        string OriginalPayload,
        bool ReplayRequested,
        string? ReplayRequestedBy);
}
