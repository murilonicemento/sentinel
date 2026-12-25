using Confluent.Kafka;
using Sentinel.DeadLetterReplay;

var (options, error) = ReplayOptions.Parse(args);
if (args.Contains("--help") || options is null)
{
    if (!args.Contains("--help")) Console.Error.WriteLine(error);
    Console.Error.WriteLine(ReplayOptions.Usage);
    return args.Contains("--help") ? 0 : 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

ReplaySummary summary;
try
{
    summary = await new DeadLetterReplayer(options, Console.Out).RunAsync(cancellation.Token);
}
catch (Exception exception) when (exception is KafkaException or TimeoutException or InvalidOperationException)
{
    // Whatever was printed as REPLAYED was published; a new run replays it again (consumers are idempotent).
    Console.Error.WriteLine($"Replay stopped: {exception.Message}");
    return 1;
}

Console.WriteLine(
    $"{options.DeadLetterTopic}: {summary.Read} read, {summary.Matched} matched, " +
    $"{summary.Replayed} {(options.Execute ? "replayed" : "to replay (dry run; pass --execute to publish)")}, " +
    $"{summary.Skipped} skipped.");
return 0;
