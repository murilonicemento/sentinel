using Confluent.Kafka;
using Sentinel.Messaging;

namespace Sentinel.DeadLetterReplay;

/// <summary>Counts of one run.</summary>
internal sealed record ReplaySummary(int Read, int Matched, int Replayed, int Skipped);

/// <summary>
/// Reads a dead-letter topic from the beginning up to its current end, without a consumer group of its own (it
/// commits nothing), and republishes the selected dead letters. Payloads are never written to the output: dead
/// letters carry tenant data.
/// </summary>
internal sealed class DeadLetterReplayer(ReplayOptions options, TextWriter output)
{
    public async Task<ReplaySummary> RunAsync(CancellationToken cancellationToken)
    {
        var partitions = ReadPartitions();
        using var consumer = new ConsumerBuilder<Ignore, string>(new ConsumerConfig
        {
            BootstrapServers = options.BootstrapServers,
            GroupId = $"sentinel-dead-letter-replay-{Guid.NewGuid():N}",
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            AutoOffsetReset = AutoOffsetReset.Earliest
        }.WithSentinelSecurity()).Build();
        using var producer = options.Execute
            ? new ProducerBuilder<string?, string>(new ProducerConfig
            {
                BootstrapServers = options.BootstrapServers,
                Acks = Acks.All,
                EnableIdempotence = true,
                MessageTimeoutMs = 30_000
            }.WithSentinelSecurity()).BuildRecoverable()
            : null;

        // Only up to the end the topic has now: dead letters that arrive while the tool runs wait for the next run.
        var ends = new Dictionary<int, long>();
        var assignment = new List<TopicPartitionOffset>();
        foreach (var partition in partitions)
        {
            var watermarks = consumer.QueryWatermarkOffsets(new TopicPartition(options.DeadLetterTopic, partition),
                TimeSpan.FromSeconds(10));
            if (watermarks.High.Value <= watermarks.Low.Value) continue;
            ends[partition] = watermarks.High.Value;
            assignment.Add(new TopicPartitionOffset(options.DeadLetterTopic, partition, watermarks.Low));
        }

        int read = 0, matched = 0, replayed = 0, skipped = 0;
        consumer.Assign(assignment);
        while (ends.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            var result = consumer.Consume(TimeSpan.FromSeconds(10));
            if (result is null)
            {
                // The last offsets may hold no message (a transaction marker): the partition is done when the
                // consumer's position reached the end it had when the run started.
                foreach (var partition in ends.Keys.ToList())
                    if (consumer.Position(new TopicPartition(options.DeadLetterTopic, partition)).Value >= ends[partition])
                        ends.Remove(partition);
                if (ends.Count > 0)
                    throw new TimeoutException($"No message from {options.DeadLetterTopic} within 10 seconds.");
                break;
            }

            if (result.IsPartitionEOF || result.Message is null) continue;
            if (result.Offset.Value + 1 >= ends.GetValueOrDefault(result.Partition.Value, long.MaxValue))
                ends.Remove(result.Partition.Value);

            read++;
            var decision = ReplayPlanner.Decide(result.Message.Value, result.TopicPartitionOffset, options);
            if (decision is null) continue;
            matched++;
            var position = $"{result.Partition.Value}:{result.Offset.Value}";
            if (!decision.Replays)
            {
                skipped++;
                await output.WriteLineAsync($"SKIP     {position}  {decision.SkipReason}");
                continue;
            }

            if (options.Max is { } max && replayed >= max)
            {
                skipped++;
                await output.WriteLineAsync($"SKIP     {position}  --max {max} reached");
                continue;
            }

            var deadLetter = decision.DeadLetter!;
            var line =
                $"{position}  -> {decision.TargetTopic} for {decision.Group}  {deadLetter.ErrorCode}  " +
                $"failed {deadLetter.FailedAt:O}  (from {deadLetter.OriginalTopic}[{deadLetter.OriginalPartition}]@{deadLetter.OriginalOffset})";
            if (producer is not null)
            {
                var message = ReplayPlanner.CreateMessage(deadLetter, decision.Group!, result.TopicPartitionOffset);
                await producer.ProduceAsync(decision.TargetTopic, message, cancellationToken);
                await output.WriteLineAsync($"REPLAYED {line}");
            }
            else
            {
                await output.WriteLineAsync($"DRY-RUN  {line}");
            }

            replayed++;
        }

        consumer.Close();
        return new ReplaySummary(read, matched, replayed, skipped);
    }

    private List<int> ReadPartitions()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = options.BootstrapServers }.WithSentinelSecurity())
            .Build();
        var topic = admin.GetMetadata(options.DeadLetterTopic, TimeSpan.FromSeconds(10)).Topics.Single();
        if (topic.Error.IsError)
            throw new InvalidOperationException($"Topic {options.DeadLetterTopic}: {topic.Error.Reason}");
        return [.. topic.Partitions.Select(p => p.PartitionId)];
    }
}
